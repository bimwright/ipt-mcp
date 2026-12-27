using System.Runtime.CompilerServices;
using Bimwright.Ipt.Shared.Localization;

namespace System.Runtime.CompilerServices
{
#if NETFRAMEWORK
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class ModuleInitializerAttribute : Attribute { }
#endif
}

namespace Bimwright.Ipt.Toast.Wpf.Tests
{
    internal static class TestLanguage
    {
        /// <summary>Tests assert English text, so they must not follow the Windows language of the machine.</summary>
        [ModuleInitializer]
        internal static void PinEnglish() => L.SetPreference(L.English);
    }
}
