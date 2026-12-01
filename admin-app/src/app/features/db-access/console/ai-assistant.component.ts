import { CONSOLE_CONTROL_STYLES } from "./console-styles";
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, EventEmitter, Input, Output, inject } from "@angular/core";
import { HttpErrorResponse } from "@angular/common/http";
import { Observable } from "rxjs";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { DbAiMode, DbAiRequest, DbAiResponse, DbStatementError } from "../../../core/services/db-access-api.service";

/** i18n key and fallback for an AI assistant failure (error codes from IdentityService, design 18.3). */
export function aiErrorMessage(status: number, errorCode: string | undefined): [string, string] {
  switch (errorCode) {
    case "db_access_ai_disabled":
      return ["admin.dbAccessAiDisabled", "The AI assistant is not enabled on this installation."];
    case "db_access_ai_rate_limited":
      return ["admin.dbAccessAiRateLimited", "You reached the hourly limit of AI requests. Try again later."];
    case "db_access_ai_normalize_unavailable":
      return ["admin.dbAccessAiNormalizeUnavailable", "The statement could not be anonymized, so nothing was sent."];
    case "db_access_ai_refused":
      return ["admin.dbAccessAiRefused", "The AI assistant declined this request."];
    case "db_access_ai_schema_unavailable":
      return ["admin.dbAccessAiSchemaUnavailable", "The schema could not be read; run a statement first, then try again."];
  }
  if (status === 404) return ["admin.dbAccessAiDisabled", "The AI assistant is not enabled on this installation."];
  if (status === 400) return ["admin.dbAccessAiInvalid", "Check the request: a description, or a statement in the editor."];
  return ["admin.dbAccessAiFailed", "The AI assistant did not answer. Try again."];
}

/** Builds the request for a mode from the editor state; null when the mode cannot run yet. */
export function buildAiRequest(
  mode: DbAiMode,
  description: string,
  statement: string | null,
  error: DbStatementError | null,
): DbAiRequest | null {
  if (mode === "write") {
    const text = description.trim();
    return text ? { mode, description: text } : null;
  }
  const sql = statement?.trim();
  if (!sql) return null;
  if (mode === "explain") return { mode, sql };
  if (!error?.message) return null;
  return { mode, sql, sqlstate: error.sqlstate ?? null, message: error.message };
}

/**
 * AI assistant panel of the SQL console (design 18.3): write a statement from a description, explain the current
 * statement, or fix the last error. Answers are suggestions: they go into the editor and are never run here.
 */
@Component({
  selector: "app-ai-assistant",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeTranslatePipe],
  template: `
    <section class="ai" [attr.aria-label]="'admin.dbAccessAi' | hhTranslate: 'AI assistant'">
      <div class="bar" role="tablist">
        @for (item of modes; track item.mode) {
          <button
            type="button"
            role="tab"
            class="link"
            [class.on]="mode === item.mode"
            [attr.aria-selected]="mode === item.mode"
            (click)="setMode(item.mode)"
          >
            {{ item.key | hhTranslate: item.label }}
          </button>
        }
        <span class="spacer"></span>
        <button type="button" class="link" (click)="closed.emit()">{{ "admin.close" | hhTranslate: "Close" }}</button>
      </div>
      <p class="note" role="note">
        {{
          "admin.dbAccessAiPrivacy"
            | hhTranslate
              : "Only the schema (masked columns by name), the statement with its values removed and the error message are sent. Do not paste data into the description."
        }}
      </p>
      @if (mode === "write") {
        <textarea
          rows="3"
          maxlength="4000"
          [value]="description"
          (input)="description = $any($event.target).value"
          [placeholder]="'admin.dbAccessAiDescribe' | hhTranslate: 'Describe the query, e.g. orders per day for the last 30 days'"
          [attr.aria-label]="'admin.dbAccessAiDescribe' | hhTranslate: 'Describe the query'"
        ></textarea>
      } @else if (!statement?.trim()) {
        <p class="muted">{{ "admin.dbAccessAiNeedStatement" | hhTranslate: "Write or select a statement in the editor first." }}</p>
      } @else if (mode === "fix" && !error) {
        <p class="muted">{{ "admin.dbAccessAiNeedError" | hhTranslate: "Run the statement first: there is no error to fix." }}</p>
      }
      <div class="bar">
        <button type="button" class="link primary" [disabled]="!request || busy || disabled" (click)="ask()">
          {{ busy ? ("admin.dbAccessAiThinking" | hhTranslate: "Thinking…") : ("admin.dbAccessAiAsk" | hhTranslate: "Ask") }}
        </button>
      </div>
      @if (failure) {
        <div class="banner danger" role="alert">{{ failure[0] | hhTranslate: failure[1] }}</div>
      }
      @if (answer) {
        <div class="answer" aria-live="polite">
          @if (answer.explanation) {
            <p class="explanation">{{ answer.explanation }}</p>
          }
          @for (warning of answer.warnings; track $index) {
            <div class="banner warning" role="status">⚠ {{ warning }}</div>
          }
          @if (answer.sql) {
            <pre class="mono">{{ answer.sql }}</pre>
            <div class="bar">
              <button type="button" class="link" [disabled]="disabled" (click)="insert.emit(answer.sql)">
                {{ "admin.dbAccessAiInsert" | hhTranslate: "Insert into editor" }}
              </button>
              <span class="muted">{{ "admin.dbAccessAiReview" | hhTranslate: "Review it before running." }} · {{ answer.model }}</span>
            </div>
          }
        </div>
      }
    </section>
  `,
  styles: [
    CONSOLE_CONTROL_STYLES,
    `
      .ai {
        display: flex;
        flex-direction: column;
        gap: var(--space-xs, 0.25rem);
        margin: var(--space-sm, 0.5rem) 0;
        padding: var(--space-sm, 0.5rem);
        border: thin solid var(--color-border, #d0d4da);
        border-radius: var(--radius-sm, 0.25rem);
        background: var(--color-surface, #fff);
      }
      .bar {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-xs, 0.25rem);
        align-items: center;
      }
      .spacer {
        flex: 1;
      }
      .link.on {
        background: var(--color-primary-soft, #eff6ff);
        font-weight: 600;
      }
      .link.primary {
        border-color: var(--color-primary, #1d4ed8);
      }
      .note,
      .muted {
        margin: 0;
        color: var(--color-text-muted, #6b7280);
        font-size: 0.8rem;
      }
      textarea {
        box-sizing: border-box;
        width: 100%;
        padding: var(--space-xs, 0.25rem) var(--space-sm, 0.5rem);
        border: thin solid var(--color-border, #d0d4da);
        border-radius: var(--radius-sm, 0.25rem);
        background: var(--color-surface, #fff);
        color: var(--color-text, inherit);
        font: inherit;
        font-size: 0.85rem;
        resize: vertical;
      }
      .explanation {
        margin: 0;
        white-space: pre-wrap;
        font-size: 0.85rem;
      }
      pre {
        margin: 0;
        padding: var(--space-sm, 0.5rem);
        overflow: auto;
        max-height: 16rem;
        border-radius: var(--radius-sm, 0.25rem);
        background: var(--color-surface-muted, #f5f6f8);
        font-size: 0.8rem;
        white-space: pre-wrap;
      }
    `,
  ],
})
export class AiAssistantComponent {
  private readonly cdr = inject(ChangeDetectorRef);

  /** Sends a request on the console session (the page opens the session when needed). */
  @Input({ required: true }) ask$!: (request: DbAiRequest) => Observable<DbAiResponse>;
  /** The statement the editor would run (selection or statement under the cursor). */
  @Input() statement: string | null = null;
  @Input() error: DbStatementError | null = null;
  @Input() disabled = false;
  @Output() readonly insert = new EventEmitter<string>();
  @Output() readonly closed = new EventEmitter<void>();

  readonly modes: { mode: DbAiMode; key: string; label: string }[] = [
    { mode: "write", key: "admin.dbAccessAiWrite", label: "Write SQL" },
    { mode: "explain", key: "admin.dbAccessAiExplain", label: "Explain" },
    { mode: "fix", key: "admin.dbAccessAiFix", label: "Fix error" },
  ];

  mode: DbAiMode = "write";
  description = "";
  busy = false;
  answer: DbAiResponse | null = null;
  failure: [string, string] | null = null;

  /** Opens the panel on a mode (e.g. "fix" from the error box). */
  @Input() set initialMode(value: DbAiMode | null) {
    if (value) this.mode = value;
  }

  get request(): DbAiRequest | null {
    return buildAiRequest(this.mode, this.description, this.statement, this.error);
  }

  setMode(mode: DbAiMode): void {
    this.mode = mode;
    this.failure = null;
  }

  ask(): void {
    const request = this.request;
    if (!request || this.busy) return;
    this.busy = true;
    this.failure = null;
    this.answer = null;
    this.ask$(request).subscribe({
      next: (answer) => {
        this.answer = answer;
        this.busy = false;
        this.cdr.markForCheck();
      },
      error: (error: HttpErrorResponse) => {
        const body = error.error as { errorCode?: string } | null;
        this.failure = aiErrorMessage(error.status, body?.errorCode);
        this.busy = false;
        this.cdr.markForCheck();
      },
    });
  }
}
