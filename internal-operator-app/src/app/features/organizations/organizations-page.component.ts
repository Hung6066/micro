import { BankStatementImportComponent } from "./bank-statement-import.component";
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { DecimalPipe } from "@angular/common";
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
import {
  BuyerAddress,
  BuyerOrganization,
  BuyerOrganizationDetail,
  BuyerOrganizationInput,
  CommerceApiService,
  CreditPosition,
  CreditReviewItem,
  ReceivableEntry,
} from "../../core/services/commerce-api.service";
import { OperatorConfirmService } from "../../core/services/operator-confirm.service";
import { TenantContextService } from "../../core/services/tenant-context.service";

const EMPTY_FORM: BuyerOrganizationInput = {
  code: "", legalName: "", taxCode: "", priceTier: "standard", paymentTerms: "prepaid",
  creditLimit: null, approvalThreshold: null, secondApprovalThreshold: null, erpCustomerCode: "",
};

const EMPTY_ADDRESS: Omit<BuyerAddress, "organizationId"> = {
  id: "", kind: "shipping", label: "", recipient: "", phone: "", line: "", ward: "", province: "", isDefault: false, active: true,
};

/**
 * Buyer companies (docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md, step 1): create and edit the
 * commercial record (tax code, price tier, payment terms, credit, approval thresholds), status, members and
 * address book. Every change is audited by CommerceService.
 */
@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [BankStatementImportComponent, DecimalPipe, FormsModule, HisHopeActionButtonComponent, HisHopePageHeaderComponent, HisHopePageLayoutComponent, HisHopeStateComponent, HisHopeTranslatePipe],
  template: `
    <hh-page-layout data-testid="operator-organizations">
      <hh-page-header hhPageHeader
        [title]="'operator.org.title' | hhTranslate: 'B2B companies'"
        [subtitle]="'operator.org.subtitle' | hhTranslate: 'Buyer companies: tax code, price tier, payment terms, members and addresses.'" />

      @if (error()) { <p class="error" role="alert">{{ error() }}</p> }

      @if (creditReviews().length) {
        <section class="panel reviews">
          <h2>{{ 'operator.credit.reviews' | hhTranslate: 'Orders waiting for a credit review' }}</h2>
          <table>
            <tbody>
              @for (r of creditReviews(); track r.id) {
                <tr>
                  <td><strong>#{{ r.id.slice(0, 8) }}</strong>{{ r.poNumber ? ' · ' + r.poNumber : '' }}<small>{{ orgName(r.organizationId) }}</small></td>
                  <td>{{ r.totalAmount | number: '1.0-0' }} {{ r.currency }}</td>
                  <td>
                    @if (r.position; as p) {
                      <small>{{ 'operator.credit.exposure' | hhTranslate: 'Exposure' }} {{ p.exposure | number: '1.0-0' }} / {{ p.creditLimit === null ? '—' : (p.creditLimit | number: '1.0-0') }}{{ p.overdue > 0 ? ' · ' + ('operator.credit.overdue' | hhTranslate: 'Overdue') + ' ' + (p.overdue | number: '1.0-0') : '' }}</small>
                    }
                  </td>
                  <td class="actions">
                    <hh-action-button kind="primary" icon="check" (pressed)="decideCredit(r, 'approve')" [label]="'operator.credit.approve' | hhTranslate: 'Approve'" [disabled]="busy()" />
                    <hh-action-button kind="secondary" icon="block" (pressed)="decideCredit(r, 'refuse')" [label]="'operator.credit.refuse' | hhTranslate: 'Refuse'" [disabled]="busy()" />
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </section>
      }

      <div class="layout">
        <section class="panel list">
          <form class="toolbar" (ngSubmit)="load(1)">
            <input name="search" [(ngModel)]="search" [attr.aria-label]="'operator.org.search' | hhTranslate: 'Search'" [placeholder]="'operator.org.search' | hhTranslate: 'Search'" />
            <select name="statusFilter" [(ngModel)]="statusFilter" (ngModelChange)="load(1)" [attr.aria-label]="'operator.org.status' | hhTranslate: 'Status'">
              <option value="">{{ 'operator.org.allStatuses' | hhTranslate: 'All statuses' }}</option>
              @for (s of statuses; track s) { <option [value]="s">{{ 'operator.org.status.' + s | hhTranslate: s }}</option> }
            </select>
            <hh-action-button kind="secondary" icon="search" type="submit" [label]="'common.search' | hhTranslate: 'Search'" [disabled]="busy()" />
            <hh-action-button kind="primary" icon="add" (pressed)="startCreate()" [label]="'operator.org.new' | hhTranslate: 'New company'" />
          </form>
          <div class="toolbar export">
            <span>{{ 'operator.misa.export' | hhTranslate: 'MISA export' }}</span>
            <input type="date" name="exportFrom" [(ngModel)]="exportFrom" [attr.aria-label]="'operator.misa.from' | hhTranslate: 'From'" />
            <input type="date" name="exportTo" [(ngModel)]="exportTo" [attr.aria-label]="'operator.misa.to' | hhTranslate: 'To'" />
            @for (k of exportKinds; track k) {
              <hh-action-button kind="secondary" icon="download" (pressed)="download(k)" [label]="'operator.misa.' + k | hhTranslate: k" [disabled]="busy()" />
            }
          </div>
          <app-bank-statement-import />
          @if (items().length) {
            <ul class="rows">
              @for (org of items(); track org.id) {
                <li>
                  <button type="button" class="row" [class.selected]="selected()?.organization?.id === org.id" (click)="open(org.id)">
                    <strong>{{ org.legalName }}</strong>
                    <small>{{ org.code }} · {{ org.taxCode || '—' }} · {{ 'operator.org.status.' + org.status | hhTranslate: org.status }} · {{ org.memberCount }} {{ 'operator.org.membersShort' | hhTranslate: 'members' }}</small>
                  </button>
                </li>
              }
            </ul>
            <div class="pager">
              <hh-action-button kind="secondary" icon="chevron_left" (pressed)="load(page - 1)" [label]="'common.previous' | hhTranslate: 'Previous'" [disabled]="busy() || page <= 1" />
              <span>{{ page }}</span>
              <hh-action-button kind="secondary" icon="chevron_right" (pressed)="load(page + 1)" [label]="'common.next' | hhTranslate: 'Next'" [disabled]="busy() || !hasMore()" />
            </div>
          } @else if (!busy()) {
            <hh-state kind="empty" [message]="'operator.org.empty' | hhTranslate: 'No companies yet.'" />
          }
        </section>

        @if (editing()) {
          <section class="panel">
            <h2>{{ (form.expectedUpdatedAt ? 'operator.org.edit' : 'operator.org.new') | hhTranslate: (form.expectedUpdatedAt ? 'Edit company' : 'New company') }}</h2>
            <form class="grid" (ngSubmit)="save()">
              <label>{{ 'operator.org.code' | hhTranslate: 'Customer code' }}<input name="code" [(ngModel)]="form.code" required maxlength="30" /></label>
              <label>{{ 'operator.org.taxCode' | hhTranslate: 'Tax code (MST/CCCD)' }}<input name="taxCode" [(ngModel)]="form.taxCode" maxlength="14" /></label>
              <label class="wide">{{ 'operator.org.legalName' | hhTranslate: 'Legal name' }}<input name="legalName" [(ngModel)]="form.legalName" required maxlength="300" /></label>
              <label>{{ 'operator.customers.tier' | hhTranslate: 'Price tier' }}
                <select name="priceTier" [(ngModel)]="form.priceTier">
                  @for (t of tiers; track t) { <option [value]="t">{{ 'operator.customers.tier.' + t | hhTranslate: t }}</option> }
                </select></label>
              <label>{{ 'operator.org.paymentTerms' | hhTranslate: 'Payment terms' }}
                <select name="paymentTerms" [(ngModel)]="form.paymentTerms">
                  @for (p of paymentTerms; track p) { <option [value]="p">{{ 'operator.org.terms.' + p | hhTranslate: p }}</option> }
                </select></label>
              <label>{{ 'operator.org.creditLimit' | hhTranslate: 'Credit limit' }}<input name="creditLimit" type="number" min="0" [(ngModel)]="form.creditLimit" /></label>
              <label>{{ 'operator.org.erpCode' | hhTranslate: 'MISA customer code' }}<input name="erpCustomerCode" [(ngModel)]="form.erpCustomerCode" maxlength="50" /></label>
              <label>{{ 'operator.org.approvalThreshold' | hhTranslate: 'Approval above' }}<input name="approvalThreshold" type="number" min="0" [(ngModel)]="form.approvalThreshold" /></label>
              <label>{{ 'operator.org.secondApprovalThreshold' | hhTranslate: 'Second approval above' }}<input name="secondApprovalThreshold" type="number" min="0" [(ngModel)]="form.secondApprovalThreshold" /></label>
              <div class="wide actions">
                <hh-action-button kind="primary" icon="save" type="submit" [label]="'common.save' | hhTranslate: 'Save'" [disabled]="busy()" />
                <hh-action-button kind="secondary" icon="close" (pressed)="editing.set(false)" [label]="'common.cancel' | hhTranslate: 'Cancel'" />
              </div>
            </form>
          </section>
        } @else if (selected(); as d) {
          <section class="panel">
            <header class="detail-head">
              <div>
                <h2>{{ d.organization.legalName }}</h2>
                <small>{{ d.organization.code }} · {{ d.organization.taxCode || '—' }} · {{ 'operator.org.status.' + d.organization.status | hhTranslate: d.organization.status }}</small>
              </div>
              <hh-action-button kind="secondary" icon="edit" (pressed)="startEdit(d.organization)" [label]="'operator.org.edit' | hhTranslate: 'Edit company'" />
            </header>
            <dl class="facts">
              <dt>{{ 'operator.customers.tier' | hhTranslate: 'Price tier' }}</dt><dd>{{ 'operator.customers.tier.' + d.organization.priceTier | hhTranslate: d.organization.priceTier }}</dd>
              <dt>{{ 'operator.org.paymentTerms' | hhTranslate: 'Payment terms' }}</dt><dd>{{ 'operator.org.terms.' + d.organization.paymentTerms | hhTranslate: d.organization.paymentTerms }}</dd>
              <dt>{{ 'operator.org.creditLimit' | hhTranslate: 'Credit limit' }}</dt><dd>{{ d.organization.creditLimit === null ? '—' : (d.organization.creditLimit | number: '1.0-0') + ' ' + d.organization.currency }}</dd>
              <dt>{{ 'operator.org.erpCode' | hhTranslate: 'MISA customer code' }}</dt><dd>{{ d.organization.erpCustomerCode || '—' }}</dd>
            </dl>
            <div class="actions">
              @for (s of statuses; track s) {
                @if (s !== d.organization.status && d.organization.status !== 'closed') {
                  <hh-action-button kind="secondary" [icon]="statusIcons[s]" (pressed)="changeStatus(d.organization, s)" [label]="'operator.org.setStatus.' + s | hhTranslate: s" [disabled]="busy()" />
                }
              }
            </div>

            @if (credit(); as c) {
              <h3>{{ 'operator.credit.title' | hhTranslate: 'Receivables' }}</h3>
              <dl class="facts">
                <dt>{{ 'operator.credit.balance' | hhTranslate: 'Balance (owed)' }}</dt><dd>{{ c.position.balance | number: '1.0-0' }}</dd>
                <dt>{{ 'operator.credit.uninvoiced' | hhTranslate: 'Orders not yet invoiced' }}</dt><dd>{{ c.position.uninvoicedOrders | number: '1.0-0' }}</dd>
                <dt>{{ 'operator.credit.exposure' | hhTranslate: 'Exposure' }}</dt><dd>{{ c.position.exposure | number: '1.0-0' }}{{ c.available === null ? '' : ' · ' + ('operator.credit.available' | hhTranslate: 'available') + ' ' + (c.available | number: '1.0-0') }}</dd>
                <dt>{{ 'operator.credit.overdue' | hhTranslate: 'Overdue' }}</dt><dd [class.danger]="c.position.overdue > 0">{{ c.position.overdue | number: '1.0-0' }}</dd>
                <dt>{{ 'operator.credit.aging' | hhTranslate: 'Aging' }}</dt><dd>0: {{ c.position.aging['current'] | number: '1.0-0' }} · 1–30: {{ c.position.aging['1-30'] | number: '1.0-0' }} · 31–60: {{ c.position.aging['31-60'] | number: '1.0-0' }} · &gt;60: {{ c.position.aging['>60'] | number: '1.0-0' }}</dd>
              </dl>
              <form class="inline" (ngSubmit)="recordReceivable(d.organization.id)">
                <select name="recKind" [(ngModel)]="receivable.kind" [attr.aria-label]="'operator.credit.kind' | hhTranslate: 'Kind'">
                  <option value="payment">{{ 'operator.credit.kind.payment' | hhTranslate: 'Payment' }}</option>
                  <option value="credit_note">{{ 'operator.credit.kind.credit_note' | hhTranslate: 'Credit note' }}</option>
                  <option value="adjustment">{{ 'operator.credit.kind.adjustment' | hhTranslate: 'Adjustment' }}</option>
                </select>
                <input name="recAmount" type="number" [(ngModel)]="receivable.amount" [placeholder]="'operator.credit.amount' | hhTranslate: 'Amount'" [attr.aria-label]="'operator.credit.amount' | hhTranslate: 'Amount'" />
                <input name="recReference" [(ngModel)]="receivable.reference" maxlength="200" [placeholder]="'operator.credit.reference' | hhTranslate: 'Bank / MISA reference'" [attr.aria-label]="'operator.credit.reference' | hhTranslate: 'Bank / MISA reference'" />
                <input name="recNote" [(ngModel)]="receivable.note" maxlength="500" [placeholder]="'operator.credit.note' | hhTranslate: 'Note'" [attr.aria-label]="'operator.credit.note' | hhTranslate: 'Note'" />
                <hh-action-button kind="secondary" icon="add" type="submit" [label]="'operator.credit.record' | hhTranslate: 'Record'" [disabled]="busy() || !receivable.amount" />
              </form>
              <table class="ledger">
                <tbody>
                  @for (e of c.entries; track e.id) {
                    <tr>
                      <td>{{ e.occurredAt.slice(0, 10) }}</td>
                      <td>{{ 'operator.credit.kind.' + e.kind | hhTranslate: e.kind }}</td>
                      <td>{{ e.reference }}<small>{{ e.note }}</small></td>
                      <td class="num">{{ e.amount | number: '1.0-0' }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            }

            <h3>{{ 'operator.org.members' | hhTranslate: 'Members' }}</h3>
            <table>
              <tbody>
                @for (m of d.members; track m.userId) {
                  <tr>
                    <td><strong>{{ m.displayName || m.email || m.userId }}</strong><small>{{ m.email }}</small></td>
                    <td>{{ 'operator.org.role.' + m.role | hhTranslate: m.role }}</td>
                    <td>{{ m.spendingLimit === null ? '' : (m.spendingLimit | number: '1.0-0') }}</td>
                    <td><hh-action-button kind="secondary" icon="person_remove" (pressed)="removeMember(d.organization.id, m.userId)" [label]="'operator.org.remove' | hhTranslate: 'Remove'" [disabled]="busy()" /></td>
                  </tr>
                }
              </tbody>
            </table>
            <form class="inline" (ngSubmit)="addMember(d.organization.id)">
              <input name="memberUserId" list="customer-ids" [(ngModel)]="memberUserId" [placeholder]="'operator.org.userId' | hhTranslate: 'Buyer account id'" [attr.aria-label]="'operator.org.userId' | hhTranslate: 'Buyer account id'" />
              <select name="memberRole" [(ngModel)]="memberRole" [attr.aria-label]="'operator.org.roleLabel' | hhTranslate: 'Role'">
                @for (r of roles; track r) { <option [value]="r">{{ 'operator.org.role.' + r | hhTranslate: r }}</option> }
              </select>
              <input name="memberLimit" type="number" min="0" [(ngModel)]="memberLimit" [placeholder]="'operator.org.spendingLimit' | hhTranslate: 'Spending limit'" [attr.aria-label]="'operator.org.spendingLimit' | hhTranslate: 'Spending limit'" />
              <hh-action-button kind="secondary" icon="person_add" type="submit" [label]="'operator.org.addMember' | hhTranslate: 'Add member'" [disabled]="busy() || !memberUserId.trim()" />
            </form>

            <form class="inline" (ngSubmit)="invite(d.organization.id)">
              <input name="inviteEmail" type="email" [(ngModel)]="inviteForm.email" [placeholder]="'operator.org.inviteEmail' | hhTranslate: 'E-mail to invite'" [attr.aria-label]="'operator.org.inviteEmail' | hhTranslate: 'E-mail to invite'" />
              <input name="inviteName" [(ngModel)]="inviteForm.displayName" [placeholder]="'operator.org.inviteName' | hhTranslate: 'Full name'" [attr.aria-label]="'operator.org.inviteName' | hhTranslate: 'Full name'" />
              <select name="inviteRole" [(ngModel)]="inviteForm.role" [attr.aria-label]="'operator.org.roleLabel' | hhTranslate: 'Role'">
                @for (r of roles; track r) { <option [value]="r">{{ 'operator.org.role.' + r | hhTranslate: r }}</option> }
              </select>
              <hh-action-button kind="secondary" icon="forward_to_inbox" type="submit" [label]="'operator.org.invite' | hhTranslate: 'Invite by e-mail'" [disabled]="busy() || !inviteForm.email.trim()" />
            </form>
            @if (inviteNotice()) { <p role="status">{{ inviteNotice() | hhTranslate: inviteNotice() }}</p> }

            <h3>{{ 'operator.org.addresses' | hhTranslate: 'Addresses' }}</h3>
            <ul class="addresses">
              @for (a of d.addresses; track a.id) {
                <li [class.inactive]="!a.active">
                  <span>{{ 'operator.org.kind.' + a.kind | hhTranslate: a.kind }}{{ a.isDefault ? ' · ' + ('operator.org.default' | hhTranslate: 'default') : '' }}{{ a.active ? '' : ' · ' + ('operator.org.inactive' | hhTranslate: 'inactive') }}</span>
                  <strong>{{ a.label }}</strong> {{ a.line }}{{ a.ward ? ', ' + a.ward : '' }}{{ a.province ? ', ' + a.province : '' }}
                  <button type="button" class="link" (click)="address = { id: a.id, kind: a.kind, label: a.label, recipient: a.recipient, phone: a.phone, line: a.line, ward: a.ward, province: a.province, isDefault: a.isDefault, active: a.active }">{{ 'common.edit' | hhTranslate: 'Edit' }}</button>
                </li>
              }
            </ul>
            <form class="grid" (ngSubmit)="saveAddress(d.organization.id)">
              <label>{{ 'operator.org.kindLabel' | hhTranslate: 'Kind' }}
                <select name="addrKind" [(ngModel)]="address.kind">
                  <option value="billing">{{ 'operator.org.kind.billing' | hhTranslate: 'billing' }}</option>
                  <option value="shipping">{{ 'operator.org.kind.shipping' | hhTranslate: 'shipping' }}</option>
                </select></label>
              <label>{{ 'operator.org.addrLabel' | hhTranslate: 'Name' }}<input name="addrLabel" [(ngModel)]="address.label" maxlength="100" /></label>
              <label class="wide">{{ 'operator.org.addrLine' | hhTranslate: 'Street address' }}<input name="addrLine" [(ngModel)]="address.line" maxlength="300" /></label>
              <label>{{ 'operator.org.addrWard' | hhTranslate: 'Ward' }}<input name="addrWard" [(ngModel)]="address.ward" maxlength="100" /></label>
              <label>{{ 'operator.org.addrProvince' | hhTranslate: 'Province' }}<input name="addrProvince" [(ngModel)]="address.province" maxlength="100" /></label>
              <label>{{ 'operator.org.addrRecipient' | hhTranslate: 'Recipient' }}<input name="addrRecipient" [(ngModel)]="address.recipient" maxlength="200" /></label>
              <label>{{ 'operator.org.addrPhone' | hhTranslate: 'Phone' }}<input name="addrPhone" [(ngModel)]="address.phone" maxlength="50" /></label>
              <label class="check"><input type="checkbox" name="addrDefault" [(ngModel)]="address.isDefault" /> {{ 'operator.org.default' | hhTranslate: 'default' }}</label>
              <label class="check"><input type="checkbox" name="addrActive" [(ngModel)]="address.active" /> {{ 'operator.org.activeAddress' | hhTranslate: 'in use' }}</label>
              <div class="wide actions">
                <hh-action-button kind="secondary" icon="save" type="submit" [label]="(address.id ? 'operator.org.saveAddress' : 'operator.org.addAddress') | hhTranslate: (address.id ? 'Save address' : 'Add address')" [disabled]="busy() || !address.line.trim()" />
              </div>
            </form>
          </section>
        }
      </div>
      <datalist id="customer-ids">
        @for (c of customerIds(); track c.userId) { <option [value]="c.userId">{{ c.label }}</option> }
      </datalist>
    </hh-page-layout>
  `,
  styles: [`
    :host { display: block; }
    .layout { display: grid; gap: var(--space-md); grid-template-columns: minmax(260px, 1fr) minmax(0, 2fr); align-items: start; }
    @media (max-width: 900px) { .layout { grid-template-columns: 1fr; } }
    .panel { padding: var(--space-md); border: 1px solid var(--border-subtle); border-radius: var(--radius-card, 12px); background: var(--surface-raised); }
    .toolbar, .inline, .actions { display: flex; flex-wrap: wrap; gap: var(--space-sm); align-items: center; }
    .grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--space-sm); margin-top: var(--space-sm); }
    .grid label { display: grid; gap: var(--space-xs); font-size: var(--font-size-caption); color: var(--text-secondary); }
    .grid .wide { grid-column: 1 / -1; }
    .grid .check { display: flex; align-items: center; }
    input, select { min-height: var(--control-height); padding: 0 var(--space-sm); border: 1px solid var(--border-subtle); border-radius: var(--radius-control); background: var(--surface-base, var(--surface-raised)); color: var(--text-primary); font: inherit; max-width: 100%; }
    .rows, .addresses { list-style: none; margin: var(--space-sm) 0 0; padding: 0; }
    .row { display: grid; width: 100%; text-align: left; padding: var(--space-sm); border: 0; border-bottom: 1px solid var(--border-subtle); background: none; color: inherit; cursor: pointer; font: inherit; }
    .row.selected { background: var(--surface-muted, var(--surface-base)); }
    .row small, td small, .detail-head small { display: block; color: var(--text-secondary); }
    .detail-head { display: flex; justify-content: space-between; gap: var(--space-sm); }
    .facts { display: grid; grid-template-columns: max-content 1fr; gap: var(--space-xs) var(--space-md); }
    .facts dd { margin: 0; }
    table { width: 100%; border-collapse: collapse; }
    td { padding: var(--space-xs); border-bottom: 1px solid var(--border-subtle); vertical-align: top; }
    .addresses li { padding: var(--space-xs) 0; border-bottom: 1px solid var(--border-subtle); }
    .addresses li.inactive { color: var(--text-secondary); }
    .addresses span { display: block; font-size: var(--font-size-caption); color: var(--text-secondary); }
    .link { border: 0; background: none; color: var(--color-primary); cursor: pointer; font: inherit; }
    .pager { display: flex; gap: var(--space-sm); align-items: center; justify-content: flex-end; margin-top: var(--space-sm); }
    .error { color: var(--color-danger); }
    .reviews { margin-bottom: var(--space-md); }
    .export { margin-top: var(--space-sm); font-size: var(--font-size-caption); color: var(--text-secondary); }
    .danger { color: var(--color-danger); }
    .num { text-align: right; white-space: nowrap; }
    .ledger small { display: block; color: var(--text-secondary); }
  `],
})
export class OrganizationsPageComponent implements OnInit {
  private readonly api = inject(CommerceApiService);
  private readonly confirm = inject(OperatorConfirmService);
  private readonly tenantContext = inject(TenantContextService);
  private readonly errors = inject(ApiErrorMessageService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly destroyRef = inject(DestroyRef);

  readonly statuses = ["pending", "active", "suspended", "closed"];
  readonly statusIcons: Record<string, string> = { pending: "hourglass_empty", active: "check_circle", suspended: "pause_circle", closed: "block" };
  readonly tiers = ["standard", "wholesale", "distributor"];
  readonly paymentTerms = ["prepaid", "cod", "net15", "net30", "net60"];
  readonly roles = ["admin", "approver", "purchaser", "viewer"];

  readonly items = signal<BuyerOrganization[]>([]);
  readonly hasMore = signal(false);
  readonly selected = signal<BuyerOrganizationDetail | null>(null);
  readonly editing = signal(false);
  readonly busy = signal(false);
  readonly error = signal("");
  readonly customerIds = signal<{ userId: string; label: string }[]>([]);
  readonly creditReviews = signal<CreditReviewItem[]>([]);
  readonly credit = signal<{ position: CreditPosition; available: number | null; entries: ReceivableEntry[] } | null>(null);
  receivable = { kind: "payment", amount: 0, reference: "", note: "" };
  readonly exportKinds = ["customers", "sales", "receipts"] as const;
  exportFrom = new Date(Date.now() - 30 * 86_400_000).toISOString().slice(0, 10);
  exportTo = new Date().toISOString().slice(0, 10);
  inviteForm = { email: "", displayName: "", role: "admin", spendingLimit: null as number | null };
  readonly inviteNotice = signal("");

  search = "";
  statusFilter = "";
  page = 1;
  form: BuyerOrganizationInput = { ...EMPTY_FORM };
  address: Omit<BuyerAddress, "organizationId"> = { ...EMPTY_ADDRESS };
  memberUserId = "";
  memberRole = "purchaser";
  memberLimit: number | null = null;

  ngOnInit(): void {
    this.tenantContext.activeTenantKey$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => {
      this.selected.set(null);
      this.load(1);
      this.loadCreditReviews();
      this.api.getCustomers("", 1, 500).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: (page) => this.customerIds.set(page.items.map((c) => ({ userId: c.userId, label: [c.displayName, c.email, c.companyName].filter(Boolean).join(" · ") }))),
      });
    });
  }

  load(page: number): void {
    this.page = Math.max(page, 1);
    this.run(this.api.getOrganizations(this.search, this.statusFilter, this.page), (result) => {
      this.items.set(result.items);
      this.hasMore.set(result.hasMore);
    });
  }

  open(id: string): void {
    this.editing.set(false);
    this.address = { ...EMPTY_ADDRESS };
    this.credit.set(null);
    this.run(this.api.getOrganization(id), (detail) => this.selected.set(detail));
    this.api.getOrganizationCredit(id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (c) => this.credit.set(c) });
  }

  startCreate(): void {
    this.form = { ...EMPTY_FORM };
    this.editing.set(true);
  }

  startEdit(org: BuyerOrganization): void {
    this.form = {
      code: org.code, legalName: org.legalName, taxCode: org.taxCode, priceTier: org.priceTier, paymentTerms: org.paymentTerms,
      creditLimit: org.creditLimit, approvalThreshold: org.approvalThreshold, secondApprovalThreshold: org.secondApprovalThreshold,
      erpCustomerCode: org.erpCustomerCode, expectedUpdatedAt: org.updatedAt,
    };
    this.editing.set(true);
  }

  async save(): Promise<void> {
    const current = this.selected()?.organization;
    const editingExisting = !!this.form.expectedUpdatedAt && !!current;
    if (editingExisting && (current!.priceTier !== this.form.priceTier || current!.creditLimit !== this.form.creditLimit || current!.paymentTerms !== this.form.paymentTerms)) {
      const result = await this.confirm.ask({
        title: this.i18n.t("operator.org.confirmCommercialTitle", "Change commercial terms?"),
        message: this.i18n.t("operator.org.confirmCommercialMessage", "Price tier, payment terms or credit limit change for every buyer of this company. The change is recorded under your name."),
        confirmLabel: this.i18n.t("common.save", "Save"),
        danger: true,
      });
      if (!result.confirmed) return;
    }
    const body = { ...this.form, taxCode: this.form.taxCode.trim() };
    const request = editingExisting ? this.api.updateOrganization(current!.id, body) : this.api.createOrganization(body);
    this.run(request, (org) => {
      this.editing.set(false);
      this.load(this.page);
      this.open(org.id);
    });
  }

  async changeStatus(org: BuyerOrganization, status: string): Promise<void> {
    const result = await this.confirm.ask({
      title: this.i18n.t("operator.org.confirmStatusTitle", "Change the company status?"),
      message: this.i18n.t("operator.org.confirmStatusMessage", "{{company}} becomes \"{{status}}\".", {
        company: org.legalName, status: this.i18n.t(`operator.org.status.${status}`, status),
      }),
      confirmLabel: this.i18n.t("operator.org.confirmStatus", "Change status"),
      danger: status === "suspended" || status === "closed",
    });
    if (!result.confirmed) return;
    this.run(this.api.setOrganizationStatus(org.id, status), () => { this.open(org.id); this.load(this.page); });
  }

  addMember(id: string): void {
    this.run(this.api.saveOrganizationMember(id, this.memberUserId.trim(), this.memberRole, this.memberLimit), () => {
      this.memberUserId = "";
      this.memberLimit = null;
      this.open(id);
    });
  }

  async removeMember(id: string, userId: string): Promise<void> {
    const result = await this.confirm.ask({
      title: this.i18n.t("operator.org.confirmRemoveTitle", "Remove this member?"),
      message: this.i18n.t("operator.org.confirmRemoveMessage", "The person loses access to this company's orders right away. Their account stays."),
      confirmLabel: this.i18n.t("operator.org.remove", "Remove"),
      danger: true,
    });
    if (!result.confirmed) return;
    this.run(this.api.removeOrganizationMember(id, userId), () => this.open(id));
  }

  saveAddress(id: string): void {
    this.run(this.api.saveOrganizationAddress(id, this.address), () => {
      this.address = { ...EMPTY_ADDRESS };
      this.open(id);
    });
  }

  invite(id: string): void {
    this.inviteNotice.set("");
    this.run(this.api.inviteOrganizationMember(id, { ...this.inviteForm, email: this.inviteForm.email.trim() }), (r) => {
      this.inviteNotice.set(r.created ? "operator.org.invitedNew" : "operator.org.invitedExisting");
      this.inviteForm = { email: "", displayName: "", role: "purchaser", spendingLimit: null };
      this.open(id);
    });
  }

  download(kind: "customers" | "sales" | "receipts"): void {
    const from = new Date(`${this.exportFrom}T00:00:00`).toISOString();
    const to = new Date(`${this.exportTo}T23:59:59`).toISOString();
    this.run(this.api.exportAccounting(kind, from, to), (blob) => {
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = `misa-${kind}-${this.exportFrom}-${this.exportTo}.csv`;
      link.click();
      URL.revokeObjectURL(url);
    });
  }

  orgName(id: string | null): string {
    return this.items().find((o) => o.id === id)?.legalName ?? id ?? "";
  }

  recordReceivable(id: string): void {
    this.run(this.api.recordReceivable(id, { ...this.receivable }), () => {
      this.receivable = { kind: "payment", amount: 0, reference: "", note: "" };
      this.open(id);
    });
  }

  async decideCredit(item: CreditReviewItem, decision: "approve" | "refuse"): Promise<void> {
    const result = await this.confirm.ask({
      title: this.i18n.t(decision === "approve" ? "operator.credit.confirmApproveTitle" : "operator.credit.confirmRefuseTitle",
        decision === "approve" ? "Release this order despite the credit limit?" : "Refuse this order?"),
      message: this.i18n.t(decision === "approve" ? "operator.credit.confirmApproveMessage" : "operator.credit.confirmRefuseMessage",
        decision === "approve" ? "The order goes to the factory and reserves stock. The decision and your reason are recorded." : "The order is cancelled and the buyer is told. The decision and your reason are recorded."),
      confirmLabel: this.i18n.t(decision === "approve" ? "operator.credit.approve" : "operator.credit.refuse", decision === "approve" ? "Approve" : "Refuse"),
      danger: true,
      reason: "required",
    });
    if (!result.confirmed) return;
    this.run(this.api.decideCreditReview(item.id, decision, result.reason), () => this.loadCreditReviews());
  }

  private loadCreditReviews(): void {
    this.api.getCreditReviews().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (r) => this.creditReviews.set(r.items) });
  }

  private run<T>(request: import("rxjs").Observable<T>, next: (value: T) => void): void {
    this.busy.set(true);
    this.error.set("");
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (value) => { this.busy.set(false); next(value); },
      error: (e) => { this.error.set(this.errors.message(e, "operator.org.failed")); this.busy.set(false); },
    });
  }
}
