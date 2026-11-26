using System;
using System.Globalization;

namespace Ambysto.DevBox.Core.Units;

public static class ByteFormatter
{
    public const long OneKiB = 1024L;
    public const long OneMiB = 1024L * 1024L;
    public const long OneGiB = 1024L * 1024L * 1024L;
    public const long FourGiB = 4L * OneGiB;
    public const long TwentyGiB = 20L * OneGiB;
    private const long OneTiB = 1024L * OneGiB;

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0L)
        {
            return "0 B";
        }

        if (bytes < OneKiB)
        {
            return string.Concat(bytes.ToString(CultureInfo.InvariantCulture), " B");
        }

        if (bytes < OneMiB)
        {
            var kb = Math.Round(bytes / (double)OneKiB, MidpointRounding.AwayFromZero);
            return string.Concat(kb.ToString("0", CultureInfo.InvariantCulture), " KB");
        }

        if (bytes < OneGiB)
        {
            var mb = bytes / (double)OneMiB;
            return string.Concat(mb.ToString("0.#", CultureInfo.InvariantCulture), " MB");
        }

        if (bytes < OneTiB)
        {
            var gb = bytes / (double)OneGiB;
            return string.Concat(gb.ToString("0.#", CultureInfo.InvariantCulture), " GB");
        }

        var tb = bytes / (double)OneTiB;
        return string.Concat(tb.ToString("0.#", CultureInfo.InvariantCulture), " TB");
    }
}
