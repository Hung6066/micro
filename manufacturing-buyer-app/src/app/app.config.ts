import { ApplicationConfig, ErrorHandler, inject, provideAppInitializer } from "@angular/core";
import { provideRouter, withInMemoryScrolling } from "@angular/router";
import { provideAnimations } from "@angular/platform-browser/animations";
import {
  HttpClient,
  provideHttpClient,
  withInterceptors,
} from "@angular/common/http";
import { provideAuth } from "angular-auth-oidc-client";
import {
  hisHopeCorrelationIdInterceptor,
  hisHopeErrorInterceptor,
  HisHopeGlobalErrorHandler,
  hisHopeCookieSessionInterceptor,
  RuntimeConfigService,
} from "@his-hope/frontend-foundation";
import {
  hisHopeInternationalizationInterceptor,
  HisHopeI18nService,
  HisHopeLocalizationApiService,
  HIS_HOPE_LOCALIZATION_API_URL,
  provideHisHopeI18n,
} from "@his-hope/frontend-foundation/i18n";
import { routes } from "./app.routes";
import { authInterceptor } from "./core/services/auth-interceptor.service";
import { tenantContextInterceptor } from "./core/interceptors/tenant-context.interceptor";
import { buyerOrganizationInterceptor } from "./core/interceptors/buyer-organization.interceptor";
import { environment } from "../environments/environment";

function defaultRuntimeSource() {
  const browserDefault =
    typeof window !== "undefined"
      ? {
          apiOrigin: window.location.origin,
          oidcAuthority: window.location.origin,
          production: false,
        }
      : {
          apiOrigin: "http://localhost:5000",
          oidcAuthority: "http://localhost:5000",
          production: false,
        };

  return window.__HISHOPE_CONFIG__ ?? browserDefault;
}

export function createBuyerRuntimeConfig(source = defaultRuntimeSource()) {
  return new RuntimeConfigService(source).requireWeb({
    clientId: environment.oidc.clientId,
    scope: environment.oidc.scope,
    secureRoutes: environment.oidc.secureRoutes,
    redirectPath: "/auth/callback",
    postLogoutRedirectPath: "/auth/login",
    silentRenewPath: "/auth/silent-refresh",
    responseType: environment.oidc.responseType,
    maxIdTokenIatOffsetInSeconds: environment.oidc.maxIdTokenIatOffsetInSeconds,
  });
}

const runtime = createBuyerRuntimeConfig();

export const appConfig: ApplicationConfig = {
  providers: [
    // Only the active locale's core dictionary group and the buyer translations are
    // downloaded; the initializer waits for them before first render.
    provideHisHopeI18n({
      namespaces: ["core"],
      localeAliases: { "en-US": "en" },
      translations: [() => import("./core/i18n/buyer-app-translations").then((m) => m.buyerAppTranslations)],
    }),
    // The buyer's English locale is en-US; a stored "en" (shared with other apps) maps to it.
    provideAppInitializer(() => {
      const i18n = inject(HisHopeI18nService);
      return i18n.locale() === "en" ? i18n.setLocale("en-US", false) : undefined;
    }),
    {
      provide: HisHopeLocalizationApiService,
      useFactory: (
        http: HttpClient,
        i18n: HisHopeI18nService,
        apiUrl: string,
      ) => new HisHopeLocalizationApiService(http, i18n, apiUrl),
      deps: [HttpClient, HisHopeI18nService, HIS_HOPE_LOCALIZATION_API_URL],
    },
    {
      provide: HIS_HOPE_LOCALIZATION_API_URL,
      useValue: runtime.localizationApiUrl,
    },
    provideRouter(routes, withInMemoryScrolling({ scrollPositionRestoration: "enabled", anchorScrolling: "enabled" })),
    provideAnimations(),
    provideHttpClient(
      withInterceptors([
        hisHopeCorrelationIdInterceptor,
        hisHopeInternationalizationInterceptor,
        hisHopeCookieSessionInterceptor,
        tenantContextInterceptor,
        buyerOrganizationInterceptor,
        authInterceptor,
        hisHopeErrorInterceptor,
      ]),
    ),
    { provide: ErrorHandler, useClass: HisHopeGlobalErrorHandler },
    provideAuth({
      config: {
        authority: runtime.oidcAuthority,
        redirectUrl: runtime.redirectUrl,
        postLogoutRedirectUri: runtime.postLogoutRedirectUri,
        clientId: runtime.clientId,
        scope: runtime.scope,
        responseType: runtime.responseType,
        // Buyer uses the BFF HttpOnly session contract. A silent-renew iframe
        // has no browser access token in this mode and causes empty-token
        // validation errors ("token '' is not valid").
        silentRenew: false,
        startCheckSession: false,
        useRefreshToken: false,
        silentRenewUrl: runtime.silentRenewUrl,
        renewTimeBeforeTokenExpiresInSeconds: 120,
        secureRoutes: runtime.secureRoutes,
        maxIdTokenIatOffsetAllowedInSeconds:
          runtime.maxIdTokenIatOffsetInSeconds,
        logLevel: runtime.production ? 0 : 3,
        autoUserInfo: false,
        // The client is in IdentityService Oidc:Par:RequiredClients: the rare /connect/authorize
        // fallback (MFA challenge) must push its parameters (RFC 9126).
        usePushedAuthorisationRequests: true,
      },
    }),
  ],
};
