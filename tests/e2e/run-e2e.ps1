# End-to-end smoke test of the real app with no API key: a scripted OpenAI-compatible "model"
# (scripted_model.py) fills a throwaway form and presses "Send"; the risk policy asks for review;
# this script approves it through UI Automation (no physical input), then checks the result.
# Usage: powershell -ExecutionPolicy Bypass -File tests/e2e/run-e2e.ps1   (after dotnet build)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Resolve-Path "$here/../.."
$exe = "$repo/src/Skywin.App/bin/Debug/net10.0-windows10.0.19041.0/Skywin.App.exe"
$work = Join-Path ([IO.Path]::GetTempPath()) ("skywin-e2e-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
'{ "provider": "openai-compatible", "model": "scripted", "baseUrl": "http://127.0.0.1:18080/v1", "images": false, "reviewTimeoutSeconds": 60 }' | Set-Content -Encoding utf8 "$work/settings.json"

$server = Start-Process python -ArgumentList '-I', "`"$here/scripted_model.py`"", "`"$work/requests.jsonl`"" -PassThru -WindowStyle Hidden
$target = Start-Process powershell -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$here/target.ps1`"" -PassThru -WindowStyle Minimized
$app = Start-Process $exe -ArgumentList '--settings', "`"$work/settings.json`"" -PassThru

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]
function P($prop, $v) { New-Object System.Windows.Automation.PropertyCondition($prop, $v) }
function WaitFor($scope, $cond, $seconds, $what) {
  # Top-level windows are children of the desktop root; searching all its descendants is very slow.
  $depth = if ($scope -eq $A::RootElement) { $TS::Children } else { $TS::Descendants }
  $deadline = (Get-Date).AddSeconds($seconds)
  while ((Get-Date) -lt $deadline) { $e = $scope.FindFirst($depth, $cond); if ($e) { return $e }; Start-Sleep -Milliseconds 150 }
  throw "timed out waiting for $what" }
$IP = [System.Windows.Automation.InvokePattern]::Pattern

$ok = $false
try {
  $panel = WaitFor $A::RootElement (New-Object System.Windows.Automation.AndCondition((P $A::NameProperty 'Skywin'), (P $A::ProcessIdProperty $app.Id))) 20 'the Skywin panel'
  $null = WaitFor $A::RootElement (P $A::NameProperty 'Skywin E2E target') 20 'the target window'
  (WaitFor $panel (P $A::AutomationIdProperty 'GoalBox') 5 'the goal box').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue("Put 'Skywin was here' in the name box and send it")
  (WaitFor $panel (P $A::AutomationIdProperty 'StartButton') 5 'Start').GetCurrentPattern($IP).Invoke()
  # The approval prompt is its own top-level window next to the action's target.
  $review = WaitFor $A::RootElement (New-Object System.Windows.Automation.AndCondition((P $A::NameProperty 'Skywin needs your OK'), (P $A::ProcessIdProperty $app.Id))) 20 'the review prompt'
  "review prompt shown"
  (WaitFor $review (P $A::NameProperty 'Allow') 5 'Allow').GetCurrentPattern($IP).Invoke()
  $status = WaitFor $panel (P $A::NameProperty 'Stopped') 20 'the session to stop'
  $reason = (WaitFor $panel (P $A::AutomationIdProperty 'ReasonText') 5 'the reason').Current.Name
  $title = (Get-Process -Id $target.Id).MainWindowTitle
  "reason: $reason"; "target: $title"
  $ok = $reason -like 'Done:*' -and $title -eq 'Sent: Skywin was here'
} finally {
  foreach ($p in $app, $target, $server) { if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force } }
  Remove-Item -Recurse -Force $work
}
if ($ok) { "E2E PASSED" } else { "E2E FAILED"; exit 1 }
