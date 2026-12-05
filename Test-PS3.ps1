# RestlessMoon PS3 Testing Helper Script
# Quick commands for testing with real PS3 hardware

param(
    [Parameter(Mandatory=$false)]
    [ValidateSet("start", "logs", "check", "help")]
    [string]$Command = "help"
)

$ServerPath = "D:\Development\RestlessMoon\src\RestlessMoon.Server"
$ServerIp = "10.0.1.32"

function Show-Help {
    Write-Host ""
    Write-Host "╔═══════════════════════════════════════════════════════╗" -ForegroundColor Cyan
    Write-Host "║   🌙 RestlessMoon PS3 Testing Helper 🎮               ║" -ForegroundColor Cyan
    Write-Host "╚═══════════════════════════════════════════════════════╝" -ForegroundColor Cyan
    Write-Host ""
    Write-Host "Usage: .\Test-PS3.ps1 [command]" -ForegroundColor Yellow
    Write-Host ""
    Write-Host "Commands:" -ForegroundColor Cyan
    Write-Host "  start   - Start RestlessMoon server and monitor logs" -ForegroundColor Gray
    Write-Host "  logs    - Watch server logs in real-time" -ForegroundColor Gray
    Write-Host "  check   - Verify network connectivity" -ForegroundColor Gray
    Write-Host "  help    - Show this help message" -ForegroundColor Gray
    Write-Host ""
    Write-Host "Examples:" -ForegroundColor Cyan
    Write-Host "  .\Test-PS3.ps1 start   # Start server" -ForegroundColor Gray
    Write-Host "  .\Test-PS3.ps1 logs    # Watch logs" -ForegroundColor Gray
    Write-Host ""
    Write-Host "Setup:" -ForegroundColor Cyan
    Write-Host "  1. Configure DNS on router:" -ForegroundColor Gray
    Write-Host "     gosredirector.ea.com → $ServerIp" -ForegroundColor DarkGray
    Write-Host "  2. Run: .\Test-PS3.ps1 start" -ForegroundColor Gray
    Write-Host "  3. Launch FUSE on PS3, go Online" -ForegroundColor Gray
    Write-Host "  4. Watch logs for connection attempts" -ForegroundColor Gray
    Write-Host ""
}

function Start-Server {
    Write-Host ""
    Write-Host "🚀 Starting RestlessMoon Server..." -ForegroundColor Cyan
    Write-Host "━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━" -ForegroundColor DarkGray
    Write-Host ""
    
    # Check if already running
    $existing = Get-Process -Name dotnet -ErrorAction SilentlyContinue | 
        Where-Object { $_.Path -like "*RestlessMoon*" }
    
    if ($existing) {
        Write-Host "⚠️ Server already running (PID: $($existing.Id))" -ForegroundColor Yellow
        Write-Host ""
        $response = Read-Host "Stop and restart? (y/n)"
        if ($response -eq 'y') {
            Stop-Process -Id $existing.Id -Force
            Start-Sleep -Seconds 2
        } else {
            Write-Host "Keeping existing server running" -ForegroundColor Gray
            Watch-Logs
            return
        }
    }
    
    Write-Host "📍 Server IP: $ServerIp" -ForegroundColor Green
    Write-Host "🌐 Endpoints:" -ForegroundColor Cyan
    Write-Host "   • HTTP:  http://${ServerIp}:5000" -ForegroundColor Gray
    Write-Host "   • HTTPS: https://${ServerIp}:44125" -ForegroundColor Gray
    Write-Host ""
    Write-Host "🔍 PS3 should connect to:" -ForegroundColor Cyan
    Write-Host "   • gosredirector.ea.com (DNS → $ServerIp)" -ForegroundColor Gray
    Write-Host ""
    Write-Host "Starting server..." -ForegroundColor Yellow
    Write-Host ""
    
    # Start server in new window
    Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$ServerPath'; dotnet run"
    
    Start-Sleep -Seconds 3
    
    Write-Host "✅ Server started!" -ForegroundColor Green
    Write-Host ""
    Write-Host "📋 Watching logs..." -ForegroundColor Cyan
    Write-Host "━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━" -ForegroundColor DarkGray
    Write-Host ""
    
    Start-Sleep -Seconds 2
    Watch-Logs
}

function Watch-Logs {
    $logDir = Join-Path $ServerPath "logs"
    
    if (-not (Test-Path $logDir)) {
        Write-Host "⚠️ Log directory not found: $logDir" -ForegroundColor Yellow
        Write-Host "Server may not have started yet. Wait a few seconds..." -ForegroundColor Gray
        return
    }
    
    $logFile = Get-ChildItem $logDir -Filter "*.log" | 
        Sort-Object LastWriteTime -Descending | 
        Select-Object -First 1
    
    if (-not $logFile) {
        Write-Host "⚠️ No log file found yet. Wait for server to start..." -ForegroundColor Yellow
        return
    }
    
    Write-Host "📄 Log file: $($logFile.Name)" -ForegroundColor Cyan
    Write-Host ""
    Write-Host "👀 Watching for PS3 connections (Ctrl+C to stop)..." -ForegroundColor Yellow
    Write-Host "━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━" -ForegroundColor DarkGray
    Write-Host ""
    
    # Show last 10 lines first
    Get-Content $logFile.FullName -Tail 10
    Write-Host ""
    Write-Host "━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━" -ForegroundColor DarkGray
    Write-Host ""
    
    # Watch for new lines
    Get-Content $logFile.FullName -Wait -Tail 0
}

function Check-Network {
    Write-Host ""
    Write-Host "🔍 Network Connectivity Check" -ForegroundColor Cyan
    Write-Host "━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━" -ForegroundColor DarkGray
    Write-Host ""
    
    # Server IP
    Write-Host "📍 Server IP: $ServerIp" -ForegroundColor Green
    Write-Host ""
    
    # Check if server is listening
    Write-Host "🎧 Checking if server is listening..." -ForegroundColor Cyan
    $listeners = netstat -an | Select-String "5000|44125" | Select-String "LISTENING"
    
    if ($listeners) {
        Write-Host "✅ Server is listening on:" -ForegroundColor Green
        $listeners | ForEach-Object {
            $line = $_.Line.Trim() -replace '\s+', ' '
            $parts = $line -split ' '
            Write-Host "   • $($parts[1])" -ForegroundColor Gray
        }
    } else {
        Write-Host "❌ Server is NOT listening on ports 5000 or 44125" -ForegroundColor Red
        Write-Host "   Run: .\Test-PS3.ps1 start" -ForegroundColor Yellow
    }
    
    Write-Host ""
    
    # Check firewall rules
    Write-Host "🔥 Checking firewall rules..." -ForegroundColor Cyan
    $rules = Get-NetFirewallRule -DisplayName "RestlessMoon*" -ErrorAction SilentlyContinue
    
    if ($rules) {
        Write-Host "✅ Firewall rules exist:" -ForegroundColor Green
        $rules | ForEach-Object {
            $port = (Get-NetFirewallPortFilter -AssociatedNetFirewallRule $_).LocalPort
            Write-Host "   • $($_.DisplayName) - Port $port" -ForegroundColor Gray
        }
    } else {
        Write-Host "⚠️ No firewall rules found" -ForegroundColor Yellow
        Write-Host "   PS3 may not be able to connect" -ForegroundColor Gray
    }
    
    Write-Host ""
    
    # Test local connectivity
    Write-Host "🧪 Testing local connectivity..." -ForegroundColor Cyan
    
    try {
        $response = Invoke-WebRequest -Uri "http://localhost:5000/" -Method GET -UseBasicParsing -TimeoutSec 2 -ErrorAction Stop
        Write-Host "✅ HTTP endpoint responding (localhost)" -ForegroundColor Green
    } catch {
        Write-Host "❌ HTTP endpoint not responding" -ForegroundColor Red
    }
    
    try {
        $response = Invoke-WebRequest -Uri "https://localhost:44125/" -Method GET -UseBasicParsing -SkipCertificateCheck -TimeoutSec 2 -ErrorAction Stop
        Write-Host "✅ HTTPS endpoint responding (localhost)" -ForegroundColor Green
    } catch {
        Write-Host "❌ HTTPS endpoint not responding" -ForegroundColor Red
    }
    
    Write-Host ""
    Write-Host "📝 PS3 Setup:" -ForegroundColor Cyan
    Write-Host "  Configure DNS on router (or PS3 custom DNS):" -ForegroundColor Gray
    Write-Host "    gosredirector.ea.com       → $ServerIp" -ForegroundColor Yellow
    Write-Host "    fuse-game.blaze.ea.com     → $ServerIp" -ForegroundColor Yellow
    Write-Host "    prod.blaze.ea.com          → $ServerIp" -ForegroundColor Yellow
    Write-Host ""
}

# Main
switch ($Command) {
    "start" { Start-Server }
    "logs" { Watch-Logs }
    "check" { Check-Network }
    "help" { Show-Help }
    default { Show-Help }
}
