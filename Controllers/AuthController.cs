using ECommerce.DTOs;
using ECommerce.Models;
using ECommerce.Services;
using ECommerce.Utils;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Hosting;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using System.Threading.RateLimiting;

namespace ECommerce.Controllers;

[ApiController]
[Route("api/[controller]")]
[EnableRateLimiting("auth")]
public class AuthController : ControllerBase
{
    private const string AccessTokenCookie = "authToken";
    private const string RefreshTokenCookie = "refreshToken";
    private readonly IAuthService _authService;
    private readonly IValidator<RegisterRequest> _registerValidator;
    private readonly IValidator<LoginRequest> _loginValidator;
    private readonly IValidator<RequestPasswordResetRequest> _passwordResetValidator;
    private readonly IValidator<VerifyPasswordResetRequest> _verifyPasswordResetValidator;
    private readonly IConfiguration _configuration;
    private readonly IRecaptchaService _recaptchaService;
    private readonly IHostEnvironment _environment;
    private readonly ITenantMembershipService _memberships;
    private readonly ITenantContext _tenantContext;
    private readonly ITeamService _team;
    private readonly ISocialAuthConfigService _socialAuth;
    private readonly ISocialAuthIdTokenVerifier _idTokenVerifier;
    private readonly IEntitlementService _entitlements;

    public AuthController(
        IAuthService authService,
        IValidator<RegisterRequest> registerValidator,
        IValidator<LoginRequest> loginValidator,
        IValidator<RequestPasswordResetRequest> passwordResetValidator,
        IValidator<VerifyPasswordResetRequest> verifyPasswordResetValidator,
        IConfiguration configuration,
        IRecaptchaService recaptchaService,
        IHostEnvironment environment,
        ITenantMembershipService memberships,
        ITenantContext tenantContext,
        ITeamService team,
        ISocialAuthConfigService socialAuth,
        ISocialAuthIdTokenVerifier idTokenVerifier,
        IEntitlementService entitlements)
    {
        _authService = authService;
        _registerValidator = registerValidator;
        _loginValidator = loginValidator;
        _passwordResetValidator = passwordResetValidator;
        _verifyPasswordResetValidator = verifyPasswordResetValidator;
        _configuration = configuration;
        _recaptchaService = recaptchaService;
        _environment = environment;
        _memberships = memberships;
        _tenantContext = tenantContext;
        _team = team;
        _socialAuth = socialAuth;
        _idTokenVerifier = idTokenVerifier;
        _entitlements = entitlements;
    }

    private async Task<UserResponse> ToUserResponseAsync(User user)
    {
        var isPlatformAdmin = user.Role == UserRole.Admin;
        var hostTenantId = TenantScope.TenantId(_tenantContext);
        var membership = await _memberships.GetActiveOperatorAsync(user.Id, hostTenantId);
        var canManageStore = isPlatformAdmin
            || (membership != null && membership.TenantId == hostTenantId)
            || (membership != null && hostTenantId == TenantScope.DefaultTenantId);

        // Prefer host-scoped membership; platform Admin falls back to current host tenant/store.
        var tenantId = membership?.TenantId
            ?? (isPlatformAdmin ? hostTenantId : (Guid?)null);
        var storeId = membership?.StoreId
            ?? (isPlatformAdmin ? TenantScope.StoreId(_tenantContext) : (Guid?)null);

        return new UserResponse
        {
            Id = user.Id.ToString(),
            Email = user.Email,
            Name = user.Name,
            Role = user.Role.ToString().ToLower(),
            PhoneNumber = user.PhoneNumber,
            CanManagePlatform = isPlatformAdmin,
            CanManageStore = canManageStore,
            MembershipRole = membership?.Role ?? (isPlatformAdmin ? "PlatformAdmin" : null),
            TenantId = tenantId?.ToString(),
            StoreId = storeId?.ToString(),
            TenantName = membership?.TenantName,
            StoreName = membership?.StoreName
        };
    }

    [HttpGet("memberships")]
    [Authorize]
    [ProducesResponseType(typeof(IEnumerable<TenantMembershipResponse>), 200)]
    public async Task<IActionResult> ListMemberships()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId == null || !Guid.TryParse(userId, out var userIdGuid))
        {
            return Unauthorized();
        }

        var rows = await _memberships.ListOperatorMembershipsAsync(userIdGuid);
        return Ok(rows.Select(m => new TenantMembershipResponse
        {
            TenantId = m.TenantId.ToString(),
            StoreId = m.StoreId.ToString(),
            Role = m.Role,
            TenantName = m.TenantName,
            StoreName = m.StoreName,
            TenantSlug = m.TenantSlug,
            StoreSlug = m.StoreSlug
        }));
    }

    [HttpPost("switch-tenant")]
    [Authorize]
    [ProducesResponseType(typeof(AuthResponse), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(403)]
    public async Task<IActionResult> SwitchTenant([FromBody] SwitchTenantRequest request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId == null || !Guid.TryParse(userId, out var userIdGuid))
        {
            return Unauthorized();
        }

        if (request.TenantId == Guid.Empty)
        {
            return BadRequest(new { message = "TenantId is required" });
        }

        var user = await _authService.GetUserByIdAsync(userIdGuid);
        if (user == null)
        {
            return Unauthorized();
        }

        var isPlatformAdmin = user.Role == UserRole.Admin;
        if (!isPlatformAdmin)
        {
            var allowed = await _memberships.IsStoreOperatorAsync(userIdGuid, request.TenantId);
            if (!allowed)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "No access to that store" });
            }
        }

        var token = await _authService.GenerateJwtTokenAsync(user, request.TenantId);
        var refreshToken = await _authService.GenerateRefreshTokenAsync(user);
        SetAuthCookies(token, refreshToken);

        // Reflect switched tenant in /me-shaped payload via preferred membership lookup
        var membership = await _memberships.GetActiveOperatorAsync(user.Id, request.TenantId);
        return Ok(new AuthResponse
        {
            Token = token,
            User = new UserResponse
            {
                Id = user.Id.ToString(),
                Email = user.Email,
                Name = user.Name,
                Role = user.Role.ToString().ToLower(),
                PhoneNumber = user.PhoneNumber,
                CanManagePlatform = isPlatformAdmin,
                CanManageStore = true,
                MembershipRole = membership?.Role ?? (isPlatformAdmin ? "PlatformAdmin" : null),
                TenantId = (membership?.TenantId ?? request.TenantId).ToString(),
                StoreId = (membership?.StoreId ?? TenantScope.StoreId(_tenantContext)).ToString(),
                TenantName = membership?.TenantName,
                StoreName = membership?.StoreName
            }
        });
    }

    [HttpPost("accept-invite")]
    [Authorize]
    [ProducesResponseType(typeof(AuthResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> AcceptInvite([FromBody] AcceptInviteRequest request)
    {
        var userIdRaw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userIdRaw == null || !Guid.TryParse(userIdRaw, out var userId))
        {
            return Unauthorized();
        }

        var user = await _authService.GetUserByIdAsync(userId);
        if (user == null)
        {
            return Unauthorized();
        }

        var (ok, result, error) = await _team.AcceptInviteAsync(request.Token, userId, user.Email);
        if (!ok || result == null)
        {
            return BadRequest(new { message = error ?? "Could not accept invite." });
        }

        var token = await _authService.GenerateJwtTokenAsync(user, result.TenantId);
        var refreshToken = await _authService.GenerateRefreshTokenAsync(user);
        SetAuthCookies(token, refreshToken);

        var membership = await _memberships.GetActiveOperatorAsync(user.Id, result.TenantId);
        var userResponse = await ToUserResponseAsync(user);

        return Ok(new AuthResponse
        {
            Token = token,
            User = membership != null
                ? userResponse with
                {
                    CanManageStore = true,
                    MembershipRole = membership.Role,
                    TenantId = membership.TenantId.ToString(),
                    StoreId = membership.StoreId.ToString(),
                    TenantName = membership.TenantName,
                    StoreName = membership.StoreName
                }
                : userResponse with
                {
                    CanManageStore = true,
                    MembershipRole = result.Role,
                    TenantId = result.TenantId.ToString(),
                    StoreId = result.StoreId.ToString()
                }
        });
    }

    [AllowAnonymous]
    [HttpPost("register")]
    [ProducesResponseType(typeof(AuthResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request)
    {
        var validationResult = await _registerValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
        {
            return BadRequest(validationResult.Errors);
        }

        // Verify reCAPTCHA
        var clientIp = ClientIpHelper.GetClientIpAddress(HttpContext);

        var captchaValid = await _recaptchaService.VerifyAsync(request.CaptchaToken, "register", clientIp);
        if (!captchaValid)
        {
            return BadRequest(new { message = "CAPTCHA verification failed. Please try again." });
        }

        var (success, user, errorMessage) = await _authService.RegisterAsync(
            request.Email, request.Password, request.Name, request.PhoneNumber, clientIp, request.ReferralCode);

        if (!success || user == null)
        {
            return BadRequest(new { message = errorMessage ?? "Registration failed" });
        }

        var token = await _authService.GenerateJwtTokenAsync(user);
        var refreshToken = await _authService.GenerateRefreshTokenAsync(user);

        SetAuthCookies(token, refreshToken);

        return Ok(new AuthResponse
        {
            Token = token,
            User = await ToUserResponseAsync(user)
        });
    }

    [AllowAnonymous]
    [HttpPost("login")]
    [ProducesResponseType(typeof(AuthResponse), 200)]
    [ProducesResponseType(401)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        var normalized = request with
        {
            Email = request.Email.Trim().ToLowerInvariant(),
        };

        var validationResult = await _loginValidator.ValidateAsync(normalized);
        if (!validationResult.IsValid)
        {
            return BadRequest(validationResult.Errors);
        }

        var (success, user, token, errorMessage) = await _authService.LoginAsync(
            normalized.Email, request.Password);

        if (!success || user == null || token == null)
        {
            return Unauthorized(new { message = errorMessage ?? "Invalid credentials" });
        }

        var refreshToken = await _authService.GenerateRefreshTokenAsync(user);
        SetAuthCookies(token, refreshToken);

        return Ok(new AuthResponse
        {
            Token = token,
            User = await ToUserResponseAsync(user)
        });
    }

    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(UserResponse), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetCurrentUser()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId == null || !Guid.TryParse(userId, out var userIdGuid))
        {
            return Unauthorized();
        }

        var user = await _authService.GetUserByIdAsync(userIdGuid);
        if (user == null)
        {
            return NotFound();
        }

        return Ok(await ToUserResponseAsync(user));
    }

    [HttpPost("logout")]
    [Authorize]
    [ProducesResponseType(200)]
    public async Task<IActionResult> Logout()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId != null && Guid.TryParse(userId, out var userIdGuid))
        {
            await _authService.LogoutAsync(userIdGuid);
        }

        ClearAuthCookies();

        return Ok(new { message = "Logged out successfully" });
    }

    [HttpPost("refresh")]
    [ProducesResponseType(200)]
    [ProducesResponseType(401)]
    public async Task<IActionResult> Refresh()
    {
        var refreshToken = Request.Cookies[RefreshTokenCookie];
        var result = await _authService.RotateRefreshTokenAsync(refreshToken ?? string.Empty);

        if (!result.Success || result.AccessToken == null || result.RefreshToken == null)
        {
            ClearAuthCookies();
            return Unauthorized(new { message = result.ErrorMessage ?? "Invalid refresh token" });
        }

        SetAuthCookies(result.AccessToken, result.RefreshToken);
        return Ok(new { token = result.AccessToken });
    }

    [HttpPut("profile")]
    [Authorize]
    [ProducesResponseType(typeof(UserResponse), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId == null || !Guid.TryParse(userId, out var userIdGuid))
        {
            return Unauthorized();
        }

        var (success, user, errorMessage) = await _authService.UpdateProfileAsync(
            userIdGuid, request.Name, request.Email, request.PhoneNumber);

        if (!success || user == null)
        {
            return BadRequest(new { message = errorMessage ?? "Failed to update profile" });
        }

        return Ok(await ToUserResponseAsync(user));
    }

    [HttpPut("password")]
    [Authorize]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId == null || !Guid.TryParse(userId, out var userIdGuid))
        {
            return Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(request.CurrentPassword))
        {
            return BadRequest(new { message = "Current password is required" });
        }

        if (string.IsNullOrWhiteSpace(request.NewPassword))
        {
            return BadRequest(new { message = "New password is required" });
        }

        if (request.NewPassword.Length < 6)
        {
            return BadRequest(new { message = "New password must be at least 6 characters long" });
        }

        var (success, errorMessage) = await _authService.ChangePasswordAsync(
            userIdGuid, request.CurrentPassword, request.NewPassword);

        if (!success)
        {
            return BadRequest(new { message = errorMessage ?? "Failed to change password" });
        }

        return Ok(new { message = "Password changed successfully" });
    }

    [HttpPost("password-reset/request")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> RequestPasswordReset([FromBody] RequestPasswordResetRequest request)
    {
        var validationResult = await _passwordResetValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
        {
            return BadRequest(validationResult.Errors);
        }

        var clientIp = ClientIpHelper.GetClientIpAddress(HttpContext);

        await _authService.RequestPasswordResetAsync(request.Email, clientIp);

        // Always return success message for security (don't reveal if email exists)
        return Ok(new { message = "If an account with that email exists, a password reset link has been sent." });
    }

    [HttpPost("password-reset/verify")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> VerifyPasswordReset([FromBody] VerifyPasswordResetRequest request)
    {
        var validationResult = await _verifyPasswordResetValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
        {
            return BadRequest(validationResult.Errors);
        }

        var success = await _authService.VerifyPasswordResetAsync(
            request.Token, request.NewPassword);

        if (!success)
        {
            return BadRequest(new { message = "Invalid or expired reset token" });
        }

        return Ok(new { message = "Password has been reset successfully" });
    }

    [AllowAnonymous]
    [HttpPost("social/google")]
    [ProducesResponseType(typeof(AuthResponse), 200)]
    [ProducesResponseType(400)]
    public Task<IActionResult> SocialGoogle([FromBody] SocialIdTokenRequest request) =>
        CompleteSocialIdTokenAsync(ISocialAuthConfigService.ProviderGoogle, ISocialAuthConfigService.FeatureGoogle, request);

    [AllowAnonymous]
    [HttpPost("social/apple")]
    [ProducesResponseType(typeof(AuthResponse), 200)]
    [ProducesResponseType(400)]
    public Task<IActionResult> SocialApple([FromBody] SocialIdTokenRequest request) =>
        CompleteSocialIdTokenAsync(ISocialAuthConfigService.ProviderApple, ISocialAuthConfigService.FeatureApple, request);

    private async Task<IActionResult> CompleteSocialIdTokenAsync(
        string provider, string featureKey, SocialIdTokenRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.IdToken))
        {
            return BadRequest(new { message = "idToken is required." });
        }

        var tenantId = TenantScope.TenantId(_tenantContext);
        var publicProviders = await _socialAuth.GetPublicProvidersAsync(tenantId);
        var enabled = provider == ISocialAuthConfigService.ProviderGoogle
            ? publicProviders.GoogleEnabled
            : publicProviders.AppleEnabled;
        if (!enabled)
        {
            return BadRequest(new { message = $"{provider} sign-in is not enabled for this store." });
        }

        try
        {
            await _entitlements.EnsureAllowedAsync(tenantId, featureKey);
        }
        catch (EntitlementDeniedException ex)
        {
            return BadRequest(new { message = ex.Message });
        }

        var resolved = await _socialAuth.ResolveEffectiveAsync(tenantId, provider);
        if (resolved == null || string.IsNullOrWhiteSpace(resolved.Value.ClientId))
        {
            return BadRequest(new { message = $"{provider} OAuth is not configured." });
        }

        var clientId = resolved.Value.ClientId!;
        var (ok, subject, email, name, error) = provider == ISocialAuthConfigService.ProviderApple
            ? await _idTokenVerifier.VerifyAppleAsync(request.IdToken, clientId)
            : await _idTokenVerifier.VerifyGoogleAsync(request.IdToken, clientId);

        if (!ok || string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(email))
        {
            return BadRequest(new { message = error ?? "Invalid social login token." });
        }

        var normalizedProvider = provider == ISocialAuthConfigService.ProviderApple ? "Apple" : "Google";
        var (success, user, token, errorMessage) = await _authService.SocialLoginAsync(
            normalizedProvider, subject, email, name ?? email.Split('@')[0]);

        if (!success || user == null || token == null)
        {
            return BadRequest(new { message = errorMessage ?? "Social login failed." });
        }

        var refreshToken = await _authService.GenerateRefreshTokenAsync(user);
        SetAuthCookies(token, refreshToken);

        return Ok(new AuthResponse
        {
            Token = token,
            User = await ToUserResponseAsync(user),
        });
    }

    [HttpGet("external/{provider}")]
    public async Task<IActionResult> ExternalLogin(string provider, [FromServices] IAuthenticationSchemeProvider schemeProvider)
    {
        var scheme = await schemeProvider.GetSchemeAsync(provider);
        if (scheme == null)
        {
            return BadRequest(new { error = $"Social login with '{provider}' is not configured. Please set the OAuth credentials in appsettings." });
        }

        var redirectUrl = Url.Action(nameof(ExternalLoginCallback), "Auth", new { provider }, Request.Scheme);
        var properties = new Microsoft.AspNetCore.Authentication.AuthenticationProperties { RedirectUri = redirectUrl };
        return Challenge(properties, provider);
    }

    [HttpGet("external/{provider}/callback")]
    public async Task<IActionResult> ExternalLoginCallback(string provider)
    {
        var frontendUrl = ResolveFrontendUrl();
        var result = await HttpContext.AuthenticateAsync("Cookies");
        if (!result.Succeeded)
        {
            return Redirect($"{frontendUrl}/login?error=external_login_failed");
        }

        var claims = result.Principal?.Claims.ToList();
        if (claims == null || !claims.Any())
        {
            return Redirect($"{frontendUrl}/login?error=external_login_failed");
        }

        // Extract user information from claims
        var providerId = claims.FirstOrDefault(c => c.Type == ClaimTypes.NameIdentifier)?.Value;
        var email = claims.FirstOrDefault(c => c.Type == ClaimTypes.Email)?.Value;
        var name = claims.FirstOrDefault(c => c.Type == ClaimTypes.Name)?.Value 
                  ?? claims.FirstOrDefault(c => c.Type == "name")?.Value
                  ?? email?.Split('@')[0] ?? "User";

        if (string.IsNullOrEmpty(providerId) || string.IsNullOrEmpty(email))
        {
            return Redirect($"{frontendUrl}/login?error=external_login_failed");
        }

        // Normalize provider name
        var normalizedProvider = provider switch
        {
            "Google" => "Google",
            _ => provider
        };

        // Create or get user via social login
        var (success, user, token, errorMessage) = await _authService.SocialLoginAsync(
            normalizedProvider, providerId, email, name);

        if (!success || user == null || token == null)
        {
            return Redirect($"{frontendUrl}/login?error={Uri.EscapeDataString(errorMessage ?? "external_login_failed")}");
        }

        // Sign out the cookie authentication
        await HttpContext.SignOutAsync("Cookies");

        var refreshToken = await _authService.GenerateRefreshTokenAsync(user);
        SetAuthCookies(token, refreshToken);

        return Redirect($"{frontendUrl}/auth/callback");
    }

    private void SetAuthCookies(string accessToken, string refreshToken)
    {
        var accessOptions = BuildCookieOptions();
        accessOptions.Expires = DateTimeOffset.UtcNow.AddMinutes(GetAccessTokenMinutes());
        Response.Cookies.Append(AccessTokenCookie, accessToken, accessOptions);

        var refreshOptions = BuildCookieOptions();
        refreshOptions.Expires = DateTimeOffset.UtcNow.AddDays(GetRefreshTokenDays());
        Response.Cookies.Append(RefreshTokenCookie, refreshToken, refreshOptions);
    }

    private void ClearAuthCookies()
    {
        var options = BuildCookieOptions();
        Response.Cookies.Delete(AccessTokenCookie, options);
        Response.Cookies.Delete(RefreshTokenCookie, options);
    }

    private string ResolveFrontendUrl()
    {
        var origin = Request.Headers.Origin.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(origin))
        {
            return origin.Trim().TrimEnd('/');
        }

        var configured = _configuration["FrontendUrl"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim().TrimEnd('/');
        }

        return "http://localhost:3000";
    }

    private CookieOptions BuildCookieOptions()
    {
        var sameSite = ResolveSameSiteMode();
        // SameSite=None requires Secure; needed when UI (Vercel) and API (Render) are different sites.
        var secure = sameSite == SameSiteMode.None || Request.IsHttps;

        return new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = sameSite,
            Path = "/"
        };
    }

    private SameSiteMode ResolveSameSiteMode()
    {
        var configured = _configuration["AuthCookies:SameSite"];
        if (string.IsNullOrWhiteSpace(configured))
        {
            // Production API is cross-site from Vercel; Lax cookies won't be sent on /auth/me.
            if (!_environment.IsDevelopment())
            {
                return SameSiteMode.None;
            }

            return SameSiteMode.Lax;
        }

        return configured.Trim().ToLowerInvariant() switch
        {
            "none" => SameSiteMode.None,
            "strict" => SameSiteMode.Strict,
            _ => SameSiteMode.Lax
        };
    }

    private int GetAccessTokenMinutes()
    {
        return int.TryParse(_configuration["Jwt:ExpirationMinutes"], out var minutes) ? minutes : 60;
    }

    private int GetRefreshTokenDays()
    {
        return int.TryParse(_configuration["Jwt:RefreshTokenDays"], out var days) ? days : 30;
    }
}
