using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Conversions;
using MediaBrowser.Model.Conversions;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// How long a smaller copy is kept, and which go to make room: the cap and expiry rules, with no clock or disk of
    /// their own, so they can be tested alone.
    /// </summary>
    /// <remarks>
    /// A copy goes FetchedKeepHours after a phone last fetched all of it, or UnfetchedKeepDays after it was made while
    /// somebody who asked has not fetched it yet (whichever is later); a copy nobody holds any more goes at once. To make
    /// room, only copies every holder has fetched are taken, the one finished longest ago first. Copies being made or
    /// waiting count at their estimated size.
    /// </remarks>
    public static class ConversionRoom
    {
        /// <summary>
        /// How long a failed copy's record is kept, so the phone that asked can still read why.
        /// </summary>
        public static readonly TimeSpan FailedKeptFor = TimeSpan.FromHours(24);

        /// <summary>
        /// When a copy goes.
        /// </summary>
        /// <param name="record">The copy.</param>
        /// <param name="configuration">The keeping times.</param>
        /// <returns>When it goes; null for one still waiting or being made, which goes only when nobody holds it.</returns>
        public static DateTime? ExpiresAt(ConversionRecord record, ConversionConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(record);
            ArgumentNullException.ThrowIfNull(configuration);

            var finished = record.FinishedAt ?? record.CreatedAt;
            switch (record.State)
            {
                case ConversionState.Failed:
                    return finished + FailedKeptFor;
                case ConversionState.Ready:
                    break;
                default:
                    return null;
            }

            if (record.Holds.Count == 0)
            {
                return finished;
            }

            DateTime? afterFetch = record.LastFetchedAt is { } fetched ? fetched.AddHours(configuration.FetchedKeepHours) : null;
            var someoneWaiting = record.Holds.Any(hold => hold.FetchedAt is null);
            if (!someoneWaiting)
            {
                return afterFetch ?? finished;
            }

            var unfetched = finished.AddDays(configuration.UnfetchedKeepDays);
            return afterFetch is { } later && later > unfetched ? later : unfetched;
        }

        /// <summary>
        /// Whether a copy may be taken to make room for another: it is finished, every phone that asked for it has it, and
        /// nobody is being sent it right now.
        /// </summary>
        /// <param name="record">The copy.</param>
        /// <returns>True when it may go.</returns>
        public static bool Evictable(ConversionRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);

            return record.State == ConversionState.Ready && record.Sending == 0 && record.Holds.All(hold => hold.FetchedAt is not null);
        }

        /// <summary>
        /// How many bytes the copies take: finished ones at their size, the rest at their estimate (or what is written so
        /// far, if more).
        /// </summary>
        /// <param name="records">The copies.</param>
        /// <returns>The bytes.</returns>
        public static long Used(IEnumerable<ConversionRecord> records)
        {
            ArgumentNullException.ThrowIfNull(records);

            return records.Sum(record => record.State switch
            {
                ConversionState.Ready => record.Bytes ?? 0,
                ConversionState.Queued or ConversionState.Converting => Math.Max(record.EstimatedBytes, record.Bytes ?? 0),
                _ => 0,
            });
        }

        /// <summary>
        /// The copies to take so another of the given size fits under the cap.
        /// </summary>
        /// <param name="records">The copies.</param>
        /// <param name="needed">The new copy's estimated size.</param>
        /// <param name="capBytes">The cap.</param>
        /// <returns>The copies to take (none when it fits already), or null when it cannot fit even with every evictable copy taken.</returns>
        public static IReadOnlyList<ConversionRecord>? MakeRoom(IReadOnlyCollection<ConversionRecord> records, long needed, long capBytes)
        {
            ArgumentNullException.ThrowIfNull(records);

            var used = Used(records);
            var taken = new List<ConversionRecord>();
            foreach (var candidate in records.Where(Evictable).OrderBy(record => record.FinishedAt ?? record.CreatedAt).ThenBy(record => record.Id))
            {
                if (used + needed <= capBytes)
                {
                    break;
                }

                taken.Add(candidate);
                used -= candidate.Bytes ?? 0;
            }

            return used + needed <= capBytes ? taken : null;
        }
    }
}
