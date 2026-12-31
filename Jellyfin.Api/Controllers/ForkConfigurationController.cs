using System.ComponentModel.DataAnnotations;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Conversions;
using MediaBrowser.Controller.LibraryNotices;
using MediaBrowser.Controller.Podcasts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// The settings this fork adds, at the addresses they had when one endpoint served every named configuration.
/// </summary>
/// <remarks>
/// Apart from <see cref="ConfigurationController"/> so that upstream's file stays upstream's. Administrators only, to
/// read as well as to change: a podcast's feed address can be a private one, which works like a password.
/// </remarks>
[Route("System")]
[Authorize(Policy = Policies.RequiresElevation)]
[Tags("System")]
public class ForkConfigurationController : BaseJellyfinApiController
{
    private readonly IServerConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="ForkConfigurationController"/> class.
    /// </summary>
    /// <param name="configurationManager">Instance of the <see cref="IServerConfigurationManager"/> interface.</param>
    public ForkConfigurationController(IServerConfigurationManager configurationManager)
    {
        _configurationManager = configurationManager;
    }

    /// <summary>
    /// Gets how podcasts are fetched, with the standing order of each.
    /// </summary>
    /// <response code="200">Podcast configuration returned.</response>
    /// <returns>The podcast configuration.</returns>
    [HttpGet("Configuration/" + PodcastFetchConfigurationStore.Key)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PodcastFetchConfiguration> GetPodcastConfiguration()
        => _configurationManager.GetConfiguration<PodcastFetchConfiguration>(PodcastFetchConfigurationStore.Key);

    /// <summary>
    /// Updates how podcasts are fetched. The whole object: an order left out is an order removed.
    /// </summary>
    /// <param name="configuration">The podcast configuration.</param>
    /// <response code="204">Podcast configuration updated.</response>
    /// <returns>Update status.</returns>
    [HttpPost("Configuration/" + PodcastFetchConfigurationStore.Key)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult UpdatePodcastConfiguration([FromBody, Required] PodcastFetchConfiguration configuration)
        => Save(PodcastFetchConfigurationStore.Key, configuration, problem: null);

    /// <summary>
    /// Gets how people are told about what the library gets.
    /// </summary>
    /// <response code="200">Library notice configuration returned.</response>
    /// <returns>The library notice configuration.</returns>
    [HttpGet("Configuration/" + LibraryNoticeConfigurationStore.StoreKey)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<LibraryNoticeConfiguration> GetLibraryNoticeConfiguration()
        => _configurationManager.GetConfiguration<LibraryNoticeConfiguration>(LibraryNoticeConfigurationStore.StoreKey);

    /// <summary>
    /// Updates how people are told about what the library gets.
    /// </summary>
    /// <param name="configuration">The library notice configuration.</param>
    /// <response code="204">Library notice configuration updated.</response>
    /// <response code="400">A value is out of range; the body says which.</response>
    /// <returns>Update status.</returns>
    [HttpPost("Configuration/" + LibraryNoticeConfigurationStore.StoreKey)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult UpdateLibraryNoticeConfiguration([FromBody, Required] LibraryNoticeConfiguration configuration)
        => Save(LibraryNoticeConfigurationStore.StoreKey, configuration, configuration.Problem());

    /// <summary>
    /// Gets where smaller copies are kept and for how long.
    /// </summary>
    /// <response code="200">Smaller copies configuration returned.</response>
    /// <returns>The smaller copies configuration.</returns>
    [HttpGet("Configuration/" + ConversionConfigurationStore.StoreKey)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<ConversionConfiguration> GetConversionConfiguration()
        => _configurationManager.GetConfiguration<ConversionConfiguration>(ConversionConfigurationStore.StoreKey);

    /// <summary>
    /// Updates where smaller copies are kept and for how long.
    /// </summary>
    /// <param name="configuration">The smaller copies configuration.</param>
    /// <response code="204">Smaller copies configuration updated.</response>
    /// <response code="400">The folder or a number is refused; the body says which.</response>
    /// <returns>Update status.</returns>
    [HttpPost("Configuration/" + ConversionConfigurationStore.StoreKey)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult UpdateConversionConfiguration([FromBody, Required] ConversionConfiguration configuration)
        => Save(ConversionConfigurationStore.StoreKey, configuration, configuration.Problem());

    /// <summary>
    /// Saves a configuration, or refuses it with what is wrong: the middleware would answer the store's own refusal with
    /// no reason at all.
    /// </summary>
    private ActionResult Save(string key, object configuration, string? problem)
    {
        if (problem is not null)
        {
            return BadRequest(problem);
        }

        _configurationManager.SaveConfiguration(key, configuration);
        return NoContent();
    }
}
