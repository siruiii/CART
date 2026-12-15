using NUnit.Framework;
using XRC.Toolkit.Core.TestFramework.Editor;

namespace cart_sw2449.Editor.Tests
{
    /// <summary>
    /// Checks CART's cart_sw2449 assembly against the XRC Toolkit conventions.
    /// </summary>
    [TestFixture]
    public class CARTConventionTests : PackageConventionTests
    {
        /// <inheritdoc />
        protected override string assemblyName => "cart_sw2449";
    }
}
