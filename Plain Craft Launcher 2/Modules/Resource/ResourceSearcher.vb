Public Class ResourceSearcher
    Public Const RESULT_PAGE_SIZE = 40
    Private Shared ReadOnly CurseForgeClassIds As New Dictionary(Of ResourceTypes, Integer) From {
        {ResourceTypes.Mod, 6}, {ResourceTypes.ModPack, 4471}, {ResourceTypes.DataPack, 6945},
        {ResourceTypes.Shader, 6552}, {ResourceTypes.ResourcePack, 12}, {ResourceTypes.Map, 17}}

    '输入
    Public Class SearchRequest

        '结果要求
        ''' <summary>
        ''' 结果存储器，会从中获取需加载的页面等。
        ''' 加载后也应输出到此处。
        ''' </summary>
        Public Storage As SearchResult
        ''' <summary>
        ''' 应当尽量达成的结果数量。
        ''' </summary>
        Public TargetResultCount As Integer
        ''' <summary>
        ''' 根据加载位置记录，是否还可以继续获取内容。
        ''' </summary>
        Public ReadOnly Property CanContinue As Boolean
            Get
                Return Storage.CurseForgeTotal = -1 OrElse Storage.ModrinthTotal = -1 OrElse
                    Storage.CurseForgeOffset < Storage.CurseForgeTotal OrElse Storage.ModrinthOffset < Storage.ModrinthTotal
            End Get
        End Property

        '输入内容

        ''' <summary>
        ''' 筛选资源种类。
        ''' </summary>
        Public Type As ResourceTypes
        ''' <summary>
        ''' 筛选资源标签。格式例如 "406/worldgen"，分别是 CurseForge 和 Modrinth 的 ID。
        ''' </summary>
        Public Tags As String() = {}
        Public ReadOnly Property CurseForgeTags As IEnumerable(Of String)
            Get
                Return Tags.Select(Function(t) t.BeforeFirst("/")).Where(Function(t) t <> "")
            End Get
        End Property
        Public ReadOnly Property ModrinthTags As IEnumerable(Of String)
            Get
                Return Tags.Select(Function(t) t.AfterLast("/")).Where(Function(t) t <> "")
            End Get
        End Property
        ''' <summary>
        ''' 筛选 Mod 加载器类别。
        ''' <see cref="ModLoaders.None"/> 代表不筛选。
        ''' </summary>
        Public ModLoaders As ModLoaders = ModLoaders.None
        ''' <summary>
        ''' 筛选 MC 版本。
        ''' </summary>
        Public GameVersions As String() = {}
        Public ReadOnly Property GameVersion As String
            Get
                Return If(GameVersions.Length = 1, GameVersions(0), Nothing)
            End Get
        End Property
        ''' <summary>
        ''' 搜索的初始内容。
        ''' </summary>
        Public SearchText As String = Nothing
        ''' <summary>
        ''' 允许的来源。
        ''' </summary>
        Public Sources As ResourcePlatforms = ResourcePlatforms.Any
        ''' <summary>
        ''' 是否跳过默认首页磁盘 SWR 缓存（手动刷新或后台静默刷新时为 True）。
        ''' </summary>
        Public BypassDiskCache As Boolean = False
        ''' <summary>
        ''' 是否禁用双源渐进展示（后台静默刷新等场景下等待全部来源完成后一次落盘）。
        ''' </summary>
        Public DisableProgressive As Boolean = False
        Public Sub New(Type As ResourceTypes, Storage As SearchResult, TargetResultCount As Integer)
            Me.Type = Type
            Me.Storage = Storage
            Me.TargetResultCount = TargetResultCount
        End Sub

        '构造请求

        Friend Function WithoutLoaderFilter() As SearchRequest
            Dim Copy = DirectCast(MemberwiseClone(), SearchRequest)
            Copy.ModLoaders = ModLoaders.None
            Return Copy
        End Function

        ''' <summary>
        ''' 获取对应的 CurseForge API 请求链接。
        ''' </summary>
        Public Iterator Function GetCurseForgeAddresses(SearchText As String) As IEnumerable(Of String)
            '应用筛选参数
            Dim Address As String = $"https://api.curseforge.com/v1/mods/search?gameId=432&sortField=2&sortOrder=desc&pageSize={RESULT_PAGE_SIZE}"
            Dim ClassId As Integer
            If CurseForgeClassIds.TryGetValue(Type, ClassId) Then Address += "&classId=" & ClassId
            If ModLoaders <> ModLoaders.None Then
                Address += "&modLoaderTypes=[" & ModLoaders.Flags.Select(Function(l) Resource.ToCurseForgeModLoaderType(l).ToString).Join(",") & "]"
            End If
            If Not String.IsNullOrEmpty(SearchText) Then Address += "&searchFilter=" & StringUtils.UrlEscape(SearchText)
            'CurseForge 的 categoryIds 取交集，逐个标签请求后合并；每次最多四个游戏版本
            For Each Category In CurseForgeTags.DefaultIfEmpty()
                For i = 0 To Math.Max(0, GameVersions.Length - 1) Step 4
                    Dim Url = Address
                    If Category IsNot Nothing Then Url += "&categoryId=" & Category
                    If GameVersions.Any Then Url += "&gameVersions=" & StringUtils.UrlEscape(New JArray(GameVersions.Skip(i).Take(4)).ToString(Formatting.None))
                    Yield Url
                Next
            Next
        End Function
        ''' <summary>
        ''' 获取对应的 Modrinth API 请求链接。
        ''' </summary>
        Public Function GetModrinthAddress(SearchText As String) As String
            '应用筛选参数
            Dim Address As String = $"https://api.modrinth.com/v2/search?limit={RESULT_PAGE_SIZE}&index=relevance"
            If Not String.IsNullOrEmpty(SearchText) Then Address += "&query=" & StringUtils.UrlEscape(SearchText)
            If Storage.ModrinthOffset > 0 Then Address += "&offset=" & Storage.ModrinthOffset
            'facets=[["categories:'game-mechanics'"],["categories:forge","categories:fabric"],["versions:1.19.3"],["project_type:mod"]]
            Dim Facets As New JArray From {New JArray($"project_type:{Type.ToString.Lower}")}
            If Tags.Any Then Facets.Add(New JArray(ModrinthTags.Select(Function(t) $"categories:{t}")))
            If ModLoaders <> ModLoaders.None Then
                Facets.Add(New JArray(ModLoaders.Flags.Select(Function(f) $"categories:{f.ToString.Lower}")))
            End If
            If GameVersions.Any Then Facets.Add(New JArray(GameVersions.Select(Function(v) $"versions:{v}")))
            Address += "&facets=" & StringUtils.UrlEscape(Facets.ToString(Formatting.None))
            Return Address
        End Function

        '相同判断
        Public Overrides Function Equals(obj As Object) As Boolean
            Dim request = TryCast(obj, SearchRequest)
            Return request IsNot Nothing AndAlso
                Type = request.Type AndAlso TargetResultCount = request.TargetResultCount AndAlso
                Tags.SequenceEqual(request.Tags) AndAlso ModLoaders = request.ModLoaders AndAlso Sources = request.Sources AndAlso
                GameVersions.SequenceEqual(request.GameVersions) AndAlso SearchText = request.SearchText
        End Function
        Public Shared Operator =(left As SearchRequest, right As SearchRequest) As Boolean
            Return EqualityComparer(Of SearchRequest).Default.Equals(left, right)
        End Operator
        Public Shared Operator <>(left As SearchRequest, right As SearchRequest) As Boolean
            Return Not left = right
        End Operator
        Public Overrides Function GetHashCode() As Integer
            Return (Type, Tags.Join(","), ModLoaders, GameVersions.Join(","), SearchText, Sources, TargetResultCount).GetHashCode()
        End Function

    End Class

    '输出
    Public Class SearchResult

        '加载位置记录

        Public CurseForgeOffset As Integer = 0
        Public CurseForgeTotal As Integer = -1
        Public CurseForgePages As New Dictionary(Of String, (Offset As Integer, Total As Integer))

        Public ModrinthOffset As Integer = 0
        Public ModrinthTotal As Integer = -1

        '结果列表

        ''' <summary>
        ''' 可供展示的所有工程的列表。
        ''' </summary>
        Public Results As New List(Of ResourceProject)
        ''' <summary>
        ''' 在本次搜索筛选后，各个 Project 实际支持的加载器。
        ''' <para/>键为 <see cref="ResourceProject.Id"/>。
        ''' </summary>
        Public ProjectModLoaders As New Dictionary(Of String, ModLoaders)
        ''' <summary>
        ''' 当前的错误信息。如果没有则为 Nothing。
        ''' </summary>
        Public ErrorMessage As String = Nothing

        '渐进双源加载状态

        ''' <summary>
        ''' 仍在后台拉取的平台；Nothing 表示所有来源都已完成或非渐进加载。
        ''' </summary>
        Public PendingPlatform As ResourcePlatforms? = Nothing
        ''' <summary>
        ''' 最近一次在后台补充完成的平台，供界面提示条与左下角 Hint 展示。
        ''' </summary>
        Public LastCompletedPlatform As ResourcePlatforms? = Nothing
        ''' <summary>
        ''' 后台补充源合入的新增条数。
        ''' </summary>
        Public PendingMergedCount As Integer = 0
        ''' <summary>
        ''' 后台补充源已合入 Storage.Results，但界面因用户已滚动/悬停尚未重绘。
        ''' </summary>
        Public HasUnappliedMerge As Boolean = False
        ''' <summary>
        ''' 后台补充源完成后的回调：(Storage, AddedCount, ErrorMessage)。在后台线程触发。
        ''' </summary>
        Public OnBackgroundSourceDone As Action(Of SearchResult, Integer, String) = Nothing
        Friend PendingCancel As CancellationTokenSource = Nothing
        Friend ReadOnly SyncLockObj As New Object

        ''' <summary>
        ''' 安全取消仍在后台执行的补充源请求。
        ''' </summary>
        Public Sub CancelPending()
            Dim Cts As CancellationTokenSource = Nothing
            SyncLock SyncLockObj
                Cts = PendingCancel
                PendingCancel = Nothing
                PendingPlatform = Nothing
            End SyncLock
            If Cts IsNot Nothing Then
                Try
                    Cts.Cancel()
                Catch
                End Try
            End If
        End Sub

    End Class

#Region "默认首页列表磁盘 SWR 缓存与图标预取"

    Private Const DiskCacheFreshMs As Long = 30L * 60L * 1000L '30 分钟内视为新鲜
    Private Const DiskCacheMaxMs As Long = 24L * 60L * 60L * 1000L '超过 24 小时视为失效
    Private Const ProgressiveGraceMs As Long = 600L '首个源完成后再等另一源 600ms，超时则先展示
    Friend Shared CacheDirOverride As String = Nothing
    Private Shared ReadOnly BackgroundRefreshInFlight As New ConcurrentDictionary(Of String, Byte)

    Friend Shared Function BuildDefaultListCacheKey(Type As ResourceTypes, GameVersions As String(), ModLoaders As ModLoaders) As String
        If (GameVersions Is Nothing OrElse GameVersions.Length = 0) AndAlso ModLoaders = ModLoaders.None Then
            Return CInt(Type).ToString()
        End If
        Dim VerPart As String = If(GameVersions Is Nothing OrElse GameVersions.Length = 0, "",
            String.Join(",", GameVersions.Select(Function(v) v.Trim().Lower).OrderBy(Function(v) v, StringComparer.Ordinal)))
        For Each BadChar In Path.GetInvalidFileNameChars()
            VerPart = VerPart.Replace(BadChar, "-"c)
        Next
        VerPart = VerPart.Replace("/"c, "-"c).Replace("\"c, "-"c).Replace(":"c, "-"c)
        Return $"{CInt(Type)}_{VerPart}_{CInt(ModLoaders)}"
    End Function

    Friend Shared Function GetDefaultListCachePath(Type As ResourceTypes) As String
        Return GetDefaultListCachePathForFilter(Type, Nothing, ModLoaders.None)
    End Function

    Friend Shared Function GetDefaultListCachePathForFilter(Type As ResourceTypes, GameVersions As String(), ModLoaders As ModLoaders) As String
        Dim Dir As String = If(String.IsNullOrEmpty(CacheDirOverride), PathTemp & "Cache\ResourceList\", CacheDirOverride)
        Return Path.Combine(Dir, BuildDefaultListCacheKey(Type, GameVersions, ModLoaders) & ".json")
    End Function

    Private Shared Function IsDefaultFirstPageRequest(Request As SearchRequest, RawSearchText As String, ExistingCount As Integer) As Boolean
        Return ExistingCount = 0 AndAlso
            String.IsNullOrEmpty(RawSearchText) AndAlso
            (Request.GameVersions Is Nothing OrElse Request.GameVersions.Length <= 1) AndAlso
            (Request.Tags Is Nothing OrElse Request.Tags.Length = 0) AndAlso
            Request.Sources = ResourcePlatforms.Any AndAlso
            Request.TargetResultCount <= RESULT_PAGE_SIZE
    End Function

    Friend Shared Function TryLoadDefaultListCache(Type As ResourceTypes, Target As SearchResult, ByRef IsStale As Boolean) As Boolean
        Return TryLoadDefaultListCacheForFilter(Type, Nothing, ModLoaders.None, Target, IsStale)
    End Function

    Friend Shared Function TryLoadDefaultListCacheForFilter(Type As ResourceTypes, GameVersions As String(), ModLoaders As ModLoaders, Target As SearchResult, ByRef IsStale As Boolean) As Boolean
        IsStale = False
        Dim CachePath As String = GetDefaultListCachePathForFilter(Type, GameVersions, ModLoaders)
        If Not File.Exists(CachePath) Then Return False
        Try
            Dim Root As JObject = JObject.Parse(File.ReadAllText(CachePath, Encoding.UTF8))
            Dim SavedUtcToken = Root("SavedUtc")
            If SavedUtcToken Is Nothing Then Throw New FormatException("缺少 SavedUtc")
            Dim SavedUtc As DateTime = SavedUtcToken.ToObject(Of DateTime)().ToUniversalTime()
            Dim AgeMs As Double = (DateTime.UtcNow - SavedUtc).TotalMilliseconds
            If AgeMs < 0 OrElse AgeMs >= DiskCacheMaxMs Then Return False

            Dim ProjectsArray As JArray = TryCast(Root("Projects"), JArray)
            If ProjectsArray Is Nothing OrElse ProjectsArray.Count = 0 Then Return False
            Dim Loaded As New List(Of ResourceProject)
            For Each Entry As JToken In ProjectsArray
                Dim Obj As JObject = TryCast(Entry, JObject)
                If Obj Is Nothing Then Continue For
                Loaded.Add(New ResourceProject(Obj))
            Next
            If Loaded.Count = 0 Then Return False

            SyncLock Target.SyncLockObj
                Target.Results.Clear()
                Target.Results.AddRange(Loaded)
                Target.ProjectModLoaders.Clear()
                Dim LoadersObj As JObject = TryCast(Root("ProjectModLoaders"), JObject)
                If LoadersObj IsNot Nothing Then
                    For Each Prop In LoadersObj.Properties()
                        Target.ProjectModLoaders(Prop.Name) = CType(Prop.Value.ToObject(Of Integer)(), ModLoaders)
                    Next
                End If
                Target.CurseForgeOffset = If(Root("CurseForgeOffset") Is Nothing, 0, Root("CurseForgeOffset").ToObject(Of Integer)())
                Target.CurseForgeTotal = If(Root("CurseForgeTotal") Is Nothing, -1, Root("CurseForgeTotal").ToObject(Of Integer)())
                Target.CurseForgePages = New Dictionary(Of String, (Offset As Integer, Total As Integer))
                Dim CfPagesObj As JObject = TryCast(Root("CurseForgePages"), JObject)
                If CfPagesObj IsNot Nothing Then
                    For Each Prop In CfPagesObj.Properties()
                        Dim Pair = TryCast(Prop.Value, JObject)
                        If Pair IsNot Nothing Then
                            Target.CurseForgePages(Prop.Name) = (
                                If(Pair("Offset") Is Nothing, 0, Pair("Offset").ToObject(Of Integer)()),
                                If(Pair("Total") Is Nothing, -1, Pair("Total").ToObject(Of Integer)()))
                        End If
                    Next
                End If
                Target.ModrinthOffset = If(Root("ModrinthOffset") Is Nothing, 0, Root("ModrinthOffset").ToObject(Of Integer)())
                Target.ModrinthTotal = If(Root("ModrinthTotal") Is Nothing, -1, Root("ModrinthTotal").ToObject(Of Integer)())
                Target.ErrorMessage = Nothing
                Target.PendingPlatform = Nothing
                Target.HasUnappliedMerge = False
            End SyncLock
            IsStale = (AgeMs >= DiskCacheFreshMs)
            Logger.Info($"命中默认资源列表磁盘缓存（类型 {Type}，{Loaded.Count} 项，已缓存 {Math.Round(AgeMs / 60000.0, 1)} 分钟，过期={IsStale}）")
            Return True
        Catch ex As Exception
            Logger.Warn(ex, $"读取默认资源列表缓存失败，已删除损坏缓存（{CachePath}）")
            Try
                File.Delete(CachePath)
            Catch
            End Try
            Return False
        End Try
    End Function

    Friend Shared Sub SaveDefaultListCache(Type As ResourceTypes, Source As SearchResult)
        SaveDefaultListCacheForFilter(Type, Nothing, ModLoaders.None, Source)
    End Sub

    Friend Shared Sub SaveDefaultListCacheForFilter(Type As ResourceTypes, GameVersions As String(), ModLoaders As ModLoaders, Source As SearchResult)
        Dim CachePath As String = GetDefaultListCachePathForFilter(Type, GameVersions, ModLoaders)
        Dim TempPath As String = CachePath & "." & Guid.NewGuid().ToString("N") & ".tmp"
        Try
            Dim Root As New JObject
            Dim ProjectsArray As New JArray
            SyncLock Source.SyncLockObj
                If Source.Results.Count = 0 Then Return
                Root("SavedUtc") = DateTime.UtcNow.ToString("o")
                Root("CurseForgeOffset") = Source.CurseForgeOffset
                Root("CurseForgeTotal") = Source.CurseForgeTotal
                If Source.CurseForgePages IsNot Nothing AndAlso Source.CurseForgePages.Count > 0 Then
                    Dim CfPagesObj As New JObject
                    For Each kv In Source.CurseForgePages
                        CfPagesObj(kv.Key) = New JObject From {{"Offset", kv.Value.Offset}, {"Total", kv.Value.Total}}
                    Next
                    Root("CurseForgePages") = CfPagesObj
                End If
                If Source.ProjectModLoaders IsNot Nothing AndAlso Source.ProjectModLoaders.Count > 0 Then
                    Dim LoadersObj As New JObject
                    For Each kv In Source.ProjectModLoaders
                        LoadersObj(kv.Key) = CInt(kv.Value)
                    Next
                    Root("ProjectModLoaders") = LoadersObj
                End If
                Root("ModrinthOffset") = Source.ModrinthOffset
                Root("ModrinthTotal") = Source.ModrinthTotal
                For Each Project In Source.Results
                    ProjectsArray.Add(Project.ToJson())
                Next
            End SyncLock
            Root("Projects") = ProjectsArray
            Dim Dir As String = Path.GetDirectoryName(CachePath)
            If Not String.IsNullOrEmpty(Dir) Then Directory.CreateDirectory(Dir)
            File.WriteAllText(TempPath, Root.ToString(Newtonsoft.Json.Formatting.None), New UTF8Encoding(False))
            If File.Exists(CachePath) Then
                Try
                    File.Replace(TempPath, CachePath, Nothing, True)
                    Return
                Catch
                    Try
                        File.Delete(CachePath)
                    Catch
                    End Try
                End Try
            End If
            File.Move(TempPath, CachePath)
        Catch ex As Exception
            Logger.Warn(ex, $"保存默认资源列表缓存失败（{CachePath}）")
            Try
                If File.Exists(TempPath) Then File.Delete(TempPath)
            Catch
            End Try
        End Try
    End Sub

    Private Shared Sub TriggerBackgroundCacheRefresh(Type As ResourceTypes, GameVersions As String(), ModLoaders As ModLoaders)
        Dim Key As String = BuildDefaultListCacheKey(Type, GameVersions, ModLoaders)
        If Not BackgroundRefreshInFlight.TryAdd(Key, 0) Then Return
        Dim VerCopy As String() = If(GameVersions Is Nothing, New String() {}, CType(GameVersions.Clone(), String()))
        Threading.Tasks.Task.Run(
            Sub()
                Try
                    Dim BgStorage As New SearchResult
                    Dim BgRequest As New SearchRequest(Type, BgStorage, RESULT_PAGE_SIZE) With {
                        .GameVersions = VerCopy,
                        .ModLoaders = ModLoaders,
                        .BypassDiskCache = True,
                        .DisableProgressive = True
                    }
                    Dim BgLoader As New LoaderTask(Of SearchRequest, Integer)("社区资源缓存静默刷新", AddressOf Run)
                    BgLoader.Input = BgRequest
                    Run(BgLoader)
                Catch ex As Exception
                    Logger.Trace($"后台静默刷新资源缓存跳过（键 {Key}）：{ex.Message}")
                Finally
                    Dim Ignored As Byte
                    BackgroundRefreshInFlight.TryRemove(Key, Ignored)
                End Try
            End Sub)
    End Sub

    Private Shared Sub PrefetchTopLogos(Projects As IEnumerable(Of ResourceProject), Optional Count As Integer = 18)
        If Projects Is Nothing Then Return
        Dim n As Integer = 0
        For Each Project In Projects
            If n >= Count Then Exit For
            Project?.PrefetchLogo()
            n += 1
        Next
    End Sub

    Private Shared Function DeduplicateResults(RawResults As List(Of ResourceProject), Existing As IEnumerable(Of ResourceProject)) As List(Of ResourceProject)
        '多标签、分批版本和中文直查可能命中同一项目，先按 ID 合并，再将 CurseForge 排在 Modrinth 前面做跨平台匹配
        Dim Ordered = RawResults.DistinctBy(Function(p) p.Id).OrderByDescending(Function(p) p.Platform = ResourcePlatforms.CurseForge).ToList()
        Ordered = Ordered.Distinct(Function(a, b) a.IsLike(b)).ToList()
        If Existing IsNot Nothing Then
            Dim ExistingList = Existing.ToList()
            Ordered = Ordered.Where(Function(r) Not ExistingList.Any(Function(b) r.IsLike(b))).ToList()
        End If
        Return Ordered
    End Function

    Private Shared Function SortProjectsByScore(Items As IEnumerable(Of ResourceProject), RequestType As ResourceTypes, RawSearchText As String, IsChineseSearch As Boolean) As List(Of ResourceProject)
        Dim ItemList = Items.ToList()
        If ItemList.Count = 0 Then Return ItemList
        Dim Scores As New Dictionary(Of ResourceProject, Double) '排序分
        Dim GetDownloadCountMult =
        Function(Project As ResourceProject) As Double
            Select Case RequestType
                Case ResourceTypes.ModPack
                    Return If(Project.Platform = ResourcePlatforms.CurseForge, 1, 4)
                Case ResourceTypes.DataPack
                    Return If(Project.Platform = ResourcePlatforms.CurseForge, 7, 1)
                Case ResourceTypes.Mod, ResourceTypes.ResourcePack, ResourceTypes.Shader
                    Return If(Project.Platform = ResourcePlatforms.CurseForge, 1, 2)
                Case Else
                    Return 1
            End Select
        End Function
        If String.IsNullOrEmpty(RawSearchText) Then
            '如果没有搜索文本，按下载量将结果排序
            For Each Result As ResourceProject In ItemList
                Scores(Result) = Result.DownloadCount * GetDownloadCountMult(Result)
            Next
        Else
            '如果有搜索文本，按关联度将结果排序
            '排序分 = 搜索相对相似度 (1) + 下载量权重 (对数，10 亿时为 1) + 有中文名 (0.2)
            Dim SearchEntries As New List(Of SearchEntry(Of ResourceProject))
            For Each Result As ResourceProject In ItemList
                Scores(Result) = If(Result.WikiId > 0, 0.2, 0) +
                           Math.Log10(Math.Max(Result.DownloadCount, 1) * GetDownloadCountMult(Result)) / 9
                SearchEntries.Add(New SearchEntry(Of ResourceProject) With {.Item = Result, .SearchSource = New List(Of SearchSource) From {
                    New SearchSource(If(IsChineseSearch, Result.TranslatedName, Result.RawName).Split("/"c, True), 1),
                    New SearchSource(Result.Description, 0.05)}})
            Next
            Dim SearchResult = Search(SearchEntries, RawSearchText, 10000, -1)
            For Each OneResult In SearchResult
                Scores(OneResult.Item) +=
                    If(OneResult.AbsoluteRight, 10, OneResult.Similarity) /
                    If(SearchResult.First.AbsoluteRight, 10, SearchResult.First.Similarity) '最高 1 分的相似度分
            Next
        End If
        Return Scores.OrderByDescending(Function(s) s.Value).Select(Function(r) r.Key).ToList()
    End Function

    Private Shared Function BuildPartialErrorMessage(Errors As IEnumerable(Of (Ex As Exception, Source As ResourcePlatforms))) As String
        If Errors.Any(Function(e) e.Source = ResourcePlatforms.CurseForge) Then
            Return $"无法连接到 CurseForge，所以目前仅显示了来自 Modrinth 的内容，搜索结果可能不全。{vbCrLf}" &
                If(Environment.OSVersion.Version.Major < 10, "CurseForge 官方已终止对老版本 Windows 的支持，需要升级 Windows 才能恢复。", "请稍后再试，或使用 VPN 改善网络环境。")
        Else
            Return $"无法连接到 Modrinth，所以目前仅显示了来自 CurseForge 的内容，搜索结果可能不全。{vbCrLf}" &
                "请稍后再试，或使用 VPN 改善网络环境。"
        End If
    End Function

    Private Shared Sub TranslateProjectsAsync(Projects As IEnumerable(Of ResourceProject))
        If Projects Is Nothing OrElse Not Settings.Get(Of Boolean)("ToolDownloadTranslateDescription") Then Return
        Static CacheProject As New JsonConfigProvider(PathTemp & "Cache\ResourceTranslation.json")
        Static AttemptedProject As New ConcurrentDictionary(Of (Key As String, Original As String), Boolean)
        Dim PendingProject As New List(Of (Project As ResourceProject, Key As String))
        For Each Project In Projects
            If Project Is Nothing OrElse String.IsNullOrWhiteSpace(Project.Description) Then Continue For
            Dim Key = $"{Project.Platform}:{Project.Id}"
            Dim Entry = TryCast(CacheProject.Read(Of JToken)(Key, Nothing, False), JObject)
            If Entry?("Original")?.ToString() = Project.Description AndAlso Not String.IsNullOrWhiteSpace(Entry("Text")?.ToString()) Then
                Project.ChineseDescription = Entry("Text").ToString()
            ElseIf AttemptedProject.TryAdd((Key, Project.Description), True) Then
                PendingProject.Add((Project, Key))
            End If
        Next
        For Each Batch In PendingProject.GroupBy(Function(p) p.Project.Platform)
            RunInNewThread(
            Sub()
                Try
                    '拼接请求
                    Dim ProjectMap = Batch.ToDictionary(Function(p) p.Project.Id)
                    Dim IsCF = Batch.Key = ResourcePlatforms.CurseForge
                    Dim Url = "https://mod.mcimirror.top/translate/" & If(IsCF, "curseforge", "modrinth")
                    Dim Body As New JObject
                    If IsCF Then
                        Body("modids") = JArray.FromObject(ProjectMap.Keys.Select(Function(Id) CInt(Id)))
                    Else
                        Body("project_ids") = JArray.FromObject(ProjectMap.Keys)
                    End If
                    Dim Results = JArray.Parse(NetRequestByClientRetry(Url, HttpMethod.Post, Content:=Body.ToString(), ContentType:="application/json", RequireJson:=True, Encoding:=Encoding.UTF8))
                    Dim IdField = If(IsCF, "modid", "project_id")
                    '处理结果
                    For Each Result As JObject In Results
                        Dim Target = ProjectMap.GetOrDefault(If(Result(IdField)?.ToString(), ""))
                        If Target.Project Is Nothing Then Continue For
                        Dim Translation As String = Result("translated")
                        If String.IsNullOrWhiteSpace(Translation) OrElse Target.Project.Description <> CStr(Result("original")) Then Continue For
                        Target.Project.SetTranslation(Translation)
                        CacheProject.Set(Of JToken)(Target.Key, New JObject From {{"Original", Target.Project.Description}, {"Text", Translation}}, False)
                    Next
                Catch ex As Exception
                    Logger.Warn(ex, $"获取 {Batch.Key} 资源中文简介失败")
                End Try
            End Sub, $"{Batch.Key} Translation")
        Next
    End Sub

#End Region

    ''' <summary>
    ''' 根据搜索请求获取一系列的工程列表。
    ''' </summary>
    Public Shared Function GetLoader(InputDelegate As Func(Of SearchRequest)) As LoaderTask(Of SearchRequest, Integer)
        Return New LoaderTask(Of SearchRequest, Integer)("社区资源获取", AddressOf Run, InputDelegate) With {.ReloadTimeout = 60 * 1000}
    End Function
    Private Shared Sub FilterModrinthProjectsByVersion(ProjectList As List(Of ResourceProject), Request As SearchRequest, Storage As SearchResult, CancelToken As CancellationToken, Task As LoaderTask(Of SearchRequest, Integer))
        Dim ProjectIds = ProjectList.Where(Function(p) p.Platform = ResourcePlatforms.Modrinth).Select(Function(p) p.Id).Distinct().ToList()
        If Not ProjectIds.Any() Then Return
        Dim Versions As New List(Of JToken)
        For i = 0 To ProjectIds.Count - 1 Step 100 '每次最多获取 100 个工程
            Dim Url = "https://api.modrinth.com/v2/versions?include_changelog=false&project_ids=" &
                StringUtils.UrlEscape(New JArray(ProjectIds.Skip(i).Take(100)).ToString(Newtonsoft.Json.Formatting.None)) &
                "&game_versions=" & StringUtils.UrlEscape(New JArray(Request.GameVersions).ToString(Newtonsoft.Json.Formatting.None))
            Versions.AddRange(CType(DlModRequest(Url, ExternalCancelToken:=CancelToken), JArray))
            If Task.Progress < 0.9 Then Task.Progress = Math.Min(0.9, Task.Progress + 0.1)
        Next
        Dim VersionsByProject = Versions.ToLookup(Function(v) v("project_id").ToString)
        SyncLock Storage.SyncLockObj
            ProjectList.KeepIf(
            Function(p)
                If p.Platform <> ResourcePlatforms.Modrinth Then Return True
                If Not VersionsByProject.Contains(p.Id) Then Return False
                Dim Loaders = VersionsByProject(p.Id).SelectMany(Function(v) v("loaders")).Select(Function(l) l.ToString).ToList
                Dim FilteredLoaders = Resource.ParseModLoaders(Loaders)
                Storage.ProjectModLoaders(p.Id) = FilteredLoaders
                Return Request.ModLoaders = ModLoaders.None OrElse (FilteredLoaders And Request.ModLoaders) <> ModLoaders.None
            End Function)
        End SyncLock
    End Sub

    Private Shared Sub Run(Task As LoaderTask(Of SearchRequest, Integer))
        Dim Request As SearchRequest = Task.Input
        If Task.IsCanceled Then Throw New OperationCanceledException '快速切换条件时，旧线程可能刚启动就读到了新请求
        Dim CacheModLoaders As ModLoaders = Request.ModLoaders
        Dim IsLegacyForge = Request.ModLoaders = ModLoaders.Forge AndAlso Request.GameVersion IsNot Nothing AndAlso
            McVersion.VersionToDrop(Request.GameVersion) < 140 '1.14 之前的 Forge 文件可能没有标注加载器，只放宽搜索条件，保留安装时所需的原始选择
        If IsLegacyForge Then Request = Request.WithoutLoaderFilter()
        Dim SearchThread = Thread.CurrentThread
        Dim Storage = Request.Storage '避免其他线程对 Request.Storage 重新进行了赋值

#Region "前置检查"

        If Not Request.Sources.HasFlagF(ResourcePlatforms.CurseForge) OrElse (Request.Tags.Any AndAlso Not Request.CurseForgeTags.Any) Then Storage.CurseForgeTotal = 0
        If Request.Type = ResourceTypes.Map OrElse Not Request.Sources.HasFlagF(ResourcePlatforms.Modrinth) OrElse (Request.Tags.Any AndAlso Not Request.ModrinthTags.Any) Then Storage.ModrinthTotal = 0
        If Storage.Results.Count >= Request.TargetResultCount Then
            Logger.Info($"已有 {Storage.Results.Count} 个结果，多于所需的 {Request.TargetResultCount} 个结果，结束处理")
            Return
        ElseIf Not Request.CanContinue Then
            If Not Storage.Results.Any() AndAlso Storage.ErrorMessage Is Nothing Then Storage.ErrorMessage = "所选来源不支持这些标签"
            Return
        End If

#End Region

#Region "中文搜索与默认首页 SWR 缓存"

        Dim RawSearchText As String = If(Request.SearchText, "").Trim.Lower
        Logger.Info($"工程列表搜索原始文本：{RawSearchText}")
        RawSearchText = StrConv(RawSearchText, VbStrConv.SimplifiedChinese) '繁体转简体

        Dim IsDefaultFirstPage As Boolean = IsDefaultFirstPageRequest(Request, RawSearchText, Storage.Results.Count)
        If IsDefaultFirstPage AndAlso Not Request.BypassDiskCache Then
            Dim IsCacheStale As Boolean = False
            If TryLoadDefaultListCacheForFilter(Request.Type, Request.GameVersions, CacheModLoaders, Storage, IsCacheStale) Then
                Dim CachedSnapshot As List(Of ResourceProject)
                SyncLock Storage.SyncLockObj
                    CachedSnapshot = New List(Of ResourceProject)(Storage.Results)
                End SyncLock
                PrefetchTopLogos(CachedSnapshot)
                TranslateProjectsAsync(CachedSnapshot)
                If IsCacheStale Then TriggerBackgroundCacheRefresh(Request.Type, Request.GameVersions, CacheModLoaders)
                Task.Progress = 1
                Return
            End If
        End If

        Dim IsChineseSearch As Boolean =
            RawSearchText.RegexCheck("[\u4e00-\u9fbb]") AndAlso
            (Request.Type = ResourceTypes.Mod OrElse Request.Type = ResourceTypes.DataPack) '目前仅对 Mod 和数据包进行中文搜索，注意整合包的名称可能已经有中文了
        Dim CurseForgeAltSearchText As String = Nothing, ModrinthAltSearchText As String = Nothing, ModrinthSlugs As New List(Of String) '从中文转为英文的替代搜索内容
        If IsChineseSearch Then
            '帮助方法：从搜索项提取可能的英文单词
            Dim ExtractWords =
            Function(Result As SearchEntry(Of WikiEntry), Source As ResourcePlatforms) As IEnumerable(Of String)
                '从各个可能的来源提取候选
                Dim Candidates As New List(Of String)
                If Result.Item.Slugs.ContainsKey(Source) Then
                    Candidates.Add(Result.Item.Slugs(Source).
                                   Replace("-", " ").Replace("/", " "))
                End If
                If Result.Item.ChineseName IsNot Nothing Then
                    Candidates.Add(Result.Item.ChineseName.
                                   AfterLast(" (").TrimEnd(") ").BeforeFirst(" - ").Replace("-", " ").Replace("/", " ").Replace(":", " ").Replace("(", " ").Replace(")", ""))
                End If
                '分词、清洗、去重
                Candidates = Candidates.
                    SelectMany(Function(c) c.Split(" ")).
                    Select(Function(w) w.TrimStart("{[(").TrimEnd("}])").Lower).
                    Where(
                    Function(w)
                        If w.Length <= 1 Then Return False '单字或空白
                        If {"the", "of", "mod", "and", "forge", "fabric", "for", "quilt", "neoforge"}.Contains(w) Then Return False '常见词
                        If Val(w) > 0 Then Return False '数字
                        If Not w.IsAsciiOnly Then Return False '非纯英文
                        Return True
                    End Function).Distinct.ToList
                '如果一个词可以由其他词拼成，则去掉这个词（例如将 ender io enderio 的 enderio 剔除，只保留 ender io）
                Dim CanForm As Func(Of String, Boolean) = Nothing
                CanForm = Function(s) Candidates.Contains(s) OrElse Candidates.Any(Function(c) s.StartsWith(c) AndAlso CanForm(s.Substring(c.Length)))
                Candidates = Candidates.Where(Function(w) Not Candidates.Any(Function(c) c.Length < w.Length AndAlso w.StartsWith(c) AndAlso CanForm(w.Substring(c.Length)))).ToList()
                Return Candidates
            End Function
            Dim GetSearchEntries =
            Iterator Function(Source As ResourcePlatforms)
                For Each Entry In WikiEntry.All.Value
                    If Not Entry.Slugs.ContainsKey(Source) Then Continue For
                    If Entry.ChineseName IsNot Nothing Then
                        Yield New SearchEntry(Of WikiEntry) With {.Item = Entry, .SearchSource = New List(Of SearchSource) From {
                            New SearchSource(StrConv(Entry.ChineseName.BeforeFirst(" ("), VbStrConv.SimplifiedChinese).Split("/"c, True), 1), '部分 Mod 有别名
                            New SearchSource(StrConv(Entry.ChineseName.AfterFirst(" ("), VbStrConv.SimplifiedChinese) & Entry.Slugs(Source), 0.5)
                        }}
                    Else
                        Yield New SearchEntry(Of WikiEntry) With {.Item = Entry, .SearchSource = New List(Of SearchSource) From {
                            New SearchSource(Entry.Slugs(Source), 0.5)
                        }}
                    End If
                Next
            End Function
            'CurseForge
            If Storage.CurseForgeTotal <> 0 Then
                '数据库搜索
                Static CurseForgeSearchEntries As List(Of SearchEntry(Of WikiEntry)) = GetSearchEntries(ResourcePlatforms.CurseForge).ToList()
                Dim CurseForgeSearchResults = Search(CurseForgeSearchEntries, RawSearchText, 100, 0.25)
                If CurseForgeSearchResults.Any Then
                    '选取目标（CurseForge 要求每个词都必须匹配上，所以只能选择一个 Mod 进行搜索）
                    Dim CurseForgeTarget =
                        If(CurseForgeSearchResults.First.AbsoluteRight,
                            CurseForgeSearchResults.Where(Function(s) s.AbsoluteRight).ToList, '优先使用所有完全匹配的
                            CurseForgeSearchResults.MaxByAll(Function(s) s.Similarity)). '其次使用所有相似度最高的
                        MaxBy(Function(s) s.Item.Popularity) '然后从中选择最受欢迎的那一个
                    '后处理
                    CurseForgeAltSearchText = ExtractWords(CurseForgeTarget, ResourcePlatforms.CurseForge).Join(" ")
                    Logger.Info($"中文搜索关键词（CurseForge）：{CurseForgeAltSearchText}")
                End If
            End If
            'Modrinth
            If Storage.ModrinthTotal <> 0 Then
                '数据库搜索
                Static ModrinthSearchEntries As List(Of SearchEntry(Of WikiEntry)) = GetSearchEntries(ResourcePlatforms.Modrinth).ToList()
                Dim ModrinthSearchResults = Search(ModrinthSearchEntries, RawSearchText, 100, 0.25)
                If ModrinthSearchResults.Any Then
                    '分词
                    Dim WordWeights As New Dictionary(Of String, Double) '各个单词及其出现的权重
                    For Each Result In ModrinthSearchResults
                        For Each Word In ExtractWords(Result, ResourcePlatforms.Modrinth)
                            If Not WordWeights.ContainsKey(Word) Then WordWeights.Add(Word, 0)
                            Dim Similarity = If(Result.SearchSource.Any(Function(s) s.Aliases.Contains(RawSearchText)), 1000, Result.Similarity) '完全匹配为 1000
                            WordWeights(Word) += Similarity * Result.Item.Popularity '权重 += 相似度 * 受欢迎程度
                        Next
                    Next
                    If WordWeights.Any Then ModrinthAltSearchText = WordWeights.MaxBy(Function(w) w.Value).Key
                    Logger.Info($"中文搜索关键词（Modrinth）：{ModrinthAltSearchText}")
                    '直接请求工程
                    ModrinthSlugs = ModrinthSearchResults.Take(100).Select(Function(r) r.Item.Slugs(ResourcePlatforms.Modrinth)).ToList
                End If
            End If
            '结束
            If String.IsNullOrEmpty(CurseForgeAltSearchText) Then Storage.CurseForgeTotal = 0
            If String.IsNullOrEmpty(ModrinthAltSearchText) Then Storage.ModrinthTotal = 0
            If Not Request.CanContinue AndAlso Not ModrinthSlugs.Any Then
                Storage.ErrorMessage = "无搜索结果，请尝试搜索其英文名称"
                Return
            End If
        End If
        Task.Progress = 0.05

#End Region

        Dim RealResults As New List(Of ResourceProject)
NextPage:
        Dim RawResults As List(Of ResourceProject)

#Region "从 CurseForge 和 Modrinth 获取结果列表，存储于 RawResults"

        Dim WorkThreads As New List(Of Thread)
        Dim Errors As New ConcurrentBag(Of (Ex As Exception, Source As ResourcePlatforms))
        Dim ModrinthOffset = Storage.ModrinthOffset
        Dim SearchResults As New ConcurrentBag(Of ResourceProject)

        Dim PendingCts As New CancellationTokenSource
        SyncLock Storage.SyncLockObj
            Storage.PendingCancel = PendingCts
            Storage.PendingPlatform = Nothing
            Storage.HasUnappliedMerge = False
        End SyncLock
        Dim HandedOffToWaiter As Boolean = False
        Dim NeedsModrinthVersionFilter As Boolean = Request.GameVersions.Any AndAlso (Request.Type = ResourceTypes.Mod OrElse Request.Type = ResourceTypes.ModPack)
        Dim CfStarted As Boolean = False, MrStarted As Boolean = False, MrGetStarted As Boolean = False
        Dim CfDone As Integer = 0, MrDone As Integer = 0, MrGetDone As Integer = 0

        Try

            'CurseForge 搜索
            If Storage.CurseForgeTotal = -1 OrElse Storage.CurseForgeOffset < Storage.CurseForgeTotal Then
                CfStarted = True
                WorkThreads.Add(RunInNewThread(
                Sub()
                    Try
                        '获取工程列表
                        Dim ProjectList As New List(Of ResourceProject)
                        Dim Pages = New Dictionary(Of String, (Offset As Integer, Total As Integer))(Storage.CurseForgePages)
                        For Each Url In Request.GetCurseForgeAddresses(If(CurseForgeAltSearchText, RawSearchText))
                            If Task.IsCanceledWithThread(SearchThread) OrElse PendingCts.IsCancellationRequested Then Return
                            Dim Page As (Offset As Integer, Total As Integer) = Pages.GetOrDefault(Url, (0, -1))
                            If Page.Total >= 0 AndAlso Page.Offset >= Page.Total Then Continue For
                            Dim CurseForgeUrl = Url & If(Page.Offset > 0, "&index=" & Page.Offset, "")
                            Logger.Info($"开始 CurseForge 搜索：{CurseForgeUrl}")
                            Dim RequestResult As JObject = DlModRequest(CurseForgeUrl, ExternalCancelToken:=PendingCts.Token)
                            For Each JsonEntry As JObject In RequestResult("data")
                                Dim Project As New ResourceProject(JsonEntry)
                                If Request.Type = ResourceTypes.ResourcePack AndAlso Project.Tags.Contains("数据包") Then Continue For 'CurseForge 将一些数据包分类成了资源包
                                If Request.Type <> ResourceTypes.Any AndAlso Not Project.Types.HasFlagF(Request.Type) Then Continue For '过滤分区不匹配的搜索结果（#8265）
                                ProjectList.Add(Project)
                            Next
                            Dim Count = RequestResult("data").Count()
                            Pages(Url) = (Page.Offset + Count, If(Count = 0, Page.Offset, RequestResult("pagination")("totalCount").ToObject(Of Integer)))
                        Next
                        '更新结果
                        ProjectList.ForEach(Sub(p) SearchResults.Add(p))
                        SyncLock Storage.SyncLockObj
                            Storage.CurseForgePages = Pages
                            Storage.CurseForgeOffset = Pages.Values.Sum(Function(p) p.Offset)
                            Storage.CurseForgeTotal = Pages.Values.Sum(Function(p) p.Total)
                        End SyncLock
                        Logger.Info($"从 CurseForge 搜索到了 {ProjectList.Count} 个工程（总计已获取 {Storage.CurseForgeOffset} 个，共 {Storage.CurseForgeTotal} 个）")
                    Catch ex As Exception
                        If ex.IsCanceled OrElse PendingCts.IsCancellationRequested Then Return
                        Logger.Warn(ex, "CurseForge 搜索失败")
                        SyncLock Storage.SyncLockObj
                            Storage.CurseForgeTotal = -1
                        End SyncLock
                        Errors.Add((ex, ResourcePlatforms.CurseForge))
                    Finally
                        Interlocked.Exchange(CfDone, 1)
                    End Try
                    If Task.Progress < 0.65 Then Task.Progress = Math.Min(0.65, Task.Progress + 0.15) '可能重复加载多页，所以不能直接给够
                End Sub, "CurseForge Search"))
            End If

            'Modrinth 搜索
            If Storage.ModrinthTotal = -1 OrElse ModrinthOffset < Storage.ModrinthTotal Then
                MrStarted = True
                WorkThreads.Add(RunInNewThread(
                Sub()
                    Try
                        Dim ModrinthUrl As String = Request.GetModrinthAddress(If(ModrinthAltSearchText, RawSearchText))
                        Logger.Info($"开始 Modrinth 搜索：{ModrinthUrl}")
                        Dim RequestResult As JObject = DlModRequest(ModrinthUrl, ExternalCancelToken:=PendingCts.Token)
                        Dim ProjectList = RequestResult("hits").Select(Function(p) New ResourceProject(CType(p, JObject))).ToList
                        Dim RawHitCount As Integer = ProjectList.Count
                        If NeedsModrinthVersionFilter AndAlso ProjectList.Any Then
                            FilterModrinthProjectsByVersion(ProjectList, Request, Storage, PendingCts.Token, Task)
                        End If
                        '更新结果
                        ProjectList.ForEach(Sub(p) SearchResults.Add(p))
                        SyncLock Storage.SyncLockObj
                            Storage.ModrinthOffset += RawHitCount
                            Storage.ModrinthTotal = If(RawHitCount > 0, RequestResult("total_hits").ToObject(Of Integer), ModrinthOffset)
                        End SyncLock
                        Logger.Info($"从 Modrinth 搜索到了 {ProjectList.Count} 个工程（总计已获取 {Storage.ModrinthOffset} 个，共 {Storage.ModrinthTotal} 个）")
                    Catch ex As Exception
                        If ex.IsCanceled OrElse PendingCts.IsCancellationRequested Then Return
                        Logger.Warn(ex, "Modrinth 搜索失败")
                        SyncLock Storage.SyncLockObj
                            Storage.ModrinthTotal = -1
                        End SyncLock
                        Errors.Add((ex, ResourcePlatforms.Modrinth))
                    Finally
                        Interlocked.Exchange(MrDone, 1)
                    End Try
                    If Task.Progress < 0.65 Then Task.Progress = Math.Min(0.65, Task.Progress + 0.15) '可能重复加载多页，所以不能直接给够
                End Sub, "Modrinth Search"))
            End If

            'Modrinth 直接获取工程
            If ModrinthSlugs.Any Then
                MrGetStarted = True
                WorkThreads.Add(RunInNewThread(
                Sub()
                    Try
                        Dim ModrinthUrl As String = $"https://api.modrinth.com/v2/projects?ids=[""{ModrinthSlugs.Join(""",""")}""]"
                        Logger.Info($"开始 Modrinth 直接获取：{ModrinthUrl}")
                        Dim ProjectList As New List(Of ResourceProject)
                        Dim Tags = Request.ModrinthTags.ToList
                        For Each JsonEntry As JObject In DlModRequest(ModrinthUrl, ExternalCancelToken:=PendingCts.Token)
                            Dim Project As New ResourceProject(JsonEntry)
                            '应用筛选
                            If Request.Type <> ResourceTypes.Any AndAlso Not Project.Types.HasFlagF(Request.Type) Then Continue For
                            If Request.Tags.Any AndAlso Not JsonEntry("categories").Any(Function(c) Tags.Contains(c.ToString)) Then Continue For
                            If Request.ModLoaders <> ModLoaders.None AndAlso (Project.ModLoaders And Request.ModLoaders) = 0 Then Continue For
                            If Request.GameVersions.Any AndAlso Not Project.UnsafeGameVersions.Intersect(Request.GameVersions).Any Then Continue For
                            ProjectList.Add(Project)
                        Next
                        If NeedsModrinthVersionFilter AndAlso ProjectList.Any Then
                            FilterModrinthProjectsByVersion(ProjectList, Request, Storage, PendingCts.Token, Task)
                        End If
                        '更新结果
                        ProjectList.ForEach(Sub(p) SearchResults.Add(p))
                        Logger.Info($"从 Modrinth 直接获取到了 {ProjectList.Count} 个工程")
                    Catch ex As Exception
                        If ex.IsCanceled OrElse PendingCts.IsCancellationRequested Then Return
                        Logger.Warn(ex, "Modrinth 直接获取失败")
                        Errors.Add((ex, ResourcePlatforms.Modrinth))
                    Finally
                        Interlocked.Exchange(MrGetDone, 1)
                    End Try
                    If Task.Progress < 0.65 Then Task.Progress = Math.Min(0.65, Task.Progress + 0.15) '可能重复加载多页，所以不能直接给够
                End Sub, "Modrinth Get"))
            End If

            '双源渐进等待：首源返回后给予另一源 ProgressiveGraceMs 宽限窗口；超时则先展示首源，慢源在后台合入
            '（Modrinth 版本筛选已下沉到 Modrinth 工作线程内与 CurseForge 并行执行）
            Dim AllowProgressive As Boolean =
                Not Request.DisableProgressive AndAlso
                WorkThreads.Count >= 2 AndAlso
                Storage.Results.Count = 0 AndAlso
                RealResults.Count = 0
            Dim EarlyDeliver As Boolean = False
            If AllowProgressive Then
                Dim FirstSuccessTick As Long = 0
                Do
                    If Task.IsCanceled Then
                        PendingCts.Cancel()
                        Throw New OperationCanceledException
                    End If
                    Dim AllDone As Boolean = WorkThreads.All(Function(t) Not t.IsAlive)
                    If AllDone Then Exit Do
                    Dim AnyDoneWithResults As Boolean =
                        ((CfStarted AndAlso Volatile.Read(CfDone) = 1) OrElse
                         (MrStarted AndAlso Volatile.Read(MrDone) = 1) OrElse
                         (MrGetStarted AndAlso Volatile.Read(MrGetDone) = 1)) AndAlso
                        Not SearchResults.IsEmpty
                    If AnyDoneWithResults Then
                        If FirstSuccessTick = 0 Then
                            FirstSuccessTick = GetTimeMs()
                        ElseIf GetTimeMs() - FirstSuccessTick >= ProgressiveGraceMs Then
                            EarlyDeliver = True
                            Exit Do
                        End If
                    End If
                    Thread.Sleep(20)
                Loop
            Else
                For Each Thread In WorkThreads
                    Thread.Join()
                    If Task.IsCanceled Then
                        PendingCts.Cancel()
                        Throw New OperationCanceledException
                    End If
                Next
            End If

            RawResults = New List(Of ResourceProject)(SearchResults)

            If EarlyDeliver AndAlso RawResults.Any() Then
                '阶段 1：先展示已完成来源，后台等待慢源完成后合入
                Dim Phase1Unique = DeduplicateResults(RawResults, Storage.Results)
                If IsLegacyForge Then
                    SyncLock Storage.SyncLockObj
                        Phase1Unique.KeepIf(
                        Function(p)
                            Dim Loaders = Storage.ProjectModLoaders.GetOrDefault(p.Id, p.ModLoaders)
                            Return Loaders = ModLoaders.None OrElse Loaders.HasFlagF(ModLoaders.Forge)
                        End Function)
                    End SyncLock
                End If
                If Phase1Unique.Any() Then
                    Dim Phase1Sorted = SortProjectsByScore(Phase1Unique, Request.Type, RawSearchText, IsChineseSearch)
                    Dim StillWaitingCf As Boolean = CfStarted AndAlso Volatile.Read(CfDone) = 0
                    Dim StillWaitingMr As Boolean = (MrStarted AndAlso Volatile.Read(MrDone) = 0) OrElse (MrGetStarted AndAlso Volatile.Read(MrGetDone) = 0)
                    Dim PendingPlat As ResourcePlatforms? = Nothing
                    If StillWaitingCf AndAlso Not StillWaitingMr Then
                        PendingPlat = ResourcePlatforms.CurseForge
                    ElseIf StillWaitingMr AndAlso Not StillWaitingCf Then
                        PendingPlat = ResourcePlatforms.Modrinth
                    End If
                    SyncLock Storage.SyncLockObj
                        Storage.Results.AddRange(Phase1Sorted)
                        Storage.PendingPlatform = PendingPlat
                        Storage.ErrorMessage = Nothing
                    End SyncLock
                    Logger.Info($"渐进展示：{PendingPlat} 仍在加载，先行返回 {Phase1Sorted.Count} 个结果")
                    PrefetchTopLogos(Phase1Sorted)
                    TranslateProjectsAsync(Phase1Sorted)

                    HandedOffToWaiter = True
                    Dim WaitThreadsSnapshot = WorkThreads.ToList()
                    Dim CapturedStorage = Storage
                    Dim CapturedCts = PendingCts
                    Dim CapturedRequest = Request
                    Dim CapturedRawSearch = RawSearchText
                    Dim CapturedIsChinese = IsChineseSearch
                    Dim CapturedIsDefaultFirstPage = IsDefaultFirstPage
                    Dim CapturedLegacyForge = IsLegacyForge
                    Dim CapturedCacheModLoaders = CacheModLoaders
                    RunInNewThread(
                    Sub()
                        Try
                            For Each Th In WaitThreadsSnapshot
                                Th.Join()
                            Next
                            If CapturedCts.IsCancellationRequested Then Return
                            Dim AllRaw As New List(Of ResourceProject)(SearchResults)
                            Dim AddedCount As Integer = 0
                            Dim FinalErrMsg As String = Nothing
                            Dim Callback As Action(Of SearchResult, Integer, String) = Nothing
                            Dim SortedMerged As List(Of ResourceProject) = Nothing
                            Dim NewlyAdded As List(Of ResourceProject) = Nothing
                            SyncLock CapturedStorage.SyncLockObj
                                If CapturedCts.IsCancellationRequested Then Return
                                NewlyAdded = DeduplicateResults(AllRaw, CapturedStorage.Results)
                                If CapturedLegacyForge Then
                                    NewlyAdded.KeepIf(
                                    Function(p)
                                        Dim Loaders = CapturedStorage.ProjectModLoaders.GetOrDefault(p.Id, p.ModLoaders)
                                        Return Loaders = ModLoaders.None OrElse Loaders.HasFlagF(ModLoaders.Forge)
                                    End Function)
                                End If
                                AddedCount = NewlyAdded.Count
                                If AddedCount > 0 Then
                                    Dim Combined As New List(Of ResourceProject)(CapturedStorage.Results)
                                    Combined.AddRange(NewlyAdded)
                                    SortedMerged = SortProjectsByScore(Combined, CapturedRequest.Type, CapturedRawSearch, CapturedIsChinese)
                                    CapturedStorage.Results.Clear()
                                    CapturedStorage.Results.AddRange(SortedMerged)
                                    CapturedStorage.PendingMergedCount = AddedCount
                                    CapturedStorage.HasUnappliedMerge = True
                                End If
                                CapturedStorage.LastCompletedPlatform = CapturedStorage.PendingPlatform
                                CapturedStorage.PendingPlatform = Nothing
                                If Not Errors.IsEmpty Then
                                    FinalErrMsg = BuildPartialErrorMessage(Errors)
                                    CapturedStorage.ErrorMessage = FinalErrMsg
                                Else
                                    CapturedStorage.ErrorMessage = Nothing
                                End If
                                Callback = CapturedStorage.OnBackgroundSourceDone
                            End SyncLock
                            If SortedMerged IsNot Nothing Then PrefetchTopLogos(SortedMerged)
                            If NewlyAdded IsNot Nothing AndAlso NewlyAdded.Any() Then TranslateProjectsAsync(NewlyAdded)
                            If CapturedIsDefaultFirstPage AndAlso Errors.IsEmpty AndAlso CapturedStorage.Results.Any() Then
                                SaveDefaultListCacheForFilter(CapturedRequest.Type, CapturedRequest.GameVersions, CapturedCacheModLoaders, CapturedStorage)
                            End If
                            Logger.Info($"后台补充源完成：新增 {AddedCount} 个结果，错误={If(FinalErrMsg, "无")}")
                            Callback?.Invoke(CapturedStorage, AddedCount, FinalErrMsg)
                        Catch ex As Exception
                            Logger.Warn(ex, "后台补充源合并失败")
                            Dim Callback As Action(Of SearchResult, Integer, String) = Nothing
                            SyncLock CapturedStorage.SyncLockObj
                                CapturedStorage.PendingPlatform = Nothing
                                Callback = CapturedStorage.OnBackgroundSourceDone
                            End SyncLock
                            Callback?.Invoke(CapturedStorage, 0, Nothing)
                        End Try
                    End Sub, "ResourceSearch DeferredMerge")
                    Return
                End If
            End If

            RawResults = RawResults.DistinctBy(Function(p) p.Id).ToList
            If IsLegacyForge Then
                SyncLock Storage.SyncLockObj
                    RawResults.KeepIf(
                    Function(p)
                        Dim Loaders = Storage.ProjectModLoaders.GetOrDefault(p.Id, p.ModLoaders)
                        Return Loaders = ModLoaders.None OrElse Loaders.HasFlagF(ModLoaders.Forge)
                    End Function)
                End SyncLock
            End If
            ModrinthSlugs.Clear()
            If Task.IsCanceled Then Throw New OperationCanceledException

            '确保存在结果
            Storage.ErrorMessage = Nothing
            If Not RawResults.Any() Then
                If Errors.Any() Then
                    Throw Errors.First.Ex
                ElseIf Request.CanContinue Then
                    GoTo NextPage '当前批次可能被版本筛选全部排除
                ElseIf Not RealResults.Any() AndAlso Not Storage.Results.Any() Then
                    Storage.ErrorMessage = "没有搜索结果"
                    Return
                End If
            ElseIf Errors.Any() Then
                Storage.ErrorMessage = BuildPartialErrorMessage(Errors)
            End If

        Finally
            If Not HandedOffToWaiter Then
                Try
                    PendingCts.Cancel()
                Catch
                End Try
                For Each Thread In WorkThreads
                    If Thread.IsAlive Then Thread.Interrupt()
                Next
            End If
        End Try

#End Region

#Region "提取非重复项，存储于 RealResults"

        RawResults = DeduplicateResults(RawResults, RealResults.Concat(Storage.Results))
        RealResults.AddRange(RawResults)
        Logger.Info($"去重、筛选后累计新增结果 {RealResults.Count} 个（目前已有结果 {Storage.Results.Count} 个）")

#End Region

#Region "检查结果数量，如果不足且可继续，会继续加载下一页"

        If RealResults.Count + Storage.Results.Count < Request.TargetResultCount Then
            Logger.Info($"总结果数需求最少 {Request.TargetResultCount} 个，仅获得了 {RealResults.Count + Storage.Results.Count} 个")
            If Request.CanContinue AndAlso Not Errors.Any Then '如果有某个源失败则不再重试，这时候重试可能导致无限循环
                Logger.Info("将继续尝试加载下一页")
                GoTo NextPage
            Else
                Logger.Info("无法继续加载，将强制结束")
            End If
        End If

#End Region

#Region "将结果排序并添加"

        Dim SortedReal = SortProjectsByScore(RealResults, Request.Type, RawSearchText, IsChineseSearch)
        If Task.IsCanceled Then Throw New OperationCanceledException '#8246
        SyncLock Storage.SyncLockObj
            Storage.Results.AddRange(SortedReal)
        End SyncLock
        PrefetchTopLogos(SortedReal)
        If IsDefaultFirstPage AndAlso Errors.IsEmpty AndAlso Storage.Results.Any() Then
            SaveDefaultListCacheForFilter(Request.Type, Request.GameVersions, CacheModLoaders, Storage)
        End If

#End Region

#Region "翻译新增的搜索结果"

        TranslateProjectsAsync(RealResults)

#End Region

    End Sub

End Class
