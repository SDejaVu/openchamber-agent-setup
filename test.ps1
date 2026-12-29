# Smoke tests for OpenChamber Agent Setup 1.2.19. ASCII-only source.
$ErrorActionPreference = 'Stop'
$Project = $PSScriptRoot
$Exe = Join-Path $Project 'dist\OpenChamber-Agent-Setup-1.2.19.exe'
if (-not (Test-Path -LiteralPath $Exe)) { throw "Exe not found: $Exe" }

$Base = Join-Path $env:LOCALAPPDATA 'Temp\opencode\oc-agent-setup-test'
$oldKit = Join-Path $Base 'fresh-profile\.config\openchamber\ru-patch'
$oldPidFile = Join-Path $oldKit 'watch-ru.pid'
if (Test-Path -LiteralPath $oldPidFile) {
    try {
        $oldPid = [int](Get-Content -LiteralPath $oldPidFile -Raw).Trim()
        if ($oldPid -gt 0) { Stop-Process -Id $oldPid -Force -ErrorAction SilentlyContinue }
    } catch { }
}
if (Test-Path -LiteralPath $Base) { Remove-Item -LiteralPath $Base -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Base | Out-Null

$script:pass = 0
function Assert-True($Condition, [string]$Message) {
    if (-not $Condition) { throw ("ASSERT FAILED: " + $Message) }
    $script:pass++
}
function Assert-File([string]$Path, [string]$Message) {
    Assert-True (Test-Path -LiteralPath $Path -PathType Leaf) ($Message + " (" + $Path + ")")
}
function Assert-NoFile([string]$Path, [string]$Message) {
    Assert-True (-not (Test-Path -LiteralPath $Path)) ($Message + " (" + $Path + ")")
}
function Read-Utf8([string]$Path) { return [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8) }
function Write-Utf8NoBom([string]$Path, [string]$Text) {
    [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding($false)))
}
$HomeDir = $env:USERPROFILE
$LiveAssets = Join-Path $env:LOCALAPPDATA 'Programs\@openchamberelectron\resources\web-dist\assets'
$LiveRuKit = Join-Path $HomeDir '.config\openchamber\ru-patch'
$KatexBackupFile = Get-ChildItem -LiteralPath (Join-Path $LiveRuKit 'backup-auto') -Recurse -Filter 'katex.min-*.js' |
    Where-Object { -not (Read-Utf8 $_.FullName).Contains('import("./ru-RU.js")') } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $KatexBackupFile) { throw 'Live original katex backup not found in backup-auto' }
$KatexName = $KatexBackupFile.Name
$KatexBase = [System.IO.Path]::GetFileNameWithoutExtension($KatexName)
$KatexBackup = $KatexBackupFile.FullName
$PenBackupFile = Get-ChildItem -LiteralPath (Join-Path $LiveRuKit 'backup-auto') -Recurse -Filter 'penDragRelay-*.js' |
    Where-Object { -not (Read-Utf8 $_.FullName).Contains('import("./ru-flavor.js")') } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $PenBackupFile) { throw 'Live original penDragRelay backup not found in backup-auto' }
$PenName = $PenBackupFile.Name
$PenBackup = $PenBackupFile.FullName

$OwnerName = $null
$OwnerOriginal = $null
foreach ($f in (Get-ChildItem -LiteralPath (Join-Path $LiveRuKit 'backup-auto') -Recurse -Filter 'index-*.js' | Sort-Object LastWriteTime -Descending)) {
    $t = Read-Utf8 $f.FullName
    if ($t.Contains('en:"en-US"') -and $t.Contains('de:"de-DE"')) {
        $OwnerName = $f.Name
        $OwnerOriginal = $t.Replace('ru:"ru-RU",', '')
        break
    }
}
if (-not $OwnerName) { throw 'Locale map owner backup not found in backup-auto' }

# OpenChamber 2.12+ layout backups (store-*.js + penDragRelay-*.js).
$StoreBackupFile = $null
$Pen212BackupFile = $null
foreach ($d in (Get-ChildItem -LiteralPath (Join-Path $LiveRuKit 'backup-auto') -Directory | Sort-Object LastWriteTime -Descending)) {
    $sf = Get-ChildItem -LiteralPath $d.FullName -Filter 'store-*.js' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $sf) { continue }
    $st = Read-Utf8 $sf.FullName
    if (-not ($st.Contains('openchamber.i18n.v1') -and $st.Contains('common.language.english'))) { continue }
    if ($st.Contains('common.language.russian')) { continue }
    $pf = Get-ChildItem -LiteralPath $d.FullName -Filter 'penDragRelay-*.js' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $pf) { continue }
    $pt = Read-Utf8 $pf.FullName
    $pm = [regex]::Match($pt, 'de:\(\)=>([\w$]+)\(\(\)=>import\("\./de-[^"]+"\),\[\]\)')
    if (-not $pm.Success) { continue }
    $StoreBackupFile = $sf
    $Pen212BackupFile = $pf
    break
}
if (-not $StoreBackupFile) { throw 'Live original store-*.js backup not found in backup-auto' }
$StoreName = $StoreBackupFile.Name
$StoreBase = [System.IO.Path]::GetFileNameWithoutExtension($StoreName)
$StoreBackup = $StoreBackupFile.FullName
$Pen212Name = $Pen212BackupFile.Name
$Pen212Backup = $Pen212BackupFile.FullName

function New-FakeApp212([string]$Dir) {
    $assets = Join-Path $Dir 'resources\web-dist\assets'
    New-Item -ItemType Directory -Force -Path $assets | Out-Null
    Copy-Item -LiteralPath $StoreBackup -Destination (Join-Path $assets $StoreName) -Force
    Copy-Item -LiteralPath $Pen212Backup -Destination (Join-Path $assets $Pen212Name) -Force
    return $assets
}

function Assert-StorePatched([string]$Assets, [string]$Label) {
    $t = Read-Utf8 (Join-Path $Assets $StoreName)
    Assert-True ($t.Contains('import("./ru-RU.js")')) ($Label + ': import ru-RU in store')
    $list = [regex]::Match($t, '\[`en`,`de`,`fr`[^\]]*\]')
    Assert-True ($list.Success -and $list.Value.Contains('`ru`')) ($Label + ': ru in language list')
    $map = [regex]::Match($t, '\{en:`common\.language\.english`,fr:[^}]*\}')
    Assert-True ($map.Success -and $map.Value.Contains('ru:`common.language.russian`')) ($Label + ': ru label map')
    Assert-True ($t.Contains('"common.language.russian":`' + [char]0x0420 + [char]0x0443 + [char]0x0441 + [char]0x0441 + [char]0x043A + [char]0x0438 + [char]0x0439 + '`')) ($Label + ': Russian label in base dictionary')
    Assert-True ($t.Contains('if(t2===`ru`||t2.startsWith(`ru-`))return`ru`;')) ($Label + ': ru locale detection')
}

function New-FakeApp([string]$Dir) {
    $assets = Join-Path $Dir 'resources\web-dist\assets'
    New-Item -ItemType Directory -Force -Path $assets | Out-Null
    Copy-Item -LiteralPath $KatexBackup -Destination (Join-Path $assets $KatexName) -Force
    Copy-Item -LiteralPath $PenBackup -Destination (Join-Path $assets $PenName) -Force
    Write-Utf8NoBom (Join-Path $assets $OwnerName) $OwnerOriginal
    return $assets
}

function Invoke-Setup([string]$Root, [string]$App, [string]$Log, [string]$Components = '', [string[]]$Extra = @()) {
    $argList = @('/silent', ('/root=' + $Root), ('/app=' + $App), ('/log=' + $Log))
    if ($Components -ne '') { $argList += ('/components=' + $Components) }
    if ($Extra.Count -gt 0) { $argList += $Extra }
    $p = Start-Process -FilePath $Exe -ArgumentList $argList -Wait -PassThru
    return $p.ExitCode
}

function Assert-KatexPatched([string]$Assets, [string]$Label) {
    $t = Read-Utf8 (Join-Path $Assets $KatexName)
    Assert-True ($t.Contains('import("./ru-RU.js")')) ($Label + ': import ru-RU')
    $list = [regex]::Match($t, '\["en","de","fr",[^\]]*\]')
    Assert-True ($list.Success -and $list.Value.Contains('"ru"')) ($Label + ': ru in language list')
    $map = [regex]::Match($t, '\{en:"common\.language\.english",[^}]*\}')
    Assert-True ($map.Success -and $map.Value.Contains('ru:"common.language.russian"')) ($Label + ': ru label map')
    Assert-True ($t.Contains('"common.language.russian":"\u0420\u0443\u0441\u0441\u043a\u0438\u0439"')) ($Label + ': Russian label in base dictionary')
    Assert-True ($t.Contains('if(t==="ru"||t.startsWith("ru-"))return"ru";')) ($Label + ': ru locale detection')
}

function Assert-CuaInstalled([string]$Root, [string]$Label) {
    $bin = Join-Path $Root 'AppData\Local\Programs\Cua\cua-driver\bin'
    foreach ($f in @('cua-driver.exe', 'cua-driver-uia.exe', 'cua-cursor-theme.exe')) {
        Assert-File (Join-Path $bin $f) ($Label + ': cua binary ' + $f)
    }
    Assert-File (Join-Path $Root '.cua-driver\skills\cua-driver\SKILL.md') ($Label + ': cua skill installed')
    $cuaExe = Join-Path $bin 'cua-driver.exe'
    $out = & $cuaExe --version 2>&1 | Out-String
    Assert-True ($LASTEXITCODE -eq 0 -and $out -match 'cua-driver\s+\d') ($Label + ': copied cua-driver.exe runs (--version)')
}

$sqliteExe = (Get-Command sqlite3 -ErrorAction SilentlyContinue).Source
if (-not $sqliteExe) { throw 'sqlite3.exe not found on test machine' }
function New-CredDb([string]$Root) {
    $dbDir = Join-Path $Root '.local\share\opencode'
    New-Item -ItemType Directory -Force -Path $dbDir | Out-Null
    $db = Join-Path $dbDir 'opencode.db'
    $schema = @'
CREATE TABLE credential (
  id text PRIMARY KEY,
  integration_id text,
  label text NOT NULL,
  value text NOT NULL,
  connector_id text,
  method_id text,
  active integer,
  time_created integer NOT NULL,
  time_updated integer NOT NULL
);
'@
    $schema | & $sqliteExe $db
    if ($LASTEXITCODE -ne 0) { throw 'failed to create test credential db' }
    return $db
}
function Invoke-Sql([string]$Db, [string]$Sql) {
    $Sql | & $sqliteExe $Db
    if ($LASTEXITCODE -ne 0) { throw ('sqlite failed: ' + $Sql) }
}
function Get-CredRows([string]$Db) {
    $out = & $sqliteExe -json $Db "SELECT id,integration_id,label,value,active FROM credential ORDER BY integration_id, active DESC, id;"
    if (-not $out) { return @() }
    $json = ($out -join "`n")
    if (-not $json.Trim()) { return @() }
    $parsed = $json | ConvertFrom-Json
    $list = New-Object System.Collections.ArrayList
    foreach ($item in $parsed) { [void]$list.Add($item) }
    return $list.ToArray()
}

# ---------- Test 1: fresh install without Ollama, without API keys ----------
Write-Host 'Test 1: fresh install (no Ollama, skip API, with CUA)...'
$fresh = Join-Path $Base 'fresh-profile'
$freshApp = Join-Path $Base 'fresh-app'
$freshAssets = New-FakeApp $freshApp
$freshLog = Join-Path $Base 'fresh.log'
$code = Invoke-Setup $fresh $freshApp $freshLog
Assert-True ($code -eq 0) "fresh install exit code 0 (got $code)"
$log = Read-Utf8 $freshLog
Assert-True ($log -notmatch '\[!\]') 'fresh install has no warnings'
$oc = Join-Path $fresh '.config\opencode'
Assert-File (Join-Path $oc 'AGENTS.md') 'AGENTS.md installed'
$agentsMd = Read-Utf8 (Join-Path $oc 'AGENTS.md')
Assert-True ($agentsMd.Contains($fresh)) 'AGENTS.md paths adapted to target profile'
Assert-True ($agentsMd.Contains('token-budget')) 'AGENTS.md contains token-budget block'
Assert-File (Join-Path $oc 'output-style.md') 'output-style.md installed'
Assert-File (Join-Path $oc 'scripts\token-budget.ps1') 'token-budget script installed'
Assert-File (Join-Path $oc 'scripts\Install-ClaudeLike.ps1') 'ClaudeLike installer script installed'
# DeepSeek Harness (dsh) integration: command + skill + runner scripts (nested folder).
Assert-File (Join-Path $oc 'commands\dsh.md') 'dsh command installed'
Assert-File (Join-Path $oc 'skills\dsh-parallel\SKILL.md') 'dsh-parallel skill installed'
$dshSkill = Read-Utf8 (Join-Path $oc 'skills\dsh-parallel\SKILL.md')
Assert-True ($dshSkill.Contains('$env:USERPROFILE\.config\opencode\scripts\dsh\dsh-run.mjs')) 'dsh skill uses portable runner path'
Assert-File (Join-Path $oc 'scripts\dsh\dsh-run.mjs') 'dsh runner script installed'
Assert-File (Join-Path $oc 'scripts\dsh\dsh-one.ps1') 'dsh wrapper script installed'
Assert-File (Join-Path $oc 'scripts\dsh\headless-massai.patch.yml') 'dsh profile patch installed'
$dshRunner = Read-Utf8 (Join-Path $oc 'scripts\dsh\dsh-run.mjs')
$freshForward = $fresh.Replace('\', '/')
Assert-True ($dshRunner.Contains($freshForward + '/AppData/Local/Programs/DeepSeek Harness MASS AI')) 'dsh runner DSH_ROOT adapted to target profile'
Assert-True ($dshRunner.Contains($freshForward + '/AppData/Local/MASS AI/dsh')) 'dsh runner DSH_HOME adapted to target profile'
Assert-True ($dshRunner.Contains('MASSAI_TOKEN') -and -not $dshRunner.Contains("'C:/Users/kot/AppData/Local/Programs/DeepSeek Harness MASS AI'") -and -not $dshRunner.Contains("'C:/Users/kot/AppData/Local/MASS AI/dsh'")) 'dsh runner has no foreign hardcoded profile paths'
$scriptBak = Get-ChildItem (Join-Path $oc 'scripts') -Recurse -File | Where-Object { $_.Name -match '\.bak' }
Assert-True (-not $scriptBak) 'backup files excluded from scripts'
Assert-True ((Get-ChildItem (Join-Path $oc 'commands') -Filter '*.md').Count -eq 16) 'commands installed without Ollama-only free command'
Assert-NoFile (Join-Path $oc 'commands\free.md') 'Ollama-only free command not installed'
Assert-File (Join-Path $oc 'commands\normal.md') 'normal command installed'
Assert-NoFile (Join-Path $oc 'commands\review.md.bak-20261202-093846') 'backup files excluded from commands'
Assert-NoFile (Join-Path $oc 'plugins\mode-switch.js') 'Ollama mode-switch plugin not installed'
Assert-File (Join-Path $oc 'output-styles\concise.md') 'output styles installed'
$cfgText = Read-Utf8 (Join-Path $oc 'opencode.json')
Assert-True (-not $cfgText.Contains('__PRESERVE__')) 'no preserve markers left in opencode.json'
$cfg = $cfgText | ConvertFrom-Json
Assert-True ($cfg.model -eq 'deepseek/deepseek-flash') 'model set'
Assert-True ($cfg.small_model -match '^strata/.+') 'small_model points to Strata local model'
$strataModel = $cfg.small_model.Substring('strata/'.Length)
Assert-True (-not ($cfg.providers.PSObject.Properties.Name -contains 'ollama')) 'no Ollama provider configured'
Assert-True ($cfg.providers.strata.settings.baseURL -eq 'http://127.0.0.1:8080/v1' -and $cfg.providers.strata.settings.apiKey -eq 'strata-local') 'Strata provider defaults configured'
Assert-True ($cfg.providers.strata.models.PSObject.Properties.Name -contains $strataModel) 'Strata provider contains recommended model'
Assert-True ($cfg.providers.strata.models.$strataModel.limit.context -gt 0 -and $cfg.providers.strata.models.$strataModel.capabilities.tools -eq $true) 'Strata model config has context limit and tools'
Assert-True ($cfg.agents.PSObject.Properties.Name -contains 'reviewer') 'agents present'
Assert-True ($cfg.agents.build.model -eq 'deepseek/deepseek-flash#high') '1214 routing: build = high'
Assert-True ($cfg.agents.plan.model -eq 'deepseek/deepseek-flash#high' -and $cfg.agents.general.model -eq 'deepseek/deepseek-flash#high') '1214 routing: plan/general = high'
Assert-True ($cfg.agents.reviewer.model -eq 'deepseek/deepseek-flash#high') '1214 routing: reviewer = high (not Pro)'
Assert-True ($cfg.agents.architect.model -eq 'deepseek/deepseek-flash#max' -and $cfg.agents.security.model -eq 'deepseek/deepseek-flash#max') '1214 routing: architect/security = max'
Assert-True ($cfg.agents.chat.model -eq $cfg.small_model -and $cfg.agents.control.model -eq $cfg.small_model -and $cfg.agents.tester.model -eq $cfg.small_model -and $cfg.agents.researcher.model -eq $cfg.small_model -and $cfg.agents.explore.model -eq $cfg.small_model) 'local agents: chat/control/tester/researcher/explore = Strata'
Assert-True ($cfg.agents.docs.model -eq $cfg.small_model -and $cfg.agents.compaction.model -eq $cfg.small_model -and $cfg.agents.summary.model -eq $cfg.small_model) 'local agents: docs/compaction/summary = Strata'
Assert-True ($cfg.agents.local.model -eq $cfg.small_model -and $cfg.agents.free.model -eq $cfg.small_model -and $cfg.agents.worker.model -eq $cfg.small_model) 'local agents: local/free/worker = Strata'
Assert-True ($cfg.permissions.Count -gt 20) 'permissions present'
Assert-True ($cfg.instructions -contains '~/.config/opencode/output-style.md') 'instructions present'
Assert-True ($cfg.provider.deepseek.options.apiKey -eq '') 'fresh config has empty deepseek key'
Assert-True ($cfg.mcp.servers.'cua-driver'.type -eq 'local') 'cua-driver MCP registered'
$expectedCua = Join-Path $fresh 'AppData\Local\Programs\Cua\cua-driver\bin\cua-driver.exe'
Assert-True ($cfg.mcp.servers.'cua-driver'.command[0] -eq $expectedCua) 'cua-driver MCP path points to target profile'
Assert-True ($cfg.mcp.servers.'cua-driver'.command[1] -eq 'mcp') 'cua-driver MCP command uses mcp subcommand'
Assert-True (-not ($cfg.mcp.servers.PSObject.Properties.Name -contains 'sgai')) 'fresh config does not contain sgai secret server'
Assert-CuaInstalled $fresh 'fresh'
Assert-True ((Get-ChildItem (Join-Path $oc 'skills') -Directory).Count -ge 500) 'skills catalog installed'
Assert-File (Join-Path $oc 'skills-admin\hide.ps1') 'skills-admin installed'
Assert-True ((Read-Utf8 (Join-Path $oc 'skills-admin\hide.ps1')).Contains($fresh)) 'skills-admin script path adapted'
Assert-True (Test-Path -LiteralPath (Join-Path $fresh '.claude\skills\code-review\SKILL.md')) '.claude skills installed'
Assert-True (Test-Path -LiteralPath (Join-Path $fresh '.claude\skills\room-cli\SKILL.md')) '.claude room-cli skill installed'
Assert-True (Test-Path -LiteralPath (Join-Path $fresh '.claude\commands\review.md')) '.claude commands installed'
Assert-True ((Get-ChildItem (Join-Path $fresh '.agents\skills') -Directory).Count -ge 30) '.agents skills installed'
Assert-True ($log.Contains('Strata: CPU:') -and $log.Contains('providers.strata')) 'Strata PC analysis logged'
Assert-True ($log.Contains('strata launch') -and $log.Contains('--yes --no-tui')) 'Strata recommendation launch command logged'
Assert-File (Join-Path $oc 'STRATA.md') 'Strata recommendation file written'
$strataMd = Read-Utf8 (Join-Path $oc 'STRATA.md')
Assert-True ($strataMd.Contains($strataModel) -and $strataMd.Contains('CPU:') -and $strataMd.Contains('strata launch')) 'Strata file contains PC analysis and model'
Assert-NoFile (Join-Path $oc 'ollama') 'no Ollama: ollama dir not installed'
Assert-NoFile (Join-Path $fresh 'AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\Ollama (local LLM).vbs') 'no Ollama: ollama autostart not installed'
Assert-NoFile (Join-Path $fresh '.local\share\opencode\opencode.db') 'skip API: credential db not touched/created'

$och = Join-Path $fresh '.config\openchamber'
Assert-File (Join-Path $och 'themes\claude-dark.json') 'claude-dark theme installed'
Assert-File (Join-Path $och 'themes\claude-light.json') 'claude-light theme installed'
$settings = (Read-Utf8 (Join-Path $och 'settings.json')) | ConvertFrom-Json
Assert-True ($settings.lightThemeId -eq 'claude-light' -and $settings.darkThemeId -eq 'claude-dark') 'theme ids in settings.json'
Assert-True (($settings.usageDropdownProviders -contains 'deepseek') -and ($settings.usageDropdownProviders -contains 'xai') -and ($settings.usageDropdownProviders -contains 'ext-openai-usage') -and ($settings.usageDropdownProviders -contains 'ext-xai-usage')) 'fresh settings include built-in and extension usage providers'
$prefs = (Read-Utf8 (Join-Path $och 'preferences.json')) | ConvertFrom-Json
Assert-True ($prefs.fields.lightThemeId.value -eq 'claude-light' -and $prefs.fields.darkThemeId.value -eq 'claude-dark') 'theme ids in preferences.json'
Assert-True ($settings.smallModelOverride -eq $cfg.small_model -and $settings.smallModelUseDefault -eq $false) 'OpenChamber settings small model = Strata'
Assert-True ($prefs.fields.smallModelOverride.value -eq $cfg.small_model -and $prefs.fields.smallModelUseDefault.value -eq $false) 'OpenChamber preferences small model = Strata'
Assert-True (($prefs.fields.usageDropdownProviders.value -contains 'ext-openai-usage') -and ($prefs.fields.usageDropdownProviders.value -contains 'ext-xai-usage')) 'fresh preferences include extension usage providers'
foreach ($ext in @('files-nav', 'deepseek-usage', 'openai-usage', 'xai-usage', 'openchamber-nvitop')) {
    Assert-True (Test-Path -LiteralPath (Join-Path $och ("extensions\{0}" -f $ext))) ("extension $ext installed")
}
Assert-File (Join-Path $och 'extensions\files-nav\panel\main.js') 'files-nav built bundle installed'
Assert-NoFile (Join-Path $och 'extensions\openai-usage\node_modules') 'node_modules excluded from extensions'
$ext = (Read-Utf8 (Join-Path $och 'extensions.json')) | ConvertFrom-Json
Assert-True ($ext.paths.Count -eq 5) 'five extension paths registered'
Assert-True (@($ext.installedIds.PSObject.Properties).Count -eq 5 -and @($ext.installedIds.PSObject.Properties.Name) -contains (Join-Path $och 'extensions\openai-usage')) 'extensions.json records installedIds for registered extensions'
$openaiPkg = (Read-Utf8 (Join-Path $och 'extensions\openai-usage\package.json')) | ConvertFrom-Json
Assert-True ($openaiPkg.version -eq '0.2.4') 'openai-usage extension version 0.2.4 packaged'
Assert-True ($null -eq $openaiPkg.openchamber.contributes.statusSection) 'openai-usage has no duplicate statusSection'
Assert-True ($null -ne $openaiPkg.openchamber.contributes.quota) 'openai-usage still provides native quota card'
$openaiSvc = Read-Utf8 (Join-Path $och 'extensions\openai-usage\service\main.ts')
Assert-True ($openaiSvc.Contains('/v1/organization/costs') -and $openaiSvc.Contains('openai-admin-key') -and $openaiSvc.Contains("windows['Admin API']") -and $openaiSvc.Contains('rawError.slice(0, 117)') -and $openaiSvc.Contains('ProxyAgent') -and $openaiSvc.Contains('Internet Settings')) 'openai-usage 0.2.4 packages Admin API spend, proxy support, secret-file lookup and length-limited Admin API error row'
Assert-True ((Read-Utf8 (Join-Path $och 'extensions\openai-usage\service\main.js')).Contains('organization/costs')) 'openai-usage built service bundle includes Admin API code'
Assert-True (-not ($ext.disabledGuests.PSObject.Properties.Name -contains 'files-nav') -and -not ($ext.disabledGuests.PSObject.Properties.Name -contains 'openai-usage') -and -not ($ext.disabledGuests.PSObject.Properties.Name -contains 'xai-usage')) 'fresh extensions.json does not list enabled guests as disabled'
foreach ($p in @($ext.disabledGuests.PSObject.Properties)) { Assert-True ($p.Value -eq $true) ("disabledGuests value is literal true: " + $p.Name) }
Assert-NoFile (Join-Path $fresh '.config\opencode\secrets\openai-admin-key') 'fresh install does not create admin key file'
foreach ($p in $ext.paths) { Assert-True ($p.StartsWith($och, [StringComparison]::OrdinalIgnoreCase)) ('extension path absolute under target: ' + $p) }

# Russian localization 2.10.1+
$kit = Join-Path $och 'ru-patch'
foreach ($f in @('ru-RU.js', 'ru-flavor.js', 'reapply.js', 'native-ru.js', 'autostart.js', 'watch-ru.js', 'install-ru.cmd', 'uninstall-ru.cmd', 'README.md')) {
    Assert-File (Join-Path $kit $f) ("ru kit file installed: $f")
}
Assert-True ((Read-Utf8 (Join-Path $kit 'native-ru.js')).Contains('patchAsar') -and (Read-Utf8 (Join-Path $kit 'native-ru.js')).Contains('MENU_LOCALE_DICTIONARIES')) 'native menu (app.asar) patcher packaged with ru kit'
Assert-KatexPatched $freshAssets 'fresh katex'
Assert-True ((Read-Utf8 (Join-Path $freshAssets $PenName)).Contains('import("./ru-flavor.js")')) 'fresh penDragRelay: ru-flavor loader connected'
Assert-True ((Read-Utf8 (Join-Path $freshAssets $OwnerName)).Contains('ru:"ru-RU"')) 'fresh index: locale map ru-RU'
$bdirRu = Join-Path $kit ("backup-auto\{0}" -f $KatexBase)
Assert-File (Join-Path $bdirRu $KatexName) 'versioned katex backup created'
Assert-File (Join-Path $bdirRu $PenName) 'versioned flavor loader backup created'
Assert-File (Join-Path $bdirRu $OwnerName) 'versioned locale map backup created'
Assert-True ((Get-FileHash -LiteralPath (Join-Path $bdirRu $KatexName) -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $KatexBackup -Algorithm SHA256).Hash) 'katex backup equals original'
$watchCfg = (Read-Utf8 (Join-Path $kit 'watch-config.json')) | ConvertFrom-Json
Assert-True ($watchCfg.appDir -eq $freshApp) 'watch-config appDir points to app base'
$vbsPath = Join-Path $fresh 'AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\OpenChamber RU AutoPatch.vbs'
Assert-File $vbsPath 'localization watcher autostart vbs installed'
$vbsBytes = [System.IO.File]::ReadAllBytes($vbsPath)
Assert-True ($vbsBytes.Length -gt 4 -and $vbsBytes[0] -eq 0xFF -and $vbsBytes[1] -eq 0xFE) 'autostart vbs is UTF-16LE with BOM'
$vbsText = [System.Text.Encoding]::Unicode.GetString($vbsBytes, 2, $vbsBytes.Length - 2)
Assert-True ($vbsText.Contains('WScript.Shell') -and $vbsText.Contains('node.exe') -and $vbsText.Contains((Join-Path $kit 'watch-ru.js'))) 'autostart vbs points to node + watch-ru.js'
Assert-NoFile (Join-Path $kit 'watch-ru.pid') 'test profile does not spawn background watcher'

# Watcher end-to-end.
$nodeExe = (Get-Command node -ErrorAction SilentlyContinue).Source
if (-not $nodeExe) { throw 'Node.js is required for watcher test' }
$watchLog = Join-Path $kit 'auto-apply.log'
$watchProc = Start-Process -FilePath $nodeExe -ArgumentList @((Join-Path $kit 'watch-ru.js')) -WorkingDirectory $kit -WindowStyle Hidden -PassThru
Start-Sleep -Seconds 2
Assert-File (Join-Path $kit 'watch-ru.pid') 'watcher created pid file'
Assert-File $watchLog 'watcher created auto-apply.log'
$watchLogText = Read-Utf8 $watchLog
Assert-True ($watchLogText.Contains($freshAssets)) 'watcher log mentions assets path'
$beforeLogLength = $watchLogText.Length
Copy-Item -LiteralPath $KatexBackup -Destination (Join-Path $freshAssets $KatexName) -Force
Copy-Item -LiteralPath $PenBackup -Destination (Join-Path $freshAssets $PenName) -Force
Write-Utf8NoBom (Join-Path $freshAssets $OwnerName) $OwnerOriginal
Start-Sleep -Seconds 3
Assert-KatexPatched $freshAssets 'watcher reapplied katex'
Assert-True ((Read-Utf8 (Join-Path $freshAssets $PenName)).Contains('import("./ru-flavor.js")')) 'watcher reapplied flavor loader'
Assert-True ((Read-Utf8 (Join-Path $freshAssets $OwnerName)).Contains('ru:"ru-RU"')) 'watcher reapplied locale map'
Assert-True ((Read-Utf8 $watchLog).Length -gt $beforeLogLength) 'watcher logged re-apply'
$watcherPid = [int](Read-Utf8 (Join-Path $kit 'watch-ru.pid')).Trim()
Stop-Process -Id $watcherPid -Force -ErrorAction SilentlyContinue
Stop-Process -Id $watchProc.Id -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

Assert-File (Join-Path $och 'AGENT-SETUP-README.md') 'installed README copied'
$setupReadme = Read-Utf8 (Join-Path $och 'AGENT-SETUP-README.md')
Assert-True ($setupReadme.Contains('1.2.19')) 'installed README mentions version 1.2.19'

# Idempotence on fresh profile (ru only).
$katexBackupHash = (Get-FileHash -LiteralPath (Join-Path $bdirRu $KatexName) -Algorithm SHA256).Hash
$code = Invoke-Setup $fresh $freshApp $freshLog 'ru'
Assert-True ($code -eq 0) 'second ru run exit code 0'
$log2 = Read-Utf8 $freshLog
Assert-True ($log2 -notmatch '\[!\]') 'second ru run has no warnings'
Assert-True ($log2 -match '\[=\]') 'second ru run reports already patched points'
Assert-True ((Get-FileHash -LiteralPath (Join-Path $bdirRu $KatexName) -Algorithm SHA256).Hash -eq $katexBackupHash) 'versioned backup untouched on second run'
Assert-NoFile (Join-Path $kit 'watch-ru.pid') 'stale pid file cleaned by second run'

# ---------- Test 1b: no GPU -> Strata provider must not be integrated ----------
Write-Host 'Test 1b: no GPU skips Strata provider integration and cleans Strata config...'
$ng = Join-Path $Base 'no-gpu-profile'
$ngApp = Join-Path $Base 'no-gpu-app'
$null = New-FakeApp $ngApp
$ngOc = Join-Path $ng '.config\opencode'
$ngOch = Join-Path $ng '.config\openchamber'
New-Item -ItemType Directory -Force -Path $ngOc, $ngOch | Out-Null
Write-Utf8NoBom (Join-Path $ngOc 'opencode.json') @'
{
  "model": "deepseek/deepseek-flash",
  "small_model": "strata/inkling-2-mini-sq-15",
  "provider": { "deepseek": { "options": { "apiKey": "sk-existing-1234567890" } } },
  "providers": { "strata": { "package": "@opencode/ai/providers/openai-compatible", "name": "Strata (local)", "settings": { "baseURL": "http://127.0.0.1:8090/v1", "apiKey": "strata-local" }, "models": { "inkling-2-mini-sq-15": { "name": "Inkling-2-Mini (Strata, local)", "type": "chat" } } } },
  "agents": {
    "local": { "model": "strata/inkling-2-mini-sq-15" },
    "free": { "model": "strata/inkling-2-mini-sq-15" },
    "worker": { "model": "strata/inkling-2-mini-sq-15" },
    "chat": { "model": "strata/inkling-2-mini-sq-15" },
    "docs": { "model": "strata/inkling-2-mini-sq-15" }
  }
}
'@
Write-Utf8NoBom (Join-Path $ngOch 'settings.json') '{"smallModelUseDefault":false,"smallModelOverride":"strata/inkling-2-mini-sq-15"}'
Write-Utf8NoBom (Join-Path $ngOch 'preferences.json') '{"version":1,"fields":{"smallModelOverride":{"updatedAt":1,"value":"strata/inkling-2-mini-sq-15"}}}'
$ngLog = Join-Path $Base 'no-gpu.log'
$env:OPENCHAMBER_NO_GPU = '1'
try {
    $code = Invoke-Setup $ng $ngApp $ngLog 'config,strata' @('/skip-api')
} finally {
    Remove-Item Env:\OPENCHAMBER_NO_GPU -ErrorAction SilentlyContinue
}
Assert-True ($code -eq 0) "no-GPU install exit code 0 (got $code)"
$ngLogText = Read-Utf8 $ngLog
Assert-True ($ngLogText.Contains('Strata')) 'no-GPU log mentions Strata check'
Assert-True (-not $ngLogText.Contains('qwen3.8-flash-next')) 'no-GPU log has no Strata model recommendation'
Assert-True (-not $ngLogText.Contains('--no-tui')) 'no-GPU log has no Strata launch command'
$ngCfgText = Read-Utf8 (Join-Path $ngOc 'opencode.json')
Assert-True (-not $ngCfgText.Contains('strata/')) 'no-GPU opencode.json has no strata model references'
$ngCfg = $ngCfgText | ConvertFrom-Json
Assert-True (-not ($ngCfg.PSObject.Properties.Name -contains 'providers')) 'no-GPU: providers block removed when only Strata was there'
Assert-True ($ngCfg.small_model -eq 'deepseek/deepseek-flash') 'no-GPU: small_model falls back to main model'
Assert-True ($ngCfg.agents.PSObject.Properties.Name -notcontains 'local' -and $ngCfg.agents.PSObject.Properties.Name -notcontains 'free' -and $ngCfg.agents.PSObject.Properties.Name -notcontains 'worker') 'no-GPU: local/free/worker agents removed'
Assert-True ($ngCfg.agents.chat.model -eq 'deepseek/deepseek-flash#low' -and $ngCfg.agents.docs.model -eq 'deepseek/deepseek-flash#none') 'no-GPU: small agents routed to DeepSeek instead of Strata'
Assert-NoFile (Join-Path $ngOc 'STRATA.md') 'no-GPU: STRATA.md not written'
$ngSet = (Read-Utf8 (Join-Path $ngOch 'settings.json')) | ConvertFrom-Json
Assert-True ($ngSet.smallModelOverride -eq 'deepseek/deepseek-flash') 'no-GPU: OpenChamber settings small model reset from Strata'
$ngPrefs = (Read-Utf8 (Join-Path $ngOch 'preferences.json')) | ConvertFrom-Json
Assert-True ($ngPrefs.fields.smallModelOverride.value -eq 'deepseek/deepseek-flash') 'no-GPU: OpenChamber preferences small model reset from Strata'

# ---------- Test 2: merge with existing config, Strata recommendation ----------
Write-Host 'Test 2: merge with existing setup, legacy Ollama cleanup + Strata...'
$exist = Join-Path $Base 'existing-profile'
$existApp = Join-Path $Base 'existing-app'
$existAssets = New-FakeApp $existApp
$eoc = Join-Path $exist '.config\opencode'
$eoch = Join-Path $exist '.config\openchamber'
New-Item -ItemType Directory -Force -Path (Join-Path $eoc 'commands'), (Join-Path $eoc 'skills\my-custom'), (Join-Path $eoch 'extensions\openai-usage'), (Join-Path $eoch 'extensions\other-ext') | Out-Null
Write-Utf8NoBom (Join-Path $eoc 'opencode.json') @'
{
  "model": "old/model",
  "customTop": "keep-me",
  "provider": { "deepseek": { "options": { "apiKey": "sk-existing-1234567890" } }, "xai": { "options": { "apiKey": "xai-existing-1234567890" } } },
  "providers": { "ollama": { "settings": { "apiKey": "ollama-local" } } },
  "agents": { "local": { "model": "ollama/qwen3-4b-local", "description": "old local" } },
  "mcp": { "servers": { "sgai": { "type": "remote", "headers": { "X-API-Key": "sgai-existing-key" } } } }
}
'@
Write-Utf8NoBom (Join-Path $eoc 'AGENTS.md') 'old agents'
Write-Utf8NoBom (Join-Path $eoc 'commands\old-command.md') 'old command'
Write-Utf8NoBom (Join-Path $eoc 'skills\my-custom\SKILL.md') 'my custom skill'
Write-Utf8NoBom (Join-Path $eoch 'extensions\openai-usage\config.json') '{"monthlyBudget": 42}'
Write-Utf8NoBom (Join-Path $eoch 'extensions\other-ext\package.json') '{"name":"other"}'
Write-Utf8NoBom (Join-Path $eoch 'extensions.json') @'
{
  "paths": ["C:\\Old\\extensions\\files-nav", "C:\\Users\\kot\\.config\\openchamber\\extensions\\other-ext"],
  "sources": { "C:\\Old\\extensions\\files-nav": "git" },
  "gitOrigins": { "C:\\Old\\extensions\\files-nav": { "url": "https://old", "gitIdentityId": "global" } },
  "capabilityGrants": { "files-nav": ["files","filesystem"], "other-ext": ["service"] },
  "capabilityScopes": { "files-nav": { "filesystem": ["~/**"] } },
  "disabledGuests": { "files-nav": false, "openai-usage": true, "xai-usage": true },
  "storageIds": { "files-nav": "existing-storage-id-1234", "other-ext": "other-storage-id" }
}
'@
Write-Utf8NoBom (Join-Path $eoch 'settings.json') '{"lightThemeId":"old-light","darkThemeId":"old-dark","customSetting":"keep","usageDropdownProviders":["deepseek","xai"]}'
Write-Utf8NoBom (Join-Path $eoch 'preferences.json') '{"version":1,"fields":{"lightThemeId":{"updatedAt":1,"value":"old-light"},"notifyOnSubtasks":{"updatedAt":1,"value":true},"usageDropdownProviders":{"updatedAt":1,"value":["deepseek","xai"]}}}'
$existLog = Join-Path $Base 'existing.log'
$code = Invoke-Setup $exist $existApp $existLog
Assert-True ($code -eq 0) "existing install exit code 0 (got $code)"
$elog = Read-Utf8 $existLog
Assert-True ($elog -notmatch '\[!\]') 'existing install has no warnings'

$ecfgText = Read-Utf8 (Join-Path $eoc 'opencode.json')
Assert-True (-not $ecfgText.Contains('__PRESERVE__')) 'no markers in merged config'
$ecfg = $ecfgText | ConvertFrom-Json
Assert-True ($ecfg.model -eq 'deepseek/deepseek-flash') 'merged model updated'
Assert-True ($ecfg.customTop -eq 'keep-me') 'unknown existing top-level key preserved'
Assert-True ($ecfg.provider.deepseek.options.apiKey -eq 'sk-existing-1234567890') 'existing deepseek key preserved'
Assert-True ($ecfg.provider.xai.options.apiKey -eq 'xai-existing-1234567890') 'existing xai provider preserved'
Assert-True ($ecfg.mcp.servers.sgai.headers.'X-API-Key' -eq 'sgai-existing-key') 'existing mcp sgai preserved'
Assert-True ($ecfg.mcp.servers.'cua-driver'.command[0] -eq (Join-Path $exist 'AppData\Local\Programs\Cua\cua-driver\bin\cua-driver.exe')) 'cua-driver MCP added next to existing mcp'
Assert-True ($ecfg.agents.PSObject.Properties.Name -contains 'reviewer') 'agents merged'
Assert-True ($ecfg.agents.PSObject.Properties.Name -contains 'local') 'Strata: local agent present'
Assert-True (-not ($ecfg.providers.PSObject.Properties.Name -contains 'ollama')) 'legacy Ollama provider removed from merged config'
Assert-True ($ecfg.small_model -match '^strata/.+') 'Strata: small_model points to local Strata model'
$existStrataModel = $ecfg.small_model.Substring('strata/'.Length)
Assert-True ($ecfg.providers.strata.models.PSObject.Properties.Name -contains $existStrataModel) 'Strata: provider contains model from small_model'
Assert-True ($ecfg.agents.local.model -eq $ecfg.small_model -and $ecfg.agents.free.model -eq $ecfg.small_model -and $ecfg.agents.worker.model -eq $ecfg.small_model) 'Strata: local/free/worker agents use Strata model'
Assert-True ($ecfg.agents.chat.model -eq $ecfg.small_model -and $ecfg.agents.docs.model -eq $ecfg.small_model) 'Strata: small agents use Strata model'
Assert-NoFile (Join-Path $eoc 'plugins\mode-switch.js') 'no Ollama: mode-switch plugin not installed'
Assert-NoFile (Join-Path $eoc 'commands\free.md') 'no Ollama: free command not installed'
Assert-NoFile (Join-Path $eoc 'ollama') 'no Ollama: ollama dir not installed'
$ollamaVbs = Join-Path $exist 'AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\Ollama (local LLM).vbs'
Assert-NoFile $ollamaVbs 'no Ollama: ollama autostart not installed'
Assert-File (Join-Path $eoc 'STRATA.md') 'Strata: recommendation file written'
Assert-CuaInstalled $exist 'existing'
Assert-True (Test-Path -LiteralPath (Join-Path $eoc 'commands\old-command.md')) 'old command not deleted'
Assert-True (Test-Path -LiteralPath (Join-Path $eoc 'skills\my-custom\SKILL.md')) 'custom skill not deleted'
$backups = Get-ChildItem -LiteralPath (Join-Path $eoch 'agent-installer-backup') -Directory
Assert-True ($backups.Count -eq 1) 'one backup directory created'
$bdir = $backups[0].FullName
Assert-File (Join-Path $bdir 'opencode\opencode.json') 'opencode.json backed up'
Assert-True ((Read-Utf8 (Join-Path $bdir 'opencode\AGENTS.md')) -eq 'old agents') 'old AGENTS.md backed up'
Assert-File (Join-Path $bdir 'openchamber\settings.json') 'settings backed up'
Assert-File (Join-Path $bdir 'openchamber\preferences.json') 'preferences backed up'
Assert-File (Join-Path $bdir 'openchamber\extensions.json') 'extensions registry backed up'
Assert-True ((Read-Utf8 (Join-Path $eoch 'extensions\openai-usage\config.json')).Contains('42')) 'existing extension config.json preserved'
$eext = (Read-Utf8 (Join-Path $eoch 'extensions.json')) | ConvertFrom-Json
$filesNavPaths = @($eext.paths | Where-Object { $_ -like '*files-nav' })
Assert-True ($filesNavPaths.Count -eq 1) 'old files-nav path replaced, not duplicated'
Assert-True ($eext.paths.Count -eq 6) 'other-ext path preserved + 5 new'
Assert-True ($eext.storageIds.'files-nav' -eq 'existing-storage-id-1234') 'existing extension storage id preserved'
Assert-True ($eext.capabilityGrants.'other-ext' -contains 'service') 'other extension grants preserved'
Assert-True (-not ($eext.disabledGuests.PSObject.Properties.Name -contains 'files-nav')) 'legacy false disabledGuests entry removed'
Assert-True (-not ($eext.disabledGuests.PSObject.Properties.Name -contains 'openai-usage') -and -not ($eext.disabledGuests.PSObject.Properties.Name -contains 'xai-usage')) 'installed usage extensions are enabled (removed from disabledGuests)'
foreach ($p in @($eext.disabledGuests.PSObject.Properties)) { Assert-True ($p.Value -eq $true) ("merged disabledGuests value is literal true: " + $p.Name) }
$eset = (Read-Utf8 (Join-Path $eoch 'settings.json')) | ConvertFrom-Json
Assert-True ($eset.customSetting -eq 'keep' -and $eset.lightThemeId -eq 'claude-light' -and $eset.darkThemeId -eq 'claude-dark') 'settings merged and theme updated'
Assert-True (($eset.usageDropdownProviders -contains 'deepseek') -and ($eset.usageDropdownProviders -contains 'xai') -and ($eset.usageDropdownProviders -contains 'ext-openai-usage') -and ($eset.usageDropdownProviders -contains 'ext-xai-usage')) 'usage provider list keeps existing entries and adds extension providers'
$eprefs = (Read-Utf8 (Join-Path $eoch 'preferences.json')) | ConvertFrom-Json
Assert-True ($eprefs.fields.notifyOnSubtasks.value -eq $true -and $eprefs.fields.lightThemeId.value -eq 'claude-light') 'preferences merged and theme updated'
Assert-True ($eset.smallModelOverride -eq $ecfg.small_model -and $eprefs.fields.smallModelOverride.value -eq $ecfg.small_model) 'existing OpenChamber small model updated to Strata'
Assert-True (($eprefs.fields.usageDropdownProviders.value -contains 'deepseek') -and ($eprefs.fields.usageDropdownProviders.value -contains 'ext-openai-usage') -and ($eprefs.fields.usageDropdownProviders.value -contains 'ext-xai-usage')) 'preferences usage provider list adds extension providers'
Assert-KatexPatched $existAssets 'existing-profile katex'
Assert-File (Join-Path $eoch 'ru-patch\watch-config.json') 'existing-profile watch config created'

# Second full run: idempotent.
Start-Sleep -Milliseconds 1200
$code = Invoke-Setup $exist $existApp $existLog
Assert-True ($code -eq 0) 'second full run exit code 0'
$ecfg2 = (Read-Utf8 (Join-Path $eoc 'opencode.json')) | ConvertFrom-Json
Assert-True ($ecfg2.provider.deepseek.options.apiKey -eq 'sk-existing-1234567890') 'key still preserved after second run'
Assert-True ($ecfg2.mcp.servers.'cua-driver'.command[0] -eq (Join-Path $exist 'AppData\Local\Programs\Cua\cua-driver\bin\cua-driver.exe')) 'cua MCP path still correct after second run'
$eext2 = (Read-Utf8 (Join-Path $eoch 'extensions.json')) | ConvertFrom-Json
Assert-True ($eext2.paths.Count -eq 6) 'extension paths not duplicated on second run'
$eset2 = (Read-Utf8 (Join-Path $eoch 'settings.json')) | ConvertFrom-Json
Assert-True (@($eset2.usageDropdownProviders | Where-Object { $_ -eq 'ext-openai-usage' }).Count -eq 1 -and @($eset2.usageDropdownProviders | Where-Object { $_ -eq 'ext-xai-usage' }).Count -eq 1) 'usage extension providers not duplicated on second run'
$backupsAfter = @(Get-ChildItem -LiteralPath (Join-Path $eoch 'agent-installer-backup') -Directory | Sort-Object Name)
Assert-True ($backupsAfter.Count -eq 2) 'second run creates its own backup dir'
$bdir2 = $backupsAfter[$backupsAfter.Count - 1].FullName
$elog2 = Read-Utf8 $existLog
Assert-True ($elog2 -notmatch '\[!\]') 'second existing run has no warnings'
Assert-File (Join-Path $bdir2 'startup\OpenChamber RU AutoPatch.vbs') 'second run backed up previous ru autostart vbs'

# ---------- Test 3: partial installs ----------
Write-Host 'Test 3: partial installs...'
$part = Join-Path $Base 'partial-profile'
$partApp = Join-Path $Base 'partial-app'
$null = New-FakeApp $partApp
$partLog = Join-Path $Base 'partial.log'
$code = Invoke-Setup $part $partApp $partLog 'config'
Assert-True ($code -eq 0) 'partial config install exit code 0'
Assert-File (Join-Path $part '.config\opencode\AGENTS.md') 'partial: AGENTS.md installed'
Assert-File (Join-Path $part '.config\opencode\opencode.json') 'partial: opencode.json installed'
$pcfg = (Read-Utf8 (Join-Path $part '.config\opencode\opencode.json')) | ConvertFrom-Json
Assert-True ($pcfg.PSObject.Properties.Name -notcontains 'mcp') 'partial config only: no CUA MCP without cua component'
Assert-NoFile (Join-Path $part '.config\openchamber\extensions') 'partial: extensions not installed'
Assert-NoFile (Join-Path $part '.config\openchamber\themes') 'partial: themes not installed'
Assert-NoFile (Join-Path $part '.config\openchamber\ru-patch') 'partial: ru not installed'
Assert-NoFile (Join-Path $part '.config\opencode\ollama') 'partial: ollama not installed'
Assert-NoFile (Join-Path $part '.claude') 'partial: claude not installed'

$cuaOnly = Join-Path $Base 'cua-only-profile'
$cuaLog = Join-Path $Base 'cua-only.log'
$code = Invoke-Setup $cuaOnly $partApp $cuaLog 'cua'
Assert-True ($code -eq 0) 'cua-only install exit code 0'
Assert-CuaInstalled $cuaOnly 'cua-only'
$ccfg = (Read-Utf8 (Join-Path $cuaOnly '.config\opencode\opencode.json')) | ConvertFrom-Json
Assert-True ($ccfg.mcp.servers.'cua-driver'.command[0] -eq (Join-Path $cuaOnly 'AppData\Local\Programs\Cua\cua-driver\bin\cua-driver.exe')) 'cua-only: opencode.json created with cua MCP'
Assert-NoFile (Join-Path $cuaOnly '.config\opencode\AGENTS.md') 'cua-only: agent config not installed'

# Locked CUA executable: installer must stop the running target-profile process and replace the file.
Write-Host 'Test 3b: locked CUA Driver executable...'
$lockedRoot = Join-Path $Base 'locked-cua-profile'
$lockedBin = Join-Path $lockedRoot 'AppData\Local\Programs\Cua\cua-driver\bin'
New-Item -ItemType Directory -Force -Path $lockedBin | Out-Null
$lockedExe = Join-Path $lockedBin 'cua-driver.exe'
Copy-Item -LiteralPath (Join-Path $env:SystemRoot 'System32\PING.EXE') -Destination $lockedExe -Force
$lockedProc = Start-Process -FilePath $lockedExe -ArgumentList @('-n', '30', '127.0.0.1') -PassThru -WindowStyle Hidden
try {
    Start-Sleep -Milliseconds 400
    Assert-True (-not $lockedProc.HasExited) 'locked CUA test: fake running process started'
    $lockedLog = Join-Path $Base 'locked-cua.log'
    $code = Invoke-Setup $lockedRoot $partApp $lockedLog 'cua'
    Assert-True ($code -eq 0) "locked CUA install exit code 0 (got $code)"
    $lockedLogText = Read-Utf8 $lockedLog
    Assert-True ($lockedLogText -notmatch '\[!\]') 'locked CUA install completed without warnings after stopping process'
    Assert-True ($lockedProc.HasExited) 'locked CUA test: target-profile process was stopped'
    Assert-CuaInstalled $lockedRoot 'locked CUA'
}
finally {
    if ($lockedProc -and -not $lockedProc.HasExited) { Stop-Process -Id $lockedProc.Id -Force -ErrorAction SilentlyContinue }
}

# ---------- Test 3c: OpenChamber 2.12+ layout (store-*.js + penDragRelay-*.js) ----------
Write-Host 'Test 3c: OpenChamber 2.12+ localization layout...'
$p212 = Join-Path $Base 'profile-212'
$app212 = Join-Path $Base 'app-212'
$assets212 = New-FakeApp212 $app212
$log212 = Join-Path $Base 'install-212.log'
$code = Invoke-Setup $p212 $app212 $log212 'ru'
Assert-True ($code -eq 0) "2.12 ru install exit code 0 (got $code)"
$log212Text = Read-Utf8 $log212
Assert-True ($log212Text -notmatch '\[!\]') '2.12 ru install has no warnings'
Assert-StorePatched $assets212 '2.12 fresh store'
$pen212Text = Read-Utf8 (Join-Path $assets212 $Pen212Name)
Assert-True ($pen212Text.Contains('import("./ru-flavor.js")') -and $pen212Text.Contains('ru:()=>')) '2.12 fresh penDragRelay: ru-flavor loader connected'
Assert-File (Join-Path $assets212 'ru-RU.js') '2.12: ru-RU.js copied'
Assert-File (Join-Path $assets212 'ru-flavor.js') '2.12: ru-flavor.js copied'
$kit212 = Join-Path $p212 '.config\openchamber\ru-patch'
$bdir212 = Join-Path $kit212 ("backup-auto\{0}" -f $StoreBase)
Assert-File (Join-Path $bdir212 $StoreName) '2.12: versioned store backup created'
Assert-File (Join-Path $bdir212 $Pen212Name) '2.12: versioned flavor loader backup created'
Assert-True ((Get-FileHash -LiteralPath (Join-Path $bdir212 $StoreName) -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $StoreBackup -Algorithm SHA256).Hash) '2.12: store backup equals original'
Assert-True ((Get-FileHash -LiteralPath (Join-Path $bdir212 $Pen212Name) -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $Pen212Backup -Algorithm SHA256).Hash) '2.12: penDragRelay backup equals original'
$ru212 = Read-Utf8 (Join-Path $assets212 'ru-RU.js')
Assert-True ($ru212.Contains('"tour.welcome"') -and $ru212.Contains('"settings.machines.title"') -and $ru212.Contains('"workflows.panel.enable.title"')) '2.12: dictionary contains translated 2.12 keys'
$code = Invoke-Setup $p212 $app212 $log212 'ru'
Assert-True ($code -eq 0) '2.12 second ru run exit code 0'
$log212Again = Read-Utf8 $log212
Assert-True ($log212Again -notmatch '\[!\]') '2.12 second ru run has no warnings'
Assert-True ($log212Again -match '\[=\].*store|\[=\].*ru-RU|\[=\].*ru-flavor') '2.12 second ru run reports already patched points'

# Watcher end-to-end on the 2.12 layout.
$watchLog212 = Join-Path $kit212 'auto-apply.log'
$watchProc212 = Start-Process -FilePath $nodeExe -ArgumentList @((Join-Path $kit212 'watch-ru.js')) -WorkingDirectory $kit212 -WindowStyle Hidden -PassThru
Start-Sleep -Seconds 2
Assert-True ((Read-Utf8 $watchLog212).Contains($assets212)) '2.12 watcher log mentions assets path'
Copy-Item -LiteralPath $StoreBackup -Destination (Join-Path $assets212 $StoreName) -Force
Copy-Item -LiteralPath $Pen212Backup -Destination (Join-Path $assets212 $Pen212Name) -Force
Start-Sleep -Seconds 3
Assert-StorePatched $assets212 '2.12 watcher reapplied store'
Assert-True ((Read-Utf8 (Join-Path $assets212 $Pen212Name)).Contains('import("./ru-flavor.js")')) '2.12 watcher reapplied flavor loader'
$watcher212Pid = [int](Read-Utf8 (Join-Path $kit212 'watch-ru.pid')).Trim()
Stop-Process -Id $watcher212Pid -Force -ErrorAction SilentlyContinue
Stop-Process -Id $watchProc212.Id -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

# ---------- Test 4: provider API connection + cost optimization ----------
Write-Host 'Test 4: provider API mock + optimization...'
$listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$mockScript = Join-Path $Base 'mock_api.py'
Write-Utf8NoBom $mockScript @'
import sys, json
from http.server import BaseHTTPRequestHandler, HTTPServer
port = int(sys.argv[1])
keys = {"deepseek": "Bearer sk-test-deepseek", "xai": "Bearer xai-test-xai", "openai": "Bearer sk-test-openai"}
class H(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass
    def do_GET(self):
        path = self.path.split('?')[0]
        parts = path.strip('/').split('/')
        auth = self.headers.get('Authorization')
        if path == '/openai/organization/costs':
            ok = auth == 'Bearer sk-admin-test-1234567890'
            if ok:
                body = b'{"object":"list","data":[],"has_more":false,"next_page":null}'
                self.send_response(200)
            else:
                body = b'{"error":{"message":"invalid admin key"}}'
                self.send_response(401)
        else:
            ok = len(parts) == 2 and parts[1] == 'models' and auth == keys.get(parts[0])
            if ok:
                body = b'{"object":"list","data":[]}'
                self.send_response(200)
            else:
                body = b'{"error":{"message":"invalid api key"}}'
                self.send_response(401)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        self.wfile.write(body)
HTTPServer(('127.0.0.1', port), H).serve_forever()
'@
$mockProc = Start-Process -FilePath 'python' -ArgumentList @('-u', $mockScript, [string]$port) -PassThru -WindowStyle Hidden
try {
    $ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        try {
            $client = New-Object System.Net.Sockets.TcpClient
            $iar = $client.BeginConnect('127.0.0.1', $port, $null, $null)
            if ($iar.AsyncWaitHandle.WaitOne(200)) { $client.EndConnect($iar); $ready = $true; $client.Close(); break }
            $client.Close()
        } catch { }
        Start-Sleep -Milliseconds 150
    }
    Assert-True $ready 'mock provider API started'
    $mockBase = "http://127.0.0.1:$port"

    # 4a. All three providers + Strata integration.
    $pp = Join-Path $Base 'provider-profile'
    $ppApp = Join-Path $Base 'provider-app'
    $null = New-FakeApp $ppApp
    $ppDb = New-CredDb $pp
    Invoke-Sql $ppDb "INSERT INTO credential (id,integration_id,label,value,connector_id,method_id,active,time_created,time_updated) VALUES ('old-ds','deepseek','Old DeepSeek','{""type"":""key"",""key"":""old-ds-key""}',NULL,NULL,1,1,1);"
    Invoke-Sql $ppDb "INSERT INTO credential (id,integration_id,label,value,connector_id,method_id,active,time_created,time_updated) VALUES ('old-xai','xai','Old xAI','{""type"":""key"",""key"":""old-xai-key""}',NULL,NULL,1,1,1);"
    $ppLog = Join-Path $Base 'provider-all.log'
    $adminKey = 'sk-admin-test-1234567890'
    $code = Invoke-Setup $pp $ppApp $ppLog 'config,strata' @('/mock-api=' + $mockBase, '/deepseek=sk-test-deepseek', '/xai=xai-test-xai', '/openai=sk-test-openai', '/openai-admin=' + $adminKey)
    Assert-True ($code -eq 0) "provider all exit code 0 (got $code)"
    $ppLogText = Read-Utf8 $ppLog
    Assert-True ($ppLogText -notmatch '\[!\]') 'provider all has no warnings'
    Assert-True ($ppLogText.Contains('HTTP 200')) 'provider API validation logged HTTP 200'
    Assert-True (-not $ppLogText.Contains($adminKey) -and -not $ppLogText.Contains('sk-test-deepseek')) 'provider keys and Admin key are not written to installer log'
    $adminKeyPath = Join-Path $pp '.config\opencode\secrets\openai-admin-key'
    Assert-File $adminKeyPath 'OpenAI Admin API key file saved'
    Assert-True ((Read-Utf8 $adminKeyPath) -eq $adminKey) 'OpenAI Admin API key file contains the entered key'
    Assert-True ($ppLogText.Contains('OpenAI Admin API') -and $ppLogText.Contains('openai-admin-key')) 'OpenAI Admin API key save logged without value'
    Assert-True (-not ((Read-Utf8 (Join-Path $pp '.config\opencode\opencode.json')).Contains($adminKey))) 'OpenAI Admin key is not stored in opencode.json'
    $rows = @(Get-CredRows $ppDb)
    Assert-True ($rows.Count -eq 5) 'provider all: 2 old rows kept + 3 new credentials'
    foreach ($spec in @(@('deepseek', 'sk-test-deepseek'), @('xai', 'xai-test-xai'), @('openai', 'sk-test-openai'))) {
        $id = $spec[0]; $key = $spec[1]
        $active = @($rows | Where-Object { $_.integration_id -eq $id -and $_.active -eq 1 })
        Assert-True ($active.Count -eq 1) ("provider " + $id + ": exactly one active credential")
        Assert-True ($active[0].id.StartsWith('cred_') -and $active[0].id.Length -eq 31) ("provider " + $id + ": credential id format")
        $val = $active[0].value | ConvertFrom-Json
        Assert-True ($val.type -eq 'key' -and $val.key -eq $key) ("provider " + $id + ": stored key matches verified key")
    }
    $oldDs = @($rows | Where-Object { $_.id -eq 'old-ds' })[0]
    $oldXai = @($rows | Where-Object { $_.id -eq 'old-xai' })[0]
    Assert-True ($oldDs.active -eq 0 -and $oldXai.active -eq 0) 'old active credentials deactivated'

    $cfg = (Read-Utf8 (Join-Path $pp '.config\opencode\opencode.json')) | ConvertFrom-Json
    Assert-True ($cfg.provider.deepseek.options.apiKey -eq 'sk-test-deepseek') 'deepseek key saved in opencode.json'
    Assert-True ($cfg.provider.xai.options.apiKey -eq 'xai-test-xai') 'xai key saved in opencode.json'
    Assert-True ($cfg.provider.openai.options.apiKey -eq 'sk-test-openai') 'openai key saved in opencode.json'
    Assert-True ($cfg.model -eq 'deepseek/deepseek-flash') 'optimized main model = deepseek-flash'
    Assert-True ($cfg.small_model -match '^strata/.+') 'optimized small model = local Strata model'
    $ppStrataRef = $cfg.small_model
    $ppStrataModel = $ppStrataRef.Substring('strata/'.Length)
    Assert-True ($cfg.providers.strata.models.PSObject.Properties.Name -contains $ppStrataModel) 'optimized Strata provider contains small_model'
    Assert-True (-not ($cfg.providers.PSObject.Properties.Name -contains 'ollama')) 'optimized config has no Ollama provider'
    Assert-True ($cfg.agents.normal.model -eq 'deepseek/deepseek-flash#high') 'optimized normal agent = 1214 high'
    Assert-True ($cfg.agents.reviewer.model -eq 'deepseek/deepseek-flash#high') 'optimized reviewer = 1214 high'
    Assert-True ($cfg.agents.architect.model -eq 'deepseek/deepseek-flash#max' -and $cfg.agents.security.model -eq 'deepseek/deepseek-flash#max') 'optimized architect/security = 1214 max'
    Assert-True ($cfg.agents.build.model -eq 'deepseek/deepseek-flash#high' -and $cfg.agents.plan.model -eq 'deepseek/deepseek-flash#high' -and $cfg.agents.general.model -eq 'deepseek/deepseek-flash#high') 'optimized build/plan/general = 1214 high'
    Assert-True ($cfg.agents.chat.model -eq $ppStrataRef -and $cfg.agents.explore.model -eq $ppStrataRef) 'optimized chat/explore = Strata local'
    foreach ($n in @('control', 'tester', 'researcher')) { Assert-True ($cfg.agents.$n.model -eq $ppStrataRef) ("optimized agent " + $n + " = Strata local") }
    foreach ($n in @('docs', 'compaction', 'summary')) { Assert-True ($cfg.agents.$n.model -eq $ppStrataRef) ("optimized agent " + $n + " = Strata local") }
    Assert-True ($cfg.agents.local.model -eq $ppStrataRef -and $cfg.agents.free.model -eq $ppStrataRef -and $cfg.agents.worker.model -eq $ppStrataRef) 'optimized local agents use Strata'
    $pset = (Read-Utf8 (Join-Path $pp '.config\openchamber\settings.json')) | ConvertFrom-Json
    Assert-True ($pset.defaultModel -eq 'deepseek/deepseek-flash' -and $pset.chatsDefaultModel -eq 'deepseek/deepseek-flash') 'OpenChamber settings default model optimized'
    Assert-True ($pset.smallModelOverride -eq $ppStrataRef -and $pset.smallModelUseDefault -eq $false) 'OpenChamber settings small model optimized'
    Assert-True ($pset.fallbackModel -eq 'xai/grok-4.3') 'OpenChamber settings fallback = xAI Grok'
    $pprefs = (Read-Utf8 (Join-Path $pp '.config\openchamber\preferences.json')) | ConvertFrom-Json
    Assert-True ($pprefs.fields.defaultModel.value -eq 'deepseek/deepseek-flash' -and $pprefs.fields.fallbackModel.value -eq 'xai/grok-4.3' -and $pprefs.fields.smallModelOverride.value -eq $ppStrataRef) 'preferences models optimized'
    Assert-True ($pprefs.fields.lastUsedEfforts.value.'deepseek/deepseek-flash' -eq 'high') 'preferences deepseek-flash effort high'
    Assert-True (($pprefs.fields.recentEfforts.value.'deepseek/deepseek-flash' -join ',') -eq 'high,low,max,none') 'preferences deepseek-flash recent efforts include all variants'

    # 4b. OpenAI only + Strata: paid work on cheapest OpenAI model, local agents on Strata.
    $po = Join-Path $Base 'provider-openai'
    $poApp = Join-Path $Base 'provider-openai-app'
    $null = New-FakeApp $poApp
    $poDb = New-CredDb $po
    $poLog = Join-Path $Base 'provider-openai.log'
    $code = Invoke-Setup $po $poApp $poLog 'config,strata' @('/mock-api=' + $mockBase, '/openai=sk-test-openai')
    Assert-True ($code -eq 0) "provider openai exit code 0 (got $code)"
    $poRows = @(Get-CredRows $poDb)
    Assert-True ($poRows.Count -eq 1 -and $poRows[0].integration_id -eq 'openai' -and $poRows[0].active -eq 1) 'openai-only: one active openai credential'
    $ocfg = (Read-Utf8 (Join-Path $po '.config\opencode\opencode.json')) | ConvertFrom-Json
    Assert-True ($ocfg.model -eq 'openai/gpt-6-luna-flex') 'openai-only: cheapest OpenAI main model selected'
    Assert-True ($ocfg.small_model -match '^strata/.+') 'openai-only: small model stays on local Strata'
    $poStrataRef = $ocfg.small_model
    Assert-True ($ocfg.providers.strata.models.PSObject.Properties.Name -contains $poStrataRef.Substring('strata/'.Length)) 'openai-only: Strata provider configured for small model'
    Assert-True (-not ($ocfg.providers.PSObject.Properties.Name -contains 'ollama')) 'openai-only: no Ollama provider'
    Assert-True ($ocfg.agents.reviewer.model -eq 'openai/gpt-6-luna-flex' -and $ocfg.agents.architect.model -eq 'openai/gpt-6-luna-flex' -and $ocfg.agents.security.model -eq 'openai/gpt-6-luna-flex') 'openai-only: review/architect/security on cheapest OpenAI model'
    Assert-True ($ocfg.agents.normal.model -eq 'openai/gpt-6-luna-flex' -and $ocfg.agents.build.model -eq 'openai/gpt-6-luna-flex' -and $ocfg.agents.plan.model -eq 'openai/gpt-6-luna-flex') 'openai-only: normal/build/plan on cheapest OpenAI model'
    Assert-True ($ocfg.agents.chat.model -eq $poStrataRef -and $ocfg.agents.control.model -eq $poStrataRef -and $ocfg.agents.tester.model -eq $poStrataRef -and $ocfg.agents.docs.model -eq $poStrataRef) 'openai-only: small agents on Strata'
    Assert-True ($ocfg.agents.local.model -eq $poStrataRef -and $ocfg.agents.free.model -eq $poStrataRef -and $ocfg.agents.worker.model -eq $poStrataRef) 'openai-only: local agents use Strata'
    Assert-NoFile (Join-Path $po '.config\opencode\plugins\mode-switch.js') 'openai-only: mode-switch plugin not installed'
    $oset = (Read-Utf8 (Join-Path $po '.config\openchamber\settings.json')) | ConvertFrom-Json
    Assert-True ($oset.defaultModel -eq 'openai/gpt-6-luna-flex' -and $oset.smallModelOverride -eq $poStrataRef) 'openai-only: OpenChamber settings optimized'
    Assert-True (-not ($oset.PSObject.Properties.Name -contains 'fallbackModel')) 'openai-only: no fallback when single provider'
    $oprefs = (Read-Utf8 (Join-Path $po '.config\openchamber\preferences.json')) | ConvertFrom-Json
    Assert-True ($oprefs.fields.defaultModel.value -eq 'openai/gpt-6-luna-flex' -and $oprefs.fields.smallModelOverride.value -eq $poStrataRef -and -not ($oprefs.fields.PSObject.Properties.Name -contains 'fallbackModel')) 'openai-only: preferences optimized'

    # 4c. Invalid key: API returns 401, installer fails and stores nothing.
    $pb = Join-Path $Base 'provider-bad'
    $pbApp = Join-Path $Base 'provider-bad-app'
    $null = New-FakeApp $pbApp
    $pbDb = New-CredDb $pb
    $pbLog = Join-Path $Base 'provider-bad.log'
    $code = Invoke-Setup $pb $pbApp $pbLog 'config' @('/mock-api=' + $mockBase, '/deepseek=bad-key')
    Assert-True ($code -eq 1) "invalid key exit code 1 (got $code)"
    $pbLogText = Read-Utf8 $pbLog
    Assert-True ($pbLogText.Contains('HTTP 401')) 'invalid key logs HTTP 401'
    $pbRows = @(Get-CredRows $pbDb)
    Assert-True ($pbRows.Count -eq 0) 'invalid key: no credential stored'
    $bcfg = (Read-Utf8 (Join-Path $pb '.config\opencode\opencode.json')) | ConvertFrom-Json
    Assert-True ($bcfg.provider.deepseek.options.apiKey -eq '') 'invalid key: opencode.json key stays empty'

    # 4d. Admin key only: saved even when no inference provider key was entered.
    $pa = Join-Path $Base 'provider-admin-only'
    $paApp = Join-Path $Base 'provider-admin-only-app'
    $null = New-FakeApp $paApp
    $paLog = Join-Path $Base 'provider-admin-only.log'
    $code = Invoke-Setup $pa $paApp $paLog 'config' @('/mock-api=' + $mockBase, '/openai-admin=' + $adminKey)
    Assert-True ($code -eq 0) "admin-only exit code 0 (got $code)"
    $paKeyPath = Join-Path $pa '.config\opencode\secrets\openai-admin-key'
    Assert-File $paKeyPath 'admin-only: OpenAI Admin API key file saved'
    Assert-True ((Read-Utf8 $paKeyPath) -eq $adminKey) 'admin-only: key content matches'
    Assert-True (-not (Read-Utf8 $paLog).Contains($adminKey)) 'admin-only: key not written to log'
    Assert-True ((Read-Utf8 $paLog).Contains('OpenAI Admin API') -and (Read-Utf8 $paLog).Contains('HTTP 200')) 'admin-only: key validated via Admin API'

    # 4e. Invalid Admin key: API returns 401, installer fails and stores nothing.
    $pbad = Join-Path $Base 'provider-admin-bad'
    $pbadApp = Join-Path $Base 'provider-admin-bad-app'
    $null = New-FakeApp $pbadApp
    $pbadLog = Join-Path $Base 'provider-admin-bad.log'
    $code = Invoke-Setup $pbad $pbadApp $pbadLog 'config' @('/mock-api=' + $mockBase, '/openai-admin=sk-admin-bad-key')
    Assert-True ($code -eq 1) "invalid admin key exit code 1 (got $code)"
    Assert-NoFile (Join-Path $pbad '.config\opencode\secrets\openai-admin-key') 'invalid admin key: key file not saved'
    $pbadLogText = Read-Utf8 $pbadLog
    Assert-True ($pbadLogText.Contains('HTTP 401') -and -not $pbadLogText.Contains('sk-admin-bad-key')) 'invalid admin key: logs HTTP 401 without key value'
}
finally {
    if ($mockProc -and -not $mockProc.HasExited) { Stop-Process -Id $mockProc.Id -Force -ErrorAction SilentlyContinue }
}

Write-Host ("ALL TESTS PASSED: {0} assertions" -f $script:pass)
