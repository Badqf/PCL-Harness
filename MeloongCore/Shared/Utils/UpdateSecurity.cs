#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MeloongCore
{
    /// <summary>
    /// Update release metadata parsed from the GitHub "latest release" JSON.
    /// </summary>
    public sealed class UpdateReleaseMetadata
    {
        public string TagName { get; set; } = "";
        public string Version { get; set; } = "";
        public string HtmlUrl { get; set; } = "";
        public string Body { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public string Sha256 { get; set; } = "";
    }

    /// <summary>
    /// F-01 / F-02 update-chain security helpers (pure functions: no network, no UI, no process launch).
    /// </summary>
    public static class UpdateSecurity
    {
        public const string Repository = "Badqf/PCL-Harness";
        public const string AssetName = "PCL-Harness.exe";
        public const string OfficialLatestReleaseApiUrl = "https://api.github.com/repos/Badqf/PCL-Harness/releases/latest";

        private const string OfficialReleaseHost = "github.com";
        private const string OfficialReleaseDownloadPathPrefix = "/Badqf/PCL-Harness/releases/download/";
        private const string Sha256DigestPrefix = "sha256:";
        private const int Sha256HexLength = 64;

        private static readonly Regex VersionTagPattern = new Regex(
            @"\A[vV]?[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}(?:\.[0-9]{1,5})?\z",
            RegexOptions.CultureInvariant);

        private static readonly Regex Sha256DigestPattern = new Regex(
            @"\Asha256:[0-9a-fA-F]{64}\z",
            RegexOptions.CultureInvariant);

        private static readonly Regex StagedUpdaterExePattern = new Regex(
            @"\APCL-Harness-[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}(?:\.[0-9]{1,5})?\.exe\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex ReplaceArtifactSuffixPattern = new Regex(
            @"\A\.update(?:\.new|\.(?:[0-9a-fA-F]{8}\.)?old)\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>
        /// Accepts strictly "x.y.z" or "x.y.z.w" with an optional single leading v/V (ASCII digits only, 1-5 digits per part).
        /// </summary>
        public static bool TryParseVersionTag(string? tag, out string version)
        {
            version = "";
            if (tag == null || !VersionTagPattern.IsMatch(tag)) return false;
            version = (tag[0] == 'v' || tag[0] == 'V') ? tag.Substring(1) : tag;
            return true;
        }

        /// <summary>
        /// Accepts exactly "sha256:" + 64 hex chars (lowercase prefix only) and returns lowercase hex.
        /// </summary>
        public static bool TryParseSha256Digest(string? digest, out string sha256)
        {
            sha256 = "";
            if (digest == null || !Sha256DigestPattern.IsMatch(digest)) return false;
            sha256 = digest.Substring(Sha256DigestPrefix.Length).ToLowerInvariant();
            return true;
        }

        /// <summary>
        /// Parses the latest-release JSON. All parse/type errors yield false and info = null.
        /// A missing/invalid asset digest is not a failure: Sha256 stays "".
        /// </summary>
        public static bool TryParseRelease(string? json, string assetName, out UpdateReleaseMetadata? info)
        {
            info = null;
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(assetName)) return false;
            try
            {
                JToken? token;
                using (var reader = new JsonTextReader(new StringReader(json!)))
                {
                    token = JToken.Load(reader);
                    while (reader.Read())
                    {
                        if (reader.TokenType != JsonToken.Comment) return false;
                    }
                }
                if (token == null || token.Type != JTokenType.Object) return false;
                var obj = (JObject)token;

                string? tagName = ReadString(obj["tag_name"]);
                string version = "";
                if (tagName == null || !TryParseVersionTag(tagName, out version)) return false;

                var metadata = new UpdateReleaseMetadata
                {
                    TagName = tagName,
                    Version = version,
                    HtmlUrl = ReadString(obj["html_url"]) ?? "",
                    Body = ReadString(obj["body"]) ?? ""
                };

                if (obj["assets"] is JArray assets)
                {
                    foreach (JToken assetToken in assets)
                    {
                        if (!(assetToken is JObject asset)) continue;
                        string? name = ReadString(asset["name"]);
                        if (!string.Equals(name, assetName, StringComparison.Ordinal)) continue;
                        string? downloadUrl = ReadString(asset["browser_download_url"]);
                        if (!IsOfficialReleaseAssetUrl(downloadUrl)) continue;
                        metadata.DownloadUrl = downloadUrl!;
                        string sha256 = "";
                        string? digest = ReadString(asset["digest"]);
                        if (TryParseSha256Digest(digest, out sha256)) metadata.Sha256 = sha256;
                        break;
                    }
                }

                info = metadata;
                return true;
            }
            catch
            {
                info = null;
                return false;
            }
        }

        /// <summary>
        /// Only when debug is explicitly enabled and debugUrl is an absolute http/https URI does it come first.
        /// The official API URL is always last. No proxy/mirror API URL is ever added.
        /// </summary>
        public static IReadOnlyList<string> BuildUpdateApiUrls(bool debugEnabled, string? debugUrl)
        {
            var urls = new List<string>();
            if (debugEnabled && !string.IsNullOrWhiteSpace(debugUrl))
            {
                string candidate = debugUrl!.Trim();
                if (IsHttpOrHttpsAbsoluteUrl(candidate) &&
                    !string.Equals(candidate, OfficialLatestReleaseApiUrl, StringComparison.Ordinal))
                {
                    urls.Add(candidate);
                }
            }
            urls.Add(OfficialLatestReleaseApiUrl);
            return urls;
        }

        /// <summary>
        /// Official URL first, then ghfast, then ghproxy (verbatim prefix concatenation).
        /// Returns an empty list when downloadUrl is not a safe official release asset URL.
        /// </summary>
        public static IReadOnlyList<string> BuildDownloadUrls(string? downloadUrl, string? ghfastPrefix, string? ghproxyPrefix)
        {
            var urls = new List<string>();
            if (!IsOfficialReleaseAssetUrl(downloadUrl)) return urls;
            string official = downloadUrl!;
            urls.Add(official);
            if (!string.IsNullOrWhiteSpace(ghfastPrefix)) urls.Add(ghfastPrefix + official);
            if (!string.IsNullOrWhiteSpace(ghproxyPrefix)) urls.Add(ghproxyPrefix + official);
            return urls;
        }

        /// <summary>
        /// True only when path is an existing file whose SHA-256 equals expectedSha256Hex (exactly 64 hex chars, no prefix).
        /// </summary>
        public static bool FileMatchesSha256(string? path, string? expectedSha256Hex)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(expectedSha256Hex)) return false;
                if (!IsSha256Hex(expectedSha256Hex!)) return false;
                if (!File.Exists(path)) return false;

                string actual;
                using (var sha = SHA256.Create())
                using (var stream = new FileStream(path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] hash = sha.ComputeHash(stream);
                    var builder = new StringBuilder(hash.Length * 2);
                    foreach (byte b in hash) builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                    actual = builder.ToString();
                }
                return string.Equals(actual, expectedSha256Hex, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// True only when fileName is a bare staged updater executable name (no path separators or drive colon).
        /// </summary>
        public static bool IsStagedUpdaterFileName(string? fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return false;
            string name = fileName!;
            if (name.IndexOfAny(new[] { '\\', '/', ':' }) >= 0) return false;
            return StagedUpdaterExePattern.IsMatch(name);
        }

        /// <summary>
        /// Deletes leftover staged updater executables (top-level only) from updateDirectory using plain .NET File.Delete.
        /// Skips excludeFullPath (case-insensitive normalized path) and ignores locked/inaccessible files.
        /// </summary>
        public static int CleanupStagedUpdaterFiles(string? updateDirectory, string? excludeFullPath = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(updateDirectory) || !Directory.Exists(updateDirectory)) return 0;

                string? normalizedExclude = null;
                if (!string.IsNullOrWhiteSpace(excludeFullPath))
                {
                    try
                    {
                        normalizedExclude = Path.GetFullPath(excludeFullPath);
                    }
                    catch
                    {
                        normalizedExclude = null;
                    }
                }

                int deleted = 0;
                foreach (string file in Directory.GetFiles(updateDirectory!, "PCL-Harness-*.exe", SearchOption.TopDirectoryOnly))
                {
                    if (!IsStagedUpdaterFileName(Path.GetFileName(file))) continue;
                    if (normalizedExclude != null)
                    {
                        string normalizedFile;
                        try
                        {
                            normalizedFile = Path.GetFullPath(file);
                        }
                        catch
                        {
                            continue;
                        }
                        if (string.Equals(normalizedFile, normalizedExclude, StringComparison.OrdinalIgnoreCase)) continue;
                    }

                    try
                    {
                        File.Delete(file);
                        deleted++;
                    }
                    catch
                    {
                    }
                }
                return deleted;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// Replaces targetFilePath with sourceFilePath using a fast File.Copy path followed by a Windows
        /// Rename-Swap fallback (Copy -> .update.new, Move target -> .update.old, Move .update.new -> target)
        /// that succeeds even when targetFilePath is ReadOnly or held with FILE_SHARE_READ | FILE_SHARE_DELETE.
        /// Always preserves the real underlying exception and HResult on failure.
        /// </summary>
        public static void ReplaceExecutableFile(string sourceFilePath, string targetFilePath, int maxAttempts = 40, int retryDelayMs = 250)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath))
            {
                throw new ArgumentException("sourceFilePath must not be null or whitespace.", nameof(sourceFilePath));
            }
            if (string.IsNullOrWhiteSpace(targetFilePath))
            {
                throw new ArgumentException("targetFilePath must not be null or whitespace.", nameof(targetFilePath));
            }
            if (!File.Exists(sourceFilePath))
            {
                throw new FileNotFoundException("更新包文件不存在（可能已被清理或被安全软件隔离）：" + sourceFilePath, sourceFilePath);
            }

            if (maxAttempts < 1) maxAttempts = 1;
            if (retryDelayMs < 0) retryDelayMs = 0;

            Exception? lastException = null;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ClearReadOnlyBestEffort(targetFilePath);

                try
                {
                    File.Copy(sourceFilePath, targetFilePath, true);
                    CleanupStagedReplaceArtifacts(targetFilePath);
                    return;
                }
                catch (Exception copyEx)
                {
                    lastException = copyEx;
                }

                if (File.Exists(targetFilePath))
                {
                    string stagingNew = targetFilePath + ".update.new";
                    string backupOld = PickBackupOldPath(targetFilePath);
                    try
                    {
                        File.Copy(sourceFilePath, stagingNew, true);
                        ClearReadOnlyBestEffort(targetFilePath);
                        File.Move(targetFilePath, backupOld);
                        try
                        {
                            File.Move(stagingNew, targetFilePath);
                        }
                        catch
                        {
                            try
                            {
                                if (!File.Exists(targetFilePath) && File.Exists(backupOld))
                                {
                                    File.Move(backupOld, targetFilePath);
                                }
                            }
                            catch
                            {
                            }
                            throw;
                        }

                        try
                        {
                            File.Delete(backupOld);
                        }
                        catch
                        {
                            // Still mapped/locked; next normal launch cleans it via CleanupStagedReplaceArtifacts.
                        }
                        return;
                    }
                    catch (Exception swapEx)
                    {
                        try
                        {
                            if (File.Exists(stagingNew)) File.Delete(stagingNew);
                        }
                        catch
                        {
                        }
                        lastException = swapEx;
                    }
                }

                if (attempt < maxAttempts && retryDelayMs > 0)
                {
                    System.Threading.Thread.Sleep(retryDelayMs);
                }
            }

            Exception finalEx = lastException ?? new IOException("Unknown replacement failure.");
            string message = string.Format(
                CultureInfo.InvariantCulture,
                "无法写入 {0}（已重试 {1} 次，最后错误：{2}: {3} [HResult=0x{4:X8}]）",
                targetFilePath,
                maxAttempts,
                finalEx.GetType().Name,
                finalEx.Message,
                finalEx.HResult);
            throw new IOException(message, finalEx);
        }

        /// <summary>
        /// Deletes leftover rename-swap staging/backup files (.update.new, .update.old, .update.&lt;8hex&gt;.old)
        /// for targetExecutablePath in the same directory. Never throws.
        /// </summary>
        public static int CleanupStagedReplaceArtifacts(string? targetExecutablePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(targetExecutablePath)) return 0;
                string? dir = Path.GetDirectoryName(targetExecutablePath);
                string? exeName = Path.GetFileName(targetExecutablePath);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(exeName) || !Directory.Exists(dir)) return 0;

                int deleted = 0;
                foreach (string file in Directory.GetFiles(dir!, exeName + ".update.*", SearchOption.TopDirectoryOnly))
                {
                    string fileName = Path.GetFileName(file);
                    if (fileName.Length <= exeName!.Length) continue;
                    if (!fileName.StartsWith(exeName, StringComparison.OrdinalIgnoreCase)) continue;
                    string suffix = fileName.Substring(exeName.Length);
                    if (!ReplaceArtifactSuffixPattern.IsMatch(suffix)) continue;

                    try
                    {
                        ClearReadOnlyBestEffort(file);
                        File.Delete(file);
                        deleted++;
                    }
                    catch
                    {
                    }
                }
                return deleted;
            }
            catch
            {
                return 0;
            }
        }

        private static string PickBackupOldPath(string targetFilePath)
        {
            string defaultBackup = targetFilePath + ".update.old";
            if (!File.Exists(defaultBackup)) return defaultBackup;
            try
            {
                ClearReadOnlyBestEffort(defaultBackup);
                File.Delete(defaultBackup);
                return defaultBackup;
            }
            catch
            {
                return targetFilePath + ".update." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".old";
            }
        }

        private static void ClearReadOnlyBestEffort(string filePath)
        {
            try
            {
                if (!File.Exists(filePath)) return;
                FileAttributes attrs = File.GetAttributes(filePath);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(filePath, attrs & ~FileAttributes.ReadOnly);
                }
            }
            catch
            {
            }
        }

        private static string? ReadString(JToken? token)
        {
            if (token is JValue value && value.Type == JTokenType.String)
            {
                return value.Value as string ?? "";
            }
            return null;
        }

        private static bool IsHttpOrHttpsAbsoluteUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            if (url.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0) return false;
            Uri? parsed;
            if (!Uri.TryCreate(url, UriKind.Absolute, out parsed) || parsed == null) return false;
            return string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal) ||
                   string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal);
        }

        /// <summary>
        /// A safe release asset URL: https, host github.com, no userinfo/query/fragment, default port,
        /// and path starting with /Badqf/PCL-Harness/releases/download/.
        /// </summary>
        private static bool IsOfficialReleaseAssetUrl(string? url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            string value = url!;
            if (!string.Equals(value, value.Trim(), StringComparison.Ordinal)) return false;
            if (value.IndexOf('?') >= 0 || value.IndexOf('#') >= 0) return false;

            Uri? parsed;
            if (!Uri.TryCreate(value, UriKind.Absolute, out parsed) || parsed == null) return false;
            if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)) return false;
            if (!string.Equals(parsed.Host, OfficialReleaseHost, StringComparison.OrdinalIgnoreCase)) return false;
            if (parsed.UserInfo.Length != 0) return false;
            if (!parsed.IsDefaultPort || parsed.Port != 443) return false;

            string path = parsed.AbsolutePath;
            return path.StartsWith(OfficialReleaseDownloadPathPrefix, StringComparison.Ordinal);
        }

        private static bool IsSha256Hex(string value)
        {
            if (value.Length != Sha256HexLength) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }
    }
}
