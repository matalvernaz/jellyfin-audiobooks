using System;
using System.Linq;
using Emby.Naming.Common;
using Emby.Server.Implementations.Library.Resolvers.Audio;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class AudioResolverTests
{
    private static readonly NamingOptions _namingOptions = new();

    [Theory]
    [InlineData("words.mp3")] // single non-tagged file
    [InlineData("chapter 01.mp3")]
    [InlineData("part 1.mp3")]
    [InlineData("chapter 01.mp3", "non-media.txt")]
    [InlineData("title.mp3", "title.epub")]
    [InlineData("01.mp3", "subdirectory/")] // single media file with sub-directory - note that this will hide any contents in the subdirectory
    public void Resolve_AudiobookDirectory_SingleResult(params string[] children)
    {
        var resolved = TestResolveChildren("/parent/title", children);
        Assert.NotNull(resolved);
    }

    [Theory]
    /* Results that can't be displayed as an audio book. */
    [InlineData] // no contents
    [InlineData("subdirectory/")]
    [InlineData("non-media.txt")]
    /* Names don't indicate parts of a single book. */
    [InlineData("Name.mp3", "Another Name.mp3")]
    /* Mismatched chapters, parts, and named files. */
    [InlineData("chapter 01.mp3", "part 2.mp3")]
    [InlineData("book title.mp3", "chapter name.mp3")] // "book title" resolves as alternate version of book based on directory name
    [InlineData("01 Content.mp3", "01 Credits.mp3")] // resolves as alternate versions of chapter 1
    [InlineData("Chapter Name.mp3", "Part 1.mp3")]
    public void Resolve_AudiobookDirectory_NoResult(params string[] children)
    {
        var resolved = TestResolveChildren("/parent/book title", children);
        Assert.Null(resolved);
    }

    /// <summary>
    /// Upstream asserts these resolve to nothing, because jellyfin-web cannot
    /// play a multi-file book. Here a book split across numbered files is one
    /// book with the later files as its parts, in number order.
    /// </summary>
    [Theory]
    [InlineData("01.mp3", "02.mp3")]
    [InlineData("chapter 01.mp3", "chapter 02.mp3")]
    [InlineData("part 1.mp3", "part 2.mp3")]
    [InlineData("chapter 01 part 01.mp3", "chapter 01 part 02.mp3")]
    public void Resolve_NumberedFolder_IsOneBookWithParts(params string[] children)
    {
        var resolved = TestResolveChildren("/parent/book title", children);

        var book = Assert.IsType<AudioBook>(resolved);
        Assert.Equal("/parent/book title/" + children[0], book.Path);
        Assert.Equal(new[] { "/parent/book title/" + children[1] }, book.AdditionalParts);
    }

    /// <summary>
    /// The naming layer files what it cannot number as extras or alternate
    /// versions, and the fork used to drop such a folder to loose files. In a
    /// books library a folder of same-shaped names is one book. Every shape
    /// here is a real folder that was listed as one row per file (2026-09-29).
    /// </summary>
    [Theory]
    [InlineData("Good Omens (alternate edition)", "Good Omens - 01 - 10.mp3|Good Omens - 02 - 10.mp3|Good Omens - 10 - 10.mp3", "Good Omens - 01 - 10.mp3", "Good Omens - 02 - 10.mp3|Good Omens - 10 - 10.mp3")]
    [InlineData("Nation (alternate edition)", "TPN1-8 Terry Pratchett - Nation.mp3|TPN2-8 Terry Pratchett - Nation.mp3|TPN8-8 Terry Pratchett - Nation.mp3", "TPN1-8 Terry Pratchett - Nation.mp3", "TPN2-8 Terry Pratchett - Nation.mp3|TPN8-8 Terry Pratchett - Nation.mp3")]
    [InlineData("Rogue Angel 21 - Paradox", "Rogue Angel 21 - D02-Paradox.mp3|Rogue Angel 21 - D01-Paradox.mp3|Rogue Angel 21 - D03-Paradox.mp3", "Rogue Angel 21 - D01-Paradox.mp3", "Rogue Angel 21 - D02-Paradox.mp3|Rogue Angel 21 - D03-Paradox.mp3")]
    [InlineData("Windswept 1 - Windswept", "WINDSWEPT01P03.mp3|WINDSWEPT01P01.mp3|WINDSWEPT01P02.mp3", "WINDSWEPT01P01.mp3", "WINDSWEPT01P02.mp3|WINDSWEPT01P03.mp3")]
    [InlineData("Nation", "Nation 10.mp3|Nation 9.mp3|Nation 1.mp3", "Nation 1.mp3", "Nation 9.mp3|Nation 10.mp3")]
    public void Resolve_UnnumberedFolderOfOneShape_IsOneBookInNameOrder(string folder, string children, string expectedFirst, string expectedParts)
    {
        var resolved = TestResolveChildren("/parent/" + folder, children.Split('|'));

        var book = Assert.IsType<AudioBook>(resolved);
        Assert.Equal("/parent/" + folder + "/" + expectedFirst, book.Path);
        Assert.Equal(
            expectedParts.Split('|').Select(p => "/parent/" + folder + "/" + p).ToArray(),
            book.AdditionalParts);
    }

    /// <summary>
    /// What stays loose: two containers of one recording, and names that do
    /// not agree on a shape, which is how a series in one folder looks.
    /// </summary>
    [Theory]
    [InlineData("Cultivation", "Cultivation.m4b", "Cultivation.mp3")]
    [InlineData("book title", "Name.mp3", "Another Name.mp3")]
    [InlineData("book title", "book title.mp3", "chapter name.mp3")]
    [InlineData("book title", "01 Content.mp3", "01 Credits.mp3")]
    [InlineData("Inheritance", "01 Into the Breach.mp3", "02 Hammerfall.mp3")]
    public void Resolve_UnnumberedFolderOfDifferentShapes_StaysLoose(string folder, params string[] children)
    {
        Assert.Null(TestResolveChildren("/parent/" + folder, children));
    }

    private Audio? TestResolveChildren(string parent, string[] children)
    {
        var childrenMetadata = children.Select(name => new FileSystemMetadata
        {
            FullName = parent + "/" + name,
            IsDirectory = name.EndsWith('/', StringComparison.Ordinal)
        }).ToArray();

        var resolver = new AudioResolver(_namingOptions);
        var itemResolveArgs = new ItemResolveArgs(
            null,
            Mock.Of<ILibraryManager>())
        {
            CollectionType = CollectionType.books,
            FileInfo = new FileSystemMetadata
            {
                FullName = parent,
                IsDirectory = true
            },
            FileSystemChildren = childrenMetadata
        };

        return resolver.Resolve(itemResolveArgs);
    }
}
