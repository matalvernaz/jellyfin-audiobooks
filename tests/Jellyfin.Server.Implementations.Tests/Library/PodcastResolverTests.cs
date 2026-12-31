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

/// <summary>
/// Which folder is a podcast, and which file is an episode.
/// </summary>
/// <remarks>
/// The rule is the folder's place: directly in the library it is a podcast,
/// anywhere deeper it is a plain folder, and every audio file under a podcasts
/// library is an episode however deep it sits.
/// </remarks>
public class PodcastResolverTests
{
    private static readonly NamingOptions _namingOptions = new();

    /// <summary>A library's physical location is a folder whose parent is the root, and its children are the podcasts.</summary>
    [Fact]
    public void ADirectoryDirectlyInTheLibraryIsAPodcast()
    {
        var resolved = new PodcastResolver().Resolve(DirectoryArgs(
            "/media/podcasts/SCPArchives",
            CollectionType.podcasts,
            new CollectionFolder { Name = "Podcasts" }));

        Assert.IsType<Podcast>(resolved);
    }

    /// <summary>A season folder, an "Album 03" folder or an images folder inside a podcast stays a folder.</summary>
    [Fact]
    public void ADirectoryInsideAPodcastIsNotAnotherPodcast()
    {
        var resolved = new PodcastResolver().Resolve(DirectoryArgs(
            "/media/podcasts/Adventures in Odyssey/Album 01 - The Adventure Begins",
            CollectionType.podcasts,
            new Folder { Name = "Adventures in Odyssey" }));

        Assert.Null(resolved);
    }

    [Theory]
    [InlineData(CollectionType.books)]
    [InlineData(CollectionType.music)]
    [InlineData(null)]
    public void OnlyAPodcastsLibraryHasPodcasts(CollectionType? collectionType)
    {
        var resolved = new PodcastResolver().Resolve(DirectoryArgs(
            "/media/other/Something",
            collectionType,
            new CollectionFolder { Name = "Other" }));

        Assert.Null(resolved);
    }

    [Fact]
    public void ThePhysicalLibraryLocationItselfIsNotAPodcast()
    {
        var resolved = new PodcastResolver().Resolve(DirectoryArgs(
            "/media/podcasts",
            CollectionType.podcasts,
            new AggregateFolder()));

        Assert.Null(resolved);
    }

    [Fact]
    public void AFileIsNeverAPodcast()
    {
        var args = new ItemResolveArgs(null, Mock.Of<ILibraryManager>())
        {
            CollectionType = CollectionType.podcasts,
            Parent = new CollectionFolder { Name = "Podcasts" },
            FileInfo = new FileSystemMetadata { FullName = "/media/podcasts/loose.mp3", IsDirectory = false },
            FileSystemChildren = System.Array.Empty<FileSystemMetadata>()
        };

        Assert.Null(new PodcastResolver().Resolve(args));
    }

    /// <summary>The audio resolver files the same mp3 differently by library, and a podcasts library gets episodes.</summary>
    [Theory]
    [InlineData(CollectionType.podcasts, typeof(PodcastEpisode))]
    [InlineData(CollectionType.music, typeof(Audio))]
    [InlineData(CollectionType.books, typeof(AudioBook))]
    public void AnAudioFileIsAnEpisodeOnlyInAPodcastsLibrary(CollectionType collectionType, System.Type expected)
    {
        var args = new ItemResolveArgs(null, Mock.Of<ILibraryManager>())
        {
            CollectionType = collectionType,
            Parent = new Folder { Name = "Show" },
            FileInfo = new FileSystemMetadata { FullName = "/media/x/Show/episode 12.mp3", IsDirectory = false },
            FileSystemChildren = System.Array.Empty<FileSystemMetadata>()
        };

        var resolved = new AudioResolver(_namingOptions).Resolve(args);

        Assert.NotNull(resolved);
        Assert.IsType(expected, resolved);
    }

    private static ItemResolveArgs DirectoryArgs(string path, CollectionType? collectionType, Folder parent)
    {
        return new ItemResolveArgs(null, Mock.Of<ILibraryManager>())
        {
            CollectionType = collectionType,
            Parent = parent,
            FileInfo = new FileSystemMetadata { FullName = path, IsDirectory = true },
            FileSystemChildren = new[] { "folder.jpg", "episode.mp3" }
                .Select(name => new FileSystemMetadata { FullName = path + "/" + name, IsDirectory = false })
                .ToArray()
        };
    }
}
