# Vela 媒体服务器与协议分级规范

为避免跨端维护成本失控，Vela 将支持的服务器协议明确划分为**核心协议（全端强对齐）**与**实验性协议（按需探索，不阻塞全端同步）**。

---

## 1. 核心协议（全端强制对齐）

- **Jellyfin / Emby**
  - 自动补全 `https://` / `http://` 与 Emby `/emby` 路径并识别类型。
  - `SavedServer` 身份为 `serverInstanceId + userId`，备注（Note）覆盖显示名，凭据仅存系统安全存储（Android Keystore/DataStore 隔离、Apple Keychain `ThisDeviceOnly`、Windows DPAPI）。
  - 支持多线路（LAN / WAN / 备用）、自动探测与失败冷却、STRM 原始地址直连、私密服务器内存解锁与后台遮挡。
  - 播放内核遵循「**各端最优原生栈**」：
    - Android：MPV 主 + ExoPlayer 回退，支持直通音频与 HDR/DV。
    - Apple：AVPlayer 主 + KSPlayer（含 LibDovi P7→P8.1、并发预读）备选，支持原生 HDR/DV、空间音频、AirPlay 与画中画字幕。
    - Windows：libmpv 主 + 系统内核备选。

---

## 2. 实验性协议（暂不全量跨端接入）

- **Navidrome（OpenSubsonic 音乐）**：实验性音乐空间，Android 与 Apple 现有实现各自保持可用，暂不作为跨端强制对齐阻塞项。
- **Peach**：实验性单用户媒体源，目前仅在 Android 端提供完整原生支持；Apple 端保留架构设计方案（`apple/docs/PEACH-PROVIDER-PLAN.md`），暂不排期全量接入。
- **电子书 / 漫画阅读器**：目前仅 Android 端支持，暂不作为全端必备模块。
