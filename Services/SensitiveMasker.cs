using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace DesktopToolbox.Services
{
    /// <summary>
    /// 敏感参数与环境变量脱敏工具
    /// </summary>
    public static class SensitiveMasker
    {
        private static readonly string[] SensitiveKeyKeywords = new string[]
        {
            "PASSWORD", "PASSWD", "PWD", "TOKEN", "SECRET", "API_KEY", "APIKEY",
            "ACCESS_KEY", "SECRET_KEY", "AUTH", "PRIVATE_KEY", "CREDENTIAL", "COOKIE", "SESSION"
        };

        // 匹配 --token=xxx, --password xxx, -p=xxx, token=xxx, Bearer xxx 等
        private static readonly Regex ArgAssignmentRegex = new Regex(
            @"(?i)((?:--|-)?(?:pass(?:word|wd)?|pwd|token|secret|api[-_]?key|access[-_]?key|secret[-_]?key|auth|bearer|key)\s*(?:=|\s+)\s*)(""[^""]*""|'[^']*'|\S+)",
            RegexOptions.Compiled);

        private static readonly Regex UrlCredentialRegex = new Regex(
            @"(https?://[^:/@\s]+:)([^@/\s]+)(@)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex BearerRegex = new Regex(
            @"(?i)(Bearer\s+)([A-Za-z0-9\-\._~\+\/]+=*)",
            RegexOptions.Compiled);

        private static readonly Regex KnownTokenPrefixRegex = new Regex(
            @"\b(ghp_[A-Za-z0-9_]{10,}|github_pat_[A-Za-z0-9_]{10,}|gho_[A-Za-z0-9_]{10,}|sk-[A-Za-z0-9\-_]{16,})\b",
            RegexOptions.Compiled);

        /// <summary>
        /// 判断环境变量键名是否属于敏感键
        /// </summary>
        public static bool IsSensitiveKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return false;
            }
            string upper = key.Trim().ToUpperInvariant();
            for (int i = 0; i < SensitiveKeyKeywords.Length; i++)
            {
                if (upper.Contains(SensitiveKeyKeywords[i]))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 对命令行字符串中的密码、Token、API Key 等敏感值进行脱敏
        /// </summary>
        public static string MaskCommand(string command)
        {
            if (string.IsNullOrEmpty(command))
            {
                return string.Empty;
            }

            string result = command;
            result = UrlCredentialRegex.Replace(result, "$1******$3");
            result = BearerRegex.Replace(result, "$1******");
            result = KnownTokenPrefixRegex.Replace(result, "******");
            result = ArgAssignmentRegex.Replace(result, "$1******");
            return result;
        }

        /// <summary>
        /// 返回脱敏后的环境变量副本（用于日志与配置导出）
        /// </summary>
        public static Dictionary<string, string> FilterAndMaskEnvironmentVariables(Dictionary<string, string> envVars, bool dropSensitiveKeys)
        {
            Dictionary<string, string> result = new Dictionary<string, string>();
            if (envVars == null)
            {
                return result;
            }

            foreach (KeyValuePair<string, string> kv in envVars)
            {
                if (IsSensitiveKey(kv.Key))
                {
                    if (!dropSensitiveKeys)
                    {
                        result[kv.Key] = "******";
                    }
                }
                else
                {
                    result[kv.Key] = kv.Value;
                }
            }
            return result;
        }
    }
}
