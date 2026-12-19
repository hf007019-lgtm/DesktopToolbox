using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    public interface IAiProjectAdvisor
    {
        void EnrichAnalysis(GitHubRepoInfo repo, ProjectAnalysisResult analysis, AppSettings settings);
    }

    /// <summary>
    /// 预留可选大模型辅助分析模块（仅提供分类与入口建议，不直接生成或执行系统命令）
    /// </summary>
    public class OptionalOpenAiCompatibleAdvisor : IAiProjectAdvisor
    {
        public void EnrichAnalysis(GitHubRepoInfo repo, ProjectAnalysisResult analysis, AppSettings settings)
        {
            if (settings == null || !settings.EnableAiClassification) return;
            if (string.IsNullOrWhiteSpace(settings.AiEndpointUrl) || string.IsNullOrWhiteSpace(settings.AiApiKey)) return;

            try
            {
                string endpoint = settings.AiEndpointUrl.Trim().TrimEnd('/') + "/chat/completions";
                string readmeSnippet = string.IsNullOrEmpty(repo.ReadmeContent)
                    ? ""
                    : (repo.ReadmeContent.Length > 1500 ? repo.ReadmeContent.Substring(0, 1500) : repo.ReadmeContent);

                string prompt = string.Format(
                    "请分析 GitHub 项目 {0}，描述：{1}，Topics：{2}。README摘要：{3}。" +
                    "请仅返回 JSON：{{\"categoryId\":\"cat_ai|cat_dev|cat_image|cat_video|cat_file|cat_network|cat_system|cat_other\",\"summary\":\"不超过40字中文简介\"}}",
                    repo.FullName,
                    repo.Description ?? "",
                    string.Join(",", repo.Topics.ToArray()),
                    readmeSnippet);

                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["model"] = string.IsNullOrWhiteSpace(settings.AiModelName) ? "gpt-4o-mini" : settings.AiModelName.Trim();
                payload["temperature"] = 0.1;
                payload["messages"] = new object[]
                {
                    new Dictionary<string, object> { { "role", "system" }, { "content", "你是软件分类助手，只返回合法 JSON。" } },
                    new Dictionary<string, object> { { "role", "user" }, { "content", prompt } }
                };

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(endpoint);
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Timeout = 10000;
                req.Headers["Authorization"] = "Bearer " + settings.AiApiKey.Trim();

                byte[] body = Encoding.UTF8.GetBytes(JsonHelper.Serialize(payload, false));
                using (Stream rs = req.GetRequestStream())
                {
                    rs.Write(body, 0, body.Length);
                }

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string raw = sr.ReadToEnd();
                    Dictionary<string, object> root = JsonHelper.Deserialize<Dictionary<string, object>>(raw);
                    if (root != null && root.ContainsKey("choices"))
                    {
                        ArrayList choices = root["choices"] as ArrayList;
                        if (choices != null && choices.Count > 0)
                        {
                            Dictionary<string, object> c0 = choices[0] as Dictionary<string, object>;
                            Dictionary<string, object> msg = c0 != null ? c0["message"] as Dictionary<string, object> : null;
                            string content = msg != null && msg["content"] != null ? msg["content"].ToString() : string.Empty;
                            int s = content.IndexOf('{');
                            int e = content.LastIndexOf('}');
                            if (s >= 0 && e > s)
                            {
                                Dictionary<string, object> aiJson = JsonHelper.Deserialize<Dictionary<string, object>>(content.Substring(s, e - s + 1));
                                if (aiJson != null && aiJson.ContainsKey("categoryId"))
                                {
                                    string cid = aiJson["categoryId"].ToString();
                                    if (IsKnownCategoryId(cid))
                                    {
                                        analysis.SuggestedCategoryId = cid;
                                        analysis.ClassificationSource = "AI 辅助建议 + 本地规则校验";
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // AI 可选模块失败不影响主流程，回退本地规则
            }
        }

        private static bool IsKnownCategoryId(string cid)
        {
            string[] valid = new string[] { "cat_ai", "cat_dev", "cat_image", "cat_video", "cat_file", "cat_network", "cat_system", "cat_other" };
            for (int i = 0; i < valid.Length; i++)
            {
                if (string.Equals(valid[i], cid, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// GitHub 开源项目智能分析器（项目类型识别、Windows 架构匹配、启动入口推断、规则分类）
    /// </summary>
    public class ProjectAnalyzerService
    {
        private readonly GitHubApiService _api;
        private readonly IAiProjectAdvisor _aiAdvisor;

        public ProjectAnalyzerService(GitHubApiService api)
        {
            _api = api ?? new GitHubApiService();
            _aiAdvisor = new OptionalOpenAiCompatibleAdvisor();
        }

        public ProjectAnalysisResult Analyze(GitHubRepoInfo repo, List<CategoryItem> categories, AppSettings settings)
        {
            ProjectAnalysisResult result = new ProjectAnalysisResult();
            result.RepoInfo = repo;

            string safeFolder = SanitizeDirectoryName(repo.Repo);
            string rootDir = (settings != null && !string.IsNullOrWhiteSpace(settings.ManagedToolsRootDirectory))
                ? settings.ManagedToolsRootDirectory.Trim()
                : @"E:\APP\DesktopToolboxTools";
            result.InstallDirectory = Path.Combine(rootDir, safeFolder);

            // 0. 专属大型开源集成应用识别（例如 davidmonterocrespo24/velxio 嵌入式与电路仿真器）
            if (string.Equals(repo.Repo, "velxio", StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(repo.FullName) && repo.FullName.IndexOf("/velxio", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                result.ProjectKind = ProjectKind.DockerProject;
                result.InstallMethod = InstallMethod.VelxioSimulator;
                result.SuggestedCategoryId = "cat_embedded";
                result.SuggestedBehaviorKind = ToolBehaviorKind.WebService;
                result.RecommendedAdapterId = "velxio";
                result.IsWebServiceApp = true;
                result.DefaultWebPort = 3080;
                result.TargetVersion = string.IsNullOrWhiteSpace(repo.DefaultBranch) ? "master" : repo.DefaultBranch;
                result.SourceDownloadUrl = string.Format("https://github.com/{0}/{1}/archive/refs/heads/{2}.zip",
                    repo.Owner, repo.Repo, result.TargetVersion);
                result.CanAutoDeploy = true;
                result.RequiresUserAuthorization = true;
                result.AuthorizationReason = "Velxio 为全栈电路仿真平台（React 前端 + FastAPI 后端）。优先使用 Docker（数据卷绑定至 E 盘），若当前未安装 Docker，将自动在 E 盘独立部署 Node.js 前端构建 + Python .venv 原生运行环境，并集成开源本地扩展（自定义大模型 AI、本地 .vlx 项目持久化、ESP32-C6 与 STM32/RPi 开源仿真桥）。";
                result.InstallStrategySummary = "Velxio 电路仿真器专项部署（Docker 优先 / Windows 原生 E 盘运行时兜底）";
                result.PlannedActionsSummary = string.Format(
                    "1. 将 Velxio 开源源码及开源扩展插件部署至 {0}\\src\n2. Docker 可用时生成 E 盘绑定卷 docker-compose；未安装 Docker 时构建前端产物并在 E 盘创建独立 Python 后端\n3. 注入自定义 LLM API、本地 .vlx 项目保存及 STM32/RPi/ESP32-C6 本地开源扩展桥\n4. 启动前检查 3080 端口占用，就绪后打开本地仿真页面与控制面板",
                    result.InstallDirectory);
                ClassifyByLocalRules(repo, result, categories);
                result.SuggestedCategoryId = "cat_embedded";
                SyncCategoryName(result, categories);
                return result;
            }

            // 1. 先检查是否有适合 Windows 的官方预编译 Release
            GitHubReleaseInfo bestRelease;
            GitHubAssetInfo bestAsset;
            int assetScore;
            if (TryFindBestWindowsReleaseAsset(repo, out bestRelease, out bestAsset, out assetScore))
            {
                string ghToken = settings != null ? settings.GitHubToken : string.Empty;
                List<string> missingCompanions;
                List<ReleaseAssetPackageItem> requiredAssets = ResolvePackageAssets(
                    bestRelease, bestAsset, repo, ghToken, out missingCompanions);

                result.ProjectKind = ProjectKind.WindowsBinaryRelease;
                result.SelectedRelease = bestRelease;
                result.SelectedAsset = bestAsset;
                result.RequiredAssets = requiredAssets;
                result.MissingCompanionHints = missingCompanions;
                result.TargetVersion = string.IsNullOrWhiteSpace(bestRelease.TagName) ? bestRelease.Name : bestRelease.TagName;
                result.ExpectedSha256 = ResolveAssetSha256(bestRelease, bestAsset, ghToken);

                string ext = Path.GetExtension(bestAsset.Name).ToLowerInvariant();
                string filesSummary = FormatRequiredAssetsSummary(requiredAssets);

                if (missingCompanions.Count > 0)
                {
                    result.InstallMethod = ext == ".zip" || ext == ".7z"
                        ? InstallMethod.PortableZipOrArchive
                        : InstallMethod.WindowsInstallerExeOrMsi;
                    result.CanAutoDeploy = false;
                    result.BlockerReason = "该 Release 为多文件安装包/分卷包，但缺少必要的配套文件：" + string.Join("、", missingCompanions);
                    result.ManualStepsHint = "请确认官方 Release 页面已完整上传上述分卷文件后重试；已下载的其他文件将被保留不会删除。";
                    result.InstallStrategySummary = string.Format("不完整的多文件包 ({0})", bestAsset.Name);
                    result.PlannedActionsSummary = "已识别配套文件清单：\n" + filesSummary +
                        "\n缺失文件：\n- " + string.Join("\n- ", missingCompanions.ToArray());
                }
                else if (ext == ".zip" || ext == ".7z")
                {
                    result.InstallMethod = InstallMethod.PortableZipOrArchive;
                    result.CanAutoDeploy = true;
                    result.RequiresUserAuthorization = false;
                    result.InstallStrategySummary = requiredAssets.Count > 1
                        ? string.Format("官方 Windows 分卷压缩包 ({0}，共 {1} 个文件)", bestAsset.Name, requiredAssets.Count)
                        : string.Format("官方 Windows 便携压缩包 ({0})", bestAsset.Name);
                    result.PlannedActionsSummary = string.Format(
                        "1. 从 GitHub HTTPS 下载全部文件到同一目录：\n{0}\n2. 校验文件大小与官方 SHA-256\n3. 解压到 {1}\\app（不写入系统盘）\n4. 自动定位主程序 .exe 并配置图标与启动器",
                        filesSummary, result.InstallDirectory);
                }
                else if (ext == ".exe" && !HasWindowsInstallerContext(bestRelease, bestAsset, repo, requiredAssets))
                {
                    result.InstallMethod = InstallMethod.PortableExecutable;
                    result.CanAutoDeploy = true;
                    result.RequiresUserAuthorization = false;
                    result.InstallStrategySummary = string.Format("官方 Windows 绿色单文件程序 ({0})", bestAsset.Name);
                    result.PlannedActionsSummary = string.Format(
                        "1. 从 GitHub HTTPS 下载 {0}\n2. 校验文件完整性\n3. 保存到 {1}\\app\n4. 配置启动入口与图标",
                        bestAsset.Name, result.InstallDirectory);
                }
                else
                {
                    result.InstallMethod = InstallMethod.WindowsInstallerExeOrMsi;
                    result.CanAutoDeploy = true;
                    result.RequiresUserAuthorization = true;
                    result.AuthorizationReason = requiredAssets.Count > 1
                        ? string.Format("该项目为多文件 Windows 安装包（共 {0} 个必需文件），将全部下载并校验大小与 SHA-256 后再运行主安装程序 {1}。",
                            requiredAssets.Count, bestAsset.Name)
                        : "该项目提供的是 Windows 安装包（" + bestAsset.Name + "），运行安装程序可能需要您的交互确认或系统安装权限。";
                    result.InstallStrategySummary = requiredAssets.Count > 1
                        ? string.Format("官方多文件 Windows 安装包 ({0} + {1} 个分卷/配套文件)", bestAsset.Name, requiredAssets.Count - 1)
                        : string.Format("官方 Windows 安装程序 ({0})", bestAsset.Name);
                    result.PlannedActionsSummary = string.Format(
                        "1. 从 GitHub HTTPS 下载全部 {0} 个必需安装文件到同一目录：\n{1}\n2. 全部校验文件大小与 SHA-256 通过后再启动安装程序\n3. 等待安装程序完成（不会误将安装器注册为主程序）\n4. 自动定位安装后的真实主程序 EXE 并建立卡片",
                        requiredAssets.Count, filesSummary);
                }
            }
            else
            {
                // 2. 无可用 Windows Release，深入分析源码项目类型
                AnalyzeSourceProject(repo, result, settings);
            }

            // 3. 本地规则智能分类 + 标签生成 + 形态/适配器识别
            ClassifyByLocalRules(repo, result, categories);
            DetectBehaviorAndAdapter(repo, result);

            // 4. 可选 AI 辅助增强（默认不启用，启用时也仅覆盖建议分类）
            _aiAdvisor.EnrichAnalysis(repo, result, settings);
            SyncCategoryName(result, categories);

            return result;
        }

        private void AnalyzeSourceProject(GitHubRepoInfo repo, ProjectAnalysisResult result, AppSettings settings)
        {
            string branch = string.IsNullOrWhiteSpace(repo.DefaultBranch) ? "main" : repo.DefaultBranch;
            result.SourceDownloadUrl = string.Format("https://github.com/{0}/{1}/archive/refs/heads/{2}.zip",
                repo.Owner, repo.Repo, branch);
            result.TargetVersion = "branch:" + branch;
            if (repo.Releases != null && repo.Releases.Count > 0 && !string.IsNullOrWhiteSpace(repo.Releases[0].TagName))
            {
                result.TargetVersion = repo.Releases[0].TagName;
            }

            bool hasRequirements = HasRootFile(repo, "requirements.txt");
            bool hasPyproject = HasRootFile(repo, "pyproject.toml");
            bool hasSetupPy = HasRootFile(repo, "setup.py");
            bool hasPackageJson = HasRootFile(repo, "package.json");
            bool hasPnpmLock = HasRootFile(repo, "pnpm-lock.yaml");
            bool hasYarnLock = HasRootFile(repo, "yarn.lock");
            bool hasCargo = HasRootFile(repo, "Cargo.toml");
            bool hasGoMod = HasRootFile(repo, "go.mod");
            bool hasPomOrGradle = HasRootFile(repo, "pom.xml") || HasRootFile(repo, "build.gradle");
            bool hasDotNet = HasRootExtension(repo, ".csproj") || HasRootExtension(repo, ".sln");
            bool hasDocker = HasRootFile(repo, "Dockerfile") || HasRootFile(repo, "docker-compose.yml") || HasRootFile(repo, "docker-compose.yaml");
            bool hasWinScript = HasRootExtension(repo, ".bat") || HasRootExtension(repo, ".cmd") || HasRootExtension(repo, ".ps1");
            bool hasAnyPy = HasRootExtension(repo, ".py") || HasRootExtension(repo, ".pyw");

            string token = settings != null ? settings.GitHubToken : string.Empty;

            // A. Python 开源项目
            if (hasRequirements || hasPyproject || hasSetupPy ||
                (string.Equals(repo.Language, "Python", StringComparison.OrdinalIgnoreCase) && hasAnyPy))
            {
                result.ProjectKind = ProjectKind.PythonProject;
                result.InstallMethod = InstallMethod.PythonSourceVenv;

                List<PythonEnvItem> pyEnvs = (settings != null && settings.PythonEnvironments != null && settings.PythonEnvironments.Count > 0)
                    ? settings.PythonEnvironments
                    : PythonEnvService.DiscoverLocalEnvironments();

                if (pyEnvs.Count == 0)
                {
                    result.CanAutoDeploy = false;
                    result.BlockerReason = "当前未检测到可用的本地 Python 解释器。";
                    result.ManualStepsHint = "请在「设置 -> Python 环境」中添加或安装 Python 3.10+ 后重试自动部署。";
                    return;
                }

                string reqText = hasRequirements ? FetchRootFileText(repo, "requirements.txt", token) : string.Empty;
                string pyprojText = hasPyproject ? FetchRootFileText(repo, "pyproject.toml", token) : string.Empty;

                DetectPythonEntryAndWebMode(repo, reqText, pyprojText, result);

                result.CanAutoDeploy = true;
                result.RequiresUserAuthorization = true;
                result.AuthorizationReason = "将下载 Python 项目源码、创建独立隔离虚拟环境 (.venv)，并通过 pip 安装项目依赖库（全部隔离在工具专属目录与 E 盘缓存中，不污染全局环境）。";
                result.InstallStrategySummary = string.Format("Python 源码 + 独立虚拟环境 ({0})",
                    string.IsNullOrEmpty(result.DetectedEntryFile) ? "自动扫描入口" : result.DetectedEntryFile);
                result.PlannedActionsSummary = string.Format(
                    "1. 下载仓库源码压缩包\n2. 解压至 {0}\\src\n3. 创建独立虚拟环境 {0}\\.venv\n4. 安装依赖（{1}）\n5. 生成隔离 Python 启动配置并验证入口语法",
                    result.InstallDirectory,
                    hasRequirements ? "requirements.txt" : (hasPyproject ? "pyproject.toml" : "基础包"));
                return;
            }

            // B. Node.js / Electron 项目
            if (hasPackageJson)
            {
                result.ProjectKind = ProjectKind.NodeJsProject;
                result.InstallMethod = InstallMethod.NodeJsSourceBuild;

                string pkgText = FetchRootFileText(repo, "package.json", token);
                NodeToolchainInfo nodeInfo = NodeEnvService.DiscoverToolchain(settings);
                if (!nodeInfo.HasNode)
                {
                    result.CanAutoDeploy = false;
                    result.BlockerReason = "当前系统未检测到 Node.js 运行环境。";
                    result.ManualStepsHint = "请先安装 Node.js LTS（或检查设置中的 Node.js 路径）后重试部署。";
                    return;
                }

                AnalyzePackageJson(pkgText, hasPnpmLock, hasYarnLock, nodeInfo, result);
                if (!result.CanAutoDeploy)
                {
                    return;
                }

                result.RequiresUserAuthorization = true;
                result.AuthorizationReason = string.Format("将下载 Node.js 源码，使用 {0} 安装 npm 依赖{1}，并生成独立启动脚本。",
                    result.DetectedPackageManager,
                    result.NeedsNodeBuild ? "及执行项目构建" : "");
                result.InstallStrategySummary = string.Format("Node.js 项目 ({0} / 脚本: {1})",
                    result.DetectedPackageManager, result.NodeRunScript);
                result.PlannedActionsSummary = string.Format(
                    "1. 下载仓库源码压缩包\n2. 解压至 {0}\\src\n3. 使用 {1} 安装依赖（缓存置于 E 盘）\n{2}4. 生成启动脚本并验证可用性",
                    result.InstallDirectory,
                    result.DetectedPackageManager,
                    result.NeedsNodeBuild ? "   并执行构建脚本\n" : "");
                return;
            }

            // C. 其他明确可识别的脚本项目 (.bat / .ps1)
            if (hasWinScript)
            {
                result.ProjectKind = ProjectKind.ScriptProject;
                result.InstallMethod = InstallMethod.LocalScriptLauncher;
                result.CanAutoDeploy = true;
                result.RequiresUserAuthorization = true;
                result.AuthorizationReason = "该项目没有编译安装包，将下载源码并关联仓库内的 Windows 启动脚本（运行前仍需遵循系统安全策略）。";
                result.InstallStrategySummary = "Windows 本地脚本项目 (.bat/.cmd/.ps1)";
                result.PlannedActionsSummary = "1. 下载仓库源码\n2. 解压至 " + result.InstallDirectory + "\\src\n3. 自动匹配根目录下启动脚本并创建工具卡片";
                return;
            }

            // D. 其他需要特定编译工具链或容器的项目（明确说明卡点）
            if (hasDotNet)
            {
                result.ProjectKind = ProjectKind.DotNetProject;
                result.CanAutoDeploy = false;
                result.BlockerReason = "该项目为 .NET 源码项目，且未在 GitHub Releases 中提供已编译的 Windows 程序。";
                result.ManualStepsHint = "本机当前未检测到 .NET SDK 编译器。建议查看项目 Releases 是否有预编译版本，或安装 .NET SDK 后构建生成 EXE 再添加。";
                return;
            }
            if (hasGoMod)
            {
                result.ProjectKind = ProjectKind.GoProject;
                result.CanAutoDeploy = false;
                result.BlockerReason = "该项目为 Go 语言源码项目，且未发布 Windows 预编译发行版。";
                result.ManualStepsHint = "需要 Go 编译器进行构建（go build），建议安装 Go 工具链后手动编译。";
                return;
            }
            if (hasCargo)
            {
                result.ProjectKind = ProjectKind.RustProject;
                result.CanAutoDeploy = false;
                result.BlockerReason = "该项目为 Rust (Cargo) 源码项目，且未发布 Windows 预编译发行版。";
                result.ManualStepsHint = "需要 Rust/Cargo 工具链进行编译（cargo build --release）。";
                return;
            }
            if (hasPomOrGradle)
            {
                result.ProjectKind = ProjectKind.JavaProject;
                result.CanAutoDeploy = false;
                result.BlockerReason = "该项目为 Java (Maven/Gradle) 源码项目，且未发布可运行的 JAR/EXE 发行版。";
                result.ManualStepsHint = "请确认已安装 JDK 与构建工具，或从项目 Releases 下载已打包文件。";
                return;
            }
            if (hasDocker)
            {
                result.ProjectKind = ProjectKind.DockerProject;
                result.CanAutoDeploy = false;
                result.BlockerReason = "该项目主要依赖 Docker 容器环境运行。";
                result.ManualStepsHint = "需要通过 Docker Desktop 启动容器，暂不支持一键原生 Windows 自动部署。";
                return;
            }

            // E. 仅提供源码但官方文档/可信构建列表存在经过验证的 Windows 编译渠道（如 FFmpeg/FFmpeg -> BtbN/FFmpeg-Builds）
            TrustedBuildRecommendation trustedRec = TrustedBuildCatalog.FindRecommendation(repo);
            if (trustedRec != null && (settings == null || settings.EnableTrustedBuildRecommendation))
            {
                result.IsRecommendedThirdPartyBuild = true;
                result.RecommendedBuildSlug = trustedRec.RecommendedSlug;
                result.RecommendedBuildRepoUrl = trustedRec.RecommendedUrl;
                result.SourceTrustDisclosure = trustedRec.TrustDisclosure;
                result.CanAutoDeploy = true;
                result.RequiresUserAuthorization = true;
                result.AuthorizationReason = trustedRec.TrustDisclosure +
                    "\n\n点击“授权并继续”后，工具箱将自动转到该可信仓库获取 Windows 安装包。";
                result.InstallStrategySummary = (trustedRec.IsThirdPartyBuild ? "可信第三方构建推荐：" : "官方关联发布仓库：") +
                    trustedRec.RecommendedSlug;
                result.PlannedActionsSummary = string.Format(
                    "1. 原仓库 {0} 未直接提供 Windows 可执行 Release\n2. 切换并拉取可信构建源 {1} 的最新 Windows 版本\n3. 下载并校验文件完整性后自动部署与验证",
                    repo.FullName, trustedRec.RecommendedSlug);
                return;
            }

            // E2. Agent Skills / 多脚本工作流集合仓库（如 skills/*/SKILL.md、AGENTS.md、CLAUDE.md 与内置 Node/Python 脚本）
            if (IsAgentSkillsOrScriptsCollection(repo))
            {
                result.ProjectKind = ProjectKind.AgentSkillsProject;
                result.InstallMethod = InstallMethod.AgentSkillsRepository;
                result.CanAutoDeploy = true;
                result.RequiresUserAuthorization = true;
                if (!result.SuggestedTags.Contains("Agent Skills")) result.SuggestedTags.Add("Agent Skills");
                if (!result.SuggestedTags.Contains("多脚本工作流")) result.SuggestedTags.Add("多脚本工作流");
                result.AuthorizationReason = "该项目为 Agent Skills 与多脚本工作流仓库（包含 SKILL.md 技能规范及配套脚本）。\n将完整下载源码至 E 盘受管目录，并自动识别内置脚本、生成控制台与目录快捷入口。";
                result.InstallStrategySummary = "Agent Skills / 多脚本工作流集合（E 盘部署 + 控制台快捷脚本入口）";
                result.PlannedActionsSummary = string.Format(
                    "1. 下载仓库源码压缩包\n2. 解压至 {0}\\src\n3. 扫描 skills/ 与 scripts/ 中的可用技能文档及 Node.js / Python 脚本\n4. 生成控制台与目录快捷入口卡片",
                    result.InstallDirectory);
                return;
            }

            // F. 识别开发库 / SDK（禁止伪造可直接运行的应用入口）
            if (IsDeveloperLibraryRepo(repo))
            {
                result.IsDeveloperLibraryOnly = true;
                result.SuggestedBehaviorKind = ToolBehaviorKind.DeveloperLibrary;
                result.CanAutoDeploy = false;
                result.BlockerReason = "该项目本质上是开发库 / SDK 或底层源码组件，而非面向终端用户的独立桌面应用，因此不能伪造可运行的启动入口。";
                result.ManualStepsHint = "如确实需要源码归档，可手动下载代码后以“文件夹”形式加入工具箱查阅文档，或在代码中作为依赖库引入。";
                return;
            }

            result.ProjectKind = ProjectKind.UnknownProject;
            result.CanAutoDeploy = false;
            result.BlockerReason = "未在 Releases 中找到兼容当前 Windows 架构的发行版，也未识别出标准的 Python / Node.js / 脚本项目入口。";
            result.ManualStepsHint = "请打开项目 GitHub 页面查看 README 安装说明，下载后可通过「添加工具」手动关联。";
        }

        private bool TryFindBestWindowsReleaseAsset(
            GitHubRepoInfo repo,
            out GitHubReleaseInfo bestRelease,
            out GitHubAssetInfo bestAsset,
            out int bestScore)
        {
            bestRelease = null;
            bestAsset = null;
            bestScore = int.MinValue;

            if (repo.Releases == null || repo.Releases.Count == 0)
            {
                return false;
            }

            bool is64BitOs = Environment.Is64BitOperatingSystem;

            // 先检查正式 Release，若正式版中找不到再看 prerelease
            for (int pass = 0; pass < 2; pass++)
            {
                bool allowPre = (pass == 1);
                for (int i = 0; i < repo.Releases.Count; i++)
                {
                    GitHubReleaseInfo rel = repo.Releases[i];
                    if (rel.IsPrerelease && !allowPre) continue;
                    if (rel.Assets == null || rel.Assets.Count == 0) continue;

                    for (int j = 0; j < rel.Assets.Count; j++)
                    {
                        GitHubAssetInfo asset = rel.Assets[j];
                        int score = ScoreWindowsAsset(asset.Name, is64BitOs);
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestRelease = rel;
                            bestAsset = asset;
                        }
                    }

                    if (bestAsset != null && bestScore > 0)
                    {
                        return true;
                    }
                }
            }

            return bestAsset != null && bestScore > 0;
        }

        public static int ScoreWindowsAsset(string fileName, bool is64BitOs)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return -1000;
            string lower = fileName.ToLowerInvariant();
            string ext = Path.GetExtension(lower);

            // 排除校验和、签名、源码包、非 Windows 包
            string[] blockedTokens = new string[]
            {
                "sha256", "sha512", "sha1", "md5", "checksum", ".sig", ".asc", ".pdb", ".nupkg",
                ".blockmap", ".yml", ".yaml", "source", "linux", "ubuntu", "debian", "fedora",
                "darwin", "macos", "osx", "apple", "android", ".apk", ".ipa", ".dmg", ".pkg",
                ".appimage", ".deb", ".rpm", ".flatpak", ".snap"
            };
            for (int i = 0; i < blockedTokens.Length; i++)
            {
                if (lower.Contains(blockedTokens[i])) return -1000;
            }

            // 排除非当前芯片架构
            if (lower.Contains("arm64") || lower.Contains("aarch64") || lower.Contains("armv7") || lower.Contains("mips"))
            {
                return -1000;
            }

            bool supportedExt = (ext == ".zip" || ext == ".7z" || ext == ".exe" || ext == ".msi" ||
                lower.EndsWith(".zip.001") || lower.EndsWith(".7z.001"));
            if (!supportedExt)
            {
                return -1000;
            }

            int score = 10;

            // Windows 明确标识加分
            bool hasWinKeyword = lower.Contains("win") || lower.Contains("windows") || lower.Contains("msvc");
            if (hasWinKeyword) score += 40;

            // 架构匹配
            bool has64 = lower.Contains("x64") || lower.Contains("amd64") || lower.Contains("x86_64") || lower.Contains("win64") || lower.Contains("64bit");
            bool has32 = lower.Contains("x86") || lower.Contains("win32") || lower.Contains("i386") || lower.Contains("386") || lower.Contains("ia32") || lower.Contains("32bit");
            // 注意 "x86_64" 同时包含 "x86"
            if (lower.Contains("x86_64")) has32 = false;

            if (is64BitOs)
            {
                if (has64) score += 35;
                else if (has32) score += 10;
            }
            else
            {
                if (has64) return -1000;
                if (has32) score += 35;
            }

            // 便携版优先于安装版
            if (lower.Contains("portable") || lower.Contains("standalone") || lower.Contains("noinstall"))
            {
                score += 30;
            }

            if (ext == ".zip" || ext == ".7z")
            {
                // 对于 .zip，如果没有明确写 win/windows/exe/portable 且没有排除它，仅作中等加分
                score += hasWinKeyword ? 25 : 8;
            }
            else if (ext == ".exe")
            {
                score += LooksLikeInstaller(lower) ? 6 : 20;
            }
            else if (ext == ".msi")
            {
                score += 5;
            }

            // 避免只下载纯 CLI 工具压缩包（如果同时有 GUI）
            if (lower.Contains("cli") && !lower.Contains("gui"))
            {
                score -= 5;
            }

            return score;
        }

        public static bool LooksLikeInstaller(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            string lower = fileName.ToLowerInvariant();
            return lower.EndsWith(".msi") ||
                   lower.Contains("setup") ||
                   lower.Contains("installer") ||
                   lower.Contains("install.") ||
                   lower.Contains("bootstrap") ||
                   lower.Contains("inno") ||
                   lower.Contains("nsis");
        }

        private static bool HasWindowsInstallerContext(
            GitHubReleaseInfo release,
            GitHubAssetInfo primaryAsset,
            GitHubRepoInfo repo,
            List<ReleaseAssetPackageItem> requiredAssets)
        {
            if (primaryAsset == null) return false;
            if (LooksLikeInstaller(primaryAsset.Name)) return true;

            // 多文件分卷安装包（如 EXE + 1个或多个 .bin / .cab / .msi 分卷）一律视为安装器而非单文件绿色程序
            if (requiredAssets != null && requiredAssets.Count > 1)
            {
                return true;
            }

            string combinedNotes = ((release != null ? release.Body : string.Empty) + "\n" +
                                    (repo != null ? repo.ReadmeContent : string.Empty)).ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(combinedNotes))
            {
                bool mentionsExeRun = combinedNotes.Contains("run the *.exe") ||
                                      combinedNotes.Contains("run the installer") ||
                                      combinedNotes.Contains("to install") ||
                                      combinedNotes.Contains("installation files") ||
                                      combinedNotes.Contains("setup wizard") ||
                                      combinedNotes.Contains("安装向导") ||
                                      combinedNotes.Contains("运行安装程序");
                if (mentionsExeRun && !combinedNotes.Contains("portable") && !combinedNotes.Contains("green"))
                {
                    return true;
                }
            }

            return false;
        }

        public List<ReleaseAssetPackageItem> ResolvePackageAssets(
            GitHubReleaseInfo release,
            GitHubAssetInfo primaryAsset,
            GitHubRepoInfo repo,
            string token,
            out List<string> missingHints)
        {
            missingHints = new List<string>();
            List<ReleaseAssetPackageItem> items = new List<ReleaseAssetPackageItem>();
            if (primaryAsset == null) return items;

            HashSet<string> addedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<GitHubAssetInfo> companions = new List<GitHubAssetInfo>();

            if (release != null && release.Assets != null)
            {
                string primaryName = primaryAsset.Name ?? string.Empty;
                string primaryLower = primaryName.ToLowerInvariant();
                string primaryExt = Path.GetExtension(primaryLower);
                string stem = Path.GetFileNameWithoutExtension(primaryLower);

                // 去掉常见安装器后缀形成备用前缀（如 App-1.0-setup.exe -> App-1.0）
                string altStem = Regex.Replace(stem, @"[-_.](?:setup|installer|install|win64|win32)$", string.Empty, RegexOptions.IgnoreCase);
                string multiPartZipBase = string.Empty;
                Match partMatch = Regex.Match(primaryLower, @"^(.+?)\.part0*1\.(rar|exe|zip|7z)$", RegexOptions.IgnoreCase);
                if (partMatch.Success) multiPartZipBase = partMatch.Groups[1].Value;

                string releaseNotes = (release.Body ?? string.Empty);
                string releaseNotesLower = releaseNotes.ToLowerInvariant();
                string readmeNotes = (repo != null ? repo.ReadmeContent : string.Empty) ?? string.Empty;
                string combinedNotesLower = (releaseNotes + "\n" + readmeNotes).ToLowerInvariant();
                bool notesMentionBinWildcard = releaseNotesLower.Contains("*.bin") || releaseNotesLower.Contains(".bin");
                bool notesMentionCabWildcard = releaseNotesLower.Contains("*.cab") || releaseNotesLower.Contains(".cab");

                for (int i = 0; i < release.Assets.Count; i++)
                {
                    GitHubAssetInfo cand = release.Assets[i];
                    if (cand == null || string.IsNullOrWhiteSpace(cand.Name)) continue;
                    if (string.Equals(cand.Name, primaryAsset.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsNonWindowsOrMetadataAsset(cand.Name)) continue;

                    string cLower = cand.Name.ToLowerInvariant();
                    string cExt = Path.GetExtension(cLower);
                    bool matched = false;

                    // 规则 1：同前缀分卷数据包（如 Foo-1.4.5-windows-1.bin, Foo-1.4.5-windows-2.bin, Foo.cab 等）
                    if ((cExt == ".bin" || cExt == ".cab" || cExt == ".pak" || cExt == ".dat" || cExt == ".mst" || cExt == ".msp") &&
                        (cLower.StartsWith(stem) || (!string.IsNullOrEmpty(altStem) && altStem.Length >= 4 && cLower.StartsWith(altStem))))
                    {
                        matched = true;
                    }
                    // 规则 2：.msi + 同批 .cab，或 setup.exe + 同前缀 .msi
                    else if ((primaryExt == ".msi" && cExt == ".cab") ||
                             (primaryExt == ".exe" && LooksLikeInstaller(primaryLower) && cExt == ".msi" &&
                              (!string.IsNullOrEmpty(altStem) && cLower.StartsWith(altStem))))
                    {
                        matched = true;
                    }
                    // 规则 3：分卷压缩包（.z01/.z02, .001/.002, .r00/.r01, .part2.rar）
                    else if ((primaryExt == ".zip" && Regex.IsMatch(cLower, @"^" + Regex.Escape(stem) + @"\.z\d{2}$")) ||
                             (Regex.IsMatch(cLower, @"^" + Regex.Escape(stem) + @"\.\d{3}$")) ||
                             (!string.IsNullOrEmpty(multiPartZipBase) && Regex.IsMatch(cLower, @"^" + Regex.Escape(multiPartZipBase) + @"\.part\d+\.(rar|zip|7z|exe)$")))
                    {
                        matched = true;
                    }
                    // 规则 4：Release 说明中明确点名或通配声明了必需配套文件
                    else if (releaseNotes.IndexOf(cand.Name, StringComparison.OrdinalIgnoreCase) >= 0 &&
                             (cExt == ".bin" || cExt == ".cab" || cExt == ".msi" || cExt == ".pak" || cExt == ".dat" || Regex.IsMatch(cExt, @"^\.(z\d{2}|\d{3})$")))
                    {
                        matched = true;
                    }
                    else if ((notesMentionBinWildcard && cExt == ".bin") ||
                             (notesMentionCabWildcard && cExt == ".cab"))
                    {
                        matched = true;
                    }

                    if (matched && addedNames.Add(cand.Name))
                    {
                        companions.Add(cand);
                    }
                }

                // 排序配套分卷（按文件名自然升序）
                companions.Sort(delegate(GitHubAssetInfo a, GitHubAssetInfo b)
                {
                    return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });

                // 完整性检查 A：编号分卷连续性校验（例如存在 -2.bin 却缺少 -1.bin）
                CheckSequentialVolumeGaps(companions, missingHints);

                // 完整性检查 B：Release 说明中明确数量核对（如 "download all three Windows files" / "both *.bin"）
                CheckReleaseNoteDeclaredCount(releaseNotesLower, primaryAsset, companions, missingHints);
            }

            // 配套分卷排在前面先下载校验，最后运行主安装程序（确保启动安装器前所有 .bin 已完整在同目录）
            for (int i = 0; i < companions.Count; i++)
            {
                GitHubAssetInfo comp = companions[i];
                items.Add(new ReleaseAssetPackageItem
                {
                    Asset = comp,
                    ExpectedSha256 = ResolveAssetSha256(release, comp, token),
                    IsPrimary = false,
                    RoleDescription = "配套分卷/数据文件"
                });
            }

            items.Add(new ReleaseAssetPackageItem
            {
                Asset = primaryAsset,
                ExpectedSha256 = ResolveAssetSha256(release, primaryAsset, token),
                IsPrimary = true,
                RoleDescription = LooksLikeInstaller(primaryAsset.Name) || companions.Count > 0 ? "主安装程序" : "主发行包"
            });

            // 若因 API 限流降级网页解析导致某些选中附件大小为 0，轻量 HEAD 补齐准确文件大小
            if (items.Count <= 6)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    GitHubAssetInfo a = items[i].Asset;
                    if (a != null && a.Size <= 0 && !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl))
                    {
                        long headLen = GitHubApiService.TryResolveRemoteFileSize(a.BrowserDownloadUrl);
                        if (headLen > 0) a.Size = headLen;
                    }
                }
            }

            return items;
        }

        private static bool IsNonWindowsOrMetadataAsset(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return true;
            string lower = fileName.ToLowerInvariant();
            string[] ignored = new string[]
            {
                "mac", "macos", "darwin", "osx", "apple", ".dmg", ".pkg",
                "linux", "ubuntu", "debian", "fedora", ".appimage", ".deb", ".rpm", ".whl",
                ".sha256", ".sha512", ".sha1", ".md5", ".sig", ".asc", ".txt", ".json", ".yml", ".yaml", ".blockmap",
                "checksum", "source"
            };
            for (int i = 0; i < ignored.Length; i++)
            {
                if (lower.Contains(ignored[i])) return true;
            }
            return false;
        }

        private static void CheckSequentialVolumeGaps(List<GitHubAssetInfo> companions, List<string> missingHints)
        {
            if (companions == null || companions.Count == 0) return;

            Regex seqRegex = new Regex(@"^(?<prefix>.+?[-_.])(?<num>\d{1,3})(?<ext>\.(?:bin|cab|pak|dat|z\d{2}|\d{3}))$", RegexOptions.IgnoreCase);
            Dictionary<string, List<int>> groups = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, int> widthMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < companions.Count; i++)
            {
                Match m = seqRegex.Match(companions[i].Name);
                if (!m.Success) continue;
                string key = m.Groups["prefix"].Value + "|" + m.Groups["ext"].Value;
                int num;
                if (int.TryParse(m.Groups["num"].Value, out num))
                {
                    if (!groups.ContainsKey(key))
                    {
                        groups[key] = new List<int>();
                        widthMap[key] = m.Groups["num"].Value.Length;
                    }
                    groups[key].Add(num);
                }
            }

            foreach (KeyValuePair<string, List<int>> kv in groups)
            {
                if (kv.Value.Count == 0) continue;
                int maxNum = 0;
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    if (kv.Value[i] > maxNum) maxNum = kv.Value[i];
                }
                int startNum = kv.Value.Contains(0) ? 0 : 1;
                string[] parts = kv.Key.Split('|');
                int width = widthMap[kv.Key];

                for (int n = startNum; n <= maxNum; n++)
                {
                    if (!kv.Value.Contains(n))
                    {
                        string expectedName = parts[0] + n.ToString().PadLeft(width, '0') + parts[1];
                        if (!missingHints.Contains(expectedName))
                        {
                            missingHints.Add(expectedName);
                        }
                    }
                }
            }
        }

        private static void CheckReleaseNoteDeclaredCount(
            string releaseNotesLower,
            GitHubAssetInfo primary,
            List<GitHubAssetInfo> companions,
            List<string> missingHints)
        {
            if (string.IsNullOrWhiteSpace(releaseNotesLower)) return;

            int declaredTotal = ParseDeclaredWindowsFileCount(releaseNotesLower);
            int actualTotal = 1 + (companions != null ? companions.Count : 0);
            if (declaredTotal > 1 && actualTotal < declaredTotal)
            {
                string hint = string.Format("Release 说明要求共 {0} 个 Windows 安装文件，但仅获取到 {1} 个（主文件：{2}）",
                    declaredTotal, actualTotal, primary.Name);
                if (!missingHints.Contains(hint))
                {
                    missingHints.Add(hint);
                }
            }

            if ((releaseNotesLower.Contains("both *.bin") || releaseNotesLower.Contains("two *.bin")) &&
                CountByExt(companions, ".bin") < 2)
            {
                string hint = "Release 说明要求包含 2 个 *.bin 分卷文件，当前缺失部分 .bin 分卷";
                if (!missingHints.Contains(hint))
                {
                    missingHints.Add(hint);
                }
            }
        }

        private static int CountByExt(List<GitHubAssetInfo> assets, string ext)
        {
            int count = 0;
            if (assets == null) return 0;
            for (int i = 0; i < assets.Count; i++)
            {
                if (string.Equals(Path.GetExtension(assets[i].Name), ext, StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }
            return count;
        }

        private static int ParseDeclaredWindowsFileCount(string textLower)
        {
            Match m = Regex.Match(textLower, @"download\s+all\s+(\d+|two|three|four|five|six)\s+(?:windows\s+)?(?:installation\s+)?files", RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            string token = m.Groups[1].Value.ToLowerInvariant();
            switch (token)
            {
                case "two": return 2;
                case "three": return 3;
                case "four": return 4;
                case "five": return 5;
                case "six": return 6;
                default:
                    int n;
                    return int.TryParse(token, out n) ? n : 0;
            }
        }

        private static string FormatRequiredAssetsSummary(List<ReleaseAssetPackageItem> required)
        {
            if (required == null || required.Count == 0) return string.Empty;
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < required.Count; i++)
            {
                GitHubAssetInfo a = required[i].Asset;
                if (a == null) continue;
                string sizeStr = a.Size > 0 ? FormatFileSize(a.Size) : "未知大小";
                if (sb.Length > 0) sb.Append("\n");
                sb.Append(string.Format("   - {0} ({1}, {2})", a.Name, sizeStr, required[i].RoleDescription));
            }
            return sb.ToString();
        }

        public static string FormatFileSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return string.Format("{0:F1} KB", bytes / 1024.0);
            if (bytes < 1024L * 1024L * 1024L) return string.Format("{0:F1} MB", bytes / (1024.0 * 1024.0));
            return string.Format("{0:F2} GB", bytes / (1024.0 * 1024.0 * 1024.0));
        }

        private string ResolveAssetSha256(GitHubReleaseInfo release, GitHubAssetInfo targetAsset, string token)
        {
            if (targetAsset != null && !string.IsNullOrWhiteSpace(targetAsset.DigestSha256))
            {
                return targetAsset.DigestSha256;
            }
            if (release == null || targetAsset == null) return string.Empty;

            // 先检查 Release 说明正文内是否附带哈希表
            if (!string.IsNullOrWhiteSpace(release.Body))
            {
                string fromBody = ExtractSha256ForFile(release.Body, targetAsset.Name);
                if (!string.IsNullOrEmpty(fromBody)) return fromBody;
            }

            if (release.Assets == null) return string.Empty;

            for (int i = 0; i < release.Assets.Count; i++)
            {
                GitHubAssetInfo a = release.Assets[i];
                string lower = (a.Name ?? "").ToLowerInvariant();
                if ((lower.Contains("sha256") || lower.Contains("checksum")) &&
                    (lower.EndsWith(".txt") || lower.EndsWith(".sha256") || !lower.Contains(".")))
                {
                    if (a.Size > 0 && a.Size < 262144)
                    {
                        string content = _api.DownloadTextFile(a.BrowserDownloadUrl, token);
                        string matched = ExtractSha256ForFile(content, targetAsset.Name);
                        if (!string.IsNullOrEmpty(matched))
                        {
                            return matched;
                        }
                    }
                }
            }
            return string.Empty;
        }

        public static string ExtractSha256ForFile(string checksumText, string fileName)
        {
            if (string.IsNullOrWhiteSpace(checksumText) || string.IsNullOrWhiteSpace(fileName))
            {
                return string.Empty;
            }

            string[] lines = checksumText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Regex hex64 = new Regex(@"\b([a-fA-F0-9]{64})\b", RegexOptions.Compiled);

            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].IndexOf(fileName, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Match m = hex64.Match(lines[i]);
                    if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
                }
            }

            // 如果是单文件校验（如 foo.zip.sha256 里只有一行哈希）
            if (lines.Length == 1)
            {
                Match m = hex64.Match(lines[0]);
                if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
            }
            return string.Empty;
        }

        private void DetectPythonEntryAndWebMode(GitHubRepoInfo repo, string reqText, string pyprojText, ProjectAnalysisResult result)
        {
            string readme = repo.ReadmeContent ?? string.Empty;
            string combined = (reqText + "\n" + pyprojText + "\n" + readme).ToLowerInvariant();

            // 识别是否为 Web 服务型 Python 应用
            if (combined.Contains("gradio") || combined.Contains("streamlit") || combined.Contains("uvicorn") ||
                combined.Contains("fastapi") || combined.Contains("flask") || combined.Contains("webui"))
            {
                result.IsWebServiceApp = true;
                if (combined.Contains("streamlit")) result.DefaultWebPort = 8501;
                else if (combined.Contains("gradio") || combined.Contains("7860")) result.DefaultWebPort = 7860;
                else if (combined.Contains("5000")) result.DefaultWebPort = 5000;
                else if (combined.Contains("8000")) result.DefaultWebPort = 8000;
                else result.DefaultWebPort = 7860;
            }

            // 收集候选入口
            string[] preferredNames = new string[]
            {
                "gui.pyw", "gui.py", "app.py", "webui.py", "main.py", "run.py", "start.py",
                repo.Repo.Replace("-", "_") + ".py", "__main__.py"
            };

            for (int i = 0; i < preferredNames.Length; i++)
            {
                if (HasRootFile(repo, preferredNames[i]))
                {
                    result.CandidateEntries.Add(preferredNames[i]);
                }
            }

            // 从 README 提取 `python xxx.py`
            Match m = Regex.Match(readme, @"(?:python3?|py)\s+([A-Za-z0-9_.\-/\\]+\.pyw?)", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                string readmeEntry = m.Groups[1].Value.Replace("/", "\\");
                if (!result.CandidateEntries.Contains(readmeEntry))
                {
                    result.CandidateEntries.Insert(0, readmeEntry);
                }
            }

            // 从 RootContents 补充其余 .py 文件
            for (int i = 0; i < repo.RootContents.Count; i++)
            {
                GitHubContentItem item = repo.RootContents[i];
                string lowerPy = item.Name.ToLowerInvariant();
                if (string.Equals(item.Type, "file", StringComparison.OrdinalIgnoreCase) &&
                    (lowerPy.EndsWith(".py") || lowerPy.EndsWith(".pyw")) &&
                    lowerPy != "setup.py" && lowerPy != "fastentrypoints.py" && lowerPy != "versioneer.py" &&
                    lowerPy != "conftest.py" && lowerPy != "noxfile.py" && lowerPy != "fabfile.py")
                {
                    if (!result.CandidateEntries.Contains(item.Name))
                    {
                        result.CandidateEntries.Add(item.Name);
                    }
                }
            }

            if (result.CandidateEntries.Count > 0)
            {
                result.DetectedEntryFile = result.CandidateEntries[0];
            }
        }

        private void AnalyzePackageJson(
            string pkgText,
            bool hasPnpmLock,
            bool hasYarnLock,
            NodeToolchainInfo nodeInfo,
            ProjectAnalysisResult result)
        {
            Dictionary<string, object> pkg = JsonHelper.Deserialize<Dictionary<string, object>>(pkgText);
            if (pkg == null)
            {
                result.CanAutoDeploy = false;
                result.BlockerReason = "无法解析项目根目录的 package.json。";
                result.ManualStepsHint = "请确认仓库根目录 package.json 格式合法。";
                return;
            }

            // 判断可用包管理器（优先尊重 lockfile，若未安装对应工具则智能降级到本机已有工具）
            if (hasPnpmLock && !string.IsNullOrEmpty(nodeInfo.PnpmCmdPath))
            {
                result.DetectedPackageManager = "pnpm";
            }
            else if (hasYarnLock && !string.IsNullOrEmpty(nodeInfo.YarnCmdPath))
            {
                result.DetectedPackageManager = "yarn";
            }
            else if (!string.IsNullOrEmpty(nodeInfo.NpmCmdPath))
            {
                result.DetectedPackageManager = "npm";
            }
            else if (!string.IsNullOrEmpty(nodeInfo.PnpmCmdPath))
            {
                result.DetectedPackageManager = "pnpm";
            }
            else
            {
                result.CanAutoDeploy = false;
                result.BlockerReason = "已检测到 Node.js，但未检测到 npm / pnpm / yarn 包管理器。";
                result.ManualStepsHint = "请确保 npm 或 pnpm 已安装并可在终端运行。";
                return;
            }

            Dictionary<string, object> scripts = pkg.ContainsKey("scripts") ? pkg["scripts"] as Dictionary<string, object> : null;
            string pkgLower = pkgText.ToLowerInvariant();
            bool hasElectron = pkgLower.Contains("\"electron\"");

            if (scripts != null)
            {
                string[] scriptPriority = hasElectron
                    ? new string[] { "electron", "start", "dev", "preview" }
                    : new string[] { "start", "dev", "serve", "preview" };

                for (int i = 0; i < scriptPriority.Length; i++)
                {
                    if (scripts.ContainsKey(scriptPriority[i]))
                    {
                        result.NodeRunScript = scriptPriority[i];
                        break;
                    }
                }

                // 若有 build 且运行脚本为 start/preview（非 dev），提示需要 build
                if (scripts.ContainsKey("build") &&
                    (result.NodeRunScript == "start" || result.NodeRunScript == "preview"))
                {
                    // 仅在不是纯粹 node index.js 时或包含 typescript/vite/next 时才提前 build
                    if (pkgLower.Contains("vite") || pkgLower.Contains("next") || pkgLower.Contains("typescript") || pkgLower.Contains("webpack"))
                    {
                        result.NeedsNodeBuild = true;
                    }
                }
            }

            if (string.IsNullOrEmpty(result.NodeRunScript))
            {
                object mainObj;
                if (pkg.TryGetValue("main", out mainObj) && mainObj != null && !string.IsNullOrWhiteSpace(mainObj.ToString()))
                {
                    result.DetectedEntryFile = mainObj.ToString();
                    result.NodeRunScript = "__NODE_MAIN__";
                }
                else if (HasRootFile(result.RepoInfo, "index.js"))
                {
                    result.DetectedEntryFile = "index.js";
                    result.NodeRunScript = "__NODE_MAIN__";
                }
                else
                {
                    result.CanAutoDeploy = false;
                    result.BlockerReason = "package.json 中未找到可识别的启动脚本 (start/dev/serve/main)。";
                    result.ManualStepsHint = "该项目可能是纯前端库或 CLI 工具库，请查看 README 手动配置运行方式。";
                    return;
                }
            }

            // 识别 Web 服务端口
            if (!hasElectron && (pkgLower.Contains("vite") || pkgLower.Contains("next") || pkgLower.Contains("express") ||
                                 pkgLower.Contains("react-scripts") || pkgLower.Contains("webpack-dev-server") ||
                                 result.NodeRunScript == "dev" || result.NodeRunScript == "serve"))
            {
                result.IsWebServiceApp = true;
                if (pkgLower.Contains("vite")) result.DefaultWebPort = 5173;
                else if (pkgLower.Contains("next") || pkgLower.Contains("react-scripts")) result.DefaultWebPort = 3000;
                else if (pkgLower.Contains("8080")) result.DefaultWebPort = 8080;
                else result.DefaultWebPort = 3000;
            }

            result.CanAutoDeploy = true;
        }

        private string FetchRootFileText(GitHubRepoInfo repo, string fileName, string token)
        {
            for (int i = 0; i < repo.RootContents.Count; i++)
            {
                GitHubContentItem item = repo.RootContents[i];
                if (string.Equals(item.Name, fileName, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(item.DownloadUrl))
                {
                    return _api.DownloadTextFile(item.DownloadUrl, token);
                }
            }
            return string.Empty;
        }

        private static bool HasRootFile(GitHubRepoInfo repo, string fileName)
        {
            if (repo == null || repo.RootContents == null) return false;
            for (int i = 0; i < repo.RootContents.Count; i++)
            {
                if (string.Equals(repo.RootContents[i].Name, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasRootExtension(GitHubRepoInfo repo, string ext)
        {
            if (repo == null || repo.RootContents == null) return false;
            for (int i = 0; i < repo.RootContents.Count; i++)
            {
                if (repo.RootContents[i].Name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public static void ClassifyByLocalRules(GitHubRepoInfo repo, ProjectAnalysisResult result, List<CategoryItem> categories)
        {
            string readmeHead = string.IsNullOrEmpty(repo.ReadmeContent)
                ? string.Empty
                : (repo.ReadmeContent.Length > 3000 ? repo.ReadmeContent.Substring(0, 3000) : repo.ReadmeContent);
            // 去除 README 中的图片链接与 URL，避免 badge 中的 svg/png/https 干扰分类判断
            readmeHead = Regex.Replace(readmeHead, @"!\[[^\]]*\]\([^\)]*\)", " ");
            readmeHead = Regex.Replace(readmeHead, @"https?://\S+", " ");

            string text = (
                (repo.Name ?? "") + " " +
                (repo.Description ?? "") + " " +
                string.Join(" ", repo.Topics.ToArray()) + " " +
                readmeHead
            ).ToLowerInvariant();

            Dictionary<string, string[]> rules = new Dictionary<string, string[]>();
            rules["cat_video"] = new string[]
            {
                "youtube", "yt-dlp", "youtube-dl", "video", "ffmpeg", "bilibili", "mp4", "mkv", "flv",
                "subtitle", "srt", "obs", "recorder", "screen record", "media player", "transcode", "视频", "录屏", "字幕"
            };
            rules["cat_image"] = new string[]
            {
                "pixel art", "pixelorama", "sprite", "spritesheet", "aseprite", "tileset", "palette", "background removal",
                "background remover", "remove background", "rembg", "image", "photo", "picture", "png", "jpg", "webp",
                "svg", "ocr", "upscale", "waifu2x", "screenshot", "pillow", "opencv", "gimp", "图片", "图像", "截图", "抠图", "像素", "动画"
            };
            rules["cat_ai"] = new string[]
            {
                "llm", "openai", "chatgpt", "gpt", "claude", "gemini", "ollama", "comfyui", "stable-diffusion",
                "stable diffusion", "whisper", "transcribe", "speech recognition", "tts", "langchain", "rag", "agent",
                "mcp", "pytorch", "tensorflow", "huggingface", "machine learning", "artificial intelligence", "大模型", "人工智能", "转文字"
            };
            rules["cat_network"] = new string[]
            {
                "proxy", "vpn", "clash", "v2ray", "sing-box", "http", "curl", "network", "dns", "ssh", "sftp",
                "torrent", "aria2", "crawler", "scraper", "ping", "packet", "wireshark", "网络", "代理", "抓包"
            };
            rules["cat_file"] = new string[]
            {
                "file manager", "rename", "pdf", "markdown", "docx", "xlsx", "csv", "archive", "unzip", "7zip",
                "sync", "backup", "duplicate", "converter", "pandoc", "everything", "文件", "重命名", "转换", "压缩"
            };
            rules["cat_dev"] = new string[]
            {
                "developer", "ide", "editor", "git", "compiler", "debugger", "terminal", "cli", "sdk", "api",
                "json", "yaml", "regex", "sql", "sqlite", "postman", "docker", "kubernetes", "vscode", "开发", "调试", "代码"
            };
            rules["cat_embedded"] = new string[]
            {
                "velxio", "arduino", "esp32", "stm32", "rp2040", "raspberry pi", "circuit", "simulator", "emulator",
                "wokwi", "spice", "avr8", "embedded", "micropython", "esp-idf", "电路", "仿真", "嵌入式", "单片机"
            };
            rules["cat_system"] = new string[]
            {
                "registry", "cleaner", "monitor", "cpu", "gpu", "tray", "hotkey", "clipboard",
                "autostart", "optimizer", "debloater", "powertoys", "windows utility", "系统", "清理", "剪贴板", "快捷键"
            };

            string bestCategoryId = "cat_other";
            int bestScore = 0;

            foreach (KeyValuePair<string, string[]> kv in rules)
            {
                int score = 0;
                for (int i = 0; i < kv.Value.Length; i++)
                {
                    string kw = kv.Value[i];
                    if (text.Contains(kw))
                    {
                        // 仓库名或描述命中权重更高
                        bool inTitleOrDesc = ((repo.Name ?? "") + " " + (repo.Description ?? "")).ToLowerInvariant().Contains(kw);
                        score += inTitleOrDesc ? 5 : 1;
                    }
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    bestCategoryId = kv.Key;
                }
            }

            result.SuggestedCategoryId = bestCategoryId;
            result.ClassificationSource = bestScore > 0 ? "本地元数据规则引擎" : "默认分类";
            SyncCategoryName(result, categories);

            // 生成简洁标签
            List<string> tags = new List<string>();
            tags.Add("GitHub");
            if (result.ProjectKind == ProjectKind.PythonProject) tags.Add("Python");
            else if (result.ProjectKind == ProjectKind.NodeJsProject) tags.Add("Node.js");
            else if (result.ProjectKind == ProjectKind.WindowsBinaryRelease) tags.Add("Windows");

            for (int i = 0; i < repo.Topics.Count && tags.Count < 4; i++)
            {
                string tp = repo.Topics[i];
                if (!string.IsNullOrWhiteSpace(tp) && !tags.Contains(tp))
                {
                    tags.Add(tp);
                }
            }
            result.SuggestedTags = tags;
        }

        private static void DetectBehaviorAndAdapter(GitHubRepoInfo repo, ProjectAnalysisResult result)
        {
            if (repo == null || result == null) return;
            if (result.IsDeveloperLibraryOnly)
            {
                result.SuggestedBehaviorKind = ToolBehaviorKind.DeveloperLibrary;
                return;
            }

            if (result.IsWebServiceApp)
            {
                result.SuggestedBehaviorKind = ToolBehaviorKind.WebService;
                result.RecommendedAdapterId = "web_service";
                return;
            }

            string slugLower = (repo.FullName ?? string.Empty).ToLowerInvariant();
            string nameLower = (repo.Name ?? string.Empty).ToLowerInvariant();
            string assetLower = result.SelectedAsset != null ? (result.SelectedAsset.Name ?? string.Empty).ToLowerInvariant() : string.Empty;
            string descLower = (repo.Description ?? string.Empty).ToLowerInvariant();
            string readmeHead = string.IsNullOrEmpty(repo.ReadmeContent)
                ? string.Empty
                : (repo.ReadmeContent.Length > 2500 ? repo.ReadmeContent.Substring(0, 2500).ToLowerInvariant() : repo.ReadmeContent.ToLowerInvariant());

            if (slugLower.Contains("ffmpeg") || nameLower.Contains("ffmpeg") || assetLower.Contains("ffmpeg"))
            {
                result.SuggestedBehaviorKind = ToolBehaviorKind.CliCommandLine;
                result.RecommendedAdapterId = "ffmpeg";
                return;
            }

            string[] knownCliNames = new string[]
            {
                "yt-dlp", "youtube-dl", "aria2", "aria2c", "curl", "wget", "pandoc", "jq", "ripgrep",
                "fd", "fzf", "exiftool", "imagemagick", "rclone", "restic", "gh", "bat"
            };
            bool matchesKnownCli = false;
            for (int i = 0; i < knownCliNames.Length; i++)
            {
                if (nameLower == knownCliNames[i] || slugLower.EndsWith("/" + knownCliNames[i]))
                {
                    matchesKnownCli = true;
                    break;
                }
            }

            bool hasGuiSignals = descLower.Contains("gui") || descLower.Contains("desktop app") ||
                                 descLower.Contains("electron") || descLower.Contains("tauri") ||
                                 assetLower.Contains("gui") || assetLower.Contains("setup") ||
                                 readmeHead.Contains("pyqt") || readmeHead.Contains("pyside") ||
                                 readmeHead.Contains("tkinter") || readmeHead.Contains("godot") ||
                                 readmeHead.Contains("imgui");

            bool hasCliSignals = matchesKnownCli ||
                                 (!hasGuiSignals && (descLower.Contains("command-line") || descLower.Contains("command line") ||
                                  descLower.Contains("cli tool") || descLower.Contains("terminal tool") ||
                                  readmeHead.Contains("usage: " + nameLower)));

            if (hasCliSignals)
            {
                result.SuggestedBehaviorKind = ToolBehaviorKind.CliCommandLine;
                result.RecommendedAdapterId = "cli";
                return;
            }

            if (result.InstallMethod == InstallMethod.AgentSkillsRepository)
            {
                result.SuggestedBehaviorKind = ToolBehaviorKind.CliCommandLine;
                result.RecommendedAdapterId = "cli";
                return;
            }

            if (result.InstallMethod == InstallMethod.LocalScriptLauncher)
            {
                result.SuggestedBehaviorKind = ToolBehaviorKind.ScriptTool;
                return;
            }

            result.SuggestedBehaviorKind = ToolBehaviorKind.GuiDesktop;
            IToolAdapter adapter = ToolAdapterRegistry.FindForAnalysis(result);
            result.RecommendedAdapterId = adapter != null ? adapter.AdapterId : "win_portable";
        }

        private static bool IsAgentSkillsOrScriptsCollection(GitHubRepoInfo repo)
        {
            if (repo == null) return false;
            bool hasSkillsDir = HasRootFile(repo, "skills") || HasRootFile(repo, ".claude") ||
                                HasRootFile(repo, ".codex") || HasRootFile(repo, ".agent");
            bool hasAgentDoc = HasRootFile(repo, "AGENTS.md") || HasRootFile(repo, "CLAUDE.md") || HasRootFile(repo, "SKILL.md");
            if (hasSkillsDir || hasAgentDoc) return true;

            string desc = ((repo.Description ?? string.Empty) + " " + string.Join(" ", repo.Topics.ToArray())).ToLowerInvariant();
            bool hasSkillWord = desc.Contains("agent skill") || desc.Contains("agent-skill") || desc.Contains("skills") || desc.Contains("skill.md");
            bool hasAgentWord = desc.Contains("claude code") || desc.Contains("codex") || desc.Contains("agent");
            return hasSkillWord && hasAgentWord;
        }

        private static bool IsDeveloperLibraryRepo(GitHubRepoInfo repo)
        {
            if (repo == null) return false;
            if (repo.Releases != null && repo.Releases.Count > 0) return false;
            string desc = ((repo.Description ?? string.Empty) + " " + string.Join(" ", repo.Topics.ToArray())).ToLowerInvariant();
            bool hasLibWord = desc.Contains("library") || desc.Contains("sdk") || desc.Contains("framework") ||
                              desc.Contains("header-only") || desc.Contains("bindings") || desc.Contains("wrapper for");
            bool hasAppWord = desc.Contains("application") || desc.Contains("desktop app") || desc.Contains("gui") ||
                              desc.Contains("cli tool") || desc.Contains("command-line tool");
            return hasLibWord && !hasAppWord;
        }

        private static void SyncCategoryName(ProjectAnalysisResult result, List<CategoryItem> categories)
        {
            result.SuggestedCategoryName = "其他工具";
            if (categories == null) return;
            for (int i = 0; i < categories.Count; i++)
            {
                if (string.Equals(categories[i].Id, result.SuggestedCategoryId, StringComparison.OrdinalIgnoreCase))
                {
                    result.SuggestedCategoryName = categories[i].Name;
                    return;
                }
            }
        }

        public static string SanitizeDirectoryName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "github_tool";
            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool bad = false;
                for (int j = 0; j < invalid.Length; j++)
                {
                    if (c == invalid[j]) { bad = true; break; }
                }
                sb.Append(bad ? '_' : c);
            }
            return sb.ToString().Trim();
        }
    }
}
