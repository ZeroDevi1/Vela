package com.vela.app.ui.screens.detail

import com.vela.app.ui.screens.peach.PeachEntityActions
import com.vela.data.peach.PeachIds
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.CalendarMonth
import androidx.compose.material.icons.rounded.Movie
import androidx.compose.material.icons.rounded.Person
import androidx.compose.material.icons.rounded.Place
import androidx.compose.material.icons.rounded.Tv
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.media3.common.util.UnstableApi
import com.vela.shared.R
import com.vela.shared.ui.components.common.PosterCountBadge
import com.vela.shared.ui.components.common.ShimmerEffect
import com.vela.shared.util.image.JellyfinPosterImage
import com.vela.shared.util.image.imageTagFor
import com.vela.shared.util.image.rememberImageUrl
import com.vela.data.model.BaseItemDto
import com.vela.data.model.SeerrRecommendationTitle
import com.vela.data.model.SeerrItemIds
import com.vela.data.repository.MediaRepository
import com.vela.data.repository.MediaRepositoryProvider
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.SeerrRepository
import com.vela.app.ui.components.common.BackButton
import com.vela.app.ui.components.common.ImageSaveBottomSheet
import com.vela.app.ui.components.common.ImageViewer
import com.vela.app.ui.components.common.SeerTitlesRow
import com.vela.app.ui.components.common.fetchSeerDirectedTitlesForTmdbPerson
import com.vela.app.ui.components.common.onSecondaryClick
import com.vela.app.ui.components.common.rememberImageSaveAction
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import java.time.LocalDate
import java.time.Period

@UnstableApi
@Composable
fun PersonScreenContainer(
    personId: String,
    onBackPressed: () -> Unit = {},
    onItemClick: (String) -> Unit = {},
    onPlayItem: (String) -> Unit = {},
    onOpenPeachPage: (page: String, arg: String?, title: String?) -> Unit = { _, _, _ -> }
) {
    val context = LocalContext.current
    val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }
    val authRepository = remember { AuthRepositoryProvider.getInstance(context) }
    val seerrRepository = remember(context) { SeerrRepository(context) }
    val activeServerId by authRepository.getActiveServerId()
        .collectAsState(initial = authRepository.getActiveSessionSnapshot().activeServerId)
    val seerTmdbId = remember(personId) { SeerrItemIds.personTmdbId(personId) }
    val cachedPerson = remember(personId, activeServerId) {
        DetailPageCache.person(personId, activeServerId)
    }

    var person by remember(personId, activeServerId) { mutableStateOf(cachedPerson?.person) }
    var relatedTitles by remember(personId, activeServerId) {
        mutableStateOf(cachedPerson?.relatedTitles.orEmpty())
    }
    var seerrRelatedTitles by remember(personId, activeServerId) {
        mutableStateOf(cachedPerson?.seerrRelatedTitles.orEmpty())
    }
    var isLoading by remember(personId, activeServerId) {
        mutableStateOf(cachedPerson?.hasContent != true)
    }
    var hasError by remember(personId, activeServerId) { mutableStateOf(false) }
    var expandedWorksType by rememberSaveable(personId) { mutableStateOf<String?>(null) }
    val playScope = rememberCoroutineScope()

    val movies = remember(relatedTitles) {
        relatedTitles
            .filter { it.type?.equals("Movie", ignoreCase = true) == true }
            .sortedByDescending { it.productionYear ?: Int.MIN_VALUE }
    }
    val shows = remember(relatedTitles) {
        relatedTitles
            .filter { it.type?.equals("Series", ignoreCase = true) == true }
            .sortedByDescending { it.productionYear ?: Int.MIN_VALUE }
    }
    val episodes = remember(relatedTitles) {
        relatedTitles
            .filter { it.type?.equals("Episode", ignoreCase = true) == true }
            .sortedByDescending { it.productionYear ?: Int.MIN_VALUE }
    }
    val expandedWorks = when (expandedWorksType) {
        "Movie" -> movies
        "Series" -> shows
        "Episode" -> episodes
        else -> null
    }

    LaunchedEffect(personId, activeServerId) {
        val hadContent = person != null ||
            relatedTitles.isNotEmpty() ||
            seerrRelatedTitles.isNotEmpty()
        if (!hadContent) {
            isLoading = true
        }
        hasError = false

        try {
            if (seerTmdbId != null) {
                val scopeId = activeServerId?.takeIf { it.isNotBlank() }
                if (scopeId == null) {
                    if (!hadContent) {
                        person = null
                        relatedTitles = emptyList()
                        seerrRelatedTitles = emptyList()
                        hasError = true
                    }
                } else {
                    val (personResult, directedTitles) = coroutineScope {
                        val personDeferred = async { seerrRepository.getPersonDetails(scopeId, seerTmdbId) }
                        val directedTitlesDeferred = async {
                            fetchSeerDirectedTitlesForTmdbPerson(
                                personTmdbId = seerTmdbId,
                                activeServerId = activeServerId,
                                seerrRepository = seerrRepository
                            )
                        }
                        personDeferred.await() to directedTitlesDeferred.await()
                    }

                    person = personResult.getOrNull()
                    relatedTitles = emptyList()
                    seerrRelatedTitles = directedTitles
                    hasError = person == null
                    if (person != null || directedTitles.isNotEmpty()) {
                        DetailPageCache.putPerson(
                            personId = personId,
                            serverId = activeServerId,
                            snapshot = DetailPageCache.PersonSnapshot(
                                person = person,
                                relatedTitles = emptyList(),
                                seerrRelatedTitles = directedTitles
                            )
                        )
                    }
                }
            } else {
                val (personResult, relatedResult) = coroutineScope {
                    val personDeferred = async { mediaRepository.getItemById(personId) }
                    val relatedDeferred = async { mediaRepository.getItemsForPerson(personId) }
                    personDeferred.await() to relatedDeferred.await()
                }

                person = personResult.getOrNull()
                relatedTitles = relatedResult.getOrDefault(emptyList())
                seerrRelatedTitles = emptyList()
                hasError = person == null
                if (person != null || relatedTitles.isNotEmpty()) {
                    DetailPageCache.putPerson(
                        personId = personId,
                        serverId = activeServerId,
                        snapshot = DetailPageCache.PersonSnapshot(
                            person = person,
                            relatedTitles = relatedTitles,
                            seerrRelatedTitles = emptyList()
                        )
                    )
                }
            }
        } catch (_: Exception) {
            if (!hadContent) {
                hasError = true
                person = null
                relatedTitles = emptyList()
                seerrRelatedTitles = emptyList()
            }
        } finally {
            isLoading = false
        }
    }

    BackHandler(enabled = expandedWorksType != null) {
        expandedWorksType = null
    }

    val expanded = expandedWorks
    if (expandedWorksType != null) {
        PersonWorksScreen(
            title = person?.name.orEmpty().ifBlank {
                stringResource(R.string.detail_person_unknown)
            },
            items = expanded.orEmpty(),
            mediaRepository = mediaRepository,
            onBackPressed = { expandedWorksType = null },
            onItemClick = onItemClick,
            onPlayClick = { item ->
                playScope.launch {
                    val playableId = mediaRepository.resolvePlayableItemId(item).getOrNull()
                        ?: item.id
                    if (!playableId.isNullOrBlank()) {
                        onPlayItem(playableId)
                    }
                }
            }
        )
    } else {
        PersonScreen(
            person = person,
            relatedTitles = relatedTitles,
            seerrRelatedTitles = seerrRelatedTitles,
            isLoading = isLoading,
            hasError = hasError,
            mediaRepository = mediaRepository,
            onBackPressed = onBackPressed,
            onItemClick = onItemClick,
            onOpenPeachPage = onOpenPeachPage,
            onExpandWorks = { type ->
                expandedWorksType = type.takeIf { it.isNotBlank() }
            }
        )
    }
}

@Composable
private fun PersonScreen(
    person: BaseItemDto?,
    relatedTitles: List<BaseItemDto>,
    seerrRelatedTitles: List<SeerrRecommendationTitle>,
    isLoading: Boolean,
    hasError: Boolean,
    mediaRepository: MediaRepository,
    onBackPressed: () -> Unit,
    onItemClick: (String) -> Unit,
    onOpenPeachPage: (page: String, arg: String?, title: String?) -> Unit,
    onExpandWorks: (String) -> Unit
) {
    val movies = remember(relatedTitles) {
        relatedTitles
            .filter { it.type?.equals("Movie", ignoreCase = true) == true }
            .sortedByDescending { it.productionYear ?: Int.MIN_VALUE }
    }
    val shows = remember(relatedTitles) {
        relatedTitles
            .filter { it.type?.equals("Series", ignoreCase = true) == true }
            .sortedByDescending { it.productionYear ?: Int.MIN_VALUE }
    }
    val episodes = remember(relatedTitles) {
        relatedTitles
            .filter { it.type?.equals("Episode", ignoreCase = true) == true }
            .sortedByDescending { it.productionYear ?: Int.MIN_VALUE }
    }
    val moviesTitle = stringResource(R.string.movies)
    val showsTitle = stringResource(R.string.tv_shows)
    val episodesTitle = stringResource(R.string.person_works_episodes)
    val mediaSections = remember(movies, shows, episodes, moviesTitle, showsTitle, episodesTitle) {
        listOf(
            moviesTitle to movies,
            showsTitle to shows,
            episodesTitle to episodes
        ).filter { (_, items) -> items.isNotEmpty() }
    }

    val scheme = MaterialTheme.colorScheme
    val isLightTheme = scheme.background.luminance() > 0.5f

    LazyColumn(
        modifier = Modifier
            .fillMaxSize()
            .background(scheme.background),
        contentPadding = PaddingValues(bottom = 20.dp)
    ) {
        item {
            PersonHero(
                person = person,
                mediaRepository = mediaRepository,
                isLoading = isLoading,
                onBackPressed = onBackPressed
            )
        }

        item {
            if (isLoading && person == null) {
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(top = 18.dp),
                    contentAlignment = Alignment.Center
                ) {
                    CircularProgressIndicator(
                        color = scheme.primary,
                        strokeWidth = 2.5.dp
                    )
                }
            } else if (hasError) {
                Text(
                    text = stringResource(R.string.detail_person_load_failed),
                    color = scheme.onSurfaceVariant,
                    fontSize = 14.sp,
                    modifier = Modifier.padding(horizontal = 14.dp, vertical = 18.dp)
                )
            }
        }

        // Peach 实体：订阅新作（出镜者）、收藏、图集与带筛选的全部作品。
        PeachIds.entity(person?.id)?.let { (kind, entityId) ->
            item {
                PeachEntityActions(
                    kind = kind,
                    entityId = entityId,
                    name = person?.name.orEmpty(),
                    onOpenPage = onOpenPeachPage,
                    modifier = Modifier.padding(horizontal = 14.dp, vertical = 8.dp)
                )
            }
        }

        person?.overview?.takeIf { it.isNotBlank() }?.let { overview ->
            item {
                Column(modifier = Modifier.padding(horizontal = 14.dp, vertical = 16.dp)) {
                    Text(
                        text = stringResource(R.string.detail_person_about),
                        color = scheme.onSurface,
                        fontSize = 19.sp,
                        fontWeight = FontWeight.Bold
                    )
                    Spacer(modifier = Modifier.height(8.dp))
                    Surface(
                        color = if (isLightTheme) scheme.surfaceContainerLowest else scheme.surfaceContainer,
                        shape = RoundedCornerShape(16.dp),
                        border = BorderStroke(1.dp, scheme.outlineVariant.copy(alpha = if (isLightTheme) 0.65f else 0.3f))
                    ) {
                        ExpandableOverviewText(
                            overview = overview,
                            modifier = Modifier.padding(14.dp)
                        )
                    }
                }
            }
        }

        mediaSections.forEach { (title, items) ->
            item {
                RelatedTitlesSection(
                    title = title,
                    items = items,
                    mediaRepository = mediaRepository,
                    onItemClick = onItemClick,
                    onExpand = {
                        onExpandWorks(items.firstOrNull()?.type.orEmpty())
                    }
                )
            }
        }

        person?.externalUrls.orEmpty().takeIf { it.isNotEmpty() }?.let { urls ->
            item {
                ExternalLinksSection(
                    urls = urls,
                    modifier = Modifier.padding(horizontal = 14.dp)
                )
            }
        }

        if (seerrRelatedTitles.isNotEmpty()) {
            item {
                SeerTitlesRow(
                    title = "Directed Titles",
                    items = seerrRelatedTitles,
                    onItemClick = onItemClick,
                    topPadding = 14.dp,
                    verticalSpacing = 9.dp,
                    horizontalPadding = 14.dp,
                    titleFontSize = 19.sp
                )
            }
        }

        if (!isLoading && movies.isEmpty() && shows.isEmpty() && episodes.isEmpty() && seerrRelatedTitles.isEmpty() && !hasError) {
            item {
                Text(
                    text = stringResource(R.string.detail_person_no_related_titles),
                    color = scheme.onSurfaceVariant,
                    fontSize = 14.sp,
                    modifier = Modifier.padding(horizontal = 14.dp, vertical = 18.dp)
                )
            }
        }
    }
}

@Composable
private fun ExpandableOverviewText(
    overview: String,
    modifier: Modifier = Modifier
) {
    val normalizedOverview = remember(overview) { overview.replace("\r\n", "\n").trim() }
    val paragraphs = remember(normalizedOverview) {
        normalizedOverview
            .split(Regex("\\n+"))
            .map { it.trim() }
            .filter { it.isNotBlank() }
    }
    val firstParagraph = paragraphs.firstOrNull().orEmpty()
    val remainingParagraphs = remember(paragraphs) {
        if (paragraphs.size > 1) paragraphs.drop(1).joinToString("\n\n") else ""
    }
    var expanded by remember(normalizedOverview) { mutableStateOf(false) }

    val visibleText = if (expanded && remainingParagraphs.isNotBlank()) {
        "$firstParagraph\n\n$remainingParagraphs"
    } else {
        firstParagraph
    }

    val scheme = MaterialTheme.colorScheme
    Column(modifier = modifier) {
        Text(
            text = visibleText,
            color = scheme.onSurface.copy(alpha = 0.88f),
            fontSize = 14.sp,
            lineHeight = 22.sp
        )

        if (remainingParagraphs.isNotBlank()) {
            TextButton(
                onClick = { expanded = !expanded },
                contentPadding = PaddingValues(0.dp),
                modifier = Modifier.padding(top = 6.dp)
            ) {
                Text(
                    text = if (expanded) {
                        stringResource(R.string.detail_person_read_less)
                    } else {
                        stringResource(R.string.detail_person_read_more)
                    },
                    color = scheme.primary,
                    fontSize = 13.sp,
                    fontWeight = FontWeight.SemiBold
                )
            }
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun PersonHero(
    person: BaseItemDto?,
    mediaRepository: MediaRepository,
    isLoading: Boolean,
    onBackPressed: () -> Unit
) {
    val context = LocalContext.current
    val personId = person?.id
    val personImageUrl = if (!person?.imageUrl.isNullOrBlank()) {
        person?.imageUrl
    } else if (personId.isNullOrBlank()) {
        null
    } else {
        rememberImageUrl(
            itemId = personId,
            imageType = "Primary",
            width = 900,
            height = 1350,
            quality = 95,
            imageTag = person?.imageTagFor("Primary"),
            mediaRepository = mediaRepository
        )
    }

    val scheme = MaterialTheme.colorScheme
    val isLightTheme = scheme.background.luminance() > 0.5f
    var previewPortrait by remember(personImageUrl) { mutableStateOf(false) }
    var showSavePortrait by remember(personImageUrl) { mutableStateOf(false) }
    val savePortrait = rememberImageSaveAction()
    val portraitInteraction = if (!personImageUrl.isNullOrBlank()) {
        Modifier
            .combinedClickable(
                onClickLabel = stringResource(R.string.image_viewer_open),
                onLongClickLabel = stringResource(R.string.image_save_action),
                onLongClick = { showSavePortrait = true },
                onClick = { previewPortrait = true }
            )
            .onSecondaryClick { showSavePortrait = true }
    } else {
        Modifier
    }

    Box(
        modifier = Modifier
            .fillMaxWidth()
            .height(390.dp)
            .clipToBounds()
    ) {
        if (!personImageUrl.isNullOrBlank()) {
            JellyfinPosterImage(
                imageUrl = personImageUrl,
                contentDescription = person?.name,
                modifier = Modifier.fillMaxSize().then(portraitInteraction),
                contentScale = ContentScale.Crop,
                context = context
            )
        } else {
            ShimmerEffect(modifier = Modifier.fillMaxSize(), cornerRadius = 0f)
        }

        Box(
            modifier = Modifier
                .matchParentSize()
                .background(
                    Brush.verticalGradient(
                        colors = if (isLightTheme) {
                            listOf(
                                scheme.background.copy(alpha = 0.24f),
                                scheme.background.copy(alpha = 0.72f),
                                scheme.background.copy(alpha = 0.95f),
                                scheme.background
                            )
                        } else {
                            listOf(
                                scheme.background.copy(alpha = 0.22f),
                                scheme.background.copy(alpha = 0.62f),
                                scheme.background.copy(alpha = 0.92f),
                                scheme.background
                            )
                        }
                    )
                )
        )

        BackButton(
            onClick = onBackPressed,
            tonal = isLightTheme,
            modifier = Modifier.align(Alignment.TopStart)
        )

        Row(
            modifier = Modifier
                .align(Alignment.BottomStart)
                .fillMaxWidth()
                .padding(horizontal = 14.dp, vertical = 14.dp),
            verticalAlignment = Alignment.Bottom
        ) {
            Card(
                modifier = Modifier
                    .width(126.dp)
                    .height(184.dp)
                    .then(
                        if (isLightTheme) {
                            Modifier.shadow(
                                elevation = 10.dp,
                                shape = RoundedCornerShape(16.dp),
                                ambientColor = Color(0xFF0A1628).copy(alpha = 0.20f),
                                spotColor = Color(0xFF0A1628).copy(alpha = 0.24f)
                            )
                        } else Modifier
                    ),
                shape = RoundedCornerShape(16.dp),
                border = if (isLightTheme) BorderStroke(1.dp, Color.White.copy(alpha = 0.85f)) else null,
                colors = CardDefaults.cardColors(containerColor = scheme.surfaceContainerHigh)
            ) {
                Box(
                    modifier = Modifier.fillMaxSize().then(portraitInteraction),
                    contentAlignment = Alignment.Center
                ) {
                    if (!personImageUrl.isNullOrBlank()) {
                        JellyfinPosterImage(
                            imageUrl = personImageUrl,
                            contentDescription = person?.name,
                            modifier = Modifier.fillMaxSize(),
                            contentScale = ContentScale.Crop,
                            context = context
                        )
                    } else {
                        Icon(
                            imageVector = Icons.Rounded.Person,
                            contentDescription = null,
                            tint = scheme.onSurfaceVariant.copy(alpha = 0.5f),
                            modifier = Modifier.size(40.dp)
                        )
                    }
                }
            }

            Spacer(modifier = Modifier.width(12.dp))

            Column(
                modifier = Modifier
                    .weight(1f)
                    .padding(bottom = 6.dp)
            ) {
                Text(
                    text = person?.name ?: if (isLoading) {
                        stringResource(R.string.detail_person_loading)
                    } else {
                        stringResource(R.string.detail_person_unknown)
                    },
                    color = scheme.onSurface,
                    fontSize = 29.sp,
                    lineHeight = 33.sp,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                    fontWeight = FontWeight.Bold
                )

                Spacer(modifier = Modifier.height(6.dp))

                Surface(
                    shape = RoundedCornerShape(999.dp),
                    color = scheme.primaryContainer
                ) {
                    Text(
                        text = stringResource(R.string.detail_cast_and_crew),
                        color = scheme.onPrimaryContainer,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.SemiBold,
                        modifier = Modifier.padding(horizontal = 10.dp, vertical = 5.dp)
                    )
                }

                personLifeText(person)?.let { life ->
                    PersonFactRow(icon = Icons.Rounded.CalendarMonth, text = life)
                }
                person?.productionLocations?.firstOrNull { it.isNotBlank() }?.let { place ->
                    PersonFactRow(icon = Icons.Rounded.Place, text = place)
                }
            }
        }
    }

    if (previewPortrait && !personImageUrl.isNullOrBlank()) {
        ImageViewer(personImageUrl, person?.name) { previewPortrait = false }
    }
    if (showSavePortrait && !personImageUrl.isNullOrBlank()) {
        ImageSaveBottomSheet(
            onSave = { savePortrait(personImageUrl, person?.name) },
            onDismiss = { showSavePortrait = false }
        )
    }
}

/** 人物头部的一行资料（生卒、出生地）：图标 + 文字。 */
@Composable
private fun PersonFactRow(icon: ImageVector, text: String) {
    val scheme = MaterialTheme.colorScheme
    Row(
        modifier = Modifier.padding(top = 8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Icon(
            imageVector = icon,
            contentDescription = null,
            tint = scheme.onSurfaceVariant,
            modifier = Modifier.size(15.dp)
        )
        Spacer(modifier = Modifier.width(6.dp))
        Text(
            text = text,
            color = scheme.onSurface.copy(alpha = 0.84f),
            fontSize = 13.sp,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis
        )
    }
}

/**
 * 生卒文字，与 iOS 版人物页一致：在世为「1990/05/16 出生（35 岁）」，已故为「1930/01/01 – 2000/01/01」。
 * 服务器把人物的出生日期放在 PremiereDate、去世日期放在 EndDate；没有出生日期时返回 null。
 */
@Composable
private fun personLifeText(person: BaseItemDto?): String? {
    if (person == null) return null
    val birthRaw = person.premiereDate?.takeIf { it.isNotBlank() } ?: return null
    val birthText = formatDetailPremiereDate(birthRaw) ?: return null
    formatDetailPremiereDate(person.endDate)?.let { return "$birthText – $it" }
    // 只取日期部分计算周岁；日期格式不是 yyyy-MM-dd 时不显示年龄。
    val age = runCatching {
        Period.between(LocalDate.parse(birthRaw.take(10)), LocalDate.now()).years
    }.getOrNull()
    return if (age != null && age > 0) {
        stringResource(R.string.detail_person_born_with_age, birthText, age)
    } else {
        stringResource(R.string.detail_person_born, birthText)
    }
}

@Composable
private fun RelatedTitlesSection(
    title: String,
    items: List<BaseItemDto>,
    mediaRepository: MediaRepository,
    onItemClick: (String) -> Unit,
    onExpand: () -> Unit
) {
    Column(
        modifier = Modifier.padding(top = 14.dp),
        verticalArrangement = Arrangement.spacedBy(9.dp)
    ) {
        Text(
            text = "$title >",
            color = MaterialTheme.colorScheme.onSurface,
            fontSize = 19.sp,
            fontWeight = FontWeight.Bold,
            modifier = Modifier
                .fillMaxWidth()
                .clickable(onClick = onExpand)
                .padding(horizontal = 14.dp, vertical = 4.dp)
        )

        LazyRow(
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            contentPadding = PaddingValues(horizontal = 14.dp)
        ) {
            itemsIndexed(
                items = items,
                key = { index, item ->
                    "${item.id ?: "${item.name}-${item.type}-${item.productionYear}"}_$index"
                }
            ) { _, item ->
                PersonTitleCard(
                    item = item,
                    mediaRepository = mediaRepository,
                    onClick = {
                        item.id?.let(onItemClick)
                    }
                )
            }
        }
    }
}

@Composable
private fun PersonTitleCard(
    item: BaseItemDto,
    mediaRepository: MediaRepository,
    onClick: () -> Unit
) {
    val context = LocalContext.current
    val imageItemId = when {
        item.type?.equals("Episode", ignoreCase = true) == true && !item.seriesId.isNullOrBlank() -> item.seriesId
        else -> item.id
    }
    val imageUrl = if (imageItemId.isNullOrBlank()) {
        null
    } else {
        rememberImageUrl(
            itemId = imageItemId,
            imageType = "Primary",
            width = 320,
            height = 480,
            quality = 90,
            imageTag = item.imageTagFor(
                imageType = "Primary",
                targetItemId = imageItemId
            ),
            mediaRepository = mediaRepository
        )
    }

    val subtitle = when {
        item.type?.equals("Episode", ignoreCase = true) == true -> {
            val season = item.parentIndexNumber
            val episode = item.indexNumber
            val code = if (season != null && episode != null) "S${season}E${episode}" else null
            listOfNotNull(item.seriesName, code).joinToString(" - ").ifBlank { null }
        }
        else -> item.productionYear?.toString()
    }
    val isSeries = item.type?.equals("Series", ignoreCase = true) == true
    val episodeCount = item.episodeCount
    val recursiveItemCount = item.recursiveItemCount
    val seriesCount = when {
        isSeries && (episodeCount ?: 0) > 0 -> episodeCount
        isSeries && (recursiveItemCount ?: 0) > 0 -> recursiveItemCount
        else -> null
    }

    val scheme = MaterialTheme.colorScheme
    Column(
        modifier = Modifier
            .width(128.dp)
            .clickable(
                enabled = !item.id.isNullOrBlank(),
                onClick = onClick
            )
    ) {
        Card(
            modifier = Modifier
                .fillMaxWidth()
                .height(186.dp),
            shape = RoundedCornerShape(12.dp),
            colors = CardDefaults.cardColors(containerColor = scheme.surfaceContainerHigh)
        ) {
            Box(modifier = Modifier.fillMaxSize()) {
                if (!imageUrl.isNullOrBlank()) {
                    JellyfinPosterImage(
                        imageUrl = imageUrl,
                        contentDescription = item.name,
                        modifier = Modifier.fillMaxSize(),
                        context = context,
                        contentScale = ContentScale.Crop
                    )
                } else {
                    Icon(
                        imageVector = if (item.type?.equals("Series", ignoreCase = true) == true) {
                            Icons.Rounded.Tv
                        } else {
                            Icons.Rounded.Movie
                        },
                        contentDescription = item.name,
                        tint = scheme.onSurfaceVariant.copy(alpha = 0.45f),
                        modifier = Modifier
                            .size(34.dp)
                            .align(Alignment.Center)
                    )
                }

                Box(
                    modifier = Modifier
                        .matchParentSize()
                        .background(
                            Brush.verticalGradient(
                                colors = listOf(
                                    Color.Transparent,
                                    Color.Transparent,
                                    Color.Black.copy(alpha = 0.48f)
                                )
                            )
                        )
                )

                seriesCount?.let { count ->
                    PosterCountBadge(
                        count = count,
                        modifier = Modifier
                            .align(Alignment.TopEnd)
                            .padding(top = 8.dp, end = 4.dp)
                    )
                }
            }
        }

        Spacer(modifier = Modifier.height(6.dp))

        Text(
            text = item.name ?: "Unknown",
            color = scheme.onSurface,
            fontSize = 12.sp,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            fontWeight = FontWeight.SemiBold,
            lineHeight = 14.sp,
            textAlign = TextAlign.Center,
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 4.dp)
        )

        if (!subtitle.isNullOrBlank()) {
            Text(
                text = subtitle,
                color = scheme.onSurfaceVariant,
                fontSize = 10.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                textAlign = TextAlign.Center,
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(top = 2.dp, start = 4.dp, end = 4.dp)
            )
        }
    }
}