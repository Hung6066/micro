import { ChangeDetectionStrategy, ChangeDetectorRef, Component, DestroyRef, OnInit, inject } from "@angular/core";
import { CommonModule } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import {
  HisHopeActionButtonComponent,
  HisHopeAlertComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
  HisHopeToastService,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeConfirmDialogComponent } from "@his-hope/frontend-foundation/ui/dialogs";
import {
  HisHopeDataTableCellDirective,
  HisHopeDataTableColumn,
  HisHopeDataTableComponent,
} from "@his-hope/frontend-foundation/ui/data-table";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { AdminConfirmState } from "../../core/services/admin-confirm-state";
import {
  OperatorDevice,
  OperatorDeviceList,
  ZeroTrustApiService,
  isStepUpError,
  zeroTrustErrorCode,
} from "../../core/services/zero-trust-api.service";

/** A device that has not reported for this long is flagged as not reporting. */
export const OPERATOR_DEVICE_SILENT_DAYS = 7;

/** True when the device never reported or its last report is older than the silent window. */
export function isDeviceNotReporting(device: OperatorDevice, now: Date = new Date()): boolean {
  if (!device.lastReportAt) return true;
  const last = new Date(device.lastReportAt).getTime();
  if (Number.isNaN(last)) return true;
  return now.getTime() - last > OPERATOR_DEVICE_SILENT_DAYS * 86_400_000;
}

/**
 * IAM → Operator devices (Zero Trust 2.3, super-admin only, server-enforced): every enrolled
 * operator device with its last signed posture report. Disable / enable needs a fresh MFA.
 */
@Component({
  selector: "app-operator-devices-page",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    CommonModule,
    HisHopeActionButtonComponent,
    HisHopeAlertComponent,
    HisHopeConfirmDialogComponent,
    HisHopeDataTableCellDirective,
    HisHopeDataTableComponent,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeStateComponent,
    HisHopeTranslatePipe,
  ],
  template: `
    <hh-page-layout>
      <hh-page-header
        hhPageHeader
        [title]="'admin.operatorDevices' | hhTranslate: 'Operator devices'"
        [subtitle]="
          'admin.operatorDevicesSubtitle'
            | hhTranslate: 'Enrolled operator devices and their last signed posture report. Disable a lost or non-compliant device.'
        "
      >
        <hh-action-button
          [disabled]="loading"
          (pressed)="reload()"
          kind="secondary"
          icon="refresh"
          [label]="'admin.refresh' | hhTranslate: 'Refresh'"
        />
      </hh-page-header>

      @if (list; as data) {
        <p class="summary" aria-live="polite">
          <span>{{ "admin.operatorDevicesMode" | hhTranslate: "Posture mode" }}: <strong>{{ data.mode }}</strong></span>
          <span class="muted">{{ "admin.operatorDevicesMaxAge" | hhTranslate: "Report counts as fresh for (minutes)" }}: {{ data.maxReportAgeMinutes }}</span>
          @if (notReportingCount) {
            <span class="flag"><span aria-hidden="true">⚠</span> {{ "admin.operatorDevicesNotReportingCount" | hhTranslate: "Not reporting:" }} {{ notReportingCount }}</span>
          }
        </p>
      }

      @if (actionMessage) {
        <hh-alert tone="error" icon="error" [title]="actionMessage" />
      }

      @if (loading && !list) {
        <hh-state kind="loading" [message]="'admin.operatorDevicesLoading' | hhTranslate: 'Loading operator devices...'" />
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
      } @else if (list) {
        <hh-data-table
          [label]="'admin.operatorDevices' | hhTranslate: 'Operator devices'"
          [columns]="columns"
          [rows]="rows"
          [pageSize]="50"
          [urlSync]="false"
          [loading]="loading"
          [empty]="!rows.length"
          [emptyMessage]="'admin.operatorDevicesEmpty' | hhTranslate: 'No operator devices are enrolled.'"
        >
          <ng-template hhDataTableCell="posture" let-row>
            <span [class]="'posture posture-' + row['postureStatus']">
              <span aria-hidden="true">{{ row["postureIcon"] }}</span> {{ row["postureLabel"] }}
            </span>
          </ng-template>
          <ng-template hhDataTableCell="lastReportAt" let-row>
            <span>{{ row["lastReportText"] }}</span>
            @if (row["notReporting"]) {
              <span class="flag"><span aria-hidden="true">⚠</span> {{ "admin.operatorDevicesNotReporting" | hhTranslate: "Not reporting" }}</span>
            }
          </ng-template>
          <ng-template hhDataTableCell="actions" let-row>
            @if (row["isEnabled"]) {
              <hh-action-button
                kind="danger"
                icon="block"
                [disabled]="busy"
                [label]="'admin.disable' | hhTranslate: 'Disable'"
                (pressed)="askDisable(row)"
              />
            } @else {
              <hh-action-button
                kind="secondary"
                icon="check_circle"
                [disabled]="busy"
                [label]="'admin.enable' | hhTranslate: 'Enable'"
                (pressed)="askEnable(row)"
              />
            }
          </ng-template>
        </hh-data-table>
      }

      <hh-confirm-dialog
        [open]="confirm.open"
        [title]="confirm.title"
        [message]="confirm.message"
        [confirmLabel]="confirm.confirmLabel"
        (confirmed)="confirm.confirm()"
        (cancelled)="confirm.cancel()"
      />
    </hh-page-layout>
  `,
  styles: [
    `
      :host { display: block; }
      .summary { display: flex; flex-wrap: wrap; gap: var(--space-md); align-items: center; margin: var(--space-md) 0; }
      .muted { color: var(--text-secondary); font-size: var(--font-size-caption); }
      .flag { display: inline-block; margin-left: var(--space-xs); color: var(--color-danger); font-weight: var(--font-weight-semibold); }
      .posture { font-weight: var(--font-weight-semibold); white-space: nowrap; }
      .posture-pass { color: var(--color-success); }
      .posture-warn { color: var(--color-warning); }
      .posture-fail { color: var(--color-danger); }
      .posture-none { color: var(--text-secondary); }
    `,
  ],
})
export class OperatorDevicesPageComponent implements OnInit {
  private readonly api = inject(ZeroTrustApiService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly toast = inject(HisHopeToastService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);

  readonly confirm = new AdminConfirmState();
  loading = false;
  busy = false;
  forbidden = false;
  message = "";
  actionMessage = "";
  list: OperatorDeviceList | null = null;
  rows: Record<string, unknown>[] = [];
  notReportingCount = 0;

  get columns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "owner", label: this.i18n.t("admin.operatorDevicesOwner", "Owner") },
      { key: "name", label: this.i18n.t("admin.name", "Name") },
      { key: "platform", label: this.i18n.t("admin.operatorDevicesPlatform", "Platform") },
      { key: "enabled", label: this.i18n.t("admin.operatorDevicesEnabled", "Enabled") },
      { key: "posture", label: this.i18n.t("admin.operatorDevicesPosture", "Posture") },
      { key: "reasons", label: this.i18n.t("admin.operatorDevicesReasons", "Reasons") },
      { key: "lastReportAt", label: this.i18n.t("admin.operatorDevicesLastReport", "Last report"), format: "dateTime" },
      { key: "osVersion", label: this.i18n.t("admin.operatorDevicesOsVersion", "OS version") },
      { key: "lastPatchDate", label: this.i18n.t("admin.operatorDevicesPatchDate", "Patch date"), format: "date" },
      { key: "diskEncryption", label: this.i18n.t("admin.operatorDevicesDiskEncryption", "Disk encryption") },
      { key: "screenLock", label: this.i18n.t("admin.operatorDevicesScreenLock", "Screen lock") },
      { key: "firewall", label: this.i18n.t("admin.operatorDevicesFirewall", "Firewall") },
      { key: "actions", label: this.i18n.t("admin.actions", "Actions"), sortable: false, hideable: false },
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
      .getDevices()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (list) => {
          this.setList(list);
          this.forbidden = false;
          this.message = "";
          this.loading = false;
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => {
          this.forbidden = error.status === 401 || error.status === 403;
          this.message = this.forbidden
            ? ""
            : this.i18n.t("admin.operatorDevicesLoadFailed", "Unable to load operator devices (HTTP {{status}}).", {
                status: error.status || "network",
              });
          if (this.forbidden) this.setList(null);
          this.loading = false;
          this.cdr.markForCheck();
        },
      });
  }

  askDisable(row: Record<string, unknown>): void {
    const name = String(row["name"] ?? "");
    this.confirm.ask(
      this.i18n.t(
        "admin.operatorDevicesDisableConfirm",
        "Disable '{{name}}' of {{owner}}? Its posture reports will be refused and it stops counting as a passing device.",
        { name, owner: String(row["owner"] ?? "") },
      ),
      () => this.setEnabled(String(row["id"] ?? ""), false, name),
      { title: this.i18n.t("admin.operatorDevicesDisableTitle", "Disable device"), confirmLabel: this.i18n.t("admin.disable", "Disable") },
    );
    this.cdr.markForCheck();
  }

  askEnable(row: Record<string, unknown>): void {
    const name = String(row["name"] ?? "");
    this.confirm.ask(
      this.i18n.t("admin.operatorDevicesEnableConfirm", "Re-enable '{{name}}' of {{owner}}?", {
        name,
        owner: String(row["owner"] ?? ""),
      }),
      () => this.setEnabled(String(row["id"] ?? ""), true, name),
      { title: this.i18n.t("admin.operatorDevicesEnableTitle", "Enable device"), confirmLabel: this.i18n.t("admin.enable", "Enable") },
    );
    this.cdr.markForCheck();
  }

  setEnabled(id: string, enabled: boolean, name = ""): void {
    if (!id || this.busy) return;
    this.busy = true;
    this.actionMessage = "";
    this.cdr.markForCheck();
    const request = enabled ? this.api.enableDevice(id) : this.api.disableDevice(id);
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.busy = false;
        this.toast.success(
          enabled
            ? this.i18n.t("admin.operatorDevicesEnabledToast", "Device '{{name}}' enabled.", { name })
            : this.i18n.t("admin.operatorDevicesDisabledToast", "Device '{{name}}' disabled.", { name }),
          { duration: 3000 },
        );
        this.reload();
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => {
        this.busy = false;
        this.actionMessage = this.describeActionError(error);
        if (error.status === 404) this.reload();
        this.cdr.markForCheck();
      },
    });
  }

  describeActionError(error: HttpErrorResponse): string {
    const code = zeroTrustErrorCode(error);
    if (code === "passkey_step_up_required")
      return this.i18n.t(
        "admin.passkeyStepUpRequired",
        "This needs a fresh passkey sign-in. Sign out, sign in again with your passkey, then retry within 15 minutes.",
      );
    if (isStepUpError(code))
      return this.i18n.t(
        "admin.agentRootStepUp",
        "This needs a fresh MFA sign-in. Sign out, sign in again with MFA, then retry within 15 minutes.",
      );
    if (code === "operator_device_not_found")
      return this.i18n.t("admin.operatorDevicesNotFound", "That device no longer exists. The list was refreshed.");
    if (error.status === 401 || error.status === 403) return this.i18n.t("admin.forbiddenTitle", "Access denied");
    return this.i18n.t("admin.operatorDevicesActionFailed", "The device could not be changed (HTTP {{status}}).", {
      status: error.status || "network",
    });
  }

  private setList(list: OperatorDeviceList | null): void {
    this.list = list;
    const now = new Date();
    this.rows = (list?.items ?? []).map((device) => this.toRow(device, now));
    this.notReportingCount = this.rows.filter((row) => row["notReporting"] && row["isEnabled"]).length;
  }

  private toRow(device: OperatorDevice, now: Date): Record<string, unknown> {
    const status = device.postureStatus ?? "none";
    return {
      id: device.id,
      isEnabled: device.isEnabled,
      owner: device.ownerEmail ?? device.ownerUserId,
      name: device.name,
      platform: device.platform,
      enabled: this.yesNo(device.isEnabled),
      postureStatus: status,
      postureIcon: status === "pass" ? "✓" : status === "warn" ? "!" : status === "fail" ? "✕" : "?",
      postureLabel: this.postureLabel(status),
      reasons: (device.postureReasons ?? []).map((reason) => reason.replace(/_/g, " ")).join(", ") || "-",
      lastReportAt: device.lastReportAt,
      lastReportText: device.lastReportAt
        ? this.i18n.formatDate(device.lastReportAt, { dateStyle: "medium", timeStyle: "short" })
        : this.i18n.t("admin.operatorDevicesNever", "Never"),
      notReporting: isDeviceNotReporting(device, now),
      osVersion: device.osVersion ?? "-",
      lastPatchDate: device.lastPatchDate,
      diskEncryption: this.yesNoUnknown(device.diskEncryption),
      screenLock: this.yesNoUnknown(device.screenLock),
      firewall: this.yesNoUnknown(device.firewall),
    };
  }

  private postureLabel(status: string): string {
    switch (status) {
      case "pass":
        return this.i18n.t("admin.operatorDevicesPosturePass", "Pass");
      case "warn":
        return this.i18n.t("admin.operatorDevicesPostureWarn", "Warning");
      case "fail":
        return this.i18n.t("admin.operatorDevicesPostureFail", "Fail");
      default:
        return this.i18n.t("admin.operatorDevicesPostureNone", "No report");
    }
  }

  private yesNo(value: boolean): string {
    return value ? this.i18n.t("common.yes", "Yes") : this.i18n.t("common.no", "No");
  }

  private yesNoUnknown(value: boolean | null | undefined): string {
    if (value === null || value === undefined) return this.i18n.t("admin.unknown", "Unknown");
    return this.yesNo(value);
  }
}
