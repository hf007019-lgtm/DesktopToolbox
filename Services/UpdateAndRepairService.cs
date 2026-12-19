using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    public class UpdateCheckResult
    {
        public bool Success { get; set; }
        public bool HasUpdate { get; set; }
        public string CurrentVersion { get; set; }
        public string LatestVersion { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// GitHub 工具版本检查、带回滚更新、环境修复与安全卸载服务
    /// </summary>
    public class UpdateAndRepairService
    {
        private readonly GitHubApiService _api = new GitHubApiService();

        public UpdateCheckResult CheckForUpdate(ToolItem tool, AppSettings settings)
        {
            if (tool == null)
            {
                return new UpdateCheckResult { Success = false, Message = "工具对象为空。" };
            }

            string owner, repo;
            string slugOrUrl = !string.IsNullOrWhiteSpace(tool.GitHubRepo) ? tool.GitHubRepo : tool.SourceUrl;
            if (!GitHubApiService.TryParseRepoUrl(slugOrUrl, out owner, out repo))
            {
                return new UpdateCheckResult { Success = false, Message = "该工具未关联有效的 GitHub 仓库地址。" };
            }

            try
            {
                string token = settings != null ? settings.GitHubToken : string.Empty;
                GitHubReleaseInfo latest = _api.FetchLatestRelease(owner, repo, token);
                if (latest == null || string.IsNullOrWhiteSpace(latest.TagName))
                {
                    return new UpdateCheckResult
                    {
                        Success = true,
                        HasUpdate = false,
                        CurrentVersion = tool.InstalledVersion,
                        LatestVersion = tool.InstalledVersion,
                        Message = "该仓库暂无正式 Release 版本（当前为源码分支部署，可通过“重新部署”同步最新代码）。"
                    };
                }

                string knownTag = string.IsNullOrWhiteSpace(tool.LatestKnownVersion) ? tool.InstalledVersion : tool.LatestKnownVersion;
                tool.LatestKnownVersion = latest.TagName;
                bool hasNew = !string.Equals(
                    (tool.InstalledVersion ?? "").Trim(),
                    latest.TagName.Trim(),
                    StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(
                    (knownTag ?? "").Trim(),
                    latest.TagName.Trim(),
                    StringComparison.OrdinalIgnoreCase);

                if (hasNew)
                {
                    tool.DeploymentStatus = DeploymentStatus.UpdateAvailable;
                    return new UpdateCheckResult
                    {
                        Success = true,
                        HasUpdate = true,
                        CurrentVersion = tool.InstalledVersion,
                        LatestVersion = latest.TagName,
                        Message = string.Format("发现新版本：{0}（当前已安装：{1}）",
                            latest.TagName, string.IsNullOrEmpty(tool.InstalledVersion) ? "未知" : tool.InstalledVersion)
                    };
                }

                if (tool.DeploymentStatus == DeploymentStatus.UpdateAvailable)
                {
                    tool.DeploymentStatus = DeploymentStatus.DeployedSuccess;
                }
                return new UpdateCheckResult
                {
                    Success = true,
                    HasUpdate = false,
                    CurrentVersion = tool.InstalledVersion,
                    LatestVersion = latest.TagName,
                    Message = "当前已是最新版本 (" + latest.TagName + ")。"
                };
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult { Success = false, Message = "检查更新失败：" + ex.Message };
            }
        }

        public DeploymentResult UpdateOrRepair(
            ToolItem existingTool,
            List<CategoryItem> categories,
            AppSettings settings,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            if (existingTool == null)
            {
                return new DeploymentResult { IsSuccess = false, FailedStep = "参数检查", ErrorMessage = "工具不存在。" };
            }

            string owner, repo;
            string slugOrUrl = !string.IsNullOrWhiteSpace(existingTool.GitHubRepo) ? existingTool.GitHubRepo : existingTool.SourceUrl;
            if (!GitHubApiService.TryParseRepoUrl(slugOrUrl, out owner, out repo))
            {
                return new DeploymentResult
                {
                    IsSuccess = false,
                    FailedStep = "解析来源",
                    ErrorMessage = "该工具未绑定有效的 GitHub 仓库。",
                    Suggestion = "请编辑工具补充 GitHub 仓库链接，或使用「重新指定位置」。"
                };
            }

            string rollbackBackupDir = string.Empty;
            string installDir = existingTool.InstallDirectory;
            if (string.IsNullOrWhiteSpace(installDir))
            {
                string root = (settings != null && !string.IsNullOrWhiteSpace(settings.ManagedToolsRootDirectory))
                    ? settings.ManagedToolsRootDirectory
                    : @"E:\APP\DesktopToolboxTools";
                installDir = Path.Combine(root, ProjectAnalyzerService.SanitizeDirectoryName(repo));
            }

            // 创建回滚快照目录（若原安装目录存在）
            if (Directory.Exists(installDir))
            {
                try
                {
                    string root = (settings != null && !string.IsNullOrWhiteSpace(settings.ManagedToolsRootDirectory))
                        ? settings.ManagedToolsRootDirectory
                        : @"E:\APP\DesktopToolboxTools";
                    string rollbackRoot = Path.Combine(root, "_rollback");
                    if (!Directory.Exists(rollbackRoot)) Directory.CreateDirectory(rollbackRoot);
                    rollbackBackupDir = Path.Combine(rollbackRoot,
                        ProjectAnalyzerService.SanitizeDirectoryName(repo) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                    CopyDirectory(installDir, rollbackBackupDir);
                }
                catch
                {
                    rollbackBackupDir = string.Empty;
                }
            }

            try
            {
                if (progress != null)
                {
                    progress(new DeployProgressInfo
                    {
                        StepIndex = 1,
                        TotalSteps = 8,
                        StepTitle = "正在获取最新 GitHub 项目信息...",
                        DetailText = owner + "/" + repo,
                        ProgressPercent = 10,
                        IsIndeterminate = true
                    });
                }

                string token = settings != null ? settings.GitHubToken : string.Empty;
                GitHubRepoInfo repoInfo = _api.FetchRepoMetadata(owner, repo, token, ct);

                if (progress != null)
                {
                    progress(new DeployProgressInfo
                    {
                        StepIndex = 2,
                        TotalSteps = 8,
                        StepTitle = "正在分析项目安装方案...",
                        DetailText = repoInfo.FullName,
                        ProgressPercent = 20,
                        IsIndeterminate = true
                    });
                }

                ProjectAnalyzerService analyzer = new ProjectAnalyzerService(_api);
                ProjectAnalysisResult analysis = analyzer.Analyze(repoInfo, categories, settings);
                analysis.InstallDirectory = installDir;

                DeploymentEngine engine = new DeploymentEngine();
                DeploymentResult result = engine.Deploy(
                    analysis,
                    existingTool.CategoryId,
                    existingTool.CategoryName,
                    settings,
                    ct,
                    progress);

                if (result.IsSuccess && result.Tool != null)
                {
                    // 保留原有用户偏好及统计数据
                    ToolItem updated = result.Tool;
                    updated.Id = existingTool.Id;
                    updated.IsFavorite = existingTool.IsFavorite;
                    updated.LaunchCount = existingTool.LaunchCount;
                    updated.CreatedAt = existingTool.CreatedAt;
                    updated.LastUsedAt = existingTool.LastUsedAt;
                    updated.SortOrder = existingTool.SortOrder;
                    updated.Arguments = existingTool.Arguments;
                    if (existingTool.Tags != null && existingTool.Tags.Count > 0)
                    {
                        updated.Tags = new List<string>(existingTool.Tags);
                    }
                    if (existingTool.EnvironmentVariables != null && existingTool.EnvironmentVariables.Count > 0)
                    {
                        updated.EnvironmentVariables = new Dictionary<string, string>(existingTool.EnvironmentVariables);
                    }
                    result.Tool = updated;

                    // 部署成功后清理回滚临时目录
                    if (!string.IsNullOrEmpty(rollbackBackupDir) && Directory.Exists(rollbackBackupDir))
                    {
                        try { Directory.Delete(rollbackBackupDir, true); } catch { }
                    }
                    return result;
                }

                // 失败自动回滚
                RestoreRollback(rollbackBackupDir, installDir);
                return result;
            }
            catch (Exception ex)
            {
                RestoreRollback(rollbackBackupDir, installDir);
                return new DeploymentResult
                {
                    IsSuccess = false,
                    FailedStep = "更新/修复异常",
                    ErrorMessage = ex.Message + "（已自动回滚保留原版本）",
                    Suggestion = "请检查网络或查看日志详情。"
                };
            }
        }

        public static bool SafeUninstallManagedTool(ToolItem tool, AppSettings settings, out string message)
        {
            message = string.Empty;
            if (tool == null || !tool.IsManagedByToolbox || string.IsNullOrWhiteSpace(tool.InstallDirectory))
            {
                message = "该工具并非由工具箱自动部署管理，为防止误删本地文件，仅支持从列表中移除记录。";
                return false;
            }

            string managedRoot = (settings != null && !string.IsNullOrWhiteSpace(settings.ManagedToolsRootDirectory))
                ? settings.ManagedToolsRootDirectory
                : @"E:\APP\DesktopToolboxTools";

            try
            {
                string fullRoot = Path.GetFullPath(managedRoot).TrimEnd('\\') + "\\";
                string fullTarget = Path.GetFullPath(tool.InstallDirectory).TrimEnd('\\') + "\\";

                // 严格校验：必须严格位于统一工具管理目录的子目录下
                if (!fullTarget.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fullTarget, fullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    message = "安全校验拦截：工具目录不在受控工具管理根目录内，已取消目录删除。";
                    return false;
                }

                if (Directory.Exists(tool.InstallDirectory))
                {
                    Directory.Delete(tool.InstallDirectory, true);
                }
                message = "已卸载程序并清理专属目录：" + tool.InstallDirectory;
                return true;
            }
            catch (Exception ex)
            {
                message = "清理安装目录时部分文件被占用或失败：" + ex.Message;
                return false;
            }
        }

        private static void RestoreRollback(string backupDir, string targetDir)
        {
            if (string.IsNullOrEmpty(backupDir) || !Directory.Exists(backupDir)) return;
            try
            {
                if (Directory.Exists(targetDir))
                {
                    // 保留 downloads 目录中已下载的安装包分卷文件，仅恢复其余程序目录
                    string[] subDirs = Directory.GetDirectories(targetDir);
                    for (int i = 0; i < subDirs.Length; i++)
                    {
                        if (!string.Equals(Path.GetFileName(subDirs[i]), "downloads", StringComparison.OrdinalIgnoreCase))
                        {
                            Directory.Delete(subDirs[i], true);
                        }
                    }
                    string[] files = Directory.GetFiles(targetDir);
                    for (int i = 0; i < files.Length; i++)
                    {
                        File.Delete(files[i]);
                    }
                }
                CopyDirectory(backupDir, targetDir);
                Directory.Delete(backupDir, true);
            }
            catch
            {
            }
        }

        private static void CopyDirectory(string src, string dst)
        {
            if (!Directory.Exists(dst)) Directory.CreateDirectory(dst);
            string[] files = Directory.GetFiles(src);
            for (int i = 0; i < files.Length; i++)
            {
                File.Copy(files[i], Path.Combine(dst, Path.GetFileName(files[i])), true);
            }
            string[] dirs = Directory.GetDirectories(src);
            for (int i = 0; i < dirs.Length; i++)
            {
                // 跳过 downloads 缓存目录，避免复制数 GB 安装包分卷并保留断点下载文件
                if (string.Equals(Path.GetFileName(dirs[i]), "downloads", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                CopyDirectory(dirs[i], Path.Combine(dst, Path.GetFileName(dirs[i])));
            }
        }
    }
}
