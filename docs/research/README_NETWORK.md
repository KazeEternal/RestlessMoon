# FUSE Network Analysis - Summary

## Configuration Updated

The `config.toml` has been updated with the correct EBOOT path:
```toml
elf_path = "D:/Tools/PS3 Rom Handling/Fuse [BLUS31040]/PS3_GAME/USRDIR/EBOOT.elf"
```

## Extracted Files

Three comprehensive files have been created:

### 1. `FUSE_NETWORK_INFO.txt`
**Complete network configuration analysis** including:
- EA server domains and ports
- Insomniac Games servers
- Blaze/FESL protocol details
- QoS endpoints
- Authentication flow
- All referenced network ports

### 2. `fuse_ea_servers_with_addresses.txt`
**Memory addresses** where EA server strings are stored in the EBOOT, useful for:
- Debugging network calls
- Creating server emulators
- Patching server addresses
- Understanding game network initialization

### 3. `fuse_strings_all.txt`
**All 137,635 strings** extracted from the EBOOT (4+ characters each)

### 4. `fuse_strings_network.txt`
**2,896 network-related strings** filtered from the full string dump

---

## Key Findings

### EA Server Infrastructure

**Primary Connection:**
```
https://gosca.ea.com:44125/redirector
```

**EA Domains:**
- `gosredirector.ea.com` - Main redirector
- `gosredirector.online.ea.com` - Production environment
- `gosredirector.scert.ea.com` - Certification environment
- `gosredirector.stest.ea.com` - Test environment
- `gosca.ea.com` - Certificate authority
- `peach.online.ea.com` - Online services
- `demangler.ea.com` - Crash reporting

### Insomniac Servers

**Multiplayer:**
- `mpserver03.insomniacgames.com`
- `mpserver09.insomniacgames.com`

**Data Backend:**
- `data.insomniacgames.com`
- API endpoint: `https://data.insomniacgames.com/index.php`

### Network Ports

- **44125** - EA Blaze/FESL (HTTPS/SSL)
- **1900** - UPnP discovery
- **1908, 2013** - Game traffic
- **2515-2517, 2534, 2539, 2573, 2591, 2599** - Service ports
- **1024** - QoS/NAT detection

### Protocol: EA Blaze

FUSE uses EA's **Blaze** networking system (successor to FESL). Features:
- SSL/TLS encrypted authentication on port 44125
- Email/password based login
- Matchmaking and lobby system
- P2P with server-assisted NAT traversal
- QoS detection for optimal connections

**Command line parameters:**
```
-blaze                              Enable Blaze networking
-blaze_email <email>                Account email
-blaze_password <password>          Account password
-blaze_logging                      Enable debug logging
-blaze_screen_diagnostics_level     Screen diagnostics
-blaze_service_name                 Service identifier
-blaze_environment                  Env (online/scert/stest)
-blaze_gpvs_tag                     Game platform version
```

---

## Protocol Flow

### 1. Initial Connection
```
Game → gosredirector.ea.com (HTTPS)
  ↓
Redirector returns list of Blaze servers
  ↓
Game connects to specific Blaze server on port 44125
```

### 2. Authentication
```
SSL/TLS handshake with gosca.ea.com certificates
  ↓
Email/password authentication
  ↓
Session token issued
```

### 3. Matchmaking
```
Blaze lobby system
  ↓
QoS detection (NAT type, firewall, latency)
  ↓
P2P connection establishment
```

### 4. QoS Endpoints
```
http://<server>/qos/firetype      - Detect NAT type
http://<server>/qos/firewall      - Detect firewall
http://<server>/qos/qos           - Measure latency/bandwidth
```

---

## Recompiled Code Integration

### String Access Pattern

Network strings in the recompiled code are accessed via **memory addresses** at runtime:

```cpp
// Example from recompiled code:
ctx->gpr[3] = 0x01158010;  // Address of "LOBBY_BLAZE_CANT_MATCHMAKE"
ps3_hle_call(NID_FOR_STRING_FUNC, ctx);
```

The strings are **NOT** directly embedded in the C++ code. They exist in the loaded EBOOT memory image and are referenced by address.

### Network HLE Calls

The game makes network calls through the ps3recomp HLE system:

```cpp
ps3_hle_call(0x1573DC3Fu, ctx);  // sys_lwmutex_lock
ps3_hle_call(<NETWORK_NID>, ctx); // Network functions
```

These resolve to the runtime implementations in:
- `libs/network/sysNet.c` - BSD sockets
- `libs/network/cellNet.c` - Network initialization
- `libs/network/cellNetCtl.c` - Connection state
- `libs/network/cellHttp.c` - HTTP client
- `libs/network/cellSsl.c` - SSL/TLS

---

## Creating a Private Server

To redirect FUSE to a private server, you would need to:

1. **Patch EBOOT strings** at the memory addresses listed in `fuse_ea_servers_with_addresses.txt`
   - Replace `gosredirector.ea.com` with your server
   - Replace `gosca.ea.com:44125` with your endpoint

2. **Implement Blaze protocol** server:
   - SSL/TLS on port 44125
   - Blaze packet format (binary protocol)
   - Authentication service
   - Matchmaking/lobby service

3. **Certificate handling**:
   - Provide valid SSL cert or patch cert validation
   - Memory address 0x01194204+ contains certificate-related strings

4. **Alternative: DNS redirect**:
   - Redirect `*.ea.com` to your server IP via hosts file or DNS
   - Implement Blaze protocol responses

---

## Next Steps for Private Server Development

1. **Reverse engineer Blaze packet format**
   - Capture network traffic from working game (if EA servers still up)
   - Or analyze ps3recomp runtime network calls

2. **Study existing Blaze emulators**
   - Check for Battlefield 3/4 private servers (same protocol)
   - Look for FESL/Blaze protocol documentation

3. **Implement basic endpoints**:
   - `/redirector` - Return server list
   - Authentication handler
   - Lobby service

4. **Test with patched EBOOT**
   - Replace EA domains with localhost/test server
   - Use `-blaze_logging` for debug output

---

## Files Location

All extracted data is in: `D:\Development\ps3recomp\ports\Fuse\`

- `FUSE_NETWORK_INFO.txt` - Main analysis
- `fuse_ea_servers_with_addresses.txt` - Memory addresses
- `fuse_strings_all.txt` - Complete string dump
- `fuse_strings_network.txt` - Network strings only
- `config.toml` - Updated with EBOOT path

---

Generated: 2026-07-12
