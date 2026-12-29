Imports System.Collections.ObjectModel
Imports System.IO
Imports System.Reflection
Imports System.Threading
Imports System.Windows.Shapes

Public Class PageLinkMain

#Region "状态管理（保留外部公共契约）"

    Public Enum LinkStates
        Waiting
        Loading
        Failed
        Finished
    End Enum

    Public Shared LinkState As LinkStates = LinkStates.Waiting

    Private Sub ChangeState(NewState As LinkStates)
        If LinkState = NewState Then Return
        Dim OldState = LinkState
        LinkState = NewState
        Logger.Info($"联机状态 {OldState} → {NewState}")
        RunInUi(
            Sub()
                Select Case NewState
                    Case LinkStates.Waiting : SwitchToWaiting(OldState)
                    Case LinkStates.Loading : SwitchToLoading(OldState)
                    Case LinkStates.Failed : SwitchToFailed(OldState)
                    Case LinkStates.Finished : SwitchToFinished(OldState)
                End Select
            End Sub)
    End Sub

    Private Sub LoaderInit() Handles Me.Initialized
        PageLoaderInit(Load, PanLoad, PanContent, PanAlways, LinkLoader, AutoRun:=False)
        AddHandler LinkLoader.OnStateChangedUi,
            Sub(Loader As LoaderBase, NewState As LoadState, OldState As LoadState)
                Select Case NewState
                    Case LoadState.Finished : ChangeState(LinkStates.Finished)
                    Case LoadState.Failed : ChangeState(LinkStates.Failed)
                End Select
            End Sub
    End Sub

    Private Sub UpdatePanelVisibility() Handles Me.PageEnter
        If FrmLinkMain Is Nothing Then Return
        FrmLinkMain.UpdateLoadCancelTheme()
        FrmLinkMain.PanSelect.Visibility = If(LinkState = LinkStates.Waiting, Visibility.Visible, Visibility.Collapsed)
        FrmLinkMain.PanFinish.Visibility = If(LinkState = LinkStates.Finished, Visibility.Visible, Visibility.Collapsed)
    End Sub

    Private Sub UpdateLoadCancelTheme()
        If BtnLoadCancel Is Nothing Then Return
        If ModSecret.IsDarkMode Then
            BtnLoadCancel.Theme = MyIconButton.Themes.TitleBar
            BtnLoadCancel.Opacity = 1
        Else
            BtnLoadCancel.Theme = MyIconButton.Themes.Black
            BtnLoadCancel.Opacity = 0.65
        End If
        BtnLoadCancel.RefreshAnim()
    End Sub

#End Region

#Region "会话资源与单例定时器"

    Private Session As LinkSessionContext = Nothing
    Private McListener As LinkMcLanService.McLanListener = Nothing
    Private McBridge As LinkMcLanService.LinkMcBridge = Nothing
    Private McBroadcaster As LinkMcLanService.McLanBroadcaster = Nothing

    Private Shared LastCode As String = Nothing
    Private Shared AutoJoinCode As String = Nothing
    Private Shared PollCts As CancellationTokenSource = Nothing
    Private Shared PollStarted As Integer = 0
    Private Shared LastNodeProbeSummary As String = Nothing
    Private Shared LastIpv6Available As Boolean = False
    Private Shared LastIpv6Address As String = Nothing

    Private IsUpdatingDriveUi As Boolean = False
    Private IsUpdatingLobbyMode As Boolean = False
    Private FailTitle As String = "准备失败"
    Private LastInviteText As String = ""
    Private TunProbeCounter As Integer = 0
    Private NatProbeStarted As Boolean = False
    Private CurrentHiddenNodeUrls As New List(Of String)

    Private WithEvents LinkLoader As New LoaderCombo(Of Integer)("联机", {
        New LoaderTask(Of Integer, Integer)("解析节点", AddressOf StepResolveNodes) With {.ProgressWeight = 12},
        New LoaderTask(Of Integer, List(Of NetFile))("检查内核", AddressOf StepPrepareCore) With {.ProgressWeight = 6},
        New LoaderDownload("下载内核", New List(Of NetFile)) With {.ProgressWeight = 32},
        New LoaderTask(Of Integer, Integer)("启动通道", AddressOf StepLaunchCore) With {.ProgressWeight = 50}
    })

    ''' <summary>外部兼容入口：停止所有联机进程。</summary>
    Public Shared Sub ProcessStop()
        StopPollTimer()
        LinkEngine.StopAllProcesses()
    End Sub

    Private Sub CleanupSessionResources()
        StopPollTimer()
        Try
            McBroadcaster?.Dispose()
        Catch
        End Try
        McBroadcaster = Nothing
        Try
            McListener?.Dispose()
        Catch
        End Try
        McListener = Nothing
        Try
            McBridge?.Dispose()
        Catch
        End Try
        McBridge = Nothing
        If Session IsNot Nothing AndAlso Session.IsHost AndAlso Session.DirectListenPort > 0 Then
            Try
                ModUpnp.TryDeletePortMapping(Session.DirectListenPort)
            Catch
            End Try
        End If
        LinkEngine.DeleteAddressFile()
        LinkEngine.StopAllProcesses()
        CurrentHiddenNodeUrls = New List(Of String)
        Session = Nothing
    End Sub

    Private Shared Sub StartPollTimer()
        If Interlocked.CompareExchange(PollStarted, 1, 0) <> 0 Then Return
        PollCts = New CancellationTokenSource()
        Dim Token As CancellationToken = PollCts.Token
        RunInNewThread(
            Sub()
                Dim TickMs As Integer = 0
                While Not Token.IsCancellationRequested
                    Try
                        Thread.Sleep(200)
                        TickMs += 200
                        If LinkState = LinkStates.Loading Then
                            RunInUi(Sub() FrmLinkMain?.UpdateProgressBar())
                        End If
                        If TickMs >= 1000 Then
                            TickMs = 0
                            If LinkState = LinkStates.Finished Then
                                FrmLinkMain?.UpdateRoomTick()
                            End If
                        End If
                    Catch ex As Exception
                        Logger.Warn(ex, "联机轮询异常")
                        Thread.Sleep(1500)
                    End Try
                End While
                Interlocked.Exchange(PollStarted, 0)
            End Sub, "Link Session Poll")
    End Sub

    Private Shared Sub StopPollTimer()
        Try
            PollCts?.Cancel()
            PollCts?.Dispose()
        Catch
        End Try
        PollCts = Nothing
        Interlocked.Exchange(PollStarted, 0)
    End Sub

#End Region

#Region "联机大厅 (Waiting)"

    Private Sub OnPageLoaded() Handles Me.Loaded
        UpdateLoadCancelTheme()
        RefreshLobby()
        If AutoJoinCode IsNot Nothing Then
            Dim Pending As String = AutoJoinCode
            AutoJoinCode = Nothing
            If LinkState = LinkStates.Waiting Then JoinInternal(Pending)
        End If
    End Sub

    Private Sub SwitchToWaiting(OldState As LinkStates)
        AniStop("Link FailActions")
        PanFailActions.Opacity = 1
        PanFailActions.RenderTransform = Nothing
        LinkLoader.Cancel()
        SyncLock LinkLoader.LockState
            LinkLoader.State = LoadState.Waiting
        End SyncLock
        CleanupSessionResources()
        If OldState <> LinkStates.Finished Then UpdatePanelVisibility()
        PageOnContentExit()
        RefreshLobby()
    End Sub

    Public Sub RefreshLobby()
        Dim Mode = GetCurrentConnectionMode()
        IsUpdatingLobbyMode = True
        ComboLobbyMode.SelectedIndex = CInt(Mode)
        IsUpdatingLobbyMode = False
        Select Case Mode
            Case LinkConnectionMode.DirectOnly
                DotLobbyStatus.Fill = MakeBrush("#3B82F6")
                LabLobbyNode.Text = "无外部跳板"
            Case LinkConnectionMode.CustomNodeOnly
                Dim Count = LinkNodeRegistry.ParseCustomPeers(Settings.Get(Of String)("LinkCustomPeer")).Count
                DotLobbyStatus.Fill = MakeBrush(If(Count > 0, "#22C55E", "#F59E0B"))
                LabLobbyNode.Text = If(Not String.IsNullOrEmpty(LastNodeProbeSummary), LastNodeProbeSummary, If(Count > 0, $"{Count} 个节点", "未填写节点"))
            Case LinkConnectionMode.ForceRelay
                DotLobbyStatus.Fill = MakeBrush(If(Not String.IsNullOrEmpty(LastNodeProbeSummary) AndAlso LastNodeProbeSummary.Contains("0/"), "#EF4444", "#F59E0B"))
                LabLobbyNode.Text = If(Not String.IsNullOrEmpty(LastNodeProbeSummary), LastNodeProbeSummary, "官方节点 · 强制中继")
            Case Else
                Dim CustomCount = LinkNodeRegistry.ParseCustomPeers(Settings.Get(Of String)("LinkCustomPeer")).Count
                If Not String.IsNullOrEmpty(LastNodeProbeSummary) Then
                    LabLobbyNode.Text = LastNodeProbeSummary
                    DotLobbyStatus.Fill = MakeBrush(If(LastNodeProbeSummary.Contains("0/"), "#EF4444", "#22C55E"))
                ElseIf CustomCount > 0 Then
                    LabLobbyNode.Text = $"自定义 {CustomCount}"
                    DotLobbyStatus.Fill = MakeBrush("#22C55E")
                Else
                    LabLobbyNode.Text = "官方节点"
                    DotLobbyStatus.Fill = MakeBrush("#22C55E")
                End If
        End Select

        RefreshIpv6BadgeAsync()
        RefreshDriveRadios()
        RefreshLastPortButton()
        RenderSavedRooms()
    End Sub

    Private Sub ComboLobbyMode_SelectionChanged(sender As Object, e As SelectionChangedEventArgs) Handles ComboLobbyMode.SelectionChanged
        If IsUpdatingLobbyMode OrElse ComboLobbyMode.SelectedIndex < 0 Then Return
        Settings.Set("LinkConnectionMode", ComboLobbyMode.SelectedIndex)
        LastNodeProbeSummary = Nothing
        RefreshLobby()
    End Sub

    Private Sub RefreshIpv6BadgeAsync()
        If Not Settings.Get(Of Boolean)("LinkPreferIpv6") Then
            BadgeLobbyIpv6.Visibility = Visibility.Collapsed
            Return
        End If
        RunInNewThread(
            Sub()
                Dim V6 As String = ModUpnp.GetGlobalIPv6()
                LastIpv6Available = Not String.IsNullOrEmpty(V6)
                LastIpv6Address = V6
                RunInUi(
                    Sub()
                        If FrmLinkMain Is Nothing Then Return
                        If LastIpv6Available Then
                            FrmLinkMain.BadgeLobbyIpv6.Visibility = Visibility.Visible
                            FrmLinkMain.BadgeLobbyIpv6.ToolTip = $"公网 IPv6 可用：{ModUpnp.MaskIp(V6)}"
                        Else
                            FrmLinkMain.BadgeLobbyIpv6.Visibility = Visibility.Collapsed
                        End If
                    End Sub)
            End Sub, "Link IPv6 Check")
    End Sub

    Private Sub RefreshDriveRadios()
        IsUpdatingDriveUi = True
        Dim IsTun As Boolean = Settings.Get(Of Boolean)("LinkTunMode")
        RadioDriveMc.Checked = Not IsTun
        RadioDriveTun.Checked = IsTun
        IsUpdatingDriveUi = False
    End Sub

    Private Sub RefreshLastPortButton()
        Dim Port As Integer = Settings.Get(Of Integer)("LinkLastPort")
        If Port >= 1024 AndAlso Port <= 65535 Then
            BtnLastPort.Text = $":{Port}"
            BtnLastPort.ToolTip = $"用上次端口 {Port} 直接开房"
            BtnLastPort.Visibility = Visibility.Visible
        Else
            BtnLastPort.Visibility = Visibility.Collapsed
        End If
    End Sub

    Private Sub RadioDriveTun_PreviewCheck(sender As Object, e As RouteEventArgs) Handles RadioDriveTun.PreviewCheck
        If IsUpdatingDriveUi Then Return
        If MyMsgBox("TUN 模式需要管理员权限，开启后创建或加入房间时会自动重启启动器。", "虚拟局域网 TUN", "开启", "取消") <> 1 Then
            e.Handled = True
        End If
    End Sub

    Private Sub RadioDrive_Changed(sender As Object, e As RouteEventArgs) Handles RadioDriveMc.Changed, RadioDriveTun.Changed
        If IsUpdatingDriveUi Then Return
        Settings.Set("LinkTunMode", RadioDriveTun.Checked)
    End Sub

    Private Sub BtnLobbySetup_Click() Handles BtnLobbySetup.Click
        FrmMain.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupLink)
    End Sub

    Private Sub BtnLobbyProbe_Click() Handles BtnLobbyProbe.Click
        If Not BtnLobbyProbe.IsEnabled Then Return
        BtnLobbyProbe.IsEnabled = False
        LabLobbyNode.Text = "测速中……"
        Dim Mode = GetCurrentConnectionMode()
        Dim CustomRaw = Settings.Get(Of String)("LinkCustomPeer")
        Dim IndexUrl = Settings.Get(Of String)("LinkNodeIndexUrl")
        RunInNewThread(
            Sub()
                Dim Res = LinkNodeRegistry.ResolveNodes(Mode, CustomRaw, IndexUrl, True, 1800)
                Dim V6 = ModUpnp.GetGlobalIPv6()
                LastIpv6Available = Not String.IsNullOrEmpty(V6)
                LastIpv6Address = V6
                Dim Alive = Res.Nodes.Where(Function(n) n.LatencyMs >= 0).ToList()
                If Mode = LinkConnectionMode.DirectOnly Then
                    LastNodeProbeSummary = "纯直连"
                ElseIf Res.Nodes.Count = 0 Then
                    LastNodeProbeSummary = "待配置"
                ElseIf Alive.Count > 0 Then
                    Dim Label As String = If(Alive(0).HideAddress, "官方节点", $"{Alive.Count}/{Res.Nodes.Count}")
                    LastNodeProbeSummary = $"{Label} · {Alive(0).LatencyMs}ms"
                Else
                    LastNodeProbeSummary = $"0/{Res.Nodes.Count} 可用"
                End If
                RunInUi(
                    Sub()
                        BtnLobbyProbe.IsEnabled = True
                        RefreshLobby()
                    End Sub)
            End Sub, "Link Lobby Probe")
    End Sub

    ' 快捷开房 / 加入
    Private Sub BtnQuickCreate_Click() Handles BtnQuickCreate.Click
        StartTemporaryHost(0)
    End Sub

    Private Sub BtnCreateWithPort_Click() Handles BtnCreateWithPort.Click
        Dim PortStr As String = MyMsgBoxInput("指定端口", "输入 Minecraft 局域网端口或其他游戏端口（1024–65535）。",
            ValidateRules:=New Collection(Of Validate) From {New ValidateInteger(1024, 65535)},
            HintText:=If(Settings.Get(Of Integer)("LinkLastPort") > 0, Settings.Get(Of Integer)("LinkLastPort").ToString(), "端口号"))
        If String.IsNullOrWhiteSpace(PortStr) Then Return
        StartTemporaryHost(CInt(PortStr.Trim()))
    End Sub

    Private Sub BtnLastPort_Click() Handles BtnLastPort.Click
        Dim Port As Integer = Settings.Get(Of Integer)("LinkLastPort")
        If Port < 1024 OrElse Port > 65535 Then Return
        StartTemporaryHost(Port)
    End Sub

    Private Sub StartTemporaryHost(ManualPort As Integer)
        If ManualPort >= 1024 AndAlso ManualPort <= 65535 Then Settings.Set("LinkLastPort", ManualPort)
        If Not EnsureAdminForTunIfNeeded() Then Return
        Dim NetName As String = Nothing, NetSec As String = Nothing
        LinkInviteCodec.GenerateNetworkCredentials(NetName, NetSec, ManualPort)
        Session = New LinkSessionContext With {
            .RoomName = If(ManualPort > 0, $"临时房间 :{ManualPort}", "临时房间"),
            .IsHost = True,
            .ConnectionMode = GetCurrentConnectionMode(),
            .DriveMode = GetCurrentDriveMode(),
            .NetworkName = NetName,
            .NetworkSecret = NetSec,
            .ManualPort = ManualPort
        }
        ChangeState(LinkStates.Loading)
    End Sub

    Private Sub BtnQuickJoin_Click() Handles BtnQuickJoin.Click
        Join()
    End Sub

    Public Shared Sub Join()
        Dim Code As String = MyMsgBoxInput("加入房间", "粘贴邀请码或好友网络口令（PHR1:...）。",
            HintText:=If(String.IsNullOrEmpty(LastCode), "邀请码", "上次邀请码"))
        If Code Is Nothing Then Return
        If Code = "" AndAlso Not String.IsNullOrEmpty(LastCode) Then Code = LastCode
        Join(Code)
    End Sub

    Public Shared Sub Join(Code As String)
        If LinkState <> LinkStates.Waiting Then
            Hint("你已经在联机房间中", HintType.Red)
        ElseIf FrmMain.PageCurrent = FormMain.PageType.Link Then
            FrmLinkMain.JoinInternal(Code)
        Else
            AutoJoinCode = Code
            FrmMain.PageChange(FormMain.PageType.Link, FormMain.PageSubType.LinkMain)
        End If
    End Sub

    Public Shared Function ValidateCodeFormat(Code As String) As String
        Return LinkInviteCodec.ValidateFormat(Code)
    End Function

    Public Sub JoinInternal(RawCode As String)
        Dim Parsed As LinkParsedInvite = Nothing
        Dim ErrMsg As String = Nothing
        If Not LinkInviteCodec.TryParseInvite(RawCode, Parsed, ErrMsg) Then
            Hint(ErrMsg, HintType.Red)
            Return
        End If
        If Not EnsureAdminForTunIfNeeded() Then Return
        Dim EffectiveMode = GetCurrentConnectionMode()
        Session = New LinkSessionContext With {
            .RoomName = If(String.IsNullOrWhiteSpace(Parsed.RoomName), Parsed.NetworkName, Parsed.RoomName),
            .IsHost = False,
            .ConnectionMode = EffectiveMode,
            .DriveMode = GetCurrentDriveMode(),
            .NetworkName = Parsed.NetworkName,
            .NetworkSecret = Parsed.NetworkSecret,
            .ManualPort = Parsed.ServerPort,
            .BridgePort = If(Parsed.BridgePort > 0, Parsed.BridgePort, LinkModels.LinkDefaultBridgePort),
            .DirectPeerEndpoints = Parsed.DirectEndpoints
        }
        LastCode = RawCode
        ChangeState(LinkStates.Loading)
    End Sub

    ' 好友网络 CRUD 与渲染
    Private Sub BtnRoomNew_Click() Handles BtnRoomNew.Click
        Dim Name As String = MyMsgBoxInput("新建好友网络", "给这个常驻房间起个名字。", HintText:="例如：周末养老服")
        If String.IsNullOrWhiteSpace(Name) Then Return
        Dim Room = LinkRoomStore.CreateRoom(Name.Trim(), True, GetCurrentDriveMode())
        Dim ErrMsg As String = Nothing
        Dim Renamed As Boolean = False
        If Not LinkRoomStore.TryUpsert(Room, ErrMsg, Renamed) Then
            Hint(ErrMsg, HintType.Red)
            Return
        End If
        RenderSavedRooms()
        Hint(If(Renamed, $"名称已存在，已自动创建为「{Room.Name}」", $"已创建「{Room.Name}」"), HintType.Green)
    End Sub

    Private Sub BtnRoomImport_Click() Handles BtnRoomImport.Click
        Dim Raw As String = MyMsgBoxInput("导入好友网络", "粘贴 PHR1 好友网络口令或邀请码。")
        If String.IsNullOrWhiteSpace(Raw) Then Return
        Dim Room As LinkSavedRoom = Nothing, ErrMsg As String = Nothing
        If Not LinkRoomStore.TryImportShareToken(Raw, Room, ErrMsg) Then
            Hint(ErrMsg, HintType.Red)
            Return
        End If
        Dim Renamed As Boolean = False
        If Not LinkRoomStore.TryUpsert(Room, ErrMsg, Renamed) Then
            Hint(ErrMsg, HintType.Red)
            Return
        End If
        RenderSavedRooms()
        Hint(If(Renamed, $"房间重名，已自动导入为「{Room.Name}」", $"已导入「{Room.Name}」"), HintType.Green)
    End Sub

    Private Sub RenderSavedRooms()
        PanRoomList.Children.Clear()
        Dim Rooms = LinkRoomStore.LoadAll()
        If Rooms.Count = 0 Then
            Dim Empty As New TextBlock With {
                .Text = "暂无好友网络",
                .FontSize = 12.5,
                .Opacity = 0.55,
                .HorizontalAlignment = HorizontalAlignment.Center,
                .Margin = New Thickness(0, 14, 0, 10)
            }
            PanRoomList.Children.Add(Empty)
            Return
        End If

        For i As Integer = 0 To Rooms.Count - 1
            Dim Room As LinkSavedRoom = Rooms(i)
            Dim RowBorder As New Border With {
                .CornerRadius = New CornerRadius(8),
                .Padding = New Thickness(12, 9, 10, 9),
                .Margin = New Thickness(0, If(i = 0, 0, 7), 0, 0),
                .Background = TryCast(Application.Current.FindResource("ColorBrush8"), Brush)
            }
            Dim Grid As New Grid()
            Grid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})
            Grid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
            Grid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})
            Grid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})
            Grid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})
            Grid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})

            Dim Dot As New Ellipse With {
                .Width = 7, .Height = 7,
                .Fill = MakeBrush(If(Room.PreferHost, "#3B82F6", "#10B981")),
                .VerticalAlignment = VerticalAlignment.Center,
                .Margin = New Thickness(0, 0, 10, 0)
            }
            Grid.Children.Add(Dot)

            Dim InfoStack As New StackPanel With {.VerticalAlignment = VerticalAlignment.Center}
            Dim TitleRow As New StackPanel With {.Orientation = Orientation.Horizontal}
            TitleRow.Children.Add(New TextBlock With {
                .Text = Room.Name,
                .FontSize = 13.5,
                .FontWeight = FontWeights.SemiBold,
                .VerticalAlignment = VerticalAlignment.Center,
                .Margin = New Thickness(0, 0, 8, 0)
            })
            TitleRow.Children.Add(MakePill(If(Room.DriveMode = LinkDriveMode.VirtualLanTun, "TUN", "MC")))
            TitleRow.Children.Add(MakePill(If(Room.PreferHost, "房主", "成员")))
            InfoStack.Children.Add(TitleRow)
            InfoStack.Children.Add(New TextBlock With {
                .Text = Room.NetworkName,
                .FontSize = 11,
                .Opacity = 0.55,
                .Margin = New Thickness(0, 2, 0, 0)
            })
            Grid.SetColumn(InfoStack, 1)
            Grid.Children.Add(InfoStack)

            Dim BtnConnect As New MyButton With {
                .Text = "连接", .ColorType = MyButton.ColorState.Highlight,
                .Padding = New Thickness(12, 3, 12, 3), .MinWidth = 58, .Margin = New Thickness(6, 0, 0, 0)
            }
            AddHandler BtnConnect.Click, Sub() ConnectSavedRoom(Room)
            Grid.SetColumn(BtnConnect, 2)
            Grid.Children.Add(BtnConnect)

            Dim BtnToken As New MyIconButton With {
                .Width = 26, .Height = 26, .VerticalAlignment = VerticalAlignment.Center,
                .Margin = New Thickness(6, 0, 0, 0),
                .Theme = MyIconButton.Themes.Color, .LogoScale = 0.85,
                .Logo = "M19,21H8V7H19M19,5H8A2,2 0 0,0 6,7V21A2,2 0 0,0 8,23H19A2,2 0 0,0 21,21V7A2,2 0 0,0 19,5M16,1H4A2,2 0 0,0 2,3V17H4V3H16V1Z",
                .ToolTip = "复制 PHR1 分享口令"
            }
            AddHandler BtnToken.Click, Sub()
                                           Dim Tok = LinkRoomStore.ExportShareToken(Room)
                                           ClipboardSet($"【PCL好友网络|{Tok}】", False)
                                           Hint("已复制好友网络口令", HintType.Green)
                                       End Sub
            Grid.SetColumn(BtnToken, 3)
            Grid.Children.Add(BtnToken)

            Dim BtnRole As New MyIconButton With {
                .Width = 26, .Height = 26, .VerticalAlignment = VerticalAlignment.Center,
                .Margin = New Thickness(4, 0, 0, 0),
                .Theme = MyIconButton.Themes.Color, .LogoScale = 0.9,
                .Logo = "M21,9L17,5V8H10V10H17V13M7,11L3,15L7,19V16H14V14H7V11Z",
                .ToolTip = If(Room.PreferHost, "切换为成员（当前默认房主）", "切换为房主（当前默认成员）")
            }
            AddHandler BtnRole.Click, Sub()
                                          Room.PreferHost = Not Room.PreferHost
                                          LinkRoomStore.Upsert(Room)
                                          RenderSavedRooms()
                                      End Sub
            Grid.SetColumn(BtnRole, 4)
            Grid.Children.Add(BtnRole)

            Dim BtnDel As New MyIconButton With {
                .Width = 26, .Height = 26, .VerticalAlignment = VerticalAlignment.Center,
                .Margin = New Thickness(4, 0, 0, 0),
                .Theme = MyIconButton.Themes.Red, .LogoScale = 0.95,
                .Logo = Logo.IconButtonDelete,
                .ToolTip = "删除好友网络"
            }
            AddHandler BtnDel.Click, Sub()
                                         If MyMsgBox($"确定删除「{Room.Name}」？", "删除好友网络", "删除", "取消", IsWarn:=True) <> 1 Then Return
                                         LinkRoomStore.Remove(Room.Id)
                                         RenderSavedRooms()
                                     End Sub
            Grid.SetColumn(BtnDel, 5)
            Grid.Children.Add(BtnDel)

            RowBorder.Child = Grid
            PanRoomList.Children.Add(RowBorder)
        Next
    End Sub

    Private Sub ConnectSavedRoom(Room As LinkSavedRoom)
        If Room.DriveMode = LinkDriveMode.VirtualLanTun AndAlso Not LinkEngine.IsCurrentProcessAdmin() Then
            Settings.Set("LinkTunMode", True)
            If Not EnsureAdminForTunIfNeeded() Then Return
        End If
        LinkRoomStore.TouchLastUsed(Room.Id)
        Session = New LinkSessionContext With {
            .RoomId = Room.Id,
            .RoomName = Room.Name,
            .IsHost = Room.PreferHost,
            .ConnectionMode = GetCurrentConnectionMode(),
            .DriveMode = Room.DriveMode,
            .NetworkName = Room.NetworkName,
            .NetworkSecret = Room.NetworkSecret,
            .ManualPort = Room.ManualPort
        }
        ChangeState(LinkStates.Loading)
    End Sub

#End Region

#Region "加载与失败 (Loading | Failed)"

    Private Sub SwitchToLoading(OldState As LinkStates)
        UpdateLoadCancelTheme()
        AniStop("Link FailActions")
        PanFailActions.Opacity = 1
        PanFailActions.RenderTransform = Nothing
        LinkEngine.ClearLogs()
        NatProbeStarted = False
        TunProbeCounter = 0
        PanFailActions.Visibility = Visibility.Collapsed
        LinkLoader.Start(IsForceRestart:=True)
        StartPollTimer()
        UpdateProgressBar(0)
        LabLoadTitle.Text = If(Session IsNot Nothing AndAlso Session.IsHost, "正在创建房间", "正在加入房间")
        UpdateLoadingText("1/4 解析节点…", "解析节点")
    End Sub

    Private Sub SwitchToFailed(OldState As LinkStates)
        UpdateLoadCancelTheme()
        LinkLoader.Cancel()
        CleanupSessionResources()
        UpdateProgressBar(1)
        LabLoadTitle.Text = FailTitle
        Dim ExObj = LinkLoader.Error
        LabLoadDesc.Text = LinkEngine.ExtractUserErrorMessage(ExObj)
        AniStop("Link FailActions")
        PanFailActions.Visibility = Visibility.Visible
        If IsLoaded AndAlso AniControlEnabled = 0 AndAlso AniSpeed < 100 Then
            PanFailActions.Opacity = 0
            PanFailActions.RenderTransform = New TranslateTransform(0, 6)
            AniStart({
                AaOpacity(PanFailActions, 1, 160, 40, New AniEaseOutFluent(AniEasePower.Weak)),
                AaTranslateY(PanFailActions, -6, 180, 40, New AniEaseOutFluent(AniEasePower.Strong)),
                AaCode(Sub() PanFailActions.RenderTransform = Nothing, , True)
            }, "Link FailActions")
        Else
            PanFailActions.Opacity = 1
            PanFailActions.RenderTransform = Nothing
        End If
        Dim Msg As String = LabLoadDesc.Text
        Dim IsNodeErr As Boolean = FailTitle.Contains("节点") OrElse Msg.Contains("跳板") OrElse Msg.Contains("节点")
        BtnFailDirect.Visibility = If(IsNodeErr AndAlso GetCurrentConnectionMode() <> LinkConnectionMode.DirectOnly, Visibility.Visible, Visibility.Collapsed)
        BtnFailNodes.Visibility = If(IsNodeErr, Visibility.Visible, Visibility.Collapsed)
        Logger.Warn(ExObj, $"联机失败：{FailTitle}")
    End Sub

    Private Sub UpdateLoadingText(Desc As String, FailBrief As String)
        FailTitle = FailBrief & "失败"
        RunInUi(Sub()
                    If FrmLinkMain Is Nothing Then Return
                    FrmLinkMain.LabLoadDesc.Text = Desc
                End Sub)
    End Sub

    Private Sub BtnLoadCancel_Click() Handles BtnLoadCancel.Click
        ChangeState(LinkStates.Waiting)
    End Sub

    Private Sub BtnFailRetry_Click() Handles BtnFailRetry.Click
        If Session Is Nothing Then
            ChangeState(LinkStates.Waiting)
            Return
        End If
        ChangeState(LinkStates.Loading)
    End Sub

    Private Sub BtnFailDirect_Click() Handles BtnFailDirect.Click
        Settings.Set("LinkConnectionMode", CInt(LinkConnectionMode.DirectOnly))
        ChangeState(LinkStates.Waiting)
        Hint("已切换至纯直连模式", HintType.Blue)
    End Sub

    Private Sub BtnFailNodes_Click() Handles BtnFailNodes.Click
        ChangeState(LinkStates.Waiting)
        FrmMain.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupLink)
    End Sub

    Private Sub UpdateProgressBar(Optional Value As Double = -1)
        If Value = -1 Then Value = LinkLoader.Progress
        Dim Cur As Double = ColumnProgressA.Width.Value
        If Math.Round(Value - Cur, 3) = 0 Then Return
        If Cur <= Value Then
            Dim Target As Double = If(Value >= 1, 1, Cur + (Value - Cur) ^ 2 * 0.5)
            AniStart({
                AaGridLengthWidth(ColumnProgressA, Target - Cur, 180, 0, New AniEaseOutFluent(AniEasePower.Weak)),
                AaGridLengthWidth(ColumnProgressB, (1 - Target) - ColumnProgressB.Width.Value, 180, 0, New AniEaseOutFluent(AniEasePower.Weak))
            }, "Link Progress")
        Else
            ColumnProgressA.Width = New GridLength(Value, GridUnitType.Star)
            ColumnProgressB.Width = New GridLength(1 - Value, GridUnitType.Star)
            AniStop("Link Progress")
        End If
    End Sub

    Private Sub CardLoad_SizeChanged() Handles CardLoad.SizeChanged
        RectProgressClip.Rect = New Rect(0, 0, CardLoad.ActualWidth, 12)
    End Sub

#End Region

#Region "后台加载流水线"

    Private ActiveNodeResult As LinkNodeRegistryResult = Nothing

    Private Sub StepResolveNodes(Task As LoaderTask(Of Integer, Integer))
        If Session Is Nothing Then Throw New OperationCanceledException()
        UpdateLoadingText("1/4 测速并选择节点…", "解析节点")
        Dim CustomRaw = Settings.Get(Of String)("LinkCustomPeer")
        Dim IndexUrl = Settings.Get(Of String)("LinkNodeIndexUrl")
        ActiveNodeResult = LinkNodeRegistry.ResolveNodes(Session.ConnectionMode, CustomRaw, IndexUrl, True, 1800)
        Session.NodeSourceLabel = ActiveNodeResult.SourceLabel
        Dim Alive = ActiveNodeResult.Nodes.Where(Function(n) n.LatencyMs >= 0).ToList()
        Session.SelectedNodes = If(Alive.Count > 0, Alive, ActiveNodeResult.Nodes)
        If Session.ConnectionMode = LinkConnectionMode.CustomNodeOnly AndAlso Session.SelectedNodes.Count = 0 Then
            Throw New Exception("$未填写有效的自定义节点，请在「设置 → 联机」中添加节点。")
        End If
        If Session.ConnectionMode = LinkConnectionMode.ForceRelay AndAlso Session.SelectedNodes.Count = 0 Then
            Throw New Exception("$当前无可用跳板节点，请检查网络或配置自定义节点。")
        End If
        ' 若 Auto 模式没有可用跳板，自动降级为纯直连
        If Session.ConnectionMode = LinkConnectionMode.Auto AndAlso Session.SelectedNodes.Count = 0 Then
            Session.ConnectionMode = LinkConnectionMode.DirectOnly
            Session.NodeSourceLabel = "无跳板 · 已切直连"
        End If
        Task.Progress = 1
    End Sub

    Private Sub StepPrepareCore(Task As LoaderTask(Of Integer, List(Of NetFile)))
        If Session Is Nothing Then Throw New OperationCanceledException()
        UpdateLoadingText("2/4 检查联机内核…", "检查内核")
        Dim NeedTun As Boolean = (Session.DriveMode = LinkDriveMode.VirtualLanTun)
        Dim Dir As String = LinkEngine.GetEasyTierDir()
        If Not LinkEngine.HasRequiredBinaries(Dir, NeedTun) Then
            Settings.Set("LinkEasyTierVersion", -1)
        End If
        Dim LocalVer As Integer = Settings.Get(Of Integer)("LinkEasyTierVersion")
        Dim TargetVer As Integer = If(ActiveNodeResult IsNot Nothing, ActiveNodeResult.EasyTierVersion, LinkModels.LinkDefaultEasyTierVersion)
        Dim Required As New List(Of NetFile)
        If LocalVer < TargetVer Then
            Dim Arch As String = "x86_64"
            Select Case GetType(String).Assembly.GetName().ProcessorArchitecture
                Case ProcessorArchitecture.X86 : Arch = "i686"
                Case ProcessorArchitecture.Amd64 : Arch = "x86_64"
                Case ProcessorArchitecture.Arm : Arch = "arm64"
            End Select
            Dim Urls = If(ActiveNodeResult IsNot Nothing AndAlso ActiveNodeResult.DownloadUrls.Count > 0,
                          ActiveNodeResult.DownloadUrls,
                          LinkModels.LinkDefaultDownloads.ToList())
            Required.Add(New NetFile(
                Urls.Select(Function(u) u.Replace("{arch}", Arch)),
                IO.Path.Combine(Dir, "EasyTier.zip"),
                New FileChecker With {.MinSize = 1024 * 1024 * 2}))
        End If
        Task.Output = Required
    End Sub

    Private Sub StepLaunchCore(Task As LoaderTask(Of Integer, Integer))
        If Session Is Nothing Then Throw New OperationCanceledException()
        UpdateLoadingText("3/4 启动隧道与桥接…", "启动内核")
        Dim Dir As String = LinkEngine.GetEasyTierDir()
        Dim ZipPath As String = IO.Path.Combine(Dir, "EasyTier.zip")
        If File.Exists(ZipPath) Then
            LinkEngine.ExtractEasyTierArchive(ZipPath, Dir, RequestTaskTempFolder())
            Dim TargetVer As Integer = If(ActiveNodeResult IsNot Nothing, ActiveNodeResult.EasyTierVersion, LinkModels.LinkDefaultEasyTierVersion)
            Settings.Set("LinkEasyTierVersion", TargetVer)
            If Not LinkEngine.HasRequiredBinaries(Dir, False) Then
                Throw New Exception("$联机内核解压失败，请检查网络或安全软件拦截。")
            End If
        End If

        Dim IsTun As Boolean = (Session.DriveMode = LinkDriveMode.VirtualLanTun)
        Dim PreferIpv6 As Boolean = Settings.Get(Of Boolean)("LinkPreferIpv6")
        Dim FreePorts = LinkEngine.PickBindablePorts(3, Session.ManualPort)
        Session.ClientPort = FreePorts(0)
        Session.RpcPort = FreePorts(1)
        Session.DirectListenPort = LinkEngine.PickPreferredOrFreePort(11010)

        If Session.IsHost AndAlso Not IsTun Then
            Dim BridgePref As Integer = LinkEngine.PickPreferredOrFreePort(LinkModels.LinkDefaultBridgePort)
            McBridge = New LinkMcLanService.LinkMcBridge()
            If McBridge.Start(BridgePref, Session.ManualPort) Then
                Session.BridgePort = McBridge.ListenPort
            End If
            McListener = New LinkMcLanService.McLanListener()
            AddHandler McListener.DetectedGameChanged, AddressOf OnHostMcGameChanged
            McListener.Start()
        End If

        Dim DeviceId As String = GetOrCreateDeviceId()
        Dim IsRelayOnly As Boolean = (Session.ConnectionMode = LinkConnectionMode.ForceRelay)
        If Session.IsHost Then
            Session.SelfVirtualIp = LinkModels.LinkHostVirtualIp
            If Not IsRelayOnly Then
                Dim Reason As String = ""
                Dim WanEp As String = Nothing
                If ModUpnp.TryMapPort(Session.DirectListenPort, WanEp, Reason) Then
                    Session.UpnpPublicEndpoint = WanEp
                End If
                If PreferIpv6 Then
                    Dim V6 As String = ModUpnp.GetGlobalIPv6()
                    If Not String.IsNullOrEmpty(V6) Then
                        Session.GlobalIpv6Endpoint = LinkEndpoint.FormatEndpoint(V6, Session.DirectListenPort)
                    End If
                End If
            End If
        ElseIf IsTun Then
            Session.SelfVirtualIp = LinkEngine.ComputeStableJoinerTunIp(DeviceId)
        End If

        Dim LatencyFirst As Boolean = (Settings.Get(Of Integer)("LinkLatencyMode") = 1)
        Dim ResolvedName As String = ""
        Dim ResolvedKind As LinkAccountKind = LinkAccountKind.Unknown
        LinkEngine.ResolvePlayerIdentity(
            Settings.Get(Of String)("LinkDisplayName"),
            Settings.Get(Of McLoginType)("LoginType"),
            Settings.Get(Of String)("CacheMsV2Name"),
            Settings.Get(Of String)("LoginLegacyName"),
            Settings.Get(Of String)("CacheAuthName"),
            Settings.Get(Of String)("CacheNideName"),
            ResolvedName,
            ResolvedKind)
        Session.SelfDeviceId = DeviceId
        Session.SelfDisplayName = ResolvedName
        Session.SelfAccountKind = ResolvedKind
        Dim Args As String = LinkEngine.BuildEasyTierArguments(Session, LatencyFirst, DeviceId, ResolvedName, PreferIpv6 AndAlso Not IsRelayOnly, ResolvedKind)
        Dim HiddenUrls = Session.SelectedNodes.Where(Function(n) n.HideAddress).Select(Function(n) n.Url).ToList()
        CurrentHiddenNodeUrls = HiddenUrls

        LinkEngine.StartCoreProcess(Args, IsTun, AddressOf OnCoreLogLine, HiddenUrls)
        Task.Progress = 0.25

        If Session.IsHost Then
            If IsTun Then
                WaitTunReady(Session.SelfVirtualIp)
            Else
                Thread.Sleep(900)
            End If
            If Not LinkEngine.IsProcessRunning Then
                ' 仅在端口占用/异常退出时换端口重试一次
                Dim OldPort = Session.DirectListenPort
                Session.DirectListenPort = LinkEngine.PickBindablePorts(1, OldPort)(0)
                Args = LinkEngine.BuildEasyTierArguments(Session, LatencyFirst, DeviceId, ResolvedName, PreferIpv6 AndAlso Not IsRelayOnly, ResolvedKind)
                LinkEngine.StopAllProcesses()
                Thread.Sleep(300)
                LinkEngine.StartCoreProcess(Args, IsTun, AddressOf OnCoreLogLine, HiddenUrls)
                If IsTun Then WaitTunReady(Session.SelfVirtualIp) Else Thread.Sleep(900)
            ElseIf Not LinkEngine.WaitPortListening(Session.DirectListenPort, 3000) Then
                Dim OldPort = Session.DirectListenPort
                Session.DirectListenPort = LinkEngine.PickBindablePorts(1, OldPort)(0)
                Args = LinkEngine.BuildEasyTierArguments(Session, LatencyFirst, DeviceId, ResolvedName, PreferIpv6 AndAlso Not IsRelayOnly, ResolvedKind)
                LinkEngine.StopAllProcesses()
                Thread.Sleep(300)
                LinkEngine.StartCoreProcess(Args, IsTun, AddressOf OnCoreLogLine, HiddenUrls)
                If IsTun Then WaitTunReady(Session.SelfVirtualIp) Else Thread.Sleep(900)
            End If
            If Not LinkEngine.IsProcessRunning Then
                Throw New Exception("$联机内核启动失败。" & vbCrLf & String.Join(vbCrLf, LinkEngine.GetRecentLogs(8)))
            End If
            If IsRelayOnly Then
                UpdateLoadingText("4/4 连接跳板节点…", "连接跳板")
                Dim RelayWaited As Integer = 0
                While RelayWaited < 24
                    If Task.IsCanceled Then Throw New OperationCanceledException()
                    If Not LinkEngine.IsProcessRunning Then
                        Throw New Exception("$联机内核意外退出。" & vbCrLf & String.Join(vbCrLf, LinkEngine.GetRecentLogs(8)))
                    End If
                    RefreshMembersCore(True)
                    If Session.Members.Any(Function(m) m.Role = LinkMemberRole.RelayNode AndAlso m.PingMs > 0) Then
                        Exit While
                    End If
                    RelayWaited += 1
                    Task.Progress = Math.Min(0.95, 0.4 + RelayWaited * 0.02)
                    Thread.Sleep(500)
                End While
            End If
            Task.Progress = 1
            Return
        End If

        ' 加入者等待连上房主；常驻好友网络在跳板就绪时可直接先进控制台等待房主上线
        Dim IsSavedRoom As Boolean = Not String.IsNullOrEmpty(Session.RoomId)
        UpdateLoadingText("4/4 正在连接房主…", "连接房主")
        Dim Waited As Integer = 0
        Do
            If Task.IsCanceled Then Throw New OperationCanceledException()
            Thread.Sleep(500)
            Waited += 1
            If Not LinkEngine.IsProcessRunning Then
                Throw New Exception("$联机内核意外退出。" & vbCrLf & String.Join(vbCrLf, LinkEngine.GetRecentLogs(8)))
            End If
            RefreshMembersCore(True)
            Dim Host = Session.Members.FirstOrDefault(Function(m) m.Role = LinkMemberRole.Host AndAlso m.PingMs > 0)
            If Host IsNot Nothing Then
                If Not IsTun AndAlso Host.BridgePort > 0 Then
                    Session.BridgePort = Host.BridgePort
                End If
                If IsTun Then WaitTunReady(Session.SelfVirtualIp)
                Task.Progress = 1
                Return
            End If
            Dim RelayReady As Boolean = Session.Members.Any(Function(m) m.Role = LinkMemberRole.RelayNode AndAlso m.PingMs > 0)
            If IsSavedRoom AndAlso RelayReady AndAlso Waited >= 10 Then
                If IsTun Then WaitTunReady(Session.SelfVirtualIp)
                Task.Progress = 1
                Return
            End If
            Task.Progress = Math.Min(0.95, 0.25 + Waited * 0.025)
            If Waited >= 50 Then
                Throw New Exception("$连接房主超时：房主尚未进入该房间或已关闭。")
            End If
        Loop
    End Sub

    Private Sub WaitTunReady(ExpectIp As String)
        UpdateLoadingText("等待虚拟网卡…", "创建虚拟网卡")
        For i As Integer = 1 To 60
            If LinkEngine.IsTunAdapterReady(ExpectIp) Then Return
            If Not LinkEngine.IsProcessRunning Then
                Throw New Exception("$虚拟网卡创建失败（请确认已允许管理员权限）。")
            End If
            Thread.Sleep(250)
        Next
        Throw New Exception($"$虚拟网卡等待超时（{ExpectIp}）。")
    End Sub

    Private Sub OnCoreLogLine(Line As String)
        Dim SafeLine As String = LinkEngine.RedactArgumentsForLog(Line, CurrentHiddenNodeUrls)
        LinkEngine.AppendLog(SafeLine)
        If SafeLine.ContainsIgnoreCase("new peer connection added") OrElse SafeLine.ContainsIgnoreCase("peer connection removed") Then
            Logger.Info($"[Link] {SafeLine}")
        End If
    End Sub

    Private Sub OnHostMcGameChanged(Game As LinkMcLanGame)
        If Session Is Nothing OrElse Not Session.IsHost Then Return
        Session.ActiveMcGame = Game
        If McBridge IsNot Nothing AndAlso Session.ManualPort <= 0 Then
            McBridge.TargetPort = If(Game IsNot Nothing, Game.Port, 0)
        End If
        RunInUi(Sub() RefreshConsoleUi())
    End Sub

#End Region

#Region "房间控制台 (Finished)"

    Private Sub SwitchToFinished(OldState As LinkStates)
        UpdatePanelVisibility()
        If Session Is Nothing Then
            ChangeState(LinkStates.Waiting)
            Return
        End If

        LastInviteText = BuildCurrentInvite()
        If Session.IsHost Then
            ModPlugin.RaiseLinkRoomCreated(LastInviteText)
            If Settings.Get(Of Boolean)("LinkWriteAddressFile") Then
                LinkEngine.WriteAddressFile(Session, LastInviteText)
            End If
            If Settings.Get(Of Boolean)("LinkAutoPublicIp") Then
                DetectPublicIpAsync(True)
            End If
        Else
            ModPlugin.RaiseLinkRoomJoined()
            If Session.DriveMode = LinkDriveMode.McNoTun Then
                McBroadcaster = New LinkMcLanService.McLanBroadcaster()
                McBroadcaster.Start(Session.RoomName, Session.ClientPort)
            End If
        End If

        RefreshConsoleUi()
        If Session.IsHost Then
            ClipboardSet(FormatClipboardInvite(LastInviteText), False)
            Hint("已复制邀请", HintType.Green)
        End If
        StartPollTimer()
    End Sub

    Private Sub UpdateRoomTick()
        If Session Is Nothing Then Return
        Try
            If Not LinkEngine.IsProcessRunning Then
                RunInUi(Sub()
                            Hint("联机内核已退出", HintType.Red)
                            ChangeState(LinkStates.Waiting)
                        End Sub)
                Return
            End If

            RefreshMembersCore(False)
            If Session.DriveMode = LinkDriveMode.VirtualLanTun Then
                TunProbeCounter += 1
                If TunProbeCounter >= 3 Then
                    TunProbeCounter = 0
                    Dim Port As Integer = If(Session.ManualPort > 0, Session.ManualPort, If(Session.ActiveMcGame IsNot Nothing, Session.ActiveMcGame.Port, 0))
                    If Port > 0 Then
                        Session.TunPortOk = If(Session.IsHost, LinkEngine.IsLocalPortListening(Port), LinkEngine.CanReachTcp(Session.HostVirtualIp, Port, 700))
                    End If
                End If
            End If

            If Not Session.IsHost AndAlso Session.FailCount >= 4 Then
                RunInUi(Sub()
                            MyMsgBox("与房主断开连接", "联机结束")
                            ChangeState(LinkStates.Waiting)
                        End Sub)
                Return
            End If

            If Not NatProbeStarted AndAlso (Session.SelfNatType = LinkNatType.Unknown OrElse Session.SelfNatType = LinkNatType.Pending) Then
                NatProbeStarted = True
                RunInNewThread(Sub()
                                   If Session IsNot Nothing Then Session.StunNatSummary = LinkEngine.ProbeNatByStun()
                               End Sub, "Link STUN Probe")
            End If

            If FrmMain.PageCurrent = FormMain.PageType.Link Then
                RunInUi(Sub() RefreshConsoleUi())
            End If
        Catch ex As Exception
            Logger.Warn(ex, "刷新房间状态出错")
        End Try
    End Sub

    Private Sub RefreshMembersCore(Silent As Boolean)
        If Session Is Nothing Then Return
        Dim CliPath As String = IO.Path.Combine(LinkEngine.GetEasyTierDir(), "联机模块 CLI.exe")
        Try
            Dim JsonText As String = LinkEngine.RunCliAndGetOutput(CliPath, $"-o json -p 127.0.0.1:{Session.RpcPort} peer", 1800)
            If String.IsNullOrWhiteSpace(JsonText) OrElse Not JsonText.TrimStart().StartsWith("[") Then Throw New Exception("CLI 返回异常")
            Dim Parsed = LinkEngine.ParseCliPeersJson(JsonText, Session.HostVirtualIp)
            Dim SelfMember = Parsed.FirstOrDefault(Function(m) m.Role = LinkMemberRole.Self)
            If SelfMember IsNot Nothing Then
                Session.SelfNatType = SelfMember.NatType
                If Not String.IsNullOrEmpty(SelfMember.VirtualIpv4) Then Session.SelfVirtualIp = SelfMember.VirtualIpv4
            End If
            Session.Members = Parsed
            Session.FailCount = 0
        Catch
            If Not Silent Then Session.FailCount += 1
        End Try
    End Sub

    Private Sub RefreshConsoleUi()
        If Session Is Nothing Then Return
        Dim IsTun As Boolean = (Session.DriveMode = LinkDriveMode.VirtualLanTun)
        LabFinishTitle.Text = Session.RoomName
        LabBadgeRole.Text = If(Session.IsHost, "房主", "成员")
        LabBadgeDrive.Text = If(IsTun, "TUN", "MC")
        BtnSaveRoom.Visibility = If(String.IsNullOrEmpty(Session.RoomId), Visibility.Visible, Visibility.Collapsed)
        BtnFinishCopy.Visibility = If(Session.IsHost, Visibility.Visible, Visibility.Collapsed)
        BtnFinishExit.Text = If(Session.IsHost, "关闭", "离开")

        Dim Others = Session.Members.Where(Function(m) m.Role = LinkMemberRole.Host OrElse m.Role = LinkMemberRole.Member).ToList()
        Dim HostPeer = Session.Members.FirstOrDefault(Function(m) m.Role = LinkMemberRole.Host)
        Dim RefPeer As LinkMemberInfo = If(Session.IsHost, Others.FirstOrDefault(), HostPeer)

        Dim IsRelayMode As Boolean = (Session.ConnectionMode = LinkConnectionMode.ForceRelay)
        If RefPeer IsNot Nothing Then
            Dim UseRelayBadge As Boolean = RefPeer.IsRelay OrElse IsRelayMode
            BadgeLinkPath.Background = MakeBrush(If(UseRelayBadge, "#22F59E0B", "#1F22C55E"))
            LabBadgePath.Foreground = MakeBrush(If(UseRelayBadge, "#D97706", "#16A34A"))
            LabBadgePath.Text = If(UseRelayBadge, "中继", "P2P")
            LabFinishPing.Text = If(RefPeer.PingMs >= 10, $"{RefPeer.PingMs:0} ms", $"{RefPeer.PingMs:0.0} ms")
        ElseIf IsRelayMode Then
            Dim RelayNode = Session.Members.FirstOrDefault(Function(m) m.Role = LinkMemberRole.RelayNode AndAlso m.PingMs > 0)
            BadgeLinkPath.Background = MakeBrush("#22F59E0B")
            LabBadgePath.Foreground = MakeBrush("#D97706")
            LabBadgePath.Text = If(RelayNode IsNot Nothing, "中继就绪", "连接中继")
            LabFinishPing.Text = If(RelayNode IsNot Nothing, If(RelayNode.PingMs >= 10, $"{RelayNode.PingMs:0} ms", $"{RelayNode.PingMs:0.0} ms"), "--")
        ElseIf Not Session.IsHost AndAlso HostPeer Is Nothing Then
            BadgeLinkPath.Background = MakeBrush("#1F3B82F6")
            LabBadgePath.Foreground = MakeBrush("#2563EB")
            LabBadgePath.Text = "等待房主"
            LabFinishPing.Text = "--"
        Else
            BadgeLinkPath.Background = MakeBrush("#1F3B82F6")
            LabBadgePath.Foreground = MakeBrush("#2563EB")
            LabBadgePath.Text = "等待"
            LabFinishPing.Text = "--"
        End If

        LabFinishPlayer.Text = (Others.Count + 1).ToString()

        ' 顶部 Hint 仅在撞名/中继时精简展示
        Dim HasDuplicateName As Boolean = Session.Members.Any(Function(m) m.Role <> LinkMemberRole.RelayNode AndAlso m.IsNameDuplicate)
        If HasDuplicateName Then
            HintFinish.Theme = MyHint.Themes.Yellow
            HintFinish.Text = "房间内存在重名玩家，进服可能冲突"
            HintFinish.Visibility = Visibility.Visible
        ElseIf RefPeer IsNot Nothing AndAlso RefPeer.IsRelay Then
            HintFinish.Theme = MyHint.Themes.Yellow
            HintFinish.Text = "当前经跳板中继"
            HintFinish.Visibility = Visibility.Visible
        Else
            HintFinish.Visibility = Visibility.Collapsed
        End If

        ' MC 游戏通道条
        Dim EffectivePort As Integer = If(Session.ManualPort > 0, Session.ManualPort, If(Session.ActiveMcGame IsNot Nothing, Session.ActiveMcGame.Port, 0))
        If Session.IsHost Then
            BtnMcChannelAction.Text = "指定端口"
            BtnMcChannelAction.Visibility = Visibility.Visible
            If Session.ManualPort > 0 Then
                DotMcChannel.Fill = MakeBrush("#22C55E")
                LabFinishDesc.Text = $"已绑定端口 :{Session.ManualPort}"
            ElseIf Session.ActiveMcGame IsNot Nothing Then
                DotMcChannel.Fill = MakeBrush("#22C55E")
                LabFinishDesc.Text = $"{Session.ActiveMcGame.Motd} (:{Session.ActiveMcGame.Port})"
            Else
                DotMcChannel.Fill = MakeBrush("#3B82F6")
                LabFinishDesc.Text = "等待 MC 开放局域网"
            End If
            LabFinishPort.Text = If(EffectivePort > 0, EffectivePort.ToString(), $"桥接:{Session.BridgePort}")
            BtnFinishPort.Visibility = Visibility.Visible
            LineFinishPort.Visibility = Visibility.Visible
            BtnFinishIp.Visibility = Visibility.Collapsed
        Else
            Dim JoinAddr As String = If(IsTun, $"{Session.HostVirtualIp}:{EffectivePort}", $"127.0.0.1:{Session.ClientPort}")
            If HostPeer Is Nothing Then
                DotMcChannel.Fill = MakeBrush("#3B82F6")
                LabFinishDesc.Text = "等待房主上线"
                BtnMcChannelAction.Visibility = Visibility.Collapsed
            Else
                DotMcChannel.Fill = MakeBrush("#22C55E")
                LabFinishDesc.Text = If(IsTun, $"虚拟地址：{JoinAddr}", $"已广播至多人游戏 · {JoinAddr}")
                BtnMcChannelAction.Text = "复制"
                BtnMcChannelAction.Visibility = Visibility.Visible
            End If
            LabFinishIp.Text = JoinAddr
            BtnFinishIp.Visibility = Visibility.Visible
            BtnFinishPort.Visibility = Visibility.Collapsed
            LineFinishPort.Visibility = Visibility.Collapsed
        End If

        ' 原生 MC 直连（仅 DirectOnly + 房主 + 有 IPv6/UPnP + 已知游戏端口）
        Dim NativeAddr As String = Nothing
        If Session.IsHost AndAlso Session.ConnectionMode = LinkConnectionMode.DirectOnly AndAlso EffectivePort > 0 Then
            If Not String.IsNullOrEmpty(Session.GlobalIpv6Endpoint) Then
                Dim S As String = Nothing, H As String = Nothing, P As Integer = 0, V6 As Boolean = False
                If LinkEndpoint.TryParse(Session.GlobalIpv6Endpoint, S, H, P, V6) Then
                    NativeAddr = LinkEndpoint.FormatEndpoint(H, EffectivePort)
                End If
            ElseIf Not String.IsNullOrEmpty(Session.UpnpPublicEndpoint) Then
                Dim S As String = Nothing, H As String = Nothing, P As Integer = 0, V6 As Boolean = False
                If LinkEndpoint.TryParse(Session.UpnpPublicEndpoint, S, H, P, V6) Then
                    NativeAddr = LinkEndpoint.FormatEndpoint(H, EffectivePort)
                End If
            End If
        End If
        If Not String.IsNullOrEmpty(NativeAddr) Then
            PanNativeDirect.Visibility = Visibility.Visible
            LabNativeDirect.Text = NativeAddr
        Else
            PanNativeDirect.Visibility = Visibility.Collapsed
        End If

        ' 在线成员列表
        RenderMembersList()

        ' 房主地址卡（强制跳板中继模式下隐藏直连地址）
        If Session.IsHost AndAlso Session.ConnectionMode <> LinkConnectionMode.ForceRelay Then
            CardAddresses.Visibility = Visibility.Visible
            Dim LanIp = ModUpnp.GetLanIPv4()
            If String.IsNullOrEmpty(LanIp) Then LanIp = "127.0.0.1"
            LabAddrLan.Text = $"{LanIp}:{Session.DirectListenPort}"
            LabAddrWan.Text = If(String.IsNullOrEmpty(Session.UpnpPublicEndpoint), "未映射", Session.UpnpPublicEndpoint)
            BtnAddrWanCopy.IsEnabled = Not String.IsNullOrEmpty(Session.UpnpPublicEndpoint)
            LabAddrV6.Text = If(String.IsNullOrEmpty(Session.GlobalIpv6Endpoint), "不可用", Session.GlobalIpv6Endpoint)
            BtnAddrV6Copy.IsEnabled = Not String.IsNullOrEmpty(Session.GlobalIpv6Endpoint)
            LabAddrPublic.Text = If(String.IsNullOrEmpty(Session.DetectedPublicIp), "未检测", $"{ModUpnp.MaskIp(Session.DetectedPublicIp)}")
            BtnAddrPublicCopy.IsEnabled = Not String.IsNullOrEmpty(Session.DetectedPublicIp)
        Else
            CardAddresses.Visibility = Visibility.Collapsed
        End If
    End Sub

    Private Sub RenderMembersList()
        PanMemberList.Children.Clear()
        If Session Is Nothing Then Return
        Dim DisplayMembers As New List(Of LinkMemberInfo)
        Dim SelfItem = Session.Members.FirstOrDefault(Function(m) m.Role = LinkMemberRole.Self)
        If SelfItem Is Nothing Then
            SelfItem = New LinkMemberInfo With {
                .DisplayName = If(Not String.IsNullOrWhiteSpace(Session.SelfDisplayName), Session.SelfDisplayName, If(Session.IsHost, $"房主-{Session.SelfDeviceId}", $"玩家-{Session.SelfDeviceId}")),
                .VirtualIpv4 = If(String.IsNullOrEmpty(Session.SelfVirtualIp), "-", Session.SelfVirtualIp),
                .Role = LinkMemberRole.Self,
                .NatType = Session.SelfNatType,
                .AccountKind = Session.SelfAccountKind,
                .DeviceId = Session.SelfDeviceId
            }
        End If
        DisplayMembers.Add(SelfItem)
        DisplayMembers.AddRange(Session.Members.Where(Function(m) m.Role = LinkMemberRole.Host OrElse m.Role = LinkMemberRole.Member))
        LinkEngine.ApplyDuplicateNameFlags(DisplayMembers)

        For i As Integer = 0 To DisplayMembers.Count - 1
            Dim M As LinkMemberInfo = DisplayMembers(i)
            Dim Row As New Border With {
                .CornerRadius = New CornerRadius(7),
                .Padding = New Thickness(12, 8, 12, 8),
                .Margin = New Thickness(0, If(i = 0, 0, 6), 0, 0),
                .Background = TryCast(Application.Current.FindResource("ColorBrush8"), Brush),
                .ToolTip = $"NAT：{LinkModels.DescribeNat(M.NatType)}{If(String.IsNullOrEmpty(M.Protocol), "", $" · {M.Protocol}")}"
            }
            Dim Grid As New Grid()
            Grid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})
            Grid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
            Grid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})
            Grid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = GridLength.Auto})
            Grid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(64)})

            Dim DotColor As String = If(M.Role = LinkMemberRole.Self, "#22C55E", If(M.IsRelay, "#F59E0B", "#22C55E"))
            Grid.Children.Add(New Ellipse With {.Width = 7, .Height = 7, .Fill = MakeBrush(DotColor), .VerticalAlignment = VerticalAlignment.Center, .Margin = New Thickness(0, 0, 9, 0)})

            Dim NameStack As New StackPanel With {.Orientation = Orientation.Horizontal, .VerticalAlignment = VerticalAlignment.Center}
            Dim ShortTag As String = If(M.IsNameDuplicate AndAlso M.DeviceId.Length >= 4, $" #{M.DeviceId.Substring(0, 4)}", "")
            NameStack.Children.Add(New TextBlock With {
                .Text = If(M.Role = LinkMemberRole.Self, $"{M.DisplayName}{ShortTag} (我)", $"{M.DisplayName}{ShortTag}"),
                .FontSize = 13, .Margin = New Thickness(0, 0, 7, 0), .VerticalAlignment = VerticalAlignment.Center
            })
            If M.AccountKind <> LinkAccountKind.Unknown Then
                NameStack.Children.Add(MakeAccountPill(M.AccountKind))
            End If
            If M.Role = LinkMemberRole.Host OrElse (M.Role = LinkMemberRole.Self AndAlso Session.IsHost) Then
                NameStack.Children.Add(MakePill("房主"))
            End If
            If M.IsNameDuplicate Then
                NameStack.Children.Add(MakeColorPill("撞名", "#22EF4444", "#DC2626", "房间内存在重名玩家，进入游戏可能会互相踢出"))
            End If
            Grid.SetColumn(NameStack, 1)
            Grid.Children.Add(NameStack)

            Dim IpText As New TextBlock With {
                .Text = If(String.IsNullOrEmpty(M.VirtualIpv4), "-", M.VirtualIpv4),
                .FontSize = 12, .Opacity = 0.72, .VerticalAlignment = VerticalAlignment.Center,
                .Margin = New Thickness(0, 0, 12, 0), .Cursor = Cursors.Hand, .ToolTip = "点击复制虚拟 IP"
            }
            Dim CaptIp As String = M.VirtualIpv4
            AddHandler IpText.MouseLeftButtonUp, Sub()
                                                     If String.IsNullOrEmpty(CaptIp) Then Return
                                                     ClipboardSet(CaptIp, False)
                                                     Hint("已复制虚拟 IP", HintType.Green)
                                                 End Sub
            Grid.SetColumn(IpText, 2)
            Grid.Children.Add(IpText)

            Dim PathBadge = MakePill(If(M.Role = LinkMemberRole.Self, "本机", If(M.IsRelay, "中继", "P2P")))
            PathBadge.Margin = New Thickness(0, 0, 8, 0)
            Grid.SetColumn(PathBadge, 3)
            Grid.Children.Add(PathBadge)

            Dim PingColor As String = "#6B7280"
            Dim PingStr As String = "--"
            If M.Role <> LinkMemberRole.Self AndAlso M.PingMs > 0 Then
                PingStr = If(M.PingMs >= 10, $"{M.PingMs:0} ms", $"{M.PingMs:0.0} ms")
                PingColor = If(M.PingMs < 50, "#16A34A", If(M.PingMs < 150, "#D97706", "#DC2626"))
            End If
            Dim PingLabel As New TextBlock With {
                .Text = PingStr, .FontSize = 12, .Foreground = MakeBrush(PingColor),
                .HorizontalAlignment = HorizontalAlignment.Right, .VerticalAlignment = VerticalAlignment.Center
            }
            Grid.SetColumn(PingLabel, 4)
            Grid.Children.Add(PingLabel)

            Row.Child = Grid
            PanMemberList.Children.Add(Row)
        Next
    End Sub

    Private Function BuildCurrentInvite() As String
        If Session Is Nothing Then Return ""
        Dim Endpoints As New List(Of String)
        If Session.IsHost AndAlso Session.ConnectionMode <> LinkConnectionMode.ForceRelay Then
            If Not String.IsNullOrEmpty(Session.GlobalIpv6Endpoint) Then Endpoints.Add(Session.GlobalIpv6Endpoint)
            If Not String.IsNullOrEmpty(Session.UpnpPublicEndpoint) Then Endpoints.Add(Session.UpnpPublicEndpoint)
            Dim LanIp = ModUpnp.GetLanIPv4()
            If Not String.IsNullOrEmpty(LanIp) Then Endpoints.Add($"{LanIp}:{Session.DirectListenPort}")
        End If
        Return LinkInviteCodec.EncodeFriendRoomToken(Session.RoomName, Session.NetworkName, Session.NetworkSecret, Session.BridgePort, Endpoints)
    End Function

    Private Function FormatClipboardInvite(Token As String) As String
        Return $"在 PCL Harness 中输入邀请【{Token}】"
    End Function

    ' 控制台按钮事件
    Private Sub BtnFinishCopy_Click() Handles BtnFinishCopy.Click
        LastInviteText = BuildCurrentInvite()
        ClipboardSet(FormatClipboardInvite(LastInviteText), False)
        Settings.Set("LinkLastAutoJoinInviteCode", FormatClipboardInvite(LastInviteText))
        Hint("已复制邀请", HintType.Green)
    End Sub

    Private Sub BtnSaveRoom_Click() Handles BtnSaveRoom.Click
        If Session Is Nothing Then Return
        Dim Name As String = MyMsgBoxInput("存为好友网络", "输入房间备注名。", HintText:=Session.RoomName)
        If String.IsNullOrWhiteSpace(Name) Then Return
        Dim Saved As New LinkSavedRoom With {
            .Name = Name.Trim(),
            .NetworkName = Session.NetworkName,
            .NetworkSecret = Session.NetworkSecret,
            .PreferHost = Session.IsHost,
            .DriveMode = Session.DriveMode,
            .ManualPort = Session.ManualPort,
            .LastUsedUtc = DateTime.UtcNow.ToString("O")
        }
        Dim ErrMsg As String = Nothing
        Dim Renamed As Boolean = False
        If Not LinkRoomStore.TryUpsert(Saved, ErrMsg, Renamed) Then
            Hint(ErrMsg, HintType.Red)
            Return
        End If
        Session.RoomId = Saved.Id
        Session.RoomName = Saved.Name
        RefreshConsoleUi()
        Hint(If(Renamed, $"房间重名，已保存为「{Saved.Name}」", "已保存至好友网络"), HintType.Green)
    End Sub

    Private Sub BtnMcChannelAction_Click() Handles BtnMcChannelAction.Click
        If Session Is Nothing Then Return
        If Session.IsHost Then
            Dim DefaultPort As String = If(Session.ManualPort > 0, Session.ManualPort.ToString(), "")
            Dim Raw As String = MyMsgBoxInput("指定端口", "留空恢复自动捕获 MC 局域网。", HintText:=If(DefaultPort = "", "1024–65535", DefaultPort))
            If Raw Is Nothing Then Return
            If String.IsNullOrWhiteSpace(Raw) Then
                Session.ManualPort = 0
                If McBridge IsNot Nothing Then McBridge.TargetPort = If(Session.ActiveMcGame IsNot Nothing, Session.ActiveMcGame.Port, 0)
            Else
                Dim P As Integer
                If Not Integer.TryParse(Raw.Trim(), P) OrElse P < 1 OrElse P > 65535 Then
                    Hint("端口无效", HintType.Red)
                    Return
                End If
                Session.ManualPort = P
                Settings.Set("LinkLastPort", P)
                If McBridge IsNot Nothing Then McBridge.TargetPort = P
            End If
            RefreshConsoleUi()
        Else
            ClipboardSet(LabFinishIp.Text, False)
            Hint("已复制游戏地址", HintType.Green)
        End If
    End Sub

    Private Sub BtnCopyNativeDirect_Click() Handles BtnCopyNativeDirect.Click
        If String.IsNullOrEmpty(LabNativeDirect.Text) Then Return
        ClipboardSet(LabNativeDirect.Text, False)
        Hint("已复制原生直连地址", HintType.Green)
    End Sub

    Private Sub BtnAddrLanCopy_Click() Handles BtnAddrLanCopy.Click
        ClipboardSet(LabAddrLan.Text, False)
        Hint("已复制局域网地址", HintType.Green)
    End Sub

    Private Sub BtnAddrWanCopy_Click() Handles BtnAddrWanCopy.Click
        If Session Is Nothing OrElse String.IsNullOrEmpty(Session.UpnpPublicEndpoint) Then Return
        ClipboardSet(Session.UpnpPublicEndpoint, False)
        Hint("已复制 UPnP 地址", HintType.Green)
    End Sub

    Private Sub BtnAddrV6Copy_Click() Handles BtnAddrV6Copy.Click
        If Session Is Nothing OrElse String.IsNullOrEmpty(Session.GlobalIpv6Endpoint) Then Return
        ClipboardSet(Session.GlobalIpv6Endpoint, False)
        Hint("已复制 IPv6 地址", HintType.Green)
    End Sub

    Private Sub BtnDetectIp_Click() Handles BtnDetectIp.Click
        DetectPublicIpAsync(False)
    End Sub

    Private Sub BtnAddrPublicCopy_Click() Handles BtnAddrPublicCopy.Click
        If Session Is Nothing OrElse String.IsNullOrEmpty(Session.DetectedPublicIp) Then Return
        ClipboardSet(Session.DetectedPublicIp, False)
        Hint("已复制公网 IP", HintType.Green)
    End Sub

    Private Sub DetectPublicIpAsync(Silent As Boolean)
        If Session Is Nothing OrElse Not Session.IsHost Then Return
        RunInNewThread(
            Sub()
                Dim Ip As String = Nothing, Src As String = Nothing, Reason As String = Nothing
                Dim Ok As Boolean = ModUpnp.TryGetPublicIp(Ip, Src, Reason, True)
                RunInUi(
                    Sub()
                        If Session Is Nothing Then Return
                        If Ok Then
                            Session.DetectedPublicIp = Ip
                            Session.DetectedPublicIpSource = Src
                            If Settings.Get(Of Boolean)("LinkWriteAddressFile") Then
                                LinkEngine.WriteAddressFile(Session, LastInviteText)
                            End If
                            RefreshConsoleUi()
                            If Not Silent Then Hint($"已获取公网 IP（{Src}）", HintType.Green)
                        ElseIf Not Silent Then
                            Hint($"获取失败：{Reason}", HintType.Red)
                        End If
                    End Sub)
            End Sub, "Link Public IP")
    End Sub

    Private Sub BtnFinishIp_Click() Handles BtnFinishIp.MouseLeftButtonUp
        ClipboardSet(LabFinishIp.Text, False)
        Hint("已复制地址", HintType.Green)
    End Sub

    Private Sub BtnLinkDiag_Click() Handles BtnLinkDiag.Click
        If Not BtnLinkDiag.IsEnabled Then Return
        BtnLinkDiag.IsEnabled = False
        Dim CtxSnapshot = Session
        RunInNewThread(
            Sub()
                Dim Report As String = LinkEngine.BuildDiagnosisReport(CtxSnapshot)
                RunInUi(
                    Sub()
                        BtnLinkDiag.IsEnabled = True
                        MyMsgBox(Report, "联机诊断", "复制", "关闭", Button1Action:=Sub() ClipboardSet(Report, False))
                    End Sub)
            End Sub, "Link Diagnosis")
    End Sub

    Private Sub BtnFinishExit_Click() Handles BtnFinishExit.Click
        TryExit(False, False)
    End Sub

    Public Function TryExit(Silent As Boolean, Closing As Boolean) As Boolean
        If LinkState = LinkStates.Waiting OrElse LinkState = LinkStates.Failed Then Return False
        Dim MemberCount As Integer = If(Session Is Nothing, 0, Session.Members.Where(Function(m) m.Role = LinkMemberRole.Host OrElse m.Role = LinkMemberRole.Member).Count())
        If Not Silent Then
            If Session IsNot Nothing AndAlso Session.IsHost AndAlso MemberCount > 0 Then
                If MyMsgBox("关闭房间后所有成员将断开连接。", "关闭房间", "确定", "取消", IsWarn:=True) = 2 Then Return True
            ElseIf Closing Then
                If MyMsgBox("确定退出当前联机房间？", "退出联机", "确定", "取消") = 2 Then Return True
            End If
        End If
        ModPlugin.RaiseLinkRoomClosed()
        ChangeState(LinkStates.Waiting)
        Return False
    End Function

#End Region

#Region "辅助方法"

    Private Shared Function GetOrCreateDeviceId() As String
        Dim Existing As String = If(Settings.Get(Of String)("LinkDeviceId"), "").Trim().ToUpperInvariant()
        If Existing.Length = 6 Then Return Existing
        Dim Generated As String = Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant()
        Settings.Set("LinkDeviceId", Generated)
        Return Generated
    End Function

    Private Shared Function GetCurrentConnectionMode() As LinkConnectionMode
        Dim Raw As Integer = Settings.Get(Of Integer)("LinkConnectionMode")
        If Raw < 0 OrElse Raw > 3 Then Return LinkConnectionMode.Auto
        Return CType(Raw, LinkConnectionMode)
    End Function

    Private Shared Function GetCurrentDriveMode() As LinkDriveMode
        Return If(Settings.Get(Of Boolean)("LinkTunMode"), LinkDriveMode.VirtualLanTun, LinkDriveMode.McNoTun)
    End Function

    Private Shared Function EnsureAdminForTunIfNeeded() As Boolean
        If GetCurrentDriveMode() <> LinkDriveMode.VirtualLanTun OrElse LinkEngine.IsCurrentProcessAdmin() Then Return True
        If MyMsgBox("TUN 模式需要管理员权限，启动器将重启以提权。", "需要管理员权限", "继续", "取消") <> 1 Then Return False
        Settings.Set("LinkJumpOnNextStart", True)
        Dim StartCmd As String = "/c ping -n 4 127.0.0.1 >nul & start """" """ & PathExe & """"
        Dim Info As New ProcessStartInfo With {
            .FileName = "cmd.exe",
            .Arguments = StartCmd,
            .UseShellExecute = True,
            .Verb = "runas",
            .WindowStyle = ProcessWindowStyle.Hidden
        }
        Try
            Process.Start(Info)
        Catch ex As ComponentModel.Win32Exception
            If ex.NativeErrorCode = 1223 Then
                Hint("已取消管理员权限授权", HintType.Red)
                Return False
            End If
            Throw
        End Try
        RunInNewThread(
            Sub()
                Thread.Sleep(500)
                RunInUi(Sub() FrmMain.Close())
            End Sub)
        Return False
    End Function

    Private Shared Function MakeBrush(Hex As String) As SolidColorBrush
        Return New SolidColorBrush(CType(ColorConverter.ConvertFromString(Hex), Color))
    End Function

    Private Shared Function MakePill(Text As String) As Border
        Return New Border With {
            .CornerRadius = New CornerRadius(6),
            .Padding = New Thickness(6, 1, 6, 1),
            .Margin = New Thickness(0, 0, 5, 0),
            .VerticalAlignment = VerticalAlignment.Center,
            .Background = TryCast(Application.Current.FindResource("ColorBrush7"), Brush),
            .Child = New TextBlock With {
                .Text = Text,
                .FontSize = 10.5,
                .Foreground = TryCast(Application.Current.FindResource("ColorBrush2"), Brush)
            }
        }
    End Function

    Private Shared Function MakeColorPill(Text As String, BgHex As String, FgHex As String, Optional Tip As String = Nothing) As Border
        Return New Border With {
            .CornerRadius = New CornerRadius(6),
            .Padding = New Thickness(6, 1, 6, 1),
            .Margin = New Thickness(0, 0, 5, 0),
            .VerticalAlignment = VerticalAlignment.Center,
            .Background = MakeBrush(BgHex),
            .ToolTip = Tip,
            .Child = New TextBlock With {
                .Text = Text,
                .FontSize = 10.5,
                .FontWeight = FontWeights.SemiBold,
                .Foreground = MakeBrush(FgHex)
            }
        }
    End Function

    Private Shared Function MakeAccountPill(Kind As LinkAccountKind) As Border
        Select Case Kind
            Case LinkAccountKind.Microsoft
                Return MakeColorPill("正版", "#1F22C55E", "#16A34A", "Microsoft 正版账号")
            Case LinkAccountKind.Offline
                Return MakeColorPill("离线", "#229CA3AF", "#6B7280", "离线账号")
            Case LinkAccountKind.ThirdParty
                Return MakeColorPill("外置", "#1F3B82F6", "#2563EB", "外置登录账号")
            Case Else
                Return MakePill("")
        End Select
    End Function

#End Region

End Class
