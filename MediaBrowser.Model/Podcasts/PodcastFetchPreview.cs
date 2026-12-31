#nullable disable

using System;

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// What the next fetch of a podcast would download and where each file would go, worked out the way the fetch itself works it out, without downloading anything.
    /// </summary>
    /// <remarks>
    /// The check to make before a feed or a route changes: Mission to Zyxx's donor
    /// feed, followed blind, would have fetched eight episodes a second time that
    /// its listener held under names of his own (2026-10-05).
    /// </remarks>
    public class PodcastFetchPreview
    {
        /// <summary>
        /// Gets or sets the podcast's item id.
        /// </summary>
        public Guid ItemId { get; set; }

        /// <summary>
        /// Gets or sets the podcast's name.
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Gets or sets how many entries its feeds list, once an episode two feeds carry is counted once.
        /// </summary>
        public int InFeed { get; set; }

        /// <summary>
        /// Gets or sets how many of those its folder holds.
        /// </summary>
        public int OnDisk { get; set; }

        /// <summary>
        /// Gets or sets how many entries the podcast's routes keep out (trailers, announcements), never fetched unless asked for by name.
        /// </summary>
        public int Excluded { get; set; }

        /// <summary>
        /// Gets or sets what the next fetch would download, in the order it would: asked for, new (oldest first), tried again, then the back catalogue (newest first, unless it is a serial's first episodes or the podcast's routes number files as they arrive).
        /// </summary>
        public PodcastPlannedEntry[] Entries { get; set; } = Array.Empty<PodcastPlannedEntry>();

        /// <summary>
        /// Gets or sets why nothing would be fetched, in a sentence; empty when something would.
        /// </summary>
        public string Reason { get; set; }
    }
}
