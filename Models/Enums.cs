namespace DesktopToolbox.Models
{
    /// <summary>
    /// 工具启动类型
    /// </summary>
    public enum ToolType
    {
        Executable = 0,
        Batch = 1,
        PowerShell = 2,
        Python = 3,
        Web = 4,
        Folder = 5,
        CustomCommand = 6
    }

    /// <summary>
    /// 主界面展示视图模式
    /// </summary>
    public enum ViewMode
    {
        Card = 0,
        List = 1
    }

    /// <summary>
    /// 卡片尺寸
    /// </summary>
    public enum CardSizeMode
    {
        Small = 0,
        Medium = 1,
        Large = 2
    }

    /// <summary>
    /// 工具排序方式
    /// </summary>
    public enum SortMode
    {
        Default = 0,
        NameAsc = 1,
        LastUsedDesc = 2,
        LaunchCountDesc = 3,
        CreatedAtDesc = 4
    }

    /// <summary>
    /// 工具启动状态诊断结果（明确区分“成功启动进程”与“工具自身运行正常”）
    /// </summary>
    public enum LaunchResultStatus
    {
        ProcessStarted = 0,
        ExitedQuicklyWithError = 1,
        LaunchFailed = 2,
        Cancelled = 3
    }

    /// <summary>
    /// 点击窗口关闭按钮时的行为
    /// </summary>
    public enum CloseActionMode
    {
        MinimizeToTray = 0,
        ExitApplication = 1
    }

    /// <summary>
    /// V2.0 自动部署状态（第十一节）
    /// </summary>
    public enum DeploymentStatus
    {
        ManualAdded = 0,
        PendingInstall = 1,
        Downloading = 2,
        Deploying = 3,
        WaitingAuthorization = 4,
        NeedsExtraConfig = 5,
        DeployedSuccess = 6,
        DeploymentFailed = 7,
        NeedsRepair = 8,
        UpdateAvailable = 9
    }

    /// <summary>
    /// V2.0 智能识别的开源项目技术类型
    /// </summary>
    public enum ProjectKind
    {
        UnknownProject = 0,
        WindowsBinaryRelease = 1,
        PythonProject = 2,
        NodeJsProject = 3,
        DotNetProject = 4,
        JavaProject = 5,
        GoProject = 6,
        RustProject = 7,
        DockerProject = 8,
        ScriptProject = 9,
        AgentSkillsProject = 10
    }

    /// <summary>
    /// V3.0 工具通用运行形态标识（明确区分 GUI / CLI / Web 服务 / 开发组件 / 脚本）
    /// </summary>
    public enum ToolBehaviorKind
    {
        Unknown = 0,
        GuiDesktop = 1,
        CliCommandLine = 2,
        WebService = 3,
        BackgroundService = 4,
        DeveloperLibrary = 5,
        ScriptTool = 6
    }

    /// <summary>
    /// V3.0 分层验证阶段（严格区分下载、校验、安装、定位与可用性验证）
    /// </summary>
    public enum VerificationStage
    {
        None = 0,
        Downloaded = 1,
        HashVerified = 2,
        DependenciesPrepared = 3,
        InstallerCompleted = 4,
        EntryLocated = 5,
        LaunchVerified = 6,
        FunctionalVerified = 7
    }
}
