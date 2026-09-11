# Vela for Windows

面向 Jellyfin 与 Emby 的 Windows 媒体客户端，延续本地 Vela 分支的业务概念。这里仅定义领域术语，技术方案见开发文档。

## Language

**Saved Server（服务器账号）**：
用户保存的一份媒体服务器登录身份，包含服务器与用户的关联。同名服务器、同名用户以及重复添加的登录记录不能仅凭显示名称自动合并。
_Avoid_: 仅用 URL 表示的账号、连接配置

**Note（备注）**：
用户为服务器账号设置的可选显示别名；存在时优先于服务器报告名称展示。
_Avoid_: 用户昵称、服务器真实名称

**Line（线路）**：
同一服务器账号的一个访问地址，例如内网、公网或备用地址。增加线路不会创建新账号，也不改变该账号的用户身份。
_Avoid_: 新服务器、搜索源

**Active Line（活动线路）**：
某个服务器账号当前用于访问媒体服务的线路。
_Avoid_: 全局共享地址

**Library Item（库内条目）**：
特定服务器内的媒体资源，观看状态还属于特定用户。同名或同编号的跨服条目不天然等价。
_Avoid_: 目录作品、可跨服复用的条目 ID

**Catalog Title（目录作品）**：
来自 TMDB 或豆瓣的电影、剧集身份，可以对应零个、一个或多个库内条目。
_Avoid_: 可播放文件、Seerr 请求、库内条目

**Search Source（搜索源）**：
用户选择的查询来源，包括某个服务器账号、TMDB 或豆瓣。
_Avoid_: 线路、单一全局服务器

**Subscription（订阅）**：
用户关注的作品及播出更新关系；MoviePilot 订阅由其服务器管理，Bangumi 公共放送本身不表示用户已订阅。
_Avoid_: Jellyfin 收藏、已入库、待看列表

**MoviePilot Connection（MoviePilot 连接）**：
用于访问订阅与播出信息的可选 MoviePilot 服务连接。
_Avoid_: 媒体服务器账号、Seerr 连接

**Pending Update（待看更新）**：
订阅作品已在媒体库中存在且有明确未看状态的剧集。已经播出但尚未入库、状态未知的剧集不自动算作待看更新。
_Avoid_: 播出日程、下载完成状态

**Playback Session（播放会话）**：
一次绑定具体服务器账号、媒体资源与播放身份的播放过程。界面切换到其他服务器不改变既有会话的归属。
_Avoid_: 当前页面的全局活动账号

**STRM Original Path（STRM 原始地址播放）**：
按服务器账号启用的偏好，使符合条件的 STRM 资源使用其原始 HTTP(S) 地址播放。
_Avoid_: 所有直放、所有直传

**Trakt Scrobble（Trakt 播放同步）**：
向 Trakt 发送播放开始、暂停和停止事件，与媒体服务器自身的播放上报分别处理。
_Avoid_: 自动回写媒体库已看状态

**VR Flat Playback（VR 转平面）**：
将 VR、180、360 或鱼眼资源以左眼平面视窗观看，可调整视角和视野。
_Avoid_: 头显模式、立体双眼输出

**App Update（应用更新）**：
与当前 Windows 应用版本比较后的新版本及其发行说明。
_Avoid_: Android APK 更新、媒体库更新

**Update Asset（更新安装包）**：
与 Windows 应用更新关联、匹配目标 CPU 架构的安装文件。
_Avoid_: Phone/TV APK

**Download Mirror（下载镜像）**：
获取应用更新元数据与安装包时可配置的下载来源前缀。
_Avoid_: 媒体服务器线路、通用网络代理
