# API v12 上下文切片（Scout 只读调研）

> 状态说明（2026-12-16）：本文是实现前（3.12.4 基线）的只读调研快照，文中的行号与旧行为描述（如 `Emit` 同步执行、`OnlyOnce` 执行后移除等）已被 API v12 实际实现与 `api-v12-contract.md` 取代；现行契约以 `api-v12-contract.md` 与源码为准。

> 基线：工作树当前状态，未改动任何源文件；行号已用 grep/read 逐条核对。
> 源文件（仓库相对路径）：
> - `Plain Craft Launcher 2/Modules/ModPlugin.vb`（7351 行；UTF-8 无 BOM、纯 LF；`Public Module ModPlugin`）
> - `Plain Craft Launcher 2/Modules/Base/ModNet.vb`
> - `Plain Craft Launcher 2/Modules/Base/ModLoader.vb`
> - `Plain Craft Launcher 2/Pages/PageDownload/ModDownloadLib.vb`（2251 行；只有 LoaderDownload/LoaderCombo/NetFile 的**调用**，类定义在 ModNet.vb / ModLoader.vb）
> - 构建项：`<OptionExplicit>On</OptionExplicit>`、`<OptionStrict>Off</OptionStrict>`、`<OptionInfer>On</OptionInfer>`、`<TargetFrameworkVersion>v4.8</TargetFrameworkVersion>`（各 `.vbproj`）

## 0. 结论速览

- `ApiVersionUi = 11`（`Plain Craft Launcher 2/Modules/ModPlugin.vb:477` `Public Const ApiVersionUi As Integer = 11`）；`ApiVersion = 1`（同文件 :15）。唯一兼容闸门是 `ApiVersionUi`。
- **不存在 `PluginDownloadJob` 类**。插件下载由公开的 `PluginTaskHandle`（ModPlugin.vb:3254）+ 内部的 `PluginDownloadPlan`（:5740）、`PluginDownloadBatch`（:5767）、`PluginDownloadBudget`（:5581）构成；`PluginDownloadFileProgress`（:4683）有 State/BytesReceived/TotalBytes/Progress，但**没有开始/结束时间**；`PluginDownloadItemResult`（:4649）也没有耗时字段。
- 启动器内建下载**没有集中式任务列表**。最接近的登记点：`LoaderTaskbar`（ModLoader.vb:672，任务卡片列表，用 `LoaderTaskbarAdd` :687 加入 `LoaderCombo(Of T)`）与 `NetManager.Tasks`（ModNet.vb:1651，`ConcurrentBag(Of LoaderDownload)`）。`NetFile` 只有状态/字节/速度，**无时间戳**；`LoaderBase` 只有 State/Progress/Name，**无时间戳**。
- 事件总线：`PluginEventBus.Emit`（ModPlugin.vb:3066）在**调用线程同步**逐个 `DynamicInvoke`；`EmitAsync`（:3103）才丢给 `Task.Run`。`PluginEvents` 共 15 个常量（:2786-2801），`GetSignature`（:2811）硬编码签名。
- `OpenHttp` 是 `PluginHost` 的 **Private** 方法（ModPlugin.vb:7051），插件只能经 `HttpGetString` / `HttpDownload` / `HttpDownloadResult` / `DownloadFiles` / 整合包来源间接使用。

---

## A1. HTTP 响应层

### A1.1 选项类与结果枚举

`Plain Craft Launcher 2/Modules/ModPlugin.vb:4628-4644`（`PluginHttpOptions`，每张属性上都有权限/行为注释）：

```vb
Public Class PluginHttpOptions
    Public Property Headers As Dictionary(Of String, String) = Nothing   'L4637
    Public Property Method As String = "GET"                             'L4639
    Public Property Body As String = Nothing                             'L4641
    Public Property ContentType As String = "application/x-www-form-urlencoded; charset=utf-8" 'L4643
End Class
```

`Plain Craft Launcher 2/Modules/ModPlugin.vb:7164-7181`（结果分类 + 超限标记常量）：

```vb
Public Enum PluginDownloadResult
    Ok = 0
    NotPermitted = 1   '没有 net 权限
    HostDenied = 2     '目标主机不在白名单里（或重定向跳到了白名单外）
    PathDenied = 3     '目标路径没有 files 写权限
    TooLarge = 4       '超过 512 MB 上限
    Failed = 5         '其他失败（网络、磁盘等）
End Enum
Private Const TooLargeMarker As String = "[TOO_LARGE] "   'L7181
```

其它相关：`PluginHost.Http As PluginHttpOptions = Nothing` 在 ModPlugin.vb:4517（整合包远程来源请求头，3.11 起）。

### A1.2 `OpenHttp`（Private，ModPlugin.vb:7051-7115）

完整签名（L7051）：

```vb
Private Function OpenHttp(Url As String,
    Optional OnRequest As Action(Of Net.HttpWebRequest) = Nothing,
    Optional TimeoutMs As Integer = 15000,
    Optional ReadTimeoutMs As Integer = 15000,
    Optional RequestOptions As PluginHttpOptions = Nothing,
    Optional HeaderHost As String = Nothing,
    Optional Notes As List(Of String) = Nothing) As Net.HttpWebResponse
```

关键逻辑切片（ModPlugin.vb:7069-7114）：

```vb
Dim HostToTrust As String = If(String.IsNullOrEmpty(HeaderHost), New Uri(Url).Host, HeaderHost)   'L7069
For Hop As Integer = 1 To 5                                                                       'L7070
    EnsureHostAllowed(Info, Current)                                                              'L7071
    Dim Request = CType(Net.WebRequest.Create(Current), Net.HttpWebRequest)
    Request.AllowAutoRedirect = False                                                             'L7073
    Request.Timeout = NormalizeTimeoutMs(TimeoutMs)                                               'L7074
    Request.ReadWriteTimeout = NormalizeTimeoutMs(ReadTimeoutMs)                                  'L7075
    Request.UserAgent = "PCLHarness-Plugin/" & ApiVersionUi                                       'L7076
    Request.Method = Method                                                                       'L7077
    If RequestOptions IsNot Nothing AndAlso RequestOptions.Headers IsNot Nothing Then
        Dim HopHost As String = New Uri(Current).Host
        If String.Equals(HopHost, HostToTrust, StringComparison.OrdinalIgnoreCase) Then
            ApplyPluginHeaders(Request, RequestOptions.Headers, Notes)                            'L7081
        ElseIf Notes IsNot Nothing Then
            Notes.Add($"自定义请求头未发送到 {HopHost}：与 {HostToTrust} 不是同一主机")           'L7083
        End If
    End If
    ...
    Dim Response = CType(Request.GetResponse(), Net.HttpWebResponse)                              'L7099
    Dim Code = CInt(Response.StatusCode)
    If Code = 301 OrElse Code = 302 OrElse Code = 303 OrElse Code = 307 OrElse Code = 308 Then    'L7101
        Dim Location = Response.Headers("Location")
        Response.Dispose()
        If String.IsNullOrWhiteSpace(Location) Then Throw New IO.IOException("重定向响应缺少 Location：" & Current)
        Current = New Uri(New Uri(Current), Location).AbsoluteUri                                'L7105
        If Code = 303 OrElse ((Code = 301 OrElse Code = 302) AndAlso Method = "POST") Then
            Method = "GET" : Body = Nothing : BodyType = Nothing                                 'L7108
        End If
        Continue For
    End If
    Return Response
Next
Throw New IO.IOException("重定向次数过多（超过 5 次）：" & Url)                                     'L7114
```

语义要点：
- 最多 5 跳，每跳重新 `EnsureHostAllowed`；`AllowAutoRedirect=False` 手动处理 301/302/303/307/308。
- POST 请求体：L7058-7067，UTF-8 字节，`BodyType` 默认 `application/x-www-form-urlencoded; charset=utf-8`，若 Headers 里显式有 `Content-Type` 则以它为准；303 或 301/302+POST 降级为 GET 且不再重发请求体。
- 自定义头只在 `Uri(Current).Host == HostToTrust` 时应用（`HeaderHost` 为空时取初始 `Url` 的主机），跨主机自动丢弃并写 Note；`OnRequest` 回调异常被吞（L7086-7091）。
- 异常语义：`EnsureHostAllowed` 的 `UnauthorizedAccessException`（主机被拒）、`ArgumentException`（无效网址）、`IOException`（重定向过多/缺 Location/网络）、`WebException`（非 2xx，`GetResponse` 抛出）原样向上抛；不会自动重试。

### A1.3 `HttpGetString`（ModPlugin.vb:7117-7162）

```vb
Public Function HttpGetString(Url As String) As String                                'L7118
Public Function HttpGetString(Url As String, Options As PluginHttpOptions) As String  'L7127
```

关键切片（L7127-7154）：

```vb
If Not Info.HasPermission("net") Then Throw New UnauthorizedAccessException("插件 " & Info.DisplayName & " 没有 net 权限") 'L7128
Dim RequestOptions As PluginHttpOptions = Nothing
If Options IsNot Nothing Then
    RequestOptions = New PluginHttpOptions With {
        .Method = NormalizeHttpMethod(Options.Method),                                'L7133
        .Headers = NormalizePluginHeaders(Options.Headers, "HttpGetString"),           'L7134
        .Body = Options.Body, .ContentType = Options.ContentType}
End If
Dim Notes As New List(Of String)
Try
    Using Response = OpenHttp(Url, Nothing, 15000, 15000, RequestOptions, Nothing, Notes)  'L7141
        Using Reader As New IO.StreamReader(Response.GetResponseStream(), Encoding.UTF8)
            Dim Buffer(8191) As Char
            ...
            If Total > 8L * 1024 * 1024 Then Throw New IO.IOException("响应超过 8 MB 上限，已中止") 'L7152
        End Using
    End Using
Finally
    For Each Note In Notes : Info.AddEvent(Note) : Next                                'L7157-7160
End Try
```

语义：无 net 权限抛 `UnauthorizedAccessException`；非法 Method/请求头抛 `ArgumentException`（在发请求前）；响应上限 **8 MiB**（字符数累计 `Total`，读越界立即抛 `IOException`）；成功返回 UTF-8 字符串；HTTP 非 2xx 由 `GetResponse` 抛 `WebException`。

### A1.4 `HttpDownload` / `HttpDownloadResult`（ModPlugin.vb:7183-7262）

```vb
Public Function HttpDownload(Url As String, LocalPath As String) As Boolean                       'L7184
Public Function HttpDownload(Url As String, LocalPath As String, Options As PluginHttpOptions) As Boolean 'L7189
Public Function HttpDownloadResult(Url As String, LocalPath As String) As PluginDownloadResult    'L7194
Public Function HttpDownloadResult(Url As String, LocalPath As String, Options As PluginHttpOptions) As PluginDownloadResult 'L7202
```

`HttpDownload` 是 `HttpDownloadResult(...) = PluginDownloadResult.Ok` 的薄封装。`HttpDownloadResult` 关键切片（L7202-7260）：

```vb
If Not Info.HasPermission("net") Then Return PluginDownloadResult.NotPermitted         'L7204
If Options IsNot Nothing Then
    Try
        If NormalizeHttpMethod(Options.Method) <> "GET" Then
            Info.AddEvent("HttpDownload 被拒绝（方法）：只支持 GET，收到 " & Options.Method)
            Return PluginDownloadResult.Failed                                            'L7211
        End If
        RequestOptions = New PluginHttpOptions With {.Method = "GET", .Headers = NormalizePluginHeaders(Options.Headers, "HttpDownload")} 'L7213
    Catch ex As ArgumentException
        Info.AddEvent("HttpDownload 被拒绝（请求头）：" & ex.Message) : Return PluginDownloadResult.Failed 'L7215-7216
    End Try
End If
Try : EnsureHostAllowed(Info, Url)
Catch ex As UnauthorizedAccessException
    Info.AddEvent("HttpDownload 被拒绝（主机）：" & ex.Message) : Return PluginDownloadResult.HostDenied  'L7222-7223
End Try
Try : CheckFileAccess(LocalPath, True)
Catch ex As UnauthorizedAccessException
    Info.AddEvent("HttpDownload 被拒绝（路径）：" & ex.Message) : Return PluginDownloadResult.PathDenied  'L7228-7229
End Try
IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(IO.Path.GetFullPath(LocalPath)))        'L7232
Using Response = OpenHttp(Url, Nothing, 15000, 15000, RequestOptions)                         'L7233
    Using Input = Response.GetResponseStream()
        Using Output As New IO.FileStream(LocalPath, IO.FileMode.Create, IO.FileAccess.Write, IO.FileShare.None)
            Dim Buffer(81919) As Byte
            ...
            If Total > 512L * 1024 * 1024 Then Throw New IO.IOException(TooLargeMarker & "下载超过 512 MB 上限，已中止") 'L7243
        End Using
    End Using
End Using
Return PluginDownloadResult.Ok                                                                'L7248
' Catch ex As Exception:
Info.AddEvent("HttpDownload 失败：" & ex.GetBaseException().Message)                             'L7250
If IO.File.Exists(LocalPath) Then IO.File.Delete(LocalPath)                                  'L7253（删半截文件）
If TypeOf Raw Is IO.IOException AndAlso Raw.Message.StartsWith(TooLargeMarker, StringComparison.Ordinal) Then Return PluginDownloadResult.TooLarge 'L7258
If TypeOf Raw Is UnauthorizedAccessException Then Return PluginDownloadResult.NotPermitted    'L7259
Return PluginDownloadResult.Failed                                                            'L7260
```

语义要点：
- 只接受 `GET`（`HttpDownloadResult` 带 Options 时 HEAD/POST 返回 Failed，不是 TooLarge/HostDenied）。
- 判定顺序：授权(net) → 方法/请求头 → 主机(EnsureHostAllowed) → 路径(CheckFileAccess ForWrite=True) → 建目录 → 下载。
- 上限 **512 MiB**（单文件）。失败必删半截文件；异常类型不能区分的原因统一 `Failed`。
- 没有临时文件/断点续传/校验（无 SHA-1 校验），直接写 `LocalPath`。
- 该方法**不**触发下载进度回调，也不发 `PluginEvents.DownloadStarted/DownloadFinished`（那两个事件只由 `LoaderDownload.Start/OnFinish/OnFail` 触发，见 S5/B1）。

### A1.5 权限、主机白名单与请求头校验

`Plain Craft Launcher 2/Modules/ModPlugin.vb:566-579`（`PluginInfo`）：

```vb
Public Function HasPermission(Name As String) As Boolean
    If Permissions.Count = 0 Then Return False
    Return Permissions.Contains(Name)
End Function
Public Sub EnsurePermission(Name As String)
    If HasPermission(Name) Then Return
    AddEvent("调用了未授权的接口：" & Name)
    Throw New UnauthorizedAccessException($"插件 {DisplayName} 没有 {Name} 权限，请在清单里声明后重新启用")
End Sub
```

`EnsureHostAllowed`（ModPlugin.vb:2739-2780）——主机白名单唯一入口，`Public Sub EnsureHostAllowed(Info As PluginInfo, Url As String)`：

```vb
If Info Is Nothing OrElse Not Info.Detail.HasDetail Then Return                              'L2740
If Info.Detail.Hosts.Count = 0 AndAlso Not Info.Detail.NetAny Then
    Throw New UnauthorizedAccessException("插件 " & Info.DisplayName & " 声明了 net 权限，但没有列出可访问的主机（plugin.json 的 permissions.net 应写成 {""hosts"": [ … ]} 或 true），已拒绝：" & Url) 'L2743
End If
Dim Host As String = ""
Try : Host = New Uri(Url).Host : Catch : End Try
If Host = "" Then Throw New ArgumentException("无效的网址：" & Url)                            'L2750
If Info.Detail.NetAny Then Return                                                            'L2752
If Info.Detail.Hosts.Any(Function(P) MatchHostPattern(Host, P)) Then Return                  'L2753
If Info.HasPermission("net.dynamic") Then
    If IsHostApproved(Info, Host) Then Return                                                'L2756
    'ModBase.RunInUiWait + ModMain.MyMsgBox(... "插件申请访问网络", "允许", "拒绝")；批准则 ApproveHost(Info, Host)
End If
Info.AddEvent($"拦截未授权的网络请求：{Host}")                                                 'L2778
Throw New UnauthorizedAccessException($"插件 {Info.DisplayName} 的 net 权限只允许 {String.Join("、", Info.Detail.Hosts)}，已拦截 {Host}") 'L2779
```

`MatchHostPattern`（ModPlugin.vb:2685-2701，支持 `*.` 通配；`Hosts` 为空且 `NetAny` 为 False 时 fail-closed，net=true 即 `NetAny` 允许任意主机）。

请求头校验常量与函数（ModPlugin.vb:5637-5737）：

```vb
Private Const MaxPluginHeaderCount As Integer = 20                                           'L5638
Private Const MaxPluginHeaderNameLength As Integer = 64                                      'L5639
Private Const MaxPluginHeaderValueLength As Integer = 1024                                   'L5640
Private Shared ReadOnly BlockedRequestHeaders As New HashSet(Of String)(New String() {"host", "content-length", "connection", "transfer-encoding", "range", "if-range", "expect", "proxy-connection", "upgrade", "te", "trailer", "keep-alive"}, StringComparer.OrdinalIgnoreCase) 'L5646-5649
Private Function NormalizeTimeoutMs(Value As Integer) As Integer     'L5632: <=0→15000；clamp 1000..600000
Private Function NormalizeHttpMethod(Method As String) As String      'L5652: trim/upper；空→GET；仅 GET/HEAD/POST，否则 ArgumentException("PluginHttpOptions.Method 只支持 GET / HEAD / POST，收到：" & Method)
Private Function NormalizePluginHeaders(Headers As Dictionary(Of String, String), CallerName As String) As Dictionary(Of String, String) 'L5664-5693: Count>20、name空/超64/控制字符/冒号/空格、value超1024/含CR/LF、BlockedRequestHeaders → ArgumentException；返回大小写不敏感副本
Private Function MergePluginHeaders(BatchHeaders As Dictionary(Of String, String), ItemHeaders As Dictionary(Of String, String)) As Dictionary(Of String, String) 'L5696-5704: 逐文件优先
Private Sub ApplyPluginHeaders(Request As Net.HttpWebRequest, Headers As Dictionary(Of String, String), Notes As List(Of String)) 'L5710-5737: accept/referer/user-agent/content-type/if-modified-since/date 映射属性，其余 Request.Headers(Name)=Value；映射失败只记 Note
```

路径围栏（供 `HttpDownloadResult` / `DownloadFiles` 使用）：`CheckFileAccess`（ModPlugin.vb:6904-6946）：有 `files` 权限时按 `WritePaths`/`ReadPaths` 匹配（`PathMatches` :2665? 见 :2698-2700），并额外放行插件自身 DataFolder 与（ForWrite 且 `instance.write` 且位于实例目录内）的路径；无 `files` 权限时只允许 DataFolder、实例目录只读；写入需要 `instance.write`。`ResolveDownloadTarget`（ModPlugin.vb:6999-7024）按 `PluginDownloadBase`（`Instance=0` / `DataFolder=1` / `Absolute=2`，:4547-4555）解析目标。

---

## B1. 下载可观测性

### B1.1 插件侧：`PluginTaskHandle` / `PluginTaskContext` / `PluginTaskManager`

`Plain Craft Launcher 2/Modules/ModPlugin.vb:3254-3374`（`PluginTaskHandle`，API v6；3.11 起有 Completed/Result）：

```vb
Public Class PluginTaskHandle
    Public ReadOnly Loader As LoaderBase                                       'L3255
    Public ReadOnly Property Progress As Double                                'L3261
    Public ReadOnly Property State As LoadState                                'L3267
    Public Sub Cancel()                                                        'L3274
    Friend DownloadBatch As PluginHost.PluginDownloadBatch                     'L3283
    Public Function CancelFile(RelativePath As String) As Boolean              'L3290
    Public Sub Wait()                                                          'L3296
    Public Custom Event Completed As Action(Of Object)                         'L3309（任务线程上调用；后订阅会补发缓存结果；成功/失败/取消都触发）
    Public ReadOnly Property Result As Object                                  'L3334（未结束时 Nothing）
    Public ReadOnly Property IsCompleted As Boolean                            'L3343
    Friend Sub Complete(Result As Object)                                      'L3352
End Class
```

- 内部字段：`_CompletedHandlers`、`_CompletedDone`、`_CompletedResult`（:3300-3302，在 `_CompletedHandlers` 锁内读写，线程安全）。
- `PluginTaskCompletion`（:3380-3413）暂存“句柄绑定前已完成”的结果，保证只投递一次。
- 任务结果：整合包安装给 `PluginModpackResult`，批量下载给 `List(Of PluginDownloadItemResult)`（:3305-3306）。
- `PluginTaskContext`（:3227-3251）：`Report(Value As Double, Optional Message As String = Nothing)`（:3242）、`ThrowIfCancelled()`（:3248），`Loader`/`Cancelled` 属性。
- `PluginTaskManager.Run(Name As String, Work As Action(Of PluginTaskContext)) As PluginTaskHandle`（:3426-3450）：创建 `LoaderTask(Of Object, Object)("插件任务：" & Name, ...)`，`Ldr.Show = True; Ldr.Start(); LoaderTaskbar.Add(Ldr)`（:3446-3448），返回 `New PluginTaskHandle(Ldr)`。
- `Host.Tasks` 在 `PluginHost` :4730，`Host.Events` 在 :7300，`PluginHost` 类声明在 :4722。

### B1.2 插件侧：`DownloadFiles` 与进度/结果结构

公开签名（ModPlugin.vb:5867）：`Public Function DownloadFiles(Files As List(Of PluginDownloadRequest), Optional Options As PluginDownloadOptions = Nothing) As PluginTaskHandle`。

数据类（ModPlugin.vb:4547-4705）：

```vb
Public Enum PluginDownloadBase : Instance = 0 : DataFolder = 1 : Absolute = 2 : End Enum        'L4547-4555
Public Class PluginDownloadRequest                                                              'L4561-4589
    Public Property Url As String = ""                                                          'L4563
    Public Property RelativePath As String = ""                                                 'L4568
    Public Property Base As PluginDownloadBase = PluginDownloadBase.Instance                    'L4573
    Public Property Sha1 As String = ""                                                         'L4576
    Public Property Size As Long = 0                                                            'L4578
    Public Property AltUrls As List(Of String) = Nothing                                        'L4583
    Public Property Headers As Dictionary(Of String, String) = Nothing                          'L4588
End Class
Public Class PluginDownloadOptions                                                              'L4594-4626
    Public Property Overwrite As Boolean = True                                                 'L4596
    Public Property TotalLimitBytes As Long = 2048L * 1024 * 1024                               'L4598（默认 2 GiB；宿主硬上限 16 GiB）
    Public Property [Resume] As Boolean = False                                                 'L4603
    Public Property ConnectTimeoutMs As Integer = 15000                                         'L4608
    Public Property ReadTimeoutMs As Integer = 15000                                            'L4612
    Public Property MaxBytesPerSecond As Long = 0                                               'L4616
    Public Property MaxParallelDownloads As Integer = 1                                         'L4620
    Public Property Headers As Dictionary(Of String, String) = Nothing                          'L4625
End Class
Public Class PluginDownloadItemResult                                                           'L4649-4660
    Public Property Url As String = ""                                                          'L4651
    Public Property RelativePath As String = ""                                                 'L4653
    Public Property Status As String = "Failed"   'Ok/Skipped/Denied/TooLarge/HashMismatch/Failed/Canceled 'L4655
    Public Property Message As String = ""                                                      'L4657
    Public Property Bytes As Long = 0                                                           'L4659
End Class
Public Class PluginDownloadFileProgress                                                        'L4683-4696（嵌套在 PluginHost 内）
    Public Property Url As String = ""                                                          'L4685
    Public Property RelativePath As String = ""                                                 'L4687
    Public Property State As String = "Waiting"   'Waiting/Downloading/Finished/Failed/Canceled  'L4689
    Public Property BytesReceived As Long = 0                                                   'L4691
    Public Property TotalBytes As Long = 0      '服务器没报大小则为 0                               'L4693
    Public Property Progress As Double = 0                                                    'L4695
End Class
Public Interface IPclPluginDownloads : Sub OnDownloadsFinished(Results As List(Of PluginDownloadItemResult)) : End Interface 'L4675-4678
Public Interface IPclPluginDownloadProgress : Sub OnDownloadProgress(Item As PluginDownloadFileProgress) : End Interface       'L4702-4705
```

内部执行结构（ModPlugin.vb）：

```vb
Private Class PluginDownloadPlan                    'L5740-5760
    Result As PluginDownloadItemResult; Target; Sources As List(Of String); Sha1; DeclaredSize; Notes As List(Of String)
    PeakReceived As Long; TotalKnown As Long; TempPath; LastProgressSignature As String; LastProgressTick As Integer
    UseResume As Boolean; ResumeBytes As Long; Headers As Dictionary(Of String, String); HeaderHost As String
End Class
Friend Class PluginDownloadBatch                    'L5767-5858（逐文件取消登记，3.10.7）；FileState: NotStarted/Running/Finished（:5768-5772）
    _States As Dictionary(Of String, FileState); _Canceled As HashSet(Of String); _Resolve; _Abort; _AbortTarget
End Class
Private Class PluginDownloadBudget                  'L5581-5600：_Total、StopReason、Add(Bytes, Limit, ByRef Total) As Boolean、Total
Private Class PluginRateLimiter                     'L5603-5629：Wait(Bytes)
Private Class PluginSourceAttempt                    'L5575-5578：Outcome As PluginSourceOutcome、Message
```

`DownloadFiles` 主流程（ModPlugin.vb:5867-5937）：

```vb
Info.EnsurePermission("net")                                                                    'L5868
If Files.Any(Function(F) F.Base = PluginDownloadBase.Instance) Then Info.EnsurePermission("instance.write") 'L5871-5872
If Files Is Nothing OrElse Files.Count = 0 Then Throw New ArgumentException("DownloadFiles：文件列表不能为空")
Dim Opts = If(Options Is Nothing, New PluginDownloadOptions(), Options)                         'L5875
Dim EffectiveLimit As Long = HostDownloadLimitBytes                                             'L5878（16 GiB）
If Opts.TotalLimitBytes > HostDownloadLimitBytes Then LimitError = ... : EffectiveLimit = HostDownloadLimitBytes 'L5880-5882
ElseIf Opts.TotalLimitBytes > 0 Then EffectiveLimit = Opts.TotalLimitBytes
Dim Results As New List(Of PluginDownloadItemResult)                                           'L5886
Dim Plans = BuildDownloadPlans(Files, Opts, EffectiveLimit, LimitError, Results)                'L5887
If Plans.Count = 0 Then Return Tasks.Run($"插件下载：{Rejected} 个文件未通过校验", Sub(Ctx) ... EmitDownloadsFinished(Results) ...) 'L5889-5896
Dim UseSequential As Boolean = Opts.[Resume] OrElse Plans.Any(Function(p) p.Sources.Count > 1) OrElse
    Opts.ConnectTimeoutMs <> 15000 OrElse Opts.ReadTimeoutMs <> 15000 OrElse Opts.MaxBytesPerSecond > 0 OrElse Opts.MaxParallelDownloads > 1 OrElse
    (Opts.Headers IsNot Nothing AndAlso Opts.Headers.Count > 0) OrElse Plans.Any(Function(p) p.Headers IsNot Nothing) OrElse HasNonInstance 'L5902-5904
'旧路径：Accepted.Add(New NetFile(...)) → Tasks.Run(Title, RunLegacyDownloads(...))              'L5905-5921
'新路径：Batch = New PluginDownloadBatch(AddressOf ResolveCancelKey) → Tasks.Run(Title, RunSequentialDownloads(...)) → Handle.DownloadBatch = Batch 'L5922-5936
```

`BuildDownloadPlans`（ModPlugin.vb:5940-6021）：逐条校验 header → Url → `EnsureHostAllowed` → `ResolveDownloadTarget` + `CheckFileAccess(..., True)` → 合并头 → 备用源（仅给了 SHA-1 时有效，每个 AltUrl 也过 `EnsureHostAllowed`）→ 声明大小/总量上限（`TooLarge`，:6007-6013）→ `Overwrite=False` 且目标存在（`Skipped`，:6014-6016）→ 通过者 `Status="Pending"` 并进入 `Plans`。不进入计划的条目已经写成 Denied / TooLarge / Skipped。

`RunLegacyDownloads`（ModPlugin.vb:6024-6160，单 URL 旧路径）：
- `New LoaderDownload(Title, Accepted) With {.Block = False}`（:6026）；轮询 `Loader.State = Loading OrElse Waiting`（:6033），每轮 `Thread.Sleep(200)`（:6092），不调用 `Loader.WaitForExit()`（:6094 注释：会再次 Start 重新拉一遍）。
- 逐文件状态映射（:6048-6053）：`NetState.Finished → "Finished"`、`NetState.Canceled → "Canceled"`、`NetState.WaitingToCheck/WaitingToDownload/Connecting → "Waiting"`、其余 `"Downloading"`；`DoneBytes = Nf.DownloadDone`（:6054）、`FileTotal = Math.Max(0, Nf.FileSize)`（:6055）；只有状态或字节变化时才 `EmitDownloadProgress`（:6061-6063）。
- 16 GiB 实收高水位核对（:6065-6091），超限 `Loader.Cancel()` 并全部 Pending 记 `TooLarge`。
- 结束汇总按“文件落地 + SHA-1 是否匹配”判定（:6104-6156）；最后 `Ctx.Report(1, ...)`、`BroadcastDownloadResults(Results)`、`EmitDownloadsFinished(Results)`（:6157-6159）。

`RunSequentialDownloads`（ModPlugin.vb:6164-6245，新路径：Resume / 多源 / 超时 / 限速 / 并发 / 自定义头 / 非实例 Base）：
- `Budget = New PluginDownloadBudget()`（:6165）；`Parallel = Math.Min(8, Math.Max(1, Opts.MaxParallelDownloads))`（:6166）；`Worker` 循环（:6172-6224）按索引取 Plan，`EmitPlanProgress` 发 Waiting / TooLarge / Canceled / Finished（SyncLock Sync 内），Finished 累计 `Ctx.Report(0.01 + 0.97 * Finished / Plans.Count, ...)`（:6220）；并行时起 `New System.Threading.Thread(...) With IsBackground=True`（:6231）并 `Join`；收尾 `Ctx.Report(1, ...)`、`BroadcastDownloadResults(Results, Plans)`、`EmitDownloadsFinished(Results)`（:6241-6244）。
- `RunOnePlan`（:6248-6368）：临时文件 `<target>.pcldownload`（Resume）或 `<target>.pcltmp-<guid>`（:6256）；每文件最多 3 次尝试（:6286），失败按 `PluginSourceOutcome` 分支（:6309-6345）；状态枚举 `Ok/HashMismatch/Retryable/Deterministic/Denied/TooLarge/Canceled`（:5564-5572）。
- `TryDownloadSource`（:6372-6585）：`OpenHttp(Source, ..., 15000? 见 :6403, ...)`（真正实参在 :6403 行起），Resume 用 Range 且只接受 206 + Content-Range 一致（:6370-6371 注释）；临时文件 SHA-1 校验通过才提交目标。
- `EmitPlanProgress`（:6608-6623）：签名 `State|Bytes|Total`；`Downloading` 状态用 `Environment.TickCount` 限流 200ms；`Force=True` 跳过节流。
- `BroadcastDownloadResults`（:6639-6666）：对每条非 Denied/TooLarge/Skipped 的结果再广播一次终态（Finished/Canceled/Failed），失败终态保留高水位字节（新路径）。
- `EmitDownloadsFinished`（:6669-6680）：`Me.LastDownloadResults = Results` 后遍历 `ModPlugin.Plugins.ToList()` 中实现 `IPclPluginDownloads` 的实例，`GuardCall(Target, "批量下载回调", ...)`。
- `EmitDownloadProgress`（:6682-6690）：遍历已加载插件中实现 `IPclPluginDownloadProgress` 的实例，`GuardCall(Target, "下载进度回调", Sub() Hook.OnDownloadProgress(Item))`。回调发生在下载工作线程（调用线程）上，**同步**执行。
- 最近一次结果视图：`LastDownloadResults` 文档在 ModPlugin.vb:6744（API v10 只读视图）。

进度/结果结构缺口（给 B1 的明确事实）：`PluginDownloadFileProgress` 没有 `StartedAt`/`FinishedAt`/`ElapsedMs`；`PluginDownloadItemResult` 没有耗时；`PluginTaskHandle` 只有 `State`（`LoadState`）与 `Progress`，没有开始/结束时间。因此 v12 若要“下载可观测性”（任务状态字段：已收字节、总字节、状态、开始/结束时间），需要新增字段或新类型，现有可直接复用的只有 `BytesReceived`/`TotalBytes`/`State`/`Bytes`/`Status`/`Progress`。

### B1.3 启动器内建下载：`NetFile` / `LoaderDownload` / `LoaderCombo` / `LoaderBase`

`Plain Craft Launcher 2/Modules/Base/ModNet.vb`（`NetFile`，L579 起）：

```vb
Public Class NetFile                                                           'L579
    Public Tasks As New ConcurrentList(Of LoaderDownload)                      'L586
    Public Sources As List(Of NetSource)                                       'L590
    Public LocalPath As String = Nothing                                       'L642
    Public LocalName As String = Nothing                                       'L646
    Public State As NetState = NetState.WaitingToCheck                         'L651
    Public Ex As New List(Of Exception)                                        'L655
    Public Threads As NetThread                                                'L661
    Public FileSize As Long = -2        '−2 未获取；−1 无法获取准确大小        'L666
    Public IsUnknownSize As Boolean = False                                    'L670
    Public ReadOnly Property IsNoSplit As Boolean  'IsUnknownSize OrElse FileSize < 1 MiB  'L674-678
    Private Cache As MemoryStream                                              'L682
    Public DownloadDone As Long = 0                                            'L687
    Public Check As FileChecker                                                'L691
    Public SimulateBrowserHeaders As Boolean                                   'L695
    Private SpeedLastTime As Long = GetTimeMs()                                'L700
    Public ReadOnly Property Speed As Long   '200ms 窗口估算 Byte/s               'L708-718
    Public IsCopy As Boolean = False                                           'L724
    Public ReadOnly Property Progress As Double  '由 State/DownloadDone/FileSize 计算  'L728-750
End Class
```

注意：`NetFile` **没有**开始/结束时间戳字段；`NetState` 可见的成员经使用处确认有 `WaitingToCheck`、`WaitingToDownload`、`Connecting`、`Reading`、`Downloading`、`Merging`、`Finished`、`Canceled`（定义在 ModNet.vb 内其它位置）。

`LoaderDownload`（ModNet.vb:1312 起，继承 `LoaderBase`）：

```vb
Public Class LoaderDownload                                                    'L1312
    Inherits LoaderBase
    Public Files As ConcurrentQueue(Of NetFile)                                'L1320
    Private FileRemain As Integer                                              'L1324
    Public Overrides Property Progress As Double                               'L1330-1340
    Public Property FailCount As Integer                                       'L1345
    Public Sub RefreshStat()   '由 NetManager 每 0.1 秒调用，按 File.Progress 加权平均 'L1375-1391
    Public Sub New(Name As String, FileTasks As IEnumerable(Of NetFile))       'L1393-1396
    Public Overrides Sub Start(Optional Input As Object = Nothing, Optional IsForceRestart As Boolean = False) 'L1397
        '去重 by LocalPath；State = LoadState.Loading                            'L1400-1405
        If ModPlugin.IsDownloadLoader(Name) Then ModPlugin.RaiseDownloadStarted(Name) 'L1406
        RunInNewThread(..., "L/下载 " & Uuid)                                   'L1408/1474
        'Dim NewFiles = NetManager.Start(Me)                                    'L1431
        '已存在文件查找 / 复制等（CheckExistingFiles :1476）
    End Sub
    Public Sub OnFileFinish(File As NetFile)                                   'L1568-1575
    Public Sub OnFinish()                                                      'L1576-1583
        'State = LoadState.Finished；If ModPlugin.IsDownloadLoader(Name) Then ModPlugin.RaiseDownloadFinished(Name, True) 'L1580-1582
    End Sub
    Public Sub OnFileFail(File As NetFile)                                     'L1584-1590
    Public Overrides Sub Failed(Ex As Exception)                               'L1591-1593
    Public Sub OnFail(ExList As List(Of Exception))                            'L1594
        'If ModPlugin.IsDownloadLoader(Name) Then ModPlugin.RaiseDownloadFinished(Name, False) 'L1595
        'State = LoadState.Failed                                               'L1612
    End Sub
End Class
```

`NetManagerClass`（ModNet.vb:1639 起）是宿主下载的集中管理器：

```vb
Public Class NetManagerClass                                                   'L1639
    Public AllFiles As New ConcurrentDictionary(Of String, NetFile)            'L1646
    Public Tasks As New ConcurrentBag(Of LoaderDownload)                       'L1651
    Public DownloadDone As Long = 0                                            'L1656
    '未完成文件数等字段在 :1658 之后
    Public Function Start(Task As LoaderDownload) As List(Of NetFile)          'L1802
        'StartManager()；清理缓存；... 返回新开始下载的文件列表
End Class
```

`ModLoader.vb`：`LoaderBase`（:7 起）与 `LoaderCombo(Of InputType)`（:467 起）：

```vb
Public Module ModLoader                                                        'L1
    Public MustInherit Class LoaderBase Implements ILoadingTrigger             'L7
        Public Uuid As Integer = GetUuid()                                     'L16
        Public Name As String = "未命名任务 " & Uuid & "#"                      'L20
        Public ReadOnly LockState As New Object                                'L24
        Public Parent As LoaderBase = Nothing                                  'L28
        Public Event OnStateChangedThread(Loader As LoaderBase, NewState As LoadState, OldState As LoadState) 'L55
        Public HasOnStateChangedThread As Boolean = False                      'L56
        Public Event OnStateChangedUi(...)                                     'L61
        Public WriteOnly Property OnStateChanged As Action(Of LoaderBase)      'L65-69
        Public Event PreviewFinish(Loader As LoaderBase)                       'L74
        Public Property State As LoadState                                     'L83
            ' Set: RunInUi(OnStateChangedUi)；If HasOnStateChangedThread Then RunInThread(OnStateChangedThread) 'L95-107
        Private _State As LoadState = LoadState.Waiting                        'L110
        Public Property LoadingState As ...                                    'L111
        Public Property [Error] As Exception = Nothing                         'L127
        Public Block As Boolean = True                                         'L131
        Public Show As Boolean = True                                          'L135
        Public IsForceRestarting As Boolean = False                            'L140
        Public Overridable Property Progress As Double                         'L146-164
        Public Property ProgressWeight As Double = 1                           'L182
        Public MustOverride Sub Start(Optional Input As Object = Nothing, Optional IsForceRestart As Boolean = False) 'L185
        Public MustOverride Sub Cancel()                                       'L186
        Public MustOverride Sub Failed(Ex As Exception)                        'L187
        Public Sub WaitForExit(Optional Input As Object = Nothing, ...)        'L210-228（调用 Start 并轮询 State）
        Public Sub WaitForExitTime(Timeout As Integer, ...)                    'L234-251
    End Class
    Public Class LoaderCombo(Of InputType) Inherits LoaderBase                 'L467
        Public Overrides Property Progress As Double   '按 ProgressWeight 加权平均 'L470-490
        Public Loaders As New List(Of LoaderBase)                              'L492
        Public Input As InputType                                              'L493
        Public Sub New(Name As String, Loaders As IEnumerable(Of LoaderBase))  'L494-505（订阅子加载器 OnStateChangedThread）
        Public Overrides Sub Start(...)   'State=Loading 后 RunInThread(Update) 'L512-530
        Public Overrides Sub Cancel()                                           'L531-547
        Public Overrides Sub Failed(Ex As Exception)                            'L548-558
        Private Sub SubTaskStateChanged(...)                                    'L563-580
        Private Sub Update()   '按 Block 顺序启动子加载器；全部完成 State=Finished 'L584-643
        Public Shared Sub GetLoaderList(Loader As Object, ByRef List As List(Of LoaderBase), Optional RequireShow As Boolean = True) 'L648-653
        Public Function GetLoaderList(Optional RequireShow As Boolean = True) As List(Of LoaderBase) 'L663-667
    End Class
    '任务栏（任务管理页）
    Public LoaderTaskbar As New ConcurrentList(Of LoaderBase)                  'L672
    Public LoaderTaskbarProgress As Double = 0                                 'L673
    Public Function LoaderTaskbarSubLoaders(Loader As LoaderBase) As List(Of LoaderBase) 'L679-686
    Public Sub LoaderTaskbarAdd(Of T)(Loader As LoaderCombo(Of T))             'L687-691
    Public Sub LoaderTaskbarProgressRefresh()                                  'L692-729（自动移除结束/取消的任务 :697-704）
    Public Function LoaderTaskbarProgressGet() As Double                       'L730-738
End Module
```

`ModDownloadLib.vb`：只使用这些类型，不定义它们。示例登记点：
- 创建 `LoaderDownload`：:22-23、:39、:61、:64、:92、:105、:202-203、:241、:278-279、:286、:546、:699、:804、:955、:1171、:1222、:1640、:1673、:1700、:1855、:1862、:1936。
- `LoaderCombo` 构造 + `With {.OnStateChanged = AddressOf LoaderStateChangedHintOnly}`：:40、:65、:93、:106、:244、:289、:376、:806、:958、:1642、:1866、:1873、:1881、:1887、:1893、:1899、:1905、:1937、:2025、:2101。
- `NetFile` 构造：:19、:23、:203、:221、:279、:544、:696、:804、:941、:947、:1156、:1164、:1640、:1668、:1696、:1853、:1860。
- `LoaderTaskbarAdd(Loader)` 调用：:246、:291、:378、:808、:960、:1644、:2028、:2128；之前常有 `For Each OngoingLoader In LoaderTaskbar.ToList()` 去重检查（:194、:270、:370、:774、:929、:1628）。

### B1.4 “启动器目前是否有集中下载任务列表？最可行的登记点在哪？”

结论：**没有集中的下载任务列表**。目前有两处“半集中”登记：

1. `LoaderTaskbar`（`Plain Craft Launcher 2/Modules/Base/ModLoader.vb:672`，`ConcurrentList(Of LoaderBase)`）：全局唯一、任务管理页直接读取（`Pages/PageSpeedLeft.xaml.vb:35-73`），只接受 `LoaderCombo(Of T)`（`LoaderTaskbarAdd(Of T)(Loader As LoaderCombo(Of T))` :687）或直接 `LoaderTaskbar.Add(...)`（ModSecret.vb:481、ModPlugin.vb:3448 直接 Add 了 `LoaderTask`）。`LoaderTaskbarProgressRefresh`（:692，定时由 ModMain.vb:1025 调用）会在全部任务结束或任务 Waiting/Canceled 时**自动移除**卡片（:697-704），所以它不能持久保存“历史/已完成”任务，也不含时间戳；其子任务可经 `LoaderTaskbarSubLoaders`（:679）展开为底层 `LoaderDownload`，但 `LoaderDownload` 也没有时间字段。
2. `NetManager.Tasks`（ModNet.vb:1651，`ConcurrentBag(Of LoaderDownload)`）：只记录真正交给 `NetManager.Start` 的 `LoaderDownload`（ModNet.vb:1431 → :1802），所有内建下载（安装、资源下载、插件旧路径 `RunLegacyDownloads` 的 `New LoaderDownload` 同样走 `NetManager.Start`）都会流经这里。**最可行的统一登记点**是 `NetManagerClass.Start(Task As LoaderDownload) As List(Of NetFile)`（ModNet.vb:1802）——签名已固定、每建一个 `LoaderDownload` 必经；若需要“任务级开始/结束时间”，可在此处登记时间，并在 `LoaderDownload.OnFinish`（ModNet.vb:1576）/ `OnFail`（:1594）/ `Cancel` 收尾处记结束时间；若需要插件任务也进入同一列表，则插件侧唯一公开入口是 `PluginTaskManager.Run`（ModPlugin.vb:3426）与 `PluginTaskHandle`（:3254）。

---

## S5. 事件时间与顺序

### S5.1 `PluginEvents` 常量与 `GetSignature`

`Plain Craft Launcher 2/Modules/ModPlugin.vb:2786-2838`：

```vb
Public Class PluginEvents                                                        'L2786
    Public Const LauncherReady As String = "启动器就绪"                          'L2787
    Public Const PageChanged As String = "页面切换"                              'L2788
    Public Const GameLaunching As String = "游戏启动前"                          'L2789
    Public Const GameLaunched As String = "游戏启动后"                           'L2790
    Public Const GameExited As String = "游戏退出"                               'L2791
    Public Const InstanceChanged As String = "实例切换"                          'L2792
    Public Const ThemeChanged As String = "主题切换"                             'L2793
    Public Const LinkRoomCreated As String = "联机创建"                          'L2794
    Public Const LinkRoomJoined As String = "联机加入"                           'L2795
    Public Const LinkRoomClosed As String = "联机关闭"                           'L2796
    Public Const DownloadStarted As String = "下载开始"                          'L2797
    Public Const DownloadFinished As String = "下载完成"                         'L2798
    Public Const Closing As String = "关闭前"                                   'L2799
    Public Const PluginInstalled As String = "插件安装"                         'L2800
    Public Const PluginUninstalled As String = "插件卸载"                       'L2801
    Public Shared Function All() As String()                                    'L2804-2808（返回以上 15 个）
    Public Shared Function GetSignature(EventName As String) As String          'L2811-2838
        ' 按 ToLowerInvariant 匹配：LauncherReady "()"；PageChanged "(page As Integer, subType As Integer)"；
        ' GameLaunching/GameLaunched "(info As PluginLaunchInfo)"；GameExited "(info As PluginLaunchInfo, exitCode As Integer)"；
        ' InstanceChanged "(instanceName As String)"；ThemeChanged "(isDark As Boolean)"；LinkRoomCreated "(invite As String)"；
        ' LinkRoomJoined/LinkRoomClosed/Closing "()"；DownloadStarted "(target As String)"；
        ' DownloadFinished "(target As String, success As Boolean)"；PluginInstalled/PluginUninstalled "(pluginId As String, version As String)"；
        ' Else "(...)"
End Class
```

### S5.2 订阅 API `Host.Events.On`（`PluginEventBus`，ModPlugin.vb:2938-3113）

```vb
Public Class PluginEventBus                                                      'L2938
    Friend Property OwnerInfo As ModPlugin.PluginInfo                           'L2940
    Private Class Subscription : Handler As [Delegate] : Priority As Integer : OnlyOnce As Boolean : Owner As String : End Class 'L2942-2947
    Private ReadOnly _Handlers As New Dictionary(Of String, List(Of Subscription))(StringComparer.OrdinalIgnoreCase) 'L2949
    Public Sub [On](EventName As String, Handler As [Delegate])                 'L2954（v5 兼容两参数重载，不能删）
        [On](EventName, Handler, 0, False, "")
    End Sub
    Public Sub [On](EventName As String, Handler As [Delegate], Optional Priority As Integer = 0, Optional OnlyOnce As Boolean = False, Optional Owner As String = "") 'L2958
        If String.IsNullOrWhiteSpace(EventName) OrElse Handler Is Nothing Then Return
        If OwnerInfo IsNot Nothing AndAlso Not OwnerInfo.HasPermission("events") Then   'L2961
            OwnerInfo.AddEvent($"没有 events 权限，订阅被拒绝：{EventName}")
            PluginDevLog.Trace("事件总线", $"拒绝订阅 {EventName}：缺少 events 权限")
            Return
        End If
        SyncLock _Handlers : ... Items.Add(New Subscription With {.Handler = Handler, .Priority = Priority, .OnlyOnce = OnlyOnce, .Owner = If(Owner, "")}) : End SyncLock 'L2966-2973
        PluginDevLog.Trace("事件总线", $"订阅 {EventName}{PluginEvents.GetSignature(EventName)}（优先级 {Priority}{If(OnlyOnce, "，一次性", "")}）") 'L2974
    End Sub
    Public Sub Once(EventName As String, Handler As [Delegate], Optional Priority As Integer = 0) 'L2978
    Public Sub Off(EventName As String, Handler As [Delegate])                  'L2983-2994
    Public Function SubscriberCount(EventName As String) As Integer             'L2997-3003
    Public Function SubscriberSummary() As List(Of String)                      'L3006-3015
    Private Shared Function AdaptArguments(Handler As [Delegate], Args As Object()) As Object() 'L3023-3053（v5 (String,String) 参数适配 Integer 等）
    Private Shared Function ConvertValue(Value As Object, Target As Type) As Object 'L3055-3065
    Public Function Emit(EventName As String, ParamArray Args As Object()) As Integer 'L3066-3100
        ' 锁内快照并按 Priority 降序（OrderByDescending 稳定）: L3069-3078
        ' For Each Item In Snapshot: Item.Handler.DynamicInvoke(AdaptArguments(Item.Handler, Args)) : Executed += 1 'L3080-3083
        ' Catch: PluginDevLog.Error("事件总线", ...) + NotePluginFailure(OwnerInfo, "事件" & EventName, ex) + Logger.Error 'L3084-3088
        ' OnlyOnce 在处理器执行后从 _Handlers 移除 'L3089-3097（已过时：v12 实现改为在捕获快照时认领并移除，见 api-v12-contract.md 2.3.3 TakeSnapshot）
    End Function
    Public Sub EmitAsync(EventName As String, ParamArray Args As Object())      'L3103-3112（Task.Run 里调 Emit）
End Class
```

`Host.Events` 属性在 ModPlugin.vb:7300（`Public ReadOnly Events As New PluginEventBus()`）；`PluginHost` 构造函数把 `Me.Events.OwnerInfo = Info`（:4740）。

### S5.3 分发：`EmitPluginEvent` 与 `Raise*`

`Plain Craft Launcher 2/Modules/ModPlugin.vb:3453-3466`：

```vb
Public Function EmitPluginEvent(EventName As String, ParamArray Args As Object()) As Integer 'L3454
    Dim Count As Integer = 0
    Dim Subscribers As Integer = 0
    For Each Info In Plugins.ToList()
        If Info.Loaded AndAlso Info.Host IsNot Nothing Then
            Count += Info.Host.Events.Emit(EventName, Args)                 'L3459（每个插件一个独立总线，同步）
            Subscribers += Info.Host.Events.SubscriberCount(EventName)
        End If
    Next
    PluginDevLog.Write(If(Subscribers = 0, PluginDevLog.LevelTrace, PluginDevLog.LevelInfo), "事件",
                       $"{EventName}{PluginEvents.GetSignature(EventName)} → 执行 {Count} 个处理器（共 {Subscribers} 个订阅）") 'L3463-3464
    Return Count
End Function
```

`Raise*` 分发函数（ModPlugin.vb:2233-2480）：每个先遍历旧式接口处理器（`PluginEventHandlers` / `PluginLifecycleHandlers` / `PluginLinkHandlers` / `PluginClosingHandlers`，`Try/Catch` + `NotePluginFailure`），再调 `EmitPluginEvent`；均为**同步**执行，在调用者线程上跑完所有处理器才返回：

| Raise 函数（签名） | 定义行 | Emit 行 | 备注 |
| --- | --- | --- | --- |
| `RaiseLauncherReady()` | :2233 | :2241 | 触发后再 `RunInUi` 刷新主页插件卡片 :2244 |
| `RaisePageChanged(Page As Integer, Optional SubType As Integer = -1)` | :2255 | :2263 | |
| `RaiseGameLaunching(Info As PluginLaunchInfo)` | :2267 | :2283 | 另跑 `IPclPluginServerSync.OnBeforeLaunch`（`GuardCallTimed` 15000ms）:2276-2282 |
| `RaiseGameLaunched(Info As PluginLaunchInfo)` | :2287 | :2303 | 另跑 `OnAfterLaunch`（5000ms）:2296-2302 |
| `RaiseGameExited(Info As PluginLaunchInfo, ExitCode As Integer)` | :2309 | :2319 | 走 `PluginLifecycleHandlers` |
| `RaiseInstanceChanged(InstanceName As String)` | :2323 | :2332 | |
| `RaiseThemeChanged(IsDark As Boolean)` | :2336 | :2345 | |
| `RaiseLinkRoomCreated(Invite As String)` | :2349 | :2358 | |
| `RaiseLinkRoomJoined()` | :2362 | :2371 | |
| `RaiseLinkRoomClosed()` | :2375 | :2384 | |
| `RaiseDownloadStarted(Target As String)` | :2431 | :2439 | 先 `PluginDownloadHandlers.OnDownloadStarted` |
| `RaiseDownloadFinished(Target As String, Success As Boolean)` | :2443 | :2452 | 先 `PluginDownloadHandlers.OnDownloadFinished` |
| `RaiseClosing() As Boolean` | :2456 | :2458 | 先 Emit Closing，再 `PluginClosingHandlers.OnClosing`；有插件要求取消关闭返回 True |
| `RaisePluginInstalled(Info As PluginInfo)` | :2472 | :2474 | |
| `RaisePluginUninstalled(Id As String, Version As String)` | :2478 | :2479 | |

辅助：`IsDownloadLoader(Name As String) As Boolean`（ModPlugin.vb:2388-2391）：名称含“下载”或“Download”（OrdinalIgnoreCase）才触发下载事件。

### S5.4 触发点（`Raise*` / `EmitPluginEvent` 调用位置）

仓库内调用点（grep 核对）：

- `Plain Craft Launcher 2/FormMain.xaml.vb:1055`、`:1065` → `RaiseLauncherReady()`（启动完成）；`:1204` → `RaiseClosing()`；`:3002` → `RaisePageChanged(CInt(Stack.Page), CInt(SubType))`（任何入口切页统一广播，`:3003` 注释）。
- `Plain Craft Launcher 2/Modules/Minecraft/ModMinecraft.vb:187` → `RaiseInstanceChanged(If(value?.Name, ""))`。
- `Plain Craft Launcher 2/Modules/Minecraft/ModLaunch.vb:1214` → `RaiseGameLaunching(PluginInfo)`；`:2173` → `RaiseGameLaunched(McLaunchPluginInfo)`；`:2244` → `RaiseGameExited(McLaunchPluginInfo, PluginExitCode)`。
- `Plain Craft Launcher 2/Pages/PageSetup/PageSetupUI.xaml.vb:351` → `RaiseThemeChanged(Not IsLight)`。
- `Plain Craft Launcher 2/Pages/PageLink/PageLinkMain.xaml.vb:390` → `RaiseLinkRoomCreated(...)`；`:392` → `RaiseLinkRoomJoined()`；`:448`、`:1047` → `RaiseLinkRoomClosed()`。
- `Plain Craft Launcher 2/Modules/ModPlugin.vb:1477`、`:3970` → `RaisePluginInstalled(Info)`；`:1922` → `RaisePluginUninstalled(Id, Version)`。
- `Plain Craft Launcher 2/Modules/Base/ModNet.vb:1406` → `RaiseDownloadStarted(Name)`（`LoaderDownload.Start` 内，`State=Loading` 之后、开线程之前）；`:1582` → `RaiseDownloadFinished(Name, True)`（`OnFinish` 内）；`:1595` → `RaiseDownloadFinished(Name, False)`（`OnFail` 内）；三处都有 `If ModPlugin.IsDownloadLoader(Name)` 闸门。
- `Plain Craft Launcher 2/Pages/PagePlugin.xaml.vb:374` → `ModPlugin.EmitPluginEvent(Arg)`（插件页开发模式/控制台手动派发，直接调 `EmitPluginEvent`）。
- 事件触发的线程：`Raise*` 由各调用点所在线程触发，`Emit`/`EmitPluginEvent` 均**不切线程、不排队**，处理器在调用线程上同步执行；`EmitAsync`（ModPlugin.vb:3103）是唯一异步入口（`Task.Run` → 线程池，不保证顺序）。
- 额外：`LoaderBase.State` 的 setter（ModLoader.vb:87-109）会把 `OnStateChangedUi` 通过 `RunInUi` 投到 UI 线程、把 `OnStateChangedThread` 通过 `RunInThread` 投到工作线程（仅 `HasOnStateChangedThread=True` 时）；`Progress` 变化（ModLoader.vb:157-162）只 `RaiseEvent ProgressChanged`，不切线程。
- `RaiseDownloadStarted/Finished` 只覆盖 `LoaderDownload` 类；`HttpGetString` / `HttpDownload*` / `DownloadFiles` 的 `PluginTaskManager` 任务本身不会触发这两个事件（`DownloadFiles` 走进度回调 `IPclPluginDownloadProgress` 与任务完成回调 `PluginTaskHandle.Completed`）。

---

## 关键风险 / 坑

1. **编码**：`Plain Craft Launcher 2/Modules/ModPlugin.vb` 必须 **UTF-8 无 BOM、纯 LF**（实测当前 CRLF=False、BOM=False）。`docs/*.md` 同样 LF 无 BOM。`tools\*.ps1`、`build.ps1` 反而必须 UTF-8 **BOM + CRLF**。改文件用字节精确重写（`[IO.File]::ReadAllBytes` → `UTF8.GetString` → `WriteAllBytes` + `New-Object IO.UTF8Encoding($hasBom)`），不要经过会重加 BOM 的文本管线（曾出现双 BOM）。改后跑 `tools\preflight.ps1 -AllowDirty`，其中 encoding/parse/version/attribute/privacy 段会拦。
2. **`Option Strict Off`**（各 `.vbproj`；`OptionExplicit On`、`OptionInfer On`）：隐式窄化/字符串转数字不会报编译错，但运行时可能 `InvalidCastException`；评审批量改签名时尤其注意重载与可选参数。VB 语法无 `;`/花括号换行规则不同；`On Error Resume Next` 在 ModNet.vb（如 `LoaderDownload.FailCount` setter :1353）出现，别模仿。
3. **命名与可见性风格**：`ModPlugin.vb` 顶层是 `Public Module ModPlugin`，模块级公开常量/函数用 PascalCase（`ApiVersionUi`、`RaiseDownloadStarted`）；`Friend` 用于内部类（`PluginDownloadBatch`、`PluginTaskCompletion`），`Private` 用于实现（`OpenHttp`、`NormalizePluginHeaders`、`PluginDownloadPlan`）；字段 `_Handlers`/`_States`/`_Lock` 下划线前缀，局部变量 PascalCase（`Dim RequestOptions As ...`、`Dim Target As String`）。保持现有风格，别引入 `m_` 或 camelCase。
4. **`OpenHttp` 不是公开 API**：`Private Function OpenHttp` 在 `PluginHost` 内（ModPlugin.vb:7051），v12 若要新公开 HTTP 能力应在 `PluginHost` 增加公开方法并复用 `OpenHttp`，不要改 `Private` 为 `Public` 暴露内部签名（`Net.HttpWebResponse` 不属于插件契约）。
5. **`ApiVersionUi` 位置**：`Plain Craft Launcher 2/Modules/ModPlugin.vb:477`（当前 11）。v12 要把所有新接口/事件/字段放好后把它改为 12；`GetSignature` 里新事件要加分支（:2811-2838），`PluginEvents.All()`（:2805-2807）也要补。`ApiVersion`（:15，仍为 1）是清单内部版本，不要当兼容闸门。
6. **`plugin.json` 的 `minApiVersion` 校验**共有三处：加载 DLL 前 `If Info.MinApiVersion > ApiVersionUi Then Info.[Error] = ...; Return`（ModPlugin.vb:1277-1281）；导入安装时 `Return ImportFail("ERR_MIN_API", ...)`（:3872-3874）；清单解析读 `Json("minApiVersion")` 到 `Info.MinApiVersion`（:2011-2015）。另外插件页显示最低 API（`Pages/PagePlugin.xaml.vb:442`）、导出插件清单时写 `{"minApiVersion", ApiVersionUi}`（ModPlugin.vb:3839）。改 `ApiVersionUi` 不会自动影响已装插件，但新导出/校验都跟着变。
7. **事件顺序/线程**：`Emit` 在调用线程同步执行，处理器异常被捕获并计入插件熔断（`NotePluginFailure`），`OnlyOnce` 处理器在执行后才移除（已过时：v12 已改为后台单线程按发布顺序投递，`OnlyOnce` 在捕获快照时即认领并移除，见 api-v12-contract.md 2.3.1/2.3.3）；`EmitAsync` 走线程池且**不保序**。新增事件时若要求“时间与顺序”可观测，需明确在哪个线程、是否排队；不要假设 UI 线程（`RaiseDownloadStarted/Finished` 在下载线程触发，`RaiseGameLaunching/Launched/Exited` 在启动流程线程触发）。
8. **`PluginEventBus.On` 两参数重载**（:2954）为已编译 v5 插件保留，删了会 `MissingMethodException`；给 `On` 加参数时必须保留或新增独立重载。
9. **`LoaderTaskbar` 会自动移除卡片**（ModLoader.vb:697-704）：任何基于它的“可观测性”都会丢历史；`LoaderTaskbarAdd` 接受 `LoaderCombo(Of T)`，直接 `Add(LoaderTask)` 的既有调用（ModPlugin.vb:3448、ModSecret.vb:481）也是先例。
10. **旧下载路径 `RunLegacyDownloads` 的坑**：不能调 `Loader.WaitForExit()`（会以 `Input=Nothing` 再次 `Start()` 重新下载，ModPlugin.vb:6094）；`NetFile` 状态映射里 `WaitingToCheck/WaitingToDownload/Connecting → Waiting`，其余非终态一律 `Downloading`（:6048-6053）；`NetFile.FileSize` 的 `-2/-1` 是哨兵值（ModNet.vb:666）。
11. **隐私**：仓库公开，文档/注释禁止写本机绝对路径（如 `F:\`）、Windows 用户名、计算机名、公网 IP；用仓库相对路径或 `<仓库目录>` 占位。`tools\preflight.ps1` 的 privacy 段会拦截。
