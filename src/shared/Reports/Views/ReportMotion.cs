#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
#nullable disable
using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace Bimwright.Ipt.Shared.Reports.Views
{
    internal static class ReportMotion
    {
        internal static bool? EnabledForTests { get; set; }
        internal static bool Enabled => EnabledForTests ?? SystemParameters.ClientAreaAnimation;
        internal static void FadeIn(UIElement element)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            if (!Enabled || !element.IsVisible) return;
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.65, 1, TimeSpan.FromMilliseconds(140))
                { FillBehavior = FillBehavior.Stop, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        }
    }
}
#endif
