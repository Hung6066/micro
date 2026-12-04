import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormsModule } from "@angular/forms";
import { RouterLink } from "@angular/router";
import { HisHopeApiErrorMessageService, HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { CommerceApiService, Complaint } from "../../core/services/commerce-api.service";

/** The buyer's complaints and Nacoms' answers, plus a complaint not tied to one order. */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, RouterLink, HisHopeTranslatePipe],
  template: `
    <section class="page-shell page-shell--narrow" data-testid="buyer-complaints">
      <div class="fx-container">
        <h1>{{ 'buyer.complaint.myTitle' | hhTranslate }}</h1>
        <p class="hint">{{ 'buyer.complaint.hint' | hhTranslate }} <a routerLink="/chinh-sach/khieu-nai">{{ 'buyer.complaint.policy' | hhTranslate }}</a></p>
        @if (error()) { <p class="error" role="alert">{{ error() }}</p> }
        <ul class="list">
          @for (c of items(); track c.id) {
            <li class="fx-card">
              <header>
                <strong>{{ c.id.slice(0, 8).toUpperCase() }}</strong>
                <span>{{ 'buyer.complaint.cat.' + c.category | hhTranslate }}</span>
                <span class="status">{{ 'buyer.complaint.status.' + c.status | hhTranslate }}</span>
              </header>
              <small>{{ i18n.formatDateTime(c.createdAt) }}@if (c.orderId) { · <a [routerLink]="['/orders', c.orderId]">#{{ c.orderId.slice(0, 8) }}</a> }</small>
              <p>{{ c.message }}</p>
              @if (c.resolution) { <p class="answer"><strong>{{ 'buyer.complaint.answer' | hhTranslate }}:</strong> {{ c.resolution }}</p> }
            </li>
          } @empty {
            <li class="empty">{{ 'buyer.complaint.none' | hhTranslate }}</li>
          }
        </ul>
        <form class="fx-card new" (ngSubmit)="send()">
          <h2>{{ 'buyer.complaint.newTitle' | hhTranslate }}</h2>
          <label>{{ 'buyer.complaint.category' | hhTranslate }}
            <select [(ngModel)]="category" name="category">
              @for (c of categories; track c) { <option [value]="c">{{ 'buyer.complaint.cat.' + c | hhTranslate }}</option> }
            </select>
          </label>
          <label>{{ 'buyer.complaint.message' | hhTranslate }}
            <textarea [(ngModel)]="message" name="message" rows="4" maxlength="2000"></textarea>
          </label>
          <label>{{ 'buyer.complaint.phone' | hhTranslate }}
            <input [(ngModel)]="phone" name="phone" maxlength="30" inputmode="tel" />
          </label>
          <p class="hint">{{ 'buyer.complaint.privacy' | hhTranslate }}</p>
          <button type="submit" class="fx-btn-primary" [disabled]="busy() || message.trim().length < 10">{{ 'buyer.complaint.send' | hhTranslate }}</button>
        </form>
      </div>
    </section>
  `,
  styles: [`
    .hint { color: var(--text-secondary); font-size: var(--font-size-caption); }
    .error { color: var(--color-danger, var(--text-primary)); }
    .list { list-style: none; padding: 0; display: grid; gap: 0.75rem; margin: 1rem 0; }
    .list li { padding: 1rem; display: grid; gap: 0.35rem; }
    .list header { display: flex; gap: 0.75rem; flex-wrap: wrap; align-items: baseline; }
    .status { margin-left: auto; color: var(--color-primary); font-weight: var(--font-weight-bold); }
    .answer { background: var(--surface-muted); padding: 0.5rem 0.75rem; border-radius: var(--radius-control); }
    .empty { color: var(--text-secondary); }
    .new { padding: 1.25rem; display: grid; gap: 0.75rem; }
    .new h2 { margin: 0; font-size: var(--font-size-title-sm); }
    .new label { display: grid; gap: 0.35rem; font-weight: var(--font-weight-semibold); }
    .new input, .new select, .new textarea { padding: 0.6rem 0.75rem; border: 1px solid var(--border-default); border-radius: var(--radius-control); font: inherit; }
  `],
})
export class ComplaintsPageComponent implements OnInit {
  private readonly api = inject(CommerceApiService);
  private readonly errors = inject(HisHopeApiErrorMessageService);
  private readonly destroyRef = inject(DestroyRef);
  readonly i18n = inject(HisHopeI18nService);

  readonly categories = ["product_defect", "wrong_item", "missing_item", "delivery", "payment", "other"];
  readonly items = signal<Complaint[]>([]);
  readonly busy = signal(false);
  readonly error = signal("");
  category = "other";
  message = "";
  phone = "";

  ngOnInit(): void {
    this.load();
  }

  send(): void {
    this.busy.set(true);
    this.api.createComplaint({ category: this.category, message: this.message.trim(), contactPhone: this.phone.trim() })
      .pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: () => { this.message = ""; this.busy.set(false); this.load(); },
        error: (e) => { this.error.set(this.errors.message(e, "buyer.complaint.error")); this.busy.set(false); },
      });
  }

  private load(): void {
    this.api.getComplaints().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (result) => this.items.set(result.items),
      error: (e) => this.error.set(this.errors.message(e, "buyer.complaint.loadError")),
    });
  }
}
