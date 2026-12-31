#nullable disable

namespace MediaBrowser.Model.Podcasts
{
    /// <summary>
    /// Where a podcast's new episodes of one kind are filed, and under what name.
    /// </summary>
    /// <remarks>
    /// A podcast somebody has sorted into folders of their own (Mission to Zyxx:
    /// the show, its Live Shows, Mailbag Episodes, Bonus Content, The Young Old
    /// Derf Chronicals) would otherwise have every new episode written loose into
    /// the podcast's own folder. A route says which entries go where: every
    /// condition it sets must hold, the first route that matches is used, and an
    /// entry no route matches goes where it always went.
    /// </remarks>
    public class PodcastRoute
    {
        /// <summary>
        /// Gets or sets a pattern the entry's title must match (case ignored), or null for any title.
        /// </summary>
        /// <remarks>Its groups can be named in <see cref="Name"/> as {1}, {2} and so on.</remarks>
        public string Title { get; set; }

        /// <summary>
        /// Gets or sets a pattern the entry's show notes must match (case ignored), or null for any.
        /// </summary>
        public string Description { get; set; }

        /// <summary>
        /// Gets or sets the kinds of entry the route takes, as the feed calls them ("full", "bonus", "trailer"), separated by "|"; null for any.
        /// </summary>
        public string Type { get; set; }

        /// <summary>
        /// Gets or sets the label of the feed the entry must come from (case ignored), or null for any feed.
        /// </summary>
        /// <remarks>
        /// What tells a donor feed's episodes from the public feed's when their titles
        /// do not: "Donor" sends everything the bonus feed brings to Bonus Content.
        /// </remarks>
        public string Feed { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether entries this route matches are not fetched at all.
        /// </summary>
        /// <remarks>
        /// Trailers and announcements somebody does not want (Mission to Zyxx,
        /// 2026-10-05): a route with this set and no folder, put first, keeps them
        /// out. An entry asked for by name is fetched regardless.
        /// </remarks>
        public bool Skip { get; set; }

        /// <summary>
        /// Gets or sets the folder, under the podcast's own, the episode is written into; none for a route that skips.
        /// </summary>
        public string Folder { get; set; }

        /// <summary>
        /// Gets or sets the file name, without extension, as a template; null to name it the way the folder's files are already named.
        /// </summary>
        /// <remarks>
        /// {title} is the entry's title, {1} and up the groups of <see cref="Title"/>,
        /// {number} one more than the highest number the folder's file names start
        /// with after the template's own opening words, at their width:
        /// "{number} - D&amp;D Actual Play - {title}" after "23 - …" is "24 - …".
        /// </remarks>
        public string Name { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the episode keeps the feed's title rather than being shown under <see cref="Name"/>.
        /// </summary>
        /// <remarks>
        /// Off, the episode is shown under its name as the template writes it, with
        /// the feed title's own punctuation, and that name is kept through refreshes,
        /// to match a folder somebody named by hand.
        /// </remarks>
        public bool KeepFeedTitle { get; set; }
    }
}
