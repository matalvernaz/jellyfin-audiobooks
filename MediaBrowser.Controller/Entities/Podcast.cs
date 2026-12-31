#nullable disable

#pragma warning disable CS1591

using System.Text.Json.Serialization;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Controller.Entities
{
    /// <summary>
    /// A podcast: a folder of episodes that a feed keeps adding to.
    /// </summary>
    /// <remarks>
    /// One directory sitting directly in a podcasts library is one podcast,
    /// whatever its files are called, and every audio file beneath it, however
    /// deep, is one of its episodes (<see cref="Audio.PodcastEpisode"/>). A
    /// folder rather than an album because a podcast is not a release: it has
    /// no track numbers, its order is the calendar, and it is never finished.
    ///
    /// Carries the attribute because everything it holds fits in columns; see
    /// <c>BaseItemMapper.TypeRequiresDeserialization</c>.
    /// </remarks>
    [Common.RequiresSourceSerialisation]
    public class Podcast : Folder, IHasLookupInfo<PodcastInfo>
    {
        /// <summary>
        /// The provider id under which a podcast keeps its feed's address.
        /// </summary>
        public const string FeedProviderId = "PodcastFeed";

        /// <summary>
        /// Gets the podcast's feed address, or null until a provider has identified it.
        /// </summary>
        [JsonIgnore]
        public string FeedUrl => this.GetProviderId(FeedProviderId);

        /// <summary>
        /// Gets a value indicating whether the podcast's runtime is the sum of its episodes.
        /// </summary>
        /// <remarks>
        /// It is, so a client can say "forty hours of episodes" without adding
        /// them up itself, the way it can for an album.
        /// </remarks>
        [JsonIgnore]
        public override bool SupportsCumulativeRunTimeTicks => true;

        /// <summary>
        /// Gets a value indicating whether the podcast records when an episode last arrived.
        /// </summary>
        /// <remarks>
        /// It does, like a series: "newest episode first" is the order a list
        /// of podcasts wants, and this is the field that order sorts on.
        /// </remarks>
        [JsonIgnore]
        public override bool SupportsDateLastMediaAdded => true;

        /// <summary>
        /// Gets a value indicating whether episodes can be added to a playlist from the podcast.
        /// </summary>
        [JsonIgnore]
        public override bool SupportsAddingToPlaylist => true;

        /// <inheritdoc />
        /// <remarks>Podcast artwork is square, like an album's.</remarks>
        public override double GetDefaultPrimaryImageAspectRatio()
        {
            return 1;
        }

        /// <inheritdoc />
        /// <remarks>
        /// A podcast's count is its episodes, however deep it files them. The
        /// folder's own count is what sits directly inside it, which for a show
        /// sorted into "Live Shows", "Mailbag" and the like is a handful of
        /// folders: a client read that back as "8 episodes" for a show of 222.
        /// </remarks>
        public override int GetChildCount(User user)
        {
            return GetRecursiveChildCount(user);
        }

        /// <inheritdoc />
        public PodcastInfo GetLookupInfo()
        {
            return GetItemLookupInfo<PodcastInfo>();
        }
    }
}
