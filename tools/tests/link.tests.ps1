# Link module rewrite regression tests (endpoint/IPv6 parsing, invite/PHR1 codec,
# room store, node registry, MC LAN parser & live loopback TCP bridge, EasyTier args
# builder, CLI peer JSON parser, binary checks, and PageLinkMain public contract).
# Usage: powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\tests\link.tests.ps1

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
        Write-Host ('[link-tests] missing required build output: ' + $requiredFile) -ForegroundColor Red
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
$null = [System.Reflection.Assembly]::LoadFrom($json)
$null = [System.Reflection.Assembly]::LoadFrom($pclcs)
$asm = [System.Reflection.Assembly]::LoadFrom($exe)
$null = $coreAsm.GetType('MeloongCore.Main', $true).GetMethod('Init').Invoke($null, @('PCLHarness'))

# Compiled C# helpers for delegates and loopback echo servers (PS 5.1 thread-safe).
$helperSource = @'
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PclLinkTests
{
    public static class Probes
    {
        public static Func<string, int, int, int> MakeLatencyProbe()
        {
            return (host, port, timeoutMs) =>
            {
                if (host == "fast.example.com") return 18;
                if (host == "slow.example.com") return 92;
                if (host == "dead.example.com") return -1;
                return 45;
            };
        }

        public static Func<string, string> MakeManifestFetcher(string json)
        {
            return url => json;
        }

        public static Func<string, string> MakeThrowingFetcher()
        {
            return url => { throw new Exception("offline"); };
        }
    }

    public sealed class TagEchoServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly string _tag;
        public readonly int Port;

        public TagEchoServer(string tag)
        {
            _tag = tag;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Task.Run((Func<Task>)AcceptLoop);
        }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    var _ = Task.Run(() => HandleClient(client));
                }
                catch { break; }
            }
        }

        private async Task HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                using (var ns = client.GetStream())
                {
                    var buf = new byte[256];
                    int n = await ns.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                    if (n > 0)
                    {
                        var reply = Encoding.ASCII.GetBytes(_tag + ":" + Encoding.ASCII.GetString(buf, 0, n));
                        await ns.WriteAsync(reply, 0, reply.Length).ConfigureAwait(false);
                        await ns.FlushAsync().ConfigureAwait(false);
                    }
                }
            }
            catch { }
        }

        public static string SendAndReceive(int port, string message)
        {
            using (var client = new TcpClient())
            {
                client.Connect(IPAddress.Loopback, port);
                using (var ns = client.GetStream())
                {
                    ns.ReadTimeout = 3000;
                    var outBytes = Encoding.ASCII.GetBytes(message);
                    ns.Write(outBytes, 0, outBytes.Length);
                    ns.Flush();
                    var buf = new byte[256];
                    int n = ns.Read(buf, 0, buf.Length);
                    return Encoding.ASCII.GetString(buf, 0, n);
                }
            }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            try { _cts.Dispose(); } catch { }
        }
    }
}
'@
Add-Type -TypeDefinition $helperSource

$linkModelsType = $asm.GetType('PCL.LinkModels', $true)
$linkEndpointType = $asm.GetType('PCL.LinkEndpoint', $true)
$linkInviteType = $asm.GetType('PCL.LinkInviteCodec', $true)
$linkRoomStoreType = $asm.GetType('PCL.LinkRoomStore', $true)
$linkNodeRegType = $asm.GetType('PCL.LinkNodeRegistry', $true)
$linkMcLanType = $asm.GetType('PCL.LinkMcLanService', $true)
$linkBridgeType = $asm.GetType('PCL.LinkMcLanService+LinkMcBridge', $true)
$linkEngineType = $asm.GetType('PCL.LinkEngine', $true)
$linkSessionType = $asm.GetType('PCL.LinkSessionContext', $true)
$linkConnModeEnum = $asm.GetType('PCL.LinkModels+LinkConnectionMode', $true)
$linkDriveModeEnum = $asm.GetType('PCL.LinkModels+LinkDriveMode', $true)
$linkMemberRoleEnum = $asm.GetType('PCL.LinkModels+LinkMemberRole', $true)
$linkSavedRoomType = $asm.GetType('PCL.LinkModels+LinkSavedRoom', $true)
$linkParsedInviteType = $asm.GetType('PCL.LinkModels+LinkParsedInvite', $true)
$modUpnpType = $asm.GetType('PCL.ModUpnp', $true)
$pageLinkMainType = $asm.GetType('PCL.PageLinkMain', $true)

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('pcl-link-tests-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($tempRoot)

try {
    Write-Host '== 1. LinkEndpoint & ModUpnp.MaskIp ==' -ForegroundColor Cyan
    $tryParseEp = $linkEndpointType.GetMethod('TryParse')

    $args1 = [object[]]@('203.0.113.5:11010', '', '', 0, $false)
    $ok1 = [bool]$tryParseEp.Invoke($null, $args1)
    Check 'TryParse IPv4:port' ($ok1 -and $args1[2] -eq '203.0.113.5' -and $args1[3] -eq 11010 -and (-not $args1[4]))

    $args2 = [object[]]@('[2001:db8::1]:11010', '', '', 0, $false)
    $ok2 = [bool]$tryParseEp.Invoke($null, $args2)
    Check 'TryParse [IPv6]:port' ($ok2 -and $args2[2] -eq '2001:db8::1' -and $args2[3] -eq 11010 -and $args2[4])

    $args3 = [object[]]@('udp://[2001:db8::5]:25500', '', '', 0, $false)
    $ok3 = [bool]$tryParseEp.Invoke($null, $args3)
    Check 'TryParse udp://[IPv6]:port' ($ok3 -and $args3[1] -eq 'udp' -and $args3[2] -eq '2001:db8::5' -and $args3[3] -eq 25500 -and $args3[4])

    $argsBad = [object[]]@('203.0.113.5:99999', '', '', 0, $false)
    Check 'TryParse rejects out-of-range port' (-not [bool]$tryParseEp.Invoke($null, $argsBad))

    $argsBareV6 = [object[]]@('2001:db8::1:11010', '', '', 0, $false)
    Check 'TryParse rejects unbracketed IPv6' (-not [bool]$tryParseEp.Invoke($null, $argsBareV6))

    $fmtV6 = $linkEndpointType.GetMethod('FormatEndpoint').Invoke($null, @('2001:db8::1', 25500))
    Check 'FormatEndpoint wraps IPv6 in brackets' ($fmtV6 -eq '[2001:db8::1]:25500')

    $norm = $linkEndpointType.GetMethod('NormalizePeerUrl').Invoke($null, @('example.com:11010', 'tcp'))
    Check 'NormalizePeerUrl adds default scheme' ($norm -eq 'tcp://example.com:11010')

    $isPriv = $linkEndpointType.GetMethod('IsPrivateEndpoint')
    Check 'IsPrivateEndpoint detects IPv4 LAN/CGNAT' (([bool]$isPriv.Invoke($null, @('192.168.1.5:11010'))) -and ([bool]$isPriv.Invoke($null, @('100.64.0.1:11010'))))
    Check 'IsPrivateEndpoint detects IPv6 link-local & ULA' (([bool]$isPriv.Invoke($null, @('[fe80::1]:11010'))) -and ([bool]$isPriv.Invoke($null, @('[fd00::1]:11010'))))
    Check 'IsPrivateEndpoint allows global IPv4 & IPv6' ((-not [bool]$isPriv.Invoke($null, @('203.0.113.5:11010'))) -and (-not [bool]$isPriv.Invoke($null, @('[2001:db8::1]:11010'))))

    $maskIp = $modUpnpType.GetMethod('MaskIp')
    Check 'MaskIp masks IPv4' ($maskIp.Invoke($null, @('203.0.113.5')) -eq '203.0.*.*')
    Check 'MaskIp masks IPv6' ($maskIp.Invoke($null, @('2001:db8::1')) -eq '2001:db8:*:*')

    Write-Host '== 2. LinkInviteCodec ==' -ForegroundColor Cyan
    $eps = [string[]]@('[2001:db8::1]:11010', '203.0.113.5:11010')
    $token = $linkInviteType.GetMethod('EncodeFriendRoomToken').Invoke($null, @('WeekendSrv', 'PH-AB12CD', 'SEC987', 25500, $eps))
    Check 'EncodeFriendRoomToken uses PHR1 prefix' ($token.StartsWith('PHR1:'))

    $tryParseInv = $linkInviteType.GetMethod('TryParseInvite')
    $invArgs = [object[]]@($token, $null, '')
    $invOk = [bool]$tryParseInv.Invoke($null, $invArgs)
    $parsedInv = $invArgs[1]
    Check 'TryParseInvite round-trips PHR1 token' ($invOk -and $parsedInv.IsFriendRoomToken -and $parsedInv.RoomName -eq 'WeekendSrv' -and $parsedInv.NetworkName -eq 'PH-AB12CD' -and $parsedInv.NetworkSecret -eq 'SEC987' -and $parsedInv.BridgePort -eq 25500 -and $parsedInv.DirectEndpoints.Count -eq 2)

    $legacyInvArgs = [object[]]@('[2001:db8::1]:11010,203.0.113.5:11010|P63DD-ABCDE-12345-02000', $null, '')
    $legacyOk = [bool]$tryParseInv.Invoke($null, $legacyInvArgs)
    Check 'TryParseInvite parses legacy direct invite with IPv6' ($legacyOk -and $legacyInvArgs[1].DirectEndpoints.Count -eq 2 -and $legacyInvArgs[1].DirectEndpoints[0] -eq '[2001:db8::1]:11010' -and $legacyInvArgs[1].ServerPort -eq 0x63DD)

    $hmclErr = $linkInviteType.GetMethod('ValidateFormat').Invoke($null, @('U/12345678'))
    Check 'ValidateFormat rejects HMCL code' (-not [string]::IsNullOrEmpty($hmclErr))

    $ceErr = $linkInviteType.GetMethod('ValidateFormat').Invoke($null, @('1234567890'))
    Check 'ValidateFormat rejects 10-char PCL CE code' (-not [string]::IsNullOrEmpty($ceErr))

    $acctEnumInit = $asm.GetType('PCL.LinkModels+LinkAccountKind', $true)
    $hostName = $linkInviteType.GetMethod('BuildHostName').Invoke($null, @($true, 25500, 'Steve', 'abc123', [Enum]::Parse($acctEnumInit, 'Unknown')))
    $meta4 = $linkInviteType.GetMethod('TryParseHostNameMeta', [Reflection.BindingFlags]'Public,Static', $null, @([string], [bool].MakeByRefType(), [int].MakeByRefType(), [string].MakeByRefType()), $null)
    $metaArgs = [object[]]@($hostName, $false, 0, '')
    $metaOk = [bool]$meta4.Invoke($null, $metaArgs)
    Check 'BuildHostName / TryParseHostNameMeta round-trips host & bridge port' ($metaOk -and $metaArgs[1] -and $metaArgs[2] -eq 25500 -and $metaArgs[3] -eq 'Steve')

    Write-Host '== 3. LinkRoomStore ==' -ForegroundColor Cyan
    $storePath = Join-Path $tempRoot 'LinkRooms.json'
    $storeField = $linkRoomStoreType.GetField('StorePathOverride', [Reflection.BindingFlags]'NonPublic,Public,Static')
    $storeField.SetValue($null, $storePath)

    $room = $linkRoomStoreType.GetMethod('CreateRoom').Invoke($null, @('TestRoom', $true, [Enum]::Parse($linkDriveModeEnum, 'McNoTun'), 0))
    $linkRoomStoreType.GetMethod('Upsert').Invoke($null, @($room))
    $loaded = $linkRoomStoreType.GetMethod('LoadAll').Invoke($null, @())
    Check 'LinkRoomStore Upsert & LoadAll persist room' ($loaded.Count -eq 1 -and $loaded[0].Name -eq 'TestRoom')

    $shareTok = $linkRoomStoreType.GetMethod('ExportShareToken').Invoke($null, @($loaded[0]))
    $impArgs = [object[]]@($shareTok, $null, '')
    $impOk = [bool]$linkRoomStoreType.GetMethod('TryImportShareToken').Invoke($null, $impArgs)
    Check 'LinkRoomStore ExportShareToken / TryImportShareToken round-trips' ($impOk -and $impArgs[1].NetworkName -eq $room.NetworkName -and $impArgs[1].NetworkSecret -eq $room.NetworkSecret)

    $linkRoomStoreType.GetMethod('TouchLastUsed').Invoke($null, @($room.Id))
    $touched = $linkRoomStoreType.GetMethod('LoadAll').Invoke($null, @())
    Check 'LinkRoomStore TouchLastUsed writes timestamp' (-not [string]::IsNullOrEmpty($touched[0].LastUsedUtc))

    $removed = [bool]$linkRoomStoreType.GetMethod('Remove').Invoke($null, @($room.Id))
    Check 'LinkRoomStore Remove deletes room' ($removed -and ($linkRoomStoreType.GetMethod('LoadAll').Invoke($null, @()).Count -eq 0))

    [IO.File]::WriteAllText($storePath, '{bad-json!!!', [Text.UTF8Encoding]::new($false))
    $corrupt = $linkRoomStoreType.GetMethod('LoadAll').Invoke($null, @())
    Check 'LinkRoomStore recovers gracefully from corrupt JSON' ($corrupt.Count -eq 0)

    $tryUpsert = $linkRoomStoreType.GetMethod('TryUpsert')
    $maxRooms = [int]$linkRoomStoreType.GetField('MaxSavedRooms', [Reflection.BindingFlags]'Public,Static').GetRawConstantValue()
    $mcDrive = [Enum]::Parse($linkDriveModeEnum, 'McNoTun')
    $createRoom = $linkRoomStoreType.GetMethod('CreateRoom')

    $alpha1 = $createRoom.Invoke($null, @('Alpha', $true, $mcDrive, 0))
    $u1 = [object[]]@($alpha1, '', $false)
    $okU1 = [bool]$tryUpsert.Invoke($null, $u1)
    $alpha2 = $createRoom.Invoke($null, @('Alpha', $true, $mcDrive, 0))
    $u2 = [object[]]@($alpha2, '', $false)
    $okU2 = [bool]$tryUpsert.Invoke($null, $u2)
    $alpha3 = $createRoom.Invoke($null, @('alpha (2)', $true, $mcDrive, 0))
    $u3 = [object[]]@($alpha3, '', $false)
    $okU3 = [bool]$tryUpsert.Invoke($null, $u3)
    Check 'LinkRoomStore auto-numbers duplicate room names case-insensitively' ($okU1 -and (-not $u1[2]) -and $okU2 -and $u2[2] -and $alpha2.Name -eq 'Alpha (2)' -and $okU3 -and $u3[2] -and $alpha3.Name -eq 'Alpha (3)')

    $dupCred = [Activator]::CreateInstance($linkSavedRoomType)
    $dupCred.Name = 'Alpha'
    $dupCred.NetworkName = $alpha1.NetworkName
    $dupCred.NetworkSecret = $alpha1.NetworkSecret
    $dupCred.PreferHost = $false
    $dupCred.DriveMode = $mcDrive
    $uDup = [object[]]@($dupCred, '', $false)
    $okDup = [bool]$tryUpsert.Invoke($null, $uDup)
    $afterDup = $linkRoomStoreType.GetMethod('LoadAll').Invoke($null, @())
    $reloadedAlpha1 = $afterDup | Where-Object { $_.Id -eq $alpha1.Id } | Select-Object -First 1
    Check 'LinkRoomStore updates same-credential room in place without duplicating' ($okDup -and (-not $uDup[2]) -and $afterDup.Count -eq 3 -and $reloadedAlpha1.Name -eq 'Alpha' -and (-not $reloadedAlpha1.PreferHost))

    $fillOk = $true
    for ($k = $afterDup.Count; $k -lt $maxRooms; $k++) {
        $extra = $createRoom.Invoke($null, @(('Room-' + $k), $true, $mcDrive, 0))
        $uk = [object[]]@($extra, '', $false)
        if (-not [bool]$tryUpsert.Invoke($null, $uk)) { $fillOk = $false; break }
    }
    $overflow = $createRoom.Invoke($null, @('OverflowRoom', $true, $mcDrive, 0))
    $uOver = [object[]]@($overflow, '', $false)
    $okOver = [bool]$tryUpsert.Invoke($null, $uOver)
    $uExistingAtCap = [object[]]@($dupCred, '', $false)
    $dupCred.PreferHost = $true
    $okExistingAtCap = [bool]$tryUpsert.Invoke($null, $uExistingAtCap)
    Check 'LinkRoomStore enforces MaxSavedRooms cap while still allowing updates' ($fillOk -and (-not $okOver) -and (-not [string]::IsNullOrEmpty([string]$uOver[1])) -and $okExistingAtCap -and ($linkRoomStoreType.GetMethod('LoadAll').Invoke($null, @()).Count -eq $maxRooms))

    Write-Host '== 4. LinkNodeRegistry ==' -ForegroundColor Cyan
    $cachePath = Join-Path $tempRoot 'LinkNodesCache.json'
    $linkNodeRegType.GetField('CachePathOverride', [Reflection.BindingFlags]'NonPublic,Public,Static').SetValue($null, $cachePath)
    $linkNodeRegType.GetField('TcpProbeOverride', [Reflection.BindingFlags]'NonPublic,Public,Static').SetValue($null, [PclLinkTests.Probes]::MakeLatencyProbe())

    $manifestJson = '{"schema_version":1,"easytier":{"version_code":265,"downloads":["https://example.com/et.zip","https://ghfast.top/bad.zip"]},"nodes":[{"id":"n1","name":"Slow","url":"tcp://slow.example.com:11010","relay":true,"enabled":true},{"id":"n2","name":"Dead","url":"tcp://dead.example.com:11010","relay":true,"enabled":true},{"id":"n3","name":"Off","url":"tcp://off.example.com:11010","relay":true,"enabled":false}]}'
    $linkNodeRegType.GetField('HttpFetchOverride', [Reflection.BindingFlags]'NonPublic,Public,Static').SetValue($null, [PclLinkTests.Probes]::MakeManifestFetcher($manifestJson))

    $customList = $linkNodeRegType.GetMethod('ParseCustomPeers').Invoke($null, @('fast.example.com:11010,invalid-entry'))
    Check 'ParseCustomPeers normalizes valid and drops invalid' ($customList.Count -eq 1 -and $customList[0].Url -eq 'tcp://fast.example.com:11010')

    $resolved = $linkNodeRegType.GetMethod('ResolveNodes').Invoke($null, @([Enum]::Parse($linkConnModeEnum, 'Auto'), 'fast.example.com:11010', 'https://example.com/link-nodes.json', $true, 500))
    Check 'ResolveNodes strips ghfast.top & filters disabled nodes' ($resolved.DownloadUrls.Count -eq 1 -and $resolved.EasyTierVersion -eq 265 -and $resolved.Nodes.Count -eq 3)
    Check 'ResolveNodes sorts by latency ascending (dead last)' ($resolved.Nodes[0].LatencyMs -eq 18 -and $resolved.Nodes[1].LatencyMs -eq 92 -and $resolved.Nodes[2].LatencyMs -eq -1)

    $directRes = $linkNodeRegType.GetMethod('ResolveNodes').Invoke($null, @([Enum]::Parse($linkConnModeEnum, 'DirectOnly'), 'fast.example.com:11010', 'https://example.com/link-nodes.json', $true, 500))
    Check 'ResolveNodes DirectOnly returns empty node list' ($directRes.Nodes.Count -eq 0)

    Write-Host '== 5. LinkMcLanService & Live Loopback Bridge ==' -ForegroundColor Cyan
    $payload = $linkMcLanType.GetMethod('BuildLanBroadcastPayload').Invoke($null, @('MyWorld', 54321))
    $lanArgs = [object[]]@($payload, '', 0)
    $lanOk = [bool]$linkMcLanType.GetMethod('TryParseLanBroadcast').Invoke($null, $lanArgs)
    Check 'Build/TryParseLanBroadcast round-trips MOTD & port' ($lanOk -and $lanArgs[1] -eq 'MyWorld' -and $lanArgs[2] -eq 54321)

    $srvA = New-Object PclLinkTests.TagEchoServer 'A'
    $srvB = New-Object PclLinkTests.TagEchoServer 'B'
    $bridge = [Activator]::CreateInstance($linkBridgeType)
    try {
        $started = [bool]$bridge.Start(0, $srvA.Port)
        Check 'LinkMcBridge starts on ephemeral loopback port' ($started -and $bridge.ListenPort -gt 0)
        $rA = [PclLinkTests.TagEchoServer]::SendAndReceive($bridge.ListenPort, 'ping')
        $bridge.TargetPort = $srvB.Port
        $rB = [PclLinkTests.TagEchoServer]::SendAndReceive($bridge.ListenPort, 'pong')
        Check 'LinkMcBridge relays and hot-switches target port live' ($rA -eq 'A:ping' -and $rB -eq 'B:pong')
    } finally {
        $bridge.Dispose()
        $srvA.Dispose()
        $srvB.Dispose()
    }

    Write-Host '== 6. LinkEngine Args, CLI Peer Parser & Binary Check ==' -ForegroundColor Cyan
    $buildArgs = $linkEngineType.GetMethod('BuildEasyTierArguments')

    $ctxAuto = [Activator]::CreateInstance($linkSessionType)
    $ctxAuto.IsHost = $true
    $ctxAuto.ConnectionMode = [Enum]::Parse($linkConnModeEnum, 'Auto')
    $ctxAuto.DriveMode = [Enum]::Parse($linkDriveModeEnum, 'McNoTun')
    $ctxAuto.NetworkName = 'PH-TEST01'
    $ctxAuto.NetworkSecret = 'SECRET'
    $ctxAuto.RpcPort = 21000
    $ctxAuto.BridgePort = 25500
    $ctxAuto.DirectListenPort = 11010
    $ctxAuto.SelectedNodes.Add($resolved.Nodes[0])
    $autoStr = [string]$buildArgs.Invoke($null, @($ctxAuto, $false, 'abc123', 'Steve', $true, [Enum]::Parse($acctEnumInit, 'Unknown')))
    Check 'BuildEasyTierArguments Auto keeps STUN and uses unified host IP 10.114.114.1' ($autoStr.Contains('--no-tun') -and $autoStr.Contains('-i 10.114.114.1/24') -and (-not $autoStr.Contains('--stun-servers ""')) -and $autoStr.Contains('-p="tcp://fast.example.com:11010"'))

    $ctxDirect = [Activator]::CreateInstance($linkSessionType)
    $ctxDirect.IsHost = $true
    $ctxDirect.ConnectionMode = [Enum]::Parse($linkConnModeEnum, 'DirectOnly')
    $ctxDirect.DriveMode = [Enum]::Parse($linkDriveModeEnum, 'VirtualLanTun')
    $ctxDirect.NetworkName = 'PH-TEST02'
    $ctxDirect.NetworkSecret = 'SECRET'
    $ctxDirect.RpcPort = 21001
    $ctxDirect.DirectListenPort = 11011
    $directStr = [string]$buildArgs.Invoke($null, @($ctxDirect, $true, 'abc123', 'Steve', $true, [Enum]::Parse($acctEnumInit, 'Unknown')))
    Check 'BuildEasyTierArguments DirectOnly TUN enables broadcast relay & avoids duplicate IPv6 listener' ((-not $directStr.Contains('--no-tun')) -and $directStr.Contains('--enable-udp-broadcast-relay true') -and $directStr.Contains('--p2p-only true') -and $directStr.Contains('tcp://0.0.0.0:11011') -and $directStr.Contains('udp://0.0.0.0:11011') -and (-not $directStr.Contains('tcp://[::]:11011')) -and (-not $directStr.Contains('udp://[::]:11011')) -and $directStr.Contains('--latency-first'))

    # Regression test for historical Bug #2: TUN host 10.114.114.1/24 must classify as Host (not Misc/RelayNode)!
    $cliJson = '[{"hostname":"M-XYZ123-Alex","cost":"Local","ipv4":"10.114.114.12/24","lat_ms":"0","nat_type":"FullCone"},{"hostname":"H-639C-ABC123-Steve","cost":"p2p","ipv4":"10.114.114.1/24","lat_ms":"18.5","nat_type":"PortRestricted","tunnel_proto":"udp"},{"hostname":"relay-cn","cost":"relay(1)","ipv4":"","lat_ms":"64.0","nat_type":"OpenInternet"}]'
    $members = $linkEngineType.GetMethod('ParseCliPeersJson').Invoke($null, @($cliJson, '10.114.114.1'))
    $selfM = $members | Where-Object { $_.Role -eq [Enum]::Parse($linkMemberRoleEnum, 'Self') } | Select-Object -First 1
    $hostM = $members | Where-Object { $_.Role -eq [Enum]::Parse($linkMemberRoleEnum, 'Host') } | Select-Object -First 1
    $relayM = $members | Where-Object { $_.Role -eq [Enum]::Parse($linkMemberRoleEnum, 'RelayNode') } | Select-Object -First 1
    Check 'ParseCliPeersJson classifies TUN Host (10.114.114.1/24), Self, and RelayNode' (($null -ne $selfM) -and ($null -ne $hostM) -and $hostM.DisplayName -eq 'Steve' -and $hostM.BridgePort -eq 0x639C -and $hostM.VirtualIpv4 -eq '10.114.114.1' -and ($null -ne $relayM) -and $relayM.IsRelay)

    # Regression test for historical Bug #7: Packet.dll must NOT be required
    [string]$coreDir = Join-Path $tempRoot 'core-bin'
    [void][IO.Directory]::CreateDirectory($coreDir)
    $coreName = [string][char]0x8054 + [char]0x673A + [char]0x6A21 + [char]0x5757 + '.exe'
    $cliName = [string][char]0x8054 + [char]0x673A + [char]0x6A21 + [char]0x5757 + ' CLI.exe'
    [IO.File]::WriteAllText((Join-Path $coreDir $coreName), 'x')
    [IO.File]::WriteAllText((Join-Path $coreDir $cliName), 'x')
    $hasNoTun = [bool]$linkEngineType.GetMethod('HasRequiredBinaries').Invoke($null, @($coreDir, $false))
    $hasTunMissing = [bool]$linkEngineType.GetMethod('HasRequiredBinaries').Invoke($null, @($coreDir, $true))
    [IO.File]::WriteAllText((Join-Path $coreDir 'wintun.dll'), 'x')
    $hasTunReady = [bool]$linkEngineType.GetMethod('HasRequiredBinaries').Invoke($null, @($coreDir, $true))
    Check 'HasRequiredBinaries skips Packet.dll and checks wintun.dll only for TUN' ($hasNoTun -and (-not $hasTunMissing) -and $hasTunReady)

    Write-Host '== 7. Default Relay Manifest, ForceRelay & Log Redaction ==' -ForegroundColor Cyan
    [string]$siteManifestPath = Join-Path $repo 'site\link-nodes.json'
    $siteManifestRaw = [IO.File]::ReadAllText($siteManifestPath, [Text.Encoding]::UTF8)
    $siteParsed = $linkNodeRegType.GetMethod('ParseRemoteManifestJson').Invoke($null, @($siteManifestRaw))
    Check 'site/link-nodes.json parses cleanly with HideAddress=True' ($siteParsed.Nodes.Count -ge 1 -and $siteParsed.Nodes[0].HideAddress -and $siteParsed.Nodes[0].AllowRelay)

    $linkNodeRegType.GetField('HttpFetchOverride', [Reflection.BindingFlags]'NonPublic,Public,Static').SetValue($null, [PclLinkTests.Probes]::MakeThrowingFetcher())
    $linkNodeRegType.GetField('EnableBuiltinFallback', [Reflection.BindingFlags]'NonPublic,Public,Static').SetValue($null, $true)
    $emptyCachePath = Join-Path $tempRoot 'empty-cache.json'
    $linkNodeRegType.GetField('CachePathOverride', [Reflection.BindingFlags]'NonPublic,Public,Static').SetValue($null, $emptyCachePath)
    $relayRes = $linkNodeRegType.GetMethod('ResolveNodes').Invoke($null, @([Enum]::Parse($linkConnModeEnum, 'ForceRelay'), '', '', $true, 500))
    Check 'ForceRelay falls back to builtin hidden node when remote unavailable' ($relayRes.Nodes.Count -eq 1 -and $relayRes.Nodes[0].HideAddress)

    $ctxRelay = [Activator]::CreateInstance($linkSessionType)
    $ctxRelay.IsHost = $false
    $ctxRelay.ConnectionMode = [Enum]::Parse($linkConnModeEnum, 'ForceRelay')
    $ctxRelay.DriveMode = [Enum]::Parse($linkDriveModeEnum, 'McNoTun')
    $ctxRelay.NetworkName = 'PH-RELAY1'
    $ctxRelay.NetworkSecret = 'SECRET'
    $ctxRelay.RpcPort = 21002
    $ctxRelay.ClientPort = 28000
    $ctxRelay.BridgePort = 25500
    $ctxRelay.DirectListenPort = 11012
    $ctxRelay.DirectPeerEndpoints.Add('203.0.113.5:11010')
    $ctxRelay.SelectedNodes.Add($relayRes.Nodes[0])
    $relayStr = [string]$buildArgs.Invoke($null, @($ctxRelay, $false, 'abc123', 'Alex', $true, [Enum]::Parse($acctEnumInit, 'Unknown')))
    Check 'BuildEasyTierArguments ForceRelay disables P2P, uses loopback listener, and omits direct peers' ($relayStr.Contains('--disable-p2p') -and $relayStr.Contains('tcp://127.0.0.1:11012') -and (-not $relayStr.Contains('[::]:11012')) -and (-not $relayStr.Contains('203.0.113.5')))

    $hiddenUrls = [string[]]@($relayRes.Nodes[0].Url)
    $hiddenHost = ([Uri]$relayRes.Nodes[0].Url).Host
    $redacted = [string]$linkEngineType.GetMethod('RedactArgumentsForLog').Invoke($null, @($relayStr, $hiddenUrls))
    Check 'RedactArgumentsForLog removes hidden relay address' ((-not $redacted.Contains($hiddenHost)) -and (-not $redacted.Contains($relayRes.Nodes[0].Url)))

    $tomlLine = 'uri = "tcp://' + $hiddenHost + ':11010" dst=tcp://' + $hiddenHost + ':11010'
    $redactedToml = [string]$linkEngineType.GetMethod('RedactArgumentsForLog').Invoke($null, @($tomlLine, $hiddenUrls))
    Check 'RedactArgumentsForLog removes relay IP from EasyTier stdout/TOML lines' (-not $redactedToml.Contains($hiddenHost))

    $nestedEx = [Exception]::new('outer step failed', [Exception]::new('$inner user reason'))
    $extracted = [string]$linkEngineType.GetMethod('ExtractUserErrorMessage').Invoke($null, @($nestedEx))
    Check 'ExtractUserErrorMessage unwraps nested dollar-prefixed message' ($extracted -eq 'inner user reason')

    Write-Host '== 8. Account Identity, Tags & Duplicate Name Detection ==' -ForegroundColor Cyan
    $acctEnum = $asm.GetType('PCL.LinkModels+LinkAccountKind', $true)
    $loginEnum = $asm.GetType('PCL.ModLaunch+McLoginType', $true)
    $msTagName = [string]$linkInviteType.GetMethod('BuildHostName').Invoke($null, @($true, 25500, 'Steve', 'AB12CD', [Enum]::Parse($acctEnum, 'Microsoft')))
    $meta6 = $linkInviteType.GetMethod('TryParseHostNameMeta', [Reflection.BindingFlags]'Public,Static', $null, @([string], [bool].MakeByRefType(), [int].MakeByRefType(), [string].MakeByRefType(), $acctEnum.MakeByRefType(), [string].MakeByRefType()), $null)
    $mArgs = [object[]]@($msTagName, $false, 0, '', [Enum]::Parse($acctEnum, 'Unknown'), '')
    $mOk = [bool]$meta6.Invoke($null, $mArgs)
    Check 'BuildHostName/TryParseHostNameMeta round-trips Microsoft tag & DeviceId' ($mOk -and $mArgs[1] -and $mArgs[2] -eq 25500 -and $mArgs[3] -eq 'Steve' -and $mArgs[4].ToString() -eq 'Microsoft' -and $mArgs[5] -eq 'AB12CD')

    $legArgs = [object[]]@('H-639C-XYZ999-OldHost', $false, 0, '', [Enum]::Parse($acctEnum, 'Unknown'), '')
    $legOk = [bool]$meta6.Invoke($null, $legArgs)
    Check 'TryParseHostNameMeta stays backward-compatible with untagged legacy hostname' ($legOk -and $legArgs[1] -and $legArgs[3] -eq 'OldHost' -and $legArgs[4].ToString() -eq 'Unknown' -and $legArgs[5] -eq 'XYZ999')

    $resolveId = $linkEngineType.GetMethod('ResolvePlayerIdentity')
    $sepChar = [string][char]0x00A8
    $rMs = [object[]]@('', [Enum]::Parse($loginEnum, 'Ms'), 'RealSteve', ('OffOne' + $sepChar + 'OffTwo'), '', '', '', [Enum]::Parse($acctEnum, 'Unknown'))
    $null = $resolveId.Invoke($null, $rMs)
    $rOff = [object[]]@('', [Enum]::Parse($loginEnum, 'Legacy'), 'RealSteve', ('OffOne' + $sepChar + 'OffTwo'), '', '', '', [Enum]::Parse($acctEnum, 'Unknown'))
    $null = $resolveId.Invoke($null, $rOff)
    $rAuth = [object[]]@('CustomNick', [Enum]::Parse($loginEnum, 'Auth'), '', '', 'AuthAlex', '', '', [Enum]::Parse($acctEnum, 'Unknown'))
    $null = $resolveId.Invoke($null, $rAuth)
    Check 'ResolvePlayerIdentity resolves Ms/Offline/Custom+ThirdParty accurately' ($rMs[6] -eq 'RealSteve' -and $rMs[7].ToString() -eq 'Microsoft' -and $rOff[6] -eq 'OffOne' -and $rOff[7].ToString() -eq 'Offline' -and $rAuth[6] -eq 'CustomNick' -and $rAuth[7].ToString() -eq 'ThirdParty')

    $dupJson = '[{"hostname":"H-639C-111111-O-Steve","cost":"p2p","ipv4":"10.114.114.1/24","lat_ms":"20","nat_type":"FullCone"},{"hostname":"M-222222-L-steve","cost":"Local","ipv4":"10.114.114.2/24","lat_ms":"0","nat_type":"FullCone"},{"hostname":"M-333333-T-Alex","cost":"p2p","ipv4":"10.114.114.3/24","lat_ms":"30","nat_type":"FullCone"}]'
    $dupMembers = $linkEngineType.GetMethod('ParseCliPeersJson').Invoke($null, @($dupJson, '10.114.114.1'))
    $dHost = $dupMembers | Where-Object { $_.DeviceId -eq '111111' } | Select-Object -First 1
    $dSelf = $dupMembers | Where-Object { $_.DeviceId -eq '222222' } | Select-Object -First 1
    $dAlex = $dupMembers | Where-Object { $_.DeviceId -eq '333333' } | Select-Object -First 1
    Check 'ParseCliPeersJson marks case-insensitive duplicate names & account kinds' ($dHost.AccountKind.ToString() -eq 'Microsoft' -and $dHost.IsNameDuplicate -and $dSelf.AccountKind.ToString() -eq 'Offline' -and $dSelf.IsNameDuplicate -and $dAlex.AccountKind.ToString() -eq 'ThirdParty' -and (-not $dAlex.IsNameDuplicate))

    Write-Host '== 9. PageLinkMain Public Contract ==' -ForegroundColor Cyan
    $hasState = $null -ne $pageLinkMainType.GetField('LinkState', [Reflection.BindingFlags]'Public,Static')
    $hasJoin0 = $null -ne $pageLinkMainType.GetMethod('Join', [Reflection.BindingFlags]'Public,Static', $null, @(), $null)
    $hasJoin1 = $null -ne $pageLinkMainType.GetMethod('Join', [Reflection.BindingFlags]'Public,Static', $null, @([string]), $null)
    $hasVal = $null -ne $pageLinkMainType.GetMethod('ValidateCodeFormat', [Reflection.BindingFlags]'Public,Static', $null, @([string]), $null)
    $hasExit = $null -ne $pageLinkMainType.GetMethod('TryExit', [Reflection.BindingFlags]'Public,Instance', $null, @([bool], [bool]), $null)
    $hasStop = $null -ne $pageLinkMainType.GetMethod('ProcessStop', [Reflection.BindingFlags]'Public,Static')
    Check 'PageLinkMain preserves all public external hooks' ($hasState -and $hasJoin0 -and $hasJoin1 -and $hasVal -and $hasExit -and $hasStop)
}
finally {
    try { [IO.Directory]::Delete($tempRoot, $true) } catch { }
}

Write-Host ''
Write-Host ('Link tests summary: ' + $script:Passed + ' passed, ' + $script:Failed + ' failed') -ForegroundColor $(if ($script:Failed -eq 0) { 'Green' } else { 'Red' })
if ($script:Failed -ne 0) { exit 1 }
exit 0
