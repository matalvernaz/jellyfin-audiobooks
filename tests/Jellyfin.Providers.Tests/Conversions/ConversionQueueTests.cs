using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Providers.Conversions;
using Xunit;

namespace Jellyfin.Providers.Tests.Conversions
{
    /// <summary>
    /// Whose copy is made next: first come first served, taking turns between people, so a season asked for by one
    /// person does not hold up everyone else's single episode.
    /// </summary>
    public class ConversionQueueTests
    {
        private static readonly DateTime _start = new(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
        private static readonly Guid _alice = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        private static readonly Guid _bob = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        private static readonly Guid _carol = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

        private static ConversionRecord Waiting(string name, params (Guid User, int Minute)[] holds)
        {
            var record = new ConversionRecord { Id = Guid.NewGuid(), Name = name, State = ConversionState.Queued, CreatedAt = _start.AddMinutes(holds.Min(hold => hold.Minute)) };
            record.Holds.AddRange(holds.Select(hold => new ConversionHold { UserId = hold.User, AskedAt = _start.AddMinutes(hold.Minute) }));
            return record;
        }

        private static IEnumerable<string> Names(IEnumerable<ConversionRecord> records) => records.Select(record => record.Name);

        [Fact]
        public void OnePersonsCopiesAreMadeInTheOrderAsked()
        {
            var records = new[] { Waiting("third", (_alice, 3)), Waiting("first", (_alice, 1)), Waiting("second", (_alice, 2)) };

            Assert.Equal(new[] { "first", "second", "third" }, Names(ConversionQueue.Order(records, new Dictionary<Guid, long>(), 0)));
        }

        /// <summary>Alice asks for a season, Bob for one episode after her: Bob's is made second, not sixth.</summary>
        [Fact]
        public void PeopleTakeTurns()
        {
            var records = Enumerable.Range(1, 5).Select(episode => Waiting("alice " + episode, (_alice, episode))).Append(Waiting("bob 1", (_bob, 10))).ToList();

            Assert.Equal(new[] { "alice 1", "bob 1", "alice 2", "alice 3", "alice 4", "alice 5" }, Names(ConversionQueue.Order(records, new Dictionary<Guid, long>(), 0)));
        }

        [Fact]
        public void WhoeverHadTheLongestWaitSinceTheirLastTurnGoesFirst()
        {
            var records = new[] { Waiting("alice", (_alice, 1)), Waiting("bob", (_bob, 2)) };

            // Alice's copy was asked for first, but she had the last turn.
            var next = ConversionQueue.Next(records, new Dictionary<Guid, long> { [_alice] = 7, [_bob] = 3 });

            Assert.Equal(("bob", _bob), (next!.Value.Record.Name, next.Value.UserId));
        }

        [Fact]
        public void SomebodyWhoNeverHadATurnGoesBeforeSomebodyWhoHad()
        {
            var records = new[] { Waiting("alice", (_alice, 1)), Waiting("carol", (_carol, 5)) };

            var next = ConversionQueue.Next(records, new Dictionary<Guid, long> { [_alice] = 1 });

            Assert.Equal("carol", next!.Value.Record.Name);
        }

        /// <summary>A copy two people wait for is in each one's line: it is made at the first of their turns.</summary>
        [Fact]
        public void ACopyTwoPeopleWaitForIsMadeAtTheFirstOfTheirTurns()
        {
            var shared = Waiting("shared", (_alice, 5), (_bob, 1));
            var records = new[] { Waiting("alice first", (_alice, 0)), shared, Waiting("bob later", (_bob, 2)) };

            Assert.Equal(new[] { "alice first", "shared", "bob later" }, Names(ConversionQueue.Order(records, new Dictionary<Guid, long>(), 0)));
        }

        [Fact]
        public void OnlyWaitingCopiesAreMade()
        {
            var made = Waiting("made", (_alice, 0));
            made.State = ConversionState.Ready;
            var failed = Waiting("failed", (_alice, 1));
            failed.State = ConversionState.Failed;
            var running = Waiting("running", (_alice, 2));
            running.State = ConversionState.Converting;

            Assert.Null(ConversionQueue.Next(new[] { made, failed, running }, new Dictionary<Guid, long>()));
            Assert.Empty(ConversionQueue.Order(new[] { made, failed, running }, new Dictionary<Guid, long>(), 0));
        }
    }
}
