using System;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaBrowser.Providers.Podcasts;
using Xunit;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>
    /// The server's token for Apple: an ES256 JWT, made once and reused for 50 minutes, replaced early only when Apple
    /// refuses it and it is at least 20 minutes old (Apple refuses tokens older than 60 and replacements more often than 20).
    /// </summary>
    public class ApnsTokenTests
    {
        private const string KeyId = "KEYID12345";

        private const string TeamId = "TEAMID1234";

        private static readonly DateTime _now = new(2026, 10, 9, 12, 0, 0, DateTimeKind.Utc);

        private static (ApnsToken Token, ECDsa Public) Make()
        {
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var verifier = ECDsa.Create(key.ExportParameters(false));
            return (ApnsToken.FromPem(key.ExportPkcs8PrivateKeyPem(), KeyId, TeamId), verifier);
        }

        private static JsonElement Part(string jwt, int index) => JsonDocument.Parse(Base64Url.DecodeFromChars(jwt.Split('.')[index])).RootElement;

        [Fact]
        public void TheTokenIsAnEs256JwtAppleCanVerify()
        {
            var (token, verifier) = Make();
            using (token)
            using (verifier)
            {
                var jwt = token.Current(_now);
                var parts = jwt.Split('.');

                Assert.Equal(3, parts.Length);
                Assert.Equal("ES256", Part(jwt, 0).GetProperty("alg").GetString());
                Assert.Equal(KeyId, Part(jwt, 0).GetProperty("kid").GetString());
                Assert.Equal(TeamId, Part(jwt, 1).GetProperty("iss").GetString());
                Assert.Equal(new DateTimeOffset(_now).ToUnixTimeSeconds(), Part(jwt, 1).GetProperty("iat").GetInt64());
                var signature = Base64Url.DecodeFromChars(parts[2]);
                Assert.Equal(64, signature.Length);
                Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            }
        }

        [Fact]
        public void TheSameTokenIsUsedForFiftyMinutesThenANewOne()
        {
            var (token, verifier) = Make();
            using (token)
            using (verifier)
            {
                var first = token.Current(_now);

                Assert.Equal(first, token.Current(_now.AddMinutes(20)));
                Assert.Equal(first, token.Current(_now.AddMinutes(49).AddSeconds(59)));

                var second = token.Current(_now.AddMinutes(50));
                Assert.NotEqual(first, second);
                Assert.Equal(new DateTimeOffset(_now.AddMinutes(50)).ToUnixTimeSeconds(), Part(second, 1).GetProperty("iat").GetInt64());
                Assert.Equal(_now.AddMinutes(50), token.IssuedAt);
            }
        }

        [Fact]
        public void ARefusedTokenIsReplacedOnlyOnceItIsTwentyMinutesOld()
        {
            var (token, verifier) = Make();
            using (token)
            using (verifier)
            {
                var first = token.Current(_now);

                Assert.False(token.Renew(first, _now.AddMinutes(19)));
                Assert.Equal(first, token.Current(_now.AddMinutes(19)));

                Assert.True(token.Renew(first, _now.AddMinutes(20)));
                var second = token.Current(_now.AddMinutes(20));
                Assert.NotEqual(first, second);

                // A second sender that saw the old token refused finds a new one in use: no third token.
                Assert.True(token.Renew(first, _now.AddMinutes(21)));
                Assert.Equal(second, token.Current(_now.AddMinutes(21)));
            }
        }

        [Fact]
        public void AClockThatWentBackMakesANewToken()
        {
            var (token, verifier) = Make();
            using (token)
            using (verifier)
            {
                var first = token.Current(_now);

                Assert.NotEqual(first, token.Current(_now.AddMinutes(-5)));
            }
        }

        [Fact]
        public void AKeyThatIsNotP256OrNotAKeyIsRefusedWithoutQuotingIt()
        {
            using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            var notP256 = p384.ExportPkcs8PrivateKeyPem();
            const string NotAKey = "-----BEGIN PRIVATE KEY-----\nTUlJQ1NFQ1JFVA==\n-----END PRIVATE KEY-----";

            var wrongCurve = Assert.Throws<ArgumentException>(() => ApnsToken.FromPem(notP256, KeyId, TeamId));
            var garbage = Assert.Throws<ArgumentException>(() => ApnsToken.FromPem(NotAKey, KeyId, TeamId));

            Assert.DoesNotContain("BEGIN", wrongCurve.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("TUlJ", garbage.Message, StringComparison.Ordinal);
        }
    }
}
