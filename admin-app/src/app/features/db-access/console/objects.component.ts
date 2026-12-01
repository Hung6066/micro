import { CONSOLE_CONTROL_STYLES } from "./console-styles";
import { describeConsoleError } from "./console-errors";
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, EventEmitter, Input, OnInit, Output, inject } from "@angular/core";
import { HttpErrorResponse } from "@angular/common/http";
import { Observable } from "rxjs";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { DbObjectItem, DbObjectType } from "../../../core/services/db-access-api.service";
import {
  POLICY_COMMANDS,
  PolicyDraft,
  buildCreatePolicy,
  dropPolicy,
  setFunctionSearchPath,
  setRowLevelSecurity,
  setTriggerEnabled,
} from "./advanced";

type AnyItem = DbObjectItem[DbObjectType];

/**
 * Database objects (design 18.8): RLS policies, triggers, functions, extensions and group roles visible to the grant's
 * user. On ddl grants a builder writes the DDL into an editor tab (never run from here; the gateway's ddl guard and
 * the transaction apply when the person runs it).
 */
@Component({
  selector: "app-db-objects",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeTranslatePipe],
  template: `
    <div class="bar" role="tablist">
      @for (item of types; track item.type) {
        <button type="button" role="tab" class="link" [class.on]="type === item.type" [attr.aria-selected]="type === item.type" (click)="setType(item.type)">
          {{ item.key | hhTranslate: item.label }}
        </button>
      }
      <button type="button" class="link" (click)="reload()" [disabled]="loading">{{ "admin.refresh" | hhTranslate: "Refresh" }}</button>
      @if (loading) {
        <span class="muted">{{ "admin.loading" | hhTranslate: "Loading…" }}</span>
      }
    </div>
    @if (failure) {
      <div class="banner danger" role="alert">{{ failure }}</div>
    }

    @if (type === "policy" && canDdl) {
      <details class="builder">
        <summary>{{ "admin.dbAccessNewPolicy" | hhTranslate: "New policy (writes the SQL into a tab)" }}</summary>
        <div class="form">
          <input [value]="draft.schema" (input)="draft.schema = $any($event.target).value" placeholder="schema" aria-label="schema" />
          <input [value]="draft.table" (input)="draft.table = $any($event.target).value" placeholder="table" aria-label="table" />
          <input [value]="draft.name" (input)="draft.name = $any($event.target).value" [placeholder]="'admin.dbAccessPolicyName' | hhTranslate: 'Policy name'" [attr.aria-label]="'admin.dbAccessPolicyName' | hhTranslate: 'Policy name'" />
          <select [value]="draft.command" (change)="draft.command = $any($event.target).value" aria-label="command">
            @for (c of commands; track c) {
              <option [value]="c">{{ c }}</option>
            }
          </select>
          <select [value]="draft.permissive ? 'p' : 'r'" (change)="draft.permissive = $any($event.target).value === 'p'" aria-label="mode">
            <option value="p">PERMISSIVE</option>
            <option value="r">RESTRICTIVE</option>
          </select>
          <input [value]="draft.roles" (input)="draft.roles = $any($event.target).value" [placeholder]="'admin.dbAccessPolicyRoles' | hhTranslate: 'Roles (comma separated, empty = PUBLIC)'" [attr.aria-label]="'admin.dbAccessPolicyRoles' | hhTranslate: 'Roles'" />
          <input class="wide" [value]="draft.using" (input)="draft.using = $any($event.target).value" placeholder="USING (…)" aria-label="USING" />
          <input class="wide" [value]="draft.withCheck" (input)="draft.withCheck = $any($event.target).value" placeholder="WITH CHECK (…)" aria-label="WITH CHECK" />
          <button type="button" class="link" [disabled]="!policySql" (click)="open.emit(policySql!)">{{ "admin.dbAccessOpenInTab" | hhTranslate: "Open in tab" }}</button>
        </div>
      </details>
    }

    <div class="grid">
      <table>
        <thead>
          <tr>
            @for (column of columns; track column) {
              <th scope="col">{{ column }}</th>
            }
            <th scope="col"><span class="sr-only">{{ "admin.actions" | hhTranslate: "Actions" }}</span></th>
          </tr>
        </thead>
        <tbody>
          @for (item of items; track $index) {
            <tr>
              @for (column of columns; track column) {
                <td class="mono">{{ cell(item, column) }}</td>
              }
              <td class="nowrap">
                @if (definition(item); as text) {
                  <button type="button" class="link" (click)="open.emit(text)">{{ "admin.dbAccessViewDefinition" | hhTranslate: "Definition" }}</button>
                }
                @if (canDdl) {
                  @for (action of actions(item); track action.label) {
                    <button type="button" class="link" (click)="open.emit(action.sql)">{{ action.label }}</button>
                  }
                }
              </td>
            </tr>
          } @empty {
            <tr>
              <td [attr.colspan]="columns.length + 1" class="muted">{{ loading ? "" : ("admin.dbAccessNoObjects" | hhTranslate: "Nothing to show.") }}</td>
            </tr>
          }
        </tbody>
      </table>
    </div>
  `,
  styles: [
    CONSOLE_CONTROL_STYLES,
    `
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--space-sm);
      }
      .bar,
      .form {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-sm);
        align-items: center;
      }
      .form .wide {
        flex: 1 1 20rem;
      }
      .link.on {
        background: var(--color-primary-soft, #eff6ff);
        font-weight: 600;
      }
      .builder {
        padding: var(--space-sm);
        border: thin solid var(--color-border, #d0d4da);
        border-radius: var(--radius-sm, 0.25rem);
      }
      .builder summary {
        cursor: pointer;
        font-size: 0.85rem;
        margin-bottom: var(--space-sm);
      }
      .muted {
        color: var(--color-text-muted, #6b7280);
        font-size: 0.8rem;
      }
      .grid {
        overflow: auto;
        max-height: 40rem;
      }
      table {
        width: 100%;
        border-collapse: collapse;
        font-size: 0.8rem;
      }
      th,
      td {
        padding: var(--space-xs, 0.25rem) var(--space-sm);
        border-bottom: thin solid var(--color-border, #e5e7eb);
        text-align: left;
        vertical-align: top;
      }
      td.mono {
        max-width: 24rem;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .mono {
        font-family: var(--font-mono, ui-monospace, monospace);
      }
      .nowrap {
        white-space: nowrap;
      }
      .sr-only {
        position: absolute;
        width: thin;
        height: thin;
        overflow: hidden;
        clip: rect(0 0 0 0);
      }
    `,
  ],
})
export class ObjectsComponent implements OnInit {
  private readonly cdr = inject(ChangeDetectorRef);

  @Input({ required: true }) load!: (type: DbObjectType) => Observable<{ type: DbObjectType; items: AnyItem[] }>;
  /** ddl grants get the DDL builder and per-object actions (SQL into a tab only). */
  @Input() canDdl = false;
  @Output() readonly open = new EventEmitter<string>();

  readonly types: { type: DbObjectType; key: string; label: string }[] = [
    { type: "policy", key: "admin.dbAccessObjectsPolicies", label: "RLS policies" },
    { type: "trigger", key: "admin.dbAccessObjectsTriggers", label: "Triggers" },
    { type: "function", key: "admin.dbAccessObjectsFunctions", label: "Functions" },
    { type: "extension", key: "admin.dbAccessObjectsExtensions", label: "Extensions" },
    { type: "role", key: "admin.dbAccessObjectsRoles", label: "Roles" },
  ];
  readonly commands = POLICY_COMMANDS;
  private static readonly COLUMNS: Record<DbObjectType, string[]> = {
    policy: ["schema", "table", "name", "command", "permissive", "roles", "using", "with_check", "rls_enabled"],
    trigger: ["schema", "table", "name", "enabled", "function"],
    function: ["schema", "name", "args", "returns", "language", "kind", "security_definer", "volatility", "config"],
    extension: ["name", "version", "schema", "allowed"],
    role: ["name", "can_login", "inherit", "member_of", "member_count"],
  };

  type: DbObjectType = "policy";
  items: AnyItem[] = [];
  loading = false;
  failure = "";
  draft: PolicyDraft = { schema: "public", table: "", name: "", command: "SELECT", permissive: true, roles: "", using: "", withCheck: "" };

  get columns(): string[] {
    return ObjectsComponent.COLUMNS[this.type];
  }

  get policySql(): string | null {
    return buildCreatePolicy(this.draft);
  }

  ngOnInit(): void {
    this.reload();
  }

  setType(type: DbObjectType): void {
    this.type = type;
    this.reload();
  }

  cell(item: AnyItem, column: string): string {
    const value = (item as unknown as Record<string, unknown>)[column];
    if (value === null || value === undefined) return "—";
    if (Array.isArray(value)) return value.join(", ");
    return String(value);
  }

  definition(item: AnyItem): string | null {
    const record = item as unknown as Record<string, unknown>;
    return typeof record["definition"] === "string" && record["definition"] ? (record["definition"] as string) : null;
  }

  /** DDL a ddl grant may want for this object (opened in a tab, never run here). */
  actions(item: AnyItem): { label: string; sql: string }[] {
    if (this.type === "policy") {
      const p = item as DbObjectItem["policy"];
      return [
        { label: "DROP", sql: dropPolicy(p.schema, p.table, p.name) },
        { label: p.rls_enabled ? "RLS off" : "RLS on", sql: setRowLevelSecurity(p.schema, p.table, !p.rls_enabled) },
      ];
    }
    if (this.type === "trigger") {
      const t = item as DbObjectItem["trigger"];
      const on = t.enabled !== "disabled";
      return [{ label: on ? "DISABLE" : "ENABLE", sql: setTriggerEnabled(t.schema, t.table, t.name, !on) }];
    }
    if (this.type === "function") {
      const f = item as DbObjectItem["function"];
      if (f.security_definer && !f.config.some((entry) => entry.startsWith("search_path=")))
        return [{ label: "SET search_path", sql: setFunctionSearchPath(f.schema, f.name, f.args) }];
    }
    return [];
  }

  reload(): void {
    this.loading = true;
    this.failure = "";
    const type = this.type;
    this.load(type).subscribe({
      next: (result) => {
        if (this.type !== type) return;
        this.items = result.items;
        this.loading = false;
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => {
        this.loading = false;
        this.items = [];
        this.failure = describeConsoleError(error, (_key, fallback) => fallback);
        this.cdr.markForCheck();
      },
    });
  }
}
