using System;
using System.Globalization;

namespace MediaBrowser.Controller.Conversions
{
    /// <summary>
    /// Where the server keeps the smaller copies it makes for EchoFin's downloads, and how long and how many: all
    /// changeable while it runs.
    /// </summary>
    /// <remarks>
    /// Kept in the server's configuration store under the key "echofinconversions", so an administrator changes it
    /// through the configuration API (POST /System/Configuration/echofinconversions, the whole object: a field left out
    /// goes back to its default) and it takes effect at once. With no folder the server makes no copies and does not
    /// offer to. Who asked for which copy is kept apart, in data/echofinconversions.json.
    /// </remarks>
    public class ConversionConfiguration
    {
        /// <summary>
        /// The smallest cap, in gigabytes.
        /// </summary>
        public const int LeastCapGigabytes = 1;

        /// <summary>
        /// The largest cap, in gigabytes.
        /// </summary>
        public const int MostCapGigabytes = 10000;

        /// <summary>
        /// The fewest hours a fetched copy is kept.
        /// </summary>
        public const int LeastFetchedKeepHours = 1;

        /// <summary>
        /// The most hours a fetched copy is kept: a month.
        /// </summary>
        public const int MostFetchedKeepHours = 720;

        /// <summary>
        /// The fewest days a copy nobody fetched is kept.
        /// </summary>
        public const int LeastUnfetchedKeepDays = 1;

        /// <summary>
        /// The most days a copy nobody fetched is kept.
        /// </summary>
        public const int MostUnfetchedKeepDays = 90;

        /// <summary>
        /// Gets or sets the folder the copies are made in, as the server sees it; empty for none, which turns smaller
        /// copies off. It must not be inside a library, or a library inside it, so no scan ever sees a copy.
        /// </summary>
        public string Folder { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets how many gigabytes the copies may take together, made and being made.
        /// </summary>
        public int CapGigabytes { get; set; } = 50;

        /// <summary>
        /// Gets or sets how many hours a copy is kept after a phone last fetched all of it.
        /// </summary>
        public int FetchedKeepHours { get; set; } = 48;

        /// <summary>
        /// Gets or sets how many days a copy is kept after it was made while somebody who asked for it has not fetched it.
        /// </summary>
        public int UnfetchedKeepDays { get; set; } = 7;

        /// <summary>
        /// What is wrong with these values, in a sentence; null when nothing is.
        /// </summary>
        /// <returns>The first problem, or null.</returns>
        public string? Problem()
        {
            if (!string.IsNullOrWhiteSpace(Folder) && !System.IO.Path.IsPathFullyQualified(Folder.Trim()))
            {
                return "Folder must be a full path, or empty for no smaller copies.";
            }

            if (CapGigabytes is < LeastCapGigabytes or > MostCapGigabytes)
            {
                return Between(nameof(CapGigabytes), LeastCapGigabytes, MostCapGigabytes);
            }

            if (FetchedKeepHours is < LeastFetchedKeepHours or > MostFetchedKeepHours)
            {
                return Between(nameof(FetchedKeepHours), LeastFetchedKeepHours, MostFetchedKeepHours);
            }

            if (UnfetchedKeepDays is < LeastUnfetchedKeepDays or > MostUnfetchedKeepDays)
            {
                return Between(nameof(UnfetchedKeepDays), LeastUnfetchedKeepDays, MostUnfetchedKeepDays);
            }

            return null;
        }

        /// <summary>
        /// The same values with any out of range brought back inside it, and a folder that is not a full path read as none:
        /// a file edited by hand never makes the server misbehave.
        /// </summary>
        /// <returns>A copy within range.</returns>
        public ConversionConfiguration Bounded()
        {
            var folder = (Folder ?? string.Empty).Trim();
            return new ConversionConfiguration
            {
                Folder = folder.Length > 0 && System.IO.Path.IsPathFullyQualified(folder) ? folder : string.Empty,
                CapGigabytes = Math.Clamp(CapGigabytes, LeastCapGigabytes, MostCapGigabytes),
                FetchedKeepHours = Math.Clamp(FetchedKeepHours, LeastFetchedKeepHours, MostFetchedKeepHours),
                UnfetchedKeepDays = Math.Clamp(UnfetchedKeepDays, LeastUnfetchedKeepDays, MostUnfetchedKeepDays),
            };
        }

        private static string Between(string name, int least, int most)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} must be from {1} to {2}.", name, least, most);
        }
    }
}
