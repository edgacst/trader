using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace StockCasterPlatform;

public static class MemberTiers
{
    public const string Free = "Free";
    public const string Premium = "Premium";

    public static bool IsValid(string? value) =>
        value is not null &&
        (value.Equals(Free, StringComparison.OrdinalIgnoreCase) ||
         value.Equals(Premium, StringComparison.OrdinalIgnoreCase));

    public static string Normalize(string? value) =>
        value?.Equals(Premium, StringComparison.OrdinalIgnoreCase) == true ? Premium : Free;

    public static string Label(Member member) => member.Role switch
    {
        MemberRoles.Admin => "운영자",
        MemberRoles.Broadcaster => "방송 진행자",
        MemberRoles.ChatModerator => "채팅 관리자",
        _ => IsPremiumActive(member)
            ? "프리미엄 회원"
            : IsTrialActive(member) ? "무료체험 회원" : "무료 회원"
    };

    // 신규 가입 시 7일간 정회원과 동일한 권한(라이브·차트보기·교육영상)을 체험할 수
    // 있게 해주는 기간. 체험 기간이 지나면 이 조건은 자동으로 false가 되어, 별도의
    // 배치 작업 없이도 무료회원 권한으로 자연스럽게 돌아간다(등급 Tier 자체는 계속
    // Free로 유지되고, 이 체험 기간만 임시로 프리미엄과 동등한 접근을 얹어준다).
    public static bool IsTrialActive(Member member) =>
        member.TrialEndsAt is { } trialEndsAt && trialEndsAt > DateTimeOffset.Now;

    // 구독 신청(입금 승인)으로 부여된 프리미엄은 PremiumExpiresAt에 만료 시각이
    // 찍힌다. 관리자가 수동으로 등급만 Premium으로 올려준 경우에는 PremiumExpiresAt이
    // NULL로 남아 있어 만료 없이 계속 프리미엄으로 취급한다.
    public static bool IsPremiumActive(Member member) =>
        member.Tier == Premium && (member.PremiumExpiresAt is null || member.PremiumExpiresAt > DateTimeOffset.Now);

    // 라이브 방송·차트보기(마켓 위젯)·교육 영상은 모두 정회원 전용 콘텐츠다.
    // 무료회원에게는 신규 가입 후 1주일 동안만 정회원과 동일하게 열어준다.
    public static bool CanWatchLive(Member member) =>
        member.Role is MemberRoles.Admin or MemberRoles.Broadcaster || IsPremiumActive(member) || IsTrialActive(member);

    public static bool CanWatchReplay(Member member) =>
        member.Role is MemberRoles.Admin or MemberRoles.Broadcaster || IsPremiumActive(member) || IsTrialActive(member);

    public static bool CanWatchEducation(Member member) =>
        member.Role is MemberRoles.Admin or MemberRoles.Broadcaster || IsPremiumActive(member) || IsTrialActive(member);
}

public static class MemberRoles
{
    public const string Member = "Member";
    public const string Admin = "Admin";
    public const string Broadcaster = "Broadcaster";
    public const string ChatModerator = "ChatModerator";

    public static bool IsValid(string? value) => value is not null &&
        value is Admin or Broadcaster or ChatModerator or Member;

    public static string Normalize(string? value) => value switch
    {
        Admin => Admin,
        Broadcaster => Broadcaster,
        ChatModerator => ChatModerator,
        _ => Member
    };

    public static string Label(string? value) => Normalize(value) switch
    {
        Admin => "운영자",
        Broadcaster => "방송 진행자",
        ChatModerator => "채팅 관리자",
        _ => "일반 회원"
    };

    public static bool CanBroadcast(Member member) => member.Role is Admin or Broadcaster;
    public static bool CanModerateChat(Member member) => member.Role is Admin or ChatModerator;
}

public sealed record Member(
    Guid Id,
    string Username,
    string DisplayName,
    string Email,
    string PhoneNumber,
    bool EmailVerified,
    string PasswordHash,
    string PasswordSalt,
    bool IsAdmin,
    string Role,
    bool IsMuted,
    DateTimeOffset? MutedUntil,
    string Tier,
    DateTimeOffset CreatedAt,
    DateTimeOffset? TrialEndsAt,
    string? SubscriptionPlan,
    DateTimeOffset? PremiumExpiresAt,
    Guid? ReferredByMemberId);

public sealed record MemberView(
    Guid Id,
    string Username,
    string DisplayName,
    string Email,
    string PhoneNumber,
    bool EmailVerified,
    bool IsAdmin,
    string Role,
    string RoleLabel,
    bool IsMuted,
    DateTimeOffset? MutedUntil,
    string Tier,
    string TierLabel,
    bool CanWatchLive,
    bool CanWatchReplay,
    bool CanWatchEducation,
    DateTimeOffset? TrialEndsAt,
    bool IsTrialActive,
    string? SubscriptionPlan,
    DateTimeOffset? PremiumExpiresAt,
    bool IsPremiumActive,
    DateTimeOffset CreatedAt,
    Guid? ReferredByMemberId);

public sealed record MemberResult(bool Success, string? Error, Member? Member)
{
    public static MemberResult Fail(string error) => new(false, error, null);
    public static MemberResult Ok(Member member) => new(true, null, member);
}

public sealed partial class MemberStore
{
    private const int PasswordIterations = 210_000;
    private readonly SemaphoreSlim _initializationGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly string _databasePath;
    private readonly string _legacyMembersPath;
    private readonly IConfiguration _configuration;
    private readonly ILogger<MemberStore> _logger;
    private bool _initialized;

    public MemberStore(IWebHostEnvironment environment, IConfiguration configuration, ILogger<MemberStore> logger)
    {
        _configuration = configuration;
        _logger = logger;
        string dataDirectory = Path.Combine(environment.ContentRootPath, "App_Data");
        _databasePath = Path.Combine(dataDirectory, "stockcaster.db");
        _legacyMembersPath = Path.Combine(dataDirectory, "members.json");
    }

    public string DatabasePath => _databasePath;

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

            await using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = """
                    PRAGMA journal_mode = WAL;
                    PRAGMA foreign_keys = ON;
                    CREATE TABLE IF NOT EXISTS Members (
                        Id TEXT PRIMARY KEY,
                        Username TEXT NOT NULL COLLATE NOCASE UNIQUE,
                        DisplayName TEXT NOT NULL COLLATE NOCASE UNIQUE,
                        Email TEXT NOT NULL COLLATE NOCASE UNIQUE,
                        PhoneNumber TEXT NOT NULL DEFAULT '',
                        EmailVerified INTEGER NOT NULL DEFAULT 0,
                        PasswordHash TEXT NOT NULL,
                        PasswordSalt TEXT NOT NULL,
                        IsAdmin INTEGER NOT NULL DEFAULT 0,
                        Role TEXT NOT NULL DEFAULT 'Member',
                        IsMuted INTEGER NOT NULL DEFAULT 0,
                        MutedUntil TEXT NULL,
                        Tier TEXT NOT NULL DEFAULT 'Free' CHECK (Tier IN ('Free', 'Premium')),
                        CreatedAt TEXT NOT NULL
                    );
                    CREATE TABLE IF NOT EXISTS AppMetadata (
                        Key TEXT PRIMARY KEY,
                        Value TEXT NOT NULL
                    );
                    """;
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await EnsureColumnAsync(connection, "Members", "MutedUntil", "TEXT NULL", cancellationToken);
            await EnsureColumnAsync(connection, "Members", "Email", "TEXT NOT NULL DEFAULT ''", cancellationToken);
            await EnsureColumnAsync(connection, "Members", "PhoneNumber", "TEXT NOT NULL DEFAULT ''", cancellationToken);
            await EnsureColumnAsync(connection, "Members", "EmailVerified", "INTEGER NOT NULL DEFAULT 0", cancellationToken);
            await EnsureColumnAsync(connection, "Members", "Role", "TEXT NOT NULL DEFAULT 'Member'", cancellationToken);
            await EnsureColumnAsync(connection, "Members", "EmailVerificationTokenHash", "TEXT NULL", cancellationToken);
            await EnsureColumnAsync(connection, "Members", "EmailVerificationExpiresAt", "TEXT NULL", cancellationToken);
            await EnsureColumnAsync(connection, "Members", "PasswordResetTokenHash", "TEXT NULL", cancellationToken);
            await EnsureColumnAsync(connection, "Members", "PasswordResetExpiresAt", "TEXT NULL", cancellationToken);
            await EnsureColumnAsync(connection, "Members", "TermsAcceptedAt", "TEXT NULL", cancellationToken);
            await EnsureColumnAsync(connection, "Members", "PrivacyAcceptedAt", "TEXT NULL", cancellationToken);
            // 신규 가입 회원의 1주일 무료체험 종료 시각. 기존 회원에게는 소급 적용되지
            // 않도록 이 컬럼은 NULL을 기본값으로 두고, 회원가입 시(RegisterAsync)에만
            // 채워준다.
            await EnsureColumnAsync(connection, "Members", "TrialEndsAt", "TEXT NULL", cancellationToken);
            // 유료 구독(라이트/블루/다이아몬드/프리미엄) 신청이 승인되면 채워지는
            // 플랜 키와 만료 시각. 관리자가 수동으로 등급만 올려준 회원은 이 두 값이
            // 계속 NULL로 남으며, MemberTiers.IsPremiumActive에서 만료 없음으로 취급한다.
            await EnsureColumnAsync(connection, "Members", "SubscriptionPlan", "TEXT NULL", cancellationToken);
            await EnsureColumnAsync(connection, "Members", "PremiumExpiresAt", "TEXT NULL", cancellationToken);
            // 회원가입 시 입력한 추천인의 Id. 선택 입력이라 대부분 NULL이며, 이 값이
            // 있는 회원의 구독 신청이 승인될 때마다 Program.cs가 ReferralStore를 통해
            // 추천인에게 적립금을 지급한다.
            await EnsureColumnAsync(connection, "Members", "ReferredByMemberId", "TEXT NULL", cancellationToken);
            await using (SqliteCommand roleMigration = connection.CreateCommand())
            {
                roleMigration.CommandText = "UPDATE Members SET Role = 'Admin' WHERE IsAdmin = 1 AND Role <> 'Admin'";
                await roleMigration.ExecuteNonQueryAsync(cancellationToken);
            }

            await ImportLegacyMembersAsync(connection, cancellationToken);
            await EnsureAdminAsync(connection, cancellationToken);
            _initialized = true;
            _logger.LogInformation("SQLite 회원 데이터베이스를 준비했습니다: {DatabasePath}", _databasePath);
        }
        finally
        {
            _initializationGate.Release();
        }
    }

    public async Task<MemberResult> RegisterAsync(
        string username,
        string displayName,
        string email,
        string phoneNumber,
        string password,
        bool termsAccepted,
        bool privacyAccepted,
        string? referrerCode,
        CancellationToken cancellationToken)
    {
        username = NormalizeUsername(username);
        displayName = displayName.Trim();
        email = email.Trim().ToLowerInvariant();
        phoneNumber = (phoneNumber ?? string.Empty).Trim();

        if (!UsernamePattern().IsMatch(username))
            return MemberResult.Fail("아이디는 영문 소문자, 숫자, 마침표, 밑줄을 사용해 4~20자로 입력해 주세요.");
        if (displayName.Length is < 2 or > 20)
            return MemberResult.Fail("닉네임은 2~20자로 입력해 주세요.");
        if (!IsValidEmail(email))
            return MemberResult.Fail("사용 가능한 이메일 주소를 입력해 주세요.");
        if (!IsValidPhoneNumber(phoneNumber))
            return MemberResult.Fail("연락처를 숫자로 정확히 입력해 주세요. (예: 010-1234-5678)");
        if (!termsAccepted || !privacyAccepted)
            return MemberResult.Fail("이용약관과 개인정보처리방침에 동의해 주세요.");
        if (!IsValidPassword(password))
            return MemberResult.Fail("비밀번호는 영문과 숫자를 포함해 8자 이상으로 입력해 주세요.");

        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);

            await using (SqliteCommand duplicateCommand = connection.CreateCommand())
            {
                duplicateCommand.CommandText = "SELECT Username, DisplayName, Email FROM Members WHERE Username = $username OR DisplayName = $displayName OR Email = $email LIMIT 1";
                duplicateCommand.Parameters.AddWithValue("$username", username);
                duplicateCommand.Parameters.AddWithValue("$displayName", displayName);
                duplicateCommand.Parameters.AddWithValue("$email", email);
                await using SqliteDataReader duplicateReader = await duplicateCommand.ExecuteReaderAsync(cancellationToken);
                if (await duplicateReader.ReadAsync(cancellationToken))
                {
                    if (duplicateReader.GetString(0).Equals(username, StringComparison.OrdinalIgnoreCase))
                        return MemberResult.Fail("이미 사용 중인 아이디입니다.");
                    if (duplicateReader.GetString(1).Equals(displayName, StringComparison.OrdinalIgnoreCase))
                        return MemberResult.Fail("이미 사용 중인 닉네임입니다.");
                    return MemberResult.Fail("이미 사용 중인 이메일입니다.");
                }
            }

            // 추천인 아이디는 선택 입력이다. 존재하지 않거나 운영자 계정을 가리키면
            // 조용히 무시하고 그냥 일반 가입으로 진행한다 — 잘못 입력했다고 가입 자체를
            // 막을 필요는 없다. 가입 시점의 회원은 아직 DB에 없으므로 자기 자신을
            // 추천인으로 입력하는 경우는 애초에 걸리지 않는다(아이디 중복 검사에서 먼저 막힘).
            Guid? referredByMemberId = null;
            string normalizedReferrerCode = NormalizeUsername(referrerCode ?? string.Empty);
            if (normalizedReferrerCode.Length > 0)
            {
                Member? referrer = await FindMemberAsync(connection, "Username = $value", normalizedReferrerCode, cancellationToken);
                if (referrer is not null && !referrer.IsAdmin)
                    referredByMemberId = referrer.Id;
            }

            (string hash, string salt) = HashPassword(password);
            DateTimeOffset trialEndsAt = DateTimeOffset.Now.AddDays(7);
            var member = new Member(Guid.NewGuid(), username, displayName, email, phoneNumber, false, hash, salt, false, MemberRoles.Member, false, null, MemberTiers.Free, DateTimeOffset.Now, trialEndsAt, null, null, referredByMemberId);
            await InsertMemberAsync(connection, member, false, cancellationToken);
            await using (SqliteCommand consentCommand = connection.CreateCommand())
            {
                consentCommand.CommandText = "UPDATE Members SET TermsAcceptedAt = $acceptedAt, PrivacyAcceptedAt = $acceptedAt WHERE Id = $id";
                consentCommand.Parameters.AddWithValue("$acceptedAt", DateTimeOffset.UtcNow.ToString("O"));
                consentCommand.Parameters.AddWithValue("$id", member.Id.ToString("D"));
                await consentCommand.ExecuteNonQueryAsync(cancellationToken);
            }
            return MemberResult.Ok(member);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            return MemberResult.Fail("이미 사용 중인 아이디 또는 닉네임입니다.");
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<Member?> AuthenticateAsync(string username, string password, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        Member? member = await FindMemberAsync(connection, "Username = $value", NormalizeUsername(username), cancellationToken);
        if (member is null || !VerifyPassword(password, member.PasswordHash, member.PasswordSalt))
            return null;
        if (_configuration.GetValue<bool>("Email:RequireVerification") && !member.EmailVerified)
            return null;
        return member;
    }

    public async Task<Member?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return await FindMemberAsync(connection, "Id = $value", id.ToString("D"), cancellationToken);
    }

    public async Task<IReadOnlyList<MemberView>> GetMembersAsync(CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Username, DisplayName, Email, PhoneNumber, EmailVerified, PasswordHash, PasswordSalt, IsAdmin, Role, IsMuted, MutedUntil, Tier, CreatedAt, TrialEndsAt, SubscriptionPlan, PremiumExpiresAt, ReferredByMemberId FROM Members ORDER BY IsAdmin DESC, Role, CreatedAt";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        var members = new List<MemberView>();
        while (await reader.ReadAsync(cancellationToken))
            members.Add(ToView(ReadMember(reader)));
        return members;
    }

    // 추천인 마이페이지에 "내가 추천한 회원" 목록을 보여주기 위한 조회.
    // ReferralEarnings 테이블은 "결제가 승인된" 추천만 쌓이지만, 여기서는
    // 가입만 하고 아직 결제 승인 전인 회원까지 전부 보여줘야 하므로
    // Members 테이블의 ReferredByMemberId를 직접 조회한다.
    public async Task<IReadOnlyList<MemberView>> GetReferredMembersAsync(Guid referrerId, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Username, DisplayName, Email, PhoneNumber, EmailVerified, PasswordHash, PasswordSalt, IsAdmin, Role, IsMuted, MutedUntil, Tier, CreatedAt, TrialEndsAt, SubscriptionPlan, PremiumExpiresAt, ReferredByMemberId FROM Members WHERE ReferredByMemberId = $referrerId ORDER BY CreatedAt DESC";
        command.Parameters.AddWithValue("$referrerId", referrerId.ToString("D"));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        var members = new List<MemberView>();
        while (await reader.ReadAsync(cancellationToken))
            members.Add(ToView(ReadMember(reader)));
        return members;
    }

    public async Task<Member?> SetChatRestrictionAsync(
        Guid id,
        bool muted,
        DateTimeOffset? mutedUntil,
        CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE Members SET IsMuted = $isMuted, MutedUntil = $mutedUntil WHERE Id = $id AND IsAdmin = 0";
            command.Parameters.AddWithValue("$isMuted", muted && mutedUntil is null ? 1 : 0);
            command.Parameters.AddWithValue("$mutedUntil", mutedUntil is null ? DBNull.Value : mutedUntil.Value.ToString("O"));
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                return null;
            return await FindMemberAsync(connection, "Id = $value", id.ToString("D"), cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<MemberResult> SetTierAsync(Guid id, string tier, CancellationToken cancellationToken)
    {
        if (!MemberTiers.IsValid(tier))
            return MemberResult.Fail("회원 등급은 Free 또는 Premium으로 설정해 주세요.");

        Member? member = await UpdateMemberAsync(id, "Tier", MemberTiers.Normalize(tier), cancellationToken);
        return member is null
            ? MemberResult.Fail("운영자 계정의 등급은 변경할 수 없습니다.")
            : MemberResult.Ok(member);
    }

    // 구독 신청(계좌이체) 승인 시 호출된다. 이미 활성 상태인 프리미엄 기간이 남아
    // 있으면 그 만료일부터 이어서 연장하고, 없으면 지금부터 개월 수를 더한다.
    public async Task<MemberResult> GrantSubscriptionAsync(
        Guid id,
        string planKey,
        int durationMonths,
        CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            Member? current = await FindMemberAsync(connection, "Id = $value", id.ToString("D"), cancellationToken);
            if (current is null)
                return MemberResult.Fail("회원을 찾을 수 없습니다.");

            DateTimeOffset baseline = MemberTiers.IsPremiumActive(current) && current.PremiumExpiresAt is { } currentExpiry
                ? currentExpiry
                : DateTimeOffset.Now;
            DateTimeOffset newExpiry = baseline.AddMonths(durationMonths);

            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE Members SET Tier = 'Premium', SubscriptionPlan = $planKey, PremiumExpiresAt = $premiumExpiresAt WHERE Id = $id";
            command.Parameters.AddWithValue("$planKey", planKey);
            command.Parameters.AddWithValue("$premiumExpiresAt", newExpiry.ToString("O"));
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken);

            Member? updated = await FindMemberAsync(connection, "Id = $value", id.ToString("D"), cancellationToken);
            return updated is null
                ? MemberResult.Fail("회원 등급을 갱신하지 못했습니다.")
                : MemberResult.Ok(updated);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<MemberResult> SetRoleAsync(Guid id, string role, CancellationToken cancellationToken)
    {
        if (!MemberRoles.IsValid(role))
            return MemberResult.Fail("올바른 권한을 선택해 주세요.");
        role = MemberRoles.Normalize(role);

        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            Member? current = await FindMemberAsync(connection, "Id = $value", id.ToString("D"), cancellationToken);
            if (current is null)
                return MemberResult.Fail("회원을 찾을 수 없습니다.");
            if (current.IsAdmin && role != MemberRoles.Admin)
            {
                await using SqliteCommand countCommand = connection.CreateCommand();
                countCommand.CommandText = "SELECT COUNT(*) FROM Members WHERE IsAdmin = 1";
                if (Convert.ToInt32(await countCommand.ExecuteScalarAsync(cancellationToken)) <= 1)
                    return MemberResult.Fail("최소 한 명의 운영자 계정이 필요합니다.");
            }

            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE Members SET Role = $role, IsAdmin = $isAdmin, Tier = CASE WHEN $isAdmin = 1 THEN 'Premium' ELSE Tier END WHERE Id = $id";
            command.Parameters.AddWithValue("$role", role);
            command.Parameters.AddWithValue("$isAdmin", role == MemberRoles.Admin ? 1 : 0);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken);
            Member? updated = await FindMemberAsync(connection, "Id = $value", id.ToString("D"), cancellationToken);
            return updated is null ? MemberResult.Fail("권한을 변경하지 못했습니다.") : MemberResult.Ok(updated);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM Members WHERE Id = $id AND IsAdmin = 0";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<MemberResult> ChangePasswordAsync(
        Guid id,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken)
    {
        if (!IsValidPassword(newPassword))
            return MemberResult.Fail("새 비밀번호는 영문과 숫자를 포함해 8자 이상으로 입력해 주세요.");
        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
            return MemberResult.Fail("현재 비밀번호와 다른 새 비밀번호를 입력해 주세요.");

        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            Member? member = await FindMemberAsync(connection, "Id = $value", id.ToString("D"), cancellationToken);
            if (member is null || !VerifyPassword(currentPassword, member.PasswordHash, member.PasswordSalt))
                return MemberResult.Fail("현재 비밀번호가 올바르지 않습니다.");

            (string hash, string salt) = HashPassword(newPassword);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE Members SET PasswordHash = $hash, PasswordSalt = $salt WHERE Id = $id";
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$salt", salt);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken);
            return MemberResult.Ok(member with { PasswordHash = hash, PasswordSalt = salt });
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<bool> WithdrawAsync(Guid id, string password, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            Member? member = await FindMemberAsync(connection, "Id = $value", id.ToString("D"), cancellationToken);
            if (member is null || member.IsAdmin || !VerifyPassword(password, member.PasswordHash, member.PasswordSalt))
                return false;
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM Members WHERE Id = $id AND IsAdmin = 0";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<(string Token, DateTimeOffset ExpiresAt)?> CreateEmailVerificationTokenAsync(Guid id, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        string token = CreateToken();
        DateTimeOffset expiresAt = DateTimeOffset.UtcNow.AddHours(24);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE Members SET EmailVerificationTokenHash = $hash, EmailVerificationExpiresAt = $expiresAt WHERE Id = $id AND Email <> ''";
            command.Parameters.AddWithValue("$hash", HashToken(token));
            command.Parameters.AddWithValue("$expiresAt", expiresAt.ToString("O"));
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0 ? (token, expiresAt) : null;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<MemberResult> VerifyEmailAsync(string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
            return MemberResult.Fail("이메일 인증 링크가 올바르지 않습니다.");
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            Member? member = await FindMemberByTokenAsync(connection, "EmailVerificationTokenHash", token, cancellationToken);
            if (member is null)
                return MemberResult.Fail("인증 링크가 만료되었거나 이미 사용되었습니다.");
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE Members SET EmailVerified = 1, EmailVerificationTokenHash = NULL, EmailVerificationExpiresAt = NULL WHERE Id = $id";
            command.Parameters.AddWithValue("$id", member.Id.ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken);
            return MemberResult.Ok(member with { EmailVerified = true });
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<(string Token, string Email, DateTimeOffset ExpiresAt)?> CreatePasswordResetTokenAsync(string email, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        string token = CreateToken();
        DateTimeOffset expiresAt = DateTimeOffset.UtcNow.AddMinutes(30);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            Member? member = await FindMemberAsync(connection, "Email = $value", email.Trim().ToLowerInvariant(), cancellationToken);
            if (member is null || string.IsNullOrWhiteSpace(member.Email))
                return null;
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE Members SET PasswordResetTokenHash = $hash, PasswordResetExpiresAt = $expiresAt WHERE Id = $id";
            command.Parameters.AddWithValue("$hash", HashToken(token));
            command.Parameters.AddWithValue("$expiresAt", expiresAt.ToString("O"));
            command.Parameters.AddWithValue("$id", member.Id.ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken);
            return (token, member.Email, expiresAt);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<MemberResult> ResetPasswordAsync(string token, string newPassword, CancellationToken cancellationToken)
    {
        if (!IsValidPassword(newPassword))
            return MemberResult.Fail("새 비밀번호는 영문과 숫자를 포함해 8자 이상으로 입력해 주세요.");
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            Member? member = await FindMemberByTokenAsync(connection, "PasswordResetTokenHash", token, cancellationToken);
            if (member is null)
                return MemberResult.Fail("비밀번호 재설정 링크가 만료되었거나 이미 사용되었습니다.");
            (string hash, string salt) = HashPassword(newPassword);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE Members SET PasswordHash = $hash, PasswordSalt = $salt, PasswordResetTokenHash = NULL, PasswordResetExpiresAt = NULL WHERE Id = $id";
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$salt", salt);
            command.Parameters.AddWithValue("$id", member.Id.ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken);
            return MemberResult.Ok(member with { PasswordHash = hash, PasswordSalt = salt });
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<bool> SetConsentAsync(Guid id, DateTimeOffset? termsAcceptedAt, DateTimeOffset? privacyAcceptedAt, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE Members SET TermsAcceptedAt = COALESCE($terms, TermsAcceptedAt), PrivacyAcceptedAt = COALESCE($privacy, PrivacyAcceptedAt) WHERE Id = $id";
            command.Parameters.AddWithValue("$terms", termsAcceptedAt is null ? DBNull.Value : termsAcceptedAt.Value.ToString("O"));
            command.Parameters.AddWithValue("$privacy", privacyAcceptedAt is null ? DBNull.Value : privacyAcceptedAt.Value.ToString("O"));
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await using SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM AppMetadata WHERE Key = $key";
        command.Parameters.AddWithValue("$key", key);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    public async Task SetSettingAsync(string key, string value, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO AppMetadata (Key, Value) VALUES ($key, $value) ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value";
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public static bool IsChatRestricted(Member member) =>
        member.IsMuted || member.MutedUntil is not null && member.MutedUntil > DateTimeOffset.Now;

    public static MemberView ToView(Member member)
    {
        bool restricted = IsChatRestricted(member);
        DateTimeOffset? activeUntil = !member.IsMuted && restricted ? member.MutedUntil : null;
        return new MemberView(
            member.Id,
            member.Username,
            member.DisplayName,
            member.Email,
            member.PhoneNumber,
            member.EmailVerified,
            member.IsAdmin,
            MemberRoles.Normalize(member.Role),
            MemberRoles.Label(member.Role),
            restricted,
            activeUntil,
            member.Tier,
            MemberTiers.Label(member),
            MemberTiers.CanWatchLive(member),
            MemberTiers.CanWatchReplay(member),
            MemberTiers.CanWatchEducation(member),
            member.TrialEndsAt,
            MemberTiers.IsTrialActive(member),
            member.SubscriptionPlan,
            member.PremiumExpiresAt,
            MemberTiers.IsPremiumActive(member),
            member.CreatedAt,
            member.ReferredByMemberId);
    }

    private async Task<Member?> UpdateMemberAsync(Guid id, string column, object value, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using SqliteConnection connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"UPDATE Members SET {column} = $value WHERE Id = $id AND IsAdmin = 0";
            command.Parameters.AddWithValue("$value", value);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                return null;
            return await FindMemberAsync(connection, "Id = $value", id.ToString("D"), cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ImportLegacyMembersAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using (SqliteCommand markerCommand = connection.CreateCommand())
        {
            markerCommand.CommandText = "SELECT Value FROM AppMetadata WHERE Key = 'members-json-imported'";
            if (await markerCommand.ExecuteScalarAsync(cancellationToken) is not null)
                return;
        }

        int importedCount = 0;
        if (File.Exists(_legacyMembersPath))
        {
            try
            {
                string json = await File.ReadAllTextAsync(_legacyMembersPath, cancellationToken);
                List<LegacyMember> legacyMembers = JsonSerializer.Deserialize<List<LegacyMember>>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                }) ?? [];

                foreach (LegacyMember legacy in legacyMembers)
                {
                    var member = new Member(
                        legacy.Id,
                        legacy.Username,
                        legacy.DisplayName,
                        $"legacy-{legacy.Id:N}@invalid.local",
                        string.Empty,
                        false,
                        legacy.PasswordHash,
                        legacy.PasswordSalt,
                        legacy.IsAdmin,
                        legacy.IsAdmin ? MemberRoles.Admin : MemberRoles.Member,
                        legacy.IsMuted,
                        null,
                        legacy.IsAdmin ? MemberTiers.Premium : MemberTiers.Free,
                        legacy.CreatedAt,
                        null,
                        null,
                        null,
                        null);
                    importedCount += await InsertMemberAsync(connection, member, true, cancellationToken);
                }
            }
            catch (Exception exception) when (exception is JsonException or IOException or SqliteException)
            {
                _logger.LogError(exception, "기존 회원 JSON 데이터를 SQLite로 가져오지 못했습니다.");
                throw new InvalidOperationException("기존 회원 데이터를 이전할 수 없습니다.", exception);
            }
        }

        await using SqliteCommand completeCommand = connection.CreateCommand();
        completeCommand.CommandText = "INSERT OR REPLACE INTO AppMetadata (Key, Value) VALUES ('members-json-imported', $value)";
        completeCommand.Parameters.AddWithValue("$value", DateTimeOffset.UtcNow.ToString("O"));
        await completeCommand.ExecuteNonQueryAsync(cancellationToken);

        if (importedCount > 0)
            _logger.LogInformation("기존 회원 {MemberCount}명을 SQLite로 이전했습니다. 원본 JSON 파일은 보존했습니다.", importedCount);
    }

    private async Task EnsureAdminAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using (SqliteCommand countCommand = connection.CreateCommand())
        {
            countCommand.CommandText = "SELECT COUNT(*) FROM Members WHERE IsAdmin = 1";
            if (Convert.ToInt32(await countCommand.ExecuteScalarAsync(cancellationToken)) > 0)
                return;
        }

        string username = NormalizeUsername(_configuration["AdminBootstrap:Username"] ?? "admin");
        Member? existing = await FindMemberAsync(connection, "Username = $value", username, cancellationToken);
        if (existing is not null)
        {
            await using SqliteCommand promoteCommand = connection.CreateCommand();
            promoteCommand.CommandText = "UPDATE Members SET IsAdmin = 1, Role = 'Admin', Tier = 'Premium' WHERE Id = $id";
            promoteCommand.Parameters.AddWithValue("$id", existing.Id.ToString("D"));
            await promoteCommand.ExecuteNonQueryAsync(cancellationToken);
            return;
        }

        string displayName = _configuration["AdminBootstrap:DisplayName"] ?? "운영자";
        string password = _configuration["AdminBootstrap:Password"] ?? string.Empty;
        if (!IsValidPassword(password))
        {
            throw new InvalidOperationException(
                "운영자 계정이 없습니다. 최초 실행 전에 AdminBootstrap__Password 환경 변수에 " +
                "영문과 숫자를 포함한 8자 이상의 비밀번호를 설정해 주세요.");
        }

        (string hash, string salt) = HashPassword(password);
        var admin = new Member(Guid.NewGuid(), username, displayName, $"admin-{Guid.NewGuid():N}@invalid.local", string.Empty, true, hash, salt, true, MemberRoles.Admin, false, null, MemberTiers.Premium, DateTimeOffset.Now, null, null, null, null);
        await InsertMemberAsync(connection, admin, false, cancellationToken);
        _logger.LogInformation("초기 운영자 계정을 생성했습니다. 아이디: {Username}", username);
    }

    private static async Task EnsureColumnAsync(
        SqliteConnection connection,
        string table,
        string column,
        string definition,
        CancellationToken cancellationToken)
    {
        await using (SqliteCommand columnsCommand = connection.CreateCommand())
        {
            columnsCommand.CommandText = $"PRAGMA table_info({table})";
            await using SqliteDataReader reader = await columnsCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (reader.GetString(1).Equals(column, StringComparison.OrdinalIgnoreCase))
                    return;
            }
        }

        await using SqliteCommand alterCommand = connection.CreateCommand();
        alterCommand.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        await alterCommand.ExecuteNonQueryAsync(cancellationToken);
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

    private static async Task<int> InsertMemberAsync(
        SqliteConnection connection,
        Member member,
        bool ignoreConflict,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            INSERT {(ignoreConflict ? "OR IGNORE " : string.Empty)}INTO Members
                (Id, Username, DisplayName, Email, PhoneNumber, EmailVerified, PasswordHash, PasswordSalt, IsAdmin, Role, IsMuted, MutedUntil, Tier, CreatedAt, TrialEndsAt, SubscriptionPlan, PremiumExpiresAt, ReferredByMemberId)
            VALUES
                ($id, $username, $displayName, $email, $phoneNumber, $emailVerified, $passwordHash, $passwordSalt, $isAdmin, $role, $isMuted, $mutedUntil, $tier, $createdAt, $trialEndsAt, $subscriptionPlan, $premiumExpiresAt, $referredByMemberId)
            """;
        command.Parameters.AddWithValue("$id", member.Id.ToString("D"));
        command.Parameters.AddWithValue("$username", member.Username);
        command.Parameters.AddWithValue("$displayName", member.DisplayName);
        command.Parameters.AddWithValue("$email", member.Email);
        command.Parameters.AddWithValue("$phoneNumber", member.PhoneNumber);
        command.Parameters.AddWithValue("$emailVerified", member.EmailVerified ? 1 : 0);
        command.Parameters.AddWithValue("$passwordHash", member.PasswordHash);
        command.Parameters.AddWithValue("$passwordSalt", member.PasswordSalt);
        command.Parameters.AddWithValue("$isAdmin", member.IsAdmin ? 1 : 0);
        command.Parameters.AddWithValue("$role", MemberRoles.Normalize(member.Role));
        command.Parameters.AddWithValue("$isMuted", member.IsMuted ? 1 : 0);
        command.Parameters.AddWithValue("$mutedUntil", member.MutedUntil is null ? DBNull.Value : member.MutedUntil.Value.ToString("O"));
        command.Parameters.AddWithValue("$tier", MemberTiers.Normalize(member.Tier));
        command.Parameters.AddWithValue("$createdAt", member.CreatedAt.ToString("O"));
        command.Parameters.AddWithValue("$trialEndsAt", member.TrialEndsAt is null ? DBNull.Value : member.TrialEndsAt.Value.ToString("O"));
        command.Parameters.AddWithValue("$subscriptionPlan", member.SubscriptionPlan is null ? DBNull.Value : member.SubscriptionPlan);
        command.Parameters.AddWithValue("$premiumExpiresAt", member.PremiumExpiresAt is null ? DBNull.Value : member.PremiumExpiresAt.Value.ToString("O"));
        command.Parameters.AddWithValue("$referredByMemberId", member.ReferredByMemberId is null ? DBNull.Value : member.ReferredByMemberId.Value.ToString("D"));
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<Member?> FindMemberAsync(SqliteConnection connection, string predicate, string value, CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT Id, Username, DisplayName, Email, PhoneNumber, EmailVerified, PasswordHash, PasswordSalt, IsAdmin, Role, IsMuted, MutedUntil, Tier, CreatedAt, TrialEndsAt, SubscriptionPlan, PremiumExpiresAt, ReferredByMemberId FROM Members WHERE {predicate} LIMIT 1";
        command.Parameters.AddWithValue("$value", value);
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadMember(reader) : null;
    }

    private static Member ReadMember(SqliteDataReader reader) => new(
        Guid.Parse(reader.GetString(0)),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetInt32(5) != 0,
        reader.GetString(6),
        reader.GetString(7),
        reader.GetInt32(8) != 0,
        MemberRoles.Normalize(reader.GetString(9)),
        reader.GetInt32(10) != 0,
        reader.IsDBNull(11) ? null : DateTimeOffset.Parse(reader.GetString(11), null, System.Globalization.DateTimeStyles.RoundtripKind),
        MemberTiers.Normalize(reader.GetString(12)),
        DateTimeOffset.Parse(reader.GetString(13), null, System.Globalization.DateTimeStyles.RoundtripKind),
        reader.IsDBNull(14) ? null : DateTimeOffset.Parse(reader.GetString(14), null, System.Globalization.DateTimeStyles.RoundtripKind),
        reader.IsDBNull(15) ? null : reader.GetString(15),
        reader.IsDBNull(16) ? null : DateTimeOffset.Parse(reader.GetString(16), null, System.Globalization.DateTimeStyles.RoundtripKind),
        reader.IsDBNull(17) ? null : Guid.Parse(reader.GetString(17)));

    private static async Task<Member?> FindMemberByTokenAsync(
        SqliteConnection connection,
        string hashColumn,
        string token,
        CancellationToken cancellationToken)
    {
        if (hashColumn is not ("EmailVerificationTokenHash" or "PasswordResetTokenHash"))
            throw new ArgumentOutOfRangeException(nameof(hashColumn));
        string expiryColumn = hashColumn == "EmailVerificationTokenHash"
            ? "EmailVerificationExpiresAt"
            : "PasswordResetExpiresAt";
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT Id, Username, DisplayName, Email, PhoneNumber, EmailVerified, PasswordHash, PasswordSalt, IsAdmin, Role, IsMuted, MutedUntil, Tier, CreatedAt, TrialEndsAt, SubscriptionPlan, PremiumExpiresAt, ReferredByMemberId FROM Members WHERE {hashColumn} = $hash AND {expiryColumn} > $now LIMIT 1";
        command.Parameters.AddWithValue("$hash", HashToken(token));
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadMember(reader) : null;
    }

    private static string NormalizeUsername(string value) => (value ?? string.Empty).Trim().ToLowerInvariant();

    private static bool IsValidPassword(string password) =>
        password is { Length: >= 8 and <= 72 } &&
        password.Any(char.IsLetter) &&
        password.Any(char.IsDigit);

    private static bool IsValidEmail(string email)
    {
        try
        {
            var address = new System.Net.Mail.MailAddress(email);
            return address.Address.Equals(email, StringComparison.OrdinalIgnoreCase) && email.Length <= 254;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsValidPhoneNumber(string phoneNumber) =>
        PhoneNumberPattern().IsMatch(phoneNumber);

    private static string CreateToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static (string Hash, string Salt) HashPassword(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, PasswordIterations, HashAlgorithmName.SHA256, 32);
        return (Convert.ToBase64String(hash), Convert.ToBase64String(salt));
    }

    private static bool VerifyPassword(string password, string expectedHash, string encodedSalt)
    {
        try
        {
            byte[] salt = Convert.FromBase64String(encodedSalt);
            byte[] expected = Convert.FromBase64String(expectedHash);
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, PasswordIterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private sealed record LegacyMember(
        Guid Id,
        string Username,
        string DisplayName,
        string PasswordHash,
        string PasswordSalt,
        bool IsAdmin,
        bool IsMuted,
        DateTimeOffset CreatedAt);

    [GeneratedRegex("^[a-z0-9._]{4,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex UsernamePattern();

    [GeneratedRegex(@"^[0-9+\-\s]{9,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex PhoneNumberPattern();
}
