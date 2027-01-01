# 上游高优 Bug 修复回归测试（#9657 / #6043 / #9722 / #9360 / #9716）
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File tools\tests\upstream-bugfixes.tests.ps1
$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$exePath = Join-Path $repoRoot 'Plain Craft Launcher 2\bin\PCL Harness.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "未找到编译产物：$exePath（请先运行 build.ps1）"
}

$resDir = Join-Path $repoRoot 'Plain Craft Launcher 2\Resources'
$corePath = Join-Path $repoRoot 'MeloongCore\Shared\bin\MeloongCore.dll'
$jsonPath = Join-Path $resDir 'Newtonsoft.Json.dll'
$pclcsPath = Join-Path $repoRoot 'PCLCS\bin\PCLCS.dll'
foreach ($dll in @($corePath, $jsonPath, $pclcsPath)) {
    [void][System.Reflection.Assembly]::LoadFrom($dll)
}
$asm = [System.Reflection.Assembly]::LoadFrom($exePath)
$null = [System.Reflection.Assembly]::LoadFrom($corePath).GetType('MeloongCore.Main', $true).GetMethod('Init').Invoke($null, @('PCLHarness'))
$modLaunch = $asm.GetType('PCL.ModLaunch', $true)
$modLoaders = $asm.GetType('PCL.LocalResourceLoaders', $true)
$resVerType = $asm.GetType('PCL.ResourceVersion', $true)

$resolveMethod = $modLaunch.GetMethod('ResolveOptionsFileTarget', [System.Reflection.BindingFlags]'Public,Static')
$computeLangMethod = $modLaunch.GetMethod('ComputeRequiredOptionsLang', [System.Reflection.BindingFlags]'Public,Static')
$shouldOfferMethod = $modLoaders.GetMethod('ShouldOfferModUpdate', [System.Reflection.BindingFlags]'Public,Static')

$passed = 0
$failed = 0
function Assert-True([string]$name, [bool]$cond, [string]$detail = '') {
    if ($cond) {
        $script:passed++
        Write-Host ("  PASS  " + $name) -ForegroundColor DarkGray
    } else {
        $script:failed++
        Write-Host ("  FAIL  " + $name + $(if ($detail) { " ($detail)" } else { '' })) -ForegroundColor Red
    }
}

function Invoke-Resolve([string]$dir) {
    $argsArr = [object[]]@($dir, $false)
    $target = $resolveMethod.Invoke($null, $argsArr)
    return [pscustomobject]@{ Target = $target; Redirect = [bool]$argsArr[1] }
}

function New-ResVer([string]$hash, [datetime]$releaseDate, [string[]]$fileGameVersions, [string[]]$gameVersions, [bool]$hasDownload = $true) {
    $v = [Activator]::CreateInstance($resVerType)
    $resVerType.GetField('Hash').SetValue($v, $hash)
    $resVerType.GetField('ReleaseDate').SetValue($v, $releaseDate)
    if ($null -ne $fileGameVersions) {
        $l = New-Object 'System.Collections.Generic.List[string]'
        foreach ($x in $fileGameVersions) { $l.Add($x) }
        $resVerType.GetField('FileGameVersions').SetValue($v, $l)
    } else {
        $resVerType.GetField('FileGameVersions').SetValue($v, $null)
    }
    if ($null -ne $gameVersions) {
        $l2 = New-Object 'System.Collections.Generic.List[string]'
        foreach ($x in $gameVersions) { $l2.Add($x) }
        $resVerType.GetField('GameVersions').SetValue($v, $l2)
    } else {
        $resVerType.GetField('GameVersions').SetValue($v, $null)
    }
    if ($hasDownload) {
        $resVerType.GetField('FileName').SetValue($v, 'mod.jar')
        $urls = New-Object 'System.Collections.Generic.List[string]'
        $urls.Add('https://example.invalid/mod.jar')
        $resVerType.GetField('DownloadUrls').SetValue($v, $urls)
    }
    return $v
}

$tmpRoot = Join-Path ([IO.Path]::GetTempPath()) ('pcl-upstream-bugfix-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmpRoot | Out-Null
try {
    Write-Host '[#9657] ResolveOptionsFileTarget' -ForegroundColor Cyan

    $dVanilla = Join-Path $tmpRoot 'vanilla'
    New-Item -ItemType Directory -Path $dVanilla | Out-Null
    $r = Invoke-Resolve $dVanilla
    Assert-True 'T1a vanilla returns root options.txt' ($r.Target -eq (Join-Path $dVanilla 'options.txt') -and -not $r.Redirect) "got=$($r.Target) redirect=$($r.Redirect)"

    $templates = @(
        'config\yosbr\options.txt',
        'configureddefaults\options.txt',
        'config\defaultoptions\options.txt',
        'config\defaultsettings\options.txt'
    )
    foreach ($rel in $templates) {
        $slug = ($rel -replace '[^a-zA-Z0-9]', '_')
        $d = Join-Path $tmpRoot ('tpl_' + $slug)
        $full = Join-Path $d $rel
        New-Item -ItemType Directory -Path (Split-Path $full -Parent) -Force | Out-Null
        [IO.File]::WriteAllText($full, 'lang:en_us')
        $r = Invoke-Resolve $d
        Assert-True ("T1b redirect " + $rel) ($r.Target -eq $full -and $r.Redirect) "got=$($r.Target) redirect=$($r.Redirect)"
    }

    $dDirOnly = Join-Path $tmpRoot 'defaultoptions_dir_only'
    $keyFile = Join-Path $dDirOnly 'config\defaultoptions\keybindings.txt'
    New-Item -ItemType Directory -Path (Split-Path $keyFile -Parent) -Force | Out-Null
    [IO.File]::WriteAllText($keyFile, 'key_key.jump:key.keyboard.space')
    $r = Invoke-Resolve $dDirOnly
    Assert-True 'T1c non-empty defaultoptions dir without template skips pre-create' ($null -eq $r.Target -and -not $r.Redirect) "got=$($r.Target)"

    $dBoth = Join-Path $tmpRoot 'both_root_and_template'
    $tpl = Join-Path $dBoth 'config\defaultoptions\options.txt'
    $rootOpt = Join-Path $dBoth 'options.txt'
    New-Item -ItemType Directory -Path (Split-Path $tpl -Parent) -Force | Out-Null
    [IO.File]::WriteAllText($tpl, 'lang:en_us')
    [IO.File]::WriteAllText($rootOpt, 'lang:zh_cn')
    $r = Invoke-Resolve $dBoth
    Assert-True 'T1d existing root options.txt wins over template' ($r.Target -eq $rootOpt -and -not $r.Redirect) "got=$($r.Target) redirect=$($r.Redirect)"

    Write-Host '[#9657] ComputeRequiredOptionsLang' -ForegroundColor Cyan
    Assert-True 'T2a missing file + autoChinese=false returns null' ($null -eq $computeLangMethod.Invoke($null, @('none', $false, $false, $false, $false)))
    Assert-True 'T2b missing file + autoChinese=true returns zh_cn' ($computeLangMethod.Invoke($null, @('none', $false, $true, $false, $false)) -eq 'zh_cn')
    Assert-True 'T2c missing file + autoChinese=true + legacy returns zh_CN' ($computeLangMethod.Invoke($null, @('none', $false, $true, $true, $false)) -eq 'zh_CN')
    Assert-True 'T2d existing file with saves preserves en_us' ($null -eq $computeLangMethod.Invoke($null, @('en_us', $true, $true, $false, $true)))
    Assert-True 'T2e existing file normalizes legacy zh_cn to zh_CN' ($computeLangMethod.Invoke($null, @('zh_cn', $true, $true, $true, $true)) -eq 'zh_CN')
    Assert-True 'T2f existing template with autoChinese=false + none skips write' ($null -eq $computeLangMethod.Invoke($null, @('none', $false, $false, $false, $true)))

    Write-Host '[#6043 / #9722] ShouldOfferModUpdate' -ForegroundColor Cyan
    $t0 = [datetime]'2026-12-01T12:00:00Z'
    $curOldMcNewer = New-ResVer 'aaa' $t0.AddSeconds(10) @('1.21.4') @('1.21.4')
    $candNewMcOlder = New-ResVer 'bbb' $t0 @('1.21.5') @('1.21.5')
    Assert-True 'T3a #6043 cross-MC-version update allowed even if candidate is slightly older' ([bool]$shouldOfferMethod.Invoke($null, @($curOldMcNewer, $candNewMcOlder, '1.21.5')))

    $curSameMc = New-ResVer 'aaa' $t0.AddMinutes(5) @('1.21.5') @('1.21.5')
    $candOlder = New-ResVer 'bbb' $t0 @('1.21.5') @('1.21.5')
    $candNewer = New-ResVer 'ccc' $t0.AddMinutes(10) @('1.21.5') @('1.21.5')
    Assert-True 'T3b same MC version rejects older candidate' (-not [bool]$shouldOfferMethod.Invoke($null, @($curSameMc, $candOlder, '1.21.5')))
    Assert-True 'T3c same MC version accepts newer candidate' ([bool]$shouldOfferMethod.Invoke($null, @($curSameMc, $candNewer, '1.21.5')))

    $candSameHash = New-ResVer 'AAA' $t0.AddDays(1) @('1.21.5') @('1.21.5')
    Assert-True 'T3d identical hash rejected' (-not [bool]$shouldOfferMethod.Invoke($null, @($curSameMc, $candSameHash, '1.21.5')))

    $cur1211 = New-ResVer 'aaa' $t0 @('1.21.1') @('1.21.1')
    $cand1219 = New-ResVer 'bbb' $t0.AddDays(1) @('1.21.9') @('1.21.9')
    Assert-True 'T3e #9722 candidate for wrong MC version (1.21.9 vs 1.21.1) rejected' (-not [bool]$shouldOfferMethod.Invoke($null, @($cur1211, $cand1219, '1.21.1')))

    $curCached = New-ResVer 'aaa' $t0.AddSeconds(10) $null @('1.21.4')
    Assert-True 'T3f cached ResourceVersion (GameVersions only) handles #6043' ([bool]$shouldOfferMethod.Invoke($null, @($curCached, $candNewMcOlder, '1.21.5')))

    Write-Host '[#9360 / #9716] Source contracts' -ForegroundColor Cyan
    $modPageSrc = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\Pages\PageInstance\PageInstanceMod.xaml.vb'), [Text.Encoding]::UTF8)
    Assert-True 'T4a #9360 UpdateMods isolates temp dir per batch' ($modPageSrc -match 'update-" & GetUuid\(\)' -and $modPageSrc -match 'Directory\.Delete\(TempUpdateFolder, True\)')

    $projSrc = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\Modules\Resource\ResourceProject.vb'), [Text.Encoding]::UTF8)
    Assert-True 'T4b #9716 CurseForge category 5191 maps to utility label' ($projSrc -match 'Case 5191 : Tags\.Add\("实用"\)')
} finally {
    if (Test-Path -LiteralPath $tmpRoot) { Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue }
}

Write-Host ''
Write-Host ("[upstream-bugfixes-tests] Passed: " + $passed + ", Failed: " + $failed) -ForegroundColor $(if ($failed -eq 0) { 'Green' } else { 'Red' })
if ($failed -gt 0) { exit 1 }
exit 0
