#!/bin/sh
set -eu

resolver="$(awk '$1 == "nameserver" { print $2; exit }' /etc/resolv.conf)"
: "${NGINX_DNS_RESOLVER:=${resolver}}"
if [ -z "${OPENSHIP_API_GATEWAY_HOST:-}" ]; then
  if [ -n "${KUBERNETES_SERVICE_HOST:-}" ]; then
    # nginx resolvers ignore resolv.conf search domains: use the namespace FQDN.
    search_domain="$(awk '$1 == "search" { print $2; exit }' /etc/resolv.conf)"
    OPENSHIP_API_GATEWAY_HOST="micro-api-gateway${search_domain:+.${search_domain}}"
  else
    OPENSHIP_API_GATEWAY_HOST="api-gateway"
  fi
fi
export NGINX_DNS_RESOLVER OPENSHIP_API_GATEWAY_HOST

# OIDC_* (a client managed in IdentityService) wins over OPENSHIP_OIDC_* (a client OpenShip
# provisions per deployment), so moving the app to a named client needs no image change.
if [ -n "${OIDC_CLIENT_ID:-}" ]; then
  OPENSHIP_OIDC_CLIENT_ID="$OIDC_CLIENT_ID"
  [ -z "${OIDC_ISSUER:-}" ] || OPENSHIP_OIDC_ISSUER="$OIDC_ISSUER"
  [ -z "${OIDC_SCOPES:-}" ] || OPENSHIP_OIDC_SCOPES="$OIDC_SCOPES"
fi

if [ -n "${OPENSHIP_OIDC_CLIENT_ID:-}" ]; then
  : "${OPENSHIP_OIDC_ISSUER:=https://identity-api.nacoms.com.vn/}"
  : "${OPENSHIP_OIDC_SCOPES:=openid profile email roles hishop:permissions hishop:admin}"
  case "$OPENSHIP_OIDC_ISSUER" in https://*) ;; *) echo "OpenShip OIDC issuer must use HTTPS." >&2; exit 1 ;; esac
  for value in "$OPENSHIP_OIDC_ISSUER" "$OPENSHIP_OIDC_CLIENT_ID" "$OPENSHIP_OIDC_SCOPES"; do
    if ! printf '%s' "$value" | grep -Eq '^[A-Za-z0-9._:/ -]*$'; then
      echo "OpenShip OIDC runtime config contains unsupported characters." >&2
      exit 1
    fi
  done
  export OPENSHIP_OIDC_ISSUER OPENSHIP_OIDC_CLIENT_ID OPENSHIP_OIDC_SCOPES
  envsubst '${OPENSHIP_OIDC_ISSUER} ${OPENSHIP_OIDC_CLIENT_ID} ${OPENSHIP_OIDC_SCOPES}' \
    < /etc/nginx/runtime-config.openship.js.template \
    > /tmp/runtime-config.openship.js
else
  printf '%s\n' 'window.__HISHOPE_CONFIG__ = window.__HISHOPE_CONFIG__ || {};' \
    > /tmp/runtime-config.openship.js
fi

# CSP connect-src/form-action name exactly one other origin: IdentityService (OIDC discovery and
# sign-in redirects). Default to the issuer origin; OPERATOR_IDENTITY_ORIGIN overrides it.
if [ -z "${OPERATOR_IDENTITY_ORIGIN:-}" ]; then
  issuer="${OPENSHIP_OIDC_ISSUER:-https://identity-api.nacoms.com.vn/}"
  OPERATOR_IDENTITY_ORIGIN="$(printf '%s' "$issuer" | sed -E 's#^(https://[^/]+).*#\1#')"
fi
if ! printf '%s' "$OPERATOR_IDENTITY_ORIGIN" | grep -Eq '^https://[A-Za-z0-9.-]+(:[0-9]+)?$'; then
  echo "OPERATOR_IDENTITY_ORIGIN must be one https origin." >&2
  exit 1
fi
export OPERATOR_IDENTITY_ORIGIN

envsubst '${NGINX_DNS_RESOLVER} ${OPENSHIP_API_GATEWAY_HOST} ${OPERATOR_IDENTITY_ORIGIN}' \
  < /etc/nginx/templates/default.conf.template \
  > /tmp/default.conf

exec nginx -g 'daemon off;'
