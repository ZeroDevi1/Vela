package com.vela.app.ui.components.common

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.grid.LazyGridState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.State
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vela.shared.R
import com.vela.shared.util.image.JellyfinPosterImage

private fun compactProgress(
    firstVisibleItemIndex: Int,
    firstVisibleItemScrollOffset: Int,
    compactDistancePx: Float
): Float {
    if (firstVisibleItemIndex > 0) return 1f
    if (compactDistancePx <= 0f) return 0f
    return (firstVisibleItemScrollOffset / compactDistancePx).coerceIn(0f, 1f)
}

@Composable
fun rememberCompactProgress(
    state: LazyListState,
    compactDistance: Dp
): State<Float> {
    val density = LocalDensity.current
    val compactDistancePx = with(density) { compactDistance.toPx() }
    return remember(state, compactDistancePx) {
        derivedStateOf {
            compactProgress(
                firstVisibleItemIndex = state.firstVisibleItemIndex,
                firstVisibleItemScrollOffset = state.firstVisibleItemScrollOffset,
                compactDistancePx = compactDistancePx
            )
        }
    }
}

@Composable
fun rememberCompactProgress(
    state: LazyGridState,
    compactDistance: Dp
): State<Float> {
    val density = LocalDensity.current
    val compactDistancePx = with(density) { compactDistance.toPx() }
    return remember(state, compactDistancePx) {
        derivedStateOf {
            compactProgress(
                firstVisibleItemIndex = state.firstVisibleItemIndex,
                firstVisibleItemScrollOffset = state.firstVisibleItemScrollOffset,
                compactDistancePx = compactDistancePx
            )
        }
    }
}

private fun compactChromeProgress(progress: Float): Float =
    ((progress - 0.08f) / 0.72f).coerceIn(0f, 1f)

fun Modifier.compactHeaderLogo(progress: Float): Modifier =
    graphicsLayer {
        alpha = 1f - (progress * 0.72f)
        translationY = 24.dp.toPx() * progress
        val scale = 1f - (progress * 0.08f)
        scaleX = scale
        scaleY = scale
    }

@Composable
fun CompactPageHeader(
    title: String,
    modifier: Modifier = Modifier,
    subtitle: String? = null,
    includeStatusBarsPadding: Boolean = true,
    horizontalPadding: Dp = 16.dp,
    verticalPadding: Dp = 16.dp,
    titleFontSize: TextUnit = 24.sp,
    titleFontWeight: FontWeight = FontWeight.SemiBold,
    subtitleFontSize: TextUnit = 14.sp,
    centered: Boolean = false
) {
    val horizontalAlignment = if (centered) Alignment.CenterHorizontally else Alignment.Start
    val textAlign = if (centered) TextAlign.Center else TextAlign.Start

    Surface(
        modifier = modifier
            .fillMaxWidth()
            .then(if (includeStatusBarsPadding) Modifier.statusBarsPadding() else Modifier),
        color = MaterialTheme.colorScheme.background
    ) {
        Column(
            modifier = Modifier.padding(horizontal = horizontalPadding, vertical = verticalPadding),
            horizontalAlignment = horizontalAlignment
        ) {
            Text(
                text = title,
                color = MaterialTheme.colorScheme.onSurface,
                fontSize = titleFontSize,
                fontWeight = titleFontWeight,
                textAlign = textAlign,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )

            subtitle?.takeIf { it.isNotBlank() }?.let { subtitleText ->
                Text(
                    text = subtitleText,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    fontSize = subtitleFontSize,
                    textAlign = textAlign,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.padding(top = 4.dp)
                )
            }
        }
    }
}

private fun Modifier.compactChromeMotion(visibleProgress: Float): Modifier =
    graphicsLayer {
        alpha = visibleProgress
        translationY = -10.dp.toPx() * (1f - visibleProgress)
        val scale = 0.88f + (visibleProgress * 0.12f)
        scaleX = scale
        scaleY = scale
    }

@Composable
fun CompactTopChip(
    progress: Float,
    height: Dp,
    modifier: Modifier = Modifier,
    width: Dp? = null,
    shape: Shape = RoundedCornerShape(10.dp),
    containerColor: Color = MaterialTheme.colorScheme.surfaceContainerHigh.copy(alpha = 0.92f),
    onClick: (() -> Unit)? = null,
    content: @Composable BoxScope.() -> Unit
) {
    val visibleProgress = compactChromeProgress(progress)
    if (visibleProgress <= 0f) return

    Surface(
        modifier = modifier
            .then(if (width != null) Modifier.width(width) else Modifier)
            .height(height)
            .compactChromeMotion(visibleProgress)
            .then(if (onClick != null) Modifier.clickable(onClick = onClick) else Modifier),
        shape = shape,
        color = containerColor,
        tonalElevation = 0.dp,
        shadowElevation = 0.dp
    ) {
        Box(
            modifier = if (width != null) {
                Modifier.fillMaxSize()
            } else {
                Modifier.fillMaxHeight()
            },
            contentAlignment = Alignment.Center,
            content = content
        )
    }
}

@Composable
fun CompactTopLogo(
    imageUrl: String,
    contentDescription: String?,
    progress: State<Float>,
    isTablet: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    width: Dp = if (isTablet) 122.dp else 92.dp,
    height: Dp = if (isTablet) 48.dp else 36.dp,
    shape: Shape = RoundedCornerShape(10.dp),
    contentScale: ContentScale = ContentScale.Fit,
    horizontalImagePadding: Dp = 10.dp,
    verticalImagePadding: Dp = 7.dp,
    overlayTitle: String? = null
) {
    val context = LocalContext.current
    val isLightTheme = MaterialTheme.colorScheme.background.luminance() > 0.5f
    // ClearLogo 资源多为白色透明 PNG，浅色模式下采用深曜石色胶囊底确保清晰可见。
    val logoChipContainer = if (isLightTheme) {
        Color(0xFF171B26).copy(alpha = 0.90f)
    } else {
        MaterialTheme.colorScheme.surfaceContainerHigh.copy(alpha = 0.92f)
    }

    CompactTopChip(
        modifier = modifier
            .statusBarsPadding()
            .padding(start = 16.dp, top = 10.dp),
        progress = progress.value,
        width = width,
        height = height,
        shape = shape,
        containerColor = logoChipContainer,
        onClick = onClick
    ) {
        JellyfinPosterImage(
            imageUrl = imageUrl,
            contentDescription = contentDescription,
            modifier = Modifier
                .fillMaxSize()
                .padding(horizontal = horizontalImagePadding, vertical = verticalImagePadding),
            context = context,
            contentScale = contentScale,
            alignment = Alignment.Center
        )
        overlayTitle?.let { title ->
            Text(
                text = title,
                color = Color.White.copy(alpha = 0.78f),
                fontSize = if (isTablet) 10.sp else 8.sp,
                fontWeight = FontWeight.SemiBold,
                textAlign = TextAlign.Center,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .padding(horizontal = 5.dp, vertical = 3.dp)
            )
        }
    }
}

@Composable
fun CompactTopText(
    text: String,
    progress: State<Float>,
    isTablet: Boolean,
    modifier: Modifier = Modifier,
    onClick: (() -> Unit)? = null,
    alignEnd: Boolean = false,
    maxWidth: Dp? = if (alignEnd) null else if (isTablet) 220.dp else 148.dp,
    fontSize: TextUnit = if (isTablet) 14.sp else 12.sp,
    color: Color = MaterialTheme.colorScheme.onSurface.copy(alpha = if (alignEnd) 0.9f else 0.86f),
    fontWeight: FontWeight = FontWeight.SemiBold
) {
    val chipModifier = modifier
        .then(
            if (alignEnd) {
                Modifier.statusBarsPadding().padding(end = 16.dp, top = 10.dp)
            } else {
                Modifier.statusBarsPadding().padding(start = 16.dp, top = 10.dp)
            }
        )
        .then(if (maxWidth != null) Modifier.widthIn(max = maxWidth) else Modifier)

    CompactTopChip(
        modifier = chipModifier,
        progress = progress.value,
        width = null,
        height = if (isTablet) 48.dp else 36.dp,
        shape = RoundedCornerShape(999.dp),
        onClick = onClick
    ) {
        Text(
            text = text,
            color = color,
            fontSize = fontSize,
            fontWeight = fontWeight,
            textAlign = TextAlign.Center,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(horizontal = if (isTablet) 16.dp else 12.dp)
        )
    }
}

@Composable
fun AwardsCompactHeader(
    title: String,
    onBack: (() -> Unit)?,
    modifier: Modifier = Modifier,
    trailing: @Composable () -> Unit = {}
) {
    Box(modifier = modifier.fillMaxWidth()) {
        CompactPageHeader(
            title = title,
            centered = true,
            titleFontSize = 20.sp,
            horizontalPadding = 52.dp,
            verticalPadding = 14.dp
        )
        if (onBack != null) {
            IconButton(
                onClick = onBack,
                modifier = Modifier
                    .align(Alignment.TopStart)
                    .statusBarsPadding()
                    .padding(start = 4.dp, top = 6.dp)
                    .size(36.dp)
            ) {
                Icon(
                    imageVector = Icons.AutoMirrored.Filled.ArrowBack,
                    contentDescription = stringResource(R.string.cd_back_button),
                    tint = MaterialTheme.colorScheme.onSurface
                )
            }
        }
        Box(
            modifier = Modifier
                .align(Alignment.TopEnd)
                .statusBarsPadding()
                .padding(end = 16.dp, top = 10.dp)
        ) {
            trailing()
        }
    }
}
/**
 * 沉浸式页面顶部的渐显遮罩：内容滚到状态栏与悬浮按钮下方时，用主题背景色由上至下渐隐，
 * 保证状态栏图标和悬浮按钮的可读性；页面处于顶部（大图区）时完全透明，不遮挡画面。
 *
 * 放在滚动内容之上、悬浮按钮之下。
 *
 * @param progress 0 表示在顶部、1 表示已滚过大图；通常来自 [rememberCompactProgress]
 * @param chromeHeight 状态栏下方悬浮按钮区的高度
 */
@Composable
fun BoxScope.TopChromeScrim(
    progress: () -> Float,
    chromeHeight: Dp = 64.dp
) {
    val background = androidx.compose.material3.MaterialTheme.colorScheme.background
    val brush = remember(background) {
        androidx.compose.ui.graphics.Brush.verticalGradient(
            0f to background.copy(alpha = 0.96f),
            0.6f to background.copy(alpha = 0.82f),
            1f to Color.Transparent
        )
    }
    Box(
        modifier = Modifier
            .align(Alignment.TopCenter)
            .fillMaxWidth()
            .graphicsLayer { alpha = progress() }
            .background(brush)
            .statusBarsPadding()
            .height(chromeHeight + 20.dp)
    )
}
