using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    /// <summary>
    /// 解析后的启动命令计划（用于执行前展示、安全确认与日志记录）
    /// </summary>
    public class LaunchCommandPlan
    {
        public string FileName { get; set; }
        public string Arguments { get; set; }
        public string WorkingDirectory { get; set; }
        public bool UseShellExecute { get; set; }
        public string LaunchModeSummary { get; set; }
        public string DisplayCommand { get; set; }
        public string MaskedCommand { get; set; }
        public bool IsScriptOrCommand { get; set; }
        public string SecurityNotice { get; set; }
        public Dictionary<string, string> EnvironmentVariables { get; set; }
    }

    public class LaunchOutcome
    {
        public LaunchLogEntry LogEntry { get; set; }
        public bool IsSuccess { get; set; }
        public string UserMessage { get; set; }
    }

    /// <summary>
    /// 工具启动执行引擎（独立进程、不提升权限、不绕过执行策略、区分启动成功与运行状态）
    /// </summary>
    public class ToolLauncherService
    {
        public LaunchCommandPlan BuildPlan(ToolItem tool, AppSettings settings, out string validationError)
        {
            validationError = string.Empty;
            if (tool == null)
            {
                validationError = "工具对象为空。";
                return null;
            }

            LaunchCommandPlan plan = new LaunchCommandPlan();
            plan.EnvironmentVariables = tool.EnvironmentVariables ?? new Dictionary<string, string>();

            string workDir = tool.WorkingDirectory;
            if (string.IsNullOrWhiteSpace(workDir) &&
                tool.ToolType != ToolType.Web &&
                tool.ToolType != ToolType.CustomCommand &&
                !string.IsNullOrWhiteSpace(tool.TargetPath))
            {
                if (tool.ToolType == ToolType.Folder)
                {
                    workDir = tool.TargetPath;
                }
                else
                {
                    try
                    {
                        workDir = Path.GetDirectoryName(tool.TargetPath);
                    }
                    catch
                    {
                        workDir = string.Empty;
                    }
                }
            }
            plan.WorkingDirectory = workDir ?? string.Empty;

            // 如果用户填写了自定义启动命令，优先使用自定义命令
            if (tool.ToolType == ToolType.CustomCommand || !string.IsNullOrWhiteSpace(tool.CustomCommand))
            {
                string rawCmd = !string.IsNullOrWhiteSpace(tool.CustomCommand)
                    ? tool.CustomCommand.Trim()
                    : tool.TargetPath;
                if (string.IsNullOrWhiteSpace(rawCmd))
                {
                    validationError = "自定义启动命令为空。";
                    return null;
                }
                string fullCmd = string.IsNullOrWhiteSpace(tool.Arguments)
                    ? rawCmd
                    : rawCmd + " " + tool.Arguments.Trim();

                plan.FileName = "cmd.exe";
                plan.Arguments = "/c " + fullCmd;
                plan.UseShellExecute = false;
                plan.LaunchModeSummary = "自定义命令 (cmd.exe /c)";
                plan.DisplayCommand = "cmd.exe /c " + fullCmd;
                plan.MaskedCommand = SensitiveMasker.MaskCommand(plan.DisplayCommand);
                plan.IsScriptOrCommand = true;
                plan.SecurityNotice = "即将通过 Windows 命令提示符执行自定义命令，请确认命令来源可信。";
                return plan;
            }

            string target = (tool.TargetPath ?? string.Empty).Trim();
            string args = (tool.Arguments ?? string.Empty).Trim();

            switch (tool.ToolType)
            {
                case ToolType.Executable:
                    if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
                    {
                        validationError = "找不到目标程序文件：" + target;
                        return null;
                    }
                    plan.FileName = target;
                    plan.Arguments = args;
                    // 若未配置自定义环境变量，使用 ShellExecute 兼容 .lnk 及常规 GUI 程序；若配置了环境变量则须 UseShellExecute=false
                    plan.UseShellExecute = plan.EnvironmentVariables.Count == 0;
                    plan.LaunchModeSummary = "直接启动 EXE/程序";
                    plan.DisplayCommand = string.IsNullOrEmpty(args) ? QuoteIfNeeded(target) : QuoteIfNeeded(target) + " " + args;
                    plan.MaskedCommand = SensitiveMasker.MaskCommand(plan.DisplayCommand);
                    plan.IsScriptOrCommand = false;
                    break;

                case ToolType.Batch:
                    if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
                    {
                        validationError = "找不到批处理脚本文件：" + target;
                        return null;
                    }
                    plan.FileName = "cmd.exe";
                    string cmdInner = QuoteIfNeeded(target) + (string.IsNullOrEmpty(args) ? "" : " " + args);
                    plan.Arguments = "/c \"" + cmdInner + "\"";
                    plan.UseShellExecute = false;
                    plan.LaunchModeSummary = "Windows 命令解释器 (cmd.exe)";
                    plan.DisplayCommand = "cmd.exe " + plan.Arguments;
                    plan.MaskedCommand = SensitiveMasker.MaskCommand(plan.DisplayCommand);
                    plan.IsScriptOrCommand = true;
                    plan.SecurityNotice = "即将执行本地 BAT/CMD 批处理脚本。批处理具有与当前用户相同的系统权限，请确认脚本可信。";
                    break;

                case ToolType.PowerShell:
                    if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
                    {
                        validationError = "找不到 PowerShell 脚本文件：" + target;
                        return null;
                    }
                    plan.FileName = "powershell.exe";
                    // 安全要求：不自动绕过系统执行策略 (-ExecutionPolicy Bypass)
                    plan.Arguments = "-NoProfile -File " + QuoteIfNeeded(target) + (string.IsNullOrEmpty(args) ? "" : " " + args);
                    plan.UseShellExecute = false;
                    plan.LaunchModeSummary = "PowerShell (遵循系统执行策略)";
                    plan.DisplayCommand = "powershell.exe " + plan.Arguments;
                    plan.MaskedCommand = SensitiveMasker.MaskCommand(plan.DisplayCommand);
                    plan.IsScriptOrCommand = true;
                    plan.SecurityNotice = "即将运行 PowerShell 脚本。工具箱遵循当前系统执行策略（不会自动绕过 ExecutionPolicy），如遇策略拦截请自行检查系统策略与脚本安全性。";
                    break;

                case ToolType.Python:
                    if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
                    {
                        validationError = "找不到 Python 脚本文件：" + target;
                        return null;
                    }
                    string pythonExe = ResolvePythonExecutable(tool, settings);
                    if (string.IsNullOrWhiteSpace(pythonExe))
                    {
                        validationError = "未找到可用的 Python 解释器。请先在“设置 -> Python 环境”中添加或自动扫描 Python 路径。";
                        return null;
                    }
                    if (!File.Exists(pythonExe))
                    {
                        validationError = "指定的 Python 解释器不存在：" + pythonExe;
                        return null;
                    }
                    plan.FileName = pythonExe;
                    plan.Arguments = QuoteIfNeeded(target) + (string.IsNullOrEmpty(args) ? "" : " " + args);
                    plan.UseShellExecute = false;
                    plan.LaunchModeSummary = "Python 解释器 (" + Path.GetFileName(Path.GetDirectoryName(pythonExe)) + ")";
                    plan.DisplayCommand = QuoteIfNeeded(pythonExe) + " " + plan.Arguments;
                    plan.MaskedCommand = SensitiveMasker.MaskCommand(plan.DisplayCommand);
                    plan.IsScriptOrCommand = true;
                    plan.SecurityNotice = "即将使用选定的 Python 环境运行本地脚本，请确认脚本及依赖环境来源可信。";
                    break;

                case ToolType.Web:
                    if (string.IsNullOrWhiteSpace(target))
                    {
                        validationError = "网页工具地址不能为空。";
                        return null;
                    }
                    string url = target;
                    if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                        !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        validationError = "网页工具仅支持 http:// 或 https:// 开头的网址，出于安全考虑不直接执行其他协议。";
                        return null;
                    }
                    plan.FileName = url;
                    plan.Arguments = string.Empty;
                    plan.WorkingDirectory = string.Empty;
                    plan.UseShellExecute = true;
                    plan.LaunchModeSummary = "系统默认浏览器打开网页";
                    plan.DisplayCommand = url;
                    plan.MaskedCommand = SensitiveMasker.MaskCommand(url);
                    plan.IsScriptOrCommand = false;
                    break;

                case ToolType.Folder:
                    if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(target))
                    {
                        validationError = "找不到目标文件夹：" + target;
                        return null;
                    }
                    plan.FileName = "explorer.exe";
                    plan.Arguments = QuoteIfNeeded(target);
                    plan.UseShellExecute = true;
                    plan.LaunchModeSummary = "Windows 文件资源管理器";
                    plan.DisplayCommand = "explorer.exe " + QuoteIfNeeded(target);
                    plan.MaskedCommand = plan.DisplayCommand;
                    plan.IsScriptOrCommand = false;
                    break;

                default:
                    validationError = "未知的工具启动类型。";
                    return null;
            }

            return plan;
        }

        public LaunchOutcome Launch(ToolItem tool, LaunchCommandPlan plan, Action<LaunchLogEntry> quickExitCallback)
        {
            Stopwatch sw = Stopwatch.StartNew();
            string dataDir = DataStoreService.ResolveDefaultDataDirectory();
            LaunchLogEntry log = new LaunchLogEntry();
            log.Id = Guid.NewGuid().ToString("N");
            log.TaskId = "launch_" + log.Id.Substring(0, 8);
            log.Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            log.ToolId = tool.Id;
            log.ToolName = tool.Name;
            log.ToolVersion = tool.InstalledVersion ?? string.Empty;
            log.GitHubRepo = tool.GitHubRepo ?? string.Empty;
            log.ToolTypeText = tool.TypeBadgeText;
            log.LaunchModeSummary = plan.LaunchModeSummary;
            log.MaskedCommand = plan.MaskedCommand;
            log.WorkingDirectory = plan.WorkingDirectory;
            log.ExecutedSteps = "1. 构建启动计划 -> 2. 校验入口存在性 -> 3. 创建系统进程";
            log.EnvironmentSummary = tool.ToolType == ToolType.Python
                ? ("Python: " + (tool.PythonEnvId ?? "默认环境"))
                : ("形态: " + tool.BehaviorBadgeText);
            log.LogFileHint = Path.Combine(dataDir, "logs.json");

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = plan.FileName;
                psi.Arguments = plan.Arguments ?? string.Empty;
                psi.UseShellExecute = plan.UseShellExecute;

                if (!string.IsNullOrWhiteSpace(plan.WorkingDirectory) && Directory.Exists(plan.WorkingDirectory))
                {
                    psi.WorkingDirectory = plan.WorkingDirectory;
                }

                // 注入环境变量（仅当 UseShellExecute = false 时生效）
                if (!psi.UseShellExecute && plan.EnvironmentVariables != null && plan.EnvironmentVariables.Count > 0)
                {
                    foreach (KeyValuePair<string, string> kv in plan.EnvironmentVariables)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key))
                        {
                            psi.EnvironmentVariables[kv.Key.Trim()] = kv.Value ?? string.Empty;
                        }
                    }
                }

                // 对于非 ShellExecute 的命令行/脚本，允许在自身控制台窗口可见执行，但不主动重定向死锁；
                // 对 PowerShell/BAT/Python，如果出错可在短时间内捕获退出码提示。
                Process proc = Process.Start(psi);
                if (proc == null)
                {
                    // 某些 ShellExecute（如复用已打开浏览器进程）可能返回 null，不代表失败
                    if (tool.ToolType == ToolType.Web || tool.ToolType == ToolType.Folder)
                    {
                        log.Status = LaunchResultStatus.ProcessStarted;
                        log.DiagnosticMessage = "已向系统外壳发送打开请求（已复用现有浏览器/资源管理器进程）。";
                        return new LaunchOutcome
                        {
                            LogEntry = log,
                            IsSuccess = true,
                            UserMessage = "已成功请求打开「" + tool.Name + "」。"
                        };
                    }

                    log.Status = LaunchResultStatus.LaunchFailed;
                    log.DiagnosticMessage = "系统未能创建进程句柄（Process.Start 返回 null）。";
                    return new LaunchOutcome
                    {
                        LogEntry = log,
                        IsSuccess = false,
                        UserMessage = "启动失败：系统未创建进程。"
                    };
                }

                try
                {
                    log.ProcessId = proc.Id;
                }
                catch
                {
                }

                log.Status = LaunchResultStatus.ProcessStarted;
                log.DiagnosticMessage = string.Format(
                    "已成功创建独立进程{0}。注意：进程创建成功仅代表启动指令已提交给系统，工具自身是否运行正常请以目标程序窗口及输出为准。",
                    log.ProcessId.HasValue ? " (PID: " + log.ProcessId.Value + ")" : string.Empty);

                // 后台短时监控：若脚本/CLI 在 1.5 秒内快速非零退出，及时补充诊断信息
                if (tool.ToolType != ToolType.Web && tool.ToolType != ToolType.Folder)
                {
                    // 若为带本地 Web UI 的后台服务工具，先探测端口就绪后再打开对应本地网页
                    if (!string.IsNullOrWhiteSpace(tool.PostLaunchUrl) &&
                        (tool.PostLaunchUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         tool.PostLaunchUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                    {
                        string webUrl = tool.PostLaunchUrl;
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            try
                            {
                                bool ready = WebServiceAdapter.WaitForHttpEndpointReady(webUrl, 10000);
                                if (!proc.HasExited && ready)
                                {
                                    Process.Start(webUrl);
                                }
                            }
                            catch
                            {
                            }
                        });
                    }

                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try
                        {
                            if (proc.WaitForExit(1500))
                            {
                                int code = proc.ExitCode;
                                if (code != 0)
                                {
                                    LaunchLogEntry errEntry = new LaunchLogEntry();
                                    errEntry.Id = Guid.NewGuid().ToString("N");
                                    errEntry.TaskId = log.TaskId;
                                    errEntry.Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                                    errEntry.ToolId = tool.Id;
                                    errEntry.ToolName = tool.Name;
                                    errEntry.ToolVersion = tool.InstalledVersion ?? string.Empty;
                                    errEntry.GitHubRepo = tool.GitHubRepo ?? string.Empty;
                                    errEntry.ToolTypeText = tool.TypeBadgeText;
                                    errEntry.LaunchModeSummary = plan.LaunchModeSummary;
                                    errEntry.MaskedCommand = plan.MaskedCommand;
                                    errEntry.WorkingDirectory = plan.WorkingDirectory;
                                    errEntry.ProcessId = log.ProcessId;
                                    errEntry.ExitCode = code;
                                    errEntry.ElapsedMs = sw.ElapsedMilliseconds;
                                    errEntry.Status = LaunchResultStatus.ExitedQuicklyWithError;
                                    errEntry.FailureStage = "进程启动后 1.5s 内退出";
                                    errEntry.LogFileHint = log.LogFileHint;

                                    bool isCliNoArgs = tool.BehaviorKind == ToolBehaviorKind.CliCommandLine &&
                                                       string.IsNullOrWhiteSpace(tool.Arguments);
                                    if (isCliNoArgs)
                                    {
                                        errEntry.DiagnosticMessage = string.Format(
                                            "「{0}」为 CLI 命令行程序，因未传入运行参数而正常打印帮助后退出（ExitCode={1}），这并不代表软件损坏。",
                                            tool.Name, code);
                                        errEntry.ResolutionAdvice = "请直接点击工具卡片打开专用操作界面或命令行控制台，在界面中指定输入文件/参数后运行。";
                                    }
                                    else if (tool.ToolType == ToolType.Python)
                                    {
                                        errEntry.DiagnosticMessage = string.Format(
                                            "Python 工具进程在 1.5 秒内异常退出（ExitCode={0}）。", code);
                                        errEntry.ResolutionAdvice = "请检查独立 .venv 虚拟环境依赖、入口脚本参数或通过“修复工具”校验环境。";
                                    }
                                    else
                                    {
                                        errEntry.DiagnosticMessage = string.Format(
                                            "进程在启动后 1.5 秒内即退出，退出码 ExitCode = {0}。", code);
                                        errEntry.ResolutionAdvice = "常见原因：命令行参数错误、缺少运行时库或脚本语法限制；可使用终端控制台查看标准错误输出。";
                                    }

                                    if (quickExitCallback != null)
                                    {
                                        quickExitCallback(errEntry);
                                    }
                                }
                            }
                        }
                        catch
                        {
                        }
                        finally
                        {
                            try { proc.Dispose(); } catch { }
                        }
                    });
                }

                sw.Stop();
                log.ElapsedMs = sw.ElapsedMilliseconds;

                return new LaunchOutcome
                {
                    LogEntry = log,
                    IsSuccess = true,
                    UserMessage = string.Format("已启动「{0}」{1}",
                        tool.Name,
                        log.ProcessId.HasValue ? " (PID: " + log.ProcessId.Value + ")" : "")
                };
            }
            catch (Win32Exception w32)
            {
                log.Status = LaunchResultStatus.LaunchFailed;
                log.ExitCode = w32.NativeErrorCode;
                log.DiagnosticMessage = string.Format("系统启动异常 (Win32 错误码 {0})：{1}", w32.NativeErrorCode, w32.Message);
                return new LaunchOutcome
                {
                    LogEntry = log,
                    IsSuccess = false,
                    UserMessage = "启动失败：" + w32.Message
                };
            }
            catch (Exception ex)
            {
                log.Status = LaunchResultStatus.LaunchFailed;
                log.DiagnosticMessage = "启动异常：" + ex.Message;
                return new LaunchOutcome
                {
                    LogEntry = log,
                    IsSuccess = false,
                    UserMessage = "启动失败：" + ex.Message
                };
            }
        }

        private string ResolvePythonExecutable(ToolItem tool, AppSettings settings)
        {
            if (settings != null && settings.PythonEnvironments != null)
            {
                if (!string.IsNullOrWhiteSpace(tool.PythonEnvId))
                {
                    for (int i = 0; i < settings.PythonEnvironments.Count; i++)
                    {
                        if (string.Equals(settings.PythonEnvironments[i].Id, tool.PythonEnvId, StringComparison.OrdinalIgnoreCase))
                        {
                            return settings.PythonEnvironments[i].ExecutablePath;
                        }
                    }
                    // 若 PythonEnvId 直接是路径
                    if (File.Exists(tool.PythonEnvId))
                    {
                        return tool.PythonEnvId;
                    }
                }

                // 查找默认 Python 环境
                for (int i = 0; i < settings.PythonEnvironments.Count; i++)
                {
                    if (settings.PythonEnvironments[i].IsDefault && File.Exists(settings.PythonEnvironments[i].ExecutablePath))
                    {
                        return settings.PythonEnvironments[i].ExecutablePath;
                    }
                }

                if (settings.PythonEnvironments.Count > 0)
                {
                    return settings.PythonEnvironments[0].ExecutablePath;
                }
            }

            // 兜底自动探测一次
            List<PythonEnvItem> discovered = PythonEnvService.DiscoverLocalEnvironments();
            if (discovered.Count > 0)
            {
                return discovered[0].ExecutablePath;
            }
            return string.Empty;
        }

        private static string QuoteIfNeeded(string path)
        {
            if (string.IsNullOrEmpty(path)) return "\"\"";
            if (path.Contains(" ") && !(path.StartsWith("\"") && path.EndsWith("\"")))
            {
                return "\"" + path + "\"";
            }
            return path;
        }
    }
}
