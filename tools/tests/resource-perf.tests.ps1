# Resource list and icon performance/correctness regression tests.
# Loads the built production assemblies, exercises hedged JSON racing, resized WebP proxy URL,
# MyImage pooled/deduped/LRU/hedged loading, and ResourceSearcher disk SWR cache against an
# in-process loopback HTTP server (zero internet dependency).
# Usage: powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\tests\resource-perf.tests.ps1

$ErrorActionPreference = 'Stop'

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$exe = Join-Path $repo 'Plain Craft Launcher 2\bin\PCL Harness.exe'
$json = Join-Path $repo 'Plain Craft Launcher 2\Resources\Newtonsoft.Json.dll'
$core = Join-Path $repo 'MeloongCore\Shared\bin\MeloongCore.dll'
$pclcs = Join-Path $repo 'PCLCS\bin\PCLCS.dll'
$resDir = Join-Path $repo 'Plain Craft Launcher 2\Resources'
$binDir = Join-Path $repo 'Plain Craft Launcher 2\bin'

foreach ($requiredFile in @($exe, $json, $core, $pclcs)) {
    if (-not (Test-Path -LiteralPath $requiredFile -PathType Leaf)) {
        Write-Host ('[resource-perf-tests] missing required build output: ' + $requiredFile) -ForegroundColor Red
        exit 1
    }
}

$script:Passed = 0
$script:Failed = 0

function Check([string]$Name, [bool]$Condition, [string]$Detail = '') {
    if ($Condition) {
        $script:Passed++
        Write-Host ('  PASS  ' + $Name) -ForegroundColor Green
    } else {
        $script:Failed++
        Write-Host ('  FAIL  ' + $Name + $(if ($Detail) { ' :: ' + $Detail } else { '' })) -ForegroundColor Red
    }
}

# In-process multi-threaded loopback HTTP server for deterministic tests.
$serverSource = @'
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace PclResourcePerfTests
{
    public sealed class RouteSpec
    {
        public int DelayMs;
        public int StatusCode = 200;
        public string ContentType = "application/json; charset=utf-8";
        public byte[] Body = new byte[0];
    }

    public sealed class LoopbackTestServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Thread _acceptThread;
        private readonly Dictionary<string, RouteSpec> _routes = new Dictionary<string, RouteSpec>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, int> _hits = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private volatile bool _stopped;

        public int Port { get; private set; }

        public LoopbackTestServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Start();
        }

        public void SetRoute(string path, int delayMs, int statusCode, string contentType, byte[] body)
        {
            lock (_routes)
            {
                _routes[path] = new RouteSpec
                {
                    DelayMs = delayMs,
                    StatusCode = statusCode,
                    ContentType = contentType,
                    Body = body ?? new byte[0]
                };
            }
        }

        public int GetHits(string path)
        {
            int count;
            return _hits.TryGetValue(path, out count) ? count : 0;
        }

        public void ResetHits()
        {
            _hits.Clear();
        }

        private void AcceptLoop()
        {
            while (!_stopped)
            {
                TcpClient client = null;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch
                {
                    if (_stopped) return;
                    continue;
                }
                ThreadPool.QueueUserWorkItem(delegate { HandleClient(client); });
            }
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                using (NetworkStream stream = client.GetStream())
                {
                    stream.ReadTimeout = 5000;
                    stream.WriteTimeout = 5000;
                    byte[] buf = new byte[4096];
                    int read = stream.Read(buf, 0, buf.Length);
                    if (read <= 0) return;
                    string req = Encoding.ASCII.GetString(buf, 0, read);
                    int lineEnd = req.IndexOf("\r\n", StringComparison.Ordinal);
                    string firstLine = lineEnd > 0 ? req.Substring(0, lineEnd) : req;
                    string[] parts = firstLine.Split(' ');
                    string path = parts.Length >= 2 ? parts[1] : "/";
                    int q = path.IndexOf('?');
                    if (q >= 0) path = path.Substring(0, q);

                    _hits.AddOrUpdate(path, 1, delegate(string k, int v) { return v + 1; });

                    RouteSpec spec;
                    lock (_routes)
                    {
                        if (!_routes.TryGetValue(path, out spec))
                        {
                            spec = new RouteSpec
                            {
                                StatusCode = 404,
                                ContentType = "text/plain",
                                Body = Encoding.UTF8.GetBytes("not found")
                            };
                        }
                    }

                    if (spec.DelayMs > 0)
                    {
                        Thread.Sleep(spec.DelayMs);
                    }

                    string reason = spec.StatusCode == 200 ? "OK" : (spec.StatusCode == 500 ? "Internal Server Error" : "Not Found");
                    string header =
                        "HTTP/1.1 " + spec.StatusCode + " " + reason + "\r\n" +
                        "Content-Type: " + spec.ContentType + "\r\n" +
                        "Content-Length: " + spec.Body.Length + "\r\n" +
                        "Cache-Control: no-store\r\n" +
                        "Connection: close\r\n\r\n";
                    byte[] headerBytes = Encoding.ASCII.GetBytes(header);
                    stream.Write(headerBytes, 0, headerBytes.Length);
                    if (spec.Body.Length > 0)
                    {
                        stream.Write(spec.Body, 0, spec.Body.Length);
                    }
                    stream.Flush();
                }
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            _stopped = true;
            try { _listener.Stop(); } catch { }
        }
    }
}
'@

Add-Type -TypeDefinition $serverSource -Language CSharp

# Preload dependent assemblies from repo dirs so background Task.Run threads never invoke a PS scriptblock resolver.
$preloadDirs = @($resDir, $binDir, (Join-Path $repo 'MeloongCore\Shared\bin'), (Join-Path $repo 'PCLCS\bin'))
$loadedNames = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($d in $preloadDirs) {
    if (-not (Test-Path -LiteralPath $d)) { continue }
    foreach ($dll in Get-ChildItem -LiteralPath $d -Filter '*.dll' -File -ErrorAction SilentlyContinue) {
        if ($dll.Name -match '^libwebp') { continue }
        $base = [IO.Path]::GetFileNameWithoutExtension($dll.Name)
        if ($loadedNames.Add($base)) {
            try { [void][System.Reflection.Assembly]::LoadFrom($dll.FullName) } catch { }
        }
    }
}

$coreAsm = [System.Reflection.Assembly]::LoadFrom($core)
$jsonAsm = [System.Reflection.Assembly]::LoadFrom($json)
$pclcsAsm = [System.Reflection.Assembly]::LoadFrom($pclcs)
$asm = [System.Reflection.Assembly]::LoadFrom($exe)
$null = $coreAsm.GetType('MeloongCore.Main', $true).GetMethod('Init').Invoke($null, @('PCLHarness'))

$flags = [System.Reflection.BindingFlags]'Public,NonPublic,Static,Instance'

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('pcl-resperf-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
$server = New-Object PclResourcePerfTests.LoopbackTestServer

try {
    # Point PathTemp at an isolated temp directory so tests never touch real user cache.
    $modBaseType = $asm.GetType('PCL.ModBase')
    $pathTempField = $modBaseType.GetField('PathTemp', $flags)
    if ($pathTempField) { $pathTempField.SetValue($null, ($tempRoot + '\')) }

    $modDlType = $asm.GetType('PCL.ModDownload')
    $myImageType = $asm.GetType('PCL.MyImage')
    $searcherType = $asm.GetType('PCL.ResourceSearcher')
    $searchResultType = $asm.GetType('PCL.ResourceSearcher+SearchResult')
    $projectType = $asm.GetType('PCL.ResourceProject')
    $resTypesEnum = $pclcsAsm.GetType('PCLCS.ResourceTypes')
    $jObjectType = $jsonAsm.GetType('Newtonsoft.Json.Linq.JObject')

    $hedgedMethod = $modDlType.GetMethod('ExecuteHedgedJsonRequest', $flags)
    $proxyMethod = $modDlType.GetMethod('DlSourceModImageProxy', $flags)
    $resetSourceMethod = $modDlType.GetMethod('ResetModSourceCache', $flags)
    $fetchImgMethod = $myImageType.GetMethod('FetchNetworkImageAsync', $flags)
    $clearImgMethod = $myImageType.GetMethod('ClearRuntimeState', $flags)
    $cacheOverrideField = $searcherType.GetField('CacheDirOverride', $flags)
    $saveCacheMethod = $searcherType.GetMethod('SaveDefaultListCache', $flags)
    $loadCacheMethod = $searcherType.GetMethod('TryLoadDefaultListCache', $flags)
    $getCachePathMethod = $searcherType.GetMethod('GetDefaultListCachePath', $flags)

    $baseUrl = 'http://127.0.0.1:' + $server.Port
    $okJsonBytes = [Text.Encoding]::UTF8.GetBytes('{"winner":"ok","items":[1,2,3]}')
    $altJsonBytes = [Text.Encoding]::UTF8.GetBytes('{"winner":"backup","items":[4,5]}')
    $htmlBytes = [Text.Encoding]::UTF8.GetBytes('<html><body>502 Bad Gateway</body></html>')
    # Valid 1x1 PNG (68 bytes)
    $tinyPngBytes = [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=')

    # ---------------- T1: Hedged JSON Racing ----------------
    $resetSourceMethod.Invoke($null, @())

    # T1a: slow primary (1500ms) + fast backup (30ms) -> backup wins fast
    $server.ResetHits()
    $server.SetRoute('/api/t1a-slow', 1500, 200, 'application/json', $okJsonBytes)
    $server.SetRoute('/api/t1a-fast', 30, 200, 'application/json', $altJsonBytes)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r1a = $hedgedMethod.Invoke($null, @(($baseUrl + '/api/t1a-slow'), ($baseUrl + '/api/t1a-fast'), 200, 4000, $null, $null, $null, [Threading.CancellationToken]::None))
    $sw.Stop()
    $t1aWinner = [string]$r1a.Item1.Item('winner')
    Check 'T1a-hedged-slow-primary-backup-wins' ($r1a.Item2 -eq $true -and $t1aWinner -eq 'backup' -and $sw.ElapsedMilliseconds -lt 1000) ('usedBackup=' + $r1a.Item2 + ' winner=' + $t1aWinner + ' ms=' + $sw.ElapsedMilliseconds)

    # T1b: primary fails immediately (500) -> backup fires immediately without waiting full 2000ms hedge delay
    $server.ResetHits()
    $server.SetRoute('/api/t1b-err', 0, 500, 'text/plain', [Text.Encoding]::UTF8.GetBytes('boom'))
    $server.SetRoute('/api/t1b-ok', 20, 200, 'application/json', $altJsonBytes)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r1b = $hedgedMethod.Invoke($null, @(($baseUrl + '/api/t1b-err'), ($baseUrl + '/api/t1b-ok'), 2000, 4000, $null, $null, $null, [Threading.CancellationToken]::None))
    $sw.Stop()
    Check 'T1b-hedged-primary-error-immediate-fallback' ($r1b.Item2 -eq $true -and $sw.ElapsedMilliseconds -lt 1200) ('usedBackup=' + $r1b.Item2 + ' ms=' + $sw.ElapsedMilliseconds)

    # T1c: primary returns HTTP 200 HTML -> rejected by RequireJson, backup wins
    $server.ResetHits()
    $server.SetRoute('/api/t1c-html', 0, 200, 'text/html', $htmlBytes)
    $server.SetRoute('/api/t1c-json', 20, 200, 'application/json', $altJsonBytes)
    $r1c = $hedgedMethod.Invoke($null, @(($baseUrl + '/api/t1c-html'), ($baseUrl + '/api/t1c-json'), 2000, 4000, $null, $null, $null, [Threading.CancellationToken]::None))
    Check 'T1c-hedged-rejects-html-200-uses-backup' ($r1c.Item2 -eq $true -and ([string]$r1c.Item1.Item('winner')) -eq 'backup') ('usedBackup=' + $r1c.Item2)

    # T1d: fast primary (20ms) finishes before hedge delay (400ms) -> backup never called
    $server.ResetHits()
    $server.SetRoute('/api/t1d-fast', 20, 200, 'application/json', $okJsonBytes)
    $server.SetRoute('/api/t1d-backup', 20, 200, 'application/json', $altJsonBytes)
    $r1d = $hedgedMethod.Invoke($null, @(($baseUrl + '/api/t1d-fast'), ($baseUrl + '/api/t1d-backup'), 400, 4000, $null, $null, $null, [Threading.CancellationToken]::None))
    Check 'T1d-hedged-fast-primary-skips-backup' ($r1d.Item2 -eq $false -and $server.GetHits('/api/t1d-backup') -eq 0) ('usedBackup=' + $r1d.Item2 + ' backupHits=' + $server.GetHits('/api/t1d-backup'))

    # ---------------- T2: Resized WebP Image Proxy URL ----------------
    $proxyUrl = [string]$proxyMethod.Invoke($null, @('https://cdn.modrinth.com/data/test/icon.png'))
    Check 'T2-image-proxy-resized-webp' ($proxyUrl.Contains('w=100') -and $proxyUrl.Contains('h=100') -and $proxyUrl.Contains('fit=cover') -and $proxyUrl.Contains('output=webp')) $proxyUrl

    # ---------------- T2b: CurseForge Backup Proxy URL & System Proxy Bypass ----------------
    $cfBackupMethod = $modDlType.GetMethod('DlSourceCurseForgeBackupGet', $flags)
    $modNetType = $asm.GetType('PCL.ModNet')
    $bypassProxyMethod = $modNetType.GetMethod('ShouldBypassSystemProxy', $flags)
    $oldCfProxyEnv = $env:PCL_CURSEFORGE_PROXY_BASE
    try {
        Remove-Item Env:\PCL_CURSEFORGE_PROXY_BASE -ErrorAction SilentlyContinue
        $cfMapped = [string]$cfBackupMethod.Invoke($null, @('https://api.curseforge.com/v1/mods/search?gameId=432&classId=17'))
        $mrUnchanged = [string]$cfBackupMethod.Invoke($null, @('https://api.modrinth.com/v2/search?limit=1'))
        $bpBackup = [bool]$bypassProxyMethod.Invoke($null, @('http://47.114.49.61:11080/curseforge/v1/mods/search?gameId=432&classId=17'))
        $bpOfficial = [bool]$bypassProxyMethod.Invoke($null, @('https://api.curseforge.com/v1/mods/search?gameId=432'))
        $bpMcim = [bool]$bypassProxyMethod.Invoke($null, @('https://mod.mcimirror.top/curseforge/v1/mods/search'))
        $env:PCL_CURSEFORGE_PROXY_BASE = 'http://127.0.0.1:9999/cf/'
        $cfCustom = [string]$cfBackupMethod.Invoke($null, @('https://api.curseforge.com/v1/mods/238222'))
        Check 'T2b-curseforge-backup-proxy-url' (
            $cfMapped -eq 'http://47.114.49.61:11080/curseforge/v1/mods/search?gameId=432&classId=17' -and
            $mrUnchanged -eq 'https://api.modrinth.com/v2/search?limit=1' -and
            $cfCustom -eq 'http://127.0.0.1:9999/cf/v1/mods/238222' -and
            $bpBackup -and (-not $bpOfficial) -and (-not $bpMcim)
        ) ('mapped=' + $cfMapped + ' mr=' + $mrUnchanged + ' custom=' + $cfCustom + ' bp=' + $bpBackup + '/' + $bpOfficial + '/' + $bpMcim)
    } finally {
        if ($null -eq $oldCfProxyEnv) {
            Remove-Item Env:\PCL_CURSEFORGE_PROXY_BASE -ErrorAction SilentlyContinue
        } else {
            $env:PCL_CURSEFORGE_PROXY_BASE = $oldCfProxyEnv
        }
    }

    # ---------------- T3: MyImage Dedup / Memory LRU / Hedged Race / SetNetworkSource ----------------
    $clearImgMethod.Invoke($null, @())
    $server.ResetHits()
    $server.SetRoute('/img/dedupe.png', 150, 200, 'image/png', $tinyPngBytes)
    $dedupeUrl = $baseUrl + '/img/dedupe.png'
    $tA = $fetchImgMethod.Invoke($null, @($dedupeUrl, $null, $true))
    $tB = $fetchImgMethod.Invoke($null, @($dedupeUrl, $null, $true))
    $tC = $fetchImgMethod.Invoke($null, @($dedupeUrl, $null, $true))
    $tD = $fetchImgMethod.Invoke($null, @($dedupeUrl, $null, $true))
    [void][Threading.Tasks.Task]::WaitAll(@($tA, $tB, $tC, $tD), 8000)
    $imgA = $tA.Result
    Check 'T3a-myimage-inflight-dedupe' ($imgA -ne $null -and $imgA.IsFrozen -and $server.GetHits('/img/dedupe.png') -eq 1) ('hits=' + $server.GetHits('/img/dedupe.png') + ' frozen=' + $(if($imgA){$imgA.IsFrozen}else{'null'}))

    # T3b: Delete disk cache files; memory LRU must still serve with 0 extra HTTP hits
    $imgCacheDir = Join-Path $tempRoot 'MyImage'
    if (Test-Path $imgCacheDir) { Remove-Item $imgCacheDir -Recurse -Force }
    $tLru = $fetchImgMethod.Invoke($null, @($dedupeUrl, $null, $true))
    $imgLru = $tLru.GetAwaiter().GetResult()
    Check 'T3b-myimage-memory-lru-zero-http' ($imgLru -ne $null -and $server.GetHits('/img/dedupe.png') -eq 1) ('hits=' + $server.GetHits('/img/dedupe.png'))

    # T3c: Hedged image race rejects HTML 200 on primary and decodes backup PNG
    $clearImgMethod.Invoke($null, @())
    $server.ResetHits()
    $server.SetRoute('/img/broken.png', 10, 200, 'text/html', $htmlBytes)
    $server.SetRoute('/img/good.png', 20, 200, 'image/png', $tinyPngBytes)
    $tRace = $fetchImgMethod.Invoke($null, @(($baseUrl + '/img/broken.png'), ($baseUrl + '/img/good.png'), $true))
    $imgRace = $tRace.GetAwaiter().GetResult()
    Check 'T3c-myimage-hedged-race-rejects-html' ($imgRace -ne $null -and $imgRace.IsFrozen -and $server.GetHits('/img/good.png') -eq 1) ('goodHits=' + $server.GetHits('/img/good.png'))

    # T3d: SetNetworkSource sets FallbackSource atomically before Source
    $setNetMethod = $myImageType.GetMethod('SetNetworkSource', $flags)
    $myImgInst = [System.Runtime.Serialization.FormatterServices]::GetUninitializedObject($myImageType)
    $null = $setNetMethod.Invoke($myImgInst, @('https://cdn.modrinth.com/a.png', 'https://wsrv.nl/?test=1', 'pack://application:,,,/images/Icons/NoIcon.png'))
    Check 'T3d-myimage-setnetworksource-sets-both' (($myImgInst.Source -eq 'https://cdn.modrinth.com/a.png') -and ($myImgInst.FallbackSource -eq 'https://wsrv.nl/?test=1')) ('src=' + $myImgInst.Source + ' fb=' + $myImgInst.FallbackSource)

    # ---------------- T4: ResourceSearcher Disk SWR Cache & CancelPending ----------------
    $cacheDir = Join-Path $tempRoot 'ResourceListCache\'
    $cacheOverrideField.SetValue($null, $cacheDir)
    $modEnumVal = [Enum]::Parse($resTypesEnum, 'Mod')

    # Construct a minimal cached-format ResourceProject via JSON
    $projJsonText = '{"Platform":2,"Types":1,"Slug":"sodium","Id":"AANobbMI","RawName":"Sodium","Description":"Fast renderer","Website":"https://modrinth.com/mod/sodium","LastUpdate":"2026-12-01T00:00:00Z","DownloadCount":50000000,"ModLoaders":4,"Tags":["\u6027\u80fd\u4f18\u5316"],"LogoUrl":"https://cdn.modrinth.com/data/AANobbMI/icon.png","Drops":[211,210]}'
    $parseMethod = $jObjectType.GetMethod('Parse', [Type[]]@([string]))
    $projJObj = $parseMethod.Invoke($null, @($projJsonText))
    $projCtor = $projectType.GetConstructor(@($jObjectType))
    $projObj = $projCtor.Invoke([object[]]@(,$projJObj))

    $srcResult = [Activator]::CreateInstance($searchResultType)
    $srcResult.Results.Add($projObj)
    $srcResult.CurseForgeOffset = 40
    $srcResult.CurseForgeTotal = 1000
    $srcResult.ModrinthOffset = 40
    $srcResult.ModrinthTotal = 2000
    $saveCacheMethod.Invoke($null, @($modEnumVal, $srcResult))

    $dstResult = [Activator]::CreateInstance($searchResultType)
    $loadArgs = [object[]]@($modEnumVal, $dstResult, $false)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $loaded = [bool]$loadCacheMethod.Invoke($null, $loadArgs)
    $sw.Stop()
    $isStale = [bool]$loadArgs[2]
    Check 'T4a-disk-cache-roundtrip' ($loaded -and (-not $isStale) -and $dstResult.Results.Count -eq 1 -and $dstResult.ModrinthTotal -eq 2000 -and $dstResult.CurseForgeOffset -eq 40 -and $sw.ElapsedMilliseconds -lt 200) ('loaded=' + $loaded + ' stale=' + $isStale + ' count=' + $dstResult.Results.Count + ' ms=' + $sw.ElapsedMilliseconds)

    # T4b: Corrupt cache file is deleted and returns False
    $cacheFile = [string]$getCachePathMethod.Invoke($null, @($modEnumVal))
    [IO.File]::WriteAllText($cacheFile, '{corrupt json', (New-Object Text.UTF8Encoding($false)))
    $dstBad = [Activator]::CreateInstance($searchResultType)
    $badArgs = [object[]]@($modEnumVal, $dstBad, $false)
    $badLoaded = [bool]$loadCacheMethod.Invoke($null, $badArgs)
    Check 'T4b-corrupt-disk-cache-auto-cleaned' ((-not $badLoaded) -and (-not (Test-Path -LiteralPath $cacheFile))) ('loaded=' + $badLoaded + ' exists=' + (Test-Path -LiteralPath $cacheFile))

    # T4c: CancelPending safely cancels CTS and clears PendingPlatform
    $cts = New-Object System.Threading.CancellationTokenSource
    $pendingField = $searcherType.GetNestedType('SearchResult', $flags).GetField('PendingCancel', $flags)
    $pendingField.SetValue($srcResult, $cts)
    $srcResult.PendingPlatform = [Enum]::Parse($pclcsAsm.GetType('PCLCS.ResourcePlatforms'), 'CurseForge')
    $srcResult.CancelPending()
    Check 'T4c-cancel-pending-safe' ($cts.IsCancellationRequested -and ($null -eq $srcResult.PendingPlatform)) ('canceled=' + $cts.IsCancellationRequested)
    $cts.Dispose()

    # T4d: Instance-filtered default cache key & ProjectModLoaders roundtrip isolated from unfiltered cache
    $buildKeyMethod = $searcherType.GetMethod('BuildDefaultListCacheKey', $flags)
    $saveFilteredMethod = $searcherType.GetMethod('SaveDefaultListCacheForFilter', $flags)
    $loadFilteredMethod = $searcherType.GetMethod('TryLoadDefaultListCacheForFilter', $flags)
    $modLoadersEnum = $pclcsAsm.GetType('PCLCS.ModLoaders')
    $fabricVal = [Enum]::Parse($modLoadersEnum, 'Fabric')
    $noneLoaderVal = [Enum]::Parse($modLoadersEnum, 'None')
    $rawKey = [string]$buildKeyMethod.Invoke($null, @($modEnumVal, [string[]]@(), $noneLoaderVal))
    $filteredKey = [string]$buildKeyMethod.Invoke($null, @($modEnumVal, [string[]]@('26.3'), $fabricVal))
    $srcFiltered = [Activator]::CreateInstance($searchResultType)
    $srcFiltered.Results.Add($projObj)
    $srcFiltered.ProjectModLoaders['AANobbMI'] = $fabricVal
    $srcFiltered.CurseForgeTotal = 321
    $srcFiltered.ModrinthTotal = 654
    $saveFilteredMethod.Invoke($null, @($modEnumVal, [string[]]@('26.3'), $fabricVal, $srcFiltered))
    $dstFiltered = [Activator]::CreateInstance($searchResultType)
    $fltArgs = [object[]]@($modEnumVal, [string[]]@('26.3'), $fabricVal, $dstFiltered, $false)
    $fltLoaded = [bool]$loadFilteredMethod.Invoke($null, $fltArgs)
    $unfltCheck = [Activator]::CreateInstance($searchResultType)
    $unfltArgs = [object[]]@($modEnumVal, $unfltCheck, $false)
    $unfltLoaded = [bool]$loadCacheMethod.Invoke($null, $unfltArgs)
    Check 'T4d-instance-filtered-disk-cache-key-and-loaders' (
        ($rawKey -ne $filteredKey) -and
        $fltLoaded -and
        ($dstFiltered.Results.Count -eq 1) -and
        ($dstFiltered.ProjectModLoaders['AANobbMI'] -eq $fabricVal) -and
        (-not $unfltLoaded)
    ) ('rawKey=' + $rawKey + ' fltKey=' + $filteredKey + ' loaded=' + $fltLoaded + ' unfltLoaded=' + $unfltLoaded)

    # T4e: PageResource no longer blocks rendering on WaitForMods and restores PreloadIfNeeded for instance targets
    $pageResSrc = [IO.File]::ReadAllText((Join-Path $repo 'Plain Craft Launcher 2\Pages\PageDownload\Resource\PageResource.xaml.vb'), [Text.Encoding]::UTF8)
    Check 'T4e-mod-page-nonblocking-and-preload' (
        ($pageResSrc -notmatch 'AddHandler Loader\.PreviewFinish, AddressOf WaitForMods') -and
        ($pageResSrc -notmatch 'Private Sub WaitForMods') -and
        ($pageResSrc -match 'Public Sub PreloadIfNeeded\(\)[\s\S]{0,600}ApplyTarget\(McInstanceSelected\)')
    ) 'PageResource.xaml.vb check failed'

} finally {
    $server.Dispose()
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ('[resource-perf-tests] Passed: ' + $script:Passed + ', Failed: ' + $script:Failed) -ForegroundColor $(if ($script:Failed -eq 0) { 'Green' } else { 'Red' })
if ($script:Failed -gt 0) { exit 1 }
exit 0
