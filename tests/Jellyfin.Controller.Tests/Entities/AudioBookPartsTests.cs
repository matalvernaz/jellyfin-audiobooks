using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Controller.Tests.Entities;

/// <summary>
/// One refresh is enough when a split book's part leaves or arrives (2026-10-09).
/// </summary>
/// <remarks>
/// Nightmare Realm Summoner: two parts were moved out of the book's folder, and
/// the refresh after it removed their items but probed the book from its old list
/// of parts, failed on the first part that had gone, and kept the old length and
/// 306 chapters until a second refresh.
/// </remarks>
[Collection(Name)]
public sealed class AudioBookPartsTests : IDisposable
{
    /// <summary>The collection's name: these set BaseItem's statics, so they run alone.</summary>
    public const string Name = "AudioBookParts";

    private const string Folder = "/media/books/Actus/Nightmare Realm Summoner/Nightmare Realm Summoner";

    private readonly ILibraryManager? _previousLibraryManager = BaseItem.LibraryManager;
    private readonly IFileSystem? _previousFileSystem = BaseItem.FileSystem;
    private readonly IProviderManager? _previousProviderManager = BaseItem.ProviderManager;
    private readonly Microsoft.Extensions.Logging.ILogger<BaseItem>? _previousLogger = BaseItem.Logger;

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
        BaseItem.FileSystem = _previousFileSystem;
        BaseItem.ProviderManager = _previousProviderManager;
        BaseItem.Logger = _previousLogger;
    }

    private static (PartsBook Book, Mock<ILibraryManager> Library) Book(params (string Name, bool OnDisk)[] parts)
    {
        var book = new PartsBook
        {
            Id = Guid.NewGuid(),
            Name = "Nightmare Realm Summoner",
            Path = Folder + "/Nightmare Realm Summoner-01.m4b",
            ParentId = Guid.NewGuid(),
            AdditionalParts = Array.ConvertAll(parts, part => Folder + "/" + part.Name),
        };

        var library = new Mock<ILibraryManager>();
        var files = new Mock<IFileSystem>();
        foreach (var (name, onDisk) in parts)
        {
            var path = Folder + "/" + name;
            var id = Guid.NewGuid();
            library.Setup(x => x.GetNewItemId(path, typeof(AudioBook))).Returns(id);
            library.Setup(x => x.GetItemById(id)).Returns(new AudioBook { Id = id, Path = path, OwnerId = book.Id });
            files.Setup(x => x.FileExists(path)).Returns(onDisk);
        }

        var providers = new Mock<IProviderManager>();
        providers.Setup(x => x.RefreshSingleItem(It.IsAny<BaseItem>(), It.IsAny<MetadataRefreshOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MediaBrowser.Controller.Library.ItemUpdateType.None);

        BaseItem.LibraryManager = library.Object;
        BaseItem.FileSystem = files.Object;
        BaseItem.ProviderManager = providers.Object;
        BaseItem.Logger = NullLogger<BaseItem>.Instance;
        return (book, library);
    }

    [Fact]
    public async Task APartWhoseFileLeftIsOffTheBooksListBeforeTheBookIsProbed()
    {
        var (book, library) = Book(("Nightmare Realm Summoner-02.m4b", false), ("Nightmare Realm Summoner-03.m4b", true));

        var changed = await book.RefreshParts();

        Assert.True(changed);
        Assert.Equal(new[] { Folder + "/Nightmare Realm Summoner-03.m4b" }, book.AdditionalParts);
        library.Verify(x => x.DeleteItem(It.Is<BaseItem>(item => item.Path.EndsWith("-02.m4b", StringComparison.Ordinal)), It.IsAny<DeleteOptions>()), Times.Once);
    }

    [Fact]
    public async Task EveryPartLeavingLeavesABookOfOneFile()
    {
        var (book, _) = Book(("Nightmare Realm Summoner-02.m4b", false), ("Nightmare Realm Summoner-03.m4b", false));

        Assert.True(await book.RefreshParts());
        Assert.Empty(book.AdditionalParts);
        Assert.False(book.IsStacked);
    }

    [Fact]
    public async Task PartsThatAreAllThereLeaveTheListAlone()
    {
        var (book, _) = Book(("Nightmare Realm Summoner-02.m4b", true), ("Nightmare Realm Summoner-03.m4b", true));
        var before = book.AdditionalParts;

        Assert.False(await book.RefreshParts());
        Assert.Same(before, book.AdditionalParts);
    }

    /// <summary>
    /// A scan rewrites the list; the refresh it runs next is not a full one, so it has to ask for
    /// the whole book. That refresh runs on the book as read back from the database (the folder
    /// drops its cached children first), so what asks for it has to be saved with the book: on the
    /// rehearsal an in-memory flag was lost, and a part that came back left the book 23 parts long.
    /// </summary>
    [Fact]
    public void AScanThatFindsThePartsChangedHasTheRefreshOfTheBookAsSavedReadTheWholeBook()
    {
        var (book, _) = Book(("Nightmare Realm Summoner-02.m4b", true));
        var resolved = new AudioBook
        {
            Id = book.Id,
            Path = book.Path,
            AdditionalParts = new[] { Folder + "/Nightmare Realm Summoner-02.m4b", Folder + "/Nightmare Realm Summoner-03.m4b" },
        };

        Assert.False(book.RequiresRefresh());
        book.TakeResolved(resolved);
        var saved = JsonSerializer.Deserialize<AudioBook>(JsonSerializer.Serialize(book, typeof(AudioBook), JsonDefaults.Options), JsonDefaults.Options)!;

        Assert.Equal(resolved.AdditionalParts, saved.AdditionalParts);
        Assert.True(saved.RequiresRefresh());
        Assert.False(saved.RequiresRefresh());
    }

    [Fact]
    public void AScanThatFindsTheSamePartsAsksForNothing()
    {
        var (book, _) = Book(("Nightmare Realm Summoner-02.m4b", true));

        book.TakeResolved(new AudioBook { Id = book.Id, Path = book.Path, AdditionalParts = new[] { Folder + "/Nightmare Realm Summoner-02.m4b" } });

        Assert.False(book.RequiresRefresh());
    }

    /// <summary>A book whose part refresh a test can call.</summary>
    private sealed class PartsBook : AudioBook
    {
        public Task<bool> RefreshParts()
            => RefreshedOwnedItems(new MetadataRefreshOptions(Mock.Of<IDirectoryService>()), Array.Empty<FileSystemMetadata>(), CancellationToken.None);

        public void TakeResolved(AudioBook resolved) => UpdateFromResolvedItem(resolved);
    }
}

/// <summary>Runs <see cref="AudioBookPartsTests"/> on its own: it sets BaseItem's statics.</summary>
[CollectionDefinition(AudioBookPartsTests.Name, DisableParallelization = true)]
#pragma warning disable SA1402 // the collection belongs with the tests it isolates
public sealed class AudioBookPartsCollection
#pragma warning restore SA1402
{
}
