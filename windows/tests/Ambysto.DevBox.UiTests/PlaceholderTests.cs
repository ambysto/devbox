using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.DevBox.UiTests;

[TestClass]
public sealed class PlaceholderTests
{
    [TestMethod]
    public void ScaffoldCompiles()
    {
        Assert.IsNotNull(Ambysto.DevBox.Core.Licensing.DevBoxLicenseConfig.Instance);
    }
}
