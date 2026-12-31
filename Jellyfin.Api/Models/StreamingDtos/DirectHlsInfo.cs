namespace Jellyfin.Api.Models.StreamingDtos;

/// <summary>
/// Whether an audio file can be streamed as HLS pieces cut straight from it, and the size of its index.
/// </summary>
/// <remarks>
/// A client asks this before choosing how to stream a long book: Apple's player cannot stream an MP4 whose
/// index is too big, and <see cref="IndexBytes"/> is the figure that decides it.
/// </remarks>
public class DirectHlsInfo
{
    /// <summary>
    /// Gets or sets a value indicating whether the file can be served as direct HLS.
    /// </summary>
    public bool Supported { get; set; }

    /// <summary>
    /// Gets or sets why it cannot, when it cannot.
    /// </summary>
    public string? Reason { get; set; }

    /// <summary>
    /// Gets or sets the size of the file's MP4 index (its moov box) in bytes, zero when it was not read.
    /// </summary>
    public long IndexBytes { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the index comes before the audio in the file.
    /// </summary>
    public bool IndexAtStart { get; set; }

    /// <summary>
    /// Gets or sets the audio's sample entry type, such as mp4a.
    /// </summary>
    public string? Codec { get; set; }

    /// <summary>
    /// Gets or sets the audio's length as the file's own sample tables give it, in ticks.
    /// </summary>
    public long DurationTicks { get; set; }

    /// <summary>
    /// Gets or sets how many pieces the playlist has.
    /// </summary>
    public int SegmentCount { get; set; }

    /// <summary>
    /// Gets or sets the length pieces are cut at, in seconds, before each moves to a sync sample.
    /// </summary>
    public int SegmentSeconds { get; set; }

    /// <summary>
    /// Gets or sets the version of the file the pieces are cut from, as their addresses carry it.
    /// </summary>
    public string? Version { get; set; }
}
