using System.Net.Http.Json;
using System.Security.Cryptography;

namespace StockCasterPlatform;

public sealed record BroadcastCredentials(string Username, string Password)
{
    public string StreamKey => $"live?user={Username}&pass={Password}";
}

public sealed class BroadcastSecurityService
{
    private const string PublisherUsername = "stockcaster";
    private const string PublishKeySetting = "broadcast-publish-key";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly MemberStore _memberStore;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<BroadcastSecurityService> _logger;

    public BroadcastSecurityService(
        MemberStore memberStore,
        IHttpClientFactory httpClientFactory,
        ILogger<BroadcastSecurityService> logger)
    {
        _memberStore = memberStore;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<BroadcastCredentials> GetCredentialsAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await GetOrCreateCoreAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BroadcastCredentials> RotateAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            BroadcastCredentials previous = await GetOrCreateCoreAsync(cancellationToken);
            var updated = new BroadcastCredentials(PublisherUsername, GenerateKey());
            await _memberStore.SetSettingAsync(PublishKeySetting, updated.Password, cancellationToken);

            try
            {
                await ApplyToRunningServerCoreAsync(updated, cancellationToken);
                _logger.LogInformation("RTMP 송출 보안키를 재발급했습니다.");
                return updated;
            }
            catch
            {
                await _memberStore.SetSettingAsync(PublishKeySetting, previous.Password, CancellationToken.None);
                try
                {
                    await ApplyToRunningServerCoreAsync(previous, CancellationToken.None);
                }
                catch (Exception rollbackException)
                {
                    _logger.LogError(rollbackException, "RTMP 송출 보안키 롤백에 실패했습니다.");
                }
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ApplyToRunningServerAsync(CancellationToken cancellationToken)
    {
        BroadcastCredentials credentials = await GetCredentialsAsync(cancellationToken);
        await ApplyToRunningServerCoreAsync(credentials, cancellationToken);
    }

    private async Task<BroadcastCredentials> GetOrCreateCoreAsync(CancellationToken cancellationToken)
    {
        string? key = await _memberStore.GetSettingAsync(PublishKeySetting, cancellationToken);
        if (string.IsNullOrWhiteSpace(key))
        {
            key = GenerateKey();
            await _memberStore.SetSettingAsync(PublishKeySetting, key, cancellationToken);
            _logger.LogInformation("최초 RTMP 송출 보안키를 생성했습니다.");
        }
        return new BroadcastCredentials(PublisherUsername, key);
    }

    private async Task ApplyToRunningServerCoreAsync(BroadcastCredentials credentials, CancellationToken cancellationToken)
    {
        var payload = new
        {
            authInternalUsers = BuildAuthUsers(credentials)
        };
        HttpClient client = _httpClientFactory.CreateClient("MediaApi");
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/v3/config/global/patch")
        {
            Content = JsonContent.Create(payload)
        };
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            string detail = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"방송 서버에 보안키를 적용하지 못했습니다: {(int)response.StatusCode} {detail}");
        }
    }

    // mediamtx.yml 파일의 authInternalUsers와 반드시 같은 권한 목록을 유지해야 한다.
    // (서버가 이미 떠 있는 상태로 재시작되거나 방송 보안키를 재발급할 때 이 목록이
    // MediaMTX의 실행 중인 설정을 통째로 덮어쓰는데, 예전엔 이 목록에 live-webrtc
    // 권한이 빠져 있어서 원격 저지연 WebRTC 중계가 계속 401로 거부되는 원인이 됐다.)
    public static object[] BuildAuthUsers(BroadcastCredentials credentials) =>
    [
        new
        {
            user = credentials.Username,
            pass = credentials.Password,
            ips = Array.Empty<string>(),
            permissions = new[]
            {
                new { action = "publish", path = "live" },
                new { action = "publish", path = "live-webrtc" }
            }
        },
        new
        {
            user = "any",
            pass = string.Empty,
            ips = Array.Empty<string>(),
            permissions = new[]
            {
                new { action = "read", path = "live" },
                new { action = "read", path = "live-webrtc" },
                new { action = "playback", path = "live" }
            }
        },
        new
        {
            user = "any",
            pass = string.Empty,
            ips = new[] { "127.0.0.1", "::1" },
            permissions = new[]
            {
                new { action = "publish", path = "live-webrtc" }
            }
        },
        new
        {
            user = "any",
            pass = string.Empty,
            ips = new[] { "127.0.0.1", "::1" },
            permissions = new[]
            {
                new { action = "api", path = string.Empty },
                new { action = "metrics", path = string.Empty },
                new { action = "pprof", path = string.Empty }
            }
        }
    ];

    private static string GenerateKey()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(24);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
