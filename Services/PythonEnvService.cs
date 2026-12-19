using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    /// <summary>
    /// Python 运行环境探测与管理服务
    /// </summary>
    public static class PythonEnvService
    {
        public static string DetectVersion(string pythonExePath)
        {
            if (string.IsNullOrWhiteSpace(pythonExePath) || !File.Exists(pythonExePath))
            {
                return string.Empty;
            }
            // 排除 Microsoft Store 占位符
            if (pythonExePath.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return string.Empty;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = pythonExePath;
                psi.Arguments = "--version";
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;

                using (Process p = Process.Start(psi))
                {
                    if (p == null) return string.Empty;
                    string output = p.StandardOutput.ReadToEnd().Trim();
                    if (string.IsNullOrEmpty(output))
                    {
                        output = p.StandardError.ReadToEnd().Trim();
                    }
                    p.WaitForExit(3000);
                    return output;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        public static List<PythonEnvItem> DiscoverLocalEnvironments()
        {
            List<PythonEnvItem> found = new List<PythonEnvItem>();
            HashSet<string> seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            List<string> candidates = new List<string>();

            // 1. 从 PATH 查找
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] dirs = pathEnv.Split(';');
            for (int i = 0; i < dirs.Length; i++)
            {
                string dir = dirs[i].Trim();
                if (!string.IsNullOrEmpty(dir) && dir.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    candidates.Add(Path.Combine(dir, "python.exe"));
                }
            }

            // 2. 常见安装路径与 E 盘目录
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] searchRoots = new string[]
            {
                Path.Combine(localAppData, "Programs", "Python"),
                Path.Combine(userProfile, ".cache", "codex-runtimes", "codex-primary-runtime", "dependencies", "python"),
                @"E:\Python",
                @"E:\Anaconda3",
                @"E:\Miniconda3",
                @"C:\Python312",
                @"C:\Python311",
                @"C:\Python310"
            };

            for (int i = 0; i < searchRoots.Length; i++)
            {
                string root = searchRoots[i];
                if (!Directory.Exists(root)) continue;
                candidates.Add(Path.Combine(root, "python.exe"));
                try
                {
                    string[] subDirs = Directory.GetDirectories(root);
                    for (int j = 0; j < subDirs.Length; j++)
                    {
                        candidates.Add(Path.Combine(subDirs[j], "python.exe"));
                        candidates.Add(Path.Combine(subDirs[j], "Scripts", "python.exe"));
                    }
                }
                catch
                {
                }
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                string exe = candidates[i];
                if (!File.Exists(exe)) continue;
                string full = Path.GetFullPath(exe);
                if (seenPaths.Contains(full)) continue;
                if (full.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                string ver = DetectVersion(full);
                if (!string.IsNullOrEmpty(ver))
                {
                    seenPaths.Add(full);
                    string parentName = Path.GetFileName(Path.GetDirectoryName(full));
                    found.Add(new PythonEnvItem
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Name = string.IsNullOrEmpty(parentName) ? "Python" : parentName,
                        ExecutablePath = full,
                        Version = ver,
                        IsDefault = found.Count == 0
                    });
                }
            }

            return found;
        }
    }
}
