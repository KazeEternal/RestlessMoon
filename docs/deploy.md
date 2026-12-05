# Deploying RestlessMoon

There are three kits, plus a container image. Download the kits from the
[Releases page](https://github.com/KazeEternal/RestlessMoon/releases). Check them against `SHA256SUMS.txt`, which
is attached to each release.

| kit | for |
|---|---|
| `restlessmoon-linux.tar.gz` | Ubuntu or Debian VPS or PC (x64 or arm64) |
| `restlessmoon-raspberrypi.tar.gz` | Raspberry Pi 3, 4 or 5, or Zero 2 W, running 64-bit or 32-bit Raspberry Pi OS |
| `restlessmoon-windows.zip` | Windows 10 or 11 PC |

All kits need the **ASP.NET Core runtime, version 8 or newer**. The server rolls forward to a newer major
version when 8 isn't installed.

What the PS3s need from the server:
- **DNS:** UDP and TCP port 53.
- **Blaze:** TCP port 42127.
- **Admin site:** port 8443 (HTTPS). Keep it private: use the LAN, a VPN, or an SSH tunnel.

## Linux VPS (verified on Ubuntu 26.04, 2026-12-05)

1. In the provider's firewall panel, open TCP 42127 and UDP/TCP 53.
2. Copy the kit to the server, then install it:
   ```
   scp restlessmoon-linux.tar.gz root@SERVER:/root/
   ssh root@SERVER
   tar xzf restlessmoon-linux.tar.gz && cd restlessmoon && bash install.sh SERVER_PUBLIC_IP
   ```
   `install.sh` does the following:
   - installs .NET: `aspnetcore-runtime-8.0`, then `-10.0`, and finally Microsoft's `dotnet-install.sh` if neither
     package is available;
   - creates the `restlessmoon` user;
   - turns off systemd-resolved's stub listener on port 53. The machine still resolves names normally.
   - adds ufw rules, if ufw is on;
   - installs and starts the sandboxed systemd service.

   The program lives in `/opt/restlessmoon`. Data is in `/var/lib/restlessmoon` (settings, admins, certificates,
   setup code). Logs are in `/opt/restlessmoon/logs`.
3. Admin site:
   ```
   ssh -L 8443:127.0.0.1:8443 root@SERVER
   ```
   Then open https://localhost:8443/ and use the setup code from `/var/lib/restlessmoon/setup-code.txt`.
4. Optional: turn on the firewall.
   ```
   ufw allow OpenSSH && ufw allow 42127/tcp && ufw allow 53 && ufw enable
   ```
5. On the PS3s, set Primary and Secondary DNS to the server's public IP.

Useful commands:
- `systemctl status restlessmoon`
- `journalctl -u restlessmoon -n 50`
- `systemctl restart restlessmoon`

## Raspberry Pi

This is the same as Linux, using the Pi's **LAN IP**: `bash install.sh 192.168.x.y`.
- Raspberry Pi OS has no .NET package, so the script uses Microsoft's installer. The Pi needs internet access.
- The **Pi Zero W, Zero and Pi 1 (ARMv6) can't run .NET**. Use a Pi 3 or newer, or a Zero 2 W.
- If AdGuard or Pi-hole is already on that Pi, it holds port 53. Either stop it, or add a DNS rewrite for
  `*.ea.com` to the Pi's IP there and run RestlessMoon without its own DNS. To do that, add `--no-dns` to
  `ExecStart` in `/etc/systemd/system/restlessmoon.service`.
- The admin site is reachable from the LAN at https://PI_IP:8443/.

Not yet tested on real Pi hardware.

## Windows

1. If needed, install the runtime: `winget install Microsoft.DotNet.AspNetCore.10`.
2. Unzip `restlessmoon-windows.zip`. You can run it in one of two ways:
   - **Try it:** double-click `start.bat`. It runs in that window and stops when you close it.
   - **Always on:** in an elevated PowerShell, run the command below. It adds firewall rules and a scheduled task
     that starts the server at boot as SYSTEM and restarts it if it stops.
     ```
     powershell -ExecutionPolicy Bypass -File .\install.ps1
     ```
     Add `-AdvertiseHost <ip>` if the PS3s should use an address other than the LAN IP.
3. Admin site: https://localhost:8443/. The setup code is in `data\setup-code.txt`.
4. Port 53: if Windows' Internet Connection Sharing (SharedAccess) holds `0.0.0.0:53`, the DNS server binds the
   LAN IP only. This was verified 2026-12-04.

To stop the always-on server, run `Stop-ScheduledTask RestlessMoon`. To remove it, run
`Unregister-ScheduledTask RestlessMoon`.

## Docker (any Linux host, x64 or ARM)

Each release is also published as a container image: `ghcr.io/kazeeternal/restlessmoon`. The tags are
`latest` and the version number, for example `0.1.0`.

```
docker run -d --name restlessmoon --restart unless-stopped   -p 53:53/udp -p 53:53/tcp -p 42127:42127 -p 127.0.0.1:8443:8443   -v restlessmoon-data:/data   ghcr.io/kazeeternal/restlessmoon --advertise-host SERVER_IP
```

- **`--advertise-host` is required.** Inside a container, the server can't see the host's real address. Use the IP
  that the PS3s reach: the LAN IP at home, or the public IP on a VPS.
- **Free port 53 first.** On Ubuntu, systemd-resolved's stub listener holds it. Turn it off the same way
  `deploy/linux/install.sh` does (`DNSStubListener=no`).
- **Admin site:** the command above publishes 8443 on 127.0.0.1 only. Open it on the server itself, or through an
  SSH tunnel. The setup code is in the logs: `docker logs restlessmoon`.
- **Settings, accounts and certificates** live in the `restlessmoon-data` volume, so they survive updates.
  - To update: `docker pull ghcr.io/kazeeternal/restlessmoon`.
  - Then remove the container and run the same `docker run` command again.
- Any other option from `--help` can go after the image name.

## Building the kits

```
deploy/build-kits.sh 0.1.0 artifacts
```

This builds all three kits and `SHA256SUMS.txt` into `artifacts/`. It needs the .NET 8 SDK or newer, and runs on
Linux, macOS, or Git Bash on Windows.

## Publishing a release (maintainers)

The workflow `.github/workflows/release.yml` runs when a version tag is pushed. It does two things:
- builds the kits and attaches them to a new GitHub Release, with notes generated from the commits;
- builds the container image for amd64, arm64 and arm/v7, and pushes it to GitHub Packages (ghcr.io).

```
git tag -a v0.1.0 -m "RestlessMoon 0.1.0"
git push github v0.1.0
```

To test the build without releasing, run the workflow by hand from the Actions tab. It builds the kits and
image, but doesn't publish anything.
