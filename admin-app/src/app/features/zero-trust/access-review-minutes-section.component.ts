import { ChangeDetectionStrategy, ChangeDetectorRef, Component, DestroyRef, OnInit, inject } from "@angular/core";
import { CommonModule, DOCUMENT } from "@angular/common";
import { HttpErrorResponse } from "@angular/common/http";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import {
  HisHopeActionButtonComponent,
  HisHopeAlertComponent,
  HisHopeStateComponent,
  HisHopeToastService,
} from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeConfirmDialogComponent } from "@his-hope/frontend-foundation/ui/dialogs";
import {
  HisHopeDataTableCellDirective,
  HisHopeDataTableColumn,
  HisHopeDataTableComponent,
} from "@his-hope/frontend-foundation/ui/data-table";
import { HisHopeI18nService, HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { AdminConfirmState } from "../../core/services/admin-confirm-state";
import {
  AccessReviewMinutes,
  ZeroTrustApiService,
  isStepUpError,
  zeroTrustErrorCode,
} from "../../core/services/zero-trust-api.service";

/**
 * Minutes and sign-off of the quarterly access review (Zero Trust 3.6): the canonical minutes,
 * their SHA-256 digest and who signed which digest. Signing needs a fresh MFA.
 */
@Component({
  selector: "app-access-review-minutes-section",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    CommonModule,
    HisHopeActionButtonComponent,
    HisHopeAlertComponent,
    HisHopeConfirmDialogComponent,
    HisHopeDataTableCellDirective,
    HisHopeDataTableComponent,
    HisHopeStateComponent,
    HisHopeTranslatePipe,
  ],
  template: `
    <section class="minutes" aria-labelledby="ar-minutes">
      <div class="heading">
        <h2 id="ar-minutes">{{ "admin.accessReviewMinutes" | hhTranslate: "Minutes and sign-off" }}</h2>
        <div class="actions">
          <hh-action-button
            [disabled]="!minutes"
            (pressed)="download()"
            kind="secondary"
            icon="download"
            [label]="'admin.accessReviewMinutesDownload' | hhTranslate: 'Download minutes'"
          />
          <hh-action-button
            [disabled]="!minutes || busy || loading"
            (pressed)="askSignOff()"
            kind="primary"
            icon="draw"
            [label]="'admin.accessReviewMinutesSignOff' | hhTranslate: 'Sign off this quarter'"
          />
        </div>
      </div>

      @if (notice) {
        <hh-alert [tone]="noticeTone" [icon]="noticeTone === 'success' ? 'check_circle' : 'error'" [title]="notice" />
      }

      @if (loading && !minutes) {
        <hh-state kind="loading" [message]="'admin.accessReviewMinutesLoading' | hhTranslate: 'Loading the minutes...'" />
      } @else if (forbidden) {
        <hh-state
          kind="forbidden"
          [message]="'admin.forbiddenTitle' | hhTranslate: 'Access denied'"
          [detail]="'admin.forbiddenSubtitle' | hhTranslate: 'Your account does not have the required permission.'"
        />
      } @else if (message) {
        <hh-state kind="error" [message]="message">
          <hh-action-button (pressed)="reload()" kind="secondary" icon="refresh" [label]="'common.retry' | hhTranslate: 'Retry'" />
        </hh-state>
      } @else if (minutes; as m) {
        <dl class="facts">
          <dt>{{ "admin.accessReviewQuarter" | hhTranslate: "Quarter" }}</dt>
          <dd>{{ m.quarter }} ({{ m.quarterStart | date: "yyyy-MM-dd" : "UTC" }} – {{ m.quarterEnd | date: "yyyy-MM-dd" : "UTC" }})</dd>
          <dt>{{ "admin.generatedAt" | hhTranslate: "Generated at" }}</dt>
          <dd>{{ m.generatedAt | date: "yyyy-MM-dd HH:mm:ss" }}</dd>
          <dt>{{ "admin.accessReviewMinutesDigest" | hhTranslate: "Digest" }} <span class="muted">({{ m.digestAlgorithm }})</span></dt>
          <dd class="digest-row">
            <code class="digest" data-testid="minutes-digest">{{ m.digest }}</code>
            <hh-action-button
              kind="secondary"
              mode="icon-only"
              icon="content_copy"
              [label]="'admin.accessReviewMinutesCopyDigest' | hhTranslate: 'Copy digest'"
              (pressed)="copyDigest()"
            />
          </dd>
        </dl>

        <h3>{{ "admin.accessReviewMinutesSignOffs" | hhTranslate: "Sign-offs" }}</h3>
        <hh-data-table
          [label]="'admin.accessReviewMinutesSignOffs' | hhTranslate: 'Sign-offs'"
          [columns]="columns"
          [rows]="rows"
          [urlSync]="false"
          [searchable]="false"
          [empty]="!rows.length"
          [emptyMessage]="'admin.accessReviewMinutesNoSignOffs' | hhTranslate: 'Nobody has signed off this quarter yet.'"
        >
          <ng-template hhDataTableCell="match" let-row>
            @if (row["matchesCurrent"]) {
              <span class="ok"><span aria-hidden="true">✓</span> {{ row["matchText"] }}</span>
            } @else {
              <span class="flag"><span aria-hidden="true">⚠</span> {{ row["matchText"] }}</span>
            }
          </ng-template>
          <ng-template hhDataTableCell="digest" let-row>
            <code class="digest">{{ row["digest"] }}</code>
          </ng-template>
        </hh-data-table>
      }

      <hh-confirm-dialog
        [open]="confirm.open"
        [title]="confirm.title"
        [message]="confirm.message"
        [confirmLabel]="confirm.confirmLabel"
        (confirmed)="confirm.confirm()"
        (cancelled)="confirm.cancel()"
      />
    </section>
  `,
  styles: [
    `
      :host { display: block; }
      .minutes { margin: var(--space-md) 0; }
      .heading { display: flex; flex-wrap: wrap; gap: var(--space-md); align-items: center; justify-content: space-between; }
      .actions { display: flex; flex-wrap: wrap; gap: var(--space-sm); }
      h2 { margin: 0; font-size: var(--font-size-title, 1.125rem); font-weight: var(--font-weight-semibold); }
      h3 { margin: var(--space-md) 0 var(--space-sm); font-size: var(--font-size-body); font-weight: var(--font-weight-semibold); }
      .facts { display: grid; grid-template-columns: max-content 1fr; gap: var(--space-xs) var(--space-md); margin: var(--space-md) 0; }
      .facts dt { font-weight: var(--font-weight-semibold); }
      .facts dd { margin: 0; }
      .digest-row { display: flex; gap: var(--space-sm); align-items: center; flex-wrap: wrap; }
      .digest { font-family: var(--font-family-mono, monospace); overflow-wrap: anywhere; user-select: all; }
      .muted { color: var(--text-secondary); font-size: var(--font-size-caption); font-weight: normal; }
      .flag { color: var(--color-danger); font-weight: var(--font-weight-semibold); }
      .ok { color: var(--text-secondary); }
    `,
  ],
})
export class AccessReviewMinutesSectionComponent implements OnInit {
  private readonly api = inject(ZeroTrustApiService);
  private readonly i18n = inject(HisHopeI18nService);
  private readonly toast = inject(HisHopeToastService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);
  private readonly document = inject(DOCUMENT);

  readonly confirm = new AdminConfirmState();
  loading = false;
  busy = false;
  forbidden = false;
  message = "";
  notice = "";
  noticeTone: "success" | "error" = "error";
  minutes: AccessReviewMinutes | null = null;
  rows: Record<string, unknown>[] = [];

  get columns(): HisHopeDataTableColumn[] {
    this.i18n.locale();
    return [
      { key: "match", label: this.i18n.t("admin.accessReviewMinutesMatches", "Matches current minutes"), sortable: false },
      { key: "signedByEmail", label: this.i18n.t("admin.accessReviewMinutesSignedBy", "Signed by") },
      { key: "signedAt", label: this.i18n.t("admin.accessReviewMinutesSignedAt", "Signed at"), format: "dateTime" },
      { key: "digest", label: this.i18n.t("admin.accessReviewMinutesDigest", "Digest"), sortable: false },
    ];
  }

  ngOnInit(): void {
    this.reload();
  }

  /** Loads the minutes of the quarter on screen, or the server's current quarter the first time. */
  reload(onLoaded?: () => void): void {
    if (this.loading) return;
    this.loading = true;
    this.cdr.markForCheck();
    this.api
      .getAccessReviewMinutes(this.minutes?.quarter)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (minutes) => {
          this.setMinutes(minutes);
          this.forbidden = false;
          this.message = "";
          this.loading = false;
          onLoaded?.();
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => {
          this.forbidden = error.status === 401 || error.status === 403;
          this.message = this.forbidden
            ? ""
            : this.i18n.t("admin.accessReviewMinutesLoadFailed", "Unable to load the access review minutes (HTTP {{status}}).", {
                status: error.status || "network",
              });
          if (this.forbidden) this.setMinutes(null);
          this.loading = false;
          this.cdr.markForCheck();
        },
      });
  }

  askSignOff(): void {
    const minutes = this.minutes;
    if (!minutes) return;
    this.confirm.ask(
      this.i18n.t(
        "admin.accessReviewMinutesSignOffConfirm",
        "Sign off the access review minutes of {{quarter}}? You are signing the minutes with SHA-256 digest {{digest}}. This is recorded and cannot be undone.",
        { quarter: minutes.quarter, digest: minutes.digest },
      ),
      () => this.signOff(minutes.quarter, minutes.digest),
      {
        title: this.i18n.t("admin.accessReviewMinutesSignOffTitle", "Sign off {{quarter}}", { quarter: minutes.quarter }),
        confirmLabel: this.i18n.t("admin.accessReviewMinutesSignOffConfirmLabel", "Sign off"),
      },
    );
    this.cdr.markForCheck();
  }

  signOff(quarter: string, digest: string): void {
    if (this.busy) return;
    this.busy = true;
    this.notice = "";
    this.cdr.markForCheck();
    this.api
      .signOffAccessReviewMinutes(quarter, digest)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.busy = false;
          this.toast.success(
            this.i18n.t("admin.accessReviewMinutesSignedOff", "You signed off {{quarter}}.", { quarter }),
            { duration: 3000 },
          );
          this.reload();
          this.cdr.markForCheck();
        },
        error: (error: HttpErrorResponse) => {
          this.busy = false;
          const code = zeroTrustErrorCode(error);
          this.setNotice(this.describeSignOffError(error), "error");
          // The content changed under the reviewer: show the new minutes and digest to review.
          if (code === "minutes_changed" || code === "already_signed_off") this.reload();
          this.cdr.markForCheck();
        },
      });
  }

  describeSignOffError(error: HttpErrorResponse): string {
    const code = zeroTrustErrorCode(error);
    if (code === "minutes_changed")
      return this.i18n.t(
        "admin.accessReviewMinutesChanged",
        "The minutes changed since you loaded them, so nothing was signed. The current minutes and digest are now shown: review them and sign again.",
      );
    if (code === "already_signed_off")
      return this.i18n.t("admin.accessReviewMinutesAlreadySignedOff", "You have already signed off this quarter.");
    if (code === "passkey_step_up_required")
      return this.i18n.t(
        "admin.passkeyStepUpRequired",
        "This needs a fresh passkey sign-in. Sign out, sign in again with your passkey, then retry within 15 minutes.",
      );
    if (isStepUpError(code))
      return this.i18n.t(
        "admin.agentRootStepUp",
        "This needs a fresh MFA sign-in. Sign out, sign in again with MFA, then retry within 15 minutes.",
      );
    if (code === "quarter_not_started")
      return this.i18n.t("admin.accessReviewMinutesNotStarted", "This quarter has not started yet.");
    if (error.status === 401 || error.status === 403) return this.i18n.t("admin.forbiddenTitle", "Access denied");
    return this.i18n.t("admin.accessReviewMinutesSignOffFailed", "The sign-off failed (HTTP {{status}}).", {
      status: error.status || "network",
    });
  }

  /** File name and content of the minutes, exactly the canonical JSON the digest covers. */
  downloadFile(): { fileName: string; content: string } | null {
    if (!this.minutes) return null;
    return { fileName: `access-review-minutes-${this.minutes.quarter}.json`, content: this.minutes.canonicalJson };
  }

  download(): void {
    const file = this.downloadFile();
    if (!file) return;
    const url = URL.createObjectURL(new Blob([file.content], { type: "application/json" }));
    const anchor = this.document.createElement("a");
    anchor.href = url;
    anchor.download = file.fileName;
    anchor.click();
    URL.revokeObjectURL(url);
  }

  copyDigest(): void {
    const digest = this.minutes?.digest;
    const clipboard = this.document.defaultView?.navigator?.clipboard;
    if (!digest || !clipboard) return;
    clipboard.writeText(digest).then(
      () => this.toast.success(this.i18n.t("admin.accessReviewMinutesDigestCopied", "Digest copied."), { duration: 2000 }),
      () => undefined,
    );
  }

  private setNotice(text: string, tone: "success" | "error"): void {
    this.notice = text;
    this.noticeTone = tone;
  }

  private setMinutes(minutes: AccessReviewMinutes | null): void {
    this.minutes = minutes;
    this.rows = (minutes?.signOffs ?? []).map((signOff) => ({
      ...signOff,
      matchText: signOff.matchesCurrent
        ? this.i18n.t("admin.accessReviewMinutesMatch", "Matches")
        : this.i18n.t("admin.accessReviewMinutesMismatch", "Content changed after signing"),
    }));
  }
}
