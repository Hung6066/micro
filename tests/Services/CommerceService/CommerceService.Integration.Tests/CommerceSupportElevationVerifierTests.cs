using System.Net;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using His.Hope.CommerceService.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceSupportElevationVerifierTests
{
    private static readonly Guid ElevationId = Guid.NewGuid();
    private const string Operator = "6f1c2a8e-1111-4222-8333-944455556666";

    [Fact]
    public async Task Unconfigured_commerce_refuses_without_calling_identity()
    {
        var handler = new StubIdentity("""{"approved":true}""");
        var verifier = Verifier(handler, configured: false);
        (await verifier.IsApprovedAsync(Context(), ElevationId, "hq", "manufacturing", default)).Should().BeFalse();
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Identity_yes_approves_and_is_cached_briefly()
    {
        var handler = new StubIdentity("""{"approved":true,"expiresAt":"2099-01-01T00:00:00Z"}""");
        var verifier = Verifier(handler);
        (await verifier.IsApprovedAsync(Context(), ElevationId, "hq", "manufacturing", default)).Should().BeTrue();
        (await verifier.IsApprovedAsync(Context(), ElevationId, "hq", "manufacturing", default)).Should().BeTrue();
        handler.VerifyCalls.Should().Be(1);
        handler.LastBody.Should().Contain("commerce.orders.update").And.Contain(Operator).And.Contain("manufacturing");
    }

    [Fact]
    public async Task Identity_no_an_error_or_a_write_without_permission_policies_refuses()
    {
        (await Verifier(new StubIdentity("""{"approved":false}""")).IsApprovedAsync(Context(), ElevationId, "hq", "manufacturing", default)).Should().BeFalse();
        (await Verifier(new StubIdentity("", HttpStatusCode.Forbidden)).IsApprovedAsync(Context(), ElevationId, "hq", "manufacturing", default)).Should().BeFalse();
        (await Verifier(new StubIdentity("""{"approved":true}""")).IsApprovedAsync(Context(withPermission: false), ElevationId, "hq", "manufacturing", default)).Should().BeFalse();
    }

    private static IdentitySupportElevationVerifier Verifier(StubIdentity handler, bool configured = true)
    {
        var options = new CommerceBuyerInvitationOptions
        {
            IdentityBaseUrl = configured ? "http://identity" : "",
            ClientId = "commerce-service",
            ClientSecret = "test-secret",
        };
        var tokens = new CommerceIdentityTokens(new StubFactory(handler), new StaticOptions(options), NullLogger<CommerceIdentityTokens>.Instance);
        return new IdentitySupportElevationVerifier(tokens, new MemoryCache(new MemoryCacheOptions()), NullLogger<IdentitySupportElevationVerifier>.Instance);
    }

    private static HttpContext Context(bool withPermission = true)
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Operator)], "test")),
        };
        var metadata = withPermission
            ? new EndpointMetadataCollection(new AuthorizeAttribute("Permission:commerce.orders.update"), new AuthorizeAttribute("CommerceOperatorFulfill"))
            : new EndpointMetadataCollection(new AuthorizeAttribute("CommerceOperatorFulfill"));
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, metadata, "test"));
        return context;
    }

    private sealed class StubIdentity(string verifyBody, HttpStatusCode verifyStatus = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public int VerifyCalls { get; private set; }
        public string LastBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (request.RequestUri!.AbsolutePath.EndsWith("/connect/token", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"access_token":"t","expires_in":300}""", Encoding.UTF8, "application/json"),
                };
            VerifyCalls++;
            LastBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(verifyStatus) { Content = new StringContent(verifyBody, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StaticOptions(CommerceBuyerInvitationOptions value) : IOptionsMonitor<CommerceBuyerInvitationOptions>
    {
        public CommerceBuyerInvitationOptions CurrentValue => value;
        public CommerceBuyerInvitationOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<CommerceBuyerInvitationOptions, string?> listener) => null;
    }
}
