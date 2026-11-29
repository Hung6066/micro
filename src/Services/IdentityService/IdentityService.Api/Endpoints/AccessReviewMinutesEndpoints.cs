using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Api.Jobs;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Protocol;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Zero Trust 3.6: the signed minutes of a quarterly access review. The minutes are the
/// current inventory snapshot (stable fields only: who is privileged, with which factors and
/// groups, and which devices and workload roles exist) plus every review decision of the
/// quarter. Their digest is SHA-256 over the UTF-8 bytes of the canonical JSON returned as
/// <c>canonicalJson</c>. A super admin with fresh MFA signs off a quarter once; the GET shows
/// whether the current digest still matches what each signer signed.
/// </summary>
public static class AccessReviewMinutesEndpoints
{
    public const string Segment = "/zero-trust/access-review-minutes";
    public const string Schema = "hishope-access-review-minutes-v1";
    public const string ResourceType = "AccessReviewMinutes";
    private static readonly Regex QuarterPattern = new(@"^([0-9]{4})-Q([1-4])\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly string[] DecidedStatuses = ["certified", "revoked", "expired", "overdue"];
    private static readonly string[] DecisionAuditActions = ["AUTHZ_REVIEW_CERTIFY", "AUTHZ_REVIEW_REVOKE", "AUTHZ_REVIEW_OVERDUE"];

    private static readonly JsonSerializerOptions CanonicalJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public sealed record SignOffRequest(string? Quarter, string? Digest);

    public sealed record SignOffDto(Guid Id, string Quarter, Guid SignedBy, string SignedByEmail, DateTime SignedAt, string Digest, bool MatchesCurrent);

    public sealed record Minutes(string Quarter, DateTime QuarterStart, DateTime QuarterEnd, string CanonicalJson, string Digest);

    public static void MapAccessReviewMinutesEndpoints(this RouteGroupBuilder iam)
    {
        iam.MapGet(Segment, GetMinutes);
        iam.MapPost(Segment + "/sign-off", SignOff);
    }

    internal static async Task<IResult> GetMinutes(
        string? quarter, IdentityDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (!TryResolveQuarter(quarter, now, out var quarterStart))
            return Problem(StatusCodes.Status400BadRequest, "invalid_quarter", "Use a quarter like 2026-Q4.");
        var minutes = await BuildAsync(db, configuration, quarterStart, ct);
        var signOffs = await db.AccessReviewSignOffs.AsNoTracking()
            .Where(item => item.Quarter == minutes.Quarter)
            .OrderBy(item => item.SignedAt)
            .ToListAsync(ct);
        using var content = JsonDocument.Parse(minutes.CanonicalJson);
        return Results.Ok(new
        {
            quarter = minutes.Quarter,
            quarterStart = minutes.QuarterStart,
            quarterEnd = minutes.QuarterEnd,
            generatedAt = DateTime.SpecifyKind(now, DateTimeKind.Utc),
            digestAlgorithm = "sha256(utf8(canonicalJson))",
            digest = minutes.Digest,
            canonicalJson = minutes.CanonicalJson,
            content = content.RootElement.Clone(),
            signOffs = signOffs.Select(item => ToDto(item, minutes.Digest)).ToArray(),
        });
    }

    internal static async Task<IResult> SignOff(
        SignOffRequest request, HttpContext http, IdentityDbContext db, IConfiguration configuration,
        TimeProvider clock, CancellationToken ct)
    {
        if (StepUpAuthenticationGuard.RequireFreshMfa(http) is { } stepUp)
            return stepUp;
        var now = clock.GetUtcNow().UtcDateTime;
        if (!TryResolveQuarter(request.Quarter, now, out var quarterStart))
            return Problem(StatusCodes.Status400BadRequest, "invalid_quarter", "Use a quarter like 2026-Q4.");
        if (quarterStart > now)
            return Problem(StatusCodes.Status400BadRequest, "quarter_not_started", "A quarter can be signed off once it has started.");
        var digest = request.Digest?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(digest) || digest.Length != 64)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["digest"] = ["The SHA-256 digest of the minutes being signed (64 hex characters) is required."] });
        var signerId = CurrentUserId(http.User);
        if (signerId is null)
            return Results.Forbid();

        var minutes = await BuildAsync(db, configuration, quarterStart, ct);
        if (!string.Equals(minutes.Digest, digest, StringComparison.Ordinal))
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                detail: "The minutes changed since they were read; review the current minutes and sign their digest.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = "minutes_changed", ["currentDigest"] = minutes.Digest });
        if (await db.AccessReviewSignOffs.AnyAsync(item => item.Quarter == minutes.Quarter && item.SignedBy == signerId.Value, ct))
            return Problem(StatusCodes.Status409Conflict, "already_signed_off", $"You already signed off {minutes.Quarter}.");

        var email = await db.Users.AsNoTracking().Where(user => user.Id == signerId.Value)
            .Select(user => user.Email ?? user.UserName).FirstOrDefaultAsync(ct) ?? signerId.Value.ToString("D");
        var signOff = new AccessReviewSignOff
        {
            Id = Guid.NewGuid(), Quarter = minutes.Quarter, SignedBy = signerId.Value,
            SignedByEmail = email.Length > 256 ? email[..256] : email, SignedAt = now, Digest = minutes.Digest,
        };
        db.AccessReviewSignOffs.Add(signOff);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Unique (quarter, signed_by): a concurrent second sign-off by the same person.
            return Problem(StatusCodes.Status409Conflict, "already_signed_off", $"You already signed off {minutes.Quarter}.");
        }
        await AdminAudit.LogAuthorizationChangeAsync(db, http, "ACCESS_REVIEW_MINUTES_SIGN_OFF", ResourceType, minutes.Quarter,
            $"Access review minutes {minutes.Quarter} signed off.", null,
            JsonSerializer.Serialize(new { signOff.Id, signOff.Quarter, signOff.SignedBy, signOff.SignedAt, signOff.Digest }), ct);
        return Results.Created($"{His.Hope.Contracts.Identity.IdentityApiRoutes.AdminIam}{Segment}?quarter={minutes.Quarter}",
            ToDto(signOff, minutes.Digest));
    }

    /// <summary>Builds the canonical minutes of the quarter starting at <paramref name="quarterStart"/>.</summary>
    public static async Task<Minutes> BuildAsync(IdentityDbContext db, IConfiguration configuration, DateTime quarterStart, CancellationToken ct)
    {
        var quarterEnd = quarterStart.AddMonths(3);
        var quarter = AccessReviewQuarterlyCampaignWorker.QuarterLabel(quarterStart);

        var privileged = (await new PrivilegedPasskeyPolicy(db, configuration).ListAsync(ct))
            .OrderBy(account => account.UserId)
            .Select(account => new
            {
                userId = account.UserId,
                email = account.Email,
                isSuperAdmin = account.IsSuperAdmin,
                groups = account.Groups,
                passkeys = account.Passkeys,
                hasTotp = account.HasTotp,
            })
            .ToArray();
        var agentRootDevices = (await db.AgentRootDevices.AsNoTracking()
                .Select(device => new { device.Id, device.Name, device.ClientId, device.Fingerprint, device.IsActive })
                .ToListAsync(ct))
            .OrderBy(device => device.Name, StringComparer.Ordinal)
            .Select(device => new { id = device.Id, name = device.Name, clientId = device.ClientId, fingerprint = device.Fingerprint, isActive = device.IsActive })
            .ToArray();
        var operatorDevices = (await db.OperatorDevices.AsNoTracking()
                .Select(device => new { device.Id, device.OwnerUserId, device.Name, device.Platform, device.Fingerprint, device.IsEnabled })
                .ToListAsync(ct))
            .OrderBy(device => device.Id)
            .Select(device => new
            {
                id = device.Id, ownerUserId = device.OwnerUserId, name = device.Name, platform = device.Platform,
                fingerprint = device.Fingerprint, isEnabled = device.IsEnabled
            })
            .ToArray();
        var workloadRoles = (await db.IamWorkloadRoles.AsNoTracking().Where(role => role.IsActive)
                .Select(role => new { role.Key, role.Audience })
                .ToListAsync(ct))
            .OrderBy(role => role.Key, StringComparer.Ordinal)
            .Select(role => new { key = role.Key, audience = role.Audience })
            .ToArray();

        var reviews = await db.AccessReviews.AsNoTracking()
            .Where(review => review.DecidedAt >= quarterStart && review.DecidedAt < quarterEnd && DecidedStatuses.Contains(review.Status))
            .Select(review => new { review.Id, review.SubjectUserId, review.Status, review.DecidedAt, review.DecisionReason, review.Reviewer })
            .ToListAsync(ct);
        var reviewIds = reviews.Select(review => review.Id.ToString("D")).ToArray();
        var deciders = reviewIds.Length == 0
            ? []
            : (await db.AuditLogs.AsNoTracking()
                    .Where(log => log.ResourceType == nameof(AccessReview) && log.ResourceId != null && reviewIds.Contains(log.ResourceId) &&
                                  log.Source == "authorization-control-plane" && DecisionAuditActions.Contains(log.Action))
                    .Select(log => new { log.ResourceId, log.UserId, log.Timestamp })
                    .ToListAsync(ct))
                .GroupBy(log => log.ResourceId!)
                .ToDictionary(group => group.Key, group => group.OrderByDescending(log => log.Timestamp).First().UserId);
        var userIds = reviews.Select(review => review.SubjectUserId)
            .Concat(deciders.Values.Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty))
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        var emails = userIds.Length == 0
            ? []
            : await db.Users.AsNoTracking().Where(user => userIds.Contains(user.Id))
                .ToDictionaryAsync(user => user.Id, user => user.Email ?? user.UserName, ct);

        var decisions = reviews
            .OrderBy(review => review.DecidedAt).ThenBy(review => review.Id)
            .Select(review =>
            {
                var decidedBy = deciders.GetValueOrDefault(review.Id.ToString("D"))
                                ?? (review.Status == "expired" ? AccessReviewExpiryWorker.QuarterlyOverdueActor : "unknown");
                return new
                {
                    reviewId = review.Id,
                    subjectUserId = review.SubjectUserId,
                    subjectEmail = emails.GetValueOrDefault(review.SubjectUserId),
                    quarterly = review.Reviewer == AccessReviewQuarterlyCampaignWorker.Reviewer,
                    decision = review.Status,
                    decidedBy,
                    decidedByEmail = Guid.TryParse(decidedBy, out var deciderId) ? emails.GetValueOrDefault(deciderId) : null,
                    decidedAt = Timestamp(review.DecidedAt!.Value),
                    reason = review.DecisionReason,
                };
            })
            .ToArray();

        var canonical = JsonSerializer.Serialize(new
        {
            schema = Schema,
            quarter,
            quarterStart = Timestamp(quarterStart),
            quarterEnd = Timestamp(quarterEnd),
            inventory = new { privilegedAccounts = privileged, agentRootDevices, operatorDevices, workloadRoles },
            decisions,
        }, CanonicalJson);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        return new Minutes(quarter, quarterStart, quarterEnd, canonical, digest);
    }

    public static bool TryResolveQuarter(string? value, DateTime now, out DateTime quarterStart)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            quarterStart = AccessReviewQuarterlyCampaignWorker.QuarterStart(now);
            return true;
        }
        var match = QuarterPattern.Match(value.Trim());
        if (!match.Success)
        {
            quarterStart = default;
            return false;
        }
        var year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var number = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (year is < 2000 or > 9998)
        {
            quarterStart = default;
            return false;
        }
        quarterStart = new DateTime(year, (number - 1) * 3 + 1, 1, 0, 0, 0, DateTimeKind.Utc);
        return true;
    }

    private static string Timestamp(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    private static SignOffDto ToDto(AccessReviewSignOff item, string currentDigest) => new(
        item.Id, item.Quarter, item.SignedBy, item.SignedByEmail, DateTime.SpecifyKind(item.SignedAt, DateTimeKind.Utc),
        item.Digest, string.Equals(item.Digest, currentDigest, StringComparison.Ordinal));

    private static Guid? CurrentUserId(ClaimsPrincipal user)
    {
        var value = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue(HisHopeProtocolConstants.Claims.Subject);
        return Guid.TryParse(value, out var id) ? id : null;
    }

    private static IResult Problem(int status, string code, string detail) =>
        Results.Problem(statusCode: status, detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = code });
}
