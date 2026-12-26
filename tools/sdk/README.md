# PCL Harness 插件开发包（SDK）{{VERSION}}

对应启动器版本：**PCL Harness {{VERSION}}**（插件 API v13）。

## 包里有什么

- `PLUGIN-DEV.md`：完整开发指南（接口、权限、宿主 API、内嵌 UI、热重载、FAQ）
- API v13：实例只读快照与详情（`Host.Instances`）、游玩会话与崩溃报告事件、结构化页面切换（`Host.CurrentPage` 及侧栏子页面事件）
- API v12：HTTP 响应层、下载任务表与进度事件、后台有序事件投递与时间戳
- API v11：任务完成回调（只订阅自己这次任务）、整合包可选文件清单与选择、装进已有实例并报告覆盖冲突、直接传 http(s) 整合包地址、安装 Quilt 整合包
- API v10：内置功能页（下载 / 联机）默认关闭，插件用 `EnableBuiltInPage(1|2)` 重新启用，详见 `PLUGIN-DEV.md` 的「API v10」一节
- API v6 / v7：事件总线（13 类事件、优先级、一次性、异常隔离）、插件间服务注册、后台任务与进度、`PclPluginBase` 便捷基类、依赖版本约束（`其它id@>=1.2`）、插件页「开发模式」实时日志与命令回显；v7 起权限必须在 `plugin.json` 里显式声明
- `build.ps1`：通用编译脚本（自动找 vbc 与 .NET Framework 4.8 参考程序集）；`-SingleFile` 把清单写进 DLL 便于单文件分发，`-Pack` 编译后自动打 `.pclplugin`
- `tools\pack-plugin.ps1`：把插件目录打成 `.pclplugin`（也可用 `build.ps1 -Pack`）
- `samples\V6Demo\`：v6 能力演示（服务注册、带优先级的页面事件、一次性事件、后台任务进度）
- `samples\DemoPlugin\`：功能演示插件（事件钩子、设置项、卡片、文件/网络 API）
- `LICENSE`：上游《PCL 分发有限许可》+《PCL 存储库合理使用指南》

## 三步上手

1. 准备启动器：本 SDK **不内置** `PCL Harness.exe`（避免与启动器版本错配）。从同一个 Release 下载 `PCL Harness.exe` 放到本 SDK 目录，或者设一个环境变量：

   ```powershell
   setx PCL_HARNESS_EXE "C:\你的路径\PCL Harness.exe"
   ```

2. 编译示例插件：

   ```powershell
   powershell -ExecutionPolicy Bypass -File build.ps1 -Project samples\HelloPlugin
   ```

3. 把 `samples\HelloPlugin` 整个文件夹复制到 `PCLHarness\Plugins\`，重启启动器。插件页里应出现「你好插件」，并弹出一条提示。
   **注意：新插件默认是停用的**（`plugins.json` 里没有记录就不会加载），要在插件页点一下「启用」——启用会立即热重载，不用重启。

编译脚本已处理两件事：`/codepage:65001`（源码即使不带 BOM，中文也不会乱码）和引用 `Microsoft.VisualBasic.dll`（可以直接用 `vbCrLf`；不想引用就改用 `Environment.NewLine`）。自己拼 vbc 命令行时缺这两项会分别得到「中文乱码」和 `BC30451: 未声明名称`。

   开发阶段可以直接把输出目录指到 `PCLHarness\Plugins\<你的插件>\`，编译完在插件页点「重新扫描」，或改一下 `plugin.json` 的时间戳即可热重载。

## 编译环境要求

| 组件 | 说明 |
| --- | --- |
| 启动器 exe | 作为编译引用（`vbc /r:"PCL Harness.exe"`），需与 SDK 版本一致 |
| Roslyn `vbc.exe` | 脚本自动搜索 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319` 与 Visual Studio 安装目录 |
| .NET Framework 4.8 参考程序集 | 装 .NET Framework 4.8 Developer Pack，或用 `-ReferencePath` 指定 |
| 目标框架 | .NET Framework 4.8 类库（VB.NET / C# 都可以，只要实现 `PCL.IPclPlugin`） |

全部手动指定：

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Project samples\DemoPlugin `
    -Launcher "C:\PCL\PCL Harness.exe" `
    -VbcPath "C:\...\Roslyn\vbc.exe" `
    -ReferencePath "C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8"
```

## 插件放哪里

- 新版目录：`PCLHarness\Plugins\<插件id>\`（与启动器 exe 同级）
- 兼容旧目录：`PCL\Plugins\<插件id>\`

两处都会被扫描。每个插件目录里放 `plugin.json` + 编译好的 dll；`data\` 是插件自己的数据目录，由启动器创建。

## 权限

`plugin.json` 的 `permissions` 决定插件能做什么，完整清单见 `PLUGIN-DEV.md` 第 2 节。常用的是 `files`、`net`、`args`、`ui`、`events`、`instance.install`、`plugins` 等。

- **不写 = 没有任何权限**（v7.4 起；调用受保护的接口会抛 `UnauthorizedAccessException`，旧插件同样需要声明）。
- 写了之后超范围调用会抛 `UnauthorizedAccessException`，并在插件页的「事件记录」里留一条记录。
- 对象写法可进一步收缩范围：`{"net":{"hosts":["api.example.com","*.github.com"]},"files":{"read":["…"],"write":["…"]}}`；写成 `true` 或字符串表示该方向不限。
- 空列表表示**该方向一律拒绝**：`"read":[]` 不能读、`"write":[]` 不能写、`"hosts":[]` 不能访问任何主机；键名拼错同样得到空列表，因此是失败而不是放行。

## 版本对应

插件通过引用 `PCL Harness.exe` 编译，宿主 API 变化后需要重新编译。SDK 文件名里的版本号就是对应的启动器版本。

## 问题排查

| 现象 | 处理 |
| --- | --- |
| 找不到启动器 exe | `-Launcher` 指定，或设 `PCL_HARNESS_EXE`，或把 exe 放在脚本同目录 |
| 找不到 `vbc.exe` | 装 Visual Studio Build Tools 的「.NET 桌面开发」，或 .NET SDK |
| 找不到 `mscorlib.dll` | 装 .NET Framework 4.8 Developer Pack |
| 插件页显示「加载失败」 | 点开该插件看完整异常；常见是 dll 名与 `plugin.json` 的 `dll` 字段不一致，或类型没实现 `IPclPlugin` |
| 热重载不生效 | 先点「重新扫描」；仍不行就重启启动器（已加载的 dll 会被锁定） |
| 插件页看不到 / 日志里没有插件行 | 先确认 `plugin.json` 在 `PCLHarness\Plugins\<id>\` 这一层；新插件默认停用，要在插件页点「启用」。日志会写「插件 X 默认未启用…」和「扫描完成：共 N 个插件，已启用 M 个」 |
| 中文变成乱码 | 源码存成 UTF-8；自拼 vbc 要加 `/codepage:65001`（`build.ps1` 已加） |
| `BC30451: 未声明名称 vbCrLf` | 给 vbc 加 `/r:Microsoft.VisualBasic.dll`（`build.ps1` 已加），或改用 `Environment.NewLine` |

## 错误码

导入 / 加载插件失败时，插件页会显示 `[错误码] 说明`，常见错误码如下：

| 错误码 | 含义 |
| --- | --- |
| `ERR_NO_MANIFEST` | 插件目录里没有 `plugin.json` |
| `ERR_BAD_JSON` | `plugin.json` 不是合法 JSON |
| `ERR_BAD_ID` | `id` 不合法（只允许小写字母、数字与 `. _ -`，最长 64） |
| `ERR_MIN_API` | 插件要求的 `minApiVersion` 高于当前启动器 |
| `ERR_NO_DLL` | 清单里写了 `dll`，但文件不存在 |
| `ERR_SHA` | `dll` 的 sha256 与清单不符（文件被改过） |
| `ERR_MISSING_DEP` | 缺少清单声明的依赖插件，或版本不满足 |
| `ERR_AMBIGUOUS_MANIFEST` | 同一目录里有多份清单，无法判断用哪份 |
| `ERR_NOT_ARCHIVE` | 导入的包不是有效的 zip / `.pclplugin` |
| `ERR_UNSAFE_PATH` | 包内出现 `..` 或绝对路径（拒绝解压到目录外） |
| `ERR_EXISTS` | 目标插件目录已存在（需要覆盖安装） |
| `ERR_WRITE_FAILED` | 写入插件目录失败（权限或占用） |
| `ERR_NOT_FOUND` | 指定的插件 / 回滚点不存在 |
| `ERR_SKIPPED` | 该插件被跳过（例如清单里声明了不兼容的 API，或已被熔断禁用） |

## 许可

示例与指南随启动器一起分发，沿用上游《PCL 分发有限许可》+《PCL 存储库合理使用指南》（见 `LICENSE`）。启动器本身是**第三方基于 PCL 的二次创作**，不隶属官方。

插件通过引用启动器 exe 编译并在其进程内加载，属于同一程序的组成部分；按上游「公开源代码」的要求，**建议你的插件也公开源代码**，并同样给出龙腾猫跃的署名。若希望插件闭源分发，请先到上游 Discussions 确认，或改用进程外插件（v5 规划中）。
