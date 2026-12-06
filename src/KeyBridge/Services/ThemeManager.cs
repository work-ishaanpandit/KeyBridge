using System;
using System.Windows;
using System.Windows.Media;
using KeyBridge.Models;
using Microsoft.Win32;

namespace KeyBridge.Services;

public static class ThemeManager
{
    public static void ApplyTheme(AppThemeMode mode)
    {
        bool useDark = mode switch
        {
            AppThemeMode.Dark => true,
            AppThemeMode.Light => false,
            AppThemeMode.System => IsWindowsDarkTheme(),
            _ => true
        };

        var res = System.Windows.Application.Current.Resources;
        if (useDark)
        {
            SetBrush(res, "BgPrimaryBrush", "#0D0F14");
            SetBrush(res, "BgSurfaceBrush", "#151821");
            SetBrush(res, "BgElevatedBrush", "#1D2230");
            SetBrush(res, "BgHoverBrush", "#242A3B");
            SetBrush(res, "BorderSubtleBrush", "#262C3D");
            SetBrush(res, "TextPrimaryBrush", "#F3F4F6");
            SetBrush(res, "TextSecondaryBrush", "#9CA3AF");
            SetBrush(res, "TextMutedBrush", "#6B7280");
            SetBrush(res, "AccentBrush", "#6366F1");
            SetBrush(res, "AccentHoverBrush", "#4F46E5");
            SetBrush(res, "AccentTintBrush", "#1F6366F1");
        }
        else
        {
            SetBrush(res, "BgPrimaryBrush", "#F3F4F6");
            SetBrush(res, "BgSurfaceBrush", "#FFFFFF");
            SetBrush(res, "BgElevatedBrush", "#F9FAFB");
            SetBrush(res, "BgHoverBrush", "#E5E7EB");
            SetBrush(res, "BorderSubtleBrush", "#D1D5DB");
            SetBrush(res, "TextPrimaryBrush", "#111827");
            SetBrush(res, "TextSecondaryBrush", "#4B5563");
            SetBrush(res, "TextMutedBrush", "#6B7280");
            SetBrush(res, "AccentBrush", "#4F46E5");
            SetBrush(res, "AccentHoverBrush", "#4338CA");
            SetBrush(res, "AccentTintBrush", "#1A4F46E5");
        }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        res[key] = new SolidColorBrush(color);
    }

    private static bool IsWindowsDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 0;
        }
        catch
        {
            return true;
        }
    }
}
