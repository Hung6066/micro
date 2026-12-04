using His.Hope.ContentService.Domain;
using System.Text;
using His.Hope.Authorization;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.ContentService.Api;
using His.Hope.ContentService.Application;
using His.Hope.ContentService.Infrastructure;
using His.Hope.Infrastructure.Security;
using His.Hope.Infrastructure.ObjectStorage;
using His.Hope.Infrastructure.Middleware;
using His.Hope.Infrastructure.Configuration;
using His.Hope.Configuration;
using His.Hope.ServiceDefaults;
using His.Hope.SharedKernel.Authorization;
using Microsoft.AspNetCore.Mvc;

His.Hope.Configuration.PlatformPki.Materialize();
var builder = WebApplication.CreateBuilder(args);
builder.Configuration.ApplyOpenshipBindings("ContentDb");
builder.Services.AddHisHopeTenantPlacement(builder.Configuration);
builder.Services.AddContentInfrastructure(builder.Configuration);
builder.Services.AddHisHopeServicePlatform(builder.Configuration, "content-service");
builder.Services.AddHisHopeObjectStorage(builder.Configuration, builder.Environment);
// Plan 3.3: /health/ready runs only "ready" checks; /health/live stays free of the database.
builder.Services.AddHealthChecks()
    .AddCheck<ContentDatabaseHealthCheck>("content-db", tags: ["ready"], timeout: TimeSpan.FromSeconds(5));
builder.Services.AddHisHopeRedisDataProtection(
    builder.Configuration,
    builder.Environment,
    "His.Hope.ContentService",
    "HisHope:ContentService:DataProtection:Keys");
builder.Services.AddHisHopeDpopValidation();
His.Hope.AspNetCore.Authentication.JwtAuthenticationExtensions.AddHisHopeJwtAuthentication(builder.Services, builder.Configuration);
builder.Services.AddHisHopeAuthorization();
builder.Services.AddAuthorizationBuilder()
    .AddContentAuthorizationPolicies();

var app = builder.Build();
app.UseGlobalExceptionHandler();
app.UseHisHopeServiceDefaults();
app.UseDpopAuthorizationSchemeNormalization();
app.UseAuthentication();
app.UseDpopAccessTokenValidation();
app.UseAuthorization();
app.UseHisHopeTenantScope();

app.ValidateHisHopeTenantPlacement();

var runContentMigrations = PersistenceMigrationStartupPolicy.ShouldRunMigrations(
    builder.Configuration,
    app.Environment,
    "ContentService");
if (runContentMigrations)
{
    await app.Services.MigrateContentDatabaseAsync(
        initializeApplicationStore: app.Environment.IsDevelopment()
            && !builder.Configuration.GetValue("Persistence:MigrationOnly", false));
}

if (builder.Configuration.GetValue("Persistence:MigrationOnly", false))
{
    return;
}

// Fail before readiness if production has not received the OpenShip object-storage binding.
_ = app.Services.GetRequiredService<IObjectStorage>();

var allowedUploadTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["image/jpeg"] = ".jpg",
    ["image/png"] = ".png",
    ["image/webp"] = ".webp",
    ["image/avif"] = ".avif",
};
app.MapGet("/uploads/{fileName}", async (
    string fileName,
    HttpContext context,
    IObjectStorage objectStorage,
    CancellationToken cancellationToken) =>
{
    var extension = Path.GetExtension(fileName).ToLowerInvariant();
    var stem = Path.GetFileNameWithoutExtension(fileName);
    if (!Guid.TryParseExact(stem, "N", out _)
        || extension is not (".jpg" or ".png" or ".webp" or ".avif"))
        return Results.NotFound();

    var media = await objectStorage.GetAsync(fileName, cancellationToken);
    if (media is null) return Results.NotFound();

    await using (media)
    {
        context.Response.ContentType = media.ContentType;
        if (media.ContentLength is long length)
            context.Response.ContentLength = length;
        await media.Content.CopyToAsync(context.Response.Body, cancellationToken);
    }
    return Results.Empty;
}).AllowAnonymous();

static IResult ContentProblem(int statusCode, string errorCode) =>
    Results.Problem(
        statusCode: statusCode,
        extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });

// Public endpoints are anonymous: the tenant comes from ResolvePublicTenant (allow-listed), not
// from a token. Run each one in that tenant's scope so app.tenant_key (ADR 019) and the save-changes
// integrity check see the tenant the handler reads and writes.
static async ValueTask<object?> InPublicTenantScope(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
{
    using (HisHopeTenantScope.Begin(ContentHttpExtensions.ResolvePublicTenant(context.HttpContext)))
        return await next(context);
}

var contentPublic = app.MapGroup("/api/v1/content/public").AllowAnonymous().AddEndpointFilter(InPublicTenantScope);

contentPublic.MapGet("/home", (HttpContext context, PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolvePublicTenant(context);
    return Results.Ok(store.GetHome(tenantKey));
});

contentPublic.MapGet("/banners", (HttpContext context, PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolvePublicTenant(context);
    return Results.Ok(new { items = store.ListBanners(tenantKey, publishedOnly: true) });
});

contentPublic.MapGet("/stories", (HttpContext context, PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolvePublicTenant(context);
    return Results.Ok(new { items = store.ListStories(tenantKey, publishedOnly: true) });
});

contentPublic.MapGet("/articles", (HttpContext context, PostgresContentStore store, [FromQuery] string? locale) =>
{
    var tenantKey = ContentHttpExtensions.ResolvePublicTenant(context);
    return Results.Ok(new { items = store.ListArticles(tenantKey, publishedOnly: true, locale) });
});

contentPublic.MapGet("/articles/{slug}", (string slug, HttpContext context, PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolvePublicTenant(context);
    var article = store.GetArticleBySlug(tenantKey, slug);
    if (article is null || !string.Equals(article.Status, ContentArticleStatuses.Published, StringComparison.OrdinalIgnoreCase))
        return ContentProblem(StatusCodes.Status404NotFound, "not_found");
    return Results.Ok(article);
});

contentPublic.MapPost("/partnership-inquiries", (
    HttpContext context,
    PostgresContentStore store,
    [FromBody] CreatePartnershipInquiryRequest request) =>
{
    var validationError = ContentPolicies.ValidatePartnershipInquiry(request);
    if (validationError is not null)
        return ContentProblem(StatusCodes.Status400BadRequest, validationError);

    var tenantKey = ContentHttpExtensions.ResolvePublicTenant(context);
    var inquiry = store.CreateInquiry(tenantKey, request);
    return Results.Created($"/api/v1/content/inquiries/{inquiry.Id}", inquiry);
});

contentPublic.MapPost("/newsletter/subscriptions", (
    HttpContext context,
    PostgresContentStore store,
    [FromBody] SubscribeNewsletterRequest request) =>
{
    if (ContentPolicies.ValidateNewsletterEmail(request.Email) is not null)
        return ContentProblem(StatusCodes.Status400BadRequest, "validation_failed");

    var tenantKey = ContentHttpExtensions.ResolvePublicTenant(context);
    store.SubscribeNewsletter(tenantKey, request.Email);
    // Same answer for a new and an already subscribed address, so the endpoint cannot tell who is on the list.
    return Results.Accepted();
});

// Withdrawal of newsletter consent by e-mail. Anonymous like subscribe (and behind the same gateway
// rate limit); always 204 whether or not the address was subscribed, so it cannot probe the list.
contentPublic.MapPost("/newsletter/unsubscriptions", (
    HttpContext context,
    PostgresContentStore store,
    [FromBody] UnsubscribeNewsletterRequest request) =>
{
    if (ContentPolicies.ValidateNewsletterEmail(request.Email) is not null)
        return ContentProblem(StatusCodes.Status400BadRequest, "validation_failed");

    var tenantKey = ContentHttpExtensions.ResolvePublicTenant(context);
    store.UnsubscribeNewsletter(tenantKey, request.Email);
    return Results.NoContent();
});

app.MapGet("/api/v1/content/sitemap.xml", (HttpContext context, PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolvePublicTenant(context);
    var baseUrl = context.Request.Query["baseUrl"].FirstOrDefault() ?? "http://localhost:4205";
    var xml = store.BuildSitemapXml(tenantKey, baseUrl);
    return Results.Content(xml, "application/xml", Encoding.UTF8);
}).AllowAnonymous().AddEndpointFilter(InPublicTenantScope);

app.MapGet("/api/v1/content/rss.xml", (HttpContext context, PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolvePublicTenant(context);
    var baseUrl = context.Request.Query["baseUrl"].FirstOrDefault() ?? "http://localhost:4205";
    var title = context.Request.Query["title"].FirstOrDefault() ?? "Nacoms Blog";
    var xml = store.BuildRssXml(tenantKey, baseUrl, title);
    return Results.Content(xml, "application/rss+xml", Encoding.UTF8);
}).AllowAnonymous().AddEndpointFilter(InPublicTenantScope);

var content = app.MapGroup("/api/v1/content")
    .RequireAuthorization()
    .RequireTenantContext();

content.MapGet("/banners", (HttpContext context, PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    return Results.Ok(new { items = store.ListBanners(tenantKey, publishedOnly: false) });
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapPost("/banners", (
    HttpContext context,
    PostgresContentStore store,
    [FromBody] UpsertBannerRequest request) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context, isMutation: true);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    var banner = store.UpsertBanner(null, tenantKey, request);
    return Results.Created($"/api/v1/content/banners/{banner.Id}", banner);
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapPut("/banners/{bannerId:guid}", (
    Guid bannerId,
    HttpContext context,
    PostgresContentStore store,
    [FromBody] UpsertBannerRequest request) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context, isMutation: true);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    if (store.GetBanner(bannerId, tenantKey) is null)
        return ContentProblem(StatusCodes.Status404NotFound, "not_found");
    return Results.Ok(store.UpsertBanner(bannerId, tenantKey, request));
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapDelete("/banners/{bannerId:guid}", (
    Guid bannerId,
    HttpContext context,
    PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context, isMutation: true);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    return store.DeleteBanner(bannerId, tenantKey)
        ? Results.NoContent()
        : ContentProblem(StatusCodes.Status404NotFound, "not_found");
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapGet("/stories", (HttpContext context, PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    return Results.Ok(new { items = store.ListStories(tenantKey, publishedOnly: false) });
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapPost("/stories", (
    HttpContext context,
    PostgresContentStore store,
    [FromBody] UpsertStoryBlockRequest request) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context, isMutation: true);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    var story = store.UpsertStory(null, tenantKey, request);
    return Results.Created($"/api/v1/content/stories/{story.Id}", story);
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapPut("/stories/{storyId:guid}", (
    Guid storyId,
    HttpContext context,
    PostgresContentStore store,
    [FromBody] UpsertStoryBlockRequest request) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context, isMutation: true);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    if (store.GetStory(storyId, tenantKey) is null)
        return ContentProblem(StatusCodes.Status404NotFound, "not_found");
    return Results.Ok(store.UpsertStory(storyId, tenantKey, request));
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapDelete("/stories/{storyId:guid}", (
    Guid storyId,
    HttpContext context,
    PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context, isMutation: true);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    return store.DeleteStory(storyId, tenantKey)
        ? Results.NoContent()
        : ContentProblem(StatusCodes.Status404NotFound, "not_found");
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapGet("/articles", (HttpContext context, PostgresContentStore store, [FromQuery] string? locale) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    return Results.Ok(new { items = store.ListArticles(tenantKey, publishedOnly: false, locale) });
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapPost("/articles", (
    HttpContext context,
    PostgresContentStore store,
    [FromBody] UpsertArticleRequest request) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context, isMutation: true);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    if (ContentPolicies.ValidateArticleStatus(request.Status) is not null)
        return ContentProblem(StatusCodes.Status400BadRequest, "invalid_status");
    var article = store.UpsertArticle(null, tenantKey, request);
    return Results.Created($"/api/v1/content/articles/{article.Id}", article);
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapPut("/articles/{articleId:guid}", (
    Guid articleId,
    HttpContext context,
    PostgresContentStore store,
    [FromBody] UpsertArticleRequest request) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context, isMutation: true);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    var existingArticle = store.GetArticle(articleId, tenantKey);
    if (existingArticle is null)
        return ContentProblem(StatusCodes.Status404NotFound, "not_found");
    if (ContentPolicies.ValidateArticleStatus(request.Status) is not null)
        return ContentProblem(StatusCodes.Status400BadRequest, "invalid_status");
    if (!ContentPolicies.CanTransitionArticleStatus(existingArticle.Status, request.Status))
        return ContentProblem(StatusCodes.Status409Conflict, "invalid_status_transition");
    return Results.Ok(store.UpsertArticle(articleId, tenantKey, request));
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapDelete("/articles/{articleId:guid}", (
    Guid articleId,
    HttpContext context,
    PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context, isMutation: true);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    return store.DeleteArticle(articleId, tenantKey)
        ? Results.NoContent()
        : ContentProblem(StatusCodes.Status404NotFound, "not_found");
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapGet("/inquiries", (HttpContext context, PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    return Results.Ok(new { items = store.ListInquiries(tenantKey) });
})
.RequireAuthorization(
    ContentAuthorizationPolicies.InquiriesView,
    AuthorizationPolicyNames.Permissions.ContentInquiriesView);

content.MapPatch("/inquiries/{inquiryId:guid}/status", (
    Guid inquiryId,
    HttpContext context,
    PostgresContentStore store,
    [FromBody] UpdateInquiryStatusRequest request) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context, isMutation: true);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    if (ContentPolicies.ValidateInquiryStatus(request.Status) is not null)
        return ContentProblem(StatusCodes.Status400BadRequest, "invalid_status");
    var inquiry = store.UpdateInquiryStatus(inquiryId, tenantKey, request.Status);
    return inquiry is null
        ? ContentProblem(StatusCodes.Status404NotFound, "not_found")
        : Results.Ok(inquiry);
})
.RequireAuthorization(
    ContentAuthorizationPolicies.InquiriesView,
    AuthorizationPolicyNames.Permissions.ContentInquiriesView);

content.MapGet("/media", (HttpContext context, PostgresContentStore store) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();
    return Results.Ok(new { items = store.ListMedia(tenantKey) });
})
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

content.MapPost("/media/upload", async (
    HttpContext context,
    PostgresContentStore store,
    IObjectStorage objectStorage,
    IFormFile file) =>
{
    var tenantKey = ContentHttpExtensions.ResolveManageTenant(context, isMutation: true);
    if (string.IsNullOrWhiteSpace(tenantKey))
        return Results.Forbid();

    if (file.Length <= 0 || file.Length > 5 * 1024 * 1024)
        return ContentProblem(StatusCodes.Status400BadRequest, "invalid_file");

    if (!allowedUploadTypes.TryGetValue(file.ContentType, out var extension))
        return ContentProblem(StatusCodes.Status400BadRequest, "unsupported_file_type");

    var safeName = $"{Guid.NewGuid():N}{extension}";
    await using (var stream = file.OpenReadStream())
        await objectStorage.PutAsync(safeName, stream, file.ContentType, context.RequestAborted);

    var publicUrl = $"{context.Request.Scheme}://{context.Request.Host}/uploads/{safeName}";
    var asset = store.RegisterMedia(tenantKey, file.FileName, file.ContentType, publicUrl, file.Length);
    return Results.Created(publicUrl, asset);
})
.DisableAntiforgery()
.RequireAuthorization(
    ContentAuthorizationPolicies.Manage,
    AuthorizationPolicyNames.Permissions.ContentManage);

app.MapHisHopeHealthEndpoints();
app.Run();
