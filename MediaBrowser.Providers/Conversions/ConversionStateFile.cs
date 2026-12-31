using System;
using System.IO;
using System.Text.Json;
using Jellyfin.Extensions.Json;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Conversions
{
    /// <summary>
    /// The smaller copies the server knows about, kept in data/echofinconversions.json: what each is, who holds it, and
    /// whose turn it was last, so a restart neither loses a finished copy nor makes it again.
    /// </summary>
    /// <remarks>
    /// Private to the server (mode 600): it names who asked for what and the push token of the phone that asked. Written
    /// whole to a new file and moved over the old one, so a crash mid-write leaves the last good one. A file that cannot
    /// be read is put aside (named .unreadable) and the server starts with no copies: the copies' folder is then cleared
    /// of files no record names, and phones ask again.
    /// </remarks>
    public sealed class ConversionStateFile
    {
        /// <summary>
        /// The file's name in the server's data folder.
        /// </summary>
        public const string FileName = "echofinconversions.json";

        private readonly string _path;
        private readonly ILogger _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="ConversionStateFile"/> class.
        /// </summary>
        /// <param name="path">The file.</param>
        /// <param name="logger">The logger.</param>
        public ConversionStateFile(string path, ILogger logger)
        {
            _path = path;
            _logger = logger;
        }

        /// <summary>
        /// Reads the file; an absent one is no copies.
        /// </summary>
        /// <returns>What it holds.</returns>
        public ConversionStateData Read()
        {
            if (!File.Exists(_path))
            {
                return new ConversionStateData();
            }

            try
            {
                var text = File.ReadAllText(_path);
                return JsonSerializer.Deserialize<ConversionStateData>(text, JsonDefaults.Options) ?? new ConversionStateData();
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                var aside = _path + ".unreadable";
                _logger.LogWarning(ex, "Smaller copies: {Path} could not be read; it is kept as {Aside} and the server starts with no copies", _path, aside);
                File.Move(_path, aside, overwrite: true);
                return new ConversionStateData();
            }
        }

        /// <summary>
        /// Writes the file whole.
        /// </summary>
        /// <param name="data">What it holds.</param>
        public void Write(ConversionStateData data)
        {
            var folder = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            var temporary = _path + ".saving";
            File.Delete(temporary);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(stream, data, JsonDefaults.Options);
            }

            File.Move(temporary, _path, overwrite: true);
        }
    }
}
