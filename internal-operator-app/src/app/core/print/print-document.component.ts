import { ChangeDetectionStrategy, Component, Input, ViewEncapsulation } from "@angular/core";

/** One labelled value in the header block of a printout (tenant, lot, printed by ...). */
export interface PrintField {
  label: string;
  value: string;
}

/** A table on the printout. All text is already translated and formatted. */
export interface PrintSection {
  title: string;
  columns: string[];
  rows: string[][];
  /** Shown instead of the table when there are no rows. */
  emptyText: string;
}

/**
 * A document printed through the browser's print dialog (and saved as PDF from there).
 * Everything is plain, already-localized text: the component only lays it out.
 */
export interface PrintDocument {
  title: string;
  /** The header block: company/tenant, what was printed, when and by whom, the filters. */
  fields: PrintField[];
  /** Notes shown under the header, e.g. that a long list was cut at the print limit. */
  notes: string[];
  sections: PrintSection[];
  /** Blank signature lines at the end (label of each, e.g. "Prepared by", "Approved by"). */
  signatures: { label: string; nameLabel: string; dateLabel: string }[];
  /** Small text at the bottom of the document, e.g. the audit reference. */
  footer: string;
}

/**
 * Lays out a {@link PrintDocument} for paper: A4, repeated table headers on every page, rows never
 * split across pages, page numbers in the bottom margin (CSS paged media). The styles are global
 * (no encapsulation) because, while printing, they hide the whole app shell: `OperatorPrintService`
 * mounts this component directly under `<body>` and adds `op-printing` to the body for the print.
 */
@Component({
  selector: "op-print-document",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  encapsulation: ViewEncapsulation.None,
  template: `
    @if (document; as doc) {
      <article class="op-print-doc" data-testid="print-document">
        <header class="op-print-doc__header">
          <h1>{{ doc.title }}</h1>
          <dl class="op-print-doc__fields">
            @for (field of doc.fields; track $index) {
              <div><dt>{{ field.label }}</dt><dd>{{ field.value }}</dd></div>
            }
          </dl>
          @for (note of doc.notes; track $index) {
            <p class="op-print-doc__note" data-testid="print-note">{{ note }}</p>
          }
        </header>

        @for (section of doc.sections; track $index) {
          <section class="op-print-doc__section">
            <h2>{{ section.title }}</h2>
            @if (section.rows.length) {
              <table>
                <thead>
                  <tr>@for (column of section.columns; track $index) { <th scope="col">{{ column }}</th> }</tr>
                </thead>
                <tbody>
                  @for (row of section.rows; track $index) {
                    <tr>@for (cell of row; track $index) { <td>{{ cell }}</td> }</tr>
                  }
                </tbody>
              </table>
            } @else {
              <p class="op-print-doc__empty">{{ section.emptyText }}</p>
            }
          </section>
        }

        @if (doc.signatures.length) {
          <section class="op-print-doc__signatures" data-testid="print-signatures">
            @for (signature of doc.signatures; track $index) {
              <div class="op-print-doc__signature">
                <strong>{{ signature.label }}</strong>
                <span>{{ signature.nameLabel }}</span><span class="op-print-doc__line"></span>
                <span>{{ signature.dateLabel }}</span><span class="op-print-doc__line"></span>
              </div>
            }
          </section>
        }

        <footer class="op-print-doc__footer">{{ doc.footer }}</footer>
      </article>
    }
  `,
  styles: [`
    op-print-document { display: none; }
    .op-print-doc { font: 10pt/1.35 "Segoe UI", Roboto, "Helvetica Neue", Arial, sans-serif; color: #000; background: #fff; }
    .op-print-doc h1 { margin: 0 0 4mm; font-size: 15pt; }
    .op-print-doc h2 { margin: 6mm 0 2mm; font-size: 11.5pt; break-after: avoid; page-break-after: avoid; }
    .op-print-doc__fields { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 1mm 8mm; margin: 0 0 3mm; }
    .op-print-doc__fields div { display: flex; gap: 2mm; }
    .op-print-doc__fields dt { font-weight: 600; white-space: nowrap; }
    .op-print-doc__fields dt::after { content: ":"; }
    .op-print-doc__fields dd { margin: 0; overflow-wrap: anywhere; }
    .op-print-doc__note { margin: 2mm 0; padding: 2mm 3mm; border: 1px solid #000; font-weight: 600; }
    .op-print-doc table { width: 100%; border-collapse: collapse; font-size: 8.5pt; }
    .op-print-doc thead { display: table-header-group; }
    .op-print-doc tr { break-inside: avoid; page-break-inside: avoid; }
    .op-print-doc th, .op-print-doc td { padding: 1mm 1.5mm; border: 0.5pt solid #555; text-align: left; vertical-align: top; overflow-wrap: anywhere; }
    .op-print-doc th { background: #eee; font-weight: 600; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
    .op-print-doc__empty { margin: 0; font-style: italic; }
    .op-print-doc__signatures { display: grid; grid-template-columns: repeat(auto-fit, minmax(60mm, 1fr)); gap: 8mm; margin-top: 12mm; break-inside: avoid; page-break-inside: avoid; }
    .op-print-doc__signature { display: grid; grid-template-columns: auto 1fr; gap: 6mm 2mm; align-items: end; }
    .op-print-doc__signature strong { grid-column: 1 / -1; }
    .op-print-doc__line { border-bottom: 0.5pt solid #000; min-height: 8mm; }
    .op-print-doc__footer { margin-top: 8mm; font-size: 8pt; color: #333; }

    @media print {
      @page {
        size: A4;
        margin: 14mm 12mm 16mm;
        @bottom-right { content: counter(page) " / " counter(pages); font-size: 8pt; }
      }
      body.op-printing > :not(op-print-document) { display: none !important; }
      body.op-printing > op-print-document { display: block; }
      body.op-printing { margin: 0; background: #fff; }
    }
  `],
})
export class PrintDocumentComponent {
  @Input() document: PrintDocument | null = null;
}
