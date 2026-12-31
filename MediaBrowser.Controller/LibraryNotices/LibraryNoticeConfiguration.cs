using System;
using System.Globalization;

namespace MediaBrowser.Controller.LibraryNotices
{
    /// <summary>
    /// How the server tells people about what the library gets: the mode and the numbers, all changeable while it runs.
    /// </summary>
    /// <remarks>
    /// Kept in the server's configuration store under the key "librarynotices", so an administrator changes it through
    /// the configuration API (POST /System/Configuration/librarynotices) and it takes effect at once, without a new
    /// build or a restart. Nothing here is private: who asked to be told what is kept apart, in librarypush.xml.
    /// </remarks>
    public class LibraryNoticeConfiguration
    {
        /// <summary>
        /// The fewest days of the watching window.
        /// </summary>
        public const int LeastWatchingDays = 1;

        /// <summary>
        /// The most days of the watching window.
        /// </summary>
        public const int MostWatchingDays = 3650;

        /// <summary>
        /// The shortest quiet period, in minutes.
        /// </summary>
        public const int LeastQuietMinutes = 1;

        /// <summary>
        /// The longest quiet period, in minutes: a day.
        /// </summary>
        public const int MostQuietMinutes = 1440;

        /// <summary>
        /// The fewest shows a summary can be above.
        /// </summary>
        public const int LeastSummaryAbove = 1;

        /// <summary>
        /// The most shows a summary can be above.
        /// </summary>
        public const int MostSummaryAbove = 100;

        /// <summary>
        /// The fewest new things the flood guard can be above.
        /// </summary>
        public const int LeastFloodAbove = 1;

        /// <summary>
        /// The most new things the flood guard can be above.
        /// </summary>
        public const int MostFloodAbove = 100000;

        /// <summary>
        /// The shortest hold on a show's next episodes, in hours: none, so each quiet period's are told at once.
        /// </summary>
        public const int LeastShowHoldHours = 0;

        /// <summary>
        /// The longest hold on a show's next episodes, in hours: a week.
        /// </summary>
        public const int MostShowHoldHours = 168;

        /// <summary>
        /// Gets or sets whether notices are sent, only written in the log, or nothing is done at all. Off until an
        /// administrator says otherwise.
        /// </summary>
        public LibraryNoticeMode Mode { get; set; } = LibraryNoticeMode.Off;

        /// <summary>
        /// Gets or sets how many days back a played episode makes its show one the user is watching.
        /// </summary>
        public int WatchingDays { get; set; } = 90;

        /// <summary>
        /// Gets or sets how many minutes with nothing new arriving before what came is told about, all in one go.
        /// </summary>
        public int QuietMinutes { get; set; } = 30;

        /// <summary>
        /// Gets or sets how many shows with new episodes one user hears about one by one: above this, one summary instead.
        /// </summary>
        public int SummaryAbove { get; set; } = 3;

        /// <summary>
        /// Gets or sets how many new things one quiet period may bring and still be told about: above this, nothing is
        /// sent for them and the log says why. A library added or rebuilt is not news.
        /// </summary>
        public int FloodAbove { get; set; } = 150;

        /// <summary>
        /// Gets or sets how many hours a show's next episodes wait after people were told about its new ones, to come
        /// together in one notice when the hold is over: a season arriving a file at a time over an afternoon is two
        /// notices, not one per file. 0 tells each quiet period's at once. Somebody who asked for every episode on its
        /// own is never held.
        /// </summary>
        public int ShowHoldHours { get; set; } = 12;

        /// <summary>
        /// What is wrong with these values, in a sentence; null when nothing is.
        /// </summary>
        /// <returns>The first problem, or null.</returns>
        public string? Problem()
        {
            if (!Enum.IsDefined(Mode))
            {
                return "Mode must be Off, Log or On.";
            }

            if (WatchingDays is < LeastWatchingDays or > MostWatchingDays)
            {
                return Between(nameof(WatchingDays), LeastWatchingDays, MostWatchingDays);
            }

            if (QuietMinutes is < LeastQuietMinutes or > MostQuietMinutes)
            {
                return Between(nameof(QuietMinutes), LeastQuietMinutes, MostQuietMinutes);
            }

            if (SummaryAbove is < LeastSummaryAbove or > MostSummaryAbove)
            {
                return Between(nameof(SummaryAbove), LeastSummaryAbove, MostSummaryAbove);
            }

            if (FloodAbove is < LeastFloodAbove or > MostFloodAbove)
            {
                return Between(nameof(FloodAbove), LeastFloodAbove, MostFloodAbove);
            }

            if (ShowHoldHours is < LeastShowHoldHours or > MostShowHoldHours)
            {
                return Between(nameof(ShowHoldHours), LeastShowHoldHours, MostShowHoldHours);
            }

            return null;
        }

        /// <summary>
        /// The same values with any out of range brought back inside it, and an unknown mode read as Off: a file edited
        /// by hand never makes the server misbehave.
        /// </summary>
        /// <returns>A copy within range.</returns>
        public LibraryNoticeConfiguration Bounded()
        {
            return new LibraryNoticeConfiguration
            {
                Mode = Enum.IsDefined(Mode) ? Mode : LibraryNoticeMode.Off,
                WatchingDays = Math.Clamp(WatchingDays, LeastWatchingDays, MostWatchingDays),
                QuietMinutes = Math.Clamp(QuietMinutes, LeastQuietMinutes, MostQuietMinutes),
                SummaryAbove = Math.Clamp(SummaryAbove, LeastSummaryAbove, MostSummaryAbove),
                FloodAbove = Math.Clamp(FloodAbove, LeastFloodAbove, MostFloodAbove),
                ShowHoldHours = Math.Clamp(ShowHoldHours, LeastShowHoldHours, MostShowHoldHours),
            };
        }

        private static string Between(string name, int least, int most)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} must be from {1} to {2}.", name, least, most);
        }
    }
}
