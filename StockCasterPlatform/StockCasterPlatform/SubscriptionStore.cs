using Microsoft.Data.Sqlite;

namespace StockCasterPlatform;

// 정회원(유료) 구독 플랜의 단일 기준 정보. 가격·기간이 여기 한 곳에만 정의되어
// 있으므로, 프론트엔드(subscribe.js)가 보내는 PlanKey만 신뢰하고 금액/기간은
// 항상 이 서버 쪽 카탈로그에서 다시 조회해서 사용한다(클라이언트가 금액을
// 조작해서 보낼 수 없도록).
public sealed record SubscriptionPlanInfo(string Key, string Label, long AmountWon, int DurationMonths, IReadOnlyList<string> Benefits)
{
    public string AmountDisplay => $"{AmountWon:N0}원";
}

public static class SubscriptionPlans
{
    public static readonly SubscriptionPlanInfo Light = new(
        "Light", "라이트회원", 550_000, 1,
        ["실시간 라이브방송 1개월", "실시간 챠트교육", "교육영상보기", "챠트보기"]);

    public static readonly SubscriptionPlanInfo Blue = new(
        "Blue", "블루회원", 1_350_000, 3,
        ["실시간 라이브방송 3개월", "실시간 챠트교육", "교육영상보기", "챠트보기"]);

    public static readonly SubscriptionPlanInfo Diamond = new(
        "Diamond", "다이아몬드회원", 2_310_000, 6,
        ["실시간 라이브 6개월", "실시간 챠트교육", "교육영상보기", "챠트보기"]);

    public static readonly SubscriptionPlanInfo Premium = new(
        "Premium", "프리미엄회원", 5_500_000, 12,
        ["실시간 라이브 1년", "파트너회원 자격", "개별 PC 챠트설정", "1:1 대면 챠트교육(1일)", "90% 이상 승률 비법 책자 증정(예정)"]);

    public static readonly IReadOnlyList<SubscriptionPlanInfo> All = [Light, Blue, Diamond, Premium];

    public static SubscriptionPlanInfo? Find(string? key) =>
        All.FirstOrDefault(plan => plan.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
}

public static class SubscriptionRequestStatus
{
    public const string Pending = "Pending";
    public const string Confirmed = "Confirmed";
    public const string Rejected = "Rejected";
}

public sealed record SubscriptionRequest(
    Guid Id,
    Guid MemberId,
    string MemberDisplayName,
    string MemberUsername,
    string PlanKey,
    string PlanLabel,
    long AmountWon,
    int DurationMonths,
    string Status,
    DateTimeOffset RequestedAt,
    DateTimeOffset? DecidedAt);

public sealed record SubscriptionRequestResult(bool Success, string? Error, SubscriptionRequest? Request)
{
    public static SubscriptionRequestResult Fail(string error) => new(false, error, null);
    public static SubscriptionRequestResult Ok(SubscriptionRequest request) => new(true, null, request);
}

// 무통장입금(계좌이체) 구독 신청/승인 내역을 저장한다. 회원 데이터와 같은
// SQLite 파일(stockcaster.db)에 테이블만 추가하는 방식으로, MemberStore/BoardStore와
// 동일한 패턴을 따른다.
public sealed class SubscriptionStore
{
    private readonly SemaphoreSlim _initializationGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly string _databasePath;
    private readonly ILogger<SubscriptionStore> _logger;
    private bool _initialized;

    public SubscriptionStore(IWebHostEnvironment environment, ILogger<SubscriptionStore> logger)
    {
        _logger = logger;
        string dataDirectory = Path.Combine(environment.ContentRootPath, "App_Data");
        _databasePath = Path.Combine(dataDirectory, "stockcaster.db");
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

            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS SubscriptionRequests (
                    Id TEXT PRIMARY KEY,
                    MemberId TEXT NOT NULL,
                    MemberDisplayName TEXT NOT NULL,
                    MemberUsername TEXT NOT NULL,
                    PlanKey TEXT NOT NULL,
                    PlanLabel TEXT NOT NULL,
                    AmountWon INTEGER NOT NULL,
                    DurationMonths INTEGER NOT NULL,
                    Status TEXT NOT NULL DEFAULT 'Pending',
                    RequestedAt TEXT NOT NULL,
                    DecidedAt TEXT NULL
                );
                CREATE INDEX IF NOT EXISTS IX_SubscriptionRequests_Status ON SubscriptionRequests (Status, RequestedAt);
                CREATE INDEX IF NOT EXISTS IX_SubscriptionRequests_MemberId ON SubscriptionRequests (MemberId, RequestedAt);
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);

            _initialized = true;
            _logger.LogInformation("구독 신청 SQLite 테이블을 준비했습니다.");
        }
        finally
        {
            _initializationGate.Release();
        }
    }

    // 회원이 "입금 신청하기"를 누르면 대기(Pending) 상태의 신청 건을 하나 만든다.
    // 같은 회원이 이미 대기 중인 신청이 있으면 중복 신청을 막는다.
    public async Task<SubscriptionRequestResult> CreateAsync(
        Guid memberId,
        string memberDisplayName,
        string memberUsername,
        SubscriptionPlanInfo plan,
        CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);

            await using (SqliteCommand duplicateCommand = connection.CreateCommand())
            {
                duplicateCommand.CommandText = "SELECT COUNT(*) FROM SubscriptionRequests WHERE MemberId = $memberId AND Status = 'Pending'";
                duplicateCommand.Parameters.AddWithValue("$memberId", memberId.ToString("D"));
                if (Convert.ToInt32(await duplicateCommand.ExecuteScalarAsync(cancellationToken)) > 0)
                    return SubscriptionRequestResult.Fail("이미 확인 대기 중인 신청 내역이 있습니다. 입금 확인 후 다시 신청해 주세요.");
            }

            var request = new SubscriptionRequest(
                Guid.NewGuid(),
                memberId,
                memberDisplayName,
                memberUsername,
                plan.Key,
                plan.Label,
                plan.AmountWon,
                plan.DurationMonths,
                SubscriptionRequestStatus.Pending,
                DateTimeOffset.Now,
                null);

            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO SubscriptionRequests
                    (Id, MemberId, MemberDisplayName, MemberUsername, PlanKey, PlanLabel, AmountWon, DurationMonths, Status, RequestedAt, DecidedAt)
                VALUES
                    ($id, $memberId, $memberDisplayName, $memberUsername, $planKey, $planLabel, $amountWon, $durationMonths, $status, $requestedAt, NULL)
                """;
            command.Parameters.AddWithValue("$id", request.Id.ToString("D"));
            command.Parameters.AddWithValue("$memberId", request.MemberId.ToString("D"));
            command.Parameters.AddWithValue("$memberDisplayName", request.MemberDisplayName);
            command.Parameters.AddWithValue("$memberUsername", request.MemberUsername);
            command.Parameters.AddWithValue("$planKey", request.PlanKey);
            command.Parameters.AddWithValue("$planLabel", request.PlanLabel);
            command.Parameters.AddWithValue("$amountWon", request.AmountWon);
            command.Parameters.AddWithValue("$durationMonths", request.DurationMonths);
            command.Parameters.AddWithValue("$status", request.Status);
            command.Parameters.AddWithValue("$requestedAt", request.RequestedAt.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);

            return SubscriptionRequestResult.Ok(request);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<IReadOnlyList<SubscriptionRequest>> GetAllAsync(CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, MemberId, MemberDisplayName, MemberUsername, PlanKey, PlanLabel, AmountWon, DurationMonths, Status, RequestedAt, DecidedAt
            FROM SubscriptionRequests
            ORDER BY CASE Status WHEN 'Pending' THEN 0 ELSE 1 END, RequestedAt DESC
            """;
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<SubscriptionRequest>();
        while (await reader.ReadAsync(cancellationToken))
            results.Add(ReadRequest(reader));
        return results;
    }

    public async Task<SubscriptionRequest?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, MemberId, MemberDisplayName, MemberUsername, PlanKey, PlanLabel, AmountWon, DurationMonths, Status, RequestedAt, DecidedAt
            FROM SubscriptionRequests WHERE Id = $id LIMIT 1
            """;
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadRequest(reader) : null;
    }

    // 관리자가 입금 확인/거절 처리를 할 때 호출한다. 이미 처리된(Pending이 아닌)
    // 신청 건은 다시 처리할 수 없도록 막는다. 실제 등급 부여(MemberStore.GrantSubscriptionAsync
    // 호출)는 Program.cs 엔드포인트에서 이 메서드 성공 이후에 이어서 수행한다.
    public async Task<SubscriptionRequestResult> SetStatusAsync(Guid id, string status, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);

            SubscriptionRequest? current = await FindAsync(id, cancellationToken);
            if (current is null)
                return SubscriptionRequestResult.Fail("신청 내역을 찾을 수 없습니다.");
            if (current.Status != SubscriptionRequestStatus.Pending)
                return SubscriptionRequestResult.Fail("이미 처리된 신청 내역입니다.");

            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE SubscriptionRequests SET Status = $status, DecidedAt = $decidedAt WHERE Id = $id";
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$decidedAt", DateTimeOffset.Now.ToString("O"));
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken);

            SubscriptionRequest? updated = await FindAsync(id, cancellationToken);
            return updated is null
                ? SubscriptionRequestResult.Fail("신청 내역을 갱신하지 못했습니다.")
                : SubscriptionRequestResult.Ok(updated);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static SubscriptionRequest ReadRequest(SqliteDataReader reader) => new(
        Guid.Parse(reader.GetString(0)),
        Guid.Parse(reader.GetString(1)),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.GetInt64(6),
        reader.GetInt32(7),
        reader.GetString(8),
        DateTimeOffset.Parse(reader.GetString(9), null, System.Globalization.DateTimeStyles.RoundtripKind),
        reader.IsDBNull(10) ? null : DateTimeOffset.Parse(reader.GetString(10), null, System.Globalization.DateTimeStyles.RoundtripKind));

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
