<#
  CI smoke test of the REAL kiosk on Windows: KioskAgent --demo + KioskClient, driven through the
  actual sign-in screen with keystrokes. Takes screenshots of each state and fails on wrong states.
#>
param([string] $Publish = 'publish', [string] $Out = 'screenshots')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path

function Shot([string] $name) {
  $b = [System.Windows.Forms.SystemInformation]::VirtualScreen
  $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($b.Left, $b.Top, 0, 0, $bmp.Size)
  $bmp.Save((Join-Path $Out "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
  $g.Dispose(); $bmp.Dispose()
  Write-Host "screenshot: $name"
}

function Agent([string] $json) {
  $p = [System.IO.Pipes.NamedPipeClientStream]::new('.', 'KioskAgent', [System.IO.Pipes.PipeDirection]::InOut)
  $p.Connect(5000)
  $w = [System.IO.StreamWriter]::new($p); $w.AutoFlush = $true
  $r = [System.IO.StreamReader]::new($p)
  $w.WriteLine($json)
  $resp = $r.ReadLine() | ConvertFrom-Json
  $p.Dispose()
  return $resp
}

function Expect($resp, [string] $state, [string] $what) {
  if ($resp.state -ne $state) { throw "$what : expected state $state but got $($resp.state) ($($resp.message))" }
  Write-Host "OK  $what -> $state $($resp.message)"
}

# Reads what is actually on screen, via Windows UI Automation (AutomationId set in the XAML).
function Ui-Text([string] $id) {
  $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
  $el = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
  if ($el) { return $el.Current.Name } else { return $null }
}

function Expect-Ui([string] $id, [string] $text, [string] $what) {
  $actual = Ui-Text $id
  if ($actual -ne $text) { throw "$what : on-screen '$id' shows '$actual', expected '$text'" }
  Write-Host "OK  $what -> on screen: '$actual'"
}

function Type-Keys([string] $keys) { [System.Windows.Forms.SendKeys]::SendWait($keys); Start-Sleep -Milliseconds 300 }

$agentExe = Join-Path $Publish 'Agent\KioskAgent.exe'
$clientExe = Join-Path $Publish 'Client\KioskClient.exe'
$agent = Start-Process $agentExe -ArgumentList '--demo' -PassThru -RedirectStandardOutput (Join-Path $Out 'agent.log') -WindowStyle Hidden
$client = $null
try {
  for ($i = 0; $i -lt 60 -and -not (Test-Path '\\.\pipe\KioskAgent'); $i++) { Start-Sleep -Milliseconds 500 }
  for ($i = 0; $i -lt 30; $i++) { try { $s = Agent '{"type":"Status"}'; if ($s.state -eq 'Locked') { break } } catch {}; Start-Sleep -Milliseconds 500 }
  Expect (Agent '{"type":"Status"}') 'Locked' 'agent started in demo mode'

  $client = Start-Process $clientExe -PassThru
  Start-Sleep 6
  if ($client.HasExited) { throw "KioskClient exited with code $($client.ExitCode)" }
  Shot '1-locked'

  # Wrong password through the real form: username box has focus on start.
  Type-Keys 'demo{TAB}wrong{ENTER}'
  Start-Sleep 3   # several 1-second status refreshes: the error must survive them
  Shot '2-wrong-password'
  Expect (Agent '{"type":"Status"}') 'Locked' 'wrong password refused'
  Expect-Ui 'StatusText' 'Incorrect username or password.' 'error shown to the patron'

  # Focus must be back in the password box after the error.
  Type-Keys 'demo{ENTER}'
  Start-Sleep 4
  Shot '3-signed-in'
  $st = Agent '{"type":"Status"}'
  Expect $st 'Active' 'signed in through the lock screen'
  if ($st.displayName -ne 'Demo patron') { throw "unexpected display name $($st.displayName)" }
  Expect-Ui 'NameText' 'Demo patron' 'session bar shows the patron'

  Start-Sleep 5   # UI keeps heartbeating; session must stay active
  Expect (Agent '{"type":"Status"}') 'Active' 'session stays active while UI heartbeats'

  Expect (Agent '{"type":"SignOut"}') 'Locked' 'sign-out'
  Start-Sleep 3
  Shot '4-signed-out'
  Expect-Ui 'StatusText' 'You have been signed out.' 'sign-out message shown'

  # Fail closed: kill the agent; the UI must stay locked ("Connecting…").
  Stop-Process -Id $agent.Id -Force
  Start-Sleep 6
  if ($client.HasExited) { throw "KioskClient exited after the agent was killed" }
  Shot '5-agent-down'
  Expect-Ui 'StatusText' ("Connecting to the kiosk service" + [char]0x2026) 'fail-closed message shown'
  Write-Host "UI smoke test passed."
}
finally {
  if ($client -and -not $client.HasExited) { Stop-Process -Id $client.Id -Force }
  if (-not $agent.HasExited) { Stop-Process -Id $agent.Id -Force }
  $log = Join-Path $env:LOCALAPPDATA 'CafeKiosk\client.log'
  if (Test-Path $log) { Copy-Item $log (Join-Path $Out 'client.log') }
}
