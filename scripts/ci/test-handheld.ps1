# Savefile Pocket's side of the conversation, on a real Windows desktop: the packaged app runs in the tray, a
# client on the pipe switches clipping on, saves a clip, takes a screenshot, and presses a mapped back button (F13).
param([string]$App = 'dist\Cnema\Cnema.exe', [string]$Data = 'dist\Savefile Data')
$ErrorActionPreference = 'Stop'
$App = (Resolve-Path $App).Path
$work = Join-Path $env:RUNNER_TEMP 'handheld'; New-Item -ItemType Directory -Force $work, $Data | Out-Null
$clips = Join-Path $work 'clips'; $shots = Join-Path $work 'shots'; New-Item -ItemType Directory -Force $clips | Out-Null
@{ Folders = @($clips); AutoUpdate = $false; CheckForUpdates = $false; Clip = @{ Folder = $clips; AudioSettled = $true } } | ConvertTo-Json -Depth 5 |
  Set-Content (Join-Path $Data 'settings.json') -Encoding utf8

function Ask($request, $wait = 20000) {
  $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', "savefile-pocket-$([Environment]::UserName)", 'InOut', 'Asynchronous')
  try {
    $pipe.Connect($wait)
    $bytes = [Text.Encoding]::UTF8.GetBytes(($request | ConvertTo-Json -Compress -Depth 5) + "`n")
    $pipe.Write($bytes, 0, $bytes.Length); $pipe.Flush()
    $line = [IO.StreamReader]::new($pipe).ReadLine()
    Write-Host "$($request.cmd): $line"
    $line | ConvertFrom-Json
  } finally { $pipe.Dispose() }
}
function Need($ok, $what) { if (-not $ok) { throw "FAILED: $what" }; Write-Host "ok: $what" }

$p = Start-Process $App '--background' -PassThru
try {
  $s = Ask @{ cmd = 'status' } 60000
  Need ($s.protocol -eq 1 -and $s.state -eq 'off') 'answers, with clipping off'
  $s = Ask @{ cmd = 'configure'; clipping = $true; seconds = 15; height = 720; fps = 30; shotsDir = $shots; clipPad = @('select', 'r3'); shotPad = @('select', 'l3'); clipKeys = 'ctrl+shift+f9'; shotKeys = 'f13' }
  Need ($s.result -eq 'ok' -and $s.clipping -and $s.seconds -eq 15 -and $s.shotsDir -eq $shots) 'takes settings over'
  Need ($s.refusedKeys.Count -eq 0) 'shortcuts are registered'
  for ($i = 0; $i -lt 40 -and $s.state -ne 'recording'; $i++) { Start-Sleep 1; $s = Ask @{ cmd = 'status' } }
  Need ($s.state -eq 'recording') "records ($($s.recorder) $($s.error) $($s.detail))"
  Start-Sleep 8
  $s = Ask @{ cmd = 'clip' } 
  Need ($s.result -eq 'ok' -and (Test-Path $s.lastFile) -and (Get-Item $s.lastFile).Length -gt 10000) "saves a clip: $($s.lastFile)"
  $clip = $s.lastFile
  $s = Ask @{ cmd = 'mark'; marks = @(@{ path = $clip; favourite = $true; title = 'From Pocket' }) }
  Start-Sleep 4
  $s = Ask @{ cmd = 'library' }
  Need (($s.marks | Where-Object { $_.path -eq $clip }).title -eq 'From Pocket') 'keeps a title and a star from Pocket'
  $s = Ask @{ cmd = 'screenshot' }
  Need ($s.result -eq 'ok' -and (Get-Item $s.lastFile).Length -gt 3000) "takes a screenshot: $($s.lastFile)"
  $before = $s.lastFile
  Add-Type -Namespace W -Name K -MemberDefinition '[DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, System.UIntPtr extra);'
  Start-Sleep 2
  Ask @{ cmd = 'hold' } | Out-Null
  [W.K]::keybd_event(0x7C, 0, 0, [UIntPtr]::Zero); [W.K]::keybd_event(0x7C, 0, 2, [UIntPtr]::Zero); Start-Sleep 3
  Need ((Ask @{ cmd = 'status' }).lastFile -eq $before) 'ignores the button while a new one is being recorded'
  Ask @{ cmd = 'release' } | Out-Null
  [W.K]::keybd_event(0x7C, 0, 0, [UIntPtr]::Zero); [W.K]::keybd_event(0x7C, 0, 2, [UIntPtr]::Zero); Start-Sleep 3
  Need ((Ask @{ cmd = 'status' }).lastFile -ne $before) 'a back button mapped to F13 takes a screenshot'
  Ask @{ cmd = 'forget' } | Out-Null
  $before = (Ask @{ cmd = 'status' }).lastFile
  [W.K]::keybd_event(0x7C, 0, 0, [UIntPtr]::Zero); [W.K]::keybd_event(0x7C, 0, 2, [UIntPtr]::Zero); Start-Sleep 3
  Need ((Ask @{ cmd = 'status' }).lastFile -eq $before) 'lets go of the shortcuts when Pocket is uninstalled'
  $s = Ask @{ cmd = 'configure'; clipping = $false }
  Need (-not $s.clipping) 'switches clipping off again'
} finally {
  $log = Join-Path $Data 'logs\cnema.log'; if (Test-Path $log) { Get-Content $log -Tail 60 }
  Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
  $p.WaitForExit(10000) | Out-Null
  Start-Sleep 1
  Remove-Item -Recurse -Force $Data -ErrorAction SilentlyContinue
}
