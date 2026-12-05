FROM node:22-alpine AS build
WORKDIR /workspace

COPY package.json package-lock.json ./
COPY shared/frontend-foundation/package.json shared/frontend-foundation/ng-package.json ./shared/frontend-foundation/
COPY shared/frontend-foundation/tsconfig.lib.json ./shared/frontend-foundation/
COPY manufacturing-buyer-app/package.json ./manufacturing-buyer-app/
# Workspace manifests only, so npm ci stays cached when shared/ sources change.
COPY shared/mobile-foundation/package.json ./shared/mobile-foundation/
COPY shared/mobile-foundation/angular/package.json ./shared/mobile-foundation/angular/

# The foundation packages have `prepare` hooks that npm runs even with --ignore-scripts.
# Sources are not copied yet; frontend-foundation is built once below and this app
# does not use mobile-foundation.
RUN npm pkg delete scripts.prepare --workspace @his-hope/frontend-foundation \
 && npm pkg delete scripts.prepare --workspace @his-hope/mobile-foundation
RUN --mount=type=cache,target=/root/.npm npm ci --legacy-peer-deps --ignore-scripts

COPY shared /workspace/shared
COPY manufacturing-buyer-app /workspace/manufacturing-buyer-app
RUN rm -rf /workspace/shared/frontend-foundation/dist && npm run build:shared
WORKDIR /workspace/manufacturing-buyer-app
RUN rm -rf .angular/cache && npx ng build --configuration=production

FROM ghcr.io/nginx/nginx-unprivileged:1.30.7-alpine3.24-slim@sha256:8432c57ac86f178741af2b89948bd9087cb9df1c415bc1ab4d23735c4f0e3e61 AS final
USER root
# The pinned base ships OpenSSL 3.5.9-r0 (CVE-2026-107494, CVE-2026-124709, HIGH, fixed in 3.5.10-r0);
# BusyBox 1.37.0-r31 (busybox, busybox-binsh, ssl_client) has CVE-2026-140044 (HIGH, fixed in 1.37.0-r32).
# supply-chain admission blocks fixable HIGH findings, so take the patched packages until the base image moves.
RUN apk upgrade --no-cache libcrypto3 libssl3 busybox busybox-binsh ssl_client
RUN mkdir -p /etc/nginx/templates
COPY --from=build /workspace/manufacturing-buyer-app/dist/manufacturing-buyer-app/browser /usr/share/nginx/html
COPY manufacturing-buyer-app/nginx.conf /etc/nginx/templates/default.conf.template
COPY manufacturing-buyer-app/runtime-config.openship.js.template /etc/nginx/runtime-config.openship.js.template
COPY --chmod=755 manufacturing-buyer-app/docker-entrypoint.sh /usr/local/bin/buyer-entrypoint
# Rendered at start: the DNS resolver and gateway host differ between Docker and K3s.
RUN rm -f /etc/nginx/conf.d/default.conf \
    && ln -s /tmp/default.conf /etc/nginx/conf.d/default.conf
USER 101
ENTRYPOINT ["/usr/local/bin/buyer-entrypoint"]
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --retries=3 CMD wget -q -O /dev/null http://127.0.0.1:8080/health || exit 1
