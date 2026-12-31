#nullable disable

using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Books.Audnexus
{
    /// <summary>
    /// Names a book's chapters from Audible's list, when that list can be trusted.
    /// </summary>
    /// <remarks>
    /// Deliberately NOT <see cref="IPreRefreshProvider"/>: MetadataService runs
    /// pre-refresh custom providers, then the remote ones, then the rest — so by
    /// the time this runs, the probe has laid down the whole book's runtime and
    /// its file-derived chapters, and <see cref="AudnexusBookProvider"/> has
    /// settled an ASIN if one exists. Neither input exists any earlier in the
    /// same refresh, and running here is what lets the first refresh a book ever
    /// gets land titled chapters instead of needing a second pass.
    ///
    /// The ASIN is only read, never searched for — the matching judgement is
    /// made once, in the book provider, same as the image provider. That holds for
    /// the exact overlay. A split book whose chapters are its files, named after
    /// them, that the exact overlay cannot help (no ASIN, or another edition's
    /// timeline) goes to <see cref="AudnexusChapterNamer"/>, which may search the
    /// catalogue for editions of the same book and names the file chapters by
    /// their shape, never by another edition's offsets.
    /// </remarks>
    public class AudnexusChapterProvider : ICustomMetadataProvider<AudioBook>
    {
        private readonly AudnexusApi _api;
        private readonly IChapterManager _chapterManager;
        private readonly AudnexusChapterNamer _namer;
        private readonly ILogger<AudnexusChapterProvider> _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="AudnexusChapterProvider"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        /// <param name="chapterManager">The chapter manager.</param>
        /// <param name="configurationManager">The configuration manager, which keeps what each book's comparison came to.</param>
        /// <param name="loggerFactory">The logger factory.</param>
        public AudnexusChapterProvider(
            IHttpClientFactory httpClientFactory,
            IChapterManager chapterManager,
            IServerConfigurationManager configurationManager,
            ILoggerFactory loggerFactory)
        {
            _chapterManager = chapterManager;
            _logger = loggerFactory.CreateLogger<AudnexusChapterProvider>();
            _api = new AudnexusApi(httpClientFactory, loggerFactory.CreateLogger<AudnexusApi>());
            _namer = new AudnexusChapterNamer(_api, configurationManager, loggerFactory.CreateLogger<AudnexusChapterNamer>());
        }

        /// <inheritdoc />
        public string Name => "Audnexus";

        /// <inheritdoc />
        public async Task<ItemUpdateType> FetchAsync(AudioBook item, MetadataRefreshOptions options, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(item);

            // A part owned by a book has chapters only as slices of the book's
            // one timeline; the book is where the overlay belongs.
            if (!item.OwnerId.IsEmpty())
            {
                return ItemUpdateType.None;
            }

            var existing = _chapterManager.GetChapters(item.Id);
            if (!AudnexusChapterOverlay.ShouldOverlay(existing, item.Path, item.AdditionalParts))
            {
                return ItemUpdateType.None;
            }

            var asin = item.GetProviderId(AudnexusBookProvider.ProviderKey);
            AudnexusChapters remote = null;
            if (!string.IsNullOrWhiteSpace(asin))
            {
                remote = await _api.GetChaptersAsync(asin, cancellationToken).ConfigureAwait(false);
                var mapped = AudnexusChapterOverlay.Map(remote, item.RunTimeTicks);
                if (mapped.Count > 0)
                {
                    _chapterManager.SaveChapters(item, mapped);
                    _logger.LogDebug("Laid {Count} Audible chapter titles over {Title}", mapped.Count, item.Name);

                    // Chapters live in their own table; nothing on the item's row moved.
                    return ItemUpdateType.None;
                }

                _logger.LogDebug("Audible chapters for {Title} ({Asin}) are missing or from a different edition", item.Name, asin);
            }

            // The exact overlay could not be used. A book whose chapters are its
            // files may still take an edition's chapter names by their shape.
            var named = await _namer.NameAsync(item, existing, AudnexusMatch.FindAsin(item.ProviderIds, item.Path), remote, cancellationToken).ConfigureAwait(false);
            if (named is not null)
            {
                _chapterManager.SaveChapters(item, named);
            }

            return ItemUpdateType.None;
        }
    }
}
