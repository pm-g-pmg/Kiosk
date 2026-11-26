#Requires -RunAsAdministrator
<# Removes the agent service, files and stored secrets. Run lockdown.ps1 -Undo separately for the user policies. #>
param([string] $InstallDir = "$env:ProgramFiles\CafeKiosk")
$ErrorActionPreference = 'Continue'
Stop-Service KioskAgent -Force -ErrorAction SilentlyContinue
sc.exe delete KioskAgent | Out-Null
Get-Process KioskClient -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-Item $InstallDir -Recurse -Force
Remove-Item "$env:ProgramData\CafeKiosk" -Recurse -Force
Write-Host "Agent removed. NOTE: Techloq stays on whatever profile was last applied — apply the restrictive profile manually if needed."
