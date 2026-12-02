using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Api.Handlers;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Application.Services;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// OAuth 2.0 Pushed Authorization Requests (RFC 9126) at /connect/par: discovery, client
/// authentication at the PAR endpoint, the authorize flow through login, MFA, consent and the
/// Tier 2 re-authentication with only client_id + request_uri on the URL, single use, expiry,
/// the per-client requirement and the renamed end-session / introspection / revocation endpoints.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class PushedAuthorizationRequestTests(IdentityServiceTestFixture fixture)
{
    private const string Password = IdentityTestCredentials.Password;
    private const string RedirectUri = "https://par-client.example.test/callback";
    private const string PostLogoutRedirectUri = "https://par-client.example.test/signed-out";
    private const string AuthCookie = "hishop_auth";

    [Fact]
    public async Task Discovery_advertises_the_pushed_authorization_endpoint_without_requiring_it()
    {
        var response = await fixture.AnonymousClient.GetAsync("/.well-known/openid-configuration");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.EndsWith(IdentityApiRoutes.OidcPushedAuthorization, root.GetProperty("pushed_authorization_request_endpoint").GetString());
        Assert.False(root.TryGetProperty("require_pushed_authorization_requests", out var required) && required.GetBoolean());
        Assert.EndsWith(IdentityApiRoutes.OidcLogout, root.GetProperty("end_session_endpoint").GetString());
        Assert.EndsWith(IdentityApiRoutes.OidcIntrospect, root.GetProperty("introspection_endpoint").GetString());
        Assert.EndsWith(IdentityApiRoutes.OidcRevoke, root.GetProperty("revocation_endpoint").GetString());
    }

    [Fact]
    public async Task Confidential_client_pushes_then_authorizes_through_login_mfa_and_consent_and_redeems_the_code()
    {
        var user = await CreateUserAsync();
        var client = await CreateConfidentialClientAsync();

        // The PAR endpoint authenticates confidential clients like the token endpoint.
        var unauthenticated = await PushAsync(client.ClientId, secret: null, client.Flow.Parameters());
        Assert.True(unauthenticated.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized);
        Assert.Contains("invalid_client", await unauthenticated.Content.ReadAsStringAsync());
        var wrongSecret = await PushAsync(client.ClientId, "not-the-secret", client.Flow.Parameters());
        Assert.Contains("invalid_client", await wrongSecret.Content.ReadAsStringAsync());

        var pushed = await PushSuccessfullyAsync(client.ClientId, client.Secret, client.Flow.Parameters());
        Assert.StartsWith(OpenIddictConstants.RequestUris.Prefixes.Generic, pushed.RequestUri);
        Assert.InRange(pushed.ExpiresIn, 30, OidcPushedAuthorizationPolicy.DefaultRequestUriLifetimeSeconds);

        // Parameters on the authorize URL never override the pushed ones.
        var authorizeUrl = AuthorizeUrl(client.ClientId, pushed.RequestUri) +
                           "&redirect_uri=" + Uri.EscapeDataString("https://attacker.example.test/cb") +
                           "&scope=openid%20profile&state=attacker-state";

        using var browser = fixture.CreateSessionClient();
        var anonymous = await browser.GetWithCookiesAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.Contains("/Account/Login?ReturnUrl=", anonymous.Headers.Location!.OriginalString);

        // The login page resolves the pushed redirect_uri for its CSP form-action.
        var loginPage = await browser.GetWithCookiesAsync($"/Account/Login?returnUrl={Uri.EscapeDataString(authorizeUrl)}");
        Assert.Equal(HttpStatusCode.OK, loginPage.StatusCode);
        Assert.Contains("https://par-client.example.test", string.Join(" ", loginPage.Headers.GetValues("Content-Security-Policy")));

        await SignInAsync(user, authorizeUrl, browser);

        var toConsent = await browser.GetWithCookiesAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.Redirect, toConsent.StatusCode);
        var consentUrl = toConsent.Headers.Location!.OriginalString;
        Assert.StartsWith("/Account/Consent?returnUrl=", consentUrl);

        var consentPage = await browser.GetWithCookiesAsync(consentUrl);
        var consentHtml = await consentPage.Content.ReadAsStringAsync();
        Assert.True(consentPage.StatusCode == HttpStatusCode.OK, consentHtml);
        Assert.Contains("par-client.example.test", consentHtml);
        Assert.DoesNotContain("attacker.example.test", consentHtml);
        Assert.Contains($"value=\"{client.Flow.State}\"", consentHtml);
        var protectedRequest = WebUtility.HtmlDecode(
            Regex.Match(consentHtml, "name=\"request\" value=\"([^\"]+)\"").Groups[1].Value);
        Assert.False(string.IsNullOrEmpty(protectedRequest));

        var allow = await PostFormWithCookiesAsync(browser, "/Account/Consent", new Dictionary<string, string>
        {
            ["request"] = protectedRequest,
            ["decision"] = "allow"
        });
        Assert.Equal(HttpStatusCode.Redirect, allow.StatusCode);
        Assert.Equal(authorizeUrl, allow.Headers.Location!.OriginalString);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var consent = db.ClientConsents.Single(item => item.UserId == user.Id && item.ClientId == client.ClientId && item.IsActive);
            // The pushed scopes were saved, not the "profile" scope appended to the URL.
            Assert.Equal(new[] { "offline_access", "openid" }, JsonSerializer.Deserialize<string[]>(consent.Scopes)!.Order(StringComparer.Ordinal));
        }

        var code = client.Flow.ReadCode(await browser.GetWithCookiesAsync(authorizeUrl));
        var tokens = await RedeemAsync(client, code);
        Assert.False(string.IsNullOrEmpty(tokens.RefreshToken));
        var idToken = new JwtSecurityTokenHandler().ReadJwtToken(tokens.IdToken);
        Assert.Equal(user.Id.ToString(), idToken.Subject);
        Assert.Contains(idToken.Claims, claim => claim.Type == "amr" && claim.Value == "recovery_code");

        // The request_uri is single use: OpenIddict redeemed it when the code was issued.
        var replay = await browser.GetWithCookiesAsync(authorizeUrl);
        Assert.False(replay.StatusCode == HttpStatusCode.Redirect &&
                     replay.Headers.Location!.OriginalString.Contains("code=", StringComparison.Ordinal),
            "A redeemed request_uri must not issue another code.");
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);

        // Introspection, revocation and refresh keep working on the renamed 6.x endpoints.
        var introspection = await PostClientFormAsync(IdentityApiRoutes.OidcIntrospect, client, new Dictionary<string, string>
        {
            ["token"] = tokens.AccessToken
        });
        var introspectionBody = await introspection.Content.ReadAsStringAsync();
        Assert.True(introspection.StatusCode == HttpStatusCode.OK, introspectionBody);
        Assert.True(JsonDocument.Parse(introspectionBody).RootElement.GetProperty("active").GetBoolean(), introspectionBody);

        var refreshed = await PostClientFormAsync(IdentityApiRoutes.OidcToken, client, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = tokens.RefreshToken
        });
        var refreshedBody = await refreshed.Content.ReadAsStringAsync();
        Assert.True(refreshed.StatusCode == HttpStatusCode.OK, refreshedBody);
        var rotatedRefreshToken = JsonDocument.Parse(refreshedBody).RootElement.GetProperty("refresh_token").GetString()!;

        var revocation = await PostClientFormAsync(IdentityApiRoutes.OidcRevoke, client, new Dictionary<string, string>
        {
            ["token"] = rotatedRefreshToken,
            ["token_type_hint"] = "refresh_token"
        });
        Assert.Equal(HttpStatusCode.OK, revocation.StatusCode);
        var revokedRefresh = await PostClientFormAsync(IdentityApiRoutes.OidcToken, client, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = rotatedRefreshToken
        });
        Assert.Equal(HttpStatusCode.BadRequest, revokedRefresh.StatusCode);
        Assert.Contains("invalid_grant", await revokedRefresh.Content.ReadAsStringAsync());

        // End session (renamed from "logout" in OpenIddict 6) with a registered post-logout URI.
        var logout = await browser.GetWithCookiesAsync(
            $"{IdentityApiRoutes.OidcLogout}?client_id={client.ClientId}&post_logout_redirect_uri={Uri.EscapeDataString(PostLogoutRedirectUri)}");
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal(PostLogoutRedirectUri, logout.Headers.Location!.OriginalString);
        browser.ApplySetCookieHeaders(logout);
        Assert.True(string.IsNullOrEmpty(browser.GetCookieValue(AuthCookie)), "End session must sign the browser out.");
    }

    [Fact]
    public async Task Tier2_client_re_authenticates_a_pushed_request_and_then_issues_a_code()
    {
        var user = await CreateUserAsync();
        var client = await CreateConfidentialClientAsync(consentFor: user.Id);
        using var _ = Tier2Policy(client.ClientId);
        var pushed = await PushSuccessfullyAsync(client.ClientId, client.Secret, client.Flow.Parameters());
        var authorizeUrl = AuthorizeUrl(client.ClientId, pushed.RequestUri);

        using var browser = await SignInAsync(user, authorizeUrl);
        RewriteSignIn(browser, identity => ReplaceClaim(identity, "auth_time",
            DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds().ToString()));

        var stale = await browser.GetWithCookiesAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.Redirect, stale.StatusCode);
        Assert.Equal($"/Account/Login?returnUrl={Uri.EscapeDataString(authorizeUrl)}", stale.Headers.Location?.OriginalString);
        browser.ApplySetCookieHeaders(stale);

        var before = DateTimeOffset.UtcNow.AddSeconds(-5).ToUnixTimeSeconds();
        await SignInAsync(user, authorizeUrl, browser);
        var code = client.Flow.ReadCode(await browser.GetWithCookiesAsync(authorizeUrl));

        var idToken = new JwtSecurityTokenHandler().ReadJwtToken((await RedeemAsync(client, code)).IdToken);
        Assert.InRange(long.Parse(idToken.Claims.Single(claim => claim.Type == "auth_time").Value),
            before, DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeSeconds());
    }

    [Fact]
    public async Task Pushed_prompt_login_asks_an_old_sign_in_for_mfa_again()
    {
        var user = await CreateUserAsync();
        var client = await CreateConfidentialClientAsync(consentFor: user.Id);
        var parameters = client.Flow.Parameters();
        parameters["prompt"] = "login";
        var pushed = await PushSuccessfullyAsync(client.ClientId, client.Secret, parameters);
        var authorizeUrl = AuthorizeUrl(client.ClientId, pushed.RequestUri);

        using var browser = await SignInAsync(user, authorizeUrl);
        RewriteSignIn(browser, identity => ReplaceClaim(identity, "auth_time",
            DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds().ToString()));

        var stepUp = await browser.GetWithCookiesAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.Redirect, stepUp.StatusCode);
        Assert.StartsWith("/Account/Mfa", stepUp.Headers.Location!.OriginalString);
        browser.ApplySetCookieHeaders(stepUp);

        browser.RateLimitKey = $"par-{Guid.NewGuid():N}";
        var verify = await browser.PostWithCookiesAsync(IdentityApiRoutes.MfaVerify, new { recoveryCode = user.RecoveryCodes.Dequeue() });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        browser.ApplySetCookieHeaders(verify);

        var code = client.Flow.ReadCode(await browser.GetWithCookiesAsync(authorizeUrl));
        Assert.False(string.IsNullOrEmpty((await RedeemAsync(client, code)).AccessToken));
    }

    [Fact]
    public async Task Public_pkce_client_may_push_without_a_secret_and_a_client_without_authorize_permission_may_not()
    {
        var publicClientId = await CreatePublicClientAsync();
        var flow = new PkceFlow();
        var publicParameters = flow.Parameters();
        publicParameters["scope"] = "openid";
        var pushed = await PushSuccessfullyAsync(publicClientId, secret: null, publicParameters);
        Assert.StartsWith(OpenIddictConstants.RequestUris.Prefixes.Generic, pushed.RequestUri);

        var withoutPkce = new Dictionary<string, string>(publicParameters);
        withoutPkce.Remove("code_challenge");
        withoutPkce.Remove("code_challenge_method");
        var refused = await PushAsync(publicClientId, null, withoutPkce);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var machineClient = await CreateConfidentialClientAsync(authorizePermission: false);
        var noPermission = await PushAsync(machineClient.ClientId, machineClient.Secret, machineClient.Flow.Parameters());
        Assert.Equal(HttpStatusCode.BadRequest, noPermission.StatusCode);
        Assert.Contains("unauthorized_client", await noPermission.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Client_in_the_required_list_is_refused_without_par_and_accepted_with_it()
    {
        var user = await CreateUserAsync();
        var client = await CreateConfidentialClientAsync(consentFor: user.Id);
        using var _ = RequirePar(client.ClientId);
        using var browser = await SignInAsync(user, client.Flow.PlainUrl(client.ClientId));

        var plain = await browser.GetWithCookiesAsync(client.Flow.PlainUrl(client.ClientId));
        // Like every OpenIddict authorize validation error, it is not redirected to the client.
        Assert.Equal(HttpStatusCode.BadRequest, plain.StatusCode);
        Assert.Null(plain.Headers.Location);

        var pushed = await PushSuccessfullyAsync(client.ClientId, client.Secret, client.Flow.Parameters());
        var code = client.Flow.ReadCode(await browser.GetWithCookiesAsync(AuthorizeUrl(client.ClientId, pushed.RequestUri)));
        Assert.False(string.IsNullOrEmpty((await RedeemAsync(client, code)).AccessToken));
    }

    [Fact]
    public async Task Clients_not_in_the_required_list_keep_plain_authorize_requests()
    {
        var user = await CreateUserAsync();
        var client = await CreateConfidentialClientAsync(consentFor: user.Id);
        using var browser = await SignInAsync(user, client.Flow.PlainUrl(client.ClientId));

        var code = client.Flow.ReadCode(await browser.GetWithCookiesAsync(client.Flow.PlainUrl(client.ClientId)));
        Assert.False(string.IsNullOrEmpty((await RedeemAsync(client, code)).AccessToken));
    }

    [Fact]
    public async Task Expired_or_unknown_request_uri_is_refused()
    {
        var user = await CreateUserAsync();
        var client = await CreateConfidentialClientAsync(consentFor: user.Id, requestUriLifetime: TimeSpan.FromSeconds(1));
        var pushed = await PushSuccessfullyAsync(client.ClientId, client.Secret, client.Flow.Parameters());
        Assert.InRange(pushed.ExpiresIn, 0, 1);
        var authorizeUrl = AuthorizeUrl(client.ClientId, pushed.RequestUri);
        using var browser = await SignInAsync(user, authorizeUrl);
        await Task.Delay(TimeSpan.FromSeconds(2.5));

        var expired = await browser.GetWithCookiesAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);

        var unknown = await browser.GetWithCookiesAsync(
            AuthorizeUrl(client.ClientId, OpenIddictConstants.RequestUris.Prefixes.Generic + "not-a-request-token"));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        // A request_uri pushed by another client cannot be used with this client_id.
        var other = await CreateConfidentialClientAsync(consentFor: user.Id);
        var otherPushed = await PushSuccessfullyAsync(other.ClientId, other.Secret, other.Flow.Parameters());
        var mismatched = await browser.GetWithCookiesAsync(AuthorizeUrl(client.ClientId, otherPushed.RequestUri));
        Assert.Equal(HttpStatusCode.BadRequest, mismatched.StatusCode);
    }

    [Fact]
    public async Task Legacy_logout_permission_still_validates_post_logout_redirect_uri()
    {
        var clientId = $"par-legacy-{Guid.NewGuid():N}";
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var descriptor = new OpenIddictApplicationDescriptor
            {
                ClientId = clientId,
                ClientType = OpenIddictConstants.ClientTypes.Public,
                Permissions = { OpenIddictConstants.Permissions.Endpoints.Authorization, "ept:logout" },
            };
            descriptor.PostLogoutRedirectUris.Add(new Uri("https://legacy.example.test/signed-out"));
            await applications.CreateAsync(descriptor);
        }

        using var browser = fixture.CreateSessionClient();
        var allowed = await browser.GetWithCookiesAsync(
            $"{IdentityApiRoutes.OidcLogout}?client_id={clientId}&post_logout_redirect_uri={Uri.EscapeDataString("https://legacy.example.test/signed-out")}");
        Assert.Equal(HttpStatusCode.Redirect, allowed.StatusCode);
        Assert.Equal("https://legacy.example.test/signed-out", allowed.Headers.Location!.OriginalString);

        var unregistered = await browser.GetWithCookiesAsync(
            $"{IdentityApiRoutes.OidcLogout}?client_id={clientId}&post_logout_redirect_uri={Uri.EscapeDataString("https://attacker.example.test/")}");
        Assert.Equal(HttpStatusCode.BadRequest, unregistered.StatusCode);
    }

    [Fact]
    public async Task Permission_rename_migration_rewrites_5x_endpoint_permissions_and_the_client_can_still_sign_out()
    {
        const string signedOut = "https://renamed.example.test/signed-out";
        var oldOnly = await CreateRawClientAsync(signedOut,
            ["ept:authorization", "ept:logout", "ept:device", "gt:authorization_code", "scp:openid"]);
        var both = await CreateRawClientAsync(signedOut,
            ["ept:logout", "ept:end_session", "ept:device_authorization", "ept:device"]);
        var unrelated = await CreateRawClientAsync(signedOut, ["ept:token", "scp:ept:logout-like", "gt:client_credentials"]);

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Contains(RenameMigrationId, await db.Database.GetAppliedMigrationsAsync());

        await db.Database.ExecuteSqlRawAsync(RenameOpenIddictEndpointPermissions.UpSql);

        Assert.Equal(new[] { "ept:authorization", "ept:end_session", "ept:device_authorization", "gt:authorization_code", "scp:openid" },
            await ReadPermissionsAsync(db, oldOnly));
        Assert.Equal(new[] { "ept:device_authorization", "ept:end_session" },
            (await ReadPermissionsAsync(db, both)).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "ept:token", "scp:ept:logout-like", "gt:client_credentials" }, await ReadPermissionsAsync(db, unrelated));

        using var browser = fixture.CreateSessionClient();
        var logout = await browser.GetWithCookiesAsync(
            $"{IdentityApiRoutes.OidcLogout}?client_id={oldOnly}&post_logout_redirect_uri={Uri.EscapeDataString(signedOut)}");
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal(signedOut, logout.Headers.Location!.OriginalString);

        // Down restores the 5.x names (needed only to roll back to OpenIddict 5.x); Up is applied
        // again so the shared test database stays migrated.
        await db.Database.ExecuteSqlRawAsync(RenameOpenIddictEndpointPermissions.DownSql);
        Assert.Equal(new[] { "ept:authorization", "ept:logout", "ept:device", "gt:authorization_code", "scp:openid" },
            await ReadPermissionsAsync(db, oldOnly));
        await db.Database.ExecuteSqlRawAsync(RenameOpenIddictEndpointPermissions.UpSql);
    }

    private const string RenameMigrationId = "20261202110000_RenameOpenIddictEndpointPermissions";

    private async Task<string> CreateRawClientAsync(string postLogoutRedirectUri, string[] permissions)
    {
        var clientId = $"par-renamed-{Guid.NewGuid():N}";
        await using var scope = fixture.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var descriptor = new OpenIddictApplicationDescriptor { ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public };
        foreach (var permission in permissions)
            descriptor.Permissions.Add(permission);
        descriptor.PostLogoutRedirectUris.Add(new Uri(postLogoutRedirectUri));
        await applications.CreateAsync(descriptor);
        return clientId;
    }

    private static async Task<string[]> ReadPermissionsAsync(IdentityDbContext db, string clientId)
    {
        var stored = await db.OpenIddictApplications.AsNoTracking()
            .SingleAsync(application => application.ClientId == clientId);
        return JsonSerializer.Deserialize<string[]>(stored.Permissions!)!;
    }

    // ─── Helpers ───

    private sealed class PkceFlow
    {
        public string Verifier { get; } = Base64Url(RandomNumberGenerator.GetBytes(32));
        public string State { get; } = Guid.NewGuid().ToString("N");
        public string Challenge => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));

        public Dictionary<string, string> Parameters() => new()
        {
            ["redirect_uri"] = RedirectUri,
            ["response_type"] = "code",
            ["scope"] = "openid offline_access",
            ["state"] = State,
            ["code_challenge"] = Challenge,
            ["code_challenge_method"] = "S256"
        };

        public string PlainUrl(string clientId) =>
            QueryHelpers.AddQueryString(IdentityApiRoutes.OidcAuthorize,
                new Dictionary<string, string?>(Parameters().Select(pair => KeyValuePair.Create(pair.Key, (string?)pair.Value)))
                {
                    ["client_id"] = clientId
                });

        public string ReadCode(HttpResponseMessage response)
        {
            Assert.True(response.StatusCode == HttpStatusCode.Redirect,
                $"{(int)response.StatusCode} {response.Headers.Location} {response.Content.ReadAsStringAsync().Result}");
            var location = response.Headers.Location!;
            Assert.StartsWith(RedirectUri, location.OriginalString);
            var query = QueryHelpers.ParseQuery(location.Query);
            Assert.Equal(State, query["state"].ToString());
            return query["code"].ToString();
        }

        private static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private sealed record ParClient(string ClientId, string Secret, PkceFlow Flow);

    private sealed record PushedRequest(string RequestUri, long ExpiresIn);

    private sealed record TokenSet(string AccessToken, string RefreshToken, string IdToken);

    private static string AuthorizeUrl(string clientId, string requestUri) =>
        $"{IdentityApiRoutes.OidcAuthorize}?client_id={Uri.EscapeDataString(clientId)}&request_uri={Uri.EscapeDataString(requestUri)}";

    private async Task<HttpResponseMessage> PushAsync(string clientId, string? secret, IDictionary<string, string> parameters)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, IdentityApiRoutes.OidcPushedAuthorization)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>(parameters) { ["client_id"] = clientId })
        };
        if (secret is not null)
            request.Headers.Authorization = BasicAuthentication(clientId, secret);
        return await fixture.AnonymousClient.SendAsync(request);
    }

    private async Task<PushedRequest> PushSuccessfullyAsync(string clientId, string? secret, IDictionary<string, string> parameters)
    {
        var response = await PushAsync(clientId, secret, parameters);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {body}");
        using var document = JsonDocument.Parse(body);
        return new PushedRequest(
            document.RootElement.GetProperty("request_uri").GetString()!,
            document.RootElement.GetProperty("expires_in").GetInt64());
    }

    private async Task<TokenSet> RedeemAsync(ParClient client, string code)
    {
        Assert.False(string.IsNullOrEmpty(code));
        var response = await PostClientFormAsync(IdentityApiRoutes.OidcToken, client, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
            ["code_verifier"] = client.Flow.Verifier
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var root = JsonDocument.Parse(body).RootElement;
        return new TokenSet(
            root.GetProperty("access_token").GetString()!,
            root.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString()! : string.Empty,
            root.GetProperty("id_token").GetString()!);
    }

    private async Task<HttpResponseMessage> PostClientFormAsync(string url, ParClient client, Dictionary<string, string> form)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Authorization = BasicAuthentication(client.ClientId, client.Secret);
        return await fixture.AnonymousClient.SendAsync(request);
    }

    private static AuthenticationHeaderValue BasicAuthentication(string clientId, string secret) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(
            $"{Uri.EscapeDataString(clientId)}:{Uri.EscapeDataString(secret)}")));

    private static async Task<HttpResponseMessage> PostFormWithCookiesAsync(
        SessionClient browser, string url, Dictionary<string, string> form)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        var cookies = new[] { AuthCookie, KnownDeviceRegistry.CookieName, "hishop_sid", "hishop_csrf" }
            .Select(name => (name, value: browser.GetCookieValue(name)))
            .Where(cookie => !string.IsNullOrEmpty(cookie.value))
            .Select(cookie => $"{cookie.name}={cookie.value}")
            .ToArray();
        if (cookies.Length > 0)
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        if (browser.GetCookieValue("hishop_csrf") is { } csrf)
            request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf);
        return await browser.InnerClient.SendAsync(request);
    }

    private IDisposable Tier2Policy(string clientId)
    {
        var configuration = fixture.Services.GetRequiredService<IConfiguration>();
        var slot = $"{IdentityOidcAuthorizeEndpoints.ClientMaxAuthAgeSection}:{Math.Abs(clientId.GetHashCode()) % 100_000 + 200_000}";
        configuration[$"{slot}:ClientId"] = clientId;
        configuration[$"{slot}:MaxAuthAgeMinutes"] = "60";
        configuration[$"{slot}:RequireMfa"] = "true";
        return new ConfigurationReset(configuration, [$"{slot}:ClientId", $"{slot}:MaxAuthAgeMinutes", $"{slot}:RequireMfa"]);
    }

    private IDisposable RequirePar(string clientId)
    {
        var configuration = fixture.Services.GetRequiredService<IConfiguration>();
        var key = $"{OidcPushedAuthorizationPolicy.RequiredClientsSection}:{Math.Abs(clientId.GetHashCode()) % 100_000}";
        configuration[key] = clientId;
        return new ConfigurationReset(configuration, [key]);
    }

    private sealed class ConfigurationReset(IConfiguration configuration, string[] keys) : IDisposable
    {
        public void Dispose()
        {
            foreach (var key in keys)
                configuration[key] = null;
        }
    }

    /// <summary>Re-issues the browser's real sign-in cookie with changed claims.</summary>
    private void RewriteSignIn(SessionClient browser, Action<ClaimsIdentity> change)
    {
        var options = fixture.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        var value = browser.GetCookieValue(AuthCookie);
        Assert.False(string.IsNullOrEmpty(value));
        var ticket = options.TicketDataFormat.Unprotect(Uri.UnescapeDataString(value!));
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
        using var request = new HttpRequestMessage(HttpMethod.Post, "/Account/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["email"] = user.Email,
                ["password"] = Password,
                ["returnUrl"] = returnUrl
            })
        };
        request.Headers.TryAddWithoutValidation("X-RateLimit-Key", $"par-login-{Guid.NewGuid():N}");
        var cookies = new[] { KnownDeviceRegistry.CookieName, "hishop_sid" }
            .Select(name => (name, value: browser.GetCookieValue(name)))
            .Where(cookie => !string.IsNullOrEmpty(cookie.value))
            .Select(cookie => $"{cookie.name}={cookie.value}")
            .ToArray();
        if (cookies.Length > 0)
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        var login = await browser.InnerClient.SendAsync(request);
        browser.ApplySetCookieHeaders(login);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.StartsWith("/Account/Mfa", login.Headers.Location?.ToString());

        browser.RateLimitKey = $"par-{Guid.NewGuid():N}";
        var verify = await browser.PostWithCookiesAsync(IdentityApiRoutes.MfaVerify, new { recoveryCode = user.RecoveryCodes.Dequeue() });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        browser.ApplySetCookieHeaders(verify);
        Assert.False(string.IsNullOrEmpty(browser.GetCookieValue(AuthCookie)));
        return browser;
    }

    private sealed record TestUser(Guid Id, string Email, Queue<string> RecoveryCodes);

    private async Task<TestUser> CreateUserAsync()
    {
        var id = Guid.NewGuid();
        var email = $"par-{id:N}@example.com";
        var codes = new Queue<string>(Enumerable.Range(0, 6).Select(index => $"par-{id:N}-{index}"));
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var created = await userManager.CreateAsync(new User
        {
            Id = id,
            UserName = $"par-{id:N}",
            Email = email,
            FirstName = "Pushed",
            LastName = "Request",
            IsActive = true,
            EmailConfirmed = true,
            TwoFactorEnabled = true,
            LastPasswordChangedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        }, Password);
        Assert.True(created.Succeeded, string.Join(", ", created.Errors.Select(error => error.Description)));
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
        return new TestUser(id, email, codes);
    }

    /// <summary>
    /// A confidential client (client_secret_basic) holding today's permissions only: PAR needs no
    /// extra stored permission because ept:authorization implies the pushed authorization endpoint.
    /// </summary>
    private async Task<ParClient> CreateConfidentialClientAsync(
        Guid? consentFor = null,
        bool authorizePermission = true,
        TimeSpan? requestUriLifetime = null)
    {
        var clientId = $"par-client-{Guid.NewGuid():N}";
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        await using var scope = fixture.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            ClientSecret = secret,
            ClientType = OpenIddictConstants.ClientTypes.Confidential,
            DisplayName = "PAR test client",
            Permissions =
            {
                OpenIddictConstants.Permissions.Endpoints.Token,
                OpenIddictConstants.Permissions.Endpoints.EndSession,
                OpenIddictConstants.Permissions.Endpoints.Introspection,
                OpenIddictConstants.Permissions.Endpoints.Revocation,
                OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode,
                OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
                OpenIddictConstants.Permissions.ResponseTypes.Code,
                OpenIddictConstants.Permissions.Prefixes.Scope + "openid",
                OpenIddictConstants.Permissions.Prefixes.Scope + "offline_access",
            },
            Requirements = { OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange },
        };
        if (authorizePermission)
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Authorization);
        if (requestUriLifetime is { } lifetime)
            descriptor.Settings[OpenIddictConstants.Settings.TokenLifetimes.RequestToken] =
                lifetime.ToString("c", System.Globalization.CultureInfo.InvariantCulture);
        descriptor.RedirectUris.Add(new Uri(RedirectUri));
        descriptor.PostLogoutRedirectUris.Add(new Uri(PostLogoutRedirectUri));
        await applications.CreateAsync(descriptor);

        if (consentFor is { } userId)
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.ClientConsents.Add(new ClientConsent
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                ClientId = clientId,
                Scopes = JsonSerializer.Serialize(new[] { "openid", "offline_access" }),
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        return new ParClient(clientId, secret, new PkceFlow());
    }

    private async Task<string> CreatePublicClientAsync()
    {
        var clientId = $"par-public-{Guid.NewGuid():N}";
        await using var scope = fixture.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            ClientType = OpenIddictConstants.ClientTypes.Public,
            Permissions =
            {
                OpenIddictConstants.Permissions.Endpoints.Authorization,
                OpenIddictConstants.Permissions.Endpoints.Token,
                OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode,
                OpenIddictConstants.Permissions.ResponseTypes.Code,
                OpenIddictConstants.Permissions.Prefixes.Scope + "openid",
                OpenIddictConstants.Permissions.Prefixes.Scope + "offline_access",
            },
            Requirements = { OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange },
        };
        descriptor.RedirectUris.Add(new Uri(RedirectUri));
        await applications.CreateAsync(descriptor);
        return clientId;
    }
}
