''' <summary>
''' 插件页左侧栏：插件管理 / 插件设置 / 控制台。
''' 结构与 PageSetupLeft 完全一致，直接挂在主窗口的 PanMainLeft 上。
''' </summary>
Public Class PagePluginLeft

    Public Property PageID As Integer = 0

    ''' <summary>
    ''' 勾选事件切换右侧分区。
    ''' </summary>
    Private Sub PageCheck(sender As MyListItem, e As EventArgs) Handles ItemManage.Check, ItemExtend.Check, ItemDev.Check
        '尚未初始化控件属性时 sender.Tag 为 Nothing，直接跳过
        If sender.Tag Is Nothing Then Return
        PageID = CInt(Val(sender.Tag.ToString()))
        If FrmPlugin IsNot Nothing Then FrmPlugin.SwitchSection(PageID)
    End Sub

    ''' <summary>
    ''' 由右侧页面反向同步左栏选中项（例如从插件列表点「扩展点」跳转）。
    ''' </summary>
    Public Sub SyncSection(Index As Integer)
        PageID = Index
        SetItemChecked(Index, False)
    End Sub

    Public Sub ResetCheck()
        SetItemChecked(PageID, True)
    End Sub

    ''' <summary>按 Tag 找左侧项：去掉「开发说明」后分区号不再等于 Children 下标。</summary>
    Private Sub SetItemChecked(Index As Integer, FireEvent As Boolean)
        For Each Child As Object In PanItem.Children
            Dim Item = TryCast(Child, MyListItem)
            If Item IsNot Nothing AndAlso Val(Item.Tag) = Index Then
                Item.SetChecked(True, FireEvent, False)
                Return
            End If
        Next
    End Sub

End Class
