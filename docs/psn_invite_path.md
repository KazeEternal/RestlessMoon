# Fuse PSN invite path (from the EBOOT)

Sources: Ghidra decompiles of FUN_005b3ce4, 005b4238, 005b3b0c, 005b66d8, 005b59c0, 005b586c, 004149e4,
005a2b00, plus EBOOT strings. "Confirmed" means read directly from the decompiled code. "Inferred" means
it is consistent with the code and with the logs, but was not traced end to end.

## Host side: sending the invite (FUN_005b3ce4 / FUN_005b4238)

1. The invite payload is built by FUN_005b3b0c into a 220-byte (0xDC) buffer that FUN_005b66d8 has
   zeroed first. **Confirmed.** How it is filled depends on the first byte of the active session
   descriptor (the session comes from FUN_005b58d4 / FUN_005b5924):
   - **Type 0 (Blaze session):** the descriptor is copied, then **8 bytes: a u64 read from offset 0x20 of
     the session object** (FUN_005b6784(buf, &u64, 8)).
   - **Type 2:** a 0x20-byte address block is copied, plus a flag byte.
2. The NP message attachment is 0x100 bytes: **[36-byte SceNpId of the sender, from
   sceNpManagerGetNpId] + [the 220-byte payload]**. **Confirmed.**
3. It is sent with sceNpBasicSendMessageGui (FUN_0113e8d0). The SceNpBasicMessageDetails are:
   - mainType 3 (INVITE), subType 1, msgFeatures 0xFFFF0002
   - npids = the selected friends (36 bytes each)
   - subject "Invite to Game (LOC)", body "%d has invited you to a game. (LOC)" (localised)
   - data = the 0x100 attachment

   **Confirmed.**
4. **The invite carries no GameManager or PlayGroups strings.** UUID, UKEY, PGID, XNNC, XSES and PSAS are
   not read anywhere on this path. **Confirmed** for FUN_005b3b0c.
   - The u64 is **inferred** to be the host's BlazeId.
   - Evidence: the only lookupUser kit 2 ever sent us carried ID = 1000, which is kit 1's BlazeId.

## Receiver side

1. "Accepting Invite" (FUN_004149e4) reads the received attachment through FUN_005b586c
   (sceNpBasicRecvMessageCustom path, FUN_005b40d0), then hands it to FUN_0061e900. **Confirmed**
   (call chain only).
2. The join itself runs through **SessionBlaze::LookupUserCallback** (FUN_005a2b00). **Confirmed:**
   - On success (`err == 0`) **and a non-null UserData**, it logs `joinGameByUser %s %s` using the
     **name at UserData+0x48** (USER.NAME), then calls GameManager joinGameByUser (FUN_009edda8). That
     sends **GameManager joinGame (0x09)** with the host user as the target.
   - On error, it logs the error and calls the failure callback with code 6. This is a clean failure.
3. So the client flow is: invite → **UserSessions lookupUser (0x0C) {ID = u64 from the invite}** →
   UserData → **joinGame by user (NAME)**. **Inferred** from 2 and from the logged lookupUser.

## What went wrong on 2026-12-02 (inferred)

- **00:20:59.68:** kit 2 sent lookupUser {ID 1000}. We answered **empty success**: no UserData, no USER.NAME.
  The callback then had either a null UserData (no join, no error) or a blank name. Nothing followed;
  kit 2 sent no joinGame.
- **~00:23:** the next invite crashed kit 2 before it sent us anything. My guess is that client-side
  state from the half-finished first attempt was reused (FUN_005a2b00 keeps a job handle at
  session+0x2E8), but that path is not traced.
- **The account clash was not caused by the server.** One PSN account signing in on both kits made
  PSN sign kit 1 out.

## Server changes made for this

- **UserSessions 0x0C lookupUser** now answers with a real `UserData { EDAT, FLGS, USER }`:
  - USER is a UserIdentification carrying the PSN online id as NAME, EXID set to the PSN account id,
    and EXBB set to a 36-byte SceNpId.
  - EDAT carries the host's IpPairAddress, BPS and QDAT.
  - An unknown user gets an error reply (err 1) instead of an empty success, so the client takes its
    clean failure path.
- **Persona:** the name is the ticket's online id. The user is keyed by the ticket's PSN user_id, with
  the client IP as a fallback when the ticket can't be parsed.
- The **playgroup UUID** and **game UUID** are now real GUIDs. I left XNNC and XSES empty, because they
  are not in the PS3 invite path.

## The Blaze friends list (AssociationLists) can't make friends joinable

Checked in the EBOOT on 2026-12-08. The question was whether crewmates could be added to the in-game friends list,
so that a PS3 player could join an RPCS3 friend directly.

- **Fuse's friends menu reads PSN only.** It uses the PS3 friend API (`friendapiprivps3`, `g_FriendList`, "friends menu of
  the XMB"). Presence, "join" and invites all go through PSN/NP.
- **Fuse only copies that list to Blaze.**
  - `AssocList::OnBlazeLogin` (0x590f94) calls getLists for `LIST_TYPE_FRIEND` (type 1).
  - fn 0x591124 then uploads the PSN friends with `setUsersToList`. This is the updateListMembers TYPE 1 traffic, with
    up to 33 members seen.
- **The Blaze copy is only read for leaderboards.** fn 0x5a90e4 hands it to the stats/leaderboard calls (friends view,
  centred view, range view). A debug dump (0x5998e4) prints it next to the PSN list.

So adding crewmates to the Blaze friends list would not let anyone join through the menu. At most, crewmates would
appear in a "friends" leaderboard once leaderboards exist. Crews work through quick match and the admin "place
player" action instead.
