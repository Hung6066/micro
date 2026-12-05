import { ChangeDetectionStrategy, ChangeDetectorRef, Component, DestroyRef, OnInit, inject } from "@angular/core";
import { CommonModule } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { Router } from "@angular/router";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import {
  HisHopeActionButtonComponent,
  HisHopeAlertComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
  HisHopeStatusBadgeComponent,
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
  ACCOUNT_DEVICE_NAME_MAX_LENGTH,
  AccountDevice,
  AccountDevicesApiService,
} from "../../core/services/account-devices-api.service";
import { formatRelativeTime } from "../../core/utils/relative-time.util";

/**
 * Account → Your devices: every device the signed-in user has signed in from. Self-service, so no
 * admin permission; the API scopes everything to the caller. Rename inline, sign a device out
 * remotely (drops its trust), or forget it.
 */
@Component({
  selector: "app-account-devices-page",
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
    HisHopeStatusBadgeComponent,
    HisHopeTranslatePipe,
  ],
  template: `
    <hh-page-layout>
      <hh-page-header
        hhPageHeader
        [title]="'account.devices.title' | hhTranslate: 'Your devices'"
        [subtitle]="
          'account.devices.subtitle'
            | hhTranslate: 'Devices you have signed in from. Sign out a device you no longer use or do not recognise.'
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

      @if (actionMessage) {
        <hh-alert tone="error" icon="error" [title]="actionMessage" />
      }

      @if (loading && !loaded) {
        <hh-state kind="loading" [message]="'account.devices.loading' | hhTranslate: 'Loading your devices...'" />
      } @else if (message) {
        <hh-state kind="error" [message]="message">
          <hh-action-button (pressed)="reload()" kind="secondary" icon="refresh" [label]="'common.retry' | hhTranslate: 'Retry'" />
        </hh-state>
      } @else if (loaded && !rows.length) {
        <hh-state kind="empty" [message]="'account.devices.empty' | hhTranslate: 'No devices yet. A session that began before device tracking was turned on is not listed: sign out and sign in again to add this device.'" />
      } @else if (loaded) {
        <hh-data-table
          [label]="'account.devices.title' | hhTranslate: 'Your devices'"
          [columns]="columns"
          [rows]="rows"
          [pageSize]="50"
          [urlSync]="false"
          [searchable]="false"
          [keyboardNavigation]="false"
          [loading]="loading"
        >
          <ng-template hhDataTableCell="name" let-row>
            @if (editingId === row["id"]) {
              <form class="rename" (submit)="$event.preventDefault(); saveRename()">
                <label class="visually-hidden" [attr.for]="'device-name-' + row['id']">
                  {{ "account.devices.nameLabel" | hhTranslate: "Device name" }}
                </label>
                <input
                  class="rename-input"
                  [id]="'device-name-' + row['id']"
                  type="text"
                  [value]="editName"
                  [attr.maxlength]="nameMaxLength"
                  [attr.aria-invalid]="!!renameError"
                  [attr.aria-describedby]="renameError ? 'device-name-error-' + row['id'] : null"
                  [disabled]="busy"
                  (input)="onNameInput($event)"
                  (keydown.escape)="cancelRename()"
                />
                <hh-action-button
                  type="submit"
                  kind="primary"
                  mode="icon-only"
                  icon="check"
                  [disabled]="busy"
                  [label]="'common.save' | hhTranslate: 'Save'"
                />
                <hh-action-button
                  kind="secondary"
                  mode="icon-only"
                  icon="close"
                  [disabled]="busy"
                  [label]="'common.cancel' | hhTranslate: 'Cancel'"
                  (pressed)="cancelRename()"
                />
              </form>
              @if (renameError) {
                <span class="field-error" role="alert" [id]="'device-name-error-' + row['id']">{{ renameError }}</span>
              }
            } @else {
              <span class="device-name">{{ row["name"] }}</span>
              @if (row["isCurrent"]) {
                <hh-status-badge
                  status="current"
                  tone="info"
                  [label]="'account.devices.thisDevice' | hhTranslate: 'This device'"
                />
              }
              <hh-action-button
                kind="secondary"
                mode="icon-only"
                icon="edit"
                [disabled]="busy"
                [label]="'account.devices.rename' | hhTranslate: 'Rename'"
                (pressed)="startRename(row)"
              />
            }
          </ng-template>
          <ng-template hhDataTableCell="trusted" let-row>
            @if (row["trusted"]) {
              <hh-status-badge status="trusted" tone="success" [label]="'account.devices.trusted' | hhTranslate: 'Trusted'" />
            } @else {
              <hh-status-badge status="untrusted" tone="neutral" [label]="'account.devices.notTrusted' | hhTranslate: 'Not trusted'" />
            }
          </ng-template>
          <ng-template hhDataTableCell="lastSeen" let-row>
            <span [attr.title]="row['lastSeenTitle']">{{ row["lastSeenText"] }}</span>
          </ng-template>
          <ng-template hhDataTableCell="actions" let-row>
            <div class="actions">
              <hh-action-button
                kind="secondary"
                icon="logout"
                [disabled]="busy"
                [label]="'account.devices.signOut' | hhTranslate: 'Sign out'"
                (pressed)="askSignOut(row)"
              />
              <hh-action-button
                kind="danger"
                icon="delete"
                [disabled]="busy"
                [label]="'account.devices.forget' | hhTranslate: 'Remove device'"
                (pressed)="askForget(row)"
              />
            </div>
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
      .device-name { font-weight: var(--font-weight-semibold); margin-right: var(--space-xs); }
      .rename { display: inline-flex; align-items: center; gap: var(--space-2xs); }
      .rename-input {
        min-height: var(--control-height-sm, 32px);
        min-width: 12rem;
        padding: 0 var(--space-sm);
        border: 1px solid var(--border-default, currentColor);
        border-radius: var(--radius-control);
        font: inherit;
        color: inherit;
        background: var(--surface-white);
      }
      .field-error { display: block; color: var(--color-danger); font-size: var(--font-size-caption); }
      .actions { display: flex; flex-wrap: wrap; gap: var(--space-xs); }
      .visually-hidden {
        position: absolute; width: 1px; height: 1px; padding: 0; margin: -1px;
        overflow: hidden; clip: rect(0, 0, 0, 0); white-space: nowrap; border: 0;
      }
    `,
  ],
})
export class AccountDevicesPageComponent implements OnInit {
  private readonly api = inject(AccountDevicesApiService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly toast = inject(HisHopeToastService);
  private readonly router = inject(Router);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);

  readonly confirm = new AdminConfirmState();
  readonly nameMaxLength = ACCOUNT_DEVICE_NAME_MAX_LENGTH;
  loading = false;
  loaded = false;
  busy = false;
  message = "";
  actionMessage = "";
  devices: AccountDevice[] = [];
  rows: Record<string, unknown>[] = [];
  editingId: string | null = null;
  editName = "";
  renameError = "";

  get columns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "name", label: this.i18n.t("account.devices.name", "Device"), hideable: false },
      { key: "browserOs", label: this.i18n.t("account.devices.browserOs", "Browser / OS") },
      { key: "location", label: this.i18n.t("account.devices.location", "Approximate location") },
      { key: "ip", label: this.i18n.t("account.devices.ip", "IP address") },
      { key: "lastSeen", label: this.i18n.t("account.devices.lastSeen", "Last seen") },
      { key: "trusted", label: this.i18n.t("account.devices.trust", "Trust") },
      { key: "activeSessions", label: this.i18n.t("account.devices.activeSessions", "Active sessions") },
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
        next: (devices) => {
          this.setDevices(devices ?? []);
          this.loaded = true;
          this.message = "";
          this.loading = false;
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => {
          this.message = this.i18n.t("account.devices.loadFailed", "Unable to load your devices (HTTP {{status}}).", {
            status: error.status || "network",
          });
          this.loading = false;
          this.cdr.markForCheck();
        },
      });
  }

  startRename(row: Record<string, unknown>): void {
    this.editingId = String(row["id"] ?? "");
    this.editName = String(row["name"] ?? "");
    this.renameError = "";
    this.cdr.markForCheck();
  }

  onNameInput(event: Event): void {
    this.editName = (event.target as HTMLInputElement).value;
    if (this.renameError) {
      this.renameError = "";
      this.cdr.markForCheck();
    }
  }

  cancelRename(): void {
    this.editingId = null;
    this.editName = "";
    this.renameError = "";
    this.cdr.markForCheck();
  }

  saveRename(): void {
    const id = this.editingId;
    if (!id || this.busy) return;
    const name = this.editName.trim();
    if (!name || name.length > ACCOUNT_DEVICE_NAME_MAX_LENGTH) {
      this.renameError = this.i18n.t("account.devices.nameInvalid", "Enter a name of 1 to {{max}} characters.", {
        max: ACCOUNT_DEVICE_NAME_MAX_LENGTH,
      });
      this.cdr.markForCheck();
      return;
    }
    const device = this.devices.find((candidate) => candidate.id === id);
    if (device && device.name === name) {
      this.cancelRename();
      return;
    }
    this.busy = true;
    this.actionMessage = "";
    this.cdr.markForCheck();
    this.api
      .renameDevice(id, name)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.busy = false;
          this.setDevices(this.devices.map((candidate) => (candidate.id === id ? { ...candidate, name } : candidate)));
          this.cancelRename();
          this.toast.success(this.i18n.t("account.devices.renamed", "Device renamed to '{{name}}'.", { name }), {
            duration: 3000,
          });
        },
        error: (error: HttpErrorResponse) => {
          this.busy = false;
          if (error.status === 400) {
            this.renameError = this.i18n.t("account.devices.nameInvalid", "Enter a name of 1 to {{max}} characters.", {
              max: ACCOUNT_DEVICE_NAME_MAX_LENGTH,
            });
          } else {
            this.actionMessage = this.describeActionError(error);
            if (error.status === 404) this.reload();
          }
          this.cdr.markForCheck();
        },
      });
  }

  askSignOut(row: Record<string, unknown>): void {
    const id = String(row["id"] ?? "");
    const name = String(row["name"] ?? "");
    const isCurrent = row["isCurrent"] === true;
    const message = isCurrent
      ? this.i18n.t(
          "account.devices.signOutCurrentConfirm",
          "'{{name}}' is the device you are using now. Signing it out also signs you out here and you will need to sign in again. Continue?",
          { name },
        )
      : this.i18n.t(
          "account.devices.signOutConfirm",
          "Sign out '{{name}}'? Every session on that device ends and it is no longer trusted.",
          { name },
        );
    this.confirm.ask(message, () => this.signOut(id, name, isCurrent), {
      title: this.i18n.t("account.devices.signOutTitle", "Sign out device"),
      confirmLabel: this.i18n.t("account.devices.signOut", "Sign out"),
    });
    this.cdr.markForCheck();
  }

  askForget(row: Record<string, unknown>): void {
    const id = String(row["id"] ?? "");
    const name = String(row["name"] ?? "");
    this.confirm.ask(
      this.i18n.t(
        "account.devices.forgetConfirm",
        "Remove '{{name}}' from your devices? It will be treated as a new device the next time it signs in.",
        { name },
      ),
      () => this.forget(id, name),
      {
        title: this.i18n.t("account.devices.forgetTitle", "Remove device"),
        confirmLabel: this.i18n.t("account.devices.forget", "Remove device"),
      },
    );
    this.cdr.markForCheck();
  }

  signOut(id: string, name: string, isCurrent: boolean): void {
    if (!id || this.busy) return;
    this.busy = true;
    this.actionMessage = "";
    this.cdr.markForCheck();
    this.api
      .signOutDevice(id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.busy = false;
          if (isCurrent) {
            void this.router.navigateByUrl("/auth/login");
            return;
          }
          this.toast.success(this.i18n.t("account.devices.signedOut", "'{{name}}' was signed out.", { name }), {
            duration: 3000,
          });
          this.reload();
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => this.onActionError(error),
      });
  }

  forget(id: string, name: string): void {
    if (!id || this.busy) return;
    this.busy = true;
    this.actionMessage = "";
    this.cdr.markForCheck();
    this.api
      .forgetDevice(id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.busy = false;
          this.setDevices(this.devices.filter((device) => device.id !== id));
          this.toast.success(this.i18n.t("account.devices.forgotten", "'{{name}}' was removed.", { name }), {
            duration: 3000,
          });
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => this.onActionError(error),
      });
  }

  describeActionError(error: HttpErrorResponse): string {
    if (error.status === 404)
      return this.i18n.t("account.devices.notFound", "That device no longer exists. The list was refreshed.");
    return this.i18n.t("account.devices.actionFailed", "The device could not be changed (HTTP {{status}}).", {
      status: error.status || "network",
    });
  }

  private onActionError(error: HttpErrorResponse): void {
    this.busy = false;
    this.actionMessage = this.describeActionError(error);
    if (error.status === 404) this.reload();
    this.cdr.markForCheck();
  }

  private setDevices(devices: AccountDevice[]): void {
    // Current device first, then most recently seen.
    this.devices = [...devices].sort(
      (a, b) =>
        Number(b.isCurrent) - Number(a.isCurrent) ||
        new Date(b.lastSeenAt).getTime() - new Date(a.lastSeenAt).getTime(),
    );
    const now = new Date();
    this.rows = this.devices.map((device) => this.toRow(device, now));
  }

  private toRow(device: AccountDevice, now: Date): Record<string, unknown> {
    const unknown = this.i18n.t("account.devices.unknown", "Unknown");
    const browserOs = [device.browser, device.os].filter((part) => !!part).join(" · ");
    return {
      id: device.id,
      name: device.name,
      isCurrent: device.isCurrent,
      trusted: device.trusted,
      browserOs: browserOs || unknown,
      location: device.approximateLocation || unknown,
      ip: device.lastIpMasked || "-",
      lastSeenText: formatRelativeTime(device.lastSeenAt, this.i18n.locale(), now) ?? unknown,
      lastSeenTitle: device.lastSeenAt
        ? this.i18n.formatDate(device.lastSeenAt, { dateStyle: "medium", timeStyle: "short" })
        : null,
      activeSessions: device.activeSessions ?? 0,
    };
  }
}
