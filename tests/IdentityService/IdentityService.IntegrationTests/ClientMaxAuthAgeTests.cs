using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Application.Services;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Tier 2 sign-in policy (Security:ClientMaxAuthAge): privileged OIDC clients such as Warpgate and
/// Vault get a code only for a sign-in younger than their limit that completed MFA. Browsers sign
/// in through the real /Account/Login and MFA (recovery code) path and use /connect/authorize with
/// PKCE; old or MFA-less sign-ins are made by rewriting the real sign-in cookie.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class ClientMaxAuthAgeTests(IdentityServiceTestFixture fixture)
{
    private const string Password = IdentityTestCredentials.Password;
    private const string RedirectUri = "https://localhost/tier2/callback";
    private const string AuthCookie = "hishop_auth";

    [Fact]
    public async Task Listed_client_sends_an_old_sign_in_through_login_and_mfa_and_then_issues_a_code_with_the_new_auth_time()
    {
        var user = await CreateUserAsync(withMfa: true);
        var clientId = await CreateClientAsync(user.Id);
        using var _ = Policy(clientId, minutes: 60, requireMfa: true);
        var flow = new AuthorizeFlow(clientId);
        using var browser = await SignInAsync(user, flow.Url);
        var twoHoursAgo = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds();
        RewriteSignIn(browser, identity => ReplaceClaim(identity, "auth_time", twoHoursAgo.ToString()));

        var stale = await browser.GetWithCookiesAsync(flow.Url);
        Assert.Equal(HttpStatusCode.Redirect, stale.StatusCode);
        Assert.Equal($"/Account/Login?returnUrl={Uri.EscapeDataString(flow.Url)}", stale.Headers.Location?.OriginalString);
        browser.ApplySetCookieHeaders(stale);
        Assert.True(string.IsNullOrEmpty(browser.GetCookieValue(AuthCookie)), "The old sign-in cookie must be signed out.");

        // Password + MFA again, back to the same authorize request (same PKCE challenge and state).
        var before = DateTimeOffset.UtcNow.AddSeconds(-5).ToUnixTimeSeconds();
        await SignInAsync(user, flow.Url, browser);
        var fresh = await browser.GetWithCookiesAsync(flow.Url);
        var code = flow.ReadCode(fresh);

        var idToken = await RedeemAsync(flow, code);
        var authTime = long.Parse(idToken.Claims.Single(claim => claim.Type == "auth_time").Value);
        Assert.InRange(authTime, before, DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeSeconds());
        var amr = idToken.Claims.Where(claim => claim.Type == "amr").Select(claim => claim.Value).ToArray();
        Assert.Contains("pwd", amr);
        Assert.Contains("recovery_code", amr);
    }

    /// <summary>
    /// BFF step-up (Manufacturing electronic signatures, plan 2.1): /Account/Login?prompt=login shows the
    /// sign-in form to a signed-in user instead of "already signed in", and signing in again (password,
    /// then MFA) replaces the cookie with a fresh auth_time that session-exchange copies into the session.
    /// </summary>
    [Fact]
    public async Task Login_page_with_prompt_login_asks_a_signed_in_user_to_authenticate_again()
    {
        var user = await CreateUserAsync(withMfa: true);
        using var browser = await SignInAsync(user, "/");
        var twoHoursAgo = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds();
        RewriteSignIn(browser, identity => ReplaceClaim(identity, "auth_time", twoHoursAgo.ToString()));

        var plain = await (await browser.GetWithCookiesAsync("/Account/Login?returnUrl=%2F")).Content.ReadAsStringAsync();
        Assert.Contains("Already signed in", plain);

        var prompted = await browser.GetWithCookiesAsync("/Account/Login?returnUrl=%2F&prompt=login");
        Assert.Equal(HttpStatusCode.OK, prompted.StatusCode);
        var page = await prompted.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Already signed in", page);
        Assert.Contains("id=\"password\"", page);
        Assert.Equal(twoHoursAgo, ReadAuthTime(browser)); // showing the form signs nobody out

        var before = DateTimeOffset.UtcNow.AddSeconds(-5).ToUnixTimeSeconds();
        await SignInAsync(user, "/", browser);
        Assert.InRange(ReadAuthTime(browser), before, DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeSeconds());
    }

    private long ReadAuthTime(SessionClient browser)
    {
        var options = fixture.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        var ticket = options.TicketDataFormat.Unprotect(Uri.UnescapeDataString(browser.GetCookieValue(AuthCookie)!));
        Assert.NotNull(ticket);
        return long.Parse(ticket!.Principal.FindFirst("auth_time")!.Value);
    }

    [Fact]
    public async Task Listed_client_issues_a_code_for_a_recent_mfa_sign_in_without_another_login()
    {
        var user = await CreateUserAsync(withMfa: true);
        var clientId = await CreateClientAsync(user.Id);
        using var _ = Policy(clientId, minutes: 60, requireMfa: true);
        var flow = new AuthorizeFlow(clientId);
        using var browser = await SignInAsync(user, flow.Url);
        var fiftyMinutesAgo = DateTimeOffset.UtcNow.AddMinutes(-50).ToUnixTimeSeconds();
        RewriteSignIn(browser, identity => ReplaceClaim(identity, "auth_time", fiftyMinutesAgo.ToString()));

        var code = flow.ReadCode(await browser.GetWithCookiesAsync(flow.Url));

        var idToken = await RedeemAsync(flow, code);
        Assert.Equal(fiftyMinutesAgo.ToString(), idToken.Claims.Single(claim => claim.Type == "auth_time").Value);
    }

    [Fact]
    public async Task Unlisted_client_keeps_the_sso_behaviour_for_an_old_sign_in()
    {
        var user = await CreateUserAsync(withMfa: true);
        var clientId = await CreateClientAsync(user.Id);
        var flow = new AuthorizeFlow(clientId);
        using var browser = await SignInAsync(user, flow.Url);
        var twoHoursAgo = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds();
        RewriteSignIn(browser, identity => ReplaceClaim(identity, "auth_time", twoHoursAgo.ToString()));

        var code = flow.ReadCode(await browser.GetWithCookiesAsync(flow.Url));

        var idToken = await RedeemAsync(flow, code);
        Assert.Equal(twoHoursAgo.ToString(), idToken.Claims.Single(claim => claim.Type == "auth_time").Value);
    }

    [Fact]
    public async Task Listed_client_requiring_mfa_sends_a_recent_sign_in_without_an_mfa_amr_to_login()
    {
        var user = await CreateUserAsync(withMfa: true);
        var clientId = await CreateClientAsync(user.Id);
        using var _ = Policy(clientId, minutes: 60, requireMfa: true);
        var flow = new AuthorizeFlow(clientId);
        using var browser = await SignInAsync(user, flow.Url);
        RewriteSignIn(browser, identity =>
        {
            foreach (var amr in identity.FindAll("amr").ToArray())
                identity.RemoveClaim(amr);
            identity.AddClaim(new Claim("amr", "pwd"));
        });

        var response = await browser.GetWithCookiesAsync(flow.Url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/Account/Login?returnUrl={Uri.EscapeDataString(flow.Url)}", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Listed_client_requiring_mfa_refuses_a_user_without_mfa_instead_of_looping()
    {
        var user = await CreateUserAsync(withMfa: false);
        var clientId = await CreateClientAsync(user.Id);
        using var _ = Policy(clientId, minutes: 60, requireMfa: true);
        var flow = new AuthorizeFlow(clientId);
        using var browser = fixture.CreateSessionClient();
        var login = await PostLoginAsync(browser, user, flow.Url);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        var response = await browser.GetWithCookiesAsync(flow.Url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.OriginalString;
        Assert.StartsWith(RedirectUri, location);
        Assert.Contains("error=access_denied", location);
    }

    [Fact]
    public void Policy_reads_the_configured_list_and_defaults_to_mfa()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Security:ClientMaxAuthAge:0:ClientId"] = "openship-warpgate",
            ["Security:ClientMaxAuthAge:0:MaxAuthAgeMinutes"] = "60",
            ["Security:ClientMaxAuthAge:0:RequireMfa"] = "true",
            ["Security:ClientMaxAuthAge:1:ClientId"] = "half-written",
        }).Build();

        Assert.Equal(new IdentityOidcAuthorizeEndpoints.ClientMaxAuthAgePolicy("openship-warpgate", 60, true),
            IdentityOidcAuthorizeEndpoints.ResolveClientMaxAuthAgePolicy(configuration, "openship-warpgate"));
        Assert.Equal(new IdentityOidcAuthorizeEndpoints.ClientMaxAuthAgePolicy("half-written", 60, true),
            IdentityOidcAuthorizeEndpoints.ResolveClientMaxAuthAgePolicy(configuration, "half-written"));
        Assert.Null(IdentityOidcAuthorizeEndpoints.ResolveClientMaxAuthAgePolicy(configuration, "openship-grafana"));
        Assert.Null(IdentityOidcAuthorizeEndpoints.ResolveClientMaxAuthAgePolicy(configuration, "OPENSHIP-WARPGATE"));
    }

    [Theory]
    [InlineData(-30, "otp", false)]
    [InlineData(-59, "passkey", false)]
    [InlineData(-61, "otp", true)]
    [InlineData(-30, "pwd", true)]
    [InlineData(null, "otp", true)]
    public void Reauthentication_follows_auth_time_and_amr(int? minutesAgo, string amr, bool expected)
    {
        var now = DateTimeOffset.UtcNow;
        var claims = new List<Claim> { new("amr", "pwd"), new("amr", amr) };
        if (minutesAgo is { } minutes)
            claims.Add(new Claim("auth_time", now.AddMinutes(minutes).ToUnixTimeSeconds().ToString()));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        var policy = new IdentityOidcAuthorizeEndpoints.ClientMaxAuthAgePolicy("openship-vault", 60, RequireMfa: true);

        Assert.Equal(expected, IdentityOidcAuthorizeEndpoints.RequiresClientReauthentication(principal, policy, now));
        Assert.False(IdentityOidcAuthorizeEndpoints.RequiresClientReauthentication(principal, null, now));
    }

    // ─── Helpers ───

    private sealed class AuthorizeFlow
    {
        public AuthorizeFlow(string clientId)
        {
            ClientId = clientId;
            Verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            State = Guid.NewGuid().ToString("N");
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));
            Url = $"{IdentityApiRoutes.OidcAuthorize}?client_id={clientId}&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
                  $"&response_type=code&scope=openid&state={State}&code_challenge={challenge}&code_challenge_method=S256";
        }

        public string ClientId { get; }
        public string Verifier { get; }
        public string State { get; }
        public string Url { get; }

        public string ReadCode(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            var location = response.Headers.Location!;
            Assert.StartsWith(RedirectUri, location.OriginalString);
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query);
            Assert.Equal(State, query["state"].ToString());
            return query["code"].ToString();
        }

        private static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private async Task<JwtSecurityToken> RedeemAsync(AuthorizeFlow flow, string code)
    {
        Assert.False(string.IsNullOrEmpty(code));
        var response = await fixture.AnonymousClient.PostAsync(IdentityApiRoutes.OidcToken, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = flow.ClientId,
            ["redirect_uri"] = RedirectUri,
            ["code_verifier"] = flow.Verifier
        }));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return new JwtSecurityTokenHandler().ReadJwtToken(JsonDocument.Parse(body).RootElement.GetProperty("id_token").GetString());
    }

    private IDisposable Policy(string clientId, int minutes, bool requireMfa)
    {
        // Each test gets its own list slot so tests never see each other's clients.
        var configuration = fixture.Services.GetRequiredService<IConfiguration>();
        var slot = $"{IdentityOidcAuthorizeEndpoints.ClientMaxAuthAgeSection}:{Math.Abs(clientId.GetHashCode()) % 100_000}";
        configuration[$"{slot}:ClientId"] = clientId;
        configuration[$"{slot}:MaxAuthAgeMinutes"] = minutes.ToString();
        configuration[$"{slot}:RequireMfa"] = requireMfa ? "true" : "false";
        return new ConfigurationReset(configuration, slot);
    }

    private sealed class ConfigurationReset(IConfiguration configuration, string slot) : IDisposable
    {
        public void Dispose()
        {
            configuration[$"{slot}:ClientId"] = null;
            configuration[$"{slot}:MaxAuthAgeMinutes"] = null;
            configuration[$"{slot}:RequireMfa"] = null;
        }
    }

    /// <summary>Re-issues the browser's real sign-in cookie with changed claims.</summary>
    private void RewriteSignIn(SessionClient browser, Action<ClaimsIdentity> change)
    {
        var options = fixture.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        var value = browser.GetCookieValue(AuthCookie);
        Assert.False(string.IsNullOrEmpty(value));
        Assert.False(value!.StartsWith("chunks-", StringComparison.Ordinal));
        var ticket = options.TicketDataFormat.Unprotect(Uri.UnescapeDataString(value));
        Assert.NotNull(ticket);
        var identity = (ClaimsIdentity)ticket!.Principal.Identity!;
        change(identity);
        var rewritten = new AuthenticationTicket(new ClaimsPrincipal(identity), ticket.Properties, ticket.AuthenticationScheme);
        browser.SetCookieValue(AuthCookie, options.TicketDataFormat.Protect(rewritten));
    }

    private static void ReplaceClaim(ClaimsIdentity identity, string type, string value)
    {
        foreach (var existing in identity.FindAll(type).ToArray())
            identity.RemoveClaim(existing);
        identity.AddClaim(new Claim(type, value, ClaimValueTypes.Integer64));
    }

    /// <summary>Password, then a recovery code, with the authorize request as the return URL.</summary>
    private async Task<SessionClient> SignInAsync(TestUser user, string returnUrl, SessionClient? browser = null)
    {
        browser ??= fixture.CreateSessionClient();
        var login = await PostLoginAsync(browser, user, returnUrl);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.StartsWith("/Account/Mfa", login.Headers.Location?.ToString());

        browser.RateLimitKey = $"tier2-{Guid.NewGuid():N}";
        var verify = await browser.PostWithCookiesAsync(IdentityApiRoutes.MfaVerify, new { recoveryCode = user.RecoveryCodes.Dequeue() });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        browser.ApplySetCookieHeaders(verify);
        Assert.False(string.IsNullOrEmpty(browser.GetCookieValue(AuthCookie)));
        return browser;
    }

    private static async Task<HttpResponseMessage> PostLoginAsync(SessionClient browser, TestUser user, string returnUrl)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/Account/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["email"] = user.Email,
                ["password"] = Password,
                ["returnUrl"] = returnUrl
            })
        };
        request.Headers.TryAddWithoutValidation("X-RateLimit-Key", $"tier2-login-{Guid.NewGuid():N}");
        var cookies = new[] { KnownDeviceRegistry.CookieName, "hishop_sid" }
            .Select(name => (name, value: browser.GetCookieValue(name)))
            .Where(cookie => !string.IsNullOrEmpty(cookie.value))
            .Select(cookie => $"{cookie.name}={cookie.value}")
            .ToArray();
        if (cookies.Length > 0)
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        var response = await browser.InnerClient.SendAsync(request);
        browser.ApplySetCookieHeaders(response);
        return response;
    }

    private sealed record TestUser(Guid Id, string Email, Queue<string> RecoveryCodes);

    private async Task<TestUser> CreateUserAsync(bool withMfa)
    {
        var id = Guid.NewGuid();
        var email = $"tier2-{id:N}@example.com";
        var codes = new Queue<string>(Enumerable.Range(0, 4).Select(index => $"t2-{id:N}-{index}"));
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var created = await userManager.CreateAsync(new User
        {
            Id = id,
            UserName = $"tier2-{id:N}",
            Email = email,
            FirstName = "Tier",
            LastName = "Two",
            IsActive = true,
            EmailConfirmed = true,
            TwoFactorEnabled = withMfa,
            LastPasswordChangedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        }, Password);
        Assert.True(created.Succeeded, string.Join(", ", created.Errors.Select(error => error.Description)));
        if (withMfa)
        {
            var encryptor = scope.ServiceProvider.GetRequiredService<IMfaSecretEncryptor>();
            var totp = scope.ServiceProvider.GetRequiredService<TotpService>();
            var recovery = scope.ServiceProvider.GetRequiredService<RecoveryCodeService>();
            db.UserMfas.Add(new UserMfa
            {
                UserId = id,
                SecretKey = encryptor.Encrypt(totp.GenerateSecret()),
                IsEnabled = true,
                EnrolledAt = DateTime.UtcNow,
                RecoveryCodes = codes.Select(recovery.HashCode).ToArray(),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
        return new TestUser(id, email, codes);
    }

    /// <summary>A public PKCE client the user has already consented to.</summary>
    private async Task<string> CreateClientAsync(Guid userId)
    {
        var clientId = $"tier2-client-{Guid.NewGuid():N}";
        await using var scope = fixture.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            ClientType = OpenIddictConstants.ClientTypes.Public,
            DisplayName = "Tier 2 test client",
            Permissions =
            {
                OpenIddictConstants.Permissions.Endpoints.Authorization,
                OpenIddictConstants.Permissions.Endpoints.Token,
                OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode,
                OpenIddictConstants.Permissions.ResponseTypes.Code,
                OpenIddictConstants.Permissions.Prefixes.Scope + "openid",
            },
            Requirements = { OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange },
        };
        descriptor.RedirectUris.Add(new Uri(RedirectUri));
        await applications.CreateAsync(descriptor);

        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        db.ClientConsents.Add(new ClientConsent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ClientId = clientId,
            Scopes = JsonSerializer.Serialize(new[] { "openid" }),
            IsActive = true
        });
        await db.SaveChangesAsync();
        return clientId;
    }
}
