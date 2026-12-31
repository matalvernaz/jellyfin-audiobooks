using System;
using System.Collections.Generic;
using System.Net.Http;

namespace Jellyfin.Providers.Tests.Podcasts
{
    /// <summary>One request as the fake push service saw it.</summary>
    internal sealed class FakeApnsRequest
    {
        public FakeApnsRequest(HttpMethod method, Uri uri, Version version, HttpVersionPolicy policy, string token, IReadOnlyDictionary<string, string> headers, string? contentType, string body)
        {
            Method = method;
            Uri = uri;
            Version = version;
            Policy = policy;
            Token = token;
            Headers = headers;
            ContentType = contentType;
            Body = body;
        }

        public HttpMethod Method { get; }

        public Uri Uri { get; }

        public Version Version { get; }

        public HttpVersionPolicy Policy { get; }

        public string Token { get; }

        public IReadOnlyDictionary<string, string> Headers { get; }

        public string? ContentType { get; }

        public string Body { get; }

        public string Bearer => Headers.TryGetValue("authorization", out var value) && value.StartsWith("bearer ", StringComparison.Ordinal) ? value["bearer ".Length..] : string.Empty;
    }
}
