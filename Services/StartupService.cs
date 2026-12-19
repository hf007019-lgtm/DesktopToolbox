using System;
using System.Reflection;
using Microsoft.Win32;

namespace DesktopToolbox.Services
{
    /// <summary>
    /// Windows 开机自启动注册表管理（仅写入当前用户 HKCU，不请求管理员权限）
    /// </summary>
    public static class StartupService
    {
        private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppValueName = "DesktopToolbox";

        public static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(AppValueName);
                    return val != null && !string.IsNullOrWhiteSpace(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool SetStartupEnabled(bool enable, out string errorMessage)
        {
            errorMessage = string.Empty;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, true))
                {
                    if (key == null)
                    {
                        errorMessage = "无法打开当前用户的开机启动注册表项。";
                        return false;
                    }
                    if (enable)
                    {
                        string exePath = Assembly.GetExecutingAssembly().Location;
                        key.SetValue(AppValueName, "\"" + exePath + "\"");
                    }
                    else
                    {
                        if (key.GetValue(AppValueName) != null)
                        {
                            key.DeleteValue(AppValueName, false);
                        }
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }
    }
}
