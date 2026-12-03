using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using His.Hope.AspNetCore.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

/// <summary>
/// Plan 2.1: GMP decisions need an electronic signature (21 CFR Part 11 §11.50 / §11.200): a sign-in within
/// Manufacturing:Signatures:MaxAuthAgeMinutes, a reason (X-Signature-Reason) and the meaning from the
/// route table. The signature is stored with the signer, auth_time, amr and a SHA-256 of the signed record.
/// </summary>
public sealed partial class ManufacturingHttpContractTests
{
    private const string SignatureReasonHeader = "X-Signature-Reason";
    private const string DefaultSignatureReason = "Integration test decision";

    [Fact]
    public async Task Signed_decision_without_a_reason_is_refused_with_428_and_changes_nothing()
    {
        var lotId = await CreateQuarantinedLotAsync("FG-ESIG-NOREASON");

        using var request = LotDispositionRequest(lotId, "Released", reason: null);
        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be((HttpStatusCode)428, await response.Content.ReadAsStringAsync());
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = await ReadJson(response);
        problem.GetProperty("errorCode").GetString().Should().Be("signature_reason_required");
        problem.GetProperty("signatureMeaning").GetString().Should().Be("Released");
        problem.GetProperty("reasonHeader").GetString().Should().Be(SignatureReasonHeader);
        (await GetLotDispositionAsync(lotId)).Should().Be("Quarantined", "a refused signature leaves the record unchanged");
        (await GetSignaturesAsync("Lot", lotId)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Signed_decision_with_a_stale_or_missing_sign_in_asks_to_authenticate_again()
    {
        var lotId = await CreateQuarantinedLotAsync("FG-ESIG-STALE");

        using var stale = LotDispositionRequest(lotId, "Released", DefaultSignatureReason);
        stale.Headers.Add(TestAuthHandler.AuthTimeHeader, DateTimeOffset.UtcNow.AddMinutes(-6).ToUnixTimeSeconds().ToString());
        var staleResponse = await client.SendAsync(stale);
        staleResponse.StatusCode.Should().Be((HttpStatusCode)428, await staleResponse.Content.ReadAsStringAsync());
        var problem = await ReadJson(staleResponse);
        problem.GetProperty("errorCode").GetString().Should().Be("signature_reauthentication_required");
        problem.GetProperty("maxAuthAgeMinutes").GetInt32().Should().Be(5);
        problem.GetProperty("authenticatedAt").ValueKind.Should().Be(JsonValueKind.String);

        using var missing = LotDispositionRequest(lotId, "Released", DefaultSignatureReason);
        missing.Headers.Add(TestAuthHandler.AuthTimeHeader, "none");
        var missingResponse = await client.SendAsync(missing);
        missingResponse.StatusCode.Should().Be((HttpStatusCode)428);
        (await ReadJson(missingResponse)).GetProperty("errorCode").GetString().Should().Be("signature_reauthentication_required");

        (await GetLotDispositionAsync(lotId)).Should().Be("Quarantined");
        (await GetSignaturesAsync("Lot", lotId)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Fresh_sign_in_with_a_reason_stores_the_signature_bound_to_the_record()
    {
        var lotId = await CreateQuarantinedLotAsync("FG-ESIG-OK");
        var authTime = DateTimeOffset.UtcNow.AddMinutes(-2).ToUnixTimeSeconds();
        const string reason = "Lô đạt tiêu chuẩn vi sinh"; // non-ASCII reasons travel percent-encoded

        using var request = LotDispositionRequest(lotId, "Released", Uri.EscapeDataString(reason));
        request.Headers.Add(TestAuthHandler.UserHeader, "qa-signer");
        request.Headers.Add(TestAuthHandler.AuthTimeHeader, authTime.ToString());
        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadAsByteArrayAsync();
        var signatureId = Guid.Parse(response.Headers.GetValues("X-Signature-Id").Single());

        var signature = (await GetSignaturesAsync("Lot", lotId)).EnumerateArray().Should().ContainSingle().Subject;
        signature.GetProperty("id").GetGuid().Should().Be(signatureId);
        signature.GetProperty("entityType").GetString().Should().Be("Lot");
        signature.GetProperty("entityId").GetGuid().Should().Be(lotId);
        signature.GetProperty("action").GetString().Should().Be("lot.disposition");
        signature.GetProperty("meaning").GetString().Should().Be("Released");
        signature.GetProperty("reason").GetString().Should().Be(reason);
        signature.GetProperty("actor").GetString().Should().Be("qa-signer");
        signature.GetProperty("signerSubject").GetString().Should().Be("qa-signer");
        signature.GetProperty("signatureMethod").GetString().Should().Be("Mfa");
        signature.GetProperty("authenticationMethods").GetString().Should().Be("pwd,mfa");
        signature.GetProperty("authenticatedAt").GetDateTimeOffset().ToUnixTimeSeconds().Should().Be(authTime);
        signature.GetProperty("signatureHash").GetString().Should().MatchRegex("^[0-9a-f]{64}$");
        signature.GetProperty("recordHash").GetString().Should().Be(
            Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant(),
            "the record hash is the SHA-256 of the record's state after the decision, as returned");

        // The same person may sign the same kind of decision again (released, held, released).
        using var hold = LotDispositionRequest(lotId, "Hold", "Customer complaint under review");
        hold.Headers.Add(TestAuthHandler.UserHeader, "qa-signer");
        (await client.SendAsync(hold)).StatusCode.Should().Be(HttpStatusCode.OK);
        using var again = LotDispositionRequest(lotId, "Released", "Complaint closed");
        again.Headers.Add(TestAuthHandler.UserHeader, "qa-signer");
        (await client.SendAsync(again)).StatusCode.Should().Be(HttpStatusCode.OK);
        var meanings = (await GetSignaturesAsync("Lot", lotId)).EnumerateArray().Select(x => x.GetProperty("meaning").GetString()).ToArray();
        meanings.Should().BeEquivalentTo(["Released", "Held", "Released"]);

        // The signature row is part of the audit trail like any other write.
        var audit = await GetAuditJsonAsync($"/api/v1/manufacturing/audit-events?entityType=ManufacturingBusinessSignatureEntity&entityId={signatureId}");
        audit.GetProperty("totalCount").GetInt32().Should().Be(1);
        audit.GetProperty("items")[0].GetProperty("action").GetString().Should().Be("Created");
    }

    [Fact]
    public async Task Failed_decision_stores_no_signature()
    {
        var unknownLot = Guid.NewGuid();
        using var request = LotDispositionRequest(unknownLot, "Released", DefaultSignatureReason);
        var response = await client.SendAsync(request);
        ((int)response.StatusCode).Should().BeInRange(400, 499);
        response.Headers.Contains("X-Signature-Id").Should().BeFalse();
        (await GetSignaturesAsync("Lot", unknownLot)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Routes_and_requests_outside_the_signature_table_need_no_signature()
    {
        // A write route that is not a GMP decision.
        using var facility = new HttpRequestMessage(HttpMethod.Post, "/api/v1/manufacturing/facilities")
        {
            Content = JsonContent.Create(new { tenantKey = AuditTenant, code = "FAC-ESIG-NONE", name = "No signature plant", active = true })
        };
        facility.Headers.Add(TestAuthHandler.AuthTimeHeader, "none");
        facility.Headers.TryAddWithoutValidation(SignatureReasonHeader, "");
        var created = await client.SendAsync(facility);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());

        // A signed route whose request is not a decision ("Consumed" is bookkeeping).
        var lotId = await CreateQuarantinedLotAsync("FG-ESIG-CONSUMED");
        using var consumed = LotDispositionRequest(lotId, "Consumed", reason: null);
        consumed.Headers.Add(TestAuthHandler.AuthTimeHeader, "none");
        var consumedResponse = await client.SendAsync(consumed);
        consumedResponse.StatusCode.Should().Be(HttpStatusCode.OK, await consumedResponse.Content.ReadAsStringAsync());
        (await GetSignaturesAsync("Lot", lotId)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Every_signature_requirement_names_a_mapped_route_and_is_published()
    {
        var response = await client.GetAsync("/api/v1/manufacturing/signature-requirements");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var policy = await ReadJson(response);
        policy.GetProperty("enabled").GetBoolean().Should().BeTrue();
        policy.GetProperty("maxAuthAgeMinutes").GetInt32().Should().Be(5);
        policy.GetProperty("reasonHeader").GetString().Should().Be(SignatureReasonHeader);
        policy.GetProperty("signatureIdHeader").GetString().Should().Be("X-Signature-Id");
        var published = policy.GetProperty("requirements").EnumerateArray()
            .Select(x => $"{x.GetProperty("method").GetString()} {x.GetProperty("route").GetString()}")
            .ToArray();
        published.Should().BeEquivalentTo(
        [
            "POST /lots/{lotId:guid}/disposition",
            "POST /quality-samples/{sampleId:guid}/disposition",
            "POST /deviations/{deviationId:guid}/approve",
            "POST /deviations/{deviationId:guid}/reject",
            "POST /deviations/{deviationId:guid}/close",
            "POST /capas/{capaId:guid}/status",
            "POST /recipes/{recipeId:guid}/approve",
            "POST /recipes/{recipeId:guid}/retire",
            "POST /product-specifications/{specificationId:guid}/approve",
            "POST /product-specifications/{specificationId:guid}/retire",
            "POST /suppliers/{supplierId:guid}/approval",
            "POST /purchase-orders/{purchaseOrderId:guid}/status",
            "POST /recall-drills/{drillId:guid}/complete",
        ]);

        // Each requirement is attached to a mapped endpoint (a typo in the table would silently sign nothing).
        var signed = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.Any(m => m.GetType().Name == "ManufacturingSignatureRequirement"))
            .Select(endpoint => "POST " + endpoint.RoutePattern.RawText!["/api/v1/manufacturing".Length..])
            .ToArray();
        signed.Should().BeEquivalentTo(published);
    }

    private HttpRequestMessage LotDispositionRequest(Guid lotId, string disposition, string? reason)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/manufacturing/lots/{lotId}/disposition")
        {
            Content = JsonContent.Create(new { disposition })
        };
        // The client sends DefaultSignatureReason on every request. A header on the request replaces the
        // default; an empty value stands for "no reason".
        request.Headers.TryAddWithoutValidation(SignatureReasonHeader, reason ?? "");
        return request;
    }

    private async Task<Guid> CreateQuarantinedLotAsync(string sku)
    {
        var lot = await client.PostAsJsonAsync("/api/v1/manufacturing/lots", new
        {
            tenantKey = AuditTenant, sku, quantity = 10m, uom = "kg", disposition = "Quarantined"
        });
        lot.StatusCode.Should().Be(HttpStatusCode.Created, await lot.Content.ReadAsStringAsync());
        return (await ReadJson(lot)).GetProperty("id").GetGuid();
    }

    private async Task<string?> GetLotDispositionAsync(Guid lotId)
    {
        using var tenantScope = HisHopeTenantScope.Begin(AuditTenant);
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<ManufacturingDbContext>>().CreateDbContextAsync();
        return await db.Lots.Where(x => x.Id == lotId).Select(x => x.Disposition).SingleAsync();
    }

    private async Task<JsonElement> GetSignaturesAsync(string entityType, Guid entityId)
    {
        var response = await client.GetAsync($"/api/v1/manufacturing/business-signatures?entityType={entityType}&entityId={entityId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var json = await ReadJson(response);
        // A plain array, or a page { items, totalCount, ... } once the list is paged.
        return json.ValueKind == JsonValueKind.Object ? json.GetProperty("items") : json;
    }
}
