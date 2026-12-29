# F-01 / F-02 update-security contract tests.
# Compiles the REAL MeloongCore/Shared/Utils/UpdateSecurity.cs together with a generated
# C# driver in a temp directory, runs the driver, cleans up, and exits 0 only if every case passes.
# Usage: powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\tests\update-security.tests.ps1
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$sourcePath = Join-Path $repoRoot 'MeloongCore\Shared\Utils\UpdateSecurity.cs'

$driverCode = @'
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using MeloongCore;
using Newtonsoft.Json.Linq;

namespace UpdateSecurityContractTests
{
    internal static class Program
    {
        private const string OfficialApi = "https://api.github.com/repos/Badqf/PCL-Harness/releases/latest";
        private const string GoodUrl = "https://github.com/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe";
        private const string GoodSha = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Console.WriteLine("UpdateSecurity contract tests (compiled against the real source file)");

            Check("K0: public constants", () =>
            {
                Eq("Badqf/PCL-Harness", UpdateSecurity.Repository, "Repository");
                Eq("PCL-Harness.exe", UpdateSecurity.AssetName, "AssetName");
                Eq(OfficialApi, UpdateSecurity.OfficialLatestReleaseApiUrl, "OfficialLatestReleaseApiUrl");
            });

            Check("A1: TryParseVersionTag golden", () =>
            {
                string v = "sentinel";
                IsTrue(UpdateSecurity.TryParseVersionTag("v3.13.4", out v), "v3.13.4 accepted");
                Eq("3.13.4", v, "version excludes the v prefix");
                IsTrue(UpdateSecurity.TryParseVersionTag("3.13.4", out v), "plain 3.13.4 accepted");
                Eq("3.13.4", v, "plain version value");
                IsTrue(UpdateSecurity.TryParseVersionTag("V3.13.4", out v), "uppercase V prefix accepted");
                Eq("3.13.4", v, "uppercase V stripped");
                IsTrue(UpdateSecurity.TryParseVersionTag("3.13.4.5", out v), "four-part version accepted");
                Eq("3.13.4.5", v, "four-part version value");
                IsTrue(UpdateSecurity.TryParseVersionTag("v1.2.3.4", out v), "v-prefixed four-part version accepted");
                Eq("1.2.3.4", v, "v-prefixed four-part version value");
                v = "sentinel";
                IsFalse(UpdateSecurity.TryParseVersionTag("v3.13.4; Remove-Item x", out v), "injected tag rejected");
                Eq("", v, "failed parse resets version to empty");
            });

            Check("A1+: TryParseVersionTag rejects malformed tags", () =>
            {
                string[] bad = new string[]
                {
                    null, "", " ", "v3.13", "v3.13.4.5.6", " v3.13.4", "v3.13.4 ", "v3.13.4\n", "v3.13.4\r",
                    "vv3.13.4", "Vv3.13.4", "v3.13.4-beta", "v3.13.4+build", "3.13.4x", "x3.13.4",
                    "v123456.1.1", "v1.123456.1", "v1.1.123456", "v1.1.1.123456",
                    "v\uFF13.13.4", "v\u0663.13.4", ".1.2", "1.2.3.", "v", "3.13.4."
                };
                foreach (string tag in bad)
                {
                    string ver = "sentinel";
                    bool ok = UpdateSecurity.TryParseVersionTag(tag, out ver);
                    IsFalse(ok, "rejected tag: " + Show(tag));
                    Eq("", ver, "version is empty after rejecting: " + Show(tag));
                }

                string max = "v12345.12345.12345.12345";
                string verMax = "sentinel";
                IsTrue(UpdateSecurity.TryParseVersionTag(max, out verMax), "five-digit components accepted");
                Eq("12345.12345.12345.12345", verMax, "five-digit components kept verbatim");
            });

            Check("A2: TryParseSha256Digest golden", () =>
            {
                string s = "sentinel";
                IsTrue(UpdateSecurity.TryParseSha256Digest("sha256:" + new string('A', 64), out s), "uppercase hex digest accepted");
                Eq(new string('a', 64), s, "digest normalized to lowercase hex");
                s = "sentinel";
                IsFalse(UpdateSecurity.TryParseSha256Digest("sha256:" + new string('a', 63), out s), "63-char digest rejected");
                Eq("", s, "failed parse resets digest to empty");
                IsTrue(UpdateSecurity.TryParseSha256Digest("sha256:" + GoodSha, out s), "lowercase digest accepted");
                Eq(GoodSha, s, "lowercase digest preserved");
                IsTrue(UpdateSecurity.TryParseSha256Digest("sha256:" + "AbCdEf0123456789" + new string('B', 48), out s), "mixed-case digest accepted");
                Eq("abcdef0123456789" + new string('b', 48), s, "mixed-case digest normalized");
            });

            Check("A2+: TryParseSha256Digest rejects malformed digests", () =>
            {
                string[] bad = new string[]
                {
                    null, "", "sha256:", GoodSha, "SHA256:" + new string('a', 64),
                    "sha256:" + new string('a', 65), "sha256:" + new string('g', 64),
                    " sha256:" + new string('a', 64), "sha256:" + new string('a', 64) + " ",
                    "sha256:" + new string('a', 64) + "\n", "sha512:" + new string('a', 64),
                    "sha-256:" + new string('a', 64), "sha256:" + new string('a', 66)
                };
                foreach (string digest in bad)
                {
                    string s = "sentinel";
                    bool ok = UpdateSecurity.TryParseSha256Digest(digest, out s);
                    IsFalse(ok, "rejected digest: " + Show(digest));
                    Eq("", s, "digest is empty after rejecting: " + Show(digest));
                }
            });

            Check("B1: TryParseRelease golden", () =>
            {
                JObject release = BaseRelease("v3.13.4");
                ((JArray)release["assets"]).Add(Asset("PCL-Harness.exe", GoodUrl, "sha256:" + new string('a', 64)));

                UpdateReleaseMetadata info = null;
                IsTrue(UpdateSecurity.TryParseRelease(release.ToString(), "PCL-Harness.exe", out info), "valid release accepted");
                IsTrue(info != null, "info populated");
                Eq("v3.13.4", info.TagName, "TagName");
                Eq("3.13.4", info.Version, "Version");
                Eq(GoodUrl, info.DownloadUrl, "DownloadUrl");
                Eq(new string('a', 64), info.Sha256, "Sha256");
                Eq("https://github.com/Badqf/PCL-Harness/releases/tag/v3.13.4", info.HtmlUrl, "HtmlUrl");
                Eq("release notes body", info.Body, "Body");
            });

            Check("B+: TryParseRelease keeps original TagName, strips V and lowercases digest", () =>
            {
                JObject release = BaseRelease("V3.13.4");
                ((JArray)release["assets"]).Add(Asset("PCL-Harness.exe", GoodUrl, "sha256:" + new string('B', 64)));
                UpdateReleaseMetadata info = null;
                IsTrue(UpdateSecurity.TryParseRelease(release.ToString(), "PCL-Harness.exe", out info), "V-prefixed release accepted");
                IsTrue(info != null, "info populated");
                Eq("V3.13.4", info.TagName, "TagName keeps the original tag");
                Eq("3.13.4", info.Version, "Version strips V");
                Eq(new string('b', 64), info.Sha256, "Sha256 lowercased");
            });

            Check("B2: TryParseRelease golden", () =>
            {
                JObject release = BaseRelease("v3.13.4");
                JArray assets = (JArray)release["assets"];
                UpdateReleaseMetadata info = null;

                assets.Add(Asset("PCL-Harness.exe", GoodUrl, "sha512:deadbeef"));
                IsTrue(UpdateSecurity.TryParseRelease(release.ToString(), "PCL-Harness.exe", out info), "release with sha512 digest accepted");
                IsTrue(info != null, "info populated for sha512 digest");
                Eq("3.13.4", info.Version, "Version with sha512 digest");
                Eq(GoodUrl, info.DownloadUrl, "DownloadUrl with sha512 digest");
                Eq("", info.Sha256, "sha512 digest yields empty Sha256");

                assets.Clear();
                assets.Add(Asset("PCL-Harness.exe", GoodUrl, null));
                info = null;
                IsTrue(UpdateSecurity.TryParseRelease(release.ToString(), "PCL-Harness.exe", out info), "release without digest accepted");
                IsTrue(info != null, "info populated for missing digest");
                Eq(GoodUrl, info.DownloadUrl, "DownloadUrl with missing digest");
                Eq("", info.Sha256, "missing digest yields empty Sha256");

                info = new UpdateReleaseMetadata();
                IsFalse(UpdateSecurity.TryParseRelease(BaseRelease("v3.13.4; calc").ToString(), "PCL-Harness.exe", out info), "injected tag_name rejected");
                IsTrue(info == null, "info null for injected tag_name");

                string[] unsafeUrls = new string[]
                {
                    "http://github.com/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe",
                    "https://evil.example/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe"
                };
                foreach (string unsafeUrl in unsafeUrls)
                {
                    JObject unsafeRelease = BaseRelease("v3.13.4");
                    ((JArray)unsafeRelease["assets"]).Add(Asset("PCL-Harness.exe", unsafeUrl, "sha256:" + new string('a', 64)));
                    info = null;
                    IsTrue(UpdateSecurity.TryParseRelease(unsafeRelease.ToString(), "PCL-Harness.exe", out info), "release accepted but asset URL unusable: " + unsafeUrl);
                    IsTrue(info != null, "info populated for unusable asset URL: " + unsafeUrl);
                    Eq("", info.DownloadUrl, "unsafe asset URL not exposed: " + unsafeUrl);
                    Eq("", info.Sha256, "unsafe asset URL yields empty Sha256: " + unsafeUrl);
                    Eq("3.13.4", info.Version, "Version retained: " + unsafeUrl);
                }

                info = new UpdateReleaseMetadata();
                IsFalse(UpdateSecurity.TryParseRelease("{not json", "PCL-Harness.exe", out info), "invalid JSON rejected");
                IsTrue(info == null, "info null for invalid JSON");

                info = new UpdateReleaseMetadata();
                IsFalse(UpdateSecurity.TryParseRelease(null, "PCL-Harness.exe", out info), "null JSON rejected");
                IsTrue(info == null, "info null for null JSON");

                info = new UpdateReleaseMetadata();
                IsFalse(UpdateSecurity.TryParseRelease("[]", "PCL-Harness.exe", out info), "JSON array rejected");
                IsTrue(info == null, "info null for JSON array");
            });

            Check("B+: TryParseRelease requires string tag_name and non-empty assetName", () =>
            {
                JObject release = BaseRelease("v3.13.4");
                ((JArray)release["assets"]).Add(Asset("PCL-Harness.exe", GoodUrl, "sha256:" + GoodSha));
                string json = release.ToString();
                UpdateReleaseMetadata info = null;

                IsFalse(UpdateSecurity.TryParseRelease(json, "", out info), "empty assetName rejected");
                IsTrue(info == null, "info null for empty assetName");
                info = null;
                IsFalse(UpdateSecurity.TryParseRelease(json, null, out info), "null assetName rejected");
                IsTrue(info == null, "info null for null assetName");

                JObject numericTag = BaseRelease("v3.13.4");
                numericTag["tag_name"] = 3134;
                info = new UpdateReleaseMetadata();
                IsFalse(UpdateSecurity.TryParseRelease(numericTag.ToString(), "PCL-Harness.exe", out info), "non-string tag_name rejected");
                IsTrue(info == null, "info null for non-string tag_name");

                JObject missingTag = BaseRelease("v3.13.4");
                missingTag.Remove("tag_name");
                info = new UpdateReleaseMetadata();
                IsFalse(UpdateSecurity.TryParseRelease(missingTag.ToString(), "PCL-Harness.exe", out info), "missing tag_name rejected");
                IsTrue(info == null, "info null for missing tag_name");

                JObject other = BaseRelease("v3.13.4");
                string otherUrl = "https://github.com/Badqf/PCL-Harness/releases/download/v3.13.4/Other.exe";
                ((JArray)other["assets"]).Add(Asset("PCL-Harness.exe", GoodUrl, "sha256:" + GoodSha));
                ((JArray)other["assets"]).Add(Asset("Other.exe", otherUrl, "sha256:" + GoodSha));
                info = null;
                IsTrue(UpdateSecurity.TryParseRelease(other.ToString(), "Other.exe", out info), "custom assetName accepted");
                IsTrue(info != null, "info populated for custom assetName");
                Eq(otherUrl, info.DownloadUrl, "asset selected by caller-supplied assetName");
                Eq(GoodSha, info.Sha256, "digest from the selected asset");
            });

            Check("B+: TryParseRelease optional fields, ordinal asset name, URL validation", () =>
            {
                JObject minimal = new JObject();
                minimal["tag_name"] = "v3.13.4";
                minimal["assets"] = new JArray();
                UpdateReleaseMetadata info = null;
                IsTrue(UpdateSecurity.TryParseRelease(minimal.ToString(), "PCL-Harness.exe", out info), "metadata without html_url/body accepted");
                IsTrue(info != null, "info populated for minimal metadata");
                Eq("", info.HtmlUrl, "missing html_url yields empty");
                Eq("", info.Body, "missing body yields empty");
                Eq("", info.DownloadUrl, "no matching asset yields empty DownloadUrl");
                Eq("", info.Sha256, "no matching asset yields empty Sha256");
                Eq("3.13.4", info.Version, "Version still parsed");

                JObject weird = BaseRelease("v3.13.4");
                weird["html_url"] = 42;
                weird["body"] = new JObject();
                info = null;
                IsTrue(UpdateSecurity.TryParseRelease(weird.ToString(), "PCL-Harness.exe", out info), "non-string html_url/body tolerated");
                IsTrue(info != null, "info populated for non-string html_url/body");
                Eq("", info.HtmlUrl, "non-string html_url yields empty");
                Eq("", info.Body, "non-string body yields empty");

                JObject caseOnly = BaseRelease("v3.13.4");
                ((JArray)caseOnly["assets"]).Add(Asset("pcl-harness.exe", GoodUrl, "sha256:" + GoodSha));
                info = null;
                IsTrue(UpdateSecurity.TryParseRelease(caseOnly.ToString(), "PCL-Harness.exe", out info), "release with only case-different asset name accepted");
                IsTrue(info != null, "info populated for case-different asset name");
                Eq("", info.DownloadUrl, "asset name comparison is ordinal");
                Eq("", info.Sha256, "case-different asset yields empty Sha256");

                string[] badUrls = new string[]
                {
                    "http://github.com/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe",
                    "https://evil.example/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe",
                    "https://github.com.evil.example/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe",
                    "https://github.com:8443/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe",
                    "https://user@github.com/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe",
                    "https://github.com/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe?raw=1",
                    "https://github.com/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe#frag",
                    "https://github.com/Other/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe",
                    "https://github.com/badqf/pcl-harness/releases/download/v3.13.4/PCL-Harness.exe",
                    "https://github.com/Badqf/PCL-Harness/releases/tag/v3.13.4/PCL-Harness.exe"
                };
                foreach (string badUrl in badUrls)
                {
                    JObject bad = BaseRelease("v3.13.4");
                    ((JArray)bad["assets"]).Add(Asset("PCL-Harness.exe", badUrl, "sha256:" + GoodSha));
                    info = new UpdateReleaseMetadata();
                    IsTrue(UpdateSecurity.TryParseRelease(bad.ToString(), "PCL-Harness.exe", out info), "release accepted despite unusable asset URL: " + badUrl);
                    IsTrue(info != null, "info populated despite unusable asset URL: " + badUrl);
                    Eq("", info.DownloadUrl, "unusable asset URL skipped: " + badUrl);
                    Eq("", info.Sha256, "unusable asset URL yields empty Sha256: " + badUrl);
                }

                JObject noisy = BaseRelease("v3.13.4");
                JArray noisyAssets = (JArray)noisy["assets"];
                noisyAssets.Add(JValue.CreateNull());
                noisyAssets.Add(new JValue("not-an-object"));
                noisyAssets.Add(new JValue(42));
                JObject noUrl = new JObject();
                noUrl["name"] = "PCL-Harness.exe";
                noisyAssets.Add(noUrl);
                noisyAssets.Add(Asset("PCL-Harness.exe", GoodUrl, "sha256:" + GoodSha));
                info = new UpdateReleaseMetadata();
                bool noisyOk;
                try
                {
                    noisyOk = UpdateSecurity.TryParseRelease(noisy.ToString(), "PCL-Harness.exe", out info);
                }
                catch (Exception ex)
                {
                    throw new Exception("TryParseRelease threw on malformed asset entries: " + ex.GetType().Name);
                }
                if (noisyOk)
                {
                    IsTrue(info != null, "info populated for accepted noisy release");
                    Eq(GoodUrl, info.DownloadUrl, "valid asset found after malformed entries");
                    Eq(GoodSha, info.Sha256, "digest taken from the valid asset");
                }
                else
                {
                    IsTrue(info == null, "info null when noisy release rejected");
                }
            });

            Check("B+: TryParseRelease picks the first name-matching asset with a legal URL (digest ignored)", () =>
            {
                JObject release = BaseRelease("v3.13.4");
                JArray assets = (JArray)release["assets"];
                string secondUrl = "https://github.com/Badqf/PCL-Harness/releases/download/v3.13.5/PCL-Harness.exe";
                assets.Add(Asset("PCL-Harness.exe", "http://github.com/Badqf/PCL-Harness/releases/download/v3.13.4/bad.exe", "sha256:" + GoodSha));
                assets.Add(Asset("PCL-Harness.exe", GoodUrl, "sha512:deadbeef"));
                assets.Add(Asset("PCL-Harness.exe", secondUrl, "sha256:" + GoodSha));
                UpdateReleaseMetadata info = null;
                IsTrue(UpdateSecurity.TryParseRelease(release.ToString(), "PCL-Harness.exe", out info), "release accepted");
                IsTrue(info != null, "info populated");
                Eq(GoodUrl, info.DownloadUrl, "first name-matching asset with a legal URL wins");
                Eq("", info.Sha256, "Sha256 comes only from the chosen asset; bad digest is not skipped");
            });

            Check("C1: BuildUpdateApiUrls golden", () =>
            {
                IReadOnlyList<string> off = UpdateSecurity.BuildUpdateApiUrls(false, "http://127.0.0.1:8080/release.json");
                EqInt(1, off.Count, "debug disabled: only official API");
                Eq(OfficialApi, off[0], "debug disabled: official API");

                IReadOnlyList<string> on = UpdateSecurity.BuildUpdateApiUrls(true, "http://127.0.0.1:8080/release.json");
                EqInt(2, on.Count, "debug enabled: debug URL + official API");
                Eq("http://127.0.0.1:8080/release.json", on[0], "debug URL first");
                Eq(OfficialApi, on[1], "official API second");
            });

            Check("C+: BuildUpdateApiUrls ignores unusable debug URLs and never adds mirrors", () =>
            {
                string[] ignored = new string[]
                {
                    null, "", "   ", "/release.json", "release.json", "file:///C:/release.json",
                    "ftp://example.com/release.json", "javascript:alert(1)", "mailto:test@example.com"
                };
                foreach (string debugUrl in ignored)
                {
                    IReadOnlyList<string> urls = UpdateSecurity.BuildUpdateApiUrls(true, debugUrl);
                    EqInt(1, urls.Count, "only official API for debugUrl=" + Show(debugUrl));
                    Eq(OfficialApi, urls[0], "official API for debugUrl=" + Show(debugUrl));
                }

                IReadOnlyList<string> https = UpdateSecurity.BuildUpdateApiUrls(true, "https://127.0.0.1:8443/release.json");
                EqInt(2, https.Count, "https debug URL accepted");
                Eq("https://127.0.0.1:8443/release.json", https[0], "https debug URL kept verbatim");
                Eq(OfficialApi, https[1], "official API last");
                foreach (string u in https)
                {
                    IsFalse(u.IndexOf("ghfast", StringComparison.OrdinalIgnoreCase) >= 0, "no ghfast mirror in API list: " + u);
                    IsFalse(u.IndexOf("gh-proxy", StringComparison.OrdinalIgnoreCase) >= 0, "no gh-proxy mirror in API list: " + u);
                    IsFalse(u.IndexOf("ghproxy", StringComparison.OrdinalIgnoreCase) >= 0, "no ghproxy mirror in API list: " + u);
                }

                IReadOnlyList<string> disabled = UpdateSecurity.BuildUpdateApiUrls(false, "https://example.com/release.json");
                EqInt(1, disabled.Count, "debug flag false ignores the debug URL");
                Eq(OfficialApi, disabled[0], "debug flag false yields official API only");

                IReadOnlyList<string> dup = UpdateSecurity.BuildUpdateApiUrls(true, OfficialApi);
                EqInt(1, dup.Count, "debug URL identical to official is not duplicated");
                Eq(OfficialApi, dup[0], "deduplicated official API");
            });

            Check("D1: BuildDownloadUrls golden", () =>
            {
                IReadOnlyList<string> urls = UpdateSecurity.BuildDownloadUrls(GoodUrl, "https://ghfast.top/", "https://gh-proxy.com/");
                EqInt(3, urls.Count, "three download URLs");
                Eq(GoodUrl, urls[0], "official URL first");
                Eq("https://ghfast.top/" + GoodUrl, urls[1], "ghfast URL second");
                Eq("https://gh-proxy.com/" + GoodUrl, urls[2], "ghproxy URL third");

                IReadOnlyList<string> js = UpdateSecurity.BuildDownloadUrls("javascript:alert(1)", "https://ghfast.top/", "https://gh-proxy.com/");
                EqInt(0, js.Count, "javascript URL rejected");
            });

            Check("D+: BuildDownloadUrls prefixes and validation", () =>
            {
                IReadOnlyList<string> plain = UpdateSecurity.BuildDownloadUrls(GoodUrl, null, null);
                EqInt(1, plain.Count, "no prefixes: official only");
                Eq(GoodUrl, plain[0], "official URL kept");

                IReadOnlyList<string> blank = UpdateSecurity.BuildDownloadUrls(GoodUrl, "", "   ");
                EqInt(1, blank.Count, "blank prefixes ignored");
                Eq(GoodUrl, blank[0], "official URL kept with blank prefixes");

                IReadOnlyList<string> fast = UpdateSecurity.BuildDownloadUrls(GoodUrl, "https://ghfast.top/", "");
                EqInt(2, fast.Count, "ghfast only: two URLs");
                Eq(GoodUrl, fast[0], "official before ghfast");
                Eq("https://ghfast.top/" + GoodUrl, fast[1], "ghfast only second");

                IReadOnlyList<string> proxy = UpdateSecurity.BuildDownloadUrls(GoodUrl, null, "https://gh-proxy.com/");
                EqInt(2, proxy.Count, "ghproxy only: two URLs");
                Eq(GoodUrl, proxy[0], "official before ghproxy");
                Eq("https://gh-proxy.com/" + GoodUrl, proxy[1], "ghproxy only second");

                IReadOnlyList<string> rawJoin = UpdateSecurity.BuildDownloadUrls(GoodUrl, "https://ghfast.top", "https://gh-proxy.com");
                EqInt(3, rawJoin.Count, "prefixes without trailing slash still appended");
                Eq("https://ghfast.top" + GoodUrl, rawJoin[1], "ghfast prefix concatenated verbatim");
                Eq("https://gh-proxy.com" + GoodUrl, rawJoin[2], "ghproxy prefix concatenated verbatim");

                string[] rejected = new string[]
                {
                    null, "", "javascript:alert(1)",
                    "http://github.com/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe",
                    "https://evil.example/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe",
                    "https://github.com/Other/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe",
                    GoodUrl + "?x=1",
                    GoodUrl + "#frag",
                    "https://user@github.com/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe",
                    "https://github.com:8443/Badqf/PCL-Harness/releases/download/v3.13.4/PCL-Harness.exe"
                };
                foreach (string bad in rejected)
                {
                    IReadOnlyList<string> none = UpdateSecurity.BuildDownloadUrls(bad, "https://ghfast.top/", "https://gh-proxy.com/");
                    EqInt(0, none.Count, "rejected downloadUrl: " + Show(bad));
                }
            });

            Check("E1: FileMatchesSha256 golden", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "pcl-update-security-driver-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string abc = Path.Combine(dir, "abc.bin");
                    File.WriteAllBytes(abc, Encoding.ASCII.GetBytes("abc"));
                    IsTrue(UpdateSecurity.FileMatchesSha256(abc, GoodSha), "ASCII abc matches the known sha256");
                    IsTrue(UpdateSecurity.FileMatchesSha256(abc, GoodSha.ToUpperInvariant()), "uppercase expected hash matches");
                    IsTrue(UpdateSecurity.FileMatchesSha256(abc, GoodSha.Substring(0, 32).ToUpperInvariant() + GoodSha.Substring(32)), "mixed-case expected hash matches");
                    string changed = GoodSha.Substring(0, 63) + (GoodSha[63] == 'd' ? "e" : "d");
                    IsFalse(UpdateSecurity.FileMatchesSha256(abc, changed), "expected hash with one changed nibble fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256(Path.Combine(dir, "missing.bin"), GoodSha), "missing file fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256(abc, "sha256:" + GoodSha), "sha256-prefixed expected hash fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256(abc, GoodSha.Substring(0, 63)), "63-char expected hash fails");
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });

            Check("E+: FileMatchesSha256 input validation and empty file", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "pcl-update-security-driver-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string empty = Path.Combine(dir, "empty.bin");
                    File.WriteAllBytes(empty, new byte[0]);
                    string emptySha = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
                    IsTrue(UpdateSecurity.FileMatchesSha256(empty, emptySha), "empty file matches the known empty sha256");

                    string abc = Path.Combine(dir, "abc.bin");
                    File.WriteAllBytes(abc, Encoding.ASCII.GetBytes("abc"));
                    IsFalse(UpdateSecurity.FileMatchesSha256(abc, GoodSha + " "), "trailing space in expected hash fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256(abc, " " + GoodSha), "leading space in expected hash fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256(abc, GoodSha + "0"), "65-char expected hash fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256(abc, new string('g', 64)), "non-hex expected hash fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256(abc, null), "null expected hash fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256(abc, ""), "empty expected hash fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256(null, GoodSha), "null path fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256("", GoodSha), "empty path fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256(dir, emptySha), "directory path fails");
                    IsFalse(UpdateSecurity.FileMatchesSha256(Path.Combine(dir, "missing.bin"), GoodSha), "missing path fails");
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });

            Check("F1: IsStagedUpdaterFileName accepts valid staged updater names and rejects others", () =>
            {
                IsTrue(UpdateSecurity.IsStagedUpdaterFileName("PCL-Harness-3.14.0.exe"), "standard 3-part name accepted");
                IsTrue(UpdateSecurity.IsStagedUpdaterFileName("PCL-Harness-3.14.0.1.exe"), "4-part name accepted");
                IsTrue(UpdateSecurity.IsStagedUpdaterFileName("pcl-harness-12345.0.1.exe"), "case-insensitive 5-digit name accepted");

                string[] bad = new string[]
                {
                    null, "", " ", "PCL-Harness.exe", "PCL-Harness-3.14.exe",
                    "PCL-Harness-3.14.0-beta.exe", "PCL-Harness-custom.exe", "Applied.txt",
                    "..\\PCL-Harness-3.14.0.exe", "sub\\PCL-Harness-3.14.0.exe",
                    "sub/PCL-Harness-3.14.0.exe", "C:\\Temp\\PCL-Harness-3.14.0.exe"
                };
                foreach (string name in bad)
                {
                    IsFalse(UpdateSecurity.IsStagedUpdaterFileName(name), "rejected name: " + Show(name));
                }
            });

            Check("F2: CleanupStagedUpdaterFiles deletes only staged updater exes and preserves excluded and unrelated files", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "pcl-us-clean-" + Guid.NewGuid().ToString("N"));
                string subDir = Path.Combine(dir, "sub");
                Directory.CreateDirectory(subDir);
                try
                {
                    string stale1 = Path.Combine(dir, "PCL-Harness-3.14.0.exe");
                    string stale2 = Path.Combine(dir, "PCL-Harness-3.13.6.1.exe");
                    string excluded = Path.Combine(dir, "PCL-Harness-3.14.1.exe");
                    string applied = Path.Combine(dir, "Applied.txt");
                    string failed = Path.Combine(dir, "failed.txt");
                    string other = Path.Combine(dir, "other.exe");
                    string custom = Path.Combine(dir, "PCL-Harness-custom.exe");
                    string nested = Path.Combine(subDir, "PCL-Harness-3.14.0.exe");

                    File.WriteAllText(stale1, "1");
                    File.WriteAllText(stale2, "2");
                    File.WriteAllText(excluded, "3");
                    File.WriteAllText(applied, "3.13.6");
                    File.WriteAllText(failed, "err");
                    File.WriteAllText(other, "4");
                    File.WriteAllText(custom, "5");
                    File.WriteAllText(nested, "6");

                    int deleted = UpdateSecurity.CleanupStagedUpdaterFiles(dir, excluded);
                    EqInt(2, deleted, "deleted count matches non-excluded top-level staged exes");
                    IsFalse(File.Exists(stale1), "stale1 deleted");
                    IsFalse(File.Exists(stale2), "stale2 deleted");
                    IsTrue(File.Exists(excluded), "excluded staged exe preserved");
                    IsTrue(File.Exists(applied), "Applied.txt preserved");
                    IsTrue(File.Exists(failed), "failed.txt preserved");
                    IsTrue(File.Exists(other), "other.exe preserved");
                    IsTrue(File.Exists(custom), "PCL-Harness-custom.exe preserved");
                    IsTrue(File.Exists(nested), "nested staged exe preserved");
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });

            Check("F3: CleanupStagedUpdaterFiles handles missing/invalid paths and locked files without throwing", () =>
            {
                EqInt(0, UpdateSecurity.CleanupStagedUpdaterFiles(null), "null dir returns 0");
                EqInt(0, UpdateSecurity.CleanupStagedUpdaterFiles(""), "empty dir returns 0");
                EqInt(0, UpdateSecurity.CleanupStagedUpdaterFiles("   "), "whitespace dir returns 0");

                string missingDir = Path.Combine(Path.GetTempPath(), "pcl-us-missing-" + Guid.NewGuid().ToString("N"));
                EqInt(0, UpdateSecurity.CleanupStagedUpdaterFiles(missingDir), "missing dir returns 0");
                IsFalse(Directory.Exists(missingDir), "missing dir was not created");

                string dir = Path.Combine(Path.GetTempPath(), "pcl-us-lock-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string lockedPath = Path.Combine(dir, "PCL-Harness-3.14.0.exe");
                    string unlockedPath = Path.Combine(dir, "PCL-Harness-3.13.6.exe");
                    File.WriteAllText(lockedPath, "locked");
                    File.WriteAllText(unlockedPath, "unlocked");

                    using (var fs = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        int deleted = UpdateSecurity.CleanupStagedUpdaterFiles(dir);
                        EqInt(1, deleted, "only unlocked staged exe deleted");
                        IsFalse(File.Exists(unlockedPath), "unlocked sibling deleted");
                        IsTrue(File.Exists(lockedPath), "locked file preserved");
                    }
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });

            Check("F4: Regression guard - BuildSelfDeletePowerShellArguments removed from UpdateSecurity", () =>
            {
                IsTrue(typeof(UpdateSecurity).GetMethod("BuildSelfDeletePowerShellArguments") == null, "BuildSelfDeletePowerShellArguments no longer exists");
            });

            Check("G1: ReplaceExecutableFile overwrites normally and leaves no staging artifacts", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "pcl-us-rep1-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string src = Path.Combine(dir, "new.exe");
                    string dst = Path.Combine(dir, "PCL Harness.exe");
                    File.WriteAllText(src, "NEW-BINARY-V2");
                    File.WriteAllText(dst, "OLD-BINARY-V1");

                    UpdateSecurity.ReplaceExecutableFile(src, dst, 3, 10);
                    Eq("NEW-BINARY-V2", File.ReadAllText(dst), "target updated to new content");
                    IsFalse(File.Exists(dst + ".update.new"), "no .update.new left behind");
                    IsFalse(File.Exists(dst + ".update.old"), "no .update.old left behind");
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });

            Check("G2: ReplaceExecutableFile clears ReadOnly attribute on target and overwrites", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "pcl-us-rep2-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string src = Path.Combine(dir, "new.exe");
                    string dst = Path.Combine(dir, "PCL Harness.exe");
                    File.WriteAllText(src, "NEW-CONTENT");
                    File.WriteAllText(dst, "OLD-RO");
                    File.SetAttributes(dst, File.GetAttributes(dst) | FileAttributes.ReadOnly);

                    UpdateSecurity.ReplaceExecutableFile(src, dst, 3, 10);
                    Eq("NEW-CONTENT", File.ReadAllText(dst), "ReadOnly target overwritten");
                    IsFalse((File.GetAttributes(dst) & FileAttributes.ReadOnly) != 0, "ReadOnly flag cleared");
                }
                finally
                {
                    try
                    {
                        string dst = Path.Combine(dir, "PCL Harness.exe");
                        if (File.Exists(dst)) File.SetAttributes(dst, FileAttributes.Normal);
                        Directory.Delete(dir, true);
                    }
                    catch { }
                }
            });

            Check("G3: ReplaceExecutableFile succeeds via Rename-Swap when target is held with FileShare.Read | FileShare.Delete", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "pcl-us-rep3-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string src = Path.Combine(dir, "new.exe");
                    string dst = Path.Combine(dir, "PCL Harness.exe");
                    File.WriteAllText(src, "SWAPPED-NEW");
                    File.WriteAllText(dst, "LOCKED-OLD");

                    using (var fs = new FileStream(dst, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    {
                        UpdateSecurity.ReplaceExecutableFile(src, dst, 3, 10);
                        Eq("SWAPPED-NEW", File.ReadAllText(dst), "target replaced while old image handle stayed open");
                        byte[] oldBuf = new byte[10];
                        int readCount = fs.Read(oldBuf, 0, oldBuf.Length);
                        Eq("LOCKED-OLD", Encoding.ASCII.GetString(oldBuf, 0, readCount), "old handle still points to LOCKED-OLD (proves rename-swap, not in-place copy)");
                    }

                    UpdateSecurity.CleanupStagedReplaceArtifacts(dst);
                    IsFalse(File.Exists(dst + ".update.old"), ".update.old cleaned or already unlinked after handle release");
                    Eq("SWAPPED-NEW", File.ReadAllText(dst), "updated target preserved after cleanup");
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });

            Check("G4: ReplaceExecutableFile preserves InnerException and HResult when target is exclusively locked", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "pcl-us-rep4-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string src = Path.Combine(dir, "new.exe");
                    string dst = Path.Combine(dir, "PCL Harness.exe");
                    File.WriteAllText(src, "NEW");
                    File.WriteAllText(dst, "OLD");

                    using (var fs = new FileStream(dst, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        IOException caught = null;
                        try
                        {
                            UpdateSecurity.ReplaceExecutableFile(src, dst, 2, 10);
                        }
                        catch (IOException ex)
                        {
                            caught = ex;
                        }
                        IsTrue(caught != null, "IOException thrown on exclusive lock");
                        IsTrue(caught.InnerException != null, "InnerException preserved");
                        IsTrue(caught.Message.IndexOf("HResult=0x", StringComparison.Ordinal) >= 0, "Message includes HResult hex code");
                    }
                    Eq("OLD", File.ReadAllText(dst), "original target intact after failed replacement");
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });

            Check("G5: ReplaceExecutableFile fails fast with FileNotFoundException when source is missing", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "pcl-us-rep5-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string src = Path.Combine(dir, "missing.exe");
                    string dst = Path.Combine(dir, "PCL Harness.exe");
                    File.WriteAllText(dst, "KEEP");

                    bool threwNotFound = false;
                    try
                    {
                        UpdateSecurity.ReplaceExecutableFile(src, dst, 3, 10);
                    }
                    catch (FileNotFoundException)
                    {
                        threwNotFound = true;
                    }
                    IsTrue(threwNotFound, "FileNotFoundException thrown for missing source");
                    Eq("KEEP", File.ReadAllText(dst), "target untouched when source missing");
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });

            Check("G6: CleanupStagedReplaceArtifacts removes only matching staging/backup files", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "pcl-us-rep6-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string exe = Path.Combine(dir, "PCL Harness.exe");
                    string aNew = exe + ".update.new";
                    string aOld = exe + ".update.old";
                    string aGuidOld = exe + ".update.0123abcd.old";
                    string keepLog = exe + ".update.log";
                    string keepOther = Path.Combine(dir, "Other.exe.update.old");
                    string keepBad = exe + ".update.notes.txt";

                    File.WriteAllText(exe, "EXE");
                    File.WriteAllText(aNew, "1");
                    File.WriteAllText(aOld, "2");
                    File.WriteAllText(aGuidOld, "3");
                    File.WriteAllText(keepLog, "log");
                    File.WriteAllText(keepOther, "other");
                    File.WriteAllText(keepBad, "notes");

                    int cleaned = UpdateSecurity.CleanupStagedReplaceArtifacts(exe);
                    EqInt(3, cleaned, "cleaned exact 3 matching artifacts");
                    IsFalse(File.Exists(aNew), ".update.new removed");
                    IsFalse(File.Exists(aOld), ".update.old removed");
                    IsFalse(File.Exists(aGuidOld), ".update.<8hex>.old removed");
                    IsTrue(File.Exists(exe), "target exe preserved");
                    IsTrue(File.Exists(keepLog), ".update.log preserved");
                    IsTrue(File.Exists(keepOther), "other exe backup preserved");
                    IsTrue(File.Exists(keepBad), "non-matching suffix preserved");
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });

            Console.WriteLine();
            Console.WriteLine("Passed: " + _passed + ", Failed: " + _failed);
            return _failed == 0 ? 0 : 1;
        }

        private static JObject BaseRelease(string tagName)
        {
            JObject root = new JObject();
            root["tag_name"] = tagName;
            root["html_url"] = "https://github.com/Badqf/PCL-Harness/releases/tag/v3.13.4";
            root["body"] = "release notes body";
            root["assets"] = new JArray();
            return root;
        }

        private static JObject Asset(string name, string url, string digest)
        {
            JObject asset = new JObject();
            asset["name"] = name;
            asset["browser_download_url"] = url;
            if (digest != null) { asset["digest"] = digest; }
            return asset;
        }

        private static void Check(string name, Action body)
        {
            try
            {
                body();
                _passed++;
                Console.WriteLine("PASS  " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("FAIL  " + name);
                Console.WriteLine("      " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void IsTrue(bool condition, string what)
        {
            if (!condition) { throw new Exception("expected true: " + what); }
        }

        private static void IsFalse(bool condition, string what)
        {
            if (condition) { throw new Exception("expected false: " + what); }
        }

        private static void Eq(string expected, string actual, string what)
        {
            if (!string.Equals(expected, actual, StringComparison.Ordinal))
            {
                throw new Exception("mismatch: " + what + " | expected=[" + expected + "] actual=[" + actual + "]");
            }
        }

        private static void EqInt(int expected, int actual, string what)
        {
            if (expected != actual)
            {
                throw new Exception("mismatch: " + what + " | expected=" + expected + " actual=" + actual);
            }
        }

        private static void ThrowsArgumentException(Action action, string what)
        {
            try
            {
                action();
            }
            catch (ArgumentException)
            {
                return;
            }
            catch (Exception ex)
            {
                throw new Exception("expected ArgumentException but got " + ex.GetType().Name + ": " + what);
            }
            throw new Exception("expected ArgumentException but nothing was thrown: " + what);
        }

        private static string Show(string value)
        {
            if (value == null) { return "<null>"; }
            return "[" + value.Replace("\r", "\\r").Replace("\n", "\\n") + "]";
        }
    }
}
'@

$exitCode = 0
$workDir = $null

function Invoke-NativeCapture {
    param([string]$FilePath, [string[]]$Arguments)
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = @(& $FilePath @Arguments 2>&1 | ForEach-Object { $_.ToString() })
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $prev
    }
    return [pscustomobject]@{ ExitCode = $code; Output = $lines }
}

try {
    if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
        throw ("source file not found: " + $sourcePath)
    }

    $cscPath = Join-Path $env:USERPROFILE 'roslyn\tasks\csc.exe'
    if (-not (Test-Path -LiteralPath $cscPath -PathType Leaf)) {
        $cmd = Get-Command 'csc.exe' -ErrorAction SilentlyContinue
        if ($null -ne $cmd) { $cscPath = $cmd.Source }
    }
    if (-not (Test-Path -LiteralPath $cscPath -PathType Leaf)) {
        throw 'csc.exe not found (looked at %USERPROFILE%\roslyn\tasks\csc.exe and PATH)'
    }

    # Pick reference assemblies: prefer the folder containing System.Runtime.dll / netstandard.dll.
    $refDir = $null
    $fwRoot = Join-Path $env:USERPROFILE 'dotnet-fwreal'
    if (Test-Path -LiteralPath $fwRoot -PathType Container) {
        $scored = @()
        foreach ($m in @(Get-ChildItem -LiteralPath $fwRoot -Recurse -Filter 'mscorlib.dll' -File -ErrorAction SilentlyContinue)) {
            $dir = $m.DirectoryName
            if (Test-Path -LiteralPath (Join-Path $dir 'System.dll') -PathType Leaf) {
                $score = 0
                if (Test-Path -LiteralPath (Join-Path $dir 'System.Runtime.dll') -PathType Leaf) { $score += 2 }
                if (Test-Path -LiteralPath (Join-Path $dir 'netstandard.dll') -PathType Leaf) { $score += 1 }
                $scored += [pscustomobject]@{ Dir = $dir; Score = $score; SortKey = $dir }
            }
        }
        if ($scored.Count -gt 0) {
            $best = $scored | Sort-Object -Property @{ Expression = { $_.Score }; Descending = $true }, @{ Expression = { $_.SortKey }; Descending = $true } | Select-Object -First 1
            $refDir = $best.Dir
        }
    }
    if ($null -eq $refDir) {
        throw ('no usable .NET Framework reference assemblies found under: ' + $fwRoot)
    }

    # Reference a fixed, explicit list of managed framework assemblies from the reference
    # directory. Never pass every *.dll in that folder: it also contains native DLLs
    # (for example wpfgfx_v0400.dll), which make csc fail with CS0009 / CS1509.
    $requiredRefs = @('mscorlib.dll', 'System.dll', 'System.Core.dll')
    $optionalRefs = @(
        'System.Xml.dll', 'System.Xml.Linq.dll', 'System.Numerics.dll', 'System.Data.dll',
        'System.Runtime.dll', 'System.Runtime.Serialization.dll', 'System.ComponentModel.DataAnnotations.dll',
        'System.Drawing.dll', 'netstandard.dll'
    )
    $refDlls = @{}
    foreach ($refName in @($requiredRefs + $optionalRefs)) {
        $key = $refName.ToLowerInvariant()
        if ($refDlls.ContainsKey($key)) { continue }
        $resolvedRef = $null
        foreach ($candidateDir in @($refDir, (Join-Path $refDir 'Facades'))) {
            $candidatePath = Join-Path $candidateDir $refName
            if (Test-Path -LiteralPath $candidatePath -PathType Leaf) { $resolvedRef = $candidatePath; break }
        }
        if ($null -ne $resolvedRef) {
            $refDlls[$key] = $resolvedRef
        } elseif ($requiredRefs -contains $refName) {
            throw ($refName + ' not found in reference directory: ' + $refDir)
        }
    }
    # Newtonsoft.Json is already a dependency of the real source; reuse the repository copy.
    $newtonsoftSource = $null
    foreach ($candidate in @(
        (Join-Path $repoRoot 'Plain Craft Launcher 2\Resources\Newtonsoft.Json.dll'),
        (Join-Path $repoRoot 'PCLCS\bin\Newtonsoft.Json.dll')
    )) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { $newtonsoftSource = $candidate; break }
    }
    if ($null -eq $newtonsoftSource) {
        throw 'Newtonsoft.Json.dll not found in the repository (Resources or PCLCS\bin)'
    }

    $workDir = Join-Path ([System.IO.Path]::GetTempPath()) ('pcl-update-security-tests-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null

    $newtonsoftLocal = Join-Path $workDir 'Newtonsoft.Json.dll'
    Copy-Item -LiteralPath $newtonsoftSource -Destination $newtonsoftLocal -Force

    $driverPath = Join-Path $workDir 'UpdateSecurityContractDriver.cs'
    $exePath = Join-Path $workDir 'UpdateSecurityContractTests.exe'
    [System.IO.File]::WriteAllText($driverPath, $driverCode, (New-Object System.Text.UTF8Encoding($false)))

    $cscArgs = @('-nologo', '-noconfig', '-nostdlib+', '-target:exe', ('-out:' + $exePath), '-langversion:latest', '-nullable:enable', ('-r:' + $newtonsoftLocal))
    foreach ($refKey in @($refDlls.Keys | Sort-Object)) {
        $cscArgs += ('-r:' + $refDlls[$refKey])
    }
    $cscArgs += $sourcePath
    $cscArgs += $driverPath

    $compile = Invoke-NativeCapture -FilePath $cscPath -Arguments $cscArgs
    foreach ($line in $compile.Output) { Write-Host $line }
    if ($compile.ExitCode -ne 0) {
        throw ('csc compile failed with exit code ' + $compile.ExitCode)
    }

    $run = Invoke-NativeCapture -FilePath $exePath -Arguments @()
    foreach ($line in $run.Output) { Write-Host $line }
    if ($run.ExitCode -ne 0) {
        Write-Host ('[update-security-tests] FAILED (driver exit code ' + $run.ExitCode + ')') -ForegroundColor Red
        $exitCode = 1
    } else {
        Write-Host '[update-security-tests] ALL PASS' -ForegroundColor Green
    }
} catch {
    Write-Host ('[update-security-tests] FAIL: ' + $_.Exception.Message) -ForegroundColor Red
    $exitCode = 1
} finally {
    if ($null -ne $workDir -and (Test-Path -LiteralPath $workDir)) {
        try { Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction Stop } catch { }
    }
}
exit $exitCode
