'启动图标（替代 WPF SplashScreen，支持独立线程 DWM VSync 快速淡入与淡出）

Imports System.Runtime.InteropServices
Imports System.Windows.Media.Imaging

Public NotInheritable Class FastSplashScreen

    Private ReadOnly _ResourcePath As String
    Private ReadOnly CloseLock As New Object
    Private CloseEvent As New ManualResetEventSlim(False)
    Private Started As Integer = 0
    Private CloseRequested As Boolean = False
    Private CloseFadeOutMs As Double = 0.0
    Private IsDisposed As Boolean = False

    Public Sub New(ResourcePath As String)
        _ResourcePath = ResourcePath
    End Sub

    Friend Shared Function ComputeFadeInAlpha(Progress As Double) As Byte
        Dim t As Double = Progress.Clamp(0.0, 1.0)
        Dim Eased As Double = 1.0 - Math.Pow(1.0 - t, 3.0)
        Return CByte(Math.Round(255.0 * Eased).Clamp(0.0, 255.0))
    End Function

    Friend Shared Function ComputeFadeOutAlpha(StartAlpha As Byte, Progress As Double) As Byte
        Dim t As Double = Progress.Clamp(0.0, 1.0)
        Dim Eased As Double = 1.0 - Math.Pow(1.0 - t, 2.0)
        Return CByte(Math.Round(CDbl(StartAlpha) * (1.0 - Eased)).Clamp(0.0, 255.0))
    End Function

    Friend Shared Function DecodeIconStream(Stream As IO.Stream, TargetPx As Integer) As (Pixels As Byte(), Width As Integer, Height As Integer)
        Dim Size As Integer = Math.Max(16, TargetPx)
        Dim Decoder As New IconBitmapDecoder(Stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
        Dim Larger = Decoder.Frames.
            Where(Function(f) f.PixelWidth >= Size).
            OrderBy(Function(f) f.PixelWidth).
            ThenByDescending(Function(f) f.Format.BitsPerPixel).
            FirstOrDefault()
        Dim Chosen As BitmapSource = If(Larger, Decoder.Frames.
            OrderByDescending(Function(f) f.PixelWidth).
            ThenByDescending(Function(f) f.Format.BitsPerPixel).
            First())

        Dim Pbgra As BitmapSource
        If Chosen.PixelWidth = Size AndAlso Chosen.PixelHeight = Size Then
            Pbgra = New FormatConvertedBitmap(Chosen, PixelFormats.Pbgra32, Nothing, 0)
        Else
            Dim Visual As New DrawingVisual()
            RenderOptions.SetBitmapScalingMode(Visual, BitmapScalingMode.Fant)
            Using Dc = Visual.RenderOpen()
                Dc.DrawImage(Chosen, New Rect(0, 0, Size, Size))
            End Using
            Dim Rtb As New RenderTargetBitmap(Size, Size, 96.0, 96.0, PixelFormats.Pbgra32)
            Rtb.Render(Visual)
            Pbgra = Rtb
        End If
        If Pbgra.CanFreeze Then Pbgra.Freeze()

        Dim Stride As Integer = Size * 4
        Dim Pixels(Stride * Size - 1) As Byte
        Pbgra.CopyPixels(Pixels, Stride, 0)
        Return (Pixels, Size, Size)
    End Function

    Public Sub Show(Optional FadeInMs As Integer = 140, Optional TopMost As Boolean = True)
        If Interlocked.Exchange(Started, 1) <> 0 Then Return
        Try
            If String.IsNullOrWhiteSpace(_ResourcePath) Then Return
            Dim TargetPx As Integer = Math.Max(64, CInt(Math.Round(128.0 * DPI / 96.0)))
            Dim CleanPath As String = _ResourcePath.Replace("\", "/").TrimStart("/"c)
            Dim Res = Application.GetResourceStream(New Uri("pack://application:,,,/" & CleanPath, UriKind.Absolute))
            If Res Is Nothing Then Return
            Dim RawIconBytes As Byte()
            Using Res.Stream
                Using Ms As New IO.MemoryStream()
                    Res.Stream.CopyTo(Ms)
                    RawIconBytes = Ms.ToArray()
                End Using
            End Using
            Dim EffectiveFadeInMs As Integer = If(AniSpeed >= 100, 0, Math.Max(0, FadeInMs))
            Dim SplashThread As New Thread(
                Sub() RunSplashThread(RawIconBytes, TargetPx, EffectiveFadeInMs, TopMost)) With {
                .Name = "SplashScreen",
                .IsBackground = True,
                .Priority = ThreadPriority.AboveNormal
            }
            SplashThread.Start()
        Catch ex As Exception
            Logger.Warn(ex, "显示启动图标失败")
        End Try
    End Sub

    Public Sub Close(fadeoutDuration As TimeSpan)
        Dim Ms As Double = If(AniSpeed >= 100, 0.0, Math.Max(0.0, fadeoutDuration.TotalMilliseconds))
        SyncLock CloseLock
            CloseFadeOutMs = Ms
            CloseRequested = True
            If Not IsDisposed AndAlso CloseEvent IsNot Nothing Then
                CloseEvent.Set()
            End If
        End SyncLock
    End Sub

    Private Function IsCloseRequested() As Boolean
        SyncLock CloseLock
            Return CloseRequested
        End SyncLock
    End Function

    Private Sub RunSplashThread(RawIconBytes As Byte(), TargetPx As Integer, FadeInMs As Integer, TopMost As Boolean)
        Dim Hwnd As IntPtr = IntPtr.Zero
        Dim ScreenDc As IntPtr = IntPtr.Zero
        Dim MemDc As IntPtr = IntPtr.Zero
        Dim HBitmap As IntPtr = IntPtr.Zero
        Dim OldBmp As IntPtr = IntPtr.Zero
        Dim ClassRegistered As Boolean = False
        Dim ClassName As String = "PCLHarnessSplash_" & Guid.NewGuid().ToString("N")
        Dim HInstance As IntPtr = GetModuleHandleW(Nothing)
        Dim WndProc As WndProcDelegate = AddressOf DefWindowProcW

        Try
            If IsCloseRequested() Then Return

            Dim Decoded As (Pixels As Byte(), Width As Integer, Height As Integer)
            Using Ms As New IO.MemoryStream(RawIconBytes, writable:=False)
                Decoded = DecodeIconStream(Ms, TargetPx)
            End Using
            Dim Pixels As Byte() = Decoded.Pixels
            Dim Width As Integer = Decoded.Width
            Dim Height As Integer = Decoded.Height

            If IsCloseRequested() Then Return

            Dim Wc As New WNDCLASSEXW With {
                .cbSize = Marshal.SizeOf(GetType(WNDCLASSEXW)),
                .lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WndProc),
                .hInstance = HInstance,
                .lpszClassName = ClassName
            }
            If RegisterClassExW(Wc) = 0 Then Return
            ClassRegistered = True

            Dim ScreenW As Integer = GetSystemMetrics(SM_CXSCREEN)
            Dim ScreenH As Integer = GetSystemMetrics(SM_CYSCREEN)
            Dim WinX As Integer = (ScreenW - Width) \ 2
            Dim WinY As Integer = (ScreenH - Height) \ 2
            Dim ExStyle As Integer = WS_EX_LAYERED Or WS_EX_TOOLWINDOW Or WS_EX_TRANSPARENT Or WS_EX_NOACTIVATE Or If(TopMost, WS_EX_TOPMOST, 0)
            Hwnd = CreateWindowExW(ExStyle, ClassName, String.Empty, WS_POPUP, WinX, WinY, Width, Height, IntPtr.Zero, IntPtr.Zero, HInstance, IntPtr.Zero)
            If Hwnd = IntPtr.Zero Then Return

            ScreenDc = GetDC(IntPtr.Zero)
            If ScreenDc = IntPtr.Zero Then Return
            MemDc = CreateCompatibleDC(ScreenDc)
            If MemDc = IntPtr.Zero Then Return

            Dim Bmi As New BITMAPINFO With {
                .bmiHeader = New BITMAPINFOHEADER With {
                    .biSize = Marshal.SizeOf(GetType(BITMAPINFOHEADER)),
                    .biWidth = Width,
                    .biHeight = -Height,
                    .biPlanes = 1,
                    .biBitCount = 32,
                    .biCompression = 0
                }
            }
            Dim PpvBits As IntPtr = IntPtr.Zero
            HBitmap = CreateDIBSection(ScreenDc, Bmi, 0, PpvBits, IntPtr.Zero, 0)
            If HBitmap = IntPtr.Zero OrElse PpvBits = IntPtr.Zero Then Return
            Marshal.Copy(Pixels, 0, PpvBits, Pixels.Length)
            OldBmp = SelectObject(MemDc, HBitmap)

            Dim PtDst As New POINT With {.X = WinX, .Y = WinY}
            Dim PtSrc As New POINT With {.X = 0, .Y = 0}
            Dim WinSize As New SIZE With {.cx = Width, .cy = Height}

            Dim PresentAlpha = Sub(Alpha As Byte)
                                   Dim Blend As New BLENDFUNCTION With {
                                       .BlendOp = AC_SRC_OVER,
                                       .BlendFlags = 0,
                                       .SourceConstantAlpha = Alpha,
                                       .AlphaFormat = AC_SRC_ALPHA
                                   }
                                   UpdateLayeredWindow(Hwnd, ScreenDc, PtDst, WinSize, MemDc, PtSrc, 0, Blend, ULW_ALPHA)
                               End Sub

            Dim CurrentAlpha As Byte = If(FadeInMs <= 0, CByte(255), CByte(0))
            PresentAlpha(CurrentAlpha)
            ShowWindow(Hwnd, SW_SHOWNOACTIVATE)

            '快速淡入（独立线程 + DWM VSync）
            If FadeInMs > 0 Then
                Dim InStartTs As Long = Stopwatch.GetTimestamp()
                Do While Not IsCloseRequested()
                    PumpMessages()
                    WaitNextVSync()
                    Dim ElapsedMs As Double = (Stopwatch.GetTimestamp() - InStartTs) * 1000.0 / Stopwatch.Frequency
                    Dim t As Double = Math.Min(1.0, ElapsedMs / FadeInMs)
                    CurrentAlpha = ComputeFadeInAlpha(t)
                    PresentAlpha(CurrentAlpha)
                    If t >= 1.0 Then Exit Do
                Loop
            End If

            '保持显示直到 Close 被调用
            Do While Not IsCloseRequested()
                PumpMessages()
                CloseEvent.Wait(15)
            Loop

            '平滑淡出（若在淡入中途收到 Close，则从当前透明度无缝衔接）
            Dim FadeOutMs As Double
            SyncLock CloseLock
                FadeOutMs = CloseFadeOutMs
            End SyncLock
            If FadeOutMs > 0.0 AndAlso CurrentAlpha > 0 Then
                Dim StartAlpha As Byte = CurrentAlpha
                Dim OutStartTs As Long = Stopwatch.GetTimestamp()
                Do
                    PumpMessages()
                    WaitNextVSync()
                    Dim ElapsedMs As Double = (Stopwatch.GetTimestamp() - OutStartTs) * 1000.0 / Stopwatch.Frequency
                    Dim t As Double = Math.Min(1.0, ElapsedMs / FadeOutMs)
                    CurrentAlpha = ComputeFadeOutAlpha(StartAlpha, t)
                    PresentAlpha(CurrentAlpha)
                    If t >= 1.0 Then Exit Do
                Loop
            End If
        Catch ex As Exception
            Logger.Warn(ex, "启动图标渲染线程异常")
        Finally
            If Hwnd <> IntPtr.Zero Then DestroyWindow(Hwnd)
            If ClassRegistered Then UnregisterClassW(ClassName, HInstance)
            If OldBmp <> IntPtr.Zero AndAlso MemDc <> IntPtr.Zero Then SelectObject(MemDc, OldBmp)
            If HBitmap <> IntPtr.Zero Then DeleteObject(HBitmap)
            If MemDc <> IntPtr.Zero Then DeleteDC(MemDc)
            If ScreenDc <> IntPtr.Zero Then ReleaseDC(IntPtr.Zero, ScreenDc)
            GC.KeepAlive(WndProc)
            SyncLock CloseLock
                IsDisposed = True
                If CloseEvent IsNot Nothing Then
                    CloseEvent.Dispose()
                    CloseEvent = Nothing
                End If
            End SyncLock
        End Try
    End Sub

    Private Shared Sub PumpMessages()
        Dim Msg As MSG
        While PeekMessageW(Msg, IntPtr.Zero, 0, 0, PM_REMOVE)
            TranslateMessage(Msg)
            DispatchMessageW(Msg)
        End While
    End Sub

    Private Shared Sub WaitNextVSync()
        Try
            If DwmFlush() <> 0 Then Thread.Sleep(8)
        Catch
            Thread.Sleep(8)
        End Try
    End Sub

#Region "Win32 Interop"

    Private Const WS_POPUP As Integer = &H80000000
    Private Const WS_EX_TOPMOST As Integer = &H8
    Private Const WS_EX_TRANSPARENT As Integer = &H20
    Private Const WS_EX_TOOLWINDOW As Integer = &H80
    Private Const WS_EX_LAYERED As Integer = &H80000
    Private Const WS_EX_NOACTIVATE As Integer = &H8000000
    Private Const SW_SHOWNOACTIVATE As Integer = 4
    Private Const SM_CXSCREEN As Integer = 0
    Private Const SM_CYSCREEN As Integer = 1
    Private Const AC_SRC_OVER As Byte = 0
    Private Const AC_SRC_ALPHA As Byte = 1
    Private Const ULW_ALPHA As Integer = 2
    Private Const PM_REMOVE As UInteger = 1

    Private Delegate Function WndProcDelegate(hWnd As IntPtr, msg As UInteger, wParam As IntPtr, lParam As IntPtr) As IntPtr

    <StructLayout(LayoutKind.Sequential, CharSet:=CharSet.Unicode)>
    Private Structure WNDCLASSEXW
        Public cbSize As Integer
        Public style As UInteger
        Public lpfnWndProc As IntPtr
        Public cbClsExtra As Integer
        Public cbWndExtra As Integer
        Public hInstance As IntPtr
        Public hIcon As IntPtr
        Public hCursor As IntPtr
        Public hbrBackground As IntPtr
        Public lpszMenuName As String
        Public lpszClassName As String
        Public hIconSm As IntPtr
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Private Structure POINT
        Public X As Integer
        Public Y As Integer
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Private Structure SIZE
        Public cx As Integer
        Public cy As Integer
    End Structure

    <StructLayout(LayoutKind.Sequential, Pack:=1)>
    Private Structure BLENDFUNCTION
        Public BlendOp As Byte
        Public BlendFlags As Byte
        Public SourceConstantAlpha As Byte
        Public AlphaFormat As Byte
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Private Structure BITMAPINFOHEADER
        Public biSize As Integer
        Public biWidth As Integer
        Public biHeight As Integer
        Public biPlanes As Short
        Public biBitCount As Short
        Public biCompression As Integer
        Public biSizeImage As Integer
        Public biXPelsPerMeter As Integer
        Public biYPelsPerMeter As Integer
        Public biClrUsed As Integer
        Public biClrImportant As Integer
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Private Structure BITMAPINFO
        Public bmiHeader As BITMAPINFOHEADER
        Public bmiColors As UInteger
    End Structure

    <StructLayout(LayoutKind.Sequential)>
    Private Structure MSG
        Public hwnd As IntPtr
        Public message As UInteger
        Public wParam As IntPtr
        Public lParam As IntPtr
        Public time As UInteger
        Public pt As POINT
    End Structure

    <DllImport("kernel32.dll", CharSet:=CharSet.Unicode)>
    Private Shared Function GetModuleHandleW(lpModuleName As String) As IntPtr
    End Function

    <DllImport("user32.dll", CharSet:=CharSet.Unicode)>
    Private Shared Function RegisterClassExW(ByRef lpwcx As WNDCLASSEXW) As UShort
    End Function

    <DllImport("user32.dll", CharSet:=CharSet.Unicode)>
    Private Shared Function UnregisterClassW(lpClassName As String, hInstance As IntPtr) As Boolean
    End Function

    <DllImport("user32.dll", CharSet:=CharSet.Unicode)>
    Private Shared Function CreateWindowExW(dwExStyle As Integer, lpClassName As String, lpWindowName As String, dwStyle As Integer, x As Integer, y As Integer, nWidth As Integer, nHeight As Integer, hWndParent As IntPtr, hMenu As IntPtr, hInstance As IntPtr, lpParam As IntPtr) As IntPtr
    End Function

    <DllImport("user32.dll")>
    Private Shared Function DefWindowProcW(hWnd As IntPtr, msg As UInteger, wParam As IntPtr, lParam As IntPtr) As IntPtr
    End Function

    <DllImport("user32.dll")>
    Private Shared Function DestroyWindow(hWnd As IntPtr) As Boolean
    End Function

    <DllImport("user32.dll")>
    Private Shared Function ShowWindow(hWnd As IntPtr, nCmdShow As Integer) As Boolean
    End Function

    <DllImport("user32.dll")>
    Private Shared Function GetSystemMetrics(nIndex As Integer) As Integer
    End Function

    <DllImport("user32.dll")>
    Private Shared Function GetDC(hWnd As IntPtr) As IntPtr
    End Function

    <DllImport("user32.dll")>
    Private Shared Function ReleaseDC(hWnd As IntPtr, hDC As IntPtr) As Integer
    End Function

    <DllImport("user32.dll")>
    Private Shared Function UpdateLayeredWindow(hWnd As IntPtr, hdcDst As IntPtr, ByRef pptDst As POINT, ByRef psize As SIZE, hdcSrc As IntPtr, ByRef pptSrc As POINT, crKey As Integer, ByRef pblend As BLENDFUNCTION, dwFlags As Integer) As Boolean
    End Function

    <DllImport("user32.dll")>
    Private Shared Function PeekMessageW(ByRef lpMsg As MSG, hWnd As IntPtr, wMsgFilterMin As UInteger, wMsgFilterMax As UInteger, wRemoveMsg As UInteger) As Boolean
    End Function

    <DllImport("user32.dll")>
    Private Shared Function TranslateMessage(ByRef lpMsg As MSG) As Boolean
    End Function

    <DllImport("user32.dll")>
    Private Shared Function DispatchMessageW(ByRef lpMsg As MSG) As IntPtr
    End Function

    <DllImport("gdi32.dll")>
    Private Shared Function CreateCompatibleDC(hdc As IntPtr) As IntPtr
    End Function

    <DllImport("gdi32.dll")>
    Private Shared Function DeleteDC(hdc As IntPtr) As Boolean
    End Function

    <DllImport("gdi32.dll")>
    Private Shared Function CreateDIBSection(hdc As IntPtr, ByRef pbmi As BITMAPINFO, iUsage As UInteger, ByRef ppvBits As IntPtr, hSection As IntPtr, dwOffset As UInteger) As IntPtr
    End Function

    <DllImport("gdi32.dll")>
    Private Shared Function SelectObject(hdc As IntPtr, hgdiobj As IntPtr) As IntPtr
    End Function

    <DllImport("gdi32.dll")>
    Private Shared Function DeleteObject(hObject As IntPtr) As Boolean
    End Function

    <DllImport("dwmapi.dll")>
    Private Shared Function DwmFlush() As Integer
    End Function

#End Region

End Class
