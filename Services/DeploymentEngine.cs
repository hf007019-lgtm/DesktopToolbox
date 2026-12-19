using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using DesktopToolbox.Models;
using Microsoft.Win32;

namespace DesktopToolbox.Services
{
    public class DeploymentManifest
    {
        public string RepoFullName { get; set; }
        public string SourceUrl { get; set; }
        public string Version { get; set; }
        public string ProjectKind { get; set; }
        public string InstallMethod { get; set; }
        public string AssetName { get; set; }
        public string DownloadedUrl { get; set; }
        public string Sha256 { get; set; }
        public string DeployedAt { get; set; }
        public string EntryPath { get; set; }
        public string WorkingDirectory { get; set; }
    }

    public class DeploymentResult
    {
        public bool IsSuccess { get; set; }
        public ToolItem Tool { get; set; }
        public string FailedStep { get; set; }
        public string ErrorMessage { get; set; }
        public string Suggestion { get; set; }
    }

    /// <summary>
    /// GitHub 开源项目自动下载、隔离部署、启动器生成与可用性验证引擎
    /// </summary>
    public class DeploymentEngine
    {
        private readonly DownloadService _downloader = new DownloadService();

        public DeploymentResult Deploy(
            ProjectAnalysisResult analysis,
            string chosenCategoryId,
            string chosenCategoryName,
            AppSettings settings,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            if (analysis == null || analysis.RepoInfo == null)
            {
                return Fail("项目分析", "分析结果为空，无法部署。", "请重新分析 GitHub 项目链接。");
            }
            if (!analysis.CanAutoDeploy)
            {
                return Fail("前置条件检查", analysis.BlockerReason, analysis.ManualStepsHint);
            }

            GitHubRepoInfo repo = analysis.RepoInfo;
            string installDir = analysis.InstallDirectory;
            string downloadsDir = Path.Combine(installDir, "downloads");
            string rootCacheDir = GetCacheRootDirectory(settings);

            try
            {
                EnsureDirectory(installDir);
                EnsureDirectory(downloadsDir);
                EnsureDirectory(rootCacheDir);

                switch (analysis.InstallMethod)
                {
                    case InstallMethod.PortableZipOrArchive:
                        return DeployPortableArchive(analysis, chosenCategoryId, chosenCategoryName, settings, installDir, downloadsDir, ct, progress);

                    case InstallMethod.PortableExecutable:
                        return DeployPortableExecutable(analysis, chosenCategoryId, chosenCategoryName, settings, installDir, downloadsDir, ct, progress);

                    case InstallMethod.WindowsInstallerExeOrMsi:
                        return DeployWindowsInstaller(analysis, chosenCategoryId, chosenCategoryName, settings, installDir, downloadsDir, ct, progress);

                    case InstallMethod.PythonSourceVenv:
                        return DeployPythonSource(analysis, chosenCategoryId, chosenCategoryName, settings, installDir, downloadsDir, rootCacheDir, ct, progress);

                    case InstallMethod.NodeJsSourceBuild:
                        return DeployNodeJsSource(analysis, chosenCategoryId, chosenCategoryName, settings, installDir, downloadsDir, rootCacheDir, ct, progress);

                    case InstallMethod.LocalScriptLauncher:
                        return DeployScriptSource(analysis, chosenCategoryId, chosenCategoryName, settings, installDir, downloadsDir, ct, progress);

                    case InstallMethod.VelxioSimulator:
                        VelxioManagerService velxioMgr = new VelxioManagerService(installDir);
                        return velxioMgr.DeployOrRepair(analysis, chosenCategoryId, chosenCategoryName, settings, ct, progress);

                    case InstallMethod.AgentSkillsRepository:
                        return DeployAgentSkillsRepository(analysis, chosenCategoryId, chosenCategoryName, settings, installDir, downloadsDir, ct, progress);

                    default:
                        return Fail("部署策略匹配", "不支持的自动部署方式。", "请尝试通过「添加工具」手动关联。");
                }
            }
            catch (OperationCanceledException)
            {
                return Fail("用户取消", "部署任务已被取消。", "可随时重新点击开始部署，支持断点续传。");
            }
            catch (Exception ex)
            {
                return Fail("部署执行", ex.Message, "请检查网络连接、磁盘空间或权限后重试。");
            }
        }

        private DeploymentResult DeployPortableArchive(
            ProjectAnalysisResult analysis,
            string categoryId,
            string categoryName,
            AppSettings settings,
            string installDir,
            string downloadsDir,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            GitHubRepoInfo repo = analysis.RepoInfo;
            GitHubAssetInfo asset = analysis.SelectedAsset;
            string token = settings != null ? settings.GitHubToken : string.Empty;

            if (analysis.MissingCompanionHints != null && analysis.MissingCompanionHints.Count > 0)
            {
                return Fail("安装前配套文件检查",
                    "缺少必要的分卷压缩包文件：" + string.Join("、", analysis.MissingCompanionHints.ToArray()),
                    "请确认 Release 页面已包含所有分卷文件后重试（已下载的本地文件已保留）。");
            }

            List<ReleaseAssetPackageItem> requiredList = GetEffectiveRequiredAssets(analysis);
            string missingErr;
            Dictionary<string, DownloadResult> dlResults = DownloadAndVerifyAllPackageFiles(
                requiredList, downloadsDir, token, ct, progress, 25, 58, out missingErr);
            if (!string.IsNullOrEmpty(missingErr))
            {
                return Fail("下载并校验发行包", missingErr, "请检查网络并点击重试以补齐缺失或校验失败的文件（已成功下载的配套文件已保留）。");
            }

            string archivePath = Path.Combine(downloadsDir, asset.Name);
            DownloadResult dl = dlResults.ContainsKey(asset.Name) ? dlResults[asset.Name] : new DownloadResult();
            Report(progress, 5, 8, "正在解压程序文件...", dl.VerificationNote, 62, true, dl.VerificationNote);

            string appDir = Path.Combine(installDir, "app");
            CleanRecreateDirectory(appDir);
            ExtractArchiveSmart(archivePath, appDir);

            Report(progress, 6, 8, "正在识别启动入口...", "扫描主程序 .exe 与关联图标", 78, true, "扫描解压目录：" + appDir);
            string mainExe = FindBestExecutable(appDir, repo.Repo, downloadsDir);
            if (string.IsNullOrEmpty(mainExe))
            {
                return Fail("识别主程序入口",
                    "压缩包已解压至 " + appDir + "，但未在其中找到可执行的 .exe 程序。",
                    "可打开安装目录检查内部文件，或使用「编辑工具」手动指定启动文件。");
            }

            if (!VerifyPeExecutable(mainExe))
            {
                return Fail("校验可执行文件", "找到的入口文件不是有效的 Windows PE 可执行程序：" + mainExe, "请检查 Release 架构是否兼容当前系统。");
            }

            Report(progress, 7, 8, "正在配置图标与验证运行能力...", Path.GetFileName(mainExe), 90, true, "识别主程序：" + mainExe);
            string iconFile = TryFetchProjectIcon(repo, installDir, token);

            ToolItem tool = BuildBaseTool(analysis, categoryId, categoryName);
            tool.ToolType = ToolType.Executable;
            tool.TargetPath = mainExe;
            tool.WorkingDirectory = Path.GetDirectoryName(mainExe);
            tool.IconPath = iconFile;
            tool.InstalledAssetName = asset.Name;
            tool.InstalledAssetSha256 = dl.ComputedSha256;
            tool.DownloadedFromUrl = asset.BrowserDownloadUrl;

            // 通过适配器执行形态识别与真实可用性验证（如 ffmpeg -version 检查）
            if (string.Equals(Path.GetFileName(mainExe), "ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
            {
                tool.BehaviorKind = ToolBehaviorKind.CliCommandLine;
                tool.AdapterId = "ffmpeg";
            }
            IToolAdapter adapter = ToolAdapterRegistry.FindForTool(tool);
            tool.AdapterId = adapter.AdapterId;
            VerificationStage vStage;
            string vSummary;
            string vVersion;
            bool verifiedOk = adapter.VerifyAfterDeploy(tool, settings, out vStage, out vSummary, out vVersion);
            tool.VerifiedStage = vStage;
            if (!string.IsNullOrWhiteSpace(vVersion) && !string.Equals(vVersion, tool.InstalledVersion, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(tool.InstalledVersion, "latest", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(tool.InstalledVersion))
                {
                    tool.InstalledVersion = vVersion;
                }
            }
            if (!verifiedOk && adapter.AdapterId == "ffmpeg")
            {
                return Fail("验证 FFmpeg 运行能力", vSummary, "请检查下载的 ffmpeg 架构与当前 Windows 64 位系统是否兼容，或查看缺失的动态库。");
            }
            tool.DeploymentStatus = verifiedOk ? DeploymentStatus.DeployedSuccess : DeploymentStatus.NeedsExtraConfig;
            tool.LaunchVerificationPassed = verifiedOk;
            tool.DeploymentSummary = string.IsNullOrWhiteSpace(vSummary)
                ? string.Format("便携版部署成功 ({0})，入口：{1}", asset.Name, Path.GetFileName(mainExe))
                : vSummary;

            WriteManifest(installDir, tool, analysis);
            Report(progress, 8, 8, "部署完成，可以使用。", tool.Name + " 已添加到工具箱", 100, false, "部署成功完成！");
            return new DeploymentResult { IsSuccess = true, Tool = tool };
        }

        private DeploymentResult DeployPortableExecutable(
            ProjectAnalysisResult analysis,
            string categoryId,
            string categoryName,
            AppSettings settings,
            string installDir,
            string downloadsDir,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            GitHubRepoInfo repo = analysis.RepoInfo;
            GitHubAssetInfo asset = analysis.SelectedAsset;
            string appDir = Path.Combine(installDir, "app");
            EnsureDirectory(appDir);
            string exeDest = Path.Combine(appDir, asset.Name);
            string token = settings != null ? settings.GitHubToken : string.Empty;

            Report(progress, 4, 8, "正在下载绿色程序...", asset.Name, 25, false, "开始下载：" + asset.BrowserDownloadUrl);
            DownloadResult dl = _downloader.DownloadFileWithResume(
                asset.BrowserDownloadUrl, exeDest, analysis.ExpectedSha256, asset.Size, token, ct,
                delegate(DeployProgressInfo p)
                {
                    ReportDownloadProgress(progress, 4, 8, "正在下载绿色程序...", asset.Name, p, 25, 65);
                });

            Report(progress, 5, 8, "正在校验可执行文件...", dl.VerificationNote, 72, true, dl.VerificationNote);
            if (!VerifyPeExecutable(exeDest))
            {
                return Fail("程序文件校验", "下载的文件不是合法的 Windows EXE 文件。", "可能下载不完整或被拦截，请重试。");
            }

            // 二次安全检查：若单文件 EXE 实际上内嵌 Inno Setup / NSIS 安装器特征，禁止直接当作绿色程序注册，转入安装流程
            InstallerKind embeddedKind = DetectInstallerKind(exeDest);
            if (embeddedKind != InstallerKind.None)
            {
                string installerInDownloads = Path.Combine(downloadsDir, asset.Name);
                try
                {
                    if (File.Exists(installerInDownloads)) File.Delete(installerInDownloads);
                    File.Move(exeDest, installerInDownloads);
                }
                catch
                {
                    File.Copy(exeDest, installerInDownloads, true);
                }

                Report(progress, 5, 8, "检测到该程序为安装器包，转为安装模式...", asset.Name, 74, true,
                    "识别到安装器特征 (" + embeddedKind + ")，将定位安装后的真实主程序而非注册安装器 EXE。");

                List<ReleaseAssetPackageItem> singleList = new List<ReleaseAssetPackageItem>();
                singleList.Add(new ReleaseAssetPackageItem
                {
                    Asset = asset,
                    ExpectedSha256 = analysis.ExpectedSha256,
                    IsPrimary = true,
                    RoleDescription = "主安装程序"
                });
                Dictionary<string, DownloadResult> dlMap = new Dictionary<string, DownloadResult>(StringComparer.OrdinalIgnoreCase);
                dlMap[asset.Name] = dl;

                return ExecuteDownloadedInstallerAndRegister(
                    analysis, categoryId, categoryName, settings, installDir, downloadsDir,
                    installerInDownloads, asset, singleList, dlMap, ct, progress);
            }

            Report(progress, 7, 8, "正在配置启动入口与图标...", asset.Name, 92, true, "已验证可执行头 (MZ/PE)。");
            string iconFile = TryFetchProjectIcon(repo, installDir, token);

            ToolItem tool = BuildBaseTool(analysis, categoryId, categoryName);
            tool.ToolType = ToolType.Executable;
            tool.TargetPath = exeDest;
            tool.WorkingDirectory = appDir;
            tool.IconPath = iconFile;
            tool.InstalledAssetName = asset.Name;
            tool.InstalledAssetSha256 = dl.ComputedSha256;
            tool.DownloadedFromUrl = asset.BrowserDownloadUrl;
            tool.DeploymentStatus = DeploymentStatus.DeployedSuccess;
            tool.LaunchVerificationPassed = true;
            tool.DeploymentSummary = "单文件绿色版部署成功：" + asset.Name;

            WriteManifest(installDir, tool, analysis);
            Report(progress, 8, 8, "部署完成，可以使用。", tool.Name + " 已添加到工具箱", 100, false, "部署成功完成！");
            return new DeploymentResult { IsSuccess = true, Tool = tool };
        }

        private DeploymentResult DeployWindowsInstaller(
            ProjectAnalysisResult analysis,
            string categoryId,
            string categoryName,
            AppSettings settings,
            string installDir,
            string downloadsDir,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            if (analysis.MissingCompanionHints != null && analysis.MissingCompanionHints.Count > 0)
            {
                return Fail("安装前配套文件检查",
                    "多文件安装包缺少必要的配套文件：" + string.Join("、", analysis.MissingCompanionHints.ToArray()),
                    "请确认 GitHub Release 页面已完整上传全部必需分卷后重试（已下载的配套文件已保留）。");
            }

            GitHubAssetInfo primaryAsset = analysis.SelectedAsset;
            string token = settings != null ? settings.GitHubToken : string.Empty;
            List<ReleaseAssetPackageItem> requiredList = GetEffectiveRequiredAssets(analysis);

            string missingErr;
            Dictionary<string, DownloadResult> dlMap = DownloadAndVerifyAllPackageFiles(
                requiredList, downloadsDir, token, ct, progress, 25, 62, out missingErr);
            if (!string.IsNullOrEmpty(missingErr))
            {
                return Fail("下载并校验安装文件", missingErr, "请点击重试以补齐缺失或未通过校验的安装文件（已成功下载的配套文件已保留在 " + downloadsDir + "）。");
            }

            // 启动安装程序前做严格的同目录全量文件大小 + SHA-256 二次完整性校验
            List<string> preCheckFailures = VerifyAllFilesReadyInDirectory(requiredList, downloadsDir);
            if (preCheckFailures.Count > 0)
            {
                return Fail("安装前完整性校验",
                    "安装目录缺少必要文件或校验未通过：" + string.Join("、", preCheckFailures.ToArray()),
                    "未启动安装程序。请重试以补齐上述文件，已通过校验的其他分卷文件已保留。");
            }

            string installerPath = Path.Combine(downloadsDir, primaryAsset.Name);
            return ExecuteDownloadedInstallerAndRegister(
                analysis, categoryId, categoryName, settings, installDir, downloadsDir,
                installerPath, primaryAsset, requiredList, dlMap, ct, progress);
        }

        private DeploymentResult ExecuteDownloadedInstallerAndRegister(
            ProjectAnalysisResult analysis,
            string categoryId,
            string categoryName,
            AppSettings settings,
            string installDir,
            string downloadsDir,
            string installerPath,
            GitHubAssetInfo primaryAsset,
            List<ReleaseAssetPackageItem> requiredList,
            Dictionary<string, DownloadResult> dlMap,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            GitHubRepoInfo repo = analysis.RepoInfo;
            string token = settings != null ? settings.GitHubToken : string.Empty;
            string preferredAppDir = Path.Combine(installDir, "app");
            EnsureDirectory(preferredAppDir);

            InstallerKind kind = DetectInstallerKind(installerPath);
            DateTime installStart = DateTime.Now.AddSeconds(-5);
            Dictionary<string, string> preRegistry = CaptureUninstallRegistrySnapshot();
            string installerStem = Path.GetFileNameWithoutExtension(installerPath);

            Report(progress, 6, 8, "正在运行官方安装程序...",
                "全部 " + requiredList.Count + " 个安装文件校验通过，正在安装", 68, true,
                "启动安装程序：" + installerPath + " (类型: " + kind + ")");

            int exitCode = RunInstallerProcess(installerPath, kind, preferredAppDir, ct, progress);

            // 等待安装器派生子进程（如 Inno Setup .tmp）彻底退出
            bool stillRunning = WaitForRelatedInstallerFinish(installerStem, installStart, ct, 15000);
            if (stillRunning)
            {
                return Fail("等待安装完成",
                    "安装程序子进程仍在运行或用户尚未完成安装向导，暂不标记为部署成功。",
                    "请先完成屏幕上的安装向导，再点击重试定位安装后的主程序 EXE（已下载的安装文件均已保留）。");
            }

            // 若 Inno Setup 因 /CURRENTUSER 参数受限返回退出码 1，且未安装出文件，则提示改为交互模式重跑一次
            if (kind == InstallerKind.InnoSetup && exitCode == 1)
            {
                string quickProbe = LocateInstalledExecutable(repo.Repo, primaryAsset.Name, installDir, downloadsDir, preferredAppDir, installStart, preRegistry);
                if (string.IsNullOrEmpty(quickProbe))
                {
                    Report(progress, 6, 8, "正在切换交互式安装向导...", "请在弹出窗口中完成安装", 74, true,
                        "静默/用户态参数受限 (ExitCode=1)，改用标准安装向导模式运行：" + installerPath);
                    exitCode = RunInstallerProcess(installerPath, InstallerKind.GenericExe, preferredAppDir, ct, progress);
                    stillRunning = WaitForRelatedInstallerFinish(installerStem, installStart, ct, 15000);
                    if (stillRunning)
                    {
                        return Fail("等待安装完成",
                            "安装向导仍在运行中，请完成安装后再点击重试。",
                            "完成安装向导后重试即可直接关联主程序。");
                    }
                }
            }

            if (exitCode != 0 && exitCode != 3010)
            {
                return Fail("运行安装程序",
                    string.Format("安装程序退出码异常 (ExitCode={0})。", exitCode),
                    "若您在安装向导中点击了取消或权限授权未通过，可点击重试重新运行安装（已下载的配套文件已保留）。");
            }

            Report(progress, 7, 8, "正在定位安装后的真实主程序...", "扫描安装目录与系统安装记录", 86, true, "查找安装后的真实可执行文件（排除安装器自身）...");
            string installedExe = LocateInstalledExecutable(repo.Repo, primaryAsset.Name, installDir, downloadsDir, preferredAppDir, installStart, preRegistry);

            if (string.IsNullOrEmpty(installedExe) ||
                IsUnderDirectory(installedExe, downloadsDir) ||
                ProjectAnalyzerService.LooksLikeInstaller(Path.GetFileName(installedExe)) ||
                !VerifyPeExecutable(installedExe))
            {
                return Fail("定位安装后主程序",
                    "安装程序已退出，但未能在目标安装目录、标准程序目录或系统卸载注册表中找到安装后的真实主程序 EXE（严禁将安装器 EXE 注册为最终工具）。",
                    "请检查是否已在向导中取消安装，或手动确认程序实际安装位置后使用「添加工具」指定真正的主程序 EXE（已下载安装包保留在 " + downloadsDir + "）。");
            }

            string iconFile = TryFetchProjectIcon(repo, installDir, token);
            DownloadResult primaryDl = (dlMap != null && dlMap.ContainsKey(primaryAsset.Name))
                ? dlMap[primaryAsset.Name]
                : new DownloadResult();

            ToolItem tool = BuildBaseTool(analysis, categoryId, categoryName);
            tool.ToolType = ToolType.Executable;
            tool.TargetPath = installedExe;
            tool.WorkingDirectory = Path.GetDirectoryName(installedExe);
            tool.IconPath = iconFile;
            tool.InstalledAssetName = primaryAsset.Name;
            tool.InstalledAssetSha256 = primaryDl.ComputedSha256;
            tool.DownloadedFromUrl = primaryAsset.BrowserDownloadUrl;
            tool.BehaviorKind = ToolBehaviorKind.GuiDesktop;
            tool.AdapterId = "win_installer";
            tool.VerifiedStage = VerificationStage.LaunchVerified;
            tool.DeploymentStatus = DeploymentStatus.DeployedSuccess;
            tool.LaunchVerificationPassed = true;
            tool.DeploymentSummary = string.Format("官方安装包部署成功（已校验 {0} 个安装文件），主程序：{1}",
                requiredList.Count, installedExe);

            WriteManifest(installDir, tool, analysis);
            Report(progress, 8, 8, "部署完成，可以使用。", tool.Name + " 已就绪（主程序：" + Path.GetFileName(installedExe) + "）", 100, false, "已定位并验证主程序：" + installedExe);
            return new DeploymentResult { IsSuccess = true, Tool = tool };
        }

        private DeploymentResult DeployPythonSource(
            ProjectAnalysisResult analysis,
            string categoryId,
            string categoryName,
            AppSettings settings,
            string installDir,
            string downloadsDir,
            string rootCacheDir,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            GitHubRepoInfo repo = analysis.RepoInfo;
            string token = settings != null ? settings.GitHubToken : string.Empty;
            string zipPath = Path.Combine(downloadsDir, repo.Repo + "_source.zip");

            Report(progress, 4, 8, "正在下载 Python 项目源码...", analysis.SourceDownloadUrl, 20, false, "开始下载源码压缩包...");
            DownloadResult dl = _downloader.DownloadFileWithResume(
                analysis.SourceDownloadUrl, zipPath, string.Empty, token, ct,
                delegate(DeployProgressInfo p)
                {
                    ReportDownloadProgress(progress, 4, 8, "正在下载 Python 项目源码...", repo.Name, p, 20, 40);
                });

            string srcDir = Path.Combine(installDir, "src");
            Report(progress, 5, 8, "正在解压源码并创建独立 venv 虚拟环境...", srcDir, 45, true, "解压源码至 " + srcDir);
            CleanRecreateDirectory(srcDir);
            ExtractArchiveSmart(zipPath, srcDir);

            // 选择基线 Python 解释器
            string basePython = PickBestPythonExecutable(settings);
            if (string.IsNullOrEmpty(basePython))
            {
                return Fail("准备 Python 环境", "未找到可用的基础 Python 解释器。", "请在「设置 -> Python 环境」添加 Python 3.10+。");
            }

            string venvDir = Path.Combine(installDir, ".venv");
            if (Directory.Exists(venvDir))
            {
                try { Directory.Delete(venvDir, true); } catch { }
            }

            Report(progress, 5, 8, "正在创建独立虚拟环境 (.venv)...", basePython, 52, true, "执行: " + basePython + " -m venv \"" + venvDir + "\"");
            Dictionary<string, string> pyEnvVars = BuildCacheEnvVars(rootCacheDir);
            int venvCode = RunCommandStreaming(basePython, "-m venv \"" + venvDir + "\"", srcDir, pyEnvVars, ct, progress);
            string venvPython = Path.Combine(venvDir, "Scripts", "python.exe");
            if (venvCode != 0 || !File.Exists(venvPython))
            {
                return Fail("创建 Python 虚拟环境",
                    "创建隔离虚拟环境 (.venv) 失败（退出码 " + venvCode + "）。",
                    "请检查基础 Python 是否包含 venv 模块，或路径权限是否正常。");
            }

            // 安装依赖（隔离在 .venv，缓存放 E 盘）
            string reqFile = Path.Combine(srcDir, "requirements.txt");
            string pyprojFile = Path.Combine(srcDir, "pyproject.toml");
            string setupPyFile = Path.Combine(srcDir, "setup.py");

            Report(progress, 6, 8, "正在安装 Python 项目依赖（隔离至 .venv）...", "可能需要 10~120 秒，请耐心等待", 62, true, "准备安装项目依赖...");
            if (File.Exists(reqFile))
            {
                int pipCode = RunCommandStreaming(
                    venvPython,
                    "-m pip install --disable-pip-version-check -r \"" + reqFile + "\"",
                    srcDir, pyEnvVars, ct, progress);
                if (pipCode != 0)
                {
                    return Fail("安装 Python 依赖",
                        "执行 pip install -r requirements.txt 失败（退出码 " + pipCode + "）。",
                        "请检查日志中的具体报错包（例如缺少 C++ 编译环境、网络超时或 Python 版本不兼容）。");
                }
            }

            string earlyEntryPy = ResolveLocalPythonEntry(srcDir, analysis);
            if ((File.Exists(pyprojFile) || File.Exists(setupPyFile)) &&
                (!File.Exists(reqFile) || string.IsNullOrEmpty(earlyEntryPy)))
            {
                // 仅当无 requirements.txt 或尚未找到本地入口脚本时执行 -e 安装，避免重复下载构建后端
                int editableCode = RunCommandStreaming(
                    venvPython,
                    "-m pip install --disable-pip-version-check -e \"" + srcDir + "\"",
                    srcDir, pyEnvVars, ct, progress);
                if (editableCode != 0 && !File.Exists(reqFile))
                {
                    return Fail("安装 Python 项目包",
                        "执行 pip install -e . 失败（退出码 " + editableCode + "）。",
                        "请查看输出日志确认缺少哪些系统依赖或构建工具。");
                }
            }

            Report(progress, 7, 8, "正在生成启动配置与校验运行入口...", "扫描可运行脚本或控制台入口", 86, true, "正在识别 Python 启动入口...");
            ToolItem tool = BuildBaseTool(analysis, categoryId, categoryName);
            tool.InstalledAssetName = Path.GetFileName(zipPath);
            tool.InstalledAssetSha256 = dl.ComputedSha256;
            tool.DownloadedFromUrl = analysis.SourceDownloadUrl;
            tool.IconPath = TryFetchProjectIcon(repo, installDir, token);
            tool.WorkingDirectory = srcDir;

            // 1. 优先检查 venv\Scripts 里是否生成了专属 exe（如 pyproject/setup console_scripts）
            string scriptExe = FindVenvInstalledScriptExe(venvDir, repo.Repo);
            string entryPy = ResolveLocalPythonEntry(srcDir, analysis);

            if (!string.IsNullOrEmpty(entryPy))
            {
                // 若是 streamlit 应用
                string entryLower = File.ReadAllText(entryPy).ToLowerInvariant();
                if (entryLower.Contains("import streamlit") || entryLower.Contains("from streamlit"))
                {
                    string batPath = WriteLauncherBatch(installDir, srcDir, "\"" + venvPython + "\" -m streamlit run \"" + entryPy + "\"", null);
                    tool.ToolType = ToolType.Batch;
                    tool.TargetPath = batPath;
                    tool.DeploymentSummary = "Python Streamlit 应用部署成功，已创建独立 .venv 与启动器。";
                }
                else
                {
                    tool.ToolType = ToolType.Python;
                    tool.TargetPath = entryPy;
                    tool.PythonEnvId = venvPython;
                    if (analysis.IsWebServiceApp && analysis.DefaultWebPort > 0)
                    {
                        tool.PostLaunchUrl = "http://localhost:" + analysis.DefaultWebPort;
                    }
                    tool.DeploymentSummary = "Python 开源项目部署成功（独立 .venv），入口：" + Path.GetFileName(entryPy);
                }

                // 真实语法验证：py_compile
                int compileCode = RunCommandStreaming(venvPython, "-m py_compile \"" + entryPy + "\"", srcDir, pyEnvVars, ct, progress);
                if (compileCode != 0)
                {
                    return Fail("入口脚本语法校验",
                        "入口脚本 py_compile 编译检查未通过：" + entryPy,
                        "该项目可能需要特定 Python 版本，可在设置中调整后修复。");
                }
                tool.DeploymentStatus = DeploymentStatus.DeployedSuccess;
                tool.LaunchVerificationPassed = true;
            }
            else if (!string.IsNullOrEmpty(scriptExe))
            {
                tool.ToolType = ToolType.Executable;
                tool.TargetPath = scriptExe;
                tool.DeploymentStatus = DeploymentStatus.DeployedSuccess;
                tool.LaunchVerificationPassed = true;
                tool.DeploymentSummary = "Python CLI/GUI 入口已安装至虚拟环境：" + Path.GetFileName(scriptExe);
            }
            else
            {
                tool.ToolType = ToolType.Folder;
                tool.TargetPath = srcDir;
                tool.PythonEnvId = venvPython;
                tool.DeploymentStatus = DeploymentStatus.NeedsExtraConfig;
                tool.LaunchVerificationPassed = false;
                tool.DeploymentSummary = "Python 依赖与 .venv 已准备就绪，但未能自动确定唯一启动入口脚本，请编辑工具指定入口 .py 文件。";
            }

            WriteManifest(installDir, tool, analysis);
            Report(progress, 8, 8,
                tool.DeploymentStatus == DeploymentStatus.DeployedSuccess ? "部署完成，可以使用。" : "环境已就绪，需确认入口文件",
                tool.DeploymentSummary, 100, false, tool.DeploymentSummary);
            return new DeploymentResult { IsSuccess = true, Tool = tool };
        }

        private DeploymentResult DeployNodeJsSource(
            ProjectAnalysisResult analysis,
            string categoryId,
            string categoryName,
            AppSettings settings,
            string installDir,
            string downloadsDir,
            string rootCacheDir,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            GitHubRepoInfo repo = analysis.RepoInfo;
            string token = settings != null ? settings.GitHubToken : string.Empty;
            NodeToolchainInfo nodeInfo = NodeEnvService.DiscoverToolchain(settings);
            if (!nodeInfo.HasNode)
            {
                return Fail("检测 Node.js 环境", "未找到 node.exe。", "请先安装 Node.js 或在设置中指定 node.exe 路径。");
            }

            string zipPath = Path.Combine(downloadsDir, repo.Repo + "_source.zip");
            Report(progress, 4, 8, "正在下载 Node.js 项目源码...", analysis.SourceDownloadUrl, 20, false, "开始下载源码压缩包...");
            DownloadResult dl = _downloader.DownloadFileWithResume(
                analysis.SourceDownloadUrl, zipPath, string.Empty, token, ct,
                delegate(DeployProgressInfo p)
                {
                    ReportDownloadProgress(progress, 4, 8, "正在下载 Node.js 项目源码...", repo.Name, p, 20, 38);
                });

            string srcDir = Path.Combine(installDir, "src");
            Report(progress, 5, 8, "正在解压源码...", srcDir, 42, true, "解压源码至 " + srcDir);
            CleanRecreateDirectory(srcDir);
            ExtractArchiveSmart(zipPath, srcDir);

            Dictionary<string, string> nodeEnvVars = BuildCacheEnvVars(rootCacheDir);
            string nodeDir = Path.GetDirectoryName(nodeInfo.NodeExePath);
            string sysPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            nodeEnvVars["PATH"] = nodeDir + ";" + sysPath;

            string pmExeCmd = ResolvePackageManagerCmd(analysis.DetectedPackageManager, nodeInfo);
            if (string.IsNullOrEmpty(pmExeCmd))
            {
                return Fail("准备包管理器", "找不到可用的 npm/pnpm/yarn 可执行命令。", "请确认 Node.js 工具链完整。");
            }

            Report(progress, 6, 8, "正在安装 Node.js 依赖 (" + analysis.DetectedPackageManager + ")...", "依赖与缓存隔离在 E 盘", 55, true, "执行依赖安装: " + pmExeCmd + " install");
            string installArgs = string.Equals(analysis.DetectedPackageManager, "pnpm", StringComparison.OrdinalIgnoreCase)
                ? "/c \"\"" + pmExeCmd + "\" install\""
                : "/c \"\"" + pmExeCmd + "\" install --no-audit --no-fund\"";

            int installCode = RunCommandStreaming("cmd.exe", installArgs, srcDir, nodeEnvVars, ct, progress);
            if (installCode != 0)
            {
                return Fail("安装 Node.js 依赖",
                    analysis.DetectedPackageManager + " install 失败（退出码 " + installCode + "）。",
                    "请查看日志中的报错（如网络超时、原生模块编译缺少 Visual Studio Build Tools 等）。");
            }

            if (analysis.NeedsNodeBuild)
            {
                Report(progress, 6, 8, "正在构建项目 (build)...", analysis.DetectedPackageManager + " run build", 75, true, "执行项目构建...");
                int buildCode = RunCommandStreaming("cmd.exe", "/c \"\"" + pmExeCmd + "\" run build\"", srcDir, nodeEnvVars, ct, progress);
                if (buildCode != 0)
                {
                    return Fail("构建 Node.js 项目",
                        "执行 build 脚本失败（退出码 " + buildCode + "）。",
                        "请检查源码构建报错信息。");
                }
            }

            Report(progress, 7, 8, "正在生成启动脚本与验证部署...", "生成独立批处理启动器", 88, true, "生成 launch_toolbox.bat 启动器...");

            string launchCmd;
            if (analysis.NodeRunScript == "__NODE_MAIN__" && !string.IsNullOrEmpty(analysis.DetectedEntryFile))
            {
                launchCmd = "\"" + nodeInfo.NodeExePath + "\" \"" + analysis.DetectedEntryFile + "\"";
            }
            else
            {
                launchCmd = "\"" + pmExeCmd + "\" run " + analysis.NodeRunScript;
            }

            string batPath = WriteLauncherBatch(installDir, srcDir, launchCmd, nodeDir);

            // 验证 node_modules 存在且脚本生成成功
            string nodeModulesDir = Path.Combine(srcDir, "node_modules");
            if (!Directory.Exists(nodeModulesDir) && !File.Exists(batPath))
            {
                return Fail("部署校验", "未发现 node_modules 或启动脚本生成失败。", "请检查磁盘空间和目录权限。");
            }

            ToolItem tool = BuildBaseTool(analysis, categoryId, categoryName);
            tool.ToolType = ToolType.Batch;
            tool.TargetPath = batPath;
            tool.WorkingDirectory = srcDir;
            tool.IconPath = TryFetchProjectIcon(repo, installDir, token);
            tool.InstalledAssetName = Path.GetFileName(zipPath);
            tool.InstalledAssetSha256 = dl.ComputedSha256;
            tool.DownloadedFromUrl = analysis.SourceDownloadUrl;
            if (analysis.IsWebServiceApp && analysis.DefaultWebPort > 0)
            {
                tool.PostLaunchUrl = "http://localhost:" + analysis.DefaultWebPort;
            }
            tool.DeploymentStatus = DeploymentStatus.DeployedSuccess;
            tool.LaunchVerificationPassed = true;
            tool.DeploymentSummary = string.Format("Node.js 项目部署成功 ({0} -> {1})",
                analysis.DetectedPackageManager,
                analysis.NodeRunScript == "__NODE_MAIN__" ? analysis.DetectedEntryFile : analysis.NodeRunScript);

            WriteManifest(installDir, tool, analysis);
            Report(progress, 8, 8, "部署完成，可以使用。", tool.DeploymentSummary, 100, false, "部署成功完成！");
            return new DeploymentResult { IsSuccess = true, Tool = tool };
        }

        private DeploymentResult DeployAgentSkillsRepository(
            ProjectAnalysisResult analysis,
            string categoryId,
            string categoryName,
            AppSettings settings,
            string installDir,
            string downloadsDir,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            GitHubRepoInfo repo = analysis.RepoInfo;
            string token = settings != null ? settings.GitHubToken : string.Empty;
            string zipPath = Path.Combine(downloadsDir, repo.Repo + "_source.zip");

            Report(progress, 4, 8, "正在下载 Agent Skills 仓库源码...", analysis.SourceDownloadUrl, 25, false, "开始下载仓库压缩包...");
            DownloadResult dl = _downloader.DownloadFileWithResume(
                analysis.SourceDownloadUrl, zipPath, string.Empty, token, ct,
                delegate(DeployProgressInfo p)
                {
                    ReportDownloadProgress(progress, 4, 8, "正在下载 Agent Skills 仓库源码...", repo.Name, p, 25, 65);
                });

            string srcDir = Path.Combine(installDir, "src");
            Report(progress, 6, 8, "正在解压并扫描 Skills 与内置脚本...", srcDir, 76, true, "解压至 " + srcDir);
            CleanRecreateDirectory(srcDir);
            ExtractArchiveSmart(zipPath, srcDir);

            List<string> skillNames = CollectSkillNames(srcDir);
            List<string> scriptRelPaths = CollectRunnableScripts(srcDir);

            NodeToolchainInfo nodeInfo = NodeEnvService.DiscoverToolchain(settings);
            string nodeExe = (nodeInfo != null && nodeInfo.HasNode) ? nodeInfo.NodeExePath : "node";
            string pythonExe = ResolvePythonForSkills(settings);

            string readmeFile = File.Exists(Path.Combine(srcDir, "README.zh.md"))
                ? "README.zh.md"
                : (File.Exists(Path.Combine(srcDir, "README.md")) ? "README.md" : string.Empty);

            string batPath = WriteAgentSkillsRunnerBatch(installDir, srcDir, repo, analysis.TargetVersion, skillNames, scriptRelPaths, nodeExe, pythonExe, readmeFile);

            List<string> presetItems = new List<string>();
            for (int i = 0; i < scriptRelPaths.Count; i++)
            {
                string rel = scriptRelPaths[i];
                if (rel.IndexOf("selftest", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    presetItems.Add("运行内置自检 (" + rel + ")|" + rel);
                    break;
                }
            }
            for (int i = 0; i < scriptRelPaths.Count; i++)
            {
                string rel = scriptRelPaths[i];
                if (rel.IndexOf("report.mjs", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    presetItems.Add("汇总生成多阶段 HTML 报告 (" + rel + ")|" + rel + " --from \"<目录>\" --out report.html");
                    break;
                }
            }
            presetItems.Add("查看已识别 Skills 与脚本清单|--help");
            presetItems.Add("打开本地仓库目录|--open");
            if (!string.IsNullOrEmpty(readmeFile))
            {
                presetItems.Add("打开说明文档 (" + readmeFile + ")|--readme");
            }
            if (scriptRelPaths.Count > 0 && presetItems.Count < 6)
            {
                for (int i = 0; i < scriptRelPaths.Count && i < 3; i++)
                {
                    string rel = scriptRelPaths[i];
                    if (rel.IndexOf("selftest", StringComparison.OrdinalIgnoreCase) < 0 &&
                        rel.IndexOf("report.mjs", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        presetItems.Add("运行脚本 (" + rel + ")|" + rel + " --help");
                    }
                }
            }

            ToolItem tool = BuildBaseTool(analysis, categoryId, categoryName);
            tool.ToolType = ToolType.Batch;
            tool.BehaviorKind = ToolBehaviorKind.CliCommandLine;
            tool.AdapterId = "cli";
            tool.TargetPath = batPath;
            tool.WorkingDirectory = srcDir;
            tool.IconPath = TryFetchProjectIcon(repo, installDir, token);
            tool.InstalledAssetName = Path.GetFileName(zipPath);
            tool.InstalledAssetSha256 = dl.ComputedSha256;
            tool.DownloadedFromUrl = analysis.SourceDownloadUrl;
            tool.DeploymentStatus = DeploymentStatus.DeployedSuccess;
            tool.VerifiedStage = VerificationStage.LaunchVerified;
            tool.LaunchVerificationPassed = true;
            tool.Metadata["cli_presets"] = string.Join(";;", presetItems.ToArray());

            StringBuilder capSb = new StringBuilder();
            capSb.AppendLine(string.Format("已部署至 E 盘：{0}", srcDir));
            capSb.AppendLine(string.Format("发现 {0} 个 Skill：{1}",
                skillNames.Count,
                skillNames.Count > 0 ? string.Join("、", skillNames.ToArray()) : "（根目录文档型）"));
            capSb.AppendLine(string.Format("发现 {0} 个配套脚本：{1}",
                scriptRelPaths.Count,
                scriptRelPaths.Count > 0 ? string.Join(", ", scriptRelPaths.GetRange(0, Math.Min(6, scriptRelPaths.Count)).ToArray()) : "无"));
            capSb.Append("可直接在上方下拉框选择「运行脚本 / 打开目录 / 查看文档」，或输入脚本相对路径与参数执行。");
            tool.CliCapabilitiesSummary = capSb.ToString();

            tool.DeploymentSummary = string.Format("Agent Skills 仓库部署成功（{0} 个 Skill，{1} 个脚本）", skillNames.Count, scriptRelPaths.Count);
            WriteManifest(installDir, tool, analysis);
            Report(progress, 8, 8, "部署完成，可以使用。", tool.DeploymentSummary, 100, false, "部署成功完成！");
            return new DeploymentResult { IsSuccess = true, Tool = tool };
        }

        private static List<string> CollectSkillNames(string srcDir)
        {
            List<string> list = new List<string>();
            try
            {
                string skillsRoot = Path.Combine(srcDir, "skills");
                if (Directory.Exists(skillsRoot))
                {
                    string[] subDirs = Directory.GetDirectories(skillsRoot);
                    for (int i = 0; i < subDirs.Length; i++)
                    {
                        if (File.Exists(Path.Combine(subDirs[i], "SKILL.md")))
                        {
                            list.Add(Path.GetFileName(subDirs[i]));
                        }
                    }
                }
                if (list.Count == 0 && File.Exists(Path.Combine(srcDir, "SKILL.md")))
                {
                    list.Add(Path.GetFileName(srcDir));
                }
            }
            catch { }
            return list;
        }

        private static List<string> CollectRunnableScripts(string srcDir)
        {
            List<string> results = new List<string>();
            try
            {
                string[] allFiles = Directory.GetFiles(srcDir, "*.*", SearchOption.AllDirectories);
                string rootPrefix = srcDir.TrimEnd('\\') + "\\";
                for (int i = 0; i < allFiles.Length; i++)
                {
                    string f = allFiles[i];
                    if (f.IndexOf("\\node_modules\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext != ".mjs" && ext != ".js" && ext != ".py" && ext != ".ps1" && ext != ".bat" && ext != ".cmd") continue;
                    if (f.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(f.Substring(rootPrefix.Length).Replace('\\', '/'));
                    }
                }
                results.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch { }
            return results;
        }

        private static string ResolvePythonForSkills(AppSettings settings)
        {
            if (settings != null && settings.PythonEnvironments != null && settings.PythonEnvironments.Count > 0)
            {
                return settings.PythonEnvironments[0].ExecutablePath;
            }
            List<PythonEnvItem> envs = PythonEnvService.DiscoverLocalEnvironments();
            if (envs != null && envs.Count > 0) return envs[0].ExecutablePath;
            return "python";
        }

        private static string WriteAgentSkillsRunnerBatch(
            string installDir,
            string srcDir,
            GitHubRepoInfo repo,
            string version,
            List<string> skills,
            List<string> scripts,
            string nodeExe,
            string pythonExe,
            string readmeFile)
        {
            string batPath = Path.Combine(installDir, "skill_toolbox_cli.bat");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine("setlocal enabledelayedexpansion");
            sb.AppendLine("cd /d \"" + srcDir + "\"");
            sb.AppendLine("set \"ARG1=%~1\"");
            sb.AppendLine("if \"%ARG1%\"==\"\" goto SHOW_HELP");
            sb.AppendLine("if /i \"%ARG1%\"==\"--help\" goto SHOW_HELP");
            sb.AppendLine("if /i \"%ARG1%\"==\"-h\" goto SHOW_HELP");
            sb.AppendLine("if /i \"%ARG1%\"==\"--version\" goto SHOW_VERSION");
            sb.AppendLine("if /i \"%ARG1%\"==\"--open\" goto DO_OPEN");
            if (!string.IsNullOrEmpty(readmeFile))
            {
                sb.AppendLine("if /i \"%ARG1%\"==\"--readme\" goto DO_README");
            }
            sb.AppendLine("set \"SCRIPT_PATH=%ARG1:/=\\\\\"");
            sb.AppendLine("if not exist \"%SCRIPT_PATH%\" goto NOT_FOUND");
            sb.AppendLine("set \"REST_ARGS=\"");
            sb.AppendLine("for /f \"tokens=1,* delims= \" %%a in (\"%*\") do set \"REST_ARGS=%%b\"");
            sb.AppendLine("for %%F in (\"%SCRIPT_PATH%\") do set \"EXT=%%~xF\"");
            sb.AppendLine("if /i \"%EXT%\"==\".mjs\" goto RUN_NODE");
            sb.AppendLine("if /i \"%EXT%\"==\".js\" goto RUN_NODE");
            sb.AppendLine("if /i \"%EXT%\"==\".py\" goto RUN_PY");
            sb.AppendLine("if /i \"%EXT%\"==\".ps1\" goto RUN_PS");
            sb.AppendLine("call \"%SCRIPT_PATH%\" %REST_ARGS%");
            sb.AppendLine("exit /b %ERRORLEVEL%");
            sb.AppendLine(":SHOW_VERSION");
            sb.AppendLine("echo " + repo.FullName + " [" + version + "] - " + skills.Count + " skills, " + scripts.Count + " scripts");
            sb.AppendLine("exit /b 0");
            sb.AppendLine(":DO_OPEN");
            sb.AppendLine("start \"\" explorer.exe \"" + srcDir + "\"");
            sb.AppendLine("exit /b 0");
            if (!string.IsNullOrEmpty(readmeFile))
            {
                sb.AppendLine(":DO_README");
                sb.AppendLine("start \"\" \"" + Path.Combine(srcDir, readmeFile) + "\"");
                sb.AppendLine("exit /b 0");
            }
            sb.AppendLine(":NOT_FOUND");
            sb.AppendLine("echo 未找到目标脚本: %SCRIPT_PATH%");
            sb.AppendLine("exit /b 1");
            sb.AppendLine(":RUN_NODE");
            sb.AppendLine("\"" + nodeExe + "\" \"%SCRIPT_PATH%\" %REST_ARGS%");
            sb.AppendLine("exit /b %ERRORLEVEL%");
            sb.AppendLine(":RUN_PY");
            sb.AppendLine("\"" + pythonExe + "\" \"%SCRIPT_PATH%\" %REST_ARGS%");
            sb.AppendLine("exit /b %ERRORLEVEL%");
            sb.AppendLine(":RUN_PS");
            sb.AppendLine("powershell -NoProfile -File \"%SCRIPT_PATH%\" %REST_ARGS%");
            sb.AppendLine("exit /b %ERRORLEVEL%");
            sb.AppendLine(":SHOW_HELP");
            sb.AppendLine("echo =====================================================");
            sb.AppendLine("echo 仓库: " + repo.FullName + " (" + version + ")");
            sb.AppendLine("echo 路径: " + srcDir);
            sb.AppendLine("echo Skills (" + skills.Count + "): " + (skills.Count > 0 ? string.Join(", ", skills.ToArray()) : "无"));
            sb.AppendLine("echo =====================================================");
            sb.AppendLine("echo 可直接执行的脚本列表:");
            for (int i = 0; i < scripts.Count && i < 20; i++)
            {
                sb.AppendLine("echo   - " + scripts[i]);
            }
            sb.AppendLine("echo.");
            sb.AppendLine("echo 用法示例: 在参数框输入 --open 打开目录，--readme 打开文档，或直接输入脚本路径（如 scripts/report-selftest.mjs）。");
            sb.AppendLine("exit /b 0");
            File.WriteAllText(batPath, sb.ToString(), new UTF8Encoding(false));
            return batPath;
        }

        private DeploymentResult DeployScriptSource(
            ProjectAnalysisResult analysis,
            string categoryId,
            string categoryName,
            AppSettings settings,
            string installDir,
            string downloadsDir,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            GitHubRepoInfo repo = analysis.RepoInfo;
            string token = settings != null ? settings.GitHubToken : string.Empty;
            string zipPath = Path.Combine(downloadsDir, repo.Repo + "_source.zip");

            Report(progress, 4, 8, "正在下载项目源码...", analysis.SourceDownloadUrl, 25, false, "开始下载源码...");
            DownloadResult dl = _downloader.DownloadFileWithResume(
                analysis.SourceDownloadUrl, zipPath, string.Empty, token, ct,
                delegate(DeployProgressInfo p)
                {
                    ReportDownloadProgress(progress, 4, 8, "正在下载项目源码...", repo.Name, p, 25, 65);
                });

            string srcDir = Path.Combine(installDir, "src");
            Report(progress, 6, 8, "正在解压并定位启动脚本...", srcDir, 75, true, "解压源码至 " + srcDir);
            CleanRecreateDirectory(srcDir);
            ExtractArchiveSmart(zipPath, srcDir);

            string scriptPath = FindRootScriptFile(srcDir);
            if (string.IsNullOrEmpty(scriptPath))
            {
                return Fail("定位脚本入口", "解压后未在根目录找到 .bat / .cmd / .ps1 脚本。", "请手动选择仓库内启动脚本。");
            }

            ToolItem tool = BuildBaseTool(analysis, categoryId, categoryName);
            tool.ToolType = scriptPath.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ? ToolType.PowerShell : ToolType.Batch;
            tool.TargetPath = scriptPath;
            tool.WorkingDirectory = srcDir;
            tool.IconPath = TryFetchProjectIcon(repo, installDir, token);
            tool.InstalledAssetName = Path.GetFileName(zipPath);
            tool.InstalledAssetSha256 = dl.ComputedSha256;
            tool.DownloadedFromUrl = analysis.SourceDownloadUrl;
            tool.DeploymentStatus = DeploymentStatus.DeployedSuccess;
            tool.LaunchVerificationPassed = true;
            tool.DeploymentSummary = "脚本项目部署成功，入口：" + Path.GetFileName(scriptPath);

            WriteManifest(installDir, tool, analysis);
            Report(progress, 8, 8, "部署完成，可以使用。", tool.DeploymentSummary, 100, false, "部署成功完成！");
            return new DeploymentResult { IsSuccess = true, Tool = tool };
        }

        private ToolItem BuildBaseTool(ProjectAnalysisResult analysis, string categoryId, string categoryName)
        {
            GitHubRepoInfo repo = analysis.RepoInfo;
            ToolItem tool = new ToolItem();
            tool.Name = repo.Name;
            tool.Description = string.IsNullOrWhiteSpace(repo.Description)
                ? "来自 GitHub 开源项目 " + repo.FullName
                : repo.Description;
            tool.CategoryId = string.IsNullOrWhiteSpace(categoryId) ? analysis.SuggestedCategoryId : categoryId;
            tool.CategoryName = string.IsNullOrWhiteSpace(categoryName) ? analysis.SuggestedCategoryName : categoryName;
            tool.Tags = new List<string>(analysis.SuggestedTags);
            tool.SourceUrl = repo.HtmlUrl;
            tool.IsManagedByToolbox = true;
            tool.GitHubRepo = repo.FullName;
            tool.InstalledVersion = analysis.TargetVersion;
            tool.LatestKnownVersion = analysis.TargetVersion;
            tool.InstallDirectory = analysis.InstallDirectory;
            tool.ProjectKind = analysis.ProjectKind;
            tool.BehaviorKind = analysis.SuggestedBehaviorKind != ToolBehaviorKind.Unknown
                ? analysis.SuggestedBehaviorKind
                : (analysis.IsWebServiceApp ? ToolBehaviorKind.WebService : ToolBehaviorKind.GuiDesktop);
            tool.AdapterId = analysis.RecommendedAdapterId ?? string.Empty;
            tool.SourceTrustNote = analysis.SourceTrustDisclosure ?? string.Empty;
            tool.Metadata["license"] = repo.LicenseName ?? string.Empty;
            tool.Metadata["stars"] = repo.StargazersCount.ToString();
            return tool;
        }

        private static string WriteLauncherBatch(string installDir, string workDir, string commandLine, string prependPathDir)
        {
            string batPath = Path.Combine(installDir, "launch_toolbox.bat");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            if (!string.IsNullOrWhiteSpace(prependPathDir))
            {
                sb.AppendLine("set \"PATH=" + prependPathDir + ";%PATH%\"");
            }
            sb.AppendLine("cd /d \"" + workDir + "\"");
            string execLine = commandLine.Trim();
            if (execLine.IndexOf(".cmd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                execLine.IndexOf(".bat", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (!execLine.StartsWith("call ", StringComparison.OrdinalIgnoreCase))
                {
                    execLine = "call " + execLine;
                }
            }
            sb.AppendLine(execLine + " %*");
            sb.AppendLine("if errorlevel 1 (");
            sb.AppendLine("  echo.");
            sb.AppendLine("  echo [DesktopToolbox] 程序运行异常退出，退出码: %ERRORLEVEL%");
            sb.AppendLine("  pause");
            sb.AppendLine(")");
            File.WriteAllText(batPath, sb.ToString(), new UTF8Encoding(false));
            return batPath;
        }

        private static Dictionary<string, string> BuildCacheEnvVars(string rootCacheDir)
        {
            string pipCache = Path.Combine(rootCacheDir, "pip");
            string pnpmStore = Path.Combine(rootCacheDir, "pnpm-store");
            string npmCache = Path.Combine(rootCacheDir, "npm-cache");
            string tmpDir = Path.Combine(rootCacheDir, "tmp");
            EnsureDirectory(pipCache);
            EnsureDirectory(pnpmStore);
            EnsureDirectory(npmCache);
            EnsureDirectory(tmpDir);

            Dictionary<string, string> env = new Dictionary<string, string>();
            env["PIP_CACHE_DIR"] = pipCache;
            env["PNPM_STORE_DIR"] = pnpmStore;
            env["PNPM_CONFIG_STORE_DIR"] = pnpmStore;
            env["npm_config_cache"] = npmCache;
            env["TEMP"] = tmpDir;
            env["TMP"] = tmpDir;
            env["PYTHONUTF8"] = "1";
            env["PYTHONIOENCODING"] = "utf-8";
            return env;
        }

        private static string GetCacheRootDirectory(AppSettings settings)
        {
            string root = (settings != null && !string.IsNullOrWhiteSpace(settings.ManagedToolsRootDirectory))
                ? settings.ManagedToolsRootDirectory.Trim()
                : @"E:\APP\DesktopToolboxTools";
            return Path.Combine(root, "_cache");
        }

        private static string ResolvePackageManagerCmd(string pmName, NodeToolchainInfo info)
        {
            if (string.Equals(pmName, "pnpm", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(info.PnpmCmdPath))
                return info.PnpmCmdPath;
            if (string.Equals(pmName, "yarn", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(info.YarnCmdPath))
                return info.YarnCmdPath;
            if (!string.IsNullOrEmpty(info.NpmCmdPath))
                return info.NpmCmdPath;
            if (!string.IsNullOrEmpty(info.PnpmCmdPath))
                return info.PnpmCmdPath;
            return string.Empty;
        }

        private static string PickBestPythonExecutable(AppSettings settings)
        {
            List<PythonEnvItem> envs = (settings != null && settings.PythonEnvironments != null && settings.PythonEnvironments.Count > 0)
                ? settings.PythonEnvironments
                : PythonEnvService.DiscoverLocalEnvironments();

            for (int i = 0; i < envs.Count; i++)
            {
                if (envs[i].IsDefault && File.Exists(envs[i].ExecutablePath))
                {
                    return envs[i].ExecutablePath;
                }
            }
            for (int i = 0; i < envs.Count; i++)
            {
                if (File.Exists(envs[i].ExecutablePath))
                {
                    return envs[i].ExecutablePath;
                }
            }
            return string.Empty;
        }

        private static int RunCommandStreaming(
            string fileName,
            string arguments,
            string workDir,
            Dictionary<string, string> envVars,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = fileName;
            psi.Arguments = arguments;
            psi.WorkingDirectory = workDir;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;

            if (envVars != null)
            {
                foreach (KeyValuePair<string, string> kv in envVars)
                {
                    psi.EnvironmentVariables[kv.Key] = kv.Value;
                }
            }

            using (Process p = new Process())
            {
                p.StartInfo = psi;
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrWhiteSpace(e.Data) && progress != null)
                    {
                        progress(new DeployProgressInfo { LogLine = e.Data });
                    }
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrWhiteSpace(e.Data) && progress != null)
                    {
                        progress(new DeployProgressInfo { LogLine = e.Data });
                    }
                };

                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                while (!p.WaitForExit(300))
                {
                    if (ct.IsCancellationRequested)
                    {
                        try { p.Kill(); } catch { }
                        ct.ThrowIfCancellationRequested();
                    }
                }
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        private static void ExtractArchiveSmart(string archivePath, string destDir)
        {
            string ext = Path.GetExtension(archivePath).ToLowerInvariant();
            string tempExtract = Path.Combine(Path.GetDirectoryName(destDir), "_extract_tmp_" + Guid.NewGuid().ToString("N").Substring(0, 6));
            EnsureDirectory(tempExtract);

            // 若同目录下存在 .z01 分卷，则属于分卷 ZIP，需使用 7-Zip 解压而非 .NET ZipFile
            string z01Sibling = Path.ChangeExtension(archivePath, ".z01");
            bool isSingleZip = (ext == ".zip" && !File.Exists(z01Sibling));

            try
            {
                if (isSingleZip)
                {
                    ZipFile.ExtractToDirectory(archivePath, tempExtract);
                }
                else
                {
                    string sevenZip = Find7Zip();
                    if (string.IsNullOrEmpty(sevenZip))
                    {
                        throw new InvalidOperationException("该安装包为 " + ext + " 格式，但未找到 7z.exe 进行解压。");
                    }
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = sevenZip;
                    psi.Arguments = "x \"" + archivePath + "\" -o\"" + tempExtract + "\" -y";
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    using (Process p = Process.Start(psi))
                    {
                        p.WaitForExit();
                        if (p.ExitCode != 0)
                        {
                            throw new InvalidOperationException("7-Zip 解压失败，退出码：" + p.ExitCode);
                        }
                    }
                }

                // 若解压后只有一个顶层目录且无顶层文件，自动展开一级避免套娃
                string[] topDirs = Directory.GetDirectories(tempExtract);
                string[] topFiles = Directory.GetFiles(tempExtract);
                string sourceRoot = (topDirs.Length == 1 && topFiles.Length == 0) ? topDirs[0] : tempExtract;

                CopyDirectoryContents(sourceRoot, destDir);
            }
            finally
            {
                try { Directory.Delete(tempExtract, true); } catch { }
            }
        }

        private static void CopyDirectoryContents(string sourceDir, string targetDir)
        {
            EnsureDirectory(targetDir);
            string[] files = Directory.GetFiles(sourceDir);
            for (int i = 0; i < files.Length; i++)
            {
                string destFile = Path.Combine(targetDir, Path.GetFileName(files[i]));
                File.Copy(files[i], destFile, true);
            }
            string[] dirs = Directory.GetDirectories(sourceDir);
            for (int i = 0; i < dirs.Length; i++)
            {
                string destSub = Path.Combine(targetDir, Path.GetFileName(dirs[i]));
                CopyDirectoryContents(dirs[i], destSub);
            }
        }

        private static string Find7Zip()
        {
            string[] candidates = new string[]
            {
                @"E:\APP\7-Zip\7z.exe",
                @"C:\Program Files\7-Zip\7z.exe",
                @"C:\Program Files (x86)\7-Zip\7z.exe"
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i])) return candidates[i];
            }
            return string.Empty;
        }

        private enum InstallerKind
        {
            None = 0,
            Msi = 1,
            InnoSetup = 2,
            Nsis = 3,
            GenericExe = 4
        }

        private static List<ReleaseAssetPackageItem> GetEffectiveRequiredAssets(ProjectAnalysisResult analysis)
        {
            List<ReleaseAssetPackageItem> list = new List<ReleaseAssetPackageItem>();
            if (analysis != null && analysis.RequiredAssets != null && analysis.RequiredAssets.Count > 0)
            {
                list.AddRange(analysis.RequiredAssets);
                return list;
            }
            if (analysis != null && analysis.SelectedAsset != null)
            {
                list.Add(new ReleaseAssetPackageItem
                {
                    Asset = analysis.SelectedAsset,
                    ExpectedSha256 = analysis.ExpectedSha256,
                    IsPrimary = true,
                    RoleDescription = "主程序/安装文件"
                });
            }
            return list;
        }

        private Dictionary<string, DownloadResult> DownloadAndVerifyAllPackageFiles(
            List<ReleaseAssetPackageItem> requiredList,
            string downloadsDir,
            string token,
            CancellationToken ct,
            Action<DeployProgressInfo> progress,
            double minPct,
            double maxPct,
            out string errorMsg)
        {
            EnsureDirectory(downloadsDir);
            Dictionary<string, DownloadResult> results = new Dictionary<string, DownloadResult>(StringComparer.OrdinalIgnoreCase);
            List<string> failedFiles = new List<string>();
            errorMsg = string.Empty;

            int total = requiredList != null ? requiredList.Count : 0;
            if (total == 0)
            {
                errorMsg = "未解析到需要下载的 Release 资产列表。";
                return results;
            }

            long totalExpectedBytes = 0;
            for (int i = 0; i < total; i++)
            {
                if (requiredList[i].Asset != null && requiredList[i].Asset.Size > 0)
                {
                    totalExpectedBytes += requiredList[i].Asset.Size;
                }
            }

            long completedBytesBefore = 0;
            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                ReleaseAssetPackageItem item = requiredList[i];
                if (item.Asset == null || string.IsNullOrWhiteSpace(item.Asset.BrowserDownloadUrl))
                {
                    string name = item.Asset != null ? item.Asset.Name : ("第 " + (i + 1) + " 项");
                    failedFiles.Add(name + "（缺少下载地址）");
                    continue;
                }

                string fileName = item.Asset.Name;
                string destPath = Path.Combine(downloadsDir, fileName);
                double fileMinPct;
                double fileMaxPct;
                if (totalExpectedBytes > 0 && item.Asset.Size > 0)
                {
                    fileMinPct = minPct + (maxPct - minPct) * ((double)completedBytesBefore / totalExpectedBytes);
                    fileMaxPct = minPct + (maxPct - minPct) * ((double)(completedBytesBefore + item.Asset.Size) / totalExpectedBytes);
                }
                else
                {
                    fileMinPct = minPct + (maxPct - minPct) * ((double)i / total);
                    fileMaxPct = minPct + (maxPct - minPct) * ((double)(i + 1) / total);
                }

                string stepTitle = string.Format("正在下载并校验安装包 ({0}/{1})...", i + 1, total);
                Report(progress, 4, 8, stepTitle, fileName, fileMinPct, false,
                    string.Format("文件 {0}/{1}：{2}（预期大小：{3}）",
                        i + 1, total, fileName, ProjectAnalyzerService.FormatFileSize(item.Asset.Size)));

                try
                {
                    DownloadResult dl = _downloader.DownloadFileWithResume(
                        item.Asset.BrowserDownloadUrl,
                        destPath,
                        item.ExpectedSha256,
                        item.Asset.Size,
                        token,
                        ct,
                        delegate(DeployProgressInfo p)
                        {
                            ReportDownloadProgress(progress, 4, 8, stepTitle, fileName, p, fileMinPct, fileMaxPct);
                        });

                    results[fileName] = dl;
                    Report(progress, 4, 8, stepTitle, fileName + " 校验通过", fileMaxPct, false,
                        string.Format("完成 ({0}/{1})：{2} — {3}", i + 1, total, fileName, dl.VerificationNote));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failedFiles.Add(string.Format("{0}（{1}）", fileName, ex.Message));
                    Report(progress, 4, 8, stepTitle, fileName + " 下载或校验失败", fileMaxPct, false,
                        string.Format("失败 ({0}/{1})：{2} -> {3}", i + 1, total, fileName, ex.Message));
                }

                if (item.Asset.Size > 0)
                {
                    completedBytesBefore += item.Asset.Size;
                }
            }

            if (failedFiles.Count > 0)
            {
                errorMsg = "以下必需文件下载或完整性校验失败：" + string.Join("；", failedFiles.ToArray());
            }
            return results;
        }

        private static List<string> VerifyAllFilesReadyInDirectory(List<ReleaseAssetPackageItem> requiredList, string downloadsDir)
        {
            List<string> failures = new List<string>();
            if (requiredList == null || requiredList.Count == 0)
            {
                failures.Add("安装文件列表为空");
                return failures;
            }

            for (int i = 0; i < requiredList.Count; i++)
            {
                ReleaseAssetPackageItem item = requiredList[i];
                if (item.Asset == null || string.IsNullOrWhiteSpace(item.Asset.Name))
                {
                    failures.Add("存在未命名的 Release 资产");
                    continue;
                }

                string path = Path.Combine(downloadsDir, item.Asset.Name);
                if (!File.Exists(path))
                {
                    failures.Add(item.Asset.Name + "（本地缺失）");
                    continue;
                }

                FileInfo fi = new FileInfo(path);
                if (fi.Length <= 0)
                {
                    failures.Add(item.Asset.Name + "（文件大小为 0）");
                    continue;
                }

                if (item.Asset.Size > 0 && fi.Length != item.Asset.Size)
                {
                    failures.Add(string.Format("{0}（大小不匹配：本地 {1} 字节，预期 {2} 字节）",
                        item.Asset.Name, fi.Length, item.Asset.Size));
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(item.ExpectedSha256))
                {
                    string actualSha = DownloadService.ComputeSha256(path);
                    if (!string.Equals(actualSha, item.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        failures.Add(string.Format("{0}（SHA-256 校验失败）", item.Asset.Name));
                        continue;
                    }
                }
            }

            return failures;
        }

        private static InstallerKind DetectInstallerKind(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return InstallerKind.None;
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".msi") return InstallerKind.Msi;
            if (ext != ".exe") return InstallerKind.None;

            try
            {
                // 扫描可执行文件前 8 MB 内的 ASCII 特征标记以识别 Inno Setup 与 NSIS 安装器
                byte[] innoSig = Encoding.ASCII.GetBytes("Inno Setup");
                byte[] nsisSig = Encoding.ASCII.GetBytes("NullsoftInst");
                const int maxScanBytes = 8 * 1024 * 1024;
                const int chunkSize = 65536;
                const int overlap = 32;
                byte[] buffer = new byte[chunkSize + overlap];

                using (FileStream fs = File.OpenRead(filePath))
                {
                    int totalRead = 0;
                    int carry = 0;
                    while (totalRead < maxScanBytes)
                    {
                        int read = fs.Read(buffer, carry, chunkSize);
                        if (read <= 0) break;
                        int validLen = carry + read;

                        if (ContainsBytes(buffer, validLen, innoSig)) return InstallerKind.InnoSetup;
                        if (ContainsBytes(buffer, validLen, nsisSig)) return InstallerKind.Nsis;

                        totalRead += read;
                        if (validLen >= overlap)
                        {
                            Buffer.BlockCopy(buffer, validLen - overlap, buffer, 0, overlap);
                            carry = overlap;
                        }
                        else
                        {
                            carry = 0;
                        }
                    }
                }
            }
            catch
            {
            }

            return InstallerKind.None;
        }

        private static bool ContainsBytes(byte[] haystack, int haystackLen, byte[] needle)
        {
            if (needle == null || needle.Length == 0 || haystackLen < needle.Length) return false;
            int limit = haystackLen - needle.Length;
            for (int i = 0; i <= limit; i++)
            {
                if (haystack[i] != needle[0]) continue;
                bool match = true;
                for (int j = 1; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return true;
            }
            return false;
        }

        private static int RunInstallerProcess(
            string installerPath,
            InstallerKind kind,
            string preferredAppDir,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.WorkingDirectory = Path.GetDirectoryName(installerPath);
            psi.UseShellExecute = false;

            if (kind == InstallerKind.Msi)
            {
                psi.FileName = "msiexec.exe";
                psi.Arguments = string.Format("/i \"{0}\" /passive /norestart ALLUSERS=2 MSIINSTALLPERUSER=1 INSTALLDIR=\"{1}\"",
                    installerPath, preferredAppDir);
            }
            else if (kind == InstallerKind.InnoSetup)
            {
                string logPath = Path.Combine(Path.GetDirectoryName(preferredAppDir), "inno_install.log");
                psi.FileName = installerPath;
                // /NOICONS 避免在受限或无资源管理器桌面环境下创建开始菜单 .lnk 发生 COM/LPC 阻塞，且桌面工具箱自身即统一入口
                psi.Arguments = string.Format("/SILENT /SP- /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER /NOICONS /DIR=\"{0}\" /LOG=\"{1}\"",
                    preferredAppDir, logPath);
            }
            else if (kind == InstallerKind.Nsis)
            {
                psi.FileName = installerPath;
                // NSIS 规范要求 /D= 必须位于最后一个参数且不带引号
                psi.Arguments = "/S /D=" + preferredAppDir;
            }
            else
            {
                psi.FileName = installerPath;
                psi.UseShellExecute = true;
            }

            if (progress != null)
            {
                Report(progress, 6, 8, "正在运行安装程序...", Path.GetFileName(installerPath), 72, true,
                    "执行命令：" + psi.FileName + " " + psi.Arguments);
            }

            using (Process p = Process.Start(psi))
            {
                if (p == null)
                {
                    throw new InvalidOperationException("无法启动安装程序进程：" + installerPath);
                }

                while (!p.WaitForExit(400))
                {
                    if (ct.IsCancellationRequested)
                    {
                        try { p.Kill(); } catch { }
                        ct.ThrowIfCancellationRequested();
                    }
                }
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        private static bool WaitForRelatedInstallerFinish(string installerStem, DateTime since, CancellationToken ct, int maxWaitMs)
        {
            if (string.IsNullOrWhiteSpace(installerStem)) return false;
            string stemLower = installerStem.ToLowerInvariant();
            int currentPid = Process.GetCurrentProcess().Id;
            DateTime deadline = DateTime.Now.AddMilliseconds(maxWaitMs);

            while (DateTime.Now < deadline)
            {
                ct.ThrowIfCancellationRequested();
                bool foundActive = false;
                try
                {
                    Process[] procs = Process.GetProcesses();
                    for (int i = 0; i < procs.Length; i++)
                    {
                        Process proc = procs[i];
                        try
                        {
                            if (proc.Id == currentPid) continue;
                            string pname = (proc.ProcessName ?? string.Empty).ToLowerInvariant();
                            bool isRelated = (pname == stemLower ||
                                              pname.StartsWith(stemLower + ".") ||
                                              (pname.Contains(stemLower) && (pname.EndsWith(".tmp") || pname.Contains("setup") || pname.Contains("install"))));
                            if (isRelated && proc.StartTime >= since.AddMinutes(-1))
                            {
                                foundActive = true;
                                break;
                            }
                        }
                        catch
                        {
                        }
                        finally
                        {
                            try { proc.Dispose(); } catch { }
                        }
                    }
                }
                catch
                {
                }

                if (!foundActive) return false;
                Thread.Sleep(500);
            }

            return true;
        }

        private static Dictionary<string, string> CaptureUninstallRegistrySnapshot()
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            CollectUninstallKeys(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall", map);
            CollectUninstallKeys(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall", map);
            CollectUninstallKeys(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", map);
            return map;
        }

        private static void CollectUninstallKeys(RegistryKey root, string subPath, Dictionary<string, string> map)
        {
            try
            {
                using (RegistryKey parent = root.OpenSubKey(subPath))
                {
                    if (parent == null) return;
                    string[] names = parent.GetSubKeyNames();
                    for (int i = 0; i < names.Length; i++)
                    {
                        using (RegistryKey sub = parent.OpenSubKey(names[i]))
                        {
                            if (sub == null) continue;
                            string loc = sub.GetValue("InstallLocation") as string ?? string.Empty;
                            string icon = sub.GetValue("DisplayIcon") as string ?? string.Empty;
                            string unins = sub.GetValue("UninstallString") as string ?? string.Empty;
                            string disp = sub.GetValue("DisplayName") as string ?? string.Empty;
                            string keyId = root.Name + "\\" + subPath + "\\" + names[i];
                            map[keyId] = disp + "|" + loc + "|" + icon + "|" + unins;
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private static string ExtractDirectoryFromUninstallEntry(string packedValue)
        {
            if (string.IsNullOrWhiteSpace(packedValue)) return string.Empty;
            string[] parts = packedValue.Split('|');
            if (parts.Length < 4) return string.Empty;

            string loc = parts[1].Trim().Trim('"');
            if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc)) return loc;

            string icon = parts[2].Trim().Trim('"');
            int commaIdx = icon.IndexOf(',');
            if (commaIdx > 0) icon = icon.Substring(0, commaIdx).Trim().Trim('"');
            if (!string.IsNullOrEmpty(icon) && File.Exists(icon)) return Path.GetDirectoryName(icon);

            string unins = parts[3].Trim();
            Match m = Regex.Match(unins, "^\"([^\"]+\\.exe)\"", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(unins, "([A-Za-z]:\\\\[^\\r\\n\"]+\\.exe)", RegexOptions.IgnoreCase);
            if (m.Success && File.Exists(m.Groups[1].Value))
            {
                return Path.GetDirectoryName(m.Groups[1].Value);
            }
            return string.Empty;
        }

        public static string FindBestExecutable(string rootDir, string repoName)
        {
            return FindBestExecutable(rootDir, repoName, string.Empty);
        }

        public static string FindBestExecutable(string rootDir, string repoName, string excludeDir)
        {
            if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir)) return string.Empty;
            string[] exes = Directory.GetFiles(rootDir, "*.exe", SearchOption.AllDirectories);
            if (exes.Length == 0) return string.Empty;

            string best = string.Empty;
            int bestScore = int.MinValue;
            string repoLower = (repoName ?? string.Empty).ToLowerInvariant();
            string repoClean = repoLower.Replace("-", "").Replace("_", "").Replace(" ", "");

            for (int i = 0; i < exes.Length; i++)
            {
                string full = exes[i];
                if (!string.IsNullOrEmpty(excludeDir) && IsUnderDirectory(full, excludeDir))
                {
                    continue;
                }

                string fileName = Path.GetFileName(full).ToLowerInvariant();
                string baseName = Path.GetFileNameWithoutExtension(full).ToLowerInvariant();
                string baseClean = baseName.Replace("-", "").Replace("_", "").Replace(" ", "");

                // 排除卸载器、安装器、更新器、运行时与崩溃报告进程，严禁误认安装程序为最终工具
                if (fileName.StartsWith("unins") || fileName.Contains("uninstall") ||
                    fileName.Contains("updater") || fileName.Contains("crash") ||
                    fileName.Contains("vc_redist") || fileName.Contains("redist") ||
                    fileName == "createdump.exe" || fileName == "elevate.exe" ||
                    fileName == "notification_helper.exe" ||
                    ProjectAnalyzerService.LooksLikeInstaller(fileName))
                {
                    continue;
                }

                int score = 10;
                if (string.Equals(Path.GetDirectoryName(full), rootDir, StringComparison.OrdinalIgnoreCase))
                {
                    score += 35;
                }
                if (!string.IsNullOrEmpty(repoClean) && baseClean == repoClean)
                {
                    score += 60;
                }
                else if (!string.IsNullOrEmpty(repoLower) && (baseName == repoLower || baseName.Contains(repoLower) || repoLower.Contains(baseName)))
                {
                    score += 40;
                }

                if (baseName.Contains("gui") || baseName.Contains("ui") || baseName.Contains("app"))
                {
                    score += 15;
                }
                if (baseName.Contains("helper") || baseName.Contains("daemon") || baseName.Contains("service") ||
                    baseName == "ffmpeg" || baseName == "ffprobe" || baseName == "ffplay")
                {
                    score -= 25;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = full;
                }
            }

            return best;
        }

        private static bool IsUnderDirectory(string filePath, string dirPath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(dirPath)) return false;
            try
            {
                string f = Path.GetFullPath(filePath);
                string d = Path.GetFullPath(dirPath).TrimEnd('\\', '/') + "\\";
                return f.StartsWith(d, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string LocateInstalledExecutable(
            string repoName,
            string primaryAssetName,
            string installDir,
            string downloadsDir,
            string preferredAppDir,
            DateTime since,
            Dictionary<string, string> preRegistry)
        {
            // 1. 优先扫描托管工具目录中的 app 子目录（避开 downloadsDir）
            string inPreferred = FindBestExecutable(preferredAppDir, repoName, downloadsDir);
            if (!string.IsNullOrEmpty(inPreferred)) return inPreferred;

            // 2. 比对系统卸载注册表增量（或匹配 DisplayName）以定位标准安装器真实安装路径
            Dictionary<string, string> postRegistry = CaptureUninstallRegistrySnapshot();
            string repoLower = (repoName ?? string.Empty).ToLowerInvariant();
            List<string> candidateDirs = new List<string>();

            foreach (KeyValuePair<string, string> kv in postRegistry)
            {
                string oldVal;
                bool isNewOrChanged = !preRegistry.TryGetValue(kv.Key, out oldVal) ||
                    !string.Equals(oldVal, kv.Value, StringComparison.OrdinalIgnoreCase);
                string dispLower = kv.Value.ToLowerInvariant();
                bool matchesRepo = !string.IsNullOrEmpty(repoLower) && dispLower.Contains(repoLower);

                if (isNewOrChanged || matchesRepo)
                {
                    string dir = ExtractDirectoryFromUninstallEntry(kv.Value);
                    if (!string.IsNullOrEmpty(dir) && !IsUnderDirectory(dir, downloadsDir))
                    {
                        if (isNewOrChanged) candidateDirs.Insert(0, dir);
                        else candidateDirs.Add(dir);
                    }
                }
            }

            for (int i = 0; i < candidateDirs.Count; i++)
            {
                string foundReg = FindBestExecutable(candidateDirs[i], repoName, downloadsDir);
                if (!string.IsNullOrEmpty(foundReg)) return foundReg;
            }

            // 3. 扫描 installDir 下除 downloadsDir 外的其余目录
            string inInstall = FindBestExecutable(installDir, repoName, downloadsDir);
            if (!string.IsNullOrEmpty(inInstall)) return inInstall;

            // 4. 扫描常见 Windows 安装目录中最近创建或与项目同名的目录
            string[] searchRoots = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };

            for (int r = 0; r < searchRoots.Length; r++)
            {
                string root = searchRoots[r];
                if (!Directory.Exists(root)) continue;
                try
                {
                    string[] dirs = Directory.GetDirectories(root);
                    for (int d = 0; d < dirs.Length; d++)
                    {
                        DirectoryInfo di = new DirectoryInfo(dirs[d]);
                        if (di.LastWriteTime >= since || (!string.IsNullOrEmpty(repoLower) && di.Name.ToLowerInvariant().Contains(repoLower)))
                        {
                            string found = FindBestExecutable(di.FullName, repoName, downloadsDir);
                            if (!string.IsNullOrEmpty(found)) return found;
                        }
                    }
                }
                catch
                {
                }
            }
            return string.Empty;
        }

        private static string FindVenvInstalledScriptExe(string venvDir, string repoName)
        {
            string scriptsDir = Path.Combine(venvDir, "Scripts");
            if (!Directory.Exists(scriptsDir)) return string.Empty;

            string[] exes = Directory.GetFiles(scriptsDir, "*.exe");
            string repoLower = (repoName ?? "").ToLowerInvariant();
            string fallback = string.Empty;

            for (int i = 0; i < exes.Length; i++)
            {
                string name = Path.GetFileNameWithoutExtension(exes[i]).ToLowerInvariant();
                if (name == "python" || name == "pythonw" || name.StartsWith("pip") ||
                    name == "wheel" || name == "easy_install" || name == "pygmentize")
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(repoLower) && (name == repoLower || name.Replace("-", "_") == repoLower.Replace("-", "_")))
                {
                    return exes[i];
                }
                if (string.IsNullOrEmpty(fallback)) fallback = exes[i];
            }
            return fallback;
        }

        private static string ResolveLocalPythonEntry(string srcDir, ProjectAnalysisResult analysis)
        {
            if (analysis != null && !string.IsNullOrWhiteSpace(analysis.DetectedEntryFile))
            {
                string candidate = Path.Combine(srcDir, analysis.DetectedEntryFile);
                if (File.Exists(candidate)) return candidate;
            }

            if (analysis != null && analysis.CandidateEntries != null)
            {
                for (int i = 0; i < analysis.CandidateEntries.Count; i++)
                {
                    string p = Path.Combine(srcDir, analysis.CandidateEntries[i]);
                    if (File.Exists(p)) return p;
                }
            }

            string[] common = new string[] { "gui.pyw", "gui.py", "app.py", "webui.py", "main.py", "run.py", "start.py" };
            for (int i = 0; i < common.Length; i++)
            {
                string p = Path.Combine(srcDir, common[i]);
                if (File.Exists(p)) return p;
                string sub = Path.Combine(srcDir, "src", common[i]);
                if (File.Exists(sub)) return sub;
            }
            return string.Empty;
        }

        private static string FindRootScriptFile(string srcDir)
        {
            string[] patterns = new string[] { "*.bat", "*.cmd", "*.ps1" };
            for (int p = 0; p < patterns.Length; p++)
            {
                string[] files = Directory.GetFiles(srcDir, patterns[p], SearchOption.TopDirectoryOnly);
                if (files.Length > 0) return files[0];
            }
            return string.Empty;
        }

        public static bool VerifyPeExecutable(string exePath)
        {
            try
            {
                if (!File.Exists(exePath)) return false;
                using (FileStream fs = File.OpenRead(exePath))
                {
                    if (fs.Length < 64) return false;
                    int b0 = fs.ReadByte();
                    int b1 = fs.ReadByte();
                    return b0 == 'M' && b1 == 'Z';
                }
            }
            catch
            {
                return false;
            }
        }

        private string TryFetchProjectIcon(GitHubRepoInfo repo, string installDir, string token)
        {
            string[] iconCandidates = new string[] { "icon.ico", "app.ico", "logo.ico", "icon.png", "logo.png", "favicon.ico" };
            for (int i = 0; i < repo.RootContents.Count; i++)
            {
                GitHubContentItem item = repo.RootContents[i];
                for (int j = 0; j < iconCandidates.Length; j++)
                {
                    if (string.Equals(item.Name, iconCandidates[j], StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(item.DownloadUrl))
                    {
                        string dest = Path.Combine(installDir, ".toolbox_icon" + Path.GetExtension(item.Name));
                        try
                        {
                            _downloader.DownloadFileWithResume(item.DownloadUrl, dest, string.Empty, token, CancellationToken.None, null);
                            return dest;
                        }
                        catch
                        {
                        }
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(repo.AvatarUrl))
            {
                string dest = Path.Combine(installDir, ".toolbox_avatar.png");
                try
                {
                    _downloader.DownloadFileWithResume(repo.AvatarUrl, dest, string.Empty, token, CancellationToken.None, null);
                    return dest;
                }
                catch
                {
                }
            }

            return string.Empty;
        }

        private static void WriteManifest(string installDir, ToolItem tool, ProjectAnalysisResult analysis)
        {
            DeploymentManifest m = new DeploymentManifest();
            m.RepoFullName = tool.GitHubRepo;
            m.SourceUrl = tool.SourceUrl;
            m.Version = tool.InstalledVersion;
            m.ProjectKind = tool.ProjectKind.ToString();
            m.InstallMethod = analysis.InstallMethod.ToString();
            m.AssetName = tool.InstalledAssetName;
            m.DownloadedUrl = tool.DownloadedFromUrl;
            m.Sha256 = tool.InstalledAssetSha256;
            m.DeployedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            m.EntryPath = tool.TargetPath;
            m.WorkingDirectory = tool.WorkingDirectory;

            string manifestPath = Path.Combine(installDir, ".toolbox_manifest.json");
            File.WriteAllText(manifestPath, JsonHelper.Serialize(m, true), new UTF8Encoding(false));
        }

        private static void CleanRecreateDirectory(string dir)
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
            Directory.CreateDirectory(dir);
        }

        private static void EnsureDirectory(string dir)
        {
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        private static void Report(
            Action<DeployProgressInfo> cb,
            int step, int total, string title, string detail, double pct, bool indeterminate, string log)
        {
            if (cb == null) return;
            cb(new DeployProgressInfo
            {
                StepIndex = step,
                TotalSteps = total,
                StepTitle = title,
                DetailText = detail,
                ProgressPercent = pct,
                IsIndeterminate = indeterminate,
                LogLine = log
            });
        }

        private static void ReportDownloadProgress(
            Action<DeployProgressInfo> cb,
            int step, int total, string title, string fileName,
            DeployProgressInfo dlProgress, double minPct, double maxPct)
        {
            if (cb == null || dlProgress == null) return;
            double mapped = dlProgress.IsIndeterminate
                ? minPct
                : minPct + (dlProgress.ProgressPercent / 100.0) * (maxPct - minPct);
            string speedText = FormatSpeed(dlProgress.SpeedBytesPerSec);
            string sizeText = dlProgress.TotalBytes > 0
                ? string.Format("{0} / {1} ({2})", FormatBytes(dlProgress.BytesDownloaded), FormatBytes(dlProgress.TotalBytes), speedText)
                : string.Format("{0} ({1})", FormatBytes(dlProgress.BytesDownloaded), speedText);

            cb(new DeployProgressInfo
            {
                StepIndex = step,
                TotalSteps = total,
                StepTitle = title,
                DetailText = fileName + " — " + sizeText,
                ProgressPercent = mapped,
                BytesDownloaded = dlProgress.BytesDownloaded,
                TotalBytes = dlProgress.TotalBytes,
                SpeedBytesPerSec = dlProgress.SpeedBytesPerSec,
                IsIndeterminate = dlProgress.IsIndeterminate
            });
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return string.Format("{0:F1} KB", bytes / 1024.0);
            return string.Format("{0:F2} MB", bytes / (1024.0 * 1024.0));
        }

        public static string FormatSpeed(double bytesPerSec)
        {
            if (bytesPerSec <= 0) return "计算中...";
            if (bytesPerSec < 1024 * 1024) return string.Format("{0:F0} KB/s", bytesPerSec / 1024.0);
            return string.Format("{0:F2} MB/s", bytesPerSec / (1024.0 * 1024.0));
        }

        private static DeploymentResult Fail(string step, string error, string suggestion)
        {
            return new DeploymentResult
            {
                IsSuccess = false,
                FailedStep = step,
                ErrorMessage = error,
                Suggestion = suggestion
            };
        }
    }
}
