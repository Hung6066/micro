import { HttpClient, HttpParams } from "@angular/common/http";
import { Injectable, inject } from "@angular/core";
import { Observable } from "rxjs";
import { environment } from "../../../environments/environment";

export type ZeroTrustStatus = "green" | "amber" | "red";
export type ZeroTrustPillar = "identity" | "devices" | "governance" | "observability";
export type ZeroTrustUnit = "%" | "count" | "bool";
export const ZERO_TRUST_PILLARS: readonly ZeroTrustPillar[] = ["identity", "devices", "governance", "observability"];

/** One scorecard metric. New keys are added server-side over time; render what is returned. */
export interface ZeroTrustMetric {
  key: string;
  label: string;
  pillar: ZeroTrustPillar;
  value: number;
  unit: ZeroTrustUnit;
  target: number;
  status: ZeroTrustStatus;
  detail: string | null;
}

/** IdentityService /admin/iam/zero-trust/scorecard. */
export interface ZeroTrustScorecard {
  generatedAt: string;
  overall: ZeroTrustStatus;
  metrics: ZeroTrustMetric[];
}

export interface AccessReviewDecision {
  status: string;
  decidedAt: string | null;
  dueAt: string | null;
}

export interface AccessReviewPrivilegedAccount {
  userId: string;
  email: string;
  isSuperAdmin: boolean;
  groups: string[];
  passkeys: number;
  hasTotp: boolean;
  lastLoginAt: string | null;
  reviewsThisQuarter: AccessReviewDecision[];
}

export interface AccessReviewAgentRootDevice {
  id: string;
  name: string;
  clientId: string;
  isActive: boolean;
  addedByEmail: string | null;
  addedAt: string | null;
  lastFetchedAt: string | null;
}

export interface AccessReviewWorkloadRole {
  id: string;
  key: string;
  audience: string;
}

export interface AccessReviewAgentRootGrant {
  id: string;
  requestedByEmail: string | null;
  approvedByEmail: string | null;
  validBefore: string;
}

export interface AccessReviewBreakGlass {
  id: string;
  subjectUserId: string;
  permissionCode: string;
  expiresAt: string;
}

/** IdentityService /admin/iam/zero-trust/access-review-inventory. */
export interface AccessReviewInventory {
  generatedAt: string;
  /** e.g. "2026-Q4" */
  quarter: string;
  privilegedAccounts: AccessReviewPrivilegedAccount[];
  agentRootDevices: AccessReviewAgentRootDevice[];
  workloadRoles: AccessReviewWorkloadRole[];
  liveAgentRootGrants: AccessReviewAgentRootGrant[];
  liveBreakGlass: AccessReviewBreakGlass[];
}

export type OperatorDevicePostureStatus = "pass" | "warn" | "fail";

/** One enrolled operator device (IdentityService /admin/iam/zero-trust/devices). */
export interface OperatorDevice {
  id: string;
  ownerUserId: string;
  ownerEmail: string | null;
  name: string;
  platform: string;
  fingerprint: string;
  enrolledAt: string;
  isEnabled: boolean;
  disabledAt: string | null;
  lastReportAt: string | null;
  /** null until the device has sent a report. */
  postureStatus: OperatorDevicePostureStatus | null;
  postureReasons: string[];
  freshPass: boolean;
  osVersion: string | null;
  /** yyyy-MM-dd */
  lastPatchDate: string | null;
  diskEncryption: boolean | null;
  screenLock: boolean | null;
  firewall: boolean | null;
}

/** The list is wrapped with the server's posture mode and report freshness window. */
export interface OperatorDeviceList {
  mode: string;
  maxReportAgeMinutes: number;
  items: OperatorDevice[];
}

export interface AccessReviewSignOff {
  id: string;
  quarter: string;
  signedBy: string;
  signedByEmail: string;
  signedAt: string;
  digest: string;
  /** False when the minutes changed after this sign-off. */
  matchesCurrent: boolean;
}

/** IdentityService /admin/iam/zero-trust/access-review-minutes. */
export interface AccessReviewMinutes {
  quarter: string;
  quarterStart: string;
  quarterEnd: string;
  generatedAt: string;
  digestAlgorithm: string;
  /** SHA-256 hex over the UTF-8 bytes of canonicalJson. */
  digest: string;
  canonicalJson: string;
  content: unknown;
  signOffs: AccessReviewSignOff[];
}

/** The errorCode of an IdentityService problem response, if any. */
export function zeroTrustErrorCode(error: { error?: unknown } | null | undefined): string | undefined {
  return (error?.error as { errorCode?: string } | null | undefined)?.errorCode;
}

/** True for the fresh-MFA refusals (403 step_up_required / passkey_step_up_required). */
export function isStepUpError(code: string | undefined): boolean {
  return code === "step_up_required" || code === "passkey_step_up_required";
}

@Injectable({ providedIn: "root" })
export class ZeroTrustApiService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = `${environment.adminApiUrl}/iam/zero-trust`;

  /** Super-admin only; 403 for anyone else. */
  getScorecard(): Observable<ZeroTrustScorecard> {
    return this.http.get<ZeroTrustScorecard>(`${this.baseUrl}/scorecard`);
  }

  /** Super-admin only; 403 for anyone else. */
  getAccessReviewInventory(): Observable<AccessReviewInventory> {
    return this.http.get<AccessReviewInventory>(`${this.baseUrl}/access-review-inventory`);
  }

  /** Super-admin only; at most 500 devices, enabled first. */
  getDevices(): Observable<OperatorDeviceList> {
    return this.http.get<OperatorDeviceList>(`${this.baseUrl}/devices`);
  }

  /** Needs a fresh MFA (403 step_up_required or passkey_step_up_required otherwise). */
  disableDevice(id: string): Observable<OperatorDevice> {
    return this.http.post<OperatorDevice>(`${this.baseUrl}/devices/${encodeURIComponent(id)}/disable`, null);
  }

  /** Needs a fresh MFA (403 step_up_required or passkey_step_up_required otherwise). */
  enableDevice(id: string): Observable<OperatorDevice> {
    return this.http.post<OperatorDevice>(`${this.baseUrl}/devices/${encodeURIComponent(id)}/enable`, null);
  }

  /** Minutes of a quarter ("2026-Q4"); the server's current quarter when omitted. */
  getAccessReviewMinutes(quarter?: string): Observable<AccessReviewMinutes> {
    const params = quarter ? new HttpParams().set("quarter", quarter) : undefined;
    return this.http.get<AccessReviewMinutes>(`${this.baseUrl}/access-review-minutes`, { params });
  }

  /**
   * Signs the minutes whose digest the reviewer saw. Fresh MFA required; 409 minutes_changed when
   * the digest is stale, 409 already_signed_off for a repeat by the same person.
   */
  signOffAccessReviewMinutes(quarter: string, digest: string): Observable<AccessReviewSignOff> {
    return this.http.post<AccessReviewSignOff>(`${this.baseUrl}/access-review-minutes/sign-off`, { quarter, digest });
  }
}
