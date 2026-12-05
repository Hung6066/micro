import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  OnInit,
  inject,
} from "@angular/core";
import { CommonModule } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { Router } from "@angular/router";
import { Observable } from "rxjs";
import { FormControl, FormGroup, ReactiveFormsModule } from "@angular/forms";
import { MatCardModule } from "@angular/material/card";
import { MatCheckboxModule } from "@angular/material/checkbox";
import { MatFormFieldModule } from "@angular/material/form-field";
import { MatInputModule } from "@angular/material/input";
import { MatSelectModule } from "@angular/material/select";
import { MatTabsModule } from "@angular/material/tabs";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import {
  HisHopeDataTableCellDirective,
  HisHopeDataTableColumn,
  HisHopeDataTableComponent,
} from "@his-hope/frontend-foundation/ui/data-table";
import {
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import {
  CreateDbAccessGrantRequest,
  DB_ACCESS_LEVELS,
  DB_DATA_CLASSES,
  DbAccessApiService,
  DbAccessAuditRecord,
  DbAccessCatalog,
  DbAccessDatabase,
  DbAccessGrant,
  DbAccessLevel,
  DbAccessLevelPolicy,
  DbAccessTenantOption,
  DbColumnClassification,
  DbColumnClassificationChange,
  DbDataClass,
} from "../../core/services/db-access-api.service";

export const REASON_MIN_LENGTH = 10;
export const REASON_MAX_LENGTH = 500;
export const TICKET_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._#/:-]{1,63}$/;
export const IDENTIFIER_PATTERN = /^[A-Za-z_][A-Za-z0-9_$]{0,62}$/;
export const DB_NAME_PATTERN = /^[a-z_][a-z0-9_]{0,62}$/;
/** Tenant select value meaning "no tenant" (cross-tenant on a tenant-RLS database). */
export const CROSS_TENANT = "__cross_tenant__";

type GrantTab = "mine" | "approvals" | "all";

/**
 * Database Access (openship docs/security/db-access-design.md): request time-limited access to one
 * OpenShip database at one level, approvals by the section 4 matrix (four-eyes, MFA within 15 minutes,
 * a passkey on secret databases), revocation, the statement audit and column masking rules.
 */
@Component({
  selector: "app-db-access-page",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    CommonModule,
    ReactiveFormsModule,
    MatCardModule,
    MatCheckboxModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    MatTabsModule,
    HisHopeActionButtonComponent,
    HisHopeDataTableCellDirective,
    HisHopeDataTableComponent,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeTranslatePipe,
  ],
  template: `
    <hh-page-layout>
      <hh-page-header
        hhPageHeader
        [title]="'admin.dbAccess' | hhTranslate: 'Database access'"
        [subtitle]="
          'admin.dbAccessSubtitle'
            | hhTranslate
              : 'Time-limited, approved and audited access to one database. Nobody holds a database password.'
        "
      >
        <hh-action-button
          [disabled]="loading"
          (pressed)="load()"
          kind="secondary"
          icon="refresh"
          [label]="'admin.refresh' | hhTranslate: 'Refresh'"
        />
      </hh-page-header>

      @if (catalog && !catalog.enabled) {
        <p class="warning">
          {{ "admin.dbAccessDisabled" | hhTranslate: "Database access is disabled on this IdentityService." }}
        </p>
      }
      @if (message) {
        <p class="error" role="alert">{{ message }}</p>
      }

      <hh-data-table
        [label]="'admin.dbAccessCatalog' | hhTranslate: 'Databases'"
        [columns]="catalogColumns"
        [rows]="catalogRows"
        [loading]="loading"
        [error]="tableError"
        [empty]="!loading && !tableError && !catalogRows.length"
        [emptyMessage]="'admin.dbAccessNoDatabases' | hhTranslate: 'No database in the catalog yet.'"
      >
        <ng-template hhDataTableCell="actions" let-row>
          <div class="action-cell">
            @if (row["consoleGrantId"]) {
              <hh-action-button
                kind="primary"
                mode="icon-only"
                icon="terminal"
                [label]="'admin.dbAccessOpenConsole' | hhTranslate: 'Open SQL console'"
                (pressed)="openConsole(row['consoleGrantId'])"
              />
            } @else if (!row["openGrant"]) {
              <hh-action-button
                kind="secondary"
                mode="icon-only"
                icon="key"
                [label]="'admin.dbAccessRequest' | hhTranslate: 'Request access'"
                (pressed)="chooseDatabase(row['id'])"
              />
            }
          </div>
        </ng-template>
      </hh-data-table>

      <mat-card class="form-card">
        <mat-card-content>
          <form class="request" [formGroup]="form" (ngSubmit)="submit()">
            <mat-form-field appearance="outline">
              <mat-label>{{ "admin.dbAccessDatabase" | hhTranslate: "Database" }}</mat-label>
              <mat-select formControlName="databaseId">
                @for (db of requestableDatabases; track db.id) {
                  <mat-option [value]="db.id">{{ db.displayName }} ({{ db.dataClass }})</mat-option>
                }
              </mat-select>
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>{{ "admin.dbAccessLevel" | hhTranslate: "Level" }}</mat-label>
              <mat-select formControlName="level">
                @for (level of levels; track level) {
                  <mat-option [value]="level">{{ levelLabel(level) }}</mat-option>
                }
              </mat-select>
            </mat-form-field>
            @if (tenantScoped) {
              <mat-form-field appearance="outline" class="tenant">
                <mat-label>{{ "admin.dbAccessTenant" | hhTranslate: "Tenant" }}</mat-label>
                <mat-select formControlName="tenantKey" data-testid="tenant-select">
                  @for (tenant of tenants; track tenant.key) {
                    <mat-option [value]="tenant.key">{{ tenant.displayName }} ({{ tenant.key }})</mat-option>
                  }
                  <mat-option [value]="crossTenantValue">{{
                    "admin.dbAccessCrossTenantOption" | hhTranslate: "All tenants (cross-tenant, break-glass)"
                  }}</mat-option>
                </mat-select>
                <mat-hint>{{
                  "admin.dbAccessTenantHint"
                    | hhTranslate: "This database isolates tenants with RLS: you only see the chosen tenant's rows."
                }}</mat-hint>
              </mat-form-field>
            }
            <mat-form-field appearance="outline">
              <mat-label>{{ "admin.dbAccessDuration" | hhTranslate: "Duration (minutes)" }}</mat-label>
              <input matInput type="number" min="5" [max]="policy?.maxMinutes ?? 240" formControlName="durationMinutes" />
            </mat-form-field>
            @if (policy?.requiresTicket) {
              <mat-form-field appearance="outline">
                <mat-label>{{ "admin.dbAccessTicket" | hhTranslate: "Ticket number" }}</mat-label>
                <input matInput formControlName="ticketRef" maxlength="64" />
              </mat-form-field>
            }
            <mat-form-field appearance="outline" class="reason">
              <mat-label>{{ "admin.reason" | hhTranslate: "Reason" }}</mat-label>
              <textarea matInput formControlName="reason" rows="2" [attr.maxlength]="reasonMaxLength"></textarea>
              <mat-hint>{{ form.controls.reason.value.trim().length }} / {{ reasonMaxLength }}</mat-hint>
            </mat-form-field>
            @if (catalog?.exportEnabled && form.controls.level.value !== "ddl") {
              <mat-checkbox formControlName="export">{{
                "admin.dbAccessExport" | hhTranslate: "Allow CSV export"
              }}</mat-checkbox>
            }
            <hh-action-button
              type="submit"
              kind="primary"
              icon="key"
              [disabled]="!canSubmit"
              [label]="'admin.dbAccessRequest' | hhTranslate: 'Request access'"
            />
          </form>
          @if (policy) {
            <p class="policy" data-testid="policy">{{ policyText(policy) }}</p>
          }
          @if (isCrossTenantRequest) {
            <p class="cross-tenant" role="alert" data-testid="cross-tenant-warning">
              {{
                "admin.dbAccessCrossTenantWarning"
                  | hhTranslate
                    : "Without a tenant this grant reads every tenant's rows: break-glass, two approvers and a ticket."
              }}
            </p>
          }
        </mat-card-content>
      </mat-card>

      <mat-tab-group (selectedIndexChange)="onTab($event)">
        <mat-tab [label]="'admin.dbAccessMyGrants' | hhTranslate: 'My grants'"></mat-tab>
        @if (catalog?.isApprover) {
          <mat-tab [label]="'admin.dbAccessApprovals' | hhTranslate: 'Waiting for my approval'"></mat-tab>
        }
        @if (catalog?.isApprover || catalog?.isSuperAdmin) {
          <mat-tab [label]="'admin.dbAccessAllGrants' | hhTranslate: 'All grants'"></mat-tab>
        }
      </mat-tab-group>

      <hh-data-table
        [label]="'admin.dbAccessGrants' | hhTranslate: 'Grants'"
        [columns]="grantColumns"
        [rows]="grantRows"
        [loading]="grantsLoading"
        [empty]="!grantsLoading && !grantRows.length"
        [emptyMessage]="'admin.dbAccessNoGrants' | hhTranslate: 'No grants.'"
      >
        <ng-template hhDataTableCell="tenantText" let-row>
          <span [class.cross-tenant]="row['crossTenant']" [class.tenant-badge]="!!row['tenantKey']">{{
            row["tenantText"]
          }}</span>
        </ng-template>
        <ng-template hhDataTableCell="actions" let-row>
          <div class="action-cell">
            @if (row["canDecide"]) {
              <hh-action-button
                kind="primary"
                mode="icon-only"
                icon="check"
                [label]="'admin.approve' | hhTranslate: 'Approve'"
                [disabled]="busy"
                (pressed)="approve(row)"
              />
              <hh-action-button
                kind="secondary"
                mode="icon-only"
                icon="close"
                [label]="'admin.reject' | hhTranslate: 'Reject'"
                [disabled]="busy"
                (pressed)="reject(row)"
              />
            }
            @if (row["status"] === "active" && row["requestedByMe"]) {
              <hh-action-button
                kind="secondary"
                mode="icon-only"
                icon="terminal"
                [label]="'admin.dbAccessOpenConsole' | hhTranslate: 'Open SQL console'"
                (pressed)="openConsole(row['id'])"
              />
            }
            @if (canRevoke(row)) {
              <hh-action-button
                kind="danger"
                mode="icon-only"
                icon="link_off"
                [label]="'admin.revoke' | hhTranslate: 'Revoke'"
                [disabled]="busy"
                (pressed)="revoke(row)"
              />
            }
          </div>
        </ng-template>
      </hh-data-table>

      <mat-form-field appearance="outline" class="comment">
        <mat-label>{{ "admin.dbAccessComment" | hhTranslate: "Comment for approve / reject / revoke (optional)" }}</mat-label>
        <input matInput [formControl]="comment" maxlength="500" />
      </mat-form-field>

      <h2 class="section-title">{{ "admin.dbAccessAudit" | hhTranslate: "Statement audit" }}</h2>
      <hh-data-table
        [label]="'admin.dbAccessAudit' | hhTranslate: 'Statement audit'"
        [columns]="auditColumns"
        [rows]="auditRows"
        [loading]="auditLoading"
        [empty]="!auditLoading && !auditRows.length"
        [emptyMessage]="'admin.dbAccessNoAudit' | hhTranslate: 'No statements yet.'"
      />

      <h2 class="section-title">{{ "admin.dbAccessMasking" | hhTranslate: "Column masking" }}</h2>
      <p class="note">
        {{
          "admin.dbAccessMaskingHelp"
            | hhTranslate
              : "Masked columns are hidden by the gateway on read grants. A change applies only after another approver accepts it."
        }}
      </p>
      @if (canGovernMasking) {
        <mat-card class="form-card">
          <mat-card-content>
            <form class="request" [formGroup]="maskForm" (ngSubmit)="proposeMask()">
              <mat-form-field appearance="outline">
                <mat-label>{{ "admin.dbAccessDatabase" | hhTranslate: "Database" }}</mat-label>
                <mat-select formControlName="db">
                  @for (db of catalog?.databases ?? []; track db.id) {
                    <mat-option [value]="db.name">{{ db.displayName }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Schema</mat-label>
                <input matInput formControlName="schema" maxlength="63" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>{{ "admin.dbAccessTable" | hhTranslate: "Table" }}</mat-label>
                <input matInput formControlName="table" maxlength="63" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>{{ "admin.dbAccessColumn" | hhTranslate: "Column" }}</mat-label>
                <input matInput formControlName="column" maxlength="63" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>{{ "admin.dbAccessMaskAction" | hhTranslate: "Change" }}</mat-label>
                <mat-select formControlName="action">
                  <mat-option value="upsert">{{ "admin.dbAccessMaskUpsert" | hhTranslate: "Add or change" }}</mat-option>
                  <mat-option value="delete">{{ "admin.dbAccessMaskDelete" | hhTranslate: "Remove" }}</mat-option>
                </mat-select>
              </mat-form-field>
              @if (maskForm.controls.action.value === "upsert") {
                <mat-form-field appearance="outline">
                  <mat-label>{{ "admin.dbAccessLabel" | hhTranslate: "Label" }}</mat-label>
                  <mat-select formControlName="label">
                    <mat-option value="sensitive">sensitive</mat-option>
                    <mat-option value="secret">secret</mat-option>
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ "admin.dbAccessMask" | hhTranslate: "Mask" }}</mat-label>
                  <mat-select formControlName="mask">
                    @for (mask of masks; track mask) {
                      <mat-option [value]="mask">{{ mask }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
              }
              <mat-form-field appearance="outline" class="reason">
                <mat-label>{{ "admin.reason" | hhTranslate: "Reason" }}</mat-label>
                <input matInput formControlName="reason" [attr.maxlength]="reasonMaxLength" />
              </mat-form-field>
              <hh-action-button
                type="submit"
                kind="primary"
                icon="shield"
                [disabled]="!canProposeMask"
                [label]="'admin.dbAccessProposeMask' | hhTranslate: 'Propose change'"
              />
            </form>
          </mat-card-content>
        </mat-card>
      }
      <hh-data-table
        [label]="'admin.dbAccessMaskChanges' | hhTranslate: 'Masking changes'"
        [columns]="changeColumns"
        [rows]="changeRows"
        [empty]="!changeRows.length"
        [emptyMessage]="'admin.dbAccessNoMaskChanges' | hhTranslate: 'No masking changes.'"
      >
        <ng-template hhDataTableCell="actions" let-row>
          @if (row["status"] === "pending" && !row["requestedByMe"] && canGovernMasking) {
            <div class="action-cell">
              <hh-action-button
                kind="primary"
                mode="icon-only"
                icon="check"
                [label]="'admin.approve' | hhTranslate: 'Approve'"
                [disabled]="busy"
                (pressed)="decideMask(row, true)"
              />
              <hh-action-button
                kind="secondary"
                mode="icon-only"
                icon="close"
                [label]="'admin.reject' | hhTranslate: 'Reject'"
                [disabled]="busy"
                (pressed)="decideMask(row, false)"
              />
            </div>
          }
        </ng-template>
      </hh-data-table>
      <hh-data-table
        [label]="'admin.dbAccessMaskRules' | hhTranslate: 'Masked columns'"
        [columns]="maskColumns"
        [rows]="maskRows"
        [empty]="!maskRows.length"
        [emptyMessage]="'admin.dbAccessNoMaskRules' | hhTranslate: 'No masked columns.'"
      />

      @if (catalog?.isSuperAdmin) {
        <h2 class="section-title">{{ "admin.dbAccessCatalogAdmin" | hhTranslate: "Add a database" }}</h2>
        <mat-card class="form-card">
          <mat-card-content>
            <form class="request" [formGroup]="databaseForm" (ngSubmit)="addDatabase()">
              <mat-form-field appearance="outline">
                <mat-label>{{ "admin.dbAccessDbName" | hhTranslate: "Postgres name (osdb_…)" }}</mat-label>
                <input matInput formControlName="name" maxlength="63" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>{{ "admin.displayName" | hhTranslate: "Display name" }}</mat-label>
                <input matInput formControlName="displayName" maxlength="128" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>{{ "admin.dbAccessService" | hhTranslate: "Service" }}</mat-label>
                <input matInput formControlName="service" maxlength="128" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>{{ "admin.dbAccessDataClass" | hhTranslate: "Data class (2.8)" }}</mat-label>
                <mat-select formControlName="dataClass">
                  @for (dataClass of dataClasses; track dataClass) {
                    <mat-option [value]="dataClass">{{ dataClass }}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>{{ "admin.dbAccessApproverGroup" | hhTranslate: "Approver group (optional)" }}</mat-label>
                <input matInput formControlName="approverGroupKey" maxlength="128" placeholder="openship-db-approvers-…" />
              </mat-form-field>
              <mat-checkbox formControlName="tenantRls">{{
                "admin.dbAccessTenantRls" | hhTranslate: "Tenant RLS (grants may be limited to one tenant)"
              }}</mat-checkbox>
              <hh-action-button
                type="submit"
                kind="primary"
                icon="add"
                [disabled]="!canAddDatabase"
                [label]="'admin.add' | hhTranslate: 'Add'"
              />
            </form>
          </mat-card-content>
        </mat-card>
      }
    </hh-page-layout>
  `,
  styles: [
    `
      .form-card {
        margin: var(--space-lg) 0;
      }
      .request {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-md);
        align-items: flex-start;
      }
      .reason {
        flex: 1 1 24rem;
      }
      .comment {
        width: 100%;
        margin-top: var(--space-sm);
      }
      .action-cell {
        display: flex;
        gap: var(--space-sm);
      }
      .section-title {
        margin: var(--space-lg) 0 var(--space-sm);
      }
      .policy,
      .note,
      .warning,
      .error {
        margin: var(--space-sm) 0;
      }
      .error {
        color: var(--color-danger);
      }
      .cross-tenant {
        color: var(--color-danger);
        font-weight: 600;
      }
      .tenant-badge {
        font-weight: 600;
      }
      .tenant {
        flex: 0 1 18rem;
      }
    `,
  ],
})
export class DbAccessPageComponent implements OnInit {
  private readonly api = inject(DbAccessApiService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly router = inject(Router);

  readonly levels = DB_ACCESS_LEVELS;
  readonly dataClasses = DB_DATA_CLASSES;
  readonly masks = ["full", "partial", "hash", "null"] as const;
  readonly reasonMaxLength = REASON_MAX_LENGTH;
  /** Select value for "no tenant" on a tenant-RLS database (cross-tenant, break-glass). */
  readonly crossTenantValue = CROSS_TENANT;

  readonly form = new FormGroup({
    databaseId: new FormControl<string>("", { nonNullable: true }),
    level: new FormControl<DbAccessLevel>("read", { nonNullable: true }),
    durationMinutes: new FormControl<number>(60, { nonNullable: true }),
    reason: new FormControl<string>("", { nonNullable: true }),
    ticketRef: new FormControl<string>("", { nonNullable: true }),
    export: new FormControl<boolean>(false, { nonNullable: true }),
    /** Tenant key, or CROSS_TENANT; only used on a tenant-RLS database. */
    tenantKey: new FormControl<string>(CROSS_TENANT, { nonNullable: true }),
  });
  readonly comment = new FormControl<string>("", { nonNullable: true });
  readonly maskForm = new FormGroup({
    action: new FormControl<"upsert" | "delete">("upsert", { nonNullable: true }),
    db: new FormControl<string>("", { nonNullable: true }),
    schema: new FormControl<string>("public", { nonNullable: true }),
    table: new FormControl<string>("", { nonNullable: true }),
    column: new FormControl<string>("", { nonNullable: true }),
    label: new FormControl<string>("sensitive", { nonNullable: true }),
    mask: new FormControl<string>("full", { nonNullable: true }),
    reason: new FormControl<string>("", { nonNullable: true }),
  });
  readonly databaseForm = new FormGroup({
    name: new FormControl<string>("", { nonNullable: true }),
    displayName: new FormControl<string>("", { nonNullable: true }),
    service: new FormControl<string>("", { nonNullable: true }),
    dataClass: new FormControl<DbDataClass>("secret", { nonNullable: true }),
    approverGroupKey: new FormControl<string>("", { nonNullable: true }),
    tenantRls: new FormControl<boolean>(false, { nonNullable: true }),
  });

  catalog: DbAccessCatalog | null = null;
  grants: DbAccessGrant[] = [];
  audit: DbAccessAuditRecord[] = [];
  maskRules: DbColumnClassification[] = [];
  maskChanges: DbColumnClassificationChange[] = [];
  tab: GrantTab = "mine";
  loading = false;
  grantsLoading = false;
  auditLoading = false;
  busy = false;
  message = "";
  tableError = "";

  ngOnInit(): void {
    // A newly chosen database starts on the first tenant (tenant-scoped is the normal case).
    this.form.controls.databaseId.valueChanges.subscribe(() => this.resetTenant());
    this.load();
  }

  get requestableDatabases(): DbAccessDatabase[] {
    return (this.catalog?.databases ?? []).filter((db) => db.isActive && !db.myOpenGrant);
  }

  get selectedDatabase(): DbAccessDatabase | undefined {
    return this.catalog?.databases.find((db) => db.id === this.form.controls.databaseId.value);
  }

  /** Tenants the requester may act for (from the catalog). */
  get tenants(): DbAccessTenantOption[] {
    return this.catalog?.tenants ?? [];
  }

  /** The selected database isolates tenants and the level can be limited to one (never ddl). */
  get tenantScoped(): boolean {
    return !!this.selectedDatabase?.tenantRls && this.form.controls.level.value !== "ddl";
  }

  /** The request reads every tenant of a tenant-RLS database (break-glass policy applies). */
  get isCrossTenantRequest(): boolean {
    return !!this.selectedDatabase?.tenantRls && this.selectedTenantKey === null;
  }

  /** Tenant to send, or null for none. */
  get selectedTenantKey(): string | null {
    if (!this.tenantScoped) return null;
    const key = this.form.controls.tenantKey.value;
    return key && key !== CROSS_TENANT ? key : null;
  }

  get policy(): DbAccessLevelPolicy | null {
    const db = this.selectedDatabase;
    const level = this.form.controls.level.value;
    const source = this.isCrossTenantRequest && db?.crossTenantPolicies ? db.crossTenantPolicies : db?.policies;
    return source?.find((p) => p.level === level) ?? null;
  }

  get canSubmit(): boolean {
    const value = this.form.getRawValue();
    const policy = this.policy;
    const reason = value.reason.trim();
    return (
      !!this.catalog?.enabled &&
      !this.busy &&
      !!policy?.allowed &&
      value.durationMinutes >= 5 &&
      value.durationMinutes <= policy.maxMinutes &&
      reason.length >= REASON_MIN_LENGTH &&
      reason.length <= REASON_MAX_LENGTH &&
      (!policy.requiresTicket || TICKET_PATTERN.test(value.ticketRef.trim()))
    );
  }

  get canGovernMasking(): boolean {
    return !!(this.catalog?.isApprover || this.catalog?.isSuperAdmin);
  }

  get canProposeMask(): boolean {
    const v = this.maskForm.getRawValue();
    return (
      !this.busy &&
      DB_NAME_PATTERN.test(v.db) &&
      IDENTIFIER_PATTERN.test(v.schema.trim()) &&
      IDENTIFIER_PATTERN.test(v.table.trim()) &&
      IDENTIFIER_PATTERN.test(v.column.trim()) &&
      v.reason.trim().length >= REASON_MIN_LENGTH
    );
  }

  get canAddDatabase(): boolean {
    const v = this.databaseForm.getRawValue();
    return !this.busy && DB_NAME_PATTERN.test(v.name.trim()) && v.displayName.trim().length > 0;
  }

  get catalogRows(): Record<string, unknown>[] {
    return (this.catalog?.databases ?? []).map((db) => ({
      id: db.id,
      displayName: db.displayName,
      name: db.name,
      service: db.service ?? "",
      dataClass: db.dataClass,
      approverGroupKey: db.approverGroupKey,
      tenantRls: db.tenantRls ? this.i18n.t("admin.yes", "Yes") : "",
      openGrant: db.myOpenGrant ? this.statusLabel(db.myOpenGrant.status) : "",
      consoleGrantId: db.myOpenGrant?.status === "active" ? db.myOpenGrant.id : null,
    }));
  }

  get catalogColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "displayName", label: this.i18n.t("admin.dbAccessDatabase", "Database") },
      { key: "name", label: this.i18n.t("admin.dbAccessDbName", "Postgres name (osdb_…)") },
      { key: "service", label: this.i18n.t("admin.dbAccessService", "Service") },
      { key: "dataClass", label: this.i18n.t("admin.dbAccessDataClass", "Data class (2.8)") },
      { key: "approverGroupKey", label: this.i18n.t("admin.dbAccessApproverGroup", "Approver group") },
      { key: "tenantRls", label: this.i18n.t("admin.dbAccessTenantRlsColumn", "Tenant RLS") },
      { key: "openGrant", label: this.i18n.t("admin.dbAccessMyAccess", "My access") },
      { key: "actions", label: this.i18n.t("admin.actions", "Actions"), sortable: false, hideable: false },
    ];
  }

  get grantRows(): Record<string, unknown>[] {
    return this.grants.map((grant) => ({
      ...grant,
      approvalsText: `${grant.approvals.filter((a) => a.decision === "approve").length}/${grant.requiredApprovals}`,
      approvers: grant.approvals.map((a) => a.approverEmail).join(", "),
      tenantKey: grant.tenantKey ?? null,
      crossTenant: !!grant.crossTenant,
      tenantText: this.tenantText(grant),
    }));
  }

  get grantColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "status", label: this.i18n.t("admin.status", "Status"), computed: (row) => this.statusLabel(String(row["status"])) },
      { key: "db", label: this.i18n.t("admin.dbAccessDatabase", "Database") },
      { key: "tenantText", label: this.i18n.t("admin.dbAccessTenant", "Tenant") },
      { key: "dataClass", label: this.i18n.t("admin.dbAccessDataClass", "Data class (2.8)") },
      { key: "level", label: this.i18n.t("admin.dbAccessLevel", "Level"), computed: (row) => this.levelLabel(row["level"] as DbAccessLevel) },
      { key: "requestedByEmail", label: this.i18n.t("admin.requester", "Requester") },
      { key: "approvalsText", label: this.i18n.t("admin.dbAccessApprovalCount", "Approvals") },
      { key: "approvers", label: this.i18n.t("admin.approver", "Approver") },
      { key: "requestedAt", label: this.i18n.t("admin.requested", "Requested"), format: "dateTime" },
      { key: "expiresAt", label: this.i18n.t("admin.validUntil", "Valid until"), format: "dateTime" },
      { key: "ticketRef", label: this.i18n.t("admin.dbAccessTicket", "Ticket number") },
      { key: "reason", label: this.i18n.t("admin.reason", "Reason") },
      { key: "actions", label: this.i18n.t("admin.actions", "Actions"), sortable: false, hideable: false },
    ];
  }

  get auditRows(): Record<string, unknown>[] {
    return this.audit.map((record) => ({
      ...record,
      rows: record.rowsAffected ? `${record.rowsReturned} / ${record.rowsAffected}` : String(record.rowsReturned),
      sourceText: record.sourceReason ? `${record.source} (${record.sourceReason})` : record.source,
    }));
  }

  get auditColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "time", label: this.i18n.t("admin.time", "Time"), format: "dateTime" },
      { key: "email", label: this.i18n.t("admin.user", "User") },
      { key: "db", label: this.i18n.t("admin.dbAccessDatabase", "Database") },
      { key: "tenantKey", label: this.i18n.t("admin.dbAccessTenant", "Tenant") },
      { key: "level", label: this.i18n.t("admin.dbAccessLevel", "Level") },
      { key: "sourceText", label: this.i18n.t("admin.dbAccessSource", "Source") },
      { key: "statementNormalized", label: this.i18n.t("admin.dbAccessStatement", "Statement (literals removed)") },
      { key: "rows", label: this.i18n.t("admin.dbAccessRows", "Rows (read / changed)") },
      { key: "durationMs", label: this.i18n.t("admin.dbAccessDuration", "ms") },
      { key: "outcome", label: this.i18n.t("admin.dbAccessOutcome", "Outcome") },
      { key: "blockReason", label: this.i18n.t("admin.dbAccessBlockReason", "Blocked because") },
      { key: "exportSha256", label: this.i18n.t("admin.dbAccessExportHash", "Export sha256") },
    ];
  }

  get maskRows(): Record<string, unknown>[] {
    return this.maskRules.map((rule) => ({ ...rule }));
  }

  get maskColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "db", label: this.i18n.t("admin.dbAccessDatabase", "Database") },
      { key: "schema", label: "Schema" },
      { key: "table", label: this.i18n.t("admin.dbAccessTable", "Table") },
      { key: "column", label: this.i18n.t("admin.dbAccessColumn", "Column") },
      { key: "label", label: this.i18n.t("admin.dbAccessLabel", "Label") },
      { key: "mask", label: this.i18n.t("admin.dbAccessMask", "Mask") },
      { key: "changedByEmail", label: this.i18n.t("admin.changedBy", "Changed by") },
    ];
  }

  get changeRows(): Record<string, unknown>[] {
    return this.maskChanges.map((change) => ({
      ...change,
      target: `${change.db}.${change.schema}.${change.table}.${change.column}`,
      rule: change.action === "delete" ? "—" : `${change.label} / ${change.mask}`,
    }));
  }

  get changeColumns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "status", label: this.i18n.t("admin.status", "Status") },
      { key: "action", label: this.i18n.t("admin.dbAccessMaskAction", "Change") },
      { key: "target", label: this.i18n.t("admin.dbAccessColumn", "Column") },
      { key: "rule", label: this.i18n.t("admin.dbAccessMask", "Mask") },
      { key: "requestedByEmail", label: this.i18n.t("admin.requester", "Requester") },
      { key: "decidedByEmail", label: this.i18n.t("admin.approver", "Approver") },
      { key: "reason", label: this.i18n.t("admin.reason", "Reason") },
      { key: "actions", label: this.i18n.t("admin.actions", "Actions"), sortable: false, hideable: false },
    ];
  }

  load(): void {
    this.loading = true;
    this.tableError = "";
    this.api.catalog().subscribe({
      next: (catalog) => {
        this.catalog = catalog;
        this.loading = false;
        if (!this.form.controls.databaseId.value && this.requestableDatabases.length)
          this.form.controls.databaseId.setValue(this.requestableDatabases[0].id);
        else this.resetTenant(false);
        if (!this.maskForm.controls.db.value && catalog.databases.length)
          this.maskForm.controls.db.setValue(catalog.databases[0].name);
        this.cdr.markForCheck();
        this.loadGrants();
        this.loadAudit();
        this.loadMasking();
      },
      error: (error: HttpErrorResponse) => {
        this.loading = false;
        this.tableError = this.describe(error);
        this.cdr.markForCheck();
      },
    });
  }

  onTab(index: number): void {
    const tabs: GrantTab[] = ["mine"];
    if (this.catalog?.isApprover) tabs.push("approvals");
    if (this.catalog?.isApprover || this.catalog?.isSuperAdmin) tabs.push("all");
    this.tab = tabs[index] ?? "mine";
    this.loadGrants();
  }

  loadGrants(): void {
    this.grantsLoading = true;
    this.api.grants(this.tab).subscribe({
      next: (grants) => {
        this.grants = grants;
        this.grantsLoading = false;
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => {
        this.grantsLoading = false;
        this.message = this.describe(error);
        this.cdr.markForCheck();
      },
    });
  }

  loadAudit(): void {
    this.auditLoading = true;
    this.api.audit({ take: 200 }).subscribe({
      next: (records) => {
        this.audit = records;
        this.auditLoading = false;
        this.cdr.markForCheck();
      },
      error: () => {
        this.auditLoading = false;
        this.cdr.markForCheck();
      },
    });
  }

  loadMasking(): void {
    this.api.classification().subscribe({
      next: (rules) => {
        this.maskRules = rules;
        this.cdr.markForCheck();
      },
    });
    this.api.classificationChanges().subscribe({
      next: (changes) => {
        this.maskChanges = changes;
        this.cdr.markForCheck();
      },
    });
  }

  chooseDatabase(id: unknown): void {
    this.form.controls.databaseId.setValue(String(id));
    this.cdr.markForCheck();
  }

  openConsole(grantId: unknown): void {
    void this.router.navigate(["/iam/db-access/console", String(grantId)]);
  }

  submit(): void {
    if (!this.canSubmit) return;
    const value = this.form.getRawValue();
    const request: CreateDbAccessGrantRequest = {
      databaseId: value.databaseId,
      level: value.level,
      durationMinutes: value.durationMinutes,
      reason: value.reason.trim(),
      ticketRef: value.ticketRef.trim() || null,
      export: value.level !== "ddl" && !!this.catalog?.exportEnabled && value.export,
    };
    const tenantKey = this.selectedTenantKey;
    if (tenantKey) request.tenantKey = tenantKey;
    this.act(this.api.request(request), () => this.form.patchValue({ reason: "", ticketRef: "", export: false }));
  }

  /** Grant's tenant for the approvals and grants lists; cross-tenant is spelled out. */
  tenantText(grant: Pick<DbAccessGrant, "tenantKey" | "crossTenant">): string {
    if (grant.tenantKey) {
      const tenant = this.tenants.find((t) => t.key === grant.tenantKey);
      return tenant ? `${tenant.displayName} (${tenant.key})` : grant.tenantKey;
    }
    if (grant.crossTenant) return this.i18n.t("admin.dbAccessCrossTenant", "Cross-tenant (all tenants)");
    return "";
  }

  /** On a tenant-RLS database start on the first tenant the user may act for, else cross-tenant. */
  private resetTenant(force = true): void {
    const current = this.form.controls.tenantKey.value;
    const keys = this.tenants.map((t) => t.key);
    if (!force && (current === CROSS_TENANT || keys.includes(current))) return;
    this.form.controls.tenantKey.setValue(keys[0] ?? CROSS_TENANT, { emitEvent: false });
  }

  approve(row: Record<string, unknown>): void {
    this.act(this.api.approve(String(row["id"]), this.commentValue()), () => this.comment.setValue(""));
  }

  reject(row: Record<string, unknown>): void {
    this.act(this.api.reject(String(row["id"]), this.commentValue()), () => this.comment.setValue(""));
  }

  canRevoke(row: Record<string, unknown>): boolean {
    const status = row["status"];
    if (status !== "pending" && status !== "active") return false;
    return row["requestedByMe"] === true || !!this.catalog?.isApprover || !!this.catalog?.isSuperAdmin;
  }

  revoke(row: Record<string, unknown>): void {
    if (!this.canRevoke(row)) return;
    this.act(this.api.revoke(String(row["id"]), this.commentValue()), () => this.comment.setValue(""));
  }

  proposeMask(): void {
    if (!this.canProposeMask) return;
    const v = this.maskForm.getRawValue();
    this.act(
      this.api.proposeClassification({
        action: v.action,
        db: v.db,
        schema: v.schema.trim(),
        table: v.table.trim(),
        column: v.column.trim(),
        label: v.action === "upsert" ? v.label : null,
        mask: v.action === "upsert" ? v.mask : null,
        reason: v.reason.trim(),
      }),
      () => this.maskForm.patchValue({ table: "", column: "", reason: "" }),
    );
  }

  decideMask(row: Record<string, unknown>, approve: boolean): void {
    this.act(this.api.decideClassification(String(row["id"]), approve));
  }

  addDatabase(): void {
    if (!this.canAddDatabase) return;
    const v = this.databaseForm.getRawValue();
    this.act(
      this.api.addDatabase({
        name: v.name.trim(),
        displayName: v.displayName.trim(),
        service: v.service.trim() || null,
        dataClass: v.dataClass,
        approverGroupKey: v.approverGroupKey.trim() || null,
        isActive: true,
        tenantRls: v.tenantRls,
      }),
      () => this.databaseForm.reset(),
    );
  }

  levelLabel(level: DbAccessLevel): string {
    switch (level) {
      case "read":
        return this.i18n.t("admin.dbAccessLevelRead", "read (masked)");
      case "read-unmasked":
        return this.i18n.t("admin.dbAccessLevelReadUnmasked", "read unmasked");
      case "write":
        return this.i18n.t("admin.dbAccessLevelWrite", "write (confirmed transactions)");
      default:
        return this.i18n.t("admin.dbAccessLevelDdl", "ddl (break-glass)");
    }
  }

  statusLabel(status: string): string {
    return this.i18n.t(`admin.dbAccessStatus.${status}`, status);
  }

  policyText(policy: DbAccessLevelPolicy): string {
    if (!policy.allowed) return this.i18n.t("admin.dbAccessNotAllowed", "This level is not available here.");
    const parts = [
      policy.selfService
        ? this.i18n.t("admin.dbAccessSelfService", "Granted at once (openship-db-readers).")
        : this.i18n
            .t("admin.dbAccessNeedsApprovals", "Needs {{n}} approver(s), never yourself.")
            .replace("{{n}}", String(policy.requiredApprovals)),
      this.i18n.t("admin.dbAccessMaxMinutes", "At most {{n}} minutes.").replace("{{n}}", String(policy.maxMinutes)),
    ];
    if (policy.requiresPasskey)
      parts.push(this.i18n.t("admin.dbAccessPasskey", "Sign in with a passkey within 15 minutes (you and the approvers)."));
    if (policy.requiresTicket) parts.push(this.i18n.t("admin.dbAccessTicketRequired", "A ticket number is required."));
    if (policy.breakGlass) parts.push(this.i18n.t("admin.dbAccessBreakGlass", "Break-glass: reviewed after use."));
    if (this.isCrossTenantRequest)
      parts.push(this.i18n.t("admin.dbAccessCrossTenantPolicy", "Cross-tenant: every tenant's rows are visible."));
    return parts.join(" ");
  }

  private commentValue(): string | null {
    return this.comment.value.trim() || null;
  }

  private act(request: Observable<unknown>, done?: () => void): void {
    this.busy = true;
    this.message = "";
    request.subscribe({
      next: () => {
        this.busy = false;
        done?.();
        this.load();
      },
      error: (error: HttpErrorResponse) => {
        this.busy = false;
        this.message = this.describe(error);
        this.cdr.markForCheck();
        if (error.status === 409) this.load();
      },
    });
  }

  describe(error: HttpErrorResponse): string {
    const code = (error.error as { errorCode?: string } | null)?.errorCode;
    switch (code) {
      case "step_up_required":
        return this.i18n.t(
          "admin.dbAccessStepUp",
          "This needs a fresh MFA sign-in. Sign out, sign in again with MFA, then retry within 15 minutes.",
        );
      case "passkey_step_up_required":
        return this.i18n.t(
          "admin.dbAccessPasskeyStepUp",
          "This database needs a passkey sign-in within the last 15 minutes.",
        );
      case "db_access_self_approval":
        return this.i18n.t("admin.dbAccessSelfApproval", "You made this request; another approver must decide it.");
      case "db_access_not_approver":
        return this.i18n.t("admin.dbAccessNotApprover", "You are not in this database's approver group.");
      case "db_access_grant_open":
        return this.i18n.t(
          "admin.dbAccessGrantOpen",
          "You already have an open request or grant on this database; revoke it first.",
        );
      case "db_access_already_decided":
        return this.i18n.t("admin.dbAccessAlreadyDecided", "You already decided this request.");
      case "db_access_not_pending":
        return this.i18n.t("admin.dbAccessNotPending", "This request is no longer pending.");
      case "db_access_disabled":
        return this.i18n.t("admin.dbAccessDisabled", "Database access is disabled on this IdentityService.");
      case "db_access_tenant_not_allowed":
        return this.i18n.t("admin.dbAccessTenantNotAllowed", "You cannot act for this tenant, or it is not active.");
    }
    if (error.status === 400) {
      const fields = Object.values(
        (error.error as { errors?: Record<string, string[]> } | null)?.errors ?? {},
      ).flat();
      if (fields.length) return fields.join(" ");
    }
    const detail = (error.error as { detail?: string } | null)?.detail;
    if (detail) return detail;
    return this.i18n.t("admin.dbAccessFailed", "The database access request failed.");
  }
}
