# Host leaves a co-op game: what happened and what Fuse expects

Log: `src\RestlessMoon.Server\bin\Debug\net8.0\logs\restlessmoon-20261203-190539.log`. This was the Debug build.
The Release log folder has nothing newer than 2026-12-02.

## The session (2026-12-03, local time)

- **Host (kit .59):** KazeEternal, BlazeId 1000, connection 0ecc1f73.
- **Client (kit .58):** Player2, BlazeId 1001, connection 29b865b1.
- **Identity:** both logins parsed the PSN ticket, so the user is keyed by the PSN user_id.

### Creating the game and the client joining

| time | what |
|---|---|
| 23:48:51 | Host: createGame → GID 1, then NotifyGameSetup, finalize, advanceGameState PRE_GAME |
| 23:49:34 | Client: logs in and creates its own playgroup 2 |
| 23:49:35.09 | Client: **joinGame (0x09)** with GID 1, JMET 4, SLOT 1, USER blank. This was a direct join, not through lookupUser. We replied {GID 1, JGS 0}, sent NotifyGameSetup (1040 bytes) to the client and NotifyPlayerJoining (0x15) to the host. |
| 23:49:38.9 | Both sides: updateMeshConnection (STAT 2). We sent NotifyGamePlayerStateChange (0x74) and NotifyPlayerJoinCompleted (0x1E). |
| 23:49:54.73 | Client: destroys its own playgroup 2 (PlayGroups cmd 2). It never joins the host's playgroup 1. |
| 23:51:05.88 | Host: advanceGameState IN_GAME (131), load_state 1 then 2, playgroup status=G. Both send loading=0. **The stage is played.** |
| 23:49–23:57 | Both: AssociationLists cmd 4 every ~minute (host sends 2464 bytes, client 116). There is no handler; we reply empty-success. |

### The host leaves (23:56:05)

The host did **not** lose its connection. It left the game deliberately (back to the menu) with
**removePlayer (0x0B)**: `BTPL (0,0,0) CNTX 0 GID 1 PID 1000 REAS 6 (PLAYER_LEFT) SCTX ""`.

Our cleanup treated a host leaving as the end of the game:
1. To both players, **NotifyPlayerRemoved (0x28)** `8EED3800 009E9900 0001C299 0000A80F CA587300 06` = {CNTX 0, GID 1, PID 1000, REAS 6}
2. **Game destroyed.** To the client, **NotifyGameRemoved (0x10)** `9E990000 01CA5873 0003` = {GID 1, REAS 3 HOST_LEAVING}
3. The host's playgroup 1 stayed up. The host set status=M and submitted its game report.

What the client did next:
- It sent updateMeshConnection twice (23:56:05.89 and 06.11) for GID 1 with target PID 1000 STAT 0 (DISCONNECTED).
- After that it sent only AssociationLists cmd 4 (23:56:08, 23:57:02) and pings. It sent no leaveGame and no destroy, and never returned to the menu.
- At 23:57:02 the host's connection closed (TLS). Cleanup destroyed playgroup 1. The client was not a member, so it was not told.

The client never recovered. It got "game removed" while it was still in the middle of a stage, and
it apparently has no path from there back to the menu.

## What the EBOOT says about host migration

Fuse supports it, and the game asked for it:

- **Strings:**
  - "[GAME] host migration not supported as it is turned off for this game."
  - "HostMigratable = %d"
  - SessionBlaze::HandleHostMigration / onHostMigrationStarted / onHostMigrationEnded
  - "waiting for Blaze host migration"
  - "destroyGame GAME_DESTROYED_NO_VIABLE_HOST"
  - the in-game "Host has migrated." event (HostMigratedEvent)
  - [CANA] migrateTopologyHost / migratePlatformHost
- **GSET from createGame = 284 = 0x11C.** If the BlazeSDK 3 GameSettings bit order applies (0 openToBrowsing, 1 openToMatchmaking,
  2 openToInvites, 3 openToJoinByPlayer, **4 hostMigratable**, 5 ranked, …, 8 joinInProgressSupported), then
  **hostMigratable is set**. That bit order comes from the SDK and is **not confirmed** from this EBOOT.
- **Enums (EBOOT string tables, in order):**
  - GameDestructionReason: SYS_GAME_ENDING 0, SYS_CREATION_FAILED 1, SYS_GAME_RECREATE 2, **HOST_LEAVING 3**, HOST_INJECTION 4, HOST_EJECTION 5, LOCAL_PLAYER_LEAVING 6
  - PlayerRemovedReason: PLAYER_JOIN_TIMEOUT 0, PLAYER_CONN_LOST 1, BLAZESERVER_CONN_LOST 2, MIGRATION_FAILED 3, GAME_DESTROYED 4, GAME_ENDED 5, PLAYER_LEFT 6, GROUP_LEFT 7, PLAYER_KICKED 8, PLAYER_KICKED_WITH_BAN 9, PLAYER_JOIN_FROM_QUEUE_FAILED 10, PLAYER_RESERVATION_TIMEOUT 11, HOST_EJECTED 12
  - HostMigrationType: TOPOLOGY_HOST_MIGRATION 0, PLATFORM_HOST_MIGRATION 1, TOPOLOGY_PLATFORM_HOST_MIGRATION 2
- **Ids and layouts (member tables):**
  - notification **0x46 NotifyHostMigrationStart** { GID u64, HOST BlazeId, PMIG enum HostMigrationType, SLOT u16 }
  - notification **0x3C NotifyHostMigrationFinished** { GID }
  - notification 0x47 NotifyPlatformHostInitialized { GID, PHST u16 }
  - command **0x18 updateGameHostMigrationStatus** { GID u64, MTYP enum HostMigrationType }. The new host sends this when it is done.
  - command 0x17 migrateGame { GID, HOST }. The client can ask for a particular new host.
  - NotifySelectedAsHost { GID }. Its notification id is not in our id table.

## Confirmed from the EBOOT (2026-12-04)

- **hostMigratable is GameSettings bit 0x10.** The game's debug dump (FUN_0059a030, the "HostMigratable = %d, Ranked = %d"
  line) prints `(settings & 0x10) == 0x10` and `(settings & 0x20) == 0x20` (Ranked). GSET 0x11C has 0x10 set, so
  **Fuse's co-op game is host-migratable.**
- **onNotifyHostMigrationStart** (FUN_009f5ab0 → FUN_009e8d78) reads GID (+0x10), HOST (+0x18), PMIG (+0x08)
  and SLOT (+0x20). These offsets match the member table. PMIG 1 or 2 migrates the platform host, and PMIG 0 or 2
  migrates the topology host to HOST. **PMIG 2 (TOPOLOGY_PLATFORM) does both.**
- **GameState:** MIGRATING = 5. The rest of the enum is unchanged.
- **The remaining layouts match** what is listed above (0x3C {GID}, 0x47 {GID, PHST}, cmd 0x18 {GID, MTYP},
  cmd 0x17 {GID, HOST}). No differences found.

## Implemented (2026-12-04)

**GameManager (`BlazeDispatcher.GameManager.cs`):**
- **Host leaves (removePlayer) or drops, with other players left, in a migratable game:**
  1. Pick the lowest-slot remaining player as the new host.
  2. Set THST/PHST (HPID and HSLT) and ADMN to the new host. Remember the current GSTA, then set it to MIGRATING.
  3. **NotifyHostMigrationStart** {GID, HOST, PMIG 2, SLOT} goes to the players who stay.
  4. **NotifyPlayerRemoved** {old host, REAS 6 PLAYER_LEFT, or 1 PLAYER_CONN_LOST} goes to everyone, the old host included.
- **updateGameHostMigrationStatus (0x18):** reply empty, restore the remembered GSTA, then send **NotifyHostMigrationFinished** {GID}
  and **NotifyGameStateChange** {GID, restored GSTA}.
- **migrateGame (0x17):** reply empty, then run the same migration towards HOST. The old host stays in the game.
- **Migration timeout:** 30 s (`HostMigrationTimeout`). If no status update arrives in time, or the game isn't migratable,
  or the leaver was the last player, the game is destroyed:
  - every remaining player gets its own **NotifyPlayerRemoved {REAS 4 GAME_DESTROYED}**
  - then everyone gets **NotifyGameRemoved** {REAS 3 HOST_LEAVING, or 0 when the last non-host leaves}
- **Non-host leaving:** NotifyPlayerRemoved goes to everyone, the leaver included, and the game carries on.

**Pushes:** pushes to a connection are now written in order, through a per-connection queue (`BlazeConnection.EnqueuePush`).
Before, every push was its own Task.Run, so a migration's notifications could overtake one another.

**PlayGroups:** when the leader leaves and members remain, leadership goes to the lowest-slot member (PERM is set to leader) and
**NotifyLeaderChange (0x4F)** {HSID new slot, LID new leader, PGID} is sent. The group is no longer destroyed.

**AssociationLists cmd 4:** this is updateListMembers (UpdateListMembersRequest {BID, BIDL, LID, MUTA, VALA, VALD}). It now replies with
UpdateListMembersResponse {LMID = BIDL echoed, REM []}.

**SceNpId (EXBB):** it is now built to match what the client itself sends:
`name[16] 00000000 | domain(2) region(2) "ps3" 00 | 01 00…`.

## Verified on hardware (2026-12-04 evening)

Two PS3 kits: KazeEternal on .58, Player2 on .59.

- **Host quits mid-stage.** First attempt: the new host sat on "The host has stopped responding, please wait"
  forever.
  - Fuse's SessionBlaze waits until the new host is also the game's admin. It logs "Waiting for admin
    change to host."
  - Fix: the server sends NotifyAdminListChange (0xCA): OPER MIGRATED (ALST = new host, UID = old host),
    then OPER ADDED (ALST = UID = new host), right after NotifyHostMigrationStart.
  - It also waits for both updateGameHostMigrationStatus reports (MTYP 1 platform, MTYP 0 topology)
    before sending Finished. Fuse sends both within a millisecond.
  - After the fix, migration finished about 0.35 s after the host left.
- **Old host rejoins the migrated game.**
  - The joiner got the old host's own address in HNET and timed out after 45 s.
  - Fix: HNET now follows the host on migration (`UnionAsHnetList`). The rejoin connected in 8 s.
- **Host cable pulled.**
  - With no FIN arriving, the server never noticed. Fix: sessions idle for 45 s are closed
    (`BlazeSession.IdleTimeout`). Fuse pings every 15 s.
  - Disposing the connection did not unblock the read, because SslV3Stream did not close its socket.
    Fixed in SslV3Stream.Dispose. This also fixes the admin Disconnect button.
  - Result: the remaining kit reported the host lost about 20 s after the pull. The server timed out
    raven 45 s after its last packet, and migration finished 4 s later.
- **Also verified the same night:** PSN invite join, and an Echelon match through to the end of match and back
  to the lobby.

## Still open

- The cable-pull wait could be cut from about 45 s to about 20 s by acting on the remaining players'
  updateMeshConnection STAT 0 for the host.
- NotifyPlatformHostInitialized (0x47) is still not sent, and nothing has needed it so far.
