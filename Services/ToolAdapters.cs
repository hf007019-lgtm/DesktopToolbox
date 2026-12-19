using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    public interface IToolAdapter
    {
        string AdapterId { get; }
        string DisplayName { get; }
        bool MatchesTool(ToolItem tool);
        bool MatchesAnalysis(ProjectAnalysisResult analysis);
        bool VerifyAfterDeploy(ToolItem tool, AppSettings settings, out VerificationStage stage, out string summary, out string discoveredVersion);
        bool RunHealthCheck(ToolItem tool, AppSettings settings, out string report);
        string GetLaunchActionText(ToolItem tool);
    }

    public static class ToolAdapterRegistry
    {
        private static readonly List<IToolAdapter> Adapters = new List<IToolAdapter>
        {
            new VelxioAdapter(),
            new FFmpegAdapter(),
            new WebServiceAdapter(),
            new PythonToolAdapter(),
            new NodeToolAdapter(),
            new GenericCliAdapter(),
            new WindowsInstallerAdapter(),
            new WindowsPortableAdapter()
        };

        public static IToolAdapter FindForTool(ToolItem tool)
        {
            if (tool == null) return Adapters[Adapters.Count - 1];
            for (int i = 0; i < Adapters.Count; i++)
            {
                if (Adapters[i].MatchesTool(tool))
                {
                    return Adapters[i];
                }
            }
            return Adapters[Adapters.Count - 1];
        }

        public static IToolAdapter FindForAnalysis(ProjectAnalysisResult analysis)
        {
            if (analysis == null) return Adapters[Adapters.Count - 1];
            for (int i = 0; i < Adapters.Count; i++)
            {
                if (Adapters[i].MatchesAnalysis(analysis))
                {
                    return Adapters[i];
                }
            }
            return Adapters[Adapters.Count - 1];
        }

        public static string CaptureCommandOutput(string exePath, string arguments, string workingDir, int timeoutMs, out int exitCode)
        {
            exitCode = -1;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                return string.Empty;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exePath;
                psi.Arguments = arguments ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(workingDir) && Directory.Exists(workingDir))
                {
                    psi.WorkingDirectory = workingDir;
                }
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;

                StringBuilder sbOut = new StringBuilder();
                StringBuilder sbErr = new StringBuilder();

                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null && sbOut.Length < 16384) sbOut.AppendLine(e.Data);
                    };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null && sbErr.Length < 16384) sbErr.AppendLine(e.Data);
                    };

                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();

                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        exitCode = -2;
                        return sbOut.ToString() + sbErr.ToString();
                    }
                    p.WaitForExit();
                    exitCode = p.ExitCode;
                    string combined = sbOut.ToString().Trim();
                    string errText = sbErr.ToString().Trim();
                    if (!string.IsNullOrEmpty(errText))
                    {
                        combined = string.IsNullOrEmpty(combined) ? errText : (combined + "\r\n" + errText);
                    }
                    return combined;
                }
            }
            catch (Exception ex)
            {
                return "执行探测命令异常：" + ex.Message;
            }
        }
    }

    public class VelxioAdapter : IToolAdapter
    {
        public string AdapterId { get { return "velxio"; } }
        public string DisplayName { get { return "Velxio 开源嵌入式与电路仿真平台"; } }

        public bool MatchesTool(ToolItem tool)
        {
            if (tool == null) return false;
            if (string.Equals(tool.AdapterId, AdapterId, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrWhiteSpace(tool.GitHubRepo) && tool.GitHubRepo.IndexOf("velxio", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public bool MatchesAnalysis(ProjectAnalysisResult analysis)
        {
            if (analysis == null || analysis.RepoInfo == null) return false;
            string full = analysis.RepoInfo.FullName ?? string.Empty;
            return full.IndexOf("velxio", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   analysis.InstallMethod == InstallMethod.VelxioSimulator;
        }

        public bool VerifyAfterDeploy(ToolItem tool, AppSettings settings, out VerificationStage stage, out string summary, out string discoveredVersion)
        {
            stage = VerificationStage.DependenciesPrepared;
            discoveredVersion = tool != null ? tool.InstalledVersion : string.Empty;
            if (tool == null || string.IsNullOrWhiteSpace(tool.InstallDirectory) || !Directory.Exists(tool.InstallDirectory))
            {
                summary = "Velxio 安装目录不存在。";
                return false;
            }
            string srcDir = Path.Combine(tool.InstallDirectory, "src");
            if (!Directory.Exists(srcDir))
            {
                summary = "Velxio 源码目录缺失。";
                return false;
            }
            stage = VerificationStage.EntryLocated;
            summary = "Velxio 仿真平台已就绪，可通过控制面板一键启动并打开本地仿真页面。";
            return true;
        }

        public bool RunHealthCheck(ToolItem tool, AppSettings settings, out string report)
        {
            if (tool == null || string.IsNullOrWhiteSpace(tool.InstallDirectory) || !Directory.Exists(tool.InstallDirectory))
            {
                report = "Velxio 托管目录不存在，建议重新部署或修复。";
                return false;
            }
            string url = !string.IsNullOrWhiteSpace(tool.PostLaunchUrl) ? tool.PostLaunchUrl : "http://127.0.0.1:3080";
            bool alive = WebServiceAdapter.WaitForHttpEndpointReady(url, 800);
            report = alive
                ? ("Velxio 本地仿真服务运行中：" + url)
                : ("Velxio 本地文件完整（当前服务未启动，点击工具即可打开控制面板一键启动）。");
            return true;
        }

        public string GetLaunchActionText(ToolItem tool)
        {
            return "打开 Velxio 控制面板";
        }
    }

    public class FFmpegAdapter : IToolAdapter
    {
        public string AdapterId { get { return "ffmpeg"; } }
        public string DisplayName { get { return "FFmpeg 音视频与序列帧适配器"; } }

        public bool MatchesTool(ToolItem tool)
        {
            if (tool == null) return false;
            if (string.Equals(tool.AdapterId, AdapterId, StringComparison.OrdinalIgnoreCase)) return true;
            string exeName = !string.IsNullOrWhiteSpace(tool.TargetPath) ? Path.GetFileName(tool.TargetPath) : string.Empty;
            if (string.Equals(exeName, "ffmpeg.exe", StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrWhiteSpace(tool.GitHubRepo) &&
                (tool.GitHubRepo.IndexOf("FFmpeg-Builds", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 string.Equals(tool.GitHubRepo, "FFmpeg/FFmpeg", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            return false;
        }

        public bool MatchesAnalysis(ProjectAnalysisResult analysis)
        {
            if (analysis == null || analysis.RepoInfo == null) return false;
            string full = analysis.RepoInfo.FullName ?? string.Empty;
            string asset = analysis.SelectedAsset != null ? (analysis.SelectedAsset.Name ?? string.Empty) : string.Empty;
            return full.IndexOf("ffmpeg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   asset.IndexOf("ffmpeg", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public bool VerifyAfterDeploy(ToolItem tool, AppSettings settings, out VerificationStage stage, out string summary, out string discoveredVersion)
        {
            stage = VerificationStage.EntryLocated;
            summary = string.Empty;
            discoveredVersion = tool != null ? tool.InstalledVersion : string.Empty;
            if (tool == null || string.IsNullOrWhiteSpace(tool.TargetPath) || !File.Exists(tool.TargetPath))
            {
                summary = "找不到 ffmpeg.exe 主程序。";
                return false;
            }

            tool.BehaviorKind = ToolBehaviorKind.CliCommandLine;
            tool.AdapterId = AdapterId;

            int code;
            string output = ToolAdapterRegistry.CaptureCommandOutput(tool.TargetPath, "-version", tool.WorkingDirectory, 5000, out code);
            if (code == 0 && output.IndexOf("ffmpeg version", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                string[] lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                string firstLine = lines.Length > 0 ? lines[0].Trim() : string.Empty;
                if (firstLine.StartsWith("ffmpeg version ", StringComparison.OrdinalIgnoreCase))
                {
                    string verPart = firstLine.Substring("ffmpeg version ".Length).Trim();
                    int sp = verPart.IndexOf(' ');
                    if (sp > 0) verPart = verPart.Substring(0, sp);
                    discoveredVersion = verPart;
                }
                string cap = lines.Length >= 2 ? (lines[0] + "\n" + lines[1]) : firstLine;
                if (cap.Length > 380) cap = cap.Substring(0, 380) + "...";
                tool.CliCapabilitiesSummary = cap;
                stage = VerificationStage.FunctionalVerified;
                summary = "已通过 `ffmpeg -version` 验证：" + firstLine + "（CLI 工具，点击将打开全中文视频与序列帧转换台）";
                return true;
            }

            summary = string.Format("`ffmpeg -version` 检测异常（ExitCode={0}）：{1}", code, output);
            return false;
        }

        public bool RunHealthCheck(ToolItem tool, AppSettings settings, out string report)
        {
            VerificationStage stage;
            string summary;
            string ver;
            bool ok = VerifyAfterDeploy(tool, settings, out stage, out summary, out ver);
            report = summary;
            return ok;
        }

        public string GetLaunchActionText(ToolItem tool)
        {
            return "打开视频转换台";
        }
    }

    public class GenericCliAdapter : IToolAdapter
    {
        public string AdapterId { get { return "cli"; } }
        public string DisplayName { get { return "通用 CLI 命令行工具适配器"; } }

        public bool MatchesTool(ToolItem tool)
        {
            return tool != null && tool.BehaviorKind == ToolBehaviorKind.CliCommandLine;
        }

        public bool MatchesAnalysis(ProjectAnalysisResult analysis)
        {
            return analysis != null && analysis.SuggestedBehaviorKind == ToolBehaviorKind.CliCommandLine;
        }

        public bool VerifyAfterDeploy(ToolItem tool, AppSettings settings, out VerificationStage stage, out string summary, out string discoveredVersion)
        {
            stage = VerificationStage.EntryLocated;
            discoveredVersion = tool != null ? tool.InstalledVersion : string.Empty;
            if (tool == null || string.IsNullOrWhiteSpace(tool.TargetPath) || !File.Exists(tool.TargetPath))
            {
                summary = "CLI 可执行文件不存在。";
                return false;
            }

            // 对 CLI 程序验证 --version；若该工具不支持 --version 则只校验 PE 有效性，绝不因无参数 ExitCode=1 误判为失败
            int code;
            string output = ToolAdapterRegistry.CaptureCommandOutput(tool.TargetPath, "--version", tool.WorkingDirectory, 3500, out code);
            if (code == 0 && !string.IsNullOrWhiteSpace(output))
            {
                string[] lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                string first = lines.Length > 0 ? lines[0].Trim() : string.Empty;
                tool.CliCapabilitiesSummary = output.Length > 350 ? output.Substring(0, 350) : output;
                stage = VerificationStage.LaunchVerified;
                summary = "CLI 版本探测通过：" + first;
                return true;
            }

            if (DeploymentEngine.VerifyPeExecutable(tool.TargetPath))
            {
                stage = VerificationStage.EntryLocated;
                summary = "已验证为有效 CLI 程序，请通过参数化终端控制台运行（无参数直接双击会退出）。";
                return true;
            }

            summary = "目标文件不是有效的可执行程序。";
            return false;
        }

        public bool RunHealthCheck(ToolItem tool, AppSettings settings, out string report)
        {
            VerificationStage stage;
            string ver;
            return VerifyAfterDeploy(tool, settings, out stage, out report, out ver);
        }

        public string GetLaunchActionText(ToolItem tool)
        {
            return "打开命令行控制台";
        }
    }

    public class WebServiceAdapter : IToolAdapter
    {
        public string AdapterId { get { return "web_service"; } }
        public string DisplayName { get { return "本地 Web 服务工具适配器"; } }

        public bool MatchesTool(ToolItem tool)
        {
            return tool != null && (tool.BehaviorKind == ToolBehaviorKind.WebService || !string.IsNullOrWhiteSpace(tool.PostLaunchUrl));
        }

        public bool MatchesAnalysis(ProjectAnalysisResult analysis)
        {
            return analysis != null && analysis.IsWebServiceApp;
        }

        public bool VerifyAfterDeploy(ToolItem tool, AppSettings settings, out VerificationStage stage, out string summary, out string discoveredVersion)
        {
            stage = VerificationStage.EntryLocated;
            discoveredVersion = tool != null ? tool.InstalledVersion : string.Empty;
            if (tool == null || string.IsNullOrWhiteSpace(tool.TargetPath) || !File.Exists(tool.TargetPath))
            {
                summary = "Web 服务启动脚本或入口文件缺失。";
                return false;
            }
            stage = VerificationStage.DependenciesPrepared;
            summary = "已定位 Web 服务启动入口（将在启动后探测端口可访问性再打开浏览器）。";
            return true;
        }

        public bool RunHealthCheck(ToolItem tool, AppSettings settings, out string report)
        {
            VerificationStage stage;
            string ver;
            return VerifyAfterDeploy(tool, settings, out stage, out report, out ver);
        }

        public string GetLaunchActionText(ToolItem tool)
        {
            return "启动服务并打开网页";
        }

        public static bool WaitForHttpEndpointReady(string url, int maxWaitMs)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            DateTime deadline = DateTime.Now.AddMilliseconds(maxWaitMs);
            while (DateTime.Now < deadline)
            {
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "GET";
                    req.Timeout = 1500;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        return (int)resp.StatusCode >= 200 && (int)resp.StatusCode < 500;
                    }
                }
                catch (WebException wex)
                {
                    if (wex.Response != null)
                    {
                        try { wex.Response.Close(); } catch { }
                        return true;
                    }
                }
                catch
                {
                }
                Thread.Sleep(500);
            }
            return false;
        }
    }

    public class PythonToolAdapter : IToolAdapter
    {
        public string AdapterId { get { return "python"; } }
        public string DisplayName { get { return "Python 虚拟环境适配器"; } }

        public bool MatchesTool(ToolItem tool)
        {
            return tool != null && (tool.ToolType == ToolType.Python || tool.ProjectKind == ProjectKind.PythonProject);
        }

        public bool MatchesAnalysis(ProjectAnalysisResult analysis)
        {
            return analysis != null && analysis.InstallMethod == InstallMethod.PythonSourceVenv;
        }

        public bool VerifyAfterDeploy(ToolItem tool, AppSettings settings, out VerificationStage stage, out string summary, out string discoveredVersion)
        {
            stage = VerificationStage.EntryLocated;
            discoveredVersion = tool != null ? tool.InstalledVersion : string.Empty;
            if (tool == null || string.IsNullOrWhiteSpace(tool.TargetPath) || !File.Exists(tool.TargetPath))
            {
                summary = "Python 入口文件缺失。";
                return false;
            }
            if (tool.ToolType == ToolType.Python && !string.IsNullOrWhiteSpace(tool.PythonEnvId) && File.Exists(tool.PythonEnvId))
            {
                int code;
                string pyCompile = ToolAdapterRegistry.CaptureCommandOutput(tool.PythonEnvId, "-m py_compile \"" + tool.TargetPath + "\"", tool.WorkingDirectory, 5000, out code);
                if (code == 0)
                {
                    stage = VerificationStage.FunctionalVerified;
                    summary = "独立 .venv 解释器与入口脚本语法检查通过。";
                    return true;
                }
                summary = "Python 脚本语法检查失败：" + pyCompile;
                return false;
            }
            stage = VerificationStage.DependenciesPrepared;
            summary = "Python 工具文件存在。";
            return true;
        }

        public bool RunHealthCheck(ToolItem tool, AppSettings settings, out string report)
        {
            VerificationStage stage;
            string ver;
            return VerifyAfterDeploy(tool, settings, out stage, out report, out ver);
        }

        public string GetLaunchActionText(ToolItem tool)
        {
            return "运行 Python 工具";
        }
    }

    public class NodeToolAdapter : IToolAdapter
    {
        public string AdapterId { get { return "nodejs"; } }
        public string DisplayName { get { return "Node.js 项目适配器"; } }

        public bool MatchesTool(ToolItem tool)
        {
            return tool != null && tool.ProjectKind == ProjectKind.NodeJsProject;
        }

        public bool MatchesAnalysis(ProjectAnalysisResult analysis)
        {
            return analysis != null && analysis.InstallMethod == InstallMethod.NodeJsSourceBuild;
        }

        public bool VerifyAfterDeploy(ToolItem tool, AppSettings settings, out VerificationStage stage, out string summary, out string discoveredVersion)
        {
            stage = VerificationStage.EntryLocated;
            discoveredVersion = tool != null ? tool.InstalledVersion : string.Empty;
            if (tool == null || string.IsNullOrWhiteSpace(tool.TargetPath) || !File.Exists(tool.TargetPath))
            {
                summary = "Node.js 启动脚本不存在。";
                return false;
            }
            string srcDir = !string.IsNullOrWhiteSpace(tool.InstallDirectory) ? Path.Combine(tool.InstallDirectory, "src") : tool.WorkingDirectory;
            bool hasModules = !string.IsNullOrEmpty(srcDir) && Directory.Exists(Path.Combine(srcDir, "node_modules"));
            if (!hasModules)
            {
                summary = "缺少 node_modules 依赖目录，需要执行修复重装依赖。";
                return false;
            }
            stage = VerificationStage.DependenciesPrepared;
            summary = "Node.js 启动脚本及 node_modules 依赖就绪。";
            return true;
        }

        public bool RunHealthCheck(ToolItem tool, AppSettings settings, out string report)
        {
            VerificationStage stage;
            string ver;
            return VerifyAfterDeploy(tool, settings, out stage, out report, out ver);
        }

        public string GetLaunchActionText(ToolItem tool)
        {
            return "启动 Node.js 工具";
        }
    }

    public class WindowsInstallerAdapter : IToolAdapter
    {
        public string AdapterId { get { return "win_installer"; } }
        public string DisplayName { get { return "Windows 标准与多文件安装包适配器"; } }

        public bool MatchesTool(ToolItem tool)
        {
            return tool != null && tool.BehaviorKind == ToolBehaviorKind.GuiDesktop &&
                   !string.IsNullOrWhiteSpace(tool.InstallDirectory) &&
                   Directory.Exists(Path.Combine(tool.InstallDirectory, "downloads"));
        }

        public bool MatchesAnalysis(ProjectAnalysisResult analysis)
        {
            return analysis != null && analysis.InstallMethod == InstallMethod.WindowsInstallerExeOrMsi;
        }

        public bool VerifyAfterDeploy(ToolItem tool, AppSettings settings, out VerificationStage stage, out string summary, out string discoveredVersion)
        {
            stage = VerificationStage.EntryLocated;
            discoveredVersion = tool != null ? tool.InstalledVersion : string.Empty;
            if (tool == null || string.IsNullOrWhiteSpace(tool.TargetPath) || !File.Exists(tool.TargetPath))
            {
                summary = "未找到安装后的主程序文件。";
                return false;
            }
            string fileName = Path.GetFileName(tool.TargetPath);
            if (ProjectAnalyzerService.LooksLikeInstaller(fileName))
            {
                summary = "检测到当前登记路径仍是安装器程序 (" + fileName + ")，请执行“修复工具”以定位或重装真实主程序！";
                return false;
            }
            stage = VerificationStage.LaunchVerified;
            summary = "已验证主程序可执行文件：" + fileName;
            return true;
        }

        public bool RunHealthCheck(ToolItem tool, AppSettings settings, out string report)
        {
            VerificationStage stage;
            string ver;
            return VerifyAfterDeploy(tool, settings, out stage, out report, out ver);
        }

        public string GetLaunchActionText(ToolItem tool)
        {
            return "启动桌面程序";
        }
    }

    public class WindowsPortableAdapter : IToolAdapter
    {
        public string AdapterId { get { return "win_portable"; } }
        public string DisplayName { get { return "Windows 绿色便携软件适配器"; } }

        public bool MatchesTool(ToolItem tool)
        {
            return true;
        }

        public bool MatchesAnalysis(ProjectAnalysisResult analysis)
        {
            return true;
        }

        public bool VerifyAfterDeploy(ToolItem tool, AppSettings settings, out VerificationStage stage, out string summary, out string discoveredVersion)
        {
            stage = VerificationStage.EntryLocated;
            discoveredVersion = tool != null ? tool.InstalledVersion : string.Empty;
            if (tool == null)
            {
                summary = "工具为空。";
                return false;
            }
            tool.RefreshPathStatus();
            if (tool.IsPathBroken)
            {
                summary = "程序或目录路径失效：" + tool.TargetPath;
                return false;
            }
            stage = VerificationStage.LaunchVerified;
            summary = "程序入口路径及完整性检查正常。";
            return true;
        }

        public bool RunHealthCheck(ToolItem tool, AppSettings settings, out string report)
        {
            VerificationStage stage;
            string ver;
            return VerifyAfterDeploy(tool, settings, out stage, out report, out ver);
        }

        public string GetLaunchActionText(ToolItem tool)
        {
            if (tool != null && tool.BehaviorKind == ToolBehaviorKind.DeveloperLibrary) return "打开项目目录";
            if (tool != null && tool.ToolType == ToolType.Web) return "打开网页";
            if (tool != null && tool.ToolType == ToolType.Folder) return "打开文件夹";
            return "启动工具";
        }
    }
}
