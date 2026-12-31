using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// A podcast's entries from every feed it follows, each episode once, with the feed each one comes from.
    /// </summary>
    /// <remarks>
    /// Feeds are taken in the order they are preferred. When a podcast follows more
    /// than one, an entry is left out when an entry already taken is the same
    /// episode: the same id; the same audio file, by its size; the same length to two
    /// seconds with one title inside the other, which is how a feed publishes an
    /// episode again ("The Derfcast: Advice! (December to Be Member 2025
    /// re-release)", Mission to Zyxx's donor feed, 2026-10-05); or, from another
    /// feed, the same title within two weeks, which is a donor feed's copy of a
    /// public episode. Within one feed the earliest copy is the one kept, whatever
    /// order the feed lists them in. A podcast with one feed gets that feed's
    /// entries as they are.
    /// </remarks>
    public sealed class PodcastSources
    {
        /// <summary>
        /// The smallest audio size, in bytes, that says two entries are one file.
        /// </summary>
        private const long SmallestTellingSize = 1_000_000;

        /// <summary>
        /// The shortest reduced title that may match another by one containing the other.
        /// </summary>
        private const int ShortestPartialTitle = 8;

        /// <summary>
        /// The shortest podcast name worth taking off titles before they are compared.
        /// </summary>
        private const int ShortestPodcastName = 4;

        private static readonly TimeSpan _lengthSlack = TimeSpan.FromSeconds(2);

        private static readonly TimeSpan _copyWindow = TimeSpan.FromDays(14);

        private readonly Dictionary<PodcastFeedEpisode, PodcastFeedSource> _from;

        private PodcastSources(
            IReadOnlyList<PodcastFeedEpisode> entries,
            Dictionary<PodcastFeedEpisode, PodcastFeedSource> from,
            IReadOnlyList<(PodcastFeedSource Source, PodcastFeed? Feed)> feeds)
        {
            Entries = entries;
            _from = from;
            Feeds = feeds;
        }

        /// <summary>
        /// Gets every episode once: the preferred feed's entries first, each feed in its own order.
        /// </summary>
        public IReadOnlyList<PodcastFeedEpisode> Entries { get; }

        /// <summary>
        /// Gets the feeds as given, each with what was read from it, or null where it could not be read.
        /// </summary>
        public IReadOnlyList<(PodcastFeedSource Source, PodcastFeed? Feed)> Feeds { get; }

        /// <summary>
        /// Gets a value indicating whether every feed could be read.
        /// </summary>
        public bool AllRead => Feeds.All(feed => feed.Feed is not null);

        /// <summary>
        /// Takes every feed's entries, each episode once.
        /// </summary>
        /// <param name="feeds">The feeds in the order they are preferred, each with what was read from it, or null where it could not be read.</param>
        /// <param name="podcastName">The podcast's name, taken off titles before they are compared.</param>
        /// <returns>The entries.</returns>
        public static PodcastSources Merge(IReadOnlyList<(PodcastFeedSource Source, PodcastFeed? Feed)> feeds, string? podcastName)
        {
            ArgumentNullException.ThrowIfNull(feeds);

            var from = new Dictionary<PodcastFeedEpisode, PodcastFeedSource>(ReferenceEqualityComparer.Instance);
            var entries = new List<PodcastFeedEpisode>();
            var several = feeds.Count > 1;
            var podcastKey = PodcastTitleMatch.Normalise(podcastName);
            var kept = new List<(PodcastFeedEpisode Entry, int Feed, string Title)>();
            for (var index = 0; index < feeds.Count; index++)
            {
                var (source, feed) = feeds[index];
                if (feed is null)
                {
                    continue;
                }

                var keep = new HashSet<PodcastFeedEpisode>(ReferenceEqualityComparer.Instance);
                foreach (var entry in feed.Episodes
                    .OrderBy(entry => entry.PublishedAt ?? DateTime.MaxValue)
                    .ThenBy(entry => entry.Title, StringComparer.Ordinal))
                {
                    var title = Reduce(entry.Title, podcastKey);
                    var feedIndex = index;
                    if (several && kept.Any(taken => SameEpisode(taken.Entry, taken.Title, entry, title, taken.Feed != feedIndex)))
                    {
                        continue;
                    }

                    kept.Add((entry, index, title));
                    keep.Add(entry);
                }

                foreach (var entry in feed.Episodes)
                {
                    if (keep.Contains(entry) && from.TryAdd(entry, source))
                    {
                        entries.Add(entry);
                    }
                }
            }

            return new PodcastSources(entries, from, feeds);
        }

        /// <summary>
        /// The feed an entry was taken from.
        /// </summary>
        /// <param name="entry">The entry.</param>
        /// <returns>The feed, or null for an entry not among these.</returns>
        public PodcastFeedSource? SourceOf(PodcastFeedEpisode entry)
        {
            return _from.TryGetValue(entry, out var source) ? source : null;
        }

        /// <summary>
        /// The label of the feed an entry was taken from.
        /// </summary>
        /// <param name="entry">The entry.</param>
        /// <returns>The label, or null for the podcast's own feed when it is the only one.</returns>
        public string? LabelOf(PodcastFeedEpisode entry)
        {
            return SourceOf(entry)?.Label;
        }

        /// <summary>
        /// When the feed an entry was taken from was added; what it published before is not fetched unasked.
        /// </summary>
        /// <param name="entry">The entry.</param>
        /// <returns>The moment, or null for the feed the podcast was identified by.</returns>
        public DateTime? FloorOf(PodcastFeedEpisode entry)
        {
            return SourceOf(entry)?.AddedAt;
        }

        /// <summary>
        /// Whether two entries are one episode.
        /// </summary>
        /// <param name="kept">The entry already taken.</param>
        /// <param name="keptTitle">The taken entry's reduced title.</param>
        /// <param name="other">The entry being considered.</param>
        /// <param name="otherTitle">The considered entry's reduced title.</param>
        /// <param name="otherFeed">Whether the two come from different feeds.</param>
        /// <returns>True when they are.</returns>
        internal static bool SameEpisode(PodcastFeedEpisode kept, string keptTitle, PodcastFeedEpisode other, string otherTitle, bool otherFeed)
        {
            if (kept.Key is { } id && string.Equals(id, other.Key, StringComparison.Ordinal))
            {
                return true;
            }

            if (kept.EnclosureLength >= SmallestTellingSize && kept.EnclosureLength == other.EnclosureLength)
            {
                return true;
            }

            if (kept.Duration is { } keptLength
                && other.Duration is { } otherLength
                && (keptLength - otherLength).Duration() <= _lengthSlack
                && OneInsideTheOther(keptTitle, otherTitle))
            {
                return true;
            }

            return otherFeed
                && keptTitle.Length >= ShortestPartialTitle
                && string.Equals(keptTitle, otherTitle, StringComparison.Ordinal)
                && kept.PublishedAt is { } keptDate
                && other.PublishedAt is { } otherDate
                && (keptDate - otherDate).Duration() <= _copyWindow;
        }

        /// <summary>
        /// A title reduced for comparison: letters and digits, without the podcast's name.
        /// </summary>
        /// <param name="title">The title.</param>
        /// <param name="podcastKey">The podcast's reduced name.</param>
        /// <returns>The reduced title; empty for none.</returns>
        internal static string Reduce(string? title, string podcastKey)
        {
            var key = PodcastTitleMatch.Normalise(title);
            if (podcastKey.Length >= ShortestPodcastName && key.Length > podcastKey.Length)
            {
                key = key.Replace(podcastKey, string.Empty, StringComparison.Ordinal);
            }

            return key;
        }

        private static bool OneInsideTheOther(string a, string b)
        {
            var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
            return shorter.Length >= ShortestPartialTitle && longer.Contains(shorter, StringComparison.Ordinal);
        }
    }
}
