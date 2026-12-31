using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Works out how often a show puts out episodes, from the dates its feeds give its entries.
    /// </summary>
    /// <remarks>
    /// Numbers only: putting them into words, and judging when a show has gone quiet, is the app's. The usual gap is the
    /// middle one rather than the average, so one long break between seasons, or a run of bonus episodes, does not drag
    /// it far either way.
    /// </remarks>
    public static class PodcastCadences
    {
        /// <summary>
        /// How many of a show's latest days with a new episode the usual gap is taken from: ten gaps.
        /// </summary>
        public const int DaysLookedAt = 11;

        /// <summary>
        /// The fewest days with a new episode that say anything about a usual gap: two gaps.
        /// </summary>
        public const int FewestDays = 3;

        private static readonly TimeSpan _year = TimeSpan.FromDays(365);

        /// <summary>
        /// How often a show puts out episodes.
        /// </summary>
        /// <param name="entries">The show's entries, each episode once.</param>
        /// <param name="now">The moment to count back from.</param>
        /// <returns>The numbers, or null when none of the entries counts.</returns>
        public static PodcastCadence? Of(IEnumerable<PodcastFeedEpisode> entries, DateTime now)
        {
            ArgumentNullException.ThrowIfNull(entries);

            // A trailer says a show is coming, not how often it comes, and an entry
            // dated after now has not come out yet, whatever the feed lists.
            var dates = entries
                .Where(entry => !IsTrailer(entry))
                .Select(entry => entry.PublishedAt)
                .OfType<DateTime>()
                .Where(date => date <= now)
                .ToList();
            if (dates.Count == 0)
            {
                return null;
            }

            var yearAgo = now - _year;
            var inLastYear = dates.Count(date => date > yearAgo);

            // The days with a new episode, newest first: two on one day are one day.
            var days = dates
                .Select(date => date.Date)
                .Distinct()
                .OrderByDescending(day => day)
                .Take(DaysLookedAt)
                .ToList();

            return new PodcastCadence
            {
                LatestAt = dates.Max(),
                DaysBetween = days.Count < FewestDays ? null : Middle(Gaps(days)),
                InLastYear = inLastYear,
            };
        }

        /// <summary>
        /// Whether two workings-out say the same thing, so an unchanged one is not written again.
        /// </summary>
        /// <param name="first">One.</param>
        /// <param name="second">The other.</param>
        /// <returns>True when both are missing, or every number matches.</returns>
        public static bool Same(PodcastCadence? first, PodcastCadence? second)
        {
            if (first is null || second is null)
            {
                return first is null && second is null;
            }

            return first.LatestAt == second.LatestAt
                && first.DaysBetween == second.DaysBetween
                && first.InLastYear == second.InLastYear;
        }

        private static bool IsTrailer(PodcastFeedEpisode entry)
        {
            return string.Equals(entry.EpisodeType?.Trim(), "trailer", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The days between each day and the one before it.
        /// </summary>
        /// <param name="newestFirst">Distinct days, newest first.</param>
        /// <returns>One gap fewer than there are days, each a whole number of days.</returns>
        private static List<double> Gaps(List<DateTime> newestFirst)
        {
            var gaps = new List<double>(newestFirst.Count - 1);
            for (var index = 0; index < newestFirst.Count - 1; index++)
            {
                var later = newestFirst[index];
                var earlier = newestFirst[index + 1];
                gaps.Add((later - earlier).TotalDays);
            }

            return gaps;
        }

        /// <summary>
        /// The middle value: of an even number of them, halfway between the two in the middle.
        /// </summary>
        /// <param name="values">At least one value.</param>
        /// <returns>The middle value.</returns>
        private static double Middle(List<double> values)
        {
            var sorted = values.OrderBy(value => value).ToList();
            var half = sorted.Count / 2;
            if (sorted.Count % 2 == 1)
            {
                return sorted[half];
            }

            var below = sorted[half - 1];
            var above = sorted[half];
            return (below + above) / 2;
        }
    }
}
