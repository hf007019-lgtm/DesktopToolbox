using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using DesktopToolbox.Models;

namespace DesktopToolbox.Services
{
    public class DownloadResult
    {
        public string FilePath { get; set; }
        public long TotalBytes { get; set; }
        public string ComputedSha256 { get; set; }
        public bool ChecksumVerified { get; set; }
        public string VerificationNote { get; set; }
    }

    /// <summary>
    /// HTTPS 下载器（支持断点续传、已校验文件复用、文件大小与 SHA-256 双重校验）
    /// </summary>
    public class DownloadService
    {
        static DownloadService()
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072;
                ServicePointManager.DefaultConnectionLimit = 16;
            }
            catch
            {
            }
        }

        public DownloadResult DownloadFileWithResume(
            string url,
            string destinationPath,
            string expectedSha256,
            string gitHubToken,
            CancellationToken ct,
            Action<DeployProgressInfo> progressCallback)
        {
            return DownloadFileWithResume(url, destinationPath, expectedSha256, -1, gitHubToken, ct, progressCallback);
        }

        public DownloadResult DownloadFileWithResume(
            string url,
            string destinationPath,
            string expectedSha256,
            long expectedSizeBytes,
            string gitHubToken,
            CancellationToken ct,
            Action<DeployProgressInfo> progressCallback)
        {
            if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("出于安全规范，仅允许通过 HTTPS 下载安装包或源码。");
            }

            string dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            // 若目标文件已存在且能通过大小 + SHA-256 校验，直接复用（避免删除已成功下载的分卷）
            if (File.Exists(destinationPath))
            {
                string reuseReason;
                string existingSha;
                if (CanReuseVerifiedFile(destinationPath, expectedSizeBytes, expectedSha256, out existingSha, out reuseReason))
                {
                    FileInfo validFi = new FileInfo(destinationPath);
                    return new DownloadResult
                    {
                        FilePath = destinationPath,
                        TotalBytes = validFi.Length,
                        ComputedSha256 = existingSha,
                        ChecksumVerified = !string.IsNullOrWhiteSpace(expectedSha256),
                        VerificationNote = reuseReason
                    };
                }
                try { File.Delete(destinationPath); } catch { }
            }

            string partPath = destinationPath + ".part";
            long serverExpectedSize = expectedSizeBytes;
            int maxAttempts = 4;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    long existingLen = 0;
                    if (File.Exists(partPath))
                    {
                        existingLen = new FileInfo(partPath).Length;
                        if (expectedSizeBytes > 0 && existingLen > expectedSizeBytes)
                        {
                            try { File.Delete(partPath); } catch { }
                            existingLen = 0;
                        }
                    }

                    // 若 .part 已达到预期大小，直接核验迁移而无需重下
                    if (expectedSizeBytes > 0 && existingLen == expectedSizeBytes)
                    {
                        if (File.Exists(destinationPath)) File.Delete(destinationPath);
                        File.Move(partPath, destinationPath);
                        break;
                    }

                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "GET";
                    req.UserAgent = "DesktopToolbox/2.0 (Windows)";
                    req.AllowAutoRedirect = true;
                    req.Timeout = 45000;
                    req.ReadWriteTimeout = 45000;
                    if (!string.IsNullOrWhiteSpace(gitHubToken) &&
                        url.IndexOf("api.github.com", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        req.Headers["Authorization"] = "Bearer " + gitHubToken.Trim();
                    }

                    if (existingLen > 0)
                    {
                        req.AddRange(existingLen);
                    }

                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        bool isResume = resp.StatusCode == HttpStatusCode.PartialContent && existingLen > 0;
                        long responseTotal = isResume
                            ? (resp.ContentLength > 0 ? existingLen + resp.ContentLength : -1)
                            : resp.ContentLength;
                        if (serverExpectedSize <= 0 && responseTotal > 0)
                        {
                            serverExpectedSize = responseTotal;
                        }
                        long displayTotal = expectedSizeBytes > 0 ? expectedSizeBytes : responseTotal;

                        FileMode mode = isResume ? FileMode.Append : FileMode.Create;
                        long downloaded = isResume ? existingLen : 0;

                        using (Stream netStream = resp.GetResponseStream())
                        using (FileStream fs = new FileStream(partPath, mode, FileAccess.Write, FileShare.None))
                        {
                            byte[] buffer = new byte[131072];
                            Stopwatch sw = Stopwatch.StartNew();
                            long lastSampleBytes = downloaded;
                            long lastSampleMs = 0;
                            double currentSpeed = 0;

                            int read;
                            while ((read = netStream.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                ct.ThrowIfCancellationRequested();
                                fs.Write(buffer, 0, read);
                                downloaded += read;

                                long elapsedMs = sw.ElapsedMilliseconds;
                                if (elapsedMs - lastSampleMs >= 250)
                                {
                                    double sec = (elapsedMs - lastSampleMs) / 1000.0;
                                    if (sec > 0)
                                    {
                                        currentSpeed = (downloaded - lastSampleBytes) / sec;
                                    }
                                    lastSampleBytes = downloaded;
                                    lastSampleMs = elapsedMs;

                                    if (progressCallback != null)
                                    {
                                        double pct = displayTotal > 0 ? Math.Min(100.0, (downloaded * 100.0) / displayTotal) : 0;
                                        progressCallback(new DeployProgressInfo
                                        {
                                            BytesDownloaded = downloaded,
                                            TotalBytes = displayTotal,
                                            ProgressPercent = pct,
                                            SpeedBytesPerSec = currentSpeed,
                                            IsIndeterminate = displayTotal <= 0
                                        });
                                    }
                                }
                            }
                        }

                        long verifyTargetSize = expectedSizeBytes > 0 ? expectedSizeBytes : responseTotal;
                        if (verifyTargetSize > 0 && downloaded != verifyTargetSize)
                        {
                            throw new IOException(string.Format(
                                "连接提前结束：已下载 {0} 字节，预期 {1} 字节。",
                                downloaded, verifyTargetSize));
                        }
                    }

                    if (File.Exists(destinationPath))
                    {
                        File.Delete(destinationPath);
                    }
                    File.Move(partPath, destinationPath);
                    break;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (WebException wex)
                {
                    HttpWebResponse errResp = wex.Response as HttpWebResponse;
                    if (errResp != null && (int)errResp.StatusCode == 416)
                    {
                        // Range 超界，删除残余 .part 重试完整下载
                        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                    }
                    if (attempt >= maxAttempts)
                    {
                        throw new InvalidOperationException("下载 " + Path.GetFileName(destinationPath) + " 失败（已保留断点缓存）：" + wex.Message, wex);
                    }
                    WaitWithCancellation(1500, ct);
                }
                catch (IOException ioEx)
                {
                    if (attempt >= maxAttempts)
                    {
                        throw new InvalidOperationException("下载 " + Path.GetFileName(destinationPath) + " 未完成（已保留断点缓存）：" + ioEx.Message, ioEx);
                    }
                    WaitWithCancellation(1500, ct);
                }
            }

            // 校验文件非空及预期大小
            string sizeErr;
            if (!VerifyFileSize(destinationPath, serverExpectedSize, out sizeErr))
            {
                try { File.Delete(destinationPath); } catch { }
                throw new InvalidDataException(sizeErr);
            }

            // 计算并核对 SHA-256
            string actualSha256 = ComputeSha256(destinationPath);
            bool verified = false;
            string verifyNote = serverExpectedSize > 0
                ? string.Format("文件大小校验通过 ({0} 字节)，未提供 SHA-256 哈希。", serverExpectedSize)
                : "未提供官方 SHA-256 校验值，已记录本地文件哈希。";

            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                string expectedClean = expectedSha256.Trim().ToLowerInvariant();
                if (!string.Equals(actualSha256, expectedClean, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(destinationPath); } catch { }
                    throw new InvalidDataException(string.Format(
                        "安全校验失败：{0} 的 SHA-256 与官方发布值不匹配！\n预期：{1}\n实际：{2}",
                        Path.GetFileName(destinationPath), expectedClean, actualSha256));
                }
                verified = true;
                verifyNote = "文件大小与 SHA-256 官方哈希校验通过。";
            }

            FileInfo fi = new FileInfo(destinationPath);
            return new DownloadResult
            {
                FilePath = destinationPath,
                TotalBytes = fi.Length,
                ComputedSha256 = actualSha256,
                ChecksumVerified = verified,
                VerificationNote = verifyNote
            };
        }

        public static bool VerifyExistingFile(
            string filePath,
            long expectedSizeBytes,
            string expectedSha256,
            out string failureReason)
        {
            string sha;
            return VerifyExistingFile(filePath, expectedSizeBytes, expectedSha256, out sha, out failureReason);
        }

        public static bool VerifyExistingFile(
            string filePath,
            long expectedSizeBytes,
            string expectedSha256,
            out string computedSha256,
            out string failureReason)
        {
            computedSha256 = string.Empty;
            failureReason = string.Empty;

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                failureReason = "文件不存在";
                return false;
            }

            if (!VerifyFileSize(filePath, expectedSizeBytes, out failureReason))
            {
                return false;
            }

            computedSha256 = ComputeSha256(filePath);
            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                string clean = expectedSha256.Trim().ToLowerInvariant();
                if (!string.Equals(computedSha256, clean, StringComparison.OrdinalIgnoreCase))
                {
                    failureReason = "SHA-256 校验不匹配";
                    return false;
                }
            }

            return true;
        }

        private static bool CanReuseVerifiedFile(
            string filePath,
            long expectedSizeBytes,
            string expectedSha256,
            out string computedSha256,
            out string note)
        {
            computedSha256 = string.Empty;
            note = string.Empty;

            // 若既无官方大小也无官方哈希，不能盲目信任旧文件，需重新验证下载
            if (expectedSizeBytes <= 0 && string.IsNullOrWhiteSpace(expectedSha256))
            {
                return false;
            }

            string err;
            if (!VerifyExistingFile(filePath, expectedSizeBytes, expectedSha256, out computedSha256, out err))
            {
                return false;
            }

            note = !string.IsNullOrWhiteSpace(expectedSha256)
                ? "复用已校验本地文件（大小与 SHA-256 均匹配）：" + Path.GetFileName(filePath)
                : "复用已下载本地文件（大小匹配）：" + Path.GetFileName(filePath);
            return true;
        }

        private static bool VerifyFileSize(string filePath, long expectedSizeBytes, out string error)
        {
            error = string.Empty;
            FileInfo fi = new FileInfo(filePath);
            if (fi.Length <= 0)
            {
                error = Path.GetFileName(filePath) + " 文件为空（0 字节）。";
                return false;
            }
            if (expectedSizeBytes > 0 && fi.Length != expectedSizeBytes)
            {
                error = string.Format("{0} 文件大小校验失败：实际 {1} 字节，预期 {2} 字节。",
                    Path.GetFileName(filePath), fi.Length, expectedSizeBytes);
                return false;
            }
            return true;
        }

        private static void WaitWithCancellation(int ms, CancellationToken ct)
        {
            int waited = 0;
            while (waited < ms)
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(200);
                waited += 200;
            }
        }

        public static string ComputeSha256(string filePath)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
            }
        }
    }
}
