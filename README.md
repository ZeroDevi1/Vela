# Vela for Windows

基于本地 `C:\Projects\CursorProjects\JellyCine` 中的 **Vela 分支**，规划使用 **C# / .NET 10 / WinUI 3 / Windows App SDK** 构建原生 Windows 客户端。目标是功能 1:1 移植，页面与交互遵循 Windows Fluent / WinUI 3 范式。

**当前状态：已按用户要求暂停功能移植，并清理测试源码。完整 1:1 移植尚未完成；当前进度和剩余工作见 [暂停交接记录](docs/implementation/2026-09-11-paused-handoff.md)。**

## 阅读入口

| 文档 | 用途 |
| --- | --- |
| [开发文档](docs/DEVELOPMENT.md) | 技术基线、架构、数据与会话边界、播放器和平台适配方案 |
| [Roadmap](ROADMAP.md) | 分阶段交付、依赖、技术验证门槛与完成定义 |
| [功能对照表](docs/FEATURE_PARITY.md) | 源功能、Windows 映射、阶段与验收要求；功能范围的唯一清单 |
| [WinUI 3 UI/UX 规范](docs/UI_UX.md) | 导航、页面布局、控件、键鼠/触摸、主题和可访问性 |
| [验证计划](docs/VALIDATION.md) | 自动化、真实服务、媒体硬件和发布验收 |
| [源项目基线](docs/SOURCE_BASELINE.md) | 源提交、证据索引、未完成功能与已知不确定性 |
| [领域词汇](CONTEXT.md) | 服务器账号、线路、目录作品、库内资源与订阅的含义 |

## 范围约定

- 以 2026-09-10 盘点的本地 Vela 源码为基准，包括其手机端扩展及电视端共有业务，不仅参考上游 JellyCine README。
- 1:1 指用户能力、数据语义和业务流程等价。Android 系统接口转为 Windows 对应能力，Material 3 布局转为原生 WinUI 3 控件与桌面交互。
- 源码中已有但尚未实机验证的功能仍在移植范围内，Windows 端需要独立验收。
- 源项目尚未实现的计划项单独记录，不计入已存在功能；平台难点保留在范围内，不能通过隐藏入口宣称完成。
- 文档中的版本、时间和性能目标是当前开发基线或规划值，不是构建、联调或性能验证结果。

## 运行客户端

要求 Windows 11 x64 和 .NET SDK `10.0.401`。

```powershell
pwsh -NoProfile -File scripts/Prepare-M1.ps1
dotnet restore src/Vela.App/Vela.App.csproj -p:Platform=x64 --locked-mode
dotnet build src/Vela.App/Vela.App.csproj -p:Platform=x64 --no-restore
& './src/Vela.App/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/Vela.App.exe'
```

在原生窗口输入完整服务器 URL、类型和账号。账号元数据保存于 `%LOCALAPPDATA%/Vela/client/accounts.db`，令牌保存在独立 DPAPI CurrentUser 加密文件中，密码不保存。详情页已有选源播放、续播、暂停、前后跳转、全屏及进度上报代码；复用原型和正式客户端共用的 MPV 会话。真实音视频取流已取得部分验证证据；最新源码与既有运行包存在差异。Quick Connect、多线路、完整聚合和播放器能力仍有未完成项，详见暂停交接记录。

测试项目、诊断源码及测试脚本已按要求移除。历史验证结果见 [移植执行记录](docs/implementation/2026-09-11-full-parity.md)，不再提供已删除工具的运行入口。

## Windows Release 构建

Vela 图标来自 JellyCine 的 `branding/vela/vela-app-icon.png`，已复制到 `src/Vela.App/Assets`。EXE、主窗口和播放器窗口共用多尺寸 ICO，标题栏使用 PNG；生成方法见该目录的 README。

```powershell
dotnet publish src/Vela.App/Vela.App.csproj -c Release -p:Platform=x64 --no-restore -o artifacts/Vela-win-x64
```

在已按前文还原依赖的工作区执行。发布目录包含 .NET、Windows App SDK、MPV、XAML 与 PRI 资源。运行 `artifacts/Vela-win-x64/Vela.App.exe`，分发时保留整个目录，不能只复制 EXE。此输出为未签名的 unpackaged Windows x64 应用，不是 MSIX 安装包。

当前界面按用户提供的截图调整为常驻服务器侧栏、顶部搜索、真实背景精选、横向续播卡片、添加服务器弹窗和分组设置。主题与精选开关保存于 `%LOCALAPPDATA%/Vela/client/ui-preferences.json`。原生交互仅部分验证，最新未验收项以暂停交接记录为准。
