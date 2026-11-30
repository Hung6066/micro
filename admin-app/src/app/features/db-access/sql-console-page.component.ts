import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  OnDestroy,
  OnInit,
  inject,
} from "@angular/core";
import { CommonModule } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { ActivatedRoute, RouterLink } from "@angular/router";
import { FormControl, FormGroup, ReactiveFormsModule } from "@angular/forms";
import { MatCardModule } from "@angular/material/card";
import { MatFormFieldModule } from "@angular/material/form-field";
import { MatInputModule } from "@angular/material/input";
import { MatSelectModule } from "@angular/material/select";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
} from "@his-hope/frontend-foundation/ui";
import {
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import {
  DbAccessApiService,
  DbAccessCatalog,
  DbAccessGrant,
  DbQueryRequest,
  DbQueryResult,
} from "../../core/services/db-access-api.service";

export const LEADER_REASON_MIN_LENGTH = 5;

/** Renders one result cell; masked values arrive already masked from the gateway. */
export function formatCell(value: unknown): string {
  if (value === null || value === undefined) return "NULL";
  if (typeof value === "object") return JSON.stringify(value);
  return String(value);
}

/**
 * SQL console for one active grant. Every call goes to IdentityService, which mints a fresh
 * session token and forwards to db-access-gateway; statements are checked, limited, masked and
 * audited there. Writes run in a transaction that must be committed or rolled back here.
 */
@Component({
  selector: "app-sql-console-page",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    CommonModule,
    ReactiveFormsModule,
    RouterLink,
    MatCardModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    HisHopeActionButtonComponent,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeTranslatePipe,
  ],
  template: `
    <hh-page-layout>
      <hh-page-header
        hhPageHeader
        [title]="'admin.dbAccessConsole' | hhTranslate: 'SQL console'"
        [subtitle]="subtitle"
      >
        <a routerLink="/iam/db-access">{{ "admin.back" | hhTranslate: "Back" }}</a>
      </hh-page-header>

      @if (message) {
        <p class="error" role="alert">{{ message }}</p>
      }
      @if (grant && grant.status !== "active") {
        <p class="warning">{{ "admin.dbAccessGrantInactive" | hhTranslate: "This grant is not active any more." }}</p>
      }

      <mat-card>
        <mat-card-content>
          <form [formGroup]="form" (ngSubmit)="run()">
            <mat-form-field appearance="outline" class="sql">
              <mat-label>SQL</mat-label>
              <textarea
                matInput
                formControlName="sql"
                rows="8"
                spellcheck="false"
                data-testid="sql"
              ></textarea>
              <mat-hint>{{
                "admin.dbAccessOneStatement"
                  | hhTranslate
                    : "One statement at a time; results are limited to 1 000 rows and sensitive columns are masked."
              }}</mat-hint>
            </mat-form-field>
            <div class="controls">
              @if (isRead) {
                <mat-form-field appearance="outline">
                  <mat-label>{{ "admin.dbAccessSource" | hhTranslate: "Source" }}</mat-label>
                  <mat-select formControlName="source">
                    <mat-option value="replica">{{ "admin.dbAccessReplica" | hhTranslate: "Replica" }}</mat-option>
                    <mat-option value="leader">{{ "admin.dbAccessLeader" | hhTranslate: "Leader (needs a reason)" }}</mat-option>
                  </mat-select>
                </mat-form-field>
                @if (form.controls.source.value === "leader") {
                  <mat-form-field appearance="outline" class="reason">
                    <mat-label>{{ "admin.dbAccessLeaderReason" | hhTranslate: "Why read from the leader?" }}</mat-label>
                    <input matInput formControlName="reason" maxlength="500" data-testid="leader-reason" />
                  </mat-form-field>
                }
              }
              <hh-action-button
                type="submit"
                kind="primary"
                icon="play_arrow"
                [disabled]="!canRun"
                [label]="'admin.dbAccessRun' | hhTranslate: 'Run'"
              />
              @if (isWrite) {
                <hh-action-button
                  kind="primary"
                  icon="done_all"
                  [disabled]="busy || !transactionOpen"
                  [label]="'admin.dbAccessCommit' | hhTranslate: 'Commit'"
                  (pressed)="commit()"
                />
                <hh-action-button
                  kind="secondary"
                  icon="undo"
                  [disabled]="busy || !transactionOpen"
                  [label]="'admin.dbAccessRollback' | hhTranslate: 'Roll back'"
                  (pressed)="rollback()"
                />
              }
              @if (canExport) {
                <hh-action-button
                  kind="secondary"
                  icon="download"
                  [disabled]="!canRun"
                  [label]="'admin.dbAccessExportCsv' | hhTranslate: 'Export CSV'"
                  (pressed)="exportCsv()"
                />
              }
            </div>
          </form>
        </mat-card-content>
      </mat-card>

      @if (result) {
        @if (result.notice) {
          <p class="notice" data-testid="notice">{{ result.notice }}</p>
        }
        @if (result.rows_affected !== null) {
          <p class="notice">
            {{ "admin.dbAccessRowsAffected" | hhTranslate: "Rows affected" }}: {{ result.rows_affected }}
          </p>
        }
        @if (result.columns.length) {
          <div class="result" role="region" [attr.aria-label]="'admin.dbAccessResult' | hhTranslate: 'Result'">
            <table>
              <thead>
                <tr>
                  @for (column of result.columns; track $index) {
                    <th scope="col">{{ column }}</th>
                  }
                </tr>
              </thead>
              <tbody>
                @for (row of result.rows; track $index) {
                  <tr>
                    @for (cell of row; track $index) {
                      <td>{{ format(cell) }}</td>
                    }
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      }
    </hh-page-layout>
  `,
  styles: [
    `
      .sql {
        width: 100%;
        font-family: var(--font-mono, monospace);
      }
      .controls {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-md);
        align-items: flex-start;
        margin-top: var(--space-md);
      }
      .reason {
        flex: 1 1 20rem;
      }
      .result {
        overflow: auto;
        max-height: 60vh;
        margin-top: var(--space-md);
      }
      table {
        border-collapse: collapse;
        font-family: var(--font-mono, monospace);
        font-size: 0.85rem;
      }
      th,
      td {
        border: 1px solid var(--color-border, #ddd);
        padding: var(--space-xs, 0.125rem) var(--space-sm, 0.375rem);
        text-align: left;
        white-space: pre;
      }
      .notice,
      .warning,
      .error {
        margin: var(--space-sm) 0;
      }
      .error {
        color: var(--color-danger);
      }
    `,
  ],
})
export class SqlConsolePageComponent implements OnInit, OnDestroy {
  private readonly api = inject(DbAccessApiService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly route = inject(ActivatedRoute);

  readonly form = new FormGroup({
    sql: new FormControl<string>("", { nonNullable: true }),
    source: new FormControl<"replica" | "leader">("replica", { nonNullable: true }),
    reason: new FormControl<string>("", { nonNullable: true }),
  });

  grantId = "";
  grant: DbAccessGrant | null = null;
  catalog: DbAccessCatalog | null = null;
  sessionId: string | null = null;
  result: DbQueryResult | null = null;
  transactionOpen = false;
  busy = false;
  message = "";

  get isRead(): boolean {
    return this.grant?.level === "read" || this.grant?.level === "read-unmasked";
  }

  get isWrite(): boolean {
    return this.grant?.level === "write" || this.grant?.level === "ddl";
  }

  get canExport(): boolean {
    return !!this.catalog?.exportEnabled && !!this.grant?.export;
  }

  get subtitle(): string {
    if (!this.grant) return "";
    return `${this.grant.db} · ${this.grant.level} · ${this.grant.remainingMinutes} min`;
  }

  get canRun(): boolean {
    const value = this.form.getRawValue();
    if (this.busy || this.grant?.status !== "active" || !value.sql.trim()) return false;
    if (this.isRead && value.source === "leader" && value.reason.trim().length < LEADER_REASON_MIN_LENGTH)
      return false;
    return true;
  }

  ngOnInit(): void {
    this.grantId = this.route.snapshot.paramMap.get("grantId") ?? "";
    this.api.catalog().subscribe({
      next: (catalog) => {
        this.catalog = catalog;
        this.cdr.markForCheck();
      },
    });
    this.api.grants("mine").subscribe({
      next: (grants) => {
        this.grant = grants.find((grant) => grant.id === this.grantId) ?? null;
        if (!this.grant) this.message = this.i18n.t("admin.dbAccessGrantMissing", "Grant not found.");
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => this.fail(error),
    });
  }

  ngOnDestroy(): void {
    // Closing rolls back an open transaction and revokes the Vault lease on the gateway.
    if (this.sessionId) this.api.closeSession(this.grantId, this.sessionId).subscribe({ error: () => undefined });
  }

  format(value: unknown): string {
    return formatCell(value);
  }

  run(): void {
    if (!this.canRun) return;
    const value = this.form.getRawValue();
    const request: DbQueryRequest = { sql: value.sql };
    if (this.isRead) {
      request.source = value.source;
      if (value.source === "leader") request.reason = value.reason.trim();
    }
    this.withSession((sessionId) =>
      this.api.query(this.grantId, sessionId, request).subscribe({
        next: (result) => {
          this.busy = false;
          this.result = result;
          if (this.isWrite && result.rows_affected !== null) this.transactionOpen = true;
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => this.fail(error),
      }),
    );
  }

  commit(): void {
    this.finishTransaction(true);
  }

  rollback(): void {
    this.finishTransaction(false);
  }

  exportCsv(): void {
    if (!this.canRun || !this.canExport) return;
    const sql = this.form.controls.sql.value;
    this.withSession((sessionId) =>
      this.api.export(this.grantId, sessionId, sql).subscribe({
        next: (response) => {
          this.busy = false;
          const blob = response.body;
          if (blob) {
            const url = URL.createObjectURL(blob);
            const link = document.createElement("a");
            link.href = url;
            link.download = `${this.grant?.db ?? "export"}.csv`;
            link.click();
            URL.revokeObjectURL(url);
          }
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => this.fail(error),
      }),
    );
  }

  private finishTransaction(commit: boolean): void {
    if (!this.sessionId || !this.transactionOpen) return;
    this.busy = true;
    this.message = "";
    const request = commit
      ? this.api.commit(this.grantId, this.sessionId)
      : this.api.rollback(this.grantId, this.sessionId);
    request.subscribe({
      next: () => {
        this.busy = false;
        this.transactionOpen = false;
        this.result = null;
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => this.fail(error),
    });
  }

  private withSession(call: (sessionId: string) => void): void {
    this.busy = true;
    this.message = "";
    if (this.sessionId) {
      call(this.sessionId);
      return;
    }
    this.api.openSession(this.grantId).subscribe({
      next: (session) => {
        this.sessionId = session.session_id;
        call(session.session_id);
      },
      error: (error: HttpErrorResponse) => this.fail(error),
    });
  }

  private fail(error: HttpErrorResponse): void {
    this.busy = false;
    const body = error.error as { error?: string; message?: string; errorCode?: string; detail?: string } | null;
    // A closed or unknown gateway session: open a new one on the next run.
    if (error.status === 404 && body?.error) {
      this.sessionId = null;
      this.transactionOpen = false;
    }
    if (error.status === 403 && body?.error) {
      this.sessionId = null;
      this.transactionOpen = false;
    }
    this.message =
      body?.message ??
      body?.detail ??
      (body?.errorCode === "passkey_step_up_required"
        ? this.i18n.t("admin.dbAccessPasskeyStepUp", "This database needs a passkey sign-in within the last 15 minutes.")
        : this.i18n.t("admin.dbAccessFailed", "The database access request failed."));
    this.cdr.markForCheck();
  }
}
