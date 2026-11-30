using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using His.Hope.SharedKernel.Authorization;
using His.Hope.SharedKernel.Protocol;
using His.Hope.Authorization;
using His.Hope.IdentityService.Application.Conglomerate;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Application.Authorization;
using His.Hope.IdentityService.Application.OpenShip;
using His.Hope.IdentityService.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using Microsoft.IdentityModel.Tokens;

namespace His.Hope.IdentityService.Application.OpenIddict;

/// <summary>Creates a workload principal for the OAuth2 client-credentials grant.</summary>
public sealed class CustomHandleClientCredentialsRequest :
    IOpenIddictServerHandler<OpenIddictServerEvents.HandleTokenRequestContext>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly IWorkloadSessionStore _sessionStore;

    public CustomHandleClientCredentialsRequest(IApplicationDbContext dbContext, IWorkloadSessionStore sessionStore)
    {
        _dbContext = dbContext;
        _sessionStore = sessionStore;
    }

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.HandleTokenRequestContext>()
            .UseScopedHandler<CustomHandleClientCredentialsRequest>()
            .SetOrder(OpenIddictServerHandlers.Exchange.HandleTokenRequest.Descriptor.Order + 100)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.HandleTokenRequestContext context)
    {
        if (!string.Equals(context.Request.GrantType, OpenIddictConstants.GrantTypes.ClientCredentials, StringComparison.Ordinal))
            return;

        if (string.IsNullOrWhiteSpace(context.ClientId))
        {
            context.Reject(OpenIddictConstants.Errors.InvalidClient, "A workload client id is required.", null);
            return;
        }

        // OAuth client ids are the stable workload principal. The IAM role key
        // is a human-readable template, while Audience binds the role to the
        // concrete service principal. Never accept permissions from the token
        // request itself.
        var workloadRole = await _dbContext.IamWorkloadRoles.AsNoTracking()
            .SingleOrDefaultAsync(role => role.IsActive &&
                (role.Audience == context.ClientId || role.Key == context.ClientId),
                context.CancellationToken);
        if (workloadRole is null)
        {
            context.Reject(OpenIddictConstants.Errors.UnauthorizedClient, "The workload client has no active IAM workload role.", null);
            return;
        }

        if (!WorkloadTokenExchangePolicy.TrustsActor(workloadRole.TrustPolicyJson, context.ClientId))
        {
            context.Reject(OpenIddictConstants.Errors.UnauthorizedClient, "The workload client is not trusted by its IAM role.", null);
            return;
        }

        var permissions = JsonSerializer.Deserialize<string[]>(workloadRole.PermissionsJson) ?? [];
        var registeredPrefixes = await _dbContext.IamServiceDefinitions.AsNoTracking()
            .Where(item => item.IsActive).Select(item => item.PermissionPrefix)
            .ToListAsync(context.CancellationToken);
        var assignedPermissionJson = await _dbContext.IamPermissionSetAssignments.AsNoTracking()
            .Where(assignment => assignment.PrincipalId == workloadRole.Id &&
                assignment.PrincipalType == AuthorizationConstants.PrincipalTypes.Workload &&
                assignment.Status == AuthorizationConstants.LifecycleStatuses.Active &&
                (assignment.ExpiresAt == null || assignment.ExpiresAt > DateTime.UtcNow))
            .Join(_dbContext.IamPermissionSets.AsNoTracking()
                    .Where(set => set.LifecycleStatus == AuthorizationConstants.LifecycleStatuses.Published),
                assignment => assignment.PermissionSetId,
                set => set.Id,
                (_, set) => set.PermissionsJson)
            .ToListAsync(context.CancellationToken);
        permissions = permissions
            .Concat(assignedPermissionJson.SelectMany(json => JsonSerializer.Deserialize<string[]>(json) ?? []))
            .Where(code => PermissionCatalogRules.IsValid(code, registeredPrefixes))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var boundary = await _dbContext.IamPermissionBoundaries.AsNoTracking()
            .SingleOrDefaultAsync(item => item.IsActive && item.PrincipalType == AuthorizationConstants.PrincipalTypes.Workload &&
                item.PrincipalId == workloadRole.Id && item.ScopeId == workloadRole.ScopeId,
                context.CancellationToken);
        if (boundary is not null)
        {
            var allowed = JsonSerializer.Deserialize<string[]>(boundary.AllowedPermissionsJson) ?? [];
            permissions = permissions.Intersect(allowed, StringComparer.Ordinal).ToArray();
        }

        var identity = new ClaimsIdentity(
            TokenValidationParameters.DefaultAuthenticationType,
            OpenIddictConstants.Claims.Name,
            OpenIddictConstants.Claims.Role);
        identity.SetClaim(OpenIddictConstants.Claims.Subject, context.ClientId);
        identity.SetClaim(OpenIddictConstants.Claims.ClientId, context.ClientId);
        identity.SetClaim(AuthorizationConstants.Claims.PrincipalType, AuthorizationConstants.PrincipalTypes.Workload);
        identity.SetClaim("workload_role_id", workloadRole.Id.ToString("D"));
        identity.SetClaim("authorization_version", workloadRole.CreatedAt.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var workloadSessionId = Guid.NewGuid().ToString("N");
        identity.SetClaim("session_id", workloadSessionId);
        identity.SetClaim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Permissions, string.Join(',', permissions));
        if (boundary is not null)
            identity.SetClaim("authorization_constraints", boundary.ResourceConstraintsJson);

        var tenantKey = await _dbContext.IamScopes
            .Where(scope => scope.Id == workloadRole.ScopeId && scope.Kind == "tenant")
            .Select(scope => scope.Key)
            .SingleOrDefaultAsync(context.CancellationToken)
            ?? await _dbContext.IamScopes
                .Where(scope => scope.Id == workloadRole.ScopeId)
                .Join(_dbContext.IamScopes.Where(parent => parent.Kind == "tenant"),
                    scope => scope.ParentId, parent => parent.Id, (_, parent) => parent.Key)
                .SingleOrDefaultAsync(context.CancellationToken);
        if (!string.IsNullOrWhiteSpace(tenantKey))
            identity.SetClaim(HisHopeProtocolConstants.Claims.TenantId, tenantKey);
        var workloadPolicies = await ResourcePolicyClaimBuilder.BuildAsync(
            _dbContext, workloadRole.ScopeId,
            [workloadRole.Key, workloadRole.Audience, context.ClientId],
            context.CancellationToken);
        if (workloadPolicies is not null)
            identity.SetClaim("resource_policies", workloadPolicies);

        await _sessionStore.RegisterAsync(new WorkloadSessionRecord(
            workloadSessionId, context.ClientId, workloadRole.Id.ToString("D"),
            DateTime.UtcNow, DateTime.UtcNow.AddSeconds(Math.Clamp(workloadRole.MaxSessionSeconds, 60, 3600))),
            context.CancellationToken);

        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(context.Request.GetScopes());
        principal.SetAudiences(workloadRole.Audience);
        // OpenIddict omits claims without a destination from issued tokens.
        // Workload policies read principal_type, client_id, permissions and
        // tenant from the access token, so every workload claim goes there.
        principal.SetDestinations(static _ => [OpenIddictConstants.Destinations.AccessToken]);
        context.SignIn(principal);
    }
}

/// <summary>
/// RFC 8693-compatible, audience-bound workload exchange. The subject token
/// must be a locally issued, cryptographically valid access token; the target
/// workload role and requested scopes are intersected server-side.
/// </summary>
public sealed class CustomHandleTokenExchangeRequest :
    IOpenIddictServerHandler<OpenIddictServerEvents.HandleTokenRequestContext>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly IOptionsMonitor<OpenIddictServerOptions> _serverOptions;
    private readonly IWorkloadSessionStore _sessionStore;

    public CustomHandleTokenExchangeRequest(IApplicationDbContext dbContext, IOptionsMonitor<OpenIddictServerOptions> serverOptions, IWorkloadSessionStore sessionStore)
    {
        _dbContext = dbContext;
        _serverOptions = serverOptions;
        _sessionStore = sessionStore;
    }

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.HandleTokenRequestContext>()
            .UseScopedHandler<CustomHandleTokenExchangeRequest>()
            .SetOrder(OpenIddictServerHandlers.Exchange.HandleTokenRequest.Descriptor.Order + 110)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.HandleTokenRequestContext context)
    {
        if (!string.Equals(context.Request.GrantType, AuthorizationConstants.GrantTypes.TokenExchange, StringComparison.Ordinal))
            return;

        var subjectToken = context.Request.GetParameter("subject_token")?.ToString();
        var subjectTokenType = context.Request.GetParameter("subject_token_type")?.ToString();
        var roleKey = context.Request.GetParameter("requested_role")?.ToString();
        var audience = context.Request.GetParameter("audience")?.ToString()
            ?? context.Request.GetParameter("resource")?.ToString();
        if (string.IsNullOrWhiteSpace(subjectToken) ||
            !string.Equals(subjectTokenType, "urn:ietf:params:oauth:token-type:access_token", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(roleKey) || string.IsNullOrWhiteSpace(audience))
        {
            context.Reject(OpenIddictConstants.Errors.InvalidRequest, "subject_token, subject_token_type, requested_role and audience are required.", null);
            return;
        }

        ClaimsPrincipal source;
        try
        {
            // Keep claim names stable for RFC 8693 processing.  Relying on the
            // process-wide JwtSecurityTokenHandler.DefaultMapInboundClaims
            // makes concurrent token requests (and tests) race on a mutable
            // global and can hide the standard `sub` claim.
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
            source = handler.ValidateToken(subjectToken, _serverOptions.CurrentValue.TokenValidationParameters, out _);
        }
        catch (Exception)
        {
            context.Reject(OpenIddictConstants.Errors.InvalidGrant, "The subject token is invalid or expired.", null);
            return;
        }

        var sourceSubject = source.FindFirst(OpenIddictConstants.Claims.Subject)?.Value;
        var clientId = context.ClientId;
        if (string.IsNullOrWhiteSpace(sourceSubject) || string.IsNullOrWhiteSpace(clientId))
        {
            context.Reject(OpenIddictConstants.Errors.InvalidGrant, "The subject token has no usable subject or actor.", null);
            return;
        }

        var role = await _dbContext.IamWorkloadRoles.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Key == roleKey && item.IsActive, context.CancellationToken);
        if (role is null || !string.Equals(role.Audience, audience, StringComparison.Ordinal))
        {
            context.Reject("invalid_target", "The requested workload role or audience is not allowed.", null);
            return;
        }

        if (!TrustsActor(role.TrustPolicyJson, clientId))
        {
            context.Reject(OpenIddictConstants.Errors.InvalidGrant, "The actor is not trusted by the requested workload role.", null);
            return;
        }

        var rolePermissions = JsonSerializer.Deserialize<string[]>(role.PermissionsJson) ?? [];
        var registeredPrefixes = await _dbContext.IamServiceDefinitions.AsNoTracking()
            .Where(item => item.IsActive).Select(item => item.PermissionPrefix)
            .ToListAsync(context.CancellationToken);
        var assignedPermissionJson = await _dbContext.IamPermissionSetAssignments.AsNoTracking()
            .Where(assignment => assignment.PrincipalId == role.Id &&
                assignment.PrincipalType == AuthorizationConstants.PrincipalTypes.Workload &&
                assignment.Status == AuthorizationConstants.LifecycleStatuses.Active &&
                (assignment.ExpiresAt == null || assignment.ExpiresAt > DateTime.UtcNow))
            .Join(_dbContext.IamPermissionSets.AsNoTracking()
                    .Where(set => set.LifecycleStatus == AuthorizationConstants.LifecycleStatuses.Published),
                assignment => assignment.PermissionSetId,
                set => set.Id,
                (_, set) => set.PermissionsJson)
            .ToListAsync(context.CancellationToken);
        rolePermissions = rolePermissions
            .Concat(assignedPermissionJson.SelectMany(json => JsonSerializer.Deserialize<string[]>(json) ?? []))
            .Where(code => PermissionCatalogRules.IsValid(code, registeredPrefixes))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var requestedPermissions = (context.Request.GetParameter("requested_permissions")?.ToString() ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        var permissions = WorkloadTokenExchangePolicy.IntersectPermissions(rolePermissions, requestedPermissions);
        var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, OpenIddictConstants.Claims.Name, OpenIddictConstants.Claims.Role);
        identity.SetClaim(OpenIddictConstants.Claims.Subject, sourceSubject);
        identity.SetClaim(OpenIddictConstants.Claims.ClientId, clientId);
        identity.SetClaim(AuthorizationConstants.Claims.PrincipalType, AuthorizationConstants.PrincipalTypes.Workload);
        identity.SetClaim("act", clientId);
        identity.SetClaim("workload_role_id", role.Id.ToString("D"));
        var exchangedSessionId = Guid.NewGuid().ToString("N");
        identity.SetClaim("session_id", exchangedSessionId);
        identity.SetClaim("authorization_version", role.CreatedAt.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        identity.SetClaim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Permissions, string.Join(',', permissions));
        var sourceTenant = source.FindFirst(HisHopeProtocolConstants.Claims.TenantId)?.Value;
        if (!string.IsNullOrWhiteSpace(sourceTenant))
            identity.SetClaim(HisHopeProtocolConstants.Claims.TenantId, sourceTenant);
        var exchangedPolicies = await ResourcePolicyClaimBuilder.BuildAsync(
            _dbContext, role.ScopeId, [role.Key, role.Audience, clientId], context.CancellationToken);
        if (exchangedPolicies is not null)
            identity.SetClaim("resource_policies", exchangedPolicies);
        await _sessionStore.RegisterAsync(new WorkloadSessionRecord(
            exchangedSessionId, clientId, role.Id.ToString("D"),
            DateTime.UtcNow, DateTime.UtcNow.AddSeconds(Math.Clamp(role.MaxSessionSeconds, 60, 3600))),
            context.CancellationToken);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(context.Request.GetScopes().Where(scope => !scope.Contains('.', StringComparison.Ordinal)));
        principal.SetAudiences(audience);
        // See CustomHandleClientCredentialsRequest: claims need a destination
        // to reach the exchanged access token.
        principal.SetDestinations(static _ => [OpenIddictConstants.Destinations.AccessToken]);
        context.SignIn(principal);
    }

    private static bool TrustsActor(string json, string actor)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return WorkloadTokenExchangePolicy.TrustsActor(document, actor);
        }
        catch (JsonException) { return false; }
    }
}

public static class WorkloadTokenExchangePolicy
{
    public static bool TrustsActor(string json, string actor)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return TrustsActor(document, actor);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool TrustsActor(JsonDocument document, string actor)
        => document.RootElement.TryGetProperty("principals", out var principals) &&
           principals.ValueKind == JsonValueKind.Array &&
           principals.EnumerateArray().Any(item => string.Equals(item.GetString(), actor, StringComparison.Ordinal));

    public static string[] IntersectPermissions(IEnumerable<string> rolePermissions, IReadOnlySet<string> requestedPermissions)
    {
        var role = rolePermissions.Where(permission => !string.IsNullOrWhiteSpace(permission)).Distinct(StringComparer.Ordinal).ToArray();
        return requestedPermissions.Count == 0 ? role : role.Where(requestedPermissions.Contains).ToArray();
    }
}

/// <summary>
/// Projects only published resource-policy statements applicable to the
/// principal into the access token. Resource services can then enforce the
/// same policy without trusting UI input or reaching Identity synchronously.
/// </summary>
internal static class ResourcePolicyClaimBuilder
{
    public static async Task<string?> BuildAsync(
        IApplicationDbContext db,
        Guid scopeId,
        IEnumerable<string> principals,
        CancellationToken cancellationToken)
        => await BuildManyAsync(db, [scopeId], principals, cancellationToken);

    public static async Task<string?> BuildManyAsync(
        IApplicationDbContext db,
        IEnumerable<Guid> scopeIds,
        IEnumerable<string> principals,
        CancellationToken cancellationToken)
    {
        var requestedScopeIds = scopeIds.Distinct().ToArray();
        if (requestedScopeIds.Length == 0) return null;

        var principalSet = principals
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (principalSet.Count == 0) return null;

        var policies = await db.IamResourcePolicies.AsNoTracking()
            .TagWith("Identity.Oidc.ResolveResourcePolicies")
            .Where(policy => requestedScopeIds.Contains(policy.ScopeId) &&
                policy.LifecycleStatus == AuthorizationConstants.LifecycleStatuses.Published)
            .ToListAsync(cancellationToken);
        var statements = new List<ResourcePolicyClaim>();
        foreach (var policy in policies)
        {
            try
            {
                using var document = JsonDocument.Parse(policy.StatementsJson);
                if (document.RootElement.ValueKind != JsonValueKind.Array) continue;
                foreach (var statement in document.RootElement.EnumerateArray())
                {
                    var statementPrincipals = ReadStrings(statement, "principal");
                    if (!statementPrincipals.Any(principalSet.Contains)) continue;
                    var actions = ReadStrings(statement, "actions");
                    if (actions.Count == 0) continue;
                    statements.Add(new ResourcePolicyClaim(
                        policy.ServiceKey,
                        policy.ResourcePattern,
                        statement.TryGetProperty("effect", out var effect) && effect.ValueKind == JsonValueKind.String
                            ? effect.GetString()!.Trim().ToLowerInvariant()
                            : "allow",
                        actions,
                        statement.TryGetProperty("condition", out var condition)
                            ? condition.Clone()
                            : null));
                }
            }
            catch (JsonException)
            {
                // A malformed published policy is represented as a deny-only
                // claim so resource services fail closed for its principal.
                statements.Add(new ResourcePolicyClaim(policy.ServiceKey, policy.ResourcePattern, "deny", ["*"]));
            }
        }

        return statements.Count == 0 ? null : JsonSerializer.Serialize(statements);
    }

    private static List<string> ReadStrings(JsonElement statement, string property)
    {
        if (!statement.TryGetProperty(property, out var value)) return [];
        if (value.ValueKind == JsonValueKind.String)
            return [value.GetString() ?? string.Empty];
        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString() ?? string.Empty).ToList()
            : [];
    }
}

internal sealed record ResourcePolicyClaim(
    string ServiceKey,
    string ResourcePattern,
    string Effect,
    IReadOnlyList<string> Actions,
    JsonElement? Condition = null);

public class CustomValidateAuthorizationRequest :
    IOpenIddictServerHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>
{
    private readonly IConglomerateTenantRegistry _tenantRegistry;
    private readonly ILogger<CustomValidateAuthorizationRequest> _logger;

    public CustomValidateAuthorizationRequest(
        IConglomerateTenantRegistry tenantRegistry,
        ILogger<CustomValidateAuthorizationRequest> logger)
    {
        _tenantRegistry = tenantRegistry;
        _logger = logger;
    }

    public static OpenIddictServerHandlerDescriptor Descriptor { get; }
        = OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.ValidateAuthorizationRequestContext>()
            .UseScopedHandler<CustomValidateAuthorizationRequest>()
            .SetOrder(int.MaxValue - 100_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.ValidateAuthorizationRequestContext context)
    {
        if (!_tenantRegistry.IsEnabled || string.IsNullOrWhiteSpace(context.ClientId))
            return default;

        if (!_tenantRegistry.IsConglomerateClient(context.ClientId))
            return default;

        if (string.IsNullOrWhiteSpace(_tenantRegistry.GetClientTenant(context.ClientId)))
        {
            _logger.LogWarning("Rejecting authorization for unbound conglomerate client {ClientId}.", context.ClientId);
            context.Reject(
                OpenIddictConstants.Errors.InvalidClient,
                "The OAuth client is not bound to a tenant.",
                null);
        }

        return default;
    }
}

public class CustomPopulateTokenClaims :
    IOpenIddictServerHandler<OpenIddictServerEvents.HandleTokenRequestContext>
{
    private readonly UserManager<User> _userManager;
    private readonly IApplicationDbContext _dbContext;
    private readonly IConglomerateTenantRegistry _tenantRegistry;
    private readonly IConfiguration _configuration;
    private readonly ILogger<CustomPopulateTokenClaims> _logger;
    private readonly IOpenShipConsoleAccessResolver _consoleAccess;
    private readonly OpenShipConsoleOptions _consoleOptions;

    public CustomPopulateTokenClaims(
        UserManager<User> userManager,
        IApplicationDbContext dbContext,
        IConglomerateTenantRegistry tenantRegistry,
        IConfiguration configuration,
        ILogger<CustomPopulateTokenClaims> logger,
        IOpenShipConsoleAccessResolver consoleAccess,
        IOptions<OpenShipConsoleOptions> consoleOptions)
    {
        _userManager = userManager;
        _dbContext = dbContext;
        _tenantRegistry = tenantRegistry;
        _configuration = configuration;
        _logger = logger;
        _consoleAccess = consoleAccess;
        _consoleOptions = consoleOptions.Value;
    }

    public static OpenIddictServerHandlerDescriptor Descriptor { get; }
        = OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.HandleTokenRequestContext>()
            .UseScopedHandler<CustomPopulateTokenClaims>()
            .SetOrder(int.MaxValue - 100_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.HandleTokenRequestContext context)
    {
        var principal = context.Principal;
        if (principal is null) return;

        var identity = (ClaimsIdentity)principal.Identity!;

        if (string.Equals(context.Request.GrantType, AuthorizationConstants.GrantTypes.TokenExchange, StringComparison.Ordinal))
            return;

        var userId = principal.FindFirst(OpenIddictConstants.Claims.Subject)?.Value;
        if (string.IsNullOrEmpty(userId)) return;

        // Workload principals use the OAuth client id as `sub`, while human
        // principals use the ASP.NET Identity Guid. Never pass a client id to
        // UserManager: the EF store converts ids to Guid and would throw a
        // FormatException, turning a valid client-credentials request into a
        // 500 response.
        var user = Guid.TryParse(userId, out _)
            ? await _userManager.FindByIdAsync(userId)
            : null;
        if (user is null)
        {
            if (string.Equals(context.Request.GrantType,
                    OpenIddictConstants.GrantTypes.ClientCredentials,
                    StringComparison.Ordinal))
            {
                // CustomHandleClientCredentialsRequest is the authoritative
                // workload resolver. Do not append a second role/permission
                // set when it already produced a bounded principal.
                if (identity.HasClaim("workload_role_id"))
                    return;

                var principalType = new Claim(AuthorizationConstants.Claims.PrincipalType, AuthorizationConstants.PrincipalTypes.Workload);
                principalType.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
                identity.AddClaim(principalType);

                // Backward-compatible fallback for existing roles whose key is
                // the client id. New roles are resolved by audience above.
                var workloadRole = await _dbContext.IamWorkloadRoles
                    .AsNoTracking()
                    .TagWith("Identity.Oidc.ResolveWorkloadFallback")
                    .FirstOrDefaultAsync(item => (item.Key == userId || item.Audience == userId) && item.IsActive, context.CancellationToken);
                if (workloadRole is not null)
                {
                    var workloadPermissions = JsonSerializer.Deserialize<string[]>(workloadRole.PermissionsJson) ?? [];
                    var boundary = await _dbContext.IamPermissionBoundaries.AsNoTracking()
                        .TagWith("Identity.Oidc.ResolveWorkloadBoundary")
                        .SingleOrDefaultAsync(item => item.IsActive && item.PrincipalType == AuthorizationConstants.PrincipalTypes.Workload &&
                            item.PrincipalId == workloadRole.Id && item.ScopeId == workloadRole.ScopeId, context.CancellationToken);
                    if (boundary is not null)
                    {
                        var allowed = JsonSerializer.Deserialize<string[]>(boundary.AllowedPermissionsJson) ?? [];
                        workloadPermissions = workloadPermissions.Intersect(allowed, StringComparer.Ordinal).ToArray();
                    }
                    if (workloadPermissions.Length > 0)
                    {
                        var permissionsClaim = new Claim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Permissions, string.Join(",", workloadPermissions));
                        permissionsClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
                        identity.AddClaim(permissionsClaim);
                    }
                    var roleClaim = new Claim("workload_role_id", workloadRole.Id.ToString("D"));
                    roleClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
                    identity.AddClaim(roleClaim);
                    var audienceClaim = new Claim("workload_audience", workloadRole.Audience);
                    audienceClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
                    identity.AddClaim(audienceClaim);
                }
            }

            return;
        }

        // SECURITY (leavers): a deactivated account must not obtain new tokens
        // through authorization-code or refresh-token redemption, even when the
        // code/refresh token was issued before deactivation.
        if (!user.IsActive)
        {
            context.Reject(OpenIddictConstants.Errors.InvalidGrant, "The user account is disabled.");
            return;
        }

        // SECURITY: a code or refresh token issued to a known device that was later signed
        // out remotely or forgotten must not mint new tokens for that device.
        if (await IsSignedOutDeviceAsync(principal, user.Id, context.CancellationToken))
        {
            _logger.LogWarning("Refused token request for user {UserId}: the known device was signed out.", user.Id);
            context.Reject(OpenIddictConstants.Errors.InvalidGrant, "This device was signed out. Sign in again.");
            return;
        }

        // SECURITY: the authorization code and refresh token carry every claim of
        // the previous principal. Everything this handler recomputes is removed
        // first, so a removed role, revoked permission set, expired break-glass
        // grant or lifted boundary cannot survive in tokens minted by refresh, and
        // the unbounded permission list written at authorization time is replaced
        // by the bounded one below instead of being issued next to it.
        string[] recomputedClaimTypes =
        [
            AuthorizationConstants.Claims.PrincipalType,
            "securityVersion",
            "fullName",
            "licenseNumber",
            "license_number",
            OpenIddictConstants.Claims.Role,
            HisHopeProtocolConstants.Claims.SuperAdmin,
            PortalClassConstants.Claim,
            HisHopeProtocolConstants.Claims.Permissions,
            "resource_policies",
            "authorization_constraints",
            "facility_id",
            "facility_ids"
        ];
        foreach (var stale in identity.Claims
                     .Where(claim => recomputedClaimTypes.Contains(claim.Type, StringComparer.Ordinal) ||
                                     (claim.Type == "scope" && claim.Value == "hishop:permissions"))
                     .ToArray())
            identity.RemoveClaim(stale);

        var principalTypeClaim = new Claim(AuthorizationConstants.Claims.PrincipalType, AuthorizationConstants.PrincipalTypes.Human);
        principalTypeClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
        identity.AddClaim(principalTypeClaim);

        var securityVersionClaim = new Claim("securityVersion", user.SecurityStamp ?? "1");
        securityVersionClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
        identity.AddClaim(securityVersionClaim);

        // A token must carry a single scalar email; replace any value added earlier.
        foreach (var existingEmail in identity.FindAll(OpenIddictConstants.Claims.Email).ToArray())
            identity.RemoveClaim(existingEmail);
        if (!string.IsNullOrWhiteSpace(user.Email))
        {
            var emailClaim = new Claim(OpenIddictConstants.Claims.Email, user.Email);
            emailClaim.SetDestinations(
                OpenIddictConstants.Destinations.AccessToken,
                OpenIddictConstants.Destinations.IdentityToken);
            identity.AddClaim(emailClaim);
        }
        identity.AddClaim(new Claim("fullName", user.FullName ?? ""));
        identity.AddClaim(new Claim("licenseNumber", user.LicenseNumber ?? ""));
        identity.AddClaim(new Claim("license_number", user.LicenseNumber ?? ""));

        var roles = await _userManager.GetRolesAsync(user);
        // Role claims copied from the sign-in cookie use the long claim type; drop
        // the ones the user no longer holds.
        foreach (var staleRole in identity.FindAll(ClaimTypes.Role)
                     .Where(claim => !roles.Contains(claim.Value, StringComparer.OrdinalIgnoreCase))
                     .ToArray())
            identity.RemoveClaim(staleRole);
        foreach (var role in roles)
        {
            var roleClaim = new Claim(OpenIddictConstants.Claims.Role, role);
            roleClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
            identity.AddClaim(roleClaim);
        }

        var configuredSuperAdminIds = _configuration.GetSection("Identity:SuperAdmin:UserIds")
            .Get<string[]>() ?? [];
        if (configuredSuperAdminIds.Any(id => string.Equals(id, user.Id.ToString(), StringComparison.OrdinalIgnoreCase)))
        {
            var superAdminClaim = new Claim(HisHopeProtocolConstants.Claims.SuperAdmin, "true");
            superAdminClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
            identity.AddClaim(superAdminClaim);
            if (_configuration.GetValue("Identity:SuperAdmin:RestrictToControlPlane", false))
            {
                var portalClassClaim = new Claim(PortalClassConstants.Claim, PortalClassConstants.PrivilegedOperator);
                portalClassClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
                identity.AddClaim(portalClassClaim);
            }
        }

        identity.AddClaim(new Claim("scope", "hishop:permissions"));

        // The authentication cookie is the source of truth for the methods
        // actually completed. OidcLoginCompletionService adds "otp" only
        // after a successful MFA challenge. Do not infer "mfa" merely because
        // the account is enrolled: that would misrepresent an unchallenged
        // login and could weaken downstream step-up policy decisions.
        if (!identity.FindAll(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod).Any())
            identity.AddClaim(new Claim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod, "pwd"));

        var legacyClaims = await _userManager.GetClaimsAsync(user);
        var legacyFacility = legacyClaims.FirstOrDefault(c => c.Type == "facility_id")?.Value;
        var memberships = await _dbContext.UserFacilities.AsNoTracking()
            .TagWith("Identity.Oidc.ResolveUserFacilities")
            .Where(membership => membership.UserId == user.Id && membership.IsActive)
            .OrderByDescending(membership => membership.IsPrimary)
            .ThenBy(membership => membership.FacilityId)
            .Select(membership => membership.FacilityId)
            .ToListAsync(context.CancellationToken);
        if (memberships.Count == 0 && !string.IsNullOrWhiteSpace(legacyFacility))
            memberships.Add(legacyFacility);
        if (memberships.Count > 0)
        {
            identity.AddClaim(new Claim("facility_id", memberships[0]));
            identity.AddClaim(new Claim("facility_ids", string.Join(",", memberships.Distinct(StringComparer.OrdinalIgnoreCase))));
        }

        var permissions = await _dbContext.RolePermissions.AsNoTracking()
            .TagWith("Identity.Oidc.ResolveRolePermissions")
            .Where(rp => roles.Contains(rp.Role.Name!))
            .Select(rp => rp.PermissionCode)
            .Distinct()
            .ToListAsync(context.CancellationToken);

        var groupIds = await _dbContext.IamGroupMemberships.AsNoTracking()
            .TagWith("Identity.Oidc.ResolveUserGroups")
            .Where(membership => membership.UserId == user.Id)
            .Select(membership => membership.GroupId)
            .ToListAsync(context.CancellationToken);
        var policyScopeIds = await _dbContext.IamPermissionSetAssignments.AsNoTracking()
            .TagWith("Identity.Oidc.ResolvePolicyScopes")
            .Where(assignment => assignment.Status == AuthorizationConstants.LifecycleStatuses.Active &&
                (assignment.ExpiresAt == null || assignment.ExpiresAt > DateTime.UtcNow) &&
                ((assignment.PrincipalId == user.Id && assignment.PrincipalType == AuthorizationConstants.PrincipalTypes.Human) ||
                 (assignment.PrincipalType == AuthorizationConstants.PrincipalTypes.Group && groupIds.Contains(assignment.PrincipalId))))
            .Select(assignment => assignment.ScopeId)
            .Distinct()
            .ToListAsync(context.CancellationToken);
        var policyJson = await ResourcePolicyClaimBuilder.BuildManyAsync(
            _dbContext,
            policyScopeIds,
            roles.Append(user.Id.ToString("D")).Concat(groupIds.Select(id => id.ToString("D"))),
            context.CancellationToken);
        var policyClaims = policyJson is null
            ? []
            : JsonSerializer.Deserialize<List<ResourcePolicyClaim>>(policyJson) ?? [];
        if (policyClaims.Count > 0)
        {
            var policyClaim = new Claim("resource_policies", JsonSerializer.Serialize(policyClaims));
            policyClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
            identity.AddClaim(policyClaim);
        }
        var assignedSetJson = await _dbContext.IamPermissionSetAssignments.AsNoTracking()
            .TagWith("Identity.Oidc.ResolvePermissionSets")
            .Where(assignment => assignment.Status == AuthorizationConstants.LifecycleStatuses.Active &&
                (assignment.ExpiresAt == null || assignment.ExpiresAt > DateTime.UtcNow) &&
                ((assignment.PrincipalType == AuthorizationConstants.PrincipalTypes.Human && assignment.PrincipalId == user.Id) ||
                 (assignment.PrincipalType == "group" && groupIds.Contains(assignment.PrincipalId))))
            .Join(_dbContext.IamPermissionSets.AsNoTracking().Where(set => set.LifecycleStatus == AuthorizationConstants.LifecycleStatuses.Published),
                assignment => assignment.PermissionSetId,
                set => set.Id,
                (_, set) => set.PermissionsJson)
            .ToListAsync(context.CancellationToken);
        var registeredPrefixes = await _dbContext.IamServiceDefinitions.AsNoTracking()
            .Where(item => item.IsActive).Select(item => item.PermissionPrefix)
            .ToListAsync(context.CancellationToken);
        foreach (var json in assignedSetJson)
        {
            try
            {
                permissions.AddRange((JsonSerializer.Deserialize<string[]>(json) ?? [])
                    .Where(code => PermissionCatalogRules.IsValid(code, registeredPrefixes)));
            }
            catch (JsonException)
            {
                _logger.LogWarning("Ignoring malformed IAM permission set JSON for user {UserId}.", user.Id);
            }
        }

        permissions.AddRange(await _dbContext.BreakGlassRequests.AsNoTracking()
            .TagWith("Identity.Oidc.ResolveBreakGlassPermissions")
            .Where(item => item.SubjectUserId == user.Id && item.Status == "approved" &&
                item.RevokedAt == null && item.ExpiresAt > DateTime.UtcNow)
            .Select(item => item.PermissionCode)
            .ToListAsync(context.CancellationToken));

        var boundaries = await _dbContext.IamPermissionBoundaries.AsNoTracking()
            .TagWith("Identity.Oidc.ResolveUserPermissionBoundaries")
            .Where(item => item.IsActive && item.PrincipalType == AuthorizationConstants.PrincipalTypes.Human && item.PrincipalId == user.Id)
            .ToListAsync(context.CancellationToken);
        foreach (var boundary in boundaries)
        {
            try
            {
                var allowed = (JsonSerializer.Deserialize<string[]>(boundary.AllowedPermissionsJson) ?? [])
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                permissions = permissions.Where(allowed.Contains).ToList();
                if (!string.IsNullOrWhiteSpace(boundary.ResourceConstraintsJson))
                {
                    var constraints = new Claim("authorization_constraints", boundary.ResourceConstraintsJson);
                    constraints.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
                    identity.AddClaim(constraints);
                }
            }
            catch (JsonException)
            {
                _logger.LogError("Denying permissions because boundary JSON is malformed for user {UserId}.", user.Id);
                permissions = [];
            }
        }

        permissions = permissions
            .Where(code => PermissionCatalogRules.IsValid(code, registeredPrefixes))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (configuredSuperAdminIds.Any(id => string.Equals(id, user.Id.ToString(), StringComparison.OrdinalIgnoreCase)))
            permissions = PrivilegedIdentityPermissionBoundary.Filter(permissions).ToList();
        if (permissions.Count > 0)
        {
            var permissionsClaim = new Claim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Permissions, string.Join(",", permissions));
            permissionsClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
            identity.AddClaim(permissionsClaim);
        }

        await IssueOpenShipConsoleGroupsAsync(context, principal, identity, user.Id, context.CancellationToken);

        if (!await TryIssueTenantClaimsAsync(context, identity, user, context.CancellationToken))
            return;
    }

    /// <summary>
    /// The principal carries <c>known_device_id</c> and that device was forgotten, deleted, or
    /// signed out at or after the interactive sign-in (<c>auth_time</c>) the grant came from.
    /// </summary>
    private async Task<bool> IsSignedOutDeviceAsync(ClaimsPrincipal principal, Guid userId, CancellationToken ct)
    {
        if (!Guid.TryParse(principal.FindFirst(KnownDevices.UnfamiliarDevicePolicy.DeviceClaim)?.Value, out var deviceId))
            return false;
        var device = await _dbContext.KnownDevices.AsNoTracking()
            .TagWith("Identity.Oidc.ResolveKnownDevice")
            .Where(item => item.Id == deviceId && item.UserId == userId)
            .Select(item => new { item.RevokedAt, item.SignedOutAt })
            .SingleOrDefaultAsync(ct);
        if (device is null || device.RevokedAt is not null)
            return true;
        if (device.SignedOutAt is not { } signedOutAt)
            return false;
        var signedOutUnix = new DateTimeOffset(DateTime.SpecifyKind(signedOutAt, DateTimeKind.Utc)).ToUnixTimeSeconds();
        return !long.TryParse(principal.FindFirst("auth_time")?.Value, System.Globalization.NumberStyles.Integer,
                   System.Globalization.CultureInfo.InvariantCulture, out var authTime) ||
               authTime <= signedOutUnix;
    }

    /// <summary>
    /// Emits one <c>groups</c> claim per active OpenShip IAM group (and per
    /// active break-glass elevation group), only for the configured console
    /// clients. Any <c>groups</c> claim carried over from the authorization code
    /// or refresh token is discarded first so the token always reflects current
    /// IAM membership (leavers lose roles on the next refresh) and other clients
    /// never learn group membership. Short-lived clients (kubectl) get capped
    /// access tokens, and a token carrying an elevation group never outlives
    /// the grant behind it.
    /// </summary>
    private async Task IssueOpenShipConsoleGroupsAsync(
        OpenIddictServerEvents.HandleTokenRequestContext context,
        ClaimsPrincipal principal,
        ClaimsIdentity identity,
        Guid userId,
        CancellationToken cancellationToken)
    {
        foreach (var existing in identity.FindAll(OpenShipConsoleClaims.Groups).ToArray())
            identity.RemoveClaim(existing);

        var clientId = context.Request.ClientId;
        if (!_consoleOptions.IsConsoleClient(clientId))
            return;

        var access = await _consoleAccess.ResolveAsync(userId, cancellationToken);
        // One JSON array claim, not one claim per group: a single value would
        // otherwise serialize as a bare string, which strict relying parties
        // (Warpgate role mapping) ignore.
        if (access.Groups.Count > 0)
        {
            var groupClaim = new Claim(OpenShipConsoleClaims.Groups,
                JsonSerializer.Serialize(access.Groups), JsonArrayClaimValueType);
            groupClaim.SetDestinations(
                OpenIddictConstants.Destinations.AccessToken,
                OpenIddictConstants.Destinations.IdentityToken);
            identity.AddClaim(groupClaim);
        }

        NormalizeAmrForStrictRelyingParties(identity);

        var lifetime = context.Transaction.Options?.AccessTokenLifetime;
        if (_consoleOptions.IsShortLivedClient(clientId) &&
            (lifetime is null || _consoleOptions.ShortLivedAccessTokenLifetime < lifetime))
            lifetime = _consoleOptions.ShortLivedAccessTokenLifetime;

        if (access.ElevatedUntil is { } elevatedUntil)
        {
            var remaining = elevatedUntil - DateTime.UtcNow;
            if (remaining < TimeSpan.FromSeconds(1))
                remaining = TimeSpan.FromSeconds(1);
            if (lifetime is null || remaining < lifetime)
                lifetime = remaining;
            // The identity token carries the same groups, so it is capped too
            // (never lengthened past the server default).
            var identityLifetime = context.Transaction.Options?.IdentityTokenLifetime;
            if (identityLifetime is null || remaining < identityLifetime)
                principal.SetIdentityTokenLifetime(remaining);
        }

        if (lifetime is not null && lifetime != context.Transaction.Options?.AccessTokenLifetime)
            principal.SetAccessTokenLifetime(lifetime);
    }

    /// <summary>Claim value type that token serializers emit as a JSON array.</summary>
    internal const string JsonArrayClaimValueType = "JSON_ARRAY";

    /// <summary>
    /// OIDC Core requires <c>amr</c> to be a JSON array. IdentityService keeps it a
    /// scalar on purpose for its own apps (see the authorize endpoint), which strict
    /// OIDC libraries reject ("expected a sequence"; Warpgate on 2026-11-25). For the
    /// OpenShip clients only, all amr claims are replaced by ONE array claim sent to
    /// both tokens: OpenIddict refuses to sign when claims of one type have different
    /// destinations, so the access token cannot keep scalars while the identity token
    /// gets an array. Token validation expands the array back into one claim per value.
    /// </summary>
    internal static void NormalizeAmrForStrictRelyingParties(ClaimsIdentity identity)
    {
        var amrType = His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod;
        var existing = identity.FindAll(amrType).ToArray();
        if (existing.Length == 0)
            return;

        var values = existing
            .SelectMany(claim => claim.ValueType == JsonArrayClaimValueType
                ? JsonSerializer.Deserialize<string[]>(claim.Value) ?? []
                : [claim.Value])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        foreach (var claim in existing)
            identity.RemoveClaim(claim);

        var arrayClaim = new Claim(amrType, JsonSerializer.Serialize(values), JsonArrayClaimValueType);
        arrayClaim.SetDestinations(
            OpenIddictConstants.Destinations.AccessToken,
            OpenIddictConstants.Destinations.IdentityToken);
        identity.AddClaim(arrayClaim);
    }

    /// <summary>
    /// Tenant claims are recomputed from the database at the token endpoint. Copies
    /// carried over from the authorization code (access-token destination only) must be
    /// dropped first: OpenIddict refuses to sign when claims of one type have different
    /// destinations ("Conflicting destinations for the claim 'tenant_membership'"), which
    /// made the code exchange fail with 500 for users with a tenant membership.
    /// </summary>
    internal static void RemoveTenantClaims(ClaimsIdentity identity)
    {
        foreach (var type in new[]
                 {
                     HisHopeProtocolConstants.Claims.TenantId,
                     HisHopeProtocolConstants.Claims.TenantMembership,
                     "tenant_memberships",
                 })
        {
            foreach (var claim in identity.FindAll(type).ToArray())
                identity.RemoveClaim(claim);
        }
    }

    private async Task IssueUserMembershipTenantClaimsAsync(
        ClaimsIdentity identity,
        User user,
        CancellationToken cancellationToken)
    {
        var memberships = (await _userManager.GetClaimsAsync(user))
            .Where(claim => claim.Type == His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.TenantMembership)
            .Select(claim => claim.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (memberships.Count == 0)
            return;

        RemoveTenantClaims(identity);
        var primaryTenant = memberships[0];
        var tenantClaim = new Claim(HisHopeProtocolConstants.Claims.TenantId, primaryTenant);
        tenantClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken);
        identity.AddClaim(tenantClaim);

        foreach (var membership in memberships)
        {
            var membershipClaim = new Claim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.TenantMembership, membership);
            membershipClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken);
            identity.AddClaim(membershipClaim);
        }

        if (memberships.Count > 1)
        {
            var membershipsClaim = new Claim("tenant_memberships", string.Join(",", memberships));
            membershipsClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken);
            identity.AddClaim(membershipsClaim);
        }
    }

    private async Task<bool> TryIssueTenantClaimsAsync(
        OpenIddictServerEvents.HandleTokenRequestContext context,
        ClaimsIdentity identity,
        User user,
        CancellationToken cancellationToken)
    {
        var clientId = context.Request.ClientId;
        if (!_tenantRegistry.IsEnabled)
        {
            if (!_tenantRegistry.IsConglomerateClient(clientId))
                await IssueUserMembershipTenantClaimsAsync(identity, user, cancellationToken);
            return true;
        }

        if (!_tenantRegistry.IsConglomerateClient(clientId))
        {
            await IssueUserMembershipTenantClaimsAsync(identity, user, cancellationToken);
            return true;
        }

        var clientTenant = _tenantRegistry.GetClientTenant(clientId);
        if (string.IsNullOrWhiteSpace(clientTenant))
        {
            _logger.LogWarning("Conglomerate client {ClientId} is missing a tenant binding.", clientId);
            context.Reject(OpenIddictConstants.Errors.InvalidClient, "The OAuth client is not bound to a tenant.", null);
            return false;
        }

        var memberships = (await _userManager.GetClaimsAsync(user))
            .Where(claim => claim.Type == His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.TenantMembership)
            .Select(claim => claim.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!memberships.Any(tenant => string.Equals(tenant, clientTenant, StringComparison.OrdinalIgnoreCase)))
        {
            _logger.LogWarning(
                "User {UserId} is not a member of tenant {TenantKey} required by client {ClientId}.",
                user.Id,
                clientTenant,
                clientId);
            context.Reject(
                OpenIddictConstants.Errors.InvalidGrant,
                "The user is not authorized for this tenant.",
                null);
            return false;
        }

        RemoveTenantClaims(identity);
        var tenantClaim = new Claim(HisHopeProtocolConstants.Claims.TenantId, clientTenant);
        tenantClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken);
        identity.AddClaim(tenantClaim);

        var tenantMembershipClaim = new Claim(
            His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.TenantMembership,
            clientTenant);
        tenantMembershipClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken);
        identity.AddClaim(tenantMembershipClaim);

        IssuePortalClaims(identity, clientId, clientTenant);

        if (memberships.Count > 1)
        {
            var membershipsClaim = new Claim("tenant_memberships", string.Join(",", memberships));
            membershipsClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken);
            identity.AddClaim(membershipsClaim);
        }

        return true;
    }

    private void IssuePortalClaims(ClaimsIdentity identity, string? clientId, string clientTenant)
    {
        var portalClass = _tenantRegistry.GetPortalClass(clientId);
        var tenantClass = _tenantRegistry.GetTenantClass(clientTenant);

        var portalClaim = new Claim(ConglomerateConstants.ClaimPortalClass, portalClass);
        portalClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
        identity.AddClaim(portalClaim);

        var tenantClassClaim = new Claim(ConglomerateConstants.ClaimTenantClass, tenantClass);
        tenantClassClaim.SetDestinations(OpenIddictConstants.Destinations.AccessToken);
        identity.AddClaim(tenantClassClaim);
    }
}
