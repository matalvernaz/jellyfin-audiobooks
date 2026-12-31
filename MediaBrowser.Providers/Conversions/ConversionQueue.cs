using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Conversions;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// Whose smaller copy is made next: one at a time, first come first served between the people waiting, taking turns,
    /// so one person asking for a whole season does not make everyone else wait for all of it.
    /// </summary>
    /// <remarks>
    /// The person whose last turn was longest ago (or who has never had one) goes next, with the copy they asked for
    /// first; a copy several people wait for is in each of their lists. Between two people who have never had a turn,
    /// whoever asked first goes first.
    /// </remarks>
    public static class ConversionQueue
    {
        /// <summary>
        /// The next copy to make, and whose turn it is.
        /// </summary>
        /// <param name="records">Every copy the server knows about.</param>
        /// <param name="lastTurns">For each user, the turn their last copy was started on.</param>
        /// <returns>The copy and the user whose turn it takes, or null when nothing waits.</returns>
        public static (ConversionRecord Record, Guid UserId)? Next(IEnumerable<ConversionRecord> records, IReadOnlyDictionary<Guid, long> lastTurns)
        {
            ArgumentNullException.ThrowIfNull(records);
            ArgumentNullException.ThrowIfNull(lastTurns);

            // Every hold on a waiting copy is a place in that user's own line.
            var places = records
                .Where(record => record.State == ConversionState.Queued)
                .SelectMany(record => record.Holds.Select(hold => (Record: record, Hold: hold)))
                .ToList();
            if (places.Count == 0)
            {
                return null;
            }

            // The sorts are stable, so asks made at the same moment keep the order they were recorded in.
            var next = places
                .GroupBy(place => place.Hold.UserId)
                .Select(line => (UserId: line.Key, First: line.OrderBy(place => place.Hold.AskedAt).ThenBy(place => place.Record.CreatedAt).First()))
                .OrderBy(line => lastTurns.TryGetValue(line.UserId, out var turn) ? turn : 0)
                .ThenBy(line => line.First.Hold.AskedAt)
                .First();
            return (next.First.Record, next.UserId);
        }

        /// <summary>
        /// Every waiting copy in the order they will be made, if nobody asks for anything else meanwhile.
        /// </summary>
        /// <param name="records">Every copy the server knows about.</param>
        /// <param name="lastTurns">For each user, the turn their last copy was started on.</param>
        /// <param name="turn">The last turn given out.</param>
        /// <returns>The waiting copies, next first.</returns>
        public static IReadOnlyList<ConversionRecord> Order(IEnumerable<ConversionRecord> records, IReadOnlyDictionary<Guid, long> lastTurns, long turn)
        {
            ArgumentNullException.ThrowIfNull(records);
            ArgumentNullException.ThrowIfNull(lastTurns);

            var waiting = records.Where(record => record.State == ConversionState.Queued).ToList();
            var turns = new Dictionary<Guid, long>(lastTurns);
            var order = new List<ConversionRecord>();
            while (Next(waiting, turns) is { } next)
            {
                order.Add(next.Record);
                waiting.Remove(next.Record);
                turn++;
                turns[next.UserId] = turn;
            }

            return order;
        }
    }
}
