package com.vela.app.ui.screens.detail

import com.vela.data.model.BaseItemDto
import com.vela.data.model.MediaExtra
import com.vela.data.model.SeerrRecommendationTitle
import com.vela.data.model.SeerrSeasonRequestOption

/**
 * 进程内详情缓存。PlayerActivity 在前台时主 Activity 可能被回收；
 * 返回后用这里的快照立刻还原，避免整页闪成 loading。
 */
internal object DetailPageCache {
    private const val MAX_PERSON_ENTRIES = 8
    private const val MAX_ITEM_ENTRIES = 16
    private const val MAX_SECTION_ENTRIES = 32

    data class SeasonsSnapshot(
        val localSeasons: List<BaseItemDto>,
        val seerrSeasons: List<SeerrSeasonRequestOption>
    )

    data class PersonSnapshot(
        val person: BaseItemDto?,
        val relatedTitles: List<BaseItemDto>,
        val seerrRelatedTitles: List<SeerrRecommendationTitle>
    ) {
        val hasContent: Boolean
            get() = person != null ||
                relatedTitles.isNotEmpty() ||
                seerrRelatedTitles.isNotEmpty()
    }

    private val persons = LinkedHashMap<String, PersonSnapshot>(MAX_PERSON_ENTRIES, 0.75f, true)
    private val items = LinkedHashMap<String, BaseItemDto>(MAX_ITEM_ENTRIES, 0.75f, true)
    private val relatedItems = LinkedHashMap<String, SeerrRelatedItemsState>(MAX_ITEM_ENTRIES, 0.75f, true)
    private val directorItems = LinkedHashMap<String, SeerrDirectorItemsState>(MAX_SECTION_ENTRIES, 0.75f, true)
    private val extras = LinkedHashMap<String, List<MediaExtra>>(MAX_ITEM_ENTRIES, 0.75f, true)
    private val additionalParts = LinkedHashMap<String, List<BaseItemDto>>(MAX_ITEM_ENTRIES, 0.75f, true)
    private val seasons = LinkedHashMap<String, SeasonsSnapshot>(MAX_ITEM_ENTRIES, 0.75f, true)

    fun person(personId: String, serverId: String?): PersonSnapshot? {
        synchronized(persons) {
            return persons[key(personId, serverId)]
        }
    }

    fun putPerson(
        personId: String,
        serverId: String?,
        snapshot: PersonSnapshot
    ) {
        synchronized(persons) {
            persons[key(personId, serverId)] = snapshot
            evict(persons, MAX_PERSON_ENTRIES)
        }
    }

    fun item(itemId: String, serverId: String?): BaseItemDto? {
        synchronized(items) {
            return items[key(itemId, serverId)]
        }
    }

    fun putItem(itemId: String, serverId: String?, item: BaseItemDto) {
        synchronized(items) {
            items[key(itemId, serverId)] = item
            evict(items, MAX_ITEM_ENTRIES)
        }
    }

    fun relatedItems(itemId: String, serverId: String?): SeerrRelatedItemsState? {
        synchronized(relatedItems) {
            return relatedItems[key(itemId, serverId)]
        }
    }

    fun putRelatedItems(itemId: String, serverId: String?, state: SeerrRelatedItemsState) {
        synchronized(relatedItems) {
            relatedItems[key(itemId, serverId)] = state
            evict(relatedItems, MAX_ITEM_ENTRIES)
        }
    }

    fun directorItems(itemId: String, directorId: String, serverId: String?): SeerrDirectorItemsState? {
        synchronized(directorItems) {
            return directorItems[key("$itemId|$directorId", serverId)]
        }
    }

    fun putDirectorItems(
        itemId: String,
        directorId: String,
        serverId: String?,
        state: SeerrDirectorItemsState
    ) {
        synchronized(directorItems) {
            directorItems[key("$itemId|$directorId", serverId)] = state
            evict(directorItems, MAX_SECTION_ENTRIES)
        }
    }

    fun extras(itemId: String, serverId: String?): List<MediaExtra>? {
        synchronized(extras) {
            return extras[key(itemId, serverId)]
        }
    }

    fun putExtras(itemId: String, serverId: String?, value: List<MediaExtra>) {
        synchronized(extras) {
            extras[key(itemId, serverId)] = value
            evict(extras, MAX_ITEM_ENTRIES)
        }
    }

    fun additionalParts(itemId: String, mediaSourceId: String?, serverId: String?): List<BaseItemDto>? {
        synchronized(additionalParts) {
            return additionalParts[key("$itemId|${mediaSourceId.orEmpty()}", serverId)]
        }
    }

    fun putAdditionalParts(
        itemId: String,
        mediaSourceId: String?,
        serverId: String?,
        value: List<BaseItemDto>
    ) {
        synchronized(additionalParts) {
            additionalParts[key("$itemId|${mediaSourceId.orEmpty()}", serverId)] = value
            evict(additionalParts, MAX_ITEM_ENTRIES)
        }
    }

    fun seasons(seriesId: String, serverId: String?): SeasonsSnapshot? {
        synchronized(seasons) {
            return seasons[key(seriesId, serverId)]
        }
    }

    fun putSeasons(seriesId: String, serverId: String?, snapshot: SeasonsSnapshot) {
        synchronized(seasons) {
            seasons[key(seriesId, serverId)] = snapshot
            evict(seasons, MAX_ITEM_ENTRIES)
        }
    }

    fun clear() {
        synchronized(persons) { persons.clear() }
        synchronized(items) { items.clear() }
        synchronized(relatedItems) { relatedItems.clear() }
        synchronized(directorItems) { directorItems.clear() }
        synchronized(extras) { extras.clear() }
        synchronized(additionalParts) { additionalParts.clear() }
        synchronized(seasons) { seasons.clear() }
    }

    private fun key(id: String, serverId: String?): String = "${serverId.orEmpty()}|$id"

    private fun <V> evict(map: LinkedHashMap<String, V>, maxEntries: Int) {
        while (map.size > maxEntries) {
            val eldest = map.keys.firstOrNull() ?: return
            map.remove(eldest)
        }
    }
}
