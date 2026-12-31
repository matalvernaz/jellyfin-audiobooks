using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Conversions;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Providers.Conversions;
using Xunit;

namespace Jellyfin.Providers.Tests.Conversions
{
    /// <summary>
    /// The cap and the keeping times: 48 hours after a phone fetched all of a copy, 7 days after it was made while
    /// somebody has not, at once when nobody holds it; room is made only from copies every holder has, oldest first.
    /// </summary>
    public class ConversionRoomTests
    {
        private static readonly DateTime _made = new(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
        private static readonly ConversionConfiguration _defaults = new();

        private static ConversionRecord Ready(long bytes, DateTime finished, params DateTime?[] fetched)
        {
            var record = new ConversionRecord { Id = Guid.NewGuid(), State = ConversionState.Ready, Bytes = bytes, CreatedAt = finished.AddHours(-1), FinishedAt = finished };
            foreach (var at in fetched)
            {
                record.Holds.Add(new ConversionHold { UserId = Guid.NewGuid(), AskedAt = finished.AddHours(-1), FetchedAt = at });
            }

            record.LastFetchedAt = fetched.Where(at => at is not null).Max();
            return record;
        }

        /// <summary>A copy every holder has, but being sent right now, is not taken to make room; once the sending ends it may be.</summary>
        [Fact]
        public void ACopyBeingSentIsNotTakenToMakeRoom()
        {
            var sent = Ready(800, _made, _made.AddHours(1));
            sent.Sending = 1;
            var records = new List<ConversionRecord> { sent };

            Assert.False(ConversionRoom.Evictable(sent));
            Assert.Null(ConversionRoom.MakeRoom(records, 500, 1000));

            sent.Sending = 0;
            Assert.Equal(new[] { sent }, ConversionRoom.MakeRoom(records, 500, 1000));
        }

        [Fact]
        public void ACopyNobodyFetchedGoesSevenDaysAfterItWasMade()
        {
            Assert.Equal(_made.AddDays(7), ConversionRoom.ExpiresAt(Ready(10, _made, (DateTime?)null), _defaults));
        }

        [Fact]
        public void ACopyEveryHolderFetchedGoesFortyEightHoursAfterTheLastFetch()
        {
            var record = Ready(10, _made, _made.AddHours(1), _made.AddHours(30));

            Assert.Equal(_made.AddHours(30 + 48), ConversionRoom.ExpiresAt(record, _defaults));
        }

        /// <summary>One phone has it and another has not: the one still waiting keeps it to the seven days.</summary>
        [Fact]
        public void SomebodyStillWaitingKeepsItForTheirSevenDays()
        {
            var record = Ready(10, _made, _made.AddHours(1), null);

            Assert.Equal(_made.AddDays(7), ConversionRoom.ExpiresAt(record, _defaults));
        }

        [Fact]
        public void AFetchLateInTheSevenDaysStillGetsItsFortyEightHours()
        {
            var record = Ready(10, _made, _made.AddDays(6.5), null);

            Assert.Equal(_made.AddDays(6.5).AddHours(48), ConversionRoom.ExpiresAt(record, _defaults));
        }

        [Fact]
        public void ACopyNobodyHoldsGoesAtOnce()
        {
            Assert.Equal(_made, ConversionRoom.ExpiresAt(Ready(10, _made), _defaults));
        }

        [Fact]
        public void TheKeepingTimesAreTheConfigurations()
        {
            var configuration = new ConversionConfiguration { FetchedKeepHours = 2, UnfetchedKeepDays = 1 };

            Assert.Equal(_made.AddHours(3), ConversionRoom.ExpiresAt(Ready(10, _made, _made.AddHours(1)), configuration));
            Assert.Equal(_made.AddDays(1), ConversionRoom.ExpiresAt(Ready(10, _made, (DateTime?)null), configuration));
        }

        [Fact]
        public void AFailedCopyIsRememberedForADay()
        {
            var failed = new ConversionRecord { State = ConversionState.Failed, CreatedAt = _made, FinishedAt = _made };

            Assert.Equal(_made.AddDays(1), ConversionRoom.ExpiresAt(failed, _defaults));
        }

        [Fact]
        public void ACopyWaitingOrBeingMadeHasNoKeepingTime()
        {
            var waiting = new ConversionRecord { State = ConversionState.Queued, CreatedAt = _made };
            var running = new ConversionRecord { State = ConversionState.Converting, CreatedAt = _made };

            Assert.Null(ConversionRoom.ExpiresAt(waiting, _defaults));
            Assert.Null(ConversionRoom.ExpiresAt(running, _defaults));
        }

        [Fact]
        public void CopiesBeingMadeCountAtTheirEstimate()
        {
            var records = new[]
            {
                Ready(100, _made),
                new ConversionRecord { State = ConversionState.Queued, EstimatedBytes = 40 },
                new ConversionRecord { State = ConversionState.Converting, EstimatedBytes = 30, Bytes = 35 },
                new ConversionRecord { State = ConversionState.Failed, EstimatedBytes = 1000 },
            };

            Assert.Equal(100 + 40 + 35, ConversionRoom.Used(records));
        }

        [Fact]
        public void ACopyThatFitsTakesNothing()
        {
            Assert.Empty(ConversionRoom.MakeRoom(new[] { Ready(100, _made, _made) }, 50, 200)!);
        }

        /// <summary>Over the cap: the copies every holder has fetched go, the one finished longest ago first, and only as many as needed.</summary>
        [Fact]
        public void RoomIsMadeFromFetchedCopiesOldestFirst()
        {
            var oldest = Ready(100, _made, _made.AddHours(1));
            var middle = Ready(100, _made.AddHours(2), _made.AddHours(3));
            var newest = Ready(100, _made.AddHours(4), _made.AddHours(5));

            var taken = ConversionRoom.MakeRoom(new[] { newest, oldest, middle }, 250, 350);

            Assert.Equal(new[] { oldest, middle }, taken);
        }

        [Fact]
        public void ACopySomebodyHasNotFetchedIsNeverTaken()
        {
            var waitingFor = Ready(100, _made, (DateTime?)null);
            var halfFetched = Ready(100, _made, _made.AddHours(1), null);
            var fetched = Ready(100, _made.AddHours(2), _made.AddHours(3));

            Assert.Equal(new[] { fetched }, ConversionRoom.MakeRoom(new[] { waitingFor, halfFetched, fetched }, 100, 300));
            Assert.False(ConversionRoom.Evictable(waitingFor));
            Assert.False(ConversionRoom.Evictable(halfFetched));
        }

        [Fact]
        public void WhenNothingCanBeTakenThereIsNoRoom()
        {
            var records = new List<ConversionRecord> { Ready(100, _made, (DateTime?)null), new() { State = ConversionState.Queued, EstimatedBytes = 100 } };

            Assert.Null(ConversionRoom.MakeRoom(records, 100, 250));
        }

        [Fact]
        public void TheConfigurationRefusesValuesOutOfRange()
        {
            Assert.Null(new ConversionConfiguration { Folder = "/media/.echofin-conversions" }.Problem());
            Assert.Null(new ConversionConfiguration().Problem());
            Assert.Equal("Folder must be a full path, or empty for no smaller copies.", new ConversionConfiguration { Folder = "copies" }.Problem());
            Assert.Equal("CapGigabytes must be from 1 to 10000.", new ConversionConfiguration { CapGigabytes = 0 }.Problem());
            Assert.Equal("FetchedKeepHours must be from 1 to 720.", new ConversionConfiguration { FetchedKeepHours = 0 }.Problem());
            Assert.Equal("UnfetchedKeepDays must be from 1 to 90.", new ConversionConfiguration { UnfetchedKeepDays = 91 }.Problem());
            Assert.Equal(string.Empty, new ConversionConfiguration { Folder = "relative/copies" }.Bounded().Folder);
            Assert.Equal(10000, new ConversionConfiguration { CapGigabytes = 99999 }.Bounded().CapGigabytes);
        }

        /// <summary>The copies' folder is never inside a library, nor a library inside it: no scan ever lists a copy.</summary>
        [Theory]
        [InlineData("/media/.echofin-conversions", true)]
        [InlineData("/media/TV shows/.echofin-conversions", false)]
        [InlineData("/media/TV shows", false)]
        [InlineData("/media", false)]
        [InlineData("/media/movies2", true)]
        [InlineData("/media/movies/../.copies", true)]
        public void TheCopiesFolderIsApartFromEveryLibrary(string folder, bool fine)
        {
            var libraries = new[] { "/media/books", "/media/movies", "/media/TV shows", "/graphic" };

            Assert.Equal(fine, ConversionFolders.Problem(folder, libraries) is null);
        }
    }
}
