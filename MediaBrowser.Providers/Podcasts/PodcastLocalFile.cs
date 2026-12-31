using System;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// One audio file a podcast's folder holds, by what can tie it to a feed entry.
    /// </summary>
    public sealed class PodcastLocalFile
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastLocalFile"/> class.
        /// </summary>
        /// <param name="stem">The file's name without its extension.</param>
        /// <param name="name">The title the library knows the file by, or null when the library has not seen it yet.</param>
        /// <param name="entryId">The feed entry the library matched it to, or null.</param>
        /// <param name="runTime">How long the file plays, or null when the library has not probed it.</param>
        /// <param name="itemId">The library episode the file is, or null when the library has not seen it yet.</param>
        public PodcastLocalFile(string stem, string? name, string? entryId, TimeSpan? runTime = null, Guid? itemId = null)
        {
            Stem = stem;
            Name = name;
            EntryId = entryId;
            RunTime = runTime;
            ItemId = itemId;
        }

        /// <summary>
        /// Gets the file's name without its extension.
        /// </summary>
        public string Stem { get; }

        /// <summary>
        /// Gets the title the library knows the file by, or null.
        /// </summary>
        public string? Name { get; }

        /// <summary>
        /// Gets the feed entry the library matched it to, or null.
        /// </summary>
        public string? EntryId { get; }

        /// <summary>
        /// Gets how long the file plays, or null when not known.
        /// </summary>
        public TimeSpan? RunTime { get; }

        /// <summary>
        /// Gets the library episode the file is, or null when the library has not seen it yet.
        /// </summary>
        public Guid? ItemId { get; }
    }
}
