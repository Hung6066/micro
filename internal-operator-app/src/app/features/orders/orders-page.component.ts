import { FormsModule } from "@angular/forms";
import { CurrencyPipe, DatePipe } from "@angular/common";
import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  DestroyRef,
  OnInit,
  inject,
} from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { HttpClient, HttpParams } from "@angular/common/http";
import {
  HisHopeActionButtonComponent,
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeSelectComponent } from "@his-hope/frontend-foundation/ui/select";
import {
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import {
  HisHopeCommerceOrderDto,
  HisHopeCommerceOrderListResponse,
} from "@his-hope/frontend-foundation/contracts";
import { environment } from "../../../environments/environment";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { HisHopeApiErrorMessageService as ApiErrorMessageService } from "@his-hope/frontend-foundation/i18n";
import { AdminDirectoryService, OperatorDirectoryUser } from "../../core/services/admin-directory.service";
import { OperatorConfirmService } from "../../core/services/operator-confirm.service";

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    FormsModule,
    CurrencyPipe,
    DatePipe,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeStateComponent,
    HisHopeTranslatePipe,
    HisHopeSelectComponent,
    HisHopeActionButtonComponent,
  ],
  template: `
    <hh-page-layout>
      <hh-page-header
        hhPageHeader
        [title]="'customerPortal.ordersTitle' | hhTranslate: 'Commerce orders'"
        [subtitle]="pageSubtitle"
      />
      <form class="filters" (ngSubmit)="applyFilters()" data-testid="operator-order-filters">
        <label>
          {{ "operator.orders.filterStatus" | hhTranslate: "Status" }}
          <hh-select name="status" [(ngModel)]="filterStatus">
            <option value="">{{ "operator.orders.filterAll" | hhTranslate: "All" }}</option>
            <option value="pending_approval">{{ "customerPortal.orderStatusPending_approval" | hhTranslate: "waiting for buyer approval" }}</option>
            <option value="credit_review">{{ "customerPortal.orderStatusCredit_review" | hhTranslate: "credit review" }}</option>
            <option value="pending">{{ "customerPortal.orderStatusPending" | hhTranslate: "pending" }}</option>
            <option value="confirmed">{{ "customerPortal.orderStatusConfirmed" | hhTranslate: "confirmed" }}</option>
            <option value="shipped">{{ "customerPortal.orderStatusShipped" | hhTranslate: "shipped" }}</option>
            <option value="cancelled">{{ "customerPortal.orderStatusCancelled" | hhTranslate: "cancelled" }}</option>
          </hh-select>
        </label>
        <label>
          {{ "operator.orders.search" | hhTranslate: "Order code, PO or buyer id" }}
          <input type="search" name="search" maxlength="100" [(ngModel)]="filterSearch" />
        </label>
        <label>
          {{ "operator.orders.from" | hhTranslate: "From" }}
          <input type="date" name="from" [(ngModel)]="filterFrom" />
        </label>
        <label>
          {{ "operator.orders.to" | hhTranslate: "To" }}
          <input type="date" name="to" [(ngModel)]="filterTo" />
        </label>
        <hh-action-button kind="primary" icon="search" type="submit" [label]="'operator.orders.apply' | hhTranslate: 'Filter'" [disabled]="loading" />
      </form>
      @if (loading) {
        <hh-state
          kind="loading"
          [message]="'customerPortal.loadingOrders' | hhTranslate: 'Loading orders…'"
        />
      } @else if (error) {
        <hh-state kind="error" [message]="error" />
      } @else if (!orders.length) {
        <hh-state kind="empty" [message]="'customerPortal.noOrders' | hhTranslate: 'No orders for the selected tenant.'" />
      } @else {
        <div class="orders">
          @for (order of orders; track order.id) {
            <article class="order">
              <header>
                <div>
                  <strong>{{ order.id.slice(0, 8) }}</strong>
                  <span>{{ order.createdAt | date: "medium" }}</span>
                </div>
                <hh-select [ngModel]="order.status" (ngModelChange)="updateStatus(order, $event)">
                  @if (order.status === "credit_review") {
                    <option value="credit_review" disabled>{{ "customerPortal.orderStatusCredit_review" | hhTranslate: "credit review" }}</option>
                  }
                  @if (order.status === "pending_approval") {
                    <option value="pending_approval" disabled>{{ "customerPortal.orderStatusPending_approval" | hhTranslate: "waiting for buyer approval" }}</option>
                  }
                  <option value="pending" [disabled]="order.status === 'pending_approval' || order.status === 'credit_review'">{{ "customerPortal.orderStatusPending" | hhTranslate: "pending" }}</option>
                  <option value="confirmed">{{ "customerPortal.orderStatusConfirmed" | hhTranslate: "confirmed" }}</option>
                  <option value="shipped">{{ "customerPortal.orderStatusShipped" | hhTranslate: "shipped" }}</option>
                  <option value="cancelled">{{ "customerPortal.orderStatusCancelled" | hhTranslate: "cancelled" }}</option>
                </hh-select>
              </header>
              <p>
                {{
                  "customerPortal.orderBuyerLine"
                    | hhTranslate
                      : "Buyer: {{buyer}} · {{amount}}"
                      : {
                          buyer: buyerLabel(order.buyerUserId),
                          amount: (order.totalAmount | currency: (order.currency ?? "VND") : "symbol" : "1.0-0") ?? "",
                        }
                }}
              </p>
              @if (order.poNumber || order.deliveryAddress || order.deliveryNote) {
                <p class="purchase">
                  @if (order.poNumber) { <span>{{ "operator.orders.po" | hhTranslate: "PO" }}: {{ order.poNumber }}</span> }
                  @if (order.deliveryAddress) { <span>{{ "operator.orders.deliverTo" | hhTranslate: "Deliver to" }}: {{ order.deliveryAddress }}</span> }
                  @if (order.deliveryNote) { <span>{{ "operator.orders.note" | hhTranslate: "Note" }}: {{ order.deliveryNote }}</span> }
                </p>
              }
              <ul>
                @for (line of order.lines; track line.productId) {
                  <li>{{ line.name }} × {{ line.quantity }}</li>
                }
              </ul>
            </article>
          }
        </div>
      }
      @if (!loading && (page > 1 || hasMore)) {
        <nav class="pager" [attr.aria-label]="'operator.orders.pages' | hhTranslate: 'Pages'">
          <hh-action-button kind="secondary" icon="chevron_left" (pressed)="goTo(page - 1)" [label]="'operator.orders.previous' | hhTranslate: 'Previous'" [disabled]="page <= 1" />
          <span>{{ "operator.orders.pageNumber" | hhTranslate: "Page {{page}}" : { page: page } }}</span>
          <hh-action-button kind="secondary" icon="chevron_right" (pressed)="goTo(page + 1)" [label]="'operator.orders.next' | hhTranslate: 'Next'" [disabled]="!hasMore" />
        </nav>
      }
    </hh-page-layout>
  `,
  styles: [
    `
      :host {
        font-family: var(--font-sans);
      }
      .orders {
        display: grid;
        gap: var(--space-md);
      }
      .purchase { display: flex; flex-wrap: wrap; gap: var(--space-xs) var(--space-md); color: var(--text-secondary); font-size: var(--font-size-caption); }
      .order {
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-card);
        padding: var(--space-md);
      }
      header {
        display: flex;
        justify-content: space-between;
        gap: var(--space-md);
        align-items: center;
      }
      header span {
        display: block;
        color: var(--text-secondary);
        font-size: var(--font-size-caption);
      }
      ul {
        font-size: var(--font-size-body);
      }
      .filters {
        display: flex;
        flex-wrap: wrap;
        align-items: flex-end;
        gap: var(--space-sm) var(--space-md);
        margin-bottom: var(--space-md);
      }
      .filters label {
        display: grid;
        gap: var(--space-xs);
        font-size: var(--font-size-caption);
        color: var(--text-secondary);
      }
      .pager {
        display: flex;
        align-items: center;
        justify-content: center;
        gap: var(--space-md);
        margin-top: var(--space-md);
      }
    `,
  ],
})
export class OrdersPageComponent implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly directory = inject(AdminDirectoryService);
  private readonly tenantContext = inject(TenantContextService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly confirm = inject(OperatorConfirmService);
  private readonly errors = inject(ApiErrorMessageService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);

  loading = true;
  error = "";
  orders: HisHopeCommerceOrderDto[] = [];
  readonly pageSize = 50;
  page = 1;
  hasMore = false;
  filterStatus = "";
  filterSearch = "";
  /** yyyy-MM-dd from the date inputs; the To day is included. */
  filterFrom = "";
  filterTo = "";
  users: OperatorDirectoryUser[] = [];
  tenantLabel: string | null = null;

  get pageSubtitle(): string {
    this.i18n.locale();
    return this.i18n.t("customerPortal.tenantScope", "Tenant: {{tenant}}", {
      tenant:
        this.tenantLabel ??
        this.i18n.t("customerPortal.tenantUnknown", "—"),
    });
  }

  ngOnInit(): void {
    this.tenantContext.activeTenantLabel$
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((label) => {
        this.tenantLabel = label;
        this.cdr.markForCheck();
      });

    this.tenantContext.activeTenantKey$
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => {
        this.page = 1;
        this.loadOrders();
      });
  }

  applyFilters(): void {
    this.page = 1;
    this.loadOrders();
  }

  goTo(page: number): void {
    if (page < 1) return;
    this.page = page;
    this.loadOrders();
  }

  private queryParams(): HttpParams {
    let params = new HttpParams().set("page", this.page).set("pageSize", this.pageSize);
    if (this.filterStatus) params = params.set("status", this.filterStatus);
    if (this.filterSearch.trim()) params = params.set("search", this.filterSearch.trim());
    if (this.filterFrom) params = params.set("from", new Date(`${this.filterFrom}T00:00:00`).toISOString());
    if (this.filterTo) {
      const end = new Date(`${this.filterTo}T00:00:00`);
      end.setDate(end.getDate() + 1);
      params = params.set("to", end.toISOString());
    }
    return params;
  }

  loadOrders(): void {
    this.loading = true;
    this.error = "";
    this.directory.getUsers().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (result) => { this.users = result.items ?? []; this.cdr.markForCheck(); },
      error: () => { this.users = []; this.cdr.markForCheck(); },
    });
    this.http
      .get<HisHopeCommerceOrderListResponse>(`${environment.commerceApiUrl}/orders`, { params: this.queryParams() })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (response) => {
          this.orders = response.items ?? [];
          this.hasMore = response.hasMore === true;
          this.loading = false;
          this.cdr.markForCheck();
        },
        error: (error) => {
          this.error = this.errors.message(error, "customerPortal.ordersLoadFailed");
          this.loading = false;
          this.cdr.markForCheck();
        },
      });
  }

  buyerLabel(userId: string): string {
    const user = this.users.find((candidate) => candidate.id === userId);
    if (!user) return this.i18n.t("operator.orders.buyerAccount", "Buyer account");
    const name = [user.firstName, user.lastName].filter(Boolean).join(" ").trim();
    return name || user.username || user.email;
  }

  async updateStatus(order: HisHopeCommerceOrderDto, status: string): Promise<void> {
    if (status === order.status) return;
    const statusLabel = this.i18n.t(
      `customerPortal.orderStatus${status.charAt(0).toUpperCase()}${status.slice(1)}`, status);
    const params = { order: order.id.slice(0, 8), status: statusLabel };
    const result = await this.confirm.ask({
      title: this.i18n.t("operator.orders.confirmTitle", "Change the order status?"),
      message: status === "cancelled"
        ? this.i18n.t("operator.orders.confirmCancelMessage",
            "Order {{order}} is cancelled and its reserved stock is released. This cannot be undone; the buyer is notified.", params)
        : this.i18n.t("operator.orders.confirmMessage",
            "Order {{order}} moves to \"{{status}}\". It cannot go back; the buyer is notified.", params),
      confirmLabel: this.i18n.t("operator.orders.confirm", "Change status"),
      danger: status === "cancelled",
    });
    if (!result.confirmed) {
      // Re-render so the select shows the stored status again.
      this.orders = this.orders.map((candidate) => (candidate.id === order.id ? { ...candidate } : candidate));
      this.cdr.markForCheck();
      return;
    }
    this.http
      .patch<HisHopeCommerceOrderDto>(
        `${environment.commerceApiUrl}/orders/${order.id}/status`,
        { status },
      )
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (updated) => {
          this.orders = this.orders.map((candidate) =>
            candidate.id === updated.id ? updated : candidate,
          );
          this.cdr.markForCheck();
        },
        error: (error) => {
          this.error = this.errors.message(error, "customerPortal.orderStatusUpdateFailed");
          this.cdr.markForCheck();
        },
      });
  }
}
