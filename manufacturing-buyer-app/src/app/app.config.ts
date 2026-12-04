import { ApplicationConfig, ErrorHandler, PLATFORM_ID } from "@angular/core";
import { DOCUMENT } from "@angular/common";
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
} from "@his-hope/frontend-foundation/i18n";
import { routes } from "./app.routes";
import { authInterceptor } from "./core/services/auth-interceptor.service";
import { tenantContextInterceptor } from "./core/interceptors/tenant-context.interceptor";
import { buyerOrganizationInterceptor } from "./core/interceptors/buyer-organization.interceptor";
import { environment } from "../environments/environment";
import { buyerTranslations } from "./core/i18n/buyer-translations";
import { buyerLegalTranslations } from "./core/i18n/buyer-legal-translations";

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
    {
      provide: HisHopeI18nService,
      useFactory: (document: Document, platformId: object) => {
        const storedLocale = document.defaultView?.localStorage?.getItem("hh-locale");
        const i18n = new HisHopeI18nService(document, platformId);
        for (const [locale, translations] of Object.entries(buyerTranslations)) {
          i18n.registerTranslations(locale, translations);
        }
        for (const [locale, translations] of Object.entries(buyerLegalTranslations)) {
          i18n.registerTranslations(locale, translations);
        }
        i18n.registerLocale("en-US", i18n.dictionaries["en"]);
        if (storedLocale) i18n.setLocale(storedLocale === "en" ? "en-US" : storedLocale, false);
        return i18n;
      },
      deps: [DOCUMENT, PLATFORM_ID],
    },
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
