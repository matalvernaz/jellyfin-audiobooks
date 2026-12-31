using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Controllers;

/// <summary>
/// Knowing the address of a film, a book or a subtitle is not enough to be given it.
/// </summary>
public sealed class SignedOutMediaTests : IClassFixture<JellyfinApplicationFactory>
{
    private static string? _accessToken;

    private readonly JellyfinApplicationFactory _factory;

    public SignedOutMediaTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    public static TheoryData<string, string> Addresses()
    {
        var id = Guid.NewGuid().ToString("N");
        var addresses = new TheoryData<string, string>();
        foreach (var stream in new[] { $"Videos/{id}/stream", $"Videos/{id}/stream.mkv", $"Audio/{id}/stream", $"Audio/{id}/stream.mp3" })
        {
            addresses.Add(HttpMethod.Get.Method, stream);
            addresses.Add(HttpMethod.Head.Method, stream);
        }

        addresses.Add(HttpMethod.Get.Method, $"Videos/{id}/{id}/Subtitles/0/Stream.vtt");
        addresses.Add(HttpMethod.Get.Method, $"Videos/{id}/{id}/Subtitles/0/0/Stream.vtt");
        return addresses;
    }

    /// <summary>A player that cannot send a header has the key in the address instead, so that has to do.</summary>
    [Theory]
    [MemberData(nameof(Addresses))]
    public async Task Media_IsOnlyForThoseSignedIn(string method, string address)
    {
        var client = _factory.CreateClient();
        _accessToken ??= await AuthHelper.CompleteStartupAsync(client);

        Assert.Equal(HttpStatusCode.Unauthorized, await Ask(client, method, address));
        Assert.NotEqual(HttpStatusCode.Unauthorized, await Ask(client, method, $"{address}?ApiKey={_accessToken}"));
    }

    private static async Task<HttpStatusCode> Ask(HttpClient client, string method, string address)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), address);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }
}
