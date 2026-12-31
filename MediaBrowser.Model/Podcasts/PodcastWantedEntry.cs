#nullable disable

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// A feed entry somebody asked for by name: fetched whatever the podcast's order says, and filed where they say.
    /// </summary>
    /// <remarks>
    /// The way to the older episodes of a show without ordering its whole back
    /// catalogue: one trailer, one bonus episode, each put in its place in a
    /// folder somebody numbered by hand ("14.5 - Hiatus - The Paradox").
    /// </remarks>
    public class PodcastWantedEntry
    {
        /// <summary>
        /// Gets or sets the entry's id: its guid, or its audio address when it has none.
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// Gets or sets the folder, under the podcast's own, to write it into; null to leave it to the podcast's routes.
        /// </summary>
        public string Folder { get; set; }

        /// <summary>
        /// Gets or sets the name to give the file and show it under; null to leave it to the routes, or to the folder's own naming.
        /// </summary>
        public string Name { get; set; }
    }
}
