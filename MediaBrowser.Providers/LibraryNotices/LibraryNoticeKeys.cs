using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.LibraryNotices
{
    /// <summary>
    /// What makes a thing in the library the same thing again: the lines the record of what the library has had keeps,
    /// so that new to the library never means merely a new item.
    /// </summary>
    /// <remarks>
    /// A show goes by every name it has (its TVDB id, its TMDB id, and its title with its year) and is new only when
    /// none of them was seen before, so a show whose ids change (a wrong match put right, an id that came later) stays
    /// known. An episode is its season and number under each of its show's names; a file holding several episodes is
    /// every number from its first to its last. A film is its TMDB and IMDb ids, a book its ASIN and ISBN: one with
    /// neither has nothing that survives a rebuilt library, so it is never told about (and the log says so).
    /// </remarks>
    public static class LibraryNoticeKeys
    {
        /// <summary>
        /// The most episodes one file is taken to hold: a range wider than this is a name read wrong, and counts as its first number only.
        /// </summary>
        public const int MostEpisodesInOneFile = 50;

        /// <summary>
        /// What a show's lines start with.
        /// </summary>
        public const string ShowPrefix = "show ";

        /// <summary>
        /// What an episode's lines start with.
        /// </summary>
        public const string EpisodePrefix = "episode ";

        /// <summary>
        /// What a film's lines start with.
        /// </summary>
        public const string FilmPrefix = "film ";

        /// <summary>
        /// What a book's lines start with.
        /// </summary>
        public const string BookPrefix = "book ";

        /// <summary>
        /// Every name a show goes by: "tvdb:", "tmdb:" and "title:" (its title in plain letters and digits, and its year).
        /// </summary>
        /// <param name="series">The show.</param>
        /// <returns>The names; none for a show with no ids and no title.</returns>
        public static IReadOnlyList<string> ShowNames(Series series)
        {
            ArgumentNullException.ThrowIfNull(series);

            var names = new List<string>();
            if (Plain(series.GetProviderId(MetadataProvider.Tvdb)) is { } tvdb)
            {
                names.Add("tvdb:" + tvdb);
            }

            if (Plain(series.GetProviderId(MetadataProvider.Tmdb)) is { } tmdb)
            {
                names.Add("tmdb:" + tmdb);
            }

            if (TitleName(series.Name, series.ProductionYear) is { } title)
            {
                names.Add(title);
            }

            return names;
        }

        /// <summary>
        /// A show's lines in the record, one for each name it goes by.
        /// </summary>
        /// <param name="showNames">The show's names (<see cref="ShowNames"/>).</param>
        /// <returns>The lines.</returns>
        public static IReadOnlyList<string> ShowKeys(IReadOnlyList<string> showNames)
        {
            ArgumentNullException.ThrowIfNull(showNames);

            return showNames.Select(name => ShowPrefix + name).ToList();
        }

        /// <summary>
        /// The episode numbers an episode's file holds, in its season.
        /// </summary>
        /// <param name="episode">The episode.</param>
        /// <returns>Each number from its first to its last; none when it has no season or no episode number.</returns>
        public static IReadOnlyList<int> EpisodeNumbers(Episode episode)
        {
            ArgumentNullException.ThrowIfNull(episode);

            if (episode.ParentIndexNumber is null || episode.IndexNumber is not { } first)
            {
                return Array.Empty<int>();
            }

            var last = episode.IndexNumberEnd ?? first;
            if (last < first || last - first >= MostEpisodesInOneFile)
            {
                last = first;
            }

            return Enumerable.Range(first, last - first + 1).ToList();
        }

        /// <summary>
        /// One episode number's lines in the record, one under each of its show's names.
        /// </summary>
        /// <param name="showNames">The show's names (<see cref="ShowNames"/>).</param>
        /// <param name="season">The season.</param>
        /// <param name="number">The episode number.</param>
        /// <returns>The lines.</returns>
        public static IReadOnlyList<string> EpisodeKeys(IReadOnlyList<string> showNames, int season, int number)
        {
            ArgumentNullException.ThrowIfNull(showNames);

            var numbers = " " + season.ToString(CultureInfo.InvariantCulture) + " " + number.ToString(CultureInfo.InvariantCulture);
            return showNames.Select(name => EpisodePrefix + name + numbers).ToList();
        }

        /// <summary>
        /// A film's lines in the record: its TMDB and IMDb ids.
        /// </summary>
        /// <param name="movie">The film.</param>
        /// <returns>The lines; none for a film with neither id.</returns>
        public static IReadOnlyList<string> FilmKeys(Movie movie)
        {
            ArgumentNullException.ThrowIfNull(movie);

            var keys = new List<string>();
            if (Plain(movie.GetProviderId(MetadataProvider.Tmdb)) is { } tmdb)
            {
                keys.Add(FilmPrefix + "tmdb:" + tmdb);
            }

            if (Plain(movie.GetProviderId(MetadataProvider.Imdb)) is { } imdb)
            {
                keys.Add(FilmPrefix + "imdb:" + imdb);
            }

            return keys;
        }

        /// <summary>
        /// A book's lines in the record: its ASIN (the "Audible" id) and its ISBN.
        /// </summary>
        /// <param name="book">The book.</param>
        /// <returns>The lines; none for a book with neither.</returns>
        public static IReadOnlyList<string> BookKeys(AudioBook book)
        {
            ArgumentNullException.ThrowIfNull(book);

            var keys = new List<string>();
            if (Plain(book.GetProviderId("Audible")) is { } asin)
            {
                keys.Add(BookPrefix + "asin:" + asin);
            }

            // An ISBN is written with and without its hyphens; only its digits (and a final X) name the book.
            var isbn = new string((book.GetProviderId("ISBN") ?? string.Empty).Where(c => char.IsAsciiDigit(c) || c is 'x' or 'X').ToArray());
            if (isbn.Length > 0)
            {
                keys.Add(BookPrefix + "isbn:" + isbn.ToLowerInvariant());
            }

            return keys;
        }

        /// <summary>
        /// A show's title as a name: its letters and digits in lower case, and its year, so that punctuation and spacing
        /// never make it another show.
        /// </summary>
        /// <param name="title">The title.</param>
        /// <param name="year">The year it started, when known.</param>
        /// <returns>The name, or null for a title with no letters or digits.</returns>
        public static string? TitleName(string? title, int? year)
        {
            var letters = new string((title ?? string.Empty).Normalize(NormalizationForm.FormKC).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            if (letters.Length == 0)
            {
                return null;
            }

            return "title:" + letters + "|" + (year?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        }

        /// <summary>
        /// An id as the record keeps it: trimmed, lower case, with no spaces inside; null when there is none.
        /// </summary>
        private static string? Plain(string? id)
        {
            var plain = new string((id ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();
            return plain.Length == 0 ? null : plain;
        }
    }
}
