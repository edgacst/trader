using System.Net;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using StockCasterPlatform;

string contentRoot = ResolveContentRoot();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = contentRoot,
    WebRootPath = "wwwroot"
});

builder.WebHost.UseUrls(builder.Configuration["WebServer:Urls"] ?? "http://0.0.0.0:5075");
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor |
                               ForwardedHeaders.XForwardedHost |
                               ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);
});
builder.Services.AddSingleton<BroadcastSecurityService>();
builder.Services.AddSingleton<EmailDeliveryService>();
builder.Services.AddSingleton<LoginAttemptService>();
builder.Services.AddSingleton<ModerationService>();
builder.Services.AddSingleton<MediaServerHostedService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<MediaServerHostedService>());
builder.Services.AddSingleton<MemberStore>();
builder.Services.AddSingleton<BoardStore>();
builder.Services.AddSingleton<SubscriptionStore>();
builder.Services.AddSingleton<ReferralStore>();
builder.Services.AddSingleton<BroadcastInfoService>();
builder.Services.AddSingleton<LiveStatusService>();
builder.Services.AddSingleton<BroadcastAlertService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<BroadcastAlertService>());
builder.Services.AddSingleton<ChatPolicyService>();
builder.Services.AddSingleton<ChatService>();
builder.Services.AddSingleton<EducationVideoService>();
builder.Services.AddSingleton<TickerService>();
// 교육 영상은 관리자가 파일을 직접 업로드하므로 기본 요청 크기 제한(폼 128MB,
// Kestrel 30MB)으로는 짧은 영상도 못 올린다. 넉넉하게 2GB로 올려준다.
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 2_147_483_648;
});
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 2_147_483_648;
});
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "StockCaster.Session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddHttpClient("MediaStatus", client =>
{
    client.BaseAddress = new Uri("http://127.0.0.1:9997");
    client.Timeout = TimeSpan.FromSeconds(2);
});
builder.Services.AddHttpClient("MediaApi", client =>
{
    client.BaseAddress = new Uri("http://127.0.0.1:9997");
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddHttpClient("MediaHls", client =>
{
    client.BaseAddress = new Uri("http://127.0.0.1:8888");
    client.Timeout = TimeSpan.FromMinutes(5);
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 12,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});

var app = builder.Build();

await app.Services.GetRequiredService<MemberStore>().InitializeAsync(CancellationToken.None);
await app.Services.GetRequiredService<BoardStore>().InitializeAsync(CancellationToken.None);
await app.Services.GetRequiredService<BroadcastInfoService>().GetAsync(CancellationToken.None);
await app.Services.GetRequiredService<ChatPolicyService>().GetAsync(CancellationToken.None);
await app.Services.GetRequiredService<TickerService>().GetAsync(CancellationToken.None);

app.UseForwardedHeaders();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        if (context.File.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
            context.File.Name.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
            context.File.Name.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
        {
            context.Context.Response.Headers.CacheControl = "no-store";
        }
    }
});
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    await next();
    if (!context.Request.Path.StartsWithSegments("/api/admin") || context.Request.Method == HttpMethods.Get ||
        context.User.Identity?.IsAuthenticated != true)
        return;
    try
    {
        MemberStore memberStore = context.RequestServices.GetRequiredService<MemberStore>();
        ModerationService moderation = context.RequestServices.GetRequiredService<ModerationService>();
        Member? actor = await GetCurrentMemberAsync(context, memberStore, CancellationToken.None);
        await moderation.RecordActivityAsync(
            actor,
            $"{context.Request.Method} {context.Request.Path}",
            context.Response.StatusCode.ToString(),
            "관리자 요청",
            CancellationToken.None);
    }
    catch { /* 감사 로그 실패가 운영 요청을 중단시키지 않도록 합니다. */ }
});

app.MapGet("/live", () => Results.Redirect("/live.html"));
app.MapGet("/education", () => Results.Redirect("/education.html"));
app.MapGet("/studio", () => Results.Redirect("/studio.html"));
app.MapGet("/admin", () => Results.Redirect("/admin.html"));

app.MapGet("/api/live/status", async (LiveStatusService statusService, CancellationToken cancellationToken) =>
    Results.Ok(await statusService.GetStatusAsync(cancellationToken)));

app.MapGet("/api/live/info", async (BroadcastInfoService broadcastInfo, CancellationToken cancellationToken) =>
    Results.Ok(await broadcastInfo.GetAsync(cancellationToken)));

app.MapGet("/api/chat/policy", async (ChatPolicyService chatPolicy, CancellationToken cancellationToken) =>
    Results.Ok(ChatPolicyService.ToPublic(await chatPolicy.GetAsync(cancellationToken))));

app.MapGet("/api/ticker", async (TickerService ticker, CancellationToken cancellationToken) =>
    Results.Ok(await ticker.GetAsync(cancellationToken)));

app.MapGet("/api/live/config", async (
    HttpContext context,
    MemberStore members,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();
    if (!MemberTiers.CanWatchLive(member))
        return Results.Forbid();

    return Results.Ok(new
    {
        streamName = "live",
        hlsUrl = "/api/live/hls/index.m3u8",
        webrtcUrl = BuildWebRtcUrl(context),
        tier = MemberTiers.Label(member)
    });
});

app.MapGet("/api/live/hls/{**assetPath}", StreamLiveAssetAsync)
    .RequireAuthorization();

app.MapGet("/api/studio/config", async (
    HttpContext context,
    BroadcastSecurityService broadcastSecurity,
    CancellationToken cancellationToken) =>
{
    BroadcastCredentials credentials = await broadcastSecurity.GetCredentialsAsync(cancellationToken);
    string host = context.Request.Host.Host;
    return Results.Ok(new
    {
        streamName = "live",
        rtmpServerUrl = $"rtmp://{host}:1935",
        streamKey = credentials.StreamKey
    });
}).RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin, MemberRoles.Broadcaster));

app.MapGet("/api/education/videos", async (EducationVideoService videos, CancellationToken cancellationToken) =>
    Results.Ok(await videos.GetVideosAsync(false, cancellationToken)))
    .RequireAuthorization();

app.MapGet("/api/education/videos/{id}/thumbnail.svg", async (
    string id,
    EducationVideoService videos,
    CancellationToken cancellationToken) =>
{
    EducationVideoItem? video = await videos.GetVideoAsync(id, false, cancellationToken);
    return video is null
        ? Results.NotFound()
        : Results.Content(EducationVideoService.BuildThumbnailSvg(video), "image/svg+xml; charset=utf-8");
});

app.MapGet("/api/education/videos/{id}/video", StreamEducationVideoAsync)
    .RequireAuthorization();

app.MapPost("/api/education/videos/{id}/view", async (
    string id,
    HttpContext context,
    MemberStore members,
    EducationVideoService videos,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();
    if (!MemberTiers.CanWatchEducation(member))
        return Results.Forbid();

    EducationVideoResult result = await videos.RegisterViewAsync(id, cancellationToken);
    return result.Success ? Results.Ok(result.Video) : Results.NotFound();
}).RequireAuthorization();

app.MapPost("/api/auth/register", async (
    RegisterRequest request,
    HttpContext context,
    MemberStore members,
    EmailDeliveryService emailDelivery,
    CancellationToken cancellationToken) =>
{
    MemberResult result = await members.RegisterAsync(
        request.Username ?? string.Empty,
        request.DisplayName ?? string.Empty,
        request.Email ?? string.Empty,
        request.PhoneNumber ?? string.Empty,
        request.Password ?? string.Empty,
        request.TermsAccepted,
        request.PrivacyAccepted,
        request.ReferrerCode,
        cancellationToken);
    if (!result.Success || result.Member is null)
        return Results.BadRequest(new { error = result.Error });

    bool verificationSent = false;
    if (!result.Member.EmailVerified)
    {
        var token = await members.CreateEmailVerificationTokenAsync(result.Member.Id, cancellationToken);
        if (token is not null)
            verificationSent = await emailDelivery.SendVerificationAsync(result.Member.Email, token.Value.Token, cancellationToken);
    }
    if (emailDelivery.RequireVerification)
    {
        return Results.Ok(new
        {
            isAuthenticated = false,
            emailVerificationRequired = true,
            emailVerificationSent = verificationSent,
            message = verificationSent
                ? "이메일로 전송된 인증 링크를 확인해 주세요."
                : "이메일 인증을 위해 운영자에게 SMTP 설정을 요청해 주세요."
        });
    }

    await SignInMemberAsync(context, result.Member);
    return Results.Ok(new { isAuthenticated = true, user = MemberStore.ToView(result.Member), emailVerificationSent = verificationSent });
}).RequireRateLimiting("auth");

app.MapPost("/api/auth/login", async (
    LoginRequest request,
    HttpContext context,
    MemberStore members,
    LoginAttemptService loginAttempts,
    CancellationToken cancellationToken) =>
{
    string attemptKey = $"{context.Connection.RemoteIpAddress}:{(request.Username ?? string.Empty).Trim().ToLowerInvariant()}";
    if (loginAttempts.IsBlocked(attemptKey, out int retryAfterSeconds))
    {
        context.Response.Headers.RetryAfter = retryAfterSeconds.ToString();
        return Results.Json(new { error = "로그인 시도가 많아 잠시 차단되었습니다.", retryAfterSeconds }, statusCode: StatusCodes.Status429TooManyRequests);
    }
    Member? member = await members.AuthenticateAsync(
        request.Username ?? string.Empty,
        request.Password ?? string.Empty,
        cancellationToken);
    if (member is null)
    {
        loginAttempts.RegisterFailure(attemptKey);
        return Results.Json(new { error = "아이디 또는 비밀번호가 맞지 않습니다." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    loginAttempts.RegisterSuccess(attemptKey);
    await SignInMemberAsync(context, member);
    return Results.Ok(new { isAuthenticated = true, user = MemberStore.ToView(member) });
}).RequireRateLimiting("auth");

app.MapPost("/api/auth/verify-email", async (
    VerifyEmailRequest request,
    MemberStore members,
    CancellationToken cancellationToken) =>
{
    MemberResult result = await members.VerifyEmailAsync(request.Token ?? string.Empty, cancellationToken);
    return result.Success
        ? Results.Ok(new { success = true, message = "이메일 인증이 완료되었습니다." })
        : Results.BadRequest(new { error = result.Error });
}).RequireRateLimiting("auth");

app.MapPost("/api/auth/resend-verification", async (
    HttpContext context,
    MemberStore members,
    EmailDeliveryService emailDelivery,
    CancellationToken cancellationToken) =>
{
    Guid? memberId = GetMemberId(context.User);
    if (memberId is null)
        return Results.Unauthorized();
    Member? member = await members.GetByIdAsync(memberId.Value, cancellationToken);
    if (member is null || member.EmailVerified || string.IsNullOrWhiteSpace(member.Email))
        return Results.BadRequest(new { error = "인증이 필요한 이메일 계정을 찾을 수 없습니다." });
    var token = await members.CreateEmailVerificationTokenAsync(member.Id, cancellationToken);
    bool sent = token is not null && await emailDelivery.SendVerificationAsync(member.Email, token.Value.Token, cancellationToken);
    return sent
        ? Results.Ok(new { success = true, message = "인증 이메일을 다시 보냈습니다." })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
}).RequireRateLimiting("auth");

app.MapPost("/api/auth/forgot-password", async (
    ForgotPasswordRequest request,
    MemberStore members,
    EmailDeliveryService emailDelivery,
    CancellationToken cancellationToken) =>
{
    var token = await members.CreatePasswordResetTokenAsync(request.Email ?? string.Empty, cancellationToken);
    if (token is not null)
        await emailDelivery.SendPasswordResetAsync(token.Value.Email, token.Value.Token, cancellationToken);
    return Results.Ok(new { message = "해당 이메일이 등록되어 있다면 비밀번호 재설정 안내를 보냈습니다." });
}).RequireRateLimiting("auth");

app.MapPost("/api/auth/reset-password", async (
    ResetPasswordRequest request,
    MemberStore members,
    CancellationToken cancellationToken) =>
{
    MemberResult result = await members.ResetPasswordAsync(request.Token ?? string.Empty, request.NewPassword ?? string.Empty, cancellationToken);
    return result.Success
        ? Results.Ok(new { success = true, message = "비밀번호를 변경했습니다." })
        : Results.BadRequest(new { error = result.Error });
}).RequireRateLimiting("auth");

app.MapPost("/api/auth/logout", async (HttpContext context) =>
{
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok(new { success = true });
});

app.MapPost("/api/auth/change-password", async (
    ChangePasswordRequest request,
    HttpContext context,
    MemberStore members,
    CancellationToken cancellationToken) =>
{
    Guid? memberId = GetMemberId(context.User);
    if (memberId is null)
        return Results.Unauthorized();

    MemberResult result = await members.ChangePasswordAsync(
        memberId.Value,
        request.CurrentPassword ?? string.Empty,
        request.NewPassword ?? string.Empty,
        cancellationToken);
    return result.Success
        ? Results.Ok(new { success = true })
        : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization();

app.MapPost("/api/auth/withdraw", async (
    WithdrawRequest request,
    HttpContext context,
    MemberStore members,
    CancellationToken cancellationToken) =>
{
    Guid? memberId = GetMemberId(context.User);
    if (memberId is null)
        return Results.Unauthorized();
    bool deleted = await members.WithdrawAsync(memberId.Value, request.Password ?? string.Empty, cancellationToken);
    if (!deleted)
        return Results.BadRequest(new { error = "비밀번호가 올바르지 않거나 운영자 계정은 탈퇴할 수 없습니다." });
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok(new { success = true });
}).RequireAuthorization();

app.MapGet("/api/auth/me", async (HttpContext context, MemberStore members, CancellationToken cancellationToken) =>
{
    Guid? memberId = GetMemberId(context.User);
    if (memberId is null)
        return Results.Ok(new { isAuthenticated = false });

    Member? member = await members.GetByIdAsync(memberId.Value, cancellationToken);
    return member is null
        ? Results.Ok(new { isAuthenticated = false })
        : Results.Ok(new { isAuthenticated = true, user = MemberStore.ToView(member) });
});

app.MapPost("/api/reports", async (
    ReportRequest request,
    HttpContext context,
    MemberStore members,
    ModerationService moderation,
    CancellationToken cancellationToken) =>
{
    Member? reporter = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (reporter is null)
        return Results.Unauthorized();
    Member? target = request.TargetMemberId is Guid targetId
        ? await members.GetByIdAsync(targetId, cancellationToken)
        : null;
    ReportItem report = await moderation.AddReportAsync(
        reporter,
        request.MessageId,
        target,
        request.Category ?? "기타",
        request.Details ?? string.Empty,
        cancellationToken);
    await moderation.RecordActivityAsync(reporter, "ReportCreated", report.Id.ToString("D"), report.Category, cancellationToken);
    return Results.Ok(new { success = true, reportId = report.Id });
}).RequireAuthorization();

app.MapGet("/api/board/posts", async (
    string? board,
    int? page,
    int? pageSize,
    BoardStore boardStore,
    CancellationToken cancellationToken) =>
{
    if (!BoardTypes.IsValid(board))
        return Results.BadRequest(new { error = "게시판 종류가 올바르지 않습니다." });

    BoardPostPage result = await boardStore.GetPostsAsync(board!, page ?? 1, pageSize ?? 20, cancellationToken);
    return Results.Ok(result);
}).RequireAuthorization();

app.MapGet("/api/board/posts/{id:guid}", async (
    Guid id,
    BoardStore boardStore,
    CancellationToken cancellationToken) =>
{
    BoardPostDetail? post = await boardStore.GetPostAsync(id, true, cancellationToken);
    return post is null ? Results.NotFound(new { error = "게시글을 찾을 수 없습니다." }) : Results.Ok(post);
}).RequireAuthorization();

app.MapPost("/api/board/posts", CreateBoardPostAsync)
    .RequireAuthorization();

app.MapPut("/api/board/posts/{id:guid}", async (
    Guid id,
    BoardPostUpdateRequest request,
    HttpContext context,
    MemberStore members,
    BoardStore boardStore,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();

    BoardResult result = await boardStore.UpdatePostAsync(id, member.Id, member.IsAdmin, request.Title, request.Content, cancellationToken);
    return result.Success ? Results.Ok(new { success = true }) : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization();

app.MapDelete("/api/board/posts/{id:guid}", async (
    Guid id,
    HttpContext context,
    MemberStore members,
    BoardStore boardStore,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();

    BoardResult result = await boardStore.DeletePostAsync(id, member.Id, member.IsAdmin, cancellationToken);
    return result.Success ? Results.Ok(new { success = true }) : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization();

app.MapPost("/api/board/posts/{id:guid}/comments", async (
    Guid id,
    BoardCommentCreateRequest request,
    HttpContext context,
    MemberStore members,
    BoardStore boardStore,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();

    BoardCommentResult result = await boardStore.AddCommentAsync(id, member.Id, member.DisplayName, request.Content, cancellationToken);
    return result.Success ? Results.Ok(result.Comment) : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization();

app.MapDelete("/api/board/comments/{id:guid}", async (
    Guid id,
    HttpContext context,
    MemberStore members,
    BoardStore boardStore,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();

    BoardResult result = await boardStore.DeleteCommentAsync(id, member.Id, member.IsAdmin, cancellationToken);
    return result.Success ? Results.Ok(new { success = true }) : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization();

app.MapGet("/api/board/images/{fileName}", (string fileName, BoardStore boardStore) =>
{
    string? path = boardStore.ResolveImagePath(fileName);
    if (path is null)
        return Results.NotFound();

    string contentType = Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => "image/jpeg"
    };
    return Results.File(path, contentType);
}).RequireAuthorization();

// ---- 정회원 구독 신청(계좌이체) ----
// 가격/기간은 항상 서버의 SubscriptionPlans 카탈로그에서만 가져온다. 클라이언트는
// PlanKey만 보내고, 실제 입금 확인 및 등급 부여는 관리자가 admin 페이지에서
// 신청 내역을 확인한 뒤 승인해야만 이루어진다.
app.MapGet("/api/subscription/plans", () => Results.Ok(SubscriptionPlans.All));

app.MapPost("/api/subscription/requests", async (
    SubscriptionRequestCreateRequest request,
    HttpContext context,
    MemberStore members,
    SubscriptionStore subscriptions,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();

    SubscriptionPlanInfo? plan = SubscriptionPlans.Find(request.PlanKey);
    if (plan is null)
        return Results.BadRequest(new { error = "구독 플랜을 다시 선택해 주세요." });

    SubscriptionRequestResult result = await subscriptions.CreateAsync(member.Id, member.DisplayName, member.Username, plan, cancellationToken);
    return result.Success ? Results.Ok(result.Request) : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization();

app.MapGet("/api/subscription/requests/mine", async (
    HttpContext context,
    MemberStore members,
    SubscriptionStore subscriptions,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();

    IReadOnlyList<SubscriptionRequest> mine = (await subscriptions.GetAllAsync(cancellationToken))
        .Where(request => request.MemberId == member.Id)
        .ToList();
    return Results.Ok(mine);
}).RequireAuthorization();

app.MapGet("/api/admin/subscription-requests", async (
    SubscriptionStore subscriptions,
    CancellationToken cancellationToken) =>
    Results.Ok(await subscriptions.GetAllAsync(cancellationToken)))
    .RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin));

app.MapPost("/api/admin/subscription-requests/{id:guid}/confirm", async (
    Guid id,
    MemberStore members,
    SubscriptionStore subscriptions,
    ReferralStore referrals,
    CancellationToken cancellationToken) =>
{
    SubscriptionRequest? request = await subscriptions.FindAsync(id, cancellationToken);
    if (request is null)
        return Results.NotFound(new { error = "신청 내역을 찾을 수 없습니다." });

    SubscriptionRequestResult statusResult = await subscriptions.SetStatusAsync(id, SubscriptionRequestStatus.Confirmed, cancellationToken);
    if (!statusResult.Success)
        return Results.BadRequest(new { error = statusResult.Error });

    // 입금 확인 처리 후 실제 회원 등급(Tier=Premium)과 만료일을 부여한다. 기존에
    // 활성 상태인 구독이 남아 있으면 그 만료일부터 이어서 연장한다.
    MemberResult grantResult = await members.GrantSubscriptionAsync(request.MemberId, request.PlanKey, request.DurationMonths, cancellationToken);
    if (!grantResult.Success || grantResult.Member is null)
        return Results.BadRequest(new { error = grantResult.Error ?? "회원 등급을 부여하지 못했습니다." });

    // 이 회원이 추천을 받아 가입했다면, 추천인에게 적립금을 지급한다.
    if (grantResult.Member.ReferredByMemberId is Guid referrerId)
    {
        await referrals.CreditForConfirmedSubscriptionAsync(
            referrerId,
            request.MemberId,
            request.MemberDisplayName,
            request.MemberUsername,
            request.Id,
            request.PlanLabel,
            request.AmountWon,
            cancellationToken);
    }

    return Results.Ok(new { request = statusResult.Request, member = MemberStore.ToView(grantResult.Member) });
}).RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin));

app.MapPost("/api/admin/subscription-requests/{id:guid}/reject", async (
    Guid id,
    SubscriptionStore subscriptions,
    CancellationToken cancellationToken) =>
{
    SubscriptionRequestResult result = await subscriptions.SetStatusAsync(id, SubscriptionRequestStatus.Rejected, cancellationToken);
    return result.Success ? Results.Ok(result.Request) : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin));

app.MapGet("/api/admin/referral-payouts", async (
    ReferralStore referrals,
    CancellationToken cancellationToken) =>
    Results.Ok(await referrals.GetAllPayoutsAsync(cancellationToken)))
    .RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin));

app.MapPost("/api/admin/referral-payouts/{id:guid}/approve", async (
    Guid id,
    ReferralStore referrals,
    CancellationToken cancellationToken) =>
{
    ReferralPayoutResult result = await referrals.SetPayoutStatusAsync(id, ReferralPayoutStatus.Completed, cancellationToken);
    return result.Success ? Results.Ok(result.Payout) : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin));

app.MapPost("/api/admin/referral-payouts/{id:guid}/reject", async (
    Guid id,
    ReferralStore referrals,
    CancellationToken cancellationToken) =>
{
    ReferralPayoutResult result = await referrals.SetPayoutStatusAsync(id, ReferralPayoutStatus.Rejected, cancellationToken);
    return result.Success ? Results.Ok(result.Payout) : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin));

app.MapGet("/api/referral/summary", async (
    HttpContext context,
    MemberStore members,
    ReferralStore referrals,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();

    ReferralSummary summary = await referrals.GetSummaryAsync(member.Id, cancellationToken);
    return Results.Ok(new
    {
        referralCode = member.Username,
        totalEarnedWon = summary.TotalEarnedWon,
        reservedWon = summary.ReservedWon,
        availableWon = summary.AvailableWon,
        referredMemberCount = summary.ReferredMemberCount
    });
}).RequireAuthorization();

app.MapGet("/api/referral/payouts/mine", async (
    HttpContext context,
    MemberStore members,
    ReferralStore referrals,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();

    return Results.Ok(await referrals.GetPayoutsForMemberAsync(member.Id, cancellationToken));
}).RequireAuthorization();

app.MapGet("/api/referral/referred-members", async (
    HttpContext context,
    MemberStore members,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();

    return Results.Ok(await members.GetReferredMembersAsync(member.Id, cancellationToken));
}).RequireAuthorization();

app.MapPost("/api/referral/payouts", async (
    ReferralPayoutCreateRequest request,
    HttpContext context,
    MemberStore members,
    ReferralStore referrals,
    CancellationToken cancellationToken) =>
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
        return Results.Unauthorized();

    ReferralPayoutResult result = await referrals.CreatePayoutRequestAsync(
        member.Id,
        member.DisplayName,
        member.Username,
        request.AmountWon,
        request.BankInfo,
        cancellationToken);
    return result.Success ? Results.Ok(result.Payout) : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization();

app.Map("/ws/chat", async context =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    Guid? memberId = GetMemberId(context.User);
    if (memberId is null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    var members = context.RequestServices.GetRequiredService<MemberStore>();
    Member? member = await members.GetByIdAsync(memberId.Value, context.RequestAborted);
    if (member is null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
    var chat = context.RequestServices.GetRequiredService<ChatService>();
    await chat.HandleSocketAsync(socket, member, context.RequestAborted);
});

app.MapGet("/api/admin/summary", async (
    MemberStore members,
    ChatService chat,
    CancellationToken cancellationToken) =>
{
    IReadOnlyList<MemberView> memberList = await members.GetMembersAsync(cancellationToken);
    IReadOnlyList<ChatMessage> messages = await chat.GetMessagesAsync(cancellationToken);
    return Results.Ok(new
    {
        memberCount = memberList.Count,
        mutedCount = memberList.Count(member => member.IsMuted),
        premiumCount = memberList.Count(member => member.IsAdmin || member.IsPremiumActive),
        messageCount = messages.Count,
        onlineCount = chat.OnlineCount
    });
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapGet("/api/studio/alerts", (BroadcastAlertService alerts) => Results.Ok(alerts.GetLatest()))
    .RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin, MemberRoles.Broadcaster));

app.MapGet("/api/admin/reports", async (ModerationService moderation, CancellationToken cancellationToken) =>
    Results.Ok(await moderation.GetReportsAsync(cancellationToken)))
    .RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin, MemberRoles.ChatModerator));

app.MapPut("/api/admin/reports/{reportId:guid}", async (
    Guid reportId,
    ReportStatusRequest request,
    HttpContext context,
    MemberStore members,
    ModerationService moderation,
    CancellationToken cancellationToken) =>
{
    Member? actor = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (actor is null) return Results.Unauthorized();
    ReportItem? report = await moderation.SetReportStatusAsync(reportId, request.Status ?? "Resolved", actor, cancellationToken);
    if (report is null) return Results.NotFound(new { error = "신고 내역을 찾을 수 없습니다." });
    await moderation.RecordActivityAsync(actor, "ReportStatusChanged", report.Id.ToString("D"), report.Status, cancellationToken);
    return Results.Ok(report);
}).RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin, MemberRoles.ChatModerator));

app.MapGet("/api/admin/activity-logs", async (ModerationService moderation, CancellationToken cancellationToken) =>
    Results.Ok(await moderation.GetActivityLogsAsync(cancellationToken)))
    .RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin));

app.MapPut("/api/admin/members/{memberId:guid}/tier", async (
    Guid memberId,
    MemberTierRequest request,
    MemberStore members,
    CancellationToken cancellationToken) =>
{
    MemberResult result = await members.SetTierAsync(memberId, request.Tier ?? string.Empty, cancellationToken);
    return result.Success && result.Member is not null
        ? Results.Ok(MemberStore.ToView(result.Member))
        : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapPut("/api/admin/members/{memberId:guid}/role", async (
    Guid memberId,
    MemberRoleRequest request,
    MemberStore members,
    CancellationToken cancellationToken) =>
{
    MemberResult result = await members.SetRoleAsync(memberId, request.Role ?? string.Empty, cancellationToken);
    return result.Success && result.Member is not null
        ? Results.Ok(MemberStore.ToView(result.Member))
        : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin));

app.MapDelete("/api/admin/members/{memberId:guid}", async (
    Guid memberId,
    MemberStore members,
    CancellationToken cancellationToken) =>
{
    bool deleted = await members.DeleteAsync(memberId, cancellationToken);
    return deleted
        ? Results.Ok(new { success = true })
        : Results.BadRequest(new { error = "운영자 계정은 삭제할 수 없습니다." });
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapGet("/api/admin/members", async (MemberStore members, CancellationToken cancellationToken) =>
    Results.Ok(await members.GetMembersAsync(cancellationToken)))
    .RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapPost("/api/admin/password", async (
    ChangePasswordRequest request,
    HttpContext context,
    MemberStore members,
    CancellationToken cancellationToken) =>
{
    Guid? memberId = GetMemberId(context.User);
    if (memberId is null)
        return Results.Unauthorized();

    MemberResult result = await members.ChangePasswordAsync(
        memberId.Value,
        request.CurrentPassword ?? string.Empty,
        request.NewPassword ?? string.Empty,
        cancellationToken);
    return result.Success
        ? Results.Ok(new { success = true })
        : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapPost("/api/admin/broadcast-key/rotate", async (
    HttpContext context,
    BroadcastSecurityService broadcastSecurity,
    CancellationToken cancellationToken) =>
{
    try
    {
        BroadcastCredentials credentials = await broadcastSecurity.RotateAsync(cancellationToken);
        string host = context.Request.Host.Host;
        return Results.Ok(new
        {
            rtmpServerUrl = $"rtmp://{host}:1935",
            streamKey = credentials.StreamKey
        });
    }
    catch (InvalidOperationException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapPut("/api/admin/live/info", async (
    BroadcastInfoUpdateRequest request,
    BroadcastInfoService broadcastInfo,
    CancellationToken cancellationToken) =>
{
    BroadcastInfoResult result = await broadcastInfo.UpdateAsync(
        request.Title ?? string.Empty,
        request.Description ?? string.Empty,
        request.Notice ?? string.Empty,
        request.ScheduledAt,
        cancellationToken);
    return result.Success && result.Info is not null
        ? Results.Ok(result.Info)
        : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin, MemberRoles.Broadcaster));

app.MapGet("/api/admin/messages", async (ChatService chat, CancellationToken cancellationToken) =>
    Results.Ok(await chat.GetMessagesAsync(cancellationToken)))
    .RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin, MemberRoles.ChatModerator));

app.MapGet("/api/admin/chat/policy", async (ChatPolicyService chatPolicy, CancellationToken cancellationToken) =>
    Results.Ok(await chatPolicy.GetAsync(cancellationToken)))
    .RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin, MemberRoles.ChatModerator));

app.MapPut("/api/admin/chat/policy", async (
    ChatPolicyUpdateRequest request,
    ChatPolicyService chatPolicy,
    ChatService chat,
    CancellationToken cancellationToken) =>
{
    ChatPolicyResult result = await chatPolicy.UpdateAsync(
        request.PinnedNotice ?? string.Empty,
        request.SlowModeSeconds,
        request.BlockedWords ?? [],
        cancellationToken);
    if (!result.Success || result.Policy is null)
        return Results.BadRequest(new { error = result.Error });

    await chat.BroadcastPolicyAsync(result.Policy, cancellationToken);
    return Results.Ok(result.Policy);
}).RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin, MemberRoles.ChatModerator));

app.MapGet("/api/admin/ticker", async (TickerService ticker, CancellationToken cancellationToken) =>
    Results.Ok(await ticker.GetAsync(cancellationToken)))
    .RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapPost("/api/admin/ticker", async (
    TickerCreateRequest request,
    TickerService ticker,
    CancellationToken cancellationToken) =>
{
    TickerResult result = await ticker.AddAsync(request.Text ?? string.Empty, cancellationToken);
    return result.Success
        ? Results.Ok(result.Message)
        : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin, MemberRoles.ChatModerator));

app.MapDelete("/api/admin/ticker/{messageId:guid}", async (
    Guid messageId,
    TickerService ticker,
    CancellationToken cancellationToken) =>
{
    bool removed = await ticker.DeleteAsync(messageId, cancellationToken);
    return removed
        ? Results.Ok(new { success = true })
        : Results.NotFound(new { error = "스크롤 공지를 찾을 수 없습니다." });
}).RequireAuthorization(policy => policy.RequireRole(MemberRoles.Admin, MemberRoles.ChatModerator));

app.MapPost("/api/admin/members/{memberId:guid}/mute", async (
    Guid memberId,
    MuteRequest request,
    MemberStore members,
    ChatService chat,
    CancellationToken cancellationToken) =>
{
    if (request.Muted && request.DurationMinutes is not null &&
        request.DurationMinutes is not (10 or 60 or 1440))
        return Results.BadRequest(new { error = "채팅 제한 시간은 10분·1시간·24시간 또는 영구 중에서 선택해 주세요." });

    DateTimeOffset? mutedUntil = request.Muted && request.DurationMinutes is int duration
        ? DateTimeOffset.Now.AddMinutes(duration)
        : null;
    Member? updated = await members.SetChatRestrictionAsync(memberId, request.Muted, mutedUntil, cancellationToken);
    if (updated is null)
        return Results.BadRequest(new { error = "운영자 계정은 채팅을 제한할 수 없습니다." });

    MemberView view = MemberStore.ToView(updated);
    await chat.BroadcastMemberStateAsync(memberId, view.IsMuted, view.MutedUntil, cancellationToken);
    return Results.Ok(view);
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapDelete("/api/admin/messages/{messageId:guid}", async (
    Guid messageId,
    ChatService chat,
    CancellationToken cancellationToken) =>
{
    bool removed = await chat.DeleteMessageAsync(messageId, cancellationToken);
    return removed ? Results.Ok(new { success = true }) : Results.NotFound(new { error = "메시지를 찾을 수 없습니다." });
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapGet("/api/admin/education/videos", async (EducationVideoService videos, CancellationToken cancellationToken) =>
    Results.Ok(await videos.GetVideosAsync(true, cancellationToken)))
    .RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapPost("/api/admin/education/videos", UploadEducationVideoAsync)
    .RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapPut("/api/admin/education/videos/{id}", async (
    string id,
    EducationVideoUpdateRequest request,
    EducationVideoService videos,
    CancellationToken cancellationToken) =>
{
    EducationVideoResult result = await videos.UpdateAsync(id, request.Title, request.Description, request.IsPublished, cancellationToken);
    return result.Success ? Results.Ok(result.Video) : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapDelete("/api/admin/education/videos/{id}", async (
    string id,
    EducationVideoService videos,
    CancellationToken cancellationToken) =>
{
    EducationVideoResult result = await videos.DeleteAsync(id, cancellationToken);
    return result.Success ? Results.Ok(new { success = true }) : Results.BadRequest(new { error = result.Error });
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapGet("/health", (MediaServerHostedService mediaServer) => Results.Ok(new
{
    web = "ready",
    mediaServer = mediaServer.IsRunning ? "ready" : "starting",
    timestamp = DateTimeOffset.Now
}));

app.Run();

static async Task StreamEducationVideoAsync(
    string id,
    HttpContext context,
    MemberStore members,
    EducationVideoService videos,
    CancellationToken cancellationToken)
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    if (!MemberTiers.CanWatchEducation(member))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    EducationVideoItem? video = await videos.GetVideoAsync(id, context.User.IsInRole("Admin"), cancellationToken);
    if (video is null)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    string? localVideoPath = await videos.GetLocalVideoPathAsync(id, cancellationToken);
    if (localVideoPath is null)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    context.Response.Headers.CacheControl = "private, no-store";
    string contentType = Path.GetExtension(localVideoPath).ToLowerInvariant() switch
    {
        ".webm" => "video/webm",
        ".mov" => "video/quicktime",
        _ => "video/mp4"
    };
    await Results.File(localVideoPath, contentType: contentType, enableRangeProcessing: true).ExecuteAsync(context);
}

static async Task UploadEducationVideoAsync(
    HttpContext context,
    EducationVideoService videos,
    CancellationToken cancellationToken)
{
    if (!context.Request.HasFormContentType)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = "잘못된 요청 형식입니다." }, cancellationToken);
        return;
    }

    IFormCollection form = await context.Request.ReadFormAsync(cancellationToken);
    string title = form["title"].ToString();
    string description = form["description"].ToString();
    IFormFile? file = form.Files["file"];
    if (file is null || file.Length == 0)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = "업로드할 영상 파일을 선택해 주세요." }, cancellationToken);
        return;
    }

    EducationVideoResult result;
    await using (Stream stream = file.OpenReadStream())
    {
        result = await videos.UploadAsync(title, description, stream, file.FileName, cancellationToken);
    }

    if (!result.Success)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = result.Error }, cancellationToken);
        return;
    }
    await context.Response.WriteAsJsonAsync(result.Video, cancellationToken);
}

static async Task CreateBoardPostAsync(
    HttpContext context,
    MemberStore members,
    BoardStore boardStore,
    CancellationToken cancellationToken)
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    if (!context.Request.HasFormContentType)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = "잘못된 요청 형식입니다." }, cancellationToken);
        return;
    }

    IFormCollection form = await context.Request.ReadFormAsync(cancellationToken);
    string board = form["board"].ToString();
    string title = form["title"].ToString();
    string content = form["content"].ToString();

    // 공지사항 게시판은 운영자만 글을 쓸 수 있다. 수익인증/질문 게시판은 기존처럼
    // 로그인한 회원이면 누구나 작성 가능하다.
    if (board == BoardTypes.Notice && member.Role != MemberRoles.Admin)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new { error = "공지사항은 운영자만 작성할 수 있습니다." }, cancellationToken);
        return;
    }

    var streams = new List<Stream>();
    try
    {
        var images = new List<(Stream Stream, string FileName)>();
        foreach (IFormFile file in form.Files)
        {
            if (file.Length == 0)
                continue;
            Stream stream = file.OpenReadStream();
            streams.Add(stream);
            images.Add((stream, file.FileName));
        }

        BoardPostResult result = await boardStore.CreateAsync(board, member.Id, member.DisplayName, title, content, images, cancellationToken);
        if (!result.Success)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { error = result.Error }, cancellationToken);
            return;
        }
        await context.Response.WriteAsJsonAsync(result.Post, cancellationToken);
    }
    finally
    {
        foreach (Stream stream in streams)
            await stream.DisposeAsync();
    }
}

static async Task StreamLiveAssetAsync(
    string? assetPath,
    HttpContext context,
    MemberStore members,
    IHttpClientFactory httpClientFactory,
    CancellationToken cancellationToken)
{
    Member? member = await GetCurrentMemberAsync(context, members, cancellationToken);
    if (member is null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    if (!MemberTiers.CanWatchLive(member))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    string safePath = (assetPath ?? string.Empty).Replace('\\', '/').TrimStart('/');
    if (safePath.Contains("..", StringComparison.Ordinal))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    string upstreamPath = $"live/{safePath}{context.Request.QueryString}";
    using var request = new HttpRequestMessage(HttpMethod.Get, upstreamPath);
    if (context.Request.Headers.Range.Count > 0)
        request.Headers.TryAddWithoutValidation("Range", context.Request.Headers.Range.ToString());

    HttpClient client = httpClientFactory.CreateClient("MediaHls");
    using HttpResponseMessage upstream = await client.SendAsync(
        request,
        HttpCompletionOption.ResponseHeadersRead,
        cancellationToken);

    context.Response.StatusCode = (int)upstream.StatusCode;
    context.Response.Headers.CacheControl = "private, no-store";
    if (!upstream.IsSuccessStatusCode)
        return;

    context.Response.ContentType = upstream.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
    if (upstream.Content.Headers.ContentLength is long length)
        context.Response.ContentLength = length;
    if (upstream.Content.Headers.ContentRange is not null)
        context.Response.Headers.ContentRange = upstream.Content.Headers.ContentRange.ToString();

    await upstream.Content.CopyToAsync(context.Response.Body, cancellationToken);
}

static async Task<Member?> GetCurrentMemberAsync(
    HttpContext context,
    MemberStore members,
    CancellationToken cancellationToken)
{
    Guid? memberId = GetMemberId(context.User);
    return memberId is null ? null : await members.GetByIdAsync(memberId.Value, cancellationToken);
}

static Guid? GetMemberId(ClaimsPrincipal user) =>
    Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out Guid id) ? id : null;

static string BuildWebRtcUrl(HttpContext context)
{
    string host = context.Request.Host.Host;
    string formattedHost = host.Contains(':', StringComparison.Ordinal) ? $"[{host}]" : host;
    string scheme = context.Request.IsHttps ? "https" : "http";
    return $"{scheme}://{formattedHost}:8889/live-webrtc/whep";
}

static async Task SignInMemberAsync(HttpContext context, Member member)
{
    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, member.Id.ToString()),
        new(ClaimTypes.Name, member.Username),
        new("display_name", member.DisplayName)
    };
    if (MemberRoles.IsValid(member.Role) && member.Role != MemberRoles.Member)
        claims.Add(new Claim(ClaimTypes.Role, MemberRoles.Normalize(member.Role)));

    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    await context.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(identity),
        new AuthenticationProperties { IsPersistent = true, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(12) });
}

static string ResolveContentRoot()
{
    string executableDirectory = AppContext.BaseDirectory;
    if (Directory.Exists(Path.Combine(executableDirectory, "wwwroot")))
        return executableDirectory;

    string sourceDirectory = Path.GetFullPath(Path.Combine(executableDirectory, "..", "..", ".."));
    if (Directory.Exists(Path.Combine(sourceDirectory, "wwwroot")))
        return sourceDirectory;

    return Directory.GetCurrentDirectory();
}
