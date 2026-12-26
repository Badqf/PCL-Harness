Imports System.Diagnostics
Imports System.Globalization
Imports System.IO
Imports System.IO.Compression
Imports System.Net
Imports System.Net.NetworkInformation
Imports System.Net.Sockets
Imports System.Reflection
Imports System.Security.AccessControl
Imports System.Security.Principal
Imports System.Text
Imports System.Threading
Imports Newtonsoft.Json.Linq

''' <summary>
''' 单次联机会话上下文。每次创建/加入房间时全新构造，退出时销毁，彻底避免状态残留。
''' </summary>
Public Class LinkSessionContext
    Public Property SessionId As String = Guid.NewGuid().ToString("N")
    Public Property RoomId As String = ""
    Public Property RoomName As String = "临时房间"
    Public Property IsHost As Boolean = True
    Public Property ConnectionMode As LinkConnectionMode = LinkConnectionMode.Auto
    Public Property DriveMode As LinkDriveMode = LinkDriveMode.McNoTun
    Public Property NetworkName As String = ""
    Public Property NetworkSecret As String = ""
    Public Property ManualPort As Integer = 0
    Public Property BridgePort As Integer = LinkModels.LinkDefaultBridgePort
    Public Property ClientPort As Integer = 0
    Public Property RpcPort As Integer = 0
    Public Property DirectListenPort As Integer = 0
    Public Property SelfVirtualIp As String = ""
    Public Property SelfDisplayName As String = ""
    Public Property SelfAccountKind As LinkAccountKind = LinkAccountKind.Unknown
    Public Property SelfDeviceId As String = ""
    Public Property HostVirtualIp As String = LinkModels.LinkHostVirtualIp
    Public Property SelectedNodes As New List(Of LinkNodeEntry)
    Public Property DirectPeerEndpoints As New List(Of String)
    Public Property UpnpPublicEndpoint As String = ""
    Public Property GlobalIpv6Endpoint As String = ""
    Public Property DetectedPublicIp As String = ""
    Public Property DetectedPublicIpSource As String = ""
    Public Property ActiveMcGame As LinkMcLanGame = Nothing
    Public Property Members As New List(Of LinkMemberInfo)
    Public Property SelfNatType As LinkNatType = LinkNatType.Pending
    Public Property StunNatSummary As String = ""
    Public Property FailCount As Integer = 0
    Public Property NodeSourceLabel As String = ""
    Public Property StartedUtc As DateTime = DateTime.UtcNow
    Public Property TunPortOk As Boolean = False
End Class

''' <summary>
''' EasyTier 内核进程管理、命令行构建、CLI JSON 解析、端口探测与诊断工具。
''' </summary>
Public Module LinkEngine

    Private Const MaxLogLines As Integer = 120
    Private ReadOnly LogLock As New Object()
    Private ReadOnly LogBuffer As New Queue(Of String)(MaxLogLines)

    Private ProcessCore As Process = Nothing
    Private ProcessOutputHandle As AutoResetEvent = Nothing
    Private ProcessErrorHandle As AutoResetEvent = Nothing
    Private TunLogFile As String = Nothing
    Private TunLogOffset As Long = 0
    Private TunLogCts As CancellationTokenSource = Nothing

    Public Const LinkAddressFileName As String = "LinkAddress.json"

    Public Function GetEasyTierDir() As String
        Return Path.Combine(Paths.AppDataThenName, "EasyTier") & Path.DirectorySeparatorChar
    End Function

    ''' <summary>校验 EasyTier 必需文件（不再强制要求 Packet.dll）。</summary>
    Public Function HasRequiredBinaries(DirPath As String, NeedTun As Boolean) As Boolean
        If String.IsNullOrWhiteSpace(DirPath) OrElse Not Directory.Exists(DirPath) Then Return False
        Dim CoreOk As Boolean = File.Exists(Path.Combine(DirPath, "联机模块.exe"))
        Dim CliOk As Boolean = File.Exists(Path.Combine(DirPath, "联机模块 CLI.exe"))
        If Not (CoreOk AndAlso CliOk) Then Return False
        If NeedTun AndAlso Not File.Exists(Path.Combine(DirPath, "wintun.dll")) Then Return False
        Return True
    End Function

    Public Sub AppendLog(Line As String)
        If Line Is Nothing Then Return
        SyncLock LogLock
            LogBuffer.Enqueue(Line)
            While LogBuffer.Count > MaxLogLines
                LogBuffer.Dequeue()
            End While
        End SyncLock
    End Sub

    Public Function GetRecentLogs(Optional MaxCount As Integer = 30) As String()
        SyncLock LogLock
            Dim All As String() = LogBuffer.ToArray()
            If MaxCount <= 0 OrElse All.Length <= MaxCount Then Return All
            Return All.Skip(All.Length - MaxCount).ToArray()
        End SyncLock
    End Function

    Public Sub ClearLogs()
        SyncLock LogLock
            LogBuffer.Clear()
        End SyncLock
    End Sub

    ''' <summary>基于本机标识计算稳定但分散的 TUN 虚拟 IP（10.114.114.10~250）。</summary>
    Public Function ComputeStableJoinerTunIp(MachineId As String) As String
        Dim Raw As String = If(MachineId, "PCL")
        Dim Hash As Integer = Math.Abs(Raw.GetHashCode())
        Dim Octet As Integer = 10 + (Hash Mod 241)
        Return $"10.114.114.{Octet}"
    End Function

    ''' <summary>
    ''' 纯函数：构建 EasyTier Core 命令行参数。
    ''' - 统一房主虚拟 IP 为 10.114.114.1（--no-tun 与 TUN 一致）。
    ''' - Auto / CustomNodeOnly 模式保留 STUN 打洞；仅 DirectOnly 模式禁用 STUN 与中继。
    ''' </summary>
    Public Function BuildEasyTierArguments(Ctx As LinkSessionContext,
                                           LatencyFirst As Boolean,
                                           MachineId As String,
                                           DisplayName As String,
                                           Optional EnableIpv6Listener As Boolean = True,
                                           Optional AccountKind As LinkAccountKind = LinkAccountKind.Unknown) As String
        Dim IsTun As Boolean = (Ctx.DriveMode = LinkDriveMode.VirtualLanTun)
        Dim Args As New StringBuilder()

        If IsTun Then
            Args.Append("--relay-all-peer-rpc --enable-udp-broadcast-relay true")
        Else
            Args.Append("--no-tun --relay-all-peer-rpc")
        End If

        Args.Append($" --network-name={Ctx.NetworkName} --network-secret={Ctx.NetworkSecret}")
        Args.Append($" --rpc-portal {Ctx.RpcPort} --private-mode true")

        Dim HostName As String = LinkInviteCodec.BuildHostName(Ctx.IsHost, If(IsTun, Ctx.ManualPort, Ctx.BridgePort), DisplayName, MachineId, AccountKind)
        Args.Append($" --hostname={HostName}")

        If Ctx.ConnectionMode = LinkConnectionMode.DirectOnly Then
            ' EasyTier v2.6.4 在 Windows 上会自动将 0.0.0.0 扩展监听为 IPv4 + IPv6 双栈；
            ' 显式重复传 [::] 会触发 os error 10022 (WSAEINVAL) 导致内核立即退出。
            Dim ListenPort As Integer = If(Ctx.DirectListenPort > 0, Ctx.DirectListenPort, 11010)
            Args.Append($" --listeners tcp://0.0.0.0:{ListenPort} udp://0.0.0.0:{ListenPort}")
            Args.Append(" --p2p-only true --stun-servers """"")
        ElseIf Ctx.ConnectionMode = LinkConnectionMode.ForceRelay Then
            ' 强制跳板中继：禁用 P2P 打洞且仅监听回环，确保不走局域网/IPv6/UPnP 旁路直连
            Dim ListenPort As Integer = If(Ctx.DirectListenPort > 0, Ctx.DirectListenPort, 11010)
            Args.Append($" --listeners tcp://127.0.0.1:{ListenPort} --disable-p2p")
        Else
            Dim ListenPort As Integer = If(Ctx.DirectListenPort > 0, Ctx.DirectListenPort, 0)
            If ListenPort > 0 Then
                Args.Append($" --listeners tcp://0.0.0.0:{ListenPort} udp://0.0.0.0:{ListenPort}")
            End If
        End If

        If Ctx.IsHost Then
            Args.Append($" -i {LinkModels.LinkHostVirtualIp}/24")
            If IsTun Then
                Args.Append(" --tcp-whitelist=0 --udp-whitelist=0")
            Else
                Dim WhitePorts As New List(Of Integer)
                If Ctx.BridgePort > 0 Then WhitePorts.Add(Ctx.BridgePort)
                If Ctx.ManualPort > 0 AndAlso Not WhitePorts.Contains(Ctx.ManualPort) Then WhitePorts.Add(Ctx.ManualPort)
                If WhitePorts.Count = 0 Then WhitePorts.Add(LinkModels.LinkDefaultBridgePort)
                Dim PortSpec As String = String.Join(",", WhitePorts)
                Args.Append($" --tcp-whitelist={PortSpec} --udp-whitelist={PortSpec}")
            End If
        Else
            If IsTun Then
                Dim JoinerIp As String = If(String.IsNullOrEmpty(Ctx.SelfVirtualIp), ComputeStableJoinerTunIp(MachineId), Ctx.SelfVirtualIp)
                Args.Append($" -i {JoinerIp}/24 --tcp-whitelist=0 --udp-whitelist=0")
            Else
                Args.Append(" -d --tcp-whitelist=0 --udp-whitelist=0")
                Dim RemotePort As Integer = If(Ctx.BridgePort > 0, Ctx.BridgePort, LinkModels.LinkDefaultBridgePort)
                Dim TargetHost As String = If(String.IsNullOrEmpty(Ctx.HostVirtualIp), LinkModels.LinkHostVirtualIp, Ctx.HostVirtualIp)
                Args.Append($" --port-forward tcp://[::1]:{Ctx.ClientPort}/{TargetHost}:{RemotePort}")
                Args.Append($" --port-forward udp://[::1]:{Ctx.ClientPort}/{TargetHost}:{RemotePort}")
                Args.Append($" --port-forward tcp://127.0.0.1:{Ctx.ClientPort}/{TargetHost}:{RemotePort}")
                Args.Append($" --port-forward udp://127.0.0.1:{Ctx.ClientPort}/{TargetHost}:{RemotePort}")
            End If
        End If

        ' 加入者直连地址（ForceRelay 模式下禁止添加直连端点，确保流量经跳板）
        If Not Ctx.IsHost AndAlso Ctx.ConnectionMode <> LinkConnectionMode.ForceRelay AndAlso Ctx.DirectPeerEndpoints.Count > 0 Then
            For Each Ep As String In Ctx.DirectPeerEndpoints.Distinct(StringComparer.OrdinalIgnoreCase)
                Dim Scheme As String = Nothing, Host As String = Nothing, Port As Integer = 0, IsIpv6 As Boolean = False
                If LinkEndpoint.TryParse(Ep, Scheme, Host, Port, IsIpv6) Then
                    Dim Formatted As String = LinkEndpoint.FormatEndpoint(Host, Port)
                    Args.Append($" -p=""tcp://{Formatted}""")
                    Args.Append($" -p=""udp://{Formatted}""")
                End If
            Next
        End If

        ' 节点列表（Auto / CustomNodeOnly 模式）
        If Ctx.ConnectionMode <> LinkConnectionMode.DirectOnly AndAlso Ctx.SelectedNodes.Count > 0 Then
            For Each Node As LinkNodeEntry In Ctx.SelectedNodes.Take(3)
                If Not String.IsNullOrWhiteSpace(Node.Url) Then
                    Args.Append($" -p=""{Node.Url}""")
                End If
            Next
        End If

        If LatencyFirst Then Args.Append(" --latency-first")
        Return Args.ToString()
    End Function

    ''' <summary>
    ''' 纯函数：解析 EasyTier CLI `peer` JSON 输出，彻底修复 TUN 房主 IP 误判问题。
    ''' 支持带 `/24` 后缀的 IPv4 字段，兼容旧版 `10.114.114.114` 与 `Server-`/`Client-` 主机名。
    ''' </summary>
    Public Function ParseCliPeersJson(JsonText As String,
                                      Optional ExpectedHostIp As String = LinkModels.LinkHostVirtualIp) As List(Of LinkMemberInfo)
        Dim Result As New List(Of LinkMemberInfo)
        If String.IsNullOrWhiteSpace(JsonText) Then Return Result
        Dim Arr As JArray = JArray.Parse(JsonText)

        For Each Token As JToken In Arr
            Dim Info = TryCast(Token, JObject)
            If Info Is Nothing Then Continue For

            Dim RawHost As String = If(Info("hostname")?.ToString(), "").Trim()
            Dim Cost As String = If(Info("cost")?.ToString(), "").Trim()
            Dim RawIp As String = If(Info("ipv4")?.ToString(), "").Trim()
            Dim CleanIp As String = StripCidr(RawIp)
            Dim Protocol As String = If(Info("tunnel_proto")?.ToString(), "").Trim()

            Dim PingMs As Double = 0
            If Info("lat_ms") IsNot Nothing Then
                Double.TryParse(Info("lat_ms").ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, PingMs)
            End If

            Dim IsHostMeta As Boolean = False
            Dim BridgePort As Integer = 0
            Dim DisplayName As String = RawHost
            Dim AccountKind As LinkAccountKind = LinkAccountKind.Unknown
            Dim DeviceId As String = ""
            Dim HasMeta As Boolean = LinkInviteCodec.TryParseHostNameMeta(RawHost, IsHostMeta, BridgePort, DisplayName, AccountKind, DeviceId)

            Dim Role As LinkMemberRole
            If String.Equals(Cost, "Local", StringComparison.OrdinalIgnoreCase) Then
                Role = LinkMemberRole.Self
            ElseIf CleanIp = ExpectedHostIp OrElse CleanIp = LinkModels.LinkLegacyHostVirtualIp OrElse (HasMeta AndAlso IsHostMeta) Then
                Role = LinkMemberRole.Host
            ElseIf HasMeta AndAlso Not IsHostMeta Then
                Role = LinkMemberRole.Member
            ElseIf CleanIp.StartsWith("10.114.114.", StringComparison.Ordinal) Then
                Role = LinkMemberRole.Member
            Else
                Role = LinkMemberRole.RelayNode
            End If

            Dim Nat As LinkNatType = LinkNatType.Unknown
            Dim NatText As String = If(Info("nat_type")?.ToString(), "")
            If Not [Enum].TryParse(NatText, True, Nat) Then Nat = LinkNatType.Unknown

            Result.Add(New LinkMemberInfo With {
                .DisplayName = If(String.IsNullOrWhiteSpace(DisplayName), RawHost, DisplayName),
                .RawHostName = RawHost,
                .VirtualIpv4 = CleanIp,
                .Role = Role,
                .PingMs = Math.Max(0, PingMs),
                .IsRelay = Cost.IndexOf("relay", StringComparison.OrdinalIgnoreCase) >= 0,
                .NatType = Nat,
                .Protocol = Protocol,
                .BridgePort = BridgePort,
                .DeviceId = DeviceId,
                .AccountKind = AccountKind
            })
        Next
        ApplyDuplicateNameFlags(Result)
        Return Result
    End Function

    ''' <summary>检测房间内非中继成员是否重名（忽略大小写，与 Minecraft 用户名冲突规则一致）。</summary>
    Public Sub ApplyDuplicateNameFlags(Members As IList(Of LinkMemberInfo))
        If Members Is Nothing Then Return
        Dim Counts As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)
        For Each M As LinkMemberInfo In Members
            If M Is Nothing OrElse M.Role = LinkMemberRole.RelayNode Then Continue For
            M.IsNameDuplicate = False
            Dim Key As String = If(M.DisplayName, "").Trim()
            If Key.Length = 0 Then Continue For
            If Counts.ContainsKey(Key) Then
                Counts(Key) += 1
            Else
                Counts(Key) = 1
            End If
        Next
        For Each M As LinkMemberInfo In Members
            If M Is Nothing OrElse M.Role = LinkMemberRole.RelayNode Then Continue For
            Dim Key As String = If(M.DisplayName, "").Trim()
            If Key.Length > 0 AndAlso Counts.ContainsKey(Key) AndAlso Counts(Key) >= 2 Then
                M.IsNameDuplicate = True
            End If
        Next
    End Sub

    ''' <summary>根据启动器当前登录状态解析联机昵称与账号类型（正版/离线/外置）。</summary>
    Public Sub ResolvePlayerIdentity(CustomDisplayName As String,
                                     LoginType As McLoginType,
                                     MsName As String,
                                     LegacyRaw As String,
                                     AuthName As String,
                                     NideName As String,
                                     ByRef FinalName As String,
                                     ByRef Kind As LinkAccountKind)
        Dim LegacyName As String = ""
        If Not String.IsNullOrWhiteSpace(LegacyRaw) Then
            LegacyName = LegacyRaw.Split("¨"c).Select(Function(s) s.Trim()).FirstOrDefault(Function(s) s.Length > 0)
            If LegacyName Is Nothing Then LegacyName = ""
        End If
        Dim CleanMs As String = If(MsName, "").Trim()
        Dim CleanAuth As String = If(AuthName, "").Trim()
        Dim CleanNide As String = If(NideName, "").Trim()

        Dim AccountName As String = ""
        Kind = LinkAccountKind.Unknown

        Select Case LoginType
            Case McLoginType.Ms
                If CleanMs.Length > 0 Then AccountName = CleanMs : Kind = LinkAccountKind.Microsoft
            Case McLoginType.Legacy
                If LegacyName.Length > 0 Then AccountName = LegacyName : Kind = LinkAccountKind.Offline
            Case McLoginType.Auth
                If CleanAuth.Length > 0 Then AccountName = CleanAuth : Kind = LinkAccountKind.ThirdParty
            Case McLoginType.Nide
                If CleanNide.Length > 0 Then AccountName = CleanNide : Kind = LinkAccountKind.ThirdParty
        End Select

        If AccountName.Length = 0 Then
            If CleanMs.Length > 0 Then
                AccountName = CleanMs : Kind = LinkAccountKind.Microsoft
            ElseIf CleanAuth.Length > 0 Then
                AccountName = CleanAuth : Kind = LinkAccountKind.ThirdParty
            ElseIf CleanNide.Length > 0 Then
                AccountName = CleanNide : Kind = LinkAccountKind.ThirdParty
            ElseIf LegacyName.Length > 0 Then
                AccountName = LegacyName : Kind = LinkAccountKind.Offline
            End If
        End If

        FinalName = If(Not String.IsNullOrWhiteSpace(CustomDisplayName), CustomDisplayName.Trim(), AccountName)
    End Sub

    Private Function StripCidr(IpText As String) As String
        If String.IsNullOrWhiteSpace(IpText) Then Return ""
        Dim Slash As Integer = IpText.IndexOf("/"c)
        If Slash > 0 Then Return IpText.Substring(0, Slash).Trim()
        Return IpText.Trim()
    End Function

    ''' <summary>解压下载好的 EasyTier 压缩包并部署可执行文件。</summary>
    Public Sub ExtractEasyTierArchive(ZipPath As String, TargetDir As String, TempExtractDir As String)
        If Directory.Exists(TempExtractDir) Then Directory.Delete(TempExtractDir, True)
        Directory.CreateDirectory(TempExtractDir)
        ZipFile.ExtractToDirectory(ZipPath, TempExtractDir)
        Dim SrcDirs As String() = Directory.GetDirectories(TempExtractDir)
        Dim SrcDir As String = If(SrcDirs.Length > 0, SrcDirs(0), TempExtractDir)
        Directory.CreateDirectory(TargetDir)
        For Each SrcFile As String In Directory.GetFiles(SrcDir, "*", SearchOption.AllDirectories)
            Dim RelativePath As String = SrcFile.Substring(SrcDir.Length).TrimStart("\"c, "/"c)
            Dim DestFile As String = Path.Combine(TargetDir, RelativePath)
            Directory.CreateDirectory(Path.GetDirectoryName(DestFile))
            File.Copy(SrcFile, DestFile, True)
        Next
        Dim CoreSrc = Path.Combine(TargetDir, "easytier-core.exe")
        Dim CliSrc = Path.Combine(TargetDir, "easytier-cli.exe")
        If File.Exists(CoreSrc) Then MoveOverwrite(CoreSrc, Path.Combine(TargetDir, "联机模块.exe"))
        If File.Exists(CliSrc) Then MoveOverwrite(CliSrc, Path.Combine(TargetDir, "联机模块 CLI.exe"))
        If File.Exists(ZipPath) Then File.Delete(ZipPath)
        Try
            Directory.Delete(TempExtractDir, True)
        Catch
        End Try
    End Sub

    Private Sub MoveOverwrite(Src As String, Dst As String)
        If File.Exists(Dst) Then File.Delete(Dst)
        File.Move(Src, Dst)
    End Sub

    Public Function RunCliAndGetOutput(FileName As String, Arguments As String, TimeoutMs As Integer) As String
        Dim Info As New ProcessStartInfo With {
            .FileName = FileName,
            .Arguments = Arguments,
            .UseShellExecute = False,
            .CreateNoWindow = True,
            .RedirectStandardOutput = True,
            .RedirectStandardError = True,
            .StandardOutputEncoding = Encoding.UTF8,
            .StandardErrorEncoding = Encoding.UTF8
        }
        Using Proc As Process = Process.Start(Info)
            Dim OutTask = Proc.StandardOutput.ReadToEndAsync()
            Dim ErrTask = Proc.StandardError.ReadToEndAsync()
            If Not Proc.WaitForExit(TimeoutMs) Then
                Try
                    Proc.Kill()
                Catch
                End Try
                Throw New TimeoutException($"CLI 超时（{TimeoutMs}ms）")
            End If
            Dim Output As String = If(OutTask.Wait(1000), OutTask.Result, "")
            Dim ErrText As String = If(ErrTask.Wait(1000), ErrTask.Result, "")
            If Not String.IsNullOrWhiteSpace(ErrText) Then Logger.Warn($"CLI stderr：{ErrText}")
            Return Output
        End Using
    End Function

    Public Function IsCurrentProcessAdmin() As Boolean
        Try
            Dim Id = WindowsIdentity.GetCurrent()
            Return New WindowsPrincipal(Id).IsInRole(WindowsBuiltInRole.Administrator)
        Catch
            Return False
        End Try
    End Function

    Public ReadOnly Property IsProcessRunning As Boolean
        Get
            Try
                Return ProcessCore IsNot Nothing AndAlso Not ProcessCore.HasExited
            Catch
                Return False
            End Try
        End Get
    End Property

    ''' <summary>对命令行日志脱敏，将默认/隐藏节点的明文地址替换为「[默认节点]」。</summary>
    Public Function RedactArgumentsForLog(Arguments As String, HiddenUrls As IEnumerable(Of String)) As String
        If String.IsNullOrEmpty(Arguments) OrElse HiddenUrls Is Nothing Then Return Arguments
        Dim Safe As String = Arguments
        For Each Url As String In HiddenUrls
            If String.IsNullOrWhiteSpace(Url) Then Continue For
            Safe = Safe.Replace(Url, "[默认节点]")
            Dim Scheme As String = Nothing, Host As String = Nothing, Port As Integer = 0, IsIpv6 As Boolean = False
            If LinkEndpoint.TryParse(Url, Scheme, Host, Port, IsIpv6) Then
                Safe = Safe.Replace(LinkEndpoint.FormatEndpoint(Host, Port), "[默认节点]")
                If Not String.IsNullOrEmpty(Host) Then Safe = Safe.Replace(Host, "[默认节点]")
            End If
        Next
        Return Safe
    End Function

    ''' <summary>
    ''' 提取异常链中最适合展示给用户的错误原因（优先提取带 `$` 前缀的业务错误，去掉外层“启动通道失败”等包装）。
    ''' </summary>
    Public Function ExtractUserErrorMessage(Ex As Exception) As String
        If Ex Is Nothing Then Return "未知错误"
        Dim Cur As Exception = Ex
        Dim DollarMsg As String = Nothing
        Dim LastMsg As String = Nothing
        While Cur IsNot Nothing
            Dim M As String = Cur.Message
            If Not String.IsNullOrWhiteSpace(M) Then
                If M.StartsWith("$", StringComparison.Ordinal) Then
                    DollarMsg = M.Substring(1).Trim()
                End If
                LastMsg = M.Trim()
            End If
            Cur = Cur.InnerException
        End While
        If Not String.IsNullOrEmpty(DollarMsg) Then Return DollarMsg
        If Not String.IsNullOrEmpty(LastMsg) Then Return LastMsg
        Return "未知错误"
    End Function

    ''' <summary>启动 EasyTier 内核（非管理员 TUN 时走提权脚本兜底）。</summary>
    Public Sub StartCoreProcess(Arguments As String, IsTun As Boolean, OnLogLine As Action(Of String), Optional HiddenUrls As IEnumerable(Of String) = Nothing)
        Dim Dir As String = GetEasyTierDir()
        If IsTun AndAlso Not IsCurrentProcessAdmin() Then
            StartProcessElevated(Dir, Arguments, OnLogLine, HiddenUrls)
            Return
        End If
        Dim Info As New ProcessStartInfo With {
            .FileName = Path.Combine(Dir, "联机模块.exe"),
            .Arguments = Arguments,
            .UseShellExecute = False,
            .CreateNoWindow = True,
            .RedirectStandardOutput = True,
            .RedirectStandardError = True,
            .StandardOutputEncoding = Encoding.UTF8,
            .StandardErrorEncoding = Encoding.UTF8
        }
        Logger.Info($"启动 EasyTier：{RedactArgumentsForLog(Arguments, HiddenUrls)}")
        ProcessCore = New Process With {.StartInfo = Info}
        ProcessOutputHandle = New AutoResetEvent(False)
        ProcessErrorHandle = New AutoResetEvent(False)
        AddHandler ProcessCore.OutputDataReceived, Sub(s, e)
                                                       If e.Data Is Nothing Then
                                                           Try
                                                               ProcessOutputHandle?.Set()
                                                           Catch
                                                           End Try
                                                           Return
                                                       End If
                                                       OnLogLine?.Invoke(e.Data)
                                                   End Sub
        AddHandler ProcessCore.ErrorDataReceived, Sub(s, e)
                                                      If e.Data Is Nothing Then
                                                          Try
                                                              ProcessErrorHandle?.Set()
                                                          Catch
                                                          End Try
                                                          Return
                                                      End If
                                                      OnLogLine?.Invoke(e.Data)
                                                  End Sub
        ProcessCore.Start()
        ProcessCore.BeginOutputReadLine()
        ProcessCore.BeginErrorReadLine()
    End Sub

    Private Sub StartProcessElevated(Dir As String, Arguments As String, OnLogLine As Action(Of String), Optional HiddenUrls As IEnumerable(Of String) = Nothing)
        Dim ExePath As String = Path.Combine(Dir, "联机模块.exe")
        TunLogFile = Path.Combine(Dir, "link-console.log")
        TunLogOffset = 0
        Try
            If File.Exists(TunLogFile) Then File.Delete(TunLogFile)
        Catch
        End Try
        Dim ScriptPath As String = Path.Combine(Dir, "link-elevated.cmd")
        Dim Script As String = "@echo off" & vbCrLf &
            "chcp 65001 >nul" & vbCrLf &
            "cd /d ""%~dp0""" & vbCrLf &
            """" & ExePath & """ " & Arguments & " > """ & TunLogFile & """ 2>&1" & vbCrLf
        File.WriteAllText(ScriptPath, Script, New UTF8Encoding(False))
        Dim Info As New ProcessStartInfo With {
            .FileName = "cmd.exe",
            .Arguments = "/c """"" & ScriptPath & """""",
            .UseShellExecute = True,
            .Verb = "runas",
            .WindowStyle = ProcessWindowStyle.Hidden,
            .WorkingDirectory = Dir
        }
        Logger.Info($"以管理员权限启动 EasyTier：{RedactArgumentsForLog(Arguments, HiddenUrls)}")
        ProcessCore = Process.Start(Info)
        StartTunLogPump(OnLogLine)
    End Sub

    Private Sub StartTunLogPump(OnLogLine As Action(Of String))
        StopTunLogPump()
        TunLogCts = New CancellationTokenSource()
        Dim Token As CancellationToken = TunLogCts.Token
        Dim PumpThread As New Thread(
            Sub()
                While Not Token.IsCancellationRequested AndAlso IsProcessRunning
                    Try
                        If TunLogFile IsNot Nothing AndAlso File.Exists(TunLogFile) Then
                            Using Fs As New FileStream(TunLogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
                                Fs.Seek(TunLogOffset, SeekOrigin.Begin)
                                Using Reader As New StreamReader(Fs, Encoding.UTF8)
                                    Dim Text As String = Reader.ReadToEnd()
                                    TunLogOffset = Fs.Position
                                    For Each Line As String In Text.Split({ControlChars.Cr, ControlChars.Lf}, StringSplitOptions.RemoveEmptyEntries)
                                        OnLogLine?.Invoke(Line)
                                    Next
                                End Using
                            End Using
                        End If
                    Catch
                    End Try
                    Thread.Sleep(300)
                End While
            End Sub) With {.IsBackground = True, .Name = "Link Tun Log Pump"}
        PumpThread.Start()
    End Sub

    Private Sub StopTunLogPump()
        Try
            TunLogCts?.Cancel()
            TunLogCts?.Dispose()
        Catch
        End Try
        TunLogCts = Nothing
        TunLogFile = Nothing
        TunLogOffset = 0
    End Sub

    ''' <summary>彻底停止 EasyTier 内核进程（兼容提权 cmd 包装的子进程）。</summary>
    Public Sub StopAllProcesses()
        Try
            StopTunLogPump()
            ' 先结束由自身启动的句柄（含子进程树）
            If ProcessCore IsNot Nothing Then
                Dim ParentPid As Integer = -1
                Try
                    ParentPid = ProcessCore.Id
                    If Not ProcessCore.HasExited Then
                        KillProcessTreeBestEffort(ParentPid)
                    End If
                Catch
                End Try
                Try
                    ProcessCore.Close()
                Catch
                End Try
                ProcessCore = Nothing
            End If
            ' 再清理可能残留的同名联机模块进程
            For Each Proc As Process In Process.GetProcesses()
                Try
                    If Proc.ProcessName = "联机模块" OrElse Proc.ProcessName = "联机模块 CLI" Then
                        Proc.Kill()
                        Proc.WaitForExit(1000)
                    End If
                Catch
                Finally
                    Try
                        Proc.Dispose()
                    Catch
                    End Try
                End Try
            Next
            ProcessOutputHandle?.Dispose()
            ProcessErrorHandle?.Dispose()
            ProcessOutputHandle = Nothing
            ProcessErrorHandle = Nothing
        Catch ex As Exception
            Logger.Warn(ex, "停止联机模块失败")
        End Try
    End Sub

    Private Sub KillProcessTreeBestEffort(Pid As Integer)
        Try
            Dim Psi As New ProcessStartInfo With {
                .FileName = "taskkill.exe",
                .Arguments = $"/PID {Pid} /T /F",
                .UseShellExecute = False,
                .CreateNoWindow = True,
                .WindowStyle = ProcessWindowStyle.Hidden
            }
            Using Killer As Process = Process.Start(Psi)
                Killer?.WaitForExit(2000)
            End Using
        Catch
            Try
                Using Target As Process = Process.GetProcessById(Pid)
                    Target.Kill()
                End Using
            Catch
            End Try
        End Try
    End Sub

    ''' <summary>检测指定 IPv4 虚拟地址是否已绑定到活跃网卡。</summary>
    Public Function IsTunAdapterReady(ExpectedIpv4 As String) As Boolean
        If String.IsNullOrEmpty(ExpectedIpv4) Then Return False
        Try
            For Each Nic As NetworkInterface In NetworkInterface.GetAllNetworkInterfaces()
                If Nic.OperationalStatus <> OperationalStatus.Up Then Continue For
                For Each Addr As UnicastIPAddressInformation In Nic.GetIPProperties().UnicastAddresses
                    If Addr.Address.AddressFamily = AddressFamily.InterNetwork AndAlso Addr.Address.ToString() = ExpectedIpv4 Then Return True
                Next
            Next
        Catch
        End Try
        Return False
    End Function

    Public Function IsLocalPortListening(Port As Integer) As Boolean
        Try
            Return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(Function(e) e.Port = Port)
        Catch
            Return True
        End Try
    End Function

    Public Function WaitPortListening(Port As Integer, TimeoutMs As Integer) As Boolean
        Dim Sw = Stopwatch.StartNew()
        Do
            If IsLocalPortListening(Port) Then Return True
            If Sw.ElapsedMilliseconds >= TimeoutMs Then Return False
            Thread.Sleep(100)
        Loop
    End Function

    Public Function CanReachTcp(Host As String, Port As Integer, TimeoutMs As Integer) As Boolean
        Try
            Using Client As New TcpClient()
                Dim TaskConn = Client.ConnectAsync(Host, Port)
                If Not TaskConn.Wait(TimeoutMs) Then Return False
                Return Client.Connected
            End Using
        Catch
            Return False
        End Try
    End Function

    Public Function CanBindPort(Port As Integer) As Boolean
        Dim Listener As TcpListener = Nothing
        Try
            Listener = New TcpListener(IPAddress.Any, Port)
            Listener.Start()
            Listener.Stop()
        Catch
            Return False
        End Try
        Try
            Using Udp As New UdpClient(Port)
            End Using
        Catch
            Return False
        End Try
        Return True
    End Function

    ''' <summary>挑选若干连续可同时绑定 TCP + UDP 的空闲端口。</summary>
    Public Function PickBindablePorts(Count As Integer, ParamArray Excludes As Integer()) As List(Of Integer)
        Dim Used As New HashSet(Of Integer)(Excludes)
        Try
            For Each P In GetUsedPorts()
                Used.Add(P)
            Next
        Catch
        End Try
        Dim StartPort As Integer = RandomInteger(20000, 32000)
        For Offset As Integer = 0 To 19000
            Dim First As Integer = StartPort + Offset
            If First + Count - 1 > 65535 Then Exit For
            Dim Candidate = Enumerable.Range(First, Count).ToList()
            If Candidate.Any(Function(p) Used.Contains(p)) Then Continue For
            If Candidate.Any(Function(p) Not CanBindPort(p)) Then Continue For
            Return Candidate
        Next
        Return FindFreePorts(Count, Excludes)
    End Function

    ''' <summary>挑选单个可绑定端口，优先使用 PreferredPort。</summary>
    Public Function PickPreferredOrFreePort(PreferredPort As Integer) As Integer
        If PreferredPort >= 1024 AndAlso PreferredPort <= 65535 AndAlso CanBindPort(PreferredPort) Then Return PreferredPort
        Return PickBindablePorts(1)(0)
    End Function

    ''' <summary>自建简易 STUN 探测（用于诊断或 EasyTier 未上报 NAT 类型时补充）。</summary>
    Public Function ProbeNatByStun() As String
        Dim Servers As String() = {"stun.miwifi.com:3478", "stun.hitv.com:3478", "stun.cloudflare.com:3478"}
        Dim Mapped As New List(Of String)
        For Each Server As String In Servers
            Dim One As String = TryStunQuery(Server)
            If One IsNot Nothing AndAlso Not Mapped.Contains(One) Then Mapped.Add(One)
            If Mapped.Count >= 2 Then Exit For
        Next
        If Mapped.Count = 0 Then Return "未知（UDP 受限或 STUN 超时）"
        If Mapped.Count = 1 Then Return $"锥形 NAT（单一映射）"
        Dim PortA As String = Mapped(0).Split(":"c).Last()
        Dim PortB As String = Mapped(1).Split(":"c).Last()
        If PortA = PortB Then Return "锥形 NAT（可打洞）"
        Return "对称型 NAT（建议走跳板或 IPv6）"
    End Function

    Private Function TryStunQuery(Server As String) As String
        Try
            Dim Parts As String() = Server.Split(":"c)
            Dim Host As String = Parts(0)
            Dim Port As Integer = If(Parts.Length > 1, Integer.Parse(Parts(1), CultureInfo.InvariantCulture), 3478)
            Using Client As New UdpClient()
                Client.Client.ReceiveTimeout = 1200
                Client.Connect(Host, Port)
                Dim TxId As Byte() = Guid.NewGuid().ToByteArray()
                Dim Request(19) As Byte
                Request(0) = 0 : Request(1) = 1
                Request(4) = &H21 : Request(5) = &H12 : Request(6) = &HA4 : Request(7) = &H42
                Array.Copy(TxId, 0, Request, 8, 12)
                Client.Send(Request, Request.Length)
                Dim Remote As New IPEndPoint(IPAddress.Any, 0)
                Dim Response As Byte() = Client.Receive(Remote)
                If Response.Length < 20 OrElse Response(0) <> 1 OrElse Response(1) <> 1 Then Return Nothing
                For i As Integer = 0 To 11
                    If Response(8 + i) <> TxId(i) Then Return Nothing
                Next
                Dim Limit As Integer = Math.Min(Response.Length, 20 + (CInt(Response(2)) << 8) + Response(3))
                Dim Offset As Integer = 20
                Do While Offset + 4 <= Limit
                    Dim AttrType As Integer = (CInt(Response(Offset)) << 8) + Response(Offset + 1)
                    Dim AttrLen As Integer = (CInt(Response(Offset + 2)) << 8) + Response(Offset + 3)
                    Dim ValueStart As Integer = Offset + 4
                    If ValueStart + AttrLen > Response.Length Then Exit Do
                    If (AttrType = &H20 OrElse AttrType = &H1) AndAlso AttrLen >= 8 AndAlso Response(ValueStart + 1) = 1 Then
                        Dim MappedPort As Integer = (CInt(Response(ValueStart + 2)) << 8) + Response(ValueStart + 3)
                        If AttrType = &H20 Then MappedPort = MappedPort Xor &H2112
                        Dim Mask As Byte() = If(AttrType = &H20, New Byte() {&H21, &H12, &HA4, &H42}, New Byte() {0, 0, 0, 0})
                        Dim IpBytes(3) As Byte
                        For k As Integer = 0 To 3
                            IpBytes(k) = Response(ValueStart + 4 + k) Xor Mask(k)
                        Next
                        Return $"{New IPAddress(IpBytes)}:{MappedPort}"
                    End If
                    Offset = ValueStart + AttrLen + ((4 - (AttrLen Mod 4)) Mod 4)
                Loop
            End Using
        Catch
        End Try
        Return Nothing
    End Function

    ''' <summary>生成精简可读的联机诊断报告。</summary>
    Public Function BuildDiagnosisReport(Ctx As LinkSessionContext) As String
        Dim Sb As New StringBuilder()
        Sb.AppendLine("PCL Harness 联机诊断")
        Sb.AppendLine($"时间：{Now:yyyy-MM-dd HH:mm:ss}")
        Sb.AppendLine($"版本：{VersionBaseName} ({VersionCode})")
        If Ctx Is Nothing Then
            Sb.AppendLine("当前不在房间中")
            Return Sb.ToString()
        End If
        Dim IsTun As Boolean = (Ctx.DriveMode = LinkDriveMode.VirtualLanTun)
        Dim GamePort As Integer = If(Ctx.ManualPort > 0, Ctx.ManualPort, If(Ctx.ActiveMcGame IsNot Nothing, Ctx.ActiveMcGame.Port, 0))
        Sb.AppendLine()
        Sb.AppendLine($"角色：{If(Ctx.IsHost, "房主", "成员")} | 模式：{Ctx.ConnectionMode} | 驱动：{If(IsTun, "TUN", "MC 专享")}")
        Sb.AppendLine($"网络名：{Ctx.NetworkName} | 虚拟 IP：{If(String.IsNullOrEmpty(Ctx.SelfVirtualIp), "未分配", Ctx.SelfVirtualIp)}")
        Sb.AppendLine($"桥接端口：{Ctx.BridgePort} | 游戏端口：{If(GamePort > 0, GamePort.ToString(), "待捕获")}")
        Sb.AppendLine($"EasyTier 监听：{Ctx.DirectListenPort} ({If(Ctx.DirectListenPort > 0 AndAlso IsLocalPortListening(Ctx.DirectListenPort), "监听中", "未监听")})")
        Sb.AppendLine($"管理员权限：{If(IsCurrentProcessAdmin(), "是", "否")}")
        Sb.AppendLine($"NAT：{If(Ctx.SelfNatType <> LinkNatType.Unknown AndAlso Ctx.SelfNatType <> LinkNatType.Pending, LinkModels.DescribeNat(Ctx.SelfNatType), If(String.IsNullOrEmpty(Ctx.StunNatSummary), ProbeNatByStun(), Ctx.StunNatSummary))}")
        Sb.AppendLine($"节点源：{Ctx.NodeSourceLabel} ({Ctx.SelectedNodes.Count} 个)")
        For Each N As LinkNodeEntry In Ctx.SelectedNodes.Take(3)
            Dim LatText As String = If(N.LatencyMs >= 0, $"{N.LatencyMs} ms", "未测")
            Sb.AppendLine($"  · {If(String.IsNullOrWhiteSpace(N.Name), "官方节点", N.Name)} ({LatText})")
        Next
        If Not String.IsNullOrEmpty(Ctx.GlobalIpv6Endpoint) Then Sb.AppendLine($"IPv6 端点：已就绪（{ModUpnp.MaskIp(ExtractHostOnly(Ctx.GlobalIpv6Endpoint))}）")
        If Not String.IsNullOrEmpty(Ctx.UpnpPublicEndpoint) Then Sb.AppendLine($"UPnP 映射：已就绪（{ModUpnp.MaskIp(ExtractHostOnly(Ctx.UpnpPublicEndpoint))}）")
        Sb.AppendLine()
        Sb.AppendLine($"在线成员（{Ctx.Members.Where(Function(m) m.Role <> LinkMemberRole.RelayNode).Count()}）：")
        For Each M As LinkMemberInfo In Ctx.Members
            Dim KindTag As String = LinkModels.DescribeAccountKind(M.AccountKind)
            Dim TagText As String = If(KindTag.Length > 0, $" [{KindTag}]", "") & If(M.IsNameDuplicate, " [撞名]", "")
            Sb.AppendLine($"- {M.Role} | {M.DisplayName}{TagText} | {M.VirtualIpv4} | {If(M.IsRelay, "中继", "P2P")} | {M.PingMs:0.0} ms | {LinkModels.DescribeNat(M.NatType)}")
        Next
        If IsTun AndAlso GamePort > 0 Then
            Sb.AppendLine()
            If Ctx.IsHost Then
                Sb.AppendLine($"本机游戏端口 {GamePort}：{If(IsLocalPortListening(GamePort), "已监听", "未监听")}")
            Else
                Sb.AppendLine($"到房主 {Ctx.HostVirtualIp}:{GamePort}：{If(CanReachTcp(Ctx.HostVirtualIp, GamePort, 1500), "可达", "不可达")}")
            End If
        End If
        Sb.AppendLine()
        Sb.AppendLine("近期日志：")
        Dim Logs = GetRecentLogs(20)
        If Logs.Length = 0 Then
            Sb.AppendLine("（无）")
        Else
            For Each L As String In Logs
                Sb.AppendLine(L)
            Next
        End If
        Return Sb.ToString()
    End Function

    Private Function ExtractHostOnly(Endpoint As String) As String
        Dim Scheme As String = Nothing, Host As String = Nothing, Port As Integer = 0, IsIpv6 As Boolean = False
        If LinkEndpoint.TryParse(Endpoint, Scheme, Host, Port, IsIpv6) Then Return Host
        Return ""
    End Function

    Public Function GetAddressFilePath() As String
        Return Path.Combine(Paths.AppDataThenName, LinkAddressFileName)
    End Function

    ''' <summary>写入仅当前用户可读的本机联机地址文件（退出即删除）。</summary>
    Public Sub WriteAddressFile(Ctx As LinkSessionContext, InviteText As String)
        If Ctx Is Nothing OrElse Not Ctx.IsHost Then Return
        Try
            Dim LanIp As String = ModUpnp.GetLanIPv4()
            If String.IsNullOrEmpty(LanIp) Then LanIp = "127.0.0.1"
            Dim WanIp As String = "", WanPort As Integer = 0
            If Not String.IsNullOrEmpty(Ctx.UpnpPublicEndpoint) Then
                Dim S As String = Nothing, H As String = Nothing, P As Integer = 0, V6 As Boolean = False
                If LinkEndpoint.TryParse(Ctx.UpnpPublicEndpoint, S, H, P, V6) Then
                    WanIp = H : WanPort = P
                End If
            End If
            Dim Payload As New JObject From {
                {"lan", New JObject From {{"ip", LanIp}, {"port", Ctx.DirectListenPort}, {"invite", InviteText}}},
                {"wan", New JObject From {{"ip", WanIp}, {"port", If(WanPort > 0, CType(WanPort, JToken), JValue.CreateNull())}, {"mapped", Not String.IsNullOrEmpty(Ctx.UpnpPublicEndpoint)}}},
                {"ipv6", If(Ctx.GlobalIpv6Endpoint, "")},
                {"public_ip", If(Ctx.DetectedPublicIp, "")},
                {"bridge_port", Ctx.BridgePort},
                {"updated", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)}
            }
            Dim Target As String = GetAddressFilePath()
            File.WriteAllText(Target, Payload.ToString(Newtonsoft.Json.Formatting.Indented), New UTF8Encoding(False))
            Dim Acl As New FileSecurity()
            Acl.SetAccessRuleProtection(True, False)
            Acl.AddAccessRule(New FileSystemAccessRule(WindowsIdentity.GetCurrent().Name, FileSystemRights.FullControl, AccessControlType.Allow))
            File.SetAccessControl(Target, Acl)
        Catch ex As Exception
            Logger.Warn(ex, "写入联机地址文件失败")
        End Try
    End Sub

    Public Sub DeleteAddressFile()
        Try
            Dim Target As String = GetAddressFilePath()
            If File.Exists(Target) Then File.Delete(Target)
        Catch ex As Exception
            Logger.Warn(ex, "删除联机地址文件失败")
        End Try
    End Sub

End Module
