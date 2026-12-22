using System.Globalization;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// Windows regional formats that write and read numbers differently. Developer machines and CI use en-US, where a number
/// formatted with the regional format looks right, so a test has to set the culture itself.
/// </summary>
internal static class RegionalFormats
{
    public static TheoryData<string> All => new() { "en-US", "vi-VN", "ru-RU", "es-ES", "fr-FR", "ar-SA" };

    public static T Run<T>(string culture, Func<T> action)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            return action();
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }
}
