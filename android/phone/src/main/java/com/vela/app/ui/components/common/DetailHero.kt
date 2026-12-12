package com.vela.app.ui.components.common

import android.net.Uri
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.BiasAlignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.vela.shared.ui.components.common.WatchedActionButton
import com.vela.shared.R
import com.vela.shared.util.image.JellyfinPosterImage

enum class DetailBackdropHeroStyle {
    Default,
    TabletBackdrop
}

private data class DetailBackdropHeroStyleSpec(
    val imageAlignment: Alignment,
    val bottomFadeHeight: Dp,
    val overlayGradient: Array<Pair<Float, Color>>,
    val bottomFadeGradient: Array<Pair<Float, Color>>
)

private val detailHeroOverlayGradient = arrayOf(
    0.0f to Color.Transparent,
    0.74f to Color.Transparent,
    0.84f to Color.Black.copy(alpha = 0.04f),
    0.91f to Color.Black.copy(alpha = 0.10f),
    0.96f to Color.Black.copy(alpha = 0.18f),
    1.0f to Color.Black.copy(alpha = 0.28f)
)

private val detailHeroBottomFadeGradient = arrayOf(
    0.0f to Color.Transparent,
    0.28f to Color.Transparent,
    0.52f to Color.Black.copy(alpha = 0.03f),
    0.70f to Color.Black.copy(alpha = 0.09f),
    0.84f to Color.Black.copy(alpha = 0.18f),
    0.93f to Color.Black.copy(alpha = 0.34f),
    1.0f to Color.Black.copy(alpha = 0.58f)
)

private fun tabletDetailHeroOverlayGradient(canvasColor: Color, isLightTheme: Boolean): Array<Pair<Float, Color>> {
    return if (isLightTheme) {
        arrayOf(
            0.0f to canvasColor.copy(alpha = 0.24f),
            0.22f to canvasColor.copy(alpha = 0.18f),
            0.52f to canvasColor.copy(alpha = 0.44f),
            0.78f to canvasColor.copy(alpha = 0.78f),
            1.0f to canvasColor
        )
    } else {
        arrayOf(
            0.0f to canvasColor.copy(alpha = 0.28f),
            0.22f to canvasColor.copy(alpha = 0.22f),
            0.52f to canvasColor.copy(alpha = 0.38f),
            0.78f to canvasColor.copy(alpha = 0.58f),
            1.0f to canvasColor.copy(alpha = 0.86f)
        )
    }
}

private fun tabletDetailHeroBottomFadeGradient(canvasColor: Color): Array<Pair<Float, Color>> = arrayOf(
    0.0f to Color.Transparent,
    0.14f to canvasColor.copy(alpha = 0.18f),
    0.38f to canvasColor.copy(alpha = 0.44f),
    0.68f to canvasColor.copy(alpha = 0.76f),
    1.0f to canvasColor
)

private fun tabletDetailHeroSideScrim(canvasColor: Color, isLightTheme: Boolean): Array<Pair<Float, Color>> {
    return if (isLightTheme) {
        arrayOf(
            0.0f to canvasColor.copy(alpha = 0.90f),
            0.34f to canvasColor.copy(alpha = 0.62f),
            0.64f to canvasColor.copy(alpha = 0.18f),
            1.0f to Color.Transparent
        )
    } else {
        arrayOf(
            0.0f to canvasColor.copy(alpha = 0.58f),
            0.38f to canvasColor.copy(alpha = 0.22f),
            0.68f to canvasColor.copy(alpha = 0.06f),
            1.0f to Color.Transparent
        )
    }
}

private fun overlayStartPos(
    startFraction: Float,
    canvasColor: Color,
    isLightTheme: Boolean
): Array<Pair<Float, Color>> {
    val clampedStartFraction = startFraction.coerceIn(0f, 1f)
    return if (isLightTheme) {
        arrayOf(
            0.0f to Color.Transparent,
            clampedStartFraction to Color.Transparent,
            (clampedStartFraction + 0.06f).coerceIn(0f, 1f) to canvasColor.copy(alpha = 0.22f),
            (clampedStartFraction + 0.14f).coerceIn(0f, 1f) to canvasColor.copy(alpha = 0.56f),
            (clampedStartFraction + 0.24f).coerceIn(0f, 1f) to canvasColor.copy(alpha = 0.86f),
            1.0f to canvasColor
        )
    } else {
        arrayOf(
            0.0f to Color.Transparent,
            clampedStartFraction to Color.Transparent,
            (clampedStartFraction + 0.06f).coerceIn(0f, 1f) to canvasColor.copy(alpha = 0.08f),
            (clampedStartFraction + 0.14f).coerceIn(0f, 1f) to canvasColor.copy(alpha = 0.18f),
            (clampedStartFraction + 0.24f).coerceIn(0f, 1f) to canvasColor.copy(alpha = 0.28f),
            1.0f to canvasColor.copy(alpha = 0.34f)
        )
    }
}

private fun detailBackdropHeroStyleSpec(
    style: DetailBackdropHeroStyle,
    canvasColor: Color,
    isLightTheme: Boolean
): DetailBackdropHeroStyleSpec {
    return when (style) {
        DetailBackdropHeroStyle.Default -> DetailBackdropHeroStyleSpec(
            imageAlignment = Alignment.Center,
            bottomFadeHeight = 124.dp,
            overlayGradient = detailHeroOverlayGradient,
            bottomFadeGradient = detailHeroBottomFadeGradient
        )
        DetailBackdropHeroStyle.TabletBackdrop -> DetailBackdropHeroStyleSpec(
            imageAlignment = BiasAlignment(0f, 0.06f),
            bottomFadeHeight = 280.dp,
            overlayGradient = tabletDetailHeroOverlayGradient(canvasColor, isLightTheme),
            bottomFadeGradient = tabletDetailHeroBottomFadeGradient(canvasColor)
        )
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
fun DetailBackdropHero(
    imageUrl: String?,
    contentDescription: String?,
    heroHeight: Dp,
    modifier: Modifier = Modifier,
    style: DetailBackdropHeroStyle = DetailBackdropHeroStyle.Default,
    bottomFadeHeight: Dp? = null,
    fallbackColor: Color = MaterialTheme.colorScheme.surfaceContainerHigh,
    imageAlignment: Alignment? = null,
    contentFadeStartFraction: Float? = null,
    overlayGradient: Array<Pair<Float, Color>>? = null,
    bottomFadeGradient: Array<Pair<Float, Color>>? = null,
    onErrorStateChange: (Boolean) -> Unit = {},
    onImageClick: (() -> Unit)? = null,
    onImageLongClick: (() -> Unit)? = null,
    overlayContent: @Composable BoxScope.() -> Unit = {}
) {
    val context = LocalContext.current
    val canvasColor = MaterialTheme.colorScheme.background
    val isLightTheme = canvasColor.luminance() > 0.5f
    val styleSpec = detailBackdropHeroStyleSpec(style, canvasColor, isLightTheme)
    val resolvedBottomFadeHeight = bottomFadeHeight ?: styleSpec.bottomFadeHeight
    val resolvedImageAlignment = imageAlignment ?: styleSpec.imageAlignment
    val overlayGrad = when {
        contentFadeStartFraction != null -> overlayStartPos(contentFadeStartFraction, canvasColor, isLightTheme)
        overlayGradient != null -> overlayGradient
        else -> styleSpec.overlayGradient
    }
    val resolvedBottomFadeGradient = bottomFadeGradient ?: styleSpec.bottomFadeGradient

    Box(
        modifier = modifier
            .fillMaxWidth()
            .height(heroHeight)
    ) {
        if (imageUrl != null) {
            val imageInteraction = if (onImageClick != null || onImageLongClick != null) {
                Modifier
                    .combinedClickable(
                        onClickLabel = if (onImageClick != null) stringResource(R.string.image_viewer_open) else null,
                        onLongClickLabel = if (onImageLongClick != null) stringResource(R.string.image_save_action) else null,
                        onLongClick = onImageLongClick,
                        onClick = { onImageClick?.invoke() }
                    )
                    .onSecondaryClick(enabled = onImageLongClick != null) {
                        onImageLongClick?.invoke()
                    }
            } else {
                Modifier
            }
            JellyfinPosterImage(
                imageUrl = imageUrl,
                contentDescription = contentDescription,
                modifier = Modifier.fillMaxSize().then(imageInteraction),
                context = context,
                contentScale = ContentScale.Crop,
                alignment = resolvedImageAlignment,
                onErrorStateChange = onErrorStateChange
            )
        } else {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(fallbackColor)
            )
        }

        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(
                    Brush.verticalGradient(
                        colorStops = overlayGrad
                    )
                )
        )

        if (style == DetailBackdropHeroStyle.TabletBackdrop) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(
                        Brush.horizontalGradient(
                            colorStops = tabletDetailHeroSideScrim(canvasColor, isLightTheme)
                        )
                    )
            )
        }

        Box(
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .fillMaxWidth()
                .height(resolvedBottomFadeHeight)
                .background(
                    Brush.verticalGradient(
                        colorStops = resolvedBottomFadeGradient
                    )
                )
        )

        overlayContent()
    }
}

/** 详情页铺满用的填充尺寸会裁图，查看时保留图片比例和服务器的缓存标签。 */
internal fun detailHeroPreviewUrl(imageUrl: String): String {
    val uri = Uri.parse(imageUrl)
    if (!uri.isHierarchical || uri.getQueryParameter("fillWidth") == null ||
        uri.getQueryParameter("fillHeight") == null
    ) return imageUrl

    return uri.buildUpon().clearQuery().apply {
        uri.queryParameterNames
            .filterNot { it == "fillWidth" || it == "fillHeight" }
            .forEach { name -> uri.getQueryParameters(name).forEach { appendQueryParameter(name, it) } }
        appendQueryParameter("maxWidth", "2560")
    }.build().toString()
}

@Composable
fun BoxScope.DetailHeroCastButtonOverlay(
    showWatchedButton: Boolean,
    isWatched: Boolean,
    onWatchedClick: () -> Unit,
    onCastButtonClick: () -> Unit
) {
    Row(
        modifier = Modifier
            .align(Alignment.TopEnd)
            .statusBarsPadding()
            .padding(top = 12.dp, end = 14.dp),
        horizontalArrangement = Arrangement.spacedBy(4.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        if (showWatchedButton) {
            WatchedActionButton(
                isWatched = isWatched,
                onClick = onWatchedClick
            )
        }
        ScreenCastButton(onConnectedClick = onCastButtonClick)
    }
}
