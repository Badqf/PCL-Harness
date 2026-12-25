# PCL Harness 插件开发指南（API v13）

> 适用版本：PCL Harness 3.13.6 之后版本（插件 API v13，含 v10.5 续传与逐文件取消、v10.6 签名 v2 与依赖作用域、v10.7 下载超时/限速/并发、v11 任务完成回调 / 可选文件 / 装进已有实例 / 远程整合包 / Quilt、v12 HTTP 响应层 / 下载任务表与进度事件 / 事件时间与顺序、v13 实例快照与详情 / 游玩会话闭环 / 结构化页面切换；上游 2.14.0.0 合并后的自编版）
> 插件根目录：`PCLHarness\Plugins\`，每个插件一个子文件夹。

---

## 1. 最小可运行插件

### 目录结构

```
PCLHarness\Plugins\hello\
├─ plugin.json      清单
└─ Hello.dll        编译产物（.NET Framework 4.8 类库）
```

### plugin.json

```json
{
  "id": "hello",
  "name": "你好插件",
  "version": "1.0.0",
  "author": "你",
  "description": "最小示例：加载时弹一条提示。",
  "entry": "",
  "dll": "Hello.dll"
}
```

| 字段 | 说明 |
| --- | --- |
| `id` | 唯一标识，建议小写英文/短横线；依赖别人时写这个 |
| `name` | 显示名（插件页、日志、提示里都用它） |
| `version` | 版本号，纯展示 |
| `author` / `description` | 插件页显示 |
| `entry` | 实现 `IPclPlugin` 的类型全名；留空则自动搜索 |
| `dll` | DLL 文件名，相对插件文件夹 |
| `permissions` | 可选。字符串数组只认 `net` `files` `args` 三种；v5 也可写成对象（`net.hosts` / `files.read` / `files.write`），见「API v5」一节 |
| `deps` | 可选，依赖的插件 id 数组（加载顺序会被自动排好） |

### 代码（VB.NET）

```vb
Imports System
Imports PCL

Public Class Main
    Implements IPclPlugin

    Public Sub OnLoad(Host As PluginHost) Implements IPclPlugin.OnLoad
        Host.Log("Hello 已加载，数据目录：" & Host.DataFolder)
        Host.Hint("你好，PCL Harness！", HintType.Green)
    End Sub

    Public Sub OnUnload() Implements IPclPlugin.OnUnload
        ' 清理资源（一般留空即可）
    End Sub
End Class
```

编译后把 DLL 放进 `Plugins\hello\`，打开「插件」页点「重新扫描」，或直接改一下 `plugin.json` 的时间戳触发热重载。

> **首次调试两步**：① 新插件默认是**停用**的——`plugins.json` 里没有它的记录就不会加载（改动前日志里连痕迹都没有）；到「插件」页找到它点启用即可，会自动热重载，不用重启。② 插件页顶部会显示「共 N 个，已启用 M 个」，M 为 0 就说明还没启用。

### 编译与编码

- 源码请存成 **UTF-8（建议带 BOM）**：`vbc` 默认按系统 ANSI 解码，中文会整片变成乱码。SDK 的 `build.ps1` 已加 `/codepage:65001`；自己拼 vbc 命令行务必也加上。
- `vbCrLf` / `vbLf` / `vbTab` 定义在 `Microsoft.VisualBasic` 程序集里，`vbc` 默认不引用它（报 `BC30451: 未声明名称`）。两种解法：给 vbc 加 `/r:Microsoft.VisualBasic.dll`（SDK 脚本已加），或改用 `Environment.NewLine`。

---

## 2. 权限模型

`plugin.json` 的 `permissions` 决定插件能做什么。**没写 `permissions`（或写成空数组）= 没有任何权限**（v7.4 起；`minApiVersion` 为 5、6 的老插件同样如此）：界面扩展（`ui`）、事件订阅（`events`）也不会生效，调用受保护的接口会抛 `UnauthorizedAccessException`。

下面这张表是宿主**实际校验**的全部权限名（大小写不敏感）：

| 权限 | 风险 | 允许的 API |
| --- | --- | --- |
| `ui` | 低 | 添加页面、标题栏入口、设置项与卡片（`IPclPluginUi` / `IPclPluginUi2`） |
| `events` | 低 | 订阅事件总线与 `IPclPluginEvents` 回调；不声明时宿主不会调用你的事件方法 |
| `files` | 低 | 按 `files.read` / `files.write` 白名单读写文件；不声明时只能读写 `Host.DataFolder` 与只读当前实例目录。3.10.14 起 `DownloadFiles` 的 `Base = Absolute` 也走这张可写列表 |
| `net` | 低 | `Host.HttpGetString` / `Host.HttpDownload` / `Host.HttpDownloadResult` / `Host.HttpRequest`；可用 `net.hosts` 收缩到域名白名单；3.10.13 起前三种调用都能带自定义请求头与 GET / HEAD / POST，3.13.0 起 `Host.HttpRequest` 也能并返回完整响应 |
| `args` | 中 | `Host.AppendJvmArgs` / `Host.AppendGameArgs` |
| `plugins` | 中 | `Host.Plugins`：查看、安装、启用、禁用、卸载其他插件 |
| `net.dynamic` | 中 | 运行时申请 `net.hosts` 之外的主机（弹窗询问，可撤销） |
| `skin` | 中 | `Host.SetBuiltInSkin` / `Host.SetLocalSkin` |
| `instance.install` | 中 | `Host.InstallContent`：往 mods / resourcepacks / shaderpacks / datapacks 写入 |
| `instance.select` | 中 | `Host.SelectInstance`：切换当前实例 |
| `mods.read` | 低 | `Host.ListContents` / `ListMods` / `ListResourcePacks` / `ListShaderPacks` |
| `mods.write` | 中 | `Host.SetContentEnabled` / `SetModEnabled` / `SetResourcePackEnabled` / `SetShaderPackEnabled` |
| `instance.read` | 低 | `Host.InstanceInfo` / `ListInstances` / `SelectedInstance` / `InspectModpack` / `Host.Instances`（v13） |
| `instance.write` | 中 | `Host.WriteInstanceFile`；以及往当前实例目录写文件（v9.1 起必需）。3.10.14 起只有 `DownloadFiles` 里 `Base = Instance` 的文件才需要它 |
| `logs.read` | 低 | `Host.ListLogs` / `Host.ReadLog` |
| `launch` | 中 | `Host.LaunchGame` |
| `account` | 中 | `Host.AccountInfo` |
| `settings.global` | 中 | `Host.GetGlobalSetting`（只读） |
| `modpack.install` | 中 | `Host.InstallModpack` |
| `modpack.export` | 中 | `Host.ExportModpack` |
| `process` | **高** | 启动外部进程（每次启动都会弹出高风险确认） |

> - 子域写法：`files` 可写成对象 `{"read": [...], "write": [...]}`，`net` 可写成 `{"hosts": [...]}`；空列表表示「该方向一律拒绝」，键名拼错同样得到空列表（失败而不是放行）。
> - 没列在上面的名字（例如 `file` 单数、`models`、`mods`、`models.read`）**不会被识别**：写了既不报错，也不产生任何权限，等同于没写。
> - 事件订阅、内嵌卡片、状态栏组件需要的是 `ui` / `events` 权限本身，不存在单独的「界面权限」。

插件页「已发现的插件」会直接显示 `权限：…` 与 `依赖：…`，方便排查。

---

## 3. 接口一览

| 接口 | 作用 |
| --- | --- |
| `IPclPlugin` | **必须**。`OnLoad(Host)` / `OnUnload()` |
| `IPclPluginUi` | 自定义页面、标题栏入口、设置项 |
| `IPclPluginEvents` | 启动器就绪、页面切换、游戏启动前/后 |
| `IPclPluginLifecycle` | 游戏退出、切换版本、主题切换（v4） |
| `IPclPluginLink` | 联机建房/加入/断开（v4） |
| `IPclPluginDownload` | 下载开始/结束（v4） |
| `IPclPluginClosing` | 拦截启动器关闭（v4，返回 True 取消关闭） |
| `IPclPluginUi2` | 主页卡片、设置页卡片、状态栏组件（v4） |
| `IPclPluginInstanceMenu` | 实例右键菜单项（v6.2） |
| `IPclPluginModpack` | 整合包安装结束事件（v9） |
| `IPclPluginDownloads` | `DownloadFiles` 结束后的批量结果事件（v10） |
| `IPclPluginDownloadProgress` | 逐文件下载进度（v10.1） |
| `IPclPluginServerSync` | 开服前 15 秒 / 开服后 5 秒的同步钩子（v10.1） |

> `IPclPluginDownload`（单数）是 v4 的「下载开始/结束」旧钩子；`IPclPluginDownloads`（复数）是 v10 批量下载的完成事件，两者不是一回事。

所有可选接口的方法都必须实现，**不关心的方法留空体**即可。

### 事件示例

```vb
Public Class Main
    Implements IPclPlugin, IPclPluginLifecycle, IPclPluginDownload

    Public Sub OnLoad(Host As PluginHost) Implements IPclPlugin.OnLoad
        Me.Host = Host
    End Sub
    Public Sub OnUnload() Implements IPclPlugin.OnUnload
    End Sub

    Public Sub OnGameExited(Info As PluginLaunchInfo, ExitCode As Integer) _
        Implements IPclPluginLifecycle.OnGameExited
        Host.Log($"游戏退出，退出码 {ExitCode}")
    End Sub

    Public Sub OnInstanceChanged(InstanceName As String) _
        Implements IPclPluginLifecycle.OnInstanceChanged
        Host.ShowNotification("已切换到 " & InstanceName)
    End Sub

    Public Sub OnThemeChanged(IsDark As Boolean) _
        Implements IPclPluginLifecycle.OnThemeChanged
        Host.Log("主题切换为 " & If(IsDark, "深色", "浅色"))
    End Sub

    Public Sub OnDownloadStarted(Target As String) _
        Implements IPclPluginDownload.OnDownloadStarted
        Host.Log("开始下载：" & Target)
    End Sub

    Public Sub OnDownloadFinished(Target As String, Success As Boolean) _
        Implements IPclPluginDownload.OnDownloadFinished
        Host.Log($"下载结束：{Target}，成功={Success}")
    End Sub

    Private Host As PluginHost
End Class
```

---

## 4. 宿主 API（PluginHost）

### 基础

| 成员 | 说明 |
| --- | --- |
| `Info` | 本插件信息（id / name / 权限 / 事件记录） |
| `DataFolder` | 插件私有目录 `Plugins\<id>\data`，自动创建 |
| `Log(Text)` | 写启动器日志（`Log*.txt` 里带 `[插件 名字]` 前缀） |
| `Hint(Text, HintType)` | 左下角提示 |
| `ShowNotification(Text, HintType)` | 更醒目的通知 |
| `Message(Title, Text)` | 模态对话框 |
| `OpenUrl(Url)` / `OpenFolder()` | 打开网页（返回 `Boolean`）/ 插件目录 |
| `InstanceName` / `InstanceFolder` / `PlayerName` | 当前版本与玩家 |
| `Navigate(Page)` | 跳主页面（1 = 启动） |
| `RunInUi(Action)` | 切到 UI 线程 |
| `RunLater(ms, Action)` | 延迟后回 UI 线程执行 |

### 打开网页

```vb
' 用系统默认浏览器打开；只需要 http / https，不需要额外权限
If Not Host.OpenUrl("https://github.com/Badqf/PCL-Harness") Then
    Host.Hint("这个地址不是网页链接，已拒绝", HintType.Red)
End If
```

几条约定：

- 只接受 `http://` 与 `https://`。`minecraft://` 这类系统协议一律拒绝并返回 `False`，避免插件借协议处理器做别的事；
- 走的是启动器自己的打开逻辑：浏览器打不开时会把网址复制到剪贴板，并弹一个提示，插件不用自己兜底；
- 返回值只表示「地址被接受并发起了打开」，不代表浏览器一定起来了。

### 文件与网络

```vb
Host.WriteTextFile(Host.DataFolder & "\counter.txt", "42")
Dim Text = Host.ReadTextFile(path)          ' 需要 files 权限（data 目录除外）
Host.HttpGetString(url)                     ' 需要 net 权限
Host.HttpDownload(url, localPath)           ' 需要 net + files，失败只返回 False
Host.HttpDownloadResult(url, localPath)     ' 同上，但返回 PluginDownloadResult 分类
Host.HttpGetString(url, opts)               ' 3.10.13：可带自定义请求头，方法可选 HEAD / POST
Host.HttpDownload(url, localPath, opts)     ' 3.10.13：可带自定义请求头（只有 GET）
Host.HttpDownloadResult(url, localPath, opts)
Dim Resp = Host.HttpRequest(url)            ' 3.13.0（v12）：返回完整响应（状态码 / 响应头 / 最终 URL / 正文）
Dim Resp2 = Host.HttpRequest(url, opts)     ' 同样支持 PluginHttpOptions（Method / Headers / Body / ContentType）
```

### 参数注入

```vb
Host.AppendJvmArgs("-Xmx6G")     ' 需要 args 权限
Host.AppendGameArgs("--demo")
```

参数会在构建启动命令时按插件加载顺序拼接。

### 主题感知

```vb
If Host.ThemeIsDark Then ...     ' 深色主题
Dim Hue = Host.ThemeHue          ' 0-360
```

---

## 5. 内嵌 UI（v4）

### 5.1 主页卡片 / 设置页卡片

```vb
Imports System.Collections.Generic
Imports System.Windows.Controls
Imports PCL

Partial Public Class Main
    Implements IPclPlugin, IPclPluginUi2

    Public Function GetHomeCards() As IEnumerable(Of PluginCardInfo) _
        Implements IPclPluginUi2.GetHomeCards
        Return {New PluginCardInfo With {
            .Id = "hello-card",
            .Title = "我的卡片",
            .Description = "这段文字由插件提供。",
            .Factory = Function() BuildCard()
        }}
    End Function

    Public Function GetSettingsCards() As IEnumerable(Of PluginCardInfo) _
        Implements IPclPluginUi2.GetSettingsCards
        Return Nothing      ' 不注册设置页卡片
    End Function

    Public Function GetStatusWidgets() As IEnumerable(Of PluginStatusWidget) _
        Implements IPclPluginUi2.GetStatusWidgets
        Return {New PluginStatusWidget With {
            .Id = "hello-status",
            .TextProvider = Function() "Hello · " & Host.InstanceName,
            .OnClick = Sub() Host.Hint("点到了状态栏")
        }}
    End Function

    Private Function BuildCard() As Object
        Dim Panel As New StackPanel
        Panel.Children.Add(New TextBlock With {.Text = "插件直接构建的 WPF 控件", .FontSize = 13})
        Dim Btn As New MyButton With {.Text = "点我", .Height = 30, .Margin = New Thickness(0, 8, 0, 0)}
        AddHandler Btn.Click, Sub() Host.ShowNotification("按钮被点击")
        Panel.Children.Add(Btn)
        Return Panel
    End Function
End Class
```

> 卡片控件会被启动器**缓存并复用**，不要在里面写每次重新创建才正确的逻辑；需要刷新时自己在控件里放按钮。
> 颜色请用 `Res("ColorBrush1")` / `Res("ColorBrushGray2")` 等主题资源，或直接 `{DynamicResource}`，不要硬编码黑白色。

### 5.2 自定义页面

```vb
Public Function GetPages() As IEnumerable(Of PluginPageInfo) Implements IPclPluginUi.GetPages
    Return {New PluginPageInfo With {
        .Id = "hello-page",
        .Title = "Hello",
        .Icon = Nothing,
        .Factory = Function() New PageHello()
    }}
End Function
```

页面类继承 `MyPageRight`（与其他 PCL 页面一致）。

### 5.3 设置项

```vb
Public Function GetSettings() As IEnumerable(Of PluginSetting) Implements IPclPluginUi.GetSettings
    Return {New PluginSetting With {
        .Key = "greeting",
        .Title = "问候语",
        .Description = "加载时显示的文本",
        .SettingType = PluginSettingType.Text,
        .DefaultValue = "你好"
    }}
End Function
```

读取与保存：

```vb
Dim Greeting = ModPlugin.GetSetting(Host.Info, "greeting", "你好").ToString()
ModPlugin.SetSetting(Host.Info, "greeting", "新值")
```

支持 `Boolean` / `Text` / `Number` / `Choice`（`Options` 配合 `Choice`）。

---

## 5.5 隔离加载与下载结果（v7.5）

**每个插件拿到独立程序集**

v7.5 起宿主用 `Assembly.Load(IO.File.ReadAllBytes(dllPath))` 加载插件，而不是按路径 `LoadFrom`。两个插件各自带同名 `Plugin.dll`（同版本、无强名）也不会再命中同一份程序集，静态字段、单例、`data` 目录写入都不会串台。

插件之间的依赖用 `AppDomain.AssemblyResolve` 兜底：宿主按简单名到各插件目录找同名 DLL，同样以字节流加载。**注意**：

- 依赖不要跨插件复用同一份 DLL——即使加载成功了，两边也是各自的副本，静态状态不共享。
- 需要共享状态时请用文件或事件总线（`Host.Events`），不要指望静态字段。

**下载会告诉你失败原因**

```vb
Dim R = Host.HttpDownloadResult(url, localPath)
Select Case R
    Case PluginDownloadResult.Ok
    Case PluginDownloadResult.NotPermitted   ' 清单里没有 net 权限
    Case PluginDownloadResult.HostDenied     ' 主机不在白名单
    Case PluginDownloadResult.PathDenied     ' 目标路径不在 files.write 里
    Case PluginDownloadResult.TooLarge       ' 超过 512 MB
    Case Else                                ' 网络错误等，见事件记录
End Select
```

`Host.HttpDownload(url, localPath)` 保留为布尔包装（等价于 `R = Ok`），旧代码不用改。失败时宿主会先删掉半截文件再返回，不会留下「看起来下载成功」的残缺文件。

## 6. 依赖与加载顺序

```json
{
  "id": "child",
  "deps": ["base"],
  ...
}
```

启动器会按依赖拓扑排序加载；缺失依赖或出现环时报错：

- `缺少依赖插件：xxx`
- `插件依赖存在循环或无法满足`

依赖只影响加载顺序与检查，不会自动下载插件。

---

## 7. 热重载与调试

- 修改 `plugin.json` 或 DLL 的时间戳后，启动器约 1 秒内自动重载该插件，并提示「插件已热重载：名字」。
- 新插件默认**停用**：`plugins.json` 里没有记录就不会加载。到「插件」页点启用即可，启用/停用会立即热重载。日志会写「插件 X 默认未启用…」与「扫描完成：共 N 个插件，已启用 M 个」。
- 数据目录：`Host.DataFolder` = `PCLHarness\Plugins\<id>\data`（自动创建），不是 `PluginData\`。
- 插件页「已发现的插件」会显示状态、错误、事件记录（最近 40 条），加载失败时直接看这里。
- 日志文件：`PCLHarness\Log*.txt`，插件输出行形如
  `I [ModPlugin] [插件 示例插件] 收到事件：主题切换为 深色`。

---

## 8. 示例插件

完整示例（相对 SDK 根目录）：`samples\DemoPlugin\`；v5 最小示例在 `samples\HelloPlugin\`。

```
DemoPlugin/
├─ DemoPlugin.vb      演示 v4 全部接口（UI 卡片、设置项、事件、文件 / 网络）
├─ plugin.json        权限声明（默认生成 files / net / args）
├─ build.ps1          一键编译（引用启动器 exe）
└─ Demo.Plugin.dll    编译产物（可选）
```

`DemoPlugin.vb` 里包含了主页卡片、状态栏组件、设置项、页面注册、事件日志、文件读写、权限演示等用法，可直接复制改写；v5 新增的事件总线、强类型设置、日志分级见 `samples\HelloPlugin\HelloPlugin.vb`。

---

## 9. 常见问题

**插件加载了但界面没变化？**
主页卡片在插件加载完成后统一渲染；若卡片依赖数据，请在 `Factory` 内自行处理「暂无数据」。设置页卡片每次进入页面会重新渲染。

**提示「没有 files 权限」？**
在 `plugin.json` 里加 `"permissions": ["files"]`，或只读写 `Host.DataFolder`。

**提示「没有 net 权限」？**
同上，加 `"net"`。

**改了代码要重启吗？**
不用。保存 DLL 后等约 1 秒自动热重载；若插件正在占用文件可能失败，看日志「热重载失败」。

**能用 C# 写吗？**
可以，引用 `PCL Harness.exe`（类型都在 `PCL` 命名空间），实现同一套接口即可。

**插件目录放好了，插件页却看不到 / 日志里没有插件行？**
确认 `plugin.json` 和 DLL 都在 `PCLHarness\Plugins\<id>\` 这一层（不能多套一层）；新插件默认停用，要在插件页点启用才会加载。若目录里没有 `plugin.json` 或清单解析失败，启动器日志现在也会明确写出来。

## API v1–v4（历史版本）

v1–v4 的接口至今仍然有效，只是早期没有单独成章。按时间顺序：

**v1（3.0.0 首轮，无独立文档）**

- 最小框架：`plugin.json`（`id` / `name` / `version` / `author` / `description` / `entry` / `dll`）、`IPclPlugin.OnLoad(Host)` / `OnUnload()`、基础宿主（日志、左下角提示、`DataFolder`）。
- 插件只在 `OnLoad` 拿到一次控制权，没有界面与事件接口。

**v2（文档 §7）**

- `IPclPluginUi`：`GetPages`（自定义页面）、`GetNavItems`（标题栏入口）、`GetSettings`（设置项）；类型 `PluginPageInfo` / `PluginNavItem` / `PluginSetting`（`Boolean` / `Text`）。
- 设置持久化到 `PCLHarness\Plugins\plugins.settings.json`。
- 插件页面由 `PagePluginHost` 包一层再交给页面切换动画；标题栏入口用 tag 100–199 路由。

**v3（文档 §17）**

- `IPclPluginEvents`：`OnLauncherReady` / `OnPageChanged` / `OnGameLaunching`（可向 `Info.ExtraJvmArgs` / `ExtraGameArgs` 追加参数）/ `OnGameLaunched`（`Info.ProcessId` 可用）。
- 设置类型增加 `Number`（`MinValue` / `MaxValue`）与 `Choice`（`Options`）。
- Host：`InstanceName` / `InstanceFolder` / `PlayerName` / `Navigate(Page)` / `RunInUi` / `RunLater`。

**v4（3.1.x）**

- 清单：`permissions`、`deps`；依赖拓扑排序、缺失/循环报错、`plugin.json` 与 DLL 变化后约 1 秒热重载。
- 新接口：`IPclPluginLifecycle`（游戏退出 / 实例切换 / 主题切换）、`IPclPluginLink`（联机建房/加入/断开）、`IPclPluginDownload`（下载开始/结束）、`IPclPluginClosing`（拦截关闭）、`IPclPluginUi2`（主页卡片 / 设置页卡片 / 状态栏组件）。
- Host：`ThemeIsDark` / `ThemeHue` / `ShowNotification` / `HasPermission` / `ReadTextFile` / `WriteTextFile` / `FileExists` / `HttpGetString` / `HttpDownload` / `AppendJvmArgs` / `AppendGameArgs`。

> v4 的 `permissions` 只是字符串声明，v7 起才真正拦截；v7.4 起「不声明 = 零权限」。

## API v5（历史版本）

v5 在 v4 基础上补齐了「细粒度权限、完整性校验、事件、强类型设置、日志分级」，旧插件不需要任何改动。

### 清单新增字段

```json
{
  "minApiVersion": 5,
  "sha256": "DLL 的 SHA-256（小写十六进制，可省略）",
  "permissions": {
    "net": { "hosts": ["api.github.com", "*.example.com"] },
    "files": { "read": ["Downloads/"], "write": ["PCLHarness/PluginOut/"] }
  }
}
```

- `minApiVersion`：高于启动器支持的 API 版本时拒绝加载，并提示更新启动器。
- `sha256`：加载前校验 DLL，与清单不一致直接拒绝加载（防止文件损坏或被替换）。
- `permissions` 仍可写成字符串数组（v4 写法，表示整类权限）；写成对象时按下列规则细化：
  - `net.hosts`：允许访问的域名，支持 `*.example.com` 前缀通配与 `*`；未列出的域名会抛出 `UnauthorizedAccessException`。
  - `files.read` / `files.write`：允许读写的路径，相对路径按启动器目录解析，`*` 通配，末尾 `/` 表示整个目录。插件自己的数据目录（`Plugins\<id>\data`，即 `Host.DataFolder`，会自动创建）始终可访问。

### 宿主 API

```vb
'事件订阅：内置事件「页面切换」(Page, SubType)
Host.Events.On("页面切换", New Action(Of String, String)(
    Sub(Page, SubType) Host.LogDebug($"进入 {Page} / {SubType}") End Sub))
Host.Events.Off("页面切换", Handler)
Host.Events.SubscriberCount("页面切换")

'强类型设置（底层仍是 plugins.settings.json）
Dim Count As Integer = Host.GetSetting("loadCount", 0)
Host.SetSetting("loadCount", Count + 1)

'日志分级（写启动器日志，Warn/Error 同时记入插件事件）
Host.LogDebug("调试")
Host.LogInfo("普通")
Host.LogWarn("警告")
Host.LogError("错误")

'对话框：返回点下的按钮文字
Dim Answer = Host.Ask("要现在打开吗？", "插件提示", "打开", "取消")
```

### 兼容性

- 未声明 `permissions` 的插件：保持 v4 行为（默认放行），不做限制。
- 只写了 v4 字符串数组权限的插件：仍按整类权限放行，不启用白名单。
- API 版本：`ApiVersionUi = 5`，User-Agent 为 `PCLHarness-Plugin/5`。

## API v6（历史版本）

v6 在 v5 之上补齐「事件总线、服务注册、后台任务、开发者模式」，**v5 插件不改一行代码就能继续用**（`ApiVersionUi = 6`）。

### 6.1 事件总线

13 个内置事件（`ModPlugin.PluginEvents`）：`启动器就绪`、`页面切换`、`游戏启动前`、`游戏启动后`、`游戏退出`、`实例切换`、`主题切换`、`联机创建`、`联机加入`、`联机关闭`、`下载开始`、`下载完成`、`关闭前`。

```vb
'按优先级订阅（数字大的先执行），OnlyOnce 执行一次后自动移除
Host.Events.On("页面切换", Sub(Page As Integer, SubType As Integer)
                               Host.LogDebug($"进入 {Page}/{SubType}")
                           End Sub, Priority:=10)
Host.Events.Once("启动器就绪", Sub() Host.LogInfo("启动完成") End Sub)
Host.Events.Off("页面切换", Handler)

'手动触发（调试用）
Host.Events.Emit("主题切换", True)
Host.Events.EmitAsync("下载开始", "test.zip")
```

- 处理器抛出的异常会被隔离并记进开发日志，不会影响其他插件与启动器。
- 想列出全部事件、签名与订阅数：插件页 → 开发模式，输入 `events`。

### 6.2 服务注册（插件之间互相调用）

```vb
Public Interface IGreeter
    Function Greet(Name As String) As String
End Interface

Host.Services.Register(Of IGreeter)(New Greeter())      '注册（Owner 默认是插件 id）
Dim G = Host.Services.Get(Of IGreeter)()               '取用（不存在会抛异常）
If Host.Services.Has(Of IGreeter)() Then ... End If
Dim Maybe = Host.Services.TryGet(Of IGreeter)()         '取不到返回 Nothing
```

- 插件被禁用或卸载时，它注册的服务会自动注销。
- 列出当前所有服务：`services`。

### 6.3 后台任务与进度

```vb
Host.Tasks.Run("下载配置", Sub(Ctx As PluginTaskContext)
                                For I = 1 To 10
                                    Ctx.ThrowIfCancelled()          '用户点了取消就抛异常
                                    Ctx.Report(I / 10.0, $"第 {I} 步") '进度写进任务管理器
                                    Thread.Sleep(300)
                                Next
                            End Sub)
```

任务会出现在右下角「任务管理」里，可取消，进度用 `LoaderTask` 上报；列出运行中的任务用 `tasks`。

### 6.4 PclPluginBase（推荐基类）

```vb
Public Class MyPlugin
    Inherits PCL.PclPluginBase   '已实现全部 6 个接口，按需 Overrides 即可

    Public Overrides Sub OnLoad(Host As PCL.PluginHost)
        MyBase.OnLoad(Host)      '必须调用，否则 Host/DataFolder 不会赋值
        DevLog("加载完成")        '写入开发日志
        Hint("插件已就绪")        '左下角提示
    End Sub
End Class
```

### 6.5 依赖版本约束

`dependsOn` 支持 `"其它插件id@>=1.2"`（`>=` `<=` `>` `<` `=`，裸版本等于「大于等于」），版本不满足时插件不会加载并给出原因。

### 6.6 开发模式（插件页第三个分区）

插件页 → 控制台：实时日志窗口 + 命令回显，支持命令：

- `help` 帮助；`events` 事件/签名/订阅数；`plugins` 插件清单；`services` 已注册服务；`tasks` 运行中的任务；
- `emit <事件名>` 手动触发事件；`clear` 清空日志。

日志同时写进 `PluginDevLog`（内存环形缓冲，最多 4000 条），`Host.DevLog(...)` / `DevLog(...)` 都能往里写。

### 6.7.1 回滚点（v7.6 / 3.8.3）

插件页卡片上的「回滚到上一版」来自 `Plugins\.backup\`：

- **命名**：3.8.3 起统一按插件 **id** 命名（`<id>-yyyyMMdd-HHmmss`）；3.8.2 及更早按**目录名**命名。两者都能被找到——查找时先比目录名前缀，不匹配再回退读该备份内 `plugin.json` 的 `id`，所以**目录名与 id 不一致的老插件不需要手动改名**。
- **产生时机**：覆盖导入（安装同 id 的新版本）与「排队更新」（`.pending` 换入）各生成一份。只保留最近若干份，超过 30 天会被自动清走（进回收站）。
- **执行**：卡片按钮 → 确认框（`Info.Loaded` 为真时文案是「插件正在运行，回滚会排队到下次启动」，否则是「会立即把当前版本移入回收目录并换回备份」）→ 当前版本移进 `Plugins\.trash\`，备份换回原位，插件随即被停用；重启启动器后生效。
- **注意**：回滚后 `permissions` 若与 `trust.json` 里记录的指纹不同，会当作新插件重新询问。

### 6.7 权限指纹与签名（v6.3；v7.4 加强；3.10.7 文档同步）

**启用前的权限确认**

- 插件首次启用会弹出确认框：逐条展示 `permissions` 及中文说明，未声明权限也会写明；同时显示作者与来源（未签名 / 发布者声明）。
- 只有点「仍然启用」才会写入状态并加载；点「取消」会立刻把勾选回滚。
- 确认结果存进 `Plugins\trust.json`：权限不变不会再问；`permissions` 有任何变化都会重新询问。

**`trust.json` 里存的是「权限指纹」，不是签名**

```json
{
  "schema": 2,
  "plugins": {
    "download-page|download-page": { "permissionsHash": "p=ui" }
  }
}
```

- 键是 `id|插件文件夹名`（v7.4 起，同 `id` 的两个插件不共享确认）；`permissionsHash` 是完整的权限指纹，不只是权限名。
- 指纹格式：`p=<权限名小写、排序、逗号连接>`，再按需拼上 `;net=*`、`;hosts=<小写 Ordinal 排序>`、`;read=…`、`;write=…`。因此把 `net.hosts` 或可读写路径从 A 改成 B，指纹也会变化，会重新询问。
- 它**没有密钥、也不加密**，唯一作用是「检测权限作用域是否变化」，不能证明包是谁发布的；真正的发布者身份靠下面的签名。
- 旧格式（`{"id":"ui,events"}` 或 `{"id":{"signature":"ui,events"}}`）仍可读取，保存时自动升级为 `schema: 2`。

**真实验签**

- 算法：ECDSA P-256 + SHA-256，签名是 64 字节 r‖s 的 Base64（通常 88 个字符），写在清单的 `"signature"` 字段。
- 签名载荷是**四段**（逐行用 LF 连接，末尾没有换行）：

  ```
  id
  version
  小写十六进制 sha256(DLL)
  小写十六进制 sha256(权限指纹)
  ```

- DLL 哈希优先取清单 `sha256.dll`（或字符串形式的 `sha256`）；清单没写时启动器按 `dll` 字段实测补算，所以改 DLL 而不改清单同样会验签失败。
- v10.6 起支持 **v2 签名**：清单里的 `signature2` 用 `files` 列表覆盖整包 DLL（见 v10.6 节）；`tools\sign-plugin.ps1` 默认同时写 v1 与 v2，旧版本启动器仍按 v1 校验。
- 公钥表：插件根目录下的 `Plugins\publishers.json`，格式 `{"发布者名":"Base64(SPKI DER)"}`，一个文件可放多个发布者；没有这个文件、文件为空或没有匹配的公钥时，带签名的插件显示「签名来自未知发布者」。宿主首次运行发现文件不存在会自动写入内置的官方公钥，仓库里的 `tools\publishers.json` 是同一份内容，可直接复制回插件目录。
- 加载策略：**只有「签名无效」会拒绝加载**（说明文件或清单在签名之后被改过）。「未签名」与「签名来自未知发布者」都只是提示，是否启用由用户自己确认；签名也不替代权限确认，权限变化照旧重新询问。
- 启用提示：未确认过权限的插件首次启用一定弹确认框（零权限插件也会列出作者与来源）；已确认过权限的插件在启用提示条里标注「未签名」或「发布者未受信任」，不会悄悄启用。

**完整签名流程（推荐 `tools\sign-plugin.ps1`，Windows PowerShell 5.1 可用）**

```powershell
# 1) 生成密钥，只需一次。私钥默认写到 %USERPROFILE%\.pcl-harness\publisher-key.json，
#    不要提交进仓库，也不要发给别人；命令会打印公钥。
tools\sign-plugin.ps1 -NewKey -Name Badqf

# 2) 给插件签名，并把公钥登记到插件根目录的 publishers.json（同名发布者会覆盖）。
tools\sign-plugin.ps1 -Plugin '<发布目录>\PCLHarness\Plugins\hello' -Register -Name Badqf

# 3) 单独验签（打印 DLL 哈希、权限指纹、公钥表路径与四态结果）。
tools\sign-plugin.ps1 -Plugin '<发布目录>\PCLHarness\Plugins\hello' -Verify

# 4) 全量自检：扫描插件根目录下所有 plugin.json，发现 Invalid 时退出码为 1。
tools\sign-plugin.ps1 -PluginsRoot '<发布目录>\PCLHarness\Plugins' -VerifyAll
```

- 私钥位置可用 `-KeyFile` 指定；`-Publishers` 可指定别的公钥表（默认取插件目录的上一级）。
- 脚本只改 `plugin.json` 的 `signature` 字段（已有则替换），保留原有缩进与行尾，并在写回后重新解析一次 JSON。
- 签名绑定了 `id`、`version`、DLL 字节、权限与作用域（v2 还绑定 `files` 清单里每个 DLL 的哈希）：**发布新版本、改权限、改 hosts/路径、改任何一个被清单覆盖的 DLL 之后都必须重签**，否则宿主判为「签名无效」并拒绝加载。
- 手工签名时注意：载荷四行必须用 LF 连接、末尾不能多换行；签名要 64 字节 r‖s 的 Base64。OpenSSL `dgst -sign` 默认输出 DER（约 70–72 字节），要先转成 P1363 才能用。

`publishers.json` 示例：

```json
{
  "Badqf": "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE29YZGZhIulMOa0yIXjz7ZQg/BAAS85oSBwCYts8h+wumv/vAQsT3Q5usZqzQZDf+Dw/gLm+bcPzsDkb8aJ0S4g=="
}
```
### 6.7.1 更新通道、排队更新与回滚（v3.7.4）

**更新地址**

清单可选 `"update": "https://…/plugin.json"`：启动器只把它读到 `PluginInfo.UpdateUrl` 并在卡片上标注「已声明更新地址」，不会自己去抓；插件用 `Host.Plugins.UpdateUrl(id)` 取来比对版本，再用 `Host.HttpDownload` 下载、`Host.Plugins.ImportPackage` 安装。

**排队更新（`.pending`）**

覆盖安装一个**正在运行**的插件时，宿主不会强行替换目录（v7.5 起改按字节流加载，文件本身不再被独占，但已加载的程序集无法卸载），而是把它暂存到 `Plugins\.pending\<id>` 并返回 `PluginImportResult.NeedRestart = True`：

```vb
Dim r = Host.Plugins.ImportPackage(pkgPath, Overwrite:=True)
If r.Ok AndAlso r.NeedRestart Then
    Host.Message("更新已就绪，重启启动器后生效", "插件更新")
End If
```

重启时 `Refresh` 先应用 `.pending` 再扫描：换入成功写日志「待生效插件已替换：…」，旧目录进 `.backup\<id>-<时间戳>`。同一时间只保留一份 `.pending`，后装覆盖前装。

**回滚**

- `Host.Plugins.CanRollback(id)` → 是否存在上一版备份。
- `Host.Plugins.Rollback(id)` → 已加载时同样排队（复制备份到 `.pending\<id>`，重启生效）；未加载时立刻「当前目录进 `.trash`、备份回原位」。插件不能回滚自己。
- 界面入口：插件卡片「回滚到上一版」，确认框会说明「回滚会排队到下次启动」。

**目录回收**

- `Host.Plugins.Uninstall(id)` 会把整个插件目录移入 Windows 回收站，可从回收站还原；回收站不可用时由 `DirectoryUtils` 回退删除。卸载失败（例如文件被占用）时目录保留，返回 `False`。
- 启动时清理 `.trash` / `.backup` / `.tmp` 中修改时间超过 **30 天** 的目录；单份备份策略是「每次进备份只留最近一份」。所以回滚窗口是「最近一次升级之前」，更早的版本会被自动丢弃。

**热重载**

「重新加载插件」只重读清单与程序集元数据，**改了代码仍必须重启启动器**（程序集已加载，无法卸载重载）。
### 6.8 实例右键菜单（v6.2）

实现 `IPclPluginInstanceMenu` 后，插件可以往「版本选择」页里每个实例卡片的右键菜单里加自己的操作（菜单顺序：插件项 → 分隔线 → 「实例设置」）：

```vb
Public Class DemoPlugin
    Inherits PclPluginBase
    Implements IPclPluginInstanceMenu

    Public Function GetInstanceMenuItems(Instance As PluginInstanceInfo) As IEnumerable(Of PluginMenuItem) _
        Implements IPclPluginInstanceMenu.GetInstanceMenuItems
        Return {
            New PluginMenuItem With {
                .Text = "导出实例信息（Demo 插件）",
                .Action = Sub() Host.Message("实例信息", Instance.Name & vbCrLf & Instance.Folder)
            }
        }
    End Function
End Class
```

- 每次打开右键菜单时调用一次，按当前实例动态返回；返回 `Nothing` 或空集合表示不加项（此时该实例仍是原版的「实例设置」右键）。
- 菜单文字建议带插件名前缀，避免和启动器自带的「重命名 / 打开文件夹 / 删除」混淆。
- `Action` 抛出的异常会被隔离并计入熔断（连续 3 次自动禁用），不会打断启动器。
- 完整示例见开发版 SDK 里的 `samples/InstanceMenu`（`instance-menu-demo`），它同时演示了后台任务进度与 `DevLog`。

### 6.9 发布与导入（v6.4）

插件仍然是「一个文件夹 + plugin.json + DLL」，但发布和安装时不必让用户手动解压：启动器支持**插件包**。

**打包**

- 推荐用 `tools\pack-plugin.ps1`：`powershell -NoProfile -File tools\pack-plugin.ps1 -Project samples\InstanceMenu`，会生成 `instance-menu-demo-1.0.0.pclplugin`（本质是 zip，根目录里放 `plugin.json` 与 DLL）。
- 也可以自己压 zip：根目录直接放 `plugin.json`，或者只套一层同名文件夹；`__MACOSX/`、`.DS_Store`、`Thumbs.db` 会被忽略。
- 不要打进 `data\`（用户数据）、`.backup\`、`bin\`、`obj\` 与 `plugin.pdb`。

**安装**

- 插件页「插件管理 → 导入插件…」支持多选；把 `.pclplugin`、含 `plugin.json` 的 zip、或单个 DLL **拖进启动器窗口**也可以（和拖整合包一样，会先弹「正在导入插件……」再汇总结果）。
- 重名会询问「要覆盖安装吗？」；覆盖安装会保留原来的 `data\`、插件设置与启用状态，只有权限（`permissions` 指纹）变化时才重新弹权限确认。
- 单 DLL 安装要求 DLL 里带 `AssemblyMetadata`：`PclPluginId`、`PclPluginName`、`PclPluginVersion`、`PclPluginAuthor`、`PclPluginDescription`（可选），否则会提示「找不到 plugin.json」。

**错误码**

| Code | 含义 |
| --- | --- |
| `ERR_NOT_ARCHIVE` | 不是有效的 zip / 文件损坏 |
| `ERR_NO_MANIFEST` | 包里找不到 `plugin.json` |
| `ERR_AMBIGUOUS_MANIFEST` | 包里有多份 `plugin.json`，无法判断用哪个 |
| `ERR_BAD_JSON` | `plugin.json` 解析失败 |
| `ERR_BAD_ID` | `id` 不符合 `^[a-z0-9][a-z0-9_\-\.]{0,63}$` |
| `ERR_MIN_API` | 插件要求的最低 API 版本高于当前启动器 |
| `ERR_SHA256` | 清单里 `sha256` 与 DLL 实际内容不一致 |
| `ERR_MISSING_DEP` | 依赖的插件不存在或版本不满足 |
| `ERR_EXISTS` | 同名插件已存在且未选择覆盖 |
| `ERR_UNSAFE_PATH` | 包内路径越界（`..` 之类） |
| `ERR_WRITE_FAILED` | 落盘失败（磁盘、权限、文件占用） |

**注意**

- 导入只做结构、路径、`sha256` 与依赖校验，**不做代码安全审计**：插件 DLL 会在启动器进程内运行，只安装你信任来源的插件。
- 签名验证已实现（v6.3 起，ECDsa P-256 + SHA256，见 6.7）；`signature` 无效或与清单不符的插件**会被拒绝加载**（v7.4 起）。插件 DLL 仍在启动器进程内运行，宿主不做代码审计，只安装你信任来源的插件。

### 6.9.1 单文件与打包（v6.4）

开发期照旧用文件夹（`plugin.json` + DLL + 资源），运行时会照常加载，不需要任何迁移。

需要分发时，SDK 提供两种产物：

- **单 DLL**：`tools\sdk\build.ps1 -Project <目录> -SingleFile`
  会把清单写进程序集元数据（`PclPluginId` / `PclPluginName` / `PclPluginVersion` / `PclPluginAuthor` / `PclPluginDescription` / `PclPluginPermissions`），产出的 DLL 可以直接拖进启动器导入。注意单文件模式无法携带额外资源文件，也不支持 `sha256` 自校验。
- **插件包 `.pclplugin`**：`tools\pack-plugin.ps1 -Project <目录>`，或编译时加 `-Pack` 一步完成。
  本质是 zip：根目录（或单层子目录）下有 `plugin.json` 即可；会跳过 `data\`、`.backup\`、`bin\`、`obj\`、`*.pdb`。

导入方式：插件页「导入插件…」按钮、把文件拖进启动器窗口，或用 `--import-plugin`（后续版本）。重名会询问是否覆盖；覆盖会保留 `data\`、设置与启用状态，只有权限变化时才重新弹确认框。
### 6.10 兼容性

- `ApiVersionUi = 6`，User-Agent 为 `PCLHarness-Plugin/6`。

**二进制兼容（3.6.8 起强制遵守）**

- 插件会调用的公开成员**不要**用「给已有方法加 Optional 参数」的方式扩展：`Optional` 只在编译期生效，CLR 签名会变，已编译的旧插件会抛 `MissingMethodException`。正确做法是新增重载，并保留旧签名的精确版本（例如 `PluginEventBus.On(String, Delegate)` 与 `On(String, Delegate, Integer, Boolean, String)` 并存）。
- 事件参数**不要**更换类型。历史上「页面切换」从 `String` 改成了 `Integer`，旧插件按 `(String, String)` 声明就崩了；现在事件总线会按处理器声明的参数类型自动适配，但新事件请直接给出稳定类型。
- 删除公开成员前先标 `Obsolete`，至少保留一个大版本。
- 回归样本：`<发布目录>\PCLHarness\Plugins\hello`（v5「你好插件」）与 `samples\V6Demo`、`samples\InstanceMenu`。
- v5 插件无需改动；`minApiVersion` 写 6 才会用到 v6 能力。

### 6.11 插件管理接口与动态网络（v6.4）

插件市场不内置进本体，而是做成一个普通插件；本体为它（也为将来的同类插件）补了两项能力。

**权限**

| 权限 | 说明 |
| --- | --- |
| `plugins` | 查看、安装、启用、禁用、卸载其他插件 |
| `net.dynamic` | 访问清单 `net.hosts` 之外的主机时，运行时弹窗申请；允许后长期有效，可撤销 |

两者都要写进 `plugin.json` 的 `minApiVersion: 6` 插件的 `permissions` 数组。

**Host.Plugins**

```vb
Dim All As List(Of PCL.PluginSummary) = Host.Plugins.List()
For Each One In All
    Host.LogInfo($"{One.DisplayName} v{One.Version} 启用={One.Enabled} 已加载={One.Loaded}")
Next

Dim Target = Host.Plugins.Find("pcl-harness-market")
Dim Result = Host.Plugins.ImportPackage("D:\downloads\foo.pclplugin", Overwrite:=True)
If Not Result.Success Then Host.LogWarn($"安装失败：{Result.Code} {Result.Message}")

Host.Plugins.SetEnabled("v6demo", False)
Host.Plugins.Uninstall("v6demo")

' 3.7.4 新增
Dim MktUrl = Host.Plugins.UpdateUrl("pcl-harness-market")   ' 清单里声明的 update 地址，没写就是空串
If Host.Plugins.CanRollback("pcl-harness-market") Then Host.Plugins.Rollback("pcl-harness-market")
Dim Hosts = Host.Plugins.ApprovedHosts("pcl-harness-market") ' 该插件已获准的动态主机
```

- `PluginSummary`：`Id`、`Name`、`Version`、`Author`、`Description`、`Enabled`、`Loaded`、`MinApiVersion`、`Permissions`（`List(Of String)`）、`DisplayName`，以及 3.7.4 新增的 `UpdateUrl`、`SignatureStatus`（`PluginSignatureStatus` 枚举）、`HasBackup`。
- `ImportPackage` 走的是启动器自己的导入管线（zip/单 DLL、`sha256` 校验、覆盖安装保留 `data\`、原子落盘），返回 `PluginImportResult`，`Code` 是 `ERR_*`。
- `SetEnabled` / `Uninstall` 内部会 `Refresh(True)`，**不要缓存 `PluginSummary`**，每次用完就丢。
- 插件不能卸载自己（会抛 `InvalidOperationException`）。
- `List` / `Find` 带锁，任何线程都能调；`ImportPackage` / `SetEnabled` / `Uninstall` 会读写磁盘，必须放到后台线程（例如 `Host.Tasks.Run`），不要在 UI 线程直接调。

**net.dynamic**

访问一个不在 `net.hosts` 里的主机时，宿主会弹一次窗：

```
插件「XXX」想访问网络主机：api.example.com
它声明的固定主机：raw.githubusercontent.com、ghfast.top
批准后这个主机对该插件长期有效，可以在「插件设置」里撤销。
```

- 允许 → 写入 `Plugins\trust.json` 的 `hosts` 数组，之后同主机不再询问。
- 拒绝 → 抛 `UnauthorizedAccessException`，事件记录里能看到「用户拒绝访问主机」。
- 授权记录与权限指纹分开存：插件升级后权限没变，已批准的主机继续有效。

**新事件**

| 事件 | 参数 |
| --- | --- |
| `插件安装` | `(pluginId As String, version As String)` |
| `插件卸载` | `(pluginId As String, version As String)` |

```vb
Host.Events.On("插件安装", Sub(PluginId As String, Version As String)
                              DevLog($"装好了：{PluginId} v{Version}")
                          End Sub)
```

**别做这些**（本体不提供，也不打算提供）

- 给插件用的「商场页」控件：市场插件自己用 `IPclPluginUi` 画页面。
- 灰度与静默自动更新：宿主只提供 `ImportPackage`（排队到重启）与 `Rollback`，谁该更新、什么时候更新由市场插件自己决定。
- 索引抓取助手：`net.dynamic` 只解决「能不能连」，索引结构校验由插件自己做；包本身的 `sha256` 由导入管线强制校验，发布者签名由宿主验（见 6.7）。

### 6.12 权限 v7：显式声明、风险分级与实例/日志接口（v7）

**行为变更（只影响 `minApiVersion: 7` 的新插件）**

- `permissions` 必须显式写。不写等于**没有任何权限**，`ui` / `events` / `files` / `net` / `args` / `plugins` 全部不可用。
- `minApiVersion` 为 5 或 6 的老插件**同样**要求声明 `permissions`：v7.4 起未声明即视为零权限（安全审计 V1），界面不再显示「按默认权限运行」。
- `ui` 现在真的拦：没有 `ui` 权限就不会采集你的页面、导航入口、设置项与卡片，事件记录里写「没有 ui 权限，界面扩展已跳过」。
- `events` 两条路径都拦：既不会调 `OnLoad` 之后的 `IPclPluginEvents` 回调，也不允许 `Host.Events.On/Once` 订阅任何事件（会记「没有 events 权限，订阅被拒绝：…」）。

> **v9.1（3.9.12）安全修复 —— 读写权限分家**
>
> 之前没有 `files` 权限的插件，`ReadTextFile` / `WriteTextFile` 的允许范围是「自己 data 目录 + 当前实例目录」，读写共用一张表，等于任何插件都能改写实例里的文件（包括 `versions\<id>\<id>.json`）。
>
> 现在的规则：
>
> - 自己 data 目录：读写都行，不需要任何权限；
> - 当前实例目录：**读**照旧（`ReadTextFile` / `FileExists` / `ListContents`）；
> - 当前实例目录：**写**必须显式声明 `instance.write`（或 `files` 里给出可写路径），否则抛 `UnauthorizedAccessException`。
>
> 只读实例、不写文件的插件不受影响；需要在实例里写 `config` / `options.txt` 的插件，请把 `"instance.write"` 加进 `permissions`。
> 完整权限清单与风险分级见 [§2 权限模型](#2-权限模型)；6.13 单独列出 v7.3 新增的三个权限。

**风险窗分级：高风险红、中风险黄（v3.7.7 起，v3.7.8 起不再重复确认）**

1. 中风险与高风险都会先弹同一道「风险提示」窗（框体、按钮、文案结构一样），区别只在配色与后果说明：含 `process` 是**红色**窗、标题「插件高风险权限提示」；其余含中风险的是**黄色**窗、标题「插件权限风险提示」（由 `WarnLevel` 0/1/2 控制，只改标题色、分隔线、首个按钮描边与窗口背后的蒙版，弹窗底色与正文字色不变）。
2. 窗里逐条列出该等级及以上的权限（黄窗列全部中风险，红窗只列 `process`）；**「可能的后果」只对 `process` / `instance.install` / `account` / `args` / `plugins` 写**（后两者因能注入参数、能启用别的插件，v7.4 起也归中风险），`launch` / `settings.global` / `skin` / `instance.select` / `mods.write` 不写。
3. 确认后**不再弹**常规权限确认框——权限已经在风险窗里逐条列出，直接记入 `trust.json`（v3.7.8 起）。只有**低风险**插件（未声明任何中/高风险权限）才走常规确认框；v7.5 起确认框只保留「仍然启用」/「取消」两个按钮，点一次就记住这份权限指纹。
4. 启动时：**只有高风险**（`process`）会弹这道红窗并强制再确认一次；中风险不参与启动检查——它只在启用那一刻用黄窗提醒，避免每次开启动器都被打扰。点「取消」自动禁用这些插件。
5. `skipPrompt` 只对**常规确认框**生效，风险窗每次启动都会出现；权限一变（指纹变化）`skipPrompt` 自动失效。

**新接口**

```vb
' logs.read
Dim L = Host.ListLogs()                       ' PluginLogFileList：Files As List(Of PluginLogFile)
For Each F In L.Files
    Host.LogInfo($"{F.Kind} {F.Name} {F.Size} {F.Modified}")
Next
Dim Text = Host.ReadLog(L.Files(0).Path)      ' 最多读 2 MiB，超出截断并标记

' instance.read
Dim I = Host.InstanceInfo()                    ' Name/Loader/Version/Path/ModCount/IsModable
Host.LogInfo($"{I.Name} · {I.Loader} · {I.Version} · {I.ModCount} 个模组")

' skin（中风险）
Host.SetBuiltInSkin(2)                        ' 1 = Steve，2 = Alex
Host.SetLocalSkin("D:\pics\me.png")           ' 复制为 CustomSkin.png

' instance.install（中风险，只许四个目录）
Dim R = Host.InstallContent("mods", "D:\dl\jei.jar")
If Not R.Success Then Host.LogWarn(R.Message)

' launch（中风险）
Host.LaunchGame()

' account（中风险，只读）
Dim A = Host.AccountInfo()                    ' Name/Uuid/Kind

' settings.global（中风险，只读）
Dim Lang = Host.GetGlobalSetting("UiLanguage")
```

- 所有新接口都会先 `EnsurePermission`，无权限直接抛 `UnauthorizedAccessException`，同时写一条事件记录。
- `InstallContent` 的目标目录只接受 `mods`、`resourcepacks`、`shaderpacks`、`datapacks`，其它名字抛 `ArgumentException`；文件仍走 `files.write` 白名单校验。
- 日志路径固定在 `<实例目录>\logs\latest.log`、`logs\debug.log` 与 `crash-reports\*.txt`，不接受任意路径，避免变成万能读文件接口。

**示例清单**

```json
{
  "id": "crash-helper",
  "name": "崩溃分析助手",
  "version": "1.0.0",
  "entry": "CrashHelper.Plugin",
  "dll": "CrashHelper.Plugin.dll",
  "minApiVersion": 7,
  "permissions": ["logs.read", "instance.read", "ui"]
}
```

### 6.13 实例与内容管理（v7.3）

**新增权限**

| 权限 | 风险 | 说明 |
| --- | --- | --- |
| `instance.select` | **中** | 切换当前选中的游戏实例（改变之后「启动游戏」用的版本） |
| `mods.read` | 低 | 查看 mods / resourcepacks / shaderpacks 列表 |
| `mods.write` | **中** | 启用或禁用这些目录里的文件（会重命名成 `.disabled`） |

`instance.select` 与 `mods.write` 都走 v7.2 起的黄色风险窗，其中只有 `mods.write` 带「可能的后果」；`instance.select` 不写。

**新接口**

```vb
' instance.read：列出全部实例（不返回绝对路径，只给名字与元信息）
For Each I In Host.ListInstances()
    Host.LogInfo($"{I.Name} · {I.Folder} · {I.VersionId} · {If(I.IsSelected, "当前", "")}")
Next

' instance.read：当前选中的实例（没选版本时返回 Nothing）
Dim Cur = Host.SelectedInstance()
If Cur IsNot Nothing Then Host.LogInfo($"当前：{Cur.Name}")

' instance.select（中风险）：切到别的版本，成功返回 True 并提示一次
If Host.SelectInstance("1.20.1-Fabric") Then
    Host.Hint("已切到 1.20.1-Fabric")
End If

' mods.read：列模组 / 资源包 / 光影
For Each M In Host.ListMods()
    Host.LogInfo($"{M.FileName} · {M.Name} · {If(M.Enabled, "启用", "禁用")} · {M.Size} 字节")
Next
Dim Packs = Host.ListResourcePacks()
Dim Shaders = Host.ListShaderPacks()

' mods.write（中风险）：启用或禁用，FileName 直接用上面返回的字段
Host.SetModEnabled("jei-1.20.1-forge.jar", False)     ' 改名成 .disabled
Host.SetModEnabled("jei-1.20.1-forge.jar", True)      ' 改回原名
Host.SetResourcePackEnabled("Faithful.zip", False)
Host.SetShaderPackEnabled("BSL.zip", True)
```

**断点续传与逐文件取消（v10.5）**

```vb
Dim Opts = New PluginDownloadOptions With {.[Resume] = True}
Dim Handle = Host.DownloadFiles(Files, Opts)
' 之后可以只取消其中一个文件
Handle.CancelFile("mods\a.jar")
```

- `Resume` 默认 `False`。设为 `True` 后，没下完的文件保留在 `<目标路径>.pcldownload`；下次对同一目标再调用 `DownloadFiles`（仍开 `Resume`）时，按已有字节发 `Range` 从断点继续。
- 只接受 `206` 且 `Content-Range` 起点等于已有字节数、总长等于 `Size` 的响应；服务器返回 `200`（忽略范围）、`416`、或 `Content-Range` 对不上时，自动丢弃半截文件、在同一次尝试内从头重下。
- 预算按「已有临时字节 + 本次实际接收字节」计算，超过上限仍报 `TooLarge`；`Size` 未知（0）或临时文件已达到/超过 `Size` 时不续传，直接丢弃重下。
- 续传完成后仍以 SHA-1 终裁；取消、断线、5xx 等可恢复失败会保留 `.pcldownload`，确定性 4xx 与 SHA-1 不符会删除临时文件。
- `PluginTaskHandle.CancelFile(RelativePath)` 只取消一个文件：排队中的直接跳过、不联网也不消耗尝试预算；正在下载的立即中断并返回 `Canceled`（消息「已按请求取消该文件」），同批其它文件继续。路径不在本批或文件已结束返回 `False`。
- 逐文件取消只在多源/续传的顺序下载路径可用（`AltUrls` 非空或 `Resume=True`）；旧的单 URL 下载路径不支持，`CancelFile` 返回 `False`。

**下载超时、限速与并发（v10.7）**

- PluginDownloadOptions 新增四个可选设置：ConnectTimeoutMs、ReadTimeoutMs（1000–600000 毫秒，默认 15000）、MaxBytesPerSecond（字节/秒，0 不限速）、MaxParallelDownloads（1–8，默认 1）。
- 传入非默认值时该批下载改用逐源下载器；全部默认时仍走快速路径，旧插件行为不变。
- 速度上限按整批共享；并发下载时进度事件可能交错，逐文件取消（CancelFile）仍然有效。
**签名 v2 与依赖作用域（v10.6）**

```json
"signature2": {
  "files": ["helper.dll", "main.dll"],
  "sig": "Base64…"
}
```

- 载荷四段（LF 连接）：`PCLPLUGIN-SIG-V2`、`id`、`version`、`权限指纹`、`filesDigest`；`filesDigest = sha256(逐行「小写相对路径 + LF + 文件 sha256 + LF」按路径排序)`。
- 签名覆盖 `files` 里的全部 DLL（排除 `data\`、`bin\`、`obj\`、`.backup\`）。清单里列出但文件缺失或哈希不符 → 签名无效，拒绝加载。
- 未被 `files` 覆盖的 DLL 可以留在目录里；只有插件真正加载它时才会被拒绝，插件进入「已降级」，卡片提示「签名有效，但部分依赖未被覆盖（已降级）」，其余功能可用。请用新版 `tools\sign-plugin.ps1` 重新签名（它会扫描所有 DLL 并同时写 v1/v2）。
- 依赖解析只在该插件自己的目录里查找，插件之间不会互相借 DLL。
- `tools\sign-plugin.ps1` 默认双签：保留 `signature`（v1，旧宿主可验）并新增 `signature2`（v2）。只面向 3.10.10+ 的插件可以只留 `signature2`。

**规则**

- 底层是 `ListContents(Kind, InstanceName)` / `SetContentEnabled(FileName, Enabled, Kind, InstanceName)`，`ListMods` 之类只是包装；`mods` 只认 `.jar`，`resourcepacks` / `shaderpacks` 只认 `.zip`。
- `FileName` 永远是不带 `.disabled` / `.old` 的原名，可以直接回传给 `SetContentEnabled`；条目里的 `Enabled` 表示当前是否生效。
- 禁用 = 重命名成 `.disabled`，启用 = 改回原名；如果同名文件已有另一份禁用副本，接口返回 `False` 并在事件记录里说明，**不会覆盖**。
- 所有接口都可以选 `InstanceName` 指向任意实例（默认当前实例）；目标目录不存在时会自动创建。
- 切换实例只改「下次启动用哪个版本」，不会自动启动游戏；要启动请另外调用 `LaunchGame()`（需要 `launch`）。
- `instance.read` 是 v7 就有的老权限，`ListInstances` / `SelectedInstance` 复用它，不需要额外声明；`mods.read` 只读，`mods.write` 才会改文件。

### 6.14 安全加固（v7.4）

这一节对应《插件安全审计》的修复项。**前提不变**：插件是加载到启动器进程里的 .NET 程序集，权限系统是「知情同意 + 声明式约束」，不是沙箱——它约束的是「插件按文档索取了什么、宿主替它挡住了什么」，而不是能阻止恶意代码。只安装你信任来源的插件。

**1. 不声明 = 零权限**

v7.4 起，`plugin.json` 没有 `permissions`（或写成空数组）时，插件**没有任何权限**，包括 `ui` / `events` / `files` / `net` / `args` / `plugins`；`minApiVersion` 为 5、6 的老插件同样如此。调用受保护的接口会抛 `UnauthorizedAccessException`，并在「事件记录」里留一条「调用了未授权的接口：…」。

**2. files 的边界**

- 对象写法里 `"read": []` 表示**不能读**、`"write": []` 表示**不能写**——空列表是「该方向一律拒绝」，不是「不限制」。键名拼错（`"reed"`）同样得到空列表，因此是失败而不是放行。
- 完全没有 `files` 权限时，只能访问插件自己的 `data\` 目录与当前实例目录；路径比较按目录边界做（`...\versions\1.20` 不会放行 `...\versions\1.20.1`）。

**3. net 的白名单**

- `"net": true` 或 `"net": "任意"` 这类标量形式 = **允许访问任意主机**（等同于 `hosts: ["*"]`），启用时会在确认框里写明。
- `"net": {"hosts": [...]}` 只认 `hosts`；**`hosts` 为空 = 拒绝一切请求**（键名拼错也是空列表）。
- `HttpDownload` 现在同样要求 `net` 权限；两种请求都**不再自动跟随重定向**，最多 5 跳，每一跳都重新校验白名单。
- 响应体积上限：`HttpGetString` 8 MB、`HttpDownload` 512 MB，超过即中止。

**4. 签名覆盖权限清单**

- 签名载荷从 `id + version + sha256(DLL)` 扩展为再拼接 `sha256(权限指纹)`，其中指纹已包含 `net.hosts` / `files.read` / `files.write` 的具体值——改清单里的权限或路径同样会让签名失效。
- 清单里写了 `signature` 但验签失败（文件被改过、公钥不匹配）时，插件**直接拒绝加载**，不再只是界面上的一个徽章。没有签名、或公钥表里找不到对应发布者时仍然可以加载，只显示「未签名（来源需自行确认）」/「签名来自未知发布者」提示。
- `trust.json` 的键改为 `id|插件文件夹名`，同 `id` 的两个不同插件不再共享一次确认。

**5. 权限变化一定会重新确认**

v7.5 起确认框只有「仍然启用」/「取消」两个按钮，**点一次就把这份权限指纹记进 `trust.json`**；之后重启、禁用再启用都不会再问。指纹一变（权限集合或作用域不同）自动失效，重新询问。插件卡片上的「重新确认权限」可以手动撤销这条记录（`ModPlugin.RevokeTrust`），下次启用会重新询问。

**完全没写 `permissions` 的插件不弹确认框**（v7.5，安全审计 R5）：启用时只出一条提示「它无法读写文件、联网或启动游戏」，卡片 meta 标注「权限：未声明（零权限）」，也不会写 `trust.json`。

**6. 加载期校验**

- `plugin.json` 的 `dll` 只能是文件名（不含 `\` `/` `..`），且解析后的路径必须落在插件目录内，否则拒绝加载。
- 清单写了 `sha256` 而实际算不出哈希（文件被占用、权限不足）时，按**校验失败**处理并拒绝加载，不再静默跳过。

**7. 风险分级调整**

`args`（可注入 `-javaagent` 等启动参数）与 `plugins`（可安装/启用其它插件）从「无提示」提升为**中风险**：启用时走黄窗，并写明「可能的后果」。它们不会参与启动检查，只有 `process` 会在每次启动时弹红窗。

**8. 删除进回收站**

插件目录的 `.trash` / `.backup` 过期清理、以及导入新版本时修剪的旧回滚点，改为移入 Windows 回收站（`MeloongCode` 的 `DirectoryUtils.Delete(path, True)`，失败自动回退永久删除）；`.tmp` 之类的临时目录仍然直接删除。

**9. SDK 工具链**

- `tools\sdk\build.ps1`：优先使用 Visual Studio 自带的 vbc，`%USERPROFILE%\roslyn` 只作兜底并打印警告；`dll` 字段与输出路径做校验；单个清单字段含换行/制表符直接报错（防止 `-SingleFile` 生成元数据时注入代码）；`-Pack` 同时支持仓库布局与 SDK 压缩包布局；vbc 失败时把编译器原始错误打印出来。
- `tools\pack-plugin-sdk.ps1` / `tools\pack-plugin.ps1`：版本号与 `id` 先按正则校验再拼路径（`id` 只允许小写字母数字与 `. _ -`，最长 64）。

**对已有插件的影响**：如果旧插件依赖「不写权限就全能」，升级到 v7.4 后需要补写 `permissions`；只写了 `files` / `net` 而用了对象写法的，空列表的语义从「不限制」变成「禁止」，请显式写上允许的路径与主机。

### 6.15 自定义请求头与请求方法（3.10.13）

有些下载源要带 `Authorization`，有些接口要 `POST` 一个表单，以前只能自己拼 `HttpWebRequest`（在插件里等于绕过宿主的白名单与体积限制）。3.10.13 把这两种能力收进宿主 API。

**单次请求：`PluginHttpOptions`**

```vb.net
Dim Opts As New PluginHttpOptions With {
    .Method = "POST",
    .Body = "{""query"":""sodium""}",
    .ContentType = "application/json; charset=utf-8",
    .Headers = New Dictionary(Of String, String) From {{"Authorization", "Bearer " & token}}
}
Dim Text = Host.HttpGetString("https://api.example.com/v2/search", Opts)

' HEAD 只取响应头（返回空字符串），HttpDownload 只接受 GET
Host.HttpDownload(url, localPath, New PluginHttpOptions With {
    .Headers = New Dictionary(Of String, String) From {{"Authorization", "Bearer " & token}}
})
```

- `Method`：`GET`（默认）/ `HEAD` / `POST`，大小写不敏感；其它值直接抛 `ArgumentException`。`HttpDownload` / `HttpDownloadResult` 只接受 `GET`（`HEAD` 会写出空文件，`POST` 与「下载到本地」语义不符），传入别的值返回 `PluginDownloadResult.Failed` 并记一条事件。
- `Body` 只在 `POST` 时发送，按 UTF-8 编码；`ContentType` 默认 `application/x-www-form-urlencoded; charset=utf-8`，也可以用请求头里的 `Content-Type` 覆盖。
- 重定向仍然手动跟随（最多 5 跳、每跳校验白名单）：`303` 一律改用 `GET`，`301/302` 收到 `POST` 也降级为 `GET` 且不重发请求体，`307/308` 保留方法重发。

**批量下载：两处都可以写请求头**

```vb.net
Dim Opts As New PluginDownloadOptions With {
    .Headers = New Dictionary(Of String, String) From {{"User-Agent", "MyPackager/1.0"}}
}
Dim File As New PluginDownloadRequest With {
    .Url = "https://cdn.example.com/pack.mrpack",
    .RelativePath = "modpack\pack.mrpack",
    .Sha1 = hash,
    .Headers = New Dictionary(Of String, String) From {{"Authorization", "Bearer " & token}}
}
Host.DownloadFiles({File}, Opts)
```

`PluginDownloadOptions.Headers` 是整批共用，`PluginDownloadRequest.Headers` 覆盖同名项。带自定义头的批次会改走逐源顺序下载器（旧的宿主下载器无法附加请求头），因此会失去宿主下载器的镜像加速——只有真的需要鉴权时才加。

**三条约束**

1. **只在同一主机发送**：请求头只发给 `Url` 所在的主机（批量下载里是主下载地址的主机）。重定向或换源到其它主机时这些头会被去掉，并在事件记录里留一条「自定义请求头未发送到 …」，避免把 `Authorization` 带给第三方镜像。确实要给镜像也带凭据时，把镜像域名写进 `net.hosts` 并单独调用。
2. **报文框架字段由宿主管理**：`Host` / `Content-Length` / `Connection` / `Range` / `If-Range` / `Transfer-Encoding` / `Expect` / `Upgrade` / `TE` / `Trailer` / `Keep-Alive` / `Proxy-Connection` 一律拒绝（`Range` 归断点续传，改它会让 206 校验失真）。
3. **上限**：最多 20 个请求头，名称 64 字符、值 1024 字符；名称不能含空格/冒号/非 ASCII，值不能含换行（否则可以把一段值拆成额外的头）。

**失败语义**：`HttpGetString` / `HttpDownload` 的请求头不合法时抛 `ArgumentException` 或返回 `Failed`（不会发出半个请求）；`DownloadFiles` 里批次头不合法时整批每条都记 `Denied`，单条不合法只影响那一条，消息以「请求头不合法：」开头。


### 6.16 下载到实例以外的目录（3.10.14）

`PluginDownloadRequest.Base` 决定 `RelativePath` 相对谁解析：

| `Base` | 含义 | 需要的权限 |
|---|---|---|
| `PluginDownloadBase.Instance`（默认） | 相对当前选中的游戏实例目录 | `instance.write` |
| `PluginDownloadBase.DataFolder` | 相对插件自己的数据目录（`Host.DataFolder`） | 无（插件自己的沙箱目录） |
| `PluginDownloadBase.Absolute` | 一个绝对路径 | `files`，且路径必须命中 `plugin.json` 里 `permissions.files.write` 的某一条 |

```vb
' 1) 下载到插件数据目录：不需要 instance.write
Dim File As New PluginDownloadRequest With {
    .Url = "https://example.com/pack.zip",
    .RelativePath = "cache\pack.zip",
    .Base = PluginDownloadBase.DataFolder
}

' 2) 下载到声明过的可写路径：plugin.json 里写
'    "permissions": { "net": {...}, "files": { "write": ["D:\Exports\*"] } }
Dim Export As New PluginDownloadRequest With {
    .Url = "https://example.com/out.mrpack",
    .RelativePath = "D:\Exports\out.mrpack",
    .Base = PluginDownloadBase.Absolute
}
Host.DownloadFiles({File, Export})
```

**语义要点**

- `instance.write` 按需索要：一批文件里只要有一条是 `Base = Instance` 才检查它；整批都是 `DataFolder` / `Absolute` 时，没有 `instance.write` 的插件也能下载。
- `DataFolder` 有围栏：`\` 开头、盘符开头或解析后越出数据目录的路径会记 `Denied`，不会写到数据目录外面。
- `Absolute` 只是「解析成绝对路径」，真正的授权判定仍由宿主统一的可写路径检查完成：没有 `files` 权限、或路径不在可写列表里，记 `Denied` 并写明原因。
- 白名单里**建议写绝对路径**：相对模式按启动器目录解析（不是按实例目录），所以 `"data\*"` 指的是启动器目录下的 `data`。
- `files` 与 `instance.write` 互不吃掉：只声明 `files` 不会让实例目录的写入变成未授权——`files` 管白名单、`instance.write` 管实例目录，两者取并集。
- 声明了 `files` 时，实例目录里的写入仍然可以通过 `instance.write` 放行；没有 `instance.write` 又不在 `files.write` 白名单里，才会 `Denied`。
- 逐文件取消 `CancelFile` 对三种基准都有效：实例相对路径按实例解析，绝对路径直接规范化，找不到就当作不在本批次里。


## API v7（历史版本）

v7 的能力没有单独成章，散在 v6 的后续小节里：

- 6.12 权限 v7：显式声明、风险分级、实例与日志接口；
- 6.13 实例与内容管理（v7.3）；
- 6.14 安全加固（v7.4，含「不声明 = 零权限」与签名覆盖权限清单）。

v8 继续兼容这些接口，v7 及更早的插件无需改代码即可加载。

> 示例代码只放在本仓库 `samples\DemoPlugin\`，不进插件 SDK：SDK 只带接口与文档，避免示例被当成模板复制进生产插件。

## API v13（当前版本）

v13 补齐了统计与监控类插件最常缺的三块数据：只读实例快照与详情、完整的游玩会话闭环（启动时间戳 + 退出时长/崩溃/报告路径），以及结构化的页面切换事件。

**新增权限**：无。`Host.Instances` 复用 `instance.read`；游玩会话与页面切换事件继续复用 `events`。v12 及更早的插件零改动即可加载；引用 v13 新接口的插件建议在 `plugin.json` 里声明 `"minApiVersion": 13`。

### 13.1 实例快照与详情：`Host.Instances`

`Host.Instances` 提供统一的只读实例视图（不创建目录、不写设置、不弹窗、不联网、不启动外部进程）：

```vb
' 列出全部实例（默认统计目录占用，60 秒缓存）；传 False 可跳过体积扫描
Dim All = Host.Instances.List()
For Each Inst In All
    Host.LogInfo($"{Inst.Name} | MC {Inst.MinecraftVersion} | Mod={Inst.ModCount} | {Inst.SizeBytes} B")
Next

' 获取单实例详情（含 Java 信息与路径）；不存在返回 Nothing
Dim Detail = Host.Instances.[Get]("1.21.4-Fabric")
If Detail IsNot Nothing Then
    Host.LogInfo($"Java {Detail.JavaVersion}（模式 {Detail.JavaMode}）")
End If

' 获取当前选中实例的详情；未选中返回 Nothing
Dim Current = Host.Instances.Current()
```

| 方法 | 签名 | 说明 |
| --- | --- | --- |
| `List` | `List()` / `List(IncludeSize As Boolean)` | 返回全部实例的 `PluginInstanceSummary` 快照；`IncludeSize = False` 时 `SizeBytes` 固定为 `-1` |
| `Get` | `[Get](Name As String)` / `[Get](Name As String, IncludeSize As Boolean)` | 按实例名（优先精确匹配，其次大小写不敏感）返回 `PluginInstanceDetail`；不存在返回 `Nothing` |
| `Current` | `Current()` / `Current(IncludeSize As Boolean)` | 返回当前选中实例的 `PluginInstanceDetail`；未选中返回 `Nothing` |

**`PluginInstanceSummary` 字段**

| 属性 | 类型 | 说明 |
| --- | --- | --- |
| `Name` | `String` | 实例名（版本文件夹名） |
| `Folder` | `String` | 所属 `.minecraft` 文件夹的显示名（不含完整路径） |
| `MinecraftVersion` | `String` | Minecraft 原版版本号（如 `"1.21.4"`）；无法识别时为 `""` |
| `VersionId` | `String` | 版本 JSON 中的原始 `id` |
| `Loaders` | `Dictionary(Of String, String)` | 已安装加载器与组件，小写键：`forge` / `neoforge` / `fabric` / `quilt` / `liteloader` / `optifine`；未知版本时值为 `""` |
| `Modable` | `Boolean` | 是否支持安装 Mod |
| `IsSelected` | `Boolean` | 是否为当前选中实例 |
| `IsIsolated` | `Boolean` | 是否启用版本隔离 |
| `ModCount` | `Integer` | `mods` 目录下的 `.jar` 数量（含 `.disabled` / `.old`） |
| `ResourcePackCount` | `Integer` | `resourcepacks` 目录下的 `.zip` 与非隐藏子目录数量 |
| `ShaderPackCount` | `Integer` | `shaderpacks` 目录下的 `.zip` 与非隐藏子目录数量 |
| `SizeBytes` | `Long` | **实例版本目录**占用字节数（非隔离实例不会把共享 `.minecraft` 重复计入）；`IncludeSize = False` 或无法访问时为 `-1` |
| `LastPlayedUtc` | `DateTime` | 最后游玩时间（UTC，`Kind = Utc`）：优先读启动时写入的 `PCL\Setup.ini` 的 `LastLaunchUtc`；对 v13 之前的历史隔离实例回退读取 `logs\latest.log` 的最后写入时间；未知时为 `DateTime.MinValue` |
| `ReleaseTime` | `Date` | 版本发布时间 |

**`PluginInstanceDetail` 额外字段**（继承自 `PluginInstanceSummary`）

| 属性 | 类型 | 说明 |
| --- | --- | --- |
| `InheritName` | `String` | 继承的父版本名（没有则为空） |
| `PathVersion` | `String` | 版本文件夹路径（以 `\` 结尾） |
| `PathIndie` | `String` | 实际游戏隔离目录路径（以 `\` 结尾） |
| `JavaVersion` | `String` | 按实例 Java 设置解析出的 Java 版本字符串（仅读取内存缓存与 `release` 文件，不启动 `java -version`）；无法确定时为 `""` |
| `JavaMajorVersion` | `Integer` | 解析到的 Java 主版本号（无法确定时为 `0`） |
| `JavaMode` | `String` | 选择模式：`"auto"` / `"range"` / `"instance-folder"` / `"forced"` |

- 权限：以上方法都需要 `instance.read`，未声明时抛 `UnauthorizedAccessException`。
- 体积统计采用迭代扫描并跳过符号链接/联接点（`ReparsePoint`），按实例目录缓存 **60 秒**；若实例非常大，可在后台线程调用，或在只需元数据时传 `IncludeSize = False`。

### 13.2 游玩会话闭环：`游戏启动后` 与 `游戏退出`

v13 为 `PluginLaunchInfo` 增加会话字段，并在 `游戏启动后` / `游戏退出` 事件尾部追加新参数，方便将一次启动与一次退出准确配对：

| 属性（`PluginLaunchInfo`） | 类型 | 说明 |
| --- | --- | --- |
| `SessionId` | `String` | 本次游玩会话的唯一标识（启动时生成） |
| `LaunchTimeUtc` | `DateTime` | 游戏进程实际启动时间（UTC，`Kind = Utc`） |
| `ExitTimeUtc` | `DateTime` | 游戏进程退出时间（UTC；未退出时为 `DateTime.MinValue`） |
| `ExitCode` | `Integer` | 进程退出码（未退出或无法取得时为 `-1`） |
| `DurationMs` | `Long` | 本次游玩持续时长（毫秒） |
| `Crashed` | `Boolean` | 是否检测到崩溃 |
| `CrashReportPath` | `String` | 检测到的崩溃报告路径（未崩溃或未找到时为空字符串） |

| 事件 | 完整签名（`PluginEvents.GetSignature` 返回值） |
| --- | --- |
| `游戏启动后` | `(info As PluginLaunchInfo, launchTimeUtc As DateTime)` |
| `游戏退出` | `(info As PluginLaunchInfo, exitCode As Integer, durationMs As Long, crashed As Boolean, crashReportPath As String)` |

```vb
' 新签名：直接拿到启动时间戳与退出会话结果
Host.Events.On("游戏启动后", Sub(Info As PluginLaunchInfo, LaunchTimeUtc As DateTime)
                               Host.LogInfo($"会话 {Info.SessionId} 开始：{LaunchTimeUtc:O}")
                           End Sub)

Host.Events.On("游戏退出", Sub(Info As PluginLaunchInfo, ExitCode As Integer, DurationMs As Long, Crashed As Boolean, CrashReportPath As String)
                             Host.LogInfo($"会话 {Info.SessionId} 结束：退出码={ExitCode} 时长={DurationMs}ms 崩溃={Crashed} 报告={CrashReportPath}")
                         End Sub)
```

- **修复行为**：旧版 `游戏退出` 在启动等待窗口出现后就提前触发，且在崩溃分支被跳过。v13 起改由进程监控器（`Watcher`）在游戏进程**真正退出或崩溃**时统一触发一次（启动后立刻取消也会补发一次退出事件）。
- **向后兼容**：只声明旧签名的 `On("游戏启动后", Sub(info) ...)`、`On("游戏退出", Sub(info, exitCode) ...)` 与托管接口 `IPclPluginLifecycle.OnGameExited(Info, ExitCode)` 继续正常收到前缀参数，且 `Info` 上同样带有完整的会话属性；`ModPlugin.RaiseGameExited(Info, ExitCode)` 双参数重载保留。

### 13.3 结构化页面切换：`PluginPageChangeInfo` 与 `Host.CurrentPage`

`页面切换` 在保留原有 `(page, subType)` 的同时，在尾部追加只读的 `PluginPageChangeInfo` 对象，方便统计各主页面与子页面的访问量：

| 属性（`PluginPageChangeInfo`，只读） | 类型 | 说明 |
| --- | --- | --- |
| `Page` | `Integer` | 主页面枚举值（对应 `FormMain.PageType`；`100–199` 为插件自定义页面） |
| `SubType` | `Integer` | 子页面枚举值（对应 `FormMain.PageSubType`；无子页面时为 `-1` 或 `0`） |
| `PageName` | `String` | 稳定页面标识，如 `"Launch"`、`"Download/Mod"`、`"Setup/UI"`、`"Other/About"`、`"InstanceSetup/Mod"`、`"Plugin:<id>/<pageId>"` |
| `Title` | `String` | 面向用户的页面标题，如 `"启动"`、`"下载 - 模组"`、`"版本设置 - 1.21.4"` |

| 入口 | 签名 |
| --- | --- |
| 事件 `页面切换` | `(page As Integer, subType As Integer, info As PluginPageChangeInfo)` |
| `Host.CurrentPage` | `ReadOnly Property CurrentPage As PluginPageChangeInfo` |
| `ModPlugin.ResolvePageChangeInfo` | `(Page As Integer, Optional SubType As Integer = -1, Optional TitleOverride As String = "") As PluginPageChangeInfo` |

```vb
Host.Events.On("页面切换", Sub(Page As Integer, SubType As Integer, Info As PluginPageChangeInfo)
                             Host.LogInfo($"访问页面：{Info.PageName}（{Info.Title}）[{Page}/{SubType}]")
                         End Sub)
```

- 左侧边栏切换子页面（下载 / 设置 / 更多 / 版本设置）时现在也会发出对应的 `页面切换` 事件。
- 旧签名 `On("页面切换", Sub(page As Integer, subType As Integer) ...)`、v5 `(String, String)` 与 `IPclPluginEvents.OnPageChanged(Page, SubType)` 继续正常工作。

**兼容性**

- v12 及更早插件零改动可用：不删除、不修改任何既有公开类型、方法或枚举值，不新增权限名（复用 `instance.read` 与 `events`）。
- 引用 v13 新类型/成员的插件建议声明 `"minApiVersion": 13`。

## API v12（历史版本）

3.13 / v12 把三件宿主早已在做、但插件看不到的事开放出来：HTTP 响应的完整内容、下载任务的统一视图、事件的编号与时间。

**新增权限**：无。单次请求继续用 `net`（仍受 `net.hosts` 白名单约束）；事件订阅继续用 `events`。v11 及更早的插件零改动即可加载；引用 v12 新接口的插件在 `plugin.json` 里声明 `"minApiVersion": 12`。

### 12.1 HTTP 响应层：`Host.HttpRequest`

`HttpGetString` 只能拿到正文，状态码、响应头与重定向后的地址都看不到。v12 新增两个重载，返回 `PluginHttpResponse`：

```vb
Dim R = Host.HttpRequest("https://example.com/api/status")
If R.StatusCode = 200 Then
    Host.LogInfo($"最终地址：{R.ResponseUrl}，长度 {R.Body.Length} 字节")
ElseIf R.StatusCode = 404 Then
    Host.Hint("资源不存在")
End If

' 带方法 / 请求头 / 请求体（沿用 PluginHttpOptions）
Dim R2 = Host.HttpRequest("https://example.com/api/update", New PluginHttpOptions With {
    .Method = "POST",
    .Body = "{""id"":""sodium""}",
    .ContentType = "application/json; charset=utf-8",
    .Headers = New Dictionary(Of String, String) From {{"Authorization", "Bearer " & token}}
})
Dim RetryAfter As String = ""
R2.Headers.TryGetValue("Retry-After", RetryAfter)
```

`PluginHttpResponse` 的成员（每次请求返回一个新对象）：

| 属性 | 类型 | 说明 |
| --- | --- | --- |
| `StatusCode` | `Integer` | 响应状态码；不会为 1xx，3xx 已由宿主跟随重定向（最终响应一般为 2xx / 4xx / 5xx） |
| `StatusDescription` | `String` | 状态原因短语；服务器未给出时为空字符串 |
| `ResponseUrl` | `String` | 最终响应的 URL（跟随重定向后的地址；未重定向时就是请求地址，相对重定向已解析为绝对地址） |
| `Headers` | `Dictionary(Of String, String)` | 响应头，名称不区分大小写；同名多值由 .NET 以 `", "` 连接（`Set-Cookie` 会被合并，不保证可逐条还原） |
| `Body` | `Byte()` | 响应体原始字节；无响应体时为空数组（永不为 `Nothing`） |
| `Text` | `String` | 按响应头 `Content-Type` 的 `charset` 解码的文本（缺省 UTF-8，无法识别 `charset` 时回退 UTF-8）；无响应体时为空字符串 |

**语义**

| 项 | 规则 |
| --- | --- |
| 权限 | 需要 `net`；无权限抛 `UnauthorizedAccessException`（与 `HttpGetString` 相同） |
| 主机白名单 | 沿用 `permissions.net.hosts` 与 `net.dynamic`：未列主机且非 `net = true` 抛 `UnauthorizedAccessException`；重定向的每一跳都重新校验 |
| 请求构造 | `Method` 只接受 `GET` / `HEAD` / `POST`（不区分大小写；空或空白按 `GET` 处理）；`Headers` 沿用 6.15 的校验（最多 20 个、名称 ≤64 字符、值 ≤1024 字符、禁用报文框架字段）；`POST` 时 `Body` 按 UTF-8 发送，`ContentType` 默认 `application/x-www-form-urlencoded; charset=utf-8`；`GET` / `HEAD` 忽略 `Body` |
| 重定向 | 最多 **5 跳**；`Location` 缺失或第 6 跳抛 `IOException`；`303` 一律改 `GET`，`301/302` 收到 `POST` 也降级为 `GET` 且不重发请求体，`307/308` 保留方法与请求体；`ResponseUrl` 为最终响应地址 |
| 跨主机请求头 | 自定义头只发给请求地址的初始主机；重定向到其它主机时不再发送，并在插件事件记录里留一条「自定义请求头未发送到 …」 |
| 响应体上限 | **8 MiB（8,388,608 字节）**：2xx/3xx 响应超出抛 `IOException`；4xx/5xx 读取至多 8 MiB，超出部分丢弃且不抛异常 |
| 4xx/5xx | **不抛异常**，照常返回 `PluginHttpResponse`：`StatusCode`、`StatusDescription`、`Headers`、`Body` / `Text`（可为空）与 `ResponseUrl` 照常填充 |
| 异常 | 无 `net` 权限 / 主机被拦 → `UnauthorizedAccessException`；空地址 / 非法 Method 或 Headers → `ArgumentException`；DNS / 连接 / 超时 / TLS 等网络失败 → `Net.WebException`；重定向超限、缺 `Location`、2xx 响应超 8 MiB → `IOException` |
| `HEAD` | 无响应体：`Body` 为空数组、`Text` 为空字符串；`Content-Length` 等响应头照常返回 |
| 线程 | 同步阻塞直到响应读完，不回调插件、不持有锁；可在任意线程调用（在 UI 线程调用会卡界面，请自行评估） |
| 返回 | 永不返回 `Nothing`；`Body` 为空数组、`Text` 为空字符串而非 `Nothing`；`Headers` 为不区分大小写的字典（键大小写以服务器发送为准） |

- `HttpGetString` / `HttpDownload` / `HttpDownloadResult` 的权限、白名单、重定向、上限、异常与返回值**完全不变**；`PluginHttpOptions` 字段也不变。（3.13.0 顺带修复：`HttpGetString` 读取响应末尾不完整的 UTF-8 多字节序列时，旧实现经 .NET Framework `StreamReader` 读取会丢掉尾部残缺字节、返回文本少字；现改为与 `HttpRequest.Text` 相同，先按字节读取再整体解码，残缺序列变为 U+FFFD。）
- 报错文案沿用既有约定：「响应超过 8 MB 上限，已中止」「重定向次数过多（超过 5 次）：…」；跨主机未发送请求头的提示写入事件记录（与 6.15 一致）。

### 12.2 下载可观测性：`Host.Downloads` 与下载事件

`Host.Downloads` 是所有插件共享的下载任务表，最多保留最近 **500** 条（优先保留未结束的任务）。它登记两类来源：

| 来源 | 枚举值 | 任务 ID | 说明 |
| --- | --- | --- | --- |
| 插件下载 | `PluginDownloadSource.Plugin = 0` | `dl-1`、`dl-2`… | 插件调用 `Host.DownloadFiles` 发起的下载批次 |
| 启动器内建下载 | `PluginDownloadSource.Launcher = 1` | `launcher-1`、`launcher-2`… | 名称包含「下载」或 `Download` 的顶层启动器下载（经宿主下载事件登记） |

**三个方法**

```vb
Dim Tasks = Host.Downloads.List()          ' 全部保留任务快照，按 StartTime 升序
For Each T In Tasks
    Host.LogInfo($"{T.Id} {T.Name} {T.State} {T.BytesReceived}/{T.TotalBytes}")
Next

Dim One = Host.Downloads.[Get]("dl-1")     ' 按 ID 查询（不区分大小写）；不存在返回 Nothing
If One IsNot Nothing AndAlso One.State = PluginDownloadState.Running Then
    Dim Sent = Host.Downloads.Cancel(One.Id)   ' 请求取消；不等待收尾
End If
```

| 方法 | 签名 | 说明 |
| --- | --- | --- |
| `List` | `Public Function List() As List(Of PluginDownloadTaskInfo)` | 全部保留中的任务快照（最多 500 条），按 `StartTime` 升序；`StartTime` 相同按 `Id` 序数升序 |
| `Get` | `Public Function [Get](Id As String) As PluginDownloadTaskInfo` | 按 ID 查询（调用写法 `Host.Downloads.[Get](id)`），ID 不区分大小写；不存在返回 `Nothing` |
| `Cancel` | `Public Function Cancel(Id As String) As Boolean` | 向任务发出取消请求：`True` = 已发出取消请求；`False` = 不存在、已结束、来源为内建下载或任务句柄尚未就绪；不等待收尾 |

**任务快照 `PluginDownloadTaskInfo`**（是读到时拷贝出的副本，修改它不会影响任务表）

| 属性 | 类型 | 说明 |
| --- | --- | --- |
| `Id` | `String` | 任务 ID：插件下载 `"dl-N"`、内建下载 `"launcher-N"`；进程内只增不减 |
| `Source` | `PluginDownloadSource` | 任务来源：`Plugin = 0` / `Launcher = 1` |
| `Name` | `String` | 任务标题：插件下载为 `DownloadFiles` 的批次标题（如「插件下载：1 个文件」），内建下载为加载器名称 |
| `State` | `PluginDownloadState` | `Pending = 0`（已登记、尚未开始，极短状态）、`Running = 1`、`Completed = 2`、`Canceled = 3`、`Failed = 4` |
| `BytesReceived` | `Long` | 已接收字节数；`Launcher` 来源不统计，恒为 `0` |
| `TotalBytes` | `Long` | 总字节数（所有文件大小已知时为总和；未知时为 `-1`）；`Launcher` 来源恒为 `-1` |
| `StartTime` | `DateTime` | 开始时间（UTC，`Kind = Utc`）；`Pending` 时为登记时间，`Running` 时为实际开始时间 |
| `FinishTime` | `DateTime` | 结束时间（UTC，`Kind = Utc`）；未结束时为 `DateTime.MinValue` |
| `[Error]` | `String` | 错误信息或失败原因；无错误为空字符串，取消时为 `"已取消"` |
| `PluginId` | `String` | 发起下载的插件 ID；仅 `Source = Plugin` 时非空，`Launcher` 来源为空字符串 |

**事件载荷补全与 `下载进度`**

`下载开始` 与 `下载完成` 的旧参数位置和顺序不变，新参数追加在后面。只声明旧签名的处理器（如 `Sub(Target As String)`）照常收到前几个参数并继续执行；声明了更多参数而事件参数不够的处理器仍按原方式失败并记日志。

| 事件 | 完整签名（`PluginEvents.GetSignature` 返回值） |
| --- | --- |
| `下载开始` | `(target As String, taskId As String, source As String, name As String)` |
| `下载完成` | `(target As String, success As Boolean, taskId As String, source As String, name As String, bytesReceived As Long, totalBytes As Long, error As String)` |
| `下载进度` | `(taskId As String, name As String, bytesReceived As Long, totalBytes As Long, state As String)` |

```vb
' 旧签名：只声明第一个参数，照常工作
Host.Events.On("下载开始", Sub(Target As String)
                               Host.LogInfo("开始：" & Target)
                           End Sub)

' 新签名：接收全部字段（参数名可自定，类型与顺序须一致）
Host.Events.On("下载完成", Sub(Target As String, Success As Boolean, TaskId As String, Source As String, Name As String, BytesReceived As Long, TotalBytes As Long, ErrorText As String)
                              Host.LogInfo($"{TaskId}（{Source}）成功={Success} {BytesReceived}/{TotalBytes} {ErrorText}")
                          End Sub)

Host.Events.On("下载进度", Sub(TaskId As String, Name As String, BytesReceived As Long, TotalBytes As Long, State As String)
                              ' State："Running" / "Completed" / "Canceled" / "Failed"
                              If State = "Completed" Then Host.LogInfo("下载完成：" & Name)
                          End Sub)
```

- `source` 取值固定字符串 `"plugin"` / `"launcher"`；`taskId` 为 `"dl-N"` / `"launcher-N"`；`name` 是任务标题；`bytesReceived` / `totalBytes` / `error` 取事件发生瞬间任务记录的快照，`totalBytes` 未知为 `-1`，`Launcher` 来源为 `0` / `-1` / 失败原因或空字符串。
- `下载进度` 只对 `Source = Plugin` 的下载任务发出（内建下载没有字节统计，不发）。同一任务相邻两次事件间隔 **≥ 500 毫秒**（每个任务首次进度与终态不受节流限制）；任务进入终态时**必定**再发一次 `state = "Completed"` / `"Canceled"` / `"Failed"` 的终态事件（先更新记录再入队事件）。
- `state` 取值 `"Running"` / `"Completed"` / `"Canceled"` / `"Failed"`（与 `PluginDownloadState` 枚举名一致）。
- 旧路径的 `下载完成` 由内部加载器在下载结束时触发，可能**早于**终态 `下载进度` 入队；订阅方不要依赖二者的相对先后，各自 `EventId` 单调递增（见 12.3）。
- 事件常量：`PluginEvents.DownloadStarted`（`"下载开始"`）、`PluginEvents.DownloadFinished`（`"下载完成"`）、`PluginEvents.DownloadProgress`（`"下载进度"`）；`PluginEvents.All()` 现为 16 个事件（`DownloadProgress` 紧跟 `DownloadFinished` 之后）。

**范围裁剪（避免误解）**

- 启动器内建下载只跟踪**顶层**任务，来源是宿主既有的下载开始/结束事件流；只记录任务 ID、名称、状态、开始/结束时间，**不提供字节统计**（`BytesReceived = 0`、`TotalBytes = -1`），**不支持 `Cancel`**（恒返回 `False`）。
- 取消等原因导致收不到结束事件的内建下载，记录会保持 `Running`，**6 小时**后由 `List` / `Get` / `Cancel` 的刷新逻辑标记为 `Failed`，错误信息为「启动器内建下载超时：6 小时内未收到完成事件（可能已被取消）」；内建下载失败时为「启动器内建下载失败」。
- 插件旧下载路径内部自建的加载器（标题固定以 `插件下载：` 开头）**不**重复登记为 `Launcher` 任务，只产生 `dl-N` 插件任务。
- `HttpGetString` / `HttpDownload` / `HttpRequest` 这类单次 HTTP 调用**不**进入 `Host.Downloads`；任务表只登记 `DownloadFiles` 批次与上述内建下载事件。
- 插件任务与内建下载合计最多保留 500 条（优先保留 `Pending` / `Running`）。

### 12.3 事件时间与顺序

v12 起，宿主发布的事件（`启动器就绪`、`游戏启动后`、`下载开始`、`下载完成`、`下载进度` 等）统一进入专用后台线程 **`PCL-PluginEvents`**（`IsBackground = True`），按入队顺序（FIFO）逐个投递：

- 同一个插件收到的事件严格按发布（入队）顺序执行；前一个事件的所有处理器（`OnEnvelope` 与旧式 `On`）执行完才处理下一个。
- 处理器不再在触发线程 / UI 线程上执行；需要操作界面时请在处理器里用 `Host.RunInUi(...)` 或切回 UI 线程。
- 处理器慢会拖慢后续宿主事件（单线程 FIFO 的代价）；**不要**在事件处理器里同步等待另一个宿主事件（会自锁或超时），也不要在处理器里做长时间阻塞。
- 处理器抛出的异常照旧被隔离并记入日志（计入插件熔断），不影响其它插件与启动器。
- `Host.Events.Emit`（插件自己触发的事件）**仍然同步**在调用线程执行并返回成功执行的处理器数；`EmitAsync` 仍在线程池上执行、不保序。插件事件与宿主事件共用同一个 `EventId` 计数器（统一在发布锁内取号），但插件事件不进宿主队列，所以它的编号可能落在两个已入队、尚未投递的宿主事件之间——跨「宿主事件 / 插件事件」这两类时，投递先后不按 `EventId` 保证。
- 宿主侧 `EmitPluginEvent` 现在返回入队的订阅数（不再代表同步执行数）。

**带元数据的订阅：`OnEnvelope`**

```vb
Host.Events.OnEnvelope("游戏启动后", Sub(Env As PluginEventEnvelope)
                                        Host.LogInfo($"#{Env.EventId} {Env.EventName} @ {Env.TimeUtc:O}，参数 {Env.Args.Length} 个")
                                    End Sub)

Host.Events.OnEnvelope("关闭前", Sub(Env As PluginEventEnvelope)
                                      Host.LogInfo("即将关闭")
                                  End Sub, Priority:=10, OnlyOnce:=True)
```

| 成员 | 说明 |
| --- | --- |
| `PluginEventEnvelope.EventId` | 全局单调递增的事件编号（`Long`，从 1 开始；宿主事件与插件事件共用同一计数器，统一在发布锁内取号；宿主事件的编号递增顺序与投递顺序一致） |
| `PluginEventEnvelope.EventName` | 事件名（与订阅时使用的名字一致） |
| `PluginEventEnvelope.TimeUtc` | 事件发生时间（UTC，`Kind = Utc`；在入队时生成，不早于事件产生时刻，不保证等于处理时刻） |
| `PluginEventEnvelope.Args` | 事件参数（`Object()`，按位置）；旧式 `On` 处理器收到的是它的前 N 个参数 |
| `PluginEventHandler` | 处理器委托：`Sub(Envelope As PluginEventEnvelope)`，通过 `Host.Events.OnEnvelope` 订阅 |

- 签名：`Public Sub OnEnvelope(EventName As String, Handler As PluginEventHandler, Optional Priority As Integer = 0, Optional OnlyOnce As Boolean = False)`；需要 `events` 权限（没有权限时订阅被拒绝并记事件）。
- 优先级数字大的先执行（同优先级保持订阅顺序）；`OnlyOnce` 在捕获快照时即被认领并移除（同一次事件被连续或并发发布多次也只执行一次）；`Off` 可按同一个处理器委托退订。
- 没有订阅者的总线在发布瞬间不入队；处理器快照在发布入队时捕获，之后退订不影响已排队事件，之后新增的订阅者也不会收到已排队事件（`OnlyOnce` 在捕获快照时认领并移除，不会因为两次发布都拿到旧快照而执行两次）。
- **旧式 `On(name, handler)` 的处理器仍然工作**：处理器声明了几个参数就传前几个（非 `ParamArray`），所以旧事件追加参数后，只声明旧签名的处理器照常运行；声明了更多参数而事件参数不够的处理器仍按原方式失败并记日志。`OnEnvelope` 处理器总是收到完整信封。
- 托管接口 `IPclPluginEvents` / `IPclPluginLifecycle` / `IPclPluginLink` / `IPclPluginClosing` 的回调线程与时机**不变**（仍在原触发线程同步执行），不受后台投递影响。
- 后台线程由首次有订阅者的事件发布时惰性启动，进程生命周期内不退出。
- 无订阅者的事件照常分配 `EventId` 并递增，`EmitPluginEvent` 返回 0、不入队。

**兼容性**

- v11 及更早插件零改动可用：不删除、不修改任何既有公开类型、属性、方法、枚举值、事件常量值、事件委托签名；不新增权限名（复用 `net` 与 `events`）。
- 有意的行为更新：`Host.Events.On` 订阅的宿主事件改为在后台线程 `PCL-PluginEvents` 上按 FIFO 投递（见上）；`下载开始` / `下载完成` 参数扩展（旧处理器按声明参数个数收到前缀参数）；`PluginEvents.GetSignature("下载开始" / "下载完成")` 返回新的完整签名，`PluginEvents.All()` 增加 `下载进度`（共 16 个）。
- 引用 v12 API 的插件声明 `minApiVersion = 12`；`minApiVersion <= 11` 的旧插件继续加载并按旧行为运行。

## API v11（历史版本）

3.11 / v11 把「整合包安装」补成完整能力：装进已有实例、装远程包、装 Quilt 包，并且任务结束能被发起方准确感知。

**新增权限**：无。`modpack.install` 覆盖全部整合包安装；`net` 与 `instance.read` / `instance.write` 的用法不变。

| 能力 | 用法 |
| --- | --- |
| 任务完成事件 | `AddHandler Task.Completed, Sub(R) … End Sub`，`R` 是 `PluginModpackResult`；晚订阅会立即补发，在任务线程上执行 |
| 可选文件 | `InspectModpack(...).OptionalFiles` 取清单，`PluginModpackOptions.OptionalFiles` 指定要装的键 |
| 装进已有实例 | `PluginModpackOptions.TargetInstance = "现有实例名"`，被覆盖的路径由 `PluginModpackResult.Conflicts` 报告 |
| 远程整合包 | `InstallModpack("https://…/pack.mrpack", …)`，主机须在 `net.hosts`；`PluginModpackOptions.Http` 可带请求头 |
| Quilt 整合包 | Modrinth 依赖里写 `quilt-loader` 的包会安装对应 Quilt 版本并新建 `quilt-loader-<版本>-<MC>` 实例；CurseForge 包的 `quilt-…` 加载器 id 同样识别 |

```vb
Dim Task = Host.InstallModpack("https://example.com/packs/a.mrpack", New PluginModpackOptions With {
    .InstanceName = "社群服",
    .TargetInstance = "",          ' 留空 = 新建；填已有实例名 = 覆盖升级
    .OptionalFiles = New List(Of String) From {"mods/optional-a.jar"},
    .Http = New PluginHttpOptions With {
        .Headers = New Dictionary(Of String, String) From {{"Authorization", "Bearer xxx"}}
    }
})
AddHandler Task.Completed, Sub(R)
    Dim Mine = DirectCast(R, PluginModpackResult)
    Host.LogInfo($"成功={Mine.Success}，覆盖 {Mine.Conflicts.Count} 个文件")
End Sub
Task.Wait()
```

- 全局广播 `IPclPluginModpack.OnModpackInstalled` 仍会调用（兼容旧插件），但 3.11 起建议改用任务事件，避免收到不属于自己的安装结果。
- 插件发起的安装会串行执行：同一时刻只跑一个，后到的在任务列表里排队。
- Quilt 安装只走官方 Quilt Meta（`meta.quiltmc.org`），没有 bmclapi 镜像；版本号形如 `0.26.4`，实例图标沿用 Fabric 的。

## API v10（历史版本）

v10 把「往实例里写文件」和「批量下载到实例」做成宿主能力：插件只要给一份清单（地址 + 相对路径 + 期望 SHA-1），并发、重试、进度、取消、校验都由启动器负责，进度会出现在「任务管理」里。

**新增权限**：无。写实例用 `instance.write`（v9.1 起必需），下载用 `net`（受 `net.hosts` 白名单约束）。

```vb
' instance.write：写到当前实例里（路径相对实例根，不允许 .. 或绝对路径）
Dim Ok = Host.WriteInstanceFile("config\mypack.toml", "[settings]`r`nkey = 1", Overwrite:=True)

' net + instance.write：批量下载，返回任务句柄
Dim Files = New List(Of PluginDownloadRequest) From {
    New PluginDownloadRequest With {.Url = "https://example.com/a.jar", .RelativePath = "mods\a.jar", .Sha1 = "…40 位…", .Size = 123456},
    New PluginDownloadRequest With {.Url = "https://example.com/b.json", .RelativePath = "config\b.json"}
}
Dim Task = Host.DownloadFiles(Files, New PluginDownloadOptions With {.Overwrite = True, .TotalLimitBytes = 512L * 1024 * 1024})
Task.Wait()
For Each R In Host.LastDownloadResults
    Host.LogInfo($"{R.RelativePath} → {R.Status}（{R.Bytes} B）{R.Message}")
Next

' 也可以不听进度、只在结束时收事件
Public Sub OnDownloadsFinished(Results As List(Of PluginDownloadItemResult)) Implements IPclPluginDownloads.OnDownloadsFinished
    Host.LogInfo($"完成 {Results.Where(Function(r) r.Status = "Ok").Count()} 个")
End Sub
```

**逐条状态**

| Status | 含义 |
| --- | --- |
| `Ok` | 已下载并（若给了 SHA-1）校验通过 |
| `HashMismatch` | 内容与请求的 SHA-1 不符，文件已被丢弃 |
| `Denied` | 主机不在 `net.hosts`，或路径越出实例目录 |
| `TooLarge` | 超过 `TotalLimitBytes`、单次调用 16 GiB 宿主硬上限或单文件上限 |
| `Skipped` | `Overwrite=False` 且目标已存在 |
| `Failed` / `Canceled` | 网络或磁盘失败；用户取消 |

**导出整合包（v10）**

```vb
Host.ExportModpack("我的整合包", "1.0.0", "PCL/Export/pack.mrpack")
Host.ExportModpack("仅 mods", "1.0.0", "PCL/Export/mods-only.mrpack", New List(Of String) From {"mods"})
```

- 目标路径相对实例根目录，需要 `modpack.export` 权限；返回是否生成了文件。
- 第五个参数选格式：`"modrinth"`（默认，`.mrpack`）、`"curseforge"`（`manifest.json`）、`"zip"`（纯压缩包，不带清单）。
- 前两种都是 overrides-only：所有内容放在 `overrides/`，`files` 留空，**不联网匹配**平台的项目 ID；`zip` 直接把目录打进压缩包。
- 回读自检：`Host.InspectModpack` 对 `.mrpack` 返回 `Modrinth`、对 CurseForge 包返回 `CurseForge`、对纯 zip 返回 `Archive`（无版本信息）。
- 默认打包 `mods` / `config` / `defaultconfigs` / `resourcepacks` / `shaderpacks` / `scripts`；第四个参数可覆盖。
- 取值约定：`Format` 为小写 `curseforge` / `modrinth` / `hmcl` / `mmc` / `mcbbs` / `launcher` / `archive`；`Loader` 为小写 `forge` / `fabric` / `quilt` 或空（NeoForge 归入 `forge`），不要按显示名比较。
- 导入自检：导出后可以直接把路径交给 `Host.InspectModpack`，应返回 `Format = modrinth`（小写枚举值）、名称版本与你传入的一致。
**下载源（v10）**

```vb
Dim Preferred = Host.ResolveDownloadUrl("https://libraries.minecraft.net/com/example/a.jar")
' 官方优先时原样返回；镜像优先时给出 bmclapi 等价地址。认不出的地址原样返回。
Dim OfficialFirst As Boolean = Host.PreferOfficialSource
```
**逐文件进度与启动同步（v10.1）**

想让界面跟着下载动，插件类再实现两个可选接口：

```vb
Public Class MyPlugin
    Implements IPclPlugin
    Implements IPclPluginDownloadProgress
    Implements IPclPluginServerSync

    Public Sub OnDownloadProgress(Item As PluginDownloadFileProgress) Implements IPclPluginDownloadProgress.OnDownloadProgress
        'Item.RelativePath / State / BytesReceived / TotalBytes / Progress
        'State：Waiting（排队）、Downloading、Finished、Failed、Canceled
        If Item.State = "Downloading" Then UpdateBar(Item.Progress)
    End Sub

    Public Sub OnBeforeLaunch(Info As PluginLaunchInfo) Implements IPclPluginServerSync.OnBeforeLaunch
        '开服前：补齐缺失文件、校验配置——这里还能改实例里的文件
    End Sub

    Public Sub OnAfterLaunch(Info As PluginLaunchInfo) Implements IPclPluginServerSync.OnAfterLaunch
        '进程已起：Info.ProcessId 可用，适合记录状态或上报
    End Sub
End Class
```

- 进度只在**状态或字节数变化**时回调，不用自己节流；一次 `DownloadFiles` 结束还会给每个进过队列的文件补一次终态。
- 两个同步钩子跑在独立任务上：`OnBeforeLaunch` 最多等 **15 秒**、`OnAfterLaunch` 最多等 **5 秒**；超时只记一条事件与日志，不阻塞启动。
- 想改 JVM / 游戏参数仍然用 `IPclPluginEvents.OnGameLaunching` 的 `ExtraJvmArgs` / `ExtraGameArgs`；同步钩子只管文件与状态。
- 没实现这两个接口的插件不受影响，`DownloadFiles` 的行为与 v10.0 完全一致。

**多镜像回退与下载上限（v10.2）**

```vb
Dim Files = New List(Of PluginDownloadRequest) From {
    New PluginDownloadRequest With {
        .Url = "https://example.com/a.jar",
        .AltUrls = New List(Of String) From {"https://mirror1.example.com/a.jar", "https://mirror2.example.com/a.jar"},
        .RelativePath = "mods\a.jar", .Sha1 = "…40 位…", .Size = 123456}
}
```

- `AltUrls` 是有序备用地址：按 `Url` → `AltUrls` 顺序逐源尝试，所有源共享同一个目标路径与期望 SHA-1。
- 每个文件最多尝试 **3 次**（含第一次）。第一轮每个源各试一次；5xx / 408 / 429 / 连接失败这类可重试错误，若预算还有剩才在第二轮重试该源；源多于 3 个时按顺序只走到预算用完为止。
- 404 / 410 / 其它确定性 4xx 与 SHA-1 不符**只换下一个源**，绝不对同一源重试；`TooLarge` / `Denied` / 用户取消立即终止。
- `AltUrls` 只在 `Sha1` 非空时生效：没有 SHA-1 就无法判断换源后是不是同一份文件，此时备用源被忽略（只下 `Url`）。
- 全源失败仍返回 `Failed`，`Message` 里按「源N（主机/路径）：原因」拼接逐源诊断；所有源都 SHA-1 不符时返回 `HashMismatch`。没有新增状态枚举。
- **宿主硬上限 16 GiB**（17,179,869,184 字节）：`TotalLimitBytes` 超过它就整批在联网前报 `TooLarge`，不会静默夹到上限；`0` 表示不额外设限，有效上限仍是 16 GiB。按**实际接收字节**计量（含换源与校验后丢弃的字节），恰好等于上限允许，多 1 字节即 `TooLarge`。
- 启用 `AltUrls` 时进度用候选文件的字节高水位（换源不清零、不回退），只有 SHA-1 校验通过且文件提交到目标位置后才报 `Finished` / 100%；`Size` 未知或失真时不伪造百分比。
- 不设 `AltUrls` 的单 URL 调用与 3.10.2 行为完全一致，唯一例外是超过 16 GiB 会得到 `TooLarge`。

**插件加载与 OnLoad 超时（v10.3）**

- 插件扫描完成后，DLL 加载与 `OnLoad` 改在后台线程执行；插件页立即显示，加载期间给出「正在后台加载插件…」占位提示，全部加载完自动刷新（`ModPlugin.PluginsLoaded` 事件）。在插件页勾选启用时也走后台加载，卡片可能先显示「已启用」、加载完再刷新成「已启用并加载」。
- 因为加载是异步的，`OnLauncherReady` 改为「插件全部加载完（或超时跳过）之后」触发，可能晚于启动器窗口出现；依赖它的初始化逻辑不要假设它一定在第一次绘制前执行。
- `OnLoad` 最多等 **10 秒**。超时只会跳过该插件，并在插件卡片与日志里写明原因（可重启启动器重试），不会再卡住界面或启动流程；`OnUnload` 仍在卸载时同步调用。
- `OnLoad` 已经**不在 UI 线程**：不要在里面直接创建或修改 WPF 控件。页面/卡片/状态栏继续用 `IPclPluginUi.GetPages` 等返回的描述对象，让宿主在 UI 线程构建；确实要碰界面时用 `Host.RunInUi(Sub() ...)` 或 `RunInUiWait`。
- `Host.Log` / `Host.LogInfo` / `Host.Hint` 可从任意线程调用；`Host.Message` 会自动切回 UI 线程再弹窗。
- 加载期间宿主不会重建标题栏入口（避免重置用户正在点击的导航按钮）；插件入口统一在加载收尾时刷新，所以刚加载完的入口可能比插件卡片晚一两百毫秒出现。
- 不要在 `OnLoad` 里做长时间阻塞、等网络或等用户操作。超时后宿主不再等待，但线程本身无法强杀，耗时工作请自己起后台任务并把状态回报到日志或插件页。

**插件并行加载（v10.4）**

- 插件加载按依赖分层并行：同一层内最多 **4 个**插件同时执行 DLL 加载与 `OnLoad`；互不依赖的插件不再一个接一个排队。
- 依赖关系不变：`plugin.json` 的 `dependencies` 仍然先加载被依赖者；**下一层要等上一层全部结束**（成功 / 失败 / 超时跳过）后才开始。
- 每个插件的 `OnLoad` 仍然最多等 **10 秒**，超时只跳过该插件。并行缩短的是总等待时间，不改变单个插件的超时语义。
- 启动等待从「所有插件耗时之和」降到「依赖链上各层最长耗时之和」；插件之间没有依赖时收益最大。
- 同层并行时日志里各插件 `OnLoad` 的开始/结束顺序不固定——不要假设「别的插件已经加载完」；确实有先后要求就用 `dependencies` 声明，而不是靠加载顺序碰运气。
- 并行加载期间界面照常可用；`PluginsLoaded` 与 `OnLauncherReady` 仍然在所有层结束后才触发。

**断点续传与逐文件取消（v10.5）**

```vb
Dim Opts = New PluginDownloadOptions With {.[Resume] = True}
Dim Handle = Host.DownloadFiles(Files, Opts)
' 之后可以只取消其中一个文件
Handle.CancelFile("mods\a.jar")
```

- `Resume` 默认 `False`。设为 `True` 后，没下完的文件保留在 `<目标路径>.pcldownload`；下次对同一目标再调用 `DownloadFiles`（仍开 `Resume`）时，按已有字节发 `Range` 从断点继续。
- 只接受 `206` 且 `Content-Range` 起点等于已有字节数、总长等于 `Size` 的响应；服务器返回 `200`（忽略范围）、`416`、或 `Content-Range` 对不上时，自动丢弃半截文件、在同一次尝试内从头重下。
- 预算按「已有临时字节 + 本次实际接收字节」计算，超过上限仍报 `TooLarge`；`Size` 未知（0）或临时文件已达到/超过 `Size` 时不续传，直接丢弃重下。
- 续传完成后仍以 SHA-1 终裁；取消、断线、5xx 等可恢复失败会保留 `.pcldownload`，确定性 4xx 与 SHA-1 不符会删除临时文件。
- `PluginTaskHandle.CancelFile(RelativePath)` 只取消一个文件：排队中的直接跳过、不联网也不消耗尝试预算；正在下载的立即中断并返回 `Canceled`（消息「已按请求取消该文件」），同批其它文件继续。路径不在本批或文件已结束返回 `False`。
- 逐文件取消只在多源/续传的顺序下载路径可用（`AltUrls` 非空或 `Resume=True`）；旧的单 URL 下载路径不支持，`CancelFile` 返回 `False`。
**规则**

- `RelativePath` 一律相对实例根目录，`..`、`\`/`/` 开头、盘符都会被拒绝（抛 `UnauthorizedAccessException`）。
- 下载走启动器自己的网络栈（与「下载」页同一套镜像与重试策略），不是插件自己开线程。
- 同一 URL 出现多次时只下一次；结果仍按请求逐条给出。
- 不想让宿主替你校验就留空 `Sha1`（此时只看文件是否落地）。
- 需要逐字节控制、或要写到实例以外的地方，继续用 `HttpDownload`（串行、无进度）。

## API v9（历史版本）

v9 只加一件事：**整合包**。插件可以只读识别一个整合包文件，也可以把它装成一个新实例；安装走「任务管理」，可看进度、可取消，结束后广播事件。

**新增权限**

| 权限 | 风险 | 说明 |
| --- | --- | --- |
| `modpack.install` | **中** | 安装整合包（会新建一个游戏实例并写入大量文件） |

识别用老的 `instance.read`，不需要新权限。

**新接口**

```vb
' instance.read：只读识别（不解压、不联网，几十毫秒）
Dim Info = Host.InspectModpack("D:\packs\MyPack.mrpack")
If Info IsNot Nothing Then
    Host.LogInfo($"{Info.Format} · {Info.Name} {Info.Version} · MC {Info.MinecraftVersion} · {Info.Loader} {Info.LoaderVersion} · {Info.FileCount} 个文件（{Info.OptionalCount} 个可选）")
    If Not Info.CanInstallSilently Then Host.Hint("这个包要手动选目录，请用「下载 → 安装整合包」")
End If

' modpack.install（中风险）：装成一个新实例，返回任务句柄
Dim Task = Host.InstallModpack("D:\packs\MyPack.mrpack", New PluginModpackOptions With {.InstanceName = "我的整合包"})
Task.ProgressChanged += Sub(P) Host.LogInfo($"安装进度 {P:P0}")
Task.Wait()   ' 不想阻塞可以不等，结果通过事件回调

' 3.10.15：先看可选清单，挑要装的再装（OptionalFiles 传 Key）
For Each Item In Info.OptionalFiles
    Host.LogInfo($"{Item.Key} · {Item.Name}" & If(Item.Target = "", "", " → " & Item.Target))
Next
Dim Chosen As New List(Of String) From {Info.OptionalFiles(0).Key}
Host.InstallModpack("D:\packs\MyPack.mrpack",
                    New PluginModpackOptions With {.InstanceName = "我的整合包", .OptionalFiles = Chosen})

' 3.11：直接给下载地址（缓存到插件数据目录的 modpack-cache，同一地址第二次调用复用）
Host.InstallModpack("https://mirror.example.com/packs/MyPack.mrpack",
                    New PluginModpackOptions With {
                        .InstanceName = "远程整合包",
                        .Http = New PluginHttpOptions With {.Headers = AuthHeaders()}
                    })

' 安装结束（成功 / 失败 / 取消都会来）
Public Sub OnModpackInstalled(Result As PluginModpackResult) Implements IPclPluginModpack.OnModpackInstalled
    If Result.Success Then
        Host.Hint($"已装好：{Result.InstanceName}")
    Else
        Host.LogError($"安装失败：{Result.Message}")
    End If
End Sub

' 3.11 起更推荐：只订阅自己这次任务的完成事件，不会被别的插件的安装打扰
Dim H2 = Host.InstallModpack("D:\packs\MyPack.mrpack",
                             New PluginModpackOptions With {.InstanceName = "我的整合包"})
AddHandler H2.Completed, Sub(R)
                                Dim Mine = DirectCast(R, PluginModpackResult)
                                Host.Hint(If(Mine.Success, "装好了：" & Mine.InstanceName, "失败：" & Mine.Message))
                            End Sub
```

**任务完成事件（3.11）**

- 每个 `PluginTaskHandle` 都有 `Completed` 事件：任务结束（成功、失败、取消）时触发一次，参数是任务结果——整合包安装给 `PluginModpackResult`，`DownloadFiles` 给 `List(Of PluginDownloadItemResult)`。
- 同时新增 `Result`（结果对象，未结束时为 `Nothing`）与 `IsCompleted`。晚于任务结束才订阅也会立刻补发缓存的结果，不会漏。
- 回调在任务线程上跑，异常会被记日志、不影响其它订阅者；`Wait()` 仍然会抛任务失败时记录的异常。
- 全局广播 `IPclPluginModpack.OnModpackInstalled` 保留一版做兼容，但它会把**所有**插件的安装结果发给**每个**实现者；新代码请用句柄的 `Completed`。
- 插件发起的整合包安装会排队执行：同一时间只跑一个，第二个等第一个结束，不会两个任务交叉写同一个实例目录。

**断点续传与逐文件取消（v10.5）**

```vb
Dim Opts = New PluginDownloadOptions With {.[Resume] = True}
Dim Handle = Host.DownloadFiles(Files, Opts)
' 之后可以只取消其中一个文件
Handle.CancelFile("mods\a.jar")
```

- `Resume` 默认 `False`。设为 `True` 后，没下完的文件保留在 `<目标路径>.pcldownload`；下次对同一目标再调用 `DownloadFiles`（仍开 `Resume`）时，按已有字节发 `Range` 从断点继续。
- 只接受 `206` 且 `Content-Range` 起点等于已有字节数、总长等于 `Size` 的响应；服务器返回 `200`（忽略范围）、`416`、或 `Content-Range` 对不上时，自动丢弃半截文件、在同一次尝试内从头重下。
- 预算按「已有临时字节 + 本次实际接收字节」计算，超过上限仍报 `TooLarge`；`Size` 未知（0）或临时文件已达到/超过 `Size` 时不续传，直接丢弃重下。
- 续传完成后仍以 SHA-1 终裁；取消、断线、5xx 等可恢复失败会保留 `.pcldownload`，确定性 4xx 与 SHA-1 不符会删除临时文件。
- `PluginTaskHandle.CancelFile(RelativePath)` 只取消一个文件：排队中的直接跳过、不联网也不消耗尝试预算；正在下载的立即中断并返回 `Canceled`（消息「已按请求取消该文件」），同批其它文件继续。路径不在本批或文件已结束返回 `False`。
- 逐文件取消只在多源/续传的顺序下载路径可用（`AltUrls` 非空或 `Resume=True`）；旧的单 URL 下载路径不支持，`CancelFile` 返回 `False`。
**规则**

- 支持的格式：CurseForge（`manifest.json`）、Modrinth（`modrinth.index.json`）、MultiMC（`mmc-pack.json`）、HMCL（`modpack.json`）、MCBBS（`mcbbs.packmeta`），以及普通压缩包。
- `InspectModpack` 认不出或文件不存在时返回 `Nothing`，不抛异常；字段全部来自包内描述文件，没有的留空。
- `CanInstallSilently` 为 `False` 的包（带启动器的包、只有压缩层级的包）**不能**静默安装——它们需要用户选一个空目录；`InstallModpack` 会立刻失败并给出提示，别硬试。
- `InstallModpack` 会新建实例、写入文件并刷新下载页；它**不会**自动启动游戏，要启动请另外调用 `LaunchGame()`（需要 `launch`）。
- 重名会自动加 `(2)`、`(3)`；也可以自己传 `InstanceName`，非法字符会被替换成 `_`。
- 安装期间启动器自己的界面不受影响，进度同时出现在「任务管理」里；`Task.Cancel()` 会中止并清理未完成的步骤。
- **可选内容默认不装，3.10.15 起可以指定**：`Info.OptionalFiles` 给出清单（CurseForge 的 `Required=false` 条目、Modrinth 里 `env.client = "optional"` 的文件），把想装的 `Key` 放进 `PluginModpackOptions.OptionalFiles` 即可；留空（默认）仍然一个都不装，传 `Nothing` 也等于留空。想装的键不在清单里会被静默忽略，不会让整次安装失败。
- 清单里的 `Key` 是稳定标识：CurseForge 用 `fileID`（字符串形式），Modrinth 用包内声明路径（如 `mods/foo.jar`）；`Name` 只用于展示，`Target` 是 Modrinth 的落点，CurseForge 留空（装到哪个目录由文件类型决定）。
- **失败会清理本次新建的实例**：安装失败或取消时，本次新出现的 `versions\<名字>` 会被删掉；安装前就存在的实例不受影响。插件不要在安装期间往那个目录写自己的文件。
- **可以直接给 http(s) 地址（3.11）**：`InspectModpack` / `InstallModpack` 的第一个参数既可以是本地文件路径，也可以是 `http://` / `https://` 地址。远程包会先按 `net` 权限与 `net.hosts` 白名单校验，下载到插件数据目录的 `modpack-cache`（同一地址第二次调用直接复用缓存），再走同一套识别/安装链路；单包上限 4 GiB。请求头放在 `PluginModpackOptions.Http`（与批量下载同一套规则：只在同一主机发送，`Range` / `Host` / `Content-Length` 这类框架头不允许覆盖）。
- 远程包只需要 `net` 权限，**不需要** `instance.read` 或 `files`——缓存目录由宿主自己管；本地文件仍然要过 `instance.read`（识别）与 `files` 只读白名单。
- `CanInstallSilently` 的判断对远程包同样有效：识别不了或被判定不能静默安装时，`InstallModpack` 会在下载前就失败（`InspectModpack` 返回 `Nothing`）。
- **装进已有实例（3.11）**：`PluginModpackOptions.TargetInstance` 填一个已存在的实例名，整合包就装进那个目录（升级/打补丁），不再新建实例。同名文件会被覆盖，覆盖了哪些列在 `PluginModpackResult.Conflicts`（实例内相对路径，已排序；只算装之前就存在、装之后长度或修改时间变了的文件，新增文件不列）。安装失败不会删除这个实例。`TargetInstance` 指向的目录不存在、或者里面没有同名 `.json` 时，`InstallModpack` 在联网前就抛 `ArgumentException`。
- 升级时 `InspectModpack` 看到的名字只用于展示；`Result.InstanceName` 始终是 `TargetInstance`，不会被包内的名字顶掉。

```vb
' 3.11：升级一个已有实例，装完看看压了哪些文件
Dim H3 = Host.InstallModpack("https://mirror.example.com/packs/MyPack-1.1.mrpack",
                             New PluginModpackOptions With {.TargetInstance = "我的整合包"})
AddHandler H3.Completed, Sub(R)
                                Dim M = DirectCast(R, PluginModpackResult)
                                If Not M.Success Then Host.LogWarn("升级失败：" & M.Message) : Return
                                If M.Conflicts.Count > 0 Then Host.Hint($"覆盖了 {M.Conflicts.Count} 个文件，例如 {M.Conflicts(0)}")
                            End Sub
```

## API v8（历史版本）

v8 只改一件事：**内置功能页默认不再随启动器提供**。`1 = 下载`、`2 = 联机` 两页的正文仍是启动器原版实现，只是默认隐藏、页面不可达；由插件显式启用后，标题栏入口才会出现。

### Host 成员（`PluginHost`，v8 新增）

| 成员 | 签名 | 作用 |
| --- | --- | --- |
| `EnableBuiltInPage` | `Sub EnableBuiltInPage(Page As Integer)` | 启用内置页，归属记为当前插件；插件被禁用 / 卸载时按归属回收 |
| `DisableBuiltInPage` | `Sub DisableBuiltInPage(Page As Integer)` | 停用内置页，入口隐藏并回到启动页 |
| `IsBuiltInPageEnabled` | `Function IsBuiltInPageEnabled(Page As Integer) As Boolean` | 查询该页当前是否可用 |

`Page` 只认 1（下载）和 2（联机）；其它值直接忽略，`IsBuiltInPageEnabled` 对其它值返回 `True`。

### 底层接口（`ModPlugin`）

- `SetBuiltInPageEnabled(Page As Integer, Enabled As Boolean, Optional OwnerId As String = "")`
- `IsBuiltInPageEnabled(Page As Integer) As Boolean`

`OwnerId` 记录「这页是谁开的」：插件被禁用或卸载时，宿主只回收它自己开的那一页，不会把别的插件开的入口一起关掉。用 `PluginHost` 的封装即可，不需要自己传 `OwnerId`。

### 兼容性

- 用到这些接口的插件，`minApiVersion` 建议声明为 8：声明 7 的插件在老启动器上也能装，但那时宿主没有这些成员，运行到会 `MissingMethodException`；声明 8 则老启动器会直接拒绝加载并提示 API 版本过低。
- 内置页开关与「下载页面」「联机页面」这类插件页是两回事：后者是插件自己的页面，不受该开关影响。
- 已有 v7 插件照常加载；如果它依赖「下载 / 联机」页存在，需要显式启用（或在说明里提示用户安装对应的插件页）。

## 标题栏入口（`IPclPluginUi.GetNavItems`）

插件通过 `GetNavItems()` 返回 `PluginNavItem` 列表，启动器把它们做成标题栏按钮。字段规则：

| 字段 | 规则 |
| --- | --- |
| `Text` | 必填，空白直接忽略；这个文本也用作「更多」菜单里的条目名 |
| `Page` | 要打开的页面，必须是本插件 `GetPages()` 注册过的对象，否则该入口被丢弃 |
| `Action` | 无页面时的点击动作；`Page` 与 `Action` 至少提供一个 |
| `Icon` | 见下；留空就是纯文字按钮 |
| `Slot` | `0` 普通入口；`1` 接管「下载」、`2` 接管「联机」——接管后内置入口隐藏，这两个页面跳转到你的页面 |
| `Order` / `BuiltIn` | 预留字段，当前不参与排序，写了也不生效 |

**图标是几何路径，不是图片。** `Icon` 接受 WPF `Geometry` 的路径语法（`M/L/H/V/C/A/Z`，例如 `M2,2 h9 v9 h-9 z`），启动器把它画进 16×16 的 `Path`、按主题色单色填充，所以只能做剪影图标：位图、URL、emoji、多色图都不成立。格式不合法时入口会退化为纯文字，并记一条插件事件，不会影响其它入口。

**顺序**：内置入口（启动 / 下载 / 联机 / 设置 / 更多 / 插件）之后，按插件加载顺序（插件 id 字母序）追加，同一插件内部按 `GetNavItems()` 返回的先后排列。想调整自己几个入口的先后，改返回顺序即可。

**空间不够时**：标题栏放不下的尾部入口会自动折叠进右侧的「更多」菜单，窗口拉宽后自动展开。插件不需要为此做任何事，入口数量也不受限。
