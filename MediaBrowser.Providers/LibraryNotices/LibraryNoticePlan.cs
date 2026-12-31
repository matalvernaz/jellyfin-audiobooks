using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MediaBrowser.Controller.Podcasts;

namespace MediaBrowser.Providers.LibraryNotices
{
    /// <summary>
    /// What one user is told about one quiet period's new things, in words, and which item each notice opens.
    /// </summary>
    /// <remarks>
    /// One notice per show for new episodes, or one summary when more shows than the summary threshold have new
    /// episodes at once, unless the user asked for every episode on its own: then one notice per episode, and never a
    /// summary. One notice per kind for films, TV shows and audiobooks. Each names what came, as many names
    /// as fit, then how many more. A tap opens the newest of what it names. Nothing here decides who hears what: that
    /// is <see cref="LibraryNoticeService"/>'s, which hands this only what the user can see and wants.
    /// </remarks>
    public static class LibraryNoticePlan
    {
        /// <summary>
        /// The longest text a library notice carries, in characters a reader sees.
        /// </summary>
        public const int LongestBody = 200;

        /// <summary>
        /// What the device groups a summary of new episodes under.
        /// </summary>
        public const string EpisodesThread = "library-episodes";

        /// <summary>
        /// What the device groups audio description notices under.
        /// </summary>
        public const string DescribedThread = "library-described";

        /// <summary>
        /// The title of an audio description notice.
        /// </summary>
        public const string DescribedTitle = "Audio description added";

        /// <summary>
        /// The title of a summary of new episodes.
        /// </summary>
        public const string EpisodesTitle = "New episodes";

        /// <summary>
        /// Whether a quiet period brought more new things than are told about: then nothing is sent for them.
        /// </summary>
        /// <param name="newThings">How many new things it brought (each episode number, film, show and book).</param>
        /// <param name="floodAbove">The most that are told about.</param>
        /// <returns>True when nothing is to be sent.</returns>
        public static bool IsFlood(int newThings, int floodAbove) => newThings > floodAbove;

        /// <summary>
        /// The newest of several things: the one released last; of those released together or with no date, the one
        /// added last; of episodes, the later one in the show.
        /// </summary>
        /// <param name="arrivals">The things, at least one.</param>
        /// <returns>The newest.</returns>
        public static LibraryArrival Newest(IReadOnlyList<LibraryArrival> arrivals)
        {
            ArgumentNullException.ThrowIfNull(arrivals);

            return NewestFirst(arrivals).First();
        }

        /// <summary>
        /// One user's notices for one quiet period.
        /// </summary>
        /// <param name="shows">The shows with new episodes the user is told about.</param>
        /// <param name="films">The new films the user is told about.</param>
        /// <param name="newShows">The new TV shows the user is told about.</param>
        /// <param name="books">The new audiobooks the user is told about.</param>
        /// <param name="summaryAbove">Above this many shows, one summary instead of a notice for each.</param>
        /// <param name="eachEpisode">Whether the user asked for every episode on its own: a notice each, never a summary.</param>
        /// <returns>The notices, episodes first.</returns>
        public static IReadOnlyList<ItemNotice> NoticesFor(
            IReadOnlyList<LibraryShowArrivals> shows,
            IReadOnlyList<LibraryArrival> films,
            IReadOnlyList<LibraryArrival> newShows,
            IReadOnlyList<LibraryArrival> books,
            int summaryAbove,
            bool eachEpisode = false)
        {
            ArgumentNullException.ThrowIfNull(shows);
            ArgumentNullException.ThrowIfNull(films);
            ArgumentNullException.ThrowIfNull(newShows);
            ArgumentNullException.ThrowIfNull(books);

            var notices = new List<ItemNotice>();
            var withEpisodes = shows.Where(show => show.Episodes.Count > 0).ToList();
            if (eachEpisode)
            {
                notices.AddRange(withEpisodes.SelectMany(EachEpisodeNotices));
            }
            else if (withEpisodes.Count > summaryAbove)
            {
                notices.Add(EpisodesSummary(withEpisodes));
            }
            else
            {
                notices.AddRange(withEpisodes.Select(EpisodesNotice));
            }

            if (films.Count > 0)
            {
                notices.Add(KindNotice(LibraryNoticeKind.Films, films));
            }

            if (newShows.Count > 0)
            {
                notices.Add(KindNotice(LibraryNoticeKind.Shows, newShows));
            }

            if (books.Count > 0)
            {
                notices.Add(KindNotice(LibraryNoticeKind.Books, books));
            }

            return notices;
        }

        /// <summary>
        /// The notice about one show's new episodes: the show's name, then what came ("Season 3, episode 5: The Sign", or
        /// "3 new episodes: The Sign, Surprise and Ghostbasket").
        /// </summary>
        /// <param name="show">The show and its new episodes, at least one.</param>
        /// <returns>The notice; it opens the newest episode.</returns>
        public static ItemNotice EpisodesNotice(LibraryShowArrivals show)
        {
            ArgumentNullException.ThrowIfNull(show);

            var inOrder = show.Episodes.OrderBy(episode => episode.Season ?? 0).ThenBy(episode => episode.Number ?? 0).ToList();
            string body;
            if (show.Count == 1)
            {
                body = EpisodeLabel(inOrder[0]);
            }
            else
            {
                var start = show.Count.ToString(CultureInfo.InvariantCulture) + " new episodes: ";
                body = start + InBrief(inOrder.Select(EpisodeName).ToList(), LongestBody - start.Length);
            }

            return new ItemNotice(show.ShowName, body, Newest(show.Episodes).ItemId, show.ShowId.ToString("N", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// A notice for each of one show's new episodes, in the show's order, each worded as one new episode is.
        /// </summary>
        /// <param name="show">The show and its new episodes.</param>
        /// <returns>The notices; each opens its own episode.</returns>
        public static IEnumerable<ItemNotice> EachEpisodeNotices(LibraryShowArrivals show)
        {
            ArgumentNullException.ThrowIfNull(show);

            return show.Episodes
                .OrderBy(episode => episode.Season ?? 0)
                .ThenBy(episode => episode.Number ?? 0)
                .Select(episode => EpisodesNotice(new LibraryShowArrivals(show.ShowId, show.ShowName, new[] { episode })));
        }

        /// <summary>
        /// The one notice for several shows' new episodes at once: each show's name, with how many when more than one
        /// ("Andor, Bluey (3 episodes) and The Bear"). The word is said, not just the number: "Severance (2)" is heard
        /// as "Severance 2", a second season.
        /// </summary>
        /// <param name="shows">The shows, at least one.</param>
        /// <returns>The notice; it opens the newest episode of them all.</returns>
        public static ItemNotice EpisodesSummary(IReadOnlyList<LibraryShowArrivals> shows)
        {
            ArgumentNullException.ThrowIfNull(shows);

            var names = shows
                .OrderBy(show => show.ShowName, StringComparer.CurrentCultureIgnoreCase)
                .Select(show => show.Count > 1 ? show.ShowName + " (" + show.Count.ToString(CultureInfo.InvariantCulture) + " episodes)" : show.ShowName)
                .ToList();
            var newest = Newest(shows.SelectMany(show => show.Episodes).ToList());
            return new ItemNotice(EpisodesTitle, InBrief(names, LongestBody), newest.ItemId, EpisodesThread);
        }

        /// <summary>
        /// The notice about one kind's new things: "New films" (or "New film"), then their names, newest first.
        /// </summary>
        /// <param name="kind">The kind.</param>
        /// <param name="arrivals">The things, at least one.</param>
        /// <returns>The notice; it opens the newest.</returns>
        public static ItemNotice KindNotice(LibraryNoticeKind kind, IReadOnlyList<LibraryArrival> arrivals)
        {
            ArgumentNullException.ThrowIfNull(arrivals);

            var single = arrivals.Count == 1;
            var (title, thread) = kind switch
            {
                LibraryNoticeKind.Films => (single ? "New film" : "New films", "library-films"),
                LibraryNoticeKind.Shows => (single ? "New TV show" : "New TV shows", "library-shows"),
                LibraryNoticeKind.Books => (single ? "New audiobook" : "New audiobooks", "library-books"),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind told about one notice per kind.")
            };

            var newestFirst = NewestFirst(arrivals).ToList();
            return new ItemNotice(title, InBrief(newestFirst.Select(arrival => arrival.Name).ToList(), LongestBody), newestFirst[0].ItemId, thread);
        }

        /// <summary>
        /// The notice that audio description was added, in the describing service's own sentence.
        /// </summary>
        /// <param name="summary">The sentence.</param>
        /// <param name="items">The described items the user can see, at least one.</param>
        /// <returns>The notice; it opens the newest of them.</returns>
        public static ItemNotice DescribedNotice(string summary, IReadOnlyList<LibraryArrival> items)
        {
            ArgumentNullException.ThrowIfNull(items);

            return new ItemNotice(DescribedTitle, summary, Newest(items).ItemId, DescribedThread);
        }

        /// <summary>
        /// Names run together the way they are said: "A", "A and B", "A, B and C"; as many as fit, then "and 3 more".
        /// </summary>
        /// <param name="names">The names, in the order they are said.</param>
        /// <param name="longest">The most characters a reader sees.</param>
        /// <returns>The names in brief; empty for none.</returns>
        public static string InBrief(IReadOnlyList<string> names, int longest)
        {
            ArgumentNullException.ThrowIfNull(names);

            if (names.Count == 0)
            {
                return string.Empty;
            }

            for (var shown = names.Count; shown >= 1; shown--)
            {
                var text = Together(names, shown);
                if (new StringInfo(text).LengthInTextElements <= longest)
                {
                    return text;
                }
            }

            // Not even one name fits; the notification cuts it to fit and says so with an ellipsis.
            return Together(names, 1);
        }

        private static string Together(IReadOnlyList<string> names, int shown)
        {
            var named = names.Take(shown).ToList();
            var more = names.Count - shown;
            if (more > 0)
            {
                return string.Join(", ", named) + " and " + more.ToString(CultureInfo.InvariantCulture) + " more";
            }

            return named.Count == 1 ? named[0] : string.Join(", ", named.Take(named.Count - 1)) + " and " + named[^1];
        }

        private static IEnumerable<LibraryArrival> NewestFirst(IReadOnlyList<LibraryArrival> arrivals)
        {
            return arrivals
                .OrderByDescending(arrival => arrival.Released ?? DateTime.MinValue)
                .ThenByDescending(arrival => arrival.Added)
                .ThenByDescending(arrival => arrival.Season ?? 0)
                .ThenByDescending(arrival => arrival.Number ?? 0);
        }

        /// <summary>
        /// An episode as one new episode is told: "Season 3, episode 5: The Sign".
        /// </summary>
        private static string EpisodeLabel(LibraryArrival episode)
        {
            var place = "Season " + (episode.Season ?? 0).ToString(CultureInfo.InvariantCulture) + ", episode " + (episode.Number ?? 0).ToString(CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(episode.Name) ? place : place + ": " + episode.Name.Trim();
        }

        /// <summary>
        /// An episode as it is named among others: its name, or where it is when it has none.
        /// </summary>
        private static string EpisodeName(LibraryArrival episode)
        {
            return string.IsNullOrWhiteSpace(episode.Name)
                ? "season " + (episode.Season ?? 0).ToString(CultureInfo.InvariantCulture) + " episode " + (episode.Number ?? 0).ToString(CultureInfo.InvariantCulture)
                : episode.Name.Trim();
        }
    }
}
