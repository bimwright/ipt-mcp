#nullable disable
namespace Bimwright.Ipt.Shared.Views.Toast
{
    /// <summary>
    /// Toast glass appearance preferences (<c>toastOpacityPercent</c>, <c>toastTheme</c>): pure validation shared by
    /// the config file, the Status dialog and the card. Same values as rvt-mcp.
    /// </summary>
    public static class PreferenceValues
    {
        public const int DefaultToastOpacityPercent = 80;
        public const int MinToastOpacityPercent = 70;
        public const int MaxToastOpacityPercent = 100;
        public const int ToastOpacityStepPercent = 2;
        public const string ToastThemeAuto = "auto";
        public const string ToastThemeLight = "light";
        public const string ToastThemeDark = "dark";
        public const string DefaultToastTheme = ToastThemeAuto;

        /// <summary>Clamps to 70..100 and snaps to the 2% step; null means the default.</summary>
        public static int ToastOpacityPercent(int? percent)
        {
            if (!percent.HasValue)
                return DefaultToastOpacityPercent;
            var clamped = percent.Value;
            if (clamped < MinToastOpacityPercent)
                clamped = MinToastOpacityPercent;
            else if (clamped > MaxToastOpacityPercent)
                clamped = MaxToastOpacityPercent;
            var offset = clamped - MinToastOpacityPercent;
            var snapped = MinToastOpacityPercent + ((offset + ToastOpacityStepPercent / 2) / ToastOpacityStepPercent) * ToastOpacityStepPercent;
            return snapped > MaxToastOpacityPercent ? MaxToastOpacityPercent : snapped;
        }

        /// <summary>"auto", "light" or "dark" (case-insensitive); anything else means "auto".</summary>
        public static string ToastTheme(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return DefaultToastTheme;
            var normalized = value.Trim().ToLowerInvariant();
            switch (normalized)
            {
                case ToastThemeLight:
                case ToastThemeDark:
                case ToastThemeAuto:
                    return normalized;
                default:
                    return DefaultToastTheme;
            }
        }

        /// <summary>Dark glass for "dark"; light for "light"; "auto" follows the Inventor UI theme.</summary>
        public static bool ResolveToastDark(string preference, bool hostDark)
        {
            switch (ToastTheme(preference))
            {
                case ToastThemeDark: return true;
                case ToastThemeLight: return false;
                default: return hostDark;
            }
        }
    }
}
