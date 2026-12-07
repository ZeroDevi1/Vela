package com.vela.app.ui.screens.dashboard.home

import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.vela.shared.preferences.Preferences

internal data class FeatureHeroSizing(
    val height: Dp,
    val logoHeight: Dp,
    val logoWidthFraction: Float,
    val logoFallbackHeight: Dp,
    val contentHorizontalPadding: Dp,
    val contentVerticalPadding: Dp,
    val contentSpacing: Dp,
    val bottomFadeHeight: Dp,
    val lowerGradientAlpha: Float,
    val bottomGradientAlpha: Float,
    val bottomEdgeHeight: Dp,
    val bottomEdgeAlpha: Float,
    val vignetteAlpha: Float,
    val backdropParallaxMultiplier: Float,
    val backdropScale: Float,
    val cardWidthFraction: Float,
    val cardCornerRadius: Dp,
    val carouselTopPadding: Dp,
    val carouselHorizontalPadding: Dp,
    val carouselItemSpacing: Dp,
    val isPortraitPoster: Boolean = false
)

internal val FeatureHeroSizing.isCompact: Boolean
    get() = cardWidthFraction < 1f

private fun FeatureHeroSizing.viewportWidth(screenWidth: Dp): Dp {
    return screenWidth - (carouselHorizontalPadding * 2f)
}

internal fun FeatureHeroSizing.compactCardWidth(screenWidth: Dp): Dp? {
    val viewportWidth = viewportWidth(screenWidth)
    if (!isCompact) return viewportWidth.coerceAtLeast(240.dp)

    if (isPortraitPoster) {
        val maxPortraitWidth = height * (2f / 3f)
        return (viewportWidth * cardWidthFraction)
            .coerceAtMost(maxPortraitWidth)
            .coerceIn(180.dp, 340.dp)
    }

    return (viewportWidth * cardWidthFraction)
        .coerceAtMost(height * 2.4f)
        .coerceAtMost(560.dp)
}

internal fun FeatureHeroSizing.initialCarouselIndex(infiniteStartIndex: Int): Int {
    return infiniteStartIndex
}

internal fun FeatureHeroSizing.initialCarouselScrollOffsetPx(
    screenWidth: Dp,
    cardWidth: Dp?,
    density: Density
): Int {
    return 0
}

internal fun featureHeroSizing(
    heightMode: String,
    screenHeight: Dp,
    artworkStyle: String = Preferences.FEATURE_CAROUSEL_STYLE_POSTER,
    screenWidth: Dp = 400.dp
): FeatureHeroSizing {
    val isWideScreen = screenWidth >= 600.dp
    val scale = when (heightMode) {
        Preferences.FEATURE_CAROUSEL_HEIGHT_SMALL -> 0.82f
        Preferences.FEATURE_CAROUSEL_HEIGHT_MEDIUM -> 0.92f
        else -> 1.0f
    }
    val horizontalMargin = if (isWideScreen) 24.dp else 16.dp
    val usePortraitStage = !isWideScreen && artworkStyle == Preferences.FEATURE_CAROUSEL_STYLE_POSTER

    // Vela 影院展台（Framed Cinema Stage）：全画幅均以对齐页边距的大圆角画框呈现，
    // 顶部栏稳定排布在画框上方，不遮挡影片画面并确保首屏下方内容自然露出。
    val stageHeight = when {
        isWideScreen -> (screenHeight * 0.46f).coerceIn(320.dp, 430.dp) * scale
        usePortraitStage -> (screenHeight * 0.46f).coerceIn(340.dp, 420.dp) * scale
        else -> (screenHeight * 0.34f).coerceIn(250.dp, 320.dp) * scale
    }

    return FeatureHeroSizing(
        height = stageHeight,
        logoHeight = (if (isWideScreen) 72.dp else 54.dp) * scale,
        logoWidthFraction = if (isWideScreen) 0.56f else 0.72f,
        logoFallbackHeight = if (isWideScreen) 28.dp else 24.dp,
        contentHorizontalPadding = if (isWideScreen) 26.dp else 18.dp,
        contentVerticalPadding = if (isWideScreen) 22.dp else 16.dp,
        contentSpacing = if (isWideScreen) 8.dp else 6.dp,
        bottomFadeHeight = if (isWideScreen) 72.dp else 52.dp,
        lowerGradientAlpha = 0.38f,
        bottomGradientAlpha = 0.86f,
        bottomEdgeHeight = 0.dp,
        bottomEdgeAlpha = 0f,
        vignetteAlpha = 0.14f,
        backdropParallaxMultiplier = 0f,
        backdropScale = 1.0f,
        cardWidthFraction = 1f,
        cardCornerRadius = if (isWideScreen) 26.dp else 22.dp,
        carouselTopPadding = 4.dp,
        carouselHorizontalPadding = horizontalMargin,
        carouselItemSpacing = if (isWideScreen) 16.dp else 12.dp,
        isPortraitPoster = usePortraitStage
    )
}
