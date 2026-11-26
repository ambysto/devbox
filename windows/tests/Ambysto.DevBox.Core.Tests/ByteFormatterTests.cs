using Ambysto.DevBox.Core.Units;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.DevBox.Core.Tests;

[TestClass]
public sealed class ByteFormatterTests
{
    [TestMethod]
    public void FormatBytes_ZeroAndNegativeValues_ReturnZeroBytes()
    {
        Assert.AreEqual("0 B", ByteFormatter.FormatBytes(0L));
        Assert.AreEqual("0 B", ByteFormatter.FormatBytes(-1L));
        Assert.AreEqual("0 B", ByteFormatter.FormatBytes(-1024L));
        Assert.AreEqual("0 B", ByteFormatter.FormatBytes(long.MinValue));
    }

    [TestMethod]
    public void FormatBytes_SubKilobyteValues_ReturnExactBytes()
    {
        Assert.AreEqual("1 B", ByteFormatter.FormatBytes(1L));
        Assert.AreEqual("512 B", ByteFormatter.FormatBytes(512L));
        Assert.AreEqual("1023 B", ByteFormatter.FormatBytes(1023L));
    }

    [TestMethod]
    public void FormatBytes_KilobyteRange_ReturnsWholeKilobytes()
    {
        Assert.AreEqual("1 KB", ByteFormatter.FormatBytes(ByteFormatter.OneKiB));
        Assert.AreEqual("2 KB", ByteFormatter.FormatBytes(1536L));
        Assert.AreEqual("512 KB", ByteFormatter.FormatBytes(512L * ByteFormatter.OneKiB));
        Assert.AreEqual("1023 KB", ByteFormatter.FormatBytes(1023L * ByteFormatter.OneKiB));
    }

    [TestMethod]
    public void FormatBytes_MegabytesGigabytesAndTerabytes_FormatBinaryUnits()
    {
        Assert.AreEqual("1 MB", ByteFormatter.FormatBytes(ByteFormatter.OneMiB));
        Assert.AreEqual("1.5 MB", ByteFormatter.FormatBytes(ByteFormatter.OneMiB + (ByteFormatter.OneMiB / 2)));
        Assert.AreEqual("1 GB", ByteFormatter.FormatBytes(ByteFormatter.OneGiB));
        Assert.AreEqual("4 GB", ByteFormatter.FormatBytes(ByteFormatter.FourGiB));
        Assert.AreEqual("20 GB", ByteFormatter.FormatBytes(ByteFormatter.TwentyGiB));
        Assert.AreEqual("1 TB", ByteFormatter.FormatBytes(1024L * ByteFormatter.OneGiB));
        Assert.AreEqual("1.5 TB", ByteFormatter.FormatBytes(1536L * ByteFormatter.OneGiB));
    }
}
