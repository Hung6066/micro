import {

  ApplicationConfig,

  ErrorHandler,

  PLATFORM_ID,

} from "@angular/core";

import { DOCUMENT } from "@angular/common";

import { provideRouter } from "@angular/router";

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

import { environment } from "../environments/environment";



function defaultCustomerPortalRuntimeSource() {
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



export function createCustomerPortalRuntimeConfig(

  source = defaultCustomerPortalRuntimeSource(),

) {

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



const runtime = createCustomerPortalRuntimeConfig();



export const appConfig: ApplicationConfig = {

  providers: [

    {

      provide: HisHopeI18nService,

      useFactory: (document: Document, platformId: object) =>

        new HisHopeI18nService(document, platformId),

      deps: [DOCUMENT, PLATFORM_ID],

    },
    // Dictionaries are lazy chunks; wait for the active locale before first render.
    provideHisHopeI18n(),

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

    provideRouter(routes),

    provideAnimations(),

    provideHttpClient(

      withInterceptors([

        hisHopeCorrelationIdInterceptor,

        hisHopeInternationalizationInterceptor,

        hisHopeCookieSessionInterceptor,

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

        silentRenew: true,

        useRefreshToken: false,

        silentRenewUrl: runtime.silentRenewUrl,

        renewTimeBeforeTokenExpiresInSeconds: 120,

        secureRoutes: runtime.secureRoutes,

        maxIdTokenIatOffsetAllowedInSeconds:

          runtime.maxIdTokenIatOffsetInSeconds,

        logLevel: runtime.production ? 0 : 3,

        autoUserInfo: false,

      },

    }),

  ],

};

