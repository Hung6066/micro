import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormsModule } from "@angular/forms";
import { RouterLink } from "@angular/router";
import { HisHopeApiErrorMessageService as ApiErrorMessageService, HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { BuyerCompanyContext, BuyerCompanyMember, CommerceApiService } from "../../core/services/commerce-api.service";

/** The company being bought for: details, address book, and (for its admins) members and invitations. */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, HisHopeTranslatePipe, RouterLink],
  template: `
    <section class="page-shell page-shell--narrow">
      <div class="fx-container">
        @if (context(); as c) {
          @if (c.personal || !c.organization) {
            <p class="state fx-card">{{ 'buyer.company.none' | hhTranslate }}</p>
          } @else {
            <div class="page-head">
              <p class="page-head__eyebrow">{{ 'buyer.company.eyebrow' | hhTranslate }}</p>
              <h1>{{ c.organization.legalName }}</h1>
              <p>{{ 'buyer.profile.taxCode' | hhTranslate }}: {{ c.organization.taxCode || '—' }} · {{ 'buyer.company.role.' + c.role | hhTranslate }}</p>
            </div>
            <article class="fx-card block">
              <h2>{{ 'buyer.company.addresses' | hhTranslate }}</h2>
              <ul>
                @for (a of c.addresses ?? []; track a.id) {
                  <li><strong>{{ a.label }}</strong> {{ a.line }}{{ a.province ? ', ' + a.province : '' }} <small>{{ (a.kind === 'billing' ? 'buyer.company.billing' : 'buyer.company.shipping') | hhTranslate }}</small></li>
                }
              </ul>
            </article>
            @if (c.mfaRequired) {
              <p class="fx-card block notice" role="alert">{{ 'buyer.company.mfaRequired' | hhTranslate }} <a routerLink="/account/security">{{ 'buyer.nav.security' | hhTranslate }}</a></p>
            }
            @if (c.role === 'admin' && !c.mfaRequired) {
              <article class="fx-card block">
                <h2>{{ 'buyer.company.members' | hhTranslate }}</h2>
                <ul>
                  @for (m of members(); track m.userId) {
                    <li><strong>{{ m.displayName || m.email || m.userId }}</strong> {{ m.email }} <small>{{ 'buyer.company.role.' + m.role | hhTranslate }}</small></li>
                  }
                </ul>
                <form class="invite" (ngSubmit)="invite()">
                  <input type="email" name="email" [(ngModel)]="email" required [placeholder]="'buyer.company.inviteEmail' | hhTranslate" [attr.aria-label]="'buyer.company.inviteEmail' | hhTranslate" />
                  <input name="name" [(ngModel)]="name" [placeholder]="'buyer.company.inviteName' | hhTranslate" [attr.aria-label]="'buyer.company.inviteName' | hhTranslate" />
                  <select name="role" [(ngModel)]="role" [attr.aria-label]="'buyer.company.roleLabel' | hhTranslate">
                    @for (r of roles; track r) { <option [value]="r">{{ 'buyer.company.role.' + r | hhTranslate }}</option> }
                  </select>
                  <button type="submit" class="fx-btn-primary" [disabled]="busy() || !email.trim()">{{ 'buyer.company.invite' | hhTranslate }}</button>
                </form>
                @if (notice()) { <p role="status">{{ notice() | hhTranslate }}</p> }
                @if (error()) { <p class="state--error" role="alert">{{ error() }}</p> }
              </article>
            }
          }
        }
      </div>
    </section>
  `,
  styles: [`
    .page-head__eyebrow { margin: 0 0 0.35rem; color: var(--color-primary); font-weight: var(--font-weight-extrabold); text-transform: uppercase; letter-spacing: 0.08em; font-size: var(--font-size-caption); }
    .block { padding: 1.25rem; margin-bottom: 1rem; }
    ul { list-style: none; padding: 0; margin: 0; }
    li { padding: 0.5rem 0; border-bottom: 1px solid var(--border-default); }
    li small { color: var(--text-secondary); margin-left: 0.5rem; }
    .invite { display: flex; flex-wrap: wrap; gap: 0.5rem; margin-top: 1rem; }
    .invite input, .invite select { font: inherit; padding: 0.5rem; border: 1px solid var(--border-default); border-radius: var(--radius-control, 0.5rem); }
    .state { padding: 1.25rem; }
  `],
})
export class CompanyPageComponent implements OnInit {
  private readonly api = inject(CommerceApiService);
  private readonly errors = inject(ApiErrorMessageService);
  private readonly destroyRef = inject(DestroyRef);
  readonly i18n = inject(HisHopeI18nService);

  readonly roles = ["purchaser", "approver", "viewer", "admin"];
  readonly context = signal<BuyerCompanyContext | null>(null);
  readonly members = signal<BuyerCompanyMember[]>([]);
  readonly busy = signal(false);
  readonly notice = signal("");
  readonly error = signal("");
  email = "";
  name = "";
  role = "purchaser";

  ngOnInit(): void {
    this.api.getCompanyContext().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (c) => { this.context.set(c); if (c.role === "admin" && !c.mfaRequired) this.loadMembers(); },
      error: (e) => this.error.set(this.errors.message(e, "buyer.company.error")),
    });
  }

  invite(): void {
    this.busy.set(true);
    this.notice.set("");
    this.error.set("");
    this.api.inviteCompanyMember(this.email.trim(), this.name.trim(), this.role).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (r) => {
        this.notice.set(r.created ? "buyer.company.invitedNew" : "buyer.company.invitedExisting");
        this.email = ""; this.name = "";
        this.busy.set(false);
        this.loadMembers();
      },
      error: (e) => { this.error.set(this.errors.message(e, "buyer.company.inviteFailed")); this.busy.set(false); },
    });
  }

  private loadMembers(): void {
    this.api.getCompanyMembers().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (r) => this.members.set(r.items) });
  }
}
