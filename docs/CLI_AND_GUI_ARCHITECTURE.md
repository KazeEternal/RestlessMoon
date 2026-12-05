# RestlessMoon Architecture - CLI and GUI Support

## Overview

RestlessMoon is designed to support **two deployment modes**:

1. **CLI Mode (Headless)** - Command-line interface for experienced users, servers, and automation
2. **GUI Mode (Desktop UI)** - Windows desktop application for less experienced users

Both modes share the same **RestlessMoon.Server** core, ensuring identical functionality and behavior.

---

## Current Status

✅ **CLI Mode** - Fully implemented and functional  
⏳ **GUI Mode** - Planned for Phase 2+

---

## CLI Mode (Current Implementation)

### Features
- Traditional `Main()` method entry point
- Command-line argument parsing
- Headless server operation
- Configurable ports and logging
- `--help` and `--version` support
- Cross-platform (Windows, Linux, macOS)

### Usage
```bash
# Default configuration
RestlessMoon.Server

# Custom ports
RestlessMoon.Server --http-port 8080 --blaze-port 44126

# Set log level
RestlessMoon.Server --log-level Info

# Show help
RestlessMoon.Server --help
```

### Command-Line Arguments
| Argument | Description | Default |
|----------|-------------|---------|
| `-h, --help, -?` | Show help message | - |
| `-v, --version` | Show version info | - |
| `--http-port PORT` | Set HTTP admin port | 5000 |
| `--blaze-port PORT` | Set Blaze HTTPS port | 44125 |
| `--log-level LEVEL` | Set log level | Debug |
| `--cert PATH` | TLS certificate path | - |

---

## Planned GUI Mode (Future)

### Concept
A Windows desktop application (WPF, WinForms, or Avalonia) that:
- Wraps the RestlessMoon.Server core
- Provides visual configuration
- Shows real-time server status
- Displays logs in a scrollable window
- Offers system tray integration
- Simplifies FUSE hosts file configuration

### Architecture

```
┌─────────────────────────────────────────┐
│      RestlessMoon.GUI (Desktop App)     │
│  ┌─────────────────────────────────┐   │
│  │  Main Window                     │   │
│  │  - Server status (running/stopped)│  │
│  │  - Configuration UI              │   │
│  │  - Log viewer                    │   │
│  │  - Player list                   │   │
│  │  - System tray icon              │   │
│  └─────────────────────────────────┘   │
│                 │                        │
│                 ▼                        │
│  ┌─────────────────────────────────┐   │
│  │  ServerHost class                │   │
│  │  - Wraps Program.Main()          │   │
│  │  - Subscribes to Logger events   │   │
│  │  - Provides Start/Stop/Restart   │   │
│  └─────────────────────────────────┘   │
└──────────────┬──────────────────────────┘
               │
               ▼
┌──────────────────────────────────────────┐
│  RestlessMoon.Server (Shared Core)       │
│  - Program.Main() entry point            │
│  - Controllers (Redirector, QoS, Admin)  │
│  - RestlessMoon.Logging                  │
│  - RestlessMoon.BlazeProtocol            │
└──────────────────────────────────────────┘
```

### GUI Features (Planned)

#### Main Window
- **Start/Stop Button** - Control server with visual feedback
- **Status Indicator** - Green (running), Red (stopped), Yellow (starting)
- **Configuration Panel**
  - HTTP port input
  - Blaze port input
  - Log level dropdown
  - Certificate path browser
- **Real-time Log Viewer**
  - Scrollable text area
  - Color-coded by log level (Info=white, Warning=yellow, Error=red)
  - Search/filter functionality
- **Player List** (when sessions implemented)
  - Connected players
  - Active lobbies
  - Kick/ban functionality

#### System Tray
- **Minimize to Tray** - Keep server running in background
- **Quick Actions**
  - Start/Stop server
  - Open admin panel (browser)
  - View logs
  - Exit application

#### Setup Wizard (First Launch)
- **Welcome Screen** - Explain RestlessMoon and FUSE
- **Hosts File Configuration**
  - Automatic detection of hosts file
  - Request admin privileges
  - One-click hosts file modification
  - Backup existing hosts file
- **Port Configuration** - Set HTTP and Blaze ports
- **TLS Certificate Setup** - Generate or import certificate
- **Test Connection** - Verify server starts correctly

#### Advanced Features
- **Auto-start with Windows** - Registry entry
- **Multiple Profiles** - Switch between configurations
- **Update Checker** - Notify when new versions available
- **Diagnostics Panel** - Test EA domain resolution, port accessibility
- **Export Logs** - Save logs to file for troubleshooting

---

## Implementation Plan (GUI Mode)

### Phase 1: Core Infrastructure
1. Create `RestlessMoon.GUI` project (WPF/Avalonia)
2. Create `ServerHost` wrapper class
   - `Start()` method calls `Program.Main()` in background task
   - `Stop()` method sends shutdown signal
   - Subscribe to `Logger.EntryWritten` for log forwarding
3. Basic main window with Start/Stop button
4. Log viewer with color-coding

### Phase 2: Configuration UI
1. Configuration panel with form inputs
2. Save/load configuration to JSON file
3. Validate inputs (port ranges, file paths)
4. Pass configuration to `Program.Main()` via arguments

### Phase 3: System Tray & Polish
1. System tray icon with context menu
2. Minimize to tray functionality
3. Balloon notifications (server started/stopped)
4. Application icon and branding

### Phase 4: Setup Wizard
1. First-launch detection
2. Hosts file configuration wizard
3. Certificate generation wizard
4. Port availability checker

### Phase 5: Advanced Features
1. Player list and session management
2. Statistics dashboard (requests, connections)
3. Auto-update functionality
4. Multiple configuration profiles

---

## Code Structure

### Current (CLI Only)
```
RestlessMoon/
└── src/
    ├── RestlessMoon.Server/
    │   ├── Program.cs              ← Main() entry point (CLI)
    │   ├── Controllers/
    │   └── ...
    ├── RestlessMoon.Logging/
    └── RestlessMoon.BlazeProtocol/
```

### Future (CLI + GUI)
```
RestlessMoon/
└── src/
    ├── RestlessMoon.Server/
    │   ├── Program.cs              ← Main() entry point (shared)
    │   ├── ServerHost.cs           ← NEW: Wrapper for GUI
    │   ├── Controllers/
    │   └── ...
    ├── RestlessMoon.GUI/           ← NEW: Desktop UI project
    │   ├── MainWindow.xaml
    │   ├── ViewModels/
    │   ├── Views/
    │   └── App.xaml.cs
    ├── RestlessMoon.Logging/
    └── RestlessMoon.BlazeProtocol/
```

---

## Example: ServerHost Wrapper

```csharp
namespace RestlessMoon.Server;

/// <summary>
/// Wrapper around Program.Main() for GUI hosting.
/// </summary>
public class ServerHost
{
    private Task? _serverTask;
    private CancellationTokenSource? _cts;
    
    public event Action<Logger.LogEntry>? LogReceived;
    public bool IsRunning { get; private set; }
    
    public void Start(ServerConfiguration config)
    {
        if (IsRunning) return;
        
        _cts = new CancellationTokenSource();
        
        // Subscribe to logger
        Logger.EntryWritten += OnLogEntry;
        
        // Start server in background task
        _serverTask = Task.Run(() =>
        {
            var args = BuildArguments(config);
            Program.Main(args);
        }, _cts.Token);
        
        IsRunning = true;
    }
    
    public void Stop()
    {
        if (!IsRunning) return;
        
        _cts?.Cancel();
        _serverTask?.Wait(TimeSpan.FromSeconds(5));
        
        Logger.EntryWritten -= OnLogEntry;
        
        IsRunning = false;
    }
    
    private void OnLogEntry(Logger.LogEntry entry)
    {
        LogReceived?.Invoke(entry);
    }
    
    private string[] BuildArguments(ServerConfiguration config)
    {
        var args = new List<string>();
        args.Add("--http-port");
        args.Add(config.HttpPort.ToString());
        args.Add("--blaze-port");
        args.Add(config.BlazePort.ToString());
        // ... more args
        return args.ToArray();
    }
}
```

---

## Design Principles

1. **Shared Core** - CLI and GUI use identical server logic
2. **No GUI Dependencies in Server** - `RestlessMoon.Server` remains CLI-friendly
3. **Testability** - ServerHost can be unit tested independently
4. **User Choice** - Power users can use CLI, beginners can use GUI
5. **Feature Parity** - GUI should expose all CLI functionality

---

## Benefits

### CLI Mode Benefits
- ✅ Lightweight (no GUI overhead)
- ✅ Automation-friendly (scripts, systemd, Docker)
- ✅ SSH-compatible for remote servers
- ✅ Cross-platform (Linux, macOS, Windows Server)
- ✅ CI/CD friendly

### GUI Mode Benefits
- ✅ User-friendly for beginners
- ✅ Visual feedback and monitoring
- ✅ Easier configuration
- ✅ Real-time log viewing
- ✅ System tray integration
- ✅ One-click hosts file setup

---

## Next Steps

1. ✅ **Complete CLI Mode** - Already done!
2. ⏳ **Implement Blaze Protocol** - Core functionality first
3. ⏳ **Test with FUSE Client** - Verify server works
4. ⏳ **Create RestlessMoon.GUI Project** - GUI wrapper
5. ⏳ **Build Setup Wizard** - User-friendly first-time setup

---

**Current Status:** CLI mode complete with Main() method. Ready for future GUI wrapper.
