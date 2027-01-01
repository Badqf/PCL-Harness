Imports System.Collections.ObjectModel
Imports System.Text.RegularExpressions

Public Module ModModpack

    ''' <summary>
    ''' 插件调用时的静默模式：不弹任何对话框，按最保守的选项继续。
    ''' 3.11 起改成计数：PluginHost.InstallModpack 进入时 +1、结束时 -1，同一时间只允许一个插件安装，
    ''' 所以不会再出现两个任务互相把对方的状态复原成 False 的情况。
    ''' </summary>
    Private SilentScope As Integer

    ''' <summary>
    ''' 3.11：插件发起的整合包安装在这里串行化——第二个任务会等第一个装完再开始，不会交叉写实例目录。
    ''' </summary>
    Friend ReadOnly PluginInstallGate As New Object()

    ''' <summary>进入插件静默安装作用域，返回作用域序号（调试用）。</summary>
    Friend Function BeginSilentScope() As Integer
        Return Threading.Interlocked.Increment(SilentScope)
    End Function

    ''' <summary>离开插件静默安装作用域。</summary>
    Friend Sub EndSilentScope()
        Threading.Interlocked.Decrement(SilentScope)
    End Sub

    ''' <summary>当前是否有插件发起的静默安装正在进行。</summary>
    Friend ReadOnly Property InSilentScope As Boolean
        Get
            Return Threading.Volatile.Read(SilentScope) > 0
        End Get
    End Property

    ''' <summary>
    ''' 可选文件是否安装（3.10.15）。Selection 为 Nothing 时沿用旧行为：静默安装一律跳过，
    ''' 交互安装逐个弹窗询问；给了集合就只看集合，不弹窗。
    ''' </summary>
    Friend Function WantOptionalFile(Selection As ICollection(Of String), Key As String, Prompt As String) As Boolean
        If Selection IsNot Nothing Then Return Selection.Contains(Key)
        If InSilentScope Then Return False
        Return MyMsgBox(Prompt, "下载可选文件", "是", "否") <> 2
    End Function

    '触发整合包安装的外部接口
    ''' <summary>
    ''' 弹窗要求选择一个整合包文件并进行安装。
    ''' </summary>
    Public Sub ModpackInstall()
        Dim File As String = Dialogs.SelectFile("选择整合包压缩文件", False, filter:={({"rar", "zip", "mrpack"}, "整合包文件")}).FirstOrDefault() '选择整合包文件
        If String.IsNullOrEmpty(File) Then Return
        RunInThread(
        Sub()
            Try
                ModpackInstall(File)
            Catch ex As Exception
                ex.ThrowIfCanceled()
                Logger.Error(ex, "手动安装整合包失败", LogBehavior.Alert)
            End Try
        End Sub)
    End Sub
    ''' <summary>
    ''' 构建并启动安装给定的整合包文件的加载器，并返回该加载器。若失败则抛出异常。
    ''' 必须在工作线程执行。
    ''' </summary>
    Public Function ModpackInstall(File As String, Optional InstanceName As String = Nothing, Optional Logo As String = Nothing,
                                  Optional OptionalFiles As ICollection(Of String) = Nothing) As LoaderCombo(Of String)
        Logger.Info($"整合包安装请求：{If(File, "null")}")
        Dim Archive As ZipArchive = Nothing
        Dim ArchiveBaseFolder As String = ""
        Try
            '字符校验
            Dim TargetFolder As String = $"{McFolderSelected}versions\{InstanceName}\"
            If TargetFolder.Contains("!") OrElse TargetFolder.Contains(";") Then Hint("游戏路径中不能含有感叹号或分号：" & TargetFolder, HintType.Red) : Throw New OperationCanceledException
            '获取整合包种类与关键 Json
            Dim PackType As Integer = -1
            Try
                Archive = FileUtils.OpenZip(File)
                '从根目录判断整合包类型
                If Archive.GetEntry("mcbbs.packmeta") IsNot Nothing Then PackType = 3 : Exit Try 'MCBBS 整合包（优先于 manifest.json 判断）
                If Archive.GetEntry("mmc-pack.json") IsNot Nothing Then PackType = 2 : Exit Try 'MMC 整合包（优先于 manifest.json 判断，#4194）
                If Archive.GetEntry("modrinth.index.json") IsNot Nothing Then PackType = 4 : Exit Try 'Modrinth 整合包
                If Archive.GetEntry("manifest.json") IsNot Nothing Then
                    Dim Json As JObject = Archive.GetEntry("manifest.json").Open().ReadString(Encoding.UTF8).DeserializeJson()
                    If Json("addons") Is Nothing Then
                        PackType = 0 : Exit Try 'CurseForge 整合包
                    Else
                        PackType = 3 : Exit Try 'MCBBS 整合包
                    End If
                End If
                If Archive.GetEntry("modpack.json") IsNot Nothing Then PackType = 1 : Exit Try 'HMCL 整合包
                If Archive.GetEntry("modpack.zip") IsNot Nothing OrElse Archive.GetEntry("modpack.mrpack") IsNot Nothing Then PackType = 9 : Exit Try '带启动器的压缩包
                '从一级目录判断整合包类型
                For Each Entry In Archive.Entries
                    Dim PathSplits As String() = Entry.FullName.Split("/")
                    ArchiveBaseFolder = PathSplits(0) & "/"
                    '确定为一级目录下
                    If PathSplits.Count <> 2 Then Continue For
                    '判断是否为关键文件
                    If PathSplits(1) = "mcbbs.packmeta" Then PackType = 3 : Exit Try 'MCBBS 整合包（优先于 manifest.json 判断）
                    If PathSplits(1) = "mmc-pack.json" Then PackType = 2 : Exit Try 'MMC 整合包（优先于 manifest.json 判断，#4194）
                    If PathSplits(1) = "modrinth.index.json" Then PackType = 4 : Exit Try 'Modrinth 整合包
                    If PathSplits(1) = "manifest.json" Then
                        Dim Json As JObject = Entry.Open().ReadString(Encoding.UTF8).DeserializeJson()
                        If Json("addons") Is Nothing Then
                            PackType = 0 : Exit Try 'CurseForge 整合包
                        Else
                            PackType = 3 : ArchiveBaseFolder = "overrides/" : Exit Try 'MCBBS 整合包
                        End If
                    End If
                    If PathSplits(1) = "modpack.json" Then PackType = 1 : Exit Try 'HMCL 整合包
                    If PathSplits(1) = "modpack.zip" OrElse PathSplits(1) = "modpack.mrpack" Then PackType = 9 : Exit Try '带启动器的压缩包
                Next
            Catch ex As Exception
                If ex.GetDisplay(True).Contains("Error.WinIOError") Then
                    Throw New Exception("打开整合包文件失败", ex)
                ElseIf PathUtils.GetExtension(File) = "rar" Then
                    Throw New Exception("PCL 无法处理 rar 格式的压缩包，请在解压后重新压缩为 zip 格式再试", ex)
                Else
                    Throw New Exception("打开整合包文件失败，文件可能损坏或为不支持的压缩包格式", ex)
                End If
            End Try
            '执行对应的安装方法
            '安装失败时把这次新建的实例目录清掉，避免留下打不开的半成品
            Dim VersionsRoot As String = PathUtils.AddSlashSuffix(Path.Combine(McFolderSelected, "versions"))
            Dim InstallStartedAt As Date = Date.Now
            Dim ExistingVersions As New List(Of String)
            If DirectoryUtils.Exists(VersionsRoot) Then
                For Each Folder In IO.Directory.GetDirectories(VersionsRoot)
                    ExistingVersions.Add(IO.Path.GetFileName(Folder).ToLowerInvariant())
                Next
            End If
            Try
                Select Case PackType
                    Case 0
                        Logger.Info("整合包种类：CurseForge")
                        Return InstallPackCurseForge(File, Archive, ArchiveBaseFolder, InstanceName, Logo, OptionalFiles)
                    Case 1
                        Logger.Info("整合包种类：HMCL")
                        Return InstallPackHMCL(File, Archive, ArchiveBaseFolder)
                    Case 2
                        Logger.Info("整合包种类：MMC")
                        Return InstallPackMMC(File, Archive, ArchiveBaseFolder, InstanceName)
                    Case 3
                        Logger.Info("整合包种类：MCBBS")
                        Return InstallPackMCBBS(File, Archive, ArchiveBaseFolder, InstanceName)
                    Case 4
                        Logger.Info("整合包种类：Modrinth")
                        Return InstallPackModrinth(File, Archive, ArchiveBaseFolder, InstanceName, Logo, OptionalFiles)
                    Case 9
                        Logger.Info("整合包种类：带启动器的压缩包")
                        Return InstallPackLauncherPack(File, Archive, ArchiveBaseFolder)
                    Case Else
                        Logger.Info("整合包种类：未能识别，假定为压缩包")
                        Return InstallPackCompress(File, Archive)
                End Select
            Catch
                CleanupIncompleteVersions(VersionsRoot, ExistingVersions, InstallStartedAt)
                Throw
            End Try
        Finally
            If Archive IsNot Nothing Then Archive.Dispose()
        End Try
    End Function

    Private Sub ExtractModpackFiles(InstallTemp As String, FileAddress As String, Optional c As CancellationToken = Nothing, Optional p As ProgressProvider = Nothing)
        '先自己扫一遍条目：运行库虽然会拦住越界路径，但报的是框架原文，
        '而且那时实例目录已经建好了。提前拒绝能给出看得懂的原因，也省掉后续清理。
        AssertModpackEntriesSafe(FileAddress)
        DirectoryUtils.Delete(InstallTemp)
        c.ThrowIfCancellationRequested()
        Try
            FileUtils.ExtractToDirectory(FileAddress, InstallTemp, c, p)
        Catch ex As Exception
            DirectoryUtils.Delete(InstallTemp)
            If TypeOf ex Is IO.InvalidDataException Then Throw New Exception($"整合包内含有非法路径，已拒绝安装：{IO.Path.GetFileName(FileAddress)}", ex)
            Throw
        End Try
    End Sub
    ''' <summary>
    ''' 清理安装失败后残留的实例目录。只删本次调用新建的，绝不碰用户原有实例。
    ''' </summary>
    Private Sub CleanupIncompleteVersions(VersionsRoot As String, Existing As List(Of String), InstallStartedAt As Date)
        Try
            If Not DirectoryUtils.Exists(VersionsRoot) Then Return
            For Each Folder In IO.Directory.GetDirectories(VersionsRoot)
                Dim Name As String = IO.Path.GetFileName(Folder).ToLowerInvariant()
                If Existing.Contains(Name) Then Continue For
                '双保险：早于本次安装创建的目录一律不碰，哪怕快照漏了它
                Try
                    If IO.Directory.GetCreationTime(Folder) < InstallStartedAt.AddSeconds(-2) Then Continue For
                Catch
                End Try
                Logger.Warn($"整合包安装失败，清理未完成的实例：{Folder}")
                Try
                    DirectoryUtils.Delete(Folder, True)
                Catch ex As Exception
                    Logger.Warn($"清理未完成的实例失败：{ex.Message}")
                End Try
            Next
        Catch ex As Exception
            Logger.Warn($"清理未完成的实例时出错：{ex.Message}")
        End Try
    End Sub
    ''' <summary>
    ''' 预扫压缩包条目，拒绝绝对路径、盘符与 .. 段落，避免把文件写到解压目标之外。
    ''' </summary>
    Private Sub AssertModpackEntriesSafe(FileAddress As String)
        Try
            Using Zip = IO.Compression.ZipFile.OpenRead(FileAddress)
                For Each Entry In Zip.Entries
                    Dim Name As String = Entry.FullName
                    If String.IsNullOrWhiteSpace(Name) Then Continue For
                    Dim Normalized As String = Name.Replace("\"c, "/"c)
                    If Normalized.StartsWith("/") OrElse Name.Contains(":") Then Throw New Exception($"整合包内含有非法路径，已拒绝安装：{Name}")
                    For Each Part In Normalized.Split("/"c)
                        If Part = ".." Then Throw New Exception($"整合包内含有非法路径，已拒绝安装：{Name}")
                    Next
                Next
            End Using
        Catch ex As IO.InvalidDataException
            '不是合法 zip（损坏、分卷或不支持的格式），交给调用方按原有错误处理
            Throw New Exception("打开整合包文件失败，文件可能损坏或为不支持的压缩包格式", ex)
        End Try
    End Sub
    ''' <summary>
    ''' 从整合包的 override 目录复制文件，同时设置 PCL 的配置文件与版本隔离。
    ''' 对路径末尾是否为 \ 没有要求。
    ''' </summary>
    Private Sub CopyOverrideDirectory(OverridesFolder As String, VersionFolder As String, Loader As LoaderBase)
        OverridesFolder = PathUtils.AddSlashSuffix(OverridesFolder)
        VersionFolder = PathUtils.AddSlashSuffix(VersionFolder)
        '复制文件
        If DirectoryUtils.Exists(OverridesFolder) Then
            Logger.Info($"处理整合包覆写文件夹：{OverridesFolder} → {VersionFolder}")
            DirectoryUtils.Copy(OverridesFolder, VersionFolder)
        Else
            Logger.Info($"整合包中没有覆写文件夹：{OverridesFolder}")
        End If
        '设置 ini
        Dim OverridesIni As String = $"{OverridesFolder}PCL\Setup.ini"
        Dim VersionIni As String = $"{VersionFolder}PCL\Setup.ini"
        If FileUtils.Exists(OverridesIni) Then
            WriteIni(OverridesIni, "VersionArgumentIndie", 1) '开启版本隔离
            WriteIni(OverridesIni, "VersionArgumentIndieV2", True)
            WriteIni(OverridesIni, "IsStar", False)
            FileUtils.Copy(OverridesIni, VersionIni) '覆写已有的 ini
        Else
            WriteIni(VersionIni, "VersionArgumentIndie", 1) '开启版本隔离
            WriteIni(VersionIni, "VersionArgumentIndieV2", True)
        End If
        IniClearCache(VersionIni) '重置缓存，避免被安装过程中写入的 ini 覆盖
    End Sub
    ''' <summary>
    ''' 弹窗提示整合包中存在不兼容的加载器。
    ''' 如果取消，则抛出 CancelledException。
    ''' </summary>
    Private Sub NotifyIncompatibleLoader(LoaderName As String)
        If InSilentScope Then
            Logger.Warn($"整合包中存在不兼容的加载器：{LoaderName}，插件静默安装时已跳过")
            Return
        End If
        If MyMsgBox($"整合包中存在不兼容的加载器：{LoaderName}{vbCrLf}如果你知道如何手动安装它，可以先选择跳过，然后在整合包下载结束后手动安装。",
            "不兼容的加载器", "取消", $"不安装 {LoaderName} 并继续") = 1 Then Throw New OperationCanceledException
    End Sub

    ''' <summary>
    ''' 获取安装整合包时使用的版本名。
    ''' </summary>
    ''' <param name="AlwaysAsk">版本名可用时是否也弹窗确认。</param>
    Public Function GetModpackInstanceName(InstanceName As String, Optional AlwaysAsk As Boolean = False) As String
        Dim Folder = McFolderSelected & "versions"
        Dim Prompt As String = ""
        If New ValidateFolderName().Validate(InstanceName) = "" Then
            Dim AvailableName = PathUtils.GetLastPart(PathUtils.GetNonConflictingPath(Path.Combine(Folder, InstanceName)))
            If AvailableName <> InstanceName Then
                Prompt = "版本名称重复，请确认新名称"
                InstanceName = AvailableName
            ElseIf Not AlwaysAsk Then
                Return InstanceName
            End If
        End If
        InstanceName = MyMsgBoxInput("输入版本名称", Prompt, InstanceName, New Collection(Of Validate) From {New ValidateFolderName(Folder)})
        If String.IsNullOrEmpty(InstanceName) Then Throw New OperationCanceledException
        Return InstanceName
    End Function

#Region "不同类型整合包的安装方法"

    'CurseForge
    Private Function InstallPackCurseForge(FileAddress As String, Archive As ZipArchive, ArchiveBaseFolder As String,
                                           Optional InstanceName As String = Nothing, Optional Logo As String = Nothing,
                                           Optional OptionalFiles As ICollection(Of String) = Nothing) As LoaderCombo(Of String)

        '读取 Json 文件
        Dim Json As JObject
        Try
            Json = Archive.GetEntry(ArchiveBaseFolder & "manifest.json").Open().ReadString().DeserializeJson()
        Catch ex As Exception
            Throw New Exception("CurseForge 整合包安装信息存在问题", ex)
        End Try
        If Json("minecraft") Is Nothing OrElse Json("minecraft")("version") Is Nothing Then Throw New Exception("CurseForge 整合包未提供 Minecraft 版本信息")

        '获取版本名
        If InstanceName Is Nothing Then
            InstanceName = If(Json("name"), "")
            Dim Validate As New ValidateFolderName(McFolderSelected & "versions")
            If Validate.Validate(InstanceName) <> "" Then InstanceName = ""
            If InSilentScope Then Throw New Exception("整合包没有提供合法的实例名，请在 Options.InstanceName 里指定一个")
        If InstanceName = "" Then InstanceName = MyMsgBoxInput("输入版本名称", "", "", New Collection(Of Validate) From {Validate})
            If String.IsNullOrEmpty(InstanceName) Then Throw New OperationCanceledException
        End If
        Dim VersionFolder As String = PathUtils.AddSlashSuffix(Path.Combine(McFolderSelected, "versions", InstanceName) & "\")

        '获取 Mod API 版本信息
        Dim TargetVersion As New McVersion(Json("minecraft")("version").ToString)
        For Each Entry In If(Json("minecraft")("modLoaders"), {})
            Dim Id As String = If(Entry("id"), "").ToString.Lower
            If Id.StartsWithF("forge-") Then
                'Forge 指定
                If Id.Contains("recommended") Then Throw New Exception("该整合包版本过老，已不支持进行安装！")
                Logger.Info($"整合包 Forge 版本：{Id}")
                TargetVersion.ModLoaderVersions(ModLoaders.Forge) = Id.Replace("forge-", "")
            ElseIf Id.StartsWithF("neoforge-") Then
                'NeoForge 指定
                Logger.Info($"整合包 NeoForge 版本：{Id}")
                TargetVersion.ModLoaderVersions(ModLoaders.NeoForge) = Id.Replace("neoforge-", "")
            ElseIf Id.StartsWithF("fabric-") Then
                'Fabric 指定
                Logger.Info($"整合包 Fabric 版本：{Id}")
                TargetVersion.ModLoaderVersions(ModLoaders.Fabric) = Id.Replace("fabric-", "")
            ElseIf Id.StartsWithF("quilt-") Then
                'Quilt 指定
                Logger.Info($"整合包 Quilt 版本：{Id}")
                TargetVersion.ModLoaderVersions(ModLoaders.Quilt) = Id.Replace("quilt-", "")
            Else
                NotifyIncompatibleLoader(Id)
            End If
        Next
        '解压
        Dim InstallTemp As String = RequestTaskTempFolder()
        Dim InstallLoaders As New List(Of LoaderBase)
        Dim OverrideHome As String = If(Json("overrides"), "")
        If OverrideHome <> "" Then
            Dim OverridesFolder As String = InstallTemp & ArchiveBaseFolder & If(OverrideHome = "." OrElse OverrideHome = "./", "", OverrideHome) '#5613
            If Not PathUtils.IsParentOf(InstallTemp, OverridesFolder) Then Throw New Exception("整合包的 overrides 路径超出了解压目录，请向整合包作者反馈此问题！")
            InstallLoaders.Add(New LoaderTask(Of String, Integer)("解压整合包文件",
            Sub(Task As LoaderTask(Of String, Integer))
                ExtractModpackFiles(InstallTemp, FileAddress, Task.CreateCancellationToken(), Task.CreateSyncProgressProvider(ToPercentage:=0.6))
                CopyOverrideDirectory(OverridesFolder, VersionFolder, Task)
            End Sub) With {
            .ProgressWeight = FileUtils.GetInfo(FileAddress).Length / 1024 / 1024 / 6, .Block = False}) '每 6M 需要 1s
        End If
        '获取 Mod 列表
        Dim ModList As New List(Of Integer)
        Dim ModOptionalList As New List(Of Integer)
        For Each ModEntry In If(Json("files"), {})
            If ModEntry("projectID") Is Nothing OrElse ModEntry("fileID") Is Nothing Then
                Hint("某项 Mod 缺少必要信息，已跳过：" & ModEntry.ToString)
                Continue For
            End If
            ModList.Add(ModEntry("fileID"))
            If ModEntry("required") IsNot Nothing AndAlso Not ModEntry("required").ToObject(Of Boolean) Then ModOptionalList.Add(ModEntry("fileID"))
        Next
        If ModList.Any Then
            Dim ModDownloadLoaders As New List(Of LoaderBase)
            '获取 Mod 下载信息
            ModDownloadLoaders.Add(New LoaderTask(Of Integer, JArray)("获取 Mod 下载信息",
            Sub(Task As LoaderTask(Of Integer, JArray))
                Task.Output = DlModRequest("https://api.curseforge.com/v1/mods/files", HttpMethod.Post, "{""fileIds"": [" & ModList.Join(",") & "]}", "application/json")("data")
                If ModList.Count = Task.Output.Count Then Return
                '如果文件已被删除，则 API 会跳过那一项，导致返回的列表数量小于请求的数量。后面的都是对此的错误处理。
                '获取缺失的 fileId 列表
                Dim MissingIds = ModList.Except(Task.Output.Select(Function(j) j("id").ToObject(Of Integer))).ToList
                Logger.Info($"缺失的 fileIds：{MissingIds.Join("、")}")
                '将 fileId 映射到 projectId
                Dim Missings = MissingIds.Select(Of (ProjectId As Integer, FileId As Integer))(
                    Function(id) (CType(Json("files").AsEnumerable.First(Function(f) f("fileID").ToObject(Of Integer) = id), JObject)("projectID").ToObject(Of Integer), id)).ToList
                Logger.Info($"缺失项：{Missings.Join("、")}")
                '尝试获取对应的工程信息
                Dim Projects As New List(Of ResourceProject)
                Try
                    Projects = ResourceProject.FromProjectIds(Missings.Select(Function(e) e.ProjectId.ToString), ResourcePlatforms.CurseForge).ToList
                Catch ex As Exception
                    Logger.Warn(ex, "获取缺失的工程信息失败")
                End Try
                Dim MissingDesc As New List(Of String)
                For Each Missing In Missings
                    Dim Project = Projects.FirstOrDefault(Function(p) p.Id = Missing.ProjectId)
                    If Project Is Nothing Then
                        MissingDesc.Add($"未知 CurseForge 项目 (项目 ID {Missing.ProjectId}，文件 ID {Missing.FileId})")
                    Else
                        MissingDesc.Add($"{Project.TranslatedName} (文件 ID {Missing.FileId})")
                    End If
                Next
                If Not InSilentScope Then
                    If MyMsgBox($"未找到该整合包所需的以下内容，它们可能已被原作者删除：{vbCrLf}- {MissingDesc.Join(vbCrLf + "- ")}{vbCrLf}{vbCrLf}是否继续安装？缺失这些内容可能导致整合包出现异常！",
                        "整合包内容缺失", "继续", "取消", IsWarn:=True) = 2 Then
                        Task.Cancel()
                    End If
                Else
                    Logger.Warn($"插件静默安装：整合包缺少 {MissingDesc.Count} 项内容，继续安装")
                End If
            End Sub) With {.ProgressWeight = ModList.Count / 10}) '每 10 Mod 需要 1s
            '构造 NetFile
            ModDownloadLoaders.Add(New LoaderTask(Of JArray, List(Of NetFile))("构造 Mod 下载信息",
            Sub(Task As LoaderTask(Of JArray, List(Of NetFile)))
                Dim FileList As New Dictionary(Of Integer, NetFile)
                For Each ModJson In Task.Input
                    Dim Id As Integer = ModJson("id").ToObject(Of Integer)
                    '跳过重复的 Mod（疑似 CurseForge Bug）
                    If FileList.ContainsKey(Id) Then Continue For
                    '可选 Mod 提示
                    If ModOptionalList.Contains(Id) Then
                        If Not WantOptionalFile(OptionalFiles, Id.ToString, "是否要下载整合包中的可选文件 " & ModJson("fileName").ToString & "？") Then Continue For
                    End If
                    '根据 modules 和文件名后缀判断资源类型
                    Dim TargetFolder As String, Type As ResourceTypes
                    If ModJson("modules").Any Then 'modules 可能返回 null（#1006）
                        Dim ModuleNames = CType(ModJson("modules"), JArray).Select(Function(l) l("name").ToString).ToList
                        If ModuleNames.Contains("META-INF") OrElse ModuleNames.Contains("mcmod.info") OrElse ModuleNames.Contains("fabric.mod.json") OrElse
                            ModJson?("fileName")?.ToString.EndsWithF(".jar", True) Then
                            TargetFolder = "mods" : Type = ResourceTypes.Mod
                        ElseIf ModuleNames.Contains("pack.mcmeta") Then
                            TargetFolder = "resourcepacks" : Type = ResourceTypes.ResourcePack
                        ElseIf ModuleNames.Contains("shaders") Then
                            TargetFolder = "shaderpacks" : Type = ResourceTypes.Shader
                        Else
                            TargetFolder = "saves" : Type = ResourceTypes.Map
                        End If
                    Else
                        TargetFolder = "mods" : Type = ResourceTypes.Mod
                    End If
                    '建立 CompFile
                    Dim File = ResourceVersion.FromPlatformJson(ModJson, Type)
                    If Not File.DownloadAvailable Then Continue For
                    '实际的添加
                    FileList.Add(Id, File.ToNetFile(PathUtils.AddSlashSuffix(Path.Combine(VersionFolder, TargetFolder)),
                        ResourceVersion.DownloadReason.ModPack, TargetVersion.VanillaName, TargetVersion.ModLoaders))
                    Task.Progress += 1 / (1 + ModList.Count)
                Next
                Task.Output = FileList.Values.ToList
            End Sub) With {.ProgressWeight = ModList.Count / 200, .Show = False}) '每 200 Mod 需要 1s
            '下载 Mod 文件
            ModDownloadLoaders.Add(New LoaderDownload("下载 Mod", New List(Of NetFile)) With {.ProgressWeight = ModList.Count * 1.5}) '每个 Mod 需要 1.5s
            '构造加载器
            InstallLoaders.Add(New LoaderCombo(Of Integer)("下载 Mod（主加载器）", ModDownloadLoaders) With
                {.Show = False, .ProgressWeight = ModDownloadLoaders.Sum(Function(l) l.ProgressWeight)})
        End If

        '构造加载器
        Dim Target As New McComponents(TargetVersion.VanillaName, TargetVersion.ModLoaderVersions)
        Dim MergeLoaders = McInstallLoadersGet(New McInstallRequest With {
            .NewInstanceName = InstanceName, .InstanceFolder = VersionFolder, .Components = Target})
        '构造总加载器
        Dim Loaders As New List(Of LoaderBase)
        Loaders.Add(New LoaderCombo(Of String)("整合包安装", InstallLoaders) With {.Show = False, .Block = False, .ProgressWeight = InstallLoaders.Sum(Function(l) l.ProgressWeight)})
        Loaders.Add(New LoaderCombo(Of String)("游戏安装", MergeLoaders) With {.Show = False, .ProgressWeight = MergeLoaders.Sum(Function(l) l.ProgressWeight)})
        Loaders.Add(New LoaderTask(Of String, String)("最终整理文件",
        Sub(Task As LoaderTask(Of String, String))
            '设置图标
            If Logo IsNot Nothing AndAlso FileUtils.Exists(Logo) Then
                FileUtils.Copy(Logo, VersionFolder & "PCL\Logo.png")
                WriteIni(VersionFolder & "PCL\Setup.ini", "Logo", "PCL\Logo.png")
                WriteIni(VersionFolder & "PCL\Setup.ini", "LogoCustom", "True")
                Logger.Info($"已设置整合包 Logo：{Logo}")
            End If
            '解压地图文件
            Dim SaveFolder As String = $"{VersionFolder}saves\"
            For Each MapFile In DirectoryUtils.EnumerateFiles(SaveFolder, searchPattern:="*.zip")
                FileUtils.ExtractToDirectory(MapFile, SaveFolder, Task.CreateCancellationToken())
                FileUtils.Delete(MapFile)
            Next
            '删除原始整合包文件
            For Each FileToDelete As String In {VersionFolder & "原始整合包.zip", VersionFolder & "原始整合包.mrpack"}
                If FileUtils.Exists(FileToDelete) Then
                    Logger.Info($"删除原始整合包文件：{FileToDelete}")
                    FileUtils.Delete(FileToDelete)
                End If
            Next
            If FileUtils.Exists(FileAddress) AndAlso PathUtils.GetFileNameWithoutExtension(FileAddress) = "modpack" Then
                Logger.Info($"删除安装整合包文件：{FileAddress}")
                FileUtils.Delete(FileAddress)
            End If
        End Sub) With {.ProgressWeight = 0.1, .Show = False})

        '重复任务检查
        Dim LoaderName As String = "CurseForge 整合包安装：" & InstanceName & " "
        If LoaderTaskbar.Any(Function(l) l.Name = LoaderName) Then
            Hint("该整合包正在安装中！", HintType.Red)
            Throw New OperationCanceledException
        End If

        '启动
        Dim Loader As New LoaderCombo(Of String)(LoaderName, Loaders) With {.OnStateChanged = AddressOf McInstallState}
        Loader.Start(VersionFolder)
        LoaderTaskbarAdd(Loader)
        FrmMain.BtnExtraDownload.ShowRefresh()
        Return Loader
    End Function

    'Modrinth
    Private Function InstallPackModrinth(FileAddress As String, Archive As ZipArchive, ArchiveBaseFolder As String, Optional InstanceName As String = Nothing, Optional Logo As String = Nothing,
                                   Optional OptionalFiles As ICollection(Of String) = Nothing) As LoaderCombo(Of String)

        '读取 Json 文件
        Dim Json As JObject
        Try
            Json = Archive.GetEntry(ArchiveBaseFolder & "modrinth.index.json").Open().ReadString().DeserializeJson()
        Catch ex As Exception
            Throw New Exception("Modrinth 整合包安装信息存在问题", ex)
        End Try
        If Json("dependencies") Is Nothing OrElse Json("dependencies")("minecraft") Is Nothing Then Throw New Exception("Modrinth 整合包未提供 Minecraft 版本信息")
        '获取 Mod API 版本信息
        'TODO: 改为使用类似 InstallPackMMC 中，一个版本名一个字典的方式来存储它，不要用 Unknown
        Dim TargetVersion As New McVersion("Unknown")
        For Each Entry As JProperty In If(Json("dependencies"), {})
            Select Case Entry.Name.Lower
                Case "minecraft"
                    TargetVersion.VanillaName = Entry.Value.ToString
                Case "forge" 'eg. 14.23.5.2859 / 1.19-41.1.0
                    TargetVersion.ModLoaderVersions(ModLoaders.Forge) = Entry.Value.ToString
                    Logger.Info($"整合包 Forge 版本：{TargetVersion.ModLoaderVersions(ModLoaders.Forge)}")
                Case "neoforge", "neo-forge" 'eg. 20.6.98-beta
                    TargetVersion.ModLoaderVersions(ModLoaders.NeoForge) = Entry.Value.ToString
                    Logger.Info($"整合包 NeoForge 版本：{TargetVersion.ModLoaderVersions(ModLoaders.NeoForge)}")
                Case "fabric-loader" 'eg. 0.14.14
                    TargetVersion.ModLoaderVersions(ModLoaders.Fabric) = Entry.Value.ToString
                    Logger.Info($"整合包 Fabric 版本：{TargetVersion.ModLoaderVersions(ModLoaders.Fabric)}")
                Case "quilt-loader" 'eg. 0.26.4
                    TargetVersion.ModLoaderVersions(ModLoaders.Quilt) = Entry.Value.ToString
                    Logger.Info($"整合包 Quilt 版本：{TargetVersion.ModLoaderVersions(ModLoaders.Quilt)}")
                Case Else
                    NotifyIncompatibleLoader(Entry.Name)
            End Select
        Next
        '获取版本名
        If InstanceName Is Nothing Then
            InstanceName = If(Json("name"), "")
            Dim Validate As New ValidateFolderName(McFolderSelected & "versions")
            If Validate.Validate(InstanceName) <> "" Then InstanceName = ""
            If InSilentScope Then Throw New Exception("整合包没有提供合法的实例名，请在 Options.InstanceName 里指定一个")
        If InstanceName = "" Then InstanceName = MyMsgBoxInput("输入版本名称", "", "", New Collection(Of Validate) From {Validate})
            If String.IsNullOrEmpty(InstanceName) Then Throw New OperationCanceledException
        End If
        Dim VersionFolder As String = Path.Combine(McFolderSelected, "versions", InstanceName) & "\"
        '解压
        Dim InstallTemp As String = RequestTaskTempFolder()
        Dim InstallLoaders As New List(Of LoaderBase)
        InstallLoaders.Add(New LoaderTask(Of String, Integer)("解压整合包文件",
        Sub(Task As LoaderTask(Of String, Integer))
            ExtractModpackFiles(InstallTemp, FileAddress, Task.CreateCancellationToken(), Task.CreateSyncProgressProvider(ToPercentage:=0.5))
            CopyOverrideDirectory(InstallTemp & ArchiveBaseFolder & "overrides", VersionFolder, Task)
            CopyOverrideDirectory(InstallTemp & ArchiveBaseFolder & "client-overrides", VersionFolder, Task)
        End Sub) With {.ProgressWeight = FileUtils.GetInfo(FileAddress).Length / 1024 / 1024 / 6, .Block = False}) '每 6M 需要 1s
        '获取下载文件列表
        Dim FileList As New List(Of NetFile)
        For Each File In If(Json("files"), {})
            '检查是否需要该文件
            If File("env") IsNot Nothing Then
                Select Case File("env")("client").ToString
                    Case "optional"
                        If Not WantOptionalFile(OptionalFiles, File("path").ToString, "是否要下载可选文件 " & PathUtils.GetLastPart(File("path").ToString) & "？") Then Continue For
                    Case "unsupported"
                        Continue For
                End Select
            End If
            '添加下载文件
            Dim Urls = File("downloads").SelectMany(Function(t) ResourceVersion.ParseCurseForgeDownloadUrls(t.ToString)).ToList
            Urls.AddRange(Urls.Select(Function(u) DlSourceModGet(u)).ToList)
            Urls = ResourceVersion.ParseModrinthTrackArguments(Urls,
                ResourceVersion.DownloadReason.ModPack, TargetVersion.VanillaName, TargetVersion.ModLoaders).ToList 'Modrinth 来源追踪信息
            Urls = Urls.Distinct.ToList()
            Dim TargetPath As String = Path.Combine(VersionFolder, File("path").ToString().TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            If Not PathUtils.IsParentOf(VersionFolder, TargetPath) Then
                MyMsgBox($"整合包的文件路径超出了版本文件夹，请向整合包作者反馈此问题！{vbCrLf}目标：{Path.GetFullPath(TargetPath)}{vbCrLf}错误的文件：{TargetPath}", "文件路径校验失败", IsWarn:=True)
                Throw New OperationCanceledException
            End If
            FileList.Add(New NetFile(Urls, TargetPath,
                New FileChecker With {.Hash = File("hashes")("sha1").ToString}, True)) 'Modrinth 整合包不应校验文件大小（他们官方自己说的）
        Next
        If FileList.Any Then
            InstallLoaders.Add(New LoaderDownload("下载额外文件", FileList) With {.ProgressWeight = FileList.Count * 1.5}) '每个 Mod 需要 1.5s
        End If

        '构造加载器
        Dim Target As New McComponents(TargetVersion.VanillaName, TargetVersion.ModLoaderVersions)
        Dim MergeLoaders = McInstallLoadersGet(New McInstallRequest With {
            .NewInstanceName = InstanceName, .InstanceFolder = VersionFolder,
            .Components = Target})
        '构造总加载器
        Dim Loaders As New List(Of LoaderBase)
        Loaders.Add(New LoaderCombo(Of String)("整合包安装", InstallLoaders) With {.Show = False, .Block = False, .ProgressWeight = InstallLoaders.Sum(Function(l) l.ProgressWeight)})
        Loaders.Add(New LoaderCombo(Of String)("游戏安装", MergeLoaders) With {.Show = False, .ProgressWeight = MergeLoaders.Sum(Function(l) l.ProgressWeight)})
        Loaders.Add(New LoaderTask(Of String, String)("最终整理文件",
        Sub(Task As LoaderTask(Of String, String))
            '设置图标
            If Logo IsNot Nothing AndAlso FileUtils.Exists(Logo) Then
                FileUtils.Copy(Logo, VersionFolder & "PCL\Logo.png")
                WriteIni(VersionFolder & "PCL\Setup.ini", "Logo", "PCL\Logo.png")
                WriteIni(VersionFolder & "PCL\Setup.ini", "LogoCustom", "True")
                Logger.Info($"已设置整合包 Logo：{Logo}")
            End If
            '删除原始整合包文件
            For Each FileToDelete As String In {VersionFolder & "原始整合包.zip", VersionFolder & "原始整合包.mrpack"}
                If FileUtils.Exists(FileToDelete) Then
                    Logger.Info($"删除原始整合包文件：{FileToDelete}")
                    FileUtils.Delete(FileToDelete)
                End If
            Next
            If FileUtils.Exists(FileAddress) AndAlso PathUtils.GetFileNameWithoutExtension(FileAddress) = "modpack" Then
                Logger.Info($"删除安装整合包文件：{FileAddress}")
                FileUtils.Delete(FileAddress)
            End If
        End Sub) With {.ProgressWeight = 0.1, .Show = False})

        '重复任务检查
        Dim LoaderName As String = $"Modrinth 整合包安装：{InstanceName} "
        If LoaderTaskbar.Any(Function(l) l.Name = LoaderName) Then
            Hint("该整合包正在安装中！", HintType.Red)
            Throw New OperationCanceledException
        End If

        '启动
        Dim Loader As New LoaderCombo(Of String)(LoaderName, Loaders) With {.OnStateChanged = AddressOf McInstallState}
        Loader.Start(VersionFolder)
        LoaderTaskbarAdd(Loader)
        FrmMain.BtnExtraDownload.ShowRefresh()
        Return Loader
    End Function

    'HMCL
    Private Function InstallPackHMCL(FileAddress As String, Archive As ZipArchive, ArchiveBaseFolder As String) As LoaderCombo(Of String)
        '读取 Json 文件
        Dim Json As JObject
        Try
            Json = Archive.GetEntry(ArchiveBaseFolder & "modpack.json").Open().ReadString(Encoding.UTF8).DeserializeJson()
        Catch ex As Exception
            Throw New Exception("HMCL 整合包安装信息存在问题", ex)
        End Try
        '获取版本名
        Dim InstanceName As String = If(Json("name"), "")
        Dim Validate As New ValidateFolderName(McFolderSelected & "versions")
        If Validate.Validate(InstanceName) <> "" Then InstanceName = ""
        If InSilentScope Then Throw New Exception("整合包没有提供合法的实例名，请在 Options.InstanceName 里指定一个")
        If InstanceName = "" Then InstanceName = MyMsgBoxInput("输入版本名称", "", "", New Collection(Of Validate) From {Validate})
        If String.IsNullOrEmpty(InstanceName) Then Throw New OperationCanceledException
        Dim VersionFolder As String = Path.Combine(McFolderSelected, "versions", InstanceName) & "\"
        '解压
        Dim InstallTemp As String = RequestTaskTempFolder()
        Dim InstallLoaders As New List(Of LoaderBase)
        InstallLoaders.Add(New LoaderTask(Of String, Integer)("解压整合包文件",
        Sub(Task As LoaderTask(Of String, Integer))
            ExtractModpackFiles(InstallTemp, FileAddress, Task.CreateCancellationToken(), Task.CreateSyncProgressProvider(ToPercentage:=0.6))
            CopyOverrideDirectory(InstallTemp & ArchiveBaseFolder & "minecraft", VersionFolder, Task)
        End Sub) With {.ProgressWeight = FileUtils.GetInfo(FileAddress).Length / 1024 / 1024 / 6, .Block = False}) '每 6M 需要 1s
        '构造游戏本体安装加载器
        If Json("gameVersion") Is Nothing Then Throw New Exception("该 HMCL 整合包未提供游戏版本信息，无法安装！")
        Dim Target As New McComponents(Json("gameVersion").ToString, New Dictionary(Of ModLoaders, String))
        Dim MergeLoaders = McInstallLoadersGet(New McInstallRequest With {
            .NewInstanceName = InstanceName, .InstanceFolder = VersionFolder,
            .Components = Target})
        '构造总加载器
        Dim Loaders As New List(Of LoaderBase) From {
            New LoaderCombo(Of String)("整合包安装", InstallLoaders) With {.Show = False, .Block = False, .ProgressWeight = InstallLoaders.Sum(Function(l) l.ProgressWeight)},
            New LoaderCombo(Of String)("游戏安装", MergeLoaders) With {.Show = False, .ProgressWeight = MergeLoaders.Sum(Function(l) l.ProgressWeight)}
        }
        '重复任务检查
        Dim LoaderName As String = "HMCL 整合包安装：" & InstanceName & " "
        If LoaderTaskbar.Any(Function(l) l.Name = LoaderName) Then
            Hint("该整合包正在安装中！", HintType.Red)
            Throw New OperationCanceledException
        End If
        '启动
        Dim Loader As New LoaderCombo(Of String)(LoaderName, Loaders) With {.OnStateChanged = AddressOf McInstallState}
        Loader.Start(VersionFolder)
        LoaderTaskbarAdd(Loader)
        FrmMain.BtnExtraDownload.ShowRefresh()
        Return Loader
    End Function

    'MMC
    Private Function InstallPackMMC(FileAddress As String, Archive As ZipArchive, ArchiveBaseFolder As String, Optional InstanceName As String = "") As LoaderCombo(Of String)
        '读取 Json 文件
        Dim PackJson As JObject, PackInstance As String
        Try
            PackJson = Archive.GetEntry(ArchiveBaseFolder & "mmc-pack.json").Open().ReadString(Encoding.UTF8).DeserializeJson()
            PackInstance = Archive.GetEntry(ArchiveBaseFolder & "instance.cfg").Open().ReadString(Encoding.UTF8)
        Catch ex As Exception
            Throw New Exception("MMC 整合包安装信息存在问题", ex)
        End Try
        '获取版本名：调用方指定了就用它（插件静默安装依赖这个），否则用实例配置里的 name
        Dim PackName As String = If(PackInstance.RegexSeek("(?<=\nname\=)[^\n]+"), "").Trim()
        Dim Validate As New ValidateFolderName(McFolderSelected & "versions")
        If Validate.Validate(InstanceName) <> "" Then InstanceName = ""
        If InstanceName = "" Then InstanceName = PackName
        If Validate.Validate(InstanceName) <> "" Then InstanceName = ""
        If InstanceName = "" AndAlso InSilentScope Then Throw New Exception("整合包没有提供合法的实例名，请在 Options.InstanceName 里指定一个")
        If InstanceName = "" Then InstanceName = MyMsgBoxInput("输入版本名称", "", "", New Collection(Of Validate) From {Validate})
        If String.IsNullOrEmpty(InstanceName) Then Throw New OperationCanceledException
        'Prism / MultiMC 的组件补丁：包内带 patches/ 时按补丁合成版本 json，不再去查官方加载器版本
        If Archive.GetEntry(ArchiveBaseFolder & MmcPatchFolder & "net.minecraft.json") IsNot Nothing Then
            Logger.Info("整合包种类：MMC（组件补丁）")
            Return InstallPackMMCPatched(FileAddress, Archive, ArchiveBaseFolder, InstanceName)
        End If
        Dim VersionFolder As String = Path.Combine(McFolderSelected, "versions", InstanceName) & "\"
        '解压
        Dim InstallTemp As String = RequestTaskTempFolder()
        Dim SetupFile As String = VersionFolder & "PCL\Setup.ini"
        Dim InstallLoaders As New List(Of LoaderBase)
        InstallLoaders.Add(New LoaderTask(Of String, Integer)("解压整合包文件",
        Sub(Task As LoaderTask(Of String, Integer))
            ExtractModpackFiles(InstallTemp, FileAddress, Task.CreateCancellationToken(), Task.CreateSyncProgressProvider(ToPercentage:=0.55))
            'Prism 优先使用 minecraft/ 而非 .minecraft/（#9272）
            Dim MmcGameRoot As String
            If DirectoryUtils.Exists(InstallTemp & ArchiveBaseFolder & ".minecraft") AndAlso Not DirectoryUtils.Exists(InstallTemp & ArchiveBaseFolder & "minecraft") Then
                MmcGameRoot = InstallTemp & ArchiveBaseFolder & ".minecraft"
            Else
                MmcGameRoot = InstallTemp & ArchiveBaseFolder & "minecraft"
            End If
            CopyOverrideDirectory(MmcGameRoot, VersionFolder, Task)
            '读取 MMC 设置文件（#2655）
            Try
                Dim MmcSetupFile As String = InstallTemp & ArchiveBaseFolder & "instance.cfg"
                If FileUtils.Exists(MmcSetupFile) Then
                    '将其中的等号替换为冒号，以符合 ini 文件格式
                    Dim Lines As New List(Of String)
                    For Each Line In FileUtils.ReadAsLines(MmcSetupFile, True)
                        If Not Line.Contains("=") Then Continue For
                        Lines.Add(Line.BeforeFirst("=") & ":" & Line.AfterFirst("="))
                    Next
                    FileUtils.Write(MmcSetupFile, Lines.Join(vbCrLf))
                    '读取文件
                    If ReadIni(MmcSetupFile, "OverrideCommands", False) Then
                        Dim PreLaunchCommand As String = ReadIni(MmcSetupFile, "PreLaunchCommand")
                        If PreLaunchCommand <> "" Then
                            PreLaunchCommand = PreLaunchCommand.Replace("\""", """").
                                Replace("$INST_JAVA", "{java}java.exe").
                                Replace("$INST_MC_DIR\", "{minecraft}").Replace("$INST_MC_DIR", "{minecraft}").
                                Replace("$INST_DIR\", "{verpath}").Replace("$INST_DIR", "{verpath}").
                                Replace("$INST_ID", "{name}").Replace("$INST_NAME", "{name}")
                            WriteIni(SetupFile, "VersionAdvanceRun", PreLaunchCommand)
                            Logger.Info($"迁移 MultiMC 版本独立设置：启动前执行命令：{PreLaunchCommand}")
                        End If
                    End If
                    If ReadIni(MmcSetupFile, "JoinServerOnLaunch", False) Then
                        Dim ServerAddress As String = ReadIni(MmcSetupFile, "JoinServerOnLaunchAddress").Replace("\""", """")
                        WriteIni(SetupFile, "VersionServerEnter", ServerAddress)
                        Logger.Info($"迁移 MultiMC 版本独立设置：自动进入服务器：{ServerAddress}")
                    End If
                    Dim Logo As String = ReadIni(MmcSetupFile, "iconKey", "")
                    If Logo <> "" AndAlso FileUtils.Exists($"{InstallTemp}{ArchiveBaseFolder}{Logo}.png") Then
                        WriteIni(SetupFile, "LogoCustom", True)
                        WriteIni(SetupFile, "Logo", "PCL\Logo.png")
                        FileUtils.Copy($"{InstallTemp}{ArchiveBaseFolder}{Logo}.png", VersionFolder & "PCL\Logo.png")
                        Logger.Info($"迁移 MultiMC 版本独立设置：版本图标（{Logo}.png）")
                    End If
                    'JVM 参数
                    Dim JvmArgs As String = ReadIni(MmcSetupFile, "JvmArgs", "")
                    If JvmArgs <> "" Then
                        If ReadIni(MmcSetupFile, "OverrideJavaArgs", False) Then
                            WriteIni(SetupFile, "VersionAdvanceJvm", JvmArgs)
                            Logger.Info($"迁移 MultiMC 版本独立设置：JVM 参数（覆盖）：{JvmArgs}")
                        Else
                            JvmArgs += " " & Settings.Get(Of String)("LaunchAdvanceJvm")
                            WriteIni(SetupFile, "VersionAdvanceJvm", JvmArgs)
                            Logger.Info($"迁移 MultiMC 版本独立设置：JVM 参数（追加）：{JvmArgs}")
                        End If
                    End If
                End If
            Catch ex As Exception
                Logger.Warn(ex, $"读取 MMC 配置文件失败（{InstallTemp}{ArchiveBaseFolder}instance.cfg）")
            End Try
        End Sub) With {.ProgressWeight = FileUtils.GetInfo(FileAddress).Length / 1024 / 1024 / 6, .Block = False}) '每 6M 需要 1s
        '构造版本安装请求
        If PackJson("components") Is Nothing Then Throw New Exception("该 MMC 整合包未提供游戏版本信息，无法安装！")
        Dim MinecraftVersion As String = Nothing
        Dim ModLoaderVersions As New Dictionary(Of ModLoaders, String)
        For Each Component As JObject In PackJson("components")
            If Not Component.ContainsKey("uid") Then Continue For
            Dim UID As String = Component("uid").ToString
            Select Case UID
                Case "net.minecraft"
                    MinecraftVersion = Component("version")
                Case "net.minecraftforge"
                    ModLoaderVersions(ModLoaders.Forge) = Component("version")
                Case "net.neoforged"
                    ModLoaderVersions(ModLoaders.NeoForge) = Component("version")
                Case "net.fabricmc.fabric-loader"
                    ModLoaderVersions(ModLoaders.Fabric) = Component("version")
                Case Else
                    If UID.StartsWithF("org.lwjgl") Then '#8210
                        Logger.Info($"已跳过 LWJGL 项：{UID}")
                    Else
                        NotifyIncompatibleLoader(UID)
                    End If
            End Select
        Next
        '构造加载器
        Dim Target As New McComponents(MinecraftVersion, ModLoaderVersions)
        Dim MergeLoaders = McInstallLoadersGet(New McInstallRequest With {
            .NewInstanceName = InstanceName, .InstanceFolder = VersionFolder,
            .Components = Target})
        '构造总加载器
        Dim Loaders As New List(Of LoaderBase)
        Loaders.Add(New LoaderCombo(Of String)("整合包安装", InstallLoaders) With {.Show = False, .Block = False, .ProgressWeight = InstallLoaders.Sum(Function(l) l.ProgressWeight)})
        Loaders.Add(New LoaderCombo(Of String)("游戏安装", MergeLoaders) With {.Show = False, .ProgressWeight = MergeLoaders.Sum(Function(l) l.ProgressWeight)})

        '重复任务检查
        Dim LoaderName As String = "MMC 整合包安装：" & InstanceName & " "
        If LoaderTaskbar.Any(Function(l) l.Name = LoaderName) Then
            Hint("该整合包正在安装中！", HintType.Red)
            Throw New OperationCanceledException
        End If

        '启动
        Dim Loader As New LoaderCombo(Of String)(LoaderName, Loaders) With {.OnStateChanged = AddressOf McInstallState}
        Loader.Start(VersionFolder)
        LoaderTaskbarAdd(Loader)
        FrmMain.BtnExtraDownload.ShowRefresh()
        Return Loader
    End Function

#Region "MMC 组件补丁"

    ''' <summary>Prism / MultiMC 组件补丁在整合包内的目录。</summary>
    Private Const MmcPatchFolder As String = "patches/"

    ''' <summary>
    ''' Prism / MultiMC 的组件补丁（patches/uid.json）安装流程。
    ''' 这类包的游戏版本来自补丁合成（例如自带启动主类），无法按官方加载器版本安装，
    ''' 只能先把补丁合成成一份版本 json，再走通用的客户端、支持库与资源文件下载流程。
    ''' </summary>
    Private Function InstallPackMMCPatched(FileAddress As String, Archive As ZipArchive, ArchiveBaseFolder As String, InstanceName As String) As LoaderCombo(Of String)
        Dim VersionFolder As String = Path.Combine(McFolderSelected, "versions", InstanceName) & "\"
        If DirectoryUtils.Exists(VersionFolder) Then Throw New Exception("实例 " & InstanceName & " 已经存在，请换个名字")
        '合成版本 json
        Dim JvmArgs As New List(Of String)
        Dim PatchedJson As JObject
        Try
            Dim PackJson As JObject = Archive.GetEntry(ArchiveBaseFolder & "mmc-pack.json").Open().ReadString(Encoding.UTF8).DeserializeJson()
            PatchedJson = MergeMmcPatches(PackJson, Archive, ArchiveBaseFolder, InstanceName, JvmArgs)
        Catch ex As Exception
            Throw New Exception("合并 MMC 组件补丁失败", ex)
        End Try
        If PatchedJson Is Nothing Then Throw New Exception("该 MMC 整合包没有提供可用的游戏版本信息，无法安装！")
        '读取包根目录的 mod 清单。必须在 Archive 被释放前读，且校验失败时不要留下半成品目录。
        Dim ModsManifest As MmcModsManifest = ReadMmcModsManifest(Archive, ArchiveBaseFolder, VersionFolder)
        DirectoryUtils.Create(VersionFolder & "PCL\")
        FileUtils.Write(VersionFolder & InstanceName & ".json", PatchedJson.ToString)
        If JvmArgs.Count > 0 Then
            WriteIni(VersionFolder & "PCL\Setup.ini", "VersionAdvanceJvm", String.Join(" ", JvmArgs))
            Logger.Info($"已写入组件补丁自带的 JVM 参数：{String.Join(" ", JvmArgs)}")
        End If
        '实例配置里的图标需要趁 Archive 还没释放时读出来（#8210）
        Dim IconBytes As Byte() = Nothing
        Try
            Dim CfgEntry = Archive.GetEntry(ArchiveBaseFolder & "instance.cfg")
            If CfgEntry IsNot Nothing Then
                Dim IconKey As String = CfgEntry.Open().ReadString(Encoding.UTF8).RegexSeek("(?<=\niconKey\=)[^\n]+").Trim()
                If IconKey <> "" Then
                    Dim IconEntry = Archive.GetEntry(ArchiveBaseFolder & IconKey & ".png")
                    If IconEntry IsNot Nothing Then
                        Using Ms As New MemoryStream()
                            IconEntry.Open().CopyTo(Ms)
                            IconBytes = Ms.ToArray()
                        End Using
                    End If
                End If
            End If
        Catch ex As Exception
            Logger.Warn(ex, "读取 MMC 图标失败：" & InstanceName)
        End Try
        '解压覆盖文件
        Dim InstallTemp As String = RequestTaskTempFolder()
        Dim InstallLoaders As New List(Of LoaderBase)
        InstallLoaders.Add(New LoaderTask(Of String, Integer)("解压整合包文件",
        Sub(Task As LoaderTask(Of String, Integer))
            ExtractModpackFiles(InstallTemp, FileAddress, Task.CreateCancellationToken(), Task.CreateSyncProgressProvider(ToPercentage:=0.55))
            Dim MmcGameRoot As String
            If DirectoryUtils.Exists(InstallTemp & ArchiveBaseFolder & ".minecraft") AndAlso Not DirectoryUtils.Exists(InstallTemp & ArchiveBaseFolder & "minecraft") Then
                MmcGameRoot = InstallTemp & ArchiveBaseFolder & ".minecraft"
            Else
                MmcGameRoot = InstallTemp & ArchiveBaseFolder & "minecraft"
            End If
            CopyOverrideDirectory(MmcGameRoot, VersionFolder, Task)
            '写入事先读好的图标（#8210；Archive 在返回加载器后就会被释放，这里不能再去读它）
            If IconBytes IsNot Nothing Then
                FileUtils.Write(VersionFolder & "PCL\Logo.png", New MemoryStream(IconBytes))
                WriteIni(VersionFolder & "PCL\Setup.ini", "LogoCustom", True)
                WriteIni(VersionFolder & "PCL\Setup.ini", "Logo", "PCL\Logo.png")
                Logger.Info("迁移 MMC 版本独立设置：版本图标")
            End If
            '按清单下载 mod。放在解压之后、同一个任务里串行执行：
            '单独挂一个 LoaderTask 的话，解压结束时前序输入变化会让下载任务整个重启，下载到一半的文件被取消重来。
            If ModsManifest IsNot Nothing AndAlso ModsManifest.Mods.Count > 0 Then
                DownloadMmcManifestMods(ModsManifest, Task)
            End If
        End Sub) With {.ProgressWeight = 5 + If(ModsManifest Is Nothing, 0, ModsManifest.Mods.Count * 1.5), .Block = False})
        '构造总加载器
        Dim Loaders As New List(Of LoaderBase)
        Loaders.Add(New LoaderCombo(Of String)("整合包安装", InstallLoaders) With {.Show = False, .Block = False, .ProgressWeight = InstallLoaders.Sum(Function(l) l.ProgressWeight)})
        Dim JsonLoaders = McInstallFromLocalJson(InstanceName, VersionFolder)
        Loaders.Add(New LoaderCombo(Of String)("游戏安装", JsonLoaders) With {.Show = False, .ProgressWeight = JsonLoaders.Sum(Function(l) l.ProgressWeight)})

        '重复任务检查
        Dim LoaderName As String = "MMC 整合包安装：" & InstanceName & " "
        If LoaderTaskbar.Any(Function(l) l.Name = LoaderName) Then
            Hint("该整合包正在安装中！", HintType.Red)
            Throw New OperationCanceledException
        End If

        '启动
        Dim Loader As New LoaderCombo(Of String)(LoaderName, Loaders) With {.OnStateChanged = AddressOf McInstallState}
        Loader.Start(VersionFolder)
        LoaderTaskbarAdd(Loader)
        FrmMain.BtnExtraDownload.ShowRefresh()
        Return Loader
    End Function

#Region "MMC mod 清单（pcl-mods.json）"

    ''' <summary>整合包根目录里的 mod 清单文件名，与 mmc-pack.json、instance.cfg 同级。</summary>
    Private Const MmcModsManifestName As String = "pcl-mods.json"

    ''' <summary>清单允许的下载域名。只允许这几个公开 CDN，回环与内网地址一律不放行。</summary>
    Private ReadOnly MmcModsAllowedHosts As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase) From {
        "cdn.modrinth.com", "cdn-raw.modrinth.com",
        "edge.forgecdn.net", "mediafilez.forgecdn.net", "media.forgecdn.net"}

    ''' <summary>清单里的一个 mod 条目。</summary>
    Private Class MmcModsEntry
        Public Property Path As String
        Public Property TargetPath As String
        Public Property Sha1 As String
        Public Property Size As Long = -1
        Public Property Urls As New List(Of String)
        ''' <summary>解析清单时（解压之前）目标文件是否已经存在，用于区分「包内同名」与「旧文件残留」。</summary>
        Public Property HadFileBeforeExtraction As Boolean
    End Class

    ''' <summary>解析后的 mod 清单。</summary>
    Private Class MmcModsManifest
        Public ReadOnly Mods As New List(Of MmcModsEntry)
        Public Skipped As Integer
        Public Downloaded As Integer
    End Class

    ''' <summary>
    ''' 读取整合包根目录的 pcl-mods.json。没有这份清单时返回 Nothing，行为与旧版完全一致。
    ''' 任何格式、路径或地址不合法都会抛异常，安装随之中止，不留半成品目录。
    ''' </summary>
    Private Function ReadMmcModsManifest(Archive As ZipArchive, ArchiveBaseFolder As String, VersionFolder As String) As MmcModsManifest
        Dim Entry = Archive.GetEntry(ArchiveBaseFolder & MmcModsManifestName)
        If Entry Is Nothing Then Return Nothing
        Dim Json As JObject
        Try
            Json = Entry.Open().ReadString(Encoding.UTF8).DeserializeJson()
        Catch ex As Exception
            Throw New Exception("整合包 mod 清单无效：无法解析 pcl-mods.json（" & ex.Message & "）", ex)
        End Try
        If Json Is Nothing Then Throw New Exception("整合包 mod 清单无效：pcl-mods.json 内容为空")
        Dim FormatToken = Json("format")
        If FormatToken Is Nothing OrElse FormatToken.Type <> JTokenType.Integer OrElse FormatToken.Value(Of Long)() <> 1 Then
            Throw New Exception("整合包 mod 清单无效：format 必须为 1")
        End If
        Dim ModsToken = Json("mods")
        If ModsToken IsNot Nothing AndAlso ModsToken.Type <> JTokenType.Array Then
            Throw New Exception("整合包 mod 清单无效：mods 必须是数组")
        End If
        Dim Result As New MmcModsManifest
        If ModsToken IsNot Nothing Then
            For Each Token As JToken In CType(ModsToken, JArray)
                Dim Item = TryCast(Token, JObject)
                If Item Is Nothing Then Throw New Exception("整合包 mod 清单无效：mods 里存在非对象条目")
                Result.Mods.Add(ParseMmcModsEntry(Item, VersionFolder))
            Next
        End If
        Return Result
    End Function

    ''' <summary>校验单个清单条目：路径必须落在实例的 mods/ 下，sha1 必须是 40 位小写十六进制。</summary>
    Private Function ParseMmcModsEntry(Item As JObject, VersionFolder As String) As MmcModsEntry
        Dim PathToken = Item("path")
        Dim RawPath As String = If(PathToken Is Nothing, "", PathToken.ToString().Trim())
        RawPath = RawPath.Replace("\"c, "/"c)
        If RawPath = "" Then Throw New Exception("整合包 mod 清单无效：有条目缺少 path")
        If RawPath.StartsWith("/") OrElse Regex.IsMatch(RawPath, "^[A-Za-z]:") OrElse RawPath.Split("/"c).Any(Function(Part) Part = "..") Then
            Throw New Exception($"整合包 mod 清单无效：路径 {RawPath} 非法（禁止绝对路径与 ..）")
        End If
        If Not RawPath.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) Then
            Throw New Exception($"整合包 mod 清单无效：路径 {RawPath} 不在 mods/ 文件夹内")
        End If
        Dim TargetPath As String = IO.Path.GetFullPath(IO.Path.Combine(VersionFolder, RawPath))
        If Not PathUtils.IsParentOf(IO.Path.Combine(VersionFolder, "mods"), TargetPath) Then
            Throw New Exception($"整合包 mod 清单无效：路径 {RawPath} 超出了实例的 mods/ 文件夹")
        End If
        Dim Sha1 As String = If(Item("sha1") Is Nothing, "", Item("sha1").ToString().Trim())
        If Not Regex.IsMatch(Sha1, "^[0-9a-f]{40}$") Then
            Throw New Exception($"整合包 mod 清单无效：{RawPath} 的 sha1 必须是 40 位小写十六进制")
        End If
        Dim Size As Long = -1
        If Item("size") IsNot Nothing Then
            If Item("size").Type <> JTokenType.Integer Then Throw New Exception($"整合包 mod 清单无效：{RawPath} 的 size 必须是整数")
            Size = Item("size").Value(Of Long)()
            If Size < 0 Then Throw New Exception($"整合包 mod 清单无效：{RawPath} 的 size 不能为负数")
        End If
        Dim UrlsToken = Item("urls")
        If UrlsToken Is Nothing OrElse UrlsToken.Type <> JTokenType.Array OrElse UrlsToken.Count = 0 Then
            Throw New Exception($"整合包 mod 清单无效：{RawPath} 缺少下载地址")
        End If
        Dim ModEntry As New MmcModsEntry With {.Path = RawPath, .TargetPath = TargetPath, .Sha1 = Sha1, .Size = Size}
        ' 此刻还没解压，记下目标是否已经存在，后面才能区分冲突来源
        ModEntry.HadFileBeforeExtraction = FileUtils.Exists(TargetPath)
        For Each UrlToken As JToken In CType(UrlsToken, JArray)
            Dim UrlText As String = UrlToken.ToString().Trim()
            Dim Parsed As Uri = Nothing
            If Not Uri.TryCreate(UrlText, UriKind.Absolute, Parsed) Then Throw New Exception($"整合包 mod 清单无效：{RawPath} 的地址 {UrlText} 无法解析")
            Dim IsLoopback As Boolean = Parsed.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) OrElse Parsed.Host = "127.0.0.1"
            ' 回环地址只用于开发调试，正式版本一律拒绝
            If Parsed.Scheme <> "https" OrElse IsLoopback Then
                Throw New Exception($"整合包 mod 清单无效：{RawPath} 的地址 {UrlText} 必须是 https 且不能指向本机")
            End If
            If Not MmcModsAllowedHosts.Contains(Parsed.Host) Then
                Throw New Exception($"整合包 mod 清单无效：{RawPath} 的地址 {UrlText} 不在允许的下载域名内")
            End If
            ModEntry.Urls.Add(UrlText)
            Dim Mirror As String = DlSourceModGet(UrlText)
            If Mirror <> UrlText Then ModEntry.Urls.Add(Mirror)
        Next
        ModEntry.Urls = ModEntry.Urls.Distinct().ToList()
        If Item("curseforge") IsNot Nothing Then
            Logger.Warn($"整合包 mod 清单：暂不支持 curseforge 字段，已忽略（{RawPath}）")
        End If
        Return ModEntry
    End Function

    ''' <summary>按清单下载 mod：sha1 相符的跳过，内容不符的覆盖，失败则删除坏文件并列出前 5 个失败文件。</summary>
    Private Sub DownloadMmcManifestMods(Manifest As MmcModsManifest, Task As LoaderBase)
        Dim Pending As New List(Of MmcModsEntry)
        For Each ModEntry In Manifest.Mods
            If FileUtils.Exists(ModEntry.TargetPath) Then
                If New FileChecker With {.Hash = ModEntry.Sha1}.Check(ModEntry.TargetPath) Is Nothing Then
                    Manifest.Skipped += 1
                    Logger.Info($"整合包 mod 清单：{ModEntry.Path} 已存在且 sha1 相符，跳过下载")
                    Continue For
                End If
                If ModEntry.HadFileBeforeExtraction Then
                    Logger.Warn($"整合包 mod 清单：实例里已有同名文件且内容不符，将覆盖（{ModEntry.Path}）")
                Else
                    Logger.Warn($"整合包 mod 清单：包内已存在同名文件，将以清单为准（{ModEntry.Path}）")
                End If
            End If
            Pending.Add(ModEntry)
        Next
        Manifest.Downloaded = Pending.Count
        Logger.Info($"整合包 mod 清单：{Manifest.Mods.Count} 个条目，需下载 {Manifest.Downloaded} 个，跳过 {Manifest.Skipped} 个（sha1 相符）")
        '逐个文件自己管理：需要「已存在的跳过、失败收集前 5 个、其余继续」的行为，
        'LoaderDownload 会在第一个失败处整体失败，所以这里用 LoaderTask + NetDownloadByLoader。
        Dim Failed As New List(Of String)
        For Each ModEntry In Pending
            Task.CreateCancellationToken().ThrowIfCancellationRequested()
            '先下载到临时文件，校验通过后再替换，避免失败时把已有文件写坏
            Dim TempPath As String = ModEntry.TargetPath & ".pcl-tmp"
            Try
                Dim Checker As New FileChecker With {.Hash = ModEntry.Sha1}
                If ModEntry.Size >= 0 Then Checker.ActualSize = ModEntry.Size
                NetDownloadByLoader(ModEntry.Urls, TempPath, Task, Checker, True)
                Task.CreateCancellationToken().ThrowIfCancellationRequested()
                FileUtils.Move(TempPath, ModEntry.TargetPath)
            Catch ex As OperationCanceledException
                FileUtils.Delete(TempPath)
                Throw
            Catch ex As Exception
                FileUtils.Delete(TempPath)
                Failed.Add(PathUtils.GetLastPart(ModEntry.TargetPath))
                Logger.Warn(ex, $"整合包 mod 清单：{ModEntry.Path} 下载失败")
                If Failed.Count >= 5 Then Exit For
            End Try
        Next
        If Failed.Count > 0 Then Throw New Exception("整合包 mod 清单下载失败，以下文件未能安装：" & String.Join("、", Failed))
    End Sub

#End Region

    ''' <summary>
    ''' 合并 MMC 补丁时的支持库去重键，格式为 group:artifact:version。
    ''' 同名不同版本的库（如 text2speech 1.10.3 与 1.11.3，两者规则互斥）必须都保留，
    ''' 由启动时的规则过滤与版本去重来决定取哪个。只用 group:artifact 时，后出现的条目会整条覆盖前面的。
    ''' </summary>
    Private Function MmcLibMergeKey(Splits As String()) As String
        If Splits.Length >= 3 Then Return Splits(0) & ":" & Splits(1) & ":" & Splits(2)
        Return Splits(0) & ":" & Splits(1)
    End Function

    ''' <summary>
    ''' 写入合并后的支持库条目。组件的补丁条目有时只写 rules 或 natives 而不带 downloads，
    ''' 直接覆盖会让基底条目里的下载信息丢失，所以这里把缺失的 downloads.artifact 从旧条目补上。
    ''' </summary>
    Private Sub MmcLibPut(Libs As Dictionary(Of String, JObject), Key As String, LibObject As JObject)
        Dim Cloned = CType(LibObject.DeepClone(), JObject)
        Dim Existing As JObject = Nothing
        If Libs.TryGetValue(Key, Existing) Then
            Dim NewDownloads = TryCast(Cloned("downloads"), JObject)
            Dim OldDownloads = TryCast(Existing("downloads"), JObject)
            If NewDownloads Is Nothing Then
                If OldDownloads IsNot Nothing Then Cloned("downloads") = OldDownloads.DeepClone()
            ElseIf NewDownloads("artifact") Is Nothing AndAlso OldDownloads IsNot Nothing AndAlso OldDownloads("artifact") IsNot Nothing Then
                NewDownloads("artifact") = OldDownloads("artifact").DeepClone()
            End If
        End If
        Libs(Key) = Cloned
    End Sub

    ''' <summary>
    ''' 按 Prism 的组件规则合并 patches 目录下的补丁：以 net.minecraft 补丁为基底，
    ''' 其余组件的 libraries 按 group:artifact:version 覆盖（同名不同版本都保留，交给启动时按规则与版本去重）、mainClass 覆盖，+tweakers 与 +jvmArgs 累加，
    ''' 最后把新式 natives 分类器改写成 PCL 认识的 natives + downloads.classifiers 写法。
    ''' </summary>
    Private Function MergeMmcPatches(PackJson As JObject, Archive As ZipArchive, ArchiveBaseFolder As String, InstanceName As String, JvmArgs As List(Of String)) As JObject
        Dim Components = TryCast(PackJson("components"), JArray)
        If Components Is Nothing Then Return Nothing
        Dim BaseEntry = Archive.GetEntry(ArchiveBaseFolder & MmcPatchFolder & "net.minecraft.json")
        If BaseEntry Is Nothing Then Return Nothing
        Dim Result As JObject = BaseEntry.Open().ReadString(Encoding.UTF8).DeserializeJson()
        Dim Libs As New Dictionary(Of String, JObject)(StringComparer.OrdinalIgnoreCase)
        Dim LibOrder As New List(Of String)
        Dim Natives As New Dictionary(Of String, Dictionary(Of String, JObject))(StringComparer.OrdinalIgnoreCase)
        Dim Tweakers As New List(Of String)
        '基底自带的支持库
        Dim BaseLibs = TryCast(Result("libraries"), JArray)
        If BaseLibs IsNot Nothing Then
            For Each LibToken In BaseLibs
                Dim LibObject = TryCast(LibToken, JObject)
                If LibObject Is Nothing Then Continue For
                Dim Name As String = If(LibObject("name"), "").ToString
                Dim Splits = Name.Split(":"c)
                If Splits.Length < 2 Then Continue For
                Dim Key As String = MmcLibMergeKey(Splits)
                If Not Libs.ContainsKey(Key) Then LibOrder.Add(Key)
                MmcLibPut(Libs, Key, LibObject)
            Next
        End If
        For Each Component As JObject In Components
            If Not Component.ContainsKey("uid") Then Continue For
            Dim Uid As String = Component("uid").ToString
            If Uid = "net.minecraft" Then Continue For '已作为基底
            Dim PatchEntry = Archive.GetEntry(ArchiveBaseFolder & MmcPatchFolder & Uid & ".json")
            If PatchEntry Is Nothing Then Continue For
            Dim Patch As JObject = PatchEntry.Open().ReadString(Encoding.UTF8).DeserializeJson()
            '主类
            Dim MainClass As String = If(Patch("mainClass"), "").ToString
            If MainClass <> "" Then Result("mainClass") = MainClass
            '支持库
            Dim PatchLibs = TryCast(Patch("libraries"), JArray)
            If PatchLibs IsNot Nothing Then
                For Each LibToken In PatchLibs
                    Dim LibObject = TryCast(LibToken, JObject)
                    If LibObject Is Nothing Then Continue For
                    Dim Name As String = If(LibObject("name"), "").ToString
                    Dim Splits = Name.Split(":"c)
                    If Splits.Length < 2 Then Continue For
                    Dim Key As String = MmcLibMergeKey(Splits)
                    If Splits.Length >= 4 AndAlso Splits(3).StartsWithF("natives-") Then
                        Dim Dl = TryCast(LibObject("downloads"), JObject)
                        Dim Artifact = If(Dl Is Nothing, Nothing, TryCast(Dl("artifact"), JObject))
                        If Artifact IsNot Nothing Then
                            If Not Natives.ContainsKey(Key) Then Natives(Key) = New Dictionary(Of String, JObject)(StringComparer.OrdinalIgnoreCase)
                            Natives(Key)(Splits(3)) = CType(Artifact.DeepClone(), JObject)
                        End If
                        Continue For
                    End If
                    If Not Libs.ContainsKey(Key) Then LibOrder.Add(Key)
                    MmcLibPut(Libs, Key, LibObject)
                Next
            End If
            '附加项
            Dim ExtraTweakers = TryCast(Patch("+tweakers"), JArray)
            If ExtraTweakers IsNot Nothing Then
                For Each Item In ExtraTweakers
                    Dim Value As String = Item.ToString
                    If Value <> "" AndAlso Not Tweakers.Contains(Value) Then Tweakers.Add(Value)
                Next
            End If
            Dim ExtraJvmArgs = TryCast(Patch("+jvmArgs"), JArray)
            If ExtraJvmArgs IsNot Nothing Then
                For Each Item In ExtraJvmArgs
                    Dim Value As String = Item.ToString
                    If Value <> "" AndAlso Not JvmArgs.Contains(Value) Then JvmArgs.Add(Value)
                Next
            End If
        Next
        '组装支持库（补上 Windows 的 natives）
        Dim FinalLibs As New JArray
        For Each Key In LibOrder
            Dim LibObject = CType(Libs(Key).DeepClone(), JObject)
            If Natives.ContainsKey(Key) AndAlso Natives(Key).ContainsKey("natives-windows") Then
                Dim Dl = TryCast(LibObject("downloads"), JObject)
                If Dl Is Nothing Then
                    Dl = New JObject()
                    LibObject("downloads") = Dl
                End If
                Dim Classifiers As JObject = TryCast(Dl("classifiers"), JObject)
                If Classifiers Is Nothing Then
                    Classifiers = New JObject()
                    Dl("classifiers") = Classifiers
                End If
                Classifiers("natives-windows") = Natives(Key)("natives-windows")
                Dim NativesObject As New JObject
                NativesObject("windows") = "natives-windows"
                LibObject("natives") = NativesObject
            End If
            FinalLibs.Add(LibObject)
        Next
        Result("libraries") = FinalLibs
        '清理补丁专用字段，补上 PCL 需要的字段
        'Prism 的 +tweakers/+jvmArgs/+traits 已经转成 PCL 认识的写法，原字段没有意义，一并清掉
        For Each MetaKey In {"uid", "name", "version", "requires", "formatVersion", "volatile", "compatibleJavaMajors", "+tweakers", "+jvmArgs", "+traits"}
            Result.Remove(MetaKey)
        Next
        Result("id") = InstanceName
        If Result("type") Is Nothing Then Result("type") = "release"
        If Tweakers.Count > 0 Then
            Dim Arguments As String = If(Result("minecraftArguments"), "").ToString
            For Each Item In Tweakers
                Arguments &= " --tweakClass " & Item
            Next
            Result("minecraftArguments") = Arguments.Trim
            Logger.Info($"合并 MMC 补丁：主类 {Result("mainClass")}，Tweaker {String.Join(", ", Tweakers)}")
        End If
        Return Result
    End Function

#End Region
    'MCBBS
    Private Function InstallPackMCBBS(FileAddress As String, Archive As ZipArchive, ArchiveBaseFolder As String,
                                      Optional InstanceName As String = Nothing) As LoaderCombo(Of String)
        '读取 Json 文件
        Dim Json As JObject
        Try
            Dim Entry = If(Archive.GetEntry(ArchiveBaseFolder & "mcbbs.packmeta"), Archive.GetEntry(ArchiveBaseFolder & "manifest.json"))
            Json = Entry.Open().ReadString(Encoding.UTF8).DeserializeJson()
        Catch ex As Exception
            Throw New Exception("MCBBS 整合包安装信息存在问题", ex)
        End Try
        '获取版本名
        If InstanceName Is Nothing Then
            InstanceName = If(Json("name"), "")
            Dim Validate As New ValidateFolderName(McFolderSelected & "versions")
            If Validate.Validate(InstanceName) <> "" Then InstanceName = ""
            If InSilentScope Then Throw New Exception("整合包没有提供合法的实例名，请在 Options.InstanceName 里指定一个")
        If InstanceName = "" Then InstanceName = MyMsgBoxInput("输入版本名称", "", "", New Collection(Of Validate) From {Validate})
            If String.IsNullOrEmpty(InstanceName) Then Throw New OperationCanceledException
        End If
        Dim VersionFolder As String = Path.Combine(McFolderSelected, "versions", InstanceName) & "\"
        '解压
        Dim InstallTemp As String = RequestTaskTempFolder()
        Dim SetupFile As String = VersionFolder & "PCL\Setup.ini"
        Dim InstallLoaders As New List(Of LoaderBase)
        InstallLoaders.Add(New LoaderTask(Of String, Integer)("解压整合包文件",
        Sub(Task As LoaderTask(Of String, Integer))
            ExtractModpackFiles(InstallTemp, FileAddress, Task.CreateCancellationToken(), Task.CreateSyncProgressProvider(ToPercentage:=0.6))
            CopyOverrideDirectory(InstallTemp & ArchiveBaseFolder & "overrides", VersionFolder, Task)
            'JVM 参数
            If Json("launchInfo") IsNot Nothing Then
                Dim LaunchInfo As JObject = Json("launchInfo")
                If LaunchInfo.ContainsKey("javaArgument") Then WriteIni(SetupFile, "VersionAdvanceJvm", String.Join(" ", LaunchInfo("javaArgument")))
                If LaunchInfo.ContainsKey("launchArgument") Then WriteIni(SetupFile, "VersionAdvanceGame", String.Join(" ", LaunchInfo("launchArgument")))
            End If
        End Sub) With {.ProgressWeight = FileUtils.GetInfo(FileAddress).Length / 1024 / 1024 / 6, .Block = False}) '每 6M 需要 1s
        '构造加载器
        If Json("addons") Is Nothing Then Throw New Exception("该 MCBBS 整合包未提供游戏版本附加信息，无法安装！")
        Dim Addons As New Dictionary(Of String, String)
        For Each Entry In Json("addons")
            Addons.Add(Entry("id"), Entry("version"))
        Next
        If Not Addons.ContainsKey("game") Then Throw New Exception("该 MCBBS 整合包未提供游戏版本信息，无法安装！")
        Dim ModLoaderVersions As New Dictionary(Of ModLoaders, String)
        If Addons.ContainsKey("forge") Then ModLoaderVersions(ModLoaders.Forge) = Addons("forge")
        If Addons.ContainsKey("neoforge") Then ModLoaderVersions(ModLoaders.NeoForge) = Addons("neoforge")
        If Addons.ContainsKey("fabric") Then ModLoaderVersions(ModLoaders.Fabric) = Addons("fabric")
        If Addons.ContainsKey("quilt") Then ModLoaderVersions(ModLoaders.Quilt) = Addons("quilt")
        Dim OptiFineEntry As JObject = Nothing
        If Addons.ContainsKey("optifine") Then
            Dim MinecraftVersion = Addons("game")
            If MinecraftVersion.EndsWithF(".0") Then MinecraftVersion = MinecraftVersion.Substring(0, MinecraftVersion.Length - 2)
            Dim OptiFineFileSuffix = "_HD_" & Addons("optifine").AfterLast("HD_") & ".jar"
            '从镜像源拉取 OptiFine 列表
            If DlOptiFineListBmclapiLoader.State <> LoadState.Finished Then DlOptiFineListBmclapiLoader.WaitForExit()
            Dim Entry = DlOptiFineListBmclapiLoader.Output.Value.FirstOrDefault(
                Function(v) v.Inherit = MinecraftVersion AndAlso v.FileName.EndsWithF(OptiFineFileSuffix))
            If Entry Is Nothing Then Throw New Exception($"OptiFine 列表中没有整合包所需的 OptiFine {Addons("optifine")}（Minecraft {Addons("game")}）")
            OptiFineEntry = JObject.FromObject(Entry)
        End If
        Dim Target As New McComponents(Addons("game"), ModLoaderVersions, OptiFineEntry)
        Dim MergeLoaders = McInstallLoadersGet(New McInstallRequest With {
            .NewInstanceName = InstanceName, .InstanceFolder = VersionFolder,
            .Components = Target})
        '构造总加载器
        Dim Loaders As New List(Of LoaderBase)
        Loaders.Add(New LoaderCombo(Of String)("整合包安装", InstallLoaders) With {.Show = False, .Block = False, .ProgressWeight = InstallLoaders.Sum(Function(l) l.ProgressWeight)})
        Loaders.Add(New LoaderCombo(Of String)("游戏安装", MergeLoaders) With {.Show = False, .ProgressWeight = MergeLoaders.Sum(Function(l) l.ProgressWeight)})

        '重复任务检查
        Dim LoaderName As String = "MCBBS 整合包安装：" & InstanceName & " "
        If LoaderTaskbar.Any(Function(l) l.Name = LoaderName) Then
            Hint("该整合包正在安装中！", HintType.Red)
            Throw New OperationCanceledException
        End If

        '启动
        Dim Loader As New LoaderCombo(Of String)(LoaderName, Loaders) With {.OnStateChanged = AddressOf McInstallState}
        'If Archive IsNot Nothing Then Archive.Dispose() '解除占用，以免在加载器中触发 “正由另一进程使用，因此该进程无法访问此文件”
        Loader.Start(VersionFolder)
        LoaderTaskbarAdd(Loader)
        FrmMain.BtnExtraDownload.ShowRefresh()
        Return Loader
    End Function

    '带启动器的压缩包
    Private Function InstallPackLauncherPack(FileAddress As String, Archive As ZipArchive, ArchiveBaseFolder As String) As LoaderCombo(Of String)
        If InSilentScope Then Throw New Exception("这个整合包里带了启动器，需要手动选择安装目录，请在「下载 → 安装整合包」里装")
        '获取解压路径
        MyMsgBox("接下来请选择一个空文件夹，它会被安装到这个文件夹里。", "安装", "继续", ForceWait:=True)
        Dim TargetFolder As String = Dialogs.SelectFolder("选择安装目标（必须是一个空文件夹）", False).FirstOrDefault
        If TargetFolder Is Nothing Then Throw New OperationCanceledException
        If Not DirectoryUtils.IsEmpty(TargetFolder) Then Hint("请选择一个空文件夹作为安装目标！", HintType.Red) : Throw New OperationCanceledException
        '解压
        Dim Loader As New LoaderCombo(Of String)("解压压缩包", {
            New LoaderTask(Of String, Integer)("解压压缩包",
            Sub(Task As LoaderTask(Of String, Integer))
                ExtractModpackFiles(TargetFolder, FileAddress, Task.CreateCancellationToken(), Task.CreateSyncProgressProvider(ToPercentage:=0.9))
                OpenExplorer(TargetFolder)
                Thread.Sleep(400) '避免文件争用
                '查找解压后的 exe 文件
                Dim Launcher As String = Nothing
                For Each ExeFile In DirectoryUtils.EnumerateFiles(TargetFolder, searchPattern:="*.exe")
                    Dim Info = FileVersionInfo.GetVersionInfo(ExeFile)
                    Logger.Info($"文件 {ExeFile} 的产品名标识为 {Info.ProductName}")
                    If Info.ProductName = "Plain Craft Launcher" Then
                        Launcher = ExeFile
                        Logger.Info($"发现整合包附带的 PCL 启动器：{ExeFile}")
                    ElseIf (Info.ProductName.ContainsIgnoreCase("Launcher") OrElse Info.ProductName.Contains("启动")) AndAlso
                        Not Info.ProductName = "Plain Craft Launcher Admin Manager" Then
                        If Launcher Is Nothing Then
                            Launcher = ExeFile
                            Logger.Info($"发现整合包附带的疑似第三方启动器：{ExeFile}")
                        End If
                    End If
                Next
                Task.Progress = 0.95
                '尝试使用附带的启动器打开
                If Launcher IsNot Nothing Then
                    Logger.Info($"找到压缩包中附带的启动器：{Launcher}")
                    If MyMsgBox($"整合包里似乎自带了启动器，是否换用它继续安装？{vbCrLf}即将打开：{Launcher}", "换用整合包启动器？", "换用", "不换用") = 1 Then
                        StartProcess(Launcher, "--wait") '要求等待已有的 PCL 退出
                        Logger.Info("为换用整合包中的启动器启动，强制结束程序")
                        FrmMain.EndProgram(False)
                        Return
                    End If
                Else
                    Logger.Info("未找到压缩包中附带的启动器")
                End If
                '加入文件夹列表
                Dim InstanceName As String = PathUtils.GetLastPart(TargetFolder)
                DirectoryUtils.Create(TargetFolder & ".minecraft\")
                PageSelectLeft.AddFolder(
                    TargetFolder & ".minecraft\" & ArchiveBaseFolder.Replace("/", "\").TrimStart("\"), '格式例如：包裹文件夹\.minecraft\（最短为空字符串）
                    InstanceName, False)
                '调用 modpack 文件进行安装
                Dim ModpackFile = DirectoryUtils.EnumerateFiles(TargetFolder, True, "modpack.*").First
                Logger.Info($"调用 modpack 文件继续安装：{ModpackFile}")
                ModpackInstall(ModpackFile)
            End Sub)
        })
        Loader.Start(TargetFolder)
        LoaderTaskbarAdd(Loader)
        FrmMain.BtnExtraDownload.ShowRefresh()
        FrmMain.BtnExtraDownload.Ribble()
        Return Loader
    End Function

    '普通压缩包
    Private Function InstallPackCompress(FileAddress As String, Archive As ZipArchive) As LoaderCombo(Of String)
        If InSilentScope Then Throw New Exception("这个压缩包需要手动选择安装目录，请在「下载 → 安装整合包」里装")
        '尝试定位 .minecraft 文件夹：寻找形如 “/versions/XXX/XXX.json” 的路径
        Dim Match As Match = Nothing
        Dim Regex As New Regex("^.*\/(?=versions\/(?<ver>[^\/]+)\/(\k<ver>)\.json$)", RegexOptions.IgnoreCase)
        For Each Entry In Archive.Entries
            Dim EntryMatch = Regex.Match("/" & Entry.FullName)
            If EntryMatch.Success Then
                Match = EntryMatch
                Exit For
            End If
        Next
        If Match Is Nothing Then Throw New Exception("文件结构不匹配，这可能不是 Minecraft 客户端压缩包？") '没有匹配
        Dim ArchiveBaseFolder As String = Match.Value.Replace("/", "\").TrimStart("\") '格式例如：包裹文件夹\.minecraft\（最短为空字符串）
        Logger.Info($"检测到压缩包的 .minecraft 根目录：{ArchiveBaseFolder}，命中的版本名：{Match.Groups(1).Value}")
        '获取解压路径
        MyMsgBox("接下来请选择一个空文件夹，它会被安装到这个文件夹里。", "安装", "继续", ForceWait:=True)
        Dim TargetFolder As String = Dialogs.SelectFolder("选择安装目标（必须是一个空文件夹）", False).FirstOrDefault
        If TargetFolder Is Nothing Then Throw New OperationCanceledException
        If TargetFolder.Contains("!") OrElse TargetFolder.Contains(";") Then Hint("Minecraft 文件夹路径中不能含有感叹号或分号！", HintType.Red) : Throw New OperationCanceledException
        If Not DirectoryUtils.IsEmpty(TargetFolder) Then Hint("请选择一个空文件夹作为安装目标！", HintType.Red) : Throw New OperationCanceledException
        '解压
        Dim Loader As New LoaderCombo(Of String)("解压压缩包", {
            New LoaderTask(Of String, Integer)("解压压缩包",
            Sub(Task As LoaderTask(Of String, Integer))
                ExtractModpackFiles(TargetFolder, FileAddress, Task.CreateCancellationToken(), Task.CreateSyncProgressProvider(ToPercentage:=0.95))
                '加入文件夹列表
                PageSelectLeft.AddFolder(TargetFolder & ArchiveBaseFolder, PathUtils.GetLastPart(TargetFolder), False)
                Thread.Sleep(400) '避免文件争用
                RunInUi(Sub() FrmMain.PageChange(FormMain.PageType.InstanceSelect))
            End Sub)
        }) With {.OnStateChanged = AddressOf McInstallState}
        Loader.Start(TargetFolder)
        LoaderTaskbarAdd(Loader)
        FrmMain.BtnExtraDownload.ShowRefresh()
        FrmMain.BtnExtraDownload.Ribble()
        Return Loader
    End Function

#End Region

    '整合包识别（供插件 API 使用，只读，不解压不安装）

    ''' <summary>
    ''' 整合包里的一个可选文件（3.10.15）。Key 是安装时用来指认它的字符串。
    ''' </summary>
    Public Class ModpackOptionalFile
        ''' <summary>CurseForge 是 fileID，Modrinth 是包内声明路径（如 mods/foo.jar）。</summary>
        Public Key As String = ""
        ''' <summary>展示名：CurseForge 是「项目 ID / 文件 ID」，Modrinth 是文件名。</summary>
        Public Name As String = ""
        ''' <summary>装好后在实例里的相对位置；CurseForge 由文件类型决定，这里留空。</summary>
        Public Target As String = ""
    End Class

    Public Class ModpackInspectResult
        ''' <summary>curseforge / modrinth / mcbbs / mmc / hmcl / launcher / archive</summary>
        Public Format As String = ""
        ''' <summary>内部 PackType：0 CurseForge，1 HMCL，2 MMC，3 MCBBS，4 Modrinth，9 带启动器，-1 未知</summary>
        Public PackType As Integer = -1
        Public Name As String = ""
        Public Version As String = ""
        Public MinecraftVersion As String = ""
        Public Loader As String = ""
        Public LoaderVersion As String = ""
        ''' <summary>包内声明的文件数（CurseForge / Modrinth 才有，其余为 0）</summary>
        Public FileCount As Integer = 0
        ''' <summary>其中标记为可选的文件数</summary>
        Public OptionalCount As Integer = 0
        ''' <summary>可选文件清单（CurseForge / Modrinth 才有），按包内声明顺序；Key 用于安装时选择</summary>
        Public OptionalFiles As New List(Of ModpackOptionalFile)
        ''' <summary>能否被插件静默安装（带启动器与纯压缩包需要选目录，不能）</summary>
        Public SilentInstallable As Boolean = False
    End Class

    ''' <summary>
    ''' 只读识别一个整合包文件，不解压、不安装、不联网。
    ''' </summary>
    Public Function InspectModpack(File As String) As ModpackInspectResult
        Dim Result As New ModpackInspectResult With {.Name = PathUtils.GetFileNameWithoutExtension(File)}
        Using Archive As ZipArchive = FileUtils.OpenZip(File)
            Dim BaseFolder As String = ""
            Dim DetectTarget As Func(Of String, Integer) =
                Function(Prefix As String) As Integer
                    If Archive.GetEntry(Prefix & "mcbbs.packmeta") IsNot Nothing Then Return 3
                    If Archive.GetEntry(Prefix & "mmc-pack.json") IsNot Nothing Then Return 2
                    If Archive.GetEntry(Prefix & "modrinth.index.json") IsNot Nothing Then Return 4
                    If Archive.GetEntry(Prefix & "modpack.json") IsNot Nothing Then Return 1
                    If Archive.GetEntry(Prefix & "manifest.json") IsNot Nothing Then
                        Try
                            Dim Cf As JObject = Archive.GetEntry(Prefix & "manifest.json").Open().ReadString().DeserializeJson()
                            Return If(Cf("addons") Is Nothing, 0, 3)
                        Catch
                            Return 0
                        End Try
                    End If
                    If Archive.GetEntry(Prefix & "modpack.zip") IsNot Nothing OrElse Archive.GetEntry(Prefix & "modpack.mrpack") IsNot Nothing Then Return 9
                    Return -1
                End Function
            Result.PackType = DetectTarget("")
            If Result.PackType < 0 Then
                For Each Entry In Archive.Entries
                    Dim FullName As String = Entry.FullName
                    Dim Slash As Integer = FullName.LastIndexOf("/"c)
                    If Slash >= 0 Then
                        Dim Prefix As String = FullName.Substring(0, Slash + 1)
                        Dim T As Integer = DetectTarget(Prefix)
                        If T >= 0 Then
                            Result.PackType = T
                            BaseFolder = Prefix
                            Exit For
                        End If
                    End If
                Next
            End If

            Result.Format = If(Result.PackType >= 0 AndAlso Result.PackType <= 4,
                {"curseforge", "hmcl", "mmc", "mcbbs", "modrinth"}(Result.PackType),
                If(Result.PackType = 9, "launcher", "archive"))
            Result.SilentInstallable = Result.PackType >= 0 AndAlso Result.PackType <= 4

            Dim ReadJson As Func(Of String, JObject) =
                Function(Name As String) As JObject
                    Dim Entry = Archive.GetEntry(BaseFolder & Name)
                    If Entry Is Nothing Then Return Nothing
                    Try
                        Return Entry.Open().ReadString().DeserializeJson()
                    Catch
                        Return Nothing
                    End Try
                End Function
            Dim TextOf As Func(Of JToken, String) = Function(Tok) If(Tok Is Nothing, "", Tok.ToString())

            Select Case Result.PackType
                Case 0 'CurseForge
                    Dim Json = ReadJson("manifest.json")
                    If Json IsNot Nothing Then
                        If Not String.IsNullOrWhiteSpace(TextOf(Json("name"))) Then Result.Name = TextOf(Json("name"))
                        Result.Version = TextOf(Json("version"))
                        Result.MinecraftVersion = TextOf(Json("minecraft")?("version"))
                        If Json("files") IsNot Nothing Then
                            Dim CfFiles = CType(Json("files"), JArray)
                            Result.FileCount = CfFiles.Count
                            For Each Item In CfFiles
                                If TextOf(Item("required")).ToLowerInvariant() <> "false" Then Continue For
                                Dim FileId As String = TextOf(Item("fileID"))
                                If FileId = "" Then Continue For
                                Result.OptionalFiles.Add(New ModpackOptionalFile With {
                                    .Key = FileId,
                                    .Name = $"项目 {TextOf(Item("projectID"))} / 文件 {FileId}"})
                            Next
                            Result.OptionalCount = Result.OptionalFiles.Count
                        End If
                        Dim LoaderId As String = TextOf(Json("minecraft")?("modLoaders")?.First?("id"))
                        If LoaderId <> "" Then
                            Dim Parts = LoaderId.Split("-"c)
                            Result.Loader = Parts(0)
                            If Parts.Length > 1 Then Result.LoaderVersion = Parts(1)
                        End If
                    End If
                Case 4 'Modrinth
                    Dim Json = ReadJson("modrinth.index.json")
                    If Json IsNot Nothing Then
                        If Not String.IsNullOrWhiteSpace(TextOf(Json("name"))) Then Result.Name = TextOf(Json("name"))
                        Result.Version = TextOf(Json("versionId"))
                        Result.MinecraftVersion = TextOf(Json("dependencies")?("minecraft"))
                        Dim Files = TryCast(Json("files"), JArray)
                        If Files IsNot Nothing Then
                            Result.FileCount = Files.Count
                            For Each F In Files
                                If TextOf(F("env")?("client")) <> "optional" Then Continue For
                                Dim RelPath As String = TextOf(F("path"))
                                Result.OptionalFiles.Add(New ModpackOptionalFile With {
                                    .Key = RelPath,
                                    .Name = PathUtils.GetLastPart(RelPath),
                                    .Target = RelPath})
                            Next
                            Result.OptionalCount = Result.OptionalFiles.Count
                        End If
                        Dim LoaderPairs As String()() = {({"forge", "forge"}), ({"neoforge", "neoforge"}), ({"fabric-loader", "fabric"}), ({"quilt-loader", "quilt"})}
                        For Each Pair As String() In LoaderPairs
                            Dim Ver As String = TextOf(Json("dependencies")?(Pair(0)))
                            If Ver <> "" Then
                                Result.Loader = Pair(1)
                                Result.LoaderVersion = Ver
                                Exit For
                            End If
                        Next
                    End If
                Case 2 'MultiMC
                    Dim Json = ReadJson("mmc-pack.json")
                    If Json IsNot Nothing AndAlso Json("components") IsNot Nothing Then
                        For Each Comp In CType(Json("components"), JArray)
                            Dim Uid As String = TextOf(Comp("uid"))
                            Dim Ver As String = TextOf(Comp("version"))
                            Select Case Uid
                                Case "net.minecraft"
                                    Result.MinecraftVersion = Ver
                                Case "net.minecraftforge", "net.neoforged"
                                    Result.Loader = "forge"
                                    Result.LoaderVersion = Ver
                                Case "net.fabricmc.fabric-loader"
                                    Result.Loader = "fabric"
                                    Result.LoaderVersion = Ver
                                Case "org.quiltmc.quilt-loader"
                                    Result.Loader = "quilt"
                                    Result.LoaderVersion = Ver
                            End Select
                        Next
                    End If
                    '名称优先用 mmc-pack.json 的 name，其次 instance.cfg 的 name=，都没有才用文件名
                    Dim MmcName As String = If(Json Is Nothing, "", TextOf(Json("name")))
                    If String.IsNullOrWhiteSpace(MmcName) Then
                        Try
                            Dim CfgEntry = Archive.GetEntry(BaseFolder & "instance.cfg")
                            If CfgEntry IsNot Nothing Then
                                For Each CfgLine In CfgEntry.Open().ReadString().Split(New String() {ControlChars.CrLf, ControlChars.Lf}, StringSplitOptions.RemoveEmptyEntries)
                                    If CfgLine.StartsWith("name=", StringComparison.OrdinalIgnoreCase) Then
                                        MmcName = CfgLine.Substring(5).Trim()
                                        Exit For
                                    End If
                                Next
                            End If
                        Catch
                        End Try
                    End If
                    If Not String.IsNullOrWhiteSpace(MmcName) Then Result.Name = MmcName
                Case 1 'HMCL
                    Dim Json = ReadJson("modpack.json")
                    If Json IsNot Nothing Then
                        If Not String.IsNullOrWhiteSpace(TextOf(Json("name"))) Then Result.Name = TextOf(Json("name"))
                        Result.Version = TextOf(Json("version"))
                        Result.MinecraftVersion = If(TextOf(Json("gameVersion")) <> "", TextOf(Json("gameVersion")), TextOf(Json("mcversion")))
                    End If
                Case 3 'MCBBS
                    Dim Json = ReadJson("mcbbs.packmeta")
                    If Json Is Nothing Then Json = ReadJson("manifest.json")
                    If Json IsNot Nothing Then
                        If Not String.IsNullOrWhiteSpace(TextOf(Json("name"))) Then Result.Name = TextOf(Json("name"))
                        Result.Version = TextOf(Json("version"))
                        Result.MinecraftVersion = TextOf(Json("mcversion"))
                    End If
                    'packmeta 通常只有名字和版本，MC 与加载器要回到 manifest.json 里找
                    If String.IsNullOrWhiteSpace(Result.MinecraftVersion) OrElse String.IsNullOrWhiteSpace(Result.Loader) Then
                        Dim Man = ReadJson("manifest.json")
                        If Man IsNot Nothing Then
                            If String.IsNullOrWhiteSpace(Result.MinecraftVersion) Then
                                Result.MinecraftVersion = TextOf(Man("minecraft")?("version"))
                            End If
                            If String.IsNullOrWhiteSpace(Result.Loader) Then
                                Dim LoaderId As String = TextOf(Man("minecraft")?("modLoaders")?.First?("id"))
                                If LoaderId <> "" Then
                                    Dim Parts = LoaderId.Split("-"c)
                                    Result.Loader = Parts(0)
                                    If Parts.Length > 1 Then Result.LoaderVersion = Parts(1)
                                End If
                            End If
                        End If
                    End If
            End Select
        End Using
        Return Result
    End Function


End Module
