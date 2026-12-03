using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Pushed sign-in requests for the BFF SPAs: the return URL travels server-side, bound to the
/// browser by an HttpOnly cookie, so /Account/Login carries only an opaque id.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class LoginRequestEndpointTests(IdentityServiceTestFixture fixture)
{
    private const string SpaOrigin = "http://localhost:4201";
    private const string ReturnUrl = SpaOrigin + "/auth/login?returnUrl=%2Fdashboard";

    [Fact]
    public async Task Login_page_takes_the_return_url_from_the_pushed_request_of_the_same_browser()
    {
        var (id, cookie) = await PushAsync(SpaOrigin, ReturnUrl);

        using var bound = new HttpRequestMessage(HttpMethod.Get, $"/Account/Login?login_request={id}");
        bound.Headers.TryAddWithoutValidation("Cookie", $"hishop_login_req={cookie}");
        var page = await (await fixture.AnonymousClient.SendAsync(bound)).Content.ReadAsStringAsync();
        Assert.Contains(WebUtility.HtmlEncode(ReturnUrl), page);

        // Another browser (no binding cookie) and a forged id both fall back to the default.
        var foreign = await fixture.AnonymousClient.GetStringAsync($"/Account/Login?login_request={id}");
        Assert.DoesNotContain(WebUtility.HtmlEncode(ReturnUrl), foreign);

        using var forged = new HttpRequestMessage(HttpMethod.Get, "/Account/Login?login_request=forged-id");
        forged.Headers.TryAddWithoutValidation("Cookie", "hishop_login_req=forged-id");
        var forgedPage = await (await fixture.AnonymousClient.SendAsync(forged)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(WebUtility.HtmlEncode(ReturnUrl), forgedPage);
    }

    [Fact]
    public async Task Push_requires_an_allowed_origin_and_a_return_url_on_that_origin()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await SendPushAsync(null, ReturnUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendPushAsync("https://attacker.example", "https://attacker.example/auth/login")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendPushAsync(SpaOrigin, "https://attacker.example/steal")).StatusCode);
    }

    private async Task<(string Id, string Cookie)> PushAsync(string origin, string returnUrl)
    {
        var response = await SendPushAsync(origin, returnUrl);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {body}");
        var id = JsonDocument.Parse(body).RootElement.GetProperty("loginRequest").GetString()!;

        var setCookie = Assert.Single(response.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith("hishop_login_req=", StringComparison.Ordinal));
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/Account", setCookie, StringComparison.OrdinalIgnoreCase);
        var cookie = setCookie["hishop_login_req=".Length..].Split(';')[0];
        Assert.Equal(id, cookie);
        return (id, cookie);
    }

    private async Task<HttpResponseMessage> SendPushAsync(string? origin, string returnUrl)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, IdentityApiRoutes.LoginRequests)
        {
            Content = JsonContent.Create(new { returnUrl }),
        };
        if (origin is not null)
            request.Headers.TryAddWithoutValidation("Origin", origin);
        request.Headers.Add("X-RateLimit-Key", $"login-request-{Guid.NewGuid():N}");
        return await fixture.AnonymousClient.SendAsync(request);
    }
}
