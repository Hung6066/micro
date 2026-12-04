import { HttpBackend, HttpClient, HttpErrorResponse, HttpEvent, HttpInterceptorFn, HttpRequest } from "@angular/common/http";
import { InjectionToken, inject } from "@angular/core";
import { Observable, catchError, from, switchMap, throwError } from "rxjs";
import { HisHopeI18nService } from "@his-hope/frontend-foundation/i18n";
import { OperatorConfirmService } from "../services/operator-confirm.service";

/** Full-page navigation to the sign-in form; a token so specs can observe it. */
export const SIGNATURE_SIGN_IN_NAVIGATOR = new InjectionToken<(url: string) => void>("SIGNATURE_SIGN_IN_NAVIGATOR", {
  providedIn: "root",
  factory: () => (url: string) => window.location.assign(url),
});

/** Header carrying the signer's reason (percent-encoded so Vietnamese text fits in a header). */
export const SIGNATURE_REASON_HEADER = "X-Signature-Reason";

interface SignatureProblem {
  errorCode?: string;
  signatureMeaning?: string;
  signatureAction?: string;
  entityType?: string;
  maxAuthAgeMinutes?: number;
}

/**
 * Electronic signatures (plan 2.1). GMP decisions (lot release, deviation approval, recipe approval ...)
 * answer 428 until they carry a reason and the user signed in within the last few minutes:
 * - signature_reason_required: ask for the reason (with the meaning of the signature) and resend;
 * - signature_reauthentication_required: explain, then send the user through a fresh sign-in
 *   (Account/Login?prompt=login). Back in the app they repeat the action within the time window;
 * - signature_mfa_required (Manufacturing:Signatures:RequireMfa): the same fresh sign-in, explaining that
 *   it must use a second factor or passkey, which has to be set up first.
 */
export const electronicSignatureInterceptor: HttpInterceptorFn = (req, next) => {
  const confirm = inject(OperatorConfirmService);
  const i18n = inject(HisHopeI18nService);
  const bff = new HttpClient(inject(HttpBackend));
  const navigate = inject(SIGNATURE_SIGN_IN_NAVIGATOR);

  const handle = (request: HttpRequest<unknown>, attempt: number): Observable<HttpEvent<unknown>> =>
    next(request).pipe(
      catchError((error: unknown) => {
        const problem = error instanceof HttpErrorResponse && error.status === 428 ? (error.error as SignatureProblem | null) : null;
        if (!problem?.errorCode || attempt > 2) return throwError(() => error);

        if (problem.errorCode === "signature_reason_required") {
          const meaning = problem.signatureMeaning ?? "";
          return from(confirm.ask({
            title: i18n.t("operator.signature.title", "Electronic signature") + (meaning ? `: ${meaning}` : ""),
            message: i18n.t(
              "operator.signature.message",
              "Your name, the time, this meaning and your reason are recorded with the decision and cannot be changed.",
            ),
            confirmLabel: i18n.t("operator.signature.sign", "Sign"),
            reason: "required",
          })).pipe(
            switchMap((answer) => {
              if (!answer.confirmed) return throwError(() => error);
              return handle(request.clone({ setHeaders: { [SIGNATURE_REASON_HEADER]: encodeURIComponent(answer.reason) } }), attempt + 1);
            }),
          );
        }

        if (problem.errorCode === "signature_reauthentication_required" || problem.errorCode === "signature_mfa_required") {
          const minutes = problem.maxAuthAgeMinutes ?? 5;
          const mfa = problem.errorCode === "signature_mfa_required";
          return from(confirm.ask({
            title: mfa
              ? i18n.t("operator.signature.mfaTitle", "Sign in with MFA to sign")
              : i18n.t("operator.signature.reauthTitle", "Sign in again to sign"),
            message: mfa
              ? i18n.t(
                "operator.signature.mfaMessage",
                "A signature needs a sign-in with a second factor (authenticator code or passkey). Set up MFA in your account if you have not, sign in again using it, then repeat the action.",
              )
              : i18n
                .t("operator.signature.reauthMessage", "A signature needs a sign-in from the last {{minutes}} minutes. After signing in, repeat the action.")
                .replace("{{minutes}}", String(minutes)),
            confirmLabel: i18n.t("operator.signature.reauthConfirm", "Sign in again"),
          })).pipe(
            switchMap((answer) => {
              if (answer.confirmed) startFreshSignIn(bff, navigate);
              return throwError(() => error);
            }),
          );
        }

        return throwError(() => error);
      }),
    );

  return handle(req, 0);
};

/** Sends the browser through IdentityService's sign-in form even though a session exists, then back here. */
function startFreshSignIn(bff: HttpClient, navigate: (url: string) => void): void {
  const here = `${window.location.pathname}${window.location.search}`;
  const callbackRoute = `${window.location.origin}/auth/login?returnUrl=${encodeURIComponent(here)}`;
  const fallback = new URL(`${window.location.origin}/Account/Login`);
  fallback.searchParams.set("prompt", "login");
  fallback.searchParams.set("returnUrl", callbackRoute);
  fallback.searchParams.set("spaOrigin", window.location.origin);
  bff
    .post<{ loginRequest?: unknown }>("/api/v1/auth/login-requests", { returnUrl: callbackRoute }, { withCredentials: true })
    .subscribe({
      next: (response) => {
        const id = response?.loginRequest;
        if (typeof id !== "string" || !/^[A-Za-z0-9_-]{16,64}$/.test(id)) {
          navigate(fallback.toString());
          return;
        }
        const url = new URL(`${window.location.origin}/Account/Login`);
        url.searchParams.set("prompt", "login");
        url.searchParams.set("login_request", id);
        navigate(url.toString());
      },
      error: () => navigate(fallback.toString()),
    });
}
