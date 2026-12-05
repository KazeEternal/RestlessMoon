# Network Configuration Quick Reference

## ✅ Current Status

**RestlessMoon IS configured to accept connections from ALL network interfaces!**

```csharp
// Program.cs lines 84-85
serverOptions.Listen(IPAddress.Any, config.HttpPort, ...);    // 0.0.0.0:5000
serverOptions.Listen(IPAddress.Any, config.BlazePort, ...);   // 0.0.0.0:44125
```

**`IPAddress.Any` = `0.0.0.0`** - Binds to all network interfaces.

---

## 🌐 What This Means

### Connections Accepted From:

✅ **Localhost (127.0.0.1)**
- Testing on the same machine
- Development and debugging

✅ **LAN Devices (192.168.x.x, 10.x.x.x)**
- PS3 consoles on local network
- Xbox 360 consoles on local network
- Other PCs on local network

✅ **WAN/Internet (with port forwarding)**
- Remote players over the internet
- Friends outside your network
- Public server hosting

✅ **Virtual Interfaces**
- Docker containers
- Virtual machines
- WSL (Windows Subsystem for Linux)

---

## 🎮 Setting Up Clients

### For PS3/Xbox 360 on Same LAN:

**1. Find Your Server IP**
```bash
# Windows
ipconfig | findstr IPv4

# Linux/Mac
ip addr show | grep inet
```

Example: Your server IP is `192.168.1.100`

**2. Update Console Hosts File**

This redirects EA servers to your RestlessMoon server.

**PS3 (requires jailbreak/CFW):**
- Edit: `/dev_hdd0/etc/hosts`
- Add:
  ```
  192.168.1.100 gosredirector.ea.com
  192.168.1.100 gosca.ea.com
  192.168.1.100 gosredirector.online.ea.com
  192.168.1.100 peach.online.ea.com
  ```

**Xbox 360 (requires modded console):**
- Similar process, edit network DNS or hosts file
- Some tools use custom DNS server instead

**3. Launch FUSE**
- Game will connect to your RestlessMoon server automatically
- Check RestlessMoon logs for connection attempts

---

## 🔒 Firewall Configuration

### Windows Firewall (Required!)

**PowerShell (Run as Administrator):**
```powershell
# Allow RestlessMoon HTTP port
New-NetFirewallRule -DisplayName "RestlessMoon HTTP" `
    -Direction Inbound -LocalPort 5000 -Protocol TCP -Action Allow

# Allow RestlessMoon Blaze (HTTPS) port
New-NetFirewallRule -DisplayName "RestlessMoon Blaze" `
    -Direction Inbound -LocalPort 44125 -Protocol TCP -Action Allow
```

**Or use Windows Defender Firewall GUI:**
1. Open Windows Defender Firewall
2. Advanced Settings → Inbound Rules → New Rule
3. Port → TCP → Specific ports: `5000, 44125`
4. Allow the connection
5. Apply to Domain, Private, Public
6. Name: "RestlessMoon"

### Linux Firewall (UFW)

```bash
sudo ufw allow 5000/tcp
sudo ufw allow 44125/tcp
```

### Linux Firewall (iptables)

```bash
sudo iptables -A INPUT -p tcp --dport 5000 -j ACCEPT
sudo iptables -A INPUT -p tcp --dport 44125 -j ACCEPT
```

---

## 🌍 Internet Access (Port Forwarding)

For players **outside** your local network:

**1. Forward Ports on Router:**
- External Port: `5000` → Internal IP: `<server-ip>`, Internal Port: `5000` (TCP)
- External Port: `44125` → Internal IP: `<server-ip>`, Internal Port: `44125` (TCP)

**2. Find Your Public IP:**
```bash
curl ifconfig.me
# or visit https://whatismyipaddress.com/
```

**3. Update Client Hosts Files:**
```
<your-public-ip> gosredirector.ea.com
<your-public-ip> gosca.ea.com
```

**⚠️ Security Warning:**
- Only expose RestlessMoon to the internet if you trust the connected users
- Consider using a VPN for private multiplayer instead
- Monitor logs for suspicious activity

---

## 🧪 Testing Network Binding

### From Same Machine:
```bash
curl http://localhost:5000/
curl http://127.0.0.1:5000/
```

### From LAN Device:
```bash
curl http://<server-lan-ip>:5000/
# Example: curl http://192.168.1.100:5000/
```

### Expected Response:
```json
{
  "name": "RestlessMoon",
  "version": "0.1.0",
  "description": "EA Blaze server replacement for FUSE",
  "status": "Development"
}
```

---

## 🔧 Troubleshooting

### "Connection Refused" from LAN Device

**Check Firewall:**
```powershell
# Windows: Check if ports are open
Test-NetConnection -ComputerName <server-ip> -Port 5000
Test-NetConnection -ComputerName <server-ip> -Port 44125
```

**Check Server is Listening:**
```powershell
# Windows: Check listening ports
netstat -an | findstr :5000
netstat -an | findstr :44125
```

Expected output:
```
TCP    0.0.0.0:5000           0.0.0.0:0              LISTENING
TCP    0.0.0.0:44125          0.0.0.0:0              LISTENING
```

### "SSL/TLS Certificate Error" from Clients

**For Development:**
- Use self-signed certificate (automatic)
- Clients may need to accept certificate warning
- Or patch game to skip certificate validation

**For Production:**
- Generate proper certificate signed by trusted CA
- Or use Let's Encrypt (free)

---

## 📊 Network Modes Summary

| Mode | Binding | Use Case | Configuration |
|------|---------|----------|---------------|
| **Localhost Only** | `IPAddress.Loopback` (127.0.0.1) | Development on same machine | N/A (not current config) |
| **LAN Only** | `IPAddress.Any` (0.0.0.0) | Local network gaming | ✅ Current config + firewall rules |
| **Internet** | `IPAddress.Any` (0.0.0.0) | Public server | Current config + port forwarding |

---

## 🎯 Quick Setup Guide

### For Local LAN Multiplayer (Recommended):

1. **Install RestlessMoon on a PC** (Windows/Linux/Mac)
2. **Open firewall ports** (5000, 44125)
3. **Find your LAN IP** (`ipconfig` or `ip addr`)
4. **Update PS3/Xbox 360 hosts files** to point EA servers to your IP
5. **Start RestlessMoon** (`dotnet run`)
6. **Launch FUSE** on consoles
7. **Check logs** for connection attempts

### For Internet Multiplayer:

1. Follow LAN setup above
2. **Forward ports** on router (5000, 44125)
3. **Give players your public IP**
4. Players update **their** hosts files with your public IP
5. **Monitor bandwidth** (4+ players may use significant upload)

---

## 📝 Configuration Override

**To change ports (if needed):**

```bash
# Command-line
RestlessMoon.Server --http-port 8080 --blaze-port 44126

# Or edit appsettings.json
{
  "RestlessMoon": {
    "HttpPort": 8080,
    "BlazePort": 44126
  }
}
```

**To bind to specific interface only:**

Would need code change in `Program.cs`:
```csharp
// Instead of IPAddress.Any (0.0.0.0):
serverOptions.Listen(IPAddress.Parse("192.168.1.100"), config.HttpPort, ...);
```

---

## ✅ Summary

**Current RestlessMoon Configuration:**
- ✅ Listens on **ALL network interfaces** (`0.0.0.0`)
- ✅ Accepts connections from **localhost, LAN, and WAN**
- ✅ Ready for **local and internet multiplayer**
- ⚠️ Requires **firewall rules** to allow inbound connections
- ⚠️ Requires **port forwarding** for internet access

**No code changes needed for network multiplayer!**

---

**Last Updated:** 2026-07-14  
**RestlessMoon Version:** 0.1.0
