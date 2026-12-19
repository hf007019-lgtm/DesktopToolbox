using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    /// <summary>
    /// 脱敏诊断报告生成器：聚合工具状态、环境检查、安装清单、日志及建议
    /// </summary>
    public static class DiagnosticReportService
    {
        public static string BuildReport(
            ToolItem focusTool,
            DataStoreService dataStore,
            AppSettings settings,
            string extraFailureContext)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("============================================================");
            sb.AppendLine("DesktopToolbox 诊断报告 (已自动执行敏感信息脱敏)");
            sb.AppendLine("============================================================");
            sb.AppendLine("生成时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("操作系统: " + Environment.OSVersion + (Environment.Is64BitOperatingSystem ? " (64-bit)" : " (32-bit)"));
            sb.AppendLine(".NET 版本: " + Environment.Version);
            sb.AppendLine("程序路径: " + MaskUserProfilePath(AppDomain.CurrentDomain.BaseDirectory));
            sb.AppendLine("数据目录: " + MaskUserProfilePath(dataStore != null ? dataStore.DataDirectory : ""));
            sb.AppendLine("托管工具目录: " + MaskUserProfilePath(settings != null ? settings.ManagedToolsRootDirectory : ""));
            sb.AppendLine();

            if (focusTool != null)
            {
                IToolAdapter adapter = ToolAdapterRegistry.FindForTool(focusTool);
                string healthReport;
                bool healthy = adapter.RunHealthCheck(focusTool, settings, out healthReport);

                sb.AppendLine("---- [1. 工具信息与状态] ----");
                sb.AppendLine("工具名称: " + focusTool.Name);
                sb.AppendLine("工具 ID: " + focusTool.Id);
                sb.AppendLine("GitHub 仓库: " + (string.IsNullOrWhiteSpace(focusTool.GitHubRepo) ? "（无 / 本地工具）" : focusTool.GitHubRepo));
                sb.AppendLine("来源地址: " + SensitiveMasker.MaskCommand(focusTool.SourceUrl));
                sb.AppendLine("已安装版本: " + (string.IsNullOrWhiteSpace(focusTool.InstalledVersion) ? "未知" : focusTool.InstalledVersion));
                sb.AppendLine("最新已知版本: " + (string.IsNullOrWhiteSpace(focusTool.LatestKnownVersion) ? "未知" : focusTool.LatestKnownVersion));
                sb.AppendLine("工具形态: " + focusTool.BehaviorBadgeText + " (" + focusTool.BehaviorKind + ")");
                sb.AppendLine("启动方式: " + focusTool.TypeBadgeText + " (" + focusTool.ToolType + ")");
                sb.AppendLine("部署状态: " + focusTool.DeploymentStatusText + " | 验证阶段: " + focusTool.VerifiedStageText);
                sb.AppendLine("适配器: " + adapter.DisplayName + " [" + adapter.AdapterId + "]");
                sb.AppendLine("目标入口: " + MaskUserProfilePath(focusTool.TargetPath));
                sb.AppendLine("工作目录: " + MaskUserProfilePath(focusTool.WorkingDirectory));
                sb.AppendLine("启动参数: " + SensitiveMasker.MaskCommand(focusTool.Arguments));
                sb.AppendLine("安装目录: " + MaskUserProfilePath(focusTool.InstallDirectory));
                sb.AppendLine("健康检查: " + (healthy ? "[正常] " : "[异常] ") + healthReport);
                if (!string.IsNullOrWhiteSpace(focusTool.CliCapabilitiesSummary))
                {
                    sb.AppendLine("CLI 能力摘要: " + focusTool.CliCapabilitiesSummary);
                }
                if (!string.IsNullOrWhiteSpace(focusTool.SourceTrustNote))
                {
                    sb.AppendLine("构建来源说明: " + focusTool.SourceTrustNote);
                }
                sb.AppendLine("部署摘要: " + focusTool.DeploymentSummary);
                sb.AppendLine();

                if (!string.IsNullOrWhiteSpace(focusTool.InstallDirectory) && Directory.Exists(focusTool.InstallDirectory))
                {
                    string manifestPath = Path.Combine(focusTool.InstallDirectory, "manifest.json");
                    sb.AppendLine("安装清单 manifest.json: " + (File.Exists(manifestPath) ? "存在" : "缺失"));
                    string downloadsDir = Path.Combine(focusTool.InstallDirectory, "downloads");
                    if (Directory.Exists(downloadsDir))
                    {
                        string[] dlFiles = Directory.GetFiles(downloadsDir);
                        sb.AppendLine("downloads 缓存文件数: " + dlFiles.Length);
                        for (int i = 0; i < dlFiles.Length; i++)
                        {
                            FileInfo fi = new FileInfo(dlFiles[i]);
                            sb.AppendLine(string.Format("  - {0} ({1} bytes)", fi.Name, fi.Length));
                        }
                    }
                    sb.AppendLine();
                }
            }

            if (!string.IsNullOrWhiteSpace(extraFailureContext))
            {
                sb.AppendLine("---- [2. 当前异常上下文] ----");
                sb.AppendLine(SensitiveMasker.MaskCommand(MaskUserProfilePath(extraFailureContext)));
                sb.AppendLine();
            }

            sb.AppendLine("---- [3. 运行环境检查] ----");
            int pyCount = settings != null && settings.PythonEnvironments != null ? settings.PythonEnvironments.Count : 0;
            sb.AppendLine("已配置 Python 环境数量: " + pyCount);
            NodeToolchainInfo node = NodeEnvService.DiscoverToolchain(settings);
            sb.AppendLine("Node.js 状态: " + node.Summary);
            sb.AppendLine();

            if (dataStore != null)
            {
                List<LaunchLogEntry> logs = dataStore.LoadLogs();
                sb.AppendLine("---- [4. 最近运行与错误日志 (最多 20 条)] ----");
                int shown = 0;
                for (int i = 0; i < logs.Count && shown < 20; i++)
                {
                    LaunchLogEntry e = logs[i];
                    if (focusTool != null && !string.IsNullOrEmpty(e.ToolId) &&
                        !string.Equals(e.ToolId, focusTool.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    shown++;
                    sb.AppendLine(string.Format("[{0}] {1} | 状态={2} | Exit={3} | 耗时={4}ms",
                        e.Timestamp, e.ToolName, e.StatusDisplay,
                        e.ExitCode.HasValue ? e.ExitCode.Value.ToString() : "-",
                        e.ElapsedMs));
                    sb.AppendLine("  命令: " + SensitiveMasker.MaskCommand(MaskUserProfilePath(e.MaskedCommand)));
                    sb.AppendLine("  工作目录: " + MaskUserProfilePath(e.WorkingDirectory));
                    if (!string.IsNullOrWhiteSpace(e.FailureStage))
                    {
                        sb.AppendLine("  失败阶段: " + e.FailureStage);
                    }
                    sb.AppendLine("  诊断: " + SensitiveMasker.MaskCommand(MaskUserProfilePath(e.DiagnosticMessage)));
                    if (!string.IsNullOrWhiteSpace(e.ResolutionAdvice))
                    {
                        sb.AppendLine("  建议: " + e.ResolutionAdvice);
                    }
                    if (!string.IsNullOrWhiteSpace(e.StandardError))
                    {
                        sb.AppendLine("  Stderr: " + SensitiveMasker.MaskCommand(e.StandardError));
                    }
                    if (!string.IsNullOrWhiteSpace(e.ExceptionChain))
                    {
                        sb.AppendLine("  异常链: " + SensitiveMasker.MaskCommand(e.ExceptionChain));
                    }
                }
                if (shown == 0)
                {
                    sb.AppendLine("（暂无匹配日志记录）");
                }
            }

            return sb.ToString();
        }

        private static string MaskUserProfilePath(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(userProfile) && userProfile.Length > 3)
                {
                    int idx = text.IndexOf(userProfile, StringComparison.OrdinalIgnoreCase);
                    while (idx >= 0)
                    {
                        text = text.Substring(0, idx) + @"%USERPROFILE%" + text.Substring(idx + userProfile.Length);
                        idx = text.IndexOf(userProfile, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            catch
            {
            }
            return text;
        }
    }
}
