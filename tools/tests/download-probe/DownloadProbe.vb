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
