import { Directive, HostBinding, Input, inject } from "@angular/core";
import { OperatorPermissionService } from "../services/operator-permission.service";

/**
 * Hides an action the signed-in user is not allowed to perform:
 * `<hh-action-button opRequires="manufacturing.quality.approve" ... />`.
 * Several codes separated by `|` mean "any of". The server still enforces the permission.
 */
@Directive({ selector: "[opRequires]", standalone: true })
export class RequiresPermissionDirective {
  private readonly permissions = inject(OperatorPermissionService);
  private codes: readonly string[] = [];

  @Input() set opRequires(value: string | readonly string[] | null | undefined) {
    this.codes = Array.isArray(value)
      ? value
      : String(value ?? "").split("|").map((code) => code.trim()).filter(Boolean);
  }

  @HostBinding("style.display") get display(): string | null {
    return this.permissions.canAny(this.codes) ? null : "none";
  }

  @HostBinding("attr.aria-hidden") get ariaHidden(): string | null {
    return this.permissions.canAny(this.codes) ? null : "true";
  }
}
