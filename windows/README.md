# Vela for Windows

Vela 的原生 Windows 客户端，使用 **C# / .NET 10 / WinUI 3 / Windows App SDK**。功能、设置项与操作流程以同仓的 [`../apple/`](../apple/)（macOS 版）为基线，界面遵循 Windows Fluent / WinUI 3 规范。

**当前状态（2026-12-07）：在完成 W0–W9 骨架的基础上，已按跨端统一规范（[`../specs/`](../specs/)）与 Apple 1.3.43 / Android 1.3.37 基线完成 S1–S4「既抽离又融合」对齐代码写入：Vela 品牌蓝强调色（默认）+ 可选跟随 Windows 系统强调色、首页「Vela 原创影院展台与即点即播操作坞」与氛围光晕、8 大统一分组设置与 7 个播放/媒体库子页（含媒体库 22 项配置、网络超时、图片缓存管理、GitHub Releases `windows-v*` 更新检查）、断网侧栏收拢、搜索范围切换与沉浸式随机推荐、播放器首帧竞态修复 + Fluent Acrylic Popover 面板 + 章节刻度 + 触屏手势 + 小窗贴角比例锁定、计费网络下载控制与单实例系统通知。上述 S1–S4 改动尚未在本机编译运行，且 HDR 输出、音频直通与离线下载仍待真实硬件与实机验收。**

## 安装与更新

可通过 [GitHub Releases](https://github.com/ZeroDevi1/Vela/releases)（标签前缀 `windows-v*`）直接下载 `.exe` / `.msi` / 便携版 `.zip`，或使用 **Scoop** 安装与更新（Windows 11 x64）：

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

Scoop 安装会自动创建开始菜单快捷方式 `Vela` 与命令行入口 `vela`。用户数据保存在 `%LOCALAPPDATA%\Vela`，更新与卸载均保留；程序未做商业代码签名，首次启动若弹出 SmartScreen 提示，点击「更多信息 → 仍要运行」。

## 播放缓存

mpv 播放网络视频时按预缓冲时长、片源码率和可用空间计算临时磁盘预算。在「播放信息」中可查看内核报告的临时文件大小。达到预算后，播放器停止追加文件，新数据进入有容量限制的内存缓冲。已写入的临时文件在关闭媒体时释放。本地文件不再额外写入这类缓存。

进度条保留已生成的预览图。使用本地抽帧时，预览解码器空闲 30 秒后释放，下次拖到未缓存的位置时重新打开。

## 阅读入口

| 文档 | 用途 |
| --- | --- |
| [macOS 对齐重做计划](docs/MACOS_PARITY_PLAN.md) | 目标架构、功能对照表、阶段计划、决策与风险；功能范围的唯一清单 |
| [Roadmap](ROADMAP.md) | 阶段状态 |
| [开发文档](docs/DEVELOPMENT.md) | 技术基线、数据与会话边界、平台适配方案（工程组织与播放架构待按计划 §2 改写） |
| [WinUI 3 UI/UX 规范](docs/UI_UX.md) | Fluent 规范、控件、键鼠 / 触摸、主题和可访问性（信息架构与快捷键待按计划改写） |
| [验证计划](docs/VALIDATION.md) | 自动化、真实服务、媒体硬件和发布验收 |
| [源项目基线](docs/SOURCE_BASELINE.md) | 源提交、证据索引、未完成功能与已知不确定性 |
| [领域词汇](CONTEXT.md) | 服务器账号、线路、目录作品、库内资源与订阅的含义 |
| [历史记录](docs/archive/) | 以 Android 版为基线的旧路线图与功能对照表 |

## 构建与运行

要求 Windows 11 x64 和 .NET SDK `10.0.401`。

```powershell
dotnet restore Vela.slnx -p:Platform=x64 --locked-mode
dotnet build Vela.slnx -p:Platform=x64 --no-restore
dotnet test --solution Vela.slnx -p:Platform=x64 --no-build
& './src/Vela.App/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/Vela.App.exe'
```

不含界面的联调工具（登录真实服务器、拉取首页数据、迁移旧账号库）：

```powershell
& './tools/Vela.Cli/bin/x64/Debug/net10.0-windows10.0.26100.0/vela-cli.exe'
```

服务器列表保存在 `%LOCALAPPDATA%/Vela/servers.json`，访问令牌以 DPAPI（当前 Windows 用户）加密后保存在 `%LOCALAPPDATA%/Vela/credentials/`，密码不保存。首次运行会从重做前的 `%LOCALAPPDATA%/Vela/client/accounts.db` 迁入账号，旧文件保留不动。

首次构建前运行 `pwsh -NoProfile -File scripts/Prepare-M1.ps1` 准备锁定版本的 libmpv（缺失时只能使用系统内核）。

## 安装包

发布自包含的 x64 包（运行时标识与自包含已写在项目里，不要再传 `-r`，否则会改写库项目的锁定文件），打成 MSI，并收集依赖许可材料（离线读取还原结果，缺口写入清单的 `gaps`）：

```powershell
dotnet publish src/Vela.App/Vela.App.csproj -c Release -p:Platform=x64 -p:Version=0.1.0 -o artifacts/Vela-win-x64
dotnet build installer/Vela.Installer.wixproj -c Release -p:ProductVersion=0.1.0 "-p:AppPublishDir=$((Resolve-Path artifacts/Vela-win-x64).Path)"
pwsh -NoProfile -File scripts/Collect-DependencyNotices.ps1 -BuildDirectory artifacts/Vela-win-x64
```

MSI 输出在 `installer/bin/Release/`，按用户安装到 `%LocalAppData%\Programs\Vela`（不需要管理员权限），带开始菜单快捷方式；新版本覆盖安装时自动替换旧版本；卸载不删除 `%LocalAppData%\Vela` 下的应用数据。安装包未签名，首次运行时 SmartScreen 会提示未知发布者。

GitHub Actions（`../.github/workflows/windows-build.yml` 与 `../.github/workflows/windows-installer.yml`）：修改 `windows/**` 时自动运行构建与测试；推送 `windows-v0.1.0` 形式的 tag 时构建、测试、打包并创建附带 MSI 的草稿 Release；也可在 Actions 页手动运行并输入版本号，产物作为工作流附件。

许可收集结果不等于分发审计完成：mpv / FFmpeg 的静态依赖与对应源码、SQLite 原生库的构建来源、运行时文件逐项核对、服务商标志的使用条件仍需人工完成后才能对外分发。

Vela 图标来自 JellyCine 的 `branding/vela/vela-app-icon.png`，已复制到 `src/Vela.App/Assets`；生成方法见该目录的 README。
