using BusBooking.Application.Common.Interfaces;
using BusBooking.Application.Identity;
using BusBooking.Domain.Identity.Entities;
using BusBooking.Domain.Identity.Enums;
using Microsoft.AspNetCore.Mvc;
using System.Security.Cryptography;
using System.Text;

namespace BusBooking.Api.Auth;

public static class LocalAuthEndpoints
{
    private const string RefreshTokenCookie  = "rt";
    private const int    MaxFailedAttempts   = 10;
    private const int    LockDurationMinutes = 15;
    private const int    VerificationTokenExpiryHours = 24;
    private const int    ResetTokenExpiryHours = 2;

    public static void MapLocalAuthEndpoints(this WebApplication app) // registers all local authentication endpoints for the applicatio
    {
        var group = app
            .MapGroup("/api/v1/auth")
            .WithTags("LocalAuth")  // This is only for Swagger/OpenAPI.
            .AllowAnonymous() // users cannot log in if the login endpoint itself requires a login so no authentication is required for these endpoints.
            .RequireRateLimiting("auth"); // Maximum 10 requests per minute per IP

        // Sensitive endpoints get a stricter 5/min per IP limit
        group.MapPost("/register",        Register);
        group.MapPost("/login",           Login)         .RequireRateLimiting("auth-strict");
        group.MapPost("/refresh",         Refresh);
        group.MapPost("/logout",          Logout);
        group.MapGet( "/verify-email",    VerifyEmail);
        group.MapPost("/forgot-password", ForgotPassword).RequireRateLimiting("auth-strict");
        group.MapPost("/reset-password",  ResetPassword) .RequireRateLimiting("auth-strict");
    }

    private static async Task<IResult> Register(     // Creates a new local account and sends an email verification link.
        RegisterRequest body,
        IAppUserRepository userRepo,
        ILocalCredentialRepository credRepo,
        IPasswordService passwords,
        IEmailService email,
        IAuthAuditLogRepository audit,
        HttpContext ctx,
        CancellationToken ct)
    {
        if (!IsValidEmail(body.Email))
            return Results.BadRequest("Invalid email address.");
        if (string.IsNullOrWhiteSpace(body.DisplayName))
            return Results.BadRequest("Display name is required.");
        if (body.Password.Length < 8)
            return Results.BadRequest("Password must be at least 8 characters.");

        var existing = await userRepo.GetByEmailAsync(body.Email.ToLowerInvariant(), ct);
        if (existing is not null)
            return Results.Conflict("An account with this email already exists.");

        var appUserId    = Guid.NewGuid();     // create a 128 bit guid for the new user. This will be used as the primary key in the database and as the subject claim in JWT tokens.
        var user         = AppUser.Create(appUserId, body.Email.ToLowerInvariant(), body.DisplayName);      // This creates an AppUser object, This object exists only in memory no sql 
        var login        = ExternalLogin.Create(appUserId, LoginProvider.Local, body.Email.ToLowerInvariant());  // This table stores how the user authenticates as local login
        var passwordHash = passwords.Hash(body.Password);         // store the hash password in memory
        var credential   = LocalCredential.Create(appUserId, passwordHash); // This creates the LocalCredential object

        var (rawToken, tokenHash) = GenerateToken();   // generate token for email verification, the raw token is sent to the user via email, while the hash is stored in the database for security.
        credential.SetEmailVerificationToken(tokenHash,
            DateTime.UtcNow.AddHours(VerificationTokenExpiryHours)); // stores the hash of the token and its expiry time in the LocalCredential object

        await userRepo.AddAsync(user, ct); // EF Core starts tracking the entity
        await userRepo.AddExternalLoginAsync(login, ct);     // EF simply tracks another entity
        await credRepo.AddAsync(credential, ct);
        await credRepo.SaveChangesAsync(ct);    // generates the SQL INSERT statements and executes them against the database, persisting the new user, login, and credential records.

        var verifyUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}/api/v1/auth/verify-email?token={rawToken}";
        await email.SendEmailVerificationAsync(user.Email, user.DisplayName, verifyUrl, ct); // This calls the email service

        await audit.AddAsync(AuthAuditLog.Create(       // record the registration event in the audit log
            AuthAuditLog.Events.Register, success: true,
            email: user.Email, appUserId: appUserId,
            ipAddress: GetClientIp(ctx), userAgent: GetUserAgent(ctx)), ct);
        await audit.SaveChangesAsync(ct);    // EF Core generates SQL to store log entry in the database

        return Results.Created($"/api/v1/users/{appUserId}", new      // ASP.NET Core Minimal API helper.
        {
            message = "Registration successful. Check your email to verify your account.",
            userId  = appUserId
        });
    }

    private static async Task<IResult> Login(     // Authenticates a user with email/password and issues an access token plus refresh cookie.
        LoginRequest body,
        IAppUserRepository userRepo,
        ILocalCredentialRepository credRepo,
        IRefreshTokenRepository refreshRepo,
        IPasswordService passwords,
        IJwtTokenService jwt,
        IAuthAuditLogRepository audit,
        HttpContext ctx,
        CancellationToken ct)
    {
        var ip        = GetClientIp(ctx);        // extracts the client's IP address for security and auditing.
        var userAgent = GetUserAgent(ctx);        // User-Agent tells the server which browser, operating system, or client application made the request.

        var user = await userRepo.GetByEmailAsync(body.Email.ToLowerInvariant(), ct);
        if (user is null)
        {
            await RecordAudit(audit, AuthAuditLog.Events.LoginFailure, false, body.Email, null, ip, userAgent, ct);
            return Results.Unauthorized();
        }

        var credential = await credRepo.GetByAppUserIdAsync(user.Id, ct); // This searches the LocalCredentials table for a record matching the user's ID. If found, it returns the LocalCredential object; otherwise, it returns null.
        if (credential is null)      // This account exists but can only log in using Microsoft.
        {
            await RecordAudit(audit, AuthAuditLog.Events.LoginFailure, false, body.Email, user.Id, ip, userAgent, ct);
            return Results.Unauthorized(); 
        }

        if (credential.IsLocked())   // account is temporarily locked. Usually this happens after multiple failed password attempts.
        {
            await RecordAudit(audit, AuthAuditLog.Events.LoginLocked, false, body.Email, user.Id, ip, userAgent, ct);
            return Results.Problem("Account is temporarily locked due to too many failed attempts.",
                statusCode: StatusCodes.Status423Locked);
        }

        if (!passwords.Verify(body.Password, credential.PasswordHash))
        {
            credential.RecordFailedLogin(MaxFailedAttempts, TimeSpan.FromMinutes(LockDurationMinutes)); // This method increments the FailedLoginAttempts counter and checks if it has reached the MaxFailedAttempts threshold. If so, it sets the LockoutEnd property to the current time plus the LockDurationMinutes, effectively locking the account for that duration.
            await credRepo.SaveChangesAsync(ct); // EF Core detects changes and generates an UPDATE. LockedUntil = NULL
            await RecordAudit(audit, AuthAuditLog.Events.LoginFailure, false, body.Email, user.Id, ip, userAgent, ct);
            return Results.Unauthorized();
        }

        if (!user.EmailVerified)
            return Results.Problem("Email address has not been verified. Check your inbox for the verification link.",
                statusCode: StatusCodes.Status403Forbidden);
 
        credential.RecordSuccessfulLogin(); // This method resets the FailedLoginAttempts counter to 0 and clears the LockoutEnd property, effectively unlocking the account if it was previously locked.
        await credRepo.SaveChangesAsync(ct); // EF Core detects changes and generates an UPDATE. LockedUntil = NULL

        var roles       = user.Roles.Select(r => r.RoleName); // This line extracts the role names from the user's roles collection. The roles are used to generate claims in the JWT, which can be used for authorization in the application.
        var accessToken = jwt.IssueAccessToken(user.Id, user.Email, user.DisplayName, roles);  // This service creates the JWT.

        var (rawRefresh, refreshHash) = GenerateToken(); // The raw token is sent to the user's browser. Hash is store in db.
        var expiresAt = DateTime.UtcNow.AddDays(7);           // refresh token is valid for 7 days.
        var refresh   = RefreshToken.Create(user.Id, refreshHash, expiresAt); // A new RefreshToken entity is created.
        await refreshRepo.AddAsync(refresh, ct);          // Adds the entity to the repository.
        await refreshRepo.SaveChangesAsync(ct);         // Adds the entity to db.
 
        SetRefreshCookie(ctx, rawRefresh, expiresAt);    // This sends the raw refresh token to the browser.

        await RecordAudit(audit, AuthAuditLog.Events.LoginSuccess, true, body.Email, user.Id, ip, userAgent, ct);

        return Results.Ok(new
        {
            accessToken,                                // JWT Token
            expiresIn = jwt.AccessTokenExpiryMinutes * 60,
            tokenType = "Bearer"
        }); // The refresh token is not included in the JSON because it has already been sent securely as an HttpOnly cookie.
    }

    private static async Task<IResult> Refresh(     // Issues a new access token using the refresh token cookie, rotating it and detecting reuse.
        IAppUserRepository userRepo,
        ILocalCredentialRepository credRepo,
        IRefreshTokenRepository refreshRepo,
        IJwtTokenService jwt,
        IAuthAuditLogRepository audit,
        ILoggerFactory loggerFactory,
        HttpContext ctx,
        CancellationToken ct)
    {
        var rawToken = ctx.Request.Cookies[RefreshTokenCookie];
        if (string.IsNullOrEmpty(rawToken)) return Results.Unauthorized();

        var tokenHash  = HashToken(rawToken);
        var stored     = await refreshRepo.GetByTokenHashAsync(tokenHash, ct);
        if (stored is null) return Results.Unauthorized();

        if (!stored.IsActive)
        {
            // Token reuse detected — revoke entire family and alert via log
            await refreshRepo.RevokeAllForUserAsync(stored.AppUserId, ct);
            await refreshRepo.SaveChangesAsync(ct);
            ClearRefreshCookie(ctx);

            loggerFactory.CreateLogger("BusBooking.Auth").LogWarning(
                "Refresh token reuse detected for user {UserId} from IP {Ip} — all sessions revoked.",
                stored.AppUserId, GetClientIp(ctx));

            await RecordAudit(audit, AuthAuditLog.Events.TokenReuse, false,
                email: "", appUserId: stored.AppUserId,
                ip: GetClientIp(ctx), userAgent: GetUserAgent(ctx), ct);

            return Results.Unauthorized();
        }

        var user = await userRepo.GetByIdAsync(stored.AppUserId, ct);
        if (user is null) return Results.Unauthorized();

        var (rawNew, hashNew) = GenerateToken();
        var expiresAt = DateTime.UtcNow.AddDays(7);
        var newToken  = RefreshToken.Create(user.Id, hashNew, expiresAt);

        stored.Revoke(newToken.Id);
        await refreshRepo.AddAsync(newToken, ct);
        await refreshRepo.SaveChangesAsync(ct);

        var roles       = user.Roles.Select(r => r.RoleName);
        var accessToken = jwt.IssueAccessToken(user.Id, user.Email, user.DisplayName, roles);
        SetRefreshCookie(ctx, rawNew, expiresAt);

        return Results.Ok(new
        {
            accessToken,
            expiresIn = jwt.AccessTokenExpiryMinutes * 60,
            tokenType = "Bearer"
        });
    }

    private static async Task<IResult> Logout(     // Revokes the current refresh token and clears the session cookie.
        IRefreshTokenRepository refreshRepo,
        IAuthAuditLogRepository audit,
        HttpContext ctx,
        CancellationToken ct)
    {
        var rawToken = ctx.Request.Cookies[RefreshTokenCookie];
        Guid? userId = null;
        if (!string.IsNullOrEmpty(rawToken))
        {
            var stored = await refreshRepo.GetByTokenHashAsync(HashToken(rawToken), ct);
            if (stored is not null && stored.IsActive)
            {
                userId = stored.AppUserId;
                stored.Revoke();
                await refreshRepo.SaveChangesAsync(ct);
            }
        }
        ClearRefreshCookie(ctx);

        await RecordAudit(audit, AuthAuditLog.Events.Logout, true,
            email: "", appUserId: userId,
            ip: GetClientIp(ctx), userAgent: GetUserAgent(ctx), ct);

        return Results.NoContent();
    }

    private static async Task<IResult> VerifyEmail(     // Confirms a user's email address using the verification token.
        [FromQuery] string token,
        ILocalCredentialRepository credRepo,
        IAuthAuditLogRepository audit,
        HttpContext ctx,
        CancellationToken ct)
    {
        var tokenHash  = HashToken(token);
        var credential = await credRepo.GetByEmailVerificationTokenAsync(tokenHash, ct);
        if (credential is null)
            return Results.BadRequest("Verification link is invalid or has expired.");

        credential.AppUser.VerifyEmail();
        credential.ClearEmailVerificationToken();
        await credRepo.SaveChangesAsync(ct);

        await RecordAudit(audit, AuthAuditLog.Events.EmailVerified, true,
            email: credential.AppUser.Email, appUserId: credential.AppUserId,
            ip: GetClientIp(ctx), userAgent: GetUserAgent(ctx), ct);

        return Results.Ok(new { message = "Email verified successfully. You can now log in." });
    }

    private static async Task<IResult> ForgotPassword(     // Sends a password reset link if the email matches an existing account.
        ForgotPasswordRequest body,
        IAppUserRepository userRepo,
        ILocalCredentialRepository credRepo,
        IEmailService email,
        IAuthAuditLogRepository audit,
        HttpContext ctx,
        CancellationToken ct)
    {
        // Always return 200 to prevent user enumeration
        var user = await userRepo.GetByEmailAsync(body.Email.ToLowerInvariant(), ct);
        if (user is not null)
        {
            var credential = await credRepo.GetByAppUserIdAsync(user.Id, ct);
            if (credential is not null)
            {
                var (rawToken, tokenHash) = GenerateToken();
                credential.SetPasswordResetToken(tokenHash,
                    DateTime.UtcNow.AddHours(ResetTokenExpiryHours));
                await credRepo.SaveChangesAsync(ct);

                var resetUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}" +
                               $"/reset-password?token={rawToken}";
                await email.SendPasswordResetAsync(user.Email, user.DisplayName, resetUrl, ct);

                await RecordAudit(audit, AuthAuditLog.Events.ForgotPassword, true,
                    email: user.Email, appUserId: user.Id,
                    ip: GetClientIp(ctx), userAgent: GetUserAgent(ctx), ct);
            }
        }

        return Results.Ok(new
        {
            message = "If an account with that email exists, a reset link has been sent."
        });
    }

    private static async Task<IResult> ResetPassword(     // Resets the account password using a valid reset token.
        ResetPasswordRequest body,
        ILocalCredentialRepository credRepo,
        IRefreshTokenRepository refreshRepo,
        IPasswordService passwords,
        IAuthAuditLogRepository audit,
        HttpContext ctx,
        CancellationToken ct)
    {
        if (body.NewPassword.Length < 8)
            return Results.BadRequest("Password must be at least 8 characters.");

        var tokenHash  = HashToken(body.Token);
        var credential = await credRepo.GetByPasswordResetTokenAsync(tokenHash, ct);
        if (credential is null)
            return Results.BadRequest("Reset link is invalid or has expired.");

        credential.UpdatePasswordHash(passwords.Hash(body.NewPassword));
        credential.ClearPasswordResetToken();

        // Invalidate all active sessions after a password change
        await refreshRepo.RevokeAllForUserAsync(credential.AppUserId, ct);
        await refreshRepo.SaveChangesAsync(ct);

        await RecordAudit(audit, AuthAuditLog.Events.PasswordReset, true,
            email: "", appUserId: credential.AppUserId,
            ip: GetClientIp(ctx), userAgent: GetUserAgent(ctx), ct);

        return Results.Ok(new { message = "Password reset successfully. You can now log in." });
    }

    // ── Cookie helpers ─────────────────────────────────────────────────────

    private static void SetRefreshCookie(HttpContext ctx, string rawToken, DateTime expiresAt)
    {
        ctx.Response.Cookies.Append(RefreshTokenCookie, rawToken, new CookieOptions
        {
            HttpOnly  = true,
            Secure    = true,
            SameSite  = SameSiteMode.Strict,
            Expires   = expiresAt,
            Path      = "/api/v1/auth"  // restrict to auth routes only
        });
    }

    private static void ClearRefreshCookie(HttpContext ctx)
    {
        ctx.Response.Cookies.Delete(RefreshTokenCookie, new CookieOptions
        {
            HttpOnly  = true,
            Secure    = true,
            SameSite  = SameSiteMode.Strict,
            Path      = "/api/v1/auth"
        });
    }

    // ── Token utilities ────────────────────────────────────────────────────

    private static (string raw, string hash) GenerateToken()      // generates a token for email verification, password reset, or refresh token. The raw token is sent to the user, while the hash is stored in the database for security.
    {
        var raw  = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                       .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        return (raw, HashToken(raw));
    }

    private static string HashToken(string raw)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool IsValidEmail(string email) =>
        !string.IsNullOrWhiteSpace(email) &&
        email.Contains('@') &&
        email.IndexOf('@') > 0 &&
        email.IndexOf('@') < email.Length - 2;

    private static string? GetClientIp(HttpContext ctx) =>
        ctx.Connection.RemoteIpAddress?.ToString();

    private static string? GetUserAgent(HttpContext ctx) =>
        ctx.Request.Headers.UserAgent.FirstOrDefault();

    private static async Task RecordAudit(
        IAuthAuditLogRepository audit,
        string eventType, bool success,
        string email, Guid? appUserId,
        string? ip, string? userAgent,
        CancellationToken ct)
    {
        try
        {
            await audit.AddAsync(AuthAuditLog.Create(eventType, success, email, appUserId, ip, userAgent), ct);
            await audit.SaveChangesAsync(ct);
        }
        catch
        {
            // Audit failures must never surface as 5xx to the caller
        }
    }
}

// ── Request/response records ───────────────────────────────────────────────
public sealed record RegisterRequest(string Email, string Password, string DisplayName);
public sealed record LoginRequest(string Email, string Password);
public sealed record ForgotPasswordRequest(string Email);
public sealed record ResetPasswordRequest(string Token, string NewPassword);
