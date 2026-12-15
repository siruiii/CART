using NUnit.Framework;
using XRC.Toolkit.Core.TestFramework.Editor;

namespace XRC.Projects.CART.Editor.Tests
{
    /// <summary>
    /// Checks CART's XRC.Projects.CART assembly against the XRC Toolkit conventions.
    /// </summary>
    [TestFixture]
    public class CARTConventionTests : PackageConventionTests
    {
        /// <inheritdoc />
        protected override string assemblyName => "XRC.Projects.CART";
    }
}
