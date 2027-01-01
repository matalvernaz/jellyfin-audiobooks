using System;
using System.Collections.Generic;
using System.Security.Claims;
using Emby.Server.Implementations.Dto;
using Jellyfin.Api.Constants;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Common;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using MediaBrowser.Providers.Podcasts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Dto;

/// <summary>
/// A podcast's feed address can be a password, so only an administrator is told it, whoever's view of the podcast is asked for.
/// </summary>
[Collection("LibraryManagerTests")]
public sealed class PrivateProviderIdsTests : IDisposable
{
    private const string AppleId = "1131532370";
    private const string AppleProvider = "iTunes";
    private const string EntryAddress = "https://donor.example.invalid/audio/secret-token.mp3";
    private const string FeedAddress = "https://donor.example.invalid/feeds/secret-token.rss";

    private readonly HttpContextAccessor _asking = new();
    private readonly DtoService _dtoService;
    private readonly Podcast _podcast = new() { Id = Guid.NewGuid(), Name = "Mine" };
    private readonly ILibraryManager _previousLibraryManager = BaseItem.LibraryManager;
    private readonly IMediaSourceManager _previousMediaSourceManager = BaseItem.MediaSourceManager;

    public PrivateProviderIdsTests()
    {
        var library = new Mock<ILibraryManager>();
        BaseItem.LibraryManager = library.Object;
        // An episode is audio, whose details ask for its streams.
        var mediaSources = Mock.Of<IMediaSourceManager>(x => x.GetMediaStreams(It.IsAny<MediaStreamQuery>()) == Array.Empty<MediaStream>());
        BaseItem.MediaSourceManager = mediaSources;
        _podcast.SetProviderId(Podcast.FeedProviderId, FeedAddress);
        _podcast.SetProviderId(AppleProvider, AppleId);
        _dtoService = new DtoService(
            NullLogger<DtoService>.Instance,
            library.Object,
            Mock.Of<IUserDataManager>(),
            Mock.Of<IImageProcessor>(),
            Mock.Of<IProviderManager>(),
            Mock.Of<IRecordingsManager>(),
            Mock.Of<IApplicationHost>(),
            mediaSources,
            new Lazy<ILiveTvManager>(Mock.Of<ILiveTvManager>),
            Mock.Of<ITrickplayManager>(),
            Mock.Of<IChapterManager>(),
            _asking);
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
        BaseItem.MediaSourceManager = _previousMediaSourceManager;
    }

    [Fact]
    public void AListenerIsToldThereIsAFeedButNotWhere()
    {
        Asks(UserRoles.User);

        var told = Told(_podcast);

        Assert.Equal(PrivateProviderIds.StandIn, told[Podcast.FeedProviderId]);
        Assert.Equal(AppleId, told[AppleProvider]);
        Assert.Equal(2, told.Count);
    }

    /// <summary>
    /// The podcast handed to the next fetch is the same object, so the stand-in must never be written on it.
    /// </summary>
    [Fact]
    public void ThePodcastKeepsItsAddress()
    {
        Asks(UserRoles.User);

        Told(_podcast);

        Assert.Equal(FeedAddress, _podcast.FeedUrl);
    }

    [Fact]
    public void AnAdministratorIsToldTheAddress()
    {
        Asks(UserRoles.Administrator);

        Assert.Equal(FeedAddress, Told(_podcast)[Podcast.FeedProviderId]);
    }

    /// <summary>
    /// A program with an API key asks for a listener's view and needs the address all the same: who asks decides.
    /// </summary>
    [Fact]
    public void AListenersViewAskedForByAnAdministratorHasTheAddress()
    {
        Asks(UserRoles.Administrator);

        Assert.Equal(FeedAddress, Told(_podcast, new User("listener", "auth", "reset"))[Podcast.FeedProviderId]);
    }

    [Fact]
    public void NobodyAskingIsNotAnAdministrator()
    {
        Assert.Equal(PrivateProviderIds.StandIn, Told(_podcast)[Podcast.FeedProviderId]);
    }

    [Fact]
    public void WhatIsPassedOnToOthersHasNoAddressEvenWhenAnAdministratorAsked()
    {
        Asks(UserRoles.Administrator);

        var told = Told(_podcast, options: new DtoOptions(false) { Fields = [ItemFields.ProviderIds], SharedWithOthers = true });

        Assert.Equal(PrivateProviderIds.StandIn, told[Podcast.FeedProviderId]);
    }

    [Fact]
    public void AnEpisodesEntryIsPrivateToo()
    {
        Asks(UserRoles.User);
        var episode = new PodcastEpisode { Id = Guid.NewGuid(), Name = "One" };
        episode.SetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey, EntryAddress);

        Assert.Equal(PrivateProviderIds.StandIn, Told(episode)[PodcastEpisodeFeedProvider.EpisodeProviderKey]);
    }

    /// <summary>
    /// An app takes the id being there to mean the podcast has a feed.
    /// </summary>
    [Fact]
    public void APodcastWithoutAFeedIsNotSaidToHaveOne()
    {
        Asks(UserRoles.User);
        var unidentified = new Podcast { Id = Guid.NewGuid(), Name = "Unidentified" };
        unidentified.SetProviderId(AppleProvider, AppleId);

        Assert.Equal(new Dictionary<string, string> { [AppleProvider] = AppleId }, Told(unidentified));
    }

    private void Asks(string role)
        => _asking.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "Test")) };

    private Dictionary<string, string> Told(BaseItem item, User? user = null, DtoOptions? options = null)
        => _dtoService.GetBaseItemDto(item, options ?? new DtoOptions(false) { Fields = [ItemFields.ProviderIds] }, user).ProviderIds;
}
