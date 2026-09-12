# Jellyfin 集成检查与播放器调整

检查日期：2026-09-12。对照当前 Windows 源码与本地 JellyCine Android/common 实现（`46ebde8`），属于源码差异检查；没有对 JellyCine 做完整运行验收，也没有据此恢复原来的全量功能移植任务。本次修改限于服务器列表、播放器界面与交互，下列网络协议问题尚未修复。

> 后续状态：恢复平台开发后，本文列出的取流认证、视频转换、用户状态写回与默认轨道缺口已陆续接入，并增加播放中画质/轨道切换。本文下方保留最初问题证据；当前实现和仍未验收的边界以 [开发交接记录](2026-09-11-paused-handoff.md) 为准。

## 已完成的界面调整

- 服务器节点使用服务器图标、名称和账号两层信息，去除重复服务类型及常驻省略号按钮；编辑与移除保留在右键菜单。
- 参考 [IINA](https://iina.io/) 与 [Infuse 播放控制](https://support.firecore.com/hc/en-us/articles/215090987-Playback-Controls) 的交互方向：画面占满播放器内容区，标题和半透明控制栏覆盖其上，播放时无操作约 3 秒后隐藏；暂停、菜单、错误及键盘操作时保留。
- 主控制栏保留进度、音轨字幕、音量、前后跳转、播放、下一集和全屏；速度、章节、字幕调整等放入设置菜单，播放信息改为可关闭的独立面板。
- 支持空格暂停、左右键跳转 10 秒、F 全屏、Esc 退出、双击画面切换全屏。单击画面唤出控制层并恢复视频快捷键焦点；滑块等控件保留自身按键语义。

## 按优先级排列的集成问题

### 1. 高：取流鉴权仍依赖旧参数

Windows 的视频静态流和兼容音频 URL 均硬编码 `api_key`，外部字幕也是如此。JSON API 已携带 `Authorization`，因此可能出现浏览正常、实际取流返回 401 的分离故障。

证据：[Windows 取流](../../src/Vela.Infrastructure/MediaServerClient.Playback.cs)、[外部字幕](../../src/Vela.Infrastructure/MediaServerClient.Subtitles.cs)；JellyCine 的 [ServerType.kt](../../../JellyCine/data/src/commonMain/com/vela/data/network/ServerType.kt) 已明确区分 Jellyfin `ApiKey` 与 Emby `api_key`，并有 [兼容测试](../../../JellyCine/data/src/commonTest/kotlin/com/vela/data/api/Jellyfin12CompatibilityTest.kt)。

触发条件是服务端关闭 legacy authorization；不能据此断言所有已部署版本都会失败。[Jellyfin PR #13306](https://github.com/jellyfin/jellyfin/pull/13306) 引入兼容开关，[PR #15559](https://github.com/jellyfin/jellyfin/pull/15559) 将默认关闭纳入 10.12 方向。当前连接服务器的版本和该开关未验证。本次真实视频播放成功不覆盖此条件。

建议先统一服务类型对应的 token 参数并覆盖视频、音频和字幕；保留外部 STRM/重定向不转发固定服务器认证头的边界。

### 2. 高：视频只走直放，协商结果未完整落地

[GetPlaybackOfferAsync](../../src/Vela.Infrastructure/MediaServerClient.Playback.cs) 对普通视频关闭转码，未读取 `SupportsDirectStream`、`TranscodingUrl`；[主窗口](../../src/Vela.App/MainWindow.xaml.cs) 与 [切集流程](../../src/Vela.App/PlayerWindow.Queue.cs) 会拒绝普通文件的非直放源及 `RequiresOpening` 源。只有单独的 MP3 音频兼容路径。因此服务端仅允许 remux、视频音轨需要转码、网络限码率或直播打开时，不能形成完整播放链路。

JellyCine 的 [MediaRepository.getPlaybackRequest](../../../JellyCine/data/src/androidMain/com/vela/data/repository/MediaRepository.kt) 接受码率、分辨率、音轨、字幕和媒体源，并交由 URL builder 构造请求；[PlayerViewModel](../../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/player/PlayerViewModel.kt) 区分播放方式。建议从 DirectPlay / DirectStream / Transcode 的明确模型及上报方式开始，串联转码会话清理，再逐项接入；不应简单将转码开关设为 true。

### 3. 中：未应用服务器默认音轨与字幕选择

Windows 协商未解析 `DefaultAudioStreamIndex` / `DefaultSubtitleStreamIndex`，主要依靠 MPV 自动选择和手动切轨；外部字幕只提取 SRT、ASS、SSA、VTT 类文字字幕。用户在 Jellyfin 中设置的默认语言、强制字幕及关闭字幕偏好没有完整进入播放器。

对照 [JellyCine PlayerViewModel](../../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/player/PlayerViewModel.kt) 中默认索引读取与字幕选择流程。建议将服务端轨道索引映射到实际 MPV 轨道，并尊重显式关闭字幕；不要直接把服务端 index 当 MPV sid。此处不代表内封 PGS 等字幕完全不受支持，现有容器字幕路径已声明 Embed。

### 4. 中：用户操作写回缺口

Windows 有收藏列表及已看状态展示，但未实现收藏/取消收藏、标记已看/未看等写接口。详情中的状态文字不能替代操作。JellyCine 的 [MediaRepository](../../../JellyCine/data/src/androidMain/com/vela/data/repository/MediaRepository.kt) 已有 `setFavoriteStatus` 和 `setPlayedStatus`，调用服务端后检查响应。

建议增加明确的详情操作，成功后同步详情、收藏和相关首页数据；失败可见且保持原状态。播放进度上报已存在，不应将这项缺口表述为“完全没有用户状态同步”。

### 5. 中：首页分组只展示有限预览（Latest 分库已修复）

2026-09-12 Web UI 对齐后，[GetLatestItemsAsync](../../src/Vela.Infrastructure/MediaServerClient.Home.cs) 使用服务端 Latest API，以 `ParentId` 限定每个库、`GroupItems=true` 保留系列/专辑聚合，各库最多 16 项。首页现按可见库分别展示，标题可进入对应库；不再用 Movie/Episode 的通用 DateCreated 查询替代 Latest。左右按钮仍只切换已取得的预览，不代表服务端分页。

继续观看仍最多 12 项，尚无完整续播列表入口。此前“最近添加未按媒体库分组”的问题已修复；首页预览数量限制仍保留，完整库可通过标题或侧栏浏览。

### 6. 中：失败的开始/停止上报没有恢复机制

现有 [PlaybackReportState](../../src/Vela.Domain/PlaybackReportState.cs) 管理串行的 Playing / Progress / Stopped 尝试，正常进度约每 5 秒发送，切集与关闭有停止去重；[播放器](../../src/Vela.App/PlayerWindow.xaml.cs) 会显示并记录同步失败。但是状态记录的是“已尝试”，失败后不会重新发送开始/停止，关闭时断网可能丢失最后位置。

建议单独设计网络恢复与会话确认，不把所有 POST 无条件重试；至少明确最终进度未确认的可见状态。实际断网、重连、EOF 与连续切集组合尚未验收。

### 7. 低：登录便利性未齐全

Windows 目前是用户名密码登录；JellyCine 的 [AuthRepository](../../../JellyCine/data/src/androidMain/com/vela/data/repository/AuthRepository.kt) 已有 `initiateQuickConnect` 等流程。Quick Connect 属于可补齐的体验功能，优先级低于取流与用户状态正确性。

## 验证范围

- 最新源码 `dotnet build src/Vela.App/Vela.App.csproj -p:Platform=x64 --no-restore` 成功，零警告零错误；未恢复已删除的测试项目。
- 已用原生窗口及现有 Jellyfin 账号检查服务器节点、账号右键菜单、真实单集续播、暂停、控制层自动隐藏、窗口/全屏画面与 F/Esc 快捷键；播放信息能独立打开并关闭，字幕调整打开后原设置菜单已关闭。
- 尚未覆盖浅色/高对比度、触摸、极窄窗口完整交互、所有字幕格式、音乐全部菜单、10.12 非 legacy 环境、断网恢复以及 HDR/DV 显示器输出。
- 检查使用源码 Debug 程序，`artifacts/Vela-win-x64` 旧运行包未更新；未提交、推送或发布。
