Imports System.IO
Imports System.Diagnostics
Imports System.Runtime.InteropServices

Public Class PageOtherTest

    ' ==== 内存优化 ====

    <DllImport("psapi.dll")>
    Private Shared Function EmptyWorkingSet(hProcess As IntPtr) As Boolean
    End Function

    ''' <summary>
    ''' 把启动器占用的物理内存交还给系统。只处理当前进程，不影响游戏。
    ''' </summary>
    Public Shared Sub MemoryOptimize(ShowHint As Boolean)
        Try
            Dim Proc = Process.GetCurrentProcess()
            Dim Before = Proc.WorkingSet64
            EmptyWorkingSet(Proc.Handle)
            GC.Collect()
            GC.WaitForPendingFinalizers()
            Proc.Refresh()
            Dim Freed = Math.Max(0, Before - Proc.WorkingSet64)
            If ShowHint Then
                If Freed >= 1024 * 1024 Then
                    Hint($"已释放 {Freed / 1024 / 1024:0.0} MB 内存", HintType.Green)
                Else
                    Hint("内存已经比较干净了，没什么可释放的", HintType.Blue)
                End If
            End If
        Catch ex As Exception
            Logger.Error(ex, "内存优化失败")
            If ShowHint Then Hint("内存优化失败：" & ex.Message, HintType.Red)
        End Try
    End Sub

    Public Shared Sub MemoryOptimizeInternal(ShowHint As Boolean)
        MemoryOptimize(ShowHint)
    End Sub

    ' ==== 清理游戏垃圾 ====

    ''' <summary>
    ''' 清理 Minecraft 目录下的日志与崩溃报告，不动存档与 Mod。
    ''' </summary>
    Public Shared Sub RubbishClear()
        Try
            Dim Folder As String = If(McInstanceSelected?.PathIndie, "")
            If String.IsNullOrWhiteSpace(Folder) OrElse Not Directory.Exists(Folder) Then
                Hint("请先在主页选择一个游戏版本，再清理游戏垃圾", HintType.Red)
                Return
            End If
            Dim Count As Integer = 0
            Dim Total As Long = 0
            For Each SubFolder In {"logs", "crash-reports"}
                Dim PathFull As String = Path.Combine(Folder, SubFolder)
                If Not Directory.Exists(PathFull) Then Continue For
                For Each FilePath In Directory.GetFiles(PathFull, "*", SearchOption.AllDirectories)
                    Try
                        Total += New FileInfo(FilePath).Length
                        File.Delete(FilePath)
                        Count += 1
                    Catch
                        '被游戏占用的文件跳过
                    End Try
                Next
            Next
            '版本文件夹里的日志
            Dim VersionsFolder As String = Path.Combine(Folder, "versions")
            If Directory.Exists(VersionsFolder) Then
                For Each FilePath In Directory.GetFiles(VersionsFolder, "*.log", SearchOption.AllDirectories)
                    Try
                        Total += New FileInfo(FilePath).Length
                        File.Delete(FilePath)
                        Count += 1
                    Catch
                    End Try
                Next
            End If
            Hint($"已清理 {Count} 个文件，释放 {Total / 1024 / 1024:0.0} MB 空间", HintType.Green)
        Catch ex As Exception
            Logger.Error(ex, "清理游戏垃圾失败")
            Hint("清理失败：" & ex.Message, HintType.Red)
        End Try
    End Sub

    ' ==== 自定义下载 ====

    ''' <summary>
    ''' 从指定网址下载文件。Folder 为空时下载到 PCLHarness\Download。
    ''' 下载时在百宝箱卡片下方显示与 Mod 下载一致的进度（百分比、任务栏进度条），并禁用按钮防止重复点击。
    ''' 若百宝箱页面还没创建过（例如插件调用），则退化为无进度的后台下载。
    ''' </summary>
    Public Shared Sub StartCustomDownload(Url As String, FileName As String, Optional Folder As String = Nothing)
        If String.IsNullOrWhiteSpace(Url) Then
            Hint("下载地址不能为空", HintType.Red)
            Return
        End If
        Dim TargetFolder As String = If(String.IsNullOrWhiteSpace(Folder), Paths.BaseThenName & "Download", Folder)
        If String.IsNullOrWhiteSpace(FileName) Then FileName = Url.AfterLast("/").BeforeFirst("?")
        If String.IsNullOrWhiteSpace(FileName) Then FileName = "download.bin"
        Dim Target As String
        Try
            Directory.CreateDirectory(TargetFolder)
            Target = Path.Combine(TargetFolder, FileName)
        Catch ex As Exception
            Logger.Error(ex, "准备下载目录失败")
            Hint("无法创建保存文件夹：" & ex.Message, HintType.Red)
            Return
        End Try
        '与 Mod 下载使用同一套 LoaderDownload，因此百分比、速度与任务栏进度一致
        Dim DownloadFile As New NetFile({Url}, Target)
        Dim DownloadTask As New LoaderDownload($"自定义文件下载 {GetUuid()}#", New List(Of NetFile) From {DownloadFile})
        Dim Page As PageOtherTest = FrmOtherTest
        RunInUi(
        Sub()
            If Page IsNot Nothing Then
                Page.BtnDownload.IsEnabled = False
                Page.BtnDownload.Text = "下载中..."
                Page.LoadDownload.State = DownloadTask
                Page.LoadDownload.Text = $"正在下载：{FileName} - 0%"
                Page.LoadDownload.Visibility = Visibility.Visible
            End If
        End Sub)
        Hint($"开始下载：{FileName}")
        RunInThread(
        Sub()
            '每 300ms 用 NetFile 的进度刷新一次文本，格式与 Mod 下载卡片一致（百分比 + 速度）
            Dim ProgressThread As New Threading.Thread(
                Sub()
                    Dim LastDone As Long = 0
                    Dim LastTime As Long = GetTimeMs()
                    Dim LastSpeed As Long = 0
                    Do While DownloadTask.State < LoadState.Finished
                        Try
                            Dim NowDone As Long = DownloadFile.DownloadDone
                            Dim NowTime As Long = GetTimeMs()
                            Dim Delta As Long = NowTime - LastTime
                            If Delta >= 250 Then
                                Dim CurrentSpeed As Long = CLng((NowDone - LastDone) * 1000.0 / Math.Max(Delta, 1))
                                If CurrentSpeed > 0 Then LastSpeed = CurrentSpeed
                                LastDone = NowDone
                                LastTime = NowTime
                            End If
                            Dim Percent As Integer = CInt(Math.Floor(DownloadFile.Progress * 100))
                            Dim SpeedText As String = If(LastSpeed > 0, $"{StringUtils.FormatByteSize(LastSpeed)}/s", "连接中")
                            RunInUi(
                            Sub()
                                If Page IsNot Nothing Then Page.LoadDownload.Text = $"正在下载：{FileName} - {Percent}%（{SpeedText}）"
                            End Sub)
                        Catch
                        End Try
                        Threading.Thread.Sleep(300)
                    Loop
                End Sub)
            ProgressThread.IsBackground = True
            ProgressThread.Start()
            Try
                DownloadTask.WaitForExit()
                Dim DoneSize As Long = DownloadFile.FileSize
                If DoneSize < 0 Then
                    '服务器未返回 Content-Length 时（分块传输），用落盘后的实际大小
                    Try
                        If File.Exists(Target) Then DoneSize = New FileInfo(Target).Length
                    Catch
                    End Try
                End If
                RunInUi(
                Sub()
                    If Page IsNot Nothing Then
                        Page.LoadDownload.Visibility = Visibility.Collapsed
                        Page.BtnDownload.IsEnabled = True
                        Page.BtnDownload.Text = "开始下载"
                    End If
                    Hint($"下载完成：{FileName}（{StringUtils.FormatByteSize(DoneSize)}）", HintType.Green)
                End Sub)
            Catch ex As Exception
                Logger.Error(ex, "自定义下载失败：" & Url)
                RunInUi(
                Sub()
                    If Page IsNot Nothing Then
                        Page.LoadDownload.Visibility = Visibility.Collapsed
                        Page.BtnDownload.IsEnabled = True
                        Page.BtnDownload.Text = "开始下载"
                    End If
                    Hint("下载失败：" & If(ex.InnerException?.Message, ex.Message), HintType.Red)
                End Sub)
            End Try
        End Sub)
    End Sub

    ' ==== 今日人品 ====

    Public Shared Sub Jrrp()
        Dim Seed As Integer = 17
        For Each Ch In (Date.Now.ToString("yyyyMMdd") & "PCLHarness")
            Seed = (Seed * 131 + AscW(Ch)) Mod 1000003
        Next
        Dim Value As Integer = Seed Mod 101
        Dim Comment As String
        Select Case Value
            Case 90 To 100
                Comment = "运气爆棚！"
            Case 70 To 89
                Comment = "不错不错～"
            Case 40 To 69
                Comment = "还行吧。"
            Case 15 To 39
                Comment = "呜......"
            Case Else
                Comment = "呜...... 还是去睡觉吧。"
        End Select
        MyMsgBox($"你今天的人品值是： {Value}！ {Comment}", $"今日人品 - {Date.Now:yyyy/MM/dd}", "我知道了")
    End Sub

    ' ==== 随机文本 ====

    Private Shared ReadOnly Rand As New Random()

    Private Shared ReadOnly Hints As String() = {
        "隐藏版本藏得再深也没用——按一下 F11，版本列表里被隐藏的那些就露头了。",
        "嫌启动器太单调？去「设置 → 个性化 → 基础 → 预设」一键换配色，套用后会自动重启生效。",
        "插件不是摆设：去插件页的「插件设置」里翻翻，各插件能调的设置项都在那儿，还能搜。",
        "想拉朋友联机？装好「联机页面」插件，直连模式下把「地址|邀请码」整段甩给朋友就行。",
        "备份别只搬一个文件夹：配置和缓存在启动器旁的 PCLHarness，用户数据在 %AppData%\PCLHarness，两处都要带上。",
        "第一次用会自动把旧 PCL 的设置和资源搬过来——旧文件不删也不改，放心。",
        "日志堆成山了？去百宝箱清理当前版本的游戏日志和崩溃报告，存档和 Mod 一根毛都不动。",
        "自定义下载支持 http/https 直链，默认存到 PCLHarness\Download，下完点「打开文件夹」就能逮到它。",
        "冷知识：想给启动器整个红黑配色？洗洗睡吧——上游许可把色相锁在 200°–230°，标准蓝、冰蓝、海蓝、靛青，四种蓝慢慢挑。",
        "冷知识：「今日人品」是按日期算的，同一天点一百下也是同一个数——非酋认命，明天再来。",
        "冷知识：「内存优化」说白了就是把闲置系统进程的工作集「请」回系统；得管理员权限，还会另起一个用完就扔的小进程。",
        "冷知识：插件想连个新网站，得先弹窗问过你；哪天反悔了，去「插件设置 → 已授权主机」一键撤销。",
        "冷知识：「下载页面」和「联机页面」其实是插件！把它们卸了，下好的游戏、Mod、联机配置也一样不少地留着。",
        "冷知识：卸载插件不会真删，而是丢进 Windows 回收站——手滑了还能捞回来（清空回收站就另说了）。",
        "冷知识：两个插件带了同名 DLL 也能各跑各的——按字节流隔离加载，相当于各住各的平行世界。",
        "冷知识：插件更新完发现不对劲？插件页里能点「回滚到上一版」，后悔药管够。",
        "冷知识：直连邀请那一长串里，可能同时塞着外网和局域网地址，朋友会挨个试，连上哪个算哪个。",
        "冷知识：插件不写权限＝啥也干不了；碰到高风险权限，启动器会单独问你，点「取消」它就自己禁用。",
        "冷知识：启动器更新是在后台偷偷下好的，等你退出时才替换 exe——下次打开就是新版，主打一个无感。",
        "冷知识：PCL Harness 和原版 PCL 同时开着也没事——各用各的目录，井水不犯河水。",
        "冷知识：PCL Harness 没买代码签名证书，第一次打开被 Windows 拦下别慌——「更多信息 → 仍要运行」走起。"
    }

    Private Shared ReadOnly Caves As String() = {
        "你听见洞穴深处传来一声叹息。",
        "有人在矿洞尽头放了一支火把，然后就没有然后了。",
        "这一层的刷怪笼已经被拆了，但声音还在。",
        "墙上的告示写着：「别往下挖了」。",
        "你好像听到了水流声，可周围全是干的。"
    }

    Private Shared ReadOnly PresetHints As String() = {
        "四档预设都在蓝色系：标准蓝、冰蓝、海蓝、靛青，挑一个顺眼的。",
        "饱和度默认 85%，调低更素，调高更鲜艳。",
        "亮度别拉太满，留一点对比度图标才清楚。",
        "改完明暗或配色，启动器会自动重启让新外观生效。"
    }

    Public Shared Function GetRandomHint() As String
        Return Hints(Rand.Next(Hints.Length))
    End Function

    Public Shared Function GetRandomCave() As String
        Return Caves(Rand.Next(Caves.Length))
    End Function

    Public Shared Function GetRandomPresetHint() As String
        Return PresetHints(Rand.Next(PresetHints.Length))
    End Function

    ' ==== 页面事件 ====

    Private Sub PageOtherTest_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded
        If String.IsNullOrWhiteSpace(TxtSaveTo.Text) Then TxtSaveTo.Text = Paths.BaseThenName & "Download"
    End Sub

    Private Sub BtnJrrp_Click(sender As Object, e As MouseButtonEventArgs)
        Jrrp()
    End Sub

    Private Sub BtnMemory_Click(sender As Object, e As MouseButtonEventArgs)
        RunInThread(Sub() ModMemoryOptimize.Optimize(True))
    End Sub

    Private Sub BtnCleanGame_Click(sender As Object, e As MouseButtonEventArgs)
        RunInThread(Sub() RubbishClear())
    End Sub

    Private Sub BtnSelectFolder_Click(sender As Object, e As MouseButtonEventArgs)
        Try
            Dim Folder As String = Dialogs.SelectFolder("选择保存文件夹", False).FirstOrDefault()
            If Not String.IsNullOrWhiteSpace(Folder) Then TxtSaveTo.Text = Folder
        Catch ex As Exception
            Logger.Error(ex, "选择文件夹失败")
        End Try
    End Sub

    Private Sub BtnOpenFolder_Click(sender As Object, e As MouseButtonEventArgs)
        Try
            Dim Folder As String = TxtSaveTo.Text.Trim()
            If String.IsNullOrWhiteSpace(Folder) Then Folder = Paths.BaseThenName & "Download"
            Directory.CreateDirectory(Folder)
            Process.Start("explorer.exe", Folder)
        Catch ex As Exception
            Logger.Error(ex, "打开文件夹失败")
            Hint("打开文件夹失败：" & ex.Message, HintType.Red)
        End Try
    End Sub

    Private Sub BtnDownload_Click(sender As Object, e As MouseButtonEventArgs)
        Dim Url As String = TxtUrl.Text.Trim()
        If Not (Url.StartsWithF("http://", True) OrElse Url.StartsWithF("https://", True)) Then
            Hint("下载地址需要以 http:// 或 https:// 开头", HintType.Red)
            Return
        End If
        StartCustomDownload(Url, TxtName.Text.Trim(), TxtSaveTo.Text.Trim())
    End Sub

End Class