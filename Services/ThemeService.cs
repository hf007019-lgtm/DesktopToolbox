using System;
using System.Windows;
using DesktopToolbox.Helpers;

namespace DesktopToolbox.Services
{
    /// <summary>
    /// 深色/浅色主题动态切换服务
    /// </summary>
    public static class ThemeService
    {
        public static void ApplyTheme(string themeMode, Window targetWindow)
        {
            bool isDark = !string.Equals(themeMode, "Light", StringComparison.OrdinalIgnoreCase);
            string uriPath = isDark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml";

            if (Application.Current != null)
            {
                ResourceDictionary dict = new ResourceDictionary();
                dict.Source = new Uri(uriPath, UriKind.Relative);

                // 替换或添加主题字典
                var merged = Application.Current.Resources.MergedDictionaries;
                ResourceDictionary existingTheme = null;
                for (int i = 0; i < merged.Count; i++)
                {
                    if (merged[i].Source != null &&
                        (merged[i].Source.OriginalString.Contains("DarkTheme.xaml") ||
                         merged[i].Source.OriginalString.Contains("LightTheme.xaml")))
                    {
                        existingTheme = merged[i];
                        break;
                    }
                }
                if (existingTheme != null)
                {
                    merged.Remove(existingTheme);
                }
                merged.Add(dict);

                // 同步更新所有已打开窗口标题栏颜色
                foreach (Window win in Application.Current.Windows)
                {
                    DwmHelper.ApplyWindowDarkMode(win, isDark);
                }
            }

            if (targetWindow != null)
            {
                DwmHelper.ApplyWindowDarkMode(targetWindow, isDark);
            }
        }
    }
}
