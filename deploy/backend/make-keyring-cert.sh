#!/usr/bin/env bash
# Creates keyring.pfx (a 10-year self-signed certificate used only to encrypt the Data Protection key
# ring) and prints the two lines to paste into .env. Requires openssl.
set -euo pipefail
PASS=$(openssl rand -base64 24 | tr -d '/+=')
openssl req -x509 -newkey rsa:3072 -sha256 -days 3650 -nodes -subj "/CN=Cafe Kiosk key ring" \
  -keyout keyring.key -out keyring.crt 2>/dev/null
openssl pkcs12 -export -inkey keyring.key -in keyring.crt -out keyring.pfx -passout "pass:$PASS"
rm -f keyring.key keyring.crt
chmod 600 keyring.pfx
echo "KEYRING_CERT_BASE64=$(base64 -w0 keyring.pfx)"
echo "KEYRING_CERT_PASSWORD=$PASS"
echo "# Store keyring.pfx and the password somewhere safe (password manager / offline backup)." >&2
