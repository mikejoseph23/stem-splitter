using System.Globalization;
using System.Runtime.CompilerServices;

namespace StemSplitter.TestSupport;

/// <summary>
/// Every test assembly runs in US English, whatever the machine's language, so tests that read the window's words or
/// formatted numbers see the source catalog. Tests of another language set it themselves for the call they make.
/// </summary>
internal static class TestCulture
{
    [ModuleInitializer]
    internal static void UseEnglish()
    {
        var english = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentCulture = english;
        CultureInfo.DefaultThreadCurrentUICulture = english;
        CultureInfo.CurrentCulture = english;
        CultureInfo.CurrentUICulture = english;
    }
}
