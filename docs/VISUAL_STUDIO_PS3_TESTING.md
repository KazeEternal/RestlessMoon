# Visual Studio PS3 Testing Quick Guide

## 🎮 Testing RestlessMoon with Your PS3 in Visual Studio

You already have the solution open - here's how to test!

---

## 🚀 Step-by-Step

### **1. Select the PS3 Testing Profile**

At the top of Visual Studio, find the debug dropdown:
```
┌─────────────────────────────────────┐
│ RestlessMoon (PS3 Testing)  ▼  ▶️   │  ← Click this dropdown
└─────────────────────────────────────┘
```

**Select:** `RestlessMoon (PS3 Testing)`

This profile:
- Binds to `0.0.0.0:5000` and `0.0.0.0:44125` (accessible from PS3)
- Won't open a browser
- Shows all output in VS

---

### **2. Start the Server**

**Option A: With Debugging (recommended)**
- Press **F5**
- Lets you set breakpoints and inspect PS3 requests

**Option B: Without Debugging (faster)**
- Press **Ctrl+F5**
- Starts faster, but no breakpoints

---

### **3. Watch for PS3 Connections**

Open the Output window:
- **View → Output** (or **Ctrl+Alt+O**)
- You'll see console output in real-time
- Look for:
  ```
  🌙 RestlessMoon EA Blaze Server
     Version: 0.1.0
     Mode: CLI (Headless)

  Now listening on: http://0.0.0.0:5000
  Now listening on: https://0.0.0.0:44125
  
  🎯 Redirector request from 10.0.1.42  ← PS3 connected!
  🔐 Auth request for user: ...
  ```

---

### **4. Set Breakpoints (Optional but Powerful!)**

**Recommended Breakpoints:**

**A. Authentication Request**
1. Open: `src/RestlessMoon.Server/Controllers/RedirectorController.cs`
2. Find line ~75: `public IActionResult Authenticate([FromBody] AuthRequest request)`
3. Click left margin to add red dot breakpoint 🔴
4. When PS3 connects, VS will **pause** and show you:
   - Request body (what the PS3 sent)
   - Headers
   - Client IP address
   - All variables

**B. Server Discovery**
1. Same file, line ~20: `public IActionResult GetServers()`
2. Add breakpoint
3. See when PS3 asks for server list

**When breakpoint hits:**
- Hover over variables to see values
- Use **Watch** window (Debug → Windows → Watch)
- Use **Immediate** window to run code (Debug → Windows → Immediate)
- Press **F5** to continue, **F10** to step over, **F11** to step into

---

## 🔍 What to Look For

### **Expected Flow:**

```
1. PS3 connects → GetServers() called
   ↓
2. PS3 chooses server → Authenticate() called
   ↓
3. Authentication succeeds (returns sess token)
   ↓
4. Game tries TDF protocol → FAILS (we return JSON)
   ↓
5. PS3 disconnects after timeout
```

### **In the Output Window:**

✅ **Good Signs:**
```
🎯 Redirector request from 10.0.1.42
🔐 Auth request for user: player@ps3.local
✅ Authentication succeeded for player@ps3.local
```

❌ **Expected Failures (not bugs!):**
```
⚠️ Game disconnects after auth
⚠️ No further requests after initial connection
```

**Why?** The game expects **TDF binary protocol**, not JSON. This tells you TDF codec is the next priority!

---

## 💡 Visual Studio Pro Tips

### **Hot Reload**
While debugging, you can **edit code** and it applies immediately:
1. Set breakpoint in `Authenticate()`
2. PS3 connects → breakpoint hits
3. Edit response format
4. Continue (F5) → PS3 sees new response!

### **Watch Window**
See variables update in real-time:
- Debug → Windows → Watch → Watch 1
- Type: `request.Email`
- See PS3's email as it comes in

### **Immediate Window**
Run code while paused:
- Debug → Windows → Immediate
- Type: `request.Platform`
- Press Enter → see "PS3" or "XENON"

### **Call Stack**
See how you got to current code:
- Debug → Windows → Call Stack
- Shows full execution path

### **Locals Window**
See all local variables:
- Debug → Windows → Locals
- Auto-updates as you step through

---

## 🛠️ Network Setup Reminder

### **Before Testing:**

1. **Configure Router DNS:**
   ```
   gosredirector.ea.com       → 10.0.1.32
   fuse-game.blaze.ea.com     → 10.0.1.32
   prod.blaze.ea.com          → 10.0.1.32
   ```

2. **Firewall Rules (already done):**
   - Port 5000: HTTP
   - Port 44125: HTTPS

3. **Server binds to all interfaces:**
   - `0.0.0.0` means PS3 can connect from LAN

---

## 🎯 Testing Workflow

### **Quick Test Loop:**

```
1. Press F5 in Visual Studio
   ↓
2. Launch FUSE on PS3, go Online
   ↓
3. Watch Output window for connections
   ↓
4. (Optional) Hit breakpoint, inspect request
   ↓
5. Note what works / what fails
   ↓
6. Stop server (Shift+F5)
   ↓
7. Update code based on findings
   ↓
8. Repeat!
```

### **What You'll Discover:**

- ✅ PS3 **does** connect
- ✅ You'll see **exact requests** from game
- ❌ Authentication **fails** (needs TDF codec)
- ❌ Game **disconnects** (expected)

**This tells you:** Next priority is implementing **TDF binary protocol**!

---

## 📊 Debug vs. Release

| Mode | Start | Speed | Features |
|------|-------|-------|----------|
| **Debug (F5)** | Slower | Slower | Breakpoints, inspect, hot reload |
| **Release (Ctrl+F5)** | Faster | Faster | No debugging features |

**For PS3 testing:** Use **Debug (F5)** so you can inspect requests!

---

## 🚨 Troubleshooting

### **"Server already running"**
- Stop debugging: **Shift+F5**
- Or: Debug → Stop Debugging

### **"Can't bind to port"**
- Another instance running
- Check Task Manager → End `RestlessMoon.Server.exe`

### **PS3 not connecting**
1. Verify DNS: `nslookup gosredirector.ea.com` (from another device)
2. Check firewall: Windows Security → Firewall
3. Verify server listening: Output window should show "Now listening on..."

### **No output in Output window**
- View → Output (Ctrl+Alt+O)
- Dropdown at top should say "RestlessMoon.Server - ASP.NET Core Web Server"

---

## 🎉 You're Ready!

**Steps:**
1. ✅ Select "RestlessMoon (PS3 Testing)" profile
2. ✅ Press **F5**
3. ✅ Watch Output window
4. ✅ Launch FUSE on PS3 → Online

**The PS3 will show you exactly what to implement next!** 🎮🌙

---

**Pro Tip:** Set a breakpoint on `Authenticate()` line 75 - when your PS3 connects, you'll see exactly what it's sending! 🔍
