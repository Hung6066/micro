using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

[Collection("IdentityServiceIntegration")]
public class AuthEndpointsTests
{
    private readonly IdentityServiceTestFixture _fixture;

    public AuthEndpointsTests(IdentityServiceTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Login_WithValidCredentials_ReturnsSessionCookies()
    {
        var session = _fixture.CreateSessionClient();
        var response = await session.LoginAsync(IdentityTestCredentials.Email, IdentityTestCredentials.Password);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ok", body.GetProperty("status").GetString());

        Assert.NotNull(session.GetCookieValue("hishop_sid"));
        Assert.NotNull(session.GetCookieValue("hishop_csrf"));
    }

    [Fact]
    public async Task Login_WithInvalidCredentials_Returns401()
    {
        var session = _fixture.CreateSessionClient();
        var response = await session.LoginAsync("wrong@email.test", "WrongPass1!");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithRateLimitExceeded_Returns429()
    {
        var client = _fixture.AnonymousClient;
        var rateLimitKey = $"integration-auth-rate-limit-secondary-{Guid.NewGuid():N}";
        HttpResponseMessage? lastResponse = null;
        for (var i = 0; i < 121; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, IdentityApiRoutes.Login)
            {
                Content = JsonContent.Create(new { email = $"rate-test{i}@test.test", password = IdentityTestCredentials.Password })
            };
            request.Headers.Add("X-RateLimit-Key", rateLimitKey);
            lastResponse = await client.SendAsync(request);
            if ((int)lastResponse.StatusCode == 429) break;
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, lastResponse!.StatusCode);
    }

    [Fact]
    public async Task Refresh_WithValidSession_ReturnsNewTokens()
    {
        var session = _fixture.CreateSessionClient();
        var loginResponse = await session.LoginAsync(IdentityTestCredentials.Email, IdentityTestCredentials.Password);
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        var refreshResponse = await session.PostWithCookiesAsync(IdentityApiRoutes.Refresh, new
        {
            accessToken = "",
            refreshToken = ""
        });

        Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);

        session.ApplySetCookieHeaders(refreshResponse);

        Assert.NotNull(session.GetCookieValue("hishop_sid"));
        Assert.NotNull(session.GetCookieValue("hishop_csrf"));
    }

    [Fact]
    public async Task Refresh_WithoutCsrfToken_Returns403()
    {
        var session = _fixture.CreateSessionClient();
        var loginResponse = await session.LoginAsync(IdentityTestCredentials.Email, IdentityTestCredentials.Password);
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        var request = new HttpRequestMessage(HttpMethod.Post, IdentityApiRoutes.Refresh)
        {
            Content = JsonContent.Create(new { accessToken = "", refreshToken = "" })
        };
        foreach (var cookie in new[] { "hishop_sid" })
        {
            var val = session.GetCookieValue(cookie);
            if (val is not null)
                request.Headers.TryAddWithoutValidation("Cookie", $"{cookie}={val}");
        }

        var response = await session.InnerClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_WithExpiredSession_Returns401()
    {
        var client = _fixture.AnonymousClient;

        var request = new HttpRequestMessage(HttpMethod.Post, IdentityApiRoutes.Refresh)
        {
            Content = JsonContent.Create(new { accessToken = "expired", refreshToken = "expired" })
        };
        request.Headers.TryAddWithoutValidation("Cookie", "hishop_sid=nonexistent");
        request.Headers.Add("X-CSRF-Token", "fake-token");

        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task InternalRefresh_WithoutSession_Returns401()
    {
        var response = await _fixture.AnonymousClient.PostAsync(IdentityApiRoutes.InternalRefresh, null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task InternalRefresh_WithExpiredSessionCookie_Returns401()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, IdentityApiRoutes.InternalRefresh);
        request.Headers.TryAddWithoutValidation("Cookie", "hishop_sid=invalid-session-id");

        var response = await _fixture.AnonymousClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Logout_ClearsSessionAndRevokesTokens()
    {
        var session = _fixture.CreateSessionClient();
        var loginResponse = await session.LoginAsync(IdentityTestCredentials.Email, IdentityTestCredentials.Password);
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        var logoutResponse = await session.PostWithCookiesAsync(IdentityApiRoutes.Logout);
        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);

        Assert.Contains(logoutResponse.Headers,
            h => h.Key == "Set-Cookie" && h.Value.Any(v => v.Contains("hishop_sid=")));
    }

    [Fact]
    public async Task Login_sets_the_browser_session_cookie_HttpOnly_and_SameSite_Strict()
    {
        var session = _fixture.CreateSessionClient();
        var loginResponse = await session.LoginAsync(IdentityTestCredentials.Email, IdentityTestCredentials.Password);
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        // The session id never rides on a cross-site request: every API call is a same-site
        // fetch from the SPA, so Strict costs nothing and blocks cross-site use of the session.
        var sessionCookie = Assert.Single(loginResponse.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith("hishop_sid=", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("samesite=strict", sessionCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", sessionCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Me_WithoutAuth_Returns401()
    {
        var response = await _fixture.AnonymousClient.GetAsync(IdentityApiRoutes.Me);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_WithValidSession_ReturnsUser()
    {
        var session = _fixture.CreateSessionClient();
        var loginResponse = await session.LoginAsync(IdentityTestCredentials.Email, IdentityTestCredentials.Password);
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        var meResponse = await session.GetWithCookiesAsync(IdentityApiRoutes.Me);
        Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);

        var body = await meResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("id", out _));
    }

    [Fact]
    public async Task Logout_WithoutActiveSession_ReturnsNoContent()
    {
        var response = await _fixture.AnonymousClient.PostAsync(IdentityApiRoutes.Logout, null);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Verify_ReturnsAuthenticationStatus()
    {
        var response = await _fixture.AnonymousClient.GetAsync(IdentityApiRoutes.Verify);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("authenticated").GetBoolean());
    }
}
