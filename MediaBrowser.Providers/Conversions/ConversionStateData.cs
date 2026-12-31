using System;
using System.Collections.Generic;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// What the smaller copies' file holds.
    /// </summary>
    public sealed class ConversionStateData
    {
        /// <summary>
        /// Gets the copies.
        /// </summary>
        public List<ConversionRecord> Conversions { get; init; } = new();

        /// <summary>
        /// Gets, for each user, the turn their last copy was started on (the fairness between users).
        /// </summary>
        public Dictionary<Guid, long> LastTurns { get; init; } = new();

        /// <summary>
        /// Gets or sets the last turn given out.
        /// </summary>
        public long Turn { get; set; }
    }
}
