# Seerr 分类标志

这 6 个 SVG 原样复制自 JellyCine 的 `shared/src/androidMain/assets/logos/`：Marvel Studios、Disney+、Discovery+、Cinemax、NBC、Peacock。其余分类沿用 Android `SeerrCatalog.kt` 中的 TMDB 标志地址和颜色参数。

构建与发布均复制本目录的 SVG；应用通过 `ms-appx:///Assets/seerr-logos/` 加载。名称、ID、来源顺序及图像地址集中在 `Vela.Domain/SeerrBrands.cs`。标志只表示分类，不表示片库已有资源或用户订阅状态。
