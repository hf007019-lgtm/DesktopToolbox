using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    public class GitHubRateLimitException : InvalidOperationException
    {
        public GitHubRateLimitException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// GitHub REST API 客户端（强制 TLS 1.2，支持 Token 与网页公开元数据自动降级）
    /// </summary>
    public class GitHubApiService
    {
        static GitHubApiService()
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072;
            }
            catch
            {
            }
        }

        private static readonly Regex RepoUrlRegex = new Regex(
            @"^(?:https?://)?(?:www\.)?github\.com/([A-Za-z0-9_.\-]+)/([A-Za-z0-9_.\-]+?)(?:\.git|/|$|\?|#)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ShortSlugRegex = new Regex(
            @"^([A-Za-z0-9_.\-]+)/([A-Za-z0-9_.\-]+)$",
            RegexOptions.Compiled);

        public static bool TryParseRepoUrl(string input, out string owner, out string repo)
        {
            owner = string.Empty;
            repo = string.Empty;
            if (string.IsNullOrWhiteSpace(input)) return false;

            string trimmed = input.Trim();
            Match m = RepoUrlRegex.Match(trimmed);
            if (m.Success)
            {
                owner = m.Groups[1].Value;
                repo = m.Groups[2].Value;
                if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                {
                    repo = repo.Substring(0, repo.Length - 4);
                }
                return !string.IsNullOrEmpty(owner) && !string.IsNullOrEmpty(repo);
            }

            Match sm = ShortSlugRegex.Match(trimmed);
            if (sm.Success)
            {
                owner = sm.Groups[1].Value;
                repo = sm.Groups[2].Value;
                return true;
            }

            return false;
        }

        public GitHubRepoInfo FetchRepoMetadata(string owner, string repo, string token, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                return FetchRepoMetadataViaApi(owner, repo, token, ct);
            }
            catch (GitHubRateLimitException)
            {
                return FetchRepoMetadataViaWeb(owner, repo, token, ct);
            }
        }

        private GitHubRepoInfo FetchRepoMetadataViaApi(string owner, string repo, string token, CancellationToken ct)
        {
            string apiBase = string.Format("https://api.github.com/repos/{0}/{1}", owner, repo);
            string repoJson = HttpGetString(apiBase, token, true);
            Dictionary<string, object> repoDict = JsonHelper.Deserialize<Dictionary<string, object>>(repoJson);
            if (repoDict == null)
            {
                throw new InvalidOperationException("无法解析 GitHub 仓库信息响应。");
            }

            GitHubRepoInfo info = new GitHubRepoInfo();
            info.Owner = owner;
            info.Repo = repo;
            info.FullName = GetString(repoDict, "full_name", owner + "/" + repo);
            info.Name = GetString(repoDict, "name", repo);
            info.Description = GetString(repoDict, "description", string.Empty);
            info.HtmlUrl = GetString(repoDict, "html_url", "https://github.com/" + owner + "/" + repo);
            info.DefaultBranch = GetString(repoDict, "default_branch", "main");
            info.Language = GetString(repoDict, "language", string.Empty);
            info.Homepage = GetString(repoDict, "homepage", string.Empty);
            info.StargazersCount = GetInt(repoDict, "stargazers_count");

            Dictionary<string, object> ownerObj = GetDict(repoDict, "owner");
            if (ownerObj != null)
            {
                info.AvatarUrl = GetString(ownerObj, "avatar_url", string.Empty);
            }

            Dictionary<string, object> licenseObj = GetDict(repoDict, "license");
            if (licenseObj != null)
            {
                info.LicenseName = GetString(licenseObj, "spdx_id", GetString(licenseObj, "name", string.Empty));
            }

            object topicsObj;
            if (repoDict.TryGetValue("topics", out topicsObj) && topicsObj is ArrayList)
            {
                ArrayList arr = (ArrayList)topicsObj;
                for (int i = 0; i < arr.Count; i++)
                {
                    if (arr[i] != null) info.Topics.Add(arr[i].ToString());
                }
            }

            ct.ThrowIfCancellationRequested();

            // 获取 Releases（非致命：没有 Release 时返回空列表；遇到限流则自动降级网页解析）
            bool releaseRateLimited = false;
            try
            {
                string releasesJson = HttpGetString(apiBase + "/releases?per_page=10", token, true);
                ArrayList relArr = JsonHelper.Deserialize<ArrayList>(releasesJson);
                if (relArr != null)
                {
                    for (int i = 0; i < relArr.Count; i++)
                    {
                        Dictionary<string, object> rDict = relArr[i] as Dictionary<string, object>;
                        if (rDict == null) continue;
                        if (GetBool(rDict, "draft")) continue;

                        GitHubReleaseInfo rel = new GitHubReleaseInfo();
                        rel.TagName = GetString(rDict, "tag_name", string.Empty);
                        rel.Name = GetString(rDict, "name", rel.TagName);
                        rel.IsPrerelease = GetBool(rDict, "prerelease");
                        rel.PublishedAt = GetString(rDict, "published_at", string.Empty);
                        rel.Body = GetString(rDict, "body", string.Empty);
                        rel.ZipballUrl = GetString(rDict, "zipball_url", string.Empty);

                        object assetsObj;
                        if (rDict.TryGetValue("assets", out assetsObj) && assetsObj is ArrayList)
                        {
                            ArrayList assetsArr = (ArrayList)assetsObj;
                            for (int j = 0; j < assetsArr.Count; j++)
                            {
                                Dictionary<string, object> aDict = assetsArr[j] as Dictionary<string, object>;
                                if (aDict == null) continue;
                                string digest = GetString(aDict, "digest", string.Empty);
                                if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                                {
                                    digest = digest.Substring(7).Trim();
                                }
                                rel.Assets.Add(new GitHubAssetInfo
                                {
                                    Name = GetString(aDict, "name", string.Empty),
                                    BrowserDownloadUrl = GetString(aDict, "browser_download_url", string.Empty),
                                    Size = GetLong(aDict, "size"),
                                    ContentType = GetString(aDict, "content_type", string.Empty),
                                    DigestSha256 = digest
                                });
                            }
                        }
                        info.Releases.Add(rel);
                    }
                }
            }
            catch (GitHubRateLimitException)
            {
                releaseRateLimited = true;
            }
            catch
            {
            }

            if (releaseRateLimited && info.Releases.Count == 0)
            {
                GitHubReleaseInfo webRel = FetchLatestReleaseViaWeb(owner, repo);
                if (webRel != null) info.Releases.Add(webRel);
            }

            ct.ThrowIfCancellationRequested();

            // 获取根目录文件清单
            try
            {
                string contentsJson = HttpGetString(apiBase + "/contents", token, true);
                ArrayList contentsArr = JsonHelper.Deserialize<ArrayList>(contentsJson);
                if (contentsArr != null)
                {
                    for (int i = 0; i < contentsArr.Count; i++)
                    {
                        Dictionary<string, object> cDict = contentsArr[i] as Dictionary<string, object>;
                        if (cDict == null) continue;
                        info.RootContents.Add(new GitHubContentItem
                        {
                            Name = GetString(cDict, "name", string.Empty),
                            Path = GetString(cDict, "path", string.Empty),
                            Type = GetString(cDict, "type", string.Empty),
                            DownloadUrl = GetString(cDict, "download_url", string.Empty),
                            Size = GetLong(cDict, "size")
                        });
                    }
                }
            }
            catch
            {
            }

            if (info.RootContents.Count == 0)
            {
                PopulateRootContentsFromWeb(info, ct);
            }

            ct.ThrowIfCancellationRequested();

            // 获取 README（优先从 RootContents 找 raw download_url，减少 API 次数与 Base64 体积限制）
            info.ReadmeContent = FetchReadmeText(info, token);

            return info;
        }

        private GitHubRepoInfo FetchRepoMetadataViaWeb(string owner, string repo, string token, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            string repoUrl = string.Format("https://github.com/{0}/{1}", owner, repo);
            string html = HttpGetString(repoUrl, null, false);

            GitHubRepoInfo info = new GitHubRepoInfo();
            info.Owner = owner;
            info.Repo = repo;
            info.FullName = owner + "/" + repo;
            info.Name = repo;
            info.HtmlUrl = repoUrl;
            info.AvatarUrl = string.Format("https://github.com/{0}.png?size=128", owner);

            Match branchMatch = Regex.Match(html, @"""defaultBranch""\s*:\s*""([^""]+)""", RegexOptions.IgnoreCase);
            if (branchMatch.Success)
            {
                info.DefaultBranch = branchMatch.Groups[1].Value;
            }
            else
            {
                info.DefaultBranch = DetectDefaultBranchViaRaw(owner, repo);
            }

            Match descP = Regex.Match(html, @"<p[^>]*class=""[^""]*f4 my-3[^""]*""[^>]*>(.*?)</p>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (descP.Success)
            {
                info.Description = CleanHtmlText(descP.Groups[1].Value);
            }
            if (string.IsNullOrWhiteSpace(info.Description))
            {
                Match metaDesc = Regex.Match(html, @"<meta\s+name=""description""\s+content=""([^""]*)""", RegexOptions.IgnoreCase);
                if (metaDesc.Success)
                {
                    string rawDesc = WebUtility.HtmlDecode(metaDesc.Groups[1].Value);
                    string suffix = " - " + owner + "/" + repo;
                    if (rawDesc.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        rawDesc = rawDesc.Substring(0, rawDesc.Length - suffix.Length);
                    }
                    if (!rawDesc.StartsWith("Contribute to " + owner + "/" + repo, StringComparison.OrdinalIgnoreCase))
                    {
                        info.Description = rawDesc.Trim();
                    }
                }
            }

            MatchCollection topicMatches = Regex.Matches(html, @"<a[^>]*class=""[^""]*topic-tag[^""]*""[^>]*>(.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            HashSet<string> topicSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match tm in topicMatches)
            {
                string t = CleanHtmlText(tm.Groups[1].Value);
                if (!string.IsNullOrEmpty(t) && topicSeen.Add(t))
                {
                    info.Topics.Add(t);
                }
            }

            Match langMatch = Regex.Match(html, @"<span[^>]*class=""color-fg-default text-bold mr-1""[^>]*>([^<]+)</span>", RegexOptions.IgnoreCase);
            if (langMatch.Success)
            {
                info.Language = CleanHtmlText(langMatch.Groups[1].Value);
            }

            Match licMatch = Regex.Match(html, @"([A-Za-z0-9.\-]+)\s+license\s*<", RegexOptions.IgnoreCase);
            if (licMatch.Success)
            {
                info.LicenseName = licMatch.Groups[1].Value.Trim();
            }

            ParseRootContentsFromHtml(html, info);
            if (info.RootContents.Count == 0)
            {
                ProbeCommonRootFilesViaRaw(info);
            }

            ct.ThrowIfCancellationRequested();

            GitHubReleaseInfo latest = FetchLatestReleaseViaWeb(owner, repo);
            if (latest != null)
            {
                info.Releases.Add(latest);
            }

            ct.ThrowIfCancellationRequested();
            info.ReadmeContent = FetchReadmeText(info, token);
            if (string.IsNullOrWhiteSpace(info.ReadmeContent))
            {
                string[] readmeNames = new string[] { "README.md", "readme.md", "README.rst", "README.txt" };
                for (int i = 0; i < readmeNames.Length; i++)
                {
                    string rawUrl = string.Format("https://raw.githubusercontent.com/{0}/{1}/{2}/{3}",
                        owner, repo, info.DefaultBranch, readmeNames[i]);
                    string content = DownloadTextFile(rawUrl, null);
                    if (!string.IsNullOrWhiteSpace(content))
                    {
                        info.ReadmeContent = content;
                        break;
                    }
                }
            }

            return info;
        }

        private string DetectDefaultBranchViaRaw(string owner, string repo)
        {
            string[] candidates = new string[] { "main", "master" };
            for (int i = 0; i < candidates.Length; i++)
            {
                string testUrl = string.Format("https://raw.githubusercontent.com/{0}/{1}/{2}/README.md",
                    owner, repo, candidates[i]);
                if (!string.IsNullOrEmpty(DownloadTextFile(testUrl, null)))
                {
                    return candidates[i];
                }
            }
            return "main";
        }

        private void PopulateRootContentsFromWeb(GitHubRepoInfo info, CancellationToken ct)
        {
            try
            {
                string html = HttpGetString(info.HtmlUrl, null, false);
                ParseRootContentsFromHtml(html, info);
            }
            catch
            {
            }

            if (info.RootContents.Count == 0)
            {
                ProbeCommonRootFilesViaRaw(info);
            }
        }

        private static void ParseRootContentsFromHtml(string html, GitHubRepoInfo info)
        {
            if (string.IsNullOrEmpty(html)) return;

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 现代 GitHub 仓库页会在内嵌 JSON 中提供根目录 items
            MatchCollection jsonItems = Regex.Matches(
                html,
                @"""name""\s*:\s*""([^""]+)""\s*,\s*""path""\s*:\s*""([^""]+)""\s*,\s*""contentType""\s*:\s*""(file|directory)""",
                RegexOptions.IgnoreCase);

            foreach (Match m in jsonItems)
            {
                string name = m.Groups[1].Value;
                string path = m.Groups[2].Value;
                string type = m.Groups[3].Value.ToLowerInvariant();
                if (path.Contains("/")) continue;
                if (!seen.Add(path)) continue;

                info.RootContents.Add(new GitHubContentItem
                {
                    Name = name,
                    Path = path,
                    Type = type == "directory" ? "dir" : "file",
                    DownloadUrl = type == "file"
                        ? string.Format("https://raw.githubusercontent.com/{0}/{1}/{2}/{3}", info.Owner, info.Repo, info.DefaultBranch, path)
                        : string.Empty
                });
            }

            // 备用正则：匹配 /owner/repo/blob|tree/branch/name 链接
            string linkPattern = string.Format(
                @"href=""/{0}/{1}/(blob|tree)/[^/]+/([^""/?#]+)""",
                Regex.Escape(info.Owner),
                Regex.Escape(info.Repo));
            MatchCollection linkMatches = Regex.Matches(html, linkPattern, RegexOptions.IgnoreCase);
            foreach (Match m in linkMatches)
            {
                string kind = m.Groups[1].Value.ToLowerInvariant();
                string name = Uri.UnescapeDataString(m.Groups[2].Value);
                if (string.IsNullOrWhiteSpace(name) || name.Contains("/")) continue;
                if (!seen.Add(name)) continue;

                info.RootContents.Add(new GitHubContentItem
                {
                    Name = name,
                    Path = name,
                    Type = kind == "tree" ? "dir" : "file",
                    DownloadUrl = kind == "blob"
                        ? string.Format("https://raw.githubusercontent.com/{0}/{1}/{2}/{3}", info.Owner, info.Repo, info.DefaultBranch, name)
                        : string.Empty
                });
            }
        }

        private void ProbeCommonRootFilesViaRaw(GitHubRepoInfo info)
        {
            string[] commonFiles = new string[]
            {
                "package.json",
                "pyproject.toml",
                "requirements.txt",
                "setup.py",
                "README.md",
                "main.py",
                "app.py"
            };

            for (int i = 0; i < commonFiles.Length; i++)
            {
                string rawUrl = string.Format("https://raw.githubusercontent.com/{0}/{1}/{2}/{3}",
                    info.Owner, info.Repo, info.DefaultBranch, commonFiles[i]);
                string body = DownloadTextFile(rawUrl, null);
                if (!string.IsNullOrEmpty(body))
                {
                    info.RootContents.Add(new GitHubContentItem
                    {
                        Name = commonFiles[i],
                        Path = commonFiles[i],
                        Type = "file",
                        DownloadUrl = rawUrl,
                        Size = body.Length
                    });
                }
            }
        }

        private static string CleanHtmlText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            string noTags = Regex.Replace(raw, @"<[^>]+>", " ");
            string decoded = WebUtility.HtmlDecode(noTags);
            return Regex.Replace(decoded, @"\s+", " ").Trim();
        }

        public GitHubReleaseInfo FetchLatestRelease(string owner, string repo, string token)
        {
            try
            {
                string url = string.Format("https://api.github.com/repos/{0}/{1}/releases?per_page=5", owner, repo);
                string json = HttpGetString(url, token, true);
                ArrayList arr = JsonHelper.Deserialize<ArrayList>(json);
                if (arr == null) return null;

                GitHubReleaseInfo fallbackPre = null;
                for (int i = 0; i < arr.Count; i++)
                {
                    Dictionary<string, object> rDict = arr[i] as Dictionary<string, object>;
                    if (rDict == null || GetBool(rDict, "draft")) continue;

                    GitHubReleaseInfo rel = new GitHubReleaseInfo();
                    rel.TagName = GetString(rDict, "tag_name", string.Empty);
                    rel.Name = GetString(rDict, "name", rel.TagName);
                    rel.IsPrerelease = GetBool(rDict, "prerelease");
                    rel.PublishedAt = GetString(rDict, "published_at", string.Empty);
                    rel.ZipballUrl = GetString(rDict, "zipball_url", string.Empty);

                    object assetsObj;
                    if (rDict.TryGetValue("assets", out assetsObj) && assetsObj is ArrayList)
                    {
                        ArrayList assetsArr = (ArrayList)assetsObj;
                        for (int j = 0; j < assetsArr.Count; j++)
                        {
                            Dictionary<string, object> aDict = assetsArr[j] as Dictionary<string, object>;
                            if (aDict == null) continue;
                            string digest = GetString(aDict, "digest", string.Empty);
                            if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            {
                                digest = digest.Substring(7).Trim();
                            }
                            rel.Assets.Add(new GitHubAssetInfo
                            {
                                Name = GetString(aDict, "name", string.Empty),
                                BrowserDownloadUrl = GetString(aDict, "browser_download_url", string.Empty),
                                Size = GetLong(aDict, "size"),
                                ContentType = GetString(aDict, "content_type", string.Empty),
                                DigestSha256 = digest
                            });
                        }
                    }

                    if (!rel.IsPrerelease) return rel;
                    if (fallbackPre == null) fallbackPre = rel;
                }
                return fallbackPre;
            }
            catch (GitHubRateLimitException)
            {
                return FetchLatestReleaseViaWeb(owner, repo);
            }
        }

        private GitHubReleaseInfo FetchLatestReleaseViaWeb(string owner, string repo)
        {
            try
            {
                string latestUrl = string.Format("https://github.com/{0}/{1}/releases/latest", owner, repo);
                string finalUrl;
                string tagHtml = HttpGetStringWithFinalUrl(latestUrl, out finalUrl);

                string tag = string.Empty;
                int idx = finalUrl.IndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    tag = finalUrl.Substring(idx + "/releases/tag/".Length).Trim('/');
                }
                if (string.IsNullOrWhiteSpace(tag))
                {
                    return null;
                }

                GitHubReleaseInfo rel = new GitHubReleaseInfo();
                rel.TagName = Uri.UnescapeDataString(tag);
                rel.Name = rel.TagName;
                rel.ZipballUrl = string.Format("https://github.com/{0}/{1}/archive/refs/tags/{2}.zip", owner, repo, tag);

                // 提取完整 Release 说明正文（兼容嵌套 div），便于 SHA-256 与安装说明解析
                int mdIdx = tagHtml.IndexOf("markdown-body", StringComparison.OrdinalIgnoreCase);
                if (mdIdx >= 0)
                {
                    int sliceLen = Math.Min(32768, tagHtml.Length - mdIdx);
                    string slice = tagHtml.Substring(mdIdx, sliceLen);
                    int endMarker = slice.IndexOf("</section>", StringComparison.OrdinalIgnoreCase);
                    if (endMarker < 0) endMarker = slice.IndexOf("Box-footer", StringComparison.OrdinalIgnoreCase);
                    if (endMarker > 0) slice = slice.Substring(0, endMarker);
                    rel.Body = CleanHtmlText(slice);
                }

                string expandedUrl = string.Format("https://github.com/{0}/{1}/releases/expanded_assets/{2}", owner, repo, tag);
                string assetsHtml = HttpGetString(expandedUrl, null, false);
                string assetPattern = string.Format(
                    @"href=""(/{0}/{1}/releases/download/[^""]+)""",
                    Regex.Escape(owner),
                    Regex.Escape(repo));
                MatchCollection matches = Regex.Matches(assetsHtml, assetPattern, RegexOptions.IgnoreCase);
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (Match m in matches)
                {
                    string relHref = m.Groups[1].Value;
                    if (!seen.Add(relHref)) continue;
                    string fullUrl = "https://github.com" + relHref;
                    string decodedPath = Uri.UnescapeDataString(relHref);
                    int slash = decodedPath.LastIndexOf('/');
                    string fileName = slash >= 0 ? decodedPath.Substring(slash + 1) : decodedPath;
                    if (string.IsNullOrWhiteSpace(fileName)) continue;

                    // 尝试从相邻 HTML 行提取 sha256 与文件大小文本
                    int rowStart = Math.Max(0, m.Index - 200);
                    int rowLen = Math.Min(1600, assetsHtml.Length - rowStart);
                    string rowHtml = assetsHtml.Substring(rowStart, rowLen);
                    string parsedSha = string.Empty;
                    Match shaM = Regex.Match(rowHtml, @"sha256:([0-9a-fA-F]{64})", RegexOptions.IgnoreCase);
                    if (shaM.Success) parsedSha = shaM.Groups[1].Value.ToLowerInvariant();

                    long parsedSize = ParseApproximateHtmlSize(rowHtml);

                    rel.Assets.Add(new GitHubAssetInfo
                    {
                        Name = fileName,
                        BrowserDownloadUrl = fullUrl,
                        Size = parsedSize,
                        DigestSha256 = parsedSha
                    });
                }

                return rel;
            }
            catch
            {
                return null;
            }
        }

        private static long ParseApproximateHtmlSize(string rowHtml)
        {
            if (string.IsNullOrWhiteSpace(rowHtml)) return 0;
            Match m = Regex.Match(rowHtml, @">(\d+(?:\.\d+)?)\s*(Bytes|KB|MB|GB)<", RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            double val;
            if (!double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out val))
            {
                return 0;
            }
            string unit = m.Groups[2].Value.ToUpperInvariant();
            if (unit == "GB") return (long)(val * 1024 * 1024 * 1024);
            if (unit == "MB") return (long)(val * 1024 * 1024);
            if (unit == "KB") return (long)(val * 1024);
            return (long)val;
        }

        public static long TryResolveRemoteFileSize(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return 0;
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "HEAD";
                req.UserAgent = "DesktopToolbox/3.0 (Windows)";
                req.AllowAutoRedirect = true;
                req.Timeout = 6000;
                req.ReadWriteTimeout = 6000;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    return resp.ContentLength > 0 ? resp.ContentLength : 0;
                }
            }
            catch
            {
                return 0;
            }
        }

        private string HttpGetStringWithFinalUrl(string url, out string finalUrl)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "DesktopToolbox/2.0 (Windows)";
            req.Timeout = 20000;
            req.ReadWriteTimeout = 20000;
            req.AllowAutoRedirect = true;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream stream = resp.GetResponseStream())
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
            {
                finalUrl = resp.ResponseUri != null ? resp.ResponseUri.AbsoluteUri : url;
                return reader.ReadToEnd();
            }
        }

        private string FetchReadmeText(GitHubRepoInfo info, string token)
        {
            for (int i = 0; i < info.RootContents.Count; i++)
            {
                GitHubContentItem item = info.RootContents[i];
                if (string.Equals(item.Type, "file", StringComparison.OrdinalIgnoreCase) &&
                    item.Name.StartsWith("README", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(item.DownloadUrl))
                {
                    try
                    {
                        return HttpGetString(item.DownloadUrl, token, false);
                    }
                    catch
                    {
                    }
                }
            }

            try
            {
                string readmeApi = string.Format("https://api.github.com/repos/{0}/{1}/readme", info.Owner, info.Repo);
                string json = HttpGetString(readmeApi, token, true);
                Dictionary<string, object> dict = JsonHelper.Deserialize<Dictionary<string, object>>(json);
                if (dict != null)
                {
                    string b64 = GetString(dict, "content", string.Empty).Replace("\n", "").Replace("\r", "");
                    if (!string.IsNullOrEmpty(b64))
                    {
                        byte[] bytes = Convert.FromBase64String(b64);
                        return Encoding.UTF8.GetString(bytes);
                    }
                }
            }
            catch
            {
            }

            return string.Empty;
        }

        public string DownloadTextFile(string url, string token)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            try
            {
                return HttpGetString(url, token, false);
            }
            catch
            {
                return string.Empty;
            }
        }

        public string HttpGetString(string url, string token, bool isGitHubApi)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "DesktopToolbox/2.0 (Windows)";
            req.Timeout = 20000;
            req.ReadWriteTimeout = 20000;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            if (isGitHubApi)
            {
                req.Accept = "application/vnd.github+json";
            }
            if (!string.IsNullOrWhiteSpace(token) && isGitHubApi)
            {
                req.Headers["Authorization"] = "Bearer " + token.Trim();
            }

            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream stream = resp.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                HttpWebResponse errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    int code = (int)errResp.StatusCode;
                    if (code == 404)
                    {
                        throw new InvalidOperationException("找不到该 GitHub 仓库或仓库为私有（HTTP 404）。");
                    }
                    if (code == 403 || code == 429)
                    {
                        throw new GitHubRateLimitException("GitHub API 请求速率受限（HTTP " + code + "）。可在“设置 -> GitHub Token”中填写个人访问令牌以提高额度，或稍后再试。");
                    }
                    throw new InvalidOperationException("GitHub 接口返回错误 HTTP " + code + "：" + errResp.StatusDescription);
                }
                throw new InvalidOperationException("网络请求 GitHub 失败：" + wex.Message);
            }
        }

        private static string GetString(Dictionary<string, object> dict, string key, string fallback)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                return val.ToString();
            }
            return fallback;
        }

        private static int GetInt(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                int res;
                if (int.TryParse(val.ToString(), out res)) return res;
            }
            return 0;
        }

        private static long GetLong(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                long res;
                if (long.TryParse(val.ToString(), out res)) return res;
            }
            return 0;
        }

        private static bool GetBool(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                bool res;
                if (bool.TryParse(val.ToString(), out res)) return res;
            }
            return false;
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val))
            {
                return val as Dictionary<string, object>;
            }
            return null;
        }
    }
}
