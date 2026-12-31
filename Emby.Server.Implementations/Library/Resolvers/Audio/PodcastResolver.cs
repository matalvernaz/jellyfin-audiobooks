#nullable disable

using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Resolvers;

namespace Emby.Server.Implementations.Library.Resolvers.Audio
{
    /// <summary>
    /// Resolves a directory sitting directly in a podcasts library as a <see cref="Podcast"/>.
    /// </summary>
    /// <remarks>
    /// The rule is the directory's place, not its contents. A podcast folder
    /// may be empty for a moment (the downloader writes the cover first), may
    /// hold season folders, or may hold an <c>images/</c> folder of episode
    /// art; it is a podcast because of where it sits. Folders deeper down stay
    /// plain folders, and the episodes inside them are still the podcast's,
    /// which is why every episode listing must be recursive.
    /// </remarks>
    public class PodcastResolver : GenericFolderResolver<Podcast>
    {
        /// <inheritdoc />
        /// <remarks>Ahead of the catch-all <c>FolderResolver</c>, which runs last.</remarks>
        public override ResolverPriority Priority => ResolverPriority.Third;

        /// <inheritdoc />
        protected override Podcast Resolve(ItemResolveArgs args)
        {
            if (!args.IsDirectory || args.GetCollectionType() != CollectionType.podcasts)
            {
                return null;
            }

            var parent = args.Parent;
            if (parent is null || parent is AggregateFolder || parent is UserRootFolder)
            {
                return null;
            }

            // Directly in the library: the parent is the library's own folder
            // (which is how a library's physical locations are walked), or a
            // top parent for the one layout that walks them another way.
            if (parent is not ICollectionFolder && !parent.IsTopParent)
            {
                return null;
            }

            if (args.HasParent<Podcast>())
            {
                return null;
            }

            return new Podcast();
        }
    }
}
