using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

/// <summary>
/// The rows of split books' parts their book no longer lists, whose files are gone, go after a
/// scan; files are never touched. The People of Sparks' second part, moved out 2026-09-23, stayed
/// as such a row (owned by its book, no parent) through every refresh.
/// </summary>
public class AudioBookPartCleanupPostScanTaskTests
{
    private const string Root = "/media/audiobooks";

    private const string Sparks = Root + "/Jeanne DuPrau/The Books of Ember/The People of Sparks";

    private static readonly Guid _sparksId = Guid.Parse("08521DE3-3455-FFF1-4594-C88E3BA28231");

    private static readonly Guid _orphanId = Guid.Parse("3786254D-2F3B-E7ED-C7B9-B93E3ED53CFE");

    /// <summary>
    /// The task over a library whose one folder is <see cref="Root"/>, with the files in <paramref name="onDisk"/> on disk.
    /// </summary>
    /// <param name="parts">Every split book's part.</param>
    /// <param name="books">The books owning them.</param>
    /// <param name="onDisk">The files on disk; a folder exists, and lists them, when a file is in it or below it.</param>
    /// <param name="unreadable">Folders whose listing fails as a wedged network mount's does.</param>
    /// <param name="roots">The library's folders, when not just <see cref="Root"/>.</param>
    /// <param name="statFails">Files on disk that a look at the file itself misses, as a stale handle does.</param>
    /// <param name="listingMisses">Files on disk that their folder's listing does not show.</param>
    private static (AudioBookPartCleanupPostScanTask Task, Mock<ILibraryManager> Library) Cleanup(
        IReadOnlyList<AudioBook> parts,
        IReadOnlyList<AudioBook> books,
        ISet<string> onDisk,
        ISet<string>? unreadable = null,
        IReadOnlyList<string>? roots = null,
        ISet<string>? statFails = null,
        ISet<string>? listingMisses = null)
    {
        var library = new Mock<ILibraryManager>();
        library.Setup(x => x.GetItemList(It.Is<InternalItemsQuery>(q => q.HasOwnerId == true)))
            .Returns(parts.Cast<BaseItem>().ToList());
        library.Setup(x => x.GetItemList(It.Is<InternalItemsQuery>(q => q.ItemIds.Length > 0)))
            .Returns<InternalItemsQuery>(q => books.Where(book => q.ItemIds.Contains(book.Id)).Cast<BaseItem>().ToList());
        library.Setup(x => x.GetVirtualFolders())
            .Returns(new List<VirtualFolderInfo> { new() { Name = "Books", Locations = (roots ?? new[] { Root }).ToArray() } });

        var files = new Mock<IFileSystem>();
        files.Setup(x => x.FileExists(It.IsAny<string>())).Returns<string>(file => onDisk.Contains(file) && (statFails is null || !statFails.Contains(file)));
        files.Setup(x => x.DirectoryExists(It.IsAny<string>()))
            .Returns<string>(folder => onDisk.Any(file => file.StartsWith(folder + "/", StringComparison.Ordinal)));
        files.Setup(x => x.GetFileSystemEntryPaths(It.IsAny<string>(), It.IsAny<bool>()))
            .Returns<string, bool>((folder, _) =>
            {
                if (unreadable is not null && unreadable.Contains(folder))
                {
                    throw new IOException("Stale file handle");
                }

                // What the folder holds: its files and the folders below it, as the real listing gives them.
                return onDisk
                    .Where(file => file.StartsWith(folder + "/", StringComparison.Ordinal) && (listingMisses is null || !listingMisses.Contains(file)))
                    .Select(file => folder + "/" + file[(folder.Length + 1)..].Split('/')[0])
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
            });
        return (new AudioBookPartCleanupPostScanTask(library.Object, files.Object, NullLogger<AudioBookPartCleanupPostScanTask>.Instance), library);
    }

    private static AudioBook Part(Guid id, Guid owner, string path) => new() { Id = id, OwnerId = owner, Path = path, Name = Path.GetFileNameWithoutExtension(path) };

    private static AudioBook SparksBook() => new() { Id = _sparksId, Path = Sparks + "/The People of Sparks-01.m4b", AdditionalParts = Array.Empty<string>() };

    [Fact]
    public async Task APartItsBookNoLongerListsWhoseFileIsGoneLosesItsRowNotAFile()
    {
        var book = SparksBook();
        var orphan = Part(_orphanId, _sparksId, Sparks + "/The People of Sparks-02.m4b");
        var (task, library) = Cleanup(new[] { orphan }, new[] { book }, new HashSet<string> { book.Path });

        await task.Run(new Progress<double>(), TestContext.Current.CancellationToken);

        library.Verify(x => x.DeleteItem(It.Is<BaseItem>(item => item.Id.Equals(_orphanId)), It.Is<DeleteOptions>(options => !options.DeleteFileLocation)), Times.Once);
        library.Verify(x => x.DeleteItem(It.IsAny<BaseItem>(), It.Is<DeleteOptions>(options => options.DeleteFileLocation)), Times.Never);
    }

    [Fact]
    public async Task APartWhoseFileIsStillThereIsLeftForTheNextScan()
    {
        var book = SparksBook();
        var orphan = Part(_orphanId, _sparksId, Sparks + "/The People of Sparks-02.m4b");
        var (task, library) = Cleanup(new[] { orphan }, new[] { book }, new HashSet<string> { book.Path, orphan.Path });

        await task.Run(new Progress<double>(), TestContext.Current.CancellationToken);

        library.Verify(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<DeleteOptions>()), Times.Never);
    }

    /// <summary>A part its book still lists is the book refresh's to deal with, file or no file.</summary>
    [Fact]
    public async Task APartItsBookListsIsLeftAlone()
    {
        var second = Sparks + "/The People of Sparks-02.m4b";
        var book = new AudioBook { Id = _sparksId, Path = Sparks + "/The People of Sparks-01.m4b", AdditionalParts = new[] { second } };
        var (task, library) = Cleanup(new[] { Part(_orphanId, _sparksId, second) }, new[] { book }, new HashSet<string> { book.Path });

        await task.Run(new Progress<double>(), TestContext.Current.CancellationToken);

        library.Verify(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<DeleteOptions>()), Times.Never);
    }

    [Fact]
    public async Task APartWhoseBookIsGoneGoesOnlyWithItsFile()
    {
        var goneFile = Part(Guid.NewGuid(), Guid.NewGuid(), Root + "/Gone/Book-02.m4b");
        var stillThere = Part(Guid.NewGuid(), Guid.NewGuid(), Root + "/Gone/Book-03.m4b");
        var (task, library) = Cleanup(new[] { goneFile, stillThere }, Array.Empty<AudioBook>(), new HashSet<string> { stillThere.Path });

        await task.Run(new Progress<double>(), TestContext.Current.CancellationToken);

        library.Verify(x => x.DeleteItem(It.Is<BaseItem>(item => item.Id.Equals(goneFile.Id)), It.Is<DeleteOptions>(options => !options.DeleteFileLocation)), Times.Once);
        library.Verify(x => x.DeleteItem(It.Is<BaseItem>(item => item.Id.Equals(stillThere.Id)), It.IsAny<DeleteOptions>()), Times.Never);
    }

    [Fact]
    public void ABooksOwnFileIsNeverOneOfItsGoneParts()
    {
        var book = SparksBook();
        var self = Part(Guid.NewGuid(), _sparksId, book.Path);

        Assert.Empty(AudioBookPartCleanupPostScanTask.Unlisted(new[] { self }, new Dictionary<Guid, AudioBook> { [_sparksId] = book }, _ => false));
    }

    /// <summary>
    /// A library folder that is not there, or lists nothing, is a mount that is down, not a
    /// library that emptied: every file in it looks gone. The scan skips such a folder
    /// ("inaccessible or empty"), and so does this, for every part.
    /// </summary>
    [Fact]
    public async Task NothingIsRemovedWhileTheLibraryFolderIsMissing()
    {
        var book = SparksBook();
        var orphan = Part(_orphanId, _sparksId, Sparks + "/The People of Sparks-02.m4b");
        var other = Part(Guid.NewGuid(), Guid.NewGuid(), "/media/books/Other/Other-02.m4b");
        var (task, library) = Cleanup(new[] { orphan, other }, new[] { book }, new HashSet<string> { "/media/books/Other/Other-01.m4b" }, roots: new[] { Root, "/media/books" });

        await task.Run(new Progress<double>(), TestContext.Current.CancellationToken);

        library.Verify(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<DeleteOptions>()), Times.Never);
    }

    /// <summary>A wedged network mount: the folder is there, and reading it fails.</summary>
    [Fact]
    public async Task NothingIsRemovedWhileTheLibraryFolderCannotBeListed()
    {
        var book = SparksBook();
        var orphan = Part(_orphanId, _sparksId, Sparks + "/The People of Sparks-02.m4b");
        var (task, library) = Cleanup(new[] { orphan }, new[] { book }, new HashSet<string> { book.Path }, unreadable: new HashSet<string> { Root });

        await task.Run(new Progress<double>(), TestContext.Current.CancellationToken);

        library.Verify(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<DeleteOptions>()), Times.Never);
    }

    /// <summary>A part's own folder that cannot be read leaves that part alone; the others still go.</summary>
    [Fact]
    public async Task APartWhoseFolderIsMissingOrUnreadableIsLeftAlone()
    {
        var book = SparksBook();
        var orphan = Part(_orphanId, _sparksId, Sparks + "/The People of Sparks-02.m4b");
        var folderGone = Part(Guid.NewGuid(), Guid.NewGuid(), Root + "/Moved Away/Book/Book-02.m4b");
        var unreadable = Part(Guid.NewGuid(), Guid.NewGuid(), Root + "/Wedged/Book-02.m4b");
        var (task, library) = Cleanup(
            new[] { orphan, folderGone, unreadable },
            new[] { book },
            new HashSet<string> { book.Path, Root + "/Wedged/Book-01.m4b" },
            unreadable: new HashSet<string> { Root + "/Wedged" });

        await task.Run(new Progress<double>(), TestContext.Current.CancellationToken);

        library.Verify(x => x.DeleteItem(It.Is<BaseItem>(item => item.Id.Equals(_orphanId)), It.Is<DeleteOptions>(options => !options.DeleteFileLocation)), Times.Once);
        library.Verify(x => x.DeleteItem(It.Is<BaseItem>(item => item.Id.Equals(folderGone.Id)), It.IsAny<DeleteOptions>()), Times.Never);
        library.Verify(x => x.DeleteItem(It.Is<BaseItem>(item => item.Id.Equals(unreadable.Id)), It.IsAny<DeleteOptions>()), Times.Never);
    }

    /// <summary>The file's absence is seen twice: no file at the path, and none in its folder's listing.</summary>
    [Fact]
    public async Task AFileItsFolderStillListsIsNotGone()
    {
        var book = SparksBook();
        var orphan = Part(_orphanId, _sparksId, Sparks + "/The People of Sparks-02.m4b");

        // A look at the file itself misses it (a stale handle); its folder still lists it.
        var (task, library) = Cleanup(new[] { orphan }, new[] { book }, new HashSet<string> { book.Path, orphan.Path }, statFails: new HashSet<string> { orphan.Path });

        await task.Run(new Progress<double>(), TestContext.Current.CancellationToken);

        library.Verify(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<DeleteOptions>()), Times.Never);
    }

    /// <summary>And the other way about: a file found at its path is there, whatever its folder's listing shows.</summary>
    [Fact]
    public async Task AFileFoundAtItsPathIsNotGone()
    {
        var book = SparksBook();
        var orphan = Part(_orphanId, _sparksId, Sparks + "/The People of Sparks-02.m4b");
        var (task, library) = Cleanup(new[] { orphan }, new[] { book }, new HashSet<string> { book.Path, orphan.Path }, listingMisses: new HashSet<string> { orphan.Path });

        await task.Run(new Progress<double>(), TestContext.Current.CancellationToken);

        library.Verify(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<DeleteOptions>()), Times.Never);
    }

    /// <summary>A part outside every library folder is no library's to clean; a folder whose name only begins like one is outside it.</summary>
    [Fact]
    public async Task APartOutsideEveryLibraryFolderIsLeftAlone()
    {
        var outside = Part(Guid.NewGuid(), Guid.NewGuid(), "/elsewhere/Book/Book-02.m4b");
        var alongside = Part(Guid.NewGuid(), Guid.NewGuid(), Root + "Old/Book/Book-02.m4b");
        var (task, library) = Cleanup(
            new[] { outside, alongside },
            Array.Empty<AudioBook>(),
            new HashSet<string> { "/elsewhere/Book/Book-01.m4b", Root + "Old/Book/Book-01.m4b", Root + "/Someone/Book-01.m4b" });

        await task.Run(new Progress<double>(), TestContext.Current.CancellationToken);

        library.Verify(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<DeleteOptions>()), Times.Never);
    }
}
