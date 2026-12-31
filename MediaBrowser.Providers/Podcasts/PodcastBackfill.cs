using System;
using System.Globalization;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// How much of a podcast's back catalogue an order asks for, as stored: "all", "latest:N", "first:N", or nothing.
    /// </summary>
    public sealed class PodcastBackfill
    {
        /// <summary>
        /// The word for the whole back catalogue.
        /// </summary>
        public const string AllWord = "all";

        /// <summary>
        /// The word for the newest few, followed by a colon and how many.
        /// </summary>
        public const string LatestWord = "latest";

        /// <summary>
        /// The word for the oldest few, followed by a colon and how many.
        /// </summary>
        public const string FirstWord = "first";

        /// <summary>
        /// How many "latest" means when no number follows it.
        /// </summary>
        public const int DefaultLatestCount = 5;

        /// <summary>
        /// The most "latest" may ask for; beyond that it is "all".
        /// </summary>
        public const int MostLatest = 500;

        /// <summary>
        /// No back catalogue at all.
        /// </summary>
        public static readonly PodcastBackfill None = new(PodcastBackfillKind.None, 0);

        private PodcastBackfill(PodcastBackfillKind kind, int count)
        {
            Kind = kind;
            Count = count;
        }

        /// <summary>
        /// Gets what is asked for.
        /// </summary>
        public PodcastBackfillKind Kind { get; }

        /// <summary>
        /// Gets how many, when the newest or oldest few are asked for.
        /// </summary>
        public int Count { get; }

        /// <summary>
        /// What a show added without a choice of episodes starts with, as podcast players do: the latest episode,
        /// or for a serial story, meant to be heard from the start, the first.
        /// </summary>
        /// <param name="serial">Whether the feed calls itself serial.</param>
        /// <returns>The order.</returns>
        public static PodcastBackfill FirstDownload(bool serial)
        {
            return serial
                ? new PodcastBackfill(PodcastBackfillKind.First, 1)
                : new PodcastBackfill(PodcastBackfillKind.Latest, 1);
        }

        /// <summary>
        /// Reads an order as stored or as a client sent it.
        /// </summary>
        /// <param name="text">"all", "latest", "latest:N", "first", "first:N", "new", or nothing.</param>
        /// <returns>The order.</returns>
        /// <exception cref="ArgumentException">The text is none of those.</exception>
        public static PodcastBackfill Parse(string? text)
        {
            if (TryParse(text, out var backfill))
            {
                return backfill;
            }

            throw new ArgumentException("\"" + text + "\" is not a choice of episodes; say \"all\", \"latest:5\", \"first:1\" or \"new\".", nameof(text));
        }

        /// <summary>
        /// Reads an order, saying whether it could be read.
        /// </summary>
        /// <param name="text">"all", "latest", "latest:N", "first", "first:N", "new", or nothing.</param>
        /// <param name="backfill">The order; <see cref="None"/> when the text could not be read.</param>
        /// <returns>Whether the text was an order.</returns>
        public static bool TryParse(string? text, out PodcastBackfill backfill)
        {
            backfill = None;
            var word = (text ?? string.Empty).Trim().ToLowerInvariant();
            if (word.Length == 0 || word == "new" || word == "none")
            {
                return true;
            }

            if (word == AllWord)
            {
                backfill = new PodcastBackfill(PodcastBackfillKind.All, 0);
                return true;
            }

            if (word == LatestWord)
            {
                backfill = new PodcastBackfill(PodcastBackfillKind.Latest, DefaultLatestCount);
                return true;
            }

            if (word.StartsWith(LatestWord + ":", StringComparison.Ordinal)
                && int.TryParse(word.AsSpan(LatestWord.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                && count > 0)
            {
                backfill = count > MostLatest
                    ? new PodcastBackfill(PodcastBackfillKind.All, 0)
                    : new PodcastBackfill(PodcastBackfillKind.Latest, count);
                return true;
            }

            if (word == FirstWord)
            {
                backfill = new PodcastBackfill(PodcastBackfillKind.First, 1);
                return true;
            }

            if (word.StartsWith(FirstWord + ":", StringComparison.Ordinal)
                && int.TryParse(word.AsSpan(FirstWord.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var first)
                && first > 0)
            {
                backfill = first > MostLatest
                    ? new PodcastBackfill(PodcastBackfillKind.All, 0)
                    : new PodcastBackfill(PodcastBackfillKind.First, first);
                return true;
            }

            return false;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Kind switch
            {
                PodcastBackfillKind.All => AllWord,
                PodcastBackfillKind.Latest => LatestWord + ":" + Count.ToString(CultureInfo.InvariantCulture),
                PodcastBackfillKind.First => FirstWord + ":" + Count.ToString(CultureInfo.InvariantCulture),
                _ => string.Empty,
            };
        }
    }
}
