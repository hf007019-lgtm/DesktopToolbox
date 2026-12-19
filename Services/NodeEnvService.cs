using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    public class NodeToolchainInfo
    {
        public string NodeExePath { get; set; }
        public string NodeVersion { get; set; }
        public string PnpmCmdPath { get; set; }
        public string PnpmVersion { get; set; }
        public string NpmCmdPath { get; set; }
        public string NpmVersion { get; set; }
        public string YarnCmdPath { get; set; }

        public bool HasNode
        {
            get { return !string.IsNullOrWhiteSpace(NodeExePath) && File.Exists(NodeExePath); }
        }

        public string Summary
        {
            get
            {
                if (!HasNode) return "未检测到 Node.js";
                List<string> parts = new List<string>();
                parts.Add("Node " + (string.IsNullOrEmpty(NodeVersion) ? "已就绪" : NodeVersion));
                if (!string.IsNullOrEmpty(PnpmCmdPath)) parts.Add("pnpm " + PnpmVersion);
                if (!string.IsNullOrEmpty(NpmCmdPath)) parts.Add("npm " + NpmVersion);
                return string.Join(" | ", parts.ToArray());
            }
        }
    }

    /// <summary>
    /// Node.js / pnpm / npm / yarn 环境自动探测服务
    /// </summary>
    public static class NodeEnvService
    {
        public static NodeToolchainInfo DiscoverToolchain(AppSettings settings)
        {
            NodeToolchainInfo info = new NodeToolchainInfo();

            // 1. 探测 node.exe
            List<string> nodeCandidates = new List<string>();
            if (settings != null && !string.IsNullOrWhiteSpace(settings.NodeExecutablePath))
            {
                nodeCandidates.Add(settings.NodeExecutablePath);
            }
            AddFromPath(nodeCandidates, "node.exe");

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            // 优先匹配附带完整 npm.cmd 的工具链目录，避免仅有裸 node.exe 时缺少包管理器
            nodeCandidates.Add(@"E:\toolchain\node-v20.18.0-win-x64\node.exe");
            nodeCandidates.Add(@"E:\My\Graduation\fishing-system\.tools\node-v22.16.0-win-x64\node.exe");
            nodeCandidates.Add(@"C:\Program Files\nodejs\node.exe");
            nodeCandidates.Add(@"E:\nodejs\node.exe");
            nodeCandidates.Add(@"E:\APP\nodejs\node.exe");
            nodeCandidates.Add(@"E:\APP\deepseek\resources\runtime\primary-runtime\dependencies\node\bin\node.exe");
            nodeCandidates.Add(Path.Combine(userProfile, ".cache", "codex-runtimes", "codex-primary-runtime", "dependencies", "node", "bin", "node.exe"));

            for (int i = 0; i < nodeCandidates.Count; i++)
            {
                string p = nodeCandidates[i];
                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
                {
                    string ver = RunVersionCommand(p, "--version", null);
                    if (!string.IsNullOrEmpty(ver))
                    {
                        info.NodeExePath = Path.GetFullPath(p);
                        info.NodeVersion = ver;
                        break;
                    }
                }
            }

            // 2. 探测 pnpm.cmd
            List<string> pnpmCandidates = new List<string>();
            if (settings != null && !string.IsNullOrWhiteSpace(settings.PnpmExecutablePath))
            {
                pnpmCandidates.Add(settings.PnpmExecutablePath);
            }
            AddFromPath(pnpmCandidates, "pnpm.cmd");
            pnpmCandidates.Add(Path.Combine(userProfile, ".cache", "codex-runtimes", "codex-primary-runtime", "dependencies", "bin", "fallback", "pnpm.cmd"));
            if (info.HasNode)
            {
                pnpmCandidates.Add(Path.Combine(Path.GetDirectoryName(info.NodeExePath), "pnpm.cmd"));
            }

            for (int i = 0; i < pnpmCandidates.Count; i++)
            {
                string p = pnpmCandidates[i];
                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
                {
                    string ver = RunVersionCommand("cmd.exe", "/c \"" + p + "\" --version", info.NodeExePath);
                    if (!string.IsNullOrEmpty(ver))
                    {
                        info.PnpmCmdPath = Path.GetFullPath(p);
                        info.PnpmVersion = ver;
                        break;
                    }
                }
            }

            // 3. 探测 npm.cmd
            List<string> npmCandidates = new List<string>();
            if (settings != null && !string.IsNullOrWhiteSpace(settings.NpmExecutablePath))
            {
                npmCandidates.Add(settings.NpmExecutablePath);
            }
            AddFromPath(npmCandidates, "npm.cmd");
            if (info.HasNode)
            {
                npmCandidates.Add(Path.Combine(Path.GetDirectoryName(info.NodeExePath), "npm.cmd"));
            }
            npmCandidates.Add(@"E:\toolchain\node-v20.18.0-win-x64\npm.cmd");
            npmCandidates.Add(@"E:\My\Graduation\fishing-system\.tools\node-v22.16.0-win-x64\npm.cmd");
            npmCandidates.Add(@"C:\Program Files\nodejs\npm.cmd");
            npmCandidates.Add(@"E:\nodejs\npm.cmd");
            npmCandidates.Add(@"E:\APP\nodejs\npm.cmd");

            for (int i = 0; i < npmCandidates.Count; i++)
            {
                string p = npmCandidates[i];
                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
                {
                    string ver = RunVersionCommand("cmd.exe", "/c \"" + p + "\" --version", info.NodeExePath);
                    if (!string.IsNullOrEmpty(ver))
                    {
                        info.NpmCmdPath = Path.GetFullPath(p);
                        info.NpmVersion = ver;
                        break;
                    }
                }
            }

            // 4. 探测 yarn.cmd
            List<string> yarnCandidates = new List<string>();
            AddFromPath(yarnCandidates, "yarn.cmd");
            if (info.HasNode)
            {
                yarnCandidates.Add(Path.Combine(Path.GetDirectoryName(info.NodeExePath), "yarn.cmd"));
            }
            for (int i = 0; i < yarnCandidates.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(yarnCandidates[i]) && File.Exists(yarnCandidates[i]))
                {
                    info.YarnCmdPath = Path.GetFullPath(yarnCandidates[i]);
                    break;
                }
            }

            return info;
        }

        private static void AddFromPath(List<string> list, string fileName)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] dirs = pathEnv.Split(';');
            for (int i = 0; i < dirs.Length; i++)
            {
                string dir = dirs[i].Trim();
                if (!string.IsNullOrEmpty(dir))
                {
                    list.Add(Path.Combine(dir, fileName));
                }
            }
        }

        private static string RunVersionCommand(string fileName, string args, string nodeExeForPath)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = fileName;
                psi.Arguments = args;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;

                if (!string.IsNullOrEmpty(nodeExeForPath))
                {
                    string nodeDir = Path.GetDirectoryName(nodeExeForPath);
                    string oldPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                    psi.EnvironmentVariables["PATH"] = nodeDir + ";" + oldPath;
                }

                using (Process p = Process.Start(psi))
                {
                    if (p == null) return string.Empty;
                    string output = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit(3500);
                    if (p.ExitCode == 0 && !string.IsNullOrEmpty(output))
                    {
                        return output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                    }
                }
            }
            catch
            {
            }
            return string.Empty;
        }
    }
}
