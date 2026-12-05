# Blaze Protocol Requirements for FUSE

**Source:** Extracted from FUSE (BLUS31040) EBOOT.elf analysis  
**Generated:** 2026-07-12

This document details what FUSE expects from the Blaze server based on actual game code analysis.

---

## 🔌 Connection Flow

### 1. Initial Redirector Connection
```
Game → https://gosredirector.ea.com:44125/redirector
```

**Expected Response:**
- List of available Blaze servers
- Server IP addresses and ports
- Region information
- Server availability/capacity

**TDF Fields Required:**
- `ADDR` - Server IP address
- `PORT` - Server port (44125)
- `SECU` - Security (1 = SSL/TLS)
- `STAT` - Server status (UP/DOWN)

---

## 🔐 Authentication System

### Components Involved
From game code analysis:

**BlazeLoginSystem** - Main authentication manager
- `BlazeLoginSystem::ReviewTermsOfService` - TOS check
- `BlazeLoginSystem::ReviewPrivacyPolicy` - Privacy policy check
- `BlazeLoginSystem::getTermsOfServiceCb` - TOS callback
- `BlazeLoginSystem::getPrivacyPolicyCb` - Privacy callback

### Authentication Flow

1. **Component 0x0001 (Authentication) - Command 0x0001 (Login)**
   ```
   Request TDF Fields:
   - AUTH (string) - Email address
   - PASS (string) - Password (hashed?)
   - PNAM (string) - Platform name (PS3)
   - VERS (string) - Game version
   - SDKV (string) - Blaze SDK version
   ```

2. **Expected Response:**
   ```
   Response TDF Fields:
   - SESS (string) - Session token/ticket
   - UID (uint64) - User ID (BlazeId)
   - PLAT (string) - Platform
   - NAME (string) - Persona name
   - MAIL (string) - Email address
   - LKEY (string) - Login key
   ```

3. **Terms of Service (if needed):**
   ```
   Component: 0x0001 (Authentication)
   Command: 0x000C (GetTermsOfService)
   
   Response:
   - TOS_TEXT (string) - Terms of service content
   - TOS_LENGTH (uint32) - Content length
   ```

4. **Privacy Policy (if needed):**
   ```
   Component: 0x0001 (Authentication)  
   Command: 0x000D (GetPrivacyPolicy)
   
   Response:
   - PRIV_TEXT (string) - Privacy policy content
   - PRIV_LENGTH (uint32) - Content length
   ```

### Error Codes
- `SDK_ERR_BLAZE_CONN_TIMEOUT` - Connection timeout
- `SDK_ERR_BLAZE_CONN_FAILED` - Connection failed
- `SDK_ERR_BLAZE_HUB_ALREADY_INITIALIZED` - Already logged in

---

## 👥 Session Management (SessionBlaze)

### Client Tracking

**SessionBlaze maintains two client lists:**
- `SessionBlaze::m_LocalClientList` - Local players (split-screen)
- `SessionBlaze::m_ClientList` - All connected players

### Session Lifecycle

**1. Initialize Session**
```cpp
SessionBlaze::Initialize
SessionBlaze::SessionBlaze (constructor)
```

**2. Create Game (Host)**
```cpp
SessionBlaze::CreateGameCallback
- Creates new game session
- Sets up host as admin
- Assigns player slots
```

**Expected Blaze Commands:**
```
Component: 0x0004 (GameManager)
Command: 0x0001 (CreateGame)

Request TDF:
- GNAM (string) - Game name
- GSET (struct) - Game settings
  - MCNT (uint8) - Max player count
  - MODE (uint8) - Game mode
  - MAP (string) - Map name
  - PRIV (bool) - Private game
- ATTR (map) - Custom attributes

Response TDF:
- GID (uint64) - Game ID
- HKEY (string) - Host key
```

**3. Join Game (Client)**
```cpp
SessionBlaze::JoinGameCallback
```

**Expected Blaze Commands:**
```
Component: 0x0004 (GameManager)
Command: 0x0002 (JoinGame)

Request TDF:
- GID (uint64) - Game ID to join
- PASS (string) - Password (if private)

Response TDF:
- HNET (struct) - Host network info
  - IP (uint32) - Host IP
  - PORT (uint16) - Host port
- MEMS (list) - Current members
  - BID (uint64) - Blaze ID
  - NAME (string) - Player name
  - ATTR (map) - Player attributes
```

**4. Player Management**
```cpp
SessionBlaze::AddClient
SessionBlaze::AllocClient
SessionBlaze::TryAddPlayer
SessionBlaze::AddExistingPlayers
SessionBlaze::DisconnectClient
SessionBlaze::KickPlayerCallback
```

**5. Attributes**
```cpp
// Set player attributes
SessionBlaze::SetMemberAttr
SessionBlaze::ChangePlayerAttributeCallback
SessionBlaze::FillPlayerAttributes

// Set game attributes  
SessionBlaze::ChangeGameAttributeCallback

// Player state
SessionBlaze::SetLoading - Player loading status
SessionBlaze::SetLocalMemberPartyRole - Party role
```

**Expected Commands:**
```
Component: 0x0004 (GameManager)
Command: 0x0005 (SetPlayerAttributes)

TDF:
- GID (uint64) - Game ID
- PID (uint64) - Player Blaze ID
- ATTR (map) - Attributes to set
  - LOAD (bool) - Is loading
  - ROLE (uint8) - Party role (leader/member)
  - SLOT (uint8) - Player slot number
  - TEAM (uint8) - Team assignment
```

---

## 🎮 Matchmaking System

### Matchmaking Flow

**1. Start Matchmaking**
```cpp
SessionBlaze::StartMatchmakingSessionCallback
```

**Expected Command:**
```
Component: 0x0019 (Matchmaking)
Command: 0x0001 (StartMatchmaking)

Request TDF:
- RULE (struct) - Matchmaking rules
  - MODE (uint8) - Game mode filter
  - MCNT (uint8) - Min players
  - MCNT (uint8) - Max players  
  - REGN (string) - Region filter
- ATTR (map) - Player attributes for matching
```

**2. Session Search**
```
Component: 0x0004 (GameManager)
Command: 0x0003 (FindGames)

Request TDF:
- CRIT (struct) - Search criteria
  - MODE (uint8) - Game mode
  - OPEN (bool) - Only open games
  - MAXR (uint32) - Max results
  
Response TDF:
- GAMS (list) - List of games
  - GID (uint64) - Game ID
  - GNAM (string) - Game name
  - HNAM (string) - Host name
  - MCNT (uint8) - Current player count
  - PCNT (uint8) - Max player count
  - ATTR (map) - Game attributes
```

**3. User Lookup**
```cpp
SessionBlaze::LookupUserCallback
```

**Expected Command:**
```
Component: 0x0007 (UserSessions)
Command: 0x0001 (LookupUser)

Request TDF:
- NAME (string) - Username/email to lookup
- TYPE (uint8) - Lookup type (by name/email/id)

Response TDF:
- BID (uint64) - Blaze ID
- NAME (string) - Display name
- MAIL (string) - Email
- ONLN (bool) - Is online
```

---

## 🔄 Host Migration

FUSE supports automatic host migration when the host leaves.

### Host Migration Flow

**Functions:**
```cpp
SessionBlaze::HandleHostMigration - Main host migration logic
SessionBlaze::MigratedHostCallback - Callback when host migrates
SessionBlaze::RetryHostMigration - Retry if first attempt fails
SessionBlaze::MigrateAdminToHost - Promote admin to host
SessionBlaze::MigrateHostCallback - Migration result
```

**Process:**
1. Host disconnects or leaves
2. Game waits for Blaze to select new host
3. New host is promoted to admin
4. All clients reconnect to new host via P2P
5. If no viable host found, retry up to player_count times
6. If all retries fail, session ends

**Expected Blaze Notification:**
```
Component: 0x0004 (GameManager)
Notification: 0x000A (HostMigration)

TDF:
- GID (uint64) - Game ID
- NHST (uint64) - New host Blaze ID
- NKEY (string) - New host key
```

**Client Response:**
```
Component: 0x0004 (GameManager)
Command: 0x0008 (AckHostMigration)

Request TDF:
- GID (uint64) - Game ID
- HKEY (string) - Host key
```

---

## 🌐 Network Topology

### P2P Modes Supported

From game code:
```cpp
PEER_TO_PEER_FULL_MESH      - All peers connected to all
PEER_TO_PEER_PARTIAL_MESH   - Partial connectivity
PEER_TO_PEER_DIRTYCAST_FAILOVER - With host failover
CLIENT_SERVER_PEER_HOSTED   - One peer acts as server
```

### Mesh Parameters
```cpp
SessionBlaze::UpdateMeshParams
- Disables autoflush
- Sets proto rate
```

### P2P Connection
```
Protocol: UDP (unencrypted)
Endpoint: http://<server>/getPeerAddress?myIP=<ip>&myPort=<port>&version=1.0

Response:
{
  "peerIP": "192.168.1.100",
  "peerPort": 3074,
  "natType": "OPEN"
}
```

---

## 📡 QoS & NAT Detection

### QoS Endpoints Required

**1. Firetype Detection (NAT Type)**
```
GET http://<server>:<port>/qos/firetype?vers=<version>

Expected Response:
{
  "fireType": "OPEN",  // OPEN, MODERATE, STRICT
  "upnp": true,
  "natType": 1
}
```

**2. Firewall Detection**
```
GET http://<server>:<port>/qos/firewall?vers=<version>

Expected Response:
{
  "firewalled": false,
  "canReceive": true
}
```

**3. QoS Measurement**
```
GET http://<server>:<port>/qos/qos?vers=<version>

Expected Response:
{
  "ping": 45,
  "bandwidth": 5000,
  "packetLoss": 0.01
}
```

**4. Ping Site Latency**
```cpp
BlazeCore::onQosPingSiteLatencyRetrieved
```

---

## 🎯 Lobby System States

From game strings:

### Connection States
- `LOBBY_CONNECTING_TO_BLAZE` - Connecting to Blaze server
- `LOBBY_BLAZE_CANT_MATCHMAKE` - Matchmaking unavailable
- Need to be using blaze to matchmake - Must be authenticated

### Offline States  
- `LOBBY_OFFLINE_GAME` - Offline play
- `LOBBY_OFFLINE_SP` - Single-player offline
- `LOBBY_OFFLINE_SPLIT` - Split-screen offline
- `kOfflineLogin` - Offline login state

### Account States
- `ACCOUNT_LOGIN_SUCCESS` - Successful login
- `ACCOUNT_LOGIN_FAILED` - Login failed

---

## 🛠️ Blaze Core System

### Core Functions
```cpp
BlazeCore::Update - Main update loop
BlazeCore::ConnectionCallback - Connection state changes
BlazeCore::onQosPingSiteLatencyRetrieved - QoS results
```

### Connection Warnings
```cpp
BlazeCore::Update: WARNING - time since last GOS tick = %.2fs
```

The game expects regular "ticks" from the Blaze server. If too much time
passes without a tick, connection may be considered dead.

**Recommended tick interval:** 1-5 seconds

---

## 🎭 Local Party System (Split-Screen)

### BlazeLocalParty Functions

**Adding Local Players:**
```cpp
BlazeLocalParty::addLocalMemberUser
BlazeLocalParty::JoinLocal - Secondary user joining
BlazeLocalParty::JoinRemote - Remote party join
```

**Party Management:**
```cpp
BlazeLocalParty::Leave - Leave party
BlazeLocalParty::offlineLocalParty - Offline mode
BlazeLocalParty::playgroupCreated
BlazeLocalParty::playgroupJoined
BlazeLocalParty::playgroupDestroyed
```

**Member Roster:**
```cpp
BlazeLocalParty::onRemotePartyMemberJoinRequest
BlazeLocalParty::onRemotePartyMemberRosterConfirm
BlazeLocalParty::onLocalPartyJoinComplete
BlazeLocalParty::onPlaygroupMemberAttributesSet
```

**Party Limits:**
- Max local users: 4 (split-screen)
- Primary user must be first
- Join blocked if too many local users
- Join blocked if current Blaze status invalid

---

## 📊 Entitlement System

```cpp
EntitlementBlaze::ListEntitlements - Get user entitlements
EntitlementBlaze::OnBlazeLogin - Check on login
EntitlementBlaze::GrantEntitlement - Award entitlement
EntitlementBlaze::ListEntitlementsCb - Callback
EntitlementBlaze::GrantEntitlement2Cb - Callback
```

**Expected Command:**
```
Component: 0x07D1 (Entitlements)
Command: 0x0001 (GetEntitlements)

Response TDF:
- ENTS (list) - Entitlements
  - EID (uint32) - Entitlement ID
  - GDAY (string) - Grant date
  - STAT (uint8) - Status (active/expired)
  - TAG (string) - Entitlement tag
```

---

## 🔢 Key Blaze Constants

### Component IDs
- `0x0001` - Authentication
- `0x0004` - Game Manager
- `0x0007` - User Sessions
- `0x0019` - Matchmaking  
- `0x07D1` - Entitlements

### Message Types
- `0x0000` - Request
- `0x0001` - Response
- `0x0002` - Notification
- `0x0003` - Error/Response with error

### Error Codes
- `0x0000` - Success (no error)
- Non-zero - Error (specific codes TBD from protocol analysis)

---

## 🚨 Critical Requirements

### MUST IMPLEMENT:
1. ✅ **Redirector** - Return list of Blaze servers
2. ✅ **Authentication** - Email/password login with session token
3. ✅ **User Sessions** - User lookup and online status
4. ✅ **Game Manager** - Create/join/leave games
5. ✅ **Matchmaking** - Find games, start matchmaking
6. ✅ **Host Migration** - Handle host disconnects
7. ✅ **QoS Endpoints** - NAT type, firewall, latency measurement
8. ✅ **P2P Address Exchange** - getPeerAddress endpoint

### SHOULD IMPLEMENT:
- Entitlements system
- Terms of Service / Privacy Policy
- Party roster management
- Player/game attribute updates
- Admin promotion

### NICE TO HAVE:
- Multiple server regions
- Server capacity tracking
- Advanced matchmaking rules
- Skill-based matching

---

## 🧪 Testing Strategy

### Phase 1: Connection Test
- Game connects to redirector
- Receives server list
- Establishes SSL connection

### Phase 2: Authentication Test  
- Login with email/password
- Receive session token
- Lookup user by name

### Phase 3: Session Test
- Create game session
- Join game session
- Leave game session

### Phase 4: Matchmaking Test
- Start matchmaking
- Find available games
- Join found game

### Phase 5: P2P Test
- Exchange peer addresses
- Establish P2P connection
- Send game traffic peer-to-peer

### Phase 6: Host Migration Test
- Host leaves game
- New host selected
- Clients reconnect to new host

---

## 📚 References

- `docs/research/FUSE_NETWORK_INFO.txt` - Network configuration
- `docs/research/FUSE_P2P_AND_EA_BYPASS.txt` - P2P architecture details
- `docs/research/FUSE_SSL_CRYPTO_KEYS.txt` - TLS/SSL requirements

---

**Last Updated:** 2026-07-12  
**Game:** FUSE (BLUS31040)  
**Platform:** PS3  
**Protocol:** EA Blaze 3.15
