using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    /// <summary>
    /// 程序图标提取、图片加载与缓存服务
    /// </summary>
    public class IconService
    {
        private readonly Dictionary<string, ImageSource> _cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        private const uint SHGFI_ICON = 0x000000100;
        private const uint SHGFI_LARGEICON = 0x000000000;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public ImageSource ResolveToolIcon(ToolItem tool)
        {
            if (tool == null)
            {
                return null;
            }

            // 1. 优先使用用户自定义的图标文件
            if (!string.IsNullOrWhiteSpace(tool.IconPath) && File.Exists(tool.IconPath))
            {
                ImageSource custom = LoadFromCustomPath(tool.IconPath);
                if (custom != null)
                {
                    return custom;
                }
            }

            // 2. 从本地目标程序或文件提取关联图标
            if (tool.ToolType != ToolType.Web && tool.ToolType != ToolType.CustomCommand &&
                !string.IsNullOrWhiteSpace(tool.TargetPath))
            {
                if (tool.ToolType == ToolType.Folder && Directory.Exists(tool.TargetPath))
                {
                    return ExtractShellIcon(tool.TargetPath, false);
                }
                if (File.Exists(tool.TargetPath))
                {
                    return ExtractShellIcon(tool.TargetPath, false);
                }
            }

            return null;
        }

        public void InvalidateCache(string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && _cache.ContainsKey(path))
            {
                _cache.Remove(path);
            }
        }

        private ImageSource LoadFromCustomPath(string iconPath)
        {
            ImageSource cached;
            if (_cache.TryGetValue(iconPath, out cached))
            {
                return cached;
            }

            try
            {
                string ext = Path.GetExtension(iconPath);
                if (string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".dll", StringComparison.OrdinalIgnoreCase))
                {
                    return ExtractShellIcon(iconPath, false);
                }

                BitmapImage bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 64;
                bitmap.UriSource = new Uri(iconPath, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                _cache[iconPath] = bitmap;
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        private ImageSource ExtractShellIcon(string path, bool useAttributes)
        {
            ImageSource cached;
            if (_cache.TryGetValue(path, out cached))
            {
                return cached;
            }

            SHFILEINFO shinfo = new SHFILEINFO();
            uint flags = SHGFI_ICON | SHGFI_LARGEICON;
            if (useAttributes)
            {
                flags |= SHGFI_USEFILEATTRIBUTES;
            }

            IntPtr hImg = SHGetFileInfo(path, 0, ref shinfo, (uint)Marshal.SizeOf(shinfo), flags);
            if (hImg != IntPtr.Zero && shinfo.hIcon != IntPtr.Zero)
            {
                try
                {
                    ImageSource src = Imaging.CreateBitmapSourceFromHIcon(
                        shinfo.hIcon,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(48, 48));
                    src.Freeze();
                    _cache[path] = src;
                    return src;
                }
                catch
                {
                    return null;
                }
                finally
                {
                    DestroyIcon(shinfo.hIcon);
                }
            }

            // 回退方案
            try
            {
                if (File.Exists(path))
                {
                    using (Icon ico = Icon.ExtractAssociatedIcon(path))
                    {
                        if (ico != null)
                        {
                            ImageSource src = Imaging.CreateBitmapSourceFromHIcon(
                                ico.Handle,
                                Int32Rect.Empty,
                                BitmapSizeOptions.FromWidthAndHeight(48, 48));
                            src.Freeze();
                            _cache[path] = src;
                            return src;
                        }
                    }
                }
            }
            catch
            {
            }

            return null;
        }
    }
}
