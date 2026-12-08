# Playing on RPCS3

RestlessMoon works with *Fuse* (BLUS31040) running on the [RPCS3](https://rpcs3.net) emulator. It needs RPCS3's
RPCN online service and a one-line game patch. Tested 2026-12-08: an RPCS3 player and a real PS3 were both signed in
to the same RestlessMoon server.

## 1. Network settings for Fuse

In RPCS3, right-click Fuse → **Change Custom Configuration** → **Network**:

| Setting | Value |
|---|---|
| Network status | Connected |
| DNS | the RestlessMoon server's IP |
| PSN status | RPCN |

Then set up an RPCN account under **Configuration → RPCN**. RPCN is RPCS3's free stand-in for PSN. Fuse needs a
signed-in PSN user, and RestlessMoon logs you in from the RPCN ticket.

## 2. The game patch

**The problem.** Fuse refuses to log in to EA with an RPCN ticket. It shows *"Could not sign in to Origin Account
(EA)"* and sends a logout.

**Why.** Fuse is rated M. Its EA login step (`LoginStateInitPS3`) reads the account-status field of the PSN ticket.
On real PSN that field holds the account holder's age, plus an age-verified flag. RPCN tickets leave the field empty,
and Fuse treats an empty field as under age.

**The fix.** The patch skips that one check. It changes `beq` to `b` at `0x00a40e58` in the BLUS31040 executable.

To install it:
1. Copy [`deploy/rpcs3/imported_patch.yml`](../deploy/rpcs3/imported_patch.yml) to RPCS3's `patches` folder, for
   example `rpcs3\patches\imported_patch.yml`.
   - If you already have an `imported_patch.yml`, append the `PPU-6fee…` block to it instead.
   - Don't put it in `patch.yml`: RPCS3 overwrites that file when it updates.
2. In RPCS3, right-click Fuse → **Manage Game Patches**. Tick **"RestlessMoon: allow RPCN sign-in (skip PSN age
   field check)"** and save.
3. Start Fuse and go online.

The patch only matches the BLUS31040 executable (PPU hash `6fee162e203f4d987915b182a30a1dc8856248b6`). Real PS3s
don't need it.

## Playing together with real PS3s

RPCS3 players (on RPCN) and PS3 players (on PSN) sign in to the same RestlessMoon server. They can't use each other's
friends lists or invites, because those go through PSN or RPCN, not through RestlessMoon.

- **Today:** RPCS3 players can play with other RPCS3 players through RPCN friends and invites. PS3 players can play
  with other PS3 players through PSN.
- **Mixing RPCS3 and PS3** needs RestlessMoon's matchmaking, which is in progress. Both sides then pick quick match,
  and the server puts them in the same game. See the README roadmap.
