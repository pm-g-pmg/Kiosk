#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Kiosk lockdown for the shared café Windows account. Works on Home, Pro, Enterprise and Education;
  picks the strongest mechanism the edition supports.

.DESCRIPTION
  -Mode Desktop (default)
      Patrons get the normal Windows desktop and can use ANY installed program. Blocked: admin and
      escape tools (Task Manager, cmd, PowerShell, registry editor, MMC, script hosts), Control Panel,
      lock / sign-out / switch user, browser DevTools.
  -Mode Shell
      The kiosk client replaces Explorer for the café user: no desktop, Start menu or taskbar.
      Patrons start programs only from the session bar's launchers (client.json). Also hides drives.

  -BlockUserPrograms (default ON)
      Programs may run only from Windows and Program Files, so a patron can't download and run a
      portable VPN / proxy / Tor build to get around the filter. Installed programs and Store apps
      still work.
        Enterprise / Education / IoT Enterprise: AppLocker (also denies the admin tools above per-user).
        Pro / Home: Software Restriction Policies (blocks running anything from user profiles).
      Use -AllowPath to allow extra folders (e.g. a program installed outside Program Files).

  The kiosk client works the same in both modes: it covers the screen while nobody is signed in,
  and on sign-out closes everything the patron opened and wipes their files (client.json).

  Re-run with -Undo to remove the per-user policies, AppLocker/SRP rules and shell replacement.

.EXAMPLE
  .\lockdown.ps1 -KioskUser Cafe
  .\lockdown.ps1 -KioskUser Cafe -Mode Shell
  .\lockdown.ps1 -KioskUser Cafe -AllowPath 'C:\Games\*'
  .\lockdown.ps1 -KioskUser Cafe -Undo
#>
param(
  [Parameter(Mandatory)] [string] $KioskUser,
  [ValidateSet('Desktop', 'Shell')] [string] $Mode = 'Desktop',
  [string] $ClientExe = "$env:ProgramFiles\CafeKiosk\Client\KioskClient.exe",
  [bool] $BlockUserPrograms = $true,
  [string[]] $AllowPath = @(),
  [switch] $ReplaceShell,   # kept for compatibility: same as -Mode Shell
  [switch] $Undo
)
$ErrorActionPreference = 'Stop'
if ($ReplaceShell) { $Mode = 'Shell' }

# --- Edition --------------------------------------------------------------------------------
$edition = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID
$appLockerEditions = 'Enterprise', 'EnterpriseS', 'EnterpriseN', 'Education', 'EducationN', 'IoTEnterprise', 'IoTEnterpriseS', 'ServerStandard', 'ServerDatacenter'
$useAppLocker = $appLockerEditions -contains $edition
Write-Host "Windows edition: $edition  ->  program blocking via $(if ($useAppLocker) { 'AppLocker' } else { 'Software Restriction Policies' })"

# --- Account and its registry hive ----------------------------------------------------------
$sid = (New-Object System.Security.Principal.NTAccount($KioskUser)).Translate([System.Security.Principal.SecurityIdentifier]).Value
$isAdmin = Get-LocalGroupMember -SID 'S-1-5-32-544' -ErrorAction SilentlyContinue | Where-Object { $_.SID.Value -eq $sid }
if ($isAdmin -and -not $Undo) {
  throw "$KioskUser is a member of Administrators. The shared café account must be a standard user — remove it from Administrators first."
}

$hiveKey = "Registry::HKEY_USERS\$sid"
$loadedHere = $false
if (-not (Test-Path $hiveKey)) {
  $profilePath = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid" -ErrorAction SilentlyContinue).ProfileImagePath
  if (-not $profilePath) { throw "No profile for $KioskUser yet — sign in as that user once, then re-run." }
  reg.exe load "HKU\$sid" (Join-Path $profilePath 'NTUSER.DAT') | Out-Null
  $loadedHere = $true
}

function Set-UserPolicy([string]$path, [string]$name, $value, [string]$type = 'DWord', [bool]$apply = $true) {
  $full = "$hiveKey\$path"
  if ($Undo -or -not $apply) { Remove-ItemProperty -Path $full -Name $name -ErrorAction SilentlyContinue; return }
  if (-not (Test-Path $full)) { New-Item -Path $full -Force | Out-Null }
  New-ItemProperty -Path $full -Name $name -Value $value -PropertyType $type -Force | Out-Null
}

$escapeTools = 'cmd.exe', 'powershell.exe', 'powershell_ise.exe', 'pwsh.exe', 'regedit.exe', 'regedt32.exe', 'taskmgr.exe',
               'mmc.exe', 'wscript.exe', 'cscript.exe', 'mshta.exe', 'msconfig.exe', 'resmon.exe', 'perfmon.exe', 'wt.exe',
               'reg.exe', 'sc.exe', 'taskkill.exe', 'netsh.exe', 'certutil.exe', 'bitsadmin.exe', 'control.exe'

try {
  $sys = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'
  $exp = 'Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'
  $shellMode = $Mode -eq 'Shell'

  # Both modes: no Task Manager / lock / sign-out / password change / registry tools / cmd / Control Panel
  Set-UserPolicy $sys 'DisableTaskMgr' 1
  Set-UserPolicy $sys 'DisableLockWorkstation' 1
  Set-UserPolicy $sys 'DisableChangePassword' 1
  Set-UserPolicy $sys 'DisableRegistryTools' 1
  Set-UserPolicy 'Software\Policies\Microsoft\Windows\System' 'DisableCMD' 1
  Set-UserPolicy $exp 'NoControlPanel' 1
  Set-UserPolicy $exp 'NoLogoff' 1

  # Shell mode only: hide everything Explorer-related
  foreach ($p in @(
      @('NoRun', 1), @('NoWinKeys', 1), @('NoViewContextMenu', 1), @('NoTrayContextMenu', 1), @('NoFind', 1),
      @('NoDesktop', 1), @('NoDrives', 0x03FFFFFF), @('NoViewOnDrive', 0x03FFFFFF), @('NoFileMenu', 1), @('NoFolderOptions', 1))) {
    Set-UserPolicy $exp $p[0] $p[1] 'DWord' $shellMode
  }

  # Explorer-launched escape tools (belt and braces; AppLocker/SRP below is the real control)
  $dr = "$exp\DisallowRun"
  Remove-Item "$hiveKey\$dr" -Recurse -ErrorAction SilentlyContinue
  Set-UserPolicy $exp 'DisallowRun' 1
  if (-not $Undo) { $i = 1; foreach ($b in $escapeTools) { Set-UserPolicy $dr "$i" $b 'String'; $i++ } }

  # Per-user shell replacement
  Set-UserPolicy 'Software\Microsoft\Windows NT\CurrentVersion\Winlogon' 'Shell' "`"$ClientExe`"" 'String' $shellMode
}
finally {
  if ($loadedHere) { [gc]::Collect(); Start-Sleep 1; reg.exe unload "HKU\$sid" | Out-Null }
}

# --- Machine-wide UI settings ---------------------------------------------------------------
$hklmSys = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
if ($Undo) { Remove-ItemProperty $hklmSys -Name 'HideFastUserSwitching' -ErrorAction SilentlyContinue }
else { New-ItemProperty $hklmSys -Name 'HideFastUserSwitching' -Value 1 -PropertyType DWord -Force | Out-Null }

foreach ($b in 'Google\Chrome', 'Microsoft\Edge') {
  $k = "HKLM:\SOFTWARE\Policies\$b"
  if ($Undo) { Remove-ItemProperty $k -Name 'DeveloperToolsAvailability' -ErrorAction SilentlyContinue; continue }
  New-Item $k -Force | Out-Null
  # DevTools is a script console — a shell in all but name.
  New-ItemProperty $k -Name 'DeveloperToolsAvailability' -Value 2 -PropertyType DWord -Force | Out-Null
}

# --- Program blocking -----------------------------------------------------------------------
function Set-AppLockerRules {
  $rules = New-Object System.Collections.Generic.List[string]
  # Fixed GUIDs so re-running merges instead of duplicating.
  $rules.Add('<FilePathRule Id="b1f0a7c4-0000-4a00-9000-000000000001" Name="Café: Windows" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FilePathCondition Path="%WINDIR%\*" /></Conditions></FilePathRule>')
  $rules.Add('<FilePathRule Id="b1f0a7c4-0000-4a00-9000-000000000002" Name="Café: Program Files" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FilePathCondition Path="%PROGRAMFILES%\*" /></Conditions></FilePathRule>')
  $rules.Add('<FilePathRule Id="b1f0a7c4-0000-4a00-9000-000000000003" Name="Café: Administrators" UserOrGroupSid="S-1-5-32-544" Action="Allow"><Conditions><FilePathCondition Path="*" /></Conditions></FilePathRule>')
  $n = 0x100
  foreach ($p in $AllowPath) {
    $rules.Add(('<FilePathRule Id="b1f0a7c4-0000-4a00-9000-{0:x12}" Name="Café: allowed {1}" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FilePathCondition Path="{1}" /></Conditions></FilePathRule>' -f $n++, [System.Security.SecurityElement]::Escape($p)))
  }
  $n = 0x200
  foreach ($t in $escapeTools) {
    foreach ($dir in '%SYSTEM32%', '%WINDIR%\SysWOW64', '%WINDIR%', '%SYSTEM32%\WindowsPowerShell\v1.0', '%WINDIR%\SysWOW64\WindowsPowerShell\v1.0') {
      $rules.Add(('<FilePathRule Id="b1f0a7c4-0000-4a00-9000-{0:x12}" Name="Café: deny {1}" UserOrGroupSid="{2}" Action="Deny"><Conditions><FilePathCondition Path="{3}\{1}" /></Conditions></FilePathRule>' -f $n++, $t, $sid, $dir))
    }
  }
  $rules.Add(('<FilePathRule Id="b1f0a7c4-0000-4a00-9000-0000000002ff" Name="Café: deny PowerShell 7" UserOrGroupSid="{0}" Action="Deny"><Conditions><FilePathCondition Path="%PROGRAMFILES%\PowerShell\*" /></Conditions></FilePathRule>' -f $sid))

  $xml = @"
<AppLockerPolicy Version="1">
  <RuleCollection Type="Exe" EnforcementMode="Enabled">
    $($rules -join "`n    ")
  </RuleCollection>
</AppLockerPolicy>
"@
  $tmp = Join-Path $env:TEMP 'cafe-applocker.xml'
  Set-Content $tmp $xml -Encoding UTF8
  Set-AppLockerPolicy -XmlPolicy $tmp -Merge
  Remove-Item $tmp
  # AppLocker needs the Application Identity service.
  Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\AppIDSvc' -Name Start -Value 2
  Start-Service AppIDSvc -ErrorAction SilentlyContinue
  Write-Host "AppLocker rules applied (programs allowed only from Windows, Program Files$(if ($AllowPath) { ', ' + ($AllowPath -join ', ') }))."
}

function Remove-AppLockerRules {
  $tmp = Join-Path $env:TEMP 'cafe-applocker.xml'
  Get-AppLockerPolicy -Local -Xml | Set-Content $tmp -Encoding UTF8
  [xml]$doc = Get-Content $tmp
  $doc.SelectNodes('//*[starts-with(@Id, "b1f0a7c4-0000-4a00-9000-")]') | ForEach-Object { [void]$_.ParentNode.RemoveChild($_) }
  $doc.Save($tmp)
  Set-AppLockerPolicy -XmlPolicy $tmp
  Remove-Item $tmp
  Write-Host "Café AppLocker rules removed."
}

$saferRoot = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Safer\CodeIdentifiers'
$saferGuidPrefix = '{b1f0a7c4-0000-4a00-9000-'

function Set-SrpRules {
  New-Item $saferRoot -Force | Out-Null
  New-ItemProperty $saferRoot -Name DefaultLevel -Value 0x40000 -PropertyType DWord -Force | Out-Null   # unrestricted by default
  New-ItemProperty $saferRoot -Name PolicyScope -Value 1 -PropertyType DWord -Force | Out-Null          # administrators exempt
  New-ItemProperty $saferRoot -Name TransparentEnabled -Value 1 -PropertyType DWord -Force | Out-Null
  $types = 'ADE','ADP','BAS','BAT','CHM','CMD','COM','CPL','CRT','EXE','HLP','HTA','INF','INS','ISP','LNK','MDB','MDE','MSC','MSI','MSP','MST','OCX','PCD','PIF','REG','SCR','SHS','URL','VB','WSC'
  New-ItemProperty $saferRoot -Name ExecutableTypes -Value ($types | Where-Object { $_ -notin 'LNK','URL' }) -PropertyType MultiString -Force | Out-Null
  $paths = New-Object System.Collections.Generic.List[string]
  $paths.Add('%USERPROFILE%'); $paths.Add('%PUBLIC%'); $paths.Add('%TEMP%')
  $i = 1
  foreach ($p in $paths) {
    $k = "$saferRoot\0\Paths\" + $saferGuidPrefix + ('{0:x12}' -f $i++) + '}'
    New-Item $k -Force | Out-Null
    New-ItemProperty $k -Name ItemData -Value $p -PropertyType ExpandString -Force | Out-Null
    New-ItemProperty $k -Name SaferFlags -Value 0 -PropertyType DWord -Force | Out-Null
    New-ItemProperty $k -Name Description -Value "Café kiosk: no programs from $p" -PropertyType String -Force | Out-Null
  }
  # Explicit allows (unrestricted level = 262144) override the disallowed paths
  foreach ($p in $AllowPath) {
    $k = "$saferRoot\262144\Paths\" + $saferGuidPrefix + ('{0:x12}' -f $i++) + '}'
    New-Item $k -Force | Out-Null
    New-ItemProperty $k -Name ItemData -Value $p -PropertyType ExpandString -Force | Out-Null
    New-ItemProperty $k -Name SaferFlags -Value 0 -PropertyType DWord -Force | Out-Null
  }
  Write-Host "Software Restriction Policies applied (no programs from user profiles / Public / Temp)."
  Write-Host "NOTE: SRP is deprecated by Microsoft but still enforced on current Windows 10/11 Home/Pro builds. Verify: as the café user, try to run an .exe from Downloads — it must be blocked." -ForegroundColor Yellow
}

function Remove-SrpRules {
  foreach ($lvl in '0', '262144') {
    Get-ChildItem "$saferRoot\$lvl\Paths" -ErrorAction SilentlyContinue |
      Where-Object { $_.PSChildName -like "$saferGuidPrefix*" } | Remove-Item -Recurse -Force
  }
  Write-Host "Café SRP rules removed."
}

if ($Undo) {
  if ($useAppLocker) { Remove-AppLockerRules } else { Remove-SrpRules }
}
elseif ($BlockUserPrograms) {
  if ($useAppLocker) { Set-AppLockerRules } else { Set-SrpRules }
}

Write-Host ""
if ($Undo) {
  Write-Host "Lockdown removed for $KioskUser." -ForegroundColor Green
}
else {
  Write-Host "Lockdown ($Mode mode) applied for $KioskUser. Sign that user out and back in for it to take effect." -ForegroundColor Green
  Write-Host "Check that the Techloq client still runs for the café user. If it lives outside Program Files/Windows, re-run with -AllowPath '<its folder>\*'."
  Write-Host "Also: never give patrons an admin password; lock the BIOS and boot order; disable booting from USB."
}
