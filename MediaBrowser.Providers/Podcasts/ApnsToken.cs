using System;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MediaBrowser.Providers.Podcasts
{
    /// <summary>
    /// The signed token (ES256 JWT) that proves the server to Apple's push service, made once and reused.
    /// </summary>
    /// <remarks>
    /// Apple refuses a token older than an hour, and one replaced more often than
    /// every 20 minutes (TooManyProviderTokenUpdates). So a token is used for
    /// <see cref="Lifetime"/>, and one Apple refuses is replaced early only when it
    /// is at least <see cref="ShortestLife"/> old. Never logged.
    /// </remarks>
    public sealed class ApnsToken : IDisposable
    {
        /// <summary>
        /// How long a token is used before a new one is made.
        /// </summary>
        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(50);

        /// <summary>
        /// The youngest a token can be and still be replaced.
        /// </summary>
        public static readonly TimeSpan ShortestLife = TimeSpan.FromMinutes(20);

        private readonly ECDsa _key;
        private readonly string _keyId;
        private readonly string _teamId;
        private readonly object _lock = new();
        private string? _token;
        private DateTime _issuedAt;

        /// <summary>
        /// Initializes a new instance of the <see cref="ApnsToken"/> class.
        /// </summary>
        /// <param name="key">The P-256 private key; this instance owns it.</param>
        /// <param name="keyId">The key's id.</param>
        /// <param name="teamId">The team's id.</param>
        public ApnsToken(ECDsa key, string keyId, string teamId)
        {
            ArgumentNullException.ThrowIfNull(key);

            _key = key;
            _keyId = keyId;
            _teamId = teamId;
        }

        /// <summary>
        /// Gets when the token in use was made; <see cref="DateTime.MinValue"/> before the first.
        /// </summary>
        public DateTime IssuedAt
        {
            get
            {
                lock (_lock)
                {
                    return _token is null ? DateTime.MinValue : _issuedAt;
                }
            }
        }

        /// <summary>
        /// Reads a key in the form Apple gives it (a .p8 file: PKCS#8, PEM).
        /// </summary>
        /// <param name="pem">The file's text.</param>
        /// <param name="keyId">The key's id.</param>
        /// <param name="teamId">The team's id.</param>
        /// <returns>The token maker.</returns>
        /// <exception cref="ArgumentException">The text is not a P-256 private key. The message never quotes it.</exception>
        public static ApnsToken FromPem(string pem, string keyId, string teamId)
        {
            var key = ECDsa.Create();
            try
            {
                key.ImportFromPem(pem);
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException)
            {
                key.Dispose();
                throw new ArgumentException("The push key is not a private key in PEM form.", nameof(pem));
            }

            if (key.KeySize != 256)
            {
                key.Dispose();
                throw new ArgumentException("The push key is not a P-256 key, which ES256 needs.", nameof(pem));
            }

            return new ApnsToken(key, keyId, teamId);
        }

        /// <summary>
        /// The token to send now: the one in use, or a new one when it is old.
        /// </summary>
        /// <param name="now">The moment.</param>
        /// <returns>The token.</returns>
        public string Current(DateTime now)
        {
            lock (_lock)
            {
                if (_token is null || now - _issuedAt >= Lifetime || now < _issuedAt)
                {
                    Issue(now);
                }

                return _token!;
            }
        }

        /// <summary>
        /// Replaces a token Apple refused, if it may be replaced yet.
        /// </summary>
        /// <param name="refused">The token Apple refused.</param>
        /// <param name="now">The moment.</param>
        /// <returns>True when a different token is now in use (made now, or by another sender already); false when the refused one is too young to replace.</returns>
        public bool Renew(string refused, DateTime now)
        {
            lock (_lock)
            {
                if (!string.Equals(_token, refused, StringComparison.Ordinal))
                {
                    return _token is not null;
                }

                if (now - _issuedAt < ShortestLife)
                {
                    return false;
                }

                Issue(now);
                return true;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _key.Dispose();
        }

        private static byte[] Json(Action<Utf8JsonWriter> properties)
        {
            using var buffer = new System.IO.MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                properties(writer);
                writer.WriteEndObject();
            }

            return buffer.ToArray();
        }

        private void Issue(DateTime now)
        {
            var header = Base64Url.EncodeToString(Json(writer =>
            {
                writer.WriteString("alg", "ES256");
                writer.WriteString("kid", _keyId);
            }));
            var claims = Base64Url.EncodeToString(Json(writer =>
            {
                writer.WriteString("iss", _teamId);
                writer.WriteNumber("iat", new DateTimeOffset(DateTime.SpecifyKind(now, DateTimeKind.Utc)).ToUnixTimeSeconds());
            }));
            var signed = header + "." + claims;

            // .NET signs ECDSA as r||s (IEEE P1363), which is what a JWT carries.
            var signature = _key.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256);
            _token = signed + "." + Base64Url.EncodeToString(signature);
            _issuedAt = now;
        }
    }
}
