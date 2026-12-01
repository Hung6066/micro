import {
  AfterViewInit,
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  EventEmitter,
  Input,
  OnChanges,
  OnDestroy,
  Output,
  SimpleChanges,
  ViewChild,
} from "@angular/core";
import { SqlEditorHandle, createSqlEditor } from "./sql-editor";
import { DbSchema, Statement } from "./sql-text";

/** CodeMirror 6 SQL editor (PostgreSQL) with schema-aware completion; one instance per console tab. */
@Component({
  selector: "app-sql-editor",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<div #host class="editor" role="textbox" aria-multiline="true" [attr.aria-label]="label"></div>`,
  styles: [
    `
      :host {
        display: block;
        min-height: 12rem;
        height: 100%;
      }
      .editor {
        height: 100%;
        border: thin solid var(--color-border, #d0d4da);
        border-radius: var(--radius-sm, 0.25rem);
        overflow: hidden;
      }
    `,
  ],
})
export class SqlEditorComponent implements AfterViewInit, OnChanges, OnDestroy {
  @ViewChild("host", { static: true }) host!: ElementRef<HTMLElement>;
  @Input() value = "";
  @Input() schema: DbSchema | null = null;
  @Input() readOnly = false;
  @Input() label = "SQL";
  @Input() placeholderText = "SELECT …   (Ctrl/Cmd+Enter runs the statement at the cursor)";
  @Output() runRequested = new EventEmitter<void>();
  @Output() explainRequested = new EventEmitter<void>();
  @Output() valueChange = new EventEmitter<string>();

  private handle: SqlEditorHandle | null = null;

  ngAfterViewInit(): void {
    this.handle = createSqlEditor(this.host.nativeElement, {
      doc: this.value,
      readOnly: this.readOnly,
      placeholderText: this.placeholderText,
      getSchema: () => this.schema,
      onRun: () => this.runRequested.emit(),
      onExplain: () => this.explainRequested.emit(),
      onChange: (doc) => {
        this.value = doc;
        this.valueChange.emit(doc);
      },
    });
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (changes["readOnly"] && this.handle) this.handle.setReadOnly(this.readOnly);
  }

  ngOnDestroy(): void {
    this.handle?.destroy();
  }

  runTarget(): Statement | null {
    return this.handle?.runTarget() ?? null;
  }

  showError(offset: number, message: string): void {
    this.handle?.showError(offset, message);
  }

  clearError(): void {
    this.handle?.clearError();
  }

  format(): void {
    this.handle?.format();
  }

  insert(text: string): void {
    this.handle?.insert(text);
  }

  focus(): void {
    this.handle?.view.focus();
  }
}
