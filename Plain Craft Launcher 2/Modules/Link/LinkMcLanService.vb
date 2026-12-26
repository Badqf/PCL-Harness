Imports System.Globalization
Imports System.Net
Imports System.Net.Sockets
Imports System.Text
Imports System.Text.RegularExpressions
Imports System.Threading
Imports System.Threading.Tasks

''' <summary>
''' Minecraft 局域网广播解析、房主自动监听、透明 TCP 桥接与加入者多播广播服务。
''' 让 --no-tun 免管理员模式也能做到「先建房、后开游戏、换存档自动切换端口不断线」。
''' </summary>
Public Module LinkMcLanService

    Public Const McMulticastGroup As String = "224.0.2.60"
    Public Const McLanPort As Integer = 4445

    Private ReadOnly MotdRegex As New Regex("\[MOTD\](.*?)\[/MOTD\]", RegexOptions.Singleline Or RegexOptions.Compiled)
    Private ReadOnly AdRegex As New Regex("\[AD\](\d{1,5})\[/AD\]", RegexOptions.Compiled)

    ''' <summary>解析 MC 局域网 UDP 广播报文。</summary>
    Public Function TryParseLanBroadcast(Payload As String, ByRef Motd As String, ByRef Port As Integer) As Boolean
        Motd = ""
        Port = 0
        If String.IsNullOrEmpty(Payload) Then Return False
        Dim AdMatch = AdRegex.Match(Payload)
        If Not AdMatch.Success Then Return False
        Dim ParsedPort As Integer
        If Not Integer.TryParse(AdMatch.Groups(1).Value, NumberStyles.None, CultureInfo.InvariantCulture, ParsedPort) Then Return False
        If ParsedPort < 1 OrElse ParsedPort > 65535 Then Return False
        Dim MotdMatch = MotdRegex.Match(Payload)
        Motd = If(MotdMatch.Success, MotdMatch.Groups(1).Value.Trim(), "Minecraft 世界")
        Port = ParsedPort
        Return True
    End Function

    ''' <summary>构建标准 MC 局域网 UDP 广播报文。</summary>
    Public Function BuildLanBroadcastPayload(Motd As String, Port As Integer) As String
        Dim SafeMotd As String = If(Motd, "PCL 联机房间").Replace("[/MOTD]", "").Replace("[MOTD]", "").Trim()
        If SafeMotd.Length = 0 Then SafeMotd = "PCL 联机房间"
        Return $"[MOTD]{SafeMotd}[/MOTD][AD]{Port}[/AD]"
    End Function

    ''' <summary>
    ''' 房主侧 UDP 4445 监听器：自动捕获本地 MC「对局域网开放」的世界名和动态端口。
    ''' </summary>
    Public Class McLanListener
        Implements IDisposable

        Public Event DetectedGameChanged(Game As LinkMcLanGame)

        Private Udp As UdpClient
        Private Cts As CancellationTokenSource
        Private WorkerThread As Thread
        Private CurrentGame As LinkMcLanGame
        Private Disposed As Boolean = False
        Private ReadOnly StateLock As New Object()

        Public ReadOnly Property IsRunning As Boolean
            Get
                Return Cts IsNot Nothing AndAlso Not Cts.IsCancellationRequested AndAlso Not Disposed
            End Get
        End Property

        Public ReadOnly Property LatestGame As LinkMcLanGame
            Get
                SyncLock StateLock
                    Return CurrentGame
                End SyncLock
            End Get
        End Property

        Public Function Start() As Boolean
            If Disposed OrElse IsRunning Then Return IsRunning
            Try
                Udp = New UdpClient()
                Udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, True)
                Udp.Client.ReceiveTimeout = 1000
                Udp.Client.Bind(New IPEndPoint(IPAddress.Any, McLanPort))
                Try
                    Udp.JoinMulticastGroup(IPAddress.Parse(McMulticastGroup))
                Catch ex As Exception
                    Logger.Warn(ex, "加入 MC 局域网多播组失败，仅监听单播")
                End Try
            Catch ex As Exception
                Logger.Warn(ex, "绑定 UDP 4445 失败，跳过自动捕获")
                DisposeSocket()
                Return False
            End Try

            Cts = New CancellationTokenSource()
            Dim Token As CancellationToken = Cts.Token
            WorkerThread = New Thread(Sub() ListenLoop(Token)) With {
                .IsBackground = True,
                .Name = "Link MC LAN Listener"
            }
            WorkerThread.Start()
            Return True
        End Function

        Private Sub ListenLoop(Token As CancellationToken)
            While Not Token.IsCancellationRequested
                Try
                    Dim Remote As New IPEndPoint(IPAddress.Any, 0)
                    Dim Bytes As Byte() = Udp.Receive(Remote)
                    If Bytes IsNot Nothing AndAlso Bytes.Length > 0 Then
                        Dim Payload As String = Encoding.UTF8.GetString(Bytes)
                        Dim Motd As String = Nothing, Port As Integer = 0
                        If TryParseLanBroadcast(Payload, Motd, Port) AndAlso Not IsEchoMotd(Motd) Then
                            UpdateGame(New LinkMcLanGame With {.Motd = Motd, .Port = Port, .LastSeenUtc = DateTime.UtcNow})
                        End If
                    End If
                Catch ex As SocketException
                    ' ReceiveTimeout 属于正常轮询
                Catch ex As ObjectDisposedException
                    Exit While
                Catch ex As Exception
                    If Token.IsCancellationRequested Then Exit While
                End Try
                CheckExpiration()
            End While
        End Sub

        Private Shared Function IsEchoMotd(Motd As String) As Boolean
            If String.IsNullOrEmpty(Motd) Then Return False
            Return Motd.StartsWith("[PCL]", StringComparison.OrdinalIgnoreCase) OrElse
                   Motd.StartsWith("PCL 联机", StringComparison.OrdinalIgnoreCase)
        End Function

        Private Sub UpdateGame(NextGame As LinkMcLanGame)
            Dim Changed As Boolean = False
            SyncLock StateLock
                If CurrentGame Is Nothing OrElse CurrentGame.Port <> NextGame.Port OrElse CurrentGame.Motd <> NextGame.Motd Then
                    Changed = True
                End If
                CurrentGame = NextGame
            End SyncLock
            If Changed Then RaiseEvent DetectedGameChanged(NextGame)
        End Sub

        Private Sub CheckExpiration()
            Dim Expired As Boolean = False
            SyncLock StateLock
                If CurrentGame IsNot Nothing AndAlso (DateTime.UtcNow - CurrentGame.LastSeenUtc).TotalSeconds > 8 Then
                    CurrentGame = Nothing
                    Expired = True
                End If
            End SyncLock
            If Expired Then RaiseEvent DetectedGameChanged(Nothing)
        End Sub

        Private Sub DisposeSocket()
            Try
                Udp?.Close()
            Catch
            End Try
            Udp = Nothing
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            If Disposed Then Return
            Disposed = True
            Try
                Cts?.Cancel()
            Catch
            End Try
            DisposeSocket()
            Try
                Cts?.Dispose()
            Catch
            End Try
            Cts = Nothing
        End Sub
    End Class

    ''' <summary>
    ''' 房主侧透明 TCP 桥接器：固定监听 127.0.0.1:&lt;ListenPort&gt;，
    ''' 实时转发到可变的目标端口 TargetPort（支持热切换不断监听）。
    ''' </summary>
    Public Class LinkMcBridge
        Implements IDisposable

        Private Listener As TcpListener
        Private Cts As CancellationTokenSource
        Private _TargetPort As Integer = 0
        Private _ActiveConnections As Integer = 0
        Private _ListenPort As Integer = 0
        Private Disposed As Boolean = False

        Public Property TargetPort As Integer
            Get
                Return Volatile.Read(_TargetPort)
            End Get
            Set(value As Integer)
                Dim Clamped As Integer = If(value >= 1 AndAlso value <= 65535, value, 0)
                Interlocked.Exchange(_TargetPort, Clamped)
            End Set
        End Property

        Public ReadOnly Property ListenPort As Integer
            Get
                Return _ListenPort
            End Get
        End Property

        Public ReadOnly Property ActiveConnections As Integer
            Get
                Return Volatile.Read(_ActiveConnections)
            End Get
        End Property

        Public ReadOnly Property IsRunning As Boolean
            Get
                Return Listener IsNot Nothing AndAlso Cts IsNot Nothing AndAlso Not Cts.IsCancellationRequested AndAlso Not Disposed
            End Get
        End Property

        ''' <summary>启动桥接监听；PreferredPort 传 0 由系统分配空闲端口。</summary>
        Public Function Start(PreferredPort As Integer, Optional InitialTargetPort As Integer = 0) As Boolean
            If Disposed OrElse IsRunning Then Return IsRunning
            TargetPort = InitialTargetPort
            Try
                Listener = New TcpListener(IPAddress.Loopback, PreferredPort)
                Listener.Start()
                _ListenPort = CType(Listener.LocalEndpoint, IPEndPoint).Port
            Catch ex As Exception
                Logger.Warn(ex, $"启动 MC 桥接监听失败（端口 {PreferredPort}）")
                StopListener()
                Return False
            End Try

            Cts = New CancellationTokenSource()
            Dim Token As CancellationToken = Cts.Token
            Task.Run(Async Function() As Task
                         Await AcceptLoopAsync(Token).ConfigureAwait(False)
                     End Function)
            Return True
        End Function

        Private Async Function AcceptLoopAsync(Token As CancellationToken) As Task
            While Not Token.IsCancellationRequested
                Dim Incoming As TcpClient = Nothing
                Try
                    Incoming = Await Listener.AcceptTcpClientAsync().ConfigureAwait(False)
                Catch ex As ObjectDisposedException
                    Exit While
                Catch ex As SocketException
                    If Token.IsCancellationRequested Then Exit While
                    Continue While
                Catch
                    If Token.IsCancellationRequested Then Exit While
                    Continue While
                End Try

                If Incoming Is Nothing Then Continue While
                Dim LocalClient As TcpClient = Incoming
                Task.Run(Async Function() As Task
                             Await RelayClientAsync(LocalClient, Token).ConfigureAwait(False)
                         End Function)
            End While
        End Function

        Private Async Function RelayClientAsync(Client As TcpClient, Token As CancellationToken) As Task
            Dim DestPort As Integer = TargetPort
            If DestPort <= 0 OrElse DestPort = _ListenPort Then
                Try
                    Client.Close()
                Catch
                End Try
                Return
            End If

            Interlocked.Increment(_ActiveConnections)
            Dim Upstream As New TcpClient()
            Try
                Client.NoDelay = True
                Upstream.NoDelay = True
                Dim ConnectTask As Task = Upstream.ConnectAsync(IPAddress.Loopback, DestPort)
                Dim Finished As Task = Await Task.WhenAny(ConnectTask, Task.Delay(3000, Token)).ConfigureAwait(False)
                If Finished IsNot ConnectTask OrElse Not Upstream.Connected Then Return
                Await ConnectTask.ConfigureAwait(False)

                Using ClientStream = Client.GetStream(), UpStreamObj = Upstream.GetStream()
                    Dim PumpA = ClientStream.CopyToAsync(UpStreamObj, 16384, Token)
                    Dim PumpB = UpStreamObj.CopyToAsync(ClientStream, 16384, Token)
                    Await Task.WhenAny(PumpA, PumpB).ConfigureAwait(False)
                    Try
                        Client.Client.Shutdown(SocketShutdown.Both)
                    Catch
                    End Try
                    Try
                        Upstream.Client.Shutdown(SocketShutdown.Both)
                    Catch
                    End Try
                End Using
            Catch
            Finally
                Try
                    Upstream.Close()
                Catch
                End Try
                Try
                    Client.Close()
                Catch
                End Try
                Interlocked.Decrement(_ActiveConnections)
            End Try
        End Function

        Private Sub StopListener()
            Try
                Listener?.Stop()
            Catch
            End Try
            Listener = Nothing
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            If Disposed Then Return
            Disposed = True
            Try
                Cts?.Cancel()
            Catch
            End Try
            StopListener()
            Try
                Cts?.Dispose()
            Catch
            End Try
            Cts = Nothing
        End Sub
    End Class

    ''' <summary>
    ''' 加入者侧 MC 局域网广播器：同时发往 127.0.0.1:4445 与多播 224.0.2.60:4445。
    ''' </summary>
    Public Class McLanBroadcaster
        Implements IDisposable

        Private BroadcastTimer As Timer
        Private Socket As Socket
        Private ReadOnly LoopbackEp As New IPEndPoint(IPAddress.Loopback, McLanPort)
        Private ReadOnly MulticastEp As New IPEndPoint(IPAddress.Parse(McMulticastGroup), McLanPort)
        Private Disposed As Boolean = False

        Public Property Motd As String = "PCL 联机房间"
        Public Property LocalPort As Integer = 0

        Public Sub Start(RoomName As String, ClientPort As Integer)
            StopBroadcast()
            Dim CleanName As String = If(RoomName, "").Trim()
            Motd = If(CleanName.Length > 0, $"[PCL] {CleanName}", "[PCL] 联机房间")
            LocalPort = ClientPort
            Try
                Socket = New Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
            Catch
                Return
            End Try
            BroadcastTimer = New Timer(AddressOf SendOnce, Nothing, 200, 1500)
        End Sub

        Private Sub SendOnce(State As Object)
            If Disposed OrElse Socket Is Nothing OrElse LocalPort <= 0 Then Return
            Dim Bytes As Byte() = Encoding.UTF8.GetBytes(BuildLanBroadcastPayload(Motd, LocalPort))
            Try
                Socket.SendTo(Bytes, SocketFlags.None, LoopbackEp)
            Catch
            End Try
            Try
                Socket.SendTo(Bytes, SocketFlags.None, MulticastEp)
            Catch
            End Try
        End Sub

        Public Sub StopBroadcast()
            Try
                BroadcastTimer?.Dispose()
            Catch
            End Try
            BroadcastTimer = Nothing
            Try
                Socket?.Dispose()
            Catch
            End Try
            Socket = Nothing
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            If Disposed Then Return
            Disposed = True
            StopBroadcast()
        End Sub
    End Class

End Module
