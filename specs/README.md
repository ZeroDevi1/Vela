# Vela 跨端统一规格（Specs）

`specs/` 是 Vela 在 **Android / TV、Apple (iOS / iPadOS / macOS)、Windows** 各端保持功能与行为一致的**单一事实源**。

## 协作约定

1. **先写规格再跨端实现**：新增跨端能力或调整核心行为（如私密服务器策略、多线路切换、STRM 直连、Navidrome 音乐、DeviceProfile / 字幕 / 音轨记忆规则）时，先更新 `specs/` 中的对应说明与 [`feature-matrix.md`](feature-matrix.md)。
2. **统一语义与边界，保留平台原生交互**：
   - **必须一致**：数据模型语义、服务器认证与安全策略、私密服务器隔离边界、筛选/排序/搜索规则、播放进度与轨道记忆逻辑。
   - **按平台原生习惯适配**：导航形态（手机底栏 / 平板与桌面侧边栏 / TV 焦点导航）、系统播放器与硬件解码栈、系统外观材质（Material 3 / Liquid Glass / Fluent）。
3. **Commit 与 PR 约定**：
   - 跨端规格改动：`docs(specs): ...`
   - 分端实现：`feat(android): ...`、`fix(apple): ...`、`feat(windows): ...`
   - 若同一功能同时修改多端，可在同一个分支或同一个 PR 中一并提交，方便对照核验。
