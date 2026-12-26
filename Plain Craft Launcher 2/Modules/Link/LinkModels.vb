Imports System.Globalization
Imports System.Net
Imports System.Net.Sockets
Imports System.Text
Imports System.Text.RegularExpressions
Imports Newtonsoft.Json
Imports Newtonsoft.Json.Linq

''' <summary>
''' 联机模块核心常量、枚举、数据模型、端点解析与邀请码编解码（纯逻辑，无 UI 依赖）。
''' </summary>
Public Module LinkModels

    ''' <summary>房主在虚拟网络中的统一虚拟 IPv4（--no-tun 与 TUN 保持一致）。</summary>
    Public Const LinkHostVirtualIp As String = "10.114.114.1"

    ''' <summary>遗留版本房主虚拟 IPv4，仅用于旧版客户端兼容识别。</summary>
    Public Const LinkLegacyHostVirtualIp As String = "10.114.114.114"

    ''' <summary>MC 局域网自动桥接默认本地监听端口。</summary>
    Public Const LinkDefaultBridgePort As Integer = 25500

    ''' <summary>内置默认 EasyTier 版本号（无远程清单时的兜底值）。</summary>
    Public Const LinkDefaultEasyTierVersion As Integer = 264

    ''' <summary>旧版邀请码协议版本。</summary>
    Public Const LinkLegacyInviteVersion As Integer = 2

    ''' <summary>新版好友网络分享口令前缀。</summary>
    Public Const LinkFriendTokenPrefix As String = "PHR1:"

    ''' <summary>内置默认 EasyTier 下载镜像（已剔除失效镜像）。</summary>
    Public ReadOnly LinkDefaultDownloads As String() = {
        "https://gh-proxy.com/https://github.com/EasyTier/EasyTier/releases/download/v2.6.4/easytier-windows-{arch}-v2.6.4.zip",
        "https://github.com/EasyTier/EasyTier/releases/download/v2.6.4/easytier-windows-{arch}-v2.6.4.zip"
    }

    ''' <summary>默认官方节点清单地址（按优先级回退）。</summary>
    Public ReadOnly LinkDefaultNodeIndexUrls As String() = {
        "https://badqf.github.io/PCL-Harness/link-nodes.json",
        "https://gh-proxy.com/https://raw.githubusercontent.com/Badqf/PCL-Harness/main/site/link-nodes.json",
        "https://raw.githubusercontent.com/Badqf/PCL-Harness/main/site/link-nodes.json"
    }

    ''' <summary>内置默认兜底节点（远程清单与缓存均不可达时使用；对用户隐藏地址）。</summary>
    Public Function CreateBuiltinFallbackNodes() As List(Of LinkNodeEntry)
        Return New List(Of LinkNodeEntry) From {
            New LinkNodeEntry With {
                .Id = "cn-hz-builtin",
                .Name = "官方默认节点（杭州）",
                .Url = "tcp://47.114.49.61:11010",
                .Region = "CN-HZ",
                .AllowRelay = True,
                .Enabled = True,
                .HideAddress = True,
                .LatencyMs = -1
            }
        }
    End Function

    Public Enum LinkConnectionMode
        ''' <summary>自动：自定义节点优先，否则使用远程节点并发测速，STUN 打洞 + 必要时中继。</summary>
        Auto = 0
        ''' <summary>零服务器纯直连：局域网 / 公网 IPv6 / UPnP。</summary>
        DirectOnly = 1
        ''' <summary>仅使用用户自定义节点。</summary>
        CustomNodeOnly = 2
        ''' <summary>强制跳板中继：禁用 P2P，适合网络调试与强 NAT 兜底。</summary>
        ForceRelay = 3
    End Enum

    Public Enum LinkDriveMode
        ''' <summary>MC 专享（--no-tun，免管理员）。</summary>
        McNoTun = 0
        ''' <summary>虚拟局域网（TUN，支持任意游戏，需管理员）。</summary>
        VirtualLanTun = 1
    End Enum

    Public Enum LinkMemberRole
        Self = 0
        Host = 1
        Member = 2
        RelayNode = 3
    End Enum

    Public Enum LinkNatType
        Unknown = 0
        OpenInternet = 1
        NoPAT = 2
        FullCone = 3
        Restricted = 4
        PortRestricted = 5
        Symmetric = 6
        SymUdpFirewall = 7
        SymmetricEasyInc = 8
        SymmetricEasyDec = 9
        Pending = 10
    End Enum

    Public Enum LinkAccountKind
        Unknown = 0
        Microsoft = 1
        Offline = 2
        ThirdParty = 3
    End Enum

    Public Function DescribeAccountKind(Kind As LinkAccountKind) As String
        Select Case Kind
            Case LinkAccountKind.Microsoft : Return "正版"
            Case LinkAccountKind.Offline : Return "离线"
            Case LinkAccountKind.ThirdParty : Return "外置"
            Case Else : Return ""
        End Select
    End Function

    ''' <summary>Radmin 风格常驻好友网络条目。</summary>
    Public Class LinkSavedRoom
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = ""
        Public Property NetworkName As String = ""
        Public Property NetworkSecret As String = ""
        Public Property PreferHost As Boolean = True
        Public Property DriveMode As LinkDriveMode = LinkDriveMode.McNoTun
        Public Property ManualPort As Integer = 0
        Public Property CreatedUtc As String = DateTime.UtcNow.ToString("O")
        Public Property LastUsedUtc As String = ""
    End Class

    ''' <summary>跳板/中继节点条目。</summary>
    Public Class LinkNodeEntry
        Public Property Id As String = ""
        Public Property Name As String = ""
        Public Property Url As String = ""
        Public Property Region As String = ""
        Public Property AllowRelay As Boolean = True
        Public Property Enabled As Boolean = True
        ''' <summary>是否在界面、诊断与日志中隐藏明文地址（官方默认节点为 True）。</summary>
        Public Property HideAddress As Boolean = False
        ''' <summary>TCP 握手延迟（毫秒）；-1 表示未测试或不可达。</summary>
        Public Property LatencyMs As Integer = -1
    End Class

    ''' <summary>在线成员快照。</summary>
    Public Class LinkMemberInfo
        Public Property DisplayName As String = ""
        Public Property RawHostName As String = ""
        Public Property VirtualIpv4 As String = ""
        Public Property Role As LinkMemberRole = LinkMemberRole.Member
        Public Property PingMs As Double = 0
        Public Property IsRelay As Boolean = False
        Public Property NatType As LinkNatType = LinkNatType.Unknown
        Public Property Protocol As String = ""
        Public Property BridgePort As Integer = 0
        Public Property DeviceId As String = ""
        Public Property AccountKind As LinkAccountKind = LinkAccountKind.Unknown
        Public Property IsNameDuplicate As Boolean = False

        Public Overrides Function ToString() As String
            Return $"{Role} - {DisplayName} ({VirtualIpv4}) - {PingMs:0.0}ms [relay={IsRelay}] - NAT {NatType}"
        End Function
    End Class

    ''' <summary>自动捕获的 Minecraft 局域网世界信息。</summary>
    Public Class LinkMcLanGame
        Public Property Motd As String = ""
        Public Property Port As Integer = 0
        Public Property LastSeenUtc As DateTime = DateTime.UtcNow
    End Class

    ''' <summary>解析后的邀请码 / 好友网络口令。</summary>
    Public Class LinkParsedInvite
        Public Property IsFriendRoomToken As Boolean = False
        Public Property RoomName As String = ""
        Public Property NetworkName As String = ""
        Public Property NetworkSecret As String = ""
        Public Property ServerPort As Integer = 0
        Public Property BridgePort As Integer = 0
        Public Property DiscoverNodeId As Integer = -1
        Public Property DirectEndpoints As New List(Of String)
    End Class

    Public Function DescribeNat(Nat As LinkNatType) As String
        Select Case Nat
            Case LinkNatType.Pending : Return "检测中"
            Case LinkNatType.Unknown : Return "未知"
            Case LinkNatType.OpenInternet : Return "公网直连"
            Case LinkNatType.NoPAT : Return "无 PAT"
            Case LinkNatType.FullCone : Return "全锥形"
            Case LinkNatType.Restricted : Return "受限锥形"
            Case LinkNatType.PortRestricted : Return "端口受限"
            Case LinkNatType.Symmetric : Return "对称型"
            Case LinkNatType.SymUdpFirewall : Return "对称防火墙"
            Case LinkNatType.SymmetricEasyInc : Return "对称增量"
            Case LinkNatType.SymmetricEasyDec : Return "对称减量"
            Case Else : Return Nat.ToString()
        End Select
    End Function

End Module

''' <summary>
''' IPv4 / [IPv6]:port / 带协议头 URL 的统一端点解析与分类工具。
''' </summary>
Public Module LinkEndpoint

    Private ReadOnly AllowedSchemes As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase) From {
        "tcp", "udp", "wg", "ws", "wss", "quic", "http", "https"
    }

    ''' <summary>
    ''' 解析端点字符串（支持 1.2.3.4:11010、[2001:db8::1]:11010、tcp://host:port、udp://[2001:db8::1]:11010）。
    ''' </summary>
    Public Function TryParse(Raw As String, ByRef Scheme As String, ByRef Host As String, ByRef Port As Integer, ByRef IsIpv6 As Boolean) As Boolean
        Scheme = ""
        Host = ""
        Port = 0
        IsIpv6 = False
        If String.IsNullOrWhiteSpace(Raw) Then Return False

        Dim Text As String = Raw.Trim()
        Dim SchemeIdx As Integer = Text.IndexOf("://", StringComparison.Ordinal)
        If SchemeIdx >= 0 Then
            Scheme = Text.Substring(0, SchemeIdx).Trim().ToLowerInvariant()
            If Not AllowedSchemes.Contains(Scheme) Then Return False
            Text = Text.Substring(SchemeIdx + 3).Trim()
            Dim SlashIdx As Integer = Text.IndexOf("/"c)
            If SlashIdx >= 0 Then Text = Text.Substring(0, SlashIdx)
        End If

        If Text.Length = 0 Then Return False

        If Text.StartsWith("[", StringComparison.Ordinal) Then
            Dim CloseIdx As Integer = Text.IndexOf("]"c)
            If CloseIdx <= 1 Then Return False
            Host = Text.Substring(1, CloseIdx - 1).Trim()
            Dim Rest As String = Text.Substring(CloseIdx + 1)
            If Not Rest.StartsWith(":", StringComparison.Ordinal) Then Return False
            If Not TryParsePort(Rest.Substring(1), Port) Then Return False
            Dim ParsedAddr As IPAddress = Nothing
            If Not IPAddress.TryParse(Host, ParsedAddr) OrElse ParsedAddr.AddressFamily <> AddressFamily.InterNetworkV6 Then Return False
            Host = ParsedAddr.ToString()
            IsIpv6 = True
            Return True
        End If

        Dim FirstColon As Integer = Text.IndexOf(":"c)
        Dim LastColon As Integer = Text.LastIndexOf(":"c)
        If FirstColon < 0 Then Return False
        ' 多个冒号但无方括号，说明是裸 IPv6 缺端口/格式不合法
        If FirstColon <> LastColon Then Return False

        Host = Text.Substring(0, LastColon).Trim()
        If Host.Length = 0 OrElse Host.Contains(" ") Then Return False
        If Host.Contains("[") OrElse Host.Contains("]") Then Return False
        If Not TryParsePort(Text.Substring(LastColon + 1), Port) Then Return False

        Dim Addr As IPAddress = Nothing
        If IPAddress.TryParse(Host, Addr) Then
            If Addr.AddressFamily = AddressFamily.InterNetworkV6 Then Return False
            Host = Addr.ToString()
        End If
        IsIpv6 = False
        Return True
    End Function

    Private Function TryParsePort(RawPort As String, ByRef Port As Integer) As Boolean
        Port = 0
        If String.IsNullOrWhiteSpace(RawPort) Then Return False
        Dim Value As Integer
        If Not Integer.TryParse(RawPort.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, Value) Then Return False
        If Value < 1 OrElse Value > 65535 Then Return False
        Port = Value
        Return True
    End Function

    ''' <summary>格式化为 host:port，IPv6 自动包裹方括号。</summary>
    Public Function FormatEndpoint(Host As String, Port As Integer) As String
        If String.IsNullOrWhiteSpace(Host) Then Return ""
        Dim Clean As String = Host.Trim().Trim("["c, "]"c)
        Dim Addr As IPAddress = Nothing
        If IPAddress.TryParse(Clean, Addr) AndAlso Addr.AddressFamily = AddressFamily.InterNetworkV6 Then
            Return $"[{Addr}]:{Port}"
        End If
        Return $"{Clean}:{Port}"
    End Function

    ''' <summary>规范化为 scheme://host:port（缺省协议时补 DefaultScheme）；无效返回 Nothing。</summary>
    Public Function NormalizePeerUrl(Raw As String, Optional DefaultScheme As String = "tcp") As String
        Dim Scheme As String = Nothing, Host As String = Nothing, Port As Integer = 0, IsIpv6 As Boolean = False
        If Not TryParse(Raw, Scheme, Host, Port, IsIpv6) Then Return Nothing
        Dim FinalScheme As String = If(String.IsNullOrEmpty(Scheme), DefaultScheme.ToLowerInvariant(), Scheme)
        Return $"{FinalScheme}://{FormatEndpoint(Host, Port)}"
    End Function

    ''' <summary>判断主机名/IP 是否属于私有、回环、链路本地、CGNAT 或保留地址。</summary>
    Public Function IsPrivateOrLinkLocalHost(Host As String) As Boolean
        If String.IsNullOrWhiteSpace(Host) Then Return True
        Dim Clean As String = Host.Trim().Trim("["c, "]"c)
        If Clean.Equals("localhost", StringComparison.OrdinalIgnoreCase) Then Return True

        Dim Addr As IPAddress = Nothing
        If Not IPAddress.TryParse(Clean, Addr) Then Return False ' 域名默认视为公网

        If Addr.AddressFamily = AddressFamily.InterNetwork Then
            Dim B As Byte() = Addr.GetAddressBytes()
            If B(0) = 0 OrElse B(0) = 10 OrElse B(0) = 127 Then Return True
            If B(0) = 169 AndAlso B(1) = 254 Then Return True
            If B(0) = 172 AndAlso B(1) >= 16 AndAlso B(1) <= 31 Then Return True
            If B(0) = 192 AndAlso B(1) = 168 Then Return True
            If B(0) = 100 AndAlso B(1) >= 64 AndAlso B(1) <= 127 Then Return True ' CGNAT
            If B(0) >= 224 Then Return True
            Return False
        End If

        If Addr.AddressFamily = AddressFamily.InterNetworkV6 Then
            If IPAddress.IPv6Loopback.Equals(Addr) OrElse IPAddress.IPv6Any.Equals(Addr) Then Return True
            If Addr.IsIPv6LinkLocal OrElse Addr.IsIPv6SiteLocal OrElse Addr.IsIPv6Multicast Then Return True
            Dim B As Byte() = Addr.GetAddressBytes()
            If (B(0) And &HFE) = &HFC Then Return True ' ULA fc00::/7
            If Addr.IsIPv4MappedToIPv6 Then
                Return IsPrivateOrLinkLocalHost(Addr.MapToIPv4().ToString())
            End If
            Return False
        End If

        Return True
    End Function

    ''' <summary>判断端点字符串（IPv4:port / [IPv6]:port / URL）是否为内网/链路本地。</summary>
    Public Function IsPrivateEndpoint(Endpoint As String) As Boolean
        Dim Scheme As String = Nothing, Host As String = Nothing, Port As Integer = 0, IsIpv6 As Boolean = False
        If Not TryParse(Endpoint, Scheme, Host, Port, IsIpv6) Then Return True
        Return IsPrivateOrLinkLocalHost(Host)
    End Function

End Module

''' <summary>
''' 邀请码 / 好友网络口令编解码，以及 EasyTier 主机名元数据编解码。
''' </summary>
Public Module LinkInviteCodec

    Private Const SafeAlphabet As String = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ"
    Private ReadOnly Rng As New Random()
    Private ReadOnly RngLock As New Object()

    Private Function RandomChars(Length As Integer) As String
        Dim Sb As New StringBuilder(Length)
        SyncLock RngLock
            For i As Integer = 1 To Length
                Sb.Append(SafeAlphabet(Rng.Next(SafeAlphabet.Length)))
            Next
        End SyncLock
        Return Sb.ToString()
    End Function

    ''' <summary>生成一组不含易混淆字符（O/I）的随机网络名与密钥。</summary>
    Public Sub GenerateNetworkCredentials(ByRef NetworkName As String, ByRef NetworkSecret As String, Optional PortHint As Integer = 0)
        If PortHint >= 1 AndAlso PortHint <= 65535 Then
            NetworkName = $"P{PortHint.ToString("X4", CultureInfo.InvariantCulture)}-{RandomChars(5)}"
        Else
            NetworkName = $"PH-{RandomChars(6)}"
        End If
        NetworkSecret = RandomChars(6)
    End Sub

    ''' <summary>编码好友网络分享口令（PHR1:base64url）。</summary>
    Public Function EncodeFriendRoomToken(RoomName As String, NetworkName As String, NetworkSecret As String,
                                          Optional BridgePort As Integer = 0,
                                          Optional DirectEndpoints As IEnumerable(Of String) = Nothing) As String
        Dim Payload As New JObject From {
            {"v", 1},
            {"n", If(RoomName, "").Trim()},
            {"net", If(NetworkName, "").Trim()},
            {"sec", If(NetworkSecret, "").Trim()}
        }
        If BridgePort >= 1 AndAlso BridgePort <= 65535 Then Payload("bp") = BridgePort
        If DirectEndpoints IsNot Nothing Then
            Dim Eps = DirectEndpoints.Where(Function(e) Not String.IsNullOrWhiteSpace(e)).Select(Function(e) e.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            If Eps.Count > 0 Then Payload("ep") = New JArray(Eps)
        End If
        Dim RawBytes As Byte() = Encoding.UTF8.GetBytes(Payload.ToString(Formatting.None))
        Dim B64 As String = Convert.ToBase64String(RawBytes).TrimEnd("="c).Replace("+"c, "-"c).Replace("/"c, "_"c)
        Return LinkModels.LinkFriendTokenPrefix & B64
    End Function

    ''' <summary>编码旧版格式兼容的会话邀请码（Pxxxx-xxxxx-xxxxx-02xxx）。</summary>
    Public Function EncodeLegacyInviteCode(NetworkName As String, NetworkSecret As String,
                                           Optional DiscoverNodeId As Integer = 0) As String
        Dim Id As Integer = If(DiscoverNodeId < 0, 0, DiscoverNodeId)
        Return $"{NetworkName}-{NetworkSecret}-{LinkModels.LinkLegacyInviteVersion.ToString("D2", CultureInfo.InvariantCulture)}{Id.ToString("X3", CultureInfo.InvariantCulture)}"
    End Function

    ''' <summary>从可能包裹了【...】或提示文字的文本中提取核心口令/邀请码。</summary>
    Public Function ExtractEnvelope(Raw As String) As String
        If Raw Is Nothing Then Return ""
        Dim Text As String = Raw.Trim()
        Dim LeftCn As Integer = Text.IndexOf("【"c)
        Dim RightCn As Integer = If(LeftCn >= 0, Text.IndexOf("】"c, LeftCn + 1), -1)
        If LeftCn >= 0 AndAlso RightCn > LeftCn Then
            Text = Text.Substring(LeftCn + 1, RightCn - LeftCn - 1).Trim()
        End If
        ' 支持「PCL好友网络|PHR1:...」前缀
        Dim BarPrefix As String = Text.IndexOf("|" & LinkModels.LinkFriendTokenPrefix, StringComparison.OrdinalIgnoreCase)
        If BarPrefix >= 0 Then
            Text = Text.Substring(BarPrefix + 1).Trim()
        End If
        Return Text
    End Function

    ''' <summary>解析邀请码或好友网络口令（兼容 PHR1、直连 addr|code、旧版 v1/v2）。</summary>
    Public Function TryParseInvite(Raw As String, ByRef Parsed As LinkParsedInvite, ByRef ErrorMessage As String) As Boolean
        Parsed = Nothing
        ErrorMessage = Nothing
        If String.IsNullOrWhiteSpace(Raw) Then
            ErrorMessage = "邀请码为空"
            Return False
        End If

        Dim Text As String = ExtractEnvelope(Raw)
        If Text.Length = 0 Then
            ErrorMessage = "邀请码为空"
            Return False
        End If

        ' 1. 新版好友网络口令 PHR1:...
        If Text.StartsWith(LinkModels.LinkFriendTokenPrefix, StringComparison.OrdinalIgnoreCase) Then
            Return TryParseFriendToken(Text, Parsed, ErrorMessage)
        End If

        ' 2. 旧版直连邀请 addr1,addr2|code
        Dim Endpoints As New List(Of String)
        Dim CodePart As String = Text
        Dim PipeIdx As Integer = Text.IndexOf("|"c)
        If PipeIdx >= 0 Then
            If Text.IndexOf("|"c, PipeIdx + 1) >= 0 Then
                ErrorMessage = "直连邀请格式有误"
                Return False
            End If
            Dim AddrSection As String = Text.Substring(0, PipeIdx).Trim()
            CodePart = Text.Substring(PipeIdx + 1).Trim()
            For Each Item As String In AddrSection.Split(","c)
                Dim One As String = Item.Trim()
                If One.Length = 0 Then Continue For
                Dim Scheme As String = Nothing, Host As String = Nothing, Port As Integer = 0, IsIpv6 As Boolean = False
                If Not LinkEndpoint.TryParse(One, Scheme, Host, Port, IsIpv6) Then
                    ErrorMessage = $"地址格式有误：{One}"
                    Return False
                End If
                Endpoints.Add(LinkEndpoint.FormatEndpoint(Host, Port))
            Next
            If Endpoints.Count = 0 Then
                ErrorMessage = "直连邀请缺少房主地址"
                Return False
            End If
        End If

        ' 3. 旧版 PCL 邀请码
        Dim NormalizedCode As String = FixLegacyCode(CodePart)
        Dim LegacyErr As String = ValidateLegacyCode(NormalizedCode)
        If LegacyErr IsNot Nothing Then
            ErrorMessage = LegacyErr
            Return False
        End If

        Dim Result As New LinkParsedInvite With {
            .IsFriendRoomToken = False,
            .NetworkName = NormalizedCode.Substring(0, 11),
            .NetworkSecret = NormalizedCode.Substring(12, 5),
            .DirectEndpoints = Endpoints
        }
        Dim PortVal As Integer
        If Integer.TryParse(NormalizedCode.Substring(1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, PortVal) Then
            Result.ServerPort = PortVal
            Result.BridgePort = PortVal
        End If
        Dim NodeHex As String = NormalizedCode.Substring(20, 3)
        If NodeHex = "000" Then
            Result.DiscoverNodeId = -2
        Else
            Dim NodeVal As Integer
            If Integer.TryParse(NodeHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, NodeVal) Then
                Result.DiscoverNodeId = NodeVal
            End If
        End If
        Parsed = Result
        Return True
    End Function

    Private Function TryParseFriendToken(Token As String, ByRef Parsed As LinkParsedInvite, ByRef ErrorMessage As String) As Boolean
        Try
            Dim Body As String = Token.Substring(LinkModels.LinkFriendTokenPrefix.Length).Trim()
            If Body.Length = 0 Then
                ErrorMessage = "好友网络口令为空"
                Return False
            End If
            Dim B64 As String = Body.Replace("-"c, "+"c).Replace("_"c, "/"c)
            Select Case B64.Length Mod 4
                Case 2 : B64 &= "=="
                Case 3 : B64 &= "="
                Case 1
                    ErrorMessage = "好友网络口令损坏"
                    Return False
            End Select
            Dim JsonText As String = Encoding.UTF8.GetString(Convert.FromBase64String(B64))
            Dim Obj As JObject = JObject.Parse(JsonText)
            Dim Ver As Integer = If(Obj("v") IsNot Nothing, Obj("v").Value(Of Integer)(), 0)
            If Ver > 1 Then
                ErrorMessage = "启动器版本过低，请更新后再加入"
                Return False
            End If
            Dim NetName As String = If(Obj("net")?.ToString(), "").Trim()
            Dim NetSec As String = If(Obj("sec")?.ToString(), "").Trim()
            If NetName.Length < 3 OrElse NetSec.Length < 3 Then
                ErrorMessage = "好友网络口令缺少网络凭据"
                Return False
            End If
            Dim Result As New LinkParsedInvite With {
                .IsFriendRoomToken = True,
                .RoomName = If(Obj("n")?.ToString(), "").Trim(),
                .NetworkName = NetName,
                .NetworkSecret = NetSec,
                .DiscoverNodeId = -2
            }
            If Obj("bp") IsNot Nothing Then
                Dim Bp As Integer = Obj("bp").Value(Of Integer)()
                If Bp >= 1 AndAlso Bp <= 65535 Then Result.BridgePort = Bp
            End If
            If TypeOf Obj("ep") Is JArray Then
                For Each EpToken As JToken In CType(Obj("ep"), JArray)
                    Dim Scheme As String = Nothing, Host As String = Nothing, Port As Integer = 0, IsIpv6 As Boolean = False
                    If LinkEndpoint.TryParse(EpToken.ToString(), Scheme, Host, Port, IsIpv6) Then
                        Result.DirectEndpoints.Add(LinkEndpoint.FormatEndpoint(Host, Port))
                    End If
                Next
            End If
            Parsed = Result
            Return True
        Catch
            ErrorMessage = "好友网络口令格式有误"
            Return False
        End Try
    End Function

    ''' <summary>校验邀请码或口令格式；合法返回 Nothing，否则返回简短错误提示。</summary>
    Public Function ValidateFormat(Raw As String) As String
        Dim Parsed As LinkParsedInvite = Nothing
        Dim Err As String = Nothing
        If TryParseInvite(Raw, Parsed, Err) Then Return Nothing
        Return Err
    End Function

    Private Function FixLegacyCode(Code As String) As String
        Dim Clean As String = If(Code, "").Trim()
        If Clean.StartsWith("[") AndAlso Clean.EndsWith("]") AndAlso Clean.Length > 2 Then
            Clean = Clean.Substring(1, Clean.Length - 2).Trim()
        End If
        Clean = Clean.ToUpperInvariant().Replace("O"c, "0"c).Replace("I"c, "1"c)
        If Clean.Length >= 17 AndAlso (Clean.Length < 23 OrElse Clean(17) <> "-"c) Then
            Clean = Clean.Substring(0, 17) & "-0105E"
        End If
        Return Clean
    End Function

    Private Function ValidateLegacyCode(Code As String) As String
        If String.IsNullOrEmpty(Code) Then Return "邀请码为空"
        If Not (Code.Length >= 23 AndAlso Code(0) = "P"c AndAlso Code(5) = "-"c AndAlso Code(11) = "-"c) Then
            If Code.StartsWith("U/", StringComparison.OrdinalIgnoreCase) Then
                Return "暂不支持 HMCL 邀请码"
            ElseIf Code.Length = 10 Then
                Return "暂不支持 PCL CE 邀请码"
            Else
                Return "邀请码格式有误"
            End If
        End If
        If Code(17) = "-"c Then
            Dim VerNum As Integer
            If Integer.TryParse(Code.Substring(18, 2), NumberStyles.None, CultureInfo.InvariantCulture, VerNum) AndAlso
               VerNum > LinkModels.LinkLegacyInviteVersion Then
                Return "启动器版本过低，请更新后再联机"
            End If
        End If
        Return Nothing
    End Function

    ''' <summary>
    ''' 生成包含角色、桥接端口、账号类型与显示昵称的 EasyTier 主机名。
    ''' 格式：H-&lt;hexPort&gt;-&lt;id6&gt;-&lt;tag&gt;-&lt;sanitizedName&gt; 或 M-&lt;id6&gt;-&lt;tag&gt;-&lt;sanitizedName&gt;
    ''' tag：O=正版 / L=离线 / T=外置 / U=未知
    ''' </summary>
    Public Function BuildHostName(IsHost As Boolean, BridgePort As Integer, DisplayName As String, MachineId As String, Optional AccountKind As LinkAccountKind = LinkAccountKind.Unknown) As String
        Dim SafeId As String = Regex.Replace(If(MachineId, "000000"), "[^A-Za-z0-9]", "").ToUpperInvariant()
        If SafeId.Length > 6 Then SafeId = SafeId.Substring(0, 6)
        If SafeId.Length < 6 Then SafeId = SafeId.PadLeft(6, "0"c)
        Dim Tag As String = "U"
        Select Case AccountKind
            Case LinkAccountKind.Microsoft : Tag = "O"
            Case LinkAccountKind.Offline : Tag = "L"
            Case LinkAccountKind.ThirdParty : Tag = "T"
        End Select
        Dim CleanName As String = SanitizeDisplayName(DisplayName)
        Dim BaseName As String = If(IsHost,
            $"H-{Math.Max(0, Math.Min(65535, BridgePort)).ToString("X4", CultureInfo.InvariantCulture)}-{SafeId}-{Tag}",
            $"M-{SafeId}-{Tag}")
        If CleanName.Length > 0 Then Return $"{BaseName}-{CleanName}"
        Return BaseName
    End Function

    Private Function SanitizeDisplayName(Name As String) As String
        If String.IsNullOrWhiteSpace(Name) Then Return ""
        ' 仅保留安全可打印字符（字母/数字/下划线/中文），避免命令行参数注入或引号问题
        Dim Sb As New StringBuilder()
        For Each Ch As Char In Name.Trim()
            If Char.IsLetterOrDigit(Ch) OrElse Ch = "_"c Then
                Sb.Append(Ch)
                If Sb.Length >= 16 Then Exit For
            End If
        Next
        Return Sb.ToString()
    End Function

    ''' <summary>解析由 BuildHostName（或旧版 Server-/Client-）生成的节点元数据（兼容 4 参数调用）。</summary>
    Public Function TryParseHostNameMeta(RawHostName As String, ByRef IsHost As Boolean, ByRef BridgePort As Integer, ByRef DisplayName As String) As Boolean
        Dim IgnoredKind As LinkAccountKind = LinkAccountKind.Unknown
        Dim IgnoredDevId As String = ""
        Return TryParseHostNameMeta(RawHostName, IsHost, BridgePort, DisplayName, IgnoredKind, IgnoredDevId)
    End Function

    ''' <summary>解析由 BuildHostName 生成的节点元数据，同时提取账号类型与设备短 ID。</summary>
    Public Function TryParseHostNameMeta(RawHostName As String, ByRef IsHost As Boolean, ByRef BridgePort As Integer, ByRef DisplayName As String, ByRef AccountKind As LinkAccountKind, ByRef DeviceId As String) As Boolean
        IsHost = False
        BridgePort = 0
        AccountKind = LinkAccountKind.Unknown
        DeviceId = ""
        DisplayName = If(RawHostName, "").Trim()
        If DisplayName.Length = 0 Then Return False

        If DisplayName.StartsWith("H-", StringComparison.Ordinal) Then
            Dim Parts As String() = DisplayName.Split("-"c)
            If Parts.Length >= 3 Then
                Dim ParsedPort As Integer
                If Integer.TryParse(Parts(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, ParsedPort) Then
                    IsHost = True
                    BridgePort = ParsedPort
                    DeviceId = Parts(2)
                    If Parts.Length >= 4 AndAlso TryParseAccountTag(Parts(3), AccountKind) Then
                        DisplayName = If(Parts.Length >= 5 AndAlso Parts(4).Length > 0, String.Join("-", Parts.Skip(4)), $"房主-{Parts(2)}")
                    Else
                        DisplayName = If(Parts.Length >= 4 AndAlso Parts(3).Length > 0, String.Join("-", Parts.Skip(3)), $"房主-{Parts(2)}")
                    End If
                    Return True
                End If
            End If
        End If

        If DisplayName.StartsWith("M-", StringComparison.Ordinal) Then
            Dim Parts As String() = DisplayName.Split("-"c)
            If Parts.Length >= 2 Then
                IsHost = False
                DeviceId = Parts(1)
                If Parts.Length >= 3 AndAlso TryParseAccountTag(Parts(2), AccountKind) Then
                    DisplayName = If(Parts.Length >= 4 AndAlso Parts(3).Length > 0, String.Join("-", Parts.Skip(3)), $"玩家-{Parts(1)}")
                Else
                    DisplayName = If(Parts.Length >= 3 AndAlso Parts(2).Length > 0, String.Join("-", Parts.Skip(2)), $"玩家-{Parts(1)}")
                End If
                Return True
            End If
        End If

        If DisplayName.StartsWith("Server-", StringComparison.OrdinalIgnoreCase) Then
            IsHost = True
            Return True
        End If
        If DisplayName.StartsWith("Client-", StringComparison.OrdinalIgnoreCase) Then
            IsHost = False
            Return True
        End If

        Return False
    End Function

    Private Function TryParseAccountTag(Token As String, ByRef Kind As LinkAccountKind) As Boolean
        Kind = LinkAccountKind.Unknown
        If String.IsNullOrEmpty(Token) OrElse Token.Length <> 1 Then Return False
        Select Case Token(0)
            Case "O"c : Kind = LinkAccountKind.Microsoft : Return True
            Case "L"c : Kind = LinkAccountKind.Offline : Return True
            Case "T"c : Kind = LinkAccountKind.ThirdParty : Return True
            Case "U"c : Kind = LinkAccountKind.Unknown : Return True
            Case Else : Return False
        End Select
    End Function

End Module
