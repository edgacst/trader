namespace StockCasterPlatform;

public sealed record RegisterRequest(
    string? Username,
    string? DisplayName,
    string? Email,
    string? PhoneNumber,
    string? Password,
    bool TermsAccepted,
    bool PrivacyAccepted,
    string? ReferrerCode);
public sealed record LoginRequest(string Username, string Password);
public sealed record ReferralPayoutCreateRequest(long AmountWon, string? BankInfo);
public sealed record MuteRequest(bool Muted, int? DurationMinutes);
public sealed record MemberTierRequest(string Tier);
public sealed record MemberRoleRequest(string Role);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public sealed record ForgotPasswordRequest(string? Email);
public sealed record ResetPasswordRequest(string? Token, string? NewPassword);
public sealed record VerifyEmailRequest(string? Token);
public sealed record WithdrawRequest(string? Password);
public sealed record ReportRequest(Guid? MessageId, Guid? TargetMemberId, string? Category, string? Details);
public sealed record ReportStatusRequest(string? Status);
public sealed record BroadcastInfoUpdateRequest(
    string? Title,
    string? Description,
    string? Notice,
    DateTimeOffset? ScheduledAt);
public sealed record ChatPolicyUpdateRequest(
    string? PinnedNotice,
    int SlowModeSeconds,
    string[]? BlockedWords);
public sealed record TickerCreateRequest(string? Text);
public sealed record EducationVideoUpdateRequest(string? Title, string? Description, bool IsPublished);
public sealed record BoardPostUpdateRequest(string? Title, string? Content);
public sealed record BoardCommentCreateRequest(string? Content);
public sealed record SubscriptionRequestCreateRequest(string? PlanKey);
