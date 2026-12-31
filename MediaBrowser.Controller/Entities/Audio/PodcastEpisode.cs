#nullable disable

#pragma warning disable CS1591

using System.Collections.Generic;
using System.Text.Json.Serialization;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Providers;

namespace MediaBrowser.Controller.Entities.Audio
{
    /// <summary>
    /// One episode of a podcast.
    /// </summary>
    /// <remarks>
    /// An <see cref="Audio"/> item in every way that matters to probing and
    /// playback, with the three things a song would get wrong put right: it is
    /// resumed where it was left; its play state belongs to this file alone
    /// rather than to an album, artist, track number and title that two
    /// episodes ("Trailer", "Q&amp;A") can share; and "latest" files it under
    /// its podcast rather than under an album.
    ///
    /// Deliberately not <c>[RequiresSourceSerialisation]</c>: <see cref="Audio"/>
    /// is not either, because its lyric files do not fit in a column.
    /// </remarks>
    public class PodcastEpisode : Audio
    {
        /// <inheritdoc />
        /// <remarks>An episode is picked up where it was left, like a book.</remarks>
        [JsonIgnore]
        public override bool SupportsPositionTicksResume => true;

        /// <inheritdoc />
        /// <remarks>Grouped under the podcast in a latest-items list, the way a song is under its album.</remarks>
        [JsonIgnore]
        public override Folder LatestItemsIndexContainer => PodcastEntity;

        /// <summary>
        /// Gets the podcast this episode belongs to, or null for a loose file in the library root.
        /// </summary>
        [JsonIgnore]
        public Podcast PodcastEntity => FindParent<Podcast>();

        /// <inheritdoc />
        public override double GetDefaultPrimaryImageAspectRatio()
        {
            return 1;
        }

        /// <inheritdoc />
        /// <remarks>
        /// Its own id only. <see cref="Audio"/> keys user data on album, artist,
        /// track number and name, so two episodes with one title in one podcast
        /// would share a played flag and a position.
        /// </remarks>
        public override List<string> GetUserDataKeys()
        {
            return new List<string> { Id.ToString() };
        }

        /// <inheritdoc />
        /// <remarks>
        /// Carries the podcast's name and feed along, so the feed provider can
        /// find the episode without asking the library who its parent is.
        /// </remarks>
        public override SongInfo GetLookupInfo()
        {
            var info = GetItemLookupInfo<PodcastEpisodeInfo>();
            info.AlbumArtists = AlbumArtists;
            info.Album = Album;
            info.Artists = Artists;

            var podcast = PodcastEntity;
            info.PodcastName = podcast?.Name;
            info.FeedUrl = podcast?.FeedUrl;
            return info;
        }

        /// <inheritdoc />
        public override UnratedItem GetBlockUnratedType()
        {
            return UnratedItem.Other;
        }
    }
}
