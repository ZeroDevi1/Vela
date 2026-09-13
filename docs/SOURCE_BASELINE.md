# 源项目基线与证据索引

盘点日期：2026-09-10。本文记录当前读取到的事实；新阶段开始时检查源提交变化，并先更新功能差异。

2026-09-13 用户再次明确以 `C:\Projects\CursorProjects\JellyCine` 的实际 Android 功能为对齐基准，同时保持 Windows UI 美观。当前源 HEAD 为 `46ebde8bff42551db38c2b691c48432381334bfa`；下表保留早期盘点快照。本次已重新读取下载模型、下载偏好、下载仓库、画质选择器和 `TranscodeProfiles`，这些被核对文件无本地修改；其余模块仍需进入实现时逐项检查，不能将当前下载核对视为全仓新基线审计完成。

下载对齐发现：原文件加 29 个转换档位、源高度/码率过滤、带音频预算的容量估算；默认应用存储，可选用户目录；取消走本地删除流程，另有季/多集批量、空间不足提示、断网离线入口和通知。Windows 当前已补齐画质与估算，其他差异继续追踪在下载集成记录中。

## 基线

| 项目 | 结果 |
| --- | --- |
| 源路径 | `C:\Projects\CursorProjects\JellyCine` |
| 实际品牌 / 根项目名 | Vela；README 说明其来自 JellyCine 分支 |
| 分支 / HEAD | `main` / `14fadb61a9b590e21dbe48fd19c5faf56ff5a070` |
| 源声明版本 | `build.gradle`：`1.2.3` / versionCode `8` |
| 源工作区 | 无已跟踪文件修改；有未跟踪 `.cortexkit/`、`gradle/gradle-daemon-jvm.properties`，不作为产品功能基线 |
| 源模块 | `phone`、`tv`、`shared`、`data`、`core`；另有未纳入根 Gradle include 的 `iosApp` 目录 |
| 目标路径 | `C:\Projects\CursorProjects\Vela For Windows`；本轮开始为空 Git 仓库 |
| 本轮检查 | CodeGraph 定位，源码/导航/API/偏好/测试文件与开发文档静态核对；官方 Windows 技术资料及 NuGet 版本核对 |
| 本轮未做 | Android 构建、设备操作、真实账号登录、播放联调、服务器写入、Windows 工程构建 |

“代码存在”仅表示能定位到入口和相关实现，不代表覆盖每条分支，也不继承旧文档的构建或实机验收结论。进入具体模块前，仍需沿调用链核对默认值、权限与失败行为。

## 证据索引

以下链接假设两个仓库仍为同级目录。`Sxx` 是功能对照表的来源编号；链接指向原始代码，不复制源码或凭据。

### S01

导航：[AppHomeContainer.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/home/AppHomeContainer.kt)、[AppNavigation.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/navigation/AppNavigation.kt)、[DashboardContainer.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/DashboardContainer.kt)。应用级服务器/发现/订阅/聚合/设置，与服务器内部导航分层；另有音乐、书籍、演员、下载、设置、管理入口。

### S02

账号与线路：[AuthRepository.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/AuthRepository.kt)、[AuthScreenViewModel.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/auth/AuthScreenViewModel.kt)、[ServerConfigScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/settings/ServerConfigScreen.kt)、[ServerLineRouting.kt](../../JellyCine/data/src/commonMain/com/vela/data/network/ServerLineRouting.kt)。含密码/Quick Connect 登录、独立账号记录、备注、线路、STRM 偏好、私密服务器与自动选路。

### S03

聚合：[FederatedMediaRepository.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/FederatedMediaRepository.kt)、[FederatedSearchViewModel.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/search/FederatedSearchViewModel.kt)、[FederatedViewScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/search/FederatedViewScreen.kt)、[FederatedSessionNavigator.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/search/FederatedSessionNavigator.kt)。私密服务器排除出聚合 eligible servers；跨服结果携带来源身份。

### S04

发现与目录：[CatalogRepository.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/CatalogRepository.kt)、[CatalogDiscoveryScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/catalog/CatalogDiscoveryScreen.kt)、[CatalogBrowseScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/catalog/CatalogBrowseScreen.kt)、[CatalogTitle.kt](../../JellyCine/data/src/commonMain/com/vela/data/model/CatalogTitle.kt)、[CatalogIdentity.kt](../../JellyCine/data/src/commonMain/com/vela/data/model/CatalogIdentity.kt)、[TmdbApi.kt](../../JellyCine/data/src/commonMain/com/vela/data/api/TmdbApi.kt)。

### S05

订阅：[SubscriptionRepository.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/SubscriptionRepository.kt)、[MoviePilotApi.kt](../../JellyCine/data/src/androidMain/com/vela/data/api/MoviePilotApi.kt)、[BangumiApi.kt](../../JellyCine/data/src/androidMain/com/vela/data/api/BangumiApi.kt)、[CalendarScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/catalog/CalendarScreen.kt)。

### S06

Trakt：[TraktRepository.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/TraktRepository.kt)、[TraktApi.kt](../../JellyCine/data/src/androidMain/com/vela/data/api/TraktApi.kt)、[TraktConnectionViewModel.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/catalog/TraktConnectionViewModel.kt)。

### S07

媒体服务协议：[JellyfinApi.kt](../../JellyCine/data/src/commonMain/com/vela/data/api/JellyfinApi.kt)、[MediaServerApiClient.kt](../../JellyCine/data/src/commonMain/com/vela/data/api/MediaServerApiClient.kt)、[MediaRepository.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/MediaRepository.kt)、[PlaybackDeviceProfileFactory.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/PlaybackDeviceProfileFactory.kt)。

### S08

浏览：首页 [Dashboard.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/home/Dashboard.kt)、[MyMedia.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/media/MyMedia.kt)、[LibraryBrowse.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/media/LibraryBrowse.kt)、[Favorites.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/favorites/Favorites.kt)、[Discover.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/media/Discover.kt)、[Awards.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/media/Awards.kt)。这里的 Discover 是服务器推荐，与应用级目录发现不同。

### S09

详情：[SeasonDetailScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/detail/SeasonDetailScreen.kt)、[SeasonEpisodes.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/detail/SeasonEpisodes.kt)、[AdditionalParts.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/detail/AdditionalParts.kt)、[TrailersExtras.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/detail/TrailersExtras.kt)、[CatalogNavigationHost.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/catalog/CatalogNavigationHost.kt)。电影、剧集、演员等详情入口还见 S01。

### S10

条目操作：[ItemOverflowMenu.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/media/ItemOverflowMenu.kt)。包括收藏、已看、新建/加入歌单或合集、原文件下载；管理员可删除、识别/移除识别、刷新元数据、扫描条目与锁定元数据。识别入口当前调用刷新策略，不应扩写为尚不存在的手工刮削器。

### S11

视频播放：[PlayerViewModel.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/player/PlayerViewModel.kt)、[PlaybackSessionContext.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/player/PlaybackSessionContext.kt)、[PlayerPlaybackReporter.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/player/PlayerPlaybackReporter.kt)、[MpvPlayerController.kt](../../JellyCine/phone/src/main/java/com/vela/app/player/mpv/MpvPlayerController.kt)、[MpvVideoSurface.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/player/MpvVideoSurface.kt)。

### S12

播放偏好与渲染：[PlayerPreferences.kt](../../JellyCine/core/src/main/java/com/vela/player/preferences/PlayerPreferences.kt)、[PlayerSettingsScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/settings/PlayerSettingsScreen.kt)、[DolbyVisionMpv.kt](../../JellyCine/phone/src/main/java/com/vela/app/player/mpv/DolbyVisionMpv.kt)、[HevcHwdecColor.kt](../../JellyCine/phone/src/main/java/com/vela/app/player/mpv/HevcHwdecColor.kt)、[VrFlattenFilter.kt](../../JellyCine/phone/src/main/java/com/vela/app/player/vr/VrFlattenFilter.kt)。

### S13

字幕/操控：[TrackSelectionDialogs.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/player/TrackSelectionDialogs.kt)、[SubtitleAdjustSheets.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/player/SubtitleAdjustSheets.kt)、[VideoWidthAdjustOverlay.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/player/VideoWidthAdjustOverlay.kt)、[PlayerGestureLayer.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/player/PlayerGestureLayer.kt)、[IntroDbClient.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/IntroDbClient.kt)、[TheIntroDbClient.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/TheIntroDbClient.kt)。

### S14

下载：[DownloadRepository.kt](../../JellyCine/phone/src/main/java/com/vela/app/download/DownloadRepository.kt)、[DownloadsScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/settings/DownloadsScreen.kt)、[DownloadModels.kt](../../JellyCine/data/src/commonMain/com/vela/data/model/DownloadModels.kt)、[DownloadStorage.kt](../../JellyCine/data/src/androidMain/com/vela/data/download/DownloadStorage.kt)、[DownloadPreferences.kt](../../JellyCine/data/src/androidMain/com/vela/data/preferences/DownloadPreferences.kt)。源暂停行为存在，但模型使用 QUEUED 配合消息表示；Windows 应使用明确状态，不依赖翻译文本判断。

### S15

音乐/书库浏览：[MediaLibraryScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/library/MediaLibraryScreen.kt)、[MediaLibraryModels.kt](../../JellyCine/data/src/commonMain/com/vela/data/model/MediaLibraryModels.kt)、[LibraryMediaSession.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/LibraryMediaSession.kt)。

### S16

音乐：[MusicPlayback.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/music/MusicPlayback.kt)、[MusicPlayerScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/music/MusicPlayerScreen.kt)、[ActivePlayback.kt](../../JellyCine/phone/src/main/java/com/vela/app/playback/ActivePlayback.kt)、[PlaybackMediaSession.kt](../../JellyCine/phone/src/main/java/com/vela/app/playback/PlaybackMediaSession.kt)。

### S17

阅读：[BookReaderScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/books/BookReaderScreen.kt)、[BookArchive.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/books/BookArchive.kt)、[RemoteComicArchive.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/books/RemoteComicArchive.kt)、[BookRangeSource.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/BookRangeSource.kt)。

### S18

投屏：[CastController.kt](../../JellyCine/phone/src/main/java/com/vela/app/cast/CastController.kt)、[CastPlaybackSupport.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/cast/CastPlaybackSupport.kt)、[CastingDisplayScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/cast/CastingDisplayScreen.kt)。使用 Google Cast；发现、连接、投递、暂停、定位、停止与断开均有入口。

### S19

Seerr / Discord：[SeerrRepository.kt](../../JellyCine/data/src/androidMain/com/vela/data/repository/SeerrRepository.kt)、[SeerrApiClient.kt](../../JellyCine/data/src/commonMain/com/vela/data/api/SeerrApiClient.kt)、[SeerrDetail.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/detail/SeerrDetail.kt)、[DiscordRpcManager.kt](../../JellyCine/core/src/main/java/com/vela/player/discord/DiscordRpcManager.kt)、[ConnectionsSettingsScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/settings/ConnectionsSettingsScreen.kt)。

### S20

管理面板：[ServerInfoViewModel.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/admin/ServerInfoViewModel.kt)、[ServerInfoScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/admin/ServerInfoScreen.kt)。服务器信息、会话与活动日志；当前代码的会话/活动轮询间隔分别为 3 秒/5 秒。不能因看到会话列表就推断存在任意远程控制命令。

### S21

网络与凭据：[NetworkPreferences.kt](../../JellyCine/data/src/androidMain/com/vela/data/preferences/NetworkPreferences.kt)、[SecureSessionStore.kt](../../JellyCine/data/src/androidMain/com/vela/data/security/SecureSessionStore.kt)、[TmdbRequestCache.kt](../../JellyCine/data/src/commonMain/com/vela/data/api/TmdbRequestCache.kt)、[tmdb-network.md](../../JellyCine/docs/tmdb-network.md)。

### S22

设置与资源：[Settings.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/settings/Settings.kt)、[InterfaceSettingsScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/settings/InterfaceSettingsScreen.kt)、[CacheSettingsScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/settings/CacheSettingsScreen.kt)、[locales_config.xml](../../JellyCine/shared/src/androidMain/res/xml/locales_config.xml)。共享资源目录存在 26 份 `strings.xml`（包含默认资源），不代表每种语言所有新增文案均已翻译。

### S23

更新与来源：[AppUpdateRepository.kt](../../JellyCine/data/src/androidMain/com/vela/data/update/AppUpdateRepository.kt)、[AboutScreen.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/screens/dashboard/settings/AboutScreen.kt)、[release.yml](../../JellyCine/.github/workflows/release.yml)、[LICENSE](../../JellyCine/LICENSE)、[PRIVACY](../../JellyCine/PRIVACY)、[品牌说明](../../JellyCine/branding/vela/README.md)。源许可证为 GPLv3；Windows 发布阶段需要保留来源和对应依赖的许可材料。本轮不复制签名密钥、本地配置或第三方 SDK 二进制。

### S24

电视：[AppNavigation.kt](../../JellyCine/tv/src/main/java/com/vela/app/ui/navigation/AppNavigation.kt)、[TvDashboardFocus.kt](../../JellyCine/tv/src/main/java/com/vela/app/ui/screens/dashboard/TvDashboardFocus.kt)、[TvSidebarRail.kt](../../JellyCine/tv/src/main/java/com/vela/app/ui/screens/dashboard/TvSidebarRail.kt)、[ControlsOverlay.kt](../../JellyCine/tv/src/main/java/com/vela/app/ui/screens/player/ControlsOverlay.kt)。业务能力合并进 Windows，方向键/焦点能力用 Windows 键盘与可访问性实现；不新增独立 TV 安装包。

### S25

目标回归参考：[CatalogContractsTest.kt](../../JellyCine/phone/src/test/java/com/vela/app/catalog/CatalogContractsTest.kt)、[CatalogExpansionTest.kt](../../JellyCine/phone/src/test/java/com/vela/app/catalog/CatalogExpansionTest.kt)、[Jellyfin12CompatibilityTest.kt](../../JellyCine/data/src/commonTest/kotlin/com/vela/data/api/Jellyfin12CompatibilityTest.kt)、[ServerLineRoutingTest.kt](../../JellyCine/phone/src/test/java/com/vela/app/ui/screens/dashboard/settings/ServerLineRoutingTest.kt)、[RemoteComicArchiveTest.kt](../../JellyCine/phone/src/test/java/com/vela/app/ui/screens/books/RemoteComicArchiveTest.kt)、[BookRangeSourceTest.kt](../../JellyCine/data/src/androidHostTest/kotlin/com/vela/data/repository/BookRangeSourceTest.kt)。仅参考用例契约，未在本轮运行。

### S26

历史开发记录：[README](../../JellyCine/README.md)、[TODO](../../JellyCine/TODO.md)、[TODO.archive](../../JellyCine/TODO.archive.md)、[领域术语](../../JellyCine/CONTEXT.md)、[P1/P2 验收](../../JellyCine/docs/p1-p2-testing.md)、[音乐与书籍](../../JellyCine/docs/books-and-music.md)、[Jellyfin 12 兼容](../../JellyCine/docs/jellyfin-12-compatibility.md)。旧记录的“勾选”与真实联调结果分别处理。

### S27

内联预告片：[InlineTrailerPlayer.kt](../../JellyCine/phone/src/main/java/com/vela/app/ui/components/common/InlineTrailerPlayer.kt)、[RemoteTrailerUrl.kt](../../JellyCine/core/src/main/java/com/vela/player/core/RemoteTrailerUrl.kt)。与 S09 详情预告片分别覆盖自动预览与主动播放；Windows 端需要验证合法可用来源及播放失败展示。

## 需要保留的差异与不确定性

1. 源 `CONTEXT.md` 将账号概括为服务器与用户，实际保存使用独立记录 ID，最新发布记录还要求重复添加不自动合并。Windows 持久化以独立账号 ID 为主键，服务器实例 ID / 用户 ID 用于关联与校验。
2. 源 TODO 中发现 Awards 横幅、海报豆瓣/库内/订阅徽章、全季历史日程、订阅暂停/恢复仍未完成。不要与已存在的服务器奖项浏览混为一项。
3. 音乐/书籍及部分订阅扩展有代码与历史编译记录，但真实服务器/设备验收仍有待办；Windows 不能沿用“已验收”状态。
4. MPV 的 Android 解码策略、Media3、Google Cast Android SDK、Discord AAR 不能直接用于 Windows。应移植功能契约并验证 Windows 适配器。
5. 1:1 不移植已发现的实现缺陷，例如管理员轮询吞错、用暂停消息代替状态枚举；Windows 保留行为目标并显式报告失败。
6. 本轮没有得到真实媒体服务器、MoviePilot、Seerr、Trakt、Cast 设备与 HDR/音频输出链路的验收环境，不猜测账号、凭据或可用能力。
