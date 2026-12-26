Imports System.Diagnostics
Imports System.IO
Imports System.Net
Imports System.Net.Sockets
Imports System.Text
Imports System.Threading.Tasks
Imports Newtonsoft.Json.Linq

''' <summary>
''' 三层节点解析结果：包含可用节点列表、EasyTier 目标版本与下载镜像。
''' </summary>
Public Class LinkNodeRegistryResult
    Public Property Nodes As New List(Of LinkNodeEntry)
    Public Property EasyTierVersion As Integer = LinkModels.LinkDefaultEasyTierVersion
    Public Property DownloadUrls As New List(Of String)(LinkModels.LinkDefaultDownloads)
    Public Property SourceLabel As String = "内置默认"
    Public Property FromCache As Boolean = False
End Class

''' <summary>
''' 三层节点注册表：自定义节点 &gt; 远程热更新清单（link-nodes.json）&gt; 内置默认镜像 / 纯直连兜底。
''' 并发 TCP 测速排序，客户端无需写死任何节点域名。
''' </summary>
Public Module LinkNodeRegistry

    Private ReadOnly CacheLock As New Object()

    ''' <summary>供单元测试注入缓存路径。</summary>
    Friend CachePathOverride As String = Nothing

    ''' <summary>供单元测试注入 TCP 探测委托 (host, port, timeoutMs) -&gt; rttMs (-1 失败)。</summary>
    Friend TcpProbeOverride As Func(Of String, Integer, Integer, Integer) = Nothing

    ''' <summary>供单元测试注入 HTTP 拉取委托 (url) -&gt; jsonText。</summary>
    Friend HttpFetchOverride As Func(Of String, String) = Nothing

    ''' <summary>是否允许在远程清单与缓存均为空时回退至内置官方节点。</summary>
    Friend EnableBuiltinFallback As Boolean = True

    Public Function GetCachePath() As String
        If Not String.IsNullOrEmpty(CachePathOverride) Then Return CachePathOverride
        Return Path.Combine(Paths.AppDataThenName, "LinkNodesCache.json")
    End Function

    ''' <summary>解析用户自定义节点文本（支持逗号/中文逗号/分号/换行分隔）。</summary>
    Public Function ParseCustomPeers(Raw As String) As List(Of LinkNodeEntry)
        Dim Result As New List(Of LinkNodeEntry)
        If String.IsNullOrWhiteSpace(Raw) Then Return Result
        Dim Seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Dim Index As Integer = 0
        For Each Token As String In Raw.Split({","c, "，"c, ";"c, "；"c, ControlChars.Cr, ControlChars.Lf}, StringSplitOptions.RemoveEmptyEntries)
            Dim Normalized As String = LinkEndpoint.NormalizePeerUrl(Token.Trim(), "tcp")
            If String.IsNullOrEmpty(Normalized) Then Continue For
            If Not Seen.Add(Normalized) Then Continue For
            Index += 1
            Result.Add(New LinkNodeEntry With {
                .Id = $"custom-{Index}",
                .Name = $"自定义 #{Index}",
                .Url = Normalized,
                .Region = "CUSTOM",
                .AllowRelay = True,
                .Enabled = True,
                .LatencyMs = -1
            })
        Next
        Return Result
    End Function

    ''' <summary>解析远程 link-nodes.json 清单。</summary>
    Public Function ParseRemoteManifestJson(JsonText As String) As LinkNodeRegistryResult
        Dim Res As New LinkNodeRegistryResult()
        If String.IsNullOrWhiteSpace(JsonText) Then Return Res

        Dim Root As JObject = JObject.Parse(JsonText)
        ' 支持新版 schema（easytier + nodes）以及兼容旧版 ServerConfig.json（Link 节点）
        Dim EtObj = TryCast(Root("easytier"), JObject)
        If EtObj IsNot Nothing Then
            If EtObj("version_code") IsNot Nothing Then
                Dim Ver As Integer = EtObj("version_code").Value(Of Integer)()
                If Ver > 0 Then Res.EasyTierVersion = Ver
            End If
            Dim DlArr = TryCast(EtObj("downloads"), JArray)
            If DlArr IsNot Nothing AndAlso DlArr.Count > 0 Then
                Dim Urls = DlArr.Select(Function(t) t.ToString().Trim()).Where(Function(u) u.Length > 0 AndAlso Not u.Contains("ghfast.top")).ToList()
                If Urls.Count > 0 Then Res.DownloadUrls = Urls
            End If
        End If

        Dim NodesArr = TryCast(Root("nodes"), JArray)
        If NodesArr IsNot Nothing Then
            Dim Seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            For Each Item As JToken In NodesArr
                Dim Obj = TryCast(Item, JObject)
                If Obj Is Nothing Then Continue For
                If Obj("enabled") IsNot Nothing AndAlso Not Obj("enabled").Value(Of Boolean)() Then Continue For
                Dim RawUrl As String = If(Obj("url")?.ToString(), "").Trim()
                Dim Normalized As String = LinkEndpoint.NormalizePeerUrl(RawUrl, "tcp")
                If String.IsNullOrEmpty(Normalized) Then Continue For
                If Not Seen.Add(Normalized) Then Continue For
                Res.Nodes.Add(New LinkNodeEntry With {
                    .Id = If(Obj("id")?.ToString(), Normalized),
                    .Name = If(Obj("name")?.ToString(), "官方节点"),
                    .Url = Normalized,
                    .Region = If(Obj("region")?.ToString(), ""),
                    .AllowRelay = If(Obj("relay") IsNot Nothing, Obj("relay").Value(Of Boolean)(), True),
                    .Enabled = True,
                    .HideAddress = True,
                    .LatencyMs = -1
                })
            Next
        End If

        Res.SourceLabel = "远程清单"
        Return Res
    End Function

    ''' <summary>
    ''' 按连接策略解析可用节点列表，并可选执行并发 TCP 测速排序。
    ''' </summary>
    Public Function ResolveNodes(Mode As LinkConnectionMode,
                                 CustomPeerRaw As String,
                                 RemoteIndexUrl As String,
                                 Optional ProbeLatency As Boolean = True,
                                 Optional TimeoutMs As Integer = 1800) As LinkNodeRegistryResult
        Dim Res As New LinkNodeRegistryResult()

        If Mode = LinkConnectionMode.DirectOnly Then
            Res.SourceLabel = "纯直连"
            Return Res
        End If

        Dim CustomNodes = ParseCustomPeers(CustomPeerRaw)
        If Mode = LinkConnectionMode.CustomNodeOnly Then
            Res.Nodes.AddRange(CustomNodes)
            Res.SourceLabel = If(CustomNodes.Count > 0, "自定义节点", "未配置节点")
            If ProbeLatency AndAlso Res.Nodes.Count > 0 Then ProbeAndSort(Res.Nodes, TimeoutMs)
            Return Res
        End If

        ' Auto / ForceRelay 模式：自定义节点优先，再拉取远程清单（留空时走官方默认多源），最后回退内置默认节点
        Dim Merged As New List(Of LinkNodeEntry)
        Dim Seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        For Each C In CustomNodes
            If Seen.Add(C.Url) Then Merged.Add(C)
        Next

        Dim CleanIndexUrl As String = If(RemoteIndexUrl, "").Trim()
        Dim IndexUrls As List(Of String) = If(CleanIndexUrl.Length > 0,
            New List(Of String) From {CleanIndexUrl},
            LinkModels.LinkDefaultNodeIndexUrls.ToList())

        Dim RemoteRes = FetchRemoteManifest(IndexUrls)
        If RemoteRes IsNot Nothing Then
            Res.EasyTierVersion = RemoteRes.EasyTierVersion
            Res.DownloadUrls = RemoteRes.DownloadUrls
            Res.FromCache = RemoteRes.FromCache
            For Each N In RemoteRes.Nodes
                If Seen.Add(N.Url) Then Merged.Add(N)
            Next
            Res.SourceLabel = If(CustomNodes.Count > 0, "自定义 + 官方节点", If(RemoteRes.FromCache, "官方节点（缓存）", "官方节点"))
        End If

        If Merged.Count = 0 AndAlso EnableBuiltinFallback Then
            For Each B In LinkModels.CreateBuiltinFallbackNodes()
                If Seen.Add(B.Url) Then Merged.Add(B)
            Next
            Res.SourceLabel = "内置默认节点"
        ElseIf String.IsNullOrEmpty(Res.SourceLabel) OrElse Res.SourceLabel = "内置默认" Then
            Res.SourceLabel = If(CustomNodes.Count > 0, "自定义节点", "待配置节点")
        End If

        Res.Nodes = Merged
        If ProbeLatency AndAlso Res.Nodes.Count > 0 Then ProbeAndSort(Res.Nodes, TimeoutMs)
        Return Res
    End Function

    Private Function FetchRemoteManifest(Urls As IEnumerable(Of String)) As LinkNodeRegistryResult
        Dim Candidates As New List(Of String)
        For Each Url As String In Urls
            If String.IsNullOrWhiteSpace(Url) Then Continue For
            Dim Trimmed As String = Url.Trim()
            If (Trimmed.StartsWith("https://raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase) OrElse
                Trimmed.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) AndAlso
                Not Candidates.Contains("https://gh-proxy.com/" & Trimmed) Then
                Candidates.Add("https://gh-proxy.com/" & Trimmed)
            End If
            If Not Candidates.Contains(Trimmed) Then Candidates.Add(Trimmed)
        Next

        For Each Candidate As String In Candidates
            Try
                Dim Text As String = FetchUrlText(Candidate, 4500)
                Dim Parsed = ParseRemoteManifestJson(Text)
                SaveCache(Text)
                Return Parsed
            Catch ex As Exception
                Logger.Warn(ex, $"拉取远程节点清单失败：{Candidate}")
            End Try
        Next

        ' 回退本地缓存
        Dim CachedText As String = LoadCache()
        If Not String.IsNullOrWhiteSpace(CachedText) Then
            Try
                Dim Parsed = ParseRemoteManifestJson(CachedText)
                Parsed.FromCache = True
                Parsed.SourceLabel = "本地缓存"
                Return Parsed
            Catch ex As Exception
                Logger.Warn(ex, "解析本地节点缓存失败")
            End Try
        End If
        Return Nothing
    End Function

    Private Function FetchUrlText(Url As String, TimeoutMs As Integer) As String
        If HttpFetchOverride IsNot Nothing Then Return HttpFetchOverride(Url)
        Dim Req As HttpWebRequest = CType(WebRequest.Create(Url), HttpWebRequest)
        Req.Method = "GET"
        Req.Timeout = TimeoutMs
        Req.ReadWriteTimeout = TimeoutMs
        Req.UserAgent = "PCLHarness-Link/1"
        Using Rep As HttpWebResponse = CType(Req.GetResponse(), HttpWebResponse)
            Using Reader As New StreamReader(Rep.GetResponseStream(), Encoding.UTF8)
                Return Reader.ReadToEnd()
            End Using
        End Using
    End Function

    Private Sub SaveCache(JsonText As String)
        SyncLock CacheLock
            Try
                Dim PathStr As String = GetCachePath()
                Dim Dir As String = Path.GetDirectoryName(PathStr)
                If Not String.IsNullOrEmpty(Dir) Then Directory.CreateDirectory(Dir)
                File.WriteAllText(PathStr, JsonText, New UTF8Encoding(False))
            Catch
            End Try
        End SyncLock
    End Sub

    Private Function LoadCache() As String
        SyncLock CacheLock
            Try
                Dim PathStr As String = GetCachePath()
                If File.Exists(PathStr) Then Return File.ReadAllText(PathStr, Encoding.UTF8)
            Catch
            End Try
            Return Nothing
        End SyncLock
    End Function

    ''' <summary>并发 TCP 握手测速并按延迟升序排序（不可达节点排在末尾）。</summary>
    Public Sub ProbeAndSort(Nodes As List(Of LinkNodeEntry), Optional TimeoutMs As Integer = 1800)
        If Nodes Is Nothing OrElse Nodes.Count = 0 Then Return
        Dim Tasks As New List(Of Task)
        For Each Node As LinkNodeEntry In Nodes
            Dim Current As LinkNodeEntry = Node
            Tasks.Add(Task.Run(
                Sub()
                    Dim Scheme As String = Nothing, Host As String = Nothing, Port As Integer = 0, IsIpv6 As Boolean = False
                    If Not LinkEndpoint.TryParse(Current.Url, Scheme, Host, Port, IsIpv6) Then
                        Current.LatencyMs = -1
                        Return
                    End If
                    If TcpProbeOverride IsNot Nothing Then
                        Current.LatencyMs = TcpProbeOverride(Host, Port, TimeoutMs)
                    Else
                        Current.LatencyMs = ProbeSingleEndpointTcp(Host, Port, TimeoutMs)
                    End If
                End Sub))
        Next
        Task.WaitAll(Tasks.ToArray())
        Dim Sorted = Nodes.OrderBy(Function(n) If(n.LatencyMs >= 0, 0, 1)).
                           ThenBy(Function(n) If(n.LatencyMs >= 0, n.LatencyMs, Integer.MaxValue)).ToList()
        Nodes.Clear()
        Nodes.AddRange(Sorted)
    End Sub

    ''' <summary>对单个主机:端口做一次 TCP 连接测速，返回 RTT 毫秒或 -1。</summary>
    Public Function ProbeSingleEndpointTcp(Host As String, Port As Integer, TimeoutMs As Integer) As Integer
        Try
            Dim Sw As Stopwatch = Stopwatch.StartNew()
            Using Client As New TcpClient()
                Dim ConnectTask As Task = Client.ConnectAsync(Host, Port)
                If Not ConnectTask.Wait(TimeoutMs) Then Return -1
                If Not Client.Connected Then Return -1
                Sw.Stop()
                Return Math.Max(1, CInt(Sw.ElapsedMilliseconds))
            End Using
        Catch
            Return -1
        End Try
    End Function

End Module
