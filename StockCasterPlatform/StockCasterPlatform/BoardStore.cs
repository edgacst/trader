using Microsoft.Data.Sqlite;

namespace StockCasterPlatform;

public static class BoardTypes
{
    public const string Profit = "profit";
    public const string Question = "question";
    public const string Notice = "notice";

    public static bool IsValid(string? value) => value == Profit || value == Question || value == Notice;

    public static string Label(string value) => value switch
    {
        Profit => "수익인증게시판",
        Notice => "공지사항",
        _ => "질문게시판"
    };
}

public sealed record BoardPostSummary(
    Guid Id,
    string Board,
    Guid AuthorId,
    string AuthorDisplayName,
    string Title,
    int ViewCount,
    int CommentCount,
    bool HasImage,
    DateTimeOffset CreatedAt);

public sealed record BoardPostPage(IReadOnlyList<BoardPostSummary> Items, int TotalCount, int Page, int PageSize);

public sealed record BoardComment(
    Guid Id,
    Guid PostId,
    Guid AuthorId,
    string AuthorDisplayName,
    string Content,
    DateTimeOffset CreatedAt);

public sealed record BoardPostDetail(
    Guid Id,
    string Board,
    Guid AuthorId,
    string AuthorDisplayName,
    string Title,
    string Content,
    IReadOnlyList<string> ImageUrls,
    int ViewCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<BoardComment> Comments);

public sealed record BoardResult(bool Success, string? Error)
{
    public static BoardResult Fail(string error) => new(false, error);
    public static readonly BoardResult Ok = new(true, null);
}

public sealed record BoardPostResult(bool Success, string? Error, BoardPostDetail? Post)
{
    public static BoardPostResult Fail(string error) => new(false, error, null);
    public static BoardPostResult Ok(BoardPostDetail post) => new(true, null, post);
}

public sealed record BoardCommentResult(bool Success, string? Error, BoardComment? Comment)
{
    public static BoardCommentResult Fail(string error) => new(false, error, null);
    public static BoardCommentResult Ok(BoardComment comment) => new(true, null, comment);
}

// 수익인증게시판 / 질문게시판을 위한 저장소.
// 회원 데이터와 같은 SQLite 파일(stockcaster.db)에 테이블을 추가해서 관리하고,
// 첨부 이미지는 교육 영상과 같은 방식으로 App_Data 아래에 실제 파일로 저장한 뒤
// 인증된 요청에서만 내려주는 API를 통해 서빙한다(정적 파일로 직접 노출하지 않음).
public sealed class BoardStore
{
    private static readonly string[] AllowedImageExtensions = [".jpg", ".jpeg", ".png", ".gif", ".webp"];
    private const int MaxImagesPerPost = 5;
    private const long MaxImageBytes = 8 * 1024 * 1024;

    private readonly SemaphoreSlim _initializationGate = new(1, 1);
    private readonly string _databasePath;
    private readonly string _imagesPath;
    private readonly ILogger<BoardStore> _logger;
    private bool _initialized;

    public BoardStore(IWebHostEnvironment environment, ILogger<BoardStore> logger)
    {
        _logger = logger;
        string dataDirectory = Path.Combine(environment.ContentRootPath, "App_Data");
        _databasePath = Path.Combine(dataDirectory, "stockcaster.db");
        _imagesPath = Path.Combine(dataDirectory, "board-images");
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
            return;

        await _initializationGate.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
            Directory.CreateDirectory(_imagesPath);

            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = """
                    PRAGMA journal_mode = WAL;
                    PRAGMA foreign_keys = ON;
                    CREATE TABLE IF NOT EXISTS BoardPosts (
                        Id TEXT PRIMARY KEY,
                        Board TEXT NOT NULL CHECK (Board IN ('profit', 'question', 'notice')),
                        AuthorId TEXT NOT NULL,
                        AuthorDisplayName TEXT NOT NULL,
                        Title TEXT NOT NULL,
                        Content TEXT NOT NULL,
                        ViewCount INTEGER NOT NULL DEFAULT 0,
                        CommentCount INTEGER NOT NULL DEFAULT 0,
                        CreatedAt TEXT NOT NULL,
                        UpdatedAt TEXT NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS IX_BoardPosts_Board ON BoardPosts (Board, CreatedAt);
                    CREATE TABLE IF NOT EXISTS BoardPostImages (
                        Id TEXT PRIMARY KEY,
                        PostId TEXT NOT NULL REFERENCES BoardPosts (Id) ON DELETE CASCADE,
                        FileName TEXT NOT NULL,
                        SortOrder INTEGER NOT NULL DEFAULT 0
                    );
                    CREATE INDEX IF NOT EXISTS IX_BoardPostImages_PostId ON BoardPostImages (PostId);
                    CREATE TABLE IF NOT EXISTS BoardComments (
                        Id TEXT PRIMARY KEY,
                        PostId TEXT NOT NULL REFERENCES BoardPosts (Id) ON DELETE CASCADE,
                        AuthorId TEXT NOT NULL,
                        AuthorDisplayName TEXT NOT NULL,
                        Content TEXT NOT NULL,
                        CreatedAt TEXT NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS IX_BoardComments_PostId ON BoardComments (PostId, CreatedAt);
                    """;
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            // 기존에 운영 중인 DB에는 BoardPosts.Board 컬럼에 'profit'/'question'만
            // 허용하는 CHECK 제약이 이미 남아 있을 수 있다. CREATE TABLE IF NOT EXISTS는
            // 기존 테이블을 건드리지 않으므로, 공지사항('notice')을 쓸 수 있도록 옛
            // 제약이 감지되면 테이블을 새 스키마로 한 번만 재구성한다.
            await MigrateBoardTypeCheckAsync(connection, cancellationToken);

            _initialized = true;
        }
        finally
        {
            _initializationGate.Release();
        }
    }

    private static async Task MigrateBoardTypeCheckAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        string? existingSql;
        await using (SqliteCommand schemaCommand = connection.CreateCommand())
        {
            schemaCommand.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'BoardPosts'";
            existingSql = (await schemaCommand.ExecuteScalarAsync(cancellationToken)) as string;
        }

        if (existingSql is null || existingSql.Contains("'notice'", StringComparison.OrdinalIgnoreCase))
            return; // 새로 만든 테이블이거나 이미 마이그레이션된 테이블.

        await using (SqliteCommand pragmaOff = connection.CreateCommand())
        {
            pragmaOff.CommandText = "PRAGMA foreign_keys = OFF;";
            await pragmaOff.ExecuteNonQueryAsync(cancellationToken);
        }

        await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            // 주의: BoardPostImages/BoardComments가 "REFERENCES BoardPosts"로 참조하고
            // 있기 때문에, 지금 쓰고 있는 BoardPosts 테이블 자체를 RENAME하면 SQLite가
            // (legacy_alter_table이 꺼져 있는 기본 설정에서) 자식 테이블의 REFERENCES
            // 문구를 새 이름으로 자동으로 고쳐버려 관계가 끊어진다. 그래서 반대 순서로
            // 진행한다: 새 스키마 테이블을 임시 이름으로 먼저 만들고, 데이터를 옮긴 뒤,
            // 기존 BoardPosts를 DROP하고 나서야 임시 테이블을 BoardPosts로 RENAME한다 —
            // 이 시점엔 "BoardPosts_new"를 참조하는 테이블이 없으므로 자동 재작성이
            // 일어나지 않고, 자식 테이블의 기존 "REFERENCES BoardPosts" 문구가 새로
            // 만들어진 BoardPosts를 그대로 가리키게 된다.
            await using (SqliteCommand migrateCommand = connection.CreateCommand())
            {
                migrateCommand.Transaction = transaction;
                migrateCommand.CommandText = """
                    CREATE TABLE BoardPosts_new (
                        Id TEXT PRIMARY KEY,
                        Board TEXT NOT NULL CHECK (Board IN ('profit', 'question', 'notice')),
                        AuthorId TEXT NOT NULL,
                        AuthorDisplayName TEXT NOT NULL,
                        Title TEXT NOT NULL,
                        Content TEXT NOT NULL,
                        ViewCount INTEGER NOT NULL DEFAULT 0,
                        CommentCount INTEGER NOT NULL DEFAULT 0,
                        CreatedAt TEXT NOT NULL,
                        UpdatedAt TEXT NOT NULL
                    );
                    INSERT INTO BoardPosts_new SELECT Id, Board, AuthorId, AuthorDisplayName, Title, Content, ViewCount, CommentCount, CreatedAt, UpdatedAt FROM BoardPosts;
                    DROP TABLE BoardPosts;
                    ALTER TABLE BoardPosts_new RENAME TO BoardPosts;
                    CREATE INDEX IF NOT EXISTS IX_BoardPosts_Board ON BoardPosts (Board, CreatedAt);
                    """;
                await migrateCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
        finally
        {
            await using SqliteCommand pragmaOn = connection.CreateCommand();
            pragmaOn.CommandText = "PRAGMA foreign_keys = ON;";
            await pragmaOn.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public async Task<BoardPostPage> GetPostsAsync(string board, int page, int pageSize, CancellationToken cancellationToken)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 50);
        int offset = (page - 1) * pageSize;

        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        int totalCount;
        await using (SqliteCommand countCommand = connection.CreateCommand())
        {
            countCommand.CommandText = "SELECT COUNT(*) FROM BoardPosts WHERE Board = $board";
            countCommand.Parameters.AddWithValue("$board", board);
            totalCount = Convert.ToInt32(await countCommand.ExecuteScalarAsync(cancellationToken) ?? 0L);
        }

        var items = new List<BoardPostSummary>();
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT p.Id, p.Board, p.AuthorId, p.AuthorDisplayName, p.Title, p.ViewCount, p.CommentCount, p.CreatedAt,
                       EXISTS(SELECT 1 FROM BoardPostImages i WHERE i.PostId = p.Id) AS HasImage
                FROM BoardPosts p
                WHERE p.Board = $board
                ORDER BY p.CreatedAt DESC
                LIMIT $limit OFFSET $offset
                """;
            command.Parameters.AddWithValue("$board", board);
            command.Parameters.AddWithValue("$limit", pageSize);
            command.Parameters.AddWithValue("$offset", offset);
            await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(new BoardPostSummary(
                    Guid.Parse(reader.GetString(0)),
                    reader.GetString(1),
                    Guid.Parse(reader.GetString(2)),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetInt32(5),
                    reader.GetInt32(6),
                    reader.GetInt64(8) != 0,
                    DateTimeOffset.Parse(reader.GetString(7))));
            }
        }

        return new BoardPostPage(items, totalCount, page, pageSize);
    }

    public async Task<BoardPostDetail?> GetPostAsync(Guid id, bool incrementView, CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        if (incrementView)
        {
            await using SqliteCommand incrementCommand = connection.CreateCommand();
            incrementCommand.CommandText = "UPDATE BoardPosts SET ViewCount = ViewCount + 1 WHERE Id = $id";
            incrementCommand.Parameters.AddWithValue("$id", id.ToString());
            await incrementCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        Guid authorId;
        string board, authorName, title, content;
        int viewCount;
        DateTimeOffset createdAt, updatedAt;
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT Board, AuthorId, AuthorDisplayName, Title, Content, ViewCount, CreatedAt, UpdatedAt
                FROM BoardPosts WHERE Id = $id
                """;
            command.Parameters.AddWithValue("$id", id.ToString());
            await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return null;

            board = reader.GetString(0);
            authorId = Guid.Parse(reader.GetString(1));
            authorName = reader.GetString(2);
            title = reader.GetString(3);
            content = reader.GetString(4);
            viewCount = reader.GetInt32(5);
            createdAt = DateTimeOffset.Parse(reader.GetString(6));
            updatedAt = DateTimeOffset.Parse(reader.GetString(7));
        }

        var imageUrls = new List<string>();
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT FileName FROM BoardPostImages WHERE PostId = $id ORDER BY SortOrder";
            command.Parameters.AddWithValue("$id", id.ToString());
            await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                imageUrls.Add($"/api/board/images/{reader.GetString(0)}");
        }

        var comments = new List<BoardComment>();
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT Id, AuthorId, AuthorDisplayName, Content, CreatedAt
                FROM BoardComments WHERE PostId = $id ORDER BY CreatedAt ASC
                """;
            command.Parameters.AddWithValue("$id", id.ToString());
            await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                comments.Add(new BoardComment(
                    Guid.Parse(reader.GetString(0)),
                    id,
                    Guid.Parse(reader.GetString(1)),
                    reader.GetString(2),
                    reader.GetString(3),
                    DateTimeOffset.Parse(reader.GetString(4))));
            }
        }

        return new BoardPostDetail(id, board, authorId, authorName, title, content, imageUrls, viewCount, createdAt, updatedAt, comments);
    }

    public async Task<BoardPostResult> CreateAsync(
        string board,
        Guid authorId,
        string authorDisplayName,
        string? title,
        string? content,
        IReadOnlyList<(Stream Stream, string FileName)> images,
        CancellationToken cancellationToken)
    {
        if (!BoardTypes.IsValid(board))
            return BoardPostResult.Fail("게시판 종류가 올바르지 않습니다.");

        title = (title ?? string.Empty).Trim();
        content = (content ?? string.Empty).Trim();
        if (title.Length is < 2 or > 100)
            return BoardPostResult.Fail("제목은 2~100자로 입력해 주세요.");
        if (content.Length is < 2 or > 5000)
            return BoardPostResult.Fail("내용은 2~5000자로 입력해 주세요.");
        if (images.Count > MaxImagesPerPost)
            return BoardPostResult.Fail($"이미지는 최대 {MaxImagesPerPost}장까지 첨부할 수 있습니다.");

        var savedFileNames = new List<string>();
        try
        {
            foreach ((Stream stream, string fileName) in images)
            {
                string extension = Path.GetExtension(fileName).ToLowerInvariant();
                if (string.IsNullOrEmpty(extension) || !AllowedImageExtensions.Contains(extension))
                {
                    foreach (string savedName in savedFileNames)
                        TryDeleteImageFile(savedName);
                    return BoardPostResult.Fail("jpg, png, gif, webp 형식의 이미지만 첨부할 수 있습니다.");
                }

                string newFileName = Guid.NewGuid().ToString("N") + extension;
                string path = Path.Combine(_imagesPath, newFileName);
                await using (FileStream output = File.Create(path))
                {
                    await stream.CopyToAsync(output, cancellationToken);
                    if (output.Length > MaxImageBytes)
                    {
                        output.Close();
                        File.Delete(path);
                        foreach (string savedName in savedFileNames)
                            TryDeleteImageFile(savedName);
                        return BoardPostResult.Fail("이미지 한 장의 크기는 8MB 이하여야 합니다.");
                    }
                }
                savedFileNames.Add(newFileName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "게시판 이미지 저장 실패");
            foreach (string savedName in savedFileNames)
                TryDeleteImageFile(savedName);
            return BoardPostResult.Fail("이미지를 저장하지 못했습니다. 잠시 후 다시 시도해 주세요.");
        }

        Guid postId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.Now;

        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO BoardPosts (Id, Board, AuthorId, AuthorDisplayName, Title, Content, ViewCount, CommentCount, CreatedAt, UpdatedAt)
                    VALUES ($id, $board, $authorId, $authorName, $title, $content, 0, 0, $createdAt, $updatedAt)
                    """;
                command.Parameters.AddWithValue("$id", postId.ToString());
                command.Parameters.AddWithValue("$board", board);
                command.Parameters.AddWithValue("$authorId", authorId.ToString());
                command.Parameters.AddWithValue("$authorName", authorDisplayName);
                command.Parameters.AddWithValue("$title", title);
                command.Parameters.AddWithValue("$content", content);
                command.Parameters.AddWithValue("$createdAt", now.ToString("O"));
                command.Parameters.AddWithValue("$updatedAt", now.ToString("O"));
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            for (int index = 0; index < savedFileNames.Count; index++)
            {
                await using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO BoardPostImages (Id, PostId, FileName, SortOrder) VALUES ($id, $postId, $fileName, $sortOrder)
                    """;
                command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString());
                command.Parameters.AddWithValue("$postId", postId.ToString());
                command.Parameters.AddWithValue("$fileName", savedFileNames[index]);
                command.Parameters.AddWithValue("$sortOrder", index);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            foreach (string savedName in savedFileNames)
                TryDeleteImageFile(savedName);
            throw;
        }

        BoardPostDetail? created = await GetPostAsync(postId, false, cancellationToken);
        return created is null ? BoardPostResult.Fail("게시글을 저장했지만 불러오지 못했습니다.") : BoardPostResult.Ok(created);
    }

    public async Task<BoardResult> UpdatePostAsync(
        Guid id,
        Guid actorId,
        bool actorIsAdmin,
        string? title,
        string? content,
        CancellationToken cancellationToken)
    {
        title = (title ?? string.Empty).Trim();
        content = (content ?? string.Empty).Trim();
        if (title.Length is < 2 or > 100)
            return BoardResult.Fail("제목은 2~100자로 입력해 주세요.");
        if (content.Length is < 2 or > 5000)
            return BoardResult.Fail("내용은 2~5000자로 입력해 주세요.");

        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        Guid? authorId = await GetPostAuthorIdAsync(connection, id, cancellationToken);
        if (authorId is null)
            return BoardResult.Fail("게시글을 찾을 수 없습니다.");
        if (authorId.Value != actorId && !actorIsAdmin)
            return BoardResult.Fail("본인이 작성한 글만 수정할 수 있습니다.");

        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE BoardPosts SET Title = $title, Content = $content, UpdatedAt = $updatedAt WHERE Id = $id";
        command.Parameters.AddWithValue("$id", id.ToString());
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$content", content);
        command.Parameters.AddWithValue("$updatedAt", DateTimeOffset.Now.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
        return BoardResult.Ok;
    }

    public async Task<BoardResult> DeletePostAsync(Guid id, Guid actorId, bool actorIsAdmin, CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        Guid? authorId = await GetPostAuthorIdAsync(connection, id, cancellationToken);
        if (authorId is null)
            return BoardResult.Fail("게시글을 찾을 수 없습니다.");
        if (authorId.Value != actorId && !actorIsAdmin)
            return BoardResult.Fail("본인이 작성한 글만 삭제할 수 있습니다.");

        var fileNames = new List<string>();
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT FileName FROM BoardPostImages WHERE PostId = $id";
            command.Parameters.AddWithValue("$id", id.ToString());
            await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                fileNames.Add(reader.GetString(0));
        }

        // SQLite의 ON DELETE CASCADE는 연결마다 PRAGMA foreign_keys = ON을 다시 설정해야
        // 동작하므로, 매 요청마다 새 연결을 여는 이 구조에서는 안전하게 자식 행을 직접 지운다.
        await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM BoardComments WHERE PostId = $id";
            command.Parameters.AddWithValue("$id", id.ToString());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM BoardPostImages WHERE PostId = $id";
            command.Parameters.AddWithValue("$id", id.ToString());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM BoardPosts WHERE Id = $id";
            command.Parameters.AddWithValue("$id", id.ToString());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);

        foreach (string fileName in fileNames)
            TryDeleteImageFile(fileName);

        return BoardResult.Ok;
    }

    public async Task<BoardCommentResult> AddCommentAsync(
        Guid postId,
        Guid authorId,
        string authorDisplayName,
        string? content,
        CancellationToken cancellationToken)
    {
        content = (content ?? string.Empty).Trim();
        if (content.Length is < 1 or > 1000)
            return BoardCommentResult.Fail("댓글은 1~1000자로 입력해 주세요.");

        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        Guid? postExists = await GetPostAuthorIdAsync(connection, postId, cancellationToken);
        if (postExists is null)
            return BoardCommentResult.Fail("게시글을 찾을 수 없습니다.");

        Guid commentId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.Now;
        await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO BoardComments (Id, PostId, AuthorId, AuthorDisplayName, Content, CreatedAt)
                VALUES ($id, $postId, $authorId, $authorName, $content, $createdAt)
                """;
            command.Parameters.AddWithValue("$id", commentId.ToString());
            command.Parameters.AddWithValue("$postId", postId.ToString());
            command.Parameters.AddWithValue("$authorId", authorId.ToString());
            command.Parameters.AddWithValue("$authorName", authorDisplayName);
            command.Parameters.AddWithValue("$content", content);
            command.Parameters.AddWithValue("$createdAt", now.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "UPDATE BoardPosts SET CommentCount = CommentCount + 1 WHERE Id = $postId";
            command.Parameters.AddWithValue("$postId", postId.ToString());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);

        return BoardCommentResult.Ok(new BoardComment(commentId, postId, authorId, authorDisplayName, content, now));
    }

    public async Task<BoardResult> DeleteCommentAsync(Guid commentId, Guid actorId, bool actorIsAdmin, CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        Guid postId;
        Guid commentAuthorId;
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT PostId, AuthorId FROM BoardComments WHERE Id = $id";
            command.Parameters.AddWithValue("$id", commentId.ToString());
            await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return BoardResult.Fail("댓글을 찾을 수 없습니다.");
            postId = Guid.Parse(reader.GetString(0));
            commentAuthorId = Guid.Parse(reader.GetString(1));
        }

        if (commentAuthorId != actorId && !actorIsAdmin)
            return BoardResult.Fail("본인이 작성한 댓글만 삭제할 수 있습니다.");

        await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM BoardComments WHERE Id = $id";
            command.Parameters.AddWithValue("$id", commentId.ToString());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "UPDATE BoardPosts SET CommentCount = CASE WHEN CommentCount > 0 THEN CommentCount - 1 ELSE 0 END WHERE Id = $postId";
            command.Parameters.AddWithValue("$postId", postId.ToString());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);

        return BoardResult.Ok;
    }

    public string? ResolveImagePath(string fileName)
    {
        if (fileName.Contains('/', StringComparison.Ordinal) || fileName.Contains('\\', StringComparison.Ordinal) || fileName.Contains("..", StringComparison.Ordinal))
            return null;
        string path = Path.Combine(_imagesPath, fileName);
        return File.Exists(path) ? path : null;
    }

    private void TryDeleteImageFile(string fileName)
    {
        try
        {
            string path = Path.Combine(_imagesPath, fileName);
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "게시판 이미지 파일 삭제 실패: {FileName}", fileName);
        }
    }

    private static async Task<Guid?> GetPostAuthorIdAsync(SqliteConnection connection, Guid postId, CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT AuthorId FROM BoardPosts WHERE Id = $id";
        command.Parameters.AddWithValue("$id", postId.ToString());
        object? result = await command.ExecuteScalarAsync(cancellationToken);
        return result is string text ? Guid.Parse(text) : null;
    }

    private SqliteConnection CreateConnection()
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true,
            DefaultTimeout = 5
        };
        return new SqliteConnection(builder.ToString());
    }
}
