Imports System.IO
Imports System.Reflection
Imports System.Text
Imports Newtonsoft.Json.Linq
Imports System.Windows
Imports System.Windows.Controls

''' <summary>
''' PCL Harness 插件框架（v1）。
''' <para>插件目录：启动器目录\PCL\Plugins\插件文件夹\，其中必须包含 plugin.json；实现 DLL 可选。</para>
''' <para>plugin.json 示例：{ "id":"demo", "name":"示例插件", "version":"1.0.0", "author":"你", "description":"说明", "entry":"Demo.Plugin", "dll":"Demo.Plugin.dll" }</para>
''' </summary>
Public Module ModPlugin

    Public Const ApiVersion As Integer = 1
    Public Const ManifestFileName As String = "plugin.json"

    ''' <summary>
    ''' 插件根目录（%启动器目录%\PCLHarness\Plugins）。
    ''' </summary>
    Public ReadOnly Property PathPluginRoot As String = Path.Combine(Paths.BaseThenName.TrimEnd("\"c), "Plugins")
    Private ReadOnly Property PathEnabledFile As String = Path.Combine(PathPluginRoot, "plugins.json")
    Public ReadOnly Property PathSettingsFile As String = Path.Combine(PathPluginRoot, "plugins.settings.json")
    Private ReadOnly Property PathFuseFile As String = Path.Combine(PathPluginRoot, "fuse.json")

    Private ReadOnly Property PathTrustFile As String = Path.Combine(PathPluginRoot, "trust.json")
    Private ReadOnly Property PathPendingRoot As String = Path.Combine(PathPluginRoot, ".pending")
    Private ReadOnly Property PathBackupRoot As String = Path.Combine(PathPluginRoot, ".backup")
    Private ReadOnly Property PathTrashRoot As String = Path.Combine(PathPluginRoot, ".trash")
    Private ReadOnly Property PathPublishersFile As String = Path.Combine(PathPluginRoot, "publishers.json")

    ''' <summary>统一保护 TrustedIds / TrustedHosts / SkipPromptIds 与 trust.json 读写的锁。</summary>
    Private ReadOnly TrustLock As New Object

    ''' <summary>仅供测试覆盖 trust.json 路径，生产环境为 Nothing。</summary>
    Friend TrustFilePathOverride As String = Nothing

    Private Function GetTrustFilePath() As String
        Return If(String.IsNullOrEmpty(TrustFilePathOverride), PathTrustFile, TrustFilePathOverride)
    End Function

    Private Function IsTrustKeyForId(Key As String, Id As String) As Boolean
        If String.IsNullOrEmpty(Key) OrElse String.IsNullOrEmpty(Id) Then Return False
        Return String.Equals(Key, Id, StringComparison.OrdinalIgnoreCase) OrElse
               Key.StartsWith(Id & "|", StringComparison.OrdinalIgnoreCase)
    End Function

    ''' <summary>
    ''' 已确认过权限的插件：id|文件夹名 → 权限指纹（权限变了要重新确认）。
    ''' 注意：这是权限集合的规范化字符串，**不是**密码学签名，不含任何密钥或哈希算法。
    ''' </summary>
    Private ReadOnly TrustedIds As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)

    ''' <summary>
    ''' net.dynamic 权限下用户逐次批准过的主机：TrustKey(Info)（id|文件夹名）→ 主机集合。
    ''' 与 TrustedIds、SkipPromptIds 及 trust.json schema v2 保持同一键口径；权限变了不会清空已批准的主机（那是单独授权）。
    ''' </summary>
    Private ReadOnly TrustedHosts As New Dictionary(Of String, HashSet(Of String))(StringComparer.OrdinalIgnoreCase)

    ''' <summary>
    ''' 用户勾选过「不再提醒」的插件键（id|文件夹名；权限指纹变化后会失效，重新弹窗）。
    ''' 和权限指纹一起存在 trust.json 的 skipPrompt 字段里。
    ''' </summary>
    Private ReadOnly SkipPromptIds As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)

    ''' <summary>
    ''' 生成权限指纹，用于判断「插件被授予了新的权限」。
    ''' 实现是把权限名小写、排序后用逗号连接（例如 events,files,ui）；它只能检测变化，不能证明发布者身份。
    ''' </summary>
    Public Function PermissionFingerprint(Info As PluginInfo) As String
        If Info Is Nothing Then Return ""
        'v7.4（安全审计 V3）：指纹必须覆盖权限的「作用域」，否则把 hosts / 可读写路径从 A 改成 B 后
        '指纹不变，导入覆盖时会被静默地当成同一套授权继续启用。
        Dim Parts = Info.Permissions.Select(Function(P) P.ToLowerInvariant()).OrderBy(Function(P) P).ToList()
        Dim Builder As New Text.StringBuilder()
        Builder.Append("p=" & String.Join(",", Parts))
        Dim Detail = Info.Detail
        If Detail IsNot Nothing Then
            If Detail.NetAny Then Builder.Append(";net=*")
            'v7.5（安全审计 3.8 R8）：统一小写 + Ordinal 排序，避免不同区域设置算出不同指纹
            If Detail.Hosts.Count > 0 Then Builder.Append(";hosts=" & String.Join(",", Detail.Hosts.Select(Function(X) X.ToLowerInvariant()).OrderBy(Function(X) X, StringComparer.Ordinal)))
            If Detail.ReadPaths.Count > 0 Then Builder.Append(";read=" & String.Join(",", Detail.ReadPaths.Select(Function(X) X.ToLowerInvariant()).OrderBy(Function(X) X, StringComparer.Ordinal)))
            If Detail.WritePaths.Count > 0 Then Builder.Append(";write=" & String.Join(",", Detail.WritePaths.Select(Function(X) X.ToLowerInvariant()).OrderBy(Function(X) X, StringComparer.Ordinal)))
        End If
        Return Builder.ToString()
    End Function

    ''' <summary>旧名字，保留给已有调用方；请改用 PermissionFingerprint。</summary>
    Public Function PermissionSignature(Info As PluginInfo) As String
        Return PermissionFingerprint(Info)
    End Function

    ''' <summary>某个插件名下的权限是否已经被用户确认过（且权限没有变化）。</summary>
    ''' <summary>
    ''' 信任键（v7.4，安全审计 V9）：Id + 安装目录名。
    ''' 只按 Id 键控时，另一个目录里同 Id 的插件会共用同一份免确认记录。
    ''' </summary>
    Public Function TrustKey(Info As PluginInfo) As String
        If Info Is Nothing OrElse String.IsNullOrEmpty(Info.Id) Then Return ""
        Dim Folder = ""
        Try
            If Not String.IsNullOrEmpty(Info.Folder) Then Folder = IO.Path.GetFileName(Info.Folder.TrimEnd("\"c)).ToLowerInvariant()
        Catch
            Folder = ""
        End Try
        Return Info.Id & "|" & Folder
    End Function

    Public Function IsTrusted(Info As PluginInfo) As Boolean
        If Info Is Nothing OrElse String.IsNullOrEmpty(Info.Id) Then Return False
        Dim Key = TrustKey(Info)
        Dim Expected = PermissionFingerprint(Info)
        Dim Sig As String = Nothing
        SyncLock TrustLock
            If Not TrustedIds.TryGetValue(Key, Sig) Then Return False
        End SyncLock
        Return String.Equals(Sig, Expected, StringComparison.Ordinal)
    End Function

    ''' <summary>记录用户已确认某插件的当前权限。</summary>
    Public Sub TrustPlugin(Info As PluginInfo)
        If Info Is Nothing OrElse String.IsNullOrEmpty(Info.Id) Then Return
        Dim Key = TrustKey(Info)
        If String.IsNullOrEmpty(Key) Then Return
        Dim NewSig = PermissionFingerprint(Info)
        SyncLock TrustLock
            Dim OldSig As String = Nothing
            'v7.4（安全审计 V5）：权限真的变了才清掉「不再提醒」，避免和「不再提醒并启用」的点击顺序打架
            If TrustedIds.TryGetValue(Key, OldSig) AndAlso Not String.Equals(OldSig, NewSig, StringComparison.Ordinal) Then
                SkipPromptIds.Remove(Key)
            End If
            TrustedIds(Key) = NewSig
            SaveTrustStateLocked()
        End SyncLock
    End Sub

    ''' <summary>清除某个插件的权限确认记录（v7.5，安全审计 3.8 R5），下次启用会重新询问。</summary>
    Public Sub RevokeTrust(Info As PluginInfo)
        If Info Is Nothing OrElse String.IsNullOrEmpty(Info.Id) Then Return
        Dim Key = TrustKey(Info)
        If String.IsNullOrEmpty(Key) Then Return
        SyncLock TrustLock
            TrustedIds.Remove(Key)
            SkipPromptIds.Remove(Key)
            SaveTrustStateLocked()
        End SyncLock
    End Sub
    ''' <summary>
    ''' 彻底忘掉某个插件的权限记录（v7.6.3）：卸载后重新装回来会被当成全新插件，重新弹确认框。
    ''' 同时清掉按 id 前缀匹配的旧键（目录名可能变过）与该插件批准过的主机。
    ''' </summary>
    Public Sub ForgetTrust(Info As PluginInfo)
        If Info Is Nothing OrElse String.IsNullOrEmpty(Info.Id) Then Return
        ForgetTrustById(Info.Id)
    End Sub

    ''' <summary>按插件 id 忘掉权限记录（卸载/删除目录时用）。</summary>
    Public Sub ForgetTrustById(Id As String)
        If String.IsNullOrEmpty(Id) Then Return
        Dim Removed As Boolean = False
        SyncLock TrustLock
            For Each Name In TrustedIds.Keys.ToList()
                If IsTrustKeyForId(Name, Id) Then
                    TrustedIds.Remove(Name)
                    Removed = True
                End If
            Next
            For Each Name In SkipPromptIds.ToList()
                If IsTrustKeyForId(Name, Id) Then
                    SkipPromptIds.Remove(Name)
                    Removed = True
                End If
            Next
            For Each Name In TrustedHosts.Keys.ToList()
                If IsTrustKeyForId(Name, Id) Then
                    TrustedHosts.Remove(Name)
                    Removed = True
                End If
            Next
            If Removed Then SaveTrustStateLocked()
        End SyncLock
        If Removed Then
            Logger.Info($"已清除插件 {Id} 的权限记录：重新安装后需要重新确认权限。")
        End If
    End Sub
    ''' <summary>清扫权限记录：只保留当前确实存在的插件目录（v7.6.3）。</summary>
    Private Sub PruneTrustState()
        Dim Alive As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        SyncLock Plugins
            For Each Item In Plugins
                If Item IsNot Nothing AndAlso Not String.IsNullOrEmpty(Item.Id) Then Alive.Add(Item.Id)
            Next
        End SyncLock
        SyncLock TrustLock
            Dim Removed As Boolean = False
            For Each Name In TrustedIds.Keys.ToList()
                Dim Sep As Integer = Name.IndexOf("|"c)
                Dim Owner As String = If(Sep > 0, Name.Substring(0, Sep), Name)
                If Not Alive.Contains(Owner) Then
                    TrustedIds.Remove(Name)
                    Removed = True
                End If
            Next
            For Each Name In SkipPromptIds.ToList()
                Dim Sep As Integer = Name.IndexOf("|"c)
                Dim Owner As String = If(Sep > 0, Name.Substring(0, Sep), Name)
                If Not Alive.Contains(Owner) Then
                    SkipPromptIds.Remove(Name)
                    Removed = True
                End If
            Next
            For Each Name In TrustedHosts.Keys.ToList()
                Dim Sep As Integer = Name.IndexOf("|"c)
                Dim Owner As String = If(Sep > 0, Name.Substring(0, Sep), Name)
                If Not Alive.Contains(Owner) Then
                    TrustedHosts.Remove(Name)
                    Removed = True
                End If
            Next
            If Removed Then SaveTrustStateLocked()
        End SyncLock
    End Sub
    ''' <summary>某个主机是否已被用户单独批准给这个插件（net.dynamic）。</summary>
    Public Function IsHostApproved(Info As PluginInfo, Host As String) As Boolean
        If Info Is Nothing OrElse String.IsNullOrEmpty(Info.Id) OrElse String.IsNullOrWhiteSpace(Host) Then Return False
        Dim Key = TrustKey(Info)
        Dim CleanHost = Host.Trim()
        SyncLock TrustLock
            Dim Approved As HashSet(Of String) = Nothing
            If Not TrustedHosts.TryGetValue(Key, Approved) OrElse Approved Is Nothing Then Return False
            Return Approved.Contains(CleanHost)
        End SyncLock
    End Function

    ''' <summary>为插件的 net.dynamic 权限批准一个主机（写进 trust.json）。</summary>
    Public Sub ApproveHost(Info As PluginInfo, Host As String)
        If Info Is Nothing OrElse String.IsNullOrEmpty(Info.Id) OrElse String.IsNullOrWhiteSpace(Host) Then Return
        Dim Key = TrustKey(Info)
        If String.IsNullOrEmpty(Key) Then Return
        Dim CleanHost = Host.Trim()
        SyncLock TrustLock
            Dim Approved As HashSet(Of String) = Nothing
            If Not TrustedHosts.TryGetValue(Key, Approved) OrElse Approved Is Nothing Then
                Approved = New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
                TrustedHosts(Key) = Approved
            End If
            Approved.Add(CleanHost)
            SaveTrustStateLocked()
        End SyncLock
        Info.AddEvent($"已授权访问主机：{CleanHost}")
    End Sub

    ''' <summary>撤销某个插件通过 net.dynamic 拿到的全部主机。</summary>
    Public Sub RevokeHosts(Id As String)
        If String.IsNullOrEmpty(Id) Then Return
        SyncLock TrustLock
            Dim Removed As Boolean = False
            For Each Name In TrustedHosts.Keys.ToList()
                If IsTrustKeyForId(Name, Id) Then
                    TrustedHosts.Remove(Name)
                    Removed = True
                End If
            Next
            If Removed Then SaveTrustStateLocked()
        End SyncLock
    End Sub

    ''' <summary>列出某个插件已批准的主机（插件设置页展示用）。</summary>
    Public Function ListApprovedHosts(Id As String) As List(Of String)
        If String.IsNullOrEmpty(Id) Then Return New List(Of String)
        Dim Merged As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        SyncLock TrustLock
            For Each Pair In TrustedHosts
                If IsTrustKeyForId(Pair.Key, Id) AndAlso Pair.Value IsNot Nothing Then
                    For Each One In Pair.Value
                        Merged.Add(One)
                    Next
                End If
            Next
        End SyncLock
        Return Merged.OrderBy(Function(S) S, StringComparer.OrdinalIgnoreCase).ToList()
    End Function

    Private Sub LoadTrustState()
        Dim TargetPath = GetTrustFilePath()
        SyncLock TrustLock
            TrustedIds.Clear()
            TrustedHosts.Clear()
            SkipPromptIds.Clear()
            Try
                If Not IO.File.Exists(TargetPath) Then Return
                Dim Json = JObject.Parse(IO.File.ReadAllText(TargetPath, Encoding.UTF8))
                ' 新格式：{"schema":2,"plugins":{"id|folder":{"permissionsHash":"..."}}}
                Dim PluginsNode = TryCast(Json("plugins"), JObject)
                If PluginsNode IsNot Nothing Then
                    Dim Dropped As Boolean = False
                    For Each P In PluginsNode.Properties()
                        'v7.5（3.8.2 收尾）：信任键已改为「id|文件夹名」，3.8.1 之前的裸 id 键一律丢弃
                        If Not P.Name.Contains("|") Then
                            Dropped = True
                            Continue For
                        End If
                        Dim Obj = TryCast(P.Value, JObject)
                        Dim Hash As String = Nothing
                        If Obj IsNot Nothing Then Hash = Obj.Value(Of String)("permissionsHash")
                        If Hash Is Nothing AndAlso Obj IsNot Nothing Then Hash = Obj.Value(Of String)("signature")
                        TrustedIds(P.Name) = If(Hash, "")
                        ' net.dynamic 逐主机授权：{"id|folder":{"permissionsHash":"…","hosts":["a.com"]}}
                        If Obj IsNot Nothing Then
                            Dim HostsNode = TryCast(Obj("hosts"), JArray)
                            If HostsNode IsNot Nothing Then
                                Dim Approved As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
                                For Each H In HostsNode
                                    Dim One As String = If(H, "").ToString().Trim()
                                    If One <> "" Then Approved.Add(One)
                                Next
                                If Approved.Count > 0 Then TrustedHosts(P.Name) = Approved
                            End If
                            ' 「不再提醒」：{"id|folder":{"permissionsHash":"…","skipPrompt":true}}
                            If Obj.Value(Of Boolean?)("skipPrompt") = True Then
                                SkipPromptIds.Add(P.Name)
                            End If
                        End If
                    Next
                    If Dropped Then SaveTrustStateLocked()
                    Return
                End If
                ' 旧格式：{"id|folder":"ui,events"} 或 {"id|folder":{"signature":"ui,events"}}
                For Each P In Json.Properties()
                    If Not P.Name.Contains("|") Then Continue For
                    Dim Sig = If(P.Value, "").ToString()
                    Dim Obj = TryCast(P.Value, JObject)
                    If Obj IsNot Nothing Then Sig = Obj.Value(Of String)("signature")
                    TrustedIds(P.Name) = If(Sig, "")
                Next
                ' 旧格式读进来后立刻按新结构回写一次，避免一直停留在旧格式
                SaveTrustStateLocked()
            Catch ex As Exception
                Logger.Error(ex, "读取插件信任记录失败", LogBehavior.None)
            End Try
        End SyncLock
    End Sub

    Private Sub SaveTrustState()
        SyncLock TrustLock
            SaveTrustStateLocked()
        End SyncLock
    End Sub

    ''' <summary>调用方必须持有 TrustLock。</summary>
    Private Sub SaveTrustStateLocked()
        Dim TmpPath As String = Nothing
        Try
            Dim TargetPath = GetTrustFilePath()
            Dim ParentDir = IO.Path.GetDirectoryName(TargetPath)
            If Not String.IsNullOrEmpty(ParentDir) Then Directory.CreateDirectory(ParentDir)
            Dim PluginsNode As New JObject
            For Each Pair In TrustedIds
                Dim Item As New JObject
                Item("permissionsHash") = Pair.Value
                Dim Approved As HashSet(Of String) = Nothing
                If TrustedHosts.TryGetValue(Pair.Key, Approved) AndAlso Approved IsNot Nothing AndAlso Approved.Count > 0 Then
                    Dim HostsArray As New JArray
                    For Each One In Approved.OrderBy(Function(S) S, StringComparer.OrdinalIgnoreCase)
                        HostsArray.Add(One)
                    Next
                    Item("hosts") = HostsArray
                End If
                If SkipPromptIds.Contains(Pair.Key) Then Item("skipPrompt") = True
                PluginsNode(Pair.Key) = Item
            Next
            ' 只有主机授权、没有权限记录的插件也要写进文件（键已统一为 id|文件夹名）
            For Each Pair In TrustedHosts
                If PluginsNode(Pair.Key) IsNot Nothing Then Continue For
                If Pair.Value Is Nothing OrElse Pair.Value.Count = 0 Then Continue For
                Dim Item As New JObject
                Dim HostsArray As New JArray
                For Each One In Pair.Value.OrderBy(Function(S) S, StringComparer.OrdinalIgnoreCase)
                    HostsArray.Add(One)
                Next
                Item("hosts") = HostsArray
                PluginsNode(Pair.Key) = Item
            Next
            Dim Json As New JObject
            Json("schema") = 2
            Json("plugins") = PluginsNode
            TmpPath = TargetPath & ".tmp." & Guid.NewGuid().ToString("N")
            IO.File.WriteAllText(TmpPath, Json.ToString(), New UTF8Encoding(False))
            IO.File.Copy(TmpPath, TargetPath, True)
        Catch ex As Exception
            Logger.Error(ex, "保存插件信任记录失败", LogBehavior.None)
        Finally
            If Not String.IsNullOrEmpty(TmpPath) Then
                Try
                    If IO.File.Exists(TmpPath) Then IO.File.Delete(TmpPath)
                Catch
                End Try
            End If
        End Try
    End Sub

    ''' <summary>权限的中文说明（用于启用前的确认框）。</summary>
    Public Function DescribePermission(Name As String) As String
        Select Case If(Name, "").Trim().ToLowerInvariant()
            Case "ui" : Return "添加自定义页面、标题栏入口、设置项与卡片（会改动界面）"
            Case "events" : Return "订阅启动器事件（页面切换、游戏启动/退出、下载开始/结束等）"
            Case "files" : Return "在授权的目录里读写文件（插件自己的数据目录始终可用）"
            Case "net" : Return "访问清单里授权的主机（发网络请求）"
            Case "args" : Return "修改游戏启动参数（JVM 参数与游戏参数）"
            Case "process" : Return "启动外部进程"
            Case "plugins" : Return "查看、安装、启用、禁用或卸载其他插件（插件市场类插件需要）"
            Case "net.dynamic" : Return "在运行时申请访问新的主机（每次申请都会弹窗询问，可随时在「插件设置」里撤销）"
            Case "instance.read" : Return "读取当前游戏实例的信息（名称、加载器、版本号、模组数量等，只读）"
            Case "logs.read" : Return "读取游戏日志与崩溃报告（用于分析启动失败原因，只读）"
            Case "skin" : Return "修改离线皮肤（会改变你在游戏里看到的外观）"
            Case "instance.install" : Return "往当前实例安装内容（mods / resourcepacks / shaderpacks / datapacks，会改动游戏文件）"
            Case "launch" : Return "主动启动游戏（会在你未点「启动游戏」时也把游戏跑起来）"
            Case "account" : Return "读取当前账号信息（用户名、UUID、登录方式，只读）"
            Case "settings.global" : Return "读取启动器的全局设置（只读，包含你的路径、语言等偏好）"
            Case "instance.select" : Return "切换当前选中的游戏实例（会改变之后「启动游戏」用的版本）"
            Case "mods.read" : Return "查看当前实例的模组、资源包与光影列表（只读）"
            Case "mods.write" : Return "启用或禁用当前实例里的模组、资源包与光影（会改动游戏文件）"
            Case "modpack.install" : Return "安装整合包（会新建一个游戏实例并写入大量文件）"
            Case "modpack.export" : Return "把当前实例导出成整合包文件（会读取实例里的 mods、config 等目录）"
            Case "instance.write" : Return "在当前游戏实例的目录里写文件（会改动游戏文件，例如 config、options.txt）"
            Case Else : Return If(Name, "") & "（未知权限）"
        End Select
    End Function

    ''' <summary>
    ''' 权限的风险等级：0 = 低（只影响插件自己）、1 = 中（会改动游戏、账号或启动行为）、2 = 高（会改动系统或启动器自身）。
    ''' 中高风险在启用与启动时都要弹出风险提示。
    ''' </summary>
    Public Function PermissionRisk(Name As String) As Integer
        Select Case If(Name, "").Trim().ToLowerInvariant()
            Case "skin", "instance.install", "launch", "account", "settings.global", "instance.select", "mods.write", "args", "plugins", "modpack.install", "instance.write", "modpack.export"
                'v7.4（安全审计 V9）：args 能注入 -javaagent、plugins 能安装/启用别的插件，二者都等价于执行任意代码
                Return 1
            Case "process"
                Return 2
            Case Else
                Return 0
        End Select
    End Function

    ''' <summary>
    ''' 权限会产生什么后果（风险弹窗正文用）。
    ''' v7.2：中风险也走醒目提示框，但只有真正动到文件/账号的才写后果；
    '''       纯界面或体验类的（skin / launch / settings.global）不写，避免噪音。
    ''' </summary>
    Public Function PermissionConsequence(Name As String) As String
        Select Case If(Name, "").Trim().ToLowerInvariant()
            Case "process" : Return "可以启动任意外部程序，等同于在你的电脑上执行代码。"
            Case "instance.install" : Return "可以把文件写进当前实例的 mods、resourcepacks、shaderpacks 或 datapacks 目录，放进来的内容会随游戏加载。"
            Case "modpack.export" : Return "会把当前实例的 mods、config 等目录打包成一个整合包文件，写到实例目录里；打包内容可能包含你的私有配置。"
            Case "instance.write" : Return "可以往当前实例目录里写任意文件（例如 versions\<版本>\<版本>.json、options.txt、config\*.toml），改写后的内容会在下次启动时生效。"
            Case "account" : Return "可以读到当前登录账号的名称与 UUID（拿不到登录令牌），并能据此区分你和其他玩家。"
            Case "mods.write" : Return "可以改写当前实例 mods / resourcepacks / shaderpacks 里文件的启用状态（重命名成 .disabled），游戏下次启动会加载不同内容。"
            Case "args" : Return "可以往游戏启动命令里追加 JVM / 游戏参数（例如 -javaagent），等同于往游戏进程里注入代码。"
            Case "plugins" : Return "可以导入、启用或卸载其它插件，等于间接获得那些插件的全部权限。"
            Case Else : Return ""
        End Select
    End Function

    ''' <summary>某个插件声明里最高的风险等级（0/1/2）。</summary>
    Public Function HighestPermissionRisk(Info As PluginInfo) As Integer
        If Info Is Nothing Then Return 0
        Dim Top As Integer = 0
        For Each P In Info.Permissions
            Dim R = PermissionRisk(P)
            If R > Top Then Top = R
        Next
        Return Top
    End Function

    ''' <summary>用户是否对该插件勾选过「不再提醒」（权限有变化时视为没有再勾）。</summary>
    Public Function IsPromptSkipped(Info As PluginInfo) As Boolean
        If Info Is Nothing OrElse String.IsNullOrEmpty(Info.Id) Then Return False
        'v7.5（安全审计 3.8 R4）：skipPrompt 的键必须和 trust.json 一致（id|文件夹名），否则重启后就丢失
        Dim Key = TrustKey(Info)
        Dim Expected = PermissionFingerprint(Info)
        SyncLock TrustLock
            If Not SkipPromptIds.Contains(Key) Then Return False
            Dim Sig As String = Nothing
            If Not TrustedIds.TryGetValue(Key, Sig) Then Return False
            Return String.Equals(Sig, Expected, StringComparison.Ordinal)
        End SyncLock
    End Function

    ''' <summary>记录或取消「不再提醒」（只有能通过权限确认时才有意义）。</summary>
    Public Sub SetPromptSkipped(Info As PluginInfo, Value As Boolean)
        If Info Is Nothing OrElse String.IsNullOrEmpty(Info.Id) Then Return
        Dim Key = TrustKey(Info)
        If String.IsNullOrEmpty(Key) Then Return
        SyncLock TrustLock
            If Value Then
                SkipPromptIds.Add(Key)
            Else
                SkipPromptIds.Remove(Key)
            End If
            SaveTrustStateLocked()
        End SyncLock
    End Sub

    ''' <summary>
    ''' 已启用的插件 ID 集合（内存里的权威状态，见 WriteEnabled）。
    ''' </summary>
    Private ReadOnly EnabledState As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)

    ''' <summary>
    ''' 插件根目录下的状态文件（plugins.json / plugins.settings.json / fuse.json）不算“插件内容”，
    ''' 否则启动器自己写这些文件会触发热重载，形成“重载→新对象→写回旧状态”的死循环。
    ''' </summary>
    Private Function IsPluginStateFile(FullPath As String) As Boolean
        Try
            Dim Dir = IO.Path.GetDirectoryName(IO.Path.GetFullPath(FullPath))
            If Dir Is Nothing Then Return False
            If Not Dir.TrimEnd("\"c).Equals(PathPluginRoot.TrimEnd("\"c), StringComparison.OrdinalIgnoreCase) Then Return False
            Dim Name = IO.Path.GetFileName(FullPath)
            Return Name.Equals("plugins.json", StringComparison.OrdinalIgnoreCase) OrElse
                   Name.Equals("plugins.settings.json", StringComparison.OrdinalIgnoreCase) OrElse
                   Name.Equals("fuse.json", StringComparison.OrdinalIgnoreCase) OrElse
                   Name.Equals("trust.json", StringComparison.OrdinalIgnoreCase)
        Catch
            Return False
        End Try
    End Function

    ''' <summary>
    ''' 扩展点版本：
    ''' v2 自定义页面 / 标题栏入口 / 设置项；
    ''' v3 事件钩子；
    ''' v4 生命周期与联机/下载事件、内嵌卡片与状态栏小组件、权限与依赖、热重载与事件日志；
    ''' v5 事件总线、强类型设置、日志分级、Ask；
    ''' v6 事件总线全覆盖（含优先级/一次性/异步）、插件服务注册与依赖版本约束、后台任务与进度、开发模式控制台；
    ''' v7 ui / events 权限真正生效、权限必须显式声明（新插件不再默认全开）、实例信息与日志读取、换肤、
    '''    内容安装、启动游戏、账号信息、全局设置只读，以及中高风险权限的风险确认；
    ''' v9 整合包识别与静默安装（InspectModpack / InstallModpack，需 instance.read / modpack.install）。
    ''' v10 实例内写文件（WriteInstanceFile）、批量下载到实例（DownloadFiles），权限读写分家并新增 instance.write。
    ''' v12 HTTP 响应层（HttpRequest）、下载可观测性（Host.Downloads 与下载进度事件）、事件信封与 FIFO 投递（OnEnvelope）。
    ''' v13 实例快照与详情（Host.Instances）、游玩会话闭环（游戏启动后/游戏退出补时间戳、时长、崩溃与报告路径）、结构化页面切换（PluginPageChangeInfo / Host.CurrentPage）。
    ''' </summary>
    Public Const ApiVersionUi As Integer = 13

    ''' <summary>插件注册的全部自定义页面。</summary>
    Public ReadOnly PluginPages As New List(Of PluginPageInfo)
    ''' <summary>插件注册的全部标题栏入口。</summary>
    Public ReadOnly PluginNavItems As New List(Of PluginNavItem)
    ''' <summary>插件注册的全部设置项。</summary>
    Public ReadOnly PluginSettings As New List(Of PluginSetting)
    ''' <summary>实现了 IPclPluginEvents 的插件及其所属插件信息。</summary>
    Public ReadOnly PluginEventHandlers As New List(Of (Handler As IPclPluginEvents, Owner As PluginInfo))
    ''' <summary>实现了 IPclPluginLifecycle 的插件（v4：游戏退出 / 实例切换 / 主题变化）。</summary>
    Public ReadOnly PluginLifecycleHandlers As New List(Of (Handler As IPclPluginLifecycle, Owner As PluginInfo))
    ''' <summary>实现了 IPclPluginLink 的插件（v4：联机房间事件）。</summary>
    Public ReadOnly PluginLinkHandlers As New List(Of (Handler As IPclPluginLink, Owner As PluginInfo))
    ''' <summary>实现了 IPclPluginDownload 的插件（v4：下载事件）。</summary>
    Public ReadOnly PluginDownloadHandlers As New List(Of (Handler As IPclPluginDownload, Owner As PluginInfo))
    ''' <summary>实现了 IPclPluginClosing 的插件（v4：关闭前拦截）。</summary>
    Public ReadOnly PluginClosingHandlers As New List(Of (Handler As IPclPluginClosing, Owner As PluginInfo))
    ''' <summary>插件注册的主页卡片。</summary>
    Public ReadOnly PluginHomeCards As New List(Of PluginCardInfo)
    ''' <summary>插件注册的设置页卡片。</summary>
    Public ReadOnly PluginSettingsCards As New List(Of PluginCardInfo)
    ''' <summary>插件注册的状态栏小组件。</summary>
    Public ReadOnly PluginStatusWidgets As New List(Of PluginStatusWidget)

    ''' <summary>
    ''' 已发现的一个插件。
    ''' </summary>
    Public Class PluginInfo
        Public Id As String = ""
        Public Name As String = ""
        Public Version As String = ""
        Public Author As String = ""
        Public Description As String = ""
        ''' <summary>实现 IPclPlugin 的类型全名（可留空，表示按接口自动搜索）。</summary>
        Public EntryType As String = ""
        ''' <summary>DLL 文件名（相对插件文件夹）。</summary>
        Public DllName As String = ""
        Public Folder As String = ""
        Public HasDll As Boolean
        Public Enabled As Boolean
        Public Loaded As Boolean
        ''' <summary>加载/运行失败原因，空表示正常。</summary>
        Public [Error] As String = ""
        Public Instance As Object
        Public Host As PluginHost
        ''' <summary>插件声明的权限（net / files / args / ui / process）。空表示没有任何权限（fail-closed）。</summary>
        Public ReadOnly Permissions As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        ''' <summary>插件声明的依赖（其它插件的 id）。</summary>
        Public ReadOnly Dependencies As New List(Of String)
        ''' <summary>API v5：细化权限（permissions 写成对象时才有内容）。</summary>
        Public ReadOnly Detail As New PermissionDetail
        ''' <summary>API v5：plugin.json 里声明的 DLL 校验值（sha256 / sha256.dll），空表示不校验。</summary>
        Public DllSha256 As String = ""
        ''' <summary>API v5：插件要求的最低 API 版本（0 表示未声明）。</summary>
        Public MinApiVersion As Integer = 0
        ''' <summary>插件主页（可选）。</summary>
        Public Homepage As String = ""
        ''' <summary>插件许可证（可选）。</summary>
        Public License As String = ""
        ''' <summary>清单里声明的签名（可选；没有就视为未签名）。</summary>
        Public Signature As String = ""
        ''' <summary>更新检查地址（可选）：一个返回 {version,url,sha256,size} 的 JSON。</summary>
        Public UpdateUrl As String = ""
        ''' <summary>签名校验结果（未签名 / 有效 / 无效 / 未知发布者）。</summary>
        Public SignatureStatus As PluginSignatureStatus = PluginSignatureStatus.Unsigned
        ''' <summary>v10.6：v2 签名的文件清单（相对路径，正斜杠、小写）。空表示只有 v1 签名。</summary>
        Public ReadOnly SignedFiles As New List(Of String)
        ''' <summary>v10.6：v2 签名原文（plugin.json 的 signature2.sig）。</summary>
        Public Signature2 As String = ""
        ''' <summary>v10.6：加载期因依赖未被签名覆盖而降级（只拒绝该依赖，不拦整个插件）。</summary>
        Public Degraded As Boolean
        ''' <summary>v10.6：降级原因，供插件页显示。</summary>
        Public DegradedReason As String = ""
        ''' <summary>最近的事件/错误记录（最多 40 条，插件页可见）。</summary>
        Public ReadOnly Events As New List(Of String)
        ''' <summary>记录一条事件日志。</summary>
        Public Sub AddEvent(Text As String)
            Try
                SyncLock Events
                    Events.Add($"{Date.Now:HH:mm:ss} {Text}")
                    While Events.Count > 40
                        Events.RemoveAt(0)
                    End While
                End SyncLock
            Catch
                '忽略
            End Try
        End Sub
        ''' <summary>是否声明了某个权限。</summary>
        Public Function HasPermission(Name As String) As Boolean
            'v7.4（安全审计 V1）：没声明 permissions 的插件视为「没有任何权限」。
            '旧版的「不声明 = 全部放行」会让插件静默拿到所有能力，已移除。
            If Permissions.Count = 0 Then Return False
            Return Permissions.Contains(Name)
        End Function

        ''' <summary>没有该权限时抛统一的未授权异常（Host API 的统一入口）。</summary>
        Public Sub EnsurePermission(Name As String)
            If HasPermission(Name) Then Return
            AddEvent("调用了未授权的接口：" & Name)
            Throw New UnauthorizedAccessException($"插件 {DisplayName} 没有 {Name} 权限，请在清单里声明后重新启用")
        End Sub
        Public ReadOnly Property DisplayName As String
            Get
                Return If(String.IsNullOrWhiteSpace(Name), Id, Name)
            End Get
        End Property
        Public ReadOnly Property StatusText As String
            Get
                If IsPluginFused(Me) Then Return $"已熔断（连续失败 {FuseThreshold} 次，已自动禁用）：" & [Error]
                If Not String.IsNullOrEmpty([Error]) Then Return "加载失败：" & [Error]
                If Loaded Then Return "已启用并加载"
                If Enabled AndAlso Not HasDll Then Return "已启用（仅清单，未加载代码）"
                If Enabled Then Return "已启用（等待加载）"
                Return "已禁用"
            End Get
        End Property
    End Class

    ''' <summary>
    ''' 插件注册的一个自定义页面。
    ''' </summary>
    Public Class PluginPageInfo
        ''' <summary>页面 ID（插件内唯一）。</summary>
        Public Id As String = ""
        ''' <summary>页面标题，显示在标题栏与页首。</summary>
        Public Title As String = ""
        ''' <summary>标题栏图标 Path 数据（24x24 左右，可留空）。</summary>
        Public Icon As String = ""
        ''' <summary>页面工厂：返回要显示的用户控件（每次打开都会调用一次）。</summary>
        Public Factory As Func(Of FrameworkElement)
        Public Owner As PluginInfo
    End Class

    ''' <summary>
    ''' 插件注册的一个标题栏入口（可打开页面，或只执行一段代码）。
    ''' </summary>
    'v8：内置功能页（1=下载、2=联机）默认不随启动器提供，由插件调用 SetBuiltInPageEnabled 重新启用
    Private ReadOnly BuiltInPageEnabledIds As New HashSet(Of Integer)

    'v8：记录每个内置功能页是被哪个插件启用的；插件被禁用/卸载时按归属回收，避免标签残留
    Private ReadOnly BuiltInPageOwners As New Dictionary(Of Integer, String)

    ''' <summary>v8：某个内置功能页（1=下载、2=联机）当前是否已被插件启用；未启用时标签隐藏、页面不可达。</summary>
    Public Function IsBuiltInPageEnabled(Page As Integer) As Boolean
        If Page <> 1 AndAlso Page <> 2 Then Return True
        SyncLock BuiltInPageEnabledIds
            Return BuiltInPageEnabledIds.Contains(Page)
        End SyncLock
    End Function

    ''' <summary>v8：由插件启用/停用内置功能页（1=下载、2=联机）；停用后入口隐藏并回到启动页。</summary>
    Public Sub SetBuiltInPageEnabled(Page As Integer, Enabled As Boolean, Optional OwnerId As String = "")
        If Page <> 1 AndAlso Page <> 2 Then Return
        Dim Changed As Boolean
        SyncLock BuiltInPageEnabledIds
            If Enabled Then
                Changed = BuiltInPageEnabledIds.Add(Page)
                If Not String.IsNullOrWhiteSpace(OwnerId) Then BuiltInPageOwners(Page) = OwnerId
            Else
                Changed = BuiltInPageEnabledIds.Remove(Page)
                BuiltInPageOwners.Remove(Page)
            End If
        End SyncLock
        If Not Changed Then Return
        Logger.Info("plugins：内置功能页 " & Page & If(Enabled, " 已启用", " 已停用"))
        ModBase.RunInUi(Sub()
            If ModMain.FrmMain Is Nothing Then Return
            'v10.3：加载进行中不要在每次启用内置页时重建标题栏——重建会重置按下的导航按钮，
            '导致加载期间点「启动/设置」等入口没有反应。收尾由 FinishRefresh 统一刷新。
            If Not PluginRefreshBusy Then ModMain.FrmMain.RefreshPluginNav()
            PageSetupUI.PluginFeatureRefresh()
            If Not Enabled AndAlso CInt(ModMain.FrmMain.PageCurrent.Page) = Page Then
                ModMain.FrmMain.PageChange(New FormMain.PageStackData With {.Page = FormMain.PageType.Launch})
            End If
        End Sub)
    End Sub

    ''' <summary>v8：回收某个插件启用的全部内置功能页（插件被禁用、卸载或加载失败时调用）。</summary>
    Public Sub ReleaseBuiltInPages(OwnerId As String)
        If String.IsNullOrWhiteSpace(OwnerId) Then Return
        Dim Pages As New List(Of Integer)
        SyncLock BuiltInPageEnabledIds
            For Each Pair In BuiltInPageOwners
                If String.Equals(Pair.Value, OwnerId, StringComparison.OrdinalIgnoreCase) Then Pages.Add(Pair.Key)
            Next
        End SyncLock
        For Each Page In Pages
            Logger.Info("plugins：回收插件 " & OwnerId & " 启用的内置功能页 " & Page)
            SetBuiltInPageEnabled(Page, False)
        Next
    End Sub

    ''' <summary>v8：返回接管某个内置页面的插件入口下标（Slot：1=下载，2=联机），没有则 -1。</summary>
''' <summary>v8：某个槽位是否已被已加载的插件接管（接管后内置入口隐藏、内置页面改为插件页）。</summary>
    Public Function SlotClaimed(Slot As Integer) As Boolean
        Return SlotNavIndex(Slot) >= 0
    End Function

    Public Function SlotNavIndex(Slot As Integer) As Integer
        If Slot <= 0 Then Return -1
        For I As Integer = 0 To PluginNavItems.Count - 1
            Dim Item As PluginNavItem = PluginNavItems(I)
            If Item IsNot Nothing AndAlso Item.Slot = Slot AndAlso Item.Page IsNot Nothing Then Return I
        Next
        Return -1
    End Function

    Public Class PluginNavItem
        Public Text As String = ""
        Public Icon As String = ""
        ''' <summary>要打开的页面；为 Nothing 时点击只执行 Action。</summary>
        Public Page As PluginPageInfo
        ''' <summary>无页面时的点击动作。</summary>
        Public Action As Action
        Public Owner As PluginInfo
        ''' <summary>v8：槽位接管。0 = 普通入口；1 = 接管「下载」（隐藏内置入口）；2 = 接管「联机」（隐藏内置入口）。</summary>
        Public Slot As Integer = 0
        ''' <summary>v8：同槽位内的排序（数字小的靠前，预留）。</summary>
        Public Order As Integer = 0
        ''' <summary>v8：是否由内置插件注册（同一槽位内置优先，预留）。</summary>
        Public BuiltIn As Boolean = False
    End Class

    ''' <summary>插件设置项类型。</summary>
    Public Enum PluginSettingType
        [Boolean] = 0
        [Text] = 1
        ''' <summary>整数，范围由 MinValue / MaxValue 限定。</summary>
        [Number] = 2
        ''' <summary>下拉选择，候选项来自 Options。</summary>
        [Choice] = 3
    End Enum

    ''' <summary>
    ''' 插件注册的一个设置项（显示在插件页下方，值存 plugins.settings.json）。
    ''' </summary>
    Public Class PluginSetting
        Public Key As String = ""
        Public Title As String = ""
        Public Description As String = ""
        Public SettingType As PluginSettingType = PluginSettingType.Boolean
        Public DefaultValue As Object
        ''' <summary>Number 类型的最小值。</summary>
        Public MinValue As Integer = 0
        ''' <summary>Number 类型的最大值。</summary>
        Public MaxValue As Integer = 100
        ''' <summary>Choice 类型的候选项文本。</summary>
        Public Options As String() = New String() {}
        ''' <summary>值变化回调（新值）。</summary>
        Public Handler As Action(Of Object)
        Public Owner As PluginInfo
    End Class

    ''' <summary>
    ''' 启动游戏前后传给插件的信息。OnGameLaunching 阶段可以往 ExtraJvmArgs / ExtraGameArgs 里追加参数。
    ''' </summary>
    Public Class PluginLaunchInfo
        ''' <summary>要启动的版本名。</summary>
        Public Property InstanceName As String = ""
        ''' <summary>版本隔离目录。</summary>
        Public Property InstanceFolder As String = ""
        ''' <summary>启动器当前选择的玩家名。</summary>
        Public Property PlayerName As String = ""
        ''' <summary>追加到 JVM 参数区（mainClass 之前）的参数。</summary>
        Public ReadOnly Property ExtraJvmArgs As New List(Of String)
        ''' <summary>追加到游戏参数区末尾的参数。</summary>
        Public ReadOnly Property ExtraGameArgs As New List(Of String)
        ''' <summary>OnGameLaunched 阶段可读到进程 ID。</summary>
        Public Property ProcessId As Integer = -1
        ''' <summary>API v13：本次游玩会话唯一标识（启动时生成）。</summary>
        Public Property SessionId As String = ""
        ''' <summary>API v13：游戏进程实际启动时间（UTC）。</summary>
        Public Property LaunchTimeUtc As DateTime = DateTime.MinValue
        ''' <summary>API v13：游戏进程退出时间（UTC；未退出时为 DateTime.MinValue）。</summary>
        Public Property ExitTimeUtc As DateTime = DateTime.MinValue
        ''' <summary>API v13：游戏进程退出码（未退出或无法取得时为 -1）。</summary>
        Public Property ExitCode As Integer = -1
        ''' <summary>API v13：本次游玩持续时长（毫秒）。</summary>
        Public Property DurationMs As Long = 0
        ''' <summary>API v13：本次游玩是否检测到崩溃。</summary>
        Public Property Crashed As Boolean = False
        ''' <summary>API v13：检测到的崩溃报告路径（未崩溃或未找到时为空字符串）。</summary>
        Public Property CrashReportPath As String = ""
    End Class

    ''' <summary>
    ''' 当前发现的全部插件。
    ''' </summary>
    Public ReadOnly Plugins As New List(Of PluginInfo)

    ''' <summary>插件列表发生变化（安装、卸载、启用状态切换）后触发，供界面刷新计数与卡片。</summary>
    Public Event PluginsChanged()

    ''' <summary>
    ''' 最近一次扫描的错误（例如目录无法访问）。
    ''' </summary>
    Public ScanError As String = ""

    ''' <summary>是否已完成过一次扫描加载（供启动提示等待）。</summary>
    Public LoadDone As Boolean

    ''' <summary>
    ''' 扫描插件目录并（可选）加载已启用的插件。返回插件数量。
    ''' </summary>
    ''' <summary>
    ''' v5 兼容：旧版本用它刷新右下角的插件状态文字。
    ''' v6.4 起界面不再显示这段文字，这里保留为空实现，避免已编译的旧插件调用时报 MissingMethodException。
    ''' </summary>
    <Obsolete("v6.4 起不再需要调用：界面已不再显示插件状态文字。")>
    Public Sub RefreshStatusWidgets()
    End Sub
    ''' <summary>v10.3：插件 OnLoad 的最长等待时间（毫秒）。超过后本次不启用该插件，界面不再被拖住。</summary>
    Public Const PluginOnLoadTimeoutMs As Integer = 10000

    ''' <summary>v10.4：插件并行加载的最大并发数（同一依赖层内）。依赖关系仍然先加载被依赖者。</summary>
    Public Const PluginLoadParallelism As Integer = 4

    Private _RefreshBusy As Integer

    'v10.3：后台加载进行中又被要求启用插件时，记下来等这一轮结束后再补一轮加载
    Private _ReloadPending As Boolean
    Private ReadOnly _ReloadLock As New Object

    ''' <summary>v10.3：是否正在后台加载插件。供插件页显示「正在加载」占位。</summary>
    Public ReadOnly Property PluginRefreshBusy As Boolean
        Get
            Return System.Threading.Interlocked.CompareExchange(_RefreshBusy, 0, 0) = 1
        End Get
    End Property

    ''' <summary>v10.3：异步刷新完成（插件已全部加载完或已超时跳过）后在 UI 线程触发。</summary>
    Public Event PluginsLoaded()

    ''' <summary>
    ''' v10.3：异步刷新插件。扫描与卸载在当前线程完成（很快），插件加载与 OnLoad 放到后台线程，
    ''' 完成后回到 UI 线程触发 PluginsLoaded。已有一轮加载在进行时返回 False。
    ''' </summary>
    Public Function RefreshAsync(Optional LoadEnabled As Boolean = True) As Boolean
        If PluginRefreshBusy Then
            Logger.Info("plugins：已有一轮插件加载在进行，忽略本次刷新请求")
            Return False
        End If
        System.Threading.Interlocked.Exchange(_RefreshBusy, 1)
        Try
            RefreshScan()
        Catch
            System.Threading.Interlocked.Exchange(_RefreshBusy, 0)
            Throw
        End Try
        If Not LoadEnabled Then
            FinishRefresh()
            Return True
        End If
        Dim Worker As New System.Threading.Thread(
            Sub()
                Try
                    LoadPendingPlugins()
                Catch ex As Exception
                    'LoadPendingPlugins 内部已兜底，这里只做最后防线
                    ScanError = ex.GetBaseException().Message
                    Logger.Error(ex, "后台加载插件失败", LogBehavior.None)
                Finally
                    FinishRefresh()
                End Try
            End Sub, 8 * 1024 * 1024) With {.IsBackground = True, .Name = "PluginLoad"}
        Worker.SetApartmentState(System.Threading.ApartmentState.STA)
        Worker.Start()
        Return True
    End Function

    ''' <summary>扫描插件目录并重建 Plugins 列表；不加载 DLL，很快。</summary>
    Private Sub RefreshScan()
        UnloadAll()
        Plugins.Clear()
        ScanError = ""
        LoadDone = False
        Try
            Directory.CreateDirectory(PathPluginRoot)
            Dim EnabledIds = ReadEnabled()
            EnabledState.Clear()
            For Each Id In EnabledIds
                EnabledState.Add(Id)
            Next
            LoadFuseState()
            LoadTrustState()
            LoadTrustedPublishers()
            ApplyPendingUpdates()
            CleanUpOldDirectories(30)
            For Each Folder In Directory.GetDirectories(PathPluginRoot)
                '跳过导入用的临时目录与备份目录（以 . 开头）
                If IO.Path.GetFileName(Folder).StartsWith("."c) Then Continue For
                Dim Info = ReadManifest(Folder)
                If Info Is Nothing Then
                    If IO.File.Exists(Path.Combine(Folder, "plugin.json")) Then
                        Logger.Warn($"目录 {IO.Path.GetFileName(Folder)} 的 plugin.json 无法解析，已跳过。")
                    Else
                        Logger.Info($"目录 {IO.Path.GetFileName(Folder)} 里没有 plugin.json，已跳过（插件目录必须直接包含 plugin.json）。")
                    End If
                    Continue For
                End If
                Info.Enabled = EnabledIds.Contains(Info.Id.ToLowerInvariant())
                If Not Info.Enabled AndAlso String.IsNullOrEmpty(Info.[Error]) Then
                    Dim Fails As Integer = PluginFailCount(Info)
                    If Fails >= FuseThreshold Then Info.[Error] = $"上次会话连续失败 {Fails} 次，已自动禁用；确认修好后可在插件页重新启用（会重置计数）。"
                End If
                If Not Info.Enabled Then
                    Logger.Info($"插件 {Info.DisplayName}（{Info.Id}）默认未启用：到「插件」页点启用后才会加载，启用记录保存于 {PathEnabledFile}。")
                End If
                If String.IsNullOrEmpty(Info.Id) Then
                    Info.[Error] = "plugin.json 缺少 id"
                    Info.Enabled = False
                End If
                Plugins.Add(Info)
            Next
            'v7.6.3：目录已经不在了的插件，权限记录一并作废（手工删目录 / 卸载后重装都按新插件算）
            PruneTrustState()
            Dim DiscoveredCount As Integer = Plugins.Count
            Dim EnabledCount As Integer = Plugins.Where(Function(P) P.Enabled).Count
            Logger.Info($"扫描完成：共 {DiscoveredCount} 个插件，已启用 {EnabledCount} 个。")
        Catch ex As Exception
            ScanError = ex.Message
            Logger.Error(ex, "扫描插件目录失败", LogBehavior.None)
        End Try
    End Sub

    ''' <summary>按依赖顺序加载已启用的插件；同一依赖层内并行（最多 PluginLoadParallelism 个）。
    ''' 会执行插件 OnLoad，耗时不可控，允许在后台线程调用。</summary>
    Private Sub LoadPendingPlugins()
        Try
            Dim Pending = Plugins.Where(Function(P) P.Enabled AndAlso String.IsNullOrEmpty(P.[Error])).ToList()
            Dim Guard As Integer = 0
            Do While Pending.Count > 0 AndAlso Guard < 50
                Guard += 1
                Dim Progress As Boolean = False
                Dim Eligible As New List(Of PluginInfo)
                For Each Info In Pending.ToList()
                    Dim Missing As String = Nothing
                    Dim Blocked As Boolean = False
                    For Each DepRaw In Info.Dependencies
                        'API v6：支持 "其它插件id@>=1.2" 形式的版本约束
                        Dim AtPos As Integer = DepRaw.IndexOf("@"c)
                        Dim DepId As String = If(AtPos >= 0, DepRaw.Substring(0, AtPos).Trim(), DepRaw.Trim())
                        Dim DepConstraint As String = If(AtPos >= 0, DepRaw.Substring(AtPos + 1).Trim(), "")
                        Dim Dep = Plugins.FirstOrDefault(Function(P) String.Equals(P.Id, DepId, StringComparison.OrdinalIgnoreCase))
                        If Dep Is Nothing Then
                            Missing = DepRaw
                            Exit For
                        End If
                        If Not SatisfiesVersion(Dep.Version, DepConstraint) Then
                            Info.[Error] = $"依赖插件 {Dep.DisplayName} 的版本是 {If(Dep.Version, "未知")}，不满足要求 {DepConstraint}"
                            Missing = DepRaw
                            Exit For
                        End If
                        If Dep.Enabled AndAlso Not Dep.Loaded AndAlso Pending.Contains(Dep) Then
                            Blocked = True
                            Exit For
                        End If
                        If Dep.Enabled AndAlso Not String.IsNullOrEmpty(Dep.[Error]) Then
                            Missing = DepRaw
                            Exit For
                        End If
                    Next
                    If Missing IsNot Nothing Then
                        Info.[Error] = $"缺少依赖插件：{Missing}"
                        Pending.Remove(Info)
                        Progress = True
                    ElseIf Not Blocked Then
                        Eligible.Add(Info)
                    End If
                Next
                If Eligible.Count = 0 Then
                    If Progress Then Continue Do
                    For Each Info In Pending
                        Info.[Error] = "插件依赖存在循环或无法满足：" & String.Join("、", Info.Dependencies)
                    Next
                    Exit Do
                End If
                'v10.4：同一层内用最多 PluginLoadParallelism 个工作线程并行加载；
                '下一层等这一层全部结束（Loaded / 失败 / 超时）后再开始
                Dim Queue As New Queue(Of PluginInfo)(Eligible)
                If Eligible.Count > 1 Then Logger.Info($"plugins：并行加载 {Eligible.Count} 个插件（第 {Guard} 层，最多 {PluginLoadParallelism} 个并发）")
                Dim Workers As New List(Of System.Threading.Thread)
                For I As Integer = 1 To Math.Min(PluginLoadParallelism, Eligible.Count)
                    Dim Worker As New System.Threading.Thread(
                        Sub()
                            Do While True
                                Dim Target As PluginInfo = Nothing
                                SyncLock Queue
                                    If Queue.Count = 0 Then Exit Do
                                    Target = Queue.Dequeue()
                                End SyncLock
                                Try
                                    LoadOne(Target)
                                Catch ex As Exception
                                    Target.[Error] = ex.GetBaseException().Message
                                    Target.AddEvent("加载失败：" & ex.GetBaseException().Message)
                                    Logger.Error(ex, "并行加载插件失败：" & Target.DisplayName, LogBehavior.None)
                                End Try
                            Loop
                        End Sub, 2 * 1024 * 1024) With {.IsBackground = True, .Name = "PluginLoadWorker " & I}
                    Worker.SetApartmentState(System.Threading.ApartmentState.STA)
                    Workers.Add(Worker)
                Next
                For Each Worker In Workers
                    Worker.Start()
                Next
                For Each Worker In Workers
                    Worker.Join()
                Next
                For Each Info In Eligible
                    Pending.Remove(Info)
                Next
                Progress = True
            Loop
        Catch ex As Exception
            ScanError = ex.Message
            Logger.Error(ex, "加载插件失败", LogBehavior.None)
        End Try
    End Sub

    ''' <summary>插件加载收尾：回到 UI 线程启动热重载、写示例、提示风险，并通知插件页刷新。</summary>
    Private Sub FinishRefresh()
        ModBase.RunInUiWait(
            Sub()
                Try
                    StartWatcher()
                    WriteEnabledExample()
                    WarnRiskyPlugins()
                Catch ex As Exception
                    Logger.Warn(ex, "插件加载收尾失败")
                Finally
                    LoadDone = True
                    System.Threading.Interlocked.Exchange(_RefreshBusy, 0)
                End Try
                RaiseEvent PluginsLoaded()
                'v10.3：加载期间 SetBuiltInPageEnabled 会跳过入口刷新，收尾时统一补一次。
                '加载中反复重建标题栏会让按下的按钮被程序化重置，表现为“点击被吞”。
                Try
                    If ModMain.FrmMain IsNot Nothing Then ModMain.FrmMain.RefreshPluginNav()
                Catch ex As Exception
                    Logger.Warn(ex, "刷新插件入口失败")
                End Try
                '加载期间被要求启用的插件：这一轮结束后再补一轮（本轮 Pending 列表是开始时算好的）
                Dim Again As Boolean
                SyncLock _ReloadLock
                    Again = _ReloadPending
                    _ReloadPending = False
                End SyncLock
                If Again Then RefreshAsync(True)
            End Sub)
    End Sub

    ''' <summary>同步刷新插件（兼容旧调用）：扫描 + 加载都在当前线程完成；插件 OnLoad 仍带超时。
    ''' 与 RefreshAsync 共用忙标志，避免后台加载期间重复扫描/卸载。</summary>
    Public Function Refresh(Optional LoadEnabled As Boolean = True) As Integer
        If PluginRefreshBusy Then
            Logger.Info("plugins：已有一轮插件加载在进行，忽略本次同步刷新请求")
            Return Plugins.Count
        End If
        System.Threading.Interlocked.Exchange(_RefreshBusy, 1)
        Try
            RefreshScan()
            If LoadEnabled Then LoadPendingPlugins()
        Finally
            FinishRefresh()
        End Try
        Return Plugins.Count
    End Function

    ''' <summary>
    ''' 启动加载完成后，只有插件出问题时才在左下角提示（正常加载不打扰）。
    ''' </summary>
    Public Sub WarnFailed()
        Dim Failed As New List(Of String)
        For Each Info In Plugins
            If Info.Enabled AndAlso Not String.IsNullOrEmpty(Info.[Error]) Then Failed.Add(Info.DisplayName)
        Next
        If Failed.Count = 0 Then Return
        Dim Message As String = $"有 {Failed.Count} 个插件加载失败：{String.Join("、", Failed)}，详见插件页。"
        Try
            RunInUi(Sub() ModMain.Hint(Message, HintType.Red, True))
        Catch ex As Exception
            Logger.Error(ex, "提示插件失败信息时出错", LogBehavior.None)
        End Try
    End Sub

    Private RiskWarnShown As Boolean

    ''' <summary>
    ''' v7.2：启动时只对「已启用、声明了高风险权限」的插件弹一次醒目风险提示（v7.4 起不受「不再提醒」影响）。
    ''' 中风险不参与启动检查——它只在启用那一刻用黄色窗提醒（见 PagePlugin），避免每次开启动器都被打扰。
    ''' 取消时把这些插件就地禁用，避免高风险权限继续生效。
    ''' </summary>
    Public Sub WarnRiskyPlugins()
        If RiskWarnShown Then Return
        RiskWarnShown = True
        Try
            'v7.4（安全审计 V5）：「不再提醒」只对启用时的确认框生效，高风险插件每次启动都要再确认一次
            Dim Risky = Plugins.Where(Function(P) P.Enabled AndAlso HighestPermissionRisk(P) >= 2).ToList()
            If Risky.Count = 0 Then Return
            Dim Lines As New List(Of String)
            Lines.Add("以下插件已启用，并声明了高风险权限：")
            Lines.Add("")
            For Each Info In Risky
                Lines.Add($"【{Info.DisplayName}】 v{Info.Version}")
                For Each Perm In Info.Permissions.Where(Function(X) PermissionRisk(X) >= 2).OrderBy(Function(X) X)
                    Lines.Add("  · " & Perm & "：" & DescribePermission(Perm))
                    Dim Cons = PermissionConsequence(Perm)
                    If Not String.IsNullOrEmpty(Cons) Then Lines.Add("      可能的后果：" & Cons)
                Next
                Lines.Add("")
            Next
            Lines.Add("如果你不完全信任这些插件的来源，请点击「取消」，它们会被自动禁用。")
            Dim Choice As Integer = 0
            ModBase.RunInUiWait(Sub() Choice = ModMain.MyMsgBox(String.Join(vbCrLf, Lines), "插件高风险权限提示", "我已了解风险，并愿意继续", "取消", WarnLevel:=2))
            If Choice = 2 Then
                For Each Info In Risky
                    Try
                        SetEnabled(Info, False)
                    Catch ex As Exception
                        Logger.Error(ex, "禁用声明了风险权限的插件失败：" & Info.DisplayName, LogBehavior.None)
                    End Try
                Next
                ModMain.Hint("已禁用声明了高风险权限的插件", HintType.Blue, True)
            End If
        Catch ex As Exception
            Logger.Error(ex, "显示插件风险提示失败", LogBehavior.None)
        End Try
    End Sub

    ' ================= API v6 第二梯队：崩溃熔断 =================

    ''' <summary>同一个插件连续失败多少次后自动禁用（熔断）。</summary>
    Public Const FuseThreshold As Integer = 3

    Private ReadOnly FuseLock As New Object
    Private ReadOnly FuseCounts As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)

    ''' <summary>插件当前的连续失败次数。</summary>
    Public Function PluginFailCount(Info As PluginInfo) As Integer
        If Info Is Nothing Then Return 0
        SyncLock FuseLock
            Dim Count As Integer = 0
            If FuseCounts.TryGetValue(Info.Id, Count) Then Return Count
        End SyncLock
        Return 0
    End Function

    ''' <summary>插件是否已经因为连续失败被自动禁用。</summary>
    Public Function IsPluginFused(Info As PluginInfo) As Boolean
        If Info Is Nothing Then Return False
        Return Not Info.Enabled AndAlso PluginFailCount(Info) >= FuseThreshold
    End Function

    ''' <summary>把插件的连续失败计数清零（用户重新启用时调用）。</summary>
    Public Sub ResetPluginFailures(Info As PluginInfo)
        If Info Is Nothing Then Return
        SyncLock FuseLock
            FuseCounts.Remove(Info.Id)
        End SyncLock
        SaveFuseState()
    End Sub

    ''' <summary>把失败计数写进 Plugins\fuse.json，重启后仍能看到「上次失败 N 次 / 已熔断」。</summary>
    Private Sub SaveFuseState()
        Try
            Dim Root As New JObject
            SyncLock FuseLock
                For Each Pair In FuseCounts
                    If Pair.Value <= 0 Then Continue For
                    Root(Pair.Key) = Pair.Value
                Next
            End SyncLock
            IO.Directory.CreateDirectory(PathPluginRoot)
            IO.File.WriteAllText(PathFuseFile, Root.ToString(Formatting.Indented), New Text.UTF8Encoding(False))
        Catch ex As Exception
            Logger.Error(ex, "保存插件失败计数失败", LogBehavior.None)
        End Try
    End Sub

    ''' <summary>启动时读取上次的失败计数。</summary>
    Private Sub LoadFuseState()
        Try
            If Not IO.File.Exists(PathFuseFile) Then Return
            Dim Root As JObject = JObject.Parse(IO.File.ReadAllText(PathFuseFile))
            SyncLock FuseLock
                FuseCounts.Clear()
                For Each Prop As JProperty In Root.Properties()
                    Dim Value As Integer = 0
                    If Integer.TryParse(Prop.Value.ToString(), Value) AndAlso Value > 0 Then FuseCounts(Prop.Name) = Value
                Next
            End SyncLock
        Catch ex As Exception
            Logger.Error(ex, "读取插件失败计数失败", LogBehavior.None)
        End Try
    End Sub
    ''' <summary>
    ''' 记录一次插件失败（加载、事件处理、界面回调都算）。
    ''' 连续失败达到 FuseThreshold 次时自动禁用该插件并弹出提示，返回 True 表示这一次刚好熔断。
    ''' </summary>
    Public Function NotePluginFailure(Info As PluginInfo, Where As String, Ex As Exception) As Boolean
        If Info Is Nothing Then Return False
        Dim Reason As String = If(Ex Is Nothing, "", If(Ex.GetBaseException().Message, Ex.Message))
        Dim Count As Integer
        SyncLock FuseLock
            FuseCounts.TryGetValue(Info.Id, Count)
            Count += 1
            FuseCounts(Info.Id) = Count
        End SyncLock
        Info.AddEvent($"失败 {Count}/{FuseThreshold}（{Where}）：{Reason}")
        SaveFuseState()
        PluginDevLog.Warn(Info.DisplayName, $"失败 {Count}/{FuseThreshold}（{Where}）：{Reason}")
        Try
            Logger.Error(If(Ex, New Exception(Reason)), $"插件失败（{Where}）{Count}/{FuseThreshold}：{Info.DisplayName}", LogBehavior.None)
        Catch
            '日志失败不影响熔断
        End Try
        If Count < FuseThreshold Then Return False
        '连续失败达到阈值：熔断
        Info.[Error] = $"连续 {Count} 次出错，已自动禁用（最近一次：{Where}）：{Reason}"
        Info.AddEvent("已熔断：连续失败达到阈值，插件被自动禁用")
        Try
            SetEnabled(Info, False)
        Catch exc As Exception
            Logger.Error(exc, "熔断插件时出错：" & Info.DisplayName, LogBehavior.None)
        End Try
        Try
            RunInUi(Sub() ModMain.Hint($"插件「{Info.DisplayName}」连续出错 {Count} 次，已自动禁用；可在插件页重新启用。", HintType.Red, True))
        Catch exc As Exception
            Logger.Error(exc, "提示插件熔断时出错", LogBehavior.None)
        End Try
        Return True
    End Function
    ''' <summary>
    ''' API v6.2：统一的插件调用隔离。插件提供的任何回调（事件、界面、任务、扩展点）都从这里过一遍：
    ''' 抛异常只会记一次失败并计入熔断计数，不会把异常抛回启动器主流程。
    ''' </summary>
    Public Function GuardCall(Info As PluginInfo, Where As String, Work As Action) As Boolean
        If Info Is Nothing OrElse Work Is Nothing Then Return False
        Try
            Work()
            Return True
        Catch ex As Exception
            NotePluginFailure(Info, Where, ex)
            Return False
        End Try
    End Function

    ''' <summary>API v6.2：带返回值的插件调用隔离；失败时返回 Fallback。</summary>
    Public Function GuardCall(Of T)(Info As PluginInfo, Where As String, Work As Func(Of T), Optional Fallback As T = Nothing) As T
        If Info Is Nothing OrElse Work Is Nothing Then Return Fallback
        Try
            Return Work()
        Catch ex As Exception
            NotePluginFailure(Info, Where, ex)
            Return Fallback
        End Try
    End Function

    ''' <summary>API v10：带超时的插件钩子调用。钩子跑在独立任务上，超时只记一次事件并继续，不阻塞主流程。</summary>
    Friend Function GuardCallTimed(Info As PluginInfo, Where As String, Work As Action, TimeoutMs As Integer) As Boolean
        If Info Is Nothing OrElse Work Is Nothing Then Return False
        Try
            Dim HookTask = System.Threading.Tasks.Task.Run(Sub() Work())
            If HookTask.Wait(TimeoutMs) Then Return True
            Info.AddEvent(Where & " 超过 " & TimeoutMs & " ms 未返回，已跳过等待")
            Logger.Warn($"[Plugin] 插件 {Info.Id} 的 {Where} 超过 {TimeoutMs} ms 未返回，已跳过等待")
            Return False
        Catch ex As AggregateException
            NotePluginFailure(Info, Where, If(ex.InnerException, ex))
            Return False
        Catch ex As Exception
            NotePluginFailure(Info, Where, ex)
            Return False
        End Try
    End Function
    ''' <summary>
    ''' 加载单个插件。
    ''' </summary>
    Public Sub LoadOne(Info As PluginInfo)
        If Info Is Nothing OrElse Info.Loaded Then Return
        Info.[Error] = ""
        Try
            If Not Info.HasDll Then
                '纯清单插件：没有实现代码，仅作为功能声明展示
                Info.Loaded = False
                Return
            End If
            'v7.4（安全审计 V8）：签名校验为「无效」时说明有人在签名后改过文件，直接拒绝加载
            If Info.SignatureStatus = PluginSignatureStatus.Invalid Then
                Info.[Error] = "签名校验失败：文件在签名之后被修改过，已拒绝加载（可删除 signature 字段后重新导入）"
                Info.AddEvent("加载失败：签名无效")
                Return
            End If
            'v7.4（安全审计 V9）：dll 只能是插件目录里的文件名，禁止 ..\..\ 之类穿越
            Dim DllNameCandidate = If(String.IsNullOrEmpty(Info.DllName), Info.Id & ".dll", Info.DllName)
            If DllNameCandidate.Contains("\") OrElse DllNameCandidate.Contains("/") OrElse DllNameCandidate.Contains("..") OrElse DllNameCandidate.IndexOfAny(IO.Path.GetInvalidFileNameChars()) >= 0 Then
                Info.[Error] = "plugin.json 的 dll 字段不合法（只能是文件名）：" & Info.DllName
                Info.AddEvent("加载失败：dll 字段不合法")
                Return
            End If
            Dim DllPath = Path.Combine(Info.Folder, DllNameCandidate)
            Dim PluginRoot = IO.Path.GetFullPath(Info.Folder).TrimEnd("\"c) & "\"
            If Not IO.Path.GetFullPath(DllPath).StartsWith(PluginRoot, StringComparison.OrdinalIgnoreCase) Then
                Info.[Error] = "plugin.json 的 dll 字段指向了插件目录之外，已拒绝加载"
                Info.AddEvent("加载失败：dll 越界")
                Return
            End If
            If Not File.Exists(DllPath) Then
                Info.[Error] = "找不到 DLL：" & DllPath
                Return
            End If
            If Info.MinApiVersion > ApiVersionUi Then
                Info.[Error] = $"插件要求 API v{Info.MinApiVersion}，本启动器最高支持 v{ApiVersionUi}，请更新启动器后再用"
                Info.AddEvent(Info.[Error])
                Return
            End If
            If Not String.IsNullOrWhiteSpace(Info.DllSha256) Then
                Dim ActualHash = Sha256OfFile(DllPath)
                If String.IsNullOrEmpty(ActualHash) Then
                    'v7.4（安全审计 V9）：算不出哈希时不能静默跳过校验
                    Info.[Error] = "DLL 校验失败：无法读取文件计算 sha256，已拒绝加载"
                    Info.AddEvent("校验失败：无法计算 sha256")
                    Return
                End If
                If Not String.Equals(ActualHash, Info.DllSha256, StringComparison.OrdinalIgnoreCase) Then
                    Dim Want = Info.DllSha256.Substring(0, Math.Min(12, Info.DllSha256.Length))
                    Dim Got = ActualHash.Substring(0, Math.Min(12, ActualHash.Length))
                    Info.[Error] = "DLL 校验失败：sha256 与 plugin.json 不一致，已拒绝加载（文件可能损坏或被替换）"
                    Info.AddEvent($"校验失败：清单 {Want}…，实际 {Got}…")
                    Return
                End If
            End If
            'v7.5（安全审计 3.8 R10）：按字节流加载，两个插件用同名 DLL 时不再共享同一份程序集
            EnsurePluginResolver()
            Dim Asm As Reflection.Assembly
            Try
                Asm = Reflection.Assembly.Load(IO.File.ReadAllBytes(DllPath))
                'v10.6：记住入口程序集属于哪个插件目录，供依赖解析做作用域与签名覆盖检查
                SyncLock PluginAssemblyFolders
                    PluginAssemblyFolders(Asm) = IO.Path.GetFullPath(Info.Folder)
                End SyncLock
            Catch ex As Exception
                Info.[Error] = "加载失败：" & ex.GetBaseException().Message
                Info.AddEvent("加载失败：" & ex.GetBaseException().Message)
                Logger.Warn(ex, "插件加载失败：" & Info.DisplayName)
                Return
            End Try
            Dim Type As Type = Nothing
            If Not String.IsNullOrEmpty(Info.EntryType) Then Type = Asm.GetType(Info.EntryType, False, True)
            If Type Is Nothing Then
                For Each T In Asm.GetTypes()
                    If T.IsClass AndAlso Not T.IsAbstract AndAlso GetType(IPclPlugin).IsAssignableFrom(T) Then
                        Type = T
                        Exit For
                    End If
                Next
            End If
            If Type Is Nothing OrElse Not GetType(IPclPlugin).IsAssignableFrom(Type) Then
                Info.[Error] = "DLL 中没有实现 IPclPlugin 的类型"
                Return
            End If
            Info.Host = New PluginHost(Info)
            Info.Instance = Activator.CreateInstance(Type)
            'v10.3：OnLoad 放到独立 STA 线程并限时等待，插件卡住时不再拖死启动器
            '本地引用不随 Info.Instance 被并发清空而丢失，保证禁用竞态下也能回收实例
            Dim LoadedInstance As IPclPlugin = CType(Info.Instance, IPclPlugin)
            Dim OnLoadError As Exception = Nothing
            Dim OnLoadThread As New System.Threading.Thread(
                Sub()
                    Try
                        LoadedInstance.OnLoad(Info.Host)
                    Catch ex As Exception
                        OnLoadError = ex
                    End Try
                End Sub, 2 * 1024 * 1024) With {.IsBackground = True, .Name = "PluginOnLoad " & Info.Id}
            OnLoadThread.SetApartmentState(System.Threading.ApartmentState.STA)
            OnLoadThread.Start()
            If Not OnLoadThread.Join(PluginOnLoadTimeoutMs) Then
                Info.Loaded = False
                Info.[Error] = $"OnLoad 超过 {PluginOnLoadTimeoutMs \ 1000} 秒没有返回，本次已跳过该插件（插件若仍在后台运行，可重启启动器后重试）"
                Info.AddEvent($"加载超时：OnLoad 超过 {PluginOnLoadTimeoutMs \ 1000} 秒")
                Logger.Warn($"[插件 {Info.DisplayName}] OnLoad 超时（>{PluginOnLoadTimeoutMs}ms），已跳过")
                PluginDevLog.Warn(Info.DisplayName, $"OnLoad 超时（>{PluginOnLoadTimeoutMs}ms），已跳过")
                Return
            End If
            If OnLoadError IsNot Nothing Then Throw OnLoadError
            '加载期间用户可能已经把它禁用：不要登记成已加载，直接回收实例
            If Not Info.Enabled Then
                If LoadedInstance IsNot Nothing Then
                    Try
                        LoadedInstance.OnUnload()
                    Catch ex As Exception
                        Logger.Warn(ex, "回收已禁用插件的实例失败：" & Info.DisplayName)
                    End Try
                End If
                Return
            End If
            '加载完成后的登记工作回到 UI 线程：插件页可能正在读取这些列表，避免并发修改
            ModBase.RunInUiWait(
                Sub()
                    If Not Info.Enabled Then '排队期间又被禁用
                        If LoadedInstance IsNot Nothing Then
                            Try
                                LoadedInstance.OnUnload()
                            Catch ex As Exception
                                Logger.Warn(ex, "回收已禁用插件的实例失败：" & Info.DisplayName)
                            End Try
                        End If
                        Return
                    End If
                    Info.Loaded = True
                    Info.Host.Log("插件已加载")
                    Info.AddEvent("已加载（API v" & ApiVersionUi & "）")
                    CollectUi(Info)
                    '注册 v4 事件接口
                    If TypeOf Info.Instance Is IPclPluginLifecycle Then PluginLifecycleHandlers.Add((CType(Info.Instance, IPclPluginLifecycle), Info))
                    If TypeOf Info.Instance Is IPclPluginLink Then PluginLinkHandlers.Add((CType(Info.Instance, IPclPluginLink), Info))
                    If TypeOf Info.Instance Is IPclPluginDownload Then PluginDownloadHandlers.Add((CType(Info.Instance, IPclPluginDownload), Info))
                    If TypeOf Info.Instance Is IPclPluginClosing Then PluginClosingHandlers.Add((CType(Info.Instance, IPclPluginClosing), Info))
                    ' 加载成功说明这次是好的：清掉上次会话留下的失败计数与熔断提示，避免卡片一直挂着「重置失败计数」
                    ResetPluginFailures(Info)
                    If Not String.IsNullOrEmpty(Info.[Error]) AndAlso
                       (Info.[Error].StartsWith("已熔断", StringComparison.Ordinal) OrElse Info.[Error].StartsWith("上次会话连续失败", StringComparison.Ordinal)) Then
                        Info.[Error] = ""
                    End If
                End Sub)
        Catch ex As Exception
            Info.[Error] = ex.GetBaseException().Message
            Info.AddEvent("加载失败：" & ex.GetBaseException().Message)
            Logger.Error(ex, "加载插件失败：" & Info.DisplayName, LogBehavior.None)
            NotePluginFailure(Info, "加载", ex) '连续失败会自动熔断
        End Try
    End Sub

    ''' <summary>插件签名状态（v6.5）。</summary>
    Public Enum PluginSignatureStatus
        Unsigned = 0
        Signed = 1
        Invalid = 2
        UnknownPublisher = 3
        ''' <summary>v10.6：入口签名有效，但某个依赖 DLL 不在签名清单里，已拒绝加载该依赖（插件本身仍可运行）。</summary>
        Degraded = 4
    End Enum

    Private PendingApplied As Boolean
    Private ReadOnly TrustedPublishers As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)

    ''' <summary>把 .pending 里等待生效的插件换入正式目录（启动时调用一次，此时还没有插件被加载）。</summary>
    Private Sub ApplyPendingUpdates()
        If PendingApplied Then Return
        PendingApplied = True
        If Not IO.Directory.Exists(PathPendingRoot) Then Return
        '有插件已加载时不动目录，避免把正在使用的文件挪走
        If Plugins.Any(Function(P) P.Loaded) Then Return
        For Each PendingDir In IO.Directory.GetDirectories(PathPendingRoot)
            Dim Info = ReadManifest(PendingDir)
            If Info Is Nothing OrElse String.IsNullOrWhiteSpace(Info.Id) Then
                Logger.Warn($"待生效插件 {IO.Path.GetFileName(PendingDir)} 的清单无效，已跳过（不会动插件目录）")
                Continue For
            End If
            Dim Target = IO.Path.Combine(PathPluginRoot, Info.Id)
            Dim Existing = IO.Directory.Exists(Target)
            Dim OldFingerprint As String = ""
            If Existing Then
                'v7.5（安全审计 3.8 R3）：先记住旧清单的权限指纹，替换后比对
                Try
                    Dim OldInfo = ReadManifest(Target)
                    If OldInfo IsNot Nothing Then OldFingerprint = PermissionFingerprint(OldInfo)
                Catch ex As Exception
                    Logger.Warn($"待生效插件 {Info.Id} 无法读取旧清单指纹：{ex.GetBaseException().Message}")
                End Try
            End If
            If Existing Then
                Dim Backup = IO.Path.Combine(PathBackupRoot, Info.Id & "-" & Date.Now.ToString("yyyyMMdd-HHmmss"))
                IO.Directory.CreateDirectory(PathBackupRoot)
                Try
                    IO.Directory.Move(Target, Backup)
                Catch ex As Exception
                    Logger.Warn($"待生效插件 {Info.Id} 无法替换旧目录：{ex.GetBaseException().Message}")
                    Continue For
                End Try
            End If
            Try
                IO.Directory.Move(PendingDir, Target)
                Logger.Info($"待生效插件已替换：{Info.DisplayName}（{Info.Id}）v{Info.Version}")
                'v7.5（安全审计 3.8 R3）：权限清单变了就不能沿用旧的启用状态，否则扩权会在重启后静默生效
                Dim NewFingerprint = PermissionFingerprint(Info)
                If OldFingerprint <> "" AndAlso Not String.Equals(OldFingerprint, NewFingerprint, StringComparison.Ordinal) Then
                    EnabledState.Remove(Info.Id)
                    WriteEnabled()
                    Logger.Warn($"待生效插件 {Info.DisplayName}（{Info.Id}）的权限清单有变化，已自动停用，需用户重新确认")
                    ModMain.Hint($"{Info.DisplayName} 更新后权限有变化，已自动停用，请在插件页重新确认", HintType.Blue)
                End If
            Catch ex As Exception
                Logger.Warn($"待生效插件 {Info.Id} 写入失败：{ex.GetBaseException().Message}")
            End Try
        Next
        Try
            If Not IO.Directory.EnumerateFileSystemEntries(PathPendingRoot).Any() Then IO.Directory.Delete(PathPendingRoot)
        Catch
        End Try
    End Sub

    ''' <summary>插件正在运行时无法直接覆盖（程序集占着 DLL），先放到 .pending，下次启动换入。</summary>
    Private Function StagePendingUpdate(TempRoot As String, Info As PluginInfo, Existing As PluginInfo) As PluginImportResult
        Try
            IO.Directory.CreateDirectory(PathPendingRoot)
            Dim StageDir = IO.Path.Combine(PathPendingRoot, Info.Id)
            If IO.Directory.Exists(StageDir) Then IO.Directory.Delete(StageDir, True)
            IO.Directory.Move(TempRoot, StageDir)
            Logger.Info($"插件 {Info.DisplayName}（{Info.Id}）v{Info.Version} 已放入待生效队列，重启后替换 v{Existing.Version}")
            RaisePluginInstalled(Info)
            Return New PluginImportResult With {
                .Success = True,
                .NeedRestart = True,
                .PluginId = Info.Id,
                .PluginName = Info.DisplayName,
                .Version = Info.Version,
                .Folder = StageDir,
                .Upgraded = True,
                .Message = "NEED_RESTART"
            }
        Catch ex As Exception
            Return ImportFail("ERR_WRITE_FAILED", "写入待生效目录失败：" & ex.GetBaseException().Message)
        End Try
    End Function

    ''' <summary>清理 .trash / .backup 中超过保留天数的目录，以及空的 .tmp。</summary>
    Public Function CleanUpOldDirectories(Optional Days As Integer = 30) As Integer
        Dim Removed = 0
        Dim Deadline = Date.Now.AddDays(-Days)
        For Each Root In {PathTrashRoot, PathBackupRoot}
            If Not IO.Directory.Exists(Root) Then Continue For
            For Each PendingDir In IO.Directory.GetDirectories(Root)
                Try
                    If IO.Directory.GetLastWriteTime(PendingDir) < Deadline Then
                        'v7.3：.trash / .backup 里可能是用户想找回的插件目录，过期清理也走回收站
                        MeloongCore.DirectoryUtils.Delete(PendingDir, True)
                        Removed += 1
                    End If
                Catch
                End Try
            Next
        Next
        Dim TempRoot = IO.Path.Combine(PathPluginRoot, ".tmp")
        Try
            If IO.Directory.Exists(TempRoot) Then
                For Each PendingDir In IO.Directory.GetDirectories(TempRoot)
                    Try
                        If IO.Directory.GetLastWriteTime(PendingDir) < Deadline Then
                            IO.Directory.Delete(PendingDir, True)
                            Removed += 1
                        End If
                    Catch
                    End Try
                Next
                If Not IO.Directory.EnumerateFileSystemEntries(TempRoot).Any() Then IO.Directory.Delete(TempRoot)
            End If
        Catch
        End Try
        If Removed > 0 Then Logger.Info($"已清理 {Removed} 个插件临时目录（.trash / .backup / .tmp，保留 {Days} 天）")
        Return Removed
    End Function

    ''' <summary>
    ''' 回滚点是否属于这个插件：优先看目录名前缀（v7.6 起统一用插件 id 命名），
    ''' 旧版本按导入时的目录名命名，所以再退一步读备份里的 plugin.json。
    ''' </summary>
    Private Function BackupFolderMatches(Dir As String, Id As String) As Boolean
        Dim Name = IO.Path.GetFileName(Dir)
        If Name.StartsWith(Id & "-", StringComparison.OrdinalIgnoreCase) Then Return True
        Try
            Dim Manifest = IO.Path.Combine(Dir, "plugin.json")
            If Not IO.File.Exists(Manifest) Then Return False
            Dim Json = JObject.Parse(IO.File.ReadAllText(Manifest, Encoding.UTF8))
            Dim IdValue = If(Json("id"), "").ToString()
            Return String.Equals(IdValue, Id, StringComparison.OrdinalIgnoreCase)
        Catch
            Return False
        End Try
    End Function

    ''' <summary>某个插件的回滚点（.backup 下的目录，按时间从新到旧）。</summary>
    Private Function BackupFoldersFor(Id As String) As List(Of String)
        Dim Result As New List(Of String)
        If String.IsNullOrWhiteSpace(Id) OrElse Not IO.Directory.Exists(PathBackupRoot) Then Return Result
        Try
            For Each PendingDir In IO.Directory.GetDirectories(PathBackupRoot)
                If BackupFolderMatches(PendingDir, Id) Then Result.Add(PendingDir)
            Next
            Result.Sort(Function(A, B) String.CompareOrdinal(B, A))
        Catch
        End Try
        Return Result
    End Function

    ''' <summary>是否有可回滚的上一版。</summary>
    Public Function HasBackup(Id As String) As Boolean
        Return BackupFoldersFor(Id).Count > 0
    End Function

    ''' <summary>回滚到上一个版本：当前目录进 .trash，最近的备份移回原位。需要重启生效。</summary>
    Public Function RollbackPlugin(Id As String) As Boolean
        Dim Info = FindPluginById(Id)
        If Info Is Nothing Then Return False
        Dim Backups = BackupFoldersFor(Info.Id)
        If Backups.Count = 0 Then Return False
        Try
            Dim BackupDir = Backups(0)
            If Info.Loaded Then
                ' 程序集已加载、DLL 被占用，无法移动目录：排队到下次启动换入
                IO.Directory.CreateDirectory(PathPendingRoot)
                Dim StageDir = IO.Path.Combine(PathPendingRoot, Info.Id)
                If IO.Directory.Exists(StageDir) Then IO.Directory.Delete(StageDir, True)
                CopyFolder(BackupDir, StageDir)
                Logger.Info($"插件 {Info.DisplayName}（{Info.Id}）已安排回滚到 {IO.Path.GetFileName(BackupDir)}，重启启动器后生效")
                Return True
            End If
            SetEnabled(Info, False)
            Dim Trash = IO.Path.Combine(PathTrashRoot, Info.Id & "-" & Date.Now.ToString("yyyyMMdd-HHmmss"))
            IO.Directory.CreateDirectory(PathTrashRoot)
            IO.Directory.Move(Info.Folder, Trash)
            IO.Directory.Move(BackupDir, Info.Folder)
            Refresh(False)
            Logger.Info($"插件 {Info.DisplayName}（{Info.Id}）已回滚到 {IO.Path.GetFileName(BackupDir)}，重启后生效")
            Return True
        Catch ex As Exception
            Logger.Warn($"插件 {Info.Id} 回滚失败：{ex.GetBaseException().Message}")
            Return False
        End Try
    End Function

    ''' <summary>递归复制目录（回滚排队用）。</summary>
    Private Sub CopyFolder(SourceDir As String, TargetDir As String)
        IO.Directory.CreateDirectory(TargetDir)
        For Each F In IO.Directory.GetFiles(SourceDir)
            IO.File.Copy(F, IO.Path.Combine(TargetDir, IO.Path.GetFileName(F)), True)
        Next
        For Each D In IO.Directory.GetDirectories(SourceDir)
            CopyFolder(D, IO.Path.Combine(TargetDir, IO.Path.GetFileName(D)))
        Next
    End Sub
    ''' <summary>内置默认发布者公钥（与仓库 tools\publishers.json 同步）；首次运行没有 Plugins\publishers.json 时自动写入，换机后签名不会全部退化成未知发布者。</summary>
    Private Const DefaultPublishersJson As String = "{""Badqf"":""MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE29YZGZhIulMOa0yIXjz7ZQg/BAAS85oSBwCYts8h+wumv/vAQsT3Q5usZqzQZDf+Dw/gLm+bcPzsDkb8aJ0S4g==""}"
    ''' <summary>读取本地发布者公钥表（Plugins\publishers.json：{"发布者名":"base64(SPKI DER)"}）。</summary>
    Private Sub LoadTrustedPublishers()
        TrustedPublishers.Clear()
        Try
            If Not IO.File.Exists(PathPublishersFile) Then
                'v10.6（3.10.8）：首次运行落盘内置公钥，避免换机后已签名插件全部变成未知发布者
                Try
                    IO.Directory.CreateDirectory(PathPluginRoot)
                    IO.File.WriteAllText(PathPublishersFile, DefaultPublishersJson, New Text.UTF8Encoding(False))
                Catch ex As Exception
                    Logger.Warn("写入默认插件发布者公钥失败：" & ex.GetBaseException().Message)
                End Try
            End If
            If Not IO.File.Exists(PathPublishersFile) Then Return
            Dim Json = JObject.Parse(IO.File.ReadAllText(PathPublishersFile, Encoding.UTF8))
            For Each Prop In Json.Properties()
                Dim Value = If(Prop.Value, "").ToString().Trim()
                If Value <> "" Then TrustedPublishers(Prop.Name.Trim()) = Value
            Next
        Catch ex As Exception
            Logger.Warn("读取插件发布者公钥失败：" & ex.GetBaseException().Message)
        End Try
    End Sub

    ''' <summary>校验签名：signature = base64(ECDSA-P256-SHA256(id\nversion\ndllSha256))，公钥来自 publishers.json。</summary>
    ''' <summary>把 SPKI DER 的 P-256 公钥转成 ECDsa（.NET Framework 没有 ImportSubjectPublicKeyInfo）。</summary>
    Private Function ImportP256PublicKey(Der As Byte()) As Security.Cryptography.ECDsa
        'SPKI 末尾固定是 03 42 00 04 || X(32) || Y(32)，取末 64 字节再套 BCRYPT ECC public blob
        If Der Is Nothing OrElse Der.Length < 68 Then Return Nothing
        Dim Blob(71) As Byte
        Blob(0) = &H45 : Blob(1) = &H43 : Blob(2) = &H53 : Blob(3) = &H31 'ECS1 = ECDSA_PUBLIC_P256
        Blob(4) = 32
        Array.Copy(Der, Der.Length - 64, Blob, 8, 64)
        Dim Key = Security.Cryptography.CngKey.Import(Blob, Security.Cryptography.CngKeyBlobFormat.EccPublicBlob)
        Return New Security.Cryptography.ECDsaCng(Key)
    End Function

    Public Function VerifySignature(Info As PluginInfo) As PluginSignatureStatus
        If Info Is Nothing Then Return PluginSignatureStatus.Unsigned
        If String.IsNullOrWhiteSpace(Info.Signature) AndAlso String.IsNullOrWhiteSpace(Info.Signature2) Then Return PluginSignatureStatus.Unsigned
        If TrustedPublishers.Count = 0 Then LoadTrustedPublishers()
        If TrustedPublishers.Count = 0 Then Return PluginSignatureStatus.UnknownPublisher
        Dim Payload As String
        Dim SigText As String
        If Not String.IsNullOrWhiteSpace(Info.Signature2) Then
            'v10.6：v2 签名覆盖整包 DLL 清单，不再只保护入口 DLL
            Dim FilesDigest = SignedFilesDigest(Info)
            If FilesDigest = "" Then Return PluginSignatureStatus.Invalid
            Payload = $"PCLPLUGIN-SIG-V2{vbLf}{Info.Id}{vbLf}{Info.Version}{vbLf}{PermissionFingerprint(Info)}{vbLf}{FilesDigest}"
            SigText = Info.Signature2
        Else
            'v7.4（安全审计 V8）：载荷必须覆盖清单（权限 + hosts + 可读写路径），
            '否则别人可以保留合法签名、只替换 plugin.json 里的权限，把签名当摆设。
            Payload = $"{Info.Id}{vbLf}{Info.Version}{vbLf}{If(Info.DllSha256, "").ToLowerInvariant()}{vbLf}{Sha256OfText(PermissionFingerprint(Info))}"
            SigText = Info.Signature
        End If
        Dim Sig As Byte()
        Try
            Sig = Convert.FromBase64String(SigText.Trim())
        Catch
            Return PluginSignatureStatus.Invalid
        End Try
        For Each Pair In TrustedPublishers
            Try
                Using Ecdsa = ImportP256PublicKey(Convert.FromBase64String(Pair.Value))
                    If Ecdsa.VerifyData(Encoding.UTF8.GetBytes(Payload), Sig, Security.Cryptography.HashAlgorithmName.SHA256) Then
                        Return PluginSignatureStatus.Signed
                    End If
                End Using
            Catch
            End Try
        Next
        Return PluginSignatureStatus.Invalid
    End Function

    ''' <summary>v10.6：v2 签名清单里的相对路径统一成「小写、正斜杠、无前导 ./」；非法路径返回空。</summary>
    Private Function NormalizeSignedPath(Value As String) As String
        Dim Rel = If(Value, "").Trim().Replace("\"c, "/"c)
        While Rel.StartsWith("./", StringComparison.Ordinal)
            Rel = Rel.Substring(2)
        End While
        Rel = Rel.TrimStart("/"c)
        If Rel = "" OrElse Rel.Contains("..") OrElse Rel.Contains(":") Then Return ""
        Return Rel.ToLowerInvariant()
    End Function

    ''' <summary>v10.6：按 v2 规则计算清单摘要（排序后逐行「相对路径 + LF + 文件 sha256 + LF」再整体 sha256）；任一文件缺失返回空。</summary>
    Private Function SignedFilesDigest(Info As PluginInfo) As String
        Try
            If Info Is Nothing OrElse Info.SignedFiles.Count = 0 Then Return ""
            Dim Lines As New List(Of String)
            For Each Rel In Info.SignedFiles
                Dim Full = IO.Path.Combine(Info.Folder, Rel.Replace("/"c, IO.Path.DirectorySeparatorChar))
                If Not IO.File.Exists(Full) Then Return ""
                Dim H = Sha256OfFile(Full)
                If H = "" Then Return ""
                Lines.Add(Rel & vbLf & H & vbLf)
            Next
            Lines.Sort(StringComparer.Ordinal)
            Return Sha256OfText(String.Join("", Lines))
        Catch
            Return ""
        End Try
    End Function

    ''' <summary>v10.6：判断插件里某个 DLL 是否被签名覆盖（v1 只覆盖清单入口 DLL；v2 以 files 清单为准）。</summary>
    Public Function IsDllCoveredBySignature(Info As PluginInfo, RelativePath As String) As Boolean
        If Info Is Nothing Then Return False
        Dim Rel = NormalizeSignedPath(RelativePath)
        If Rel = "" Then Return False
        If Info.SignedFiles.Count > 0 Then Return Info.SignedFiles.Contains(Rel)
        Return String.Equals(Rel, NormalizeSignedPath(Info.DllName), StringComparison.Ordinal)
    End Function

    ' ================= v7.5（安全审计 3.8 R10）：插件按字节流隔离加载 =================

    Private ReadOnly PluginResolverLock As New Object
    Private PluginResolverReady As Boolean
    'v10.6：记录每个插件程序集来自哪个插件目录——依赖解析只在发起方自己的目录里找，禁止跨插件目录借 DLL
    Private ReadOnly PluginAssemblyFolders As New Dictionary(Of Reflection.Assembly, String)()

    ''' <summary>注册一次依赖解析器：插件自带的其他 DLL 也从字节流加载，避免按路径复用同一份程序集。</summary>
    Private Sub EnsurePluginResolver()
        SyncLock PluginResolverLock
            If PluginResolverReady Then Return
            AddHandler AppDomain.CurrentDomain.AssemblyResolve, AddressOf ResolvePluginDependency
            PluginResolverReady = True
        End SyncLock
    End Sub

    ''' <summary>插件目录里的同名 DLL 从字节流加载（v7.5 R10：同名程序集不再互相复用）。</summary>
    Private Function ResolvePluginDependency(sender As Object, Args As ResolveEventArgs) As Reflection.Assembly
        Try
            Dim Requested = If(Args Is Nothing, "", If(Args.Name, ""))
            Dim SimpleName = Requested.Split(","c)(0).Trim()
            If SimpleName = "" Then Return Nothing
            'v10.6：只允许从「发起方自己所在的插件目录」解析，禁止跨插件目录找同名 DLL
            Dim OwnerFolder As String = ""
            Dim Origin = If(Args Is Nothing, Nothing, Args.RequestingAssembly)
            If Origin IsNot Nothing Then
                SyncLock PluginAssemblyFolders
                    PluginAssemblyFolders.TryGetValue(Origin, OwnerFolder)
                End SyncLock
            End If
            If String.IsNullOrWhiteSpace(OwnerFolder) Then
                Logger.Warn("拒绝跨插件解析依赖：" & Requested, LogBehavior.None)
                Return Nothing
            End If
            Dim Candidate = IO.Path.Combine(OwnerFolder, SimpleName & ".dll")
            If Not IO.File.Exists(Candidate) Then Return Nothing
            'v10.6：签名有效的插件，依赖 DLL 必须被签名清单覆盖；没覆盖就只拒绝这个依赖并降级，不拦整个插件
            Dim Owner As PluginInfo = Nothing
            For Each Item In Plugins.ToList()
                If Item IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(Item.Folder) AndAlso
                   String.Equals(IO.Path.GetFullPath(Item.Folder), OwnerFolder, StringComparison.OrdinalIgnoreCase) Then
                    Owner = Item
                    Exit For
                End If
            Next
            If Owner IsNot Nothing AndAlso Owner.SignatureStatus <> PluginSignatureStatus.Unsigned AndAlso
               Owner.SignatureStatus <> PluginSignatureStatus.Invalid AndAlso Not IsDllCoveredBySignature(Owner, SimpleName & ".dll") Then
                Owner.Degraded = True
                Owner.DegradedReason = "依赖 " & SimpleName & ".dll 未被签名清单覆盖，已拒绝加载；请用带 files 清单的 v2 签名重新签名。"
                Owner.AddEvent("降级：" & Owner.DegradedReason)
                Logger.Warn("插件「" & Owner.DisplayName & "」" & Owner.DegradedReason)
                Return Nothing
            End If
            Dim DepAsm = Reflection.Assembly.Load(IO.File.ReadAllBytes(Candidate))
            SyncLock PluginAssemblyFolders
                PluginAssemblyFolders(DepAsm) = OwnerFolder
            End SyncLock
            Return DepAsm
        Catch ex As Exception
            Logger.Warn(ex, "解析插件依赖失败：" & If(Args Is Nothing, "", Args.Name))
        End Try
        Return Nothing
    End Function

    ''' <summary>已授权主机快照（插件 id → 主机列表），供插件设置页展示与撤销。</summary>
    Public Function ApprovedHostsSnapshot() As List(Of KeyValuePair(Of PluginInfo, List(Of String)))
        Dim Result As New List(Of KeyValuePair(Of PluginInfo, List(Of String)))
        For Each Info In Plugins.ToList()
            Dim Hosts = ListApprovedHosts(Info.Id)
            If Hosts.Count > 0 Then Result.Add(New KeyValuePair(Of PluginInfo, List(Of String))(Info, Hosts))
        Next
        Return Result
    End Function
    ''' <summary>
    ''' 卸载全部插件（忽略单个插件的异常）。
    ''' </summary>
    Public Sub UnloadAll()
        StopWatcher()
        PluginPages.Clear()
        PluginNavItems.Clear()
        PluginSettings.Clear()
        PluginEventHandlers.Clear()
        PluginLifecycleHandlers.Clear()
        PluginLinkHandlers.Clear()
        PluginDownloadHandlers.Clear()
        PluginClosingHandlers.Clear()
        PluginHomeCards.Clear()
        PluginSettingsCards.Clear()
        PluginStatusWidgets.Clear()
        For Each Info In Plugins
            If Info.Loaded AndAlso Info.Instance IsNot Nothing Then
                Try
                    CType(Info.Instance, IPclPlugin).OnUnload()
                Catch ex As Exception
                    Logger.Error(ex, "卸载插件失败：" & Info.DisplayName, LogBehavior.None)
                End Try
            End If
            'API v6：插件卸载时清掉它注册的服务
            PluginServices.UnregisterByOwner(Info.Id)
            Info.Loaded = False
            Info.Instance = Nothing
        Next
    End Sub

    ''' <summary>
    ''' 启用/禁用插件并持久化。
    ''' </summary>
    Public Sub SetEnabled(Info As PluginInfo, Value As Boolean)
        If Info Is Nothing Then Return
        '热重载会重建 PluginInfo，页面可能持有旧对象；按 id 归一到当前列表里的那个
        Dim Canonical = Plugins.FirstOrDefault(Function(P) String.Equals(P.Id, Info.Id, StringComparison.OrdinalIgnoreCase))
        If Canonical IsNot Nothing Then Info = Canonical
        Info.Enabled = Value
        If Value Then
            EnabledState.Add(Info.Id)
            ResetPluginFailures(Info) '用户重新启用就是重新计数，熔断状态解除
            WriteEnabled()
            'v10.3：加载放到后台，避免 OnLoad 把界面卡住；加载完由 PluginsLoaded 刷新卡片
            If Not ModBase.RunInUi() Then
                LoadOne(Info)
            ElseIf PluginRefreshBusy Then
                '已有一轮加载在进行：等它结束再补一轮，避免并发加载同一个插件
                SyncLock _ReloadLock
                    _ReloadPending = True
                End SyncLock
            Else
                RunInNewThread(
                    Sub()
                        Try
                            LoadOne(Info)
                        Catch ex As Exception
                            Logger.Error(ex, "启用插件时加载失败：" & Info.DisplayName, LogBehavior.None)
                        Finally
                            ModBase.RunInUi(Sub() RaiseEvent PluginsLoaded())
                        End Try
                    End Sub, "PluginEnable " & Info.Id, ThreadPriority.BelowNormal)
            End If
        Else
            EnabledState.Remove(Info.Id)
            If Info.Loaded AndAlso Info.Instance IsNot Nothing Then
                Try
                    CType(Info.Instance, IPclPlugin).OnUnload()
                Catch ex As Exception
                    Logger.Error(ex, "卸载插件失败：" & Info.DisplayName, LogBehavior.None)
                End Try
            End If
            'API v6：插件卸载时清掉它注册的服务
            PluginServices.UnregisterByOwner(Info.Id)
            Info.Loaded = False
            Info.Instance = Nothing
            RemoveUi(Info)
            'v8：插件停用后立刻收回它启用的内置功能页，避免「下载」「联机」标签残留
            ReleaseBuiltInPages(Info.Id)
        End If
        WriteEnabled()
    End Sub

    ''' <summary>
    ''' 在资源管理器中打开插件目录。
    ''' </summary>
    Public Sub OpenFolder()
        Directory.CreateDirectory(PathPluginRoot)
        StartProcess("explorer", """" & PathPluginRoot & """")
    End Sub

    ''' <summary>按 id 查找插件（忽略大小写），找不到返回 Nothing。</summary>
    Public Function FindPluginById(Id As String) As PluginInfo
        If String.IsNullOrWhiteSpace(Id) Then Return Nothing
        Dim Key = Id.Trim()
        SyncLock Plugins
            Return Plugins.FirstOrDefault(Function(P) String.Equals(P.Id, Key, StringComparison.OrdinalIgnoreCase))
        End SyncLock
    End Function

    ''' <summary>
    ''' 卸载插件：先停用并卸载，再把整个目录移入 Windows 回收站（数据目录跟着走，可从回收站还原）。
    ''' </summary>
    Public Function UninstallPlugin(Id As String) As Boolean
        Dim Info = FindPluginById(Id)
        If Info Is Nothing Then Return False
        Dim DisplayName As String = Info.DisplayName
        Dim Version As String = Info.Version
        Try
            SetEnabled(Info, False)
        Catch ex As Exception
            Logger.Error(ex, "卸载插件前停用失败：" & DisplayName, LogBehavior.None)
        End Try
        Try
            PluginServices.UnregisterByOwner(Info.Id)
            RemoveUi(Info)
            ' 卸载目录直接进 Windows 回收站，不再堆在 Plugins\.trash；回收站不可用时由 DirectoryUtils 回退删除。
            If Directory.Exists(Info.Folder) Then MeloongCore.DirectoryUtils.Delete(Info.Folder, True)
            EnabledState.Remove(Info.Id)
            ForgetTrust(Info)
            WriteEnabled()
            SaveTrustState()
            RefreshAsync(True)
            Logger.Info($"插件已卸载：{DisplayName}（{Id}）→ 系统回收站")
            RaisePluginUninstalled(Id, Version)
            Return True
        Catch ex As Exception
            Logger.Error(ex, "卸载插件失败：" & DisplayName, LogBehavior.None)
            Return False
        End Try
    End Function

    ' ---- 清单与状态文件 ----

    Private Function ReadManifest(Folder As String) As PluginInfo
        Dim ManifestPath = Path.Combine(Folder, ManifestFileName)
        If Not File.Exists(ManifestPath) Then Return Nothing
        Dim Info As New PluginInfo With {.Folder = Folder}
        Try
            Dim Json = JObject.Parse(File.ReadAllText(ManifestPath, Encoding.UTF8))
            Info.Id = If(Json.Value(Of String)("id"), "").Trim()
            Info.Name = If(Json.Value(Of String)("name"), "").Trim()
            Info.Version = If(Json.Value(Of String)("version"), "").Trim()
            Info.Author = If(Json.Value(Of String)("author"), "").Trim()
            Info.Description = If(Json.Value(Of String)("description"), "").Trim()
            Info.EntryType = If(Json.Value(Of String)("entry"), "").Trim()
            Info.DllName = If(Json.Value(Of String)("dll"), "").Trim()
            Dim PermsToken = Json("permissions")
            If PermsToken IsNot Nothing Then
                Dim PermsArray = TryCast(PermsToken, JArray)
                If PermsArray IsNot Nothing Then
                    For Each P In PermsArray
                        Dim Name = P.ToString().Trim().ToLowerInvariant()
                        If Name <> "" Then Info.Permissions.Add(Name)
                    Next
                Else
                    Dim PermsObject = TryCast(PermsToken, JObject)
                    If PermsObject IsNot Nothing Then
                        Info.Detail.HasDetail = True
                        For Each Prop In PermsObject.Properties()
                            Dim Key = Prop.Name.Trim().ToLowerInvariant()
                            If Key = "" Then Continue For
                            Info.Permissions.Add(Key)
                            Select Case Key
                                Case "net"
                                    'v7.4（安全审计 V7）：net 写成 true / 字符串时表示允许任意主机；
                                    '写成对象时只认 hosts 里的条目，写错键名会得到空列表 → EnsureHostAllowed 直接拒绝
                                    'v7.5（安全审计 3.8 N1）：只有布尔 true 表示「任意主机」；字符串/数组按主机列表处理
                                    Dim NetScalar = TryCast(Prop.Value, Newtonsoft.Json.Linq.JValue)
                                    If NetScalar IsNot Nothing AndAlso NetScalar.Type = Newtonsoft.Json.Linq.JTokenType.Boolean AndAlso CBool(NetScalar.Value) Then Info.Detail.NetAny = True
                                    For Each H In ReadStringList(Prop.Value)
                                        Info.Detail.Hosts.Add(H)
                                    Next
                                    Dim NetObject = TryCast(Prop.Value, JObject)
                                    If NetObject IsNot Nothing Then
                                        For Each H In ReadStringList(NetObject("hosts"))
                                            If Not Info.Detail.Hosts.Contains(H) Then Info.Detail.Hosts.Add(H)
                                        Next
                                    End If
                                Case "files"
                                    Dim FilesObject = TryCast(Prop.Value, JObject)
                                    If FilesObject IsNot Nothing Then
                                        For Each R In ReadStringList(FilesObject("read"))
                                            Info.Detail.ReadPaths.Add(R)
                                        Next
                                        For Each W In ReadStringList(FilesObject("write"))
                                            Info.Detail.WritePaths.Add(W)
                                        Next
                                    Else
                                        For Each P In ReadStringList(Prop.Value)
                                            Info.Detail.ReadPaths.Add(P)
                                            Info.Detail.WritePaths.Add(P)
                                        Next
                                    End If
                            End Select
                        Next
                    End If
                End If
            End If
            Dim ShaToken = Json("sha256")
            If ShaToken IsNot Nothing Then
                Dim ShaObject = TryCast(ShaToken, JObject)
                Info.DllSha256 = If(ShaObject IsNot Nothing, If(ShaObject.Value(Of String)("dll"), ""), ShaToken.ToString()).Trim()
            End If
            If String.IsNullOrWhiteSpace(Info.DllSha256) AndAlso Not String.IsNullOrWhiteSpace(Info.DllName) Then
                Dim DllFull = IO.Path.Combine(Folder, Info.DllName)
                If IO.File.Exists(DllFull) Then
                    Try
                        Info.DllSha256 = Sha256OfFile(DllFull)
                    Catch
                    End Try
                End If
            End If
            Dim MinApiToken = Json("minApiVersion")
            If MinApiToken IsNot Nothing Then
                Dim MinApiValue As Integer
                If Integer.TryParse(MinApiToken.ToString().Trim(), MinApiValue) Then Info.MinApiVersion = MinApiValue
            End If
            Info.Homepage = If(Json.Value(Of String)("homepage"), "").Trim()
            Info.License = If(Json.Value(Of String)("license"), "").Trim()
            Info.Signature = If(Json.Value(Of String)("signature"), "").Trim()
            'v10.6：v2 签名（signature2）覆盖整包 DLL 清单；旧宿主会忽略它，仍按 signature 验 v1
            Dim Sig2Token = Json("signature2")
            If Sig2Token IsNot Nothing AndAlso Sig2Token.Type = JTokenType.Object Then
                Info.Signature2 = If(Sig2Token.Value(Of String)("sig"), "").Trim()
                Dim FilesToken = Sig2Token("files")
                If FilesToken IsNot Nothing AndAlso FilesToken.Type = JTokenType.Array Then
                    For Each F In FilesToken
                        Dim Rel = NormalizeSignedPath(F.ToString())
                        If Rel <> "" AndAlso Not Info.SignedFiles.Contains(Rel) Then Info.SignedFiles.Add(Rel)
                    Next
                    Info.SignedFiles.Sort(StringComparer.Ordinal)
                End If
            End If
            Dim Deps = Json.Value(Of JArray)("dependencies")
            If Deps IsNot Nothing Then
                For Each D In Deps
                    'API v6：依赖可以写成 "其它插件id@>=1.2"，也可以只写 id
                    Dim Name = D.ToString().Trim()
                    If Name <> "" Then Info.Dependencies.Add(Name)
                Next
            End If
            If String.IsNullOrEmpty(Info.Id) Then Info.Id = Path.GetFileName(Folder)
            Info.HasDll = Directory.GetFiles(Folder, "*.dll").Length > 0
            Info.SignatureStatus = VerifySignature(Info)
            Return Info
        Catch ex As Exception
            Info.[Error] = "plugin.json 解析失败：" & ex.GetBaseException().Message
            Return Info
        End Try
    End Function

    Private Function ReadEnabled() As HashSet(Of String)
        Dim Result As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Try
            If Not File.Exists(PathEnabledFile) Then Return Result
            Dim Json = JObject.Parse(File.ReadAllText(PathEnabledFile, Encoding.UTF8))
            Dim Array = Json.Value(Of JArray)("enabled")
            If Array IsNot Nothing Then
                For Each Item In Array
                    Dim Id = Item.ToString().Trim()
                    If Id <> "" Then Result.Add(Id.ToLowerInvariant())
                Next
            End If
        Catch ex As Exception
            Logger.Error(ex, "读取插件启用状态失败", LogBehavior.None)
        End Try
        Return Result
    End Function

    Private Sub WriteEnabled()
        Try
            Directory.CreateDirectory(PathPluginRoot)
            Dim Array As New JArray
            For Each Id In EnabledState.OrderBy(Function(S) S, StringComparer.OrdinalIgnoreCase)
                Array.Add(Id)
            Next
            Dim Json As New JObject
            Json("enabled") = Array
            File.WriteAllText(PathEnabledFile, Json.ToString(), New UTF8Encoding(False))
        Catch ex As Exception
            Logger.Error(ex, "保存插件启用状态失败", LogBehavior.None)
        End Try
    End Sub

    ''' <summary>
    ''' 首次运行时写一份带注释的说明文件，方便用户知道怎么放插件。
    ''' </summary>
    Private Sub WriteEnabledExample()
        Try
            Dim ReadmePath = Path.Combine(PathPluginRoot, "说明.txt")
            If File.Exists(ReadmePath) Then Return
            File.WriteAllText(ReadmePath,
"PCL Harness 插件目录" & vbCrLf & vbCrLf &
"插件放在 PCL\Plugins\<插件文件夹>\ 下，每个文件夹至少有一个 plugin.json：" & vbCrLf &
"{ ""id"": ""mydemo"", ""name"": ""我的插件"", ""version"": ""1.0.0"", ""author"": ""我"", ""description"": ""做什么"", ""entry"": ""Demo.Plugin"", ""dll"": ""Demo.Plugin.dll"" }" & vbCrLf & vbCrLf &
"· 只有 plugin.json 时：视为声明型插件，会出现在插件页但不执行代码。" & vbCrLf &
"· 带 DLL 且 DLL 里实现了 PCL.IPclPlugin 时：启用后会反射加载，并可调用宿主 API（提示、弹窗、写日志、打开网址、数据目录）。" & vbCrLf &
"· 启用状态保存在同目录的 plugins.json，可手工编辑。" & vbCrLf,
                                 New UTF8Encoding(False))
        Catch ex As Exception
            Logger.Error(ex, "写入插件说明失败", LogBehavior.None)
        End Try
    End Sub

    ''' <summary>
    ''' 收集插件通过 IPclPluginUi 注册的页面 / 入口 / 设置项。
    ''' </summary>
    Private Sub CollectUi(Info As PluginInfo)
        '重复启用同一插件时，先清掉它上一次注册的条目，避免标题栏入口与设置项重复
        RemoveUi(Info)
        '事件钩子：实现了 IPclPluginEvents 就登记，不需要再实现 IPclPluginUi
        'v7：events 权限真正生效，没声明就完全不登记（v7.4 起旧插件同样需要声明）
        If TypeOf Info.Instance Is IPclPluginEvents Then
            If Info.HasPermission("events") Then
                PluginEventHandlers.Add((CType(Info.Instance, IPclPluginEvents), Info))
            Else
                Info.AddEvent("没有 events 权限，事件钩子已跳过")
            End If
        End If
        If Not TypeOf Info.Instance Is IPclPluginUi Then Return
        'v7：ui 权限真正生效，没声明就不采集任何界面扩展
        If Not Info.HasPermission("ui") Then
            Info.AddEvent("没有 ui 权限，界面扩展已跳过")
            Return
        End If
        Dim Ui = CType(Info.Instance, IPclPluginUi)
        Try
            Dim Pages = Ui.GetPages()
            If Pages IsNot Nothing Then
                For Each P In Pages
                    If P Is Nothing OrElse String.IsNullOrWhiteSpace(P.Id) Then Continue For
                    If P.Factory Is Nothing Then Continue For
                    P.Owner = Info
                    If String.IsNullOrWhiteSpace(P.Title) Then P.Title = P.Id
                    PluginPages.Add(P)
                Next
            End If
        Catch ex As Exception
            Logger.Error(ex, "读取插件页面失败：" & Info.DisplayName, LogBehavior.None)
            NotePluginFailure(Info, "读取界面", ex)
        End Try
        Try
            Dim Navs = Ui.GetNavItems()
            If Navs IsNot Nothing Then
                For Each N In Navs
                    If N Is Nothing OrElse String.IsNullOrWhiteSpace(N.Text) Then Continue For
                    If N.Page Is Nothing AndAlso N.Action Is Nothing Then Continue For
                    If N.Page IsNot Nothing AndAlso Not PluginPages.Contains(N.Page) Then Continue For
                    N.Owner = Info
                    PluginNavItems.Add(N)
                Next
            End If
        Catch ex As Exception
            Logger.Error(ex, "读取插件入口失败：" & Info.DisplayName, LogBehavior.None)
            NotePluginFailure(Info, "读取界面", ex)
        End Try
        Try
            Dim Sets = Ui.GetSettings()
            If Sets IsNot Nothing Then
                For Each S In Sets
                    If S Is Nothing OrElse String.IsNullOrWhiteSpace(S.Key) Then Continue For
                    S.Owner = Info
                    If String.IsNullOrWhiteSpace(S.Title) Then S.Title = S.Key
                    PluginSettings.Add(S)
                Next
            End If
        Catch ex As Exception
            Logger.Error(ex, "读取插件设置失败：" & Info.DisplayName, LogBehavior.None)
            NotePluginFailure(Info, "读取界面", ex)
        End Try
        If Not TypeOf Info.Instance Is IPclPluginUi2 Then Return
        Dim Ui2 = CType(Info.Instance, IPclPluginUi2)
        Try
            Dim Cards = Ui2.GetHomeCards()
            If Cards IsNot Nothing Then
                For Each C In Cards
                    If C Is Nothing OrElse C.Factory Is Nothing Then Continue For
                    C.Owner = Info
                    PluginHomeCards.Add(C)
                Next
            End If
        Catch ex As Exception
            Logger.Error(ex, "读取插件主页卡片失败：" & Info.DisplayName, LogBehavior.None)
            NotePluginFailure(Info, "读取界面", ex)
        End Try
        Try
            Dim Cards = Ui2.GetSettingsCards()
            If Cards IsNot Nothing Then
                For Each C In Cards
                    If C Is Nothing OrElse C.Factory Is Nothing Then Continue For
                    C.Owner = Info
                    PluginSettingsCards.Add(C)
                Next
            End If
        Catch ex As Exception
            Logger.Error(ex, "读取插件设置卡片失败：" & Info.DisplayName, LogBehavior.None)
            NotePluginFailure(Info, "读取界面", ex)
        End Try
        Try
            Dim Widgets = Ui2.GetStatusWidgets()
            If Widgets IsNot Nothing Then
                For Each W In Widgets
                    If W Is Nothing OrElse W.TextProvider Is Nothing Then Continue For
                    W.Owner = Info
                    PluginStatusWidgets.Add(W)
                Next
            End If
        Catch ex As Exception
            Logger.Error(ex, "读取插件状态栏组件失败：" & Info.DisplayName, LogBehavior.None)
            NotePluginFailure(Info, "读取界面", ex)
        End Try
    End Sub

    ''' <summary>
    ''' 移除某个插件注册的全部页面 / 入口 / 设置项。
    ''' </summary>
    Private Sub RemoveUi(Info As PluginInfo)
        If Info Is Nothing Then Return
        PluginPages.RemoveAll(Function(P) P IsNot Nothing AndAlso P.Owner Is Info)
        PluginNavItems.RemoveAll(Function(N) N IsNot Nothing AndAlso N.Owner Is Info)
        PluginSettings.RemoveAll(Function(S) S IsNot Nothing AndAlso S.Owner Is Info)
        PluginEventHandlers.RemoveAll(Function(H) H.Owner Is Info)
        PluginLifecycleHandlers.RemoveAll(Function(H) H.Owner Is Info)
        PluginLinkHandlers.RemoveAll(Function(H) H.Owner Is Info)
        PluginDownloadHandlers.RemoveAll(Function(H) H.Owner Is Info)
        PluginClosingHandlers.RemoveAll(Function(H) H.Owner Is Info)
        PluginHomeCards.RemoveAll(Function(C) C IsNot Nothing AndAlso C.Owner Is Info)
        PluginSettingsCards.RemoveAll(Function(C) C IsNot Nothing AndAlso C.Owner Is Info)
        PluginStatusWidgets.RemoveAll(Function(W) W IsNot Nothing AndAlso W.Owner Is Info)
    End Sub

    ' ================= 事件分发（v3） =================

    ''' <summary>启动器就绪（插件全部加载完成后调用一次）。</summary>
    Public Sub RaiseLauncherReady()
        For Each Entry In PluginEventHandlers.ToList()
            Try
                Entry.Handler.OnLauncherReady()
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnLauncherReady", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.LauncherReady)
        '主页卡片可能比页面初始化更晚就绪，补一次渲染
        Try
            RunInUi(Sub()
                        If FrmMain IsNot Nothing AndAlso FrmLaunchRight IsNot Nothing Then
                            FrmLaunchRight.RefreshPluginCards()
                        End If
                    End Sub)
        Catch ex As Exception
            Logger.Error(ex, "刷新插件主页卡片失败", LogBehavior.None)
        End Try
    End Sub

    Private _CurrentPageInfo As PluginPageChangeInfo = ResolvePageChangeInfo(0, -1)

    ''' <summary>API v13：最近一次主页面或子页面切换的结构化信息。</summary>
    Public ReadOnly Property CurrentPageInfo As PluginPageChangeInfo
        Get
            Return _CurrentPageInfo
        End Get
    End Property

    ''' <summary>API v13：把 (Page, SubType) 解析为稳定的页面标识与可读标题。</summary>
    Public Function ResolvePageChangeInfo(Page As Integer, Optional SubType As Integer = -1, Optional TitleOverride As String = "") As PluginPageChangeInfo
        Dim CleanOverride As String = If(TitleOverride, "").Trim()
        Dim EffectiveSub As Integer = SubType
        If EffectiveSub = -1 Then
            Try
                If FrmMain IsNot Nothing AndAlso CInt(FrmMain.PageCurrent.Page) = Page AndAlso
                   (Page = 1 OrElse Page = 3 OrElse Page = 4 OrElse Page = 7) Then
                    EffectiveSub = CInt(FrmMain.PageCurrentSub)
                End If
            Catch
            End Try
        End If
        Dim PageName As String
        Dim Title As String
        Select Case Page
            Case 0
                PageName = "Launch"
                Title = "启动"
            Case 1
                Select Case EffectiveSub
                    Case 0 : PageName = "Download/Install" : Title = "下载 - 自动安装"
                    Case 2 : PageName = "Download/Mod" : Title = "下载 - 模组"
                    Case 3 : PageName = "Download/Pack" : Title = "下载 - 整合包"
                    Case 4 : PageName = "Download/DataPack" : Title = "下载 - 数据包"
                    Case 5 : PageName = "Download/ResourcePack" : Title = "下载 - 资源包"
                    Case 6 : PageName = "Download/Shader" : Title = "下载 - 光影"
                    Case Else : PageName = "Download" : Title = "下载"
                End Select
            Case 2
                PageName = "Link"
                Title = "联机"
            Case 3
                Select Case EffectiveSub
                    Case 0 : PageName = "Setup/Launch" : Title = "设置 - 启动"
                    Case 1 : PageName = "Setup/Link" : Title = "设置 - 联机"
                    Case 2 : PageName = "Setup/UI" : Title = "设置 - 个性化"
                    Case 3 : PageName = "Setup/System" : Title = "设置 - 其他"
                    Case Else : PageName = "Setup" : Title = "设置"
                End Select
            Case 4
                Select Case EffectiveSub
                    Case 0 : PageName = "Other/Help" : Title = "更多 - 帮助"
                    Case 1 : PageName = "Other/About" : Title = "更多 - 关于与鸣谢"
                    Case 2 : PageName = "Other/Test" : Title = "更多 - 百宝箱"
                    Case Else : PageName = "Other" : Title = "更多"
                End Select
            Case 5
                PageName = "InstanceSelect"
                Title = "版本选择"
            Case 6
                PageName = "TaskManager"
                Title = "任务管理"
            Case 7
                Select Case EffectiveSub
                    Case 0 : PageName = "InstanceSetup/Overall" : Title = "版本设置 - 概览"
                    Case 1 : PageName = "InstanceSetup/Setup" : Title = "版本设置 - 设置"
                    Case 2 : PageName = "InstanceSetup/Modify" : Title = "版本设置 - 自动安装"
                    Case 3 : PageName = "InstanceSetup/Mod" : Title = "版本设置 - Mod 管理"
                    Case 4 : PageName = "InstanceSetup/ModDisabled" : Title = "版本设置 - Mod 管理"
                    Case 5 : PageName = "InstanceSetup/Export" : Title = "版本设置 - 导出整合包"
                    Case Else : PageName = "InstanceSetup" : Title = "版本设置"
                End Select
                If CleanOverride <> "" Then Title = CleanOverride
            Case 8
                PageName = "ResourceDetail"
                Title = If(CleanOverride <> "", CleanOverride, "社区资源详情")
            Case 9
                PageName = "HelpDetail"
                Title = If(CleanOverride <> "", CleanOverride, "帮助详情")
            Case 10
                PageName = "Plugin"
                Title = "插件"
            Case 100 To 199
                Dim Index As Integer = Page - 100
                Dim NavItem As PluginNavItem = Nothing
                Try
                    If Index >= 0 AndAlso Index < PluginNavItems.Count Then NavItem = PluginNavItems(Index)
                Catch
                End Try
                If NavItem IsNot Nothing AndAlso NavItem.Page IsNot Nothing Then
                    Dim OwnerId As String = If(NavItem.Owner?.Id, "").Trim()
                    Dim PageId As String = If(NavItem.Page.Id, "").Trim()
                    If OwnerId <> "" AndAlso PageId <> "" Then
                        PageName = $"Plugin:{OwnerId}/{PageId}"
                    ElseIf PageId <> "" Then
                        PageName = $"Plugin:{PageId}"
                    Else
                        PageName = $"Plugin:{Index}"
                    End If
                    Dim FallbackTitle As String = If(String.IsNullOrWhiteSpace(NavItem.Page.Title), If(NavItem.Text, ""), NavItem.Page.Title)
                    Title = If(CleanOverride <> "", CleanOverride, If(String.IsNullOrWhiteSpace(FallbackTitle), "插件页面", FallbackTitle))
                ElseIf NavItem IsNot Nothing Then
                    PageName = $"Plugin:{Index}"
                    Title = If(CleanOverride <> "", CleanOverride, If(String.IsNullOrWhiteSpace(NavItem.Text), "插件页面", NavItem.Text))
                Else
                    PageName = $"Plugin:{Index}"
                    Title = If(CleanOverride <> "", CleanOverride, "插件页面")
                End If
            Case Else
                PageName = $"Unknown:{Page}"
                Title = If(CleanOverride <> "", CleanOverride, $"未知页面 ({Page})")
        End Select
        Return New PluginPageChangeInfo(Page, SubType, PageName, Title)
    End Function

    ''' <summary>主页面切换完成。</summary>
    Public Sub RaisePageChanged(Page As Integer, Optional SubType As Integer = -1)
        RaisePageChanged(Page, SubType, "")
    End Sub

    ''' <summary>API v13：主页面或子页面切换完成（附带可选标题覆盖）。</summary>
    Public Sub RaisePageChanged(Page As Integer, SubType As Integer, TitleOverride As String)
        Dim Info As PluginPageChangeInfo = ResolvePageChangeInfo(Page, SubType, TitleOverride)
        _CurrentPageInfo = Info
        For Each Entry In PluginEventHandlers.ToList()
            Try
                Entry.Handler.OnPageChanged(Page, SubType)
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnPageChanged", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.PageChanged, Page, SubType, Info)
    End Sub

    ''' <summary>构建启动参数时；插件可往 Info.ExtraJvmArgs / ExtraGameArgs 追加参数。</summary>
    Public Sub RaiseGameLaunching(Info As PluginLaunchInfo)
        For Each Entry In PluginEventHandlers.ToList()
            Try
                Entry.Handler.OnGameLaunching(Info)
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnGameLaunching", ex)
            End Try
        Next
        ' API v10：服务器同步钩子（启动前 15 秒预算；超时只记事件，不阻塞启动）
        For Each Target In Plugins.ToList()
            If Target Is Nothing OrElse Target.Instance Is Nothing Then Continue For
            Dim Sync = TryCast(Target.Instance, IPclPluginServerSync)
            If Sync Is Nothing Then Continue For
            GuardCallTimed(Target, "同步钩子 OnBeforeLaunch", Sub() Sync.OnBeforeLaunch(Info), 15000)
            Target.AddEvent($"OnBeforeLaunch({Info.InstanceName})")
        Next
        EmitPluginEvent(PluginEvents.GameLaunching, Info)
    End Sub

    ''' <summary>游戏进程刚启动后。</summary>
    Public Sub RaiseGameLaunched(Info As PluginLaunchInfo)
        If Info IsNot Nothing Then
            If Info.LaunchTimeUtc = DateTime.MinValue Then
                Info.LaunchTimeUtc = DateTime.UtcNow
            ElseIf Info.LaunchTimeUtc.Kind <> DateTimeKind.Utc Then
                Info.LaunchTimeUtc = DateTime.SpecifyKind(Info.LaunchTimeUtc.ToUniversalTime(), DateTimeKind.Utc)
            End If
            If String.IsNullOrEmpty(Info.SessionId) Then Info.SessionId = Guid.NewGuid().ToString("N")
        End If
        Dim LaunchedUtc As DateTime = If(Info IsNot Nothing, Info.LaunchTimeUtc, DateTime.UtcNow)
        For Each Entry In PluginEventHandlers.ToList()
            Try
                Entry.Handler.OnGameLaunched(Info)
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnGameLaunched", ex)
            End Try
        Next
        ' API v10：服务器同步钩子（启动后 5 秒预算；此时 Info.ProcessId 已可用）
        For Each Target In Plugins.ToList()
            If Target Is Nothing OrElse Target.Instance Is Nothing Then Continue For
            Dim Sync = TryCast(Target.Instance, IPclPluginServerSync)
            If Sync Is Nothing Then Continue For
            GuardCallTimed(Target, "同步钩子 OnAfterLaunch", Sub() Sync.OnAfterLaunch(Info), 5000)
            Target.AddEvent($"OnAfterLaunch({Info.InstanceName}, 进程 {Info.ProcessId})")
        Next
        EmitPluginEvent(PluginEvents.GameLaunched, Info, LaunchedUtc)
    End Sub

    ' ================= 事件分发（v4） =================

    ''' <summary>游戏进程退出后（保留双参数签名兼容既有调用方）。</summary>
    Public Sub RaiseGameExited(Info As PluginLaunchInfo, ExitCode As Integer)
        Dim Duration As Long = 0L
        If Info IsNot Nothing AndAlso Info.LaunchTimeUtc > DateTime.MinValue Then
            Duration = Math.Max(0L, CLng(Math.Round((DateTime.UtcNow - Info.LaunchTimeUtc).TotalMilliseconds)))
        End If
        RaiseGameExited(Info, ExitCode, Duration, False, "")
    End Sub

    ''' <summary>API v13：游戏进程退出后（带持续时长、崩溃标记与崩溃报告路径）。</summary>
    Public Sub RaiseGameExited(Info As PluginLaunchInfo, ExitCode As Integer, DurationMs As Long, Crashed As Boolean, CrashReportPath As String)
        Dim SafeDuration As Long = Math.Max(0L, DurationMs)
        Dim SafeCrashPath As String = If(CrashReportPath, "")
        If Info IsNot Nothing Then
            Info.ExitTimeUtc = DateTime.UtcNow
            Info.ExitCode = ExitCode
            Info.DurationMs = SafeDuration
            Info.Crashed = Crashed
            Info.CrashReportPath = SafeCrashPath
        End If
        For Each Entry In PluginLifecycleHandlers.ToList()
            Try
                Entry.Handler.OnGameExited(Info, ExitCode)
                Entry.Owner.AddEvent($"OnGameExited(退出码 {ExitCode}, 时长 {SafeDuration}ms{If(Crashed, ", 崩溃", "")})")
            Catch ex As Exception
                Entry.Owner.AddEvent("OnGameExited 失败：" & ex.GetBaseException().Message)
                NotePluginFailure(Entry.Owner, "事件 OnGameExited", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.GameExited, Info, ExitCode, SafeDuration, Crashed, SafeCrashPath)
    End Sub

    ''' <summary>当前版本切换后。</summary>
    Public Sub RaiseInstanceChanged(InstanceName As String)
        For Each Entry In PluginLifecycleHandlers.ToList()
            Try
                Entry.Handler.OnInstanceChanged(If(InstanceName, ""))
                Entry.Owner.AddEvent("OnInstanceChanged(" & If(InstanceName, "") & ")")
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnInstanceChanged", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.InstanceChanged, If(InstanceName, ""))
    End Sub

    ''' <summary>主题在深色/浅色之间切换后。</summary>
    Public Sub RaiseThemeChanged(IsDark As Boolean)
        For Each Entry In PluginLifecycleHandlers.ToList()
            Try
                Entry.Handler.OnThemeChanged(IsDark)
                Entry.Owner.AddEvent("OnThemeChanged(" & If(IsDark, "深色", "浅色") & ")")
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnThemeChanged", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.ThemeChanged, IsDark)
    End Sub

    ''' <summary>成功创建联机房间后。</summary>
    Public Sub RaiseLinkRoomCreated(Invite As String)
        For Each Entry In PluginLinkHandlers.ToList()
            Try
                Entry.Handler.OnLinkRoomCreated(If(Invite, ""))
                Entry.Owner.AddEvent("OnLinkRoomCreated")
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnLinkRoomCreated", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.LinkRoomCreated, If(Invite, ""))
    End Sub

    ''' <summary>成功加入联机房间后。</summary>
    Public Sub RaiseLinkRoomJoined()
        For Each Entry In PluginLinkHandlers.ToList()
            Try
                Entry.Handler.OnLinkRoomJoined()
                Entry.Owner.AddEvent("OnLinkRoomJoined")
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnLinkRoomJoined", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.LinkRoomJoined)
    End Sub

    ''' <summary>离开联机房间或断开后。</summary>
    Public Sub RaiseLinkRoomClosed()
        For Each Entry In PluginLinkHandlers.ToList()
            Try
                Entry.Handler.OnLinkRoomClosed()
                Entry.Owner.AddEvent("OnLinkRoomClosed")
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnLinkRoomClosed", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.LinkRoomClosed)
    End Sub

    ''' <summary>是否为需要通知插件的下载类加载器（名称包含 下载 或 Download）。</summary>
    Public Function IsDownloadLoader(Name As String) As Boolean
        If String.IsNullOrWhiteSpace(Name) Then Return False
        Return Name.Contains("下载") OrElse Name.IndexOf("Download", StringComparison.OrdinalIgnoreCase) >= 0
    End Function

    ''' <summary>
    ''' API v6：判断插件版本是否满足依赖约束。
    ''' 支持 "1.2"（等价于 大于等于）、">=1.2"、">1.1"、"<=2.0"、"=1.2.3"；约束留空表示只要插件存在即可。
    ''' </summary>
    Public Function SatisfiesVersion(Actual As String, Constraint As String) As Boolean
        If String.IsNullOrWhiteSpace(Constraint) Then Return True
        If String.IsNullOrWhiteSpace(Actual) Then Return False
        Dim Text As String = Constraint.Trim()
        Dim Op As String = ">="
        If Text.StartsWith(">=", StringComparison.Ordinal) Then
            Op = ">=" : Text = Text.Substring(2)
        ElseIf Text.StartsWith("<=", StringComparison.Ordinal) Then
            Op = "<=" : Text = Text.Substring(2)
        ElseIf Text.StartsWith("=", StringComparison.Ordinal) Then
            Op = "=" : Text = Text.Substring(1)
        ElseIf Text.StartsWith(">", StringComparison.Ordinal) Then
            Op = ">" : Text = Text.Substring(1)
        ElseIf Text.StartsWith("<", StringComparison.Ordinal) Then
            Op = "<" : Text = Text.Substring(1)
        End If
        Text = Text.Trim()
        If Text = "" Then Return True
        Dim Result As Integer = McUtils.CompareVersion(Actual, Text)
        Select Case Op
            Case ">="
                Return Result >= 0
            Case "<="
                Return Result <= 0
            Case ">"
                Return Result > 0
            Case "<"
                Return Result < 0
            Case Else
                Return Result = 0
        End Select
    End Function

    ''' <summary>一个下载任务开始（API v12：补全 taskId/source/name，内建下载同时登记到 Host.Downloads）。</summary>
    Public Sub RaiseDownloadStarted(Target As String)
        Dim Name As String = If(Target, "")
        Dim TaskId As String = ""
        Dim Source As String = ""
        If Name.StartsWith("插件下载：", StringComparison.Ordinal) Then
            Dim Record = PluginDownloadManager.FindActivePluginTask(Name)
            If Record IsNot Nothing Then
                TaskId = Record.Id
                Source = "plugin"
            End If
        Else
            Dim Record = PluginDownloadManager.RegisterLauncherTask(Name)
            TaskId = Record.Id
            Source = "launcher"
        End If
        For Each Entry In PluginDownloadHandlers.ToList()
            Try
                Entry.Handler.OnDownloadStarted(Name)
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnDownloadStarted", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.DownloadStarted, Name, TaskId, Source, Name)
    End Sub

    ''' <summary>一个下载任务结束（API v12：补全 taskId/source/name/bytesReceived/totalBytes/error，内建下载同时结束任务记录）。</summary>
    Public Sub RaiseDownloadFinished(Target As String, Success As Boolean)
        Dim Name As String = If(Target, "")
        Dim TaskId As String = ""
        Dim Source As String = ""
        Dim BytesReceived As Long = 0
        Dim TotalBytes As Long = -1
        Dim ErrorText As String = ""
        If Name.StartsWith("插件下载：", StringComparison.Ordinal) Then
            Dim Record = PluginDownloadManager.FindActivePluginTask(Name)
            If Record IsNot Nothing Then
                TaskId = Record.Id
                Source = "plugin"
                BytesReceived = Record.BytesReceived
                TotalBytes = Record.TotalBytes
                ErrorText = If(Success, "", Record.[Error])
                '旧下载路径（宿主 LoaderDownload）的 NetFile 在事件发出时可能还没来得及回写进度：按落地文件长度补全
                Dim LegacyTotals = PluginDownloadManager.GetLegacyTotals(Name)
                If LegacyTotals IsNot Nothing Then
                    If LegacyTotals(0) > BytesReceived Then BytesReceived = LegacyTotals(0)
                    If LegacyTotals(1) > TotalBytes Then TotalBytes = LegacyTotals(1)
                End If
            End If
        Else
            Dim Record = PluginDownloadManager.FinishLauncherTask(Name, Success)
            If Record IsNot Nothing Then
                TaskId = Record.Id
                Source = "launcher"
                BytesReceived = Record.BytesReceived
                TotalBytes = Record.TotalBytes
                ErrorText = Record.[Error]
            End If
        End If
        For Each Entry In PluginDownloadHandlers.ToList()
            Try
                Entry.Handler.OnDownloadFinished(Name, Success)
                Entry.Owner.AddEvent("OnDownloadFinished(" & Name & ", " & Success & ")")
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnDownloadFinished", ex)
            End Try
        Next
        EmitPluginEvent(PluginEvents.DownloadFinished, Name, Success, TaskId, Source, Name, BytesReceived, TotalBytes, ErrorText)
    End Sub

    ''' <summary>关闭启动器前询问插件；返回 True 表示有插件要求取消关闭。</summary>
    Public Function RaiseClosing() As Boolean
        Dim Cancel As Boolean = False
        EmitPluginEvent(PluginEvents.Closing)
        For Each Entry In PluginClosingHandlers.ToList()
            Try
                If Entry.Handler.OnClosing() Then Cancel = True
            Catch ex As Exception
                NotePluginFailure(Entry.Owner, "事件 OnClosing", ex)
            End Try
        Next
        Return Cancel
    End Function

    ' ================= 插件安装 / 卸载事件（v6.4） =================

    ''' <summary>插件已安装或升级完成（在导入管线写盘、刷新之后触发）。</summary>
    Public Sub RaisePluginInstalled(Info As PluginInfo)
        If Info Is Nothing Then Return
        EmitPluginEvent(PluginEvents.PluginInstalled, If(Info.Id, ""), If(Info.Version, ""))
    End Sub

    ''' <summary>插件已被卸载（Host.Plugins.Uninstall 成功后触发）。</summary>
    Public Sub RaisePluginUninstalled(Id As String, Version As String)
        EmitPluginEvent(PluginEvents.PluginUninstalled, If(Id, ""), If(Version, ""))
    End Sub

    ' ================= 热重载（v4） =================

    Private _Watcher As FileSystemWatcher = Nothing
    Private _WatcherTimer As Timers.Timer = Nothing

    ''' <summary>开始监视插件目录，plugin.json 变化后自动重载全部插件。</summary>
    Public Sub StartWatcher()
        If _Watcher IsNot Nothing Then Return
        Try
            Directory.CreateDirectory(PathPluginRoot)
            _Watcher = New FileSystemWatcher(PathPluginRoot, "*.json")
            _Watcher.IncludeSubdirectories = True
            _Watcher.NotifyFilter = NotifyFilters.LastWrite Or NotifyFilters.FileName Or NotifyFilters.Size
            Dim Queue As FileSystemEventHandler = Sub(Sender, Args)
                                                      Dim E = TryCast(Args, FileSystemEventArgs)
                                                      If E IsNot Nothing AndAlso IsPluginStateFile(E.FullPath) Then Return
                                                      QueueReload()
                                                  End Sub
            AddHandler _Watcher.Changed, Queue
            AddHandler _Watcher.Created, Queue
            AddHandler _Watcher.Deleted, Queue
            AddHandler _Watcher.Renamed, Sub(Sender, Args)
                                             Dim R = TryCast(Args, RenamedEventArgs)
                                             If R IsNot Nothing AndAlso (IsPluginStateFile(R.FullPath) OrElse IsPluginStateFile(R.OldFullPath)) Then Return
                                             QueueReload()
                                         End Sub
            _Watcher.EnableRaisingEvents = True
            _WatcherTimer = New Timers.Timer(700) With {.AutoReset = False}
            AddHandler _WatcherTimer.Elapsed, Sub(Sender, Args) DoHotReload()
        Catch ex As Exception
            Logger.Error(ex, "启动插件热重载监视失败", LogBehavior.None)
        End Try
    End Sub

    Private Sub StopWatcher()
        Try
            If _Watcher IsNot Nothing Then
                _Watcher.EnableRaisingEvents = False
                _Watcher.Dispose()
                _Watcher = Nothing
            End If
            If _WatcherTimer IsNot Nothing Then
                _WatcherTimer.Stop()
                _WatcherTimer.Dispose()
                _WatcherTimer = Nothing
            End If
        Catch
            '忽略
        End Try
    End Sub

    Private Sub QueueReload()
        Try
            If _WatcherTimer Is Nothing Then Return
            _WatcherTimer.Stop()
            _WatcherTimer.Start()
        Catch
            '忽略
        End Try
    End Sub

    Private Sub DoHotReload()
        Try
            Dim LoadedNames = Plugins.Where(Function(P) P.Loaded).Select(Function(P) P.DisplayName).ToList()
            ModBase.RunInUi(Sub()
                                Try
                                    If RefreshAsync(True) AndAlso LoadedNames.Count > 0 Then
                                        ModMain.Hint("插件正在后台热重载：" & String.Join("、", LoadedNames), HintType.Blue, True)
                                    End If
                                Catch ex As Exception
                                    Logger.Error(ex, "热重载插件失败", LogBehavior.None)
                                End Try
                            End Sub)
        Catch ex As Exception
            Logger.Error(ex, "热重载插件失败", LogBehavior.None)
        End Try
    End Sub

    ''' <summary>
    ''' 读取某个插件的设置值（未保存过时返回 DefaultValue）。
    ''' </summary>
    Public Function GetSetting(Info As PluginInfo, Key As String, Optional DefaultValue As Object = Nothing) As Object
        Try
            If Info Is Nothing OrElse Not File.Exists(PathSettingsFile) Then Return DefaultValue
            Dim Json = JObject.Parse(File.ReadAllText(PathSettingsFile, Encoding.UTF8))
            Dim Sect = Json.Value(Of JObject)(Info.Id)
            If Sect Is Nothing Then Return DefaultValue
            Dim Token = Sect(Key)
            If Token Is Nothing Then Return DefaultValue
            Select Case Token.Type
                Case JTokenType.Boolean : Return Sect.Value(Of Boolean)(Key)
                Case JTokenType.Integer : Return Sect.Value(Of Long)(Key)
                Case JTokenType.Float : Return Sect.Value(Of Double)(Key)
                Case JTokenType.Null : Return DefaultValue
                Case Else : Return Sect.Value(Of String)(Key)
            End Select
        Catch ex As Exception
            Logger.Error(ex, "读取插件设置失败", LogBehavior.None)
            Return DefaultValue
        End Try
    End Function

    ''' <summary>
    ''' 保存某个插件的设置值。
    ''' </summary>
    Public Sub SetSetting(Info As PluginInfo, Key As String, Value As Object)
        If Info Is Nothing OrElse String.IsNullOrWhiteSpace(Key) Then Return
        Try
            Dim Json As JObject
            If File.Exists(PathSettingsFile) Then
                Json = JObject.Parse(File.ReadAllText(PathSettingsFile, Encoding.UTF8))
            Else
                Json = New JObject
            End If
            Dim Sect = Json.Value(Of JObject)(Info.Id)
            If Sect Is Nothing Then
                Sect = New JObject
                Json(Info.Id) = Sect
            End If
            If Value Is Nothing Then
                Sect(Key) = JValue.CreateNull()
            Else
                Sect(Key) = JToken.FromObject(Value)
            End If
            Directory.CreateDirectory(PathPluginRoot)
            File.WriteAllText(PathSettingsFile, Json.ToString(), New UTF8Encoding(False))
        Catch ex As Exception
            Logger.Error(ex, "保存插件设置失败", LogBehavior.None)
        End Try
    End Sub

    ' ================= 内嵌 UI（v4） =================

    ''' <summary>把插件注册的主页卡片渲染到指定面板。</summary>
    Public Sub RenderHomeCards(Panel As Object)
        RenderCards(PluginHomeCards, TryCast(Panel, System.Windows.Controls.Panel))
    End Sub

    ''' <summary>把插件注册的设置页卡片渲染到指定面板。</summary>
    Public Sub RenderSettingsCards(Panel As Object)
        RenderCards(PluginSettingsCards, TryCast(Panel, System.Windows.Controls.Panel))
    End Sub

    Private Sub RenderCards(Cards As List(Of PluginCardInfo), Target As System.Windows.Controls.Panel)
        If Target Is Nothing Then Return
        Target.Children.Clear()
        For Each C In Cards.ToList()
            Try
                Dim Content = C.Factory()
                Dim Elem = TryCast(Content, FrameworkElement)
                If Elem Is Nothing Then Continue For
                Dim Card As New MyCard With {.Title = C.DisplayTitle, .Margin = New Thickness(0, 0, 0, 15)}
                Elem.Margin = New Thickness(15, 38, 15, 15)
                Card.Children.Add(Elem)
                Target.Children.Add(Card)
            Catch ex As Exception
                Logger.Error(ex, "渲染插件卡片失败：" & C.DisplayTitle, LogBehavior.None)
            End Try
        Next
    End Sub


    ' ================= API v5 基础设施 =================

    ''' <summary>API v5：细化权限（plugin.json 的 permissions 写成对象时才有内容）。</summary>
    Public Class PermissionDetail
        Public HasDetail As Boolean
        ''' <summary>net 允许访问的主机，支持 *.example.com 与 * 。</summary>
        Public ReadOnly Hosts As New List(Of String)
        ''' <summary>net 写成 true 或字符串时表示「任意主机」（v7.4，安全审计 V7）。</summary>
        Public NetAny As Boolean
        ''' <summary>files 允许读取的路径（支持 * 通配）。</summary>
        Public ReadOnly ReadPaths As New List(Of String)
        ''' <summary>files 允许写入的路径（支持 * 通配）。</summary>
        Public ReadOnly WritePaths As New List(Of String)
    End Class

    ''' <summary>把清单里的字符串或字符串数组统一读成列表。</summary>
    Private Function ReadStringList(Token As JToken) As List(Of String)
        Dim Result As New List(Of String)
        If Token Is Nothing Then Return Result
        Dim Items = TryCast(Token, JArray)
        If Items IsNot Nothing Then
            For Each Item In Items
                Dim Text = Item.ToString().Trim()
                If Text <> "" Then Result.Add(Text)
            Next
        Else
            Dim JValueToken = TryCast(Token, JValue)
            If JValueToken Is Nothing Then Return Result
            Dim Text = JValueToken.ToString().Trim()
            If Text <> "" Then Result.Add(Text)
        End If
        Return Result
    End Function

    ''' <summary>主机名是否匹配模式（支持 *.example.com 与 *）。</summary>
    Public Function MatchHostPattern(Host As String, Pattern As String) As Boolean
        If String.IsNullOrWhiteSpace(Pattern) Then Return False
        Dim H = Host.Trim().ToLowerInvariant()
        Dim P = Pattern.Trim().ToLowerInvariant()
        If P = "*" Then Return True
        If P.StartsWith("*.") Then Return H = P.Substring(2) OrElse H.EndsWith(P.Substring(1), StringComparison.OrdinalIgnoreCase)
        Return String.Equals(H, P, StringComparison.OrdinalIgnoreCase)
    End Function

    ''' <summary>路径是否匹配模式（相对路径按启动器目录解析，末尾反斜杠表示整个目录；仅支持 * 作为段内通配符）。</summary>
    Public Function PathMatches(Pattern As String, FullPath As String) As Boolean
        If String.IsNullOrWhiteSpace(Pattern) OrElse String.IsNullOrWhiteSpace(FullPath) Then Return False
        Dim P = Pattern.Trim().Replace("/", "\")
        Dim F = FullPath.Trim().Replace("/", "\")
        Try
            F = IO.Path.GetFullPath(F)
        Catch
            Return False
        End Try
        If P.Contains(":") AndAlso Not (P.Length >= 3 AndAlso Char.IsLetter(P(0)) AndAlso P(1) = ":"c AndAlso P(2) = "\"c) Then
            Return False
        End If
        Dim IsDirPattern As Boolean = P.EndsWith("\")
        If Not P.Contains("*") Then
            Try
                If Not IO.Path.IsPathRooted(P) Then
                    P = IO.Path.GetFullPath(IO.Path.Combine(New IO.DirectoryInfo(Paths.BaseThenName).FullName, P))
                Else
                    P = IO.Path.GetFullPath(P)
                End If
            Catch
                Return False
            End Try
            If IsDirPattern Then
                If Not P.EndsWith("\") Then P &= "\"
                Return F.StartsWith(P, StringComparison.OrdinalIgnoreCase)
            End If
            Return String.Equals(F, P, StringComparison.OrdinalIgnoreCase) OrElse F.StartsWith(P & "\", StringComparison.OrdinalIgnoreCase)
        End If
        Dim CleanP As String = If(IsDirPattern, P.TrimEnd("\"c), P)
        If String.IsNullOrEmpty(CleanP) Then Return False
        Dim FirstWild As Integer = CleanP.IndexOf("*"c)
        Dim LastSepBeforeWild As Integer = CleanP.LastIndexOf("\"c, FirstWild)
        Dim PrefixRaw As String = If(LastSepBeforeWild >= 0, CleanP.Substring(0, LastSepBeforeWild + 1), "")
        Dim WildTail As String = If(LastSepBeforeWild >= 0, CleanP.Substring(LastSepBeforeWild + 1), CleanP)
        Dim NormPrefix As String
        Try
            If IO.Path.IsPathRooted(CleanP) Then
                If LastSepBeforeWild < 0 Then Return False
                NormPrefix = IO.Path.GetFullPath(PrefixRaw)
            Else
                Dim BaseDir = New IO.DirectoryInfo(Paths.BaseThenName).FullName
                NormPrefix = If(PrefixRaw = "", IO.Path.GetFullPath(BaseDir), IO.Path.GetFullPath(IO.Path.Combine(BaseDir, PrefixRaw)))
            End If
        Catch
            Return False
        End Try
        If Not NormPrefix.EndsWith("\") Then NormPrefix &= "\"
        Dim InvalidChars = IO.Path.GetInvalidFileNameChars()
        Dim Segments = WildTail.Split("\"c)
        Dim RegexParts As New List(Of String)(Segments.Length)
        For Each RawSeg In Segments
            If String.IsNullOrEmpty(RawSeg) OrElse RawSeg = "." OrElse RawSeg = ".." Then Return False
            For Each C As Char In RawSeg
                If C <> "*"c AndAlso Array.IndexOf(InvalidChars, C) >= 0 Then Return False
            Next
            Dim Seg As String = RawSeg
            Do While Seg.Contains("**")
                Seg = Seg.Replace("**", "*")
            Loop
            Dim Pieces = Seg.Split("*"c)
            For i As Integer = 0 To Pieces.Length - 1
                Pieces(i) = System.Text.RegularExpressions.Regex.Escape(Pieces(i))
            Next
            RegexParts.Add(String.Join("[^\\]*", Pieces))
        Next
        Dim RegexPattern As String = "^" & System.Text.RegularExpressions.Regex.Escape(NormPrefix) &
                                     String.Join("\\", RegexParts) &
                                     If(IsDirPattern, "\\.*$", "$")
        Try
            Return System.Text.RegularExpressions.Regex.IsMatch(
                F,
                RegexPattern,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase Or System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(200))
        Catch
            Return False
        End Try
    End Function

    ''' <summary>计算一段文本的 SHA-256（小写十六进制），用于签名载荷里的清单指纹（v7.4，安全审计 V8）。</summary>
    Public Function Sha256OfText(Value As String) As String
        Try
            Using Sha = Security.Cryptography.SHA256.Create()
                Dim Bytes = Sha.ComputeHash(Encoding.UTF8.GetBytes(If(Value, "")))
                Dim Builder As New Text.StringBuilder()
                For Each B In Bytes
                    Builder.Append(B.ToString("x2"))
                Next
                Return Builder.ToString()
            End Using
        Catch ex As Exception
            Logger.Warn(ex, "计算文本 sha256 失败", LogBehavior.None)
            Return ""
        End Try
    End Function

    ''' <summary>计算文件的 SHA-256（小写十六进制）；失败返回空字符串。</summary>
    Public Function Sha256OfFile(FilePath As String) As String
        Try
            Using Stream = IO.File.OpenRead(FilePath)
                Using Sha = Security.Cryptography.SHA256.Create()
                    Dim Bytes = Sha.ComputeHash(Stream)
                    Dim Builder As New Text.StringBuilder()
                    For Each B In Bytes
                        Builder.Append(B.ToString("x2"))
                    Next
                    Return Builder.ToString()
                End Using
            End Using
        Catch
            Return ""
        End Try
    End Function

    ''' <summary>检查网址是否在插件的 net 白名单里（旧式无 Detail 的清单保持兼容放行；有 Detail 时未列 hosts 且非 NetAny 一律拒绝）。</summary>
    Public Sub EnsureHostAllowed(Info As PluginInfo, Url As String)
        If Info Is Nothing OrElse Not Info.Detail.HasDetail Then Return
        If Info.Detail.Hosts.Count = 0 AndAlso Not Info.Detail.NetAny Then
            'v7.4（安全审计 V7）：写了 net 却没给出主机（含键名拼错）→ 一律拒绝，不再 fail-open
            Throw New UnauthorizedAccessException("插件 " & Info.DisplayName & " 声明了 net 权限，但没有列出可访问的主机（plugin.json 的 permissions.net 应写成 {""hosts"": [ … ]} 或 true），已拒绝：" & Url)
        End If
        Dim Host As String = ""
        Try
            Host = New Uri(Url).Host
        Catch
        End Try
        If Host = "" Then Throw New ArgumentException("无效的网址：" & Url)
        'v7.5（安全审计 3.8 N1）：net 写成 true = 允许任意主机（此前 NetAny 只用于跳过空列表报错，导致 true 全拒）
        If Info.Detail.NetAny Then Return
        If Info.Detail.Hosts.Any(Function(P) MatchHostPattern(Host, P)) Then Return
        ' net.dynamic：清单里没列出的主机，可以在运行时逐个向用户申请
        If Info.HasPermission("net.dynamic") Then
            If IsHostApproved(Info, Host) Then Return
            Dim Allow As Boolean = False
            Try
                ModBase.RunInUiWait(Sub()
                                        Dim Choice As Integer = ModMain.MyMsgBox(
                                            $"插件「{Info.DisplayName}」想访问网络主机：{vbCrLf}{Host}{vbCrLf}{vbCrLf}" &
                                            $"它声明的固定主机：{String.Join("、", Info.Detail.Hosts)}{vbCrLf}" &
                                            "批准后这个主机对该插件长期有效，可以在「插件设置」里撤销。",
                                            "插件申请访问网络", "允许", "拒绝")
                                        Allow = (Choice = 1)
                                    End Sub)
            Catch ex As Exception
                Logger.Error(ex, "插件动态网络授权失败", LogBehavior.None)
            End Try
            If Allow Then
                ApproveHost(Info, Host)
                Logger.Info($"[插件 {Info.DisplayName}] 已授权访问主机 {Host}")
                Return
            End If
            Info.AddEvent($"用户拒绝访问主机：{Host}")
            Throw New UnauthorizedAccessException($"插件 {Info.DisplayName} 申请访问 {Host} 被拒绝")
        End If
        Info.AddEvent($"拦截未授权的网络请求：{Host}")
        Throw New UnauthorizedAccessException($"插件 {Info.DisplayName} 的 net 权限只允许 {String.Join("、", Info.Detail.Hosts)}，已拦截 {Host}")
    End Sub

    ''' <summary>
    ''' API v6：事件名常量。插件用 Host.Events.On(PluginEvents.游戏启动前, Sub(info) ...) 订阅，
    ''' 也可以直接写字符串（事件名不区分大小写）。
    ''' </summary>
    Public Class PluginEvents
        Public Const LauncherReady As String = "启动器就绪"
        Public Const PageChanged As String = "页面切换"
        Public Const GameLaunching As String = "游戏启动前"
        Public Const GameLaunched As String = "游戏启动后"
        Public Const GameExited As String = "游戏退出"
        Public Const InstanceChanged As String = "实例切换"
        Public Const ThemeChanged As String = "主题切换"
        Public Const LinkRoomCreated As String = "联机创建"
        Public Const LinkRoomJoined As String = "联机加入"
        Public Const LinkRoomClosed As String = "联机关闭"
        Public Const DownloadStarted As String = "下载开始"
        Public Const DownloadFinished As String = "下载完成"
        ''' <summary>API v12：下载进度（节流：同一任务约 500 毫秒最多一次，终态必发一次）。</summary>
        Public Const DownloadProgress As String = "下载进度"
        Public Const Closing As String = "关闭前"
        Public Const PluginInstalled As String = "插件安装"
        Public Const PluginUninstalled As String = "插件卸载"

        ''' <summary>全部事件名。</summary>
        Public Shared Function All() As String()
            Return {LauncherReady, PageChanged, GameLaunching, GameLaunched, GameExited, InstanceChanged, ThemeChanged,
                    LinkRoomCreated, LinkRoomJoined, LinkRoomClosed, DownloadStarted, DownloadFinished, DownloadProgress, Closing,
                    PluginInstalled, PluginUninstalled}
        End Function

        ''' <summary>事件的参数签名（开发模式控制台显示用）。</summary>
        Public Shared Function GetSignature(EventName As String) As String
            Select Case If(EventName, "").ToLowerInvariant()
                Case LauncherReady.ToLowerInvariant()
                    Return "()"
                Case PageChanged.ToLowerInvariant()
                    Return "(page As Integer, subType As Integer, info As PluginPageChangeInfo)"
                Case GameLaunching.ToLowerInvariant()
                    Return "(info As PluginLaunchInfo)"
                Case GameLaunched.ToLowerInvariant()
                    Return "(info As PluginLaunchInfo, launchTimeUtc As DateTime)"
                Case GameExited.ToLowerInvariant()
                    Return "(info As PluginLaunchInfo, exitCode As Integer, durationMs As Long, crashed As Boolean, crashReportPath As String)"
                Case InstanceChanged.ToLowerInvariant()
                    Return "(instanceName As String)"
                Case ThemeChanged.ToLowerInvariant()
                    Return "(isDark As Boolean)"
                Case LinkRoomCreated.ToLowerInvariant()
                    Return "(invite As String)"
                Case LinkRoomJoined.ToLowerInvariant(), LinkRoomClosed.ToLowerInvariant(), Closing.ToLowerInvariant()
                    Return "()"
                Case DownloadStarted.ToLowerInvariant()
                    Return "(target As String, taskId As String, source As String, name As String)"
                Case DownloadFinished.ToLowerInvariant()
                    Return "(target As String, success As Boolean, taskId As String, source As String, name As String, bytesReceived As Long, totalBytes As Long, error As String)"
                Case DownloadProgress.ToLowerInvariant()
                    Return "(taskId As String, name As String, bytesReceived As Long, totalBytes As Long, state As String)"
                Case PluginInstalled.ToLowerInvariant(), PluginUninstalled.ToLowerInvariant()
                    Return "(pluginId As String, version As String)"
                Case Else
                    Return "(...)"
            End Select
        End Function
    End Class

    ''' <summary>
    ''' API v6：开发模式实时日志。插件页「开发模式」分区与控制台读取这里的内容，
    ''' 记录事件触发、宿主 API 调用、被拦截的操作和插件异常。
    ''' </summary>
    Public Class PluginDevLog
        Public Const LevelTrace As Integer = 0
        Public Const LevelInfo As Integer = 1
        Public Const LevelWarn As Integer = 2
        Public Const LevelError As Integer = 3

        Public Class Entry
            Public Time As Date = Date.Now
            Public Level As Integer = LevelInfo
            Public Source As String = ""
            Public Text As String = ""
            Public ReadOnly Property Display As String
                Get
                    Dim Mark As String
                    Select Case Level
                        Case LevelError
                            Mark = "错误"
                        Case LevelWarn
                            Mark = "警告"
                        Case LevelTrace
                            Mark = "追踪"
                        Case Else
                            Mark = "信息"
                    End Select
                    Return $"{Time:HH:mm:ss.fff} [{Mark}] {Source}：{Text}"
                End Get
            End Property
        End Class

        Private Const Capacity As Integer = 4000
        Private Shared ReadOnly _Lock As New Object
        Private Shared ReadOnly _Items As New List(Of Entry)
        ''' <summary>有新日志时触发（可能在任意线程）。</summary>
        Public Shared Event Changed()

        Public Shared Sub Write(Level As Integer, Source As String, Text As String)
            Try
                SyncLock _Lock
                    _Items.Add(New Entry With {.Time = Date.Now, .Level = Level, .Source = If(Source, ""), .Text = If(Text, "")})
                    If _Items.Count > Capacity Then _Items.RemoveRange(0, _Items.Count - Capacity)
                End SyncLock
                RaiseEvent Changed()
            Catch
                '开发日志本身不允许影响主流程
            End Try
        End Sub

        Public Shared Sub Trace(Source As String, Text As String)
            Write(LevelTrace, Source, Text)
        End Sub

        Public Shared Sub Info(Source As String, Text As String)
            Write(LevelInfo, Source, Text)
        End Sub

        Public Shared Sub Warn(Source As String, Text As String)
            Write(LevelWarn, Source, Text)
        End Sub

        Public Shared Sub [Error](Source As String, Text As String)
            Write(LevelError, Source, Text)
        End Sub

        ''' <summary>取一份快照；MinLevel 为最低级别，SourceFilter 为空表示不过滤。</summary>
        Public Shared Function Snapshot(Optional MinLevel As Integer = LevelTrace, Optional SourceFilter As String = Nothing, Optional MaxCount As Integer = 800) As List(Of Entry)
            Dim Result As New List(Of Entry)
            SyncLock _Lock
                For i = _Items.Count - 1 To 0 Step -1
                    If Result.Count >= MaxCount Then Exit For
                    Dim Item = _Items(i)
                    If Item.Level < MinLevel Then Continue For
                    If Not String.IsNullOrWhiteSpace(SourceFilter) AndAlso
                       Item.Source.IndexOf(SourceFilter.Trim(), StringComparison.OrdinalIgnoreCase) < 0 AndAlso
                       Item.Text.IndexOf(SourceFilter.Trim(), StringComparison.OrdinalIgnoreCase) < 0 Then Continue For
                    Result.Add(Item)
                Next
            End SyncLock
            Result.Reverse()
            Return Result
        End Function

        Public Shared Sub Clear()
            SyncLock _Lock
                _Items.Clear()
            End SyncLock
            RaiseEvent Changed()
        End Sub
    End Class

''' <summary>API v12：一次事件投递的元数据与参数。</summary>
Public Class PluginEventEnvelope
    ''' <summary>全局单调递增的事件编号（从 1 开始；宿主事件与插件事件共用同一计数器；按入队顺序分配）。</summary>
    Public Property EventId As Long = 0
    ''' <summary>事件名（与订阅时使用的名字一致）。</summary>
    Public Property EventName As String = ""
    ''' <summary>事件发生时间（UTC，Kind = Utc；在入队时生成）。</summary>
    Public Property TimeUtc As DateTime
    ''' <summary>事件参数（按位置）。旧式 On 处理器收到的是它的前 N 个参数。</summary>
    Public Property Args As Object() = New Object() {}
End Class

''' <summary>API v12：带元数据的宿主事件处理器。通过 Host.Events.OnEnvelope 订阅。</summary>
Public Delegate Sub PluginEventHandler(Envelope As PluginEventEnvelope)

''' <summary>API v12：宿主事件的后台单线程分发器（全局唯一；线程名 PCL-PluginEvents）。</summary>
Friend Class PluginEventDispatcher
    Private Class WorkItem
        Public Target As PluginEventBus
        Public Envelope As PluginEventEnvelope
        Public Handlers As List(Of PluginEventBus.Subscription)
    End Class

    Private Shared ReadOnly Queue As New System.Collections.Concurrent.ConcurrentQueue(Of WorkItem)
    Private Shared ReadOnly Signal As New System.Threading.AutoResetEvent(False)
    Private Shared ReadOnly StartLock As New Object()
    Private Shared ReadOnly PublishLock As New Object()
    Private Shared WorkerStarted As Boolean
    Private Shared NextId As Long = 0

    Friend Shared Function NextEventId() As Long
        '所有事件（宿主事件与插件 Emit/EmitAsync）的编号都在同一把发布锁内分配
        SyncLock PublishLock
            NextId += 1
            Return NextId
        End SyncLock
    End Function

    ''' <summary>为一次插件事件（Host.Events.Emit / EmitAsync）生成信封：EventId 取全局计数，时间取 UTC 当前时刻。</summary>
    Friend Shared Function NewEnvelope(EventName As String, Args As Object()) As PluginEventEnvelope
        Return New PluginEventEnvelope With {
            .EventId = NextEventId(),
            .EventName = If(EventName, ""),
            .TimeUtc = DateTime.UtcNow,
            .Args = If(Args, New Object() {})
        }
    End Function

    ''' <summary>宿主事件发布：在锁内分配 EventId、建信封、按总线捕获订阅快照并入队，保证 EventId 顺序 = 入队顺序 = 投递顺序；入队后的退订或新订阅不影响已排队事件。</summary>
    Friend Shared Function Publish(Buses As List(Of PluginEventBus), EventName As String, Args As Object()) As Long
        SyncLock PublishLock
            Dim Envelope = NewEnvelope(EventName, Args)
            If Buses IsNot Nothing AndAlso Buses.Count > 0 Then
                Dim Queued As Boolean = False
                For Each Bus As PluginEventBus In Buses
                    If Bus Is Nothing Then Continue For
                    Dim Snapshot As List(Of PluginEventBus.Subscription) = Bus.TakeSnapshot(EventName)
                    If Snapshot.Count = 0 Then Continue For
                    Queue.Enqueue(New WorkItem With {.Target = Bus, .Envelope = Envelope, .Handlers = Snapshot})
                    Queued = True
                Next
                If Queued Then
                    EnsureWorker()
                    Signal.Set()
                End If
            End If
            Return Envelope.EventId
        End SyncLock
    End Function

    Private Shared Sub EnsureWorker()
        If WorkerStarted Then Return
        SyncLock StartLock
            If WorkerStarted Then Return
            Dim T As New System.Threading.Thread(AddressOf Worker) With {.IsBackground = True, .Name = "PCL-PluginEvents"}
            T.Start()
            WorkerStarted = True
        End SyncLock
    End Sub

    Private Shared Sub Worker()
        Do
            Signal.WaitOne()
            Dim Item As WorkItem = Nothing
            Do While Queue.TryDequeue(Item)
                Try
                    If Item.Target IsNot Nothing AndAlso Item.Envelope IsNot Nothing Then Item.Target.EmitEnvelope(Item.Envelope, Item.Handlers)
                Catch ex As Exception
                    Logger.Error(ex, "插件事件后台分发失败：" & If(Item.Envelope Is Nothing, "", Item.Envelope.EventName), LogBehavior.None)
                End Try
            Loop
        Loop
    End Sub
End Class

    ''' <summary>
    ''' API v6：事件总线。插件用 Host.Events.On("事件名", Sub(...) ...) 订阅。
    ''' 支持优先级（数值大的先执行）、一次性订阅（捕获快照时认领并移除，保证只执行一次）与异步分发。
    ''' </summary>
    Public Class PluginEventBus
        '属于哪个插件（用于把处理器异常计入该插件的熔断计数）
        Friend Property OwnerInfo As ModPlugin.PluginInfo

        Friend Class Subscription
            Public Handler As [Delegate]
            Public Priority As Integer
            Public OnlyOnce As Boolean
            Public Owner As String
            Public Envelope As Boolean
            Public Claimed As Boolean
        End Class

        Private ReadOnly _Handlers As New Dictionary(Of String, List(Of Subscription))(StringComparer.OrdinalIgnoreCase)

        ''' <summary>订阅事件。Priority 越大越先执行；OnlyOnce 为 True 时只执行一次。</summary>
        ''' <summary>v5 兼容重载：等价于优先级 0、非一次性、无所有者。</summary>
        ''' <remarks>v6 给 On 增加了可选参数，CLR 签名随之变化；已编译的 v5 插件仍按两参数调用，必须保留这个重载，否则会抛 MissingMethodException。</remarks>
        Public Sub [On](EventName As String, Handler As [Delegate])
            [On](EventName, Handler, 0, False, "")
        End Sub

        Public Sub [On](EventName As String, Handler As [Delegate], Optional Priority As Integer = 0, Optional OnlyOnce As Boolean = False, Optional Owner As String = "")
            If String.IsNullOrWhiteSpace(EventName) OrElse Handler Is Nothing Then Return
            'v7：事件总线同样受 events 权限约束，否则「实现 IPclPluginEvents」的闸门可以被绕开
            If OwnerInfo IsNot Nothing AndAlso Not OwnerInfo.HasPermission("events") Then
                OwnerInfo.AddEvent($"没有 events 权限，订阅被拒绝：{EventName}")
                PluginDevLog.Trace("事件总线", $"拒绝订阅 {EventName}：缺少 events 权限")
                Return
            End If
            SyncLock _Handlers
                Dim Items As List(Of Subscription) = Nothing
                If Not _Handlers.TryGetValue(EventName, Items) Then
                    Items = New List(Of Subscription)
                    _Handlers(EventName) = Items
                End If
                Items.Add(New Subscription With {.Handler = Handler, .Priority = Priority, .OnlyOnce = OnlyOnce, .Owner = If(Owner, "")})
            End SyncLock
            PluginDevLog.Trace("事件总线", $"订阅 {EventName}{PluginEvents.GetSignature(EventName)}（优先级 {Priority}{If(OnlyOnce, "，一次性", "")}）")
        End Sub

        ''' <summary>订阅一次性事件。</summary>
        Public Sub Once(EventName As String, Handler As [Delegate], Optional Priority As Integer = 0)
            [On](EventName, Handler, Priority, True)
        End Sub

        ''' <summary>API v12：订阅带元数据的宿主事件（处理器收到 PluginEventEnvelope，含 EventId / TimeUtc / Args）。</summary>
        Public Sub OnEnvelope(EventName As String, Handler As PluginEventHandler, Optional Priority As Integer = 0, Optional OnlyOnce As Boolean = False)
            If String.IsNullOrWhiteSpace(EventName) OrElse Handler Is Nothing Then Return
            If OwnerInfo IsNot Nothing AndAlso Not OwnerInfo.HasPermission("events") Then
                OwnerInfo.AddEvent($"没有 events 权限，订阅被拒绝：{EventName}")
                PluginDevLog.Trace("事件总线", $"拒绝订阅 {EventName}：缺少 events 权限")
                Return
            End If
            SyncLock _Handlers
                Dim Items As List(Of Subscription) = Nothing
                If Not _Handlers.TryGetValue(EventName, Items) Then
                    Items = New List(Of Subscription)
                    _Handlers(EventName) = Items
                End If
                Items.Add(New Subscription With {.Handler = Handler, .Priority = Priority, .OnlyOnce = OnlyOnce, .Owner = "", .Envelope = True})
            End SyncLock
            PluginDevLog.Trace("事件总线", $"订阅 {EventName}（信封，优先级 {Priority}{If(OnlyOnce, "，一次性", "")}）")
        End Sub

        ''' <summary>取消订阅。</summary>
        Public Sub Off(EventName As String, Handler As [Delegate])
            If String.IsNullOrWhiteSpace(EventName) OrElse Handler Is Nothing Then Return
            SyncLock _Handlers
                Dim Items As List(Of Subscription) = Nothing
                If _Handlers.TryGetValue(EventName, Items) Then
                    For i = Items.Count - 1 To 0 Step -1
                        If Items(i).Handler Is Handler Then Items.RemoveAt(i)
                    Next
                    If Items.Count = 0 Then _Handlers.Remove(EventName)
                End If
            End SyncLock
        End Sub

        ''' <summary>某个事件的订阅者数量。</summary>
        Public Function SubscriberCount(EventName As String) As Integer
            SyncLock _Handlers
                Dim Items As List(Of Subscription) = Nothing
                If _Handlers.TryGetValue(EventName, Items) Then Return Items.Count
            End SyncLock
            Return 0
        End Function

        ''' <summary>当前有订阅者的事件与订阅数（开发模式显示用）。</summary>
        Public Function SubscriberSummary() As List(Of String)
            Dim Result As New List(Of String)
            SyncLock _Handlers
                For Each Pair In _Handlers
                    Result.Add($"{Pair.Key}：{Pair.Value.Count} 个订阅")
                Next
            End SyncLock
            Result.Sort()
            Return Result
        End Function

        ''' <summary>触发事件，返回成功执行的处理器数量。处理器抛出的异常会被隔离并记入开发日志。</summary>
        ''' <summary>
        ''' 把事件参数适配到处理器声明的类型。
        ''' v5 插件订阅「页面切换」时按 (String, String) 声明，而 v6 内部统一传 Integer；
        ''' 直接 DynamicInvoke 会抛「Int32 无法转换为 String」，这里按目标参数类型做安全转换。
        ''' </summary>
        Private Shared Function AdaptArguments(Handler As [Delegate], Args As Object()) As Object()
            If Handler Is Nothing OrElse Args Is Nothing OrElse Args.Length = 0 Then Return Args
            Dim Params = Handler.Method.GetParameters()
            If Params.Length = 0 Then Return Args

            'ParamArray：把多余参数打包成数组
            Dim LastParam = Params(Params.Length - 1)
            Dim IsParamArray As Boolean = LastParam.GetCustomAttributes(GetType(ParamArrayAttribute), False).Length > 0
            If IsParamArray AndAlso Args.Length >= Params.Length Then
                Dim Packed(Params.Length - 1) As Object
                For i = 0 To Params.Length - 2
                    Packed(i) = ConvertValue(Args(i), Params(i).ParameterType)
                Next
                Dim Extra(Args.Length - Params.Length) As Object
                For i = Params.Length - 1 To Args.Length - 1
                    Extra(i - (Params.Length - 1)) = Args(i)
                Next
                Packed(Params.Length - 1) = Extra
                Return Packed
            End If

            'API v12：处理器声明了几个参数就传前几个（旧事件追加参数后，只声明旧签名的处理器仍可运行）
            Dim Count As Integer = Math.Min(Args.Length, Params.Length)
            Dim Result(Count - 1) As Object
            For i = 0 To Count - 1
                Result(i) = ConvertValue(Args(i), Params(i).ParameterType)
            Next
            Return Result
        End Function

        Private Shared Function ConvertValue(Value As Object, Target As Type) As Object
            If Value Is Nothing OrElse Target Is Nothing OrElse Target.IsInstanceOfType(Value) Then Return Value
            Try
                If Target Is GetType(String) Then Return Convert.ToString(Value)
                If Target.IsEnum Then Return [Enum].ToObject(Target, Convert.ToInt32(Value))
                If Value.GetType() Is GetType(String) Then Return Convert.ChangeType(Value, Target)
            Catch
                '转换失败就原样传进去，让处理器自己报错并被隔离
            End Try
            Return Value
        End Function
        Public Function Emit(EventName As String, ParamArray Args As Object()) As Integer
            If String.IsNullOrWhiteSpace(EventName) Then Return 0
            Return EmitEnvelope(PluginEventDispatcher.NewEnvelope(EventName, Args))
        End Function

        ''' <summary>API v12：捕获某个事件当前的处理器快照（按优先级降序，同优先级保持订阅顺序）。一次性订阅在捕获时即被认领并移除，保证只执行一次。</summary>
        Friend Function TakeSnapshot(EventName As String) As List(Of Subscription)
            Dim Result As New List(Of Subscription)
            If String.IsNullOrWhiteSpace(EventName) Then Return Result
            SyncLock _Handlers
                Dim Items As List(Of Subscription) = Nothing
                If _Handlers.TryGetValue(EventName, Items) AndAlso Items IsNot Nothing Then
                    Dim Claimed As List(Of Subscription) = Nothing
                    '按优先级降序（OrderByDescending 是稳定排序，同优先级保持订阅顺序）
                    For Each S As Subscription In Items.OrderByDescending(Function(X) X.Priority)
                        If S.OnlyOnce Then
                            '一次性订阅在捕获快照时原子认领并移除：快照尚未被处理时再次发布，也不会重复执行
                            If S.Claimed Then Continue For
                            S.Claimed = True
                            If Claimed Is Nothing Then Claimed = New List(Of Subscription)
                            Claimed.Add(S)
                        End If
                        Result.Add(S)
                    Next
                    If Claimed IsNot Nothing Then
                        For Each S As Subscription In Claimed
                            Items.Remove(S)
                        Next
                        If Items.Count = 0 Then _Handlers.Remove(EventName)
                    End If
                End If
            End SyncLock
            Return Result
        End Function

        ''' <summary>API v12：按信封投递（宿主后台线程与插件同步 Emit 共用）。Snapshot 为 Nothing 时在调用瞬间捕获处理器。</summary>
        Friend Function EmitEnvelope(Envelope As PluginEventEnvelope, Optional Snapshot As List(Of Subscription) = Nothing) As Integer
            If Envelope Is Nothing OrElse String.IsNullOrWhiteSpace(Envelope.EventName) Then Return 0
            Dim Args As Object() = If(Envelope.Args, New Object() {})
            If Snapshot Is Nothing Then Snapshot = TakeSnapshot(Envelope.EventName)
            Dim Executed As Integer = 0
            For Each Item In Snapshot
                Try
                    If Item.Envelope Then
                        CType(Item.Handler, PluginEventHandler).Invoke(Envelope)
                    Else
                        Item.Handler.DynamicInvoke(AdaptArguments(Item.Handler, Args))
                    End If
                    Executed += 1
                Catch ex As Exception
                    PluginDevLog.Error("事件总线", $"处理 {Envelope.EventName} 时出错：{ex.GetBaseException().Message}")
                    If OwnerInfo IsNot Nothing Then NotePluginFailure(OwnerInfo, "事件" & Envelope.EventName, ex)
                    Logger.Error(ex, "插件事件处理失败：" & Envelope.EventName, LogBehavior.None)
                End Try

            Next
            Return Executed
        End Function

        ''' <summary>异步触发事件（不阻塞调用方，处理器在主线程池里执行）。</summary>
        Public Sub EmitAsync(EventName As String, ParamArray Args As Object())
            Dim EventArgs = Args
            System.Threading.Tasks.Task.Run(Sub()
                                          Try
                                              Emit(EventName, EventArgs)
                                          Catch ex As Exception
                                              Logger.Error(ex, "异步分发插件事件失败：" & EventName, LogBehavior.None)
                                          End Try
                                      End Sub)
        End Sub
    End Class

    ''' <summary>
    ''' API v6：插件间服务注册表。插件 A 把实现注册进来，插件 B 通过接口类型取用。
    ''' 卸载插件时会自动清理它注册的服务。
    ''' </summary>
    Public Class PluginServiceRegistry
        Private Class Entry
            Public Value As Object
            Public Owner As String
        End Class

        Private ReadOnly _Lock As New Object
        Private ReadOnly _Services As New Dictionary(Of Type, List(Of Entry))

        Friend Sub RegisterService(ServiceType As Type, Value As Object, Owner As String)
            SyncLock _Lock
                Dim Items As List(Of Entry) = Nothing
                If Not _Services.TryGetValue(ServiceType, Items) Then
                    Items = New List(Of Entry)
                    _Services(ServiceType) = Items
                End If
                Items.Add(New Entry With {.Value = Value, .Owner = If(Owner, "")})
            End SyncLock
            PluginDevLog.Info("服务", $"注册 {ServiceType.Name}（来自 {Owner}）")
        End Sub

        Friend Sub UnregisterService(ServiceType As Type, Owner As String)
            SyncLock _Lock
                Dim Items As List(Of Entry) = Nothing
                If _Services.TryGetValue(ServiceType, Items) Then
                    For i = Items.Count - 1 To 0 Step -1
                        If String.Equals(Items(i).Owner, If(Owner, ""), StringComparison.OrdinalIgnoreCase) Then Items.RemoveAt(i)
                    Next
                    If Items.Count = 0 Then _Services.Remove(ServiceType)
                End If
            End SyncLock
        End Sub

        Friend Function GetService(ServiceType As Type) As Object
            SyncLock _Lock
                Dim Items As List(Of Entry) = Nothing
                If _Services.TryGetValue(ServiceType, Items) AndAlso Items.Count > 0 Then Return Items(Items.Count - 1).Value
            End SyncLock
            Return Nothing
        End Function

        Friend Function HasService(ServiceType As Type) As Boolean
            SyncLock _Lock
                Dim Items As List(Of Entry) = Nothing
                Return _Services.TryGetValue(ServiceType, Items) AndAlso Items.Count > 0
            End SyncLock
        End Function

        Friend Sub UnregisterByOwner(Owner As String)
            SyncLock _Lock
                For Each Pair In _Services.ToList()
                    Pair.Value.RemoveAll(Function(E) String.Equals(E.Owner, If(Owner, ""), StringComparison.OrdinalIgnoreCase))
                    If Pair.Value.Count = 0 Then _Services.Remove(Pair.Key)
                Next
            End SyncLock
        End Sub

        ''' <summary>当前注册的服务（开发模式显示用）。</summary>
        Public Function Describe() As List(Of String)
            Dim Result As New List(Of String)
            SyncLock _Lock
                For Each Pair In _Services
                    Result.Add($"{Pair.Key.Name} ← {Pair.Value(Pair.Value.Count - 1).Owner}")
                Next
            End SyncLock
            Result.Sort()
            Return Result
        End Function
    End Class

    ''' <summary>
    ''' API v6：插件访问服务注册表的入口（Host.Services）。
    ''' 用法：Host.Services.Register(Of IMyApi)(Me) / Host.Services.Get(Of IMyApi)()
    ''' </summary>
    Public Class PluginServiceAccessor
        Friend ReadOnly OwnerId As String

        Friend Sub New(OwnerId As String)
            Me.OwnerId = OwnerId
        End Sub

        Public Sub Register(Of T As Class)(Impl As T)
            If Impl Is Nothing Then Throw New ArgumentNullException(NameOf(Impl))
            ModPlugin.PluginServices.RegisterService(GetType(T), Impl, OwnerId)
        End Sub

        Public Sub Unregister(Of T As Class)()
            ModPlugin.PluginServices.UnregisterService(GetType(T), OwnerId)
        End Sub

        Public Function [Get](Of T As Class)() As T
            Return TryCast(ModPlugin.PluginServices.GetService(GetType(T)), T)
        End Function

        Public Function TryGet(Of T As Class)(ByRef Service As T) As Boolean
            Service = [Get](Of T)()
            Return Service IsNot Nothing
        End Function

        Public Function Has(Of T As Class)() As Boolean
            Return ModPlugin.PluginServices.HasService(GetType(T))
        End Function
    End Class

    ''' <summary>全局服务注册表。</summary>
    Public ReadOnly PluginServices As New PluginServiceRegistry

    ''' <summary>API v6：任务上下文。工作委托里用它上报进度、检查取消。</summary>
    Public Class PluginTaskContext
        Friend ReadOnly Loader As LoaderBase

        Friend Sub New(Loader As LoaderBase)
            Me.Loader = Loader
        End Sub

        ''' <summary>任务是否已被取消。</summary>
        Public ReadOnly Property Cancelled As Boolean
            Get
                Return Loader.State = LoadState.Canceled
            End Get
        End Property

        ''' <summary>上报进度（0~1）；Message 为空时只更新进度条。</summary>
        Public Sub Report(Value As Double, Optional Message As String = Nothing)
            Loader.Progress = Math.Max(0, Math.Min(1, Value))
            If Not String.IsNullOrEmpty(Message) Then Loader.Name = "插件任务：" & Message
        End Sub

        ''' <summary>已取消时抛出 OperationCanceledException，用于提前退出。</summary>
        Public Sub ThrowIfCancelled()
            If Cancelled Then Throw New OperationCanceledException("插件任务已取消")
        End Sub
    End Class

    ''' <summary>API v6：后台任务句柄。</summary>
    Public Class PluginTaskHandle
        Public ReadOnly Loader As LoaderBase

        Friend Sub New(Loader As LoaderBase)
            Me.Loader = Loader
        End Sub

        Public ReadOnly Property Progress As Double
            Get
                Return Loader.Progress
            End Get
        End Property

        Public ReadOnly Property State As LoadState
            Get
                Return Loader.State
            End Get
        End Property

        ''' <summary>取消任务。</summary>
        Public Sub Cancel()
            Try
                Loader.Cancel()
            Catch ex As Exception
                Logger.Error(ex, "取消插件任务失败", LogBehavior.None)
            End Try
        End Sub

        ''' <summary>3.10.7：逐文件取消的登记表；旧下载路径（未启用 Resume 且没有备用源）没有它。</summary>
        Friend DownloadBatch As PluginHost.PluginDownloadBatch

        ''' <summary>
        ''' 取消批量下载里的单个文件（3.10.7）：路径按实例相对路径归一化后匹配（与请求里的写法一致即可）。
        ''' 正在下载的文件会中止当前请求并记为 Canceled，其余文件继续；整批 Cancel() 语义不变。
        ''' 返回 False：路径不在本批次、该条已经结束、参数非法，或任务没有逐文件取消能力（旧下载路径）。
        ''' </summary>
        Public Function CancelFile(RelativePath As String) As Boolean
            Dim Batch = DownloadBatch
            If Batch Is Nothing Then Return False
            Return Batch.RequestCancel(RelativePath)
        End Function
        ''' <summary>等待任务结束（会抛出让任务失败时记录过的异常）。</summary>
        Public Sub Wait()
            Loader.WaitForExit()
        End Sub

        Private ReadOnly _CompletedHandlers As New List(Of Action(Of Object))
        Private _CompletedDone As Boolean
        Private _CompletedResult As Object

        ''' <summary>
        ''' 3.11：任务结束时触发一次——成功、失败、取消都会触发，参数是任务结果
        ''' （整合包安装给 PluginModpackResult，批量下载给 List(Of PluginDownloadItemResult)）。
        ''' 在任务线程上调用；如果在触发之后才订阅，也会立刻补发缓存的结果。
        ''' </summary>
        Public Custom Event Completed As Action(Of Object)
            AddHandler(Value As Action(Of Object))
                Dim Fire As Boolean = False
                Dim Cached As Object = Nothing
                SyncLock _CompletedHandlers
                    If _CompletedDone Then
                        Fire = True
                        Cached = _CompletedResult
                    Else
                        _CompletedHandlers.Add(Value)
                    End If
                End SyncLock
                If Fire Then InvokeCompleted(Value, Cached)
            End AddHandler
            RemoveHandler(Value As Action(Of Object))
                SyncLock _CompletedHandlers
                    _CompletedHandlers.Remove(Value)
                End SyncLock
            End RemoveHandler
            RaiseEvent(Value As Action(Of Object))
                InvokeCompleted(Value, Result)
            End RaiseEvent
        End Event

        ''' <summary>3.11：任务结果；还没结束时是 Nothing。</summary>
        Public ReadOnly Property Result As Object
            Get
                SyncLock _CompletedHandlers
                    Return _CompletedResult
                End SyncLock
            End Get
        End Property

        ''' <summary>任务已结束（成功、失败或取消）。</summary>
        Public ReadOnly Property IsCompleted As Boolean
            Get
                SyncLock _CompletedHandlers
                    Return _CompletedDone
                End SyncLock
            End Get
        End Property

        ''' <summary>3.11：把结果投递给所有订阅者，只投一次。</summary>
        Friend Sub Complete(Result As Object)
            Dim Handlers As Action(Of Object)()
            SyncLock _CompletedHandlers
                If _CompletedDone Then Return
                _CompletedDone = True
                _CompletedResult = Result
                Handlers = _CompletedHandlers.ToArray()
                _CompletedHandlers.Clear()
            End SyncLock
            For Each Handler In Handlers
                InvokeCompleted(Handler, Result)
            Next
        End Sub

        Private Shared Sub InvokeCompleted(Handler As Action(Of Object), Result As Object)
            If Handler Is Nothing Then Return
            Try
                Handler(Result)
            Catch ex As Exception
                Logger.Error(ex, "插件任务完成回调失败", LogBehavior.None)
            End Try
        End Sub
    End Class

    ''' <summary>
    ''' 3.11：任务线程可能比调用方拿到 PluginTaskHandle 更早结束，
    ''' 这里把结果暂存起来，句柄绑定时再补投，保证结果只到达一次。
    ''' </summary>
    Friend NotInheritable Class PluginTaskCompletion
        Private ReadOnly Gate As New Object()
        Private _Handle As PluginTaskHandle
        Private _Bound As Boolean
        Private _Done As Boolean
        Private _Result As Object

        Friend Sub Publish(Result As Object)
            Dim Handle As PluginTaskHandle = Nothing
            SyncLock Gate
                If _Bound Then
                    Handle = _Handle
                Else
                    _Done = True
                    _Result = Result
                End If
            End SyncLock
            If Handle IsNot Nothing Then Handle.Complete(Result)
        End Sub

        Friend Sub Bind(Handle As PluginTaskHandle)
            Dim Done As Boolean = False
            Dim Result As Object = Nothing
            SyncLock Gate
                _Handle = Handle
                _Bound = True
                If _Done Then
                    Done = True
                    Result = _Result
                End If
            End SyncLock
            If Done Then Handle.Complete(Result)
        End Sub
    End Class

    ''' <summary>
    ''' API v6：后台任务。插件用 Host.Tasks.Run("名字", Sub(ctx) ... End Sub) 起任务，
    ''' 任务会出现在右下角「任务管理」里，可显示进度、可取消。
    ''' </summary>
    Public Class PluginTaskManager
        Friend ReadOnly OwnerId As String

        Friend Sub New(OwnerId As String)
            Me.OwnerId = OwnerId
        End Sub

        Public Function Run(Name As String, Work As Action(Of PluginTaskContext)) As PluginTaskHandle
            If Work Is Nothing Then Throw New ArgumentNullException(NameOf(Work))
            Dim FullName As String = "插件任务：" & If(String.IsNullOrWhiteSpace(Name), "未命名", Name)
            Dim Ldr As LoaderBase = Nothing
            Ldr = New LoaderTask(Of Object, Object)(FullName,
                Sub(Task)
                    Dim Context As New PluginTaskContext(Task)
                    PluginDevLog.Info("任务", $"开始 {FullName}")
                    Try
                        Work(Context)
                        PluginDevLog.Info("任务", $"完成 {FullName}")
                    Catch ex As OperationCanceledException
                        PluginDevLog.Warn("任务", $"取消 {FullName}")
                        Task.Cancel()
                    Catch ex As Exception
                        PluginDevLog.Error("任务", $"{FullName} 失败：{ex.GetBaseException().Message}")
                        Throw
                    End Try
                End Sub)
            Ldr.Show = True
            Ldr.Start()
            '开始后再加入任务栏，避免 50ms 的刷新把 Waiting 状态的任务丢掉
            LoaderTaskbar.Add(Ldr)
            Return New PluginTaskHandle(Ldr)
        End Function
    End Class

    ''' <summary>API v12：把宿主事件按顺序入队到后台单线程分发器。返回入队的订阅数（不再代表同步执行数）。</summary>
    Public Function EmitPluginEvent(EventName As String, ParamArray Args As Object()) As Integer
        Dim Buses As New List(Of PluginEventBus)
        Dim Subscribers As Integer = 0
        For Each Info In Plugins.ToList()
            If Info.Loaded AndAlso Info.Host IsNot Nothing Then
                Dim Count As Integer = Info.Host.Events.SubscriberCount(EventName)
                If Count > 0 Then
                    Subscribers += Count
                    Buses.Add(Info.Host.Events)
                End If
            End If
        Next
        Dim EventId As Long = PluginEventDispatcher.Publish(Buses, EventName, Args)
        PluginDevLog.Write(If(Subscribers = 0, PluginDevLog.LevelTrace, PluginDevLog.LevelInfo), "事件",
                           $"{EventName}{PluginEvents.GetSignature(EventName)} → 入队 EventId {EventId}（共 {Subscribers} 个订阅）")
        Return Subscribers
    End Function

    ''' <summary>API v6.2：收集所有插件为这个实例提供的右键菜单项（每个插件调用一次，异常隔离）。</summary>
    Public Function GetInstanceMenuItems(InstanceName As String, InstanceFolder As String) As List(Of PluginMenuItem)
        Dim Result As New List(Of PluginMenuItem)
        Dim Ctx As New PluginInstanceInfo With {.Name = If(InstanceName, ""), .Folder = If(InstanceFolder, "")}
        For Each Info In Plugins.ToList()
            If Not Info.Enabled OrElse Not Info.Loaded OrElse Info.Instance Is Nothing Then Continue For
            If Not TypeOf Info.Instance Is IPclPluginInstanceMenu Then Continue For
            Dim Provider = CType(Info.Instance, IPclPluginInstanceMenu)
            Dim Items As IEnumerable(Of PluginMenuItem) = GuardCall(Info, "实例右键菜单", Function() Provider.GetInstanceMenuItems(Ctx), Nothing)
            If Items Is Nothing Then Continue For
            For Each Entry In Items
                If Entry Is Nothing OrElse String.IsNullOrWhiteSpace(Entry.Text) Then Continue For
                Entry.Owner = Info
                Result.Add(Entry)
            Next
        Next
        Return Result
    End Function

    ''' <summary>API v6.2：执行插件提供的右键菜单项；异常只会记一次失败，不会打断启动器。</summary>
    Public Sub RunInstanceMenu(Item As PluginMenuItem)
        If Item Is Nothing Then Return
        GuardCall(Item.Owner, "实例右键菜单：" & Item.Text, Item.Action)
    End Sub

    ''' <summary>API v6.2：传给插件实例右键菜单的实例信息。</summary>
    Public Class PluginInstanceInfo
        ''' <summary>实例（版本）名称。</summary>
        Public Property Name As String = ""
        ''' <summary>实例所在文件夹。</summary>
        Public Property Folder As String = ""
    End Class

    ''' <summary>API v6.2：插件往「启动」页实例右键菜单里加的一项。</summary>
    Public Class PluginMenuItem
        ''' <summary>菜单文字。建议加插件名前缀，例如「导出实例（Demo 插件）」。</summary>
        Public Property Text As String = ""
        ''' <summary>点击后执行的动作；异常会被隔离并计入熔断。</summary>
        Public Property Action As Action
        ''' <summary>由启动器自动填写，插件不需要设置。</summary>
        Public Property Owner As PluginInfo
    End Class

    ''' <summary>
    ''' API v6.2：实例右键菜单扩展点。实现本接口后，插件可以往「启动」页左侧实例列表的右键菜单里添加操作。
    ''' 每次打开右键菜单时调用一次，插件应按当前实例动态返回可用的项（返回 Nothing 或空集合表示不加）。
    ''' </summary>
    Public Interface IPclPluginInstanceMenu
        Function GetInstanceMenuItems(Instance As PluginInstanceInfo) As IEnumerable(Of PluginMenuItem)
    End Interface

#Region "插件导入（拖入 / 导入按钮）"

    ''' <summary>插件包扩展名：本质是 zip，根目录或唯一一层子目录里放 plugin.json。</summary>
    Public Const PluginPackageExtension As String = "pclplugin"

    ''' <summary>导入结果：成功与否、错误码、给用户看的说明。</summary>
    Public Class PluginImportResult
        Public Success As Boolean
        Public Code As String = "OK"
        Public Message As String = ""
        Public PluginId As String = ""
        Public PluginName As String = ""
        Public Version As String = ""
        Public Folder As String = ""
        Public Upgraded As Boolean
        ''' <summary>是否需要重启启动器才生效（插件正在运行时覆盖安装）。</summary>
        Public NeedRestart As Boolean
        Public ReadOnly Property Display As String
            Get
                If Success AndAlso NeedRestart Then
                    Dim Ver2 As String = If(String.IsNullOrWhiteSpace(Version), "", " v" & Version)
                    Return $"已就绪：{PluginName}（{PluginId}）{Ver2}，重启启动器后生效"
                ElseIf Success Then
                    Dim Action As String = If(Upgraded, "已更新", "已导入")
                    Dim Ver As String = If(String.IsNullOrWhiteSpace(Version), "", " v" & Version)
                    Return $"{Action}：{PluginName}（{PluginId}）{Ver}"
                Else
                    Return $"失败：{Message}"
                End If
            End Get
        End Property
    End Class

    Private Function ImportFail(Code As String, Message As String) As PluginImportResult
        Return New PluginImportResult With {.Success = False, .Code = Code, .Message = Message}
    End Function

    Private Function IsManifestEntry(FullName As String) As Boolean
        Dim Clean = FullName.Replace("\"c, "/"c).TrimStart("/"c)
        Dim Parts = Clean.Split("/"c)
        If Parts.Length = 0 OrElse Parts.Length > 2 Then Return False
        Return String.Equals(Parts(Parts.Length - 1), ManifestFileName, StringComparison.OrdinalIgnoreCase)
    End Function

    Private Function IsValidPluginId(Id As String) As Boolean
        Return Not String.IsNullOrWhiteSpace(Id) AndAlso
               Text.RegularExpressions.Regex.IsMatch(Id, "^[a-z0-9][a-z0-9_\-\.]{0,63}$", Text.RegularExpressions.RegexOptions.IgnoreCase)
    End Function

    Private Function GetFileSha256(Path As String) As String
        Try
            Using Stream = IO.File.OpenRead(Path)
                Using Sha = Security.Cryptography.SHA256.Create()
                    Return BitConverter.ToString(Sha.ComputeHash(Stream)).Replace("-", "").ToLowerInvariant()
                End Using
            End Using
        Catch
            Return Nothing
        End Try
    End Function

    ''' <summary>判断一个文件是否像插件包（zip，且根目录或唯一顶层目录里有 plugin.json）。</summary>
    Public Function LooksLikePluginPackage(Path As String) As Boolean
        Try
            If Not File.Exists(Path) Then Return False
            If Not {PluginPackageExtension, "zip"}.Contains(IO.Path.GetExtension(Path).ToLowerInvariant()) Then Return False
            Using Archive = FileUtils.OpenZip(Path)
                Return Archive.Entries.Any(Function(E) IsManifestEntry(E.FullName))
            End Using
        Catch
            Return False
        End Try
    End Function

    ''' <summary>判断一个 DLL 是否声明了 PclPluginId（单 DLL 简装用）。</summary>
    Public Function LooksLikePluginAssembly(Path As String) As Boolean
        Return Not String.IsNullOrWhiteSpace(ReadAssemblyMetadata(Path, "PclPluginId"))
    End Function

    ''' <summary>用反射只读地读取程序集上的 AssemblyMetadataAttribute（不执行代码）。</summary>
    Private Function ReadAssemblyMetadata(DllPath As String, Key As String) As String
        Try
            If Not File.Exists(DllPath) Then Return Nothing
            Dim Asm = Reflection.Assembly.ReflectionOnlyLoadFrom(DllPath)
            For Each Attr In Asm.GetCustomAttributesData()
                If Attr.AttributeType IsNot GetType(Reflection.AssemblyMetadataAttribute) Then Continue For
                If Attr.ConstructorArguments.Count <> 2 Then Continue For
                If String.Equals(CStr(Attr.ConstructorArguments(0).Value), Key, StringComparison.OrdinalIgnoreCase) Then
                    Return CStr(Attr.ConstructorArguments(1).Value)
                End If
            Next
            Return Nothing
        Catch
            Return Nothing
        End Try
    End Function

    ''' <summary>按文件类型导入插件：.pclplugin / 含 plugin.json 的 zip / 声明了 PclPluginId 的 dll。</summary>
    Public Function ImportPluginFile(Path As String, Optional Overwrite As Boolean = False) As PluginImportResult
        Try
            If String.IsNullOrWhiteSpace(Path) Then Return ImportFail("ERR_NOT_FOUND", "没有指定文件")
            If Not File.Exists(Path) Then Return ImportFail("ERR_NOT_FOUND", "文件不存在：" & Path)
            Dim Ext = IO.Path.GetExtension(Path).ToLowerInvariant()
            If Ext = ".dll" Then Return ImportPluginDll(Path, Overwrite)
            Return ImportPluginPackage(Path, Overwrite)
        Catch ex As IO.InvalidDataException
            Return ImportFail("ERR_NOT_ARCHIVE", "这不是有效的插件包：可能不是 zip，或者文件已损坏")
        Catch ex As Exception
            Logger.Error(ex, "导入插件失败：" & Path, LogBehavior.None)
            Return ImportFail("ERR_WRITE_FAILED", ex.GetBaseException().Message)
        End Try
    End Function

    ''' <summary>导入一个插件包（.pclplugin / zip）。</summary>
    Public Function ImportPluginPackage(PackagePath As String, Optional Overwrite As Boolean = False) As PluginImportResult
        Dim TempRoot As String = Nothing
        Try
            If Not File.Exists(PackagePath) Then Return ImportFail("ERR_NOT_FOUND", "文件不存在：" & PackagePath)
            Using Archive = FileUtils.OpenZip(PackagePath)
                Dim Manifests = Archive.Entries.Where(Function(E) IsManifestEntry(E.FullName)).ToList()
                If Manifests.Count = 0 Then Return ImportFail("ERR_NO_MANIFEST", "压缩包里没有找到 plugin.json（要放在根目录或唯一一层子目录里）")
                If Manifests.Count > 1 Then Return ImportFail("ERR_AMBIGUOUS_MANIFEST", "压缩包里有多个 plugin.json：" & String.Join("、", Manifests.Select(Function(M) M.FullName)))
                Dim ManifestEntry = Manifests(0)
                Dim Prefix = ManifestEntry.FullName.Replace("\"c, "/"c)
                Prefix = Prefix.Substring(0, Prefix.Length - ManifestFileName.Length)
                '解压到临时目录（只取清单所在目录下的内容）
                TempRoot = IO.Path.Combine(PathPluginRoot, ".tmp", Guid.NewGuid().ToString("N"))
                IO.Directory.CreateDirectory(TempRoot)
                Dim RootFull = IO.Path.GetFullPath(TempRoot).TrimEnd("\"c) & "\"
                For Each Entry In Archive.Entries
                    Dim Name = Entry.FullName.Replace("\"c, "/"c)
                    If String.IsNullOrEmpty(Entry.Name) Then Continue For '文件夹
                    If Not Name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) Then Continue For
                    Dim Rel = Name.Substring(Prefix.Length)
                    If Rel = "" Then Continue For
                    If Rel.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) Then Continue For
                    If Rel.EndsWith(".DS_Store", StringComparison.OrdinalIgnoreCase) OrElse Rel.EndsWith("Thumbs.db", StringComparison.OrdinalIgnoreCase) Then Continue For
                    Dim Dest = IO.Path.GetFullPath(IO.Path.Combine(TempRoot, Rel.Replace("/"c, "\"c)))
                    If Not Dest.StartsWith(RootFull, StringComparison.OrdinalIgnoreCase) Then
                        Return ImportFail("ERR_UNSAFE_PATH", "压缩包里的路径越界：" & Entry.FullName)
                    End If
                    IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(Dest))
                    Using Source = Entry.Open()
                        Using Target = IO.File.Create(Dest)
                            Source.CopyTo(Target)
                        End Using
                    End Using
                Next
            End Using
            Return InstallFromFolder(TempRoot, Overwrite, PackagePath)
        Finally
            If TempRoot IsNot Nothing Then
                Try
                    If IO.Directory.Exists(TempRoot) Then IO.Directory.Delete(TempRoot, True)
                    Dim TmpParent = IO.Path.GetDirectoryName(TempRoot)
                    If IO.Directory.Exists(TmpParent) AndAlso Not IO.Directory.EnumerateFileSystemEntries(TmpParent).Any() Then IO.Directory.Delete(TmpParent)
                Catch
                    '忽略
                End Try
            End If
        End Try
    End Function

    ''' <summary>插件市场仓库：发行版附件里放着市场插件本体的 .pclplugin。</summary>
    Public Const MarketRepo As String = "Badqf/PCL-Harness-Market"
    ''' <summary>插件市场插件的固定 Id。</summary>
    Public Const MarketPluginId As String = "pcl-harness-market"

    ''' <summary>市场插件是否已经装过（按 Id 或文件夹名判断）。</summary>
    Public Function IsMarketPluginInstalled() As Boolean
        For Each Info In Plugins
            If String.Equals(Info.Id, MarketPluginId, StringComparison.OrdinalIgnoreCase) Then Return True
            Try
                If String.Equals(IO.Path.GetFileName(Info.Folder.TrimEnd("\"c)), MarketPluginId, StringComparison.OrdinalIgnoreCase) Then Return True
            Catch
                '忽略
            End Try
        Next
        Return False
    End Function

    ''' <summary>取插件市场最新安装包的下载地址（ghfast 加速优先，官方原址兜底）；取不到返回空列表。</summary>
    Public Function GetMarketPluginUrls() As List(Of String)
        Dim Result As New List(Of String)
        Dim ApiUrls As String() = {
            "https://gh-proxy.com/https://api.github.com/repos/" & MarketRepo & "/releases/latest",
            "https://api.github.com/repos/" & MarketRepo & "/releases/latest"
        }
        For Each Url In ApiUrls
            Try
                Dim Raw As String = NetRequestByLoader(Url, 12000, True)
                If String.IsNullOrWhiteSpace(Raw) Then Continue For
                Dim Json As JObject = JObject.Parse(Raw)
                Dim Assets As JToken = Json("assets")
                If Assets Is Nothing Then Continue For
                For Each Asset As JToken In Assets
                    Dim Name As String = If(Asset("name")?.ToString(), "")
                    If Not Name.EndsWith(".pclplugin", StringComparison.OrdinalIgnoreCase) Then Continue For
                    Dim Download As String = If(Asset("browser_download_url")?.ToString(), "")
                    If String.IsNullOrWhiteSpace(Download) Then Continue For
                    Result.Add("https://ghfast.top/" & Download)
                    Result.Add(Download)
                    Result.Add("https://gh-proxy.com/" & Download)
                    Logger.Info($"[Plugin] 插件市场最新安装包：{Name}")
                    Return Result
                Next
            Catch ex As Exception
                Logger.Warn(ex, $"[Plugin] 读取插件市场 Release 失败：{Url}")
            End Try
        Next
        Return Result
    End Function

    ''' <summary>
    ''' 内置下载并安装插件市场：任务管理器显示进度、可取消；装完提示重启启动器生效。
    ''' </summary>
    Public Sub InstallMarketPlugin()
        If IsMarketPluginInstalled() Then
            Hint("插件市场已经装好了，在插件列表里勾选「已启用」即可使用")
            Return
        End If
        RunInNewThread(
            Sub()
                Try
                    Dim Urls As List(Of String) = GetMarketPluginUrls()
                    If Urls.Count = 0 Then
                        Logger.Warn("[Plugin] 没取到插件市场的下载地址")
                        Hint("没取到插件市场的下载地址，请检查网络后重试", HintType.Red)
                        Return
                    End If
                    Dim Dir As String = IO.Path.Combine(PathTemp, "Market")
                    IO.Directory.CreateDirectory(Dir)
                    Dim Target As String = IO.Path.Combine(Dir, MarketPluginId & ".pclplugin")
                    Try
                        IO.File.Delete(Target)
                    Catch
                        '忽略
                    End Try
                    Dim Downloader As New LoaderDownload("下载插件市场", New List(Of NetFile) From {New NetFile(Urls, Target)})
                    Downloader.Show = True
                    AddHandler Downloader.OnStateChangedUi,
                        Sub(L As LoaderBase, NewState As LoadState, OldState As LoadState)
                            Try
                                Select Case NewState
                                    Case LoadState.Finished
                                        If Not IO.File.Exists(Target) Then
                                            Logger.Warn("[Plugin] 插件市场下载结束但没有找到安装包")
                                            Hint("下载插件市场失败，请稍后重试", HintType.Red)
                                            Return
                                        End If
                                        Dim Result As PluginImportResult = ImportPluginFile(Target, False)
                                        Logger.Info("[Plugin] 安装插件市场：" & Result.Display)
                                        Try
                                            IO.File.Delete(Target)
                                        Catch
                                            '忽略
                                        End Try
                                        If Not Result.Success Then
                                            Hint("插件市场安装失败：" & Result.Message, HintType.Red)
                                            Return
                                        End If
                                        RefreshAsync(True)
                                        RaiseEvent PluginsChanged()
                                        Dim Ver As String = If(String.IsNullOrWhiteSpace(Result.Version), "", " " & Result.Version)
                                        Hint($"插件市场{Ver} 已安装，正在后台加载", HintType.Green)
                                        If MyMsgBox($"插件市场{Ver} 已下载并安装完成，这次运行里就能用。" & vbCrLf & vbCrLf &
                                                    "顶栏已经出现「插件市场」，点开确认一次权限即可；如果没看到，重启启动器后会生效。",
                                                    "插件市场已就绪", "立即重启", "稍后") = 1 Then
                                            ModBase.RestartLauncher()
                                        End If
                                    Case LoadState.Canceled
                                        Try
                                            IO.File.Delete(Target)
                                        Catch
                                            '忽略
                                        End Try
                                        Logger.Info("[Plugin] 已取消下载插件市场")
                                        Hint("已取消下载插件市场")
                                    Case LoadState.Failed
                                        Try
                                            IO.File.Delete(Target)
                                        Catch
                                            '忽略
                                        End Try
                                        Logger.Warn("[Plugin] 下载插件市场失败")
                                        Hint("下载插件市场失败，可稍后重试", HintType.Red)
                                End Select
                            Catch ex As Exception
                                Logger.Error(ex, "[Plugin] 处理插件市场安装失败")
                            End Try
                        End Sub
                    Downloader.Start()
                    LoaderTaskbar.Add(Downloader)
                    Hint("正在下载插件市场…… 可在右下角「任务管理」查看进度或取消")
                Catch ex As Exception
                    Logger.Error(ex, "[Plugin] 启动插件市场下载失败")
                    Hint("启动插件市场下载失败，请查看日志", HintType.Red)
                End Try
            End Sub, "下载插件市场")
    End Sub

    ''' <summary>导入一个单 DLL（清单由 AssemblyMetadata 生成）。</summary>
    Public Function ImportPluginDll(DllPath As String, Optional Overwrite As Boolean = False) As PluginImportResult
        Dim TempRoot As String = Nothing
        Try
            Dim Id = ReadAssemblyMetadata(DllPath, "PclPluginId")
            If String.IsNullOrWhiteSpace(Id) Then
                Return ImportFail("ERR_NO_MANIFEST", "这个 DLL 没有声明 PclPluginId，无法当作插件安装；请改用 .pclplugin 包（内含 plugin.json）")
            End If
            TempRoot = IO.Path.Combine(PathPluginRoot, ".tmp", Guid.NewGuid().ToString("N"))
            IO.Directory.CreateDirectory(TempRoot)
            Dim DllName = IO.Path.GetFileName(DllPath)
            IO.File.Copy(DllPath, IO.Path.Combine(TempRoot, DllName), True)
            Dim Json As New JObject From {
                {"id", Id.Trim()},
                {"name", If(ReadAssemblyMetadata(DllPath, "PclPluginName"), Id)},
                {"version", If(ReadAssemblyMetadata(DllPath, "PclPluginVersion"), "0.0.0")},
                {"author", If(ReadAssemblyMetadata(DllPath, "PclPluginAuthor"), "")},
                {"description", If(ReadAssemblyMetadata(DllPath, "PclPluginDescription"), "")},
                {"dll", DllName},
                {"minApiVersion", ApiVersionUi}
            }
            Dim Perms = ReadAssemblyMetadata(DllPath, "PclPluginPermissions")
            If Not String.IsNullOrWhiteSpace(Perms) Then
                Dim Arr As New JArray
                For Each Part In Perms.Split(New Char() {","c, ";"c}, StringSplitOptions.RemoveEmptyEntries)
                    Arr.Add(Part.Trim())
                Next
                Json("permissions") = Arr
            End If
            IO.File.WriteAllText(IO.Path.Combine(TempRoot, ManifestFileName), Json.ToString(), New Text.UTF8Encoding(False))
            Return InstallFromFolder(TempRoot, Overwrite, DllPath)
        Finally
            If TempRoot IsNot Nothing Then
                Try
                    If IO.Directory.Exists(TempRoot) Then IO.Directory.Delete(TempRoot, True)
                    Dim TmpParent = IO.Path.GetDirectoryName(TempRoot)
                    If IO.Directory.Exists(TmpParent) AndAlso Not IO.Directory.EnumerateFileSystemEntries(TmpParent).Any() Then IO.Directory.Delete(TmpParent)
                Catch
                    '忽略
                End Try
            End If
        End Try
    End Function

    ''' <summary>把已经解压好的插件目录装进 Plugins，并处理校验 / 冲突 / 回滚。</summary>
    Private Function InstallFromFolder(TempRoot As String, Overwrite As Boolean, Origin As String) As PluginImportResult
        Dim Info = ReadManifest(TempRoot)
        If Info Is Nothing Then Return ImportFail("ERR_BAD_JSON", "plugin.json 无法解析")
        Info.Id = Info.Id.Trim()
        If Not IsValidPluginId(Info.Id) Then
            Return ImportFail("ERR_BAD_ID", $"插件 id「{Info.Id}」不合法：只能用字母、数字与 - _ .，并以字母或数字开头")
        End If
        If Info.MinApiVersion > ApiVersionUi Then
            Return ImportFail("ERR_MIN_API", $"这个插件要求 API v{Info.MinApiVersion}，当前启动器是 v{ApiVersionUi}，请先更新 PCL Harness")
        End If
        'DLL 校验值
        If Not String.IsNullOrWhiteSpace(Info.DllName) Then
            Dim DllPath = IO.Path.Combine(TempRoot, Info.DllName)
            If Not File.Exists(DllPath) Then
                Return ImportFail("ERR_NO_DLL", $"清单里写了 dll「{Info.DllName}」，但包里没有这个文件")
            End If
            If Not String.IsNullOrWhiteSpace(Info.DllSha256) Then
                Dim Actual = GetFileSha256(DllPath)
                If Actual Is Nothing OrElse Not String.Equals(Actual, Info.DllSha256.Trim(), StringComparison.OrdinalIgnoreCase) Then
                    Return ImportFail("ERR_SHA256", "DLL 校验失败：清单里的 sha256 与实际文件不一致，包可能损坏或被改动过")
                End If
            End If
        End If
        '依赖
        Dim Missing As New List(Of String)
        Dim BadVersion As New List(Of String)
        For Each DepRaw In Info.Dependencies
            Dim DepId = DepRaw.Trim()
            Dim Constraint As String = ""
            Dim AtPos = DepId.IndexOf("@"c)
            If AtPos >= 0 Then
                Constraint = DepId.Substring(AtPos + 1).Trim()
                DepId = DepId.Substring(0, AtPos).Trim()
            End If
            If DepId = "" Then Continue For
            Dim Target = Plugins.FirstOrDefault(Function(P) String.Equals(P.Id, DepId, StringComparison.OrdinalIgnoreCase))
            If Target Is Nothing Then
                Missing.Add(DepRaw)
            ElseIf Constraint <> "" AndAlso Not SatisfiesVersion(Target.Version, Constraint) Then
                BadVersion.Add($"{DepRaw}（已装 {Target.Version}）")
            End If
        Next
        If Missing.Count > 0 Then Return ImportFail("ERR_MISSING_DEP", "缺少依赖插件：" & String.Join("、", Missing))
        If BadVersion.Count > 0 Then Return ImportFail("ERR_MISSING_DEP", "依赖插件版本不满足：" & String.Join("、", BadVersion))

        Dim Existing = Plugins.FirstOrDefault(Function(P) String.Equals(P.Id, Info.Id, StringComparison.OrdinalIgnoreCase))
        If Existing IsNot Nothing AndAlso Not Overwrite Then
            Return ImportFail("ERR_EXISTS", $"已存在插件「{Existing.DisplayName}」v{Existing.Version}")
        End If
        ' 运行中的插件：DLL 被 Assembly.LoadFrom 占用，直接换目录会失败；先放进 .pending，下次启动换入。
        If Existing IsNot Nothing AndAlso Existing.Loaded Then
            Return StagePendingUpdate(TempRoot, Info, Existing)
        End If
        Dim WasEnabled As Boolean = Existing IsNot Nothing AndAlso Existing.Enabled
        Dim OldFingerprint As String = If(Existing IsNot Nothing, PermissionFingerprint(Existing), "")

        Dim TargetFolder = If(Existing IsNot Nothing, Existing.Folder, IO.Path.Combine(PathPluginRoot, Info.Id))
        Dim Backup As String = Nothing
        If IO.Directory.Exists(TargetFolder) Then
            If Existing IsNot Nothing AndAlso Existing.Enabled Then SetEnabled(Existing, False)
            Try
                'v7.6：回滚点统一按插件 id 命名（旧版按目录名命名，BackupFoldersFor 会回退读 plugin.json）
                Backup = IO.Path.Combine(PathPluginRoot, ".backup", If(Existing IsNot Nothing, Existing.Id, Info.Id) & "-" & Date.Now.ToString("yyyyMMdd-HHmmss"))
                IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(Backup))
                IO.Directory.Move(TargetFolder, Backup)
            Catch ex As Exception
                Return ImportFail("ERR_WRITE_FAILED", "无法替换旧插件目录（可能文件被占用）：" & ex.GetBaseException().Message)
            End Try
        End If
        Try
            IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(TargetFolder))
            IO.Directory.Move(TempRoot, TargetFolder)
        Catch ex As Exception
            If Backup IsNot Nothing AndAlso Not IO.Directory.Exists(TargetFolder) Then
                Try
                    IO.Directory.Move(Backup, TargetFolder)
                Catch
                    '忽略
                End Try
            End If
            Return ImportFail("ERR_WRITE_FAILED", "写入插件目录失败：" & ex.GetBaseException().Message)
        End Try
        '保留这一份作为回滚点，只剪掉更旧的备份
        If Backup IsNot Nothing Then
            Try
                Dim Backups = BackupFoldersFor(Info.Id)
                For Index = 1 To Backups.Count - 1
                    Try
                        'v7.3：旧回滚点也走回收站，误删还能找回
                        MeloongCore.DirectoryUtils.Delete(Backups(Index), True)
                    Catch
                        '忽略
                    End Try
                Next
            Catch
                '忽略
            End Try
        End If
        RefreshAsync(True)
        '原来启用过、且权限没变化，就继续启用；权限变了让它重新走一次确认
        Dim Installed = Plugins.FirstOrDefault(Function(P) String.Equals(P.Id, Info.Id, StringComparison.OrdinalIgnoreCase))
        If WasEnabled AndAlso Installed IsNot Nothing AndAlso PermissionFingerprint(Installed) = OldFingerprint Then
            SetEnabled(Installed, True)
        End If
        Logger.Info($"插件导入成功：{Info.DisplayName}（{Info.Id}）v{Info.Version} ← {Origin}")
        If Installed IsNot Nothing Then RaisePluginInstalled(Installed)
        Return New PluginImportResult With {
            .Success = True,
            .PluginId = Info.Id,
            .PluginName = Info.DisplayName,
            .Version = Info.Version,
            .Folder = TargetFolder,
            .Upgraded = Existing IsNot Nothing,
            .Message = "OK"
        }
    End Function

    ''' <summary>导入一批插件（带界面反馈：进度提示 + 覆盖确认 + 结果汇总），可在任意线程调用。</summary>
    Public Sub ImportPluginsWithUi(Files As IEnumerable(Of String))
        Dim List = Files.Where(Function(F) Not String.IsNullOrWhiteSpace(F)).ToList()
        If List.Count = 0 Then Return
        ModBase.RunInNewThread(
        Sub()
            ModBase.RunInUi(Sub() ModMain.Hint("正在导入插件……", HintType.Blue, False))
            Dim Lines As New List(Of String)
            Dim OkCount As Integer = 0
            Dim FailCount As Integer = 0
            For Each FilePath In List
                Dim Overwrite As Boolean = False
                Dim Result As PluginImportResult = Nothing
                Do While True
                    Result = ImportPluginFile(FilePath, Overwrite)
                    If Result.Code <> "ERR_EXISTS" Then Exit Do
                    Dim Choice As Integer = 2
                    ModBase.RunInUiWait(Sub() Choice = ModMain.MyMsgBox($"{Result.Message}{vbCrLf}{vbCrLf}要覆盖安装吗？", "插件已存在", "覆盖安装", "跳过"))
                    If Choice <> 1 Then
                        Result = ImportFail("ERR_SKIPPED", "已跳过（" & Result.Message & "）")
                        Exit Do
                    End If
                    Overwrite = True
                Loop
                If Result.Success Then OkCount += 1 Else FailCount += 1
                Lines.Add(If(Result.Success, "· " & Result.Display, "· " & IO.Path.GetFileName(FilePath) & " " & Result.Display))
            Next
            ModBase.RunInUi(
            Sub()
                If ModMain.FrmPlugin IsNot Nothing Then ModMain.FrmPlugin.RefreshAfterImport()
                If FailCount = 0 Then
                    ModMain.Hint($"已导入 {OkCount} 个插件，到插件页启用后生效", HintType.Green, True)
                ElseIf OkCount = 0 Then
                    ModMain.Hint($"插件导入失败：{FailCount} 个", HintType.Red, True)
                Else
                    ModMain.Hint($"插件导入完成：成功 {OkCount} 个，失败 {FailCount} 个", HintType.Blue, True)
                End If
                ModMain.MyMsgBox(String.Join(vbCrLf, Lines), "导入插件", "确定")
            End Sub)
        End Sub, "导入插件")
    End Sub

#End Region

    ' ================= Host.Plugins（v6.4） =================

    ''' <summary>暴露给其他插件的插件摘要（只读快照，避免把内部对象暴露出去）。</summary>
    Public Class PluginSummary
        Public Property Id As String = ""
        Public Property Name As String = ""
        Public Property Version As String = ""
        Public Property Author As String = ""
        Public Property Description As String = ""
        Public Property Enabled As Boolean
        Public Property Loaded As Boolean
        Public Property MinApiVersion As Integer
        Public Property UpdateUrl As String = ""
        Public Property SignatureStatus As PluginSignatureStatus = PluginSignatureStatus.Unsigned
        Public Property HasBackup As Boolean
        Public ReadOnly Property Permissions As New List(Of String)

        Public ReadOnly Property DisplayName As String
            Get
                Return If(String.IsNullOrWhiteSpace(Name), Id, Name)
            End Get
        End Property
    End Class

    ''' <summary>
    ''' 宿主提供给插件的「管理其他插件」接口，需要 plugins 权限。
    ''' </summary>
    Public Class PluginHostPlugins
        Friend ReadOnly Owner As PluginInfo

        Friend Sub New(Owner As PluginInfo)
            Me.Owner = Owner
        End Sub

        Private Sub EnsureAllowed()
            If Owner Is Nothing Then Return
            'v7.5（安全审计 3.8 R1）：不再对「空权限」放行——没声明 plugins 的插件一律不能管理其他插件
            Owner.EnsurePermission("plugins")
        End Sub

        Private Function ToSummary(Info As PluginInfo) As PluginSummary
            If Info Is Nothing Then Return Nothing
            Dim Result As New PluginSummary With {
                .Id = Info.Id,
                .Name = Info.Name,
                .Version = Info.Version,
                .Author = Info.Author,
                .Description = Info.Description,
                .Enabled = Info.Enabled,
                .Loaded = Info.Loaded,
                .MinApiVersion = Info.MinApiVersion,
                .UpdateUrl = Info.UpdateUrl,
                .SignatureStatus = Info.SignatureStatus,
                .HasBackup = HasBackup(Info.Id)
            }
            For Each Permission In Info.Permissions
                Result.Permissions.Add(Permission)
            Next
            Return Result
        End Function

        ''' <summary>列出当前已发现的所有插件。</summary>
        Public Function List() As List(Of PluginSummary)
            EnsureAllowed()
            Dim Result As New List(Of PluginSummary)
            SyncLock Plugins
                For Each Info In Plugins.ToList()
                    Dim One = ToSummary(Info)
                    If One IsNot Nothing Then Result.Add(One)
                Next
            End SyncLock
            Return Result
        End Function

        ''' <summary>按 id 查找插件，找不到返回 Nothing。</summary>
        Public Function Find(Id As String) As PluginSummary
            EnsureAllowed()
            Return ToSummary(FindPluginById(Id))
        End Function

        ''' <summary>导入一个插件包（.pclplugin / .zip / .dll），走与界面一致的安全管线。</summary>
        Public Function ImportPackage(Path As String, Optional Overwrite As Boolean = True) As PluginImportResult
            EnsureAllowed()
            Return ImportPluginFile(Path, Overwrite)
        End Function

        ''' <summary>启用或停用插件，成功返回 True。</summary>
        Public Function SetEnabled(Id As String, Value As Boolean) As Boolean
            EnsureAllowed()
            Dim Info = FindPluginById(Id)
            If Info Is Nothing Then Return False
            If Value AndAlso HighestPermissionRisk(Info) >= 1 AndAlso Not IsTrusted(Info) Then
                'v7.5（安全审计 3.8 R2）：插件不能替用户静默启用「声明了中/高风险权限」的插件，必须由用户在插件页确认
                Owner.AddEvent("拒绝启用 " & Info.Id & "：目标插件声明了中/高风险权限，需要用户在插件页亲自确认")
                Return False
            End If
            ModPlugin.SetEnabled(Info, Value)
            Return True
        End Function

        ''' <summary>卸载插件（移入系统回收站），成功返回 True。</summary>
        ''' <summary>插件声明的更新地址（清单 update 字段），没声明返回空字符串。</summary>
        Public Function UpdateUrl(Id As String) As String
            EnsureAllowed()
            Dim Info = FindPluginById(Id)
            Return If(Info Is Nothing, "", Info.UpdateUrl)
        End Function

        ''' <summary>是否有可回滚的上一版备份。</summary>
        Public Function CanRollback(Id As String) As Boolean
            EnsureAllowed()
            Return HasBackup(Id)
        End Function

        ''' <summary>回滚到上一版（重启启动器后生效），成功返回 True。</summary>
        Public Function Rollback(Id As String) As Boolean
            EnsureAllowed()
            If Owner IsNot Nothing AndAlso String.Equals(Id, Owner.Id, StringComparison.OrdinalIgnoreCase) Then
                Throw New InvalidOperationException("插件不能回滚自己")
            End If
            Return RollbackPlugin(Id)
        End Function

        ''' <summary>列出本机已授权给该插件的主机（net.dynamic）。</summary>
        Public Function ApprovedHosts(Id As String) As List(Of String)
            EnsureAllowed()
            Return ListApprovedHosts(Id)
        End Function

        Public Function Uninstall(Id As String) As Boolean
            EnsureAllowed()
            Dim Info = FindPluginById(Id)
            If Info Is Nothing Then Return False
            If Owner IsNot Nothing AndAlso String.Equals(Info.Id, Owner.Id, StringComparison.OrdinalIgnoreCase) Then
                Throw New InvalidOperationException("插件不能卸载自己")
            End If
            Return UninstallPlugin(Id)
        End Function
    End Class

End Module

''' <summary>
''' 可选的 UI 扩展接口（v2）。插件在实现 IPclPlugin 的同时实现本接口，
''' 即可向启动器注册自定义页面、标题栏入口和设置项。
''' </summary>
Public Interface IPclPluginUi
    ''' <summary>注册自定义页面；返回 Nothing 或空集合表示不注册。</summary>
    Function GetPages() As IEnumerable(Of PluginPageInfo)
    ''' <summary>注册标题栏入口（最多建议 3 个）；返回 Nothing 表示不注册。</summary>
    Function GetNavItems() As IEnumerable(Of PluginNavItem)
    ''' <summary>注册设置项；返回 Nothing 表示不注册。</summary>
    Function GetSettings() As IEnumerable(Of PluginSetting)
End Interface

''' <summary>
''' 插件实现必须继承的接口。
''' </summary>
Public Interface IPclPlugin
    ''' <summary>插件被启用时调用。</summary>
    Sub OnLoad(Host As PluginHost)
    ''' <summary>插件被禁用或程序退出时调用。</summary>
    Sub OnUnload()
End Interface

''' <summary>
''' 可选的事件接口（v3）。插件在实现 IPclPlugin 的同时实现本接口，
''' 即可收到启动器就绪、页面切换、游戏启动前后的事件。所有方法都实现了空体即可，可以只关心其中一个。
''' </summary>
Public Interface IPclPluginEvents
    ''' <summary>启动器初始化完成、插件已全部加载时调用一次。</summary>
    Sub OnLauncherReady()
    ''' <summary>主页面切换完成时调用。Page 对应 FormMain.PageType 的数值。</summary>
    Sub OnPageChanged(Page As Integer, SubType As Integer)
    ''' <summary>构建启动参数时调用；可以往 Info.ExtraJvmArgs / ExtraGameArgs 追加参数。</summary>
    Sub OnGameLaunching(Info As PluginLaunchInfo)
    ''' <summary>游戏进程刚启动后调用，此时 Info.ProcessId 可用。</summary>
    Sub OnGameLaunched(Info As PluginLaunchInfo)
End Interface

''' <summary>
''' 主页卡片（v4）：插件可以把一个自定义控件直接放到“启动”页或“设置”页的卡片流里。
''' </summary>
Public Class PluginCardInfo
    ''' <summary>唯一标识（同一插件内不重复即可）。</summary>
    Public Id As String = ""
    ''' <summary>卡片标题。</summary>
    Public Title As String = ""
    ''' <summary>一句话说明，可空。</summary>
    Public Description As String = ""
    ''' <summary>创建卡片内容的委托，返回一个 WPF 控件（Border/StackPanel 等）。启动器会缓存它，多次切换页面复用同一个控件。</summary>
    Public Factory As Func(Of Object) = Nothing
    ''' <summary>所属插件，由启动器填写。</summary>
    Public Owner As Object = Nothing
    Public ReadOnly Property DisplayTitle As String
        Get
            If String.IsNullOrWhiteSpace(Title) Then Return If(String.IsNullOrWhiteSpace(Id), "插件卡片", Id)
            Return Title
        End Get
    End Property
End Class

''' <summary>
''' 状态栏小组件（v4）：显示在窗口底部右侧的一小段文字，刷新频率由启动器控制（约 1 秒）。
''' </summary>
Public Class PluginStatusWidget
    Public Id As String = ""
    ''' <summary>返回要显示的文字；返回空字符串则不显示。</summary>
    Public TextProvider As Func(Of String) = Nothing
    ''' <summary>点击时的动作，可空。</summary>
    Public OnClick As Action = Nothing
    Public Owner As Object = Nothing
End Class

''' <summary>
''' 生命周期事件接口（v4）。所有方法都需要实现，空体即可。
''' </summary>
Public Interface IPclPluginLifecycle
    ''' <summary>游戏进程退出后调用；ExitCode 为进程退出码（无法获取时为 -1）。</summary>
    Sub OnGameExited(Info As PluginLaunchInfo, ExitCode As Integer)
    ''' <summary>启动器切换了当前版本时调用；InstanceName 为新版本名，未选择时为空字符串。</summary>
    Sub OnInstanceChanged(InstanceName As String)
    ''' <summary>主题在深色/浅色之间切换后调用。</summary>
    Sub OnThemeChanged(IsDark As Boolean)
End Interface

''' <summary>
''' 联机事件接口（v4）。所有方法都需要实现，空体即可。
''' </summary>
Public Interface IPclPluginLink
    ''' <summary>成功创建房间后调用，Invite 为邀请码文本。</summary>
    Sub OnLinkRoomCreated(Invite As String)
    ''' <summary>成功加入房间后调用。</summary>
    Sub OnLinkRoomJoined()
    ''' <summary>离开房间或连接断开后调用。</summary>
    Sub OnLinkRoomClosed()
End Interface

''' <summary>
''' 下载事件接口（v4）。所有方法都需要实现，空体即可。
''' </summary>
Public Interface IPclPluginDownload
    ''' <summary>一个下载任务开始（Target 为下载目标描述，例如工程名）。</summary>
    Sub OnDownloadStarted(Target As String)
    ''' <summary>一个下载任务结束；Success 表示是否全部成功。</summary>
    Sub OnDownloadFinished(Target As String, Success As Boolean)
End Interface

''' <summary>
''' 关闭拦截接口（v4）：返回 True 表示取消本次关闭。
''' </summary>
Public Interface IPclPluginClosing
    Function OnClosing() As Boolean
End Interface

''' <summary>
''' 主页/设置页卡片与状态栏小组件（v4）。实现本接口的插件可以在 IPclPluginUi 之外再注册内嵌 UI。
''' </summary>
Public Interface IPclPluginUi2
    ''' <summary>注册“启动”页卡片；返回 Nothing 表示不注册。</summary>
    Function GetHomeCards() As IEnumerable(Of PluginCardInfo)
    ''' <summary>注册“设置”页卡片；返回 Nothing 表示不注册。</summary>
    Function GetSettingsCards() As IEnumerable(Of PluginCardInfo)
    ''' <summary>注册状态栏小组件；返回 Nothing 表示不注册。</summary>
    Function GetStatusWidgets() As IEnumerable(Of PluginStatusWidget)
End Interface

''' <summary>
''' API v6：插件基类。继承它就不用把 7 个接口的方法全部实现一遍，
''' 只 Overrides 自己关心的事件即可（例如 Public Overrides Sub OnLauncherReady()）。
''' 基类已经实现 IPclPlugin / IPclPluginEvents / IPclPluginLifecycle / IPclPluginLink / IPclPluginDownload / IPclPluginClosing。
''' </summary>
Public MustInherit Class PclPluginBase
    Implements IPclPlugin
    Implements IPclPluginEvents
    Implements IPclPluginLifecycle
    Implements IPclPluginLink
    Implements IPclPluginDownload
    Implements IPclPluginClosing

    ''' <summary>宿主对象，OnLoad 之后可用。</summary>
    Public Property Host As PluginHost

    ''' <summary>插件自己的数据目录（会自动创建）。</summary>
    Public ReadOnly Property DataFolder As String
        Get
            Return If(Host?.DataFolder, "")
        End Get
    End Property

    ''' <summary>写一条开发日志（会显示在插件页的开发模式控制台里）。</summary>
    Public Sub DevLog(Message As String)
        PluginDevLog.Info(If(Host?.Info?.DisplayName, "插件"), If(Message, ""))
    End Sub

    ''' <summary>弹出左下角提示。</summary>
    Public Sub Hint(Message As String, Optional Type As HintType = HintType.Blue)
        Host?.Hint(Message, Type)
    End Sub

    Public Overridable Sub OnLoad(Host As PluginHost) Implements IPclPlugin.OnLoad
        Me.Host = Host
    End Sub

    Public Overridable Sub OnUnload() Implements IPclPlugin.OnUnload
    End Sub

    Public Overridable Sub OnLauncherReady() Implements IPclPluginEvents.OnLauncherReady
    End Sub

    Public Overridable Sub OnPageChanged(Page As Integer, SubType As Integer) Implements IPclPluginEvents.OnPageChanged
    End Sub

    Public Overridable Sub OnGameLaunching(Info As PluginLaunchInfo) Implements IPclPluginEvents.OnGameLaunching
    End Sub

    Public Overridable Sub OnGameLaunched(Info As PluginLaunchInfo) Implements IPclPluginEvents.OnGameLaunched
    End Sub

    Public Overridable Sub OnGameExited(Info As PluginLaunchInfo, ExitCode As Integer) Implements IPclPluginLifecycle.OnGameExited
    End Sub

    Public Overridable Sub OnInstanceChanged(InstanceName As String) Implements IPclPluginLifecycle.OnInstanceChanged
    End Sub

    Public Overridable Sub OnThemeChanged(IsDark As Boolean) Implements IPclPluginLifecycle.OnThemeChanged
    End Sub

    Public Overridable Sub OnLinkRoomCreated(Invite As String) Implements IPclPluginLink.OnLinkRoomCreated
    End Sub

    Public Overridable Sub OnLinkRoomJoined() Implements IPclPluginLink.OnLinkRoomJoined
    End Sub

    Public Overridable Sub OnLinkRoomClosed() Implements IPclPluginLink.OnLinkRoomClosed
    End Sub

    Public Overridable Sub OnDownloadStarted(Target As String) Implements IPclPluginDownload.OnDownloadStarted
    End Sub

    Public Overridable Sub OnDownloadFinished(Target As String, Success As Boolean) Implements IPclPluginDownload.OnDownloadFinished
    End Sub

    Public Overridable Function OnClosing() As Boolean Implements IPclPluginClosing.OnClosing
        Return False
    End Function
End Class

''' <summary>
''' 当前游戏实例的信息快照（API v7，需要 instance.read 权限，只读）。
''' </summary>
Public Class PluginInstanceSnapshot
    ''' <summary>是否选中了某个实例；为 False 时其它字段都不可信。</summary>
    Public Property Available As Boolean
    ''' <summary>实例名（通常是版本文件夹名）。</summary>
    Public Property Name As String = ""
    ''' <summary>版本 id，例如 1.21.5-Fabric 0.16.14。</summary>
    Public Property VersionId As String = ""
    ''' <summary>继承的父版本名（没有则为空）。</summary>
    Public Property InheritName As String = ""
    ''' <summary>版本目录（以 \ 结尾）。</summary>
    Public Property PathVersion As String = ""
    ''' <summary>版本隔离目录（以 \ 结尾）。</summary>
    Public Property PathIndie As String = ""
    ''' <summary>该实例是否支持安装 Mod。</summary>
    Public Property Modable As Boolean
    ''' <summary>实例的发布日期。</summary>
    Public Property ReleaseTime As Date = Date.MinValue
End Class

''' <summary>
''' 一个已加载的游戏实例（API v7.3，需要 instance.read 权限，只读）。只给名字，不提供绝对路径。
''' </summary>
Public Class PluginInstanceEntry
    ''' <summary>实例名（通常是版本文件夹名）。</summary>
    Public Property Name As String = ""
    ''' <summary>所属 .minecraft 文件夹的名字（不是完整路径）。</summary>
    Public Property Folder As String = ""
    ''' <summary>版本 id，例如 1.21.5-Fabric 0.16.14。</summary>
    Public Property VersionId As String = ""
    ''' <summary>继承的父版本名（没有则为空）。</summary>
    Public Property InheritName As String = ""
    ''' <summary>该实例是否支持安装 Mod。</summary>
    Public Property Modable As Boolean
    ''' <summary>是否是当前选中的实例。</summary>
    Public Property IsSelected As Boolean
    ''' <summary>实例的发布日期。</summary>
    Public Property ReleaseTime As Date = Date.MinValue
End Class

''' <summary>
''' API v13：结构化的页面切换信息（只读）。随「页面切换」事件第 3 个参数投递，也可经 Host.CurrentPage 读取。
''' </summary>
Public Class PluginPageChangeInfo
    ''' <summary>主页面枚举值（对应 FormMain.PageType；100–199 为插件页面）。</summary>
    Public ReadOnly Property Page As Integer
    ''' <summary>子页面枚举值（对应 FormMain.PageSubType；无子页面时通常为 -1 或 0）。</summary>
    Public ReadOnly Property SubType As Integer
    ''' <summary>稳定的页面标识符（例如 Launch / Download/Mod / Setup/UI / Plugin:id/page）。</summary>
    Public ReadOnly Property PageName As String
    ''' <summary>面向用户展示的页面标题。</summary>
    Public ReadOnly Property Title As String

    Public Sub New(Page As Integer, SubType As Integer, PageName As String, Title As String)
        Me.Page = Page
        Me.SubType = SubType
        Me.PageName = If(PageName, "")
        Me.Title = If(Title, "")
    End Sub

    Public Overrides Function ToString() As String
        Return If(String.IsNullOrEmpty(Title), PageName, $"{PageName} ({Title})")
    End Function
End Class

''' <summary>
''' API v13：游戏实例列表的只读快照（需要 instance.read 权限）。
''' </summary>
Public Class PluginInstanceSummary
    ''' <summary>实例名（版本文件夹名）。</summary>
    Public Property Name As String = ""
    ''' <summary>所属 .minecraft 文件夹的显示名（不含完整路径）。</summary>
    Public Property Folder As String = ""
    ''' <summary>Minecraft 原版版本号（如 1.21.4）；无法识别时为空字符串。</summary>
    Public Property MinecraftVersion As String = ""
    ''' <summary>版本 JSON 中的原始 id。</summary>
    Public Property VersionId As String = ""
    ''' <summary>已安装的加载器与组件（小写键：forge / neoforge / fabric / quilt / liteloader / optifine；版本未知时值为空字符串）。</summary>
    Public Property Loaders As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
    ''' <summary>是否支持安装 Mod。</summary>
    Public Property Modable As Boolean
    ''' <summary>是否为当前选中的实例。</summary>
    Public Property IsSelected As Boolean
    ''' <summary>是否启用版本隔离。</summary>
    Public Property IsIsolated As Boolean
    ''' <summary>mods 目录下的模组数量（.jar，含 .disabled / .old）。</summary>
    Public Property ModCount As Integer
    ''' <summary>resourcepacks 目录下的资源包数量（.zip 与非隐藏子目录）。</summary>
    Public Property ResourcePackCount As Integer
    ''' <summary>shaderpacks 目录下的光影数量（.zip 与非隐藏子目录）。</summary>
    Public Property ShaderPackCount As Integer
    ''' <summary>实例版本目录占用字节数；IncludeSize = False 或无法读取时为 -1。</summary>
    Public Property SizeBytes As Long = -1
    ''' <summary>最后游玩时间（UTC）；未知时为 DateTime.MinValue。</summary>
    Public Property LastPlayedUtc As DateTime = DateTime.MinValue
    ''' <summary>版本发布时间。</summary>
    Public Property ReleaseTime As Date = Date.MinValue
End Class

''' <summary>
''' API v13：单个游戏实例的只读详情（在快照基础上补充继承关系、路径与 Java 信息）。
''' </summary>
Public Class PluginInstanceDetail
    Inherits PluginInstanceSummary
    ''' <summary>继承的父版本名（没有则为空）。</summary>
    Public Property InheritName As String = ""
    ''' <summary>版本文件夹路径（以 \ 结尾）。</summary>
    Public Property PathVersion As String = ""
    ''' <summary>实际游戏隔离目录路径（以 \ 结尾）。</summary>
    Public Property PathIndie As String = ""
    ''' <summary>当前解析到的 Java 版本字符串（无法确定时为空字符串）。</summary>
    Public Property JavaVersion As String = ""
    ''' <summary>当前解析到的 Java 主版本号（无法确定时为 0）。</summary>
    Public Property JavaMajorVersion As Integer = 0
    ''' <summary>Java 选择模式：auto / range / instance-folder / forced。</summary>
    Public Property JavaMode As String = "auto"
End Class

''' <summary>
''' API v13：只读实例快照与详情管理器（Host.Instances，需要 instance.read 权限）。
''' 不会创建目录、写设置、弹窗、联网或启动外部进程。
''' </summary>
Public Class PluginInstanceManager
    Friend ReadOnly Owner As ModPlugin.PluginInfo

    Private Shared ReadOnly SizeCacheLock As New Object()
    Private Shared ReadOnly SizeCache As New Dictionary(Of String, KeyValuePair(Of Long, DateTime))(StringComparer.OrdinalIgnoreCase)
    Private Shared ReadOnly SizeCacheTtl As TimeSpan = TimeSpan.FromSeconds(60)

    ''' <summary>仅供测试覆盖：提供 (显示名, .minecraft 根目录) 集合。</summary>
    Friend Shared FolderRootsOverride As Func(Of IEnumerable(Of KeyValuePair(Of String, String))) = Nothing
    ''' <summary>仅供测试覆盖：提供 (Java Version, java bin 文件夹) 集合。</summary>
    Friend Shared JavaCandidatesOverride As Func(Of IEnumerable(Of KeyValuePair(Of Version, String))) = Nothing
    ''' <summary>仅供测试覆盖：指定当前选中的实例版本目录。</summary>
    Friend Shared SelectedInstancePathOverride As String = Nothing

    Friend Sub New(Owner As ModPlugin.PluginInfo)
        Me.Owner = Owner
    End Sub

    Friend Shared Sub ClearSizeCache()
        SyncLock SizeCacheLock
            SizeCache.Clear()
        End SyncLock
    End Sub

    ''' <summary>列出全部游戏实例的只读快照（默认计算目录占用，60 秒缓存）。</summary>
    Public Function List() As List(Of PluginInstanceSummary)
        Return List(True)
    End Function

    ''' <summary>列出全部游戏实例的只读快照；IncludeSize = False 可跳过目录体积统计。</summary>
    Public Function List(IncludeSize As Boolean) As List(Of PluginInstanceSummary)
        EnsureAllowed()
        Dim Result As New List(Of PluginInstanceSummary)
        Dim LoadedMap As Dictionary(Of String, McInstance) = BuildLoadedInstanceMap()
        Dim SelectedPath As String = GetSelectedVersionPath()
        For Each RootPair In GetFolderRoots()
            Dim FolderName As String = If(RootPair.Key, "")
            Dim McRoot As String = NormalizeSlashDir(RootPair.Value)
            If McRoot = "" Then Continue For
            Dim VersionsDir As String = IO.Path.Combine(McRoot, "versions")
            If Not IO.Directory.Exists(VersionsDir) Then Continue For
            Dim VersionDirs As String()
            Try
                VersionDirs = IO.Directory.GetDirectories(VersionsDir)
            Catch ex As Exception
                Logger.Warn(ex, "枚举实例目录失败：" & VersionsDir)
                Continue For
            End Try
            For Each VersionDir In VersionDirs
                Dim DirName As String = IO.Path.GetFileName(VersionDir.TrimEnd("\"c, "/"c))
                If String.IsNullOrEmpty(DirName) OrElse DirName.StartsWithF(".") Then Continue For
                Try
                    Dim Inst As McInstance = ResolveMcInstance(VersionDir, LoadedMap)
                    If Inst Is Nothing Then Continue For
                    Dim Summary As New PluginInstanceSummary()
                    PopulateSummary(Summary, Inst, FolderName, McRoot, SelectedPath, IncludeSize)
                    Result.Add(Summary)
                Catch ex As Exception
                    Logger.Warn(ex, "读取实例快照失败：" & VersionDir)
                End Try
            Next
        Next
        Return Result
    End Function

    ''' <summary>按实例名查询单个实例的只读详情（默认计算目录占用，60 秒缓存）；不存在返回 Nothing。</summary>
    Public Function [Get](Name As String) As PluginInstanceDetail
        Return [Get](Name, True)
    End Function

    ''' <summary>按实例名查询单个实例的只读详情；不存在返回 Nothing。</summary>
    Public Function [Get](Name As String, IncludeSize As Boolean) As PluginInstanceDetail
        EnsureAllowed()
        Dim TargetName As String = If(Name, "").Trim()
        If TargetName = "" Then Return Nothing
        Dim LoadedMap As Dictionary(Of String, McInstance) = BuildLoadedInstanceMap()
        Dim SelectedPath As String = GetSelectedVersionPath()
        For Each RootPair In GetFolderRoots()
            Dim FolderName As String = If(RootPair.Key, "")
            Dim McRoot As String = NormalizeSlashDir(RootPair.Value)
            If McRoot = "" Then Continue For
            Dim VersionsDir As String = IO.Path.Combine(McRoot, "versions")
            If Not IO.Directory.Exists(VersionsDir) Then Continue For
            Dim DirectDir As String = IO.Path.Combine(VersionsDir, TargetName)
            If IO.Directory.Exists(DirectDir) Then
                Try
                    Dim Inst As McInstance = ResolveMcInstance(DirectDir, LoadedMap)
                    If Inst IsNot Nothing Then
                        Return BuildDetail(Inst, FolderName, McRoot, SelectedPath, IncludeSize)
                    End If
                Catch ex As Exception
                    Logger.Warn(ex, "读取实例详情失败：" & DirectDir)
                End Try
            End If
            ' 大小写不敏感兜底查找
            Try
                For Each VersionDir In IO.Directory.GetDirectories(VersionsDir)
                    Dim DirName As String = IO.Path.GetFileName(VersionDir.TrimEnd("\"c, "/"c))
                    If Not String.Equals(DirName, TargetName, StringComparison.OrdinalIgnoreCase) Then Continue For
                    Dim Inst As McInstance = ResolveMcInstance(VersionDir, LoadedMap)
                    If Inst IsNot Nothing Then
                        Return BuildDetail(Inst, FolderName, McRoot, SelectedPath, IncludeSize)
                    End If
                Next
            Catch ex As Exception
                Logger.Warn(ex, "查找实例详情失败：" & TargetName)
            End Try
        Next
        Return Nothing
    End Function

    ''' <summary>获取当前选中实例的只读详情（默认计算目录占用，60 秒缓存）；未选中返回 Nothing。</summary>
    Public Function Current() As PluginInstanceDetail
        Return Current(True)
    End Function

    ''' <summary>获取当前选中实例的只读详情；未选中返回 Nothing。</summary>
    Public Function Current(IncludeSize As Boolean) As PluginInstanceDetail
        EnsureAllowed()
        Dim SelectedPath As String = GetSelectedVersionPath()
        If FolderRootsOverride IsNot Nothing Then
            If SelectedPath = "" Then Return Nothing
            Dim NormSel As String = NormalizeSlashDir(SelectedPath)
            For Each RootPair In GetFolderRoots()
                Dim McRoot As String = NormalizeSlashDir(RootPair.Value)
                Dim VersionsPrefix As String = NormalizeSlashDir(IO.Path.Combine(McRoot, "versions"))
                If NormSel.StartsWithF(VersionsPrefix, True) AndAlso IO.Directory.Exists(NormSel) Then
                    Dim Inst As New McInstance(NormSel)
                    Return BuildDetail(Inst, If(RootPair.Key, ""), McRoot, SelectedPath, IncludeSize)
                End If
            Next
            Return Nothing
        End If
        Dim CurrentInst As McInstance = Nothing
        Try
            CurrentInst = McInstanceSelected
        Catch
        End Try
        If CurrentInst Is Nothing Then Return Nothing
        Dim OwnFolder As String = ""
        Dim OwnRoot As String = ""
        Dim InstVersionPath As String = NormalizeSlashDir(CurrentInst.PathVersion)
        For Each RootPair In GetFolderRoots()
            Dim CandidateRoot As String = NormalizeSlashDir(RootPair.Value)
            If CandidateRoot = "" Then Continue For
            Dim Prefix As String = NormalizeSlashDir(IO.Path.Combine(CandidateRoot, "versions"))
            If InstVersionPath.StartsWithF(Prefix, True) Then
                OwnFolder = If(RootPair.Key, "")
                OwnRoot = CandidateRoot
                Exit For
            End If
        Next
        Return BuildDetail(CurrentInst, OwnFolder, OwnRoot, InstVersionPath, IncludeSize)
    End Function

    Private Sub EnsureAllowed()
        If Owner IsNot Nothing Then Owner.EnsurePermission("instance.read")
    End Sub

    Private Shared Function NormalizeSlashDir(PathText As String) As String
        If String.IsNullOrWhiteSpace(PathText) Then Return ""
        Try
            Return PathUtils.AddSlashSuffix(PathUtils.RemoveExtendedPrefix(PathText.Trim()))
        Catch
            Return PathText.Trim().TrimEnd("\"c, "/"c) & "\"
        End Try
    End Function

    Private Shared Function GetSelectedVersionPath() As String
        If SelectedInstancePathOverride IsNot Nothing Then Return NormalizeSlashDir(SelectedInstancePathOverride)
        Try
            If McInstanceSelected IsNot Nothing Then Return NormalizeSlashDir(McInstanceSelected.PathVersion)
        Catch
        End Try
        Return ""
    End Function

    Private Shared Function GetFolderRoots() As List(Of KeyValuePair(Of String, String))
        Dim Result As New List(Of KeyValuePair(Of String, String))
        Dim Override = FolderRootsOverride
        If Override IsNot Nothing Then
            For Each Item In Override()
                If Not String.IsNullOrWhiteSpace(Item.Value) Then Result.Add(Item)
            Next
            Return Result
        End If
        Try
            For Each Folder In McFolderList.ToArray()
                If Folder Is Nothing OrElse String.IsNullOrWhiteSpace(Folder.Location) Then Continue For
                Result.Add(New KeyValuePair(Of String, String)(If(Folder.Name, ""), Folder.Location))
            Next
        Catch ex As Exception
            Logger.Warn(ex, "读取实例文件夹列表失败")
        End Try
        Return Result
    End Function

    Private Shared Function BuildLoadedInstanceMap() As Dictionary(Of String, McInstance)
        Dim Map As New Dictionary(Of String, McInstance)(StringComparer.OrdinalIgnoreCase)
        If FolderRootsOverride IsNot Nothing Then Return Map
        Try
            Dim Snapshot = McInstanceList.ToArray()
            For Each Pair In Snapshot
                If Pair.Value Is Nothing Then Continue For
                For Each Inst In Pair.Value.ToArray()
                    If Inst Is Nothing OrElse String.IsNullOrEmpty(Inst.PathVersion) Then Continue For
                    Map(NormalizeSlashDir(Inst.PathVersion)) = Inst
                Next
            Next
        Catch
        End Try
        Return Map
    End Function

    Private Shared Function ResolveMcInstance(VersionDir As String, LoadedMap As Dictionary(Of String, McInstance)) As McInstance
        Dim Key As String = NormalizeSlashDir(VersionDir)
        Dim Cached As McInstance = Nothing
        If LoadedMap IsNot Nothing AndAlso LoadedMap.TryGetValue(Key, Cached) AndAlso Cached IsNot Nothing Then Return Cached
        Return New McInstance(Key)
    End Function

    Private Shared Function BuildDetail(Inst As McInstance, FolderName As String, McRoot As String, SelectedPath As String, IncludeSize As Boolean) As PluginInstanceDetail
        Dim Detail As New PluginInstanceDetail()
        PopulateSummary(Detail, Inst, FolderName, McRoot, SelectedPath, IncludeSize)
        Try
            Detail.InheritName = If(Inst.InheritName, "")
        Catch
            Detail.InheritName = ""
        End Try
        Detail.PathVersion = NormalizeSlashDir(Inst.PathVersion)
        Detail.PathIndie = TryGetPathIndieReadOnly(Inst, McRoot)
        Dim JavaInfo = ResolveInstanceJavaReadOnly(Inst)
        Detail.JavaVersion = JavaInfo.VersionText
        Detail.JavaMajorVersion = JavaInfo.Major
        Detail.JavaMode = JavaInfo.Mode
        Return Detail
    End Function

    Private Shared Sub PopulateSummary(Target As PluginInstanceSummary, Inst As McInstance, FolderName As String, McRoot As String, SelectedPath As String, IncludeSize As Boolean)
        Dim NormVersion As String = NormalizeSlashDir(Inst.PathVersion)
        Dim IndieDir As String = TryGetPathIndieReadOnly(Inst, McRoot)
        Dim IsIsolated As Boolean = (NormVersion <> "" AndAlso IndieDir <> "" AndAlso String.Equals(NormVersion, IndieDir, StringComparison.OrdinalIgnoreCase))

        Target.Name = If(Inst.Name, "")
        Target.Folder = If(FolderName, "")
        Target.IsSelected = (SelectedPath <> "" AndAlso String.Equals(NormVersion, SelectedPath, StringComparison.OrdinalIgnoreCase))
        Target.IsIsolated = IsIsolated

        Try
            Dim Json = Inst.JsonObject
            If Json IsNot Nothing AndAlso Json("id") IsNot Nothing Then Target.VersionId = Json("id").ToString()
        Catch
            Target.VersionId = ""
        End Try

        Try
            Dim Vanilla As String = If(Inst.Version?.VanillaName, "")
            Target.MinecraftVersion = If(Vanilla = "" OrElse String.Equals(Vanilla, "Unknown", StringComparison.OrdinalIgnoreCase), "", Vanilla)
        Catch
            Target.MinecraftVersion = ""
        End Try

        Target.Loaders = ExtractInstanceLoaders(Inst)

        Try
            Dim HasLoader As Boolean = (Target.Loaders.Count > 0 AndAlso Target.Loaders.Keys.Any(Function(K) Not String.Equals(K, "optifine", StringComparison.OrdinalIgnoreCase)))
            Target.Modable = HasLoader OrElse Inst.DisplayType = McInstanceCardType.API
            If Not Target.Modable AndAlso Inst.IsLoaded Then Target.Modable = Inst.Modable
        Catch
            Target.Modable = False
        End Try

        Try
            Target.ReleaseTime = Inst.ReleaseTime
        Catch
            Target.ReleaseTime = Date.MinValue
        End Try

        Target.ModCount = CountContentEntriesReadOnly(IndieDir, "mods", False)
        Target.ResourcePackCount = CountContentEntriesReadOnly(IndieDir, "resourcepacks", True)
        Target.ShaderPackCount = CountContentEntriesReadOnly(IndieDir, "shaderpacks", True)
        Target.SizeBytes = If(IncludeSize, ComputeDirectorySizeBytesCached(NormVersion), -1L)
        Target.LastPlayedUtc = ReadLastPlayedUtc(Inst, IndieDir, IsIsolated)
    End Sub

    Private Shared Function TryGetPathIndieReadOnly(Inst As McInstance, McRoot As String) As String
        Dim NormVersion As String = NormalizeSlashDir(Inst.PathVersion)
        Dim NormRoot As String = NormalizeSlashDir(McRoot)
        Try
            If Settings.HasSaved("VersionArgumentIndieV2", Instance:=Inst) Then
                Return If(Settings.Get(Of Boolean)("VersionArgumentIndieV2", Instance:=Inst), NormVersion, If(NormRoot <> "", NormRoot, NormVersion))
            End If
            If Settings.HasSaved("VersionArgumentIndie", Instance:=Inst) Then
                Dim OldVal As Integer = Settings.Get(Of Integer)("VersionArgumentIndie", Instance:=Inst)
                If OldVal > 0 Then Return If(OldVal = 1, NormVersion, If(NormRoot <> "", NormRoot, NormVersion))
            End If
            If NormVersion <> "" AndAlso (IO.Directory.Exists(IO.Path.Combine(NormVersion, "mods")) OrElse IO.Directory.Exists(IO.Path.Combine(NormVersion, "saves"))) Then
                Return NormVersion
            End If
            Dim GlobalMode As Integer = Settings.Get(Of Integer)("LaunchArgumentIndieV2")
            Dim IsModable As Boolean = False
            Dim IsRelease As Boolean = True
            Try
                IsModable = Inst.Version.ModLoaders.Flags.Any OrElse Inst.DisplayType = McInstanceCardType.API
                IsRelease = (Not Inst.Version.IsFool) AndAlso (Not Inst.Version.IsSnapshot) AndAlso (Inst.State <> McInstance.McInstanceState.Old)
            Catch
            End Try
            Select Case GlobalMode
                Case 0 : Return If(NormRoot <> "", NormRoot, NormVersion)
                Case 1 : Return If(IsModable, NormVersion, If(NormRoot <> "", NormRoot, NormVersion))
                Case 2 : Return If(Not IsRelease, NormVersion, If(NormRoot <> "", NormRoot, NormVersion))
                Case 3 : Return If((Not IsRelease) OrElse IsModable, NormVersion, If(NormRoot <> "", NormRoot, NormVersion))
                Case Else : Return NormVersion
            End Select
        Catch
            If NormVersion <> "" AndAlso (IO.Directory.Exists(IO.Path.Combine(NormVersion, "mods")) OrElse IO.Directory.Exists(IO.Path.Combine(NormVersion, "saves"))) Then
                Return NormVersion
            End If
            Return If(NormRoot <> "", NormRoot, NormVersion)
        End Try
    End Function

    Private Shared Function ExtractInstanceLoaders(Inst As McInstance) As Dictionary(Of String, String)
        Dim Map As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
        Try
            Dim Ver = Inst.Version
            If Ver Is Nothing Then Return Map
            Dim JsonText As String = ""
            Try
                JsonText = If(Inst.JsonText, "")
            Catch
            End Try
            For Each Pair In Ver.ModLoaderVersions
                Dim CleanVal As String = If(Pair.Value, "").Trim()
                If CleanVal = "未知版本" Then CleanVal = ""
                Select Case Pair.Key
                    Case ModLoaders.Forge
                        Map("forge") = CleanVal
                    Case ModLoaders.NeoForge
                        Map("neoforge") = CleanVal
                    Case ModLoaders.LiteLoader
                        Map("liteloader") = CleanVal
                    Case ModLoaders.Quilt
                        Map("quilt") = CleanVal
                    Case ModLoaders.Fabric
                        ' PCLCS.McVersion 将 org.quiltmc:quilt-loader 归到 Fabric 键下，这里按 JSON 区分出 quilt
                        If Not Ver.ModLoaderVersions.ContainsKey(ModLoaders.Quilt) AndAlso
                           JsonText.IndexOf("org.quiltmc:quilt-loader", StringComparison.OrdinalIgnoreCase) >= 0 AndAlso
                           JsonText.IndexOf("net.fabricmc:fabric-loader", StringComparison.OrdinalIgnoreCase) < 0 Then
                            Map("quilt") = CleanVal
                        Else
                            Map("fabric") = CleanVal
                        End If
                End Select
            Next
            If Ver.HasOptiFine Then
                Dim OfVer As String = If(Ver.OptiFine, "").Trim()
                If OfVer = "未知版本" Then OfVer = ""
                Map("optifine") = OfVer
            End If
        Catch
        End Try
        Return Map
    End Function

    Private Shared Function CountContentEntriesReadOnly(IndieDir As String, SubFolder As String, AllowDirectories As Boolean) As Integer
        If String.IsNullOrEmpty(IndieDir) Then Return 0
        Dim TargetDir As String = IO.Path.Combine(IndieDir, SubFolder)
        If Not IO.Directory.Exists(TargetDir) Then Return 0
        Dim Count As Integer = 0
        Dim Suffix As String = If(String.Equals(SubFolder, "mods", StringComparison.OrdinalIgnoreCase), ".jar", ".zip")
        Try
            For Each FilePath In IO.Directory.EnumerateFiles(TargetDir)
                Dim Name As String = IO.Path.GetFileName(FilePath)
                If String.IsNullOrEmpty(Name) Then Continue For
                If Name.EndsWithF(".disabled", True) Then
                    Name = Name.Substring(0, Name.Length - 9)
                ElseIf Name.EndsWithF(".old", True) Then
                    Name = Name.Substring(0, Name.Length - 4)
                End If
                If Name.EndsWithF(Suffix, True) Then Count += 1
            Next
        Catch
        End Try
        If AllowDirectories Then
            Try
                For Each DirPath In IO.Directory.EnumerateDirectories(TargetDir)
                    Dim Name As String = IO.Path.GetFileName(DirPath.TrimEnd("\"c, "/"c))
                    If Not String.IsNullOrEmpty(Name) AndAlso Not Name.StartsWithF(".") Then Count += 1
                Next
            Catch
            End Try
        End If
        Return Count
    End Function

    Private Shared Function ComputeDirectorySizeBytesCached(PathVersion As String) As Long
        If String.IsNullOrEmpty(PathVersion) OrElse Not IO.Directory.Exists(PathVersion) Then Return -1L
        Dim NowUtc As DateTime = DateTime.UtcNow
        SyncLock SizeCacheLock
            Dim Cached As KeyValuePair(Of Long, DateTime)
            If SizeCache.TryGetValue(PathVersion, Cached) AndAlso (NowUtc - Cached.Value) < SizeCacheTtl Then
                Return Cached.Key
            End If
        End SyncLock
        Dim Total As Long = ComputeDirectorySizeBytesIterative(PathVersion)
        SyncLock SizeCacheLock
            SizeCache(PathVersion) = New KeyValuePair(Of Long, DateTime)(Total, NowUtc)
        End SyncLock
        Return Total
    End Function

    Private Shared Function ComputeDirectorySizeBytesIterative(RootPath As String) As Long
        Dim Total As Long = 0L
        Dim Stack As New Stack(Of IO.DirectoryInfo)
        Try
            Dim RootInfo As New IO.DirectoryInfo(RootPath)
            If Not RootInfo.Exists Then Return -1L
            If (RootInfo.Attributes And IO.FileAttributes.ReparsePoint) <> 0 Then Return 0L
            Stack.Push(RootInfo)
        Catch
            Return -1L
        End Try
        While Stack.Count > 0
            Dim Current As IO.DirectoryInfo = Stack.Pop()
            Try
                For Each FileItem In Current.EnumerateFiles()
                    Try
                        Total += FileItem.Length
                    Catch
                    End Try
                Next
            Catch
            End Try
            Try
                For Each SubDir In Current.EnumerateDirectories()
                    Try
                        If (SubDir.Attributes And IO.FileAttributes.ReparsePoint) <> 0 Then Continue For
                        Stack.Push(SubDir)
                    Catch
                    End Try
                Next
            Catch
            End Try
        End While
        Return Total
    End Function

    Private Shared Function ReadIniValueSimple(IniPath As String, Key As String) As String
        If String.IsNullOrEmpty(IniPath) OrElse Not IO.File.Exists(IniPath) Then Return ""
        Try
            For Each Line In IO.File.ReadLines(IniPath, Encoding.UTF8)
                Dim Trimmed As String = If(Line, "").Trim()
                If Trimmed = "" OrElse Trimmed.StartsWithF(";") OrElse Trimmed.StartsWithF("#") OrElse Trimmed.StartsWithF("[") Then Continue For
                Dim Sep As Integer = Trimmed.IndexOf(":"c)
                Dim Eq As Integer = Trimmed.IndexOf("="c)
                If Sep < 0 OrElse (Eq >= 0 AndAlso Eq < Sep) Then Sep = Eq
                If Sep <= 0 Then Continue For
                Dim FoundKey As String = Trimmed.Substring(0, Sep).Trim()
                If String.Equals(FoundKey, Key, StringComparison.OrdinalIgnoreCase) Then
                    Return Trimmed.Substring(Sep + 1).Trim()
                End If
            Next
        Catch
        End Try
        Return ""
    End Function

    Private Shared Function ReadLastPlayedUtc(Inst As McInstance, PathIndie As String, IsIsolated As Boolean) As DateTime
        Dim SetupIni As String = If(String.IsNullOrEmpty(Inst.PathVersion), "", IO.Path.Combine(Inst.PathVersion, "PCL", "Setup.ini"))
        If SetupIni <> "" Then
            Dim Raw As String = ""
            Try
                Raw = ReadIni(SetupIni, "LastLaunchUtc", "")
            Catch
            End Try
            If String.IsNullOrWhiteSpace(Raw) Then Raw = ReadIniValueSimple(SetupIni, "LastLaunchUtc")
            If Not String.IsNullOrWhiteSpace(Raw) Then
                Dim Parsed As DateTime
                If DateTime.TryParse(Raw.Trim(), Globalization.CultureInfo.InvariantCulture,
                                     Globalization.DateTimeStyles.AdjustToUniversal Or Globalization.DateTimeStyles.AssumeUniversal, Parsed) Then
                    Return DateTime.SpecifyKind(Parsed, DateTimeKind.Utc)
                End If
            End If
        End If
        If IsIsolated AndAlso Not String.IsNullOrEmpty(PathIndie) Then
            Try
                Dim LatestLog As String = IO.Path.Combine(PathIndie, "logs", "latest.log")
                If IO.File.Exists(LatestLog) Then
                    Return DateTime.SpecifyKind(IO.File.GetLastWriteTimeUtc(LatestLog), DateTimeKind.Utc)
                End If
            Catch
            End Try
        End If
        Return DateTime.MinValue
    End Function

    Private Shared Function ParseJavaReleaseVersion(JavaBinFolder As String) As Version
        If String.IsNullOrWhiteSpace(JavaBinFolder) Then Return Nothing
        Try
            Dim CleanBin As String = JavaBinFolder.Trim().TrimEnd("\"c, "/"c)
            Dim ParentDir As String = IO.Path.GetDirectoryName(CleanBin)
            If String.IsNullOrEmpty(ParentDir) Then Return Nothing
            Dim ReleaseFile As String = IO.Path.Combine(ParentDir, "release")
            If Not IO.File.Exists(ReleaseFile) Then Return Nothing
            For Each Line In IO.File.ReadLines(ReleaseFile, Encoding.UTF8)
                If Line Is Nothing Then Continue For
                Dim Trimmed As String = Line.Trim()
                If Not Trimmed.StartsWith("JAVA_VERSION=", StringComparison.OrdinalIgnoreCase) Then Continue For
                Dim VerStr As String = Trimmed.Substring(13).Trim().Trim(""""c)
                VerStr = VerStr.Replace("_", ".").Replace("+", ".")
                Dim Dash As Integer = VerStr.IndexOf("-"c)
                If Dash > 0 Then VerStr = VerStr.Substring(0, Dash)
                If VerStr.StartsWith("1.", StringComparison.Ordinal) Then VerStr = VerStr.Substring(2)
                Dim Parts = VerStr.Split("."c).Where(Function(S) S <> "").Take(4).ToList()
                If Parts.Count = 0 Then Return Nothing
                While Parts.Count < 2
                    Parts.Add("0")
                End While
                Dim Parsed As Version = Nothing
                If Version.TryParse(String.Join(".", Parts), Parsed) Then Return Parsed
            Next
        Catch
        End Try
        Return Nothing
    End Function

    Private Shared Function ScanInstanceFolderJavaRelease(RootPath As String, MaxDepth As Integer) As Version
        If String.IsNullOrEmpty(RootPath) OrElse Not IO.Directory.Exists(RootPath) Then Return Nothing
        Dim Stack As New Stack(Of KeyValuePair(Of IO.DirectoryInfo, Integer))
        Try
            Stack.Push(New KeyValuePair(Of IO.DirectoryInfo, Integer)(New IO.DirectoryInfo(RootPath), 0))
        Catch
            Return Nothing
        End Try
        While Stack.Count > 0
            Dim Current = Stack.Pop()
            Dim Dir = Current.Key
            Dim Depth = Current.Value
            Try
                Dim ReleaseFile As String = IO.Path.Combine(Dir.FullName, "release")
                Dim BinJava As String = IO.Path.Combine(Dir.FullName, "bin")
                If IO.File.Exists(ReleaseFile) AndAlso IO.Directory.Exists(BinJava) Then
                    Dim Ver = ParseJavaReleaseVersion(BinJava)
                    If Ver IsNot Nothing Then Return Ver
                End If
            Catch
            End Try
            If Depth >= MaxDepth Then Continue While
            Try
                For Each SubDir In Dir.EnumerateDirectories()
                    Try
                        If (SubDir.Attributes And IO.FileAttributes.ReparsePoint) <> 0 Then Continue For
                        Stack.Push(New KeyValuePair(Of IO.DirectoryInfo, Integer)(SubDir, Depth + 1))
                    Catch
                    End Try
                Next
            Catch
            End Try
        End While
        Return Nothing
    End Function

    Private Shared Function GetJavaCandidatesReadOnly() As List(Of KeyValuePair(Of Version, String))
        Dim Result As New List(Of KeyValuePair(Of Version, String))
        Dim Override = JavaCandidatesOverride
        If Override IsNot Nothing Then
            For Each Item In Override()
                If Item.Key IsNot Nothing Then Result.Add(Item)
            Next
            Return Result
        End If
        Try
            For Each Entry In Configs.JavaList.Get()
                If Entry Is Nothing Then Continue For
                Dim Ver As Version = Entry.Version
                If Ver Is Nothing Then Ver = ParseJavaReleaseVersion(Entry.Folder)
                If Ver IsNot Nothing Then Result.Add(New KeyValuePair(Of Version, String)(Ver, If(Entry.Folder, "")))
            Next
        Catch
        End Try
        Return Result
    End Function

    Private Shared Function ResolveInstanceJavaReadOnly(Inst As McInstance) As (VersionText As String, Major As Integer, Mode As String)
        Dim ModeCode As Integer = 0
        Try
            ModeCode = Settings.Get(Of Integer)("VersionArgumentJavaV2", Instance:=Inst)
        Catch
        End Try
        ' 无 Settings 初始化时，允许直接从 PCL\config.json 推断 forced 模式
        If ModeCode = 0 Then
            Try
                Dim RawMode As String = ReadInstanceConfigJavaField(Inst, "VersionArgumentJavaV2")
                Dim ParsedMode As Integer
                If Integer.TryParse(RawMode, ParsedMode) Then ModeCode = ParsedMode
            Catch
            End Try
        End If
        Dim Mode As String
        Select Case ModeCode
            Case 1 : Mode = "range"
            Case 2 : Mode = "instance-folder"
            Case 3 : Mode = "forced"
            Case Else : Mode = "auto"
        End Select

        If ModeCode = 3 Then
            Try
                Dim Forced = Configs.JavaForced.Get(Inst.Config)
                If Forced IsNot Nothing Then
                    Dim Ver As Version = Forced.Version
                    If Ver Is Nothing Then Ver = ParseJavaReleaseVersion(Forced.Folder)
                    If Ver IsNot Nothing Then Return (Ver.ToString(), Ver.Major, Mode)
                End If
            Catch
            End Try
            Return ("", 0, Mode)
        End If

        If ModeCode = 2 Then
            Dim NormVersion As String = NormalizeSlashDir(Inst.PathVersion)
            For Each Candidate In GetJavaCandidatesReadOnly()
                If Candidate.Key IsNot Nothing AndAlso Not String.IsNullOrEmpty(Candidate.Value) AndAlso
                   NormalizeSlashDir(Candidate.Value).StartsWithF(NormVersion, True) Then
                    Return (Candidate.Key.ToString(), Candidate.Key.Major, Mode)
                End If
            Next
            Dim Scanned = ScanInstanceFolderJavaRelease(NormVersion, 3)
            If Scanned IsNot Nothing Then Return (Scanned.ToString(), Scanned.Major, Mode)
            Return ("", 0, Mode)
        End If

        Dim Range As ValueRange(Of Version) = ValueRange(Of Version).All()
        Try
            Range = ModJava.GetJavaRequirement(Inst).Range
        Catch
        End Try
        If Range Is Nothing OrElse Range.IsEmpty Then Range = ValueRange(Of Version).All()
        For Each Candidate In GetJavaCandidatesReadOnly()
            If Candidate.Key IsNot Nothing AndAlso Range.Contains(Candidate.Key) Then
                Return (Candidate.Key.ToString(), Candidate.Key.Major, Mode)
            End If
        Next
        Return ("", 0, Mode)
    End Function

    Private Shared Function ReadInstanceConfigJavaField(Inst As McInstance, Key As String) As String
        Try
            If Inst Is Nothing OrElse String.IsNullOrEmpty(Inst.PathVersion) Then Return ""
            Dim ConfigPath As String = IO.Path.Combine(Inst.PathVersion, "PCL", "config.json")
            If Not IO.File.Exists(ConfigPath) Then Return ""
            Dim Obj = JObject.Parse(IO.File.ReadAllText(ConfigPath, Encoding.UTF8))
            Dim Token = Obj(Key)
            If Token Is Nothing Then Return ""
            Return Token.ToString()
        Catch
            Return ""
        End Try
    End Function
End Class

''' <summary>
''' 当前实例里的一个内容文件（模组 / 资源包 / 光影，API v7.3，需要 mods.read 权限，只读）。
''' </summary>
Public Class PluginContentEntry
    ''' <summary>文件名（不含 .disabled / .old 后缀），可以直接传给 SetModEnabled。</summary>
    Public Property FileName As String = ""
    ''' <summary>显示名（去掉了 .jar / .zip 扩展名）。</summary>
    Public Property Name As String = ""
    ''' <summary>类型：mods / resourcepacks / shaderpacks。</summary>
    Public Property Kind As String = "mods"
    ''' <summary>当前是否启用。</summary>
    Public Property Enabled As Boolean
    ''' <summary>文件大小（字节）。</summary>
    Public Property Size As Long
End Class
''' <summary>
''' 当前账号的信息快照（API v7，需要 account 权限，只读）。
''' </summary>
Public Class PluginAccountSnapshot
    ''' <summary>是否已登录。</summary>
    Public Property Available As Boolean
    ''' <summary>玩家名。</summary>
    Public Property Name As String = ""
    ''' <summary>UUID（只有微软登录才有，其它登录方式为空）。</summary>
    Public Property Uuid As String = ""
    ''' <summary>登录方式：Ms / Legacy / Nide / Auth / None。</summary>
    Public Property LoginType As String = "None"
End Class

''' <summary>
''' 一个游戏日志文件（API v7，需要 logs.read 权限，只读）。
''' </summary>
Public Class PluginLogFile
    ''' <summary>相对实例目录的路径，例如 logs\latest.log。</summary>
    Public Property Path As String = ""
    ''' <summary>文件名。</summary>
    Public Property Name As String = ""
    ''' <summary>最后写入时间。</summary>
    Public Property ModifiedAt As Date = Date.MinValue
    ''' <summary>字节数。</summary>
    Public Property Size As Long
End Class

''' <summary>
''' 一个整合包的识别结果（API v9，只读）。
''' </summary>
Public Class PluginModpackInfo
    ''' <summary>格式名（小写枚举值）：curseforge / modrinth / hmcl / mmc / mcbbs / launcher / archive，直接按小写比较。</summary>
    Public Property Format As String = ""
    ''' <summary>整合包名称（读取自包内描述文件，没有则为空）。</summary>
    Public Property Name As String = ""
    ''' <summary>整合包版本号（包内声明的，不是游戏版本）。</summary>
    Public Property Version As String = ""
    ''' <summary>需要的 Minecraft 版本。</summary>
    Public Property MinecraftVersion As String = ""
    ''' <summary>加载器名（小写）：forge / fabric / quilt / 空；NeoForge 与 Forge 都归入 forge。</summary>
    Public Property Loader As String = ""
    ''' <summary>加载器版本。</summary>
    Public Property LoaderVersion As String = ""
    ''' <summary>包内文件条目数（模组、资源包等的合计，不含 overrides）。</summary>
    Public Property FileCount As Integer
    ''' <summary>其中标记为客户端可选的文件数（CurseForge 的 optional / Modrinth 的 env.client="optional"）。</summary>
    Public Property OptionalCount As Integer
    ''' <summary>
    ''' 可选文件清单（3.10.15），按包内声明顺序；把希望安装的 Key 放进
    ''' <see cref="PluginModpackOptions.OptionalFiles"/> 即可指定装哪些。
    ''' </summary>
    Public Property OptionalFiles As New List(Of PluginModpackOptionalFile)
    ''' <summary>能否在不弹出任何对话框的情况下装完；False 表示需要人工选目录或填版本名。</summary>
    Public Property CanInstallSilently As Boolean
End Class

''' <summary>
''' 整合包里的一个可选文件（3.10.15）。
''' </summary>
Public Class PluginModpackOptionalFile
    ''' <summary>选择用的键：CurseForge 是 fileID，Modrinth 是包内路径（如 mods/foo.jar）。</summary>
    Public Property Key As String = ""
    ''' <summary>给人看的名字：CurseForge 是「项目 ID / 文件 ID」，Modrinth 是文件名。</summary>
    Public Property Name As String = ""
    ''' <summary>装好后在实例里的相对位置；CurseForge 由文件类型决定，这里留空。</summary>
    Public Property Target As String = ""
End Class

''' <summary>
''' 安装整合包时可选的参数（API v9）。
''' </summary>
Public Class PluginModpackOptions
    ''' <summary>目标实例名；留空则用整合包自带的名字，重名会自动加 (2)、(3)。</summary>
    Public Property InstanceName As String = ""
    ''' <summary>实例图标路径（可选，需要在 files 权限的授权范围内）。</summary>
    Public Property Logo As String = ""
    ''' <summary>
    ''' 要一并安装的可选文件 Key（取自 PluginModpackInfo.OptionalFiles），3.10.15 起支持。
    ''' 留空则一个都不装；只有交互安装（非插件静默安装）才会逐个询问用户时，这里传 Nothing。
    ''' </summary>
    Public Property OptionalFiles As List(Of String) = Nothing
    ''' <summary>
    ''' 3.11：整合包来源是 http(s) 地址时，拉取这个文件用的请求头（私有源、鉴权镜像）。
    ''' 与批量下载同一套规则：只在同一主机发送，Range / Host / Content-Length 这类框架头不允许覆盖。
    ''' </summary>
    Public Property Http As PluginHttpOptions = Nothing
    ''' <summary>
    ''' 3.11：装到一个已经存在的实例里（整合包升级 / 打补丁），填那个实例的名字。
    ''' 留空则照旧新建实例。装进已有实例时同名文件会被覆盖，覆盖了哪些会写进
    ''' PluginModpackResult.Conflicts；安装失败不会删除这个实例。
    ''' </summary>
    Public Property TargetInstance As String = ""
End Class

''' <summary>
''' 一次整合包安装的结果（API v9）。
''' </summary>
Public Class PluginModpackResult
    ''' <summary>被安装的整合包文件路径。</summary>
    Public Property File As String = ""
    ''' <summary>识别到的格式名。</summary>
    Public Property Format As String = ""
    ''' <summary>实际创建的实例名。</summary>
    Public Property InstanceName As String = ""
    ''' <summary>是否安装成功。</summary>
    Public Property Success As Boolean
    ''' <summary>失败原因或取消说明；成功时为空。</summary>
    Public Property Message As String = ""
    ''' <summary>
    ''' 3.11：装进已有实例时被覆盖的实例内相对路径（例如 "mods\foo.jar"），按 OrdinalIgnoreCase 排序。
    ''' 新建实例时为空。只报告「装之前就有、装之后内容或时间变了」的文件，不报告新增文件。
    ''' </summary>
    Public Property Conflicts As New List(Of String)
End Class

''' <summary>批量下载目标路径的基准目录（3.10.14）。</summary>
Public Enum PluginDownloadBase
    ''' <summary>相对当前选中的游戏实例目录（默认，需要 instance.write 权限）。</summary>
    Instance = 0
    ''' <summary>相对插件自己的数据目录（Host.DataFolder，不需要额外权限）。</summary>
    DataFolder = 1
    ''' <summary>绝对路径（需要 files 权限，且目标必须命中 plugin.json 里的可写路径）。</summary>
    Absolute = 2
End Enum

''' <summary>
''' 批量下载里的一个文件请求（API v10）。目标路径默认相对当前实例目录；
''' 3.10.14 起可以用 Base 改成插件自己的数据目录或授权过的绝对路径。
''' </summary>
Public Class PluginDownloadRequest
    ''' <summary>下载地址；主机必须在 net.hosts 白名单里。</summary>
    Public Property Url As String = ""
    ''' <summary>
    ''' 目标路径。默认相对当前实例目录，例如 "mods\foo.jar" 或 "config\bar.toml"；
    ''' Base = DataFolder 时相对插件数据目录，Base = Absolute 时是一个绝对路径。
    ''' </summary>
    Public Property RelativePath As String = ""
    ''' <summary>
    ''' 目标路径的基准目录（3.10.14，默认 Instance）。Instance 需要 instance.write；
    ''' DataFolder 落在插件自己的数据目录里，不需要额外权限；Absolute 需要 files 权限且路径在可写列表内。
    ''' </summary>
    Public Property Base As PluginDownloadBase = PluginDownloadBase.Instance

    ''' <summary>可选 SHA-1（40 位十六进制）；给了就会校验，不匹配记为 HashMismatch。</summary>
    Public Property Sha1 As String = ""
    ''' <summary>可选的文件大小；用于统计总量上限，也给下载器做参考。</summary>
    Public Property Size As Long = 0
    ''' <summary>
    ''' 可选的有序备用下载地址（3.10.3）：只有给了 Sha1 才生效，按 Url → AltUrls 的顺序换源；
    ''' 主地址 404/410、确定性 4xx 或内容校验失败时换下一个源，不会对同一源重试。
    ''' </summary>
    Public Property AltUrls As List(Of String) = Nothing
    ''' <summary>
    ''' 可选的自定义请求头（3.10.13，例如 Authorization）。与 PluginDownloadOptions.Headers 合并，
    ''' 同名时以这里为准；只发给 Url 所在的主机，换源到别的主机时不带。
    ''' </summary>
    Public Property Headers As Dictionary(Of String, String) = Nothing
End Class

''' <summary>
''' 批量下载的参数（API v10）。
''' </summary>
Public Class PluginDownloadOptions
    ''' <summary>目标已存在时是否覆盖；False 时已校验通过的文件记为 Skipped。</summary>
    Public Property Overwrite As Boolean = True
    ''' <summary>本次下载的总字节上限，默认 2 GiB；最多可调到 16 GiB（宿主硬上限，声明更大时整批在联网前记为 TooLarge）。</summary>
    Public Property TotalLimitBytes As Long = 2048L * 1024 * 1024
    ''' <summary>
    ''' 是否对单个文件启用断点续传（3.10.7，默认 False）。启用后未下完的文件保留在
    ''' &lt;目标&gt;.pcldownload，下次调用会先核对 Range/206 再续传；临时文件里已有的字节也计入本次上限。
    ''' </summary>
    Public Property [Resume] As Boolean = False
    ''' <summary>
    ''' 建立连接的超时时间（毫秒，3.10.11；默认 15000，可用范围 1000–600000）。
    ''' 与默认值不同的调用会改用逐源顺序下载器，旧的单 URL 快速路径仍然固定 15 秒。
    ''' </summary>
    Public Property ConnectTimeoutMs As Integer = 15000
    ''' <summary>
    ''' 读取响应的超时时间（毫秒，3.10.11；默认 15000，可用范围 1000–600000）。
    ''' </summary>
    Public Property ReadTimeoutMs As Integer = 15000
    ''' <summary>
    ''' 整批下载的速度上限（字节/秒，3.10.11；0 表示不限速）。多文件同时下载时共享同一额度。
    ''' </summary>
    Public Property MaxBytesPerSecond As Long = 0
    ''' <summary>
    ''' 同时下载的文件数（3.10.11；默认 1，可用范围 1–8）。大于 1 时一批文件并行下载，速度上限由整批共享。
    ''' </summary>
    Public Property MaxParallelDownloads As Integer = 1
    ''' <summary>
    ''' 整批文件共用的自定义请求头（3.10.13，例如 Authorization）。逐文件请求头会覆盖同名项；
    ''' 只要带了自定义头就走逐源顺序下载器（旧的宿主下载器无法附加请求头）。
    ''' </summary>
    Public Property Headers As Dictionary(Of String, String) = Nothing
End Class

''' <summary>
''' 单次 HTTP 请求的可选参数（3.10.13）。HttpGetString / HttpDownload / HttpDownloadResult 用它
''' 带自定义请求头与请求方法。
''' <para>Method 支持 GET / HEAD / POST，Body 只在 POST 时发送。请求头最多 20 个，名称 64 字符、
''' 值 1024 字符以内；Host / Content-Length / Range / Connection 等报文框架字段由宿主管理，不允许插件指定。
''' 自定义头只发给 Url 所在的主机：重定向或换源到其他主机时会自动去掉，避免把凭据带给第三方。</para>
''' </summary>
Public Class PluginHttpOptions
    ''' <summary>自定义请求头（名称 → 值）；Nothing 表示不附加。</summary>
    Public Property Headers As Dictionary(Of String, String) = Nothing
    ''' <summary>请求方法：GET（默认）/ HEAD / POST，大小写不敏感。</summary>
    Public Property Method As String = "GET"
    ''' <summary>POST 的请求体（UTF-8 文本）；GET / HEAD 时忽略。</summary>
    Public Property Body As String = Nothing
    ''' <summary>POST 的 Content-Type；默认 application/x-www-form-urlencoded; charset=utf-8。</summary>
    Public Property ContentType As String = "application/x-www-form-urlencoded; charset=utf-8"
End Class

''' <summary>
''' 单次 HTTP 请求的完整响应（API v12）。插件通过 Host.HttpRequest 取得。
''' 4xx / 5xx 也以本对象返回（不抛 WebException）；网络层失败才抛异常。
''' </summary>
Public Class PluginHttpResponse
    ''' <summary>响应状态码（不会为 1xx；3xx 已被宿主跟随重定向，除超出上限外不会返回）。</summary>
    Public Property StatusCode As Integer = 0
    ''' <summary>状态原因短语（服务器未给出时为空字符串）。</summary>
    Public Property StatusDescription As String = ""
    ''' <summary>最终响应的 URL（跟随重定向后的地址；未重定向时就是请求地址，相对重定向已解析为绝对地址）。</summary>
    Public Property ResponseUrl As String = ""
    ''' <summary>响应头（名称不区分大小写；同名多值由 .NET 以 ", " 连接；Set-Cookie 会被合并，不保证可逐条还原）。</summary>
    Public Property Headers As Dictionary(Of String, String) = New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
    ''' <summary>响应体原始字节；无响应体时为空数组（永不为 Nothing）。4xx/5xx 读取至多 8 MiB，超出部分丢弃且不抛异常。</summary>
    Public Property Body As Byte() = New Byte() {}
    ''' <summary>按响应头 Content-Type 的 charset 解码的文本（缺省 UTF-8；无法识别 charset 时回退 UTF-8）。无响应体时为空字符串。</summary>
    Public Property Text As String = ""
End Class

''' <summary>
''' 批量下载中单个文件的结果（API v10）。
''' </summary>
Public Class PluginDownloadItemResult
    ''' <summary>原始请求的下载地址。</summary>
    Public Property Url As String = ""
    ''' <summary>原始请求的相对路径。</summary>
    Public Property RelativePath As String = ""
    ''' <summary>Ok / Skipped / Denied / TooLarge / HashMismatch / Failed / Canceled。</summary>
    Public Property Status As String = "Failed"
    ''' <summary>失败或跳过的中文说明。</summary>
    Public Property Message As String = ""
    ''' <summary>实际写入的字节数（未知时为 0）。</summary>
    Public Property Bytes As Long = 0
End Class

''' <summary>
''' 可选的整合包事件接口（API v9）。插件在实现 IPclPlugin 的同时实现本接口，
''' 即可在它自己发起（或任何插件发起）的整合包安装结束时收到回调。
''' </summary>
Public Interface IPclPluginModpack
    ''' <summary>整合包安装结束（成功、失败或被取消都会调用）。</summary>
    Sub OnModpackInstalled(Result As PluginModpackResult)
End Interface

''' <summary>
''' 可选的批量下载事件接口（API v10）。插件实现本接口后，任何插件发起的
''' DownloadFiles 结束时都会收到逐文件结果。
''' </summary>
Public Interface IPclPluginDownloads
    ''' <summary>批量下载结束（每个文件的结果都在列表里，成功与失败都有）。</summary>
    Sub OnDownloadsFinished(Results As List(Of PluginDownloadItemResult))
End Interface

    ''' <summary>
    ''' 批量下载中单个文件的实时进度（API v10，可选）。只在状态或字节数变化时回调，不会每毫秒刷一次。
    ''' </summary>
    Public Class PluginDownloadFileProgress
        ''' <summary>原始请求的下载地址。</summary>
        Public Property Url As String = ""
        ''' <summary>原始请求的相对路径。</summary>
        Public Property RelativePath As String = ""
        ''' <summary>Waiting / Downloading / Finished / Failed / Canceled。</summary>
        Public Property State As String = "Waiting"
        ''' <summary>已接收字节数。</summary>
        Public Property BytesReceived As Long = 0
        ''' <summary>文件总字节数；服务器没报大小时为 0。</summary>
        Public Property TotalBytes As Long = 0
        ''' <summary>0~1 的完成比例；总大小未知时为 0。</summary>
        Public Property Progress As Double = 0
    End Class

''' <summary>下载任务来源（API v12）。</summary>
Public Enum PluginDownloadSource
    ''' <summary>插件通过 Host.DownloadFiles 发起的下载批次。</summary>
    Plugin = 0
    ''' <summary>启动器内建下载（名称包含“下载”或“Download”的顶层 LoaderDownload，经宿主下载事件登记）。</summary>
    Launcher = 1
End Enum

''' <summary>下载任务状态（API v12）。</summary>
Public Enum PluginDownloadState
    ''' <summary>已登记、尚未开始（极短状态，读取时通常只会看到 Running 或终态）。</summary>
    Pending = 0
    ''' <summary>下载进行中。</summary>
    Running = 1
    ''' <summary>已完成。</summary>
    Completed = 2
    ''' <summary>已取消（Error = "已取消"）。</summary>
    Canceled = 3
    ''' <summary>失败（Error 为失败原因）。</summary>
    Failed = 4
End Enum

''' <summary>下载任务快照（API v12）。是读到时拷贝出的副本：修改它不会影响任务表。</summary>
Public Class PluginDownloadTaskInfo
    ''' <summary>任务 ID：插件下载为 "dl-1"、"dl-2"…；内建下载为 "launcher-1"、"launcher-2"…。进程内只增不减。</summary>
    Public Property Id As String = ""
    ''' <summary>任务来源。</summary>
    Public Property Source As PluginDownloadSource
    ''' <summary>任务标题（插件下载为 Host.DownloadFiles 的批次标题，如“插件下载：1 个文件”；内建下载为 LoaderDownload.Name）。</summary>
    Public Property Name As String = ""
    ''' <summary>任务状态。</summary>
    Public Property State As PluginDownloadState
    ''' <summary>已接收字节数。Launcher 来源不统计，恒为 0。</summary>
    Public Property BytesReceived As Long = 0
    ''' <summary>总字节数（所有文件大小已知时为总和；未知时为 -1）。Launcher 来源恒为 -1。</summary>
    Public Property TotalBytes As Long = -1
    ''' <summary>开始时间（UTC，Kind = Utc）。Pending 时为登记时间；Running 时为实际开始时间。</summary>
    Public Property StartTime As DateTime
    ''' <summary>结束时间（UTC，Kind = Utc）。未结束时为 DateTime.MinValue。</summary>
    Public Property FinishTime As DateTime = DateTime.MinValue
    ''' <summary>错误信息或失败原因；无错误为空字符串；取消时为 "已取消"。</summary>
    Public Property [Error] As String = ""
    ''' <summary>发起下载的插件 ID；仅 Source = Plugin 时非空，Launcher 来源为空字符串。</summary>
    Public Property PluginId As String = ""
End Class

''' <summary>下载任务表的内部记录（API v12，插件不可见）。</summary>
Friend Class PluginDownloadTaskRecord
    Public Id As String = ""
    Public Source As PluginDownloadSource
    Public Name As String = ""
    Public PluginId As String = ""
    Public State As PluginDownloadState
    Public BytesReceived As Long
    Public TotalBytes As Long = -1
    Public StartTime As DateTime
    Public FinishTime As DateTime = DateTime.MinValue
    Public [Error] As String = ""
    Public Task As PluginTaskHandle
    Public LastProgressEventUtc As DateTime = DateTime.MinValue
    ''' <summary>旧下载路径（宿主 LoaderDownload）本批次的文件；结束事件按落地长度补全字节用。</summary>
    Public LegacyFiles As List(Of NetFile)
End Class

''' <summary>下载任务表（API v12）。所有实例共享同一张表；只保留最近 500 条（优先保留未结束的任务）。</summary>
Public Class PluginDownloadManager
    Private Shared ReadOnly Gate As New Object()
    Private Shared ReadOnly Tasks As New List(Of PluginDownloadTaskRecord)
    Private Shared NextPluginSeq As Integer
    Private Shared NextLauncherSeq As Integer

    ''' <summary>列出保留中的全部任务快照（最多 500 条），按 StartTime 升序；StartTime 相同按 Id 序数升序。</summary>
    Public Function List() As List(Of PluginDownloadTaskInfo)
        SyncLock Gate
            RefreshLauncherStatesLocked()
            Dim Result As New List(Of PluginDownloadTaskInfo)
            For Each Record As PluginDownloadTaskRecord In Tasks
                Result.Add(SnapshotLocked(Record))
            Next
            Result.Sort(Function(A As PluginDownloadTaskInfo, B As PluginDownloadTaskInfo)
                            Dim Cmp As Integer = A.StartTime.CompareTo(B.StartTime)
                            If Cmp <> 0 Then Return Cmp
                            Return String.CompareOrdinal(A.Id, B.Id)
                        End Function)
            Return Result
        End SyncLock
    End Function

    ''' <summary>按 ID 查询任务快照（ID 不区分大小写）；不存在返回 Nothing。</summary>
    Public Function [Get](Id As String) As PluginDownloadTaskInfo
        If String.IsNullOrEmpty(Id) Then Return Nothing
        SyncLock Gate
            RefreshLauncherStatesLocked()
            For Each Record As PluginDownloadTaskRecord In Tasks
                If String.Equals(Record.Id, Id, StringComparison.OrdinalIgnoreCase) Then Return SnapshotLocked(Record)
            Next
        End SyncLock
        Return Nothing
    End Function

    ''' <summary>请求取消任务。True = 已向任务发出取消请求；False = 不存在、已结束、来源为内建下载或任务句柄尚未就绪。不等待收尾。</summary>
    Public Function Cancel(Id As String) As Boolean
        If String.IsNullOrEmpty(Id) Then Return False
        Dim TargetHandle As PluginTaskHandle = Nothing
        SyncLock Gate
            RefreshLauncherStatesLocked()
            For Each Record As PluginDownloadTaskRecord In Tasks
                If String.Equals(Record.Id, Id, StringComparison.OrdinalIgnoreCase) Then
                    If Record.Source <> PluginDownloadSource.Plugin Then Return False
                    If Record.State <> PluginDownloadState.Pending AndAlso Record.State <> PluginDownloadState.Running Then Return False
                    If Record.Task Is Nothing Then Return False
                    TargetHandle = Record.Task
                    Exit For
                End If
            Next
        End SyncLock
        If TargetHandle Is Nothing Then Return False
        Try
            TargetHandle.Cancel()
        Catch ex As Exception
            Logger.Error(ex, "取消插件下载任务失败", LogBehavior.None)
            Return False
        End Try
        Return True
    End Function

    ''' <summary>登记一个插件下载任务（DownloadFiles 调用）。</summary>
    Friend Shared Function RegisterPluginTask(Title As String, PluginId As String) As PluginDownloadTaskRecord
        SyncLock Gate
            NextPluginSeq += 1
            Dim Record As New PluginDownloadTaskRecord With {
                .Id = "dl-" & NextPluginSeq,
                .Source = PluginDownloadSource.Plugin,
                .Name = If(Title, ""),
                .PluginId = If(PluginId, ""),
                .State = PluginDownloadState.Pending,
                .BytesReceived = 0,
                .TotalBytes = -1,
                .StartTime = DateTime.UtcNow,
                .LastProgressEventUtc = DateTime.MinValue
            }
            Tasks.Add(Record)
            TrimLocked()
            Return Record
        End SyncLock
    End Function

    ''' <summary>登记一个启动器内建下载任务（来自宿主 RaiseDownloadStarted），返回载荷用的快照。</summary>
    Friend Shared Function RegisterLauncherTask(Name As String) As PluginDownloadTaskInfo
        SyncLock Gate
            NextLauncherSeq += 1
            Dim Record As New PluginDownloadTaskRecord With {
                .Id = "launcher-" & NextLauncherSeq,
                .Source = PluginDownloadSource.Launcher,
                .Name = If(Name, ""),
                .State = PluginDownloadState.Running,
                .BytesReceived = 0,
                .TotalBytes = -1,
                .StartTime = DateTime.UtcNow
            }
            Tasks.Add(Record)
            TrimLocked()
            Return SnapshotLocked(Record)
        End SyncLock
    End Function

    ''' <summary>把启动器内建下载标记为完成/失败（来自宿主 RaiseDownloadFinished），返回载荷用的快照；找不到活动记录时返回 Nothing。</summary>
    Friend Shared Function FinishLauncherTask(Name As String, Success As Boolean) As PluginDownloadTaskInfo
        SyncLock Gate
            For i As Integer = Tasks.Count - 1 To 0 Step -1
                Dim Record As PluginDownloadTaskRecord = Tasks(i)
                If Record.Source = PluginDownloadSource.Launcher AndAlso String.Equals(Record.Name, If(Name, ""), StringComparison.Ordinal) AndAlso
                   (Record.State = PluginDownloadState.Pending OrElse Record.State = PluginDownloadState.Running) Then
                    If Success Then
                        Record.State = PluginDownloadState.Completed
                    Else
                        Record.State = PluginDownloadState.Failed
                        Record.Error = "启动器内建下载失败"
                    End If
                    Record.FinishTime = DateTime.UtcNow
                    Return SnapshotLocked(Record)
                End If
            Next
        End SyncLock
        Return Nothing
    End Function

    ''' <summary>按标题查找最近的活动插件下载任务（旧路径内部 LoaderDownload 的事件载荷用）。</summary>
    Friend Shared Function FindActivePluginTask(Name As String) As PluginDownloadTaskInfo
        SyncLock Gate
            For i As Integer = Tasks.Count - 1 To 0 Step -1
                Dim Record As PluginDownloadTaskRecord = Tasks(i)
                If Record.Source = PluginDownloadSource.Plugin AndAlso String.Equals(Record.Name, If(Name, ""), StringComparison.Ordinal) AndAlso
                   (Record.State = PluginDownloadState.Pending OrElse Record.State = PluginDownloadState.Running) Then
                    Return SnapshotLocked(Record)
                End If
            Next
        End SyncLock
        Return Nothing
    End Function

    ''' <summary>旧下载路径结束事件补全：按本批次 NetFile 的落地长度计算 {实收, 总量（未知为 -1）}；没有活动批次时返回 Nothing。</summary>
    Friend Shared Function GetLegacyTotals(Name As String) As Long()
        Dim Files As List(Of NetFile) = Nothing
        SyncLock Gate
            For i As Integer = Tasks.Count - 1 To 0 Step -1
                Dim Record As PluginDownloadTaskRecord = Tasks(i)
                If Record.Source = PluginDownloadSource.Plugin AndAlso String.Equals(Record.Name, If(Name, ""), StringComparison.Ordinal) AndAlso
                   (Record.State = PluginDownloadState.Pending OrElse Record.State = PluginDownloadState.Running) Then
                    Files = Record.LegacyFiles
                    Exit For
                End If
            Next
        End SyncLock
        If Files Is Nothing OrElse Files.Count = 0 Then Return Nothing
        Dim Done As Long = 0
        Dim Total As Long = 0
        Dim TotalKnown As Boolean = True
        For Each Nf In Files
            If Nf Is Nothing Then Continue For
            Dim OnDisk As Long = 0
            Try
                If Not String.IsNullOrEmpty(Nf.LocalPath) AndAlso IO.File.Exists(Nf.LocalPath) Then OnDisk = New IO.FileInfo(Nf.LocalPath).Length
            Catch
            End Try
            Dim FileSize As Long = Math.Max(0L, Nf.FileSize)
            Done += Math.Max(OnDisk, Math.Max(0L, Nf.DownloadDone))
            If FileSize > 0 Then
                Total += FileSize
            ElseIf OnDisk > 0 Then
                Total += OnDisk
            Else
                TotalKnown = False
            End If
        Next
        Return New Long() {Done, If(TotalKnown AndAlso Total > 0, Total, -1L)}
    End Function

    ''' <summary>标记任务开始。</summary>
    Friend Shared Sub MarkRunning(Record As PluginDownloadTaskRecord)
        If Record Is Nothing Then Return
        SyncLock Gate
            If Record.State = PluginDownloadState.Pending Then
                Record.State = PluginDownloadState.Running
                Record.StartTime = DateTime.UtcNow
            End If
        End SyncLock
    End Sub

    ''' <summary>更新进度；距上次进度事件 ≥ 500 毫秒时发一次“下载进度”事件（每个任务首次更新必发）。</summary>
    Friend Shared Sub UpdateProgress(Record As PluginDownloadTaskRecord, BytesReceived As Long, TotalBytes As Long)
        If Record Is Nothing Then Return
        Dim Snapshot As PluginDownloadTaskInfo = Nothing
        SyncLock Gate
            If Record.State <> PluginDownloadState.Pending AndAlso Record.State <> PluginDownloadState.Running Then Return
            Record.BytesReceived = Math.Max(0, BytesReceived)
            If TotalBytes > 0 Then Record.TotalBytes = TotalBytes
            Dim NowUtc As DateTime = DateTime.UtcNow
            If (NowUtc - Record.LastProgressEventUtc).TotalMilliseconds >= 500 Then
                Record.LastProgressEventUtc = NowUtc
                Snapshot = SnapshotLocked(Record)
            End If
        End SyncLock
        If Snapshot IsNot Nothing Then EmitDownloadProgressEvent(Snapshot)
    End Sub

    ''' <summary>收尾前用最终结果补齐字节数（不额外发事件）。</summary>
    Friend Shared Sub FinalizePluginProgress(Record As PluginDownloadTaskRecord, FinalBytes As Long)
        If Record Is Nothing Then Return
        SyncLock Gate
            If Record.State <> PluginDownloadState.Pending AndAlso Record.State <> PluginDownloadState.Running Then Return
            If FinalBytes > Record.BytesReceived Then Record.BytesReceived = FinalBytes
            If Record.TotalBytes <= 0 AndAlso FinalBytes > 0 Then Record.TotalBytes = FinalBytes
        End SyncLock
    End Sub

    ''' <summary>顺序下载路径：把整批计划汇总为任务进度（每个计划先写自己的 ProgressBytes）。</summary>
    Friend Shared Sub SyncPlanRecord(Plans As List(Of PluginHost.PluginDownloadPlan))
        If Plans Is Nothing OrElse Plans.Count = 0 Then Return
        Dim Record As PluginDownloadTaskRecord = Nothing
        For Each Plan As PluginHost.PluginDownloadPlan In Plans
            If Plan IsNot Nothing AndAlso Plan.OwnerRecord IsNot Nothing Then
                Record = Plan.OwnerRecord
                Exit For
            End If
        Next
        If Record Is Nothing Then Return
        Dim Done As Long = 0
        Dim Total As Long = 0
        Dim TotalKnown As Boolean = True
        For Each Plan As PluginHost.PluginDownloadPlan In Plans
            If Plan Is Nothing Then Continue For
            Done += Math.Max(0, Plan.ProgressBytes)
            Dim Size As Long = If(Plan.DeclaredSize > 0, Plan.DeclaredSize, Plan.TotalKnown)
            If Size > 0 Then
                Total += Size
            Else
                TotalKnown = False
            End If
        Next
        UpdateProgress(Record, Done, If(TotalKnown AndAlso Total > 0, Total, -1))
    End Sub

    ''' <summary>结束插件任务并强制发一次终态“下载进度”事件；已结束的记录不会被改写。</summary>
    Friend Shared Sub MarkFinished(Record As PluginDownloadTaskRecord, State As PluginDownloadState, Optional ErrorMessage As String = "")
        If Record Is Nothing Then Return
        Dim Snapshot As PluginDownloadTaskInfo = Nothing
        SyncLock Gate
            If Record.State = PluginDownloadState.Completed OrElse Record.State = PluginDownloadState.Canceled OrElse Record.State = PluginDownloadState.Failed Then Return
            Record.State = State
            Record.Error = If(ErrorMessage, "")
            Record.FinishTime = DateTime.UtcNow
            Record.Task = Nothing
            If Record.Source = PluginDownloadSource.Plugin Then Snapshot = SnapshotLocked(Record)
        End SyncLock
        If Snapshot IsNot Nothing Then EmitDownloadProgressEvent(Snapshot)
    End Sub

    ''' <summary>内建下载超过 6 小时没有收到完成事件时标记失败（调用方已持有 Gate）。</summary>
    Private Shared Sub RefreshLauncherStatesLocked()
        Dim NowUtc As DateTime = DateTime.UtcNow
        For Each Record As PluginDownloadTaskRecord In Tasks
            If Record.Source = PluginDownloadSource.Launcher AndAlso (Record.State = PluginDownloadState.Pending OrElse Record.State = PluginDownloadState.Running) Then
                If (NowUtc - Record.StartTime).TotalHours >= 6 Then
                    Record.State = PluginDownloadState.Failed
                    Record.Error = "启动器内建下载超时：6 小时内未收到完成事件（可能已被取消）"
                    Record.FinishTime = NowUtc
                End If
            End If
        Next
    End Sub

    Private Shared Function SnapshotLocked(Record As PluginDownloadTaskRecord) As PluginDownloadTaskInfo
        Dim Info As New PluginDownloadTaskInfo With {
            .Id = Record.Id,
            .Source = Record.Source,
            .Name = Record.Name,
            .State = Record.State,
            .BytesReceived = Record.BytesReceived,
            .TotalBytes = Record.TotalBytes,
            .StartTime = Record.StartTime,
            .FinishTime = Record.FinishTime,
            .PluginId = Record.PluginId
        }
        Info.[Error] = If(Record.[Error], "")
        Return Info
    End Function

    Private Shared Sub TrimLocked()
        Dim Index As Integer = 0
        While Tasks.Count > 500 AndAlso Index < Tasks.Count
            Dim Record As PluginDownloadTaskRecord = Tasks(Index)
            If Record.State = PluginDownloadState.Pending OrElse Record.State = PluginDownloadState.Running Then
                Index += 1
            Else
                Tasks.RemoveAt(Index)
            End If
        End While
    End Sub

    ''' <summary>API v12：把下载任务快照作为“下载进度”事件入队（仅插件下载任务）。</summary>
    Friend Shared Sub EmitDownloadProgressEvent(Snapshot As PluginDownloadTaskInfo)
        If Snapshot Is Nothing OrElse Snapshot.Source <> PluginDownloadSource.Plugin Then Return
        EmitPluginEvent(PluginEvents.DownloadProgress, Snapshot.Id, Snapshot.Name, Snapshot.BytesReceived, Snapshot.TotalBytes, Snapshot.State.ToString())
    End Sub
End Class

    ''' <summary>
    ''' 可选的下载进度接口（API v10）。插件实现本接口后，任何插件发起的 DownloadFiles
    ''' 都会在下载过程中回调每个文件的进度；只调用实现了本接口的插件。
    ''' </summary>
    Public Interface IPclPluginDownloadProgress
        ''' <summary>某个文件的下载进度发生变化（Waiting / Downloading / Finished / Canceled）。</summary>
        Sub OnDownloadProgress(Item As PluginDownloadFileProgress)
    End Interface

    ''' <summary>
    ''' 可选的服务器同步接口（API v10）。启动游戏前后各回调一次，用于开服前补齐 / 校验文件、
    ''' 开服后记录状态。钩子跑在独立任务上并带超时（启动前 15 秒、启动后 5 秒），超时只记一次、不阻塞启动。
    ''' <para>想改 JVM / 游戏参数的插件仍用 IPclPluginEvents.OnGameLaunching 的 ExtraJvmArgs / ExtraGameArgs。</para>
    ''' </summary>
    Public Interface IPclPluginServerSync
        ''' <summary>即将启动游戏（此时还能改实例里的文件）。</summary>
        Sub OnBeforeLaunch(Info As PluginLaunchInfo)
        ''' <summary>游戏进程已经启动（Info.ProcessId 已可用）。</summary>
        Sub OnAfterLaunch(Info As PluginLaunchInfo)
    End Interface

''' <summary>
''' 提供给插件的宿主对象。
''' </summary>
Public Class PluginHost

    Public ReadOnly Info As ModPlugin.PluginInfo

    ''' <summary>API v6：插件间服务注册表（也可以直接用模块级的 ModPlugin.PluginServices）。</summary>
    Public ReadOnly Services As PluginServiceAccessor

    ''' <summary>API v6：后台任务（会出现在「任务管理」里，可显示进度、可取消）。</summary>
    Public ReadOnly Tasks As PluginTaskManager

    ''' <summary>API v6.4：管理其他插件（列出/导入/启停/卸载），需要 plugins 权限。</summary>
    Public ReadOnly Plugins As ModPlugin.PluginHostPlugins

    ''' <summary>API v13：只读实例快照与详情（List / Get / Current），需要 instance.read 权限。</summary>
    Public ReadOnly Instances As PluginInstanceManager

    Friend Sub New(Info As ModPlugin.PluginInfo)
        Me.Info = Info
        Me.Services = New PluginServiceAccessor(If(Info.Id, Info.DisplayName))
        Me.Tasks = New PluginTaskManager(If(Info.Id, Info.DisplayName))
        Me.Plugins = New ModPlugin.PluginHostPlugins(Info)
        Me.Instances = New PluginInstanceManager(Info)
        Me.Events.OwnerInfo = Info
    End Sub

    ''' <summary>API v13：最近一次主页面或子页面切换的结构化信息。</summary>
    Public ReadOnly Property CurrentPage As PluginPageChangeInfo
        Get
            Return ModPlugin.CurrentPageInfo
        End Get
    End Property

    ''' <summary>API v6：在开发日志里记一条信息（会显示在插件页的开发模式控制台）。</summary>
    Public Sub DevLog(Message As String)
        PluginDevLog.Info(Info.DisplayName, If(Message, ""))
    End Sub

    ''' <summary>插件自己的数据目录（会自动创建）。</summary>
    Public ReadOnly Property DataFolder As String
        Get
            Dim Folder = Path.Combine(Info.Folder, "data")
            Directory.CreateDirectory(Folder)
            Return Folder
        End Get
    End Property

    ''' <summary>写入启动器日志。</summary>
    Public Sub Log(Message As String)
        Logger.Info("[插件 " & Info.DisplayName & "] " & If(Message, ""))
    End Sub

    ''' <summary>左下角弹出提示。</summary>
    Public Sub Hint(Message As String, Optional Type As HintType = HintType.Blue)
        ModMain.Hint("[" & Info.DisplayName & "] " & If(Message, ""), Type, True)
    End Sub

    ''' <summary>弹出对话框。</summary>
    Public Sub Message(Title As String, Text As String)
        'v10.3：OnLoad 现在可能在后台线程执行，模态框必须回到 UI 线程
        ModBase.RunInUiWait(Sub() MyMsgBox(Text, Title))
    End Sub

    ''' <summary>
    ''' 用系统默认浏览器打开一个网页。只接受 http / https，其它协议一律拒绝并返回 False。
    ''' 这里走的是启动器自己的打开逻辑：打不开时会记日志、把网址复制到剪贴板并弹提示。
    ''' </summary>
    ''' <param name="Url">完整网址，例如 https://example.com。</param>
    ''' <returns>网址被接受并发起打开时返回 True。</returns>
    Public Function OpenUrl(Url As String) As Boolean
        Dim Text As String = If(Url, "").Trim()
        If Not Text.StartsWithF("http://", True) AndAlso Not Text.StartsWithF("https://", True) Then
            '插件只允许打开网页：minecraft:// 之类会让插件借系统协议处理器做别的事
            Logger.Warn($"[插件 {Info.DisplayName}] 拒绝打开非网页地址：{Text}")
            Info.AddEvent("拒绝打开非网页地址：" & Text)
            Return False
        End If
        ModBase.OpenWebsite(Text)
        Return True
    End Function

    ''' <summary>在资源管理器中打开插件目录。</summary>
    Public Sub OpenFolder()
        ModPlugin.OpenFolder()
    End Sub

    ''' <summary>当前选中的游戏版本名（未选择时返回空字符串）。</summary>
    Public ReadOnly Property InstanceName As String
        Get
            If McInstanceSelected Is Nothing Then Return ""
            Return If(McInstanceSelected.Name, "")
        End Get
    End Property

    ''' <summary>当前版本隔离目录（未选择版本时返回空字符串）。</summary>
    Public ReadOnly Property InstanceFolder As String
        Get
            If McInstanceSelected Is Nothing Then Return ""
            Return If(McInstanceSelected.PathIndie, "")
        End Get
    End Property

    ''' <summary>当前登录的玩家名（未登录时返回空字符串）。</summary>
    Public ReadOnly Property PlayerName As String
        Get
            Return If(McLoginName(), "")
        End Get
    End Property

    ''' <summary>跳到启动器的主页面。Page 对应 FormMain.PageType 的数值，例如 1 = PageType.Launch。</summary>
    Public Sub Navigate(Page As Integer)
        'v8：插件内部跳转要绕过「槽位接管」重定向，否则会被弹回插件页
        ModBase.RunInUi(Sub()
                            If ModMain.FrmMain Is Nothing Then Return
                            ModMain.FrmMain.SkipSlotRedirect = True
                            Try
                                ModMain.FrmMain.PageChange(New FormMain.PageStackData With {.Page = CType(Page, FormMain.PageType)})
                            Finally
                                ModMain.FrmMain.SkipSlotRedirect = False
                            End Try
                        End Sub)
    End Sub

    ''' <summary>v8：启用某个内置功能页（1=下载、2=联机）。页面内容仍是启动器原版实现，只是默认不提供、由插件启用。</summary>
    Public Sub EnableBuiltInPage(Page As Integer)
        Dim OwnerId As String = If(Info Is Nothing, "", Info.Id)
        ModPlugin.SetBuiltInPageEnabled(Page, True, OwnerId)
    End Sub

    ''' <summary>v8：停用某个内置功能页（1=下载、2=联机），入口隐藏并回到启动页。</summary>
    Public Sub DisableBuiltInPage(Page As Integer)
        ModPlugin.SetBuiltInPageEnabled(Page, False)
    End Sub

    ''' <summary>v8：查询某个内置功能页当前是否可用。</summary>
    Public Function IsBuiltInPageEnabled(Page As Integer) As Boolean
        Return ModPlugin.IsBuiltInPageEnabled(Page)
    End Function

    ' ================= v7 新增能力（都需要在清单里显式声明对应权限） =================

    ''' <summary>API v7：当前实例的信息快照（需要 instance.read，只读）。没有权限会抛异常。</summary>
    Public ReadOnly Property InstanceInfo As PluginInstanceSnapshot
        Get
            Info.EnsurePermission("instance.read")
            Dim Snap As New PluginInstanceSnapshot
            Try
                Dim Inst = McInstanceSelected
                If Inst Is Nothing Then Return Snap
                Snap.Available = True
                Snap.Name = If(Inst.Name, "")
                Snap.PathVersion = If(Inst.PathVersion, "")
                Snap.PathIndie = If(Inst.PathIndie, "")
                Snap.InheritName = If(Inst.InheritName, "")
                Snap.Modable = Inst.Modable
                Snap.ReleaseTime = Inst.ReleaseTime
                Try
                    Dim Json = Inst.JsonObject
                    If Json IsNot Nothing AndAlso Json("id") IsNot Nothing Then Snap.VersionId = Json("id").ToString()
                Catch ex As Exception
                    Logger.Warn(ex, "读取实例版本 id 失败")
                End Try
            Catch ex As Exception
                Info.AddEvent("读取实例信息失败：" & ex.Message)
            End Try
            Return Snap
        End Get
    End Property

    ''' <summary>
    ''' API v7.3：列出所有 .minecraft 文件夹里已加载的游戏实例（需要 instance.read，只读）。
    ''' 只返回名字与版本信息，不含绝对路径。
    ''' </summary>
    Public Function ListInstances() As List(Of PluginInstanceEntry)
        Info.EnsurePermission("instance.read")
        Dim Result As New List(Of PluginInstanceEntry)
        Try
            Dim Selected = McInstanceSelected
            Dim SelectedPath As String = If(Selected Is Nothing, "", If(Selected.PathVersion, ""))
            For Each Folder In McFolderList.ToArray()
                Try
                    Dim VersionsDir = IO.Path.Combine(Folder.Location, "versions")
                    If Not IO.Directory.Exists(VersionsDir) Then Continue For
                    For Each VersionDir In IO.Directory.GetDirectories(VersionsDir)
                        Dim FolderName = IO.Path.GetFileName(VersionDir)
                        If FolderName.StartsWithF(".") Then Continue For
                        Try
                            Dim Inst As New McInstance(VersionDir)
                            If Inst Is Nothing Then Continue For
                            Result.Add(New PluginInstanceEntry With {
                                .Name = If(Inst.Name, FolderName),
                                .Folder = If(Folder.Name, ""),
                                .VersionId = TryGetVersionId(Inst),
                                .InheritName = If(Inst.InheritName, ""),
                                .Modable = Inst.Modable,
                                .IsSelected = SelectedPath <> "" AndAlso String.Equals(If(Inst.PathVersion, ""), SelectedPath, StringComparison.OrdinalIgnoreCase),
                                .ReleaseTime = Inst.ReleaseTime})
                        Catch ex As Exception
                            Logger.Warn(ex, "枚举实例失败：" & VersionDir)
                        End Try
                    Next
                Catch ex As Exception
                    Logger.Warn(ex, "枚举实例文件夹失败：" & If(Folder.Location, ""))
                End Try
            Next
        Catch ex As Exception
            Info.AddEvent("枚举实例失败：" & ex.Message)
        End Try
        Return Result
    End Function

    ''' <summary>
    ''' API v7.3：当前选中的实例（需要 instance.read，只读）。没有选中时返回 Nothing。
    ''' </summary>
    Public Function SelectedInstance() As PluginInstanceEntry
        Info.EnsurePermission("instance.read")
        Dim Inst = McInstanceSelected
        If Inst Is Nothing Then Return Nothing
        Dim FolderName As String = ""
        Try
            Dim VersionPath As String = If(Inst.PathVersion, "")
            For Each Folder In McFolderList
                If String.IsNullOrEmpty(Folder.Location) Then Continue For
                Dim Prefix = IO.Path.Combine(Folder.Location, "versions") & "\"
                If VersionPath.StartsWithF(Prefix, True) Then
                    FolderName = If(Folder.Name, "")
                    Exit For
                End If
            Next
        Catch ex As Exception
            Logger.Warn(ex, "匹配实例所属文件夹失败")
        End Try
        Return New PluginInstanceEntry With {
            .Name = If(Inst.Name, ""),
            .Folder = FolderName,
            .VersionId = TryGetVersionId(Inst),
            .InheritName = If(Inst.InheritName, ""),
            .Modable = Inst.Modable,
            .IsSelected = True,
            .ReleaseTime = Inst.ReleaseTime}
    End Function

    ''' <summary>
    ''' API v7.3：把当前选中的实例切换成指定名字的实例（需要 instance.select）。
    ''' 找不到、正在被修改或校验未通过时返回 False。
    ''' </summary>
    Public Function SelectInstance(InstanceName As String) As Boolean
        Info.EnsurePermission("instance.select")
        Dim Key = If(InstanceName, "").Trim()
        If Key = "" Then Return False
        Dim Target As McInstance = Nothing
        Try
            For Each Folder In McFolderList.ToArray()
                Dim VersionDir = IO.Path.Combine(Folder.Location, "versions", Key)
                If Not IO.Directory.Exists(VersionDir) Then Continue For
                Target = New McInstance(VersionDir)
                Exit For
            Next
        Catch ex As Exception
            Info.AddEvent("查找实例失败：" & ex.Message)
            Return False
        End Try
        If Target Is Nothing Then
            Info.AddEvent($"切换实例失败：找不到 {Key}")
            Return False
        End If
        Try
            If McInstanceLock.IsLocked(Target) Then
                Info.AddEvent($"切换实例失败：{Key} 正在被修改")
                Return False
            End If
            If Not Target.Check() Then
                Info.AddEvent($"切换实例失败：{Key} 校验未通过")
                Return False
            End If
        Catch ex As Exception
            Info.AddEvent("切换实例失败：" & ex.Message)
            Return False
        End Try
        Try
            Dim Ok As Boolean = False
            ModBase.RunInUiWait(Sub()
                                    McInstanceSelected = Target
                                    Ok = True
                                End Sub)
            If Ok Then
                ModMain.Hint($"插件已切换实例：{If(Target.Name, Key)}", HintType.Blue)
                Info.AddEvent($"已切换实例：{If(Target.Name, Key)}")
            End If
            Return Ok
        Catch ex As Exception
            Info.AddEvent("切换实例失败：" & ex.Message)
            Return False
        End Try
    End Function

    ''' <summary>
    ''' API v7.3：列出当前实例里的一类内容文件（需要 mods.read，只读）。
    ''' Kind 支持 mods / resourcepacks / shaderpacks。
    ''' </summary>
    Public Function ListContents(Optional Kind As String = "mods", Optional InstanceName As String = "") As List(Of PluginContentEntry)
        Info.EnsurePermission("mods.read")
        Dim Result As New List(Of PluginContentEntry)
        Dim Normalized = NormalizeContentKind(Kind, "mods")
        If Normalized = "" Then
            Info.AddEvent("读取内容列表失败：未知类型 " & If(Kind, ""))
            Return Result
        End If
        Dim Dir = ResolveContentDir(Normalized, InstanceName)
        If String.IsNullOrEmpty(Dir) Then Return Result
        Dim Suffix = ContentFileSuffix(Normalized)
        Try
            For Each FilePath In IO.Directory.GetFiles(Dir)
                Dim FileName = IO.Path.GetFileName(FilePath)
                Dim Base = FileName
                Dim Enabled As Boolean = True
                If Base.EndsWithF(".disabled", True) Then
                    Base = Base.Substring(0, Base.Length - 9)
                    Enabled = False
                ElseIf Base.EndsWithF(".old", True) Then
                    Base = Base.Substring(0, Base.Length - 4)
                    Enabled = False
                End If
                If Not Base.EndsWithF(Suffix, True) Then Continue For
                Try
                    Result.Add(New PluginContentEntry With {
                        .FileName = Base,
                        .Name = IO.Path.GetFileNameWithoutExtension(Base),
                        .Kind = Normalized,
                        .Enabled = Enabled,
                        .Size = New IO.FileInfo(FilePath).Length})
                Catch ex As Exception
                    Logger.Warn(ex, "读取内容文件失败：" & FilePath)
                End Try
            Next
        Catch ex As Exception
            Info.AddEvent("读取内容列表失败：" & ex.Message)
        End Try
        Return Result
    End Function

    ''' <summary>
    ''' API v7.3：启用或禁用当前实例里的一类内容文件（需要 mods.write）。
    ''' 禁用即把文件改名成 .disabled；已存在同名禁用副本时不覆盖，直接返回 False。
    ''' </summary>
    Public Function SetContentEnabled(FileName As String, Enabled As Boolean, Optional Kind As String = "mods", Optional InstanceName As String = "") As Boolean
        Info.EnsurePermission("mods.write")
        Dim Normalized = NormalizeContentKind(Kind, "mods")
        If Normalized = "" Then Return False
        Dim Base = IO.Path.GetFileName(If(FileName, "").Trim())
        If Base = "" Then Return False
        If Base.EndsWithF(".disabled", True) Then Base = Base.Substring(0, Base.Length - 9)
        If Base.EndsWithF(".old", True) Then Base = Base.Substring(0, Base.Length - 4)
        Dim Dir = ResolveContentDir(Normalized, InstanceName)
        If String.IsNullOrEmpty(Dir) Then Return False
        Dim Active = IO.Path.Combine(Dir, Base)
        Dim Disabled = Active & ".disabled"
        Dim Backup = Active & ".old"
        Try
            If Enabled Then
                If IO.File.Exists(Active) Then Return True
                Dim Source = If(IO.File.Exists(Disabled), Disabled, If(IO.File.Exists(Backup), Backup, ""))
                If Source = "" Then
                    Info.AddEvent($"启用失败：找不到 {Base}")
                    Return False
                End If
                IO.File.Move(Source, Active)
            Else
                If Not IO.File.Exists(Active) Then Return True
                If IO.File.Exists(Disabled) OrElse IO.File.Exists(Backup) Then
                    Info.AddEvent($"禁用失败：{Base} 已存在禁用副本，请先在启动器里处理冲突")
                    Return False
                End If
                IO.File.Move(Active, Disabled)
            End If
            Info.AddEvent($"{If(Enabled, "已启用", "已禁用")}：{Normalized}/{Base}")
            Return True
        Catch ex As Exception
            Info.AddEvent("修改内容启用状态失败：" & ex.Message)
            Return False
        End Try
    End Function

    ''' <summary>API v7.3：列出模组（mods.read）。</summary>
    Public Function ListMods(Optional InstanceName As String = "") As List(Of PluginContentEntry)
        Return ListContents("mods", InstanceName)
    End Function

    ''' <summary>API v7.3：启用或禁用模组（mods.write）。</summary>
    Public Function SetModEnabled(FileName As String, Enabled As Boolean, Optional InstanceName As String = "") As Boolean
        Return SetContentEnabled(FileName, Enabled, "mods", InstanceName)
    End Function

    ''' <summary>API v7.3：列出资源包（mods.read）。</summary>
    Public Function ListResourcePacks(Optional InstanceName As String = "") As List(Of PluginContentEntry)
        Return ListContents("resourcepacks", InstanceName)
    End Function

    ''' <summary>API v7.3：启用或禁用资源包（mods.write）。</summary>
    Public Function SetResourcePackEnabled(FileName As String, Enabled As Boolean, Optional InstanceName As String = "") As Boolean
        Return SetContentEnabled(FileName, Enabled, "resourcepacks", InstanceName)
    End Function

    ''' <summary>API v7.3：列出光影包（mods.read）。</summary>
    Public Function ListShaderPacks(Optional InstanceName As String = "") As List(Of PluginContentEntry)
        Return ListContents("shaderpacks", InstanceName)
    End Function

    ''' <summary>API v7.3：启用或禁用光影包（mods.write）。</summary>
    Public Function SetShaderPackEnabled(FileName As String, Enabled As Boolean, Optional InstanceName As String = "") As Boolean
        Return SetContentEnabled(FileName, Enabled, "shaderpacks", InstanceName)
    End Function

    Private Function TryGetVersionId(Inst As McInstance) As String
        Try
            Dim Json = Inst.JsonObject
            If Json IsNot Nothing AndAlso Json("id") IsNot Nothing Then Return Json("id").ToString()
        Catch ex As Exception
            Logger.Warn(ex, "读取实例版本 id 失败")
        End Try
        Return ""
    End Function

    Private Function NormalizeContentKind(Kind As String, DefaultKind As String) As String
        Dim Name = If(Kind, "").Trim().ToLowerInvariant()
        If Name = "" Then Name = DefaultKind
        Select Case Name
            Case "mods", "resourcepacks", "shaderpacks"
                Return Name
            Case Else
                Return ""
        End Select
    End Function

    Private Function ContentFileSuffix(Kind As String) As String
        If Kind = "mods" Then Return ".jar"
        Return ".zip"
    End Function

    Private Function ResolveInstanceRoot(InstanceName As String) As String
        Dim Key = If(InstanceName, "").Trim()
        If Key = "" Then
            Dim Inst = McInstanceSelected
            If Inst Is Nothing Then Return ""
            Return If(Inst.PathIndie, "")
        End If
        Try
            For Each Folder In McFolderList.ToArray()
                Dim VersionDir = IO.Path.Combine(Folder.Location, "versions", Key)
                If Not IO.Directory.Exists(VersionDir) Then Continue For
                Dim Inst As New McInstance(VersionDir)
                If Inst IsNot Nothing Then Return If(Inst.PathIndie, "")
            Next
        Catch ex As Exception
            Logger.Warn(ex, "查找实例目录失败：" & Key)
        End Try
        Return ""
    End Function

    Private Function ResolveContentDir(Kind As String, InstanceName As String) As String
        Dim Root = ResolveInstanceRoot(InstanceName)
        If String.IsNullOrEmpty(Root) Then
            Info.AddEvent("读取内容目录失败：没有可用的实例")
            Return ""
        End If
        Dim Dir = IO.Path.Combine(Root, Kind)
        Try
            If Not IO.Directory.Exists(Dir) Then IO.Directory.CreateDirectory(Dir)
        Catch ex As Exception
            Logger.Warn(ex, "创建内容目录失败：" & Dir)
            Return ""
        End Try
        Return Dir
    End Function
    ''' <summary>API v7：当前账号的信息快照（需要 account，只读）。没有权限会抛异常。</summary>
    Public ReadOnly Property AccountInfo As PluginAccountSnapshot
        Get
            Info.EnsurePermission("account")
            Dim Snap As New PluginAccountSnapshot
            Try
                Dim Name As String = If(McLoginName(), "")
                If String.IsNullOrWhiteSpace(Name) Then Return Snap
                Snap.Available = True
                Snap.Name = Name
                Dim TypeName As String = "None"
                Try
                    TypeName = Settings.GetSafe("LoginType").ToString()
                Catch ex As Exception
                    Logger.Warn(ex, "读取登录方式失败")
                End Try
                Snap.LoginType = TypeName
                If String.Equals(TypeName, "5", StringComparison.OrdinalIgnoreCase) Then
                    Try
                        Snap.Uuid = If(Settings.GetSafe("CacheMsV2Uuid").ToString(), "")
                    Catch ex As Exception
                        Logger.Warn(ex, "读取账号 UUID 失败")
                    End Try
                End If
            Catch ex As Exception
                Info.AddEvent("读取账号信息失败：" & ex.Message)
            End Try
            Return Snap
        End Get
    End Property

    ''' <summary>
    ''' API v7：列出当前实例的日志与崩溃报告（需要 logs.read，只读）。
    ''' 返回 values 相对实例目录，可直接交给 ReadLog。
    ''' </summary>
    Public Function ListLogs() As List(Of PluginLogFile)
        Info.EnsurePermission("logs.read")
        Dim Result As New List(Of PluginLogFile)
        Try
            Dim Inst = McInstanceSelected
            If Inst Is Nothing OrElse String.IsNullOrEmpty(Inst.PathIndie) Then Return Result
            For Each Rel In New String() {"logs", "crash-reports"}
                Dim Dir = IO.Path.Combine(Inst.PathIndie, Rel)
                If Not IO.Directory.Exists(Dir) Then Continue For
                For Each File In IO.Directory.GetFiles(Dir)
                    Dim Ext = IO.Path.GetExtension(File).ToLowerInvariant()
                    If Ext <> ".log" AndAlso Ext <> ".txt" Then Continue For
                    Dim Fi As New IO.FileInfo(File)
                    Result.Add(New PluginLogFile With {
                        .Path = Rel & "\" & Fi.Name,
                        .Name = Fi.Name,
                        .ModifiedAt = Fi.LastWriteTime,
                        .Size = Fi.Length})
                Next
            Next
            Result.Sort(Function(A, B) B.ModifiedAt.CompareTo(A.ModifiedAt))
        Catch ex As Exception
            Info.AddEvent("读取日志列表失败：" & ex.Message)
        End Try
        Return Result
    End Function

    ''' <summary>
    ''' API v7：读取某个日志的尾部若干行（需要 logs.read，只读）。
    ''' Path 请使用 ListLogs 返回的相对路径；越界或不存在都会返回空字符串。
    ''' </summary>
    Public Function ReadLog(Path As String, Optional MaxLines As Integer = 200) As String
        Info.EnsurePermission("logs.read")
        If String.IsNullOrWhiteSpace(Path) Then Return ""
        If MaxLines <= 0 Then MaxLines = 200
        If MaxLines > 2000 Then MaxLines = 2000
        Try
            Dim Inst = McInstanceSelected
            If Inst Is Nothing OrElse String.IsNullOrEmpty(Inst.PathIndie) Then Return ""
            Dim Rel = Path.Replace("/", "\").TrimStart("\"c)
            If Rel.Contains("..") Then Return ""
            Dim Root = IO.Path.GetFullPath(Inst.PathIndie)
            Dim Full = IO.Path.GetFullPath(IO.Path.Combine(Root, Rel))
            If Not Full.StartsWith(Root, StringComparison.OrdinalIgnoreCase) Then Return ""
            If Not IO.File.Exists(Full) Then Return ""
            Dim All As String
            Using Fs As New IO.FileStream(Full, IO.FileMode.Open, IO.FileAccess.Read, IO.FileShare.ReadWrite)
                Using Reader As New IO.StreamReader(Fs, Text.Encoding.UTF8)
                    All = Reader.ReadToEnd()
                End Using
            End Using
            Dim Lines = All.Replace(vbCrLf, vbLf).Split(CChar(vbLf))
            If Lines.Length <= MaxLines Then Return String.Join(vbCrLf, Lines)
            Return String.Join(vbCrLf, Lines.Skip(Lines.Length - MaxLines))
        Catch ex As Exception
            Info.AddEvent("读取日志失败：" & ex.Message)
            Return ""
        End Try
    End Function

    ''' <summary>API v7：切换内置皮肤（0=正版 / 1=Steve / 2=Alex，需要 skin）。</summary>
    Public Function SetBuiltInSkin(Kind As Integer) As Boolean
        Info.EnsurePermission("skin")
        Try
            If Kind < 0 OrElse Kind > 2 Then Return False
            Settings.Set("LaunchSkinType", Kind)
            Info.AddEvent("已切换内置皮肤：" & Kind.ToString())
            Return True
        Catch ex As Exception
            Info.AddEvent("切换皮肤失败：" & ex.Message)
            Return False
        End Try
    End Function

    ''' <summary>API v7：把一张 PNG 设为本地皮肤（需要 skin）。源文件还必须过 files 权限检查。</summary>
    Public Function SetLocalSkin(PngPath As String, Optional Slim As Boolean = False) As Boolean
        Info.EnsurePermission("skin")
        Try
            If String.IsNullOrWhiteSpace(PngPath) OrElse Not IO.File.Exists(PngPath) Then Return False
            If Not String.Equals(IO.Path.GetExtension(PngPath), ".png", StringComparison.OrdinalIgnoreCase) Then Return False
            CheckFileAccess(PngPath, False)
            Dim Target = Paths.AppDataThenName & "CustomSkin.png"
            IO.Directory.CreateDirectory(Paths.AppDataThenName)
            IO.File.Copy(PngPath, Target, True)
            Settings.Set("LaunchSkinType", 4)
            Settings.Set("LaunchSkinSlim", Slim)
            Info.AddEvent("已设置本地皮肤：" & IO.Path.GetFileName(PngPath))
            Return True
        Catch ex As Exception
            Info.AddEvent("设置本地皮肤失败：" & ex.Message)
            Return False
        End Try
    End Function

    ''' <summary>
    ''' API v7：把本地文件安装进当前实例（需要 instance.install）。
    ''' Folder 只接受 mods / resourcepacks / shaderpacks / datapacks。
    ''' </summary>
    Public Function InstallContent(LocalFile As String, Optional Folder As String = "mods") As Boolean
        Info.EnsurePermission("instance.install")
        Try
            If String.IsNullOrWhiteSpace(LocalFile) OrElse Not IO.File.Exists(LocalFile) Then Return False
            CheckFileAccess(LocalFile, False)
            Dim Name = If(Folder, "mods").Trim().ToLowerInvariant()
            If Name <> "mods" AndAlso Name <> "resourcepacks" AndAlso Name <> "shaderpacks" AndAlso Name <> "datapacks" Then Return False
            Dim Inst = McInstanceSelected
            If Inst Is Nothing OrElse String.IsNullOrEmpty(Inst.PathIndie) Then Return False
            Dim TargetDir = IO.Path.Combine(Inst.PathIndie, Name)
            IO.Directory.CreateDirectory(TargetDir)
            Dim Target = IO.Path.Combine(TargetDir, IO.Path.GetFileName(LocalFile))
            IO.File.Copy(LocalFile, Target, True)
            Info.AddEvent($"已安装到 {Name}：{IO.Path.GetFileName(LocalFile)}")
            Return True
        Catch ex As Exception
            Info.AddEvent("安装内容失败：" & ex.Message)
            Return False
        End Try
    End Function

    ''' <summary>3.11：地址是不是 http(s)，用来区分「远程整合包」与本地文件。</summary>
    Private Shared Function IsHttpSource(Text As String) As Boolean
        If String.IsNullOrWhiteSpace(Text) Then Return False
        Dim T = Text.Trim()
        Return T.StartsWithF("http://", True) OrElse T.StartsWithF("https://", True)
    End Function

    ''' <summary>3.11：把远程地址最后一段当成展示名（去掉扩展名），取不到时给个通用名字。</summary>
    Private Shared Function RemoteFileName(Source As String) As String
        Try
            Dim Name = IO.Path.GetFileName(New Uri(Source).AbsolutePath)
            If String.IsNullOrWhiteSpace(Name) Then Return "远程整合包"
            Return IO.Path.GetFileNameWithoutExtension(Name)
        Catch
            Return "远程整合包"
        End Try
    End Function

    ''' <summary>3.11：把地址归一成稳定的短标识，用作远程整合包的缓存文件名。</summary>
    Private Shared Function ShortHash(Text As String) As String
        Using Sha = System.Security.Cryptography.SHA1.Create()
            Return BitConverter.ToString(Sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Text))).Replace("-", "").Substring(0, 12)
        End Using
    End Function

    ''' <summary>
    ''' 3.11：整合包来源可以是 http(s) 地址。远程地址会先经过 net 权限与 net.hosts 白名单，
    ''' 下载到插件数据目录的 modpack-cache 里再交给识别/安装链路；本地路径原样返回。
    ''' Report 用来把下载进度回填给任务条，(进度 0–1, 说明文字)。
    ''' </summary>
    Private Function DownloadModpackSource(Source As String, Http As PluginHttpOptions, CallerName As String,
                                           Refresh As Boolean, IsCancelled As Func(Of Boolean),
                                           Report As Action(Of Double, String)) As String
        If Not IsHttpSource(Source) Then Return Source
        Info.EnsurePermission("net")
        EnsureHostAllowed(Info, Source)
        Dim CacheDir = IO.Path.Combine(DataFolder, "modpack-cache")
        IO.Directory.CreateDirectory(CacheDir)
        Dim Ext As String = ""
        Try
            Ext = IO.Path.GetExtension(New Uri(Source).AbsolutePath).ToLowerInvariant()
        Catch
        End Try
        If Ext.Length < 2 OrElse Ext.Length > 8 OrElse Ext.IndexOfAny(IO.Path.GetInvalidFileNameChars()) >= 0 Then Ext = ".zip"
        Dim Target = IO.Path.Combine(CacheDir, "pack-" & ShortHash(Source) & Ext)
        If Not Refresh AndAlso IO.File.Exists(Target) AndAlso New IO.FileInfo(Target).Length > 0 Then Return Target
        Dim Temp = Target & ".part"
        Try
            If IO.File.Exists(Temp) Then IO.File.Delete(Temp)
            If Report IsNot Nothing Then Report(0, "下载整合包")
            Dim RequestOptions As PluginHttpOptions = Nothing
            If Http IsNot Nothing AndAlso Http.Headers IsNot Nothing AndAlso Http.Headers.Count > 0 Then
                RequestOptions = New PluginHttpOptions With {.Method = "GET", .Headers = Http.Headers}
            End If
            Dim Notes As New List(Of String)
            Using Resp = OpenHttp(Source, Nothing, 30000, 30000, RequestOptions, New Uri(Source).Host, Notes)
                Dim Total = Resp.ContentLength
                Using Input = Resp.GetResponseStream()
                    Using Output = IO.File.Create(Temp)
                        Dim Buffer(65535) As Byte
                        Dim Received As Long = 0
                        Dim N = Input.Read(Buffer, 0, Buffer.Length)
                        Do While N > 0
                            If IsCancelled IsNot Nothing AndAlso IsCancelled() Then Throw New OperationCanceledException()
                            Received += N
                            If Received > MaxRemoteModpackBytes Then Throw New Exception($"{CallerName}：整合包超过 4 GiB 上限")
                            Output.Write(Buffer, 0, N)
                            If Report IsNot Nothing AndAlso Total > 0 Then Report(Math.Min(1.0, Received / Total), "下载整合包")
                            N = Input.Read(Buffer, 0, Buffer.Length)
                        Loop
                        If Received <= 0 Then Throw New Exception($"{CallerName}：下载到的整合包是空的")
                    End Using
                End Using
            End Using
            For Each Note In Notes
                Info.AddEvent(Note)
            Next
            If IO.File.Exists(Target) Then IO.File.Delete(Target)
            IO.File.Move(Temp, Target)
            Info.AddEvent($"已下载整合包：{Target}")
            Return Target
        Catch
            Try
                If IO.File.Exists(Temp) Then IO.File.Delete(Temp)
            Catch
            End Try
            Throw
        End Try
    End Function

    ''' <summary>
    ''' API v9：只读识别一个整合包文件（需要 instance.read）。
    ''' 支持 CurseForge / Modrinth / MultiMC / HMCL / MCBBS / 带启动器的包 / 普通压缩包。
    ''' 3.11 起第一个参数也可以是 http(s) 地址：会先下载到插件数据目录的缓存里再识别（另需 net 权限）。
    ''' 文件不存在或包结构认不出来时返回 Nothing（不会抛异常）。
    ''' </summary>
    Public Function InspectModpack(FilePath As String, Optional SourceHttp As PluginHttpOptions = Nothing) As PluginModpackInfo
        Info.EnsurePermission("instance.read")
        Try
            If String.IsNullOrWhiteSpace(FilePath) Then Return Nothing
            Dim Local = DownloadModpackSource(FilePath, SourceHttp, "InspectModpack", False, Nothing, Nothing)
            If Not IO.File.Exists(Local) Then Return Nothing
            CheckFileAccess(Local, False)
            Dim R = ModModpack.InspectModpack(Local)
            If R Is Nothing Then Return Nothing
            Info.AddEvent($"识别整合包：{R.Name}（{R.Format}）")
            Dim OptionalList As New List(Of PluginModpackOptionalFile)
            For Each Item In R.OptionalFiles
                OptionalList.Add(New PluginModpackOptionalFile With {.Key = Item.Key, .Name = Item.Name, .Target = Item.Target})
            Next
            Return New PluginModpackInfo With {
                .Format = R.Format,
                .Name = R.Name,
                .Version = R.Version,
                .MinecraftVersion = R.MinecraftVersion,
                .Loader = R.Loader,
                .LoaderVersion = R.LoaderVersion,
                .FileCount = R.FileCount,
                .OptionalCount = R.OptionalCount,
                .OptionalFiles = OptionalList,
                .CanInstallSilently = R.SilentInstallable
            }
        Catch ex As Exception
            Info.AddEvent("识别整合包失败：" & ex.Message)
            Return Nothing
        End Try
    End Function

    ''' <summary>
    ''' API v9：把整合包装成一个新实例（需要 modpack.install）。
    ''' 3.11 起第一个参数也可以是 http(s) 地址：先下载到插件数据目录的缓存里再安装（另需 net 权限，
    ''' 请求头用 PluginModpackOptions.Http）。
    ''' 返回任务句柄，进度与「任务管理」里的双向同步；结束时（成功 / 失败 / 取消）广播 IPclPluginModpack.OnModpackInstalled。
    ''' 需要人工选目录或填版本名的包（例如带启动器的包）会直接失败，请在「下载 → 安装整合包」里装。
    ''' </summary>
    Public Function InstallModpack(FilePath As String, Optional Options As PluginModpackOptions = Nothing) As PluginTaskHandle
        Info.EnsurePermission("modpack.install")
        If String.IsNullOrWhiteSpace(FilePath) Then Throw New ArgumentException("整合包地址或路径不能为空")
        Dim Remote = IsHttpSource(FilePath)
        If Not Remote AndAlso Not IO.File.Exists(FilePath) Then Throw New ArgumentException("整合包文件不存在：" & FilePath)
        If Not Remote Then CheckFileAccess(FilePath, False)
        Dim Opts = If(Options Is Nothing, New PluginModpackOptions(), Options)
        Dim TargetInstance = NormalizeTargetInstance(Opts.TargetInstance)
        Dim Title As String = If(TargetInstance <> "", "升级实例：" & TargetInstance,
                                 "安装整合包：" & If(Remote, RemoteFileName(FilePath), IO.Path.GetFileNameWithoutExtension(FilePath)))
        Dim Completion As New PluginTaskCompletion()
        Dim Handle = Tasks.Run(Title,
            Sub(Ctx)
                Dim Result As New PluginModpackResult With {.File = FilePath}
                ' 3.11：插件安装串行化 + 作用域计数，替换原来「全局布尔 + 结束时复原」的写法
                SyncLock ModModpack.PluginInstallGate
                    ModModpack.BeginSilentScope()
                    Try
                    Dim Local = FilePath
                    If Remote Then
                        Ctx.Report(0.02, "下载整合包")
                        Local = DownloadModpackSource(FilePath, Opts.Http, "InstallModpack", True,
                                                       Function() Ctx.Cancelled,
                                                       Sub(P, M) Ctx.Report(0.02 + 0.13 * P, M))
                        If Ctx.Cancelled Then Throw New OperationCanceledException()
                        Ctx.Report(0.15, "识别整合包")
                    Else
                        Ctx.Report(0.02, "识别整合包")
                    End If
                    Dim Inspect = ModModpack.InspectModpack(Local)
                    If Inspect Is Nothing Then Throw New Exception("认不出这个整合包的格式：" & IO.Path.GetFileName(Local))
                    Result.Format = Inspect.Format
                    If Not Inspect.SilentInstallable Then Throw New Exception("这个整合包需要手动选择安装目录，请在「下载 → 安装整合包」里装")
                    Dim Name = If(TargetInstance <> "", TargetInstance,
                                  NormalizeInstanceName(If(String.IsNullOrWhiteSpace(Opts.InstanceName), Inspect.Name, Opts.InstanceName)))
                    Result.InstanceName = Name
                    Dim Before As Dictionary(Of String, String) = Nothing
                    If TargetInstance <> "" Then
                        Ctx.Report(0.04, "记录实例现状：" & Name)
                        Before = SnapshotInstanceFiles(IO.Path.Combine(IO.Path.Combine(McFolderSelected, "versions"), Name))
                    End If
                    Ctx.ThrowIfCancelled()
                    Ctx.Report(0.05, "安装整合包：" & Name)
                    Dim Loader = ModModpack.ModpackInstall(Local, Name, Opts.Logo, Opts.OptionalFiles)
                    Do While Loader.State = LoadState.Loading OrElse Loader.State = LoadState.Waiting
                        If Ctx.Cancelled Then
                            Try
                                Loader.Cancel()
                            Catch
                            End Try
                            Ctx.ThrowIfCancelled()
                        End If
                        Ctx.Report(0.05 + 0.9 * Loader.Progress, "安装整合包：" & Name)
                        Thread.Sleep(200)
                    Loop
                    Loader.WaitForExit()
                    'State 只会在成功时是 Finished；Failed / Canceled 不能当成功上报
                    If Loader.State <> LoadState.Finished Then Throw New Exception("安装整合包失败，加载器最终状态：" & Loader.State.ToString())
                    Result.Success = True
                    If Before IsNot Nothing Then
                        Result.Conflicts = DiffInstanceFiles(IO.Path.Combine(IO.Path.Combine(McFolderSelected, "versions"), Name), Before)
                    End If
                    Ctx.Report(1, "整合包安装完成：" & Name)
                    Catch ex As Exception
                        Result.Message = ex.Message
                        If Ctx.Cancelled AndAlso String.IsNullOrEmpty(Result.Message) Then Result.Message = "已取消"
                        Throw
                    Finally
                        ModModpack.EndSilentScope()
                        EmitModpackInstalled(Result)
                        Completion.Publish(Result)
                    End Try
                End SyncLock
            End Sub)
        Completion.Bind(Handle)
        Return Handle
    End Function

    ''' <summary>
    ''' 单次插件批量下载的宿主硬上限（3.10.3）：16 GiB。插件只能用 TotalLimitBytes 往下调，
    ''' 声明得更大视为调用级配置错误，整批在联网前直接记 TooLarge。
    ''' </summary>
    Private Const HostDownloadLimitBytes As Long = 16L * 1024 * 1024 * 1024

    ''' <summary>
    ''' 3.11：从 http(s) 地址下载整合包时的硬上限（4 GiB）。插件数据目录里的缓存文件由宿主管理，
    ''' 超过上限直接失败并删掉半截文件。
    ''' </summary>
    Private Const MaxRemoteModpackBytes As Long = 4L * 1024 * 1024 * 1024

    ''' <summary>3.10.3 新下载路径里单个源的一次尝试结果（内部）。</summary>
    Private Enum PluginSourceOutcome
        Ok
        HashMismatch
        Retryable
        Deterministic
        Denied
        TooLarge
        Canceled
    End Enum

    ''' <summary>3.10.3 新下载路径里单个源的尝试结果（内部）。</summary>
    Private Class PluginSourceAttempt
        Public Outcome As PluginSourceOutcome = PluginSourceOutcome.Retryable
        Public Message As String = ""
    End Class

    ''' <summary>3.10.11：一次 DownloadFiles 调用共享的实收字节预算（并发安全）。</summary>
    Private Class PluginDownloadBudget
        Private ReadOnly _Lock As New Object()
        Private _Total As Long
        Public StopReason As String = Nothing
        ''' <summary>累加实收字节并返回累加后的总量；超过上限返回 False。</summary>
        Public Function Add(Bytes As Long, Limit As Long, ByRef Total As Long) As Boolean
            SyncLock _Lock
                _Total += Bytes
                Total = _Total
                Return _Total <= Limit
            End SyncLock
        End Function
        Public ReadOnly Property Total As Long
            Get
                SyncLock _Lock
                    Return _Total
                End SyncLock
            End Get
        End Property
    End Class

    ''' <summary>3.10.11：整批下载共享的令牌桶限速器；Rate 为 0 时 Wait 直接返回。</summary>
    Private Class PluginRateLimiter
        Private ReadOnly _Lock As New Object()
        Private ReadOnly _Rate As Long
        Private _Start As Long = -1
        Private _Bytes As Long
        Public Sub New(Rate As Long)
            _Rate = Rate
        End Sub
        Public Sub Wait(Bytes As Long, Optional IsCanceled As Func(Of Boolean) = Nothing)
            If _Rate <= 0 OrElse Bytes <= 0 Then Return
            SyncLock _Lock
                If _Start < 0 Then _Start = Environment.TickCount
                _Bytes += Bytes
            End SyncLock
            Do
                If IsCanceled IsNot Nothing AndAlso IsCanceled() Then Exit Do
                Dim TargetMs As Double
                Dim ElapsedMs As Double
                SyncLock _Lock
                    TargetMs = _Bytes * 1000.0 / _Rate
                    ElapsedMs = Environment.TickCount - _Start
                End SyncLock
                Dim Remain As Double = TargetMs - ElapsedMs
                If Remain <= 0 Then Exit Do
                System.Threading.Thread.Sleep(CInt(Math.Min(100, Math.Ceiling(Remain))))
            Loop
        End Sub
    End Class

    ''' <summary>3.10.11：把超时参数收进 1–600 秒，0 或负数按默认 15 秒处理。</summary>
    Private Function NormalizeTimeoutMs(Value As Integer) As Integer
        If Value <= 0 Then Return 15000
        Return Math.Min(600000, Math.Max(1000, Value))
    End Function

    ''' <summary>3.10.13：自定义请求头的数量与长度上限。</summary>
    Private Const MaxPluginHeaderCount As Integer = 20
    Private Const MaxPluginHeaderNameLength As Integer = 64
    Private Const MaxPluginHeaderValueLength As Integer = 1024

    ''' <summary>
    ''' 3.10.13：不允许插件设置的请求头——Range 由续传掌控，其余是报文框架字段，
    ''' 交给调用方改会让宿主的长度/连接语义失效。
    ''' </summary>
    Private Shared ReadOnly BlockedRequestHeaders As New HashSet(Of String)(
        New String() {"host", "content-length", "connection", "transfer-encoding", "range", "if-range",
         "expect", "proxy-connection", "upgrade", "te", "trailer", "keep-alive"},
        StringComparer.OrdinalIgnoreCase)

    ''' <summary>3.10.13：只接受 GET / HEAD / POST（大小写不敏感），空值按 GET。</summary>
    Private Function NormalizeHttpMethod(Method As String) As String
        Dim M = If(Method, "").Trim().ToUpperInvariant()
        If M.Length = 0 Then Return "GET"
        If M = "GET" OrElse M = "HEAD" OrElse M = "POST" Then Return M
        Throw New ArgumentException("PluginHttpOptions.Method 只支持 GET / HEAD / POST，收到：" & Method)
    End Function

    ''' <summary>
    ''' 3.10.13：校验并复制自定义请求头，不合法直接抛 ArgumentException
    ''' （批量下载里转成逐条的 Denied 结果）。返回值是大小写不敏感的新字典，
    ''' 下载过程中调用方改原表也不会影响已排队的请求。
    ''' </summary>
    Private Function NormalizePluginHeaders(Headers As Dictionary(Of String, String), CallerName As String) As Dictionary(Of String, String)
        If Headers Is Nothing OrElse Headers.Count = 0 Then Return Nothing
        If Headers.Count > MaxPluginHeaderCount Then
            Throw New ArgumentException($"{CallerName}：自定义请求头最多 {MaxPluginHeaderCount} 个，当前 {Headers.Count} 个")
        End If
        Dim Result As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
        For Each Pair In Headers
            Dim Name = If(Pair.Key, "").Trim()
            Dim Value = If(Pair.Value, "").Trim()
            If Name.Length = 0 Then Throw New ArgumentException(CallerName & "：请求头名称不能为空")
            If Name.Length > MaxPluginHeaderNameLength Then
                Throw New ArgumentException($"{CallerName}：请求头名称超过 {MaxPluginHeaderNameLength} 字符：{Name}")
            End If
            If Value.Length > MaxPluginHeaderValueLength Then
                Throw New ArgumentException($"{CallerName}：请求头 {Name} 的值超过 {MaxPluginHeaderValueLength} 字符")
            End If
            If Name.Any(Function(C) C <= " "c OrElse C >= ChrW(127) OrElse C = ":"c) Then
                Throw New ArgumentException($"{CallerName}：请求头名称含非法字符：{Name}")
            End If
            'CR/LF 能把一段值拆成额外的头（请求拆分），一律拒绝
            If Value.Contains(vbCr) OrElse Value.Contains(vbLf) Then
                Throw New ArgumentException($"{CallerName}：请求头 {Name} 的值含换行")
            End If
            If BlockedRequestHeaders.Contains(Name) Then
                Throw New ArgumentException($"{CallerName}：请求头 {Name} 由宿主管理，不能由插件指定")
            End If
            Result(Name) = Value
        Next
        Return Result
    End Function

    ''' <summary>3.10.13：合并批次级与逐文件请求头，同名时逐文件优先。</summary>
    Private Function MergePluginHeaders(BatchHeaders As Dictionary(Of String, String), ItemHeaders As Dictionary(Of String, String)) As Dictionary(Of String, String)
        If BatchHeaders Is Nothing Then Return ItemHeaders
        If ItemHeaders Is Nothing Then Return BatchHeaders
        Dim Merged As New Dictionary(Of String, String)(BatchHeaders, StringComparer.OrdinalIgnoreCase)
        For Each Pair In ItemHeaders
            Merged(Pair.Key) = Pair.Value
        Next
        Return Merged
    End Function

    ''' <summary>
    ''' 3.10.13：把自定义头写进请求。.NET Framework 的一批受限头不能走 Headers 集合，
    ''' 逐个映射到对应属性；映射失败只记一条说明，不让整次请求失败。
    ''' </summary>
    Private Sub ApplyPluginHeaders(Request As Net.HttpWebRequest, Headers As Dictionary(Of String, String), Notes As List(Of String))
        For Each Pair In Headers
            Dim Name = Pair.Key
            Dim Value = Pair.Value
            Try
                Select Case Name.ToLowerInvariant()
                    Case "accept"
                        Request.Accept = Value
                    Case "referer"
                        Request.Referer = Value
                    Case "user-agent"
                        Request.UserAgent = Value
                    Case "content-type"
                        Request.ContentType = Value
                    Case "if-modified-since"
                        Dim Parsed As Date
                        If Date.TryParse(Value, Parsed) Then Request.IfModifiedSince = Parsed
                    Case "date"
                        Dim Parsed As Date
                        If Date.TryParse(Value, Parsed) Then Request.Date = Parsed
                    Case Else
                        Request.Headers(Name) = Value
                End Select
            Catch ex As Exception
                If Notes IsNot Nothing Then Notes.Add($"忽略请求头 {Name}：{ex.GetBaseException().Message}")
            End Try
        Next
    End Sub

    ''' <summary>3.10.3 新下载路径里一个待下载文件的计划（内部）。</summary>
    Friend Class PluginDownloadPlan
        Public Result As PluginDownloadItemResult
        Public Target As String = ""
        Public Sources As New List(Of String)
        Public Sha1 As String = ""
        Public DeclaredSize As Long
        Public Notes As New List(Of String)
        Public PeakReceived As Long
        Public TotalKnown As Long
        Public TempPath As String = ""
        Public LastProgressSignature As String = ""
        Public LastProgressTick As Integer
        ''' <summary>3.10.7：本次是否启用断点续传（临时文件固定为 &lt;目标&gt;.pcldownload）。</summary>
        Public UseResume As Boolean
        ''' <summary>3.10.7：续传时临时文件里已有的字节数（已计入本次调用预算）。</summary>
        Public ResumeBytes As Long
        ''' <summary>3.10.13：本条文件要附加的请求头（批次头与逐文件头合并后）；Nothing 表示不附加。</summary>
        Public Headers As Dictionary(Of String, String) = Nothing
        ''' <summary>3.10.13：请求头只发给这个主机（主下载地址的主机）；换源到别的主机不带。</summary>
        Public HeaderHost As String = ""
        ''' <summary>API v12：本计划最近一次上报的字节数（用于整批任务进度汇总）。</summary>
        Public ProgressBytes As Long
        ''' <summary>API v12：本计划所属的下载任务记录；Nothing 表示未跟踪。</summary>
        Public OwnerRecord As PluginDownloadTaskRecord
        ''' <summary>API v12：同一批次的全部计划（共享引用，用于汇总任务进度）。</summary>
        Public BatchPlans As List(Of PluginDownloadPlan)
    End Class


    ''' <summary>
    ''' 3.10.7：一次批量下载里的逐文件取消登记（内部，线程安全）。键是解析后的目标路径。
    ''' 只登记本批次的文件；旧下载路径（未启用 Resume 且没有备用源）不建这张表。
    ''' </summary>
    Friend Class PluginDownloadBatch
        Friend Enum FileState
            NotStarted
            Running
            Finished
        End Enum

        Private ReadOnly _Lock As New Object
        Private ReadOnly _States As New Dictionary(Of String, FileState)(StringComparer.OrdinalIgnoreCase)
        Private ReadOnly _Canceled As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Private ReadOnly _Resolve As Func(Of String, String)
        Private _Abort As Action
        Private _AbortTarget As String = ""

        Friend Sub New(Resolve As Func(Of String, String))
            _Resolve = Resolve
        End Sub

        Friend Sub Register(Target As String)
            If String.IsNullOrEmpty(Target) Then Return
            SyncLock _Lock
                If Not _States.ContainsKey(Target) Then _States(Target) = FileState.NotStarted
            End SyncLock
        End Sub

        Friend Sub MarkRunning(Target As String)
            SyncLock _Lock
                If _States.ContainsKey(Target) Then _States(Target) = FileState.Running
            End SyncLock
        End Sub

        Friend Sub MarkFinished(Target As String)
            SyncLock _Lock
                If _States.ContainsKey(Target) Then _States(Target) = FileState.Finished
                If String.Equals(_AbortTarget, Target, StringComparison.OrdinalIgnoreCase) Then
                    _Abort = Nothing
                    _AbortTarget = ""
                End If
            End SyncLock
        End Sub

        Friend Function IsCanceled(Target As String) As Boolean
            SyncLock _Lock
                Return _Canceled.Contains(Target)
            End SyncLock
        End Function

        ''' <summary>登记当前 HTTP 请求的中止动作；该文件在请求建立前已被取消时立即执行。</summary>
        Friend Sub SetAbort(Target As String, Abort As Action)
            If Abort Is Nothing Then Return
            Dim Fire As Action = Nothing
            SyncLock _Lock
                If String.IsNullOrEmpty(Target) Then Return
                _AbortTarget = Target
                _Abort = Abort
                If _Canceled.Contains(Target) Then Fire = Abort
            End SyncLock
            If Fire IsNot Nothing Then
                Try
                    Fire()
                Catch
                End Try
            End If
        End Sub

        ''' <summary>登记取消请求；返回 False 表示路径不在本批次或该条已经结束。</summary>
        Friend Function RequestCancel(RelativePath As String) As Boolean
            If String.IsNullOrWhiteSpace(RelativePath) OrElse _Resolve Is Nothing Then Return False
            Dim Target As String
            Try
                Target = _Resolve(RelativePath)
            Catch
                Return False
            End Try
            If String.IsNullOrEmpty(Target) Then Return False
            Dim Fire As Action = Nothing
            SyncLock _Lock
                Dim St As FileState
                If Not _States.TryGetValue(Target, St) Then Return False
                If St = FileState.Finished Then Return False
                If Not _Canceled.Add(Target) Then Return True
                If St = FileState.Running AndAlso String.Equals(_AbortTarget, Target, StringComparison.OrdinalIgnoreCase) Then Fire = _Abort
            End SyncLock
            If Fire IsNot Nothing Then
                Try
                    Fire()
                Catch
                End Try
            End If
            Return True
        End Function
    End Class

    ''' <summary>
    ''' API v10：把一批文件下载到当前实例里（需要 net + instance.write）。
    ''' 逐条先过主机白名单与路径围栏，不合法的直接记结果、不进入下载队列；
    ''' 真正的下载交给宿主下载器（并发、断点、进度、取消都在任务栏里）。
    ''' <para>3.10.3：单次调用宿主硬上限 16 GiB，插件只能往下调；请求给了 AltUrls 且给了 SHA-1 时，
    ''' 按 Url → AltUrls 的顺序逐源尝试（每文件最多 3 次，确定性失败只换源不重试），校验通过才提交目标文件。</para>
    ''' </summary>
    Public Function DownloadFiles(Files As List(Of PluginDownloadRequest), Optional Options As PluginDownloadOptions = Nothing) As PluginTaskHandle
        Info.EnsurePermission("net")
        '3.10.14：只有真的往实例里写才要 instance.write。下载到插件数据目录（Base = DataFolder）或
        '声明过的可写路径（Base = Absolute，受 files 权限约束）时，不再强求 instance.write。
        If Files IsNot Nothing AndAlso Files.Any(Function(F) F IsNot Nothing AndAlso F.Base = PluginDownloadBase.Instance) Then
            Info.EnsurePermission("instance.write")
        End If
        If Files Is Nothing OrElse Files.Count = 0 Then Throw New ArgumentException("DownloadFiles：文件列表不能为空")
        Dim Opts = If(Options Is Nothing, New PluginDownloadOptions(), Options)
        '3.10.3：宿主硬上限收紧。声明值超过 16 GiB 是调用级配置错误——整批在联网前失败，不静默夹住；
        '声明 0（不设限）按 16 GiB 处理；其余按声明值调低。
        Dim EffectiveLimit As Long = HostDownloadLimitBytes
        Dim LimitError As String = Nothing
        If Opts.TotalLimitBytes > HostDownloadLimitBytes Then
            LimitError = $"插件声明的本次下载上限 {Opts.TotalLimitBytes} 字节超过宿主硬上限 {HostDownloadLimitBytes} 字节（16 GiB），整批未联网即终止"
            EffectiveLimit = HostDownloadLimitBytes
        ElseIf Opts.TotalLimitBytes > 0 Then
            EffectiveLimit = Opts.TotalLimitBytes
        End If
        Dim Results As New List(Of PluginDownloadItemResult)
        Dim Plans = BuildDownloadPlans(Files, Opts, EffectiveLimit, LimitError, Results)
        Dim Title As String = $"插件下载：{Plans.Count} 个文件"
        If Plans.Count = 0 Then
            Dim Rejected As Integer = Results.Where(Function(r) r.Status = "Denied" OrElse r.Status = "TooLarge").Count()
            Dim ZeroTitle As String = $"插件下载：{Rejected} 个文件未通过校验"
            Dim Record = PluginDownloadManager.RegisterPluginTask(ZeroTitle, Info.Id)
            Return RunTrackedDownloadTask(Record, ZeroTitle,
                Sub(Ctx)
                    Ctx.Report(1, "没有可以下载的文件")
                    EmitDownloadsFinished(Results)
                End Sub)
        End If
        '3.10.7：启用 Resume 时必须走顺序下载器（要掌握临时文件、Range 与逐文件取消）；否则沿用 3.10.3 的判定——
        '只有真的出现可用备用源才走逐源顺序下载，单 URL 仍然完全沿用 3.10.2 的宿主下载器。
        '3.10.13：带自定义请求头的批次必须走顺序下载器——旧的宿主下载器无法附加请求头。
        '3.10.14：目标不在实例目录里（DataFolder / Absolute）也必须走顺序下载器——宿主下载器只懂实例路径。
        Dim HasNonInstance As Boolean = Files.Any(Function(F) F IsNot Nothing AndAlso F.Base <> PluginDownloadBase.Instance)
        Dim UseSequential As Boolean = Opts.[Resume] OrElse Plans.Any(Function(p) p.Sources.Count > 1) OrElse
            Opts.ConnectTimeoutMs <> 15000 OrElse Opts.ReadTimeoutMs <> 15000 OrElse Opts.MaxBytesPerSecond > 0 OrElse Opts.MaxParallelDownloads > 1 OrElse
            (Opts.Headers IsNot Nothing AndAlso Opts.Headers.Count > 0) OrElse Plans.Any(Function(p) p.Headers IsNot Nothing) OrElse HasNonInstance
        If Not UseSequential Then
            Dim Accepted As New List(Of NetFile)
            Dim Map As New Dictionary(Of String, PluginDownloadItemResult)(StringComparer.OrdinalIgnoreCase)
            Dim ExpectMap As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
            For Each Plan In Plans
                Dim Checker As FileChecker = Nothing
                If Not String.IsNullOrWhiteSpace(Plan.Sha1) Then Checker = New FileChecker With {.Hash = Plan.Sha1}
                Plan.Result.Status = "Pending"
                Accepted.Add(New NetFile({Plan.Sources(0)}, Plan.Target, Checker, False))
                Map(Plan.Target) = Plan.Result
                If Not String.IsNullOrWhiteSpace(Plan.Sha1) Then ExpectMap(Plan.Target) = Plan.Sha1
            Next
            Dim LegacyRecord = PluginDownloadManager.RegisterPluginTask(Title, Info.Id)
            Return RunTrackedDownloadTask(LegacyRecord, Title,
                Sub(Ctx)
                    RunLegacyDownloads(Ctx, Title, Accepted, Results, Map, ExpectMap, LegacyRecord)
                End Sub)
        End If
        For Each Plan In Plans
            Plan.UseResume = Opts.[Resume]
        Next
        Dim Batch As New PluginDownloadBatch(AddressOf ResolveCancelKey)
        For Each Plan In Plans
            Batch.Register(Plan.Target)
        Next
        Dim SeqRecord = PluginDownloadManager.RegisterPluginTask(Title, Info.Id)
        For Each Plan In Plans
            Plan.OwnerRecord = SeqRecord
            Plan.BatchPlans = Plans
        Next
        Dim Handle = RunTrackedDownloadTask(SeqRecord, Title,
            Sub(Ctx)
                Dim Limiter As PluginRateLimiter = Nothing
                If Opts.MaxBytesPerSecond > 0 Then Limiter = New PluginRateLimiter(Opts.MaxBytesPerSecond)
                RunSequentialDownloads(Ctx, Title, Plans, Results, EffectiveLimit, Opts.[Resume], Batch, Opts, Limiter)
            End Sub)
        Handle.DownloadBatch = Batch
        Return Handle
    End Function

    ''' <summary>API v12：把内部任务包装成可观测的下载任务（登记 → Running → 终态）。</summary>
    Private Function RunTrackedDownloadTask(Record As PluginDownloadTaskRecord, Title As String, Work As Action(Of PluginTaskContext)) As PluginTaskHandle
        Dim Handle As PluginTaskHandle = Nothing
        Handle = Tasks.Run(Title,
            Sub(Ctx)
                PluginDownloadManager.MarkRunning(Record)
                Try
                    Work(Ctx)
                    If Ctx.Cancelled Then
                        PluginDownloadManager.MarkFinished(Record, PluginDownloadState.Canceled, "已取消")
                    Else
                        PluginDownloadManager.MarkFinished(Record, PluginDownloadState.Completed)
                    End If
                Catch ex As OperationCanceledException
                    PluginDownloadManager.MarkFinished(Record, PluginDownloadState.Canceled, "已取消")
                    Throw
                Catch ex As Exception
                    PluginDownloadManager.MarkFinished(Record, PluginDownloadState.Failed, ex.GetBaseException().Message)
                    Throw
                End Try
            End Sub)
        Record.Task = Handle
        Return Handle
    End Function

    ''' <summary>3.10.3：逐条校验并生成下载计划；不进入计划的结果已经写成 Denied / TooLarge / Skipped。</summary>
    Private Function BuildDownloadPlans(Files As List(Of PluginDownloadRequest), Opts As PluginDownloadOptions, EffectiveLimit As Long, LimitError As String, Results As List(Of PluginDownloadItemResult)) As List(Of PluginDownloadPlan)
        Dim Plans As New List(Of PluginDownloadPlan)
        Dim TotalBytes As Long = 0
        '3.10.13：批次级请求头先校验一次，不合法时整批 Denied（不会发出任何请求）
        Dim BatchHeaders As Dictionary(Of String, String) = Nothing
        Dim BatchHeaderError As String = Nothing
        Try
            BatchHeaders = NormalizePluginHeaders(Opts.Headers, "DownloadFiles")
        Catch ex As ArgumentException
            BatchHeaderError = ex.Message
        End Try
        For Each Item In Files
            If Item Is Nothing Then Continue For
            Dim R As New PluginDownloadItemResult With {.Url = If(Item.Url, ""), .RelativePath = If(Item.RelativePath, ""), .Status = "Denied"}
            Results.Add(R)
            If LimitError IsNot Nothing Then
                R.Status = "TooLarge" : R.Message = LimitError : Continue For
            End If
            If BatchHeaderError IsNot Nothing Then
                R.Message = "请求头不合法：" & BatchHeaderError : Continue For
            End If
            If String.IsNullOrWhiteSpace(Item.Url) Then
                R.Message = "下载地址为空" : Continue For
            End If
            Try
                EnsureHostAllowed(Info, Item.Url)
            Catch ex As UnauthorizedAccessException
                R.Message = "主机不在 net.hosts 白名单：" & ex.Message : Continue For
            Catch ex As Exception
                R.Message = "下载地址无效：" & ex.GetBaseException().Message : Continue For
            End Try
            Dim Target As String = Nothing
            Try
                Target = ResolveDownloadTarget(Item, "DownloadFiles")
                CheckFileAccess(Target, True)
            Catch ex As Exception
                R.Message = ex.Message : Continue For
            End Try
            '3.10.13：逐文件请求头与批次头合并（逐文件优先），不合法整条 Denied
            Dim MergedHeaders As Dictionary(Of String, String) = BatchHeaders
            Try
                MergedHeaders = MergePluginHeaders(BatchHeaders, NormalizePluginHeaders(Item.Headers, "DownloadFiles"))
            Catch ex As ArgumentException
                R.Message = "请求头不合法：" & ex.Message : Continue For
            End Try
            Dim PrimaryHost As String = ""
            Try
                PrimaryHost = New Uri(Item.Url.Trim()).Host
            Catch
            End Try
            Dim Plan As New PluginDownloadPlan With {.Result = R, .Target = Target, .Sha1 = If(Item.Sha1, "").Trim(), .DeclaredSize = Math.Max(0L, Item.Size), .Headers = MergedHeaders, .HeaderHost = PrimaryHost}
            Plan.Sources.Add(Item.Url.Trim())
            'AltUrls 只在给了 SHA-1 时生效（没有校验就无法判断换源后的内容是否同一份文件）；顺序固定为 Url 之后。
            If Item.AltUrls IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(Plan.Sha1) Then
                For Each Alt In Item.AltUrls
                    If String.IsNullOrWhiteSpace(Alt) Then Continue For
                    Dim A = Alt.Trim()
                    If Plan.Sources.Any(Function(S) String.Equals(S, A, StringComparison.OrdinalIgnoreCase)) Then Continue For
                    Try
                        EnsureHostAllowed(Info, A)
                        Plan.Sources.Add(A)
                    Catch ex As Exception
                        Plan.Notes.Add($"忽略备用源 {A}：{ex.GetBaseException().Message}")
                    End Try
                Next
            End If
            If Plan.DeclaredSize > 0 Then TotalBytes += Plan.DeclaredSize
            If Plan.DeclaredSize > EffectiveLimit OrElse TotalBytes > EffectiveLimit Then
                R.Status = "TooLarge"
                R.Message = If(EffectiveLimit = HostDownloadLimitBytes AndAlso Opts.TotalLimitBytes <= 0,
                               $"超过本次下载的宿主硬上限（{HostDownloadLimitBytes} 字节，16 GiB）",
                               $"超过本次下载的总量上限（{EffectiveLimit} 字节）")
                Continue For
            End If
            If Not Opts.Overwrite AndAlso IO.File.Exists(Target) Then
                R.Status = "Skipped" : R.Message = "目标已存在，按 Overwrite=False 跳过" : Continue For
            End If
            Plan.Result.Status = "Pending"
            Plans.Add(Plan)
        Next
        Return Plans
    End Function

    ''' <summary>3.10.2 的批量下载路径：整批交给宿主下载器（并发、断点、镜像、重试都在里面）。</summary>
    Private Sub RunLegacyDownloads(Ctx As PluginTaskContext, Title As String, Accepted As List(Of NetFile), Results As List(Of PluginDownloadItemResult), Map As Dictionary(Of String, PluginDownloadItemResult), ExpectMap As Dictionary(Of String, String), Record As PluginDownloadTaskRecord)
        Dim LoaderError As String = Nothing
        Dim Loader As New LoaderDownload(Title, Accepted) With {.Block = False}
        Dim HighWater As New Dictionary(Of String, Long)(StringComparer.OrdinalIgnoreCase)
        Dim Exhausted As Boolean = False
        Record.LegacyFiles = Accepted
        Try
            Ctx.Report(0.01, "开始下载")
            Loader.Start()
            Dim LastSig As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
            Do While Loader.State = LoadState.Loading OrElse Loader.State = LoadState.Waiting
                If Ctx.Cancelled Then
                    Try
                        Loader.Cancel()
                    Catch
                    End Try
                    Ctx.ThrowIfCancelled()
                End If
                Ctx.Report(0.01 + 0.97 * Loader.Progress, $"下载中（{Loader.Progress:P0}）")
                'API v10：逐文件进度（只在状态或字节数变化时回调，避免刷屏）
                For Each Nf In Accepted
                    Dim R0 As PluginDownloadItemResult = Nothing
                    If Nf Is Nothing OrElse Nf.LocalPath Is Nothing Then Continue For
                    If Not Map.TryGetValue(Nf.LocalPath, R0) Then Continue For
                    Dim St As String
                    Select Case Nf.State
                        Case NetState.Finished : St = "Finished"
                        Case NetState.Canceled : St = "Canceled"
                        Case NetState.WaitingToCheck, NetState.WaitingToDownload, NetState.Connecting : St = "Waiting"
                        Case Else : St = "Downloading"
                    End Select
                    Dim DoneBytes As Long = Nf.DownloadDone
                    Dim FileTotal As Long = Math.Max(0, Nf.FileSize)
                    Dim Sig As String = St & "|" & DoneBytes & "|" & FileTotal
                    If LastSig.ContainsKey(Nf.LocalPath) AndAlso LastSig(Nf.LocalPath) = Sig Then Continue For
                    LastSig(Nf.LocalPath) = Sig
                    Dim Ratio As Double = 0
                    If FileTotal > 0 Then Ratio = Math.Min(1.0, DoneBytes / FileTotal)
                    EmitDownloadProgress(New PluginDownloadFileProgress With {
                        .Url = R0.Url, .RelativePath = R0.RelativePath, .State = St,
                        .BytesReceived = DoneBytes, .TotalBytes = FileTotal, .Progress = Ratio})
                Next
                '3.10.3：宿主硬上限按实际接收字节核对（每文件取高水位，避免镜像重试把已收字节清零）。
                '旧路径只拦超过 16 GiB 的情况，声明值以下的行为与 3.10.2 保持一致。
                Dim LegacyActual As Long = 0
                For Each Nf In Accepted
                    If Nf Is Nothing OrElse Nf.LocalPath Is Nothing Then Continue For
                    Dim DoneBytes As Long = Nf.DownloadDone
                    Dim Prev As Long = 0
                    HighWater.TryGetValue(Nf.LocalPath, Prev)
                    If DoneBytes > Prev Then
                        Prev = DoneBytes
                        HighWater(Nf.LocalPath) = Prev
                    End If
                    LegacyActual += Prev
                Next
                Dim LegacyTotal As Long = 0
                Dim LegacyTotalKnown As Boolean = True
                For Each Nf In Accepted
                    If Nf Is Nothing Then Continue For
                    If Nf.FileSize > 0 Then
                        LegacyTotal += Nf.FileSize
                    Else
                        LegacyTotalKnown = False
                    End If
                Next
                PluginDownloadManager.UpdateProgress(Record, LegacyActual, If(LegacyTotalKnown AndAlso LegacyTotal > 0, LegacyTotal, -1))
                If LegacyActual > HostDownloadLimitBytes Then
                    Dim Msg As String = $"实际接收字节已超过宿主硬上限 {HostDownloadLimitBytes} 字节（16 GiB），本次调用已终止"
                    Exhausted = True
                    LoaderError = Msg
                    Try
                        Loader.Cancel()
                    Catch
                    End Try
                    For Each R In Results
                        If R.Status = "Pending" Then R.Status = "TooLarge" : R.Message = Msg
                    Next
                    Exit Do
                End If
                Thread.Sleep(200)
            Loop
            '注意：不能调用 Loader.WaitForExit()——它会用 Input=Nothing 再次 Start()，把已经完成的下载重新拉一遍。
            '这里循环退出即代表加载器已离开 Loading/Waiting（Finished/Failed/Canceled），结果按落地文件与 SHA-1 汇总。
        Catch ex As Exception
            'Loader 在任一文件失败时会抛异常（例如某个 URL 404）；此时不要把它们全判失败，
            '逐条结果仍按"文件是否真的落地 + 哈希是否符合"来定，异常只记日志。
            PluginDevLog.Warn("下载", "批量下载中断：" & ex.Message)
            LoaderError = ex.GetBaseException().Message
        End Try
        '汇总每个文件的结果：不依赖 Loader 的任务顺序（同一 URL 会被 Loader 合并），
        '统一按"目标文件是否真的落地 + SHA-1 是否符合"判定，保证逐条结果与请求一一对应。
        Dim OkCount As Integer = 0, BadCount As Integer = 0
        For Each R In Results
            If R.Status <> "Pending" Then
                If R.Status = "Ok" Then OkCount += 1 Else BadCount += 1
                Continue For
            End If
            Dim Target As String = Nothing
            Try
                Target = ResolveInstanceRelativePath(R.RelativePath, "DownloadFiles")
            Catch ex As Exception
                R.Status = "Denied" : R.Message = ex.Message : BadCount += 1 : Continue For
            End Try
            If Not IO.File.Exists(Target) Then
                R.Status = If(Ctx.Cancelled, "Canceled", "Failed")
                R.Bytes = 0
                Dim Reason As String = Nothing
                If Map.ContainsKey(Target) Then
                    Dim Nf = Accepted.FirstOrDefault(Function(n) String.Equals(n.LocalPath, Target, StringComparison.OrdinalIgnoreCase))
                    If Nf IsNot Nothing Then
                        Dim First As Exception = Nothing
                        Try
                            First = Nf.Ex.FirstOrDefault()
                        Catch
                        End Try
                        If First IsNot Nothing Then Reason = First.GetBaseException().Message
                    End If
                End If
                If ExpectMap.ContainsKey(Target) Then
                    R.Status = If(Ctx.Cancelled, "Canceled", "HashMismatch")
                    R.Message = "下载内容与请求的 SHA-1 不符（文件已被丢弃）：" & If(String.IsNullOrWhiteSpace(Reason), If(String.IsNullOrWhiteSpace(LoaderError), "", LoaderError), Reason)
                Else
                    R.Message = If(String.IsNullOrWhiteSpace(Reason), If(String.IsNullOrWhiteSpace(LoaderError), "文件没有下载完成", LoaderError), Reason)
                End If
                BadCount += 1 : Continue For
            End If
            R.Bytes = New IO.FileInfo(Target).Length
            Dim Expect As String = Nothing
            If ExpectMap.ContainsKey(Target) Then Expect = ExpectMap(Target)
            If String.IsNullOrWhiteSpace(Expect) Then
                R.Status = "Ok" : OkCount += 1
            Else
                Try
                    Dim Actual = CryptographyUtils.ComputeFileHash(Target, CryptographyUtils.HashMethod.Sha1)
                    If String.Equals(Actual, Expect, StringComparison.OrdinalIgnoreCase) Then
                        R.Status = "Ok" : OkCount += 1
                    Else
                        R.Status = "HashMismatch" : R.Message = "SHA-1 与请求不一致：实际 " & Actual : BadCount += 1
                    End If
                Catch ex As Exception
                    R.Status = "Ok" : R.Message = "哈希复核失败，按完成处理：" & ex.Message : OkCount += 1
                End Try
            End If
        Next
        Ctx.Report(1, $"下载完成：成功 {OkCount} 个，失败 {BadCount} 个")
        BroadcastDownloadResults(Results)
        Dim FinalBytes As Long = 0
        For Each R In Results
            If R IsNot Nothing AndAlso R.Bytes > 0 Then FinalBytes += R.Bytes
        Next
        PluginDownloadManager.FinalizePluginProgress(Record, FinalBytes)
        EmitDownloadsFinished(Results)
    End Sub

    ''' <summary>3.10.3：按 Url → AltUrls 的顺序逐源下载；每文件最多 3 次尝试，失败只换源。
    ''' 3.10.7：支持 Resume（稳定临时文件 + Range 续传）与逐文件取消（Batch）。</summary>
    Private Sub RunSequentialDownloads(Ctx As PluginTaskContext, Title As String, Plans As List(Of PluginDownloadPlan), Results As List(Of PluginDownloadItemResult), EffectiveLimit As Long, UseResume As Boolean, Batch As PluginDownloadBatch, Opts As PluginDownloadOptions, Limiter As PluginRateLimiter)
        Dim Budget As New PluginDownloadBudget()
        Dim Parallel As Integer = Math.Min(8, Math.Max(1, Opts.MaxParallelDownloads))
        Dim NextIndex As Integer = -1
        Dim DoneCount As Integer = 0
        Dim Sync As New Object()
        Ctx.Report(0.01, "开始下载")

        Dim Worker As Action =
            Sub()
                Do
                    Dim Index As Integer
                    SyncLock Sync
                        Index = NextIndex + 1
                        NextIndex = Index
                    End SyncLock
                    If Index >= Plans.Count OrElse Ctx.Cancelled Then Exit Do
                    Dim Plan = Plans(Index)
                    Dim ReportNow As Boolean = False
                    If Budget.StopReason IsNot Nothing Then
                        Plan.Result.Status = "TooLarge"
                        Plan.Result.Message = Budget.StopReason
                        Plan.Result.Bytes = 0
                        SyncLock Sync
                            EmitPlanProgress(Plan, "TooLarge", 0, Plan.ResumeBytes, Plan.DeclaredSize, True)
                        End SyncLock
                    ElseIf Batch IsNot Nothing AndAlso Batch.IsCanceled(Plan.Target) Then
                        Plan.Result.Status = "Canceled"
                        Plan.Result.Message = "已按请求取消该文件"
                        Plan.Result.Bytes = 0
                        SyncLock Sync
                            EmitPlanProgress(Plan, "Canceled", 0, Plan.ResumeBytes, Plan.DeclaredSize, True)
                        End SyncLock
                        Batch.MarkFinished(Plan.Target)
                    Else
                        SyncLock Sync
                            EmitPlanProgress(Plan, "Waiting", 0, Plan.ResumeBytes, Plan.DeclaredSize, True)
                        End SyncLock
                        If Batch IsNot Nothing Then Batch.MarkRunning(Plan.Target)
                        Try
                            RunOnePlan(Ctx, Plan, EffectiveLimit, Budget, UseResume, Batch, Opts, Limiter)
                        Finally
                            If Batch IsNot Nothing Then Batch.MarkFinished(Plan.Target)
                        End Try
                        SyncLock Sync
                            If Plan.Result.Status = "Ok" Then
                                EmitPlanProgress(Plan, "Finished", 1.0, Plan.Result.Bytes, Plan.Result.Bytes, True)
                            ElseIf Plan.Result.Status = "Canceled" Then
                                EmitPlanProgress(Plan, "Canceled", 0, Plan.PeakReceived, Plan.DeclaredSize, True)
                            End If
                        End SyncLock
                        ReportNow = True
                    End If
                    Dim Finished As Integer = System.Threading.Interlocked.Increment(DoneCount)
                    If ReportNow AndAlso Finished <= Plans.Count Then
                        SyncLock Sync
                            Ctx.Report(0.01 + 0.97 * Finished / Plans.Count, $"下载中（{Finished}/{Plans.Count}）")
                        End SyncLock
                    End If
                Loop
            End Sub

        If Parallel <= 1 Then
            Worker()
        Else
            Dim Workers As New List(Of System.Threading.Thread)
            For I As Integer = 1 To Parallel
                Dim Th As New System.Threading.Thread(New System.Threading.ThreadStart(Sub() Worker()))
                Th.IsBackground = True
                Th.Start()
                Workers.Add(Th)
            Next
            For Each Th In Workers
                Th.Join()
            Next
        End If

        Dim OkCount As Integer = Results.Where(Function(R) R.Status = "Ok").Count()
        Ctx.Report(1, $"下载完成：成功 {OkCount} 个，失败 {Results.Count - OkCount} 个")
        BroadcastDownloadResults(Results, Plans)
        EmitDownloadsFinished(Results)
        Dim FinalBytes As Long = 0
        For Each R In Results
            If R IsNot Nothing AndAlso R.Bytes > 0 Then FinalBytes += R.Bytes
        Next
        If Plans.Count > 0 AndAlso Plans(0).OwnerRecord IsNot Nothing Then PluginDownloadManager.FinalizePluginProgress(Plans(0).OwnerRecord, FinalBytes)
    End Sub
    ''' <summary>3.10.3：下载一个文件；尝试预算 3 次，可重试错误先换源，确定性失败（404/410/4xx/HashMismatch）永不重试同一源。
    ''' 3.10.7：Resume 时临时文件固定为 &lt;目标&gt;.pcldownload，已有字节计入预算；Batch 取消只终止本条。</summary>
    Private Sub RunOnePlan(Ctx As PluginTaskContext, Plan As PluginDownloadPlan, Limit As Long, Budget As PluginDownloadBudget, UseResume As Boolean, Batch As PluginDownloadBatch, Opts As PluginDownloadOptions, Limiter As PluginRateLimiter)
        Dim Diagnostics As New List(Of String)
        Dim RetryQueue As New Queue(Of String)
        Dim SourceIndex As Integer = 0
        Dim Attempts As Integer = 0
        Dim AllHashMismatch As Boolean = True
        Dim SawAttempt As Boolean = False
        If String.IsNullOrWhiteSpace(Plan.TempPath) Then
            Plan.TempPath = If(UseResume, Plan.Target & ".pcldownload", Plan.Target & ".pcltmp-" & Guid.NewGuid().ToString("N"))
        End If
        '3.10.7：续传临时文件里已有的字节计入本次调用预算（只计一次）；声明长度不明或已经够长时直接丢弃
        If UseResume AndAlso IO.File.Exists(Plan.TempPath) Then
            Dim Existing As Long = 0
            Try
                Existing = New IO.FileInfo(Plan.TempPath).Length
            Catch
            End Try
            If Plan.DeclaredSize <= 0 OrElse Existing >= Plan.DeclaredSize Then
                Try
                    IO.File.Delete(Plan.TempPath)
                Catch
                End Try
                Existing = 0
            End If
            If Existing > 0 Then
                Plan.ResumeBytes = Existing
                If Existing > Plan.PeakReceived Then Plan.PeakReceived = Existing
                Dim RunningTotal As Long = 0
                If Not Budget.Add(Existing, Limit, RunningTotal) Then
                    Plan.Result.Status = "TooLarge"
                    Plan.Result.Bytes = 0
                    Plan.Result.Message = $"续传临时文件已有 {Existing} 字节，加上本次调用已接收的字节后超过下载上限（{Limit} 字节），本次调用已终止"
                    Budget.StopReason = Plan.Result.Message
                    Return
                End If
            End If
        End If
        Try
            While Attempts < 3
                If Batch IsNot Nothing AndAlso Batch.IsCanceled(Plan.Target) Then
                    Plan.Result.Status = "Canceled"
                    Plan.Result.Message = "已按请求取消该文件"
                    Plan.Result.Bytes = 0
                    Return
                End If
                Dim Source As String = Nothing
                If SourceIndex < Plan.Sources.Count Then
                    Source = Plan.Sources(SourceIndex) : SourceIndex += 1
                ElseIf RetryQueue.Count > 0 Then
                    Source = RetryQueue.Dequeue()
                Else
                    Exit While
                End If
                Attempts += 1
                Ctx.ThrowIfCancelled()
                Dim Denom As Long = If(Plan.DeclaredSize > 0, Plan.DeclaredSize, Plan.TotalKnown)
                Dim Ratio As Double = 0
                If Denom > 0 Then Ratio = Math.Min(0.99, Plan.PeakReceived / Denom)
                EmitPlanProgress(Plan, "Downloading", Ratio, Plan.PeakReceived, Denom, True)
                Dim Attempt = TryDownloadSource(Plan, Source, Ctx, Limit, Budget, UseResume, Batch, Opts, Limiter)
                SawAttempt = True
                Select Case Attempt.Outcome
                    Case PluginSourceOutcome.Ok
                        Plan.Result.Status = "Ok"
                        Plan.Result.Message = ""
                        Return
                    Case PluginSourceOutcome.Denied
                        Diagnostics.Add($"源{Attempts}（{ShortenUrl(Source)}）：{Attempt.Message}")
                        Plan.Result.Status = "Denied"
                        Plan.Result.Bytes = 0
                        Plan.Result.Message = "主机被拒绝：" & String.Join("；", Diagnostics)
                        Return
                    Case PluginSourceOutcome.TooLarge
                        Diagnostics.Add($"源{Attempts}（{ShortenUrl(Source)}）：{Attempt.Message}")
                        Plan.Result.Status = "TooLarge"
                        Plan.Result.Bytes = 0
                        Plan.Result.Message = Attempt.Message & "；本次调用已终止"
                        Budget.StopReason = Plan.Result.Message
                        Return
                    Case PluginSourceOutcome.Canceled
                        '3.10.7：逐文件取消只终止本条；整批取消仍然向上抛
                        If Batch IsNot Nothing AndAlso Batch.IsCanceled(Plan.Target) Then
                            Plan.Result.Status = "Canceled"
                            Plan.Result.Message = "已按请求取消该文件"
                            Plan.Result.Bytes = 0
                            Return
                        End If
                        Throw New OperationCanceledException()
                    Case PluginSourceOutcome.HashMismatch
                        Diagnostics.Add($"源{Attempts}（{ShortenUrl(Source)}）：{Attempt.Message}")
                    Case PluginSourceOutcome.Retryable
                        AllHashMismatch = False
                        Diagnostics.Add($"源{Attempts}（{ShortenUrl(Source)}）：{Attempt.Message}")
                        If Attempts < 3 Then RetryQueue.Enqueue(Source)
                    Case Else
                        AllHashMismatch = False
                        Diagnostics.Add($"源{Attempts}（{ShortenUrl(Source)}）：{Attempt.Message}")
                End Select
            End While
        Finally
            '3.10.7：Resume 时保留半截临时文件供下次续传（校验失败/长度不符时 TryDownloadSource 已删除）
            If Not UseResume Then
                Try
                    If IO.File.Exists(Plan.TempPath) Then IO.File.Delete(Plan.TempPath)
                Catch
                End Try
            End If
        End Try
        If Plan.Result.Status = "Canceled" Then Return
        Plan.Result.Bytes = 0
        For Each Note In Plan.Notes
            Diagnostics.Add(Note)
        Next
        If SawAttempt AndAlso AllHashMismatch Then
            Plan.Result.Status = "HashMismatch"
            Plan.Result.Message = "全部下载源的内容都与请求的 SHA-1 不符（文件已丢弃）：" & String.Join("；", Diagnostics)
        Else
            Plan.Result.Status = "Failed"
            Plan.Result.Message = "全部下载源均失败：" & String.Join("；", Diagnostics)
        End If
    End Sub

    ''' <summary>3.10.3：从一个源下载到临时文件，SHA-1 校验通过后才提交到目标位置。
    ''' 3.10.7：Resume 时按已有临时文件发 Range，只接受 206 且 Content-Range 与期望一致；200/416/对不上都退回整份重下。</summary>
    Private Function TryDownloadSource(Plan As PluginDownloadPlan, Source As String, Ctx As PluginTaskContext, Limit As Long, Budget As PluginDownloadBudget, UseResume As Boolean, Batch As PluginDownloadBatch, Opts As PluginDownloadOptions, Limiter As PluginRateLimiter) As PluginSourceAttempt
        Dim Outcome As New PluginSourceAttempt
        Dim Response As Net.HttpWebResponse = Nothing
        Dim Output As IO.FileStream = Nothing
        Dim KeepTemp As Boolean = False
        Dim Target As String = Plan.Target
        Try
            IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(IO.Path.GetFullPath(Plan.TempPath)))
            Dim Existing As Long = 0
            If UseResume AndAlso IO.File.Exists(Plan.TempPath) Then
                Try
                    Existing = New IO.FileInfo(Plan.TempPath).Length
                Catch
                End Try
            End If
            If Existing > 0 AndAlso (Plan.DeclaredSize <= 0 OrElse Existing >= Plan.DeclaredSize) Then
                Try
                    IO.File.Delete(Plan.TempPath)
                Catch
                End Try
                Existing = 0
            End If
            Dim WantsRange As Boolean = UseResume AndAlso Existing > 0 AndAlso Plan.DeclaredSize > 0 AndAlso Existing < Plan.DeclaredSize
            '3.10.13：本条文件的自定义请求头（只发给 Plan.HeaderHost，换源到别的主机时由 OpenHttp 去掉）
            Dim SourceOptions As PluginHttpOptions = Nothing
            If Plan.Headers IsNot Nothing AndAlso Plan.Headers.Count > 0 Then
                SourceOptions = New PluginHttpOptions With {.Method = "GET", .Headers = Plan.Headers}
            End If
            '最多两次请求：第一次可能带 Range；200/416/Content-Range 对不上时退回不带 Range 的整份请求
            For TransportTry As Integer = 1 To 2
                Try
                    Response = OpenHttp(Source,
                        Sub(Request)
                            If WantsRange Then
                                Try
                                    Request.AddRange(Existing)
                                Catch
                                End Try
                            End If
                            If Batch IsNot Nothing Then Batch.SetAbort(Target, Sub() Request.Abort())
                        End Sub, Opts.ConnectTimeoutMs, Opts.ReadTimeoutMs, SourceOptions, Plan.HeaderHost, Plan.Notes)
                Catch ex As Net.WebException
                    Dim RequestCode As Integer = 0
                    Try
                        If ex.Response IsNot Nothing Then RequestCode = CInt(CType(ex.Response, Net.HttpWebResponse).StatusCode)
                    Catch
                    End Try
                    If RequestCode = 416 AndAlso WantsRange Then
                        Try
                            IO.File.Delete(Plan.TempPath)
                        Catch
                        End Try
                        Existing = 0
                        WantsRange = False
                        Continue For
                    End If
                    Throw
                End Try
                Dim Code As Integer = CInt(Response.StatusCode)
                If Code = 206 AndAlso WantsRange Then
                    Dim RangeStart As Long = -1
                    Dim RangeTotal As Long = -1
                    If TryParseContentRange(Response.Headers("Content-Range"), RangeStart, RangeTotal) AndAlso RangeStart = Existing AndAlso RangeTotal = Plan.DeclaredSize Then
                        Plan.TotalKnown = Math.Max(Plan.TotalKnown, RangeTotal)
                        Exit For
                    End If
                    '206 但起点/总长对不上：丢掉半截文件，同一次尝试内从头重下
                    Response.Dispose() : Response = Nothing
                    Try
                        IO.File.Delete(Plan.TempPath)
                    Catch
                    End Try
                    Existing = 0
                    WantsRange = False
                    Continue For
                End If
                If Code = 200 Then
                    '服务器忽略 Range（或本来就没发）：整份响应从头写
                    If Existing > 0 Then
                        Try
                            IO.File.Delete(Plan.TempPath)
                        Catch
                        End Try
                    End If
                    Existing = 0
                    WantsRange = False
                    If Response.ContentLength > 0 Then Plan.TotalKnown = Math.Max(Plan.TotalKnown, Response.ContentLength)
                    Exit For
                End If
                If Code <> 206 Then Throw New IO.IOException("HTTP " & Code)
                Exit For
            Next
            If Response Is Nothing Then Throw New IO.IOException("下载请求未能建立")
            If Batch IsNot Nothing AndAlso Batch.IsCanceled(Target) Then
                Outcome.Outcome = PluginSourceOutcome.Canceled
                KeepTemp = UseResume
                Return Outcome
            End If
            If Plan.DeclaredSize <= 0 AndAlso Response.ContentLength > 0 Then
                Plan.TotalKnown = Math.Max(Plan.TotalKnown, Existing + Response.ContentLength)
            End If
            Output = New IO.FileStream(Plan.TempPath, If(Existing > 0, IO.FileMode.Append, IO.FileMode.Create), IO.FileAccess.Write, IO.FileShare.None)
            Dim ThisSource As Long = Existing
            Using Input = Response.GetResponseStream()
                Dim Buffer(81919) As Byte
                While True
                    If Ctx.Cancelled Then Throw New OperationCanceledException()
                    If Batch IsNot Nothing AndAlso Batch.IsCanceled(Target) Then
                        Outcome.Outcome = PluginSourceOutcome.Canceled
                        KeepTemp = UseResume
                        Return Outcome
                    End If
                    Dim ReadSize As Integer = Buffer.Length
                    If Limiter IsNot Nothing Then ReadSize = Math.Min(ReadSize, 8192)
                    Dim Read = Input.Read(Buffer, 0, ReadSize)
                    If Read <= 0 Then Exit While
                    '按实际接收字节计量（含之后被丢弃的字节）：恰好到上限允许，多 1 字节即 TooLarge
                    ThisSource += Read
                    Dim RunningTotal As Long = 0
                    If Not Budget.Add(Read, Limit, RunningTotal) Then Throw New IO.IOException(TooLargeMarker & $"实际接收字节超过本次下载上限（{Limit} 字节），已中止")
                    If ThisSource > Plan.PeakReceived Then Plan.PeakReceived = ThisSource
                    If Limiter IsNot Nothing Then Limiter.Wait(Read, Function() Ctx.Cancelled OrElse (Batch IsNot Nothing AndAlso Batch.IsCanceled(Target)))
                    Output.Write(Buffer, 0, Read)
                    Dim Denom As Long = If(Plan.DeclaredSize > 0, Plan.DeclaredSize, Plan.TotalKnown)
                    Dim Ratio As Double = 0
                    If Denom > 0 Then Ratio = Math.Min(0.99, Plan.PeakReceived / Denom)
                    EmitPlanProgress(Plan, "Downloading", Ratio, Plan.PeakReceived, Denom)
                End While
            End Using
            Output.Dispose() : Output = Nothing
            Response.Dispose() : Response = Nothing
            Dim FinalLength As Long = New IO.FileInfo(Plan.TempPath).Length
            If Plan.DeclaredSize > 0 AndAlso FinalLength <> Plan.DeclaredSize Then
                If FinalLength < Plan.DeclaredSize Then
                    '没下完：Resume 时保留临时文件供下次续传
                    KeepTemp = UseResume
                    Outcome.Outcome = PluginSourceOutcome.Retryable
                    Outcome.Message = $"只收到 {FinalLength}/{Plan.DeclaredSize} 字节"
                    Return Outcome
                End If
                KeepTemp = False
                Outcome.Outcome = PluginSourceOutcome.Retryable
                Outcome.Message = $"实际长度 {FinalLength} 字节与声明的 {Plan.DeclaredSize} 字节不符"
                Return Outcome
            End If
            If Not String.IsNullOrWhiteSpace(Plan.Sha1) Then
                Dim ActualHash = CryptographyUtils.ComputeFileHash(Plan.TempPath, CryptographyUtils.HashMethod.Sha1)
                If Not String.Equals(ActualHash, Plan.Sha1, StringComparison.OrdinalIgnoreCase) Then
                    KeepTemp = False
                    Outcome.Outcome = PluginSourceOutcome.HashMismatch
                    Outcome.Message = "SHA-1 与请求不符（实际 " & ActualHash & "）"
                    Return Outcome
                End If
            End If
            '校验通过才提交：先删旧文件再改名，避免目标位置上出现半个文件
            If IO.File.Exists(Plan.Target) Then IO.File.Delete(Plan.Target)
            IO.File.Move(Plan.TempPath, Plan.Target)
            Plan.Result.Bytes = New IO.FileInfo(Plan.Target).Length
            Outcome.Outcome = PluginSourceOutcome.Ok
            Return Outcome
        Catch ex As OperationCanceledException
            KeepTemp = UseResume
            Outcome.Outcome = PluginSourceOutcome.Canceled
        Catch ex As UnauthorizedAccessException
            KeepTemp = False
            Outcome.Outcome = PluginSourceOutcome.Denied
            Outcome.Message = "重定向到了白名单外的主机：" & ex.GetBaseException().Message
        Catch ex As Net.WebException
            KeepTemp = UseResume
            Dim Code As Integer = 0
            Try
                If ex.Response IsNot Nothing Then Code = CInt(CType(ex.Response, Net.HttpWebResponse).StatusCode)
            Catch
            End Try
            Outcome.Message = If(Code > 0, $"HTTP {Code}", ex.GetBaseException().Message)
            If Code = 404 OrElse Code = 410 OrElse (Code >= 400 AndAlso Code < 500 AndAlso Code <> 408 AndAlso Code <> 429) Then
                Outcome.Outcome = PluginSourceOutcome.Deterministic
                KeepTemp = False
            Else
                Outcome.Outcome = PluginSourceOutcome.Retryable
            End If
        Catch ex As IO.IOException
            KeepTemp = UseResume
            If ex.Message.StartsWith(TooLargeMarker, StringComparison.Ordinal) Then
                Outcome.Outcome = PluginSourceOutcome.TooLarge
                Outcome.Message = ex.Message.Substring(TooLargeMarker.Length)
            Else
                Outcome.Outcome = PluginSourceOutcome.Retryable
                Outcome.Message = ex.GetBaseException().Message
            End If
        Catch ex As Exception
            KeepTemp = UseResume
            Outcome.Outcome = PluginSourceOutcome.Retryable
            Outcome.Message = ex.GetBaseException().Message
        Finally
            If Output IsNot Nothing Then
                Try
                    Output.Dispose()
                Catch
                End Try
            End If
            If Response IsNot Nothing Then
                Try
                    Response.Dispose()
                Catch
                End Try
            End If
            If Outcome.Outcome <> PluginSourceOutcome.Ok AndAlso Not KeepTemp Then
                Try
                    If IO.File.Exists(Plan.TempPath) Then IO.File.Delete(Plan.TempPath)
                Catch
                End Try
            End If
        End Try
        Return Outcome
    End Function

    ''' <summary>3.10.7：解析 Content-Range（bytes 起点-终点/总长）；格式不对或总长为 * 返回 False。</summary>
    Private Function TryParseContentRange(Value As String, ByRef Start As Long, ByRef Total As Long) As Boolean
        Start = -1
        Total = -1
        If String.IsNullOrWhiteSpace(Value) Then Return False
        Dim V = Value.Trim()
        If Not V.StartsWith("bytes ", StringComparison.OrdinalIgnoreCase) Then Return False
        Dim Spec = V.Substring(6).Trim()
        Dim Slash As Integer = Spec.IndexOf("/"c)
        If Slash <= 0 Then Return False
        Dim RangePart = Spec.Substring(0, Slash).Trim()
        Dim TotalPart = Spec.Substring(Slash + 1).Trim()
        If TotalPart = "*" Then Return False
        Dim Dash As Integer = RangePart.IndexOf("-"c)
        If Dash <= 0 Then Return False
        If Not Long.TryParse(RangePart.Substring(0, Dash).Trim(), Start) Then Return False
        If Not Long.TryParse(TotalPart, Total) Then Return False
        Return Start >= 0 AndAlso Total > 0
    End Function

    ''' <summary>3.10.3：进度只在状态或字节数变化时回调；下载中最多 200ms 一次，避免刷屏。</summary>
    Private Sub EmitPlanProgress(Plan As PluginDownloadPlan, State As String, Ratio As Double, Bytes As Long, Total As Long, Optional Force As Boolean = False)
        If Plan Is Nothing OrElse Plan.Result Is Nothing Then Return
        Dim Signature As String = State & "|" & Bytes & "|" & Total
        If Not Force Then
            If Signature = Plan.LastProgressSignature Then Return
            If State = "Downloading" Then
                Dim Now As Integer = Environment.TickCount
                If Now - Plan.LastProgressTick < 200 Then Return
                Plan.LastProgressTick = Now
            End If
        End If
        Plan.LastProgressSignature = Signature
        Plan.ProgressBytes = Bytes
        If Plan.BatchPlans IsNot Nothing Then PluginDownloadManager.SyncPlanRecord(Plan.BatchPlans)
        EmitDownloadProgress(New PluginDownloadFileProgress With {
            .Url = Plan.Result.Url, .RelativePath = Plan.Result.RelativePath, .State = State,
            .BytesReceived = Bytes, .TotalBytes = Total, .Progress = Ratio})
    End Sub

    ''' <summary>3.10.3：诊断信息里的短地址（主机 + 截断后的路径）。</summary>
    Private Function ShortenUrl(Url As String) As String
        If String.IsNullOrWhiteSpace(Url) Then Return "（空）"
        Try
            Dim U As New Uri(Url)
            Dim P = U.AbsolutePath
            If P.Length > 60 Then P = P.Substring(0, 57) & "..."
            Return U.Host & P
        Catch
            Return Url
        End Try
    End Function

    ''' <summary>3.10.3：收尾时把每个文件的终态再广播一次（轮询/顺序下载都可能没观察到终态）。</summary>
    Private Sub BroadcastDownloadResults(Results As List(Of PluginDownloadItemResult), Optional Plans As List(Of PluginDownloadPlan) = Nothing)
        For Each R In Results
            If R Is Nothing OrElse String.IsNullOrWhiteSpace(R.RelativePath) Then Continue For
            '没进队列的（Denied / TooLarge / Skipped）已经在逐条结果里报过，不再发进度
            If R.Status = "Denied" OrElse R.Status = "TooLarge" OrElse R.Status = "Skipped" Then Continue For
            Dim FinalState As String
            Select Case R.Status
                Case "Ok" : FinalState = "Finished"
                Case "Canceled" : FinalState = "Canceled"
                Case Else : FinalState = "Failed"
            End Select
            Dim Bytes As Long = R.Bytes, Total As Long = R.Bytes
            Dim Ratio As Double = If(FinalState = "Finished", 1.0, 0.0)
            '3.10.3：失败终态也保留字节高水位，避免 99% → 0% 回退；单 URL 旧路径不传 Plans，保持 3.10.2 行为
            If FinalState <> "Finished" AndAlso Plans IsNot Nothing Then
                Dim P = Plans.FirstOrDefault(Function(X) X IsNot Nothing AndAlso Object.ReferenceEquals(X.Result, R))
                If P IsNot Nothing AndAlso P.PeakReceived > 0 Then
                    Dim Denom As Long = If(P.DeclaredSize > 0, P.DeclaredSize, P.TotalKnown)
                    Bytes = P.PeakReceived
                    Total = If(Denom > 0, Denom, P.PeakReceived)
                    If Denom > 0 Then Ratio = Math.Min(0.99, P.PeakReceived / Denom)
                End If
            End If
            EmitDownloadProgress(New PluginDownloadFileProgress With {
                .Url = R.Url, .RelativePath = R.RelativePath, .State = FinalState,
                .BytesReceived = Bytes, .TotalBytes = Total, .Progress = Ratio})
        Next
    End Sub

    ''' <summary>把批量下载结果广播给实现了 IPclPluginDownloads 的已加载插件（API v10）。</summary>
    Private Sub EmitDownloadsFinished(Results As List(Of PluginDownloadItemResult))
        Try
            Me.LastDownloadResults = Results
        Catch
        End Try
        For Each Target In ModPlugin.Plugins.ToList()
            If Target Is Nothing OrElse Target.Instance Is Nothing Then Continue For
            Dim Hook = TryCast(Target.Instance, IPclPluginDownloads)
            If Hook Is Nothing Then Continue For
            GuardCall(Target, "批量下载回调", Sub() Hook.OnDownloadsFinished(Results))
        Next
    End Sub
    ''' <summary>API v10：把单个文件的下载进度广播给实现了 IPclPluginDownloadProgress 的已加载插件。</summary>
    Private Sub EmitDownloadProgress(Item As PluginDownloadFileProgress)
        If Item Is Nothing Then Return
        For Each Target In ModPlugin.Plugins.ToList()
            If Target Is Nothing OrElse Target.Instance Is Nothing Then Continue For
            Dim Hook = TryCast(Target.Instance, IPclPluginDownloadProgress)
            If Hook Is Nothing Then Continue For
            GuardCall(Target, "下载进度回调", Sub() Hook.OnDownloadProgress(Item))
        Next
    End Sub


    ''' <summary>把当前实例导出成 .mrpack（API v10，overrides-only，不联网匹配平台项目）。</summary>
    ''' <param name="PackName">整合包名称，写进 modrinth.index.json 的 name。</param>
    ''' <param name="PackVersion">整合包版本号，写进 versionId。</param>
    ''' <param name="RelativeTargetPath">导出文件路径，相对当前实例目录（例如 PCL\Export\我的整合包.mrpack）。</param>
    ''' <param name="Folders">要打包的实例子目录，留空则用 mods / config / defaultconfigs / resourcepacks / shaderpacks / scripts。</param>
    ''' <param name="Format">导出格式：modrinth（默认，.mrpack）、curseforge（manifest.json）、zip（纯压缩包）。</param>
    ''' <remarks>需要 modpack.export 权限；返回是否生成了文件。生成的文件只包含 overrides/，导入后与被导出的实例内容一致。</remarks>
    Public Function ExportModpack(PackName As String, PackVersion As String, RelativeTargetPath As String, Optional Folders As List(Of String) = Nothing, Optional Format As String = "modrinth") As Boolean
        Info.EnsurePermission("modpack.export")
        Dim UseFormat As ModModpackExport.ModpackExportFormat
        Select Case If(Format, "").Trim().ToLowerInvariant()
            Case "curseforge", "cf"
                UseFormat = ModModpackExport.ModpackExportFormat.CurseForge
            Case "zip", "plain", "plainzip"
                UseFormat = ModModpackExport.ModpackExportFormat.PlainZip
            Case Else
                UseFormat = ModModpackExport.ModpackExportFormat.Modrinth
        End Select
        Dim Target As String = ResolveInstanceRelativePath(RelativeTargetPath, "ExportModpack")
        ModModpackExport.ExportInstance(McInstanceSelected, PackName, PackVersion, Target, Folders, UseFormat)
        Return FileUtils.Exists(Target)
    End Function
    ''' <summary>把官方地址换成当前下载源下"优先尝试"的地址（API v10）。认不出的地址原样返回。</summary>
    Public Function ResolveDownloadUrl(Url As String) As String
        If String.IsNullOrWhiteSpace(Url) Then Return Url
        Try
            Dim Candidates As IEnumerable(Of String) = Nothing
            If Url.Contains("resources.download.minecraft.net") OrElse Url.Contains("piston-data.mojang.com") OrElse Url.Contains("piston-meta.mojang.com") Then
                Candidates = DlSourceAssetsGet(Url)
            ElseIf Url.Contains("libraries.minecraft.net") OrElse Url.Contains("maven.minecraftforge.net") OrElse Url.Contains("maven.neoforged.net") OrElse Url.Contains("maven.fabricmc.net") Then
                Candidates = DlSourceLibraryGet(Url)
            End If
            If Candidates Is Nothing Then Return Url
            Dim First = Candidates.FirstOrDefault()
            Return If(String.IsNullOrWhiteSpace(First), Url, First)
        Catch ex As Exception
            PluginDevLog.Warn("下载源", "解析下载地址失败，按原地址返回：" & ex.Message)
            Return Url
        End Try
    End Function

    ''' <summary>当前下载源是否优先官方（API v10，只读）：True 官方优先，False 镜像优先。</summary>
    Public ReadOnly Property PreferOfficialSource As Boolean
        Get
            Try
                Return DlSourcePreferMojang
            Catch
                Return False
            End Try
        End Get
    End Property
    ''' <summary>最近一次 DownloadFiles 的逐文件结果（API v10，只读视图）。</summary>
    Public Property LastDownloadResults As List(Of PluginDownloadItemResult) = Nothing

    ''' <summary>把整合包名清成合法的实例名，重名时自动加 (2)、(3)。</summary>
    Private Function NormalizeInstanceName(Raw As String) As String
        Dim Name = If(Raw, "").Trim()
        For Each C In IO.Path.GetInvalidFileNameChars()
            Name = Name.Replace(C, "_"c)
        Next
        Name = Name.Trim().TrimEnd("."c)
        If String.IsNullOrEmpty(Name) Then Name = "整合包"
        Dim Base As String = Name
        Dim Idx As Integer = 2
        Do While IO.Directory.Exists(IO.Path.Combine(McFolderSelected, "versions", Name))
            Name = Base & " (" & Idx & ")"
            Idx += 1
            If Idx > 999 Then Exit Do
        Loop
        Return Name
    End Function

    ''' <summary>
    ''' 3.11：校验 TargetInstance 指向的实例确实存在且完整，返回实例名；空串表示要新建实例。
    ''' 实例目录里必须有同名 json（Minecraft 版本文件），否则第三方启动器残留目录会被当成实例写坏。
    ''' </summary>
    Private Shared Function NormalizeTargetInstance(Raw As String) As String
        If String.IsNullOrWhiteSpace(Raw) Then Return ""
        Dim Name = Raw.Trim()
        If Name.Contains("\"c) OrElse Name.Contains("/"c) OrElse Name.IndexOfAny(IO.Path.GetInvalidFileNameChars()) >= 0 Then
            Throw New ArgumentException("实例名不合法：" & Raw)
        End If
        Dim Folder = IO.Path.Combine(IO.Path.Combine(McFolderSelected, "versions"), Name)
        If Not IO.Directory.Exists(Folder) Then Throw New ArgumentException("实例不存在：" & Name)
        If Not IO.File.Exists(IO.Path.Combine(Folder, Name & ".json")) Then
            Throw New ArgumentException($"目标目录不是完整的游戏实例（缺少 {Name}.json）：{Name}")
        End If
        Return Name
    End Function

    ''' <summary>3.11：把实例目录里的文件拍成「相对路径 → 长度|修改时间」快照，用来算覆盖冲突。</summary>
    Private Shared Function SnapshotInstanceFiles(Folder As String) As Dictionary(Of String, String)
        Dim Map As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
        If String.IsNullOrEmpty(Folder) OrElse Not IO.Directory.Exists(Folder) Then Return Map
        Dim Root = IO.Path.GetFullPath(Folder).TrimEnd("\"c) & "\"
        Try
            For Each Path In IO.Directory.EnumerateFiles(Folder, "*", IO.SearchOption.AllDirectories)
                Dim Rel = Path.Substring(Root.Length)
                Dim Info As New IO.FileInfo(Path)
                Map(Rel) = Info.Length.ToString() & "|" & Info.LastWriteTimeUtc.Ticks.ToString()
            Next
        Catch ex As Exception
            Logger.Warn($"拍实例快照失败：{ex.Message}")
        End Try
        Return Map
    End Function

    ''' <summary>3.11：对比安装前后的快照，返回被覆盖的实例内相对路径（只算装之前就存在的文件）。</summary>
    Private Shared Function DiffInstanceFiles(Folder As String, Before As Dictionary(Of String, String)) As List(Of String)
        Dim List As New List(Of String)
        If Before Is Nothing OrElse Before.Count = 0 OrElse String.IsNullOrEmpty(Folder) OrElse Not IO.Directory.Exists(Folder) Then Return List
        Dim Root = IO.Path.GetFullPath(Folder).TrimEnd("\"c) & "\"
        Try
            For Each Path In IO.Directory.EnumerateFiles(Folder, "*", IO.SearchOption.AllDirectories)
                Dim Rel = Path.Substring(Root.Length)
                Dim Old As String = Nothing
                If Not Before.TryGetValue(Rel, Old) Then Continue For
                Dim Info As New IO.FileInfo(Path)
                Dim Now = Info.Length.ToString() & "|" & Info.LastWriteTimeUtc.Ticks.ToString()
                If Now <> Old Then List.Add(Rel)
            Next
        Catch ex As Exception
            Logger.Warn($"对比实例快照失败：{ex.Message}")
        End Try
        List.Sort(StringComparer.OrdinalIgnoreCase)
        Return List
    End Function

    ''' <summary>把安装结果广播给所有实现了 IPclPluginModpack 的已加载插件。</summary>
    Private Sub EmitModpackInstalled(Result As PluginModpackResult)
        For Each Target In ModPlugin.Plugins.ToList()
            If Target Is Nothing OrElse Target.Instance Is Nothing Then Continue For
            Dim Hook = TryCast(Target.Instance, IPclPluginModpack)
            If Hook Is Nothing Then Continue For
            GuardCall(Target, "整合包安装回调", Sub() Hook.OnModpackInstalled(Result))
        Next
    End Sub

    ''' <summary>API v7：启动当前实例（需要 launch）。已经在启动或没有选中实例时返回 False。</summary>
    Public Function LaunchGame() As Boolean
        Info.EnsurePermission("launch")
        Try
            If String.IsNullOrEmpty(InstanceName) Then Return False
            Dim Ok As Boolean = False
            ModBase.RunInUiWait(Sub() Ok = McLaunchStart())
            If Ok Then Info.AddEvent("已请求启动游戏：" & InstanceName) Else Info.AddEvent("启动游戏被拒绝：" & InstanceName)
            Return Ok
        Catch ex As Exception
            Info.AddEvent("启动游戏失败：" & ex.Message)
            Return False
        End Try
    End Function

    ''' <summary>API v7：读取启动器的全局设置（需要 settings.global，只读；读不到返回空字符串）。</summary>
    Public Function GetGlobalSetting(Key As String) As String
        Info.EnsurePermission("settings.global")
        If String.IsNullOrWhiteSpace(Key) Then Return ""
        Try
            Dim Value = Settings.GetSafe(Key.Trim())
            If Value Is Nothing Then Return ""
            Return Value.ToString()
        Catch ex As Exception
            Info.AddEvent("读取全局设置失败：" & Key.Trim() & "，" & ex.Message)
            Return ""
        End Try
    End Function

    ''' <summary>在 UI 线程执行（插件自己的线程里操作界面时用）。</summary>
    Public Sub RunInUi(Action As Action)
        ModBase.RunInUi(Sub() Action.Invoke())
    End Sub

    ' ================= v4 新增能力 =================

    ''' <summary>启动器当前是否深色主题。</summary>
    Public ReadOnly Property ThemeIsDark As Boolean
        Get
            Return ModSecret.IsDarkMode
        End Get
    End Property

    ''' <summary>启动器当前主题的色相（0-360）。</summary>
    Public ReadOnly Property ThemeHue As Integer
        Get
            Return ModSecret.ColorHue
        End Get
    End Property

    ''' <summary>弹出一条更醒目的通知（默认蓝色提示）。</summary>
    Public Sub ShowNotification(Text As String, Optional Type As HintType = HintType.Blue)
        ModMain.Hint(If(Text, ""), Type, True)
    End Sub

    ''' <summary>检查是否声明了指定权限；未声明任何 permissions 时返回 False（fail-closed）。</summary>
    Public Function HasPermission(Name As String) As Boolean
        Return Info.HasPermission(Name)
    End Function

    ''' <summary>3.10.14：路径是否在选中实例目录内（按目录边界比较，避免 versions\1.20 放行 versions\1.20.1）。</summary>
    Private Function IsInsideInstanceFolder(FullPath As String) As Boolean
        Try
            Dim Raw = InstanceFolder
            If String.IsNullOrWhiteSpace(Raw) Then Return False
            Dim Root = IO.Path.GetFullPath(Raw).TrimEnd("\"c) & "\"
            Return FullPath.StartsWith(Root, StringComparison.OrdinalIgnoreCase)
        Catch
            Return False
        End Try
    End Function

    ''' <summary>检查插件能否访问指定路径：无 files 时仅允许自身 data 目录（及选中实例目录的只读/按 instance.write 写）；有 files 时按 Detail 读写清单或 instance.write 判定，越界与目录前缀一律拒绝；旧式未写 Detail 的 files 清单保持兼容。</summary>
    Private Sub CheckFileAccess(Path As String, Optional ForWrite As Boolean = False)
        If Info.HasPermission("files") Then
            If Not Info.Detail.HasDetail Then Return
            Dim FullPath = IO.Path.GetFullPath(Path)
            Dim Patterns = If(ForWrite, Info.Detail.WritePaths, Info.Detail.ReadPaths)
            Dim OwnData = IO.Path.GetFullPath(DataFolder).TrimEnd("\"c) & "\"
            If Patterns.Count = 0 Then
                'v7.4（安全审计 V2）：声明了 files 却没给这个方向的路径时，该方向一律拒绝
                If FullPath.StartsWith(OwnData, StringComparison.OrdinalIgnoreCase) Then Return
                '3.10.14：files 与 instance.write 各自表达一件事，声明了 files 不会连带失去实例写入
                If ForWrite AndAlso Info.HasPermission("instance.write") AndAlso IsInsideInstanceFolder(FullPath) Then Return
                Throw New UnauthorizedAccessException($"插件 {Info.DisplayName} 声明了 files 权限，但没有列出{If(ForWrite, "可写", "可读")}路径，此方向一律拒绝：{FullPath}")
            End If
            If FullPath.StartsWith(OwnData, StringComparison.OrdinalIgnoreCase) Then Return
            If Patterns.Any(Function(P) PathMatches(P, FullPath)) Then Return
            '3.10.14：同上——files 白名单之外，instance.write 仍然管实例目录里的写入
            If ForWrite AndAlso Info.HasPermission("instance.write") AndAlso IsInsideInstanceFolder(FullPath) Then Return
            Throw New UnauthorizedAccessException($"插件 {Info.DisplayName} 的 files 权限未包含该路径：{FullPath}（plugin.json 中 permissions.files 只允许 {String.Join("、", Patterns)}）")
        End If
        Dim Full = IO.Path.GetFullPath(Path)
        'v9.1（安全审计 V12）：没有 files 权限时，data 目录读写都行；
        '实例目录读可以、写必须另外声明 instance.write —— 之前读写共用一张允许表，
        '一个只有 ui 权限的插件也能改写 versions\<id>\<id>.json 或覆盖 mods 里的 jar。
        Dim OwnDataRoot = IO.Path.GetFullPath(DataFolder).TrimEnd("\"c) & "\"
        If Full.StartsWith(OwnDataRoot, StringComparison.OrdinalIgnoreCase) Then Return
        Dim InstanceRoot As String = Nothing
        Try
            Dim IndieRaw = InstanceFolder
            If Not String.IsNullOrWhiteSpace(IndieRaw) Then InstanceRoot = IO.Path.GetFullPath(IndieRaw)
        Catch
            '实例没选好时当作不存在
        End Try
        If InstanceRoot IsNot Nothing Then
            Dim InstancePrefix = If(InstanceRoot.EndsWith("\"c), InstanceRoot, InstanceRoot & "\")
            'v7.4（安全审计 V6）：围栏必须按目录边界比较，否则 versions\1.20 会放行 versions\1.20.1
            If Full.StartsWith(InstancePrefix, StringComparison.OrdinalIgnoreCase) Then
                If Not ForWrite Then Return
                If Info.HasPermission("instance.write") Then Return
                Throw New UnauthorizedAccessException($"插件 {Info.DisplayName} 没有 instance.write 权限，不能往实例目录写文件：{Full}（只读请用 ReadTextFile / ListContents；写入需要在 plugin.json 里声明 instance.write 或 files 的写路径）")
            End If
        End If
        Throw New UnauthorizedAccessException($"插件 {Info.DisplayName} 没有 files 权限，只能访问自己的 data 目录：" & Full)
    End Sub

    ''' <summary>读取文本文件（默认 UTF-8）。</summary>
    Public Function ReadTextFile(Path As String) As String
        CheckFileAccess(Path)
        Return IO.File.ReadAllText(Path, Encoding.UTF8)
    End Function

    ''' <summary>写入文本文件（默认 UTF-8，自动创建目录）。</summary>
    Public Sub WriteTextFile(Path As String, Text As String)
        CheckFileAccess(Path, True)
        IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(Path))
        IO.File.WriteAllText(Path, If(Text, ""), New UTF8Encoding(False))
    End Sub

    ''' <summary>
    ''' API v10：往当前实例里写文本文件（需要 instance.write）。路径相对实例目录，
    ''' 只接受相对路径；越出实例目录会被拒绝。返回是否真的写了（Overwrite=False 且文件已存在时返回 False）。
    ''' </summary>
    Public Function WriteInstanceFile(RelativePath As String, Text As String, Optional Overwrite As Boolean = True) As Boolean
        Info.EnsurePermission("instance.write")
        Dim Target = ResolveInstanceRelativePath(RelativePath, "WriteInstanceFile")
        CheckFileAccess(Target, True)
        If IO.File.Exists(Target) AndAlso Not Overwrite Then Return False
        IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(Target))
        IO.File.WriteAllText(Target, If(Text, ""), New UTF8Encoding(False))
        Return True
    End Function

    ''' <summary>
    ''' 把相对实例目录的路径解析成绝对路径，并挡掉绝对路径、盘符与 .. 越界（API v10）。
    ''' </summary>
    Private Function ResolveInstanceRelativePath(RelativePath As String, CallerName As String) As String
        Dim Rel = If(RelativePath, "").Trim()
        If Rel.Length = 0 Then Throw New ArgumentException(CallerName & "：相对路径不能为空")
        If IO.Path.IsPathRooted(Rel) OrElse Rel.StartsWith("\", StringComparison.Ordinal) OrElse Rel.StartsWith("/", StringComparison.Ordinal) Then
            Throw New ArgumentException(CallerName & " 只接受相对实例目录的路径：" & RelativePath)
        End If
        Dim Root = InstanceFolder()
        If String.IsNullOrWhiteSpace(Root) Then Throw New InvalidOperationException(CallerName & "：当前没有选中的游戏实例")
        Dim RootFull = IO.Path.GetFullPath(Root)
        Dim Prefix = If(RootFull.EndsWith("\"c), RootFull, RootFull & "\")
        Dim Target = IO.Path.GetFullPath(IO.Path.Combine(RootFull, Rel))
        If Not Target.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) Then
            Throw New UnauthorizedAccessException($"{CallerName}：路径越出了当前实例目录：{RelativePath}")
        End If
        Return Target
    End Function

    ''' <summary>
    ''' 3.10.14：按 PluginDownloadRequest.Base 解析下载目标路径。Instance 沿用实例围栏（并按 instance.write 判定），
    ''' DataFolder 限制在插件数据目录内部，Absolute 交给 CheckFileAccess 判定授权；后两者都不需要 instance.write。
    ''' </summary>
    Private Function ResolveDownloadTarget(Item As PluginDownloadRequest, CallerName As String) As String
        Select Case Item.Base
            Case PluginDownloadBase.DataFolder
                Dim Rel = If(Item.RelativePath, "").Trim()
                If Rel.Length = 0 Then Throw New ArgumentException(CallerName & "：目标路径不能为空")
                If IO.Path.IsPathRooted(Rel) OrElse Rel.StartsWith("\", StringComparison.Ordinal) OrElse Rel.StartsWith("/", StringComparison.Ordinal) Then
                    Throw New ArgumentException(CallerName & "：Base = DataFolder 只接受相对插件数据目录的路径：" & Item.RelativePath)
                End If
                Dim Root = IO.Path.GetFullPath(DataFolder)
                Dim Prefix = If(Root.EndsWith("\"c), Root, Root & "\")
                Dim Target = IO.Path.GetFullPath(IO.Path.Combine(Root, Rel))
                If Not Target.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) Then
                    Throw New UnauthorizedAccessException($"{CallerName}：路径越出了插件数据目录：{Item.RelativePath}")
                End If
                Return Target
            Case PluginDownloadBase.Absolute
                Dim Raw = If(Item.RelativePath, "").Trim()
                If Raw.Length = 0 Then Throw New ArgumentException(CallerName & "：目标路径不能为空")
                If Not IO.Path.IsPathRooted(Raw) Then
                    Throw New ArgumentException(CallerName & "：Base = Absolute 只接受绝对路径：" & Item.RelativePath)
                End If
                Return IO.Path.GetFullPath(Raw)
            Case Else
                Return ResolveInstanceRelativePath(Item.RelativePath, CallerName)
        End Select
    End Function

    ''' <summary>
    ''' 3.10.14：CancelFile 的键解析。实例相对路径按实例解析；绝对路径直接规范化；
    ''' 解析不了就原样返回，让批次按字符串比较，找不到就当作不在本批次里。
    ''' </summary>
    Private Function ResolveCancelKey(RelativePath As String) As String
        Try
            Return ResolveInstanceRelativePath(RelativePath, "CancelFile")
        Catch
        End Try
        Try
            If IO.Path.IsPathRooted(RelativePath) Then Return IO.Path.GetFullPath(RelativePath)
        Catch
        End Try
        Return If(RelativePath, "")
    End Function

    Public Function FileExists(Path As String) As Boolean
        CheckFileAccess(Path)
        Return IO.File.Exists(Path)
    End Function

    ''' <summary>
    ''' 按允许列表逐跳校验重定向（v7.4，安全审计 V4）。最多 5 跳，每一跳都重新校验主机。
    ''' 3.10.13：可带自定义请求头与请求方法；请求头只在 HeaderHost 上发送，跨主机跳转时自动去掉。
    ''' </summary>
    Private Function OpenHttp(Url As String, Optional OnRequest As Action(Of Net.HttpWebRequest) = Nothing, Optional TimeoutMs As Integer = 15000, Optional ReadTimeoutMs As Integer = 15000, Optional RequestOptions As PluginHttpOptions = Nothing, Optional HeaderHost As String = Nothing, Optional Notes As List(Of String) = Nothing) As Net.HttpWebResponse
        Dim FinalUrl As String = Nothing
        Return OpenHttpWithFinalUrl(Url, FinalUrl, OnRequest, TimeoutMs, ReadTimeoutMs, RequestOptions, HeaderHost, Notes)
    End Function

    Private Function OpenHttpWithFinalUrl(Url As String, ByRef FinalUrl As String, Optional OnRequest As Action(Of Net.HttpWebRequest) = Nothing, Optional TimeoutMs As Integer = 15000, Optional ReadTimeoutMs As Integer = 15000, Optional RequestOptions As PluginHttpOptions = Nothing, Optional HeaderHost As String = Nothing, Optional Notes As List(Of String) = Nothing) As Net.HttpWebResponse
        Dim Current = Url
        FinalUrl = Current
        Dim Method As String = "GET"
        Dim Body As Byte() = Nothing
        Dim BodyType As String = Nothing
        If RequestOptions IsNot Nothing Then
            Method = NormalizeHttpMethod(RequestOptions.Method)
            If Method = "POST" Then
                Body = Encoding.UTF8.GetBytes(If(RequestOptions.Body, ""))
                BodyType = If(String.IsNullOrWhiteSpace(RequestOptions.ContentType), "application/x-www-form-urlencoded; charset=utf-8", RequestOptions.ContentType.Trim())
                '3.10.13：插件在请求头里显式给了 Content-Type 时以它为准
                If RequestOptions.Headers IsNot Nothing Then
                    For Each Pair In RequestOptions.Headers
                        If String.Equals(Pair.Key, "Content-Type", StringComparison.OrdinalIgnoreCase) AndAlso Not String.IsNullOrWhiteSpace(Pair.Value) Then BodyType = Pair.Value.Trim()
                    Next
                End If
            End If
        End If
        Dim HostToTrust As String = If(String.IsNullOrEmpty(HeaderHost), New Uri(Url).Host, HeaderHost)
        For Hop As Integer = 1 To 5
            EnsureHostAllowed(Info, Current)
            Dim Request = CType(Net.WebRequest.Create(Current), Net.HttpWebRequest)
            Request.AllowAutoRedirect = False
            Request.Timeout = NormalizeTimeoutMs(TimeoutMs)
            Request.ReadWriteTimeout = NormalizeTimeoutMs(ReadTimeoutMs)
            Request.UserAgent = "PCLHarness-Plugin/" & ApiVersionUi
            Request.Method = Method
            If RequestOptions IsNot Nothing AndAlso RequestOptions.Headers IsNot Nothing Then
                Dim HopHost As String = New Uri(Current).Host
                If String.Equals(HopHost, HostToTrust, StringComparison.OrdinalIgnoreCase) Then
                    ApplyPluginHeaders(Request, RequestOptions.Headers, Notes)
                ElseIf Notes IsNot Nothing Then
                    Notes.Add($"自定义请求头未发送到 {HopHost}：与 {HostToTrust} 不是同一主机")
                End If
            End If
            If OnRequest IsNot Nothing Then
                Try
                    OnRequest(Request)
                Catch
                End Try
            End If
            If Body IsNot Nothing Then
                Request.ContentType = BodyType
                Request.ContentLength = Body.Length
                Using ReqStream = Request.GetRequestStream()
                    ReqStream.Write(Body, 0, Body.Length)
                End Using
            End If
            Dim Response = CType(Request.GetResponse(), Net.HttpWebResponse)
            Dim Code = CInt(Response.StatusCode)
            If Code = 301 OrElse Code = 302 OrElse Code = 303 OrElse Code = 307 OrElse Code = 308 Then
                Dim Location = Response.Headers("Location")
                Response.Dispose()
                If String.IsNullOrWhiteSpace(Location) Then Throw New IO.IOException("重定向响应缺少 Location：" & Current)
                Current = New Uri(New Uri(Current), Location).AbsoluteUri
                FinalUrl = Current
                '303 一律改用 GET；301/302 收到 POST 也按浏览器习惯降级为 GET，请求体不重发
                If Code = 303 OrElse ((Code = 301 OrElse Code = 302) AndAlso Method = "POST") Then
                    Method = "GET" : Body = Nothing : BodyType = Nothing
                End If
                Continue For
            End If
            Return Response
        Next
        Throw New IO.IOException("重定向次数过多（超过 5 次）：" & Url)
    End Function

    ''' <summary>发起一个 GET 请求并返回文本（需要 net 权限，最多读取 8 MiB）。</summary>
    Public Function HttpGetString(Url As String) As String
        Return HttpGetString(Url, Nothing)
    End Function

    ''' <summary>
    ''' 发起一次 HTTP 请求并返回文本（需要 net 权限，最多读取 8 MiB）。
    ''' 3.10.13：可带自定义请求头、改为 HEAD 或 POST（POST 用 Options.Body，Content-Type 默认表单）。
    ''' 请求头只发给 Url 所在的主机，重定向到别的主机时不会带过去。
    ''' </summary>
    Public Function HttpGetString(Url As String, Options As PluginHttpOptions) As String
        If Not Info.HasPermission("net") Then Throw New UnauthorizedAccessException("插件 " & Info.DisplayName & " 没有 net 权限")
        '3.10.13：先校验请求头，不合法的调用直接失败，不发出半个请求
        Dim RequestOptions As PluginHttpOptions = Nothing
        If Options IsNot Nothing Then
            RequestOptions = New PluginHttpOptions With {
                .Method = NormalizeHttpMethod(Options.Method),
                .Headers = NormalizePluginHeaders(Options.Headers, "HttpGetString"),
                .Body = Options.Body,
                .ContentType = Options.ContentType
            }
        End If
        Dim Notes As New List(Of String)
        Try
            Using Response = OpenHttp(Url, Nothing, 15000, 15000, RequestOptions, Nothing, Notes)
                'API v12：先按字节读取（上限 8 MiB）再解码。.NET Framework 的 StreamReader 在流结束时不会刷新解码器，
                '末尾不完整的 UTF-8 多字节序列会被整段吞掉（返回的文本少字），因此与 HttpRequest 的 Text 一样走 Encoding.GetString。
                Return DecodePluginHttpText(ReadPluginHttpBody(Response.GetResponseStream(), True))
            End Using
        Finally
            For Each Note In Notes
                Info.AddEvent(Note)
            Next
        End Try
    End Function

    ''' <summary>API v12：发送 HTTP 请求并返回完整响应（状态码、响应头、最终 URL、响应体）。</summary>
    ''' <remarks>需要 net 权限；沿用主机白名单（permissions.net.hosts）与重定向规则；响应体上限 8 MiB。</remarks>
    Public Function HttpRequest(Url As String) As PluginHttpResponse
        Return HttpRequest(Url, Nothing)
    End Function

    ''' <summary>API v12：发送 HTTP 请求并返回完整响应；Options 沿用 PluginHttpOptions（Method / Headers / Body / ContentType）。</summary>
    Public Function HttpRequest(Url As String, Options As PluginHttpOptions) As PluginHttpResponse
        If Not Info.HasPermission("net") Then Throw New UnauthorizedAccessException("插件 " & Info.DisplayName & " 没有 net 权限")
        If String.IsNullOrWhiteSpace(Url) Then Throw New ArgumentException("无效的网址：" & Url, NameOf(Url))
        Dim Opt = If(Options, New PluginHttpOptions())
        Dim RequestOptions As New PluginHttpOptions With {
            .Method = NormalizeHttpMethod(Opt.Method),
            .Headers = NormalizePluginHeaders(Opt.Headers, "HttpRequest"),
            .Body = Opt.Body,
            .ContentType = Opt.ContentType
        }
        Dim Notes As New List(Of String)
        Dim FinalUrl As String = Url
        Try
            Try
                Using Response = OpenHttpWithFinalUrl(Url, FinalUrl, Nothing, 15000, 15000, RequestOptions, Nothing, Notes)
                    Dim Result As New PluginHttpResponse With {
                        .StatusCode = CInt(Response.StatusCode),
                        .StatusDescription = If(Response.StatusDescription, ""),
                        .ResponseUrl = FinalUrl
                    }
                    CopyPluginHttpHeaders(Response.Headers, Result.Headers)
                    Result.Body = ReadPluginHttpBody(Response.GetResponseStream(), True)
                    Result.Text = DecodePluginHttpBody(Result.Body, Result.Headers)
                    Return Result
                End Using
            Catch ex As Net.WebException
                Dim Response = TryCast(ex.Response, Net.HttpWebResponse)
                If Response Is Nothing Then Throw
                Using Response
                    Dim Status As Integer = CInt(Response.StatusCode)
                    If Status < 400 Then Throw
                    Dim Result As New PluginHttpResponse With {
                        .StatusCode = Status,
                        .StatusDescription = If(Response.StatusDescription, ""),
                        .ResponseUrl = FinalUrl
                    }
                    CopyPluginHttpHeaders(Response.Headers, Result.Headers)
                    Result.Body = ReadPluginHttpBody(Response.GetResponseStream(), False)
                    Result.Text = DecodePluginHttpBody(Result.Body, Result.Headers)
                    Return Result
                End Using
            End Try
        Finally
            For Each Note As String In Notes
                Info.AddEvent(Note)
            Next
        End Try
    End Function

    ''' <summary>把 WebHeaderCollection 复制为不区分大小写的字典（同名多值已由 .NET 合并）。</summary>
    Private Shared Sub CopyPluginHttpHeaders(Source As Net.WebHeaderCollection, Target As Dictionary(Of String, String))
        If Source Is Nothing OrElse Target Is Nothing Then Return
        For Each Key As String In Source.AllKeys
            If Key Is Nothing Then Continue For
            Target(Key) = If(Source(Key), "")
        Next
    End Sub

    ''' <summary>读取响应体字节。ThrowOnExceed=True 时超过 8 MiB 抛 IOException（2xx/3xx）；False 时截断到 8 MiB（4xx/5xx）。</summary>
    Private Shared Function ReadPluginHttpBody(Stream As IO.Stream, ThrowOnExceed As Boolean) As Byte()
        Const Limit As Long = 8L * 1024 * 1024
        If Stream Is Nothing Then Return New Byte() {}
        Dim Buffer(8191) As Byte
        Using Reader As New IO.MemoryStream()
            Dim Read As Integer = Stream.Read(Buffer, 0, Buffer.Length)
            While Read > 0
                If Reader.Length + Read > Limit Then
                    If ThrowOnExceed Then Throw New IO.IOException("响应超过 8 MB 上限，已中止")
                    Read = CInt(Limit - Reader.Length)
                    If Read > 0 Then Reader.Write(Buffer, 0, Read)
                    Exit While
                End If
                Reader.Write(Buffer, 0, Read)
                Read = Stream.Read(Buffer, 0, Buffer.Length)
            End While
            Return Reader.ToArray()
        End Using
    End Function

    ''' <summary>把文本响应体解码为字符串：按 BOM 识别 UTF-8 / UTF-16 / UTF-32（UTF-8 时去掉 BOM），缺省 UTF-8。</summary>
    Private Shared Function DecodePluginHttpText(Body As Byte()) As String
        If Body Is Nothing OrElse Body.Length = 0 Then Return ""
        Dim Codec As System.Text.Encoding = Encoding.UTF8
        Dim Offset As Integer = 0
        If Body.Length >= 4 AndAlso Body(0) = &HFF AndAlso Body(1) = &HFE AndAlso Body(2) = 0 AndAlso Body(3) = 0 Then
            Codec = New System.Text.UTF32Encoding(False, False)
            Offset = 4
        ElseIf Body.Length >= 4 AndAlso Body(0) = 0 AndAlso Body(1) = 0 AndAlso Body(2) = &HFE AndAlso Body(3) = &HFF Then
            Codec = New System.Text.UTF32Encoding(True, False)
            Offset = 4
        ElseIf Body.Length >= 3 AndAlso Body(0) = &HEF AndAlso Body(1) = &HBB AndAlso Body(2) = &HBF Then
            Offset = 3
        ElseIf Body.Length >= 2 AndAlso Body(0) = &HFF AndAlso Body(1) = &HFE Then
            Codec = Encoding.Unicode
            Offset = 2
        ElseIf Body.Length >= 2 AndAlso Body(0) = &HFE AndAlso Body(1) = &HFF Then
            Codec = Encoding.BigEndianUnicode
            Offset = 2
        End If
        Return Codec.GetString(Body, Offset, Body.Length - Offset)
    End Function
    ''' <summary>按 Content-Type 的 charset 解码响应体；缺省或非法时回退 UTF-8。</summary>
    Private Shared Function DecodePluginHttpBody(Body As Byte(), Headers As Dictionary(Of String, String)) As String
        If Body Is Nothing OrElse Body.Length = 0 Then Return ""
        Dim ContentType As String = Nothing
        Dim Charset As String = Nothing
        If Headers IsNot Nothing Then Headers.TryGetValue("Content-Type", ContentType)
        If Not String.IsNullOrEmpty(ContentType) Then
            For Each Part As String In ContentType.Split(";"c)
                Dim Trimmed As String = Part.Trim()
                If Trimmed.StartsWith("charset=", StringComparison.OrdinalIgnoreCase) Then
                    Charset = Trimmed.Substring(8).Trim().Trim(""""c)
                End If
            Next
        End If
        Try
            Dim Codec As System.Text.Encoding = If(String.IsNullOrEmpty(Charset), System.Text.Encoding.UTF8, System.Text.Encoding.GetEncoding(Charset))
            Return Codec.GetString(Body)
        Catch
            Return System.Text.Encoding.UTF8.GetString(Body)
        End Try
    End Function

    ''' <summary>下载到本地文件（需要 net + files 权限），成功返回 True。</summary>
    ''' <summary>HttpDownload 的结果分类（v7.5，安全审计 3.8 R9）；调用方可以区分未授权、主机被拒、超限和一般失败。</summary>
    Public Enum PluginDownloadResult
        Ok = 0
        ''' <summary>没有 net 权限。</summary>
        NotPermitted = 1
        ''' <summary>目标主机不在白名单里（或重定向跳到了白名单外）。</summary>
        HostDenied = 2
        ''' <summary>目标路径没有 files 写权限。</summary>
        PathDenied = 3
        ''' <summary>超过 512 MB 上限。</summary>
        TooLarge = 4
        ''' <summary>其他失败（网络、磁盘等）。</summary>
        Failed = 5
    End Enum

    ''' <summary>「超限」的识别前缀（v7.5）；放在异常消息里，调用方无需解析中文文案。</summary>
    Private Const TooLargeMarker As String = "[TOO_LARGE] "

    ''' <summary>下载到本地文件（需要 net + files 权限），成功返回 True。失败会删除半截文件。</summary>
    Public Function HttpDownload(Url As String, LocalPath As String) As Boolean
        Return HttpDownloadResult(Url, LocalPath) = PluginDownloadResult.Ok
    End Function

    ''' <summary>3.10.13：带自定义请求头的单文件下载（只有 GET）。</summary>
    Public Function HttpDownload(Url As String, LocalPath As String, Options As PluginHttpOptions) As Boolean
        Return HttpDownloadResult(Url, LocalPath, Options) = PluginDownloadResult.Ok
    End Function

    ''' <summary>下载并返回结果分类（需要 net + files 权限）；失败会删除半截文件（v7.5，安全审计 3.8 R9）。</summary>
    Public Function HttpDownloadResult(Url As String, LocalPath As String) As PluginDownloadResult
        Return HttpDownloadResult(Url, LocalPath, Nothing)
    End Function

    ''' <summary>
    ''' 下载并返回结果分类（需要 net + files 权限）；失败会删除半截文件（v7.5，安全审计 3.8 R9）。
    ''' 3.10.13：可带自定义请求头；方法与路径校验失败会返回 Failed，不会留下半截文件。
    ''' </summary>
    Public Function HttpDownloadResult(Url As String, LocalPath As String, Options As PluginHttpOptions) As PluginDownloadResult
        'v7.5（安全审计 3.8 R9）：按「授权 → 主机 → 路径」分段判定，异常类型就能区分原因，不必猜消息
        If Not Info.HasPermission("net") Then Return PluginDownloadResult.NotPermitted
        '3.10.13：单文件下载只接受 GET——HEAD 会写出空文件，POST 与「下载到本地」的语义不符
        Dim RequestOptions As PluginHttpOptions = Nothing
        If Options IsNot Nothing Then
            Try
                If NormalizeHttpMethod(Options.Method) <> "GET" Then
                    Info.AddEvent("HttpDownload 被拒绝（方法）：只支持 GET，收到 " & Options.Method)
                    Return PluginDownloadResult.Failed
                End If
                RequestOptions = New PluginHttpOptions With {.Method = "GET", .Headers = NormalizePluginHeaders(Options.Headers, "HttpDownload")}
            Catch ex As ArgumentException
                Info.AddEvent("HttpDownload 被拒绝（请求头）：" & ex.Message)
                Return PluginDownloadResult.Failed
            End Try
        End If
        Try
            EnsureHostAllowed(Info, Url)
        Catch ex As UnauthorizedAccessException
            Info.AddEvent("HttpDownload 被拒绝（主机）：" & ex.Message)
            Return PluginDownloadResult.HostDenied
        End Try
        Try
            CheckFileAccess(LocalPath, True)
        Catch ex As UnauthorizedAccessException
            Info.AddEvent("HttpDownload 被拒绝（路径）：" & ex.Message)
            Return PluginDownloadResult.PathDenied
        End Try
        Try
            IO.Directory.CreateDirectory(IO.Path.GetDirectoryName(IO.Path.GetFullPath(LocalPath)))
            Using Response = OpenHttp(Url, Nothing, 15000, 15000, RequestOptions)
                Using Input = Response.GetResponseStream()
                    Using Output As New IO.FileStream(LocalPath, IO.FileMode.Create, IO.FileAccess.Write, IO.FileShare.None)
                        Dim Buffer(81919) As Byte
                        Dim Total As Long = 0
                        While True
                            Dim Read = Input.Read(Buffer, 0, Buffer.Length)
                            If Read <= 0 Then Exit While
                            Output.Write(Buffer, 0, Read)
                            Total += Read
                            If Total > 512L * 1024 * 1024 Then Throw New IO.IOException(TooLargeMarker & "下载超过 512 MB 上限，已中止")
                        End While
                    End Using
                End Using
            End Using
            Return PluginDownloadResult.Ok
        Catch ex As Exception
            Info.AddEvent("HttpDownload 失败：" & ex.GetBaseException().Message)
            'v7.5（安全审计 3.8 R9）：失败时清掉半截文件，避免留下一个看起来「下载完成」的残缺文件
            Try
                If IO.File.Exists(LocalPath) Then IO.File.Delete(LocalPath)
            Catch DeleteEx As Exception
                Info.AddEvent("清理未完成的下载失败：" & DeleteEx.GetBaseException().Message)
            End Try
            Dim Raw = ex.GetBaseException()
            If TypeOf Raw Is IO.IOException AndAlso Raw.Message.StartsWith(TooLargeMarker, StringComparison.Ordinal) Then Return PluginDownloadResult.TooLarge
            If TypeOf Raw Is UnauthorizedAccessException Then Return PluginDownloadResult.NotPermitted
            Return PluginDownloadResult.Failed
        End Try
    End Function

    Public Sub AppendJvmArgs(Text As String)
        If Not Info.HasPermission("args") Then Throw New UnauthorizedAccessException("插件 " & Info.DisplayName & " 没有 args 权限")
        If String.IsNullOrWhiteSpace(Text) Then Return
        ExtraJvmArgs.Add(Text.Trim())
        Info.AddEvent("追加 JVM 参数：" & Text.Trim())
    End Sub

    ''' <summary>追加游戏参数（例如 "--demo"）；需要 args 权限。</summary>
    Public Sub AppendGameArgs(Text As String)
        If Not Info.HasPermission("args") Then Throw New UnauthorizedAccessException("插件 " & Info.DisplayName & " 没有 args 权限")
        If String.IsNullOrWhiteSpace(Text) Then Return
        ExtraGameArgs.Add(Text.Trim())
        Info.AddEvent("追加游戏参数：" & Text.Trim())
    End Sub

    ''' <summary>插件追加的 JVM 参数（启动器在构建参数时会读取，按加载顺序拼接）。</summary>
    Public ReadOnly ExtraJvmArgs As New List(Of String)

    ''' <summary>插件追加的游戏参数。</summary>
    Public ReadOnly ExtraGameArgs As New List(Of String)

    ''' <summary>延迟若干毫秒后在 UI 线程执行。</summary>
    Public Sub RunLater(Milliseconds As Integer, Action As Action)
        If Milliseconds < 0 Then Milliseconds = 0
        Dim T As New System.Threading.Thread(
            Sub()
                System.Threading.Thread.Sleep(Milliseconds)
                RunInUi(Action)
            End Sub) With {.IsBackground = True}
        T.Start()
    End Sub


    ' ================= v5 新增能力 =================

    ''' <summary>API v5：事件总线，例如 Host.Events.On("页面切换", Sub(Name) Host.LogInfo("进入 " & Name) End Sub)。</summary>
    Public ReadOnly Events As New PluginEventBus()

    ''' <summary>API v12：下载任务表（插件下载批次 + 启动器内建下载）。</summary>
    Public ReadOnly Downloads As New PluginDownloadManager()

    ''' <summary>API v5：读取强类型设置（自动做类型转换，失败时用默认值）。</summary>
    Public Function GetSetting(Of T)(Key As String, DefaultValue As T) As T
        Try
            Dim Raw = ModPlugin.GetSetting(Info, Key, DefaultValue)
            If Raw Is Nothing Then Return DefaultValue
            If TypeOf Raw Is T Then Return CType(Raw, T)
            Return CType(Convert.ChangeType(Raw, GetType(T), Globalization.CultureInfo.InvariantCulture), T)
        Catch
            Return DefaultValue
        End Try
    End Function

    ''' <summary>API v5：写入强类型设置（值会自动保存到 plugins.settings.json）。</summary>
    Public Sub SetSetting(Of T)(Key As String, Value As T)
        ModPlugin.SetSetting(Info, Key, Value)
    End Sub

    ''' <summary>API v5：调试日志（只写启动器日志，不打扰用户）。</summary>
    Public Sub LogDebug(Text As String)
        Logger.Info($"[插件 {Info.DisplayName}][调试] {Text}")
    End Sub

    ''' <summary>API v5：普通日志。</summary>
    Public Sub LogInfo(Text As String)
        Logger.Info($"[插件 {Info.DisplayName}] {Text}")
    End Sub

    ''' <summary>API v5：警告日志（同时记到插件事件）。</summary>
    Public Sub LogWarn(Text As String)
        Logger.Info($"[插件 {Info.DisplayName}][警告] {Text}")
        Info.AddEvent("警告：" & Text)
    End Sub

    ''' <summary>API v5：错误日志（同时记到插件事件）。</summary>
    Public Sub LogError(Text As String)
        Logger.Error(New Exception(Text), $"插件 {Info.DisplayName} 报错", LogBehavior.None)
        Info.AddEvent("错误：" & Text)
    End Sub

    ''' <summary>API v5：弹出带按钮的对话框，返回点下的按钮文字（阻塞到用户点击）。</summary>
    Public Function Ask(Text As String, Optional Title As String = "插件提示", Optional Button1 As String = "确定", Optional Button2 As String = "取消") As String
        Dim Result As Integer = 1
        RunInUi(Sub()
                    Result = ModMain.MyMsgBox(If(Text, ""), Title, Button1, If(Button2, ""))
                End Sub)
        If Result = 2 AndAlso Not String.IsNullOrEmpty(Button2) Then Return Button2
        Return Button1
    End Function
End Class
