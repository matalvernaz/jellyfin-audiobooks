using System.Collections.Generic;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Podcasts;

/// <summary>
/// Refreshes a <see cref="Podcast"/>: its own providers, then what its episodes add up to.
/// </summary>
/// <remarks>
/// Exists so that a podcast is refreshed with podcast providers. The service
/// is chosen by item type, and without this one a <see cref="Podcast"/> would
/// fall to the plain folder service, which asks only folder providers and so
/// never reaches the feed.
/// </remarks>
public class PodcastMetadataService : MetadataService<Podcast, PodcastInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PodcastMetadataService"/> class.
    /// </summary>
    /// <param name="serverConfigurationManager">Instance of the <see cref="IServerConfigurationManager"/>.</param>
    /// <param name="logger">Instance of the <see cref="ILogger"/> interface.</param>
    /// <param name="providerManager">Instance of the <see cref="IProviderManager"/> interface.</param>
    /// <param name="fileSystem">Instance of the <see cref="IFileSystem"/> interface.</param>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="externalDataManager">Instance of the <see cref="IExternalDataManager"/> interface.</param>
    /// <param name="itemRepository">Instance of the <see cref="IItemRepository"/> interface.</param>
    public PodcastMetadataService(
        IServerConfigurationManager serverConfigurationManager,
        ILogger<PodcastMetadataService> logger,
        IProviderManager providerManager,
        IFileSystem fileSystem,
        ILibraryManager libraryManager,
        IExternalDataManager externalDataManager,
        IItemRepository itemRepository)
        : base(serverConfigurationManager, logger, providerManager, fileSystem, libraryManager, externalDataManager, itemRepository)
    {
    }

    /// <inheritdoc />
    /// <remarks>
    /// The oldest episode on disk is when the podcast began, and it beats the
    /// feed's own answer: a feed lists its last hundred episodes or so, while
    /// the files may go back to the first. The feed's date only stands when no
    /// episode carries one.
    /// </remarks>
    protected override bool EnableUpdatingPremiereDateFromChildren => true;

    /// <inheritdoc />
    protected override IReadOnlyList<BaseItem> GetChildrenForMetadataUpdates(Podcast item)
        => item.GetRecursiveChildren(i => i is PodcastEpisode);
}
