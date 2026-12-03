import { Injectable, inject, signal } from "@angular/core";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";

export interface OperatorConfirmRequest {
  /** Dialog title, already translated. */
  title: string;
  /** What will happen, already translated. */
  message: string;
  /** Label of the confirm button, already translated. */
  confirmLabel: string;
  /** Destructive actions get the danger style. */
  danger?: boolean;
  /** Ask for a reason (recorded with the change). */
  reason?: "optional" | "required";
}

export interface OperatorConfirmResult {
  confirmed: boolean;
  reason: string;
}

/** Irreversible operator actions that always ask first. */
export type OperatorConfirmKind =
  | "rejectDeviation"
  | "closeDeviation"
  | "lotDisposition"
  | "sampleDisposition"
  | "cancelPurchaseOrder"
  | "approvePurchaseOrder"
  | "supplierApproval"
  | "closeCapa"
  | "retireSpecification"
  | "retireRecipe"
  | "approveRecipe"
  | "completeBatch"
  | "releaseOrder"
  | "releaseReservation"
  | "completeWorkOrder";

const CONFIRM_TEXT: Record<OperatorConfirmKind, { title: string; message: string; confirm: string; danger?: boolean }> = {
  rejectDeviation: { title: "Reject this deviation?", message: "The deviation is closed as rejected and cannot be reopened.", confirm: "Reject", danger: true },
  closeDeviation: { title: "Close this deviation?", message: "Closing records that the corrective action is complete. It cannot be reopened.", confirm: "Close deviation" },
  lotDisposition: { title: "Change the lot disposition?", message: "Releasing or quarantining a lot changes what can be used and shipped. The decision is recorded under your name.", confirm: "Change disposition", danger: true },
  sampleDisposition: { title: "Record the sample decision?", message: "The decision is recorded under your name and cannot be edited.", confirm: "Record decision" },
  cancelPurchaseOrder: { title: "Cancel this purchase order?", message: "The supplier order is cancelled. This cannot be undone.", confirm: "Cancel order", danger: true },
  approvePurchaseOrder: { title: "Approve this purchase order?", message: "The approval is recorded under your name.", confirm: "Approve" },
  supplierApproval: { title: "Change the supplier status?", message: "This changes whether materials can be bought from this supplier. The decision is recorded under your name.", confirm: "Change status", danger: true },
  closeCapa: { title: "Close this CAPA?", message: "Closing records that the action is verified effective. It cannot be reopened.", confirm: "Close CAPA" },
  retireSpecification: { title: "Retire this specification?", message: "A retired specification can no longer be used for new inspections.", confirm: "Retire", danger: true },
  retireRecipe: { title: "Retire this recipe?", message: "A retired recipe can no longer be used for new production orders.", confirm: "Retire", danger: true },
  approveRecipe: { title: "Approve this recipe?", message: "Approved recipes can be used in production. The approval is recorded under your name.", confirm: "Approve" },
  completeBatch: { title: "Complete this batch?", message: "A completed batch cannot be restarted.", confirm: "Complete batch" },
  releaseOrder: { title: "Release this production order?", message: "The order goes to the production floor.", confirm: "Release" },
  releaseReservation: { title: "Release this reservation?", message: "The reserved quantity becomes available to other orders.", confirm: "Release", danger: true },
  completeWorkOrder: { title: "Complete this work order?", message: "The maintenance is recorded as done under your name.", confirm: "Complete" },
};

interface PendingConfirm extends OperatorConfirmRequest {
  resolve: (result: OperatorConfirmResult) => void;
}

/**
 * Asks the user to confirm an action that cannot be undone (cancel a batch, reject a deviation,
 * release or quarantine a lot ...). The dialog lives once in the app shell (OperatorConfirmDialogComponent).
 */
@Injectable({ providedIn: "root" })
export class OperatorConfirmService {
  readonly pending = signal<PendingConfirm | null>(null);
  private readonly i18n = inject(HisHopeI18nService);

  /** Asks the standard question for an irreversible action; resolves true when confirmed. */
  async confirmAction(kind: OperatorConfirmKind): Promise<boolean> {
    const text = CONFIRM_TEXT[kind];
    const key = `operator.confirm.${kind}`;
    const result = await this.ask({
      title: this.i18n.t(`${key}.title`, text.title),
      message: this.i18n.t(`${key}.message`, text.message),
      confirmLabel: this.i18n.t(`${key}.confirm`, text.confirm),
      danger: text.danger,
    });
    return result.confirmed;
  }

  ask(request: OperatorConfirmRequest): Promise<OperatorConfirmResult> {
    this.pending()?.resolve({ confirmed: false, reason: "" });
    return new Promise((resolve) => this.pending.set({ ...request, resolve }));
  }

  settle(confirmed: boolean, reason = ""): void {
    const current = this.pending();
    if (!current) return;
    this.pending.set(null);
    current.resolve({ confirmed, reason: reason.trim() });
  }
}
