Imports System.Windows.Markup

<ContentProperty("SearchTags")>
Public Class PageResource

#Region "属性"

    ''' <summary>
    ''' 用于 XAML 快速设置的 Tag 下拉框列表。
    ''' </summary>
    Public ReadOnly Property SearchTags As ItemCollection
        Get
            Return ComboSearchTag.Items
        End Get
    End Property

    ''' <summary>
    ''' 英文前后不含空格的可读资源类型名，例如 "Mod"、"整合包"。
    ''' </summary>
    Public Property TypeName As String
        Get
            Return _TypeName
        End Get
        Set(Value As String)
            If _TypeName = Value Then Return
            _TypeName = Value
            Loader.Name = $"社区资源获取：{Value}"
        End Set
    End Property
    Private _TypeName As String = ""

    ''' <summary>
    ''' 英文前后含一个空格的可读资源类型名，例如 " Mod "、"整合包"。
    ''' </summary>
    Public Property TypeNameSpaced As String
        Get
            Return _TypeNameSpaced
        End Get
        Set(Value As String)
            If _TypeNameSpaced = Value Then Return
            _TypeNameSpaced = Value
            PanAlways.Title = $"搜索{Value}"
            Load.Text = $"正在获取{Value}列表"
        End Set
    End Property
    Private _TypeNameSpaced As String = ""

    ''' <summary>
    ''' 该页面对应的资源类型。
    ''' </summary>
    Public Property PageType As ResourceTypes
        Get
            Return _Type
        End Get
        Set(Value As ResourceTypes)
            If _Type = Value Then Return
            _Type = Value
            BtnSearchInstallModPack.Visibility = If(Value = ResourceTypes.ModPack, Visibility.Visible, Visibility.Collapsed)
        End Set
    End Property
    Private _Type As ResourceTypes = -1

#End Region

#Region "加载"

    ''' <summary>
    ''' 在切换到页面时，应自动将筛选项设置为与该目标 MC 版本和加载器相同。
    ''' </summary>
    Public Shared TargetInstance As McInstance = Nothing
    ''' <summary>
    ''' 在切换到该页面时自动设置的搜索框内的内容。
    ''' </summary>
    Public Shared TargetName As String = Nothing

    Private IsFirstLoaded As Boolean = False
    Private BypassCacheNextRun As Boolean = False

    '在点击 MyResourceItem 时会获取 Loader 的输入，以使资源详情页面可以应用相同的筛选项
    Public Loader As LoaderTask(Of ResourceSearcher.SearchRequest, Integer) = ResourceSearcher.GetLoader(AddressOf LoaderInput)

    ''' <summary>
    ''' 在切页动画期间提前启动默认首页加载（命中磁盘 SWR 缓存或发起网络请求），不等待退场动画结束。
    ''' </summary>
    Public Sub PreloadIfNeeded()
        If IsFirstLoaded Then Return
        If TargetInstance IsNot Nothing OrElse TargetName IsNot Nothing Then Return
        If Loader.State <> LoadState.Waiting Then Return
        If ComboSearchTag.SelectedItem Is Nothing OrElse ComboSearchSource.SelectedItem Is Nothing OrElse ComboSearchLoader.SelectedItem Is Nothing Then Return
        AttachStorageCallback(Storage)
        Loader.Start(LoaderInput())
    End Sub

    ''' <summary>
    ''' 手动强制刷新：取消后台补充源、清空结果并跳过默认首页磁盘缓存。
    ''' </summary>
    Public Sub ForceRefresh()
        Storage?.CancelPending()
        Storage = New ResourceSearcher.SearchResult
        Page = 0
        BypassCacheNextRun = True
        HintPending.Visibility = Visibility.Collapsed
        CType(Parent, MyPageRight).PageLoaderRestart()
    End Sub

    Private Sub PageResource_Loaded(sender As Object, e As EventArgs) Handles Me.Loaded
        '不知道从 Initialized 改成 Loaded 会不会有问题，但用 Initialized 会导致初始的筛选器修改被覆盖回默认值
        If TargetInstance IsNot Nothing Then
            '设置目标
            ResetFilter() '重置筛选器
            TextSearchVersion.Text = TargetInstance.Version.VanillaName
            Dim GetTargetItemByName =
            Function(Name As String) As MyComboBoxItem
                For Each Item As MyComboBoxItem In ComboSearchLoader.Items
                    If Item.Content = Name Then Return Item
                Next
                Return ComboSearchLoader.Items(0)
            End Function
            If TargetInstance.Version.ModLoaders.HasFlagF(ModLoaders.Forge) Then
                ComboSearchLoader.SelectedItem = GetTargetItemByName("Forge")
            ElseIf TargetInstance.Version.ModLoaders.HasFlagF(ModLoaders.Fabric) Then
                ComboSearchLoader.SelectedItem = GetTargetItemByName("Fabric")
            ElseIf TargetInstance.Version.ModLoaders.HasFlagF(ModLoaders.NeoForge) Then
                ComboSearchLoader.SelectedItem = GetTargetItemByName("NeoForge")
            End If
            TargetInstance = Nothing
            If TargetName IsNot Nothing Then
                TextSearchName.Text = TargetName
                TargetName = Nothing
            End If
            '如果已经完成请求，则重新开始
            If IsFirstLoaded Then StartNewSearch()
            ScrollToHome()
        End If
        '加载器初始化
        If IsFirstLoaded Then Return
        IsFirstLoaded = True
        CType(Parent, MyPageRight).PageLoaderInit(Load, PanLoad, PanContent, PanAlways, Loader, AddressOf Load_OnFinish, AddressOf LoaderInput)
        '将最高 Drop 加入筛选
        If AllDrops IsNot Nothing AndAlso AllDrops.First > 250 Then
            Dim HighestVersion As String = McVersion.DropToVersion(AllDrops.First)
            If CType(TextSearchVersion.Items(1), MyComboBoxItem).Content.ToString <> HighestVersion Then '0 是全部
                TextSearchVersion.Items.Insert(1, New MyComboBoxItem With {.Content = HighestVersion})
            End If
        End If
    End Sub
    Private Function LoaderInput() As ResourceSearcher.SearchRequest
        AttachStorageCallback(Storage)
        Dim Request As New ResourceSearcher.SearchRequest(PageType, Storage, (Page + 1) * PAGE_SIZE)
        Dim GameVersion As String = If(TextSearchVersion.Text = "全部 (也可自行输入)", Nothing,
            If(TextSearchVersion.Text.Contains(".") OrElse TextSearchVersion.Text.Contains("w"), TextSearchVersion.Text, Nothing))
        With Request
            .SearchText = TextSearchName.Text
            .GameVersion = GameVersion
            .Tag = ComboSearchTag.SelectedItem.Tag
            .ModLoaders = If(PageType = ResourceTypes.Mod, Val(ComboSearchLoader.SelectedItem.Tag), ModLoaders.None)
            .Sources = CType(Val(ComboSearchSource.SelectedItem.Tag), ResourcePlatforms)
            .BypassDiskCache = BypassCacheNextRun
        End With
        BypassCacheNextRun = False
        Return Request
    End Function

    Private Sub AttachStorageCallback(TargetStorage As ResourceSearcher.SearchResult)
        If TargetStorage Is Nothing Then Return
        TargetStorage.OnBackgroundSourceDone =
            Sub(DoneStorage As ResourceSearcher.SearchResult, AddedCount As Integer, ErrMsg As String)
                RunInUi(
                    Sub()
                        If Storage IsNot DoneStorage Then Return
                        If ErrMsg IsNot Nothing Then
                            HintPending.Visibility = Visibility.Collapsed
                            HintError.Text = ErrMsg
                            HintError.Visibility = Visibility.Visible
                            UpdatePageControls()
                            Return
                        End If
                        If AddedCount <= 0 Then
                            SyncLock DoneStorage.SyncLockObj
                                DoneStorage.HasUnappliedMerge = False
                            End SyncLock
                            HintPending.Visibility = Visibility.Collapsed
                            UpdatePageControls()
                            Return
                        End If
                        '仅当用户仍在第 1 页顶部且未悬停在列表上时自动无感合入，否则提示点击合并避免跳屏
                        Dim CanAutoMerge As Boolean = (Page = 0 AndAlso Me.VerticalOffset < 10 AndAlso Not CardProjects.IsMouseOver)
                        If CanAutoMerge Then
                            SyncLock DoneStorage.SyncLockObj
                                DoneStorage.HasUnappliedMerge = False
                            End SyncLock
                            HintPending.Visibility = Visibility.Collapsed
                            RenderCurrentPage(ScrollTop:=False)
                        Else
                            Dim SourceLabel As String = If(DoneStorage.LastCompletedPlatform.HasValue, DoneStorage.LastCompletedPlatform.Value.ToString(), "补充源")
                            HintPending.Text = $"{SourceLabel} 已补充完成（新增 {AddedCount} 项），点击此处合并显示"
                            HintPending.Cursor = Cursors.Hand
                            HintPending.Visibility = Visibility.Visible
                            UpdatePageControls()
                            If Me.IsVisible Then
                                If Me.VerticalOffset >= 10 Then
                                    Hint($"{SourceLabel} 已加载完成（新增 {AddedCount} 项），回到顶部点击提示条可合并到列表", HintType.Blue)
                                Else
                                    Hint($"{SourceLabel} 已加载完成（新增 {AddedCount} 项），点击顶部提示条可合并到列表", HintType.Blue)
                                End If
                            End If
                        End If
                    End Sub)
            End Sub
    End Sub

    Private Sub HintPending_Click(sender As Object, e As MouseButtonEventArgs) Handles HintPending.Click
        If Storage Is Nothing OrElse Not Storage.HasUnappliedMerge Then Return
        SyncLock Storage.SyncLockObj
            Storage.HasUnappliedMerge = False
        End SyncLock
        HintPending.Visibility = Visibility.Collapsed
        RenderCurrentPage(ScrollTop:=True)
    End Sub

#End Region

    Public Storage As New ResourceSearcher.SearchResult
    ''' <summary>
    ''' 每页展示的结果数量。
    ''' </summary>
    Public Const PAGE_SIZE = 40
    Public Page As Integer = 0

    '结果 UI 化
    Private Sub Load_OnFinish()
        RenderCurrentPage(ScrollTop:=True)
    End Sub

    Private Sub RenderCurrentPage(ScrollTop As Boolean)
        Try
            Dim Snapshot As List(Of ResourceProject)
            Dim PendingPlat As ResourcePlatforms?
            Dim LastCompletedPlat As ResourcePlatforms?
            Dim HasUnapplied As Boolean
            Dim MergedCount As Integer
            Dim ErrMsg As String
            SyncLock Storage.SyncLockObj
                Snapshot = New List(Of ResourceProject)(Storage.Results)
                PendingPlat = Storage.PendingPlatform
                LastCompletedPlat = Storage.LastCompletedPlatform
                HasUnapplied = Storage.HasUnappliedMerge
                MergedCount = Storage.PendingMergedCount
                ErrMsg = Storage.ErrorMessage
            End SyncLock
            Logger.Info($"开始可视化{TypeNameSpaced}列表，已储藏 {Snapshot.Count} 个结果，当前在第 {Page + 1} 页")
            '列表项
            PanProjects.Children.Clear()
            If Snapshot.Count > 0 Then
                Dim Index As Integer = Math.Min(Page * PAGE_SIZE, Snapshot.Count - 1)
                For Each Result In Snapshot.GetRange(Index, Math.Min(Snapshot.Count - Index, PAGE_SIZE))
                    PanProjects.Children.Add(Result.ToResourceItem(
                        ShowMcVersionDesc:=Loader.Input Is Nothing OrElse Loader.Input.GameVersion Is Nothing,
                        ShowLoaderDesc:=(Loader.Input Is Nothing OrElse Loader.Input.ModLoaders = ModLoaders.None) AndAlso (PageType = ResourceTypes.Mod OrElse PageType = ResourceTypes.ModPack)))
                Next
            End If
            '页码
            UpdatePageControls()
            '渐进加载提示条
            If PendingPlat.HasValue Then
                HintPending.Text = $"已先展示现有结果，正在后台补充 {PendingPlat.Value}…"
                HintPending.Cursor = Cursors.Arrow
                HintPending.Visibility = Visibility.Visible
            ElseIf HasUnapplied AndAlso MergedCount > 0 Then
                Dim SourceLabel As String = If(LastCompletedPlat.HasValue, LastCompletedPlat.Value.ToString(), "补充源")
                HintPending.Text = $"{SourceLabel} 已补充完成（新增 {MergedCount} 项），点击此处合并显示"
                HintPending.Cursor = Cursors.Hand
                HintPending.Visibility = Visibility.Visible
            Else
                HintPending.Visibility = Visibility.Collapsed
            End If
            '错误信息
            If ErrMsg Is Nothing Then
                HintError.Visibility = Visibility.Collapsed
            Else
                HintError.Visibility = Visibility.Visible
                HintError.Text = ErrMsg
            End If
            '强制返回顶部
            If ScrollTop Then ScrollToTop()
        Catch ex As Exception
            Logger.Error(ex, $"可视化{TypeNameSpaced}列表出错")
        End Try
    End Sub

    Private Sub UpdatePageControls()
        Dim TotalCount As Integer
        Dim CfOff As Integer, CfTotal As Integer
        Dim MrOff As Integer, MrTotal As Integer
        SyncLock Storage.SyncLockObj
            TotalCount = Storage.Results.Count
            CfOff = Storage.CurseForgeOffset
            CfTotal = Storage.CurseForgeTotal
            MrOff = Storage.ModrinthOffset
            MrTotal = Storage.ModrinthTotal
        End SyncLock
        CardPages.Visibility = If(TotalCount > 40 OrElse CfOff < CfTotal OrElse MrOff < MrTotal,
                                  Visibility.Visible, Visibility.Collapsed)
        LabPage.Text = Page + 1
        BtnPageFirst.IsEnabled = Page > 1
        BtnPageFirst.Opacity = If(Page > 1, 1, 0.2)
        BtnPageLeft.IsEnabled = Page > 0
        BtnPageLeft.Opacity = If(Page > 0, 1, 0.2)
        Dim IsRightEnabled As Boolean = '由于 WPF 的未知 bug，读取到的 IsEnabled 可能是错误的值（#3319）
            TotalCount > PAGE_SIZE * (Page + 1) OrElse CfOff < CfTotal OrElse MrOff < MrTotal
        BtnPageRight.IsEnabled = IsRightEnabled
        BtnPageRight.Opacity = If(IsRightEnabled, 1, 0.2)
    End Sub

    '自动重试
    Private Sub Load_State(sender As Object, state As MyLoading.MyLoadingState, oldState As MyLoading.MyLoadingState) Handles Load.StateChanged
        Select Case Loader.State
            Case LoadState.Failed
                Dim ErrorMessage As String = ""
                If Loader.Error IsNot Nothing Then ErrorMessage = Loader.Error.Message
                If ErrorMessage.Contains("不是有效的 json 文件") Then
                    Logger.Warn($"下载的{TypeNameSpaced}列表 json 文件损坏，已自动重试")
                    CType(Parent, MyPageRight).PageLoaderRestart()
                End If
        End Select
    End Sub

    '切换页码
    Private Sub BtnPageFirst_Click(sender As Object, e As RoutedEventArgs) Handles BtnPageFirst.Click
        ChangePage(0)
    End Sub
    Private Sub BtnPageLeft_Click(sender As Object, e As RoutedEventArgs) Handles BtnPageLeft.Click
        ChangePage(Page - 1)
    End Sub
    Private Sub BtnPageRight_Click(sender As Object, e As RoutedEventArgs) Handles BtnPageRight.Click
        ChangePage(Page + 1)
    End Sub
    Private Sub ChangePage(NewPage As Integer)
        CardPages.IsEnabled = False
        Page = NewPage
        If Storage IsNot Nothing AndAlso Storage.HasUnappliedMerge Then
            SyncLock Storage.SyncLockObj
                Storage.HasUnappliedMerge = False
            End SyncLock
            HintPending.Visibility = Visibility.Collapsed
        End If
        FrmMain.BackToTop()
        Logger.Info($"{TypeName}：切换到第 {Page + 1} 页")
        RunInThread(
        Sub()
            Thread.Sleep(100) '等待向上滚的动画结束
            RunInUi(Sub() CardPages.IsEnabled = True)
            Loader.Start()
        End Sub)
    End Sub

#Region "搜索"

    '搜索按钮
    Private Sub StartNewSearch() Handles BtnSearchRun.Click
        Page = 0
        If Loader.ShouldStart(LoaderInput()) Then
            Storage?.CancelPending()
            Storage = New ResourceSearcher.SearchResult '避免连续搜索两次导致 ProjectStorage 引用丢失（#1311）
            HintPending.Visibility = Visibility.Collapsed
        End If
        Loader.Start()
    End Sub
    Private Sub EnterTrigger(sender As Object, e As KeyEventArgs) Handles TextSearchName.KeyDown, TextSearchVersion.KeyDown
        If e.Key = Key.Enter Then StartNewSearch()
    End Sub

    '重置按钮
    Private Sub ResetFilter() Handles BtnSearchReset.Click
        TextSearchName.Text = ""
        TextSearchVersion.Text = "全部 (也可自行输入)"
        TextSearchVersion.SelectedIndex = 0
        ComboSearchSource.SelectedIndex = 0
        ComboSearchTag.SelectedIndex = 0
        ComboSearchLoader.SelectedIndex = 0
        Loader.LastFinishedTime = 0 '要求强制重新开始
    End Sub

    '版本选择
    '#3067：当下拉菜单展开时，程序会被 WPF 挂起，因而无法更新 Grid 布局，所以必须延迟到下拉菜单收起后才能更新
    Private Sub TextSearchVersion_TextChanged() Handles TextSearchVersion.TextChanged
        If Not TextSearchVersion.IsDropDownOpen Then UpdateSearchLoaderVisibility()
    End Sub
    Private Sub UpdateSearchLoaderVisibility() Handles TextSearchVersion.DropDownClosed
        If PageType = ResourceTypes.Mod AndAlso (TextSearchVersion.Text.Contains(".") OrElse TextSearchVersion.Text.Contains("w")) Then
            ComboSearchLoader.Visibility = Visibility.Visible
            Grid.SetColumnSpan(TextSearchVersion, 1)
        Else
            ComboSearchLoader.Visibility = Visibility.Collapsed
            Grid.SetColumnSpan(TextSearchVersion, 2)
            ComboSearchLoader.SelectedIndex = 0
        End If
    End Sub

#End Region

    '安装已有整合包按钮
    Private Sub BtnSearchInstallModPack_Click(sender As Object, e As EventArgs) Handles BtnSearchInstallModPack.Click
        ModpackInstall()
    End Sub

End Class
