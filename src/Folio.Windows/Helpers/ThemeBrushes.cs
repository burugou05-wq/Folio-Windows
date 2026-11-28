using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Folio.Windows.Helpers;

public static class ThemeBrushes
{
    public static bool IsDark(FrameworkElement? context)
    {
        var cur = context;
        while (cur is not null)
        {
            if (cur.RequestedTheme == ElementTheme.Dark) return true;
            if (cur.RequestedTheme == ElementTheme.Light) return false;
            cur = cur.Parent as FrameworkElement;
        }
        if (context is not null)
        {
            return context.ActualTheme == ElementTheme.Dark;
        }
        return Application.Current.RequestedTheme == ApplicationTheme.Dark;
    }

    public static Brush Get(FrameworkElement context, string key)
    {
        bool isDark = IsDark(context);
        var themeKeys = isDark ? new[] { "Dark", "Default" } : new[] { "Light" };

        foreach (var themeKey in themeKeys)
        {
            if (TryGetFromDict(Application.Current.Resources, themeKey, key, out var brush))
            {
                return brush!;
            }
            foreach (var merged in Application.Current.Resources.MergedDictionaries)
            {
                if (TryGetFromDict(merged, themeKey, key, out var mBrush))
                {
                    return mBrush!;
                }
            }
        }

        if (!isDark && Application.Current.Resources.TryGetValue(key, out var fallback) && fallback is Brush fb)
        {
            return fb;
        }

        return key switch
        {
            "TextFillColorSecondaryBrush" => new SolidColorBrush(isDark
                ? Microsoft.UI.ColorHelper.FromArgb(200, 255, 255, 255)
                : Microsoft.UI.ColorHelper.FromArgb(158, 0, 0, 0)),
            "SubtleFillColorTertiaryBrush" => new SolidColorBrush(isDark
                ? Microsoft.UI.ColorHelper.FromArgb(18, 255, 255, 255)
                : Microsoft.UI.ColorHelper.FromArgb(12, 0, 0, 0)),
            "SubtleFillColorSecondaryBrush" => new SolidColorBrush(isDark
                ? Microsoft.UI.ColorHelper.FromArgb(24, 255, 255, 255)
                : Microsoft.UI.ColorHelper.FromArgb(15, 0, 0, 0)),
            _ => new SolidColorBrush(isDark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black)
        };
    }

    private static bool TryGetFromDict(ResourceDictionary rd, string themeKey, string key, out Brush? brush)
    {
        if (rd.ThemeDictionaries.TryGetValue(themeKey, out var dictObj) &&
            dictObj is ResourceDictionary dict &&
            dict.TryGetValue(key, out var val) &&
            val is Brush b)
        {
            brush = b;
            return true;
        }
        brush = null;
        return false;
    }
}
