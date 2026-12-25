# 插件 API 路线图

> 记录当前版本没有、评估后计划补的能力。已发布的行为见 `docs/更新记录.md`，接口与规则见 `PLUGIN-DEV.md`；单项取舍的决策记录放在 `docs/decisions/`。

## 已完成（3.10.7）：断点续传与每文件取消

> 3.10.7（构建 484）已发布，以下为实现口径与验收记录，保留作为行为依据。两项都只改宿主侧行为，不新增状态枚举、不升 `ApiVersionUi`（仍为 10），默认行为与 3.10.6 一致，插件显式开启后才生效。

### 断点续传

- 新增 `PluginDownloadOptions.Resume As Boolean = False`。仅在 `Resume=True` 时启用；启用后即使只有单个 URL 也走顺序下载器（默认 `False` 时单 URL 仍走旧 `LoaderDownload` 路径，行为与 3.10.2 完全一致）。
- 临时文件改为稳定命名（`<目标>.pcldownload`），不再用随机后缀：中断后保留，下次调用同一目标时若临时文件大小小于预期 `Size`，发 `Range: bytes=<已有长度>-` 续传。
- 只接受 `206 Partial Content` 且 `Content-Range` 的起点、总长与本地临时文件一致；服务器返回 `200`（不支持 Range）或总长不一致时，丢弃临时文件从头下载。
- 字节预算按「临时文件已有字节 + 本次新接收字节」计入调用上限；续传不额外消耗尝试次数，但每次 Range 请求算该源的一次尝试。
- SHA-1 仍是最终裁判：校验失败丢弃临时文件并换源，不得把半截文件提交为目标文件。
- 取消/失败时默认保留临时文件（便于下次续传）；若响应缺少 `Content-Range` 或总长不可信则删除。
- 不引入 ETag/Last-Modified sidecar（避免额外文件与兼容负担）；用 `Content-Range` 总长 + 最终 SHA-1 兜底。

### 每文件取消

- 新增 `PluginTaskHandle.CancelFile(RelativePath As String) As Boolean`：线程安全，路径按 `ResolveInstanceRelativePath` 归一化后匹配。
- 命中正在下载的文件时中止当前 HTTP 请求，该条结果置 `Canceled`、消息「已按请求取消该文件」，其余文件继续；不改变整批的 `Cancel()` 语义（整批取消仍立即停止）。
- 返回 `False` 的情况：路径不在本批次、该条已终态、参数非法。未开始的文件被取消时直接标记 `Canceled` 并跳过。
- 被取消文件不消耗剩余尝试次数；字节预算只计已实际接收的字节。
- 整批终态：仍有其它文件成功/失败时按原规则汇总；全部文件都被逐文件取消时，任务以正常完成收尾（不把整批标成 `Canceled`），结果列表里全部为 `Canceled`。

### 验收口径

- 续传：服务器支持 Range → 中断后重调，服务器日志显示第二次请求 `Range` 起点等于已收字节；最终 SHA-1 正确。服务器忽略 Range（200）→ 自动从头；总长变化 → 从头；SHA-1 不符 → 丢弃换源。
- 每文件取消：三文件批次中取消中间一个 → 该条 `Canceled`、前后两条 `Ok`；整批 `Cancel()` 仍立即停止；`Resume=False` 且单 URL 的旧行为逐字节不变（探针 A–P + G/H/M legacy 用例回归）。
- 预算：续传场景下「已有临时字节 + 新收字节」恰好等于上限时通过，多 1 字节 `TooLarge`。

### 如何证伪

- 若续传拼接了不同版本的文件，SHA-1 会失败；若把 `200` 当成续传，最终大小或哈希会不符。
- 若逐文件取消影响了整批，其余文件不会继续完成；若取消被忽略，该条会以 `Ok` 结束。
- 若不开启 `Resume` 时行为变化，探针的 legacy 用例（G/H/M）计数与状态会与 3.10.6 不一致。

## 后续版本计划

| 优先级 | 能力 | 说明 / 影响 |
| --- | --- | --- |
| A1 | **HTTP 响应层**（3.13.0 已实现，API v12） | `Host.HttpRequest(Url)` / `HttpRequest(Url, Options)` 返回 `PluginHttpResponse`（`StatusCode` / `StatusDescription` / `ResponseUrl` / `Headers` / `Body` / `Text`）：需要 `net` 权限并沿用 `net.hosts` 白名单，最多 5 跳重定向、跨主机丢弃自定义请求头、响应体上限 8 MiB，4xx/5xx 照常返回对象不抛异常；`HttpGetString` / `HttpDownload` / `HttpDownloadResult` 语义不变 |
| B1 | **下载可观测性**（3.13.0 已实现，API v12） | `Host.Downloads.List()` / `[Get](id)` / `Cancel(id)` 返回 `PluginDownloadTaskInfo` 快照（来源 `PluginDownloadSource`、状态 `PluginDownloadState`、名称、已收/总字节、起止时间、错误与发起插件），最多保留 500 条；`下载开始` / `下载完成` 载荷补全 `taskId` / `source` / `name` / 字节 / 错误（旧参数与旧签名处理器保留），新增节流的 `下载进度` 事件。内建下载只跟踪顶层任务、不统计字节、不可取消 |
| S1 | 统计：下载速率与流量汇总（未实现） | 节流的 `下载进度` 事件（每任务 ≥500 毫秒一次，终态必发）已作为 B1 的一部分在 3.13.0 交付；统计插件据此计算实时速率与累计流量属于插件侧功能，不在启动器内实现 |
| S2 | 统计：实例快照（3.13.6+ 已实现，API v13） | `Host.Instances.List` / `[Get]` / `Current` 只读返回全部实例：MC 版本、加载器与版本、mod/资源包/光影数量、实例目录占用（60 秒缓存）、最后游玩时间；单实例详情补继承关系、路径与 Java 版本/模式 |
| S3 | 统计：游玩会话闭环（3.13.6+ 已实现，API v13） | `游戏启动后` 追加 `launchTimeUtc`、`游戏退出` 追加 `DurationMs` / `Crashed` / `CrashReportPath`（`PluginLaunchInfo` 同步写入 `SessionId` 等字段），并改为由进程监控器在真正退出或崩溃时触发一次 |
| S4 | 统计：页面事件结构化（3.13.6+ 已实现，API v13） | `页面切换` 保留 `(page, subType)` 的同时追加只读 `PluginPageChangeInfo`（`PageName` / `Title`），提供 `Host.CurrentPage` 并覆盖边栏子页面切换 |
| S5 | 统计：时间与顺序保证（3.13.0 已实现，API v12） | 新增 `PluginEventEnvelope`（全局递增 `EventId`、`EventName`、UTC `TimeUtc`、`Args`）与 `Host.Events.OnEnvelope(EventName, Handler, Priority, OnlyOnce)`；宿主事件统一经后台单线程 `PCL-PluginEvents` 按 FIFO 投递，单个插件处理慢或出错不影响启动器与其它插件；旧式 `On` 处理器与插件自有 `Emit` 的语义保持兼容 |

排序理由：A1、B1 是宿主已有能力的对外投影（`OpenHttp` 已处理请求回调、`PluginTaskHandle` 已有取消与进度），风险低、对第三方插件收益直接；S1–S3 是统计类插件当前最缺的三块数据（下载流量、实例清单、游玩时长），可随 B1 之后的下一版落地；S4、S5 属细节完善，最后做。此前 P2 的四项已在 3.10.7–3.10.15 落地，P3 的四项在 3.11.0 落地。其中 A1、B1、S5 已在 3.13.0（API v12）实现；S1 中依赖 B1 的节流 `下载进度` 事件也已作为 B1 的一部分随 3.13.0 交付；S2–S4 已在 API v13 全部实现，路线图现有计划已清空。

已从计划移出（已完成，保留记录）：

- P1 单请求超时与连接超时 —— 3.10.11 实现（`ConnectTimeoutMs` / `ReadTimeoutMs`，1000–600000 毫秒）。
- P1 每文件级取消 —— 3.10.7 实现（`PluginTaskHandle.CancelFile`）。
- P1 下载并发数 / 限速控制 —— 3.10.11 实现（`MaxParallelDownloads` 1–8、`MaxBytesPerSecond` 整批共享）。
- P2 断点续传 —— 3.10.7 实现（`PluginDownloadOptions.Resume`）。
- P2 自定义请求头 / 请求方法 —— 3.10.13 实现：`PluginHttpOptions`（`Headers` / `Method` / `Body` / `ContentType`）覆盖 `HttpGetString` / `HttpDownload` / `HttpDownloadResult`；批量下载另有 `PluginDownloadOptions.Headers` 与 `PluginDownloadRequest.Headers`。自定义头只在同一主机发送（重定向/换源跨主机时去掉），`Range`、`Host`、`Content-Length` 等框架字段仍由宿主管理。
- P2 下载到实例以外的目录 —— 3.10.14 实现：`PluginDownloadRequest.Base`（`PluginDownloadBase.Instance` / `DataFolder` / `Absolute`）。`DataFolder` 落在插件自己的数据目录、不需要额外权限；`Absolute` 复用 `files` 权限的可写白名单，没有新增权限位；`instance.write` 改为按需索要（只有 `Base = Instance` 的文件才检查）。
- P2 可选文件选择 —— 3.10.15 实现：`PluginModpackInfo.OptionalFiles` 给出可选清单（`Key` / `Name` / `Target`），`PluginModpackOptions.OptionalFiles` 指定要装哪些；CurseForge 用 `fileID`、Modrinth 用包内路径做键，留空仍是一个都不装。
- P3 URL 直接安装整合包 —— 3.11.0 实现：`InspectModpack` / `InstallModpack` 的第一个参数可以是 `http(s)` 地址，先按 `net` 权限与 `net.hosts` 白名单校验、下载到插件数据目录的 `modpack-cache`（同一地址复用缓存），再走同一套识别/安装链路；请求头走 `PluginModpackOptions.Http`（同样只在同一主机发送），单包上限 4 GiB。
- P3 按任务回调 + 并发安装隔离 —— 3.11.0 实现：`PluginTaskHandle` 新增 `Completed` 事件（成功 / 失败 / 取消都会触发一次，参数是任务结果）与 `Result` / `IsCompleted`；晚订阅会补发缓存结果。`ModpackSilentInstall` 全局布尔换成作用域计数（`BeginSilentScope` / `EndSilentScope`），插件发起的安装用 `PluginInstallGate` 串行化，第二个安装排队而不是交叉写实例目录。API v9 的 `IPclPluginModpack.OnModpackInstalled` 全局广播保留一版做兼容。
- P3 安装到已有实例 / 整合包升级 —— 3.11.0 实现：`PluginModpackOptions.TargetInstance` 指向一个已存在的实例，安装结果写进那个目录而不是新建；`PluginModpackResult.Conflicts` 列出被覆盖的实例内相对路径（只算装之前就存在、装之后长度或时间变了的文件），同名文件保留新内容并逐条报告，安装失败不会删除原实例。
- P3 Quilt 整合包安装 —— 3.11.0 实现：`ModLoaders` 增加 `Quilt`（位 8），安装引擎从 `https://meta.quiltmc.org/v3/versions/loader/<MC>/<版本>/profile/json` 取官方加载器 profile（与 Fabric 同构，支持库按 profile 统一补全），Modrinth 依赖 `quilt-loader`、CurseForge 加载器 id `quilt-…`、MCBBS addons 的 `quilt` 三条路径都能落成 Quilt 实例；不再提示「PCL 不支持安装 Quilt 整合包」。Quilt Meta 没有 bmclapi 镜像，只走官方源。
- P4 `PluginModpackInfo.Format` / `Loader` 注释与实际值统一 —— `Format` 取 `curseforge` / `modrinth` / `hmcl` / `mmc` / `mcbbs` / `launcher` / `archive`，`Loader` 取 `forge` / `fabric` / `quilt` 或空（NeoForge 归入 `forge`），均是小写标识；`v3.9.9`（API v9 引入 `PluginModpackInfo`）起 `Format` 就是这套小写值，现在注释与实现一致，无剩余待办。
- A1 HTTP 响应层 —— 3.13.0 实现（API v12）：`Host.HttpRequest(Url)` / `HttpRequest(Url, Options)` 返回 `PluginHttpResponse`（`StatusCode` / `StatusDescription` / `ResponseUrl` / `Headers` / `Body` / `Text`），POST 支持 `PluginHttpOptions` 的请求头与请求体；权限复用 `net`，沿用 `net.hosts` 白名单并每跳重定向重新校验，最多 5 跳，跨主机丢弃自定义请求头，响应体上限 8 MiB（4xx/5xx 截断不抛异常）；`HttpGetString` / `HttpDownload` / `HttpDownloadResult` 与 `PluginHttpOptions` 语义不变。
- B1 下载可观测性 —— 3.13.0 实现（API v12）：`Host.Downloads`（`List()` / `[Get](id)` / `Cancel(id)`）提供所有插件共享的下载任务表，任务以 `PluginDownloadTaskInfo` 快照返回（插件下载 `dl-N` / 启动器内建 `launcher-N`，最多 500 条，先按开始时间排序）；`下载开始` 扩为 4 参数、`下载完成` 扩为 8 参数（旧参数顺序不变，只声明旧签名的处理器继续可用）；新增 `下载进度` 事件（同一任务 ≥500 毫秒一次，终态必发，仅插件下载任务）。内建下载只跟踪顶层任务、不统计字节、不可取消；S1 中依赖 B1 的节流下载进度事件即由本项交付。
- S5 事件时间与顺序 —— 3.13.0 实现（API v12）：新增 `PluginEventEnvelope`（全局递增 `EventId`、`EventName`、UTC `TimeUtc`、`Args`）与 `Host.Events.OnEnvelope`（支持优先级与一次性订阅）；宿主事件统一由后台单线程 `PCL-PluginEvents` 按 FIFO 投递，不再占用触发线程 / UI 线程；旧式 `On` 处理器按声明参数个数收到前缀参数继续工作，插件自有 `Emit` 仍同步执行、`EmitAsync` 仍不保序。
- S2 实例快照与详情 —— API v13 实现：`Host.Instances.List([IncludeSize])` / `[Get](name[, IncludeSize])` / `Current([IncludeSize])` 复用 `instance.read` 权限，纯只读返回 `PluginInstanceSummary` / `PluginInstanceDetail`（含 `MinecraftVersion`、`Loaders`、`ModCount`/`ResourcePackCount`/`ShaderPackCount`、实例版本目录体积 60 秒缓存、`LastPlayedUtc` 以及详情里的 `JavaVersion`/`JavaMajorVersion`/`JavaMode`）。
- S3 游玩会话闭环 —— API v13 实现：`PluginLaunchInfo` 扩展 `SessionId`/`LaunchTimeUtc`/`ExitTimeUtc`/`ExitCode`/`DurationMs`/`Crashed`/`CrashReportPath`；`游戏启动后` 追加 `launchTimeUtc`，`游戏退出` 追加 `durationMs`/`crashed`/`crashReportPath`（保留旧签名兼容）；启动时写入 `PCL\Setup.ini` 的 `LastLaunchUtc`，退出事件改为由 `Watcher` 在游戏进程真正退出或崩溃后统一触发一次（含崩溃日志路径提取与 `crash-reports` / `hs_err_pid*.log` 回退扫描）。
- S4 页面事件结构化 —— API v13 实现：新增只读 `PluginPageChangeInfo`（`Page`/`SubType`/`PageName`/`Title`）、`Host.CurrentPage` 与 `ModPlugin.ResolvePageChangeInfo`；`页面切换` 保留 `(page, subType)` 并追加 `info`，同时补齐下载/设置/更多/版本设置左侧边栏切换子页面的事件派发。
