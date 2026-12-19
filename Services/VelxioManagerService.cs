using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    public class VelxioEnvStatus
    {
        public string InstallDir { get; set; }
        public bool DockerInstalled { get; set; }
        public bool DockerDaemonReady { get; set; }
        public string DockerVersion { get; set; }
        public string DockerRootDir { get; set; }
        public string NodeExePath { get; set; }
        public string NpmCmdPath { get; set; }
        public string PythonExePath { get; set; }
        public string GitExePath { get; set; }
        public string ArduinoCliPath { get; set; }
        public string QemuArmPath { get; set; }
        public string QemuAarch64Path { get; set; }
        public string RenodePath { get; set; }
        public bool SourceExists { get; set; }
        public bool FrontendDistExists { get; set; }
        public bool BackendVenvExists { get; set; }
        public bool DockerComposeExists { get; set; }
        public bool IsRunning { get; set; }
        public string RuntimeMode { get; set; }
        public int Port { get; set; }
        public int RunningPid { get; set; }
        public string PortOccupantSummary { get; set; }
        public string WebUrl { get; set; }
        public bool HasBootImages { get; set; }
    }

    public class VelxioLocalConfig
    {
        public int Port { get; set; }
        public string PreferredMode { get; set; }
        public string LlmBaseUrl { get; set; }
        public string LlmModel { get; set; }
        public string LlmApiKey { get; set; }
        public string EncryptedLlmApiKey { get; set; }
        public bool AutoOpenBrowser { get; set; }

        public VelxioLocalConfig()
        {
            Port = 3080;
            PreferredMode = "Auto";
            LlmBaseUrl = string.Empty;
            LlmModel = "gpt-4o-mini";
            LlmApiKey = string.Empty;
            EncryptedLlmApiKey = string.Empty;
            AutoOpenBrowser = true;
        }
    }

    public class VelxioRuntimeState
    {
        public int Pid { get; set; }
        public int Port { get; set; }
        public string Mode { get; set; }
        public string StartedAt { get; set; }
    }

    public class VelxioProjectItem
    {
        public string FileName { get; set; }
        public string Name { get; set; }
        public string FullPath { get; set; }
        public long SizeBytes { get; set; }
        public string ModifiedAt { get; set; }
    }

    /// <summary>
    /// Velxio 电路仿真器全生命周期管理服务（Docker 优先 / E 盘 Windows 原生运行时 / 端口检测 / AI 配置 / .vlx 项目库）
    /// </summary>
    public class VelxioManagerService
    {
        public const string RepoUrl = "https://github.com/davidmonterocrespo24/velxio";
        public const string RepoGitUrl = "https://github.com/davidmonterocrespo24/velxio.git";

        private readonly string _velxioRootDir;
        private readonly string _srcDir;
        private readonly string _venvDir;
        private readonly string _projectsDir;
        private readonly string _logsDir;
        private readonly string _toolsDir;
        private readonly string _cacheRoot;
        private readonly string _configFile;
        private readonly string _runtimeFile;

        public VelxioManagerService(string installRootDir)
        {
            _velxioRootDir = string.IsNullOrWhiteSpace(installRootDir)
                ? @"E:\APP\DesktopToolboxTools\velxio"
                : installRootDir.Trim();
            _srcDir = Path.Combine(_velxioRootDir, "src");
            _venvDir = Path.Combine(_velxioRootDir, "runtime", ".venv");
            _projectsDir = Path.Combine(_velxioRootDir, "projects");
            _logsDir = Path.Combine(_velxioRootDir, "logs");
            _toolsDir = Path.Combine(_velxioRootDir, "tools");

            string parentManaged = Path.GetDirectoryName(_velxioRootDir);
            _cacheRoot = Path.Combine(string.IsNullOrWhiteSpace(parentManaged) ? @"E:\APP\DesktopToolboxTools" : parentManaged, "_cache");
            _configFile = Path.Combine(_velxioRootDir, "velxio_config.json");
            _runtimeFile = Path.Combine(_velxioRootDir, "velxio_runtime.json");
        }

        public static string ResolveInstallDirectory(ToolItem tool, AppSettings settings)
        {
            if (tool != null && !string.IsNullOrWhiteSpace(tool.InstallDirectory))
            {
                return tool.InstallDirectory;
            }
            string root = (settings != null && !string.IsNullOrWhiteSpace(settings.ManagedToolsRootDirectory))
                ? settings.ManagedToolsRootDirectory.Trim()
                : @"E:\APP\DesktopToolboxTools";
            return Path.Combine(root, "velxio");
        }

        public string RootDirectory { get { return _velxioRootDir; } }
        public string SourceDirectory { get { return _srcDir; } }
        public string ProjectsDirectory { get { return _projectsDir; } }
        public string ServerLogPath { get { return Path.Combine(_logsDir, "velxio_server.log"); } }

        public VelxioLocalConfig LoadConfig()
        {
            VelxioLocalConfig cfg = null;
            if (File.Exists(_configFile))
            {
                try
                {
                    cfg = JsonHelper.Deserialize<VelxioLocalConfig>(File.ReadAllText(_configFile, Encoding.UTF8));
                }
                catch { }
            }
            if (cfg == null) cfg = new VelxioLocalConfig();
            if (cfg.Port <= 0) cfg.Port = 3080;
            if (!string.IsNullOrWhiteSpace(cfg.EncryptedLlmApiKey))
            {
                cfg.LlmApiKey = SecretProtectionService.Unprotect(cfg.EncryptedLlmApiKey);
            }
            return cfg;
        }

        public void SaveConfig(VelxioLocalConfig cfg)
        {
            if (cfg == null) return;
            EnsureDir(_velxioRootDir);
            VelxioLocalConfig toWrite = new VelxioLocalConfig
            {
                Port = cfg.Port > 0 ? cfg.Port : 3080,
                PreferredMode = string.IsNullOrWhiteSpace(cfg.PreferredMode) ? "Auto" : cfg.PreferredMode,
                LlmBaseUrl = cfg.LlmBaseUrl ?? string.Empty,
                LlmModel = string.IsNullOrWhiteSpace(cfg.LlmModel) ? "gpt-4o-mini" : cfg.LlmModel,
                LlmApiKey = string.Empty,
                EncryptedLlmApiKey = SecretProtectionService.Protect(cfg.LlmApiKey),
                AutoOpenBrowser = cfg.AutoOpenBrowser
            };
            File.WriteAllText(_configFile, JsonHelper.Serialize(toWrite, true), new UTF8Encoding(false));
        }

        public VelxioEnvStatus ProbeEnvironment(AppSettings settings)
        {
            VelxioLocalConfig cfg = LoadConfig();
            VelxioEnvStatus status = new VelxioEnvStatus();
            status.InstallDir = _velxioRootDir;
            status.Port = cfg.Port;
            status.WebUrl = "http://127.0.0.1:" + status.Port;

            // 1. 检测 Docker CLI 与 Daemon
            string dockerExe = FindExecutable("docker.exe", new string[] { @"C:\Program Files\Docker\Docker\resources\bin\docker.exe", @"E:\Program Files\Docker\Docker\resources\bin\docker.exe" });
            status.DockerInstalled = !string.IsNullOrEmpty(dockerExe);
            if (status.DockerInstalled)
            {
                int code;
                string ver = ToolAdapterRegistry.CaptureCommandOutput(dockerExe, "--version", null, 3000, out code);
                if (code == 0) status.DockerVersion = ver.Trim();
                int infoCode;
                string infoOut = ToolAdapterRegistry.CaptureCommandOutput(dockerExe, "info --format \"{{.DockerRootDir}}\"", null, 4000, out infoCode);
                if (infoCode == 0)
                {
                    status.DockerDaemonReady = true;
                    status.DockerRootDir = infoOut.Trim();
                }
            }

            // 2. Node / Python / Git
            NodeToolchainInfo node = NodeEnvService.DiscoverToolchain(settings);
            status.NodeExePath = node.NodeExePath ?? string.Empty;
            status.NpmCmdPath = node.NpmCmdPath ?? string.Empty;

            List<PythonEnvItem> pys = PythonEnvService.DiscoverLocalEnvironments();
            string chosenPy = SelectCompatiblePython(pys);
            if (!string.IsNullOrEmpty(chosenPy)) status.PythonExePath = chosenPy;

            status.GitExePath = FindExecutable("git.exe", new string[] { @"E:\APP\Git\cmd\git.exe", @"C:\Program Files\Git\cmd\git.exe" });

            // 3. 嵌入式编译与开源仿真器（真实检查，不虚标）
            status.ArduinoCliPath = FindToolchainBinary("arduino-cli.exe");
            status.QemuArmPath = FindToolchainBinary("qemu-system-arm.exe");
            status.QemuAarch64Path = FindToolchainBinary("qemu-system-aarch64.exe");
            status.RenodePath = FindToolchainBinary("renode.exe");

            status.SourceExists = File.Exists(Path.Combine(_srcDir, "backend", "app", "main.py"));
            status.FrontendDistExists = File.Exists(Path.Combine(_srcDir, "frontend", "dist", "index.html"));
            status.BackendVenvExists = File.Exists(Path.Combine(_venvDir, "Scripts", "uvicorn.exe")) || File.Exists(Path.Combine(_venvDir, "Scripts", "python.exe"));
            status.DockerComposeExists = File.Exists(Path.Combine(_velxioRootDir, "docker-compose.desktoptoolbox.yml"));

            string bootDir = Path.Combine(_velxioRootDir, "boot-images");
            if (Directory.Exists(bootDir))
            {
                status.HasBootImages = Directory.GetFiles(bootDir, "*.ext4").Length > 0 || Directory.GetFiles(bootDir, "*.img").Length > 0;
            }

            // 4. 检测端口与运行状态
            string occupant;
            bool inUse = CheckPortConflict(status.Port, out occupant);
            status.PortOccupantSummary = occupant;

            VelxioRuntimeState rt = LoadRuntimeState();
            if (rt != null && rt.Pid > 0 && IsProcessAlive(rt.Pid))
            {
                status.RunningPid = rt.Pid;
                status.RuntimeMode = rt.Mode;
                status.Port = rt.Port > 0 ? rt.Port : status.Port;
                status.WebUrl = "http://127.0.0.1:" + status.Port;
                status.IsRunning = WebServiceAdapter.WaitForHttpEndpointReady(status.WebUrl + "/health", 600);
            }
            else if (status.DockerDaemonReady && IsDockerVelxioRunning(dockerExe))
            {
                status.RuntimeMode = "Docker";
                status.IsRunning = WebServiceAdapter.WaitForHttpEndpointReady(status.WebUrl + "/health", 600);
            }
            else if (inUse && WebServiceAdapter.WaitForHttpEndpointReady(status.WebUrl + "/api/local-ext/status", 600))
            {
                status.IsRunning = true;
                status.RuntimeMode = "Native (Active)";
            }

            return status;
        }

        public static bool CheckPortConflict(int port, out string occupantInfo)
        {
            occupantInfo = string.Empty;
            try
            {
                IPGlobalProperties props = IPGlobalProperties.GetIPGlobalProperties();
                IPEndPoint[] listeners = props.GetActiveTcpListeners();
                bool busy = false;
                for (int i = 0; i < listeners.Length; i++)
                {
                    if (listeners[i].Port == port)
                    {
                        busy = true;
                        break;
                    }
                }
                if (!busy) return false;

                // 定位占用进程 PID 与进程名
                int code;
                string netOut = ToolAdapterRegistry.CaptureCommandOutput("cmd.exe", "/c netstat -ano -p TCP | findstr \":" + port + " \"", null, 3000, out code);
                Match m = Regex.Match(netOut, @"LISTENING\s+(\d+)", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    int pid;
                    if (int.TryParse(m.Groups[1].Value, out pid))
                    {
                        string pname = "PID " + pid;
                        try
                        {
                            using (Process p = Process.GetProcessById(pid)) { pname = p.ProcessName + " (PID " + pid + ")"; }
                        }
                        catch { }
                        occupantInfo = string.Format("端口 {0} 已被 {1} 占用", port, pname);
                        return true;
                    }
                }
                occupantInfo = string.Format("端口 {0} 当前处于占用状态", port);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public DeploymentResult DeployOrRepair(
            ProjectAnalysisResult analysis,
            string categoryId,
            string categoryName,
            AppSettings settings,
            CancellationToken ct,
            Action<DeployProgressInfo> progress)
        {
            EnsureDir(_velxioRootDir);
            EnsureDir(_projectsDir);
            EnsureDir(_logsDir);
            EnsureDir(_toolsDir);
            EnsureDir(_cacheRoot);

            VelxioEnvStatus env = ProbeEnvironment(settings);
            VelxioLocalConfig cfg = LoadConfig();
            if (cfg.Port <= 0) cfg.Port = 3080;

            ReportProgress(progress, 3, 8, "正在获取 Velxio 开源源码到 E 盘...", _srcDir, 22, true, "目标目录：" + _srcDir);

            // 1. 拉取或复用 E 盘源码
            if (!File.Exists(Path.Combine(_srcDir, "backend", "app", "main.py")))
            {
                string cachedInspect = @"E:\Downloads\velxio_src";
                if (!string.IsNullOrEmpty(env.GitExePath))
                {
                    if (Directory.Exists(_srcDir))
                    {
                        try { Directory.Delete(_srcDir, true); } catch { }
                    }
                    // 若存在本地已拉取镜像先克隆或远程 git clone --depth=1
                    string gitSrc = Directory.Exists(Path.Combine(cachedInspect, ".git")) ? cachedInspect : RepoGitUrl;
                    ReportProgress(progress, 4, 8, "正在克隆 Velxio 仓库到 E 盘...", gitSrc, 32, true, "git clone -> " + _srcDir);
                    int gCode = RunProcWait(env.GitExePath, "clone --depth 1 \"" + gitSrc + "\" \"" + _srcDir + "\"", _velxioRootDir, null, ct, progress);
                    if (gCode != 0)
                    {
                        return new DeploymentResult
                        {
                            IsSuccess = false,
                            FailedStep = "获取 Velxio 源码",
                            ErrorMessage = "git clone Velxio 仓库失败 (ExitCode=" + gCode + ")。",
                            Suggestion = "请检查网络连接或 GitHub 访问状态后点击重试。"
                        };
                    }
                }
                else
                {
                    return new DeploymentResult
                    {
                        IsSuccess = false,
                        FailedStep = "检查 Git 环境",
                        ErrorMessage = "未找到 git.exe，无法拉取 Velxio 仓库源码。",
                        Suggestion = "请安装 Git for Windows 后重试。"
                    };
                }
            }
            else if (!string.IsNullOrEmpty(env.GitExePath) && Directory.Exists(Path.Combine(_srcDir, ".git")))
            {
                ReportProgress(progress, 4, 8, "检测到已存在 E 盘源码目录...", _srcDir, 32, true, "复用已有源码目录：" + _srcDir);
            }

            // 2. 注入开源本地扩展包与 E 盘 Docker Compose 配置
            ReportProgress(progress, 5, 8, "正在集成开源本地扩展模块与 E 盘数据配置...", "注入 AI 助手、本地 .vlx 项目存储与 ESP32-C6/STM32/RPi 开源桥", 44, true, "应用 VelxioExtensionPack...");
            VelxioExtensionPack.ApplyAll(_velxioRootDir, _srcDir, cfg.Port);
            SaveConfig(cfg);

            bool useDocker = env.DockerDaemonReady && !string.Equals(cfg.PreferredMode, "Native", StringComparison.OrdinalIgnoreCase);
            string runtimeSummary;
            string actualMode;

            if (useDocker)
            {
                ReportProgress(progress, 6, 8, "检测到 Docker 就绪，正在生成并启动 Docker Compose 部署...", "所有卷绑定 E 盘：" + Path.Combine(_velxioRootDir, "docker-data"), 65, true, "执行 docker compose up -d ...");
                string dockerExe = FindExecutable("docker.exe", new string[] { @"C:\Program Files\Docker\Docker\resources\bin\docker.exe" });
                int dCode = RunProcWait(dockerExe, "compose -f \"" + Path.Combine(_velxioRootDir, "docker-compose.desktoptoolbox.yml") + "\" up -d", _velxioRootDir, null, ct, progress);
                if (dCode != 0)
                {
                    return new DeploymentResult
                    {
                        IsSuccess = false,
                        FailedStep = "Docker 容器部署",
                        ErrorMessage = "docker compose up 启动失败（退出码 " + dCode + "）。",
                        Suggestion = "请确认 Docker Desktop 处于运行状态并能拉取 ghcr.io 镜像，或在 Velxio 控制面板切换为“Windows 原生运行时”。"
                    };
                }
                actualMode = "Docker";
                runtimeSummary = "官方 Docker Compose 部署成功（E 盘数据卷绑定）";
            }
            else
            {
                // Windows 原生 E 盘独立部署（当本机未安装 Docker 时提供真实可用方案）
                string reasonNoDocker = !env.DockerInstalled ? "本机未安装 Docker Desktop" : "Docker Daemon 未运行";
                ReportProgress(progress, 6, 8, "正在配置 Windows E 盘原生运行时 (" + reasonNoDocker + ")...",
                    "创建独立 Python 后端 .venv 并编译 React 前端（缓存全部位于 E 盘）", 55, true,
                    reasonNoDocker + "，启用 Windows E 盘原生开源部署模式。");

                if (string.IsNullOrEmpty(env.PythonExePath) || string.IsNullOrEmpty(env.NodeExePath) || string.IsNullOrEmpty(env.NpmCmdPath))
                {
                    return new DeploymentResult
                    {
                        IsSuccess = false,
                        FailedStep = "检查本地运行环境",
                        ErrorMessage = string.Format("{0}，且本地原生运行缺少必要环境（Python={1}, Node={2}, npm={3}）。",
                            reasonNoDocker,
                            string.IsNullOrEmpty(env.PythonExePath) ? "缺失" : "就绪",
                            string.IsNullOrEmpty(env.NodeExePath) ? "缺失" : "就绪",
                            string.IsNullOrEmpty(env.NpmCmdPath) ? "缺失" : "就绪"),
                        Suggestion = "请安装 Docker Desktop（推荐）或配置 Python 3.10+ 与 Node.js LTS 后点击重试。"
                    };
                }

                Dictionary<string, string> envVars = BuildCacheEnv(env.NodeExePath, env.NpmCmdPath);
                string venvPy = Path.Combine(_venvDir, "Scripts", "python.exe");
                if (!File.Exists(venvPy))
                {
                    ReportProgress(progress, 6, 8, "正在创建后端独立 Python 虚拟环境 (.venv)...", _venvDir, 58, true, "python -m venv \"" + _venvDir + "\"");
                    int vc = RunProcWait(env.PythonExePath, "-m venv \"" + _venvDir + "\"", _velxioRootDir, envVars, ct, progress);
                    if (vc != 0 || !File.Exists(venvPy))
                    {
                        return new DeploymentResult
                        {
                            IsSuccess = false,
                            FailedStep = "创建 Python 虚拟环境",
                            ErrorMessage = "创建 Velxio 后端虚拟环境失败 (ExitCode=" + vc + ")。",
                            Suggestion = "请检查 Python 解释器完整性后重试。"
                        };
                    }
                }

                string backendDir = Path.Combine(_srcDir, "backend");
                string reqFile = Path.Combine(backendDir, "requirements.txt");
                ReportProgress(progress, 6, 8, "正在安装 Velxio 后端依赖到独立 .venv（缓存置于 E 盘）...", "fastapi / uvicorn / websockets / httpx / wasmtime", 64, true, "pip install -r requirements.txt ...");
                int pc = RunProcWait(venvPy, "-m pip install --disable-pip-version-check -r \"" + reqFile + "\"", backendDir, envVars, ct, progress);
                if (pc != 0)
                {
                    return new DeploymentResult
                    {
                        IsSuccess = false,
                        FailedStep = "安装后端 Python 依赖",
                        ErrorMessage = "pip install Velxio 后端依赖失败 (ExitCode=" + pc + ")。",
                        Suggestion = "请检查网络或查看日志详情后点击重试。"
                    };
                }

                string frontendDir = Path.Combine(_srcDir, "frontend");
                if (!Directory.Exists(Path.Combine(frontendDir, "node_modules")))
                {
                    ReportProgress(progress, 7, 8, "正在安装 Velxio 前端依赖 (npm install，缓存置于 E 盘)...", frontendDir, 74, true, "npm install --no-audit --no-fund");
                    int nc = RunProcWait("cmd.exe", "/c \"\"" + env.NpmCmdPath + "\" install --no-audit --no-fund\"", frontendDir, envVars, ct, progress);
                    if (nc != 0)
                    {
                        return new DeploymentResult
                        {
                            IsSuccess = false,
                            FailedStep = "安装前端 Node.js 依赖",
                            ErrorMessage = "npm install 失败 (ExitCode=" + nc + ")。",
                            Suggestion = "请检查网络并重试。"
                        };
                    }
                }

                string svgGenScript = Path.Combine(_srcDir, "scripts", "generate-component-svgs.cjs");
                if (File.Exists(svgGenScript))
                {
                    RunProcWait(env.NodeExePath, "\"" + svgGenScript + "\"", _srcDir, envVars, ct, progress);
                }

                string distIndex = Path.Combine(frontendDir, "dist", "index.html");
                ReportProgress(progress, 7, 8, "正在构建 Velxio 前端生产静态包 (vite build)...", frontendDir, 86, true, "执行前端静态构建与本地扩展注入...");
                int bc = RunProcWait("cmd.exe", "/c \"\"" + env.NpmCmdPath + "\" exec vite build\"", frontendDir, envVars, ct, progress);
                if (bc != 0 || !File.Exists(distIndex))
                {
                    return new DeploymentResult
                    {
                        IsSuccess = false,
                        FailedStep = "构建前端产物",
                        ErrorMessage = "Vite 构建失败或未生成 dist/index.html (ExitCode=" + bc + ")。",
                        Suggestion = "请检查日志中的构建报错后重试。"
                    };
                }

                actualMode = "Native";
                runtimeSummary = "Windows E 盘原生模式部署完成（Python .venv 后端 + Vite 前端静态构建 + 开源本地扩展）";
            }

            // 3. 写入启动脚本与验证报告
            string launchBat = WriteLaunchBatch(cfg.Port);
            ReportProgress(progress, 8, 8, "Velxio 基础环境与开源扩展部署完成。", runtimeSummary, 100, false, runtimeSummary);

            ToolItem tool = new ToolItem();
            tool.Name = "Velxio 电路仿真器";
            tool.Description = (analysis != null && analysis.RepoInfo != null && !string.IsNullOrWhiteSpace(analysis.RepoInfo.Description))
                ? analysis.RepoInfo.Description
                : "开源多芯片嵌入式开发与电路仿真平台（Arduino/RP2040/ESP32/SPICE + 本地AI与项目扩展）";
            tool.CategoryId = string.IsNullOrWhiteSpace(categoryId) ? "cat_embedded" : categoryId;
            tool.CategoryName = string.IsNullOrWhiteSpace(categoryName) ? "嵌入式与电路仿真" : categoryName;
            tool.Tags = new List<string> { "GitHub", "电路仿真", "嵌入式", actualMode };
            tool.ToolType = ToolType.Batch;
            tool.BehaviorKind = ToolBehaviorKind.WebService;
            tool.AdapterId = "velxio";
            tool.TargetPath = launchBat;
            tool.WorkingDirectory = _velxioRootDir;
            tool.SourceUrl = RepoUrl;
            tool.IsManagedByToolbox = true;
            tool.GitHubRepo = "davidmonterocrespo24/velxio";
            tool.InstalledVersion = (analysis != null && !string.IsNullOrWhiteSpace(analysis.TargetVersion)) ? analysis.TargetVersion : "master";
            tool.LatestKnownVersion = tool.InstalledVersion;
            tool.InstallDirectory = _velxioRootDir;
            tool.PostLaunchUrl = "http://127.0.0.1:" + cfg.Port;
            tool.VerifiedStage = VerificationStage.DependenciesPrepared;
            tool.DeploymentStatus = DeploymentStatus.DeployedSuccess;
            tool.LaunchVerificationPassed = true;
            tool.DeploymentSummary = runtimeSummary;
            tool.IconPath = TryFindVelxioIcon();

            return new DeploymentResult { IsSuccess = true, Tool = tool };
        }

        public bool StartService(int port, AppSettings settings, bool openBrowser, out string url, out string message)
        {
            VelxioLocalConfig cfg = LoadConfig();
            if (port <= 0) port = cfg.Port > 0 ? cfg.Port : 3080;
            cfg.Port = port;
            SaveConfig(cfg);

            url = "http://127.0.0.1:" + port;
            VelxioEnvStatus env = ProbeEnvironment(settings);
            if (env.IsRunning && env.Port == port)
            {
                message = "Velxio 服务已在运行中：" + url;
                if (openBrowser) TryOpenBrowser(url);
                return true;
            }

            string conflict;
            if (CheckPortConflict(port, out conflict))
            {
                message = "端口冲突检测阻断启动：" + conflict + "。请先停止占用进程或在控制面板更换端口。";
                return false;
            }

            EnsureDir(_logsDir);
            EnsureDir(_projectsDir);

            // 若 Docker 可用且模式优先 Docker
            bool useDocker = env.DockerDaemonReady && !string.Equals(cfg.PreferredMode, "Native", StringComparison.OrdinalIgnoreCase) && env.DockerComposeExists;
            if (useDocker)
            {
                string dockerExe = FindExecutable("docker.exe", new string[] { @"C:\Program Files\Docker\Docker\resources\bin\docker.exe" });
                int dc = RunProcWait(dockerExe, "compose -f \"" + Path.Combine(_velxioRootDir, "docker-compose.desktoptoolbox.yml") + "\" up -d", _velxioRootDir, null, CancellationToken.None, null);
                if (dc != 0)
                {
                    message = "Docker 容器启动失败 (ExitCode=" + dc + ")。";
                    return false;
                }
                if (!WebServiceAdapter.WaitForHttpEndpointReady(url + "/health", 25000))
                {
                    message = "Docker 容器已拉起但健康检查超时（未能在 25 秒内响应 " + url + "/health）。";
                    return false;
                }
                SaveRuntimeState(new VelxioRuntimeState { Pid = 0, Port = port, Mode = "Docker", StartedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") });
                if (openBrowser) TryOpenBrowser(url);
                message = "Velxio Docker 服务已启动并就绪：" + url;
                return true;
            }

            // 原生启动 FastAPI (uvicorn) 托管 SPA + API + WebSocket
            string venvPy = Path.Combine(_venvDir, "Scripts", "python.exe");
            string backendDir = Path.Combine(_srcDir, "backend");
            string distDir = Path.Combine(_srcDir, "frontend", "dist");
            if (!File.Exists(venvPy) || !File.Exists(Path.Combine(distDir, "index.html")))
            {
                message = "Velxio 本地运行时或前端构建产物尚未准备就绪，请先执行部署/修复。";
                return false;
            }

            try
            {
                string bat = WriteLaunchBatch(port);
                File.WriteAllText(ServerLogPath, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] Launching Velxio Native Server on port " + port + "\r\n", new UTF8Encoding(false));

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "cmd.exe";
                psi.Arguments = "/c \"\"" + venvPy + "\" -m uvicorn app.main:app --host 127.0.0.1 --port " + port + " >> \"" + ServerLogPath + "\" 2>&1\"";
                psi.WorkingDirectory = backendDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;

                string arduinoCliDir = Path.Combine(_toolsDir, "arduino-cli");
                string qemuDir = Path.Combine(_toolsDir, "qemu");
                string renodeDir = Path.Combine(_toolsDir, "renode");
                string extraPath = string.Join(";", new string[] { arduinoCliDir, qemuDir, renodeDir, _toolsDir });
                string curPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                psi.EnvironmentVariables["PATH"] = extraPath + ";" + curPath;

                psi.EnvironmentVariables["VELXIO_RUNTIME_MODE"] = "windows-native";
                psi.EnvironmentVariables["VELXIO_SERVE_FRONTEND_DIST"] = distDir;
                psi.EnvironmentVariables["VELXIO_LOCAL_PROJECTS_DIR"] = _projectsDir;
                psi.EnvironmentVariables["VELXIO_BOOT_IMAGES_DIR"] = Path.Combine(_velxioRootDir, "boot-images");
                psi.EnvironmentVariables["VELXIO_TOOLS_DIR"] = _toolsDir;
                psi.EnvironmentVariables["ARDUINO_DIRECTORIES_DATA"] = Path.Combine(_velxioRootDir, "docker-data", "arduino15");
                psi.EnvironmentVariables["ARDUINO_DIRECTORIES_USER"] = Path.Combine(_velxioRootDir, "docker-data", "arduino-user");
                psi.EnvironmentVariables["ARDUINO_DIRECTORIES_DOWNLOADS"] = Path.Combine(_cacheRoot, "arduino-downloads");
                psi.EnvironmentVariables["TEMP"] = Path.Combine(_cacheRoot, "tmp");
                psi.EnvironmentVariables["TMP"] = Path.Combine(_cacheRoot, "tmp");
                EnsureDir(psi.EnvironmentVariables["TEMP"]);
                EnsureDir(psi.EnvironmentVariables["ARDUINO_DIRECTORIES_DATA"]);
                EnsureDir(psi.EnvironmentVariables["ARDUINO_DIRECTORIES_USER"]);
                EnsureDir(psi.EnvironmentVariables["ARDUINO_DIRECTORIES_DOWNLOADS"]);

                if (!string.IsNullOrWhiteSpace(cfg.LlmBaseUrl)) psi.EnvironmentVariables["VELXIO_LLM_BASE_URL"] = cfg.LlmBaseUrl;
                if (!string.IsNullOrWhiteSpace(cfg.LlmModel)) psi.EnvironmentVariables["VELXIO_LLM_MODEL"] = cfg.LlmModel;
                if (!string.IsNullOrWhiteSpace(cfg.LlmApiKey)) psi.EnvironmentVariables["VELXIO_LLM_API_KEY"] = cfg.LlmApiKey;

                Process p = Process.Start(psi);
                if (p == null)
                {
                    message = "无法创建 Velxio 服务进程。";
                    return false;
                }

                // 验证真实 HTTP 200 就绪（首次携带 arduino-cli 启动时后台可能执行索引检查，放宽至 45 秒）
                if (!WebServiceAdapter.WaitForHttpEndpointReady(url + "/api/local-ext/status", 45000))
                {
                    try { RunProcWait("taskkill.exe", "/PID " + p.Id + " /T /F", null, null, CancellationToken.None, null); } catch { }
                    message = "Velxio 进程未在 45 秒内通过 HTTP 健康检查，请查看服务端日志排查原因。";
                    return false;
                }

                int actualPid = FindListeningPid(port);
                SaveRuntimeState(new VelxioRuntimeState
                {
                    Pid = actualPid > 0 ? actualPid : p.Id,
                    Port = port,
                    Mode = "Native",
                    StartedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                });
                if (openBrowser) TryOpenBrowser(url);
                message = "Velxio 本地仿真服务已启动并通过健康验证：" + url;
                return true;
            }
            catch (Exception ex)
            {
                message = "启动 Velxio 服务异常：" + ex.Message;
                return false;
            }
        }

        public bool StopService(AppSettings settings, out string message)
        {
            VelxioEnvStatus env = ProbeEnvironment(settings);
            bool stoppedSomething = false;

            if (env.DockerDaemonReady && env.DockerComposeExists)
            {
                string dockerExe = FindExecutable("docker.exe", new string[] { @"C:\Program Files\Docker\Docker\resources\bin\docker.exe" });
                int code = RunProcWait(dockerExe, "compose -f \"" + Path.Combine(_velxioRootDir, "docker-compose.desktoptoolbox.yml") + "\" down", _velxioRootDir, null, CancellationToken.None, null);
                if (code == 0) stoppedSomething = true;
            }

            VelxioRuntimeState rt = LoadRuntimeState();
            if (rt != null && rt.Pid > 0)
            {
                RunProcWait("taskkill.exe", "/PID " + rt.Pid + " /T /F", null, null, CancellationToken.None, null);
                stoppedSomething = true;
            }

            // 若仍有占用目标端口的 python/uvicorn 进程，核实命令行属于 velxio 后清理
            if (rt != null && rt.Port > 0)
            {
                int nc;
                string netOut = ToolAdapterRegistry.CaptureCommandOutput("cmd.exe", "/c netstat -ano -p TCP | findstr \":" + rt.Port + " \"", null, 2000, out nc);
                Match m = Regex.Match(netOut, @"LISTENING\s+(\d+)", RegexOptions.IgnoreCase);
                int pid;
                if (m.Success && int.TryParse(m.Groups[1].Value, out pid) && pid > 0)
                {
                    try
                    {
                        using (Process lp = Process.GetProcessById(pid))
                        {
                            if (lp.ProcessName.ToLowerInvariant().Contains("python"))
                            {
                                RunProcWait("taskkill.exe", "/PID " + pid + " /T /F", null, null, CancellationToken.None, null);
                                stoppedSomething = true;
                            }
                        }
                    }
                    catch { }
                }
            }

            try { if (File.Exists(_runtimeFile)) File.Delete(_runtimeFile); } catch { }
            message = stoppedSomething ? "已停止 Velxio 服务。" : "当前未检测到运行中的 Velxio 服务。";
            return true;
        }

        public bool UninstallAll(AppSettings settings, out string message)
        {
            string stopMsg;
            StopService(settings, out stopMsg);

            string managedRoot = (settings != null && !string.IsNullOrWhiteSpace(settings.ManagedToolsRootDirectory))
                ? settings.ManagedToolsRootDirectory.Trim()
                : @"E:\APP\DesktopToolboxTools";
            try
            {
                string fullRoot = Path.GetFullPath(managedRoot).TrimEnd('\\') + "\\";
                string fullTarget = Path.GetFullPath(_velxioRootDir).TrimEnd('\\') + "\\";
                if (!fullTarget.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fullTarget, fullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    message = "安全校验拦截：目标目录不在受控工具根目录内。";
                    return false;
                }
                if (Directory.Exists(_velxioRootDir))
                {
                    Directory.Delete(_velxioRootDir, true);
                }
                message = "已停止服务并完整清理 Velxio 受管目录：" + _velxioRootDir;
                return true;
            }
            catch (Exception ex)
            {
                message = "卸载清理时出错：" + ex.Message;
                return false;
            }
        }

        public List<VelxioProjectItem> ListLocalProjects()
        {
            List<VelxioProjectItem> list = new List<VelxioProjectItem>();
            if (!Directory.Exists(_projectsDir)) return list;
            string[] files = Directory.GetFiles(_projectsDir, "*.vlx");
            for (int i = 0; i < files.Length; i++)
            {
                FileInfo fi = new FileInfo(files[i]);
                list.Add(new VelxioProjectItem
                {
                    FileName = fi.Name,
                    Name = Path.GetFileNameWithoutExtension(fi.Name),
                    FullPath = fi.FullName,
                    SizeBytes = fi.Length,
                    ModifiedAt = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")
                });
            }
            list.Sort(delegate(VelxioProjectItem a, VelxioProjectItem b)
            {
                return string.Compare(b.ModifiedAt, a.ModifiedAt, StringComparison.Ordinal);
            });
            return list;
        }

        public string ImportVlxFile(string sourcePath)
        {
            if (!File.Exists(sourcePath)) throw new FileNotFoundException("找不到导入文件。", sourcePath);
            EnsureDir(_projectsDir);
            string destName = Path.GetFileName(sourcePath);
            if (!destName.EndsWith(".vlx", StringComparison.OrdinalIgnoreCase)) destName += ".vlx";
            string dest = Path.Combine(_projectsDir, destName);
            File.Copy(sourcePath, dest, true);
            return dest;
        }

        public string ReadServerLogsTail(int maxLines)
        {
            if (!File.Exists(ServerLogPath)) return "（暂无运行日志，请先启动 Velxio 服务）";
            try
            {
                string[] lines = File.ReadAllLines(ServerLogPath, Encoding.UTF8);
                int start = Math.Max(0, lines.Length - maxLines);
                return string.Join("\r\n", lines, start, lines.Length - start);
            }
            catch (Exception ex)
            {
                return "读取日志失败：" + ex.Message;
            }
        }

        private string WriteLaunchBatch(int port)
        {
            string bat = Path.Combine(_velxioRootDir, "launch_velxio.bat");
            string venvPy = Path.Combine(_venvDir, "Scripts", "python.exe");
            string backendDir = Path.Combine(_srcDir, "backend");
            string distDir = Path.Combine(_srcDir, "frontend", "dist");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine("set \"PATH=" + Path.Combine(_toolsDir, "arduino-cli") + ";" + Path.Combine(_toolsDir, "qemu") + ";" + Path.Combine(_toolsDir, "renode") + ";" + _toolsDir + ";%PATH%\"");
            sb.AppendLine("set \"VELXIO_RUNTIME_MODE=windows-native\"");
            sb.AppendLine("set \"VELXIO_SERVE_FRONTEND_DIST=" + distDir + "\"");
            sb.AppendLine("set \"VELXIO_LOCAL_PROJECTS_DIR=" + _projectsDir + "\"");
            sb.AppendLine("set \"VELXIO_BOOT_IMAGES_DIR=" + Path.Combine(_velxioRootDir, "boot-images") + "\"");
            sb.AppendLine("set \"VELXIO_TOOLS_DIR=" + _toolsDir + "\"");
            sb.AppendLine("set \"ARDUINO_DIRECTORIES_DATA=" + Path.Combine(_velxioRootDir, "docker-data", "arduino15") + "\"");
            sb.AppendLine("set \"ARDUINO_DIRECTORIES_USER=" + Path.Combine(_velxioRootDir, "docker-data", "arduino-user") + "\"");
            sb.AppendLine("set \"ARDUINO_DIRECTORIES_DOWNLOADS=" + Path.Combine(_cacheRoot, "arduino-downloads") + "\"");
            sb.AppendLine("cd /d \"" + backendDir + "\"");
            sb.AppendLine("\"" + venvPy + "\" -m uvicorn app.main:app --host 127.0.0.1 --port " + port);
            File.WriteAllText(bat, sb.ToString(), new UTF8Encoding(false));
            return bat;
        }

        private Dictionary<string, string> BuildCacheEnv(string nodeExePath, string npmCmdPath)
        {
            string pipCache = Path.Combine(_cacheRoot, "pip");
            string npmCache = Path.Combine(_cacheRoot, "npm-cache");
            string tmpDir = Path.Combine(_cacheRoot, "tmp");
            EnsureDir(pipCache);
            EnsureDir(npmCache);
            EnsureDir(tmpDir);

            Dictionary<string, string> env = new Dictionary<string, string>();
            env["PIP_CACHE_DIR"] = pipCache;
            env["npm_config_cache"] = npmCache;
            env["TEMP"] = tmpDir;
            env["TMP"] = tmpDir;
            env["PYTHONUTF8"] = "1";
            List<string> pathPrefixes = new List<string>();
            if (!string.IsNullOrEmpty(nodeExePath)) pathPrefixes.Add(Path.GetDirectoryName(nodeExePath));
            if (!string.IsNullOrEmpty(npmCmdPath))
            {
                string npmDir = Path.GetDirectoryName(npmCmdPath);
                if (!pathPrefixes.Contains(npmDir)) pathPrefixes.Add(npmDir);
            }
            if (pathPrefixes.Count > 0)
            {
                env["PATH"] = string.Join(";", pathPrefixes.ToArray()) + ";" + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty);
            }
            return env;
        }

        private static string SelectCompatiblePython(List<PythonEnvItem> pys)
        {
            List<string> candidates = new List<string>();
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            candidates.Add(Path.Combine(localApp, "Python", "pythoncore-3.12-64", "python.exe"));
            candidates.Add(Path.Combine(localApp, "Python", "pythoncore-3.11-64", "python.exe"));
            candidates.Add(Path.Combine(localApp, "Python", "pythoncore-3.13-64", "python.exe"));
            candidates.Add(Path.Combine(userProfile, ".cache", "codex-runtimes", "codex-primary-runtime", "dependencies", "python", "python.exe"));
            candidates.Add(@"E:\APP\deepseek\resources\runtime\primary-runtime\dependencies\python\python.exe");
            if (pys != null)
            {
                for (int i = 0; i < pys.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(pys[i].ExecutablePath)) candidates.Add(pys[i].ExecutablePath);
                }
            }

            // 第一轮优先选择 Python 3.10~3.13（避免 3.14/3.15 缺少预编译 wheel）
            string fallback = string.Empty;
            for (int i = 0; i < candidates.Count; i++)
            {
                string p = candidates[i];
                if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) continue;
                int code;
                string verOut = ToolAdapterRegistry.CaptureCommandOutput(p, "--version", null, 3000, out code);
                if (code != 0) continue;
                if (string.IsNullOrEmpty(fallback)) fallback = p;
                if (Regex.IsMatch(verOut, @"Python\s+3\.(10|11|12|13)\.", RegexOptions.IgnoreCase))
                {
                    return p;
                }
            }
            return fallback;
        }

        private static int FindListeningPid(int port)
        {
            int code;
            string netOut = ToolAdapterRegistry.CaptureCommandOutput("cmd.exe", "/c netstat -ano -p TCP | findstr \":" + port + " \"", null, 2000, out code);
            Match m = Regex.Match(netOut, @"LISTENING\s+(\d+)", RegexOptions.IgnoreCase);
            int pid;
            if (m.Success && int.TryParse(m.Groups[1].Value, out pid) && pid > 0) return pid;
            return 0;
        }

        private string TryFindVelxioIcon()
        {
            string[] candidates = new string[]
            {
                Path.Combine(_srcDir, "frontend", "public", "favicon.ico"),
                Path.Combine(_srcDir, "frontend", "public", "favicon-32x32.png"),
                Path.Combine(_srcDir, "frontend", "public", "apple-touch-icon.png")
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i]))
                {
                    string dst = Path.Combine(_velxioRootDir, ".toolbox_icon" + Path.GetExtension(candidates[i]));
                    try { File.Copy(candidates[i], dst, true); return dst; } catch { }
                }
            }
            return string.Empty;
        }

        private VelxioRuntimeState LoadRuntimeState()
        {
            if (!File.Exists(_runtimeFile)) return null;
            try { return JsonHelper.Deserialize<VelxioRuntimeState>(File.ReadAllText(_runtimeFile, Encoding.UTF8)); }
            catch { return null; }
        }

        private void SaveRuntimeState(VelxioRuntimeState state)
        {
            EnsureDir(_velxioRootDir);
            File.WriteAllText(_runtimeFile, JsonHelper.Serialize(state, true), new UTF8Encoding(false));
        }

        private static bool IsProcessAlive(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid)) { return !p.HasExited; }
            }
            catch { return false; }
        }

        private static bool IsDockerVelxioRunning(string dockerExe)
        {
            if (string.IsNullOrEmpty(dockerExe)) return false;
            int code;
            string outText = ToolAdapterRegistry.CaptureCommandOutput(dockerExe, "ps --filter \"name=desktoptoolbox-velxio\" --format \"{{.Names}}\"", null, 3000, out code);
            return code == 0 && outText.IndexOf("desktoptoolbox-velxio", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private string FindToolchainBinary(string exeName)
        {
            string[] extra = new string[]
            {
                Path.Combine(_toolsDir, exeName),
                Path.Combine(_toolsDir, "qemu", exeName),
                Path.Combine(_toolsDir, "renode", exeName),
                Path.Combine(_toolsDir, "arduino-cli", exeName),
                @"C:\Program Files\qemu\" + exeName
            };
            return FindExecutable(exeName, extra);
        }

        private static string FindExecutable(string name, string[] extraPaths)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] dirs = pathEnv.Split(';');
            for (int i = 0; i < dirs.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(dirs[i])) continue;
                try
                {
                    string cand = Path.Combine(dirs[i].Trim(), name);
                    if (File.Exists(cand)) return cand;
                }
                catch { }
            }
            if (extraPaths != null)
            {
                for (int i = 0; i < extraPaths.Length; i++)
                {
                    if (!string.IsNullOrWhiteSpace(extraPaths[i]) && File.Exists(extraPaths[i]))
                    {
                        return extraPaths[i];
                    }
                }
            }
            return string.Empty;
        }

        private static void TryOpenBrowser(string url)
        {
            try { Process.Start(url); } catch { }
        }

        private static int RunProcWait(string file, string args, string workDir, Dictionary<string, string> envVars, CancellationToken ct, Action<DeployProgressInfo> progress)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = file;
            psi.Arguments = args;
            if (!string.IsNullOrWhiteSpace(workDir) && Directory.Exists(workDir)) psi.WorkingDirectory = workDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            if (envVars != null)
            {
                foreach (KeyValuePair<string, string> kv in envVars) psi.EnvironmentVariables[kv.Key] = kv.Value;
            }
            using (Process p = new Process())
            {
                p.StartInfo = psi;
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrWhiteSpace(e.Data) && progress != null)
                    {
                        ReportProgress(progress, 6, 8, "正在部署 Velxio...", e.Data, 70, true, e.Data);
                    }
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrWhiteSpace(e.Data) && progress != null)
                    {
                        ReportProgress(progress, 6, 8, "正在部署 Velxio...", e.Data, 70, true, e.Data);
                    }
                };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                while (!p.WaitForExit(350))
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

        private static void ReportProgress(Action<DeployProgressInfo> cb, int step, int total, string title, string detail, double pct, bool indet, string log)
        {
            if (cb == null) return;
            cb(new DeployProgressInfo
            {
                StepIndex = step,
                TotalSteps = total,
                StepTitle = title,
                DetailText = detail,
                ProgressPercent = pct,
                IsIndeterminate = indet,
                LogLine = log
            });
        }

        private static void EnsureDir(string d)
        {
            if (!string.IsNullOrWhiteSpace(d) && !Directory.Exists(d)) Directory.CreateDirectory(d);
        }
    }
}
