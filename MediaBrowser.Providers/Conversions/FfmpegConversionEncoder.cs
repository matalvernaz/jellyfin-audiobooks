using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// Runs the server's own ffmpeg (jellyfin-ffmpeg, which has the Rockchip encoder) for a smaller copy, at the lowest
    /// processor and disk priority, so a live stream for somebody watching always comes first.
    /// </summary>
    public sealed class FfmpegConversionEncoder : IConversionEncoder
    {
        /// <summary>
        /// How long ffmpeg may go without reporting progress before it is stopped as stuck.
        /// </summary>
        public static readonly TimeSpan StallLimit = TimeSpan.FromMinutes(10);

        private const string Nice = "/usr/bin/nice";

        private const string Ionice = "/usr/bin/ionice";

        private const int ErrorLinesKept = 30;

        private static readonly TimeSpan _lookEvery = TimeSpan.FromSeconds(5);

        private readonly IMediaEncoder _mediaEncoder;
        private readonly ILogger _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="FfmpegConversionEncoder"/> class.
        /// </summary>
        /// <param name="mediaEncoder">The server's media encoder, for where ffmpeg is.</param>
        /// <param name="logger">The logger.</param>
        public FfmpegConversionEncoder(IMediaEncoder mediaEncoder, ILogger logger)
        {
            _mediaEncoder = mediaEncoder;
            _logger = logger;
        }

        /// <inheritdoc />
        public async Task<ConversionRunResult> RunAsync(IReadOnlyList<string> arguments, Action<TimeSpan> progress, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(arguments);
            ArgumentNullException.ThrowIfNull(progress);

            var start = new ProcessStartInfo
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            // nice and ionice each start the next program in their own place, so ffmpeg ends up with the process id.
            if (File.Exists(Nice) && File.Exists(Ionice))
            {
                start.FileName = Nice;
                foreach (var argument in new[] { "-n", "19", Ionice, "-c", "3", _mediaEncoder.EncoderPath })
                {
                    start.ArgumentList.Add(argument);
                }
            }
            else
            {
                start.FileName = _mediaEncoder.EncoderPath;
            }

            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = new Process { StartInfo = start };
            var errors = new Queue<string>();
            var lastHeard = Environment.TickCount64;
            process.Start();

            var readingProgress = Task.Run(
                async () =>
                {
                    while (await process.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
                    {
                        Interlocked.Exchange(ref lastHeard, Environment.TickCount64);
                        if (ConversionProgress.TryRead(line, out var at))
                        {
                            progress(at);
                        }
                    }
                },
                CancellationToken.None);
            var readingErrors = Task.Run(
                async () =>
                {
                    while (await process.StandardError.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
                    {
                        lock (errors)
                        {
                            errors.Enqueue(line);
                            while (errors.Count > ErrorLinesKept)
                            {
                                errors.Dequeue();
                            }
                        }
                    }
                },
                CancellationToken.None);

            var exited = process.WaitForExitAsync(CancellationToken.None);
            var stalled = false;
            while (true)
            {
                await Task.WhenAny(exited, Task.Delay(_lookEvery, CancellationToken.None)).ConfigureAwait(false);
                if (exited.IsCompleted)
                {
                    break;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    Stop(process);
                    await exited.ConfigureAwait(false);
                    await Task.WhenAll(readingProgress, readingErrors).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (Environment.TickCount64 - Interlocked.Read(ref lastHeard) > (long)StallLimit.TotalMilliseconds)
                {
                    _logger.LogWarning("Smaller copies: ffmpeg said nothing for {Minutes} minutes and is stopped", StallLimit.TotalMinutes);
                    stalled = true;
                    Stop(process);
                    await exited.ConfigureAwait(false);
                    break;
                }
            }

            await Task.WhenAll(readingProgress, readingErrors).ConfigureAwait(false);
            string tail;
            lock (errors)
            {
                tail = string.Join('\n', errors);
            }

            return new ConversionRunResult(process.ExitCode, tail, stalled);
        }

        private void Stop(Process process)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It ended on its own just now.
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                _logger.LogWarning(ex, "Smaller copies: ffmpeg could not be stopped");
            }
        }
    }
}
