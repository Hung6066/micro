import { ChangeDetectionStrategy, ChangeDetectorRef, Component, DestroyRef, OnInit, inject } from "@angular/core";
import { CommonModule } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
  HisHopeStatusBadgeComponent,
  HisHopeStatusTone,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import {
  ZERO_TRUST_PILLARS,
  ZeroTrustApiService,
  ZeroTrustMetric,
  ZeroTrustScorecard,
  ZeroTrustStatus,
  ZeroTrustUnit,
} from "../../core/services/zero-trust-api.service";

export interface ZeroTrustPillarGroup {
  pillar: string;
  label: string;
  metrics: ZeroTrustMetric[];
}

/**
 * IAM → Zero Trust scorecard (super-admin only, server-enforced): one row per metric the
 * IdentityService computes, grouped by pillar. Read-only; metrics added server-side show up
 * without a client change.
 */
@Component({
  selector: "app-zero-trust-scorecard-page",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    CommonModule,
    HisHopeActionButtonComponent,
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
        [title]="'admin.zeroTrustScorecard' | hhTranslate: 'Zero Trust scorecard'"
        [subtitle]="
          'admin.zeroTrustScorecardSubtitle'
            | hhTranslate: 'Zero Trust posture measured from live identity, device, governance and audit data.'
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

      @if (scorecard; as card) {
        <section class="summary" aria-live="polite">
          <span class="summary-label">{{ "admin.zeroTrustOverall" | hhTranslate: "Overall" }}</span>
          <hh-status-badge
            class="overall"
            [status]="card.overall"
            [tone]="tone(card.overall)"
            [label]="statusIcon(card.overall) + ' ' + statusLabel(card.overall)"
            [ariaLabel]="('admin.zeroTrustOverall' | hhTranslate: 'Overall') + ': ' + statusLabel(card.overall)"
          />
          <span class="muted">
            {{ "admin.generatedAt" | hhTranslate: "Generated at" }} {{ card.generatedAt | date: "yyyy-MM-dd HH:mm:ss" }}
          </span>
        </section>
      }

      @if (loading && !scorecard) {
        <hh-state kind="loading" [message]="'admin.zeroTrustLoading' | hhTranslate: 'Loading the Zero Trust scorecard...'" />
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
      } @else if (scorecard && !groups.length) {
        <hh-state kind="empty" [message]="'admin.zeroTrustNoMetrics' | hhTranslate: 'The scorecard returned no metrics.'" />
      } @else {
        @for (group of groups; track group.pillar) {
          <section class="pillar" [attr.aria-labelledby]="'pillar-' + group.pillar">
            <h2 [id]="'pillar-' + group.pillar">{{ group.label }}</h2>
            <div class="table-wrap">
              <table class="metrics" [attr.aria-busy]="loading">
                <thead>
                  <tr>
                    <th scope="col">{{ "admin.zeroTrustMetric" | hhTranslate: "Metric" }}</th>
                    <th scope="col" class="num">{{ "admin.zeroTrustValue" | hhTranslate: "Value" }}</th>
                    <th scope="col" class="num">{{ "admin.zeroTrustTarget" | hhTranslate: "Target" }}</th>
                    <th scope="col">{{ "admin.status" | hhTranslate: "Status" }}</th>
                    <th scope="col">{{ "admin.zeroTrustDetail" | hhTranslate: "Detail" }}</th>
                  </tr>
                </thead>
                <tbody>
                  @for (metric of group.metrics; track metric.key) {
                    <tr [attr.data-metric]="metric.key">
                      <th scope="row" class="label">{{ metricLabel(metric) }}</th>
                      <td class="num">{{ formatValue(metric.value, metric.unit) }}</td>
                      <td class="num">{{ formatValue(metric.target, metric.unit) }}</td>
                      <td>
                        <hh-status-badge
                          [status]="metric.status"
                          [tone]="tone(metric.status)"
                          [label]="statusIcon(metric.status) + ' ' + statusLabel(metric.status)"
                          [ariaLabel]="statusLabel(metric.status)"
                        />
                      </td>
                      <td class="detail">{{ metric.detail ?? "" }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          </section>
        }
      }
    </hh-page-layout>
  `,
  styles: [
    `
      .summary { display: flex; flex-wrap: wrap; gap: var(--space-md); align-items: center; margin: var(--space-md) 0; }
      .summary-label { font-weight: var(--font-weight-semibold); }
      .muted { color: var(--text-secondary); font-size: var(--font-size-caption); }
      .pillar { margin: var(--space-md) 0; }
      .pillar h2 { margin: 0 0 var(--space-sm); font-size: var(--font-size-title, 1.125rem); font-weight: var(--font-weight-semibold); }
      .table-wrap { overflow-x: auto; }
      table.metrics { width: 100%; border-collapse: collapse; font-size: var(--font-size-body); }
      table.metrics th, table.metrics td { text-align: left; vertical-align: top; padding: var(--space-xs) var(--space-sm); border-bottom: var(--space-hairline) solid var(--border-subtle); }
      table.metrics th.label { font-weight: var(--font-weight-regular, 400); }
      table.metrics .num { text-align: right; font-variant-numeric: tabular-nums; white-space: nowrap; }
      .detail { color: var(--text-secondary); overflow-wrap: anywhere; }
    `,
  ],
})
export class ZeroTrustScorecardPageComponent implements OnInit {
  private readonly api = inject(ZeroTrustApiService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);

  loading = false;
  forbidden = false;
  message = "";
  scorecard: ZeroTrustScorecard | null = null;
  groups: ZeroTrustPillarGroup[] = [];

  ngOnInit(): void {
    this.reload();
  }

  reload(): void {
    if (this.loading) return;
    this.loading = true;
    this.cdr.markForCheck();
    this.api
      .getScorecard()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (scorecard) => {
          this.scorecard = scorecard;
          this.groups = this.group(scorecard.metrics ?? []);
          this.forbidden = false;
          this.message = "";
          this.loading = false;
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => {
          this.forbidden = error.status === 401 || error.status === 403;
          this.message = this.forbidden ? "" : this.describe(error);
          if (this.forbidden) {
            this.scorecard = null;
            this.groups = [];
          }
          this.loading = false;
          this.cdr.markForCheck();
        },
      });
  }

  /** Known pillars first in a fixed order, then any pillar the API adds later. */
  group(metrics: ZeroTrustMetric[]): ZeroTrustPillarGroup[] {
    const order: string[] = [...ZERO_TRUST_PILLARS];
    for (const metric of metrics) {
      if (!order.includes(metric.pillar)) order.push(metric.pillar);
    }
    return order
      .map((pillar) => ({
        pillar,
        label: this.pillarLabel(pillar),
        metrics: metrics.filter((metric) => metric.pillar === pillar),
      }))
      .filter((group) => group.metrics.length > 0);
  }

  metricLabel(metric: ZeroTrustMetric): string {
    return this.i18n.t(`admin.zeroTrustMetrics.${metric.key}`, metric.label || metric.key);
  }

  pillarLabel(pillar: string): string {
    const fallbacks: Record<string, string> = {
      identity: "Identity",
      devices: "Devices",
      governance: "Governance",
      observability: "Observability",
    };
    return this.i18n.t(`admin.zeroTrustPillars.${pillar}`, fallbacks[pillar] ?? pillar);
  }

  formatValue(value: number, unit: ZeroTrustUnit | string): string {
    if (value === null || value === undefined || Number.isNaN(value)) return "-";
    if (unit === "%") return `${value.toFixed(1)}%`;
    if (unit === "bool") return value ? this.i18n.t("common.yes", "Yes") : this.i18n.t("common.no", "No");
    return String(Math.round(value));
  }

  statusLabel(status: ZeroTrustStatus | string): string {
    switch (status) {
      case "green":
        return this.i18n.t("admin.zeroTrustStatus.green", "On target");
      case "amber":
        return this.i18n.t("admin.zeroTrustStatus.amber", "Needs attention");
      case "red":
        return this.i18n.t("admin.zeroTrustStatus.red", "Off target");
      default:
        return status;
    }
  }

  /** A text symbol next to the colour so the status does not rely on colour alone. */
  statusIcon(status: ZeroTrustStatus | string): string {
    if (status === "green") return "✓";
    if (status === "amber") return "!";
    if (status === "red") return "✕";
    return "?";
  }

  tone(status: ZeroTrustStatus | string): HisHopeStatusTone {
    if (status === "green") return "success";
    if (status === "amber") return "warning";
    if (status === "red") return "danger";
    return "neutral";
  }

  private describe(error: HttpErrorResponse): string {
    return this.i18n.t("admin.zeroTrustLoadFailed", "Unable to load the Zero Trust scorecard (HTTP {{status}}).", {
      status: error.status || "network",
    });
  }
}
