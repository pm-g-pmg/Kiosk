<#
.SYNOPSIS  Builds release packages: publish\Agent, publish\Client (Windows) and publish\Backend.
.EXAMPLE   .\deploy\publish.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out  = Join-Path $root 'publish'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
dotnet test   "$root\Kiosk.sln" -c Release
dotnet publish "$root\src\Kiosk.Agent.Service\Kiosk.Agent.Service.csproj" -c Release -r win-x64 --self-contained true  -o "$out\Agent"
dotnet publish "$root\src\Kiosk.Client\Kiosk.Client.csproj"               -c Release -r win-x64 --self-contained true  -o "$out\Client"
dotnet publish "$root\src\Kiosk.Backend\Kiosk.Backend.csproj"             -c Release                                -o "$out\Backend"
Copy-Item "$PSScriptRoot\install-agent.ps1","$PSScriptRoot\lockdown.ps1","$PSScriptRoot\uninstall-agent.ps1" $out
Write-Host "Packages in $out. Copy publish\ to each café PC and run install-agent.ps1 as Administrator."
