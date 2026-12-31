using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// Orders as an earlier build saved them (config/podcasts.xml, with every address
    /// and id replaced by a made-up one) load into the new shape, and the two new lists,
    /// who asked and what is held under its own name, survive a save and a load.
    /// </summary>
    public class PodcastSubscriptionXmlTests
    {
        private static readonly XmlSerializer _serializer = new(typeof(PodcastFetchConfiguration));

        private static PodcastFetchConfiguration Load(string path)
        {
            using var reader = XmlReader.Create(path);
            return (PodcastFetchConfiguration)_serializer.Deserialize(reader)!;
        }

        [Fact]
        public void OrdersFromAnEarlierBuildStillLoad()
        {
            var configuration = Load(Path.Combine("Test Data", "Podcasts", "podcast-orders.xml"));

            Assert.Equal(15, configuration.Subscriptions.Length);
            Assert.All(configuration.Subscriptions, order =>
            {
                Assert.NotNull(order.Asks);
                Assert.Empty(order.Asks);
                Assert.NotNull(order.HeldBy);
                Assert.Empty(order.HeldBy);
                Assert.Equal(0, order.Keep);
                Assert.Null(order.FollowedTo);
            });
            Assert.Equal(31, configuration.Subscriptions.Sum(order => order.Routes.Length));
            var zyxx = Assert.Single(configuration.Subscriptions, order => order.Feeds.Length == 2);
            Assert.Equal(new[] { "Public", "Donor" }, zyxx.Feeds.Select(feed => feed.Label));
            Assert.NotNull(zyxx.Feeds[1].AddedAt);
        }

        /// <summary>A real file, when a run is given one (PODCASTS_XML); never committed, since a private feed's address is a password.</summary>
        [Fact]
        public void ARealFileLoadsWhenGivenOne()
        {
            var path = Environment.GetEnvironmentVariable("PODCASTS_XML");
            Assert.SkipWhen(string.IsNullOrEmpty(path), "PODCASTS_XML is not set");

            var configuration = Load(path!);

            Assert.NotEmpty(configuration.Subscriptions);
            Assert.All(configuration.Subscriptions, order => Assert.False(string.IsNullOrWhiteSpace(order.FeedUrl) && order.ItemId.Equals(Guid.Empty)));
        }

        [Fact]
        public void WhoAskedAndWhatIsHeldUnderItsOwnNameSurviveASaveAndALoad()
        {
            var asked = new DateTime(2026, 10, 9, 18, 30, 0, DateTimeKind.Utc);
            var listener = Guid.Parse("d1a6f0e2-6b7e-4c55-9c2b-0b7d0d5a1e11");
            var episode = Guid.Parse("00fc7f5f-a30f-358d-399c-065d0f3b0fce");
            var configuration = Load(Path.Combine("Test Data", "Podcasts", "podcast-orders.xml"));
            configuration.Subscriptions[0].Asks = new[] { new PodcastAsk { EntryId = "entry-1", AskedBy = listener, AskedAt = asked } };
            configuration.Subscriptions[0].HeldBy = new[] { new PodcastHeldBy { EntryId = "tag:audioboom.com,2018-07-23:/posts/6941940", ItemId = episode } };

            var text = new StringBuilder();
            using (var writer = XmlWriter.Create(text))
            {
                _serializer.Serialize(writer, configuration);
            }

            using var reader = XmlReader.Create(new StringReader(text.ToString()));
            var again = (PodcastFetchConfiguration)_serializer.Deserialize(reader)!;

            var ask = Assert.Single(again.Subscriptions[0].Asks);
            Assert.Equal("entry-1", ask.EntryId);
            Assert.Equal(listener, ask.AskedBy);
            Assert.Equal(asked, ask.AskedAt);
            var held = Assert.Single(again.Subscriptions[0].HeldBy);
            Assert.Equal("tag:audioboom.com,2018-07-23:/posts/6941940", held.EntryId);
            Assert.Equal(episode, held.ItemId);
            Assert.Equal(configuration.Subscriptions.Length, again.Subscriptions.Length);
        }

        /// <summary>How far a folder has been followed survives a save and a load, and an order without it reads as never recorded.</summary>
        [Fact]
        public void HowFarAFolderHasBeenFollowedSurvivesASaveAndALoad()
        {
            var followed = new DateTime(2026, 10, 7, 9, 0, 0, DateTimeKind.Utc);
            var configuration = Load(Path.Combine("Test Data", "Podcasts", "podcast-orders.xml"));
            configuration.Subscriptions[1].FollowedTo = followed;

            var text = new StringBuilder();
            using (var writer = XmlWriter.Create(text))
            {
                _serializer.Serialize(writer, configuration);
            }

            using var reader = XmlReader.Create(new StringReader(text.ToString()));
            var again = (PodcastFetchConfiguration)_serializer.Deserialize(reader)!;

            Assert.Equal(followed, again.Subscriptions[1].FollowedTo);
            Assert.Equal(DateTimeKind.Utc, again.Subscriptions[1].FollowedTo!.Value.Kind);
            Assert.Null(again.Subscriptions[0].FollowedTo);
            Assert.Contains("<FollowedTo>2026-10-07T09:00:00Z</FollowedTo>", text.ToString(), StringComparison.Ordinal);
        }

        /// <summary>
        /// Who a show counts as added by and how often it puts out episodes survive a save and a load, and an order written
        /// before either was kept (the live file of 2026-10-09) reads as nobody and not yet worked out.
        /// </summary>
        [Fact]
        public void WhoAddedAShowAndHowOftenItPostsSurviveASaveAndALoad()
        {
            var latest = new DateTime(2026, 11, 2, 17, 0, 0, DateTimeKind.Utc);
            var adder = Guid.Parse("3f49982f-26a3-40c9-a1e9-2b869aec8c3a");
            var configuration = Load(Path.Combine("Test Data", "Podcasts", "podcast-orders.xml"));
            Assert.All(configuration.Subscriptions, order => Assert.Null(order.Cadence));
            configuration.Subscriptions[2].AddedBy = adder;
            configuration.Subscriptions[2].Cadence = new PodcastCadence { LatestAt = latest, DaysBetween = 3.5, InLastYear = 104 };

            var text = new StringBuilder();
            using (var writer = XmlWriter.Create(text))
            {
                _serializer.Serialize(writer, configuration);
            }

            using var reader = XmlReader.Create(new StringReader(text.ToString()));
            var again = (PodcastFetchConfiguration)_serializer.Deserialize(reader)!;

            Assert.Equal(adder, again.Subscriptions[2].AddedBy);
            var cadence = again.Subscriptions[2].Cadence;
            Assert.NotNull(cadence);
            Assert.Equal(latest, cadence.LatestAt);
            Assert.Equal(DateTimeKind.Utc, cadence.LatestAt!.Value.Kind);
            Assert.Equal(3.5, cadence.DaysBetween);
            Assert.Equal(104, cadence.InLastYear);
            Assert.Null(again.Subscriptions[0].Cadence);
            Assert.Null(again.Subscriptions[0].AddedBy);
        }

        /// <summary>
        /// A file a newer server wrote, with numbers this shape does not know beside the ones it does, still loads: an
        /// element nobody reads is passed over, which is what lets the server before this one read the file after it.
        /// </summary>
        [Fact]
        public void AnElementThisShapeDoesNotKnowIsPassedOver()
        {
            const string Written = "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
                + "<PodcastFetchConfiguration xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">"
                + "<Subscriptions><PodcastSubscription><FeedUrl>https://feeds.example.invalid/x</FeedUrl>"
                + "<ItemId>47312dd9-0310-46f9-9bbf-89c12710135b</ItemId><Subscribed>true</Subscribed>"
                + "<Cadence><LatestAt>2026-11-02T17:00:00Z</LatestAt><DaysBetween>7</DaysBetween><InLastYear>52</InLastYear><SomethingNewer>1</SomethingNewer></Cadence>"
                + "<SomethingElseNewer><Part>2</Part></SomethingElseNewer>"
                + "<Keep>3</Keep></PodcastSubscription></Subscriptions></PodcastFetchConfiguration>";

            using var reader = XmlReader.Create(new StringReader(Written));
            var loaded = (PodcastFetchConfiguration)_serializer.Deserialize(reader)!;

            var order = Assert.Single(loaded.Subscriptions);
            Assert.Equal(7, order.Cadence?.DaysBetween);
            Assert.Equal(52, order.Cadence?.InLastYear);
            Assert.Equal(3, order.Keep);
        }
    }
}
