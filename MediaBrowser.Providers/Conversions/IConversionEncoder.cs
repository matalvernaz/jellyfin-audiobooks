using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// Runs one ffmpeg command for a smaller copy, reporting how far through the source it has got.
    /// </summary>
    public interface IConversionEncoder
    {
        /// <summary>
        /// Runs ffmpeg with the arguments, at low priority, until it ends, stops making progress, or is cancelled.
        /// </summary>
        /// <param name="arguments">The arguments, one per element.</param>
        /// <param name="progress">Called with how far through the source it has got.</param>
        /// <param name="cancellationToken">Cancels it: ffmpeg is stopped.</param>
        /// <returns>How it ended.</returns>
        Task<ConversionRunResult> RunAsync(IReadOnlyList<string> arguments, Action<TimeSpan> progress, CancellationToken cancellationToken);
    }
}
