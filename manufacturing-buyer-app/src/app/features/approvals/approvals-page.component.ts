import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormsModule } from "@angular/forms";
import { HisHopeApiErrorMessageService as ApiErrorMessageService, HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { CommerceApiService, PendingApproval } from "../../core/services/commerce-api.service";

/** Orders of the company waiting for this approver (admin / approver role). */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, HisHopeTranslatePipe],
  template: `
    <section class="page-shell page-shell--narrow">
      <div class="fx-container">
        <div class="page-head">
          <p class="page-head__eyebrow">{{ 'buyer.approvals.eyebrow' | hhTranslate }}</p>
          <h1>{{ 'buyer.approvals.title' | hhTranslate }}</h1>
        </div>
        @if (error()) { <p class="state state--error" role="alert">{{ error() }}</p> }
        @if (notice()) { <p class="state" role="status">{{ notice() | hhTranslate }}</p> }
        @if (loading()) {
          <div class="state">{{ 'buyer.orders.loading' | hhTranslate }}</div>
        } @else if (!items().length) {
          <div class="state fx-card">{{ 'buyer.approvals.empty' | hhTranslate }}</div>
        } @else {
          @for (item of items(); track item.id) {
            <article class="approval fx-card">
              <header>
                <strong>#{{ item.id.slice(0, 8) }}{{ item.poNumber ? ' · ' + item.poNumber : '' }}</strong>
                <span>{{ i18n.formatCurrency(item.totalAmount, item.currency || 'VND') }}</span>
              </header>
              <p class="meta">{{ i18n.formatDateTime(item.createdAt) }} · {{ 'buyer.approvals.expires' | hhTranslate }} {{ i18n.formatDateTime(item.expiresAt) }}{{ item.requiredApprovals > 1 ? ' · ' + ('buyer.approvals.twoLevels' | hhTranslate) : '' }}</p>
              <ul>
                @for (line of item.lines; track line.productId) { <li>{{ line.name }} × {{ line.quantity }}</li> }
              </ul>
              <label>{{ 'buyer.approvals.comment' | hhTranslate }}
                <textarea [(ngModel)]="comments[item.id]" [name]="'comment-' + item.id" rows="2" maxlength="1000"></textarea>
              </label>
              <div class="actions">
                <button type="button" class="fx-btn-primary" [disabled]="busy() === item.id" (click)="decide(item, 'approve')">{{ 'buyer.approvals.approve' | hhTranslate }}</button>
                <button type="button" class="fx-btn-secondary" [disabled]="busy() === item.id" (click)="decide(item, 'reject')">{{ 'buyer.approvals.reject' | hhTranslate }}</button>
              </div>
            </article>
          }
        }
      </div>
    </section>
  `,
  styles: [`
    .page-head__eyebrow { margin: 0 0 0.35rem; color: var(--color-primary); font-weight: var(--font-weight-extrabold); text-transform: uppercase; letter-spacing: 0.08em; font-size: var(--font-size-caption); }
    .approval { padding: 1.25rem; margin-bottom: 1rem; display: grid; gap: 0.5rem; }
    .approval header { display: flex; justify-content: space-between; gap: 1rem; }
    .meta { margin: 0; color: var(--text-secondary); font-size: var(--font-size-caption); }
    ul { margin: 0; padding-left: 1.25rem; }
    label { display: grid; gap: 0.25rem; font-size: var(--font-size-caption); }
    textarea { font: inherit; padding: 0.5rem; border: 1px solid var(--border-default); border-radius: var(--radius-control, 0.5rem); }
    .actions { display: flex; gap: 0.5rem; flex-wrap: wrap; }
    .state { padding: 1rem; text-align: center; }
  `],
})
export class ApprovalsPageComponent implements OnInit {
  private readonly api = inject(CommerceApiService);
  private readonly errors = inject(ApiErrorMessageService);
  private readonly destroyRef = inject(DestroyRef);
  readonly i18n = inject(HisHopeI18nService);

  readonly items = signal<PendingApproval[]>([]);
  readonly loading = signal(true);
  readonly busy = signal<string | null>(null);
  readonly error = signal("");
  readonly notice = signal("");
  comments: Record<string, string> = {};

  ngOnInit(): void {
    this.load();
  }

  decide(item: PendingApproval, decision: "approve" | "reject"): void {
    if (this.busy()) return;
    this.busy.set(item.id);
    this.error.set("");
    this.api.decideOrderApproval(item.id, decision, this.comments[item.id] ?? "").pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (result) => {
        this.notice.set(result.outcome === "placed" ? "buyer.approvals.placed" : result.outcome === "rejected" ? "buyer.approvals.rejected" : "buyer.approvals.recorded");
        this.busy.set(null);
        this.load();
      },
      error: (e) => { this.error.set(this.errors.message(e, "buyer.approvals.error")); this.busy.set(null); },
    });
  }

  private load(): void {
    this.api.getPendingApprovals().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (page) => { this.items.set(page.items); this.loading.set(false); },
      error: (e) => { this.error.set(this.errors.message(e, "buyer.approvals.error")); this.loading.set(false); },
    });
  }
}
