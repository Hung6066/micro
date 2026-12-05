import { CurrencyPipe, DatePipe, DecimalPipe } from "@angular/common";
import { FormsModule } from "@angular/forms";
import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  DestroyRef,
  OnInit,
  inject,
} from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { Observable, tap } from "rxjs";
import {
  HisHopePageHeaderComponent,
  HisHopePageLayoutComponent,
  HisHopeStateComponent,
  HisHopeActionButtonComponent,
  HisHopeTabsComponent,
  HisHopeWorkflowStepperComponent,
  HIS_HOPE_TAB_PANEL_IMPORTS,
  hisHopeLazyTabs,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeSelectComponent } from "@his-hope/frontend-foundation/ui/select";
import type { HisHopeSelectOption } from "@his-hope/frontend-foundation/ui/select";
import {
  HisHopeI18nService,
  HisHopeTranslatePipe,
} from "@his-hope/frontend-foundation/i18n";
import {
  buildManufacturingWorkflowRenderModel,
  buildManufacturingWorkflowSteps,
} from "@his-hope/frontend-foundation/domain";
import type { HisHopeWorkflowStepRenderModel } from "@his-hope/frontend-foundation/contracts";
import {
  HisHopePurchaseOrderDto,
  HisHopeSupplierDto,
  HisHopeManufacturingMaterialRequirementDto,
  HisHopePurchaseOrderLineDto,
  HisHopeInboundReceiptDto,
  HisHopeSupplierRfqDto,
  HisHopeSupplierQuotationDto,
  HisHopeSupplierCertificateDto,
  HisHopeSupplierMaterialApprovalDto,
} from "@his-hope/frontend-foundation/contracts";
import { EntityStatusHistoryPanelComponent } from "../../core/components/entity-status-history-panel.component";
import { EntityCrossWorkflowPanelComponent } from "../../core/components/entity-cross-workflow-panel.component";
import { ManufacturingApiService } from "../../core/services/manufacturing-api.service";
import { TenantContextService } from "../../core/services/tenant-context.service";
import { HisHopeApiErrorMessageService as ApiErrorMessageService } from "@his-hope/frontend-foundation/i18n";
import { portalEnumLabel } from "../../core/utils/portal-label.util";
import { RequiresPermissionDirective } from "../../core/directives/requires-permission.directive";
import { OperatorConfirmService } from "../../core/services/operator-confirm.service";
import { ExportCsvButtonComponent } from "../../core/components/export-csv-button.component";
import { PrintListButtonComponent } from "../../core/components/print-list-button.component";
import { ListPagerComponent } from "../../core/components/list-pager.component";
import { EntityPickerComponent, EntityPickerSearch } from "../../core/components/entity-picker.component";
import { supplierPickerLabel } from "../../core/utils/picker-labels";
import { ConcurrencyConflictNoticeComponent } from "../../core/components/concurrency-conflict-notice.component";
import { isConcurrencyConflict } from "../../core/http/row-version";
import { OperatorFacilityDto, OperatorMaterialDto, OperatorSupplierDto, OperatorUomDto, ReferenceCodeDto } from "../../core/contracts/manufacturing-codes";
import { codeForCreate, codeForUpdate, isValidGln, isValidGtin, normalizeGs1, normalizeHsCode } from "../../core/utils/gs1";
import { ManufacturingPageRequest, ServerPagedList } from "../../core/utils/server-paged-list";

type ProcurementTab = "requirements" | "facilities" | "master-data" | "suppliers" | "rfqs" | "purchase-orders" | "inbound-receipts";

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ExportCsvButtonComponent, PrintListButtonComponent, RequiresPermissionDirective, 
    CurrencyPipe,
    DatePipe,
    DecimalPipe,
    FormsModule,
    HisHopePageHeaderComponent,
    HisHopePageLayoutComponent,
    HisHopeStateComponent,
    HisHopeActionButtonComponent,
    HisHopeTabsComponent,
    HisHopeTranslatePipe,
    HisHopeWorkflowStepperComponent,
    EntityStatusHistoryPanelComponent,
    EntityCrossWorkflowPanelComponent,
    HisHopeSelectComponent,
    ListPagerComponent,
    EntityPickerComponent,
    ConcurrencyConflictNoticeComponent,
    HIS_HOPE_TAB_PANEL_IMPORTS,
  ],
  template: `
    <hh-page-layout>
      <hh-page-header
        hhPageHeader
        [title]="'customerPortal.procurementTitle' | hhTranslate: 'Procurement'"
        [subtitle]="pageSubtitle"
      ><op-export-csv path="purchase-orders.csv" permission="manufacturing.procurement.manage" /><op-print-list list="purchase-orders" permission="manufacturing.procurement.manage" [source]="purchaseOrderPrintSource" [filters]="{ status: purchaseOrderStatusFilter }" [search]="purchaseOrderList.query().search" /></hh-page-header>
      @if (tabs.active() === "purchase-orders") {
        <section class="workflow-reference" [attr.data-testid]="'procurement-workflow-reference'">
          <h2 class="workflow-reference__title">
            {{ "customerPortal.workflowPurchaseOrder" | hhTranslate: "Purchase order lifecycle" }}
          </h2>
          <hh-workflow-stepper
            [ariaLabel]="'customerPortal.workflowPurchaseOrder' | hhTranslate: 'Purchase order lifecycle'"
            [steps]="referencePurchaseOrderWorkflowSteps"
          />
        </section>
      }
      <hh-tabs
        class="procurement-nav"
        [label]="'customerPortal.procurementWorkflow' | hhTranslate: 'Procurement workflow'"
        [controller]="tabs"
      >
        <button hhTab="requirements">{{ "customerPortal.materialRequirements" | hhTranslate: "Material requirements" }}</button>
        <button hhTab="facilities">{{ "customerPortal.facilities" | hhTranslate: "Facilities" }}</button>
        <button hhTab="master-data">{{ "customerPortal.masterData" | hhTranslate: "Material and UOM master data" }}</button>
        <button hhTab="suppliers">{{ "customerPortal.suppliers" | hhTranslate: "Suppliers" }}</button>
        <button hhTab="rfqs">{{ "customerPortal.supplierRfqs" | hhTranslate: "Supplier RFQs" }}</button>
        <button hhTab="purchase-orders">{{ "customerPortal.purchaseOrders" | hhTranslate: "Purchase orders" }}</button>
        <button hhTab="inbound-receipts">{{ "customerPortal.inboundReceiptHistory" | hhTranslate: "Inbound receipt history" }}</button>
      </hh-tabs>
        @if (conflict) { <op-concurrency-conflict [busy]="supplierList.loading() || purchaseOrderList.loading()" (reload)="reloadAfterConflict()" /> }
        <hh-tab-panel tab="requirements" [for]="tabs"><ng-template hhTabPanelContent>
        @if (tabs.isLoading('requirements')) { <hh-state kind="loading" [message]="'customerPortal.loadingProcurement' | hhTranslate: 'Loading procurement data…'" /> }
        @else if (loadErrors['requirements']) { <hh-state kind="error" [message]="loadErrors['requirements']" /> }
        @else {
        <section class="section" id="requirements">
          <h2>{{ "customerPortal.materialRequirements" | hhTranslate: "Material requirements" }}</h2>
          @if (!materialRequirements.length) {
            <p class="empty">{{ "customerPortal.noMaterialShortages" | hhTranslate: "No open material shortages." }}</p>
          } @else {
            <div class="cards">
              @for (requirement of materialRequirements; track requirement.materialSku + requirement.productionOrderId) {
                <article class="card" [class.shortage]="requirement.shortageQuantity > 0">
                  <header>
                    <strong>{{ requirement.materialSku }}</strong>
                    <span class="status">{{ requirement.orderNumber }}</span>
                  </header>
                  <p>
                    {{
                      "customerPortal.materialRequirementLine"
                        | hhTranslate
                          : "Required {{required}} {{uom}} · Available {{available}} · Shortage {{shortage}}"
                          : {
                              required: (requirement.requiredQuantity | number: "1.0-2") ?? "",
                              uom: requirement.uom,
                              available: (requirement.availableQuantity | number: "1.0-2") ?? "",
                              shortage: (requirement.shortageQuantity | number: "1.0-2") ?? "",
                            }
                    }}
                  </p>
                </article>
              }
            </div>
          }
        </section>
        }
        </ng-template></hh-tab-panel>
        <hh-tab-panel tab="facilities" [for]="tabs"><ng-template hhTabPanelContent>
        @if (tabs.isLoading('facilities')) { <hh-state kind="loading" [message]="'customerPortal.loadingProcurement' | hhTranslate: 'Loading procurement data…'" /> }
        @else if (loadErrors['facilities']) { <hh-state kind="error" [message]="loadErrors['facilities']" /> }
        @else {
        <section class="section" id="facilities">
          <div class="section-heading"><h2>{{ "customerPortal.facilities" | hhTranslate: "Facilities" }}</h2><hh-action-button kind="secondary" icon="add_home_work" [label]="'customerPortal.addFacility' | hhTranslate: 'Add facility'" (pressed)="startFacility()" /></div>
          @if (facilityDraft) {
            <form class="supplier-form" (ngSubmit)="saveFacility()">
              <label>{{ "customerPortal.facilityCode" | hhTranslate: "Code" }}<input name="facilityCode" [(ngModel)]="facilityDraft.code" required /></label>
              <label>{{ "customerPortal.facilityName" | hhTranslate: "Name" }}<input name="facilityName" [(ngModel)]="facilityDraft.name" required /></label>
              <label>{{ "operator.codes.gln" | hhTranslate: "GLN (GS1 location)" }}<input name="facilityGln" inputmode="numeric" maxlength="17" [(ngModel)]="facilityDraft.gln" [attr.aria-invalid]="glnInvalid(facilityDraft.gln)" />@if (glnInvalid(facilityDraft.gln)) { <small class="error" role="alert">{{ "operator.codes.glnInvalid" | hhTranslate: "Not a valid 13-digit GLN (check digit)." }}</small> }</label>
              <div class="receipt-actions"><hh-action-button kind="primary" icon="save" type="submit" [label]="'common.save' | hhTranslate: 'Save'" [disabled]="facilityBusy" /><hh-action-button kind="secondary" icon="close" type="button" [label]="'common.cancel' | hhTranslate: 'Cancel'" [disabled]="facilityBusy" (pressed)="facilityDraft = null" /></div>
            </form>
            @if (facilityError) { <p class="error">{{ facilityError }}</p> }
          }
          @if (!facilities.length) { <p class="empty">{{ "customerPortal.noFacilities" | hhTranslate: "No facilities." }}</p> } @else { <ul class="list">@for (facility of facilities; track facility.id) { <li><strong>{{ facility.code }}</strong> — {{ facility.name }}@if (facility.gln) { <span class="status">{{ "operator.codes.glnShort" | hhTranslate: "GLN" }} {{ facility.gln }}</span> }</li> }</ul> }
        </section>
        }
        </ng-template></hh-tab-panel>
        <hh-tab-panel tab="master-data" [for]="tabs"><ng-template hhTabPanelContent>
        @if (loadErrors['master-data']) { <hh-state kind="error" [message]="loadErrors['master-data']" /> }
        <section class="section" id="master-data">
          <div class="section-heading"><h2>{{ "customerPortal.masterData" | hhTranslate: "Material and UOM master data" }}</h2><div class="receipt-actions"><hh-action-button kind="secondary" icon="straighten" [label]="'customerPortal.addUom' | hhTranslate: 'Add UOM'" (pressed)="startUom()" /><hh-action-button kind="secondary" icon="inventory_2" [label]="'customerPortal.addMaterial' | hhTranslate: 'Add material'" (pressed)="startMaterial()" /></div></div>
          @if (uomDraft) { <form class="supplier-form" (ngSubmit)="saveUom()"><label>{{ "customerPortal.uomCode" | hhTranslate: "UOM code" }}<input name="uomCode" [(ngModel)]="uomDraft.code" required /></label><label>{{ "customerPortal.uomName" | hhTranslate: "UOM name" }}<input name="uomName" [(ngModel)]="uomDraft.name" required /></label><label>{{ "customerPortal.uomDimension" | hhTranslate: "Dimension" }}<input name="uomDimension" [(ngModel)]="uomDraft.dimension" required /></label><label for="uomUnece">{{ "operator.codes.uneceCode" | hhTranslate: "UN/ECE code (Rec 20)" }}<hh-select id="uomUnece" name="uomUnece" [(ngModel)]="uomDraft.uneceCode"><option value="">{{ "operator.codes.none" | hhTranslate: "(none)" }}</option>@for (unit of uneceUnits; track unit.code) { <option [value]="unit.code">{{ unit.code }} · {{ unit.name }}</option> }</hh-select></label><div class="receipt-actions"><hh-action-button kind="primary" icon="save" type="submit" [label]="'common.save' | hhTranslate: 'Save'" [disabled]="masterDataBusy" /></div></form> }
          @if (materialDraft) { <form class="supplier-form" (ngSubmit)="saveMaterial()"><label>{{ "customerPortal.materialSku" | hhTranslate: "Material SKU" }}<input name="masterMaterialSku" [(ngModel)]="materialDraft.sku" required /></label><label>{{ "customerPortal.materialName" | hhTranslate: "Material name" }}<input name="materialName" [(ngModel)]="materialDraft.name" required /></label><label for="baseUom">{{ "customerPortal.baseUom" | hhTranslate: "Base UOM" }}<hh-select id="baseUom" name="baseUom" [(ngModel)]="materialDraft.baseUomCode" required><option value="">{{ "customerPortal.selectUom" | hhTranslate: "Select UOM" }}</option>@for (uom of uoms; track uom.code) { <option [value]="uom.code">{{ uom.code }}@if (uom.uneceCode) { ({{ uom.uneceCode }}) } · {{ uom.name }}</option> }</hh-select></label><label>{{ "operator.codes.gtin" | hhTranslate: "GTIN (barcode)" }}<input name="materialGtin" inputmode="numeric" maxlength="18" [(ngModel)]="materialDraft.gtin" [attr.aria-invalid]="gtinInvalid(materialDraft.gtin)" />@if (gtinInvalid(materialDraft.gtin)) { <small class="error" role="alert">{{ "operator.codes.gtinInvalid" | hhTranslate: "Not a valid GTIN-8/12/13/14 (check digit)." }}</small> }</label><label>{{ "operator.codes.hsCode" | hhTranslate: "HS code (8 digits)" }}<input name="materialHsCode" placeholder="1701.99.10" maxlength="12" [(ngModel)]="materialDraft.hsCode" [attr.aria-invalid]="hsCodeInvalid(materialDraft.hsCode)" />@if (hsCodeInvalid(materialDraft.hsCode)) { <small class="error" role="alert">{{ "operator.codes.hsCodeInvalid" | hhTranslate: "Use NNNN.NN.NN or 8 digits." }}</small> }</label><div class="receipt-actions"><hh-action-button kind="primary" icon="save" type="submit" [label]="'common.save' | hhTranslate: 'Save'" [disabled]="masterDataBusy" /></div></form> }
          @if (masterDataError) { <p class="error">{{ masterDataError }}</p> } <op-list-pager [list]="materialList" [label]="'operator.list.materials' | hhTranslate: 'Materials'" [placeholder]="'operator.list.searchSkuName' | hhTranslate: 'SKU or name'" />@if (!materialList.items().length) { @if (materialList.loaded() && !materialList.loading()) { <p class="empty">{{ "customerPortal.noMaterials" | hhTranslate: "No materials." }}</p> } } @else { <ul class="list">@for (material of materialList.items(); track material.id) { <li><strong>{{ material.sku }}</strong> — {{ material.name }} ({{ material.baseUomCode }})@if (material.gtin) { <span class="status">{{ "operator.codes.gtinShort" | hhTranslate: "GTIN" }} {{ material.gtin }}</span> }@if (material.hsCode) { <span class="status">{{ "operator.codes.hsShort" | hhTranslate: "HS" }} {{ material.hsCode }}</span> }</li> }</ul> }
        </section>
        </ng-template></hh-tab-panel>
        <hh-tab-panel tab="suppliers" [for]="tabs"><ng-template hhTabPanelContent>
        <section class="section" id="suppliers">
          <div class="section-heading"><h2>{{ "customerPortal.suppliers" | hhTranslate: "Suppliers" }}</h2><hh-action-button opRequires="manufacturing.procurement.manage" kind="secondary" icon="add_business" [label]="'customerPortal.addSupplier' | hhTranslate: 'Add supplier'" (pressed)="startSupplier()" /></div>
          @if (supplierDraft) {
            <form class="supplier-form" (ngSubmit)="saveSupplier()">
              <label>{{ "customerPortal.supplierCode" | hhTranslate: "Code" }}<input name="supplierCode" [(ngModel)]="supplierDraft.code" required /></label>
              <label>{{ "customerPortal.supplierName" | hhTranslate: "Name" }}<input name="supplierName" [(ngModel)]="supplierDraft.name" required /></label>
              <label>{{ "customerPortal.supplierLegalName" | hhTranslate: "Legal name" }}<input name="supplierLegalName" [(ngModel)]="supplierDraft.legalName" required /></label>
              <label>{{ "operator.codes.taxCode" | hhTranslate: "Tax code (MST)" }}<input name="supplierTaxId" [(ngModel)]="supplierDraft.taxIdentificationNumber" [attr.aria-invalid]="taxCodeInvalid(supplierDraft)" /><small>{{ "operator.codes.taxCodeHint" | hhTranslate: "Vietnamese suppliers: 10 digits, or 10-3 digits for a branch." }}</small>@if (taxCodeInvalid(supplierDraft)) { <small class="error" role="alert">{{ "operator.codes.taxCodeInvalid" | hhTranslate: "An MST has 10 digits, or the form 0123456789-001." }}</small> }</label>
              <label>{{ "customerPortal.supplierContactName" | hhTranslate: "Contact name" }}<input name="supplierContactName" [(ngModel)]="supplierDraft.contactName" /></label>
              <label>{{ "customerPortal.supplierContactEmail" | hhTranslate: "Contact email" }}<input name="supplierContactEmail" type="email" [(ngModel)]="supplierDraft.contactEmail" /></label>
              <label for="supplierCountry">{{ "operator.codes.country" | hhTranslate: "Country (ISO 3166-1)" }}<hh-select id="supplierCountry" name="supplierCountry" [(ngModel)]="supplierDraft.countryCode"><option value="">{{ "operator.codes.none" | hhTranslate: "(none)" }}</option>@if (supplierDraft.countryCode && !hasCountry(supplierDraft.countryCode)) { <option [value]="supplierDraft.countryCode">{{ supplierDraft.countryCode }}</option> }@for (country of countries; track country.code) { <option [value]="country.code">{{ country.code }} · {{ country.name }}</option> }</hh-select></label>
              <label>{{ "operator.codes.gln" | hhTranslate: "GLN (GS1 location)" }}<input name="supplierGln" inputmode="numeric" maxlength="17" [(ngModel)]="supplierDraft.gln" [attr.aria-invalid]="glnInvalid(supplierDraft.gln)" />@if (glnInvalid(supplierDraft.gln)) { <small class="error" role="alert">{{ "operator.codes.glnInvalid" | hhTranslate: "Not a valid 13-digit GLN (check digit)." }}</small> }</label>
              <label for="supplierRisk">{{ "customerPortal.supplierRisk" | hhTranslate: "Risk level" }}<hh-select id="supplierRisk" name="supplierRisk" [(ngModel)]="supplierDraft.riskLevel"><option value="Low">{{ 'operator.supplierRisk.low' | hhTranslate: 'Low' }}</option><option value="Standard">{{ 'operator.supplierRisk.standard' | hhTranslate: 'Standard' }}</option><option value="High">{{ 'operator.supplierRisk.high' | hhTranslate: 'High' }}</option><option value="Critical">{{ 'operator.supplierRisk.critical' | hhTranslate: 'Critical' }}</option></hh-select></label>
              <label class="checkbox"><input name="supplierActive" type="checkbox" [(ngModel)]="supplierDraft.active" /> {{ "customerPortal.supplierActive" | hhTranslate: "Active" }}</label>
              <div class="receipt-actions"><hh-action-button kind="primary" icon="save" type="submit" [label]="'common.save' | hhTranslate: 'Save'" [disabled]="supplierBusy" /><hh-action-button kind="secondary" icon="close" type="button" [label]="'common.cancel' | hhTranslate: 'Cancel'" [disabled]="supplierBusy" (pressed)="supplierDraft = null" /></div>
            </form>
          }
          @if (supplierError && !conflict) { <p class="error" role="alert">{{ supplierError }}</p> }
          <op-list-pager [list]="supplierList" [label]="'customerPortal.suppliers' | hhTranslate: 'Suppliers'" [placeholder]="'operator.list.searchSuppliers' | hhTranslate: 'Code, name or legal name'" />
          @if (!supplierList.items().length) {
            @if (supplierList.loaded() && !supplierList.loading()) { <p class="empty">{{ "customerPortal.noSuppliers" | hhTranslate: "No suppliers." }}</p> }
          } @else {
            <ul class="list">
              @for (supplier of supplierList.items(); track supplier.id) {
                <li>
                  <strong>{{ supplier.code }}</strong> — {{ supplier.name }}@if (supplier.taxIdentificationNumber) { <span class="status">{{ "operator.codes.taxCode" | hhTranslate: "Tax code (MST)" }} {{ supplier.taxIdentificationNumber }}</span> }@if (supplier.gln) { <span class="status">{{ "operator.codes.glnShort" | hhTranslate: "GLN" }} {{ supplier.gln }}</span> }
                  <span class="status">{{ supplierApprovalStatusLabel(supplier.approvalStatus) }} · {{ supplier.riskLevel }}</span>
                  <hh-action-button opRequires="manufacturing.procurement.manage" kind="row" mode="icon-only" icon="edit" [label]="'common.edit' | hhTranslate: 'Edit'" (pressed)="editSupplier(supplier)" /><hh-action-button kind="row" icon="verified_user" [label]="'customerPortal.supplierGovernance' | hhTranslate: 'Governance'" (pressed)="selectSupplierGovernance(supplier)" />
                  @if (supplier.approvalStatus === 'Draft') { <hh-action-button opRequires="manufacturing.procurement.approve" kind="secondary" icon="rate_review" [label]="'customerPortal.submitSupplierApproval' | hhTranslate: 'Submit for approval'" (pressed)="updateSupplierApproval(supplier, 'PendingApproval')" /> }
                  @if (supplier.approvalStatus === 'PendingApproval') { <hh-action-button opRequires="manufacturing.procurement.approve" kind="primary" icon="verified" [label]="'customerPortal.approveSupplier' | hhTranslate: 'Approve supplier'" (pressed)="updateSupplierApproval(supplier, 'Approved')" /> }
                  @if (supplier.approvalStatus === 'Approved') { <hh-action-button opRequires="manufacturing.procurement.approve" kind="secondary" icon="block" [label]="'customerPortal.suspendSupplier' | hhTranslate: 'Suspend supplier'" (pressed)="updateSupplierApproval(supplier, 'Suspended')" /> }
                  @if (supplier.approvalStatus === 'Suspended') { <hh-action-button opRequires="manufacturing.procurement.approve" kind="secondary" icon="verified" [label]="'customerPortal.reapproveSupplier' | hhTranslate: 'Re-approve supplier'" (pressed)="updateSupplierApproval(supplier, 'Approved')" /> }
                  @if (!supplier.active) {
                    <span class="inactive">{{
                      "customerPortal.supplierInactive" | hhTranslate: "inactive"
                    }}</span>
                  }
                </li>
              }
            </ul>
            @if (selectedSupplier) { <div class="supplier-governance"><div class="section-heading"><h3>{{ 'customerPortal.supplierGovernance' | hhTranslate: 'Supplier governance' }} · {{ selectedSupplier.code }}</h3></div><form class="supplier-form" (ngSubmit)="saveCertificate()"><label>{{ 'customerPortal.certificateType' | hhTranslate: 'Certificate type' }}<input name="certificateType" [(ngModel)]="certificateDraft.certificateType" required /></label><label>{{ 'customerPortal.certificateNumber' | hhTranslate: 'Certificate number' }}<input name="certificateNumber" [(ngModel)]="certificateDraft.certificateNumber" required /></label><label>{{ 'customerPortal.issuer' | hhTranslate: 'Issuer' }}<input name="certificateIssuer" [(ngModel)]="certificateDraft.issuer" required /></label><label>{{ 'customerPortal.expiresAt' | hhTranslate: 'Expires at' }}<input name="certificateExpires" type="date" [(ngModel)]="certificateDraft.expiresAt" required /></label><div class="receipt-actions"><hh-action-button kind="secondary" icon="verified" type="submit" [label]="'customerPortal.addCertificate' | hhTranslate: 'Add certificate'" [disabled]="governanceBusy" /></div></form>@if (certificates.length) { <ul class="list">@for (certificate of certificates; track certificate.id) { <li><strong>{{ certificate.certificateType }}</strong> — {{ certificate.certificateNumber }} <span class="status">{{ supplierApprovalStatusLabel(certificate.status) }} · {{ certificate.expiresAt | date:'mediumDate' }}</span></li> }</ul> } @else { <p class="empty">{{ 'customerPortal.noCertificates' | hhTranslate: 'No supplier certificates.' }}</p> }<form class="supplier-form" (ngSubmit)="saveMaterialApproval()"><label>{{ 'customerPortal.materialSku' | hhTranslate: 'Material SKU' }}<input name="approvalMaterialSku" [(ngModel)]="materialApprovalDraft.materialSku" required /></label><label>{{ 'customerPortal.approvedUom' | hhTranslate: 'Approved UOM' }}<input name="approvalUom" [(ngModel)]="materialApprovalDraft.approvedUom" required /></label><div class="receipt-actions"><hh-action-button kind="secondary" icon="fact_check" type="submit" [label]="'customerPortal.addMaterialApproval' | hhTranslate: 'Approve material'" [disabled]="governanceBusy" /></div></form>@if (materialApprovals.length) { <ul class="list">@for (approval of materialApprovals; track approval.id) { <li><strong>{{ approval.materialSku }}</strong> · {{ approval.approvedUom }} <span class="status">{{ supplierApprovalStatusLabel(approval.status) }}</span></li> }</ul> } @else { <p class="empty">{{ 'customerPortal.noMaterialApprovals' | hhTranslate: 'No material approvals.' }}</p> }</div> }
          }
        </section>
        </ng-template></hh-tab-panel>
        <hh-tab-panel tab="rfqs" [for]="tabs"><ng-template hhTabPanelContent>
        <section class="section" id="rfqs">
          <div class="section-heading"><h2>{{ "customerPortal.supplierRfqs" | hhTranslate: "Supplier RFQs" }}</h2><hh-action-button opRequires="manufacturing.procurement.manage" kind="secondary" icon="request_quote" [label]="'customerPortal.addSupplierRfq' | hhTranslate: 'Create RFQ'" (pressed)="startSupplierRfq()" /></div>
          @if (supplierRfqDraft) { <form class="supplier-form" (ngSubmit)="saveSupplierRfq()"><label>{{ "customerPortal.rfqNumber" | hhTranslate: "RFQ number" }}<input name="rfqNumber" [(ngModel)]="supplierRfqDraft.rfqNumber" required /></label><label>{{ "customerPortal.materialSku" | hhTranslate: "Material SKU" }}<input name="rfqMaterialSku" [(ngModel)]="supplierRfqDraft.materialSku" required /></label><label>{{ "customerPortal.forecastQuantity" | hhTranslate: "Quantity" }}<input name="rfqQuantity" type="number" min="0.001" [(ngModel)]="supplierRfqDraft.quantity" required /></label><label>{{ "customerPortal.forecastUom" | hhTranslate: "UOM" }}<input name="rfqUom" [(ngModel)]="supplierRfqDraft.uom" required /></label><div class="receipt-actions"><hh-action-button kind="primary" icon="save" type="submit" [label]="'common.save' | hhTranslate: 'Save'" [disabled]="supplierRfqBusy" /></div></form> }
          @if (supplierRfqError) { <p class="error">{{ supplierRfqError }}</p> }
<op-list-pager [list]="rfqList" [label]="'customerPortal.supplierRfqs' | hhTranslate: 'Supplier RFQs'" [placeholder]="'operator.list.searchRfqs' | hhTranslate: 'RFQ number or material SKU'" />@if (!rfqList.items().length) { @if (rfqList.loaded() && !rfqList.loading()) { <p class="empty">{{ "customerPortal.noSupplierRfqs" | hhTranslate: "No supplier RFQs." }}</p> } } @else { <ul class="list">@for (rfq of rfqList.items(); track rfq.id) { <li><strong>{{ rfq.rfqNumber }}</strong> — {{ rfq.materialSku }} · {{ rfq.quantity }} {{ rfq.uom }} <span class="status">{{ quotationStatusLabel(rfq.status) }}</span> <hh-action-button opRequires="manufacturing.procurement.manage" kind="secondary" icon="add" [label]="'customerPortal.addQuotation' | hhTranslate: 'quotation'" (pressed)="startSupplierQuotation(rfq.id)" /> <hh-action-button kind="secondary" icon="visibility" [label]="'customerPortal.viewQuotations' | hhTranslate: 'View quotations'" (pressed)="loadQuotations(rfq.id)" /></li> }</ul> }
          @if (supplierQuotationDraft) { <form class="supplier-form" (ngSubmit)="saveSupplierQuotation()"><label for="quotationSupplier">{{ "customerPortal.supplier" | hhTranslate: "Supplier" }}<op-entity-picker inputId="quotationSupplier" name="quotationSupplier" [(ngModel)]="supplierQuotationDraft.supplierId" required [search]="supplierSearch" [displayWith]="supplierLabel" [placeholder]="'customerPortal.selectSupplier' | hhTranslate: 'Select supplier'" /></label><label>{{ "customerPortal.unitPrice" | hhTranslate: "Unit price" }}<input name="quotationPrice" type="number" min="0" [(ngModel)]="supplierQuotationDraft.unitPrice" required /></label><label>{{ "customerPortal.leadTimeDays" | hhTranslate: "Lead time (days)" }}<input name="quotationLeadTime" type="number" min="0" [(ngModel)]="supplierQuotationDraft.leadTimeDays" required /></label><div class="receipt-actions"><hh-action-button kind="primary" icon="save" type="submit" [label]="'common.save' | hhTranslate: 'Save'" [disabled]="supplierQuotationBusy" /></div></form> }
          @if (quotationRfqId) { <div class="quotation-list"><h3>{{ "customerPortal.quotationHistory" | hhTranslate: "Quotation history" }}</h3>@if (!quotations.length) { <p class="empty">{{ "customerPortal.noQuotations" | hhTranslate: "No quotations." }}</p> } @else { @for (quotation of quotations; track quotation.id) { <div class="quotation-row"><strong>{{ supplierName(quotation.supplierId) }}</strong><span>{{ quotation.unitPrice | currency: quotation.currency }} · {{ quotation.leadTimeDays }}d</span><span class="status">{{ quotationStatusLabel(quotation.status) }}</span>@if (quotation.status === 'Submitted') { <hh-action-button opRequires="manufacturing.procurement.manage" kind="primary" icon="check" [label]="'customerPortal.selectQuotation' | hhTranslate: 'Select'" [disabled]="supplierQuotationBusy" (pressed)="setQuotationStatus(quotation, 'Selected')" /><hh-action-button opRequires="manufacturing.procurement.manage" kind="secondary" icon="close" [label]="'customerPortal.rejectQuotation' | hhTranslate: 'Reject'" [disabled]="supplierQuotationBusy" (pressed)="setQuotationStatus(quotation, 'Rejected')" /> } </div> } }</div> }
        </section>
        </ng-template></hh-tab-panel>
        <hh-tab-panel tab="purchase-orders" [for]="tabs"><ng-template hhTabPanelContent>
        @if (loadErrors['purchase-orders']) { <hh-state kind="error" [message]="loadErrors['purchase-orders']" /> }
        <section class="section" id="purchase-orders">
          <h2>{{ "customerPortal.purchaseOrders" | hhTranslate: "Purchase orders" }}</h2>
          <op-list-pager [list]="purchaseOrderList" [label]="'customerPortal.purchaseOrderSearch' | hhTranslate: 'Search purchase orders'" [placeholder]="'customerPortal.purchaseOrderSearchPlaceholder' | hhTranslate: 'Order number, supplier code or name'" />
          <div class="po-toolbar">
            <div class="field-label">
              {{ "customerPortal.purchaseOrderStatusFilter" | hhTranslate: "Filter by status" }}
              <hh-select
                name="purchaseOrderStatusFilter"
                id="purchase-order-status-filter"
                appearance="compact"
                label="customerPortal.purchaseOrderStatusFilter"
                [options]="purchaseOrderStatusOptions"
                [ngModel]="purchaseOrderStatusFilter"
                (ngModelChange)="onPurchaseOrderStatusChange($event)"
              />
            </div>
          </div>
          @if (purchaseOrderError && !conflict) { <p class="error" role="alert">{{ purchaseOrderError }}</p> }
          @if (!purchaseOrderList.items().length) {
            @if (purchaseOrderList.loaded() && !purchaseOrderList.loading()) {
              @if (purchaseOrderStatusFilter || purchaseOrderList.query().search) {
                <p class="empty">{{ "customerPortal.noPurchaseOrdersMatch" | hhTranslate: "No purchase orders match the current filters." }}</p>
              } @else {
                <p class="empty">{{ "customerPortal.noPurchaseOrders" | hhTranslate: "No purchase orders." }}</p>
              }
            }
          } @else {
            <div class="cards">
              @for (po of purchaseOrderList.items(); track po.id) {
                <article class="card">
                  <header>
                    <strong>{{ po.orderNumber }}</strong>
                    <span class="status">{{ purchaseOrderStatusLabel(po.status) }}</span>
                  </header>
                  <hh-workflow-stepper
                    class="entity-workflow"
                    [attr.data-testid]="'purchase-order-workflow-' + po.id"
                    [ariaLabel]="'customerPortal.workflowPurchaseOrder' | hhTranslate: 'Purchase order lifecycle'"
                    [steps]="purchaseOrderWorkflowSteps(po.status)"
                  />
                  <app-entity-status-history-panel
                    [entityId]="po.id"
                    [loadHistory]="loadPurchaseOrderStatusHistory"
                    [statusLabel]="purchaseOrderStatusLabelFn"
                  />
                  <app-entity-cross-workflow-panel
                    entityType="purchase-order"
                    [entityId]="po.id"
                    [loadTrace]="loadCrossEntityWorkflow"
                  />
                  <p>
                    {{
                      "customerPortal.procurementSupplierLine"
                        | hhTranslate
                          : "Supplier {{code}} · {{name}} · {{date}}"
                          : {
                              code: po.supplierCode,
                              name: po.supplierName || "",
                              date: (po.orderedAt | date: "mediumDate") ?? "",
                            }
                    }}
                  </p>
                  <ul>
                    @for (line of po.lines; track line.id) {
                      <li>
                        {{ line.materialSku }} ×
                        {{ line.orderedQuantity | number: "1.0-2" }}
                        {{ line.uom }} @
                        {{ line.unitPrice | currency: po.currency }}
                        <span class="received">({{ line.receivedQuantity | number: "1.0-2" }} {{ "customerPortal.received" | hhTranslate: "received" }})</span>
                        <hh-action-button opRequires="manufacturing.procurement.manage"
                          kind="secondary"
                          icon="move_to_inbox"
                          [label]="'customerPortal.receiveInbound' | hhTranslate: 'Receive'"
                          (pressed)="startReceiving(po.id, line)"
                          [disabled]="(po.status !== 'Approved' && po.status !== 'PartiallyReceived') || line.receivedQuantity >= line.orderedQuantity"
                        />
                      </li>
                    }
                  </ul>
                  <div class="po-actions">
                    @if (po.status === 'Draft') { <hh-action-button opRequires="manufacturing.procurement.approve" kind="primary" icon="task_alt" [label]="'customerPortal.approvePurchaseOrder' | hhTranslate: 'Approve'" [disabled]="purchaseOrderBusy" (pressed)="updatePurchaseOrderStatus(po, 'Approved')" /> }
                    @if (po.status === 'Draft' || po.status === 'Approved') { <hh-action-button opRequires="manufacturing.procurement.approve" kind="secondary" icon="cancel" [label]="'customerPortal.cancelPurchaseOrder' | hhTranslate: 'Cancel order'" [disabled]="purchaseOrderBusy" (pressed)="updatePurchaseOrderStatus(po, 'Cancelled')" /> }
                  </div>
                </article>
              }
            </div>
          }
        </section>
        @if (receiving) {
          <section class="section receipt-panel">
            <h2>{{ "customerPortal.receiveInbound" | hhTranslate: "Receive inbound lot" }}</h2>
            <p class="meta">
              {{ receiving.materialSku }} · {{ receiving.uom }} ·
              {{ "customerPortal.receiptQuantityLimit" | hhTranslate: "Ordered {{quantity}}" : { quantity: (receiving.orderedQuantity | number: "1.0-2") ?? "" } }}
            </p>
            <form class="receipt-form" (ngSubmit)="receiveInbound()">
              <label>{{ "customerPortal.receiptNumber" | hhTranslate: "Receipt number" }}<input name="receiptNumber" [(ngModel)]="receiptDraft.receiptNumber" required /></label>
              <label>{{ "customerPortal.supplierLotCode" | hhTranslate: "Supplier lot" }}<input name="supplierLotCode" [(ngModel)]="receiptDraft.supplierLotCode" required /></label>
              <label for="facilityId">{{ "customerPortal.facility" | hhTranslate: "Facility" }}
                <hh-select id="facilityId" name="facilityId" [(ngModel)]="receiptDraft.facilityId" required>
                  <option value="">{{ "customerPortal.selectFacility" | hhTranslate: "Select facility" }}</option>
                  @for (facility of facilities; track facility.id) { <option [value]="facility.code">{{ facility.code }} · {{ facility.name }}</option> }
                </hh-select>
              </label>
              <label>{{ "customerPortal.receiptQuantity" | hhTranslate: "Quantity" }}<input name="quantity" type="number" min="0.001" step="0.001" [(ngModel)]="receiptDraft.quantity" required /></label>
              <label>{{ "customerPortal.expiryDate" | hhTranslate: "Expiry date" }}<input name="expiryDate" type="date" [(ngModel)]="receiptDraft.expiryDate" /></label>
              <label>{{ "customerPortal.traceabilityLotCode" | hhTranslate: "Internal traceability lot" }}<input name="traceabilityLotCode" [(ngModel)]="receiptDraft.traceabilityLotCode" /></label>
              <label>{{ "customerPortal.originCountryCode" | hhTranslate: "Origin country (ISO-2)" }}<input name="originCountryCode" maxlength="2" [(ngModel)]="receiptDraft.originCountryCode" /></label>
              <label>{{ "customerPortal.deliveryNoteNumber" | hhTranslate: "Delivery note" }}<input name="deliveryNoteNumber" [(ngModel)]="receiptDraft.deliveryNoteNumber" /></label>
              <label>{{ "customerPortal.coaReference" | hhTranslate: "Certificate of analysis reference" }}<input name="certificateOfAnalysisReference" [(ngModel)]="receiptDraft.certificateOfAnalysisReference" /></label>
              <div class="receipt-actions">
                <hh-action-button kind="primary" icon="move_to_inbox" type="submit" [label]="'customerPortal.postReceipt' | hhTranslate: 'Post receipt'" [disabled]="receivingBusy" />
                <hh-action-button opRequires="manufacturing.procurement.manage" kind="secondary" icon="playlist_add_check" type="button" [label]="'customerPortal.postBatchReceipt' | hhTranslate: 'Post batch receipt'" [disabled]="receivingBusy" (pressed)="receiveInboundBatch()" />
                <hh-action-button kind="secondary" icon="close" type="button" [label]="'common.cancel' | hhTranslate: 'Cancel'" [disabled]="receivingBusy" (pressed)="cancelReceiving()" />
              </div>
            </form>
            @if (receiptError) { <p class="error">{{ receiptError }}</p> }
          </section>
        }
        <section class="section create-po-panel">
          <h2>{{ "customerPortal.createPurchaseOrder" | hhTranslate: "Create purchase order" }}</h2>
          <form class="receipt-form" (ngSubmit)="createPurchaseOrder()">
            <label for="supplierId">{{ "customerPortal.supplier" | hhTranslate: "Supplier" }}
              <op-entity-picker inputId="supplierId" name="supplierId" [(ngModel)]="purchaseOrderDraft.supplierId" required
                [search]="supplierSearch" [displayWith]="supplierLabel"
                [placeholder]="'customerPortal.selectSupplier' | hhTranslate: 'Select supplier'" />
            </label>
            <label>{{ "customerPortal.orderNumber" | hhTranslate: "Order number" }}<input name="orderNumber" [(ngModel)]="purchaseOrderDraft.orderNumber" required /></label>
            <label>{{ "customerPortal.expectedAt" | hhTranslate: "Expected delivery" }}<input name="expectedAt" type="date" [(ngModel)]="purchaseOrderDraft.expectedAt" /></label>
            <label>{{ "customerPortal.currency" | hhTranslate: "Currency" }}<input name="currency" [(ngModel)]="purchaseOrderDraft.currency" required /></label>
            <div class="line-editor wide">
              <div class="line-editor-heading"><strong>{{ "customerPortal.purchaseOrderLines" | hhTranslate: "Purchase order lines" }}</strong><hh-action-button kind="secondary" icon="add" [label]="'customerPortal.addLine' | hhTranslate: 'Add line'" (pressed)="addPurchaseOrderLine()" /></div>
              @for (line of purchaseOrderLines; track $index; let index = $index) {
                <div class="line-row">
                  <input [name]="'materialSku' + index" [placeholder]="'customerPortal.materialSku' | hhTranslate: 'Material SKU'" [(ngModel)]="line.materialSku" required />
                  <input [name]="'orderedQuantity' + index" type="number" min="0.001" step="0.001" [placeholder]="'customerPortal.orderedQuantity' | hhTranslate: 'Quantity'" [(ngModel)]="line.orderedQuantity" required />
                  <input [name]="'uom' + index" [placeholder]="'customerPortal.uom' | hhTranslate: 'UOM'" [(ngModel)]="line.uom" required />
                  <input [name]="'unitPrice' + index" type="number" min="0" step="0.01" [placeholder]="'customerPortal.unitPrice' | hhTranslate: 'Unit price'" [(ngModel)]="line.unitPrice" required />
                  @if (purchaseOrderLines.length > 1) { <hh-action-button kind="danger" mode="icon-only" icon="close" [label]="'customerPortal.removeLine' | hhTranslate: 'Remove line'" (pressed)="removePurchaseOrderLine(index)" /> }
                </div>
              }
            </div>
            <div class="receipt-actions"><hh-action-button kind="primary" icon="add_shopping_cart" type="submit" [label]="'customerPortal.createPurchaseOrder' | hhTranslate: 'Create purchase order'" [disabled]="purchaseOrderBusy" /></div>
          </form>
        </section>

        </ng-template></hh-tab-panel>
        <hh-tab-panel tab="inbound-receipts" [for]="tabs"><ng-template hhTabPanelContent>
        @if (tabs.isLoading('inbound-receipts')) { <hh-state kind="loading" [message]="'customerPortal.loadingProcurement' | hhTranslate: 'Loading procurement data…'" /> }
        @else if (loadErrors['inbound-receipts']) { <hh-state kind="error" [message]="loadErrors['inbound-receipts']" /> }
        @else {
        <section class="section" id="inbound-receipts">
          <h2>{{ "customerPortal.inboundReceiptHistory" | hhTranslate: "Inbound receipt history" }}</h2>
          @if (!receipts.length) {
            <p class="empty">{{ "customerPortal.noInboundReceipts" | hhTranslate: "No inbound receipts." }}</p>
          } @else {
            <div class="receipt-history">
              @for (receipt of receipts; track receipt.id) {
                <article class="receipt-history-row">
                  <strong>{{ receipt.receiptNumber }}</strong>
                  <span>{{ receipt.supplierLotCode }} · {{ receipt.quantity | number: "1.0-2" }} {{ receipt.uom }}</span>
                  <span>{{ receipt.facilityId }} · {{ receipt.receivedAt | date: "medium" }}</span>
                  <span class="status">{{ receiptDispositionLabel(receipt.disposition) }}</span>
                </article>
              }
            </div>
          }
        </section>
        }
        </ng-template></hh-tab-panel>
    </hh-page-layout>
  `,
  styles: [
    `
      :host {
        font-family: var(--font-sans);
      }
      .procurement-nav {
        position: relative;
      }
      .section {
        margin-bottom: var(--space-xl);
      }
      h2 {
        font-size: var(--font-size-section);
        font-weight: var(--font-weight-semibold);
        margin: 0 0 var(--space-md);
      }
      .list {
        list-style: none;
        padding: 0;
        margin: 0;
        display: grid;
        gap: var(--space-sm);
        font-size: var(--font-size-body);
      }
      .inactive {
        margin-left: var(--space-sm);
        font-size: var(--font-size-caption);
        color: var(--text-secondary);
      }
      .cards {
        display: grid;
        gap: var(--space-md);
      }
      .card {
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-card);
        padding: var(--space-md);
      }
      .card.shortage {
        border-left: 4px solid var(--color-danger);
      }
      header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: var(--space-sm);
      }
      .status {
        font-size: var(--font-size-caption);
        color: var(--text-secondary);
        text-transform: uppercase;
      }
      ul {
        margin: var(--space-sm) 0 0;
        padding-left: var(--space-lg);
        font-size: var(--font-size-body);
      }
      li { display:flex; align-items:center; gap:var(--space-xs); flex-wrap:wrap; line-height:var(--line-height-relaxed); }
      .empty {
        color: var(--text-secondary);
        font-size: var(--font-size-body);
      }
      .section-heading { display:flex; align-items:center; justify-content:space-between; gap:var(--space-md); }
      .supplier-form { display:grid; grid-template-columns:repeat(auto-fit,minmax(180px,1fr)); gap:var(--space-md); margin-bottom:var(--space-md); padding:var(--space-md); border:1px solid var(--border-subtle); border-radius:var(--radius-card); background:var(--surface-muted); }
      .checkbox { display:flex; align-items:center; gap:var(--space-xs); }
      .receipt-panel { border: 1px solid var(--border-subtle); border-radius: var(--radius-card); padding: var(--space-md); }
      .meta { color: var(--text-secondary); }
      .receipt-form { display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: var(--space-md); align-items: end; }
      label, .field-label { display: grid; gap: var(--space-xs); font-size: var(--font-size-caption); color: var(--text-secondary); }
      input, select { min-height: var(--control-height); padding: 0 var(--space-sm); border: 1px solid var(--border-subtle); border-radius: var(--radius-control); background: var(--surface-raised); color: var(--text-primary); font: inherit; }
      .po-toolbar { display: grid; grid-template-columns: minmax(180px, 320px); gap: var(--space-md); align-items: end; margin-bottom: var(--space-md); padding: var(--space-md); background: var(--surface-muted); border: 1px solid var(--border-subtle); border-radius: var(--radius-card); }
      .toolbar-count { color: var(--text-secondary); font-size: var(--font-size-caption); white-space: nowrap; padding-bottom: var(--space-sm); }
      .receipt-actions { display: flex; gap: var(--space-sm); align-items: center; }
      .wide { grid-column: 1 / -1; }
      .line-editor { display: grid; gap: var(--space-sm); }
      .line-editor-heading { display: flex; align-items: center; justify-content: space-between; gap: var(--space-sm); }
      .line-row { display: grid; grid-template-columns: 2fr 1fr 1fr 1fr auto; gap: var(--space-sm); align-items: center; }
      .received { color: var(--text-secondary); font-size: var(--font-size-caption); }
      .po-actions { display: flex; flex-wrap: wrap; gap: var(--space-sm); margin-top: var(--space-sm); }
      .error { color: var(--color-danger); }
      .workflow-reference {
        margin-bottom: var(--space-lg);
        padding: var(--space-md);
        border: 1px solid var(--border-subtle);
        border-radius: var(--radius-md);
        background: var(--surface-subtle);
      }
      .workflow-reference__title {
        margin: 0 0 var(--space-sm);
        font-size: var(--font-size-caption);
        font-weight: var(--font-weight-semibold);
        color: var(--text-secondary);
      }
      .entity-workflow {
        margin: var(--space-sm) 0;
        overflow-x: auto;
      }
      .quotation-list { display: grid; gap: var(--space-sm); margin-top: var(--space-md); }
      .quotation-row { display: flex; gap: var(--space-md); align-items: center; flex-wrap: wrap; padding: var(--space-sm); border: 1px solid var(--border-subtle); border-radius: var(--radius-control); }
      .receipt-history { display:grid; gap:var(--space-sm); }
      .receipt-history-row { display:grid; grid-template-columns:repeat(4,minmax(0,1fr)); gap:var(--space-sm); align-items:center; padding:var(--space-sm); border:1px solid var(--border-subtle); border-radius:var(--radius-control); }
      @media (max-width: 700px) { .receipt-history-row { grid-template-columns:1fr; } }
      @media (max-width: 700px) { .line-row { grid-template-columns: 1fr 1fr; } .wide { grid-column: auto; } .po-toolbar { grid-template-columns: 1fr; } .toolbar-count { padding-bottom: 0; } }
    `,
  ],
})
export class ProcurementPageComponent implements OnInit {
  private readonly confirmService = inject(OperatorConfirmService);
  private readonly manufacturingApi = inject(ManufacturingApiService);
  private readonly tenantContext = inject(TenantContextService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly errors = inject(ApiErrorMessageService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);

  /** Error of the last load of each tab, shown in that tab's body. */
  loadErrors: Partial<Record<ProcurementTab, string>> = {};
  /** Names of quotation suppliers (legacy list); the PO and quotation pickers search the server instead. */
  suppliers: HisHopeSupplierDto[] = [];
  /** Supplier pickers (purchase order, quotation): `q` over code, name and legal name, first 20 matches. */
  readonly supplierSearch: EntityPickerSearch<HisHopeSupplierDto> = (request) => this.manufacturingApi.getSuppliersPage(request);
  readonly supplierLabel = supplierPickerLabel;
  /** Plan 2.5: suppliers, RFQs, materials and purchase orders come a page at a time from the API, searched there (`q`). */
  readonly supplierList = new ServerPagedList<OperatorSupplierDto>((request) => this.manufacturingApi.getSuppliersPage(request), { destroyRef: this.destroyRef, errorMessage: (error) => this.errors.message(error, "customerPortal.procurementLoadFailed") });
  readonly rfqList = new ServerPagedList<HisHopeSupplierRfqDto>((request) => this.manufacturingApi.getSupplierRfqsPage(request), { destroyRef: this.destroyRef, errorMessage: (error) => this.errors.message(error, "customerPortal.procurementLoadFailed") });
  readonly materialList = new ServerPagedList<OperatorMaterialDto>((request) => this.manufacturingApi.getMaterialsPage(request), { destroyRef: this.destroyRef, errorMessage: (error) => this.errors.message(error, "customerPortal.procurementLoadFailed") });
  /** Plan 2.4: the print reads the same filtered purchase orders (all pages) as the table. */
  readonly purchaseOrderPrintSource = (request: ManufacturingPageRequest) => this.manufacturingApi.getPurchaseOrdersPage(request, { status: this.purchaseOrderStatusFilter || undefined });
  readonly purchaseOrderList = new ServerPagedList<HisHopePurchaseOrderDto>((request) => this.manufacturingApi.getPurchaseOrdersPage(request, { status: this.purchaseOrderStatusFilter || undefined }), { destroyRef: this.destroyRef, errorMessage: (error) => this.errors.message(error, "customerPortal.procurementLoadFailed") });
  /** The last write hit a supplier or purchase order someone else changed (409 concurrency_conflict). */
  conflict = false;
  supplierDraft: { id?: string; source?: HisHopeSupplierDto; code: string; name: string; legalName: string; taxIdentificationNumber: string; contactName: string; contactEmail: string; contactPhone: string; countryCode: string; address: string; riskLevel: string; active: boolean; gln: string } | null = null;
  supplierBusy = false;
  supplierError = "";
  selectedSupplier: HisHopeSupplierDto | null = null;
  certificates: HisHopeSupplierCertificateDto[] = [];
  materialApprovals: HisHopeSupplierMaterialApprovalDto[] = [];
  governanceBusy = false;
  certificateDraft = { certificateType: "", certificateNumber: "", issuer: "", expiresAt: "" };
  materialApprovalDraft = { materialSku: "", approvedUom: "kg" };
  facilities: OperatorFacilityDto[] = [];
  facilityDraft: { code: string; name: string; gln: string } | null = null;
  facilityBusy = false;
  facilityError = "";
  uoms: OperatorUomDto[] = [];
  /** Reference lists for the UOM and supplier forms, fetched the first time a form needs them. */
  uneceUnits: ReferenceCodeDto[] = [];
  countries: ReferenceCodeDto[] = [];
  supplierRfqDraft: { rfqNumber: string; materialSku: string; quantity: number; uom: string } | null = null;
  supplierRfqBusy = false;
  supplierRfqError = "";
  supplierQuotationDraft: { rfqId: string; supplierId: string; unitPrice: number; leadTimeDays: number } | null = null;
  supplierQuotationBusy = false;
  quotationRfqId: string | null = null;
  quotations: HisHopeSupplierQuotationDto[] = [];
  uomDraft: { code: string; name: string; dimension: string; uneceCode: string } | null = null;
  materialDraft: { sku: string; name: string; baseUomCode: string; gtin: string; hsCode: string } | null = null;
  masterDataBusy = false;
  masterDataError = "";
  purchaseOrderStatusFilter = "";
  readonly purchaseOrderStatuses = ["Draft", "Approved", "PartiallyReceived", "Received", "Cancelled"];
  get purchaseOrderStatusOptions(): HisHopeSelectOption<string>[] {
    return [
      { value: "", label: this.i18n.t("customerPortal.allStatuses", "All statuses") },
      ...this.purchaseOrderStatuses.map((status) => ({ value: status, label: this.purchaseOrderStatusLabel(status) })),
    ];
  }
  receipts: HisHopeInboundReceiptDto[] = [];
  materialRequirements: HisHopeManufacturingMaterialRequirementDto[] = [];
  tenantLabel: string | null = null;
  receiving: { purchaseOrderId: string; purchaseOrderLineId: string; materialSku: string; uom: string; orderedQuantity: number } | null = null;
  receivingBusy = false;
  receiptError = "";
  receiptDraft = { receiptNumber: "", supplierLotCode: "", facilityId: "default", quantity: 0, expiryDate: "", traceabilityLotCode: "", originCountryCode: "", deliveryNoteNumber: "", certificateOfAnalysisReference: "" };
  purchaseOrderBusy = false;
  purchaseOrderError = "";
  purchaseOrderDraft = { supplierId: "", orderNumber: "", expectedAt: "", currency: "VND" };
  purchaseOrderLines = [{ materialSku: "", orderedQuantity: 0, uom: "kg", unitPrice: 0 }];

  /**
   * Each tab loads on first view (`?tab=` deep-links one): requirements, facilities, materials (+ UOMs
   * for the material form), suppliers, RFQs (+ supplier names for the quotation history), purchase
   * orders (+ facilities for the receiving form) and inbound receipts. A tenant switch reloads only the active tab.
   */
  readonly tabs = hisHopeLazyTabs<ProcurementTab>({
    tabs: ["requirements", "facilities", "master-data", "suppliers", "rfqs", "purchase-orders", "inbound-receipts"],
    resetOn: this.tenantContext.activeTenantKey$,
    loaders: {
      requirements: () => this.loadTab("requirements", this.manufacturingApi.getMaterialRequirements().pipe(tap((requirements) => this.materialRequirements = (requirements ?? []).filter((item) => item.shortageQuantity > 0)))),
      facilities: () => this.loadTab("facilities", this.loadFacilities()),
      "master-data": () => { this.materialList.load(); return this.loadTab("master-data", this.manufacturingApi.getUoms().pipe(tap((items) => this.uoms = items ?? []))); },
      suppliers: () => this.supplierList.load(),
      rfqs: () => { this.rfqList.load(); this.loadSupplierOptions(); },
      "purchase-orders": () => { this.purchaseOrderList.load(); return this.loadTab("purchase-orders", this.loadFacilities()); },
      "inbound-receipts": () => this.loadTab("inbound-receipts", this.manufacturingApi.getInboundReceipts().pipe(tap((receipts) => this.receipts = receipts ?? []))),
    },
  });

  /** Status filter runs on the server like the search: back to page 1. */
  onPurchaseOrderStatusChange(status: string): void {
    this.purchaseOrderStatusFilter = status ?? "";
    this.purchaseOrderList.reset();
  }

  /** Re-fetches suppliers and purchase orders so the user sees the version someone else saved, then acts again. */
  reloadAfterConflict(): void {
    this.conflict = false;
    this.supplierError = "";
    this.purchaseOrderError = "";
    this.supplierList.load();
    this.purchaseOrderList.load();
  }

  startUom(): void { this.masterDataError = ""; this.loadReferenceCodes("unece"); this.uomDraft = { code: "", name: "", dimension: "mass", uneceCode: "" }; }
  startMaterial(): void { this.masterDataError = ""; this.materialDraft = { sku: "", name: "", baseUomCode: this.uoms[0]?.code ?? "", gtin: "", hsCode: "" }; }
  /** Client-side code checks; the API validates again on save. Empty values are valid. */
  gtinInvalid(value: string | null | undefined): boolean { return !!normalizeGs1(value) && !isValidGtin(value); }
  glnInvalid(value: string | null | undefined): boolean { return !!normalizeGs1(value) && !isValidGln(value); }
  hsCodeInvalid(value: string | null | undefined): boolean { return !!(value ?? "").trim() && normalizeHsCode(value) === null; }
  /** Vietnamese suppliers need an MST: 10 digits, or 10-3 for a branch. */
  taxCodeInvalid(draft: { taxIdentificationNumber: string; countryCode: string }): boolean { const tax = draft.taxIdentificationNumber.trim(); return !!tax && draft.countryCode.trim().toUpperCase() === "VN" && !/^\d{10}(-\d{3})?$/.test(tax); }
  hasCountry(code: string): boolean { return this.countries.some((country) => country.code === code); }
  private loadReferenceCodes(list: "unece" | "countries"): void {
    if ((list === "unece" ? this.uneceUnits : this.countries).length) return;
    const request = list === "unece" ? this.manufacturingApi.getUneceUnits() : this.manufacturingApi.getCountries();
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (codes) => { if (list === "unece") this.uneceUnits = codes ?? []; else this.countries = codes ?? []; this.cdr.markForCheck(); }, error: (error) => { this.masterDataError = this.errors.message(error, "customerPortal.procurementLoadFailed"); this.cdr.markForCheck(); } });
  }
  saveUom(): void { const draft = this.uomDraft; if (!draft?.code.trim() || !draft.name.trim() || !draft.dimension.trim()) { this.masterDataError = this.i18n.t("customerPortal.masterDataFormInvalid", "Required master data fields are missing."); return; } this.masterDataBusy = true; this.manufacturingApi.createUom({ code: draft.code.trim(), name: draft.name.trim(), dimension: draft.dimension.trim(), uneceCode: draft.uneceCode || undefined }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => { this.uomDraft = null; this.masterDataBusy = false; this.tabs.reload("master-data"); this.cdr.markForCheck(); }, error: (error) => { this.masterDataError = this.errors.message(error, "customerPortal.masterDataSaveFailed"); this.masterDataBusy = false; this.cdr.markForCheck(); } }); }
  saveMaterial(): void { const tenantKey = this.tenantContext.getActiveTenantKey(); const draft = this.materialDraft; if (!tenantKey || !draft?.sku.trim() || !draft.name.trim() || !draft.baseUomCode) { this.masterDataError = this.i18n.t("customerPortal.masterDataFormInvalid", "Required master data fields are missing."); return; } if (this.gtinInvalid(draft.gtin) || this.hsCodeInvalid(draft.hsCode)) { this.masterDataError = this.i18n.t("operator.codes.formInvalid", "Fix the highlighted codes before saving."); return; } this.masterDataBusy = true; this.manufacturingApi.createMaterial({ sku: draft.sku.trim(), name: draft.name.trim(), baseUomCode: draft.baseUomCode, materialType: "RawMaterial", gtin: codeForCreate(draft.gtin), hsCode: codeForCreate(draft.hsCode) }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => { this.materialDraft = null; this.masterDataBusy = false; this.materialList.load(); this.cdr.markForCheck(); }, error: (error) => { this.masterDataError = this.errors.message(error, "customerPortal.masterDataSaveFailed"); this.masterDataBusy = false; this.cdr.markForCheck(); } }); }

  startFacility(): void { this.facilityError = ""; this.facilityDraft = { code: "", name: "", gln: "" }; }
  saveFacility(): void {
    const tenantKey = this.tenantContext.getActiveTenantKey();
    const draft = this.facilityDraft;
    if (!tenantKey || !draft || !draft.code.trim() || !draft.name.trim()) { this.facilityError = this.i18n.t("customerPortal.facilityFormInvalid", "Facility code and name are required."); return; }
    if (this.glnInvalid(draft.gln)) { this.facilityError = this.i18n.t("operator.codes.formInvalid", "Fix the highlighted codes before saving."); return; }
    this.facilityBusy = true; this.facilityError = "";
    this.manufacturingApi.createFacility({ code: draft.code.trim(), name: draft.name.trim(), active: true, gln: codeForCreate(draft.gln) }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => { this.facilityDraft = null; this.facilityBusy = false; this.tabs.reload("facilities"); this.tabs.reload("purchase-orders"); this.cdr.markForCheck(); }, error: (error) => { this.facilityError = this.errors.message(error, "customerPortal.facilitySaveFailed"); this.facilityBusy = false; this.cdr.markForCheck(); } });
  }

  startSupplier(): void { this.supplierError = ""; this.loadReferenceCodes("countries"); this.supplierDraft = { code: "", name: "", legalName: "", taxIdentificationNumber: "", contactName: "", contactEmail: "", contactPhone: "", countryCode: "VN", address: "", riskLevel: "Standard", active: true, gln: "" }; }
  startSupplierRfq(): void { this.supplierRfqError = ""; this.supplierRfqDraft = { rfqNumber: `RFQ-${Date.now()}`, materialSku: "", quantity: 0, uom: "kg" }; }
  saveSupplierRfq(): void { const tenantKey = this.tenantContext.getActiveTenantKey(); const draft = this.supplierRfqDraft; if (!tenantKey || !draft || !draft.rfqNumber.trim() || !draft.materialSku.trim() || draft.quantity <= 0 || !draft.uom.trim()) { this.supplierRfqError = this.i18n.t("customerPortal.rfqFormInvalid", "RFQ fields are required."); return; } this.supplierRfqBusy = true; this.manufacturingApi.createSupplierRfq({ rfqNumber: draft.rfqNumber.trim(), materialSku: draft.materialSku.trim(), quantity: draft.quantity, uom: draft.uom.trim() }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => { this.rfqList.load(); this.supplierRfqDraft = null; this.supplierRfqBusy = false; this.cdr.markForCheck(); }, error: error => { this.supplierRfqError = this.errors.message(error, "customerPortal.supplierRfqSaveFailed"); this.supplierRfqBusy = false; this.cdr.markForCheck(); } }); }
  startSupplierQuotation(rfqId: string): void { this.supplierQuotationDraft = { rfqId, supplierId: "", unitPrice: 0, leadTimeDays: 0 }; }
  loadQuotations(rfqId: string): void { this.quotationRfqId = rfqId; this.manufacturingApi.getSupplierQuotations(rfqId).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (items) => { this.quotations = items ?? []; this.cdr.markForCheck(); }, error: (error) => { this.supplierRfqError = this.errors.message(error, "customerPortal.supplierQuotationLoadFailed"); this.cdr.markForCheck(); } }); }
  setQuotationStatus(quotation: HisHopeSupplierQuotationDto, status: string): void { this.supplierQuotationBusy = true; this.manufacturingApi.updateSupplierQuotationStatus(quotation.id, status).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => { this.supplierQuotationBusy = false; if (this.quotationRfqId) this.loadQuotations(this.quotationRfqId); }, error: (error) => { this.supplierRfqError = this.errors.message(error, "customerPortal.supplierQuotationSaveFailed"); this.supplierQuotationBusy = false; this.cdr.markForCheck(); } }); }
  supplierName(id: string): string { return this.suppliers.find((item) => item.id === id)?.name ?? id; }
  saveSupplierQuotation(): void { const draft = this.supplierQuotationDraft; if (!draft?.supplierId || draft.unitPrice < 0 || draft.leadTimeDays < 0) return; this.supplierQuotationBusy = true; this.manufacturingApi.createSupplierQuotation(draft.rfqId, { supplierRfqId: draft.rfqId, supplierId: draft.supplierId, unitPrice: draft.unitPrice, currency: "VND", leadTimeDays: draft.leadTimeDays }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => { this.supplierQuotationDraft = null; this.supplierQuotationBusy = false; this.cdr.markForCheck(); }, error: error => { this.supplierRfqError = this.errors.message(error, "customerPortal.supplierQuotationSaveFailed"); this.supplierQuotationBusy = false; this.cdr.markForCheck(); } }); }
  editSupplier(supplier: OperatorSupplierDto): void { this.supplierError = ""; this.loadReferenceCodes("countries"); this.supplierDraft = { gln: supplier.gln ?? "", id: supplier.id, source: supplier, code: supplier.code, name: supplier.name, legalName: supplier.legalName || supplier.name, taxIdentificationNumber: supplier.taxIdentificationNumber ?? "", contactName: supplier.contactName ?? "", contactEmail: supplier.contactEmail ?? "", contactPhone: supplier.contactPhone ?? "", countryCode: supplier.countryCode ?? "", address: supplier.address ?? "", riskLevel: supplier.riskLevel || "Standard", active: supplier.active }; }
  saveSupplier(): void {
    const tenantKey = this.tenantContext.getActiveTenantKey();
    const draft = this.supplierDraft;
    if (!tenantKey || !draft || !draft.code.trim() || !draft.name.trim()) { this.supplierError = this.i18n.t("customerPortal.supplierFormInvalid", "Supplier code and name are required."); return; }
    if (this.taxCodeInvalid(draft) || this.glnInvalid(draft.gln)) { this.supplierError = this.i18n.t("operator.codes.formInvalid", "Fix the highlighted codes before saving."); return; }
    this.supplierBusy = true; this.supplierError = ""; this.conflict = false;
    const profile = { code: draft.code.trim(), name: draft.name.trim(), active: draft.active, legalName: draft.legalName.trim(), taxIdentificationNumber: draft.taxIdentificationNumber.trim(), contactName: draft.contactName.trim(), contactEmail: draft.contactEmail.trim(), contactPhone: draft.contactPhone.trim(), countryCode: draft.countryCode.trim(), address: draft.address.trim(), riskLevel: draft.riskLevel };
    // GLN: "" clears it on update; left out on create when empty.
    // If-Match with the version the edit form was opened from: a supplier someone else saved meanwhile is refused.
    const request = draft.id ? this.manufacturingApi.updateSupplier(draft.id, { ...profile, gln: codeForUpdate(draft.gln) }, draft.source) : this.manufacturingApi.createSupplier({ ...profile, gln: codeForCreate(draft.gln) });
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => { this.supplierDraft = null; this.supplierBusy = false; this.supplierList.load(); this.tabs.reload("rfqs"); this.cdr.markForCheck(); }, error: (error) => { this.conflict = isConcurrencyConflict(error); this.supplierError = this.errors.message(error, "customerPortal.supplierSaveFailed"); this.supplierBusy = false; this.cdr.markForCheck(); } });
  }
  async updateSupplierApproval(supplier: HisHopeSupplierDto, status: string): Promise<void> { if (!(await this.confirmService.confirmAction("supplierApproval"))) return; this.supplierBusy = true; this.supplierError = ""; this.conflict = false; this.manufacturingApi.updateSupplierApproval(supplier.id, status, undefined, supplier).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (updated) => { this.supplierBusy = false; this.supplierList.replace(updated); this.tabs.reload("rfqs"); this.cdr.markForCheck(); }, error: (error) => { this.conflict = isConcurrencyConflict(error); this.supplierError = this.errors.message(error, "customerPortal.supplierApprovalSaveFailed"); this.supplierBusy = false; this.cdr.markForCheck(); } }); }
  selectSupplierGovernance(supplier: HisHopeSupplierDto): void { this.selectedSupplier = supplier; this.governanceBusy = false; this.manufacturingApi.getSupplierCertificates(supplier.id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (items) => { this.certificates = items ?? []; this.cdr.markForCheck(); } }); this.manufacturingApi.getSupplierMaterialApprovals(supplier.id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (items) => { this.materialApprovals = items ?? []; this.cdr.markForCheck(); } }); }
  saveCertificate(): void { const supplier = this.selectedSupplier; const draft = this.certificateDraft; if (!supplier || !draft.certificateType.trim() || !draft.certificateNumber.trim() || !draft.issuer.trim() || !draft.expiresAt) return; this.governanceBusy = true; this.manufacturingApi.createSupplierCertificate(supplier.id, { certificateType: draft.certificateType.trim(), certificateNumber: draft.certificateNumber.trim(), issuer: draft.issuer.trim(), issuedAt: new Date().toISOString(), expiresAt: new Date(draft.expiresAt).toISOString() }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (item) => { this.certificates = [item, ...this.certificates]; this.governanceBusy = false; this.cdr.markForCheck(); }, error: (error) => { this.supplierError = this.errors.message(error, "customerPortal.supplierSaveFailed"); this.governanceBusy = false; this.cdr.markForCheck(); } }); }
  saveMaterialApproval(): void { const supplier = this.selectedSupplier; const draft = this.materialApprovalDraft; if (!supplier || !draft.materialSku.trim() || !draft.approvedUom.trim()) return; this.governanceBusy = true; this.manufacturingApi.createSupplierMaterialApproval(supplier.id, { materialSku: draft.materialSku.trim(), approvedUom: draft.approvedUom.trim(), effectiveFrom: new Date().toISOString() }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: (item) => { this.materialApprovals = [item, ...this.materialApprovals]; this.governanceBusy = false; this.cdr.markForCheck(); }, error: (error) => { this.supplierError = this.errors.message(error, "customerPortal.supplierSaveFailed"); this.governanceBusy = false; this.cdr.markForCheck(); } }); }

  get pageSubtitle(): string {
    this.i18n.locale();
    return this.i18n.t("customerPortal.tenantScope", "Tenant: {{tenant}}", {
      tenant:
        this.tenantLabel ??
        this.i18n.t("customerPortal.tenantUnknown", "—"),
    });
  }

  purchaseOrderStatusLabel(status: string): string {
    return portalEnumLabel(this.i18n, "purchaseOrderStatus", status);
  }

  readonly loadPurchaseOrderStatusHistory = (purchaseOrderId: string) =>
    this.manufacturingApi.getPurchaseOrderStatusHistory(purchaseOrderId);
  readonly purchaseOrderStatusLabelFn = (status: string) => this.purchaseOrderStatusLabel(status);
  readonly loadCrossEntityWorkflow = (entityType: string, entityId: string) =>
    this.manufacturingApi.getCrossEntityWorkflow(entityType, entityId);

  get referencePurchaseOrderWorkflowSteps(): HisHopeWorkflowStepRenderModel[] {
    this.i18n.locale();
    return buildManufacturingWorkflowSteps("purchase-order", (group, key) =>
      portalEnumLabel(this.i18n, group as "purchaseOrderStatus", key),
    ).map((step) => ({ ...step, state: "upcoming" as const }));
  }

  purchaseOrderWorkflowSteps(status: string): HisHopeWorkflowStepRenderModel[] {
    this.i18n.locale();
    return buildManufacturingWorkflowRenderModel("purchase-order", status, (group, key) =>
      portalEnumLabel(this.i18n, group as "purchaseOrderStatus", key),
    );
  }

  supplierApprovalStatusLabel(status: string): string { return portalEnumLabel(this.i18n, "supplierApprovalStatus", status); }
  quotationStatusLabel(status: string): string { return portalEnumLabel(this.i18n, "quotationStatus", status); }
  receiptDispositionLabel(disposition: string): string { return portalEnumLabel(this.i18n, "disposition", disposition); }

  addPurchaseOrderLine(): void { this.purchaseOrderLines = [...this.purchaseOrderLines, { materialSku: "", orderedQuantity: 0, uom: "kg", unitPrice: 0 }]; }
  removePurchaseOrderLine(index: number): void { if (this.purchaseOrderLines.length > 1) this.purchaseOrderLines = this.purchaseOrderLines.filter((_, candidate) => candidate !== index); }

  createPurchaseOrder(): void {
    const tenantKey = this.tenantContext.getActiveTenantKey();
    const draft = this.purchaseOrderDraft;
    if (!tenantKey || !draft.supplierId || !draft.orderNumber.trim() || !draft.currency.trim() || !this.purchaseOrderLines.length || this.purchaseOrderLines.some((line) => !line.materialSku.trim() || !line.uom.trim() || line.orderedQuantity <= 0 || line.unitPrice < 0)) {
      this.purchaseOrderError = this.i18n.t("customerPortal.purchaseOrderFormInvalid", "Tenant, supplier, order number, lines and valid quantities are required.");
      return;
    }
    this.purchaseOrderBusy = true;
    this.purchaseOrderError = "";
    this.manufacturingApi.createPurchaseOrder({
      supplierId: draft.supplierId,
      orderNumber: draft.orderNumber.trim(),
      currency: draft.currency.trim().toUpperCase(),
      status: "Draft",
      expectedAt: draft.expectedAt ? `${draft.expectedAt}T00:00:00Z` : undefined,
      lines: this.purchaseOrderLines.map((line) => ({ materialSku: line.materialSku.trim(), orderedQuantity: line.orderedQuantity, uom: line.uom.trim(), unitPrice: line.unitPrice })),
    }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { this.purchaseOrderBusy = false; this.purchaseOrderDraft = { ...draft, orderNumber: "", expectedAt: "" }; this.purchaseOrderLines = [{ materialSku: "", orderedQuantity: 0, uom: "kg", unitPrice: 0 }]; this.purchaseOrderList.load(); this.cdr.markForCheck(); },
      error: (error) => { this.purchaseOrderError = this.errors.message(error, "customerPortal.purchaseOrderSaveFailed"); this.purchaseOrderBusy = false; this.cdr.markForCheck(); },
    });
  }

  async updatePurchaseOrderStatus(order: HisHopePurchaseOrderDto, status: string): Promise<void> { if ((status === "Cancelled" || status === "Approved") && !(await this.confirmService.confirmAction(status === "Cancelled" ? "cancelPurchaseOrder" : "approvePurchaseOrder"))) return;
    this.purchaseOrderBusy = true;
    this.purchaseOrderError = "";
    this.conflict = false;
    this.manufacturingApi.updatePurchaseOrderStatus(order.id, status, "operator", order).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (updated) => { this.purchaseOrderList.replace(updated); this.purchaseOrderBusy = false; this.cdr.markForCheck(); },
      error: (error) => { this.conflict = isConcurrencyConflict(error); this.purchaseOrderError = this.errors.message(error, "customerPortal.purchaseOrderStatusFailed"); this.purchaseOrderBusy = false; this.cdr.markForCheck(); },
    });
  }

  startReceiving(purchaseOrderId: string, line: HisHopePurchaseOrderLineDto): void {
    this.receiving = { purchaseOrderId, purchaseOrderLineId: line.id, materialSku: line.materialSku, uom: line.uom, orderedQuantity: line.orderedQuantity - line.receivedQuantity };
    this.receiptDraft = { receiptNumber: "", supplierLotCode: "", facilityId: "default", quantity: Math.max(0, line.orderedQuantity - line.receivedQuantity), expiryDate: "", traceabilityLotCode: "", originCountryCode: "", deliveryNoteNumber: "", certificateOfAnalysisReference: "" };
    this.receiptError = "";
    this.cdr.markForCheck();
  }

  cancelReceiving(): void {
    if (this.receivingBusy) return;
    this.receiving = null;
    this.receiptError = "";
  }

  receiveInbound(): void {
    if (!this.receiving) return;
    if (!this.receiptDraft.receiptNumber.trim() || !this.receiptDraft.supplierLotCode.trim() || !this.receiptDraft.facilityId.trim() || this.receiptDraft.quantity <= 0 || this.receiptDraft.quantity > this.receiving.orderedQuantity) {
      this.receiptError = this.i18n.t("customerPortal.receiptFormInvalid", "Receipt number, supplier lot, facility and a valid quantity are required.");
      return;
    }
    this.receivingBusy = true;
    this.receiptError = "";
    this.manufacturingApi.receiveInboundLot(this.receiving.purchaseOrderId, {
      purchaseOrderId: this.receiving.purchaseOrderId,
      purchaseOrderLineId: this.receiving.purchaseOrderLineId,
      materialSku: this.receiving.materialSku,
      receiptNumber: this.receiptDraft.receiptNumber.trim(),
      supplierLotCode: this.receiptDraft.supplierLotCode.trim(),
      facilityId: this.receiptDraft.facilityId.trim(),
      quantity: this.receiptDraft.quantity,
      expiryDate: this.receiptDraft.expiryDate || undefined,
      traceabilityLotCode: this.receiptDraft.traceabilityLotCode.trim() || undefined,
      originCountryCode: this.receiptDraft.originCountryCode.trim() || undefined,
      deliveryNoteNumber: this.receiptDraft.deliveryNoteNumber.trim() || undefined,
      certificateOfAnalysisReference: this.receiptDraft.certificateOfAnalysisReference.trim() || undefined,
      acceptedQuantity: this.receiptDraft.quantity,
      rejectedQuantity: 0,
    }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => this.afterReceipt(),
      error: (error) => { this.receiptError = this.errors.message(error, "customerPortal.receiptSaveFailed"); this.receivingBusy = false; this.cdr.markForCheck(); },
    });
  }

  receiveInboundBatch(): void {
    if (!this.receiving) return;
    if (!this.receiptDraft.receiptNumber.trim() || !this.receiptDraft.supplierLotCode.trim() || !this.receiptDraft.facilityId.trim() || this.receiptDraft.quantity <= 0 || this.receiptDraft.quantity > this.receiving.orderedQuantity) { this.receiptError = this.i18n.t("customerPortal.receiptFormInvalid", "Receipt number, supplier lot, facility and a valid quantity are required."); return; }
    this.receivingBusy = true; this.receiptError = "";
    this.manufacturingApi.receiveInboundBatch(this.receiving.purchaseOrderId, [{ purchaseOrderId: this.receiving.purchaseOrderId, purchaseOrderLineId: this.receiving.purchaseOrderLineId, materialSku: this.receiving.materialSku, receiptNumber: this.receiptDraft.receiptNumber.trim(), supplierLotCode: this.receiptDraft.supplierLotCode.trim(), facilityId: this.receiptDraft.facilityId.trim(), quantity: this.receiptDraft.quantity, expiryDate: this.receiptDraft.expiryDate || undefined, traceabilityLotCode: this.receiptDraft.traceabilityLotCode.trim() || undefined, originCountryCode: this.receiptDraft.originCountryCode.trim() || undefined, deliveryNoteNumber: this.receiptDraft.deliveryNoteNumber.trim() || undefined, certificateOfAnalysisReference: this.receiptDraft.certificateOfAnalysisReference.trim() || undefined, acceptedQuantity: this.receiptDraft.quantity, rejectedQuantity: 0 }]).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: () => this.afterReceipt(), error: (error) => { this.receiptError = this.errors.message(error, "customerPortal.receiptSaveFailed"); this.receivingBusy = false; this.cdr.markForCheck(); } });
  }

  ngOnInit(): void {
    this.tenantContext.activeTenantLabel$
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((label) => {
        this.tenantLabel = label;
        this.cdr.markForCheck();
      });

    this.tabs.start();
  }

  /** One tab's requests: its load error is cleared first and kept for that tab's body on failure. */
  private loadTab<T>(tab: ProcurementTab, request: Observable<T>): Observable<T> {
    this.loadErrors = { ...this.loadErrors, [tab]: "" };
    return request.pipe(tap({
      next: () => this.cdr.markForCheck(),
      error: (error) => { this.loadErrors = { ...this.loadErrors, [tab]: this.errors.message(error, "customerPortal.procurementLoadFailed") }; this.cdr.markForCheck(); },
    }));
  }

  /** Facilities for the facilities tab and the receiving form (its default facility). */
  private loadFacilities(): Observable<OperatorFacilityDto[]> {
    return this.manufacturingApi.getFacilities().pipe(tap((facilities) => {
      this.facilities = facilities ?? [];
      if (this.facilities.length && (!this.receiptDraft.facilityId || this.receiptDraft.facilityId === "default")) this.receiptDraft.facilityId = this.facilities[0].id;
    }));
  }

  /** A posted receipt changes the order's received quantities, the receipt history and the shortages. */
  private afterReceipt(): void {
    this.receivingBusy = false;
    this.receiving = null;
    this.purchaseOrderList.load();
    this.tabs.reload("inbound-receipts");
    this.tabs.reload("requirements");
    this.cdr.markForCheck();
  }

  /** Supplier names for the quotation history; the pickers and the supplier list are paged on the server. */
  private loadSupplierOptions(): void {
    this.manufacturingApi.getSuppliers().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (suppliers) => { this.suppliers = suppliers ?? []; this.cdr.markForCheck(); },
      error: () => { this.suppliers = []; this.cdr.markForCheck(); },
    });
  }
}
