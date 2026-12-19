using System.Web.Script.Serialization;

namespace DesktopToolbox.Models
{
    /// <summary>
    /// 工具启动日志与错误诊断记录
    /// </summary>
    public class LaunchLogEntry
    {
        public LaunchLogEntry()
        {
            Id = string.Empty;
            Timestamp = string.Empty;
            ToolId = string.Empty;
            ToolName = string.Empty;
            ToolTypeText = string.Empty;
            LaunchModeSummary = string.Empty;
            MaskedCommand = string.Empty;
            WorkingDirectory = string.Empty;
            DiagnosticMessage = string.Empty;
            LogFileHint = string.Empty;
            TaskId = string.Empty;
            ToolVersion = string.Empty;
            GitHubRepo = string.Empty;
            ExecutedSteps = string.Empty;
            EnvironmentSummary = string.Empty;
            StandardOutput = string.Empty;
            StandardError = string.Empty;
            ExceptionType = string.Empty;
            ExceptionChain = string.Empty;
            FailureStage = string.Empty;
            ResolutionAdvice = string.Empty;
        }

        public string Id { get; set; }
        public string Timestamp { get; set; }
        public string ToolId { get; set; }
        public string ToolName { get; set; }
        public string ToolTypeText { get; set; }
        public string LaunchModeSummary { get; set; }
        public string MaskedCommand { get; set; }
        public string WorkingDirectory { get; set; }
        public LaunchResultStatus Status { get; set; }
        public int? ProcessId { get; set; }
        public int? ExitCode { get; set; }
        public string DiagnosticMessage { get; set; }
        public string LogFileHint { get; set; }

        // V3.0 增强诊断字段
        public string TaskId { get; set; }
        public string ToolVersion { get; set; }
        public string GitHubRepo { get; set; }
        public string ExecutedSteps { get; set; }
        public string EnvironmentSummary { get; set; }
        public string StandardOutput { get; set; }
        public string StandardError { get; set; }
        public long ElapsedMs { get; set; }
        public string ExceptionType { get; set; }
        public string ExceptionChain { get; set; }
        public string FailureStage { get; set; }
        public string ResolutionAdvice { get; set; }

        [ScriptIgnore]
        public string StatusDisplay
        {
            get
            {
                switch (Status)
                {
                    case LaunchResultStatus.ProcessStarted:
                        return "已启动进程";
                    case LaunchResultStatus.ExitedQuicklyWithError:
                        return "进程快速异常退出";
                    case LaunchResultStatus.LaunchFailed:
                        return "启动失败";
                    case LaunchResultStatus.Cancelled:
                        return "已取消";
                    default:
                        return "未知";
                }
            }
        }
    }
}
