# AdGuard Home DNS Configuration for RestlessMoon

## Configure DNS Rewrites in AdGuard Home

Your PS3 (10.0.1.58) is querying gosredirector.ea.com, but AdGuard Home needs to 
redirect it to your RestlessMoon server at 10.0.1.32.

### Steps:

1. **Open AdGuard Home admin panel:**
   - Go to: http://10.0.1.57/
   - Login with your credentials

2. **Navigate to DNS Rewrites:**
   - Click **Filters** in left sidebar
   - Click **DNS rewrites** tab

3. **Add DNS Rewrites for EA Servers:**

   Click "Add DNS rewrite" and add these entries:

   ```
   Domain name: gosredirector.ea.com
   Answer: 10.0.1.32
   ```

   ```
   Domain name: fuse-game.blaze.ea.com
   Answer: 10.0.1.32
   ```

   ```
   Domain name: prod.blaze.ea.com
   Answer: 10.0.1.32
   ```

   ```
   Domain name: *.ea.com
   Answer: 10.0.1.32
   ```

4. **Save and apply changes**

5. **Verify DNS is working:**
   
   From another device on your network:
   ```powershell
   nslookup gosredirector.ea.com 10.0.1.57
   ```
   
   Should return: `10.0.1.32`

---

## Alternative: Quick Test with Custom DNS Entry

If you want to test immediately without configuring all rewrites:

1. **Add single rewrite:**
   ```
   gosredirector.ea.com → 10.0.1.32
   ```

2. **Restart FUSE on PS3**

3. **Watch Visual Studio Output for connections**

---

## Expected Result

After configuring DNS rewrites, when you restart FUSE on PS3:

**Visual Studio Output should show:**
```
🎯 Redirector request from 10.0.1.58
```

**OR you might see a TCP connection attempt** (if game uses raw sockets)

---

## If Still No Connections After DNS Fix

Check if PS3 is actually connecting with network monitoring:

```powershell
# On Windows, watch for connections to your server
netstat -an 1 | Select-String "10.0.1.58"
```

This will show if PS3 is making TCP connections to your server.

---

## Screenshots for AdGuard Home

**Filters → DNS rewrites → Add DNS rewrite:**

```
┌─────────────────────────────────────────────┐
│ Add DNS rewrite                             │
├─────────────────────────────────────────────┤
│ Domain name: gosredirector.ea.com           │
│ Answer: 10.0.1.32                           │
│                                             │
│ [Cancel] [Save]                             │
└─────────────────────────────────────────────┘
```

After adding all rewrites, your list should show:
```
gosredirector.ea.com       → 10.0.1.32
fuse-game.blaze.ea.com     → 10.0.1.32
prod.blaze.ea.com          → 10.0.1.32
*.ea.com                   → 10.0.1.32
```

---

## Quick Verification

After configuring AdGuard Home, verify it's working:

**From PowerShell on your PC:**
```powershell
nslookup gosredirector.ea.com 10.0.1.57
```

**Expected output:**
```
Server:  adguard-home
Address:  10.0.1.57

Name:    gosredirector.ea.com
Address:  10.0.1.32
```

If you see `10.0.1.32` ✅ DNS is configured correctly!

---

Once DNS is fixed, restart FUSE on PS3 and you should see connections in VS!
