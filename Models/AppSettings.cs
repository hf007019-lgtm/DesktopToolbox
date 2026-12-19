using System.Collections.Generic;

namespace DesktopToolbox.Models
{
    /// <summary>
    /// 应用全局设置
    /// </summary>
    public class AppSettings
    {
        public AppSettings()
        {
            ThemeMode = "Dark";
            ViewMode = ViewMode.Card;
            CardSize = CardSizeMode.Medium;
            SortMode = SortMode.Default;
            StartWithWindows = false;
            MinimizeToTray = true;
            CloseAction = CloseActionMode.MinimizeToTray;
            ConfirmBeforeScriptLaunch = true;
            DefaultToolsDirectory = @"E:\Tools";
            ManagedToolsRootDirectory = @"E:\APP\DesktopToolboxTools";
            PythonEnvironments = new List<PythonEnvItem>();
            NodeExecutablePath = string.Empty;
            PnpmExecutablePath = string.Empty;
            NpmExecutablePath = string.Empty;
            GitHubToken = string.Empty;
            EncryptedGitHubToken = string.Empty;
            EnableAiClassification = false;
            AiEndpointUrl = string.Empty;
            AiApiKey = string.Empty;
            EncryptedAiApiKey = string.Empty;
            AiModelName = string.Empty;
            CustomDataDirectory = string.Empty;
            EnableTrustedBuildRecommendation = true;
            WindowWidth = 1260;
            WindowHeight = 800;
            LastSelectedFilterId = "__ALL__";
        }

        public string ThemeMode { get; set; }
        public ViewMode ViewMode { get; set; }
        public CardSizeMode CardSize { get; set; }
        public SortMode SortMode { get; set; }
        public bool StartWithWindows { get; set; }
        public bool MinimizeToTray { get; set; }
        public CloseActionMode CloseAction { get; set; }
        public bool ConfirmBeforeScriptLaunch { get; set; }
        public string DefaultToolsDirectory { get; set; }
        public string ManagedToolsRootDirectory { get; set; }
        public List<PythonEnvItem> PythonEnvironments { get; set; }
        public string NodeExecutablePath { get; set; }
        public string PnpmExecutablePath { get; set; }
        public string NpmExecutablePath { get; set; }
        public string GitHubToken { get; set; }
        public string EncryptedGitHubToken { get; set; }
        public bool EnableAiClassification { get; set; }
        public string AiEndpointUrl { get; set; }
        public string AiApiKey { get; set; }
        public string EncryptedAiApiKey { get; set; }
        public string AiModelName { get; set; }
        public string CustomDataDirectory { get; set; }
        public bool EnableTrustedBuildRecommendation { get; set; }
        public double WindowWidth { get; set; }
        public double WindowHeight { get; set; }
        public string LastSelectedFilterId { get; set; }
    }
}
