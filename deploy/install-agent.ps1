#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Installs the Café Kiosk agent (Windows service, runs as SYSTEM) and kiosk UI on one café PC.

.DESCRIPTION
  1. Copies Agent\ and Client\ to C:\Program Files\CafeKiosk (admin-writable only).
  2. Writes the agent config (backend URL, client path). No secrets go in config files.
  3. Stores the machine key (from the admin console's "Register PC" page) with DPAPI in
     %ProgramData%\CafeKiosk\secrets, ACL'd to SYSTEM + Administrators only.
  4. Registers and starts the KioskAgent service (auto-start, restart on failure).
  5. Optionally applies the kiosk lockdown to the shared café user (lockdown.ps1): -Mode Desktop
     (default: normal Windows desktop, any installed program) or -Mode Shell (kiosk client only).

.EXAMPLE
  .\install-agent.ps1 -BackendUrl https://kiosk.mycafe.example/ -KioskUser Cafe -Lockdown
  .\install-agent.ps1 -BackendUrl https://kiosk.mycafe.example/ -KioskUser Cafe -Lockdown -Mode Shell
#>
param(
  [Parameter(Mandatory)] [string] $BackendUrl,
  [string] $SourceDir = $PSScriptRoot,
  [string] $InstallDir = "$env:ProgramFiles\CafeKiosk",
  [Parameter(Mandatory)] [string] $KioskUser,   # the café's shared Windows account
  [switch] $Lockdown,
  [ValidateSet('Desktop', 'Shell')] [string] $Mode = 'Desktop',
  [string[]] $AllowPath = @(),
  [switch] $ReplaceShell   # same as -Mode Shell
)
if ($ReplaceShell) { $Mode = 'Shell' }
$ErrorActionPreference = 'Stop'

if (-not ($BackendUrl -match '^https://')) { throw "BackendUrl must be https:// (Techloq credentials travel over this link)." }
foreach ($d in 'Agent','Client') { if (-not (Test-Path (Join-Path $SourceDir $d))) { throw "Missing $SourceDir\$d (run publish.ps1 first)." } }

$svc = Get-Service KioskAgent -ErrorAction SilentlyContinue
if ($svc) { Write-Host "Stopping existing service..."; Stop-Service KioskAgent -Force; Start-Sleep 2 }
Get-Process KioskClient -ErrorAction SilentlyContinue | Stop-Process -Force

Write-Host "Copying files to $InstallDir ..."
New-Item -ItemType Directory -Force $InstallDir | Out-Null
foreach ($d in 'Agent','Client') {
  $target = Join-Path $InstallDir $d
  New-Item -ItemType Directory -Force $target | Out-Null
  $keep = Join-Path $target 'appsettings.json'
  $existing = if (Test-Path $keep) { Get-Content $keep -Raw } else { $null }
  Copy-Item (Join-Path $SourceDir "$d\*") $target -Recurse -Force
  if ($d -eq 'Agent' -and $existing) { Set-Content $keep $existing -Encoding UTF8 }  # keep local config on upgrade
}

# Install dir: SYSTEM/Administrators full control, Users read+execute only (no write = no tampering).
$acl = New-Object System.Security.AccessControl.DirectorySecurity
$acl.SetAccessRuleProtection($true, $false)
$inh = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit'
$none = [System.Security.AccessControl.PropagationFlags]::None
foreach ($sid in 'S-1-5-18','S-1-5-32-544') {
  $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule((New-Object System.Security.Principal.SecurityIdentifier $sid), 'FullControl', $inh, $none, 'Allow')))
}
$acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule((New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-32-545'), 'ReadAndExecute', $inh, $none, 'Allow')))
Set-Acl $InstallDir $acl

# Agent config
$cfgPath = Join-Path $InstallDir 'Agent\appsettings.json'
$cfg = Get-Content $cfgPath -Raw | ConvertFrom-Json
$cfg.Agent.BackendUrl = $BackendUrl
$cfg.Agent.ClientExecutable = (Join-Path $InstallDir 'Client\KioskClient.exe')
$cfg | ConvertTo-Json -Depth 10 | Set-Content $cfgPath -Encoding UTF8

# Client config: record the café account. Sign-out cleanup only ever runs as this account.
$clientCfg = Join-Path $InstallDir 'Client\client.json'
$json = Get-Content $clientCfg -Raw
$json = [regex]::Replace($json, '"KioskUser"\s*:\s*"[^"]*"', ('"KioskUser": "' + ($KioskUser -replace '["\\]', '') + '"'))
Set-Content $clientCfg $json -Encoding UTF8

$agentExe = Join-Path $InstallDir 'Agent\KioskAgent.exe'
Write-Host ""
Write-Host "Register this PC in the admin console (PCs > Register PC) and paste its machine key below."
& $agentExe --set-machine-key
if ($LASTEXITCODE -ne 0) { throw "Storing the machine key failed." }

if (-not $svc) {
  New-Service -Name KioskAgent -DisplayName 'Café Kiosk Agent' -BinaryPathName "`"$agentExe`"" `
    -StartupType Automatic -Description 'Applies the Techloq filtering profile for the signed-in café patron.' | Out-Null
}
sc.exe failure KioskAgent reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null
sc.exe failureflag KioskAgent 1 | Out-Null
# Event log source for the service's logs
if (-not [System.Diagnostics.EventLog]::SourceExists('KioskAgent')) { New-EventLog -LogName Application -Source KioskAgent }
Start-Service KioskAgent
Write-Host "KioskAgent service started." -ForegroundColor Green

if ($Lockdown) {
  & (Join-Path $PSScriptRoot 'lockdown.ps1') -KioskUser $KioskUser -ClientExe (Join-Path $InstallDir 'Client\KioskClient.exe') -Mode $Mode -AllowPath $AllowPath
}

Write-Host ""
Write-Host "Done. Check: Event Viewer > Application > source 'KioskAgent', and the PC shows 'online' in the admin console."
