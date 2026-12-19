using System;
using System.Collections.Generic;
using System.IO;
using DesktopToolbox.Models;
using DesktopToolbox.Services;

namespace DesktopToolbox.Tests
{
    public static class ToolboxTests
    {
        private static int _passed = 0;
        private static int _failed = 0;

        public static int Main(string[] args)
        {
            string tempRoot = Path.Combine(@"E:\Projects\DesktopToolbox\obj\UnitTestTmp", "Run_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempRoot);

            try
            {
                TestDefaultCategoriesAndPersistence(tempRoot);
                TestSensitiveMaskingAndSanitizedExport(tempRoot);
                TestBrokenPathDetection(tempRoot);
                TestLauncherPlansAndSecurityRules(tempRoot);
                TestRealBatchLaunchAndLogging(tempRoot);
                TestBackupAndRestore(tempRoot);
                TestGitHubUrlParserAndAssetScoring(tempRoot);
                TestSha256AndCategoryAdvisor(tempRoot);
                TestSafeUninstallBoundaryAndToString(tempRoot);
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }

            Console.WriteLine();
            Console.WriteLine(string.Format("测试完成：通过 {0} 项，失败 {1} 项。", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void Assert(bool condition, string name)
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            else
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name);
            }
        }

        private static void TestDefaultCategoriesAndPersistence(string root)
        {
            string dataDir = Path.Combine(root, "case1_data");
            DataStoreService store1 = new DataStoreService(dataDir);
            List<CategoryItem> cats = store1.LoadCategories();
            Assert(cats.Count == 8, "内置 8 个基础分类应正确初始化");

            List<ToolItem> tools = new List<ToolItem>();
            ToolItem t1 = new ToolItem
            {
                Name = "测试工具A",
                Description = "用于持久化校验",
                CategoryId = "cat_dev",
                ToolType = ToolType.Web,
                TargetPath = "https://github.com/example/tool",
                Tags = new List<string> { "GitHub", "开源" },
                IsFavorite = true,
                LaunchCount = 3
            };
            t1.Metadata["version"] = "1.0.0";
            tools.Add(t1);
            store1.SaveTools(tools);

            // 模拟重启后重新加载
            DataStoreService store2 = new DataStoreService(dataDir);
            List<ToolItem> reloaded = store2.LoadTools();
            Assert(reloaded.Count == 1, "重启后工具数量应保持为 1");
            Assert(reloaded[0].Name == "测试工具A", "工具名称持久化一致");
            Assert(reloaded[0].IsFavorite == true, "收藏状态持久化一致");
            Assert(reloaded[0].Tags.Count == 2 && reloaded[0].Tags[0] == "GitHub", "多标签持久化一致");
            Assert(reloaded[0].Metadata["version"] == "1.0.0", "扩展 Metadata 持久化一致");
        }

        private static void TestSensitiveMaskingAndSanitizedExport(string root)
        {
            string masked = SensitiveMasker.MaskCommand("tool.exe --token=abc123456 --password mysecret -u admin https://user:pass999@example.com/api");
            Assert(!masked.Contains("abc123456"), "命令行 --token 应被脱敏");
            Assert(!masked.Contains("mysecret"), "命令行 --password 应被脱敏");
            Assert(!masked.Contains("pass999"), "URL 密码应被脱敏");

            string dataDir = Path.Combine(root, "case2_data");
            DataStoreService store = new DataStoreService(dataDir);
            ToolItem tool = new ToolItem
            {
                Name = "API 客户端",
                ToolType = ToolType.Executable,
                TargetPath = @"C:\Windows\System32\notepad.exe",
                Arguments = "--api-key=SUPER_SECRET_KEY_999"
            };
            tool.EnvironmentVariables["OPENAI_API_KEY"] = "sk-1234567890";
            tool.EnvironmentVariables["NORMAL_MODE"] = "production";

            string exportFile = Path.Combine(root, "exported.json");
            store.ExportConfiguration(exportFile, new List<ToolItem> { tool }, store.LoadCategories());
            string rawJson = File.ReadAllText(exportFile);
            Assert(!rawJson.Contains("sk-1234567890"), "导出配置绝不能包含敏感环境变量值");
            Assert(!rawJson.Contains("SUPER_SECRET_KEY_999"), "导出配置绝不能包含命令行敏感密钥");
            Assert(rawJson.Contains("NORMAL_MODE"), "导出配置应保留非敏感环境变量");
        }

        private static void TestBrokenPathDetection(string root)
        {
            string tempExe = Path.Combine(root, "dummy_tool.bat");
            File.WriteAllText(tempExe, "@echo off\r\necho ok\r\n");

            ToolItem tool = new ToolItem
            {
                Name = "临时脚本",
                ToolType = ToolType.Batch,
                TargetPath = tempExe
            };
            tool.RefreshPathStatus();
            Assert(!tool.IsPathBroken, "文件存在时路径状态应正常");

            File.Delete(tempExe);
            tool.RefreshPathStatus();
            Assert(tool.IsPathBroken, "原文件被删除后应标记为路径失效而不是崩溃");
        }

        private static void TestLauncherPlansAndSecurityRules(string root)
        {
            string psScript = Path.Combine(root, "sample.ps1");
            File.WriteAllText(psScript, "Write-Output 'hello'\r\n");

            ToolLauncherService launcher = new ToolLauncherService();
            AppSettings settings = new AppSettings();

            ToolItem psTool = new ToolItem
            {
                Name = "PS 脚本",
                ToolType = ToolType.PowerShell,
                TargetPath = psScript
            };
            string err;
            LaunchCommandPlan psPlan = launcher.BuildPlan(psTool, settings, out err);
            Assert(psPlan != null, "PowerShell 启动计划构建成功");
            Assert(psPlan.Arguments.IndexOf("Bypass", StringComparison.OrdinalIgnoreCase) < 0,
                "PowerShell 启动参数严禁自动添加 Bypass 绕过执行策略");
            Assert(psPlan.IsScriptOrCommand, "脚本类工具应标记为需安全展示命令与风险");

            ToolItem badWeb = new ToolItem
            {
                Name = "非法协议测试",
                ToolType = ToolType.Web,
                TargetPath = "file:///C:/Windows/System32/cmd.exe"
            };
            LaunchCommandPlan badPlan = launcher.BuildPlan(badWeb, settings, out err);
            Assert(badPlan == null && !string.IsNullOrEmpty(err), "网页工具应拦截非 http/https 协议");
        }

        private static void TestRealBatchLaunchAndLogging(string root)
        {
            string batFile = Path.Combine(root, "hello.bat");
            File.WriteAllText(batFile, "@echo off\r\nexit /b 0\r\n");

            ToolItem batTool = new ToolItem
            {
                Name = "本地批处理验证",
                ToolType = ToolType.Batch,
                TargetPath = batFile,
                WorkingDirectory = root
            };

            ToolLauncherService launcher = new ToolLauncherService();
            AppSettings settings = new AppSettings();
            string err;
            LaunchCommandPlan plan = launcher.BuildPlan(batTool, settings, out err);
            Assert(plan != null, "BAT 启动计划构造成功");

            LaunchOutcome outcome = launcher.Launch(batTool, plan, null);
            Assert(outcome.IsSuccess && outcome.LogEntry.Status == LaunchResultStatus.ProcessStarted,
                "真实启动本地 BAT 进程成功并生成 ProcessStarted 日志");
        }

        private static void TestBackupAndRestore(string root)
        {
            string dataDir = Path.Combine(root, "case6_data");
            DataStoreService store = new DataStoreService(dataDir);
            List<CategoryItem> cats = store.LoadCategories();
            List<ToolItem> tools = new List<ToolItem>
            {
                new ToolItem { Name = "原始工具", ToolType = ToolType.Web, TargetPath = "https://example.com" }
            };
            store.SaveTools(tools);
            string backupPath = store.CreateBackup(tools, cats, "unit");
            Assert(File.Exists(backupPath), "应成功生成备份文件");

            // 覆盖为空后从备份恢复
            store.SaveTools(new List<ToolItem>());
            Assert(store.LoadTools().Count == 0, "清空后工具数应为 0");

            ToolboxExportPackage pkg = store.ImportConfiguration(backupPath);
            store.SaveTools(pkg.Tools);
            List<ToolItem> restored = store.LoadTools();
            Assert(restored.Count == 1 && restored[0].Name == "原始工具", "从备份恢复后工具数据完整还原");
        }

        private static void TestGitHubUrlParserAndAssetScoring(string root)
        {
            string owner, repo;
            Assert(GitHubApiService.TryParseRepoUrl("https://github.com/jely2002/youtube-dl-gui", out owner, out repo)
                && owner == "jely2002" && repo == "youtube-dl-gui", "应正确解析标准 GitHub HTTPS URL");
            Assert(GitHubApiService.TryParseRepoUrl("https://github.com/tldr-pages/tldr-python-client.git", out owner, out repo)
                && owner == "tldr-pages" && repo == "tldr-python-client", "应正确解析带 .git 后缀的 URL");
            Assert(GitHubApiService.TryParseRepoUrl("http-party/http-server", out owner, out repo)
                && owner == "http-party" && repo == "http-server", "应正确解析 owner/repo 短格式");

            GitHubReleaseInfo rel = new GitHubReleaseInfo();
            rel.TagName = "app-v3.2.1";
            rel.Assets.Add(new GitHubAssetInfo { Name = "Open.Video.Downloader_3.2.1_amd64.AppImage", BrowserDownloadUrl = "https://example.com/appimage" });
            rel.Assets.Add(new GitHubAssetInfo { Name = "Open.Video.Downloader_3.2.1_aarch64.dmg", BrowserDownloadUrl = "https://example.com/dmg" });
            rel.Assets.Add(new GitHubAssetInfo { Name = "Open.Video.Downloader_3.2.1_x64-setup.exe", BrowserDownloadUrl = "https://example.com/setup.exe" });
            rel.Assets.Add(new GitHubAssetInfo { Name = "Open.Video.Downloader_3.2.1_x64-portable.zip", BrowserDownloadUrl = "https://example.com/portable.zip" });
            rel.Assets.Add(new GitHubAssetInfo { Name = "Open.Video.Downloader_3.2.1_x64-portable.zip.sha256", BrowserDownloadUrl = "https://example.com/sha256" });

            GitHubRepoInfo repoInfo = new GitHubRepoInfo { Owner = "jely2002", Repo = "youtube-dl-gui", Name = "youtube-dl-gui" };
            repoInfo.Releases.Add(rel);

            ProjectAnalyzerService analyzer = new ProjectAnalyzerService(new GitHubApiService());
            List<CategoryItem> cats = new DataStoreService(Path.Combine(root, "cats_1")).LoadCategories();
            ProjectAnalysisResult analysis = analyzer.Analyze(repoInfo, cats, new AppSettings());
            Assert(analysis.SelectedAsset != null && analysis.SelectedAsset.Name == "Open.Video.Downloader_3.2.1_x64-portable.zip",
                "Release 资产评分应优先选中 x64 Windows 便携 ZIP 而非 setup/Linux/macOS");
        }

        private static void TestSha256AndCategoryAdvisor(string root)
        {
            string notes = "SHA256 checksums:\r\n" +
                "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  Open.Video.Downloader_3.2.1_x64-portable.zip\r\n" +
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  other.exe";
            string hash = ProjectAnalyzerService.ExtractSha256ForFile(notes, "Open.Video.Downloader_3.2.1_x64-portable.zip");
            Assert(hash == "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                "应能从 Release Notes 提取目标文件的 SHA-256 校验值");

            ProjectAnalyzerService analyzer = new ProjectAnalyzerService(new GitHubApiService());
            GitHubRepoInfo videoRepo = new GitHubRepoInfo
            {
                Owner = "jely2002",
                Repo = "youtube-dl-gui",
                Name = "youtube-dl-gui",
                Description = "A cross-platform GUI for youtube-dl / yt-dlp video downloader",
                Topics = new List<string> { "youtube", "downloader", "video" }
            };
            videoRepo.Releases.Add(new GitHubReleaseInfo
            {
                TagName = "v1.0",
                Assets = new List<GitHubAssetInfo> { new GitHubAssetInfo { Name = "app-win64.zip", BrowserDownloadUrl = "https://github.com/a/b/c.zip" } }
            });
            List<CategoryItem> cats = new DataStoreService(Path.Combine(root, "cats_2")).LoadCategories();
            ProjectAnalysisResult res = analyzer.Analyze(videoRepo, cats, new AppSettings());
            Assert(res.SuggestedCategoryId == "cat_video", "应根据视频下载关键词自动归类为视频工具");
        }

        private static void TestSafeUninstallBoundaryAndToString(string root)
        {
            CategoryItem cat = new CategoryItem { Id = "cat_dev", Name = "开发工具" };
            Assert(cat.ToString() == "开发工具", "CategoryItem.ToString 应返回中文名称而非 C# 类型名");

            AppSettings settings = new AppSettings { ManagedToolsRootDirectory = Path.Combine(root, "ManagedRoot") };
            Directory.CreateDirectory(settings.ManagedToolsRootDirectory);

            string outsideDir = Path.Combine(root, "ExternalFolder");
            Directory.CreateDirectory(outsideDir);

            ToolItem externalTool = new ToolItem
            {
                Name = "外部工具",
                IsManagedByToolbox = true,
                InstallDirectory = outsideDir
            };

            string msg;
            bool ok = UpdateAndRepairService.SafeUninstallManagedTool(externalTool, settings, out msg);
            Assert(!ok && Directory.Exists(outsideDir), "安全卸载严禁删除托管根目录之外的目录");
        }
    }
}
