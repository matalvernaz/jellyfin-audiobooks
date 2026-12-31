using System.Linq;
using Jellyfin.Api.Helpers;
using MediaBrowser.Model.Configuration;
using Xunit;

namespace Jellyfin.Api.Tests.Helpers;

/// <summary>
/// The server's settings go out and come back field by field, and one the mapper leaves out is put back to its default by
/// any save from the dashboard, without a word.
/// </summary>
public class ConfigurationMapperTests
{
    /// <summary>Every number and switch survives the round trip; each is given a value that is not its default.</summary>
    [Fact]
    public void NoServerSettingIsForgottenByASave()
    {
        var configuration = new ServerConfiguration();
        var settings = typeof(ServerConfiguration).GetProperties()
            .Where(property => property.CanWrite && (property.PropertyType == typeof(int) || property.PropertyType == typeof(bool)))
            .ToArray();
        foreach (var setting in settings)
        {
            object changed = setting.GetValue(configuration) switch
            {
                int number => number + 1,
                bool flag => !flag,
                var other => other!
            };
            setting.SetValue(configuration, changed);
        }

        var saved = ConfigurationMapper.MapToInternal(ConfigurationMapper.MapToDto(configuration));

        var forgotten = settings.Where(setting => !Equals(setting.GetValue(configuration), setting.GetValue(saved))).Select(setting => setting.Name);
        Assert.Empty(forgotten);
    }

    /// <summary>Every field has a place in what is sent out, whatever its type.</summary>
    [Fact]
    public void EveryServerSettingIsSentOut()
    {
        var sent = typeof(ServerConfigurationDto).GetProperties().Select(property => property.Name).ToHashSet();

        var missing = typeof(ServerConfiguration).GetProperties()
            .Where(property => property.CanWrite && property.GetCustomAttributes(typeof(System.Xml.Serialization.XmlIgnoreAttribute), inherit: true).Length == 0)
            .Select(property => property.Name)
            .Where(name => !sent.Contains(name));
        Assert.Empty(missing);
    }
}
