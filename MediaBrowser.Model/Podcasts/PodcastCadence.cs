using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// How often a show puts out episodes, worked out from the dates its feeds give them: numbers only, for an app to put into words.
    /// </summary>
    /// <remarks>
    /// Trailers, entries with no date and entries dated in the future are not counted. Whether a show has gone quiet is
    /// for whoever reads this to judge, from how long ago <see cref="LatestAt"/> was against <see cref="DaysBetween"/>:
    /// the gaps are between the episodes it has put out, so a show that put out a whole season in a week and then stopped
    /// still reads as one that put out an episode a day.
    /// </remarks>
    public class PodcastCadence
    {
        /// <summary>
        /// Gets or sets when the newest counted episode came out.
        /// </summary>
        public DateTime? LatestAt { get; set; }

        /// <summary>
        /// Gets or sets the usual number of days between one day with a new episode and the next, the middle one of the
        /// show's latest few; null when fewer than three days have one.
        /// </summary>
        /// <remarks>
        /// Several episodes on one day count as one day, so a show that puts out two a day reads as daily.
        /// </remarks>
        public double? DaysBetween { get; set; }

        /// <summary>
        /// Gets or sets how many counted episodes came out in the 365 days before the numbers were worked out.
        /// </summary>
        public int InLastYear { get; set; }
    }
}
