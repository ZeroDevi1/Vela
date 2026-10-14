# Vela for Windows：按 macOS 版对齐的重做计划

编写日期：2026-10-11，同日按用户答复更新决策点（§5.1）并补充 MPV / VLC 对比（§5.4）。基线：`C:\Projects\CursorProjects\Vela-iOS`（macOS / iOS 版，`main`，2026-10-09 第 19 轮）与本仓库 `main`（`b8b4410`，2026-09-13）。

本文回答一个问题：如果放弃「以 Android 版为基线」的现有路线，改为**完整移植 macOS 版功能**并彻底重做 Windows 客户端，应该怎么拆、怎么排、哪些地方必须做平台决策。它取代 `ROADMAP.md` 与 `docs/FEATURE_PARITY.md` 作为后续范围清单；旧文档保留为 Android 基线的历史记录。

---

## 0. 结论先行

- **基线切换**：功能、设置项、操作流程以 macOS 版为准（它自己的原则也是「两端 UI 各按平台规范，只对齐功能、设置与流程」，Windows 同样适用：界面遵循 Fluent / WinUI 3，不照搬 SwiftUI 外观）。
- **重做而非重构**：现有 App 层是 code-behind 分部类堆叠（`MainWindow` 50 个分部文件、`PlayerWindow` 45 个），页面、业务、网络在同一类里；十几个功能各开独立窗口；测试项目已清空。用户已确认现有代码基本属于试验性质，**不符合 macOS 结构的直接删除重写，不保留 `legacy/` 目录**（git 历史即存档）。按 macOS 的分层（Core → Network → Data / Player / DesignSystem → Features）重新搭骨架，现有 `Vela.Domain` / `Vela.Infrastructure` 只作参考，逐文件评估后决定保留或重写。
- **播放内核**：libmpv 作主内核（对应 macOS 的 KSPlayer：直放 MKV、内嵌字幕、取帧），新增 Windows `MediaPlayer`（Windows.Media.Playback）作第二内核（对应 AVPlayer：系统解码、HLS、SMTC、CompactOverlay）。**不引入 libVLC**，依据见 §5.4。内核抽象照搬 macOS 的 `PlaybackEngine` + 可选能力协议。
- **范围外**：macOS 没有而 Windows 已有的音乐、图书阅读、Cast、Discord 不进入本计划，相关代码在 W0 删除。Quick Connect、媒体库显隐、多语言属于低成本的 Windows 增项，保留。
- **工作量**：一名熟悉 .NET / WinUI 的开发者约 **22–28 周**，分 11 个阶段（W0–W10），每阶段有独立验收。

---

## 1. 两边现状

### 1.1 macOS 版（移植来源）

| 项 | 事实 |
|---|---|
| 技术栈 | Swift 6、SwiftUI、本地 SPM 包 `VelaKit`；`Sources` 共 29,545 行；KSPlayer（FFmpeg）为第二内核 |
| 模块 | `VelaCore`（模型、线路路由、搜索排序、内核选择、VR 数学、下载估算，全部纯逻辑有单测）→ `VelaNetwork`（Jellyfin / Emby 客户端、DTO、DeviceProfile、TMDB、Seerr、Trakt、MoviePilot、Bangumi、Wikidata、管理与元数据 API、在线字幕）→ `VelaData`（服务器存储、登录、线路路由器、聚合搜索、隐私门、选流、上报、片段、目录、订阅、下载、网络状态）/ `VelaPlayer`（内核协议、两个内核、控制器、手势模型、WebVTT、拖动预览、VR、正在播放、偏好）/ `VelaDesignSystem`（主题、布局分档、卡片、横向翻页、三级图片缓存）→ `VelaFeatures`（页面与 `AppModel`） |
| 状态 | M0–M9 代码完成；大量条目为「代码完成、待实机验收」（`docs/ROADMAP.md`）。移植时把 macOS 代码当作**规格**，Windows 端独立验收，不继承其「已验证」状态 |
| Mac 专属 | `NavigationSplitView` 侧边栏（品牌、搜索、服务器列表、浏览项带数量）；「前往」菜单 ⌘1–5 / ⌘F / ⌘[ ⌘] / ⌃⌘S；卡片悬停「播放 / 更多」、右键菜单、键盘回车打开 / 空格播放；横向列表悬停翻页箭头；季页面网格；媒体库工具条进窗口工具栏；独立播放器窗口（隐藏标题栏、不恢复）；「播放」菜单全套快捷键；滚轮 / 触控板快进快退；面板为 popover；鼠标静止隐藏指针；置顶小窗（⌥⌘P，贴角吸附）与系统画中画（⇧⌥⌘P，码流字幕）；设置窗口 680×620、9 个图标标签；键鼠专用「手势」设置（长按方向键倍速、数字键倍速、左右键单双击动作） |

### 1.2 Windows 版（现状）

| 项 | 事实 |
|---|---|
| 技术栈 | C# / .NET 10（SDK 10.0.401 锁定）、WinUI 3（Windows App SDK 2.4.0）、libmpv（shinchiro 20260903，D3D11 composition → `SwapChainPanel`）、`Microsoft.Data.Sqlite`、DPAPI；`src` 共 21,633 行 |
| 结构 | `Vela.Domain`（约 50 个模型 / 纯逻辑文件）、`Vela.Infrastructure`（`MediaServerClient` 20 个分部、TMDB / MoviePilot / Seerr / Trakt / Bangumi 客户端、各类 Store、下载队列）、`Vela.Playback`（`MpvSession` 283 行）、`Vela.App`（`MainWindow` + `PlayerWindow` + `CatalogWindow` / `MoviePilotWindow` / `SeerrWindow` / `TraktWindow` / `ServerAdminWindow` / `SubscriptionCalendarWindow` / `SubscriptionUpdatesWindow` / `BangumiCalendarWindow` / `DownloadWindow` / `ReaderWindow` / `OfflinePlayerWindow`） |
| 基线 | Android JellyCine；`FEATURE_PARITY.md` 的 ID 体系（AUTH / LIB / PLAY / …）按 Android 功能编号 |
| 可直接复用 | `Vela.Infrastructure` 的各外部服务客户端与 DPAPI 存储；`MpvSession` 的 composition 初始化、HDR / 色彩输出选项；`PlayerWindow.Vr*.cs` 用 mpv GLSL hook 做的 VR 转平面；`PlayerWindow.SystemMedia.cs` 的 SMTC；`MonitorBrightness*`（DDC/CI）；下载传输 / 断点 / 空间估算核心；`Vela.Domain` 中与 macOS `VelaCore` 语义重合的纯逻辑（线路、分段、轨道、目录身份、订阅日历、Trakt） |
| 不再沿用 | App 层全部页面与窗口组织；Android 式「应用级首页 → 服务器首页」两层结构；按 Android 编号的对照表；已删空的 `tests/`、`tools/` |
| 缺失（相对 macOS） | 统一导航外壳与每标签历史；卡片悬停 / 右键 / 键盘操作体系；首页分类胶囊、Logo 轮播、风格分区；媒体库页四分段与工具栏；搜索排序 / 联想 / 分类 / 随机推荐；沉浸式宽屏详情页（头图、季下拉、16:9 单集卡、50 集分段、章节缩略图、三列媒体信息、剧照、分类胶囊跳转）；人物页；第二内核与内核抽象；按内核的 DeviceProfile 与内核选择规则；拖动预览帧；播放器面板体系（信息 / 音轨 / 字幕 / 剧集 / 章节 / 字幕样式 / 延迟 / 画质）；跳过片头（MediaSegments + Emby 章节 + TheIntroDB / IntroDB）与下一集倒计时卡；错误卡恢复动作；OSD、自定义按钮；置顶小窗；9 页设置及其全部条目；下载选项页 / 整季批量 / 暂停继续 / 离线首页；目录详情「在服务器中」匹配；元数据管理；在线字幕搜索；获奖作品 / 为你推荐 / 已观看；私密服务器解锁；三级图片缓存 |
| Windows 独有 | 音乐（队列、歌词、睡眠定时）、图书阅读器、Cast / Discord 原型、Quick Connect、媒体库显隐、加入歌单 / 合集、显示器硬件亮度、色彩输出 / 色调映射设置、中英双语 |

---

## 2. 目标架构

### 2.1 解决方案布局

```
Vela.slnx
src/
  Vela.Core/            ← VelaCore：模型、LineRouting / LineCooldown、SearchRanking、MediaItemMerger、
                           TrackLabelFormatter、Catalog（CatalogRequest / CatalogIdentity）、Subscription 日期规则、
                           TraktScrobble、PlaybackEngineChoice、PlaybackSegment、PlaybackCapabilities、
                           MediaVersionPreference / MediaSelection、VRLayoutParser / VRProjection、BackdropTone、
                           DownloadEstimate。无 UI、无网络、无 Windows API。
  Vela.Network/         ← VelaNetwork：HttpClient 封装与鉴权头、MediaServerClient（Jellyfin / Emby 分支）、
                           DTO 与映射、DeviceProfile（按内核生成）、ItemQuery、Recommendations、Admin / Metadata API、
                           RemoteSubtitles、CommunitySegments（TheIntroDB / IntroDB）、WikidataAwards、
                           TMDBClient、SeerrClient、TraktClient、MoviePilot / Bangumi 客户端、ServerDiscovery。
  Vela.Data/            ← VelaData：ServerStore（JSON + DPAPI）、ServerLoginService、DeviceIdentity、LineRouter、
                           NetworkStatus、PrivacyGuard、FederatedSearchService、PlaybackResolver、PlaybackReporter、
                           PlaybackSegmentProvider、CatalogService、SubscriptionService、SeerrService、TraktService、
                           DownloadManager。
  Vela.Player/          ← VelaPlayer：IPlaybackEngine + 可选能力接口、MpvEngine、MediaPlayerEngine、PlayerController、
                           PlayerPreferences、PlayerGestureModel（触屏）+ 键鼠输入模型、WebVTT 解析与渲染、
                           ScrubPreviewer、VR（GLSL hook 生成）、NowPlaying（SMTC）、截图。
  Vela.DesignSystem/    ← VelaDesignSystem：主题令牌、VelaLayout 分档、MediaCards（海报 / 横卡 / 单集卡）、
                           HorizontalPaging、ImagePipeline（内存 → 磁盘 → 网络）。
  Vela.App/             ← VelaFeatures + App 入口：AppModel（DI 容器）、主窗口外壳、各标签页、详情、播放器窗口、
                           设置窗口、小窗、菜单与快捷键。页面只做展示与命令，不拼 URL、不持 token。
tests/
  Vela.Core.Tests/      ← 逐一对应 Packages/VelaKit/Tests/VelaCoreTests（9 个文件）
  Vela.Network.Tests/   ← 对应 VelaNetworkTests（6 个文件，用 HttpMessageHandler 桩代替 URLProtocol）
  Vela.Player.Tests/    ← 对应 VelaPlayerTests（HDR 元数据、字幕烧录 / WebVTT、内核选择）
```

现有 `src/Vela.App`、`prototypes/`、`tests/`（空壳）、`tools/` 以及 `Vela.Domain` / `Vela.Infrastructure` 中与音乐、图书、Cast、Discord 相关的文件在 W0 删除。其余文件在 W1 逐个评估：语义与 macOS 一致且有测试覆盖的迁入新模块，否则重写。

依赖方向只允许自上而下：`App → Data / Player / DesignSystem → Network → Core`。`Player` 不依赖 `Network`：服务器信息在 App 层换算为 `PlaybackSource` 后交给内核（与 macOS 相同）。

### 2.2 并发与状态

| macOS | Windows 对应 |
|---|---|
| `@MainActor @Observable` 状态对象（`ServerStore`、`PlayerController`、`AppModel`） | `CommunityToolkit.Mvvm` `ObservableObject`，只在 `DispatcherQueue` 线程改状态；后台任务用 `Task` + `CancellationToken` |
| `Sendable` 值类型网络 client | 不可变 `record` + 无状态 client，可在任意线程使用 |
| `.environment(app)` 下发 | 构造函数注入 `AppModel`，页面不创建单例 |
| `.task(id:)` 按服务器触发刷新 | 页面 `Loaded` / 服务器切换事件触发，绑定 `CancellationTokenSource` 随页面销毁取消 |

### 2.3 播放内核映射

| 角色 | macOS | Windows | 说明 |
|---|---|---|---|
| 直放内核（格式全、内嵌字幕、取帧） | KSPlayer | **libmpv**（现有 `MpvSession` 演进） | D3D11VA 硬解；`gpu-next` 输出 HDR10 / HLG；杜比视界 P5 / P8 由 libplacebo 做色彩映射（不是原生 DV 信号）；E-AC-3 / AC-3 / DTS / TrueHD 可 `audio-spdif` 直通到 HDMI 接收器 |
| 系统内核（系统解码、HLS、系统集成） | AVPlayer | **Windows.Media.Playback.MediaPlayer** + `MediaPlayerElement` | 依赖系统解码器（HEVC / AV1 扩展）；HLS fMP4 服务器转封装；SMTC 原生；CompactOverlay 原生；不支持 MKV、ASS 特效 |
| 默认 | 「自动」始终系统内核（能效），失败时手动换 KSPlayer | 「自动」= **mpv 直放**；服务器要求转码（HLS）时交给系统内核；mpv 出错可「用系统内核重试」 | 与 macOS 相反，因为桌面无能效顾虑而 mpv 的格式覆盖、硬解与 HDR 输出都更稳。设置项仍为「自动 / 系统 / mpv」三选一，键名与 macOS 一致 |
| 内核抽象 | `PlaybackEngine` + 8 个可选能力协议 | `IPlaybackEngine` + 同名接口（`IEmbeddedSubtitleProviding`、`IDecodedFrameProviding`、`IVideoDecodeDiagnosing`、`IHDRMetadataReporting`、`IManifestSubtitleSelecting`、`IVideoGravityAdjustable`、`IMultichannelSpatializationConfigurable`、画中画提供者） | 功能层按「能不能」判断，不按内核类型分支 |
| 内核选择规则 | `PlaybackEngineChoice`（纯函数，单测） | 同名移植，`KSPlayerLimitation` 改为 `MpvLimitation`，条目按 Windows 实测重写（见 §5） | |

### 2.4 字幕策略（有意偏离）

macOS 让两个内核都用「服务器转 WebVTT → 客户端 SwiftUI 渲染」，为的是字幕与内核无关。Windows 上：

- **mpv 内核**：直接用 libass 渲染（SRT / ASS / 内嵌 / 外挂），这是 mpv 相对 KSPlayer 的优势（ASS 特效）；字号 / 底部距离 / 延迟设置映射到 `sub-scale` / `sub-pos` / `sub-delay`。图形字幕（PGS）mpv 自己渲染，不需要服务器烧录。
- **MediaPlayer 内核**：照搬 macOS 的 WebVTT 请求 + 客户端渲染（`Canvas` 叠层），图形字幕请服务器烧录。
- 设置语义两内核一致；「播放信息」面板注明当前字幕渲染方式。GB18030 / Big5 回退解码、在线字幕搜索、字幕面板内调延迟 / 字号 / 位置按 macOS 实现。

---

## 3. 功能对照表（macOS → Windows）

状态列：`复用` 现有 Windows 代码可作起点；`改造` 现有代码需按 macOS 语义改；`新建` Windows 没有。用户已说明现有代码基本为试验性质，`复用` / `改造` 只表示有可参考的实现，W1 逐文件评估后不符合的直接重写，不以保留旧代码为目标。阶段列对应 §4。

**外观以 [WINDOWS_VISUAL_PLAN.md](WINDOWS_VISUAL_PLAN.md) 为准（2026-10-13 修订）。** 本节与 §4 各表的「Windows 实现」列写于视觉计划之前，下列描述已被取代，功能本身不变：

| 本文原描述 | 现行做法（视觉计划章节） |
|---|---|
| 主窗口 `MenuBar` 提供「前往」「播放」菜单（§3.2、W2） | 不设菜单栏；快捷键挂在窗口根元素，服务器相关命令在标题栏的服务器菜单（§3.2） |
| 媒体库页 `CommandBar` 放窗口标题栏右侧（§3.3） | 留在页面头部（§4） |
| 搜索推荐的「红色页码点」、分类与区间「胶囊」（§3.3、§3.4） | `PipsPager`、`SelectorBar`（§1.2） |
| 详情页「白色大播放按钮」与圆形按钮（§3.4） | `AccentButtonStyle` 主按钮 + 图标按钮（§1.2、§4） |
| 卡片「悬停放大」、主题令牌「深色默认」（W3） | 悬停只加描边与操作按钮；主题跟随系统（§1.2） |
| 设置为独立窗口、顶部图标标签（§3.6、W7、D6） | **待确认**：视觉计划 §6 的 Q1 建议改为应用内页面；确认前 D6 仍按原决定记录 |

### 3.1 服务器与账号

| macOS 功能 | Windows 落点 | 现有 | 阶段 |
|---|---|---|---|
| 添加服务器：自动补全 `https/http` 与 Emby `/emby`，识别类型，用户名密码登录 | 主窗口内容区的引导页 + `ContentDialog` | 改造（`MainWindow.QuickConnect.cs` 等） | W2 |
| `SavedServer`（id = 实例｜用户、备注、线路列表、活动线路、私密、自动路由、STRM 原始地址） | `Vela.Core.SavedServer`，JSON 存储不含敏感字段 | 改造（`AccountStore` SQLite → JSON，保留 DPAPI 凭据文件） | W1 |
| token 存 Keychain（仅本机） | DPAPI `CurrentUser` 文件（已有） | 复用 | W1 |
| 多线路：`NWPathMonitor` 识别网络 → 并发探测 `/System/Info/Public` 核对实例 id → 去抖 1.5 s / 回前台 30 s / 失败 10 s 节流 → 失败线路冷却 60 s | `NetworkInformation.NetworkStatusChanged` + 窗口激活事件；`LineRouting.decide` / `LineCooldown` 纯逻辑移植并补单测 | 改造（`AccountRouteService`、`MainWindow.RouteMonitoring.cs`） | W2 |
| 线路管理：状态与延迟、手动切换、检测、新增（核对同一台）、重命名、删除（至少一条） | 服务器编辑页 | 改造 | W2 |
| 切换提示条（3 s 自动收起） | 主窗口顶部 `InfoBar` 式浮层 | 新建 | W2 |
| 私密服务器：启动后需系统认证解锁，仅内存；多任务切换时遮挡；不参与聚合 | `UserConsentVerifier`（Windows Hello 生物识别或 Hello PIN）；本机未配置 Hello 时回退 `CredUIPromptForWindowsCredentials` 验证当前 Windows 账户密码；两者都不可用（如本地账户无密码）时提示无法启用私密服务器；窗口失活时遮挡内容区 | 新建（现有只有「私密不聚合」） | W2 |
| Quick Connect（Windows 独有） | 保留在添加服务器对话框 | 复用 | W2 |
| 服务器管理（管理员）：系统信息、活动会话、计划任务、扫描全部媒体库、活动日志 | 设置 → 通用 → 服务器编辑 → 服务器管理页 | 改造（`ServerAdminWindow` 并入） | W8 |

### 3.2 导航外壳

| macOS 功能 | Windows 落点 | 现有 | 阶段 |
|---|---|---|---|
| 侧边栏：品牌、搜索、服务器列表（头像、当前高亮、点按切换、私密锁）、浏览（首页 / 我的媒体 / 收藏 / 发现 / 订阅，右侧数量）；不放设置 | `NavigationView`（PaneDisplayMode Left，可收起），自定义 `MenuItems` 模板；数量用 `InfoBadge` 数字样式 | 新建 | W2 |
| 访问过的标签保留视图树、各自导航栈 | 每标签一个 `Frame`，`ZStack` 式切换可见性 | 新建 | W2 |
| 「前往」菜单：⌘1–5、⌘F、⌘[ / ⌘]、⌃⌘S | `KeyboardAccelerator`：Ctrl+1–5、Ctrl+F、Alt+Left / Alt+Right（含鼠标侧键）、Ctrl+Shift+S；主窗口 `MenuBar` 提供「前往」「播放」菜单 | 新建 | W2 |
| 每标签 `NavigationHistory`（前进栈快照，其他途径改路径时清空） | `Frame` 自带 BackStack / ForwardStack，封装为同名类 | 新建 | W2 |
| 私密服务器未解锁时不建页面（`PrivacyGate`） | 标签页根部的门控容器 | 新建 | W2 |
| 无服务器时引导页 | 同 | 改造 | W2 |
| 无网络时只剩首页（已下载内容）与设置 | `NetworkStatus` 驱动侧栏项显隐 | 新建 | W9 |

### 3.3 首页 / 我的媒体 / 收藏 / 搜索

| macOS 功能 | Windows 落点 | 现有 | 阶段 |
|---|---|---|---|
| 首页顶部：分类分段控件（首页 / 电影 / 剧集）、线路菜单、服务器菜单（Mac 放工具栏） | 页面顶部 `CommandBar` + `SelectorBar` | 新建 | W3 |
| 卡片式轮播：80% 宽露出相邻卡、Logo + ★评分 年份 类型 分级、8 s 自动翻页、条目三份首尾循环、拖动时停 | `FlipView` 不满足露边；用 `ScrollView` + snap points 自绘 | 改造（`FeaturedPanel` 重写） | W3 |
| 宽屏「背景图」样式改沉浸式大头图 | 同一控件按 `heroStyle` 切换 | 新建 | W3 |
| 轮播本地预告片自动播放（默认关） | 轮播卡内嵌 `MediaPlayerElement` 静音播放 | 新建 | W3 |
| 媒体库横卡 → 继续观看（剩余 N 分钟、红色进度）→ 接下来 → 各库「最近添加 →」（剧集按最近新增单集排序） | 横向 `ItemsRepeater` + `HorizontalPaging`（悬停两侧箭头） | 改造 | W3 |
| 电影 / 剧集分类：按风格分区（条目最多的 10 个，「→」进入） | 同 | 新建 | W3 |
| 首页缓存（返回不重复请求） | `HomeModel` 按服务器缓存，切服务器或手动刷新失效 | 复用（`MainWindow.HomeCache.cs` 思路） | W3 |
| 我的媒体：库大卡网格 + 顶部「为你推荐」「已观看」「获奖作品」 | `ItemsRepeater` 网格 | 新建 | W3 |
| 媒体库页：副标题「已加载 / 总数」；分段 全部 / 推荐 / 类型 / 文件夹；工具栏：条目数、随机播放、海报 / 横版、观看状态筛选、排序（再选同项切方向，按库记住） | `SelectorBar` + `CommandBar`（放窗口标题栏右侧，对应 Mac 工具栏） | 改造 | W3 |
| 「推荐」分段：本库继续观看、接下来、最近添加、评分最高、随机发现 | 同 | 新建 | W3 |
| 收藏：电影 / 剧集 / 单集分区，「→」进入分页网格 | 同 | 改造 | W3 |
| 聚合搜索：所有非私密服务器 + TMDB + 豆瓣（经 MoviePilot），限并发 4，单源失败局部提示 | `FederatedSearchService`（`SemaphoreSlim`） | 复用（`MultiSourceSearchService`） | W3 |
| 搜索结果按电影 / 剧集 / 单集分类、类型筛选、`SearchRanking` 相关度排序、输入联想 | `AutoSuggestBox` + 分类横滑 | 新建 | W3 |
| 未输入时沉浸式随机推荐（大海报横向翻页、模糊背景、Logo、红色页码点；私密服务器不显示） | 同 | 新建 | W3 |
| 卡片右键菜单：播放、从头播放、标记已看 / 未看、收藏、刷新元数据 | `MenuFlyout`，Shift+F10 / 菜单键 | 新建 | W3 |
| 卡片悬停显示「播放 / 更多」，键盘焦点回车打开、空格播放 | 卡片控件 `PointerEntered` + `KeyboardAccelerator` | 新建 | W3 |
| 卡片角标：未看数（>99 显示 99+）、已看勾、评分（受「海报偏好」设置控制） | 卡片模板 | 改造 | W3 |
| 多版本合并：服务器 `MediaSourceCount` + 本地按 TMDB / IMDb id 合并电影（`MediaItemMerger`） | Core 纯逻辑 + 单测 | 新建 | W3 |
| 图片：三级缓存、并发合并、磁盘上限可选 256 MB–2 GB、按最近访问淘汰、4xx 10 分钟不重试、设置页显示占用并清除 | `ImagePipeline`（`%LOCALAPPDATA%/Vela/cache/images`） | 新建 | W3 |

### 3.4 详情页与人物页

| macOS 功能 | Windows 落点 | 现有 | 阶段 |
|---|---|---|---|
| 布局分档 compact / regular / expanded（<700 / 700–1100 / >1100）决定边距、卡宽、头图比例 | `VelaLayout` 按内容区宽度分档，`VisualStateManager` | 新建 | W3 |
| 宽屏头图：剧照铺满首屏（72% / 86% 高）并向下渐隐；左下 Logo、「日期 · 类型 · 时长 · 连载状态」、两行简介；右侧白色大播放按钮（续播按进度填充、副标题「第 N 季 · N 集 位置」）+ 下载 / 已看 / 收藏 / 更多圆形按钮 + 评分 | 详情页 `Grid` 叠层；背景取海报平均色推出的低饱和渐变（`BackdropTone`） | 新建（现有详情页整体替换） | W4 |
| 剧集：季标题即下拉菜单；当前季单集 16:9 大卡横滑（Mac 改网格一次列出）；下一集描边；>30 集按区间分段胶囊；「→|」跳到最新已播出 | 季 `DropDownButton`；单集 `ItemsRepeater` 网格；区间 `SelectorBar` | 改造（保留千集定位逻辑） | W4 |
| 季页面按 50 集分段，默认定位第一个未看区间 | 同 | 改造 | W4 |
| 播放资源：版本按清晰度分组胶囊 + 资源卡（动态范围、大小、码率、来源服务器、选中勾）+「线路」菜单 + 音轨 / 字幕菜单（中文语言名主标题、原始标题 / 采样率 / 码率副标题） | 同；`TrackLabelFormatter` 移植并单测 | 新建 | W4 |
| 章节卡（缩略图叠章节名 / 时间 / 播放图标），点按从该章节起播 | 同，`PlaybackRequest.Options.startPosition` | 新建 | W4 |
| 演职人员圆形头像（导演 / 编剧在前，无头像显示姓氏首字），点按进人物页 | 同 | 改造 | W4 |
| 人物页：头像、生卒与年龄、出生地、简介；本服务器作品网格（按上映倒序，电影 / 剧集筛选） | 新页面 | 新建 | W4 |
| 媒体信息三列（视频 / 音频 / 字幕）可折叠 + 文件路径 / 容器 / 大小 / 入库时间；动态范围推断兼容 Emby（`ExtendedVideoType` / `VideoRange` / `ColorTransfer`）；传递函数一行 | `Expander` | 改造 | W4 |
| 剧照横滑（多张背景图）、类似作品、外部链接（豆瓣 / IMDb / TMDB / TheTVDB / Bangumi） | 同 | 改造 | W4 |
| 预告片 / 花絮：本地预告片与 SpecialFeatures 直接播放；远程预告片显示 YouTube 封面并交系统打开；Jellyfin 10.9+ 旧路径 404 回退 | 同 | 新建 | W4 |
| 类型 / 制片公司胶囊可点按进入同类条目网格（`GenreItems` / `Studios` 带 id） | 同 | 新建 | W4 |
| CD1 / CD2 多段文件显示附加片段并可衔接播放 | 同 | 复用 | W4 |
| 「更多」菜单：管理元数据（管理员）、刷新元数据 | `MenuFlyout` | 新建 | W8 |
| 元数据管理：编辑基本信息（只替换编辑字段回写）、刷新、识别（远程搜索并应用）、图片（查看 / 删除 / 远程替换）、字幕（删除外挂、在线搜索下载） | 独立页面 | 新建 | W8 |
| 详情页分区显隐受「媒体库配置」控制 | 同 | 新建 | W7 |

### 3.5 播放器

| macOS 功能 | Windows 落点 | 现有 | 阶段 |
|---|---|---|---|
| 独立播放器窗口：隐藏标题栏、最小尺寸、可与浏览窗口并排、不恢复上次窗口 | `Window` + `AppWindow` `OverlappedPresenter`，`ExtendsContentIntoTitleBar` | 改造（`PlayerWindow`） | W5 |
| 选流：PlaybackInfo 携带按内核与实测能力生成的 DeviceProfile；能直放就直放；MKV 等由服务器转封装 HLS fMP4 视频复制；蓝光 / DVD 原盘强制服务器转封装；STRM 原始地址直连 | `DeviceProfile.mpv` / `.mediaPlayer`；`PlaybackCapabilities` 由 `PlaybackCapabilityProbe` 实测（见 §5） | 改造（`MediaServerClient.Playback.cs`） | W5 |
| 内核选择规则：请求内核 → 字幕需要播放器读取时改直放内核 → 服务器转码则系统内核；`MpvLimitation` 提示 | `PlaybackEngineChoice` 移植 + 单测 | 新建 | W5 |
| 起播 `play()` 而非立即播；预缓冲时长设置（自动 / 15 / 30 / 60 / 120 s） | mpv `cache-secs` / `demuxer-max-bytes`；MediaPlayer `BufferingProgress` | 改造 | W5 |
| 上报：Start / 每 10 s Progress / 暂停继续 / Stopped 串行发送；结束立即 Stopped；转码结束清理服务器进程；失败只记日志 | `PlaybackReporter` | 改造 | W5 |
| 控制层布局：顶部 标题｜关闭、画面比例｜画中画、章节、截图、倍速；次级行 播放信息｜音轨、字幕、更多；传输行 锁定｜上一集、播放、下一集｜剧集面板；自绘三段进度条（未播 / 已缓冲 / 已播）右侧总时长 | 自绘控制层（图标压在渐变遮罩上，按钮 28–32 DIP）；进度条自绘 | 改造（`PlayerWindow.xaml` 重写） | W5 |
| 自定义按钮显隐、OSD（系统时间、帧率、网速、倍速、播放时间、CPU、电量；文字背景 / 大小 / 紧贴两侧） | 控制层读 `PlayerPreferences.buttons` / `.osd` | 新建 | W5 |
| 面板为 popover：播放信息（直放 / 转封装 / 转码、原因、编码、码率、文件、网速、已缓冲、HDR 元数据、字幕渲染方式）、音轨（静音项、中文语言名）、字幕（关闭、内嵌 / 外挂、在线搜索、延迟 / 字号 / 位置）、剧集（当前季，可跨季）、章节、串流画质（原画 / 4K / 1080P / 720P / 480P）、更多（截图、旋转 90°、画面比例、VR 转平面、切换内核、管理元数据） | `Flyout` 锚在按钮，打开时控制层保持 | 改造 | W5 |
| 拖动进度：顶部居中时间、迷你进度条与偏移、预览帧跟随滑块；本地取帧（直放）或低码率第二路流（HLS，独立 PlaySessionId，切集关闭时结束转码） | `ScrubPreviewer`：与 macOS 相同，直放用第二个 mpv 实例 `--vo=null` 按需 seek + `screenshot-raw`，HLS 走服务器低码率第二路流；两者都不可用（如外部地址不允许二次打开）且服务器有 trickplay 图时才回退 trickplay（用户确认服务端几乎没有 trickplay，只作兜底） | 改造（FB-02） | W5 |
| 音轨切换：直放本地切换；转码按音轨重新选流从当前位置继续 | `IPlaybackEngine.SelectAudioTrack` 返回 false 时重新请求 | 改造 | W5 |
| 字幕：见 §2.4；字幕紧贴画面下边缘（按 `videoSize` 计算） | 同 | 改造 | W5 |
| 跳过片头 / 回顾：Jellyfin MediaSegments、Emby 章节标记、TheIntroDB（TMDB 剧集 id）/ IntroDB（IMDb id）补充；自动跳过 + 「即将跳过」提示 | `PlaybackSegmentProvider` | 改造（`PlayerWindow.Markers.cs`） | W5 |
| 下一集：片尾标记或结束前 30 s 弹卡，10 s 倒计时（暂停冻结）；预加载下一集按进度百分比 | 同 | 改造 | W5 |
| 错误卡：原因 + 从当前位置重试 / 用另一内核重试 / 服务器转码为 4K（`Width ≤ 3840`）；转码流起播失败自动重请求一次；「有声无画」诊断 | 同 | 改造（`PlayerWindow.Recovery.cs`） | W5 |
| 截图（格式 HEIC → Windows 用 PNG / JPEG，质量，自动保存到图片库）、画面旋转 90°、适应 / 填充 / 拉伸、静音、倍速 0.25–4× 步进 0.25 | mpv `screenshot-raw` / `video-rotate` / `video-aspect-override`；MediaPlayer 用 `MediaPlayerElement.Stretch` 与 `RenderTargetBitmap` | 复用 | W5 |
| 键盘（「播放」菜单）：空格、← / →（短按快退快进，长按 350 ms 起临时倍速）、⌘← / ⌘→ 上下集、] / [ / \ 倍速、M 静音、⌥⌘P 小窗、⇧⌥⌘P 系统画中画、⇧⌘S 截图、F 全屏、Esc 退全屏或关闭；数字键倍速（可选） | 见 §6 快捷键表；`KeyboardAccelerator` + 窗口级 `KeyDown` 处理长按 | 改造（`PlayerWindow.HoldSpeed.cs` / `Keyboard`） | W5 |
| 鼠标：左 / 右键单击 / 双击动作可配置（播放暂停 / 全屏 / 显隐控制栏 / 无）；移动显示控制层、静止自动隐藏并隐藏指针；滚轮每格、触控板横扫每 60 pt 快进快退一次（惯性阶段忽略） | `PointerWheelChanged`（`IsHorizontalMouseWheel`）+ `ScrollSeekAccumulator` 移植 | 新建 | W5 |
| 触屏手势（可选）：单击显隐、两侧双击快退快进 / 中间双击暂停、横滑进度、左亮度右音量、长按倍速、捏合切换比例、锁定 | `PlayerGestureModel` 移植（纯逻辑 + 单测），`ManipulationDelta` | 复用（SET-05 已有部分） | W5 |
| 锁屏 / 控制中心正在播放与远程控制 | SMTC（`SystemMediaTransportControls`） | 复用 | W5 |
| 防休眠 | `DisplayRequest` | 复用（`PlaybackDisplayRequest`） | W5 |
| 记住音轨 / 字幕（跨集）、首选语言、首选版本（默认 / 最佳分辨率 / 最佳码率 / 最佳动态范围 / 4K / 1080P / 720P） | `MediaSelection` 移植 + 单测 | 改造（`TrackPreferencesStore`） | W5 |
| 置顶小窗（Mac「画中画」）：原窗口原地变为置顶、无标题栏、锁定宽高比、贴角吸附、悬停控件、双击还原、本次运行记住尺寸位置 | `OverlappedPresenter.IsAlwaysOnTop` + `SetBorderAndTitleBar(false,false)` + `AppWindow.Changed` 吸附；宽高比在 `Resize` 时修正 | 新建 | W6 |
| 系统画中画（码流字幕）：仅系统内核；HLS 地址加 `EnableSubtitlesInManifest=true` 选中字幕轨 | `CompactOverlayPresenter`；MediaPlayer 字幕轨 `TimedMetadataTracks` | 新建 | W6 |
| VR 转平面：识别（`VRLayoutParser`）、反投影（`VRProjection`，两内核共用）、拖动视角 / 滚轮 FOV、预览帧 CPU 反投影、6 s 无画面诊断 | mpv：GLSL hook（现有）；MediaPlayer：`Win2D` 像素着色器或不支持并提示换 mpv | 复用 + 改造 | W6 |
| HDR：HDR10 / HLG 输出、HDR10 静态元数据显示、杜比视界 P5 / P8、全景声直通；能力页显示 | mpv `gpu-next` + `target-colorspace-hint`；`DisplayInformation.GetAdvancedColorInfo`；`audio-spdif=ac3,eac3,dts,dts-hd,truehd` 可选 | 改造（`PlayerWindow.VideoOutput` / `AudioOutput`） | W6 |
| 「串流画质」面板按码率上限请求服务器转码 | 同 | 复用（`PlayerWindow.Quality.cs`） | W5 |

### 3.6 设置（macOS 9 个标签）

Windows 做成独立设置窗口（Ctrl+,，默认 720×640，顶部图标标签），每页条目与 macOS 逐项一致，键名沿用 macOS（`player.*` / `library.*`），便于以后两端文档共用。

| 标签 | 条目（全部来自 macOS `PlayerPreferences` / `LibraryPreferences` / `SettingsView`） | 阶段 |
|---|---|---|
| 通用 | 服务器列表（进入编辑：备注、私密、STRM 原始地址、自动切换线路、线路管理、服务器管理）；本机能力（播放内核、HDR10、杜比视界、AV1 硬解、HEVC、最大声道）；存储（下载数、图片缓存占用与上限、清除）；隐私（私密服务器说明）；关于；界面语言（Windows 增项） | W7 |
| 媒体库 | 显示我的媒体、显示轮播、轮播高度、轮播自动播放预告片、隐藏已观看；继续观看 / 接下来 / 使用集图片 / 显示播放按钮；列表显示合集、混合内容优先视图、视频首选版本；轮播图展示（海报 / 背景）、详情页展示；海报名称对齐、显示评分 / 已看标记 / 剩余数量；详情页显示演职人员 / 选集指示器 / 媒体信息 / 豆瓣链接 / 类似作品 | W7 |
| 播放 | 播放内核；从上次进度播放；精准定位；快退 / 快进秒数；进度条预览（小窗 / 全屏 / 关闭）；预缓冲时长；预加载下一集；自动跳过片头；自动播放下一集。（切后台继续音频 / 回前台自动播放 / 暂停后锁屏 / 后台自动画中画为 iOS 专属，Windows 不显示，文档注明） | W7 |
| 界面 | 播放器独立亮度（画面增益，非显示器）；进度条时间模式；自动隐藏秒数；即将跳过提示；OSD 各项；自定义按钮各项（屏幕方向组为 iOS 专属，不显示） | W7 |
| 手势（键鼠） | 长按左 / 右方向键倍速；数字键切换倍速；左 / 右键单击 / 双击动作；触屏手势分组（总开关、横滑进度、亮度 / 音量滑动、中间滑动切集、长按倍速、双击动作、捏合缩放） | W7 |
| 视频 | 首选解码模式（硬解 / 软解）、软解线程；截图格式（PNG / JPEG）、质量、自动保存到图片库；mpv 专属：色调映射、色彩输出范围、HDR 输出模式（Windows 保留项，只在 mpv 内核显示） | W7 |
| 音频 | 记住所选音轨、音频首选语言；杜比全景声（E-AC-3 直通）、原生音频（多声道不混音）；Windows 保留：音频输出设备、独占 / 直通 | W7 |
| 字幕 | 记住所选字幕、字幕首选语言、字号、底部距离；在线字幕搜索记录（最近 5 个语言） | W7 |
| 连接 | TMDB（v3 key 或 v4 token，DPAPI）；MoviePilot（地址 + 账号密码 + 两步验证，允许取消订阅开关）；Seerr（每服务器单独连接）；Trakt（Client ID / Secret、设备码授权、播放时同步观看记录） | W8 |

### 3.7 下载与离线

| macOS 功能 | Windows 落点 | 现有 | 阶段 |
|---|---|---|---|
| 下载选项页：画质（原画 / 1080p 8 Mbps / 720p 4 Mbps / 480p 1.5 Mbps）、音轨（转码时）、预计大小与可用空间（超出不能开始） | `ContentDialog` | 改造（`DownloadWindow`、`DownloadSpace`） | W9 |
| 原画可直放 → 下载原文件；否则下载服务器转码 HLS，完成后结束转码会话 | 原文件：现有 `DownloadFileTransfer`（Range / ETag）；HLS：新建分片下载器，本地写 `.m3u8` + 分片，mpv 播放 | 改造 | W9 |
| 整季 / 全剧批量（选集、按语言选音轨、逐集解析入队）；暂停 / 继续（单条与全部）；失败原因与重试 | `DownloadManager` + 队列 | 改造（`DownloadQueue`） | W9 |
| 下载列表：进度、失败原因、离线播放（MKV 交 mpv）、删除；离线不上报 | 标签「下载」页（服务器菜单入口） | 改造 | W9 |
| 应用终止后任务续跑 / 无任务的「下载中」标记失败可重试 | 启动时核对 | 改造 | W9 |
| 无网络时首页回退到已下载内容 | `NetworkStatus` | 新建 | W9 |
| 系统通知 | `AppNotificationManager` | 复用 | W9 |

### 3.8 发现 / 订阅 / Seerr / Trakt

| macOS 功能 | Windows 落点 | 现有 | 阶段 |
|---|---|---|---|
| 发现页：推荐 / 电影 / 剧集 / 动画四类、16 个分区（`CatalogRequest` 纯逻辑）；查看全部分页筛选；区块显隐与顺序 | 侧栏「发现」标签（不再独立窗口） | 改造（`CatalogWindow.*` 并入） | W8 |
| 跨服务器继续观看（已解锁非私密服务器合并，注明服务器） | 发现页推荐分区 | 复用 | W8 |
| 目录详情：TMDB 资料 + 「在服务器中」（`AnyProviderIdEquals` 查询后按类型与 id 逐条核对 `CatalogIdentity`）；活动服务器优先；未入库明确提示；失败服务器单独列出 | 同 | 改造 | W8 |
| 聚合搜索接入 TMDB 与豆瓣（经 MoviePilot，只按返回的 TMDB / IMDb id 换算） | 同 | 复用 | W3 |
| Bangumi 公开放送日历（未连接 MoviePilot 的默认视图） | 「订阅」标签 | 复用 | W8 |
| MoviePilot：连接（自动去掉 `/api/v1`、两步验证、读取一次订阅确认）；我的订阅（每次拉取，类型 / 季 / 状态 / 缺集，取消需确认）；订阅日历（过去 7 天至未来 30 天，并发 3，失败回退 Bangumi）；目录详情订阅（电影一键，剧集按季；唯一匹配才删除） | 「订阅」标签 + 目录详情 | 改造（`MoviePilotWindow`、`SubscriptionCalendarWindow` 并入） | W8 |
| Seerr：每台媒体服务器单独连接（媒体账号或 Seerr 邮箱）；设置入口；我的请求；目录详情显示状态并请求（选季） | 设置 → 连接 + 目录详情 | 改造（`SeerrWindow` 并入） | W8 |
| Trakt：Client ID / Secret → 设备码 → start / pause / stop scrobble；只同步带 TMDB / IMDb / TVDB id 的电影与单集（`TraktScrobble` 纯逻辑）；令牌自动刷新 | 设置 → 连接 | 复用（`TraktConnectionService`） | W8 |
| 获奖作品（Wikidata SPARQL 11 个奖项，TMDB 补海报） | 我的媒体 | 复用（Android 版已有同源） | W3 |

### 3.9 Windows 独有功能的处置

| 功能 | 处置 | 理由 |
|---|---|---|
| Quick Connect、媒体库显隐、中英双语、显示器硬件亮度、mpv 色彩 / 色调映射设置、音频输出设备 | **保留**，作为对应页面 / 设置页的增项，文档标「Windows 增项」 | 实现成本低，依附于已对齐的流程 |
| 加入歌单 / 合集 | **保留**在右键菜单与详情「更多」 | 纯服务端写操作，已完成且不影响结构 |
| 音乐（队列、歌词、睡眠定时）、图书阅读器、Cast、Discord | **W0 删除**；本计划不移植 | macOS 版没有；留在主干会把播放器与详情页拖回 Android 结构。用户已确认现有代码可直接删除重做；git 历史保留，将来若要恢复以 macOS 版为准另行规划 |

---

## 4. 分阶段计划

每阶段收尾：单元测试通过、x64 Debug / Release 构建通过、真实 Jellyfin 与 Emby 各一台联调、关键页面截图、更新本文与 `docs/ROADMAP.md`、单独提交（提交需用户授权）。工作量按一名熟悉 .NET / WinUI 的开发者估算。

### W0 决策与基线整理（0.5 周）

- §5.1 决策点已于 2026-10-11 确认，W0 只需复核 D1 的内核默认值（见 §5.4 结论）。
- 删除 `src/Vela.App`、`prototypes/`、`tests/`（空壳）、`tools/`，以及 `Vela.Domain` / `Vela.Infrastructure` / `Vela.Playback` 中音乐、图书、Cast、Discord 相关文件；`Vela.slnx` 只保留新工程。删除在单独提交中完成，便于回溯。
- 本文替代 `ROADMAP.md`；`docs/FEATURE_PARITY.md` 改名为 `docs/archive/FEATURE_PARITY-android.md`；`README.md` 改写「当前状态」。
- 退出条件：新解决方案可构建空 App；文档入口更新。

### W1 工程骨架、Core 与 Network（2 周）

- 建 `Vela.Core` / `Vela.Network` / `Vela.Data` / `Vela.Player` / `Vela.DesignSystem` / `Vela.App` 与三个测试项目；引入 `CommunityToolkit.Mvvm`、`Microsoft.Extensions.Hosting`（DI / 日志）；中央包管理与 lock file 沿用。
- Core：按 macOS `VelaCore` 文件逐个移植；`Vela.Domain` 中语义重合的类（`ServerLine`、`PlaybackMarkers`、`PlaybackTracks`、`CatalogIdentity`、`SubscriptionCalendar`、`TraktActivity`、`VrProjection` 等）只在通过移植后的测试时保留，否则重写。**先移植 macOS 的 9 个 Core 测试文件再移植实现**，用测试锁定语义。
- Network：以 macOS `MediaServerClient` / `ItemDetails` / `ItemQuery` / `Recommendations` / `AdminAPI` / `MetadataAPI` / `RemoteSubtitles` 的公开方法为清单重写客户端，现有 `MediaServerClient.*.cs` 只作请求参数与 Emby 差异的参考；DTO 映射对照 `BaseItemDTO+Mapping.swift`；`DeviceProfile` 按内核生成（本阶段先写结构，能力值 W5 实测后填）；TMDB / Seerr / Trakt / MoviePilot / Bangumi / Wikidata / CommunitySegments 客户端逐个评估，接口与 macOS 一致的迁入；`HttpMessageHandler` 桩测试对应 `VelaNetworkTests`。
- Data：`ServerStore`（JSON + DPAPI）、`ServerLoginService`、`DeviceIdentity`、`KeychainStore` → `ProtectedDataStore`；从 SQLite `accounts.db` 一次性迁移并保留旧文件。
- 退出条件：`dotnet test` 全绿；用命令行小工具能登录真实服务器并拉取首页数据（不含 UI）。

### W2 导航外壳、服务器与线路（2 周）

- 主窗口：`TitleBar` + `NavigationView` 侧边栏（§3.2）+ 每标签 `Frame`；`NavigationHistory`；`MenuBar`「前往」「播放」；Ctrl+1–5 / Ctrl+F / Alt+← → / Ctrl+Shift+S；`VelaLayout` 分档随内容区宽度更新。
- 引导页、添加服务器（含 Quick Connect）、服务器编辑（备注 / 私密 / STRM / 自动路由）、线路管理、`LineRouter`（网络变化、窗口激活、请求失败三种触发 + 冷却）、切换提示条。
- `PrivacyGuard` + `PrivacyGate`：Windows Hello 解锁，失活遮挡；私密服务器不参与聚合（`FederatedSearchService` 过滤）。
- 侧栏数量（继续观看 / 媒体库 / 收藏）按服务器与标签刷新；私密未解锁时不显示。
- 退出条件：真实 Jellyfin + Emby 登录、切换、线路故障切换、私密解锁流程可演示；键盘可完成全部导航。

### W3 设计系统与浏览页面（3 周）

- DesignSystem：主题令牌（强调色跟随系统，深色默认）、`MediaCards`（海报 / 横卡 / 单集卡 / 库卡；角标；悬停放大与「播放 / 更多」；右键菜单；焦点回车 / 空格）、`HorizontalPaging`（悬停箭头、按可见张数翻页）、`ImagePipeline`。
- 首页、我的媒体、媒体库页（四分段 + 工具栏）、收藏、搜索（聚合、排序、联想、分类、随机推荐）、为你推荐 / 已观看 / 获奖作品、风格分区、多版本合并、首页缓存。
- 退出条件：五个浏览页面在 800–1920 DIP 宽度下截图核对；大库（>5000 条）分页滚动流畅；聚合搜索单源失败局部提示。

### W4 详情页与人物页（2 周）

- 按 §3.4 全部条目实现宽屏沉浸式详情页（compact 档沿用竖排版式，窄窗口可用）；季 / 单集 / 分段；播放资源卡与预选；章节；演职人员；媒体信息；剧照；预告片 / 花絮；分类胶囊路由；多段文件；人物页。
- 退出条件：电影、剧集、季、单集、人物五种详情在真实数据上截图核对；预选的版本 / 音轨 / 字幕随后在 W5 播放请求中生效。

### W5 播放器核心（4 周）

- `IPlaybackEngine` 与能力接口；`MpvEngine`（在 `MpvSession` 上实现：进度 / 缓冲 / 网速 4 Hz 轮询、音轨、内嵌字幕、取帧、解码诊断、HDR 元数据属性）；`MediaPlayerEngine`（`MediaPlayer` + `MediaPlayerElement`、HLS、`TimedMetadataTracks`）；`PlayerController`；`PlaybackResolver`（DeviceProfile、`PlaybackEngineChoice`、STRM、原盘强制转封装、串流画质）；`PlaybackReporter`；`PlaybackSegmentProvider`。
- `PlaybackCapabilityProbe`：用 `MediaCapabilities` / `CodecQuery` 查询 HEVC / AV1 / HDR 解码能力，`DisplayInformation.AdvancedColorInfo` 查 HDR 输出，WASAPI 查声道数与直通支持；结果写入设置「本机能力」。
- 播放器窗口与控制层（§3.5 全部行，小窗 / VR / HDR 除外）；面板 popover；拖动预览；字幕（两内核两套）；跳过片头；下一集倒计时；错误卡；OSD；自定义按钮；键鼠与触屏输入；SMTC；防休眠；记忆与首选规则。
- 退出条件：§5.2 的功能矩阵对两个内核各走一遍（直放 MP4 / MKV、转封装 HLS、转码、带内嵌字幕、带外挂字幕、PGS、多音轨、剧集切集）；服务器端进度与已看正确；连续 20 次开关播放器无泄漏。

### W6 小窗、系统画中画、VR、HDR 与直通（2 周）

- 置顶小窗（Ctrl+Alt+P）；`CompactOverlay` 系统画中画（Ctrl+Alt+Shift+P，仅系统内核，码流字幕）；VR 转平面（mpv GLSL hook 复用，`VRProjection` 单测保证与 CPU 预览一致；MediaPlayer 内核提示换 mpv）；HDR10 / HLG 输出与元数据显示、DV P5 / P8 映射、E-AC-3 / TrueHD / DTS 直通开关；能力矩阵写入 §5。
- 退出条件：在 HDR 显示器与 SDR 显示器各验证一次；小窗在多显示器与 DPI 切换下吸附正确；VR180 SBS 样本转平面正确。

### W7 设置窗口（1.5 周）

- 独立设置窗口，9 个标签，§3.6 全部条目；`PlayerPreferences` / `LibraryPreferences` 持久化为 JSON（键名同 macOS）；从现有 `ui-preferences.json` / `PlaybackPreferencesStore` / `TrackPreferencesStore` 迁移。
- 退出条件：每个条目在播放器或页面中有可观察效果（抽查 100%）；重启保持。

### W8 发现、订阅、Seerr、Trakt、管理、元数据（3 周）

- 把 `CatalogWindow` / `MoviePilotWindow` / `SeerrWindow` / `TraktWindow` / `ServerAdminWindow` / 两个订阅窗口 / `BangumiCalendarWindow` 的业务迁入新模块，并入主窗口的「发现」「订阅」标签与设置「连接」；目录详情「在服务器中」匹配按 `CatalogIdentity` 重写；服务器管理与活动日志；元数据管理页；在线字幕搜索接入字幕面板。
- 退出条件：TMDB 凭据配置后 16 个分区可用；真实 MoviePilot 订阅读写回读；Seerr 请求回读；Trakt 设备码授权与 scrobble；管理员操作需确认。

### W9 下载与离线（2 周）

- §3.7 全部条目；HLS 分片下载器；离线播放走同一播放器窗口（不再单独 `OfflinePlayerWindow`）；无网络回退。
- 退出条件：原文件与 HLS 两种下载各完成一次并离线播放；暂停 / 继续 / 重启恢复；磁盘不足中断可恢复。

### W10 收尾与发行（1.5 周）

- 中英 RESW 覆盖全部新页面；浅色 / 深色 / 高对比；100 / 150 / 200% DPI；Narrator 抽查；键盘全流程走查；`dotnet publish` x64 Release 自包含包；许可材料（GPLv3、mpv 依赖清单）更新；`README.md` 与 `docs/` 收口；按 §3 对照表逐行填验收记录。
- 退出条件：对照表每行有「实现位置 + 验证记录」；无已知跨账号数据错误、凭据泄漏或关键导航不可用。

| 阶段 | 工作量 | 累计 |
|---|---|---|
| W0 | 0.5 周 | 0.5 |
| W1 | 2 周 | 2.5 |
| W2 | 2 周 | 4.5 |
| W3 | 3 周 | 7.5 |
| W4 | 2 周 | 9.5 |
| W5 | 4 周 | 13.5 |
| W6 | 2 周 | 15.5 |
| W7 | 1.5 周 | 17 |
| W8 | 3 周 | 20 |
| W9 | 2 周 | 22 |
| W10 | 1.5 周 | 23.5 |

区间 22–28 周：下限按现有 Infrastructure 代码迁移顺利计，上限计入 W5 / W6 的硬件验证返工。不含外部服务不可用造成的等待。

---

## 5. 关键决策与风险

### 5.1 决策点（2026-10-11 用户已确认）

| # | 决策 | 结论 | 影响 |
|---|---|---|---|
| D1 | 主内核与第二内核选型 | **mpv 主内核，MediaPlayer 第二内核，不引入 libVLC**；「自动」默认 mpv 直放。分析见 §5.4，W5 末按 §5.4 的测量项复核 | `PlaybackEngineChoice` 规则表与 DeviceProfile 默认值 |
| D2 | 字幕渲染按内核分两套（mpv libass / MediaPlayer WebVTT） | **已确认分两套**（§2.4） | ASS 特效只在 mpv 下有；设置语义两边一致 |
| D3 | 私密服务器解锁 | **Windows Hello（生物识别或 Hello PIN）→ 回退 Windows 账户密码（CredUI）** | 无 Hello 的设备也能用私密服务器；两者皆不可用时不允许启用私密 |
| D4 | 拖动预览来源 | **与 macOS 相同：本地取帧 / 低码率第二路流为主；trickplay 只在两者不可用且服务器有图时兜底**（用户说明服务端几乎没有 trickplay） | `ScrubPreviewer` 三级回退顺序 |
| D5 | 音乐 / 图书 / Cast / Discord | **W0 删除，不保留 `legacy/`**（用户确认现有代码基本为试验性质，可直接删除重做） | 播放器与详情页可完全按 macOS 结构重写 |
| D6 | 设置独立窗口（对应 Mac ⌘,） | **独立窗口**（未提出异议，按建议执行） | WinUI 多窗口已在现有代码验证可行 |
| D7 | 旧 SQLite 账号库迁移后是否删除 | **保留旧文件不删**（未提出异议，按建议执行） | 可回退 |
| D8 | 现有代码的处置原则 | **逐文件评估，不符合 macOS 结构直接删除重写** | §3 表中「复用 / 改造」仅为参考标记 |

### 5.2 Windows 内核能力矩阵（移植时填实测结果）

| 能力 | mpv | MediaPlayer | 备注 |
|---|---|---|---|
| 直放 MKV 等容器 | ✅ | ❌（服务器转封装 HLS） | |
| 蓝光 / DVD 原盘 | ❌（强制服务器转封装） | 服务器转封装 | 与 macOS 一致 |
| 硬解 H.264 / HEVC / AV1 | ✅ D3D11VA | 依赖系统解码器扩展 | 探测后写入能力页 |
| 内嵌文本字幕 | ✅ libass | 服务器提取 | |
| 外挂 / 服务器字幕 | ✅ libass | ✅ WebVTT 客户端渲染 | |
| 图形字幕（PGS） | ✅ 内核渲染 | 服务器烧录 | |
| 音轨切换 | ✅ | ✅ | |
| 置顶小窗 | ✅ | ✅ | 窗口级，与内核无关 |
| 系统画中画（CompactOverlay） | ⚠️ 可用但无字幕轨 | ✅ 码流字幕 | 与 macOS 规则相同 |
| VR 转平面 | ✅ GLSL hook | ❌（提示换 mpv） | |
| 截图 / 画面比例 / 旋转 | ✅ | ⚠️ 旋转需自绘 | |
| 任意 HTTP 请求头 | ✅ | ⚠️ | |
| HDR10 / HLG 输出 | ✅ gpu-next（需系统 HDR 开启） | ⚠️ 依赖系统 | |
| 杜比视界 | P5 / P8 libplacebo 映射，P7 基础层 | ❌ | 都不是原生 DV 信号 |
| 全景声 | E-AC-3 / TrueHD 直通到接收器 | ❌ | 需 HDMI 直通链路验证 |
| SMTC | ✅ 手动 | ✅ 原生 | |

### 5.3 风险

- **MediaPlayer 内核的实际覆盖面**取决于系统解码器安装情况（HEVC / AV1 扩展），能力探测必须在真机做；若覆盖面太窄，W5 末评估是否把它降级为「仅 HLS 转码兜底」。
- **HDR 输出与直通**只能在对应硬件上验证；没有设备时相关行按「未验证」记录，不写成支持。
- **mpv composition 与 WinUI 叠层**已在 M1 原型验证过尺寸 / DPI / 全屏；小窗的宽高比锁定与 `AppWindow` 尺寸修正需要重新验证。
- **macOS 的 🟡 项**（代码完成未实机验收）可能本身有缺陷；移植时遇到与文档不符的行为，以 macOS 源码为准并在本文记录。
- 现有 `Vela.Infrastructure` 代码迁入时要按 macOS 语义复核（例如 Emby 登录只发 `Pw`、ATS 式问题在 Windows 不存在但 TLS 校验不能放松）。

### 5.4 MPV 与 VLC 在 Windows 上的对比（2026-10-11）

结论：**主内核用 libmpv，不引入 libVLC**。理由按版本状态、渲染效果、功能覆盖、工程集成、性能五方面列出；本节为资料核实与现有代码事实，不是本机实测，实测项列在末尾。

**版本与维护状态（2026-10 核实）**

| | libmpv | libVLC |
|---|---|---|
| 可用稳定版 | 跟随 master 的 shinchiro 构建，本仓库锁定 20260903（`native-dependencies.json`） | 3.0.24 为稳定版；VLC 4.0 / libVLC 4 到 2026-10-09 仍只有 nightly（4.0.0.20261009），VideoLAN 明示「不稳定、无支持」 |
| .NET 绑定 | 无官方绑定，本仓库已有自写 P/Invoke（`MpvSession`，D3D11 composition 已验证 20 次开关生命周期、200% DPI、全屏 / 小窗） | LibVLCSharp 3.10.0（2026-06-17），`LibVLCSharp.WinUI` 支持 WinUI 3 打包 / 非打包，但要求 libvlc ≥ 3.0.18，并有 3.0.19 / 3.0.20 下 WinUI 3 崩溃的记录（issue #632，是否已修未确认） |
| Apple 端经验 | macOS 版以 KSPlayer（FFmpeg）为第二内核 | macOS 版曾接入 VLCKit 4.0.0a19，因切换内核断言崩溃、起播位置错位、OpenGL 输出死锁、画中画无字幕而移除（`ROADMAP.md` M7） |

**渲染效果**

| 能力 | mpv（`vo=gpu-next` + `gpu-api=d3d11`） | libVLC 3.x（D3D11 vout） |
|---|---|---|
| HDR10 / HLG 输出 | `target-colorspace-hint` 自动把交换链标为 HDR，D3D11 路径已支持（mpv issue #10158 后） | `--d3d11-hdr-mode` 直通；WinRT 交换链模式（LibVLCSharp.WinUI 所用）下是否生效**未核实** |
| HDR → SDR 色调映射 | libplacebo 动态色调映射（场景直方图、峰值检测、色域映射） | 3.x 为静态 / 基础映射；动态映射要等 VLC 4 的 libplacebo 集成 |
| 杜比视界 | P5 经 libplacebo RPU 重整形输出 PQ；P8 按 HDR10；P7 基础层（FEL / MEL 处理在 0.42+ 开发版） | 3.x 只读基础层，P5 颜色异常；4.x 才有 libplacebo |
| HDR10+ | libplacebo 读逐帧元数据 | 无 |
| 缩放 / 去色带 / 插帧 | 可选 ewa_lanczos 等高质量缩放器、deband、interpolation | 基础 |
| 字幕 | libass | libass |
| 音频直通 | `audio-spdif=ac3,eac3,dts,dts-hd,truehd` + `ao=wasapi` 独占 | `--spdif` |

两者都没有真正的杜比视界信号输出（Windows 平台限制，只有官方 Dolby Vision 扩展能做动态元数据），差别在 mpv 能把 P5 正确重整形为 HDR10，VLC 3 不能。

**功能覆盖（对本项目）**

| 需求 | mpv | libVLC 3 |
|---|---|---|
| 直放 MKV / 内嵌字幕 / 多音轨 | ✅ | ✅ |
| 取解码帧（VR 转平面、截图） | ✅ `screenshot-raw`；VR 用 GLSL hook 已在本仓库实现 | ✅ `libvlc_video_take_snapshot`；VR 需用其 360 投影或自建滤镜 |
| 拖动预览第二实例 | ✅ `--vo=null` 实例 | ✅ 第二 MediaPlayer |
| 网速 / 缓冲 / 帧率 / 丢帧统计 | ✅ 属性齐全（`cache-speed`、`demuxer-cache-duration`、`frame-drop-count`、`estimated-vf-fps`） | ⚠️ 统计项较少 |
| 任意 HTTP 头 | ✅ | ✅ |
| 蓝光 / DVD 菜单 | ❌（原盘走服务器转封装，与 macOS 一致） | ✅ libbluray / libdvdnav |
| Chromecast | ❌ | ✅ 内置 chromecast 输出 |
| 画中画字幕 | 应用叠加 | 应用叠加 |

VLC 相对 mpv 只多出蓝光菜单与 Chromecast 两项，前者本计划已决定走服务器转封装，后者 Cast 已出范围。这与 macOS 版第 19 轮的判断一致：libVLC 只在需要 Chromecast 或本地 SMB / NFS 时才有价值。

**工程集成**

- 两者都是 FFmpeg 栈，同时引入会带两套 FFmpeg（各约 40–60 MB），且能力高度重叠；macOS 版正是因为「两套 FFmpeg 不能同时链接、维护成本高于收益」只保留一个 FFmpeg 内核。
- mpv 在本仓库已有验证过的 composition 集成；VLC 需从零做 WinUI 集成并承担 3.0.19+ 的兼容性未知项。
- 第二内核的价值在于**与 FFmpeg 栈不同**的能力（系统解码器、原生 CompactOverlay 字幕轨、SMTC），这是 MediaPlayer 能提供而 VLC 不能的。

**性能**

两者解码都走 D3D11VA 硬解，解码开销相当。差别在输出阶段：mpv `gpu-next` 的着色器阶段按配置可从极轻（`scale=bilinear`、关 deband）到较重（`ewa_lanczos` + 动态色调映射），GPU 占用随之变化，可由「视频设置」暴露；VLC 3 D3D11 vout 固定为轻量路径。没有本机实测数据，不下「谁更快」的结论。

**W5 末复核 D1 的测量项**（只测 mpv 两种配置，不为对比而引入 VLC）

| 样本 | 指标 | 配置 A（轻：bilinear、无 deband、静态色调映射） | 配置 B（默认：spline36、deband、动态色调映射） |
|---|---|---|---|
| 1080p H.264 8 Mbps | CPU %、GPU %、`frame-drop-count` / 10 min | | |
| 4K HEVC HDR10 60 Mbps | 同上 + 起播到首帧 ms + seek 到出帧 ms | | |
| 4K DV P5 | 同上 + 目视颜色是否正常 | | |
| 4K HEVC 8K 宽 VR180 | 同上（GLSL hook 开启） | | |

若配置 B 在目标机器（用户 MacBook 以外的 Windows 机型，待定）上 4K HDR 丢帧超过 0.1%，默认改为配置 A 并在「视频设置」提供切换。

资料来源：VideoLAN 下载页与 nightlies（3.0.24 稳定、4.0 nightly 状态）；LibVLCSharp NuGet 3.10.0 与 mfkl「Introducing LibVLCSharp for WinUI」；LibVLCSharp GitLab issue #632；VLC 3.0 Vetinari 发布说明（D3D11 HDR10）；libplacebo README（DV P5 重整形、动态色调映射、D3D11 后端）；mpv issue #10158（gpu-next D3D11 HDR 交换链）；fliks PR #1497（gpu-next 下 DV P5 输出 HDR10 的实例）；macOS 版 `docs/ROADMAP.md` M7 与 `docs/PLAN.md` 第 19 轮（VLCKit 移除原因、libVLC 价值判断）。

---

## 6. 快捷键映射

| macOS | Windows | 范围 |
|---|---|---|
| ⌘1–⌘5 首页 / 我的媒体 / 收藏 / 发现 / 订阅 | Ctrl+1–5 | 主窗口 |
| ⌘F 搜索 | Ctrl+F | 主窗口 |
| ⌘[ / ⌘] 返回 / 前进 | Alt+← / Alt+→、鼠标侧键 | 主窗口当前标签 |
| ⌃⌘S 显示 / 隐藏边栏 | Ctrl+Shift+S | 主窗口 |
| ⌘, 设置 | Ctrl+, | 全局 |
| 回车打开、空格播放焦点卡片 | 同 | 卡片焦点 |
| 空格 播放 / 暂停 | 空格 | 播放器 |
| ← / → 快退 / 快进；长按临时倍速 | 同 | 播放器 |
| ⌘← / ⌘→ 上一集 / 下一集 | Ctrl+← / Ctrl+→ | 播放器 |
| ] / [ / \ 加快 / 减慢 / 正常速度 | 同 | 播放器 |
| M 静音 | 同 | 播放器 |
| ⌥⌘P 置顶小窗 | Ctrl+Alt+P | 播放器 |
| ⇧⌥⌘P 系统画中画 | Ctrl+Alt+Shift+P | 播放器 |
| ⇧⌘S 截图 | Ctrl+Shift+S | 播放器 |
| F 切换全屏 | F、F11 | 播放器 |
| Esc 退出全屏或关闭 | Esc | 播放器 |
| 数字键 0–4 倍速（可选） | 同 | 播放器 |
| 滚轮 / 触控板横扫快进快退 | 同（横向滚轮事件） | 播放器 |

---

## 7. 验证方式

- **单元测试**：`tests/` 三个项目与 macOS 的 18 个测试文件一一对应，先移植测试再移植实现；每阶段 `dotnet test`。
- **构建**：`dotnet build -p:Platform=x64` Debug 与 Release；W10 做 `dotnet publish` 自包含包。
- **真实服务**：`docs/UI_UX.md` 记录的 Emby 4.10（8096）与 Jellyfin 12.0（18096）两台；每阶段退出条件里的联调项在这两台上做。
- **界面**：每个页面在 800 / 1200 / 1920 DIP 宽度、深浅主题、150% DPI 各截一张；键盘全流程走一遍。
- **硬件**：HDR 显示器、HDMI 接收器（直通）、触屏设备各至少一次；没有设备的项标「未验证」。
- **记录**：§3 对照表每行在完成时补「实现文件 + 验证记录链接」，与 macOS `ROADMAP.md` 的 ✅ / 🟡 / ⬜ 状态标记一致。

---

## 8. 文档与仓库变更清单

| 文件 | 处理 |
|---|---|
| `ROADMAP.md` | 内容替换为指向本文；旧内容移至 `docs/archive/ROADMAP-android.md` |
| `docs/FEATURE_PARITY.md` | 移至 `docs/archive/FEATURE_PARITY-android.md` |
| `docs/DEVELOPMENT.md` | §3 工程组织、§6 播放架构按本文 §2 改写 |
| `docs/UI_UX.md` | 保留 Fluent 规范；§2 信息架构改为 macOS 侧栏结构；§5 快捷键改为本文 §6 |
| `docs/SOURCE_BASELINE.md` | 新增 macOS 基线段落（仓库路径、提交、文档入口） |
| `CONTEXT.md` | 术语增补：线路冷却、内核选择、目录身份（与 macOS 一致） |
| `README.md` | 当前状态、阅读入口、运行方式改写 |
| `src/Vela.App`、`prototypes/`、`tests/`、`tools/`、音乐 / 图书 / Cast / Discord 相关文件 | W0 单独提交删除 |

---

## 9. 执行记录

每阶段收尾时补充：完成内容、验证证据、与本文的偏离及原因、未验证项。状态标记同 `ROADMAP.md`。

### W0 基线整理（2026-10-11，✅）

- 删除 `src/Vela.App`（旧 App 层）、`prototypes/`，以及音乐 / 图书相关的 `AudioQueue`、`MediaLyrics`、`PlaybackSleepTimer`、`MediaServerClient.{Books,Lyrics,Music,Queue}`、`ReadingProgressStore` 与 `BookFormat` 字段；`tests/`、`tools/` 只剩未受控的 bin / obj 残留，一并清除，`.gitignore` 中对应的忽略规则移除。
- 新建空的 `Vela.App`（保留图标、隐私文本与 `app.manifest`）；`ROADMAP.md` 指向本文，旧路线图与对照表移入 `docs/archive/`；`README.md` 改写。
- 验证：`dotnet build Vela.slnx -p:Platform=x64` 0 错误。

### W1 工程骨架、Core 与 Network（2026-10-11，✅，Jellyfin 待补验）

- **Core**：`VelaCore` 全部文件移植为 `Vela.Core`，9 个测试文件对应移植，83 个测试通过。
- **Network**：`HttpApiClient`、鉴权头、服务器发现、`MediaServerClient`（浏览、播放、上报、片段、字幕、图片、详情、推荐、管理、元数据、在线字幕）、`DeviceProfile`（mpv / MediaPlayer）、`MediaSelection`、TMDB、Seerr、Trakt、MoviePilot、Bangumi、Wikidata、社区片段；6 个测试文件对应移植，60 个测试通过（`HttpMessageHandler` 桩）。
- **Data**：`ProtectedDataStore`（DPAPI）、`DeviceIdentity`、`ServerStore`（JSON）、`ServerLoginService`、`LegacyAccountMigration`；10 个测试通过。
- **App / 其他**：`AppModel`（`Microsoft.Extensions.Hosting` 组合根）、`Vela.Player` 与 `Vela.DesignSystem` 骨架、`tools/Vela.Cli` 联调工具。
- 验证：`dotnet test --solution Vela.slnx -p:Platform=x64` 共 153 个测试通过；真实 Emby 4.10（8096）匿名探测、类型识别、线路延迟探测与「用户名或密码错误」路径通过；本机旧账号库迁移到临时数据目录成功（迁入 1 个账号，旧文件未改动）。
- 退出条件补验（同日）：`vela-cli login` 登录真实 Emby 4.10（8096）成功，`vela-cli home` 取回 5 个媒体库、继续观看（共 78）、接下来（共 52）与电视 / 电影库的最近添加，图片地址与剧集标签正常；`servers.json` 中不含密码与 token。
- **未验证**：Jellyfin（18096）验证时无响应（`curl` 报 Empty reply），登录后的接口只在 Emby 上验证过；`Vela.App.exe` 未实际启动。

偏离与取舍：

| 项 | 本文原定 | 实际 | 原因 |
|---|---|---|---|
| 旧 `Vela.Domain` / `Vela.Infrastructure` | W1 逐文件评估，通过移植后的测试才保留 | 全部删除，新模块按 macOS 源码重写 | 旧代码没有任何测试，无法满足保留条件；按 D5 / D8 不设 `legacy/`，后续阶段需要参考时从 git 历史（`b8b4410`）读取 |
| `MpvSession`、`vr_flatten.glsl` | 复用 | 原样迁入 `Vela.Player`（`Mpv/`、`VR/Shaders/`），W5 / W6 在其上演进 | 已验证过的 composition 集成与着色器，不依赖旧模型 |
| 测试项目 | Core / Network / Player 三个 | Core / Network / Data；Player 测试随 W5 的 Player 逻辑一起建 | Player 在 W1 没有可测逻辑；`ServerStore` 与旧账号迁移属于关键数据路径，需要回归测试 |
| 内核选择规则 | 同名移植，条目按 Windows 实测重写 | 「自动」→ mpv；新增 `SwitchesToSystemForLimitation`；`MpvLimitation` 目前只有原盘与杜比视界 P7 两项 | 杜比视界 P5 / P8、全景声相关条目要等 W5 真机实测，先不写未经验证的条目 |
| `OfflinePlayback.prefersSystemEngine` | 随 Core 移植 | 未移植 | Windows 的离线文件（含本地 HLS）默认交给 mpv，规则留到 W9 与下载格式一起定 |
| 音轨 / 字幕语言名 | 表外语言交给系统本地化 | 只用内置语言表，表外语言不显示名称 | .NET 没有「按指定语言取语言显示名」的稳定 API，结果会随界面语言变化 |
| 鉴权头设备名编码 | 同 macOS | 非 ASCII 字符一律百分号编码 | macOS 实现实际不编码非 ASCII 字母（与其注释不符）；.NET 的 HTTP 头只能可靠携带 ASCII |
| mpv 的图形字幕 | — | `DeviceProfile.Mpv` 把 PGS / VobSub 声明为 Embed / External | 对应 §2.4：mpv 自己渲染图形字幕，不需要服务器烧录 |
| `docs/DEVELOPMENT.md`、`docs/UI_UX.md`、`docs/SOURCE_BASELINE.md`、`CONTEXT.md`（§8） | W0 起改写 | 只修正了失效链接 | 与导航 / 播放架构相关的章节等 W2、W5 落地后按实际实现改写，避免先写后改 |

### W2 导航外壳、服务器与线路（2026-10-11，🟡）

- **Data**：`LineRouter`（网络变化去抖、回前台节流、连接失败冷却、手动检测、新线路核对）、`NetworkStatus`（`NetworkInformation`）、`PrivacyGuard` + `IDeviceAuthenticator`；`ServerLoginService` 增加 Quick Connect；`Vela.Network` 增加 `QuickConnect`。Data 测试增至 17 个。
- **App**：主窗口外壳（`TitleBar` + 「前往」「服务器」菜单与快捷键、`NavigationView` 侧边栏、每标签 `Frame` 与 `NavigationHistory`、鼠标侧键、引导页、私密门控、失活遮挡、线路提示条）、`AddServerDialog`（含 Quick Connect）、`ServerEditPage`（备注 / 私密 / STRM / 自动路由 / 线路管理）、`WindowsDeviceAuthenticator`（Windows Hello → CredUI 账户密码）、`VelaLayout` 分档。
- 验证：160 个测试通过；实际启动 `Vela.App.exe`，用 UI 自动化核对控件树并操作：旧账号库迁入（Jellyfin）、侧边栏服务器列表与切换、Emby 的数量角标（继续观看 78、媒体库 5）、切换标签、「服务器 → 编辑当前服务器」进入编辑页且返回按钮可用、线路延迟显示、添加线路（同一台服务器的 `/emby` 地址通过核对并显示延迟）。
- **未验证**：界面外观（当前会话截不到桌面画面，只核对了控件树，没有截图）；Windows Hello / 账户密码解锁与私密门控的交互流程；Quick Connect（需要可用的 Jellyfin）；真实的线路故障自动切换（逻辑由 `LineRouterTests` 覆盖，未在真实网络上演示）；键盘快捷键与鼠标侧键的实际按键；失活遮挡。

偏离与待办：

| 项 | 本文原定 | 实际 | 原因 |
|---|---|---|---|
| 侧边栏服务器头像 | 头像 | 图标（私密为锁形），未取用户头像 | 头像加载依赖 W3 的 `ImagePipeline`，届时一并接入 |
| 「播放」菜单 | W2 的 MenuBar 提供「前往」「播放」 | 只有「前往」与「服务器」 | 「播放」菜单的命令作用于播放器窗口，随 W5 加入 |
| 服务器编辑入口 | 设置 → 通用 | 「服务器」菜单与侧边栏右键，页面压入当前标签的导航栈 | 设置窗口在 W7；`ServerEditPage` 届时直接复用 |
| 私密开关 | 直接切换 | 开启 / 关闭都先通过设备认证 | 避免在无法认证的设备上把服务器锁死，也避免未认证就取消私密 |
| 切换服务器 | 保留各标签导航栈 | 依赖服务器内容的标签回到根页面 | 旧服务器的页面不带到新服务器，私密服务器未解锁时不保留已建页面 |
| 标签根页面 | — | 占位页 | 浏览页面在 W3 |

### W3 设计系统与浏览页面（2026-10-11，🟡，外观待用户验收）

用户决定：先完成功能，界面外观最后统一验收（当前会话截不到桌面画面）。

- **Data**：`PreferencesStore` / `LibraryPreferences`（键名同 macOS）、`HomeLoader`、`LibraryBrowse` / `LibrarySort` / `PagedItemList`、`FederatedSearchService` / `SearchResults`、`DiscoverFeeds`、`MediaPresentation` / `PosterBadges`、`ImageCache`（磁盘缓存、并发合并、4xx 负缓存 10 分钟、按访问时间淘汰）。Data 测试增至 29 个。
- **DesignSystem**：`RemoteImage`（磁盘缓存 + 位图内存缓存）、`MediaCard`（海报 / 横版、角标、进度条、悬停「更多」、右键 / Shift+F10 菜单、回车打开）、`MediaShelf`（横向分区、悬停翻页箭头）、`MediaCardFactory`（`ItemsRepeater` 虚拟化）。
- **App**：`Screen` / `ScreenPage`（页面实例随导航栈条目保留，返回不重复请求）、首页（分类分段、轮播、媒体库、继续观看、接下来、各库最近添加、风格分区、线路菜单、首页缓存）、我的媒体、媒体库页（全部 / 推荐 / 类型 / 文件夹，样式、观看状态筛选、按库记住的排序）、收藏、「查看全部」分页网格、为你推荐 / 已观看、聚合搜索（分类、相关度排序、联想、类型筛选、未输入时的随机推荐）、条目菜单（已看 / 收藏 / 刷新元数据）。
- 验证：172 个测试通过；启动应用连接真实 Emby 4.10，用 UI 自动化核对：首页轮播 8 项、媒体库 5 个、继续观看（共 78）与接下来（共 52）的卡片文字（「S01 E05 - 英雄」「剩余 24 分钟」「已观看 32%」）、各库最近添加；我的媒体入口与媒体库卡片；电影库「全部」（「120 / 155 项」、评分与已看角标、排序「添加日期 ↓」）、类型、文件夹、推荐四个分段；返回后页面保留；收藏空状态；搜索页未输入时的推荐。`vela-cli search` 在真实服务器上验证聚合搜索：不可达的 Jellyfin 单独报错，Emby 结果按相关度分类并给出联想。
- **未验证**：全部界面外观与 800–1920 宽度下的版式；大库（>5000 条）滚动性能；搜索框的实际键入（UI 自动化写入的文字不触发「用户输入」）；卡片右键菜单的写操作（标记已看 / 收藏 / 刷新元数据）；轮播自动翻页；悬停翻页箭头与悬停按钮。

偏离与待办：

| 项 | 本文原定 | 实际 | 原因 |
|---|---|---|---|
| 卡片「播放」/「从头播放」、空格播放、媒体库「随机播放」、继续观看卡片上的播放按钮 | W3 | 未接入（不显示入口） | 依赖 W5 的播放器；`MediaCardData.Play` 与 `LibraryBrowse.ShuffleAsync` 已就位 |
| 条目详情 | W4 | 占位页（显示名称与简介） | 详情页在 W4 |
| 聚合搜索的 TMDB / 豆瓣来源、「获奖作品」 | W3 | 未接入 | 依赖 W8 的 TMDB 凭据与 MoviePilot 连接；客户端已在 W1 完成 |
| 轮播 | 条目三份首尾循环、本地预告片自动播放 | 到末尾回到第一张；不播放预告片 | 循环与预告片属于外观 / 播放器范畴，分别留到界面验收与 W5 |
| 未输入时的搜索推荐 | 沉浸式大海报翻页、模糊背景 | 普通海报分区 | 功能优先，外观留到界面验收 |
| 媒体库页工具栏位置 | 窗口标题栏右侧 | 页面内容顶部 | 功能优先；位置调整留到界面验收 |
| 侧边栏服务器头像 | W3 接入 | 仍为图标 | 留到界面验收一并处理 |
| 强调色 / 深色默认主题令牌 | W3 | 沿用系统主题 | 留到界面验收 |

### W4 详情页与人物页（2026-10-11，🟡，外观待用户验收）

- **Data**：`DetailLoader`（主信息 + 季 / 下一集 / 同季单集 / 多段 / 预告片 / 花絮 / 类似作品 / 导演作品并发加载，单项失败只缺该分区；合并条目的额外版本）、`DetailSelection`（版本切换时音轨 / 字幕回到服务器默认，初始版本按「视频首选版本」）、`MediaFormat`（码率、大小、时长、动态范围推断、资源卡标题、媒体信息行、头图元数据行、轨道文字、YouTube 封面、按清晰度分组）、`EpisodePaging`（30 集一段）、`ExternalLink`、`PersonContent`、`PlaybackRequest` / `PlaybackOptions`。Data 测试增至 38 个。
- **App**：`ItemDetailScreen`（头图、已看 / 收藏 / 刷新元数据、季下拉与单集网格及区间分段、播放资源卡与线路 / 音轨 / 字幕选择、附加片段、章节、演职人员、媒体信息三列、剧照、预告片 / 花絮、导演作品、类似作品、类型 / 制片公司胶囊、外部链接；分区显隐跟随「媒体库配置」）、`PersonScreen`（头像、生卒与年龄、出生地、简介、作品网格与电影 / 剧集筛选）；卡片与详情页的播放入口统一走 `AppModel.Play`，播放器接入前不显示。
- 验证：181 个测试通过；真实 Emby 上用 UI 自动化核对：电影详情（元数据行「2020-08-07 · 动作, 冒险, 科幻 · 1 小时 12 分钟」、★ 评分、两个合并版本的资源卡与来源服务器、音轨选择、章节、演职人员导演在前）；人物页（「1968-12-17（57 岁）」、出生地、作品网格与筛选）；单集详情（「本季」9 集网格，当前集标「当前」，各集进度）；剧集详情（「已完结」、季下拉、单集网格、「下一集」标记）。
- **未验证**：全部界面外观；已看 / 收藏 / 刷新元数据的写操作；多季剧集切换季与超过 30 集的区间分段（逻辑有单测，未在真实数据上点过）；远程预告片交系统打开；类型 / 制片公司胶囊跳转；多段文件条目。

偏离与待办：

| 项 | 本文原定 | 实际 | 原因 |
|---|---|---|---|
| 单集分段 | >30 集分段；季页面 50 集一段 | 统一 30 集一段，季内嵌在剧集页，不设独立季页面 | macOS 源码 `EpisodePaging.pageSize` 为 30（以源码为准）；宽屏下 macOS 也是内嵌季 |
| 大播放按钮、章节与预告片起播、「→|」跳到最新已播出 | W4 | 播放入口已写好但不显示；「→|」未做 | 依赖 W5 的播放器；「→|」留到界面验收 |
| 头图背景渐变（`BackdropTone`）、Mac 式右侧操作列、compact 竖排版式 | W4 | 头图 + 一行操作按钮，各档共用一套结构 | 功能优先，外观留到界面验收 |
| 「更多 → 管理元数据」 | W8 | 仅「刷新元数据」 | 元数据管理页在 W8 |

### W5 播放器核心（2026-10-11，🟡 进行中：可播放，面板与手势未齐）

- **Core / Data**：`IPreferenceStore`；`PlaybackResolver`、`PlaybackReporter`、`PlaybackSegmentProvider`；`PlaybackRules`（续播位置、起播字幕 / 音轨、下一集判定、能力叠加、内嵌轨序号）、`TrackMemory`、`QualityOption`、`AutoSkipState`。
- **Player**：`IPlaybackEngine` + `ISubtitleRendering` / `IVideoDecodeDiagnosing`；`MpvEngine`（`SwapChainPanel` + D3D11 composition，250 ms 轮询，起播位置 / 轨道随 `loadfile` 前的选项给出，libass 渲染字幕，截图）；`MediaPlayerEngine`（`MediaPlayerElement`，HLS 走 `AdaptiveMediaSource`）；`PlayerController`；`PlayerPreferences`、`PlayerGestureModel`、`ScrollSeekAccumulator`、WebVTT / SRT / ASS 解析；`PlaybackCapabilityProbe`（暂为按内核的保守固定值）。
- **App**：`PlayerSession`（选流 → 定内核 → 加载 → 字幕 / 上报 / 片段 / 上下集，失败自动重试一次）、`PlayerWindow`（独立窗口：进度条与缓冲、播放信息 / 音轨 / 字幕 / 串流画质 / 倍速 / 更多菜单、跳过片头、下一集卡、错误卡、键盘与鼠标）、`NowPlaying`（SMTC + 防熄屏）。`AppModel.PlayHandler` 已接入，详情页与卡片的播放入口随之出现。libmpv 由 `Vela.App.csproj` 从 `.tools/mpv` 复制，缺失时只用系统内核。
- 验证：206 个测试通过。真实 Emby 4.10 上用 UI 自动化 + 播放信息面板 + 截图核对：
  - mpv 直放 4K HDR10 HEVC（`d3d11va`，PQ → gamma2.2 色调映射）、4K 杜比视界 MKV、1080p / 576p H.264；位置推进、远距离定位、快进、暂停。
  - 续播（详情页「继续播放 · 2:35」→ 从该位置起播）；关闭后服务器记录的进度更新（首页出现「已观看 3%」）。
  - 起播按记忆选中日语音轨与 ASS 字幕（内核轨道 `jpn` / `chi ass`）；播放中切换音轨（解码器 `ac3` → `dts`）与字幕。
  - 剧集：标题「诡秘之主 / S01E05 · 英雄」，上一集 / 下一集按钮可用，切到 E06 从头播放。
  - 「串流画质 720P」→ 服务器转码 HLS，mpv 播放（720×405）；系统内核直放 MP4、播放转封装（HEVC 4K）与转码 HLS（从头或近距离定位）。
  - 截图保存到「图片\Vela」（JPEG，画面正确）。
- **未验证**：全部界面外观；转码流（时间轴有偏移）上外挂字幕的同步；下一集卡与倒计时、播完自动关闭（会把用户库里的条目标成已看，未在真实库上触发；判定有单测）；自动跳过片头；触屏点击；媒体键（SMTC）与防熄屏的实际效果；外部地址播放；Jellyfin；字幕的画面效果（只核对了内核轨道状态）。

已知问题：

| 问题 | 证据 | 处理 |
|---|---|---|
| 转码 HLS 远距离定位 / 从较深位置续播后一直缓冲 | Emby 的播放列表是整片时间轴（截图对比：列表 36 秒处与原片 36 秒是同一画面），但服务器只从选流时给的起点转码；播放器先探测开头分片、再请求远处分片时，系统内核收到 `MediaSegment 500`，mpv 停在 `seeking` | **mpv 已解决**：`HlsPlaylist.Trim` 把媒体列表裁到起播点（mpv 读临时 `.m3u8`，系统内核从内存流读），内核时间轴加偏移（`PlaybackSource.TimeOffset`）；转码流里定位到列表起点之前或已缓冲位置 15 秒之后时改为重新选流（`PlayerSession.InterceptSeek`）。实测 mpv 从 50:19 续播与定位到 3000 秒均在 20 秒内恢复，截图与原片同位置画面一致。系统内核见下一行 |
| 「系统」内核播放转码流：从较深位置起播 / 远距离定位后一直缓冲 | 即使用裁剪后的列表，`AdaptiveMediaSource` 下载 2–3 个资源后仍收到 `MediaSegment 500`（推测它会额外探测其他分片，触发服务器重启转码）；从头播放、近距离定位、直放 MP4 与转封装均正常 | 未解决，只影响用户手动选「系统」内核且需要转码的情况；自动 / mpv 模式不受影响。错误卡可「换用另一内核重试」 |
| 片源码率高于链路带宽时频繁缓冲 | 4K 原盘 66–78 Mbps，测试链路约 36–40 Mbps | 属于网络条件；可用「串流画质」降码率（受上一条限制） |

偏离与待办（下表为 2026-10-11 的状态，之后的进展见文末「W5 续」）：

| 项 | 本文原定 | 实际 | 原因 |
|---|---|---|---|
| 转码流的内核 | 服务器转码的 HLS 交系统内核（§2.3 / §5） | 自动 / mpv 模式下 HLS 也由 mpv 播放；系统内核只在用户选「系统」或原盘时使用。`PlaybackEngineChoice` 相应去掉「转码即系统内核」「为内嵌字幕改用 mpv」两条规则 | 实测系统内核播 Emby HLS 远距离定位后卡死，且不读内嵌字幕；mpv 播 HLS 正常，少一次换内核 |
| 能力探测 | `PlaybackCapabilityProbe` 实测显示器 HDR、AV1 硬解、音频直通 | 按内核给保守固定值（mpv：AV1 / HDR10 支持、杜比视界不声明；系统：均不声明） | 实测探测留到 W6（HDR 与直通） |
| 拖动预览帧（`ScrubPreviewer`）、OSD、自定义按钮显隐、章节 / 剧集面板、在线字幕搜索、字幕字号 / 位置调节面板、预加载下一集、播放器独立亮度 | W5 | 未做（拖动时只显示时间与偏移） | 先打通播放主链路；下一批提交 |
| 触屏手势（横滑进度、亮度 / 音量、长按倍速、捏合、锁定） | W5 | 只有单击 / 双击分区动作；判定逻辑 `PlayerGestureModel` 已移植并有单测 | 同上 |
| 鼠标右键双击动作、静止时隐藏指针 | W5 | 未做 | 同上 |
| 主窗口「播放」菜单、媒体库「随机播放」入口 | W5 | 未接 | 同上 |
| 系统内核截图、旋转 90° 后重新适配画面 | W5 | 系统内核不支持截图（提示「当前内核或画面无法截图」）；旋转后按原尺寸显示 | `MediaPlayer` 取帧需帧服务器模式，后续再做；mpv 内核两者均正常 |

### 源仓库更新核对（2026-10-13）

用户提示 `Vela-iOS`（本文的移植来源）与 `JellyCine`（Android 版）近期都有更新。两个本地检出都落后于远程；只执行了 `git fetch`，**没有改动它们的工作区**，以下按 `origin/main` 阅读。

| 仓库 | 本地 HEAD | `origin/main` | 本文编写时的基线 |
|---|---|---|---|
| Vela-iOS | `f6a865e`（2026-10-10） | `c64b4ae`（2026-10-13），多 5 个提交 | 2026-10-09 第 19 轮 |
| JellyCine | `507199d`（2026-09-24） | `531e127a`（2026-10-13，v1.3.12），多数十个提交 | 不再是基线，仅作参考 |

Vela-iOS 新提交对 Windows 的影响：

| 提交 | 内容 | Windows 处理 |
|---|---|---|
| `6ff502d` | 多版本条目的分段跟随选中的版本；从其他段回到第一段时沿用该版本 | **已同步**：`DetailLoader.PartsQueryItemId` / `LoadPartsAsync`、`PlaybackOptions.PartsSourceId`、详情页切换版本后重新取分段。同时补上此前缺失的部分：详情页点分段直接从该段播放，播放器在段之间提供上一段 / 下一段并在播完后衔接（原先 `PartIds` 传给播放器后没有被使用） |
| `c64b4ae` | VR 识别规则与 Android 同步（独立的 VR 字样、更多厂牌番号） | 未做：VR 转平面在 W6，届时按该提交之后的 `VRLayoutParser` 移植 |
| `5fa9643`、`877d049` | KSPlayer 遇到容器 pts 为解码顺序的片源时改走 FFmpeg 硬件加速 | 不适用（KSPlayer 补丁）。Android 版对应的是 `fdaba2a2`（mpv 硬解改按帧率定时）；Windows 的 mpv 是否有同样问题没有样本，未验证 |
| `76180ba` | iPad 安装脚本 | 不适用 |

JellyCine 自 `507199d` 以来与播放器相关、可供 Windows 参考的提交（均未移植）：`fdaba2a2` mpv 解码顺序 pts 检测、`6c3f8f4e` / `250b4251` mpv 倍速与 4K 高帧率的渲染调整（针对 Android Surface 与 MediaCodec，Windows 的 D3D11 路径是否需要待实测）、`3b7ef741` 拖动预览预生成让出带宽（Windows 的拖动预览帧尚未实现，见 W5 待办）、`d617c7e7` 放宽 VR 识别并提供手动转平面入口（W6）、`87fa4815` / `fbc3db0c` 与 iOS 同步的播放设置（W7）。

同一轮在 W5 待办中完成的项：播放器「更多」菜单增加「章节」（跳到章节起点，标出当前章节）与「选集」（当前季，切换到所选单集）；音轨「关闭」与字幕字号 / 位置 / 延迟菜单见视觉计划 §8.6。验证：207 个测试通过（新增 `PartsAreQueriedByVersion`；另修正 `SubtitleParsingTests.ParsesCuesAndStripsMarkup` 在 CRLF 签出下把行尾换成 `\r\r\n` 的测试缺陷）；实机用 UI 自动化确认章节菜单内容与「选集」入口存在。**未验证**：多版本 + 分段的条目（测试服务器上没有找这类片源）、段间衔接、选集切换。

### W5 续（2026-10-13）

在 W5 待办中完成的项：

| 项 | 实现 | 验证 |
|---|---|---|
| OSD 信息显示 | `PlayerOsd`：系统时间、帧率、网速（设备级）、倍速、播放时间、CPU（本进程）、电量；文字背景、字号、贴边。每秒刷新，位于标题栏下方左上角 | 实机截图：六项同时显示，数值合理 |
| 控制栏按钮显隐 | 播放 / 暂停、快退 / 快进、上一集 / 下一集、倍速按钮，以及「更多」菜单里的章节、截图、旋转，按 `player.buttons.*` 显示 | 未实机核对 |
| 章节、选集 | 「更多」菜单的子菜单（见上一节） | 章节菜单内容已核对；切换未试 |
| 静止时隐藏指针 | 控制层隐藏且指针停在画面上时隐藏指针，控制层显示、指针离开、窗口失活或关闭时恢复（`ShowCursor` 成对调用） | 未实机核对（需要真实指针） |
| 右键双击动作 | 右键没有系统双击事件，250 ms 内第二下视为双击；配置了双击动作时单击相应延后 | 未实机核对 |
| 媒体库「随机播放」 | 媒体库「全部」工具栏；没有可播放条目或请求失败时弹出说明 | 未实机核对 |
| 设置页的播放分组 | 播放、播放器界面（含 OSD 与按钮两个折叠分组）、键盘与鼠标、音频与字幕；只列出已被播放器读取的偏好 | 实机：经设置页打开 OSD 开关后偏好写入、播放器随即显示 |

与 macOS 的差异：OSD 关闭文字背景时没有文字阴影（WinUI 的 `TextBlock` 没有现成的阴影）；设置为应用内页面（视觉计划 Q1），分组与 macOS 的 9 个标签不是一一对应。

W5 仍未做：拖动预览帧（`ScrubPreviewer`）、在线字幕搜索、预加载下一集、播放器独立亮度的调节入口、触屏手势（横滑进度、亮度 / 音量、长按倍速、捏合、锁定）、系统内核截图、旋转后重新适配画面。主窗口「播放」菜单不再做（视觉计划已移除菜单栏）。

**未解决：播放器起播时的间歇性崩溃。** 本日两次出现（共约十余次起播），进程以 `0xc000027b` 退出、事件日志的 HRESULT 为 `80004003`，崩溃时播放器刚打开、画面仍黑；同样操作多数时候正常，原因未定位。已加的记录手段：`CrashLog`（`%LOCALAPPDATA%\Vela\crash.log`）接收 `Application.UnhandledException`、播放器两个计时器回调里的异常，以及任何 `NullReferenceException` 的首次抛出（含调用栈）。加上之后尚未再出现。

### W5 续二（2026-10-13）

| 项 | 实现 | 验证 |
|---|---|---|
| 拖动预览帧 | `Vela.Player/Preview/ScrubPreviewer.cs`：独立的、暂停且静音的 mpv 会话，定位到关键帧后把缩到 480 像素宽的画面存成 JPEG；最新优先、按 2 秒时间桶缓存 120 帧；会话在第一次拖动时才创建。播放器按偏好显示为进度条上方的小窗（240 DIP，跟随拖动位置）或铺满画面。**只支持直放**：转码的 HLS 需要另开一路低码率流（macOS 的做法），未做，此时不显示预览 | 抽帧核心用本地 H.264 / HEVC 样本跑过临时集成测试（未提交，依赖本机样本与 libmpv），得到 480×270 的帧文件。**播放器里的显示与定位没有实机核对**（需要真实拖动） |
| 预加载下一集 | 进度超过 `player.preloadNextPercent` 后预先选流并请求一次码流地址（直放取前 1 KB，HLS 取主播放列表）；切到该集且内核、起播位置、选项都一致时直接使用，否则丢弃并结束其转码。多段文件的段之间不预加载。与 macOS 的差异：macOS 只在系统内核下使用预加载的码流，Windows 两个内核都用 | 未实机核对 |
| 播放器独立亮度 | 「更多 → 画面亮度」：跟随显示器 / 五档增益，写入偏好并立即应用（仅 mpv 内核） | 未实机核对 |
| 设置 | 播放器界面加入「拖动进度时的预览」，播放加入「预加载下一集」 | 未实机核对 |

本批改动完成后没有再启动应用：用户正在使用电脑，而应用启动即最大化、播放器默认全屏，会盖住前台窗口。构建 0 警告 0 错误，207 个测试通过。

W5 余下三项不在本轮范围：在线字幕搜索（按 §4 归入 W8）、触屏手势（没有触屏设备可验证，判定逻辑 `PlayerGestureModel` 已有单测）、系统内核的截图与旋转后重新适配画面（需要 `MediaPlayer` 帧服务器模式）。

### W6 小窗、系统画中画与 VR 转平面（2026-10-13，🟡 部分）

| 项 | 实现 | 验证 |
|---|---|---|
| VR 排布识别 | `VRLayoutParser`、`VRLayout`、`VRViewState`（`Vela.Player/VR`）：规则按 Vela-iOS `c64b4ae` 移植（独立的 VR 字样、DMM 系番号、鱼眼 / 180 / 360 标记、标签、`Video3DFormat`、宽高比校验） | 12 个单元测试，与 macOS 的 `VRLayoutParserTests` 逐项对应并补了 Windows 路径分隔符、尺寸否决声明排布两例 |
| VR 转平面渲染 | mpv 内核实现 `IVrFlattening`：把 `vr_flatten.glsl` 填入排布、视角与宽高比后作为 `glsl-shaders` 交给 mpv。识别为 VR 的片源起播即开启（与 macOS / Android 一致） | 用本地 H.264 样本在不显示窗口的 mpv 会话里渲染并截取输出：150° 视场得到整幅画面的反投影，转 −40° 后画面相应左移。**没有用真实 VR 片源、也没有在播放器窗口里核对** |
| VR 交互 | 「更多 → VR 转平面」：开关、九种手动排布；按住拖动转视角，Ctrl + 滚轮缩放视场角 | 未实机核对 |
| 置顶小窗 | Ctrl+Alt+P 或「更多」菜单：缩到所在显示器工作区右下角（480×270 DIP）并置顶，再次调用恢复原位置与大小 | 未实机核对 |
| 系统画中画 | Ctrl+Alt+Shift+P 或「更多」菜单：`CompactOverlay` presenter | 未实机核对 |

渲染验证中发现并修正的两处着色器问题（都来自原样迁入的 Android 着色器，在本机的 libmpv 上不成立）：

- 输出尺寸声明 `//!WIDTH OUTPUT.w OUTPUT.h * 0 > OUTPUT.w HOOKED.w ?` 被算成 1，整幅画面只采样一个像素、显示为纯色。改为 `//!WIDTH OUTPUT.w` / `//!HEIGHT OUTPUT.h`。
- 宽高比不再取 mpv 的 `target_size`，改由宿主按显示区域传入（`ASPECT`），显示区域尺寸变化时重建着色器；视场角改为沿长边计，与 macOS 的 `VRProjection` 和拖动换算一致。

与 macOS 的差异与限制：

- 视角每 100 ms 应用一次（每次更新都要让 mpv 重新加载着色器），拖动时不如逐帧更新顺滑。
- 没有陀螺仪视角（`VRMotionTracker` 属移动端）；系统内核不支持 VR 转平面，会提示换用 mpv。
- 小窗不做贴角吸附；画中画在两个内核下都可用（macOS 只限系统内核，是其平台限制）。Alt 组合键在播放器里能否收到没有实测，菜单入口不受影响。

W6 未做：HDR10 / HLG 输出与元数据显示、杜比视界映射、音频直通开关与 `PlaybackCapabilityProbe` 的实测探测、多显示器与 DPI 切换下的小窗行为。这些需要 HDR 显示器或接收器实测。

本批完成后同样没有启动应用（原因见「W5 续二」）。构建 0 警告 0 错误，219 个测试通过。

### 实机测试记录（2026-10-13 晚，中途按用户要求停止）

占用前台、用真实指针测试，做到一半停止。期间没有出现崩溃日志。

已确认：

- 主窗口启动即最大化，播放器默认全屏。
- 翻页箭头的新字形能显示（贴边的小三角）；外观只在缩小的截图里看过，没有近看。
- Ctrl+, 打开设置页；设置页各分组（播放、播放器界面、键盘与鼠标、音频与字幕、关于）渲染正常。
- 媒体库「全部」工具栏有「随机播放」按钮（没有点）。
- 拖动进度条时预览框出现在进度条上方、跟随滑块，画面随位置变化。
- 播放器「更多」菜单里有章节、选集、截图、画面比例、旋转、置顶小窗、画中画、VR 转平面、画面亮度、切换内核；VR 子菜单列出九种排布。

未完成 / 有疑问：

- **VR 手动排布没能选中。** 两次在子菜单里点「180° 单眼」，菜单都没有关闭，画面没有变化，随后的 Ctrl + 滚轮被当成快进。是点击没有送到子菜单（测试手段的问题）还是菜单项本身不响应，没有查清。同一写法的音轨菜单项此前经 UI 自动化调用是有效的。
- 没测到：置顶小窗、系统画中画、画面亮度、按钮显隐、指针静止隐藏、指针移出 1 秒隐藏、右键双击、随机播放、预加载、字幕的字号 / 位置 / 延迟（测试用的那一集字幕按钮是禁用的）、音频「关闭」是否静音。

### W8 发现、订阅、Seerr、Trakt、管理、元数据（2026-10-14，🟡 代码完成，未实机）

开始前先复查了上一节「VR 手动排布没能选中」：`Choice` → `PlayerController.SelectVrLayout` → `ApplyVr` 的写法与已验证可用的音轨菜单相同，代码里没有找到缺陷，暂按测试手段问题处理，下次实机时复核。

| 项 | 实现 | 验证 |
|---|---|---|
| TMDB 凭据 | `Vela.Data/Catalog/CatalogService.cs`：DPAPI 存储（用途命名空间 `app.vela.connections`，与服务器 token 互不可读）；`ConnectionDialogs.EditTmdbAsync`：保存前用新凭据请求一次类型列表，无效或无法访问时不保存并显示原因 | `CatalogServiceTests`（保存去空白、清除、重载） |
| 目录匹配、跨服务器继续观看 | `CatalogService.MatchAsync`（并发上限 4，逐条核对类型与 provider id，活动服务器优先，失败服务器单独列出）、`FederatedResumeAsync` | `CatalogServiceTests`：服务器忽略过滤参数时的核对、`AnyProviderIdEquals` 参数、按最近播放合并 |
| 发现页 | `DiscoverScreens.cs`：分类分段、16 个分区（按屏幕实例缓存）、推荐分类下的跨服务器继续观看、「查看全部」分页网格（排序 / 类型 / 年份筛选，翻页不重建界面）、目录详情（头图、在服务器中、演职人员、相关推荐）；未配置 TMDB 时显示说明与填写入口 | 未实机（本机没有 TMDB 凭据） |
| 获奖作品 | `AwardsScreen`，我的媒体顶部入口；Wikidata client 在 `AppModel` 中共用以复用缓存 | 未实机 |
| MoviePilot 订阅与日历 | `Vela.Data/Subscription/SubscriptionService.cs`：连接时登录并读一次订阅确认；token 失效时用保存的密码重新登录一次；填写两步验证码时不保存密码；取消订阅只在唯一匹配时删除；日历并发 3、窗口过去 7 天至未来 30 天，失败回退 Bangumi 并附原因 | `SubscriptionServiceTests` 6 个；Bangumi 实际接口的返回结构用 `curl` 核对与解析代码一致 |
| 订阅标签页 | `SubscriptionScreens.cs`：日历按日分组（今天 / 明天 / 昨天）、条目进入目录详情或交浏览器打开 Bangumi 条目页；「我的订阅」（状态、缺集、取消需确认）；工具栏进入 MoviePilot 连接页 | 未实机 |
| Seerr | `SeerrService`（每台媒体服务器单独连接，Cookie 存 DPAPI，连接表以 JSON 字符串存偏好）；连接页、「我的请求」、目录详情的状态与请求（剧集选季） | `SeerrServiceTests`（重载、同一 Seerr 被另一台服务器使用时保留会话） |
| Trakt | `TraktService`（设备码授权轮询、令牌刷新、令牌被撤销时断开）；连接页；`PlayerSession` 在开始 / 暂停 / 继续时 start / pause，结束、切集、关闭时 stop | `TraktServiceTests` 2 个；授权与 scrobble 未实机 |
| 设置「连接」分组 | TMDB（对话框）、MoviePilot、Seerr、Trakt（设置内子页面）；返回设置页时连接状态有变化才重建 | 未实机 |
| 服务器管理 | `AdminScreens.cs`：服务器编辑页「服务器管理」进入；系统信息、扫描全部媒体库与执行计划任务（均需确认）、活动会话、活动日志（滚动加载）；非管理员显示说明，私密服务器未解锁时不显示内容 | 未实机 |
| 元数据管理 | 详情页对管理员显示「管理元数据」：编辑（列表字段按内容比较是否有改动）、从提供方刷新（补缺 / 替换全部）、识别、图片（删除 / 从提供方选择）、字幕（删除外挂、在线搜索下载）；有改动时回到详情页重新加载 | 未实机 |
| 播放器在线字幕 | 字幕菜单「在线搜索字幕…」：语言（最近搜索过的在前）→ 搜索（哈希匹配优先、按下载量）→ 下载后每 1.5 秒重读播放信息，最多 8 次，出现即选中；403 提示开启字幕管理权限 | 未实机 |

其他改动：所有标签都有了根页面，`TabPlaceholderPage` 删除。

与 macOS 的差异：

- 没有构建时内置的 TMDB 凭据，未填写即视为未配置；保存前增加一次在线验证（macOS 直接保存）。
- MoviePilot / Seerr / Trakt 的连接页是设置里的子页面（设置为应用内页面，见视觉计划 Q1），订阅页工具栏也能进入 MoviePilot 连接页。
- 下拉刷新换成页面上的刷新按钮；「查看全部」的筛选用三个下拉框而不是一个菜单。

W8 未做：聚合搜索接入 TMDB 与豆瓣来源（`SubscriptionService.SearchDoubanAsync` 与 `TmdbClient.SearchAsync` 已就位，搜索页尚未调用）。

验证：构建 0 警告 0 错误，232 个测试通过（Data 新增 12 个）。**全部界面未实机运行**：用户正在使用电脑，本轮没有启动应用；TMDB、MoviePilot、Seerr、Trakt 也没有可用的测试凭据，相关流程只由桩测试覆盖。

实机补测（同日，真实 Emby 4.10，管理员账号）：

- 订阅页：未连接 MoviePilot 时显示 Bangumi 日历（「今天 · 星期三」分组、海报、中文名与原名、底部数据来源说明），整行可点。
- 服务器管理：识别为管理员，系统信息、活动会话、计划任务列出；活动日志滚动加载多页。未执行任务、未扫描媒体库。
- 元数据管理：剧集条目显示编辑 / 识别 / 图片三项（不可播放的条目没有字幕项）；编辑页读取字段正确，未修改时「保存」禁用。未保存任何修改。
- 设置「连接」：TMDB 对话框填入无效值后保存被拒绝并显示「验证失败：TMDB API Key 无效」；MoviePilot 连接页未填写时「连接」禁用。
- 发现页：未配置 TMDB 时显示说明与「填写 TMDB 凭据」。
- 实测中修正：活动日志的时间单独一行时更靠近下一条，改为与详情合成一行；表单分组按内容收缩导致宽度参差，改为在 560 以内铺满。
- 未测：发现页内容、目录详情、MoviePilot / Seerr / Trakt 的真实连接（无凭据）；播放器在线字幕搜索（下载会在服务器上写入字幕文件，未在用户库上执行）。

### W8 收尾与 W9 下载与离线（2026-10-14，🟡 代码完成，下载未实机）

W8 收尾：聚合搜索接入 TMDB（已配置凭据时）与豆瓣（经 MoviePilot，已连接时），两者作为目录条目进入目录详情；豆瓣条目只按其 TMDB / IMDb id 换算，换算不了时提示并可在浏览器打开豆瓣页面（`SearchScreen`）。

| 项 | 实现 | 验证 |
|---|---|---|
| 下载管理 | `Vela.Data/Downloads/DownloadManager.cs`：原文件用 HTTP Range 断点续传（`.part`）；转码 HLS 取第一条码流，按顺序下载初始化段与分片（已存在的跳过），写出引用本地文件的 `index.m3u8`，只接受带 `#EXT-X-ENDLIST` 的点播列表；同时下载 2 个，其余排队；暂停即取消传输并保留已下载部分；删除时 HLS 下载同时结束服务器转码 | `DownloadManagerTests` 5 个：完整下载、断线后失败再从断点续传（`Range: bytes=2000-`）、HLS 本地列表与分片、重启续跑、去 token |
| 记录不含 token | `DownloadRecord.SourcePath` 只存服务器相对地址（去掉 `api_key` / `ApiKey` 与服务器子路径），续传时经 `MediaServerClient.AbsoluteUrl` 按当前线路与 token 拼回；HLS 列表里的分片地址同样经 client 补 token | 测试断言 `downloads.json` 与本地列表中没有 token |
| 下载选项 | 详情页「下载」按钮（可播放条目，字形随状态变化）：画质（各画质已有记录的状态）、限定码率时选音轨、预计大小 / 可用空间 / 剩余或超出；同画质已有未失败下载或空间不足时不能开始。下载按 mpv 能力选流 | 未实机 |
| 整季批量 | 剧集页季选择旁「下载本季」：画质、音轨语言（按语言而非序号）、单集勾选（默认未看且未下载）、全选、合计大小；逐集选流入队，失败的列出原因且对话框不关闭 | 未实机 |
| 下载页 | 侧边栏「下载」标签：进度、失败原因、暂停 / 继续 / 删除（确认）、全部暂停 / 全部继续；进度刷新只更新进度条与文字，不重建列表 | 未实机 |
| 离线 | 无网络时首页改为说明 + 已完成的下载，点按以本地地址交播放器（不上报进度）；网络恢复后回到正常首页 | 未实机 |

与 macOS 的差异：

- 没有系统后台下载：应用退出即中断，下次启动时自动续跑（macOS 由系统后台会话继续，被终止时标记失败）。同一地址失败后重试也从断点续传。
- HLS 下载为分片 + 本地列表（macOS 为系统的 `.movpkg`），离线由 mpv 播放。

W9 未做：下载完成的系统通知（未打包应用注册通知激活会在点按时启动第二个实例，需先处理单实例）；无网络时隐藏依赖服务器的侧边栏项（目前只有首页回退）。

验证：构建 0 警告 0 错误，237 个测试通过。**下载与离线播放没有实机验证**：完成时用户正在用 Vela 播放视频，没有重新构建与启动；本地 `index.m3u8` 交给 mpv 播放的效果（mpv 是否按 HLS 处理本地列表）尚未确认。

### 播放器调整（2026-10-14，用户反馈）

- 播放器默认改为带标题栏的最大化窗口（原为全屏），F / F11 / 全屏按钮切换全屏。
- 控制块离底边抬高到 112 DIP，给画面底部约两行字幕让出位置；跳过片头按钮与下一集卡片相应上移。
- 音轨 / 字幕菜单与详情页的轨道选择改用中文说法（`MediaFormat.StreamTexts`）：主文字为中文语言名，没有语言标记的音轨用「编码 + 声道」（如「FLAC 立体声」）；右侧说明为片源自带的中文标题（如「GB/简体」）、格式、采样率与默认 / 外挂等标记。英文标题多为语言名，不再重复列出。
- 修正：菜单打开时按 Esc 会连同播放器一起关闭（播放器在隧道事件里先处理了按键）；现在有菜单或对话框时按键交给它们。
- 实机验证（真实 Emby）：最大化窗口与任务栏可见、字幕露在控制块下方、音轨显示「FLAC 立体声 · 48 kHz · 默认」、字幕说明显示「GB/简体 · ASS」等、Esc 只关菜单。字幕菜单的主文字被截图遮挡区域挡住，未目视核对（由单元测试覆盖）。

### 控制块拖动、实机补测、W6 与 W10 部分（2026-10-14）

| 项 | 实现 | 验证 |
|---|---|---|
| 控制块拖动（用户反馈） | 按住空白处拖动，偏移按内容区比例存为 `player.controls.offsetX/Y`（Windows 增项）；双击空白处或「更多 → 重置控制栏位置」复位；底边距取高度 17%（上限 140 DIP），给双语字幕让位；窄于 640 DIP 时隐藏上一集 / 下一集、播放信息、画质、倍速 | 实机：拖动不打断播放、重开播放器位置保留、双击复位且不触发全屏；小窗里按钮精简 |
| 置顶小窗 / 画中画 | 退出小窗时恢复进入前的最大化；从小窗进入画中画时先退出小窗 | 实机：小窗缩到右下角并置顶、退出后回到最大化；画中画进入与退出（菜单与 Ctrl+Alt+Shift+P）。**Ctrl+Alt+P 在这台电脑上被其他程序注册为全局热键**（用 `RegisterHotKey` 核对），按键到不了 Vela；菜单入口可用 |
| VR 转平面 | — | 实机：键盘选「180° 单眼」生效，拖动转视角，关闭后恢复。上次「VR 手动排布选不中」的原因见下 |
| 目录详情 | — | 实机（TMDB 已配置）：搜索出 TMDB 条目 → 目录详情（头图、原名、元数据、评分、简介、演职人员）→「在服务器中」精确匹配到库条目并可进入详情 |
| W6 渲染器 | mpv 默认 `vo=gpu-next,gpu`（gpu-next 不可用时 mpv 退回 gpu）与动态色调映射；设置可选「兼容 (gpu)」；高质量渲染器下向服务器声明支持杜比视界 | 实机：4K HEVC 杜比视界片源以 gpu-next + d3d11va 播放，颜色正常（无偏绿 / 偏紫） |
| W6 HDR 输出 | 显示器已开启 HDR 且设置为「自动」时 `target-colorspace-hint=yes`，否则映射为 SDR；播放信息显示渲染器、HDR 静态元数据（最大 / 最小亮度、MaxCLL / MaxFALL）与输出峰值 | 实机：元数据读出（1000 nit、MaxCLL 1001、MaxFALL 986），SDR 显示器上输出 bt.709 / gamma2.2。**HDR 输出未验证**（本机显示器未开 HDR） |
| W6 音频直通 | 设置开关：`audio-spdif=ac3,eac3,dts,dts-hd,truehd`，默认关闭 | **未验证**（没有接收器） |
| W6 本机能力 | `PlaybackCapabilityProbe`：`CodecQuery` 查系统 HEVC / AV1 解码器（决定系统内核选流），`DisplayInformation` 查显示器 HDR 状态；设置新增「本机能力」 | 实机：HDR 未开启、HEVC 与 AV1 解码器已安装、mpv 可用 |
| W10 主题 | 主窗口系统标题按钮按实际主题设置颜色（只设 `PreferredTheme` 时浅色主题下按钮仍是白色、看不见）；高对比时交还系统颜色；目录匹配的勾号改用系统成功色 | 实机：浅色主题下首页、发现、订阅、下载、设置正常，标题按钮可见；切回「跟随系统」恢复。**高对比未实机验证**（需要修改系统设置） |
| W10 发布 | `dotnet publish` 自包含 x64 Release（483 个文件、349 MB，含 libmpv）；默认语言改为 zh-CN，消除 PRI257 警告 | 发布版启动正常（窗口建立、无崩溃日志）；`Collect-DependencyNotices.ps1` 收集 56 个包，缺口 4 项：mpv / FFmpeg 静态依赖与源码、SQLite 构建来源、运行时文件逐项核对、服务商标志使用条件——需人工完成后才能对外分发 |
| W10 文档 | README 的当前状态与发布 / 许可收集步骤 | — |

**播放器菜单项偶尔点不动**：测试中两次出现弹出菜单打开后，自动化发出的指针点击和悬停都到不了菜单项（没有悬停高亮），键盘操作同一菜单正常；同一会话里其他时候点击有效，主窗口的菜单始终正常。原因未查清（可能与测试工具注入的指针输入有关），上次「VR 手动排布选不中」是同一现象。需要用户用真实鼠标确认是否出现。

W10 未做：中英双语资源（界面文字全部写在代码里，抽成资源涉及全部页面，规模另行确认）、150% / 200% DPI 实机检查（需要修改系统缩放）、讲述人逐页走查。
