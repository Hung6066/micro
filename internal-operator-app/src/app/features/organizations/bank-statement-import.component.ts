import { DecimalPipe } from "@angular/common";
import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormsModule } from "@angular/forms";
import { HisHopeActionButtonComponent } from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeApiErrorMessageService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { BankStatementImportReport, BankStatementLineInput, CommerceApiService } from "../../core/services/commerce-api.service";

/** Header names Vietnamese banks use in statement exports, lower-case without accents. */
const COLUMN_NAMES: Record<keyof BankStatementLineInput, string[]> = {
  date: ["ngay giao dich", "ngay hieu luc", "ngay", "date", "transaction date", "posting date"],
  amount: ["so tien ghi co", "ghi co", "co", "credit", "credit amount", "so tien", "amount"],
  description: ["noi dung", "noi dung giao dich", "dien giai", "mo ta", "description", "details", "remark"],
  reference: ["so tham chieu", "ma giao dich", "so but toan", "so ct", "reference", "ref", "transaction id"],
};

function fold(value: string): string {
  return value.normalize("NFD").replace(/[̀-ͯ]/gu, "").replace(/đ/giu, "d").toLowerCase().trim();
}

/** Splits CSV text (comma, semicolon or tab separated; quotes allowed) into rows of cells. */
export function parseCsv(text: string): string[][] {
  const firstLine = text.split(/\r?\n/u).find((line) => line.trim()) ?? "";
  const delimiter = [";", "\t", ","].reduce((best, d) => (firstLine.split(d).length > firstLine.split(best).length ? d : best), ",");
  const rows: string[][] = [];
  let row: string[] = [];
  let cell = "";
  let quoted = false;
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (quoted) {
      if (ch === '"' && text[i + 1] === '"') { cell += '"'; i++; }
      else if (ch === '"') quoted = false;
      else cell += ch;
    } else if (ch === '"') quoted = true;
    else if (ch === delimiter) { row.push(cell.trim()); cell = ""; }
    else if (ch === "\n" || ch === "\r") {
      if (ch === "\r" && text[i + 1] === "\n") i++;
      row.push(cell.trim()); cell = "";
      if (row.some((c) => c)) rows.push(row);
      row = [];
    } else cell += ch;
  }
  row.push(cell.trim());
  if (row.some((c) => c)) rows.push(row);
  return rows;
}

/** VND amounts: "5.000.000", "5,000,000", "5000000 VND" → 5000000; a leading minus or "(…)" is a debit. */
export function parseAmount(raw: string): number | null {
  const negative = /^\s*[-(]/u.test(raw);
  const digits = raw.replace(/[^0-9]/gu, "");
  if (!digits) return null;
  const value = Number(digits);
  return negative ? -value : value;
}

/** "31/12/2026", "31-12-2026 08:30", "2026-12-31" → ISO date; null when unreadable. */
export function parseDate(raw: string): string | null {
  const value = raw.trim();
  const dmy = /^(\d{1,2})[/.-](\d{1,2})[/.-](\d{4})/u.exec(value);
  if (dmy) return new Date(Date.UTC(+dmy[3], +dmy[2] - 1, +dmy[1], 5)).toISOString();
  const ymd = /^(\d{4})-(\d{2})-(\d{2})/u.exec(value);
  if (ymd) return new Date(Date.UTC(+ymd[1], +ymd[2] - 1, +ymd[3], 5)).toISOString();
  return null;
}

/** Finds the header row (the first row naming an amount and a description column) and reads the lines below it. */
export function readStatement(text: string): { lines: BankStatementLineInput[]; error: string | null } {
  const rows = parseCsv(text);
  for (let h = 0; h < Math.min(rows.length, 30); h++) {
    const headers = rows[h].map(fold);
    const column = (key: keyof BankStatementLineInput) =>
      COLUMN_NAMES[key].map((name) => headers.indexOf(name)).find((index) => index >= 0) ?? -1;
    const amount = column("amount");
    const description = column("description");
    if (amount < 0 || description < 0) continue;
    const date = column("date");
    const reference = column("reference");
    const lines = rows.slice(h + 1)
      .map((cells) => ({
        date: date >= 0 ? parseDate(cells[date] ?? "") : null,
        amount: parseAmount(cells[amount] ?? "") ?? 0,
        description: cells[description] ?? "",
        reference: reference >= 0 ? cells[reference] ?? "" : "",
      }))
      .filter((line) => line.amount !== 0 || line.description);
    return { lines, error: lines.length ? null : "operator.bank.noLines" };
  }
  return { lines: [], error: "operator.bank.noHeader" };
}

/**
 * Bank statement → payments: the operator pastes or picks the bank's CSV, sees which lines match a buyer company
 * (dry run), then records them. Lines that match nobody or several companies are listed to record by hand.
 */
@Component({
  selector: "app-bank-statement-import",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DecimalPipe, FormsModule, HisHopeActionButtonComponent, HisHopeTranslatePipe],
  template: `
    <details class="bank" data-testid="bank-statement-import">
      <summary>{{ 'operator.bank.title' | hhTranslate: 'Import bank statement' }}</summary>
      <p class="hint">{{ 'operator.bank.hint' | hhTranslate: 'CSV from internet banking with columns for amount received and transfer description (date and bank reference if present). Lines are matched by order code, tax code or company code in the description.' }}</p>
      <input type="file" accept=".csv,text/csv,text/plain" (change)="pickFile($event)" [attr.aria-label]="'operator.bank.file' | hhTranslate: 'Statement file'" />
      <textarea rows="5" name="bankCsv" [(ngModel)]="csv" [attr.aria-label]="'operator.bank.paste' | hhTranslate: 'Or paste the CSV'"
        [placeholder]="'operator.bank.paste' | hhTranslate: 'Or paste the CSV'"></textarea>
      <div class="actions">
        <hh-action-button kind="secondary" icon="fact_check" (pressed)="preview()" [label]="'operator.bank.preview' | hhTranslate: 'Check matches'" [disabled]="busy() || !csv.trim()" />
        @if (report()?.dryRun && report()!.matched > 0) {
          <hh-action-button kind="primary" icon="save" (pressed)="record()" [label]="'operator.bank.record' | hhTranslate: 'Record matched payments'" [disabled]="busy()" />
        }
      </div>
      @if (error()) { <p class="error" role="alert">{{ error() | hhTranslate }}</p> }
      @if (report(); as r) {
        <p class="summary">
          {{ (r.dryRun ? 'operator.bank.summaryDry' : 'operator.bank.summary') | hhTranslate: '{{matched}} matched, {{recorded}} recorded, {{already}} already recorded, {{unmatched}} unmatched, {{ambiguous}} ambiguous, {{skipped}} not credits'
            : { matched: r.matched, recorded: r.recorded, already: r.alreadyRecorded, unmatched: r.unmatched, ambiguous: r.ambiguous, skipped: r.skipped } }}
        </p>
        <table>
          <thead><tr>
            <th>#</th><th>{{ 'operator.bank.status' | hhTranslate: 'Result' }}</th><th>{{ 'operator.bank.company' | hhTranslate: 'Company' }}</th>
            <th>{{ 'operator.bank.amount' | hhTranslate: 'Amount' }}</th><th>{{ 'operator.bank.description' | hhTranslate: 'Description' }}</th>
          </tr></thead>
          <tbody>
            @for (line of r.lines; track line.line) {
              <tr [class.attention]="line.status === 'unmatched' || line.status === 'ambiguous'">
                <td>{{ line.line }}</td>
                <td>{{ 'operator.bank.result.' + line.status | hhTranslate: line.status }}</td>
                <td>{{ line.organizationName || '—' }}</td>
                <td class="num">{{ line.amount | number: '1.0-0' }}</td>
                <td>{{ descriptions[line.line - 1] }}</td>
              </tr>
            }
          </tbody>
        </table>
      }
    </details>
  `,
  styles: [`
    .bank { border: 1px solid var(--border-subtle); border-radius: var(--radius-card); padding: var(--space-sm) var(--space-md); margin: var(--space-sm) 0; }
    summary { cursor: pointer; font-weight: var(--font-weight-bold); }
    .hint, .summary { color: var(--text-secondary); font-size: var(--font-size-caption); }
    textarea { width: 100%; margin-top: var(--space-xs); font-family: var(--font-mono, monospace); }
    .actions { display: flex; gap: var(--space-sm); margin: var(--space-sm) 0; }
    .error { color: var(--color-danger, var(--text-primary)); }
    table { width: 100%; border-collapse: collapse; font-size: var(--font-size-caption); }
    th, td { text-align: left; padding: var(--space-xs); border-bottom: 1px solid var(--border-subtle); vertical-align: top; }
    .num { text-align: right; white-space: nowrap; }
    tr.attention td { background: var(--surface-warning, transparent); }
  `],
})
export class BankStatementImportComponent {
  private readonly api = inject(CommerceApiService);
  private readonly errors = inject(HisHopeApiErrorMessageService);
  private readonly destroyRef = inject(DestroyRef);

  csv = "";
  descriptions: string[] = [];
  readonly busy = signal(false);
  readonly error = signal("");
  readonly report = signal<BankStatementImportReport | null>(null);
  private lines: BankStatementLineInput[] = [];

  pickFile(event: Event): void {
    const file = (event.target as HTMLInputElement).files?.[0];
    if (!file) return;
    void file.text().then((text) => {
      this.csv = text;
      this.preview();
    });
  }

  preview(): void {
    const { lines, error } = readStatement(this.csv);
    this.report.set(null);
    if (error) {
      this.error.set(error);
      return;
    }
    this.lines = lines;
    this.descriptions = lines.map((line) => line.description);
    this.send(true);
  }

  record(): void {
    this.send(false);
  }

  private send(dryRun: boolean): void {
    this.busy.set(true);
    this.error.set("");
    this.api
      .importBankStatement(this.lines, dryRun)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (report) => {
          this.report.set(report);
          this.busy.set(false);
        },
        error: (err) => {
          this.error.set(this.errors.message(err, "operator.bank.error"));
          this.busy.set(false);
        },
      });
  }
}
