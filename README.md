# Vela for Windows

Vela 的原生 Windows 客户端，使用 **C# / .NET 10 / WinUI 3 / Windows App SDK**。功能、设置项与操作流程以 macOS 版（本地 `C:\Projects\CursorProjects\Vela-iOS`）为基线，界面遵循 Windows Fluent / WinUI 3 规范。

**当前状态（2026-10-14）：按 [macOS 对齐重做计划](docs/MACOS_PARITY_PLAN.md) 重做，W0–W9 的代码均已完成并接入界面：导航外壳与多服务器 / 多线路、首页 / 媒体库 / 搜索 / 详情、双内核播放器（mpv + 系统）、小窗 / 画中画 / VR 转平面、HDR 输出与音频直通、设置、发现 / 订阅 / Seerr / Trakt、服务器与元数据管理、离线下载。界面目前只有中文；HDR 输出、音频直通与下载尚未在对应硬件 / 真实下载上验收。逐项状态与验证记录见计划文档的「执行记录」。**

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

发布自包含的 x64 包，并收集依赖许可材料（离线读取还原结果，缺口写入清单的 `gaps`）：

```powershell
dotnet publish src/Vela.App/Vela.App.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained -o artifacts/Vela-win-x64
pwsh -NoProfile -File scripts/Collect-DependencyNotices.ps1 -BuildDirectory artifacts/Vela-win-x64
```

许可收集结果不等于分发审计完成：mpv / FFmpeg 的静态依赖与对应源码、SQLite 原生库的构建来源、运行时文件逐项核对、服务商标志的使用条件仍需人工完成后才能对外分发。

Vela 图标来自 JellyCine 的 `branding/vela/vela-app-icon.png`，已复制到 `src/Vela.App/Assets`；生成方法见该目录的 README。
