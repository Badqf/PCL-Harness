Public Class ResourceSearcher
    Private Const RESULT_PAGE_SIZE = 40
    Private Const MSG_NO_CHINESE_RESULT As String = "无搜索结果，请尝试搜索其英文名称"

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
                If Tag.StartsWithF("/") OrElse Not Sources.HasFlagF(ResourcePlatforms.CurseForge) Then Storage.CurseForgeTotal = 0
                If Tag.EndsWithF("/") OrElse Not Sources.HasFlagF(ResourcePlatforms.Modrinth) Then Storage.ModrinthTotal = 0
                If Storage.CurseForgeTotal = -1 OrElse Storage.ModrinthTotal = -1 Then Return True
                Return Storage.CurseForgeOffset < Storage.CurseForgeTotal OrElse Storage.ModrinthOffset < Storage.ModrinthTotal
            End Get
        End Property

        '输入内容

        ''' <summary>
        ''' 筛选资源种类。
        ''' </summary>
        Public Type As ResourceTypes
        ''' <summary>
        ''' 筛选资源标签。空字符串代表不限制。格式例如 "406/worldgen"，分别是 CurseForge 和 Modrinth 的 ID。
        ''' </summary>
        Public Tag As String = ""
        ''' <summary>
        ''' 筛选 Mod 加载器类别。
        ''' <see cref="ModLoaders.None"/> 代表不筛选。
        ''' 对于 Modrinth 请求，支持多个枚举值。
        ''' </summary>
        Public ModLoaders As ModLoaders = ModLoaders.None
        ''' <summary>
        ''' 筛选 MC 版本。
        ''' </summary>
        Public GameVersion As String = Nothing
        ''' <summary>
        ''' 搜索的初始内容。
        ''' </summary>
        Public SearchText As String = Nothing
        ''' <summary>
        ''' 允许的来源。
        ''' </summary>
        Public Sources As ResourcePlatforms = ResourcePlatforms.Any
        ''' <summary>
        ''' 是否跳过默认首页列表的本地磁盘缓存（用于手动强制刷新）。
        ''' </summary>
        Public BypassDiskCache As Boolean = False
        ''' <summary>
        ''' 是否禁用双源渐进展示（等待所有源完成后一次性返回）。
        ''' </summary>
        Public DisableProgressive As Boolean = False
        Public Sub New(Type As ResourceTypes, Storage As SearchResult, TargetResultCount As Integer)
            Me.Type = Type
            Me.Storage = Storage
            Me.TargetResultCount = TargetResultCount
        End Sub

        '构造请求

        ''' <summary>
        ''' 获取对应的 CurseForge API 请求链接。
        ''' </summary>
        Public Function GetCurseForgeAddress(SearchText As String, IgnoreModLoaderFilter As Boolean) As String
            If Tag.StartsWithF("/") Then Storage.CurseForgeTotal = 0
            '应用筛选参数
            Dim Address As String = $"https://api.curseforge.com/v1/mods/search?gameId=432&sortField=2&sortOrder=desc&pageSize={RESULT_PAGE_SIZE}"
            Select Case Type
                Case ResourceTypes.Mod
                    Address += "&classId=6"
                Case ResourceTypes.ModPack
                    Address += "&classId=4471"
                Case ResourceTypes.DataPack
                    Address += "&classId=6945"
                Case ResourceTypes.Shader
                    Address += "&classId=6552"
                Case ResourceTypes.ResourcePack
                    Address += "&classId=12"
            End Select
            If Tag <> "" Then Address += "&categoryId=" & Tag.BeforeFirst("/")
            If ModLoaders <> ModLoaders.None AndAlso Not IgnoreModLoaderFilter Then Address += "&modLoaderType=" & Resource.ToCurseForgeModLoaderType(ModLoaders.Flags.First)
            If Not String.IsNullOrEmpty(GameVersion) Then Address += "&gameVersion=" & GameVersion
            If Not String.IsNullOrEmpty(SearchText) Then Address += "&searchFilter=" & StringUtils.UrlEscape(SearchText)
            If Storage.CurseForgeOffset > 0 Then Address += "&index=" & Storage.CurseForgeOffset
            Return Address
        End Function
        ''' <summary>
        ''' 获取对应的 Modrinth API 请求链接。
        ''' </summary>
        Public Function GetModrinthAddress(SearchText As String, IgnoreModLoaderFilter As Boolean) As String
            If Tag.EndsWithF("/") Then Storage.ModrinthTotal = 0
            '应用筛选参数
            Dim Address As String = $"https://api.modrinth.com/v2/search?limit={RESULT_PAGE_SIZE}&index=relevance"
            If Not String.IsNullOrEmpty(SearchText) Then Address += "&query=" & StringUtils.UrlEscape(SearchText)
            If Storage.ModrinthOffset > 0 Then Address += "&offset=" & Storage.ModrinthOffset
            'facets=[["categories:'game-mechanics'"],["categories:forge","categories:fabric"],["versions:1.19.3"],["project_type:mod"]]
            Dim Facets As New List(Of String)
            Facets.Add($"[""project_type:{Type.ToString.Lower}""]")
            If Not String.IsNullOrEmpty(Tag) Then Facets.Add($"[""categories:'{Tag.AfterLast("/")}'""]")
            If ModLoaders <> ModLoaders.None AndAlso Not IgnoreModLoaderFilter Then
                Facets.Add($"[""categories:{ModLoaders.Flags.Select(Function(f) f.ToString.Lower).Join(""",""categories:")}""]")
            End If
            If Not String.IsNullOrEmpty(GameVersion) Then Facets.Add($"[""versions:'{GameVersion}'""]")
            Address += "&facets=[" & String.Join(",", Facets) & "]"
            Return Address
        End Function

        '相同判断
        Public Overrides Function Equals(obj As Object) As Boolean
            Dim request = TryCast(obj, SearchRequest)
            Return request IsNot Nothing AndAlso
                Type = request.Type AndAlso TargetResultCount = request.TargetResultCount AndAlso
                Tag = request.Tag AndAlso ModLoaders = request.ModLoaders AndAlso Sources = request.Sources AndAlso
                GameVersion = request.GameVersion AndAlso SearchText = request.SearchText
        End Function
        Public Shared Operator =(left As SearchRequest, right As SearchRequest) As Boolean
            Return EqualityComparer(Of SearchRequest).Default.Equals(left, right)
        End Operator
        Public Shared Operator <>(left As SearchRequest, right As SearchRequest) As Boolean
            Return Not left = right
        End Operator
        Public Overrides Function GetHashCode() As Integer
            Return (Type, Tag, ModLoaders, GameVersion, SearchText, Sources).GetHashCode()
        End Function

    End Class

    '输出
    Public Class SearchResult

        '加载位置记录

        Public CurseForgeOffset As Integer = 0
        Public CurseForgeTotal As Integer = -1

        Public ModrinthOffset As Integer = 0
        Public ModrinthTotal As Integer = -1

        '结果列表

        ''' <summary>
        ''' 可供展示的所有工程的列表。
        ''' </summary>
        Public Results As New List(Of ResourceProject)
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
    Private Shared ReadOnly BackgroundRefreshInFlight As New ConcurrentDictionary(Of Integer, Byte)

    Friend Shared Function GetDefaultListCachePath(Type As ResourceTypes) As String
        Dim Dir As String = If(String.IsNullOrEmpty(CacheDirOverride), PathTemp & "Cache\ResourceList\", CacheDirOverride)
        Return Path.Combine(Dir, CInt(Type).ToString() & ".json")
    End Function

    Private Shared Function IsDefaultFirstPageRequest(Request As SearchRequest, RawSearchText As String, ExistingCount As Integer) As Boolean
        Return ExistingCount = 0 AndAlso
            String.IsNullOrEmpty(RawSearchText) AndAlso
            String.IsNullOrEmpty(Request.GameVersion) AndAlso
            String.IsNullOrEmpty(Request.Tag) AndAlso
            Request.ModLoaders = ModLoaders.None AndAlso
            Request.Sources = ResourcePlatforms.Any AndAlso
            Request.TargetResultCount = RESULT_PAGE_SIZE
    End Function

    Friend Shared Function TryLoadDefaultListCache(Type As ResourceTypes, Target As SearchResult, ByRef IsStale As Boolean) As Boolean
        IsStale = False
        Dim CachePath As String = GetDefaultListCachePath(Type)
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
                Target.CurseForgeOffset = If(Root("CurseForgeOffset") Is Nothing, 0, Root("CurseForgeOffset").ToObject(Of Integer)())
                Target.CurseForgeTotal = If(Root("CurseForgeTotal") Is Nothing, -1, Root("CurseForgeTotal").ToObject(Of Integer)())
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
        Dim CachePath As String = GetDefaultListCachePath(Type)
        Dim TempPath As String = CachePath & "." & Guid.NewGuid().ToString("N") & ".tmp"
        Try
            Dim Root As New JObject
            Dim ProjectsArray As New JArray
            SyncLock Source.SyncLockObj
                If Source.Results.Count = 0 Then Return
                Root("SavedUtc") = DateTime.UtcNow.ToString("o")
                Root("CurseForgeOffset") = Source.CurseForgeOffset
                Root("CurseForgeTotal") = Source.CurseForgeTotal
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

    Private Shared Sub TriggerBackgroundCacheRefresh(Type As ResourceTypes)
        Dim Key As Integer = CInt(Type)
        If Not BackgroundRefreshInFlight.TryAdd(Key, 0) Then Return
        Threading.Tasks.Task.Run(
            Sub()
                Try
                    Dim BgStorage As New SearchResult
                    Dim BgRequest As New SearchRequest(Type, BgStorage, RESULT_PAGE_SIZE) With {
                        .BypassDiskCache = True,
                        .DisableProgressive = True
                    }
                    Dim BgLoader As New LoaderTask(Of SearchRequest, Integer)("社区资源缓存静默刷新", AddressOf Run)
                    BgLoader.Input = BgRequest
                    Run(BgLoader)
                Catch ex As Exception
                    Logger.Trace($"后台静默刷新资源缓存跳过（类型 {Type}）：{ex.Message}")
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
        '将 CurseForge 排在 Modrinth 的前面，避免加载结束顺序不同导致排名不同
        Dim Ordered = RawResults.Where(Function(x) x.Platform = ResourcePlatforms.CurseForge).Concat(RawResults.Where(Function(x) x.Platform <> ResourcePlatforms.CurseForge)).ToList()
        '去重
        Ordered = Ordered.Distinct(Function(a, b) a.IsLike(b)).ToList()
        '与已有内容去重
        If Existing IsNot Nothing Then
            Dim ExistingList = Existing.ToList()
            Ordered = Ordered.Where(Function(r) Not ExistingList.Any(Function(b) r.IsLike(b))).ToList()
        End If
        Return Ordered
    End Function

    Private Shared Function SortProjectsByScore(Items As IEnumerable(Of ResourceProject), RequestType As ResourceTypes, RawSearchText As String, IsChineseSearch As Boolean) As List(Of ResourceProject)
        Dim ItemList = Items.ToList()
        If ItemList.Count = 0 Then Return ItemList
        Dim Scores As New Dictionary(Of ResourceProject, Double)
        Dim GetDownloadCountMult =
        Function(Project As ResourceProject) As Double
            Select Case RequestType
                Case ResourceTypes.Mod, ResourceTypes.ModPack
                    Return If(Project.Platform = ResourcePlatforms.CurseForge, 1, 5)
                Case ResourceTypes.DataPack
                    Return If(Project.Platform = ResourcePlatforms.CurseForge, 10, 1)
                Case ResourceTypes.ResourcePack, ResourceTypes.Shader
                    Return If(Project.Platform = ResourcePlatforms.CurseForge, 1, 4)
                Case Else
                    Return 1
            End Select
        End Function
        If String.IsNullOrEmpty(RawSearchText) Then
            For Each Result As ResourceProject In ItemList
                Scores(Result) = Result.DownloadCount * GetDownloadCountMult(Result)
            Next
        Else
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
                    If(SearchResult.First.AbsoluteRight, 10, SearchResult.First.Similarity)
            Next
        End If
        Return Scores.OrderByDescending(Function(s) s.Value).Select(Function(r) r.Key).ToList()
    End Function

    Private Shared Function BuildPartialErrorMessage(Errors As IEnumerable(Of (Ex As Exception, Source As ResourcePlatforms))) As String
        If Errors.Any(Function(e) e.Source = ResourcePlatforms.CurseForge) Then
            Return $"无法连接到 CurseForge，所以目前仅显示了来自 Modrinth 的内容，搜索结果可能不全。{vbCrLf}请稍后再试，或使用 VPN 改善网络环境。"
        Else
            Return $"无法连接到 Modrinth，所以目前仅显示了来自 CurseForge 的内容，搜索结果可能不全。{vbCrLf}请稍后再试，或使用 VPN 改善网络环境。"
        End If
    End Function

#End Region

    ''' <summary>
    ''' 根据搜索请求获取一系列的工程列表。
    ''' </summary>
    Public Shared Function GetLoader(InputDelegate As Func(Of SearchRequest)) As LoaderTask(Of SearchRequest, Integer)
        Return New LoaderTask(Of SearchRequest, Integer)("社区资源获取", AddressOf Run, InputDelegate) With {.ReloadTimeout = 60 * 1000}
    End Function
    Private Shared Sub Run(Task As LoaderTask(Of SearchRequest, Integer))
        Dim Request As SearchRequest = Task.Input
        Dim Storage = Request.Storage '避免其他线程对 Request.Storage 重新进行了赋值

#Region "前置检查"

        If Storage.Results.Count >= Request.TargetResultCount Then
            Logger.Info($"已有 {Storage.Results.Count} 个结果，多于所需的 {Request.TargetResultCount} 个结果，结束处理")
            Return
        ElseIf Not Request.CanContinue Then
            If Not Storage.Results.Any() Then
                Throw New Exception("没有符合条件的结果")
            Else
                Logger.Info($"已有 {Storage.Results.Count} 个结果，少于所需的 {Request.TargetResultCount} 个结果，但无法继续获取，结束处理")
                Return
            End If
        End If

#End Region

#Region "中文搜索"

        Dim RawSearchText As String = If(Request.SearchText, "").Trim
        RawSearchText = RawSearchText.Lower
        Logger.Info($"工程列表搜索原始文本：{RawSearchText}")
        RawSearchText = StrConv(RawSearchText, VbStrConv.SimplifiedChinese) '繁体转简体

        '默认首页列表优先命中磁盘 SWR 缓存（秒出列表 + 后台静默刷新）
        Dim IsDefaultFirstPage As Boolean = IsDefaultFirstPageRequest(Request, RawSearchText, Storage.Results.Count)
        If IsDefaultFirstPage AndAlso Not Request.BypassDiskCache Then
            Dim IsCacheStale As Boolean = False
            If TryLoadDefaultListCache(Request.Type, Storage, IsCacheStale) Then
                PrefetchTopLogos(Storage.Results)
                Task.Progress = 1
                If IsCacheStale Then TriggerBackgroundCacheRefresh(Request.Type)
                Return
            End If
        End If

        Dim IsChineseSearch As Boolean =
            RawSearchText.RegexCheck("[\u4e00-\u9fbb]") AndAlso Not String.IsNullOrEmpty(RawSearchText) AndAlso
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
            If Request.Sources.HasFlagF(ResourcePlatforms.CurseForge) Then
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
                    Logger.Warn($"中文搜索关键词（CurseForge）：{CurseForgeAltSearchText}")
                End If
            End If
            'Modrinth
            If Request.Sources.HasFlagF(ResourcePlatforms.Modrinth) Then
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
                    ModrinthAltSearchText = WordWeights.MaxBy(Function(w) w.Value).Key
                    Logger.Warn($"中文搜索关键词（Modrinth）：{ModrinthAltSearchText}")
                    '直接请求工程
                    ModrinthSlugs = ModrinthSearchResults.Take(100).Select(Function(r) r.Item.Slugs(ResourcePlatforms.Modrinth)).ToList
                End If
            End If
            '结束
            If String.IsNullOrEmpty(CurseForgeAltSearchText) AndAlso String.IsNullOrEmpty(ModrinthAltSearchText) AndAlso Not ModrinthSlugs.Any Then
                Throw New Exception(MSG_NO_CHINESE_RESULT)
            End If
        End If
        Task.Progress = 0.05

#End Region

        Dim RealResults As New List(Of ResourceProject)
NextPage:
        Dim RawResults As New List(Of ResourceProject)

#Region "从 CurseForge 和 Modrinth 获取结果列表，存储于 RawResults"

        Dim WorkThreads As New List(Of Thread)
        Dim Errors As New ConcurrentBag(Of (Ex As Exception, Source As ResourcePlatforms))
        Dim PendingCts As New CancellationTokenSource()
        Dim HandedOffToWaiter As Boolean = False
        SyncLock Storage.SyncLockObj
            Storage.PendingCancel = PendingCts
            Storage.PendingPlatform = Nothing
            Storage.LastCompletedPlatform = Nothing
            Storage.PendingMergedCount = 0
            Storage.HasUnappliedMerge = False
        End SyncLock

        '在 1.14-，部分老 Mod 没有设置支持的加载器，因此添加 Forge 筛选就会出现遗漏
        '所以，在发起请求时不筛选加载器，然后在返回的结果中自行筛除不是 Forge 的 Mod
        Dim IgnoreModLoaderFilter = Request.ModLoaders = ModLoaders.Forge AndAlso McVersion.VersionToDrop(Request.GameVersion) < 140
        Dim SearchResults As New ConcurrentBag(Of ResourceProject)
        Dim CfStarted As Boolean = False, CfDone As Integer = 0
        Dim MrStarted As Boolean = False, MrDone As Integer = 0
        Dim MrGetStarted As Boolean = False, MrGetDone As Integer = 0
        Try

            'CurseForge 搜索
            If Request.Sources.HasFlagF(ResourcePlatforms.CurseForge) AndAlso
               Not (Storage.CurseForgeTotal > -1 AndAlso Storage.CurseForgeTotal <= Storage.CurseForgeOffset) AndAlso '剩余的未显示的搜索结果不足
               (Not IsChineseSearch OrElse (IsChineseSearch AndAlso Not String.IsNullOrEmpty(CurseForgeAltSearchText))) Then '如果是中文搜索，就只在有对应搜索关键词的时候才继续
                CfStarted = True
                WorkThreads.Add(RunInNewThread(
                Sub()
                    Try
                        '获取工程列表
                        Dim CurseForgeUrl As String = Request.GetCurseForgeAddress(If(CurseForgeAltSearchText, RawSearchText), IgnoreModLoaderFilter)
                        Logger.Info($"开始 CurseForge 搜索：{CurseForgeUrl}")
                        Dim RequestResult As JObject = DlModRequest(CurseForgeUrl, ExternalCancelToken:=PendingCts.Token)
                        Dim ProjectList As New List(Of ResourceProject)
                        For Each JsonEntry As JObject In RequestResult("data")
                            Dim Project As New ResourceProject(JsonEntry)
                            If Request.Type = ResourceTypes.ResourcePack AndAlso Project.Tags.Contains("数据包") Then Continue For 'CurseForge 将一些数据包分类成了资源包
                            If Request.Type <> ResourceTypes.Any AndAlso Not Project.Types.HasFlagF(Request.Type) Then Continue For '过滤分区不匹配的搜索结果（#8265）
                            ProjectList.Add(Project)
                        Next
                        '更新结果
                        ProjectList.ForEach(Sub(p) SearchResults.Add(p))
                        SyncLock Storage.SyncLockObj
                            Storage.CurseForgeOffset += RequestResult("data").Count
                            Storage.CurseForgeTotal = RequestResult("pagination")("totalCount").ToObject(Of Integer)
                        End SyncLock
                        Logger.Info($"从 CurseForge 搜索到了 {ProjectList.Count} 个工程（总计已获取 {Storage.CurseForgeOffset} 个，共 {Storage.CurseForgeTotal} 个）")
                    Catch ex As OperationCanceledException
                        Logger.Info("CurseForge 搜索已取消")
                    Catch ex As Exception
                        Logger.Warn(ex, "CurseForge 搜索失败")
                        SyncLock Storage.SyncLockObj
                            Storage.CurseForgeTotal = -1
                        End SyncLock
                        Errors.Add((ex, ResourcePlatforms.CurseForge))
                    Finally
                        Interlocked.Exchange(CfDone, 1)
                    End Try
                    If Task.Progress < 0.75 Then Task.Progress += 0.25 '可能重复加载多页，所以不能直接给够
                End Sub, "CurseForge Search"))
            End If

            'Modrinth 搜索
            If Request.Sources.HasFlagF(ResourcePlatforms.Modrinth) AndAlso
               Not (Storage.ModrinthTotal > -1 AndAlso Storage.ModrinthTotal <= Storage.ModrinthOffset) AndAlso '剩余的未显示的搜索结果不足
               (Not IsChineseSearch OrElse (IsChineseSearch AndAlso Not String.IsNullOrEmpty(ModrinthAltSearchText))) Then '如果是中文搜索，就只在有对应搜索关键词的时候才继续
                MrStarted = True
                WorkThreads.Add(RunInNewThread(
                Sub()
                    Try
                        Dim ModrinthUrl As String = Request.GetModrinthAddress(If(ModrinthAltSearchText, RawSearchText), IgnoreModLoaderFilter)
                        Logger.Info($"开始 Modrinth 搜索：{ModrinthUrl}")
                        Dim RequestResult As JObject = DlModRequest(ModrinthUrl, ExternalCancelToken:=PendingCts.Token)
                        Dim ProjectList As New List(Of ResourceProject)
                        For Each JsonEntry As JObject In RequestResult("hits")
                            ProjectList.Add(New ResourceProject(JsonEntry))
                        Next
                        '更新结果
                        ProjectList.ForEach(Sub(p) SearchResults.Add(p))
                        SyncLock Storage.SyncLockObj
                            Storage.ModrinthOffset += RequestResult("hits").Count
                            Storage.ModrinthTotal = RequestResult("total_hits").ToObject(Of Integer)
                        End SyncLock
                        Logger.Info($"从 Modrinth 搜索到了 {ProjectList.Count} 个工程（总计已获取 {Storage.ModrinthOffset} 个，共 {Storage.ModrinthTotal} 个）")
                    Catch ex As OperationCanceledException
                        Logger.Info("Modrinth 搜索已取消")
                    Catch ex As Exception
                        Logger.Warn(ex, "Modrinth 搜索失败")
                        SyncLock Storage.SyncLockObj
                            Storage.ModrinthTotal = -1
                        End SyncLock
                        Errors.Add((ex, ResourcePlatforms.Modrinth))
                    Finally
                        Interlocked.Exchange(MrDone, 1)
                    End Try
                    If Task.Progress < 0.75 Then Task.Progress += 0.25 '可能重复加载多页，所以不能直接给够
                End Sub, "Modrinth Search"))
            End If

            'Modrinth 直接获取工程
            If Request.Sources.HasFlagF(ResourcePlatforms.Modrinth) AndAlso
               Not (Storage.ModrinthTotal > -1 AndAlso Storage.ModrinthTotal <= Storage.ModrinthOffset) AndAlso '剩余的未显示的搜索结果不足
               ModrinthSlugs.Any Then '有直接获取的 Slug
                MrGetStarted = True
                WorkThreads.Add(RunInNewThread(
                Sub()
                    Try
                        Dim ModrinthUrl As String = $"https://api.modrinth.com/v2/projects?ids=[""{ModrinthSlugs.Join(""",""")}""]"
                        Logger.Info($"开始 Modrinth 直接获取：{ModrinthUrl}")
                        Dim ProjectList As New List(Of ResourceProject)
                        For Each JsonEntry As JObject In DlModRequest(ModrinthUrl, ExternalCancelToken:=PendingCts.Token)
                            Dim Project As New ResourceProject(JsonEntry)
                            '应用筛选
                            If Request.Type <> ResourceTypes.Any AndAlso Not Project.Types.HasFlagF(Request.Type) Then Continue For
                            If Not String.IsNullOrEmpty(Request.Tag) AndAlso
                                Not JsonEntry("categories").Any(Function(c) c.ToString = Request.Tag.AfterLast("/")) Then Continue For 'Project.Tags 已经转换成中文了，只能从 json 判
                            If Request.ModLoaders <> ModLoaders.None AndAlso Not IgnoreModLoaderFilter AndAlso
                                Not Project.ModLoaders.Flags.Intersect(Request.ModLoaders.Flags).Any() Then Continue For
                            If Not String.IsNullOrEmpty(Request.GameVersion) AndAlso
                                Not Project.UnsafeGameVersions.Any(Function(d) d = Request.GameVersion) Then Continue For
                            ProjectList.Add(Project)
                        Next
                        If ProjectList.Any AndAlso Request.ModLoaders <> ModLoaders.None AndAlso Not IgnoreModLoaderFilter AndAlso
                                Not String.IsNullOrEmpty(Request.GameVersion) Then
                            Dim ProjectIds = ProjectList.Select(Function(p) p.Id).Join(""",""project_id:")
                            Dim Loaders = Request.ModLoaders.Flags.Select(Function(f) f.ToString.Lower).Join(""",""categories:")
                            Dim FilterUrl = $"https://api.modrinth.com/v2/search?limit={ProjectList.Count}&facets=" &
                                $"[[""project_id:{ProjectIds}""],[""categories:{Loaders}""],[""versions:{Request.GameVersion}""]]"
                            Dim MatchedIds = DlModRequest(FilterUrl, ExternalCancelToken:=PendingCts.Token)("hits").Select(Function(h) h("project_id").ToString).ToList
                            ProjectList.KeepIf(Function(p) MatchedIds.Contains(p.Id))
                        End If
                        '更新结果
                        ProjectList.ForEach(Sub(p) SearchResults.Add(p))
                        Logger.Info($"从 Modrinth 直接获取到了 {ProjectList.Count} 个工程")
                        ModrinthSlugs.Clear() '防止重试/加载下一页时重复获取
                    Catch ex As OperationCanceledException
                        Logger.Info("Modrinth 直接获取已取消")
                    Catch ex As Exception
                        Logger.Warn(ex, "Modrinth 直接获取失败")
                        Errors.Add((ex, ResourcePlatforms.Modrinth))
                    Finally
                        Interlocked.Exchange(MrGetDone, 1)
                    End Try
                    If Task.Progress < 0.75 Then Task.Progress += 0.25 '可能重复加载多页，所以不能直接给够
                End Sub, "Modrinth Get"))
            End If

            '双源渐进等待：首源返回后给予另一源 ProgressiveGraceMs 宽限窗口；超时则先展示首源，慢源在后台合入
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
                        Return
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
                        Return
                    End If
                Next
            End If

            RawResults = New List(Of ResourceProject)(SearchResults)

            '仅保留兼容 Forge 的 Mod，或老版本中没有标注任何 Mod Loader 的 Mod
            If IgnoreModLoaderFilter Then
                RawResults.KeepIf(Function(p) p.ModLoaders = ModLoaders.None OrElse p.ModLoaders.HasFlagF(ModLoaders.Forge))
            End If

            If EarlyDeliver AndAlso RawResults.Any() Then
                '阶段 1：先展示已完成来源，后台等待慢源完成后合入
                Dim Phase1Unique = DeduplicateResults(RawResults, Storage.Results)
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

                HandedOffToWaiter = True
                Dim WaitThreadsSnapshot = WorkThreads.ToList()
                Dim CapturedStorage = Storage
                Dim CapturedCts = PendingCts
                Dim CapturedRequest = Request
                Dim CapturedRawSearch = RawSearchText
                Dim CapturedIsChinese = IsChineseSearch
                Dim CapturedIsDefaultFirstPage = IsDefaultFirstPage
                Dim CapturedIgnoreLoader = IgnoreModLoaderFilter
                RunInNewThread(
                Sub()
                    Try
                        For Each Th In WaitThreadsSnapshot
                            Th.Join()
                        Next
                        If CapturedCts.IsCancellationRequested Then Return
                        Dim AllRaw As New List(Of ResourceProject)(SearchResults)
                        If CapturedIgnoreLoader Then
                            AllRaw.KeepIf(Function(p) p.ModLoaders = ModLoaders.None OrElse p.ModLoaders.HasFlagF(ModLoaders.Forge))
                        End If
                        Dim AddedCount As Integer = 0
                        Dim FinalErrMsg As String = Nothing
                        Dim Callback As Action(Of SearchResult, Integer, String) = Nothing
                        Dim SortedMerged As List(Of ResourceProject) = Nothing
                        SyncLock CapturedStorage.SyncLockObj
                            If CapturedCts.IsCancellationRequested Then Return
                            Dim NewlyAdded = DeduplicateResults(AllRaw, CapturedStorage.Results)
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
                        If CapturedIsDefaultFirstPage AndAlso Errors.IsEmpty AndAlso CapturedStorage.Results.Any() Then
                            SaveDefaultListCache(CapturedRequest.Type, CapturedStorage)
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

            '确保存在结果
            Storage.ErrorMessage = Nothing
            If Not RawResults.Any() Then
                If Errors.Any() Then
                    Throw Errors.First.Ex
                Else
                    If IsChineseSearch AndAlso Not (Request.Type = ResourceTypes.Mod OrElse Request.Type = ResourceTypes.DataPack) Then
                        Throw New Exception(MSG_NO_CHINESE_RESULT)
                    ElseIf Request.Sources = ResourcePlatforms.CurseForge AndAlso Request.Tag.StartsWithF("/") Then
                        Throw New Exception("CurseForge 不兼容所选的类型")
                    ElseIf Request.Sources = ResourcePlatforms.Modrinth AndAlso Request.Tag.EndsWithF("/") Then
                        Throw New Exception("Modrinth 不兼容所选的类型")
                    Else
                        Throw New Exception("没有搜索结果")
                    End If
                End If
            ElseIf Errors.Any() Then
                '有结果但是有错误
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
        '加入列表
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
        '根据排序分得出结果并添加
        If Task.IsCanceled Then Throw New OperationCanceledException '#8246
        SyncLock Storage.SyncLockObj
            Storage.Results.AddRange(SortedReal)
        End SyncLock
        PrefetchTopLogos(SortedReal)
        If IsDefaultFirstPage AndAlso Errors.IsEmpty AndAlso Storage.Results.Any() Then
            SaveDefaultListCache(Request.Type, Storage)
        End If

#End Region

    End Sub

End Class
