/** Canonical admin IAM control-plane contracts. Keep aligned with IdentityApiRoutes.AdminIam. */
export interface IamScope { id: string; key: string; displayName: string; kind: string; parentId?: string | null; isActive: boolean; }
export interface IamOverview { schemaVersion: string; evaluatedAt: string; scopes: number; services: number; publishedPermissionSets: number; activeAssignments: number; groups: number; workloadRoles: number; pendingAccessRequests: number; pendingAccessReviews: number; pendingBreakGlass: number; auditEventsLast24Hours: number; }
export interface IamApiAudience { id: string; key: string; displayName: string; audience: string; scopeId: string; isActive: boolean; maxSessionSeconds: number; lifecycleStatus: string; }
export interface IamApiAudiencesResponse { schemaVersion: string; evaluatedAt: string; audiences: IamApiAudience[]; }
export interface IamTrustedIssuer { key: string; displayName: string; issuer: string; protocol: string; configured: boolean; active: boolean; }
export interface IamTrustedIssuersResponse { schemaVersion: string; evaluatedAt: string; issuers: IamTrustedIssuer[]; }
export interface IamServiceDefinition { id: string; key: string; displayName: string; permissionPrefix: string; owner: string; isActive: boolean; }
export interface IamPermissionSet { id: string; key: string; displayName: string; scopeId: string; permissionsJson: string; version: number; lifecycleStatus: string; publishedAt?: string; }
export interface IamAssignment { id: string; permissionSetId: string; principalId: string; principalType: string; scopeId: string; status: string; expiresAt?: string; createdAt: string; }
export interface IamWorkloadRole { id: string; key: string; displayName: string; scopeId: string; audience: string; trustPolicyJson: string; permissionsJson: string; maxSessionSeconds: number; }
export interface IamServicePrincipal { id: string; key: string; displayName: string; principalType: string; audience: string; scopeId: string; isActive: boolean; lifecycleStatus?: string; }
export interface IamWorkloadSession { sessionId: string; clientId: string; workloadRoleId: string; issuedAt: string; expiresAt: string; }
export interface IamWorkloadSessionResponse { id: string; audience: string; sessions: IamWorkloadSession[]; }
export interface IamPermissionBoundary { id: string; principalId: string; principalType: string; scopeId: string; allowedPermissionsJson: string; resourceConstraintsJson: string; isActive: boolean; }
export interface IamResourcePolicy { id: string; scopeId: string; serviceKey: string; resourcePattern: string; statementsJson: string; lifecycleStatus: string; version: number; publishedAt?: string; }
export interface IamGroup { id: string; key: string; displayName: string; scopeId: string; isActive: boolean; }
export interface IamGroupMember { userId: string; email: string; displayName: string | null; createdAt: string; createdBy: string | null; }
export interface IamAccessAnalyzerResult { schemaVersion: string; analyzedAt: string; findingCount: number; findings: Array<{ resourceType: string; resourceId: string; severity: string; code: string; message: string }>; }
export interface IamNewAccessDiffResult { schemaVersion: string; added: string[]; removed: string[]; unchanged: string[]; evaluatedAt: string; }
export interface IamUnusedPermissionsResult { schemaVersion: string; unusedPermissions: string[]; count: number; evaluatedAt: string; }
/** One grant of an effective permission (GET .../analyzer/effective-access/{id}). */
export interface IamEffectivePermissionSource { kind: "role" | "permission-set" | "break-glass" | string; id: string; name: string; viaGroupId?: string | null; viaGroupName?: string | null; expiresAt?: string | null; }
export interface IamEffectivePermissionGrant { code: string; sources: IamEffectivePermissionSource[]; }
/** reason: boundary | malformed-boundary | catalog | privileged-identity-boundary. */
export interface IamEffectivePermissionRemoval { reason: string; boundaryId?: string | null; }
export interface IamRemovedPermission { code: string; sources: IamEffectivePermissionSource[]; removedBy: IamEffectivePermissionRemoval; }
/** permissions is exactly what the principal's access token carries; grants/removed explain it. */
export interface IamEffectiveAccessResult { schemaVersion: string; principalId: string; principalType?: string; permissions: string[]; roles?: string[]; grants?: IamEffectivePermissionGrant[]; removed?: IamRemovedPermission[]; boundaryIds?: string[]; evaluatedAt: string; }
export interface IamPolicySimulationResult { schemaVersion: string; userId: string; permissionCode: string; allowed: boolean; decision?: "granted" | "removed" | "not-granted" | "user-inactive" | string; sources?: IamEffectivePermissionSource[]; removedBy?: IamEffectivePermissionRemoval[]; evaluatedAt: string; }
