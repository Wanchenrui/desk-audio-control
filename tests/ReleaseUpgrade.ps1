# Run only on a disposable Windows runner. This test launches the actual published binaries.
param(
    [Parameter(Mandatory)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$From,
    [Parameter(Mandatory)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$To
)
$ErrorActionPreference = 'Stop'
$repo = 'Wanchenrui/desk-audio-control'
$profileDir = Join-Path $env:LOCALAPPDATA 'DeskAudioControl'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_REPOSITORY -ne $repo -or
    (Test-Path -LiteralPath $profileDir) -or (Get-Process -Name DeskAudio -ErrorAction SilentlyContinue)) {
    throw 'Requires a fresh GitHub-hosted Windows runner with no existing DeskAudio profile.'
}
if ([version]$From.Substring(1) -ge [version]$To.Substring(1)) { throw 'Expected an older client.' }
$api = "https://api.github.com/repos/$repo/releases"
function Get-DeskAsset([string]$Path,[string]$Tag) {
    $release = Invoke-RestMethod -Uri "$api/$Path" -MaximumRetryCount 2 -TimeoutSec 25
    $assets = @($release.assets | Where-Object { $_.name -ceq 'DeskAudio.exe' -and $_.state -eq 'uploaded' })
    if ($release.tag_name -cne $Tag -or $release.draft -or $release.prerelease -or $assets.Count -ne 1 -or
        $assets[0].digest -notmatch '^sha256:[0-9a-f]{64}$' -or $assets[0].size -le 0) {
        throw "Expected one stable $Tag executable with a digest. Found $($release.tag_name)."
    }
    return $assets[0]
}
function Confirm-DeskPackage([string]$Path,[string]$Tag,$Asset) {
    $asm = [Reflection.AssemblyName]::GetAssemblyName($Path)
    $digest = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($asm.Name -cne 'DeskAudio' -or "v$($asm.Version.ToString(3))" -cne $Tag -or
        (Get-Item -LiteralPath $Path).Length -ne $Asset.size -or "sha256:$digest" -ne $Asset.digest) {
        throw "Downloaded bytes or assembly version do not match $Tag"
    }
    Write-Host "$Tag $($Asset.size) bytes SHA256 $digest"
}

$source = Get-DeskAsset "tags/$From" $From
$latest = Get-DeskAsset 'latest' $To
$dir = [IO.Directory]::CreateDirectory((Join-Path $env:RUNNER_TEMP "DeskAudio 安装 $From")).FullName
$file = Join-Path $dir 'DeskAudio.exe'
Invoke-WebRequest -Uri "https://github.com/$repo/releases/download/$From/DeskAudio.exe" -OutFile $file -MaximumRetryCount 2 -TimeoutSec 40
Confirm-DeskPackage $file $From $source

# Explicit checks let us exercise both buttons without waiting for the daily timer.
[void][IO.Directory]::CreateDirectory($profileDir)
$settings = Join-Path $profileDir 'settings.json'
$initial = @{AutomaticUpdates='0';UseSignedInGitHub='0';PreferNewOutput='0';EnableTuning='0';RouteSensitivity='63'}
@{Version=1;Values=$initial} | ConvertTo-Json | Set-Content -LiteralPath $settings -Encoding utf8
Add-Type -Path (Join-Path $PSScriptRoot 'ReleaseWindow.cs')
$old = [Diagnostics.Process]::Start($file)
$window = [ReleaseWindow]::new($old)
$window.WaitFor("桌面音频  $From",$false)
$window.WaitFor('立即检查',$true)
$window.WaitFor("更新至 $To 并重启",$true)
if (!$old.WaitForExit(65000) -or $old.ExitCode -ne 0) { throw 'Original client did not exit cleanly.' }

$timer = [Diagnostics.Stopwatch]::StartNew()
do {
    Start-Sleep -Milliseconds 300
    $new = Get-Process -Name DeskAudio -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $file -and $_.Id -ne $old.Id }
    if ($new -and !(Get-ChildItem -LiteralPath $dir -Force -Filter '.DeskAudio-*')) { break }
} while ($timer.Elapsed.TotalSeconds -lt 45)
if (@($new).Count -ne 1 -or (Get-ChildItem -LiteralPath $dir -Force -Filter '.DeskAudio-*')) { throw 'Restart or cleanup failed.' }
$command = (Get-CimInstance Win32_Process -Filter "ProcessId=$($new.Id)").CommandLine
if ($command -notmatch '\s--updated [a-f0-9]{32}(\s|$)') { throw 'No updater handoff on the new process.' }
Confirm-DeskPackage $file $To $latest
$window = [ReleaseWindow]::new($new)
$window.WaitFor("桌面音频  $To",$false)
$window.WaitFor('立即检查',$true)
$window.WaitFor("已是最新版本 $To。",$false)
$values = (Get-Content -Raw -LiteralPath $settings | ConvertFrom-Json).Values
foreach ($key in $initial.Keys) {
    if ($values.$key -cne $initial[$key]) { throw "Setting changed: $key" }
}
if ($new.HasExited -or !$new.Responding) { throw 'Updated panel is unresponsive.' }
Write-Host "PASS $From -> $To via the update page, same path, restart, cleanup, settings and latest check."
