Imports System.IO
Imports System.Windows
Imports System.Windows.Controls
Imports System.Windows.Media
Imports System.Windows.Shapes
Imports Path = System.IO.Path
Imports Registry = Microsoft.Win32.Registry

''' <summary>
''' 首次启动指引：PCL Harness 使用独立的配置与缓存目录（PCLHarness / %AppData%\PCLHarness），
''' 第一次启动时引导用户把旧 PCL 的设置等迁移过来（原版 PCL 没有插件功能，不迁移插件目录）。
''' </summary>
Public Module ModFirstRun

    ''' <summary>首次启动标记文件，位于 PCLHarness 目录下。</summary>
    Public ReadOnly Property PathMarker As String = Paths.BaseThenName & "FirstRun.done"
    ''' <summary>
    ''' 上次点了「跳过」时写下的标记：下次启动若用户还没改过任何设置，会再给一次迁移机会。
    ''' </summary>
    Public ReadOnly Property PathSkip As String = Paths.BaseThenName & "FirstRun.skip"
    ''' <summary>新配置目录（exe 同级 PCLHarness\）。</summary>
    Public ReadOnly Property PathNewBase As String = Paths.BaseThenName
    ''' <summary>新数据目录（%AppData%\PCLHarness\）。</summary>
    Public ReadOnly Property PathNewAppData As String = Paths.AppDataThenName
    ''' <summary>
    ''' 结果页点了「放弃迁移并重启」后写入的待处理标记：重启后由新进程在读取日志与设置之前清空 PCL Harness 的自有数据。
    ''' </summary>
    Public ReadOnly Property PathReset As String = Paths.BaseThenName & "FirstRun.reset"
    ''' <summary>
    ''' 已经放弃迁移并清空 PCL Harness 数据后写入的永久标记：之后不再自动迁移旧 PCL 数据，也不再弹出首次启动指引。
    ''' </summary>
    Public ReadOnly Property PathCancelled As String = Paths.BaseThenName & "FirstRun.cancelled"

    ''' <summary>
    ''' 把旧版（PCLDebug）的注册表设置一次性复制到本程序的独立根（PCLHarness），
    ''' 这样 PCL Harness 与原版 PCL 同时运行时不会互相覆盖设置；只在独立根还没有值时执行。
    ''' </summary>
    Public Sub MigrateRegistry()
        Try
            If IsMigrationCancelled() Then Return
            Using NewKey = Registry.CurrentUser.CreateSubKey("Software\PCLHarness")
                If NewKey Is Nothing OrElse NewKey.ValueCount > 0 Then Return
                Using OldKey = Registry.CurrentUser.OpenSubKey("Software\PCLDebug")
                    If OldKey Is Nothing Then Return
                    For Each ValueName In OldKey.GetValueNames()
                        Try
                            NewKey.SetValue(ValueName, OldKey.GetValue(ValueName), OldKey.GetValueKind(ValueName))
                        Catch
                        End Try
                    Next
                End Using
            End Using
        Catch
            '迁移失败不影响启动，设置会退回到默认值
        End Try
    End Sub

    Public Function IsFirstRun() As Boolean
        Return Not File.Exists(PathMarker)
    End Function

    ''' <summary>用户已经选择「放弃迁移并重启」：不再自动迁移、导入登录信息或弹出首次启动指引。</summary>
    Public Function IsMigrationCancelled() As Boolean
        Return File.Exists(PathCancelled) OrElse File.Exists(PathReset)
    End Function

    ''' <summary>
    ''' 尝试把旧版启动器里的正版登录信息导入本程序（一次性）。
    ''' 只从 PCLDebug（开源构建）读取：这些构建的设备识别码与本程序一致，加密数据可以直接复用；
    ''' 官方 PCL 用另一套机器码加密，密文在本程序中无法解密，只能让用户重新登录一次。
    ''' </summary>
    Public Sub TryImportLegacyLogin()
        Try
            If IsMigrationCancelled() Then Return
            Using NewKey = Registry.CurrentUser.CreateSubKey("Software\" & RegFolder)
                If NewKey Is Nothing Then Return
                If NewKey.GetValue("LoginImportDone") IsNot Nothing Then Return
                '只有本程序还没有登录信息时才导入，避免覆盖用户已经登录的账号
                Dim OurLogin As String = TryCast(NewKey.GetValue("LoginMsJson"), String)
                Dim NeedsImport As Boolean = String.IsNullOrWhiteSpace(OurLogin) OrElse OurLogin = "{}"
                Dim Imported As Integer = 0
                If NeedsImport Then
                    Using OldKey = Registry.CurrentUser.OpenSubKey("Software\PCLDebug")
                        If OldKey IsNot Nothing Then
                            For Each ValueName In {"LoginMsJson", "CacheMsV2OAuthRefresh", "CacheMsV2Access", "CacheMsV2ProfileJson",
                                                    "CacheMsV2Uuid", "CacheMsV2Name", "CacheMsV2Expires", "CacheMsV2Migrated",
                                                    "LoginType", "LoginRemember"}
                                If NewKey.GetValue(ValueName) Is Nothing AndAlso OldKey.GetValue(ValueName) IsNot Nothing Then
                                    NewKey.SetValue(ValueName, OldKey.GetValue(ValueName), Microsoft.Win32.RegistryValueKind.String)
                                    Imported += 1
                                End If
                            Next
                        End If
                    End Using
                End If
                If Imported > 0 Then Logger.Info($"已从旧版 PCL（开源构建）导入正版登录信息：{Imported} 项")
                '官方 PCL 的登录信息无法解密：如果本程序还没登录、而官方 PCL 里有记录，就在日志里说明原因
                If NeedsImport Then
                    Try
                        Using OfficialKey = Registry.CurrentUser.OpenSubKey("Software\PCL")
                            If OfficialKey IsNot Nothing AndAlso OfficialKey.GetValue("LoginMsJson") IsNot Nothing Then
                                Logger.Info("检测到官方 PCL 的登录信息，但它使用官方内置的机器码加密，本程序无法解密；需要在 PCL Harness 中重新登录一次")
                            End If
                        End Using
                    Catch
                    End Try
                End If
                NewKey.SetValue("LoginImportDone", 1, Microsoft.Win32.RegistryValueKind.DWord)
            End Using
        Catch ex As Exception
            Logger.Error(ex, "导入旧版登录信息失败", LogBehavior.None)
        End Try
    End Sub

    ''' <summary>
    ''' 是否需要显示迁移指引：首次启动，或上次跳过后用户还没改过设置（再给一次机会）。
    ''' </summary>
    Public Function NeedWizard() As Boolean
        Return IsFirstRun() OrElse File.Exists(PathSkip)
    End Function

    ''' <summary>
    ''' 上次跳过、且此后没有改动过任何设置时返回 True（只给一次二次机会）。
    ''' 若用户已经改过设置，说明已经在正常使用，就不再打扰。
    ''' </summary>
    Public Function ShouldShowAgain() As Boolean
        Try
            If IsMigrationCancelled() Then Return False
            If Not File.Exists(PathSkip) Then Return False
            Dim Touched As Boolean = False
            For Each Line In File.ReadAllLines(PathSkip)
                If String.Equals(Line.Trim(), "touched=1", StringComparison.Ordinal) Then Touched = True
            Next
            If Touched Then
                Logger.Info("首次启动：上次跳过后已经改过设置，不再重复提示迁移，已清除跳过标记")
                DeleteMark(PathSkip)
                Return False
            End If
            Return True
        Catch ex As Exception
            Logger.Error(ex, "读取首次启动跳过标记失败", LogBehavior.None)
            Return False
        End Try
    End Function

    ''' <summary>记录「用户点了跳过」，等待下次启动的一次二次机会。</summary>
    Public Sub MarkSkipped()
        Try
            Directory.CreateDirectory(Paths.BaseThenName)
            File.WriteAllText(PathSkip, $"skipped={Now:yyyy-MM-dd HH:mm:ss}{vbCrLf}touched=0{vbCrLf}", New Text.UTF8Encoding(False))
        Catch ex As Exception
            Logger.Error(ex, "写入首次启动跳过标记失败", LogBehavior.None)
        End Try
    End Sub

    ''' <summary>
    ''' 用户改动任意设置时调用：把跳过标记标成「已动过设置」，下次启动不再提示迁移。
    ''' </summary>
    Public Sub NotifySettingsTouched()
        Try
            If Not File.Exists(PathSkip) Then Return
            If File.ReadAllText(PathSkip).IndexOf("touched=1", StringComparison.Ordinal) >= 0 Then Return
            '保留原来的「跳过时间」，只把 touched 改成 1
            Dim SkippedAt As String = $"skipped={Now:yyyy-MM-dd HH:mm:ss}"
            For Each Line In File.ReadAllLines(PathSkip)
                If Line.Trim().StartsWith("skipped=", StringComparison.Ordinal) Then SkippedAt = Line.Trim()
            Next
            File.WriteAllText(PathSkip, SkippedAt & vbCrLf & "touched=1" & vbCrLf, New Text.UTF8Encoding(False))
            Logger.Info("首次启动：用户已修改设置，之后不再提示数据迁移")
        Catch ex As Exception
            Logger.Error(ex, "更新首次启动跳过标记失败", LogBehavior.None)
        End Try
    End Sub

    ''' <summary>清除跳过标记（迁移完成或二次机会已用掉）。</summary>
    Public Sub ClearSkip()
        DeleteMark(PathSkip)
    End Sub

    Private Sub DeleteMark(FilePath As String)
        Try
            If File.Exists(FilePath) Then File.Delete(FilePath)
        Catch ex As Exception
            Logger.Error(ex, $"删除标记文件失败：{FilePath}", LogBehavior.None)
        End Try
    End Sub

    Public Sub MarkDone()
        Try
            Directory.CreateDirectory(Paths.BaseThenName)
            File.WriteAllText(PathMarker, $"PCL Harness 首次启动于 {Now:yyyy-MM-dd HH:mm:ss}{vbCrLf}", New Text.UTF8Encoding(False))
        Catch ex As Exception
            Logger.Error(ex, "写入首次启动标记失败", LogBehavior.None)
        End Try
    End Sub

    Private PendingResetAttempted As Boolean
    Private ReadOnly PendingResetErrors As New List(Of String)

    ''' <summary>
    ''' 重启后（已取得单实例锁、日志与设置尚未初始化时）处理「放弃迁移并重启」的待清理标记：
    ''' 只清空属于 PCL Harness 自己的配置目录、用户数据目录与注册表根，绝不改动旧 PCL 的数据。
    ''' 清理结束后写入取消/完成标记，保证之后不再自动迁移；清理失败的项目由 <see cref="ReportPendingReset"/> 在日志初始化后告知用户。
    ''' </summary>
    Public Sub ProcessPendingReset()
        PendingResetAttempted = False
        PendingResetErrors.Clear()
        Try
            If Not File.Exists(PathReset) Then Return
        Catch
            Return
        End Try
        PendingResetAttempted = True
        Try
            SafeClearOwnFolder(Paths.BaseThenName, Paths.Base, PendingResetErrors)
        Catch ex As Exception
            PendingResetErrors.Add("配置目录：" & ex.Message)
        End Try
        Try
            SafeClearOwnFolder(Paths.AppDataThenName, Paths.AppData, PendingResetErrors)
        Catch ex As Exception
            PendingResetErrors.Add("用户数据：" & ex.Message)
        End Try
        Try
            Registry.CurrentUser.DeleteSubKeyTree("Software\PCLHarness", False)
        Catch ex As Exception
            PendingResetErrors.Add("注册表：" & ex.Message)
        End Try
        '无论是否全部清空成功，都写入永久标记：避免重启后又被自动迁移，也避免以后每次启动都清掉用户新产生的数据
        Try
            Directory.CreateDirectory(Paths.BaseThenName)
            File.WriteAllText(PathCancelled, $"PCL Harness 已放弃迁移并由用户重启于 {Now:yyyy-MM-dd HH:mm:ss}{vbCrLf}", New Text.UTF8Encoding(False))
        Catch ex As Exception
            PendingResetErrors.Add("写入放弃迁移标记：" & ex.Message)
        End Try
        Try
            Directory.CreateDirectory(Paths.BaseThenName)
            File.WriteAllText(PathMarker, $"PCL Harness 首次启动于 {Now:yyyy-MM-dd HH:mm:ss}{vbCrLf}", New Text.UTF8Encoding(False))
        Catch ex As Exception
            PendingResetErrors.Add("写入首次启动标记：" & ex.Message)
        End Try
        Try
            If File.Exists(PathReset) Then File.Delete(PathReset)
        Catch ex As Exception
            PendingResetErrors.Add("删除待清理标记：" & ex.Message)
        End Try
    End Sub

    ''' <summary>日志初始化后汇报放弃迁移的清理结果（未发生待清理操作时不做任何事）。</summary>
    Public Sub ReportPendingReset()
        If Not PendingResetAttempted Then Return
        PendingResetAttempted = False
        If PendingResetErrors.Count = 0 Then
            Logger.Info("已放弃迁移并重启：PCL Harness 的配置、用户数据与注册表已清空，旧 PCL 的数据保持原样")
        Else
            Dim Detail As String = String.Join("；", PendingResetErrors.Take(5))
            Logger.Warn($"已放弃迁移并重启，但有 {PendingResetErrors.Count} 项 PCL Harness 数据未能清空：{Detail}", LogBehavior.Toast)
        End If
        PendingResetErrors.Clear()
    End Sub

    ''' <summary>
    ''' 结果页点「确认放弃并重启」：写入待清理标记并重启启动器。
    ''' 当前进程不删除任何数据，真正的清理由重启后的新进程在读取日志与设置之前完成（见 <see cref="ProcessPendingReset"/>）；
    ''' 重启失败时撤销标记，避免下次启动误清理。
    ''' </summary>
    Public Function AbandonMigrationAndRestart() As Boolean
        Try
            Directory.CreateDirectory(Paths.BaseThenName)
            File.WriteAllText(PathReset, $"requested={Now:yyyy-MM-dd HH:mm:ss}{vbCrLf}", New Text.UTF8Encoding(False))
        Catch ex As Exception
            Logger.Error(ex, "写入放弃迁移标记失败", LogBehavior.Toast)
            Return False
        End Try
        Logger.Info("用户选择放弃迁移并重启：已写入待清理标记，正在重启启动器")
        If ModBase.RestartLauncher() Then Return True
        DeleteMark(PathReset)
        Return False
    End Function

    ''' <summary>
    ''' 只清空属于 PCL Harness 自己的目录（必须是父目录下的 PCLHarness 且本身不是链接），
    ''' 删除时不跟随符号链接或目录联接，绝不碰其它位置的数据。单个项目删除失败只记录，不抛出。
    ''' </summary>
    Private Sub SafeClearOwnFolder(Folder As String, Parent As String, Errors As List(Of String))
        Dim Root As String = Path.GetFullPath(Folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
        Dim ExpectedParent As String = Path.GetFullPath(Parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
        Dim ActualParent As String = Path.GetDirectoryName(Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
        If Not String.Equals(ActualParent, ExpectedParent, StringComparison.OrdinalIgnoreCase) OrElse
           Not String.Equals(Path.GetFileName(Root), "PCLHarness", StringComparison.OrdinalIgnoreCase) Then
            Errors.Add($"{Root}：不是 PCL Harness 自己的目录，已跳过")
            Return
        End If
        If Not Directory.Exists(Root) Then Return
        '根目录本身是符号链接/目录联接时，绝不清空它的内容（否则会删到链接指向的另一处数据）
        If (File.GetAttributes(Root) And FileAttributes.ReparsePoint) <> 0 Then
            Errors.Add($"{Root}：目录是符号链接或目录联接，未清理")
            Return
        End If
        For Each Entry In Directory.EnumerateFileSystemEntries(Root)
            Try
                DeleteOwnEntry(Entry)
            Catch ex As IOException
                ' 重启清理时旧进程可能尚未完全退出并短暂占用日志等文件，稍候重试，避免留下残留
                Dim Cleared As Boolean = False
                For Retry As Integer = 1 To 10
                    Thread.Sleep(150)
                    Try
                        If File.Exists(Entry) OrElse Directory.Exists(Entry) Then DeleteOwnEntry(Entry)
                        Cleared = True
                        Exit Try
                    Catch
                    End Try
                Next
                If Not Cleared Then Errors.Add($"{Entry}：{ex.Message}")
            Catch ex As Exception
                Errors.Add($"{Entry}：{ex.Message}")
            End Try
        Next
    End Sub

    Private Sub DeleteOwnEntry(Entry As String)
        Dim Attr As FileAttributes = File.GetAttributes(Entry)
        '符号链接/目录联接只删除链接本身，不进入链接目标
        If (Attr And FileAttributes.ReparsePoint) <> 0 Then
            If (Attr And FileAttributes.Directory) <> 0 Then
                Directory.Delete(Entry, False)
            Else
                File.Delete(Entry)
            End If
            Return
        End If
        If (Attr And FileAttributes.Directory) <> 0 Then
            For Each Child In Directory.EnumerateFileSystemEntries(Entry)
                DeleteOwnEntry(Child)
            Next
            If (Attr And FileAttributes.ReadOnly) <> 0 Then File.SetAttributes(Entry, Attr And Not FileAttributes.ReadOnly)
            Directory.Delete(Entry, False)
        Else
            If (Attr And FileAttributes.ReadOnly) <> 0 Then File.SetAttributes(Entry, Attr And Not FileAttributes.ReadOnly)
            File.Delete(Entry)
        End If
    End Sub

    ''' <summary>一项可迁移的数据。</summary>
    Public Class MigrateItem
        Public Key As String = ""
        Public Title As String = ""
        Public Description As String = ""
        ''' <summary>源路径（文件或目录）。</summary>
        Public Source As String = ""
        ''' <summary>目标路径（文件或目录）。</summary>
        Public Target As String = ""
        Public IsFolder As Boolean
        Public Exists As Boolean
        ''' <summary>目标已存在时是否覆盖（仅用于首次启动时本就由程序新建的空设置文件）。</summary>
        Public Overwrite As Boolean
    End Class

    ''' <summary>列出旧 PCL 数据里可迁移的项。</summary>
    Public Function Detect() As List(Of MigrateItem)
        Dim OldBase As String = Paths.Base & "PCL\"
        Dim OldAppData As String = Paths.AppData & "PCL\"
        Dim Items As New List(Of MigrateItem) From {
            New MigrateItem With {.Key = "setup", .Title = "启动器设置", .Description = "Setup.ini：窗口大小、主题、下载源、启动参数等全部选项。",
                .Source = OldBase & "Setup.ini", .Target = PathNewBase & "Setup.ini", .Overwrite = True},
            New MigrateItem With {.Key = "link", .Title = "联机模块", .Description = "EasyTier 文件夹：联机用的核心程序与 CLI。",
                .Source = OldBase & "EasyTier", .Target = PathNewBase & "EasyTier", .IsFolder = True},
            New MigrateItem With {.Key = "pics", .Title = "自定义图片与音乐", .Description = "Pictures / Musics：自定义背景与启动音乐。",
                .Source = OldBase & "Pictures", .Target = PathNewBase & "Pictures", .IsFolder = True},
            New MigrateItem With {.Key = "appdata", .Title = "启动器数据", .Description = "%AppData%\PCL：联机配置、自定义皮肤等缓存数据。",
                .Source = OldAppData, .Target = PathNewAppData, .IsFolder = True},
            New MigrateItem With {.Key = "secrets", .Title = "凭据文件", .Description = "Secrets.json：微软登录 Client ID / CurseForge Key（有才会迁移）。",
                .Source = OldBase & "Secrets.json", .Target = PathNewBase & "Secrets.json"},
            New MigrateItem With {.Key = "custom", .Title = "自定义主页与图标", .Description = "Custom.xaml / Logo.png / hints.txt：自定义主页、图标与提示。",
                .Source = OldBase & "Custom.xaml", .Target = PathNewBase & "Custom.xaml"}
        }
        For Each Item In Items
            Item.Exists = If(Item.IsFolder, Directory.Exists(Item.Source), File.Exists(Item.Source))
        Next
        ' 自定义主页可能只有其中一部分文件，按存在情况补一项
        Dim ExtraLogos As String() = {"Logo.png", "hints.txt", "CustomSkin.png"}
        For Each Name In ExtraLogos
            Dim Src As String = OldBase & Name
            If File.Exists(Src) Then
                Items.Add(New MigrateItem With {.Key = "custom_" & Name, .Title = Name, .Description = "旧 PCL 的 " & Name & "。",
                    .Source = Src, .Target = PathNewBase & Name})
            End If
        Next
        Return Items
    End Function

    ''' <summary>
    ''' 执行迁移：文件类项按 Overwrite 决定是否覆盖，文件夹类项递归合并、只补缺失文件。返回 (成功, 跳过, 失败) 计数。
    ''' </summary>
    Public Function Run(Selected As IEnumerable(Of MigrateItem)) As (Copied As Integer, Skipped As Integer, Failed As Integer)
        Dim Copied As Integer = 0, Skipped As Integer = 0, FailedCount As Integer = 0
        For Each Item In Selected
            Try
                If Item.IsFolder Then
                    Dim Before As Integer = Copied
                    Directory.CreateDirectory(Item.Target)
                    For Each Entry In Directory.EnumerateFileSystemEntries(Item.Source)
                        Try
                            If Directory.Exists(Entry) Then
                                CopyFolder(Entry, Path.Combine(Item.Target, Path.GetFileName(Entry)))
                            Else
                                CopyFileIfMissing(Entry, Path.Combine(Item.Target, Path.GetFileName(Entry)))
                            End If
                            Copied += 1
                        Catch ex As Exception
                            FailedCount += 1
                            Logger.Warn(ex, $"迁移失败：{Entry}")
                        End Try
                    Next
                    If Copied = Before Then Skipped += 1
                Else
                    If File.Exists(Item.Target) AndAlso Not Item.Overwrite Then
                        Skipped += 1
                        Continue For
                    End If
                    Directory.CreateDirectory(Path.GetDirectoryName(Item.Target))
                    File.Copy(Item.Source, Item.Target, True)
                    Copied += 1
                End If
            Catch ex As Exception
                FailedCount += 1
                Logger.Error(ex, $"迁移失败：{Item.Title}", LogBehavior.None)
            End Try
        Next
        Logger.Info($"旧 PCL 数据迁移完成：复制 {Copied}，跳过 {Skipped}，失败 {FailedCount}")
        Return (Copied, Skipped, FailedCount)
    End Function

    Private Sub CopyFolder(From As String, [To] As String)
        Directory.CreateDirectory([To])
        For Each Entry In Directory.EnumerateFileSystemEntries(From)
            If Directory.Exists(Entry) Then
                CopyFolder(Entry, Path.Combine([To], Path.GetFileName(Entry)))
            Else
                CopyFileIfMissing(Entry, Path.Combine([To], Path.GetFileName(Entry)))
            End If
        Next
    End Sub

    Private Sub CopyFileIfMissing(From As String, [To] As String)
        If File.Exists([To]) Then Return
        Directory.CreateDirectory(Path.GetDirectoryName([To]))
        File.Copy(From, [To])
    End Sub

    ''' <summary>
    ''' 自动迁移的结果：本次启动是否迁移过、迁移了哪些项、复制/跳过/失败计数。
    ''' 由 <see cref="AutoMigrateOnStartup"/> 在启动早期写，<see cref="ShowWizardIfNeeded"/> 只用它显示结果页。
    ''' </summary>
    Private LastAutoMigrated As Boolean
    Private LastAutoItems As List(Of MigrateItem)
    Private LastAutoResult As (Copied As Integer, Skipped As Integer, Failed As Integer)

    ''' <summary>
    ''' 首次启动：把旧 PCL 的数据**自动**迁移到独立目录（不询问、不用勾选，旧文件保持不动，只补缺失项）。
    ''' 必须在读取设置之前调用（<c>Application.xaml.vb</c> 里紧跟日志初始化之后），
    ''' 这样迁移过来的 Setup.ini 在本次启动就生效，而不是下次启动才生效。
    ''' 返回 True 表示本次确实迁移过，之后由 <see cref="ShowWizardIfNeeded"/> 弹一次结果页。
    ''' </summary>
    Public Function AutoMigrateOnStartup() As Boolean
        LastAutoMigrated = False
        Try
            If IsMigrationCancelled() Then Return False
            If Not IsFirstRun() Then Return False
            Dim Items As List(Of MigrateItem) = Detect()
            Dim Picked As List(Of MigrateItem) = Items.Where(Function(I) I.Exists).ToList()
            If Picked.Count = 0 Then
                '没有旧数据：不打扰，只写标记（独立目录的说明由介绍页负责）
                Logger.Info("首次启动：旧 PCL 目录里没有可迁移的数据，跳过迁移")
                MarkDone()
                ClearSkip()
                Return False
            End If
            Dim Result As (Copied As Integer, Skipped As Integer, Failed As Integer)
            Try
                Result = Run(Picked)
            Catch ex As Exception
                Logger.Error(ex, "首次启动自动迁移失败", LogBehavior.None)
                MarkDone()
                ClearSkip()
                Return False
            End Try
            LastAutoItems = Items
            LastAutoResult = Result
            LastAutoMigrated = True
            Logger.Info($"首次启动：已自动迁移旧 PCL 数据（复制 {Result.Copied}，跳过 {Result.Skipped}，失败 {Result.Failed}），旧数据未删除也未修改")
            MarkDone()
            ClearSkip()
            Return True
        Catch ex As Exception
            Logger.Error(ex, "首次启动自动迁移出错", LogBehavior.None)
            Return False
        End Try
    End Function

    ''' <summary>
    ''' 主窗口出现后调用：自动迁移已在启动早期做完，这里只弹一次结果页说明搬了什么；
    ''' 老版本遗留的「跳过」标记仍走一次手动确认（此时新配置可能已经有值，不能自动覆盖）。
    ''' </summary>
    Public Sub ShowWizardIfNeeded()
        If IsMigrationCancelled() Then Return
        If Not LastAutoMigrated Then
            '老版本遗留的二次机会：保留手动确认，避免覆盖用户已经在用的新设置
            If Not IsFirstRun() AndAlso ShouldShowAgain() Then
                Logger.Info("首次启动：上次点了跳过且之后没有改动设置，再显示一次迁移指引")
                ShowManualWizard(True)
            End If
            Return
        End If
        '自动化验证用：设置环境变量 PCL_FIRSTRUN_AUTORUN=1 时不弹结果页
        If Environment.GetEnvironmentVariable("PCL_FIRSTRUN_AUTORUN") = "1" Then Return
        Dim Window As FirstRunWindow
        Try
            Window = New FirstRunWindow(LastAutoItems, False, True)
        Catch ex As Exception
            Logger.Error(ex, "打开首次启动结果页失败", LogBehavior.None)
            Return
        End Try
        Window.SetAutoResult(LastAutoResult)
        If ModMain.FrmMain IsNot Nothing Then Window.Owner = ModMain.FrmMain
        Window.ShowDialog()
    End Sub

    ''' <summary>手动迁移窗口（仅用于老版本「跳过」标记的二次机会）。</summary>
    Private Sub ShowManualWizard(SecondChance As Boolean)
        Dim Items = Detect()
        Dim Window As FirstRunWindow
        Try
            Window = New FirstRunWindow(Items, SecondChance)
        Catch ex As Exception
            Logger.Error(ex, "打开首次启动指引失败", LogBehavior.None)
            MarkDone()
            ClearSkip()
            Return
        End Try
        If ModMain.FrmMain IsNot Nothing Then Window.Owner = ModMain.FrmMain
        Window.ShowDialog()
        If SecondChance Then
            '二次机会只用一次：这次无论迁移还是跳过，都不再重复提示
            MarkDone()
            ClearSkip()
        ElseIf Window.Skipped Then
            MarkDone()
            MarkSkipped()
            Logger.Info("首次启动：已跳过，下次启动时若未改动设置会再提示一次")
        Else
            MarkDone()
            ClearSkip()
        End If
    End Sub

End Module

''' <summary>首次启动指引窗口（纯代码构建，跟随主题）。</summary>
Public Class FirstRunWindow
    Inherits Window

    Private ReadOnly Items As New List(Of ModFirstRun.MigrateItem)
    Private ReadOnly Boxes As New List(Of MyCheckBox)
    Private ReadOnly TargetItems As New List(Of ModFirstRun.MigrateItem)
    Private ReadOnly LabResult As TextBlock
    Private ReadOnly BtnRun As MyButton
    Private ReadOnly Scroller As MyScrollViewer
    Private ReadOnly Footer As Grid
    Private ReadOnly ConfirmScroller As MyScrollViewer
    Private ReadOnly BtnConfirmAbandon As MyButton
    Private ReadOnly LabConfirmError As TextBlock
    Private Confirming As Boolean
    Private MigrationDone As Boolean
    Private _Skipped As Boolean = False
    ''' <summary>本次是「已自动迁移完」的结果页：不提供勾选与跳过。</summary>
    Private ReadOnly IsAutoDone As Boolean
    ''' <summary>用户点了「跳过」（或等价操作）关闭了窗口。</summary>
    Public ReadOnly Property Skipped As Boolean
        Get
            Return _Skipped
        End Get
    End Property

    Public Sub New(Items As List(Of ModFirstRun.MigrateItem), Optional SecondChance As Boolean = False, Optional AutoDone As Boolean = False)
        Me.Items = Items
        IsAutoDone = AutoDone
        Title = If(AutoDone, "旧数据已迁移", "欢迎使用 PCL Harness")
        WindowStyle = WindowStyle.None
        AllowsTransparency = True
        Background = Brushes.Transparent
        '窗口按屏幕工作区自适应，避免小屏上占太大
        Dim WorkArea = SystemParameters.WorkArea
        Width = Math.Min(500, WorkArea.Width * 0.9)
        Height = Math.Min(420, WorkArea.Height * 0.8)
        SizeToContent = SizeToContent.Manual
        WindowStartupLocation = WindowStartupLocation.CenterScreen
        ShowInTaskbar = False
        ResizeMode = ResizeMode.NoResize
        UseLayoutRounding = True

        Dim Root As New Border With {
            .CornerRadius = New CornerRadius(8),
            .Padding = New Thickness(18, 14, 18, 12),
            .Margin = New Thickness(12)
        }
        Root.SetResourceReference(Border.BackgroundProperty, "ColorBrush7")
        Dim Shadow As New Effects.DropShadowEffect With {.BlurRadius = 14, .ShadowDepth = 3, .RenderingBias = Effects.RenderingBias.Performance, .Opacity = 0.35}
        Shadow.Color = Color.FromArgb(90, 0, 0, 0)
        Root.Effect = Shadow

        Dim Main As New StackPanel
        Scroller = New MyScrollViewer With {
            .VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            .HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            .Content = Main,
            .Margin = New Thickness(0, 0, 0, 4)
        }
        '内容区可滚动，按钮固定在底部，避免窗口放大
        Dim Layout As New Grid
        Layout.RowDefinitions.Add(New RowDefinition With {.Height = New GridLength(1, GridUnitType.Star)})
        Layout.RowDefinitions.Add(New RowDefinition With {.Height = GridLength.Auto})
        Grid.SetRow(Scroller, 0)
        Layout.Children.Add(Scroller)
        Root.Child = Layout

        Dim TitleText As New TextBlock With {
            .Text = If(AutoDone, "已自动迁移旧 PCL 的数据", "欢迎使用 PCL Harness"),
            .FontSize = 18,
            .Margin = New Thickness(2, 0, 0, 7)
        }
        TitleText.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush2")
        Main.Children.Add(TitleText)

        Dim Line As New Rectangle With {.Height = 2, .Fill = TitleText.Foreground}
        Main.Children.Add(Line)

        Dim Intro As New TextBlock With {
            .TextWrapping = TextWrapping.Wrap,
            .FontSize = 12,
            .LineHeight = 17,
            .Margin = New Thickness(1, 10, 1, 8),
            .Text = "这是 PCL Harness 的独立配置目录，不会和原版 PCL 互相覆盖：" & vbCrLf &
                    $"    配置与缓存：{ModFirstRun.PathNewBase}" & vbCrLf &
                    $"    用户数据：{ModFirstRun.PathNewAppData}" & vbCrLf &
                    If(AutoDone,
                       "旧 PCL 的数据已经自动迁移过来了（旧文件保持原样，没有删除也没有改动）。下面这些是本次迁移的内容：",
                       If(SecondChance,
                          "上次你点了「跳过」。如果现在想迁移旧 PCL 的设置，可以在下面勾选后点「迁移并进入」；这次关掉后就不会再提示了。",
                          "如果以前用过 PCL，可以把它的设置等迁移过来；没用过就直接跳过。"))
        }
        Intro.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray2")
        Main.Children.Add(Intro)

        Dim HeadTitle As New TextBlock With {
            .Text = If(AutoDone, "已迁移的内容", "可迁移的内容"),
            .FontSize = 14,
            .FontWeight = FontWeights.SemiBold,
            .Margin = New Thickness(1, 6, 1, 4)
        }
        HeadTitle.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush1")
        Main.Children.Add(HeadTitle)

        '只列出旧目录里确实存在的项
        For Each Item In Me.Items
            If Not Item.Exists Then Continue For
            Dim Box As New MyCheckBox With {.Text = "", .VerticalAlignment = VerticalAlignment.Top, .Margin = New Thickness(0, 3, 0, 3)}
            Box.Checked = True
            If AutoDone Then Box.IsEnabled = False '结果页只展示，不允许再改
            Dim Row As New Grid With {.Margin = New Thickness(0, 1, 0, 1)}
            Row.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(30)})
            Row.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
            Grid.SetColumn(Box, 0)
            Row.Children.Add(Box)
            Dim Text As New StackPanel
            Dim T As New TextBlock With {.Text = Item.Title, .FontSize = 12}
            T.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush1")
            Dim D As New TextBlock With {.Text = Item.Description, .FontSize = 10.5, .TextWrapping = TextWrapping.Wrap, .Opacity = 0.72, .Margin = New Thickness(0, 0, 0, 0)}
            D.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray2")
            Text.Children.Add(T)
            Text.Children.Add(D)
            Grid.SetColumn(Text, 1)
            Row.Children.Add(Text)
            Main.Children.Add(Row)
            Boxes.Add(Box)
            TargetItems.Add(Item)
        Next

        If TargetItems.Count = 0 Then
            Dim Empty As New TextBlock With {
                .Text = "没有在旧 PCL 目录里找到可迁移的数据（可能是第一次使用，或旧数据不在这台机器上）。",
                .FontSize = 13,
                .TextWrapping = TextWrapping.Wrap,
                .Margin = New Thickness(1, 10, 1, 6),
                .Opacity = 0.8
            }
            Empty.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray2")
            Main.Children.Add(Empty)
        End If

        LabResult = New TextBlock With {
            .TextWrapping = TextWrapping.Wrap,
            .FontSize = 12.5,
            .Margin = New Thickness(1, 12, 1, 0),
            .Visibility = Visibility.Collapsed
        }
        LabResult.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray2")
        Main.Children.Add(LabResult)

        '放弃迁移的确认页：与结果页在同一窗口内切换，避免在模态子窗口里再弹出模态对话框
        Dim ConfirmMain As New StackPanel
        ConfirmScroller = New MyScrollViewer With {
            .VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            .HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            .Content = ConfirmMain,
            .Margin = New Thickness(0, 0, 0, 4),
            .Visibility = Visibility.Collapsed
        }
        Grid.SetRow(ConfirmScroller, 0)
        Layout.Children.Add(ConfirmScroller)
        Dim ConfirmTitle As New TextBlock With {
            .Text = "放弃迁移并重启？",
            .FontSize = 18,
            .Margin = New Thickness(2, 0, 0, 7)
        }
        ConfirmTitle.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrush2")
        ConfirmMain.Children.Add(ConfirmTitle)
        Dim ConfirmLine As New Rectangle With {.Height = 2, .Fill = ConfirmTitle.Foreground}
        ConfirmMain.Children.Add(ConfirmLine)
        Dim ConfirmIntro As New TextBlock With {
            .TextWrapping = TextWrapping.Wrap,
            .FontSize = 12.5,
            .LineHeight = 18,
            .Margin = New Thickness(1, 10, 1, 6),
            .Text = "确认后，PCL Harness 会清空下列属于它自己的数据，然后自动重启并以全新的首次启动状态运行："
        }
        ConfirmIntro.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray2")
        ConfirmMain.Children.Add(ConfirmIntro)
        Dim ConfirmScope As New TextBlock With {
            .TextWrapping = TextWrapping.Wrap,
            .FontSize = 12,
            .LineHeight = 18,
            .Margin = New Thickness(1, 0, 1, 10),
            .Text = $"    配置与缓存：{ModFirstRun.PathNewBase} 下的全部内容（包括启动器设置、插件、联机模块、图片与音乐等）" & vbCrLf &
                    $"    用户数据：{ModFirstRun.PathNewAppData} 下的全部内容" & vbCrLf &
                    "    注册表：HKEY_CURRENT_USER\Software\PCLHarness"
        }
        ConfirmScope.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray2")
        ConfirmMain.Children.Add(ConfirmScope)
        Dim ConfirmNote As New TextBlock With {
            .TextWrapping = TextWrapping.Wrap,
            .FontSize = 12,
            .LineHeight = 18,
            .Margin = New Thickness(1, 0, 1, 6),
            .Text = "旧 PCL 的数据（原版 PCL 目录、%AppData%\PCL 与注册表 Software\PCLDebug）不会被修改或删除。已经迁移过来的内容会被移除且无法恢复，之后也不会再自动迁移旧 PCL 的数据。"
        }
        ConfirmNote.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray2")
        ConfirmMain.Children.Add(ConfirmNote)
        LabConfirmError = New TextBlock With {
            .TextWrapping = TextWrapping.Wrap,
            .FontSize = 12,
            .Margin = New Thickness(1, 2, 1, 0),
            .Visibility = Visibility.Collapsed
        }
        LabConfirmError.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushRedLight")
        ConfirmMain.Children.Add(LabConfirmError)
        Dim ConfirmBtns As New StackPanel With {.Orientation = Orientation.Horizontal, .HorizontalAlignment = HorizontalAlignment.Right, .Margin = New Thickness(0, 12, 0, 0)}
        Dim BtnConfirmBack As New MyButton With {.Text = "返回", .Height = 30, .MinWidth = 84, .Margin = New Thickness(8, 0, 0, 0)}
        BtnConfirmAbandon = New MyButton With {.Text = "确认放弃并重启", .Height = 30, .MinWidth = 132, .Margin = New Thickness(8, 0, 0, 0), .ColorType = MyButton.ColorState.Highlight}
        AddHandler BtnConfirmBack.Click, Sub(sender As Object, e As Input.MouseButtonEventArgs) HideAbandonConfirm()
        AddHandler BtnConfirmAbandon.Click, Sub(sender As Object, e As Input.MouseButtonEventArgs) ConfirmAbandonMigration()
        ConfirmBtns.Children.Add(BtnConfirmBack)
        ConfirmBtns.Children.Add(BtnConfirmAbandon)
        ConfirmMain.Children.Add(ConfirmBtns)

        Footer = New Grid With {.Margin = New Thickness(0, 12, 0, 0)}
        Footer.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
        Footer.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})
        Dim Btns As New StackPanel With {.Orientation = Orientation.Horizontal, .HorizontalAlignment = HorizontalAlignment.Right}
        Dim BtnSkip As New MyButton With {.Text = If(SecondChance, "不再提示", "跳过"), .Height = 30, .MinWidth = 84, .Margin = New Thickness(8, 0, 0, 0)}
        Dim BtnOpen As New MyButton With {.Text = "打开旧目录", .Height = 30, .MinWidth = 96, .Margin = New Thickness(8, 0, 0, 0)}
        BtnRun = New MyButton With {.Text = If(AutoDone, "完成", "迁移并进入"), .Height = 30, .MinWidth = 104, .Margin = New Thickness(8, 0, 0, 0), .ColorType = MyButton.ColorState.Highlight}
        If AutoDone Then
            '结果页：没有跳过与勾选，关掉即可；底部左侧另给「放弃迁移并重启」的次要操作
            BtnSkip.Visibility = Visibility.Collapsed
            MigrationDone = True
            LabResult.Visibility = Visibility.Visible
            Dim BtnAbandon As New MyButton With {.Text = "放弃迁移并重启", .Height = 30, .MinWidth = 120, .Margin = New Thickness(0, 0, 0, 0), .HorizontalAlignment = HorizontalAlignment.Left}
            AddHandler BtnAbandon.Click, Sub(sender As Object, e As Input.MouseButtonEventArgs)
                                             Logger.Info("[首次启动] 点击放弃迁移并重启")
                                             ShowAbandonConfirm()
                                         End Sub
            Dim LeftBtns As New StackPanel With {.Orientation = Orientation.Horizontal, .HorizontalAlignment = HorizontalAlignment.Left}
            LeftBtns.Children.Add(BtnAbandon)
            Grid.SetColumn(LeftBtns, 0)
            Footer.Children.Add(LeftBtns)
        ElseIf TargetItems.Count = 0 Then
            BtnRun.IsEnabled = False
        End If
        AddHandler BtnOpen.Click, Sub(sender As Object, e As Input.MouseButtonEventArgs) OpenLegacyFolder()
        AddHandler BtnRun.Click, Sub(sender As Object, e As Input.MouseButtonEventArgs)
                                            Logger.Info("[首次启动] 点击迁移/完成")
                                            RunMigration()
                                        End Sub
        AddHandler BtnSkip.Click, Sub(sender As Object, e As Input.MouseButtonEventArgs)
                                            SkipAndClose("点击跳过")
                                        End Sub
        Btns.Children.Add(BtnOpen)
        Btns.Children.Add(BtnSkip)
        Btns.Children.Add(BtnRun)
        Grid.SetColumn(Btns, 1)
        Footer.Children.Add(Btns)
        '按钮固定在窗口底部，不随内容滚动
        Grid.SetRow(Footer, 1)
        Layout.Children.Add(Footer)

        AddHandler MouseLeftButtonDown, Sub(sender As Object, e As Input.MouseButtonEventArgs)
                                            If IsInteractiveSource(e.OriginalSource) Then Return
                                            Try
                                                DragMove()
                                            Catch
                                            End Try
                                        End Sub
        'Esc = 跳过 / 返回，Enter = 迁移（方便键盘操作，也便于自动化验证）；放弃迁移必须明确点击确认
        AddHandler PreviewKeyDown, Sub(sender As Object, e As Input.KeyEventArgs)
                                       Select Case e.Key
                                           Case Input.Key.Escape
                                               e.Handled = True
                                               If Confirming Then
                                                   '确认页按 Esc 返回结果页，不做任何操作
                                                   HideAbandonConfirm()
                                               ElseIf MigrationDone Then
                                                   '结果页按 Esc 只是关闭，不算跳过
                                                   ModDialogFx.CloseAnimated(Me)
                                               Else
                                                   SkipAndClose("按下 Esc")
                                               End If
                                           Case Input.Key.Enter
                                               e.Handled = True
                                               If Confirming Then Return '确认放弃需要明确点击，避免误触回车
                                               RunMigration()
                                       End Select
                                   End Sub
        Content = Root
        '与内置弹窗一致的淡入动画 + 主窗口背景调暗
        ModDialogFx.RegisterDialog(Me, Root)
    End Sub

    ''' <summary>结果页用：把自动迁移的结果写进窗口。</summary>
    Public Sub SetAutoResult(Result As (Copied As Integer, Skipped As Integer, Failed As Integer))
        LabResult.Text = $"已自动迁移：复制 {Result.Copied} 项，跳过 {Result.Skipped} 项" &
                         If(Result.Failed > 0, $"，失败 {Result.Failed} 项（详见日志）", "") &
                         "。旧数据没有被删除或修改；迁移来的设置本次启动即生效。"
    End Sub

    ''' <summary>判断点击落点是否属于需要自己处理鼠标的控件。</summary>
    Private Function IsInteractiveSource(Source As Object) As Boolean
        Dim Node = TryCast(Source, DependencyObject)
        While Node IsNot Nothing
            '滚动容器不算：在内容区按下仍然可以拖动窗口，滚动条自己会处理点击
            If TypeOf Node Is MyButton OrElse TypeOf Node Is MyCheckBox OrElse TypeOf Node Is MyTextBox OrElse TypeOf Node Is MyComboBox Then
                Return True
            End If
            Node = VisualTreeHelper.GetParent(Node)
        End While
        Return False
    End Function
    Private Sub OpenLegacyFolder()
        Dim OldBase As String = Paths.Base & "PCL\"
        If Directory.Exists(OldBase) Then
            OpenExplorer(OldBase)
        Else
            OpenExplorer(Paths.Base)
        End If
    End Sub

    Private Sub SkipAndClose(Reason As String)
        Logger.Info($"[首次启动] {Reason}")
        _Skipped = True
        ModDialogFx.CloseAnimated(Me)
    End Sub

    Private Sub RunMigration()
        '迁移完成后同一个按钮改为关闭
        If MigrationDone Then
            ModDialogFx.CloseAnimated(Me)
            Return
        End If
        Dim Selected As New List(Of ModFirstRun.MigrateItem)
        For i = 0 To TargetItems.Count - 1
            If Boxes(i).Checked Then Selected.Add(TargetItems(i))
        Next
        If Selected.Count = 0 Then
            SkipAndClose("未勾选任何项目")
            Return
        End If
        BtnRun.IsEnabled = False
        LabResult.Visibility = Visibility.Visible
        LabResult.Text = "正在迁移，请稍候……"
        Try
            Dim Result = ModFirstRun.Run(Selected)
            MigrationDone = True
            LabResult.Text = $"迁移完成：复制 {Result.Copied} 项，跳过 {Result.Skipped} 项" &
                             If(Result.Failed > 0, $"，失败 {Result.Failed} 项（详见日志）", "") & "。设置将在下次启动时生效。"
            BtnRun.Text = "完成"
            BtnRun.IsEnabled = True
        Catch ex As Exception
            Logger.Error(ex, "迁移旧 PCL 数据失败", LogBehavior.Toast)
            LabResult.Text = "迁移失败：" & ex.Message
            BtnRun.IsEnabled = True
        End Try
    End Sub

    ''' <summary>结果页：切到「放弃迁移并重启」确认页。</summary>
    Private Sub ShowAbandonConfirm()
        If Not IsAutoDone Then Return
        Confirming = True
        LabConfirmError.Visibility = Visibility.Collapsed
        BtnConfirmAbandon.IsEnabled = True
        Scroller.Visibility = Visibility.Collapsed
        Footer.Visibility = Visibility.Collapsed
        ConfirmScroller.Visibility = Visibility.Visible
        ConfirmScroller.ScrollToHome()
    End Sub

    ''' <summary>确认页：返回结果页（不做任何修改）。</summary>
    Private Sub HideAbandonConfirm()
        Confirming = False
        ConfirmScroller.Visibility = Visibility.Collapsed
        Scroller.Visibility = Visibility.Visible
        Footer.Visibility = Visibility.Visible
    End Sub

    ''' <summary>确认页：写入待清理标记并重启启动器；重启失败时留在确认页并说明未做任何修改。</summary>
    Private Sub ConfirmAbandonMigration()
        If Not Confirming Then Return
        LabConfirmError.Visibility = Visibility.Collapsed
        BtnConfirmAbandon.IsEnabled = False
        If ModFirstRun.AbandonMigrationAndRestart() Then Return
        BtnConfirmAbandon.IsEnabled = True
        LabConfirmError.Text = "重启启动器失败：没有清理任何数据，刚才写入的标记也已撤销。请关闭启动器后重新打开再试。"
        LabConfirmError.Visibility = Visibility.Visible
    End Sub

End Class
