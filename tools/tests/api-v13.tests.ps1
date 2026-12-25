# Plugin API v13 regression tests (S2 Host.Instances, S3 session lifecycle, S4 page change info).
# Loads the built production assemblies under Windows PowerShell 5.1, exercises API v13 types
# and events through reflection + compiled C# handlers (zero user-data side effects), and exits 0
# only when every check passes.
# Usage: powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\tests\api-v13.tests.ps1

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
        Write-Host ('[api-v13-tests] missing required build output: ' + $requiredFile) -ForegroundColor Red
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

# Preload dependent assemblies on main thread (avoid PS scriptblock AssemblyResolve on worker threads).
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

# Compiled C# callbacks so background PCL-PluginEvents thread never touches PS runspaces.
$helperSource = @'
using System;
using System.Collections.Generic;
using System.Threading;

namespace PclApiV13Tests
{
    public sealed class EventCapture
    {
        public readonly object Sync = new object();
        public CountdownEvent LaunchedSignal = new CountdownEvent(1);
        public CountdownEvent ExitedSignal = new CountdownEvent(1);
        public CountdownEvent PageSignal = new CountdownEvent(1);

        public int LegacyLaunchedCount;
        public object LegacyLaunchedInfo;

        public int V13LaunchedCount;
        public object V13LaunchedInfo;
        public DateTime V13LaunchedTimeUtc;

        public int EnvLaunchedCount;
        public long EnvLaunchedId;
        public int EnvLaunchedArgCount;

        public int LegacyExitedCount;
        public int LegacyExitedCode = -999;

        public int V13ExitedCount;
        public int V13ExitedCode = -999;
        public long V13ExitedDurationMs = -1;
        public bool V13ExitedCrashed;
        public string V13ExitedCrashPath = null;

        public int EnvExitedCount;
        public int EnvExitedArgCount;

        public int LegacyPageCount;
        public int LegacyPage = -1;
        public int LegacySub = -999;

        public int V5PageCount;
        public string V5PageStr;
        public string V5SubStr;

        public int V13PageCount;
        public int V13Page = -1;
        public int V13Sub = -999;
        public object V13PageInfo;

        public int EnvPageCount;
        public int EnvPageArgCount;

        public void ResetLaunched(int expected)
        {
            LegacyLaunchedCount = 0; V13LaunchedCount = 0; EnvLaunchedCount = 0;
            LaunchedSignal = new CountdownEvent(expected);
        }
        public void ResetExited(int expected)
        {
            LegacyExitedCount = 0; V13ExitedCount = 0; EnvExitedCount = 0;
            ExitedSignal = new CountdownEvent(expected);
        }
        public void ResetPage(int expected)
        {
            LegacyPageCount = 0; V5PageCount = 0; V13PageCount = 0; EnvPageCount = 0;
            PageSignal = new CountdownEvent(expected);
        }

        public void OnLegacyLaunched(object info)
        {
            lock (Sync) { LegacyLaunchedCount++; LegacyLaunchedInfo = info; }
            LaunchedSignal.Signal();
        }
        public void OnV13Launched(object info, DateTime launchTimeUtc)
        {
            lock (Sync) { V13LaunchedCount++; V13LaunchedInfo = info; V13LaunchedTimeUtc = launchTimeUtc; }
            LaunchedSignal.Signal();
        }
        public void OnEnvLaunched(object env)
        {
            lock (Sync)
            {
                EnvLaunchedCount++;
                EnvLaunchedId = (long)env.GetType().GetProperty("EventId").GetValue(env, null);
                var args = (object[])env.GetType().GetProperty("Args").GetValue(env, null);
                EnvLaunchedArgCount = args == null ? 0 : args.Length;
            }
            LaunchedSignal.Signal();
        }

        public void OnLegacyExited(object info, int exitCode)
        {
            lock (Sync) { LegacyExitedCount++; LegacyExitedCode = exitCode; }
            ExitedSignal.Signal();
        }
        public void OnV13Exited(object info, int exitCode, long durationMs, bool crashed, string crashPath)
        {
            lock (Sync)
            {
                V13ExitedCount++;
                V13ExitedCode = exitCode;
                V13ExitedDurationMs = durationMs;
                V13ExitedCrashed = crashed;
                V13ExitedCrashPath = crashPath;
            }
            ExitedSignal.Signal();
        }
        public void OnEnvExited(object env)
        {
            lock (Sync)
            {
                EnvExitedCount++;
                var args = (object[])env.GetType().GetProperty("Args").GetValue(env, null);
                EnvExitedArgCount = args == null ? 0 : args.Length;
            }
            ExitedSignal.Signal();
        }

        public void OnLegacyPage(int page, int subType)
        {
            lock (Sync) { LegacyPageCount++; LegacyPage = page; LegacySub = subType; }
            PageSignal.Signal();
        }
        public void OnV5Page(string page, string subType)
        {
            lock (Sync) { V5PageCount++; V5PageStr = page; V5SubStr = subType; }
            PageSignal.Signal();
        }
        public void OnV13Page(int page, int subType, object info)
        {
            lock (Sync) { V13PageCount++; V13Page = page; V13Sub = subType; V13PageInfo = info; }
            PageSignal.Signal();
        }
        public void OnEnvPage(object env)
        {
            lock (Sync)
            {
                EnvPageCount++;
                var args = (object[])env.GetType().GetProperty("Args").GetValue(env, null);
                EnvPageArgCount = args == null ? 0 : args.Length;
            }
            PageSignal.Signal();
        }

        public static Delegate BindEnvelope(Type delegateType, EventCapture target, string methodName)
        {
            var paramType = delegateType.GetMethod("Invoke").GetParameters()[0].ParameterType;
            var param = System.Linq.Expressions.Expression.Parameter(paramType, "env");
            var call = System.Linq.Expressions.Expression.Call(
                System.Linq.Expressions.Expression.Constant(target),
                typeof(EventCapture).GetMethod(methodName),
                System.Linq.Expressions.Expression.Convert(param, typeof(object)));
            return System.Linq.Expressions.Expression.Lambda(delegateType, call, param).Compile();
        }

        public static Func<IEnumerable<KeyValuePair<string, string>>> MakeRootProvider(string name, string path)
        {
            return () => new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(name, path) };
        }

        public static Func<IEnumerable<KeyValuePair<Version, string>>> MakeJavaProvider(string[] specs)
        {
            var list = new List<KeyValuePair<Version, string>>();
            foreach (var s in specs)
            {
                var parts = s.Split('|');
                list.Add(new KeyValuePair<Version, string>(new Version(parts[0]), parts[1]));
            }
            return () => list;
        }
    }
}
'@

Add-Type -TypeDefinition $helperSource -Language CSharp

$flags = [System.Reflection.BindingFlags]'Public,NonPublic,Static,Instance'

$modPlugin = $asm.GetType('PCL.ModPlugin', $true)
$pluginEvents = $asm.GetType('PCL.ModPlugin+PluginEvents', $true)
$pluginInfoType = $asm.GetType('PCL.ModPlugin+PluginInfo', $true)
$pluginHostType = $asm.GetType('PCL.PluginHost', $true)
$pluginLaunchInfoType = $asm.GetType('PCL.ModPlugin+PluginLaunchInfo', $true)
$pluginNavItemType = $asm.GetType('PCL.ModPlugin+PluginNavItem', $true)
$pluginPageInfoType = $asm.GetType('PCL.ModPlugin+PluginPageInfo', $true)
$pluginEventHandlerDel = $asm.GetType('PCL.ModPlugin+PluginEventHandler', $true)
$instMgrType = $asm.GetType('PCL.PluginInstanceManager', $true)
$pageInfoType = $asm.GetType('PCL.PluginPageChangeInfo', $true)
$watcherType = $asm.GetType('PCL.ModWatcher+Watcher', $true)

$pluginsField = $modPlugin.GetField('Plugins', $flags)
$pluginsList = $pluginsField.GetValue($null)
$navItemsField = $modPlugin.GetField('PluginNavItems', $flags)
$navItemsList = $navItemsField.GetValue($null)

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('pcl-apiv13-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

$testPluginInfo = $null
$testNavItem = $null

function Write-Utf8NoBom([string]$Path, [string]$Text) {
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding($false)))
}

function Invoke-StaticMethod($Type, [string]$Name, [Type[]]$ParamTypes, [object[]]$CallArgs) {
    $m = $Type.GetMethod($Name, [System.Reflection.BindingFlags]'Public,NonPublic,Static', $null, $ParamTypes, $null)
    if (-not $m) { throw ('Method not found: ' + $Type.FullName + '.' + $Name) }
    return $m.Invoke($null, $CallArgs)
}

try {
    # ============================================================
    # T1: ApiVersionUi and event signatures
    # ============================================================
    $apiVer = $modPlugin.GetField('ApiVersionUi', $flags).GetRawConstantValue()
    Check 'T1a ApiVersionUi equals 13' ($apiVer -eq 13) ('got ' + $apiVer)

    $evLaunched = $pluginEvents.GetField('GameLaunched').GetRawConstantValue()
    $evExited = $pluginEvents.GetField('GameExited').GetRawConstantValue()
    $evPage = $pluginEvents.GetField('PageChanged').GetRawConstantValue()
    $getSig = $pluginEvents.GetMethod('GetSignature', $flags)

    $sigLaunched = [string]$getSig.Invoke($null, @($evLaunched))
    $sigExited = [string]$getSig.Invoke($null, @($evExited))
    $sigPage = [string]$getSig.Invoke($null, @($evPage))
    Check 'T1b GameLaunched signature' ($sigLaunched -eq '(info As PluginLaunchInfo, launchTimeUtc As DateTime)') $sigLaunched
    Check 'T1c GameExited signature' ($sigExited -eq '(info As PluginLaunchInfo, exitCode As Integer, durationMs As Long, crashed As Boolean, crashReportPath As String)') $sigExited
    Check 'T1d PageChanged signature' ($sigPage -eq '(page As Integer, subType As Integer, info As PluginPageChangeInfo)') $sigPage

    # ============================================================
    # T2: S2 Host.Instances permission + snapshot + detail
    # ============================================================
    $noPermInfo = [Activator]::CreateInstance($pluginInfoType)
    $noPermInfo.Id = 'apiv13-noperm'
    $noPermInfo.Folder = Join-Path $tempRoot 'noperm'
    $noPermHost = $pluginHostType.GetConstructor($flags, $null, @($pluginInfoType), $null).Invoke(@($noPermInfo))

    $denied = $false
    try {
        $null = $noPermHost.Instances.List()
    } catch [System.Reflection.TargetInvocationException] {
        $denied = ($_.Exception.InnerException -is [UnauthorizedAccessException])
    } catch [UnauthorizedAccessException] {
        $denied = $true
    }
    Check 'T2a Host.Instances.List requires instance.read' $denied

    # Build isolated temp .minecraft with 5 instances
    $mcDir = Join-Path $tempRoot 'mc'
    $versDir = Join-Path $mcDir 'versions'
    New-Item -ItemType Directory -Path $versDir -Force | Out-Null

    # 1) Vanilla 1.21.4 (no mods/resourcepacks/shaderpacks dirs -> must NOT be created!)
    $vVanilla = Join-Path $versDir 'Vanilla-1.21.4'
    Write-Utf8NoBom (Join-Path $vVanilla 'Vanilla-1.21.4.json') '{"id":"1.21.4","type":"release","mainClass":"net.minecraft.client.main.Main","releaseTime":"2024-12-03T10:12:57+00:00","clientVersion":"1.21.4","libraries":[]}'
    Write-Utf8NoBom (Join-Path $vVanilla 'Vanilla-1.21.4.jar') 'dummy-vanilla-jar-bytes'

    # 2) Fabric 0.16.14 + OptiFine HD_U_I9 + mods/packs/shaders + Setup.ini LastLaunchUtc
    $vFabric = Join-Path $versDir 'Fabric-1.21.4'
    Write-Utf8NoBom (Join-Path $vFabric 'Fabric-1.21.4.json') '{"id":"fabric-loader-0.16.14-1.21.4","type":"release","mainClass":"net.fabricmc.loader.impl.launch.knot.KnotClient","releaseTime":"2024-12-03T10:12:57+00:00","clientVersion":"1.21.4","libraries":[{"name":"net.fabricmc:fabric-loader:0.16.14"},{"name":"optifine:OptiFine:1.21.4_HD_U_I9"}]}'
    Write-Utf8NoBom (Join-Path $vFabric 'mods\alpha.jar') '1111111111'
    Write-Utf8NoBom (Join-Path $vFabric 'mods\beta.jar.disabled') '2222222222'
    Write-Utf8NoBom (Join-Path $vFabric 'mods\notes.txt') 'ignored'
    Write-Utf8NoBom (Join-Path $vFabric 'resourcepacks\rp1.zip') 'rp'
    New-Item -ItemType Directory -Path (Join-Path $vFabric 'resourcepacks\rp-dir') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $vFabric 'resourcepacks\.hidden') -Force | Out-Null
    Write-Utf8NoBom (Join-Path $vFabric 'shaderpacks\sh1.zip') 'sh'
    $launchIso = '2026-12-20T08:15:30.0000000Z'
    Write-Utf8NoBom (Join-Path $vFabric 'PCL\Setup.ini') ("LastLaunchUtc:" + $launchIso + "`r`nVersionArgumentIndieV2:True`r`n")

    # 3) Forge 47.2.0 + logs\latest.log fallback
    $vForge = Join-Path $versDir 'Forge-1.20.1'
    Write-Utf8NoBom (Join-Path $vForge 'Forge-1.20.1.json') '{"id":"1.20.1-forge-47.2.0","type":"release","mainClass":"cpw.mods.bootstraplauncher.BootstrapLauncher","releaseTime":"2023-06-12T13:25:51+00:00","clientVersion":"1.20.1","libraries":[{"name":"net.minecraftforge:forge:1.20.1-47.2.0"}]}'
    Write-Utf8NoBom (Join-Path $vForge 'mods\f1.jar') 'f1'
    $latestLogPath = Join-Path $vForge 'logs\latest.log'
    Write-Utf8NoBom $latestLogPath 'hello log'
    $expectedFallbackUtc = [DateTime]::new(2026, 12, 18, 12, 0, 0, [DateTimeKind]::Utc)
    [IO.File]::SetLastWriteTimeUtc($latestLogPath, $expectedFallbackUtc)

    # 4) NeoForge 21.1.72
    $vNeo = Join-Path $versDir 'NeoForge-1.21.1'
    Write-Utf8NoBom (Join-Path $vNeo 'NeoForge-1.21.1.json') '{"id":"neoforge-21.1.72","type":"release","mainClass":"cpw.mods.bootstraplauncher.BootstrapLauncher","releaseTime":"2024-08-08T12:24:45+00:00","arguments":{"game":["--fml.mcVersion","1.21.1","--fml.neoForgeVersion","21.1.72"]},"libraries":[{"name":"net.neoforged:neoforge:21.1.72"}]}'

    # 5) Quilt 0.26.4 (via org.quiltmc:quilt-loader JSON) + instance-folder Java release file
    $vQuilt = Join-Path $versDir 'Quilt-1.21.1'
    Write-Utf8NoBom (Join-Path $vQuilt 'Quilt-1.21.1.json') '{"id":"quilt-loader-0.26.4-1.21.1","type":"release","mainClass":"org.quiltmc.loader.impl.launch.knot.KnotClient","releaseTime":"2024-08-08T12:24:45+00:00","clientVersion":"1.21.1","libraries":[{"name":"org.quiltmc:quilt-loader:0.26.4"}]}'
    Write-Utf8NoBom (Join-Path $vQuilt 'PCL\Setup.ini') "VersionArgumentJavaV2:2`r`n"
    Write-Utf8NoBom (Join-Path $vQuilt 'jre\release') 'JAVA_VERSION="21.0.5"'
    New-Item -ItemType Directory -Path (Join-Path $vQuilt 'jre\bin') -Force | Out-Null

    # Configure test plugin with instance.read + events
    $testPluginInfo = [Activator]::CreateInstance($pluginInfoType)
    $testPluginInfo.Id = 'apiv13-test'
    $testPluginInfo.Name = 'ApiV13Test'
    $testPluginInfo.Folder = Join-Path $tempRoot 'plugin'
    [void]$testPluginInfo.Permissions.Add('instance.read')
    [void]$testPluginInfo.Permissions.Add('events')
    $testHost = $pluginHostType.GetConstructor($flags, $null, @($pluginInfoType), $null).Invoke(@($testPluginInfo))
    $testPluginInfo.Host = $testHost
    $testPluginInfo.Enabled = $true
    $testPluginInfo.Loaded = $true
    $pluginsList.Add($testPluginInfo)

    # Set overrides using compiled C# delegates (avoid PS IEnumerable unrolling)
    $rootProvider = [PclApiV13Tests.EventCapture]::MakeRootProvider('TestMC', $mcDir)
    $javaProvider = [PclApiV13Tests.EventCapture]::MakeJavaProvider(@('21.0.4.0|C:\FakeJava\21\bin', '17.0.12.0|C:\FakeJava\17\bin'))
    $instMgrType.GetField('FolderRootsOverride', $flags).SetValue($null, $rootProvider)
    $instMgrType.GetField('JavaCandidatesOverride', $flags).SetValue($null, $javaProvider)
    $instMgrType.GetField('SelectedInstancePathOverride', $flags).SetValue($null, $vFabric)
    $instMgrType.GetMethod('ClearSizeCache', $flags).Invoke($null, @())

    $listWithSize = $testHost.Instances.List($true)
    $listNoSize = $testHost.Instances.List($false)
    Check 'T2b List returns 5 instances' ($listWithSize.Count -eq 5) ('count=' + $listWithSize.Count)

    $byName = @{}
    foreach ($item in $listWithSize) { $byName[$item.Name] = $item }

    $fab = $byName['Fabric-1.21.4']
    $frg = $byName['Forge-1.20.1']
    $neo = $byName['NeoForge-1.21.1']
    $qlt = $byName['Quilt-1.21.1']
    $van = $byName['Vanilla-1.21.4']

    Check 'T2c Fabric MC version + loaders + OptiFine' (
        $fab -ne $null -and
        $fab.MinecraftVersion -eq '1.21.4' -and
        $fab.Loaders['fabric'] -eq '0.16.14' -and
        $fab.Loaders['optifine'] -eq 'I9' -and
        $fab.Modable -eq $true -and
        $fab.IsSelected -eq $true -and
        $fab.IsIsolated -eq $true
    ) ('mc=' + $fab.MinecraftVersion + ' fabric=' + $fab.Loaders['fabric'] + ' optifine=' + $fab.Loaders['optifine'])

    Check 'T2d Fabric counts (mods/resourcepacks/shaderpacks)' (
        $fab.ModCount -eq 2 -and
        $fab.ResourcePackCount -eq 2 -and
        $fab.ShaderPackCount -eq 1
    ) ('m=' + $fab.ModCount + ' r=' + $fab.ResourcePackCount + ' s=' + $fab.ShaderPackCount)

    Check 'T2e Fabric SizeBytes positive and IncludeSize=False gives -1' (
        $fab.SizeBytes -gt 0 -and
        (($listNoSize | Where-Object { $_.Name -eq 'Fabric-1.21.4' }).SizeBytes -eq -1)
    ) ('size=' + $fab.SizeBytes)

    Check 'T2f Fabric LastPlayedUtc parsed from Setup.ini as UTC' (
        $fab.LastPlayedUtc.Kind -eq [DateTimeKind]::Utc -and
        $fab.LastPlayedUtc.ToString('O') -eq $launchIso
    ) ('got=' + $fab.LastPlayedUtc.ToString('O') + ' kind=' + $fab.LastPlayedUtc.Kind)

    Check 'T2g Forge loader + logs/latest.log fallback LastPlayedUtc' (
        $frg -ne $null -and
        $frg.Loaders['forge'] -eq '47.2.0' -and
        $frg.LastPlayedUtc.Kind -eq [DateTimeKind]::Utc -and
        [Math]::Abs(($frg.LastPlayedUtc - $expectedFallbackUtc).TotalSeconds) -lt 2
    ) ('forge=' + $frg.Loaders['forge'] + ' last=' + $frg.LastPlayedUtc.ToString('O'))

    Check 'T2h NeoForge loader detection' (
        $neo -ne $null -and
        $neo.MinecraftVersion -eq '1.21.1' -and
        $neo.Loaders['neoforge'] -eq '21.1.72'
    ) ('mc=' + $neo.MinecraftVersion + ' neo=' + $neo.Loaders['neoforge'])

    Check 'T2i Quilt loader mapped under quilt (not fabric)' (
        $qlt -ne $null -and
        $qlt.Loaders.ContainsKey('quilt') -and
        $qlt.Loaders['quilt'] -eq '0.26.4' -and
        -not $qlt.Loaders.ContainsKey('fabric')
    ) ('keys=' + (($qlt.Loaders.Keys) -join ','))

    Check 'T2j Vanilla read-only (no dirs created, LastPlayedUtc=MinValue)' (
        $van -ne $null -and
        $van.LastPlayedUtc -eq [DateTime]::MinValue -and
        -not (Test-Path -LiteralPath (Join-Path $vVanilla 'mods')) -and
        -not (Test-Path -LiteralPath (Join-Path $vVanilla 'resourcepacks')) -and
        -not (Test-Path -LiteralPath (Join-Path $vVanilla 'shaderpacks'))
    )

    $detailFab = $testHost.Instances.Get('fabric-1.21.4')
    Check 'T2k Get(case-insensitive) returns detail with auto Java 21' (
        $detailFab -ne $null -and
        $detailFab.Name -eq 'Fabric-1.21.4' -and
        $detailFab.JavaMode -eq 'auto' -and
        $detailFab.JavaMajorVersion -eq 21 -and
        $detailFab.JavaVersion -eq '21.0.4.0'
    ) ('mode=' + $detailFab.JavaMode + ' ver=' + $detailFab.JavaVersion)

    $detailQuilt = $testHost.Instances.Get('Quilt-1.21.1')
    Check 'T2l Get Quilt resolves instance-folder Java from release file' (
        $detailQuilt -ne $null -and
        $detailQuilt.JavaMode -eq 'instance-folder' -and
        $detailQuilt.JavaMajorVersion -eq 21 -and
        $detailQuilt.JavaVersion -eq '21.0.5'
    ) ('mode=' + $detailQuilt.JavaMode + ' ver=' + $detailQuilt.JavaVersion)

    $detailCurrent = $testHost.Instances.Current()
    $detailMissing = $testHost.Instances.Get('Does-Not-Exist-999')
    Check 'T2m Current() matches selected and Get(missing) returns null' (
        $detailCurrent -ne $null -and $detailCurrent.Name -eq 'Fabric-1.21.4' -and $detailMissing -eq $null
    )

    # ============================================================
    # T3: S3 Play session lifecycle + Watcher crash report helpers
    # ============================================================
    $cap = New-Object PclApiV13Tests.EventCapture

    $delLegacyLaunched = [System.Delegate]::CreateDelegate([Action[object]], $cap, 'OnLegacyLaunched')
    $delV13Launched = [System.Delegate]::CreateDelegate([Action[object, DateTime]], $cap, 'OnV13Launched')
    $delEnvLaunched = [PclApiV13Tests.EventCapture]::BindEnvelope($pluginEventHandlerDel, $cap, 'OnEnvLaunched')

    $delLegacyExited = [System.Delegate]::CreateDelegate([Action[object, int]], $cap, 'OnLegacyExited')
    $delV13Exited = [System.Delegate]::CreateDelegate([Action[object, int, long, bool, string]], $cap, 'OnV13Exited')
    $delEnvExited = [PclApiV13Tests.EventCapture]::BindEnvelope($pluginEventHandlerDel, $cap, 'OnEnvExited')

    $testHost.Events.On($evLaunched, $delLegacyLaunched)
    $testHost.Events.On($evLaunched, $delV13Launched)
    $testHost.Events.OnEnvelope($evLaunched, $delEnvLaunched)

    $testHost.Events.On($evExited, $delLegacyExited)
    $testHost.Events.On($evExited, $delV13Exited)
    $testHost.Events.OnEnvelope($evExited, $delEnvExited)

    $cap.ResetLaunched(3)
    $launchInfo = [Activator]::CreateInstance($pluginLaunchInfoType)
    $launchInfo.InstanceName = 'Fabric-1.21.4'
    $launchInfo.InstanceFolder = $vFabric
    $launchInfo.ProcessId = 4242

    $null = Invoke-StaticMethod $modPlugin 'RaiseGameLaunched' @($pluginLaunchInfoType) @($launchInfo)
    $launchedWaitOk = $cap.LaunchedSignal.Wait(5000)

    Check 'T3a RaiseGameLaunched fills SessionId and LaunchTimeUtc (Utc)' (
        $launchedWaitOk -and
        -not [string]::IsNullOrEmpty($launchInfo.SessionId) -and
        $launchInfo.LaunchTimeUtc.Kind -eq [DateTimeKind]::Utc -and
        $cap.LegacyLaunchedCount -eq 1 -and
        $cap.V13LaunchedCount -eq 1 -and
        $cap.V13LaunchedTimeUtc -eq $launchInfo.LaunchTimeUtc -and
        $cap.EnvLaunchedCount -eq 1 -and
        $cap.EnvLaunchedArgCount -eq 2
    ) ('wait=' + $launchedWaitOk + ' sid=' + $launchInfo.SessionId + ' envArgs=' + $cap.EnvLaunchedArgCount)

    $cap.ResetExited(3)
    $fakeCrashPath = 'C:\fake\crash-reports\crash-2026.txt'
    $null = Invoke-StaticMethod $modPlugin 'RaiseGameExited' @($pluginLaunchInfoType, [int], [long], [bool], [string]) @($launchInfo, 1, 4567L, $true, $fakeCrashPath)
    $exitedWaitOk = $cap.ExitedSignal.Wait(5000)

    Check 'T3b RaiseGameExited(5-arg) delivers to legacy, v13, and envelope' (
        $exitedWaitOk -and
        $cap.LegacyExitedCount -eq 1 -and $cap.LegacyExitedCode -eq 1 -and
        $cap.V13ExitedCount -eq 1 -and $cap.V13ExitedCode -eq 1 -and
        $cap.V13ExitedDurationMs -eq 4567 -and
        $cap.V13ExitedCrashed -eq $true -and
        $cap.V13ExitedCrashPath -eq $fakeCrashPath -and
        $cap.EnvExitedCount -eq 1 -and $cap.EnvExitedArgCount -eq 5 -and
        $launchInfo.DurationMs -eq 4567 -and $launchInfo.Crashed -eq $true -and
        $launchInfo.ExitCode -eq 1 -and $launchInfo.ExitTimeUtc.Kind -eq [DateTimeKind]::Utc
    ) ('wait=' + $exitedWaitOk + ' dur=' + $cap.V13ExitedDurationMs + ' crashed=' + $cap.V13ExitedCrashed)

    $cap.ResetExited(3)
    $null = Invoke-StaticMethod $modPlugin 'RaiseGameExited' @($pluginLaunchInfoType, [int]) @($launchInfo, 0)
    $exitedLegacyWaitOk = $cap.ExitedSignal.Wait(5000)
    Check 'T3c RaiseGameExited(2-arg) overload backward compatible' (
        $exitedLegacyWaitOk -and
        $cap.LegacyExitedCount -eq 1 -and $cap.LegacyExitedCode -eq 0 -and
        $cap.V13ExitedCrashed -eq $false -and $cap.V13ExitedCrashPath -eq ''
    )

    # Watcher crash report helpers
    $crashRoot = Join-Path $tempRoot 'watcher-indie'
    $crashReportsDir = Join-Path $crashRoot 'crash-reports'
    New-Item -ItemType Directory -Path $crashReportsDir -Force | Out-Null

    [string]$line1 = 'This crash report has been saved to: ' + (Join-Path $crashReportsDir 'report-1.txt')
    [string]$line2 = 'Crash report saved to crash-reports\rel-report.txt.'
    [string]$crashRootStr = $crashRoot
    $ext1 = [string](Invoke-StaticMethod $watcherType 'TryExtractCrashReportPathFromLogLine' @([string], [string]) @($line1, $crashRootStr))
    $ext2 = [string](Invoke-StaticMethod $watcherType 'TryExtractCrashReportPathFromLogLine' @([string], [string]) @($line2, $crashRootStr))
    Check 'T3d TryExtractCrashReportPathFromLogLine handles abs and rel' (
        $ext1 -eq [IO.Path]::GetFullPath((Join-Path $crashReportsDir 'report-1.txt')) -and
        $ext2 -eq [IO.Path]::GetFullPath((Join-Path $crashRoot 'crash-reports\rel-report.txt'))
    ) ('ext1=' + $ext1 + ' ext2=' + $ext2)

    $oldReport = Join-Path $crashReportsDir 'old.txt'
    Write-Utf8NoBom $oldReport 'old crash'
    $launchAnchor = [DateTime]::UtcNow.AddSeconds(-10)
    [IO.File]::SetLastWriteTimeUtc($oldReport, $launchAnchor.AddMinutes(-30))

    $foundEmpty = [string](Invoke-StaticMethod $watcherType 'FindCrashReportPath' @([string], [string], [DateTime]) @($crashRootStr, '', $launchAnchor))
    $hsErr = Join-Path $crashRoot 'hs_err_pid1234.log'
    Write-Utf8NoBom $hsErr 'jvm crash'
    [IO.File]::SetLastWriteTimeUtc($hsErr, [DateTime]::UtcNow)
    $foundHsErr = [string](Invoke-StaticMethod $watcherType 'FindCrashReportPath' @([string], [string], [DateTime]) @($crashRootStr, '', $launchAnchor))
    $newReport = Join-Path $crashReportsDir 'new.txt'
    Write-Utf8NoBom $newReport 'fresh crash'
    [IO.File]::SetLastWriteTimeUtc($newReport, [DateTime]::UtcNow)
    $foundNew = [string](Invoke-StaticMethod $watcherType 'FindCrashReportPath' @([string], [string], [DateTime]) @($crashRootStr, '', $launchAnchor))

    Check 'T3e FindCrashReportPath ignores stale, falls back to hs_err, prefers crash-reports' (
        $foundEmpty -eq '' -and
        $foundHsErr -eq [IO.Path]::GetFullPath($hsErr) -and
        $foundNew -eq [IO.Path]::GetFullPath($newReport)
    ) ('empty=' + $foundEmpty + ' hs=' + $foundHsErr + ' new=' + $foundNew)

    # ============================================================
    # T4: S4 Structured page change info + Host.CurrentPage
    # ============================================================
    $resolvePage = $modPlugin.GetMethod('ResolvePageChangeInfo', $flags)
    $pLaunch = $resolvePage.Invoke($null, @(0, -1, ''))
    $pDlMod = $resolvePage.Invoke($null, @(1, 2, ''))
    $pDlPack = $resolvePage.Invoke($null, @(1, 3, ''))
    $pSetupUi = $resolvePage.Invoke($null, @(3, 2, ''))
    $pOtherAbout = $resolvePage.Invoke($null, @(4, 1, ''))
    $instOverride = ([string]([char]0x7248) + [char]0x672C + [char]0x8BBE + [char]0x7F6E + ' - Test')
    $pInstSetup = $resolvePage.Invoke($null, @(7, 3, $instOverride))
    $pResDetail = $resolvePage.Invoke($null, @(8, -1, 'Sodium'))
    $pUnknown = $resolvePage.Invoke($null, @(999, -1, ''))

    # Custom plugin nav item at slot 100
    $customPage = [Activator]::CreateInstance($pluginPageInfoType)
    $customPage.Id = 'stats'
    $customPage.Title = 'Stats'
    $customPage.Owner = $testPluginInfo
    $testNavItem = [Activator]::CreateInstance($pluginNavItemType)
    $testNavItem.Text = 'StatsNav'
    $testNavItem.Page = $customPage
    $testNavItem.Owner = $testPluginInfo
    $navItemsList.Add($testNavItem)
    $customIdx = 100 + ($navItemsList.Count - 1)
    $pPluginCustom = $resolvePage.Invoke($null, @($customIdx, -1, ''))

    Check 'T4a ResolvePageChangeInfo maps built-in, custom, and unknown pages' (
        $pLaunch.PageName -eq 'Launch' -and
        $pDlMod.PageName -eq 'Download/Mod' -and
        $pDlPack.PageName -eq 'Download/Pack' -and
        $pSetupUi.PageName -eq 'Setup/UI' -and
        $pOtherAbout.PageName -eq 'Other/About' -and
        $pInstSetup.PageName -eq 'InstanceSetup/Mod' -and $pInstSetup.Title -eq $instOverride -and
        $pResDetail.PageName -eq 'ResourceDetail' -and $pResDetail.Title -eq 'Sodium' -and
        $pPluginCustom.PageName -eq 'Plugin:apiv13-test/stats' -and $pPluginCustom.Title -eq 'Stats' -and
        $pUnknown.PageName -eq 'Unknown:999'
    ) ('custom=' + $pPluginCustom.PageName + ' inst=' + $pInstSetup.PageName)

    $delLegacyPage = [System.Delegate]::CreateDelegate([Action[int, int]], $cap, 'OnLegacyPage')
    $delV5Page = [System.Delegate]::CreateDelegate([Action[string, string]], $cap, 'OnV5Page')
    $delV13Page = [System.Delegate]::CreateDelegate([Action[int, int, object]], $cap, 'OnV13Page')
    $delEnvPage = [PclApiV13Tests.EventCapture]::BindEnvelope($pluginEventHandlerDel, $cap, 'OnEnvPage')

    $testHost.Events.On($evPage, $delLegacyPage)
    $testHost.Events.On($evPage, $delV5Page)
    $testHost.Events.On($evPage, $delV13Page)
    $testHost.Events.OnEnvelope($evPage, $delEnvPage)

    $cap.ResetPage(4)
    $null = Invoke-StaticMethod $modPlugin 'RaisePageChanged' @([int], [int]) @(1, 2)
    $pageWait1 = $cap.PageSignal.Wait(5000)
    Check 'T4b RaisePageChanged(1,2) delivers legacy, v5, v13, envelope + updates Host.CurrentPage' (
        $pageWait1 -and
        $cap.LegacyPageCount -eq 1 -and $cap.LegacyPage -eq 1 -and $cap.LegacySub -eq 2 -and
        $cap.V5PageCount -eq 1 -and $cap.V5PageStr -eq '1' -and $cap.V5SubStr -eq '2' -and
        $cap.V13PageCount -eq 1 -and $cap.V13PageInfo.PageName -eq 'Download/Mod' -and
        $cap.EnvPageCount -eq 1 -and $cap.EnvPageArgCount -eq 3 -and
        $testHost.CurrentPage.PageName -eq 'Download/Mod'
    ) ('wait=' + $pageWait1 + ' cur=' + $testHost.CurrentPage.PageName)

    $cap.ResetPage(4)
    $null = Invoke-StaticMethod $modPlugin 'RaisePageChanged' @([int], [int], [string]) @(7, 3, $instOverride)
    $pageWait2 = $cap.PageSignal.Wait(5000)
    Check 'T4c RaisePageChanged(7,3,title) propagates TitleOverride' (
        $pageWait2 -and
        $cap.V13PageInfo.PageName -eq 'InstanceSetup/Mod' -and
        $cap.V13PageInfo.Title -eq $instOverride -and
        $testHost.CurrentPage.Title -eq $instOverride
    )

} finally {
    # Always reset hooks and clean up temp directory
    $instMgrType.GetField('FolderRootsOverride', $flags).SetValue($null, $null)
    $instMgrType.GetField('JavaCandidatesOverride', $flags).SetValue($null, $null)
    $instMgrType.GetField('SelectedInstancePathOverride', $flags).SetValue($null, $null)
    $instMgrType.GetMethod('ClearSizeCache', $flags).Invoke($null, @())
    if ($testPluginInfo -ne $null) { try { [void]$pluginsList.Remove($testPluginInfo) } catch { } }
    if ($testNavItem -ne $null) { try { [void]$navItemsList.Remove($testNavItem) } catch { } }
    if (Test-Path -LiteralPath $tempRoot) {
        try { Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue } catch { }
    }
}

Write-Host ''
Write-Host ('[api-v13-tests] Passed: ' + $script:Passed + ', Failed: ' + $script:Failed) -ForegroundColor $(if ($script:Failed -eq 0) { 'Green' } else { 'Red' })
if ($script:Failed -gt 0) { exit 1 }
exit 0
