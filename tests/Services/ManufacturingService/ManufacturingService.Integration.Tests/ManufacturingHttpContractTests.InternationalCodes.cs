using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using His.Hope.SharedKernel.Authorization;
using Xunit;

/// <summary>GS1 settings, product GTIN/HS code validation, reference lists and the document number generator.</summary>
public sealed partial class ManufacturingHttpContractTests
{
    private const string CodesTenant = "http-integration-tenant";

    [Fact]
    public async Task Gs1_settings_drive_product_gtin_validation_and_suggestions()
    {
        var uomCode = "kgc" + Guid.NewGuid().ToString("N")[..4];
        (await client.PostAsJsonAsync("/api/v1/manufacturing/uoms", new { code = uomCode, name = "Kilogram", dimension = "mass", active = true, uneceCode = "kgm" }))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        var badUnece = await client.PostAsJsonAsync("/api/v1/manufacturing/uoms", new { code = uomCode + "x", name = "Bad", dimension = "mass", uneceCode = "ZZZ" });
        badUnece.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadJson(badUnece)).GetProperty("errorCode").GetString().Should().Be("invalid_unece_code");

        var unset = await client.GetAsync("/api/v1/manufacturing/gs1/gtin-suggestion");
        unset.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ReadJson(unset)).GetProperty("errorCode").GetString().Should().Be("gs1_prefix_not_configured");

        var badPrefix = await client.PutAsJsonAsync("/api/v1/manufacturing/gs1/settings", new { companyPrefix = "12345", companyGln = (string?)null });
        badPrefix.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var badGln = await client.PutAsJsonAsync("/api/v1/manufacturing/gs1/settings", new { companyPrefix = "8938550224", companyGln = "4006381333931" });
        (await ReadJson(badGln)).GetProperty("errorCode").GetString().Should().Be("gln_prefix_mismatch");

        var saved = await client.PutAsJsonAsync("/api/v1/manufacturing/gs1/settings", new { companyPrefix = "8938550224", companyGln = "8938550224008" });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var settings = await ReadJson(await client.GetAsync("/api/v1/manufacturing/gs1/settings"));
        settings.GetProperty("companyPrefix").GetString().Should().Be("8938550224");
        settings.GetProperty("companyGln").GetString().Should().Be("8938550224008");

        var deniedSettings = await SendAs(HttpMethod.Put, "/api/v1/manufacturing/gs1/settings", new { companyPrefix = "8938550224" }, HisHopePermissions.Manufacturing.ProductionExecute);
        deniedSettings.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var suggestion = await ReadJson(await client.GetAsync("/api/v1/manufacturing/gs1/gtin-suggestion"));
        var gtin = suggestion.GetProperty("gtin").GetString()!;
        gtin.Should().StartWith("8938550224").And.HaveLength(13);

        var foreign = await client.PostAsJsonAsync("/api/v1/manufacturing/products", new { tenantKey = CodesTenant, sku = "FG-GS1-X", name = "Foreign", baseUomCode = uomCode, gtin = "4006381333931" });
        foreign.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadJson(foreign)).GetProperty("errorCode").GetString().Should().Be("gtin_prefix_mismatch");
        var badHs = await client.PostAsJsonAsync("/api/v1/manufacturing/products", new { tenantKey = CodesTenant, sku = "FG-GS1-X", name = "Bad HS", baseUomCode = uomCode, hsCode = "0804" });
        (await ReadJson(badHs)).GetProperty("errorCode").GetString().Should().Be("invalid_hs_code");

        var created = await client.PostAsJsonAsync("/api/v1/manufacturing/products", new { tenantKey = CodesTenant, sku = "FG-GS1-1", name = "Dried mango", baseUomCode = uomCode, gtin, hsCode = "08045020" });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var product = await ReadJson(created);
        product.GetProperty("gtin").GetString().Should().Be(gtin);
        product.GetProperty("hsCode").GetString().Should().Be("0804.50.20");

        var duplicate = await client.PostAsJsonAsync("/api/v1/manufacturing/products", new { tenantKey = CodesTenant, sku = "FG-GS1-2", name = "Copy", baseUomCode = uomCode, gtin });
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ReadJson(duplicate)).GetProperty("errorCode").GetString().Should().Be("product_gtin_exists");

        // An update without the code fields keeps them (older clients); an empty string clears one.
        var productId = product.GetProperty("id").GetGuid();
        var kept = await ReadJson(await client.PatchAsJsonAsync($"/api/v1/manufacturing/products/{productId}", new { name = "Dried mango 2", baseUomCode = uomCode, active = true }));
        kept.GetProperty("gtin").GetString().Should().Be(gtin);
        var cleared = await ReadJson(await client.PatchAsJsonAsync($"/api/v1/manufacturing/products/{productId}", new { name = "Dried mango 2", baseUomCode = uomCode, active = true, hsCode = "" }));
        cleared.GetProperty("hsCode").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        cleared.GetProperty("gtin").GetString().Should().Be(gtin);

        var next = await ReadJson(await client.GetAsync("/api/v1/manufacturing/gs1/gtin-suggestion"));
        next.GetProperty("gtin").GetString().Should().NotBe(gtin, "the used item reference is skipped");

        // Supplier GLN and material GTIN may carry any prefix; a VN supplier needs a valid MST.
        var supplier = await client.PostAsJsonAsync("/api/v1/manufacturing/suppliers", new { tenantKey = CodesTenant, code = "SUP-GS1", name = "GS1 supplier", countryCode = "VN", taxIdentificationNumber = "0312345678-001", gln = "4006381333931" });
        supplier.StatusCode.Should().Be(HttpStatusCode.Created, await supplier.Content.ReadAsStringAsync());
        (await ReadJson(supplier)).GetProperty("gln").GetString().Should().Be("4006381333931");
        var badMst = await client.PostAsJsonAsync("/api/v1/manufacturing/suppliers", new { tenantKey = CodesTenant, code = "SUP-GS1-2", name = "Bad MST", countryCode = "VN", taxIdentificationNumber = "12345" });
        (await ReadJson(badMst)).GetProperty("errorCode").GetString().Should().Be("invalid_tax_code");
        var badCountry = await client.PostAsJsonAsync("/api/v1/manufacturing/suppliers", new { tenantKey = CodesTenant, code = "SUP-GS1-3", name = "Bad country", countryCode = "XX" });
        badCountry.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var material = await client.PostAsJsonAsync("/api/v1/manufacturing/materials", new { tenantKey = CodesTenant, sku = "RM-GS1", name = "Sugar", baseUomCode = uomCode, gtin = "4006381333931", hsCode = "1701.99.10" });
        material.StatusCode.Should().Be(HttpStatusCode.Created, await material.Content.ReadAsStringAsync());

        var facility = await client.PostAsJsonAsync("/api/v1/manufacturing/facilities", new { tenantKey = CodesTenant, code = "FAC-GS1", name = "Plant", gln = "4006381333931" });
        (await ReadJson(facility)).GetProperty("errorCode").GetString().Should().Be("gln_prefix_mismatch");
        var ownFacility = await client.PostAsJsonAsync("/api/v1/manufacturing/facilities", new { tenantKey = CodesTenant, code = "FAC-GS1", name = "Plant", gln = "8938550224008" });
        ownFacility.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Reference_lists_and_document_numbers_are_served()
    {
        (await ReadJson(await client.GetAsync("/api/v1/manufacturing/reference/countries"))).GetArrayLength().Should().Be(249);
        (await ReadJson(await client.GetAsync("/api/v1/manufacturing/reference/currencies"))).EnumerateArray()
            .Select(x => x.GetProperty("code").GetString()).Should().Contain(["VND", "USD", "EUR"]);
        (await ReadJson(await client.GetAsync("/api/v1/manufacturing/reference/unece-units"))).EnumerateArray()
            .Select(x => x.GetProperty("code").GetString()).Should().Contain(["KGM", "H87", "BX"]);

        var first = await client.PostAsync("/api/v1/manufacturing/document-numbers/purchase-order", null);
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var second = await client.PostAsync("/api/v1/manufacturing/document-numbers/purchase-order", null);
        var a = (await ReadJson(first)).GetProperty("number").GetString()!;
        var b = (await ReadJson(second)).GetProperty("number").GetString()!;
        a.Should().MatchRegex(@"^PO-\d{4}-\d{4,}$");
        b.Should().NotBe(a);
        int.Parse(b[^4..]).Should().Be(int.Parse(a[^4..]) + 1);

        var capa = await ReadJson(await client.PostAsync("/api/v1/manufacturing/document-numbers/capa", null));
        capa.GetProperty("prefix").GetString().Should().Be("CAPA");

        var denied = await SendAs(HttpMethod.Post, "/api/v1/manufacturing/document-numbers/purchase-order", new { }, HisHopePermissions.Manufacturing.ProductionExecute);
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private Task<HttpResponseMessage> SendAs(HttpMethod method, string url, object body, string permissions)
    {
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add(TestAuthHandler.PermissionsHeader, permissions);
        return client.SendAsync(request);
    }
}
