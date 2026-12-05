using Microsoft.Data.Sqlite;

namespace StockCasterPlatform;

// 추천인 적립금 비율. 추천을 받아 가입한 회원의 구독(계좌이체) 신청이 관리자
// 승인(Confirmed)되는 시점마다, 그 결제 금액의 이 비율만큼을 추천인에게
// 자동으로 적립한다. SubscriptionPlans(SubscriptionStore.cs)와 마찬가지로
// 서버 쪽 단일 기준값만 신뢰한다.
public static class ReferralSettings
{
    public const decimal CommissionRate = 0.10m;
}

public static class ReferralPayoutStatus
{
    public const string Pending = "Pending";
    public const string Completed = "Completed";
    public const string Rejected = "Rejected";
}

// 추천 적립 1건(= 피추천인의 구독 신청 1건이 승인될 때마다 생성). SubscriptionRequestId에
// UNIQUE 제약을 걸어서, 같은 구독 신청 건으로 중복 적립되는 일을 DB 레벨에서 막는다.
public sealed record ReferralEarning(
    Guid Id,
    Guid ReferrerMemberId,
    Guid ReferredMemberId,
    string ReferredDisplayName,
    string ReferredUsername,
    Guid SubscriptionRequestId,
    string PlanLabel,
    long SourceAmountWon,
    long CommissionWon,
    DateTimeOffset CreatedAt);

public sealed record ReferralPayoutRequest(
    Guid Id,
    Guid MemberId,
    string MemberDisplayName,
    string MemberUsername,
    long AmountWon,
    string? BankInfo,
    string Status,
    DateTimeOffset RequestedAt,
    DateTimeOffset? DecidedAt);

public sealed record ReferralSummary(
    long TotalEarnedWon,
    long ReservedWon,
    long AvailableWon,
    int ReferredMemberCount);

public sealed record ReferralPayoutResult(bool Success, string? Error, ReferralPayoutRequest? Payout)
{
    public static ReferralPayoutResult Fail(string error) => new(false, error, null);
    public static ReferralPayoutResult Ok(ReferralPayoutRequest payout) => new(true, null, payout);
}

// 추천 적립금 원장(ReferralEarnings)과 출금 신청(ReferralPayouts)을 관리한다.
// 회원/구독 데이터와 같은 SQLite 파일(stockcaster.db)에 테이블만 추가하는 방식으로,
// MemberStore/SubscriptionStore와 동일한 패턴을 따른다.
public sealed class ReferralStore
{
    private readonly SemaphoreSlim _initializationGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly string _databasePath;
    private readonly ILogger<ReferralStore> _logger;
    private bool _initialized;

    public ReferralStore(IWebHostEnvironment environment, ILogger<ReferralStore> logger)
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
                CREATE TABLE IF NOT EXISTS ReferralEarnings (
                    Id TEXT PRIMARY KEY,
                    ReferrerMemberId TEXT NOT NULL,
                    ReferredMemberId TEXT NOT NULL,
                    ReferredDisplayName TEXT NOT NULL,
                    ReferredUsername TEXT NOT NULL,
                    SubscriptionRequestId TEXT NOT NULL UNIQUE,
                    PlanLabel TEXT NOT NULL,
                    SourceAmountWon INTEGER NOT NULL,
                    CommissionWon INTEGER NOT NULL,
                    CreatedAt TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS IX_ReferralEarnings_Referrer ON ReferralEarnings (ReferrerMemberId, CreatedAt);
                CREATE TABLE IF NOT EXISTS ReferralPayouts (
                    Id TEXT PRIMARY KEY,
                    MemberId TEXT NOT NULL,
                    MemberDisplayName TEXT NOT NULL,
                    MemberUsername TEXT NOT NULL,
                    AmountWon INTEGER NOT NULL,
                    BankInfo TEXT NULL,
                    Status TEXT NOT NULL DEFAULT 'Pending',
                    RequestedAt TEXT NOT NULL,
                    DecidedAt TEXT NULL
                );
                CREATE INDEX IF NOT EXISTS IX_ReferralPayouts_Status ON ReferralPayouts (Status, RequestedAt);
                CREATE INDEX IF NOT EXISTS IX_ReferralPayouts_MemberId ON ReferralPayouts (MemberId, RequestedAt);
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);

            _initialized = true;
            _logger.LogInformation("추천 적립금 SQLite 테이블을 준비했습니다.");
        }
        finally
        {
            _initializationGate.Release();
        }
    }

    // 관리자가 구독 신청을 승인(Confirmed)할 때 Program.cs에서 호출된다.
    // SubscriptionRequestId에 UNIQUE 제약이 걸려 있으므로, 같은 신청 건으로 다시
    // 호출되더라도(예: 재시도) 두 번 적립되지 않는다 — 이미 있으면 조용히 무시한다.
    public async Task CreditForConfirmedSubscriptionAsync(
        Guid referrerMemberId,
        Guid referredMemberId,
        string referredDisplayName,
        string referredUsername,
        Guid subscriptionRequestId,
        string planLabel,
        long sourceAmountWon,
        CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            long commissionWon = (long)Math.Round(sourceAmountWon * ReferralSettings.CommissionRate, MidpointRounding.AwayFromZero);
            if (commissionWon <= 0)
                return;

            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT OR IGNORE INTO ReferralEarnings
                    (Id, ReferrerMemberId, ReferredMemberId, ReferredDisplayName, ReferredUsername, SubscriptionRequestId, PlanLabel, SourceAmountWon, CommissionWon, CreatedAt)
                VALUES
                    ($id, $referrerMemberId, $referredMemberId, $referredDisplayName, $referredUsername, $subscriptionRequestId, $planLabel, $sourceAmountWon, $commissionWon, $createdAt)
                """;
            command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
            command.Parameters.AddWithValue("$referrerMemberId", referrerMemberId.ToString("D"));
            command.Parameters.AddWithValue("$referredMemberId", referredMemberId.ToString("D"));
            command.Parameters.AddWithValue("$referredDisplayName", referredDisplayName);
            command.Parameters.AddWithValue("$referredUsername", referredUsername);
            command.Parameters.AddWithValue("$subscriptionRequestId", subscriptionRequestId.ToString("D"));
            command.Parameters.AddWithValue("$planLabel", planLabel);
            command.Parameters.AddWithValue("$sourceAmountWon", sourceAmountWon);
            command.Parameters.AddWithValue("$commissionWon", commissionWon);
            command.Parameters.AddWithValue("$createdAt", DateTimeOffset.Now.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<ReferralSummary> GetSummaryAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        long totalEarned;
        int referredCount;
        await using (SqliteCommand earningsCommand = connection.CreateCommand())
        {
            earningsCommand.CommandText = """
                SELECT COALESCE(SUM(CommissionWon), 0), COUNT(DISTINCT ReferredMemberId)
                FROM ReferralEarnings WHERE ReferrerMemberId = $memberId
                """;
            earningsCommand.Parameters.AddWithValue("$memberId", memberId.ToString("D"));
            await using SqliteDataReader reader = await earningsCommand.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                totalEarned = reader.GetInt64(0);
                referredCount = reader.GetInt32(1);
            }
            else
            {
                totalEarned = 0;
                referredCount = 0;
            }
        }

        // 출금 대기(Pending) + 완료(Completed) 금액은 더 이상 다시 출금할 수 없는 금액이므로
        // "예약됨"으로 묶어 가용 적립금에서 뺀다. 거절(Rejected)된 신청은 빼지 않으므로
        // 자동으로 다시 가용 금액에 포함된다 — 별도 복원 로직이 필요 없다.
        long reserved;
        await using (SqliteCommand payoutCommand = connection.CreateCommand())
        {
            payoutCommand.CommandText = """
                SELECT COALESCE(SUM(AmountWon), 0) FROM ReferralPayouts
                WHERE MemberId = $memberId AND Status IN ('Pending', 'Completed')
                """;
            payoutCommand.Parameters.AddWithValue("$memberId", memberId.ToString("D"));
            reserved = Convert.ToInt64(await payoutCommand.ExecuteScalarAsync(cancellationToken));
        }

        return new ReferralSummary(totalEarned, reserved, Math.Max(0, totalEarned - reserved), referredCount);
    }

    // 회원이 "출금 신청"을 누르면 대기(Pending) 상태의 신청 건을 하나 만든다. 이미 대기
    // 중인 신청이 있거나, 신청 금액이 가용 적립금을 넘으면 거절한다(SubscriptionStore의
    // 중복 신청 방지 패턴과 동일).
    public async Task<ReferralPayoutResult> CreatePayoutRequestAsync(
        Guid memberId,
        string memberDisplayName,
        string memberUsername,
        long amountWon,
        string? bankInfo,
        CancellationToken cancellationToken)
    {
        if (amountWon <= 0)
            return ReferralPayoutResult.Fail("출금 신청 금액을 올바르게 입력해 주세요.");

        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);

            await using (SqliteCommand duplicateCommand = connection.CreateCommand())
            {
                duplicateCommand.CommandText = "SELECT COUNT(*) FROM ReferralPayouts WHERE MemberId = $memberId AND Status = 'Pending'";
                duplicateCommand.Parameters.AddWithValue("$memberId", memberId.ToString("D"));
                if (Convert.ToInt32(await duplicateCommand.ExecuteScalarAsync(cancellationToken)) > 0)
                    return ReferralPayoutResult.Fail("이미 처리 대기 중인 출금 신청이 있습니다. 처리 후 다시 신청해 주세요.");
            }

            ReferralSummary summary = await GetSummaryAsyncInternal(connection, memberId, cancellationToken);
            if (amountWon > summary.AvailableWon)
                return ReferralPayoutResult.Fail($"출금 가능 금액({summary.AvailableWon:N0}원)을 초과했습니다.");

            var payout = new ReferralPayoutRequest(
                Guid.NewGuid(),
                memberId,
                memberDisplayName,
                memberUsername,
                amountWon,
                string.IsNullOrWhiteSpace(bankInfo) ? null : bankInfo.Trim(),
                ReferralPayoutStatus.Pending,
                DateTimeOffset.Now,
                null);

            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO ReferralPayouts
                    (Id, MemberId, MemberDisplayName, MemberUsername, AmountWon, BankInfo, Status, RequestedAt, DecidedAt)
                VALUES
                    ($id, $memberId, $memberDisplayName, $memberUsername, $amountWon, $bankInfo, $status, $requestedAt, NULL)
                """;
            command.Parameters.AddWithValue("$id", payout.Id.ToString("D"));
            command.Parameters.AddWithValue("$memberId", payout.MemberId.ToString("D"));
            command.Parameters.AddWithValue("$memberDisplayName", payout.MemberDisplayName);
            command.Parameters.AddWithValue("$memberUsername", payout.MemberUsername);
            command.Parameters.AddWithValue("$amountWon", payout.AmountWon);
            command.Parameters.AddWithValue("$bankInfo", payout.BankInfo is null ? DBNull.Value : payout.BankInfo);
            command.Parameters.AddWithValue("$status", payout.Status);
            command.Parameters.AddWithValue("$requestedAt", payout.RequestedAt.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);

            return ReferralPayoutResult.Ok(payout);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<IReadOnlyList<ReferralPayoutRequest>> GetAllPayoutsAsync(CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, MemberId, MemberDisplayName, MemberUsername, AmountWon, BankInfo, Status, RequestedAt, DecidedAt
            FROM ReferralPayouts
            ORDER BY CASE Status WHEN 'Pending' THEN 0 ELSE 1 END, RequestedAt DESC
            """;
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<ReferralPayoutRequest>();
        while (await reader.ReadAsync(cancellationToken))
            results.Add(ReadPayout(reader));
        return results;
    }

    public async Task<IReadOnlyList<ReferralPayoutRequest>> GetPayoutsForMemberAsync(Guid memberId, CancellationToken cancellationToken) =>
        (await GetAllPayoutsAsync(cancellationToken)).Where(payout => payout.MemberId == memberId).ToList();

    public async Task<ReferralPayoutRequest?> FindPayoutAsync(Guid id, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, MemberId, MemberDisplayName, MemberUsername, AmountWon, BankInfo, Status, RequestedAt, DecidedAt
            FROM ReferralPayouts WHERE Id = $id LIMIT 1
            """;
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPayout(reader) : null;
    }

    // 관리자가 출금을 완료 처리하거나 거절할 때 호출한다. 이미 처리된(Pending이 아닌)
    // 신청 건은 다시 처리할 수 없도록 막는다 — SubscriptionStore.SetStatusAsync와 동일한 패턴.
    public async Task<ReferralPayoutResult> SetPayoutStatusAsync(Guid id, string status, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            ReferralPayoutRequest? current = await FindPayoutAsync(id, cancellationToken);
            if (current is null)
                return ReferralPayoutResult.Fail("출금 신청 내역을 찾을 수 없습니다.");
            if (current.Status != ReferralPayoutStatus.Pending)
                return ReferralPayoutResult.Fail("이미 처리된 출금 신청입니다.");

            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE ReferralPayouts SET Status = $status, DecidedAt = $decidedAt WHERE Id = $id";
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$decidedAt", DateTimeOffset.Now.ToString("O"));
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken);

            ReferralPayoutRequest? updated = await FindPayoutAsync(id, cancellationToken);
            return updated is null
                ? ReferralPayoutResult.Fail("출금 신청 내역을 갱신하지 못했습니다.")
                : ReferralPayoutResult.Ok(updated);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static async Task<ReferralSummary> GetSummaryAsyncInternal(SqliteConnection connection, Guid memberId, CancellationToken cancellationToken)
    {
        long totalEarned;
        int referredCount;
        await using (SqliteCommand earningsCommand = connection.CreateCommand())
        {
            earningsCommand.CommandText = """
                SELECT COALESCE(SUM(CommissionWon), 0), COUNT(DISTINCT ReferredMemberId)
                FROM ReferralEarnings WHERE ReferrerMemberId = $memberId
                """;
            earningsCommand.Parameters.AddWithValue("$memberId", memberId.ToString("D"));
            await using SqliteDataReader reader = await earningsCommand.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                totalEarned = reader.GetInt64(0);
                referredCount = reader.GetInt32(1);
            }
            else
            {
                totalEarned = 0;
                referredCount = 0;
            }
        }

        long reserved;
        await using (SqliteCommand payoutCommand = connection.CreateCommand())
        {
            payoutCommand.CommandText = """
                SELECT COALESCE(SUM(AmountWon), 0) FROM ReferralPayouts
                WHERE MemberId = $memberId AND Status IN ('Pending', 'Completed')
                """;
            payoutCommand.Parameters.AddWithValue("$memberId", memberId.ToString("D"));
            reserved = Convert.ToInt64(await payoutCommand.ExecuteScalarAsync(cancellationToken));
        }

        return new ReferralSummary(totalEarned, reserved, Math.Max(0, totalEarned - reserved), referredCount);
    }

    private static ReferralPayoutRequest ReadPayout(SqliteDataReader reader) => new(
        Guid.Parse(reader.GetString(0)),
        Guid.Parse(reader.GetString(1)),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetInt64(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetString(6),
        DateTimeOffset.Parse(reader.GetString(7), null, System.Globalization.DateTimeStyles.RoundtripKind),
        reader.IsDBNull(8) ? null : DateTimeOffset.Parse(reader.GetString(8), null, System.Globalization.DateTimeStyles.RoundtripKind));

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
