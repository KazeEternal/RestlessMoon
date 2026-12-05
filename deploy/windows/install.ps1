# RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
# SPDX-License-Identifier: AGPL-3.0-or-later
# See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).
# RestlessMoon for Windows: firewall rules + start at boot (as a scheduled task).
# Run in an elevated PowerShell from the folder holding this script:
#   powershell -ExecutionPolicy Bypass -File .\install.ps1
# Optional: -AdvertiseHost <ip>  (the address the PS3s should connect to; default: this PC's LAN IP)
param([string]$AdvertiseHost = "")
$ErrorActionPreference = "Stop"
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Run this from an elevated PowerShell (Run as administrator)."; exit 1 }

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe  = Join-Path $root "app\RestlessMoon.Server.exe"
$data = Join-Path $root "data"
if (-not (Test-Path $exe)) { Write-Host "Can't find $exe"; exit 1 }

Write-Host "== .NET runtime"
$rt = & dotnet --list-runtimes 2>$null | Select-String "Microsoft.AspNetCore.App (8|9|10|11)\."
if (-not $rt) {
    Write-Host "The ASP.NET Core runtime (8 or newer) is missing. Install it with:"
    Write-Host "  winget install Microsoft.DotNet.AspNetCore.10"
    Write-Host "then run this script again."; exit 1 }

Write-Host "== firewall"
Get-NetFirewallRule -DisplayName "RestlessMoon*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName "RestlessMoon (TCP)" -Direction Inbound -Program $exe -Protocol TCP -Action Allow | Out-Null
New-NetFirewallRule -DisplayName "RestlessMoon (UDP)" -Direction Inbound -Program $exe -Protocol UDP -Action Allow | Out-Null

Write-Host "== start at boot"
$argLine = "--data-dir `"$data`""
if ($AdvertiseHost) { $argLine += " --advertise-host $AdvertiseHost" }
$action    = New-ScheduledTaskAction -Execute $exe -Argument $argLine -WorkingDirectory (Split-Path $exe)
$trigger   = New-ScheduledTaskTrigger -AtStartup
$principal = New-ScheduledTaskPrincipal -UserId "SYSTEM" -LogonType ServiceAccount -RunLevel Highest
$settings  = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
Register-ScheduledTask -TaskName "RestlessMoon" -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Start-ScheduledTask -TaskName "RestlessMoon"
Start-Sleep 6

Write-Host ""
Write-Host "RestlessMoon is running and will start with Windows."
$code = Join-Path $data "setup-code.txt"
if (Test-Path $code) { Write-Host "Setup code for the first admin account: $(Get-Content $code)" }
Write-Host "Admin site: https://localhost:8443/"
Write-Host "Logs: $(Join-Path $root 'app\logs')"
Write-Host "Stop:      Stop-ScheduledTask RestlessMoon      Remove: Unregister-ScheduledTask RestlessMoon"
