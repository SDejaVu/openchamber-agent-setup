# Builds OpenChamber-Agent-Setup exe from the current user's OpenChamber/OpenCode setup.
# Windows PowerShell 5.1 compatible. ASCII-only source on purpose.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Drawing

$Project = $PSScriptRoot
$HomeDir = $env:USERPROFILE
$OpenCodeDir = Join-Path $HomeDir '.config\opencode'
$OpenChamberDir = Join-Path $HomeDir '.config\openchamber'
$ClaudeDir = Join-Path $HomeDir '.claude'
$AgentsDir = Join-Path $HomeDir '.agents'
$RuProject = if ($env:OPENCHAMBER_RU_DIR) { $env:OPENCHAMBER_RU_DIR } else { Join-Path (Split-Path $Project -Parent) 'openchamber-ru' }

$Version = '1.2.18'
$Dist = Join-Path $Project 'dist'
$Build = Join-Path $Project 'build'
$Payload = Join-Path $Build 'payload'
$Exe = Join-Path $Dist ("OpenChamber-Agent-Setup-{0}.exe" -f $Version)

function Copy-Filtered([string]$Src, [string]$Dst, [string[]]$ExcludeDirs) {
    if (-not (Test-Path -LiteralPath $Src)) { throw "Source not found: $Src" }
    New-Item -ItemType Directory -Force -Path $Dst | Out-Null
    foreach ($f in Get-ChildItem -LiteralPath $Src -File -Force) {
        Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $Dst $f.Name) -Force
    }
    foreach ($d in Get-ChildItem -LiteralPath $Src -Directory -Force) {
        if ($ExcludeDirs -contains $d.Name) { continue }
        Copy-Filtered $d.FullName (Join-Path $Dst $d.Name) $ExcludeDirs
    }
}

function Copy-FilesNoBak([string]$Src, [string]$Dst, [string]$Pattern = '*') {
    New-Item -ItemType Directory -Force -Path $Dst | Out-Null
    foreach ($f in Get-ChildItem -LiteralPath $Src -File -Filter $Pattern) {
        if ($f.Name -match '\.bak') { continue }
        Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $Dst $f.Name) -Force
    }
}

function Protect-Secrets($Node, [string]$Path) {
    if ($null -eq $Node) { return }
    if ($Node -is [System.Management.Automation.PSCustomObject]) {
        foreach ($p in @($Node.PSObject.Properties)) {
            if ($p.Name -match '^(apiKey|api_key|token|secret|password|X-API-Key)$' -and $p.Value -is [string]) {
                if ($p.Value -eq 'ollama-local') { continue }
                $p.Value = '__PRESERVE__'
            } else {
                Protect-Secrets $p.Value ($Path + '.' + $p.Name)
            }
        }
    } elseif ($Node -is [System.Collections.IEnumerable] -and $Node -isnot [string]) {
        foreach ($item in $Node) { Protect-Secrets $item $Path }
    }
}

function New-AppIcon([string]$OutFile) {
    $sizes = @(16, 32, 48, 256)
    $pngs = New-Object System.Collections.Generic.List[byte[]]
    foreach ($size in $sizes) {
        $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $g.Clear([System.Drawing.Color]::Transparent)
        $bgBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 31, 30, 27))
        $r = [Math]::Max(3, [int]($size * 0.22))
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $w = $size - 1
        $path.AddArc(0, 0, $r * 2, $r * 2, 180, 90)
        $path.AddArc($w - $r * 2, 0, $r * 2, $r * 2, 270, 90)
        $path.AddArc($w - $r * 2, $w - $r * 2, $r * 2, $r * 2, 0, 90)
        $path.AddArc(0, $w - $r * 2, $r * 2, $r * 2, 90, 90)
        $path.CloseFigure()
        $g.FillPath($bgBrush, $path)
        $accentBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 217, 119, 87))
        $pad = [Math]::Max(2, [int]($size * 0.18))
        $g.FillEllipse($accentBrush, $pad, $pad, $size - $pad * 2, $size - $pad * 2)
        if ($size -ge 32) {
            $fontSize = [single]($size * 0.34)
            $font = New-Object System.Drawing.Font('Segoe UI', $fontSize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
            $fmt = New-Object System.Drawing.StringFormat
            $fmt.Alignment = [System.Drawing.StringAlignment]::Center
            $fmt.LineAlignment = [System.Drawing.StringAlignment]::Center
            $creamBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 250, 249, 245))
            $rect = New-Object System.Drawing.RectangleF(0, [single]($size * 0.02), $size, $size)
            $g.DrawString('A', $font, $creamBrush, $rect, $fmt)
            $font.Dispose(); $fmt.Dispose(); $creamBrush.Dispose()
        }
        $bgBrush.Dispose(); $accentBrush.Dispose(); $path.Dispose(); $g.Dispose()
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $pngs.Add($ms.ToArray())
        $ms.Dispose(); $bmp.Dispose()
    }
    $fs = [System.IO.File]::Create($OutFile)
    $bw = New-Object System.IO.BinaryWriter($fs)
    $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]
        $b = if ($s -ge 256) { [byte]0 } else { [byte]$s }
        $bw.Write($b); $bw.Write($b); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([uint16]1); $bw.Write([uint16]32)
        $len = $pngs[$i].Length
        $bw.Write([uint32]$len); $bw.Write([uint32]$offset)
        $offset += $len
    }
    foreach ($png in $pngs) { $bw.Write($png) }
    $bw.Flush(); $bw.Dispose(); $fs.Dispose()
}

Write-Host 'Staging payload...'
if (Test-Path -LiteralPath $Build) { Remove-Item -LiteralPath $Build -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Payload | Out-Null
New-Item -ItemType Directory -Force -Path $Dist | Out-Null

# 1. Config
$cfgOut = Join-Path $Payload 'config'
New-Item -ItemType Directory -Force -Path $cfgOut | Out-Null
Copy-Item -LiteralPath (Join-Path $OpenCodeDir 'AGENTS.md') -Destination (Join-Path $cfgOut 'AGENTS.md') -Force
Copy-Item -LiteralPath (Join-Path $OpenCodeDir 'output-style.md') -Destination (Join-Path $cfgOut 'output-style.md') -Force
$commandsOut = Join-Path $cfgOut 'commands'
New-Item -ItemType Directory -Force -Path $commandsOut | Out-Null
foreach ($f in Get-ChildItem -LiteralPath (Join-Path $OpenCodeDir 'commands') -File -Filter '*.md') {
    if ($f.Name -match '\.bak' -or $f.Name -ieq 'free.md') { continue }
    Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $commandsOut $f.Name) -Force
}
Copy-FilesNoBak (Join-Path $OpenCodeDir 'output-styles') (Join-Path $cfgOut 'output-styles') '*.md'
$pluginsOut = Join-Path $cfgOut 'plugins'
New-Item -ItemType Directory -Force -Path $pluginsOut | Out-Null
foreach ($f in Get-ChildItem -LiteralPath (Join-Path $OpenCodeDir 'plugins') -File -ErrorAction SilentlyContinue) {
    if ($f.Name -match '\.bak' -or $f.Name -ieq 'mode-switch.js') { continue }
    Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $pluginsOut $f.Name) -Force
}
$scriptsSrc = Join-Path $OpenCodeDir 'scripts'
$scriptsOut = Join-Path $cfgOut 'scripts'
New-Item -ItemType Directory -Force -Path $scriptsOut | Out-Null
foreach ($f in Get-ChildItem -LiteralPath $scriptsSrc -Recurse -File) {
    if ($f.Name -match '\.bak') { continue }
    $rel = $f.FullName.Substring($scriptsSrc.Length + 1)
    $dstFile = Join-Path $scriptsOut $rel
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dstFile) | Out-Null
    Copy-Item -LiteralPath $f.FullName -Destination $dstFile -Force
}

$liveCfg = Get-Content -LiteralPath (Join-Path $OpenCodeDir 'opencode.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$secretValues = New-Object System.Collections.Generic.List[string]
if ($liveCfg.provider) {
    foreach ($p in @($liveCfg.provider.PSObject.Properties)) {
        if ($p.Value -and $p.Value.options -and $p.Value.options.apiKey) {
            $v = [string]$p.Value.options.apiKey
            if ($v.Length -ge 8 -and $v -ne 'ollama-local' -and -not $v.StartsWith('{env:') -and -not $v.StartsWith('__PRESERVE__')) { $secretValues.Add($v) }
        }
    }
}
if ($liveCfg.mcp -and $liveCfg.mcp.servers -and $liveCfg.mcp.servers.sgai -and $liveCfg.mcp.servers.sgai.headers) {
    $v = [string]$liveCfg.mcp.servers.sgai.headers.'X-API-Key'
    if ($v.Length -ge 8) { $secretValues.Add($v) }
}
# OpenAI Admin API key is stored outside payload/config and must never leak into the installer.
$adminKeyFile = Join-Path $OpenCodeDir 'secrets\openai-admin-key'
if (Test-Path -LiteralPath $adminKeyFile) {
    $v = ([System.IO.File]::ReadAllText($adminKeyFile, [System.Text.Encoding]::UTF8)).Trim()
    if ($v.Length -ge 8) { $secretValues.Add($v) }
}
if ($env:OPENAI_ADMIN_KEY -and $env:OPENAI_ADMIN_KEY.Trim().Length -ge 8) { $secretValues.Add($env:OPENAI_ADMIN_KEY.Trim()) }
# MCP servers contain machine-specific paths and secrets; on merge an existing mcp block is preserved as-is.
if ($liveCfg.PSObject.Properties.Name -contains 'mcp') { $liveCfg.PSObject.Properties.Remove('mcp') }
Protect-Secrets $liveCfg ''
# Ollama integration removed; Strata local provider keeps its default local key.
if ($liveCfg.providers -and ($liveCfg.providers.PSObject.Properties.Name -contains 'ollama')) {
    $liveCfg.providers.PSObject.Properties.Remove('ollama')
}
if ($liveCfg.provider -and ($liveCfg.provider.PSObject.Properties.Name -contains 'ollama')) {
    $liveCfg.provider.PSObject.Properties.Remove('ollama')
}
if ($liveCfg.providers -and $liveCfg.providers.strata -and $liveCfg.providers.strata.settings) {
    $liveCfg.providers.strata.settings.apiKey = 'strata-local'
}
$templatePath = Join-Path $cfgOut 'opencode.template.json'
$templateJson = $liveCfg | ConvertTo-Json -Depth 100
[System.IO.File]::WriteAllText($templatePath, $templateJson, (New-Object System.Text.UTF8Encoding($false)))
# sanity: template must be valid JSON and must not contain the preserve marker as an actual key name issue
$check = Get-Content -LiteralPath $templatePath -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $check.agents -or -not $check.providers.strata -or -not $check.providers.strata.settings) { throw 'Sanitized opencode template is missing expected sections (agents / providers.strata)' }

# 2. Skills / Claude / .agents
Write-Host 'Staging skills...'
Copy-Filtered (Join-Path $OpenCodeDir 'skills') (Join-Path $Payload 'skills') @('.git', 'node_modules')
Copy-Filtered (Join-Path $OpenCodeDir 'skills-admin') (Join-Path $Payload 'skills-admin') @()
$claudeOut = Join-Path $Payload 'claude'
New-Item -ItemType Directory -Force -Path $claudeOut | Out-Null
Copy-Item -LiteralPath (Join-Path $ClaudeDir 'CLAUDE.md') -Destination (Join-Path $claudeOut 'CLAUDE.md') -Force
Copy-FilesNoBak (Join-Path $ClaudeDir 'commands') (Join-Path $claudeOut 'commands') '*.md'
Copy-Filtered (Join-Path $ClaudeDir 'skills') (Join-Path $claudeOut 'skills') @('.git')
Copy-Filtered (Join-Path $AgentsDir 'skills') (Join-Path $Payload 'agents-skills') @('.git', 'node_modules')

# 3. Themes
Copy-Filtered (Join-Path $OpenChamberDir 'themes') (Join-Path $Payload 'themes') @()

# 4. Extensions
Write-Host 'Staging extensions...'
foreach ($name in @('files-nav', 'deepseek-usage', 'openai-usage', 'xai-usage', 'openchamber-nvitop')) {
    $src = Join-Path $OpenChamberDir ("extensions\{0}" -f $name)
    Copy-Filtered $src (Join-Path $Payload ("extensions\{0}" -f $name)) @('.git', 'node_modules')
}
Copy-Item -LiteralPath (Join-Path $Project 'src\extensions-meta.json') -Destination (Join-Path $Payload 'extensions-meta.json') -Force

# 4b. CUA Driver (release binaries + skill pack from the current installation)
Write-Host 'Staging CUA Driver...'
$cuaHome = Join-Path $HomeDir '.cua-driver'
$cuaCurrent = Get-Item -LiteralPath (Join-Path $cuaHome 'packages\current') -ErrorAction Stop
$cuaRelease = @($cuaCurrent.Target)[0]
if (-not $cuaRelease -or -not (Test-Path -LiteralPath $cuaRelease)) { throw "CUA release directory not found: $cuaRelease" }
$cuaOut = Join-Path $Payload 'cua-driver'
Copy-Filtered $cuaRelease (Join-Path $cuaOut 'release') @()
Copy-Filtered (Join-Path $cuaHome 'skills\cua-driver') (Join-Path $cuaOut 'skills\cua-driver') @()
$cuaVersion = (Split-Path -Leaf $cuaRelease).Split('-')[0]
[System.IO.File]::WriteAllText((Join-Path $cuaOut 'version.txt'), $cuaVersion, (New-Object System.Text.UTF8Encoding($false)))

# 4c. SQLite CLI for the OpenCode credential store (opencode.db)
$sqlite = (Get-Command sqlite3 -ErrorAction SilentlyContinue).Source
if (-not $sqlite) {
    $candidate = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Packages') -Filter 'sqlite3.exe' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($candidate) { $sqlite = $candidate.FullName }
}
if (-not $sqlite -or -not (Test-Path -LiteralPath $sqlite)) { throw 'sqlite3.exe not found (required to write OpenCode provider credentials)' }
$toolsOut = Join-Path $Payload 'tools'
New-Item -ItemType Directory -Force -Path $toolsOut | Out-Null
Copy-Item -LiteralPath $sqlite -Destination (Join-Path $toolsOut 'sqlite3.exe') -Force

# 5. Russian localization kit
$ruOut = Join-Path $Payload 'ru-patch'
New-Item -ItemType Directory -Force -Path $ruOut | Out-Null
foreach ($name in @('ru-RU.js', 'ru-flavor.js', 'reapply.js', 'native-ru.js', 'autostart.js', 'watch-ru.js', 'install-ru.cmd', 'uninstall-ru.cmd', 'README.md', 'LICENSE')) {
    $from = Join-Path $RuProject $name
    if (-not (Test-Path -LiteralPath $from)) { throw "Ru kit file not found: $from" }
    Copy-Item -LiteralPath $from -Destination (Join-Path $ruOut $name) -Force
}

Copy-Item -LiteralPath (Join-Path $Project 'src\README-AGENT-SETUP.md') -Destination (Join-Path $Payload 'README-AGENT-SETUP.md') -Force

# Secret scan: no live API key/token value may enter the payload.
Write-Host 'Scanning payload for secrets...'
if ($secretValues.Count -gt 0) {
    $scanFiles = Get-ChildItem -LiteralPath $Payload -Recurse -File | Where-Object { $_.Length -lt 4MB -and $_.FullName -notmatch '\\cua-driver\\|\\tools\\' }
    foreach ($f in $scanFiles) {
        $text = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
        foreach ($secret in $secretValues) {
            if ($text.Contains($secret)) { throw ("Secret value leaked into payload: " + $f.FullName) }
        }
    }
}

Write-Host 'Creating payload.zip...'
$zip = Join-Path $Build 'payload.zip'
[System.IO.Compression.ZipFile]::CreateFromDirectory($Payload, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
$zipInfo = Get-Item -LiteralPath $zip
Write-Host ("Payload zip: {0:N0} bytes" -f $zipInfo.Length)

$icon = Join-Path $Build 'app.ico'
try { New-AppIcon $icon } catch { Write-Warning ("Icon skipped: " + $_.Exception.Message); $icon = $null }

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "csc.exe not found: $csc" }
$cscArgs = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
    ('/out:' + $Exe),
    ('/win32manifest:' + (Join-Path $Project 'src\app.manifest')),
    ('/resource:' + $zip + ',payload.zip'),
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
    '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll',
    '/r:System.Web.Extensions.dll', '/r:System.Core.dll', '/r:System.Management.dll',
    (Join-Path $Project 'src\Installer.cs')
)
if ($icon) { $cscArgs = @('/win32icon:' + $icon) + $cscArgs }
Write-Host 'Compiling installer...'
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }

$exeInfo = Get-Item -LiteralPath $Exe
$hash = (Get-FileHash -LiteralPath $Exe -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host ("Built: {0} ({1:N0} bytes)" -f $Exe, $exeInfo.Length)
Write-Host ("SHA256: {0}" -f $hash)
Set-Content -LiteralPath (Join-Path $Dist 'SHA256SUMS.txt') -Value ("{0}  {1}" -f $hash, (Split-Path $Exe -Leaf)) -Encoding ASCII

if (-not $env:OC_INSTALLER_KEEP_BUILD) {
    Remove-Item -LiteralPath $Build -Recurse -Force -ErrorAction SilentlyContinue
}
