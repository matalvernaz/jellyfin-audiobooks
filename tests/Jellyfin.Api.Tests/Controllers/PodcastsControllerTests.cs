using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Constants;
using Jellyfin.Api.Controllers;
using Jellyfin.Api.Models.PodcastDtos;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Podcasts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

/// <summary>
/// The podcast actions opened to listeners: what a listener may and may not do is decided here, before the fetcher
/// is asked, and nothing a listener is answered carries a feed's address.
/// </summary>
public sealed class PodcastsControllerTests
{
    private const string DonorFeed = "https://donor.example.invalid/feeds/secret-token.rss";

    private readonly Mock<IPodcastFetcher> _fetcher = new();
    private readonly Mock<ILibraryManager> _library = new();
    private readonly Mock<ISessionManager> _sessions = new();
    private readonly Guid _caller = Guid.NewGuid();
    private readonly Podcast _podcast = new() { Id = Guid.NewGuid(), Name = "Mine", Path = Path.Combine(Path.GetTempPath(), "podcasts", "Mine") };

    public PodcastsControllerTests()
    {
        _library.Setup(x => x.GetItemById<Podcast>(_podcast.Id)).Returns(_podcast);
        _library.Setup(x => x.GetItemById<Podcast>(_podcast.Id, It.IsAny<User?>())).Returns(_podcast);
        _sessions.Setup(x => x.Sessions).Returns(new List<SessionInfo>());
    }

    [Fact]
    public async Task AListenerMayNotChooseWhatToFetchOrHowToSort()
    {
        var withBackfill = await Controller(keyholder: false).SubscribeToPodcast(new PodcastSubscribeRequest { FeedUrl = "https://feeds.example.invalid/x", Backfill = "all" });
        var withOrganize = await Controller(keyholder: false).SubscribeToPodcast(new PodcastSubscribeRequest { FeedUrl = "https://feeds.example.invalid/x", Organize = false });

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(withBackfill.Result).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(withOrganize.Result).StatusCode);
        _fetcher.Verify(x => x.SubscribeAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AListenersAddIsTheirsAndSortedAndItsAnswerCarriesNoAddress()
    {
        _fetcher.Setup(x => x.SubscribeAsync("https://feeds.example.invalid/x", null, null, true, true, _caller, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(FullStatus());

        var answer = (await Controller(keyholder: false).SubscribeToPodcast(new PodcastSubscribeRequest { FeedUrl = "https://feeds.example.invalid/x" })).Value;

        Assert.NotNull(answer);
        Assert.Equal(_podcast.Id, answer.ItemId);
        Assert.Equal("Mine", answer.Name);
        Assert.Null(answer.FeedUrl);
        Assert.Empty(answer.Feeds);
        Assert.Empty(answer.Routes);
        Assert.Null(answer.LastError);
    }

    /// <summary>
    /// A keyholder's add is sorted and keeps trailers out unless they say otherwise, as anyone's is.
    /// Everyone who adds a podcast gets the same experience.
    /// </summary>
    [Fact]
    public async Task AKeyholdersAddPassesTheirChoicesAndGetsTheWholeStatus()
    {
        _fetcher.Setup(x => x.SubscribeAsync("https://feeds.example.invalid/x", null, "all", true, true, _caller, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(FullStatus());

        var answer = (await Controller(keyholder: true).SubscribeToPodcast(new PodcastSubscribeRequest { FeedUrl = "https://feeds.example.invalid/x", Backfill = "all" })).Value;

        Assert.NotNull(answer);
        Assert.Equal(DonorFeed, answer.FeedUrl);
    }

    [Fact]
    public async Task AKeyholderWhoSaysNotToSortAShowIsHeard()
    {
        _fetcher.Setup(x => x.SubscribeAsync("https://feeds.example.invalid/x", null, null, false, true, _caller, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(FullStatus());

        var answer = (await Controller(keyholder: true).SubscribeToPodcast(new PodcastSubscribeRequest { FeedUrl = "https://feeds.example.invalid/x", Organize = false })).Value;

        Assert.NotNull(answer);
        _fetcher.Verify(x => x.SubscribeAsync("https://feeds.example.invalid/x", null, null, false, true, _caller, true, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Whoever adds a show chooses whether its trailers and announcements are kept out, a listener as much as a keyholder.
    /// </summary>
    /// <param name="keyholder">Whether the caller is a keyholder.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnyoneAddingAShowChoosesWhetherItsTrailersAreKeptOut(bool keyholder)
    {
        _fetcher.Setup(x => x.SubscribeAsync("https://feeds.example.invalid/x", null, null, true, false, _caller, keyholder, It.IsAny<CancellationToken>()))
            .ReturnsAsync(FullStatus());

        var answer = (await Controller(keyholder).SubscribeToPodcast(new PodcastSubscribeRequest { FeedUrl = "https://feeds.example.invalid/x", SkipTrailers = false })).Value;

        Assert.NotNull(answer);
        _fetcher.Verify(x => x.SubscribeAsync("https://feeds.example.invalid/x", null, null, true, false, _caller, keyholder, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AListenerChangingMoreThanFollowingIsRefused()
    {
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding { AddedByMe = true, CanChangeFollowing = true, CanRemove = true });

        var answer = await Controller(keyholder: false).SetPodcastSubscription(_podcast.Id, new PodcastSubscriptionUpdate { Subscribed = false, Keep = 3 });

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(answer.Result).StatusCode);
        _fetcher.Verify(x => x.SetSubscriptionAsync(It.IsAny<Podcast>(), It.IsAny<bool?>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<PodcastRoute[]?>(), It.IsAny<PodcastFeedSource[]?>(), It.IsAny<PodcastHeldBy[]?>(), It.IsAny<bool?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OnlyThePersonWhoAddedAShowStopsFollowingIt()
    {
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding());

        var answer = await Controller(keyholder: false).SetPodcastSubscription(_podcast.Id, new PodcastSubscriptionUpdate { Subscribed = false });

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(answer.Result).StatusCode);
        _fetcher.Verify(x => x.SetSubscriptionAsync(It.IsAny<Podcast>(), It.IsAny<bool?>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<PodcastRoute[]?>(), It.IsAny<PodcastFeedSource[]?>(), It.IsAny<PodcastHeldBy[]?>(), It.IsAny<bool?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ThePersonWhoAddedAShowStopsFollowingItAndHearsNoAddress()
    {
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding { AddedByMe = true, CanChangeFollowing = true, CanRemove = true });
        _fetcher.Setup(x => x.SetSubscriptionAsync(_podcast, false, null, null, null, null, null, null, It.IsAny<CancellationToken>())).ReturnsAsync(FullStatus());

        var answer = (await Controller(keyholder: false).SetPodcastSubscription(_podcast.Id, new PodcastSubscriptionUpdate { Subscribed = false })).Value;

        Assert.NotNull(answer);
        Assert.Null(answer.FeedUrl);
        _fetcher.Verify(x => x.SetSubscriptionAsync(_podcast, false, null, null, null, null, null, null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ThePersonWhoAddedAShowLetsItsTrailersInAndHearsNoAddress()
    {
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding { AddedByMe = true, CanChangeFollowing = true, CanRemove = true });
        _fetcher.Setup(x => x.SetSubscriptionAsync(_podcast, null, null, null, null, null, null, false, It.IsAny<CancellationToken>())).ReturnsAsync(FullStatus());

        var answer = (await Controller(keyholder: false).SetPodcastSubscription(_podcast.Id, new PodcastSubscriptionUpdate { SkipTrailers = false })).Value;

        Assert.NotNull(answer);
        Assert.Null(answer.FeedUrl);
        Assert.Empty(answer.Routes);
        _fetcher.Verify(x => x.SetSubscriptionAsync(_podcast, null, null, null, null, null, null, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OnlyThePersonWhoAddedAShowChoosesWhetherItsTrailersAreKeptOut()
    {
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding());

        var answer = await Controller(keyholder: false).SetPodcastSubscription(_podcast.Id, new PodcastSubscriptionUpdate { SkipTrailers = true });

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(answer.Result).StatusCode);
        _fetcher.Verify(x => x.SetSubscriptionAsync(It.IsAny<Podcast>(), It.IsAny<bool?>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<PodcastRoute[]?>(), It.IsAny<PodcastFeedSource[]?>(), It.IsAny<PodcastHeldBy[]?>(), It.IsAny<bool?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AListenerAskingToChangeNothingIsRefused()
    {
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding { AddedByMe = true, CanChangeFollowing = true, CanRemove = true });

        var answer = await Controller(keyholder: false).SetPodcastSubscription(_podcast.Id, new PodcastSubscriptionUpdate());

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(answer.Result).StatusCode);
        _fetcher.Verify(x => x.SetSubscriptionAsync(It.IsAny<Podcast>(), It.IsAny<bool?>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<PodcastRoute[]?>(), It.IsAny<PodcastFeedSource[]?>(), It.IsAny<PodcastHeldBy[]?>(), It.IsAny<bool?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AKeyholdersRoutesAndTrailersChoiceGoTogether()
    {
        var routes = new[] { new PodcastRoute { Folder = "Extras", Type = "bonus" } };
        _fetcher.Setup(x => x.SetSubscriptionAsync(_podcast, null, null, null, routes, null, null, true, It.IsAny<CancellationToken>())).ReturnsAsync(FullStatus());

        var answer = (await Controller(keyholder: true).SetPodcastSubscription(_podcast.Id, new PodcastSubscriptionUpdate { Routes = routes, SkipTrailers = true })).Value;

        Assert.NotNull(answer);
        _fetcher.Verify(x => x.SetSubscriptionAsync(_podcast, null, null, null, routes, null, null, true, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AShowIsNotRemovedWhileSomeoneIsPlayingOneOfItsEpisodes()
    {
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding { AddedByMe = true, CanRemove = true });
        var episode = new PodcastEpisode { Id = Guid.NewGuid(), Path = Path.Combine(_podcast.Path, "Season 1", "Episode 1.mp3") };
        _library.Setup(x => x.GetItemById(episode.Id)).Returns(episode);
        var session = new SessionInfo(_sessions.Object, NullLogger.Instance) { NowPlayingItem = new BaseItemDto { Id = episode.Id } };
        _sessions.Setup(x => x.Sessions).Returns(new List<SessionInfo> { session });

        var answer = await Controller(keyholder: false).RemovePodcast(_podcast.Id);

        Assert.IsType<ConflictObjectResult>(answer);
        _fetcher.Verify(x => x.RemoveAsync(It.IsAny<Podcast>(), It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<Func<bool>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AShowIsRemovedOnlyForSomeoneWhoMay()
    {
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding());

        var refused = await Controller(keyholder: false).RemovePodcast(_podcast.Id);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(refused).StatusCode);
        _fetcher.Verify(x => x.RemoveAsync(It.IsAny<Podcast>(), It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<Func<bool>>(), It.IsAny<CancellationToken>()), Times.Never);

        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding { AddedByMe = true, CanRemove = true });
        _fetcher.Setup(x => x.RemoveAsync(_podcast, _caller, false, It.IsAny<Func<bool>>(), It.IsAny<CancellationToken>())).ReturnsAsync(PodcastRemovalOutcome.Removed);

        Assert.IsType<NoContentResult>(await Controller(keyholder: false).RemovePodcast(_podcast.Id));
    }

    /// <summary>
    /// Somebody who starts playing the show while its removal waits for the show's fetch keeps it: the removal is handed
    /// a question it asks once the fetch has finished, and the question looks at the sessions when it is asked.
    /// </summary>
    [Fact]
    public async Task AShowSomeoneStartsPlayingDuringItsRemovalIsNotRemoved()
    {
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding { AddedByMe = true, CanRemove = true });
        var episode = new PodcastEpisode { Id = Guid.NewGuid(), Path = Path.Combine(_podcast.Path, "Episode 1.mp3") };
        _library.Setup(x => x.GetItemById(episode.Id)).Returns(episode);
        _fetcher.Setup(x => x.RemoveAsync(_podcast, _caller, false, It.IsAny<Func<bool>>(), It.IsAny<CancellationToken>()))
            .Returns<Podcast, Guid, bool, Func<bool>, CancellationToken>((_, _, _, someoneIsPlaying, _) =>
            {
                // Nobody was playing when the removal was asked for; somebody starts while it waits.
                var session = new SessionInfo(_sessions.Object, NullLogger.Instance) { NowPlayingItem = new BaseItemDto { Id = episode.Id } };
                _sessions.Setup(x => x.Sessions).Returns(new List<SessionInfo> { session });
                return Task.FromResult(someoneIsPlaying() ? PodcastRemovalOutcome.SomeoneIsPlaying : PodcastRemovalOutcome.Removed);
            });

        var refused = Assert.IsType<ConflictObjectResult>(await Controller(keyholder: false).RemovePodcast(_podcast.Id));

        Assert.StartsWith("Someone is listening to this show right now.", Assert.IsType<string>(refused.Value), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PodcastRemovalOutcome.StillFetching, "This show is downloading right now.")]
    [InlineData(PodcastRemovalOutcome.OutsideTheLibrary, "This show's folder is not inside the podcasts library")]
    [InlineData(PodcastRemovalOutcome.HoldsOtherFiles, "This show's folder holds audio the server did not download for it")]
    public async Task ARemovalThatDoesNotGoAheadSaysWhy(PodcastRemovalOutcome outcome, string sentence)
    {
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding { AddedByMe = true, CanRemove = true });
        _fetcher.Setup(x => x.RemoveAsync(_podcast, _caller, false, It.IsAny<Func<bool>>(), It.IsAny<CancellationToken>())).ReturnsAsync(outcome);

        var refused = Assert.IsType<ConflictObjectResult>(await Controller(keyholder: false).RemovePodcast(_podcast.Id));

        Assert.StartsWith(sentence, Assert.IsType<string>(refused.Value), StringComparison.Ordinal);
    }

    /// <summary>A folder the server cannot delete, for a moment or for want of permission, leaves the show here and says why.</summary>
    /// <param name="thrown">What deleting the folder threw.</param>
    /// <param name="sentence">How the answer begins.</param>
    [Theory]
    [InlineData(typeof(IOException), "Some of the show's files could not be removed just now.")]
    [InlineData(typeof(UnauthorizedAccessException), "The server is not allowed to remove some of this show's files")]
    public async Task AShowWhoseFolderCannotBeDeletedStaysAndSaysWhy(Type thrown, string sentence)
    {
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding { AddedByMe = true, CanRemove = true });
        _fetcher.Setup(x => x.RemoveAsync(_podcast, _caller, false, It.IsAny<Func<bool>>(), It.IsAny<CancellationToken>())).ThrowsAsync((Exception)Activator.CreateInstance(thrown)!);

        var refused = Assert.IsType<ConflictObjectResult>(await Controller(keyholder: false).RemovePodcast(_podcast.Id));

        Assert.StartsWith(sentence, Assert.IsType<string>(refused.Value), StringComparison.Ordinal);
    }

    /// <summary>
    /// A preview takes the feed's address in the body, never the query string, which a proxy's access log keeps: a
    /// donor feed's address is a password.
    /// </summary>
    [Fact]
    public async Task APreviewTakesTheAddressInTheBody()
    {
        var action = typeof(PodcastsController).GetMethod(nameof(PodcastsController.PreviewPodcastFeed))!;
        Assert.Single(action.GetCustomAttributes(typeof(HttpPostAttribute), false));
        Assert.Empty(action.GetCustomAttributes(typeof(HttpGetAttribute), false));
        Assert.Single(action.GetParameters()[0].GetCustomAttributes(typeof(FromBodyAttribute), false));

        _fetcher.Setup(x => x.PreviewFeedAsync(DonorFeed, It.IsAny<bool>(), It.IsAny<CancellationToken>())).ReturnsAsync(new PodcastPreview { Title = "Donor" });
        var answer = await Controller(keyholder: false).PreviewPodcastFeed(new PodcastPreviewRequest { FeedUrl = DonorFeed });

        Assert.Equal("Donor", answer.Value?.Title);
    }

    /// <summary>
    /// A preview says what the add would download first, the same add for everyone: trailers and announcements kept
    /// out unless the request lets them in, whoever is asking.
    /// </summary>
    /// <param name="keyholder">Whether the caller is a keyholder.</param>
    /// <param name="skipTrailers">The request's choice; null to leave it out.</param>
    /// <param name="previewed">What the preview is worked out with.</param>
    [Theory]
    [InlineData(false, null, true)]
    [InlineData(true, null, true)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    public async Task APreviewIsOfTheAddAsChosen(bool keyholder, bool? skipTrailers, bool previewed)
    {
        _fetcher.Setup(x => x.PreviewFeedAsync(DonorFeed, It.IsAny<bool>(), It.IsAny<CancellationToken>())).ReturnsAsync(new PodcastPreview { Title = "Donor" });

        await Controller(keyholder).PreviewPodcastFeed(new PodcastPreviewRequest { FeedUrl = DonorFeed, SkipTrailers = skipTrailers });

        _fetcher.Verify(x => x.PreviewFeedAsync(DonorFeed, previewed, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void AListenersImportMayNotChooseWhatToFetch()
    {
        var answer = Controller(keyholder: false).ImportPodcasts(new PodcastImportRequest { Opml = "<opml/>", Backfill = "latest:5" });

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(answer.Result).StatusCode);
        _fetcher.Verify(x => x.StartImport(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<Guid?>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public void AListenersImportChoosesWhetherTrailersAreKeptOut()
    {
        Controller(keyholder: false).ImportPodcasts(new PodcastImportRequest { Opml = "<opml/>", SkipTrailers = false });

        _fetcher.Verify(x => x.StartImport("<opml/>", null, true, false, _caller, false), Times.Once);
    }

    /// <summary>
    /// The list of a show's entries, and asking for one, go to the fetcher with whether the caller is a keyholder: only
    /// a keyholder is given, or may ask for, an entry the show's rules keep out.
    /// </summary>
    /// <param name="keyholder">Whether the caller is a keyholder.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EntriesAndAsksCarryWhetherTheCallerIsAKeyholder(bool keyholder)
    {
        _fetcher.Setup(x => x.EntriesAsync(_podcast, _caller, null, null, null, keyholder, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<PodcastFeedEntrySummary>());
        _fetcher.Setup(x => x.AskForAsync(_podcast, It.IsAny<IReadOnlyList<PodcastWantedEntry>>(), _caller, keyholder, It.IsAny<CancellationToken>()))
            .ReturnsAsync(FullStatus());

        await Controller(keyholder).GetPodcastEntries(_podcast.Id, null, null, null);
        await Controller(keyholder).FetchPodcastNow(_podcast.Id, new PodcastFetchRequest { Entries = new[] { new PodcastWantedEntry { Id = "g1" } } });

        _fetcher.Verify(x => x.EntriesAsync(_podcast, _caller, null, null, null, keyholder, It.IsAny<CancellationToken>()), Times.Once);
        _fetcher.Verify(x => x.AskForAsync(_podcast, It.IsAny<IReadOnlyList<PodcastWantedEntry>>(), _caller, keyholder, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AListenersAskIsAnsweredWithoutAnAddress()
    {
        var answer = await AnswerToAnAsk(keyholder: false);

        Assert.Equal(_podcast.Id, answer.ItemId);
        Assert.Equal("Mine", answer.Name);
        Assert.Null(answer.FeedUrl);
        Assert.Empty(answer.Feeds);
        Assert.Empty(answer.Routes);
        Assert.Null(answer.LastError);
    }

    [Fact]
    public async Task AKeyholdersAskIsAnsweredInFull()
    {
        var answer = await AnswerToAnAsk(keyholder: true);

        Assert.Equal(DonorFeed, answer.FeedUrl);
        Assert.Single(answer.Feeds);
    }

    [Fact]
    public void AnImportIsReadAsTheCaller()
    {
        var answer = Controller(keyholder: false).GetPodcastImport("abc");

        Assert.IsType<NotFoundResult>(answer.Result);
        _fetcher.Verify(x => x.ImportStatus("abc", _caller, false), Times.Once);
    }

    /// <summary>Handing a show to somebody hands them its removal, so it is for a keyholder, and goes by its own route.</summary>
    [Fact]
    public void HandingAShowOverIsForAKeyholder()
    {
        var action = typeof(PodcastsController).GetMethod(nameof(PodcastsController.SetPodcastAddedBy))!;

        var post = Assert.Single(action.GetCustomAttributes(typeof(HttpPostAttribute), false));
        Assert.Equal("{itemId}/AddedBy", ((HttpPostAttribute)post).Template);
        var authorize = Assert.Single(action.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), false));
        Assert.Equal(Policies.RequiresElevation, ((Microsoft.AspNetCore.Authorization.AuthorizeAttribute)authorize).Policy);
        Assert.Single(action.GetParameters()[1].GetCustomAttributes(typeof(FromBodyAttribute), false));
    }

    [Fact]
    public async Task AShowIsHandedToAnAccountThatExists()
    {
        var member = Account("member", disabled: false);
        var users = Users(member);
        _fetcher.Setup(x => x.SetAddedByAsync(_podcast, member.Id, It.IsAny<CancellationToken>())).ReturnsAsync(PodcastHandOverOutcome.Changed);

        var answer = await Controller(keyholder: true, users).SetPodcastAddedBy(_podcast.Id, new PodcastAddedByUpdate { UserId = member.Id });

        Assert.IsType<NoContentResult>(answer);
        _fetcher.Verify(x => x.SetAddedByAsync(_podcast, member.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AShowHandedToNobodyGoesToTheFetcherAsNobody()
    {
        _fetcher.Setup(x => x.SetAddedByAsync(_podcast, null, It.IsAny<CancellationToken>())).ReturnsAsync(PodcastHandOverOutcome.Changed);

        var answer = await Controller(keyholder: true, Users()).SetPodcastAddedBy(_podcast.Id, new PodcastAddedByUpdate { UserId = null });

        Assert.IsType<NoContentResult>(answer);
        _fetcher.Verify(x => x.SetAddedByAsync(_podcast, null, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>A show is not handed to an account the server does not have, an empty id, or a disabled account.</summary>
    /// <param name="which">Which account is named.</param>
    [Theory]
    [InlineData("unknown")]
    [InlineData("empty")]
    [InlineData("disabled")]
    public async Task AShowIsNotHandedToAnAccountThatCannotHaveIt(string which)
    {
        var disabled = Account("gone", disabled: true);
        var users = Users(disabled);
        var named = which switch
        {
            "unknown" => Guid.NewGuid(),
            "empty" => Guid.Empty,
            _ => disabled.Id,
        };

        var answer = await Controller(keyholder: true, users).SetPodcastAddedBy(_podcast.Id, new PodcastAddedByUpdate { UserId = named });

        var refused = Assert.IsType<BadRequestObjectResult>(answer);
        Assert.Equal(which == "disabled" ? "That account is disabled, so it cannot be given a show." : "No account on this server has that id.", refused.Value);
        _fetcher.Verify(x => x.SetAddedByAsync(It.IsAny<Podcast>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AShowTheLibraryDoesNotHaveIsNotHandedOver()
    {
        var answer = await Controller(keyholder: true, Users()).SetPodcastAddedBy(Guid.NewGuid(), new PodcastAddedByUpdate { UserId = null });

        Assert.IsType<NotFoundResult>(answer);
        _fetcher.Verify(x => x.SetAddedByAsync(It.IsAny<Podcast>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AHandOverThatDoesNotGoThroughSaysWhy()
    {
        _fetcher.Setup(x => x.SetAddedByAsync(_podcast, null, It.IsAny<CancellationToken>())).ReturnsAsync(PodcastHandOverOutcome.StillFetching);
        var busy = Assert.IsType<ConflictObjectResult>(await Controller(keyholder: true, Users()).SetPodcastAddedBy(_podcast.Id, new PodcastAddedByUpdate()));
        Assert.Equal("This show is downloading right now. Try again once its download has finished.", busy.Value);

        _fetcher.Setup(x => x.SetAddedByAsync(_podcast, null, It.IsAny<CancellationToken>())).ReturnsAsync(PodcastHandOverOutcome.NoOrder);
        var noOrder = Assert.IsType<NotFoundObjectResult>(await Controller(keyholder: true, Users()).SetPodcastAddedBy(_podcast.Id, new PodcastAddedByUpdate()));
        Assert.Equal("This show has no order on the server, so there is nothing to hand over.", noOrder.Value);

        _fetcher.Setup(x => x.SetAddedByAsync(_podcast, null, It.IsAny<CancellationToken>())).ReturnsAsync(PodcastHandOverOutcome.Gone);
        Assert.IsType<NotFoundResult>(await Controller(keyholder: true, Users()).SetPodcastAddedBy(_podcast.Id, new PodcastAddedByUpdate()));
    }

    /// <summary>Who added a show is a keyholder's to know: the answer a listener gets for following it carries none of it.</summary>
    [Fact]
    public async Task AListenerIsNotToldWhoAddedAShow()
    {
        var status = FullStatus();
        status.AddedBy = _caller;
        status.CanChangeAddedBy = true;
        status.Cadence = new PodcastCadence { LatestAt = DateTime.UtcNow, DaysBetween = 7, InLastYear = 52 };
        _fetcher.Setup(x => x.Standing(_podcast, _caller, false)).Returns(new PodcastStanding { AddedByMe = true, CanChangeFollowing = true, CanRemove = true });
        _fetcher.Setup(x => x.SetSubscriptionAsync(_podcast, false, null, null, null, null, null, null, It.IsAny<CancellationToken>())).ReturnsAsync(status);

        var answer = (await Controller(keyholder: false).SetPodcastSubscription(_podcast.Id, new PodcastSubscriptionUpdate { Subscribed = false })).Value;

        Assert.NotNull(answer);
        Assert.Null(answer.AddedBy);
        Assert.False(answer.CanChangeAddedBy);
    }

    private static User Account(string name, bool disabled)
    {
        var user = new User(name, "auth-provider", "reset-provider");
        user.SetPermission(PermissionKind.IsDisabled, disabled);
        return user;
    }

    private static IUserManager Users(params User[] accounts)
    {
        var users = new Mock<IUserManager>(MockBehavior.Strict);
        users.Setup(x => x.GetUserById(It.IsAny<Guid>())).Returns<Guid>(id => id.Equals(Guid.Empty)
            ? throw new ArgumentException("Guid can't be empty", nameof(id))
            : Array.Find(accounts, account => account.Id.Equals(id)));
        return users.Object;
    }

    private async Task<PodcastFetchStatus> AnswerToAnAsk(bool keyholder)
    {
        _fetcher.Setup(x => x.AskForAsync(_podcast, It.IsAny<IReadOnlyList<PodcastWantedEntry>>(), _caller, keyholder, It.IsAny<CancellationToken>()))
            .ReturnsAsync(FullStatus());

        var answer = await Controller(keyholder).FetchPodcastNow(_podcast.Id, new PodcastFetchRequest { Entries = new[] { new PodcastWantedEntry { Id = "g1" } } });

        return Assert.IsType<PodcastFetchStatus>(Assert.IsType<AcceptedResult>(answer).Value);
    }

    private PodcastFetchStatus FullStatus() => new()
    {
        ItemId = _podcast.Id,
        Name = "Mine",
        FeedUrl = DonorFeed,
        LastError = "The feed could not be read.",
        Feeds = new[] { new PodcastFeedSummary { Label = "Donor", Host = "donor.example.invalid" } },
        Routes = new[] { new PodcastRoute() },
    };

    private PodcastsController Controller(bool keyholder, IUserManager? users = null)
    {
        var claims = new List<Claim> { new(InternalClaimTypes.UserId, _caller.ToString("N")) };
        if (keyholder)
        {
            claims.Add(new Claim(ClaimTypes.Role, UserRoles.Administrator));
        }

        return new PodcastsController(_library.Object, _fetcher.Object, users ?? Mock.Of<IUserManager>(), _sessions.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) } },
        };
    }
}
