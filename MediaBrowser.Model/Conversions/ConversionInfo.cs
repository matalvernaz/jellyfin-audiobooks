using System;
using System.Collections.Generic;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Model.Conversions
{
    /// <summary>
    /// One smaller copy as the person who asked for it sees it: where it has got to and, once it is ready, what is in it.
    /// </summary>
    /// <remarks>
    /// The same copy is shared by everyone who asks for the same file at the same size, so its id is the same for all of
    /// them; each person's hold on it is their own.
    /// </remarks>
    public class ConversionInfo
    {
        /// <summary>
        /// Gets or sets the copy's id: 128 random bits, never derived from the item.
        /// </summary>
        public Guid Id { get; set; }

        /// <summary>
        /// Gets or sets the film or episode it is a copy of.
        /// </summary>
        public Guid ItemId { get; set; }

        /// <summary>
        /// Gets or sets the version of the item it is a copy of.
        /// </summary>
        public string MediaSourceId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets how small it is made.
        /// </summary>
        public ConversionProfile Profile { get; set; }

        /// <summary>
        /// Gets or sets where it has got to.
        /// </summary>
        public ConversionState State { get; set; }

        /// <summary>
        /// Gets or sets how far through it is, in percent: 100 only when it is ready.
        /// </summary>
        public int Progress { get; set; }

        /// <summary>
        /// Gets or sets how many copies will be made before this one starts, while it waits; null otherwise.
        /// </summary>
        public int? QueuePosition { get; set; }

        /// <summary>
        /// Gets or sets about how big it will be, in bytes, worked out from the profile and the running time.
        /// </summary>
        public long EstimatedBytes { get; set; }

        /// <summary>
        /// Gets or sets the size of the finished file in bytes; null until it is ready.
        /// </summary>
        public long? Bytes { get; set; }

        /// <summary>
        /// Gets or sets the finished file's strong entity tag, quotes included, as the file answer sends it; null until it is ready.
        /// </summary>
        public string? ETag { get; set; }

        /// <summary>
        /// Gets or sets the finished file's tracks, read from the file itself, in the shape the server gives any media's
        /// tracks; null until it is ready.
        /// </summary>
        public IReadOnlyList<MediaStream>? Streams { get; set; }

        /// <summary>
        /// Gets or sets why it failed, in a sentence for the person who asked; null unless it failed.
        /// </summary>
        public string? Reason { get; set; }
    }
}
