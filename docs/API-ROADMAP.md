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
| — | （没有待实现的计划项） | P2 的四项已在 3.10.7–3.10.15 落地，P3 的四项在 3.11.0 落地；下一轮按实际需求再排 |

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
