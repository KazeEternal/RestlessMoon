# Phase 1 Authentication Testing Guide

## 🎯 Quick Start

RestlessMoon Phase 1 authentication is now implemented and tested!

## ✅ What Works

- ✅ **Auto-account creation** - Any email/password creates an account
- ✅ **PS3 authentication** - Standard email/password login
- ✅ **Xbox 360 authentication** - Platform-specific login (XENON)
- ✅ **Session management** - 24-hour tokens with login keys
- ✅ **User persistence** - Same email = same Blaze ID
- ✅ **Input validation** - Rejects missing email or password
- ✅ **Cross-platform** - PS3 and Xbox 360 users get unique Blaze IDs

## 🚀 Running the Server

```bash
cd D:\Development\RestlessMoon\src\RestlessMoon.Server
dotnet run
```

Server will listen on:
- **HTTP**: `http://0.0.0.0:5000` (admin API, redirects to HTTPS)
- **HTTPS**: `https://0.0.0.0:44125` (Blaze protocol)

## 🧪 Testing Authentication

### Test 1: PS3 User Authentication

```powershell
$authBody = @{
    email = "player1@ps3.local"
    password = "test123"
    platform = "PS3"
} | ConvertTo-Json

Invoke-RestMethod `
    -Uri "https://localhost:44125/redirector/auth" `
    -Method POST `
    -ContentType "application/json" `
    -Body $authBody `
    -SkipCertificateCheck
```

**Expected Response:**
```json
{
  "success": true,
  "sess": "d140c0d9bf664ad3b98e8f5b1c2a7e4f",
  "uid": 1000,
  "plat": "PS3",
  "name": "Player1",
  "mail": "player1@ps3.local",
  "lkey": "c9e37ddfee6442689a1b3c8d5e7f2a4b",
  "created": true,
  "login_count": 1
}
```

### Test 2: Xbox 360 User Authentication

```powershell
$authBody = @{
    email = "gamer@xbox.com"
    password = "test456"
    platform = "XENON"
} | ConvertTo-Json

Invoke-RestMethod `
    -Uri "https://localhost:44125/redirector/auth" `
    -Method POST `
    -ContentType "application/json" `
    -Body $authBody `
    -SkipCertificateCheck
```

**Expected Response:**
```json
{
  "success": true,
  "sess": "1800ae99d6294fc5a7b3c9e4f1d8a2b6",
  "uid": 1001,
  "plat": "XENON",
  "name": "Gamer",
  "mail": "gamer@xbox.com",
  "lkey": "a3f8b2c6d9e14f7c8a5b3d7e1f2a9c4b",
  "created": true,
  "login_count": 1
}
```

### Test 3: Same User Re-Authentication

```powershell
# Login again with same credentials
Invoke-RestMethod `
    -Uri "https://localhost:44125/redirector/auth" `
    -Method POST `
    -ContentType "application/json" `
    -Body $authBody `
    -SkipCertificateCheck
```

**Expected Behavior:**
- ✅ Same `uid` (Blaze ID) returned
- ✅ `created` = false (existing account)
- ✅ `login_count` incremented

### Test 4: Invalid Input

```powershell
# Missing email
$invalidBody = @{
    password = "test"
    platform = "PS3"
} | ConvertTo-Json

Invoke-RestMethod `
    -Uri "https://localhost:44125/redirector/auth" `
    -Method POST `
    -ContentType "application/json" `
    -Body $invalidBody `
    -SkipCertificateCheck
```

**Expected Response:**
- HTTP 400 Bad Request
- `{"error": "Email is required"}`

## 📊 Response Fields

All responses use **Blaze-compatible field names**:

| Field | Type | Description |
|-------|------|-------------|
| `sess` | string | Session token (32 hex chars, no dashes) |
| `uid` | number | Blaze ID (unique user identifier) |
| `plat` | string | Platform ("PS3" or "XENON") |
| `name` | string | Display name / persona |
| `mail` | string | Email address |
| `lkey` | string | Login key (secondary session token) |
| `created` | boolean | True if this is a new account |
| `login_count` | number | Total number of logins |

## 🔍 Monitoring

### Check Logs

```powershell
cd D:\Development\RestlessMoon\src\RestlessMoon.Server\logs
Get-ChildItem *.log | Sort-Object LastWriteTime -Descending | Select-Object -First 1 | Get-Content -Tail 50
```

### Authentication Service Stats

The `AuthenticationService` tracks:
- Total registered users
- Active sessions
- Banned users

*(Admin API for stats coming in future updates)*

## 🎮 Client Configuration

### PS3 Hosts File

On PS3 (requires jailbreak), edit `/dev_hdd0/hosts`:
```
<server-ip> gosredirector.ea.com
<server-ip> fuse-game.blaze.ea.com
```

### Xbox 360 DNS

Configure Xbox 360 network settings to use a custom DNS server that resolves:
- `gosredirector.ea.com` → Your server IP
- `fuse-game.blaze.ea.com` → Your server IP

## ⚠️ Phase 1 Limitations

**This is a development/private server implementation:**

- 🔓 **No password validation** - Any password is accepted
- 💾 **In-memory storage only** - All data lost on server restart
- 🔒 **No encryption** - Passwords stored in plain text (use Phase 2 for production)
- 👥 **No user management** - Can't delete accounts or change passwords
- 🚫 **No rate limiting** - Vulnerable to brute force attacks

**Perfect for:**
- LAN parties with trusted players
- Development and testing
- Private servers for friends

**Upgrade to Phase 2 when you need:**
- Persistent storage (database)
- Password hashing (BCrypt)
- Real password validation
- User management APIs
- Rate limiting
- Xbox Live token validation

## 📚 Next Steps

1. ✅ **Phase 1 Complete** - Basic authentication working
2. ⏭️ **Matchmaking** - Implement session creation and player matching
3. ⏭️ **TDF Codec** - Binary protocol encoding (required for real PS3/Xbox clients)
4. ⏭️ **TCP Socket Server** - Raw Blaze protocol handling (currently HTTP/HTTPS only)
5. ⏭️ **Phase 2 Auth** - Database, password hashing, production security

## 🐛 Troubleshooting

### "SSL connection could not be established"

- ✅ Use `https://` instead of `http://`
- ✅ Add `-SkipCertificateCheck` for dev certificate
- ✅ Trust dev certificate: `dotnet dev-certs https --trust`

### "Session token not working"

- Sessions expire after 24 hours
- In-memory storage is lost on server restart
- Re-authenticate to get a new session

### "Server not responding"

```powershell
# Check if server is running
Get-Process -Name dotnet

# Check network listeners
netstat -an | Select-String "5000|44125"
```

## 📖 Documentation

- **Authentication Guide**: `docs/AUTHENTICATION_IMPLEMENTATION_GUIDE.md`
- **Blaze Protocol**: `docs/BLAZE_PROTOCOL_REQUIREMENTS.md`
- **Cross-Platform**: `docs/CROSS_PLATFORM_SUPPORT.md`
- **Network Config**: `docs/NETWORK_CONFIGURATION.md`

---

**RestlessMoon** 🌙 - EA Blaze Server Replacement for FUSE
