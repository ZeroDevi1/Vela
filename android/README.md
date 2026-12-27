<p align="center">
  <img src="docs/icon.png" alt="Vela" width="160">
</p>

<h1 align="center">Vela</h1>

<p align="center">
  面向 <strong>Jellyfin</strong>、<strong>Emby</strong> 和 <strong>Navidrome</strong> 的 Jetpack Compose 客户端。支持手机与电视，Navidrome 音乐目前面向手机端。
</p>

<p align="center">
  <a href="https://github.com/ZeroDevi1/Vela/releases">
    <img src="https://img.shields.io/github/v/release/ZeroDevi1/Vela?style=for-the-badge&logo=github&logoColor=white&label=GitHub%20Release" alt="GitHub Release">
  </a>
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/License-GPLv3-blue.svg?style=for-the-badge" alt="GPLv3">
  </a>
</p>

---

## 功能

### 播放

- 以 **MPV** 为主播放器，支持 HDR10 / HDR10+ / Dolby Vision，并显示 HDR 格式标记
- 设备与输出支持时，可直通 TrueHD、DTS-HD、Atmos
- 兼容设备上支持空间音频直通
- MPV 无法渲染时回退到 Media3 ExoPlayer
- 接入 Jellyfin FFmpeg 扩展，覆盖更多编码
- 播放内可选画质、音频转码策略。播放器按设备内存限制缓冲，手机端后台预取同时受预缓冲时长和磁盘容量约束
- 共享磁盘缓存首次创建时按设置和可用空间确定容量。调整后，重启应用可让新的容量上限完整生效
- 手机端预览解码器空闲 30 秒后释放，已生成的缩略图仍可用于快进快退
- 手势控制（进度、音量、亮度）、锁定模式、启动即最大化
- 存在 IntroDB / TheIntroDB 标记时可跳过片头
- 字幕样式与轨道处理
- Google Cast，以及界面内的远程播放控制

### Navidrome 音乐（手机）

- 在「服务器 → 添加服务器」选择 Navidrome。地址支持反代子路径，省略协议时默认使用 HTTPS。可用账号密码登录，支持 OpenSubsonic API 密钥的服务器也可用密钥登录。
- 从服务器列表进入对应账号的音乐首页，在曲库、我的、搜索和设置之间切换。支持分曲库浏览、播放歌单、收藏和逐行歌词。
- 复用手机端播放队列、迷你播放器及后台媒体控制。默认播放原始音频，解码遇到问题时可以在播放设置里尝试服务器 MP3 转码。

### 发现

- 首页焦点轮播支持 **应用内预告片** 自动播放（手机端最高 720p）
- 详情页提供预告片与花絮
- **为你推荐** 个性化推荐，以及已观看动态
- 基于 Wikidata 的奖项分类
- 沉浸式搜索：联想、实时结果、分类展示
- 收藏页，支持紧凑页头与查看全部

### Seerr

- 发现、搜索、推荐与详情
- 请求标记、请求额度与标题请求
- Seerr 详情页支持预告片

### 下载

- 离线下载：队列、暂停 / 继续 / 取消，以及持久化恢复
- **转码下载**，带画质选择
- 下载画质选择器中可选音轨
- 季与剧集批量下载，并估算占用空间
- 网络不可用时，导航会回退到已下载内容

### 电视

- 面向电视重做的界面，支持方向键与遥控器
- 电影感全幅详情页叠层
- 推荐区域沉浸式背景
- 键盘叠层搜索，结果以轮播呈现
- 焦点英雄卡片可展开，背景交叉淡入淡出

### 多服务器与连接

- 同时支持 Jellyfin 与 Emby，并自动解析访问地址
- 合并版本：在本地选择版本，无需改服务器
- **管理面板**：实时服务器信息、会话与活动日志

### 平台

| 平台 | 状态 |
|------|------|
| Android 手机 | 稳定 |
| Android 电视 | 稳定 |

---

## 截图

| 首页 | 详情 | 搜索 |
|:---:|:---:|:---:|
| ![首页](docs/screenshots/phone-home.jpg) | ![详情](docs/screenshots/phone-details.jpg) | ![搜索](docs/screenshots/phone-search.jpg) |

| 媒体库 | 设置 | 搜索结果 |
|:---:|:---:|:---:|
| ![媒体库](docs/screenshots/phone-library.jpg) | ![设置](docs/screenshots/phone-settings.jpg) | ![搜索结果](docs/screenshots/phone-search-results.jpg) |

---

## 技术栈

| 层级 | 技术 |
|------|------|
| 语言 | Kotlin 2.3、Coroutines、Flow |
| UI | Jetpack Compose + Material 3 |
| 依赖注入 | Hilt + KSP |
| 网络 | Ktor Client + OkHttp 5 |
| 图片 | Coil 3 |
| 播放器 | MPV（主）、Media3 ExoPlayer（回退） |
| 多平台 | Kotlin Multiplatform（Android） |

## 目录结构

```
phone/    手机端（Compose 界面、导航、播放器、设置）
tv/       电视端（DPAD、侧栏、电视流程）
data/     API、仓库、模型；多平台网络层
core/     共享播放器、偏好设置与工具
shared/   共享 UI 组件与图片基础设施
```

品牌资源在 [`branding/vela/`](branding/vela/)，README 使用的图标来自该目录的重绘成品。

---

## 开始使用

### 环境

- Android Studio（建议最新稳定版）
- JDK 17
- Android SDK（`compileSdk` 37，`targetSdk` 36，`minSdk` 27）

### 构建

```bash
# 手机
./gradlew :phone:assembleDebug

# 电视
./gradlew :tv:assembleDebug
```

本地签名安装（需已连接设备）：

```bash
./scripts/install-release.sh
```

APK 命名：`vela-{phone|tv}-{debug|release}-<version>[-<abi>].apk`

TV 只发布包含全部 ABI 的通用包（无 `-<abi>` 后缀），兼容 64 位芯片配 32 位系统的电视；手机仍按 ABI 拆分。

本地签名 release（需 `keystore.properties` 或环境变量 `VELA_STORE_FILE` / `VELA_STORE_PASSWORD` / `VELA_KEY_PASSWORD`）：

```bash
./gradlew :phone:assembleRelease
./gradlew :tv:assembleRelease
```

`keystore.properties` 放在仓库根目录（已 gitignore）：

```
storeFile=vela-release.keystore
storePassword=...
keyAlias=vela
keyPassword=...
```

预编译包见 [GitHub Releases](https://github.com/ZeroDevi1/Vela/releases)。

### 持续构建

每次向任意分支推送提交，`Build APK` workflow 都会构建手机和电视的 **Debug 与 Release** APK（共四个任务），仅上传 Artifact，不创建 GitHub Release；也可在 Actions 页面手动运行。Release 使用现有的 R8 代码压缩与资源裁剪配置，CI 会检查它不含 debuggable 标志。

下载方式：进入仓库 **Actions → Build APK → 对应运行记录 → Artifacts**。正式签名成功时，选择 `vela-phone-release-<commit SHA>` 或 `vela-tv-release-<commit SHA>`；调试包名称包含 `debug`。产物保留 14 天。

默认分支（当前为 `main`）的 Release 构建复用下文的三个 `VELA_*` 签名 Secrets，生成可安装、签名经校验的 APK。其他分支或未配置 Secrets 时仍编译 Release，但 Artifact 和 APK 名称都会包含 `unsigned`；**未签名 APK 不能直接安装，需要用自己的正式密钥签名**。只配置部分 Secrets 或签名验证失败时，任务会明确失败，不会静默改用调试签名。

Debug APK 使用 CI 自动生成的调试签名，不能覆盖安装正式签名的 Release 版本，不同 CI 运行的签名也可能不同；请勿为了升级而直接卸载旧版，卸载会清除本地应用数据。应使用与已安装版本相同的正式签名，且版本序号不能回退。

### 发布

推送与根目录 `build.gradle` 里 `appVersionName` 一致的 `v*` tag（例如当前为 `1.3.16` 则打 `v1.3.16`），或在 Actions 里手动跑 `Release` workflow。CI 会构建已签名 phone / tv APK 并创建 GitHub Release。tag 与 `appVersionName` 不一致会直接失败，缺少签名 secret 也不会产出 unsigned 正式包。

发版前在 [`docs/release-notes.md`](docs/release-notes.md) 增加与版本号对应的 `## x.y.z` 章节，写成面向用户的更新说明（一句简介 + 要点列表），不要贴 commit changelog。CI 用该章节作为 Release 正文，标题为 `Vela v{version}`。缺少对应章节、或内容不像更新说明时，发版会在构建 APK 之前失败。

仓库 Settings → Secrets and variables → Actions 需要：

| Secret | 用途 |
|--------|------|
| `VELA_STORE_FILE_BASE64` | release keystore 的 base64 |
| `VELA_STORE_PASSWORD` | keystore 密码 |
| `VELA_KEY_PASSWORD` | key 密码 |

```bash
# 先把 build.gradle 的 appVersionName / appVersionCode 改到目标版本
# 并在 docs/release-notes.md 顶部增加 ## x.y.z 更新说明，再提交
git tag v1.3.16
git push origin v1.3.16
```

应用内：关于页可检查 GitHub Release，按类型（手机/电视）和架构选择 APK，下载默认自动测速选择最快的 CDN 节点，失败自动换节点并回退直连。

---

## 参与贡献

欢迎提交 Issue 与 Pull Request。较大的功能建议先开 Issue，对齐范围后再动手。

---

## 隐私

隐私说明见 [PRIVACY](PRIVACY)。

## 起源与致谢

本仓库在 [JellyCine](https://github.com/sureshfizzy/JellyCine) 的基础上继续修改与开发，原作者为 [sureshfizzy](https://github.com/sureshfizzy)。感谢原项目作者与各位贡献者打下的基础。

## 许可证

本项目采用 [GNU General Public License v3.0](LICENSE)。
