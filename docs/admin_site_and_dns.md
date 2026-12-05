# Admin site and built-in DNS (2026-12-04)

## First start

1. Start the server as usual. The console prints a **setup code** once. The code is also saved in
   `data/setup-code.txt` next to the server executable.
2. Open `https://<server-ip>:8443/`. Plain `http://<server-ip>:8077/` redirects there.
   - The certificate is self-signed, so the browser warns once. Accept the warning.
3. Enter the setup code and create the **owner** account. The setup file is deleted afterwards.

Everything the server keeps is in `data/` next to the executable. Use `--data-dir <path>` to keep it
elsewhere.

| file | contents |
|---|---|
| `settings.json` | all settings below |
| `admins.json` | admin accounts (PBKDF2-SHA256 hashes) |
| `admin-cert.pfx` | self-signed HTTPS certificate |
| `acme/` | Let's Encrypt account key, certificate and key |

On Linux these files are chmod 600. Debug and Release builds have separate `data/` folders, so each
needs its own setup.

## Pages

- **Lobbies:** live games with state (PRE_GAME, IN_GAME, MIGRATING), host, players and slots.
  - Admins can **Remove** a player from a game (REAS PLAYER_KICKED). Removing the host starts a host
    migration, the same as when a host leaves.
  - Admins can **Close game**: everyone gets PlayerRemoved(GAME_DESTROYED) and then GameRemoved.
  - Playgroups (parties) are listed underneath.
- **Players:** everyone who has logged in since the server started, with PSN name, PSN user id, IP,
  current game or party, and last login.
  - Actions: Disconnect, Ban (also disconnects), Allow.
  - The page also edits the ban and allow lists.
- **Blaze log:** the live traffic feed plus the server log.
  - Filter by text, player, kind and level.
  - Click a traffic row for hex and decoded TDF.
  - DNS lines are left out here because they have their own tab.
- **DNS log:** every query, with client, type, name, result and time taken.
  - Results: Override, Relay, Refused, RateLimited, Truncated, Failed.
  - Shows counters since start.
- **PS3 setup:** which DNS address to set on the PS3, plus the AdGuard/Pi-hole alternative.
- **Settings:** player access, DNS and the admin site.
- **Accounts:** change your own password. Owners can add accounts, change roles, reset passwords and
  delete accounts.

Roles:
- **Owner:** everything.
- **Admin:** lobbies, players, bans, DNS and player-access settings.
- **Viewer:** read only.

Every admin action is written to the server log as `[Admin] ...`.

## Security

- **Admin site over HTTPS only** (TLS 1.2/1.3). Plain HTTP redirects to it. The game's own HTTP paths
  (`/qos`, `/redirector`, `/game`) stay plain HTTP with no login, because the PS3 needs them that way.
- **Who can reach the admin site** (`AllowFrom`):
  - `Local`: this machine only.
  - `Private` (default): this machine, RFC 1918 LAN addresses and VPN ranges (10/8, 172.16/12,
    192.168/16, 100.64/10 for Tailscale, IPv6 ULA).
  - `Any`.
  - Anyone else gets a 404. On a VPS, `Private` means the admin site is reachable only over the VPN.
  - The settings page refuses a change that would lock out the address making it.
- **Login:**
  - The cookie is HttpOnly and SameSite=Strict, lasts 12 h, and renews while in use.
  - Changing a password, or an account's role, signs that account out everywhere.
  - Locking: 5 failures for one name from one address, or 20 failures from one address, lock out for
    10 minutes. A stranger therefore can't lock a real admin out from somewhere else.
- **Other protections:**
  - State-changing API calls must carry the `X-RM: 1` header, which blocks CSRF.
  - The live WebSocket checks Origin.
  - Responses carry CSP, X-Frame-Options DENY and nosniff. HSTS is sent when the certificate is not
    self-signed.
  - "Hide player IP addresses" masks IPs on the pages and in the live feed.

### HTTPS certificate

| mode | what happens |
|---|---|
| SelfSigned (default) | Made on first start for localhost, the machine name and the LAN IP. It is remade when the LAN IP changes or the certificate is within 30 days of expiry. |
| File | Your own `.pfx` (with password), or a PEM certificate plus key. |
| LetsEncrypt | Requested and renewed automatically with ACME HTTP-01. The server listens on port 80 for the challenge, and the self-signed certificate is served until the first certificate arrives. Needs a domain pointing at the server, port 80 reachable from the internet, and "accept terms" ticked. Renewal is checked every 12 h, and a certificate is renewed when it has less than 30 days left. Untested against the real CA so far: try the staging CA first. |

Certificates are swapped live. Changing the ports, or switching Let's Encrypt on or off, needs a
restart, because those change which ports are listened on.

## Who can play (PlayerAccess)

Players never register.
- Their identity comes from the PSN ticket in the Blaze login.
- If the ticket can't be read, the client IP is used instead.

| mode | effect |
|---|---|
| Open (default) | Anyone who can reach the server plays. |
| BanList | Everyone except entries on the ban list. |
| AllowList | Only entries on the allow list (and never banned ones). |

- **Entry formats:** a PSN name (`SomePlayer_123`), `id:<PSN user id>` or `ip:<address>`.
- **Banning while in Open mode** switches the mode to BanList automatically, so the ban takes effect.
- **A refused login** gets a Blaze error reply with code 0x0001, the generic error.
  - Fuse's `AUTH_ERR_BANNED` value is not confirmed, so the console probably shows a generic
    connection failure.

## Built-in DNS server

- **What it answers:**
  - Names on the override list (default `*.ea.com`) get this server's advertised address. Only A
    records are answered; other types get an empty answer.
  - All other names are relayed to the upstreams (default 8.8.8.8, then 4.2.2.1). The answer is
    passed back unchanged, over UDP and TCP.
- **Override entries:** `name=1.2.3.4` sends one name somewhere else.
- **Modes:**

| mode | relays for | guards |
|---|---|---|
| Auto (default) | Lan if this machine's address is private, Public otherwise | (as chosen) |
| Lan | local and VPN clients only. Strangers get REFUSED, so a port 53 opened by accident is harmless. Overrides are answered for anyone. | none |
| Public | anyone | per-client rate limit (20 q/s sustained, burst 40; over the limit, queries are dropped silently), ANY queries refused, UDP answers over 512 bytes replaced by "truncated, retry over TCP" |

- **Why the Public guards:** without them, a public relay can be used to amplify DDoS attacks
  against third parties. Spoofed UDP queries make large answers land on a victim. TCP can't be
  spoofed.
- **Starting it:**
  - It binds port 53 on all addresses.
  - If the port is taken, or not allowed (Linux without root or `CAP_NET_BIND_SERVICE`), it logs a
    warning and the rest of the server runs normally. Settings and the DNS log show the reason.
  - Windows asks for a firewall permission the first time.
- **Command-line options:** `--no-dns` to skip it, `--dns-port <n>` for a different port.

### Verified 2026-12-04 (test instance on spare ports)

- **DNS:**
  - Override A answered with the LAN IP, and AAAA for an overridden name came back NODATA.
  - Relays worked over UDP and TCP.
  - Public mode: TXT google.com (1176 bytes) came back with TC set over UDP and in full over TCP. ANY
    was REFUSED. Queries over the rate limit were dropped.
- **Web:**
  - HTTP redirected to HTTPS, while `/qos` stayed on HTTP.
  - Without a login, the API returned 401 and pages redirected to the login page.
  - A POST without `X-RM` got 403.
  - A wrong setup code was refused, and the right one created the owner. A second setup attempt was
    refused.
  - Viewers were refused for stop and admin management.
  - Ban auto-switched Open to BanList.
  - The lockout started after 5 failures.
  - Settings PUT applied the DNS mode live.
- **Harness:**
  - A banned login got an error reply.
  - The lobby snapshot was correct.
  - Removing the host migrated the game to the client (0x46, then 0x28 REAS 8).
  - Closing the game sent 0x28 REAS 4, then 0x10.

## Command-line additions

```
--http-port <n>          HTTP port (game + redirect), default 8077 (old name --dashboard-port still works)
--https-port <n>         admin site, default 8443
--no-dns / --dns-port <n>
--data-dir <path>
--blaze-ports <a,b,..>   Blaze TLS ports (default 42127,44125,443,10025,10041)
```
