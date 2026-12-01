import { CONSOLE_CONTROL_STYLES } from "./console-styles";
import { describeConsoleError } from "./console-errors";
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, EventEmitter, Input, OnInit, Output, inject } from "@angular/core";
import { DatePipe } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { Observable } from "rxjs";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { DbAdvisorFinding, DbAdvisorResult } from "../../../core/services/db-access-api.service";
import { AdvisorCategory, findingCategory, sortFindings } from "./advanced";

const SEVERITY_ICON: Record<string, string> = { critical: "⛔", warning: "⚠", info: "ℹ" };

/**
 * Performance and security advisor (design 18.5): findings with a suggested statement. Suggestions are advice; they
 * open in an editor tab and applying them needs a ddl grant.
 */
@Component({
  selector: "app-db-advisor",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, HisHopeTranslatePipe],
  template: `
    <div class="bar">
      <span role="group" class="bar" [attr.aria-label]="'admin.dbAccessAdvisorCategory' | hhTranslate: 'Category'">
        @for (item of categories; track item.value) {
          <button type="button" class="link" [class.on]="category === item.value" [attr.aria-pressed]="category === item.value" (click)="category = item.value">
            {{ item.key | hhTranslate: item.label }} ({{ count(item.value) }})
          </button>
        }
      </span>
      <button type="button" class="link" (click)="reload()" [disabled]="loading">{{ "admin.refresh" | hhTranslate: "Refresh" }}</button>
      @if (result) {
        <span class="muted">{{ result.source }} · {{ result.generated_at | date: "short" }}</span>
      }
      @if (loading) {
        <span class="muted">{{ "admin.loading" | hhTranslate: "Loading…" }}</span>
      }
    </div>
    @if (!canDdl) {
      <p class="muted">{{ "admin.dbAccessAdvisorDdlNote" | hhTranslate: "Suggestions are advice: applying them needs a ddl grant." }}</p>
    }
    @if (failure) {
      <div class="banner danger" role="alert">{{ failure }}</div>
    }
    @if (result) {
      <ul class="findings">
        @for (finding of visible; track $index) {
          <li [class]="finding.severity">
            <div class="head">
              <span class="severity">{{ icon(finding) }} {{ "admin.dbAccessSeverity_" + finding.severity | hhTranslate: finding.severity }}</span>
              <span class="tag">{{ kind(finding) === "security" ? ("admin.dbAccessAdvisorSecurity" | hhTranslate: "Security") : ("admin.dbAccessAdvisorPerformance" | hhTranslate: "Performance") }}</span>
              <code>{{ finding.rule }}</code>
              <strong class="mono">{{ finding.object }}</strong>
            </div>
            <p>{{ finding.message }}</p>
            @if (finding.suggestion_sql) {
              <div class="suggestion">
                <pre class="mono">{{ finding.suggestion_sql }}</pre>
                <button type="button" class="link" (click)="open.emit(finding.suggestion_sql)">{{ "admin.dbAccessOpenInTab" | hhTranslate: "Open in tab" }}</button>
              </div>
            }
          </li>
        } @empty {
          <li class="muted">{{ "admin.dbAccessAdvisorEmpty" | hhTranslate: "No findings." }}</li>
        }
      </ul>
    }
  `,
  styles: [
    CONSOLE_CONTROL_STYLES,
    `
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--space-sm);
      }
      .bar {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-sm);
        align-items: center;
      }
      .link.on {
        background: var(--color-primary-soft, #eff6ff);
        font-weight: 600;
      }
      .muted {
        margin: 0;
        color: var(--color-text-muted, #6b7280);
        font-size: 0.8rem;
      }
      .findings {
        display: flex;
        flex-direction: column;
        gap: var(--space-sm);
        margin: 0;
        padding: 0;
        list-style: none;
      }
      .findings > li {
        padding: var(--space-sm);
        border: thin solid var(--color-border, #d0d4da);
        border-left-width: thick;
        border-radius: var(--radius-sm, 0.25rem);
      }
      .findings > li.critical {
        border-left-color: var(--color-danger, #b91c1c);
      }
      .findings > li.warning {
        border-left-color: var(--color-warning, #b45309);
      }
      .findings > li.info {
        border-left-color: var(--color-info, #2563eb);
      }
      .head {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-sm);
        align-items: baseline;
        font-size: 0.85rem;
      }
      .severity {
        font-weight: 600;
        text-transform: capitalize;
      }
      .tag {
        padding: 0 var(--space-xs, 0.25rem);
        border: thin solid var(--color-border, #d0d4da);
        border-radius: var(--radius-sm, 0.25rem);
        font-size: 0.75rem;
      }
      p {
        margin: var(--space-xs, 0.25rem) 0;
        font-size: 0.85rem;
      }
      .mono {
        font-family: var(--font-mono, ui-monospace, monospace);
      }
      .suggestion {
        display: flex;
        gap: var(--space-sm);
        align-items: flex-start;
      }
      pre {
        flex: 1;
        margin: 0;
        padding: var(--space-xs, 0.25rem) var(--space-sm);
        overflow: auto;
        border-radius: var(--radius-sm, 0.25rem);
        background: var(--color-surface-muted, #f5f6f8);
        font-size: 0.8rem;
        white-space: pre-wrap;
      }
    `,
  ],
})
export class AdvisorComponent implements OnInit {
  private readonly cdr = inject(ChangeDetectorRef);

  @Input({ required: true }) load!: () => Observable<DbAdvisorResult>;
  @Input() canDdl = false;
  @Output() readonly open = new EventEmitter<string>();

  readonly categories: { value: AdvisorCategory; key: string; label: string }[] = [
    { value: "all", key: "admin.all", label: "All" },
    { value: "performance", key: "admin.dbAccessAdvisorPerformance", label: "Performance" },
    { value: "security", key: "admin.dbAccessAdvisorSecurity", label: "Security" },
  ];

  category: AdvisorCategory = "all";
  result: DbAdvisorResult | null = null;
  loading = false;
  failure = "";

  get visible(): DbAdvisorFinding[] {
    return sortFindings(this.result?.findings ?? [], this.category);
  }

  count(category: AdvisorCategory): number {
    return sortFindings(this.result?.findings ?? [], category).length;
  }

  icon(finding: DbAdvisorFinding): string {
    return SEVERITY_ICON[finding.severity] ?? "•";
  }

  kind(finding: DbAdvisorFinding): string {
    return findingCategory(finding);
  }

  ngOnInit(): void {
    this.reload();
  }

  reload(): void {
    this.loading = true;
    this.failure = "";
    this.load().subscribe({
      next: (result) => {
        this.result = result;
        this.loading = false;
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => {
        this.loading = false;
        this.failure = describeConsoleError(error, (_key, fallback) => fallback);
        this.cdr.markForCheck();
      },
    });
  }
}
