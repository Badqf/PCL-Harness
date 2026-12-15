<#
.SYNOPSIS
    下载引擎端到端测试：起本地测试服务器 → 在隔离目录用真实启动器加载探针插件 → 校验 report.json。

.DESCRIPTION
    A3 的自动化入口。做三件事：
      1. 用 tools\tests\download-server.ps1 在 127.0.0.1:18760 起测试服务器；
      2. 把 tools\tests\download-probe 编成 DownloadProbe.dll，连同 plugin.json 一起装进
         一个全新的隔离启动器目录（<工作目录>\PCLHarness\Plugins\download-probe），
         并用 plugins.json 预置为「已启用」；
      3. 启动真实的 PCL Harness.exe，等插件把 36 个场景跑完写进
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

# 解析测试服务器请求日志（既有格式：/path|range|status|bytes|m=METHOD，尾部可能带 abort / EX ...）。
# 只用于交叉验证 /v12 端点真的被请求过，不依赖探针实现。
function Get-ServerRequestLog {
    $list = New-Object System.Collections.Generic.List[object]
    if (-not (Test-Path -LiteralPath $serverLog)) { return $list.ToArray() }
    foreach ($line in [IO.File]::ReadAllLines($serverLog)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $parts = $line.Split('|')
        if ($parts.Length -lt 5) { continue }
        $status = -1
        $null = [int]::TryParse($parts[2], [ref]$status)
        $bytes = [long]-1
        $null = [long]::TryParse($parts[3], [ref]$bytes)
        $method = ''
        if ($parts[4] -match 'm=([A-Za-z]+)') { $method = $Matches[1].ToUpperInvariant() }
        $tail = if ($parts.Length -gt 5) { ($parts[5..($parts.Length - 1)] -join '|') } else { '' }
        $list.Add([pscustomobject]@{ Path = [string]$parts[0]; Status = [int]$status; Bytes = [long]$bytes; Method = $method; Tail = $tail })
    }
    return $list.ToArray()
}

# 内容生成公式与 README「为什么这么绕」第 7 条一致：
# byte[i] = (i * 31 + Seed(token)) & 0xFF，Seed = FNV-1a 32 位哈希的最低字节。
function Get-PatternSeed([string]$Token) {
    [uint32]$hash = 2166136261
    foreach ($b in [Text.Encoding]::UTF8.GetBytes($Token)) {
        $hash = [uint32]($hash -bxor [uint32]$b)
        $hash = [uint32](([uint64]$hash * 16777619) % 4294967296)
    }
    return [int]($hash -band 0xFF)
}

# 校验落盘文件的长度与逐字节内容（不做基线文件比对）。
function Test-PatternFile([string]$Path, [int]$Size, [string]$Token) {
    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    $fi = Get-Item -LiteralPath $Path
    if ($fi.Length -ne $Size) { return $false }
    $bytes = [IO.File]::ReadAllBytes($Path)
    $seed = Get-PatternSeed $Token
    for ($i = 0; $i -lt $bytes.Length; $i++) {
        if ($bytes[$i] -ne (($i * 31 + $seed) -band 0xFF)) { return $false }
    }
    return $true
}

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
            'modpack-inspect', 'remote-modpack', 'task-callback', 'modpack-target', 'modpack-quilt',
            'http-response', 'download-observe', 'event-order')
        # API v12：每个期望场景必须恰好出现一次，且 pass（或 ok）严格为 True——
        # 不再只检查「名字存在」（场景存在但失败时上面已记 Bad，这里再做显式判定并抓重复/缺字段）。
        foreach ($name in $expected) {
            $found = @($cases | Where-Object { $_.name -eq $name })
            if ($found.Count -eq 0) { Bad "缺少场景：$name"; continue }
            if ($found.Count -gt 1) { Bad "场景重复登记 $($found.Count) 次：$name" }
            $c = $found[0]
            $passProp = $c.PSObject.Properties['pass']
            $okProp = $c.PSObject.Properties['ok']
            $verdictProp = if ($null -ne $passProp) { $passProp } else { $okProp }
            if ($null -eq $verdictProp) {
                Bad "场景缺少通过判定字段（pass/ok）：$name"
            } elseif (-not (($verdictProp.Value -is [bool]) -and ($verdictProp.Value -eq $true))) {
                Bad "场景判定不为 True（$($verdictProp.Name)=$($verdictProp.Value)）：$name"
            }
            if ($null -ne $okProp -and -not (($okProp.Value -is [bool]) -and ($okProp.Value -eq $true))) {
                Bad "场景 ok 不为 True：$name"
            }
        }

        # 契约 §4.3–4.5 独立核对：report.json 的 pass 只是探针自述；
        # 这里再用测试服务器请求日志与落盘文件交叉验证关键路径确实被真实执行（不读探针/服务器实现）。
        Step '交叉验证 API v12 新场景'
        $log = @(Get-ServerRequestLog)
        if ($log.Count -eq 0) {
            Bad "测试服务器请求日志为空或不可读，无法交叉核对 /v12 端点：$serverLog"
        } else {
            Info "服务器请求日志共 $($log.Count) 条"

            # ---- http-response（契约 §4.3）----
            $text64Get = @($log | Where-Object { $_.Path -match '^/v12/text/[^/]+/64$' -and $_.Method -eq 'GET' -and $_.Status -eq 200 })
            if ($text64Get.Count -ge 1) { Good 'http-response：GET /v12/text/*/64 → 200（正常文本响应）' }
            else { Bad 'http-response：日志中没有成功的 GET /v12/text/*/64（正常 200 路径未真实请求）' }

            $text64Head = @($log | Where-Object { $_.Path -match '^/v12/text/[^/]+/64$' -and $_.Method -eq 'HEAD' -and $_.Status -eq 200 })
            if ($text64Head.Count -ge 1) { Good 'http-response：HEAD /v12/text/*/64 → 200（HEAD 无响应体边界）' }
            else { Bad 'http-response：日志中没有成功的 HEAD /v12/text/*/64（HEAD 边界未执行）' }

            $text32Get = @($log | Where-Object { $_.Path -match '^/v12/text/[^/]+/32$' -and $_.Method -eq 'GET' -and $_.Status -eq 200 })
            if ($text32Get.Count -ge 1) { Good 'http-response：GET /v12/text/*/32 → 200（HttpGetString 兼容回归）' }
            else { Bad 'http-response：日志中没有成功的 GET /v12/text/*/32（HttpGetString 兼容回归未执行）' }

            $echoPost = @($log | Where-Object { $_.Path -match '^/v12/echo/[^/]+$' -and $_.Method -eq 'POST' -and $_.Status -eq 200 })
            if ($echoPost.Count -ge 1) { Good 'http-response：POST /v12/echo/* → 200（自定义方法/请求头/请求体）' }
            else { Bad 'http-response：日志中没有成功的 POST /v12/echo/*（自定义方法/请求体未执行）' }

            $status404 = @($log | Where-Object { $_.Path -eq '/v12/status/404' -and $_.Status -eq 404 })
            if ($status404.Count -ge 1) { Good 'http-response：/v12/status/404 → 404（4xx 不抛异常路径）' }
            else { Bad 'http-response：日志中没有 /v12/status/404 的 404 响应（404 边界未执行）' }

            $redirSame = @($log | Where-Object { $_.Path -match '^/v12/redir-same/[^/]+$' -and $_.Status -eq 302 })
            $redirOther = @($log | Where-Object { $_.Path -match '^/v12/redir-other/[^/]+$' -and $_.Status -eq 302 })
            $echoGet = @($log | Where-Object { $_.Path -match '^/v12/echo/[^/]+$' -and $_.Method -eq 'GET' -and $_.Status -eq 200 })
            if ($redirSame.Count -ge 1) { Good 'http-response：/v12/redir-same/* → 302（同主机重定向）' }
            else { Bad 'http-response：日志中没有 /v12/redir-same/* 的 302（同主机重定向未执行）' }
            if ($redirOther.Count -ge 1) { Good 'http-response：/v12/redir-other/* → 302（跨主机重定向）' }
            else { Bad 'http-response：日志中没有 /v12/redir-other/* 的 302（跨主机重定向未执行）' }
            if ($echoGet.Count -ge 2) { Good 'http-response：两次重定向后均跟随到 /v12/echo/*（GET 200）' }
            else { Bad "http-response：重定向后的 GET /v12/echo/* 200 只有 $($echoGet.Count) 次，期望至少 2 次（同主机 + 跨主机）" }

            $loop = @($log | Where-Object { $_.Path -match '^/v12/loop/[^/]+$' })
            $loop302 = @($loop | Where-Object { $_.Status -eq 302 })
            # 契约只规定 5 跳上限与错误文案；不同实现可能是「5 次请求」或「初始请求 + 5 次跟随 = 6 次」，
            # 这里只验证确实循环了 5~6 次且全部是 302（避免过拟合实现细节造成误报）。
            if ($loop.Count -ge 5 -and $loop.Count -le 6 -and $loop302.Count -eq $loop.Count) { Good "http-response：/v12/loop/* 请求 $($loop.Count) 次均为 302（到达 5 跳上限）" }
            else { Bad "http-response：/v12/loop/* 请求 $($loop.Count) 次（其中 302 为 $($loop302.Count) 次），期望 5~6 次且全为 302" }

            $bigbody = @($log | Where-Object { $_.Path -eq '/v12/bigbody/8388609' })
            if ($bigbody.Count -ge 1) { Good 'http-response：/v12/bigbody/8388609 已请求（8 MiB + 1 超限路径）' }
            else { Bad 'http-response：日志中没有 /v12/bigbody/8388609（8 MiB + 1 超限未真实请求）' }

            # ---- download-observe（契约 §4.4）----
            $bytes256 = @($log | Where-Object { $_.Path -match '^/v12/bytes/[^/]+/256$' -and $_.Method -eq 'GET' -and $_.Status -eq 200 })
            $bytes128 = @($log | Where-Object { $_.Path -match '^/v12/bytes/[^/]+/128$' -and $_.Method -eq 'GET' -and $_.Status -eq 200 })
            if ($bytes256.Count -ge 1) { Good 'download-observe：GET /v12/bytes/*/256 → 200（顺序下载任务源）' }
            else { Bad 'download-observe：日志中没有成功的 GET /v12/bytes/*/256（顺序下载路径未真实请求）' }
            if ($bytes128.Count -ge 1) { Good 'download-observe：GET /v12/bytes/*/128 → 200（旧路径下载源）' }
            else { Bad 'download-observe：日志中没有成功的 GET /v12/bytes/*/128（旧路径下载未真实请求）' }

            $obsDir = Join-Path $pluginDst 'data\download-observe'
            $dataOk = $false
            $dataDetail = ''
            if (Test-Path -LiteralPath $obsDir) {
                foreach ($f in @(Get-ChildItem -LiteralPath $obsDir -File -Filter '*.bin' -ErrorAction SilentlyContinue)) {
                    if ($f.Name.EndsWith('-legacy.bin', [StringComparison]::OrdinalIgnoreCase)) { continue }
                    $tok = [IO.Path]::GetFileNameWithoutExtension($f.Name)
                    if (Test-PatternFile $f.FullName 256 $tok) { $dataOk = $true; $dataDetail = $f.Name; break }
                }
            }
            if ($dataOk) { Good "download-observe：DataFolder 落盘 $dataDetail（256 字节且内容符合 Pattern，Completed）" }
            else { Bad "download-observe：$obsDir 下没有 256 字节且内容匹配 Pattern 的 .bin（Base=DataFolder 顺序下载未落盘或字节不符）" }

            $legacyDir = Join-Path $instanceDir 'download-observe'
            $legacyOk = $false
            $legacyDetail = ''
            if (Test-Path -LiteralPath $legacyDir) {
                foreach ($f in @(Get-ChildItem -LiteralPath $legacyDir -File -Filter '*-legacy.bin' -ErrorAction SilentlyContinue)) {
                    $tok = $f.Name.Substring(0, $f.Name.Length - '-legacy.bin'.Length)
                    if (Test-PatternFile $f.FullName 128 $tok) { $legacyOk = $true; $legacyDetail = $f.Name; break }
                }
            }
            if ($legacyOk) { Good "download-observe：Instance 落盘 $legacyDetail（128 字节且内容符合 Pattern，旧路径完成）" }
            else { Bad "download-observe：$legacyDir 下没有 128 字节且内容匹配 Pattern 的 *-legacy.bin（Base=Instance 旧路径下载未落盘或字节不符）" }

            # event-order（契约 §4.5）不发 HTTP 请求，事件线程名/EventId 严格递增/UTC/FIFO 由探针在场景内逐条 Check，
            # e2e 侧由上面的场景 pass/ok 判定与 report.json 记录把关。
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
