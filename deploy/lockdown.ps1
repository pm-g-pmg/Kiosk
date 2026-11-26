#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Kiosk lockdown for the shared café Windows account: no shell, Task Manager, Run box, registry
  editor, Control Panel, drive browsing, or way to stop the kiosk client.

.DESCRIPTION
  Applies per-user policies to the shared account's registry hive (loading NTUSER.DAT if the user
  isn't logged on) plus a few machine-wide settings. Optionally replaces the user's shell with the
  kiosk client, so Explorer (desktop, Start menu, taskbar) never runs for that account.

  This is the baseline "registry policy" approach. For the strongest lockdown on Windows 10/11
  Enterprise/Education, ALSO use Shell Launcher v2 and AppLocker / WDAC (see docs/SECURITY.md) —
  DisallowRun below only stops programs started via Explorer, not ones started by other programs.

  Re-run with -Undo to remove the per-user policies.

.EXAMPLE
  .\lockdown.ps1 -KioskUser Cafe -ReplaceShell
#>
param(
  [Parameter(Mandatory)] [string] $KioskUser,
  [string] $ClientExe = "$env:ProgramFiles\CafeKiosk\Client\KioskClient.exe",
  [switch] $ReplaceShell,
  [switch] $Undo
)
$ErrorActionPreference = 'Stop'

# --- Resolve the account and its hive -------------------------------------------------------
$account = New-Object System.Security.Principal.NTAccount($KioskUser)
$sid = $account.Translate([System.Security.Principal.SecurityIdentifier]).Value

$admins = Get-LocalGroupMember -SID 'S-1-5-32-544' -ErrorAction SilentlyContinue | Where-Object { $_.SID.Value -eq $sid }
if ($admins) {
  throw "$KioskUser is a member of Administrators. The shared café account must be a standard user — remove it from Administrators first."
}

$hiveKey = "Registry::HKEY_USERS\$sid"
$loadedHere = $false
if (-not (Test-Path $hiveKey)) {
  $profilePath = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid").ProfileImagePath
  if (-not $profilePath) { throw "No profile for $KioskUser yet — log in as that user once, then re-run." }
  reg.exe load "HKU\$sid" (Join-Path $profilePath 'NTUSER.DAT') | Out-Null
  $loadedHere = $true
}

function Set-Policy([string]$path, [string]$name, $value, [string]$type = 'DWord') {
  $full = "$hiveKey\$path"
  if ($Undo) { Remove-ItemProperty -Path $full -Name $name -ErrorAction SilentlyContinue; return }
  if (-not (Test-Path $full)) { New-Item -Path $full -Force | Out-Null }
  New-ItemProperty -Path $full -Name $name -Value $value -PropertyType $type -Force | Out-Null
}

try {
  $sys = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'
  $exp = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'

  # Ctrl+Alt+Del screen: no Task Manager, lock, password change, sign-out
  Set-Policy $sys 'DisableTaskMgr' 1
  Set-Policy $sys 'DisableLockWorkstation' 1
  Set-Policy $sys 'DisableChangePassword' 1
  Set-Policy $sys 'DisableRegistryTools' 1
  Set-Policy 'Software\Policies\Microsoft\Windows\System' 'DisableCMD' 1

  # Explorer / shell restrictions
  Set-Policy $exp 'NoRun' 1
  Set-Policy $exp 'NoControlPanel' 1
  Set-Policy $exp 'NoLogoff' 1
  Set-Policy $exp 'NoWinKeys' 1
  Set-Policy $exp 'NoViewContextMenu' 1
  Set-Policy $exp 'NoTrayContextMenu' 1
  Set-Policy $exp 'NoFind' 1
  Set-Policy $exp 'NoDesktop' 1
  Set-Policy $exp 'NoDrives' 0x03FFFFFF          # hide all drive letters
  Set-Policy $exp 'NoViewOnDrive' 0x03FFFFFF     # and block browsing them
  Set-Policy $exp 'NoFileMenu' 1
  Set-Policy $exp 'NoFolderOptions' 1

  # Block common escape tools when launched via Explorer
  Set-Policy $exp 'DisallowRun' 1
  $dr = "$exp\DisallowRun"
  $blocked = 'cmd.exe','powershell.exe','powershell_ise.exe','pwsh.exe','regedit.exe','taskmgr.exe','mmc.exe',
             'wscript.exe','cscript.exe','mshta.exe','control.exe','explorer.exe','msconfig.exe','resmon.exe','perfmon.exe','wt.exe'
  if ($Undo) { Remove-Item "$hiveKey\$dr" -Recurse -ErrorAction SilentlyContinue }
  else { $i = 1; foreach ($b in $blocked) { Set-Policy $dr "$i" $b 'String'; $i++ } }

  # Per-user shell replacement: the kiosk client IS the shell (no desktop / Start / taskbar).
  $winlogon = 'Software\Microsoft\Windows NT\CurrentVersion\Winlogon'
  if ($ReplaceShell -or $Undo) { Set-Policy $winlogon 'Shell' "`"$ClientExe`"" 'String' }
}
finally {
  if ($loadedHere) { [gc]::Collect(); Start-Sleep 1; reg.exe unload "HKU\$sid" | Out-Null }
}

# --- Machine-wide -----------------------------------------------------------------------------
$hklmSys = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
if (-not $Undo) {
  New-ItemProperty $hklmSys -Name 'HideFastUserSwitching' -Value 1 -PropertyType DWord -Force | Out-Null

  # Browsers: no DevTools (a script console is a shell), no local file browsing.
  foreach ($b in 'Google\Chrome','Microsoft\Edge') {
    $k = "HKLM:\SOFTWARE\Policies\$b"
    New-Item $k -Force | Out-Null
    New-ItemProperty $k -Name 'DeveloperToolsAvailability' -Value 2 -PropertyType DWord -Force | Out-Null
    New-Item "$k\URLBlocklist" -Force | Out-Null
    New-ItemProperty "$k\URLBlocklist" -Name '1' -Value 'file://*' -PropertyType String -Force | Out-Null
  }
}

Write-Host ($(if ($Undo) { "Lockdown removed for $KioskUser." } else { "Lockdown applied for $KioskUser. Sign that user out and back in for it to take effect." })) -ForegroundColor Green
Write-Host "Remember: the patron must never know an administrator password, and BIOS/boot-from-USB should be locked."
