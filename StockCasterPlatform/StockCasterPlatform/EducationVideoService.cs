using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StockCasterPlatform;

public sealed record EducationVideoItem(
    string Id,
    string Title,
    string Description,
    DateTimeOffset UploadedAt,
    long FileSizeBytes,
    bool IsPublished,
    long ViewCount,
    string VideoUrl,
    string ThumbnailUrl);

public sealed record EducationVideoResult(bool Success, string? Error, EducationVideoItem? Video)
{
    public static EducationVideoResult Fail(string error) => new(false, error, null);
    public static EducationVideoResult Ok(EducationVideoItem video) => new(true, null, video);
}

// 교육 영상은 방송을 자동 녹화하는 다시보기(ReplayService)와 달리, 관리자가 직접
// 파일을 업로드해서 올리는 콘텐츠다. 그래서 MediaMTX 녹화 API를 조회하는 대신
// App_Data 아래에 영상 파일과 메타데이터(JSON)를 직접 관리한다.
public sealed class EducationVideoService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly string[] AllowedExtensions = [".mp4", ".webm", ".mov", ".m4v"];

    // 제목·설명 모두 관리자가 글자 색상·크기를 지정한 간단한 서식(span style)이 포함될 수 있다.
    // 관리자 전용 입력이지만 방어적으로 허용 태그/속성만 남기고 나머지는 제거한다.
    private const int TitleMaxLength = 300;
    private const int DescriptionMaxLength = 4000;
    private static readonly Regex ScriptOrStyleBlock = new("<(script|style)[^>]*>.*?</\\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex EventHandlerAttribute = new("\\s(on\\w+)\\s*=\\s*(\"[^\"]*\"|'[^']*')", RegexOptions.IgnoreCase);
    private static readonly Regex DisallowedTag = new("<(?!/?(span|b|strong|i|em|u|br|div|p)\\b)[^>]*>", RegexOptions.IgnoreCase);
    private static readonly Regex NonStyleAttribute = new("\\s(?!style\\s*=)[a-zA-Z-]+\\s*=\\s*(\"[^\"]*\"|'[^']*')", RegexOptions.IgnoreCase);
    private static readonly Regex StyleAttribute = new("style\\s*=\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
    private static readonly Regex ColorDeclaration = new("color\\s*:\\s*(#[0-9a-fA-F]{3,8}|rgb\\([^)]+\\)|rgba\\([^)]+\\)|[a-zA-Z]+)", RegexOptions.IgnoreCase);
    private static readonly Regex FontSizeDeclaration = new("font-size\\s*:\\s*(\\d{1,3}(?:\\.\\d+)?(?:px|em|rem))", RegexOptions.IgnoreCase);
    private static readonly Regex AnyTag = new("<[^>]*>", RegexOptions.IgnoreCase);

    private static string SanitizeRichTextHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return string.Empty;

        string result = ScriptOrStyleBlock.Replace(html, string.Empty);
        result = EventHandlerAttribute.Replace(result, string.Empty);
        result = DisallowedTag.Replace(result, string.Empty);
        result = NonStyleAttribute.Replace(result, string.Empty);
        result = StyleAttribute.Replace(result, match =>
        {
            string raw = match.Groups[1].Value;
            var declarations = new List<string>();
            Match color = ColorDeclaration.Match(raw);
            if (color.Success)
                declarations.Add($"color: {color.Groups[1].Value}");
            Match fontSize = FontSizeDeclaration.Match(raw);
            if (fontSize.Success)
                declarations.Add($"font-size: {fontSize.Groups[1].Value}");
            return declarations.Count > 0 ? $"style=\"{string.Join("; ", declarations)}\"" : string.Empty;
        });
        return result.Trim();
    }

    // 제목에 글자 색상 서식이 들어가면서, 썸네일 SVG나 삭제 확인창처럼 순수 텍스트가
    // 필요한 곳에서는 태그를 걷어낸 값을 써야 한다.
    private static string StripTags(string? html) =>
        string.IsNullOrEmpty(html) ? string.Empty : AnyTag.Replace(html, string.Empty).Trim();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _metadataPath;
    private readonly string _videosPath;
    private readonly ILogger<EducationVideoService> _logger;
    private Dictionary<string, EducationVideoMetadata> _metadata = new(StringComparer.OrdinalIgnoreCase);
    private bool _loaded;

    public EducationVideoService(IWebHostEnvironment environment, ILogger<EducationVideoService> logger)
    {
        _logger = logger;
        _metadataPath = Path.Combine(environment.ContentRootPath, "App_Data", "education-metadata.json");
        _videosPath = Path.Combine(environment.ContentRootPath, "App_Data", "education-videos");
    }

    public async Task<IReadOnlyList<EducationVideoItem>> GetVideosAsync(bool includeUnpublished, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            return _metadata.Values
                .Where(metadata => includeUnpublished || metadata.IsPublished)
                .OrderByDescending(metadata => metadata.UploadedAt)
                .Select(ToItem)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<EducationVideoItem?> GetVideoAsync(string id, bool includeUnpublished, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            if (!_metadata.TryGetValue(id, out EducationVideoMetadata? metadata))
                return null;
            if (!includeUnpublished && !metadata.IsPublished)
                return null;
            return ToItem(metadata);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<EducationVideoResult> UploadAsync(
        string? title,
        string? description,
        Stream fileStream,
        string originalFileName,
        CancellationToken cancellationToken)
    {
        title = SanitizeRichTextHtml(title);
        description = SanitizeRichTextHtml(description);
        string titlePlainText = StripTags(title);
        if (titlePlainText.Length is < 2 or > 80)
            return EducationVideoResult.Fail("제목은 2~80자로 입력해 주세요.");
        if (title.Length > TitleMaxLength)
            return EducationVideoResult.Fail("제목 서식(색상 범위)이 너무 깁니다. 색상 적용 범위를 줄여주세요.");
        if (description.Length > DescriptionMaxLength)
            return EducationVideoResult.Fail($"설명은 {DescriptionMaxLength}자 이하로 입력해 주세요.");

        string extension = Path.GetExtension(originalFileName).ToLowerInvariant();
        if (string.IsNullOrEmpty(extension) || !AllowedExtensions.Contains(extension))
            return EducationVideoResult.Fail("mp4, webm, mov, m4v 형식의 영상 파일만 업로드할 수 있습니다.");

        Directory.CreateDirectory(_videosPath);
        string id = Guid.NewGuid().ToString("N")[..12];
        string fileName = id + extension;
        string path = Path.Combine(_videosPath, fileName);
        long size;
        try
        {
            await using FileStream output = File.Create(path);
            await fileStream.CopyToAsync(output, cancellationToken);
            size = output.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "교육 영상 저장 실패: {FileName}", fileName);
            return EducationVideoResult.Fail("영상 파일을 저장하지 못했습니다. 잠시 후 다시 시도해 주세요.");
        }

        var metadata = new EducationVideoMetadata(id, title, description, DateTimeOffset.Now, fileName, size, true, 0);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            _metadata[id] = metadata;
            await SaveAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        return EducationVideoResult.Ok(ToItem(metadata));
    }

    public async Task<EducationVideoResult> UpdateAsync(
        string id,
        string? title,
        string? description,
        bool isPublished,
        CancellationToken cancellationToken)
    {
        title = SanitizeRichTextHtml(title);
        description = SanitizeRichTextHtml(description);
        string titlePlainText = StripTags(title);
        if (titlePlainText.Length is < 2 or > 80)
            return EducationVideoResult.Fail("제목은 2~80자로 입력해 주세요.");
        if (title.Length > TitleMaxLength)
            return EducationVideoResult.Fail("제목 서식(색상 범위)이 너무 깁니다. 색상 적용 범위를 줄여주세요.");
        if (description.Length > DescriptionMaxLength)
            return EducationVideoResult.Fail($"설명은 {DescriptionMaxLength}자 이하로 입력해 주세요.");

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            if (!_metadata.TryGetValue(id, out EducationVideoMetadata? current))
                return EducationVideoResult.Fail("교육 영상을 찾을 수 없습니다.");

            EducationVideoMetadata updated = current with
            {
                Title = title,
                Description = description,
                IsPublished = isPublished
            };
            _metadata[id] = updated;
            await SaveAsync(cancellationToken);
            return EducationVideoResult.Ok(ToItem(updated));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<EducationVideoResult> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            if (!_metadata.TryGetValue(id, out EducationVideoMetadata? current))
                return EducationVideoResult.Fail("교육 영상을 찾을 수 없습니다.");

            string path = Path.Combine(_videosPath, current.FileName);
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "교육 영상 파일 삭제 실패: {FileName}", current.FileName);
            }

            _metadata.Remove(id);
            await SaveAsync(cancellationToken);
            return EducationVideoResult.Ok(ToItem(current));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> GetLocalVideoPathAsync(string id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            if (!_metadata.TryGetValue(id, out EducationVideoMetadata? metadata))
                return null;
            string path = Path.Combine(_videosPath, metadata.FileName);
            return File.Exists(path) ? path : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public static string BuildThumbnailSvg(EducationVideoItem video)
    {
        string title = WebUtility.HtmlEncode(StripTags(video.Title));
        string date = WebUtility.HtmlEncode(video.UploadedAt.ToLocalTime().ToString("yyyy.MM.dd"));
        return $$"""
            <svg xmlns="http://www.w3.org/2000/svg" width="800" height="450" viewBox="0 0 800 450">
              <defs>
                <linearGradient id="bg" x1="0" x2="1" y1="0" y2="1">
                  <stop offset="0" stop-color="#131a2e"/><stop offset="0.55" stop-color="#1c3a5e"/><stop offset="1" stop-color="#2f7f8f"/>
                </linearGradient>
              </defs>
              <rect width="800" height="450" rx="22" fill="url(#bg)"/>
              <rect x="40" y="36" width="112" height="30" rx="15" fill="#4f8cff"/><text x="96" y="56" text-anchor="middle" fill="white" font-family="Arial,sans-serif" font-size="14" font-weight="700">EDUCATION</text>
              <text x="40" y="115" fill="white" font-family="Arial,sans-serif" font-size="30" font-weight="700">{{title}}</text>
              <text x="40" y="151" fill="#b8bdd4" font-family="Arial,sans-serif" font-size="18">{{date}} · 에드가 해외선물아카데미</text>
            </svg>
            """;
    }

    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loaded)
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(_metadataPath)!);
        if (File.Exists(_metadataPath))
        {
            try
            {
                string json = await File.ReadAllTextAsync(_metadataPath, cancellationToken);
                _metadata = JsonSerializer.Deserialize<Dictionary<string, EducationVideoMetadata>>(json, JsonOptions)
                    ?? new Dictionary<string, EducationVideoMetadata>(StringComparer.OrdinalIgnoreCase);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "교육 영상 메타데이터를 읽지 못해 새로 시작합니다.");
            }
        }
        _loaded = true;
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(_metadataPath)!;
        Directory.CreateDirectory(directory);
        string temporary = _metadataPath + ".tmp";
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(_metadata, JsonOptions), cancellationToken);
        File.Move(temporary, _metadataPath, true);
    }

    private static EducationVideoItem ToItem(EducationVideoMetadata metadata) =>
        new(
            metadata.Id,
            metadata.Title,
            metadata.Description,
            metadata.UploadedAt,
            metadata.FileSizeBytes,
            metadata.IsPublished,
            metadata.ViewCount,
            $"/api/education/videos/{metadata.Id}/video",
            $"/api/education/videos/{metadata.Id}/thumbnail.svg");

    public async Task<EducationVideoResult> RegisterViewAsync(string id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            if (!_metadata.TryGetValue(id, out EducationVideoMetadata? current))
                return EducationVideoResult.Fail("교육 영상을 찾을 수 없습니다.");

            EducationVideoMetadata updated = current with { ViewCount = current.ViewCount + 1 };
            _metadata[id] = updated;
            await SaveAsync(cancellationToken);
            return EducationVideoResult.Ok(ToItem(updated));
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record EducationVideoMetadata(
        string Id,
        string Title,
        string Description,
        DateTimeOffset UploadedAt,
        string FileName,
        long FileSizeBytes,
        bool IsPublished,
        long ViewCount);
}
