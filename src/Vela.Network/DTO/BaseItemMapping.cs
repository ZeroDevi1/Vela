using Vela.Core;

namespace Vela.Network;

internal static class BaseItemMapping
{
    public static MediaItem ToMediaItem(this BaseItemDto dto, string serverId)
    {
        var images = new Dictionary<MediaImageKind, string>();
        foreach (var (key, tag) in dto.ImageTags ?? [])
        {
            if (Enum.TryParse<MediaImageKind>(key, out var kind) && Enum.IsDefined(kind)) images[kind] = tag;
        }
        // 服务器返回的 provider key 大小写不统一（Tmdb / tmdb），统一小写便于匹配；重复时保留先出现的。
        var providerIds = new Dictionary<string, string>();
        foreach (var (key, value) in dto.ProviderIds ?? [])
        {
            if (value is not null) providerIds.TryAdd(key.ToLowerInvariant(), value);
        }
        return new MediaItem
        {
            Id = dto.Id,
            ServerId = serverId,
            Name = dto.Name ?? "",
            Kind = Kind(dto.Type),
            Overview = dto.Overview,
            ProductionYear = dto.ProductionYear,
            SeriesId = dto.SeriesId,
            SeriesName = dto.SeriesName,
            IndexNumber = dto.IndexNumber,
            ParentIndexNumber = dto.ParentIndexNumber,
            RunTimeTicks = dto.RunTimeTicks,
            PlaybackPositionTicks = dto.UserData?.PlaybackPositionTicks,
            IsPlayed = dto.UserData?.Played ?? false,
            IsFavorite = dto.UserData?.IsFavorite ?? false,
            CommunityRating = dto.CommunityRating,
            OfficialRating = dto.OfficialRating,
            Genres = dto.Genres ?? [],
            ImageTags = images,
            BackdropImageTags = dto.BackdropImageTags ?? [],
            ParentBackdropItemId = dto.ParentBackdropItemId,
            ParentBackdropImageTags = dto.ParentBackdropImageTags ?? [],
            ProviderIds = providerIds,
            Chapters =
            [
                .. (dto.Chapters ?? []).Select(chapter => new MediaChapter(
                    chapter.Name,
                    Ticks.Seconds(chapter.StartPositionTicks),
                    Enum.TryParse<MediaChapterMarker>(chapter.MarkerType, out var marker) && Enum.IsDefined(marker)
                        ? marker
                        : MediaChapterMarker.Chapter,
                    chapter.ImageTag))
            ],
            ParentLogoItemId = dto.ParentLogoItemId,
            ParentLogoImageTag = dto.ParentLogoImageTag,
            SeasonId = dto.SeasonId,
            PremiereDate = dto.PremiereDate,
            ChildCount = dto.ChildCount,
            UnplayedItemCount = dto.UserData?.UnplayedItemCount,
            CollectionType = dto.CollectionType,
            MediaSourceCount = dto.MediaSourceCount > 1 ? dto.MediaSourceCount : null,
            LastPlayedAt = dto.UserData?.LastPlayedDate,
            Path = dto.Path,
            Tags = dto.Tags ?? [],
            Video3DFormat = dto.Video3DFormat,
            PartCount = dto.PartCount > 1 ? dto.PartCount : null
        };
    }

    public static MediaItemKind Kind(string? type) => type switch
    {
        "Movie" => MediaItemKind.Movie,
        "Series" => MediaItemKind.Series,
        "Season" => MediaItemKind.Season,
        "Episode" => MediaItemKind.Episode,
        "Video" => MediaItemKind.Video,
        "MusicVideo" => MediaItemKind.MusicVideo,
        "CollectionFolder" or "UserView" => MediaItemKind.CollectionFolder,
        "Folder" => MediaItemKind.Folder,
        "BoxSet" => MediaItemKind.BoxSet,
        "Playlist" => MediaItemKind.Playlist,
        "Person" => MediaItemKind.Person,
        "Audio" => MediaItemKind.Audio,
        _ => MediaItemKind.Other
    };
}
