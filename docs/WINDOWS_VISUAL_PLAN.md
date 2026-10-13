# Vela for Windows：界面视觉计划（Windows 11 规范）

编写日期：2026-10-11。状态：**V1–V5 的代码于 2026-10-12 写入（见 §7）；2026-10-13 在 Windows 上构建并做了深色主题下的部分验收，同时完成 U0–U3、U5 的验收与 U6（见 §8.5）；浅色 / 高对比主题与多 DPI 的验收仍未执行**。基线：`feat/macos-parity` 分支 `c9ed1c4`（W5 进行中）。

本文是 [MACOS_PARITY_PLAN.md](MACOS_PARITY_PLAN.md) 中各阶段「外观留到界面验收」条目的统一落点，依据用户 2026-10-11 给出的三条方向：

1. Vela 的开发规范不是多端统一，而是各端提供独特内容的同时遵循各自系统的开发规范。
2. 强调色来自系统。
3. 标题栏按 Windows 11 的开发规范设计。

功能、设置项与流程仍以 macOS 版为准（对齐计划 §0）；本文只约束「同一功能在 Windows 上长什么样」。与 [UI_UX.md](UI_UX.md) 冲突处以本文为准，实施阶段 V0 负责把 UI_UX.md 改到一致。

---

## 1. 视觉方向

### 1.1 原则

- **对齐的是功能，不是外观。** macOS 版源码是功能规格；其中的 SwiftUI 版式、胶囊按钮、白色大按钮、红色进度、菜单栏结构都不是 Windows 的规格。
- **框架用系统的，氛围交给内容。** 窗口材质、标题栏、导航、控件、字体、圆角、动效、强调色全部取自 WinUI 3 / Windows 11 的系统资源；电影感只来自海报、剧照和头图。
- **判定方法**：一处界面如果能用系统控件及其默认样式表达，就不自绘；必须自绘的（轮播、媒体卡片、播放器控制层）取用系统主题资源，不写死色值、字号、圆角。
- **Windows 的独特内容**指平台能力而不是换皮：Snap 布局、CompactOverlay、SMTC、Windows Hello、显示器硬件亮度、HDR / 直通输出等已在对齐计划 §3.9 列为「Windows 增项」，本文不新增功能。

### 1.2 现状中属于「照搬 Mac」或写死的部分

| 位置 | 现状 | 改为 |
|---|---|---|
| [MainWindow.xaml:22](../src/Vela.App/MainWindow.xaml:22) | 标题栏内放「前往」「服务器」`MenuBar`（对应 Mac 菜单栏） | 移除，见 §3.2 |
| 对齐计划 D6 / §3.6 | 设置为独立窗口（对应 Mac ⌘,），顶部图标标签 | `NavigationView` 页脚的「设置」项，应用内页面，`SettingsCard` 式分组。**推翻已确认的 D6，需用户确认**，见 §6 |
| [MediaCard.cs:69](../src/Vela.DesignSystem/Components/MediaCard.cs:69) | 进度条写死红色 `#E53935` | 系统强调色，见 §2 |
| [MediaCard.cs:228](../src/Vela.DesignSystem/Components/MediaCard.cs:228) 等 | 圆角 14 的胶囊按钮；各处 `CornerRadius(n)` 写死 | `ControlCornerRadius`（4）用于控件，`OverlayCornerRadius`（8）用于卡片、浮层 |
| 对齐计划 §3.4 | 详情页「白色大播放按钮」 | `AccentButtonStyle` 主按钮；次要操作用标准 `Button` / `ToggleButton` 图标按钮 |
| 对齐计划 §3.3 | 卡片悬停放大 | 悬停不改变布局尺寸：系统卡片的填充 / 描边变化 + 叠加操作按钮 |
| 对齐计划 §3.3 | 搜索推荐「红色页码点」、分类「胶囊」 | `PipsPager`、`SelectorBar` |
| `Screens/*.cs`、`PlayerWindow.cs` | 约 50 处写死 `FontSize`、`Color.FromArgb`、`Colors.White` | WinUI 字体阶梯（Caption 12 / Body 14 / Subtitle 20 / Title 28）与主题画刷；图片上方的文字例外，见 §2.3 |
| W3 记录 | 「深色默认」主题令牌（未做，当前跟随系统） | 默认跟随系统主题；设置提供 系统 / 浅色 / 深色 |

### 1.3 材质与层次

| 层 | 资源 |
|---|---|
| 窗口基础 | `MicaBackdrop`（已用）；标题栏与导航窗格透出 Mica |
| 内容区 | `NavigationView` 默认内容层（`LayerFillColorDefaultBrush`，左上圆角 8，描边 `CardStrokeColorDefaultBrush`），不自绘背景 |
| 卡片 / 分组 | `CardBackgroundFillColorDefaultBrush` + `CardStrokeColorDefaultBrush` |
| 菜单、Flyout、对话框 | 控件默认（Acrylic），不覆盖 |
| 播放器窗口 | 纯黑底，控制层固定深色主题；浮层用半透明遮罩，不用 Mica（视频上方不适用） |
| 高对比 | 所有自绘元素在 `HighContrast` 主题字典中改用系统颜色（`SystemColorWindowColor`、`SystemColorHighlightColor` 等），遮罩与渐变关闭 |

动效：页面切换用 `NavigationThemeTransition`，列表进入用系统默认过渡；系统关闭动画效果（`UISettings.AnimationsEnabled`）时轮播自动翻页与自绘过渡一并停止。

---

## 2. 强调色

### 2.1 结论

采用系统强调色，不设品牌强调色，也不提供应用内自选颜色。

- 与方向 1 一致：Windows 11 应用的选中、主操作、进度默认都跟随用户在系统「个性化 → 颜色」里的选择。
- 系统资源已按浅色 / 深色分别给出对比度合格的变体（深色用 `SystemAccentColorLight2`，浅色用 `SystemAccentColorDark1`），自定义色需要自己维护这两套并处理高对比。
- 代价：失去固定的品牌色。品牌识别改由应用图标承担（标题栏图标、引导页、关于页）。

### 2.2 使用范围

| 用途 | 资源 |
|---|---|
| 主操作按钮（播放、添加服务器、解锁） | `AccentButtonStyle` |
| 导航选中指示、`SelectorBar` 选中、`ToggleSwitch`、`Slider`、`ProgressBar` / `ProgressRing` | 控件默认，不覆盖 |
| 卡片观看进度、播放器进度条已播段、轮播页码当前点 | `AccentFillColorDefaultBrush` |
| 「下一集」「当前」描边与标记、资源卡选中勾 | `AccentFillColorDefaultBrush` / `AccentTextFillColorPrimaryBrush` |
| 链接文字 | `HyperlinkButton` 默认 |
| 错误、警告、成功 | `SystemFillColorCritical/Caution/SuccessBrush`，不用强调色 |

不用强调色的地方：大面积背景、角标底色（未看数、评分沿用深色遮罩 + 白字）、类型卡片的底色（[LibraryScreens.cs:268](../src/Vela.App/Screens/LibraryScreens.cs:268) 的按名称取色属于内容色，保留）。

### 2.3 图片上方的元素

头图、轮播、卡片角标、播放器控制层压在图片或视频上，底色与应用主题无关、恒为深色遮罩：

- 这些子树设 `RequestedTheme="Dark"`，文字与图标用主题资源解析出的深色主题值（即白色系），强调色自动取深色变体，保证在遮罩上的对比度。
- 因此 `Colors.White` 的写死可以去掉，但遮罩本身（黑色半透明渐变）保留为常量，集中到设计系统。

### 2.4 实现约束

- 新增 `Vela.DesignSystem/Theme/VelaResources.xaml`（含 `ThemeDictionaries`：Default / Light / HighContrast），在 [App.xaml](../src/Vela.App/App.xaml) 合并；间距、圆角、遮罩、卡片尺寸等令牌从 `VelaTheme` 静态类迁入或与之对应。
- 目前页面多为 C# 代码构建，`{ThemeResource}` 不可用。自绘控件（`MediaCard`、`MediaShelf`、轮播、播放器控制层）改为带 XAML 模板的控件或在 `ActualThemeChanged` 时重新取画刷；不允许在静态字段里缓存主题画刷（现状 `MediaCard` 的 `static readonly Brush` 即此问题）。
- 系统强调色在运行中变化时（`UISettings.ColorValuesChanged`）无需重启即生效；用 XAML 主题资源的部分自动更新，代码取色的部分须订阅并刷新。

---

## 3. 标题栏

### 3.1 规范要点（Windows 11）

依据微软 [Title bar 设计指南](https://learn.microsoft.com/windows/apps/design/basics/titlebar-design) 与 [TitleBar 控件](https://learn.microsoft.com/windows/apps/develop/title-bar)；数值在实施时对照当前文档与 Windows App SDK 2.4.0 实际行为复核。

- 高度：标准 32 DIP；含搜索框等交互内容时用高标题栏 48 DIP。
- 从左到右：返回按钮 → 窗格开关 → 应用图标（16×16）→ 标题（Caption 字体）→ 居中内容（搜索）→ 右侧内容（账号）→ 系统标题按钮（最小化 / 最大化 / 关闭，由系统绘制）。
- 系统行为必须保留：空白处拖动、双击最大化 / 还原、右键与 Alt+Space 系统菜单、最大化按钮悬停的 Snap 布局、窗口失活时标题与图标变淡。
- 交互控件不参与拖动命中；标题栏内始终留有可拖动的空白区域。
- 标题按钮的前景色随标题栏实际主题变化；应用主题与系统主题不一致时需显式同步。
- 背景透出 Mica，不画实色条。

### 3.2 主窗口

```text
[←][≡]  ▣ Vela                [ 🔍 搜索电影、剧集…            ]            (●)   ─  □  ✕
 返回 窗格  图标 标题              TitleBar.Content：AutoSuggestBox       RightHeader  系统按钮
```

| 项 | 设计 |
|---|---|
| 控件 | 继续用 WinUI `TitleBar`（[MainWindow.xaml:14](../src/Vela.App/MainWindow.xaml:14)）+ `ExtendsContentIntoTitleBar` + `SetTitleBar`，由控件处理拖动区与标题按钮留白；不手绘窗口按钮 |
| 高度 | 48 DIP（因含搜索框）；`AppWindow.TitleBar.PreferredHeightOption = Tall` 使系统按钮同高 |
| 返回 | 标题栏自带返回按钮，始终可见，无历史时禁用（现状已如此）；「前进」不放标题栏，保留 Alt+→ 与鼠标侧键 |
| 窗格开关 | 标题栏自带（现状已如此），`NavigationView` 自身的开关与返回按钮保持隐藏 |
| 图标与标题 | Vela 图标 16×16 + 「Vela」；不加副标题。当前页面名称由页面内的标题呈现，不重复进标题栏 |
| 搜索 | `AutoSuggestBox` 放 `TitleBar.Content`，居中，最大宽度约 580 DIP；Ctrl+F / Ctrl+E 聚焦；提交后进入搜索页，联想沿用现有逻辑。没有服务器（引导页）时禁用。窗口宽度不足时收为搜索图标按钮（控件是否自动处理，实施时实测） |
| 右侧 | 当前服务器头像按钮（无头像时为首字 / 图标，私密为锁形），点开 `MenuFlyout`：编辑当前服务器、添加服务器、立即锁定私密服务器、设置。承接被移除的「服务器」菜单 |
| MenuBar | 移除。「前往」各项的快捷键（Ctrl+1–5、Alt+← / →、Ctrl+Shift+S）改挂到窗口根元素的 `KeyboardAccelerators`，行为不变；快捷键可发现性由导航项与按钮的 ToolTip 提供 |
| 主题同步 | 用户在设置中选了与系统不同的主题时，同步标题按钮主题（`AppWindow.TitleBar.PreferredTheme`，实施时确认 2.4.0 可用；不可用则设 `ButtonForegroundColor` 等） |
| 全宽覆盖层 | 引导页、私密遮挡、提示条仍在标题栏下方（第 1 行），不遮标题栏；私密遮挡时搜索框与头像菜单禁用 |

### 3.3 播放器窗口

现状（[PlayerWindow.cs:100](../src/Vela.App/Player/PlayerWindow.cs:100)）只设了 `ExtendsContentIntoTitleBar`，没有指定标题栏元素：顶部默认 32 DIP 全宽都是拖动区，与控制层顶行按钮重叠。

| 项 | 设计 |
|---|---|
| 形态 | 内容铺满整个窗口，视频延伸到标题栏下；系统标题按钮保留在右上角（保证 Snap 与关闭行为） |
| 标题按钮 | 固定深色主题（白色字形），高度 48 |
| 顶行控制 | 左：返回（关闭播放器）+ 标题 / 季集；右侧按钮整体避开系统按钮区，留白取 `AppWindow.TitleBar.RightInset`，不写死 138 |
| 拖动区 | 顶行空白处可拖动；顶行按钮用 `InputNonClientPointerSource` 设为穿透区域，窗口尺寸、DPI、控制层显隐变化时重算 |
| 自动隐藏 | 控制层隐藏时顶行内容淡出，系统按钮不强行隐藏（鼠标移到顶部仍可用）；全屏（`FullScreen` presenter）时系统按钮由系统隐藏，控制层顶行提供退出全屏与关闭 |
| 小窗 / CompactOverlay | W6 实现时按各自 presenter 的规则，无自绘标题栏 |

### 3.4 对话框与次级窗口

`ContentDialog`、`Flyout` 无标题栏问题。若 §6 确认设置改为应用内页面，则主窗口与播放器窗口之外不再有带标题栏的窗口。

---

## 4. 其余界面的落点（摘要）

只列与对齐计划原描述不同的部分；未列出的按原计划。

| 界面 | 调整 |
|---|---|
| 侧边栏 | `NavigationView` 标准外观：分组用 `NavigationViewItemHeader`（服务器 / 浏览），数量用 `InfoBadge`，「设置」「添加服务器」在页脚；窄窗口按 640 / 1008 断点自动收为图标栏与最小化 |
| 页面头部 | 页面标题（Title 字体）+ 右侧 `CommandBar`；媒体库的排序、筛选、样式切换留在页面头部的 `CommandBar`，不进标题栏（推翻对齐计划 §3.3「放窗口标题栏右侧」） |
| 首页分类、媒体库分段、集数区间 | `SelectorBar` |
| 轮播 | 保留自绘；页码用 `PipsPager`，翻页按钮用系统图标按钮样式 |
| 媒体卡片 | 圆角 8；悬停显示操作按钮与轻微描边，不缩放；焦点用系统焦点框（`UseSystemFocusVisuals`） |
| 详情页 | 头图保留；主操作一行：`AccentButtonStyle` 播放 + 图标按钮（下载 / 已看 / 收藏 / 更多）；季选择 `ComboBox` 或 `DropDownButton`；媒体信息 `Expander` |
| 播放器控制层 | 图标按钮 40 DIP 点击区、Segoe Fluent Icons；进度条已播段用强调色；面板用 `Flyout` / `MenuFlyout` 默认样式 |
| 设置 | 见 §6 |

---

## 5. 实施阶段

每阶段单独提交；外观验收需实际截图，构建通过或控件树核对不算。

| 阶段 | 内容 | 验收 |
|---|---|---|
| V0 文档 | UI_UX.md 清理互相冲突的段落（「深色默认」等 2026-09 的三轮追加记录移入 `docs/archive/`）；对齐计划 §3 / D6 按本文修订 | 文档间无冲突描述 |
| V1 主题资源与强调色 | `VelaResources.xaml`；去掉写死色值 / 字号 / 圆角；主题切换设置（系统 / 浅色 / 深色）；高对比字典 | 浅色、深色、高对比各截首页与详情页；运行中改系统强调色与主题，界面即时跟随 |
| V2 主窗口标题栏 | §3.2 全部条目 | 100% / 150% / 200% DPI 下：拖动、双击最大化、右键系统菜单、Snap 布局浮层、失活变淡、搜索框与头像菜单可点、窄窗口（480 DIP）不重叠 |
| V3 导航外壳 | §4 侧边栏；快捷键迁移 | Ctrl+1–5、Alt+← / →、Ctrl+Shift+S、Ctrl+F 实际按键；三档宽度截图 |
| V4 页面与卡片 | §4 其余条目；对齐计划 W3 / W4 记录里「留到界面验收」的版式项（轮播循环、搜索推荐版式、compact 竖排、`BackdropTone`）逐条决定做或不做 | 800 / 1200 / 1920 DIP × 浅色 / 深色截图；键盘焦点走查 |
| V5 播放器窗口 | §3.3；控制层取用主题资源 | 窗口 / 最大化 / 全屏三种状态下拖动与系统按钮；顶行按钮不被拖动区吞掉 |

顺序上 V1 → V2 → V3 先行，V4、V5 可并行；V5 依赖 W5 剩余的播放器面板完成，避免返工。

---

## 6. 待确认

| # | 问题 | 建议 |
|---|---|---|
| Q1 | 设置由「独立窗口」（已确认的 D6）改为 `NavigationView` 页脚进入的应用内页面 | 改。独立设置窗口 + 顶部图标标签是 macOS 惯例；Windows 11 自带应用的设置均在应用内页面。9 个标签变为设置页内的分组或二级页，条目与键名不变 |
| Q2 | 移除标题栏 `MenuBar` 后，是否还需要一处集中列出快捷键 | 设置 → 关于 下放一张快捷键表即可，不恢复菜单栏 |
| Q3 | 播放器是否也提供浅色控制层 | 不提供，播放器恒为深色 |

未确认前，V0–V3 中不依赖 Q1 的部分可先做；Q1 影响标题栏头像菜单里的「设置」入口与 W7 的结构。

**2026-10-13 用户答复**：要求先做视觉任务，「包括 Q1、主题等」。据此 Q1 按建议执行（设置为应用内页面，对齐计划 D6 被取代）；Q2、Q3 未单独答复，按各自的建议落地（快捷键表放设置 → 关于；播放器恒为深色）。实施记录见 §8.6。

---

## 7. 实施记录（2026-10-12）

本轮在 macOS 上完成，无法构建 WinUI 工程：以下全部为**已写入、未编译、未运行**。只做过 XML 合法性与括号配平的静态检查。§5 各阶段的验收项一项都没有执行，须在 Windows 上先构建，再按 §5 截图验收。

### 7.1 已写入

| 阶段 | 内容 | 位置 |
|---|---|---|
| V1 | Vela 主题资源：图片遮罩 / 描边 / 浮层画刷（Default / Light / HighContrast）、次要文字、进度条、角标、浮层卡片、无边框按钮模板与图标按钮样式 | [App.xaml](../src/Vela.App/App.xaml) |
| V1 | 代码按键名取样式的入口，以及集中的底部渐隐遮罩 | [VelaStyles.cs](../src/Vela.DesignSystem/Theme/VelaStyles.cs) |
| V1 | 卡片进度改系统强调色；去掉静态画刷、写死的白色与悬停放大；悬停 / 焦点改为描边 + 操作按钮；角标圆角 4 | [MediaCard.cs](../src/Vela.DesignSystem/Components/MediaCard.cs) |
| V1 | 占位底色、分区标题、翻页箭头、「查看全部」改用样式 | [RemoteImage.cs](../src/Vela.DesignSystem/Components/RemoteImage.cs)、[MediaShelf.cs](../src/Vela.DesignSystem/Components/MediaShelf.cs) |
| V2 | 移除 `MenuBar`；标题栏放搜索框（`TitleBar.Content`）与服务器菜单（`TitleBar.RightHeader`）；高标题栏 | [MainWindow.xaml](../src/Vela.App/MainWindow.xaml)、[MainWindow.xaml.cs](../src/Vela.App/MainWindow.xaml.cs) |
| V3 | 快捷键改挂根元素 `KeyboardAccelerators`（新增 Ctrl+E）；「添加服务器」移到导航页脚；搜索不再占侧边栏项 | 同上、[SearchScreen.cs](../src/Vela.App/Screens/SearchScreen.cs) |
| V4 | 轮播圆角 8、`PipsPager` 页码、系统关闭动画时不自动翻页；页面标题 / 空状态 / 详情页 / 人物页 / 媒体库页改用字体阶梯与主题色；详情页次要操作改图标按钮；分类按钮去掉胶囊圆角 | `src/Vela.App/Screens/` |
| V5 | 播放器：标题区域作为拖动区（`SetTitleBar`），顶行右边距取 `RightInset`；系统按钮固定浅色字形；控制层按钮 40 DIP；已缓冲段中性色；下一集 / 错误卡片用浮层样式，主操作用 `AccentButtonStyle` | [PlayerWindow.cs](../src/Vela.App/Player/PlayerWindow.cs) |

### 7.2 与本文的偏离

- **主题资源放在 `App.xaml`，没有新建 `Vela.DesignSystem/Theme/VelaResources.xaml`（§2.4）。** 类库此前没有任何 XAML，新增后要经过类库的 XAML 编译与 PRI 合并，失败表现是应用启动即崩溃，而本轮无法构建验证。可在 Windows 上验证后再迁入类库；迁移不影响 `VelaStyles` 的调用方。
- **拖动区用 `SetTitleBar(标题区域)` 实现，没有用 `InputNonClientPointerSource` 穿透区域（§3.3）。** 顶行按钮放在拖动区之外即可点到，不需要随布局重算矩形。
- **搜索框输入即搜索并切到搜索页**（沿用原搜索页的去抖逻辑），不是只在提交后进入。

### 7.3 未做

- 主题切换设置（系统 / 浅色 / 深色）与标题按钮主题同步：依赖 W7 的设置页与 Q1。
- 标题栏服务器菜单里的「设置」入口：依赖 Q1。
- 窄窗口下搜索框收为图标按钮（§3.2）：未处理，待实测 `TitleBar` 控件的行为。
- 媒体库 / 首页工具条仍是 `CommandBar` + `AppBarButton`（现状已符合 §4），未改动。
- V0 的文档清理（UI_UX.md、对齐计划 §3 / D6）未做。

### 7.4 首次构建时优先确认

1. `App.xaml` 中 `VelaFlatButtonTemplate` 的视觉状态与 `TemplateBinding` 是否按预期工作（所有图标按钮、播放器按钮都依赖它）。
2. `TitleBar.Content` / `RightHeader` 中的控件能否正常点按，标题栏高度是否为 48。
3. 根元素 `KeyboardAccelerators` 在焦点位于文本框、卡片、导航项时是否都触发。
4. 标题栏搜索框输入时切到搜索页，焦点是否留在搜索框。
5. 播放器顶行：关闭按钮可点、标题区域可拖动、右侧不与系统按钮重叠（窗口 / 最大化 / 全屏）。
6. 浅色主题下，卡片角标、轮播与头图文字是否仍为浅色（依赖子树 `RequestedTheme = Dark`）。

---

## 8. 后续改动计划（2026-10-12，对照 macOS 截图）

依据：用户 2026-10-12 提供的 12 张 macOS 截图（首页、我的媒体、发现、详情、播放器、媒体库网格）与 2 张 Windows 首页截图，以及用户的要求——学习设计理念而不是照搬，保留 Windows 11 的特质。Windows 端目前只看过首页的实际画面，其余页面的条目来自代码与 macOS 截图的对照，**动手前须先取得该页的 Windows 截图**。

### 8.1 从 macOS 版学什么、不学什么

| 学（设计理念） | 不学（平台外观） |
|---|---|
| 首屏信息密度：头图 / 轮播不独占首屏，下一个分区要露出来 | 大圆角、海报倒影、胶囊分段、白色大播放按钮 |
| 一行里卡片数量稳定：按可用宽度算卡片宽度，末尾露出半张提示可滚动 | 工具栏里放分类分段与排序（Windows 留在页面头部，见 §4） |
| 内容优先：分区标题轻、图片大，文字只留标题与一行副标题 | 悬停放大、自绘窗口按钮 |
| 纵向滚动永远顺畅，横向内容不抢滚轮 | 独立设置窗口（Q1） |

### 8.2 已完成（本轮，已构建，用户实机确认）

| 项 | 位置 |
|---|---|
| 横向滚动区不再吞滚轮：普通滚轮纵向滚动页面，Shift + 滚轮 / 横向滚轮横向滚动 | [HorizontalPager.cs](../src/Vela.DesignSystem/Components/HorizontalPager.cs)，用于分区行、轮播、详情页的版本 / 演职人员 / 标签行 |
| 轮播高度受窗口高度约束；「海报」样式改为一行竖版海报卡，「背景图」样式保留逐张翻页并限高；两种样式都有悬停翻页箭头 | [HeroCarousel.cs](../src/Vela.App/Screens/HeroCarousel.cs) |

未确认：触控板双指横扫在分区行上是否仍横向滚动。

### 8.3 阶段

每阶段单独提交；验收沿用 §5 的要求（实际截图，构建通过不算）。

| 阶段 | 内容 | 验收 |
|---|---|---|
| U0 验收欠账 | §5 的 V1–V5 验收从未执行，§7.4 的 6 项首次构建检查未逐条确认。先按 §7.4 走查并记录结果，发现的问题在本阶段修 | §7.4 逐条有结论；浅色 / 深色首页与详情页截图 |
| U1 首页 | 分类条（首页 / 电影 / 剧集）与刷新占了轮播上方一整行：减小上下留白，滚动时固定在内容区顶部；分区行的卡片宽度改为按可用宽度计算（横版卡复用 `VisibleEpisodeCards` 的思路，海报卡同理），末尾露出半张；媒体库拼贴卡去掉倒影，改为系统卡片底 + 描边 | 800 / 1200 / 1920 DIP 下首屏可见「轮播 + 媒体库」；每行整卡数随宽度变化、无半截留白 |
| U2 媒体库网格与「我的媒体」 | 网格列宽随窗口伸展填满（现为固定最小宽度靠左，右侧会留空）；页面头部按 §4 核对：标题 + 数量、分段（全部 / 推荐 / 类型 / 文件夹）、`CommandBar`（排序、筛选、样式）；「我的媒体」的媒体库卡片显示类型副标题 | 三档宽度截图，右侧无大块空白；排序 / 筛选可用键盘操作 |
| U3 详情页 | 头图铺满内容区宽度并延伸到标题栏下方，标题区叠在头图底部（Logo 优先）；播放按钮保留 `AccentButtonStyle`，续播时显示「第 N 季 · 第 N 集 · 时间」副文字；集列表、演职人员、剧照、预告片、推荐各行统一用 `HorizontalPager`（现在详情页有三行只是裸滚动区，没有翻页箭头）；集数区间用 `SelectorBar` / `ComboBox` | 电影、剧集各一张截图 × 浅色 / 深色；键盘焦点走查 |
| U4 发现、搜索、收藏、订阅 | 与首页共用 U1 的分区行尺寸规则；发现页分类用 `SelectorBar`；空状态与失败状态逐页截图核对 | 每页一张截图 |
| U5 播放器控制层 | 按 §3.3 / V5 验收；对照 macOS 截图核对控制项是否齐全（章节、字幕、音轨、倍速、截图、画中画），外观沿用 Fluent 图标按钮 | §5 的 V5 验收项 |
| U6 文档 | V0 的文档清理（UI_UX.md、对齐计划 §3 / D6）；本文 §7 改为已验收状态 | 文档间无冲突描述 |

顺序：U0 → U1 → U2 / U3（可并行）→ U4 → U5 → U6。U3 中「头图延伸到标题栏下方」会影响标题栏按钮的前景色，须与 §3.2 的主题同步一起做。

### 8.4 仍待确认

§6 的 Q1（设置改为应用内页面）、Q2、Q3 仍未答复；Q1 阻塞主题切换设置与标题栏菜单里的「设置」入口。

### 8.5 执行记录（2026-10-13，Windows 实机）

环境：`dotnet build Vela.slnx -p:Platform=x64` 0 警告 0 错误；启动 Debug 版连接真实 Emby，深色主题、200% 缩放，窗口内容区约 830 DIP 与最大化（约 1160 DIP）两种宽度下截图并实际点按。以下「已确认」均指这一环境。

**U0：§7.4 逐条结论**

| # | 项 | 结论 |
|---|---|---|
| 1 | `VelaFlatButtonTemplate` 视觉状态 | 已确认：标题栏服务器按钮、卡片悬停按钮、播放器按钮的悬停态正常 |
| 2 | `TitleBar.Content` / `RightHeader` 可点、高度 48 | `Content` 里的搜索框可点。**`RightHeader` 里的服务器按钮点不到、无悬停态**（整块属于拖动区）——已修：[MainWindow.xaml.cs](../src/Vela.App/MainWindow.xaml.cs) 的 `KeepServerButtonClickable` 把按钮矩形追加到 Passthrough 区域，并在每轮布局后核对（控件重算区域时会覆盖）。修后在窗口 / 最大化 / 切换页面后均能打开菜单。另：`Content` 列不拉伸，搜索框原先只有最小宽度 240，改为按窗口宽度显式给宽（120–580） |
| 3 | 根元素 `KeyboardAccelerators` | 已确认 Ctrl+3（焦点在卡片）、Ctrl+F（焦点在页面）。焦点在文本框时、Alt+← / →、Ctrl+Shift+S 未按 |
| 4 | 搜索输入切到搜索页后焦点留在搜索框 | 已确认（连续输入两段文字都进了搜索框） |
| 5 | 播放器顶行 | 已确认（窗口状态）：返回按钮可点并关闭播放器、标题区域可拖动、右侧系统按钮不重叠、字形为浅色。最大化 / 全屏未测 |
| 6 | 浅色主题下图片上的文字 | **未验证**：应用内没有主题切换（依赖 Q1），本轮未改系统主题 |

**U1 首页（已确认）**

- 分类条与刷新移出滚动区，固定在内容区顶部；上方留白由 24 减到 0，轮播上移约 40 DIP。最大化时首屏可见「轮播 + 媒体库 + 继续观看」。
- 分区行卡片宽度按可用宽度计算（[CardSizing.cs](../src/Vela.DesignSystem/Components/CardSizing.cs) 的 `PeekWidth`，由 `MediaShelf` 统一套用）：一屏整数张 + 半张；两种宽度下分别为 3.5 张与 4.5 张横版卡。
- **未做：媒体库卡片去倒影。** 倒影不是客户端画的，是 Emby 为媒体库生成的封面图本身；要去掉须改为客户端自己取库内条目拼图，属于新功能，待定。

**U2 媒体库网格与「我的媒体」（已确认）**

- 所有卡片网格（媒体库「全部」、查看全部、文件夹、人物作品、单集、「我的媒体」）按 `CardSizing.FillWidth` 均分整行，右侧不再留空。
- 「我的媒体」的媒体库卡片副标题为「类型 · N 项」（服务器未返回数量时只有类型）。
- 页面头部（标题、分段、`CommandBar`）核对无需改动。排序 / 筛选的键盘操作未走查。

**U3 详情页（部分）**

- 播放资源、演职人员、类型 / 制片公司三行改用 `HorizontalPager`（悬停翻页箭头、滚轮规则一致）；未实际悬停核对箭头位置。
- 头图铺满内容区宽度、Logo 优先、续播按钮副文字（「继续播放 · 第 1 季 · 5 集 · 11:47」）、集数区间 `SelectorBar` 现状已符合，剧集与单集详情各截图一张。
- 头图延伸到标题栏下方（已确认，深色主题）：导航区改为从窗口顶部开始，系统内容层的底与描边由 [MainWindow.xaml](../src/Vela.App/MainWindow.xaml) 的 `ContentLayer` 从标题栏下方画起；普通页面由 `ScreenPage` 在顶部留出标题栏高度，`Screen.ExtendsUnderTitleBar` 为 true 的页面（详情页加载完成后）不留。头图顶部加随主题的渐隐遮罩（`VelaTitleBarScrimStyle`）；头图滚走时标题栏下面渐显实色底，正文不与标题栏重叠。窗口 / 最大化下截图，滚动、服务器菜单、Alt+← 返回均正常。**浅色主题下标题栏文字在头图上的可读性未验证**；没有做标题按钮的主题同步（遮罩随主题，按钮沿用应用主题）。
- 侧边栏改为 `PaneDisplayMode="Auto"`（640 / 1008 断点，§4）：约 1070 / 770 / 490 DIP 三档分别为展开、图标栏、隐藏后由标题栏窗格开关临时展开，已截图确认。Ctrl+Shift+S 已按。
- 窄窗口（约 490 DIP）遗留：标题栏搜索框被压到约 40 DIP，尚未按 §3.2 收为图标按钮；详情页操作行的评分被截断。

**U4 / U5**

- 收藏、搜索、「为你推荐」等页面的分区行随 `MediaShelf` 自动套用 U1 的尺寸规则；发现 / 订阅仍是占位页（W8）。只截了收藏的空状态与搜索的超时提示。
- 播放器控制层：上一集、±10 / 30 秒、播放、下一集、音量、播放信息、音轨、字幕、画质、倍速、更多、全屏齐全，进度条已播段为强调色。「更多」里的截图等项未逐个点开；画中画属 W6。
- 播放器窗口 / 最大化 / 全屏三种状态已确认：标题区可拖动、双击最大化与还原，顶行不与系统按钮重叠；全屏时系统按钮隐藏，返回与退出全屏按钮可用。
- **一次未复现的崩溃**：播放器刚打开、画面仍为黑屏时双击其顶部，进程退出（事件日志 `0xc000027b`，HRESULT `80004003`）。之后同样操作两次（控制层显示与隐藏各一次）均正常。为便于下次定位，[App.xaml.cs](../src/Vela.App/App.xaml.cs) 现在把未处理异常写到 `%LOCALAPPDATA%\Vela\crash.log`（进程仍照常退出）。

**U6 文档（已做）**：UI_UX.md 文末的 2026-09 记录移入 `docs/archive/UI_UX-2026-09-records.md`，§2 信息架构改为现行外壳，§5.2 指向对齐计划 §6；对齐计划 §3 开头增加「外观以本文为准」的取代对照表。D6（设置独立窗口）因 Q1 未答复，只标注待确认。

**仍未执行的验收**：浅色 / 高对比主题、100% / 150% DPI、1920 DIP 宽度、Snap 布局浮层与失活变淡、完整的键盘焦点走查。

### 8.6 执行记录（2026-10-13 第二轮：用户反馈与 Q1）

状态：已构建（0 警告 0 错误）。核对方式与前几轮不同：用户当时在使用电脑，没有占用前台，改用 UI 自动化操作控件 + `PrintWindow` 抓取 Vela 窗口画面，因此**需要指针悬停或真实按键的项没有核对**（翻页箭头的外观、指针移出后 1 秒隐藏、Ctrl+,）。

已核对（截图）：设置页深色与浅色；切换主题即时生效，首页、详情页（头图上的标题栏、图片上的浅色文字——§7.4 第 6 项）在浅色下正常；侧边栏三个入口中的页脚「设置」项；图标栏下服务器项与其他项同高；播放器的标题栏与悬浮块、控制层自动隐藏后只剩系统按钮；音轨菜单含「关闭」，选择「关闭」与重新选音轨不崩溃。

未核对：字幕的字号 / 位置 / 延迟子菜单（核对用的片源没有字幕轨，按钮为禁用）、「关闭」后是否确实静音（没有听）、对话框的主题、高对比主题。

| 项 | 做法 | 位置 |
|---|---|---|
| 播放器控制层的上下阴影 | 去掉整片渐变遮罩。顶部为一条 48 DIP 的实色标题栏（返回、标题、系统按钮），底部为限宽 960 居中的悬浮控制块（`VelaOverlayCardStyle`），其余画面不再被压暗；两者随控制层显示与隐藏 | [PlayerWindow.cs](../src/Vela.App/Player/PlayerWindow.cs) `BuildControls` |
| 指针移出后隐藏 | 指针离开播放器窗口内容 1 秒后隐藏控制层（暂停、拖动进度、菜单打开时保持显示；关闭了自动隐藏时不隐藏） | [PlayerController.cs](../src/Vela.Player/PlayerController.cs) `PointerLeftWindow` |
| 音频「关闭」 | 音轨菜单首项「关闭」＝静音，音轨选择不变；选任一音轨取消静音。只有一条音轨时菜单也可用 | 同上 `BuildAudioMenu` |
| 字幕配置 | 字幕菜单增加「字号」（0.8–2.0 五档）、「位置」（距底部 0–200 五档）、「延迟」（±0.5 秒、重置）子菜单；字号与位置写入 `player.subtitle.*` 并立即应用，延迟只对本次播放有效 | 同上 `BuildSubtitleMenu` |
| 侧边栏服务器项过高 | 窗格收起为图标栏时隐藏服务器项的副标题，高度回到单行 | [MainWindow.xaml.cs](../src/Vela.App/MainWindow.xaml.cs) `UpdateServerSubtitles` |
| 翻页箭头 | 改为系统 FlipView 的外形：贴边的 20×40 窄条 + 8 号实心三角（`CaretSolid8`，U+EDD9 / U+EDDA） | [HorizontalPager.cs](../src/Vela.DesignSystem/Components/HorizontalPager.cs) |
| Q1 设置页 | `NavigationView` 自带的页脚「设置」项、标题栏服务器菜单里的「设置」、Ctrl+, 三个入口，进入应用内的 [SettingsScreen.cs](../src/Vela.App/Screens/SettingsScreen.cs)。目前的分组：外观（主题）、首页与详情页（轮播开关 / 样式 / 大小、详情页头图）、海报（标题对齐、评分、已看标记、未看集数）、关于（版本、快捷键表）。播放、字幕、下载等分组仍属 W7 | 同左 |
| 主题 | `app.theme` = system / light / dark，`AppModel.Theme`；主窗口根元素 `RequestedTheme` + `AppWindow.TitleBar.PreferredTheme` 同步系统标题按钮；`ContentDialog` 在各创建处设置主题。播放器不受影响 | [AppModel.cs](../src/Vela.App/AppModel.cs)、`MainWindow.ApplyTheme` |


### 8.7 启动与播放器的默认窗口状态（2026-10-13）

按用户要求：主窗口启动时默认最大化；播放器默认以全屏打开，Esc 或全屏按钮回到窗口。已确认主窗口启动为最大化、播放器窗口尺寸等于整个屏幕。「启动默认全屏」对主窗口按最大化理解（保留标题栏与任务栏）；若指无边框全屏需另改。
