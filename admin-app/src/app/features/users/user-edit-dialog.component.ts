import { Component, inject } from "@angular/core";
import { FormGroup } from "@angular/forms";
import { MatCheckboxModule } from "@angular/material/checkbox";
import { User } from "../../core/contracts/admin.contracts";
import { UsersApiService } from "../../core/services/users-api.service";
import {
  HisHopeFormFieldSchema,
  HisHopeFormSchema,
  createHisHopeFormGroup,
  HisHopeMaterialFormFieldComponent,
} from "@his-hope/frontend-foundation/forms";
import {
  HIS_HOPE_DIALOG_DATA,
  HisHopeDialogRef,
  HisHopeEntityDialogComponent,
} from "@his-hope/frontend-foundation/ui/dialogs";
import { HisHopeToastService } from "@his-hope/frontend-foundation/ui/shell";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { catchError, map, of, switchMap } from "rxjs";

@Component({
  selector: "app-user-edit-dialog",
  standalone: true,
  imports: [
    HisHopeEntityDialogComponent,
    HisHopeMaterialFormFieldComponent,
    MatCheckboxModule,
  ],
  template: `
    <hh-entity-dialog
      [title]="isEdit ? 'admin.editUser' : 'admin.createUser'"
      [titleFallback]="isEdit ? 'Edit user' : 'Create user'"
      sectionTitle="admin.basicInformation"
      sectionTitleFallback="Basic information"
      [sectionSpan]="2"
      [formGroup]="formGroup"
      [saving]="saving"
      (save)="save(formGroup.getRawValue())"
      (cancel)="dialogRef.close()"
    >
      <div class="form-grid">
        <hh-mat-form-field
          [control]="formGroup.controls['username']"
          [label]="fields[0].label"
        />
        <hh-mat-form-field
          [control]="formGroup.controls['email']"
          [label]="fields[1].label"
          type="email"
        />
        <hh-mat-form-field
          [control]="formGroup.controls['firstName']"
          [label]="fields[2].label"
        />
        <hh-mat-form-field
          [control]="formGroup.controls['lastName']"
          [label]="fields[3].label"
        />
        <hh-mat-form-field
          [control]="formGroup.controls['phoneNumber']"
          [label]="fields[4].label"
        />
        <hh-mat-form-field
          [control]="formGroup.controls['password']"
          [label]="fields[5].label"
          type="password"
          autocomplete="new-password"
        />
        <hh-mat-form-field
          [control]="formGroup.controls['role']"
          [label]="fields[6].label"
        />
      </div>
      @if (isEdit) {
        <section class="tenant-section">
          <h3>{{ tenantTitle }}</h3>
          <p class="tenant-hint">{{ tenantHint }}</p>
          @if (tenantsLoading) {
            <p class="tenant-hint">…</p>
          } @else if (tenantsError) {
            <p class="tenant-error">{{ tenantsError }}</p>
          } @else {
            @for (tenant of tenants; track tenant.key) {
              <mat-checkbox
                [checked]="memberships.has(tenant.key.toLowerCase())"
                [disabled]="!tenant.canManage || tenantBusy === tenant.key"
                (change)="toggleTenant(tenant.key, $event.checked)"
              >
                {{ tenant.displayName }} ({{ tenant.key }})
              </mat-checkbox>
            }
          }
        </section>
      }
    </hh-entity-dialog>
  `,
  styles: [
    `
      .form-grid {
        display: grid;
        grid-template-columns: repeat(2, minmax(0, 1fr));
        gap: var(--space-lg);
      }
      .tenant-section {
        display: flex;
        flex-direction: column;
        gap: var(--space-sm);
        margin-top: var(--space-lg);
      }
      .tenant-section h3 {
        margin: 0;
      }
      .tenant-hint {
        margin: 0;
        color: var(--color-text-secondary, inherit);
      }
      .tenant-error {
        margin: 0;
        color: var(--color-danger, #b3261e);
      }
      @media (max-width: 720px) {
        .form-grid {
          grid-template-columns: 1fr;
        }
      }
    `,
  ],
})
export class UserEditDialogComponent {
  readonly dialogRef = inject(HisHopeDialogRef<boolean>);
  private readonly api = inject(UsersApiService);
  private readonly toast = inject(HisHopeToastService);
  private readonly i18n = inject(HisHopeI18nService);
  readonly isEdit: boolean;
  readonly formGroup: FormGroup;
  readonly fields: readonly HisHopeFormFieldSchema<unknown>[];
  private readonly userId: string;
  private readonly concurrencyToken: string;
  saving = false;
  tenants: { key: string; displayName: string; canManage: boolean }[] = [];
  memberships = new Set<string>();
  tenantsLoading = false;
  tenantsError = "";
  tenantBusy: string | null = null;
  readonly tenantTitle = this.i18n.t("admin.tenantMemberships", "Tenants");
  readonly tenantHint = this.i18n.t(
    "admin.tenantMembershipsHint",
    "Which tenant portals this user can open (admin-app needs nacoms-group). Changes apply immediately, need a fresh MFA sign-in, and sign the user out everywhere.",
  );

  constructor() {
    const data = inject(HIS_HOPE_DIALOG_DATA) as User | null;
    this.isEdit = !!data;
    this.userId = data?.id ?? "";
    this.concurrencyToken = data?.concurrencyToken ?? "";
    const schema: HisHopeFormSchema<Record<string, unknown>> = {
      fields: {
        username: {
          key: "username",
          label: this.i18n.t("admin.username", "Username"),
          initialValue: data?.userName ?? "",
          disabled: this.isEdit,
          required: true,
        },
        email: {
          key: "email",
          label: this.i18n.t("admin.email", "Email"),
          initialValue: data?.email ?? "",
          type: "email",
          required: true,
        },
        firstName: {
          key: "firstName",
          label: this.i18n.t("admin.firstName", "First name"),
          initialValue: data?.firstName ?? "",
          required: true,
        },
        lastName: {
          key: "lastName",
          label: this.i18n.t("admin.lastName", "Last name"),
          initialValue: data?.lastName ?? "",
          required: true,
        },
        phoneNumber: {
          key: "phoneNumber",
          label: this.i18n.t("admin.phoneNumber", "Phone number"),
          initialValue: data?.phoneNumber ?? "",
        },
        password: {
          key: "password",
          label: this.isEdit
            ? this.i18n.t(
                "admin.newPasswordOptional",
                "New password (leave empty to keep)",
              )
            : this.i18n.t("admin.password", "Password"),
          initialValue: "",
          type: "password",
          required: !this.isEdit,
          messages: {
            minlength: this.i18n.t(
              "admin.passwordMinLength",
              "Use at least 12 characters.",
            ),
          },
        },
        role: {
          key: "role",
          label: this.i18n.t("admin.role"),
          initialValue: data?.roles?.[0] ?? "",
        },
      },
    };
    this.fields = Object.values(schema.fields);
    this.formGroup = createHisHopeFormGroup(schema);
    this.formGroup.get("password")?.addValidators((control) => {
      const value = String(control.value ?? "");
      return value.length > 0 && value.length < 12 ? { minlength: true } : null;
    });
    this.formGroup.get("password")?.updateValueAndValidity();
    if (this.isEdit) this.loadTenants();
  }

  private loadTenants(): void {
    this.tenantsLoading = true;
    this.tenantsError = "";
    this.api.getTenantMemberships(this.userId).subscribe({
      next: (result) => {
        this.tenants = result.tenants;
        this.memberships = new Set(
          result.memberships.map((key) => key.toLowerCase()),
        );
        this.tenantsLoading = false;
      },
      error: () => {
        this.tenantsError = this.i18n.t(
          "admin.tenantMembershipsLoadFailed",
          "Could not load tenant memberships.",
        );
        this.tenantsLoading = false;
      },
    });
  }

  toggleTenant(tenantKey: string, member: boolean): void {
    this.tenantBusy = tenantKey;
    this.api.setTenantMembership(this.userId, tenantKey, member).subscribe({
      next: () => {
        const key = tenantKey.toLowerCase();
        if (member) this.memberships.add(key);
        else this.memberships.delete(key);
        this.memberships = new Set(this.memberships);
        this.tenantBusy = null;
        this.toast.success(
          this.i18n.t(
            "admin.tenantMembershipSaved",
            "Tenant membership saved. The user was signed out everywhere.",
          ),
        );
      },
      error: (error: { error?: { errorCode?: string; detail?: string } }) => {
        this.tenantBusy = null;
        // Re-render the checkbox back to the stored state.
        this.memberships = new Set(this.memberships);
        const code = error?.error?.errorCode;
        this.toast.error(
          code === "step_up_required"
            ? this.i18n.t("admin.stepUpRequiredFull", "Sign in again with MFA, then retry.")
            : code === "self_tenant_membership"
              ? this.i18n.t("admin.tenantSelf", "Another administrator must change your own tenants.")
              : code === "tenant_not_manageable"
                ? this.i18n.t("admin.tenantNotManageable", "You cannot manage this tenant.")
                : (error?.error?.detail ??
                  this.i18n.t("admin.tenantMembershipFailed", "Could not change the tenant membership.")),
        );
      },
    });
  }

  save(values: Record<string, unknown>): void {
    if (this.saving || this.formGroup.invalid) return;
    this.saving = true;
    const request = this.isEdit
      ? this.api.updateUser(this.userId, {
          firstName: String(values["firstName"] ?? ""),
          lastName: String(values["lastName"] ?? ""),
          email: String(values["email"] ?? ""),
          phoneNumber: String(values["phoneNumber"] ?? ""),
          role: String(values["role"] ?? ""),
          concurrencyToken: this.concurrencyToken,
        })
      : this.api.createUser({
          username: String(values["username"] ?? ""),
          email: String(values["email"] ?? ""),
          password: String(values["password"] ?? ""),
          firstName: String(values["firstName"] ?? ""),
          lastName: String(values["lastName"] ?? ""),
          phoneNumber: String(values["phoneNumber"] ?? ""),
          role: String(values["role"] ?? ""),
        });
    const newPassword = String(values["password"] ?? "");
    request
      .pipe(
        catchError(() => {
          this.toast.error(
            this.i18n.t("admin.saveUserFailed", "Failed to save user"),
          );
          this.saving = false;
          return of(null);
        }),
        // Editing never sends the password with the profile: it goes through the
        // administrator set-password endpoint (fresh MFA, policy, history, sign-out).
        switchMap((result) => {
          if (!result || !this.isEdit || newPassword.length === 0) {
            return of(result ? "saved" : null);
          }
          return this.api.setUserPassword(this.userId, newPassword).pipe(
            map(() => "saved" as const),
            catchError((error: { error?: { errorCode?: string; detail?: string } }) => {
              this.toast.error(this.passwordErrorMessage(error));
              this.saving = false;
              return of(null);
            }),
          );
        }),
      )
      .subscribe((result) => {
        if (result) {
          if (this.isEdit && newPassword.length > 0) {
            this.toast.success(
              this.i18n.t(
                "admin.passwordSet",
                "Password set. The user was signed out everywhere.",
              ),
            );
          }
          this.dialogRef.close(true);
        }
      });
  }

  private passwordErrorMessage(error: {
    error?: { errorCode?: string; detail?: string };
  }): string {
    const prefix = this.i18n.t(
      "admin.passwordNotSet",
      "Profile saved, but the password was NOT set:",
    );
    switch (error?.error?.errorCode) {
      case "self_password_set":
        return `${prefix} ${this.i18n.t("admin.passwordSelf", "use Change password for your own account.")}`;
      case "step_up_required":
        return `${prefix} ${this.i18n.t("admin.stepUpRequired", "sign in again with MFA, then retry.")}`;
      case "password_reused":
        return `${prefix} ${this.i18n.t("admin.passwordReused", "it matches one of the last 5 passwords.")}`;
      case "password_policy":
        return `${prefix} ${error.error?.detail ?? this.i18n.t("admin.passwordPolicy", "it does not meet the password policy.")}`;
      default:
        return `${prefix} ${error?.error?.detail ?? this.i18n.t("admin.unexpectedError", "unexpected error.")}`;
    }
  }
}
