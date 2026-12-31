using System;
using System.Linq;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// Where Apple's push service is and how the server proves who it is to it, read from the environment.
    /// </summary>
    /// <remarks>
    /// The key is a file mounted read-only into the container, named by
    /// <see cref="KeyPathVariable"/>; nothing logs it or the tokens made from it.
    /// <see cref="TestEndpointVariable"/> is for a rehearsal only: every notification
    /// goes to that address instead of Apple's, so a rehearsal never reaches a phone.
    /// </remarks>
    public sealed class ApnsSettings
    {
        /// <summary>
        /// The variable naming the .p8 key file.
        /// </summary>
        public const string KeyPathVariable = "JELLYFIN_APNS_KEY_PATH";

        /// <summary>
        /// The variable holding the key's id (10 characters, from Apple's developer site).
        /// </summary>
        public const string KeyIdVariable = "JELLYFIN_APNS_KEY_ID";

        /// <summary>
        /// The variable holding the developer team's id (10 characters).
        /// </summary>
        public const string TeamIdVariable = "JELLYFIN_APNS_TEAM_ID";

        /// <summary>
        /// The variable holding the app's bundle id, the notifications' topic; <see cref="DefaultTopic"/> when unset.
        /// </summary>
        public const string TopicVariable = "JELLYFIN_APNS_TOPIC";

        /// <summary>
        /// The variable that sends every notification to a stand-in for Apple instead (rehearsals only).
        /// </summary>
        public const string TestEndpointVariable = "JELLYFIN_APNS_TEST_ENDPOINT";

        /// <summary>
        /// The topic when none is set: EchoFin's bundle id.
        /// </summary>
        public const string DefaultTopic = "ca.cobd.echofin";

        /// <summary>
        /// Apple's host for apps from TestFlight and the App Store.
        /// </summary>
        public static readonly Uri Production = new("https://api.push.apple.com");

        /// <summary>
        /// Apple's host for development builds.
        /// </summary>
        public static readonly Uri Sandbox = new("https://api.sandbox.push.apple.com");

        /// <summary>
        /// Gets the key file's path, or null.
        /// </summary>
        public string? KeyPath { get; init; }

        /// <summary>
        /// Gets the key's id, or null.
        /// </summary>
        public string? KeyId { get; init; }

        /// <summary>
        /// Gets the team's id, or null.
        /// </summary>
        public string? TeamId { get; init; }

        /// <summary>
        /// Gets the topic.
        /// </summary>
        public string Topic { get; init; } = DefaultTopic;

        /// <summary>
        /// Gets the stand-in every notification goes to instead of Apple, or null.
        /// </summary>
        public Uri? TestEndpoint { get; init; }

        /// <summary>
        /// Gets what is missing or wrong, in a sentence; null when notifications can be sent.
        /// </summary>
        public string? Problem
        {
            get
            {
                if (string.IsNullOrWhiteSpace(KeyPath) || string.IsNullOrWhiteSpace(KeyId) || string.IsNullOrWhiteSpace(TeamId))
                {
                    return "set " + KeyPathVariable + ", " + KeyIdVariable + " and " + TeamIdVariable + " to send them";
                }

                if (!IsAppleId(KeyId) || !IsAppleId(TeamId))
                {
                    return KeyIdVariable + " and " + TeamIdVariable + " must each be 10 letters and digits";
                }

                return string.IsNullOrWhiteSpace(Topic) ? TopicVariable + " is empty" : null;
            }
        }

        /// <summary>
        /// Reads the settings.
        /// </summary>
        /// <param name="read">Reads one environment variable; null when it is not set.</param>
        /// <returns>The settings.</returns>
        public static ApnsSettings FromEnvironment(Func<string, string?> read)
        {
            ArgumentNullException.ThrowIfNull(read);

            string? Value(string name) => read(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
            var test = Value(TestEndpointVariable);
            return new ApnsSettings
            {
                KeyPath = Value(KeyPathVariable),
                KeyId = Value(KeyIdVariable),
                TeamId = Value(TeamIdVariable),
                Topic = Value(TopicVariable) ?? DefaultTopic,
                TestEndpoint = test is not null
                    && Uri.TryCreate(test, UriKind.Absolute, out var endpoint)
                    && (endpoint.Scheme == Uri.UriSchemeHttp || endpoint.Scheme == Uri.UriSchemeHttps)
                    ? endpoint
                    : null,
            };
        }

        /// <summary>
        /// Whether a device's environment is Apple's sandbox.
        /// </summary>
        /// <param name="environment">"production" or "sandbox".</param>
        /// <returns>True for the sandbox.</returns>
        public static bool IsSandbox(string? environment) => string.Equals(environment, "sandbox", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The host a device's notifications go to.
        /// </summary>
        /// <param name="environment">The device's environment.</param>
        /// <returns>Apple's production or sandbox host, or the stand-in when one is set.</returns>
        public Uri HostFor(string? environment) => TestEndpoint ?? (IsSandbox(environment) ? Sandbox : Production);

        private static bool IsAppleId(string? id) => id is { Length: 10 } && id.All(char.IsAsciiLetterOrDigit);
    }
}
