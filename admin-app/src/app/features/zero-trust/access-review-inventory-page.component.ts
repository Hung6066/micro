import { ChangeDetectionStrategy, ChangeDetectorRef, Component, DestroyRef, OnInit, inject } from "@angular/core";
import { CommonModule, DOCUMENT } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import {
  HisHopeDataTableCellDirective,
  HisHopeDataTableColumn,
  HisHopeDataTableComponent,
} from "@his-hope/frontend-foundation/ui/data-table";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import {
  AccessReviewInventory,
  AccessReviewPrivilegedAccount,
  ZeroTrustApiService,
} from "../../core/services/zero-trust-api.service";
import { AccessReviewMinutesSectionComponent } from "./access-review-minutes-section.component";

export type AccessReviewState = "certified" | "pending" | "none";

/** Review state of one account this quarter: any certified review wins, then any open one. */
export function accessReviewState(account: AccessReviewPrivilegedAccount): AccessReviewState {
  const statuses = (account.reviewsThisQuarter ?? []).map((review) => review.status);
  if (statuses.includes("certified")) return "certified";
  if (statuses.some((status) => status === "pending" || status === "overdue")) return "pending";
  return "none";
}

/** Why a privileged account needs attention; empty when it does not. */
export function accessReviewFlags(account: AccessReviewPrivilegedAccount): Array<"noPasskey" | "notCertified"> {
  const flags: Array<"noPasskey" | "notCertified"> = [];
  if (!account.passkeys) flags.push("noPasskey");
  if (accessReviewState(account) !== "certified") flags.push("notCertified");
  return flags;
}

/**
 * IAM → Quarterly access review (super-admin only, server-enforced): the inventory a reviewer
 * certifies each quarter. Read-only; the raw response can be saved as JSON evidence.
 */
@Component({
  selector: "app-access-review-inventory-page",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    CommonModule,
    HisHopeActionButtonComponent,
    HisHopeDataTableCellDirective,
    HisHopeDataTableComponent,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeStateComponent,
    HisHopeTranslatePipe,
    AccessReviewMinutesSectionComponent,
  ],
  template: `
    <hh-page-layout>
      <hh-page-header
        hhPageHeader
        [title]="'admin.accessReviewInventory' | hhTranslate: 'Quarterly access review'"
        [subtitle]="
          'admin.accessReviewInventorySubtitle'
            | hhTranslate: 'Privileged accounts, agent root devices, workload roles and live elevated access to review this quarter.'
        "
      >
        <hh-action-button
          [disabled]="!inventory"
          (pressed)="download()"
          kind="secondary"
          icon="download"
          [label]="'admin.accessReviewDownloadJson' | hhTranslate: 'Download JSON'"
        />
        <hh-action-button
          [disabled]="loading"
          (pressed)="reload()"
          kind="secondary"
          icon="refresh"
          [label]="'admin.refresh' | hhTranslate: 'Refresh'"
        />
      </hh-page-header>

      @if (inventory; as inv) {
        <p class="summary" aria-live="polite">
          <strong>{{ "admin.accessReviewQuarter" | hhTranslate: "Quarter" }} {{ inv.quarter }}</strong>
          <span class="muted">{{ "admin.generatedAt" | hhTranslate: "Generated at" }} {{ inv.generatedAt | date: "yyyy-MM-dd HH:mm:ss" }}</span>
          @if (flaggedCount) {
            <span class="flag">⚠ {{ "admin.accessReviewFlaggedCount" | hhTranslate: "Accounts needing attention:" }} {{ flaggedCount }}</span>
          }
        </p>
      }

      @if (loading && !inventory) {
        <hh-state kind="loading" [message]="'admin.accessReviewLoading' | hhTranslate: 'Loading the access review inventory...'" />
      } @else if (forbidden) {
        <hh-state
          kind="forbidden"
          [message]="'admin.forbiddenTitle' | hhTranslate: 'Access denied'"
          [detail]="'admin.forbiddenSubtitle' | hhTranslate: 'Your account does not have the required permission.'"
        />
      } @else if (message) {
        <hh-state kind="error" [message]="message">
          <hh-action-button (pressed)="reload()" kind="secondary" icon="refresh" [label]="'common.retry' | hhTranslate: 'Retry'" />
        </hh-state>
      } @else if (inventory) {
        <section aria-labelledby="ar-privileged">
          <h2 id="ar-privileged">{{ "admin.accessReviewPrivilegedAccounts" | hhTranslate: "Privileged accounts" }}</h2>
          <hh-data-table
            [label]="'admin.accessReviewPrivilegedAccounts' | hhTranslate: 'Privileged accounts'"
            [columns]="accountColumns"
            [rows]="accountRows"
            [pageSize]="50"
            [urlSync]="false"
            [empty]="!accountRows.length"
          >
            <ng-template hhDataTableCell="attention" let-row>
              @if (row["flagged"]) {
                <span class="flag"><span aria-hidden="true">⚠</span> {{ row["flagText"] }}</span>
              } @else {
                <span class="ok"><span aria-hidden="true">✓</span> {{ "admin.accessReviewOk" | hhTranslate: "OK" }}</span>
              }
            </ng-template>
          </hh-data-table>
        </section>

        <section aria-labelledby="ar-devices">
          <h2 id="ar-devices">{{ "admin.accessReviewAgentRootDevices" | hhTranslate: "Agent root devices" }}</h2>
          <hh-data-table
            [label]="'admin.accessReviewAgentRootDevices' | hhTranslate: 'Agent root devices'"
            [columns]="deviceColumns"
            [rows]="deviceRows"
            [urlSync]="false"
            [empty]="!deviceRows.length"
          />
        </section>

        <section aria-labelledby="ar-workload">
          <h2 id="ar-workload">{{ "admin.accessReviewWorkloadRoles" | hhTranslate: "Workload roles" }}</h2>
          <hh-data-table
            [label]="'admin.accessReviewWorkloadRoles' | hhTranslate: 'Workload roles'"
            [columns]="workloadColumns"
            [rows]="workloadRows"
            [urlSync]="false"
            [empty]="!workloadRows.length"
          />
        </section>

        <section aria-labelledby="ar-grants">
          <h2 id="ar-grants">{{ "admin.accessReviewLiveAgentRootGrants" | hhTranslate: "Live agent root grants" }}</h2>
          <hh-data-table
            [label]="'admin.accessReviewLiveAgentRootGrants' | hhTranslate: 'Live agent root grants'"
            [columns]="grantColumns"
            [rows]="grantRows"
            [urlSync]="false"
            [empty]="!grantRows.length"
          />
        </section>

        <section aria-labelledby="ar-break-glass">
          <h2 id="ar-break-glass">{{ "admin.accessReviewLiveBreakGlass" | hhTranslate: "Live break-glass permissions" }}</h2>
          <hh-data-table
            [label]="'admin.accessReviewLiveBreakGlass' | hhTranslate: 'Live break-glass permissions'"
            [columns]="breakGlassColumns"
            [rows]="breakGlassRows"
            [urlSync]="false"
            [empty]="!breakGlassRows.length"
          />
        </section>
      }

      @if (!forbidden) {
        <app-access-review-minutes-section />
      }
    </hh-page-layout>
  `,
  styles: [
    `
      :host { display: block; }
      .summary { display: flex; flex-wrap: wrap; gap: var(--space-md); align-items: center; margin: var(--space-md) 0; }
      .muted { color: var(--text-secondary); font-size: var(--font-size-caption); }
      section { margin: var(--space-md) 0; }
      h2 { margin: 0 0 var(--space-sm); font-size: var(--font-size-title, 1.125rem); font-weight: var(--font-weight-semibold); }
      .flag { color: var(--color-danger); font-weight: var(--font-weight-semibold); }
      .ok { color: var(--text-secondary); }
    `,
  ],
})
export class AccessReviewInventoryPageComponent implements OnInit {
  private readonly api = inject(ZeroTrustApiService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);
  private readonly document = inject(DOCUMENT);

  loading = false;
  forbidden = false;
  message = "";
  inventory: AccessReviewInventory | null = null;
  flaggedCount = 0;
  accountRows: Record<string, unknown>[] = [];
  deviceRows: Record<string, unknown>[] = [];
  workloadRows: Record<string, unknown>[] = [];
  grantRows: Record<string, unknown>[] = [];
  breakGlassRows: Record<string, unknown>[] = [];

  private buildAccountRows(): Record<string, unknown>[] {
    return (this.inventory?.privilegedAccounts ?? []).map((account) => {
      const flags = accessReviewFlags(account);
      return {
        id: account.userId,
        email: account.email,
        superAdmin: this.yesNo(account.isSuperAdmin),
        groups: (account.groups ?? []).join(", ") || "-",
        passkeys: account.passkeys,
        totp: this.yesNo(account.hasTotp),
        lastLoginAt: account.lastLoginAt,
        reviewStatus: this.reviewStatusLabel(accessReviewState(account)),
        flagged: flags.length > 0,
        flagText: flags.map((flag) => this.flagLabel(flag)).join("; "),
      };
    });
  }

  private buildDeviceRows(): Record<string, unknown>[] {
    return (this.inventory?.agentRootDevices ?? []).map((device) => ({ ...device, active: this.yesNo(device.isActive) }));
  }

  private buildWorkloadRows(): Record<string, unknown>[] {
    return (this.inventory?.workloadRoles ?? []).map((role) => ({ ...role }));
  }

  private buildGrantRows(): Record<string, unknown>[] {
    return (this.inventory?.liveAgentRootGrants ?? []).map((grant) => ({ ...grant }));
  }

  private buildBreakGlassRows(): Record<string, unknown>[] {
    return (this.inventory?.liveBreakGlass ?? []).map((item) => ({ ...item }));
  }

  get accountColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "attention", label: this.i18n.t("admin.accessReviewAttention", "Attention"), sortable: false, hideable: false },
      { key: "email", label: this.i18n.t("admin.email", "Email") },
      { key: "superAdmin", label: this.i18n.t("admin.accessReviewSuperAdmin", "Super admin") },
      { key: "groups", label: this.i18n.t("admin.groups", "Groups") },
      { key: "passkeys", label: this.i18n.t("admin.accessReviewPasskeys", "Passkeys"), format: "number", align: "end" },
      { key: "totp", label: this.i18n.t("admin.accessReviewTotp", "TOTP") },
      { key: "lastLoginAt", label: this.i18n.t("admin.lastLogin", "Last login"), format: "dateTime" },
      { key: "reviewStatus", label: this.i18n.t("admin.accessReviewStatusThisQuarter", "Review this quarter") },
    ];
  }

  get deviceColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "name", label: this.i18n.t("admin.name", "Name") },
      { key: "clientId", label: this.i18n.t("admin.clientId", "Client ID") },
      { key: "active", label: this.i18n.t("admin.active", "Active") },
      { key: "addedByEmail", label: this.i18n.t("admin.accessReviewAddedBy", "Added by") },
      { key: "addedAt", label: this.i18n.t("admin.accessReviewAddedAt", "Added"), format: "dateTime" },
      { key: "lastFetchedAt", label: this.i18n.t("admin.accessReviewLastFetched", "Last certificate fetch"), format: "dateTime" },
    ];
  }

  get workloadColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "key", label: this.i18n.t("admin.accessReviewRoleKey", "Role key") },
      { key: "audience", label: this.i18n.t("admin.accessReviewAudience", "Audience") },
    ];
  }

  get grantColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "requestedByEmail", label: this.i18n.t("admin.requestedBy", "Requested by") },
      { key: "approvedByEmail", label: this.i18n.t("admin.approvedBy", "Approved by") },
      { key: "validBefore", label: this.i18n.t("admin.accessReviewValidUntil", "Valid until"), format: "dateTime" },
    ];
  }

  get breakGlassColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "subjectUserId", label: this.i18n.t("admin.accessReviewSubjectUser", "User ID") },
      { key: "permissionCode", label: this.i18n.t("admin.permission", "Permission") },
      { key: "expiresAt", label: this.i18n.t("admin.expires", "Expires"), format: "dateTime" },
    ];
  }

  ngOnInit(): void {
    this.reload();
  }

  reload(): void {
    if (this.loading) return;
    this.loading = true;
    this.cdr.markForCheck();
    this.api
      .getAccessReviewInventory()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (inventory) => {
          this.setInventory(inventory);
          this.forbidden = false;
          this.message = "";
          this.loading = false;
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => {
          this.forbidden = error.status === 401 || error.status === 403;
          this.message = this.forbidden
            ? ""
            : this.i18n.t("admin.accessReviewLoadFailed", "Unable to load the access review inventory (HTTP {{status}}).", {
                status: error.status || "network",
              });
          if (this.forbidden) this.setInventory(null);
          this.loading = false;
          this.cdr.markForCheck();
        },
      });
  }

  private setInventory(inventory: AccessReviewInventory | null): void {
    this.inventory = inventory;
    this.accountRows = this.buildAccountRows();
    this.deviceRows = this.buildDeviceRows();
    this.workloadRows = this.buildWorkloadRows();
    this.grantRows = this.buildGrantRows();
    this.breakGlassRows = this.buildBreakGlassRows();
    this.flaggedCount = this.accountRows.filter((row) => row["flagged"]).length;
  }

  /** File name and content of the JSON evidence file, built from the loaded response as is. */
  downloadFile(): { fileName: string; content: string } | null {
    if (!this.inventory) return null;
    return {
      fileName: `access-review-${this.inventory.quarter}.json`,
      content: JSON.stringify(this.inventory, null, 2),
    };
  }

  download(): void {
    const file = this.downloadFile();
    if (!file) return;
    const url = URL.createObjectURL(new Blob([file.content], { type: "application/json" }));
    const anchor = this.document.createElement("a");
    anchor.href = url;
    anchor.download = file.fileName;
    anchor.click();
    URL.revokeObjectURL(url);
  }

  private yesNo(value: boolean): string {
    return value ? this.i18n.t("common.yes", "Yes") : this.i18n.t("common.no", "No");
  }

  private reviewStatusLabel(state: AccessReviewState): string {
    if (state === "certified") return this.i18n.t("admin.accessReviewState.certified", "Certified");
    if (state === "pending") return this.i18n.t("admin.accessReviewState.pending", "Pending");
    return this.i18n.t("admin.accessReviewState.none", "None");
  }

  private flagLabel(flag: "noPasskey" | "notCertified"): string {
    return flag === "noPasskey"
      ? this.i18n.t("admin.accessReviewFlag.noPasskey", "No passkey")
      : this.i18n.t("admin.accessReviewFlag.notCertified", "Not certified this quarter");
  }
}
