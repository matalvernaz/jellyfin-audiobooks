namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// How one ffmpeg run for a smaller copy ended.
    /// </summary>
    /// <param name="ExitCode">ffmpeg's exit code (0 for success).</param>
    /// <param name="ErrorTail">The last lines ffmpeg wrote about problems, for the log.</param>
    /// <param name="Stalled">True when it was stopped for making no progress.</param>
    public sealed record ConversionRunResult(int ExitCode, string ErrorTail, bool Stalled);
}
