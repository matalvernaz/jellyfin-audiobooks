using System;
using System.Globalization;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// Reads ffmpeg's progress lines (-progress pipe:1, "key=value" one to a line) and turns them into a percentage.
    /// </summary>
    public static class ConversionProgress
    {
        private const string OutTime = "out_time_us=";

        /// <summary>
        /// How far through the source a progress line says ffmpeg is.
        /// </summary>
        /// <param name="line">One line of ffmpeg's progress output.</param>
        /// <param name="at">The position, when the line gives one.</param>
        /// <returns>True when the line gave a position.</returns>
        public static bool TryRead(string? line, out TimeSpan at)
        {
            at = TimeSpan.Zero;
            if (line is null || !line.StartsWith(OutTime, StringComparison.Ordinal))
            {
                return false;
            }

            // "N/A" before the first packet is written.
            if (!long.TryParse(line.AsSpan(OutTime.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds) || microseconds < 0)
            {
                return false;
            }

            at = TimeSpan.FromTicks(microseconds * 10);
            return true;
        }

        /// <summary>
        /// A position as a percentage of the running time, never 100: that is only for a finished copy.
        /// </summary>
        /// <param name="at">How far through.</param>
        /// <param name="runTimeTicks">The running time in ticks, or null when unknown.</param>
        /// <returns>From 0 to 99.</returns>
        public static int Percent(TimeSpan at, long? runTimeTicks)
        {
            if (runTimeTicks is not > 0)
            {
                return 0;
            }

            var fraction = (double)at.Ticks / runTimeTicks.Value;
            return Math.Clamp((int)Math.Floor(fraction * 100), 0, 99);
        }
    }
}
