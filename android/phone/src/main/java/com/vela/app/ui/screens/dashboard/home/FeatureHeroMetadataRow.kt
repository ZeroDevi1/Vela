package com.vela.app.ui.screens.dashboard.home

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Star
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.vela.data.model.BaseItemDto
import java.util.Locale

@Composable
internal fun FeatureHeroMetadataRow(
    item: BaseItemDto,
    isCompactHero: Boolean,
    metaAlpha: Float,
    metaOffset: Float,
    isPosterStyle: Boolean = false
) {
    val ratingText = item.communityRating?.takeIf { it > 0f }?.let { String.format(Locale.US, "%.1f", it) }
    val resolvedYear = item.productionYear ?: item.premiereDate
        ?.take(4)
        ?.toIntOrNull()
    val genres = item.genres.orEmpty().take(3)
    val certificateText = item.officialRating?.takeIf { it.isNotBlank() }
    val hasMetaRow = !ratingText.isNullOrBlank() ||
        resolvedYear != null ||
        genres.isNotEmpty() ||
        !certificateText.isNullOrBlank()

    if (!hasMetaRow) return

    if (isPosterStyle) {
        // 竖版海报卡底部采用轻盈单行元数据（与 iOS 首页轮播一致），避免重胶囊遮挡海报主体。
        Row(
            horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.CenterHorizontally),
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier
                .fillMaxWidth()
                .graphicsLayer(
                    alpha = metaAlpha,
                    translationY = metaOffset
                )
        ) {
            if (!ratingText.isNullOrBlank()) {
                Row(
                    horizontalArrangement = Arrangement.spacedBy(3.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Star,
                        contentDescription = null,
                        tint = Color(0xFFFFCA28),
                        modifier = Modifier.size(14.dp)
                    )
                    Text(
                        text = ratingText,
                        style = MaterialTheme.typography.labelMedium,
                        color = Color.White,
                        fontWeight = FontWeight.SemiBold,
                        maxLines = 1,
                        softWrap = false
                    )
                }
            }
            if (resolvedYear != null) {
                Text(
                    text = resolvedYear.toString(),
                    style = MaterialTheme.typography.labelMedium,
                    color = Color.White.copy(alpha = 0.92f),
                    fontWeight = FontWeight.Medium,
                    maxLines = 1,
                    softWrap = false
                )
            }
            if (genres.isNotEmpty()) {
                Text(
                    text = genres.joinToString("/"),
                    style = MaterialTheme.typography.labelMedium,
                    color = Color.White.copy(alpha = 0.88f),
                    fontWeight = FontWeight.Normal,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f, fill = false)
                )
            }
        }
        return
    }

    val metaSpacing = if (isCompactHero) 6.dp else 8.dp
    val pillBg = Color(0xFF15171D).copy(alpha = 0.66f)
    val pillBorder = Color.White.copy(alpha = 0.16f)

    Row(
        horizontalArrangement = Arrangement.spacedBy(
            space = metaSpacing,
            alignment = Alignment.CenterHorizontally
        ),
        verticalAlignment = Alignment.CenterVertically,
        modifier = Modifier
            .fillMaxWidth()
            .graphicsLayer(
                alpha = metaAlpha,
                translationY = metaOffset
            )
    ) {
        if (!ratingText.isNullOrBlank()) {
            Surface(
                shape = CircleShape,
                color = pillBg,
                border = BorderStroke(0.75.dp, pillBorder)
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp),
                    horizontalArrangement = Arrangement.spacedBy(3.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Star,
                        contentDescription = null,
                        tint = Color(0xFFFFC107),
                        modifier = Modifier.size(12.dp)
                    )
                    Text(
                        text = ratingText,
                        style = MaterialTheme.typography.labelSmall,
                        color = Color.White,
                        fontWeight = FontWeight.SemiBold,
                        maxLines = 1,
                        softWrap = false
                    )
                }
            }
        }
        if (resolvedYear != null) {
            Surface(
                shape = CircleShape,
                color = pillBg,
                border = BorderStroke(0.75.dp, pillBorder)
            ) {
                Text(
                    text = resolvedYear.toString(),
                    style = MaterialTheme.typography.labelSmall,
                    color = Color.White.copy(alpha = 0.92f),
                    fontWeight = FontWeight.Medium,
                    maxLines = 1,
                    softWrap = false,
                    modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp)
                )
            }
        }
        if (genres.isNotEmpty()) {
            Surface(
                shape = CircleShape,
                color = pillBg,
                border = BorderStroke(0.75.dp, pillBorder),
                modifier = if (isCompactHero) {
                    Modifier.widthIn(max = 148.dp)
                } else {
                    Modifier.weight(1f, fill = false)
                }
            ) {
                Text(
                    text = genres.joinToString("/"),
                    style = MaterialTheme.typography.labelSmall,
                    color = Color.White.copy(alpha = 0.90f),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp)
                )
            }
        }
        if (!certificateText.isNullOrBlank()) {
            Surface(
                shape = RoundedCornerShape(6.dp),
                color = pillBg,
                border = BorderStroke(0.75.dp, Color.White.copy(alpha = 0.34f))
            ) {
                Text(
                    text = certificateText,
                    style = MaterialTheme.typography.labelSmall,
                    color = Color.White.copy(alpha = 0.95f),
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    softWrap = false,
                    modifier = Modifier.padding(horizontal = 6.dp, vertical = 3.dp)
                )
            }
        }
    }
}
