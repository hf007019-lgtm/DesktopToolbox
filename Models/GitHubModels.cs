using System.Collections.Generic;
using DesktopToolbox.Models;

namespace DesktopToolbox.Models
{
    public class GitHubAssetInfo
    {
        public string Name { get; set; }
        public string BrowserDownloadUrl { get; set; }
        public long Size { get; set; }
        public string ContentType { get; set; }
        public string DigestSha256 { get; set; }
    }

    public class ReleaseAssetPackageItem
    {
        public GitHubAssetInfo Asset { get; set; }
        public string ExpectedSha256 { get; set; }
        public bool IsPrimary { get; set; }
        public string RoleDescription { get; set; }
    }

    public class GitHubReleaseInfo
    {
        public GitHubReleaseInfo()
        {
            Assets = new List<GitHubAssetInfo>();
        }

        public string TagName { get; set; }
        public string Name { get; set; }
        public bool IsPrerelease { get; set; }
        public string PublishedAt { get; set; }
        public string Body { get; set; }
        public string ZipballUrl { get; set; }
        public List<GitHubAssetInfo> Assets { get; set; }
    }

    public class GitHubContentItem
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string Type { get; set; }
        public string DownloadUrl { get; set; }
        public long Size { get; set; }
    }

    public class GitHubRepoInfo
    {
        public GitHubRepoInfo()
        {
            Topics = new List<string>();
            RootContents = new List<GitHubContentItem>();
            Releases = new List<GitHubReleaseInfo>();
        }

        public string Owner { get; set; }
        public string Repo { get; set; }
        public string FullName { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string HtmlUrl { get; set; }
        public string DefaultBranch { get; set; }
        public string Language { get; set; }
        public List<string> Topics { get; set; }
        public int StargazersCount { get; set; }
        public string AvatarUrl { get; set; }
        public string LicenseName { get; set; }
        public string Homepage { get; set; }
        public string ReadmeContent { get; set; }
        public List<GitHubContentItem> RootContents { get; set; }
        public List<GitHubReleaseInfo> Releases { get; set; }
    }

    public enum InstallMethod
    {
        None = 0,
        PortableZipOrArchive = 1,
        PortableExecutable = 2,
        WindowsInstallerExeOrMsi = 3,
        PythonSourceVenv = 4,
        NodeJsSourceBuild = 5,
        LocalScriptLauncher = 6,
        VelxioSimulator = 7,
        AgentSkillsRepository = 8
    }

    public class ProjectAnalysisResult
    {
        public ProjectAnalysisResult()
        {
            SuggestedTags = new List<string>();
            CandidateEntries = new List<string>();
            RequiredAssets = new List<ReleaseAssetPackageItem>();
            MissingCompanionHints = new List<string>();
            InstallMethod = InstallMethod.None;
            CanAutoDeploy = false;
        }

        public GitHubRepoInfo RepoInfo { get; set; }
        public ProjectKind ProjectKind { get; set; }
        public InstallMethod InstallMethod { get; set; }
        public string SuggestedCategoryId { get; set; }
        public string SuggestedCategoryName { get; set; }
        public List<string> SuggestedTags { get; set; }
        public GitHubReleaseInfo SelectedRelease { get; set; }
        public GitHubAssetInfo SelectedAsset { get; set; }
        public List<ReleaseAssetPackageItem> RequiredAssets { get; set; }
        public List<string> MissingCompanionHints { get; set; }
        public bool HasMultiFilePackage { get { return RequiredAssets != null && RequiredAssets.Count > 1; } }
        public string ExpectedSha256 { get; set; }
        public string SourceDownloadUrl { get; set; }
        public string TargetVersion { get; set; }
        public string InstallDirectory { get; set; }
        public string InstallStrategySummary { get; set; }
        public string PlannedActionsSummary { get; set; }
        public bool RequiresUserAuthorization { get; set; }
        public string AuthorizationReason { get; set; }
        public bool CanAutoDeploy { get; set; }
        public string BlockerReason { get; set; }
        public string ManualStepsHint { get; set; }
        public List<string> CandidateEntries { get; set; }
        public string DetectedEntryFile { get; set; }
        public string DetectedPackageManager { get; set; }
        public string NodeRunScript { get; set; }
        public bool NeedsNodeBuild { get; set; }
        public bool IsWebServiceApp { get; set; }
        public int DefaultWebPort { get; set; }
        public string ClassificationSource { get; set; }

        // V3.0 工具形态、适配器与可信构建源披露
        public ToolBehaviorKind SuggestedBehaviorKind { get; set; }
        public string RecommendedAdapterId { get; set; }
        public bool IsRecommendedThirdPartyBuild { get; set; }
        public string RecommendedBuildSlug { get; set; }
        public string RecommendedBuildRepoUrl { get; set; }
        public string SourceTrustDisclosure { get; set; }
        public bool IsDeveloperLibraryOnly { get; set; }
    }

    public class DeployProgressInfo
    {
        public int StepIndex { get; set; }
        public int TotalSteps { get; set; }
        public string StepTitle { get; set; }
        public string DetailText { get; set; }
        public double ProgressPercent { get; set; }
        public long BytesDownloaded { get; set; }
        public long TotalBytes { get; set; }
        public double SpeedBytesPerSec { get; set; }
        public bool IsIndeterminate { get; set; }
        public string LogLine { get; set; }
    }
}
