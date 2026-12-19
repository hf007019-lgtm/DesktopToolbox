using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    public class TrustedBuildRecommendation
    {
        public string SourceSlug { get; set; }
        public string RecommendedSlug { get; set; }
        public string RecommendedUrl { get; set; }
        public bool IsThirdPartyBuild { get; set; }
        public string TrustDisclosure { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>
    /// 可信 Windows 编译发行渠道映射与 README 官方渠道提取器
    /// 严禁按名称相似度猜测第三方仓库，仅采信显式核验映射或上游 README 明确指出的下载仓库
    /// </summary>
    public static class TrustedBuildCatalog
    {
        private class CatalogEntry
        {
            public string RecommendedSlug { get; set; }
            public bool IsThirdParty { get; set; }
            public string Disclosure { get; set; }
            public string Reason { get; set; }
        }

        private static readonly Dictionary<string, CatalogEntry> VettedMappings = CreateMappings();

        private static Dictionary<string, CatalogEntry> CreateMappings()
        {
            Dictionary<string, CatalogEntry> map = new Dictionary<string, CatalogEntry>(StringComparer.OrdinalIgnoreCase);

            map["FFmpeg/FFmpeg"] = new CatalogEntry
            {
                RecommendedSlug = "BtbN/FFmpeg-Builds",
                IsThirdParty = true,
                Disclosure = "说明：FFmpeg 官方源码仓库（FFmpeg/FFmpeg）不直接发布 Windows 预编译 EXE。系统匹配到经 FFmpeg 官方下载页认可、在 GitHub 公开发布自动化构建的第三方可信仓库：BtbN/FFmpeg-Builds（另一个常用渠道为 gyan.dev）。所有发布包均通过 HTTPS 直连下载并核验 SHA-256。",
                Reason = "上游仅提供 C/汇编源码，推荐使用可信 Windows 自动构建仓库 BtbN/FFmpeg-Builds。"
            };

            return map;
        }

        public static TrustedBuildRecommendation FindRecommendation(GitHubRepoInfo repo)
        {
            if (repo == null) return null;

            string full = (repo.FullName ?? string.Empty).Trim();
            CatalogEntry entry;
            if (!string.IsNullOrEmpty(full) && VettedMappings.TryGetValue(full, out entry))
            {
                return new TrustedBuildRecommendation
                {
                    SourceSlug = full,
                    RecommendedSlug = entry.RecommendedSlug,
                    RecommendedUrl = "https://github.com/" + entry.RecommendedSlug,
                    IsThirdPartyBuild = entry.IsThirdParty,
                    TrustDisclosure = entry.Disclosure,
                    Reason = entry.Reason
                };
            }

            // 次级机制：从官方仓库自身的 README / Homepage 查找明确列出的同组织或官方关联 Windows Release 仓库链接
            string readme = repo.ReadmeContent ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(readme))
            {
                MatchCollection matches = Regex.Matches(
                    readme,
                    @"https?://github\.com/([A-Za-z0-9_.\-]+)/([A-Za-z0-9_.\-]+)(?:/releases[^\s\)\""\']*)?",
                    RegexOptions.IgnoreCase);

                foreach (Match m in matches)
                {
                    string candidateOwner = m.Groups[1].Value;
                    string candidateRepo = m.Groups[2].Value;
                    if (candidateRepo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                    {
                        candidateRepo = candidateRepo.Substring(0, candidateRepo.Length - 4);
                    }
                    string candidateSlug = candidateOwner + "/" + candidateRepo;
                    if (string.Equals(candidateSlug, full, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // 仅当 README 上下文明确指向 Windows builds/binaries/releases，或同组织下 *-Builds 仓库时采信
                    int ctxStart = Math.Max(0, m.Index - 120);
                    int ctxLen = Math.Min(280, readme.Length - ctxStart);
                    string ctx = readme.Substring(ctxStart, ctxLen).ToLowerInvariant();

                    bool sameOwner = string.Equals(candidateOwner, repo.Owner, StringComparison.OrdinalIgnoreCase);
                    bool explicitlyAboutBuilds =
                        (ctx.Contains("windows") || ctx.Contains("win64") || ctx.Contains("binary") || ctx.Contains("binaries") || ctx.Contains("prebuilt")) &&
                        (m.Value.IndexOf("/releases", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         candidateRepo.IndexOf("build", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         candidateRepo.IndexOf("release", StringComparison.OrdinalIgnoreCase) >= 0);

                    if ((sameOwner && ctx.Contains("release")) || explicitlyAboutBuilds)
                    {
                        return new TrustedBuildRecommendation
                        {
                            SourceSlug = full,
                            RecommendedSlug = candidateSlug,
                            RecommendedUrl = "https://github.com/" + candidateSlug,
                            IsThirdPartyBuild = !sameOwner,
                            TrustDisclosure = sameOwner
                                ? "检测到项目官方 README 指向同组织发布仓库：" + candidateSlug
                                : string.Format("检测到上游项目 README 中列出的外部 Windows 构建仓库：{0}（非上游官方直出，请在确认信任后部署）。", candidateSlug),
                            Reason = "基于项目官方文档明确提及的 Windows 下载渠道。"
                        };
                    }
                }
            }

            return null;
        }
    }
}
