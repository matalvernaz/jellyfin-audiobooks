using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Library;

/// <summary>
/// After a library scan, removes the rows of split books' parts that their book no longer lists and whose file is gone.
/// </summary>
/// <remarks>
/// A part of a split book is an item its book owns. When a scan finds a part's
/// file gone it rewrites the book's list of parts, and from then on nothing
/// looked at the part's row again: the book's refresh walks only the parts it
/// lists, a folder's validation never sees owned items, and the database
/// cleanup removes only rows whose parent is gone, not rows with no parent at
/// all. The People of Sparks' second part (moved out 2026-09-23) stayed as such
/// a row, owned by its book, with no parent, through every refresh. Only the
/// row goes, the way the book's own refresh removes a part whose file has gone
/// (<see cref="DeleteOptions.DeleteFileLocation"/> false: internal metadata and
/// the database row, never a file), and only when the file is not on disk; a
/// part whose file is still there is left for the next scan to group.
/// <para>
/// A file looks gone, too, when the storage under it is down: this host's
/// network mount has wedged before, and then every file in the library looks
/// missing. So nothing is removed unless the library folder holding the part
/// can be listed and lists something (the scan skips a library folder that is
/// "inaccessible or empty" in the same way), and a part is left alone unless
/// its own folder can be listed and does not list it.
/// </para>
/// </remarks>
public class AudioBookPartCleanupPostScanTask : ILibraryPostScanTask
{
    /// <summary>
    /// How many books one query reads at a time.
    /// </summary>
    private const int BooksPerQuery = 500;

    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<AudioBookPartCleanupPostScanTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioBookPartCleanupPostScanTask"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system, asked whether a part's file is still there.</param>
    /// <param name="logger">The logger.</param>
    public AudioBookPartCleanupPostScanTask(ILibraryManager libraryManager, IFileSystem fileSystem, ILogger<AudioBookPartCleanupPostScanTask> logger)
    {
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task Run(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);

        var parts = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.AudioBook],
            HasOwnerId = true,
            DtoOptions = new DtoOptions(false) { EnableImages = false, EnableUserData = false },
        }).OfType<AudioBook>().ToList();
        progress.Report(30);

        var owners = new Dictionary<Guid, AudioBook>();
        foreach (var chunk in parts.Select(part => part.OwnerId).Where(id => !id.IsEmpty()).Distinct().Chunk(BooksPerQuery))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var owner in _libraryManager.GetItemList(new InternalItemsQuery
            {
                ItemIds = chunk,
                DtoOptions = new DtoOptions(false) { EnableImages = false, EnableUserData = false },
            }).OfType<AudioBook>())
            {
                owners[owner.Id] = owner;
            }
        }

        progress.Report(60);

        var gone = Unlisted(parts, owners, _fileSystem.FileExists);
        if (gone.Count == 0)
        {
            progress.Report(100);
            return Task.CompletedTask;
        }

        // A library folder that is missing, cannot be read or reads empty is
        // storage that is down, not a library that emptied; while any holding
        // one of these parts is, nothing is removed at all.
        var roots = _libraryManager.GetVirtualFolders()
            .SelectMany(folder => folder.Locations ?? Array.Empty<string>())
            .Where(location => !string.IsNullOrWhiteSpace(location))
            .Select(location => location.TrimEnd('/', '\\'))
            .Where(location => location.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var rootOf = gone.ToDictionary(part => part, part => RootOf(part.Path, roots));
        foreach (var root in rootOf.Values.OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (!Lists(root, out var entries) || entries.Count == 0)
            {
                _logger.LogWarning("Library folder {LibraryFolderPath} is inaccessible or empty; no part rows are removed this time", root);
                progress.Report(100);
                return Task.CompletedTask;
            }
        }

        var folders = new Dictionary<string, HashSet<string>?>(StringComparer.Ordinal);
        foreach (var part in gone)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rootOf[part] is null)
            {
                _logger.LogDebug("{Path} is in no library folder; its row is left", part.Path);
                continue;
            }

            // Its own folder has to be there and readable, and must not list it.
            var folder = Path.GetDirectoryName(part.Path) ?? string.Empty;
            if (!folders.TryGetValue(folder, out var names))
            {
                names = _fileSystem.DirectoryExists(folder) && Lists(folder, out var entries)
                    ? entries.Select(Path.GetFileName).OfType<string>().ToHashSet(StringComparer.Ordinal)
                    : null;
                folders[folder] = names;
            }

            if (names is null)
            {
                _logger.LogDebug("{Folder} cannot be read; the row of {Path} is left", folder, part.Path);
                continue;
            }

            if (names.Contains(Path.GetFileName(part.Path)))
            {
                continue;
            }

            _logger.LogInformation("{Path} is a part its book ({Owner}) no longer lists and its file is gone; removing its row, the file is not touched", part.Path, part.OwnerId);
            _libraryManager.DeleteItem(part, new DeleteOptions { DeleteFileLocation = false });
        }

        progress.Report(100);
        return Task.CompletedTask;
    }

    /// <summary>
    /// The parts whose rows go: their book does not list them (or is gone) and their file is not on disk.
    /// </summary>
    /// <param name="parts">Every split book's part.</param>
    /// <param name="owners">The books owning them, by id; a book missing here is gone.</param>
    /// <param name="fileExists">Whether a file is on disk.</param>
    /// <returns>The parts to remove.</returns>
    internal static IReadOnlyList<AudioBook> Unlisted(IEnumerable<AudioBook> parts, IReadOnlyDictionary<Guid, AudioBook> owners, Func<string, bool> fileExists)
    {
        var gone = new List<AudioBook>();
        foreach (var part in parts)
        {
            if (string.IsNullOrEmpty(part.Path) || !System.IO.Path.IsPathRooted(part.Path) || part.OwnerId.IsEmpty())
            {
                continue;
            }

            if (owners.TryGetValue(part.OwnerId, out var owner)
                && (string.Equals(owner.Path, part.Path, StringComparison.Ordinal)
                    || owner.AdditionalParts.Contains(part.Path, StringComparer.Ordinal)))
            {
                continue;
            }

            if (fileExists(part.Path))
            {
                continue;
            }

            gone.Add(part);
        }

        return gone;
    }

    /// <summary>
    /// The library folder a path is in: the longest one it is below.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="roots">The library folders, without a trailing separator.</param>
    /// <returns>The folder, or null when the path is in none.</returns>
    internal static string? RootOf(string path, IReadOnlyList<string> roots)
    {
        return roots
            .Where(root => path.Length > root.Length + 1
                && path.StartsWith(root, StringComparison.Ordinal)
                && (path[root.Length] == '/' || path[root.Length] == '\\'))
            .OrderByDescending(root => root.Length)
            .FirstOrDefault();
    }

    /// <summary>
    /// Lists a folder, as the scan does to see whether a library folder is there.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="entries">What it holds, when it could be read.</param>
    /// <returns>Whether it could be read; a missing folder reads as empty.</returns>
    private bool Lists(string folder, out IReadOnlyList<string> entries)
    {
        try
        {
            entries = _fileSystem.GetFileSystemEntryPaths(folder).ToList();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            _logger.LogWarning(ex, "{Folder} could not be listed", folder);
            entries = Array.Empty<string>();
            return false;
        }
    }
}
