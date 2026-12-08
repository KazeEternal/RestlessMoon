# GameManager (component 0x0004) — schema from Fuse's EBOOT

Source: Fuse (BLUS31040) EBOOT.elf, BlazeSDK 3.19.8.0. Command and notification ids come from the
component's id→name tables. Layouts come from each TDF class's member table (reached via vtable →
last slot → table address). Tags are listed in member-table order, which is also the wire order.
Type notes: `enum`/`u16`/`u32`/`u64`/`BlazeId`/`bool`/bitfield are all wire-type 0 (varint).

## Commands

| id | name | id | name |
|---|---|---|---|
| 0x01 | createGame | 0x1B | banPlayer |
| 0x02 | destroyGame | 0x1D | updateMeshConnection |
| 0x03 | advanceGameState | 0x1F | removePlayerFromBannedList |
| 0x04 | setGameSettings | 0x20 | clearBannedList |
| 0x05 | setPlayerCapacity | 0x21 | getBannedList |
| 0x06 | setPresenceMode | 0x26 | addQueuedPlayerToGame |
| 0x07 | setGameAttributes | 0x27 | updateGameName |
| 0x08 | setPlayerAttributes | 0x28 | ejectHost |
| 0x09 | joinGame | 0x64 | getGameListSnapshot |
| 0x0B | removePlayer | 0x65 | getGameListSubscription |
| 0x0D | startMatchmaking | 0x66 | destroyGameList |
| 0x0E | cancelMatchmaking | 0x67 | getFullGameData |
| 0x0F | finalizeGameCreation | 0x68 | getMatchmakingConfig |
| 0x12 | setPlayerCustomData | 0x69 | getGameDataFromId |
| 0x13 | replayGame | 0x6A / 0x6B | add / removeAdminPlayer |
| 0x14 | returnDedicatedServerToPool | 0x6C | setPlayerTeam |
| 0x15 | joinGameByGroup | 0x6D | changeGameTeamId |
| 0x16 | leaveGameByGroup | 0x6E | migrateAdminPlayer |
| 0x17 | migrateGame | 0x6F | getUserSetGameListSubscription |
| 0x18 | updateGameHostMigrationStatus | 0x70 | swapPlayersTeam |
| 0x19 | resetDedicatedServer | 0x96 / 0x97 | (un)registerDynamicDedicatedServerCreator |
| 0x1A | updateGameSession | 0x98 | getGameListSnapshotSync |

## Notifications

0x0A MatchmakingFailed · 0x0C MatchmakingAsyncStatus · 0x0F GameCreated · 0x10 GameRemoved ·
**0x14 GameSetup** · 0x15 PlayerJoining · 0x16 JoiningPlayerInitiateConnections · 0x17 PlayerJoiningQueue ·
0x18 PlayerPromotedFromQueue · 0x19 PlayerClaimingReservation · 0x1E PlayerJoinCompleted ·
0x28 PlayerRemoved · 0x3C HostMigrationFinished · 0x46 HostMigrationStart · 0x47 PlatformHostInitialized ·
0x50 GameAttribChange · 0x5A PlayerAttribChange · 0x5F PlayerCustomDataChange · 0x64 GameStateChange ·
0x6E GameSettingsChange · 0x6F GameCapacityChange · 0x70 GameReset · 0x71 GameReportingIdChange ·
0x73 GameSessionUpdated · 0x74 GamePlayerStateChange · 0x75 GamePlayerTeamChange · 0x76 GameTeamIdChange ·
0x77 ProcessQueue · 0x78 PresenceModeChanged · 0x79 QueueChanged · 0x7A GameRecreateRequested ·
0xC9 GameListUpdate · 0xCA AdminListChange · 0xDC CreateDynamicDedicatedServerGame · 0xE6 GameNameChange

## Enums

- **GameState**: NEW_STATE 0, INITIALIZING 1, INACTIVE_VIRTUAL 2, PRE_GAME 130, IN_GAME 131, POST_GAME 4, MIGRATING 5, DESTRUCTING 6, RESETABLE 7, REPLAY_SETUP 8
- **PlayerState**: RESERVED 0, QUEUED 1, ACTIVE_CONNECTING 2, ACTIVE_MIGRATING 3, ACTIVE_CONNECTED 4, ACTIVE_KICK_PENDING 5
- **PlayerNetConnectionStatus**: DISCONNECTED 0, ESTABLISHING_CONNECTION 1, CONNECTED 2
- **GameNetworkTopology**: CLIENT_SERVER_PEER_HOSTED 0, CLIENT_SERVER_DEDICATED 1, PEER_TO_PEER_FULL_MESH 130, PEER_TO_PEER_PARTIAL_MESH 131, DIRTYCAST_FAILOVER 132 (Fuse sends 131)
- **PlayerRemovedReason**: PLAYER_JOIN_TIMEOUT 0, PLAYER_CONN_LOST 1, BLAZESERVER_CONN_LOST 2, MIGRATION_FAILED 3, GAME_DESTROYED 4, GAME_ENDED 5, PLAYER_LEFT 6, GROUP_LEFT 7, PLAYER_KICKED 8, … HOST_EJECTED 12
- **GameDestructionReason**: SYS_GAME_ENDING 0 … LOCAL_PLAYER_LEAVING 6
- **JoinState**: JOINED_GAME 0, IN_QUEUE 1, GROUP_PARTIALLY_JOINED 2
- **DatalessContext** (DCTX): CREATE_GAME_SETUP_CONTEXT 0, JOIN_GAME_SETUP_CONTEXT 1, INDIRECT_JOIN_GAME_FROM_QUEUE 2, INDIRECT_JOIN_GAME_FROM_RESERVATION 3, HOST_INJECTION 4
- **SlotType**: SLOT_PUBLIC 0, SLOT_PRIVATE 1 · **VoipTopology** 0/1/2 · **PresenceMode** NONE 0, STANDARD 1, PRIVATE 2
- **JoinMethod**: JOIN_BY_BROWSING 1 … SYS_JOIN_BY_CREATE 80 · **GameEntryType** DIRECT 0 · **NatType** OPEN 0 …

## Structures

**CreateGameRequest**: ADMN list · ATTR map<str,str> · BTPL objid · CRIT map · GCTR str64 · GENT enum · GNAM str64 ·
GSET bitfield · GTYP str32 · GURL str255 · HNET list<NetworkAddress> · IGNO bool · MATR map · NRES bool · NTOP enum ·
PATT map · PCAP list<u16> · PGID str36 · PGSC blob · PMAX u16 · PRES enum (default 1) · QCAP u16 · RGID u64 · SEAT list ·
SIDL list · SLOT enum · TCAP u16 · TIDS list · TIDX u16 (default 0xFFFF) · VOIP enum · VSTR str64

**CreateGameResponse**: GID u64

**NotifyGameSetup**: GAME ReplicatedGameData · PROS list<ReplicatedGamePlayer> · QUEU list<ReplicatedGamePlayer> · REAS union GameSetupReason
- GameSetupReason union members: 0 DatalessSetupContext{DCTX} · 1 ResetDedicatedServerSetupContext · 2 IndirectJoinGameSetupContext{GRID, RPVC} · 3 MatchmakingSetupContext{FIT, MAXF, MSID, RSLT, USID} · 4 IndirectMatchmakingSetupContext. The member tag on the wire is `VALU`. (Member 3 for matchmaking is confirmed from onNotifyGameSetup, which looks a member-3 value's MSID up in its matchmaking sessions.)

**ReplicatedGameData**: ADMN list<BlazeId> · ATTR map · CAP list<u16> · CRIT map · GID u64 · GNAM str · GPVH u64 · GSET ·
GSID u64 · GSTA enum · GTYP · GURL · HNET list<NetworkAddress> · HSES u64 · IGNO · MATR map · MCAP u16 ·
NQOS NetworkQosData{DBPS, NATT, UBPS} · NRES · NTOP · PGID str · PGSR blob · PHST HostInfo{HPID BlazeId, HSLT u16} ·
PRES · PSAS str64 · QCAP · SEED u32 · TCAP · THST HostInfo · TIDS list · UUID str36 · VOIP · VSTR str64 · XNNC blob · XSES blob

**ReplicatedGamePlayer**: BLOB blob · EXID u64 · GID u64 · LOC u32 · NAME str256 · PATT map · PID BlazeId · PNET union NetworkAddress ·
SID u16 (default 0xFF) · SLOT enum · STAT enum PlayerState · TIDX u16 (0xFFFF) · TIME int64 · UGID objid · UID u64

| Type | Members |
|---|---|
| NotifyGameStateChange | GID, GSTA |
| NotifyPlayerJoining | GID, PDAT ReplicatedGamePlayer |
| NotifyPlayerJoinCompleted | GID, PID |
| NotifyPlayerRemoved | CNTX u16, GID, PID, REAS |
| NotifyGameRemoved | GID, REAS |
| NotifyGameAttribChange | ATTR, GID |
| NotifyGameSettingsChange | ATTR (bitfield), GID |
| NotifyPlayerAttribChange | ATTR, GID, PID |
| NotifyGamePlayerStateChange | GID, PID, STAT |
| NotifyPlatformHostInitialized | GID, PHST u16 |
| NotifyGameCreated | GID |
| AdvanceGameStateRequest | GID, GSTA |
| SetGameSettingsRequest | GID, GSET |
| SetGameAttributesRequest | ATTR, GID |
| SetPlayerAttributesRequest | ATTR, GID, PID |
| UpdateMeshConnectionRequest | GID, TARG list<PlayerConnectionStatus{FLGS, PID, STAT}> |
| RemovePlayerRequest | BTPL, CNTX, GID, PID, REAS, SCTX |
| DestroyGameRequest / Response | GID, REAS / GID |
| JoinGameRequest | ATTR, BTPL, GENT, GID, GVER str64, JMET (default 1), PLST, PNET union, SLEN, SLID, SLOT, STRT, TIDX, USER UserIdentification, XSES |
| JoinGameResponse | GID, JGS enum JoinState |
| UpdateGameSessionRequest | GID, XNNC, XSES |

finalizeGameCreation (0x0F): the request type isn't identified yet. The server logs its fields and replies empty.

## Wire quirk: a union inside a list

In CreateGameRequest, HNET is `list` with element type **0x03**. Each element is the union's
active-member byte followed directly by the member's struct body, with **no `VALU` tag**:

```
A2E974 04 | 03 01 | 02  978A70 03 (EXIP{IP,PORT}) 00  A6EA70 03 (INIP{…}) 00  00
```

By contrast, a standalone union field (PNET) has the form `[active][VALU tag][0x03][body]`. Since
2026-12-02, TdfCodec.SkipValue and Describe recognise the list form: a struct element whose first
byte is 0x01–0x7F is a union element, because a real struct starts with a tag byte (≥ 0x80) or with
0x00. Before that fix, ReadRawFields stopped at HNET and lost IGNO…VSTR.

## Client flow (onNotifyGameSetup, FUN_009f41dc)

- The handler reads REAS: active member index at +0x10, value pointer at +0xC.
- It looks up a pending job **by GAME.GID** (FUN_009e55c8). For that reason CreateGameResponse{GID}
  has to arrive before NotifyGameSetup, and both must carry the same GID.
- **No job found:** the client treats the setup as an indirect join (member 2 or 4, or member 0 with
  DCTX 4), or as a matchmaking result.
- **Job found** (our createGame case): FUN_009f3f24 (createGameJob) checks VSTR against
  GameProtocolVersionString, and preInitGameNetwork requires PHST/THST. The job then completes and
  SessionBlaze::CreateGameCallback (0x5a2164) fires.
- **Member 3 (matchmaking):** the MSID is looked up in the client's matchmaking sessions, and that session is finished with the game. RSLT 0 (created) takes the host path. A game that arrives with no job and no matchmaking session is left at once.
