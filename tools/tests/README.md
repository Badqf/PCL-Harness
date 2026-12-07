# tools/tests — 下载引擎端到端测试

这里放 PCL Harness 插件下载 API（`Host.DownloadFiles`，见 `Modules/ModPlugin.vb:5426`）的
自动化测试。它不是在单元测试里 mock 出来的，而是**启动真实的启动器 exe**，让一个探针插件
真的走一遍 16 GiB 上限、断点续传、逐文件取消、读超时、限速和并发这些路径。

```
tools/tests/
├─ download-server.ps1     本地测试服务器（127.0.0.1:18760，TcpListener 手写 HTTP/1.1）
├─ download-probe/         探针插件源码（VB.NET，配好好 plugin.json）
│  ├─ DownloadProbe.vb
│  └─ plugin.json
├─ downloads.e2e.ps1       编排器：起服务器 → 装插件 → 起动启动器 → 判 report.json
├─ notes-format.tests.ps1  （已有）更新记录格式检查
└─ .work/                  每次运行的隔离目录，运行结束自动删除，不入库
```

## 怎么跑

```powershell
# 全量：编译探针 → 起服务器 → 起动启动器 → 断言
pwsh -NoProfile -File tools\tests\downloads.e2e.ps1

# 排查失败：保留工作目录看日志
pwsh -NoProfile -File tools\tests\downloads.e2e.ps1 -Keep

# 只测服务器本身（不用启动器，2 秒）
pwsh -NoProfile -File tools\tests\download-server.ps1 -SelfTest
```

需要：已完成 `build.ps1` 的 `Plain Craft Launcher 2\bin\PCL Harness.exe`、`tools\sdk\build.ps1`
能用的 Roslyn 编译器、PowerShell 7（`pwsh`）。整轮大约 30 秒。

退出码：0 = 全部通过；1 = 有失败项，失败明细打印在最后。

## 可选：真实 Prism 组件补丁包

把 `PCL_PROBE_MMC_PACK` 指向一个 Prism / MultiMC 的组件补丁整合包（带 `patches/` 的那种），
探针会多注册一个 `modpack-mmc` 场景，真的把它装进实例——会按合成出的版本 json 下载客户端、
支持库与资源，通常几百 MB，跑一次要一两分钟：

```powershell
$env:PCL_PROBE_MMC_PACK = 'F:\path\to\outlands.zip'
pwsh -NoProfile -File tools\tests\downloads.e2e.ps1
```

不设这个环境变量就不会跑该场景，常规轮次仍是 32 条。

注意：启动器是单实例的，跑之前要先关掉正在用的 PCL，否则隔离实例起不来、连 Log1.txt 都不会写。

## 判定的 33 条场景

| 场景 | 断言 |
| --- | --- |
| `instance-selected` | 启动页确实选出了实例（否则下载 API 无法解析相对路径） |
| `single` | 单源成功，SHA-1 由下载器自己校验 |
| `alt-404` | 首源 404 → 备用源成功 |
| `alt-bad-content` | 首源内容不对（SHA-1 不符）→ 换源成功 |
| `all-fail-diagnostics` | 全失败时逐源诊断都在消息里 |
| `max-3-attempts` | 5 个源全失败时尝试次数封顶 3 次，第 4/5 个源不被请求 |
| `limit-boundary` | 声明 16 GiB 恰好放行、+1 字节整批 `TooLarge`（不联网） |
| `resume-droponce` | 半路断线后同一次调用内带 Range 续传成功 |
| `resume-norange-restart` | 服务器忽略 Range 时不会拼出错误内容；换正常源后能续上 |
| `resume-badtotal-restart` | 206 的 Content-Range 总长不符 → 丢掉半截文件重下 |
| `cancel-running` | `CancelFile` 终止正在下载的那一条 |
| `cancel-queued` | `CancelFile` 终止排队中的那一条，前一条不受影响 |
| `read-timeout` | 服务器挂住不发数据时读超时打断，不挂死 |
| `rate-limit` | `MaxBytesPerSecond` 真的把速度压到理论值附近 |
| `parallel-4-vs-serial` | `MaxParallelDownloads=4` 明显快于串行（< 0.85 倍） |
| `headers-auth` | 同一鉴权路由：不带 `Authorization` 头失败，带批次级头成功 |
| `headers-batch-merge` | 批次头与逐文件头合并，两条鉴权都满足才成功 |
| `headers-rejected` | `Range` 头、值里带 CR/LF、超过 20 个头都在联网前 `Denied` |
| `headers-download` | `HttpDownloadResult(url, path, opts)` 三个参数重载带鉴权头下载成功，内容与 SHA-1 都对 |
| `headers-download-denied` | 不带头的同一路由返回 `Failed`，不抛异常 |
| `header-host-scope` | 跨主机跳转（127.0.0.1 → localhost）时自定义头不转发，鉴权路由回 403 |
| `http-post-body` | `HttpGetString` 用 POST + 正文，服务器回显的长度与 SHA-1 与本地一致 |
| `http-head` | HEAD 只取头部，返回空串且不抛异常 |
| `http-method-reject` | 只允许 GET/HEAD/POST，`PUT` 在联网前抛 `ArgumentException` |
| `base-datafolder-ok` | `Base = DataFolder` 下到插件数据目录，文件真的落在 `data\` 里 |
| `base-datafolder-escape` | `DataFolder` 的 `..\` 越界被围栏挡住，记 `Denied` |
| `base-absolute-ok` | `Base = Absolute` 配合 `files.write` 绝对路径白名单能下载 |
| `base-absolute-denied` | 同一绝对路径能力，白名单没覆盖时记 `Denied` 且写明原因 |
| `modpack-inspect` | 可选文件清单能读出来：Modrinth 的 `mods/optional-a.jar`、CurseForge 的 `fileID` 都在，`Name` / `Target` 形状正确 |
| `remote-modpack` | `InspectModpack("http://…")` 下载进 `modpack-cache`，第二次调用复用缓存（文件数与修改时间不变） |
| `task-callback` | `InstallModpack` 的句柄 `Completed` 只回调一次、结果对象带失败原因，`Wait()` 同时抛出 |
| `modpack-target` | `TargetInstance` 指向不存在的实例时，在联网前抛 `ArgumentException` 并写明「实例不存在」 |
| `modpack-quilt` | Quilt 整合包的 Loader 是 quilt、LoaderVersion 与依赖里写的一致（只识别，不联网下载） |

`download-server.ps1` 自带 12 项自检（200/206、404、忽略 Range、假 Content-Range、半路掉线、
403 鉴权、POST 回显、跨主机重定向、统计计数），`-SelfTest` 一条命令跑完。

## 为什么这么绕

几条硬约束都是踩出来的，改测试前先看清楚：

1. **隔离目录不能在 `%TEMP%` 下。** 启动器在 `Application.xaml.vb:134` 检查 `Paths.Base` 是否
   落在临时目录，命中就弹「请将 PCL 从压缩包中解压后再使用！」然后退出。工作目录固定在
   `tools/tests/.work/`。
2. **数据目录是 exe 同级的 `PCLHarness\`**，不是 `PCL\`；`FirstRun.done` 预置好可以跳过首次
   运行向导。
3. **必须有一个选中的游戏实例。** `DownloadFiles` 只接受相对**当前实例目录**的路径
   （`ModPlugin.vb:6436`），没有选中实例直接抛 `InvalidOperationException`。编排器会造一个
   最小可用的 `versions\probe-1.20.1\probe-1.20.1.json`，启动页自动选它；探针插件也会等最多
   90 秒，因为插件加载可能早于启动页选实例。
4. **插件要手工预置为启用**：`PCLHarness\Plugins\plugins.json` 写 `{"enabled":["download-probe"]}`。
   权限只校验清单里是否声明（`EnsurePermission`），不看信任记录，所以不需要造 `trust.json`。
5. **16 GiB 边界不能真下。** 用「声明长度 = 上限 + 目标已存在 + `Overwrite=False` → `Skipped`」
   证明它没被判 `TooLarge`，再 +1 字节拿 `TooLarge`，全程零传输。
6. **服务器不能用 `HttpListener`**：需要忽略 Range 的 200、总长不符的 206、半路 FIN、只发头部
   的 stall，`HttpListener` 会把响应缓冲完再发；而且非管理员账户下还要 urlacl 预留。
7. **内容按 token 生成**（`byte[i]=(i*31+Seed(token))&0xFF`，`Seed` = FNV-1a 32 位最低字节），
   服务端和探针各算一份，不需要传基线文件。改公式要两边一起改。
8. **设置存在注册表 `HKCU\Software\PCLHarness`**（`PCLCS` 里的 `Paths/RegFolder`），测试环境
   无法隔离它；测试只往实例目录写 `probe\` 子目录，不碰用户已有的实例和设置项。
9. **`plugin.json` 的 `files.write` 由编排器按绝对路径重写**：`PathMatches` 把相对模式按**启动器
   目录**解析（`ModPlugin.vb:2694`），而测试目录在 `tools/tests/.work/<时间戳>\`，所以
   `downloads.e2e.ps1` 装完插件后把白名单改成 `<work>\download-probe-abs\*` 再启动。仓库里那份
   `plugin.json` 保持空数组，改这一条不用动探针。

## 加一条场景的步骤

1. 在 `download-server.ps1` 的 `Handle` 里加路由（记得 `Note()` 记统计，便于 `_stats` 断言）。
2. 在 `DownloadProbe.vb` 的 `RunAll` 里注册 `Guard("名字", AddressOf CaseXxx)`，用 `Batch()` 起批次、
   `Find()` 取自己那条结果。
3. 在 `downloads.e2e.ps1` 的 `$expected` 里补上名字，否则会被当成「缺少场景」。
