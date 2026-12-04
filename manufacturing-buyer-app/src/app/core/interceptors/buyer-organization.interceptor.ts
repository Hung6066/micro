import { HttpInterceptorFn } from "@angular/common/http";
import { inject } from "@angular/core";
import { BuyerOrganizationService } from "../services/buyer-organization.service";

/** Sends the chosen buyer company (or "personal") with every commerce API call. */
export const buyerOrganizationInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.includes("/api/v1/commerce/") || request.url.includes("/me/organizations") || request.url.includes("/public/")) {
    return next(request);
  }
  const value = inject(BuyerOrganizationService).headerValue();
  return next(value ? request.clone({ setHeaders: { "X-Buyer-Organization": value } }) : request);
};
