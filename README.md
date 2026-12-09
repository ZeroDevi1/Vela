# Vela

面向 **Jellyfin**、**Emby** 与 **Navidrome** 的全平台原生媒体客户端集合，统一采用 **GPLv3** 开源协议。

各平台使用对应原生技术栈开发，以获得最佳播放能力、系统集成与交互体验，同时通过本仓库的 [`specs/`](specs/) 规范与功能矩阵保持跨端体验一致。

## 仓库结构

| 目录 | 平台 | 技术栈 | 说明 |
| :--- | :--- | :--- | :--- |
| [`android/`](android/) | Android 手机 / 平板 / Android TV | Kotlin、Jetpack Compose、Gradle | 包含 `:phone`、`:tv`、`:shared`、`:data`、`:core` 模块，详见 [`android/README.md`](android/README.md) |
| [`apple/`](apple/) | iOS / iPadOS / macOS | Swift 6、SwiftUI、AVPlayer / KSPlayer | 适配 iOS / iPadOS / macOS 27 与 Liquid Glass，详见 [`apple/README.md`](apple/README.md) |
| [`windows/`](windows/) | Windows 11 x64 | C#、.NET 10、WinUI 3、libmpv | 遵循 Fluent / WinUI 3 规范，详见 [`windows/README.md`](windows/README.md) |
| [`Casks/`](Casks/) | macOS | Homebrew Cask | 本仓库内置 Homebrew Tap（`Casks/vela.rb`），由正式发版 CI 自动更新 |
| [`bucket/`](bucket/) | Windows 11 x64 | Scoop Bucket | 本仓库内置 Scoop Bucket（`bucket/vela.json`），由正式发版 CI 自动更新 |
| [`specs/`](specs/) | 全平台共用 | Markdown | 跨端功能规格、交互约定与功能对齐矩阵 |

## 下载、安装与更新

各平台完整安装包（Android APK、iOS / iPadOS IPA、macOS DMG、Windows EXE / MSI / 便携版 ZIP）均可在 [GitHub Releases](https://github.com/ZeroDevi1/Vela/releases) 直接下载。macOS 与 Windows 亦支持通过包管理器安装和更新。

### macOS（Homebrew）

要求 macOS 27 及以上版本（Apple Silicon / Intel 通用二进制）：

```bash
# 添加仓库源并下载安装
brew tap zerodevi1/vela https://github.com/ZeroDevi1/Vela
brew install --cask zerodevi1/vela/vela

# 更新到最新版本
brew update
brew upgrade --cask zerodevi1/vela/vela

# 卸载（如需同时清理本地配置与缓存，可追加 --zap）
brew uninstall --cask vela
```

> 应用采用 ad-hoc 签名、未公证。首次启动若被 macOS Gatekeeper 拦截，可在「系统设置 → 隐私与安全性」点击「仍要打开」，或执行：
>
> ```bash
> xattr -dr com.apple.quarantine /Applications/Vela.app
> ```

### Windows（Scoop）

要求 Windows 11 x64（安装便携版，自动创建开始菜单快捷方式 `Vela` 与命令行入口 `vela`）：

```powershell
# 添加软件源并下载安装
scoop bucket add vela https://github.com/ZeroDevi1/Vela
scoop install vela/vela

# 更新到最新版本
scoop update
scoop update vela

# 卸载
scoop uninstall vela
```

> 用户数据与凭据保存在 `%LOCALAPPDATA%\Vela`，通过 Scoop 更新或卸载均不会删除。程序未做商业代码签名，首次运行若弹出 Windows SmartScreen 提示，点击「更多信息 → 仍要运行」即可。

## 本地开发快速入口

### Android / TV

```bash
cd android
./gradlew :phone:assembleDebug
```

> 本机签名与 SDK 配置（`local.properties`、`keystore.properties`、`vela-release.keystore`）均放在 `android/` 目录下且已被 `.gitignore` 忽略。

### Apple (iOS / iPadOS / macOS)

首次构建前需拉取未入库的播放器本地依赖包：

```bash
cd apple
./scripts/fetch-ksplayer.sh
open Vela.xcodeproj
```

### Windows

要求 Windows 11 x64 与 `.NET SDK 10.0.401`，首次构建前拉取锁定版本的 libmpv：

```powershell
cd windows
pwsh -NoProfile -File scripts/Prepare-M1.ps1
dotnet restore Vela.slnx -p:Platform=x64 --locked-mode
dotnet build Vela.slnx -c Release -p:Platform=x64 --no-restore
```

## 发布与版本标签约定

为了避免多端独立发版冲突，GitHub Releases 统一使用**平台前缀 Tag** 触发对应 CI：

- **Android / TV**：`android-v<版本号>`（例如 `android-v1.3.34`，需与 `android/build.gradle` 中的 `appVersionName` 一致）
- **Apple (iOS / iPadOS / macOS)**：`apple-v<版本号>`（例如 `apple-v1.3.38`）
- **Windows**：`windows-v<版本号>`（例如 `windows-v0.1.0`）

CI 工作流按目录路径（`paths`）隔离：修改某一端目录仅触发对应端构建。推送正式版 `apple-v*` / `windows-v*` 标签后，发布工作流会自动将最新版本号与 SHA256 同步至 [`Casks/vela.rb`](Casks/vela.rb) 与 [`bucket/vela.json`](bucket/vela.json)。

## 许可证

本项目整体遵循 [GNU General Public License v3.0](LICENSE)。
