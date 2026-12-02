FROM openfga/openfga:v1.23.0@sha256:2a1b4ef95f2f27e6d420f11cf14390b4f537e699de8d18b6a07d8b355e11cf02 AS upstream
FROM alpine:3.22
# Upgrade base packages first: supply-chain admission blocks fixable HIGH findings
# (e.g. OpenSSL 3.5.9-r0, CVE-2026-107494 / CVE-2026-124709, fixed in 3.5.10-r0).
RUN apk upgrade --no-cache && apk add --no-cache ca-certificates postgresql-client
COPY --from=upstream /openfga /usr/local/bin/openfga
COPY docker/openfga/entrypoint.sh /usr/local/bin/openfga-entrypoint
RUN sed -i 's/\r$//' /usr/local/bin/openfga-entrypoint && chmod 0555 /usr/local/bin/openfga-entrypoint
USER 10001:10001
EXPOSE 8080 8081
ENTRYPOINT ["/usr/local/bin/openfga-entrypoint"]
