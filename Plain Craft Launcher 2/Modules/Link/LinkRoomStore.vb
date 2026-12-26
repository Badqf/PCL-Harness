Imports System.IO
Imports System.Text
Imports System.Text.RegularExpressions
Imports Newtonsoft.Json

''' <summary>
''' Radmin 风格常驻好友网络本地持久化存储（LinkRooms.json）。
''' </summary>
Public Module LinkRoomStore

    Public Const MaxSavedRooms As Integer = 50

    Private ReadOnly StoreLock As New Object()

    ''' <summary>供单元测试注入隔离文件路径。</summary>
    Friend StorePathOverride As String = Nothing

    Public Function GetStorePath() As String
        If Not String.IsNullOrEmpty(StorePathOverride) Then Return StorePathOverride
        Return Path.Combine(Paths.AppDataThenName, "LinkRooms.json")
    End Function

    Public Function LoadAll() As List(Of LinkSavedRoom)
        SyncLock StoreLock
            Dim FilePath As String = GetStorePath()
            If Not File.Exists(FilePath) Then Return New List(Of LinkSavedRoom)
            Try
                Dim Raw As String = File.ReadAllText(FilePath, Encoding.UTF8)
                If String.IsNullOrWhiteSpace(Raw) Then Return New List(Of LinkSavedRoom)
                Dim Items = JsonConvert.DeserializeObject(Of List(Of LinkSavedRoom))(Raw)
                If Items Is Nothing Then Return New List(Of LinkSavedRoom)
                Return Items.Where(Function(r) r IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(r.NetworkName)).ToList()
            Catch ex As Exception
                Logger.Warn(ex, "读取好友网络列表失败，已忽略损坏文件")
                Return New List(Of LinkSavedRoom)
            End Try
        End SyncLock
    End Function

    Public Sub SaveAll(Rooms As IEnumerable(Of LinkSavedRoom))
        SyncLock StoreLock
            Dim FilePath As String = GetStorePath()
            Dim Dir As String = Path.GetDirectoryName(FilePath)
            If Not String.IsNullOrEmpty(Dir) Then Directory.CreateDirectory(Dir)
            Dim ListData = If(Rooms, Enumerable.Empty(Of LinkSavedRoom)()).Where(Function(r) r IsNot Nothing).ToList()
            Dim Json As String = JsonConvert.SerializeObject(ListData, Formatting.Indented)
            Dim TmpPath As String = FilePath & ".tmp"
            File.WriteAllText(TmpPath, Json, New UTF8Encoding(False))
            If File.Exists(FilePath) Then
                Try
                    File.Replace(TmpPath, FilePath, Nothing)
                Catch
                    File.Delete(FilePath)
                    File.Move(TmpPath, FilePath)
                End Try
            Else
                File.Move(TmpPath, FilePath)
            End If
        End SyncLock
    End Sub

    Public Function CreateRoom(Name As String, PreferHost As Boolean, DriveMode As LinkDriveMode, Optional ManualPort As Integer = 0) As LinkSavedRoom
        Dim NetName As String = Nothing, NetSec As String = Nothing
        LinkInviteCodec.GenerateNetworkCredentials(NetName, NetSec, ManualPort)
        Dim CleanName As String = If(Name, "").Trim()
        If CleanName.Length = 0 Then CleanName = $"房间 {NetName}"
        Return New LinkSavedRoom With {
            .Id = Guid.NewGuid().ToString("N"),
            .Name = CleanName,
            .NetworkName = NetName,
            .NetworkSecret = NetSec,
            .PreferHost = PreferHost,
            .DriveMode = DriveMode,
            .ManualPort = Math.Max(0, Math.Min(65535, ManualPort)),
            .CreatedUtc = DateTime.UtcNow.ToString("O"),
            .LastUsedUtc = ""
        }
    End Function

    Public Function EnsureUniqueRoomName(BaseName As String, ExistingRooms As IEnumerable(Of LinkSavedRoom), Optional ExcludeId As String = Nothing) As String
        Dim Clean As String = If(BaseName, "").Trim()
        If Clean.Length = 0 Then Clean = "未命名房间"
        Dim Taken As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        If ExistingRooms IsNot Nothing Then
            For Each R As LinkSavedRoom In ExistingRooms
                If R Is Nothing OrElse String.IsNullOrWhiteSpace(R.Name) Then Continue For
                If Not String.IsNullOrEmpty(ExcludeId) AndAlso String.Equals(R.Id, ExcludeId, StringComparison.Ordinal) Then Continue For
                Taken.Add(R.Name.Trim())
            Next
        End If
        If Not Taken.Contains(Clean) Then Return Clean
        Dim Stem As String = Regex.Replace(Clean, "\s*\(\d+\)$", "").Trim()
        If Stem.Length = 0 Then Stem = Clean
        Dim Seq As Integer = 2
        While Taken.Contains($"{Stem} ({Seq})")
            Seq += 1
        End While
        Return $"{Stem} ({Seq})"
    End Function

    Public Function TryUpsert(Room As LinkSavedRoom, ByRef ErrorMessage As String, Optional ByRef WasRenamed As Boolean = False) As Boolean
        ErrorMessage = Nothing
        WasRenamed = False
        If Room Is Nothing OrElse String.IsNullOrWhiteSpace(Room.NetworkName) Then
            ErrorMessage = "房间信息无效"
            Return False
        End If
        SyncLock StoreLock
            Dim All = LoadAll()
            If String.IsNullOrWhiteSpace(Room.Id) Then Room.Id = Guid.NewGuid().ToString("N")
            Dim Idx As Integer = All.FindIndex(Function(r) r.Id = Room.Id OrElse
                (String.Equals(r.NetworkName, Room.NetworkName, StringComparison.OrdinalIgnoreCase) AndAlso
                 String.Equals(r.NetworkSecret, Room.NetworkSecret, StringComparison.Ordinal)))
            If Idx >= 0 Then
                Room.Id = All(Idx).Id
                If String.IsNullOrEmpty(Room.CreatedUtc) Then Room.CreatedUtc = All(Idx).CreatedUtc
                Dim CleanExisting As String = If(Room.Name, "").Trim()
                If CleanExisting.Length = 0 Then CleanExisting = All(Idx).Name
                Dim UniqueExisting As String = EnsureUniqueRoomName(CleanExisting, All, Room.Id)
                WasRenamed = Not String.Equals(UniqueExisting, CleanExisting, StringComparison.Ordinal)
                Room.Name = UniqueExisting
                All(Idx) = Room
            Else
                If All.Count >= MaxSavedRooms Then
                    ErrorMessage = $"好友网络已达上限（最多 {MaxSavedRooms} 个），请先删除不常用的房间"
                    Return False
                End If
                Dim OrigName As String = If(Room.Name, "").Trim()
                Dim UniqueName As String = EnsureUniqueRoomName(OrigName, All, Nothing)
                WasRenamed = Not String.Equals(UniqueName, OrigName, StringComparison.Ordinal)
                Room.Name = UniqueName
                All.Insert(0, Room)
            End If
            SaveAll(All)
            Return True
        End SyncLock
    End Function

    Public Sub Upsert(Room As LinkSavedRoom)
        Dim IgnoredErr As String = Nothing
        Dim IgnoredRenamed As Boolean = False
        TryUpsert(Room, IgnoredErr, IgnoredRenamed)
    End Sub

    Public Function Remove(Id As String) As Boolean
        If String.IsNullOrWhiteSpace(Id) Then Return False
        SyncLock StoreLock
            Dim All = LoadAll()
            Dim Removed As Integer = All.RemoveAll(Function(r) r.Id = Id)
            If Removed > 0 Then
                SaveAll(All)
                Return True
            End If
            Return False
        End SyncLock
    End Function

    Public Sub TouchLastUsed(Id As String)
        If String.IsNullOrWhiteSpace(Id) Then Return
        SyncLock StoreLock
            Dim All = LoadAll()
            Dim Target = All.FirstOrDefault(Function(r) r.Id = Id)
            If Target Is Nothing Then Return
            Target.LastUsedUtc = DateTime.UtcNow.ToString("O")
            SaveAll(All)
        End SyncLock
    End Sub

    Public Function ExportShareToken(Room As LinkSavedRoom) As String
        If Room Is Nothing Then Return ""
        Return LinkInviteCodec.EncodeFriendRoomToken(Room.Name, Room.NetworkName, Room.NetworkSecret)
    End Function

    Public Function TryImportShareToken(Raw As String, ByRef Room As LinkSavedRoom, ByRef ErrorMessage As String) As Boolean
        Room = Nothing
        Dim Parsed As LinkParsedInvite = Nothing
        If Not LinkInviteCodec.TryParseInvite(Raw, Parsed, ErrorMessage) Then Return False
        Dim DisplayName As String = If(String.IsNullOrWhiteSpace(Parsed.RoomName), $"房间 {Parsed.NetworkName}", Parsed.RoomName)
        Room = New LinkSavedRoom With {
            .Id = Guid.NewGuid().ToString("N"),
            .Name = DisplayName,
            .NetworkName = Parsed.NetworkName,
            .NetworkSecret = Parsed.NetworkSecret,
            .PreferHost = False,
            .DriveMode = LinkDriveMode.McNoTun,
            .ManualPort = If(Parsed.ServerPort > 0 AndAlso Not Parsed.IsFriendRoomToken, Parsed.ServerPort, 0),
            .CreatedUtc = DateTime.UtcNow.ToString("O"),
            .LastUsedUtc = ""
        }
        Return True
    End Function

End Module
