import type { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import type { PrintFormatter } from "./list-print-definitions";
import type { PrintField } from "./print-document.component";
import type { PrintLogResult } from "./operator-print.service";

/** Numbers, dates and times for paper, in the operator's locale and time zone; empty for no value. */
export function createPrintFormatter(i18n: HisHopeI18nService): PrintFormatter {
  return {
    number: (value) => (value === null || value === undefined || !Number.isFinite(value) ? "" : i18n.formatNumber(value, { maximumFractionDigits: 3 })),
    date: (value) => (value ? i18n.formatDate(value, { dateStyle: "medium" }) : ""),
    dateTime: (value) => (value ? i18n.formatDateTime(value) : ""),
  };
}

/** Header fields every printout carries: the company (tenant), who printed it and when (from the audit row). */
export function printedByFields(i18n: HisHopeI18nService, log: PrintLogResult, tenantLabel: string | null | undefined): PrintField[] {
  const format = createPrintFormatter(i18n);
  return [
    { label: i18n.t("operator.print.tenant", "Company"), value: tenantLabel?.trim() || log.tenantKey },
    { label: i18n.t("operator.print.printedBy", "Printed by"), value: log.actor },
    { label: i18n.t("operator.print.printedAt", "Printed at"), value: format.dateTime(log.recordedAt) },
  ];
}

/** Footer naming the audit row, so a paper copy can be matched to the audit trail. */
export function auditFooter(i18n: HisHopeI18nService, log: PrintLogResult): string {
  return i18n.t("operator.print.auditFooter", "Printed from the operator app; audit record {{id}}.", { id: log.auditEventId });
}
