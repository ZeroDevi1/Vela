# Vela for Windows（规划中）

本目录预留给未来的 Vela Windows 原生客户端。

接入步骤：
1. 在本目录下初始化 Windows 项目工程与专属 `.gitignore`。
2. 对照 [`../specs/feature-matrix.md`](../specs/feature-matrix.md) 逐步对齐核心功能。
3. 在根目录 `.github/workflows/` 新增 `windows-build.yml`（监听 `windows/**`）与 `windows-release.yml`（监听 `windows-v*` 标签）。
