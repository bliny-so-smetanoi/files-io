#!/bin/bash
# Runs ON the API host (as root, via deploy/scripts/ssm-run.sh). One-time TLS bootstrap plus idempotent re-run.
#
#   setup-nginx-tls.sh <api-domain> [acme-email]
#
# Without an email the ACME account is registered anonymously (Let's Encrypt no longer sends expiry
# emails; renewal is automatic via the systemd timer below). Running this script accepts the
# Let's Encrypt Subscriber Agreement (--agree-tos) on behalf of the operator.
#
# Prerequisites: the api.<domain> A record resolves to this instance's Elastic IP, port 80 is open,
# and files-io-api.conf.template was shipped to /opt/files-io/ (ssm-run.sh --file).
# Order matters: Nginx cannot load the HTTPS server block before the certificate exists, so the
# certificate is obtained with an HTTP-only configuration first.
set -euo pipefail

DOMAIN="${1:?usage: setup-nginx-tls.sh <api-domain> [acme-email]}"
EMAIL="${2:-}"
TEMPLATE=/opt/files-io/files-io-api.conf.template
SITE=/etc/nginx/conf.d/files-io-api.conf
WEBROOT=/var/www/letsencrypt

log() { echo "[tls] $(date -u +%FT%TZ) $*"; }

[[ "$DOMAIN" =~ ^[a-z0-9.-]+$ ]] || { log "invalid domain"; exit 1; }
[ -f "$TEMPLATE" ] || { log "missing $TEMPLATE"; exit 1; }
install -d -m 0755 "$WEBROOT"

# Certbot is not packaged for AL2023; the recommended way is an isolated virtualenv.
if ! command -v certbot >/dev/null 2>&1; then
  log "installing certbot"
  dnf -y install python3 augeas-libs
  python3 -m venv /opt/certbot
  /opt/certbot/bin/pip install --quiet --upgrade pip
  /opt/certbot/bin/pip install --quiet certbot
  ln -sf /opt/certbot/bin/certbot /usr/bin/certbot
fi

if [ ! -f "/etc/letsencrypt/live/${DOMAIN}/fullchain.pem" ]; then
  log "phase 1: HTTP-only configuration for the ACME challenge"
  cat > "$SITE" <<EOF
server {
    listen 80;
    listen [::]:80;
    server_name ${DOMAIN};
    server_tokens off;
    location /.well-known/acme-challenge/ { root ${WEBROOT}; }
    location / { return 503; }
}
EOF
  nginx -t
  systemctl reload nginx

  log "requesting certificate for ${DOMAIN}"
  if [ -n "$EMAIL" ]; then
    contact=(--email "$EMAIL" --no-eff-email)
  else
    contact=(--register-unsafely-without-email)
  fi
  certbot certonly --webroot -w "$WEBROOT" -d "$DOMAIN" \
    "${contact[@]}" --agree-tos --non-interactive \
    --key-type ecdsa
fi

log "phase 2: full HTTPS configuration"
sed "s/__API_DOMAIN__/${DOMAIN}/g" "$TEMPLATE" > "${SITE}.new"
mv "${SITE}.new" "$SITE"
nginx -t
systemctl reload nginx

log "enabling automatic renewal"
cat > /etc/systemd/system/certbot-renew.service <<'EOF'
[Unit]
Description=Renew Let's Encrypt certificates

[Service]
Type=oneshot
ExecStart=/usr/bin/certbot renew --quiet --deploy-hook "systemctl reload nginx"
EOF
cat > /etc/systemd/system/certbot-renew.timer <<'EOF'
[Unit]
Description=Twice-daily certificate renewal check

[Timer]
OnCalendar=*-*-* 03,15:00:00
RandomizedDelaySec=1h
Persistent=true

[Install]
WantedBy=timers.target
EOF
systemctl daemon-reload
systemctl enable --now certbot-renew.timer

certbot renew --dry-run --quiet && log "renewal dry run passed"
log "done: https://${DOMAIN}"
