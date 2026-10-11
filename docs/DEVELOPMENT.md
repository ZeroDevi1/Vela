# Vela for Windows 开发文档

版本：0.1，2026-09-10。状态：正式客户端设计基线；M1 独立技术原型已创建并构建，实际结果见 [M1 记录](validation/M1.md)。

## 1. 目标与约束

构建原生 WinUI 3 Windows 客户端，功能范围以 [macOS 对齐重做计划](MACOS_PARITY_PLAN.md)（旧对照表见 [archive](archive/FEATURE_PARITY-android.md)） 为准。来源是本地 Vela 分支，而非仅上游 JellyCine。保留多账号、Jellyfin/Emby、聚合与目录、播放、下载、音乐、阅读、订阅、连接、管理及设置的业务语义。

UI 使用 `Microsoft.UI.Xaml` 与 Windows Fluent 控件。业务 UI 不使用 Electron、网页套壳、WPF、MAUI 或 Compose Desktop；书籍正文或特定预告片来源可使用隔离 WebView2 内容区域，其导航和操作仍由 WinUI 承载。

正式工程划分与业务能力仍是待实现设计；M1 原型只证明记录中列出的技术行为，存在技术验证门槛的能力不能宣称已支持。

## 2. 技术与平台基线

### 2.1 已核实的版本

| 层 | 选择 | 依据与锁定方式 |
| --- | --- | --- |
| 语言/运行时 | C#，.NET 10 LTS | 本机 SDK `10.0.401`；M1 写 `global.json` 固定稳定 SDK，不使用本机安装的 .NET 11 Preview |
| UI/桌面 API | WinUI 3 + `Microsoft.WindowsAppSDK` **2.4.0** | 2026-09-10 官方 stable 页面与 NuGet 均核实；SDK 版本与 WinUI 3 名称分别管理 |
| Windows SDK | `10.0.26100.0` | 本机 Include 已安装；初始 TFM 规划 `net10.0-windows10.0.26100.0`，M1 用模板实编译确认 |
| MVVM | `CommunityToolkit.Mvvm` **8.4.2** | NuGet 当前稳定版本核实；使用可观察属性、异步命令与取消 |
| 组合与基础服务 | `Microsoft.Extensions.Hosting` **10.0.12** | DI、生命周期、日志；不为每个类增加无意义接口 |
| 本地数据 | `Microsoft.Data.Sqlite` **10.0.12** | 显式 SQL/参数化查询、版本化迁移，控制账号隔离与下载状态事务 |
| HTTP/JSON | `HttpClient` / `System.Text.Json` | 按服务类型与账号会话配置；DTO 与业务模型分离 |
| 主播放器 | Windows libmpv + 原生互操作 | 具体版本、构建选项、架构和哈希待 M1 锁定，不默认任意第三方 DLL 可用 |
| 兼容播放器 | Windows MediaPlayer + MediaPlayerElement | 能力有限且依系统编解码环境；作为明确的兼容路径，见 M1/M4 |
| 内容渲染 | WinUI 图文、Windows PDF、必要时 WebView2 | PDF/EPUB/漫画完整验证后锁定，不提前引入另一个 UI 框架 |
| 测试 | .NET 单元/契约测试 + Windows UI Automation | 测试框架及 UIA 驱动在 M1 以可维护性和实际可跑为准锁版本 |

版本来源：[Windows App SDK 发布通道](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-channels)、[2.4.0 稳定版说明](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-2-0?pivots=stable)、[WinUI 3 入门](https://learn.microsoft.com/en-us/windows/apps/get-started/start-here)、[.NET 10 LTS 支持政策](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)、[MVVM Toolkit](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/mvvm/)。NuGet 核对入口：[WindowsAppSDK](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.4.0)、[MVVM](https://www.nuget.org/packages/CommunityToolkit.Mvvm/8.4.2)、[Hosting](https://www.nuget.org/packages/Microsoft.Extensions.Hosting/10.0.12)、[SQLite](https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.12)。

M1 使用中央包管理及 lock file 记录依赖。后续升级必须有变更记录和相关回归，不使用浮动 `*`、preview/experimental 包冒充“最新稳定”。上述核对不等于这些组件已组合构建成功。

### 2.2 产品平台规划

- 默认先支持 **Windows 11 24H2 及以上、x64**；ARM64 在 M1 检查原生依赖供应，M8 做完整打包与实机验收。
- Windows 10 不是本期发布验收目标；这是项目维护范围选择，不是 WinUI 3 的最低系统限制。若需 Windows 10，M1 前调整最低版本和测试矩阵。
- 主要发行形式为签名 MSIX；开发使用模板支持的本地调试方式。便携版、商店上架与常驻 Windows Service 不默认增加。
- 默认系统主题，提供浅色/深色；先简中/英文开发，再补齐源语言配置的资源映射和缺失文案检查。
- 保留 Vela 名称与现有品牌来源；Windows 包身份、发布者证书、更新仓库待发行配置确定，本轮不占用或伪造外部标识。

微软入门文档当前提供 Visual Studio 2026 与 .NET CLI 两条路径；本机 .NET SDK 已存在，但 WinUI 模板、VS 工作负载、打包工具及 Developer Mode **尚未核实**。M1 先诊断，不因 `dotnet --info` 成功就判断环境可构建。[官方环境说明](https://learn.microsoft.com/en-us/windows/apps/get-started/start-here)

## 3. 工程组织与依赖

以下是后续工程结构，本轮不创建空壳目录或占位实现：

```text
Vela.slnx
global.json / Directory.Packages.props / Directory.Build.props
src/
  Vela.Domain/           领域身份、值对象、状态与匹配规则
  Vela.Application/      跨模块用例、会话协调、外部能力契约
  Vela.Infrastructure/   媒体/目录/连接 API、SQLite、凭据、文件与缓存
  Vela.Playback/         libmpv/Windows 播放适配、轨道、输出能力与事件
  Vela.App/              WinUI Pages、ViewModels、Controls、RESW、应用组合
tests/
  Vela.Core.Tests/       身份、状态、匹配、序列化与用例
  Vela.IntegrationTests/ HTTP/存储/原生组件契约
  Vela.UITests/          原生窗口与端到端导航
docs/
```

```mermaid
flowchart TD
    App[WinUI App / ViewModels] --> UseCases[Application 用例与契约]
    UseCases --> Domain[Domain 身份与规则]
    Infrastructure[Infrastructure API / SQLite / 凭据] --> UseCases
    Playback[Playback 引擎适配] --> UseCases
    App -. 仅启动组合 .-> Infrastructure
    App -. 播放视图组合 .-> Playback
```

ViewModel 不读取全局活动 token，不拼接媒体 URL，不直接运行 SQL。UI 层只协调展示状态、命令与焦点；Application 仅为真实跨功能流程建用例；Infrastructure 实现 HTTP/持久化边界；原生播放隔离在 Playback，避免资源句柄污染业务模型。

业务集合通过虚拟化和分页加载；网络、文件、数据库、解码不阻塞 UI 线程。原生回调在后台队列整理后经 DispatcherQueue 更新展示。所有长任务支持 CancellationToken，页面离开/账号失效/应用退出都有明确取消与释放路径。

## 4. 身份、存储和不变量

详细术语见 [CONTEXT.md](../CONTEXT.md)。拟定存储模型如下，字段名称可在实现中遵循 C# 风格，但语义不可更改。

| 实体 | 主键/归属 | 核心数据与约束 |
| --- | --- | --- |
| SavedAccount | 客户端生成的独立 `AccountId` | 服务类型、实例 ID（可未知）、UserId、显示名/备注、私密标记、活动线路；同名和重复添加不自动合并 |
| ServerLine | `AccountId + LineId` | 结构化 HTTP(S) base URI、名称、内外网属性；同一账号线路需校验实例/用户可用性 |
| Credential | `AccountId` 或外部连接 ID | DPAPI CurrentUser 保护的 token/refresh token；SQLite 只存引用，无明文密码 |
| LibraryIdentity | `AccountId + ItemId` | 条目与用户状态的访问身份；跨账号同 ID 不共享收藏/进度 |
| CatalogIdentity | 来源+媒体类型+ProviderId | TMDB/IMDb/豆瓣关联关系，禁止仅用中文标题或年份判等 |
| PlaybackSession | 本地 SessionId | 固定账号、条目/媒体源、服务端 PlaySessionId、选轨、路由快照、位置/播放方式 |
| DownloadJob | 独立 JobId | 账号、条目、媒体源、画质/音轨、目标文件、ETag、已写字节、明确状态、错误原因 |
| ReadingProgress | `AccountId + ItemId` | 页/章节/文本位置、阅读方向、格式及版本校验；不自动上传 |
| ExternalConnection | 独立 ConnectionId | MoviePilot/Seerr/Trakt/Discord 配置与凭据引用；不混为 SavedAccount |
| Subscription cache | 连接 ID+服务端订阅 ID | 只用于读缓存，服务端是真相；离线缓存不能冒充写入成功 |
| Preferences/cache | 应用、账号或媒体作用域 | schema version、更新时间/ETag；退出、切服、清缓存范围可解释 |

必须保持：

1. 跨服搜索/图片/下载/播放上报使用各自身份，不借用正在显示的服务器。
2. 私密服务器不参加应用级聚合请求及其缓存生成；进入私密服务器的单服功能仍可用。
3. 目录资源匹配为零时禁用播放；匹配多个结果时让用户明确选择。未知不是未入库、未看、未订阅或评分 0。
4. MoviePilot 订阅、媒体库收藏、Trakt 历史分别管理，不互相推导写入。
5. ticks 是 100ns 单位：`milliseconds = ticks / 10000`；使用 64 位整数，播放时间与 UTC/本地播出日期不可混用。
6. 图片键包含账号/服务器、ItemId、图种/标签、尺寸与增强参数；文件缓存包含资源版本。全 URL 日志与缓存文件名不得暴露 token。
7. 写操作只在服务端确认后更新对应状态；对于响应丢失的写请求，先回读再决定重试，不盲目重复新增订阅/歌单。

SQLite 迁移需要事务、失败回滚和升级前备份策略；敏感内容不进入备份导出。保存账号与 token 涉及两个存储时使用可恢复顺序：先写受保护凭据，再提交账号元数据；提交失败清理孤立凭据。启动检测孤立/缺失凭据并要求重新登录，不能恢复“假已登录”。

## 5. 网络与外部 API

### 5.1 媒体服务适配

Jellyfin 与 Emby 共享业务接口，但鉴权、URL 参数、能力和 DTO 差异由适配器显式表达。S07/S26 是源码契约参考，真实服务器版本在 M2/M4 联调记录，不能只以版本字符串推断所有能力。

| 场景 | 源协议面 | Windows 要求 |
| --- | --- | --- |
| 连接/登录 | `System/Info/Public`、用户名密码、QuickConnect | 地址规范化保留反代前缀；Quick Connect 初始化 POST，支持取消和有效期 |
| 媒体浏览 | Items、用户 Views/Resume、Shows NextUp/Seasons/Episodes | 显式 ParentId/用户/类型/递归/分页；保留服务端总数、末页和未知字段 |
| 收藏/已看 | 用户 FavoriteItems/PlayedItems | 归属当前命令携带的账号；明确方法和响应；403 不误作离线 |
| 播放 | `Items/{id}/PlaybackInfo`、视频流/字幕 | 为 Windows 生成能力档案，保留选定 MediaSourceId、PlaySessionId |
| 上报 | `Sessions/Playing`、`Progress`、`Stopped` | 固定会话、单位和播放方式；停止事件防重，异常退出不能声称已送达 |
| 音乐 | Audio stream/Lyrics、Playlists Items | 歌单顺序和重复保留；歌词 ticks 转换；原音频/MP3 路径可区分 |
| 图书/下载 | `Items/{id}/File`、原始/转码下载 | 带鉴权头、流式读取、Range/ETag 校验、取消与部分文件清理 |
| 管理 | 系统信息/会话/活动日志、Items 更新/删除/Refresh | 精确权限、确认和结果回读；不扩大为服务器管理后台全功能 |

鉴权优先请求头；源兼容规则中 Jellyfin 为 `MediaBrowser` scheme，Emby 为 `Emby`，必须用真实服务验证。确实只能通过资源 URL 传递时，按源实现 Jellyfin `ApiKey` / Emby `api_key` 编码，去除旧 token，防重复。第三方 STRM/重定向地址不继承媒体服务凭据。[源 Jellyfin 12 兼容记录](../../JellyCine/docs/jellyfin-12-compatibility.md)

### 5.2 目录与连接

- TMDB 为目录主源；复用源榜单、详情、类型、影片/剧集筛选语义。初始最多 2 个目录并发、20 秒超时；聚合服务器最多 3 个并发，按区块可取消。数值来自源文档，性能优化需留差异记录。
- 豆瓣经 MoviePilot 接口补全和评分，不增加 HTML 爬虫。缺连接、未知身份、未映射分别展示。
- MoviePilot 日历由 `subscribe/`、季集详情等组成，不假设存在 `/calendar`；保留 `episode_group`，按具体部署版本验证订阅写入。
- Bangumi 公共日历只表示公开放送；不能推断个人订阅、库内进度或全季历史。
- Seerr 保留发现/请求/额度/列表/详情；Trakt 保留设备授权和单独 scrobble；Discord/Cast 接入方式在 M1 专项验证。
- TMDB、MoviePilot、Trakt 等应用凭据必须从明确配置获得；不提取参考仓库中的真实密钥填入 Windows 工程。

### 5.3 错误、重试与安全

统一业务错误至少区分：输入非法、未配置、认证失效、权限不足、不可达/超时、限流、服务端错误、协议不支持、取消、解码错误、磁盘/文件访问失败。聚合返回“成功来源+失败来源”，禁止 catch 后返回空集合伪装无结果。

GET 等可重放请求可有限重试并遵循 Retry-After；用户取消、401/403、格式错误不自动重试。Trakt 延续源“临时失败至多重试一次”的边界，长等待可见，不无限循环。可配置媒体请求/连接/读超时默认 30/6/10 秒，合法范围 1–300 秒。

HTTP 局域网地址属于已有能力；HTTPS 保持系统证书校验。不要添加全局忽略 TLS 校验。URI 拼接用结构化 API，重定向到其他 origin 时剥离凭据；跨线路仅对用户添加且通过身份验证的地址重新构建授权请求。日志脱敏 Authorization、token 参数、密码及敏感远程路径，不记录正文默认转储。

## 6. 播放架构与平台验证

### 6.1 主引擎与合成

主选 Windows libmpv。M1 优先验证其 D3D11 composition 输出和 `display-swapchain` 与 WinUI `SwapChainPanel` 的互操作，使 WinUI 原生控件可以正确覆盖视频。所选 libmpv 构建是否支持这些接口、DPI/尺寸变化/资源生命周期和 HDR 输出，必须以原型结果确认。[mpv 稳定手册](https://mpv.io/manual/stable/#options-d3d11-output-mode)、[WinUI SwapChainPanel](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.controls.swapchainpanel?view=windows-app-sdk-2.0)

HWND 嵌入只作为可比较的候选方案，必须验证原生窗口层叠、输入/裁剪和全屏行为；不能假设普通 XAML 透明层能覆盖任意子窗口。C# 通过最小互操作边界持有原生句柄、事件循环和释放责任；需要额外桥接时说明理由后再创建。

Windows MediaPlayer 为显式兼容引擎，配合 MediaPlayerElement。收到主引擎不可恢复错误后，先判定该媒体是否有兼容方案，再提示切换及失去的字幕/画质能力；避免引擎之间反复自动切换。同一失败会话不循环重试。[MediaPlayerElement 指南](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/media-playback)

### 6.2 播放会话

```mermaid
sequenceDiagram
    participant UI as 详情/播放器
    participant Flow as 播放协调器
    participant Server as 选定服务器账号
    participant Engine as 播放引擎
    UI->>Flow: AccountId + ItemId + 版本/轨道 + 恢复意图
    Flow->>Server: 获取条目及 PlaybackInfo
    Server-->>Flow: 媒体源/会话/流信息
    Flow->>Flow: 创建不可变会话与实际能力计划
    Flow->>Engine: 加载媒体与恢复位置
    Engine-->>Flow: 起播事件
    Flow->>Server: Playing（固定账号）
    loop 播放进度与暂停状态
        Engine-->>Flow: 当前状态
        Flow->>Server: Progress
    end
    UI->>Flow: 停止/切集/退出
    Flow->>Server: Stopped（去重）
    Flow->>Engine: 释放流/回调/合成资源
```

视频状态：Idle → Resolving → Opening → Playing/Paused/Buffering → Stopping → Ended；任一准备/播放阶段可到 Failed 或 Canceled。引擎回调以会话 ID 丢弃过期事件。重开媒体、切轨导致转码会话变化时先结束旧会话，再开始新会话。

路由切换不能把活动会话偷偷改成另一个账号。读取请求可使用同账号新线路；需重建播放流时保留位置和轨道意图，并重新协商。音乐按源行为在账号/线路切换时停止并清队列；视频是否恢复由明确的播放会话流程负责。

系统媒体控制由单一媒体协调器持有，视频开始暂停音乐，预告片不覆盖正片上报。后台播放指应用进程存活且窗口最小化/离开页面；用户退出时释放媒体资源。Windows SMTC 实现需使用桌面可用的绑定方式，不照搬 UWP Window 获取代码。[系统媒体控制](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/system-media-transport-controls)

### 6.3 硬件和外部能力门槛

| 门槛 | 原型必须给出的证据 | 未通过时的处理 |
| --- | --- | --- |
| G1 MPV/WinUI 合成 | XAML 控件覆盖、缩放、多 DPI、全屏/小窗切换、退出释放；x64/ARM64 依赖可获得性 | 记录失败与替代方案；不能以外部播放器完成核心播放移植 |
| G2 HDR/DV/音频 | 源格式、引擎解码、实际显示/音频输出分别记录；HDR10、DV7/8、TrueHD/DTS-HD/Atmos样本 | 能力矩阵标明部分/不支持；不能写“完全 HDR/DV 支持”；硬件有条件的能力在相同条件下验收 |
| G3 Google Cast | Windows 原生发现/连接/投递/遥控完整链路，合法可分发依赖 | 未通过保留发布阻塞；DLNA/浏览器投屏不等同 CAST-01/02 |
| G4 Discord | Windows SDK 或等价实现、应用配置、授权、存在状态、重连/退出与架构适配 | 不复用 Android AAR；无法拿到依赖则保留阻塞和所需材料 |
| G5 书籍与预告片 | 本地隔离阅读、PDF/漫画缩放、Range、外链/脚本限制；代表性预告片来源 | 不以系统外部打开代替内置；失败的格式/来源逐项留在对照表 |

Google 官方 SDK 文档列出 Android、iOS 和 Web Sender，因此本项目**不能推定存在可直接用于 WinUI 的官方 .NET Sender SDK**；WebView2 也不自动拥有 Chrome Cast 扩展能力。M1 调研可维护的 Windows 实现及分发条件，再据原型锁定方案。[Google Cast 概述](https://developers.google.com/cast/docs/overview)

HDR10+/DV 元数据识别、tone mapping、原生 HDR/DV 输出和编码转换是不同能力。保留源设置目标，不照搬 Android 上针对 MediaCodec 的 HEVC 颜色补丁。无法验证真实输出时记录“未验证”，即使文件已经播放。

## 7. 下载、音乐和阅读

### 7.1 下载

任务状态使用 Queued/Running/Paused/WaitingForNetwork/Completed/Failed/Canceled，不能根据本地化提示文本判断。下载参数在入队时固定；进程重启将遗留 Running 转为待恢复状态，重新验证文件/ETag/权限。保留默认原画、应用存储和并发偏好，源并发范围 1–10、默认 1；调高并发不能改变已入队任务的身份或目标文件。

原始文件续传必须检查 206 和 Content-Range；服务器返回 200 时不追加到旧文件，明确重新下载。ETag/长度变化必须隔离旧文件；转码 URL/会话过期先重新协商，不能承诺所有转码任务可无损续传。写入临时文件，完整校验后原子提交；取消、磁盘满、文件占用均有可见状态。

FolderPicker 负责外部目录选择；应用存储与用户目录权限失效分别处理。关闭窗口前若有运行任务，提供“继续运行下载”或“暂停并退出”的原生交互，保持可找到的运行状态；不默认安装后台服务。已有 Wi-Fi-only 偏好保持字面语义，不能简单改成“非计费网络”而改变以太网行为。

### 7.2 音乐

复用媒体身份和上报协议，以单独音乐队列管理顺序、重复、当前项、循环/随机、睡眠定时和歌词。优先复用通过验证的播放适配器，但保留音频与视频生命周期区别。MiniPlayer 是同一会话的视图，不另建播放器；最大队列 10000 项，增量加载避免一次性构造所有封面。

### 7.3 阅读

EPUB 正文可使用隔离 WebView2，原生 UI 提供目录、字号、主题、进度和返回。禁用脚本/外部导航/外网资源、限制宿主对象，校验消息来源；外链只能经过用户显式操作交给系统浏览器。PDF、漫画和 TXT 使用对应内容渲染，不让 EPUB 文件自行控制应用。[WebView2 安全指南](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/security)

保留源 512 MB 单书、32 MB 单归档资源、16 MB TXT 限制及 UTF-8/BOM UTF-16；还需逐一迁移归档项数/解压总量限制、路径校验与 XML 实体禁用。Range 漫画验证 central directory、偏移与响应范围；不信任扩展名和服务端声明大小。阅读位置只本地保存；缓存取消不能标成完整文件。

## 8. 原生 UX 与开发质量

详细页面/控件规则以 [UI_UX.md](UI_UX.md) 为准。主题资源、焦点、可访问名称、加载/空/失败状态随功能一起交付，不能留到最终美化阶段。

所有新增成员变量、函数及入参/返回值按用户项目规则添加准确中文说明；函数内部按主要阶段解释目的、异步边界、失败与清理原因。不要用说明性注释掩盖过长函数、重复事实源和无效接口。

对照表 ID 应出现在任务和对应验证记录中。采用真实 API/可重复契约夹具，不用固定假内容代替业务完成。调试样本与服务器实际成功严格区分；加载失败显式暴露。

## 9. 交付与后续工作

M1 已建立工具链和媒体原型；根据用户明确要求，当前进入 M2，优先建立 Jellyfin/Emby 客户端工程与账号、浏览、详情、播放业务闭环。复用已验证的播放组件，未完成的硬件/外部服务验证保留，但不阻挡客户端主体。详细次序和退出条件见 [旧 Roadmap](archive/ROADMAP-android.md)。

发布阶段保留源项目及复用材料的署名、许可证和依赖清单，核实原生库可分发包与源码来源。Windows 独立签名证书/发布者身份/更新源需要明确配置；不复制源 Android 签名文件。签名与包校验失败不能发布半成品，正式部署/发布只在用户授权的阶段执行。Windows 隐私说明须反映实际外部数据流：目录查询、可选 Trakt/Discord 播放信息和 Cast 接收端访问，不能直接复制与新增连接能力不一致的旧隐私文案。

应用、硬件和服务器验收按 [VALIDATION.md](VALIDATION.md) 执行。没有真实服务、输出链路或相应设备的条目保持“待验证”；文档完成和原型能运行均不能替代最终 1:1 验收。
