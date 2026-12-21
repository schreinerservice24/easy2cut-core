using System.Globalization;
using System.Runtime.CompilerServices;

namespace easy2cut.Tests
{
    /// <summary>
    /// Runs all tests with the invariant culture, so that messages come from the neutral (English) resources and number formats are the same
    /// on every machine. The German resources are checked separately in <see cref="ResourceTests"/>.
    /// </summary>
    internal static class TestCulture
    {
        [ModuleInitializer]
        internal static void Init()
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        }
    }
}
