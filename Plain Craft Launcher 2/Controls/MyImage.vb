Public Class MyImage
    Inherits Image

#Region "全局网络图标引擎（连接池 / 并发限流 / 去重 / 对冲竞速 / 内存 LRU）"

    Private Const ImageMaxConcurrency As Integer = 12
    Private Const ImageHedgeDelayMs As Integer = 400
    Private Const ImageRequestTimeoutMs As Integer = 6000
    Private Const ImagePreferTtlMs As Long = 5 * 60 * 1000
    Private Const MemoryCacheMaxEntries As Integer = 256
    Private Const MemoryCacheMaxItemBytes As Long = 256L * 256L * 4L '仅缓存小图标（<= 256x256），避免大图撑爆内存

    Private Shared ReadOnly ImageHttpClient As New HttpClient(New HttpClientHandler With {
        .AutomaticDecompression = DecompressionMethods.Deflate Or DecompressionMethods.GZip,
        .AllowAutoRedirect = True
    }) With {.Timeout = Timeout.InfiniteTimeSpan}
    Private Shared ReadOnly ImageConcurrencyGate As New SemaphoreSlim(ImageMaxConcurrency, ImageMaxConcurrency)
    Private Shared ReadOnly InFlightRequests As New ConcurrentDictionary(Of String, Threading.Tasks.Task(Of ImageSource))
    Private Shared ReadOnly MemoryCacheLock As New Object
    Private Shared ReadOnly MemoryCacheDict As New Dictionary(Of String, LinkedListNode(Of KeyValuePair(Of String, ImageSource)))
    Private Shared ReadOnly MemoryCacheOrder As New LinkedList(Of KeyValuePair(Of String, ImageSource))

    Private Shared ReadOnly ImagePreferLock As New Object
    Private Shared ImagePreferFallback As Boolean = False
    Private Shared ImagePreferExpireTick As Long = 0

    ''' <summary>
    ''' 清空运行时内存缓存、进行中去重表与通道偏好（供测试使用）。
    ''' </summary>
    Public Shared Sub ClearRuntimeState()
        SyncLock MemoryCacheLock
            MemoryCacheDict.Clear()
            MemoryCacheOrder.Clear()
        End SyncLock
        InFlightRequests.Clear()
        SyncLock ImagePreferLock
            ImagePreferFallback = False
            ImagePreferExpireTick = 0
        End SyncLock
    End Sub

    Private Shared Function TryGetMemoryCache(Key As String) As ImageSource
        If String.IsNullOrEmpty(Key) Then Return Nothing
        SyncLock MemoryCacheLock
            Dim Node As LinkedListNode(Of KeyValuePair(Of String, ImageSource)) = Nothing
            If Not MemoryCacheDict.TryGetValue(Key, Node) Then Return Nothing
            If MemoryCacheOrder.First IsNot Node Then
                MemoryCacheOrder.Remove(Node)
                MemoryCacheOrder.AddFirst(Node)
            End If
            Return Node.Value.Value
        End SyncLock
    End Function

    Private Shared Sub SetMemoryCache(Key As String, Img As ImageSource)
        If String.IsNullOrEmpty(Key) OrElse Img Is Nothing Then Return
        Dim Bmp = TryCast(Img, BitmapSource)
        If Bmp IsNot Nothing Then
            Dim EstimatedBytes As Long = CLng(Bmp.PixelWidth) * CLng(Bmp.PixelHeight) * 4L
            If EstimatedBytes <= 0 OrElse EstimatedBytes > MemoryCacheMaxItemBytes Then Return
        End If
        If Not Img.IsFrozen AndAlso Img.CanFreeze Then Img.Freeze()
        SyncLock MemoryCacheLock
            Dim Existing As LinkedListNode(Of KeyValuePair(Of String, ImageSource)) = Nothing
            If MemoryCacheDict.TryGetValue(Key, Existing) Then
                MemoryCacheOrder.Remove(Existing)
                MemoryCacheDict.Remove(Key)
            End If
            Dim NewNode As New LinkedListNode(Of KeyValuePair(Of String, ImageSource))(New KeyValuePair(Of String, ImageSource)(Key, Img))
            MemoryCacheOrder.AddFirst(NewNode)
            MemoryCacheDict(Key) = NewNode
            While MemoryCacheOrder.Count > MemoryCacheMaxEntries
                Dim LastNode = MemoryCacheOrder.Last
                MemoryCacheOrder.RemoveLast()
                MemoryCacheDict.Remove(LastNode.Value.Key)
            End While
        End SyncLock
    End Sub

    Private Shared Function GetImageDiskPath(CanonicalUrl As String, EnableCache As Boolean) As String
        Return $"{PathTemp}MyImage\{CanonicalUrl.GetStableHashCode()}.png{If(EnableCache, "", GetUuid())}"
    End Function

    Private Shared Function DecodeFileToFrozenImage(FilePath As String) As ImageSource
        Dim Img As ImageSource = New MyBitmap(FilePath)
        If Img IsNot Nothing AndAlso Not Img.IsFrozen AndAlso Img.CanFreeze Then Img.Freeze()
        Return Img
    End Function

    Private Shared Sub AtomicWriteCacheFile(TempWritePath As String, TargetPath As String)
        Dim TargetDir As String = Path.GetDirectoryName(TargetPath)
        If Not String.IsNullOrEmpty(TargetDir) Then Directory.CreateDirectory(TargetDir)
        If File.Exists(TargetPath) Then
            Try
                File.Replace(TempWritePath, TargetPath, Nothing, True)
                Return
            Catch
                Try
                    File.Delete(TargetPath)
                Catch
                End Try
            End Try
        End If
        File.Move(TempWritePath, TargetPath)
    End Sub

    Private Shared Async Function DownloadAndDecodeImageAsync(Url As String, CancelToken As CancellationToken) As Threading.Tasks.Task(Of (Image As ImageSource, Bytes As Byte()))
        Await ImageConcurrencyGate.WaitAsync(CancelToken).ConfigureAwait(False)
        Dim TempFile As String = Nothing
        Try
            Using PerReqCts = CancellationTokenSource.CreateLinkedTokenSource(CancelToken)
                PerReqCts.CancelAfter(ImageRequestTimeoutMs)
                Using Req As New HttpRequestMessage(HttpMethod.Get, SecretCdnSign(Url))
                    SecretHeadersSign(Url, Req, SimulateBrowserHeaders:=True)
                    Using Resp = Await ImageHttpClient.SendAsync(Req, HttpCompletionOption.ResponseContentRead, PerReqCts.Token).ConfigureAwait(False)
                        If Not Resp.IsSuccessStatusCode Then
                            Throw New HttpRequestCodeException($"图片请求返回错误码 {CInt(Resp.StatusCode)}：{Url}", Resp.StatusCode, "")
                        End If
                        Dim Bytes As Byte() = Await Resp.Content.ReadAsByteArrayAsync().ConfigureAwait(False)
                        If Bytes Is Nothing OrElse Bytes.Length = 0 Then
                            Throw New InvalidDataException($"图片响应为空：{Url}")
                        End If
                        Dim TempDir As String = PathTemp & "MyImage\"
                        Directory.CreateDirectory(TempDir)
                        TempFile = TempDir & "dl-" & GetUuid() & "-" & Guid.NewGuid().ToString("N") & ".tmp"
                        File.WriteAllBytes(TempFile, Bytes)
                        '必须先成功解码（PNG/JPG/WebP 等），避免把 HTML 错误页当成胜出结果
                        Dim Decoded As ImageSource = DecodeFileToFrozenImage(TempFile)
                        If Decoded Is Nothing Then Throw New InvalidDataException($"图片解码为空：{Url}")
                        Return (Decoded, Bytes)
                    End Using
                End Using
            End Using
        Finally
            ImageConcurrencyGate.Release()
            If TempFile IsNot Nothing Then
                Try
                    If File.Exists(TempFile) Then File.Delete(TempFile)
                Catch
                End Try
            End If
        End Try
    End Function

    Private Shared Function ShouldPreferImageFallback(PrimaryUrl As String) As Boolean
        If Not ModImageNeedProxy(PrimaryUrl) Then Return False
        SyncLock ImagePreferLock
            If GetTimeMs() < ImagePreferExpireTick Then Return ImagePreferFallback
            Return False
        End SyncLock
    End Function

    Private Shared Sub RecordImageChannelWinner(PrimaryUrl As String, WinnerIsFallback As Boolean)
        If Not ModImageNeedProxy(PrimaryUrl) Then Return
        SyncLock ImagePreferLock
            ImagePreferFallback = WinnerIsFallback
            ImagePreferExpireTick = GetTimeMs() + ImagePreferTtlMs
        End SyncLock
    End Sub

    Private Shared Async Function FetchNetworkImageCoreAsync(PrimaryUrl As String, FallbackUrl As String, EnableCache As Boolean) As Threading.Tasks.Task(Of ImageSource)
        Dim HasHttpFallback As Boolean = Not String.IsNullOrEmpty(FallbackUrl) AndAlso FallbackUrl.StartsWithF("http") AndAlso PrimaryUrl <> FallbackUrl
        Dim WinnerIsFallback As Boolean = False
        Dim ResultData As (Image As ImageSource, Bytes As Byte()) = Nothing

        If Not HasHttpFallback Then
            ResultData = Await DownloadAndDecodeImageAsync(PrimaryUrl, CancellationToken.None).ConfigureAwait(False)
        Else
            Dim PreferFallback As Boolean = ShouldPreferImageFallback(PrimaryUrl)
            Dim FirstUrl As String = If(PreferFallback, FallbackUrl, PrimaryUrl)
            Dim SecondUrl As String = If(PreferFallback, PrimaryUrl, FallbackUrl)

            Using RaceCts As New CancellationTokenSource()
                Dim FirstTask = DownloadAndDecodeImageAsync(FirstUrl, RaceCts.Token)
                Dim HedgeDelayTask = Threading.Tasks.Task.Delay(ImageHedgeDelayMs, RaceCts.Token)
                Dim FirstWait = Await Threading.Tasks.Task.WhenAny(FirstTask, HedgeDelayTask).ConfigureAwait(False)

                If FirstWait Is FirstTask AndAlso FirstTask.Status = Threading.Tasks.TaskStatus.RanToCompletion Then
                    ResultData = FirstTask.Result
                    WinnerIsFallback = PreferFallback
                    RaceCts.Cancel()
                Else
                    Dim SecondTask = DownloadAndDecodeImageAsync(SecondUrl, RaceCts.Token)
                    Dim Pending As New List(Of Threading.Tasks.Task(Of (Image As ImageSource, Bytes As Byte()))) From {FirstTask, SecondTask}
                    Dim LastEx As Exception = Nothing
                    Dim GotWinner As Boolean = False
                    While Pending.Count > 0 AndAlso Not GotWinner
                        Dim Finished = Await Threading.Tasks.Task.WhenAny(Pending).ConfigureAwait(False)
                        Pending.Remove(Finished)
                        If Finished.Status = Threading.Tasks.TaskStatus.RanToCompletion Then
                            ResultData = Finished.Result
                            Dim WonSecond As Boolean = (Finished Is SecondTask)
                            WinnerIsFallback = If(WonSecond, Not PreferFallback, PreferFallback)
                            GotWinner = True
                            RaceCts.Cancel()
                        ElseIf Finished.Exception IsNot Nothing Then
                            LastEx = Finished.Exception.GetBaseException()
                        End If
                    End While
                    If Not GotWinner Then
                        If LastEx IsNot Nothing Then Throw LastEx
                        Throw New WebException($"下载图片失败（{PrimaryUrl}，备用：{FallbackUrl}）")
                    End If
                End If
            End Using
            RecordImageChannelWinner(PrimaryUrl, WinnerIsFallback)
        End If

        If EnableCache AndAlso ResultData.Bytes IsNot Nothing AndAlso ResultData.Bytes.Length > 0 Then
            Try
                Dim TargetPath As String = GetImageDiskPath(PrimaryUrl, True)
                Dim TempDir As String = PathTemp & "MyImage\"
                Directory.CreateDirectory(TempDir)
                Dim TempWrite As String = TempDir & "wr-" & GetUuid() & "-" & Guid.NewGuid().ToString("N") & ".tmp"
                File.WriteAllBytes(TempWrite, ResultData.Bytes)
                AtomicWriteCacheFile(TempWrite, TargetPath)
            Catch ex As Exception
                Logger.Warn(ex, $"保存图片缓存失败（{PrimaryUrl}）")
            End Try
        End If
        If EnableCache Then SetMemoryCache(PrimaryUrl, ResultData.Image)
        Return ResultData.Image
    End Function

    Friend Shared Function FetchNetworkImageAsync(PrimaryUrl As String, Optional FallbackUrl As String = Nothing, Optional EnableCache As Boolean = True) As Threading.Tasks.Task(Of ImageSource)
        If Not EnableCache Then Return FetchNetworkImageCoreAsync(PrimaryUrl, FallbackUrl, False)
        Dim Cached = TryGetMemoryCache(PrimaryUrl)
        If Cached IsNot Nothing Then Return Threading.Tasks.Task.FromResult(Cached)
        Return InFlightRequests.GetOrAdd(PrimaryUrl,
            Function(Key)
                Dim FetchTask = FetchNetworkImageCoreAsync(PrimaryUrl, FallbackUrl, True)
                FetchTask.ContinueWith(Sub(t)
                                           Dim Removed As Threading.Tasks.Task(Of ImageSource) = Nothing
                                           InFlightRequests.TryRemove(Key, Removed)
                                       End Sub, Threading.Tasks.TaskScheduler.Default)
                Return FetchTask
            End Function)
    End Function

    ''' <summary>
    ''' 在后台预取网络图标到本地缓存与内存 LRU（重复调用会自动去重）。
    ''' </summary>
    Public Shared Sub Prefetch(PrimaryUrl As String, Optional FallbackUrl As String = Nothing)
        If String.IsNullOrEmpty(PrimaryUrl) OrElse Not PrimaryUrl.StartsWithF("http") Then Return
        If TryGetMemoryCache(PrimaryUrl) IsNot Nothing Then Return
        If InFlightRequests.ContainsKey(PrimaryUrl) Then Return
        Threading.Tasks.Task.Run(
            Async Function()
                Try
                    Dim TempPath As String = GetImageDiskPath(PrimaryUrl, True)
                    Dim TempFile = FileUtils.GetInfo(TempPath)
                    If TempFile.Exists AndAlso (Date.Now - TempFile.LastWriteTime) < New TimeSpan(7, 0, 0, 0) Then
                        Dim DiskImg = DecodeFileToFrozenImage(TempPath)
                        If DiskImg IsNot Nothing Then
                            SetMemoryCache(PrimaryUrl, DiskImg)
                            Return
                        End If
                    End If
                    Await FetchNetworkImageAsync(PrimaryUrl, FallbackUrl, True).ConfigureAwait(False)
                Catch ex As Exception
                    Logger.Trace($"预取图片跳过（{PrimaryUrl}）：{ex.Message}")
                End Try
            End Function)
    End Sub

#End Region

#Region "公开属性"

    ''' <summary>
    ''' 网络图片的缓存有效期。
    ''' 在这个时间后，才会重新尝试下载图片。
    ''' </summary>
    Public FileCacheExpiredTime As New TimeSpan(7, 0, 0, 0) '7 天

    ''' <summary>
    ''' 是否允许将网络图片存储到本地用作缓存。
    ''' </summary>
    Public Property EnableCache As Boolean
        Get
            Return GetValue(EnableCacheProperty)
        End Get
        Set(value As Boolean)
            SetValue(EnableCacheProperty, value)
        End Set
    End Property
    Public Shared Shadows ReadOnly EnableCacheProperty As DependencyProperty = DependencyProperty.Register(
        "EnableCache", GetType(Boolean), GetType(MyImage), New PropertyMetadata(True))

    ''' <summary>
    ''' 与 Image 的 Source 类似。
    ''' 若输入以 http 开头的字符串，则会尝试下载图片然后显示；若 EnableCache 设为 True，图片还会保存为本地缓存。
    ''' 支持 WebP 格式的图片。
    ''' </summary>
    Public Shadows Property Source As String '覆写 Image 的 Source 属性
        Get
            Return _Source
        End Get
        Set(value As String)
            If value = "" Then value = Nothing
            If _Source = value Then Return
            _Source = value
            If Not IsInitialized Then Return '属性读取顺序修正：在完成 XAML 属性读取后再触发图片加载（#4868）
            Load()
        End Set
    End Property
    Private _Source As String = ""
    Public Shared Shadows ReadOnly SourceProperty As DependencyProperty = DependencyProperty.Register(
        "Source", GetType(String), GetType(MyImage), New PropertyMetadata(New PropertyChangedCallback(
    Sub(sender, e) If sender IsNot Nothing Then CType(sender, MyImage).Source = e.NewValue.ToString())))

    ''' <summary>
    ''' 若 Source 是一个网络图片，该地址将作为第二图片源。
    ''' </summary>
    Public Property FallbackSource As String
        Get
            Return _FallbackSource
        End Get
        Set(value As String)
            _FallbackSource = value
        End Set
    End Property
    Private _FallbackSource As String = Nothing
    Private _LocalFallbackSource As String = "pack://application:,,,/images/Icons/NoIcon.png"

    ''' <summary>
    ''' 正在下载网络图片时显示的本地图片。
    ''' </summary>
    Public Property LoadingSource As String
        Get
            Return _LoadingSource
        End Get
        Set(value As String)
            _LoadingSource = value
        End Set
    End Property
    Private _LoadingSource As String = "pack://application:,,,/images/Icons/NoIcon.png"

    ''' <summary>
    ''' 原子设置网络图片主源、备用源与本地兜底图后触发一次加载，避免先设 Source 后设 FallbackSource 产生的竞态。
    ''' </summary>
    Public Sub SetNetworkSource(PrimaryUrl As String, Optional FallbackUrl As String = Nothing, Optional LocalFallback As String = "pack://application:,,,/images/Icons/NoIcon.png")
        If PrimaryUrl = "" Then PrimaryUrl = Nothing
        If FallbackUrl = "" Then FallbackUrl = Nothing
        _FallbackSource = FallbackUrl
        _LocalFallbackSource = LocalFallback
        If _Source = PrimaryUrl Then Return
        _Source = PrimaryUrl
        If Not IsInitialized Then Return
        Load()
    End Sub

#End Region

    ''' <summary>
    ''' 实际被呈现的图片地址。
    ''' </summary>
    Public Property ActualSource As String
        Get
            Return _ActualSource
        End Get
        Set(value As String)
            If value = "" Then value = Nothing
            If _ActualSource = value Then Return
            _ActualSource = value
            Try
                Dim Bitmap As ImageSource = If(value Is Nothing, Nothing, New MyBitmap(value)) '在这里先触发可能的文件读取，尽量避免在 UI 线程中读取文件
                RunInUi(Sub() MyBase.Source = Bitmap)
            Catch ex As Exception
                Logger.Warn(ex, $"加载图片失败（{value}）")
                Try
                    If value IsNot Nothing AndAlso value.StartsWithF(PathTemp, True) Then FileUtils.Delete(value)
                Catch
                End Try
            End Try
        End Set
    End Property
    Private _ActualSource As String = Nothing

    Private ReadOnly Uuid As Integer = GetUuid()
    Private FadeTargetOpacity As Double = 1.0
    Private IsFadeActive As Boolean = False
    Public Property FadeInOnAsyncLoad As Boolean = True

    Private Sub CancelFadeRestoreOpacity()
        AniStop("MyImage Fade " & Uuid)
        If IsFadeActive Then
            IsFadeActive = False
            Me.Opacity = FadeTargetOpacity
        End If
    End Sub

    Private Sub MyImage_Unloaded() Handles Me.Unloaded
        CancelFadeRestoreOpacity()
    End Sub

    Private Sub AssignImageIfCurrent(ExpectedSource As String, Img As ImageSource, ActualLabel As String, Optional AllowFade As Boolean = True)
        RunInUi(
            Sub()
                If _Source <> ExpectedSource Then Return
                Dim WasPlaceholder As Boolean = (_ActualSource = LoadingSource)
                _ActualSource = ActualLabel
                MyBase.Source = Img
                If AllowFade AndAlso FadeInOnAsyncLoad AndAlso WasPlaceholder AndAlso IsLoaded AndAlso IsVisible AndAlso AniControlEnabled = 0 AndAlso AniSpeed < 100 Then
                    If Not IsFadeActive Then FadeTargetOpacity = Me.Opacity
                    AniStop("MyImage Fade " & Uuid)
                    IsFadeActive = True
                    Me.Opacity = Math.Min(FadeTargetOpacity, 0.15)
                    AniStart({
                        AaOpacity(Me, FadeTargetOpacity - Me.Opacity, 140, 0, New AniEaseOutFluent(AniEasePower.Weak)),
                        AaCode(Sub()
                                   Me.Opacity = FadeTargetOpacity
                                   IsFadeActive = False
                               End Sub, , True)
                    }, "MyImage Fade " & Uuid)
                Else
                    CancelFadeRestoreOpacity()
                End If
            End Sub)
    End Sub

    Private Sub Load() _
        Handles Me.Initialized '属性读取顺序修正：在完成 XAML 属性读取后再触发图片加载（#4868）
        Dim CurrentSource As String = Source
        '空
        If CurrentSource Is Nothing Then
            CancelFadeRestoreOpacity()
            ActualSource = Nothing
            Return
        End If
        '本地图片
        If Not CurrentSource.StartsWithF("http") Then
            CancelFadeRestoreOpacity()
            ActualSource = CurrentSource
            Return
        End If
        '内存 LRU 秒出（零磁盘 IO、零 UI 线程解码、零闪烁）
        Dim EnableCacheLocal As Boolean = Me.EnableCache
        Dim FallbackLocal As String = Me.FallbackSource
        Dim LocalFallback As String = If(Not String.IsNullOrEmpty(FallbackLocal) AndAlso Not FallbackLocal.StartsWithF("http"), FallbackLocal, _LocalFallbackSource)
        If EnableCacheLocal Then
            Dim CachedImg = TryGetMemoryCache(CurrentSource)
            If CachedImg IsNot Nothing Then
                CancelFadeRestoreOpacity()
                _ActualSource = CurrentSource
                MyBase.Source = CachedImg
                Return
            End If
        End If
        '先显示占位图
        CancelFadeRestoreOpacity()
        ActualSource = LoadingSource
        Dim ExpiredTime As TimeSpan = Me.FileCacheExpiredTime
        Dim TempPath As String = GetImageDiskPath(CurrentSource, EnableCacheLocal)
        Threading.Tasks.Task.Run(
            Async Function()
                Dim HasValidDiskCache As Boolean = False
                If EnableCacheLocal Then
                    Try
                        Dim TempFile = FileUtils.GetInfo(TempPath)
                        If TempFile.Exists Then
                            Dim DiskImg = DecodeFileToFrozenImage(TempPath)
                            If DiskImg IsNot Nothing Then
                                SetMemoryCache(CurrentSource, DiskImg)
                                AssignImageIfCurrent(CurrentSource, DiskImg, TempPath)
                                HasValidDiskCache = True
                                If (Date.Now - TempFile.LastWriteTime) < ExpiredTime Then Return '无需刷新缓存
                            End If
                        End If
                    Catch ex As Exception
                        Logger.Warn(ex, $"读取图片缓存失败（{TempPath}）")
                        Try
                            FileUtils.Delete(TempPath)
                        Catch
                        End Try
                    End Try
                End If
                '网络下载（复用 HttpClient + 并发限流 + 去重 + 对冲竞速）
                Try
                    Dim NetworkImg = Await FetchNetworkImageAsync(CurrentSource, FallbackLocal, EnableCacheLocal).ConfigureAwait(False)
                    If NetworkImg IsNot Nothing Then
                        AssignImageIfCurrent(CurrentSource, NetworkImg, If(EnableCacheLocal, TempPath, CurrentSource))
                    End If
                Catch ex As Exception
                    If HasValidDiskCache Then
                        Logger.Warn(ex, $"刷新图片缓存失败，继续使用旧缓存（{CurrentSource}）")
                        Return
                    End If
                    Logger.Warn(ex, $"下载图片失败（{CurrentSource}，备用：{FallbackLocal}）")
                    If Not String.IsNullOrEmpty(LocalFallback) Then
                        Try
                            Dim FallbackImg As ImageSource = DecodeFileToFrozenImage(LocalFallback)
                            If FallbackImg IsNot Nothing Then AssignImageIfCurrent(CurrentSource, FallbackImg, LocalFallback, AllowFade:=False)
                        Catch exx As Exception
                            Logger.Warn(exx, $"加载本地备用图片失败（{LocalFallback}）")
                        End Try
                    End If
                End Try
            End Function)
    End Sub

End Class