using System.Collections.Generic;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// How a podcast's episodes are sorted into folders, as <see cref="PodcastOrganizer"/> works it out.
    /// </summary>
    public sealed class PodcastOrganizePlan
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PodcastOrganizePlan"/> class.
        /// </summary>
        /// <param name="routes">The routes that do the sorting, in the order they are tried.</param>
        /// <param name="series">The folders given to series found in the feed.</param>
        /// <param name="bySeason">Whether the show's own episodes go into a folder per season.</param>
        public PodcastOrganizePlan(IReadOnlyList<PodcastRoute> routes, IReadOnlyList<string> series, bool bySeason)
        {
            Routes = routes;
            Series = series;
            BySeason = bySeason;
        }

        /// <summary>
        /// Gets the routes that do the sorting, in the order they are tried.
        /// </summary>
        public IReadOnlyList<PodcastRoute> Routes { get; }

        /// <summary>
        /// Gets the folders given to series found in the feed.
        /// </summary>
        public IReadOnlyList<string> Series { get; }

        /// <summary>
        /// Gets a value indicating whether the show's own episodes go into a folder per season.
        /// </summary>
        public bool BySeason { get; }
    }
}
