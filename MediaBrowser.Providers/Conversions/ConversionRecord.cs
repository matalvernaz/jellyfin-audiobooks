using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// One smaller copy as the server keeps it: what it is a copy of, where it has got to, its file, and who holds it.
    /// </summary>
    public sealed class ConversionRecord
    {
        /// <summary>
        /// Gets or sets the copy's id: 128 random bits.
        /// </summary>
        public Guid Id { get; set; }

        /// <summary>
        /// Gets or sets the film or episode.
        /// </summary>
        public Guid ItemId { get; set; }

        /// <summary>
        /// Gets or sets the version, as the library names it.
        /// </summary>
        public string MediaSourceId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets how small.
        /// </summary>
        public ConversionProfile Profile { get; set; }

        /// <summary>
        /// Gets or sets the version's file.
        /// </summary>
        public string SourcePath { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the version's file size when it was asked for (part of the key).
        /// </summary>
        public long SourceSize { get; set; }

        /// <summary>
        /// Gets or sets the version's file's last write time, UTC, when it was asked for (part of the key).
        /// </summary>
        public DateTime SourceModified { get; set; }

        /// <summary>
        /// Gets or sets the running time, in ticks, for the progress; null when the library does not know it.
        /// </summary>
        public long? RunTimeTicks { get; set; }

        /// <summary>
        /// Gets or sets what the item is called, for the download's file name.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets where it has got to.
        /// </summary>
        public ConversionState State { get; set; }

        /// <summary>
        /// Gets or sets why it failed, for the person who asked.
        /// </summary>
        public string? Reason { get; set; }

        /// <summary>
        /// Gets or sets how far through it is, in percent.
        /// </summary>
        public int Progress { get; set; }

        /// <summary>
        /// Gets or sets about how big it will be, in bytes: its share of the cap until it is finished.
        /// </summary>
        public long EstimatedBytes { get; set; }

        /// <summary>
        /// Gets or sets the finished file's size.
        /// </summary>
        public long? Bytes { get; set; }

        /// <summary>
        /// Gets or sets the finished file's strong entity tag, quotes included.
        /// </summary>
        public string? ETag { get; set; }

        /// <summary>
        /// Gets or sets the finished file's tracks, read from the file itself.
        /// </summary>
        public List<MediaStream>? Streams { get; set; }

        /// <summary>
        /// Gets or sets when it was first asked for.
        /// </summary>
        public DateTime CreatedAt { get; set; }

        /// <summary>
        /// Gets or sets when it was started.
        /// </summary>
        public DateTime? StartedAt { get; set; }

        /// <summary>
        /// Gets or sets when it was finished, or failed.
        /// </summary>
        public DateTime? FinishedAt { get; set; }

        /// <summary>
        /// Gets or sets when any phone last fetched all of it.
        /// </summary>
        public DateTime? LastFetchedAt { get; set; }

        /// <summary>
        /// Gets or sets how many answers are sending this copy's file right now. Never saved: after a restart none are. A
        /// copy being sent is neither taken to make room nor let go when its keeping time is over, so its file is still
        /// there for the whole of a download, and its space is not counted as freed while an open file still holds it.
        /// </summary>
        [JsonIgnore]
        public int Sending { get; set; }

        /// <summary>
        /// Gets the users who hold it.
        /// </summary>
        public List<ConversionHold> Holds { get; init; } = new();

        /// <summary>
        /// The finished file's name in the copies' folder.
        /// </summary>
        /// <returns>The name.</returns>
        public string FileName() => Id.ToString("N", System.Globalization.CultureInfo.InvariantCulture) + ".mkv";

        /// <summary>
        /// The unfinished file's name: never served, renamed to <see cref="FileName"/> when complete.
        /// </summary>
        /// <returns>The name.</returns>
        public string PartName() => FileName() + ".part";
    }
}
