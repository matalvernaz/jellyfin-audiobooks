using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Jellyfin.Api.Models.UserDtos;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller.LibraryNotices;
using MediaBrowser.Providers.LibraryNotices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Controllers;

/// <summary>
/// Library notices on a real server (the notifications plan, Part 4, 2026-10-31): the describing service's report is
/// refused to a signed-in user who is not an administrator, the switches are not offered by a server that cannot send,
/// the configuration is served and checked by the configuration API, and one instance both answers and hears.
/// </summary>
public sealed class LibraryPushControllerTests : IClassFixture<JellyfinApplicationFactory>
{
    private static string? _adminToken;

    private readonly JellyfinApplicationFactory _factory;

    public LibraryPushControllerTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private async Task<HttpClient> AdminAsync()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_adminToken ??= await AuthHelper.CompleteStartupAsync(client));
        return client;
    }

    /// <summary>
    /// A signed-in user who is not an administrator is refused the report (403) before anything else is looked at;
    /// an administrator gets as far as "this server does not send them" (404), as the test server has no notification key.
    /// </summary>
    [Fact]
    public async Task TheDescribingReportIsAnAdministrators()
    {
        var admin = await AdminAsync();
        using var made = await admin.PostAsJsonAsync("Users/New", new CreateUserByName { Name = "notices-listener", Password = "listener-password" }, JsonDefaults.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);

        var listener = _factory.CreateClient();
        using var signIn = new HttpRequestMessage(HttpMethod.Post, "Users/AuthenticateByName");
        signIn.Headers.TryAddWithoutValidation(AuthHelper.AuthHeaderName, AuthHelper.DummyAuthHeader);
        signIn.Content = JsonContent.Create(new AuthenticateUserByName { Username = "notices-listener", Pw = "listener-password" }, options: JsonDefaults.Options);
        using var signedIn = await listener.SendAsync(signIn, TestContext.Current.CancellationToken);
        signedIn.EnsureSuccessStatusCode();
        using var auth = JsonDocument.Parse(await signedIn.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        listener.DefaultRequestHeaders.AddAuthHeader(auth.RootElement.GetProperty("AccessToken").GetString()!);

        const string Report = "{\"ItemIds\":[\"0123456789abcdef0123456789abcdef\"],\"Summary\":\"Bluey: audio description added.\"}";
        using var byListener = await listener.PostAsync("Podcasts/Push/Described", Json(Report), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, byListener.StatusCode);

        using var byAdmin = await admin.PostAsync("Podcasts/Push/Described", Json(Report), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, byAdmin.StatusCode);

        using var switches = await listener.GetAsync("Podcasts/Push/Library", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, switches.StatusCode);
    }

    /// <summary>
    /// The configuration is the server's named configuration "librarynotices": off with the plan's numbers until an
    /// administrator changes it, a value out of range refused with the reason (400), a good one taking effect at once.
    /// </summary>
    [Fact]
    public async Task TheConfigurationIsServedAndChecked()
    {
        var admin = await AdminAsync();

        using var first = await admin.GetAsync("System/Configuration/librarynotices", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using (var configuration = JsonDocument.Parse(await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)))
        {
            var root = configuration.RootElement;
            Assert.Equal("Off", root.GetProperty("Mode").GetString());
            Assert.Equal((90, 30, 3, 150), (root.GetProperty("WatchingDays").GetInt32(), root.GetProperty("QuietMinutes").GetInt32(), root.GetProperty("SummaryAbove").GetInt32(), root.GetProperty("FloodAbove").GetInt32()));
        }

        using var refused = await admin.PostAsync("System/Configuration/librarynotices", Json("{\"Mode\":\"Log\",\"QuietMinutes\":0}"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        using var taken = await admin.PostAsync("System/Configuration/librarynotices", Json("{\"Mode\":\"Log\",\"QuietMinutes\":5}"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, taken.StatusCode);
        var notices = _factory.Services.GetRequiredService<ILibraryNotices>();
        using (var after = JsonDocument.Parse(await admin.GetStringAsync("System/Configuration/librarynotices", TestContext.Current.CancellationToken)))
        {
            Assert.Equal("Log", after.RootElement.GetProperty("Mode").GetString());
            Assert.Equal(5, after.RootElement.GetProperty("QuietMinutes").GetInt32());
        }

        // Still not offered: the test server cannot send notifications at all.
        Assert.False(notices.IsOffered);

        using var off = await admin.PostAsync("System/Configuration/librarynotices", Json("{\"Mode\":\"Off\"}"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, off.StatusCode);
    }

    /// <summary>The instance the API asks about switches is the one the host starts to hear the library.</summary>
    [Fact]
    public void OneInstanceAnswersAndHears()
    {
        _ = _factory.CreateClient();

        var hosted = _factory.Services.GetServices<IHostedService>().OfType<LibraryNoticeService>().ToList();

        Assert.Same(_factory.Services.GetRequiredService<ILibraryNotices>(), Assert.Single(hosted));
    }
}
