import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  OnInit,
  inject,
  signal,
} from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormsModule } from "@angular/forms";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import {
  HisHopeApiErrorMessageService as ApiErrorMessageService,
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import { CommerceApiService, CommerceCustomer, CommerceCustomerPage } from "../../core/services/commerce-api.service";
import { OperatorConfirmService } from "../../core/services/operator-confirm.service";
import { TenantContextService } from "../../core/services/tenant-context.service";

const PRICE_TIERS = ["standard", "wholesale", "distributor"] as const;

/**
 * B2B customers of the selected tenant: who the buyers are, their company, and the price tier
 * that decides which unit price they pay. Only operators can change the tier (buyers cannot
 * set it on their own profile); every change is recorded in the commerce audit trail.
 */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    FormsModule,
    HisHopeActionButtonComponent,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeStateComponent,
    HisHopeTranslatePipe,
  ],
  template: `
    <hh-page-layout data-testid="operator-customers">
      <hh-page-header hhPageHeader
        [title]="'operator.customers.title' | hhTranslate: 'B2B customers'"
        [subtitle]="'operator.customers.subtitle' | hhTranslate: 'Buyers of this tenant and the price tier each one pays.'" />

      <form class="toolbar" (ngSubmit)="load(1)">
        <label class="field">
          <span>{{ 'operator.customers.search' | hhTranslate: 'Search name, email or company' }}</span>
          <input name="search" [(ngModel)]="search" />
        </label>
        <hh-action-button kind="primary" icon="search" type="submit" [label]="'common.search' | hhTranslate: 'Search'" [disabled]="busy()" />
      </form>

      @if (error()) { <p class="error" role="alert">{{ error() }}</p> }

      @if (page(); as p) {
        @if (!p.items.length) {
          <hh-state kind="empty" [message]="'operator.customers.empty' | hhTranslate: 'No buyers match.'" />
        } @else {
          <table class="customers">
            <thead>
              <tr>
                <th scope="col">{{ 'operator.customers.buyer' | hhTranslate: 'Buyer' }}</th>
                <th scope="col">{{ 'operator.customers.company' | hhTranslate: 'Company' }}</th>
                <th scope="col">{{ 'operator.customers.tier' | hhTranslate: 'Price tier' }}</th>
                <th scope="col">{{ 'operator.customers.personalData' | hhTranslate: 'Personal data' }}</th>
              </tr>
            </thead>
            <tbody>
              @for (customer of p.items; track customer.userId) {
                <tr>
                  <td>
                    <strong>{{ customer.displayName || customer.email || customer.userId }}</strong>
                    <small>{{ customer.email }}{{ customer.phone ? ' · ' + customer.phone : '' }}</small>
                  </td>
                  <td>{{ customer.companyName || '—' }}</td>
                  <td>
                    <select
                      [attr.aria-label]="'operator.customers.tier' | hhTranslate: 'Price tier'"
                      [ngModel]="customer.priceTier"
                      [ngModelOptions]="{ standalone: true }"
                      [disabled]="saving() === customer.userId"
                      (ngModelChange)="changeTier(customer, $event)">
                      @for (tier of tiers; track tier) {
                        <option [value]="tier">{{ 'operator.customers.tier.' + tier | hhTranslate: tier }}</option>
                      }
                    </select>
                  </td>
                  <td class="personal-data">
                    <hh-action-button kind="row" icon="download" (pressed)="exportData(customer)" [label]="'operator.customers.exportData' | hhTranslate: 'Export'" [disabled]="saving() === customer.userId" />
                    <hh-action-button kind="row" icon="delete" (pressed)="eraseData(customer)" [label]="'operator.customers.eraseData' | hhTranslate: 'Erase'" [disabled]="saving() === customer.userId" />
                  </td>
                </tr>
              }
            </tbody>
          </table>
          <div class="pager">
            <hh-action-button kind="secondary" icon="chevron_left" (pressed)="load(p.page - 1)" [label]="'common.previous' | hhTranslate: 'Previous'" [disabled]="busy() || p.page <= 1" />
            <span>{{ p.page }}</span>
            <hh-action-button kind="secondary" icon="chevron_right" (pressed)="load(p.page + 1)" [label]="'common.next' | hhTranslate: 'Next'" [disabled]="busy() || !p.hasMore" />
          </div>
        }
      } @else if (busy()) {
        <hh-state kind="loading" [message]="'common.loading' | hhTranslate: 'Loading…'" />
      }
    </hh-page-layout>
  `,
  styles: [`
    :host { display: block; }
    .toolbar { display: flex; flex-wrap: wrap; gap: var(--space-sm); align-items: flex-end; margin-bottom: var(--space-md); }
    .field { display: grid; gap: 4px; min-width: min(280px, 100%); }
    .field span { font-size: var(--font-size-caption); color: var(--text-secondary); }
    input, select { min-height: var(--control-height); padding: 0 var(--space-sm); border: 1px solid var(--border-subtle); border-radius: var(--radius-control); background: var(--surface-base, var(--surface-raised)); color: var(--text-primary); font: inherit; max-width: 100%; }
    .customers { width: 100%; border-collapse: collapse; background: var(--surface-raised); border: 1px solid var(--border-subtle); border-radius: var(--radius-card, 12px); }
    th, td { text-align: left; padding: var(--space-sm); border-bottom: 1px solid var(--border-subtle); vertical-align: top; }
    td small { display: block; color: var(--text-secondary); overflow-wrap: anywhere; }
    .pager { display: flex; gap: var(--space-sm); align-items: center; justify-content: flex-end; margin-top: var(--space-md); }
    .error { color: var(--color-danger); }
  `],
})
export class CustomersPageComponent implements OnInit {
  private readonly api = inject(CommerceApiService);
  private readonly confirm = inject(OperatorConfirmService);
  private readonly tenantContext = inject(TenantContextService);
  private readonly errors = inject(ApiErrorMessageService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly destroyRef = inject(DestroyRef);

  readonly tiers = PRICE_TIERS;
  readonly page = signal<CommerceCustomerPage | null>(null);
  readonly busy = signal(false);
  readonly saving = signal<string | null>(null);
  readonly error = signal("");
  search = "";

  ngOnInit(): void {
    this.tenantContext.activeTenantKey$
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => this.load(1));
  }

  load(page: number): void {
    this.busy.set(true);
    this.error.set("");
    this.api.getCustomers(this.search, Math.max(page, 1))
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (result) => { this.page.set(result); this.busy.set(false); },
        error: (e) => { this.error.set(this.errors.message(e, "operator.customers.loadFailed")); this.busy.set(false); },
      });
  }

  async changeTier(customer: CommerceCustomer, tier: string): Promise<void> {
    if (tier === customer.priceTier) return;
    const label = (value: string) => this.i18n.t(`operator.customers.tier.${value}`, value);
    const result = await this.confirm.ask({
      title: this.i18n.t("operator.customers.confirmTitle", "Change the price tier?"),
      message: this.i18n.t(
        "operator.customers.confirmMessage",
        "{{buyer}} will pay {{tier}} prices on new orders. The change is recorded under your name.",
        { buyer: customer.displayName || customer.email || customer.userId, tier: label(tier) },
      ),
      confirmLabel: this.i18n.t("operator.customers.confirm", "Change tier"),
      danger: true,
    });
    if (!result.confirmed) {
      this.replace(customer); // puts the select back to the stored tier
      return;
    }
    this.saving.set(customer.userId);
    this.api.setCustomerPriceTier(customer.userId, tier)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (updated) => { this.replace({ ...customer, ...updated }); this.saving.set(null); },
        error: (e) => {
          this.error.set(this.errors.message(e, "operator.customers.saveFailed"));
          this.replace(customer);
          this.saving.set(null);
        },
      });
  }

  exportData(customer: CommerceCustomer): void {
    this.saving.set(customer.userId);
    this.api.exportCustomerPersonalData(customer.userId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (blob) => {
          const url = URL.createObjectURL(blob);
          const link = document.createElement("a");
          link.href = url;
          link.download = `du-lieu-ca-nhan-${customer.userId}.json`;
          link.click();
          URL.revokeObjectURL(url);
          this.saving.set(null);
        },
        error: (e) => { this.error.set(this.errors.message(e, "operator.customers.exportFailed")); this.saving.set(null); },
      });
  }

  async eraseData(customer: CommerceCustomer): Promise<void> {
    const result = await this.confirm.ask({
      title: this.i18n.t("operator.customers.eraseTitle", "Erase this buyer's personal data?"),
      message: this.i18n.t(
        "operator.customers.eraseMessage",
        "{{buyer}}: name, e-mail, phone and address are removed, carts and notifications deleted and company memberships ended. Orders and quotes are kept as accounting records. This cannot be undone.",
        { buyer: customer.displayName || customer.email || customer.userId },
      ),
      confirmLabel: this.i18n.t("operator.customers.eraseConfirm", "Erase"),
      danger: true,
      reason: "required",
    });
    if (!result.confirmed) return;
    this.saving.set(customer.userId);
    this.api.eraseCustomerPersonalData(customer.userId, result.reason)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => { this.saving.set(null); this.load(this.page()?.page ?? 1); },
        error: (e) => { this.error.set(this.errors.message(e, "operator.customers.eraseFailed")); this.saving.set(null); },
      });
  }

  private replace(customer: CommerceCustomer): void {
    const current = this.page();
    if (!current) return;
    this.page.set({
      ...current,
      items: current.items.map((item) => (item.userId === customer.userId ? { ...customer } : item)),
    });
  }
}
