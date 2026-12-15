# PCL Harness API v12（3.13.0）施工契约

> 状态：**冻结，可直接照抄施工**。基线：PCL Harness 3.12.4 / API v11。
> 适用仓库：PCL Harness（VB.NET / WPF，.NET Framework 4.8）。
> 本文件只使用仓库相对路径；所有行号以 3.12.4 基线（`Plain Craft Launcher 2\Modules\ModPlugin.vb` 共 7350 行）为准，行号漂移时以「唯一锚文本」定位。
> 关联只读调研：`docs\agents\api-v12-context.md`（SCOUT-1）。
> 本文档合并交付三件事：**A1 HTTP 响应层**、**B1 下载可观测性**、**S5 事件时间与顺序**。目标版本 **3.13.0 / API v12**。

---

## 1. 概述与兼容性声明

### 1.1 交付范围

| 编号 | 能力 | 公开入口 |
| --- | --- | --- |
| A1 | HTTP 响应层 | `PluginHost.HttpRequest(Url)` / `PluginHost.HttpRequest(Url, Options)` → `PluginHttpResponse` |
| B1 | 下载可观测性 | `PluginHost.Downloads`（`PluginDownloadManager`：`List()`、`[Get](id)`、`Cancel(id)`）；`下载开始`/`下载完成` 事件载荷补全；新事件 `下载进度` |
| S5 | 事件时间与顺序 | `PluginEventEnvelope`（`EventId`/`EventName`/`TimeUtc`/`Args`）；`PluginEventHandler`；`Host.Events.OnEnvelope(...)`；宿主事件改为后台单线程队列 `PCL-PluginEvents` 按序投递 |

### 1.2 兼容性声明

1. **v11 及更早插件零改动可用**：不删除、不修改任何既有公开类型、属性、方法、枚举值、事件常量值、事件委托签名；不新增权限名（复用 `net` 与 `events`）。
2. **版本号**：`Plain Craft Launcher 2\Modules\ModPlugin.vb:477` 的 `Public Const ApiVersionUi As Integer = 11` 改为 `12`（CODE-1 在全部新成员落盘后改）。`ApiVersion`（同文件 :15，仍为 1）是清单内部版本，**不得**改动。
3. **minApiVersion 语义不变**：加载 DLL 前 `If Info.MinApiVersion > ApiVersionUi Then…`（:1277-1281）、导入安装 `ERR_MIN_API`（:3872-3874）、声明读取（:2011-2015）、导出清单写 `ApiVersionUi`（:3839）全部沿用；`minApiVersion <= 11` 的旧插件继续加载并按旧行为运行，引用 v12 API 的插件声明 `minApiVersion = 12`。
4. **不改变既有行为**：
   - `HttpGetString`、`HttpDownload`、`HttpDownloadResult` 的权限、白名单、重定向、大小上限、异常与返回值**语义完全不变**（仅共用的私有 `OpenHttp` 被拆成带最终 URL 的私有核心，旧签名保留为包装）。
   - 例外（3.13.0 缺陷修复）：`HttpGetString` 原先用 .NET Framework 的 `StreamReader` 读响应，流结束时解码器不刷新，响应末尾不完整的 UTF-8 多字节序列会被整段丢弃（返回文本少字）；现改为与 `HttpRequest.Text` 一致，先按字节读取再整体解码，残缺序列变为 U+FFFD。其余语义不变。
   - `PluginHttpOptions` 字段不变（A1 直接复用 Method/Headers/Body/ContentType）。
   - `Host.Events.On(name, handler)`、`Once`、`Off`、`SubscriberCount`、`Emit`、`EmitAsync` 的签名与返回值语义保持不变；`Emit` 仍是**调用线程同步**执行并返回成功执行的处理器数。
   - `IPclPluginEvents` / `IPclPluginDownloads` / `IPclPluginDownloadProgress` / `IPclPluginModpack` 等接口回调的线程与时机不变。
5. **有意的行为更新（已批准，写入文档与更新记录）**：
   - `Host.Events.On` 订阅的**宿主事件**改为在专用后台线程 `PCL-PluginEvents` 上按入队顺序（FIFO）逐个投递；处理器不再在触发线程/UI 线程上执行，需要 UI 的插件自行 `RunInUi`。**插件自己通过 `Host.Events.Emit` 触发的事件仍是同步直接投递**（保住返回值语义）。
   - `EmitPluginEvent` 返回值改为「入队的订阅数」（不再代表同步执行数；异步投递下无法同步得知执行数）。
   - 旧事件 `下载开始` 由 1 个参数扩展为 4 个、`下载完成` 由 2 个参数扩展为 8 个（旧参数在前、顺序不变）。`PluginEventBus.AdaptArguments` 改为「处理器声明了几个参数就传前几个（非 ParamArray）」：只声明旧签名的处理器（如 `Sub(Target As String)`）继续正常执行；声明了更多参数但事件参数不够的处理器仍按原有方式失败并记日志。
   - `PluginEvents.GetSignature("下载开始"/"下载完成")` 返回新的完整签名；`PluginEvents.All()` 增加 `下载进度`（共 16 个）。
6. **明确的范围裁剪（B1 启动器内建下载）**：
   - 启动器内建下载只跟踪**顶层 `LoaderDownload`**，来源是既有 `ModPlugin.RaiseDownloadStarted / RaiseDownloadFinished` 事件流（由 `LoaderDownload.Start/OnFinish/OnFail` 在名称包含 `下载` 或 `Download` 时触发，见 `Plain Craft Launcher 2\Modules\Base\ModNet.vb:1406 / 1582 / 1595`），**不修改 `ModNet.vb`**。
   - 内建下载仅记录：任务 ID（`launcher-N`）、名称、状态、开始/结束时间；**不提供字节统计**（`BytesReceived = 0`、`TotalBytes = -1`），**不支持 `Cancel`**（恒返回 `False`）；取消导致未触发 `RaiseDownloadFinished` 的，记录保持 `Running`，6 小时后由 `List/Get/Cancel` 的刷新逻辑标记为 `Failed`（错误信息见 7.4）。
   - 插件旧下载路径 `RunLegacyDownloads` 内部自建的 `LoaderDownload`（标题固定以 `插件下载：` 开头）**不**重复登记为 `Launcher` 任务，只产生 `dl-N` 插件任务（避免同一批下载出现两条记录）。
   - `HttpGetString` / `HttpDownload` / `HttpRequest` 这类单次 HTTP 调用**不**进入 `Host.Downloads`；`Host.Downloads` 只登记 `DownloadFiles` 批次与上述内建下载事件。

### 1.3 版本号与更新记录说明

- `Plain Craft Launcher 2\Modules\Base\ModBase.vb` 的 `VersionBaseName`（3.12.4 → 3.13.0）与 `doc\更新记录.md` 的版本号/`FormMain.xaml.vb` 的 `LastVersion` 属于**发版动作**，不在本契约的四个工单内；`DOC-1` 只负责在 `docs\更新记录.md` 末尾追加 `## §<未发布> …（3.13.0）` 条目（标题后缀必须带 `待发版`，使 `tools\preflight.ps1` 的更新记录检查通过），发版时再去掉「待发版」。其它文档不得写不存在的发布号。

---

## 2. 类型与成员契约

> 所有新 VB 代码：`Option Strict Off` 风格、`Class` + `Property`、`Enum … End Enum`、中文注释；只用 .NET Framework 4.8 已有类型（`System.Net.HttpWebRequest/HttpWebResponse`、`System.Collections.Concurrent.ConcurrentQueue`、`System.Threading.Thread/AutoResetEvent/Interlocked`、`DateTime`、`Environment.TickCount` 等），不引入外部依赖。所有新类型/成员放在 `Public Module ModPlugin` 内（`PluginHost` 的成员放进 `Public Class PluginHost` 内）。

### 2.1 A1：HTTP 响应层

#### 2.1.1 新类型 `PluginHttpResponse`

插入位置：`PluginHttpOptions` 的 `End Class`（:4644）之后。

```vb
''' <summary>
''' 单次 HTTP 请求的完整响应（API v12）。插件通过 Host.HttpRequest 取得。
''' 4xx / 5xx 也以本对象返回（不抛 WebException）；网络层失败才抛异常。
''' </summary>
Public Class PluginHttpResponse
    ''' <summary>响应状态码（不会为 1xx；3xx 已被宿主跟随重定向，除超出上限外不会返回）。</summary>
    Public Property StatusCode As Integer = 0
    ''' <summary>状态原因短语（服务器未给出时为空字符串）。</summary>
    Public Property StatusDescription As String = ""
    ''' <summary>最终响应的 URL（跟随重定向后的地址；未重定向时就是请求地址，相对重定向已解析为绝对地址）。</summary>
    Public Property ResponseUrl As String = ""
    ''' <summary>响应头（名称不区分大小写；同名多值由 .NET 以 ", " 连接；Set-Cookie 会被合并，不保证可逐条还原）。</summary>
    Public Property Headers As Dictionary(Of String, String) = New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
    ''' <summary>响应体原始字节；无响应体时为空数组（永不为 Nothing）。4xx/5xx 读取至多 8 MiB，超出部分丢弃且不抛异常。</summary>
    Public Property Body As Byte() = New Byte() {}
    ''' <summary>按响应头 Content-Type 的 charset 解码的文本（缺省 UTF-8；无法识别 charset 时回退 UTF-8）。无响应体时为空字符串。</summary>
    Public Property Text As String = ""
End Class
```

#### 2.1.2 `PluginHost` 新成员（A1）

插入位置：`PluginHost` 类内、`HttpGetString` 两个重载（:7118-7132）之前或之后均可，建议插在 `HttpGetString` 的 `End Function`（:7132）之后、`HttpDownloadResult` 枚举（:7166）之前。

```vb
    ''' <summary>API v12：发送 HTTP 请求并返回完整响应（状态码、响应头、最终 URL、响应体）。</summary>
    ''' <remarks>需要 net 权限；沿用主机白名单（permissions.net.hosts）与重定向规则；响应体上限 8 MiB。</remarks>
    Public Function HttpRequest(Url As String) As PluginHttpResponse
        Return HttpRequest(Url, Nothing)
    End Function

    ''' <summary>API v12：发送 HTTP 请求并返回完整响应；Options 沿用 PluginHttpOptions（Method / Headers / Body / ContentType）。</summary>
    Public Function HttpRequest(Url As String, Options As PluginHttpOptions) As PluginHttpResponse
        If Not Info.HasPermission("net") Then Throw New UnauthorizedAccessException("插件 " & Info.DisplayName & " 没有 net 权限")
        If String.IsNullOrWhiteSpace(Url) Then Throw New ArgumentException("无效的网址：" & Url, NameOf(Url))
        Dim Opt = If(Options, New PluginHttpOptions())
        Dim RequestOptions As New PluginHttpOptions With {
            .Method = NormalizeHttpMethod(Opt.Method),
            .Headers = NormalizePluginHeaders(Opt.Headers, "HttpRequest"),
            .Body = Opt.Body,
            .ContentType = Opt.ContentType
        }
        Dim Notes As New List(Of String)
        Dim FinalUrl As String = Url
        Try
            Try
                Using Response = OpenHttpWithFinalUrl(Url, FinalUrl, Nothing, 15000, 15000, RequestOptions, Nothing, Notes)
                    Dim Result As New PluginHttpResponse With {
                        .StatusCode = CInt(Response.StatusCode),
                        .StatusDescription = If(Response.StatusDescription, ""),
                        .ResponseUrl = FinalUrl
                    }
                    CopyPluginHttpHeaders(Response.Headers, Result.Headers)
                    Result.Body = ReadPluginHttpBody(Response.GetResponseStream(), True)
                    Result.Text = DecodePluginHttpBody(Result.Body, Result.Headers)
                    Return Result
                End Using
            Catch ex As Net.WebException
                Dim Response = TryCast(ex.Response, Net.HttpWebResponse)
                If Response Is Nothing Then Throw
                Using Response
                    Dim Status As Integer = CInt(Response.StatusCode)
                    If Status < 400 Then Throw
                    Dim Result As New PluginHttpResponse With {
                        .StatusCode = Status,
                        .StatusDescription = If(Response.StatusDescription, ""),
                        .ResponseUrl = FinalUrl
                    }
                    CopyPluginHttpHeaders(Response.Headers, Result.Headers)
                    Result.Body = ReadPluginHttpBody(Response.GetResponseStream(), False)
                    Result.Text = DecodePluginHttpBody(Result.Body, Result.Headers)
                    Return Result
                End Using
            End Try
        Finally
            For Each Note As String In Notes
                Info.AddEvent(Note)
            Next
        End Try
    End Function

    ''' <summary>把 WebHeaderCollection 复制为不区分大小写的字典（同名多值已由 .NET 合并）。</summary>
    Private Shared Sub CopyPluginHttpHeaders(Source As Net.WebHeaderCollection, Target As Dictionary(Of String, String))
        If Source Is Nothing OrElse Target Is Nothing Then Return
        For Each Key As String In Source.AllKeys
            If Key Is Nothing Then Continue For
            Target(Key) = If(Source(Key), "")
        Next
    End Sub

    ''' <summary>读取响应体字节。ThrowOnExceed=True 时超过 8 MiB 抛 IOException（2xx/3xx）；False 时截断到 8 MiB（4xx/5xx）。</summary>
    Private Shared Function ReadPluginHttpBody(Stream As IO.Stream, ThrowOnExceed As Boolean) As Byte()
        Const Limit As Long = 8L * 1024 * 1024
        If Stream Is Nothing Then Return New Byte() {}
        Dim Buffer(8191) As Byte
        Using Reader As New IO.MemoryStream()
            Dim Read As Integer = Stream.Read(Buffer, 0, Buffer.Length)
            While Read > 0
                If Reader.Length + Read > Limit Then
                    If ThrowOnExceed Then Throw New IO.IOException("响应超过 8 MB 上限，已中止")
                    Read = CInt(Limit - Reader.Length)
                    If Read > 0 Then Reader.Write(Buffer, 0, Read)
                    Exit While
                End If
                Reader.Write(Buffer, 0, Read)
                Read = Stream.Read(Buffer, 0, Buffer.Length)
            End While
            Return Reader.ToArray()
        End Using
    End Function

    ''' <summary>按 Content-Type 的 charset 解码响应体；缺省或非法时回退 UTF-8。</summary>
    Private Shared Function DecodePluginHttpBody(Body As Byte(), Headers As Dictionary(Of String, String)) As String
        If Body Is Nothing OrElse Body.Length = 0 Then Return ""
        Dim ContentType As String = Nothing
        Dim Charset As String = Nothing
        If Headers IsNot Nothing Then Headers.TryGetValue("Content-Type", ContentType)
        If Not String.IsNullOrEmpty(ContentType) Then
            For Each Part As String In ContentType.Split(";"c)
                Dim Trimmed As String = Part.Trim()
                If Trimmed.StartsWith("charset=", StringComparison.OrdinalIgnoreCase) Then
                    Charset = Trimmed.Substring(8).Trim().Trim(""""c)
                End If
            Next
        End If
        Try
            Dim Codec As System.Text.Encoding = If(String.IsNullOrEmpty(Charset), System.Text.Encoding.UTF8, System.Text.Encoding.GetEncoding(Charset))
            Return Codec.GetString(Body)
        Catch
            Return System.Text.Encoding.UTF8.GetString(Body)
        End Try
    End Function
```

#### 2.1.3 `OpenHttp` 拆分（保持旧调用点不变）

在 :7051 的 `Private Function OpenHttp(...)` 上做机械拆分：

1. 函数签名行改为：

```vb
    Private Function OpenHttp(Url As String, Optional OnRequest As Action(Of Net.HttpWebRequest) = Nothing, Optional TimeoutMs As Integer = 15000, Optional ReadTimeoutMs As Integer = 15000, Optional RequestOptions As PluginHttpOptions = Nothing, Optional HeaderHost As String = Nothing, Optional Notes As List(Of String) = Nothing) As Net.HttpWebResponse
        Dim FinalUrl As String = Nothing
        Return OpenHttpWithFinalUrl(Url, FinalUrl, OnRequest, TimeoutMs, ReadTimeoutMs, RequestOptions, HeaderHost, Notes)
    End Function

    Private Function OpenHttpWithFinalUrl(Url As String, ByRef FinalUrl As String, Optional OnRequest As Action(Of Net.HttpWebRequest) = Nothing, Optional TimeoutMs As Integer = 15000, Optional ReadTimeoutMs As Integer = 15000, Optional RequestOptions As PluginHttpOptions = Nothing, Optional HeaderHost As String = Nothing, Optional Notes As List(Of String) = Nothing) As Net.HttpWebResponse
```

2. 新函数体 = 原 `OpenHttp` 函数体（:7052-7114），并只加两处：
   - 在 `Dim Current = Url`（:7052）的**下一行**加：`FinalUrl = Current`
   - 在 `Current = New Uri(New Uri(Current), Location).AbsoluteUri`（:7105）的**下一行**加：`FinalUrl = Current`

> 旧 `OpenHttp` 的调用点（`HttpGetString` :7143、`HttpDownload` :7245 等）不改动；`HttpGetString`/`HttpDownload` 行为零变化（3.13.0 仅按 1.2 第 4 条例外修复了 `HttpGetString` 末尾不完整 UTF-8 序列被丢弃的问题，见 §2.1.2 与 §3 第 22 行）。

#### 2.1.4 A1 语义（必须逐条实现/验证）

| 项 | 规格 |
| --- | --- |
| 权限 | 需要 `net`；无权限抛 `UnauthorizedAccessException("插件 {DisplayName} 没有 net 权限")`（与 `HttpGetString` 一致） |
| 主机白名单 | 复用 `EnsureHostAllowed`：`permissions.net.hosts` 为空且非 `net = true` → 抛 `UnauthorizedAccessException`；不在白名单 → 抛 `UnauthorizedAccessException`（`net.dynamic` 走既有交互）；每一跳重定向都重新校验 |
| 请求构造 | `Method` 经 `NormalizeHttpMethod`（GET/HEAD/POST）；`Headers` 经 `NormalizePluginHeaders(…, "HttpRequest")`（≤20 个、名 ≤64、值 ≤1024、禁用报文框架头）；`POST` 时 `Body` 按 UTF-8 发送，`ContentType` 规则同 `OpenHttp`；`GET/HEAD` 忽略 `Body` |
| 重定向 | 复用 `OpenHttp`：最多 5 跳；`Location` 缺失 → `IOException("重定向响应缺少 Location：…")`；第 6 跳 → `IOException("重定向次数过多（超过 5 次）：{Url}")`；301/302 + POST、303 降级为 GET 且不重发请求体；`ResponseUrl` 为最终响应地址 |
| 跨主机丢弃请求头 | 沿用 `OpenHttp` 规则：自定义头只发给 `Url` 的初始主机（或 `HeaderHost`）；重定向到其它主机时不再发送，并记录 `自定义请求头未发送到 {Host}：与 {HostToTrust} 不是同一主机` 到 `Info.AddEvent`（`Notes` 写入） |
| 响应体上限 | 2xx 响应流超过 **8 MiB（8,388,608 字节）** 时抛 `IOException("响应超过 8 MB 上限，已中止")`（与 `HttpGetString` 文案一致）；4xx/5xx 读取至多 8 MiB、超出部分丢弃且不抛异常 |
| 状态码 | 2xx/3xx（3xx 已被跟随）→ 正常返回 `PluginHttpResponse`；**4xx/5xx 不抛异常**，返回对象（`StatusCode`、`StatusDescription`、`Headers`、`Body`/`Text` 可为空、`ResponseUrl` 为出错前最后一跳地址） |
| 异常 | 无 `net` 权限 / 主机被拦 / 非法 URL / 非法 Method 或 Headers → `UnauthorizedAccessException`、`ArgumentException`；DNS/连接/超时/TLS 等网络失败 → `Net.WebException`（`Response Is Nothing` 或状态码 < 400 时原样抛出）；重定向超限 / 缺 Location / 超 8 MiB → `IO.IOException`；请求头跨主机未发送的提示写入 `Info.AddEvent` |
| 线程 | 同步阻塞直到响应读完；不回调插件、不持有锁；可在任意线程调用（插件自行评估在 UI 线程调用的卡顿） |
| 返回 | 永不返回 `Nothing`；`Body` 为空数组、`Text` 为空字符串而非 `Nothing`；`Headers` 为不区分大小写字典（键大小写以服务器发送为准） |
| HEAD | `Method="HEAD"` 时无响应体（`Body` 空数组、`Text` 空字符串）；`Content-Length` 等头照常返回 |

---

### 2.2 B1：下载可观测性

#### 2.2.1 新枚举 / 类型（插入位置：`PluginDownloadFileProgress` 的 `End Class`（:4696）之后、`IPclPluginDownloadProgress`（:4698）之前）

```vb
''' <summary>下载任务来源（API v12）。</summary>
Public Enum PluginDownloadSource
    ''' <summary>插件通过 Host.DownloadFiles 发起的下载批次。</summary>
    Plugin = 0
    ''' <summary>启动器内建下载（名称包含“下载”或“Download”的顶层 LoaderDownload，经宿主下载事件登记）。</summary>
    Launcher = 1
End Enum

''' <summary>下载任务状态（API v12）。</summary>
Public Enum PluginDownloadState
    ''' <summary>已登记、尚未开始（极短状态，读取时通常只会看到 Running 或终态）。</summary>
    Pending = 0
    ''' <summary>下载进行中。</summary>
    Running = 1
    ''' <summary>已完成。</summary>
    Completed = 2
    ''' <summary>已取消（Error = "已取消"）。</summary>
    Canceled = 3
    ''' <summary>失败（Error 为失败原因）。</summary>
    Failed = 4
End Enum

''' <summary>下载任务快照（API v12）。是读到时拷贝出的副本：修改它不会影响任务表。</summary>
Public Class PluginDownloadTaskInfo
    ''' <summary>任务 ID：插件下载为 "dl-1"、"dl-2"…；内建下载为 "launcher-1"、"launcher-2"…。进程内只增不减。</summary>
    Public Property Id As String = ""
    ''' <summary>任务来源。</summary>
    Public Property Source As PluginDownloadSource
    ''' <summary>任务标题（插件下载为 Host.DownloadFiles 的批次标题，如“插件下载：1 个文件”；内建下载为 LoaderDownload.Name）。</summary>
    Public Property Name As String = ""
    ''' <summary>任务状态。</summary>
    Public Property State As PluginDownloadState
    ''' <summary>已接收字节数。Launcher 来源不统计，恒为 0。</summary>
    Public Property BytesReceived As Long = 0
    ''' <summary>总字节数（所有文件大小已知时为总和；未知时为 -1）。Launcher 来源恒为 -1。</summary>
    Public Property TotalBytes As Long = -1
    ''' <summary>开始时间（UTC，Kind = Utc）。Pending 时为登记时间；Running 时为实际开始时间。</summary>
    Public Property StartTime As DateTime
    ''' <summary>结束时间（UTC，Kind = Utc）。未结束时为 DateTime.MinValue。</summary>
    Public Property FinishTime As DateTime = DateTime.MinValue
    ''' <summary>错误信息或失败原因；无错误为空字符串；取消时为 "已取消"。</summary>
    Public Property [Error] As String = ""
    ''' <summary>发起下载的插件 ID；仅 Source = Plugin 时非空，Launcher 来源为空字符串。</summary>
    Public Property PluginId As String = ""
End Class

''' <summary>下载任务表的内部记录（API v12，插件不可见）。</summary>
Friend Class PluginDownloadTaskRecord
    Public Id As String = ""
    Public Source As PluginDownloadSource
    Public Name As String = ""
    Public PluginId As String = ""
    Public State As PluginDownloadState
    Public BytesReceived As Long
    Public TotalBytes As Long = -1
    Public StartTime As DateTime
    Public FinishTime As DateTime = DateTime.MinValue
    Public [Error] As String = ""
    Public Task As PluginTaskHandle
    Public LastProgressEventUtc As DateTime = DateTime.MinValue
End Class
```

#### 2.2.2 `PluginDownloadManager`（完整实现，可照抄）

紧跟上述 `PluginDownloadTaskRecord` 之后插入（同一位置），引用后文声明的 `PluginDownloadPlan` 与 `EmitDownloadProgressEvent`（VB 允许同模块内前向引用）：

```vb
''' <summary>下载任务表（API v12）。所有实例共享同一张表；只保留最近 500 条（优先保留未结束的任务）。</summary>
Public Class PluginDownloadManager
    Private Shared ReadOnly Gate As New Object()
    Private Shared ReadOnly Tasks As New List(Of PluginDownloadTaskRecord)
    Private Shared NextPluginSeq As Integer
    Private Shared NextLauncherSeq As Integer

    ''' <summary>列出保留中的全部任务快照（最多 500 条），按 StartTime 升序；StartTime 相同按 Id 序数升序。</summary>
    Public Function List() As List(Of PluginDownloadTaskInfo)
        SyncLock Gate
            RefreshLauncherStatesLocked()
            Dim Result As New List(Of PluginDownloadTaskInfo)
            For Each Record As PluginDownloadTaskRecord In Tasks
                Result.Add(SnapshotLocked(Record))
            Next
            Result.Sort(Function(A As PluginDownloadTaskInfo, B As PluginDownloadTaskInfo)
                            Dim Cmp As Integer = A.StartTime.CompareTo(B.StartTime)
                            If Cmp <> 0 Then Return Cmp
                            Return String.CompareOrdinal(A.Id, B.Id)
                        End Function)
            Return Result
        End SyncLock
    End Function

    ''' <summary>按 ID 查询任务快照（ID 不区分大小写）；不存在返回 Nothing。</summary>
    Public Function [Get](Id As String) As PluginDownloadTaskInfo
        If String.IsNullOrEmpty(Id) Then Return Nothing
        SyncLock Gate
            RefreshLauncherStatesLocked()
            For Each Record As PluginDownloadTaskRecord In Tasks
                If String.Equals(Record.Id, Id, StringComparison.OrdinalIgnoreCase) Then Return SnapshotLocked(Record)
            Next
        End SyncLock
        Return Nothing
    End Function

    ''' <summary>请求取消任务。True = 已向任务发出取消请求；False = 不存在、已结束、来源为内建下载或任务句柄尚未就绪。不等待收尾。</summary>
    Public Function Cancel(Id As String) As Boolean
        If String.IsNullOrEmpty(Id) Then Return False
        Dim TargetHandle As PluginTaskHandle = Nothing
        SyncLock Gate
            RefreshLauncherStatesLocked()
            For Each Record As PluginDownloadTaskRecord In Tasks
                If String.Equals(Record.Id, Id, StringComparison.OrdinalIgnoreCase) Then
                    If Record.Source <> PluginDownloadSource.Plugin Then Return False
                    If Record.State <> PluginDownloadState.Pending AndAlso Record.State <> PluginDownloadState.Running Then Return False
                    If Record.Task Is Nothing Then Return False
                    TargetHandle = Record.Task
                    Exit For
                End If
            Next
        End SyncLock
        If TargetHandle Is Nothing Then Return False
        Try
            TargetHandle.Cancel()
        Catch ex As Exception
            Logger.Error(ex, "取消插件下载任务失败", LogBehavior.None)
            Return False
        End Try
        Return True
    End Function

    ''' <summary>登记一个插件下载任务（DownloadFiles 调用）。</summary>
    Friend Shared Function RegisterPluginTask(Title As String, PluginId As String) As PluginDownloadTaskRecord
        SyncLock Gate
            NextPluginSeq += 1
            Dim Record As New PluginDownloadTaskRecord With {
                .Id = "dl-" & NextPluginSeq,
                .Source = PluginDownloadSource.Plugin,
                .Name = If(Title, ""),
                .PluginId = If(PluginId, ""),
                .State = PluginDownloadState.Pending,
                .BytesReceived = 0,
                .TotalBytes = -1,
                .StartTime = DateTime.UtcNow,
                .LastProgressEventUtc = DateTime.MinValue
            }
            Tasks.Add(Record)
            TrimLocked()
            Return Record
        End SyncLock
    End Function

    ''' <summary>登记一个启动器内建下载任务（来自宿主 RaiseDownloadStarted），返回载荷用的快照。</summary>
    Friend Shared Function RegisterLauncherTask(Name As String) As PluginDownloadTaskInfo
        SyncLock Gate
            NextLauncherSeq += 1
            Dim Record As New PluginDownloadTaskRecord With {
                .Id = "launcher-" & NextLauncherSeq,
                .Source = PluginDownloadSource.Launcher,
                .Name = If(Name, ""),
                .State = PluginDownloadState.Running,
                .BytesReceived = 0,
                .TotalBytes = -1,
                .StartTime = DateTime.UtcNow
            }
            Tasks.Add(Record)
            TrimLocked()
            Return SnapshotLocked(Record)
        End SyncLock
    End Function

    ''' <summary>把启动器内建下载标记为完成/失败（来自宿主 RaiseDownloadFinished），返回载荷用的快照；找不到活动记录时返回 Nothing。</summary>
    Friend Shared Function FinishLauncherTask(Name As String, Success As Boolean) As PluginDownloadTaskInfo
        SyncLock Gate
            For i As Integer = Tasks.Count - 1 To 0 Step -1
                Dim Record As PluginDownloadTaskRecord = Tasks(i)
                If Record.Source = PluginDownloadSource.Launcher AndAlso String.Equals(Record.Name, If(Name, ""), StringComparison.Ordinal) AndAlso
                   (Record.State = PluginDownloadState.Pending OrElse Record.State = PluginDownloadState.Running) Then
                    If Success Then
                        Record.State = PluginDownloadState.Completed
                    Else
                        Record.State = PluginDownloadState.Failed
                        Record.Error = "启动器内建下载失败"
                    End If
                    Record.FinishTime = DateTime.UtcNow
                    Return SnapshotLocked(Record)
                End If
            Next
        End SyncLock
        Return Nothing
    End Function

    ''' <summary>按标题查找最近的活动插件下载任务（旧路径内部 LoaderDownload 的事件载荷用）。</summary>
    Friend Shared Function FindActivePluginTask(Name As String) As PluginDownloadTaskInfo
        SyncLock Gate
            For i As Integer = Tasks.Count - 1 To 0 Step -1
                Dim Record As PluginDownloadTaskRecord = Tasks(i)
                If Record.Source = PluginDownloadSource.Plugin AndAlso String.Equals(Record.Name, If(Name, ""), StringComparison.Ordinal) AndAlso
                   (Record.State = PluginDownloadState.Pending OrElse Record.State = PluginDownloadState.Running) Then
                    Return SnapshotLocked(Record)
                End If
            Next
        End SyncLock
        Return Nothing
    End Function

    ''' <summary>标记任务开始。</summary>
    Friend Shared Sub MarkRunning(Record As PluginDownloadTaskRecord)
        If Record Is Nothing Then Return
        SyncLock Gate
            If Record.State = PluginDownloadState.Pending Then
                Record.State = PluginDownloadState.Running
                Record.StartTime = DateTime.UtcNow
            End If
        End SyncLock
    End Sub

    ''' <summary>更新进度；距上次进度事件 ≥ 500 毫秒时发一次“下载进度”事件（每个任务首次更新必发）。</summary>
    Friend Shared Sub UpdateProgress(Record As PluginDownloadTaskRecord, BytesReceived As Long, TotalBytes As Long)
        If Record Is Nothing Then Return
        Dim Snapshot As PluginDownloadTaskInfo = Nothing
        SyncLock Gate
            If Record.State <> PluginDownloadState.Pending AndAlso Record.State <> PluginDownloadState.Running Then Return
            Record.BytesReceived = Math.Max(0, BytesReceived)
            If TotalBytes > 0 Then Record.TotalBytes = TotalBytes
            Dim NowUtc As DateTime = DateTime.UtcNow
            If (NowUtc - Record.LastProgressEventUtc).TotalMilliseconds >= 500 Then
                Record.LastProgressEventUtc = NowUtc
                Snapshot = SnapshotLocked(Record)
            End If
        End SyncLock
        If Snapshot IsNot Nothing Then EmitDownloadProgressEvent(Snapshot)
    End Sub

    ''' <summary>收尾前用最终结果补齐字节数（不额外发事件）。</summary>
    Friend Shared Sub FinalizePluginProgress(Record As PluginDownloadTaskRecord, FinalBytes As Long)
        If Record Is Nothing Then Return
        SyncLock Gate
            If Record.State <> PluginDownloadState.Pending AndAlso Record.State <> PluginDownloadState.Running Then Return
            If FinalBytes > Record.BytesReceived Then Record.BytesReceived = FinalBytes
            If Record.TotalBytes <= 0 AndAlso FinalBytes > 0 Then Record.TotalBytes = FinalBytes
        End SyncLock
    End Sub

    ''' <summary>顺序下载路径：把整批计划汇总为任务进度（每个计划先写自己的 ProgressBytes）。</summary>
    Friend Shared Sub SyncPlanRecord(Plans As List(Of PluginDownloadPlan))
        If Plans Is Nothing OrElse Plans.Count = 0 Then Return
        Dim Record As PluginDownloadTaskRecord = Nothing
        For Each Plan As PluginDownloadPlan In Plans
            If Plan IsNot Nothing AndAlso Plan.OwnerRecord IsNot Nothing Then
                Record = Plan.OwnerRecord
                Exit For
            End If
        Next
        If Record Is Nothing Then Return
        Dim Done As Long = 0
        Dim Total As Long = 0
        Dim TotalKnown As Boolean = True
        For Each Plan As PluginDownloadPlan In Plans
            If Plan Is Nothing Then Continue For
            Done += Math.Max(0, Plan.ProgressBytes)
            Dim Size As Long = If(Plan.DeclaredSize > 0, Plan.DeclaredSize, Plan.TotalKnown)
            If Size > 0 Then
                Total += Size
            Else
                TotalKnown = False
            End If
        Next
        UpdateProgress(Record, Done, If(TotalKnown AndAlso Total > 0, Total, -1))
    End Sub

    ''' <summary>结束插件任务并强制发一次终态“下载进度”事件；已结束的记录不会被改写。</summary>
    Friend Shared Sub MarkFinished(Record As PluginDownloadTaskRecord, State As PluginDownloadState, Optional ErrorMessage As String = "")
        If Record Is Nothing Then Return
        Dim Snapshot As PluginDownloadTaskInfo = Nothing
        SyncLock Gate
            If Record.State = PluginDownloadState.Completed OrElse Record.State = PluginDownloadState.Canceled OrElse Record.State = PluginDownloadState.Failed Then Return
            Record.State = State
            Record.Error = If(ErrorMessage, "")
            Record.FinishTime = DateTime.UtcNow
            Record.Task = Nothing
            If Record.Source = PluginDownloadSource.Plugin Then Snapshot = SnapshotLocked(Record)
        End SyncLock
        If Snapshot IsNot Nothing Then EmitDownloadProgressEvent(Snapshot)
    End Sub

    ''' <summary>内建下载超过 6 小时没有收到完成事件时标记失败（调用方已持有 Gate）。</summary>
    Private Shared Sub RefreshLauncherStatesLocked()
        Dim NowUtc As DateTime = DateTime.UtcNow
        For Each Record As PluginDownloadTaskRecord In Tasks
            If Record.Source = PluginDownloadSource.Launcher AndAlso (Record.State = PluginDownloadState.Pending OrElse Record.State = PluginDownloadState.Running) Then
                If (NowUtc - Record.StartTime).TotalHours >= 6 Then
                    Record.State = PluginDownloadState.Failed
                    Record.Error = "启动器内建下载超时：6 小时内未收到完成事件（可能已被取消）"
                    Record.FinishTime = NowUtc
                End If
            End If
        Next
    End Sub

    Private Shared Function SnapshotLocked(Record As PluginDownloadTaskRecord) As PluginDownloadTaskInfo
        Dim Info As New PluginDownloadTaskInfo With {
            .Id = Record.Id,
            .Source = Record.Source,
            .Name = Record.Name,
            .State = Record.State,
            .BytesReceived = Record.BytesReceived,
            .TotalBytes = Record.TotalBytes,
            .StartTime = Record.StartTime,
            .FinishTime = Record.FinishTime,
            .PluginId = Record.PluginId
        }
        Info.[Error] = If(Record.[Error], "")
        Return Info
    End Function

    Private Shared Sub TrimLocked()
        Dim Index As Integer = 0
        While Tasks.Count > 500 AndAlso Index < Tasks.Count
            Dim Record As PluginDownloadTaskRecord = Tasks(Index)
            If Record.State = PluginDownloadState.Pending OrElse Record.State = PluginDownloadState.Running Then
                Index += 1
            Else
                Tasks.RemoveAt(Index)
            End If
        End While
    End Sub
End Class
```

#### 2.2.3 `PluginHost` 新成员与 `DownloadFiles` 接入

1. `PluginHost` 类内、`Public ReadOnly Events As New PluginEventBus()`（:7300）之后插入：

```vb
    ''' <summary>API v12：下载任务表（插件下载批次 + 启动器内建下载）。</summary>
    Public ReadOnly Downloads As New PluginDownloadManager()
```

2. `PluginHost` 内（`DownloadFiles` 附近，例如 :5938 的 `End Function` 之后）插入跟踪包装：

```vb
    ''' <summary>API v12：把内部任务包装成可观测的下载任务（登记 → Running → 终态）。</summary>
    Private Function RunTrackedDownloadTask(Record As PluginDownloadTaskRecord, Title As String, Work As Action(Of PluginTaskContext)) As PluginTaskHandle
        Dim Handle As PluginTaskHandle = Nothing
        Handle = Tasks.Run(Title,
            Sub(Ctx)
                PluginDownloadManager.MarkRunning(Record)
                Try
                    Work(Ctx)
                    If Ctx.Cancelled Then
                        PluginDownloadManager.MarkFinished(Record, PluginDownloadState.Canceled, "已取消")
                    Else
                        PluginDownloadManager.MarkFinished(Record, PluginDownloadState.Completed)
                    End If
                Catch ex As OperationCanceledException
                    PluginDownloadManager.MarkFinished(Record, PluginDownloadState.Canceled, "已取消")
                    Throw
                Catch ex As Exception
                    PluginDownloadManager.MarkFinished(Record, PluginDownloadState.Failed, ex.GetBaseException().Message)
                    Throw
                End Try
            End Sub)
        Record.Task = Handle
        Return Handle
    End Function
```

3. `DownloadFiles`（:5867-5937）三个启动分支改为走跟踪包装：
   - `Plans.Count = 0` 分支（:5889-5896）：先算 `Dim ZeroTitle As String = $"插件下载：{Rejected} 个文件未通过校验"`，`Dim Record = PluginDownloadManager.RegisterPluginTask(ZeroTitle, Info.Id)`，然后 `Return RunTrackedDownloadTask(Record, ZeroTitle, Sub(Ctx) Ctx.Report(1, "没有可以下载的文件") : EmitDownloadsFinished(Results) End Sub)`（原 `Tasks.Run(...)` 整段替换）。
   - 旧路径分支 `If Not UseSequential Then`（:5905-5921）：把 `Return Tasks.Run(Title, Sub(Ctx) RunLegacyDownloads(Ctx, Title, Accepted, Results, Map, ExpectMap) End Sub)` 改为：

```vb
            Dim LegacyRecord = PluginDownloadManager.RegisterPluginTask(Title, Info.Id)
            Return RunTrackedDownloadTask(LegacyRecord, Title,
                Sub(Ctx)
                    RunLegacyDownloads(Ctx, Title, Accepted, Results, Map, ExpectMap, LegacyRecord)
                End Sub)
```

   - 顺序路径分支（:5922-5936）：在 `Dim Handle = Tasks.Run(...)` 之前插入 `Dim SeqRecord = PluginDownloadManager.RegisterPluginTask(Title, Info.Id)` 与给每个计划挂引用：

```vb
        Dim SeqRecord = PluginDownloadManager.RegisterPluginTask(Title, Info.Id)
        For Each Plan In Plans
            Plan.OwnerRecord = SeqRecord
            Plan.BatchPlans = Plans
        Next
        Dim Handle = RunTrackedDownloadTask(SeqRecord, Title,
            Sub(Ctx)
                Dim Limiter As PluginRateLimiter = Nothing
                If Opts.MaxBytesPerSecond > 0 Then Limiter = New PluginRateLimiter(Opts.MaxBytesPerSecond)
                RunSequentialDownloads(Ctx, Title, Plans, Results, EffectiveLimit, Opts.[Resume], Batch, Opts, Limiter)
            End Sub)
        Handle.DownloadBatch = Batch
        Return Handle
```

4. `PluginDownloadPlan`（:5740-5760）在 `Public HeaderHost As String = ""`（:5759）之后、`End Class`（:5760）之前加三个字段：

```vb
        ''' <summary>API v12：本计划最近一次上报的字节数（用于整批任务进度汇总）。</summary>
        Public ProgressBytes As Long
        ''' <summary>API v12：本计划所属的下载任务记录；Nothing 表示未跟踪。</summary>
        Public OwnerRecord As PluginDownloadTaskRecord
        ''' <summary>API v12：同一批次的全部计划（共享引用，用于汇总任务进度）。</summary>
        Public BatchPlans As List(Of PluginDownloadPlan)
```

5. `EmitPlanProgress`（:6608-6623）在 `Plan.LastProgressSignature = Signature`（:6619）之后、`EmitDownloadProgress(...)`（:6620）之前插入：

```vb
        Plan.ProgressBytes = Bytes
        If Plan.BatchPlans IsNot Nothing Then PluginDownloadManager.SyncPlanRecord(Plan.BatchPlans)
```

6. `RunLegacyDownloads`（:6024-6160）：
   - 签名加第 7 个参数 `Record As PluginDownloadTaskRecord`（即 `…, ExpectMap As Dictionary(Of String, String), Record As PluginDownloadTaskRecord)`）。
   - 在 `LegacyActual` 计算循环的 `Next`（:6078）之后、`If LegacyActual > HostDownloadLimitBytes Then`（:6079）之前插入：

```vb
                Dim LegacyTotal As Long = 0
                Dim LegacyTotalKnown As Boolean = True
                For Each Nf In Accepted
                    If Nf Is Nothing Then Continue For
                    If Nf.FileSize > 0 Then
                        LegacyTotal += Nf.FileSize
                    Else
                        LegacyTotalKnown = False
                    End If
                Next
                PluginDownloadManager.UpdateProgress(Record, LegacyActual, If(LegacyTotalKnown AndAlso LegacyTotal > 0, LegacyTotal, -1))
```

   - 在函数末尾 `EmitDownloadsFinished(Results)`（:6159）之前插入最终字节补齐：

```vb
        Dim FinalBytes As Long = 0
        For Each R In Results
            If R IsNot Nothing AndAlso R.Bytes > 0 Then FinalBytes += R.Bytes
        Next
        PluginDownloadManager.FinalizePluginProgress(Record, FinalBytes)
```

7. `RunSequentialDownloads`（:6164-6245）在其末尾 `EmitDownloadsFinished(Results)`（:6244）之后、`End Sub`（:6245）之前插入：

```vb
        Dim FinalBytes As Long = 0
        For Each R In Results
            If R IsNot Nothing AndAlso R.Bytes > 0 Then FinalBytes += R.Bytes
        Next
        If Plans.Count > 0 AndAlso Plans(0).OwnerRecord IsNot Nothing Then PluginDownloadManager.FinalizePluginProgress(Plans(0).OwnerRecord, FinalBytes)
```

#### 2.2.4 `下载开始` / `下载完成` 事件载荷（新参数追加在旧参数之后）

| 事件 | 旧参数（位置不变） | v12 追加参数（按顺序） |
| --- | --- | --- |
| `下载开始`（1 → 4 个） | `target As String` | `taskId As String`, `source As String`, `name As String` |
| `下载完成`（2 → 8 个） | `target As String`, `success As Boolean` | `taskId As String`, `source As String`, `name As String`, `bytesReceived As Long`, `totalBytes As Long`, `error As String` |

- `source` 取值固定字符串：`"plugin"` 或 `"launcher"`；对应 `PluginDownloadSource` 枚举名的小写。
- `taskId`：`"dl-N"` / `"launcher-N"`；找不到活动记录时为空字符串（例如外部直接调用 `RaiseDownloadStarted("下载：…")` 但名称被抑制查找失败时不会发生；正常情况下应总能匹配）。
- `name`：任务标题（同 `PluginDownloadTaskInfo.Name`）。
- `bytesReceived` / `totalBytes` / `error`：取事件发生瞬间任务记录的快照；`totalBytes` 未知为 `-1`；Launcher 来源为 `0` / `-1` / 失败原因或空字符串。
- 线程：旧事件载荷同样经后台单线程队列投递（见 2.3）；`IPclPluginEvents.OnDownloadStarted/OnDownloadFinished` 回调仍在原触发线程同步执行，签名与语义不变。

#### 2.2.5 新事件 `下载进度`（节流）

- 事件名常量：`PluginEvents.DownloadProgress = "下载进度"`。
- 参数：`(taskId As String, name As String, bytesReceived As Long, totalBytes As Long, state As String)`。
- `state` 取值固定字符串：`"Running"`、`"Completed"`、`"Canceled"`、`"Failed"`（与 `PluginDownloadState` 枚举名一致）。
- 仅对 `Source = Plugin` 的下载任务发出（内建下载无字节统计，不发）；同一任务相邻两次事件间隔 ≥ 500 毫秒（首次进度与终态不受节流限制）；任务进入终态时 **必定** 再发一次 `state = "Completed"/"Canceled"/"Failed"` 的终态事件（由 `MarkFinished` 触发，先更新记录再入队事件）。
- 顺序：`下载进度` 终态事件在本任务之后触发的其它宿主事件之间按 `EmitPluginEvent` 调用顺序入队；旧路径的 `下载完成` 由内部加载器在下载结束时同步触发，可能**早于**终态 `下载进度` 入队，订阅方不得依赖二者的相对先后，但各自 `EventId` 单调递增。
- 节流实现：`PluginDownloadManager.UpdateProgress` 内判定（见 2.2.2 代码），事件由模块内私有过程 `EmitDownloadProgressEvent` 发出（见 2.3.6）。

---

### 2.3 S5：事件时间与顺序

#### 2.3.1 新类型（插入位置：`Public Class PluginEventBus`（:2938）之前）

```vb
''' <summary>API v12：一次事件投递的元数据与参数。</summary>
Public Class PluginEventEnvelope
    ''' <summary>全局单调递增的事件编号（从 1 开始；宿主事件与插件事件共用同一计数器；按入队顺序分配）。</summary>
    Public Property EventId As Long = 0
    ''' <summary>事件名（与订阅时使用的名字一致）。</summary>
    Public Property EventName As String = ""
    ''' <summary>事件发生时间（UTC，Kind = Utc；在入队时生成）。</summary>
    Public Property TimeUtc As DateTime
    ''' <summary>事件参数（按位置）。旧式 On 处理器收到的是它的前 N 个参数。</summary>
    Public Property Args As Object() = New Object() {}
End Class

''' <summary>API v12：带元数据的宿主事件处理器。通过 Host.Events.OnEnvelope 订阅。</summary>
Public Delegate Sub PluginEventHandler(Envelope As PluginEventEnvelope)

''' <summary>API v12：宿主事件的后台单线程分发器（全局唯一；线程名 PCL-PluginEvents）。</summary>
Friend Class PluginEventDispatcher
    Private Class WorkItem
        Public Target As PluginEventBus
        Public Envelope As PluginEventEnvelope
        Public Handlers As List(Of PluginEventBus.Subscription)
    End Class

    Private Shared ReadOnly Queue As New System.Collections.Concurrent.ConcurrentQueue(Of WorkItem)
    Private Shared ReadOnly Signal As New System.Threading.AutoResetEvent(False)
    Private Shared ReadOnly StartLock As New Object()
    Private Shared ReadOnly PublishLock As New Object()
    Private Shared WorkerStarted As Boolean
    Private Shared NextId As Long = 0

    Friend Shared Function NextEventId() As Long
        '所有事件（宿主事件与插件 Emit/EmitAsync）的编号都在同一把发布锁内分配
        SyncLock PublishLock
            NextId += 1
            Return NextId
        End SyncLock
    End Function

    ''' <summary>为一次插件事件（Host.Events.Emit / EmitAsync）生成信封：EventId 取全局计数，时间取 UTC 当前时刻。</summary>
    Friend Shared Function NewEnvelope(EventName As String, Args As Object()) As PluginEventEnvelope
        Return New PluginEventEnvelope With {
            .EventId = NextEventId(),
            .EventName = If(EventName, ""),
            .TimeUtc = DateTime.UtcNow,
            .Args = If(Args, New Object() {})
        }
    End Function

    ''' <summary>宿主事件发布：在锁内分配 EventId、建信封、按总线捕获订阅快照并入队，保证 EventId 顺序 = 入队顺序 = 投递顺序；入队后的退订或新订阅不影响已排队事件。</summary>
    Friend Shared Function Publish(Buses As List(Of PluginEventBus), EventName As String, Args As Object()) As Long
        SyncLock PublishLock
            Dim Envelope = NewEnvelope(EventName, Args)
            If Buses IsNot Nothing AndAlso Buses.Count > 0 Then
                Dim Queued As Boolean = False
                For Each Bus As PluginEventBus In Buses
                    If Bus Is Nothing Then Continue For
                    Dim Snapshot As List(Of PluginEventBus.Subscription) = Bus.TakeSnapshot(EventName)
                    If Snapshot.Count = 0 Then Continue For
                    Queue.Enqueue(New WorkItem With {.Target = Bus, .Envelope = Envelope, .Handlers = Snapshot})
                    Queued = True
                Next
                If Queued Then
                    EnsureWorker()
                    Signal.Set()
                End If
            End If
            Return Envelope.EventId
        End SyncLock
    End Function

    Private Shared Sub EnsureWorker()
        If WorkerStarted Then Return
        SyncLock StartLock
            If WorkerStarted Then Return
            Dim T As New System.Threading.Thread(AddressOf Worker) With {.IsBackground = True, .Name = "PCL-PluginEvents"}
            T.Start()
            WorkerStarted = True
        End SyncLock
    End Sub

    Private Shared Sub Worker()
        Do
            Signal.WaitOne()
            Dim Item As WorkItem = Nothing
            Do While Queue.TryDequeue(Item)
                Try
                    If Item.Target IsNot Nothing AndAlso Item.Envelope IsNot Nothing Then Item.Target.EmitEnvelope(Item.Envelope, Item.Handlers)
                Catch ex As Exception
                    Logger.Error(ex, "插件事件后台分发失败：" & If(Item.Envelope Is Nothing, "", Item.Envelope.EventName), LogBehavior.None)
                End Try
            Loop
        Loop
    End Sub
End Class
```

#### 2.3.2 `PluginEvents` 修改（:2786-2838）

1. 在 `Public Const DownloadFinished As String = "下载完成"`（:2798）之后加：

```vb
        ''' <summary>API v12：下载进度（节流：同一任务约 500 毫秒最多一次，终态必发一次）。</summary>
        Public Const DownloadProgress As String = "下载进度"
```

2. `All()`（:2804-2808）改为（共 16 个；在 `DownloadFinished` 后面加 `DownloadProgress`）：

```vb
        Public Shared Function All() As String()
            Return {LauncherReady, PageChanged, GameLaunching, GameLaunched, GameExited, InstanceChanged, ThemeChanged,
                    LinkRoomCreated, LinkRoomJoined, LinkRoomClosed, DownloadStarted, DownloadFinished, DownloadProgress, Closing,
                    PluginInstalled, PluginUninstalled}
        End Function
```

3. `GetSignature`（:2811-2838）替换两个分支并新增一个分支（匹配写法与现有一致）：

```vb
                Case DownloadStarted.ToLowerInvariant()
                    Return "(target As String, taskId As String, source As String, name As String)"
                Case DownloadFinished.ToLowerInvariant()
                    Return "(target As String, success As Boolean, taskId As String, source As String, name As String, bytesReceived As Long, totalBytes As Long, error As String)"
                Case DownloadProgress.ToLowerInvariant()
                    Return "(taskId As String, name As String, bytesReceived As Long, totalBytes As Long, state As String)"
```

#### 2.3.3 `PluginEventBus` 修改（:2938-3113）

1. `Subscription` 类（:2942-2947）增加两个字段：

```vb
            Public Envelope As Boolean
            Public Claimed As Boolean
```

2. 新增 `OnEnvelope`（放在 `Once`（:2978-2980）之后）：

```vb
        ''' <summary>API v12：订阅带元数据的宿主事件（处理器收到 PluginEventEnvelope，含 EventId / TimeUtc / Args）。</summary>
        Public Sub OnEnvelope(EventName As String, Handler As PluginEventHandler, Optional Priority As Integer = 0, Optional OnlyOnce As Boolean = False)
            If String.IsNullOrWhiteSpace(EventName) OrElse Handler Is Nothing Then Return
            If OwnerInfo IsNot Nothing AndAlso Not OwnerInfo.HasPermission("events") Then
                OwnerInfo.AddEvent($"没有 events 权限，订阅被拒绝：{EventName}")
                PluginDevLog.Trace("事件总线", $"拒绝订阅 {EventName}：缺少 events 权限")
                Return
            End If
            SyncLock _Handlers
                Dim Items As List(Of Subscription) = Nothing
                If Not _Handlers.TryGetValue(EventName, Items) Then
                    Items = New List(Of Subscription)
                    _Handlers(EventName) = Items
                End If
                Items.Add(New Subscription With {.Handler = Handler, .Priority = Priority, .OnlyOnce = OnlyOnce, .Owner = "", .Envelope = True})
            End SyncLock
            PluginDevLog.Trace("事件总线", $"订阅 {EventName}（信封，优先级 {Priority}{If(OnlyOnce, "，一次性", "")}）")
        End Sub
```

3. `AdaptArguments`（:3023-3053）非 ParamArray 分支改为「按处理器声明的参数个数截取/适配」：

```vb
            Dim Result(Args.Length - 1) As Object
            For i = 0 To Args.Length - 1
                If i < Params.Length Then
                    Result(i) = ConvertValue(Args(i), Params(i).ParameterType)
                Else
                    Result(i) = Args(i)
                End If
            Next
            Return Result
```
整段替换为：

```vb
            'API v12：处理器声明了几个参数就传前几个（旧事件追加参数后，只声明旧签名的处理器仍可运行）
            Dim Count As Integer = Math.Min(Args.Length, Params.Length)
            Dim Result(Count - 1) As Object
            For i = 0 To Count - 1
                Result(i) = ConvertValue(Args(i), Params(i).ParameterType)
            Next
            Return Result
```

4. 把 `Emit`（:3066-3100）整段替换为下面三个方法（`Emit` 签名与返回值语义不变；`EmitEnvelope` 为内部入口；`TakeSnapshot` 在捕获时即认领并移除一次性订阅）：

```vb
        Public Function Emit(EventName As String, ParamArray Args As Object()) As Integer
            If String.IsNullOrWhiteSpace(EventName) Then Return 0
            Return EmitEnvelope(PluginEventDispatcher.NewEnvelope(EventName, Args))
        End Function

        ''' <summary>API v12：按信封投递（宿主后台线程与插件同步 Emit 共用）。Snapshot 为 Nothing 时在调用瞬间捕获处理器。</summary>
        Friend Function EmitEnvelope(Envelope As PluginEventEnvelope, Optional Snapshot As List(Of Subscription) = Nothing) As Integer
            If Envelope Is Nothing OrElse String.IsNullOrWhiteSpace(Envelope.EventName) Then Return 0
            Dim Args As Object() = If(Envelope.Args, New Object() {})
            If Snapshot Is Nothing Then Snapshot = TakeSnapshot(Envelope.EventName)
            Dim Executed As Integer = 0
            For Each Item In Snapshot
                Try
                    If Item.Envelope Then
                        CType(Item.Handler, PluginEventHandler).Invoke(Envelope)
                    Else
                        Item.Handler.DynamicInvoke(AdaptArguments(Item.Handler, Args))
                    End If
                    Executed += 1
                Catch ex As Exception
                    PluginDevLog.Error("事件总线", $"处理 {Envelope.EventName} 时出错：{ex.GetBaseException().Message}")
                    If OwnerInfo IsNot Nothing Then NotePluginFailure(OwnerInfo, "事件" & Envelope.EventName, ex)
                    Logger.Error(ex, "插件事件处理失败：" & Envelope.EventName, LogBehavior.None)
                End Try
            Next
            Return Executed
        End Function

        ''' <summary>API v12：捕获某个事件当前的处理器快照（按优先级降序，同优先级保持订阅顺序）。一次性订阅在捕获时即被认领并移除，保证只执行一次。</summary>
        Friend Function TakeSnapshot(EventName As String) As List(Of Subscription)
            Dim Result As New List(Of Subscription)
            If String.IsNullOrWhiteSpace(EventName) Then Return Result
            SyncLock _Handlers
                Dim Items As List(Of Subscription) = Nothing
                If _Handlers.TryGetValue(EventName, Items) AndAlso Items IsNot Nothing Then
                    Dim Claimed As List(Of Subscription) = Nothing
                    For Each S As Subscription In Items.OrderByDescending(Function(X) X.Priority)
                        If S.OnlyOnce Then
                            If S.Claimed Then Continue For
                            S.Claimed = True
                            If Claimed Is Nothing Then Claimed = New List(Of Subscription)
                            Claimed.Add(S)
                        End If
                        Result.Add(S)
                    Next
                    If Claimed IsNot Nothing Then
                        For Each S As Subscription In Claimed
                            Items.Remove(S)
                        Next
                        If Items.Count = 0 Then _Handlers.Remove(EventName)
                    End If
                End If
            End SyncLock
            Return Result
        End Function
```

> `EmitAsync`（:3103-3112）**不改**：仍用 `Task.Run` 调 `Emit`，`Emit` 现在走 `NewEnvelope` 取 EventId/时间，行为与返回语义不变。

#### 2.3.4 `EmitPluginEvent` 修改（:3454-3466）

整段替换为：

```vb
    ''' <summary>API v12：把宿主事件按顺序入队到后台单线程分发器。返回入队的订阅数（不再代表同步执行数）。</summary>
    Public Function EmitPluginEvent(EventName As String, ParamArray Args As Object()) As Integer
        Dim Buses As New List(Of PluginEventBus)
        Dim Subscribers As Integer = 0
        For Each Info In Plugins.ToList()
            If Info.Loaded AndAlso Info.Host IsNot Nothing Then
                Dim Count As Integer = Info.Host.Events.SubscriberCount(EventName)
                If Count > 0 Then
                    Subscribers += Count
                    Buses.Add(Info.Host.Events)
                End If
            End If
        Next
        Dim EventId As Long = PluginEventDispatcher.Publish(Buses, EventName, Args)
        PluginDevLog.Write(If(Subscribers = 0, PluginDevLog.LevelTrace, PluginDevLog.LevelInfo), "事件",
                           $"{EventName}{PluginEvents.GetSignature(EventName)} → 入队 EventId {EventId}（共 {Subscribers} 个订阅）")
        Return Subscribers
    End Function
```

> 说明：`EmitPluginEvent` 预扫描得到的 `SubscriberCount` 只用于日志与返回值；入队前可能有并发订阅或退订，实际入队的处理器以 `Publish` 内 `TakeSnapshot` 的结果为准（空快照不入队），所以并发下返回值与真正入队的订阅数可能略有出入。

#### 2.3.5 `RaiseDownloadStarted` / `RaiseDownloadFinished` 修改（:2431-2453）

整段替换为：

```vb
    ''' <summary>一个下载任务开始（API v12：补全 taskId/source/name，内建下载同时登记到 Host.Downloads）。</summary>
    Public Sub RaiseDownloadStarted(Target As String)
        Dim Name As String = If(Target, "")
        Dim TaskId As String = ""
        Dim Source As String = ""
        If Name.StartsWith("插件下载：", StringComparison.Ordinal) Then
            Dim Record = PluginDownloadManager.FindActivePluginTask(Name)
            If Record IsNot Nothing Then
                TaskId = Record.Id
                Source = "plugin"
            End If
        Else
            Dim Record = PluginDownloadManager.RegisterLauncherTask(Name)
            TaskId = Record.Id
            Source = "launcher"
        End If
        For Each Entry In PluginDownloadHandlers.ToList()
            Try
                Entry.Handler.OnDownloadStarted(Name)
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnDownloadStarted", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.DownloadStarted, Name, TaskId, Source, Name)
    End Sub

    ''' <summary>一个下载任务结束（API v12：补全 taskId/source/name/bytesReceived/totalBytes/error，内建下载同时结束任务记录）。</summary>
    Public Sub RaiseDownloadFinished(Target As String, Success As Boolean)
        Dim Name As String = If(Target, "")
        Dim TaskId As String = ""
        Dim Source As String = ""
        Dim BytesReceived As Long = 0
        Dim TotalBytes As Long = -1
        Dim ErrorText As String = ""
        If Name.StartsWith("插件下载：", StringComparison.Ordinal) Then
            Dim Record = PluginDownloadManager.FindActivePluginTask(Name)
            If Record IsNot Nothing Then
                TaskId = Record.Id
                Source = "plugin"
                BytesReceived = Record.BytesReceived
                TotalBytes = Record.TotalBytes
                ErrorText = If(Success, "", Record.[Error])
            End If
        Else
            Dim Record = PluginDownloadManager.FinishLauncherTask(Name, Success)
            If Record IsNot Nothing Then
                TaskId = Record.Id
                Source = "launcher"
                BytesReceived = Record.BytesReceived
                TotalBytes = Record.TotalBytes
                ErrorText = Record.[Error]
            End If
        End If
        For Each Entry In PluginDownloadHandlers.ToList()
            Try
                Entry.Handler.OnDownloadFinished(Name, Success)
                Entry.Owner.AddEvent("OnDownloadFinished(" & Name & ", " & Success & ")")
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnDownloadFinished", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.DownloadFinished, Name, Success, TaskId, Source, Name, BytesReceived, TotalBytes, ErrorText)
    End Sub
```

> 说明：`RaiseDownloadFinished` 中 `ErrorText = If(Success, "", Record.[Error])` 在插件旧路径下若记录仍是 Running，其 Error 必为空字符串，故成功时为 `""`；内建下载成功/失败由 `FinishLauncherTask` 写入的状态与 `Error` 决定（失败恒为 `"启动器内建下载失败"`）。旧路径失败时结果聚合尚未结束，事件的 `error` 可能为空；逐文件失败详情以 `PluginDownloadItemResult` / `OnDownloadsFinished` 为准。

#### 2.3.6 下载进度事件发出器（模块级私有过程，插入位置：`:6666` 的 `BroadcastDownloadResults` 的 `End Sub` 之后或 `EmitDownloadsFinished` 附近）

```vb
    ''' <summary>API v12：把下载任务快照作为“下载进度”事件入队（仅插件下载任务）。</summary>
    Private Sub EmitDownloadProgressEvent(Snapshot As PluginDownloadTaskInfo)
        If Snapshot Is Nothing OrElse Snapshot.Source <> PluginDownloadSource.Plugin Then Return
        EmitPluginEvent(PluginEvents.DownloadProgress, Snapshot.Id, Snapshot.Name, Snapshot.BytesReceived, Snapshot.TotalBytes, Snapshot.State.ToString())
    End Sub
```

> 注意：`EmitDownloadProgressEvent` 名字与既有 `EmitDownloadProgress(Item As PluginDownloadFileProgress)`（:6682）**不同名**，不得重载合并或改名；两者分别负责 v10 接口回调与 v12 事件。

#### 2.3.7 S5 线程与顺序保证

| 项 | 规格 |
| --- | --- |
| 投递线程 | 全局唯一后台线程，`IsBackground = True`，`Name = "PCL-PluginEvents"`，由首次有订阅者的事件发布时惰性启动；进程生命周期内不退出 |
| 顺序 | 同一插件收到的宿主事件严格按发布（入队）顺序逐个执行；前一个事件的所有处理器（含 `OnEnvelope` 与旧式 `On`）执行完才处理下一个；跨插件交错不影响各自顺序 |
| EventId | 全局 `Long`，从 1 起；所有宿主事件（含无订阅者事件）与插件 `Emit`/`EmitAsync` 事件**共用**同一计数器，统一在 `PublishLock` 内取号（`NextEventId` 持锁）；`Publish` 在锁内分配编号并立即入队，故宿主事件满足「入队顺序 = EventId 递增顺序 = 投递顺序」；插件事件不进宿主队列，其编号可能落在两个已入队宿主事件之间，跨这两类事件的投递先后不按 EventId 保证 |
| 时间 | `TimeUtc = DateTime.UtcNow`（`Kind = DateTimeKind.Utc`），在入队时生成；不早于事件产生时刻，不保证等于处理时刻 |
| 线程安全 | 订阅/退订/事件快照均在 `_Handlers` 锁内完成；处理器在锁外执行；处理器抛异常照旧隔离、记 `PluginDevLog` + `Logger`，计入插件熔断（`NotePluginFailure`） |
| 旧式处理器 | `Host.Events.On(name, handler)` 签名不变；宿主事件的新增载荷参数追加在末尾，旧处理器按声明参数个数收到前缀参数（见 2.3.3 的 `AdaptArguments`）；声明参数多于事件参数时仍按原方式失败并记日志 |
| 插件事件 | `Host.Events.Emit` 同步执行并返回成功执行的处理器数（不变）；`EmitAsync` 仍走线程池（不保序）；两者分配的信封同样带 `EventId`/`TimeUtc`，`OnEnvelope` 处理器同步（`Emit`）或在线程池（`EmitAsync`）收到信封 |
| 无订阅者 | 宿主事件照常分配 EventId 并递增（便于日志/测试对齐），`EmitPluginEvent` 返回 0，不入队 |
| 订阅后到达 | `EmitPluginEvent` 在发布瞬间为各总线捕获处理器快照；快照为空的总线不投递该事件（与旧行为：无订阅者不执行一致）；快照随任务入队，之后退订仍按快照执行、之后新增的订阅者也不会收到该事件；`OnlyOnce` 在捕获快照时认领并移除（连续发布或并发 Emit 也只执行一次） |
| 阻塞影响 | 处理器慢会延迟后续宿主事件（单线程 FIFO 的代价）；插件不应在处理器内同步等待另一个宿主事件（会自锁/超时） |

---

## 3. 插入锚点表（`Plain Craft Launcher 2\Modules\ModPlugin.vb`，3.12.4 基线 7350 行）

| # | 现有行号 | 唯一锚文本 | 插入/修改内容 |
| --- | --- | --- | --- |
| 1 | :477 | `Public Const ApiVersionUi As Integer = 11` | 改为 `12` |
| 2 | :2431-2453 | `Public Sub RaiseDownloadStarted(Target As String)` / `Public Sub RaiseDownloadFinished(Target As String, Success As Boolean)` | 整段替换为 2.3.5 代码 |
| 3 | :2798 之后 | `Public Const DownloadFinished As String = "下载完成"` | 加 `DownloadProgress` 常量 |
| 4 | :2804-2808 | `Public Shared Function All() As String()` | 加 `DownloadProgress` |
| 5 | :2829-2832 | `Case DownloadStarted.ToLowerInvariant()` / `Case DownloadFinished.ToLowerInvariant()` | 替换签名并加 `DownloadProgress` 分支 |
| 6 | :2938 之前 | `Public Class PluginEventBus` | 插入 `PluginEventEnvelope`、`PluginEventHandler`、`PluginEventDispatcher`（2.3.1） |
| 7 | :2942-2947 | `Friend Class Subscription` … `End Class` | 加 `Public Envelope As Boolean`、`Public Claimed As Boolean` |
| 8 | :2980 之后 | `Public Sub Once(EventName As String, Handler As [Delegate], Optional Priority As Integer = 0)` 的 `End Sub` | 插入 `OnEnvelope` |
| 9 | :3023-3053 | `Private Shared Function AdaptArguments(Handler As [Delegate], Args As Object()) As Object()` | 非 ParamArray 分支替换为截断逻辑 |
| 10 | :3066-3100 | `Public Function Emit(EventName As String, ParamArray Args As Object()) As Integer` | 整段替换为 `Emit` + `EmitEnvelope` + `TakeSnapshot` |
| 11 | :3454-3466 | `Public Function EmitPluginEvent(EventName As String, ParamArray Args As Object()) As Integer` | 整段替换为 2.3.4 代码 |
| 12 | :4644 之后 | `PluginHttpOptions` 的 `End Class` | 插入 `PluginHttpResponse` |
| 13 | :4696 之后 | `PluginDownloadFileProgress` 的 `End Class`（下一行是 `Public Interface IPclPluginDownloadProgress`） | 插入 `PluginDownloadSource`、`PluginDownloadState`、`PluginDownloadTaskInfo`、`PluginDownloadTaskRecord`、`PluginDownloadManager`（2.2.1/2.2.2） |
| 14 | :5759 之后 | `Public HeaderHost As String = ""`（`PluginDownloadPlan` 内） | 加 `ProgressBytes`、`OwnerRecord`、`BatchPlans` 三字段 |
| 15 | :5867-5937 | `Public Function DownloadFiles(...)` | 三个分支改走 `RunTrackedDownloadTask`；旧路径传 `Record`；顺序路径给计划挂引用（2.2.3） |
| 16 | :5937 之后 | `DownloadFiles` 的 `End Function` | 插入 `RunTrackedDownloadTask` |
| 17 | :6024 | `Private Sub RunLegacyDownloads(Ctx As PluginTaskContext, Title As String, Accepted As List(Of NetFile), Results As List(Of PluginDownloadItemResult), Map As Dictionary(Of String, PluginDownloadItemResult), ExpectMap As Dictionary(Of String, String))` | 签名加 `Record As PluginDownloadTaskRecord`；:6078 后插进度汇总；:6159 前插 `FinalizePluginProgress` |
| 18 | :6244 之后 | `RunSequentialDownloads` 内 `EmitDownloadsFinished(Results)` 的下一行（`End Sub` 前） | 插最终字节补齐 |
| 19 | :6608-6623 | `Private Sub EmitPlanProgress(...)` | :6619 后插 `Plan.ProgressBytes = Bytes` 与 `SyncPlanRecord` |
| 20 | :6680 之后 | `EmitDownloadsFinished` 的 `End Sub`（下一行是 `EmitDownloadProgress` 注释） | 插入 `EmitDownloadProgressEvent` |
| 21 | :7051 | `Private Function OpenHttp(Url As String, Optional OnRequest As Action(Of Net.HttpWebRequest) = Nothing, …` | 拆为 `OpenHttp` 包装 + `OpenHttpWithFinalUrl`（2.1.3） |
| 22 | :7132 之后 | `HttpGetString(Url As String, Options As PluginHttpOptions) As String` 的 `End Function` | 插入 `HttpRequest` 两个重载 + `CopyPluginHttpHeaders` + `ReadPluginHttpBody` + `DecodePluginHttpText` + `DecodePluginHttpBody`（2.1.2）；同时把 `HttpGetString(Url, Options)` 中的 `StreamReader` 读取改为 `DecodePluginHttpText(ReadPluginHttpBody(Response.GetResponseStream(), True))`（见 1.2 第 4 条例外） |
| 23 | :7300 之后 | `Public ReadOnly Events As New PluginEventBus()` | 插入 `Public ReadOnly Downloads As New PluginDownloadManager()` |

> 以上均为 `Plain Craft Launcher 2\Modules\ModPlugin.vb` 一个文件；行号随插入会漂移，施工时按锚文本定位。所有新增/修改代码必须保持文件为 **UTF-8 无 BOM、纯 LF**。

---

## 4. 探针与测试场景契约

### 4.1 固定场景名与期望

- 场景名（`tools\tests\downloads.e2e.ps1` 的 `$expected` 中必须出现，按名字判定通过）：`http-response`、`download-observe`、`event-order`。
- 探针实现：`tools\tests\download-probe\DownloadProbe.vb`，在 `RunAll` 的 `Guard` 列表中按现有风格追加：
  - `Guard("http-response", AddressOf CaseHttpResponse)`
  - `Guard("download-observe", AddressOf CaseDownloadObserve)`
  - `Guard("event-order", AddressOf CaseEventOrder)`
- 每个场景内用现有 `Check(Name, Pass, Detail)` 写断言，结果进入 `report.json`；异常由 `Guard` 捕获并记录为失败（现有 `Guard` 语义）。场景内断言全部通过 ⇔ report.json 中该场景无失败记录 ⇔ e2e 该场景通过。
- 探针运行环境：`BaseUrl = "http://127.0.0.1:18760"`（`tools\tests\download-server.ps1` 由 e2e 启动，端口 18760）。探针是内嵌在测试宿主里编译的（与 `ModPlugin.vb` 同 Dll），可直接调用模块内公开/私有成员（如 `RaiseDownloadStarted`）。
- 探针 `plugin.json` 必须更新：`version` 1.5.0 → **1.6.0**；`minApiVersion` 10 → **12**；`permissions` 增加 `"events": true`（事件总线订阅：`On`/`OnEnvelope` 受 `events` 权限约束）；其余权限（`net.hosts` 含 `127.0.0.1` 与 `localhost`、`instance.read`、`instance.write`、`modpack.install`、`files`）保留不动。

### 4.2 服务端（`tools\tests\download-server.ps1`）新增端点

在 `Serve` 的 `switch (kind)`（现有 `case "_stats":` 附近）新增 `case "v12":`，按 `Segment(path, 1)`（小写）分派；`Segment(path, 2)` 作为 token/size。实现可复用现有 `WriteText` / `WriteBytes` / `WriteHead` / `Pattern` / `HeaderOf` / `Segment` 辅助函数。

| 端点 | 行为 |
| --- | --- |
| `GET /v12/text/<token>/<size>` | `200`，`Content-Type: text/plain; charset=utf-8`，`Content-Length = size`，body 为 `Pattern(size, token)`（纯 ASCII，便于 `Text` 与 `Sha1Hex` 断言） |
| `GET /v12/bytes/<token>/<size>` | `200`，`Content-Type: application/octet-stream`，`Content-Length = size`，body 为 `Pattern(size, token)` 的字节（下载任务源） |
| `GET/POST /v12/echo/<token>` | 读取请求体（按 `Content-Length`），`200` text/plain，body 为 `token=<token>;method=<METHOD>;xprobe=<X-Probe 头或空>;body=<请求体原文>`（`X-Probe` 为空时写成 `xprobe=;`） |
| `GET /v12/status/<code>` | 按 `<code>` 返回状态码（`400`–`599`，测试用 `404`），text/plain，body 为 `status-<code>`，带 `Content-Length` |
| `GET /v12/redir-same/<token>` | `302`，`Location: /v12/echo/<token>`（同主机相对跳转） |
| `GET /v12/redir-other/<token>` | `302`，`Location: http://localhost:<Port>/v12/echo/<token>`（跨主机名跳转，同端口；`Host` 从 `127.0.0.1` 变为 `localhost`） |
| `GET /v12/loop/<token>` | `302`，`Location: /v12/loop/<token>`（无限自跳，用于 5 跳上限） |
| `GET /v12/bigbody/<size>` | `200`，`Content-Type: application/octet-stream`，`Content-Length = size`（测试传 `8388609` = 8 MiB + 1），以 64 KiB 分块写出 `0x61`（`'a'`）；**客户端提前断开时捕获 `IOException` 并忽略**，服务端不得崩溃或挂起 |

> 所有新路由沿用现有 `Handle` 的错误隔离（连接级 `try/catch`），不得影响既有 33 个场景。

### 4.3 场景 `http-response` 必须断言

前置：`Using` 可用；请求地址都以 `BaseUrl` 拼接。

1. **正常 200（GET + 文本 + 响应头 + 最终 URL）**：`Dim R = HostRef.HttpRequest(BaseUrl & "/v12/text/" & token & "/64")` → `R.StatusCode = 200`；`R.StatusDescription` 非空；`R.ResponseUrl = BaseUrl & "/v12/text/" & token & "/64"`；`R.Headers.ContainsKey("Content-Type")` 且值包含 `text/plain`；`R.Headers("Content-Length") = "64"`；`R.Body.Length = 64`；`R.Text = Pattern(64, token)`（或 `R.Text.StartsWith(token)`，按服务器 Pattern 输出断言）；`R.Body` 与 `Text` 非空。
2. **自定义方法/请求头/请求体**：`Dim R2 = HostRef.HttpRequest(BaseUrl & "/v12/echo/" & token, New PluginHttpOptions With {.Method = "POST", .Body = "probe=1", .Headers = New Dictionary(Of String, String) From {{"X-Probe", "yes"}}})` → `R2.StatusCode = 200`；`R2.Text` 同时包含 `token=<token>`、`method=POST`、`xprobe=yes`、`body=probe=1`。
3. **404 不抛异常**：`HostRef.HttpRequest(BaseUrl & "/v12/status/404")` 不抛异常；`R.StatusCode = 404`；`R.Body` 非 Nothing（内容为 `status-404`）；`R.ResponseUrl` 为请求地址。
4. **同主机重定向：保留自定义头、更新最终 URL**：`HostRef.HttpRequest(BaseUrl & "/v12/redir-same/" & token, New PluginHttpOptions With {.Headers = New Dictionary(Of String, String) From {{"X-Probe", "yes"}}})` → `StatusCode = 200`；`ResponseUrl = BaseUrl & "/v12/echo/" & token`；`Text` 包含 `xprobe=yes`（同主机头保留）。
5. **跨主机重定向：丢弃自定义头**：`HostRef.HttpRequest(BaseUrl & "/v12/redir-other/" & token, 同样的 X-Probe 头)` → `StatusCode = 200`；`ResponseUrl = "http://localhost:18760/v12/echo/" & token`；`Text` 包含 `xprobe=;`（或 `xprobe=` 后紧跟 `;`，即空值）；`xprobe=yes` 不出现。
6. **重定向超限**：`HostRef.HttpRequest(BaseUrl & "/v12/loop/" & token)` 抛 `IO.IOException`，`ex.Message` 包含 `"重定向次数过多"`（5 次上限）。
7. **响应体超限（> 8 MiB）**：`HostRef.HttpRequest(BaseUrl & "/v12/bigbody/8388609")` 抛 `IO.IOException`，`ex.Message` 包含 `"响应超过 8 MB 上限"`；用 `Try/Catch ex As IO.IOException` 捕获并 `Check`。
8. **HEAD / 无响应体边界**：`HostRef.HttpRequest(BaseUrl & "/v12/text/" & token & "/64", New PluginHttpOptions With {.Method = "HEAD"})` → `StatusCode = 200`；`Body.Length = 0`；`Text = ""`（若服务器对 HEAD 未返回 Content-Length 可不检查该头）。
9. **兼容性回归**：同一场景内再调一次 `HostRef.HttpGetString(BaseUrl & "/v12/text/" & token & "/32")` → 返回值 `= Pattern(32, token)`（证明 `HttpGetString` 行为未变）；可选：`HostRef.HttpDownload(Url, 目标相对路径)` 仍返回 `PluginDownloadResult.Ok`（沿用现有用例写法，不重复造轮子）。
10. **权限/白名单边界（可选但建议）**：用 `New Uri(BaseUrl).Host` 以外的地址（例如 `http://example.invalid/` 或 `http://127.0.0.2/`）调用 `HttpRequest` → 应抛 `UnauthorizedAccessException`（白名单或 Uri 解析失败）；探针插件 `net.hosts` 仅含 `127.0.0.1`、`localhost`，不得请求公网。

> 断言 1–7 为必做；8、9 为必做（9 只要求 `HttpGetString`）；10 建议做。所有异常断言都写成 `Dim Thrown As Exception = Nothing : Try … Catch ex As Exception : Thrown = ex : End Try : Check(..., Thrown IsNot Nothing AndAlso Thrown.Message.Contains(...), ...)`，避免依赖精确异常类型以外的细节。

### 4.4 场景 `download-observe` 必须断言

前置：订阅 `下载进度` 与旧事件扩展载荷时需 `events` 权限（plugin.json 已加）；`HostRef.Downloads` 即 `Host.Downloads`。

A. **任务表基础**
1. `Dim L = HostRef.Downloads.List()` 不抛异常且 `L IsNot Nothing`；`HostRef.Downloads.[Get]("not-exist-id-xyz")` 返回 `Nothing`；`HostRef.Downloads.Cancel("not-exist-id-xyz")` 返回 `False`；`HostRef.Downloads.Cancel("")` 返回 `False`。

B. **正常顺序下载任务（Source = Plugin，Completed）**
2. 用 `HostRef.DownloadFiles` 发起 1 个文件、强制走顺序下载器：请求 `Url = BaseUrl & "/v12/bytes/" & token & "/256"`、`RelativePath = "download-observe/" & token & ".bin"`、`Base = PluginDownloadBase.DataFolder`、`Size = 256`、`Sha1 = Sha1Hex(Pattern(256, token))`；`Options = New PluginDownloadOptions With {.Headers = New Dictionary(Of String, String) From {{"X-Obs", "1"}}}`（带自定义头 → 必走顺序下载器）；`Dim H = HostRef.DownloadFiles(...)`；`H.Wait()`；检查 `H.Result` 为 `Ok`（若结果集合不为空则逐条 `Status = "Ok"`）。
3. `Dim After = HostRef.Downloads.List()`；找到 `Source = PluginDownloadSource.Plugin` 且 `PluginId = "download-probe"` 且 `Name = "插件下载：1 个文件"` 且 `State = Completed` 的最新记录 `T`：`T.Id.StartsWith("dl-")`；`T.BytesReceived = 256`；`T.TotalBytes >= 256`（或 `= 256`，按最终补齐逻辑两者都满足 `>=`）；`T.StartTime.Kind = DateTimeKind.Utc`；`T.FinishTime.Kind = DateTimeKind.Utc`；`T.FinishTime >= T.StartTime`；`T.[Error] = ""`；`T.PluginId = "download-probe"`。
4. `Dim G = HostRef.Downloads.[Get](T.Id)`：`G IsNot Nothing`；`G.State = Completed`；`G.Id = T.Id`；`G.BytesReceived = T.BytesReceived`。**快照隔离**：把 `G.State = PluginDownloadState.Failed`，再 `HostRef.Downloads.[Get](T.Id).State` 仍为 `Completed`。
5. **无重复登记**：`After` 中不存在 `Name = "插件下载：1 个文件"` 且 `Source = Launcher` 的记录（旧路径内部 LoaderDownload 不重复登记为内建任务）。
6. **Cancel 对已完成任务无效**：`HostRef.Downloads.Cancel(T.Id)` 返回 `False`。

C. **取消路径（Source = Plugin，Canceled）**
7. 发起一个会持续一段时间的顺序下载（例如 `/slow/` 系列端点或 `/v12/bytes/.../65536` 配合 `Options.MaxBytesPerSecond = 4096`，保证 >1 秒）；轮询 `HostRef.Downloads.List()`（每 50ms，最多 10 秒）直到出现 `Name = "插件下载：1 个文件"`、`State = Running` 的新记录 `C` 且 `C.BytesReceived > 0`（若一直为 0 则至少等到 Running）。
8. `HostRef.Downloads.Cancel(C.Id)` 返回 `True`；轮询直到 `HostRef.Downloads.[Get](C.Id).State = Canceled`（最多 10 秒）；断言 `FinishTime <> DateTime.MinValue`；`[Error] = "已取消"`；`BytesReceived <= TotalBytes`（TotalBytes > 0 时）；再次 `Cancel(C.Id)` 返回 `False`；`H2.Wait()` 正常返回不挂起。
9. 若取消在任务开始前完成（`Cancel` 返回 `False`），重试一次新任务；场景不得因竞态而失败（轮询窗口足够长即可）。

D. **旧事件载荷补全 + 旧处理器兼容（旧路径下载）**
10. 对 `下载开始` 同时注册两个处理器：`HostRef.Events.On("下载开始", Sub(Target As String) …)`（旧签名，记录 `OldStartedTarget`）与 `HostRef.Events.On("下载开始", Sub(Target As String, TaskId As String, Source As String, Name As String) …)`（扩展签名，记录各字段）；对 `下载完成` 同时注册 `Sub(Target As String, Success As Boolean)`（旧签名，记录 `OldFinishedSuccess`）与 `Sub(Target As String, Success As Boolean, TaskId As String, Source As String, Name As String, BytesReceived As Long, TotalBytes As Long, ErrorText As String)`。
11. 触发一次旧路径下载：`HostRef.DownloadFiles` 恰好 1 个文件、`Base = PluginDownloadBase.Instance`、`RelativePath = "download-observe/" & token & "-legacy.bin"`、`Url = BaseUrl & "/v12/bytes/" & token & "/128"`、`Sha1 = Sha1Hex(Pattern(128, token))`、`Options = Nothing`（默认选项 → `UseSequential = False` → 走 `RunLegacyDownloads`）；`H3.Wait()`；用事件门（现有 `EventGate` 或自建 `ManualResetEvent`/计数轮询）等待上述处理器被调用（最多 5 秒）。
12. 断言：`OldStartedTarget = "插件下载：1 个文件"`；扩展处理器收到 `Target = "插件下载：1 个文件"`、`TaskId` 以 `"dl-"` 开头且 `HostRef.Downloads.[Get](TaskId)` 非空、`Source = "plugin"`、`Name = "插件下载：1 个文件"`；`OldFinishedSuccess = True`；扩展完成处理器收到 `Target = "插件下载：1 个文件"`、`Success = True`、`TaskId` 与开始事件相同、`Source = "plugin"`、`Name = "插件下载：1 个文件"`、`BytesReceived = 128`（或 `>= 128`，按聚合最终值）、`TotalBytes >= 128`、`ErrorText = ""`；对应任务记录最终为 `Completed`。
13. **旧处理器未被破坏**：上述 1 参数/2 参数旧处理器都实际执行了（记录计数 ≥ 1 并由 `Check` 断言），`report.json` 中不得出现「插件事件处理失败」导致的探针异常。

E. **启动器内建下载来源（Launcher）**
14. 直接模拟宿主事件：`RaiseDownloadStarted("下载测试：内建-" & token)`；随后 `Dim LL = HostRef.Downloads.List()` 找到 `Name = "下载测试：内建-" & token` 的 `Launcher` 记录 `LT`：`LT.Id.StartsWith("launcher-")`；`LT.State = PluginDownloadState.Running`；`LT.TotalBytes = -1`；`LT.BytesReceived = 0`；`LT.PluginId = ""`；`LT.StartTime.Kind = DateTimeKind.Utc`；`HostRef.Downloads.Cancel(LT.Id)` 返回 `False`（内建不支持取消）。
15. `RaiseDownloadFinished("下载测试：内建-" & token, True)`：再 `Get(LT.Id)` → `State = Completed`、`FinishTime <> DateTime.MinValue`、`[Error] = ""`。另起一个 `RaiseDownloadStarted("下载测试：失败-" & token)` → `RaiseDownloadFinished("下载测试：失败-" & token, False)` → 记录 `State = Failed`、`[Error]` 非空（`"启动器内建下载失败"`）。
16. 扩展 `下载开始`/`下载完成` 处理器确认内建事件载荷：`Source = "launcher"`、`TaskId` 为对应 `launcher-N`（与 `Get(TaskId)` 一致）、`Name` 为任务名；`下载完成` 的 `BytesReceived = 0`、`TotalBytes = -1`。

F. **`下载进度` 事件**
17. 注册扩展处理器 `HostRef.Events.On("下载进度", Sub(TaskId As String, Name As String, BytesReceived As Long, TotalBytes As Long, State As String) …)` 记录所有到达（线程安全列表）。
18. 在 B 的顺序下载之后（或重新执行一次小文件顺序下载），等待事件门（最多 5 秒），断言：至少收到 1 条 `TaskId = T2.Id` 的进度事件；其中必有一条 `State = "Completed"` 且 `BytesReceived = 256`、`TotalBytes >= 256`、`Name = "插件下载：1 个文件"`；`Running` 状态事件数量 ≤ `(下载耗时毫秒 / 500) + 3`（节流上限）；取消任务 C 的进度事件中包含 `State = "Canceled"`。
19. 顺序下载 `events` 订阅被拒绝（无 `events` 权限）的旧行为不需要在本场景重测（已有其他场景覆盖）。

### 4.5 场景 `event-order` 必须断言

前置：`events` 权限已加；订阅全部通过 `HostRef.Events`。

1. **后台单线程投递**：用 `HostRef.Events.OnEnvelope("下载开始", Sub(Env) …)` 注册处理器，在处理器内记录 `Thread.CurrentThread.Name`、`Thread.CurrentThread.IsBackground`、`Thread.CurrentThread.ManagedThreadId` 与 `Env.EventId`、`Env.TimeUtc`、`Env.EventName`、`Env.Args`。触发 `RaiseDownloadStarted("下载测试：顺序-1")` + `RaiseDownloadFinished("下载测试：顺序-1", True)`，等待门（最多 5 秒）：断言处理器被调用；`ThreadName = "PCL-PluginEvents"`；`IsBackground = True`；处理器线程 ID ≠ 触发线程 ID。
2. **EventId 与时间戳**：收集本次场景收到的所有信封（`下载开始`、`下载完成`、`下载进度`，经 `OnEnvelope` 注册）：`EventId >= 1`；按到达顺序（数组索引）**严格递增**（`Id(i) > Id(i-1)`）；`TimeUtc.Kind = DateTimeKind.Utc`；`Math.Abs((DateTime.UtcNow - TimeUtc).TotalSeconds) < 60`；到达顺序的 `TimeUtc` 非递减。
3. **FIFO 顺序与交错**：连续触发 5 组 `RaiseDownloadStarted("下载测试：顺序-i")` + `RaiseDownloadFinished("下载测试：顺序-i", True)`（`i = 0..4`，名称互不相同），同时注册 `OnEnvelope` 与旧式 `On` 处理器分别记录事件名/名称；等待全部到达（最多 5 秒）：`OnEnvelope` 记录的顺序严格为 `开始(顺序-0), 完成(顺序-0), 开始(顺序-1), 完成(顺序-1), …`；旧式 `On("下载开始", Sub(Target As String) …)` 记录顺序同样为 `顺序-0, 顺序-1, …`；两者看到的事件顺序一致；任务表中 5 个 `Launcher` 记录按 `Id` 递增、终态均为 `Completed`。
4. **扩展签名处理器与旧签名处理器共存**：对 `下载开始` 注册 1 参数、4 参数、`OnEnvelope` 三种处理器；对 `下载完成` 注册 2 参数、8 参数、`OnEnvelope` 三种处理器；触发一次 `RaiseDownloadStarted("下载测试：混合")` + `RaiseDownloadFinished("下载测试：混合", True)`；断言三类处理器都计数 +1；扩展处理器收到的 `TaskId` 与 `OnEnvelope` 的 `Env.Args(1)` 一致、`Source = "launcher"`、`Name = "下载测试：混合"`；旧 1 参数处理器收到的 `Target = "下载测试：混合"`，旧 2 参数处理器收到的 `Success = True`。
5. **优先级与一次性**：`OnEnvelope("下载进度", handlerA, Priority:=10)` 与 `OnEnvelope("下载进度", handlerB, Priority:=0)`（或复用同一事件做两次 `RaiseDownloadStarted`），触发后断言 A 先于 B（两者同一线程顺序执行）；`OnEnvelope(..., OnlyOnce:=True)` 触发两次只执行一次；`Off` 后退订的处理器不再收到（用旧式 `Off(EventName, Handler)` 亦可退订 `OnEnvelope` 注册的处理器，因为委托类型同为 `PluginEventHandler`，退订按引用相等）。
6. **插件自有事件仍同步**：`Dim Before = HostRef.Events.SubscriberCount("主题切换")`；注册 `HostRef.Events.On("主题切换", Sub(IsDark As Boolean) …)` 并计数；`Dim N = HostRef.Events.Emit("主题切换", True)` → `N = Before + 1`；处理器在 `Emit` 返回前已执行（计数已更新）；该 `On` 处理器在调用线程同步执行；`OnEnvelope("主题切换", ...)` 同样在 `Emit` 返回前收到信封且 `Env.EventId` 大于此前所有事件 ID。
7. **订阅权限**：若探针未声明 `events` 权限，`On`/`OnEnvelope` 都被拒绝且 `SubscriberCount = 0`（本场景依赖已声明 `events`；此条作为文档约定，不在探针中模拟无权限）。

> 探针中等待异步事件统一用现有 `EventGate`/`ManualResetEventSlim`/`Threading.ManualResetEvent` 等机制，禁止 `Thread.Sleep` 固定等待；超时视为失败并写 `Check`。处理器内只做轻量记录（写入并发安全的列表/字段），不要在处理器内调用会阻塞的 API 或再次触发宿主事件。

### 4.6 `tools\tests\downloads.e2e.ps1` 与 README

- `$expected` 增加 `'http-response'`、`'download-observe'`、`'event-order'`（共 36 个场景；旧的 33 个必须继续通过）。
- e2e 的探针编译/拷贝流程沿用现有逻辑（探针与 `ModPlugin.vb` 一起编译）；新增场景无需额外参数或端点开关。
- `tools\tests\README.md`：在场景清单/说明中补充 3 个场景、探针 `events` 权限与 `minApiVersion 12` 的变化、`download-server.ps1` 新增的 `/v12/*` 端点一览，以及「`Host.Downloads` 只跟踪顶层内建下载、不统计字节/不可取消」的范围裁剪说明。

---

## 5. 文件级工单表

> 写范围（write scopes）互不重叠；每个工单只改下面列出的文件。执行顺序建议：**CODE-1 → CODE-2 与 DOC-1 并行 → TEST-1**；任务依赖：`CODE-2 blocked_by CODE-1`、`TEST-1 blocked_by CODE-1, CODE-2`、`DOC-1` 无依赖（内容已在本契约冻结）。

| 工单 | 角色 | 写范围（文件） | 编码 / 行尾 |
| --- | --- | --- | --- |
| CODE-1 | Coder | `Plain Craft Launcher 2\Modules\ModPlugin.vb` | UTF-8 无 BOM、纯 LF |
| CODE-2 | Coder | `tools\tests\download-probe\DownloadProbe.vb`、`tools\tests\download-probe\plugin.json`、`tools\tests\download-server.ps1` | vb/json：UTF-8 无 BOM、LF；ps1：UTF-8 **带 BOM**、CRLF |
| TEST-1 | Tester | `tools\tests\downloads.e2e.ps1`、`tools\tests\README.md` | ps1：UTF-8 带 BOM、CRLF；md：UTF-8 无 BOM、LF |
| DOC-1 | Doc | `PLUGIN-DEV.md`、`docs\API-ROADMAP.md`、`docs\更新记录.md` | UTF-8 无 BOM、LF |

> 说明：CODE-2 的 3 个文件同属一个探针测试夹具（场景实现 + 权限/版本 + 服务端端点），DOC-1 的 3 个文件同属文档变更；两者均不与其它工单重叠。

### 5.1 CODE-1 — 宿主 API 实现

- **目标**：按 §2、§3 修改 `Plain Craft Launcher 2\Modules\ModPlugin.vb`，实现 A1/B1/S5 全部公开类型与成员，`ApiVersionUi` 11 → 12。
- **接口规格**：逐字采用 §2 中给出的 VB 代码；所有锚点见 §3；不得增删/改名任何公开成员；不得改变 `HttpGetString`、`HttpDownload`、`HttpDownloadResult`、`PluginHttpOptions`、`IPclPluginEvents` 等既有签名及语义。
- **验收标准**：
  - 文件 UTF-8 无 BOM、纯 LF；`tools\preflight.ps1 -AllowDirty` 的 encoding/parse/privacy 段通过（`ModPlugin.vb` 同时被 pwsh 7 与 Windows PowerShell 5.1 解析通过）。
  - `& .\build.ps1` 退出码 0，输出无 `: error `。
  - `ApiVersionUi = 12`；`PluginEvents.All().Length = 16`；`GetSignature("下载开始")`、`GetSignature("下载完成")`、`GetSignature("下载进度")` 与 §7 一致。
  - 旧式处理器兼容：`On("下载开始", Sub(Target As String))`、`On("下载完成", Sub(Target As String, Success As Boolean))` 在事件带新参数后仍被调用（由 CODE-2 的探针 `download-observe`/`event-order` 验证）。
  - 宿主事件在 `PCL-PluginEvents` 后台线程按 FIFO 投递；`Host.Events.Emit` 仍同步返回执行数（由探针验证）。
- **禁止事项**：禁止修改其它任何文件（含 `ModNet.vb`、`ModBase.vb`、`tests\*`）；禁止改既有事件常量值/既有公开签名/既有事件委托；禁止改 `DownloadFiles` 的权限、校验、下载路径选择（`UseSequential` 条件）与逐文件结果语义；禁止给 `HttpGetString`/`HttpDownload` 增加新行为；禁止保留未完成的标记或空模板；禁止 git 提交；禁止改变文件编码/行尾。

### 5.2 CODE-2 — 探针与服务端

- **目标**：在 `tools\tests\download-probe\DownloadProbe.vb` 增加 `http-response`、`download-observe`、`event-order` 三个场景（§4.3–§4.5）；更新 `plugin.json`（§4.1）；在 `download-server.ps1` 增加 `/v12/*` 端点（§4.2）。
- **接口规格**：场景名与断言逐条按 §4；探针只使用 §2 定义的公开 API（`HostRef.HttpRequest`、`HostRef.Downloads`、`HostRef.Events.OnEnvelope`、`On` 的扩展签名、`PluginEventEnvelope`、`PluginDownloadTaskInfo`、`PluginDownloadSource`/`PluginDownloadState` 枚举），以及探针内已有的辅助函数（`Check`/`Record`/`Guard`/`Pattern`/`Sha1Hex`/`BaseUrl`/`EventGate`）与模块内公开的 `RaiseDownloadStarted`/`RaiseDownloadFinished`（仅限模拟内建下载事件）。
- **验收标准**：
  - `plugin.json` 为合法 JSON：`version = "1.6.0"`、`minApiVersion = 12`、`permissions.events = true`，其余字段保留；UTF-8 无 BOM。
  - `download-server.ps1` 为 UTF-8 带 BOM、CRLF；pwsh 7 与 Windows PowerShell 5.1 均可解析；既有 33 场景端点不变；`/v12/bigbody` 在客户端断连时不报错退出、不挂起。
  - 三个新场景在 `report.json` 中都有以场景名为键的通过记录；探针编译通过（由 TEST-1 的 e2e 与 `build.ps1` 验证）。
- **禁止事项**：禁止修改 `ModPlugin.vb`、e2e 脚本、README、文档；禁止修改既有场景断言或删除既有端点；禁止在探针中硬编码绝对路径、用户名或公网地址；禁止让新场景互相依赖执行顺序（每个场景自包含、用唯一 token/文件名避免冲突）；禁止 `Thread.Sleep` 固定等待；禁止保留未完成的标记或空模板；禁止 git 提交。

### 5.3 TEST-1 — e2e 场景期望与 README

- **目标**：把 `http-response`、`download-observe`、`event-order` 加入 `tools\tests\downloads.e2e.ps1` 的 `$expected` 并在 `tools\tests\README.md` 记录新场景、权限/版本变化、新端点与范围裁剪。
- **接口规格**：e2e 按场景名检查 `report.json`；仅当 CODE-2 的场景名与探针里的 `Guard` 名逐字一致时通过。
- **验收标准**：
  - `downloads.e2e.ps1` 为 UTF-8 带 BOM、CRLF，pwsh 7 与 Windows PowerShell 5.1 解析通过；全量运行 36 个场景全部通过（至少新增 3 个场景通过，旧 33 个不回归）。
  - `tools\tests\README.md` 为 UTF-8 无 BOM、LF，新增内容与实际实现一致（场景名逐字一致、端点表与 §4.2 一致、说明 `Host.Downloads` 裁剪范围）。
  - 若发现 CODE-1/CODE-2 的实现与契约不一致：记录具体失败场景与期望，不修改别人的文件，由 lead 派 FIX 处理。
- **禁止事项**：禁止修改 `ModPlugin.vb`、探针、服务端、文档；禁止通过放宽断言、跳过场景或修改 `$expected` 之外的方式来“凑通过”；禁止 git 提交。

### 5.4 DOC-1 — 插件开发文档与更新记录

- **目标**：
  1. `PLUGIN-DEV.md`：标题行（第 1 行）由 `# PCL Harness 插件开发指南（API v11）` 改为 `# PCL Harness 插件开发指南（API v12）`；在 `## API v11（当前版本）`（:1181）之前插入新章节 `## API v12（当前版本）`，并把第 1181 行标题改为 `## API v11（历史版本）`。新章节必须包含：A1 `Host.HttpRequest`/`PluginHttpResponse` 用法与语义表（权限、白名单、重定向、8 MiB、404 不抛异常、异常类型）；B1 `Host.Downloads` 三方法、`PluginDownloadTaskInfo` 字段、来源/状态枚举、`下载开始`/`下载完成` 完整签名（旧签名兼容说明）、`下载进度` 节流与终态保证；S5 `EventId`/`TimeUtc`/后台线程 `PCL-PluginEvents`/FIFO、`OnEnvelope` 示例、旧处理器参数截取规则、插件自有 `Emit` 仍同步、不要阻塞事件处理器的提示；范围裁剪（内建下载只跟踪顶层、无字节、不可取消）。
  2. `docs\API-ROADMAP.md`：把第 43–49 行表格中的 `A1`、`B1`、`S5` 行标记为已实现（与文件里「已完成」条目的现有写法一致，例如补上版本 3.13.0 并在 :53-66 的已完成区域追加对应条目；`S1` 及其它未完成行保持不变）。
  3. `docs\更新记录.md`：在文件末尾追加 `## §… 插件 API v12：HTTP 响应层、下载可观测性与事件时间顺序（3.13.0 待发版）` 条目，列出 A1/B1/S5 的用户可见变化、兼容性说明与范围裁剪；标题后缀 `待发版` 必须保留（满足 preflight 的未发布版本检查），发版时再改。
- **验收标准**：三个文件均为 UTF-8 无 BOM、纯 LF；`tools\preflight.ps1 -AllowDirty` 全部通过（含更新记录 `待发版` 检查与隐私扫描）；文档中的类型名、事件名、参数顺序、枚举值、错误文案与 §7 逐字一致；示例代码可直接编译（`Option Strict Off` 语义一致）。
- **禁止事项**：禁止修改其它文件（含代码与测试）；禁止把文档写成「未发布号已发布」；禁止写本机绝对路径、用户名、计算机名、公网 IP；禁止修改既有历史版本章节的既有内容（只允许改 v11 章节标题的「当前/历史」标识与新章节插入）；禁止保留未完成的标记或空模板；禁止 git 提交。

---

## 6. 验收命令

在仓库根目录执行（Windows，PowerShell 7 的 `pwsh`）：

```powershell
# 1) 预检（编码 / 解析 / 版本 / 更新记录 / 隐私等）
pwsh -NoProfile -ExecutionPolicy Bypass -File tools\preflight.ps1 -AllowDirty

# 2) 构建（要求退出码 0，且输出中没有 ": error "）
& .\build.ps1

# 3) 端到端测试（按 tools\tests\README.md 的命令；全量运行，36 个场景应全部通过）
pwsh -NoProfile -ExecutionPolicy Bypass -File tools\tests\downloads.e2e.ps1
```

- preflight 要求 `fail=0` 且退出码 0；`ModPlugin.vb`/`PLUGIN-DEV.md`/`docs\更新记录.md` 必须 LF 无 BOM，`tools\*.ps1`、`tools\tests\*.ps1`、`build.ps1` 必须 UTF-8 BOM + CRLF；`docs\更新记录.md` 最后一个 `## §` 标题必须匹配 `ModBase.VersionBaseName` 或带 `未发布/待发版/unreleased`（3.13.0 待发版条目未发布期间走后者）。
- e2e 的完整参数与输出位置见 `tools\tests\README.md`；三个新场景名在 `$expected` 中逐字为 `http-response`、`download-observe`、`event-order`。
- 若 `build.ps1` 报 `: error `，先修构建错误再跑 preflight；禁止用跳过/放宽检查的方式通过验收。

---

## 7. 共享常量 / 命名约定（逐字）

> 以下名字与取值是 CODE-1 / CODE-2 / TEST-1 / DOC-1 的共同契约，必须逐字一致（大小写、下划线、连字符、空格）。

### 7.1 类型名

| 类型 | 种类 | 说明 |
| --- | --- | --- |
| `PluginHttpResponse` | Public Class | A1 响应对象 |
| `PluginDownloadSource` | Public Enum | `Plugin = 0`、`Launcher = 1` |
| `PluginDownloadState` | Public Enum | `Pending = 0`、`Running = 1`、`Completed = 2`、`Canceled = 3`、`Failed = 4` |
| `PluginDownloadTaskInfo` | Public Class | 任务快照 |
| `PluginDownloadManager` | Public Class | `Host.Downloads` 的类型 |
| `PluginDownloadTaskRecord` | Friend Class | 内部记录（不公开） |
| `PluginEventEnvelope` | Public Class | 事件元数据 + 参数 |
| `PluginEventHandler` | Public Delegate Sub | `Sub(Envelope As PluginEventEnvelope)` |
| `PluginEventDispatcher` | Friend Class | 后台单线程分发器 |
| `PluginDownloadPlan` | Private Class（既有） | 新增 `ProgressBytes`、`OwnerRecord`、`BatchPlans` 字段 |

### 7.2 新公开成员

| 成员 | 签名 |
| --- | --- |
| `PluginHost.HttpRequest` | `Public Function HttpRequest(Url As String) As PluginHttpResponse` |
| `PluginHost.HttpRequest` | `Public Function HttpRequest(Url As String, Options As PluginHttpOptions) As PluginHttpResponse` |
| `PluginHost.Downloads` | `Public ReadOnly Downloads As New PluginDownloadManager()` |
| `PluginDownloadManager.List` | `Public Function List() As List(Of PluginDownloadTaskInfo)` |
| `PluginDownloadManager.Get` | `Public Function [Get](Id As String) As PluginDownloadTaskInfo`（调用写法 `Host.Downloads.[Get](id)`） |
| `PluginDownloadManager.Cancel` | `Public Function Cancel(Id As String) As Boolean` |
| `PluginEventBus.OnEnvelope` | `Public Sub OnEnvelope(EventName As String, Handler As PluginEventHandler, Optional Priority As Integer = 0, Optional OnlyOnce As Boolean = False)` |
| `PluginEvents.DownloadProgress` | `Public Const DownloadProgress As String = "下载进度"` |
| `ApiVersionUi` | `Public Const ApiVersionUi As Integer = 12` |

### 7.3 事件名与签名（`PluginEvents`）

| 事件名（值） | 常量 | 完整签名（`GetSignature` 返回值） |
| --- | --- | --- |
| `下载开始` | `DownloadStarted` | `"(target As String, taskId As String, source As String, name As String)"` |
| `下载完成` | `DownloadFinished` | `"(target As String, success As Boolean, taskId As String, source As String, name As String, bytesReceived As Long, totalBytes As Long, error As String)"` |
| `下载进度` | `DownloadProgress` | `"(taskId As String, name As String, bytesReceived As Long, totalBytes As Long, state As String)"` |

其余 13 个常量与签名保持不变；`All()` 顺序：原 15 个顺序不变，`DownloadProgress` 紧跟 `DownloadFinished` 之后。

### 7.4 字段名、取值与文案

| 项 | 取值 / 规则 |
| --- | --- |
| 任务 ID 前缀 | 插件下载 `"dl-" & N`；内建下载 `"launcher-" & N`（`N` 从 1 起，各自独立递增） |
| `PluginDownloadTaskInfo` 属性 | `Id`（String）、`Source`（PluginDownloadSource）、`Name`（String）、`State`（PluginDownloadState）、`BytesReceived`（Long，默认 0）、`TotalBytes`（Long，默认 -1）、`StartTime`（DateTime，UTC）、`FinishTime`（DateTime，`DateTime.MinValue` 表示未结束）、`[Error]`（String，默认 ""）、`PluginId`（String，默认 ""） |
| 事件 `source` 字符串 | `"plugin"` / `"launcher"` |
| 事件 `state` 字符串（下载进度） | `"Running"` / `"Completed"` / `"Canceled"` / `"Failed"`（= `PluginDownloadState.ToString()`） |
| 取消错误文案 | `"已取消"` |
| 内建下载失败文案 | `"启动器内建下载失败"` |
| 内建下载超时文案 | `"启动器内建下载超时：6 小时内未收到完成事件（可能已被取消）"` |
| 下载进度节流间隔 | 500 毫秒（每任务首次进度必发，终态必发） |
| 内建下载超时阈值 | 6 小时 |
| `Host.Downloads` 保留上限 | 500 条（优先保留 `Pending`/`Running`；`List()` 返回全部保留项） |
| 事件线程名 | `"PCL-PluginEvents"`（`IsBackground = True`） |
| `EventId` 起始 | 1，`Long`，`Interlocked.Increment`，宿主与插件事件共用 |
| 时间戳 | `DateTime.UtcNow`，`Kind = DateTimeKind.Utc` |
| 响应体上限 | `8L * 1024 * 1024` = 8,388,608 字节；超限文案 `"响应超过 8 MB 上限，已中止"` |
| 重定向上限 | 5 跳；超限文案 `"重定向次数过多（超过 5 次）："` 后接原始 URL |
| `HttpRequest` 无 `net` 权限文案 | `"插件 " & Info.DisplayName & " 没有 net 权限"`（与 `HttpGetString` 相同） |
| 旧路径内部下载抑制前缀 | `"插件下载："`（`Name.StartsWith("插件下载：", StringComparison.Ordinal)` 时按插件任务处理，不登记为 `Launcher`） |
| 探针场景名 | `http-response`、`download-observe`、`event-order` |
| 探针 `plugin.json` | `version` = `"1.6.0"`；`minApiVersion` = `12`；`permissions.events` = `true` |
| 服务端端口 | `18760`（既有）；新端点前缀 `/v12/`：`text/<token>/<size>`、`bytes/<token>/<size>`、`echo/<token>`、`status/<code>`、`redir-same/<token>`、`redir-other/<token>`、`loop/<token>`、`bigbody/<size>` |
| 探针报告 | 由现有 `Check` / `Record` 写入 `report.json`；场景名作为报告键由现有机制决定 |

### 7.5 工单写范围（写 scope 摘要）

| 工单 | 写范围 |
| --- | --- |
| CODE-1 | `Plain Craft Launcher 2\Modules\ModPlugin.vb` |
| CODE-2 | `tools\tests\download-probe\DownloadProbe.vb`、`tools\tests\download-probe\plugin.json`、`tools\tests\download-server.ps1` |
| TEST-1 | `tools\tests\downloads.e2e.ps1`、`tools\tests\README.md` |
| DOC-1 | `PLUGIN-DEV.md`、`docs\API-ROADMAP.md`、`docs\更新记录.md` |

（契约完）
