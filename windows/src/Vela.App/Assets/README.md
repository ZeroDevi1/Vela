# Vela Windows 图标

`vela-app-icon.png` 原样复制自本地 `JellyCine/branding/vela/vela-app-icon.png`，为 1024×1024 的 Vela 品牌图标母版。

`vela-app.ico` 由该母版转换，包含 16、20、24、32、40、48、64、128、256 像素版本。用于 EXE 嵌入资源、主窗口及播放器窗口；PNG 用于原生标题栏。

在仓库根目录重新生成：

```powershell
uv run --no-project --with pillow==11.3.0 python scripts/build_app_icon.py
```

构建使用已纳入项目的图标副本，不依赖 JellyCine 仓库或 Python。
