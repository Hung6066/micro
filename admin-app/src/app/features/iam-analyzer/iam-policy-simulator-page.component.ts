import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  DestroyRef,
  OnInit,
  effect,
  inject,
} from "@angular/core";
import { CommonModule } from "@angular/common";
import { FormControl, FormGroup, ReactiveFormsModule } from "@angular/forms";
import { catchError, forkJoin, of } from "rxjs";
import {
  HisHopeAlertComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeToolbarComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeTableStateComponent } from "@his-hope/frontend-foundation/ui/data-table";
import {
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import {
  PermissionDefinition,
  User,
} from "../../core/contracts/admin.contracts";
import { IamPolicySimulationResult } from "../../core/contracts/iam.contracts";
import { IamApiService } from "../../core/services/iam-api.service";
import { AdminResourceStateController } from "../../core/services/admin-resource-state.controller";
import { TenantContextService } from "../../core/services/tenant-context.service";
import {
  describePermissionRemoval,
  describePermissionSources,
} from "./effective-permission-format";

import { HisHopeActionButtonComponent } from "@his-hope/frontend-foundation/ui/shell";
@Component({
  selector: "app-iam-policy-simulator-page",
  standalone: true,
  imports: [
    HisHopeActionButtonComponent,
    HisHopeAlertComponent,
    CommonModule,
    ReactiveFormsModule,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeTableStateComponent,
    HisHopeToolbarComponent,
    HisHopeTranslatePipe,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<hh-page-layout
    ><hh-page-header
      hhPageHeader
      [title]="'admin.policySimulator' | hhTranslate: 'Policy simulator'"
      [subtitle]="
        'admin.policySimulatorSubtitle'
          | hhTranslate
            : 'Check whether the user’s access token carries a permission, and which role, permission set, group, break-glass grant or boundary decides it.'
      "
    /><hh-toolbar hhPageToolbar [label]="'admin.policySimulator' | hhTranslate"
      ><hh-action-button
        (pressed)="load()"
        hh-toolbar-actions
        kind="secondary"
        icon="refresh"
        [label]="'admin.refresh' | hhTranslate"
    /></hh-toolbar>
    <form [formGroup]="formGroup" class="hh-form-grid">
      <label
        >{{ "admin.subject" | hhTranslate
        }}<select
          [formControl]="formGroup.controls.userId"
          [disabled]="loadingUsers || !users.length"
        >
          <option *ngIf="loadingUsers" value="">
            {{ "admin.loading" | hhTranslate: "Loading…" }}
          </option>
          <option *ngFor="let user of users" [value]="user.id">
            {{ user.email || user.userName }}
          </option>
        </select></label
      ><label
        >{{ "admin.permission" | hhTranslate
        }}<select
          [formControl]="formGroup.controls.permission"
          [disabled]="loadingUsers || !permissions.length"
        >
          <option *ngIf="loadingUsers" value="">
            {{ "admin.loading" | hhTranslate: "Loading…" }}
          </option>
          <option *ngFor="let item of permissions" [value]="item.code">
            {{ item.code }} · {{ item.name }}
          </option>
        </select></label
      >
    </form>
    <hh-action-button
      [disabled]="
        loadingUsers ||
        !formGroup.controls.userId.value ||
        !formGroup.controls.permission.value
      "
      (pressed)="simulate()"
      kind="diagnostic"
      icon="refresh"
      [label]="'admin.simulate' | hhTranslate: 'Simulate'"
    />
    <hh-table-state
      *ngIf="loadingUsers"
      kind="loading"
      message="admin.loading"
    /><hh-table-state
      *ngIf="!loadingUsers && !error && (!users.length || !permissions.length)"
      kind="empty"
      message="admin.noUsers"
    /><hh-table-state
      *ngIf="error"
      kind="error"
      message="admin.iamAnalyzerFailed"
      ><hh-action-button
        kind="secondary"
        icon="refresh"
        [label]="'admin.retry' | hhTranslate: 'Retry'"
        (pressed)="load()"
    /></hh-table-state>
    <ng-container *ngIf="result">
      <hh-alert
        [tone]="result.allowed ? 'success' : 'warning'"
        [icon]="result.allowed ? 'check_circle' : 'block'"
        [title]="verdict"
      />
      <dl class="explanation">
        <ng-container *ngIf="sourceText">
          <dt>{{ "admin.effectiveAccessSource" | hhTranslate: "Granted by" }}</dt>
          <dd>{{ sourceText }}</dd>
        </ng-container>
        <ng-container *ngIf="removalText">
          <dt>{{ "admin.effectiveAccessRemovedBy" | hhTranslate: "Why it is not in the token" }}</dt>
          <dd>{{ removalText }}</dd>
        </ng-container>
      </dl>
    </ng-container>
  </hh-page-layout>`,
  styles: [
    ".explanation{display:grid;gap:var(--space-xs);margin:var(--space-md) 0}.explanation dt{font-weight:var(--font-weight-semibold);color:var(--text-secondary)}.explanation dd{margin:0}",
  ],
})
export class IamPolicySimulatorPageComponent implements OnInit {
  private readonly api = inject(IamApiService);
  private readonly tenantContext = inject(TenantContextService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);
  users: User[] = [];
  permissions: PermissionDefinition[] = [];
  readonly formGroup = new FormGroup({
    userId: new FormControl("", { nonNullable: true }),
    permission: new FormControl("", { nonNullable: true }),
  });
  result: IamPolicySimulationResult | null = null;
  error = "";
  readonly state = new AdminResourceStateController<{
    users: User[];
    permissions: PermissionDefinition[];
  }>({
    destroyRef: this.destroyRef,
    i18n: this.i18n,
    loadErrorMessageKey: "admin.iamAnalyzerFailed",
    loadErrorFallback: "Analyzer failed.",
  });
  get loadingUsers(): boolean {
    return this.state.loading;
  }
  get verdict(): string {
    const result = this.result;
    if (!result) return "";
    const params = { permission: result.permissionCode };
    switch (result.decision) {
      case "granted":
        return this.i18n.t("admin.policySimulatorGranted", "Allowed: the access token carries {{permission}}.", params);
      case "removed":
        return this.i18n.t("admin.policySimulatorRemoved", "Denied: {{permission}} is granted but removed before the token is issued.", params);
      case "user-inactive":
        return this.i18n.t("admin.policySimulatorInactive", "Denied: the account is disabled and cannot obtain a token.", params);
      case "not-granted":
        return this.i18n.t("admin.policySimulatorNotGranted", "Denied: no role, permission set, group or break-glass grant gives {{permission}}.", params);
      default:
        return result.allowed
          ? this.i18n.t("admin.policySimulatorAllowed", "Allowed", params)
          : this.i18n.t("admin.policySimulatorDenied", "Denied", params);
    }
  }
  get sourceText(): string {
    return describePermissionSources(this.i18n, this.result?.sources);
  }
  get removalText(): string {
    return (this.result?.removedBy ?? [])
      .map((removal) => describePermissionRemoval(this.i18n, removal))
      .join("; ");
  }
  constructor() {
    effect(() => {
      const data = this.state.resource.data();
      if (data) {
        this.users = data.users;
        this.permissions = data.permissions.filter(
          (item) => !item.isDeprecated,
        );
        this.formGroup.patchValue({
          userId:
            this.formGroup.controls.userId.value || (data.users[0]?.id ?? ""),
          permission:
            this.formGroup.controls.permission.value ||
            this.permissions[0]?.code ||
            "",
        });
        this.cdr.markForCheck();
      }
    });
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
        permissions: this.api.getPermissions(),
      }).pipe(
        catchError(() => {
          this.error = this.i18n.t(
            "admin.iamAnalyzerFailed",
            "Analyzer failed.",
          );
          return of({ users: [], permissions: [] });
        }),
      ),
    );
  }
  simulate(): void {
    const { userId, permission } = this.formGroup.getRawValue();
    if (!userId || !permission) return;
    this.api
      .simulateIamPolicy({
        userId,
        permissionCode: permission,
      })
      .subscribe({
        next: (result) => {
          this.result = result;
          this.cdr.markForCheck();
        },
        error: () => {
          this.error = this.i18n.t(
            "admin.iamAnalyzerFailed",
            "Analyzer failed.",
          );
          this.cdr.markForCheck();
        },
      });
  }
}
