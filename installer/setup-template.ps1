# Papers, Please Co-op setup (install / update / uninstall). Windows PowerShell 5.1.
# Built into PapersPleaseCoop-Setup.bat by build-installer.py; the mod DLL is embedded below.
# Usage: PapersPleaseCoop-Setup.bat [install|uninstall] [--yes] [--force] [--game-dir "<path>"]
# Test overrides: COOP_STEAM_ROOT (fake Steam folder), COOP_BEPINEX_ZIP (local BepInEx zip), PPCOOP_NOPAUSE=1.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$ModVersion      = '@@MOD_VERSION@@'
$ModSha256       = '@@MOD_SHA256@@'
$AppId           = 239030
$GameExe         = 'PapersPlease.exe'
$TestedGameVer   = '1.4.11.124'
$GameAsmSha256   = '2a815dde6361553c1b66dc765af02d650717082d62ebafaaece4d8ce3b85a48f'
$BepInExVersion  = '6.0.0-pre.2'
$BepInExUrl      = 'https://github.com/BepInEx/BepInEx/releases/download/v6.0.0-pre.2/BepInEx-Unity.IL2CPP-win-x64-6.0.0-pre.2.zip'
$BepInExSha256   = '616ec7eb06cf11b2a0000e8fcef04d1b12bb58e84a2e0bdac9523234fc193ceb'
$BepInExSize     = 34146254
$BepInExCoreSha  = 'd77b1d354f74db1602ed4dc10b4f0ec204387e483672cd5b66a65eda223930d1'
$PluginRel       = 'BepInEx\plugins\PapersPleaseCoop'
$ManifestName    = 'installed-by-setup.txt'

# The mod DLL (base64); checked against $ModSha256 before it is written.
$script:ModBase64 = @'
@@MOD_BASE64@@
'@

# ---------------- arguments ----------------
$script:AllArgs = @($args)
$Action = ''; $Yes = $false; $Force = $false; $GameDirArg = $null
for ($i = 0; $i -lt $args.Count; $i++) {
    switch -Regex ($args[$i]) {
        '^(install|update)$' { $Action = 'install' }
        '^uninstall$'        { $Action = 'uninstall' }
        '^--yes$'            { $Yes = $true }
        '^--force$'          { $Force = $true }
        '^--game-dir$'       { $i++; $GameDirArg = $args[$i] }
    }
}

# ---------------- output helpers ----------------
$script:LogFile = $null
$script:LogBuffer = New-Object System.Collections.Generic.List[string]
function Write-Log([string]$msg) {
    $line = '{0:yyyy-MM-dd HH:mm:ss}  {1}' -f (Get-Date), $msg
    if ($script:LogFile) { Add-Content -LiteralPath $script:LogFile -Value $line -Encoding UTF8 } else { $script:LogBuffer.Add($line) }
}
function Say([string]$msg, [string]$color = 'Gray') { Write-Host $msg -ForegroundColor $color; Write-Log $msg }
function Start-Log([string]$gameDir) {
    $script:LogFile = Join-Path $gameDir 'PapersPleaseCoop-setup.log'
    Add-Content -LiteralPath $script:LogFile -Value ('----- setup ' + $ModVersion + ' -----') -Encoding UTF8
    foreach ($l in $script:LogBuffer) { Add-Content -LiteralPath $script:LogFile -Value $l -Encoding UTF8 }
    $script:LogBuffer.Clear()
}
function Fail([string]$what, [string]$todo) {
    Write-Host ''
    Write-Host '  +-------------------------------- PROBLEM --------------------------------+' -ForegroundColor Red
    Write-Host ('    ' + $what) -ForegroundColor Red
    Write-Host ''
    Write-Host '    What to do:' -ForegroundColor Yellow
    foreach ($l in ($todo -split "`n")) { Write-Host ('    ' + $l) -ForegroundColor Yellow }
    if ($script:LogFile) { Write-Host ''; Write-Host ('    Log: ' + $script:LogFile) -ForegroundColor DarkGray }
    Write-Host '  +-------------------------------------------------------------------------+' -ForegroundColor Red
    Write-Log ('FAILED: ' + $what)
    exit 1
}
function Ask([string]$question) {
    if ($Yes) { return $true }
    $a = Read-Host ($question + ' [y/N]')
    return ($a -match '^(y|yes|i|igen)$')
}
function Get-Sha256([string]$path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }

# ---------------- find the game ----------------
function Get-SteamRoots {
    $roots = New-Object System.Collections.Generic.List[string]
    if ($env:COOP_STEAM_ROOT) { $roots.Add($env:COOP_STEAM_ROOT); return $roots }
    foreach ($k in @(@('HKCU:\Software\Valve\Steam', 'SteamPath'), @('HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'InstallPath'), @('HKLM:\SOFTWARE\Valve\Steam', 'InstallPath'))) {
        try { $v = (Get-ItemProperty -Path $k[0] -Name $k[1] -ErrorAction Stop).($k[1]); if ($v) { $roots.Add(($v -replace '/', '\')) } } catch { }
    }
    return $roots
}

function Find-GameDir {
    if ($GameDirArg) {
        if (Test-Path -LiteralPath (Join-Path $GameDirArg $GameExe)) { return (Resolve-Path -LiteralPath $GameDirArg).Path }
        Fail ("No $GameExe in: $GameDirArg") 'Check the folder you passed with --game-dir.'
    }
    $libs = New-Object System.Collections.Generic.List[string]
    foreach ($root in (Get-SteamRoots)) {
        if (-not (Test-Path -LiteralPath $root)) { continue }
        $libs.Add($root)
        $vdf = Join-Path $root 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            foreach ($m in [regex]::Matches((Get-Content -LiteralPath $vdf -Raw), '"path"\s+"([^"]+)"')) { $libs.Add(($m.Groups[1].Value -replace '\\\\', '\')) }
        }
    }
    foreach ($lib in ($libs | Select-Object -Unique)) {
        $acf = Join-Path $lib "steamapps\appmanifest_$AppId.acf"
        $dirs = @()
        if (Test-Path -LiteralPath $acf) {
            $m = [regex]::Match((Get-Content -LiteralPath $acf -Raw), '"installdir"\s+"([^"]+)"')
            if ($m.Success) { $dirs += (Join-Path $lib ('steamapps\common\' + $m.Groups[1].Value)) }
        }
        $dirs += (Join-Path $lib 'steamapps\common\PapersPlease')
        foreach ($d in $dirs) { if (Test-Path -LiteralPath (Join-Path $d $GameExe)) { return $d } }
    }
    Fail 'Could not find Papers, Please in your Steam libraries.' ("Install Papers, Please from Steam, or run this file with:`n  PapersPleaseCoop-Setup.bat install --game-dir ""C:\path\to\PapersPlease""")
}

function Test-GameRunning([string]$gameDir) {
    $p = Get-Process -Name 'PapersPlease' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($gameDir, [StringComparison]::OrdinalIgnoreCase) }
    return [bool]$p
}

function Assert-Writable([string]$gameDir) {
    $probe = Join-Path $gameDir ('.ppcoop-write-test-' + [guid]::NewGuid().ToString('N'))
    try { [IO.File]::WriteAllText($probe, 'x'); Remove-Item -LiteralPath $probe -Force; return }
    catch {
        Say 'The game folder is write-protected for your user.' 'Yellow'
        if (-not $Yes -and (Ask 'Restart this setup as administrator?')) {
            $self = $env:PPCOOP_SELF
            $argList = '/c ""' + $self + '" ' + ($script:AllArgs -join ' ') + '"'
            Start-Process -FilePath 'cmd.exe' -ArgumentList $argList -Verb RunAs | Out-Null
            exit 0
        }
        Fail 'Cannot write to the game folder.' "Run this file again and accept the administrator prompt,`nor move the Steam library to a folder you own."
    }
}

# ---------------- install ----------------
function Get-EmbeddedMod {
    $bytes = [Convert]::FromBase64String(($script:ModBase64 -replace '\s', ''))
    $sha = [BitConverter]::ToString((New-Object Security.Cryptography.SHA256Managed).ComputeHash($bytes)).Replace('-', '').ToLowerInvariant()
    if ($sha -ne $ModSha256) { Fail 'The setup file is damaged (mod checksum mismatch).' 'Download PapersPleaseCoop-Setup.bat again.' }
    return ,$bytes
}

function Install-BepInEx([string]$gameDir, [System.Collections.Generic.List[string]]$added) {
    $core = Join-Path $gameDir 'BepInEx\core\BepInEx.Unity.IL2CPP.dll'
    if (Test-Path -LiteralPath $core) {
        if ((Get-Sha256 $core) -eq $BepInExCoreSha) { Say "BepInEx $BepInExVersion is already installed." 'Green'; return $false }
        $ver = (Get-Item -LiteralPath $core).VersionInfo.ProductVersion
        Say "A different BepInEx is installed (version $ver). The mod was tested with $BepInExVersion." 'Yellow'
        if (-not $Force -and ($Yes -or -not (Ask 'Keep the existing BepInEx and continue anyway?'))) {
            Fail 'Another BepInEx version is installed.' "Remove the other mod loader first, or run with --force to keep it."
        }
        return $false
    }

    $zip = $env:COOP_BEPINEX_ZIP
    $downloaded = $false
    if (-not $zip) {
        $zip = Join-Path $gameDir 'PapersPleaseCoop-bepinex-download.zip'
        Say "Downloading BepInEx $BepInExVersion (34 MB) from github.com/BepInEx ..." 'Cyan'
        try {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            Invoke-WebRequest -Uri $BepInExUrl -OutFile $zip -UseBasicParsing
            $downloaded = $true
        } catch {
            Fail ('Download failed: ' + $_.Exception.Message) "Check your internet connection and run the setup again.`nURL: $BepInExUrl"
        }
    }
    $size = (Get-Item -LiteralPath $zip).Length
    $sha = Get-Sha256 $zip
    Write-Log "BepInEx zip: $zip size=$size sha256=$sha"
    if ($size -ne $BepInExSize -or $sha -ne $BepInExSha256) {
        if ($downloaded) { Remove-Item -LiteralPath $zip -Force }
        Fail 'The BepInEx download does not match the expected checksum.' 'Run the setup again. If it keeps failing, the download was changed; do not install it.'
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        foreach ($e in $archive.Entries) {
            if ($e.FullName.EndsWith('/')) { continue }
            $rel = $e.FullName -replace '/', '\'
            $dest = Join-Path $gameDir $rel
            if (-not $dest.StartsWith($gameDir, [StringComparison]::OrdinalIgnoreCase)) { continue }
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $dest, $true)
            $added.Add($rel)
        }
    } finally { $archive.Dispose() }
    if ($downloaded) { Remove-Item -LiteralPath $zip -Force }

    # Hide BepInEx's console window for players (BepInEx keeps any other settings it adds).
    $cfgDir = Join-Path $gameDir 'BepInEx\config'
    New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
    $cfg = Join-Path $cfgDir 'BepInEx.cfg'
    if (-not (Test-Path -LiteralPath $cfg)) { Set-Content -LiteralPath $cfg -Value "[Logging.Console]`r`n`r`nEnabled = false`r`n" -Encoding ASCII }
    Say "BepInEx $BepInExVersion installed ($($added.Count) files)." 'Green'
    return $true
}

function Do-Install([string]$gameDir) {
    Say "Game folder: $gameDir"
    $verFile = Join-Path $gameDir 'PapersPlease_Data\StreamingAssets\Version.txt'
    $gameVer = if (Test-Path -LiteralPath $verFile) { (Get-Content -LiteralPath $verFile -Raw).Trim() } else { 'unknown' }
    $asm = Join-Path $gameDir 'GameAssembly.dll'
    $asmOk = (Test-Path -LiteralPath $asm) -and ((Get-Sha256 $asm) -eq $GameAsmSha256)
    Say "Game version: $gameVer $(if ($asmOk) { '(tested build)' } else { '(NOT the tested build)' })"
    if (-not $asmOk) {
        Write-Host ''
        Write-Host "  This mod was tested with Papers, Please $TestedGameVer (Steam). Your game files differ." -ForegroundColor Yellow
        Write-Host '  If you changed game files, restore them: Steam > Papers, Please > Properties >' -ForegroundColor Yellow
        Write-Host '  Installed Files > Verify integrity of game files.' -ForegroundColor Yellow
        if (-not $Force -and ($Yes -or -not (Ask 'Install anyway? (co-op may not work, nothing else is changed)'))) {
            Fail 'Game build differs from the tested one; nothing was changed.' "Update/verify the game in Steam and run the setup again,`nor run with --force to install anyway."
        }
    }
    if (Test-GameRunning $gameDir) { Fail 'Papers, Please is running.' 'Close the game and run the setup again.' }
    Assert-Writable $gameDir

    $pluginDir = Join-Path $gameDir $PluginRel
    $manifest = Join-Path $pluginDir $ManifestName
    $added = New-Object System.Collections.Generic.List[string]
    $previous = @()
    if (Test-Path -LiteralPath $manifest) { $previous = @(Get-Content -LiteralPath $manifest | Where-Object { $_ -and -not $_.StartsWith('#') }) }

    $installedLoader = Install-BepInEx $gameDir $added

    New-Item -ItemType Directory -Force -Path $pluginDir | Out-Null
    $dll = Join-Path $pluginDir 'PapersPleaseCoop.dll'
    $bytes = Get-EmbeddedMod
    if (Test-Path -LiteralPath $dll) {
        if ((Get-Sha256 $dll) -eq $ModSha256) { Say "Papers, Please Co-op $ModVersion is already installed." 'Green' }
        else { Copy-Item -LiteralPath $dll -Destination ($dll + '.bak') -Force; Say 'Previous mod version backed up to PapersPleaseCoop.dll.bak' }
    }
    [IO.File]::WriteAllBytes($dll, $bytes)
    Say "Papers, Please Co-op $ModVersion installed." 'Green'

    # Manifest: BepInEx files this setup added (kept across updates), for a clean uninstall.
    $all = @($previous) + @($added) | Select-Object -Unique
    $lines = @("# Written by PapersPleaseCoop setup $ModVersion. BepInEx files added by setup (removed on uninstall).") + $all
    Set-Content -LiteralPath $manifest -Value $lines -Encoding UTF8

    Write-Host ''
    Write-Host '  Done! How to play:' -ForegroundColor Green
    Write-Host '   * Your friend runs this same setup on their PC (same version).'
    Write-Host '   * Start Papers, Please from Steam. The FIRST start takes 1-2 minutes (one-time setup).'
    Write-Host '   * Keys in game: F1 = host co-op lobby, F2 = host versus lobby, F3 = menu.'
    Write-Host '   * Your friend accepts the Steam invite, or presses the same key to join you.'
    Write-Host '   * 3 seconds after your friend joins, both games restart in sync (top-left: CO-OP: SYNCED).'
    Write-Host '   * The co-op story is saved on the host''s PC (own folder): your own saves are not touched.'
    Write-Host ''
    Write-Log 'install finished'
    if (-not $Yes -and (Ask 'Start Papers, Please now?')) { Start-Process "steam://rungameid/$AppId" }
}

# ---------------- uninstall ----------------
function Do-Uninstall([string]$gameDir) {
    Say "Game folder: $gameDir"
    if (Test-GameRunning $gameDir) { Fail 'Papers, Please is running.' 'Close the game and run the setup again.' }
    $pluginDir = Join-Path $gameDir $PluginRel
    $manifest = Join-Path $pluginDir $ManifestName
    if (-not (Test-Path -LiteralPath $pluginDir)) { Say 'Papers, Please Co-op is not installed.' 'Yellow' }
    $ours = @()
    if (Test-Path -LiteralPath $manifest) { $ours = @(Get-Content -LiteralPath $manifest | Where-Object { $_ -and -not $_.StartsWith('#') }) }
    if (-not (Ask 'Remove Papers, Please Co-op?')) { Say 'Nothing removed.'; return }
    Assert-Writable $gameDir
    if (Test-Path -LiteralPath $pluginDir) { Remove-Item -LiteralPath $pluginDir -Recurse -Force; Say 'Mod removed.' 'Green' }

    if ($ours.Count -gt 0) {
        $otherPlugins = @(Get-ChildItem -LiteralPath (Join-Path $gameDir 'BepInEx\plugins') -Force -ErrorAction SilentlyContinue)
        if ($otherPlugins.Count -gt 0) {
            Say 'Other BepInEx plugins are installed, so BepInEx itself is kept.' 'Yellow'
        } else {
            foreach ($rel in $ours) {
                $p = Join-Path $gameDir $rel
                if ($p.StartsWith($gameDir, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $p)) { Remove-Item -LiteralPath $p -Force }
            }
            # Folders BepInEx creates at run time (generated code, cache, logs, config) go with it.
            foreach ($d in @('BepInEx', 'dotnet')) {
                $p = Join-Path $gameDir $d
                if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Recurse -Force }
            }
            Say 'BepInEx (installed by this setup) removed.' 'Green'
        }
    }
    Say 'Uninstall finished. Your saves were not touched.' 'Green'
}

# ---------------- main ----------------
Write-Host ''
Write-Host "  Papers, Please Co-op $ModVersion - setup" -ForegroundColor Cyan
Write-Host '  ------------------------------------------' -ForegroundColor Cyan
$gameDir = Find-GameDir
Start-Log $gameDir
Write-Log ("args: " + ($args -join ' '))

if (-not $Action) {
    $installed = Test-Path -LiteralPath (Join-Path $gameDir ($PluginRel + '\PapersPleaseCoop.dll'))
    Write-Host "  Found the game: $gameDir"
    Write-Host ("  Co-op mod: " + $(if ($installed) { 'installed' } else { 'not installed' }))
    Write-Host ''
    Write-Host '   1) Install / update'
    Write-Host '   2) Uninstall'
    Write-Host '   3) Quit'
    $c = Read-Host '  Choose 1, 2 or 3'
    switch ($c) { '1' { $Action = 'install' } '2' { $Action = 'uninstall' } default { exit 0 } }
}

try {
    if ($Action -eq 'install') { Do-Install $gameDir } else { Do-Uninstall $gameDir }
} catch {
    Write-Log ($_ | Out-String)
    Fail ('Unexpected error: ' + $_.Exception.Message) 'Send the log file to whoever gave you this setup.'
}
exit 0
