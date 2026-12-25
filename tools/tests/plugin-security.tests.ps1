# F-03 plugin security boundary regression tests.
# Loads the built production assemblies, exercises the contract-listed members through
# reflection against real code, and exits 0 only when every check passes.
# Usage: powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\tests\plugin-security.tests.ps1

$ErrorActionPreference = 'Stop'

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$exe = Join-Path $repo 'Plain Craft Launcher 2\bin\PCL Harness.exe'
$json = Join-Path $repo 'Plain Craft Launcher 2\Resources\Newtonsoft.Json.dll'
$core = Join-Path $repo 'MeloongCore\Shared\bin\MeloongCore.dll'

$missingFiles = @()
foreach ($requiredFile in @($exe, $json, $core)) {
    if (-not (Test-Path -LiteralPath $requiredFile -PathType Leaf)) { $missingFiles += $requiredFile }
}
if ($missingFiles.Count -gt 0) {
    foreach ($missingFile in $missingFiles) {
        Write-Host ('[plugin-security-tests] missing required build output: ' + $missingFile) -ForegroundColor Red
    }
    Write-Host '[plugin-security-tests] FAILED (required build outputs are missing)' -ForegroundColor Red
    exit 1
}

$script:Passed = 0
$script:Failed = 0

# Loopback-only HTTP responder for the redirect checks. It listens on 127.0.0.1 with
# port 0 (ephemeral), serves a small fixed route table, sends Connection: close and
# Content-Length on every response, and is stopped/disposed in the script finally block.
$serverSource = @'
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace PclPluginSecurityTests
{
    public sealed class LoopbackRedirectServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Thread _thread;
        private readonly int _port;
        private volatile bool _stopped;

        public LoopbackRedirectServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _thread = new Thread(new ThreadStart(AcceptLoop));
            _thread.IsBackground = true;
            _thread.Start();
        }

        public int Port
        {
            get { return _port; }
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
                catch (Exception)
                {
                    if (_stopped)
                    {
                        return;
                    }
                    continue;
                }
                try
                {
                    HandleClient(client);
                }
                catch (Exception)
                {
                }
                finally
                {
                    try
                    {
                        client.Close();
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            client.ReceiveTimeout = 3000;
            client.SendTimeout = 3000;
            NetworkStream stream = client.GetStream();
            List<byte> bytes = new List<byte>();
            while (bytes.Count < 16384)
            {
                int b = stream.ReadByte();
                if (b < 0)
                {
                    break;
                }
                bytes.Add((byte)b);
                int c = bytes.Count;
                if (c >= 4 && bytes[c - 4] == 13 && bytes[c - 3] == 10 && bytes[c - 2] == 13 && bytes[c - 1] == 10)
                {
                    break;
                }
            }
            if (bytes.Count == 0)
            {
                return;
            }
            string requestText = Encoding.ASCII.GetString(bytes.ToArray());
            string requestLine = requestText.Split(new string[] { "\r\n" }, StringSplitOptions.None)[0];
            string[] parts = requestLine.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string target = parts.Length >= 2 ? parts[1] : "/";
            string path = target;
            int q = path.IndexOf('?');
            if (q >= 0)
            {
                path = path.Substring(0, q);
            }
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Uri parsed;
                if (Uri.TryCreate(path, UriKind.Absolute, out parsed))
                {
                    path = parsed.AbsolutePath;
                }
            }
            string key = path.ToLowerInvariant();
            if (key == "/ok")
            {
                WriteResponse(stream, "200 OK", null, "ok");
            }
            else if (key == "/same")
            {
                WriteResponse(stream, "302 Found", "/ok", "");
            }
            else if (key == "/cross")
            {
                WriteResponse(stream, "302 Found", "http://localhost:" + _port.ToString() + "/ok", "");
            }
            else if (key == "/loop")
            {
                WriteResponse(stream, "302 Found", "/loop", "");
            }
            else
            {
                WriteResponse(stream, "404 Not Found", null, "not found");
            }
        }

        private static void WriteResponse(NetworkStream stream, string status, string location, string body)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            StringBuilder head = new StringBuilder();
            head.Append("HTTP/1.1 ").Append(status).Append("\r\n");
            if (location != null)
            {
                head.Append("Location: ").Append(location).Append("\r\n");
            }
            head.Append("Content-Type: text/plain; charset=utf-8\r\n");
            head.Append("Content-Length: ").Append(bodyBytes.Length.ToString()).Append("\r\n");
            head.Append("Cache-Control: no-store\r\n");
            head.Append("Connection: close\r\n");
            head.Append("\r\n");
            byte[] headBytes = Encoding.ASCII.GetBytes(head.ToString());
            stream.Write(headBytes, 0, headBytes.Length);
            if (bodyBytes.Length > 0)
            {
                stream.Write(bodyBytes, 0, bodyBytes.Length);
            }
            stream.Flush();
        }

        public void Stop()
        {
            _stopped = true;
            try
            {
                _listener.Stop();
            }
            catch (Exception)
            {
            }
        }

        public void Dispose()
        {
            Stop();
            try
            {
                if (_thread != null && _thread.IsAlive)
                {
                    _thread.Join(3000);
                }
            }
            catch (Exception)
            {
            }
        }
    }

    public static class TrustConcurrencyRunner
    {
        public static string[] Run(
            object[] infos,
            System.Reflection.MethodInfo mTrustPlugin,
            System.Reflection.MethodInfo mIsTrusted,
            System.Reflection.MethodInfo mRevokeTrust,
            System.Reflection.MethodInfo mSetPromptSkipped,
            System.Reflection.MethodInfo mIsPromptSkipped,
            System.Reflection.MethodInfo mApproveHost,
            System.Reflection.MethodInfo mIsHostApproved,
            System.Reflection.MethodInfo mListApprovedHosts,
            System.Reflection.MethodInfo mRevokeHosts,
            System.Reflection.MethodInfo mForgetTrustById,
            int threadCount,
            int iterations)
        {
            List<string> errors = new List<string>();
            object errLock = new object();
            Thread[] threads = new Thread[threadCount];
            for (int t = 0; t < threadCount; t++)
            {
                int workerId = t;
                threads[t] = new Thread(new ThreadStart(delegate
                {
                    try
                    {
                        for (int i = 0; i < iterations; i++)
                        {
                            object info = infos[(workerId + i) % infos.Length];
                            string host = "h" + ((workerId + i) % 5).ToString() + ".example.test";
                            string id = "conc" + ((workerId + i) % infos.Length).ToString();
                            switch ((workerId + i) % 10)
                            {
                                case 0: mTrustPlugin.Invoke(null, new object[] { info }); break;
                                case 1: mIsTrusted.Invoke(null, new object[] { info }); break;
                                case 2: mRevokeTrust.Invoke(null, new object[] { info }); break;
                                case 3: mSetPromptSkipped.Invoke(null, new object[] { info, (i % 2 == 0) }); break;
                                case 4: mIsPromptSkipped.Invoke(null, new object[] { info }); break;
                                case 5: mApproveHost.Invoke(null, new object[] { info, host }); break;
                                case 6: mIsHostApproved.Invoke(null, new object[] { info, host }); break;
                                case 7: mListApprovedHosts.Invoke(null, new object[] { id }); break;
                                case 8: mRevokeHosts.Invoke(null, new object[] { id }); break;
                                case 9: mForgetTrustById.Invoke(null, new object[] { id }); break;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Exception root = ex;
                        while (root is System.Reflection.TargetInvocationException && root.InnerException != null)
                        {
                            root = root.InnerException;
                        }
                        lock (errLock)
                        {
                            errors.Add("worker " + workerId.ToString() + ": " + root.GetType().FullName + ": " + root.Message);
                        }
                    }
                }));
                threads[t].IsBackground = true;
            }
            for (int t = 0; t < threadCount; t++) { threads[t].Start(); }
            for (int t = 0; t < threadCount; t++) { threads[t].Join(30000); }
            for (int t = 0; t < threadCount; t++)
            {
                if (threads[t].IsAlive)
                {
                    lock (errLock)
                    {
                        errors.Add("worker " + t.ToString() + ": timed out");
                    }
                }
            }
            return errors.ToArray();
        }
    }
}
'@

function Format-TestValue {
    param($Value)
    if ($null -eq $Value) { return '<null>' }
    if ($Value -is [string]) {
        $s = [string]$Value
        $s = $s.Replace('\', '\\')
        $s = $s.Replace("`r", '\r')
        $s = $s.Replace("`n", '\n')
        return "'" + $s + "'"
    }
    if ($Value -is [bool]) {
        if ($Value) { return 'True' }
        return 'False'
    }
    return [string]$Value
}

function Assert-True {
    param($Condition, [string]$Message)
    if (-not ($Condition -is [bool])) { throw ('Expected a boolean True but got ' + (Format-TestValue $Condition) + ' :: ' + $Message) }
    if (-not $Condition) { throw ('Expected True but got False :: ' + $Message) }
}

function Assert-False {
    param($Condition, [string]$Message)
    if (-not ($Condition -is [bool])) { throw ('Expected a boolean False but got ' + (Format-TestValue $Condition) + ' :: ' + $Message) }
    if ($Condition) { throw ('Expected False but got True :: ' + $Message) }
}

function Assert-Equal {
    param($Expected, $Actual, [string]$Message)
    $same = $false
    if ($null -eq $Expected -or $null -eq $Actual) {
        $same = (($null -eq $Expected) -and ($null -eq $Actual))
    } elseif (($Expected -is [string]) -or ($Actual -is [string])) {
        $same = [string]::Equals([string]$Expected, [string]$Actual, [System.StringComparison]::Ordinal)
    } else {
        $same = [object]::Equals($Expected, $Actual)
    }
    if (-not $same) {
        throw ('Expected ' + (Format-TestValue $Expected) + ' but got ' + (Format-TestValue $Actual) + ' :: ' + $Message)
    }
}

function Get-BaseException {
    param($Exception)
    $ex = $Exception
    for ($depth = 0; $depth -lt 16; $depth++) {
        if ($null -eq $ex) { break }
        $isWrapper = ($ex -is [System.Reflection.TargetInvocationException]) -or ($ex -is [System.Management.Automation.MethodInvocationException])
        if (-not $isWrapper) { break }
        if ($null -eq $ex.InnerException) { break }
        $ex = $ex.InnerException
    }
    return $ex
}

function Assert-Throws {
    param([scriptblock]$Action, [type]$ExpectedType, [string]$Message)
    $caught = $null
    try {
        $null = & $Action
    } catch {
        $caught = Get-BaseException $_.Exception
    }
    if ($null -eq $caught) {
        throw ('Expected exception ' + $ExpectedType.FullName + ' but no exception was thrown :: ' + $Message)
    }
    if (-not $ExpectedType.IsInstanceOfType($caught)) {
        throw ('Expected exception ' + $ExpectedType.FullName + ' but got ' + $caught.GetType().FullName + ' (' + $caught.Message + ') :: ' + $Message)
    }
}

function Assert-NoThrow {
    param([scriptblock]$Action, [string]$Message)
    try {
        $null = & $Action
    } catch {
        $base = Get-BaseException $_.Exception
        throw ('Expected no exception but got ' + $base.GetType().FullName + ' (' + $base.Message + ') :: ' + $Message)
    }
}

function Check {
    param([string]$Name, [scriptblock]$Body)
    try {
        $null = & $Body
        $script:Passed = $script:Passed + 1
        Write-Host ('PASS  ' + $Name)
    } catch {
        $script:Failed = $script:Failed + 1
        $ex = $_.Exception
        $detail = $ex.GetType().FullName + ': ' + $ex.Message
        $base = Get-BaseException $ex
        if ($null -ne $base -and -not [object]::ReferenceEquals($base, $ex)) {
            $detail = $detail + ' | base: ' + $base.GetType().FullName + ': ' + $base.Message
        }
        Write-Host ('FAIL  ' + $Name + ' :: ' + $detail) -ForegroundColor Red
    }
}

function Get-MethodByName {
    param([System.Type]$Type, [string]$Name, [int]$Arity, [System.Reflection.BindingFlags]$Flags)
    $named = @($Type.GetMethods($Flags) | Where-Object { $_.Name -eq $Name })
    if ($named.Count -eq 0) { throw ('production method not found: ' + $Type.FullName + '.' + $Name) }
    $matching = @($named | Where-Object { @($_.GetParameters()).Count -eq $Arity })
    if ($matching.Count -eq 0) { throw ('production method ' + $Type.FullName + '.' + $Name + ' has no overload with ' + $Arity + ' parameters') }
    if ($matching.Count -gt 1) {
        $sigs = @()
        foreach ($mm in $matching) { $sigs += ($mm.Name + '(' + (($mm.GetParameters() | ForEach-Object { $_.ParameterType.Name }) -join ', ') + ')') }
        throw ('production method ' + $Type.FullName + '.' + $Name + ' is ambiguous with ' + $Arity + ' parameters: ' + ($sigs -join ' | '))
    }
    return $matching[0]
}

function New-TestInfo {
    param(
        [string]$Id = 'test',
        [string]$Name = 'TestPlugin',
        [string]$Folder = '',
        [string[]]$Permissions = @(),
        [bool]$HasDetail = $true,
        [bool]$NetAny = $false,
        [string[]]$Hosts = @(),
        [string[]]$ReadPaths = @(),
        [string[]]$WritePaths = @()
    )
    $info = [Activator]::CreateInstance($infoT)
    $info.Id = $Id
    $info.Name = $Name
    $info.Folder = $Folder
    $permField = $infoT.GetField('Permissions')
    if ($null -ne $permField) {
        if ($null -eq $permField.GetValue($info)) {
            $setType = [System.Collections.Generic.HashSet[string]]
            $newPerms = [Activator]::CreateInstance($setType, [object[]]@([System.StringComparer]::OrdinalIgnoreCase))
            $permField.SetValue($info, $newPerms)
        }
    }
    $detailField = $infoT.GetField('Detail')
    if ($null -ne $detailField) {
        if ($null -eq $detailField.GetValue($info)) {
            $detailField.SetValue($info, [Activator]::CreateInstance($detailField.FieldType))
        }
    }
    foreach ($p in @($Permissions)) { [void]$info.Permissions.Add($p) }
    if ($null -ne $info.Detail) {
        $info.Detail.HasDetail = $HasDetail
        $info.Detail.NetAny = $NetAny
        foreach ($h in @($Hosts)) { [void]$info.Detail.Hosts.Add($h) }
        foreach ($r in @($ReadPaths)) { [void]$info.Detail.ReadPaths.Add($r) }
        foreach ($w in @($WritePaths)) { [void]$info.Detail.WritePaths.Add($w) }
    } elseif ($HasDetail -or $NetAny -or (@($Hosts).Count + @($ReadPaths).Count + @($WritePaths).Count) -gt 0) {
        throw 'PluginInfo.Detail is null and could not be created'
    }
    return $info
}

function New-PluginHost {
    param($Info)
    return [Activator]::CreateInstance($hostT, [System.Reflection.BindingFlags]'Instance,NonPublic,Public', $null, [object[]]@($Info), $null)
}

function Get-PathMatchResult {
    param([string]$Pattern, [string]$FullPath)
    return $mPathMatches.Invoke($null, [object[]]@([string]$Pattern, [string]$FullPath))
}

function Assert-FileAccess {
    param($PluginHostInstance, [string]$Path, [bool]$ForWrite, [bool]$ExpectedAllowed, [string]$Label)
    $callArgs = [object[]]@([string]$Path, [bool]$ForWrite)
    $caught = $null
    try {
        $null = $mFileAccess.Invoke($PluginHostInstance, $callArgs)
    } catch {
        $caught = Get-BaseException $_.Exception
    }
    $mode = 'read'
    if ($ForWrite) { $mode = 'write' }
    if ($ExpectedAllowed) {
        if ($null -ne $caught) { throw ('Expected CheckFileAccess to allow ' + $mode + ' of ' + $Label + ' but it threw ' + $caught.GetType().FullName + ': ' + $caught.Message) }
    } else {
        if ($null -eq $caught) { throw ('Expected CheckFileAccess to deny ' + $mode + ' of ' + $Label + ' but no exception was thrown') }
        if (-not ($caught -is [System.UnauthorizedAccessException])) { throw ('Expected UnauthorizedAccessException for ' + $mode + ' of ' + $Label + ' but got ' + $caught.GetType().FullName + ': ' + $caught.Message) }
    }
}

$exitCode = 1
$root = $null
$server = $null
$base = $null
$port = 0

try {
    $coreAsm = [System.Reflection.Assembly]::LoadFrom($core)
    $null = [System.Reflection.Assembly]::LoadFrom($json)
    $asm = [System.Reflection.Assembly]::LoadFrom($exe)
    # Only changes this test process: AppName and regex timeouts used by relative path checks.
    $null = $coreAsm.GetType('MeloongCore.Main', $true).GetMethod('Init').Invoke($null, @('PCLHarness'))

    $mod = $asm.GetType('PCL.ModPlugin', $true)
    $infoT = $asm.GetType('PCL.ModPlugin+PluginInfo', $true)
    $hostT = $asm.GetType('PCL.PluginHost', $true)

    $flagsStatic = [System.Reflection.BindingFlags]'Public,NonPublic,Static'
    $flagsInstance = [System.Reflection.BindingFlags]'Public,NonPublic,Instance'
    $mFingerprint = Get-MethodByName $mod 'PermissionFingerprint' 1 $flagsStatic
    $mSignature = Get-MethodByName $mod 'PermissionSignature' 1 $flagsStatic
    $mTrustKey = Get-MethodByName $mod 'TrustKey' 1 $flagsStatic
    $mMatchHost = Get-MethodByName $mod 'MatchHostPattern' 2 $flagsStatic
    $mPathMatches = Get-MethodByName $mod 'PathMatches' 2 $flagsStatic
    $mEnsureHost = Get-MethodByName $mod 'EnsureHostAllowed' 2 $flagsStatic
    $mInfoHasPerm = Get-MethodByName $infoT 'HasPermission' 1 $flagsInstance
    $mHostHasPerm = Get-MethodByName $hostT 'HasPermission' 1 $flagsInstance
    $mFileAccess = Get-MethodByName $hostT 'CheckFileAccess' 2 $flagsInstance
    $mOpenHttp = Get-MethodByName $hostT 'OpenHttpWithFinalUrl' 8 $flagsInstance
    $fTrustOverride = $mod.GetField('TrustFilePathOverride', $flagsStatic)
    if ($null -eq $fTrustOverride) { throw 'production field not found: PCL.ModPlugin.TrustFilePathOverride' }
    $mLoadTrustState = Get-MethodByName $mod 'LoadTrustState' 0 $flagsStatic
    $mSaveTrustState = Get-MethodByName $mod 'SaveTrustState' 0 $flagsStatic
    $mIsTrusted = Get-MethodByName $mod 'IsTrusted' 1 $flagsStatic
    $mTrustPlugin = Get-MethodByName $mod 'TrustPlugin' 1 $flagsStatic
    $mRevokeTrust = Get-MethodByName $mod 'RevokeTrust' 1 $flagsStatic
    $mForgetTrustById = Get-MethodByName $mod 'ForgetTrustById' 1 $flagsStatic
    $mIsPromptSkipped = Get-MethodByName $mod 'IsPromptSkipped' 1 $flagsStatic
    $mSetPromptSkipped = Get-MethodByName $mod 'SetPromptSkipped' 2 $flagsStatic
    $mIsHostApproved = Get-MethodByName $mod 'IsHostApproved' 2 $flagsStatic
    $mApproveHost = Get-MethodByName $mod 'ApproveHost' 2 $flagsStatic
    $mRevokeHosts = Get-MethodByName $mod 'RevokeHosts' 1 $flagsStatic
    $mListApprovedHosts = Get-MethodByName $mod 'ListApprovedHosts' 1 $flagsStatic

    # Bypass any system proxy for this test process only; the redirect server is loopback only.
    [System.Net.WebRequest]::DefaultWebProxy = New-Object System.Net.WebProxy

    $base = [System.IO.Path]::GetFullPath((Join-Path ([AppDomain]::CurrentDomain.BaseDirectory) 'PCLHarness')) + '\'
    $root = Join-Path $env:TEMP ('pcl-plugin-security-' + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $root -Force

    Add-Type -TypeDefinition $serverSource -Language CSharp
    $server = New-Object PclPluginSecurityTests.LoopbackRedirectServer
    $port = [int]$server.Port

    Write-Host 'F-03 plugin security boundary tests (production assemblies via reflection)'

    Check 'A1: PermissionFingerprint golden' {
        $a1 = New-TestInfo -Id 'a1' -Name 'A1' -Folder $root -Permissions @('ui', 'Files', 'net') -HasDetail $true -NetAny $true -Hosts @('Example.COM', 'b.test') -ReadPaths @('mods\', 'Libs\') -WritePaths @('config\')
        $expected = 'p=files,net,ui;net=*;hosts=b.test,example.com;read=libs\,mods\;write=config\'
        $fp = $mFingerprint.Invoke($null, [object[]]@($a1))
        Assert-Equal $expected $fp 'PermissionFingerprint(A1)'
        $sig = $mSignature.Invoke($null, [object[]]@($a1))
        Assert-Equal $expected $sig 'PermissionSignature(A1)'
    }

    Check 'A2: PermissionFingerprint empty/null and PermissionSignature parity' {
        $empty = [Activator]::CreateInstance($infoT)
        $fpEmpty = $mFingerprint.Invoke($null, [object[]]@($empty))
        Assert-Equal 'p=' $fpEmpty 'PermissionFingerprint(empty Info)'
        $nullArgsFp = [System.Array]::CreateInstance([System.Object], 1)
        $fpNull = $mFingerprint.Invoke($null, $nullArgsFp)
        Assert-Equal '' $fpNull 'PermissionFingerprint(null)'
        $sigEmpty = $mSignature.Invoke($null, [object[]]@($empty))
        Assert-Equal $fpEmpty $sigEmpty 'PermissionSignature(empty Info) equals PermissionFingerprint(empty Info)'
        $nullArgsSig = [System.Array]::CreateInstance([System.Object], 1)
        $sigNull = $mSignature.Invoke($null, $nullArgsSig)
        Assert-Equal $fpNull $sigNull 'PermissionSignature(null) equals PermissionFingerprint(null)'
        Assert-Equal '' $sigNull 'PermissionSignature(null) is empty'
    }

    Check 'A+: PermissionFingerprint reflects scope changes' {
        $golden = 'p=files,net,ui;net=*;hosts=b.test,example.com;read=libs\,mods\;write=config\'
        $changedWrite = New-TestInfo -Id 'a1' -Name 'A1' -Folder $root -Permissions @('ui', 'Files', 'net') -HasDetail $true -NetAny $true -Hosts @('Example.COM', 'b.test') -ReadPaths @('mods\', 'Libs\') -WritePaths @('other\')
        $fpChanged = $mFingerprint.Invoke($null, [object[]]@($changedWrite))
        if ([string]::Equals([string]$fpChanged, $golden, [System.StringComparison]::Ordinal)) {
            throw ('Changing WritePaths must change the fingerprint but it stayed ' + $golden)
        }
        $hostOnly = New-TestInfo -Id 'a1' -Name 'A1' -Folder $root -Permissions @('ui', 'Files', 'net') -HasDetail $true -NetAny $true -Hosts @('Example.COM') -ReadPaths @('mods\', 'Libs\') -WritePaths @('config\')
        $fpHostOnly = $mFingerprint.Invoke($null, [object[]]@($hostOnly))
        Assert-Equal 'p=files,net,ui;net=*;hosts=example.com;read=libs\,mods\;write=config\' $fpHostOnly 'fingerprint with Hosts=[Example.COM] only'
    }

    Check 'B1: TrustKey golden' {
        $cases = @(
            @{ CaseId = 'Demo'; CaseFolder = 'C:\Plugins\Demo\'; Expected = 'Demo|demo' },
            @{ CaseId = 'Demo'; CaseFolder = 'D:\Other\DEMO'; Expected = 'Demo|demo' },
            @{ CaseId = 'Demo'; CaseFolder = 'C:\Plugins\Other\'; Expected = 'Demo|other' },
            @{ CaseId = 'Demo'; CaseFolder = ''; Expected = 'Demo|' }
        )
        foreach ($case in $cases) {
            $tk = New-TestInfo -Id $case.CaseId -Folder $case.CaseFolder -HasDetail $false
            $r = $mTrustKey.Invoke($null, [object[]]@($tk))
            Assert-Equal $case.Expected $r ('TrustKey Id=[' + $case.CaseId + '] Folder=[' + $case.CaseFolder + ']')
        }
    }

    Check 'B+: TrustKey empty and null inputs' {
        $emptyId = New-TestInfo -Id '' -Folder 'C:\Plugins\Demo\' -HasDetail $false
        $rEmpty = $mTrustKey.Invoke($null, [object[]]@($emptyId))
        Assert-Equal '' $rEmpty 'TrustKey with empty Id'
        $nullArgs = [System.Array]::CreateInstance([System.Object], 1)
        $rNull = $mTrustKey.Invoke($null, $nullArgs)
        Assert-Equal '' $rNull 'TrustKey(null)'
    }

    Check 'C1: MatchHostPattern golden' {
        $cases = @(
            @{ HostName = 'api.modrinth.com'; PatternText = '*.modrinth.com'; Expected = $true },
            @{ HostName = 'modrinth.com.evil.test'; PatternText = '*.modrinth.com'; Expected = $false },
            @{ HostName = 'CDN.Example.COM'; PatternText = 'cdn.example.com'; Expected = $true },
            @{ HostName = 'anything'; PatternText = '*'; Expected = $true },
            @{ HostName = 'x'; PatternText = '*.example.com'; Expected = $false },
            @{ HostName = 'api.modrinth.com'; PatternText = ''; Expected = $false }
        )
        foreach ($case in $cases) {
            $r = $mMatchHost.Invoke($null, [object[]]@([string]$case.HostName, [string]$case.PatternText))
            $label = 'MatchHostPattern(' + $case.HostName + ', ' + $case.PatternText + ')'
            if ($case.Expected) { Assert-True $r $label } else { Assert-False $r $label }
        }
    }

    Check 'D1: PathMatches golden for relative patterns' {
        Assert-True (Get-PathMatchResult 'mods\a.jar' ($base + 'mods\a.jar')) 'mods\a.jar matches base\mods\a.jar'
        Assert-False (Get-PathMatchResult 'mods\a.jar' ($base + 'mods\a.jar.bak')) 'mods\a.jar must not match base\mods\a.jar.bak'
        Assert-False (Get-PathMatchResult 'mods\a.jar' ($base + 'mods2\a.jar')) 'mods\a.jar must not match base\mods2\a.jar'
        Assert-True (Get-PathMatchResult 'config\' ($base + 'config\sub\x.txt')) 'config\ matches base\config\sub\x.txt'
        Assert-False (Get-PathMatchResult 'config\' ($base + 'config2\x.txt')) 'config\ must not match base\config2\x.txt'
        Assert-True (Get-PathMatchResult 'versions\1.20' ($base + 'versions\1.20\x')) 'versions\1.20 matches base\versions\1.20\x'
        Assert-False (Get-PathMatchResult 'versions\1.20' ($base + 'versions\1.20.1\x')) 'versions\1.20 must not match base\versions\1.20.1\x'
        # S-06: '*' is supported as a single-segment wildcard and never crosses directory separators.
        Assert-True (Get-PathMatchResult 'mods\*.jar' ($base + 'mods\a.jar')) 'mods\*.jar matches base\mods\a.jar'
        Assert-False (Get-PathMatchResult 'mods\*.jar' ($base + 'mods\a.zip')) 'mods\*.jar must not match base\mods\a.zip'
        Assert-False (Get-PathMatchResult 'mods\*.jar' ($base + 'mods\sub\a.jar')) 'mods\*.jar must not match nested base\mods\sub\a.jar'
        Assert-True (Get-PathMatchResult 'mods\..\secret\file.txt' ($base + 'secret\file.txt')) 'mods\..\secret\file.txt is normalized before matching'
        Assert-False (Get-PathMatchResult '' ($base + 'mods\a.jar')) 'empty pattern must not match'
        Assert-False (Get-PathMatchResult '' 'C:\Temp\Allowed\a.txt') 'empty pattern must not match an absolute path'
        Assert-True (Get-PathMatchResult 'mods\a.jar' ($base + 'MODS\A.JAR')) 'relative pattern matching is case-insensitive'
    }

    Check 'D+: PathMatches golden for absolute patterns' {
        Assert-True (Get-PathMatchResult 'C:\Temp\Allowed\' 'c:\temp\allowed\a.txt') 'absolute pattern matches a different casing'
        Assert-False (Get-PathMatchResult 'C:\Temp\Allowed\' 'C:\Temp\Allowed2\a.txt') 'absolute pattern respects the directory boundary'
    }

    Check 'D2: PathMatches wildcard hardening (no VB Like metacharacters)' {
        Assert-True (Get-PathMatchResult 'C:\Temp\[a-z]\*.jar' 'C:\Temp\[a-z]\x.jar') 'brackets are matched literally'
        Assert-False (Get-PathMatchResult 'C:\Temp\[a-z]\*.jar' 'C:\Temp\b\x.jar') 'brackets must not act as character class'
        Assert-True (Get-PathMatchResult 'C:\Temp\[1.20\*.jar' 'C:\Temp\[1.20\x.jar') 'unmatched bracket must not throw'
        Assert-True (Get-PathMatchResult 'C:\Temp\dir#\*.jar' 'C:\Temp\dir#\x.jar') 'hash is matched literally'
        Assert-False (Get-PathMatchResult 'C:\Temp\dir#\*.jar' 'C:\Temp\dir5\x.jar') 'hash must not act as digit wildcard'
        Assert-False (Get-PathMatchResult 'mods\?.jar' ($base + 'mods\a.jar')) 'question mark wildcard is rejected fail-closed'
        Assert-False (Get-PathMatchResult 'mods\*\..\secret.txt' ($base + 'mods\secret.txt')) 'traversal after wildcard is rejected'
        Assert-True (Get-PathMatchResult 'C:\Temp\a\..\Allowed\*.jar' 'C:\Temp\Allowed\x.jar') 'absolute prefix with .. is normalized before matching'
        Assert-True (Get-PathMatchResult 'versions\1.20.*\' ($base + 'versions\1.20.1\config\a.txt')) 'trailing slash wildcard matches inside directory'
        Assert-False (Get-PathMatchResult 'versions\1.20.*\' ($base + 'versions\1.20.1')) 'trailing slash wildcard requires descendant path'
        Assert-False (Get-PathMatchResult 'versions\1.20.*\' ($base + 'versions\1.21\a.txt')) 'trailing slash wildcard respects prefix'
        Assert-False (Get-PathMatchResult 'C:\Temp\Allowed\*.jar' 'C:\Temp\Allowed\sub\a.jar') 'absolute single-segment wildcard must not cross separator'
        Assert-False (Get-PathMatchResult 'C:foo\*.jar' 'C:\foo\a.jar') 'drive-relative pattern is rejected'
    }

    Check 'E1: EnsureHostAllowed allows listed hosts' {
        $infoA = New-TestInfo -Id 'netA' -Name 'NetA' -Folder $root -Permissions @('net') -HasDetail $true -NetAny $false -Hosts @('cdn.example.com', '*.modrinth.com')
        Assert-NoThrow { $null = $mEnsureHost.Invoke($null, [object[]]@($infoA, [string]'https://cdn.example.com/a')) } 'exact host https://cdn.example.com/a'
        Assert-NoThrow { $null = $mEnsureHost.Invoke($null, [object[]]@($infoA, [string]'https://api.modrinth.com/v2')) } 'wildcard host https://api.modrinth.com/v2'
    }

    Check 'E2: EnsureHostAllowed rejects unlisted and lookalike hosts' {
        $infoA = New-TestInfo -Id 'netA' -Name 'NetA' -Folder $root -Permissions @('net') -HasDetail $true -NetAny $false -Hosts @('cdn.example.com', '*.modrinth.com')
        Assert-Throws -ExpectedType ([System.UnauthorizedAccessException]) -Message 'unlisted host https://evil.example.com/' -Action {
            $null = $mEnsureHost.Invoke($null, [object[]]@($infoA, [string]'https://evil.example.com/'))
        }
        Assert-Throws -ExpectedType ([System.UnauthorizedAccessException]) -Message 'lookalike host https://cdn.example.com.evil.test/' -Action {
            $null = $mEnsureHost.Invoke($null, [object[]]@($infoA, [string]'https://cdn.example.com.evil.test/'))
        }
        Assert-Throws -ExpectedType ([System.UnauthorizedAccessException]) -Message 'lookalike host https://modrinth.com.evil.test/' -Action {
            $null = $mEnsureHost.Invoke($null, [object[]]@($infoA, [string]'https://modrinth.com.evil.test/'))
        }
        Assert-Throws -ExpectedType ([System.ArgumentException]) -Message 'not a url must throw ArgumentException' -Action {
            $null = $mEnsureHost.Invoke($null, [object[]]@($infoA, [string]'not a url'))
        }
    }

    Check 'E+: EnsureHostAllowed Detail, NetAny and legacy compatibility' {
        $infoB = New-TestInfo -Id 'netB' -Name 'NetB' -Folder $root -Permissions @('net') -HasDetail $true -NetAny $false
        $infoC = New-TestInfo -Id 'netC' -Name 'NetC' -Folder $root -Permissions @('net') -HasDetail $true -NetAny $true
        $infoD = New-TestInfo -Id 'legacy' -Name 'Legacy' -Folder $root -Permissions @('net') -HasDetail $false
        Assert-Throws -ExpectedType ([System.UnauthorizedAccessException]) -Message 'HasDetail with empty Hosts and NetAny=false must reject https://cdn.example.com/' -Action {
            $null = $mEnsureHost.Invoke($null, [object[]]@($infoB, [string]'https://cdn.example.com/'))
        }
        Assert-NoThrow { $null = $mEnsureHost.Invoke($null, [object[]]@($infoC, [string]'https://anywhere.example/')) } 'NetAny=true allows https://anywhere.example/'
        Assert-NoThrow { $null = $mEnsureHost.Invoke($null, [object[]]@($infoD, [string]'https://evil.example/')) } 'legacy manifest without Detail allows https://evil.example/'
    }

    Check 'F1: HasPermission is fail-closed for empty permissions' {
        $fInfo = New-TestInfo -Id 'empty' -Name 'EmptyPerm' -Folder $root -Permissions @() -HasDetail $false
        $r1 = $mInfoHasPerm.Invoke($fInfo, [object[]]@([string]'net'))
        Assert-False $r1 'PluginInfo.HasPermission(net) with empty permissions'
        $fHost = New-PluginHost $fInfo
        $r2 = $mHostHasPerm.Invoke($fHost, [object[]]@([string]'net'))
        Assert-False $r2 'PluginHost.HasPermission(net) with empty permissions'
    }

    Check 'F2: HasPermission honors declared permissions case-insensitively' {
        $fInfo = New-TestInfo -Id 'perm' -Name 'Perm' -Folder $root -Permissions @('NET', 'Files') -HasDetail $false
        Assert-True ($mInfoHasPerm.Invoke($fInfo, [object[]]@([string]'net'))) 'PluginInfo.HasPermission(net)'
        Assert-True ($mInfoHasPerm.Invoke($fInfo, [object[]]@([string]'files'))) 'PluginInfo.HasPermission(files)'
        Assert-False ($mInfoHasPerm.Invoke($fInfo, [object[]]@([string]'ui'))) 'PluginInfo.HasPermission(ui)'
        Assert-True ($mInfoHasPerm.Invoke($fInfo, [object[]]@([string]'NET'))) 'PluginInfo.HasPermission(NET)'
        $fHost = New-PluginHost $fInfo
        Assert-True ($mHostHasPerm.Invoke($fHost, [object[]]@([string]'net'))) 'PluginHost.HasPermission(net)'
        Assert-False ($mHostHasPerm.Invoke($fHost, [object[]]@([string]'ui'))) 'PluginHost.HasPermission(ui)'
    }

    Check 'G1: CheckFileAccess enforces Detail read and write lists' {
        $infoG = New-TestInfo -Id 'test' -Name 'Test' -Folder $root -Permissions @('files') -HasDetail $true -NetAny $false -ReadPaths @('allowed\') -WritePaths @('write\')
        $phG = New-PluginHost $infoG
        Assert-FileAccess $phG ($base + 'allowed\a.txt') $false $true 'base\allowed\a.txt'
        Assert-FileAccess $phG ($base + 'allowed\a.txt') $true $false 'base\allowed\a.txt'
        Assert-FileAccess $phG ($base + 'write\b.txt') $false $false 'base\write\b.txt'
        Assert-FileAccess $phG ($base + 'write\b.txt') $true $true 'base\write\b.txt'
        Assert-FileAccess $phG ($base + 'other\c.txt') $false $false 'base\other\c.txt'
        Assert-FileAccess $phG ($base + 'other\c.txt') $true $false 'base\other\c.txt'
        Assert-FileAccess $phG ($base + 'allowed\..\other\c.txt') $false $false 'base\allowed\..\other\c.txt'
        Assert-FileAccess $phG ($base + 'allowed2\a.txt') $false $false 'base\allowed2\a.txt'
        Assert-FileAccess $phG ($root + '\data\own.txt') $false $true 'own data file'
        Assert-FileAccess $phG ($root + '\data\own.txt') $true $true 'own data file'
    }

    Check 'G2: CheckFileAccess with empty Detail lists allows only own data' {
        $infoH = New-TestInfo -Id 'test' -Name 'Test' -Folder $root -Permissions @('files') -HasDetail $true -NetAny $false
        $phH = New-PluginHost $infoH
        Assert-FileAccess $phH ($root + '\data\own.txt') $false $true 'own data file'
        Assert-FileAccess $phH ($root + '\data\own.txt') $true $true 'own data file'
        Assert-FileAccess $phH ($base + 'x.txt') $false $false 'base\x.txt'
        Assert-FileAccess $phH ($base + 'x.txt') $true $false 'base\x.txt'
    }

    Check 'G3: CheckFileAccess without files permission allows only own data' {
        $infoI = New-TestInfo -Id 'test' -Name 'Test' -Folder $root -Permissions @() -HasDetail $false
        $phI = New-PluginHost $infoI
        Assert-FileAccess $phI ($root + '\data\own.txt') $false $true 'own data file'
        Assert-FileAccess $phI ($root + '\data\own.txt') $true $true 'own data file'
        Assert-FileAccess $phI ($base + 'x.txt') $false $false 'base\x.txt'
        Assert-FileAccess $phI ($base + 'x.txt') $true $false 'base\x.txt'
    }

    Check 'H1: OpenHttpWithFinalUrl follows a same-host redirect' {
        $infoR = New-TestInfo -Id 'redir' -Name 'Redir' -Folder $root -Permissions @('net') -HasDetail $true -NetAny $false -Hosts @('127.0.0.1')
        $phR = New-PluginHost $infoR
        $url = 'http://127.0.0.1:' + $port + '/same'
        $expectedFinal = 'http://127.0.0.1:' + $port + '/ok'
        $callArgs = [object[]]@([string]$url, [string]'', $null, [int]3000, [int]3000, $null, $null, $null)
        $resp = $null
        $respStream = $null
        $ms = $null
        try {
            $resp = $mOpenHttp.Invoke($phR, $callArgs)
            if ($null -eq $resp) { throw 'OpenHttpWithFinalUrl returned null for /same' }
            Assert-Equal 200 ([int]$resp.StatusCode) 'HTTP status after same-host redirect'
            $respStream = $resp.GetResponseStream()
            $ms = New-Object System.IO.MemoryStream
            $respStream.CopyTo($ms)
            $body = [System.Text.Encoding]::UTF8.GetString($ms.ToArray())
            Assert-Equal 'ok' $body 'response body after same-host redirect'
            Assert-Equal $expectedFinal ([string]$callArgs[1]) 'FinalUrl after same-host redirect'
        } finally {
            if ($null -ne $ms) { $ms.Dispose() }
            if ($null -ne $respStream) { $respStream.Dispose() }
            if ($null -ne $resp) { $resp.Dispose() }
        }
    }

    Check 'H2: OpenHttpWithFinalUrl rejects a cross-host redirect' {
        $infoR = New-TestInfo -Id 'redir' -Name 'Redir' -Folder $root -Permissions @('net') -HasDetail $true -NetAny $false -Hosts @('127.0.0.1')
        $phR = New-PluginHost $infoR
        $url = 'http://127.0.0.1:' + $port + '/cross'
        $callArgs = [object[]]@([string]$url, [string]'', $null, [int]3000, [int]3000, $null, $null, $null)
        Assert-Throws -ExpectedType ([System.UnauthorizedAccessException]) -Message 'redirect to localhost (not listed in Hosts) must throw UnauthorizedAccessException' -Action {
            $r = $mOpenHttp.Invoke($phR, $callArgs)
            if ($null -ne $r) { $r.Dispose() }
        }
    }

    Check 'H3: OpenHttpWithFinalUrl stops a redirect loop with IOException' {
        $infoR = New-TestInfo -Id 'redir' -Name 'Redir' -Folder $root -Permissions @('net') -HasDetail $true -NetAny $false -Hosts @('127.0.0.1')
        $phR = New-PluginHost $infoR
        $url = 'http://127.0.0.1:' + $port + '/loop'
        $callArgs = [object[]]@([string]$url, [string]'', $null, [int]3000, [int]3000, $null, $null, $null)
        Assert-Throws -ExpectedType ([System.IO.IOException]) -Message 'redirect loop beyond 5 hops must throw IOException' -Action {
            $r = $mOpenHttp.Invoke($phR, $callArgs)
            if ($null -ne $r) { $r.Dispose() }
        }
    }

    Check 'I1: Trust state and TrustedHosts persistence round-trip and folder isolation' {
        $trustPath = Join-Path $root 'trust.json'
        $fTrustOverride.SetValue($null, [string]$trustPath)
        try {
            $null = $mLoadTrustState.Invoke($null, @())
            $pA = New-TestInfo -Id 'demo' -Name 'DemoA' -Folder (Join-Path $root 'pA') -Permissions @('net', 'net.dynamic') -HasDetail $true -NetAny $false -Hosts @('base.test')
            $pB = New-TestInfo -Id 'demo' -Name 'DemoB' -Folder (Join-Path $root 'pB') -Permissions @('net', 'net.dynamic') -HasDetail $true -NetAny $false -Hosts @('base.test')
            $pHostOnly = New-TestInfo -Id 'hostonly' -Name 'HostOnly' -Folder (Join-Path $root 'pH') -Permissions @('net', 'net.dynamic') -HasDetail $true -NetAny $false

            $null = $mTrustPlugin.Invoke($null, [object[]]@($pA))
            $null = $mSetPromptSkipped.Invoke($null, [object[]]@($pA, [bool]$true))
            $null = $mApproveHost.Invoke($null, [object[]]@($pA, [string]'api.example.com'))
            $null = $mApproveHost.Invoke($null, [object[]]@($pHostOnly, [string]'cdn.test'))

            Assert-True ($mIsTrusted.Invoke($null, [object[]]@($pA))) 'pA is trusted'
            Assert-False ($mIsTrusted.Invoke($null, [object[]]@($pB))) 'pB with same id in different folder is not trusted'
            Assert-True ($mIsPromptSkipped.Invoke($null, [object[]]@($pA))) 'pA skipPrompt is true'
            Assert-True ($mIsHostApproved.Invoke($null, [object[]]@($pA, [string]'api.example.com'))) 'pA host approved before reload'
            Assert-False ($mIsHostApproved.Invoke($null, [object[]]@($pB, [string]'api.example.com'))) 'pB host not approved before reload'
            Assert-True ($mIsHostApproved.Invoke($null, [object[]]@($pHostOnly, [string]'cdn.test'))) 'pHostOnly host approved before reload'

            $listedBefore = $mListApprovedHosts.Invoke($null, [object[]]@([string]'demo'))
            Assert-True (($listedBefore -contains 'api.example.com')) 'ListApprovedHosts contains api.example.com before reload'
            Assert-True (Test-Path -LiteralPath $trustPath -PathType Leaf) 'trust.json was written'
            $null = [Newtonsoft.Json.Linq.JObject]::Parse([System.IO.File]::ReadAllText($trustPath, [System.Text.Encoding]::UTF8))

            # Reload from disk to verify persistence across restarts.
            $null = $mLoadTrustState.Invoke($null, @())
            Assert-True ($mIsTrusted.Invoke($null, [object[]]@($pA))) 'pA stays trusted after reload'
            Assert-False ($mIsTrusted.Invoke($null, [object[]]@($pB))) 'pB stays untrusted after reload'
            Assert-True ($mIsPromptSkipped.Invoke($null, [object[]]@($pA))) 'pA skipPrompt persists after reload'
            Assert-True ($mIsHostApproved.Invoke($null, [object[]]@($pA, [string]'api.example.com'))) 'pA host approval persists after reload'
            Assert-False ($mIsHostApproved.Invoke($null, [object[]]@($pB, [string]'api.example.com'))) 'pB stays unapproved after reload'
            Assert-True ($mIsHostApproved.Invoke($null, [object[]]@($pHostOnly, [string]'cdn.test'))) 'host-only approval persists after reload'

            $listedAfter = $mListApprovedHosts.Invoke($null, [object[]]@([string]'demo'))
            Assert-True (($listedAfter -contains 'api.example.com')) 'ListApprovedHosts contains api.example.com after reload'

            $null = $mRevokeHosts.Invoke($null, [object[]]@([string]'demo'))
            $null = $mLoadTrustState.Invoke($null, @())
            Assert-False ($mIsHostApproved.Invoke($null, [object[]]@($pA, [string]'api.example.com'))) 'pA host removed after RevokeHosts and reload'
            $listedRevoked = $mListApprovedHosts.Invoke($null, [object[]]@([string]'demo'))
            Assert-Equal 0 ([int]$listedRevoked.Count) 'ListApprovedHosts empty after RevokeHosts and reload'
        } finally {
            $fTrustOverride.SetValue($null, $null)
        }
    }

    Check 'I2: Trust state concurrent reads, writes and saves are thread-safe' {
        $concPath = Join-Path $root 'trust-concurrent.json'
        $fTrustOverride.SetValue($null, [string]$concPath)
        try {
            $null = $mLoadTrustState.Invoke($null, @())
            $infos = [object[]]@(
                (New-TestInfo -Id 'conc0' -Name 'Conc0' -Folder (Join-Path $root 'c0') -Permissions @('net', 'net.dynamic') -HasDetail $true -NetAny $false -Hosts @('a.test')),
                (New-TestInfo -Id 'conc1' -Name 'Conc1' -Folder (Join-Path $root 'c1') -Permissions @('net', 'net.dynamic') -HasDetail $true -NetAny $false -Hosts @('b.test')),
                (New-TestInfo -Id 'conc2' -Name 'Conc2' -Folder (Join-Path $root 'c2') -Permissions @('net', 'net.dynamic') -HasDetail $true -NetAny $false -Hosts @('c.test'))
            )
            $errs = [PclPluginSecurityTests.TrustConcurrencyRunner]::Run(
                $infos,
                $mTrustPlugin,
                $mIsTrusted,
                $mRevokeTrust,
                $mSetPromptSkipped,
                $mIsPromptSkipped,
                $mApproveHost,
                $mIsHostApproved,
                $mListApprovedHosts,
                $mRevokeHosts,
                $mForgetTrustById,
                6,
                80)
            if ($null -ne $errs -and $errs.Length -gt 0) {
                throw ('Concurrency errors: ' + ($errs -join ' | '))
            }
            Assert-True (Test-Path -LiteralPath $concPath -PathType Leaf) 'concurrent trust.json was written'
            $null = [Newtonsoft.Json.Linq.JObject]::Parse([System.IO.File]::ReadAllText($concPath, [System.Text.Encoding]::UTF8))
        } finally {
            $fTrustOverride.SetValue($null, $null)
        }
    }

    Write-Host ''
    Write-Host ('Passed: ' + $script:Passed + ', Failed: ' + $script:Failed)
    if ($script:Failed -eq 0 -and $script:Passed -gt 0) {
        Write-Host '[plugin-security-tests] ALL PASS' -ForegroundColor Green
        $exitCode = 0
    } else {
        Write-Host ('[plugin-security-tests] FAILED (' + $script:Failed + ' failed)') -ForegroundColor Red
        $exitCode = 1
    }
} catch {
    Write-Host ('[plugin-security-tests] FATAL: ' + $_.Exception.GetType().FullName + ': ' + $_.Exception.Message) -ForegroundColor Red
    $exitCode = 1
} finally {
    if ($null -ne $server) {
        try { $server.Dispose() } catch { }
    }
    if ($null -ne $root -and (Test-Path -LiteralPath $root)) {
        try { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue } catch { }
    }
}

exit $exitCode
