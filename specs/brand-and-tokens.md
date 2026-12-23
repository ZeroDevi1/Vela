# Vela 品牌锚点与跨端设计系统规范

本文档定义 Vela 在 **Android（MD3 Expressive）**、**Apple（iOS / iPadOS / macOS Liquid Glass & HIG）** 与 **Windows（WinUI 3 / Fluent / Mica）** 之间「**既抽离又融合**」的视觉边界：统一品牌锚点、信息语义与交互心智，保留各平台原生材质、控件与系统动效。

---

## 1. 品牌色彩锚点（融合）与平台色阶（抽离）

- **源品牌色**（`android/branding/vela/`）：
  - 主品牌蓝：`#1565C0`（深蓝 / 浅色模式主色）、`#64B5F6`（亮蓝 / 深色模式强调色）
  - 辅助品牌紫：`#7C4DFF`（仅用于轻量装饰强调或第三语义槽）
  - 影院暗场基调：深蓝灰近黑（`#05070B` ~ `#0A0C12`），拒绝刺眼纯白或杂乱多色图标。
- **平台色阶派生规则**：
  - **Android（MD3 Expressive）**：以品牌蓝派生 `MaterialTheme.colorScheme` 完整 tonal 色阶（暗色 `primary = #6EC1FF`、亮色 `primary = #006291`、`surfaceContainerLowest..Highest` 表达层级）；提供可选「跟随壁纸动态配色（Dynamic Color）」，默认关闭以保证首屏品牌一致性。严禁在页面或设置项中硬编码局部彩虹色值（`Color(0xFF...)`）。
  - **Apple（Liquid Glass / HIG）**：前景强调色直接使用 `VelaTheme.accent`（浅色 `#1565C0` / 深色 `#64B5F6`），表面与背景使用系统语义色、Liquid Glass 材质与连续曲率描边（`continuous`），不在滚动卡片网格内叠加离屏阴影或实时模糊。
  - **Windows（WinUI 3 / Fluent / Mica）**：窗口底板采用系统 Mica / Mica Alt，浮层采用 Acrylic，主强调色绑定品牌蓝并遵循 Fluent Contrast 语义。

---

## 2. 通用视觉锚点（全端一致）

- **卡片角标语义与位置**：
  - 左上角：多版本标记（如 `2 版本`）
  - 右上角：剧集未看数（`>99` 显示 `99+`）或已看标记；继续观看卡片右上角为「剩余 N 分钟」
  - 右下角：社区评分（星标 + 1 位小数）
  - 底边：观看进度条，统一采用品牌蓝胶囊渐变（`#1565C0 → #64B5F6`），不再使用红色残留样式。
- **分页与轮播指示器**：激活态统一采用主品牌色（`primary` / `VelaTheme.accent`），非激活态使用低对比中性色。
- **播放器控制层（Vela 影院布局，按触屏与桌面人体工学分区，既融合又抽离）**：
  - **全端融合特征**：上下柔和多段渐变遮罩（Scrim）；顶栏左侧为返回圆钮（桌面窗口模式由系统关闭键接管）与作品 Logo，右侧单个轻透分组胶囊收拢系统与视图工具；仅在系统状态栏被隐藏时（iPhone 横屏、Android 沉浸模式）在顶栏胶囊旁单行弱显「时间 · 电量」，避免与原生状态栏重复；底栏统一为三层结构：全宽 Vela 标题块（弱化剧名 + 粗体单集 `S02E11 · 剧集名` + HDR/DV 微胶囊 + 箭头）、左右分置时间与全宽 Vela 直线品牌蓝渐变章节真分段进度条（`#1565C0 → #64B5F6`、银白缓冲段、片头/片尾亮白圆点标记与 `10/16` 圆形白色滑块）、以及左右对称的功能胶囊；「跳过片头」统一为暗透胶囊 + `#64B5F6` 快进图标 + 白字；拖动进度时淡出其余控件，锁定态在底部居中呈现解锁胶囊。
  - **形态人体工学分区**：
    - **触屏端（iPhone / iPad / Android 手机与平板）**：主传输控制（上一集 · 快退 · 播放暂停 · 快进 · 下一集）置于**屏幕几何正中**大热区圆钮，兼顾单手竖屏与双手横屏拇指盲点，缓冲时播放键平滑让位给居中加载圈；底部标题块独占全宽，进度条下方左右对称放置辅助胶囊（倍速 · 截图 · 锁屏）与媒体胶囊（`HQ` · 选集 · 音轨 · 字幕），其中点击标题打开节目详情，点击选集图标打开独立剧集列表抽屉。
    - **桌面与大屏端（macOS / Windows / Android TV）**：画面中央保持零遮挡，主传输控制置于**底栏正下方几何居中**（突出居中主播放圆钮锚点），与左侧辅助胶囊（倍速 · 截图，Windows 旁随内联音量）及右侧统一媒体胶囊（`HQ` · 选集 · 音轨 · 字幕 · 桌面全屏）构成三段对称排布；内核切换与 VR 排布统一收进「更多」菜单。
  - **平台原生抽离**：
    - **Apple（iOS / iPadOS / macOS）**：轻透暗底（`Black 36%` + `0.5pt White 14%` 细描边）胶囊与 Liquid Glass 预览卡，遵循 HIG 窗口红绿灯与原生状态栏。
    - **Android（手机 / 平板 & TV Leanback）**：播放浮层统一采用 Vela 轻透暗底胶囊、直线品牌蓝进度条与固定品牌蓝激活态，保留按压弹簧形变（Shape Morphing）与预测性返回；TV 端保留 10-foot 遥控器焦点放大、聚焦光环与方向键寻址。
    - **Windows（WinUI 3 / Fluent 2）**：底栏辅助与媒体胶囊容器使用克制的轻透暗色 Acrylic（`#0B0E16` 底 + 细描边，兼顾 4K 零掉帧）；顶栏右侧工具改为无边框原生标题栏按钮组（与系统三键垂直对齐并以细竖线分隔），保留原生窗口标题栏拖动区与系统三键、桌面内联音量滑块、键鼠悬停预览与锚定式 Fluent Popover。
  - 单选面板在手机竖屏从底部弹出，在手机横屏/平板从右侧滑入，在桌面端（macOS / Windows）优先采用锚定 Popover 或侧边抽屉。

---

## 3. 动效与反馈映射（同节奏、原生曲线）

| 交互语义 | Android（`VelaMotionScheme`） | Apple（`VelaTheme.Motion`） | Windows（Fluent Motion） |
| :--- | :--- | :--- | :--- |
| 轻快响应（按压/切换/控制层） | `fastSpatialSpec` (0.6 / 800) | `snappy` (0.30, 0.78) | Fast Out / Scale 0.97 |
| 弹性反馈（收藏/已看/弹层） | `defaultSpatialSpec` (0.8 / 380) | `bouncy` (0.36, 0.68) | Point-to-point Spring |
| 柔和过渡（页面/背景切换） | `slowSpatialSpec` / `defaultEffectsSpec` | `smooth` (0.46, 0.88) | Drill-in / Entrance |
| 跟手拖拽（进度/手势/返回） | `PredictiveBackScene` + 实时 `graphicsLayer` | `interactive` (0.24, 0.82) | Direct Manipulation |

**性能铁律**：列表卡片按压/悬停动画仅作用于 GPU 合成属性（`scale`、`opacity`、`translation`），避免在高频滚动中触发布局重算或每卡独立离屏阴影。
