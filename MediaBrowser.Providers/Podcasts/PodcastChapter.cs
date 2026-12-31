using System;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// One chapter a feed gives an episode.
    /// </summary>
    public sealed class PodcastChapter
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastChapter"/> class.
        /// </summary>
        /// <param name="start">Where it starts.</param>
        /// <param name="title">What it is called.</param>
        public PodcastChapter(TimeSpan start, string title)
        {
            Start = start;
            Title = title;
        }

        /// <summary>
        /// Gets where the chapter starts.
        /// </summary>
        public TimeSpan Start { get; }

        /// <summary>
        /// Gets what the chapter is called.
        /// </summary>
        public string Title { get; }
    }
}
