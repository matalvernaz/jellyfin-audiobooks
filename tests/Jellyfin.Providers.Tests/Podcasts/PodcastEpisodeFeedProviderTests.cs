using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Providers.Podcasts;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// What a feed entry gives an episode, and what it leaves alone.
    /// </summary>
    public class PodcastEpisodeFeedProviderTests
    {
        [Fact]
        public void TheEntryDatesNumbersTitlesAndDescribes()
        {
            var entry = new PodcastFeedEpisode
            {
                Title = " MAG 100 – I Guess You Had To Be There ",
                Guid = "urn:magnus:100",
                EnclosureUrl = "https://example.invalid/100.mp3",
                Description = "Statement of Lynne Hammond.",
                PublishedAt = new DateTime(2018, 3, 8, 12, 0, 0, DateTimeKind.Utc),
                EpisodeNumber = 100,
                SeasonNumber = 3
            };

            var item = PodcastEpisodeFeedProvider.Build(entry, new PodcastEpisodeInfo { Name = "MAG 100 - I Guess You Had To Be There", IndexNumber = 100, Year = 2018 });

            Assert.Equal("MAG 100 – I Guess You Had To Be There", item.Name);
            Assert.Equal(new DateTime(2018, 3, 8, 12, 0, 0, DateTimeKind.Utc), item.PremiereDate);
            Assert.Equal(2018, item.ProductionYear);
            Assert.Equal(100, item.IndexNumber);
            Assert.Equal(3, item.ParentIndexNumber);
            Assert.Equal("Statement of Lynne Hammond.", item.Overview);
            Assert.Equal("urn:magnus:100", item.ProviderIds[PodcastEpisodeFeedProvider.EpisodeProviderKey]);
        }

        /// <summary>What the entry does not state is kept from the file, so a replace-all refresh cannot erase it.</summary>
        [Fact]
        public void WhatTheEntryDoesNotSayTheFileStillSays()
        {
            var entry = new PodcastFeedEpisode
            {
                Title = "Airlocked",
                EnclosureUrl = "https://example.invalid/airlocked.mp3"
            };
            var info = new PodcastEpisodeInfo
            {
                Name = "103 _ Airlocked",
                IndexNumber = 3,
                ParentIndexNumber = 1,
                PremiereDate = new DateTime(2014, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                Year = 2014
            };

            var item = PodcastEpisodeFeedProvider.Build(entry, info);

            Assert.Equal("Airlocked", item.Name);
            Assert.Equal(3, item.IndexNumber);
            Assert.Equal(1, item.ParentIndexNumber);
            Assert.Equal(new DateTime(2014, 1, 1, 0, 0, 0, DateTimeKind.Utc), item.PremiereDate);
            Assert.Equal(2014, item.ProductionYear);
            Assert.Null(item.Overview);
            Assert.Equal("https://example.invalid/airlocked.mp3", item.ProviderIds[PodcastEpisodeFeedProvider.EpisodeProviderKey]);
        }

        [Fact]
        public void AnEntryWithoutATitleKeepsTheFilesName()
        {
            var item = PodcastEpisodeFeedProvider.Build(new PodcastFeedEpisode { Guid = "x" }, new PodcastEpisodeInfo { Name = "Whit's Flop" });

            Assert.Equal("Whit's Flop", item.Name);
            Assert.Null(item.IndexNumber);
            Assert.Null(item.PremiereDate);
        }

        [Fact]
        public void AnEntryIsAnotherFilesOnlyWhileThatFileIsThere()
        {
            var folder = Directory.CreateTempSubdirectory("podcast-holders-");
            try
            {
                var chapter = Path.Combine(folder.FullName, "Chapter 01_ The Transdimensional Haboob.mp3");
                var renamedAway = Path.Combine(folder.FullName, "Old Name.mp3");
                var mine = Path.Combine(folder.FullName, "Shift Notes", "Chapter 01 - The Transdimensional Haboob.mp3");
                File.WriteAllBytes(chapter, new byte[] { 1 });

                var holders = new List<BaseItem>();
                var library = new Mock<ILibraryManager>();
                library.Setup(manager => manager.GetItemList(It.IsAny<InternalItemsQuery>())).Returns(() => holders);
                var provider = new PodcastEpisodeFeedProvider(Mock.Of<IHttpClientFactory>(), NullLoggerFactory.Instance, library.Object);
                var entry = new PodcastFeedEpisode { Title = "Chapter 1: The Transdimensional Haboob", Guid = "ch1" };

                // Nobody holds it.
                Assert.False(provider.IsAnotherFilesEntry(entry, mine));

                // The chapter's own file holds it, and is there.
                holders.Add(new PodcastEpisode { Path = chapter });
                Assert.True(provider.IsAnotherFilesEntry(entry, mine));

                // Holding it itself is not another file holding it.
                Assert.False(provider.IsAnotherFilesEntry(entry, chapter));

                // An item whose file was renamed away does not keep the new file from it.
                holders.Clear();
                holders.Add(new PodcastEpisode { Path = renamedAway });
                Assert.False(provider.IsAnotherFilesEntry(entry, mine));

                // An entry with no id is nobody's to hold.
                Assert.False(provider.IsAnotherFilesEntry(new PodcastFeedEpisode { Title = "No id" }, mine));
            }
            finally
            {
                folder.Delete(true);
            }
        }
    }
}
