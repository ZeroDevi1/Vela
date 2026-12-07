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
- **播放器控制层**：
  - 统一使用上下多段渐变遮罩（Scrim）+ 半透明深色圆底控件，避免十余个实时模糊层压在 4K HDR 视频上造成 GPU 掉帧。
  - 拖动进度时淡出其余控件，突出预览帧与时间轴；进度条按章节分段。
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
