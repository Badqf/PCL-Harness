# 交接：PCL Harness 3.10.12（构建 489）

> 写给下一个接手的人。只讲「现在在哪、接下来做什么、怎么做不出事」，历史细节看 `docs/更新记录.md`。
> 仓库 `Badqf/PCL-Harness` 是 **public**：文档、脚本、提交信息都不要出现本机用户名、计算机名、家庭 IP 与绝对盘符路径，用 `<仓库目录>`、`<发布目录>`、`%USERPROFILE%` 之类的占位符。

## 1. 当前状态

| 项 | 值 |
| --- | --- |
| 版本 | 3.10.12 / 构建 489 |
| HEAD | `4cf4eeba446c6158a7ac9552f829be4af9189a71`，工作区干净，`HEAD == origin/main` |
| tag | `v3.10.12` |
| Release | id `464675945`，target 同上，资产 exe 6,222,336 B / SDK 66,203 B |
| 站点 | Pages 自动部署，`site-data.js` 已是 3.10.12 |
| 插件 API | `ApiVersionUi = 10`（v10.7：续传、逐文件取消、签名 v2、超时/限速/并发） |

仓库位置：`F:\PCL2-Source`；部署与本地发布物：`F:\PCL2-Release`（`PCL Harness.exe` 与 `PCLHarness\` 数据目录）。

## 2. 最近三个版本做了什么

- **3.10.10（487）**：签名 v2（`signature2` 覆盖整包 DLL 清单）；依赖只在发起插件的目录里解析，未被清单覆盖的依赖拒绝加载并把插件标成「已降级」；补签后状态误报已修。
- **3.10.11（488）**：`PluginDownloadOptions` 增加 `ConnectTimeoutMs` / `ReadTimeoutMs`（1000–600000，默认 15000）、`MaxBytesPerSecond`（0 不限）、`MaxParallelDownloads`（1–8，默认 1）；任一非默认即走逐源下载器。
- **3.10.12（489）**：标题栏「Harness」徽标改为按实际空间收缩（首启 900 宽不再误收成 H）；插件页移除「开发说明」分区，文档统一看 SDK 内的 `PLUGIN-DEV.md`；左侧分区改为 插件管理 / 插件设置 / 控制台。

## 3. 待办与关键路径

按优先级，先小项收尾再动大改：

1. **小项（半天内）**
   - `docs/API-ROADMAP.md` 的 P2「断点续传」、P4「Format/Loader 取值」已完成，状态仍挂旧值，改掉。
   - 站点 `sizeLabel` 由 CI 按 MiB 算成 `5.9MB`，GitHub 上写 6.2 MB，统一口径。
   - 测试探针与 18760 测试服务器目前**不在仓库里**（原临时目录已清理），建议整理进 `tools/tests/`；否则每次验证都要重写。
2. **P2**：自定义请求头/方法（`OpenHttp` 目前只发 GET）；下载到实例外目录（要新授权模型，牵动权限指纹与信任弹窗）；整合包可选文件选择（现在只有 `OptionalCount`，静默跳过）。
3. **P3**：安装/升级到已有实例（`InstallModpack` 只新建）；按任务回调 + 并发安装隔离（完成事件是全局广播，`ModpackSilentInstall` 是全局标志）；URL 安装/指定源；Quilt 安装。
4. **技术债**：插件并行加载的层屏障 → DAG 调度；`--import-plugin` 未实现（`PLUGIN-DEV.md` 仍写“后续版本”）；签名 v2 收尾（TOFU 防剥离、v1 多 DLL 文案）；插件市场“只筛已签名”在另一仓库 `PCL-Harness-Market`；`release.ps1` 不校验 Pages 结果。

P3 会改 `InstallModpack` 语义，建议随 `ApiVersionUi` 抬到 v11（3.11.0），不要塞进 3.10.x 补丁版。

## 4. 编码契约（改错会直接卡构建或污染 diff）

| 文件 | 编码 |
| --- | --- |
| `Plain Craft Launcher 2\Modules\ModPlugin.vb` | UTF-8 **无 BOM + 纯 LF**（历史遗留，别“顺手”转 CRLF） |
| `PLUGIN-DEV.md`、`docs\更新记录.md`、`README.md`、`docs\*.md` | UTF-8 无 BOM + LF |
| `build.ps1`、`tools\*.ps1` | UTF-8 **BOM + CRLF**（5.1 回退要 BOM） |
| `FormMain.xaml.vb`、`ModBase.vb` 等既有 `.vb` | BOM + CRLF |
| `PagePluginLeft.xaml` / `.xaml.vb`、`PagePlugin.xaml` | 目前是 LF（3.10.12 起），保持即可 |
| 站点 `site/**` 文本 | LF 无 BOM |

`tools\preflight.ps1` 会检查上述编码、版本一致性、部署 exe 哈希、PNG 属性、隐私与 token；提交前必须干净跑一次。

## 5. 发版流程（照抄，别跳步）

```powershell
# 0. 构建 + 部署 + 实机验证（日志见第 6 节）
pwsh -File build.ps1 -Configuration Release          # 必须 EXIT=0，且输出无 ": error "
Stop-Process -Name 'PCL Harness' -Force -ErrorAction SilentlyContinue
Copy-Item '<仓库目录>\Plain Craft Launcher 2\bin\PCL Harness.exe' '<发布目录>\PCL Harness.exe' -Force

# 1. 版本与文档：ModBase.vb 版本号/构建号、FormMain.xaml.vb 的 LastVersion 功能条、
#    docs\更新记录.md 末尾新节、PLUGIN-DEV.md 的“适用版本”

# 2. 预检（dirty 时用 -AllowDirty，提交后再干净跑一次）
pwsh -File tools\preflight.ps1 -AllowDirty -ExpectVersion 3.10.13

# 3. 提交 + 推送
git add -A; git commit -m "..."
powershell -File tools\git-push.ps1

# 4. SDK：先确认 PLUGIN-DEV 适用版本已改，再打包（产物落在 F:\ 根，手工移入发布目录）
powershell -File tools\pack-plugin-sdk.ps1 -Version 3.10.13
Move-Item 'F:\PCL-Harness-Plugin-SDK-3.10.13.zip' '<发布目录>' -Force

# 5. 干净预检 + tag
pwsh -File tools\preflight.ps1 -ExpectVersion 3.10.13   # 必须 0 warning
git tag -a v3.10.13 -m "PCL Harness 3.10.13"
powershell -File tools\git-push.ps1 -Tag v3.10.13

# 6. Release（curl REST，token 从 %USERPROFILE%\.git-credentials 解析；target_commitish 用完整 SHA）
#    正文只写用户可见的新增/修复/优化，禁止 ADR 编号、内部类名、事件时序、下版本计划
```

发 Release 后：上传 exe 与 SDK → 直链与 `https://ghfast.top/<直链>` 各做一次 `Range: bytes=0-0`（都应 206）→ 从 ghfast 完整拉回比对 SHA-256 → 确认 Pages 的 `Deploy site` 成功且 `site-data.js` 的 `version` 已更新。

## 6. 验证清单

- 构建 `EXIT=0`；`preflight` 干净工作区 **0 warning**；部署 exe 与 build 哈希一致。
- 启动日志：`自编版 x.y.z (构建号)`，UTF-8 读取 `<发布目录>\PCLHarness\Log1.txt`，`E [Application]` 必须为 0（截图不能代替）。
- 插件下载探针（需要自建 18760 测试服务器）至少覆盖：单源成功、首源 404 换源成功、内容错误换源成功、全源失败带逐源诊断、5 个源总尝试 ≤3、恰好 16 GiB 通过 / +1 字节 TooLarge、续传（断线、200 忽略 Range、206 总长不符）、逐文件取消（运行中/排队中）、超时（stall）、限速耗时 ≥ 理论值、并发 4 路明显快于串行。
- UI 手测：插件页三个分区可切换（控制台 Tag=2）；权限确认窗 0 项一句话 / 1–2 项平铺 / ≥3 项「查看详情」；已签名卡片「签名有效」，未签名可加载并提示；900 宽显示完整 Harness、810 宽显示 H。
- 发版后：直链与镜像 206、两资产 SHA-256 一致、Pages 成功。

## 7. 踩过的坑（省时间用）

- `Resume`、`RaiseEvent` 是 VB 关键字：属性写 `[Resume]`，参数名换 `FireEvent`。
- `Threading.Thread` / `Interlocked` 会被解析到 `System.Windows.Threading`，必须写全 `System.Threading.*`。
- 插件页左侧项与分区按 **Tag** 对应，不要用 `Children(Index)`；删项后下标会错位。
- PowerShell 5.1 按 ANSI 读无 BOM 脚本会把中文解坏，改脚本用 `pwsh`；`tools\*.ps1` 仍保留 BOM + CRLF 以便 5.1 回退。
- `pwsh` 是 WindowsApps shim，`$cmd.Version` 可能是 `0.0.0.0`，判断版本用 `Major -ge 7`。
- 推送优先走 SSH（`tools\git-push.ps1`，内网 S302 中继）；不要手加 `curloptResolve` 或猜 IP。
- Pages 环境 `github-pages` 必须同时允许分支 `main` 与标签 `v*`，否则 Release 触发的部署会 0 步失败。
- Release 说明只写用户可见内容；内部实现、ADR 编号、下版本计划都不要写进 Release。
- 公开仓库：`.git-credentials` 永不入库；临时 token 文件用完即删（preflight 有 secrets 检查）。

## 8. 文件地图

- 宿主插件框架：`Plain Craft Launcher 2\Modules\ModPlugin.vb`（下载、签名、任务、扩展点都在这里）
- 插件页：`Plain Craft Launcher 2\Pages\PagePlugin.xaml(.vb)`（右侧内容）、`PagePluginLeft.xaml(.vb)`（左侧分区）
- 打包与发版：`build.ps1`、`tools\{preflight,pack-plugin-sdk,pack-plugin,git-push,release,sign-plugin}.ps1`
- 文档：`PLUGIN-DEV.md`（给插件作者）、`docs\更新记录.md`（版本史）、`docs\API-ROADMAP.md`（未做能力）、`docs\发布流程.md`（含工具链与页面部署）
- 站点：`site/**`，由 `.github/workflows/pages.yml` 在 push main 与 Release 发布时部署
