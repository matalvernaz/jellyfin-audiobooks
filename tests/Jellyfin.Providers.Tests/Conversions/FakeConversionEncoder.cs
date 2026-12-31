using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Providers.Conversions;

namespace Jellyfin.Providers.Tests.Conversions
{
    /// <summary>
    /// ffmpeg as the conversion service sees it: it writes the output file named by the last argument (sparse, so a
    /// "600 MB" copy costs nothing), reports progress half way and at the end, can be held half way to look at a copy
    /// being made, honours cancellation as the real runner does (by throwing), and can fail leaving a partial file behind.
    /// </summary>
    internal sealed class FakeConversionEncoder : IConversionEncoder
    {
        /// <summary>Gets every run's arguments, in order.</summary>
        public ConcurrentQueue<IReadOnlyList<string>> Runs { get; } = new();

        /// <summary>Gets or sets the exit code (0 makes the file).</summary>
        public int ExitCode { get; set; }

        /// <summary>Gets or sets the size of the file a successful run makes.</summary>
        public long Bytes { get; set; } = 1000;

        /// <summary>Gets or sets how far through the source the end is reported at.</summary>
        public TimeSpan End { get; set; } = TimeSpan.FromMinutes(24);

        /// <summary>Gets or sets what a run waits for half way, or null to run straight through.</summary>
        public TaskCompletionSource? Hold { get; set; }

        /// <summary>Gets a signal that a run has reached half way.</summary>
        public SemaphoreSlim HalfWay { get; } = new(0);

        public async Task<ConversionRunResult> RunAsync(IReadOnlyList<string> arguments, Action<TimeSpan> progress, CancellationToken cancellationToken)
        {
            Runs.Enqueue(arguments);
            var output = arguments[^1]["file:".Length..];

            // ffmpeg opens its output at once: a run held or stopped half way has a partial file there.
            await File.WriteAllBytesAsync(output, new byte[10], CancellationToken.None).ConfigureAwait(false);
            progress(End / 2);
            HalfWay.Release();
            if (Hold is { } hold)
            {
                await hold.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            if (ExitCode == 0)
            {
                using var file = new FileStream(output, FileMode.Create, FileAccess.Write);
                file.SetLength(Bytes);
            }

            progress(End);
            return new ConversionRunResult(ExitCode, ExitCode == 0 ? string.Empty : "Error while decoding stream #0:1", false);
        }
    }
}
