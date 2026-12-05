import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from "@angular/core";
import { DatePipe } from "@angular/common";
import { FormsModule } from "@angular/forms";
import { HttpClient, HttpParams } from "@angular/common/http";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeApiErrorMessageService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { environment } from "../../../environments/environment";

/** Mirrors ManufacturingAuditEventDto (IManufacturingAuditTrailStore.cs). */
interface AuditEvent {
  id: string; actor: string; occurredAt: string; entityType: string; entityId: string; action: string; details: string;
  changes: { property: string; old: unknown; new: unknown }[];
  sequence: number | null; previousHash: string | null; hash: string | null;
}

interface AuditPage { items: AuditEvent[]; totalCount: number; page: number; pageSize: number; totalPages: number; hasNextPage: boolean; hasPreviousPage: boolean; }

interface ChainVerification { verified: boolean; checked: number; firstBrokenId: string | null; reason: string | null; }

/**
 * Audit trail of Manufacturing records or of Commerce (prices, orders, RFQ quotes, buyer price
 * tiers; both APIs answer in the same shape). Manufacturing audit trail (Part 11 / Annex 11 style): who changed what, the values before and after,
 * and a check that the tamper-evident hash chain is intact. Needs manufacturing.audit.read.
 */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, FormsModule, HisHopePageLayoutComponent, HisHopePageHeaderComponent, HisHopeActionButtonComponent, HisHopeTranslatePipe],
  template: `
    <hh-page-layout>
      <hh-page-header hhPageHeader
        [title]="'operator.audit.title' | hhTranslate: 'Audit trail'"
        [subtitle]="'operator.audit.subtitle' | hhTranslate: 'Every change to manufacturing records: who, when, and the values before and after.'" />

      @if (error()) { <p class="error" role="alert">{{ error() }}</p> }

      <section class="panel">
        <form class="toolbar" (ngSubmit)="search(1)">
          <label class="field"><span>{{ 'operator.audit.source' | hhTranslate: 'Source' }}</span>
            <select name="source" [(ngModel)]="source" (ngModelChange)="verification.set(null); search(1)">
              <option value="manufacturing">{{ 'operator.audit.sourceManufacturing' | hhTranslate: 'Manufacturing' }}</option>
              <option value="commerce">{{ 'operator.audit.sourceCommerce' | hhTranslate: 'Commerce (prices, orders, quotes)' }}</option>
            </select></label>
          <label class="field"><span>{{ 'operator.audit.entityType' | hhTranslate: 'Record type' }}</span>
            <input name="entityType" [(ngModel)]="entityType" [placeholder]="'operator.audit.entityTypeHint' | hhTranslate: 'e.g. Lot, Deviation'" /></label>
          <label class="field"><span>{{ 'operator.audit.actor' | hhTranslate: 'User' }}</span>
            <input name="actor" [(ngModel)]="actor" /></label>
          <label class="field"><span>{{ 'operator.audit.from' | hhTranslate: 'From' }}</span>
            <input name="from" type="date" [(ngModel)]="from" /></label>
          <label class="field"><span>{{ 'operator.audit.to' | hhTranslate: 'To' }}</span>
            <input name="to" type="date" [(ngModel)]="to" /></label>
          <hh-action-button kind="primary" icon="search" type="submit" [label]="'common.search' | hhTranslate: 'Search'" [disabled]="busy()" />
          <hh-action-button kind="secondary" icon="verified" (pressed)="verify()" [label]="'operator.audit.verify' | hhTranslate: 'Verify integrity'" [disabled]="busy()" />
        </form>
        @if (verification(); as v) {
          <p class="verify" [class.ok]="v.verified" [class.bad]="!v.verified" role="status">
            @if (v.verified) {
              {{ 'operator.audit.verified' | hhTranslate: 'Chain intact' }} · {{ v.checked }} {{ 'operator.audit.recordsChecked' | hhTranslate: 'records checked' }}
            } @else {
              {{ 'operator.audit.broken' | hhTranslate: 'Chain broken: a record was changed outside the application' }} · {{ v.firstBrokenId }} {{ v.reason ? '· ' + v.reason : '' }}
            }
          </p>
        }
      </section>

      <section class="panel">
        @if (page(); as p) {
          <p class="meta">{{ p.totalCount }} {{ 'operator.audit.events' | hhTranslate: 'changes' }}</p>
          @for (event of p.items; track event.id) {
            <article class="event">
              <header>
                <strong>{{ event.entityType }} · {{ event.action }}</strong>
                <span>{{ event.actor }} · {{ event.occurredAt | date: 'medium' }}</span>
              </header>
              <small class="id">{{ event.entityId }}</small>
              @if (event.changes.length) {
                <table>
                  <thead><tr>
                    <th scope="col">{{ 'operator.audit.field' | hhTranslate: 'Field' }}</th>
                    <th scope="col">{{ 'operator.audit.before' | hhTranslate: 'Before' }}</th>
                    <th scope="col">{{ 'operator.audit.after' | hhTranslate: 'After' }}</th>
                  </tr></thead>
                  <tbody>
                    @for (change of event.changes; track change.property) {
                      <tr><td>{{ change.property }}</td><td class="old">{{ show(change.old) }}</td><td class="new">{{ show(change.new) }}</td></tr>
                    }
                  </tbody>
                </table>
              } @else if (event.details) { <p class="details">{{ event.details }}</p> }
            </article>
          } @empty { <p class="empty">{{ 'operator.audit.none' | hhTranslate: 'No changes match.' }}</p> }
          <div class="pager">
            <hh-action-button kind="secondary" icon="chevron_left" (pressed)="search(p.page - 1)" [label]="'common.previous' | hhTranslate: 'Previous'" [disabled]="busy() || !p.hasPreviousPage" />
            <span>{{ p.page }} / {{ p.totalPages || 1 }}</span>
            <hh-action-button kind="secondary" icon="chevron_right" (pressed)="search(p.page + 1)" [label]="'common.next' | hhTranslate: 'Next'" [disabled]="busy() || !p.hasNextPage" />
          </div>
        } @else { <p class="empty">{{ 'common.loading' | hhTranslate: 'Loading…' }}</p> }
      </section>
    </hh-page-layout>
  `,
  styles: [`
    :host { display: block; }
    .panel { margin-bottom: var(--space-lg); padding: var(--space-md); border: 1px solid var(--border-subtle); border-radius: var(--radius-card, 12px); background: var(--surface-raised); }
    .toolbar { display: flex; flex-wrap: wrap; gap: var(--space-sm); align-items: flex-end; }
    .field { display: grid; gap: 4px; min-width: min(180px, 100%); }
    .field span { font-size: var(--font-size-caption); color: var(--text-secondary); }
    input, select { min-height: var(--control-height); padding: 0 var(--space-sm); border: 1px solid var(--border-subtle); border-radius: var(--radius-control); background: var(--surface-base, var(--surface-raised)); color: var(--text-primary); font: inherit; max-width: 100%; }
    .verify { margin: var(--space-sm) 0 0; padding: var(--space-sm); border-radius: var(--radius-control); }
    .verify.ok { background: var(--color-success-subtle); color: var(--color-success); }
    .verify.bad { background: var(--color-danger-subtle, var(--surface-muted)); color: var(--color-danger); }
    .meta, .empty, .id, .details { color: var(--text-secondary); }
    .event { padding: var(--space-sm) 0; border-top: 1px solid var(--border-subtle); }
    .event header { display: flex; flex-wrap: wrap; justify-content: space-between; gap: var(--space-xs); }
    table { width: 100%; border-collapse: collapse; margin-top: var(--space-xs); font-size: var(--font-size-caption); table-layout: fixed; }
    th, td { text-align: left; padding: 4px var(--space-xs); border-bottom: 1px solid var(--border-subtle); overflow-wrap: anywhere; vertical-align: top; }
    td.old { color: var(--text-secondary); text-decoration: line-through; }
    .pager { display: flex; gap: var(--space-sm); align-items: center; justify-content: flex-end; margin-top: var(--space-md); }
    .error { color: var(--color-danger); }
  `],
})
export class AuditPageComponent implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly errors = inject(HisHopeApiErrorMessageService);
  private readonly destroyRef = inject(DestroyRef);

  readonly page = signal<AuditPage | null>(null);
  readonly verification = signal<ChainVerification | null>(null);
  readonly busy = signal(false);
  readonly error = signal("");
  /** Manufacturing records, or Commerce prices / orders / RFQ quotes / buyer price tiers. */
  source: "manufacturing" | "commerce" = "manufacturing";
  entityType = "";
  actor = "";
  from = "";
  to = "";

  ngOnInit(): void {
    this.search(1);
  }

  search(page: number): void {
    this.busy.set(true);
    this.error.set("");
    this.http.get<AuditPage>(`${this.base()}/audit-events`, { params: this.filters().set("page", String(Math.max(1, page))).set("pageSize", "50") })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({ next: (result) => { this.page.set(result); this.busy.set(false); }, error: (e) => this.fail(e) });
  }

  verify(): void {
    this.busy.set(true);
    let params = new HttpParams();
    if (this.from) params = params.set("from", new Date(`${this.from}T00:00:00`).toISOString());
    if (this.to) params = params.set("to", new Date(`${this.to}T23:59:59`).toISOString());
    this.http.get<ChainVerification>(`${this.base()}/audit-events/verify`, { params })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({ next: (result) => { this.verification.set(result); this.busy.set(false); }, error: (e) => this.fail(e) });
  }

  show(value: unknown): string {
    if (value === null || value === undefined) return "—";
    return typeof value === "string" ? value : JSON.stringify(value);
  }

  private filters(): HttpParams {
    let params = new HttpParams();
    if (this.entityType.trim()) params = params.set("entityType", this.entityType.trim());
    if (this.actor.trim()) params = params.set("actor", this.actor.trim());
    if (this.from) params = params.set("from", new Date(`${this.from}T00:00:00`).toISOString());
    if (this.to) params = params.set("to", new Date(`${this.to}T23:59:59`).toISOString());
    return params;
  }

  private base(): string {
    if (this.source === "commerce") return `${environment.commerceApiUrl}/admin`;
    const url = "manufacturingApiUrl" in environment ? (environment.manufacturingApiUrl as string | undefined) : undefined;
    if (!url) throw new Error("Manufacturing API is not configured for this shell.");
    return url;
  }

  private fail(error: unknown): void {
    this.error.set(this.errors.message(error, "operator.audit.loadFailed"));
    this.busy.set(false);
  }
}
