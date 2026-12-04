import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  DestroyRef,
  OnInit,
  inject,
} from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { FormsModule } from "@angular/forms";
import { RouterLink } from "@angular/router";
import { CommerceApiService, Profile } from "../../core/services/commerce-api.service";
import { HisHopeApiErrorMessageService as ApiErrorMessageService } from "@his-hope/frontend-foundation/i18n";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { legalPagePath } from "../../core/legal/merchant";

@Component({
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, RouterLink, HisHopeTranslatePipe],
  template: `
    <section class="page-shell page-shell--narrow">
      <div class="fx-container">
        <div class="page-head">
          <div>
            <p class="page-head__eyebrow">{{ 'buyer.profile.eyebrow' | hhTranslate }}</p>
            <h1>{{ 'buyer.profile.title' | hhTranslate }}</h1>
          </div>
        </div>

        @if (loading) {
          <div class="state">{{ 'buyer.profile.loading' | hhTranslate }}</div>
        } @else if (error) {
          <div class="state state--error">{{ error }}</div>
        } @else if (profile) {
          <form class="profile fx-card" (submit)="$event.preventDefault(); save()">
            <p class="purpose" data-testid="profile-privacy-notice">{{ 'buyer.legal.profile.notice' | hhTranslate }} <a [routerLink]="privacyPath">{{ 'buyer.legal.privacyLink' | hhTranslate }}</a></p>
            <label>{{ 'buyer.profile.name' | hhTranslate }}<input [(ngModel)]="profile.displayName" name="displayName" /></label>
            <label>{{ 'buyer.profile.email' | hhTranslate }}<input [ngModel]="profile.email" name="email" disabled /></label>
            <label>{{ 'buyer.profile.phone' | hhTranslate }}<input [(ngModel)]="profile.phone" name="phone" /></label>
            <label>{{ 'buyer.profile.company' | hhTranslate }}<input [(ngModel)]="profile.companyName" name="companyName" /></label>
            <label>{{ 'buyer.profile.taxCode' | hhTranslate }}<input [(ngModel)]="profile.taxCode" name="taxCode" inputmode="numeric" pattern="\d{10}(-\d{3})?|\d{12}" maxlength="14" placeholder="0123456789" /></label>
            <label>{{ 'buyer.profile.companyAddress' | hhTranslate }}<textarea [(ngModel)]="profile.companyAddress" name="companyAddress" rows="2" maxlength="500"></textarea></label>
            <button type="submit" class="fx-btn-primary" [disabled]="saving">
              {{ saving ? ('buyer.saving' | hhTranslate) : ('buyer.profile.save' | hhTranslate) }}
            </button>
          </form>
          <section class="privacy fx-card">
            <h2>{{ 'buyer.profile.privacyTitle' | hhTranslate }}</h2>
            <p>{{ 'buyer.profile.privacyText' | hhTranslate }}</p>
            <button type="button" class="fx-btn-secondary" [disabled]="downloading" (click)="downloadData()">{{ 'buyer.profile.downloadData' | hhTranslate }}</button>
          </section>
        }
      </div>
    </section>
  `,
  styles: [
    `
      .page-head__eyebrow { margin: 0 0 0.35rem; color: var(--color-primary); font-weight: var(--font-weight-extrabold); text-transform: uppercase; letter-spacing: 0.08em; font-size: var(--font-size-caption); }
      .page-head h1 { margin: 0 0 1.5rem; }
      .profile { padding: 1.25rem; display: grid; gap: 0.85rem; max-width: 520px; }
      label { display: grid; gap: 0.35rem; font-weight: var(--font-weight-semibold); }
      input { padding: 0.75rem 0.85rem; border: 1px solid var(--border-default); border-radius: var(--radius-control); background: var(--surface-white); color: var(--text-primary); font: inherit; }
      input::placeholder { color: var(--text-secondary); }
      input:disabled { background: var(--surface-muted); color: var(--text-secondary); }
      input:focus-visible { outline: 2px solid var(--color-primary); outline-offset: 2px; }
      .state { padding: 2rem; text-align: center; color: var(--text-secondary); }
      .privacy { padding: 1.25rem; margin-top: 1rem; max-width: 520px; }
      .privacy h2 { margin: 0 0 0.5rem; font-size: var(--font-size-body); }
      .privacy p { margin: 0 0 0.75rem; color: var(--text-secondary); }
      .purpose { margin: 0; color: var(--text-secondary); font-size: var(--font-size-caption); }
      .purpose a { color: var(--color-primary); text-decoration: underline; }
    `,
  ],
})
export class ProfilePageComponent implements OnInit {
  private readonly api = inject(CommerceApiService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);
  private readonly errors = inject(ApiErrorMessageService);

  readonly privacyPath = legalPagePath("privacy");
  loading = true;
  saving = false;
  profile: Profile | null = null;
  error = "";

  ngOnInit(): void {
    this.api.getProfile().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (profile) => {
        this.profile = profile;
        this.loading = false;
        this.cdr.markForCheck();
      },
      error: (error) => {
        this.error = this.errors.message(error, "buyer.profile.error");
        this.loading = false;
        this.cdr.markForCheck();
      },
    });
  }

  downloading = false;

  /** Downloads what Commerce stores about this person; erasure is asked of Nacoms (it keeps orders as accounting records). */
  downloadData(): void {
    this.downloading = true;
    this.api
      .downloadMyPersonalData()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (blob) => {
          const url = URL.createObjectURL(blob);
          const link = document.createElement("a");
          link.href = url;
          link.download = "du-lieu-ca-nhan-nacoms.json";
          link.click();
          URL.revokeObjectURL(url);
          this.downloading = false;
          this.cdr.markForCheck();
        },
        error: (error) => {
          this.error = this.errors.message(error, "buyer.profile.downloadError");
          this.downloading = false;
          this.cdr.markForCheck();
        },
      });
  }

  save(): void {
    if (!this.profile) return;
    this.saving = true;
    this.api
      .updateProfile({
        displayName: this.profile.displayName,
        phone: this.profile.phone,
        companyName: this.profile.companyName,
        taxCode: this.profile.taxCode ?? "",
        companyAddress: this.profile.companyAddress ?? "",
      })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (profile) => {
          this.profile = profile;
          this.saving = false;
          this.cdr.markForCheck();
        },
        error: (error) => {
          this.error = this.errors.message(error, "buyer.profile.saveError");
          this.saving = false;
          this.cdr.markForCheck();
        },
      });
  }
}
