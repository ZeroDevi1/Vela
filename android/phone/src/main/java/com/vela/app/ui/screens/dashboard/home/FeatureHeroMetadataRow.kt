package com.vela.app.ui.screens.dashboard.home

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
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
    isPosterStyle: Boolean = false,
    horizontalAlignment: Alignment.Horizontal = Alignment.Start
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

    // 统一轻盈单行元数据（与 Apple 端 `CarouselMetadataRow` 一致）：避免重黑胶囊压低画面通透感。
    Row(
        horizontalArrangement = Arrangement.spacedBy(8.dp, horizontalAlignment),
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
        if (!certificateText.isNullOrBlank()) {
            Surface(
                shape = CircleShape,
                color = Color.White.copy(alpha = 0.16f),
                border = BorderStroke(0.6.dp, Color.White.copy(alpha = 0.42f))
            ) {
                Text(
                    text = certificateText,
                    style = MaterialTheme.typography.labelSmall,
                    color = Color.White.copy(alpha = 0.95f),
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    softWrap = false,
                    modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                )
            }
        }
    }
}
