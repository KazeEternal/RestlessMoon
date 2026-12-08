<p align="center">
  <img src="docs/assets/banner.svg" alt="RestlessMoon: online co-op for Fuse (PS3), restored" width="100%"/>
</p>

> [!IMPORTANT]
> **Disclaimer.** RestlessMoon is an independent, non-commercial preservation project.
> - It is **not affiliated with, endorsed by or connected to Electronic Arts, Insomniac Games or Sony Interactive
>   Entertainment**.
> - It contains **no game files, no EA or Sony code, and no keys**. It was written from observing network traffic and
>   studying the game's behaviour, for interoperability with a game whose official online service has been shut down.
> - You need your own legitimate copy of *Fuse*.
> - Run it at your own risk. The software is provided **without any warranty** (see [LICENSE](LICENSE)).

# RestlessMoon 🌙

**A replacement online server for *Fuse* (Insomniac Games, 2013) on PlayStation 3.**

EA shut down the online servers Fuse used for matchmaking. Without them, the game can't find or join co-op
partners. RestlessMoon is an independent re-implementation of the parts of EA's **Blaze** server that Fuse
talks to. With it, Fuse's online co-op works again on real PS3 hardware.

---

## Status

**Tested on real PS3 hardware.** The game is Fuse BLUS31040, tested with two consoles, on a home server and on
an internet VPS.

| Feature | State |
|---|---|
| Going online (redirector, ProtoSSL handshake, PSN ticket login) | ✅ works |
| Parties (playgroups) and the friends list | ✅ works |
| Creating co-op games, and joining friends' games (party, friends list) | ✅ works |
| Campaign stages | ✅ works |
| Echelon mode, through to the end of the match and back to the lobby | ✅ works |
| PSN invites | ✅ works |
| Host migration when the host quits | ✅ works |
| Host migration when the host loses its connection (cable pulled) | ✅ works (takes about 45 s) |
| An old host rejoining the game it left | ✅ works |
| Built-in DNS server (no hosts file or Pi-hole needed) | ✅ works |
| Web admin site: lobbies, players, bans, live logs | ✅ works |
| AI assistants through MCP (off by default; [docs/mcp.md](docs/mcp.md)) | ✅ works |
| Quick match (matchmaking with strangers) | ✅ works: players searching at the same time are put in one game, a waiting player joins a new game that fits |
| Leaderboards and stat screens | ⏳ requests captured, not implemented (planned as an admin opt-in) |
| PS3 version on the RPCS3 emulator | ✅ connects and signs in, with RPCN and a one-line game patch ([docs/rpcs3.md](docs/rpcs3.md)) |
| RPCS3 and real PS3s in the same game | ✅ works through quick match (friends lists and invites don't cross between RPCN and PSN) |
| Xbox 360 version, on a real console | ❓ not investigated yet |
| Xbox 360 version, on the Xenia emulator | ❓ not investigated yet |
| Recompiled (static recompilation) ports of Fuse | ❓ not investigated yet |

Gameplay traffic goes **directly between the consoles** (peer-to-peer). The server only handles login,
parties and game management, so a small VPS or a Raspberry Pi is plenty.

---

## How it works

```
 PS3 ──DNS──> RestlessMoon DNS      *.ea.com → RestlessMoon's IP, everything else relayed
 PS3 ──TLS──> gosredirector.ea.com:42127    (RestlessMoon) → "your Blaze server is here"
 PS3 ──TLS──> Blaze on :42127               login, parties, games, host migration
 PS3 <──P2P UDP──> PS3                      the game itself, server not involved
```

- **DNS:** each PS3's DNS is set to the RestlessMoon server. Its built-in DNS answers EA's hostnames with its own
  address and passes every other lookup to a normal upstream DNS.
- **ProtoSSL:** Fuse uses EA's old *ProtoSSL* library over SSLv3. RestlessMoon has its own small SSLv3
  implementation. It presents a certificate built to pass the known signature check flaw in old ProtoSSL
  versions (see `src/RestlessMoon.ProtoSsl`), so no console modification is needed.
- **Blaze:** the server implements the Blaze components Fuse uses: Authentication, Util, UserSessions,
  GameManager, PlayGroups, AssociationLists, Stats and GameReporting. Requests it doesn't recognise get an empty
  success reply, so the game keeps going.

---

## Roadmap

**Done** (tested on PS3 hardware, December 2026):
- [x] ProtoSSL/SSLv3 handshake without modifying the console
- [x] Redirector, PSN-ticket login, user sessions
- [x] Parties (playgroups), friends list (association lists)
- [x] Game creation, joining, campaign stages and Echelon
- [x] PSN invites
- [x] Host migration (the host quits, or loses its connection), and the old host rejoining
- [x] Built-in DNS with LAN and public modes
- [x] Secure web admin site (accounts, lobbies, players, bans, live logs)
- [x] Deploy kits for a Linux VPS, Raspberry Pi and Windows
- [x] RPCS3 support through RPCN, with a game patch for Fuse's PSN age check ([docs/rpcs3.md](docs/rpcs3.md))
- [x] Quick match, including RPCS3 and PS3 players in one game
- [x] Crews and admin "place player" (admin site and MCP)
- [x] MCP endpoint for AI assistants ([docs/mcp.md](docs/mcp.md))

**Next:**
- [ ] **Crews on hardware:** test crews and "place player" with three consoles. Then check whether the in-game friends
  list can show crewmates (so a PS3 can join an RPCS3 friend directly).
- [ ] **Leaderboards and stat screens**, as an admin opt-in: keep per-player totals from match reports, and
  answer `FusePointsLB`.
- [ ] **Move to .NET 10** (.NET 8 is out of support; it already runs on 10 through roll-forward).
- [ ] **Faster recovery from a dropped connection:** act on the other players' "host lost" report instead of
  waiting 45 s.
- [ ] **Testing between different homes** over the internet (NAT combinations), and with more than two players.
- [ ] **Raspberry Pi hardware test** of the Pi kit.

**Exploring:**
- [ ] **Xbox 360 version:** how it reaches Blaze, and whether it can be redirected (it may need a modded
  console).
- [ ] **Xenia** (Xbox 360 emulator): whether the 360 version can reach RestlessMoon from Xenia's
  networking.
- [ ] **Recompiled ports** (static recompilation of Fuse): what their online code expects from the
  server.
- [ ] Other regions and versions of Fuse.

---

## Running a server

Download a ready-made kit from the **[Releases page](https://github.com/KazeEternal/RestlessMoon/releases)**, or
use the container image. Full instructions are in **[docs/deploy.md](docs/deploy.md)**.

| Platform | Kit | Notes |
|---|---|---|
| Linux VPS (Ubuntu or Debian) | `restlessmoon-linux.tar.gz` | `install.sh` sets up a sandboxed systemd service. Tested on Ubuntu 26.04. |
| Raspberry Pi 3, 4, 5 or Zero 2 W | `restlessmoon-raspberrypi.tar.gz` | Same installer. The Pi Zero/Zero W/Pi 1 can't run .NET. |
| Windows 10/11 | `restlessmoon-windows.zip` | `start.bat`, or `install.ps1` to start at boot. |
| Docker (x64 or ARM) | `ghcr.io/kazeeternal/restlessmoon` | Pass `--advertise-host <server IP>`. See the Docker section of the deploy guide. |

All kits need the **ASP.NET Core runtime 8 or newer**. The container image already includes it.

The server needs these ports reachable from the PS3s:

| Port | Use |
|---|---|
| 53 UDP+TCP | DNS |
| 42127 TCP | Blaze (TLS) |
| 8443 TCP | Admin site (HTTPS). **Keep private:** LAN, VPN or an SSH tunnel. |

### Setting up a PS3

*Settings → Network Settings → Internet Connection Settings → Custom → DNS: Manual*

Set **Primary and Secondary DNS** to the server's IP. Don't use a public DNS as Secondary, or the game may look
for EA's dead servers. Sign in to PSN, start Fuse and go online.

### First start

The server prints a **setup code** and saves it to `data/setup-code.txt`. Open the admin site and use the code
to create the owner account.

Details of the admin site and the DNS server are in [docs/admin_site_and_dns.md](docs/admin_site_and_dns.md).

---

## Admin site

The admin site is served over HTTPS and needs a login. It has these tabs:

- **Lobbies:**
  - Live games, players, host and state. You can remove a player, close a game, or place a player in a game.
  - Quick-match searches that are waiting.
  - **Crews:** groups of PSN and RPCN players that quick match keeps together, even in "Friends Can Join" lobbies.
- **Players:** everyone seen since start, with PSN name, IP and current game. You can disconnect, ban or allow.
- **Blaze log and DNS log:** live, filterable traffic. Click a message to see it decoded.
- **Settings:**
  - Player access: open, ban list or allow list.
  - DNS mode (`Lan`/`Public`), upstreams and overrides.
  - Certificate: self-signed, your own, or Let's Encrypt.
- **Accounts:** owner, admin and viewer roles.
- **AI assistants (MCP):** off by default. An owner can let an assistant such as Claude Code read the server's state and log, and with an admin token act on it. See [docs/mcp.md](docs/mcp.md).

Logins use PBKDF2 password hashes. The site has login lockout, CSRF protection and an address allow-list.

---

## Building from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download) or newer.

```
git clone https://github.com/KazeEternal/RestlessMoon.git
cd RestlessMoon
dotnet build RestlessMoon.slnx -c Release
dotnet run --project src/RestlessMoon.Server -c Release
```

Useful command-line options (`--help` lists them all):

```
--advertise-host <ip>   address the PS3s should connect to (default: detected LAN IP)
--data-dir <path>       settings, admin accounts, certificates (default: ./data)
--no-dns                don't run the built-in DNS server
--http-port / --https-port / --dns-port / --blaze-ports
```

### Project layout

| Project | Contents |
|---|---|
| `RestlessMoon.Server` | Entry point, admin web site (`Admin/`, `wwwroot/`), settings and runtime |
| `RestlessMoon.Blaze` | Blaze TCP server, sessions, and component handlers (`BlazeDispatcher.*.cs`) |
| `RestlessMoon.BlazeProtocol` | Packet framing and the TDF encoder/decoder |
| `RestlessMoon.ProtoSsl` | SSLv3 server and the ProtoSSL-compatible certificate |
| `RestlessMoon.Dns` | Override-and-relay DNS server |
| `RestlessMoon.Auth`, `RestlessMoon.Logging` | Support libraries |

---

## Documentation

These docs come from tracing real console traffic and the game's network code:

- [docs/deploy.md](docs/deploy.md): installing on Linux, Raspberry Pi and Windows.
- [docs/rpcs3.md](docs/rpcs3.md): playing on the RPCS3 emulator (RPCN setup and the game patch).
- [docs/admin_site_and_dns.md](docs/admin_site_and_dns.md): the admin site, security model and DNS modes.
- [docs/mcp.md](docs/mcp.md): connecting an AI assistant through MCP (tokens, tools, security).
- [docs/gamemanager_schema.md](docs/gamemanager_schema.md): GameManager messages as Fuse uses them.
- [docs/playgroups_schema.md](docs/playgroups_schema.md): parties (PlayGroups).
- [docs/host_disconnect.md](docs/host_disconnect.md): host migration, with the hardware test results.
- [docs/psn_invite_path.md](docs/psn_invite_path.md): how PSN invites reach a Blaze game.
- [docs/fuse_downloading_data_gate.md](docs/fuse_downloading_data_gate.md): what Fuse needs before it leaves
  the "downloading data" screen.

---

## Contributing

Help is welcome, especially in these areas:

- **Matchmaking:** GameManager startMatchmaking (0x0D) and cancelMatchmaking (0x0E) aren't handled yet.
- **Leaderboards and stats:** Fuse asks for `FusePointsLB` (Stats commands 0x0A, 0x12, 0x15, 0x16). Match reports
  are already captured.
- **Testing:** other regions or versions of Fuse, more players, and play over the internet between different
  homes.
- **Xbox 360:** how the 360 version reaches Blaze, and whether it can be redirected.
- **Xenia and recompiled ports:** how their networking reaches Blaze, and what they need from the server.

Please don't submit game files, EA or Sony keys, or decompiled game code.

---

## Legal

- *Fuse* is a trademark of its owners. EA, Blaze, PlayStation and PSN are trademarks of their respective owners.
  They are used here only to describe what this software is compatible with.
- RestlessMoon contains no copyrighted game code or assets. It was written to interoperate with a game whose
  official online service has been discontinued.
- You need your own legitimate copy of the game.

## License

**RestlessMoon** is copyright © 2026 **Kyle A. Peplow (KazeEternal/Cruxics)**. It is free software under the
**[GNU Affero General Public License v3.0](LICENSE)** or later.

- You may use, study, share and modify it.
- If you share it, or a modified version, it must stay under the same license, with its source code.
- If you run a **modified** version as a server other people use, you must offer them its source code (AGPL
  section 13).

[NOTICE.md](NOTICE.md) adds two terms under AGPL section 7:
- Keep the attribution "RestlessMoon by Kyle A. Peplow (KazeEternal/Cruxics)" in the source files and in the
  admin site's footer.
- Mark modified versions as modified.

Third-party components and credits: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Acknowledgments

- **Aim4kill**, for documenting the old ProtoSSL certificate-check flaw
  ([Bug_OldProtoSSL](https://github.com/Aim4kill/Bug_OldProtoSSL)). It makes connecting without modifying the
  console possible.
- **The Legion of the Bouncy Castle**, for [BouncyCastle](https://www.bouncycastle.org/csharp/) (MIT), used for
  certificate generation.
- The **.NET** team (MIT) and the **Ghidra** project (Apache-2.0).
- **Insomniac Games**, for making Fuse, and everyone keeping its community alive.
