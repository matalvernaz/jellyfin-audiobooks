#nullable disable

using System;
using System.Collections.Generic;

namespace Emby.Server.Implementations.Library.Resolvers.Audio
{
    /// <summary>
    /// Orders names the way a person reads them: runs of digits compare as
    /// numbers, everything else compares case-insensitively.
    /// </summary>
    internal sealed class NaturalNameComparer : IComparer<string>
    {
        public static readonly NaturalNameComparer Instance = new();

        public int Compare(string x, string y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            var i = 0;
            var j = 0;
            while (i < x.Length && j < y.Length)
            {
                if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
                {
                    var startI = i;
                    var startJ = j;
                    while (i < x.Length && char.IsDigit(x[i]))
                    {
                        i++;
                    }

                    while (j < y.Length && char.IsDigit(y[j]))
                    {
                        j++;
                    }

                    var numX = x.AsSpan(startI, i - startI).TrimStart('0');
                    var numY = y.AsSpan(startJ, j - startJ).TrimStart('0');
                    if (numX.Length != numY.Length)
                    {
                        return numX.Length.CompareTo(numY.Length);
                    }

                    var byValue = numX.CompareTo(numY, StringComparison.Ordinal);
                    if (byValue != 0)
                    {
                        return byValue;
                    }

                    continue;
                }

                var cx = char.ToUpperInvariant(x[i]);
                var cy = char.ToUpperInvariant(y[j]);
                if (cx != cy)
                {
                    return cx.CompareTo(cy);
                }

                i++;
                j++;
            }

            return (x.Length - i).CompareTo(y.Length - j);
        }
    }
}
