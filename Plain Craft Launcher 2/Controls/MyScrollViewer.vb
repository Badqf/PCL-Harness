Public Class MyScrollViewer
    Inherits ScrollViewer

    Public Property DeltaMult As Double = 1

    Private ReadOnly Uuid As Integer = GetUuid()
    Private ReadOnly Property ScrollAniName As String
        Get
            Return "MyScrollViewer " & Uuid
        End Get
    End Property

    Private TargetOffset As Double = 0
    Private CurrentOffset As Double = 0
    Private PrevObservedOffset As Double = 0
    Private IsAnimatingScroll As Boolean = False

    Friend Shared Function ComputeNextScrollTarget(CurrentOffset As Double, CurrentTarget As Double, IsAnimating As Boolean, Delta As Double, MaxOffset As Double) As Double
        If MaxOffset <= 0 Then Return 0
        Dim Base As Double = If(IsAnimating AndAlso (CurrentTarget - CurrentOffset) * Delta >= 0, CurrentTarget, CurrentOffset)
        Return (Base + Delta).Clamp(0.0, MaxOffset)
    End Function

    Friend Shared Function ComputeScrollDurationMs(RemainingDistance As Double) As Integer
        Dim AbsDist As Double = Math.Abs(RemainingDistance)
        If AbsDist < 48 Then Return 150
        Return CInt(Math.Min(320.0, Math.Max(180.0, 175.0 + AbsDist * 0.08)))
    End Function

    ''' <summary>
    ''' 判断异步到达的 ScrollChanged 是否来自外部操作（拖拽滚动条或程序跳转），避免误取消平滑滚动。
    ''' </summary>
    Friend Shared Function ShouldCancelExternalScroll(ObservedOffset As Double, PrevObservedOffset As Double, CurrentOffset As Double, IsDraggingThumb As Boolean, Optional Tolerance As Double = 2.0) As Boolean
        If IsDraggingThumb Then Return True
        Dim MinEnv As Double = Math.Min(PrevObservedOffset, CurrentOffset) - Tolerance
        Dim MaxEnv As Double = Math.Max(PrevObservedOffset, CurrentOffset) + Tolerance
        Return ObservedOffset < MinEnv OrElse ObservedOffset > MaxEnv
    End Function

    Private Sub StopScrollAnimation()
        AniStop(ScrollAniName)
        IsAnimatingScroll = False
    End Sub

    Private Sub MyScrollViewer_PreviewMouseWheel(sender As Object, e As MouseWheelEventArgs) Handles Me.PreviewMouseWheel
        If e.Delta = 0 OrElse ActualHeight = 0 OrElse ScrollableHeight = 0 Then Return
        Dim SourceType = e.Source.GetType
        If Content.TemplatedParent Is Nothing AndAlso (
                (GetType(ComboBox).IsAssignableFrom(SourceType) AndAlso CType(e.Source, ComboBox).IsDropDownOpen) OrElse
                (GetType(TextBox).IsAssignableFrom(SourceType) AndAlso CType(e.Source, TextBox).AcceptsReturn) OrElse
                GetType(ComboBoxItem).IsAssignableFrom(SourceType) OrElse
                (TypeOf e.Source Is Visual AndAlso
                    PresentationSource.FromVisual(e.Source)?.RootVisual?.GetType().FullName = "System.Windows.Controls.Primitives.PopupRoot")) Then
            '如果当前是在对有滚动条的下拉框或文本框执行，则不接管操作
            Return
        End If
        e.Handled = True
        PerformVerticalOffsetDelta(-e.Delta)
    End Sub
    Public Sub PerformVerticalOffsetDelta(Delta As Double)
        Dim MaxOffset As Double = Math.Max(0.0, ScrollableHeight)
        If MaxOffset <= 0 Then
            StopScrollAnimation()
            Return
        End If
        Dim ScaledDelta As Double = Delta * DeltaMult
        Dim BaseOffset As Double = If(IsAnimatingScroll, CurrentOffset, VerticalOffset).Clamp(0.0, MaxOffset)
        If Not IsAnimatingScroll Then PrevObservedOffset = VerticalOffset
        Dim NewTarget As Double = ComputeNextScrollTarget(BaseOffset, TargetOffset, IsAnimatingScroll, ScaledDelta, MaxOffset)
        Dim Remaining As Double = NewTarget - BaseOffset
        If Math.Abs(Remaining) < 0.5 OrElse AniSpeed >= 100 Then
            StopScrollAnimation()
            TargetOffset = NewTarget
            CurrentOffset = NewTarget
            ScrollToVerticalOffset(NewTarget)
            Return
        End If
        TargetOffset = NewTarget
        CurrentOffset = BaseOffset
        IsAnimatingScroll = True
        Dim DurationMs As Integer = ComputeScrollDurationMs(Remaining)
        AniStart({
            AaDouble(
            Sub(AnimDelta As Double)
                CurrentOffset = (CurrentOffset + AnimDelta).Clamp(0.0, Math.Max(0.0, ScrollableHeight))
                ScrollToVerticalOffset(CurrentOffset)
            End Sub, Remaining, DurationMs, 0, New AniEaseOutFluent(AniEasePower.ExtraStrong)),
            AaCode(
            Sub()
                IsAnimatingScroll = False
                Dim FinalTarget As Double = TargetOffset.Clamp(0.0, Math.Max(0.0, ScrollableHeight))
                CurrentOffset = FinalTarget
                ScrollToVerticalOffset(FinalTarget)
            End Sub, , True)
        }, ScrollAniName)
    End Sub
    Private Sub MyScrollViewer_ScrollChanged(sender As Object, e As ScrollChangedEventArgs) Handles Me.ScrollChanged
        Dim Observed As Double = VerticalOffset
        If IsAnimatingScroll Then
            Dim IsDragging As Boolean = (ScrollBar IsNot Nothing AndAlso ScrollBar.Track IsNot Nothing AndAlso ScrollBar.Track.Thumb IsNot Nothing AndAlso ScrollBar.Track.Thumb.IsDragging)
            If ShouldCancelExternalScroll(Observed, PrevObservedOffset, CurrentOffset, IsDragging) Then
                StopScrollAnimation()
                CurrentOffset = Observed
                TargetOffset = Observed
            Else
                Dim MaxOffset As Double = Math.Max(0.0, ScrollableHeight)
                If TargetOffset > MaxOffset Then TargetOffset = MaxOffset
                If CurrentOffset > MaxOffset Then CurrentOffset = MaxOffset
            End If
        Else
            CurrentOffset = Observed
            TargetOffset = Observed
        End If
        PrevObservedOffset = Observed
        If FrmMain IsNot Nothing AndAlso (e.VerticalChange OrElse e.ViewportHeightChange) Then FrmMain.BtnExtraBack.ShowRefresh()
    End Sub
    Private Sub MyScrollViewer_IsVisibleChanged(sender As Object, e As DependencyPropertyChangedEventArgs) Handles Me.IsVisibleChanged
        If Not IsVisible Then StopScrollAnimation()
        If FrmMain IsNot Nothing Then FrmMain.BtnExtraBack.ShowRefresh()
    End Sub
    Private Sub MyScrollViewer_Unloaded() Handles Me.Unloaded
        StopScrollAnimation()
    End Sub

    Public ScrollBar As MyScrollBar
    Private Sub Load() Handles Me.Loaded
        ScrollBar = GetTemplateChild("PART_VerticalScrollBar")
    End Sub

    Private Sub MyScrollViewer_PreviewGotKeyboardFocus(sender As Object, e As KeyboardFocusChangedEventArgs) Handles Me.PreviewGotKeyboardFocus
        If e.NewFocus IsNot Nothing AndAlso TypeOf e.NewFocus Is MySlider Then e.Handled = True '#3854，阻止获得焦点时自动滚动
    End Sub
End Class
