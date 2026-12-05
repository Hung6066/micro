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
import { catchError, of } from "rxjs";
import {
  HisHopeDataTableColumn,
  HisHopeDataTableComponent,
  HisHopeTableStateComponent,
} from "@his-hope/frontend-foundation/ui/data-table";
import {
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeToolbarComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import {
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import { User } from "../../core/contracts/admin.contracts";
import { IamEffectiveAccessResult } from "../../core/contracts/iam.contracts";
import { IamApiService } from "../../core/services/iam-api.service";
import { AdminResourceStateController } from "../../core/services/admin-resource-state.controller";
import { TenantContextService } from "../../core/services/tenant-context.service";
import {
  describePermissionRemoval,
  describePermissionSources,
} from "./effective-permission-format";

import { HisHopeActionButtonComponent } from "@his-hope/frontend-foundation/ui/shell";
@Component({
  selector: "app-iam-effective-access-page",
  standalone: true,
  imports: [
    HisHopeActionButtonComponent,
    CommonModule,
    HisHopeDataTableComponent,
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
      [title]="'admin.effectiveAccess' | hhTranslate: 'Effective access'"
      [subtitle]="
        'admin.effectiveAccessSubtitle'
          | hhTranslate
            : 'Exactly the permissions the user’s access token carries: legacy roles, permission sets assigned directly or through a group, and approved break-glass grants, limited by permission boundaries.'
      "
    /><hh-toolbar hhPageToolbar [label]="'admin.effectiveAccess' | hhTranslate"
      ><hh-action-button
        (pressed)="load()"
        hh-toolbar-actions
        kind="secondary"
        icon="refresh"
        [label]="'admin.refresh' | hhTranslate"
    /></hh-toolbar>
    <form [formGroup]="formGroup">
      <label class="hh-field"
        >{{ "admin.subject" | hhTranslate
        }}<select
          [formControl]="formGroup.controls.selectedUserId"
          [disabled]="loadingUsers || !users.length"
        >
          <option *ngIf="loadingUsers" value="">
            {{ "admin.loading" | hhTranslate: "Loading…" }}
          </option>
          <option *ngIf="!loadingUsers && !users.length" value="">
            {{ "admin.noUsers" | hhTranslate: "No users available" }}
          </option>
          <option *ngFor="let user of users" [value]="user.id">
            {{ user.email || user.userName }}
          </option>
        </select></label
      >
    </form>
    <hh-action-button
      [disabled]="loadingUsers || !formGroup.controls.selectedUserId.value"
      (pressed)="evaluate()"
      kind="primary"
      icon="refresh"
      [label]="'admin.evaluate' | hhTranslate: 'Evaluate'"
    />
    <hh-table-state
      *ngIf="loadingUsers"
      kind="loading"
      message="admin.loading"
    /><hh-table-state
      *ngIf="!loadingUsers && !error && !users.length"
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
      <p class="summary">{{ summary }}</p>
      <hh-data-table
        [label]="'admin.effectiveAccessGranted' | hhTranslate: 'Granted permissions'"
        [columns]="grantedColumns"
        [rows]="grantedRows"
        [empty]="!grantedRows.length"
        emptyMessage="admin.effectiveAccessNoPermissions"
      />
      <h3 class="section-title">
        {{ "admin.effectiveAccessRemoved" | hhTranslate: "Granted but not in the token" }}
      </h3>
      <hh-data-table
        [label]="'admin.effectiveAccessRemoved' | hhTranslate: 'Granted but not in the token'"
        [columns]="removedColumns"
        [rows]="removedRows"
        [empty]="!removedRows.length"
        emptyMessage="admin.effectiveAccessNothingRemoved"
      />
    </ng-container>
  </hh-page-layout>`,
  styles: [
    ".summary{margin:var(--space-md) 0;color:var(--text-secondary)}.section-title{margin:var(--space-lg) 0 var(--space-sm)}",
  ],
})
export class IamEffectiveAccessPageComponent implements OnInit {
  private readonly api = inject(IamApiService);
  private readonly tenantContext = inject(TenantContextService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);
  users: User[] = [];
  readonly formGroup = new FormGroup({
    selectedUserId: new FormControl("", { nonNullable: true }),
  });
  result: IamEffectiveAccessResult | null = null;
  error = "";
  readonly state = new AdminResourceStateController<User[]>({
    destroyRef: this.destroyRef,
    i18n: this.i18n,
    loadErrorMessageKey: "admin.iamAnalyzerFailed",
    loadErrorFallback: "Analyzer failed.",
  });
  get loadingUsers(): boolean {
    return this.state.loading;
  }
  get summary(): string {
    return this.i18n.t("admin.effectiveAccessSummary", "{{count}} permissions in the access token.", {
      count: this.result?.permissions.length ?? 0,
    });
  }
  get grantedColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "code", label: this.i18n.t("admin.permission", "Permission") },
      { key: "source", label: this.i18n.t("admin.effectiveAccessSource", "Granted by"), sortable: false },
    ];
  }
  get removedColumns(): HisHopeDataTableColumn[] {
    return [
      ...this.grantedColumns,
      { key: "removedBy", label: this.i18n.t("admin.effectiveAccessRemovedBy", "Why it is not in the token"), sortable: false },
    ];
  }
  /** One row per token permission with every grant that produced it. */
  get grantedRows(): Record<string, unknown>[] {
    const result = this.result;
    if (!result) return [];
    const grants = new Map((result.grants ?? []).map((grant) => [grant.code, grant.sources]));
    return result.permissions.map((code) => ({
      code,
      source: describePermissionSources(this.i18n, grants.get(code)),
    }));
  }
  get removedRows(): Record<string, unknown>[] {
    return (this.result?.removed ?? []).map((item) => ({
      code: item.code,
      source: describePermissionSources(this.i18n, item.sources),
      removedBy: describePermissionRemoval(this.i18n, item.removedBy),
    }));
  }
  constructor() {
    effect(() => {
      const users = this.state.resource.data();
      if (users) {
        this.users = users;
        this.formGroup.patchValue({
          selectedUserId:
            this.formGroup.controls.selectedUserId.value || users[0]?.id || "",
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
      this.api.getUsers().pipe(
        catchError(() => {
          this.error = this.i18n.t(
            "admin.iamAnalyzerFailed",
            "Analyzer failed.",
          );
          return of([]);
        }),
      ),
    );
  }
  evaluate(): void {
    const selectedUserId = this.formGroup.controls.selectedUserId.value;
    if (!selectedUserId) return;
    this.api.getIamEffectiveAccess(selectedUserId).subscribe({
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
