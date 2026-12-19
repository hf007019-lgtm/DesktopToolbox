using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Media;

namespace DesktopToolbox.Models
{
    /// <summary>
    /// 工具条目核心模型（兼容 V1.0 并扩展 V2.0 GitHub 自动部署与版本管理字段）
    /// </summary>
    public class ToolItem : INotifyPropertyChanged
    {
        private string _id;
        private string _name;
        private string _description;
        private string _categoryId;
        private List<string> _tags;
        private ToolType _toolType;
        private string _targetPath;
        private string _customCommand;
        private string _arguments;
        private string _workingDirectory;
        private string _pythonEnvId;
        private Dictionary<string, string> _environmentVariables;
        private string _iconPath;
        private string _sourceUrl;
        private bool _isFavorite;
        private int _launchCount;
        private string _createdAt;
        private string _lastUsedAt;
        private int _sortOrder;
        private Dictionary<string, string> _metadata;

        // V2.0 自动部署与版本管理字段
        private bool _isManagedByToolbox;
        private string _gitHubRepo;
        private string _installedVersion;
        private string _latestKnownVersion;
        private string _installDirectory;
        private DeploymentStatus _deploymentStatus;
        private ProjectKind _projectKind;
        private string _deploymentSummary;
        private string _installedAssetName;
        private string _installedAssetSha256;
        private string _downloadedFromUrl;
        private string _postLaunchUrl;
        private bool _launchVerificationPassed;

        // V3.0 运行形态、适配器与能力信息字段
        private ToolBehaviorKind _behaviorKind;
        private VerificationStage _verifiedStage;
        private string _adapterId;
        private string _cliCapabilitiesSummary;
        private string _sourceTrustNote;

        // UI 展示用运行时属性（不写入 JSON）
        private ImageSource _displayIcon;
        private string _categoryName;
        private bool _isPathBroken;

        public ToolItem()
        {
            _id = Guid.NewGuid().ToString("N");
            _name = string.Empty;
            _description = string.Empty;
            _categoryId = "cat_other";
            _tags = new List<string>();
            _toolType = ToolType.Executable;
            _targetPath = string.Empty;
            _customCommand = string.Empty;
            _arguments = string.Empty;
            _workingDirectory = string.Empty;
            _pythonEnvId = string.Empty;
            _environmentVariables = new Dictionary<string, string>();
            _iconPath = string.Empty;
            _sourceUrl = string.Empty;
            _createdAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            _lastUsedAt = string.Empty;
            _metadata = new Dictionary<string, string>();
            _categoryName = "其他工具";

            _isManagedByToolbox = false;
            _gitHubRepo = string.Empty;
            _installedVersion = string.Empty;
            _latestKnownVersion = string.Empty;
            _installDirectory = string.Empty;
            _deploymentStatus = DeploymentStatus.ManualAdded;
            _projectKind = ProjectKind.UnknownProject;
            _deploymentSummary = string.Empty;
            _installedAssetName = string.Empty;
            _installedAssetSha256 = string.Empty;
            _downloadedFromUrl = string.Empty;
            _postLaunchUrl = string.Empty;
            _launchVerificationPassed = false;
            _behaviorKind = ToolBehaviorKind.Unknown;
            _verifiedStage = VerificationStage.None;
            _adapterId = string.Empty;
            _cliCapabilitiesSummary = string.Empty;
            _sourceTrustNote = string.Empty;
        }

        public string Id
        {
            get { return _id; }
            set { _id = value; OnPropertyChanged("Id"); }
        }

        public string Name
        {
            get { return _name; }
            set { _name = value; OnPropertyChanged("Name"); OnPropertyChanged("InitialLetter"); }
        }

        public string Description
        {
            get { return _description; }
            set
            {
                _description = value;
                OnPropertyChanged("Description");
                OnPropertyChanged("ShortDescription");
            }
        }

        public string CategoryId
        {
            get { return _categoryId; }
            set { _categoryId = value; OnPropertyChanged("CategoryId"); }
        }

        public List<string> Tags
        {
            get { return _tags; }
            set
            {
                _tags = value ?? new List<string>();
                OnPropertyChanged("Tags");
                OnPropertyChanged("TagsDisplay");
                OnPropertyChanged("HasTags");
            }
        }

        public ToolType ToolType
        {
            get { return _toolType; }
            set
            {
                _toolType = value;
                OnPropertyChanged("ToolType");
                OnPropertyChanged("TypeBadgeText");
                OnPropertyChanged("TypeBadgeColor");
            }
        }

        public string TargetPath
        {
            get { return _targetPath; }
            set
            {
                _targetPath = value;
                OnPropertyChanged("TargetPath");
                RefreshPathStatus();
            }
        }

        public string CustomCommand
        {
            get { return _customCommand; }
            set { _customCommand = value; OnPropertyChanged("CustomCommand"); }
        }

        public string Arguments
        {
            get { return _arguments; }
            set { _arguments = value; OnPropertyChanged("Arguments"); }
        }

        public string WorkingDirectory
        {
            get { return _workingDirectory; }
            set { _workingDirectory = value; OnPropertyChanged("WorkingDirectory"); }
        }

        public string PythonEnvId
        {
            get { return _pythonEnvId; }
            set { _pythonEnvId = value; OnPropertyChanged("PythonEnvId"); }
        }

        public Dictionary<string, string> EnvironmentVariables
        {
            get { return _environmentVariables; }
            set { _environmentVariables = value ?? new Dictionary<string, string>(); OnPropertyChanged("EnvironmentVariables"); }
        }

        public string IconPath
        {
            get { return _iconPath; }
            set { _iconPath = value; OnPropertyChanged("IconPath"); }
        }

        public string SourceUrl
        {
            get { return _sourceUrl; }
            set { _sourceUrl = value; OnPropertyChanged("SourceUrl"); OnPropertyChanged("IsGitHubTool"); }
        }

        public bool IsFavorite
        {
            get { return _isFavorite; }
            set { _isFavorite = value; OnPropertyChanged("IsFavorite"); }
        }

        public int LaunchCount
        {
            get { return _launchCount; }
            set { _launchCount = value; OnPropertyChanged("LaunchCount"); }
        }

        public string CreatedAt
        {
            get { return _createdAt; }
            set { _createdAt = value; OnPropertyChanged("CreatedAt"); }
        }

        public string LastUsedAt
        {
            get { return _lastUsedAt; }
            set { _lastUsedAt = value; OnPropertyChanged("LastUsedAt"); OnPropertyChanged("LastUsedDisplay"); }
        }

        public int SortOrder
        {
            get { return _sortOrder; }
            set { _sortOrder = value; OnPropertyChanged("SortOrder"); }
        }

        public Dictionary<string, string> Metadata
        {
            get { return _metadata; }
            set { _metadata = value ?? new Dictionary<string, string>(); OnPropertyChanged("Metadata"); }
        }

        // ====== V2.0 持久化字段 ======

        public bool IsManagedByToolbox
        {
            get { return _isManagedByToolbox; }
            set { _isManagedByToolbox = value; OnPropertyChanged("IsManagedByToolbox"); }
        }

        public string GitHubRepo
        {
            get { return _gitHubRepo; }
            set { _gitHubRepo = value; OnPropertyChanged("GitHubRepo"); OnPropertyChanged("IsGitHubTool"); }
        }

        public string InstalledVersion
        {
            get { return _installedVersion; }
            set
            {
                _installedVersion = value;
                OnPropertyChanged("InstalledVersion");
                OnPropertyChanged("VersionDisplay");
                OnPropertyChanged("HasInstalledVersion");
            }
        }

        public string LatestKnownVersion
        {
            get { return _latestKnownVersion; }
            set { _latestKnownVersion = value; OnPropertyChanged("LatestKnownVersion"); }
        }

        public string InstallDirectory
        {
            get { return _installDirectory; }
            set { _installDirectory = value; OnPropertyChanged("InstallDirectory"); }
        }

        public DeploymentStatus DeploymentStatus
        {
            get { return _deploymentStatus; }
            set
            {
                _deploymentStatus = value;
                OnPropertyChanged("DeploymentStatus");
                OnPropertyChanged("DeploymentStatusText");
                OnPropertyChanged("DeploymentStatusColor");
                OnPropertyChanged("ShowDeploymentBadge");
            }
        }

        public ProjectKind ProjectKind
        {
            get { return _projectKind; }
            set { _projectKind = value; OnPropertyChanged("ProjectKind"); }
        }

        public string DeploymentSummary
        {
            get { return _deploymentSummary; }
            set { _deploymentSummary = value; OnPropertyChanged("DeploymentSummary"); }
        }

        public string InstalledAssetName
        {
            get { return _installedAssetName; }
            set { _installedAssetName = value; OnPropertyChanged("InstalledAssetName"); }
        }

        public string InstalledAssetSha256
        {
            get { return _installedAssetSha256; }
            set { _installedAssetSha256 = value; OnPropertyChanged("InstalledAssetSha256"); }
        }

        public string DownloadedFromUrl
        {
            get { return _downloadedFromUrl; }
            set { _downloadedFromUrl = value; OnPropertyChanged("DownloadedFromUrl"); }
        }

        public string PostLaunchUrl
        {
            get { return _postLaunchUrl; }
            set { _postLaunchUrl = value; OnPropertyChanged("PostLaunchUrl"); }
        }

        public bool LaunchVerificationPassed
        {
            get { return _launchVerificationPassed; }
            set { _launchVerificationPassed = value; OnPropertyChanged("LaunchVerificationPassed"); }
        }

        // ====== V3.0 运行形态与适配器字段 ======

        public ToolBehaviorKind BehaviorKind
        {
            get { return _behaviorKind; }
            set
            {
                _behaviorKind = value;
                OnPropertyChanged("BehaviorKind");
                OnPropertyChanged("BehaviorBadgeText");
                OnPropertyChanged("BehaviorBadgeColor");
            }
        }

        public VerificationStage VerifiedStage
        {
            get { return _verifiedStage; }
            set { _verifiedStage = value; OnPropertyChanged("VerifiedStage"); OnPropertyChanged("VerifiedStageText"); }
        }

        public string AdapterId
        {
            get { return _adapterId; }
            set { _adapterId = value; OnPropertyChanged("AdapterId"); OnPropertyChanged("HasDedicatedUi"); }
        }

        public string CliCapabilitiesSummary
        {
            get { return _cliCapabilitiesSummary; }
            set { _cliCapabilitiesSummary = value; OnPropertyChanged("CliCapabilitiesSummary"); }
        }

        public string SourceTrustNote
        {
            get { return _sourceTrustNote; }
            set { _sourceTrustNote = value; OnPropertyChanged("SourceTrustNote"); }
        }

        // ====== UI 计算属性 ======

        [ScriptIgnore]
        public ImageSource DisplayIcon
        {
            get { return _displayIcon; }
            set
            {
                _displayIcon = value;
                OnPropertyChanged("DisplayIcon");
                OnPropertyChanged("HasDisplayIcon");
            }
        }

        [ScriptIgnore]
        public bool HasDisplayIcon
        {
            get { return _displayIcon != null; }
        }

        [ScriptIgnore]
        public string CategoryName
        {
            get { return _categoryName; }
            set { _categoryName = value; OnPropertyChanged("CategoryName"); }
        }

        [ScriptIgnore]
        public bool IsPathBroken
        {
            get { return _isPathBroken; }
            set
            {
                _isPathBroken = value;
                OnPropertyChanged("IsPathBroken");
                OnPropertyChanged("PathStatusText");
                OnPropertyChanged("DeploymentStatusText");
                OnPropertyChanged("DeploymentStatusColor");
            }
        }

        [ScriptIgnore]
        public string PathStatusText
        {
            get
            {
                if (_isPathBroken) return "路径失效";
                if (_deploymentStatus == DeploymentStatus.NeedsRepair) return "需要修复";
                if (_deploymentStatus == DeploymentStatus.DeploymentFailed) return "部署失败";
                if (_deploymentStatus == DeploymentStatus.UpdateAvailable) return "有可用更新";
                if (_deploymentStatus == DeploymentStatus.DeployedSuccess) return "可使用";
                return "正常";
            }
        }

        [ScriptIgnore]
        public bool IsGitHubTool
        {
            get
            {
                return !string.IsNullOrWhiteSpace(_gitHubRepo) ||
                       (!string.IsNullOrWhiteSpace(_sourceUrl) && _sourceUrl.IndexOf("github.com", StringComparison.OrdinalIgnoreCase) >= 0);
            }
        }

        [ScriptIgnore]
        public bool HasInstalledVersion
        {
            get { return !string.IsNullOrWhiteSpace(_installedVersion); }
        }

        [ScriptIgnore]
        public string VersionDisplay
        {
            get { return string.IsNullOrWhiteSpace(_installedVersion) ? string.Empty : _installedVersion; }
        }

        [ScriptIgnore]
        public bool ShowDeploymentBadge
        {
            get { return _isManagedByToolbox || _deploymentStatus != DeploymentStatus.ManualAdded; }
        }

        [ScriptIgnore]
        public string DeploymentStatusText
        {
            get
            {
                if (_isPathBroken) return "需修复";
                switch (_deploymentStatus)
                {
                    case DeploymentStatus.PendingInstall: return "等待安装";
                    case DeploymentStatus.Downloading: return "正在下载";
                    case DeploymentStatus.Deploying: return "正在部署";
                    case DeploymentStatus.WaitingAuthorization: return "等待授权";
                    case DeploymentStatus.NeedsExtraConfig: return "需额外配置";
                    case DeploymentStatus.DeployedSuccess: return "可使用";
                    case DeploymentStatus.DeploymentFailed: return "部署失败";
                    case DeploymentStatus.NeedsRepair: return "需要修复";
                    case DeploymentStatus.UpdateAvailable: return "有更新";
                    default: return "本地";
                }
            }
        }

        [ScriptIgnore]
        public string DeploymentStatusColor
        {
            get
            {
                if (_isPathBroken) return "#EF4444";
                switch (_deploymentStatus)
                {
                    case DeploymentStatus.DeployedSuccess: return "#10B981";
                    case DeploymentStatus.UpdateAvailable: return "#F59E0B";
                    case DeploymentStatus.NeedsRepair:
                    case DeploymentStatus.DeploymentFailed: return "#EF4444";
                    case DeploymentStatus.NeedsExtraConfig:
                    case DeploymentStatus.WaitingAuthorization: return "#F59E0B";
                    case DeploymentStatus.Downloading:
                    case DeploymentStatus.Deploying: return "#3B82F6";
                    default: return "#64748B";
                }
            }
        }

        [ScriptIgnore]
        public string ShortDescription
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_description))
                {
                    return "暂无工具简介";
                }
                return _description.Trim();
            }
        }

        [ScriptIgnore]
        public string TagsDisplay
        {
            get
            {
                if (_tags == null || _tags.Count == 0)
                {
                    return string.Empty;
                }
                return string.Join(" · ", _tags.ToArray());
            }
        }

        [ScriptIgnore]
        public bool HasTags
        {
            get { return _tags != null && _tags.Count > 0; }
        }

        [ScriptIgnore]
        public string InitialLetter
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_name))
                {
                    return "工";
                }
                return _name.Trim().Substring(0, 1).ToUpperInvariant();
            }
        }

        [ScriptIgnore]
        public string LastUsedDisplay
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_lastUsedAt))
                {
                    return "未使用";
                }
                return _lastUsedAt;
            }
        }

        [ScriptIgnore]
        public bool HasDedicatedUi
        {
            get
            {
                return string.Equals(_adapterId, "ffmpeg", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(_adapterId, "velxio", StringComparison.OrdinalIgnoreCase);
            }
        }

        [ScriptIgnore]
        public bool IsVideoDownloader
        {
            get
            {
                string repo = _gitHubRepo ?? string.Empty;
                string target = _targetPath ?? string.Empty;
                string name = _name ?? string.Empty;
                return repo.IndexOf("yt-dlp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       target.IndexOf("yt-dlp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       name.IndexOf("yt-dlp", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        [ScriptIgnore]
        public string BehaviorBadgeText
        {
            get
            {
                if (IsVideoDownloader) return "视频下载器";
                switch (_behaviorKind)
                {
                    case ToolBehaviorKind.GuiDesktop: return "桌面程序";
                    case ToolBehaviorKind.CliCommandLine: return HasDedicatedUi ? "图形转换台" : "命令行工具";
                    case ToolBehaviorKind.WebService: return string.Equals(_adapterId, "velxio", StringComparison.OrdinalIgnoreCase) ? "电路仿真台" : "网页服务";
                    case ToolBehaviorKind.BackgroundService: return "后台服务";
                    case ToolBehaviorKind.DeveloperLibrary: return "开发组件";
                    case ToolBehaviorKind.ScriptTool: return "脚本工具";
                    default:
                        if (_toolType == ToolType.Web) return "网页入口";
                        if (_toolType == ToolType.Folder) return "目录入口";
                        if (_toolType == ToolType.Batch || _toolType == ToolType.PowerShell) return "脚本工具";
                        return "桌面程序";
                }
            }
        }

        [ScriptIgnore]
        public string BehaviorBadgeColor
        {
            get
            {
                switch (_behaviorKind)
                {
                    case ToolBehaviorKind.CliCommandLine: return HasDedicatedUi ? "#F59E0B" : "#06B6D4";
                    case ToolBehaviorKind.WebService: return "#8B5CF6";
                    case ToolBehaviorKind.DeveloperLibrary: return "#64748B";
                    case ToolBehaviorKind.ScriptTool: return "#10B981";
                    default: return "#3B82F6";
                }
            }
        }

        [ScriptIgnore]
        public string VerifiedStageText
        {
            get
            {
                switch (_verifiedStage)
                {
                    case VerificationStage.Downloaded: return "仅完成下载";
                    case VerificationStage.HashVerified: return "文件校验通过";
                    case VerificationStage.DependenciesPrepared: return "依赖环境已就绪";
                    case VerificationStage.InstallerCompleted: return "安装器已退出";
                    case VerificationStage.EntryLocated: return "已定位启动入口";
                    case VerificationStage.LaunchVerified: return "已通过启动测试";
                    case VerificationStage.FunctionalVerified: return "功能验证通过";
                    default: return "未分级记录";
                }
            }
        }

        [ScriptIgnore]
        public string TypeBadgeText
        {
            get
            {
                switch (_toolType)
                {
                    case ToolType.Executable: return "可执行程序";
                    case ToolType.Batch: return "批处理脚本";
                    case ToolType.PowerShell: return "系统脚本";
                    case ToolType.Python: return "脚本程序";
                    case ToolType.Web: return "网页链接";
                    case ToolType.Folder: return "文件夹";
                    case ToolType.CustomCommand: return "自定义命令";
                    default: return "工具";
                }
            }
        }

        [ScriptIgnore]
        public string TypeBadgeColor
        {
            get
            {
                switch (_toolType)
                {
                    case ToolType.Executable: return "#3B82F6";
                    case ToolType.Batch: return "#8B5CF6";
                    case ToolType.PowerShell: return "#06B6D4";
                    case ToolType.Python: return "#10B981";
                    case ToolType.Web: return "#F59E0B";
                    case ToolType.Folder: return "#EC4899";
                    case ToolType.CustomCommand: return "#6366F1";
                    default: return "#64748B";
                }
            }
        }

        /// <summary>
        /// 校验本地文件、目录及受管 Python/Node 环境路径是否仍然有效
        /// </summary>
        public void RefreshPathStatus()
        {
            if (_toolType == ToolType.Web)
            {
                IsPathBroken = false;
                return;
            }

            if (_toolType == ToolType.CustomCommand)
            {
                bool dirBroken = !string.IsNullOrWhiteSpace(_workingDirectory) && !Directory.Exists(_workingDirectory);
                bool targetBroken = !string.IsNullOrWhiteSpace(_targetPath) && !File.Exists(_targetPath) && !Directory.Exists(_targetPath);
                IsPathBroken = dirBroken || targetBroken;
                return;
            }

            if (string.IsNullOrWhiteSpace(_targetPath))
            {
                IsPathBroken = true;
                return;
            }

            try
            {
                if (_toolType == ToolType.Folder)
                {
                    IsPathBroken = !Directory.Exists(_targetPath);
                }
                else if (_toolType == ToolType.Python)
                {
                    bool scriptMissing = !File.Exists(_targetPath);
                    bool venvMissing = !string.IsNullOrWhiteSpace(_pythonEnvId) &&
                                       (_pythonEnvId.IndexOf(":\\") > 0 || _pythonEnvId.StartsWith("\\\\")) &&
                                       !File.Exists(_pythonEnvId);
                    IsPathBroken = scriptMissing || venvMissing;
                }
                else
                {
                    IsPathBroken = !File.Exists(_targetPath);
                }
            }
            catch
            {
                IsPathBroken = true;
            }
        }

        public ToolItem Clone()
        {
            ToolItem copy = new ToolItem();
            copy.Id = _id;
            copy.Name = _name;
            copy.Description = _description;
            copy.CategoryId = _categoryId;
            copy.Tags = new List<string>(_tags);
            copy.ToolType = _toolType;
            copy.TargetPath = _targetPath;
            copy.CustomCommand = _customCommand;
            copy.Arguments = _arguments;
            copy.WorkingDirectory = _workingDirectory;
            copy.PythonEnvId = _pythonEnvId;
            copy.EnvironmentVariables = new Dictionary<string, string>(_environmentVariables);
            copy.IconPath = _iconPath;
            copy.SourceUrl = _sourceUrl;
            copy.IsFavorite = _isFavorite;
            copy.LaunchCount = _launchCount;
            copy.CreatedAt = _createdAt;
            copy.LastUsedAt = _lastUsedAt;
            copy.SortOrder = _sortOrder;
            copy.Metadata = new Dictionary<string, string>(_metadata);

            copy.IsManagedByToolbox = _isManagedByToolbox;
            copy.GitHubRepo = _gitHubRepo;
            copy.InstalledVersion = _installedVersion;
            copy.LatestKnownVersion = _latestKnownVersion;
            copy.InstallDirectory = _installDirectory;
            copy.DeploymentStatus = _deploymentStatus;
            copy.ProjectKind = _projectKind;
            copy.DeploymentSummary = _deploymentSummary;
            copy.InstalledAssetName = _installedAssetName;
            copy.InstalledAssetSha256 = _installedAssetSha256;
            copy.DownloadedFromUrl = _downloadedFromUrl;
            copy.PostLaunchUrl = _postLaunchUrl;
            copy.LaunchVerificationPassed = _launchVerificationPassed;

            copy.BehaviorKind = _behaviorKind;
            copy.VerifiedStage = _verifiedStage;
            copy.AdapterId = _adapterId;
            copy.CliCapabilitiesSummary = _cliCapabilitiesSummary;
            copy.SourceTrustNote = _sourceTrustNote;

            copy.CategoryName = _categoryName;
            copy.DisplayIcon = _displayIcon;
            copy.IsPathBroken = _isPathBroken;
            return copy;
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public void NotifyAllChanged()
        {
            OnPropertyChanged(string.Empty);
        }

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }
    }
}
