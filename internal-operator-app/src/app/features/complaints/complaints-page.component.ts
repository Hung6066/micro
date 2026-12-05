import { DatePipe } from "@angular/common";
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormsModule } from "@angular/forms";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeApiErrorMessageService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { CommerceApiService, CommerceComplaint } from "../../core/services/commerce-api.service";

/** Buyer complaints (Bộ Công Thương: complaints are received, tracked and answered). */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, FormsModule, HisHopeActionButtonComponent, HisHopePageHeaderComponent, HisHopePageLayoutComponent, HisHopeStateComponent, HisHopeTranslatePipe],
  template: `
    <hh-page-layout data-testid="operator-complaints">
      <hh-page-header hhPageHeader [title]="'operator.complaints.title' | hhTranslate: 'Complaints'" />
      <form class="toolbar" (ngSubmit)="load(1)">
        <select name="status" [(ngModel)]="status" [attr.aria-label]="'operator.complaints.status' | hhTranslate: 'Status'">
          <option value="">{{ 'operator.complaints.all' | hhTranslate: 'All' }}</option>
          @for (s of statuses; track s) { <option [value]="s">{{ 'operator.complaints.status.' + s | hhTranslate: s }}</option> }
        </select>
        <hh-action-button kind="secondary" icon="search" type="submit" [label]="'common.search' | hhTranslate: 'Search'" [disabled]="busy()" />
      </form>
      @if (error()) { <hh-state kind="error" [message]="error()" /> }
      @if (!items().length && !busy()) {
        <hh-state kind="empty" [message]="'operator.complaints.empty' | hhTranslate: 'No complaints.'" />
      }
      <ul class="complaints">
        @for (c of items(); track c.id) {
          <li class="complaint">
            <header>
              <strong>{{ c.id.slice(0, 8).toUpperCase() }}</strong>
              <span>{{ 'operator.complaints.cat.' + c.category | hhTranslate: c.category }} · {{ c.createdAt | date: 'short' }}</span>
              <span class="badge">{{ 'operator.complaints.status.' + c.status | hhTranslate: c.status }}</span>
            </header>
            <p class="meta">{{ 'operator.complaints.buyer' | hhTranslate: 'Buyer' }}: {{ c.buyerUserId }}@if (c.orderId) { · {{ 'operator.complaints.order' | hhTranslate: 'Order' }} {{ c.orderId.slice(0, 8) }} }@if (c.contactPhone) { · {{ c.contactPhone }} }</p>
            <p class="message">{{ c.message }}</p>
            @if (c.resolution) { <p class="resolution">{{ 'operator.complaints.answer' | hhTranslate: 'Answer' }}: {{ c.resolution }}</p> }
            @if (c.status === 'open' || c.status === 'in_progress') {
              <form class="answer" (ngSubmit)="answer(c)">
                <select [name]="'s-' + c.id" [(ngModel)]="drafts[c.id].status">
                  <option value="in_progress">{{ 'operator.complaints.status.in_progress' | hhTranslate: 'in progress' }}</option>
                  <option value="resolved">{{ 'operator.complaints.status.resolved' | hhTranslate: 'resolved' }}</option>
                  <option value="rejected">{{ 'operator.complaints.status.rejected' | hhTranslate: 'rejected' }}</option>
                </select>
                <textarea [name]="'r-' + c.id" [(ngModel)]="drafts[c.id].resolution" rows="2" maxlength="2000"
                  [placeholder]="'operator.complaints.answerPlaceholder' | hhTranslate: 'Answer sent to the buyer'"></textarea>
                <hh-action-button kind="primary" icon="reply" type="submit" [label]="'operator.complaints.send' | hhTranslate: 'Send'" [disabled]="busy()" />
              </form>
            }
          </li>
        }
      </ul>
      @if (page() > 1 || hasMore()) {
        <div class="pager">
          <hh-action-button kind="secondary" icon="chevron_left" (pressed)="load(page() - 1)" [label]="'common.previous' | hhTranslate: 'Previous'" [disabled]="busy() || page() <= 1" />
          <hh-action-button kind="secondary" icon="chevron_right" (pressed)="load(page() + 1)" [label]="'common.next' | hhTranslate: 'Next'" [disabled]="busy() || !hasMore()" />
        </div>
      }
    </hh-page-layout>
  `,
  styles: [`
    .toolbar, .pager { display: flex; gap: var(--space-sm); align-items: center; margin-bottom: var(--space-md); }
    .complaints { list-style: none; padding: 0; margin: 0; display: grid; gap: var(--space-md); }
    .complaint { border: 1px solid var(--border-subtle); border-radius: var(--radius-card); padding: var(--space-md); }
    .complaint header { display: flex; gap: var(--space-sm); align-items: baseline; flex-wrap: wrap; }
    .badge { margin-left: auto; font-size: var(--font-size-caption); font-weight: var(--font-weight-bold); color: var(--color-primary); }
    .meta, .resolution { color: var(--text-secondary); font-size: var(--font-size-caption); }
    .message { white-space: pre-line; }
    .answer { display: grid; gap: var(--space-sm); }
  `],
})
export class ComplaintsPageComponent implements OnInit {
  private readonly api = inject(CommerceApiService);
  private readonly errors = inject(HisHopeApiErrorMessageService);
  private readonly destroyRef = inject(DestroyRef);

  readonly statuses = ["open", "in_progress", "resolved", "rejected"];
  status = "open";
  readonly items = signal<CommerceComplaint[]>([]);
  readonly page = signal(1);
  readonly hasMore = signal(false);
  readonly busy = signal(false);
  readonly error = signal("");
  drafts: Record<string, { status: string; resolution: string }> = {};

  ngOnInit(): void {
    this.load(1);
  }

  load(page: number): void {
    this.busy.set(true);
    this.error.set("");
    this.api.getComplaints(this.status, page).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (result) => {
        for (const c of result.items) this.drafts[c.id] ??= { status: c.status === "open" ? "in_progress" : "resolved", resolution: "" };
        this.items.set(result.items);
        this.page.set(result.page);
        this.hasMore.set(result.hasMore);
        this.busy.set(false);
      },
      error: (e) => { this.error.set(this.errors.message(e, "operator.complaints.loadFailed")); this.busy.set(false); },
    });
  }

  answer(complaint: CommerceComplaint): void {
    const draft = this.drafts[complaint.id];
    this.busy.set(true);
    this.api.answerComplaint(complaint.id, draft.status, draft.resolution.trim()).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (updated) => {
        this.items.set(this.items().map((c) => (c.id === updated.id ? updated : c)));
        this.busy.set(false);
      },
      error: (e) => { this.error.set(this.errors.message(e, "operator.complaints.answerFailed")); this.busy.set(false); },
    });
  }
}
