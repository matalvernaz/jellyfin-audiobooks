using System;
using System.Collections.Generic;
using System.Linq;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Which entry in a podcast's feed a local file is.
    /// </summary>
    /// <remarks>
    /// A file and its feed entry share a title, but rarely a spelling: the downloader
    /// dropped the punctuation, the tag editor dropped the number, one of them added
    /// the show's name. So both sides are reduced to letters and digits, with the
    /// podcast's own name and any leading numbering taken off, and compared whole
    /// first and as the title after its numbering second. Equal or nothing: a feed
    /// title merely contained in a longer file name is a different episode more
    /// often than a decorated one ("Airlocked Commentary Track" is not "Airlocked"),
    /// and a wrong date is worse than none. Two entries with the same title are
    /// nobody's match either, for the same reason, unless the file's name carries
    /// the date that tells them apart, or every other entry of that title is
    /// already some other file's.
    /// </remarks>
    public sealed class PodcastEpisodeMatch
    {
        /// <summary>
        /// The shortest reduced podcast name worth removing from titles.
        /// </summary>
        private const int ShortestPodcastKey = 4;

        /// <summary>
        /// The shortest reduced title that may match by containment, in <see cref="FindContaining"/> only.
        /// </summary>
        private const int ShortestPartialKey = 8;

        /// <summary>
        /// The share of an episode's length two copies of it may differ by.
        /// </summary>
        private const double LengthShare = 0.05;

        /// <summary>
        /// The least two copies of one episode may differ by and still be one: encoders pad and trim.
        /// </summary>
        private static readonly TimeSpan _lengthSlack = TimeSpan.FromSeconds(30);

        private static readonly char[] _digits = "0123456789".ToCharArray();

        private readonly string _podcastKey;
        private readonly List<(PodcastFeedEpisode Episode, IReadOnlyList<string> Keys)> _listed;
        private readonly Dictionary<string, PodcastFeedEpisode> _byId = new(StringComparer.Ordinal);

        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastEpisodeMatch"/> class.
        /// </summary>
        /// <param name="episodes">The feed's entries.</param>
        /// <param name="podcastName">The podcast's name, removed from titles before they are compared.</param>
        public PodcastEpisodeMatch(IReadOnlyList<PodcastFeedEpisode> episodes, string? podcastName)
        {
            ArgumentNullException.ThrowIfNull(episodes);

            _podcastKey = PodcastTitleMatch.Normalise(podcastName);
            _listed = episodes
                .Select(episode => (episode, (IReadOnlyList<string>)Keys(episode.Title)))
                .Where(entry => entry.Item2.Count > 0)
                .ToList();
            foreach (var episode in episodes)
            {
                foreach (var id in new[] { episode.Guid, episode.EnclosureUrl })
                {
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        _byId.TryAdd(id.Trim(), episode);
                    }
                }
            }
        }

        /// <summary>
        /// The feed entry with an id, by guid or by audio address.
        /// </summary>
        /// <param name="id">The id a file was matched to, or null.</param>
        /// <returns>The entry, or null when the feed no longer lists it.</returns>
        public PodcastFeedEpisode? ById(string? id)
        {
            return !string.IsNullOrWhiteSpace(id) && _byId.TryGetValue(id.Trim(), out var episode) ? episode : null;
        }

        /// <summary>
        /// The feed entry a file is, or null when none or several fit.
        /// </summary>
        /// <param name="fileStem">The file's name without its extension.</param>
        /// <param name="name">The title the file is known by so far: its tag's, or the stem again.</param>
        /// <param name="taken">Entries other files already are, which this one cannot be; null for none.</param>
        /// <returns>The single entry that fits, or null.</returns>
        /// <remarks>
        /// Several entries with one title ("Trailer" before each season) are told
        /// apart by the date in the file's name when it has one, the way a dated
        /// folder names its files; failing that, by the entries already taken,
        /// so the one file left over is the one entry left over.
        /// </remarks>
        public PodcastFeedEpisode? Find(string? fileStem, string? name, IReadOnlySet<PodcastFeedEpisode>? taken = null)
        {
            return Find(fileStem, name, taken is { Count: > 0 } ? taken.Contains : null);
        }

        /// <summary>
        /// The feed entry a file is, or null when none or several fit, asking as it goes which entries are already another file's.
        /// </summary>
        /// <param name="fileStem">The file's name without its extension.</param>
        /// <param name="name">The title the file is known by so far: its tag's, or the stem again.</param>
        /// <param name="isTaken">Whether an entry is already another file's; null when none is.</param>
        /// <returns>The single entry that fits, or null.</returns>
        /// <remarks>
        /// One entry, one file. A title that fits only an entry another file
        /// already is says nothing about this file, so the next clue is tried:
        /// "Shift Notes/Chapter 38 - Welcome to the Triad" fits the show's own
        /// Chapter 38 by its file name, which the chapter's file holds, and its
        /// own Patreon drop by its tag (2026-10-06, Midnight Burger, where every
        /// renamed Shift Notes episode had taken a chapter's title and date).
        /// </remarks>
        public PodcastFeedEpisode? Find(string? fileStem, string? name, Func<PodcastFeedEpisode, bool>? isTaken)
        {
            var wanted = Keys(fileStem).Concat(Keys(name)).Distinct(StringComparer.Ordinal).ToList();
            var dated = PodcastEpisodeName.Parse(fileStem).Date;

            foreach (var key in wanted)
            {
                var exact = _listed
                    .Where(entry => entry.Keys.Contains(key, StringComparer.Ordinal))
                    .Select(entry => entry.Episode)
                    .Distinct()
                    .ToList();
                if (exact.Count == 1)
                {
                    if (isTaken is not null && isTaken(exact[0]))
                    {
                        continue;
                    }

                    return exact[0];
                }

                if (exact.Count < 2)
                {
                    continue;
                }

                if (dated.HasValue)
                {
                    var sameDay = exact.Where(entry => entry.PublishedAt.HasValue && entry.PublishedAt.Value.Date == dated.Value.Date).ToList();
                    if (sameDay.Count == 1)
                    {
                        return sameDay[0];
                    }
                }

                if (isTaken is not null)
                {
                    var untaken = exact.Where(entry => !isTaken(entry)).ToList();
                    if (untaken.Count == 1)
                    {
                        return untaken[0];
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// The feed entry a file probably is, by a looser rule than <see cref="Find(string, string, IReadOnlySet{PodcastFeedEpisode})"/>, for deciding what not to download.
        /// </summary>
        /// <param name="fileStem">The file's name without its extension.</param>
        /// <param name="name">The title the file is known by so far, or null.</param>
        /// <param name="runTime">How long the file plays, or null when not known.</param>
        /// <param name="taken">Entries another file already is, which this one cannot be.</param>
        /// <returns>The single untaken entry whose title contains the file's or is contained in it, and whose length agrees; otherwise null.</returns>
        /// <remarks>
        /// Too loose to date or name an episode by, and right for the one question the
        /// fetcher asks: is this entry already in the folder? A wrong yes costs one
        /// episode, which a back-catalogue order still fetches; a wrong no puts a
        /// second copy in somebody's folder under another name ("The Mossborn
        /// Identity" beside "23 - D&amp;D Actual Play - The Mossborn Identity", both
        /// 69 minutes 42 seconds). Lengths that disagree by more than half a minute or
        /// a twentieth veto the match, so a part two is not taken for its part one.
        /// </remarks>
        public PodcastFeedEpisode? FindContaining(string? fileStem, string? name, TimeSpan? runTime, IReadOnlySet<PodcastFeedEpisode> taken)
        {
            ArgumentNullException.ThrowIfNull(taken);

            var wanted = Keys(fileStem).Concat(Keys(name))
                .Where(key => key.Length >= ShortestPartialKey)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (wanted.Count == 0)
            {
                return null;
            }

            var fits = _listed
                .Where(entry => !taken.Contains(entry.Episode)
                    && SameLength(entry.Episode.Duration, runTime)
                    && entry.Keys.Any(candidate => candidate.Length >= ShortestPartialKey
                        && wanted.Any(key => key.Contains(candidate, StringComparison.Ordinal) || candidate.Contains(key, StringComparison.Ordinal))))
                .Select(entry => entry.Episode)
                .Distinct()
                .ToList();
            return fits.Count == 1 ? fits[0] : null;
        }

        private static bool SameLength(TimeSpan? listed, TimeSpan? onDisk)
        {
            if (listed is not { } a || onDisk is not { } b || a <= TimeSpan.Zero || b <= TimeSpan.Zero)
            {
                return true;
            }

            var allowance = TimeSpan.FromTicks(Math.Max(_lengthSlack.Ticks, (long)(Math.Max(a.Ticks, b.Ticks) * LengthShare)));
            return (a - b).Duration() <= allowance;
        }

        private List<string> Keys(string? text)
        {
            var keys = new List<string>(2);
            if (string.IsNullOrWhiteSpace(text))
            {
                return keys;
            }

            Add(keys, Strip(PodcastTitleMatch.Normalise(text)));
            Add(keys, Strip(PodcastTitleMatch.Normalise(PodcastEpisodeName.Parse(text).Title)));
            return keys;
        }

        private static void Add(List<string> keys, string key)
        {
            if (key.Length > 0 && !keys.Contains(key, StringComparer.Ordinal))
            {
                keys.Add(key);
            }
        }

        private string Strip(string key)
        {
            if (_podcastKey.Length >= ShortestPodcastKey && key.Length > _podcastKey.Length)
            {
                key = key.Replace(_podcastKey, string.Empty, StringComparison.Ordinal);
            }

            var bare = key.TrimStart(_digits);
            return bare.Length == 0 ? key : bare;
        }
    }
}
