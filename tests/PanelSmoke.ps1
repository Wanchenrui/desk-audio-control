param([string]$Screenshots,[switch]$AudioBridge,[string[]]$Modes)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) ("DeskAudio.Smoke." + [guid]::NewGuid().ToString('N'))
$previousFolder = $env:DESKAUDIO_SMOKE_DIR
try {
    [void][IO.Directory]::CreateDirectory($work)
    $sources = foreach ($item in Get-ChildItem -LiteralPath $project -Filter '*.cs') {
        $source = [IO.File]::ReadAllText($item.FullName)
        # Isolate persistence. The test constructor leaves global hotkeys unregistered.
        if ($item.Name -eq 'SettingsFile.cs') {
            $source = $source.Replace('Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskAudioControl")',
                'Environment.GetEnvironmentVariable("DESKAUDIO_SMOKE_DIR")')
        }
        if ($item.Name -eq 'EndpointEvents.cs') {
            # Synthetic tests publish their own events. Keep real MMDevice
            # callbacks enabled for the live, read-only inventory checks.
            $source = $source.Replace('sink.Bus = bus;', 'sink.Bus = bus; if (PanelSmokeTest.Synthetic) { Registered=true; return; }')
        }
        if ($item.Name -eq 'AudioPanel.cs') {
            $source = $source.Replace('tray.Visible = true;', 'tray.Visible = !PanelSmokeTest.Synthetic;')
        }
        if ($item.Name -eq 'SmartDesk.cs') {
            $source = $source.Replace('Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),Name)', 'AppConfig.Folder')
        }
        $copy = Join-Path $work $item.Name
        [IO.File]::WriteAllText($copy,$source)
        $copy
    }
    $exe = Join-Path $work 'PanelSmoke.exe'
    $compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Accessibility.dll /r:System.Security.dll /r:System.Web.Extensions.dll "/resource:$project\eq\presets.txt,DeskAudio.EQ.txt" "/resource:$project\eq\name-aliases.txt,DeskAudio.EQ.Aliases" "/resource:$project\eq\AutoEq-LICENSE.txt,DeskAudio.EQ.License" /main:PanelSmokeTest "/win32manifest:$project\DeskAudio.manifest" "/out:$exe" @sources (Join-Path $PSScriptRoot 'PanelSmokeTest.cs') (Join-Path $PSScriptRoot 'TuningBridgeTest.cs') (Join-Path $PSScriptRoot 'PanelInteractionTest.cs') (Join-Path $PSScriptRoot 'LandingInterruptionTest.cs') (Join-Path $PSScriptRoot 'PanelDiscoveryTest.cs') (Join-Path $PSScriptRoot 'PanelGallery.cs')
    if ($LASTEXITCODE) { throw 'Smoke compilation failed.' }
    if (!$Modes) { $Modes='interaction','landing','discovery','replay','idle','bridge','view light 1','view dark 1','view light 1.25','view dark 1.25' }
    foreach ($mode in $Modes) {
        if ($mode -eq 'bridge' -and !$AudioBridge) { continue }
        if ($mode.StartsWith('gallery') -and !$Screenshots) { throw 'Use -Screenshots with gallery mode.' }
        if ($mode.StartsWith('view') -and !$Screenshots) { continue }
        $env:DESKAUDIO_SMOKE_DIR = Join-Path $work ($mode.Replace(' ','-'))
        [void][IO.Directory]::CreateDirectory($env:DESKAUDIO_SMOKE_DIR)
        $parts = $mode.Split(' ')
        try { & $exe @parts }
        finally {
            if (($mode.StartsWith('view') -or $mode.StartsWith('gallery') -or $mode -eq 'displays') -and $Screenshots) {
                $dest = Join-Path $Screenshots ($mode.Replace(' ','-'))
                [void][IO.Directory]::CreateDirectory($dest)
                Get-ChildItem -LiteralPath $env:DESKAUDIO_SMOKE_DIR -Filter '*.png' | Copy-Item -Destination $dest
            }
        }
        if ($LASTEXITCODE) { throw "Panel check failed ($mode)." }
    }
} finally {
    $env:DESKAUDIO_SMOKE_DIR = $previousFolder
    $resolved = [IO.Path]::GetFullPath($work)
    if ([IO.Path]::GetDirectoryName($resolved).TrimEnd('\') -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($resolved) -match '^DeskAudio\.Smoke\.[a-f0-9]{32}$' -and (Test-Path -LiteralPath $resolved)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
