using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Podcasts;
using MediaBrowser.Model.Conversions;
using MediaBrowser.Model.Podcasts;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Which episodes a fetch pass brought are worth a notification, and what the notification says.
    /// </summary>
    /// <remarks>
    /// Only what following the feed brought (an entry released after the newest the
    /// folder had, <see cref="PodcastFetchDecision.New"/>) and released within
    /// <see cref="Recent"/> of the pass. A new entry one listener asked for before the
    /// pass found it is announced all the same: everyone else is waiting for it as
    /// much. Never the back catalogue, never an old entry somebody asked for by name,
    /// never an entry an administrator mapped to a file of its own, never what a
    /// library scan found: only what the pass downloaded is offered here at all.
    /// One notification per show per pass, however many episodes it brought.
    /// </remarks>
    public static partial class PodcastPushPlan
    {
        /// <summary>
        /// The longest title or body a notification carries, in characters.
        /// </summary>
        public const int LongestText = 200;

        /// <summary>
        /// The largest notification Apple takes, in bytes of its JSON.
        /// </summary>
        public const int LargestPayload = 4096;

        /// <summary>
        /// The title of a test notification.
        /// </summary>
        public const string TestTitle = "EchoFin";

        /// <summary>
        /// The text of a test notification.
        /// </summary>
        public const string TestBody = "Test notification from your server";

        /// <summary>
        /// The longest title a notice from another service carries, in characters.
        /// </summary>
        public const int LongestNoticeTitle = 120;

        /// <summary>
        /// The longest text a notice from another service carries, in characters.
        /// </summary>
        public const int LongestNoticeBody = 600;

        /// <summary>
        /// The most pairs of data a notice carries.
        /// </summary>
        public const int MostNoticeData = 8;

        /// <summary>
        /// The longest value of a notice's data, in characters.
        /// </summary>
        public const int LongestNoticeValue = 200;

        /// <summary>
        /// The most bytes a notice's data takes in all. The texts are cut to fit the rest, and the data is not, so this
        /// leaves the title and text room under <see cref="LargestPayload"/>.
        /// </summary>
        public const int LargestNoticeData = 2048;

        /// <summary>
        /// How recent an episode must be to be announced.
        /// </summary>
        public static readonly TimeSpan Recent = TimeSpan.FromDays(14);

        /// <summary>
        /// The keys of a payload a notice's data may not name: the app reads them as an episode's, or Apple as its own.
        /// </summary>
        private static readonly HashSet<string> _reservedKeys = new(StringComparer.OrdinalIgnoreCase) { "aps", "serverId", "kind", "itemId", "podcastId" };

        private static readonly JsonWriterOptions _json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>
        /// The entries of a pass's downloads that listeners are told about.
        /// </summary>
        /// <param name="fetched">The entries the pass downloaded.</param>
        /// <param name="newEntries">The entries new since the folder was last followed (<see cref="PodcastFetchDecision.New"/>).</param>
        /// <param name="heldBy">The ids of entries an administrator mapped to files of their own; null for none.</param>
        /// <param name="now">The moment of the pass.</param>
        /// <returns>The entries to announce, newest first.</returns>
        public static IReadOnlyList<PodcastFeedEpisode> Announceable(IEnumerable<PodcastFeedEpisode> fetched, IReadOnlySet<PodcastFeedEpisode> newEntries, IEnumerable<string>? heldBy, DateTime now)
        {
            ArgumentNullException.ThrowIfNull(fetched);
            ArgumentNullException.ThrowIfNull(newEntries);

            var mapped = new HashSet<string>(heldBy ?? Array.Empty<string>(), StringComparer.Ordinal);
            return fetched
                .Where(newEntries.Contains)
                .Where(entry => entry.PublishedAt is { } published && published >= now - Recent)
                .Where(entry => entry.Key is not { } key || !mapped.Contains(key))
                .OrderByDescending(entry => entry.PublishedAt)
                .ToList();
        }

        /// <summary>
        /// The newest of the episodes: the one a notification opens.
        /// </summary>
        /// <param name="episodes">The episodes, at least one.</param>
        /// <returns>The newest; of two released together, the later in the list.</returns>
        public static PodcastNewEpisode Newest(IReadOnlyList<PodcastNewEpisode> episodes)
        {
            ArgumentNullException.ThrowIfNull(episodes);

            var newest = episodes[0];
            foreach (var episode in episodes)
            {
                if (episode.PublishedAt >= newest.PublishedAt)
                {
                    newest = episode;
                }
            }

            return newest;
        }

        /// <summary>
        /// What a notification about the episodes says under the show's name.
        /// </summary>
        /// <param name="episodes">The episodes, at least one.</param>
        /// <returns>The episode's name; for several, how many and the newest's name.</returns>
        public static string Body(IReadOnlyList<PodcastNewEpisode> episodes) => BodyCut(episodes, LongestText);

        /// <summary>
        /// The notification about a show's new episodes, as Apple's JSON (see the EchoFin push contract).
        /// </summary>
        /// <param name="podcastName">The show's name.</param>
        /// <param name="podcastId">The show's library item.</param>
        /// <param name="episodes">The new episodes, at least one.</param>
        /// <param name="serverId">This server's id, so the app picks the right account.</param>
        /// <returns>The payload.</returns>
        public static string Payload(string podcastName, Guid podcastId, IReadOnlyList<PodcastNewEpisode> episodes, string serverId)
        {
            var podcast = podcastId.ToString("N", CultureInfo.InvariantCulture);

            // Characters are not bytes: a name of 199 emoji is 200 characters and several
            // kilobytes once written out, and Apple refuses past 4 KB, so the texts are cut
            // shorter until the whole fits (review 2026-10-29).
            for (var longest = LongestText; ; longest /= 2)
            {
                var payload = Write(writer =>
                {
                    writer.WriteStartObject("aps");
                    writer.WriteStartObject("alert");
                    writer.WriteString("title", Shorten(podcastName, longest));
                    writer.WriteString("body", BodyCut(episodes, longest));
                    writer.WriteEndObject();
                    writer.WriteString("sound", "default");
                    writer.WriteString("thread-id", podcast);
                    writer.WriteEndObject();
                    writer.WriteString("itemId", Newest(episodes).ItemId.ToString("N", CultureInfo.InvariantCulture));
                    writer.WriteString("podcastId", podcast);
                    writer.WriteString("serverId", serverId);
                });
                if (Encoding.UTF8.GetByteCount(payload) <= LargestPayload || longest <= 1)
                {
                    return payload;
                }
            }
        }

        /// <summary>
        /// The test notification, as Apple's JSON.
        /// </summary>
        /// <param name="serverId">This server's id.</param>
        /// <returns>The payload.</returns>
        public static string TestPayload(string serverId)
        {
            return Write(writer =>
            {
                writer.WriteStartObject("aps");
                writer.WriteStartObject("alert");
                writer.WriteString("title", TestTitle);
                writer.WriteString("body", TestBody);
                writer.WriteEndObject();
                writer.WriteString("sound", "default");
                writer.WriteEndObject();
                writer.WriteString("serverId", serverId);
            });
        }

        /// <summary>
        /// Why a notice from another service is not one the server sends, or null when it is.
        /// </summary>
        /// <param name="notice">The notice.</param>
        /// <returns>The reason, in a sentence; null for a notice that can be sent.</returns>
        public static string? NoticeProblem(PushNotice? notice)
        {
            if (notice is null)
            {
                return "A notice needs a title, a text and a kind.";
            }

            if (string.IsNullOrWhiteSpace(notice.Title) || new StringInfo(notice.Title.Trim()).LengthInTextElements > LongestNoticeTitle)
            {
                return "A notice needs a title of at most " + LongestNoticeTitle.ToString(CultureInfo.InvariantCulture) + " characters.";
            }

            if (string.IsNullOrWhiteSpace(notice.Body) || new StringInfo(notice.Body.Trim()).LengthInTextElements > LongestNoticeBody)
            {
                return "A notice needs a text of at most " + LongestNoticeBody.ToString(CultureInfo.InvariantCulture) + " characters.";
            }

            if (!KindPattern().IsMatch(notice.Kind ?? string.Empty))
            {
                return "A notice's kind is lower-case letters and dashes, at most 32, starting with a letter.";
            }

            if (notice.ThreadId is { } thread && (string.IsNullOrWhiteSpace(thread) || thread.Length > 64))
            {
                return "A notice's thread is at most 64 characters, or left out.";
            }

            var data = notice.Data ?? new Dictionary<string, string>();
            if (data.Count > MostNoticeData)
            {
                return "A notice carries at most " + MostNoticeData.ToString(CultureInfo.InvariantCulture) + " pairs of data.";
            }

            foreach (var (key, value) in data)
            {
                if (!DataKeyPattern().IsMatch(key ?? string.Empty) || _reservedKeys.Contains(key!))
                {
                    return "A notice's data keys are letters only, at most 32, and not aps, serverId, kind, itemId or podcastId.";
                }

                if (value is null || value.Length > LongestNoticeValue)
                {
                    return "A notice's data values are text of at most " + LongestNoticeValue.ToString(CultureInfo.InvariantCulture) + " characters.";
                }
            }

            if (data.Sum(pair => Encoding.UTF8.GetByteCount(pair.Key) + Encoding.UTF8.GetByteCount(pair.Value)) > LargestNoticeData)
            {
                return "A notice's data is at most " + LargestNoticeData.ToString(CultureInfo.InvariantCulture) + " bytes in all.";
            }

            return null;
        }

        /// <summary>
        /// A notice from another service, as Apple's JSON (see the EchoFin request notices contract).
        /// </summary>
        /// <param name="notice">The notice, one <see cref="NoticeProblem"/> passed.</param>
        /// <param name="serverId">This server's id, so the app picks the right account.</param>
        /// <returns>The payload.</returns>
        public static string NoticePayload(PushNotice notice, string serverId)
        {
            ArgumentNullException.ThrowIfNull(notice);

            // Cut shorter until the whole fits, as an episode's notification is.
            for (var longest = LongestNoticeBody; ; longest /= 2)
            {
                var payload = Write(writer =>
                {
                    writer.WriteStartObject("aps");
                    writer.WriteStartObject("alert");
                    writer.WriteString("title", Shorten(notice.Title, Math.Min(longest, LongestNoticeTitle)));
                    writer.WriteString("body", Shorten(notice.Body, longest));
                    writer.WriteEndObject();
                    writer.WriteString("sound", "default");
                    writer.WriteString("thread-id", string.IsNullOrWhiteSpace(notice.ThreadId) ? notice.Kind : notice.ThreadId);
                    writer.WriteEndObject();
                    writer.WriteString("kind", notice.Kind);
                    writer.WriteString("serverId", serverId);
                    foreach (var (key, value) in notice.Data ?? new Dictionary<string, string>())
                    {
                        writer.WriteString(key, value);
                    }
                });
                if (Encoding.UTF8.GetByteCount(payload) <= LargestPayload || longest <= 1)
                {
                    return payload;
                }
            }
        }

        /// <summary>
        /// One of the server's own notices about the library, as Apple's JSON: the item a tap opens and the server, and no
        /// kind, so the app opens it as it opens a new episode (the notifications plan, 2026-10-31).
        /// </summary>
        /// <param name="notice">The notice.</param>
        /// <param name="serverId">This server's id, so the app picks the right account.</param>
        /// <returns>The payload.</returns>
        public static string ItemPayload(ItemNotice notice, string serverId)
        {
            ArgumentNullException.ThrowIfNull(notice);

            var item = notice.ItemId.ToString("N", CultureInfo.InvariantCulture);

            // Cut shorter until the whole fits, as an episode's notification is.
            for (var longest = LongestNoticeBody; ; longest /= 2)
            {
                var payload = Write(writer =>
                {
                    writer.WriteStartObject("aps");
                    writer.WriteStartObject("alert");
                    writer.WriteString("title", Shorten(notice.Title, Math.Min(longest, LongestNoticeTitle)));
                    writer.WriteString("body", Shorten(notice.Body, longest));
                    writer.WriteEndObject();
                    writer.WriteString("sound", "default");
                    writer.WriteString("thread-id", notice.ThreadId);
                    writer.WriteEndObject();
                    writer.WriteString("itemId", item);
                    writer.WriteString("serverId", serverId);
                });
                if (Encoding.UTF8.GetByteCount(payload) <= LargestPayload || longest <= 1)
                {
                    return payload;
                }
            }
        }

        /// <summary>
        /// The silent notification to the phone that asked for a smaller copy, as Apple's JSON: content-available and
        /// nothing to show, sound or badge (Apple's background notification), with which copy, its item, where it has
        /// got to (Ready or Failed) and the server, so the app can find its waiting download.
        /// </summary>
        /// <param name="notice">The copy, its item and its state.</param>
        /// <param name="serverId">This server's id, so the app picks the right account.</param>
        /// <returns>The payload.</returns>
        public static string ConversionPayload(ConversionNotice notice, string serverId)
        {
            ArgumentNullException.ThrowIfNull(notice);

            return Write(writer =>
            {
                writer.WriteStartObject("aps");
                writer.WriteNumber("content-available", 1);
                writer.WriteEndObject();
                writer.WriteString("conversionId", notice.ConversionId.ToString("N", CultureInfo.InvariantCulture));
                writer.WriteString("itemId", notice.ItemId.ToString("N", CultureInfo.InvariantCulture));
                writer.WriteString("state", notice.State.ToString());
                writer.WriteString("serverId", serverId);
            });
        }

        [GeneratedRegex("^[a-z][a-z-]{0,31}$")]
        private static partial Regex KindPattern();

        [GeneratedRegex("^[A-Za-z]{1,32}$")]
        private static partial Regex DataKeyPattern();

        private static string BodyCut(IReadOnlyList<PodcastNewEpisode> episodes, int longest)
        {
            ArgumentNullException.ThrowIfNull(episodes);

            var newest = Newest(episodes).Name;
            return Shorten(
                episodes.Count == 1
                    ? newest
                    : episodes.Count.ToString(CultureInfo.InvariantCulture) + " new episodes: " + newest,
                longest);
        }

        private static string Shorten(string? text, int longest)
        {
            var whole = (text ?? string.Empty).Trim();
            var info = new StringInfo(whole);
            if (info.LengthInTextElements <= longest)
            {
                return whole;
            }

            // Cut between characters a reader sees, never inside one, and say so with an ellipsis.
            return info.SubstringByTextElements(0, Math.Max(longest - 1, 0)).TrimEnd() + "\u2026";
        }

        private static string Write(Action<Utf8JsonWriter> properties)
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer, _json))
            {
                writer.WriteStartObject();
                properties(writer);
                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }
    }
}
