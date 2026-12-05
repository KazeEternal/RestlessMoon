# PS3 Real Hardware Testing Guide

## 🎮 Testing RestlessMoon with an Actual PS3

This guide walks you through connecting your PS3 (running FUSE) to your RestlessMoon server for real-world testing.

---

## 🔧 Setup for Stock PS3 (DNS Redirect Method)

Since you can't edit the hosts file on a stock PS3, we'll use **DNS redirection** to point EA servers to your RestlessMoon server.

### **Method 1: Router DNS Override (Recommended)**

Many routers allow you to override DNS entries for specific domains.

#### **Step 1: Find Your Server's IP Address**

On your Windows development machine:

```powershell
# Find your local IP address
Get-NetIPAddress -AddressFamily IPv4 | Where-Object {$_.IPAddress -like "192.168.*"} | Select-Object IPAddress, InterfaceAlias

# Example output:
# IPAddress      InterfaceAlias
# 192.168.1.100  Ethernet
```

**Note your local IP** (e.g., `192.168.1.100`)

#### **Step 2: Configure Router DNS Overrides**

Access your router's admin panel (usually `192.168.1.1` or `192.168.0.1`) and add these DNS overrides:

```
gosredirector.ea.com       → <your-server-ip>
fuse-game.blaze.ea.com     → <your-server-ip>
prod.blaze.ea.com          → <your-server-ip>
```

**Common Router Types:**
- **DD-WRT**: Services → DNSMasq → Additional DNSMasq Options
- **pfSense**: Services → DNS Resolver → Host Overrides
- **OpenWrt**: Network → DHCP and DNS → Hostnames
- **Consumer routers**: Check "Static DNS" or "Custom DNS" settings

#### **Step 3: Verify DNS Resolution**

On your PS3, test DNS resolution:
1. Go to **Settings → Network Settings → Internet Connection Test**
2. If successful, DNS is working

Or test from another device on same network:

```powershell
# On Windows
nslookup gosredirector.ea.com

# Should return your server IP
```

---

### **Method 2: DNS Server on Your PC**

If your router doesn't support DNS overrides, run a DNS server on your development machine.

#### **Install Simple DNS Server (Windows)**

```powershell
# Install dnsproxy (lightweight DNS server)
winget install AdGuard.dnsproxy
```

#### **Configure DNS Server**

Create `dns-config.yaml`:

```yaml
upstream:
  - 8.8.8.8
  - 1.1.1.1

bootstrap:
  - 8.8.8.8

hosts:
  - domain: gosredirector.ea.com
    answer: <your-server-ip>
  - domain: fuse-game.blaze.ea.com
    answer: <your-server-ip>
  - domain: prod.blaze.ea.com
    answer: <your-server-ip>
```

Replace `<your-server-ip>` with your local IP (e.g., `192.168.1.100`)

#### **Start DNS Server**

```powershell
dnsproxy -c dns-config.yaml -l 0.0.0.0
```

#### **Configure PS3 to Use Your DNS**

1. PS3: **Settings → Network Settings → Internet Connection Settings**
2. Choose **Custom** setup
3. When asked for DNS:
   - **Primary DNS**: `<your-server-ip>` (your Windows PC)
   - **Secondary DNS**: `8.8.8.8` (Google DNS as fallback)
4. Complete setup and test connection

---

## 🚀 Starting RestlessMoon for PS3 Testing

### **Step 1: Ensure Server Listens on All Interfaces**

RestlessMoon already binds to `0.0.0.0` (all interfaces), so it will accept PS3 connections. Verify:

```powershell
cd D:\Development\RestlessMoon\src\RestlessMoon.Server
dotnet run
```

You should see:
```
Now listening on: http://0.0.0.0:5000
Now listening on: https://0.0.0.0:44125
```

### **Step 2: Configure Windows Firewall**

Allow inbound connections on ports 5000 and 44125:

```powershell
# Allow HTTP (port 5000)
New-NetFirewallRule -DisplayName "RestlessMoon HTTP" `
  -Direction Inbound -LocalPort 5000 -Protocol TCP -Action Allow

# Allow HTTPS (port 44125)
New-NetFirewallRule -DisplayName "RestlessMoon Blaze" `
  -Direction Inbound -LocalPort 44125 -Protocol TCP -Action Allow
```

### **Step 3: Verify Server is Reachable from Network**

From another device on your network (phone, laptop):

```bash
# Test redirector endpoint
curl -k https://<your-server-ip>:44125/redirector

# Should return JSON with server info
```

---

## 🎮 Testing FUSE on PS3

### **Step 1: Launch FUSE**

1. Start FUSE on your PS3
2. Navigate to **Online** mode
3. Game will attempt to connect to EA servers (now redirected to RestlessMoon)

### **Step 2: Monitor Server Logs**

Watch RestlessMoon logs in real-time:

```powershell
cd D:\Development\RestlessMoon\src\RestlessMoon.Server\logs
Get-ChildItem *.log | Sort-Object LastWriteTime -Descending | Select-Object -First 1 | Get-Content -Wait -Tail 50
```

Look for:
- 🔐 Authentication requests
- 🎯 Redirector requests
- 🎮 Game session requests

### **Step 3: Expected Behavior**

**What WILL Happen:**
- ✅ PS3 will connect to RestlessMoon server
- ✅ RestlessMoon will log connection attempts
- ✅ You'll see what the game is asking for

**What WON'T Work Yet:**
- ❌ Authentication will fail (game expects **TDF binary protocol**, we return JSON)
- ❌ Game will disconnect after timeout
- ❌ No matchmaking (not implemented yet)

**This is GOOD!** You'll discover exactly what needs to be implemented.

---

## 🔍 Troubleshooting

### **PS3 Can't Connect**

1. **Verify DNS is working:**
   ```powershell
   # On another device on same network
   nslookup gosredirector.ea.com
   # Should return your server IP
   ```

2. **Check firewall:**
   ```powershell
   Get-NetFirewallRule -DisplayName "RestlessMoon*"
   # Should show Enabled rules
   ```

3. **Verify server is listening:**
   ```powershell
   netstat -an | Select-String "5000|44125"
   # Should show LISTENING on 0.0.0.0:5000 and 0.0.0.0:44125
   ```

### **PS3 Connects but Immediately Disconnects**

This is **expected** - the game is likely receiving JSON instead of TDF binary protocol and rejecting it.

**To fix:** Implement TDF codec (next priority)

### **No Logs Appearing**

1. PS3 might be using TCP sockets directly (not HTTP/HTTPS)
2. RestlessMoon needs raw TCP socket server implementation

**To fix:** Implement TCP socket listener on port 44125

---

## 📊 What You'll Learn from Real Testing

### **Priority 1: TDF Codec** 
You'll see the game expects **binary TDF protocol**, not JSON. This is the #1 blocker.

### **Priority 2: TCP Socket Server**
Game likely uses raw TCP sockets, not HTTP/HTTPS REST endpoints.

### **Priority 3: Exact Message Flow**
You'll capture the exact sequence of Blaze protocol messages the game expects.

---

## 🛠️ Capturing PS3 Network Traffic (Advanced)

If you want to see exactly what the PS3 is sending:

### **Using Wireshark**

1. Install Wireshark on your Windows PC
2. Start capture on your network interface
3. Filter: `tcp.port == 44125 || tcp.port == 5000`
4. Launch FUSE on PS3
5. Analyze captured packets to see:
   - TDF binary format
   - Exact Blaze protocol messages
   - Authentication flow

### **Export Captured Traffic**

```powershell
# Save for analysis
# Wireshark → File → Export Packet Dissections → As Plain Text
```

---

## 📝 Next Steps After PS3 Testing

1. **Document what you see** in server logs
2. **Capture network traffic** with Wireshark (optional but valuable)
3. **Implement TDF codec** based on real protocol messages
4. **Add TCP socket listener** for raw Blaze protocol
5. **Iterate** - test → fix → test → fix

---

## 💡 Tips

- Keep server logs visible while testing
- Test multiple times to see consistent patterns
- Note any error messages on PS3 screen
- PS3 connection timeout is usually 30-60 seconds
- If authentication works, you'll see "Connecting to EA servers..." for longer

---

**Ready to test with real hardware!** 🎮🌙

Your PS3 will tell you exactly what RestlessMoon needs to implement next.
