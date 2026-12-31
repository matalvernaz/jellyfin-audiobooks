using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Podcasts;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// An OPML file imported: each feed read and, if it is not here yet, ordered, one at a time in the background,
    /// through the real fetcher against a fake feed host and a temporary podcasts library.
    /// </summary>
    // These swap the static BaseItem.LibraryManager, as upstream's ExternalId and TV tests do, so they run in the
    // same collection: in parallel with those, either side could read the other's mock and fail at random
    // (seen twice in a row while merging 12.4, 2026-10-31).
    [Collection("LibraryManagerTests")]
    public class PodcastImportTests
    {
        private const string Host = "https://feeds.example.invalid/";

        /// <summary>
        /// A show with a trailer for its first season, three episodes with an announcement among them, and a trailer for
        /// its next season newest of all: (id, title, day of September 2025, type, season).
        /// </summary>
        private static readonly (string Id, string Title, int Day, string Type, int? Season)[] _trailered =
        {
            ("t0", "Season One Trailer", 1, "trailer", null),
            ("e1", "Episode 1", 2, "full", null),
            ("e2", "Episode 2", 3, "full", null),
            ("a", "Announcing a Live Show", 4, "full", null),
            ("e3", "Episode 3", 5, "full", null),
            ("t", "Season Two Is Coming", 6, "trailer", null),
        };

        /// <summary>A weekly show: four Mondays of September 2025, newest first.</summary>
        private static readonly (string Id, string Title, int Day, string Type, int? Season)[] _weekly =
        {
            ("w4", "Week Four", 22, "full", null),
            ("w3", "Week Three", 15, "full", null),
            ("w2", "Week Two", 8, "full", null),
            ("w1", "Week One", 1, "full", null),
        };

        [Fact]
        public async Task TheShowsAFileListsAreAddedAndTheirFoldersMade()
        {
            using var server = new Server();
            server.Feed("zyxx", "Mission to Zyxx");
            server.Feed("scp", "SCP Archives");

            var started = server.Fetcher.StartImport(Opml(("Mission to Zyxx", Host + "zyxx"), ("SCP Archives", Host + "scp")), "latest:2", true);
            var status = await server.Finished(started.Id);

            server.AssertDone(status);
            Assert.Equal(2, status.Added);
            Assert.All(status.Feeds, feed => Assert.Equal("added", feed.Outcome));
            Assert.True(Directory.Exists(Path.Combine(server.Root, "Mission to Zyxx")));
            Assert.True(File.Exists(Path.Combine(server.Root, "SCP Archives", "podcast.nfo")));
            Assert.Equal(2, server.Configuration.Subscriptions.Length);
            Assert.All(server.Configuration.Subscriptions, order => Assert.Equal("latest:2", order.Backfill));
            Assert.Equal(2, status.Feeds.Count(feed => feed.PodcastId is not null));
        }

        [Fact]
        public async Task AShowAlreadyHereIsLeftAsItIsFollowedOrNot()
        {
            using var server = new Server();
            server.Feed("zyxx", "Mission to Zyxx");
            server.Feed("scp", "SCP Archives");
            var zyxx = server.Existing("Mission to Zyxx", Host + "zyxx", subscribed: true, backfill: "all");
            var scp = server.Existing("SCP Archives", Host + "scp", subscribed: false, backfill: string.Empty);

            var started = server.Fetcher.StartImport(Opml(("Zyxx", Host + "zyxx"), ("SCP", Host + "scp")), "latest:5", true);
            var status = await server.Finished(started.Id);

            server.AssertDone(status);
            Assert.Equal(0, status.Added);
            Assert.Equal("alreadyHere", status.Feeds[0].Outcome);
            Assert.Equal(PodcastFetcher.HereAndFollowed, status.Feeds[0].Reason);
            Assert.Equal(zyxx.Id, status.Feeds[0].PodcastId);
            Assert.Equal("alreadyHere", status.Feeds[1].Outcome);
            Assert.Equal(PodcastFetcher.HereNotFollowed, status.Feeds[1].Reason);
            Assert.Equal(scp.Id, status.Feeds[1].PodcastId);
            // Nothing re-followed and no backfill re-ordered: the owner's choices stand.
            Assert.False(server.Configuration.Subscriptions.Single(order => order.FeedUrl == Host + "scp").Subscribed);
            Assert.Equal("all", server.Configuration.Subscriptions.Single(order => order.FeedUrl == Host + "zyxx").Backfill);
            Assert.Equal(0, server.Reads);
        }

        /// <summary>The file spells the feed in capitals; the order was stored as typed. Still here, nothing duplicated.</summary>
        [Fact]
        public async Task AFeedHereUnderAnotherSpellingIsAlreadyHere()
        {
            using var server = new Server();
            server.Feed("zyxx", "Mission to Zyxx");
            server.Existing("Mission to Zyxx", Host + "zyxx", subscribed: true, backfill: string.Empty);

            var started = server.Fetcher.StartImport(Opml(("Zyxx", "HTTPS://Feeds.Example.invalid/zyxx")), null, true);
            var status = await server.Finished(started.Id);

            Assert.Equal("alreadyHere", Assert.Single(status.Feeds).Outcome);
            Assert.Single(server.Configuration.Subscriptions);
            Assert.Single(Directory.GetDirectories(server.Root));
        }

        /// <summary>
        /// A person adding one show with a title keeps the order whether or not its
        /// feed answers; a file of fifty must not fill the library with dead folders.
        /// </summary>
        [Fact]
        public async Task ATitledDeadFeedIsRefusedAndNothingIsMade()
        {
            using var server = new Server();
            server.Answer("dead", () => new HttpResponseMessage(HttpStatusCode.NotFound));

            var started = server.Fetcher.StartImport(Opml(("A show that moved", Host + "dead")), null, true);
            var status = await server.Finished(started.Id);

            server.AssertDone(status);
            var feed = Assert.Single(status.Feeds);
            Assert.Equal("refused", feed.Outcome);
            Assert.Equal(PodcastFetcher.FeedUnreadable, feed.Reason);
            Assert.Empty(Directory.GetDirectories(server.Root));
            Assert.Empty(server.Configuration.Subscriptions);
        }

        [Fact]
        public async Task AnAddressOnThisMachineIsRefusedWithoutBeingFetched()
        {
            using var server = new Server();

            var started = server.Fetcher.StartImport(Opml(("Local", "http://127.0.0.1/feed.xml"), ("Also local", "http://localhost/feed.xml")), null, true);
            var status = await server.Finished(started.Id);

            Assert.All(status.Feeds, feed => Assert.Equal("refused", feed.Outcome));
            Assert.All(status.Feeds, feed => Assert.Equal(PodcastFeedUrls.LocalAddress, feed.Reason));
            Assert.Equal(0, server.Requests);
        }

        /// <summary>
        /// The subscribe reuses a folder by name and rewrites its nfo with the second
        /// feed, re-identifying the first show. The import refuses the second instead.
        /// </summary>
        [Fact]
        public async Task TwoFeedsWithOneTitleAddTheFirstAndRefuseTheSecond()
        {
            using var server = new Server();
            server.Feed("bonus1", "Bonus Content");
            server.Feed("bonus2", "Bonus Content");

            var started = server.Fetcher.StartImport(Opml(("Bonus Content", Host + "bonus1"), ("Bonus Content", Host + "bonus2")), null, true);
            var status = await server.Finished(started.Id);

            Assert.Equal("added", status.Feeds[0].Outcome);
            Assert.Equal("refused", status.Feeds[1].Outcome);
            Assert.Equal("A show called Bonus Content is already here under another feed.", status.Feeds[1].Reason);
            var nfo = await File.ReadAllTextAsync(Path.Combine(server.Root, "Bonus Content", "podcast.nfo"), TestContext.Current.CancellationToken);
            Assert.Contains(Host + "bonus1", nfo, StringComparison.Ordinal);
            Assert.DoesNotContain(Host + "bonus2", nfo, StringComparison.Ordinal);
        }

        [Fact]
        public async Task OneImportIsReadAtATime()
        {
            using var server = new Server();
            using var gate = new ManualResetEventSlim(false);
            server.Answer("slow", () =>
            {
                gate.Wait(TimeSpan.FromSeconds(10));
                return Server.Rss("Slow");
            });
            server.Feed("quick", "Quick");

            var first = server.Fetcher.StartImport(Opml(("Slow", Host + "slow")), null, true);
            var ex = Assert.Throws<InvalidOperationException>(() => server.Fetcher.StartImport(Opml(("Quick", Host + "quick")), null, true));
            Assert.Equal(PodcastFetcher.ImportAlreadyReading, ex.Message);

            gate.Set();
            await server.Finished(first.Id);
            var second = server.Fetcher.StartImport(Opml(("Quick", Host + "quick")), null, true);
            server.AssertDone(await server.Finished(second.Id));
        }

        [Fact]
        public async Task ABadBackfillIsRefusedBeforeAnythingStarts()
        {
            using var server = new Server();
            server.Feed("zyxx", "Mission to Zyxx");

            Assert.Throws<ArgumentException>(() => server.Fetcher.StartImport(Opml(("Zyxx", Host + "zyxx")), "latest:x", true));

            Assert.Equal(0, server.Requests);
            Assert.Empty(server.Configuration.Subscriptions);
        }

        [Fact]
        public async Task AFinishedImportIsForgottenAfterAWhile()
        {
            using var server = new Server();
            server.Feed("zyxx", "Mission to Zyxx");

            var started = server.Fetcher.StartImport(Opml(("Zyxx", Host + "zyxx")), null, true);
            await server.Finished(started.Id);
            Assert.NotNull(server.Fetcher.ImportStatus(started.Id));

            server.Clock.Advance(PodcastFetcher.ImportRetention + TimeSpan.FromSeconds(1));

            Assert.Null(server.Fetcher.ImportStatus(started.Id));
        }

        [Fact]
        public async Task OnlyAFewImportsAreRememberedAndTheOldestGoesFirst()
        {
            using var server = new Server();
            server.Feed("zyxx", "Mission to Zyxx");
            var ids = new List<string>();
            for (var round = 0; round < PodcastFetcher.MostImportsKept + 1; round++)
            {
                var started = server.Fetcher.StartImport(Opml(("Zyxx", Host + "zyxx")), null, true);
                await server.Finished(started.Id);
                ids.Add(started.Id);
                server.Clock.Advance(TimeSpan.FromSeconds(1));
            }

            Assert.Null(server.Fetcher.ImportStatus(ids[0]));
            Assert.All(ids.Skip(1), id => Assert.NotNull(server.Fetcher.ImportStatus(id)));
        }

        /// <summary>
        /// The library goes away on the third feed: the import fails with its sentence, keeps what it
        /// decided, and the two shows already added still get their first read and fetch.
        /// </summary>
        [Fact]
        public async Task AFailureKeepsWhatWasDecidedAndTheAddedShowsStillStart()
        {
            using var server = new Server();
            server.Feed("one", "One");
            server.Feed("two", "Two");
            server.Feed("three", "Three");
            server.LibraryVanishesAfterSubscriptions = 2;

            var started = server.Fetcher.StartImport(Opml(("One", Host + "one"), ("Two", Host + "two"), ("Three", Host + "three")), null, true);
            var status = await server.Finished(started.Id);

            Assert.Equal("failed", status.State);
            Assert.Equal(PodcastFetcher.NoPodcastsLibrary, status.Error);
            Assert.Equal(new[] { "added", "added", "waiting" }, status.Feeds.Select(feed => feed.Outcome).ToArray());
            Assert.Equal(2, status.Done);
            var fetched = await server.AllFetchesStarted(started.Id);
            Assert.Equal(2, fetched.Fetching);
            Assert.Equal(2, server.Refreshed.Count);
        }

        /// <summary>One show failing to start its first read stops none of the others.</summary>
        [Fact]
        public async Task OneShowFailingToStartStopsNoneOfTheOthers()
        {
            using var server = new Server();
            server.Feed("one", "One");
            server.Feed("two", "Two");
            server.Feed("three", "Three");
            server.RefreshThrowsFor = "Two";

            var started = server.Fetcher.StartImport(Opml(("One", Host + "one"), ("Two", Host + "two"), ("Three", Host + "three")), null, true);
            var status = await server.Finished(started.Id);
            var fetched = await server.AllFetchesStarted(started.Id);

            server.AssertDone(status);
            Assert.Equal(3, fetched.Fetching);
            Assert.Equal(new[] { "One", "Three", "Two" }, server.Refreshed.OrderBy(name => name, StringComparer.Ordinal).ToArray());
        }

        /// <summary>
        /// A folder of the show's name is in the library folder but not in the library: a show waiting for a scan,
        /// or one filed by hand, whose nfo may name another feed. The import leaves it alone rather than giving
        /// it this feed and fetching into it.
        /// </summary>
        [Fact]
        public async Task AFolderTheLibraryHasNotScannedIsLeftAlone()
        {
            using var server = new Server();
            server.Feed("two", "Two");
            var folder = Path.Combine(server.Root, "Two");
            Directory.CreateDirectory(folder);
            var nfo = Path.Combine(folder, "podcast.nfo");
            var theirs = "<podcast><feedurl>https://elsewhere.example.invalid/feed</feedurl></podcast>";
            await File.WriteAllTextAsync(nfo, theirs, TestContext.Current.CancellationToken);

            var started = server.Fetcher.StartImport(Opml(("Two", Host + "two")), null, true);
            var status = await server.Finished(started.Id);

            server.AssertDone(status);
            Assert.Equal("refused", status.Feeds[0].Outcome);
            Assert.Equal("A folder called Two is already in the podcasts library, and which show it holds is not known yet. Rename it, or add the show again after the next library scan.", status.Feeds[0].Reason);
            Assert.Equal(theirs, await File.ReadAllTextAsync(nfo, TestContext.Current.CancellationToken));
            Assert.DoesNotContain(server.Items, item => string.Equals(item.Path, folder, StringComparison.Ordinal));
            Assert.Empty(server.Configuration.Subscriptions);
        }

        /// <summary>
        /// Any other InvalidOperationException in the middle of an import is a fault, not a missing library: the
        /// import stops with the general sentence, and the log names the exception's type.
        /// </summary>
        [Fact]
        public async Task AnUnexpectedFailureIsNotCalledAMissingLibrary()
        {
            using var server = new Server();
            server.Feed("one", "One");
            server.ItemListFails = true;

            var started = server.Fetcher.StartImport(Opml(("One", Host + "one")), null, true);
            var status = await server.Finished(started.Id);

            Assert.Equal("failed", status.State);
            Assert.Equal(PodcastFetcher.ImportStopped, status.Error);
            Assert.Contains(server.LogLines, line => line.Contains("InvalidOperationException", StringComparison.Ordinal));
        }

        /// <summary>
        /// Some apps export a show's description where its name goes (a file of 66 did, 2026-10-29). The feed is read
        /// before anything is made, so the show is named by its own feed, and its row says that name.
        /// </summary>
        [Fact]
        public async Task AShowIsNamedByItsOwnFeedNotByTheFile()
        {
            using var server = new Server();
            server.Feed("myths", "Myths and Legends");
            var description = "<p>Jason Weiser tells stories from myths, legends, and folklore that have shaped cultures.</p>";

            var started = server.Fetcher.StartImport(OpmlOf((description, Host + "myths")), null, true);
            var status = await server.Finished(started.Id);

            server.AssertDone(status);
            var feed = Assert.Single(status.Feeds);
            Assert.Equal("added", feed.Outcome);
            Assert.Equal("Myths and Legends", feed.Title);
            Assert.Equal(Path.Combine(server.Root, "Myths and Legends"), Assert.Single(Directory.GetDirectories(server.Root)));
        }

        /// <summary>A show already here is listed by the name it has here, whatever the file calls it.</summary>
        [Fact]
        public async Task AShowAlreadyHereIsListedByItsNameHere()
        {
            using var server = new Server();
            server.Feed("zyxx", "Mission to Zyxx");
            server.Existing("Mission to Zyxx", Host + "zyxx", subscribed: true, backfill: string.Empty);

            var started = server.Fetcher.StartImport(OpmlOf(("A comedy podcast about a crew of space explorers, improvised.", Host + "zyxx")), null, true);
            var status = await server.Finished(started.Id);

            var feed = Assert.Single(status.Feeds);
            Assert.Equal("alreadyHere", feed.Outcome);
            Assert.Equal("Mission to Zyxx", feed.Title);
        }

        /// <summary>
        /// A name longer than a disk takes for a folder (the file's description of TED Talks Daily ran to 596 bytes)
        /// is cut, as an episode's file name is, and the show is added.
        /// </summary>
        [Fact]
        public async Task AShowWhoseNameIsTooLongForAFolderIsAddedUnderAShorterOne()
        {
            using var server = new Server();
            var title = string.Join(' ', Enumerable.Repeat("Want talks on the go. Every weekday this feed brings you our latest talks.", 8));
            server.Feed("long", title);

            var started = server.Fetcher.StartImport(OpmlOf((title, Host + "long")), null, true);
            var status = await server.Finished(started.Id);

            server.AssertDone(status);
            Assert.Equal("added", Assert.Single(status.Feeds).Outcome);
            var folder = Path.GetFileName(Assert.Single(Directory.GetDirectories(server.Root)));
            Assert.True(Encoding.UTF8.GetByteCount(folder) <= 200, folder);
            Assert.StartsWith(folder, title, StringComparison.Ordinal);
            Assert.Single(server.Configuration.Subscriptions);
        }

        /// <summary>
        /// A show whose folder cannot be made (here a file of its name is in the way) is that show's trouble: it is
        /// refused with a reason, under the name its feed gives it, the log names the error, and the rest of the file
        /// is still read.
        /// </summary>
        [Fact]
        public async Task AShowWhoseFolderCannotBeMadeIsRefusedAndTheRestAreAdded()
        {
            using var server = new Server();
            server.Feed("one", "One");
            server.Feed("two", "Two");
            server.Feed("three", "Three");
            await File.WriteAllTextAsync(Path.Combine(server.Root, "Two"), "in the way", TestContext.Current.CancellationToken);

            var started = server.Fetcher.StartImport(OpmlOf(("One", Host + "one"), ("<p>A show about the number after one.</p>", Host + "two"), ("Three", Host + "three")), null, true);
            var status = await server.Finished(started.Id);

            server.AssertDone(status);
            Assert.Equal(new[] { "added", "refused", "added" }, status.Feeds.Select(feed => feed.Outcome).ToArray());
            Assert.Equal(PodcastFetcher.FolderNotMade, status.Feeds[1].Reason);
            Assert.Equal("Two", status.Feeds[1].Title);
            Assert.Equal(3, status.Done);
            Assert.Contains(server.LogLines, line => line.Contains("IOException", StringComparison.Ordinal));
            Assert.Equal(2, server.Configuration.Subscriptions.Length);
        }

        /// <summary>
        /// A cut folder name must still be found as the show's folder: another feed of the same long name is refused
        /// rather than moved into the first show's folder and given its place.
        /// </summary>
        [Fact]
        public async Task AnotherFeedOfALongNameCannotMoveIntoTheFirstShowsCutFolder()
        {
            using var server = new Server();
            var title = string.Join(' ', Enumerable.Repeat("Stories of the human heart, told by the people who lived them.", 6));
            server.Feed("first", title);
            server.Feed("second", title);

            var first = server.Fetcher.StartImport(OpmlOf((title, Host + "first")), null, true);
            server.AssertDone(await server.Finished(first.Id));
            var second = server.Fetcher.StartImport(OpmlOf((title, Host + "second")), null, true);
            var status = await server.Finished(second.Id);

            server.AssertDone(status);
            var feed = Assert.Single(status.Feeds);
            Assert.Equal("refused", feed.Outcome);
            Assert.EndsWith("is already here under another feed.", feed.Reason, StringComparison.Ordinal);
            var folder = Assert.Single(Directory.GetDirectories(server.Root));
            var nfo = await File.ReadAllTextAsync(Path.Combine(folder, "podcast.nfo"), TestContext.Current.CancellationToken);
            Assert.Contains(Host + "first", nfo, StringComparison.Ordinal);
            Assert.DoesNotContain(Host + "second", nfo, StringComparison.Ordinal);
            Assert.Single(server.Configuration.Subscriptions);
        }

        /// <summary>
        /// The one place an order for an added show is made: a single add and an import alike start it now, with
        /// nothing before now counting as new, and say who added it.
        /// </summary>
        [Fact]
        public async Task ASingleAddAndAnImportBothFollowFromWhenTheShowWasAddedAndSayWho()
        {
            using var server = new Server();
            server.Feed("one", "One");
            server.Feed("two", "Two");
            var listener = Guid.NewGuid();
            var other = Guid.NewGuid();

            await server.Fetcher.SubscribeAsync(Host + "one", null, null, true, true, listener, false, TestContext.Current.CancellationToken);
            var started = server.Fetcher.StartImport(Opml(("Two", Host + "two")), null, true, true, other, false);
            server.AssertDone(await server.Finished(started.Id));

            var one = server.Order(Host + "one");
            var two = server.Order(Host + "two");
            Assert.NotNull(one.FollowFrom);
            Assert.Equal(one.SubscribedAt, one.FollowFrom);
            Assert.Equal(listener, one.AddedBy);
            Assert.Equal("latest:1", one.Backfill);
            Assert.NotNull(two.FollowFrom);
            Assert.Equal(two.SubscribedAt, two.FollowFrom);
            Assert.Equal(other, two.AddedBy);
        }

        /// <summary>A keyholder adding again a show whose order predates the floor follows it again, still without one, so it still catches up.</summary>
        [Fact]
        public async Task AKeyholdersReAddLeavesAnOldOrderWithoutAFloor()
        {
            using var server = new Server();
            server.Feed("old", "Old");
            server.Existing("Old", Host + "old", subscribed: false, backfill: string.Empty);

            await server.Fetcher.SubscribeAsync(Host + "old", null, null, false, true, Guid.NewGuid(), true, TestContext.Current.CancellationToken);

            var order = server.Order(Host + "old");
            Assert.True(order.Subscribed);
            Assert.Null(order.FollowFrom);
            Assert.Null(order.AddedBy);
        }

        /// <summary>A keyholder adding again a show somebody added keeps its floor and its adder as they were.</summary>
        [Fact]
        public async Task AKeyholdersReAddLeavesAFloorAndItsAdderAsTheyWere()
        {
            using var server = new Server();
            server.Feed("new", "New");
            var listener = Guid.NewGuid();
            await server.Fetcher.SubscribeAsync(Host + "new", null, null, true, true, listener, false, TestContext.Current.CancellationToken);
            var floor = server.Order(Host + "new").FollowFrom;

            await server.Fetcher.SubscribeAsync(Host + "new", null, null, false, true, Guid.NewGuid(), true, TestContext.Current.CancellationToken);

            Assert.Equal(floor, server.Order(Host + "new").FollowFrom);
            Assert.Equal(listener, server.Order(Host + "new").AddedBy);
        }

        /// <summary>An order the library makes for a podcast it identified, here by following it again, has no floor and no adder.</summary>
        [Fact]
        public async Task AnOrderNobodyPlacedHasNoFloorAndNoAdder()
        {
            using var server = new Server();
            var podcast = new Podcast { Id = Guid.NewGuid(), Name = "Found", Path = Path.Combine(server.Root, "Found") };
            podcast.SetProviderId(Podcast.FeedProviderId, Host + "found");
            server.Items.Add(podcast);

            await server.Fetcher.SetSubscriptionAsync(podcast, true, null, null, null, null, null, null, TestContext.Current.CancellationToken);

            var order = server.Order(Host + "found");
            Assert.True(order.Subscribed);
            Assert.NotNull(order.SubscribedAt);
            Assert.Null(order.FollowFrom);
            Assert.Null(order.AddedBy);
        }

        /// <summary>
        /// A listener adding a show already here, however its address is spelled, is told it is here, and nothing about
        /// its order changes: following it is for a keyholder or the person who added it.
        /// </summary>
        [Fact]
        public async Task AListenerAddingAShowAlreadyHereChangesNothingAboutIt()
        {
            using var server = new Server();
            server.Feed("zyxx", "Mission to Zyxx");
            var podcast = server.Existing("Mission to Zyxx", Host + "zyxx", subscribed: false, backfill: string.Empty);
            var adder = Guid.NewGuid();
            server.Order(Host + "zyxx").AddedBy = adder;

            foreach (var spelling in new[] { Host + "zyxx", "HTTPS://Feeds.Example.invalid/zyxx" })
            {
                var status = await server.Fetcher.SubscribeAsync(spelling, null, null, true, true, Guid.NewGuid(), false, TestContext.Current.CancellationToken);

                Assert.False(status.Created);
                Assert.Equal(podcast.Id, status.ItemId);
                var order = server.Order(Host + "zyxx");
                Assert.False(order.Subscribed);
                Assert.Equal(string.Empty, order.Backfill);
                Assert.Equal(adder, order.AddedBy);
                Assert.Null(order.FollowFrom);
            }
        }

        /// <summary>
        /// A listener's show never moves into a folder of its name already here: not one the library has not scanned,
        /// and not another feed's show, which keeps its feed.
        /// </summary>
        [Fact]
        public async Task AListenersShowNeverMovesIntoAFolderAlreadyHere()
        {
            using var server = new Server();
            server.Feed("two", "Two");
            server.Feed("other", "Mission to Zyxx");
            var folder = Path.Combine(server.Root, "Two");
            Directory.CreateDirectory(folder);
            var nfo = Path.Combine(folder, "podcast.nfo");
            await File.WriteAllTextAsync(nfo, "theirs", TestContext.Current.CancellationToken);
            var zyxx = server.Existing("Mission to Zyxx", Host + "zyxx", subscribed: true, backfill: string.Empty);

            var unscanned = await Assert.ThrowsAsync<ArgumentException>(() => server.Fetcher.SubscribeAsync(Host + "two", null, null, true, true, Guid.NewGuid(), false, TestContext.Current.CancellationToken));
            var otherFeed = await Assert.ThrowsAsync<ArgumentException>(() => server.Fetcher.SubscribeAsync(Host + "other", null, null, true, true, Guid.NewGuid(), false, TestContext.Current.CancellationToken));

            Assert.StartsWith("A folder called Two is already in the podcasts library", unscanned.Message, StringComparison.Ordinal);
            Assert.Equal("theirs", await File.ReadAllTextAsync(nfo, TestContext.Current.CancellationToken));
            Assert.StartsWith("A show called Mission to Zyxx is already here under another feed.", otherFeed.Message, StringComparison.Ordinal);
            Assert.Equal(Host + "zyxx", zyxx.FeedUrl);
            Assert.Single(server.Configuration.Subscriptions);
        }

        [Fact]
        public async Task TheStandingSaysWhoMayDoWhat()
        {
            using var server = new Server();
            server.Feed("mine", "Mine");
            var adder = Guid.NewGuid();
            var status = await server.Fetcher.SubscribeAsync(Host + "mine", null, null, true, true, adder, false, TestContext.Current.CancellationToken);
            var podcast = server.Items.OfType<Podcast>().Single(item => item.Id.Equals(status.ItemId));

            var theirs = server.Fetcher.Standing(podcast, adder, false);
            var someoneElse = server.Fetcher.Standing(podcast, Guid.NewGuid(), false);
            var keyholder = server.Fetcher.Standing(podcast, Guid.NewGuid(), true);

            Assert.True(theirs.Following);
            Assert.True(theirs.AddedByMe && theirs.CanChangeFollowing && theirs.CanRemove);
            Assert.False(someoneElse.AddedByMe || someoneElse.CanChangeFollowing || someoneElse.CanRemove);
            Assert.False(keyholder.AddedByMe);
            Assert.True(keyholder.CanChangeFollowing && keyholder.CanRemove);
        }

        [Fact]
        public async Task ThePersonWhoAddedAShowRemovesItAndNobodyElseDoes()
        {
            using var server = new Server();
            var adder = Guid.NewGuid();
            var podcast = server.Existing("Mine", Host + "mine", subscribed: true, backfill: string.Empty);
            server.Order(Host + "mine").AddedBy = adder;

            Assert.Equal(PodcastRemovalOutcome.NotYours, await server.Fetcher.RemoveAsync(podcast, Guid.NewGuid(), false, () => false, TestContext.Current.CancellationToken));
            Assert.Empty(server.Deleted);
            Assert.Single(server.Configuration.Subscriptions);
            Assert.Empty(server.Push.Forgotten);

            Assert.Equal(PodcastRemovalOutcome.Removed, await server.Fetcher.RemoveAsync(podcast, adder, false, () => false, TestContext.Current.CancellationToken));
            Assert.Equal(new[] { "Mine" }, server.Deleted);
            Assert.Empty(server.Configuration.Subscriptions);

            // Nobody is told about it again, and adding it back starts with nobody told.
            Assert.Equal(new[] { podcast.Id }, server.Push.Forgotten);
        }

        /// <summary>
        /// A keyholder hands a show to somebody else: from that moment the new person may stop following it and remove
        /// it, and the person it counted as added by before may not. The order says so, and the keyholder's status too.
        /// </summary>
        [Fact]
        public async Task AShowHandedOverIsTheNewPersonsAtOnce()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            var before = Guid.NewGuid();
            var after = Guid.NewGuid();
            var podcast = server.Existing("Handed Over", Host + "handed-over", subscribed: true, backfill: string.Empty);
            server.Order(Host + "handed-over").AddedBy = before;
            var saves = server.Saves;

            Assert.Equal(PodcastHandOverOutcome.Changed, await server.Fetcher.SetAddedByAsync(podcast, after, token));

            // Written to the orders, not only changed in memory: a restart keeps it.
            Assert.Equal(saves + 1, server.Saves);

            var theirsNow = server.Fetcher.Standing(podcast, after, false);
            var theirsBefore = server.Fetcher.Standing(podcast, before, false);
            Assert.True(theirsNow.AddedByMe && theirsNow.CanChangeFollowing && theirsNow.CanRemove);
            Assert.False(theirsBefore.AddedByMe || theirsBefore.CanChangeFollowing || theirsBefore.CanRemove);
            Assert.Equal(after, server.Order(Host + "handed-over").AddedBy);
            var status = await server.Fetcher.StatusAsync(podcast, token);
            Assert.Equal(after, status.AddedBy);
            Assert.True(status.CanChangeAddedBy);

            // Nothing else about the order moved.
            var order = server.Order(Host + "handed-over");
            Assert.True(order.Subscribed);
            Assert.Equal(podcast.Id, order.ItemId);
            Assert.Single(server.Configuration.Subscriptions);
        }

        /// <summary>
        /// After a hand-over the person a show counted as added by before cannot remove it, and the new one can.
        /// </summary>
        [Fact]
        public async Task AfterAHandOverOnlyTheNewPersonRemovesTheShow()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            var before = Guid.NewGuid();
            var after = Guid.NewGuid();
            var podcast = server.Existing("Theirs Now", Host + "theirs-now", subscribed: true, backfill: string.Empty);
            server.Order(Host + "theirs-now").AddedBy = before;

            Assert.Equal(PodcastHandOverOutcome.Changed, await server.Fetcher.SetAddedByAsync(podcast, after, token));

            Assert.Equal(PodcastRemovalOutcome.NotYours, await server.Fetcher.RemoveAsync(podcast, before, false, () => false, token));
            Assert.Empty(server.Deleted);
            Assert.Single(server.Configuration.Subscriptions);

            Assert.Equal(PodcastRemovalOutcome.Removed, await server.Fetcher.RemoveAsync(podcast, after, false, () => false, token));
            Assert.Equal(new[] { "Theirs Now" }, server.Deleted);
        }

        /// <summary>
        /// A show handed to nobody is a keyholder's alone again: the person who added it may no longer remove it.
        /// </summary>
        [Fact]
        public async Task AShowHandedToNobodyIsLeftToKeyholders()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            var before = Guid.NewGuid();
            var podcast = server.Existing("Nobody's", Host + "nobodys", subscribed: true, backfill: string.Empty);
            server.Order(Host + "nobodys").AddedBy = before;

            Assert.Equal(PodcastHandOverOutcome.Changed, await server.Fetcher.SetAddedByAsync(podcast, null, token));

            Assert.Null(server.Order(Host + "nobodys").AddedBy);
            Assert.False(server.Fetcher.Standing(podcast, before, false).CanRemove);
            Assert.True(server.Fetcher.Standing(podcast, Guid.NewGuid(), true).CanRemove);
        }

        /// <summary>
        /// A show removed while a hand-over was on its way is gone, even to a caller still holding the show as it was before
        /// the removal, and the hand-over does not bring its order back.
        /// </summary>
        [Fact]
        public async Task AShowRemovedBeforeItsHandOverIsGoneAndGetsNoOrderBack()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            var adder = Guid.NewGuid();
            var podcast = server.Existing("Removed First", Host + "removed-first", subscribed: true, backfill: string.Empty);
            server.Order(Host + "removed-first").AddedBy = adder;

            Assert.Equal(PodcastRemovalOutcome.Removed, await server.Fetcher.RemoveAsync(podcast, adder, false, () => false, token));

            Assert.Equal(PodcastHandOverOutcome.Gone, await server.Fetcher.SetAddedByAsync(podcast, Guid.NewGuid(), token));
            Assert.Empty(server.Configuration.Subscriptions);
        }

        /// <summary>
        /// A show in the library with no order is not given one by a hand-over: an order is placed by adding a show.
        /// </summary>
        [Fact]
        public async Task AShowWithNoOrderIsNotGivenOne()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            var podcast = new Podcast { Id = Guid.NewGuid(), Name = "No Order", Path = Path.Combine(server.Root, "No Order") };
            Directory.CreateDirectory(podcast.Path);
            server.Items.Add(podcast);

            Assert.Equal(PodcastHandOverOutcome.NoOrder, await server.Fetcher.SetAddedByAsync(podcast, Guid.NewGuid(), token));
            Assert.Empty(server.Configuration.Subscriptions);
        }

        /// <summary>
        /// A hand-over waits its turn behind the show's fetch, but only so long, as a removal does: past that it changes
        /// nothing and says the show is downloading. Once the fetch has finished it goes through.
        /// </summary>
        [Fact]
        public async Task AHandOverWaitsOnlySoLongForTheShowsFetch()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            server.Fetcher.RemovalWaitsFor = TimeSpan.FromMilliseconds(200);
            var before = Guid.NewGuid();
            var after = Guid.NewGuid();
            var podcast = server.Existing("Busy Handing Over", Host + "busy-handing-over", subscribed: true, backfill: string.Empty);
            server.Order(Host + "busy-handing-over").AddedBy = before;
            using var feedAnswers = new ManualResetEventSlim(false);
            var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.Answer("busy-handing-over", () =>
            {
                reading.TrySetResult();
                _ = feedAnswers.Wait(TimeSpan.FromSeconds(30));
                return Server.Rss("Busy Handing Over");
            });

            var pass = Task.Run(() => server.Fetcher.FetchAsync(podcast, token), token);
            await reading.Task.WaitAsync(token);

            Assert.Equal(PodcastHandOverOutcome.StillFetching, await server.Fetcher.SetAddedByAsync(podcast, after, token));
            Assert.Equal(before, server.Order(Host + "busy-handing-over").AddedBy);

            feedAnswers.Set();
            await pass;
            Assert.Equal(PodcastHandOverOutcome.Changed, await server.Fetcher.SetAddedByAsync(podcast, after, token));
            Assert.Equal(after, server.Order(Host + "busy-handing-over").AddedBy);
        }

        /// <summary>
        /// A look at a show's feed keeps how often it puts out episodes on its order, for anyone who can see the show; a
        /// look that finds the same numbers writes nothing, and one that finds them out of date puts them right.
        /// </summary>
        [Fact]
        public async Task ALookKeepsHowOftenAShowPostsAndWritesItOnlyWhenItChanges()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();

            // Not followed, so a look downloads nothing and records nothing else on the order.
            var podcast = server.Existing("Weekly", Host + "cadence-weekly", subscribed: false, backfill: string.Empty);
            Serve(server, "cadence-weekly", _weekly);

            await server.Fetcher.FetchAsync(podcast, token);
            var cadence = server.Order(Host + "cadence-weekly").Cadence;
            Assert.NotNull(cadence);
            Assert.Equal(7, cadence.DaysBetween);
            Assert.Equal(new DateTime(2025, 9, 22, 0, 0, 0, DateTimeKind.Utc), cadence.LatestAt);

            // The clock is October 2026, and the episodes came out in September 2025.
            Assert.Equal(0, cadence.InLastYear);
            Assert.Equal(7, server.Fetcher.Standing(podcast, Guid.NewGuid(), false).Cadence?.DaysBetween);
            Assert.Equal(7, (await server.Fetcher.StatusAsync(podcast, token)).Cadence?.DaysBetween);

            var saves = server.Saves;
            await server.Fetcher.FetchAsync(podcast, token);
            Assert.Equal(saves, server.Saves);

            server.Order(Host + "cadence-weekly").Cadence = new PodcastCadence { LatestAt = new DateTime(2025, 9, 15, 0, 0, 0, DateTimeKind.Utc), DaysBetween = 7, InLastYear = 0 };
            await server.Fetcher.FetchAsync(podcast, token);
            Assert.Equal(saves + 1, server.Saves);
            Assert.Equal(new DateTime(2025, 9, 22, 0, 0, 0, DateTimeKind.Utc), server.Order(Host + "cadence-weekly").Cadence?.LatestAt);
        }

        /// <summary>
        /// A look that could not read every feed of a show leaves the numbers as the last full look found them: from its
        /// public feed alone, a show whose donor feed has the rest would look quieter than it is. A look that reads both
        /// counts both.
        /// </summary>
        [Fact]
        public async Task ALookThatCannotReadEveryFeedKeepsTheNumbersItHad()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            var halfRead = server.Existing("Half Read", Host + "cadence-half", subscribed: false, backfill: string.Empty);
            var earlier = new PodcastCadence { LatestAt = new DateTime(2025, 9, 29, 0, 0, 0, DateTimeKind.Utc), DaysBetween = 3.5, InLastYear = 9 };
            var order = server.Order(Host + "cadence-half");
            order.Feeds = new[] { new PodcastFeedSource { Url = Host + "cadence-half" }, new PodcastFeedSource { Url = Host + "cadence-half-donor" } };
            order.Cadence = earlier;
            Serve(server, "cadence-half", _weekly);

            // The donor feed answers nothing at all.
            await server.Fetcher.FetchAsync(halfRead, token);
            Assert.True(PodcastCadences.Same(earlier, server.Order(Host + "cadence-half").Cadence));

            var bothRead = server.Existing("Both Read", Host + "cadence-both", subscribed: false, backfill: string.Empty);
            server.Order(Host + "cadence-both").Feeds = new[] { new PodcastFeedSource { Url = Host + "cadence-both" }, new PodcastFeedSource { Url = Host + "cadence-both-donor" } };
            Serve(server, "cadence-both", _weekly);
            Serve(server, "cadence-both-donor", ("d1", "A Donor Extra", 25, "bonus", null));

            await server.Fetcher.FetchAsync(bothRead, token);
            var counted = server.Order(Host + "cadence-both").Cadence;
            Assert.Equal(new DateTime(2025, 9, 25, 0, 0, 0, DateTimeKind.Utc), counted?.LatestAt);
        }

        /// <summary>A preview says how often the show puts out episodes, from the feed it read.</summary>
        [Fact]
        public async Task APreviewSaysHowOftenTheShowPosts()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            Serve(server, "cadence-preview", _weekly);

            var preview = await server.Fetcher.PreviewFeedAsync(Host + "cadence-preview", true, token);

            Assert.NotNull(preview);
            Assert.Equal(7, preview.Cadence?.DaysBetween);
            Assert.Equal(new DateTime(2025, 9, 22, 0, 0, 0, DateTimeKind.Utc), preview.Cadence?.LatestAt);
        }

        /// <summary>
        /// Two listeners adding different feeds of one title at the same moment: the second waits its turn while the
        /// first places its show, then finds the folder taken and is refused, and the first show keeps its feed.
        /// </summary>
        [Fact]
        public async Task TwoAddsOfOneTitleAtOnceCannotBothHaveTheFolder()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            server.Feed("same-title-a", "Same Title");
            server.Feed("same-title-b", "Same Title");
            var first = Guid.NewGuid();
            var held = new HeldPlacing(server.Fetcher);

            var adding = Task.Run(() => server.Fetcher.SubscribeAsync(Host + "same-title-a", null, null, true, true, first, false, token), token);
            await held.FirstIsPlacing.WaitAsync(token);
            var alsoAdding = Task.Run(() => server.Fetcher.SubscribeAsync(Host + "same-title-b", null, null, true, true, Guid.NewGuid(), false, token), token);
            var secondTurn = await held.SecondTurn.WaitAsync(token);

            Assert.False(secondTurn.IsCompleted);
            held.Release();
            await adding;
            var ex = await Assert.ThrowsAsync<ArgumentException>(() => alsoAdding);

            Assert.StartsWith("A show called Same Title is already here under another feed.", ex.Message, StringComparison.Ordinal);
            var order = Assert.Single(server.Configuration.Subscriptions);
            Assert.Equal(Host + "same-title-a", order.FeedUrl);
            Assert.Equal(first, order.AddedBy);
            Assert.Equal(Host + "same-title-a", Assert.Single(server.Items.OfType<Podcast>()).FeedUrl);
        }

        /// <summary>
        /// Two listeners adding one feed at the same moment: the second waits its turn, finds the show the first placed,
        /// and is told it is here; there is one show and one order, the first listener's.
        /// </summary>
        [Fact]
        public async Task TwoAddsOfOneFeedAtOnceGiveOneShow()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            server.Feed("one-feed-twice", "One Feed Twice");
            var first = Guid.NewGuid();
            var held = new HeldPlacing(server.Fetcher);

            var adding = Task.Run(() => server.Fetcher.SubscribeAsync(Host + "one-feed-twice", null, null, true, true, first, false, token), token);
            await held.FirstIsPlacing.WaitAsync(token);
            var alsoAdding = Task.Run(() => server.Fetcher.SubscribeAsync(Host + "one-feed-twice", null, null, true, true, Guid.NewGuid(), false, token), token);
            var secondTurn = await held.SecondTurn.WaitAsync(token);

            Assert.False(secondTurn.IsCompleted);
            held.Release();
            var placed = await adding;
            var told = await alsoAdding;

            Assert.True(placed.Created);
            Assert.False(told.Created);
            Assert.Equal(placed.ItemId, told.ItemId);
            var order = Assert.Single(server.Configuration.Subscriptions);
            Assert.Equal(first, order.AddedBy);
        }

        /// <summary>
        /// An import never moves into a folder of its name, even one a keyholder's add makes after the import looked:
        /// the import's turn comes after the folder is made, and its feed is refused.
        /// </summary>
        [Fact]
        public async Task AnImportCannotTakeOverAFolderAKeyholderIsPlacing()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            server.Feed("placing-a", "Placed Title");
            server.Feed("importing-b", "Placed Title");
            var held = new HeldPlacing(server.Fetcher);

            var adding = Task.Run(() => server.Fetcher.SubscribeAsync(Host + "placing-a", null, null, false, true, Guid.NewGuid(), true, token), token);
            await held.FirstIsPlacing.WaitAsync(token);
            var started = server.Fetcher.StartImport(Opml(("Placed Title", Host + "importing-b")), null, true);
            var importTurn = await held.SecondTurn.WaitAsync(token);

            Assert.False(importTurn.IsCompleted);
            held.Release();
            await adding;
            var status = await server.Finished(started.Id);

            server.AssertDone(status);
            Assert.Equal("refused", Assert.Single(status.Feeds).Outcome);
            var order = Assert.Single(server.Configuration.Subscriptions);
            Assert.Equal(Host + "placing-a", order.FeedUrl);
            Assert.Equal(Host + "placing-a", Assert.Single(server.Items.OfType<Podcast>()).FeedUrl);
        }

        /// <summary>
        /// An import that finds its feed placed by another add while it waited its turn leaves the show as it is, as it
        /// leaves any show already here: it is not followed again, its choice of episodes is not applied, and the
        /// import says it was here rather than that it added it.
        /// </summary>
        [Fact]
        public async Task AnImportThatFindsItsFeedPlacedMeanwhileLeavesItAlone()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            server.Feed("placed-meanwhile", "Placed Meanwhile");
            var listener = Guid.NewGuid();
            var held = new HeldPlacing(server.Fetcher);

            var adding = Task.Run(() => server.Fetcher.SubscribeAsync(Host + "placed-meanwhile", null, null, true, true, listener, false, token), token);
            await held.FirstIsPlacing.WaitAsync(token);
            var started = server.Fetcher.StartImport(Opml(("Placed Meanwhile", Host + "placed-meanwhile")), "all", true);
            var importTurn = await held.SecondTurn.WaitAsync(token);

            Assert.False(importTurn.IsCompleted);
            held.Release();
            var placed = await adding;
            var status = await server.Finished(started.Id);

            server.AssertDone(status);
            Assert.True(placed.Created);
            var feed = Assert.Single(status.Feeds);
            Assert.Equal("alreadyHere", feed.Outcome);
            Assert.Equal(placed.ItemId, feed.PodcastId);
            Assert.Equal(PodcastFetcher.HereAndFollowed, feed.Reason);
            Assert.Equal(0, status.Added);
            var order = Assert.Single(server.Configuration.Subscriptions);
            Assert.Equal(listener, order.AddedBy);
            Assert.NotEqual("all", order.Backfill);
        }

        /// <summary>A listener's add of a feed that cannot be read makes nothing, even with a title; a keyholder's order with a title stands, as it always has.</summary>
        [Fact]
        public async Task AListenersAddOfAFeedThatCannotBeReadMakesNothing()
        {
            using var server = new Server();

            var ex = await Assert.ThrowsAsync<ArgumentException>(() => server.Fetcher.SubscribeAsync(Host + "silent-add", "Silent", null, true, true, Guid.NewGuid(), false, TestContext.Current.CancellationToken));

            Assert.StartsWith(PodcastFetcher.FeedUnreadable, ex.Message, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(server.Root, "Silent")));
            Assert.Empty(server.Configuration.Subscriptions);

            await server.Fetcher.SubscribeAsync(Host + "silent-add", "Silent", null, false, true, Guid.NewGuid(), true, TestContext.Current.CancellationToken);
            Assert.True(Directory.Exists(Path.Combine(server.Root, "Silent")));
            Assert.Single(server.Configuration.Subscriptions);
        }

        /// <summary>A keyholder removes any show: one somebody else added, and one from before shows had adders, which nobody else may.</summary>
        [Fact]
        public async Task AKeyholderRemovesAnyShow()
        {
            using var server = new Server();
            var theirs = server.Existing("Theirs", Host + "theirs", subscribed: true, backfill: string.Empty);
            server.Order(Host + "theirs").AddedBy = Guid.NewGuid();
            var old = server.Existing("Old", Host + "old", subscribed: true, backfill: string.Empty);

            Assert.Equal(PodcastRemovalOutcome.NotYours, await server.Fetcher.RemoveAsync(old, Guid.NewGuid(), false, () => false, TestContext.Current.CancellationToken));
            Assert.Equal(PodcastRemovalOutcome.Removed, await server.Fetcher.RemoveAsync(theirs, Guid.NewGuid(), true, () => false, TestContext.Current.CancellationToken));
            Assert.Equal(PodcastRemovalOutcome.Removed, await server.Fetcher.RemoveAsync(old, Guid.NewGuid(), true, () => false, TestContext.Current.CancellationToken));
            Assert.Equal(new[] { "Theirs", "Old" }, server.Deleted);
            Assert.Empty(server.Configuration.Subscriptions);
        }

        /// <summary>
        /// A pass that waited while its show was removed reads nothing and puts no order back. The show added again in
        /// its folder has the same id, as the library gives a folder the same id every time, and is fetched as any other.
        /// </summary>
        [Fact]
        public async Task AShowRemovedAndAddedAgainIsFetchedAgain()
        {
            using var server = new Server();
            var adder = Guid.NewGuid();
            var podcast = server.Existing("Comeback", Host + "comeback-before", subscribed: true, backfill: string.Empty);
            server.Order(Host + "comeback-before").AddedBy = adder;
            Assert.Equal(PodcastRemovalOutcome.Removed, await server.Fetcher.RemoveAsync(podcast, adder, false, () => false, TestContext.Current.CancellationToken));

            var before = server.Requests;
            await server.Fetcher.FetchAsync(podcast, TestContext.Current.CancellationToken);
            Assert.Equal(before, server.Requests);
            Assert.Empty(server.Configuration.Subscriptions);

            var again = server.Existing("Comeback", Host + "comeback-after", subscribed: true, backfill: string.Empty, id: podcast.Id);
            await server.Fetcher.FetchAsync(again, TestContext.Current.CancellationToken);
            Assert.True(server.Requests > before);
            Assert.Equal("The feed could not be read.", server.Order(Host + "comeback-after").LastError);
        }

        /// <summary>
        /// Somebody who starts playing a show while its removal waits for the show's fetch keeps it: whether anyone is
        /// playing is asked again once the fetch has finished, just before anything is removed.
        /// </summary>
        [Fact]
        public async Task AShowSomeoneStartsPlayingWhileItsFetchFinishesIsNotRemoved()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            var adder = Guid.NewGuid();
            var podcast = server.Existing("Busy", Host + "busy-playing", subscribed: true, backfill: string.Empty);
            server.Order(Host + "busy-playing").AddedBy = adder;
            using var feedAnswers = new ManualResetEventSlim(false);
            using var playing = new ManualResetEventSlim(false);
            var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.Answer("busy-playing", () =>
            {
                reading.TrySetResult();
                _ = feedAnswers.Wait(TimeSpan.FromSeconds(30));
                return Server.Rss("Busy");
            });

            // The pass holds the show's gate while its feed read waits.
            var pass = Task.Run(() => server.Fetcher.FetchAsync(podcast, token), token);
            await reading.Task.WaitAsync(token);
            var removing = server.Fetcher.RemoveAsync(podcast, adder, false, () => playing.IsSet, token);
            Assert.False(removing.IsCompleted);

            playing.Set();
            feedAnswers.Set();

            Assert.Equal(PodcastRemovalOutcome.SomeoneIsPlaying, await removing);
            await pass;
            Assert.Empty(server.Deleted);
            Assert.Single(server.Configuration.Subscriptions);
        }

        /// <summary>
        /// A removal waits only so long for the show's fetch, since the person asking is waiting for an answer: past
        /// that it removes nothing and says the show is downloading. Once the fetch has finished, the removal goes ahead.
        /// </summary>
        [Fact]
        public async Task ARemovalWaitsOnlySoLongForTheShowsFetch()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            server.Fetcher.RemovalWaitsFor = TimeSpan.FromMilliseconds(200);
            var adder = Guid.NewGuid();
            var podcast = server.Existing("Downloading", Host + "busy-downloading", subscribed: true, backfill: string.Empty);
            server.Order(Host + "busy-downloading").AddedBy = adder;
            using var feedAnswers = new ManualResetEventSlim(false);
            var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.Answer("busy-downloading", () =>
            {
                reading.TrySetResult();
                _ = feedAnswers.Wait(TimeSpan.FromSeconds(30));
                return Server.Rss("Downloading");
            });

            var pass = Task.Run(() => server.Fetcher.FetchAsync(podcast, token), token);
            await reading.Task.WaitAsync(token);

            Assert.Equal(PodcastRemovalOutcome.StillFetching, await server.Fetcher.RemoveAsync(podcast, adder, false, () => false, token));
            Assert.Empty(server.Deleted);
            Assert.Single(server.Configuration.Subscriptions);

            feedAnswers.Set();
            await pass;
            Assert.Equal(PodcastRemovalOutcome.Removed, await server.Fetcher.RemoveAsync(podcast, adder, false, () => false, token));
            Assert.Equal(new[] { "Downloading" }, server.Deleted);
        }

        /// <summary>A show whose folder holds only episodes the server fetched for it is removed: every real removal is this one.</summary>
        [Fact]
        public async Task AShowHoldingOnlyWhatTheServerFetchedIsRemoved()
        {
            using var server = new Server();
            var adder = Guid.NewGuid();
            var podcast = server.Existing("Fetched", Host + "fetched", subscribed: true, backfill: string.Empty);
            var order = server.Order(Host + "fetched");
            order.AddedBy = adder;
            order.Fetched = new[] { "g1" };
            var file = Path.Combine(podcast.Path, "Episode 1.mp3");
            await File.WriteAllBytesAsync(file, new byte[64], TestContext.Current.CancellationToken);
            var episode = new PodcastEpisode { Id = Guid.NewGuid(), Name = "Episode 1", Path = file, ParentId = podcast.Id };
            episode.SetProviderId(PodcastEpisodeFeedProvider.EpisodeProviderKey, "g1");
            server.Items.Add(episode);

            Assert.Equal(PodcastRemovalOutcome.Removed, await server.Fetcher.RemoveAsync(podcast, adder, false, () => false, TestContext.Current.CancellationToken));
            Assert.Equal(new[] { "Fetched" }, server.Deleted);
            Assert.Empty(server.Configuration.Subscriptions);
        }

        /// <summary>
        /// A keyholder adding a show whose folder and order are here under an address it has moved from follows that
        /// order again: it moves to the new address and keeps its beginning, with no floor and no adder given to it.
        /// </summary>
        [Fact]
        public async Task AKeyholdersAddOfAShowWhoseAddressMovedKeepsItsOrdersBeginning()
        {
            using var server = new Server();
            server.Feed("moved-to", "Moved");
            var podcast = server.Existing("Moved", Host + "moved-from", subscribed: false, backfill: string.Empty);
            var began = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            server.Order(Host + "moved-from").SubscribedAt = began;

            await server.Fetcher.SubscribeAsync(Host + "moved-to", null, null, false, true, Guid.NewGuid(), true, TestContext.Current.CancellationToken);

            var order = Assert.Single(server.Configuration.Subscriptions);
            Assert.Equal(podcast.Id, order.ItemId);
            Assert.Equal(Host + "moved-to", order.FeedUrl);
            Assert.True(order.Subscribed);
            Assert.Equal(began, order.SubscribedAt);
            Assert.Null(order.FollowFrom);
            Assert.Null(order.AddedBy);
        }

        /// <summary>A show whose folder holds audio the server did not fetch for it (filed by hand) is not removed, even by a keyholder.</summary>
        [Fact]
        public async Task AShowHoldingFilesTheServerDidNotFetchStays()
        {
            using var server = new Server();
            var adder = Guid.NewGuid();
            var podcast = server.Existing("Mine", Host + "mine", subscribed: true, backfill: string.Empty);
            server.Order(Host + "mine").AddedBy = adder;
            await File.WriteAllBytesAsync(Path.Combine(podcast.Path, "Filed by hand.mp3"), new byte[64], TestContext.Current.CancellationToken);

            Assert.Equal(PodcastRemovalOutcome.HoldsOtherFiles, await server.Fetcher.RemoveAsync(podcast, adder, false, () => false, TestContext.Current.CancellationToken));
            Assert.Equal(PodcastRemovalOutcome.HoldsOtherFiles, await server.Fetcher.RemoveAsync(podcast, Guid.NewGuid(), true, () => false, TestContext.Current.CancellationToken));
            Assert.Empty(server.Deleted);
            Assert.True(File.Exists(Path.Combine(podcast.Path, "Filed by hand.mp3")));
        }

        /// <summary>A show whose folder is not inside the podcasts library's is never removed.</summary>
        [Fact]
        public async Task AShowOutsideTheLibraryStays()
        {
            using var server = new Server();
            var outside = Path.Combine(Path.GetTempPath(), "podcast-elsewhere-" + Guid.NewGuid().ToString("N"));
            var podcast = server.Existing(outside, Host + "elsewhere", subscribed: true, backfill: string.Empty);
            try
            {
                Assert.Equal(PodcastRemovalOutcome.OutsideTheLibrary, await server.Fetcher.RemoveAsync(podcast, Guid.NewGuid(), true, () => false, TestContext.Current.CancellationToken));
                Assert.Empty(server.Deleted);
            }
            finally
            {
                Directory.Delete(outside, true);
            }
        }

        /// <summary>A listener's import lists the addresses in their file, so only they or a keyholder may read it, and its shows are theirs.</summary>
        [Fact]
        public async Task AListenersImportIsTheirsToReadAndItsShowsAreTheirs()
        {
            using var server = new Server();
            server.Feed("one", "One");
            var listener = Guid.NewGuid();

            var started = server.Fetcher.StartImport(Opml(("One", Host + "one")), null, true, true, listener, false);
            server.AssertDone(await server.Finished(started.Id));

            Assert.NotNull(server.Fetcher.ImportStatus(started.Id, listener, false));
            Assert.Null(server.Fetcher.ImportStatus(started.Id, Guid.NewGuid(), false));
            Assert.Null(server.Fetcher.ImportStatus(started.Id, null, false));
            Assert.NotNull(server.Fetcher.ImportStatus(started.Id, Guid.NewGuid(), true));
            Assert.Equal(listener, server.Order(Host + "one").AddedBy);
            Assert.Equal("latest:1", server.Order(Host + "one").Backfill);
        }

        /// <summary>
        /// A search marks the shows already here however their address is spelled, and asks Apple's directory once
        /// in ten minutes for the same words, however they are cased.
        /// </summary>
        [Fact]
        public async Task ASearchMarksShowsAlreadyHereAndAsksTheDirectoryOnceInTenMinutes()
        {
            using var server = new Server();
            var zyxx = server.Existing("Mission to Zyxx", Host + "zyxx", subscribed: true, backfill: string.Empty);
            server.AnswerUrl(
                "https://itunes.apple.com/search?media=podcast&entity=podcast&limit=10&term=mission%20to%20zyxx",
                () => Json("{\"resultCount\":2,\"results\":["
                    + "{\"collectionId\":1,\"collectionName\":\"Mission to Zyxx\",\"artistName\":\"Maximum Fun\",\"feedUrl\":\"HTTPS://Feeds.Example.invalid/zyxx\",\"artworkUrl600\":\"https://img.example.invalid/600.jpg\",\"trackCount\":300,\"primaryGenreName\":\"Comedy\"},"
                    + "{\"collectionId\":2,\"collectionName\":\"Mission to Somewhere Else\",\"artistName\":\"Someone\",\"feedUrl\":\"https://feeds.example.invalid/else\",\"artworkUrl100\":\"https://img.example.invalid/100.jpg\"}]}"));

            var found = await server.Fetcher.SearchAsync(" Mission to Zyxx ", TestContext.Current.CancellationToken);
            var asked = server.Requests;
            await server.Fetcher.SearchAsync("mission to zyxx", TestContext.Current.CancellationToken);
            var keptAnswer = server.Requests;
            server.Clock.Advance(TimeSpan.FromMinutes(11));
            await server.Fetcher.SearchAsync("mission to zyxx", TestContext.Current.CancellationToken);

            Assert.Equal(2, found.Count);
            Assert.Equal(zyxx.Id, found[0].AlreadyHereId);
            Assert.Equal("Maximum Fun", found[0].Author);
            Assert.Equal("https://img.example.invalid/600.jpg", found[0].ArtworkUrl);
            Assert.Equal(300, found[0].EpisodeCount);
            Assert.Null(found[1].AlreadyHereId);
            Assert.Equal("https://img.example.invalid/100.jpg", found[1].ArtworkUrl);
            Assert.Equal(asked, keptAnswer);
            Assert.Equal(asked + 1, server.Requests);
        }

        /// <summary>
        /// The directory answers nothing when it could not be asked, as when it is busy, so an empty answer is not
        /// kept: the next search asks again rather than finding nothing for ten minutes.
        /// </summary>
        [Fact]
        public async Task AnEmptyAnswerFromTheDirectoryIsNotKept()
        {
            using var server = new Server();
            var busy = true;
            server.AnswerUrl(
                "https://itunes.apple.com/search?media=podcast&entity=podcast&limit=10&term=wooden%20overcoats",
                () => busy
                    ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    : Json("{\"resultCount\":1,\"results\":[{\"collectionId\":3,\"collectionName\":\"Wooden Overcoats\",\"artistName\":\"Wooden Overcoats\",\"feedUrl\":\"https://feeds.example.invalid/overcoats\"}]}"));

            var whileBusy = await server.Fetcher.SearchAsync("wooden overcoats", TestContext.Current.CancellationToken);
            busy = false;
            var afterwards = await server.Fetcher.SearchAsync("wooden overcoats", TestContext.Current.CancellationToken);

            Assert.Empty(whileBusy);
            Assert.Equal("Wooden Overcoats", Assert.Single(afterwards).Title);
        }

        [Fact]
        public async Task APreviewOfASerialShowSaysItStartsWithItsFirstEpisodeNotItsTrailer()
        {
            using var server = new Server();
            server.Answer("serial-story", () => Story(serial: true));

            var preview = await server.Fetcher.PreviewFeedAsync(Host + "serial-story", true, TestContext.Current.CancellationToken);

            Assert.NotNull(preview);
            Assert.True(preview.IsSerial);
            Assert.Equal("Story", preview.Title);
            Assert.Equal(4, preview.EpisodeCount);
            Assert.Equal(new[] { "Chapter 1" }, preview.FirstDownload.Select(episode => episode.Title));
            Assert.Equal(new[] { "Chapter 3", "Chapter 2", "Chapter 1", "Trailer" }, preview.Newest.Select(episode => episode.Title));
            Assert.Null(preview.AlreadyHereId);
        }

        [Fact]
        public async Task APreviewOfAnEpisodicShowSaysItStartsWithItsLatestAndKnowsWhenItIsHere()
        {
            using var server = new Server();
            server.Answer("episodic-story", () => Story(serial: false));
            var here = server.Existing("Story", Host + "episodic-story", subscribed: true, backfill: string.Empty);

            var preview = await server.Fetcher.PreviewFeedAsync(Host + "episodic-story", true, TestContext.Current.CancellationToken);

            Assert.NotNull(preview);
            Assert.False(preview.IsSerial);
            Assert.Equal(new[] { "Chapter 3" }, preview.FirstDownload.Select(episode => episode.Title));
            Assert.Equal(here.Id, preview.AlreadyHereId);
        }

        [Fact]
        public async Task APreviewOfAFeedThatCannotBeReadIsNothingAndAMistakenAddressIsRefused()
        {
            using var server = new Server();

            Assert.Null(await server.Fetcher.PreviewFeedAsync(Host + "missing", true, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ArgumentException>(() => server.Fetcher.PreviewFeedAsync("http://127.0.0.1/feed.xml", true, TestContext.Current.CancellationToken));
        }

        /// <summary>
        /// A show between seasons puts a trailer newest. Everyone's add is sorted into folders, the same add for a
        /// keyholder as for a listener; keeping trailers out, it downloads the newest episode, and
        /// letting them in, the trailer. Either way the preview names, before the add, what its first pass downloads.
        /// </summary>
        /// <param name="keyholder">Whether the person previewing and adding the show is a keyholder.</param>
        /// <param name="skipTrailers">Whether their add keeps trailers and announcements out.</param>
        /// <param name="downloaded">What their add downloads first.</param>
        [Theory]
        [InlineData(false, true, "Episode 3")]
        [InlineData(true, true, "Episode 3")]
        [InlineData(false, false, "Season Two Is Coming")]
        [InlineData(true, false, "Season Two Is Coming")]
        public async Task APreviewNamesWhatTheAddThenDownloads(bool keyholder, bool skipTrailers, string downloaded)
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            var name = "between-seasons-" + (keyholder ? "keyholder" : "listener") + (skipTrailers ? "-skips" : "-lets-in");
            server.Answer(name, () => BetweenSeasons(name, "Season Two Is Coming", "trailer"));
            foreach (var id in new[] { "e1", "e2", "e3", "next" })
            {
                server.AnswerUrl("https://audio.example.invalid/" + name + "/" + id + ".mp3", Audio);
            }

            // As the controller asks it: sorted, with the trailers choice the request makes.
            var preview = await server.Fetcher.PreviewFeedAsync(Host + name, skipTrailers, token);
            var added = await server.Fetcher.SubscribeAsync(Host + name, null, null, true, skipTrailers, Guid.NewGuid(), keyholder, token);
            var podcast = server.Items.OfType<Podcast>().Single(item => item.Id.Equals(added.ItemId));
            await server.Fetcher.FetchAsync(podcast, token);

            Assert.NotNull(preview);
            Assert.Equal(new[] { downloaded }, preview.FirstDownload.Select(episode => episode.Title));
            var titles = new Dictionary<string, string>(StringComparer.Ordinal) { ["e1"] = "Episode 1", ["e2"] = "Episode 2", ["e3"] = "Episode 3", ["next"] = "Season Two Is Coming" };
            Assert.Equal(new[] { downloaded }, server.Order(Host + name).Fetched.Select(id => titles[id]));
        }

        /// <summary>An announcement newest is kept out with the trailers, and the preview passes over it too, unless the add lets them in.</summary>
        [Fact]
        public async Task APreviewPassesOverAnAnnouncementNewestUnlessTrailersAreLetIn()
        {
            using var server = new Server();
            server.Answer("announcement-newest", () => BetweenSeasons("announcement-newest", "Announcing Season Two", "full"));

            var skipping = await server.Fetcher.PreviewFeedAsync(Host + "announcement-newest", true, TestContext.Current.CancellationToken);
            var lettingIn = await server.Fetcher.PreviewFeedAsync(Host + "announcement-newest", false, TestContext.Current.CancellationToken);

            Assert.Equal(new[] { "Episode 3" }, skipping!.FirstDownload.Select(episode => episode.Title));
            Assert.Equal(new[] { "Announcing Season Two" }, lettingIn!.FirstDownload.Select(episode => episode.Title));
        }

        // Trailers, a choice for whoever adds a show, keyholder or not.

        /// <summary>
        /// Whoever adds a show, a keyholder or a listener, gets it sorted into folders with its trailers and announcements
        /// kept out or let in as they chose, and its first pass downloads accordingly.
        /// </summary>
        /// <param name="keyholder">Whether the person adding it is a keyholder.</param>
        /// <param name="skipTrailers">Whether they keep trailers out.</param>
        [Theory]
        [InlineData(false, true)]
        [InlineData(true, true)]
        [InlineData(false, false)]
        [InlineData(true, false)]
        public async Task AnAddKeepsTrailersOutOrLetsThemInAsChosen(bool keyholder, bool skipTrailers)
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            var name = "trailered-" + (keyholder ? "keyholder" : "listener") + (skipTrailers ? "-skips" : "-lets-in");
            Serve(server, name, _trailered);

            var (podcast, order) = await Added(server, name, skipTrailers, keyholder ? server.Account("kim", true) : server.Account("lee", false));

            Assert.Equal(skipTrailers, PodcastOrganizer.SkipsTrailers(order.Routes));
            Assert.True(order.Organized);
            Assert.Contains(order.Routes!, route => !route.Skip);
            if (skipTrailers)
            {
                Assert.Equal(PodcastOrganizer.WithTrailers(Array.Empty<PodcastRoute>(), true).Select(Said), order.Routes!.Take(2).Select(Said));
            }
            else
            {
                Assert.DoesNotContain(order.Routes!, route => route.Skip);
            }

            Assert.Equal(new[] { skipTrailers ? "e3" : "t" }, server.Order(Host + name).Fetched);
            Assert.Equal(skipTrailers, server.Fetcher.Standing(podcast, Guid.NewGuid(), false).SkipsTrailers);
        }

        /// <summary>A keyholder who says not to sort a show still has their choice about trailers kept.</summary>
        /// <param name="skipTrailers">Whether they keep trailers out.</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task AnUnsortedAddKeepsTheChoiceAboutTrailers(bool skipTrailers)
        {
            using var server = new Server();
            var name = "unsorted-" + (skipTrailers ? "skips" : "lets-in");
            Serve(server, name, _trailered);

            await server.Fetcher.SubscribeAsync(Host + name, null, null, false, skipTrailers, server.Account("kim", true).Id, true, TestContext.Current.CancellationToken);
            var order = server.Order(Host + name);

            Assert.False(order.Organized);
            Assert.Equal(skipTrailers ? 2 : 0, order.Routes?.Length ?? 0);
            Assert.Equal(skipTrailers, PodcastOrganizer.SkipsTrailers(order.Routes));
        }

        /// <summary>Adding a show already here changes nothing about it, whatever the second person chose.</summary>
        [Fact]
        public async Task AShowAlreadyHereKeepsItsChoiceAboutTrailers()
        {
            using var server = new Server();
            Serve(server, "already-trailered", _trailered);
            await Added(server, "already-trailered", true, server.Account("lee", false));
            var before = server.Order(Host + "already-trailered").Routes!.Select(Said).ToList();

            await server.Fetcher.SubscribeAsync(Host + "already-trailered", null, null, true, false, server.Account("max", false).Id, false, TestContext.Current.CancellationToken);

            Assert.Equal(before, server.Order(Host + "already-trailered").Routes!.Select(Said));
        }

        /// <summary>
        /// A sorted show that lets its trailers in files a trailer as its season's: the trailer for season three, the
        /// newest entry, is the first download and goes into Season 3's folder.
        /// </summary>
        [Fact]
        public async Task ASortedShowLettingTrailersInFilesOneInItsSeason()
        {
            using var server = new Server();
            Serve(
                server,
                "seasoned",
                ("s1e1", "The Arrival", 1, "full", 1),
                ("s1e2", "The Storm", 2, "full", 1),
                ("s2e1", "The Return", 3, "full", 2),
                ("s2e2", "The Reckoning", 4, "full", 2),
                ("next", "Season Three Is Coming", 5, "trailer", 3));

            var (podcast, _) = await Added(server, "seasoned", false, server.Account("lee", false));

            Assert.Equal(new[] { "next" }, server.Order(Host + "seasoned").Fetched);
            var file = Assert.Single(Directory.GetFiles(podcast.Path, "*.mp3", SearchOption.AllDirectories));
            Assert.Equal("Season 3", Path.GetFileName(Path.GetDirectoryName(file)));
        }

        /// <summary>An import that lets trailers in lets them in for every show it adds; by default it keeps them out.</summary>
        /// <param name="skipTrailers">Whether the import keeps trailers out.</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task AnImportCarriesTheChoiceAboutTrailersToEveryShow(bool skipTrailers)
        {
            using var server = new Server();
            var one = "import-one-" + (skipTrailers ? "skips" : "lets-in");
            var two = "import-two-" + (skipTrailers ? "skips" : "lets-in");
            Serve(server, one, _trailered);
            Serve(server, two, _trailered);

            var started = server.Fetcher.StartImport(Opml(("One", Host + one), ("Two", Host + two)), null, true, skipTrailers, server.Account("lee", false).Id, false);
            await server.Finished(started.Id);

            Assert.Equal(skipTrailers, PodcastOrganizer.SkipsTrailers(server.Order(Host + one).Routes));
            Assert.Equal(skipTrailers, PodcastOrganizer.SkipsTrailers(server.Order(Host + two).Routes));
        }

        /// <summary>
        /// The switch moves its own two routes only: turned off they go, turned on they come back first, and every other
        /// route stays as it was and where it was. A keyholder's routes sent with it are put in place first.
        /// </summary>
        [Fact]
        public async Task TheSwitchMovesItsOwnTwoRoutesOnly()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            Serve(server, "switched", _trailered);
            var (podcast, order) = await Added(server, "switched", true, server.Account("lee", false));
            var rest = order.Routes!.Skip(2).Select(Said).ToList();

            await server.Fetcher.SetSubscriptionAsync(podcast, null, null, null, null, null, null, false, token);
            Assert.Equal(rest, server.Order(Host + "switched").Routes!.Select(Said));
            Assert.False(server.Fetcher.Standing(podcast, Guid.NewGuid(), false).SkipsTrailers);

            await server.Fetcher.SetSubscriptionAsync(podcast, null, null, null, null, null, null, true, token);
            Assert.Equal(PodcastOrganizer.WithTrailers(Array.Empty<PodcastRoute>(), true).Select(Said).Concat(rest), server.Order(Host + "switched").Routes!.Select(Said));
            Assert.True(server.Fetcher.Standing(podcast, Guid.NewGuid(), false).SkipsTrailers);

            var extras = new PodcastRoute { Type = "bonus", Folder = "Behind the Mic", Name = "{title}" };
            await server.Fetcher.SetSubscriptionAsync(podcast, null, null, null, new[] { extras }, null, null, true, token);
            Assert.Equal(PodcastOrganizer.WithTrailers(new[] { extras }, true).Select(Said), server.Order(Host + "switched").Routes!.Select(Said));
            await Settled(server, podcast);
        }

        /// <summary>
        /// What a show keeps out is not offered to a listener, even when they ask for it: not listed, unless it is here
        /// already, and not fetched for asking. A keyholder sees it all and may still ask for it.
        /// </summary>
        [Fact]
        public async Task AListenerIsNeitherShownNorGivenWhatTheShowKeepsOut()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            Serve(server, "kept-out", _trailered);
            var listener = server.Account("lee", false);
            var keyholder = server.Account("kim", true);

            // Added letting trailers in, so the newest, a trailer, is here; then the adder keeps them out.
            var (podcast, _) = await Added(server, "kept-out", false, listener);
            await server.Fetcher.SetSubscriptionAsync(podcast, null, null, null, null, null, null, true, token);

            var listed = await server.Fetcher.EntriesAsync(podcast, listener.Id, null, null, true, false, token);
            Assert.Equal(new[] { "t" }, listed.Select(entry => entry.Id));
            Assert.True(listed[0].Held);
            var all = await server.Fetcher.EntriesAsync(podcast, keyholder.Id, null, null, true, true, token);
            Assert.Equal(new[] { "t", "a", "t0" }, all.Select(entry => entry.Id));

            var refused = await Assert.ThrowsAsync<ArgumentException>(() => server.Fetcher.AskForAsync(podcast, new[] { new PodcastWantedEntry { Id = "a" } }, listener.Id, false, token));
            Assert.Contains("kept out by this show's settings: Announcing a Live Show", refused.Message, StringComparison.Ordinal);
            Assert.Empty(server.Order(Host + "kept-out").Wanted ?? Array.Empty<PodcastWantedEntry>());

            await server.Fetcher.AskForAsync(podcast, new[] { new PodcastWantedEntry { Id = "a" } }, keyholder.Id, true, token);
            await Settled(server, podcast);
            Assert.Contains("a", server.Order(Host + "kept-out").Fetched);
        }

        /// <summary>
        /// A listener asked for a trailer while the show let them in, and before it came the person who added the show
        /// kept trailers out: it is not fetched while they are kept out, and is once they are let in again.
        /// </summary>
        [Fact]
        public async Task AListenersAskWaitsWhileTheShowKeepsTrailersOut()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            Serve(server, "asked-trailer", _trailered);
            var listener = server.Account("lee", false);
            var (podcast, _) = await Added(server, "asked-trailer", false, listener);
            Asked(server, "asked-trailer", "t0", listener.Id);

            await server.Fetcher.SetSubscriptionAsync(podcast, null, null, null, null, null, null, true, token);
            await server.Fetcher.FetchAsync(podcast, token);
            Assert.DoesNotContain("t0", server.Order(Host + "asked-trailer").Fetched);

            await server.Fetcher.SetSubscriptionAsync(podcast, null, null, null, null, null, null, false, token);
            await Settled(server, podcast);
            Assert.Contains("t0", server.Order(Host + "asked-trailer").Fetched);
        }

        /// <summary>What anyone asks for is fetched as before when no rule keeps it out.</summary>
        [Fact]
        public async Task AListenersAskForAnEpisodeNoRuleKeepsOutIsFetched()
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            Serve(server, "asked-episode", _trailered);
            var listener = server.Account("lee", false);
            var (podcast, _) = await Added(server, "asked-episode", true, listener);

            await server.Fetcher.AskForAsync(podcast, new[] { new PodcastWantedEntry { Id = "e1" } }, listener.Id, false, token);
            await Settled(server, podcast);

            Assert.Contains("e1", server.Order(Host + "asked-episode").Fetched);
        }

        /// <summary>
        /// A keyholder's ask is fetched whatever the show keeps out, theirs alone or beside a listener's; a keyholder who
        /// is one no longer is a listener; and an ask with nobody written down for it follows the rules.
        /// </summary>
        /// <param name="askers">Who asked: "keyholder", "listener+keyholder", "demoted" or "nobody".</param>
        /// <param name="fetched">Whether the trailer is fetched.</param>
        [Theory]
        [InlineData("keyholder", true)]
        [InlineData("listener+keyholder", true)]
        [InlineData("demoted", false)]
        [InlineData("nobody", false)]
        public async Task OnlyAKeyholdersAskGetsPastTheShowsRules(string askers, bool fetched)
        {
            var token = TestContext.Current.CancellationToken;
            using var server = new Server();
            var name = "override-" + askers.Replace('+', '-');
            Serve(server, name, _trailered);
            var listener = server.Account("lee", false);
            var keyholder = server.Account("kim", true);
            var (podcast, _) = await Added(server, name, true, listener);

            switch (askers)
            {
                case "keyholder":
                    Asked(server, name, "t0", keyholder.Id);
                    break;
                case "listener+keyholder":
                    Asked(server, name, "t0", listener.Id);
                    Asked(server, name, "t0", keyholder.Id);
                    break;
                case "demoted":
                    Asked(server, name, "t0", keyholder.Id);
                    keyholder.SetPermission(PermissionKind.IsAdministrator, false);
                    break;
                default:
                    server.Order(Host + name).Wanted = new[] { new PodcastWantedEntry { Id = "t0" } };
                    break;
            }

            await server.Fetcher.FetchAsync(podcast, token);

            Assert.Equal(fetched, (server.Order(Host + name).Fetched ?? Array.Empty<string>()).Contains("t0"));
        }

        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        /// <summary>Audio past the smallest an episode can be.</summary>
        private static HttpResponseMessage Audio()
        {
            var content = new ByteArrayContent(PodcastPassHarness.FeedHost.Audio);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/mpeg");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        /// <summary>
        /// An episodic show between seasons: episodes 1 to 3, then newest of all one more entry, titled and typed as
        /// given (a trailer, or an announcement posted as a full episode). Its audio is under the feed's own name.
        /// </summary>
        private static HttpResponseMessage BetweenSeasons(string name, string newestTitle, string newestType)
        {
            string Item(string id, string title, string date, string type) =>
                "<item><title>" + title + "</title><guid>" + id + "</guid><pubDate>" + date + "</pubDate><itunes:episodeType>" + type + "</itunes:episodeType>"
                + "<enclosure url=\"https://audio.example.invalid/" + name + "/" + id + ".mp3\" type=\"audio/mpeg\" length=\"20000\"/></item>";

            var rss = "<?xml version=\"1.0\"?><rss version=\"2.0\" xmlns:itunes=\"http://www.itunes.com/dtds/podcast-1.0.dtd\"><channel><title>Between Seasons</title>"
                + Item("next", newestTitle, "Fri, 01 Aug 2025 00:00:00 GMT", newestType)
                + Item("e3", "Episode 3", "Tue, 01 Jul 2025 00:00:00 GMT", "full")
                + Item("e2", "Episode 2", "Sun, 01 Jun 2025 00:00:00 GMT", "full")
                + Item("e1", "Episode 1", "Thu, 01 May 2025 00:00:00 GMT", "full")
                + "</channel></rss>";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(rss, Encoding.UTF8, "application/rss+xml") };
        }

        /// <summary>A four-entry feed: a trailer, then chapters 1 to 3, a day apart. The feed client keeps a feed it read for a while, for every client, so each test reads its own address.</summary>
        private static HttpResponseMessage Story(bool serial)
        {
            var rss = "<?xml version=\"1.0\"?><rss version=\"2.0\" xmlns:itunes=\"http://www.itunes.com/dtds/podcast-1.0.dtd\"><channel><title>Story</title>"
                + (serial ? "<itunes:type>serial</itunes:type>" : string.Empty)
                + "<description>A story told in chapters.</description>"
                + "<item><title>Trailer</title><guid>t</guid><pubDate>Mon, 01 Sep 2025 00:00:00 GMT</pubDate><itunes:episodeType>trailer</itunes:episodeType><enclosure url=\"https://audio.example.invalid/t.mp3\" type=\"audio/mpeg\" length=\"1000\"/></item>"
                + "<item><title>Chapter 1</title><guid>c1</guid><pubDate>Tue, 02 Sep 2025 00:00:00 GMT</pubDate><itunes:episode>1</itunes:episode><enclosure url=\"https://audio.example.invalid/1.mp3\" type=\"audio/mpeg\" length=\"1000\"/></item>"
                + "<item><title>Chapter 2</title><guid>c2</guid><pubDate>Wed, 03 Sep 2025 00:00:00 GMT</pubDate><itunes:episode>2</itunes:episode><enclosure url=\"https://audio.example.invalid/2.mp3\" type=\"audio/mpeg\" length=\"1000\"/></item>"
                + "<item><title>Chapter 3</title><guid>c3</guid><pubDate>Thu, 04 Sep 2025 00:00:00 GMT</pubDate><itunes:episode>3</itunes:episode><enclosure url=\"https://audio.example.invalid/3.mp3\" type=\"audio/mpeg\" length=\"1000\"/></item>"
                + "</channel></rss>";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(rss, Encoding.UTF8, "application/rss+xml") };
        }

        /// <summary>A feed of the given entries at Host + name, and each entry's audio under the feed's own name.</summary>
        private static void Serve(Server server, string name, params (string Id, string Title, int Day, string Type, int? Season)[] entries)
        {
            server.Answer(name, () => Show(name, entries));
            foreach (var entry in entries)
            {
                server.AnswerUrl("https://audio.example.invalid/" + name + "/" + entry.Id + ".mp3", Audio);
            }
        }

        /// <summary>A feed titled as its name, of entries given as (id, title, day of September 2025, type, season).</summary>
        private static HttpResponseMessage Show(string name, IEnumerable<(string Id, string Title, int Day, string Type, int? Season)> entries)
        {
            var rss = new StringBuilder("<?xml version=\"1.0\"?><rss version=\"2.0\" xmlns:itunes=\"http://www.itunes.com/dtds/podcast-1.0.dtd\"><channel><title>")
                .Append(name)
                .Append("</title>");
            foreach (var (id, title, day, type, season) in entries)
            {
                rss.Append("<item><title>").Append(title).Append("</title><guid>").Append(id).Append("</guid><pubDate>")
                    .Append(new DateTime(2025, 9, day, 0, 0, 0, DateTimeKind.Utc).ToString("r", CultureInfo.InvariantCulture))
                    .Append("</pubDate><itunes:episodeType>").Append(type).Append("</itunes:episodeType>");
                if (season is { } number)
                {
                    rss.Append("<itunes:season>").Append(number.ToString(CultureInfo.InvariantCulture)).Append("</itunes:season>");
                }

                rss.Append("<enclosure url=\"https://audio.example.invalid/").Append(name).Append('/').Append(id)
                    .Append(".mp3\" type=\"audio/mpeg\" length=\"20000\"/></item>");
            }

            rss.Append("</channel></rss>");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(rss.ToString(), Encoding.UTF8, "application/rss+xml") };
        }

        /// <summary>A show added by this account as the app adds one, sorted, and its first pass run.</summary>
        private static async Task<(Podcast Podcast, PodcastSubscription Order)> Added(Server server, string name, bool skipTrailers, User by)
        {
            var token = TestContext.Current.CancellationToken;
            var added = await server.Fetcher.SubscribeAsync(Host + name, null, null, true, skipTrailers, by.Id, by.HasPermission(PermissionKind.IsAdministrator), token);
            var podcast = server.Items.OfType<Podcast>().Single(item => item.Id.Equals(added.ItemId));
            await Settled(server, podcast);
            await server.Fetcher.FetchAsync(podcast, token);
            return (podcast, server.Order(Host + name));
        }

        /// <summary>An ask written down as AskForAsync writes one, without the pass that starts: it is still waiting when the test goes on.</summary>
        private static void Asked(Server server, string name, string id, Guid by)
        {
            var order = server.Order(Host + name);
            order.Wanted = (order.Wanted ?? Array.Empty<PodcastWantedEntry>()).Where(asked => !string.Equals(asked.Id, id, StringComparison.Ordinal)).Append(new PodcastWantedEntry { Id = id }).ToArray();
            order.Asks = (order.Asks ?? Array.Empty<PodcastAsk>()).Append(new PodcastAsk { EntryId = id, AskedBy = by, AskedAt = DateTime.UtcNow }).ToArray();
        }

        /// <summary>Every pass the fetcher started for the show finished and cleared away.</summary>
        private static async Task Settled(Server server, Podcast podcast)
        {
            for (var wait = 0; wait < 1000; wait++)
            {
                if (server.Fetcher.InFlight(podcast.Id) is not { } pass)
                {
                    return;
                }

                await pass.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }

            throw new TimeoutException("A pass over " + podcast.Name + " did not finish.");
        }

        /// <summary>A route as one line of text, so that lists of them compare by what they say.</summary>
        private static string Said(PodcastRoute route) => string.Join("|", route.Title, route.Description, route.Type, route.Feed, route.Skip ? "skip" : "file", route.Folder, route.Name, route.KeepFeedTitle ? "keep title" : "rename");

        private static string Opml(params (string Title, string Url)[] feeds)
        {
            var text = new StringBuilder("<?xml version=\"1.0\"?><opml version=\"2.0\"><body>");
            foreach (var (title, url) in feeds)
            {
                text.Append("<outline type=\"rss\" text=\"").Append(title).Append("\" xmlUrl=\"").Append(url).Append("\"/>");
            }

            return text.Append("</body></opml>").ToString();
        }

        /// <summary>An OPML file whose outlines carry a text and a feed, each escaped as an exporter writes it.</summary>
        private static string OpmlOf(params (string Text, string Url)[] feeds)
        {
            var text = new StringBuilder("<?xml version=\"1.0\"?><opml version=\"2.0\"><body>");
            foreach (var (shown, url) in feeds)
            {
                text.Append("<outline type=\"rss\" text=\"").Append(System.Security.SecurityElement.Escape(shown))
                    .Append("\" xmlUrl=\"").Append(System.Security.SecurityElement.Escape(url)).Append("\"/>");
            }

            return text.Append("</body></opml>").ToString();
        }

        /// <summary>A clock the test moves by hand.</summary>
        private sealed class Clock : TimeProvider
        {
            private DateTimeOffset _now = new(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => _now;

            public void Advance(TimeSpan by) => _now += by;
        }

        /// <summary>
        /// The library, the orders, the feed host and the clock the fetcher sees, on a temporary podcasts folder.
        /// </summary>
        private sealed class Server : IDisposable
        {
            private readonly ConcurrentDictionary<string, Func<HttpResponseMessage>> _answers = new(StringComparer.OrdinalIgnoreCase);
            private readonly Mock<ILibraryManager> _library = new();
            private readonly ILibraryManager? _previousLibraryManager;
            private readonly IItemRepository? _previousItemRepository;
            private int _requests;
            private int _subscriptions;
            private int _saves;

            public Server()
            {
                Root = Path.Combine(Path.GetTempPath(), "podcast-import-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Root);
                Items.Add(new Folder { Id = Guid.NewGuid(), Name = "Podcasts", Path = Root });
                Clock = new Clock();

                var configuration = new Mock<IServerConfigurationManager>();
                configuration.Setup(x => x.GetConfiguration(PodcastFetchConfigurationStore.Key)).Returns(() => Configuration);
                configuration.Setup(x => x.SaveConfiguration(PodcastFetchConfigurationStore.Key, It.IsAny<object>()))
                    .Callback<string, object>((_, saved) =>
                    {
                        Configuration = (PodcastFetchConfiguration)saved;
                        Interlocked.Increment(ref _saves);
                    });

                _library.Setup(x => x.GetVirtualFolders()).Returns(() => LibraryVanishesAfterSubscriptions is { } after && _subscriptions >= after
                    ? new List<VirtualFolderInfo>()
                    : new List<VirtualFolderInfo> { new() { Name = "Podcasts", CollectionType = CollectionTypeOptions.podcasts, Locations = new[] { Root } } });
                _library.Setup(x => x.GetItemList(It.IsAny<InternalItemsQuery>()))
                    .Returns<InternalItemsQuery>(query => ItemListFails
                        ? throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.")
                        : Items
                            .Where(item => query.IncludeItemTypes is null || query.IncludeItemTypes.Length == 0
                                || (query.IncludeItemTypes.Contains(Jellyfin.Data.Enums.BaseItemKind.Podcast) && item is Podcast)
                                || (query.IncludeItemTypes.Contains(Jellyfin.Data.Enums.BaseItemKind.PodcastEpisode) && item is PodcastEpisode))
                            .Where(item => query.AncestorIds is not { Length: > 0 } || query.AncestorIds.Contains(item.ParentId))
                            .Where(item => query.HasAnyProviderId is null || query.HasAnyProviderId.All(pair => string.Equals(item.GetProviderId(pair.Key), pair.Value, StringComparison.Ordinal)))
                            .ToList());
                _library.Setup(x => x.FindByPath(It.IsAny<string>(), It.IsAny<bool?>()))
                    .Returns<string, bool?>((path, _) => Items.FirstOrDefault(item => string.Equals(item.Path, path, StringComparison.Ordinal)));
                _library.Setup(x => x.ResolvePath(It.IsAny<FileSystemMetadata>(), It.IsAny<Folder>(), It.IsAny<IDirectoryService>(), It.IsAny<Jellyfin.Data.Enums.CollectionType?>()))
                    .Returns<FileSystemMetadata, Folder, IDirectoryService, Jellyfin.Data.Enums.CollectionType?>((info, _, _, _) => new Podcast { Id = Guid.NewGuid(), Name = Path.GetFileName(info.FullName), Path = info.FullName });
                _library.Setup(x => x.CreateItem(It.IsAny<BaseItem>(), It.IsAny<BaseItem>()))
                    .Callback<BaseItem, BaseItem>((item, _) =>
                    {
                        Items.Add(item);
                        _subscriptions++;
                    });
                _library.Setup(x => x.GetItemById<Podcast>(It.IsAny<Guid>()))
                    .Returns<Guid>(id => Items.OfType<Podcast>().FirstOrDefault(podcast => podcast.Id.Equals(id)));

                // A pass that reads its feed goes on to the episodes' extras, which ask
                // the show's language of its library, as a real library answers.
                _library.Setup(x => x.GetCollectionFolders(It.IsAny<BaseItem>())).Returns(new List<Folder>());
                _library.Setup(x => x.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new MediaBrowser.Model.Configuration.LibraryOptions { PreferredMetadataLanguage = "en" });
                _library.Setup(x => x.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<DeleteOptions>(), It.IsAny<bool>()))
                    .Callback<BaseItem, DeleteOptions, bool>((item, _, _) =>
                    {
                        Deleted.Add(item.Name);
                        Items.Remove(item);
                    });

                // A podcast's children are read through the entities' static
                // repository: a new podcast has none, and asking must not throw.
                var repository = new Mock<IItemRepository>();
                repository.Setup(x => x.GetItemList(It.IsAny<InternalItemsQuery>())).Returns(new List<BaseItem>());
                _previousLibraryManager = BaseItem.LibraryManager;
                _previousItemRepository = BaseItem.ItemRepository;
                BaseItem.LibraryManager = _library.Object;
                BaseItem.ItemRepository = repository.Object;

                var fileSystem = new Mock<IFileSystem>();
                fileSystem.Setup(x => x.GetDirectoryInfo(It.IsAny<string>()))
                    .Returns<string>(path => new FileSystemMetadata { FullName = path, Name = Path.GetFileName(path), IsDirectory = true, Exists = Directory.Exists(path) });

                var providers = new Mock<IProviderManager>();
                providers.Setup(x => x.RefreshFullItem(It.IsAny<BaseItem>(), It.IsAny<MetadataRefreshOptions>(), It.IsAny<CancellationToken>()))
                    .Returns<BaseItem, MetadataRefreshOptions, CancellationToken>((item, _, _) =>
                    {
                        Refreshed.Add(item.Name);
                        if (string.Equals(item.Name, RefreshThrowsFor, StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException("the first read of " + item.Name + " failed");
                        }

                        return Task.CompletedTask;
                    });

                var http = new Mock<IHttpClientFactory>();
                http.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new FeedHost(this), true));

                // Who asked for an episode is looked up when a pass decides whether a
                // keyholder's ask lets it past the show's rules.
                var users = new Mock<IUserManager>();
                users.Setup(x => x.GetUsers()).Returns(() => Users.ToArray());
                users.Setup(x => x.GetUserById(It.IsAny<Guid>())).Returns<Guid>(id => Users.FirstOrDefault(user => user.Id.Equals(id)));

                Fetcher = new PodcastFetcher(
                    _library.Object,
                    Mock.Of<ILibraryMonitor>(),
                    providers.Object,
                    fileSystem.Object,
                    configuration.Object,
                    new NamingOptions(),
                    Mock.Of<ILyricManager>(),
                    Mock.Of<IChapterManager>(),
                    users.Object,
                    Mock.Of<IUserDataManager>(),
                    Push,
                    http.Object,
                    new ListLoggerFactory(LogLines))
                {
                    Time = Clock,
                };
            }

            /// <summary>Gets every line the fetcher logged, for a failure to explain itself.</summary>
            public ConcurrentQueue<string> LogLines { get; } = new();

            public string Root { get; }

            public Clock Clock { get; }

            /// <summary>Gets what the server was asked to announce, and the shows it was told to forget.</summary>
            public PodcastPassHarness.RecordingPush Push { get; } = new();

            public PodcastFetcher Fetcher { get; }

            public PodcastFetchConfiguration Configuration { get; private set; } = new() { Subscriptions = Array.Empty<PodcastSubscription>() };

            public List<BaseItem> Items { get; } = new();

            /// <summary>Gets the server's accounts: nobody, until a test adds them.</summary>
            public List<User> Users { get; } = new();

            /// <summary>Gets the names of the podcasts given their first read, in the order it happened.</summary>
            public ConcurrentBag<string> Refreshed { get; } = new();

            /// <summary>Gets or sets the podcast whose first read throws.</summary>
            public string? RefreshThrowsFor { get; set; }

            /// <summary>Gets or sets after how many subscriptions the podcasts library disappears.</summary>
            public int? LibraryVanishesAfterSubscriptions { get; set; }

            /// <summary>Gets or sets a value indicating whether asking the library for items throws, as a library in the middle of changing can.</summary>
            public bool ItemListFails { get; set; }

            /// <summary>Gets the names of the items the library was told to delete.</summary>
            public List<string> Deleted { get; } = new();

            /// <summary>Gets how many requests the feed host saw.</summary>
            public int Requests => _requests;

            /// <summary>Gets how many times the orders were written.</summary>
            public int Saves => _saves;

            /// <summary>Gets how many feeds were read, not counting the cache.</summary>
            public int Reads => _requests;

            public static HttpResponseMessage Rss(string title)
            {
                var rss = "<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>" + title + "</title>"
                    + "<item><title>Episode 1</title><guid>g1</guid><pubDate>Mon, 01 Sep 2026 00:00:00 GMT</pubDate>"
                    + "<enclosure url=\"https://audio.example.invalid/g1.mp3\" type=\"audio/mpeg\" length=\"20000000\"/></item>"
                    + "</channel></rss>";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(rss, Encoding.UTF8, "application/rss+xml") };
            }

            /// <summary>An account, a keyholder or not.</summary>
            /// <param name="name">Its name.</param>
            /// <param name="keyholder">Whether it is a keyholder.</param>
            /// <returns>The account, added to the server's.</returns>
            public User Account(string name, bool keyholder)
            {
                var user = new User(name, "auth-provider", "reset-provider");
                user.SetPermission(PermissionKind.IsAdministrator, keyholder);
                Users.Add(user);
                return user;
            }

            /// <summary>A feed at Host + name with one episode, titled as given.</summary>
            public void Feed(string name, string title) => Answer(name, () => Rss(title));

            public void Answer(string name, Func<HttpResponseMessage> answer) => _answers[Host + name] = answer;

            /// <summary>An answer for any address at all, as Apple's directory answers a search.</summary>
            /// <param name="url">The address, as the fetcher will ask for it.</param>
            /// <param name="answer">The answer.</param>
            public void AnswerUrl(string url, Func<HttpResponseMessage> answer) => _answers[url] = answer;

            /// <summary>A podcast already in the library with an order of its own.</summary>
            /// <param name="name">The show's name, and its folder's.</param>
            /// <param name="feedUrl">Its feed address.</param>
            /// <param name="subscribed">Whether its order follows it.</param>
            /// <param name="backfill">Its order's backfill.</param>
            /// <param name="id">Its id, for a show the library already knew in this folder (the library's ids come from the folder); a new one when null.</param>
            /// <returns>The podcast.</returns>
            public Podcast Existing(string name, string feedUrl, bool subscribed, string backfill, Guid? id = null)
            {
                var folder = Path.Combine(Root, name);
                Directory.CreateDirectory(folder);
                var podcast = new Podcast { Id = id ?? Guid.NewGuid(), Name = name, Path = folder };
                podcast.SetProviderId(Podcast.FeedProviderId, feedUrl);
                Items.Add(podcast);
                Configuration = new PodcastFetchConfiguration
                {
                    Subscriptions = Configuration.Subscriptions.Append(new PodcastSubscription { FeedUrl = feedUrl, ItemId = podcast.Id, Subscribed = subscribed, Backfill = backfill }).ToArray(),
                };
                return podcast;
            }

            /// <summary>The stored order for a feed address, as stored.</summary>
            /// <param name="feedUrl">The feed address the order is stored under.</param>
            /// <returns>The order.</returns>
            public PodcastSubscription Order(string feedUrl) => Configuration.Subscriptions.Single(order => string.Equals(order.FeedUrl, feedUrl, StringComparison.Ordinal));

            public async Task<PodcastImportStatus> Finished(string id)
            {
                for (var wait = 0; wait < 500; wait++)
                {
                    var status = Fetcher.ImportStatus(id);
                    if (status is not null && !string.Equals(status.State, "reading", StringComparison.Ordinal))
                    {
                        return status;
                    }

                    await Task.Delay(20, TestContext.Current.CancellationToken);
                }

                throw new TimeoutException("the import never finished");
            }

            public async Task<PodcastImportStatus> AllFetchesStarted(string id)
            {
                for (var wait = 0; wait < 500; wait++)
                {
                    var status = Fetcher.ImportStatus(id);
                    // A show is counted just before its first read is asked for, so the reads are waited for as well.
                    if (status is not null && status.Fetching >= status.Added && Refreshed.Count >= status.Added)
                    {
                        return status;
                    }

                    await Task.Delay(20, TestContext.Current.CancellationToken);
                }

                throw new TimeoutException("the added shows never all started");
            }

            public HttpResponseMessage Serve(Uri uri)
            {
                Interlocked.Increment(ref _requests);
                return _answers.TryGetValue(uri.AbsoluteUri, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            public void AssertDone(PodcastImportStatus status)
            {
                Assert.True(
                    string.Equals(status.State, "done", StringComparison.Ordinal),
                    "expected done, got " + status.State + " (" + status.Error + ")\n" + string.Join("\n", LogLines));
                Assert.Null(status.Error);
            }

            public void Dispose()
            {
                Fetcher.Dispose();
                BaseItem.LibraryManager = _previousLibraryManager!;
                BaseItem.ItemRepository = _previousItemRepository!;
                try
                {
                    Directory.Delete(Root, true);
                }
                catch (IOException)
                {
                }
            }
        }

        /// <summary>A logger factory whose loggers keep every line, with an exception's words if one is attached.</summary>
        private sealed class ListLoggerFactory : ILoggerFactory
        {
            private readonly ConcurrentQueue<string> _lines;

            public ListLoggerFactory(ConcurrentQueue<string> lines)
            {
                _lines = lines;
            }

            public void AddProvider(ILoggerProvider provider)
            {
            }

            public ILogger CreateLogger(string categoryName) => new ListLogger(_lines, categoryName);

            public void Dispose()
            {
            }

            private sealed class ListLogger : ILogger
            {
                private readonly ConcurrentQueue<string> _lines;
                private readonly string _category;

                public ListLogger(ConcurrentQueue<string> lines, string category)
                {
                    _lines = lines;
                    _category = category;
                }

                public IDisposable? BeginScope<TState>(TState state)
                    where TState : notnull => null;

                public bool IsEnabled(LogLevel logLevel) => true;

                public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                {
                    _lines.Enqueue(_category + ": " + formatter(state, exception) + (exception is null ? string.Empty : " | " + exception));
                }
            }
        }

        /// <summary>
        /// Holds the first add that reaches the placing step, inside the placing lock, until released, and hands on the
        /// second add's wait for its turn: while the first is held, that wait is still pending.
        /// </summary>
        private sealed class HeldPlacing
        {
            private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _firstIsPlacing = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource<Task> _secondTurn = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private int _placings;
            private int _turns;

            public HeldPlacing(PodcastFetcher fetcher)
            {
                fetcher.WhilePlacingAShow = () =>
                {
                    if (Interlocked.Increment(ref _placings) == 1)
                    {
                        _firstIsPlacing.TrySetResult();
                        return _release.Task;
                    }

                    return Task.CompletedTask;
                };
                fetcher.WaitingForATurn = turn =>
                {
                    if (Interlocked.Increment(ref _turns) == 2)
                    {
                        _secondTurn.TrySetResult(turn);
                    }
                };
            }

            /// <summary>Gets a task that completes once the first add is held inside the placing lock.</summary>
            public Task FirstIsPlacing => _firstIsPlacing.Task;

            /// <summary>Gets a task that completes with the second add's wait for its turn, as that wait begins.</summary>
            public Task<Task> SecondTurn => _secondTurn.Task;

            /// <summary>Lets the first add go on placing its show.</summary>
            public void Release() => _release.TrySetResult();
        }

        private sealed class FeedHost : HttpMessageHandler
        {
            private readonly Server _server;

            public FeedHost(Server server)
            {
                _server = server;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(_server.Serve(request.RequestUri!));
        }
    }
}
