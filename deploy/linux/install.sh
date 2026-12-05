#!/usr/bin/env bash
# RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
# SPDX-License-Identifier: AGPL-3.0-or-later
# See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).
# RestlessMoon installer for Ubuntu 22.04/24.04. Run from the folder holding the
# published files and this script:  sudo ./install.sh <public-ip>
set -euo pipefail
IP="${1:-}"
[ -n "$IP" ] || { echo "usage: sudo ./install.sh <this server's public IP>"; exit 1; }
[ "$(id -u)" = 0 ] || { echo "run with sudo"; exit 1; }
HERE="$(cd "$(dirname "$0")" && pwd)"

echo "== .NET 8 ASP.NET Core runtime"
if ! dotnet --list-runtimes 2>/dev/null | grep -qE "Microsoft.AspNetCore.App (8|9|10|11)\."; then
  apt-get update
  # Ubuntu 22.04/24.04 ship 8.0; 26.04 ships 10.0 (the service rolls forward to it).
  if ! apt-get install -y aspnetcore-runtime-8.0 && ! apt-get install -y aspnetcore-runtime-10.0; then
    # Older Ubuntu (20.04) and some VPS images don't carry it: use Microsoft's installer.
    echo "Ubuntu's package isn't available here; installing .NET 8 with Microsoft's dotnet-install.sh"
    apt-get install -y curl ca-certificates libicu-dev || true
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
    bash /tmp/dotnet-install.sh --channel 8.0 --runtime aspnetcore --install-dir /usr/share/dotnet
    ln -sf /usr/share/dotnet/dotnet /usr/bin/dotnet
  fi
fi

echo "== service user and folders"
id restlessmoon >/dev/null 2>&1 || useradd --system --home /var/lib/restlessmoon --shell /usr/sbin/nologin restlessmoon
mkdir -p /opt/restlessmoon/logs /var/lib/restlessmoon
cp -r "$HERE"/app/. /opt/restlessmoon/
chown -R restlessmoon:restlessmoon /var/lib/restlessmoon /opt/restlessmoon/logs
chmod 700 /var/lib/restlessmoon

echo "== free port 53 (systemd-resolved's stub listener holds it)"
if systemctl is-active --quiet systemd-resolved; then
  mkdir -p /etc/systemd/resolved.conf.d
  printf '[Resolve]\nDNSStubListener=no\n' > /etc/systemd/resolved.conf.d/restlessmoon.conf
  ln -sf /run/systemd/resolve/resolv.conf /etc/resolv.conf   # this machine keeps resolving normally
  systemctl restart systemd-resolved
fi

echo "== firewall (ufw, if enabled)"
if command -v ufw >/dev/null && ufw status | grep -q "Status: active"; then
  ufw allow 42127/tcp comment 'RestlessMoon Blaze'
  ufw allow 53/udp comment 'RestlessMoon DNS'
  ufw allow 53/tcp comment 'RestlessMoon DNS'
  # The admin site (8443) stays closed: reach it through an SSH tunnel.
fi

echo "== systemd service"
sed "s/PUBLIC_IP/$IP/" "$HERE/restlessmoon.service" > /etc/systemd/system/restlessmoon.service
systemctl daemon-reload
systemctl enable --now restlessmoon
sleep 4
systemctl --no-pager --lines=0 status restlessmoon || true
echo
echo "Setup code for the first admin account:"
cat /var/lib/restlessmoon/setup-code.txt 2>/dev/null || echo "(not written yet; check: journalctl -u restlessmoon)"
echo
echo "Admin site: on your PC run  ssh -L 8443:127.0.0.1:8443 <user>@$IP  then open https://localhost:8443/"
