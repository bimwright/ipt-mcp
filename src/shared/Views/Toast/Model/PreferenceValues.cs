#nullable disable
namespace Bimwright.Ipt.Shared.Views.Toast
{
    /// <summary>
    /// Toast glass appearance preferences (<c>toastOpacityPercent</c>, <c>toastTheme</c>): pure validation shared by
    /// the config file, the Status dialog, the card and the Reports window. Same values as rvt-mcp.
    /// </summary>
    public static class PreferenceValues
    {
        public const int DefaultToastOpacityPercent = 80;
        public const int MinToastOpacityPercent = 50;
        public const int MaxToastOpacityPercent = 100;
        public const int ToastOpacityStepPercent = 2;
        public const string ToastThemeLight = "light";
        public const string ToastThemeDark = "dark";
        public const string DefaultToastTheme = ToastThemeLight;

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

        /// <summary>"light" or "dark" (case-insensitive); legacy "auto", empty and unknown values mean "light".</summary>
        public static string ToastTheme(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return DefaultToastTheme;
            var normalized = value.Trim().ToLowerInvariant();
            switch (normalized)
            {
                case ToastThemeDark:
                    return ToastThemeDark;
                case ToastThemeLight:
                default:
                    // Legacy "auto" and unknown values fall back cleanly to Light (Q11-Toast).
                    return DefaultToastTheme;
            }
        }

        /// <summary>Dark glass only for "dark"; everything else is light. The host theme is never read.</summary>
        public static bool ResolveToastDark(string preference) =>
            string.Equals(ToastTheme(preference), ToastThemeDark, System.StringComparison.Ordinal);
    }
}
