# PlayGroups (0x0006) and GameReporting (0x001C) schema, recovered from the Fuse EBOOT

Source: `EBOOT.elf` (BLUS31040, BlazeSDK 3.19.08.0), read on 2026-12-01.
Method: I decoded the TDF member-info tables directly from the binary. Each TDF class has a
vtable whose last slot returns its member table. Each table entry is
`{u32 tag<<8, u8 type, u8 flags, u16 field offset, default…}`, and string entries add
`{char* default, u32 maxlen+1}`. I also decompiled the component's command, notification and
callback functions in Ghidra.
Scripts: `classes.py` / `tdfdump.py` (scratchpad); Ghidra `FuseTrace4.java`, `FuseTrace6.java`.

> PS3 code note: string and table addresses are built with `lis rX,hi` + **`addic`** (opcode 12),
> not `addi`. Earlier scans that looked only for `addi` missed every one of these references.

Wire-type mapping (from the internal TDF type byte):

| internal | meaning | wire type |
|---|---|---|
| 0x00 | map | 5 map |
| 0x01 | list | 4 list |
| 0x03 | int32 / enum | 0 int |
| 0x04 | string | 1 string |
| 0x06 | variable TDF (`TdfPtr`) | see note in GameReporting |
| 0x07 | bitfield | 0 int |
| 0x08 | blob | 2 blob |
| 0x09 | union (NetworkAddress) | 6 union |
| 0x0a | struct | 3 struct |
| 0x0b / 0x0c | BlazeObjectType / BlazeObjectId | 8 / 9 |
| 0x0e | uint8 | 0 int |
| 0x0f | bool | 0 int |
| 0x11 | uint16 (slot id) | 0 int |
| 0x13 | uint16 | 0 int |
| 0x15 | uint32 | 0 int |
| 0x16 | int64 | 0 int |
| 0x17 | uint64 (PlaygroupId, etc.) | 0 int |
| 0x18 | BlazeId (int64) | 0 int |

Members are listed in table order, which is also tag-sorted encode order.

---

## 1. Command IDs (`FUN_00a053ec`, the getCommandName switch)

| id | command | request | response |
|---|---|---|---|
| 0x01 | createPlaygroup | CreatePlaygroupRequest | **JoinPlaygroupResponse** |
| 0x02 | destroyPlaygroup | DestroyPlaygroupRequest | – |
| 0x03 | joinPlaygroup | JoinPlaygroupRequest | JoinPlaygroupResponse |
| 0x04 | leavePlaygroup | LeavePlaygroupRequest | – |
| 0x05 | setPlaygroupAttributes | SetPlaygroupAttributesRequest | – |
| 0x06 | setMemberAttributes | SetMemberAttributesRequest | – |
| 0x07 | kickPlaygroupMember | KickPlaygroupMemberRequest | – |
| 0x08 | setPlaygroupJoinControls | SetJoinControlsRequest | – |
| 0x09 | finalizePlaygroupCreation | (UpdatePlaygroupSessionRequest?) | – |
| 0x0A | lookupPlaygroupInfo | LookupPlaygroupInfoRequest | LookupPlaygroupInfoList |
| 0x0B | resetPlaygroupSession | ResetPlaygroupSessionRequest | ResetPlaygroupSessionResponse |

There is no `CreatePlaygroupResponse` type. createPlaygroup's reply factory `FUN_00fb4c70`
constructs `JoinPlaygroupResponse` (vtable 0x01321c90, ctor `FUN_00a04d04`).

## 2. Notification IDs (`FUN_00a0560c` names, `FUN_00a05830` dispatch)

| id | notification | TDF |
|---|---|---|
| 0x32 | NotifyDestroyPlaygroup | NotifyDestroyPlaygroup |
| 0x33 | **NotifyJoinPlaygroup** | NotifyJoinPlaygroup |
| 0x34 | NotifyMemberJoinedPlaygroup | NotifyMemberJoinedPlaygroup |
| 0x35 | NotifyMemberRemovedFromPlaygroup | NotifyMemberRemoveFromPlaygroup |
| 0x36 | NotifyPlaygroupAttributesSet | NotifyPlaygroupAttributesSet |
| 0x4B | NotifyMemberAttributesSet | NotifyMemberAttributesSet |
| 0x4F | NotifyLeaderChange | NotifyLeaderChange |
| 0x50 | NotifyMemberPermissionsChange | NotifyMemberPermissionsChange |
| 0x55 | NotifyJoinControlsChange | NotifyJoinControlsChange |
| 0x56 | NotifyXboxSessionInfo | NotifyXboxSessionInfo |
| 0x57 | NotifyXboxSessionChange | NotifyXboxSessionInfo (same layout) |

Error names, in table order: NOT_IN_GROUP, NOT_AUTHORIZED, GROUP_FULL, INVALID_ENTITY, GROUP_NOT_FOUND,
GROUP_CLOSED, USER_NOT_IN_ANY_GROUP, GROUP_ALREADY_EXISTS, ALREADY_IN_GROUP.

## 3. Struct layouts

### PlaygroupInfo (table 0x016ff290)
| tag | type | wire | notes |
|---|---|---|---|
| ATTR | map<string,string> | 5 | playgroup attributes |
| ENBV | bool | 0 | |
| HNET | union NetworkAddress | 6 | host network address |
| HSID | uint16 | 0 | host slot id |
| JOIN | enum | 0 | join state/control (PLAYGROUP_OPEN / CLOSED) |
| MLIM | uint16 | 0 | member limit |
| NAME | string (max 64) | 1 | |
| NTOP | enum | 0 | network topology |
| OWNR | BlazeId | 0 | owner/leader |
| PGID | uint64 | 0 | playgroup id |
| PRES | enum | 0 | presence mode |
| UKEY | string (max 32) | 1 | unique key |
| UPRS | uint8 | 0 | |
| UUID | string (max 36) | 1 | |
| VOIP | enum | 0 | voip topology |
| XNNC | blob | 2 | Xbox nonce |
| XSES | blob | 2 | Xbox session |

### PlaygroupMemberInfo (0x0122bf54)
| tag | type | wire |
|---|---|---|
| ATTR | map<string,string> | 5 |
| JTIM | uint32 | 0 (join time) |
| PERM | bitfield | 0 (permissions) |
| PNET | union NetworkAddress | 6 |
| SID | uint16 | 0 (slot id) |
| USER | struct UserIdentification | 3 |

### UserIdentification (0x0122b1c8)
AID int64 · ALOC uint32 · EXBB blob · EXID uint64 · ID BlazeId · NAME string(256) · ORIG uint64

### NetworkAddress members
IpPairAddress {EXIP IpAddress, INIP IpAddress}; IpAddress {IP uint32, PORT uint16};
HostNameAddress {NAME, PORT}. The kit sent `HNET` as union index **2** = `VALU` IpPairAddress.

### Requests and responses
| struct | members |
|---|---|
| CreatePlaygroupRequest | JOIN bool, PGRP PlaygroupInfo |
| UpdatePlaygroupSessionRequest | PGID, XNNC blob, XSES blob |
| ResetPlaygroupSessionRequest | PGID, PRES uint8 |
| ResetPlaygroupSessionResponse | PGID, PRES uint8 |
| DestroyPlaygroupRequest | PGID |
| JoinPlaygroupRequest | PGID, PNET union, UKEY string(32), USER UserIdentification |
| **JoinPlaygroupResponse** | **INFO PlaygroupInfo** (only member) |
| LeavePlaygroupRequest | PGID |
| KickPlaygroupMemberRequest | EID BlazeId, PGID, REAS enum |
| SetPlaygroupAttributesRequest | ATTR map, PGID |
| SetMemberAttributesRequest | ATTR map, EID BlazeId, PGID |
| SetJoinControlsRequest | OPEN enum, PGID |
| LookupPlaygroupInfoRequest | PLST list<uint64> |
| LookupPlaygroupInfoList | PGPS list<PlaygroupInfo> |
| RetrievePlaygroupIdRequest / Response | PGKY string(32) / PGID |
| PlaygroupCensusData | PGN uint32, PIPN uint32 |

### Notifications
| struct | members |
|---|---|
| NotifyDestroyPlaygroup | PGID, REAS enum (DEFAULT / DISCONNECTED / LEADER_CHANGE_DISABLED) |
| **NotifyJoinPlaygroup** | **INFO PlaygroupInfo, MLST list<PlaygroupMemberInfo>, USER BlazeId** |
| NotifyMemberJoinedPlaygroup | MEMB PlaygroupMemberInfo, PGID |
| NotifyMemberRemoveFromPlaygroup | MLST BlazeId (single id, not a list), PGID, REAS enum (DEFAULT / DISCONNECTED / KICKED) |
| NotifyLeaderChange | HSID uint16, LID BlazeId, PGID |
| NotifyMemberPermissionsChange | LID BlazeId, PERM bitfield, PGID |
| NotifyPlaygroupAttributesSet | ATTR map, PGID |
| NotifyMemberAttributesSet | ATTR map, EID BlazeId, PGID |
| NotifyJoinControlsChange | OPEN enum, PGID |
| NotifyXboxSessionInfo | PGID, PRES uint8, XNNC blob, XSES blob |

## 4. How the client consumes the createPlaygroup reply

1. `FUN_009b5db8` (PlaygroupAPI::createPlaygroup) fills CreatePlaygroupRequest and sends it
   (`FUN_00fb40b0`) with callback functor `0x015855c8` → `FUN_009b93b8` (createPlaygroupCb).
2. `FUN_009b93b8`: on err==0 it calls `FUN_009b92d0(api, &response->INFO)`. On error it calls the
   user callback with the error.
3. `FUN_009b92d0` allocates a `Playgroup` from **INFO only** (`FUN_009b3418`) and appends it to
   `PlaygroupAPI::mPlaygroupList`. **It does not call the user's "created" callback yet.**
4. The Playgroup finishes only when **NotifyJoinPlaygroup (0x33)** arrives.
   `onNotifyJoinPlaygroup` looks the group up by `INFO.PGID` ("Playgroup %llu not managed by the
   API" if it is missing). Then `FUN_009b3a84` (initPlaygroupInfo):
   - copies INFO (also `INFO.HNET` at +0x64) into the Playgroup;
   - walks `MLST`, creating each member, and marks as local the member whose `USER.ID` == notify `USER`
     ("initPlaygroupInfo assigned local member object of joined playgroup");
   - starts the network adapter. `createPlaygroupNetworkCb` (`FUN_009b7a30`) then calls
     `FUN_009b3dc4(pg, err)`, which fires the title callback **BlazeParty::playgroupCreated**
     (`FUN_00598bac`). On success that reads the local member (`pg+0x11c`) and its network data.

So for createPlaygroup the server must:
- reply `JoinPlaygroupResponse { INFO = PlaygroupInfo }` with a **non-zero PGID**, OWNR = the
  caller's BlazeId, and HNET echoing the request's HNET;
- then send `NotifyJoinPlaygroup (0x0006/0x33) { INFO (same PGID), MLST = [PlaygroupMemberInfo for
  the caller: USER{ID=blazeId, NAME=persona, …}, PNET = request HNET, SID 0, PERM (leader bits),
  JTIM], USER = caller BlazeId }`.

With our empty reply, the client built a Playgroup with PGID 0 and never got NotifyJoinPlaygroup,
so playgroupCreated never fired.

## 5. GameReporting (0x001C) command IDs (`FUN_009c8118`)

| id | command |
|---|---|
| 0x01 | submitGameReport |
| **0x02** | **submitOfflineGameReport** |
| 0x03 | submitGameEvents |
| 0x04 | getGameReportQuery |
| 0x05 | getGameReportQueriesList |
| 0x06 | getGameReports |
| 0x07 | getGameReportView |
| 0x08 | getGameReportViewInfo |
| 0x09 | getGameReportViewInfoList |
| 0x0A | getGameReportTypes |
| 0x0B | updateMetric |
| 0x0C | getGameReportColumnInfo |
| 0x0D | getGameReportColumnValues |
| 0x64 | submitTrustedMidGameReport |
| 0x65 | submitTrustedEndGameReport |

cmd 0x02 **submitOfflineGameReport** takes `SubmitGameReportRequest { FNSH int, PRVT variable-TDF,
RPRT GameReport }` with `GameReport { GAME variable-TDF, GRID uint64, GTYP string(32), PART list }`.
No dedicated response TDF exists in the binary (the type list has none for it), so an **empty reply
(err 0) is the expected answer**, which is what we already send. Our log's "GAME intlist[1]" is the
variable-TDF (`0x06`) header misread as an int list. The payload inside is the Overstrike
stats struct.

## 6. Kit connection timeline (conn c1e87933, 10.0.1.58:63589)

- 23:20:23.206: last client packet, createPlaygroup (id 24). Empty reply sent.
- 23:20:23 → 23:22:56: no packets at all (no pings).
- **23:22:56.250: `read/frame error: [ProtoSSL] Connection closed mid-record`.** The socket dropped
  about 153 s after the last request. There is no TCP connection from 10.0.1.58 now.
  The full silence, followed by an abrupt close mid-record, fits the game freezing or crashing
  soon after the empty createPlaygroup reply, then the kit resetting.
