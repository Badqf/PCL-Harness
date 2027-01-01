Imports System.ComponentModel
Imports System.Windows.Interop

Public Class FormMain

#Region "基础"

    '更新日志
    ''' <summary>待展示的「已更新至…」弹窗对应的旧版本号；-1 表示没有。</summary>
    Private Shared PendingUpdateLogVersion As Integer = -1

    ''' <summary>展示待处理的更新日志（需在主线程调用）。返回是否展示过。</summary>
    Private Shared Function ShowPendingUpdateLog() As Boolean
        If PendingUpdateLogVersion < 0 Then Return False
        Dim FromVersion As Integer = PendingUpdateLogVersion
        PendingUpdateLogVersion = -1
        If FrmMain IsNot Nothing Then FrmMain.ShowUpdateLog(FromVersion)
        Return True
    End Function

    Private Sub ShowUpdateLog(LastVersion As Integer)
        Dim FeatureCount As Integer = 0, BugCount As Integer = 0
        Dim FeatureList As New List(Of KeyValuePair(Of Integer, String))
        '统计更新日志条目
        If BuildType = BuildTypes.Release Then
            If LastVersion < 511 Then 'PCL Harness 3.15.1
                FeatureCount += 2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化: 下载页 Mod 与社区资源列表加载提速：解除本地 Mod 扫描对列表渲染的阻塞，支持按当前实例版本与加载器命中本地磁盘缓存秒开，并恢复切页动画预加载与双源并行渐进展示。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 修复冷启动后首次切换到插件页时重复重载插件导致顶栏导航按钮跳动的问题，顶栏入口未变化时不再重复重建。"))
            End If
            If LastVersion < 510 Then 'PCL Harness 3.15.0
                FeatureCount += 6
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增: 同步上游 PCL 2.100.0.0 核心特性：下载页新增「地图」分区，全面升级资源筛选栏、右键菜单与提示浮层样式，并保留完整无登录限制的下载体验。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增: 接入 CurseForge 元数据备用中继节点，地图等仅 CurseForge 资源在免配置 API Key 环境下即可稳定加载，自动与镜像源竞速并在系统代理开启时直连。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "修复: 修复同步上游样式后深色主题下启动页与设置页按钮、输入框、下拉框初始发白、下拉列表白底及菜单/提示浮层配色异常的问题。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "修复: 修复首次启动时自动设置中文或窗口模式提前生成 options.txt 导致 Default Options、Configured Defaults 等整合包默认配置失效的问题。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 修复跨 MC 版本升级实例时部分 Mod 无法检测更新、Mod 更新可能错更到更高 MC 版本、并发更新 Mod 临时文件冲突及「实用」筛选标签显示为「改良」的问题。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 同步上游整合包安装命名确认、资源简介中文翻译开关、卡片圆角阴影与多项底层稳定性改进。"))
            End If
            If LastVersion < 509 Then 'PCL Harness 3.14.3
                FeatureCount += 4
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化: 动画引擎改为按显示器刷新率同步驱动，高刷屏幕满帧流畅且空闲零 CPU 占用；重构滚轮平滑滚动并消除启动首帧卡顿。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增: 顶部导航栏与首页「正版 / 离线」切换加入迅捷非线性弹性滑动胶囊动画。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 冷启动桌面图标改为独立线程快速淡入与无缝淡出，且不拖慢启动速度。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 社区资源网络图标异步加载新增柔和淡入，联机页失败操作区与进度条增加平滑过渡。"))
            End If
            If LastVersion < 508 Then 'PCL Harness 3.14.2
                FeatureCount += 2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化: 内嵌依赖改用按需 GZip 解压加载，程序本体体积由约 6.15 MB 缩减至约 4.33 MB（减少约 30%），冷启动更轻快。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "修复: 增强自动更新文件替换逻辑，支持自动解除只读属性与重命名交换回退，并在失败时保留真实系统报错与错误码便于排查。"))
            End If
            If LastVersion < 507 Then 'PCL Harness 3.14.1
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "修复: 自动更新退出时不再调用隐藏 PowerShell 清理临时更新包，改为下次启动时自动清理，避免触发杀毒软件拦截提示。"))
            End If
            If LastVersion < 506 Then 'PCL Harness 3.14.0
                FeatureCount += 5
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增: 重写联机模块，支持常驻好友网络与口令分享、MC 局域网免管理员自动桥接，内置官方跳板兜底与强制中继模式切换。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增: 联机成员自动套用 MC 账号昵称并标记正版 / 离线 / 外置与重名撞名，辅助操作改为图标按钮并优化暗色取消键。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增: 插件框架升级至 API v13，新增实例只读查询、游玩会话与崩溃报告事件及结构化页面切换，同步更新插件 SDK。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 重写「关于与鸣谢」页面文案与版权许可声明，更新开发者信息并补全 EasyTier 许可条目。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 限制跨版本更新提示弹窗的展示条数与长度，多余改动归入末行汇总，并修复跨版本排序倒挂与重复计数问题。"))
            End If
            If LastVersion < 505 Then 'PCL Harness 3.13.6
                FeatureCount += 4
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 社区资源列表（Mod、整合包、资源包、光影、数据包）加载提速：官方与镜像源自动对冲竞速并记住较快线路，默认首页支持本地缓存秒开与切页预加载。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 双源搜索不再干等较慢来源，优先展示先返回的列表并在后台补充另一来源；已向下滚动或悬停浏览时不跳屏，通过顶部提示条与左下角提示通知手动合并。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 社区资源图标改用轻量连接池、并发去重、内存缓存与缩略图竞速加载，并增加首屏预取与滚动提前加载，图片展示更快且切页不闪烁。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 更新程序文件详细属性中的文件版本、产品版本与版权信息，使其与当前版本一致。"))
            End If
            If LastVersion < 504 Then 'PCL Harness 3.13.5
                FeatureCount += 3
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 版本列表加载大幅提速：非标准版本也能稳定命中缓存、不再重复读取大体积版本包；仅在必要时才读取版本压缩包，并合并版本配置写入与切页预加载，冷加载与热加载耗时均显著降低。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 修复错误版本在版本列表缓存中重复校验、修复后不移出错误分组以及增量加载在删除或重命名版本时误回退全量重扫的问题。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 统一插件信任状态与联网授权记录的并发读写与持久化，加固插件文件路径通配匹配，修复整合包导出时复制当前启动器文件的问题，并清理上游残留的赞助与旧版更新入口。"))
            End If
            If LastVersion < 503 Then 'PCL Harness 3.13.4
                FeatureCount += 3
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 版本列表加载提速：版本文件夹未变时直接复用缓存，新增版本时只加载新增部分并复用已有版本，不再每次重读全部版本。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 版本缓存现在会校验结构、重复、路径和卡片数量，异常时回退全量重扫；带 .pclignore 的目录不再走缓存捷径，缓存中也保留卡片分类与 Quilt 加载器版本。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 自动更新只认官方 Release 的版本号与 SHA-256，校验版本号、下载地址和文件哈希，覆盖前再复核，失败保留旧版本；自删除改用 PowerShell 编码命令，不再拼接 cmd.exe 命令。"))
            End If
            If LastVersion < 502 Then 'PCL Harness 3.13.3
                FeatureCount += 2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 首次启动结果页「放弃迁移并重启」的待清理标记已移出会被清空的目录，并改用带令牌的状态机；重启失败或等待旧进程超时均可撤销请求，无法撤销时会明确提示需要手动删除的标记路径。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 放弃迁移清理前会校验 PCLHarness 与用户数据目录的根目录、符号链接与目录联接、空 AppData 及盘根；启动被阻止时弹窗列出全部问题，清理仍有残留时弹窗列出前 5 项并把完整列表写入日志。"))
            End If
            If LastVersion < 501 Then 'PCL Harness 3.13.2
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 首次启动自动迁移旧 PCL 数据后的结果页新增「放弃迁移并重启」，确认后会清空 PCL Harness 自己的配置、用户数据与注册表并以全新的首次启动状态重启，旧 PCL 的数据保持原样。"))
            End If
            If LastVersion < 500 Then 'PCL Harness 3.13.1
                FeatureCount += 2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: 修正「你知道吗」提示中与实际不符的说明，涉及 F11 用途、预设入口、插件设置、联机页面插件、数据目录、首次迁移、百宝箱清理与自定义下载位置。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 「你知道吗」提示与冷知识文案整体口语化重写，新增 13 条冷知识，并移除未使用的预设提示代码。"))
            End If
            If LastVersion < 499 Then 'PCL Harness 3.13.0
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 插件 API 升级到 v12，插件可获取 HTTP 响应的状态码、响应头、最终地址与响应体，并新增 Host.Downloads 任务表查看插件下载与启动器内建下载的实时状态。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 宿主事件改为后台按发布顺序逐个投递，并带上递增的事件编号与 UTC 时间，旧的事件订阅写法保持兼容。"))
            End If
            If LastVersion < 498 Then 'PCL Harness 3.12.4
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 支持 Prism / MultiMC 整合包自带的 mod 清单，按清单把 mod 从 Modrinth 的公开地址下载回来，不必整包塞进压缩包，分发体积能明显变小。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 清单下载会逐个校验 sha1，已存在且一致的文件直接跳过；下载失败只删除临时文件，不会破坏已有文件。"))
            End If
            If LastVersion < 497 Then 'PCL Harness 3.12.3
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 部分 Prism / MultiMC 整合包里同一个支持库存在多个版本（例如 text2speech 的 1.10.3 与 1.11.3、config 的 1.2.1 与 1.4.10、jline 的 3.5.1 与 4.7.0），合并组件补丁时后出现的条目会整条覆盖前面的，Windows 上留下的那条又被系统规则过滤掉，进游戏会报缺少类；现在多个版本都会保留，由启动时按规则和版本去重决定取哪个。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 整合包的组件补丁只改规则、不带下载信息时，会把基础条目里的下载地址覆盖掉；现在会自动沿用原有的下载信息。"))
            End If
            If LastVersion < 496 Then 'PCL Harness 3.12.2
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 支持库只带 macOS / Linux 原生库、没有 Windows 分类器时，主 jar 以前会被一起丢掉，这类整合包启动会报缺类；现在主 jar 仍会进入类路径。"))
            End If
            If LastVersion < 495 Then 'PCL Harness 3.12.1
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 整合包里的支持库同时带主 jar 和原生库分类器时（例如被组件补丁改过的声音库、LWJGL），以前只下载原生库、主 jar 被丢掉，进游戏会报缺少类；现在两者都会下载，主 jar 重新进入类路径。"))
            End If
            If LastVersion < 494 Then 'PCL Harness 3.12.0
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 支持导入 Prism / MultiMC 的「组件补丁」整合包——包里只带组件补丁和配置时，启动器把它们合成成一份版本 json 再安装，客户端、支持库和资源会自动按合成结果补齐。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 库文件下载失败会自动换源重试（原地址 → bmclapi → 官方库站 → Maven 中央），连接超时也按实测网速动态计算，第三方镜像抖动时不再干等半分钟。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 某个旧版本实例的安装清单里带着当前不认识的加载器键时，版本列表会退回全量重扫，20 个实例从不到 1 秒变成 8～18 秒；现在只忽略那一份清单继续用缓存。"))
            End If
            If LastVersion < 493 Then 'PCL Harness 3.11.0
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 插件 API 升到 v11——任务结束可以只订阅自己这次任务的结果、装整合包前能拿到可选文件清单、能指定装进已有实例、能直接给一个 http(s) 地址安装，老插件不受影响。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 支持安装 Quilt 整合包，实例列表与版本信息会把 Quilt 实例单独标出来。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "变更: 插件发起多个整合包安装时改为排队执行，不会两个任务交叉写同一个实例目录。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "变更: 介绍页与文档的插件框架说明更新到 API v11。"))
            End If
            If LastVersion < 492 Then 'PCL Harness 3.10.15
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 插件装整合包之前可以先拿到包里的可选文件清单，自己挑要装哪些；CurseForge 与 Modrinth 整合包都支持。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "变更: 插件静默安装整合包时不再弹出可选文件确认，只按插件给定的清单装；你自己点「下载 → 安装整合包」时仍然逐项询问。"))
            End If
            If LastVersion < 491 Then 'PCL Harness 3.10.14
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 插件可以把文件下到实例以外的地方——批量下载新增三种目标基准：当前实例目录、插件自己的数据目录、声明过的绝对路径，导出整合包、缓存、日志打包不用再先落实例再手动搬。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "变更: instance.write 只在真的往实例里写文件时才需要；整批都下到插件数据目录或已授权路径时，没有这项权限的插件也能下载。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: 声明了 files 权限的插件不会再失去实例写入能力——两类权限取并集，实例目录照旧可写。"))
            End If
            If LastVersion < 490 Then 'PCL Harness 3.10.13
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 插件可以给网络请求加自定义请求头，并可以用 GET、HEAD、POST 发请求，私有源或需要鉴权的镜像不用再拼接 URL 参数。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增: 插件批量下载支持批次级请求头，单个文件也可以再加自己的头，同名时以文件自己的为准。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "安全: 自定义请求头只会发往与下载地址同一主机，跳转到其它主机时自动去掉，避免把凭据带到第三方；Host、Range、Content-Length 这类由启动器管理的头不允许插件覆盖。"))
            End If
            If LastVersion < 489 Then 'PCL Harness 3.10.12
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 首次启动时的默认窗口宽度下，标题栏右侧的「Harness」徽标不会再在完全放得下时提前收成「H」；现在只有内置导航确实放不下时才收缩。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 插件页去掉「开发说明」分区，插件开发文档统一看 SDK 包里的 PLUGIN-DEV.md；左侧分区简化为「插件管理 / 插件设置 / 控制台」。"))
            End If
            If LastVersion < 488 Then 'PCL Harness 3.10.11
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 插件批量下载可设置单请求连接超时与读取超时（1000–600000 毫秒，默认 15 秒）、整批速度上限（字节/秒），以及同时下载的文件数（1–8，默认 1）。"))
            End If
            If LastVersion < 487 Then 'PCL Harness 3.10.10
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 插件签名支持覆盖整包 DLL 清单（v2 签名）；目录插件里未被清单覆盖的依赖会被拒绝加载，插件卡片标注「部分依赖未被覆盖（已降级）」，不再用一个入口 DLL 代表整包。"))
            End If
            If LastVersion < 486 Then 'PCL Harness 3.10.9
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化: 启用插件时的权限确认窗只显示一行摘要；3 项及以上权限收进「查看详情」，1–2 项直接平铺；插件卡片上的权限只显示数量，想细看时点「重新确认权限」。"))
            End If
            If LastVersion < 485 Then 'PCL Harness 3.10.8
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: 启用未签名或发布者未知的插件时一定会给出说明——零权限插件改为确认框，已确认过权限的插件在提示条里标注未签名/发布者未受信任，不会再悄悄启用。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化: 首次运行自动生成 Plugins\publishers.json（内置官方发布者公钥），换机或重装后已签名插件不会全部变成未知发布者。"))
            End If
            If LastVersion < 484 Then 'PCL Harness 3.10.7
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 插件批量下载支持断点续传——设置 PluginDownloadOptions.Resume 后，下载中断会在目标位置留下 .pcldownload 半截文件，下次从断点继续；服务器忽略范围请求或内容长度变化时自动退回整份重下。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增: PluginTaskHandle.CancelFile 可以只取消一个文件——排队中的直接跳过，正在下载的立即中断，同批其它文件照常完成；旧的单 URL 下载路径不支持逐文件取消。"))
            End If
            If LastVersion < 483 Then 'PCL Harness 3.10.6
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化: 插件改为按依赖层并行加载（每层最多 4 个同时进行），依赖顺序与 OnLoad 10 秒超时都不变，启动等待时间从所有插件耗时之和降到依赖链上最长的一环。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "说明: 同层并行时日志里不同插件的 OnLoad 顺序不固定，插件不要假设别的插件已经加载完；需要顺序请用 plugin.json 的 dependencies 声明。"))
            End If
            If LastVersion < 482 Then 'PCL Harness 3.10.5
                FeatureCount += 2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 插件全部加载完成（或超时跳过）后才触发启动就绪事件，慢插件不会再让 OnLauncherReady 永远收不到。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: 插件加载或重扫进行中启用插件会排队到本轮结束再补加载，避免并发加载、卸载与重复 OnLoad。"))
                BugCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: 插件页勾选启用不再阻塞界面；禁用插件后页头「已启用」计数立即更新。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化: 热重载、插件市场安装、插件导入与卸载后的刷新统一走后台加载，慢插件不再卡住这些操作。"))
            End If
            If LastVersion < 481 Then 'PCL Harness 3.10.4
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 打开插件页不再卡住——插件的扫描与加载改到后台进行，页面立即显示，并在加载期间给出「正在后台加载插件…」提示。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: 插件的 OnLoad 最多等 10 秒，超时只跳过该插件并在插件卡片上说明原因，不会再把整个启动器界面卡死。"))
            End If
            If LastVersion < 480 Then 'PCL Harness 3.10.3
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 插件批量下载支持有序备用源（AltUrls）——主源 404 / 410 / 内容校验失败时自动换下一个镜像，每个文件最多尝试 3 次，失败时列出逐个源的诊断原因。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "变更: 单次批量下载新增 16 GiB 宿主硬上限，插件只能把上限调低；超出时在联网前直接报 TooLarge，不会静默截断。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化: 多源下载的进度按已接收字节取高水位，换源不回退，校验通过并写盘完成后才显示 100%。"))
            End If
            If LastVersion < 479 Then 'PCL Harness 3.10.2
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增: 插件批量下载时可以逐文件收到进度回调；启动游戏前后也能收到同步钩子，超时不会拖住启动。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: 启动器所在目录没有写入权限时，自动更新不再假装成功——下载完就提示，替换失败也会在下次启动时告知。"))
            End If

            If LastVersion < 478 Then 'PCL Harness 3.10.1
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增: 插件导出整合包可以选择格式——Modrinth（.mrpack）、CurseForge（manifest.json）或纯压缩包。"))
            End If
            If LastVersion < 477 Then 'PCL Harness 3.10.0
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增: 插件 API v10——可以把一批下载交给启动器（经过镜像与校验）、可以往当前实例写文本文件、可以把实例导出成 Modrinth 整合包。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增: 插件能查询当前下载源，并把官方地址换算成镜像地址，不必自己维护镜像表。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "安全: 没有 files 权限的插件不再能往实例目录写文件；需要写入的插件要声明 instance.write，导出整合包要声明 modpack.export。"))
            End If
            If LastVersion < 476 Then 'PCL Harness 3.9.12
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 没有 files 权限的插件此前能往游戏实例目录里写任意文件（包括改版本 json、覆盖 mods 里的 jar），现在实例目录只能读，写文件必须声明新增的 instance.write 权限。"))
            End If
            If LastVersion < 475 Then 'PCL Harness 3.9.11
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化: 下载页里 Forge / NeoForge 版本列表不再先等官方源 5 秒——官方只试 1 秒，连不上就直接走镜像，列表从 5.3 秒缩到约 1.2 秒。"))
            End If
            If LastVersion < 474 Then 'PCL Harness 3.9.10
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: 安装 NeoForge / Forge 时不再先连官方 Maven 白等十几秒——加载器的库文件改为镜像优先，官方源留作兜底。"))
            End If
            If LastVersion < 473 Then 'PCL Harness 3.9.9
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 插件可以识别并安装整合包——Host.InspectModpack 读格式/版本/加载器/文件数，Host.InstallModpack 交给宿主任务系统安装，进度与取消都在任务栏里。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 权限 modpack.install（中风险）；插件接口版本 ApiVersionUi 8 → 9。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 整合包安装失败会清掉本次新建的实例目录；含 .. 的条目在解压前就被拒绝；加载器 Failed 时不再谎报成功。"))
            End If
            If LastVersion < 472 Then 'PCL Harness 3.9.8
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 窗口变窄时自编版标识收缩成 PCL │ H，不再整块消失，也不会压到左边第一个入口；扩张回去有 240ms 的宽度过渡。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 慢慢拉窗口时标识会在阈值上反复抖动、展开时先弹出来再缩回去。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 插件新增 Host.OpenUrl，用系统浏览器打开网页；只接受 http / https。"))
            End If
            If LastVersion < 471 Then 'PCL Harness 3.9.7
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 鼠标反复划过「更多」按钮和菜单条目时，悬停底色会一层层累加、越变越白；提示框也不会再挂在按钮上不走。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 圆按钮的箭头偏右、圆盘比旁边的胶囊矮 1px，看着跟其它入口不齐。"))
            End If
            If LastVersion < 470 Then 'PCL Harness 3.9.6
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 标题栏插件入口放不下时自动折叠进「更多」菜单，不再压住最小化 / 关闭按钮，也不再被窗口边缘裁掉。"))
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 「更多」是圆形按钮，点开是带图标的下拉菜单，当前页的入口被折叠时按钮会点亮。"))
            End If
            If LastVersion < 469 Then 'PCL Harness 3.9.5
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 内存优化改为系统级——点击后先提示再申请一次管理员权限，把不需要的系统进程工作集交还系统；取消授权或失败时自动降级为只清理启动器自身。"))
            End If
            If LastVersion < 468 Then 'PCL Harness 3.9.4
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "移除: 设置页的「匿名数据收集」开关与关于页的相关说明。这个开关其实从未真正上报过任何数据，留着只会让人误以为数据被收集。"))
            End If
            If LastVersion < 467 Then 'PCL Harness 3.9.3
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 插件页的「下载插件市场」改由启动器直接下载并安装，右下角有进度与取消，装完当场生效。"))
            End If

            If LastVersion < 466 Then 'PCL Harness 3.9.2
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 插件页「插件目录」卡片多了「下载插件市场」按钮，没有市场插件时可以直接去发布页下载。"))
            End If

            If LastVersion < 465 Then 'PCL Harness 3.9.1
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 从插件市场卸载插件时会把插件目录移入 Windows 回收站，可从回收站还原。"))
            End If

            If LastVersion < 464 Then 'PCL Harness 3.9.0
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "移除: 下载与联机功能，启动器只保留启动、设置、更多与插件相关页面。"))
            End If

            If LastVersion < 463 Then 'PCL Harness 3.8.4
                FeatureCount += 2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化: 卸载插件会一并清掉它的权限记录，重新装回来按新插件处理，会重新弹权限确认框（手工删掉插件目录也一样）。"))
                BugCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 插件目录已不存在时，残留的权限记录会在重新扫描时自动清理，不会再出现「装回来的插件默认已受信任」。"))
            End If

            If LastVersion < 462 Then 'PCL Harness 3.8.3
                FeatureCount += 2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 启用/停用插件、回滚、重新加载后页面不再跳回顶部，停在原来的位置。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化: 点「重新扫描」后插件列表会像切换页面那样逐项淡入，不再整块闪一下。"))
                BugCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 回滚点统一按插件 id 命名；旧版按目录名命名的备份也能被找回（目录名和 id 不一样时之前找不到）。"))
            End If
            If LastVersion < 461 Then 'PCL Harness 3.8.2
                FeatureCount += 4
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增: 两个插件用同一个同名 DLL 时不再共享同一份程序集，各自独立加载，互不干扰（安全审计 R10）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化: 权限确认改成「点一次就记住」，卡片上新增「重新确认权限」可以撤销；权限清单变了仍会重新询问（R5）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化: 零权限插件启用时只显示一条提示，不再弹确认框（R5）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: 插件下载接口会返回具体失败原因（未授权、主机被拒、路径被拒、超过 512 MB），失败时自动清掉半截文件（R9）。"))
                BugCount += 1
            End If
            If LastVersion < 460 Then 'PCL Harness 3.8.1
                FeatureCount += 4
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 没有声明 plugins 权限的插件不能再导入/启用其他插件（安全审计 R1）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: net 写成 true 时按「任意主机」放行，字符串/数组按主机列表处理（N1）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 待生效更新若权限清单有变化，会自动停用并提示重新确认（R3）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: 签名状态按真实校验结果展示；插件 API 不能替用户启用中高风险插件（R2/R6）。"))
            End If
            If LastVersion < 459 Then 'PCL Harness 3.8.0
                FeatureCount += 5
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: 没写 permissions 的插件不再拥有全部权限，改为「没有任何权限」（安全审计 V1）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复: files 的对象写法里空列表改为「该方向一律拒绝」，不再等于不限制（V2）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: net 空 hosts 不再放行、重定向逐跳校验、下载补 net 权限与体积上限（V4/V7）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复: 签名覆盖权限清单，改动清单会校验失败并拒绝加载（V3/V8）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: args / plugins 权限升为中风险；插件目录清理改为移入回收站。"))
            End If
            If LastVersion < 458 Then 'PCL Harness 3.7.9
                FeatureCount += 3
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增: 插件可以列出并切换当前游戏实例（Instances.List / Selected / Select，新增 instance.select 权限）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增: 插件可以列出模组/资源包/光影，并启用或禁用它们（Mods.List / SetModEnabled，新增 mods.read / mods.write 权限）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 插件目录的过期清理与旧回滚点改为移到回收站，误删还能找回。"))
            End If
            If LastVersion < 457 Then 'PCL Harness 3.7.8
                FeatureCount += 1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化: 风险和权限只确认一次——中/高风险插件在醒目窗里已经逐条列出权限，确认后不再弹「启用插件前确认权限」。"))
            End If
            If LastVersion < 456 Then 'PCL Harness 3.7.7
                FeatureCount += 3
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化: 中风险权限也改用醒目风险提示框——不再走普通确认框，而是和高风险一样先弹一次，只是配色换成黄色。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 中风险里只有 instance.install 和 account 会写明「可能的后果」，skin / launch / settings.global 三条不再重复说明。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 启动时只有高风险会再弹一次红框，中风险不在每次启动时打扰。"))
            End If
            If LastVersion < 455 Then 'PCL Harness 3.7.6
                FeatureCount += 2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化: 醒目风险提示只对高风险权限出现——中风险权限不再额外弹一道，直接由权限确认框逐条说明，避免同一个窗口重复两次。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化: 中风险权限不再重复写「可能的后果」，只有高风险权限才写明后果。"))
            End If
            If LastVersion < 454 Then 'PCL Harness 3.7.5
                BugCount += 3
                FeatureCount += 6
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：ui / events 权限现在真的会拦——没声明 ui 的插件不会注册任何页面、入口、设置或卡片，没声明 events 的插件收不到任何启动器事件。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：新插件（minApiVersion ≥ 7）必须在清单里显式声明权限，不再像旧插件那样默认全开；旧插件保持原有行为。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：插件 API v7 —— 实例信息（instance.read）、游戏日志与崩溃报告（logs.read）、换肤（skin）、装模组/资源包（instance.install）、启动游戏（launch）、账号信息（account）、全局设置只读（settings.global）。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：中高风险权限的醒目风险提示——启用这类插件时逐条列出「会产生的后果」，按钮是「我已了解风险，并愿意继续」和「取消」；启动时也会对已启用的这类插件弹一次提示，取消则自动禁用。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：权限确认框多了「不再提醒并启用」，勾过之后启用该插件不再弹窗；插件权限有变化时会重新询问。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：Host.ListLogs / Host.ReadLog 可以列出并读取 logs 与 crash-reports 里的文件，方便插件做启动失败分析。"))
            End If
            If LastVersion < 453 Then 'PCL Harness 3.7.4
                BugCount += 1
                FeatureCount += 6
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：插件更新不再要求关掉启动器——正在运行的插件会先放进 Plugins\.pending，下次启动时自动换入；导入结果会提示「重启启动器后生效」。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：插件签名校验——publishers.json 里登记发布者公钥后，卡片会显示「签名有效 / 签名无效 / 未知发布者」，未登记的仍标「未签名」。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：插件回滚——升级会保留上一版，卡片新增「回滚到上一版」，当前版本移入 .trash，回滚后重启生效。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：插件清单支持 update 字段，卡片会标注「已声明更新地址」，插件可用 Host.Plugins.UpdateUrl 读取。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：插件设置页新增「已授权主机」卡片，可以逐个撤销 net.dynamic 放行的主机。"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：启动时自动清理 .trash / .backup / .tmp 里超过 30 天的旧目录；插件卡片的「重新加载」会提示改了代码需重启才生效。"))
            End If
        If LastVersion < 452 Then 'PCL Harness 3.7.3
            FeatureCount += 2
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：插件 API v6.4 —— 插件可以用 Host.Plugins 查看、安装、启停、卸载其他插件（需要 plugins 权限）。"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：网络权限支持 net.dynamic —— 访问清单外的主机时当场询问，允许后长期有效，可随时撤销。"))
        End If
        If LastVersion < 451 Then 'PCL Harness 3.7.2
            FeatureCount += 2
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：开发版 SDK 支持 -SingleFile（把清单写进 DLL，可直接单文件分发导入）与 -Pack（编译后自动打 .pclplugin）。"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：单 DLL 导入时，清单里的权限会一起带过来，启用前仍会逐条确认。"))
        End If
        If LastVersion < 450 Then 'PCL Harness 3.7.1
            BugCount += 1
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：启动器自动更新后，新文件仍带着「网络标记」，下次启动会被 Windows SmartScreen 拦一次；现在更新完成就清除标记。"))
        End If
        If LastVersion < 449 Then 'PCL Harness 3.7.0
            FeatureCount += 2
            FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：插件导入——插件页新增「导入插件…」按钮，支持 .pclplugin、含 plugin.json 的 zip 与单 DLL。"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：把插件包拖进启动器窗口即可导入（与整合包一致），过程与结果都有提示，重名会询问是否覆盖。"))
        End If
        If LastVersion < 448 Then 'PCL Harness 3.6.9
            BugCount += 1
            FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：插件加载成功后自动清零上次会话的失败计数与熔断提示，不再需要手动点「重置失败计数」"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：去掉插件卡片上的「重置失败计数」按钮，恢复插件统一走「重新启用」"))
        End If
        If LastVersion < 447 Then 'PCL Harness 3.6.8
            BugCount += 2
            FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：API v5 插件调用 PluginEventBus.On 时报「找不到方法」——v6 给 On 加了可选参数改变了 CLR 签名，现已补回两参数重载"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：API v5 插件订阅「页面切换」时收到整数而声明的是字符串，导致类型转换异常；事件总线现在按处理器参数类型自动适配"))
        End If
        If LastVersion < 446 Then 'PCL Harness 3.6.7
            FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：插件卡片与权限确认框把「签名」改称「发布者声明（未验证）」，避免被误认为已验签"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：trust.json 升级为 schema 2，权限记录改名为 permissionsHash（旧文件可继续读取并自动升级）"))
            FeatureCount += 2
            BugCount += 0
        End If
        If LastVersion < 445 Then 'PCL Harness 3.6.6
            ' 插件信任：启用前确认权限
            FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：插件启用前会先列出它申请的权限，确认后才加载；权限有变化会再次询问"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：插件卡片会标注「未签名」并显示来源提示，确认记录保存在 Plugins\trust.json"))
            FeatureCount += 2
        End If
        If LastVersion < 444 Then 'PCL Harness 3.6.5
            Logger.Info($"[Update] 版本号 {LastVersion} → {VersionCode}，稍后展示更新日志")
            FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：插件页勾选「启用」后状态没保存（热重载把 plugins.json 当成插件内容，自己写文件又触发重载，来回覆盖成空）"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：插件启用状态改由内存里的权威集合写入，热重载不再重建页面正在用的对象"))
            FeatureCount += 0
            BugCount += 1
        End If
        If LastVersion < 443 Then 'PCL Harness 3.6.4
            Logger.Info($"[Update] 版本号 {LastVersion} → {VersionCode}，稍后展示更新日志")
            FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：实例右键菜单挂到了文件夹上，现在真正出现在「版本选择」里的实例上（含插件菜单项与「实例设置」）"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：去掉窗口右下角那行插件状态灰字，插件状态统一显示在插件页的卡片里"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增：开发版 SDK 附带「实例菜单示例」插件源码，演示 API v6.2 的菜单、后台任务与事件"))
            FeatureCount += 2
            BugCount += 1
        End If
        If LastVersion < 442 Then 'PCL Harness 3.6.3
            FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：插件 API v6.2——实例右键菜单扩展点，插件可以往「启动」页实例列表的右键菜单里加自己的操作（实现 IPclPluginInstanceMenu 即可）"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：插件提供的菜单项在点击时统一隔离异常，出错只记一次失败、不会打断启动器"))
            FeatureCount += 2
            BugCount += 0
        End If
        If LastVersion < 441 Then 'PCL Harness 3.6.2
            'PCL Harness 3.6.2
            FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：插件健康状态——插件管理卡片会显示最近失败次数、最近异常，并可一键「重置失败计数」"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：插件通过接口回调（页面切换、游戏启动/退出、联机、下载、退出前）抛出的异常之前只写日志、不计入熔断；现在统一隔离并计入失败次数"))
            FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化：失败次数写入 Plugins\fuse.json，重启后仍能看到「上次会话连续失败 N 次，已自动禁用」"))
            FeatureCount += 2
            BugCount += 1
        End If
            If LastVersion < 440 Then 'PCL Harness 3.6.1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：欢迎页去掉过期的「需要填 Secrets.json」提示，以及「不依赖官方服务」「凭据留在本地」两条；插件框架说明更新到 API v6"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：插件页左侧「开发说明」不再额外留白，按正常顺序排在最后"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：开发说明里的示例位置改为「开发版 SDK」，并补充 build.ps1 用法"))
                FeatureCount += 3
                BugCount += 0
            End If
            If LastVersion < 439 Then 'PCL Harness 3.6.0
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：插件连续出错 3 次会自动禁用，并在列表里标记「已熔断」，重新启用即清零重试"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：插件管理改成卡片式布局，每个插件一块，显示作者、状态、权限、依赖与最近事件，并提供「打开文件夹」「事件记录」"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：插件页左侧分区改名为「插件管理 / 插件设置 / 控制台 / 开发说明」，开发说明固定在最底部"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：控制台日志框缩短，命令按钮不再被挤出窗口；开发说明补充 v6 事件、服务、任务、熔断与示例说明"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：插件的事件总线收不到「页面切换」事件（之前只在代码里广播，真实导航没有触发）"))
                FeatureCount += 4
                BugCount += 1
            End If
            If LastVersion < 438 Then 'PCL Harness 3.5.1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：开发模式改成插件页左侧独立的分区，不再和插件列表挤在一起"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：开发模式的控制台日志从顶部开始向下填充，并始终滚动到最新一行"))
                FeatureCount += 2
                BugCount += 0
            End If
            If LastVersion < 437 Then 'PCL Harness 3.5.0
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：插件 API v6——事件总线覆盖启动器就绪、页面切换、游戏启动前后与退出、版本切换、主题切换、联机、下载、关闭前，共 13 类事件，支持优先级和一次性订阅"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：插件之间可以注册和取用服务（Host.Services），插件卸载时自动清理它注册的内容"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：插件可以起后台任务（Host.Tasks.Run），任务会出现在「任务管理」里，可以显示进度、可以取消"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：插件页的「开发模式」——实时日志窗口和命令回显（help / events / plugins / services / tasks / emit / clear）"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：插件基类 PclPluginBase，只需 Overrides 自己关心的事件，不用把 7 个接口全部实现一遍"))
                FeatureCount += 5
                BugCount += 0
            End If
            If LastVersion < 436 Then 'PCL Harness 3.4.14
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：联机页 TUN 勾选框与旁边文字不同步的进入动画（现在方框和文字一起淡入）"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：「用上次端口直接开房」按钮与 TUN 勾选框的间距，不再挤在一起"))
                FeatureCount += 1
                BugCount += 1
            End If
            If LastVersion < 435 Then 'PCL Harness 3.4.13
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：正版登录页未登录时不再显示一长串说明，具体步骤由登录弹窗给出"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：首次启动时会尝试从旧版开源构建导入正版登录信息（官方 PCL 的加密数据无法解密，需要重新登录一次）"))
                FeatureCount += 2
                BugCount += 0
            End If
            If LastVersion < 434 Then 'PCL Harness 3.4.12
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：微软正版登录正式可用——AppID 已通过 Mojang 审核，登录页不再提示「审核中」"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：正版登录失败时的提示改为按真实原因说明（账号没买 Java 版 / 代码输错了账号等）"))
                FeatureCount += 2
                BugCount += 0
            End If
            If LastVersion < 433 Then 'PCL Harness 3.4.11
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：TUN 提权重启后现在会自动跳回联机页，并且「用上次端口直接开房」按钮能正常显示和使用（重启前就会记住端口）"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：设置页去掉「启动时自动打开联机页」开关，改成只有提权重启后自动跳转一次"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：TUN 开关的确认框不再卡住勾选动画"))
                FeatureCount += 2
                BugCount += 1
            End If
            If LastVersion < 432 Then 'PCL Harness 3.4.10
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：联机主界面加了「虚拟局域网（TUN）模式」开关，勾选后会提示将自动以管理员身份重启，并在重启前告诉你要在 UAC 窗口点「是」"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：启动时会自动进入联机页（可在设置里关闭），并把上次用的端口做成「用上次端口直接开房」按钮"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：联机页按钮大小统一，「联机诊断」按钮改小；联机设置页精简，去掉贡献节点等无用入口，只保留 P2P 直连"))
                FeatureCount += 3
                BugCount += 0
            End If
            If LastVersion < 431 Then 'PCL Harness 3.4.9
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：开启 TUN 模式后创建/加入房间时，启动器会自动以管理员身份重启，联机模块直接继承管理员权限——不再出现「只有安装虚拟网卡时弹了一次 UAC」这种半吊子状态"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：联机诊断里的启动器权限说明同步更新"))
                FeatureCount += 1
                BugCount += 1
            End If

            If LastVersion < 430 Then 'PCL Harness 3.4.8
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：联机诊断里的「自己的 NAT 类型」不再永远显示「未知」——直连模式关掉了 EasyTier 的 STUN，现在启动器自己做 STUN 探测，能判断是锥形 NAT 还是对称型 NAT"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：每次开房间重新探测 NAT，换网络后不会沿用旧结果"))
                FeatureCount += 1
                BugCount += 1
            End If

            If LastVersion < 429 Then 'PCL Harness 3.4.7
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：直连邀请现在会同时带上外网地址和局域网地址，外网的朋友也能直接加入，不再只给一条连不上的内网地址"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：跨网络加入失败时，会明确提示「邀请里只有内网地址」，并告诉房主该怎么开 UPnP 或端口映射"))
                FeatureCount += 1
                BugCount += 1
            End If

            If LastVersion < 428 Then 'PCL Harness 3.4.6
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：在装有 Hyper-V、WSL、Docker 的电脑上创建房间时，联机模块可能因为端口被系统预留而报「监听端口失败」并崩溃"))
                FeatureCount += 0
                BugCount += 1
            End If

            If LastVersion < 427 Then 'PCL Harness 3.4.5
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：联机页的完成界面加了「联机诊断」按钮，一键生成虚拟地址、监听端口、NAT 类型、与房主的连通性和最近内核日志，可整份复制"))
                FeatureCount += 1
                BugCount += 0
            End If

            If LastVersion < 426 Then 'PCL Harness 3.4.4
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：升级到新版本后启动一定会弹「PCL Harness 已更新至 …」，不再被历史最高版本号记录跳过"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：启动检测更新后如果已是最新版，会提示「当前为最新版 x.x.x」"))
                FeatureCount += 2
                BugCount += 1
            End If

            If LastVersion < 425 Then 'PCL Harness 3.4.3
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增：启动时检测更新会弹出「正在检测更新……」提示，且开始检测的等待时间明显缩短"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：静默更新后启动不再闪出黑色命令行窗口；「PCL Harness 已更新至 …」弹窗恢复显示"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "调整：更新提示里的「稍后」只本次运行内生效；对外版本名统一显示为 PCL Harness（关于页保留「自编版」）"))
                FeatureCount += 3
                BugCount += 0
            End If

            If LastVersion < 424 Then 'PCL Harness 3.4.2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "变更：首次启动改为自动迁移旧 PCL 数据，不再需要逐项勾选"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "变更：迁移完只弹一次结果页，列出本次复制了哪些内容；旧文件不删除、不修改"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：旧 PCL 目录里没有数据时不再弹迁移窗口"))
                FeatureCount += 3
                BugCount += 0
            End If

            If LastVersion < 423 Then 'PCL Harness 3.4.1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增：TUN 模式完成页直接显示「虚拟地址 10.114.114.1:端口」，LAN/公网地址自动收起"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：TUN 模式状态条显示直连/中继、RTT、双方 NAT 类型，鼠标悬停延迟图标可看详情"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：区分「网络没通」和「游戏端口没开」——房主没开房间、朋友连不上时给出具体提示"))
                FeatureCount += 3
                BugCount += 0
            End If

            If LastVersion < 422 Then 'PCL Harness 3.4.0
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增：联机「虚拟局域网（TUN）模式」，任意游戏、任意端口都能直接连（需要管理员权限）"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：TUN 模式下自动创建虚拟网卡，房主固定 10.114.114.1，加入者自动分配 10.114.114.2~254"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：TUN 模式不再需要端口映射，路由器只需放行 EasyTier 监听端口，游戏内直接填虚拟 IP"))
                FeatureCount += 3
                BugCount += 0
            End If

            If LastVersion < 421 Then 'PCL Harness 3.3.1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "修复：微软登录的 Client ID 改为内置，陌生电脑无需再手动配置 Secrets.json"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：更新下载时左下角提示只出现一次，不再常驻（进度看右下角「任务管理」）"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "调整：更新包下载完成后静默替换，退出启动器后下次打开即为新版本，不再自动重启"))
                FeatureCount += 2
                BugCount += 1
            End If
                        If LastVersion < 420 Then 'PCL Harness 3.3.0
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "调整：个性化配色预设精简为 4 个（标准蓝 / 冰蓝 / 海蓝 / 靛青），按钮不再拥挤"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "移除：配色「渐变」滑条，主题固定为纯色（上游许可要求不得改变其他色相）"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "调整：首次启动数据迁移不再复制 Plugins 文件夹（原版 PCL 本身没有插件功能）"))
                FeatureCount += 3
                BugCount += 0
            End If

            If LastVersion < 419 Then 'PCL Harness 3.2.9
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：新版本下载改用左下角 Hint 提示，不再固定占用一行文字"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "        提示会自动消失；进度仍可在右下角「任务管理」查看与取消"))
                FeatureCount += 1
                BugCount += 0
            End If

        If LastVersion < 418 Then 'PCL Harness 3.2.8
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增：下载新版本时会显示在任务管理里，右下角显示进度圆环，可随时手动取消"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：左下角显示新版本下载进度，下载完成后提示「退出启动器时自动更新」"))
                FeatureCount += 2
                BugCount += 0
            End If

            If LastVersion < 417 Then 'PCL Harness 3.2.7
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增：更新设置选「在有新版本时自动下载」时，后台静默下载并在退出启动器时替换、重启"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "调整：关于与鸣谢页移除「赞助者」卡片（含赞助作者按钮）"))
                FeatureCount += 1
                BugCount += 0
            End If

            If LastVersion < 416 Then 'PCL Harness 3.2.6
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增：启动器可检查 GitHub Release 并在线更新（优先加速源，官方源备用）"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：更新设置里的「检查更新」按钮可手动检查并下载"))
                FeatureCount += 2
                BugCount += 0
            End If
            If LastVersion < 415 Then 'PCL Harness 3.2.5
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增：插件未启用或缺少清单时，日志会明确提示（扫描完成：共 N 个插件，已启用 M 个）"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：插件文档与 SDK 中的路径、权限、编码说明与宿主实际行为不一致"))
                FeatureCount += 1
                BugCount += 3
            End If
            ' PCL Harness 3.2.5+ 的版本块把已写入 FeatureList 的条目也计入了 FeatureCount/BugCount，
            ' 这里扣除已入列表条数，只保留未列出的额外改动数，避免单版本全量展示仍多出汇总或跨版本双倍计数。
            Dim HarnessExtra As Integer = Math.Max(0, FeatureCount + BugCount - FeatureList.Count)
            BugCount = Math.Min(BugCount, HarnessExtra)
            FeatureCount = Math.Max(0, HarnessExtra - BugCount)
            If LastVersion < 414 Then 'PCL Harness 3.2.4
                FeatureList.Add(New KeyValuePair(Of Integer, String)(5, "新增：插件 API v5（事件总线、强类型设置、权限白名单、DLL 校验）"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(4, "新增：微软正版登录（设备代码流）"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化：色调限定蓝色系，内置 8 套预设"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：登录 403 被误报为 IP 异常；登录页提示与配置状态不一致"))
                FeatureCount += 6
                BugCount += 3
            End If
            If LastVersion < 411 Then 'Release 2.14.0.0
                FeatureList.Add(New KeyValuePair(Of Integer, String)(5, "新增：允许修改、添加、移除、更新已安装版本的 MC 版本以及各个组件，可从版本设置中进入"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：启动游戏时允许按 Esc 取消"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：允许复制主页的启动日志中的内容"))
                FeatureCount += 19
                BugCount += 26
            End If
            If LastVersion < 408 Then 'Release 2.13.1.1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：版本设置中，添加打开截图文件夹的快捷方式"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：导出整合包时，可以勾选导出光影设置文件"))
                FeatureCount += 23
                BugCount += 28
            End If
            If LastVersion < 406 Then 'Release 2.13.0.1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(4, "新增：重做 Java 管理与相关设置，允许调整 Java 优先级、指定 Java 版本范围等"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化：导出整合包时允许自动导出版本文件夹中的 Java"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化：重做弹出提示的样式以及动画，以更符合现代 UI 审美"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：可能无法安装 OptiFine 26.1.2"))
                FeatureCount += 35
                BugCount += 17
            End If
            If LastVersion < 404 Then 'Release 2.12.8.2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：Windows 7 无法正常联网"))
                FeatureCount += 1
                BugCount += 2
            End If
            If LastVersion < 402 Then 'Release 2.12.8.1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：升级框架到 .NET Framework 4.8"))
                FeatureCount += 35
                BugCount += 21
            End If
            If LastVersion < 398 Then 'Release 2.12.7.3
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：下载游戏、整合包的稳定性"))
                FeatureCount += 1
                BugCount += 5
            End If
            If LastVersion < 391 Then 'Release 2.12.6.2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：会为部分 Forge / NeoForge 选择不支持的 Java"))
                BugCount += 4
            End If
            If LastVersion < 389 Then 'Release 2.12.6.1
                If LastVersion = 387 Then FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：无法使用 Java 25+ 启动 Forge"))
                FeatureCount += 4
                BugCount += 3
            End If
            If LastVersion < 387 Then 'Release 2.12.6
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化：降低 Minecraft 的内存占用"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：Minecraft 使用 Java 25+ 时的一个性能问题"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：无法下载 NeoForge 26.1"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：部分关键词搜不到资源，特别是中文 Mod 搜索经常没有结果"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：老版本 Windows 无法启动游戏"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：连接 Mojang 的服务可能失败，提示错误码 421"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：无法访问爱发电"))
                FeatureCount += 24
                BugCount += 19
            End If
            If LastVersion < 383 Then 'Release 2.12.3
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：部分关键词搜不到资源，特别是中文 Mod 搜索经常没有结果"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：下载可能完全卡住，或是下载进度反复回退"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：内存管理设置，可以选择 G1GC、ZGC 或分代 ZGC"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：来自 Modrinth 的文件下载速度"))
                FeatureCount += 15
                BugCount += 16
            End If
            If LastVersion < 381 Then 'Release 2.12.2
                FeatureCount += 3
                BugCount += 13
            End If
            If LastVersion < 379 Then 'Release 2.12.1
                If LastVersion >= 376 Then
                    FeatureList.Add(New KeyValuePair(Of Integer, String)(5, "删除：暂时隐藏联机入口……不过只是暂时关闭，它还会回来的！"))
                End If
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增：适配新的 Minecraft 版本号系统与 Unobfuscated 版本"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：巨幅优化各个下载页面和 Mod 管理页面的性能"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：更换披风时会显示当前使用的披风"))
                FeatureCount += 33
                BugCount += 29
            End If
            If LastVersion < 376 Then 'Release 2.11.2
                'FeatureList.Add(New KeyValuePair(Of Integer, String)(5, "新增：联机功能！"))
                FeatureCount += 32
                BugCount += 21
            End If
        Else
            '5：          FEAT+
            '4：     IMP+ FEAT*
            '3：BUG+ IMP* FEAT-
            '2：BUG* IMP-
            '1：BUG-
            If LastVersion < 412 Then 'Snapshot 2.14.0.0
                FeatureList.Add(New KeyValuePair(Of Integer, String)(5, "新增：允许修改、添加、移除、更新已安装版本的 MC 版本以及各个组件，可从版本设置中进入"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：启动游戏时允许按 Esc 取消"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：允许复制主页的启动日志中的内容"))
                FeatureCount += 19
                BugCount += 26
            End If
            If LastVersion < 410 Then 'Snapshot 2.13.1.1
                If LastVersion = 409 Then FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：更新 Mod 时可能更新成另一个 Mod 加载器的版本"))
                FeatureCount += 2
                BugCount += 6
            End If
            If LastVersion < 409 Then 'Snapshot 2.13.1.0
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：版本设置中，添加打开截图文件夹的快捷方式"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：导出整合包时，可以勾选导出光影设置文件"))
                FeatureCount += 21
                BugCount += 22
            End If
            If LastVersion < 407 Then 'Snapshot 2.13.0.1
                If LastVersion = 405 Then
                    FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：使用部分主页预设时崩溃"))
                    FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：无法删除部分文件夹"))
                    FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：版本设置中指定的 Java 无法被保存"))
                    FeatureCount += 1
                    BugCount += 3
                End If
                FeatureCount += 2
            End If
            If LastVersion < 405 Then 'Snapshot 2.13.0.0
                FeatureList.Add(New KeyValuePair(Of Integer, String)(4, "新增：重做 Java 管理与相关设置，允许调整 Java 优先级、指定 Java 版本范围等"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化：导出整合包时允许自动导出版本文件夹中的 Java"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化：重做弹出提示的样式以及动画，以更符合现代 UI 审美"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：可能无法安装 OptiFine 26.1.2"))
                FeatureCount += 35
                BugCount += 17
            End If
            If LastVersion < 403 Then 'Snapshot 2.12.8.2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：Windows 7 无法正常联网"))
                FeatureCount += 1
                BugCount += 2
            End If
            If LastVersion < 401 Then 'Snapshot 2.12.8.1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：可能无法更换披风"))
                FeatureCount += 8
                BugCount += 6
            End If
            If LastVersion < 399 Then 'Snapshot 2.12.8.0
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：升级框架到 .NET Framework 4.8"))
                FeatureCount += 28
                BugCount += 19
            End If
            If LastVersion < 397 Then 'Snapshot 2.12.7.3
                If LastVersion >= 393 AndAlso LastVersion < 397 Then FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：无法使用自定义隐藏主题"))
            End If
            If LastVersion < 395 Then 'Snapshot 2.12.7.2
                If LastVersion = 393 Then FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：部分个性化功能失效"))
            End If
            If LastVersion < 393 Then 'Snapshot 2.12.7.1
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：允许永久关闭启动页面的快照版提示"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：下载游戏、整合包的稳定性"))
                FeatureCount += 1
                BugCount += 5
            End If
            If LastVersion < 390 Then 'Snapshot 2.12.6.2
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：会为部分 Forge / NeoForge 选择不支持的 Java"))
                BugCount += 4
            End If
            If LastVersion < 388 Then 'Snapshot 2.12.6.1
                If LastVersion = 386 Then FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：无法使用 Java 25+ 启动 Forge"))
                FeatureCount += 4
                BugCount += 3
            End If
            If LastVersion < 386 Then 'Snapshot 2.12.6
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：Minecraft 使用 Java 25+ 时的一个性能问题"))
                If LastVersion = 384 OrElse LastVersion = 385 Then FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：无法正常重命名游戏版本"))
                If LastVersion = 385 Then FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：无法显示 Modrinth 整合包的版本列表"))
                BugCount += 1
            End If
            If LastVersion < 385 Then 'Snapshot 2.12.5
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：无法下载 NeoForge 26.1"))
                If LastVersion = 384 Then
                    FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：下载可能失败，提示任务管理刷新线程出错"))
                    FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：无法保存选择的 Minecraft 文件夹"))
                    FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：使用中文搜索 Mod 时，部分结果会忽略筛选条件"))
                End If
                FeatureCount += 3
                BugCount += 6
            End If
            If LastVersion < 384 Then 'Snapshot 2.12.4
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化：降低 Minecraft 的内存占用"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：部分关键词搜不到资源，特别是中文 Mod 搜索经常没有结果"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：老版本 Windows 无法启动游戏"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：连接 Mojang 的服务可能失败，提示错误码 421"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：无法访问爱发电"))
                FeatureCount += 21
                BugCount += 14
            End If
            If LastVersion < 382 Then 'Snapshot 2.12.3
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "修复：下载可能完全卡住，或是下载进度反复回退"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "新增：内存管理设置，可以选择 G1GC、ZGC 或分代 ZGC"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：来自 Modrinth 的文件下载速度"))
                FeatureCount += 15
                BugCount += 16
            End If
            If LastVersion < 380 Then 'Snapshot 2.12.2
                FeatureCount += 3
                BugCount += 13
            End If
            If LastVersion < 378 Then 'Snapshot 2.12.1
                If LastVersion >= 377 Then
                    FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "修复：在版本列表中存在 OptiFine 时可能无法加载版本列表"))
                    BugCount += 2
                End If
            End If
            If LastVersion < 377 Then 'Snapshot 2.12.0
                If LastVersion >= 373 Then
                    FeatureList.Add(New KeyValuePair(Of Integer, String)(5, "删除：暂时隐藏联机入口……不过只是暂时关闭，它还会回来的！"))
                End If
                FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "新增：适配新的 Minecraft 版本号系统与 Unobfuscated 版本"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：巨幅优化各个下载页面和 Mod 管理页面的性能"))
                FeatureList.Add(New KeyValuePair(Of Integer, String)(1, "优化：更换披风时会显示当前使用的披风"))
                FeatureCount += 33
                BugCount += 29
            End If
            If LastVersion < 375 Then 'Snapshot 2.11.2
                'If LastVersion >= 373 Then
                '    FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化：对联机进行了各种各样的优化，以改善稳定性"))
                '    FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：若有加入者的网络环境比房主更好，会提示可以让那位加入者担任房主"))
                'End If
                FeatureCount += 16
                BugCount += 4
            End If
            If LastVersion < 374 Then 'Snapshot 2.11.1
                'If LastVersion >= 373 Then
                '    FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化：使用离线登录也可以直接加入联机房间了"))
                '    FeatureList.Add(New KeyValuePair(Of Integer, String)(3, "优化：会从所有共享节点中自动选择负载最低的进行中继连接"))
                '    FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：若复制了邀请码，则可以直接快速加入房间"))
                '    FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "优化：关闭 PCL 时总是会提示是否退出联机，防止在关闭 PCL 时无意地关闭或退出了房间"))
                '    FeatureList.Add(New KeyValuePair(Of Integer, String)(2, "新增：允许自定义要连接的节点"))
                'End If
                FeatureCount += 9
                BugCount += 7
            End If
            If LastVersion < 373 Then 'Snapshot 2.11.0
                'FeatureList.Add(New KeyValuePair(Of Integer, String)(5, "新增：联机功能！"))
                FeatureCount += 7
                BugCount += 10
            End If
        End If
        '整理更新日志文本
        Dim IsSingleVersion As Boolean = (LastVersion >= VersionCode - 1)
        Dim Content As String = FormatUpdateLogContent(FeatureList, FeatureCount, BugCount, IsSingleVersion)
        Dim ChangelogUrl As String = GetUpdateLogUrl(LastVersion, VersionCode)
        '输出更新日志
        RunInNewThread(
        Sub()
            If MyMsgBox(Content, "PCL Harness 已更新至 " & VersionBaseName, "确定", "完整更新日志") = 2 Then
                OpenWebsite(ChangelogUrl)
            End If
        End Sub, "UpdateLog Output")
    End Sub

    ''' <summary>
    ''' 将更新日志候选列表整理为弹窗正文：最多保留 MaxItems 条（默认 5 条），
    ''' 若累计字数超过 SoftCharBudget（默认 300 字）则在不少于 MinItems 条（默认 3 条）处提前收口，
    ''' 剩余条目与额外改动/修复统一汇总至末行。
    ''' </summary>
    Friend Shared Function FormatUpdateLogContent(
        Entries As IList(Of KeyValuePair(Of Integer, String)),
        ExtraFeatureCount As Integer,
        BugCount As Integer,
        IsSingleVersionUpgrade As Boolean,
        Optional MaxItems As Integer = 5,
        Optional MinItems As Integer = 3,
        Optional SoftCharBudget As Integer = 300
    ) As String
        Dim Ordered As List(Of KeyValuePair(Of Integer, String))
        If Entries Is Nothing Then
            Ordered = New List(Of KeyValuePair(Of Integer, String))
        ElseIf IsSingleVersionUpgrade Then
            Ordered = Entries.OrderByDescending(Function(f) f.Key).ToList()
        Else
            ' 跨多版本升级时保持最新版本在前的顺序，避免旧版本高权重条目把最新更新挤下去
            Ordered = Entries.ToList()
        End If

        Dim ContentList As New List(Of String)
        Dim TotalChars As Integer = 0
        Dim Limit As Integer = Math.Min(Math.Max(1, MaxItems), Ordered.Count)
        For i As Integer = 0 To Limit - 1
            Dim Text As String = If(Ordered(i).Value, "").Trim()
            If Text.Length = 0 Then Continue For
            If ContentList.Count >= MinItems AndAlso TotalChars + Text.Length > SoftCharBudget Then
                Exit For
            End If
            ContentList.Add(Text)
            TotalChars += Text.Length
        Next

        Dim HiddenCount As Integer = Math.Max(0, Ordered.Count - ContentList.Count)
        Dim SummaryFeatures As Integer = Math.Max(0, ExtraFeatureCount) + HiddenCount
        Dim SummaryBugs As Integer = Math.Max(0, BugCount)

        If ContentList.Count = 0 AndAlso SummaryFeatures = 0 AndAlso SummaryBugs = 0 Then
            ContentList.Add("没有更新日志……")
        ElseIf SummaryFeatures > 0 OrElse SummaryBugs > 0 Then
            Dim Prefix As String = If(ContentList.Count > 0, "另有 ", "")
            Dim FeaturePart As String = If(SummaryFeatures > 0, $"{SummaryFeatures} 项更新与修改", "")
            Dim BugPart As String = If(SummaryBugs > 0, $"修复了 {SummaryBugs} 个 Bug", "")
            Dim Sep As String = If(FeaturePart.Length > 0 AndAlso BugPart.Length > 0, "，", "")
            ContentList.Add($"{Prefix}{FeaturePart}{Sep}{BugPart}，详见完整更新日志")
        End If

        Return "· " & String.Join(vbCrLf & "· ", ContentList)
    End Function

    Friend Shared Function GetUpdateLogUrl(LastVersion As Integer, CurrentVersion As Integer) As String
        If LastVersion >= CurrentVersion - 1 Then
            Return "https://github.com/Badqf/PCL-Harness/releases/latest"
        End If
        Return "https://github.com/Badqf/PCL-Harness/releases"
    End Function

    '窗口加载
    Public IsWindowLoadFinished As Boolean = False
    Private ReadOnly PendingAfterEntryActions As New List(Of Action)

    ''' <summary>
    ''' 将非关键 UI 初始化推迟到窗口入场动画完成后执行，避免首帧卡顿。
    ''' </summary>
    Public Sub RunAfterWindowEntryAnimation(Action As Action)
        If Action Is Nothing Then Return
        RunInUi(
            Sub()
                If IsWindowLoadFinished OrElse AniSpeed >= 100 Then
                    Action()
                Else
                    PendingAfterEntryActions.Add(Action)
                End If
            End Sub)
    End Sub

    Private Sub DrainAfterWindowEntryActions()
        If PendingAfterEntryActions.Count = 0 Then Return
        Dim Batch As List(Of Action) = PendingAfterEntryActions.ToList()
        PendingAfterEntryActions.Clear()
        For Each Act In Batch
            Try
                Act()
            Catch ex As Exception
                Logger.Warn(ex, "窗口入场后延迟回调执行失败")
            End Try
        Next
    End Sub

    '插件全部加载完（可能晚于启动等待窗口）后只播报一次就绪
    Private Shared PluginReadyAnnounced As Integer
    Public Sub New()
        ApplicationStartTick = GetTimeMs()
        '窗体参数初始化
        FrmMain = Me
        FrmLaunchLeft = New PageLaunchLeft
        FrmLaunchRight = New PageLaunchRight
        '版本号改变
        Dim LastVersion As Integer = Settings.Get(Of Integer)("SystemLastVersionReg")
        If LastVersion < VersionCode Then
            '触发升级
            UpgradeSub(LastVersion)
        ElseIf LastVersion > VersionCode Then
            '触发降级
            DowngradeSub(LastVersion)
        End If
        '版本隔离设置迁移
        If Not Settings.HasSaved("LaunchArgumentIndieV2") Then
            If Settings.HasSaved("LaunchArgumentIndie") Then
                Logger.Info("从老 PCL 迁移版本隔离")
                Settings.Set("LaunchArgumentIndieV2", Settings.Get(Of Integer)("LaunchArgumentIndie"))
            ElseIf HasIniKey("Setup", "LaunchVersionSelect") Then
                Logger.Info("从老 PCL 升级，但此前未调整版本隔离，使用老的版本隔离默认值")
                Settings.Set("LaunchArgumentIndieV2", Settings.GetDefault("LaunchArgumentIndie"))
            Else
                Logger.Info("全新的 PCL，使用新的版本隔离默认值")
                Settings.Set("LaunchArgumentIndieV2", Settings.GetDefault("LaunchArgumentIndieV2"))
            End If
        End If
        '刷新主题
        ThemeCheckAll(False)
        '应用外观模式与自定义配色
        ModSecret.IsDarkMode = Settings.Get(Of Integer)("UiColorMode") <> 1
        '色调限定蓝色区间（上游许可：主要色相必须为蓝色），老用户的越界配色在此收敛一次
        Dim RawHue As Integer = Settings.Get(Of Integer)("UiLauncherHue")
        Dim FixedHue As Integer = RawHue.Clamp(200, 230)
        If FixedHue <> RawHue Then
            Settings.Set("UiLauncherHue", FixedHue)
            Logger.Info($"配色色调 {RawHue}° 超出蓝色区间，已收敛为 {FixedHue}°（上游许可要求主要色相为蓝色）")
        End If
        ModSecret.ColorHue = FixedHue
        ModSecret.ColorSat = Settings.Get(Of Integer)("UiLauncherSat").Clamp(0, 100)
        ModSecret.ColorLightAdjust = Settings.Get(Of Integer)("UiLauncherLight")
        ModSecret.ColorHueTopbarDelta = 0 '3.3.0 起移除渐变滑条，固定为纯色
        ThemeRefresh(Settings.Get(Of Integer)("UiLauncherTheme"))
        '注册拖拽事件（不能直接加 Handles，否则没用；#6340）
        [AddHandler](DragDrop.DragEnterEvent, New DragEventHandler(AddressOf HandleDrag), handledEventsToo:=True)
        [AddHandler](DragDrop.DragOverEvent, New DragEventHandler(AddressOf HandleDrag), handledEventsToo:=True)
        '加载 UI
        InitializeComponent()
        Opacity = 0
        '开启管理员权限下的文件拖拽
        If WindowsUtils.HasAdminRole() Then
            Static Helper As New DragHelper
            AddHandler SourceInitialized,
            Sub()
                Dim WpfHelper As New WindowInteropHelper(Me)
                Helper.HwndIntPtrSource = HwndSource.FromHwnd(WpfHelper.Handle)
                Helper.AddHook()
            End Sub
            AddHandler Closing, Sub() Helper.RemoveDragHook()
            AddHandler Helper.DragDrop, Sub() FileDrag(Helper.DropFilePaths)
        End If
        '切换到首页
        If Not IsNothing(FrmLaunchLeft.Parent) Then FrmLaunchLeft.SetValue(ContentPresenter.ContentProperty, Nothing)
        If Not IsNothing(FrmLaunchRight.Parent) Then FrmLaunchRight.SetValue(ContentPresenter.ContentProperty, Nothing)
        PanMainLeft.Child = FrmLaunchLeft
        PageLeft = FrmLaunchLeft
        PanMainRight.Child = FrmLaunchRight
        PageRight = FrmLaunchRight
        FrmLaunchRight.PageState = MyPageRight.PageStates.ContentStay
        '模式提醒
        If BuildType = BuildTypes.Debug Then Hint("[开发者模式] PCL 正以开发者模式运行，这可能会造成严重的性能下降，请务必立即向开发者反馈此问题！", HintType.Red)
        If ModeDebug Then Hint("[调试模式] PCL 正以调试模式运行，这可能会导致性能下降，若无必要请不要开启！")
        '尽早执行的加载池
        McFolderListLoader.Start(0) '为了让下载已存在文件检测可以正常运行，必须跑一次；为了让启动按钮尽快可用，需要尽早执行；为了与 PageLaunchLeft 联动，需要为 0 而不是 GetUuid

        Logger.Info($"第二阶段加载用时：{GetTimeMs() - ApplicationStartTick} ms")
    End Sub
    Private Sub FormMain_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded
        ApplicationStartTick = GetTimeMs()
        AddHandler PanTitle.SizeChanged, AddressOf PanTitle_SizeChanged
        AddHandler PanTitleSelect.SizeChanged, Sub(s, ev) If ev.WidthChanged Then UpdateTitleNavIndicator(False)
        Handle = New WindowInteropHelper(Me).Handle
        '读取设置
        UpdateBackgroundAndTitleBar()
        PageSetupUI.HiddenRefresh()
        PageSetupUI.BackgroundRefresh(False, True)
        MusicRefreshPlay(False, True)
        '扩展按钮
        BtnExtraDownload.ShowCheck = AddressOf BtnExtraDownload_ShowCheck
        BtnExtraBack.ShowCheck = AddressOf BtnExtraBack_ShowCheck
        BtnExtraApril.ShowCheck = AddressOf BtnExtraApril_ShowCheck
        BtnExtraShutdown.ShowCheck = AddressOf BtnExtraShutdown_ShowCheck
        BtnExtraApril.ShowRefresh()
        '初始化尺寸改变
        Dim Resizer As New MyResizer(Me)
        Resizer.addResizerDown(ResizerB)
        Resizer.addResizerLeft(ResizerL)
        Resizer.addResizerLeftDown(ResizerLB)
        Resizer.addResizerLeftUp(ResizerLT)
        Resizer.addResizerRight(ResizerR)
        Resizer.addResizerRightDown(ResizerRB)
        Resizer.addResizerRightUp(ResizerRT)
        Resizer.addResizerUp(ResizerT)
        'PLC 彩蛋
        If RandomInteger(1, 1000) = 233 Then
            ShapeTitleLogo.Data = New GeometryConverter().ConvertFromString("M26,29 v-25 h6 a7,7 180 0 1 0,14 h-6 M83,6.5 a10,11.5 180 1 0 0,18 M48,2.5 v24.5 h13.5")
        End If
        '加载窗口
        ThemeRefreshMain()
        Try
            Height = Settings.Get(Of Integer)("WindowHeight")
            Width = Settings.Get(Of Integer)("WindowWidth")
        Catch ex As Exception '修复 #2019
            Logger.Error(ex, "读取窗口默认大小失败", LogBehavior.Toast)
            Height = MinHeight + 100
            Width = MinWidth + 100
        End Try
        'MinHeight = 50
        'MinWidth = 50
        Topmost = False
        If FrmStart IsNot Nothing Then FrmStart.Close(New TimeSpan(0, 0, 0, 0, 400 / AniSpeed))
        '更改窗口
        Top = (GetWPFSize(My.Computer.Screen.WorkingArea.Height) - Height) / 2
        Left = (GetWPFSize(My.Computer.Screen.WorkingArea.Width) - Width) / 2
        IsSizeSaveable = True
        ShowWindowToTop()
        Dim HwndSource As Interop.HwndSource = PresentationSource.FromVisual(Me)
        HwndSource.AddHook(New Interop.HwndSourceHook(AddressOf WndProc))
        AniStart({
            AaCode(Sub() AniControlEnabled -= 1, 50),
            AaOpacity(Me, Settings.Get(Of Integer)("UiLauncherTransparent") / 1000 + 0.4, 250, 100),
            AaDouble(Sub(i) TransformPos.Y += i, -TransformPos.Y, 600, 100, New AniEaseOutBack(AniEasePower.Weak)),
            AaDouble(Sub(i) TransformRotate.Angle += i, -TransformRotate.Angle, 500, 100, New AniEaseOutBack(AniEasePower.Weak)),
            AaCode(
            Sub()
                PanBack.RenderTransform = Nothing
                IsWindowLoadFinished = True
                Logger.Info($"DPI：{DPI}，系统版本：{Environment.OSVersion.VersionString}，PCL 位置：{PathExe}")
                Dispatcher.InvokeAsync(AddressOf DrainAfterWindowEntryActions, Threading.DispatcherPriority.Background)
            End Sub, , True)
        }, "Form Show")
        'Timer 启动
        AniStart()
        TimerMainStart()
        Dispatcher.InvokeAsync(Sub() UpdateTitleNavIndicator(False), Threading.DispatcherPriority.Loaded)
        '首次启动指引（PCLHarness 独立配置目录 + 旧 PCL 数据迁移）；上次跳过且未改设置时再给一次机会
        '关掉指引后再弹介绍页：两个弹窗不再同时冒出来（介绍页可在 设置 → 启动 里关掉）
        RunInNewThread(
            Sub()
                Threading.Thread.Sleep(900)
                RunInUi(
                    Sub()
                        ModFirstRun.ShowWizardIfNeeded()
                        '更新日志放到介绍页之前：介绍页是独立窗口，会把弹窗盖住（3.4.3 反馈「看不到更新了什么」）
                        If ShowPendingUpdateLog() Then
                            '已经弹过更新日志，介绍页留到下次启动，避免又被盖住
                        Else
                            ModIntro.ShowIfNeeded()
                        End If
                        '只有刚才因为 TUN 需要管理员权限而重启过，才自动跳回联机页（一次性）
                        If Settings.Get(Of Boolean)("LinkJumpOnNextStart") Then
                            Settings.Set("LinkJumpOnNextStart", False)
                            If PageCurrent = PageType.Launch Then PageChange(PageType.Link)
                            Logger.Info("[Link] 提权重启完成，自动跳转到联机页")
                        End If
                    End Sub)
            End Sub, "Startup Dialogs", ThreadPriority.BelowNormal)
        '加载池
        RunInNewThread(
        Sub()
            'EULA 提示
            Const EulaVersion As Integer = 2
            If Settings.Get(Of Integer)("SystemEulaVersion") < EulaVersion Then
                Select Case MyMsgBox(
                    If(Settings.Get(Of Integer)("SystemEulaVersion") = 0,
                        "在使用 PCL 前，请先阅读用户协议与免责声明。",
                        $"PCL 的用户协议与免责声明已更新。{vbCrLf}请阅读更新后的用户协议与免责声明。"),
                        "协议授权", "同意", "拒绝", "查看用户协议与免责声明",
                        Button3Action:=Sub() OpenWebsite("https://shimo.im/docs/rGrd8pY8xWkt6ryW"))
                    Case 1
                        Settings.Set("SystemEulaVersion", EulaVersion)
                    Case 2
                        EndProgram(False)
                End Select
            End If
            '启动加载器池
            Try
                JavaInit() '延后到同意协议后再执行，避免在初次启动时进行进程操作
                Threading.Thread.Sleep(100)
                DlClientListMojangLoader.Start(1) 'PCL 会同时根据这里的加载结果决定是否使用官方源进行下载
                RunCountSub()
                ServerLoader.Start()
                RunInNewThread(AddressOf TryClearTaskTemp, "TryClearTaskTemp", ThreadPriority.BelowNormal)
            Catch ex As Exception
                Logger.Error(ex, "初始化加载池运行失败")
            End Try
            '清理自动更新文件
            Try
                FileUtils.Delete(Paths.BaseThenName & "Plain Craft Launcher 2.exe")
            Catch ex As Exception
                Logger.Warn(ex, "清理自动更新文件失败")
            End Try
            '加载已启用的插件（PCL Harness 插件框架）
            RunInNewThread(
                Sub()
                    Try
                        ModPlugin.Refresh(True)
                        RunInUi(Sub() RefreshPluginNav())
                    Catch ex As Exception
                        Logger.Error(ex, "加载插件失败", LogBehavior.None)
                    End Try
                End Sub, "PluginLoad", ThreadPriority.BelowNormal)
            '插件加载失败时才提示（等插件线程扫完再报，避免被弹窗挡住）
            'v10.3：插件加载已后台化，可能晚于下面 5 秒的等待窗口；就绪事件改为「加载完即播报一次」
            AddHandler ModPlugin.PluginsLoaded, Sub()
                                                     If Not ModPlugin.LoadDone Then Return
                                                     If System.Threading.Interlocked.CompareExchange(PluginReadyAnnounced, 1, 0) <> 0 Then Return
                                                     RunInUi(Sub()
                                                                 ModPlugin.WarnFailed()
                                                                 ModPlugin.RaiseLauncherReady()
                                                             End Sub)
                                                 End Sub
            For i = 1 To 50
                If ModPlugin.LoadDone Then Exit For
                Threading.Thread.Sleep(100)
            Next
            If ModPlugin.LoadDone AndAlso System.Threading.Interlocked.CompareExchange(PluginReadyAnnounced, 1, 0) = 0 Then
                RunInUi(Sub()
                            ModPlugin.WarnFailed()
                            ModPlugin.RaiseLauncherReady()
                        End Sub)
            End If
            '初始化结束后补刷一次插件入口，避免早期刷新被布局重建覆盖
            RunInUi(Sub() RefreshPluginNav())
            '自编版自动更新检查（后台延迟执行，无新版本时不打扰）
            Try
                StartAutoUpdateCheck()
            Catch ex As Exception
                Logger.Warn(ex, "启动自动更新检查失败")
            End Try
        End Sub, "初始化", ThreadPriority.Lowest)

        Logger.Info($"第三阶段加载用时：{GetTimeMs() - ApplicationStartTick} ms")
    End Sub
    '根据打开次数触发的事件
    Private Sub RunCountSub()
        Settings.Set("SystemCount", Settings.Get(Of Integer)("SystemCount") + 1)
    End Sub
    '升级与降级事件
    Private Sub UpgradeSub(LastVersionCode As Integer)
        Logger.Info($"版本号从 {LastVersionCode} 升高到 {VersionCode}")
        Settings.Set("SystemLastVersionReg", VersionCode)
        '检查有记录的最高版本号
        Dim HighestVersionCode As Integer
        Const SettingKey = If(BuildType = BuildTypes.Snapshot, "SystemHighestAlphaVersionReg", "SystemHighestBetaVersionReg")
        HighestVersionCode = Settings.Get(Of Integer)(SettingKey)
        If HighestVersionCode < VersionCode Then
            Settings.Set(SettingKey, VersionCode)
            Logger.Info($"最高版本号从 {HighestVersionCode} 升高到 {VersionCode}")
        End If
        '被移除的窗口设置选项
        If Settings.Get(Of Integer)("LaunchArgumentWindowType") = 5 Then Settings.Set("LaunchArgumentWindowType", 1)
        '修改主题设置项名称
        If HighestVersionCode <= 207 Then
            Dim UnlockedTheme As New List(Of String) From {"2"}
            UnlockedTheme.AddRange(New List(Of String)(Settings.Get(Of String)("UiLauncherThemeHide").ToString.Split("|")))
            UnlockedTheme.AddRange(New List(Of String)(Settings.Get(Of String)("UiLauncherThemeHide2").ToString.Split("|")))
            Settings.Set("UiLauncherThemeHide2", UnlockedTheme.Distinct.ToList.Join("|"c))
        End If
        '重置欧皇彩
        If LastVersionCode <= 115 AndAlso Settings.Get(Of String)("UiLauncherThemeHide2").ToString.Split("|").Contains("13") Then
            Dim UnlockedTheme As New List(Of String)(Settings.Get(Of String)("UiLauncherThemeHide2").ToString.Split("|"))
            UnlockedTheme.Remove("13")
            Settings.Set("UiLauncherThemeHide2", UnlockedTheme.Join("|"c))
            MyMsgBox("由于新版 PCL 修改了欧皇彩的解锁方式，你需要重新解锁欧皇彩。" & vbCrLf &
                     "多谢各位的理解啦！", "重新解锁提醒")
        End If
        '重置滑稽彩
        If LastVersionCode <= 152 AndAlso Settings.Get(Of String)("UiLauncherThemeHide2").ToString.Split("|").Contains("12") Then
            Dim UnlockedTheme As New List(Of String)(Settings.Get(Of String)("UiLauncherThemeHide2").ToString.Split("|"))
            UnlockedTheme.Remove("12")
            Settings.Set("UiLauncherThemeHide2", UnlockedTheme.Join("|"c))
            MyMsgBox("由于新版 PCL 修改了滑稽彩的解锁方式，你需要重新解锁滑稽彩。" & vbCrLf &
                     "多谢各位的理解啦！", "重新解锁提醒")
        End If
        '移动自定义皮肤
        If LastVersionCode <= 161 AndAlso FileUtils.Exists(Paths.BaseThenName & "CustomSkin.png") AndAlso Not FileUtils.Exists(Paths.AppDataThenName & "CustomSkin.png") Then
            FileUtils.Copy(Paths.BaseThenName & "CustomSkin.png", Paths.AppDataThenName & "CustomSkin.png")
            Logger.Info("已移动离线自定义皮肤 (162)")
        End If
        If LastVersionCode <= 263 AndAlso FileUtils.Exists(PathTemp & "CustomSkin.png") AndAlso Not FileUtils.Exists(Paths.AppDataThenName & "CustomSkin.png") Then
            FileUtils.Copy(PathTemp & "CustomSkin.png", Paths.AppDataThenName & "CustomSkin.png")
            Logger.Info("已移动离线自定义皮肤 (264)")
        End If
        '解除帮助页面的隐藏
        If LastVersionCode <= 205 Then
            Settings.Set("UiHiddenOtherHelp", False)
            Logger.Info("已解除帮助页面的隐藏")
        End If
        '单向迁移微软登录结果（#4836）
        If Not Settings.Get(Of Boolean)("CacheMsV2Migrated") Then
            Settings.Set("CacheMsV2Migrated", True)
            Settings.Set("CacheMsV2OAuthRefresh", Settings.Get(Of String)("CacheMsOAuthRefresh"))
            Settings.Set("CacheMsV2Access", Settings.Get(Of String)("CacheMsAccess"))
            Settings.Set("CacheMsV2ProfileJson", Settings.Get(Of String)("CacheMsProfileJson"))
            Settings.Set("CacheMsV2Uuid", Settings.Get(Of String)("CacheMsUuid"))
            Settings.Set("CacheMsV2Name", Settings.Get(Of String)("CacheMsName"))
            Logger.Info("已从老版本迁移微软登录结果")
        End If
        'Mod 命名设置迁移
        If Settings.HasSaved("ToolDownloadTranslate") AndAlso Not Settings.HasSaved("ToolDownloadTranslateV2") Then
            Settings.Set("ToolDownloadTranslateV2", Settings.Get(Of Integer)("ToolDownloadTranslate") + 1)
            Logger.Info("已从老版本迁移 Mod 命名设置")
        End If
        '重置 JVM 参数设置
        If LastVersionCode <= 381 AndAlso Settings.HasSaved("LaunchAdvanceJvm") AndAlso
           Settings.Get(Of String)("LaunchAdvanceJvm").ToString.Replace("-XX:+UseG1GC ", "").Replace("-XX:-UseAdaptiveSizePolicy ", "").Trim = Settings.GetDefault("LaunchAdvanceJvm") Then
            Settings.Reset("LaunchAdvanceJvm")
            Logger.Info("已重置 JVM 参数设置")
        End If
        '输出更新日志
        '只要版本号真的变了就弹一次（不再看「最高版本号」——那个记录会被同版本的其它运行提前拉高，
        '导致静默更新后反而不弹）；更新说明按「旧版本号 → 当前版本号」这段来取。
        If LastVersionCode <= 0 Then Return
        Dim AppliedTag As String = PathTemp & "Update\Applied.txt"
        If IO.File.Exists(AppliedTag) Then
            Try
                IO.File.Delete(AppliedTag)
            Catch
            End Try
        End If
        Logger.Info($"[Update] 版本号 {LastVersionCode} → {VersionCode}，稍后展示更新日志")
        PendingUpdateLogVersion = LastVersionCode
    End Sub
    Private Sub DowngradeSub(LastVersionCode As Integer)
        Logger.Info($"版本号从 {LastVersionCode} 降低到 {VersionCode}")
        Settings.Set("SystemLastVersionReg", VersionCode)
    End Sub

#End Region

#Region "自定义窗口"

    '关闭
    Private Sub FormMain_Closing(sender As Object, e As CancelEventArgs) Handles Me.Closing
        EndProgram(True)
        e.Cancel = True
    End Sub
    ''' <summary>
    ''' 正常关闭程序。程序将在执行此方法后约 0.3s 退出。
    ''' </summary>
    ''' <param name="SendWarning">是否在还有下载任务未完成时发出警告。</param>
    Public Sub EndProgram(SendWarning As Boolean)
        '插件事件（v4）：允许插件拦截关闭
        If SendWarning AndAlso ModPlugin.RaiseClosing() Then Return
        '强行结束下载任务？
        If HasDownloadingTask() Then
            If SendWarning AndAlso MyMsgBox("还有下载任务尚未完成，是否确定退出？", "提示", "确定", "取消") = 2 Then Return
            RunInNewThread(
            Sub()
                Logger.Info("正在强行停止任务")
                For Each Task As LoaderBase In LoaderTaskbar.ToList()
                    Task.Cancel()
                Next
            End Sub, "强行停止下载任务")
        End If
        '关闭联机？
        If FrmLinkMain?.TryExit(Not SendWarning, True) Then Return
        '关闭
        RunInUiWait(
        Sub()
            IsHitTestVisible = False
            If PanBack.RenderTransform Is Nothing Then
                Dim TransformPos As New TranslateTransform(0, 0)
                Dim TransformRotate As New RotateTransform(0)
                Dim TransformScale As New ScaleTransform(1, 1)
                PanBack.RenderTransform = New TransformGroup() With {.Children = New TransformCollection({TransformRotate, TransformPos, TransformScale})}
                AniStart({
                    AaOpacity(Me, -Opacity, 140, 40, New AniEaseOutFluent(AniEasePower.Weak)),
                    AaDouble(
                    Sub(i)
                        TransformScale.ScaleX += i
                        TransformScale.ScaleY += i
                    End Sub, 0.88 - TransformScale.ScaleX, 180),
                    AaDouble(Sub(i) TransformPos.Y += i, 20 - TransformPos.Y, 180, 0, New AniEaseOutFluent(AniEasePower.Weak)),
                    AaDouble(Sub(i) TransformRotate.Angle += i, 0.6 - TransformRotate.Angle, 180, 0, New AniEaseInoutFluent(AniEasePower.Weak)),
                    AaCode(
                    Sub()
                        IsHitTestVisible = False
                        Top = -10000
                        ShowInTaskbar = False
                    End Sub, 210),
                    AaCode(AddressOf EndProgramForce, 230)
                }, "Form Close")
            Else
                EndProgramForce()
            End If
            Logger.Info("收到关闭指令")
        End Sub)
    End Sub
    Private Shared IsLogShown As Boolean = False
    Public Shared Sub EndProgramForce(Optional ReturnCode As ProcessReturnValues = ProcessReturnValues.Success)
        On Error Resume Next
        IsProgramEnding = True
        AniControlEnabled += 1
        ModSecret.ApplyPendingUpdateOnExit()
        If ReturnCode = ProcessReturnValues.Exception Then
            If Not IsLogShown Then
                FeedbackInfo()
                Logger.Info("请在 https://github.com/Badqf/PCL-Harness/issues 提交错误报告，以便于作者解决此问题！")
                IsLogShown = True
                StartProcess(Paths.BaseThenName & "Log1.txt")
            End If
            Thread.Sleep(500) '防止 PCL 在记事本打开前就被掐掉
        End If
        Logger.Info($"程序已退出，返回值：{ReturnCode}")
        ConfigUtils.SaveAll()
        Logger.Instance.Flush()
        If ReturnCode <> ProcessReturnValues.Success Then Environment.Exit(ReturnCode)
        Process.GetCurrentProcess.Kill()
    End Sub
    Private Sub BtnTitleClose_Click(sender As Object, e As RoutedEventArgs) Handles BtnTitleClose.Click
        EndProgram(True)
    End Sub

    '移动
    Private Sub FormDragMove(sender As Object, e As MouseButtonEventArgs) Handles PanTitle.MouseLeftButtonDown, PanMsg.MouseLeftButtonDown
        On Error Resume Next
        If sender.IsMouseDirectlyOver Then DragMove()
    End Sub

    '改变大小
    ''' <summary>
    ''' 是否可以向注册表储存尺寸改变信息。以此避免初始化时误储存。
    ''' </summary>
    Public IsSizeSaveable As Boolean = False
    Private Sub FormMain_SizeChanged() Handles Me.SizeChanged, Me.Loaded
        If IsSizeSaveable Then
            Settings.Set("WindowHeight", Height)
            Settings.Set("WindowWidth", Width)
        End If
        RectForm.Rect = New Rect(0, 0, BorderForm.ActualWidth, BorderForm.ActualHeight)
        PanForm.Width = BorderForm.ActualWidth + 0.001
        PanForm.Height = BorderForm.ActualHeight + 0.001
        PanMain.Width = PanForm.Width
        PanMain.Height = Math.Max(0, PanForm.Height - PanTitle.ActualHeight)
        If WindowState = WindowState.Maximized Then WindowState = WindowState.Normal '修复 #1938
        RefreshTitleSuffixFit()
    End Sub

    ''' <summary>
    ''' 窗口变窄时收缩标题栏的 Harness 徽标，避免徽标被挤压裁切。
    ''' </summary>
    Private Sub PanTitle_SizeChanged(sender As Object, e As SizeChangedEventArgs)
        RefreshTitleSuffixFit()
        FitPluginNav()
    End Sub

    '标识收缩/展开的动画时长，导航折叠与之一致
    Private Const TitleCollapseMs As Integer = 240
    Private SuffixCompactNow As Boolean = False
    '是否已经按真实宽度求过一次值（首次不播动画）
    Private SuffixStateKnown As Boolean = False
    '换字动画的序号，用于丢弃过期的回调
    Private SuffixSwapId As Integer = 0
    '徽标宽度动画进行中：此时暂停导航折叠计算，避免每一帧都改变「更多」按钮的显隐
    Private SuffixLastFitTs As Long
    Private SuffixPendingCompact As Boolean
    Private SuffixDebounce As System.Windows.Threading.DispatcherTimer
    Private SuffixWideBg As Brush
    Private SuffixWideBgSaved As Boolean
    Private SuffixAnimating As Boolean = False
    '完整/紧凑标识的自然宽度（只用 Measure 量一次）
    Private SuffixWideWidth As Double = 0
    Private SuffixNarrowWidth As Double = 0

    Public Sub RefreshTitleSuffixFit()
        If BorTitleSuffix Is Nothing Then Return
        Dim W As Double = ActualWidth
        If W <= 0 Then Return
        Dim LogoTypeNow As Integer = Settings.Get(Of Integer)("UiLogoType")
        If LogoTypeNow <> 1 AndAlso LogoTypeNow <> 2 Then
            PanTitleBrand.Visibility = Visibility.Collapsed
            Return
        End If
        PanTitleBrand.Visibility = Visibility.Visible
        '是否收成 H：按「完整徽标 + 内置导航 + 窗口按钮」能否同时放下判断。
        '徽标在导航左边，导航不会压住它；旧的固定阈值 940 会让首启默认的 900 宽窗口在完全放得下时也收成 H。
        Dim WantCompact As Boolean = Not SuffixFitsExpanded(W)
        'During a drag SizeChanged fires every few tens of ms: only remember the
        'target and apply it 140ms after the drag stops. Animating on every
        'crossing is what made fast drags flicker.
        Dim Ts As Long = System.Diagnostics.Stopwatch.GetTimestamp()
        Dim DeltaMs As Double = If(SuffixLastFitTs = 0, 999.0, (Ts - SuffixLastFitTs) * 1000.0 / System.Diagnostics.Stopwatch.Frequency)
        SuffixLastFitTs = Ts
        If DeltaMs < 80 Then
            SuffixPendingCompact = WantCompact
            If SuffixDebounce Is Nothing Then
                SuffixDebounce = New System.Windows.Threading.DispatcherTimer With {.Interval = New TimeSpan(0, 0, 0, 0, 140)}
                AddHandler SuffixDebounce.Tick, Sub(Sender, Args)
                                                    SuffixDebounce.Stop()
                                                    If SuffixAnimating Then
                                                        SuffixDebounce.Start()
                                                        Return
                                                    End If
                                                    ApplySuffixState(SuffixPendingCompact)
                                                End Sub
            End If
            SuffixDebounce.Stop()
            SuffixDebounce.Start()
            Return
        End If
        ApplySuffixState(WantCompact)
    End Sub

    ''' <summary>
    ''' 完整徽标是否有空间：徽标左侧固定、导航紧随其后，只有内置导航都放不下时才收成 H。
    ''' </summary>
    Private Function SuffixFitsExpanded(W As Double) As Boolean
        If SuffixWideWidth <= 0 Then
            Try
                MeasureSuffixWidths()
            Catch
            End Try
        End If
        If SuffixWideWidth <= 0 Then Return True '量不出宽度时优先显示完整徽标，避免误收成 H
        '左侧品牌区：左边距 + 分隔线 + 徽标 + 右留白
        Dim BrandLeft As Double = If(PanTitleBrand.Margin.Left > 0, PanTitleBrand.Margin.Left, 64)
        Dim LeftBlock As Double = BrandLeft + SuffixWideWidth + 21 + 6
        '右侧窗口按钮：最小化左边到窗口右缘
        Dim RightBlock As Double = 84
        Try
            RightBlock = Math.Max(84, W - BtnTitleMin.TranslatePoint(New Point(0, 0), PanTitle).X + 6)
        Catch
        End Try
        Dim Available As Double = W - LeftBlock - RightBlock - 26
        '内置导航是固定成本
        Dim BuiltIn As Double = 0
        For Each Child As Object In PanTitleSelect.Children
            Dim Btn = TryCast(Child, MyRadioButton)
            If Btn Is Nothing OrElse Btn.Visibility <> Visibility.Visible Then Continue For
            If Val(Btn.Tag) >= 100 Then Continue For
            Btn.Measure(New Size(Double.PositiveInfinity, 27))
            BuiltIn += Btn.DesiredSize.Width
        Next
        '只有内置导航都放不下时才收成 H；插件入口拥挤时折进「更多」即可，不该牺牲完整徽标
        Return Available - BuiltIn - 12 >= 0
    End Function

    '两种标识的自然宽度只在第一次切换时量一次，之后复用，避免每次过渡都改文本再改回来（那会让框先弹一下）
    Private Sub MeasureSuffixWidths()
        Dim OldText As String = LabTitleSuffix.Text
        Dim OldShine As Visibility = RectSuffixShine.Visibility
        '外框重新 Measure 会命中缓存，直接量文本本身再补内边距与描边
        RectSuffixShine.Visibility = Visibility.Collapsed
        LabTitleSuffix.Text = "Harness"
        LabTitleSuffix.Measure(New Size(Double.PositiveInfinity, Double.PositiveInfinity))
        Dim TextWide As Double = LabTitleSuffix.DesiredSize.Width
        SuffixWideWidth = Math.Ceiling((TextWide + 14 + 2) / 0.8) * 0.8
        '紧凑态按需求固定 38.4（= 48 物理像素），不再依赖量出来的数值
        SuffixNarrowWidth = 38.4
        LabTitleSuffix.Text = OldText
        RectSuffixShine.Visibility = OldShine
        BorTitleSuffix.BeginAnimation(FrameworkElement.WidthProperty, Nothing)
        BorTitleSuffix.Width = Double.NaN
    End Sub

    '在完整标识与紧凑标识之间切换：宽度沿曲线收缩/展开，中点换字，合计 TitleCollapseMs
    '紧凑/完整两种外观；早退路径也必须走这里，否则宽度与描边会停在旧状态
    Private Sub ApplySuffixStyle(Compact As Boolean)
        If Not SuffixWideBgSaved Then
            SuffixWideBg = BorTitleSuffix.Background
            SuffixWideBgSaved = True
        End If
        If Compact Then
            '紧凑态不画框：30px 宽的盒子无论描边还是实底都容易被读成"右边被切"，直接只留 H
            BorTitleSuffix.BorderBrush = Brushes.Transparent
            BorTitleSuffix.BorderThickness = New Thickness(0)
            BorTitleSuffix.Background = Brushes.Transparent
            BorTitleSuffix.MinWidth = 0
        Else
            BorTitleSuffix.BorderBrush = New LinearGradientBrush(Color.FromArgb(&H7A, &HD8, &HFF, &HFF), Color.FromArgb(&H40, &HFF, &HFF, &HFF), 0)
            BorTitleSuffix.BorderThickness = New Thickness(1)
            BorTitleSuffix.Background = SuffixWideBg
            BorTitleSuffix.MinWidth = 0
        End If
        BorTitleSuffix.ClipToBounds = True
    End Sub
    Private Sub ApplySuffixState(Compact As Boolean)
        If SuffixStateKnown AndAlso SuffixCompactNow = Compact Then
            '空闲时把文本与宽度强制对齐：上一次过渡的换字定时器可能已被判废，字会卡在旧状态
            If SuffixAnimating Then Return
            If SuffixWideWidth <= 0 Then MeasureSuffixWidths()
            Dim Want As String = If(Compact, "H", "Harness")
            If LabTitleSuffix.Text <> Want Then LabTitleSuffix.Text = Want
            ApplySuffixStyle(Compact)
            RectSuffixShine.Visibility = If(Compact, Visibility.Collapsed, Visibility.Visible)
            BorTitleSuffix.BeginAnimation(FrameworkElement.WidthProperty, Nothing)
            BorTitleSuffix.Width = If(Compact, SuffixNarrowWidth, SuffixWideWidth)
            Return
        End If
        Dim Animate As Boolean = SuffixStateKnown
        SuffixStateKnown = True
        SuffixCompactNow = Compact
        SuffixSwapId += 1
        Dim SwapId As Integer = SuffixSwapId

        ApplySuffixStyle(Compact)

        If Not Animate Then
            BorTitleSuffix.BeginAnimation(FrameworkElement.WidthProperty, Nothing)
            BorTitleSuffix.Width = If(Compact, SuffixNarrowWidth, SuffixWideWidth)
            LabTitleSuffix.Text = If(Compact, "H", "Harness")
            RectSuffixShine.Visibility = If(Compact, Visibility.Collapsed, Visibility.Visible)
            LabTitleSuffix.Opacity = 1
            Return
        End If

        If SuffixWideWidth <= 0 OrElse SuffixNarrowWidth <= 0 Then MeasureSuffixWidths()
        '展开时先换字：宽度由窄变宽，文字被裁剪着逐步露出，避免中点半换字时文字溢出再回缩
        If Not Compact Then LabTitleSuffix.Text = "Harness"
        Dim FromWidth As Double = BorTitleSuffix.ActualWidth
        Dim TargetWidth As Double = If(Compact, SuffixNarrowWidth, SuffixWideWidth)
        If FromWidth <= 0 Then FromWidth = If(Compact, SuffixWideWidth, SuffixNarrowWidth)

        '宽度沿曲线走完：这才是"看得到的收缩/展开"；FillBehavior=Stop 让中断时自动回落
        If FromWidth > 0 AndAlso TargetWidth > 0 AndAlso Math.Abs(FromWidth - TargetWidth) > 0.5 Then
            BorTitleSuffix.BeginAnimation(FrameworkElement.WidthProperty, Nothing)
            BorTitleSuffix.Width = FromWidth
            Dim Shrink As New System.Windows.Media.Animation.DoubleAnimation(FromWidth, TargetWidth, New Duration(TimeSpan.FromMilliseconds(TitleCollapseMs)))
            Shrink.EasingFunction = New System.Windows.Media.Animation.CubicEase With {.EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut}
            Shrink.FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
            BorTitleSuffix.BeginAnimation(FrameworkElement.WidthProperty, Shrink)
        End If

        SuffixAnimating = True
        Dim Half As Integer = TitleCollapseMs \ 2
        AniStart({AaOpacity(LabTitleSuffix, 0, Half, 0, New AniEaseInoutFluent())}, "TitleSuffixFadeOut")
        Dim Timer As New System.Windows.Threading.DispatcherTimer With {.Interval = New TimeSpan(0, 0, 0, 0, Half)}
        AddHandler Timer.Tick, Sub(Sender, Args)
                                   Dim T = DirectCast(Sender, System.Windows.Threading.DispatcherTimer)
                                   T.Stop()
                                   If SwapId <> SuffixSwapId Then Return
                                   If Compact Then LabTitleSuffix.Text = "H"
                                   RectSuffixShine.Visibility = If(Compact, Visibility.Collapsed, Visibility.Visible)
                                   AniStart({AaOpacity(LabTitleSuffix, 1, Half, 0, New AniEaseInoutFluent())}, "TitleSuffixFadeIn")
                               End Sub
        Timer.Start()

        '动画结束后把 Width 交还给自适应，别把临时宽度固化下来
        Dim Settle As New System.Windows.Threading.DispatcherTimer With {.Interval = New TimeSpan(0, 0, 0, 0, TitleCollapseMs + 20)}
        AddHandler Settle.Tick, Sub(Sender, Args)
                                    Dim T = DirectCast(Sender, System.Windows.Threading.DispatcherTimer)
                                    T.Stop()
                                    If SwapId <> SuffixSwapId Then Return
                                    SuffixAnimating = False
                                    BorTitleSuffix.BeginAnimation(FrameworkElement.WidthProperty, Nothing)
                                    '落定必须写具体宽度：留 NaN 会退回内容自适应，38.4 的目标就白设了
                                    BorTitleSuffix.Width = If(SuffixCompactNow, SuffixNarrowWidth, SuffixWideWidth)
                                    LabTitleSuffix.Opacity = 1
                                    SuffixAnimating = False
                                    FitPluginNav()
                                End Sub
        Settle.Start()
    End Sub

    '最小化
    Private Sub BtnTitleMin_Click() Handles BtnTitleMin.Click
        WindowState = WindowState.Minimized
    End Sub

    '背景图片与标题栏
    Public Shared Sub UpdateBackgroundAndTitleBar(Value) '从设置更新
        If FrmMain Is Nothing OrElse Not FrmMain.IsLoaded Then Return
        FrmMain.UpdateBackgroundAndTitleBar()
    End Sub
    Public Sub UpdateBackgroundAndTitleBar()
        Logger.Info("从设置更新背景图片与标题栏样式")
        '背景图片透明度
        ImgBack.Opacity = Settings.Get(Of Integer)("UiBackgroundOpacity") / 1000
        '背景图片模糊
        Dim BlurRadius As Double = Settings.Get(Of Integer)("UiBackgroundBlur") + 1
        If BlurRadius = 1 Then
            ImgBack.Effect = Nothing
        Else
            ImgBack.Effect = New Effects.BlurEffect With {.Radius = BlurRadius}
        End If
        ImgBack.Margin = New Thickness(-BlurRadius / 1.8)
        '背景图片适应方式
        Dim BackgroundType As Integer = Settings.Get(Of Integer)("UiBackgroundSuit")
        If ImgBack.Background IsNot Nothing Then
            Dim Brush As ImageBrush = CType(ImgBack.Background, ImageBrush)
            If BackgroundType = 0 Then
                '智能：当图片较小时平铺，较大时适应
                If Brush.ImageSource.Width < PanMain.ActualWidth / 2 AndAlso Brush.ImageSource.Height < PanMain.ActualHeight / 2 Then
                    BackgroundType = 4 '平铺
                Else
                    BackgroundType = 2 '适应
                End If
            End If
            Brush.Stretch = Stretch.UniformToFill
            Brush.TileMode = TileMode.None
            Brush.Viewport = New Rect(0, 0, 1, 1)
            Brush.ViewportUnits = BrushMappingMode.RelativeToBoundingBox
            Brush.AlignmentX = AlignmentX.Center
            Brush.AlignmentY = AlignmentY.Center
            Select Case BackgroundType
                Case 1 '中
                    Brush.Stretch = Stretch.None
                Case 3 '拉伸
                    Brush.Stretch = Stretch.Fill
                Case 4 '平铺
                    Brush.Stretch = Stretch.None
                    Brush.TileMode = TileMode.Tile
                    Brush.Viewport = New Rect(0, 0, Brush.ImageSource.Width, Brush.ImageSource.Height)
                    Brush.ViewportUnits = BrushMappingMode.Absolute

                Case 2 '适应
                Case 5 '左上
                    Brush.AlignmentX = AlignmentX.Left
                    Brush.AlignmentY = AlignmentY.Top
                Case 6 '右上
                    Brush.AlignmentX = AlignmentX.Right
                    Brush.AlignmentY = AlignmentY.Top
                Case 7 '左下
                    Brush.AlignmentX = AlignmentX.Left
                    Brush.AlignmentY = AlignmentY.Bottom
                Case 8 '右下
                    Brush.AlignmentX = AlignmentX.Right
                    Brush.AlignmentY = AlignmentY.Bottom
                Case 9 '左
                    Brush.AlignmentX = AlignmentX.Left
                    Brush.AlignmentY = AlignmentY.Center
                Case 10 '右
                    Brush.AlignmentX = AlignmentX.Right
                    Brush.AlignmentY = AlignmentY.Center
                Case 11 '上
                    Brush.AlignmentX = AlignmentX.Center
                    Brush.AlignmentY = AlignmentY.Top
                Case 12 '下
                    Brush.AlignmentX = AlignmentX.Center
                    Brush.AlignmentY = AlignmentY.Bottom
            End Select
        End If
        '标题栏显示类型
        Select Case Settings.Get(Of Integer)("UiLogoType")
            Case 0 '无
                ShapeTitleLogo.Visibility = Visibility.Collapsed
                LabTitleLogo.Visibility = Visibility.Collapsed
                ImageTitleLogo.Visibility = Visibility.Collapsed
                If Not IsNothing(FrmSetupUI) Then 'TODO: 和 FrmSetupUI 解耦
                    FrmSetupUI.CheckLogoLeft.Visibility = Visibility.Visible
                    FrmSetupUI.PanLogoText.Visibility = Visibility.Collapsed
                    FrmSetupUI.PanLogoChange.Visibility = Visibility.Collapsed
                End If
            Case 1 '默认
                ShapeTitleLogo.Visibility = Visibility.Visible
                LabTitleLogo.Visibility = Visibility.Collapsed
                ImageTitleLogo.Visibility = Visibility.Collapsed
                If Not IsNothing(FrmSetupUI) Then
                    FrmSetupUI.CheckLogoLeft.Visibility = Visibility.Collapsed
                    FrmSetupUI.PanLogoText.Visibility = Visibility.Collapsed
                    FrmSetupUI.PanLogoChange.Visibility = Visibility.Collapsed
                End If
            Case 2 '文本
                ShapeTitleLogo.Visibility = Visibility.Collapsed
                LabTitleLogo.Visibility = Visibility.Visible
                ImageTitleLogo.Visibility = Visibility.Collapsed
                If Not IsNothing(FrmSetupUI) Then
                    FrmSetupUI.CheckLogoLeft.Visibility = Visibility.Collapsed
                    FrmSetupUI.PanLogoText.Visibility = Visibility.Visible
                    FrmSetupUI.PanLogoChange.Visibility = Visibility.Collapsed
                End If
            Case 3 '图片
                ShapeTitleLogo.Visibility = Visibility.Collapsed
                LabTitleLogo.Visibility = Visibility.Collapsed
                ImageTitleLogo.Visibility = Visibility.Visible
                If Not IsNothing(FrmSetupUI) Then
                    FrmSetupUI.CheckLogoLeft.Visibility = Visibility.Collapsed
                    FrmSetupUI.PanLogoText.Visibility = Visibility.Collapsed
                    FrmSetupUI.PanLogoChange.Visibility = Visibility.Visible
                End If
                Try
                    ImageTitleLogo.Source = Paths.BaseThenName & "Logo.png"
                Catch ex As Exception
                    ImageTitleLogo.Source = Nothing
                    Logger.Error(ex, "显示标题栏图片失败", LogBehavior.Alert)
                End Try
        End Select
        FrmSetupUI?.CardLogo.TriggerForceResize()
        '标题栏文本
        LabTitleLogo.Text = Settings.Get(Of String)("UiLogoText")
        '标题栏文本是否居左
        PanTitleMain.ColumnDefinitions(0).Width = New GridLength(If(Settings.Get(Of Boolean)("UiLogoLeft") AndAlso Settings.Get(Of Integer)("UiLogoType") = 0, 0, 1), GridUnitType.Star)
        'Logo 后缀（自编版标识）
        Dim LogoTypeNow As Integer = Settings.Get(Of Integer)("UiLogoType")
        Dim SuffixVisible As Boolean = (LogoTypeNow = 1 OrElse LogoTypeNow = 2)
        BorTitleSuffix.Visibility = If(SuffixVisible, Visibility.Visible, Visibility.Collapsed)
        BorTitleSuffixDiv.Visibility = If(SuffixVisible, Visibility.Visible, Visibility.Collapsed)
        If SuffixVisible Then
            Dim BrandLeft As Double
            If LogoTypeNow = 2 Then
                LabTitleLogo.UpdateLayout()
                Dim LogoW As Double = If(LabTitleLogo.ActualWidth > 0, LabTitleLogo.ActualWidth, If(LabTitleLogo.Text?.Length, 0) * 9.5)
                BrandLeft = 18 + LogoW + 11
            Else
                BrandLeft = 64
            End If
            PanTitleBrand.Margin = New Thickness(BrandLeft, 0, 0, 0)
        End If
        RefreshTitleSuffixFit()
    End Sub

#End Region

#Region "窗体事件"

    '按键事件
    Private Sub FormMain_KeyDown(sender As Object, e As KeyEventArgs) Handles Me.KeyDown
        If e.IsRepeat Then Return
        '修复按下 Alt 后误认为弹出系统菜单导致的冻结
        If e.SystemKey = Key.LeftAlt OrElse e.SystemKey = Key.RightAlt Then e.Handled = True
        '在有弹窗时：回车选择第一个，Esc 选择最后一个
        If PanMsg.Children.Any Then
            If e.Key = Key.Enter Then
                CType(PanMsg.Children(0), Object).Btn1_Click()
            ElseIf e.Key = Key.Escape Then
                Dim Msg As Object = PanMsg.Children(0)
                If TypeOf Msg IsNot MyMsgInput AndAlso TypeOf Msg IsNot MyMsgSelect AndAlso Msg.Btn3.Visibility = Visibility.Visible Then
                    Msg.Btn3_Click()
                ElseIf Msg.Btn2.Visibility = Visibility.Visible Then
                    Msg.Btn2_Click()
                Else
                    Msg.Btn1_Click()
                End If
            End If
            Return
        End If

        '==========================
        ' 在没有弹窗时：继续检查……
        '==========================

        '按 ESC 取消启动，或返回上一级
        If e.Key = Key.Escape Then
            If PageCurrent = FormMain.PageType.Launch AndAlso McLaunchLoader.State = LoadState.Loading Then
                FrmLaunchLeft.BtnCancel_Click()
                Return
            End If
            TriggerPageBack()
        End If
        '更改隐藏版本可见性
        If e.Key = Key.F11 AndAlso PageCurrent = FormMain.PageType.InstanceSelect Then
            FrmSelectRight.ShowHidden = Not FrmSelectRight.ShowHidden
            LoaderFolderRun(McInstanceListLoader, McFolderSelected, LoaderFolderRunType.ForceRun, MaxDepth:=1, ExtraPath:="versions\")
            Return
        End If
        '更改功能隐藏可见性
        If e.Key = Key.F12 Then
            PageSetupUI.HiddenForceShow = Not PageSetupUI.HiddenForceShow
            If PageSetupUI.HiddenForceShow Then
                Hint("功能隐藏设置已暂时关闭！", HintType.Green)
            Else
                Hint("功能隐藏设置已重新开启！", HintType.Green)
            End If
            PageSetupUI.HiddenRefresh()
            Return
        End If
        '按 F5 刷新页面
        If e.Key = Key.F5 Then
            If TypeOf PageLeft Is IRefreshable Then CType(PageLeft, IRefreshable).Refresh()
            If TypeOf PageRight Is IRefreshable Then CType(PageRight, IRefreshable).Refresh()
            Return
        End If
        '调用启动游戏
        If e.Key = Key.Enter AndAlso PageCurrent = FormMain.PageType.Launch Then
            If IsAprilEnabled AndAlso Not IsAprilGiveup Then
                Hint("木大！")
            Else
                FrmLaunchLeft.LaunchButtonClick()
            End If
        End If
    End Sub
    Private Sub FormMain_MouseDown(sender As Object, e As MouseButtonEventArgs) Handles Me.MouseDown
        '鼠标侧键返回上一级
        If FrmMain.PanMsg.Children.Count > 0 OrElse WaitingMyMsgBox.Any Then Return '弹窗中（#5513）
        If e.ChangedButton = MouseButton.XButton1 OrElse e.ChangedButton = MouseButton.XButton2 Then TriggerPageBack()
    End Sub
    Private Sub TriggerPageBack()
        If PageCurrent = PageType.Download AndAlso PageCurrentSub = PageSubType.DownloadInstall AndAlso FrmDownloadInstall.IsInSelectPage Then
            FrmDownloadInstall.ExitSelectPage()
        Else
            PageBack()
        End If
    End Sub

    '切回窗口
    Private Sub FormMain_Activated() Handles Me.Activated
        '切回窗口时自动刷新
        Try
            If PageCurrent = PageType.InstanceSetup AndAlso PageCurrentSub = PageSubType.InstanceMod Then
                'Mod 管理
                FrmInstanceMod.ReloadModList()
            ElseIf PageCurrent = PageType.InstanceSetup AndAlso (PageCurrentSub = PageSubType.InstanceSetup OrElse PageCurrentSub = PageSubType.InstanceExport) Then
                '更新当前选用的 Java
                PageInstanceLeft.ReloadCurrentJava()
            ElseIf PageCurrent = PageType.InstanceSelect Then
                '版本选择
                LoaderFolderRun(McInstanceListLoader, McFolderSelected, LoaderFolderRunType.RunOnUpdated, MaxDepth:=1, ExtraPath:="versions\")
            End If
        Catch ex As Exception
            Logger.Error(ex, "切回窗口时出错")
        End Try
        '读取剪贴板，自动加入联机房间
        If Not Settings.Get(Of Boolean)("LinkClipboardAutoJoin") Then Return
        If PageLinkMain.LinkState <> PageLinkMain.LinkStates.Waiting Then Return '已启动联机
        If PageCurrent = PageType.Link Then Return '已在联机界面
        Dim Code = ClipboardGetText() : If Code Is Nothing Then Return '剪贴板无文本
        If Settings.Get(Of String)("LinkLastAutoJoinInviteCode") = Code Then Return
        If PageLinkMain.ValidateCodeFormat(Code) IsNot Nothing Then Return '不是邀请码
        Settings.Set("LinkLastAutoJoinInviteCode", Code)
        RunInThread(
        Sub()
            If MyMsgBox("嘿，是否使用复制的邀请码加入房间？", "加入联机房间", "加入", "取消") = 2 Then Return '防止弹窗阻碍主线程，所以必须放在工作线程
            RunInUi(
            Sub()
                PageLinkMain.Join(Code)
                ClipboardSet(Nothing, False)
            End Sub)
        End Sub)
    End Sub

    '文件拖放
    Private Sub HandleDrag(sender As Object, e As DragEventArgs)
        Try
            If e.Handled AndAlso (e.Effects <> DragDropEffects.None) Then Return
            e.Handled = True
            '缓存
            Static PrevData As IDataObject, PrevEffects As DragDropEffects
            If e.Data Is PrevData Then
                e.Effects = PrevEffects
                Return
            End If
            '确定拖放效果
            e.Effects = DragDropEffects.None
            If e.Data.GetDataPresent(DataFormats.Text) Then
                Dim Str As String = e.Data.GetData(DataFormats.Text)
                If Str.StartsWithF("authlib-injector:yggdrasil-server:") Then
                    e.Effects = DragDropEffects.Copy
                ElseIf Str.StartsWithF("file:///") Then
                    e.Effects = DragDropEffects.Copy
                End If
            ElseIf e.Data.GetDataPresent(DataFormats.FileDrop) Then
                Dim Files As String() = e.Data.GetData(DataFormats.FileDrop)
                If Files IsNot Nothing AndAlso Files.Length > 0 Then
                    e.Effects = DragDropEffects.Link
                End If
            End If
            PrevData = e.Data
            PrevEffects = e.Effects
            Logger.Info($"设置拖放类型：{e.Effects}")
        Catch ex As Exception
            Logger.Error(ex, "处理拖放时出错")
        End Try
    End Sub
    Private Sub FrmMain_Drop(sender As Object, e As DragEventArgs) Handles Me.Drop
        Try
            ShowWindowToTop()
            If e.Data.GetDataPresent(DataFormats.Text) Then
                '获取文本
                Try
                    Dim Str As String = e.Data.GetData(DataFormats.Text)
                    Logger.Info($"接受文本拖拽：{Str}")
                    If Str.StartsWithF("authlib-injector:yggdrasil-server:") Then
                        'Authlib 拖拽
                        e.Handled = True
                        e.Effects = DragDropEffects.Copy
                        Dim AuthlibServer As String = StringUtils.FormUrlUnescape(Str.Substring("authlib-injector:yggdrasil-server:".Length))
                        Logger.Info($"Authlib 拖拽：{AuthlibServer}")
                        If Not String.IsNullOrEmpty(New ValidateHttp().Validate(AuthlibServer)) Then
                            Hint($"输入的 Authlib 验证服务器不符合网址格式（{AuthlibServer}）！", HintType.Red)
                            Return
                        End If
                        Dim Target = If(PageCurrent = PageType.InstanceSetup, PageInstanceLeft.Instance, McInstanceSelected)
                        If Target Is Nothing Then
                            Hint("请先下载游戏，再设置第三方登录！", HintType.Red)
                            Return
                        End If
                        If AuthlibServer = "https://littleskin.cn/api/yggdrasil" Then
                            'LittleSkin
                            If MyMsgBox($"是否要在版本 {Target.Name} 中开启 LittleSkin 登录？" & vbCrLf &
                                        "你可以在 版本设置 → 设置 → 服务器选项 中修改登录方式。", "第三方登录开启确认", "确定", "取消") = 2 Then
                                Return
                            End If
                            Settings.Set("VersionServerLogin", 4, Instance:=Target)
                            Settings.Set("VersionServerAuthServer", "https://littleskin.cn/api/yggdrasil", Instance:=Target)
                            Settings.Set("VersionServerAuthRegister", "https://littleskin.cn/auth/register", Instance:=Target)
                            Settings.Set("VersionServerAuthName", "LittleSkin 登录", Instance:=Target)
                        Else
                            '第三方 Authlib 服务器
                            If MyMsgBox($"是否要在版本 {Target.Name} 中开启第三方登录？" & vbCrLf &
                                        $"登录服务器：{AuthlibServer}" & vbCrLf & vbCrLf &
                                        "你可以在 版本设置 → 设置 → 服务器选项 中修改登录方式。", "第三方登录开启确认", "确定", "取消") = 2 Then
                                Return
                            End If
                            Settings.Set("VersionServerLogin", 4, Instance:=Target)
                            Settings.Set("VersionServerAuthServer", AuthlibServer, Instance:=Target)
                            Settings.Set("VersionServerAuthRegister", AuthlibServer.Replace("api/yggdrasil", "auth/register"), Instance:=Target)
                            Settings.Set("VersionServerAuthName", "", Instance:=Target)
                        End If
                        If PageCurrent = PageType.InstanceSetup AndAlso PageCurrentSub = PageSubType.InstanceSetup Then
                            '正在服务器选项页，需要刷新设置项显示
                            FrmInstanceSetup.Reload()
                        ElseIf PageCurrent = PageType.Launch Then
                            '正在主页，需要刷新左边栏
                            FrmLaunchLeft.RefreshPage(True, False)
                        End If
                    ElseIf Str.StartsWithF("file:///") Then
                        '文件拖拽（例如从浏览器下载窗口拖入）
                        Dim FilePath = Net.WebUtility.UrlDecode(Str).Substring("file:///".Length).Replace("/", "\")
                        e.Handled = True
                        e.Effects = DragDropEffects.Copy
                        FileDrag(New List(Of String) From {FilePath})
                    End If
                Catch ex As Exception
                    Logger.Warn(ex, "无法接取文本拖拽事件")
                    Return
                End Try
            ElseIf e.Data.GetDataPresent(DataFormats.FileDrop) Then
                '获取文件并检查
                Dim FilePathRaw = e.Data.GetData(DataFormats.FileDrop)
                If FilePathRaw Is Nothing Then '#2690
                    Hint("请将文件解压后再拖入！", HintType.Red)
                    Return
                End If
                e.Handled = True
                e.Effects = DragDropEffects.Link
                FileDrag(CType(FilePathRaw, IEnumerable(Of String)))
            End If
        Catch ex As Exception
            Logger.Error(ex, "接取拖拽事件失败")
        End Try
    End Sub
    Private Sub FileDrag(FilePathList As IEnumerable(Of String))
        RunInNewThread(
        Sub()
            Dim FilePath As String = FilePathList.First
            Logger.Warn($"接受文件拖拽：{FilePath}{If(FilePathList.Any, $" 等 {FilePathList.Count} 个文件", "")}")
            '基础检查
            If DirectoryUtils.Exists(FilePathList.First) AndAlso Not FileUtils.Exists(FilePathList.First) Then
                Hint("请拖入一个文件，而非文件夹！", HintType.Red)
                Return
            ElseIf Not FileUtils.Exists(FilePathList.First) Then
                Hint("拖入的文件不存在：" & FilePathList.First, HintType.Red)
                Return
            End If
            '多文件拖拽
            Dim PathList As List(Of String) = FilePathList.ToList()
            If FilePathList.Count > 1 Then
                '必须要求全部为 jar 文件
                For Each File In PathList
                    If Not {"jar", "litemod", "disabled", "old"}.Contains(PathUtils.GetExtension(File)) Then
                        Hint("一次请只拖入一个文件！", HintType.Red)
                        Return
                    End If
                Next
            End If
            '主页
            Dim Extension As String = PathUtils.GetExtension(FilePath)
            If Extension = "xaml" Then
                Logger.Info("文件后缀为 XAML，作为主页加载")
                If FileUtils.Exists(Paths.BaseThenName & "Custom.xaml") Then
                    If MyMsgBox("已存在一个主页文件，是否要将它覆盖？", "覆盖确认", "覆盖", "取消") = 2 Then
                        Return
                    End If
                End If
                FileUtils.Copy(FilePath, Paths.BaseThenName & "Custom.xaml")
                RunInUi(
                Sub()
                    Settings.Set("UiCustomType", 1)
                    FrmLaunchRight.ForceRefresh()
                    Hint("已加载主页自定义文件！", HintType.Green)
                End Sub)
                Return
            End If
            '插件包（.pclplugin / 含 plugin.json 的 zip / 声明了 PclPluginId 的 dll）：与整合包一样，拖入即导入
            If Extension = ModPlugin.PluginPackageExtension OrElse
               (Extension = "zip" AndAlso ModPlugin.LooksLikePluginPackage(FilePath)) OrElse
               (Extension = "dll" AndAlso ModPlugin.LooksLikePluginAssembly(FilePath)) Then
                Logger.Info("文件为插件包，开始导入插件")
                ModPlugin.ImportPluginsWithUi(PathList)
                Return
            End If
            '安装 Mod
            If PageInstanceMod.InstallMods(PathList) Then Return
            '安装整合包
            If {"zip", "rar", "mrpack"}.Any(Function(t) t = Extension) Then '部分压缩包是 zip 格式但后缀为 rar，总之试一试
                Hint("正在读取压缩包……")
                Try
                    Logger.Info("文件为压缩包，尝试作为整合包安装")
                    ModpackInstall(FilePath)
                    RunInUi(Sub() FrmMain.PageChange(FormMain.PageType.TaskManager))
                    Return
                Catch ex As Exception
                    If ex.IsCanceled Then Return
                    '安装失败，继续往后尝试
                End Try
            End If
            'RAR 处理
            If Extension = "rar" Then
                Hint("PCL 无法处理 rar 格式的压缩包，请在解压后重新压缩为 zip 格式再试！", HintType.Red)
                Return
            End If
            '错误报告分析
            Try
                Logger.Info("尝试进行错误报告分析")
                Dim Analyzer As New CrashAnalyzer
                Analyzer.Import(FilePath)
                If Not Analyzer.Prepare() Then Exit Try
                Analyzer.Analyze()
                Analyzer.Output(True, New List(Of String))
                Return
            Catch ex As Exception
                Logger.Error(ex, "自主错误报告分析失败")
            End Try
            '未知操作
            Hint("PCL 无法确定适合的操作……", HintType.Red)
        End Sub, "文件拖拽")
    End Sub

    '接受到 Windows 窗体事件
    Public IsSystemTimeChanged As Boolean = False
    Private Function WndProc(hwnd As IntPtr, msg As Integer, wParam As IntPtr, lParam As IntPtr, ByRef handled As Boolean) As IntPtr
        If msg = 30 Then
            Dim NowDate = Date.Now
            If NowDate.Date = ApplicationOpenTime.Date Then
                Logger.Info($"系统时间微调为：{NowDate.ToLongDateString} {NowDate.ToLongTimeString}")
                IsSystemTimeChanged = False
            Else
                Logger.Info($"系统时间修改为：{NowDate.ToLongDateString} {NowDate.ToLongTimeString}")
                IsSystemTimeChanged = True
            End If
        ElseIf msg = 400 * 16 + 2 Then
            Logger.Info($"收到置顶信息：{hwnd.ToInt64}")
            If Not IsWindowLoadFinished Then
                Logger.Info("窗口尚未加载完成，忽略置顶请求")
                Return IntPtr.Zero
            End If
            ShowWindowToTop()
            handled = True
        End If
        Return IntPtr.Zero
    End Function

    '窗口隐藏与置顶
    Private _Hidden As Boolean = False
    Public Property Hidden As Boolean
        Get
            Return _Hidden
        End Get
        Set(value As Boolean)
            If _Hidden = value Then Return
            _Hidden = value
            If value Then
                '隐藏
                Left -= 10000
                ShowInTaskbar = False
                Visibility = Visibility.Hidden
                Logger.Info($"窗口已隐藏，位置：({Left},{Top})")
            Else
                '取消隐藏
                If Left < -2000 Then Left += 10000
                ShowWindowToTop()
            End If
        End Set
    End Property
    ''' <summary>
    ''' 把当前窗口拖到最前面。
    ''' </summary>
    Public Sub ShowWindowToTop()
        RunInUi(
        Sub()
            '这一坨乱七八糟的，别改，改了指不定就炸了，自己电脑还复现不出来
            Visibility = Visibility.Visible
            ShowInTaskbar = True
            WindowState = WindowState.Normal
            Hidden = False
            Topmost = True '偶尔 SetForegroundWindow 失效
            Topmost = False
            SetForegroundWindow(Handle)
            Focus()
            Logger.Info($"窗口已置顶，位置：({Left}, {Top}), {Width} x {Height}")
        End Sub)
    End Sub

#End Region

#Region "切换页面"

    '页面种类与属性
    ''' <summary>
    ''' 页面种类。
    ''' 该枚举在自定义事件中使用，是公开 API 的一部分。
    ''' </summary>
    Public Enum PageType
        ''' <summary>
        ''' 启动。
        ''' </summary>
        Launch = 0
        ''' <summary>
        ''' 下载。
        ''' </summary>
        Download = 1
        ''' <summary>
        ''' 联机。
        ''' </summary>
        Link = 2
        ''' <summary>
        ''' 设置。
        ''' </summary>
        Setup = 3
        ''' <summary>
        ''' 更多。
        ''' </summary>
        Other = 4
        ''' <summary>
        ''' 版本选择。这是一个副页面。
        ''' </summary>
        InstanceSelect = 5
        ''' <summary>
        ''' 任务管理。这是一个副页面。
        ''' </summary>
        TaskManager = 6
        ''' <summary>
        ''' 版本设置。这是一个副页面。
        ''' </summary>
        InstanceSetup = 7
        ''' <summary>
        ''' 社区资源详情。这是一个副页面。
        ''' </summary>
        ResourceDetail = 8
        ''' <summary>
        ''' 帮助详情。这是一个副页面。
        ''' </summary>
        HelpDetail = 9
        ''' <summary>
        ''' 插件。
        ''' </summary>
        Plugin = 10
    End Enum
    ''' <summary>
    ''' 次要页面种类。其数值必须与 StackPanel 中的下标一致。
    ''' 该枚举在自定义事件中使用，是公开 API 的一部分。
    ''' </summary>
    Public Enum PageSubType
        [Default] = 0
        DownloadInstall = 0
        DownloadMod = 2
        DownloadPack = 3
        DownloadDataPack = 4
        DownloadResourcePack = 5
        DownloadShader = 6
        DownloadMap = 7
        SetupLaunch = 0
        SetupLink = 1
        SetupUI = 2
        SetupSystem = 3
        LinkMain = 0
        OtherHelp = 0
        OtherAbout = 1
        OtherTest = 2
        InstanceOverall = 0
        InstanceSetup = 1
        InstanceModify = 2
        InstanceMod = 3
        InstanceModDisabled = 4
        InstanceExport = 5
    End Enum
    ''' <summary>
    ''' 获取次级页面的名称。若并非次级页面则返回空字符串，故可以以此判断是否为次级页面。
    ''' </summary>
    Private Function PageNameGet(Stack As PageStackData) As String
        Select Case Stack.Page
            Case PageType.InstanceSelect
                Return "版本选择"
            Case PageType.TaskManager
                Return "任务管理"
            Case PageType.InstanceSetup
                Return "版本设置 - " & If(PageInstanceLeft.Instance Is Nothing, "未知版本", PageInstanceLeft.Instance.Name)
            Case PageType.ResourceDetail
                Return CType(Stack.Additional(0), ResourceProject).TranslatedName
            Case PageType.HelpDetail
                Return CType(Stack.Additional(0), HelpEntry).Title
            Case Else
                Return ""
        End Select
    End Function
    ''' <summary>
    ''' 刷新次级页面的名称。
    ''' </summary>
    Public Sub PageNameRefresh(Type As PageStackData)
        LabTitleInner.Text = PageNameGet(Type)
    End Sub
    ''' <summary>
    ''' 刷新次级页面的名称。
    ''' </summary>
    Public Sub PageNameRefresh()
        PageNameRefresh(PageCurrent)
    End Sub

    '页面状态存储
    ''' <summary>
    ''' 当前的主页面。
    ''' </summary>
    Public PageCurrent As PageStackData = PageType.Launch
    ''' <summary>
    ''' 上一个主页面。
    ''' </summary>
    Public PageLast As PageStackData = PageType.Launch
    ''' <summary>
    ''' 当前的子页面。
    ''' </summary>
    Public ReadOnly Property PageCurrentSub As PageSubType
        Get
            Select Case PageCurrent
                Case PageType.Download
                    If FrmDownloadLeft Is Nothing Then FrmDownloadLeft = New PageDownloadLeft
                    Return FrmDownloadLeft.PageID
                Case PageType.Setup
                    If FrmSetupLeft Is Nothing Then FrmSetupLeft = New PageSetupLeft
                    Return FrmSetupLeft.PageID
                Case PageType.Other
                    If FrmOtherLeft Is Nothing Then FrmOtherLeft = New PageOtherLeft
                    Return FrmOtherLeft.PageID
                Case PageType.InstanceSetup
                    If FrmInstanceLeft Is Nothing Then FrmInstanceLeft = New PageInstanceLeft
                    Return FrmInstanceLeft.PageID
                Case Else
                    Return 0 '没有子页面
            End Select
        End Get
    End Property
    ''' <summary>
    ''' 上层页面的编号堆栈，用于返回。
    ''' </summary>
    Public PageStack As New List(Of PageStackData)
    Public Class PageStackData

        Public Page As PageType
        Public Additional As Object

        Public Overrides Function Equals(other As Object) As Boolean
            If other Is Nothing Then Return False
            If TypeOf other Is PageStackData Then
                Dim PageOther As PageStackData = other
                If Page <> PageOther.Page Then Return False
                If Additional Is Nothing Then
                    Return PageOther.Additional Is Nothing
                Else
                    Return PageOther.Additional IsNot Nothing AndAlso Additional.Equals(PageOther.Additional)
                End If
            ElseIf TypeOf other Is Integer Then
                If Page <> other Then Return False
                Return Additional Is Nothing
            Else
                Return False
            End If
        End Function
        Public Shared Operator =(left As PageStackData, right As PageStackData) As Boolean
            Return EqualityComparer(Of PageStackData).Default.Equals(left, right)
        End Operator
        Public Shared Operator <>(left As PageStackData, right As PageStackData) As Boolean
            Return Not left = right
        End Operator
        Public Shared Widening Operator CType(Value As PageType) As PageStackData
            Return New PageStackData With {.Page = Value}
        End Operator
        Public Shared Widening Operator CType(Value As PageStackData) As PageType
            Return Value.Page
        End Operator
    End Class
    Public PageLeft As MyPageLeft, PageRight As MyPageRight

    '引发实际页面切换的入口
    Private IsChangingPage As Boolean = False
    'v8：插件内部调用 Host.Navigate 时置 True，避免又被槽位重定向挡回去
    Public SkipSlotRedirect As Boolean = False
    ''' <summary>
    ''' 切换页面，并引起对应选择 UI 的改变。
    ''' </summary>
    Public Sub PageChange(Stack As PageStackData, Optional SubType As PageSubType = PageSubType.Default)
        If PageNameGet(Stack) = "" Then
            '切换到主页面
            PageChangeExit()
            IsChangingPage = True '防止下面的勾选直接触发了 PageChangeActual
            For Each Child As Object In PanTitleSelect.Children
                If TypeOf Child Is MyRadioButton AndAlso Val(CType(Child, MyRadioButton).Tag) = Stack.Page Then
                    CType(Child, MyRadioButton).SetChecked(True, True, PageNameGet(PageCurrent) = "")
                    Exit For
                End If
            Next
            IsChangingPage = False
            Select Case Stack.Page
                Case PageType.Download
                    If FrmDownloadLeft Is Nothing Then FrmDownloadLeft = New PageDownloadLeft
                    FrmDownloadLeft.PanItem.Children.OfType(Of MyListItem).First(Function(item) CInt(item.Tag) = SubType).SetChecked(True, True, Stack = PageCurrent)
                Case PageType.Setup
                    If FrmSetupLeft Is Nothing Then FrmSetupLeft = New PageSetupLeft
                    CType(FrmSetupLeft.PanItem.Children(SubType), MyListItem).SetChecked(True, True, Stack = PageCurrent)
                Case PageType.Other
                    If FrmOtherLeft Is Nothing Then FrmOtherLeft = New PageOtherLeft
                    CType(FrmOtherLeft.PanItem.Children(SubType), MyListItem).SetChecked(True, True, Stack = PageCurrent)
            End Select
            Dim WasMainPage As Boolean = (PageNameGet(PageCurrent) = "")
            PageChangeActual(Stack, SubType)
            '内置页切换不会走插件入口那条路，这里补一次同步：
            '否则从「更多」里的页面切到内置页，「更多」会一直保持点亮
            RefreshPluginNavCheck(WasMainPage)
        Else
            '切换到次页面
            Select Case Stack.Page
                Case PageType.InstanceSetup
                    If FrmInstanceLeft Is Nothing Then FrmInstanceLeft = New PageInstanceLeft
                    CType(FrmInstanceLeft.PanItem.Children(SubType), MyListItem).SetChecked(True, True, Stack = PageCurrent)
            End Select
            PageChangeActual(Stack, SubType)
        End If
    End Sub
    ''' <summary>
    ''' 通过点击导航栏改变页面。
    ''' </summary>
    Private Sub BtnTitleSelect_Click(sender As MyRadioButton, raiseByMouse As Boolean) Handles BtnTitleSelect0.Check, BtnTitleSelect1.Check, BtnTitleSelect2.Check, BtnTitleSelect3.Check, BtnTitleSelect4.Check, BtnTitleSelect5.Check
        If IsChangingPage Then Return
        Dim TagValue As Integer = 0
        Try
            TagValue = CInt(Val(If(sender.Tag, 0)))
        Catch
            TagValue = 0
        End Try
        If TagValue >= 100 Then
            '插件注入的入口
            Dim Index As Integer = TagValue - 100
            If Index < 0 OrElse Index >= ModPlugin.PluginNavItems.Count Then Return
            Dim Item = ModPlugin.PluginNavItems(Index)
            If Item.Page IsNot Nothing Then
                PageChangeActual(TagValue)
                '从「更多」菜单进来时没有原生点击的勾选动画，这里补同步
                RefreshPluginNavCheck(True)
            Else
                Try
                    Item.Action.Invoke()
                Catch ex As Exception
                    Logger.Error(ex, "执行插件入口失败：" & Item.Text, LogBehavior.None)
                    Hint("插件入口执行失败：" & ex.Message, HintType.Red)
                End Try
                RefreshPluginNavCheck(True)
            End If
            Return
        End If
        PageChangeActual(Val(sender.Tag))
        '内置页跳转后也要同步「更多」的点亮状态
        RefreshPluginNavCheck(True)
    End Sub

    Private TitleIndicatorInitialized As Boolean = False
    Private Sub UpdateTitleNavIndicator(Animate As Boolean)
        If RectTitleSelectIndicator Is Nothing OrElse TitleSelectIndicatorTransform Is Nothing OrElse PanTitleSelectHost Is Nothing OrElse PanTitleSelect Is Nothing Then Return
        Dim ActiveBtn As MyRadioButton = Nothing
        If PanTitleSelectHost.Visibility = Visibility.Visible AndAlso PanTitleSelect.Visibility = Visibility.Visible Then
            For Each Child As Object In PanTitleSelect.Children
                Dim Btn = TryCast(Child, MyRadioButton)
                If Btn IsNot Nothing AndAlso Btn.Checked AndAlso Btn.Visibility = Visibility.Visible Then
                    ActiveBtn = Btn
                    Exit For
                End If
            Next
        End If
        If ActiveBtn Is Nothing Then
            AniStop("FrmMain TitleNavIndicator")
            If RectTitleSelectIndicator.Visibility = Visibility.Visible Then
                If Animate AndAlso IsLoaded AndAlso AniControlEnabled = 0 AndAlso AniSpeed < 100 Then
                    AniStart({
                        AaOpacity(RectTitleSelectIndicator, -RectTitleSelectIndicator.Opacity, 120, 0, New AniEaseOutFluent(AniEasePower.Weak)),
                        AaCode(Sub()
                                   RectTitleSelectIndicator.Visibility = Visibility.Collapsed
                                   RectTitleSelectIndicator.Opacity = 1
                               End Sub, , True)
                    }, "FrmMain TitleNavIndicator")
                Else
                    RectTitleSelectIndicator.Visibility = Visibility.Collapsed
                    RectTitleSelectIndicator.Opacity = 1
                End If
            End If
            Return
        End If
        If Not PanTitleSelect.IsLoaded OrElse ActiveBtn.ActualWidth <= 0 Then
            Dispatcher.InvokeAsync(Sub() UpdateTitleNavIndicator(False), Threading.DispatcherPriority.Loaded)
            Return
        End If
        Dim TargetX As Double
        Try
            TargetX = ActiveBtn.TranslatePoint(New Point(0, 0), PanTitleSelectHost).X
        Catch
            Return
        End Try
        Dim TargetW As Double = ActiveBtn.ActualWidth
        If Double.IsNaN(TargetX) OrElse Double.IsInfinity(TargetX) OrElse Double.IsNaN(TargetW) OrElse Double.IsInfinity(TargetW) OrElse TargetW <= 0 Then Return
        Dim WasVisible As Boolean = (RectTitleSelectIndicator.Visibility = Visibility.Visible)
        AniStop("FrmMain TitleNavIndicator")
        If Not Animate OrElse AniControlEnabled <> 0 OrElse AniSpeed >= 100 OrElse Not IsLoaded OrElse Not TitleIndicatorInitialized Then
            TitleSelectIndicatorTransform.X = TargetX
            RectTitleSelectIndicator.Width = TargetW
            RectTitleSelectIndicator.Opacity = 1
            RectTitleSelectIndicator.Visibility = Visibility.Visible
            TitleIndicatorInitialized = True
            Return
        End If
        If Not WasVisible Then
            TitleSelectIndicatorTransform.X = TargetX
            RectTitleSelectIndicator.Width = TargetW
            RectTitleSelectIndicator.Opacity = 0
            RectTitleSelectIndicator.Visibility = Visibility.Visible
            AniStart({
                AaOpacity(RectTitleSelectIndicator, 1, 140, 0, New AniEaseOutFluent(AniEasePower.Weak)),
                AaCode(Sub() RectTitleSelectIndicator.Opacity = 1, , True)
            }, "FrmMain TitleNavIndicator")
            Return
        End If
        AniSlidePill(RectTitleSelectIndicator, TitleSelectIndicatorTransform, TargetX, TargetW, "FrmMain TitleNavIndicator")
    End Sub

    ''' <summary>
    ''' 把标题栏的勾选状态同步回当前页面（插件入口只执行动作、不切页时用）。
    ''' </summary>
    Public Sub RefreshPluginNavCheck(Optional AnimateIndicator As Boolean = False)
        Dim WasChanging As Boolean = IsChangingPage '可能被上层包着调用，退出时要还原
        IsChangingPage = True
        Try
            Dim ActiveHidden As Boolean = False
            For Each Child As Object In PanTitleSelect.Children
                Dim Btn = TryCast(Child, MyRadioButton)
                If Btn Is Nothing Then Continue For
                Dim BtnTag As Integer = 0
                Try
                    BtnTag = CInt(Val(If(Btn.Tag, 0)))
                Catch
                    BtnTag = 0
                End Try
                'v8：内置按钮与插件按钮都按「页码 == Tag」判断勾选
                Dim IsActive As Boolean = (BtnTag = CInt(PageCurrent.Page))
                Btn.SetChecked(IsActive, True, False)
                '当前页的入口被折叠了：勾选状态对用户是不可见的，只能靠「更多」体现
                If IsActive AndAlso Btn.Visibility <> Visibility.Visible Then ActiveHidden = True
            Next
            SetOverflowActive(ActiveHidden)
            If ActiveHidden OrElse AnimateIndicator Then
                UpdateTitleNavIndicator(AnimateIndicator)
            Else
                Dispatcher.InvokeAsync(Sub() UpdateTitleNavIndicator(False), Threading.DispatcherPriority.Loaded)
            End If
        Finally
            IsChangingPage = WasChanging
        End Try
    End Sub

    ' ================= 标题栏入口溢出（v8.1） =================
    ' 空间不足时，把尾部的插件入口收进「更多」菜单：
    ' 原来的做法是让 StackPanel 一直往右画，越过标题栏后压住最小化 / 关闭按钮，
    ' 最后被窗口边缘裁掉——末尾几个入口既看不见也点不到。这里改成先量宽度再决定显示。

    Private ReadOnly PluginNavButtons As New List(Of MyRadioButton)
    '上一次折叠位置；-1 表示还没算过，用来判断这次是否真的发生了折叠
    '折叠过渡只碰 Opacity 与 ScaleX，纯视觉，不影响布局
    Private BtnTitleOverflow As Border
    Private BtnTitleOverflowArrow As System.Windows.Shapes.Path
    Private BtnTitleOverflowTip As ToolTip
    Private IsOverflowActive As Boolean
    Private OverflowBgState As String = ""
    Private IsClosingOverflow As Boolean = False
    Private ReadOnly OverflowPopup As New System.Windows.Controls.Primitives.Popup
    Private ReadOnly OverflowPanel As New Border
    Private ReadOnly OverflowList As New StackPanel
    Private IsFittingPluginNav As Boolean = False

    ''' <summary>
    ''' 创建（或复用）标题栏最右侧的圆形「更多」按钮，以及从它向下展开的菜单。
    ''' 它不参与单选：图标是纯几何折线，状态只有「当前页被折叠在这里」时点亮。
    ''' </summary>
    Private Sub EnsureTitleOverflowButton()
        If BtnTitleOverflow IsNot Nothing Then Return
        BtnTitleOverflowArrow = New System.Windows.Shapes.Path With {
            .Data = Geometry.Parse("M 0,4 L 8,12 L 16,4"),
            .Width = 13,
            .Height = 13,
            .Stretch = Stretch.Uniform,
            .Stroke = New SolidColorBrush(Color.FromRgb(255, 255, 255)),
            .StrokeThickness = 1.7,
            .StrokeStartLineCap = PenLineCap.Round,
            .StrokeEndLineCap = PenLineCap.Round,
            .StrokeLineJoin = PenLineJoin.Round,
            .HorizontalAlignment = HorizontalAlignment.Center,
            .VerticalAlignment = VerticalAlignment.Center,
            .IsHitTestVisible = False
        }
        BtnTitleOverflow = New Border With {
            .Width = 27.5,
            .Height = 27.5,
            .HorizontalAlignment = HorizontalAlignment.Center,
            .VerticalAlignment = VerticalAlignment.Center,
            .CornerRadius = New CornerRadius(13.75),
            .Background = New SolidColorBrush(ColorSemiTransparent),
            .Margin = New Thickness(5, 0, 5, 0),
            .Cursor = Cursors.Hand,
            .Child = BtnTitleOverflowArrow,
            .Visibility = Visibility.Collapsed
        }
        '用显式 ToolTip 对象，菜单展开时要能主动关掉它；字符串形式的提示框拿不到 IsOpen
        BtnTitleOverflowTip = New ToolTip With {.Content = "更多入口"}
        BtnTitleOverflow.ToolTip = BtnTitleOverflowTip
        AddHandler BtnTitleOverflow.MouseLeftButtonUp, AddressOf BtnTitleOverflow_MouseUp
        AddHandler BtnTitleOverflow.MouseEnter, AddressOf BtnTitleOverflow_MouseEnter
        AddHandler BtnTitleOverflow.MouseLeave, AddressOf BtnTitleOverflow_MouseLeave
        PanTitleSelect.Children.Add(BtnTitleOverflow)

        BuildOverflowPopup()
    End Sub

    ''' <summary>
    ''' 菜单本体：圆角面板 + 逐条入口，从按钮正下方展开，带淡入与下滑。
    ''' </summary>
    Private Sub BuildOverflowPopup()
        If OverflowPopup.Child IsNot Nothing Then Return
        OverflowList.Orientation = Orientation.Vertical
        OverflowPanel.Background = New SolidColorBrush(ColorBg1)
        OverflowPanel.CornerRadius = New CornerRadius(10)
        OverflowPanel.Padding = New Thickness(6)
        OverflowPanel.MinWidth = 156
        OverflowPanel.RenderTransform = New TranslateTransform
        OverflowPanel.Effect = New System.Windows.Media.Effects.DropShadowEffect With {
            .BlurRadius = 22,
            .ShadowDepth = 4,
            .Direction = 270,
            .Opacity = 0.22,
            .Color = Colors.Black
        }
        OverflowPanel.Child = OverflowList
        OverflowPopup.Child = OverflowPanel
        OverflowPopup.AllowsTransparency = True
        OverflowPopup.StaysOpen = True '关闭时机自己管，才能先做收起动画
        OverflowPopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative
        OverflowPopup.PlacementTarget = BtnTitleOverflow
        OverflowPopup.VerticalOffset = BtnTitleOverflow.ActualHeight + 8
        OverflowPopup.PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.None
        AddHandler OverflowPopup.Opened, AddressOf OverflowPopup_Opened
        AddHandler OverflowPopup.Closed, AddressOf OverflowPopup_Closed
        'StaysOpen=True 之后，点击别处与窗口失焦都要自己收起来
        AddHandler PreviewMouseDown, AddressOf FormMain_OverflowOutsideDown
        AddHandler PreviewMouseMove, AddressOf FormMain_OverflowMouseMove
        AddHandler Deactivated, AddressOf FormMain_OverflowDeactivated
        '指针从按钮滑进弹窗时，主窗口收不到移动事件，得让面板自己报一声
        AddHandler OverflowPanel.MouseMove, AddressOf FormMain_OverflowMouseMove
    End Sub

    Private Sub OpenOverflowMenu()
        If BtnTitleOverflow Is Nothing OrElse OverflowPopup.IsOpen Then Return
        If OverflowList.Children.Count = 0 Then Return
        '菜单一开就收起按钮上的提示框：指针进了弹窗，按钮的 MouseLeave 不一定派发，
        '提示框会一直挂在那儿，还会跟着悬停一起被重画
        If BtnTitleOverflowTip IsNot Nothing Then BtnTitleOverflowTip.IsOpen = False
        ToolTipService.SetIsEnabled(BtnTitleOverflow, False)
        PlaceOverflowPopup(False)
        '起始态要在弹窗显示之前摆好，否则会先闪一帧完整菜单再开始动画
        CType(OverflowPanel.RenderTransform, TranslateTransform).Y = -8
        OverflowPanel.Opacity = 0
        OverflowPopup.IsOpen = True
    End Sub

    ''' <summary>
    ''' 菜单在按钮下方展开：水平方向以按钮为轴居中，再夹在窗口内，避免贴边被裁。
    ''' </summary>
    Private Sub PlaceOverflowPopup(Final As Boolean)
        Dim PanelWidth As Double = If(Final, OverflowPanel.ActualWidth, 0)
        If PanelWidth <= 0 Then
            OverflowPanel.Measure(New Size(Double.PositiveInfinity, Double.PositiveInfinity))
            PanelWidth = OverflowPanel.DesiredSize.Width
        End If
        '按钮在标题栏坐标系里的左边缘
        Dim BtnLeft As Double = 0
        Try
            BtnLeft = BtnTitleOverflow.TranslatePoint(New Point(0, 0), PanTitleMain).X
        Catch ex As Exception
            BtnLeft = BtnTitleOverflow.Margin.Left
        End Try
        '以按钮中心为轴居中，再夹进窗口（右侧留 12 的余量）
        Dim Left As Double = BtnLeft + (BtnTitleOverflow.ActualWidth - PanelWidth) / 2
        Dim MinLeft As Double = 12
        Dim MaxLeft As Double = ActualWidth - PanelWidth - 12
        If MaxLeft < MinLeft Then MaxLeft = MinLeft
        Left = Math.Max(MinLeft, Math.Min(Left, MaxLeft))
        OverflowPopup.HorizontalOffset = Left - BtnLeft
        OverflowPopup.VerticalOffset = BtnTitleOverflow.ActualHeight + 8
    End Sub

    Private Sub OverflowPopup_Opened(sender As Object, e As EventArgs)
        PlaceOverflowPopup(True)
        AniStart({
            AaOpacity(OverflowPanel, 1, 150),
            AaTranslateY(OverflowPanel, 8, 210, 0, New AniEaseOutFluent())
        }, "TitleOverflow Menu Open")
    End Sub

    ''' <summary>
    ''' 收起菜单：先淡出上移，再真正关掉弹窗；外部点击关闭时由 Closed 兜底复位。
    ''' </summary>
    Private Sub CloseOverflowMenu()
        If OverflowPopup Is Nothing OrElse Not OverflowPopup.IsOpen OrElse IsClosingOverflow Then Return
        IsClosingOverflow = True
        AniStart({
            AaOpacity(OverflowPanel, 0, 110),
            AaTranslateY(OverflowPanel, -6, 110, 0, New AniEaseInoutFluent())
        }, "TitleOverflow Menu Close")
        Dim Timer As New System.Windows.Threading.DispatcherTimer With {.Interval = New TimeSpan(0, 0, 0, 0, 120)}
        AddHandler Timer.Tick,
            Sub(s, ev)
                CType(s, System.Windows.Threading.DispatcherTimer).Stop()
                OverflowPopup.IsOpen = False
            End Sub
        Timer.Start()
    End Sub

    Private Sub OverflowPopup_Closed(sender As Object, e As EventArgs)
        IsClosingOverflow = False
        OverflowPanel.Opacity = 1
        CType(OverflowPanel.RenderTransform, TranslateTransform).Y = 0
        If BtnTitleOverflow IsNot Nothing Then ToolTipService.SetIsEnabled(BtnTitleOverflow, True)
        SyncOverflowBackground(150, True)
    End Sub

    ''' <summary>
    ''' 点在菜单和按钮之外：当作"点到别处"，走收起动画。
    ''' </summary>
    Private Sub FormMain_OverflowOutsideDown(sender As Object, e As System.Windows.Input.MouseButtonEventArgs)
        If OverflowPopup Is Nothing OrElse Not OverflowPopup.IsOpen OrElse IsClosingOverflow Then Return
        '按钮上的点击交给 BtnTitleOverflow_MouseUp 处理，避免一次点击既收起又展开
        If IsInsideOverflowUi(TryCast(e.OriginalSource, DependencyObject)) Then Return
        CloseOverflowMenu()
    End Sub

    ''' <summary>
    ''' 点击源是否落在「更多」按钮或菜单面板里。
    ''' 不能直接用 IsAncestorOf：点到 TextBlock 里的文字时 OriginalSource 是 Run，
    ''' 它是 FrameworkContentElement 而不是 Visual，IsAncestorOf 会抛 InvalidOperationException。
    ''' 这里沿逻辑树向上走，两种元素都能处理。
    ''' </summary>
    Private Function IsInsideOverflowUi(Source As DependencyObject) As Boolean
        Dim Node As DependencyObject = Source
        Do While Node IsNot Nothing
            If Node Is BtnTitleOverflow OrElse Node Is OverflowPanel Then Return True
            Dim Element = TryCast(Node, FrameworkElement)
            If Element IsNot Nothing Then
                Node = Element.Parent
                Continue Do
            End If
            Dim Content = TryCast(Node, FrameworkContentElement)
            If Content IsNot Nothing Then
                Node = Content.Parent
                Continue Do
            End If
            Return False
        Loop
        Return False
    End Function

    Private Sub FormMain_OverflowDeactivated(sender As Object, e As EventArgs)
        If OverflowPopup IsNot Nothing AndAlso OverflowPopup.IsOpen Then CloseOverflowMenu()
    End Sub

    Private Sub BtnTitleOverflow_MouseUp(sender As Object, e As System.Windows.Input.MouseButtonEventArgs)
        e.Handled = True
        '收起动画还没跑完就再点，一律忽略：宁可少响应一次，也不要状态错乱
        If IsClosingOverflow Then Return
        If OverflowPopup.IsOpen Then CloseOverflowMenu() Else OpenOverflowMenu()
    End Sub

    Private Sub BtnTitleOverflow_MouseEnter(sender As Object, e As MouseEventArgs)
        SyncOverflowBackground(90)
    End Sub

    Private Sub BtnTitleOverflow_MouseLeave(sender As Object, e As MouseEventArgs)
        SyncOverflowBackground(150)
    End Sub

    ''' <summary>
    ''' 指针是否真的停在按钮上。不用 IsMouseOver：弹窗接管鼠标后，
    ''' 标题栏按钮的 MouseLeave 不一定会派发，IsMouseOver 会一直停在 True。
    ''' </summary>
    Private Function IsPointerOnOverflowButton() As Boolean
        If BtnTitleOverflow Is Nothing OrElse Not BtnTitleOverflow.IsVisible Then Return False
        Dim Pt = System.Windows.Input.Mouse.GetPosition(BtnTitleOverflow)
        Return Pt.X >= 0 AndAlso Pt.Y >= 0 AndAlso Pt.X <= BtnTitleOverflow.ActualWidth AndAlso Pt.Y <= BtnTitleOverflow.ActualHeight
    End Function

    ''' <summary>
    ''' 把颜色属性动画到"目标色"。AaColor 的实色重载吃的是增量（NewColor = 当前色 + Delta），
    ''' 直接传目标色会一路累加——悬停几次就越变越白。这里自己算差值。
    ''' </summary>
    Private Sub AnimateTo(Element As FrameworkElement, Prop As DependencyProperty, Target As MyColor, Time As Integer, Name As String)
        If Element Is Nothing Then Return
        Dim Current As New MyColor(Element.GetValue(Prop))
        AniStart(AaColor(Element, Prop, Target - Current, Time), Name)
    End Sub

    ''' <summary>
    ''' 按「是否当前页入口 / 指针是否停在按钮上」重算底色并过渡。
    ''' 指针状态是现算的，所以同一个状态反复调用不会起新动画。
    ''' </summary>
    Private Sub SyncOverflowBackground(Time As Integer, Optional Force As Boolean = False)
        If BtnTitleOverflow Is Nothing Then Return
        Dim State As String
        Dim Target As MyColor
        If IsOverflowActive Then
            State = "active"
            Target = New MyColor(255, 255, 255)
        ElseIf IsPointerOnOverflowButton() Then
            State = "hover"
            Target = New MyColor(56, 255, 255, 255)
        Else
            State = "idle"
            Target = ColorSemiTransparent
        End If
        If Not Force AndAlso State = OverflowBgState Then Return
        OverflowBgState = State
        AnimateTo(BtnTitleOverflow, BackgroundProperty, Target, Time, "TitleOverflow Background")
    End Sub

    ''' <summary>
    ''' 弹窗展开时指针会进到另一个窗口，按钮收不到 MouseLeave，
    ''' 悬停底色就会一直挂着——所以鼠标一动就现算一次。
    ''' </summary>
    Private Sub FormMain_OverflowMouseMove(sender As Object, e As System.Windows.Input.MouseEventArgs)
        If BtnTitleOverflow Is Nothing OrElse Not BtnTitleOverflow.IsVisible Then Return
        SyncOverflowBackground(150)
    End Sub

    ''' <summary>
    ''' 当前页的入口被折叠时点亮按钮，告诉用户"当前页在这个菜单里"。
    ''' </summary>
    Private Sub SetOverflowActive(Active As Boolean)
        If BtnTitleOverflow Is Nothing Then Return
        If IsOverflowActive <> Active Then
            IsOverflowActive = Active
            If Active Then
                AniStart(AaColor(BtnTitleOverflowArrow, System.Windows.Shapes.Shape.StrokeProperty, "ColorBrush3", 120), "TitleOverflow Arrow")
            Else
                AnimateTo(BtnTitleOverflowArrow, System.Windows.Shapes.Shape.StrokeProperty, New MyColor(255, 255, 255), 120, "TitleOverflow Arrow")
            End If
        End If
        '底色不能靠状态没变就跳过：悬停底色可能还挂在按钮上
        SyncOverflowBackground(120)
    End Sub

    Private Sub OverflowRow_MouseEnter(sender As Object, e As MouseEventArgs)
        Dim Row = TryCast(sender, Border)
        If Row Is Nothing Then Return
        AnimateTo(Row, BackgroundProperty, New MyColor(30, 255, 255, 255), 90, "TitleOverflow Row " & Row.GetHashCode())
    End Sub

    Private Sub OverflowRow_MouseLeave(sender As Object, e As MouseEventArgs)
        Dim Row = TryCast(sender, Border)
        If Row Is Nothing Then Return
        AnimateTo(Row, BackgroundProperty, New MyColor(0, 255, 255, 255), 150, "TitleOverflow Row " & Row.GetHashCode())
    End Sub

    Private Sub OverflowRow_MouseUp(sender As Object, e As System.Windows.Input.MouseButtonEventArgs)
        Dim Row = TryCast(sender, Border)
        If Row Is Nothing Then Return
        e.Handled = True
        CloseOverflowMenu()
        Dim Btn = TryCast(Row.Tag, MyRadioButton)
        If Btn Is Nothing Then Return
        '复用正常的入口点击逻辑，页面跳转与勾选同步都不用重写
        BtnTitleSelect_Click(Btn, True)
    End Sub

    ''' <summary>
    ''' 为折叠进来的入口生成一行（图标 + 文字），图标解析失败就只留文字。
    ''' </summary>
    Private Function CreateOverflowRow(NavItem As ModPlugin.PluginNavItem, Btn As MyRadioButton) As Border
        Dim Row As New Border With {
            .CornerRadius = New CornerRadius(7),
            .Padding = New Thickness(10, 7, 16, 7),
            .MinHeight = 32,
            .Background = New SolidColorBrush(New MyColor(0, 255, 255, 255)),
            .Cursor = Cursors.Hand,
            .Tag = Btn
        }
        Dim Line As New StackPanel With {.Orientation = Orientation.Horizontal}
        Dim ForegroundBrush = TryCast(TryFindResource("ColorBrushGray1"), Brush)
        If ForegroundBrush Is Nothing Then ForegroundBrush = New SolidColorBrush(Colors.White)
        Dim Glyph As System.Windows.Shapes.Path = Nothing
        If Not String.IsNullOrWhiteSpace(NavItem.Icon) Then
            Try
                Dim Conv = System.ComponentModel.TypeDescriptor.GetConverter(GetType(Geometry))
                Dim Geo = TryCast(Conv.ConvertFromString(NavItem.Icon), Geometry)
                If Geo IsNot Nothing Then
                    Glyph = New System.Windows.Shapes.Path With {
                        .Data = Geo,
                        .Fill = ForegroundBrush,
                        .Stretch = Stretch.Uniform,
                        .MaxWidth = 16,
                        .MaxHeight = 16,
                        .Width = 16,
                        .HorizontalAlignment = HorizontalAlignment.Center,
                        .VerticalAlignment = VerticalAlignment.Center
                    }
                End If
            Catch ex As Exception
                Logger.Error(ex, "插件入口图标解析失败：" & NavItem.Text, LogBehavior.None)
            End Try
        End If
        If Glyph IsNot Nothing Then Line.Children.Add(Glyph)
        Line.Children.Add(New TextBlock With {
            .Text = NavItem.Text,
            .FontSize = 13.5,
            .Foreground = ForegroundBrush,
            .VerticalAlignment = VerticalAlignment.Center,
            .Margin = New Thickness(If(Glyph Is Nothing, 0, 8), 0, 0, 0)
        })
        Row.Child = Line
        AddHandler Row.MouseEnter, AddressOf OverflowRow_MouseEnter
        AddHandler Row.MouseLeave, AddressOf OverflowRow_MouseLeave
        AddHandler Row.MouseLeftButtonUp, AddressOf OverflowRow_MouseUp
        Return Row
    End Function

    ''' <summary>
    ''' 按当前窗口宽度决定显示几个插件入口，其余折叠进「更多」。
    ''' 标题栏是三列 1* / Auto / 1*，中间列最多只能占「两侧各留一份预留」之后的宽度，
    ''' 超过就会压到左侧品牌区（Harness 徽标）或右侧窗口按钮上。
    ''' </summary>
    Private Sub FitPluginNav()
        '徽标正在做宽度动画：先不重算，等它落定再算一次，否则「更多」会每帧闪
        If SuffixAnimating Then Return
        If IsFittingPluginNav Then Return
        If PanTitleSelect Is Nothing OrElse Not PanTitleSelect.IsLoaded Then Return
        Dim W As Double = PanTitle.ActualWidth
        If W < 240 Then Return
        IsFittingPluginNav = True
        Try
            EnsureTitleOverflowButton()
            For Each Btn In PluginNavButtons
                Btn.Visibility = Visibility.Visible
            Next

            '左侧品牌区实际占到多宽（logo 与 Harness 徽标都在第 0 列）
            Dim LeftBlock As Double = 60
            For Each Child As Object In PanTitleMain.Children
                Dim Fe = TryCast(Child, FrameworkElement)
                If Fe Is Nothing OrElse Fe.Visibility <> Visibility.Visible Then Continue For
                If Grid.GetColumn(Fe) <> 0 Then Continue For
                Try
                    LeftBlock = Math.Max(LeftBlock, Fe.TranslatePoint(New Point(Fe.ActualWidth, 0), PanTitle).X + 6)
                Catch
                End Try
            Next
            '右侧窗口按钮实际占到多宽
            Dim RightBlock As Double = 84
            Try
                RightBlock = Math.Max(RightBlock, W - BtnTitleMin.TranslatePoint(New Point(0, 0), PanTitle).X + 6)
            Catch
            End Try

            Dim Available As Double = W - LeftBlock - RightBlock - 26 '导航紧跟在品牌右侧，不再居中
            If Available <= 0 Then Return

            '内置入口是固定成本，先扣掉
            Dim Used As Double = 0
            For Each Child As Object In PanTitleSelect.Children
                Dim Btn = TryCast(Child, MyRadioButton)
                If Btn Is Nothing Then Continue For
                If Btn.Visibility <> Visibility.Visible Then Continue For
                If Val(Btn.Tag) >= 100 Then Continue For
                Btn.Measure(New Size(Double.PositiveInfinity, 27))
                Used += Btn.DesiredSize.Width
            Next

            Dim Widths As New List(Of Double)
            Dim Total As Double = 0
            For Each Btn In PluginNavButtons
                Btn.Measure(New Size(Double.PositiveInfinity, 27))
                Widths.Add(Btn.DesiredSize.Width)
                Total += Btn.DesiredSize.Width
            Next
            Dim Budget As Double = Available - Used - 12
            If Total <= Budget Then
                BtnTitleOverflow.Visibility = Visibility.Collapsed
                If OverflowPopup.IsOpen Then OverflowPopup.IsOpen = False
                OverflowList.Children.Clear()
                Return
            End If

            '放不下：先给「更多」按钮留出位置，再从尾部往前折叠
            BtnTitleOverflow.Measure(New Size(Double.PositiveInfinity, 27))
            Budget -= BtnTitleOverflow.DesiredSize.Width
            Dim Running As Double = 0
            Dim FirstHidden As Integer = PluginNavButtons.Count
            For I As Integer = 0 To Widths.Count - 1
                Running += Widths(I)
                If Running > Budget Then
                    FirstHidden = I
                    Exit For
                End If
            Next

            For I As Integer = FirstHidden To PluginNavButtons.Count - 1
                PluginNavButtons(I).Visibility = Visibility.Collapsed
            Next
            BtnTitleOverflow.Visibility = Visibility.Visible
            If OverflowPopup.IsOpen Then OverflowPopup.IsOpen = False
            OverflowList.Children.Clear()

            For I As Integer = FirstHidden To PluginNavButtons.Count - 1
                If I >= ModPlugin.PluginNavItems.Count Then Exit For
                OverflowList.Children.Add(CreateOverflowRow(ModPlugin.PluginNavItems(I), PluginNavButtons(I)))
            Next
            Logger.Info($"插件入口溢出：折叠 {OverflowList.Children.Count} 个到「更多」（可用 {Available:0}，需要 {Total:0}）")
            '事务到这里已经全部落地（可见性、菜单、日志），这时才放纯视觉过渡
        Catch ex As Exception
            Logger.Error(ex, "计算标题栏入口宽度失败", LogBehavior.None)
        Finally
            IsFittingPluginNav = False
            '折叠/展开会改变「当前页入口」是否可见，勾选状态要跟着重算。
            '放在 Finally 里，宽度足够、提前 Return 的那条路径也能同步到。
            RefreshPluginNavCheck()
        End Try
    End Sub
    Private LastPluginNavSignature As String = Nothing
    ''' <summary>
    ''' 按插件注册的入口重建标题栏按钮（插件刷新后调用）。
    ''' </summary>
    Public Sub RefreshPluginNav()
        Dim SigParts As New List(Of String) From {
            If(ModPlugin.IsBuiltInPageEnabled(1), "1", "0"),
            If(ModPlugin.IsBuiltInPageEnabled(2), "1", "0")
        }
        For Each Item As ModPlugin.PluginNavItem In ModPlugin.PluginNavItems
            SigParts.Add(If(Item.Text, "") & ChrW(31) & If(Item.Icon, ""))
        Next
        Dim NewSignature As String = String.Join(ChrW(30), SigParts)
        If LastPluginNavSignature = NewSignature AndAlso PluginNavButtons.Count = ModPlugin.PluginNavItems.Count AndAlso BtnTitleOverflow IsNot Nothing Then
            Return
        End If
        LastPluginNavSignature = NewSignature
        '移除旧插件按钮
        Dim Old As New List(Of MyRadioButton)
        For Each Child As Object In PanTitleSelect.Children
            If TypeOf Child Is MyRadioButton Then
                Dim Btn = CType(Child, MyRadioButton)
                Dim BtnTag As Integer = 0
                Try
                    BtnTag = CInt(Val(If(Btn.Tag, 0)))
                Catch
                    BtnTag = 0
                End Try
                If BtnTag >= 100 Then Old.Add(Btn)
            End If
        Next
        For Each Btn In Old
            PanTitleSelect.Children.Remove(Btn)
        Next
        '加入新插件按钮
        PluginNavButtons.Clear()
        Dim Index As Integer = 0
        For Each Item As ModPlugin.PluginNavItem In ModPlugin.PluginNavItems
            Dim Btn As New MyRadioButton With {
                .Text = Item.Text,
                .Tag = (100 + Index).ToString(),
                .Margin = New Thickness(5, 0, 5, 0),
                .LogoScale = 0.9,
                .ExternalCheckedBackground = True
            }
            If Not String.IsNullOrWhiteSpace(Item.Icon) Then
                Try
                    Btn.Logo = Item.Icon
                Catch ex As Exception
                    '图标是几何路径字符串，写错会直接抛异常；不能让一个坏图标中断整轮刷新
                    If Item.Owner IsNot Nothing Then Item.Owner.AddEvent("图标格式不合法，已改用纯文字入口")
                    Logger.Error(ex, "插件入口图标解析失败：" & Item.Text, LogBehavior.None)
                End Try
            End If
            AddHandler Btn.Check, AddressOf BtnTitleSelect_Click
            PanTitleSelect.Children.Add(Btn)
            PluginNavButtons.Add(Btn)
            Index += 1
        Next
        'v8：内置「下载」「联机」入口默认隐藏（对应页面由插件提供）
        For Each Child As Object In PanTitleSelect.Children.Cast(Of UIElement)().ToList()
            Dim BuiltInBtn As MyRadioButton = TryCast(Child, MyRadioButton)
            If BuiltInBtn Is Nothing Then Continue For
            Dim TagValue As Integer = 0
            If Not Integer.TryParse(If(BuiltInBtn.Tag, "").ToString(), TagValue) Then Continue For
            If TagValue >= 100 Then Continue For
            'v8：下载 / 联机两个功能页默认不随启动器提供，内置入口始终隐藏
                BuiltInBtn.Visibility = If(TagValue = 1 OrElse TagValue = 2, If(ModPlugin.IsBuiltInPageEnabled(TagValue), Visibility.Visible, Visibility.Collapsed), Visibility.Visible)
        Next
        '「更多」入口始终排在最后，然后按当前宽度决定折叠几个
        EnsureTitleOverflowButton()
        PanTitleSelect.Children.Remove(BtnTitleOverflow)
        PanTitleSelect.Children.Add(BtnTitleOverflow)
        Logger.Info($"插件入口已刷新，共 {Index} 个")
        RefreshPluginNavCheck()
        FitPluginNav()
    End Sub
    ''' <summary>
    ''' 通过点击返回按钮或手动触发返回来改变页面。
    ''' </summary>
    Public Sub PageBack() Handles BtnTitleInner.Click
        If PageStack.Any() Then
            PageChangeActual(PageStack(0))
        Else
            PageChange(PageType.Launch)
        End If
    End Sub

    '实际处理页面切换
    ''' <summary>
    ''' 切换现有页面的实际方法。
    ''' </summary>
    Private Sub PageChangeActual(Stack As PageStackData, Optional SubType As PageSubType = -1)
        If PageCurrent = Stack AndAlso (PageCurrentSub = SubType OrElse SubType = -1) Then Return
        'v8：下载 / 联机两个功能页默认不再随启动器提供，由插件页面替代；内置页一律不可达（Host.Navigate 经 SkipSlotRedirect 放行）
        If Not SkipSlotRedirect AndAlso (Stack.Page = PageType.Download OrElse Stack.Page = PageType.Link) AndAlso Not ModPlugin.IsBuiltInPageEnabled(CInt(Stack.Page)) Then
            ModMain.Hint("该功能由插件提供，请到「插件」页启用对应插件", HintType.Blue, True)
            Stack = New PageStackData With {.Page = PageType.Launch}
        End If
        If Stack.Page = PageType.InstanceSetup AndAlso PageInstanceLeft.Instance IsNot Nothing AndAlso McInstanceLock.IsLocked(PageInstanceLeft.Instance) Then
            Hint("该版本正在被修改，暂时无法进入版本设置！", HintType.Red)
            Return
        End If
        AniControlEnabled += 1
        Try

#Region "子页面处理"
            Dim PageName As String = PageNameGet(Stack)
            If PageName = "" Then
                '即将切换到一个顶级页面
                PageChangeExit()
            Else
                '即将切换到一个子页面
                If PageStack.Any Then
                    '子页面 → 另一个子页面，更新
                    AniStart({
                        AaOpacity(LabTitleInner, -LabTitleInner.Opacity, 130),
                        AaCode(Sub() LabTitleInner.Text = PageName,, True),
                        AaOpacity(LabTitleInner, 1, 150, 30)
                    }, "FrmMain Titlebar SubLayer")
                    If PageStack.Contains(Stack) Then
                        '返回到更上层的子页面
                        Do While PageStack.Contains(Stack)
                            PageStack.RemoveAt(0)
                        Loop
                    Else
                        '进入更深层的子页面
                        PageStack.Insert(0, PageCurrent)
                    End If
                Else
                    '主页面 → 子页面，进入
                    PanTitleInner.Visibility = Visibility.Visible
                    PanTitleMain.IsHitTestVisible = False
                    PanTitleInner.IsHitTestVisible = True
                    PageNameRefresh(Stack)
                    AniStart({
                        AaOpacity(PanTitleMain, -PanTitleMain.Opacity, 150),
                        AaX(PanTitleMain, 12 - PanTitleMain.Margin.Left, 150,, New AniEaseInFluent(AniEasePower.Weak)),
                        AaOpacity(PanTitleInner, 1 - PanTitleInner.Opacity, 150, 200),
                        AaX(PanTitleInner, -PanTitleInner.Margin.Left, 350, 200, New AniEaseOutBack),
                        AaCode(Sub() PanTitleMain.Visibility = Visibility.Collapsed,, True)
                    }, "FrmMain Titlebar FirstLayer")
                    PageStack.Insert(0, PageCurrent)
                End If
            End If
#End Region

#Region "实际更改页面框架 UI"
            PageLast = PageCurrent
            PageCurrent = Stack
            Select Case Stack.Page
                Case PageType.Launch '启动
                    PageChangeAnim(FrmLaunchLeft, FrmLaunchRight)
                Case PageType.Download '下载
                    If FrmDownloadLeft Is Nothing Then FrmDownloadLeft = New PageDownloadLeft
                    'PageGet 方法会在未设置 SubType 时指定默认值，并建立相关页面的实例
                    PageChangeAnim(FrmDownloadLeft, FrmDownloadLeft.PageGet(SubType))
                Case PageType.Link '联机
                    If FrmLinkMain Is Nothing Then FrmLinkMain = New PageLinkMain
                    PageChangeAnim(New MyPageLeft, FrmLinkMain)
                Case PageType.Setup '设置
                    If FrmSetupLeft Is Nothing Then FrmSetupLeft = New PageSetupLeft
                    PageChangeAnim(FrmSetupLeft, FrmSetupLeft.PageGet(SubType))
                Case PageType.Other '更多
                    If FrmOtherLeft Is Nothing Then FrmOtherLeft = New PageOtherLeft
                    PageChangeAnim(FrmOtherLeft, FrmOtherLeft.PageGet(SubType))
                Case PageType.Plugin '插件
                    If FrmPlugin Is Nothing Then FrmPlugin = New PagePlugin
                    If FrmPluginLeft Is Nothing Then FrmPluginLeft = New PagePluginLeft
                    PageChangeAnim(FrmPluginLeft, FrmPlugin)
                Case CType(100, PageType) To CType(199, PageType) '插件自定义页面
                    Dim PluginIndex As Integer = CInt(Stack.Page) - 100
                    Dim PluginPage As FrameworkElement = Nothing
                    If PluginIndex >= 0 AndAlso PluginIndex < ModPlugin.PluginNavItems.Count Then
                        PluginPage = CreatePluginPage(ModPlugin.PluginNavItems(PluginIndex).Page)
                    End If
                    If PluginPage Is Nothing Then PluginPage = New PagePlugin
                    PageChangeAnim(New MyPageLeft, PluginPage)
                Case PageType.InstanceSelect '版本选择
                    If FrmSelectLeft Is Nothing Then FrmSelectLeft = New PageSelectLeft
                    If FrmSelectRight Is Nothing Then FrmSelectRight = New PageSelectRight
                    If Not String.IsNullOrEmpty(McFolderSelected) AndAlso DirectoryUtils.Exists(McFolderSelected) Then
                        LoaderFolderRun(McInstanceListLoader, McFolderSelected, LoaderFolderRunType.RunOnUpdated, MaxDepth:=1, ExtraPath:="versions\")
                    End If
                    PageChangeAnim(FrmSelectLeft, FrmSelectRight)
                Case PageType.TaskManager '任务管理
                    If FrmSpeedLeft Is Nothing Then FrmSpeedLeft = New PageSpeedLeft
                    If FrmSpeedRight Is Nothing Then FrmSpeedRight = New PageSpeedRight
                    PageChangeAnim(FrmSpeedLeft, FrmSpeedRight)
                Case PageType.InstanceSetup '版本设置
                    If FrmInstanceLeft Is Nothing Then FrmInstanceLeft = New PageInstanceLeft
                    PageChangeAnim(FrmInstanceLeft, FrmInstanceLeft.PageGet(SubType))
                Case PageType.ResourceDetail '社区资源详情
                    If FrmDownloadResourceDetail Is Nothing Then FrmDownloadResourceDetail = New PageDownloadResourceDetail
                    PageChangeAnim(New MyPageLeft, FrmDownloadResourceDetail)
                Case PageType.HelpDetail '帮助详情
                    PageChangeAnim(New MyPageLeft, Stack.Additional(1))
            End Select
#End Region

#Region "设置为最新状态"
            BtnExtraDownload.ShowRefresh()
            BtnExtraApril.ShowRefresh()
#End Region

            Logger.Info($"切换主要页面：{Stack.Page}, {SubType}")
            Dim EffectiveSub As Integer = CInt(SubType)
            If EffectiveSub = -1 AndAlso (Stack.Page = PageType.Download OrElse Stack.Page = PageType.Setup OrElse Stack.Page = PageType.Other OrElse Stack.Page = PageType.InstanceSetup) Then
                EffectiveSub = CInt(PageCurrentSub)
            End If
            ModPlugin.RaisePageChanged(CInt(Stack.Page), EffectiveSub, PageName) 'API v6/v13：任何入口切页都广播一次（含结构化页面信息）
            '页面切换事件由 ModPlugin.RaisePageChanged 统一广播（API v6 起事件总线也走同一条路径）
        Catch ex As Exception
            Logger.Error(ex, $"切换主要页面失败（ID {PageCurrent.Page}）")
        Finally
            AniControlEnabled -= 1
        End Try
    End Sub
    ''' <summary>
    ''' 创建一个插件页面实例（失败时返回 Nothing）。
    ''' </summary>
    Private Function CreatePluginPage(Info As ModPlugin.PluginPageInfo) As FrameworkElement
        If Info Is Nothing OrElse Info.Factory Is Nothing Then Return Nothing
        Try
            Dim Element = Info.Factory.Invoke()
            If Element Is Nothing Then Return Nothing
            Return New PagePluginHost(Element)
        Catch ex As Exception
            Logger.Error(ex, "创建插件页面失败：" & Info.Title, LogBehavior.None)
            Hint("插件页面创建失败：" & ex.Message, HintType.Red)
            Return Nothing
        End Try
    End Function

    Private Sub PageChangeAnim(TargetLeft As FrameworkElement, TargetRight As FrameworkElement)
        AniStop("FrmMain LeftChange")
        AniStop("PageLeft PageChange") '停止左边栏变更导致的右页面切换动画，防止它与本动画一起触发多次 PageOnEnter
        AniControlEnabled += 1
        '清除新页面关联性
        If TargetLeft.Parent IsNot Nothing Then TargetLeft.SetValue(ContentPresenter.ContentProperty, Nothing)
        If TargetRight IsNot Nothing AndAlso TargetRight.Parent IsNot Nothing Then TargetRight.SetValue(ContentPresenter.ContentProperty, Nothing)
        PageLeft = TargetLeft
        PageRight = TargetRight
        '触发页面通用动画
        CType(PanMainLeft.Child, MyPageLeft).TriggerHideAnimation()
        CType(PanMainRight.Child, MyPageRight).PageOnExit()
        AniControlEnabled -= 1
        '执行动画
        AniStart({
            AaCode(
            Sub()
                AniControlEnabled += 1
                '把新页面添加进容器
                PanMainLeft.Child = PageLeft
                PageLeft.Opacity = 0
                PanMainLeft.Background = Nothing
                AniControlEnabled -= 1
                RunInUi(Sub() PanMainLeft_Resize(PanMainLeft.ActualWidth), True)
            End Sub, 110),
            AaCode(
            Sub()
                '延迟触发页面通用动画，以使得在 Loaded 事件中加载的控件得以处理
                PageLeft.Opacity = 1
                PageLeft.TriggerShowAnimation()
            End Sub, 30, True)
        }, "FrmMain PageChangeLeft")
        AniStart({
            AaCode(
            Sub()
                AniControlEnabled += 1
                CType(PanMainRight.Child, MyPageRight).PageOnForceExit()
                '把新页面添加进容器
                PanMainRight.Child = PageRight
                PageRight.Opacity = 0
                PanMainRight.Background = Nothing
                AniControlEnabled -= 1
                RunInUi(Sub() BtnExtraBack.ShowRefresh(), True)
            End Sub, 110),
            AaCode(
            Sub()
                '延迟触发页面通用动画，以使得在 Loaded 事件中加载的控件得以处理
                PageRight.Opacity = 1
                PageRight.PageOnEnter()
            End Sub, 30, True)
        }, "FrmMain PageChangeRight")
    End Sub
    ''' <summary>
    ''' 退出子界面。
    ''' </summary>
    Private Sub PageChangeExit()
        If PageStack.Any Then
            '子页面 → 主页面，退出
            PanTitleMain.Visibility = Visibility.Visible
            PanTitleMain.IsHitTestVisible = True
            PanTitleInner.IsHitTestVisible = False
            AniStart({
                AaOpacity(PanTitleInner, -PanTitleInner.Opacity, 150),
                AaX(PanTitleInner, -18 - PanTitleInner.Margin.Left, 150,, New AniEaseInFluent),
                AaOpacity(PanTitleMain, 1 - PanTitleMain.Opacity, 150, 200),
                AaX(PanTitleMain, -PanTitleMain.Margin.Left, 350, 200, New AniEaseOutBack(AniEasePower.Weak)),
                AaCode(Sub() PanTitleInner.Visibility = Visibility.Collapsed,, True)
            }, "FrmMain Titlebar FirstLayer")
            PageStack.Clear()
        Else
            '主页面 → 主页面，无事发生
        End If
    End Sub

    '左边栏改变
    Protected Overrides Sub OnDpiChanged(oldDpi As DpiScale, newDpi As DpiScale)
        MyBase.OnDpiChanged(oldDpi, newDpi)
        RectLeftBorder.BorderThickness = New Thickness(0, 0, 1 / newDpi.DpiScaleX, 0)
    End Sub
    Private Sub PanMainLeft_SizeChanged(sender As Object, e As SizeChangedEventArgs) Handles PanMainLeft.SizeChanged
        If Not e.WidthChanged Then Return
        PanMainLeft_Resize(e.NewSize.Width)
    End Sub
    Private Sub PanMainLeft_Resize(NewWidth As Double)
        Dim Delta As Double = NewWidth - PanLeft.Width
        If Math.Abs(Delta) > 0.1 AndAlso AniControlEnabled = 0 Then
            If PanMain.Opacity < 0.1 Then PanMainLeft.IsHitTestVisible = False '避免左边栏指向背景未能完美覆盖左边栏
            If NewWidth > 0 Then
                '宽度足够，显示
                AniStart({
                    AaWidth(PanLeft, Delta, 180,, New AniEaseOutFluent(AniEasePower.ExtraStrong)),
                    AaOpacity(RectLeftShadow, 1 - RectLeftShadow.Opacity, 180),
                    AaCode(Sub() PanMainLeft.IsHitTestVisible = True, 150)
                }, "FrmMain LeftChange", True)
            Else
                '宽度不足，隐藏
                AniStart({
                    AaWidth(PanLeft, -PanLeft.Width, 180,, New AniEaseOutFluent),
                    AaOpacity(RectLeftShadow, -RectLeftShadow.Opacity, 180),
                    AaCode(Sub() PanMainLeft.IsHitTestVisible = True, 150)
                }, "FrmMain LeftChange", True)
            End If
        Else
            PanLeft.Width = NewWidth
            RectLeftShadow.Opacity = If(NewWidth > 0, 1, 0)
            PanMainLeft.IsHitTestVisible = True
            AniStop("FrmMain LeftChange")
        End If
    End Sub

#End Region

#Region "控件拖动"

    '在时钟中调用，使得即使鼠标在窗口外松开，也可以释放控件
    Public Sub DragTick()
        If DragControl Is Nothing Then Return
        If Not Mouse.LeftButton = MouseButtonState.Pressed Then
            DragStop()
        End If
    End Sub
    '在鼠标移动时调用，以改变 Slider 位置
    Public Sub DragDoing() Handles PanBack.MouseMove
        If DragControl Is Nothing Then Return
        If Mouse.LeftButton = MouseButtonState.Pressed Then
            DragControl.DragDoing()
        Else
            DragStop()
        End If
    End Sub
    Public Sub DragStop()
        '存在其他线程调用的可能性，因此需要确保在 UI 线程运行
        RunInUi(Sub()
                    If DragControl Is Nothing Then Return
                    Dim Control = DragControl
                    DragControl = Nothing
                    Control.DragStop() '控件会在该事件中判断 DragControl，所以得放在后面
                End Sub)
    End Sub

#End Region

#Region "附加按钮"

    '音乐
    Private Sub BtnExtraMusic_Click(sender As Object, e As EventArgs) Handles BtnExtraMusic.Click
        MusicControlPause()
    End Sub
    Private Sub BtnExtraMusic_RightClick(sender As Object, e As EventArgs) Handles BtnExtraMusic.RightClick
        MusicControlNext()
    End Sub

    '任务管理
    Private Sub BtnExtraDownload_Click(sender As Object, e As EventArgs) Handles BtnExtraDownload.Click
        PageChange(PageType.TaskManager)
    End Sub
    Private Function BtnExtraDownload_ShowCheck() As Boolean
        Return HasDownloadingTask() AndAlso Not PageCurrent = PageType.TaskManager
    End Function

    '投降
    Public Sub AprilGiveup() Handles BtnExtraApril.Click
        If IsAprilEnabled AndAlso Not IsAprilGiveup Then
            Hint("=D", HintType.Green)
            IsAprilGiveup = True
            FrmLaunchLeft.AprilScaleTrans.ScaleX = 1
            FrmLaunchLeft.AprilScaleTrans.ScaleY = 1
            BtnExtraApril.ShowRefresh()
        End If
    End Sub
    Public Function BtnExtraApril_ShowCheck() As Boolean
        Return IsAprilEnabled AndAlso Not IsAprilGiveup AndAlso PageCurrent = PageType.Launch
    End Function

    '关闭 Minecraft
    Public Sub BtnExtraShutdown_Click() Handles BtnExtraShutdown.Click
        Try
            If McLaunchLoaderReal IsNot Nothing Then McLaunchLoaderReal.Cancel()
            For Each Watcher In McWatcherList
                Watcher.Kill()
            Next
            Hint("已关闭运行中的 Minecraft！", HintType.Green)
        Catch ex As Exception
            Logger.Error(ex, "强制关闭所有 Minecraft 失败")
        End Try
    End Sub
    Public Function BtnExtraShutdown_ShowCheck() As Boolean
        Return HasRunningMinecraft
    End Function

    ''' <summary>
    ''' 返回顶部。
    ''' </summary>
    Public Sub BackToTop() Handles BtnExtraBack.Click
        Dim RealScroll As MyScrollViewer = BtnExtraBack_GetRealChild()
        If RealScroll IsNot Nothing Then
            RealScroll.PerformVerticalOffsetDelta(-RealScroll.VerticalOffset)
        Else
            Logger.Error("无法返回顶部，未找到合适的 RealScroll", LogBehavior.Toast)
        End If
    End Sub
    Private Function BtnExtraBack_ShowCheck() As Boolean
        Dim RealScroll As MyScrollViewer = BtnExtraBack_GetRealChild()
        Return RealScroll IsNot Nothing AndAlso RealScroll.Visibility = Visibility.Visible AndAlso RealScroll.VerticalOffset > Height + If(BtnExtraBack.Show, 0, 700)
    End Function
    Private Function BtnExtraBack_GetRealChild() As MyScrollViewer
        If PanMainRight.Child Is Nothing OrElse TypeOf PanMainRight.Child IsNot MyPageRight Then Return Nothing
        Dim Page As MyPageRight = PanMainRight.Child
        Return Page.FindName(Page.PanScroll)
    End Function

#End Region

    '愚人节鼠标位置
    Public lastMouseArg As MouseEventArgs = Nothing
    Private Sub FormMain_MouseMove(sender As Object, e As MouseEventArgs) Handles Me.MouseMove
        lastMouseArg = e
    End Sub

End Class