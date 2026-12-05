import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  DestroyRef,
  OnInit,
  inject,
} from "@angular/core";
import { CommonModule } from "@angular/common";
import { FormControl, FormGroup, ReactiveFormsModule } from "@angular/forms";
import { MatButtonModule } from "@angular/material/button";
import { MatCardModule } from "@angular/material/card";
import { MatFormFieldModule } from "@angular/material/form-field";
import { MatInputModule } from "@angular/material/input";
import { MatSelectModule } from "@angular/material/select";
import {
  AccessGovernanceApiService,
  AccessRequest,
  LegacyApproval,
  Role,
  User,
} from "../../core/services/access-governance-api.service";
import { catchError, forkJoin, of, tap } from "rxjs";
import {
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import { HisHopePermissionService } from "@his-hope/frontend-foundation/auth";
import { HisHopeConfirmDialogComponent } from "@his-hope/frontend-foundation/ui/dialogs";
import {
  HisHopeDataTableCellDirective,
  HisHopeDataTableColumn,
  HisHopeDataTableComponent,
} from "@his-hope/frontend-foundation/ui/data-table";
import {
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeToastService,
} from "@his-hope/frontend-foundation/ui/shell";
import { AdminConfirmState } from "../../core/services/admin-confirm-state";
import { AdminResourceStateController } from "../../core/services/admin-resource-state.controller";
import { TenantContextService } from "../../core/services/tenant-context.service";

import { HisHopeActionButtonComponent } from "@his-hope/frontend-foundation/ui/shell";
@Component({
  selector: "app-access-requests-page",
  standalone: true,
  imports: [
    HisHopeActionButtonComponent,
    CommonModule,
    ReactiveFormsModule,
    MatButtonModule,
    MatCardModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    HisHopeConfirmDialogComponent,
    HisHopeDataTableCellDirective,
    HisHopeDataTableComponent,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeTranslatePipe,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hh-page-layout
      ><hh-page-header
        hhPageHeader
        [title]="'admin.accessRequests' | hhTranslate: 'Access requests'"
        [subtitle]="
          'admin.accessRequestsSubtitle'
            | hhTranslate: 'Request and approve time-bound access.'
        "
        ><hh-action-button
          [disabled]="busy"
          (pressed)="load()"
          kind="secondary"
          icon="refresh"
          [label]="'admin.refresh' | hhTranslate: 'Refresh'"
      /></hh-page-header>
      <p class="notice">
        {{
          "admin.governanceBoundary"
            | hhTranslate
              : "Approval, MFA and separation-of-duties checks remain server-side."
        }}
      </p>
      <p class="error" *ngIf="error">{{ error }}</p>
      <mat-card
        ><mat-card-header
          ><mat-card-title>{{
            "admin.requestAccess" | hhTranslate: "Request access"
          }}</mat-card-title></mat-card-header
        ><mat-card-content>
          <form [formGroup]="formGroup" class="form-grid">
            <mat-form-field appearance="outline"
              ><mat-label>{{
                "admin.subject" | hhTranslate: "Subject"
              }}</mat-label
              ><mat-select [formControl]="formGroup.controls.subjectUserId"
                ><mat-option *ngFor="let user of users" [value]="user.id">{{
                  user.email || user.userName
                }}</mat-option></mat-select
              ></mat-form-field
            >
            <mat-form-field appearance="outline"
              ><mat-label>{{ "admin.roles" | hhTranslate: "Roles" }}</mat-label
              ><mat-select multiple [formControl]="formGroup.controls.roleIds"
                ><mat-option *ngFor="let role of roles" [value]="role.id">{{
                  role.name
                }}</mat-option></mat-select
              ></mat-form-field
            >
            <mat-form-field appearance="outline"
              ><mat-label>{{
                "admin.reason" | hhTranslate: "Reason"
              }}</mat-label
              ><textarea
                matInput
                rows="2"
                [formControl]="formGroup.controls.reason"
              ></textarea>
            </mat-form-field>
            <mat-form-field appearance="outline"
              ><mat-label>{{
                "admin.expiryHours" | hhTranslate: "Expiry hours"
              }}</mat-label
              ><input
                matInput
                type="number"
                min="1"
                max="72"
                [formControl]="formGroup.controls.expiryHours"
            /></mat-form-field>
            <hh-action-button
              [disabled]="busy || !canWrite || !canSubmit"
              (pressed)="create()"
              kind="primary"
              icon="add"
              [label]="
                'admin.createAccessRequest' | hhTranslate: 'Create request'
              "
            />
          </form> </mat-card-content
      ></mat-card>
      <mat-card class="table-card"
        ><mat-card-header
          ><mat-card-title>{{
            "admin.accessRequests" | hhTranslate: "Access requests"
          }}</mat-card-title></mat-card-header
        ><mat-card-content
          ><hh-data-table
            [label]="'admin.accessRequests' | hhTranslate"
            [columns]="columns"
            [rows]="rows"
            [loading]="state.loading"
            [empty]="!state.loading && !error && !rows.length"
            ><ng-template hhDataTableCell="actions" let-row
              ><div class="action-cell">
                <hh-action-button
                  *ngIf="row['status'] === 'pending'"
                  kind="primary"
                  mode="icon-only"
                  icon="check"
                  [label]="'admin.approve' | hhTranslate: 'Approve'"
                  [disabled]="busy || !canWrite"
                  (pressed)="approveByRow(row)"
                />
                <hh-action-button
                  *ngIf="row['status'] === 'pending'"
                  kind="danger"
                  mode="icon-only"
                  icon="close"
                  [label]="'admin.reject' | hhTranslate: 'Reject'"
                  [disabled]="busy || !canWrite"
                  (pressed)="rejectByRow(row)"
                />
                <hh-action-button
                  *ngIf="canRevokeRow(row)"
                  kind="danger"
                  mode="icon-only"
                  icon="block"
                  [label]="'admin.revokeAccess' | hhTranslate: 'Revoke access'"
                  [disabled]="busy || !canWrite"
                  (pressed)="revokeByRow(row)"
                /></div></ng-template></hh-data-table></mat-card-content
      ></mat-card>
      <mat-card class="table-card"
        ><mat-card-header
          ><mat-card-title>{{
            "admin.legacyApprovals" | hhTranslate: "Legacy approvals"
          }}</mat-card-title></mat-card-header
        ><mat-card-content>
          <p class="legacy-notice">
            {{
              "admin.legacyApprovalsNotice"
                | hhTranslate
                  : "Approved before access became time-bound: these approvals gave the requested roles for good. Remove the roles the person still holds when they no longer need them; their sessions end."
            }}
          </p>
          <hh-data-table
            [label]="'admin.legacyApprovals' | hhTranslate: 'Legacy approvals'"
            [columns]="legacyColumns"
            [rows]="legacyRows"
            [loading]="state.loading"
            [empty]="!state.loading && !legacyApprovals.length"
            ><ng-template hhDataTableCell="actions" let-row
              ><hh-action-button
                kind="danger"
                icon="remove_moderator"
                [label]="
                  'admin.removeLegacyRoles' | hhTranslate: 'Remove these roles'
                "
                [disabled]="busy || !canWrite"
                (pressed)="askRemoveLegacyRolesByRow(row)"
            /></ng-template></hh-data-table></mat-card-content
      ></mat-card>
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
    ":host{display:block}.form-grid{display:grid;gap:var(--space-md)}.notice{padding:var(--space-md);border:1px solid var(--border-default);border-radius:var(--radius-card);background:var(--surface-muted);color:var(--text-secondary)}.error{color:var(--color-danger)}.table-card{margin-top:var(--space-lg)}.action-cell{display:flex;gap:var(--space-sm)}.legacy-notice{margin:0 0 var(--space-md);color:var(--text-secondary)}",
  ],
})
export class AccessRequestsPageComponent implements OnInit {
  private readonly api = inject(AccessGovernanceApiService);
  private readonly tenantContext = inject(TenantContextService);
  private readonly permissions = inject(HisHopePermissionService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly toast = inject(HisHopeToastService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);
  readonly state = new AdminResourceStateController<{
    users: User[];
    roles: Role[];
    requests: AccessRequest[];
    legacy: LegacyApproval[];
  }>({
    destroyRef: this.destroyRef,
    i18n: this.i18n,
    loadErrorMessageKey: "admin.loadAccessGovernanceFailed",
    loadErrorFallback: "Unable to load access request data.",
  });
  users: User[] = [];
  roles: Role[] = [];
  requests: AccessRequest[] = [];
  legacyApprovals: LegacyApproval[] = [];
  readonly confirm = new AdminConfirmState();
  busy = false;
  get error(): string {
    return this.state.error;
  }
  set error(value: string) {
    this.state.setActionError(value);
  }
  readonly formGroup = new FormGroup({
    subjectUserId: new FormControl("", { nonNullable: true }),
    roleIds: new FormControl<string[]>([], { nonNullable: true }),
    reason: new FormControl("", { nonNullable: true }),
    expiryHours: new FormControl(8, { nonNullable: true }),
  });
  get canWrite(): boolean {
    return this.permissions.has("admin.roles.write");
  }
  get canSubmit(): boolean {
    const value = this.formGroup.getRawValue();
    return (
      !!value.subjectUserId &&
      value.roleIds.length > 0 &&
      value.reason.trim().length >= 10
    );
  }
  get rows(): Record<string, unknown>[] {
    return this.requests.map((item) => ({ ...item }));
  }
  get columns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      {
        key: "subjectUserId",
        label: this.i18n.t("admin.subject", "Subject"),
        computed: (row) => this.displayUser(String(row["subjectUserId"] ?? "")),
      },
      {
        key: "status",
        label: this.i18n.t("admin.status", "Status"),
      },
      {
        key: "expiresAt",
        label: this.i18n.t("admin.expires", "Expires"),
        format: "dateTime",
      },
      {
        key: "accessExpiresAt",
        label: this.i18n.t("admin.accessExpiresAt", "Access until"),
        format: "dateTime",
      },
      {
        key: "accessRevokedAt",
        label: this.i18n.t("admin.accessRevokedAt", "Revoked"),
        format: "dateTime",
      },
      {
        key: "actions",
        label: this.i18n.t("admin.actions", "Actions"),
        sortable: false,
        hideable: false,
      },
    ];
  }
  get legacyRows(): Record<string, unknown>[] {
    return this.legacyApprovals.map((item) => ({
      id: item.id,
      subject: item.subjectEmail || item.subjectUserId,
      requestedRoles: this.legacyRequestedRolesLabel(item),
      currentRoles: item.currentRoles.join(", ") || "-",
      approver: item.approvedByEmail || item.approvedBy || "-",
      decidedAt: item.decidedAt ?? item.requestedAt,
    }));
  }
  get legacyColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "subject", label: this.i18n.t("admin.subject", "Subject") },
      {
        key: "requestedRoles",
        label: this.i18n.t("admin.legacyRequestedRoles", "Requested roles (still held)"),
      },
      {
        key: "currentRoles",
        label: this.i18n.t("admin.legacyCurrentRoles", "Current roles"),
      },
      { key: "approver", label: this.i18n.t("admin.approver", "Approver") },
      {
        key: "decidedAt",
        label: this.i18n.t("admin.approvedAt", "Approved"),
        format: "dateTime",
      },
      {
        key: "actions",
        label: this.i18n.t("admin.actions", "Actions"),
        sortable: false,
        hideable: false,
      },
    ];
  }
  /** Requested roles, the ones the subject still holds marked with an asterisk. */
  legacyRequestedRolesLabel(item: LegacyApproval): string {
    return (
      item.requestedRoles
        .map((role) => `${role.name ?? role.id}${role.stillHeld ? " *" : ""}`)
        .join(", ") || "-"
    );
  }
  ngOnInit(): void {
    this.load();
    this.tenantContext.bindTenantReload(this.destroyRef, () => this.load());
  }
  load(): void {
    this.error = "";
    this.state.load(
      forkJoin({
        users: this.api.getUsers(),
        roles: this.api.getRoles(),
        requests: this.api.getAccessRequests(),
        // A failing legacy list must not hide the requests themselves.
        legacy: this.api
          .getLegacyApprovals()
          .pipe(catchError(() => of([] as LegacyApproval[]))),
      }).pipe(
        tap((state) => {
          this.users = state.users;
          this.roles = state.roles;
          this.requests = state.requests;
          this.legacyApprovals = state.legacy;
          this.cdr.markForCheck();
        }),
        catchError(() => {
          this.error = this.i18n.t(
            "admin.loadAccessGovernanceFailed",
            "Unable to load access request data.",
          );
          return of({ users: [], roles: [], requests: [], legacy: [] });
        }),
      ),
    );
  }
  displayUser(id: string): string {
    const user = this.users.find((x) => x.id === id);
    return user?.email || user?.userName || id;
  }
  create(): void {
    if (!this.canWrite) return;
    this.busy = true;
    this.cdr.markForCheck();
    this.api.createAccessRequest(this.formGroup.getRawValue()).subscribe({
      next: () => {
        this.busy = false;
        this.toast.success(
          this.i18n.t("admin.accessRequestCreated", "Access request created."),
          { duration: 3000 },
        );
        this.formGroup.reset({
          subjectUserId: "",
          roleIds: [],
          reason: "",
          expiryHours: 8,
        });
        this.cdr.markForCheck();
        this.load();
      },
      error: () =>
        this.fail(
          "admin.accessRequestCreateFailed",
          "Unable to create access request.",
        ),
    });
  }
  approve(item: AccessRequest): void {
    this.mutate(
      this.api.approveAccessRequest(item.id),
      "admin.accessRequestApproved",
      "Access request approved.",
    );
  }
  reject(item: AccessRequest): void {
    this.mutate(
      this.api.rejectAccessRequest(item.id),
      "admin.accessRequestRejected",
      "Access request rejected.",
    );
  }
  /**
   * An approved, time-bound grant that is still active can be ended early. Legacy approvals
   * (no access expiry) and already revoked or expired grants cannot.
   */
  canRevoke(item: AccessRequest, now = Date.now()): boolean {
    return (
      item.status === "approved" &&
      !item.accessRevokedAt &&
      !!item.accessExpiresAt &&
      new Date(item.accessExpiresAt).getTime() > now
    );
  }
  canRevokeRow(row: Record<string, unknown>): boolean {
    const item = this.requests.find((request) => request.id === row["id"]);
    return !!item && this.canRevoke(item);
  }
  revoke(item: AccessRequest): void {
    if (!this.canWrite || !this.canRevoke(item)) return;
    this.mutate(
      this.api.revokeAccessRequest(item.id),
      "admin.accessRequestRevoked",
      "Access revoked.",
    );
  }
  revokeByRow(row: Record<string, unknown>): void {
    const item = this.requests.find((request) => request.id === row["id"]);
    if (item) {
      this.revoke(item);
    }
  }
  /** Asks before removing the roles a legacy approval gave (the subject's sessions end too). */
  askRemoveLegacyRoles(item: LegacyApproval): void {
    if (!this.canWrite) return;
    const held = item.requestedRoles
      .filter((role) => role.stillHeld)
      .map((role) => role.name ?? role.id);
    const subject = item.subjectEmail || item.subjectUserId;
    this.confirm.ask(
      held.length
        ? this.i18n.t(
            "admin.removeLegacyRolesConfirm",
            "Remove {{roles}} from {{subject}}? Their sessions end and the request is marked revoked.",
            { roles: held.join(", "), subject },
          )
        : this.i18n.t(
            "admin.removeLegacyRolesNoneHeld",
            "{{subject}} no longer holds any of the requested roles. Mark the request revoked?",
            { subject },
          ),
      () => this.removeLegacyRoles(item),
      {
        title: this.i18n.t("admin.removeLegacyRolesTitle", "Remove legacy roles"),
        confirmLabel: this.i18n.t("admin.removeLegacyRoles", "Remove these roles"),
      },
    );
    this.cdr.markForCheck();
  }
  askRemoveLegacyRolesByRow(row: Record<string, unknown>): void {
    const item = this.legacyApprovals.find((approval) => approval.id === row["id"]);
    if (item) {
      this.askRemoveLegacyRoles(item);
    }
  }
  removeLegacyRoles(item: LegacyApproval): void {
    this.mutate(
      this.api.removeLegacyRoles(item.id),
      "admin.legacyRolesRemoved",
      "Legacy roles removed.",
    );
  }
  approveByRow(row: Record<string, unknown>): void {
    const item = this.requests.find((request) => request.id === row["id"]);
    if (item) {
      this.approve(item);
    }
  }
  rejectByRow(row: Record<string, unknown>): void {
    const item = this.requests.find((request) => request.id === row["id"]);
    if (item) {
      this.reject(item);
    }
  }
  private mutate(
    operation: import("rxjs").Observable<unknown>,
    key: string,
    fallback: string,
  ): void {
    if (!this.canWrite) return;
    this.busy = true;
    this.cdr.markForCheck();
    operation.subscribe({
      next: () => {
        this.busy = false;
        this.toast.success(this.i18n.t(key, fallback), { duration: 3000 });
        this.cdr.markForCheck();
        this.load();
      },
      error: () => this.fail("admin.accessRequestMutationFailed", fallback),
    });
  }
  private fail(key: string, fallback: string): void {
    this.error = this.i18n.t(key, fallback);
    this.toast.error(this.error, { duration: 5000 });
    this.busy = false;
    this.cdr.markForCheck();
  }
}
