using System;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Books;

/// <summary>
/// Service to manage audiobook metadata.
/// </summary>
public class AudioBookMetadataService : MetadataService<AudioBook, SongInfo>
{
    /// <summary>
    /// How many years a book's own year may sit from the catalogue's release
    /// date and still be left alone.
    /// </summary>
    /// <remarks>
    /// Within it is a print year against an audio release, or a marketplace a
    /// year late, which are not errors. The placeholder this exists for was
    /// twenty-six years out.
    /// </remarks>
    internal const int ReleaseYearSlack = 2;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioBookMetadataService"/> class.
    /// </summary>
    /// <param name="serverConfigurationManager">Instance of the <see cref="IServerConfigurationManager"/>.</param>
    /// <param name="logger">Instance of the <see cref="ILogger"/> interface.</param>
    /// <param name="providerManager">Instance of the <see cref="IProviderManager"/> interface.</param>
    /// <param name="fileSystem">Instance of the <see cref="IFileSystem"/> interface.</param>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="externalDataManager">Instance of the <see cref="IExternalDataManager"/> interface.</param>
    /// <param name="itemRepository">Instance of the <see cref="IItemRepository"/> interface.</param>
    public AudioBookMetadataService(
        IServerConfigurationManager serverConfigurationManager,
        ILogger<AudioBookMetadataService> logger,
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
    /// The audiobook lookup is built from the item before the prober reads its
    /// tags, so on a book's first refresh it carries the file name and no
    /// author, and the catalogue search refuses a match without an author
    /// every time. A book whose path named no ASIN could not be matched on the
    /// day it arrived, only by some later refresh: The Infinite Extent arrived
    /// on 2026-09-14 and was still unmatched ten days later, and a copy added
    /// on 2026-09-24 was searched as "The Infinite Extent" by nobody. The name,
    /// authors and album are taken from the book as probed. Not when
    /// identifying: there the lookup carries the result somebody chose.
    /// </remarks>
    protected override SongInfo UpdateLookupInfo(AudioBook item, SongInfo id, MetadataRefreshOptions options)
    {
        if (options.SearchResult is not null)
        {
            return id;
        }

        if (!string.IsNullOrWhiteSpace(item.Name))
        {
            id.Name = item.Name;
        }

        if (item.AlbumArtists.Count > 0)
        {
            id.AlbumArtists = item.AlbumArtists;
        }

        if (item.Artists.Count > 0)
        {
            id.Artists = item.Artists;
        }

        if (!string.IsNullOrWhiteSpace(item.Album))
        {
            id.Album = item.Album;
        }

        return id;
    }

    /// <inheritdoc />
    protected override void MergeData(
        MetadataResult<AudioBook> source,
        MetadataResult<AudioBook> target,
        MetadataField[] lockedFields,
        bool replaceData,
        bool mergeMetadataSettings)
    {
        var sourceItem = source.Item;
        var targetItem = target.Item;

        // Captured because the base merge fills an empty IndexNumber from the
        // source without knowing which series that number was counted within.
        var ownSeries = targetItem.SeriesName;
        var ownIndex = targetItem.IndexNumber;
        var ownOverview = targetItem.Overview;
        var ownPeople = target.People;
        var ownAlbumArtists = targetItem.AlbumArtists;
        var ownDate = targetItem.PremiereDate;
        var ownYear = targetItem.ProductionYear;

        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        // The base merge fills a date only where there is none, so on a full
        // refresh a year the file's tags gave the book outranks the release
        // date the catalogue just supplied: the prober writes the tag year back
        // first, and fill-only keeps it. Death Has Joined the Party, tagged 2000
        // and released 2026-05-28, went back to 2000 that way (2026-09-24).
        // Only on the pass that writes onto the book itself: the one that fills
        // the provider's result from the book passes mergeMetadataSettings
        // false, and there this would hand the tag year to the catalogue side.
        if (!replaceData
            && mergeMetadataSettings
            && sourceItem.PremiereDate is { } released
            && CatalogueDateOutranks(ownDate, ownYear, released))
        {
            targetItem.PremiereDate = released;
            targetItem.ProductionYear = released.Year;
        }

        if (sourceItem.Artists.Count > 0 && (replaceData || targetItem.Artists.Count == 0))
        {
            targetItem.Artists = sourceItem.Artists;
        }

        if (!string.IsNullOrWhiteSpace(sourceItem.Album) && (replaceData || string.IsNullOrEmpty(targetItem.Album)))
        {
            targetItem.Album = sourceItem.Album;
        }

        // Neither this nor the base merge carried a series, so a provider could
        // fill one in and it was dropped here, silently, before it ever reached
        // the item. IHasSeries is not part of the standard field set the base
        // knows about, and an audiobook is the only Audio that implements it.
        if (!string.IsNullOrWhiteSpace(sourceItem.SeriesName) && (replaceData || string.IsNullOrEmpty(targetItem.SeriesName)))
        {
            targetItem.SeriesName = sourceItem.SeriesName;
            targetItem.SeriesPresentationUniqueKey = sourceItem.SeriesPresentationUniqueKey;
        }

        // A catalogue miss supplies no replacement. Preserve the book's own
        // data even on Replace All, including manually repaired metadata.
        if (string.IsNullOrWhiteSpace(sourceItem.Overview))
        {
            targetItem.Overview = ownOverview;
        }

        if (source.People is null || source.People.Count == 0)
        {
            target.People = ownPeople;
        }

        if (sourceItem.AlbumArtists.Count == 0)
        {
            targetItem.AlbumArtists = ownAlbumArtists;
        }

        if (!sourceItem.IndexNumber.HasValue && !SeriesDisagree(ownSeries, sourceItem.SeriesName))
        {
            targetItem.IndexNumber = ownIndex;
        }

        // A book keeping its own series name must keep its own position with
        // it. The two travel together: a number counted within another series
        // is not a better answer to "which book is this", it is an answer to a
        // different question, and it would file the book at the wrong place in
        // the one it is actually in.
        //
        // Including when the position it keeps is none. Having no number is not
        // evidence that two differently named series count alike, so a book in
        // "Primary series" with no position, offered position 7 of "Different
        // anthology", stays in Primary series with no position rather than
        // becoming Primary series 7. Series identity and its numbering change
        // together or not at all -- which is what `replaceData` above does, and
        // it is unaffected: there the series comes from the source too.
        if (!replaceData && SeriesDisagree(ownSeries, sourceItem.SeriesName))
        {
            targetItem.IndexNumber = ownIndex;
        }
    }

    /// <summary>
    /// Whether two series names are both present and name different series.
    /// </summary>
    /// <param name="own">The name the item already carries.</param>
    /// <param name="incoming">The name a provider supplied.</param>
    /// <returns><c>true</c> when both are set and they differ.</returns>
    /// <remarks>
    /// Absence is not disagreement. A provider that names no series has not
    /// contradicted anything, and neither has an item that had none to begin
    /// with, so both cases answer false and leave the ordinary merge alone.
    /// </remarks>
    internal static bool SeriesDisagree(string? own, string? incoming)
        => !string.IsNullOrWhiteSpace(own)
            && !string.IsNullOrWhiteSpace(incoming)
            && !string.Equals(SeriesIdentity(own), SeriesIdentity(incoming), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether an incoming release date should replace the year a book has.
    /// </summary>
    /// <param name="ownDate">The book's date before the merge.</param>
    /// <param name="ownYear">The book's year before the merge.</param>
    /// <param name="incoming">The date the merge was offered.</param>
    /// <returns><c>true</c> when the book's year is a bare year more than <see cref="ReleaseYearSlack"/> out.</returns>
    /// <remarks>
    /// A bare year is what a tag gives: the prober turns "2000" into the first
    /// of January. A full date on the book is somebody's statement of the day
    /// and is left alone, and so is a year close enough to be the same
    /// release. No year at all is the base merge's business, which fills it.
    /// </remarks>
    internal static bool CatalogueDateOutranks(DateTime? ownDate, int? ownYear, DateTime? incoming)
    {
        if (incoming is null)
        {
            return false;
        }

        var year = ownYear ?? ownDate?.Year;
        if (year is null)
        {
            return false;
        }

        if (ownDate is { } date && (date.Month != 1 || date.Day != 1))
        {
            return false;
        }

        return Math.Abs(incoming.Value.Year - year.Value) > ReleaseYearSlack;
    }

    private static string SeriesIdentity(string value)
        => Regex.Replace(Regex.Replace(value.Trim(), @"^the\s+", string.Empty, RegexOptions.IgnoreCase), @"[^\p{L}\p{N}]+", " ").Trim();
}
