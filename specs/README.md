# Vela 跨端统一规格（Specs）

`specs/` 是 Vela 在 **Android / TV、Apple (iOS / iPadOS / macOS)、Windows** 各端保持功能与行为一致的**单一事实源**。

## 文档索引

- [`feature-matrix.md`](feature-matrix.md)：跨端功能对齐矩阵与状态追踪
- [`brand-and-tokens.md`](brand-and-tokens.md)：品牌色彩锚点、平台色阶派生、角标与动效映射规范
- [`ia-and-settings.md`](ia-and-settings.md)：响应式导航壳层、设置页统一分组、媒体库定制与通用配置全集
- [`providers.md`](providers.md)：核心协议（Jellyfin / Emby）与实验性协议（Navidrome / Peach）边界

## 协作约定

1. **先写规格再跨端实现**：新增跨端能力或调整核心行为（如私密服务器策略、多线路切换、STRM 直连、媒体库定制项、通用系统配置、字幕 / 音轨记忆规则）时，先更新 `specs/` 中的对应说明与 [`feature-matrix.md`](feature-matrix.md)。
2. **统一语义与边界，保留平台原生交互（「既抽离又融合」）**：
   - **融合（必须一致）**：品牌主色锚点、领域语义、私密服务器隔离边界、筛选/排序规则、媒体库与通用设置全集、播放进度与手势心智。
   - **抽离（按平台原生表达）**：导航形态（手机底栏 / 平板与桌面侧边栏 / TV 焦点导航）、各端最优原生播放栈与硬件解码、系统外观材质（MD3 Expressive / Liquid Glass / Fluent & Mica）。
3. **Commit 与 PR 约定**：
   - 跨端规格改动：`docs(specs): ...`
   - 分端实现：`feat(android): ...`、`fix(apple): ...`、`feat(windows): ...`
   - 若同一功能同时修改多端，可在同一个分支或同一个 PR 中一并提交，方便对照核验。
