Imports System.IO

Public Class PageSetupLink

    Private Sub PageSetupLink_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded
        PanBack.ScrollToHome()
        RefreshCoreVersionLabel()
        RefreshNodeSummaryIdle()

        Static IsInit As Boolean = False
        If IsInit Then Return
        IsInit = True

        AniControlEnabled += 1
        Reload()
        AniControlEnabled -= 1
    End Sub

    Public Sub Reload()
        SettingService.RefreshSettings(Me)
        RefreshCoreVersionLabel()
        RefreshNodeSummaryIdle()
    End Sub

    Public Sub Reset()
        Try
            SettingService.ResetSettings(Me)
            Logger.Info("已初始化联机页设置")
            Hint("已重置联机设置", HintType.Green, False)
        Catch ex As Exception
            Logger.Error(ex, "初始化联机页设置失败", LogBehavior.Alert)
        End Try
        Reload()
    End Sub

    Private Sub RefreshCoreVersionLabel()
        Dim Ver As Integer = Settings.Get(Of Integer)("LinkEasyTierVersion")
        Dim Ready As Boolean = LinkEngine.HasRequiredBinaries(LinkEngine.GetEasyTierDir(), False)
        If Ver > 0 AndAlso Ready Then
            LabCoreVersion.Text = $"EasyTier：v{Ver}"
        ElseIf Ready Then
            LabCoreVersion.Text = "EasyTier：已就绪（本地）"
        Else
            LabCoreVersion.Text = "EasyTier：未下载"
        End If
    End Sub

    Private Sub RefreshNodeSummaryIdle()
        Dim Mode = CType(Settings.Get(Of Integer)("LinkConnectionMode"), LinkConnectionMode)
        Dim CustomCount = LinkNodeRegistry.ParseCustomPeers(Settings.Get(Of String)("LinkCustomPeer")).Count
        Dim IndexUrl = Settings.Get(Of String)("LinkNodeIndexUrl").Trim()
        If Mode = LinkConnectionMode.DirectOnly Then
            SetNodeStatus("#3B82F6", "纯直连 · 跳过跳板")
        ElseIf CustomCount > 0 Then
            SetNodeStatus("#22C55E", $"自定义节点：{CustomCount} 个")
        ElseIf IndexUrl.Length > 0 Then
            SetNodeStatus("#F59E0B", "自定义清单已配置")
        ElseIf Mode = LinkConnectionMode.ForceRelay Then
            SetNodeStatus("#22C55E", "官方默认节点（杭州）· 中继测试")
        Else
            SetNodeStatus("#22C55E", "官方默认节点（杭州）· 就绪")
        End If
    End Sub

    Private Sub SetNodeStatus(ColorHex As String, Text As String)
        DotNodeStatus.Fill = New SolidColorBrush(CType(ColorConverter.ConvertFromString(ColorHex), Color))
        LabNodeSummary.Text = Text
    End Sub

    Private Sub BtnTestCustom_Click() Handles BtnTestCustom.Click
        ProbeNodesAsync(LinkConnectionMode.CustomNodeOnly, BtnTestCustom)
    End Sub

    Private Sub BtnRefreshIndex_Click() Handles BtnRefreshIndex.Click
        ProbeNodesAsync(LinkConnectionMode.Auto, BtnRefreshIndex)
    End Sub

    Private Sub ProbeNodesAsync(Mode As LinkConnectionMode, TriggerBtn As MyButton)
        If Not TriggerBtn.IsEnabled Then Return
        TriggerBtn.IsEnabled = False
        SetNodeStatus("#F59E0B", "测速中……")
        Dim CustomRaw As String = TextCustomPeer.Text
        Dim IndexUrl As String = TextNodeIndex.Text
        Settings.Set("LinkCustomPeer", CustomRaw)
        Settings.Set("LinkNodeIndexUrl", IndexUrl)
        RunInNewThread(
            Sub()
                Dim Res = LinkNodeRegistry.ResolveNodes(Mode, CustomRaw, IndexUrl, True, 1800)
                RunInUi(
                    Sub()
                        TriggerBtn.IsEnabled = True
                        Dim Alive = Res.Nodes.Where(Function(n) n.LatencyMs >= 0).ToList()
                        If Res.Nodes.Count = 0 Then
                            SetNodeStatus("#9CA3AF", $"{Res.SourceLabel} · 无节点")
                        ElseIf Alive.Count > 0 Then
                            SetNodeStatus("#22C55E", $"{Alive.Count}/{Res.Nodes.Count} 可用 · 最低 {Alive(0).LatencyMs} ms")
                        Else
                            SetNodeStatus("#EF4444", $"0/{Res.Nodes.Count} 可用")
                        End If
                    End Sub)
            End Sub, "Link Node Probe")
    End Sub

    Private Sub BtnOpenCoreDir_Click() Handles BtnOpenCoreDir.Click
        Dim Dir As String = LinkEngine.GetEasyTierDir()
        Try
            Directory.CreateDirectory(Dir)
            OpenExplorer(Dir)
        Catch ex As Exception
            Logger.Warn(ex, "打开内核目录失败")
            Hint("无法打开内核目录", HintType.Red)
        End Try
    End Sub

    Private Sub BtnResetCore_Click() Handles BtnResetCore.Click
        If MyMsgBox("将清除本地版本标记并在下次联机时重新下载内核，是否继续？", "重新下载内核", "继续", "取消") <> 1 Then Return
        Settings.Set("LinkEasyTierVersion", -1)
        RefreshCoreVersionLabel()
        Hint("已标记为待重新下载", HintType.Green)
    End Sub

End Class
