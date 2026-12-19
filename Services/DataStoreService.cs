using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    /// <summary>
    /// 导出/备份数据包结构
    /// </summary>
    public class ToolboxExportPackage
    {
        public ToolboxExportPackage()
        {
            SchemaVersion = "1.0";
            ExportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            IncludesSensitiveData = false;
            Categories = new List<CategoryItem>();
            Tools = new List<ToolItem>();
        }

        public string SchemaVersion { get; set; }
        public string ExportedAt { get; set; }
        public bool IncludesSensitiveData { get; set; }
        public List<CategoryItem> Categories { get; set; }
        public List<ToolItem> Tools { get; set; }
    }

    /// <summary>
    /// 备份快照条目
    /// </summary>
    public class BackupInfo
    {
        public string FileName { get; set; }
        public string FullPath { get; set; }
        public string CreatedAt { get; set; }
        public long SizeBytes { get; set; }

        public string DisplayText
        {
            get
            {
                return string.Format("{0}  ({1:F1} KB)", FileName, SizeBytes / 1024.0);
            }
        }

        public override string ToString()
        {
            return DisplayText;
        }
    }

    /// <summary>
    /// 本地 JSON 数据持久化、备份与导入导出服务
    /// </summary>
    public class DataStoreService
    {
        private readonly string _dataDir;
        private readonly string _toolsFile;
        private readonly string _categoriesFile;
        private readonly string _settingsFile;
        private readonly string _logsFile;
        private readonly string _backupsDir;
        private readonly object _fileLock = new object();

        public DataStoreService()
            : this(ResolveDefaultDataDirectory())
        {
            TryMigrateFromLegacyBaseDataDirectory();
        }

        public static string ResolveDefaultDataDirectory()
        {
            try
            {
                string pointerFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data_location.txt");
                if (File.Exists(pointerFile))
                {
                    string custom = File.ReadAllText(pointerFile, Encoding.UTF8).Trim();
                    if (!string.IsNullOrWhiteSpace(custom))
                    {
                        return custom;
                    }
                }
            }
            catch
            {
            }

            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localApp))
            {
                return Path.Combine(localApp, "DesktopToolbox");
            }
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
        }

        public static string GetPointerFilePath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data_location.txt");
        }

        public void MigrateDataFilesToDirectory(string targetDir)
        {
            if (string.IsNullOrWhiteSpace(targetDir)) return;
            string fullTarget = Path.GetFullPath(targetDir.Trim());
            string fullCurrent = Path.GetFullPath(_dataDir);
            if (string.Equals(fullTarget, fullCurrent, StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(GetPointerFilePath(), fullTarget, new UTF8Encoding(false));
                return;
            }

            // 迁移前先在源目录与目标目录备份
            CreateBackup(LoadTools(), LoadCategories(), "before_relocate_data");
            if (!Directory.Exists(fullTarget)) Directory.CreateDirectory(fullTarget);

            string[] files = new string[] { "categories.json", "tools.json", "settings.json", "logs.json" };
            for (int i = 0; i < files.Length; i++)
            {
                string src = Path.Combine(fullCurrent, files[i]);
                string dst = Path.Combine(fullTarget, files[i]);
                if (File.Exists(src) && !File.Exists(dst))
                {
                    File.Copy(src, dst, false);
                }
            }

            File.WriteAllText(GetPointerFilePath(), fullTarget, new UTF8Encoding(false));
        }

        private void TryMigrateFromLegacyBaseDataDirectory()
        {
            try
            {
                string legacyDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
                if (!Directory.Exists(legacyDir)) return;
                if (string.Equals(Path.GetFullPath(legacyDir).TrimEnd('\\'), Path.GetFullPath(_dataDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                string marker = Path.Combine(_dataDir, ".v3_migrated");
                if (File.Exists(marker) || File.Exists(_toolsFile))
                {
                    return;
                }

                string legacyTools = Path.Combine(legacyDir, "tools.json");
                string legacyCats = Path.Combine(legacyDir, "categories.json");
                string legacySettings = Path.Combine(legacyDir, "settings.json");
                if (!File.Exists(legacyTools) && !File.Exists(legacyCats) && !File.Exists(legacySettings))
                {
                    return;
                }

                // 迁移前创建完整备份（同时保留 legacy 目录不删除）
                string snapDir = Path.Combine(_backupsDir, "pre_v3_migration_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                if (!Directory.Exists(snapDir)) Directory.CreateDirectory(snapDir);

                string[] names = new string[] { "categories.json", "tools.json", "settings.json", "logs.json" };
                for (int i = 0; i < names.Length; i++)
                {
                    string src = Path.Combine(legacyDir, names[i]);
                    if (File.Exists(src))
                    {
                        File.Copy(src, Path.Combine(snapDir, names[i]), true);
                        string dst = Path.Combine(_dataDir, names[i]);
                        if (!File.Exists(dst))
                        {
                            File.Copy(src, dst, false);
                        }
                    }
                }

                // 复制旧备份
                string legacyBackups = Path.Combine(legacyDir, "backups");
                if (Directory.Exists(legacyBackups))
                {
                    string[] bfiles = Directory.GetFiles(legacyBackups, "*.json");
                    for (int i = 0; i < bfiles.Length; i++)
                    {
                        string dstB = Path.Combine(_backupsDir, Path.GetFileName(bfiles[i]));
                        if (!File.Exists(dstB)) File.Copy(bfiles[i], dstB, false);
                    }
                }

                // 立即将迁入的 settings 明文凭据升级为 DPAPI 加密
                if (File.Exists(_settingsFile))
                {
                    AppSettings migratedSettings = LoadSettings();
                    SaveSettings(migratedSettings);
                }

                File.WriteAllText(marker, "Migrated at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        public DataStoreService(string dataDirectory)
        {
            _dataDir = dataDirectory;
            _toolsFile = Path.Combine(_dataDir, "tools.json");
            _categoriesFile = Path.Combine(_dataDir, "categories.json");
            _settingsFile = Path.Combine(_dataDir, "settings.json");
            _logsFile = Path.Combine(_dataDir, "logs.json");
            _backupsDir = Path.Combine(_dataDir, "backups");
            EnsureDirectories();
        }

        public string DataDirectory
        {
            get { return _dataDir; }
        }

        public string BackupsDirectory
        {
            get { return _backupsDir; }
        }

        public string LogsFilePath
        {
            get { return _logsFile; }
        }

        private void EnsureDirectories()
        {
            if (!Directory.Exists(_dataDir))
            {
                Directory.CreateDirectory(_dataDir);
            }
            if (!Directory.Exists(_backupsDir))
            {
                Directory.CreateDirectory(_backupsDir);
            }
        }

        public static List<CategoryItem> CreateDefaultCategories()
        {
            List<CategoryItem> list = new List<CategoryItem>();
            list.Add(new CategoryItem { Id = "cat_ai", Name = "人工智能", IconGlyph = "\uE99A", AccentColor = "#8B5CF6", IsBuiltIn = true, SortOrder = 1 });
            list.Add(new CategoryItem { Id = "cat_dev", Name = "开发工具", IconGlyph = "\uE943", AccentColor = "#3B82F6", IsBuiltIn = true, SortOrder = 2 });
            list.Add(new CategoryItem { Id = "cat_embedded", Name = "嵌入式与电路仿真", IconGlyph = "\uE950", AccentColor = "#0EA5E9", IsBuiltIn = true, SortOrder = 3 });
            list.Add(new CategoryItem { Id = "cat_image", Name = "图片工具", IconGlyph = "\uEB9F", AccentColor = "#EC4899", IsBuiltIn = true, SortOrder = 4 });
            list.Add(new CategoryItem { Id = "cat_video", Name = "视频工具", IconGlyph = "\uE714", AccentColor = "#F59E0B", IsBuiltIn = true, SortOrder = 5 });
            list.Add(new CategoryItem { Id = "cat_file", Name = "文件处理", IconGlyph = "\uE8B7", AccentColor = "#10B981", IsBuiltIn = true, SortOrder = 6 });
            list.Add(new CategoryItem { Id = "cat_network", Name = "网络工具", IconGlyph = "\uE774", AccentColor = "#06B6D4", IsBuiltIn = true, SortOrder = 7 });
            list.Add(new CategoryItem { Id = "cat_system", Name = "系统工具", IconGlyph = "\uE713", AccentColor = "#6366F1", IsBuiltIn = true, SortOrder = 8 });
            list.Add(new CategoryItem { Id = "cat_other", Name = "其他工具", IconGlyph = "\uE8F1", AccentColor = "#64748B", IsBuiltIn = true, SortOrder = 9 });
            return list;
        }

        public List<CategoryItem> LoadCategories()
        {
            List<CategoryItem> loaded = ReadJson<List<CategoryItem>>(_categoriesFile);
            if (loaded == null || loaded.Count == 0)
            {
                loaded = CreateDefaultCategories();
                SaveCategories(loaded);
                return loaded;
            }

            // 确保内置基础分类始终存在（兼容新增内置分类“嵌入式与电路仿真”）
            bool addedNew = false;
            List<CategoryItem> defaults = CreateDefaultCategories();
            for (int i = 0; i < defaults.Count; i++)
            {
                CategoryItem def = defaults[i];
                bool exists = false;
                for (int j = 0; j < loaded.Count; j++)
                {
                    if (string.Equals(loaded[j].Id, def.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists)
                {
                    loaded.Add(def);
                    addedNew = true;
                }
            }
            if (addedNew)
            {
                SaveCategories(loaded);
            }
            return loaded;
        }

        public void SaveCategories(List<CategoryItem> categories)
        {
            WriteJsonAtomic(_categoriesFile, categories ?? new List<CategoryItem>());
        }

        public List<ToolItem> LoadTools()
        {
            List<ToolItem> tools = ReadJson<List<ToolItem>>(_toolsFile);
            if (tools == null)
            {
                tools = new List<ToolItem>();
            }
            for (int i = 0; i < tools.Count; i++)
            {
                if (tools[i].Tags == null) tools[i].Tags = new List<string>();
                if (tools[i].EnvironmentVariables == null) tools[i].EnvironmentVariables = new Dictionary<string, string>();
                if (tools[i].Metadata == null) tools[i].Metadata = new Dictionary<string, string>();
                EnrichLegacyToolBehavior(tools[i]);
                tools[i].RefreshPathStatus();
            }
            return tools;
        }

        private static void EnrichLegacyToolBehavior(ToolItem tool)
        {
            if (tool == null) return;
            if (string.IsNullOrWhiteSpace(tool.AdapterId))
            {
                string exeName = !string.IsNullOrWhiteSpace(tool.TargetPath)
                    ? Path.GetFileName(tool.TargetPath).ToLowerInvariant()
                    : string.Empty;
                if (exeName == "ffmpeg.exe" || exeName == "ffprobe.exe" ||
                    (!string.IsNullOrWhiteSpace(tool.GitHubRepo) && tool.GitHubRepo.IndexOf("ffmpeg", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    tool.AdapterId = "ffmpeg";
                    tool.BehaviorKind = ToolBehaviorKind.CliCommandLine;
                }
                else if ((!string.IsNullOrWhiteSpace(tool.GitHubRepo) && tool.GitHubRepo.IndexOf("velxio", StringComparison.OrdinalIgnoreCase) >= 0) ||
                         (!string.IsNullOrWhiteSpace(tool.Name) && tool.Name.IndexOf("velxio", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    tool.AdapterId = "velxio";
                    tool.BehaviorKind = ToolBehaviorKind.WebService;
                }
            }

            if (tool.BehaviorKind != ToolBehaviorKind.Unknown) return;

            if (!string.IsNullOrWhiteSpace(tool.PostLaunchUrl))
            {
                tool.BehaviorKind = ToolBehaviorKind.WebService;
            }
            else if (tool.ToolType == ToolType.Batch || tool.ToolType == ToolType.PowerShell || tool.ToolType == ToolType.Python)
            {
                tool.BehaviorKind = ToolBehaviorKind.ScriptTool;
            }
            else if (tool.ToolType == ToolType.Executable)
            {
                string exe = !string.IsNullOrWhiteSpace(tool.TargetPath) ? Path.GetFileName(tool.TargetPath).ToLowerInvariant() : string.Empty;
                if (exe == "ffmpeg.exe" || exe == "yt-dlp.exe" || exe == "aria2c.exe" || exe == "pandoc.exe" || exe == "curl.exe" || exe == "jq.exe")
                {
                    tool.BehaviorKind = ToolBehaviorKind.CliCommandLine;
                }
                else
                {
                    tool.BehaviorKind = ToolBehaviorKind.GuiDesktop;
                }
            }
        }

        public void SaveTools(List<ToolItem> tools)
        {
            WriteJsonAtomic(_toolsFile, tools ?? new List<ToolItem>());
        }

        public AppSettings LoadSettings()
        {
            AppSettings settings = ReadJson<AppSettings>(_settingsFile);
            if (settings == null)
            {
                settings = new AppSettings();
                SaveSettings(settings);
            }
            if (settings.PythonEnvironments == null)
            {
                settings.PythonEnvironments = new List<PythonEnvItem>();
            }

            bool needsReprotect = false;
            if (!string.IsNullOrWhiteSpace(settings.EncryptedGitHubToken))
            {
                settings.GitHubToken = SecretProtectionService.Unprotect(settings.EncryptedGitHubToken);
            }
            else if (!string.IsNullOrWhiteSpace(settings.GitHubToken))
            {
                // 自动将旧版本明文 Token 升级为 DPAPI 加密保存
                needsReprotect = true;
            }

            if (!string.IsNullOrWhiteSpace(settings.EncryptedAiApiKey))
            {
                settings.AiApiKey = SecretProtectionService.Unprotect(settings.EncryptedAiApiKey);
            }
            else if (!string.IsNullOrWhiteSpace(settings.AiApiKey))
            {
                needsReprotect = true;
            }

            if (needsReprotect)
            {
                SaveSettings(settings);
            }
            return settings;
        }

        public void SaveSettings(AppSettings settings)
        {
            AppSettings src = settings ?? new AppSettings();
            string rawToken = src.GitHubToken ?? string.Empty;
            string rawAiKey = src.AiApiKey ?? string.Empty;

            // 构建落盘副本：仅将 DPAPI 密文写入 JSON，绝不在磁盘保留明文 Token/API Key
            AppSettings toPersist = new AppSettings
            {
                ThemeMode = src.ThemeMode,
                ViewMode = src.ViewMode,
                CardSize = src.CardSize,
                SortMode = src.SortMode,
                StartWithWindows = src.StartWithWindows,
                MinimizeToTray = src.MinimizeToTray,
                CloseAction = src.CloseAction,
                ConfirmBeforeScriptLaunch = src.ConfirmBeforeScriptLaunch,
                DefaultToolsDirectory = src.DefaultToolsDirectory,
                ManagedToolsRootDirectory = src.ManagedToolsRootDirectory,
                PythonEnvironments = src.PythonEnvironments ?? new List<PythonEnvItem>(),
                NodeExecutablePath = src.NodeExecutablePath,
                PnpmExecutablePath = src.PnpmExecutablePath,
                NpmExecutablePath = src.NpmExecutablePath,
                GitHubToken = string.Empty,
                EncryptedGitHubToken = SecretProtectionService.Protect(rawToken),
                EnableAiClassification = src.EnableAiClassification,
                AiEndpointUrl = src.AiEndpointUrl,
                AiApiKey = string.Empty,
                EncryptedAiApiKey = SecretProtectionService.Protect(rawAiKey),
                AiModelName = src.AiModelName,
                CustomDataDirectory = src.CustomDataDirectory,
                EnableTrustedBuildRecommendation = src.EnableTrustedBuildRecommendation,
                WindowWidth = src.WindowWidth,
                WindowHeight = src.WindowHeight,
                LastSelectedFilterId = src.LastSelectedFilterId
            };

            src.EncryptedGitHubToken = toPersist.EncryptedGitHubToken;
            src.EncryptedAiApiKey = toPersist.EncryptedAiApiKey;
            WriteJsonAtomic(_settingsFile, toPersist);
        }

        public List<LaunchLogEntry> LoadLogs()
        {
            List<LaunchLogEntry> logs = ReadJson<List<LaunchLogEntry>>(_logsFile);
            return logs ?? new List<LaunchLogEntry>();
        }

        public void AppendLog(LaunchLogEntry entry)
        {
            if (entry == null)
            {
                return;
            }
            List<LaunchLogEntry> logs = LoadLogs();
            logs.Insert(0, entry);
            // 保留最近 500 条日志，避免无限膨胀
            if (logs.Count > 500)
            {
                logs.RemoveRange(500, logs.Count - 500);
            }
            WriteJsonAtomic(_logsFile, logs);
        }

        public void ClearLogs()
        {
            WriteJsonAtomic(_logsFile, new List<LaunchLogEntry>());
        }

        /// <summary>
        /// 导出工具配置（按安全规范：不导出密码及敏感环境变量）
        /// </summary>
        public void ExportConfiguration(string destinationPath, List<ToolItem> tools, List<CategoryItem> categories)
        {
            ToolboxExportPackage pkg = new ToolboxExportPackage();
            pkg.IncludesSensitiveData = false;
            pkg.Categories = categories ?? new List<CategoryItem>();
            pkg.Tools = new List<ToolItem>();

            if (tools != null)
            {
                for (int i = 0; i < tools.Count; i++)
                {
                    ToolItem sanitized = tools[i].Clone();
                    sanitized.EnvironmentVariables = SensitiveMasker.FilterAndMaskEnvironmentVariables(
                        tools[i].EnvironmentVariables, true);
                    sanitized.Arguments = SensitiveMasker.MaskCommand(tools[i].Arguments);
                    sanitized.CustomCommand = SensitiveMasker.MaskCommand(tools[i].CustomCommand);
                    pkg.Tools.Add(sanitized);
                }
            }

            WriteJsonAtomic(destinationPath, pkg);
        }

        /// <summary>
        /// 从导出的配置文件读取工具与分类
        /// </summary>
        public ToolboxExportPackage ImportConfiguration(string sourcePath)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                throw new FileNotFoundException("找不到指定的配置文件。", sourcePath);
            }
            string json = File.ReadAllText(sourcePath, Encoding.UTF8);
            ToolboxExportPackage pkg = JsonHelper.Deserialize<ToolboxExportPackage>(json);
            if (pkg == null)
            {
                throw new InvalidDataException("配置文件格式无效。");
            }
            if (pkg.Tools == null) pkg.Tools = new List<ToolItem>();
            if (pkg.Categories == null) pkg.Categories = new List<CategoryItem>();
            return pkg;
        }

        /// <summary>
        /// 创建完整本地备份（用于本机备份与恢复）
        /// </summary>
        public string CreateBackup(List<ToolItem> tools, List<CategoryItem> categories, string tag)
        {
            EnsureDirectories();
            string safeTag = string.IsNullOrWhiteSpace(tag) ? "manual" : tag.Trim();
            string fileName = string.Format("backup_{0}_{1}.json",
                DateTime.Now.ToString("yyyyMMdd_HHmmss"), safeTag);
            string fullPath = Path.Combine(_backupsDir, fileName);

            ToolboxExportPackage pkg = new ToolboxExportPackage();
            pkg.IncludesSensitiveData = true;
            pkg.Categories = categories ?? new List<CategoryItem>();
            pkg.Tools = tools ?? new List<ToolItem>();
            WriteJsonAtomic(fullPath, pkg);

            PruneOldBackups(20);
            return fullPath;
        }

        public List<BackupInfo> ListBackups()
        {
            EnsureDirectories();
            List<BackupInfo> list = new List<BackupInfo>();
            string[] files = Directory.GetFiles(_backupsDir, "backup_*.json");
            Array.Sort(files);
            Array.Reverse(files);
            for (int i = 0; i < files.Length; i++)
            {
                FileInfo fi = new FileInfo(files[i]);
                list.Add(new BackupInfo
                {
                    FileName = fi.Name,
                    FullPath = fi.FullName,
                    CreatedAt = fi.CreationTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    SizeBytes = fi.Length
                });
            }
            return list;
        }

        private void PruneOldBackups(int keepCount)
        {
            try
            {
                string[] files = Directory.GetFiles(_backupsDir, "backup_*.json");
                if (files.Length <= keepCount)
                {
                    return;
                }
                Array.Sort(files);
                int removeCount = files.Length - keepCount;
                for (int i = 0; i < removeCount; i++)
                {
                    File.Delete(files[i]);
                }
            }
            catch
            {
                // 清理旧备份失败不影响主流程
            }
        }

        private T ReadJson<T>(string path)
        {
            lock (_fileLock)
            {
                if (!File.Exists(path))
                {
                    return default(T);
                }
                try
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    return JsonHelper.Deserialize<T>(json);
                }
                catch
                {
                    return default(T);
                }
            }
        }

        private void WriteJsonAtomic(string path, object data)
        {
            lock (_fileLock)
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                string json = JsonHelper.Serialize(data, true);
                string tempPath = path + ".tmp";
                File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                File.Copy(tempPath, path, true);
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                }
            }
        }
    }
}
