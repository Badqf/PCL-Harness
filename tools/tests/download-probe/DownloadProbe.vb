Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Text
Imports PCL

''' <summary>
''' 下载引擎探针（tools/tests 专用）：在真实启动器里跑一遍 DownloadFiles 的场景矩阵，
''' 每条结果写进插件数据目录的 report.json，由 tools/tests/downloads.e2e.ps1 判定。
''' 需要配套的 tools/tests/download-server.ps1 跑在 127.0.0.1:18760。
''' </summary>
Public Class DownloadProbePlugin
    Implements IPclPlugin
    Implements IPclPluginDownloads

    ''' <summary>测试服务器地址；plugin.json 的 net.hosts 必须包含这个主机。</summary>
    Private Const BaseUrl As String = "http://127.0.0.1:18760"
    ''' <summary>宿主下载硬上限：16 GiB。</summary>
    Private Const HostLimit As Long = 17179869184L
    Private Const KiB As Long = 1024L
    Private Const MiB As Long = 1048576L

    Private HostRef As PluginHost
    Private ReadOnly ReportGate As New Object()
    Private ReadOnly Lines As New List(Of String)()
    Private EventGate As New System.Threading.ManualResetEventSlim(False)
    Private EventResults As List(Of PluginDownloadItemResult)

    ' ---------- 生命周期 ----------

    Public Sub OnLoad(Host As PluginHost) Implements IPclPlugin.OnLoad
        HostRef = Host
        Host.LogInfo("[下载探针] 已加载，准备执行场景（需要 download-server.ps1 已在 18760 监听）")
        'OnLoad 有 10 秒上限，场景放后台线程
        Dim Worker As New System.Threading.Thread(AddressOf RunAll)
        Worker.IsBackground = True
        Worker.Name = "pcl-download-probe"
        Worker.Start()
    End Sub

    Public Sub OnUnload() Implements IPclPlugin.OnUnload
    End Sub

    ''' <summary>批量下载结束回调（每个文件的结果都在列表里）。</summary>
    Public Sub OnDownloadsFinished(Results As List(Of PluginDownloadItemResult)) Implements IPclPluginDownloads.OnDownloadsFinished
        EventResults = Results
        EventGate.Set()
    End Sub

    ' ---------- 主流程 ----------

    Private Sub RunAll()
        Dim Started As DateTime = DateTime.UtcNow
        Try
            '实例由启动页选好之后才能解析实例相对路径，插件加载可能早于它
            Dim Deadline As Date = Date.UtcNow.AddSeconds(90)
            While String.IsNullOrWhiteSpace(HostRef.InstanceFolder) AndAlso Date.UtcNow < Deadline
                System.Threading.Thread.Sleep(250)
            End While
            If String.IsNullOrWhiteSpace(HostRef.InstanceFolder) Then
                Throw New InvalidOperationException("等待 90 秒仍没有选中的游戏实例，无法解析实例相对路径")
            End If
            Record("instance-selected", True, HostRef.InstanceFolder)

            Guard("single", AddressOf CaseSingle)
            Guard("alt-404", AddressOf CaseAlt404)
            Guard("alt-bad-content", AddressOf CaseAltBad)
            Guard("all-fail-diagnostics", AddressOf CaseAllFail)
            Guard("max-3-attempts", AddressOf CaseMaxAttempts)
            Guard("limit-boundary", AddressOf CaseLimitBoundary)
            Guard("resume-droponce", AddressOf CaseResumeDropOnce)
            Guard("resume-norange-restart", AddressOf CaseResumeNoRange)
            Guard("resume-badtotal-restart", AddressOf CaseResumeBadTotal)
            Guard("cancel-running", AddressOf CaseCancelRunning)
            Guard("cancel-queued", AddressOf CaseCancelQueued)
            Guard("read-timeout", AddressOf CaseTimeout)
            Guard("rate-limit", AddressOf CaseRateLimit)
            Guard("parallel-4-vs-serial", AddressOf CaseParallel)
            Guard("headers-auth", AddressOf CaseHeadersAuth)
            Guard("headers-batch-merge", AddressOf CaseHeadersMerge)
            Guard("headers-rejected", AddressOf CaseHeadersRejected)
            Guard("headers-download", AddressOf CaseHeadersDownload)
            Guard("header-host-scope", AddressOf CaseHeaderHostScope)
            Guard("http-post-body", AddressOf CaseHttpPost)
            Guard("http-head", AddressOf CaseHttpHead)
            Guard("http-method-reject", AddressOf CaseHttpMethodReject)
            Guard("base-datafolder-ok", AddressOf CaseBaseDataFolder)
            Guard("base-datafolder-escape", AddressOf CaseBaseDataFolderEscape)
            Guard("base-absolute-ok", AddressOf CaseBaseAbsolute)
            Guard("base-absolute-denied", AddressOf CaseBaseAbsoluteDenied)
            Guard("modpack-inspect", AddressOf CaseModpackInspect)
            Guard("remote-modpack", AddressOf CaseModpackRemote)
        Guard("task-callback", AddressOf CaseTaskCallback)
        Guard("modpack-target", AddressOf CaseTargetInstance)
        Guard("modpack-quilt", AddressOf CaseModpackQuilt)
        Guard("http-response", AddressOf CaseHttpResponse)
        Guard("download-observe", AddressOf CaseDownloadObserve)
        Guard("event-order", AddressOf CaseEventOrder)
        Dim MmcPack = Environment.GetEnvironmentVariable("PCL_PROBE_MMC_PACK")
        If Not String.IsNullOrEmpty(MmcPack) Then Guard("modpack-mmc", Sub() CaseModpackMMC(MmcPack))
        Catch ex As Exception
            Record("probe-harness", False, "探针本身异常：" & ex.ToString())
        Finally
            WriteReport(Started)
        End Try
    End Sub

    '真实 Prism 组件补丁包（只有设置了 PCL_PROBE_MMC_PACK 才会跑，用于人工验证方案 A）
    Private Sub CaseModpackMMC(Pack As String)
        Dim LocalCopy As String = IO.Path.Combine(HostRef.DataFolder, "mmc-probe.zip")
        Try
            If Not IO.File.Exists(LocalCopy) Then IO.File.Copy(Pack, LocalCopy, True)
            Dim Handle = HostRef.InstallModpack(LocalCopy, New PluginModpackOptions With {.InstanceName = "probe-mmc"})
            Try
                Handle.Wait()
            Catch ex As Exception
                Record("modpack-mmc", False, "等待抛出=" & ex.Message)
                Return
            End Try
            Dim Result = TryCast(Handle.Result, PluginModpackResult)
            If Result Is Nothing Then
                Record("modpack-mmc", False, "完成但没有结果")
            Else
                Record("modpack-mmc", Result.Success, "完成 结果=" & If(Result.Success, "成功", Result.Message))
            End If
        Catch ex As Exception
            Record("modpack-mmc", False, "异常=" & ex.GetType().Name & "：" & ex.Message)
        End Try
    End Sub

    Private Sub Guard(Name As String, Body As Action)
        Try
            Body()
        Catch ex As Exception
            Record(Name, False, "异常：" & ex.GetBaseException().Message)
        End Try
    End Sub

    ' ---------- 场景 1–5：源切换与诊断 ----------

    ''' <summary>单源成功：内容、长度、SHA-1 全部由下载器自己校验。</summary>
    Private Sub CaseSingle()
        Dim Rel = "probe\single\a.bin", Token = "single-1", Size = 4096L
        Dim Files = One(Req(BaseUrl & "/ok/" & Token & "/" & Size, Rel, Sha1Hex(Pattern(Size, Token)), Size))
        Dim R = Find(Batch(Files, New PluginDownloadOptions()), Rel)
        Check("single", R IsNot Nothing AndAlso R.Status = "Ok" AndAlso R.Bytes = Size, Desc(R))
    End Sub

    ''' <summary>首源 404，备用源成功。</summary>
    Private Sub CaseAlt404()
        Dim Rel = "probe\alt404\a.bin", Token = "alt404", Size = 1024L
        Dim Req0 = Req(BaseUrl & "/404/" & Token, Rel, Sha1Hex(Pattern(Size, Token)), Size)
        Req0.AltUrls = New List(Of String) From {BaseUrl & "/ok/" & Token & "/" & Size}
        Dim R = Find(Batch(One(Req0), New PluginDownloadOptions()), Rel)
        Check("alt-404", R IsNot Nothing AndAlso R.Status = "Ok" AndAlso R.Bytes = Size, Desc(R))
    End Sub

    ''' <summary>首源 200 但内容不对（SHA-1 不符），换源后成功。</summary>
    Private Sub CaseAltBad()
        Dim Rel = "probe\altbad\a.bin", Token = "altbad", Size = 2048L
        Dim Req0 = Req(BaseUrl & "/wrong/" & Token, Rel, Sha1Hex(Pattern(Size, Token)), Size)
        Req0.AltUrls = New List(Of String) From {BaseUrl & "/ok/" & Token & "/" & Size}
        Dim R = Find(Batch(One(Req0), New PluginDownloadOptions()), Rel)
        Check("alt-bad-content", R IsNot Nothing AndAlso R.Status = "Ok" AndAlso R.Bytes = Size, Desc(R))
    End Sub

    ''' <summary>三个源都是 404：失败，且逐源诊断都在。</summary>
    Private Sub CaseAllFail()
        Dim Rel = "probe\allfail\a.bin", Sha = Sha1Hex(Pattern(KiB, "allfail"))
        Dim Req0 = Req(BaseUrl & "/404/allfail-1", Rel, Sha, 0)
        Req0.AltUrls = New List(Of String) From {BaseUrl & "/404/allfail-2", BaseUrl & "/404/allfail-3"}
        Dim R = Find(Batch(One(Req0), New PluginDownloadOptions()), Rel)
        Dim Msg As String = If(R Is Nothing, "", R.Message)
        Dim Ok0 As Boolean = R IsNot Nothing AndAlso R.Status = "Failed" AndAlso
            Msg.Contains("全部下载源均失败") AndAlso CountOf(Msg, "源") >= 4
        Check("all-fail-diagnostics", Ok0, If(R Is Nothing, "没有结果", R.Status & " | " & Msg))
    End Sub

    ''' <summary>5 个源全失败：尝试预算 3 次封顶，第 4/5 个源不该被请求。</summary>
    Private Sub CaseMaxAttempts()
        Dim Rel = "probe\max3\a.bin", Sha = Sha1Hex(Pattern(KiB, "max3"))
        Dim Req0 = Req(BaseUrl & "/404/max3-1", Rel, Sha, 0)
        Req0.AltUrls = New List(Of String) From {
            BaseUrl & "/404/max3-2", BaseUrl & "/404/max3-3", BaseUrl & "/404/max3-4", BaseUrl & "/404/max3-5"}
        Dim R = Find(Batch(One(Req0), New PluginDownloadOptions()), Rel)
        Dim Msg As String = If(R Is Nothing, "", R.Message)
        '诊断里含 "全部下载源均失败" 一处 + 每次尝试一处
        Dim DiagCount As Integer = CountOf(Msg, "源")
        Check("max-3-attempts", R IsNot Nothing AndAlso R.Status = "Failed" AndAlso DiagCount = 4,
              Desc(R) & " 诊断条数=" & (DiagCount - 1).ToString())
    End Sub

    ' ---------- 场景 6–7：16 GiB 上限边界 ----------

    ''' <summary>声明长度恰好等于上限应当放行（这里用「目标已存在 + Overwrite=False → Skipped」证明它没被判 TooLarge），
    ''' 多 1 字节必须 TooLarge。</summary>
    Private Sub CaseLimitBoundary()
        Dim Rel = "probe\limit\a.bin", Token = "limit-boundary", Size = 64L
        Dim Seed = Batch(One(Req(BaseUrl & "/ok/" & Token & "/" & Size, Rel, Sha1Hex(Pattern(Size, Token)), Size)),
                         New PluginDownloadOptions())
        Dim First = Find(Seed, Rel)

        Dim ExactOpts As New PluginDownloadOptions With {.Overwrite = False, .TotalLimitBytes = HostLimit}
        Dim ExactReq = Req(BaseUrl & "/ok/" & Token & "/" & Size, Rel, "", HostLimit)
        Dim Exact = Find(Batch(One(ExactReq), ExactOpts), Rel)

        Dim OverOpts As New PluginDownloadOptions With {.Overwrite = False, .TotalLimitBytes = HostLimit}
        Dim OverReq = Req(BaseUrl & "/ok/" & Token & "/" & Size, Rel, "", HostLimit + 1)
        Dim Over = Find(Batch(One(OverReq), OverOpts), Rel)

        Check("limit-boundary",
              First IsNot Nothing AndAlso First.Status = "Ok" AndAlso
              Exact IsNot Nothing AndAlso Exact.Status = "Skipped" AndAlso
              Over IsNot Nothing AndAlso Over.Status = "TooLarge",
              "首下=" & Desc(First) & " 恰好16GiB=" & Desc(Exact) & " +1字节=" & Desc(Over))
    End Sub

    ' ---------- 场景 8–10：断点续传 ----------

    ''' <summary>断线：第一次只发一半就断开，同一次调用里带 Range 续传成功。</summary>
    Private Sub CaseResumeDropOnce()
        Dim Rel = "probe\resume-drop\a.bin", Token = "resume-drop", Size = 4 * 64 * KiB
        Dim Opts As New PluginDownloadOptions With {.Resume = True}
        Dim Files = One(Req(BaseUrl & "/droponce/" & Token & "/" & Size, Rel, Sha1Hex(Pattern(Size, Token)), Size))
        Dim R = Find(Batch(Files, Opts), Rel)
        Check("resume-droponce", R IsNot Nothing AndAlso R.Status = "Ok" AndAlso R.Bytes = Size, Desc(R))
    End Sub

    ''' <summary>服务器忽略 Range 一直回 200：每次都从头重下，因此永远补不齐（Failed，且消息是「只收到」）；
    ''' 同一个临时文件留下来后，换一个正常源再调用一次应当续传成功。</summary>
    Private Sub CaseResumeNoRange()
        Dim Rel = "probe\resume-norange\a.bin", Token = "resume-norange", Size = 4 * 64 * KiB
        Dim Opts As New PluginDownloadOptions With {.Resume = True}
        Dim Bad = Find(Batch(One(Req(BaseUrl & "/drop/" & Token & "/" & Size, Rel, Sha1Hex(Pattern(Size, Token)), Size)), Opts), Rel)
        Dim Good = Find(Batch(One(Req(BaseUrl & "/ok/" & Token & "/" & Size, Rel, Sha1Hex(Pattern(Size, Token)), Size)), Opts), Rel)
        Dim BadOk As Boolean = Bad IsNot Nothing AndAlso Bad.Status = "Failed" AndAlso Bad.Message.Contains("只收到")
        Check("resume-norange-restart",
              BadOk AndAlso Good IsNot Nothing AndAlso Good.Status = "Ok" AndAlso Good.Bytes = Size,
              "忽略Range=" & Desc(Bad) & " 改正常源=" & Desc(Good))
    End Sub

    ''' <summary>206 的 Content-Range 总长与声明不符：丢掉半截文件从头重下，最终成功。</summary>
    Private Sub CaseResumeBadTotal()
        Dim Rel = "probe\resume-badtotal\a.bin", Token = "resume-badtotal", Size = 4 * 64 * KiB
        Dim Opts As New PluginDownloadOptions With {.Resume = True}
        '先用忽略 Range 的源制造 64 KiB 半截临时文件
        Dim Seed = Find(Batch(One(Req(BaseUrl & "/drop/" & Token & "/" & Size, Rel, Sha1Hex(Pattern(Size, Token)), Size)), Opts), Rel)
        Dim R = Find(Batch(One(Req(BaseUrl & "/badrange/" & Token & "/" & Size, Rel, Sha1Hex(Pattern(Size, Token)), Size)), Opts), Rel)
        Check("resume-badtotal-restart",
              Seed IsNot Nothing AndAlso Seed.Status = "Failed" AndAlso R IsNot Nothing AndAlso R.Status = "Ok" AndAlso R.Bytes = Size,
              "造半截=" & Desc(Seed) & " 总长不符后=" & Desc(R))
    End Sub

    ' ---------- 场景 11–12：逐文件取消 ----------

    ''' <summary>取消正在下载的文件：只终止这一条。</summary>
    Private Sub CaseCancelRunning()
        Dim Rel = "probe\cancel-run\a.bin", Token = "cancel-run", Size = 192 * KiB
        Dim Files = One(Req(BaseUrl & "/slowish/" & Token & "/" & Size, Rel, "", Size))
        Dim Opts As New PluginDownloadOptions With {.Resume = True}
        EventResults = Nothing
        EventGate.Reset()
        Dim Handle = HostRef.DownloadFiles(Files, Opts)
        Dim Canceller As New System.Threading.Thread(
            Sub()
                System.Threading.Thread.Sleep(700)
                Handle.CancelFile(Rel)
            End Sub)
        Canceller.IsBackground = True
        Canceller.Start()
        Handle.Wait()
        Dim Ignored As Boolean = EventGate.Wait(3000)
        Dim R = Find(EventResults, Rel)
        Check("cancel-running", R IsNot Nothing AndAlso R.Status = "Canceled", Desc(R))
    End Sub

    ''' <summary>取消还在排队的文件：前一个照常完成，被取消的那条记为 Canceled。</summary>
    Private Sub CaseCancelQueued()
        Dim RelA = "probe\cancel-queue\a.bin", RelB = "probe\cancel-queue\b.bin"
        Dim Files As New List(Of PluginDownloadRequest) From {
            Req(BaseUrl & "/slowish/cancel-queue-a/196608", RelA, "", 192 * KiB),
            Req(BaseUrl & "/ok/cancel-queue-b/1024", RelB, "", 1024)}
        Dim Opts As New PluginDownloadOptions With {.Resume = True}
        EventResults = Nothing
        EventGate.Reset()
        Dim Handle = HostRef.DownloadFiles(Files, Opts)
        Dim Canceller As New System.Threading.Thread(
            Sub()
                System.Threading.Thread.Sleep(500)
                Handle.CancelFile(RelB)
            End Sub)
        Canceller.IsBackground = True
        Canceller.Start()
        Handle.Wait()
        Dim Ignored As Boolean = EventGate.Wait(3000)
        Dim A = Find(EventResults, RelA)
        Dim B = Find(EventResults, RelB)
        Check("cancel-queued", A IsNot Nothing AndAlso A.Status = "Ok" AndAlso B IsNot Nothing AndAlso B.Status = "Canceled",
              "前一个=" & Desc(A) & " 排队取消=" & Desc(B))
    End Sub

    ' ---------- 场景 13–15：超时 / 限速 / 并发 ----------

    ''' <summary>连接建立后服务器不再发数据：读超时必须打断，不能挂死。</summary>
    Private Sub CaseTimeout()
        Dim Rel = "probe\timeout\a.bin"
        Dim Opts As New PluginDownloadOptions With {.Resume = True, .ConnectTimeoutMs = 2000, .ReadTimeoutMs = 2000}
        Dim Files = One(Req(BaseUrl & "/stall/timeout-1", Rel, "", 0))
        Dim Watch As Date = Date.UtcNow
        Dim R = Find(Batch(Files, Opts), Rel)
        Dim Seconds = (Date.UtcNow - Watch).TotalSeconds
        Check("read-timeout", R IsNot Nothing AndAlso R.Status <> "Ok" AndAlso Seconds < 30,
              Desc(R) & " 耗时=" & Seconds.ToString("0.0") & "s")
    End Sub

    ''' <summary>限速：196608 字节按 200000 B/s 不该快过理论值。</summary>
    Private Sub CaseRateLimit()
        Dim Rel = "probe\rate\a.bin", Token = "rate-1", Size = 192 * KiB
        Dim Opts As New PluginDownloadOptions With {.Resume = True, .MaxBytesPerSecond = 200000}
        Dim Files = One(Req(BaseUrl & "/ok/" & Token & "/" & Size, Rel, Sha1Hex(Pattern(Size, Token)), Size))
        Dim Watch As Date = Date.UtcNow
        Dim R = Find(Batch(Files, Opts), Rel)
        Dim Ms = (Date.UtcNow - Watch).TotalMilliseconds
        Dim Floor As Double = Size / 200000.0 * 1000 * 0.8
        Check("rate-limit", R IsNot Nothing AndAlso R.Status = "Ok" AndAlso Ms >= Floor,
              Desc(R) & " 耗时=" & Ms.ToString("0") & "ms 理论下限=" & Floor.ToString("0") & "ms")
    End Sub

    ''' <summary>4 路并发必须明显快于串行。</summary>
    Private Sub CaseParallel()
        Dim Size = 96 * KiB
        Dim Par = ParallelBatch("par", 4, Size, 4)
        Dim Ser = ParallelBatch("ser", 4, Size, 1)
        Check("parallel-4-vs-serial",
              Par.AllOk AndAlso Ser.AllOk AndAlso Par.Ms < Ser.Ms * 0.85,
              "4路=" & Par.Ms.ToString("0") & "ms 串行=" & Ser.Ms.ToString("0") & "ms 文件数=" & Par.Count.ToString())
    End Sub

    Private Class BatchStat
        Public Count As Integer
        Public AllOk As Boolean
        Public Ms As Double
    End Class

    Private Function ParallelBatch(Prefix As String, N As Integer, Size As Long, Parallelism As Integer) As BatchStat
        Dim Files As New List(Of PluginDownloadRequest)
        For I As Integer = 1 To N
            Files.Add(Req(BaseUrl & "/slowish/" & Prefix & "-" & I & "/" & Size, "probe\parallel\" & Prefix & "\" & I & ".bin", "", Size))
        Next
        Dim Opts As New PluginDownloadOptions With {.Resume = True, .MaxParallelDownloads = Parallelism}
        Dim Watch As Date = Date.UtcNow
        Dim Results = Batch(Files, Opts)
        Dim Stat As New BatchStat With {.Count = If(Results Is Nothing, 0, Results.Count), .Ms = (Date.UtcNow - Watch).TotalMilliseconds}
        Stat.AllOk = Results IsNot Nothing AndAlso Results.Count = N AndAlso
            Results.TrueForAll(Function(R) R.Status = "Ok")
        Return Stat
    End Function

    ' ---------- 场景 15–22：自定义请求头与方法（3.10.13） ----------

    ''' <summary>同一鉴权路由：不带头发 403，带批次级 Authorization 头成功。</summary>
    Private Sub CaseHeadersAuth()
        Dim Rel = "probe\headers\auth.bin", Token = "hdr-auth", Size = 4096L
        Dim Url = BaseUrl & "/auth/" & Token & "/" & Size
        Dim Sha = Sha1Hex(Pattern(Size, Token))

        Dim Denied = Find(Batch(One(Req(Url, Rel, Sha, Size)), New PluginDownloadOptions()), Rel)
        Dim Allowed = Find(Batch(One(Req(Url, Rel, Sha, Size)),
                                 New PluginDownloadOptions With {.Headers = Header("Authorization", "Bearer " & Token)}), Rel)
        Check("headers-auth",
              Denied IsNot Nothing AndAlso Denied.Status <> "Ok" AndAlso
              Allowed IsNot Nothing AndAlso Allowed.Status = "Ok" AndAlso Allowed.Bytes = Size,
              "无头=" & Desc(Denied) & " 带头=" & Desc(Allowed))
    End Sub

    ''' <summary>批次级头与逐文件头合并：两条鉴权都满足才成功。</summary>
    Private Sub CaseHeadersMerge()
        Dim Rel = "probe\headers\merge.bin", Token = "hdr-merge", Size = 3072L
        Dim Url = BaseUrl & "/authboth/" & Token & "/" & Size
        Dim Item = Req(Url, Rel, Sha1Hex(Pattern(Size, Token)), Size)
        Item.Headers = Header("Authorization", "Bearer " & Token)
        Dim Opts As New PluginDownloadOptions With {.Headers = Header("X-Probe", Token)}
        Dim R = Find(Batch(One(Item), Opts), Rel)
        Check("headers-batch-merge", R IsNot Nothing AndAlso R.Status = "Ok" AndAlso R.Bytes = Size, Desc(R))
    End Sub

    ''' <summary>框架字段、CR/LF 注入、超量头都在联网前被拒。</summary>
    Private Sub CaseHeadersRejected()
        Dim Token = "hdr-bad", Size = 1024L, Sha = Sha1Hex(Pattern(Size, Token))
        Dim Url = BaseUrl & "/ok/" & Token & "/" & Size

        Dim Range = Req(Url, "probe\headers\range.bin", Sha, Size)
        Range.Headers = Header("Range", "bytes=0-8")
        Dim Blocked = Find(Batch(One(Range), New PluginDownloadOptions()), "probe\headers\range.bin")

        Dim Injection = Req(Url, "probe\headers\crlf.bin", Sha, Size)
        Injection.Headers = Header("X-Trace", "a" & vbCrLf & "X-Evil: 1")
        Dim Injected = Find(Batch(One(Injection), New PluginDownloadOptions()), "probe\headers\crlf.bin")

        Dim Many As New Dictionary(Of String, String)
        For I As Integer = 1 To 25
            Many("X-H" & I) = "v"
        Next
        Dim Flood = Req(Url, "probe\headers\many.bin", Sha, Size)
        Flood.Headers = Many
        Dim Flooded = Find(Batch(One(Flood), New PluginDownloadOptions()), "probe\headers\many.bin")

        Dim Ok = Blocked IsNot Nothing AndAlso Blocked.Status = "Denied" AndAlso Blocked.Message.Contains("请求头")
        Ok = Ok AndAlso Injected IsNot Nothing AndAlso Injected.Status = "Denied" AndAlso Injected.Message.Contains("请求头")
        Ok = Ok AndAlso Flooded IsNot Nothing AndAlso Flooded.Status = "Denied" AndAlso Flooded.Message.Contains("请求头")
        Check("headers-rejected", Ok, "Range=" & Desc(Blocked) & " CRLF=" & Desc(Injected) & " 25头=" & Desc(Flooded))
    End Sub

    ''' <summary>HttpDownloadResult 的三个参数重载：直接带鉴权头下到插件数据目录。</summary>
    Private Sub CaseHeadersDownload()
        Dim Token = "hdr-dl", Size = 8192L
        Dim Target = IO.Path.Combine(HostRef.DataFolder, "headers-download.bin")
        Try
            If IO.File.Exists(Target) Then IO.File.Delete(Target)
        Catch
        End Try
        Dim Opts As New PluginHttpOptions With {.Headers = Header("Authorization", "Bearer " & Token)}
        Dim Result = HostRef.HttpDownloadResult(BaseUrl & "/auth/" & Token & "/" & Size, Target, Opts)
        Dim Length As Long = If(IO.File.Exists(Target), New IO.FileInfo(Target).Length, -1)
        Dim Expected = Pattern(Size, Token)
        Dim Same As Boolean = Length = Size AndAlso Sha1Hex(IO.File.ReadAllBytes(Target)) = Sha1Hex(Expected)
        Check("headers-download", Result = PluginHost.PluginDownloadResult.Ok AndAlso Same,
              "result=" & Result.ToString() & " len=" & Length.ToString())

        Dim Missing = HostRef.HttpDownloadResult(BaseUrl & "/auth/" & Token & "/" & Size,
                                                 IO.Path.Combine(HostRef.DataFolder, "headers-download-denied.bin"),
                                                 New PluginHttpOptions())
        Check("headers-download-denied", Missing = PluginHost.PluginDownloadResult.Failed,
              "无头结果=" & Missing.ToString())
    End Sub

    ''' <summary>换主机跳转时自定义头不跟着走：127.0.0.1 → localhost 的鉴权路由应 403。</summary>
    Private Sub CaseHeaderHostScope()
        Dim Opts As New PluginHttpOptions With {.Headers = Header("Authorization", "Bearer hs")}
        Dim Text As String = Nothing
        Dim Failure As String = Nothing
        Try
            Text = HostRef.HttpGetString(BaseUrl & "/redirectother/hs/1024", Opts)
        Catch ex As Exception
            Failure = ex.GetBaseException().Message
        End Try
        Check("header-host-scope", Text Is Nothing AndAlso Failure IsNot Nothing,
              If(Failure, "竟然成功：" & If(Text, "")))
    End Sub

    ''' <summary>POST 带正文：服务器回显正文长度与 SHA-1。</summary>
    Private Sub CaseHttpPost()
        Dim Token = "post-1"
        Dim Opts As New PluginHttpOptions With {.Method = "POST", .Body = "abc", .ContentType = "text/plain; charset=utf-8"}
        Dim Text = HostRef.HttpGetString(BaseUrl & "/post/" & Token, Opts)
        Dim Want = "sha1=" & Sha1Hex(Encoding.UTF8.GetBytes("abc"))
        Check("http-post-body", Text IsNot Nothing AndAlso Text.Contains(Want) AndAlso Text.Contains("len=3"),
              "响应=" & If(Text, "<空>"))
    End Sub

    ''' <summary>HEAD 只取头部，正文为空且不抛异常。</summary>
    Private Sub CaseHttpHead()
        Dim Text As String = Nothing
        Dim Failure As String = Nothing
        Try
            Text = HostRef.HttpGetString(BaseUrl & "/ok/head-1/4096", New PluginHttpOptions With {.Method = "HEAD"})
        Catch ex As Exception
            Failure = ex.GetBaseException().Message
        End Try
        Check("http-head", Failure Is Nothing AndAlso String.IsNullOrEmpty(Text), If(Failure, "body=" & If(Text, "")))
    End Sub

    ''' <summary>只允许 GET / HEAD / POST，其它方法在联网前抛 ArgumentException。</summary>
    Private Sub CaseHttpMethodReject()
        Dim Name As String = Nothing
        Try
            HostRef.HttpGetString(BaseUrl & "/ok/method-1/1024", New PluginHttpOptions With {.Method = "PUT"})
        Catch ex As Exception
            Name = ex.GetType().Name
        End Try
        Check("http-method-reject", Name = "ArgumentException", "异常=" & If(Name, "<没有异常>"))
    End Sub

    ' ---------- 基础设施 ----------

    ' ---------- 场景 23–26：目标路径基准（Base，3.10.14） ----------

    ''' <summary>Base = DataFolder：相对插件数据目录落盘，落点必须在 Host.DataFolder 里。</summary>
    Private Sub CaseBaseDataFolder()
        Dim Token = "base-data-1", Size = 2048L, Rel = "cache\base-data.bin"
        Dim Item = Req(BaseUrl & "/ok/" & Token & "/" & Size, Rel, Sha1Hex(Pattern(Size, Token)), Size)
        Item.Base = PluginDownloadBase.DataFolder
        Dim R = Find(Batch(One(Item), New PluginDownloadOptions()), Rel)
        Dim Target = IO.Path.Combine(HostRef.DataFolder, "cache\base-data.bin")
        Dim Ok = R IsNot Nothing AndAlso R.Status = "Ok" AndAlso R.Bytes = Size AndAlso IO.File.Exists(Target)
        Check("base-datafolder-ok", Ok, Desc(R) & If(Ok, "", "；落点不存在：" & Target))
    End Sub

    ''' <summary>Base = DataFolder：越出数据目录的路径在计划阶段就被拒，不会联网。</summary>
    Private Sub CaseBaseDataFolderEscape()
        Dim Rel = "..\escaped.bin"
        Dim Item = Req(BaseUrl & "/ok/base-escape-1/1024", Rel, "", 1024)
        Item.Base = PluginDownloadBase.DataFolder
        Dim R = Find(Batch(One(Item), New PluginDownloadOptions()), Rel)
        Dim Ok = R IsNot Nothing AndAlso R.Status = "Denied" AndAlso R.Message IsNot Nothing AndAlso R.Message.Contains("插件数据目录")
        Check("base-datafolder-escape", Ok, Desc(R))
    End Sub

    ''' <summary>Base = Absolute：目标命中 plugin.json 的 files.write 白名单时正常落盘。</summary>
    Private Sub CaseBaseAbsolute()
        Dim Root = Environment.GetEnvironmentVariable("PCL_PROBE_ABS_DIR")
        If String.IsNullOrWhiteSpace(Root) Then
            Check("base-absolute-ok", False, "缺少环境变量 PCL_PROBE_ABS_DIR（由 downloads.e2e.ps1 提供）")
            Return
        End If
        Dim Token = "base-abs-1", Size = 1024L
        Dim Target = IO.Path.Combine(Root, "abs.bin")
        Dim Item = Req(BaseUrl & "/ok/" & Token & "/" & Size, Target, Sha1Hex(Pattern(Size, Token)), Size)
        Item.Base = PluginDownloadBase.Absolute
        Dim R = Find(Batch(One(Item), New PluginDownloadOptions()), Target)
        Dim Ok = R IsNot Nothing AndAlso R.Status = "Ok" AndAlso R.Bytes = Size AndAlso IO.File.Exists(Target)
        Check("base-absolute-ok", Ok, Desc(R) & If(Ok, "", "；落点不存在：" & Target))
    End Sub

    ''' <summary>Base = Absolute：不在 files.write 白名单里的路径必须 Denied，且不产生文件。</summary>
    Private Sub CaseBaseAbsoluteDenied()
        Dim Temp = Environment.GetEnvironmentVariable("TEMP")
        If String.IsNullOrWhiteSpace(Temp) Then
            Check("base-absolute-denied", False, "缺少环境变量 TEMP")
            Return
        End If
        Dim Target = IO.Path.Combine(Temp, "pcl-download-probe-denied\denied.bin")
        Dim Item = Req(BaseUrl & "/ok/base-abs-denied/1024", Target, "", 1024)
        Item.Base = PluginDownloadBase.Absolute
        Dim R = Find(Batch(One(Item), New PluginDownloadOptions()), Target)
        Dim Ok = R IsNot Nothing AndAlso R.Status = "Denied" AndAlso R.Message IsNot Nothing AndAlso R.Message.Contains("未包含该路径")
        Check("base-absolute-denied", Ok, Desc(R) & If(IO.File.Exists(Target), "；不该产生文件：" & Target, ""))
    End Sub

    ''' <summary>识别整合包：可选文件清单必须能被读出来（3.10.15 的 OptionalFiles）。</summary>
    Private Sub CaseModpackInspect()
        Dim Rp = Environment.GetEnvironmentVariable("PCL_PROBE_MODPACK_RP")
        Dim Cf = Environment.GetEnvironmentVariable("PCL_PROBE_MODPACK_CF")
        If String.IsNullOrWhiteSpace(Rp) OrElse String.IsNullOrWhiteSpace(Cf) Then
            Check("modpack-inspect", False, "缺少环境变量 PCL_PROBE_MODPACK_RP / PCL_PROBE_MODPACK_CF（由 downloads.e2e.ps1 提供）")
            Return
        End If

        Dim RpInfo = HostRef.InspectModpack(Rp)
        Dim RpOk As Boolean = RpInfo IsNot Nothing AndAlso RpInfo.Format = "modrinth" AndAlso RpInfo.OptionalCount = 2 AndAlso
            RpInfo.OptionalFiles IsNot Nothing AndAlso RpInfo.OptionalFiles.Count = 2 AndAlso
            RpInfo.OptionalFiles.Any(Function(F) F.Key = "mods/optional-a.jar") AndAlso
            RpInfo.OptionalFiles.Any(Function(F) F.Key = "mods/optional-b.jar") AndAlso
            RpInfo.OptionalFiles.Any(Function(F) F.Name = "optional-a.jar" AndAlso F.Target = "mods/optional-a.jar")
        Dim RpDetail As String = If(RpInfo Is Nothing, "识别失败（Nothing）",
            RpInfo.Format & " count=" & RpInfo.OptionalCount.ToString() & " keys=" & JoinOptional(RpInfo))

        Dim CfInfo = HostRef.InspectModpack(Cf)
        Dim CfOk As Boolean = CfInfo IsNot Nothing AndAlso CfInfo.Format = "curseforge" AndAlso CfInfo.OptionalCount = 2 AndAlso
            CfInfo.OptionalFiles IsNot Nothing AndAlso CfInfo.OptionalFiles.Count = 2 AndAlso
            CfInfo.OptionalFiles.Any(Function(F) F.Key = "222") AndAlso CfInfo.OptionalFiles.Any(Function(F) F.Key = "333") AndAlso
            CfInfo.OptionalFiles.Any(Function(F) F.Name = "项目 2 / 文件 222")
        Dim CfDetail As String = If(CfInfo Is Nothing, "识别失败（Nothing）",
            CfInfo.Format & " count=" & CfInfo.OptionalCount.ToString() & " keys=" & JoinOptional(CfInfo))

        Check("modpack-inspect", RpOk AndAlso CfOk, "modrinth[" & RpDetail & "] curseforge[" & CfDetail & "]")
    End Sub

    ''' <summary>3.11：Quilt 整合包应当被识别成 quilt 加载器，并带出 MC 与加载器版本。</summary>
    Private Sub CaseModpackQuilt()
        Dim Path = Environment.GetEnvironmentVariable("PCL_PROBE_MODPACK_QUILT")
        If String.IsNullOrWhiteSpace(Path) Then
            Check("modpack-quilt", False, "缺少环境变量 PCL_PROBE_MODPACK_QUILT（由 downloads.e2e.ps1 提供）")
            Return
        End If
        Dim Info = HostRef.InspectModpack(Path)
        Dim Detail As String = If(Info Is Nothing, "识别失败（Nothing）",
            "loader=" & If(Info.Loader, "<null>") & " version=" & If(Info.LoaderVersion, "<null>") & " mc=" & If(Info.MinecraftVersion, "<null>"))
        Check("modpack-quilt", Info IsNot Nothing AndAlso Info.Loader = "quilt" AndAlso Info.LoaderVersion = "0.26.4" AndAlso Info.MinecraftVersion = "1.20.1", Detail)
    End Sub

    ''' <summary>3.11：整合包可以直接给 http(s) 地址——第一次下载进 modpack-cache，第二次复用不再下载。</summary>
    Private Sub CaseModpackRemote()
        Dim Rp = Environment.GetEnvironmentVariable("PCL_PROBE_MODPACK_RP")
        If String.IsNullOrWhiteSpace(Rp) Then
            Check("remote-modpack", False, "缺少环境变量 PCL_PROBE_MODPACK_RP（由 downloads.e2e.ps1 提供）")
            Return
        End If
        Dim Url = BaseUrl & "/pack/r1"
        Dim First = HostRef.InspectModpack(Url)
        Dim CacheDir = IO.Path.Combine(HostRef.DataFolder, "modpack-cache")
        Dim CacheFiles = If(IO.Directory.Exists(CacheDir), IO.Directory.GetFiles(CacheDir), New String() {})
        Dim SizeOk As Boolean = CacheFiles.Length = 1 AndAlso New IO.FileInfo(CacheFiles(0)).Length = New IO.FileInfo(Rp).Length
        Dim Stamp As DateTime = If(SizeOk, IO.File.GetLastWriteTimeUtc(CacheFiles(0)), DateTime.MinValue)
        System.Threading.Thread.Sleep(1100)
        Dim Second = HostRef.InspectModpack(Url)
        Dim CountAfter As Integer = If(IO.Directory.Exists(CacheDir), IO.Directory.GetFiles(CacheDir).Length, 0)
        Dim Reused As Boolean = SizeOk AndAlso CountAfter = 1 AndAlso IO.File.GetLastWriteTimeUtc(CacheFiles(0)) = Stamp
        Dim FirstOk As Boolean = First IsNot Nothing AndAlso First.Format = "modrinth" AndAlso First.OptionalCount = 2
        Dim SecondOk As Boolean = Second IsNot Nothing AndAlso Second.OptionalCount = 2
        Dim Detail As String = "首次=" & If(First Is Nothing, "Nothing", First.Format & "/" & First.OptionalCount.ToString()) &
            " 再次=" & If(Second Is Nothing, "Nothing", Second.OptionalCount.ToString()) &
            " 缓存文件=" & CacheFiles.Length.ToString() &
            If(SizeOk, "（大小匹配）", "（大小不符）") & If(Reused, " 复用=是", " 复用=否")
        Check("remote-modpack", FirstOk AndAlso SecondOk AndAlso Reused, Detail)
    End Sub

    ''' <summary>3.11：任务句柄的完成回调——只投一次、带 PluginModpackResult、晚订阅也能补收。</summary>
    Private Sub CaseTaskCallback()
        Dim Rp = Environment.GetEnvironmentVariable("PCL_PROBE_MODPACK_RP")
        If String.IsNullOrWhiteSpace(Rp) Then
            Check("task-callback", False, "缺少环境变量 PCL_PROBE_MODPACK_RP（由 downloads.e2e.ps1 提供）")
            Return
        End If
        Dim Url = BaseUrl & "/pack/cb1"
        Dim Hits As New List(Of String)
        Dim Gate As New Object()
        Dim Handle = HostRef.InstallModpack(Url, New PluginModpackOptions With {.InstanceName = "探针回调测试"})
        AddHandler Handle.Completed, Sub(R)
                                         Dim MR = TryCast(R, PluginModpackResult)
                                         SyncLock Gate
                                             Hits.Add(If(MR Is Nothing, "null", "ok=" & MR.Success.ToString() & " msg=" & If(MR.Message, "")))
                                         End SyncLock
                                     End Sub
        Dim Threw As Boolean = False
        Try
            Handle.Wait()
        Catch
            Threw = True
        End Try
        System.Threading.Thread.Sleep(500)
        Dim CountNow As Integer = 0
        SyncLock Gate
            CountNow = Hits.Count
        End SyncLock
        Dim Result = TryCast(Handle.Result, PluginModpackResult)
        Dim Detail As String = "完成=" & Handle.IsCompleted.ToString() & " 回调=" & CountNow.ToString() &
            " 等待抛出=" & Threw.ToString() &
            " 结果=" & If(Result Is Nothing, "null", "success=" & Result.Success.ToString() & " msg=" & Result.Message)
        Check("task-callback", Result IsNot Nothing AndAlso Handle.IsCompleted AndAlso CountNow = 1 AndAlso Threw, Detail)
    End Sub

    ''' <summary>3.11：TargetInstance 指向不存在的实例时必须在下载前就拒绝，并给出看得懂的原因。</summary>
    Private Sub CaseTargetInstance()
        Dim Message As String = ""
        Try
            HostRef.InstallModpack(BaseUrl & "/pack/ti1", New PluginModpackOptions With {.TargetInstance = "不存在的实例-probe"})
        Catch ex As ArgumentException
            Message = ex.GetBaseException().Message
        Catch ex As Exception
            Message = "异常类型不对：" & ex.GetType().Name
        End Try
        Check("modpack-target", Message.Contains("实例不存在"), "message=" & If(Message = "", "(没有抛异常)", Message))
    End Sub

    ' ---------- API v12 共享辅助 ----------

    Private Shared Function HeaderText(Headers As Dictionary(Of String, String), Key As String) As String
        If Headers Is Nothing Then Return Nothing
        For Each Pair As KeyValuePair(Of String, String) In Headers
            If String.Equals(Pair.Key, Key, StringComparison.OrdinalIgnoreCase) Then Return Pair.Value
        Next
        Return Nothing
    End Function

    Private Shared Function WaitUntil(Condition As Func(Of Boolean), TimeoutMs As Integer) As Boolean
        Dim Deadline As DateTime = DateTime.UtcNow.AddMilliseconds(TimeoutMs)
        While True
            Try
                If Condition() Then Return True
            Catch
            End Try
            If DateTime.UtcNow >= Deadline Then Return False
            System.Threading.Thread.Sleep(25)
        End While
    End Function

    Private Shared Function SameSequence(Left As List(Of String), Right As List(Of String)) As Boolean
        If Left Is Nothing OrElse Right Is Nothing Then Return False
        If Left.Count <> Right.Count Then Return False
        For I As Integer = 0 To Left.Count - 1
            If Not String.Equals(Left(I), Right(I), StringComparison.Ordinal) Then Return False
        Next
        Return True
    End Function

    ' ---------- API v12：http-response ----------

    ''' <summary>API v12：Host.HttpRequest（http-response）。</summary>
    Private Sub CaseHttpResponse()
        Dim Fails As New List(Of String)()
        Dim Token As String = "resp-" & Guid.NewGuid().ToString("N").Substring(0, 8)
        Dim TextUrl As String = BaseUrl & "/v12/text/" & Token & "/64"

        ' 1）200：状态码、原因、最终地址、响应头、正文与 Text
        Try
            Dim R = HostRef.HttpRequest(TextUrl)
            If R.StatusCode <> 200 Then Fails.Add("1 StatusCode=" & R.StatusCode.ToString())
            If String.IsNullOrEmpty(R.StatusDescription) Then Fails.Add("1 StatusDescription 为空")
            If Not String.Equals(R.ResponseUrl, TextUrl, StringComparison.OrdinalIgnoreCase) Then Fails.Add("1 ResponseUrl=" & R.ResponseUrl)
            Dim CT As String = HeaderText(R.Headers, "Content-Type")
            If CT Is Nothing OrElse CT.IndexOf("text/plain", StringComparison.OrdinalIgnoreCase) < 0 Then Fails.Add("1 Content-Type=" & If(CT, "<无>"))
            Dim CL As String = HeaderText(R.Headers, "Content-Length")
            If CL <> "64" Then Fails.Add("1 Content-Length=" & If(CL, "<无>"))
            Dim BodyLen As Integer = If(R.Body Is Nothing, -1, R.Body.Length)
            If BodyLen <> 64 Then Fails.Add("1 Body.Length=" & BodyLen.ToString())
            Dim Expect As String = Encoding.UTF8.GetString(Pattern(64, Token))
            Dim GotText As String = If(R.Text, "")
            If Not String.Equals(GotText, Expect, StringComparison.Ordinal) Then Fails.Add("1 Text 不符 len=" & GotText.Length.ToString())
        Catch ex As Exception
            Fails.Add("1 异常 " & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' 2）POST 自定义方法与请求体
        Try
            Dim Opt As New PluginHttpOptions With {
                .Method = "POST",
                .Body = "probe=1",
                .Headers = Header("X-Probe", "yes")
            }
            Dim R = HostRef.HttpRequest(BaseUrl & "/v12/echo/" & Token, Opt)
            If R.StatusCode <> 200 Then Fails.Add("2 StatusCode=" & R.StatusCode.ToString())
            Dim Seen As String = If(R.Text, "")
            Dim Need As String() = {"token=" & Token, "method=POST", "xprobe=yes", "body=probe=1"}
            For Each Part As String In Need
                If Seen.IndexOf(Part, StringComparison.Ordinal) < 0 Then Fails.Add("2 Text 缺少 " & Part & "（" & Seen & "）")
            Next
        Catch ex As Exception
            Fails.Add("2 异常 " & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' 3）404 返回响应对象而非异常
        Try
            Dim R = HostRef.HttpRequest(BaseUrl & "/v12/status/404")
            If R.StatusCode <> 404 Then Fails.Add("3 StatusCode=" & R.StatusCode.ToString())
            If R.Body Is Nothing Then Fails.Add("3 Body 为 Nothing")
            If String.IsNullOrEmpty(R.ResponseUrl) Then Fails.Add("3 ResponseUrl 为空")
            If R.Text Is Nothing OrElse R.Text.IndexOf("status-404", StringComparison.Ordinal) < 0 Then Fails.Add("3 Text=" & If(R.Text, "<Nothing>"))
        Catch ex As Exception
            Fails.Add("3 抛出了异常 " & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' 4）同主机重定向：自定义头保留
        Try
            Dim R = HostRef.HttpRequest(BaseUrl & "/v12/redir-same/" & Token, New PluginHttpOptions With {.Headers = Header("X-Probe", "yes")})
            If R.StatusCode <> 200 Then Fails.Add("4 StatusCode=" & R.StatusCode.ToString())
            Dim ExpectUrl As String = BaseUrl & "/v12/echo/" & Token
            If Not String.Equals(R.ResponseUrl, ExpectUrl, StringComparison.OrdinalIgnoreCase) Then Fails.Add("4 ResponseUrl=" & R.ResponseUrl)
            If R.Text Is Nothing OrElse R.Text.IndexOf("xprobe=yes;", StringComparison.Ordinal) < 0 Then Fails.Add("4 Text=" & If(R.Text, "<Nothing>"))
        Catch ex As Exception
            Fails.Add("4 异常 " & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' 5）跨主机重定向：自定义头必须去掉
        Try
            Dim R = HostRef.HttpRequest(BaseUrl & "/v12/redir-other/" & Token, New PluginHttpOptions With {.Headers = Header("X-Probe", "yes")})
            If R.StatusCode <> 200 Then Fails.Add("5 StatusCode=" & R.StatusCode.ToString())
            Dim ExpectUrl As String = "http://localhost:18760/v12/echo/" & Token
            If Not String.Equals(R.ResponseUrl, ExpectUrl, StringComparison.OrdinalIgnoreCase) Then Fails.Add("5 ResponseUrl=" & R.ResponseUrl)
            Dim Seen As String = If(R.Text, "")
            If Seen.IndexOf("xprobe=;", StringComparison.Ordinal) < 0 Then Fails.Add("5 未去掉 X-Probe：" & Seen)
            If Seen.IndexOf("xprobe=yes", StringComparison.Ordinal) >= 0 Then Fails.Add("5 仍带了 X-Probe：" & Seen)
        Catch ex As Exception
            Fails.Add("5 异常 " & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' 6）重定向次数超限
        Try
            HostRef.HttpRequest(BaseUrl & "/v12/loop/" & Token)
            Fails.Add("6 未抛出异常")
        Catch ex As IO.IOException
            If ex.Message.IndexOf("重定向次数过多", StringComparison.Ordinal) < 0 Then Fails.Add("6 消息=" & ex.Message)
        Catch ex As Exception
            Fails.Add("6 异常类型=" & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' 7）响应体超限
        Try
            HostRef.HttpRequest(BaseUrl & "/v12/bigbody/8388609")
            Fails.Add("7 未抛出异常")
        Catch ex As IO.IOException
            If ex.Message.IndexOf("响应超过 8 MB 上限", StringComparison.Ordinal) < 0 Then Fails.Add("7 消息=" & ex.Message)
        Catch ex As Exception
            Fails.Add("7 异常类型=" & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' 8）HEAD：body 为空
        Try
            Dim R = HostRef.HttpRequest(TextUrl, New PluginHttpOptions With {.Method = "HEAD"})
            If R.StatusCode <> 200 Then Fails.Add("8 StatusCode=" & R.StatusCode.ToString())
            Dim HeadLen As Integer = If(R.Body Is Nothing, -1, R.Body.Length)
            If HeadLen <> 0 Then Fails.Add("8 Body.Length=" & HeadLen.ToString())
            If Not String.IsNullOrEmpty(R.Text) Then Fails.Add("8 Text 非空：" & R.Text)
        Catch ex As Exception
            Fails.Add("8 异常 " & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' 9）HttpGetString 兼容：固定 token（种子 8）时 32 字节 Pattern 末字节为 0xC9（2 字节 UTF-8 前导字节），
        '    末尾不完整的序列必须按 UTF-8 解码成替换符，而不是被 .NET Framework 的 StreamReader 在流结束时悄悄吞掉
        Try
            Const EdgeToken As String = "resp-803b4fba"
            Dim S As String = HostRef.HttpGetString(BaseUrl & "/v12/text/" & EdgeToken & "/32")
            Dim Expect As String = Encoding.UTF8.GetString(Pattern(32, EdgeToken))
            If Not String.Equals(If(S, ""), Expect, StringComparison.Ordinal) Then Fails.Add("9 HttpGetString 不符 len=" & If(S, "").Length.ToString())
        Catch ex As Exception
            Fails.Add("9 异常 " & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' 10）白名单外主机仍被拒绝
        Try
            HostRef.HttpRequest("http://127.0.0.2:18760/v12/text/" & Token & "/4")
            Fails.Add("10 未抛出异常")
        Catch ex As UnauthorizedAccessException
            ' 符合预期
        Catch ex As Exception
            Fails.Add("10 异常类型=" & ex.GetType().Name & "：" & ex.Message)
        End Try

        If Fails.Count = 0 Then
            Check("http-response", True, "10 项全部通过（200/POST/404/重定向/上限/HEAD/HttpGetString/白名单）")
        Else
            Check("http-response", False, "失败 " & Fails.Count.ToString() & " 项：" & String.Join("；", Fails.ToArray()))
        End If
    End Sub

    ' ---------- API v12：download-observe ----------

    ''' <summary>API v12：Host.Downloads 任务观察与取消（download-observe）。</summary>
    Private Sub CaseDownloadObserve()
        Dim Fails As New List(Of String)()
        Dim Token As String = "obs-" & Guid.NewGuid().ToString("N").Substring(0, 8)
        Const ExpectedTitle As String = "插件下载：1 个文件"

        ' 进度事件从最开头就订阅，才能捕获取消任务的 Canceled 事件
        Dim ProgressLock As New Object()
        Dim ProgressEvents As New List(Of String())()
        Dim HProgress As Action(Of String, String, Long, Long, String) = Sub(TaskId As String, TaskName As String, Bytes As Long, Total As Long, StateText As String)
            SyncLock ProgressLock
                ProgressEvents.Add(New String() {If(TaskId, ""), If(TaskName, ""), Bytes.ToString(), Total.ToString(), If(StateText, "")})
            End SyncLock
        End Sub
        Try
            HostRef.Events.[On]("下载进度", HProgress)
        Catch ex As Exception
            Fails.Add("订阅下载进度失败 " & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' A）任务表基础
        Try
            If HostRef.Downloads Is Nothing Then
                Fails.Add("A Downloads 为 Nothing")
            Else
                If HostRef.Downloads.List() Is Nothing Then Fails.Add("A List() 为 Nothing")
                If HostRef.Downloads.[Get]("not-exist-id-xyz") IsNot Nothing Then Fails.Add("A 不存在的 Id 应返回 Nothing")
                If HostRef.Downloads.Cancel("not-exist-id-xyz") Then Fails.Add("A 取消不存在的任务应返回 False")
                If HostRef.Downloads.Cancel("") Then Fails.Add("A 取消空 Id 应返回 False")
            End If
        Catch ex As Exception
            Fails.Add("A 异常 " & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' B）顺序下载写入插件数据目录：任务记录、终态、快照隔离
        Dim TaskIdB As String = ""
        Dim BeforeIdsB As New HashSet(Of String)()
        Try
            Dim ListB0 = HostRef.Downloads.List()
            If ListB0 IsNot Nothing Then
                For Each EntryB0 In ListB0
                    BeforeIdsB.Add(EntryB0.Id)
                Next
            End If
            Dim Bytes256 As Byte() = Pattern(256, Token)
            Dim RelB As String = "download-observe/" & Token & ".bin"
            Dim ItemB As PluginDownloadRequest = Req(BaseUrl & "/v12/bytes/" & Token & "/256", RelB, Sha1Hex(Bytes256), 256)
            ItemB.Base = PluginDownloadBase.DataFolder
            Dim OptB As New PluginDownloadOptions With {.Headers = Header("X-Obs", "1")}
            Dim ResB As List(Of PluginDownloadItemResult) = Batch(One(ItemB), OptB)
            Dim GotB As PluginDownloadItemResult = Find(ResB, RelB)
            If GotB Is Nothing Then
                Fails.Add("B 未返回结果（" & If(ResB Is Nothing, "Nothing", ResB.Count.ToString() & " 条") & "）")
            ElseIf GotB.Status <> "Ok" Then
                Fails.Add("B 结果=" & Desc(GotB))
            End If
            Dim RecB As PluginDownloadTaskInfo = Nothing
            Dim FoundB As Boolean = WaitUntil(Function()
                Dim Items = HostRef.Downloads.List()
                If Items Is Nothing Then Return False
                For Each Entry In Items
                    If Not BeforeIdsB.Contains(Entry.Id) AndAlso Entry.Source = PluginDownloadSource.Plugin AndAlso Entry.PluginId = "download-probe" AndAlso String.Equals(Entry.Name, ExpectedTitle, StringComparison.Ordinal) AndAlso Entry.State = PluginDownloadState.Completed Then
                        RecB = Entry
                        Return True
                    End If
                Next
                Return False
            End Function, 5000)
            If Not FoundB OrElse RecB Is Nothing Then
                Fails.Add("B 任务表里没有 Completed 的插件记录")
            Else
                TaskIdB = RecB.Id
                If Not RecB.Id.StartsWith("dl-", StringComparison.Ordinal) Then Fails.Add("B Id 不以 dl- 开头：" & RecB.Id)
                If RecB.Source <> PluginDownloadSource.Plugin Then Fails.Add("B Source=" & RecB.Source.ToString())
                If RecB.PluginId <> "download-probe" Then Fails.Add("B PluginId=" & RecB.PluginId)
                If Not String.Equals(RecB.Name, ExpectedTitle, StringComparison.Ordinal) Then Fails.Add("B Name=" & RecB.Name)
                If RecB.State <> PluginDownloadState.Completed Then Fails.Add("B State=" & RecB.State.ToString())
                If RecB.BytesReceived <> 256 Then Fails.Add("B BytesReceived=" & RecB.BytesReceived.ToString())
                If RecB.TotalBytes < 256 Then Fails.Add("B TotalBytes=" & RecB.TotalBytes.ToString())
                If RecB.StartTime.Kind <> DateTimeKind.Utc Then Fails.Add("B StartTime.Kind=" & RecB.StartTime.Kind.ToString())
                If RecB.FinishTime.Kind <> DateTimeKind.Utc Then Fails.Add("B FinishTime.Kind=" & RecB.FinishTime.Kind.ToString())
                If RecB.FinishTime = DateTime.MinValue Then Fails.Add("B FinishTime 未设置")
                If RecB.FinishTime < RecB.StartTime Then Fails.Add("B FinishTime < StartTime")
                If Not String.IsNullOrEmpty(RecB.Error) Then Fails.Add("B Error=" & RecB.Error)
                ' 快照隔离
                Dim SnapshotB As PluginDownloadTaskInfo = HostRef.Downloads.[Get](RecB.Id)
                If SnapshotB Is Nothing Then
                    Fails.Add("B Get(Id) 为 Nothing")
                Else
                    SnapshotB.State = PluginDownloadState.Failed
                    Dim FreshB As PluginDownloadTaskInfo = HostRef.Downloads.[Get](RecB.Id)
                    If FreshB IsNot Nothing AndAlso FreshB.State <> PluginDownloadState.Completed Then Fails.Add("B 快照未隔离：" & FreshB.State.ToString())
                End If
                ' 任务表里不应出现同名 Launcher 记录
                Dim ListB = HostRef.Downloads.List()
                If ListB IsNot Nothing Then
                    For Each EntryB In ListB
                        If EntryB.Source = PluginDownloadSource.Launcher AndAlso String.Equals(EntryB.Name, ExpectedTitle, StringComparison.Ordinal) Then Fails.Add("B 出现了同名 Launcher 记录：" & EntryB.Id)
                    Next
                End If
                If HostRef.Downloads.Cancel(RecB.Id) Then Fails.Add("B 对已完成任务 Cancel 应返回 False")
            End If
        Catch ex As Exception
            Fails.Add("B 异常 " & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' C）大文件限速下载中途取消
        Dim CanceledId As String = ""
        Try
            Dim TokenC As String = Token & "-c1"
            Dim ItemC As PluginDownloadRequest = Req(BaseUrl & "/v12/bytes/" & TokenC & "/65536", "download-observe/" & TokenC & ".bin", "", 65536)
            Dim BeforeIdsC As New HashSet(Of String)()
            Dim ListC0 = HostRef.Downloads.List()
            If ListC0 IsNot Nothing Then
                For Each EntryC0 In ListC0
                    BeforeIdsC.Add(EntryC0.Id)
                Next
            End If
            Dim HandleC = HostRef.DownloadFiles(One(ItemC), New PluginDownloadOptions With {.MaxBytesPerSecond = 4096})
            Dim RunningC As PluginDownloadTaskInfo = Nothing
            Dim SawRunning As Boolean = WaitUntil(Function()
                Dim Items = HostRef.Downloads.List()
                If Items Is Nothing Then Return False
                For Each Entry In Items
                    If Not BeforeIdsC.Contains(Entry.Id) AndAlso Entry.Source = PluginDownloadSource.Plugin AndAlso Entry.PluginId = "download-probe" AndAlso Entry.State = PluginDownloadState.Running Then
                        RunningC = Entry
                        Return True
                    End If
                Next
                Return False
            End Function, 5000)
            If Not SawRunning OrElse RunningC Is Nothing Then
                Fails.Add("C 未观察到 Running 的插件任务")
            Else
                Dim SawBytesC As Boolean = WaitUntil(Function()
                    Dim SnapCWait = HostRef.Downloads.[Get](RunningC.Id)
                    Return SnapCWait IsNot Nothing AndAlso SnapCWait.State = PluginDownloadState.Running AndAlso SnapCWait.BytesReceived > 0
                End Function, 12000)
                If Not SawBytesC Then
                    Dim SnapCState = HostRef.Downloads.[Get](RunningC.Id)
                    If SnapCState Is Nothing OrElse SnapCState.State <> PluginDownloadState.Running Then
                        Fails.Add("C 未观察到仍在运行的限速任务")
                    End If
                End If
                CanceledId = RunningC.Id
                Dim Canceled As Boolean = HostRef.Downloads.Cancel(RunningC.Id)
                If Not Canceled Then
                    System.Threading.Thread.Sleep(100)
                    Canceled = HostRef.Downloads.Cancel(RunningC.Id)
                End If
                If Not Canceled Then Fails.Add("C Cancel 返回 False")
                Dim DoneC As Boolean = WaitUntil(Function()
                    Dim Snap = HostRef.Downloads.[Get](RunningC.Id)
                    Return Snap IsNot Nothing AndAlso Snap.State = PluginDownloadState.Canceled
                End Function, 8000)
                If Not DoneC Then
                    Dim SnapC = HostRef.Downloads.[Get](RunningC.Id)
                    Fails.Add("C 未进入 Canceled：" & If(SnapC Is Nothing, "Nothing", SnapC.State.ToString()))
                Else
                    Dim SnapC = HostRef.Downloads.[Get](RunningC.Id)
                    If SnapC.Error <> "已取消" Then Fails.Add("C Error=" & SnapC.Error)
                    If SnapC.FinishTime = DateTime.MinValue Then Fails.Add("C FinishTime 未设置")
                    If HostRef.Downloads.Cancel(RunningC.Id) Then Fails.Add("C 二次 Cancel 应返回 False")
                End If
            End If
            Try
                HandleC.Wait()
            Catch ex As Exception
                Fails.Add("C Handle.Wait 抛出：" & ex.GetType().Name & "：" & ex.Message)
            End Try
        Catch ex As Exception
            Fails.Add("C 异常 " & ex.GetType().Name & "：" & ex.Message)
        End Try

        ' D）+ E）：旧签名与扩展签名处理器
        Dim OldStartedTarget As String = ""
        Dim OldFinishedSuccess As Boolean = False
        Dim OldFinishedCalled As Boolean = False
        Dim ExtStarted As New List(Of String())()
        Dim ExtFinished As New List(Of Object())()
        Dim ExtLock As New Object()
        Dim HOld1 As Action(Of String) = Sub(Target As String)
            SyncLock ExtLock
                OldStartedTarget = If(Target, "")
            End SyncLock
        End Sub
        Dim HOld2 As Action(Of String, Boolean) = Sub(Target As String, Success As Boolean)
            SyncLock ExtLock
                OldFinishedSuccess = Success
                OldFinishedCalled = True
            End SyncLock
        End Sub
        Dim HExt1 As Action(Of String, String, String, String) = Sub(Target As String, TaskId As String, Source As String, TaskName As String)
            SyncLock ExtLock
                ExtStarted.Add(New String() {If(Target, ""), If(TaskId, ""), If(Source, ""), If(TaskName, "")})
            End SyncLock
        End Sub
        Dim HExt2 As Action(Of String, Boolean, String, String, String, Long, Long, String) = Sub(Target As String, Success As Boolean, TaskId As String, Source As String, TaskName As String, Bytes As Long, Total As Long, ErrText As String)
            SyncLock ExtLock
                ExtFinished.Add(New Object() {If(Target, ""), Success, If(TaskId, ""), If(Source, ""), If(TaskName, ""), Bytes, Total, If(ErrText, "")})
            End SyncLock
        End Sub
        Try
            HostRef.Events.[On]("下载开始", HOld1)
            HostRef.Events.[On]("下载完成", HOld2)
            HostRef.Events.[On]("下载开始", HExt1)
            HostRef.Events.[On]("下载完成", HExt2)

            ' D）旧路径（RunLegacyDownloads）事件载荷
            Try
                Dim Bytes128 As Byte() = Pattern(128, Token)
                Dim RelD As String = "download-observe/" & Token & "-legacy.bin"
                Dim ResD As List(Of PluginDownloadItemResult) = Batch(One(Req(BaseUrl & "/v12/bytes/" & Token & "/128", RelD, Sha1Hex(Bytes128), 128)), Nothing)
                Dim GotD As PluginDownloadItemResult = Find(ResD, RelD)
                If GotD Is Nothing OrElse GotD.Status <> "Ok" Then Fails.Add("D 结果=" & Desc(GotD))
                Dim SeenD As Boolean = WaitUntil(Function()
                    SyncLock ExtLock
                        Return OldFinishedCalled AndAlso ExtFinished.Count > 0
                    End SyncLock
                End Function, 5000)
                If Not SeenD Then Fails.Add("D 事件未收齐")
                Dim StartedExtD As String() = Nothing
                Dim FinishedExtD As Object() = Nothing
                SyncLock ExtLock
                    If OldStartedTarget <> ExpectedTitle Then Fails.Add("D 旧开始 Target=" & OldStartedTarget)
                    If Not OldFinishedCalled OrElse Not OldFinishedSuccess Then Fails.Add("D 旧完成 Success=" & OldFinishedSuccess.ToString() & " called=" & OldFinishedCalled.ToString())
                    For Each Rec In ExtStarted
                        If Rec(2) = "plugin" AndAlso Rec(3) = ExpectedTitle Then StartedExtD = Rec
                    Next
                    For Each Rec In ExtFinished
                        If CStr(Rec(3)) = "plugin" AndAlso CStr(Rec(4)) = ExpectedTitle Then FinishedExtD = Rec
                    Next
                End SyncLock
                If StartedExtD Is Nothing Then
                    Fails.Add("D 未收到扩展下载开始（plugin/" & ExpectedTitle & "）")
                Else
                    If Not StartedExtD(1).StartsWith("dl-", StringComparison.Ordinal) Then Fails.Add("D 扩展开始 TaskId=" & StartedExtD(1))
                    Dim RecStartedD = HostRef.Downloads.[Get](StartedExtD(1))
                    If RecStartedD Is Nothing Then Fails.Add("D 扩展开始 TaskId 查不到任务：" & StartedExtD(1))
                    If StartedExtD(0) <> ExpectedTitle Then Fails.Add("D 扩展开始 Target=" & StartedExtD(0))
                    If StartedExtD(2) <> "plugin" Then Fails.Add("D 扩展开始 Source=" & StartedExtD(2))
                    If StartedExtD(3) <> ExpectedTitle Then Fails.Add("D 扩展开始 Name=" & StartedExtD(3))
                End If
                If FinishedExtD Is Nothing Then
                    Fails.Add("D 未收到扩展下载完成（plugin/" & ExpectedTitle & "）")
                Else
                    If StartedExtD IsNot Nothing AndAlso CStr(FinishedExtD(2)) <> StartedExtD(1) Then Fails.Add("D 完成 TaskId 不一致：" & CStr(FinishedExtD(2)) & " vs " & StartedExtD(1))
                    If CStr(FinishedExtD(0)) <> ExpectedTitle Then Fails.Add("D 完成 Target=" & CStr(FinishedExtD(0)))
                    If CBool(FinishedExtD(1)) <> True Then Fails.Add("D 完成 Success=" & CBool(FinishedExtD(1)).ToString())
                    If CStr(FinishedExtD(3)) <> "plugin" Then Fails.Add("D 完成 Source=" & CStr(FinishedExtD(3)))
                    If CStr(FinishedExtD(4)) <> ExpectedTitle Then Fails.Add("D 完成 Name=" & CStr(FinishedExtD(4)))
                    If CLng(FinishedExtD(5)) < 128 Then Fails.Add("D 完成 Bytes=" & CLng(FinishedExtD(5)).ToString())
                    If CLng(FinishedExtD(6)) < 128 Then Fails.Add("D 完成 Total=" & CLng(FinishedExtD(6)).ToString())
                    If CStr(FinishedExtD(7)) <> "" Then Fails.Add("D 完成 Error=" & CStr(FinishedExtD(7)))
                End If
                If StartedExtD IsNot Nothing Then
                    Dim FinalD = HostRef.Downloads.[Get](StartedExtD(1))
                    If FinalD Is Nothing OrElse FinalD.State <> PluginDownloadState.Completed Then Fails.Add("D 最终任务状态=" & If(FinalD Is Nothing, "Nothing", FinalD.State.ToString()))
                End If
            Catch ex As Exception
                Fails.Add("D 异常 " & ex.GetType().Name & "：" & ex.Message)
            End Try

            ' E）内建来源（launcher-N）
            Try
                Dim BuiltName As String = "下载测试：内建-" & Token
                ModPlugin.RaiseDownloadStarted(BuiltName)
                Dim RecE As PluginDownloadTaskInfo = Nothing
                Dim FoundE As Boolean = WaitUntil(Function()
                    Dim Items = HostRef.Downloads.List()
                    If Items Is Nothing Then Return False
                    For Each Entry In Items
                        If Entry.Source = PluginDownloadSource.Launcher AndAlso String.Equals(Entry.Name, BuiltName, StringComparison.Ordinal) Then
                            RecE = Entry
                            Return True
                        End If
                    Next
                    Return False
                End Function, 3000)
                If Not FoundE OrElse RecE Is Nothing Then
                    Fails.Add("E 未找到内建下载记录：" & BuiltName)
                Else
                    If Not RecE.Id.StartsWith("launcher-", StringComparison.Ordinal) Then Fails.Add("E Id=" & RecE.Id)
                    If RecE.State <> PluginDownloadState.Running Then Fails.Add("E State=" & RecE.State.ToString())
                    If RecE.TotalBytes <> -1 Then Fails.Add("E TotalBytes=" & RecE.TotalBytes.ToString())
                    If RecE.BytesReceived <> 0 Then Fails.Add("E BytesReceived=" & RecE.BytesReceived.ToString())
                    If RecE.PluginId <> "" Then Fails.Add("E PluginId=" & RecE.PluginId)
                    If RecE.StartTime.Kind <> DateTimeKind.Utc Then Fails.Add("E StartTime.Kind=" & RecE.StartTime.Kind.ToString())
                    If HostRef.Downloads.Cancel(RecE.Id) Then Fails.Add("E 内建任务 Cancel 应返回 False")
                    ModPlugin.RaiseDownloadFinished(BuiltName, True)
                    Dim AfterE = HostRef.Downloads.[Get](RecE.Id)
                    If AfterE Is Nothing OrElse AfterE.State <> PluginDownloadState.Completed Then Fails.Add("E 完成后状态=" & If(AfterE Is Nothing, "Nothing", AfterE.State.ToString()))
                    If AfterE IsNot Nothing AndAlso AfterE.FinishTime = DateTime.MinValue Then Fails.Add("E 完成 FinishTime 未设置")
                    If AfterE IsNot Nothing AndAlso AfterE.Error <> "" Then Fails.Add("E 完成 Error=" & AfterE.Error)
                    Dim FailName As String = "下载测试：失败-" & Token
                    ModPlugin.RaiseDownloadStarted(FailName)
                    Dim FailRec As PluginDownloadTaskInfo = Nothing
                    WaitUntil(Function()
                        Dim Items = HostRef.Downloads.List()
                        If Items Is Nothing Then Return False
                        For Each Entry In Items
                            If Entry.Source = PluginDownloadSource.Launcher AndAlso String.Equals(Entry.Name, FailName, StringComparison.Ordinal) Then
                                FailRec = Entry
                                Return True
                            End If
                        Next
                        Return False
                    End Function, 3000)
                    ModPlugin.RaiseDownloadFinished(FailName, False)
                    If FailRec Is Nothing Then
                        Fails.Add("E 未找到失败分支记录")
                    Else
                        Dim AfterFail = HostRef.Downloads.[Get](FailRec.Id)
                        If AfterFail Is Nothing OrElse AfterFail.State <> PluginDownloadState.Failed Then Fails.Add("E 失败状态=" & If(AfterFail Is Nothing, "Nothing", AfterFail.State.ToString()))
                        If AfterFail IsNot Nothing AndAlso AfterFail.Error = "" Then Fails.Add("E 失败 Error 为空")
                        Dim ExtLauncher As Object() = Nothing
                        Dim SeenLauncherExt As Boolean = WaitUntil(Function()
                            SyncLock ExtLock
                                For Each Rec In ExtFinished
                                    If CStr(Rec(3)) = "launcher" AndAlso CStr(Rec(4)) = FailName Then Return True
                                Next
                                Return False
                            End SyncLock
                        End Function, 3000)
                        If Not SeenLauncherExt Then
                            Fails.Add("E 未收到 launcher 来源的扩展下载完成")
                        Else
                            SyncLock ExtLock
                                For Each Rec In ExtFinished
                                    If CStr(Rec(3)) = "launcher" AndAlso CStr(Rec(4)) = FailName Then ExtLauncher = Rec
                                Next
                            End SyncLock
                            If ExtLauncher Is Nothing Then
                                Fails.Add("E 扩展完成记录丢失")
                            Else
                                If CStr(ExtLauncher(2)) <> FailRec.Id Then Fails.Add("E 扩展 TaskId=" & CStr(ExtLauncher(2)))
                                If CLng(ExtLauncher(5)) <> 0 Then Fails.Add("E 扩展 Bytes=" & CLng(ExtLauncher(5)).ToString())
                                If CLng(ExtLauncher(6)) <> -1 Then Fails.Add("E 扩展 Total=" & CLng(ExtLauncher(6)).ToString())
                                If CBool(ExtLauncher(1)) <> False Then Fails.Add("E 扩展失败 Success=True")
                            End If
                        End If
                    End If
                End If
            Catch ex As Exception
                Fails.Add("E 异常 " & ex.GetType().Name & "：" & ex.Message)
            End Try
        Finally
            HostRef.Events.Off("下载开始", HOld1)
            HostRef.Events.Off("下载完成", HOld2)
            HostRef.Events.Off("下载开始", HExt1)
            HostRef.Events.Off("下载完成", HExt2)
        End Try

        ' F）下载进度事件
        Try
            Dim BeforeIdsF As New HashSet(Of String)()
            Dim ListF0 = HostRef.Downloads.List()
            If ListF0 IsNot Nothing Then
                For Each EntryF0 In ListF0
                    BeforeIdsF.Add(EntryF0.Id)
                Next
            End If
            Dim TokenF As String = Token & "-p"
            Dim BytesF As Byte() = Pattern(256, TokenF)
            Dim FStart As DateTime = DateTime.UtcNow
            Dim ResF As List(Of PluginDownloadItemResult) = Batch(One(Req(BaseUrl & "/v12/bytes/" & TokenF & "/256", "download-observe/" & TokenF & ".bin", Sha1Hex(BytesF), 256)), New PluginDownloadOptions With {.Headers = Header("X-Obs-Prog", "1")})
            Dim NewTaskF As PluginDownloadTaskInfo = Nothing
            Dim FoundF As Boolean = WaitUntil(Function()
                Dim Items = HostRef.Downloads.List()
                If Items Is Nothing Then Return False
                For Each Entry In Items
                    If Not BeforeIdsF.Contains(Entry.Id) AndAlso Entry.Source = PluginDownloadSource.Plugin Then
                        NewTaskF = Entry
                        Return True
                    End If
                Next
                Return False
            End Function, 3000)
            Dim ElapsedF As Integer = CInt((DateTime.UtcNow - FStart).TotalMilliseconds)
            If Not FoundF OrElse NewTaskF Is Nothing Then
                Fails.Add("F 未找到新任务记录")
            Else
                Dim GotCompletedF As Boolean = WaitUntil(Function()
                    SyncLock ProgressLock
                        For Each Rec In ProgressEvents
                            If Rec(0) = NewTaskF.Id AndAlso Rec(4) = "Completed" Then Return True
                        Next
                    End SyncLock
                    Return False
                End Function, 3000)
                If Not GotCompletedF Then
                    Fails.Add("F 未收到 Completed 进度事件（任务 " & NewTaskF.Id & "）")
                Else
                    Dim HasOkF As Boolean = False
                    Dim RunningCountF As Integer = 0
                    SyncLock ProgressLock
                        For Each Rec In ProgressEvents
                            If Rec(0) = NewTaskF.Id Then
                                If Rec(4) = "Running" Then RunningCountF += 1
                                If Rec(4) = "Completed" AndAlso Rec(2) = "256" AndAlso CLng(Rec(3)) >= 256 AndAlso Rec(1) = ExpectedTitle Then HasOkF = True
                            End If
                        Next
                    End SyncLock
                    If Not HasOkF Then Fails.Add("F Completed 进度事件字段不符")
                    If RunningCountF > ElapsedF \ 500 + 3 Then Fails.Add("F Running 进度事件过多：count=" & RunningCountF.ToString() & " elapsedMs=" & ElapsedF.ToString())
                End If
            End If
            If CanceledId <> "" Then
                Dim HasCancelF As Boolean = False
                WaitUntil(Function()
                    SyncLock ProgressLock
                        For Each Rec In ProgressEvents
                            If Rec(0) = CanceledId AndAlso Rec(4) = "Canceled" Then Return True
                        Next
                    End SyncLock
                    Return False
                End Function, 2000)
                SyncLock ProgressLock
                    For Each Rec In ProgressEvents
                        If Rec(0) = CanceledId AndAlso Rec(4) = "Canceled" Then HasCancelF = True
                    Next
                End SyncLock
                If Not HasCancelF Then Fails.Add("F 取消任务没有 Canceled 进度事件")
            End If
        Catch ex As Exception
            Fails.Add("F 异常 " & ex.GetType().Name & "：" & ex.Message)
        Finally
            HostRef.Events.Off("下载进度", HProgress)
        End Try

        If Fails.Count = 0 Then
            Check("download-observe", True, "A-F 全部通过（任务表/顺序下载/取消/旧事件载荷/内建来源/进度事件）")
        Else
            Check("download-observe", False, "失败 " & Fails.Count.ToString() & " 项：" & String.Join("；", Fails.ToArray()))
        End If
    End Sub

    ' ---------- API v12：event-order ----------

    ''' <summary>API v12：事件顺序、线程、FIFO 与优先级（event-order）。</summary>
    Private Sub CaseEventOrder()
        Dim Fails As New List(Of String)()
        Dim Token As String = "ord-" & Guid.NewGuid().ToString("N").Substring(0, 8)

        ' 1）后台单线程分发
        Dim EnvGate As New System.Threading.ManualResetEventSlim(False)
        Dim EnvLock As New Object()
        Dim EnvThreadName As String = ""
        Dim EnvThreadBg As Boolean = False
        Dim EnvThreadId As Integer = -1
        Dim HEnv1 As PluginEventHandler = Sub(Env As PluginEventEnvelope)
            SyncLock EnvLock
                EnvThreadName = System.Threading.Thread.CurrentThread.Name
                EnvThreadBg = System.Threading.Thread.CurrentThread.IsBackground
                EnvThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId
            End SyncLock
            EnvGate.Set()
        End Sub
        Try
            HostRef.Events.OnEnvelope("下载开始", HEnv1)
            Dim TriggerThread As Integer = System.Threading.Thread.CurrentThread.ManagedThreadId
            ModPlugin.RaiseDownloadStarted("下载测试：顺序-" & Token & "-1")
            ModPlugin.RaiseDownloadFinished("下载测试：顺序-" & Token & "-1", True)
            Dim Arrived As Boolean = EnvGate.Wait(5000)
            If Not Arrived Then
                Fails.Add("1 未收到下载开始事件")
            Else
                If EnvThreadName <> "PCL-PluginEvents" Then Fails.Add("1 线程名=" & If(EnvThreadName, "<无>"))
                If Not EnvThreadBg Then Fails.Add("1 分发线程不是后台线程")
                If EnvThreadId = TriggerThread Then Fails.Add("1 分发线程与触发线程相同")
            End If
        Catch ex As Exception
            Fails.Add("1 异常 " & ex.GetType().Name & "：" & ex.Message)
        Finally
            HostRef.Events.Off("下载开始", HEnv1)
        End Try

        ' 2）EventId 严格递增、TimeUtc 为 UTC 且接近当前
        Dim Stamps As New List(Of PluginEventEnvelope)()
        Dim StampsLock As New Object()
        Dim HStamp As PluginEventHandler = Sub(Env As PluginEventEnvelope)
            SyncLock StampsLock
                Stamps.Add(Env)
            End SyncLock
        End Sub
        Try
            HostRef.Events.OnEnvelope("下载开始", HStamp)
            HostRef.Events.OnEnvelope("下载完成", HStamp)
            For I As Integer = 0 To 4
                Dim Target2 As String = "下载测试：顺序2-" & I.ToString() & "-" & Token
                ModPlugin.RaiseDownloadStarted(Target2)
                ModPlugin.RaiseDownloadFinished(Target2, True)
            Next
            Dim GotTen As Boolean = WaitUntil(Function()
                SyncLock StampsLock
                    Return Stamps.Count >= 10
                End SyncLock
            End Function, 5000)
            If Not GotTen Then
                Fails.Add("2 未收齐 10 个事件：收到 " & Stamps.Count.ToString())
            Else
                SyncLock StampsLock
                    Dim PrevId As Long = 0
                    Dim PrevTime As DateTime = DateTime.MinValue
                    For Each Env2 As PluginEventEnvelope In Stamps
                        If Env2.EventId <= PrevId Then Fails.Add("2 EventId 非严格递增：" & Env2.EventId.ToString())
                        PrevId = Env2.EventId
                        If Env2.TimeUtc.Kind <> DateTimeKind.Utc Then Fails.Add("2 TimeUtc.Kind=" & Env2.TimeUtc.Kind.ToString())
                        If Math.Abs((DateTime.UtcNow - Env2.TimeUtc).TotalSeconds) >= 60 Then Fails.Add("2 TimeUtc 偏差过大：" & Env2.TimeUtc.ToString("o"))
                        If Env2.TimeUtc < PrevTime Then Fails.Add("2 TimeUtc 递减")
                        PrevTime = Env2.TimeUtc
                    Next
                End SyncLock
            End If
        Catch ex As Exception
            Fails.Add("2 异常 " & ex.GetType().Name & "：" & ex.Message)
        Finally
            HostRef.Events.Off("下载开始", HStamp)
            HostRef.Events.Off("下载完成", HStamp)
        End Try

        ' 3）同线程 FIFO：连续触发 5 组开始/完成
        Dim SeqLock As New Object()
        Dim SeqEnv As New List(Of String)()
        Dim SeqOld As New List(Of String)()
        Dim HSeqEnv As PluginEventHandler = Sub(Env As PluginEventEnvelope)
            If Env.Args Is Nothing OrElse Env.Args.Length = 0 Then Return
            Dim Target As String = TryCast(Env.Args(0), String)
            If Target Is Nothing OrElse Not Target.StartsWith("下载测试：顺序3-", StringComparison.Ordinal) Then Return
            Dim Kind As String = If(Env.EventName = "下载开始", "S", "F")
            SyncLock SeqLock
                SeqEnv.Add(Kind & "|" & Target)
            End SyncLock
        End Sub
        Dim HSeqOn As Action(Of String) = Sub(Target As String)
            If Target Is Nothing OrElse Not Target.StartsWith("下载测试：顺序3-", StringComparison.Ordinal) Then Return
            SyncLock SeqLock
                SeqOld.Add("S|" & Target)
            End SyncLock
        End Sub
        Dim HSeqFin As Action(Of String, Boolean) = Sub(Target As String, Success As Boolean)
            If Target Is Nothing OrElse Not Target.StartsWith("下载测试：顺序3-", StringComparison.Ordinal) Then Return
            SyncLock SeqLock
                SeqOld.Add("F|" & Target)
            End SyncLock
        End Sub
        Try
            HostRef.Events.OnEnvelope("下载开始", HSeqEnv)
            HostRef.Events.OnEnvelope("下载完成", HSeqEnv)
            HostRef.Events.[On]("下载开始", HSeqOn)
            HostRef.Events.[On]("下载完成", HSeqFin)
            Dim Names3 As New List(Of String)()
            For I As Integer = 0 To 4
                Dim Target3 As String = "下载测试：顺序3-" & I.ToString() & "-" & Token
                Names3.Add(Target3)
                ModPlugin.RaiseDownloadStarted(Target3)
                ModPlugin.RaiseDownloadFinished(Target3, True)
            Next
            Dim Want3 As New List(Of String)()
            For Each Target3B As String In Names3
                Want3.Add("S|" & Target3B)
                Want3.Add("F|" & Target3B)
            Next
            Dim Complete3 As Boolean = WaitUntil(Function()
                SyncLock SeqLock
                    Return SeqEnv.Count >= 10 AndAlso SeqOld.Count >= 10
                End SyncLock
            End Function, 5000)
            If Not Complete3 Then Fails.Add("3 事件未收齐：env=" & SeqEnv.Count.ToString() & " old=" & SeqOld.Count.ToString())
            SyncLock SeqLock
                If Not SameSequence(SeqEnv, Want3) Then Fails.Add("3 OnEnvelope 顺序=" & String.Join(",", SeqEnv.ToArray()))
                If Not SameSequence(SeqOld, Want3) Then Fails.Add("3 旧处理器顺序=" & String.Join(",", SeqOld.ToArray()))
            End SyncLock
            Dim List3 = HostRef.Downloads.List()
            Dim LauncherIds As New List(Of Long)()
            For Each Target3C As String In Names3
                Dim Rec3 As PluginDownloadTaskInfo = Nothing
                For Each Entry3 In List3
                    If Entry3.Source = PluginDownloadSource.Launcher AndAlso String.Equals(Entry3.Name, Target3C, StringComparison.Ordinal) Then Rec3 = Entry3
                Next
                If Rec3 Is Nothing Then
                    Fails.Add("3 任务表缺记录 " & Target3C)
                Else
                    If Rec3.State <> PluginDownloadState.Completed Then Fails.Add("3 任务状态=" & Rec3.State.ToString())
                    Dim Num As Long = 0
                    If Not Long.TryParse(Rec3.Id.Substring("launcher-".Length), Num) Then
                        Fails.Add("3 Id 解析失败：" & Rec3.Id)
                    Else
                        LauncherIds.Add(Num)
                    End If
                End If
            Next
            For I As Integer = 1 To LauncherIds.Count - 1
                If LauncherIds(I) <= LauncherIds(I - 1) Then Fails.Add("3 launcher Id 未递增")
            Next
        Catch ex As Exception
            Fails.Add("3 异常 " & ex.GetType().Name & "：" & ex.Message)
        Finally
            HostRef.Events.Off("下载开始", HSeqEnv)
            HostRef.Events.Off("下载完成", HSeqEnv)
            HostRef.Events.Off("下载开始", HSeqOn)
            HostRef.Events.Off("下载完成", HSeqFin)
        End Try

        ' 4）参数圆环：1 参/4 参/2 参/8 参/OnEnvelope 混合
        Dim MixLock As New Object()
        Dim MixOldStart As String = ""
        Dim MixOldStart2 As String = ""
        Dim MixOldFinOk As Boolean = False
        Dim MixOldFinCalled As Boolean = False
        Dim MixExtStartEnv As PluginEventEnvelope = Nothing
        Dim MixExtFin As Object() = Nothing
        Dim MixExtFinEnv As PluginEventEnvelope = Nothing
        Dim MixedTarget As String = "下载测试：混合-" & Token
        Dim HMixS1 As Action(Of String) = Sub(Target As String)
            SyncLock MixLock
                MixOldStart = If(Target, "")
            End SyncLock
        End Sub
        Dim HMixS4 As Action(Of String, String, String, String) = Sub(Target As String, TaskId As String, Source As String, TaskName As String)
            SyncLock MixLock
                MixOldStart2 = If(Target, "") & "|" & If(TaskId, "") & "|" & If(Source, "") & "|" & If(TaskName, "")
            End SyncLock
        End Sub
        Dim HMixF2 As Action(Of String, Boolean) = Sub(Target As String, Success As Boolean)
            SyncLock MixLock
                MixOldFinOk = Success
                MixOldFinCalled = True
            End SyncLock
        End Sub
        Dim HMixF8 As Action(Of String, Boolean, String, String, String, Long, Long, String) = Sub(Target As String, Success As Boolean, TaskId As String, Source As String, TaskName As String, Bytes As Long, Total As Long, ErrText As String)
            SyncLock MixLock
                MixExtFin = New Object() {If(Target, ""), Success, If(TaskId, ""), If(Source, ""), If(TaskName, ""), Bytes, Total, If(ErrText, "")}
            End SyncLock
        End Sub
        Dim HMixEnv As PluginEventHandler = Sub(Env As PluginEventEnvelope)
            If Env.Args Is Nothing OrElse Env.Args.Length = 0 Then Return
            Dim Target As String = TryCast(Env.Args(0), String)
            If Not String.Equals(Target, MixedTarget, StringComparison.Ordinal) Then Return
            SyncLock MixLock
                If Env.EventName = "下载开始" Then
                    MixExtStartEnv = Env
                ElseIf Env.EventName = "下载完成" Then
                    MixExtFinEnv = Env
                End If
            End SyncLock
        End Sub
        Try
            HostRef.Events.[On]("下载开始", HMixS1)
            HostRef.Events.[On]("下载开始", HMixS4)
            HostRef.Events.[On]("下载完成", HMixF2)
            HostRef.Events.[On]("下载完成", HMixF8)
            HostRef.Events.OnEnvelope("下载开始", HMixEnv)
            HostRef.Events.OnEnvelope("下载完成", HMixEnv)
            ModPlugin.RaiseDownloadStarted(MixedTarget)
            ModPlugin.RaiseDownloadFinished(MixedTarget, True)
            Dim OkMix As Boolean = WaitUntil(Function()
                SyncLock MixLock
                    Return MixOldStart <> "" AndAlso MixOldStart2 <> "" AndAlso MixOldFinCalled AndAlso MixExtFin IsNot Nothing AndAlso MixExtStartEnv IsNot Nothing AndAlso MixExtFinEnv IsNot Nothing
                End SyncLock
            End Function, 5000)
            If Not OkMix Then Fails.Add("4 未收齐处理器回调")
            SyncLock MixLock
                If MixOldStart <> MixedTarget Then Fails.Add("4 1 参 Target=" & MixOldStart)
                If Not MixOldFinCalled OrElse Not MixOldFinOk Then Fails.Add("4 2 参完成=" & MixOldFinCalled.ToString() & "/" & MixOldFinOk.ToString())
                If MixExtStartEnv Is Nothing Then
                    Fails.Add("4 未收到 OnEnvelope 下载开始")
                Else
                    Dim ArgsS = MixExtStartEnv.Args
                    If ArgsS Is Nothing OrElse ArgsS.Length < 4 Then
                        Fails.Add("4 开始 Args.Length=" & If(ArgsS Is Nothing, -1, ArgsS.Length).ToString())
                    Else
                        If CStr(ArgsS(0)) <> MixedTarget Then Fails.Add("4 开始 Args(0)=" & CStr(ArgsS(0)))
                        If CStr(ArgsS(2)) <> "launcher" Then Fails.Add("4 开始 Source=" & CStr(ArgsS(2)))
                        If CStr(ArgsS(3)) <> MixedTarget Then Fails.Add("4 开始 Name=" & CStr(ArgsS(3)))
                        Dim Parts4() As String = MixOldStart2.Split("|"c)
                        If Parts4.Length >= 4 Then
                            If Parts4(1) <> CStr(ArgsS(1)) Then Fails.Add("4 4 参 TaskId=" & Parts4(1) & " 与信封 TaskId=" & CStr(ArgsS(1)))
                            If Parts4(2) <> "launcher" Then Fails.Add("4 4 参 Source=" & Parts4(2))
                            If Parts4(3) <> MixedTarget Then Fails.Add("4 4 参 Name=" & Parts4(3))
                        End If
                        If MixExtFin IsNot Nothing AndAlso CStr(ArgsS(1)) <> CStr(MixExtFin(2)) Then Fails.Add("4 开始/完成 TaskId 不一致")
                    End If
                End If
                If MixExtFin IsNot Nothing Then
                    If CStr(MixExtFin(0)) <> MixedTarget Then Fails.Add("4 8 参 Target=" & CStr(MixExtFin(0)))
                    If CStr(MixExtFin(3)) <> "launcher" Then Fails.Add("4 8 参 Source=" & CStr(MixExtFin(3)))
                    If CStr(MixExtFin(4)) <> MixedTarget Then Fails.Add("4 8 参 Name=" & CStr(MixExtFin(4)))
                End If
                If MixExtFinEnv IsNot Nothing Then
                    Dim ArgsF = MixExtFinEnv.Args
                    If ArgsF Is Nothing OrElse ArgsF.Length < 8 Then
                        Fails.Add("4 完成 Args.Length=" & If(ArgsF Is Nothing, -1, ArgsF.Length).ToString())
                    Else
                        If CBool(ArgsF(1)) <> True Then Fails.Add("4 完成 Args(1) 不是 True")
                        If CStr(ArgsF(3)) <> "launcher" Then Fails.Add("4 完成 Source=" & CStr(ArgsF(3)))
                        If CStr(ArgsF(4)) <> MixedTarget Then Fails.Add("4 完成 Name=" & CStr(ArgsF(4)))
                        If MixExtFin IsNot Nothing AndAlso CStr(ArgsF(2)) <> CStr(MixExtFin(2)) Then Fails.Add("4 完成信封 TaskId 与 8 参不一致")
                    End If
                End If
            End SyncLock
        Catch ex As Exception
            Fails.Add("4 异常 " & ex.GetType().Name & "：" & ex.Message)
        Finally
            HostRef.Events.Off("下载开始", HMixS1)
            HostRef.Events.Off("下载开始", HMixS4)
            HostRef.Events.Off("下载完成", HMixF2)
            HostRef.Events.Off("下载完成", HMixF8)
            HostRef.Events.Off("下载开始", HMixEnv)
            HostRef.Events.Off("下载完成", HMixEnv)
        End Try

        ' 5）优先级、OnlyOnce 与 Off
        Dim OrderLock As New Object()
        Dim Order As New List(Of String)()
        Dim OnceCount As Integer = 0
        Dim OffCount As Integer = 0
        Dim HA As PluginEventHandler = Sub(Env As PluginEventEnvelope)
            SyncLock OrderLock
                Order.Add("A")
            End SyncLock
        End Sub
        Dim HB As PluginEventHandler = Sub(Env As PluginEventEnvelope)
            SyncLock OrderLock
                Order.Add("B")
            End SyncLock
        End Sub
        Dim HOnce As PluginEventHandler = Sub(Env As PluginEventEnvelope)
            OnceCount += 1
        End Sub
        Dim HOff As PluginEventHandler = Sub(Env As PluginEventEnvelope)
            OffCount += 1
        End Sub
        Try
            HostRef.Events.OnEnvelope("下载开始", HA, Priority:=10)
            HostRef.Events.OnEnvelope("下载开始", HB, Priority:=0)
            HostRef.Events.OnEnvelope("下载开始", HOnce, OnlyOnce:=True)
            HostRef.Events.OnEnvelope("下载开始", HOff)
            HostRef.Events.Off("下载开始", HOff)
            ModPlugin.RaiseDownloadStarted("下载测试：顺序5a-" & Token)
            ModPlugin.RaiseDownloadFinished("下载测试：顺序5a-" & Token, True)
            WaitUntil(Function()
                SyncLock OrderLock
                    Return Order.Count >= 2
                End SyncLock
            End Function, 3000)
            SyncLock OrderLock
                If Order.Count <> 2 OrElse Order(0) <> "A" OrElse Order(1) <> "B" Then Fails.Add("5 优先级顺序=" & String.Join(",", Order.ToArray()))
            End SyncLock
            Dim BeforeOnce As Integer = OnceCount
            ModPlugin.RaiseDownloadStarted("下载测试：顺序5b-" & Token)
            ModPlugin.RaiseDownloadFinished("下载测试：顺序5b-" & Token, True)
            WaitUntil(Function()
                SyncLock OrderLock
                    Return Order.Count >= 4
                End SyncLock
            End Function, 3000)
            If OnceCount <> BeforeOnce Then Fails.Add("5 OnlyOnce 收到两次")
            If OffCount <> 0 Then Fails.Add("5 Off 之后仍收到：" & OffCount.ToString())
            SyncLock OrderLock
                If Order.Count >= 4 Then
                    If Order(2) <> "A" OrElse Order(3) <> "B" Then Fails.Add("5 第二次顺序=" & Order(2) & "," & Order(3))
                Else
                    Fails.Add("5 第二次触发 A/B 未收到")
                End If
            End SyncLock
        Catch ex As Exception
            Fails.Add("5 异常 " & ex.GetType().Name & "：" & ex.Message)
        Finally
            HostRef.Events.Off("下载开始", HA)
            HostRef.Events.Off("下载开始", HB)
            HostRef.Events.Off("下载开始", HOnce)
            HostRef.Events.Off("下载开始", HOff)
        End Try

        ' 5b）OnlyOnce 在捕获快照时原子认领：连续发布与并发同步 Emit 都只执行一次
        Dim OnceRapidCount As Integer = 0
        Dim HRapidOnce As PluginEventHandler = Sub(Env As PluginEventEnvelope)
            System.Threading.Interlocked.Increment(OnceRapidCount)
        End Sub
        Dim HSyncOnce As PluginEventHandler = Sub(Env As PluginEventEnvelope)
            System.Threading.Interlocked.Increment(OnceRapidCount)
        End Sub
        Try
            HostRef.Events.OnEnvelope("下载开始", HRapidOnce, OnlyOnce:=True)
            ModPlugin.RaiseDownloadStarted("下载测试：顺序5c-" & Token)
            ModPlugin.RaiseDownloadStarted("下载测试：顺序5c-" & Token)
            ModPlugin.RaiseDownloadFinished("下载测试：顺序5c-" & Token, True)
            ModPlugin.RaiseDownloadFinished("下载测试：顺序5c-" & Token, True)
            System.Threading.Thread.Sleep(400)
            If OnceRapidCount <> 1 Then Fails.Add("5b 连续发布 OnlyOnce 执行次数=" & OnceRapidCount.ToString())

            OnceRapidCount = 0
            HostRef.Events.OnEnvelope("插件测试并发", HSyncOnce, OnlyOnce:=True)
            Dim EmitWorkers(3) As System.Threading.Thread
            For i = 0 To 3
                EmitWorkers(i) = New System.Threading.Thread(Sub() HostRef.Events.Emit("插件测试并发", i))
                EmitWorkers(i).IsBackground = True
                EmitWorkers(i).Start()
            Next
            For i = 0 To 3
                EmitWorkers(i).Join(3000)
            Next
            If OnceRapidCount <> 1 Then Fails.Add("5b 并发同步 Emit OnlyOnce 执行次数=" & OnceRapidCount.ToString())
        Catch ex As Exception
            Fails.Add("5b 异常 " & ex.GetType().Name & "：" & ex.Message)
        Finally
            HostRef.Events.Off("下载开始", HRapidOnce)
            HostRef.Events.Off("插件测试并发", HSyncOnce)
        End Try
        ' 6）插件自有事件：Emit 同步返回、On/OnEnvelope 均收到
        Dim SyncLock6 As New Object()
        Dim SyncCount As Integer = 0
        Dim SyncThreadId As Integer = -1
        Dim SyncEnvelope As PluginEventEnvelope = Nothing
        Dim HSyncOn As Action(Of Boolean) = Sub(IsDark As Boolean)
            SyncLock SyncLock6
                SyncCount += 1
                SyncThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId
            End SyncLock
        End Sub
        Dim HSyncEnv As PluginEventHandler = Sub(Env As PluginEventEnvelope)
            SyncLock SyncLock6
                SyncEnvelope = Env
            End SyncLock
        End Sub
        Try
            Dim PrevMaxId As Long = 0
            SyncLock StampsLock
                For Each Env6 In Stamps
                    If Env6.EventId > PrevMaxId Then PrevMaxId = Env6.EventId
                Next
            End SyncLock
            Dim Before As Integer = HostRef.Events.SubscriberCount("主题切换")
            HostRef.Events.[On]("主题切换", HSyncOn)
            Dim N1 As Integer = HostRef.Events.Emit("主题切换", True)
            If N1 <> Before + 1 Then Fails.Add("6 Emit 返回=" & N1.ToString() & "，期望 " & (Before + 1).ToString())
            SyncLock SyncLock6
                If SyncCount <> 1 Then Fails.Add("6 On 处理器执行次数=" & SyncCount.ToString())
                If SyncThreadId <> System.Threading.Thread.CurrentThread.ManagedThreadId Then Fails.Add("6 On 处理器不在调用线程")
            End SyncLock
            HostRef.Events.OnEnvelope("主题切换", HSyncEnv)
            Dim N2 As Integer = HostRef.Events.Emit("主题切换", False)
            If N2 <> Before + 2 Then Fails.Add("6 第二次 Emit 返回=" & N2.ToString() & "，期望 " & (Before + 2).ToString())
            SyncLock SyncLock6
                If SyncCount <> 2 Then Fails.Add("6 On 处理器第二次执行次数=" & SyncCount.ToString())
                If SyncEnvelope Is Nothing Then
                    Fails.Add("6 OnEnvelope 未在 Emit 返回前收到")
                Else
                    If SyncEnvelope.EventId <= PrevMaxId Then Fails.Add("6 自有事件 EventId 未递增：" & SyncEnvelope.EventId.ToString())
                    If SyncEnvelope.TimeUtc.Kind <> DateTimeKind.Utc Then Fails.Add("6 自有事件 TimeUtc.Kind=" & SyncEnvelope.TimeUtc.Kind.ToString())
                    If SyncEnvelope.EventName <> "主题切换" Then Fails.Add("6 EventName=" & SyncEnvelope.EventName)
                End If
            End SyncLock
        Catch ex As Exception
            Fails.Add("6 异常 " & ex.GetType().Name & "：" & ex.Message)
        Finally
            HostRef.Events.Off("主题切换", HSyncOn)
            HostRef.Events.Off("主题切换", HSyncEnv)
        End Try

        If Fails.Count = 0 Then
            Check("event-order", True, "6 项全部通过（后台线程/EventId/Utc/FIFO/参数混合/优先级/同步 Emit）")
        Else
            Check("event-order", False, "失败 " & Fails.Count.ToString() & " 项：" & String.Join("；", Fails.ToArray()))
        End If
    End Sub

    Private Shared Function JoinOptional(Info As PluginModpackInfo) As String
        If Info?.OptionalFiles Is Nothing Then Return ""
        Dim Keys As New List(Of String)
        For Each Item In Info.OptionalFiles
            If Item IsNot Nothing Then Keys.Add(Item.Key)
        Next
        Return String.Join(",", Keys)
    End Function

    Private Function Batch(Files As List(Of PluginDownloadRequest), Opts As PluginDownloadOptions) As List(Of PluginDownloadItemResult)
        EventResults = Nothing
        EventGate.Reset()
        Dim Handle = HostRef.DownloadFiles(Files, Opts)
        Handle.Wait()
        Dim Ignored As Boolean = EventGate.Wait(3000)
        Return EventResults
    End Function

    Private Shared Function Req(Url As String, RelPath As String, Sha As String, Size As Long) As PluginDownloadRequest
        Return New PluginDownloadRequest With {.Url = Url, .RelativePath = RelPath, .Sha1 = If(Sha, ""), .Size = Size}
    End Function

    Private Shared Function One(Item As PluginDownloadRequest) As List(Of PluginDownloadRequest)
        Return New List(Of PluginDownloadRequest) From {Item}
    End Function

    Private Shared Function Header(Name As String, Value As String) As Dictionary(Of String, String)
        Return New Dictionary(Of String, String) From {{Name, Value}}
    End Function

    Private Shared Function Find(Results As List(Of PluginDownloadItemResult), RelPath As String) As PluginDownloadItemResult
        If Results Is Nothing Then Return Nothing
        For Each Item In Results
            If Item IsNot Nothing AndAlso String.Equals(Item.RelativePath, RelPath, StringComparison.OrdinalIgnoreCase) Then Return Item
        Next
        Return Nothing
    End Function

    Private Shared Function Desc(Item As PluginDownloadItemResult) As String
        If Item Is Nothing Then Return "<无结果>"
        Return Item.Status & "(" & Item.Bytes.ToString() & "B)" & If(String.IsNullOrEmpty(Item.Message), "", "：" & Item.Message)
    End Function

    Private Shared Function CountOf(Text As String, Needle As String) As Integer
        If Text Is Nothing OrElse Needle Is Nothing OrElse Needle.Length = 0 Then Return 0
        Dim Count As Integer = 0, Index As Integer = 0
        While True
            Index = Text.IndexOf(Needle, Index, StringComparison.Ordinal)
            If Index < 0 Then Exit While
            Count += 1
            Index += Needle.Length
        End While
        Return Count
    End Function

    ' ---------- 内容公式：必须与 download-server.ps1 的 ProbeServer 完全一致 ----------

    ''' <summary>FNV-1a(32) 的最低字节，作为内容种子。</summary>
    Private Shared Function SeedOf(Token As String) As Integer
        Dim Hash As ULong = 2166136261UL
        For Each Ch As Char In If(Token, "")
            Hash = Hash Xor CULng(AscW(Ch) And &HFF)
            Hash = (Hash * 16777619UL) And &HFFFFFFFFUL
        Next
        Return CInt(Hash And &HFFUL)
    End Function

    ''' <summary>byte[i] = (i*31 + seed) &amp; 0xFF。</summary>
    Private Shared Function Pattern(Size As Long, Token As String) As Byte()
        If Size <= 0 Then Return New Byte() {}
        Dim Buffer(CInt(Size) - 1) As Byte
        Dim Seed As Integer = SeedOf(Token)
        For I As Long = 0 To Size - 1
            Buffer(CInt(I)) = CByte((I * 31 + Seed) And &HFFL)
        Next
        Return Buffer
    End Function

    Private Shared Function Sha1Hex(Data As Byte()) As String
        Using Hasher = System.Security.Cryptography.SHA1.Create()
            Dim Hash = Hasher.ComputeHash(Data)
            Return BitConverter.ToString(Hash).Replace("-", "").ToLowerInvariant()
        End Using
    End Function

    ' ---------- 报告 ----------

    Private Sub Record(Name As String, Pass As Boolean, Detail As String)
        Dim Line As String = "{""name"":""" & Esc(Name) & """,""pass"":" & If(Pass, "true", "false") & ",""detail"":""" & Esc(Detail) & """}"
        SyncLock ReportGate
            Lines.Add(Line)
        End SyncLock
        HostRef.LogInfo("[下载探针] " & If(Pass, "PASS ", "FAIL ") & Name & "  " & Detail)
    End Sub

    Private Sub Check(Name As String, Pass As Boolean, Detail As String)
        Record(Name, Pass, Detail)
    End Sub

    Private Sub WriteReport(Started As DateTime)
        Try
            Dim Builder As New StringBuilder()
            Builder.Append("{""base"":""" & Esc(BaseUrl) & """,""startedAt"":""" & Esc(Started.ToString("o")) & """,""finishedAt"":""" & Esc(DateTime.UtcNow.ToString("o")) & """,""cases"":[")
            SyncLock ReportGate
                Builder.Append(String.Join(",", Lines))
            End SyncLock
            Builder.Append("]}")
            IO.Directory.CreateDirectory(HostRef.DataFolder)
            IO.File.WriteAllText(IO.Path.Combine(HostRef.DataFolder, "report.json"), Builder.ToString(), New UTF8Encoding(False))
            HostRef.LogInfo("[下载探针] 报告已写入 " & IO.Path.Combine(HostRef.DataFolder, "report.json"))
        Catch ex As Exception
            HostRef.LogWarn("下载探针写报告失败：" & ex.ToString())
        End Try
    End Sub

    Private Shared Function Esc(Text As String) As String
        If Text Is Nothing Then Return ""
        Dim Builder As New StringBuilder(Text.Length + 16)
        For Each Ch As Char In Text
            Select Case Ch
                Case """"c : Builder.Append("\""")
                Case "\"c : Builder.Append("\\")
                Case ChrW(10) : Builder.Append("\n")
                Case ChrW(13) : Builder.Append("\r")
                Case ChrW(9) : Builder.Append("\t")
                Case Else
                    If AscW(Ch) < 32 Then
                        Builder.Append("\u" & AscW(Ch).ToString("x4"))
                    Else
                        Builder.Append(Ch)
                    End If
            End Select
        Next
        Return Builder.ToString()
    End Function
End Class
