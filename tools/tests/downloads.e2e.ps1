<#
.SYNOPSIS
    下载引擎端到端测试：起本地测试服务器 → 在隔离目录用真实启动器加载探针插件 → 校验 report.json。

.DESCRIPTION
    A3 的自动化入口。做三件事：
      1. 用 tools\tests\download-server.ps1 在 127.0.0.1:18760 起测试服务器；
      2. 把 tools\tests\download-probe 编成 DownloadProbe.dll，连同 plugin.json 一起装进
         一个全新的隔离启动器目录（<工作目录>\PCLHarness\Plugins\download-probe），
         并用 plugins.json 预置为「已启用」；
      3. 启动真实的 PCL Harness.exe，等插件把 22 个场景跑完写进
         <工作目录>\PCLHarness\Plugins\download-probe\data\report.json，逐条判定。

    隔离目录必须放在真实磁盘上：启动器在 Application.xaml.vb 里检查
    Paths.Base 是否落在 %TEMP% 下，命中就弹「请将 PCL 从压缩包中解压后再使用！」并退出。
    所以工作目录固定在 tools\tests\.work 下，从不使用 $env:TEMP。

    还需要注意：启动器的设置存在注册表（HKCU\Software\PCLHarness），这里没法隔离，
    测试会读写用户已有的设置项。插件本身只在实例目录下写 probe\ 子目录，不动别的东西。

.PARAMETER Launcher
    被测启动器 exe，默认取仓库里构建好的 Plain Craft Launcher 2\bin\PCL Harness.exe。

.PARAMETER Port
    测试服务器端口，默认 18760。

.PARAMETER TimeoutSec
    等 report.json 的最长时间，默认 300 秒。

.PARAMETER Keep
    跑完保留工作目录（默认删除），排查失败时用。

.PARAMETER SkipBuild
    不重新编译探针插件，直接用目录里已有的 DownloadProbe.dll。

.EXAMPLE
    pwsh -NoProfile -File tools\tests\downloads.e2e.ps1

.EXAMPLE
    pwsh -NoProfile -File tools\tests\downloads.e2e.ps1 -Keep -SkipBuild
#>
[CmdletBinding()]
param(
    [string]$Launcher = '',
    [int]$Port = 18760,
    [int]$TimeoutSec = 300,
    [switch]$Keep,
    [switch]$SkipBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$here = $PSScriptRoot
$repo = Split-Path (Split-Path $here -Parent) -Parent
if (-not $Launcher) { $Launcher = Join-Path $repo 'Plain Craft Launcher 2\bin\PCL Harness.exe' }

$script:Failures = New-Object System.Collections.Generic.List[string]
$script:StartedAt = Get-Date

function Step([string]$Text) { Write-Host ''; Write-Host ('==> ' + $Text) -ForegroundColor Cyan }
function Good([string]$Text) { Write-Host ('    OK   ' + $Text) -ForegroundColor Green }
function Bad([string]$Text) { Write-Host ('    FAIL ' + $Text) -ForegroundColor Red; $script:Failures.Add($Text) }
function Info([string]$Text) { Write-Host ('         ' + $Text) -ForegroundColor DarkGray }

function Wait-Http([string]$Url, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $null = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 2
            return $true
        } catch {
            Start-Sleep -Milliseconds 200
        }
    }
    return $false
}

# 子进程（SDK 编译、测试服务器）统一用 pwsh 7：测试服务器里嵌的 C# 只在 pwsh 下语法/引用一致（Windows PowerShell 5.1 会拒绝 NetworkStream.Socket）
$shellExe = (Get-Command pwsh -ErrorAction SilentlyContinue).Source
if (-not $shellExe) { $shellExe = (Get-Process -Id $PID).Path }

if (-not (Test-Path -LiteralPath $Launcher)) { throw "找不到启动器：$Launcher" }

$workRoot = Join-Path $here '.work'
$work = Join-Path $workRoot (Get-Date -Format 'yyyyMMdd-HHmmss')
New-Item -ItemType Directory -Path $work -Force | Out-Null
if ($work.StartsWith([IO.Path]::GetTempPath(), [StringComparison]::OrdinalIgnoreCase)) {
    throw "工作目录不能放在 %TEMP% 下（启动器会拒绝运行）：$work"
}

$serverScript = Join-Path $here 'download-server.ps1'
$probeDir = Join-Path $here 'download-probe'
$launcherDst = Join-Path $work 'PCL Harness.exe'
$dataRoot = Join-Path $work 'PCLHarness'
$pluginDst = Join-Path $dataRoot 'Plugins\download-probe'
$reportPath = Join-Path $pluginDst 'data\report.json'
$serverLog = Join-Path $work 'server.log'
$launcherLog = Join-Path $dataRoot 'Log1.txt'
$serverProc = $null
$appProc = $null

try {
    Step '准备隔离目录'
    Copy-Item -LiteralPath $Launcher -Destination $launcherDst -Force
    New-Item -ItemType Directory -Path (Join-Path $dataRoot 'Plugins') -Force | Out-Null
    # 跳过首次运行向导（ModFirstRun.vb：PathMarker = PCLHarness\FirstRun.done）
    Set-Content -LiteralPath (Join-Path $dataRoot 'FirstRun.done') -Value '' -Encoding ASCII
    # 造一个最小可用的实例：下载 API 只接受「相对当前实例目录」的路径（ModPlugin.vb:6436）
    $instanceName = 'probe-1.20.1'
    $instanceDir = Join-Path $work ".minecraft\versions\$instanceName"
    New-Item -ItemType Directory -Path $instanceDir -Force | Out-Null
    $instanceJson = [ordered]@{
        id                   = $instanceName
        type                 = 'release'
        time                 = '2024-01-01T00:00:00+00:00'
        releaseTime          = '2024-01-01T00:00:00+00:00'
        mainClass            = 'net.minecraft.client.main.Main'
        minimumLauncherVersion = 21
        libraries            = @()
        arguments            = @{ game = @(); jvm = @() }
        assets               = '1.20'
        assetIndex           = @{ id = '1.20'; sha1 = ''; size = 0; totalSize = 0; url = '' }
        downloads            = @{}
        javaVersion          = @{ component = 'java-runtime-gamma'; majorVersion = 17 }
    }
    $instanceJson | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $instanceDir "$instanceName.json") -Encoding UTF8
    Info "工作目录 $work"
    Info "实例 $instanceDir（启动页会自动选它，因为 versions 下只有这一个）"
    # Base = Absolute 的可写白名单目录：plugin.json 里的 files.write 由本脚本按绝对路径重写
    # （PathMatches 会把相对模式按「启动器目录」解析，见 ModPlugin.vb:2694，测试目录不在那里）
    $absDir = Join-Path $work 'download-probe-abs'
    New-Item -ItemType Directory -Path $absDir -Force | Out-Null
    $env:PCL_PROBE_ABS_DIR = $absDir
    Info "可写白名单目录 $absDir（已通过 PCL_PROBE_ABS_DIR 传给探针）"

    # 3.10.15 的整合包可选文件识别：造两个只够识别、不需要联网的整合包
    Step '生成整合包样本'
    $packDir = Join-Path $absDir 'packs'
    New-Item -ItemType Directory -Path $packDir -Force | Out-Null
    $utf8NoBom = New-Object Text.UTF8Encoding($false)
    $rpSrc = Join-Path $packDir 'rp-src'
    New-Item -ItemType Directory -Path $rpSrc -Force | Out-Null
    $rpIndex = @'
{
  "formatVersion": 1,
  "game": "minecraft",
  "versionId": "1.0.0",
  "name": "探针 Modrinth 包",
  "files": [
    { "path": "mods/optional-a.jar", "hashes": { "sha1": "0000000000000000000000000000000000000000" }, "env": { "client": "optional" }, "downloads": [ "http://127.0.0.1/optional-a.jar" ] },
    { "path": "mods/optional-b.jar", "hashes": { "sha1": "0000000000000000000000000000000000000000" }, "env": { "client": "optional" }, "downloads": [ "http://127.0.0.1/optional-b.jar" ] },
    { "path": "mods/required.jar", "hashes": { "sha1": "0000000000000000000000000000000000000000" }, "env": { "client": "required" }, "downloads": [ "http://127.0.0.1/required.jar" ] }
  ],
  "dependencies": { "minecraft": "1.20.1", "fabric-loader": "0.15.0" }
}
'@
    [IO.File]::WriteAllText((Join-Path $rpSrc 'modrinth.index.json'), $rpIndex, $utf8NoBom)
    $rpPack = Join-Path $packDir 'probe.mrpack'
    if (Test-Path -LiteralPath $rpPack) { Remove-Item -LiteralPath $rpPack -Force }
    Compress-Archive -Path (Join-Path $rpSrc '*') -DestinationPath $rpPack -CompressionLevel Optimal

    $cfSrc = Join-Path $packDir 'cf-src'
    New-Item -ItemType Directory -Path $cfSrc -Force | Out-Null
    $cfManifest = @'
{
  "minecraft": { "version": "1.20.1", "modLoaders": [ { "id": "forge-47.2.0", "primary": true } ] },
  "manifestType": "minecraftModpack",
  "manifestVersion": 1,
  "name": "探针 CurseForge 包",
  "version": "1.0",
  "files": [
    { "projectID": 1, "fileID": 111, "required": true },
    { "projectID": 2, "fileID": 222, "required": false },
    { "projectID": 3, "fileID": 333, "required": false }
  ]
}
'@
    [IO.File]::WriteAllText((Join-Path $cfSrc 'manifest.json'), $cfManifest, $utf8NoBom)
    $cfPack = Join-Path $packDir 'probe-cf.zip'
    if (Test-Path -LiteralPath $cfPack) { Remove-Item -LiteralPath $cfPack -Force }
    Compress-Archive -Path (Join-Path $cfSrc '*') -DestinationPath $cfPack -CompressionLevel Optimal
    $quiltSrc = Join-Path $packDir 'quilt-src'
    New-Item -ItemType Directory -Path $quiltSrc -Force | Out-Null
    $quiltIndex = @'
{
  "formatVersion": 1,
  "game": "minecraft",
  "versionId": "1.0.0",
  "name": "探针 Quilt 包",
  "summary": "只用来验证 Quilt 加载器识别，不下载任何文件",
  "dependencies": { "minecraft": "1.20.1", "quilt-loader": "0.26.4" },
  "files": []
}
'@
    [IO.File]::WriteAllText((Join-Path $quiltSrc 'modrinth.index.json'), $quiltIndex, $utf8NoBom)
    $quiltPack = Join-Path $packDir 'probe-quilt.mrpack'
    if (Test-Path -LiteralPath $quiltPack) { Remove-Item -LiteralPath $quiltPack -Force }
    Compress-Archive -Path (Join-Path $quiltSrc '*') -DestinationPath $quiltPack -CompressionLevel Optimal
    $env:PCL_PROBE_MODPACK_RP = $rpPack
    $env:PCL_PROBE_MODPACK_CF = $cfPack
    $env:PCL_PROBE_MODPACK_QUILT = $quiltPack
    # 3.11：测试服务器的 /pack 路由直接把这个文件发出去，模拟「远程整合包」下载源
    $env:PCL_PROBE_PACK_RP = $rpPack
    Good "整合包样本：$rpPack、$cfPack、$quiltPack"

    Step '编译探针插件'
    if (-not $SkipBuild) {
        # 单独进程跑 SDK 编译脚本：它没按 StrictMode Latest 写，同一个进程里调用会撞属性访问
        $buildOut = & $shellExe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repo 'tools\sdk\build.ps1') `
            -Project $probeDir -Launcher (Join-Path $repo 'Plain Craft Launcher 2\bin\PCL Harness.exe') 2>&1
        $buildOut | ForEach-Object { Info ([string]$_) }
        if ($LASTEXITCODE -ne 0) { throw "编译失败（exit $LASTEXITCODE）" }
    }
    $dll = Join-Path $probeDir 'DownloadProbe.dll'
    if (-not (Test-Path -LiteralPath $dll)) { throw "没有编译产物：$dll" }
    New-Item -ItemType Directory -Path $pluginDst -Force | Out-Null
    Copy-Item -LiteralPath $dll -Destination $pluginDst -Force
    Copy-Item -LiteralPath (Join-Path $probeDir 'plugin.json') -Destination $pluginDst -Force
    # files 白名单用绝对路径：PathMatches 对相对模式按「启动器目录」解析（ModPlugin.vb:2694），
    # 而测试目录在别处，所以按本次工作目录重写，同时也验证了绝对路径白名单本身。
    $manifestPath = Join-Path $pluginDst 'plugin.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $manifest.permissions.files.read = @((Join-Path $absDir '*'))
    $manifest.permissions.files.write = @((Join-Path $absDir '*'))
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 10), (New-Object Text.UTF8Encoding($false)))
    # 启用状态：ModPlugin.vb ReadEnabled → {"enabled":["<id>"]}
    '{ "enabled": [ "download-probe" ] }' | Set-Content -LiteralPath (Join-Path $dataRoot 'Plugins\plugins.json') -Encoding UTF8
    Good "插件已装到 $pluginDst"

    Step "启动测试服务器（127.0.0.1:$Port）"
    $serverProc = Start-Process -FilePath $shellExe -PassThru -WindowStyle Hidden `
        -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $serverScript, '-Port', $Port, '-LogPath', $serverLog)
    if (-not (Wait-Http "http://127.0.0.1:$Port/_stats" 20)) { throw "测试服务器没起来，看 $serverLog" }
    Good "服务器就绪（pid $($serverProc.Id)）"

    Step '启动启动器'
    # PCL 是单实例：上一次没退干净的测试实例（都来自 .work 下）会立刻把新实例顶掉，表现为 exit=4 且没有日志
    $strays = Get-Process 'PCL Harness' -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and $_.Path.StartsWith($workRoot, [StringComparison]::OrdinalIgnoreCase)
    }
    foreach ($stray in $strays) {
        try { $stray.Kill(); $null = $stray.WaitForExit(3000) } catch { }
        Info "清掉遗留的测试实例 pid $($stray.Id)"
    }
    $appProc = Start-Process -FilePath $launcherDst -WorkingDirectory $work -PassThru
    Info "pid $($appProc.Id)，等 report.json（最多 $TimeoutSec 秒）"

    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    $report = $null
    while ((Get-Date) -lt $deadline) {
        if (Test-Path -LiteralPath $reportPath) {
            try {
                $text = Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8
                if ($text -and $text.TrimEnd().EndsWith('}')) { $report = $text | ConvertFrom-Json; break }
            } catch {
                # 还在写
            }
        }
        if ($appProc.HasExited) { break }
        Start-Sleep -Milliseconds 500
    }

    Step '判定'
    if (-not $report) {
        Bad "没有拿到 report.json（$reportPath）"
        if ($appProc.HasExited) { Bad "启动器已退出，exit=$($appProc.ExitCode)" }
        if (Test-Path -LiteralPath $launcherLog) {
            Info '启动器日志尾部：'
            Get-Content -LiteralPath $launcherLog -Tail 25 | ForEach-Object { Info $_ }
        }
    } else {
        $cases = @($report.cases)
        Info "报告来自 $($report.base)，共 $($cases.Count) 条"
        foreach ($case in $cases) {
            if ($case.pass) { Good ('{0,-24} {1}' -f $case.name, $case.detail) }
            else { Bad ('{0,-24} {1}' -f $case.name, $case.detail) }
        }
        $expected = @('instance-selected', 'single', 'alt-404', 'alt-bad-content', 'all-fail-diagnostics',
            'max-3-attempts', 'limit-boundary', 'resume-droponce', 'resume-norange-restart',
            'resume-badtotal-restart', 'cancel-running', 'cancel-queued', 'read-timeout',
            'rate-limit', 'parallel-4-vs-serial',
            'headers-auth', 'headers-batch-merge', 'headers-rejected', 'headers-download',
            'headers-download-denied', 'header-host-scope', 'http-post-body', 'http-head',
            'http-method-reject',
            'base-datafolder-ok', 'base-datafolder-escape', 'base-absolute-ok', 'base-absolute-denied',
            'modpack-inspect', 'remote-modpack', 'task-callback', 'modpack-target', 'modpack-quilt')
        foreach ($name in $expected) {
            if (-not ($cases | Where-Object { $_.name -eq $name })) { Bad "缺少场景：$name" }
        }
        try {
            $stats = Invoke-WebRequest -Uri "http://127.0.0.1:$Port/_stats" -UseBasicParsing -TimeoutSec 5
            $parsed = $stats.Content | ConvertFrom-Json
            $total = 0
            foreach ($prop in $parsed.hits.PSObject.Properties) { $total += [int]$prop.Value }
            if ($total -gt 0) { Good "服务器收到 $total 次请求" }
            else { Bad '服务器一次请求都没收到' }
        } catch {
            Bad "取 /_stats 失败：$($_.Exception.Message)"
        }
    }
} catch {
    Bad $_.Exception.Message
    if (Test-Path -LiteralPath $launcherLog) {
        Info '启动器日志尾部：'
        Get-Content -LiteralPath $launcherLog -Tail 25 | ForEach-Object { Info $_ }
    }
} finally {
    Step '收尾'
    try {
        if ($serverProc) {
            $null = Invoke-WebRequest -Uri "http://127.0.0.1:$Port/_shutdown" -UseBasicParsing -TimeoutSec 3
            Start-Sleep -Milliseconds 500
        }
    } catch {
        # 已经没了
    }
    if ($serverProc -and -not $serverProc.HasExited) { Stop-Process -Id $serverProc.Id -Force -ErrorAction SilentlyContinue }
    if ($appProc -and -not $appProc.HasExited) { Stop-Process -Id $appProc.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 300
    if (-not $Keep) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    } else {
        Info "保留工作目录：$work"
    }
    $elapsed = ((Get-Date) - $script:StartedAt).TotalSeconds
    if ($script:Failures.Count -eq 0) {
        Write-Host ''
        Write-Host ('全部通过（{0:0.0} 秒）' -f $elapsed) -ForegroundColor Green
        exit 0
    }
    Write-Host ''
    Write-Host ('失败 {0} 项（{1:0.0} 秒）：' -f $script:Failures.Count, $elapsed) -ForegroundColor Red
    $script:Failures | ForEach-Object { Write-Host ('  - ' + $_) -ForegroundColor Red }
    exit 1
}
