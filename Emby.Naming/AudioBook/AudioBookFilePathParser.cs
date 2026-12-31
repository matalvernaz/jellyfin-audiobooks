using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Emby.Naming.Common;

namespace Emby.Naming.AudioBook
{
    /// <summary>
    /// Parser class to extract part and/or chapter number from audiobook filename.
    /// </summary>
    public class AudioBookFilePathParser
    {
        private readonly NamingOptions _options;

        /// <summary>
        /// Initializes a new instance of the <see cref="AudioBookFilePathParser"/> class.
        /// </summary>
        /// <param name="options">Naming options containing AudioBookPartsExpressions.</param>
        public AudioBookFilePathParser(NamingOptions options)
        {
            _options = options;
        }

        /// <summary>
        /// Based on regex determines if filename includes part/chapter number.
        /// </summary>
        /// <param name="path">Path to audiobook file.</param>
        /// <returns>Returns <see cref="AudioBookFilePathParser"/> object.</returns>
        public AudioBookFilePathParserResult Parse(string path)
        {
            AudioBookFilePathParserResult result = default;
            var fileName = Path.GetFileNameWithoutExtension(path);
            // Explicit rip layouts precede generic trailing numbers. A disc
            // number is the major key and its track number is the minor key.
            var disc = Regex.Match(fileName, @"(?:^|[\s_-])(?:cd|disc|disk)[\s_-]*(?<disc>\d+)(?:[\s_-]+(?<track>\d+))?(?:$|[\s_-])", RegexOptions.IgnoreCase);
            if (disc.Success)
            {
                if (int.TryParse(disc.Groups["disc"].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var discNumber))
                {
                    result.ChapterNumber = discNumber;
                }

                if (int.TryParse(disc.Groups["track"].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var trackNumber))
                {
                    result.PartNumber = trackNumber;
                }
            }

            var part = Regex.Match(fileName, @"(?:\((?<part>\d+)\)|(?<part>\d+)\s+of\s+\d+)\s*$", RegexOptions.IgnoreCase);
            if (part.Success && int.TryParse(part.Groups["part"].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var partNumber))
            {
                result.PartNumber = partNumber;
            }

            foreach (var expression in _options.AudioBookPartsExpressions)
            {
                var match = Regex.Match(fileName, expression, RegexOptions.IgnoreCase);
                if (match.Success)
                {
                    if (!result.ChapterNumber.HasValue)
                    {
                        var value = match.Groups["chapter"];
                        if (value.Success)
                        {
                            if (int.TryParse(value.ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intValue))
                            {
                                result.ChapterNumber = intValue;
                            }
                        }
                    }

                    if (!result.PartNumber.HasValue)
                    {
                        var value = match.Groups["part"];
                        if (value.Success)
                        {
                            if (int.TryParse(value.ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intValue))
                            {
                                result.PartNumber = intValue;
                            }
                        }
                    }
                }
            }

            return result;
        }
    }
}
