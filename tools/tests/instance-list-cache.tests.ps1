# Version list cache, lazy JsonVersion, Error recovery, and WriteIniBatch regression tests.
# Compiles a small C# driver using the local Roslyn csc + .NET Framework 4.8 reference set,
# loads the real built production assemblies via reflection, runs isolated tests in %TEMP%,
# and exits 0 only when every assertion passes.
# Usage: powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\tests\instance-list-cache.tests.ps1

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$exePath = Join-Path $repoRoot 'Plain Craft Launcher 2\bin\PCL Harness.exe'
$jsonDll = Join-Path $repoRoot 'Plain Craft Launcher 2\Resources\Newtonsoft.Json.dll'
$coreDll = Join-Path $repoRoot 'MeloongCore\Wpf\bin\MeloongCore.dll'
$pclcsDll = Join-Path $repoRoot 'PCLCS\bin\PCLCS.dll'

$missing = @()
foreach ($req in @($exePath, $jsonDll, $coreDll, $pclcsDll)) {
    if (-not (Test-Path -LiteralPath $req -PathType Leaf)) { $missing += $req }
}
if ($missing.Count -gt 0) {
    foreach ($m in $missing) {
        Write-Host ('[instance-list-cache-tests] missing required build output: ' + $m) -ForegroundColor Red
    }
    exit 1
}

$cscPath = Join-Path $env:USERPROFILE 'roslyn\tasks\csc.exe'
$refDir = Join-Path $env:USERPROFILE 'dotnet-fwreal\.NETFramework\v4.8'
if (-not (Test-Path -LiteralPath $cscPath -PathType Leaf)) {
    Write-Host ('[instance-list-cache-tests] missing Roslyn csc: ' + $cscPath) -ForegroundColor Red
    exit 1
}
if (-not (Test-Path -LiteralPath $refDir -PathType Container)) {
    Write-Host ('[instance-list-cache-tests] missing .NET Framework 4.8 ref dir: ' + $refDir) -ForegroundColor Red
    exit 1
}

$driverCode = @'
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

namespace PclInstanceListCacheTests
{
    internal sealed class InstSnap
    {
        public string Name = "";
        public string Card = "";
        public string State = "";
        public string DisplayType = "";
        public string Info = "";
        public string Logo = "";
        public string VanillaName = "";
        public string Fabric = "";
        public string Quilt = "";
        public string ReleaseTime = "";
        public string ModLoaderKeys = "";
        public string DisplayName = "";
        public bool IsStar;
        public bool IsLoaded;
        public bool Reliable;
    }

    internal sealed class RunSnap
    {
        public List<InstSnap> Insts = new List<InstSnap>();
        public string Log = "";
        public string PclIni = "";
        public string Error = "";
        public bool ForceAfter;
    }

    internal static class Program
    {
        private const string MsgWarmHit = "\u4f7f\u7528\u7248\u672c\u52a0\u8f7d\u7f13\u5b58";
        private const string MsgIncr = "\u7248\u672c\u5217\u8868\u589e\u91cf\u52a0\u8f7d";
        private const string MsgFullReload = "\u6587\u4ef6\u5939\u5217\u8868\u53d8\u66f4\uff0c\u91cd\u8f7d\u6240\u6709\u7248\u672c";
        private const string MsgIgnoreCleanup = "\u6e05\u7406\u6b8b\u7559\u7684\u5ffd\u7565\u9879\u76ee";
        private const string MsgIgnoreSkip = "\u8df3\u8fc7\u8981\u6c42\u5ffd\u7565\u7684\u9879\u76ee";
        private const string TextRelease = "\u6b63\u5f0f\u7248";

        private static Assembly _asm;
        private static Type _modMc;
        private static Type _modBase;
        private static Type _mcInstType;
        private static object _loader;
        private static FieldInfo _inputField;
        private static FieldInfo _threadField;
        private static FieldInfo _listField;
        private static FieldInfo _forceField;
        private static FieldInfo _firstField;
        private static FieldInfo _iniCacheField;
        private static MethodInfo _initMc;
        private static MethodInfo _writeIni;
        private static MethodInfo _writeIniBatch;
        private static MethodInfo _readIni;
        private static string _fixRoot;
        private static string _logRoot;

        private static int _passed;
        private static int _failed;

        private static object GetMember(object o, string name)
        {
            if (o == null) return null;
            Type t = o.GetType();
            PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p != null) return p.GetValue(o, null);
            FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return f != null ? f.GetValue(o) : null;
        }

        private static string S(object o) { return o == null ? "" : o.ToString(); }

        private static void Check(string label, bool cond, string detail)
        {
            if (cond)
            {
                _passed++;
                Console.WriteLine("  PASS " + label + (string.IsNullOrEmpty(detail) ? "" : ": " + detail));
            }
            else
            {
                _failed++;
                Console.WriteLine("  FAIL " + label + (string.IsNullOrEmpty(detail) ? "" : ": " + detail));
            }
        }

        private static void ClearIniCache()
        {
            object dict = _iniCacheField.GetValue(null);
            dict.GetType().GetMethod("Clear").Invoke(dict, null);
        }

        private static bool IniCacheContains(string path)
        {
            object dict = _iniCacheField.GetValue(null);
            return (bool)dict.GetType().GetMethod("ContainsKey").Invoke(dict, new object[] { path });
        }

        private static string ReadLog()
        {
            string f = Path.Combine(_logRoot, "Log1.txt");
            if (!File.Exists(f)) return "";
            try
            {
                using (FileStream fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                {
                    return sr.ReadToEnd();
                }
            }
            catch
            {
                return "";
            }
        }

        private static string IniFromText(string text, string key)
        {
            if (text == null) return null;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                int idx = line.IndexOf(':');
                if (idx < 0) continue;
                if (line.Substring(0, idx) == key) return line.Substring(idx + 1);
            }
            return null;
        }

        private static string IniGet(string rootDir, string key)
        {
            string f = Path.Combine(rootDir, "PCL.ini");
            return File.Exists(f) ? IniFromText(File.ReadAllText(f, Encoding.UTF8), key) : null;
        }

        private static string SetupGet(string rootDir, string ver, string key)
        {
            string f = Path.Combine(rootDir, "versions", ver, "PCL", "Setup.ini");
            return File.Exists(f) ? IniFromText(File.ReadAllText(f, Encoding.UTF8), key) : null;
        }

        private static void SetIni(string file, string key, string val)
        {
            _writeIni.Invoke(null, new object[] { file, key, val });
        }

        private static void SetPcl(string rootDir, string key, string val)
        {
            SetIni(Path.Combine(rootDir, "PCL.ini"), key, val);
        }

        private static void SetSetup(string rootDir, string ver, string key, string val)
        {
            SetIni(Path.Combine(rootDir, "versions", ver, "PCL", "Setup.ini"), key, val);
        }

        private static void WriteRawSetup(string rootDir, string ver, params string[] kv)
        {
            string d = Path.Combine(rootDir, "versions", ver, "PCL");
            Directory.CreateDirectory(d);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i + 1 < kv.Length; i += 2)
            {
                sb.Append(kv[i]).Append(':').Append(kv[i + 1]).Append("\r\n");
            }
            File.WriteAllText(Path.Combine(d, "Setup.ini"), sb.ToString(), new UTF8Encoding(false));
        }

        private static void WriteVersionJson(string rootDir, string name, string jsonContent)
        {
            string vd = Path.Combine(rootDir, "versions", name);
            Directory.CreateDirectory(Path.Combine(vd, "PCL"));
            File.WriteAllText(Path.Combine(vd, name + ".json"), jsonContent, new UTF8Encoding(false));
        }

        private static void WriteStandardVersion(string rootDir, string name, bool fabric)
        {
            string libs = fabric ? "[{\"name\":\"net.fabricmc:fabric-loader:0.15.11\"}]" : "[]";
            string json = "{\n  \"id\": \"1.20.1\",\n  \"clientVersion\": \"1.20.1\",\n  \"type\": \"release\",\n  \"mainClass\": \"net.minecraft.client.main.Main\",\n  \"releaseTime\": \"2023-06-12T13:25:51+00:00\",\n  \"libraries\": " + libs + "\n}";
            WriteVersionJson(rootDir, name, json);
        }

        private static void WriteDummyJar(string rootDir, string name, string versionJsonContent)
        {
            string jarPath = Path.Combine(rootDir, "versions", name, name + ".jar");
            if (File.Exists(jarPath)) File.Delete(jarPath);
            using (ZipArchive zip = ZipFile.Open(jarPath, ZipArchiveMode.Create))
            {
                ZipArchiveEntry entry = zip.CreateEntry(versionJsonContent != null ? "version.json" : "dummy.txt");
                using (StreamWriter sw = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                {
                    sw.Write(versionJsonContent ?? "dummy");
                }
            }
        }

        private static string NewFixture(string name)
        {
            string d = Path.Combine(_fixRoot, name);
            if (Directory.Exists(d)) Directory.Delete(d, true);
            Directory.CreateDirectory(Path.Combine(d, "versions"));
            return d;
        }

        private static string GetModLoader(object ver, string key)
        {
            object m = GetMember(ver, "ModLoaderVersions");
            if (m == null) return "";
            foreach (object kv in (IEnumerable)m)
            {
                Type kt = kv.GetType();
                if (S(kt.GetProperty("Key").GetValue(kv, null)) == key)
                {
                    return S(kt.GetProperty("Value").GetValue(kv, null));
                }
            }
            return "";
        }

        private static string GetModLoaderKeys(object ver)
        {
            object m = GetMember(ver, "ModLoaderVersions");
            if (m == null) return "";
            List<string> keys = new List<string>();
            foreach (object kv in (IEnumerable)m)
            {
                keys.Add(S(kv.GetType().GetProperty("Key").GetValue(kv, null)));
            }
            return string.Join(",", keys.ToArray());
        }

        private static InstSnap ReadInst(object it, string card)
        {
            InstSnap s = new InstSnap();
            s.Card = card;
            s.Name = S(GetMember(it, "Name"));
            s.State = S(GetMember(it, "State"));
            s.DisplayType = S(GetMember(it, "DisplayType"));
            s.Info = S(GetMember(it, "Info"));
            s.Logo = S(GetMember(it, "Logo"));
            s.ReleaseTime = S(GetMember(it, "ReleaseTime"));
            object star = GetMember(it, "IsStar");
            s.IsStar = star is bool && (bool)star;
            object loaded = GetMember(it, "IsLoaded");
            s.IsLoaded = loaded is bool && (bool)loaded;
            MethodInfo dispMethod = it.GetType().GetMethod("VersionDisplayName", BindingFlags.Public | BindingFlags.Instance);
            if (dispMethod != null) s.DisplayName = S(dispMethod.Invoke(it, null));
            object ver = GetMember(it, "Version");
            if (ver != null)
            {
                s.VanillaName = S(GetMember(ver, "VanillaName"));
                s.Fabric = GetModLoader(ver, "Fabric");
                s.Quilt = GetModLoader(ver, "Quilt");
                s.ModLoaderKeys = GetModLoaderKeys(ver);
                object rel = GetMember(ver, "Reliable");
                s.Reliable = rel is bool && (bool)rel;
            }
            return s;
        }

        private static RunSnap RunInit(string rootDir, bool force, bool first, bool clearCache)
        {
            if (clearCache) ClearIniCache();
            _forceField.SetValue(null, force);
            _firstField.SetValue(null, first);
            _inputField.SetValue(_loader, rootDir.TrimEnd('\\') + "\\");
            _threadField.SetValue(_loader, Thread.CurrentThread);
            Thread.Sleep(120);
            string before = ReadLog();
            string err = "";
            try
            {
                _initMc.Invoke(null, new object[] { _loader });
            }
            catch (Exception ex)
            {
                err = ex.ToString();
            }
            Thread.Sleep(260);
            string after = ReadLog();
            string delta = after.StartsWith(before) ? after.Substring(before.Length) : after;
            RunSnap r = new RunSnap();
            r.Log = delta;
            r.Error = err;
            r.ForceAfter = (bool)_forceField.GetValue(null);
            string pcl = Path.Combine(rootDir, "PCL.ini");
            r.PclIni = File.Exists(pcl) ? File.ReadAllText(pcl, Encoding.UTF8) : "";
            IDictionary dict = _listField.GetValue(null) as IDictionary;
            if (dict != null)
            {
                foreach (DictionaryEntry e in dict)
                {
                    string card = S(e.Key);
                    IEnumerable list = e.Value as IEnumerable;
                    if (list != null)
                    {
                        foreach (object it in list) r.Insts.Add(ReadInst(it, card));
                    }
                }
            }
            return r;
        }

        private static InstSnap Find(RunSnap r, string name)
        {
            return r.Insts.FirstOrDefault(x => x.Name == name);
        }

        private static List<string> CacheNames(RunSnap r)
        {
            List<string> list = new List<string>();
            int n;
            if (!int.TryParse(IniFromText(r.PclIni, "CardCount"), out n)) return list;
            for (int i = 1; i <= n; i++)
            {
                string v = IniFromText(r.PclIni, "CardValue" + i);
                if (v == null) continue;
                foreach (string s in v.Split(':'))
                {
                    if (s != "") list.Add(s);
                }
            }
            return list;
        }

        private static object NewInstance(string fullPath)
        {
            return Activator.CreateInstance(_mcInstType, new object[] { fullPath });
        }

        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            string repoRoot = args[0];
            string workRoot = args[1];
            _fixRoot = Path.Combine(workRoot, "fixtures");
            _logRoot = Path.Combine(workRoot, "logs");
            string tmpDir = Path.Combine(workRoot, "tmp");
            Directory.CreateDirectory(_fixRoot);
            Directory.CreateDirectory(_logRoot);
            Directory.CreateDirectory(tmpDir);
            Environment.SetEnvironmentVariable("TEMP", tmpDir);
            Environment.SetEnvironmentVariable("TMP", tmpDir);

            string[] dirs = new[] {
                Path.Combine(repoRoot, "PCLCS", "bin"),
                Path.Combine(repoRoot, "MeloongCore", "Wpf", "bin"),
                Path.Combine(repoRoot, "MeloongCore", "Shared", "bin"),
                Path.Combine(repoRoot, "Plain Craft Launcher 2", "bin")
            };
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string n = new AssemblyName(e.Name).Name;
                foreach (string d in dirs)
                {
                    string p = Path.Combine(d, n + ".dll");
                    if (File.Exists(p)) return Assembly.LoadFrom(p);
                }
                return null;
            };

            try
            {
                _asm = Assembly.LoadFrom(Path.Combine(repoRoot, "Plain Craft Launcher 2", "bin", "PCL Harness.exe"));
                _modMc = _asm.GetType("PCL.ModMinecraft");
                _modBase = _asm.GetType("PCL.ModBase");
                _mcInstType = _asm.GetType("PCL.ModMinecraft+McInstance");
                _initMc = _modMc.GetMethod("InitMcInstanceList", BindingFlags.NonPublic | BindingFlags.Static);
                _loader = _modMc.GetField("McInstanceListLoader", BindingFlags.Public | BindingFlags.Static).GetValue(null);
                _inputField = _loader.GetType().GetField("Input");
                _threadField = _loader.GetType().GetField("LastRunningThread");
                _listField = _modMc.GetField("McInstanceList", BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic);
                _forceField = _modMc.GetField("McInstanceListForceRefresh", BindingFlags.Public | BindingFlags.Static);
                _firstField = _modMc.GetField("IsFirstMcInstanceListLoad", BindingFlags.NonPublic | BindingFlags.Static);
                _iniCacheField = _modBase.GetField("IniCache", BindingFlags.NonPublic | BindingFlags.Static);
                _writeIni = _modBase.GetMethod("WriteIni", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string), typeof(string), typeof(string) }, null);
                _writeIniBatch = _modBase.GetMethod("WriteIniBatch", BindingFlags.Public | BindingFlags.Static);
                _readIni = _modBase.GetMethod("ReadIni", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string), typeof(string), typeof(string) }, null);

                Assembly mcore = Assembly.LoadFrom(Path.Combine(repoRoot, "MeloongCore", "Wpf", "bin", "MeloongCore.dll"));
                Type lt = mcore.GetType("MeloongCore.Logger");
                Type ft = mcore.GetType("MeloongCore.FileLogger");
                object fl = Activator.CreateInstance(ft);
                ft.GetField("logFolder").SetValue(fl, _logRoot + "\\");
                lt.GetProperty("Instance").SetValue(null, fl);
                Thread.Sleep(250);

                // T1: Reliable=False warm-cache hit & fidelity
                Console.WriteLine("=== T1: Reliable=False warm-cache hit & fidelity ===");
                string r1 = NewFixture("T1");
                string customJson = "{\n  \"id\": \"CustomPvP\",\n  \"assets\": \"1.8\",\n  \"type\": \"release\",\n  \"mainClass\": \"net.minecraft.client.main.Main\",\n  \"minecraftArguments\": \"--username test\",\n  \"releaseTime\": \"2014-09-02T08:24:35+00:00\",\n  \"libraries\": []\n}";
                WriteVersionJson(r1, "CustomPvP", customJson);
                WriteDummyJar(r1, "CustomPvP", null);
                RunSnap t1Cold = RunInit(r1, false, true, true);
                Check("T1-cold-writes-vanilla", SetupGet(r1, "CustomPvP", "VersionVanillaName") == "1.8", "VersionVanillaName=" + SetupGet(r1, "CustomPvP", "VersionVanillaName"));
                Check("T1-cold-writes-reliable-false", SetupGet(r1, "CustomPvP", "VersionReliable") == "False", "VersionReliable=" + SetupGet(r1, "CustomPvP", "VersionReliable"));
                Check("T1-cold-writes-numeric-state", SetupGet(r1, "CustomPvP", "State") == "1", "State=" + SetupGet(r1, "CustomPvP", "State"));
                File.Delete(Path.Combine(r1, "versions", "CustomPvP", "CustomPvP.jar"));
                RunSnap t1Warm = RunInit(r1, false, false, true);
                InstSnap i1 = Find(t1Warm, "CustomPvP");
                Check("T1-warm-hit", t1Warm.Log.Contains(MsgWarmHit) && !t1Warm.Log.Contains(MsgFullReload), "warm=" + t1Warm.Log.Contains(MsgWarmHit));
                Check("T1-warm-not-reloaded", i1 != null && !i1.IsLoaded && !i1.Reliable && i1.VanillaName == "1.8" && i1.Info == TextRelease && i1.DisplayName == TextRelease,
                    i1 == null ? "null" : ("loaded=" + i1.IsLoaded + " rel=" + i1.Reliable + " vanilla=" + i1.VanillaName + " info=" + i1.Info + " disp=" + i1.DisplayName));
                SetSetup(r1, "CustomPvP", "CustomInfo", "MyCustomDesc");
                RunSnap t1Custom = RunInit(r1, false, false, true);
                InstSnap i1c = Find(t1Custom, "CustomPvP");
                Check("T1-custominfo-keeps-displayname", i1c != null && i1c.Info == "MyCustomDesc" && i1c.DisplayName == TextRelease && !i1c.IsLoaded,
                    i1c == null ? "null" : ("info=" + i1c.Info + " disp=" + i1c.DisplayName + " loaded=" + i1c.IsLoaded));

                // T2: Backward compat Setup.ini without VersionReliable
                Console.WriteLine("=== T2: Backward compat without VersionReliable ===");
                string r2 = NewFixture("T2");
                WriteStandardVersion(r2, "v1201", false);
                RunInit(r2, false, true, true);
                SetSetup(r2, "v1201", "VersionReliable", null);
                RunSnap t2Warm = RunInit(r2, false, false, true);
                InstSnap i2 = Find(t2Warm, "v1201");
                Check("T2-default-reliable-true", i2 != null && !i2.IsLoaded && i2.Reliable && i2.DisplayName == (TextRelease + " 1.20.1"),
                    i2 == null ? "null" : ("loaded=" + i2.IsLoaded + " rel=" + i2.Reliable + " disp=" + i2.DisplayName));

                // T3: Lazy JsonVersion
                Console.WriteLine("=== T3: Lazy JsonVersion ===");
                string r3 = NewFixture("T3");
                WriteStandardVersion(r3, "lockedJar", false);
                WriteDummyJar(r3, "lockedJar", "{\"name\":\"9.9.9\"}");
                string lockedJarPath = Path.Combine(r3, "versions", "lockedJar", "lockedJar.jar");
                using (FileStream fsLock = new FileStream(lockedJarPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    object inst3a = NewInstance(Path.Combine(r3, "versions", "lockedJar") + "\\");
                    inst3a.GetType().GetMethod("Load").Invoke(inst3a, null);
                    InstSnap s3a = ReadInst(inst3a, "OriginalLike");
                    Check("T3a-jar-not-opened-when-json-sufficient", s3a.State == "Original" && s3a.VanillaName == "1.20.1" && s3a.Reliable,
                        "state=" + s3a.State + " vanilla=" + s3a.VanillaName + " rel=" + s3a.Reliable);
                }
                string jarOnlyJson = "{\n  \"id\": \"CustomJarClient\",\n  \"type\": \"release\",\n  \"mainClass\": \"net.minecraft.client.main.Main\",\n  \"releaseTime\": \"2023-06-12T13:25:51+00:00\",\n  \"libraries\": []\n}";
                WriteVersionJson(r3, "CustomJarClient", jarOnlyJson);
                WriteDummyJar(r3, "CustomJarClient", "{\"name\":\"1.20.4\"}");
                object inst3b = NewInstance(Path.Combine(r3, "versions", "CustomJarClient") + "\\");
                inst3b.GetType().GetMethod("Load").Invoke(inst3b, null);
                InstSnap s3b = ReadInst(inst3b, "OriginalLike");
                Check("T3b-jar-opened-lazily-when-needed", s3b.State == "Original" && s3b.VanillaName == "1.20.4" && s3b.Reliable,
                    "state=" + s3b.State + " vanilla=" + s3b.VanillaName + " rel=" + s3b.Reliable);

                // T4: Error state re-check & recovery
                Console.WriteLine("=== T4: Error state re-check & recovery ===");
                string r4 = NewFixture("T4");
                WriteVersionJson(r4, "brokenVer", "{ not valid json");
                RunSnap t4Cold = RunInit(r4, false, true, true);
                InstSnap i4a = Find(t4Cold, "brokenVer");
                Check("T4a-initial-error-card", i4a != null && i4a.Card == "Error" && i4a.State == "Error",
                    i4a == null ? "null" : ("card=" + i4a.Card + " state=" + i4a.State));
                RunSnap t4Still = RunInit(r4, false, false, true);
                InstSnap i4b = Find(t4Still, "brokenVer");
                Check("T4a-warm-stays-error-without-load", i4b != null && i4b.Card == "Error" && !i4b.IsLoaded && t4Still.Log.Contains(MsgWarmHit),
                    i4b == null ? "null" : ("card=" + i4b.Card + " loaded=" + i4b.IsLoaded));
                WriteStandardVersion(r4, "brokenVer", false);
                RunSnap t4Fixed = RunInit(r4, false, false, true);
                InstSnap i4c = Find(t4Fixed, "brokenVer");
                Check("T4b-fixed-exits-error-card", i4c != null && i4c.Card == "OriginalLike" && i4c.State == "Original" && t4Fixed.Log.Contains(MsgFullReload),
                    i4c == null ? "null" : ("card=" + i4c.Card + " state=" + i4c.State + " fullReload=" + t4Fixed.Log.Contains(MsgFullReload)));

                string r4c = NewFixture("T4c");
                WriteStandardVersion(r4c, "regressed", false);
                RunInit(r4c, false, true, true);
                SetSetup(r4c, "regressed", "VersionVanillaName", null);
                WriteVersionJson(r4c, "regressed", "{ broken now");
                RunSnap t4cRes = RunInit(r4c, false, false, true);
                InstSnap i4reg = Find(t4cRes, "regressed");
                Check("T4c-missing-vanillaname-broken-reclassifies-error", i4reg != null && i4reg.Card == "Error" && i4reg.State == "Error" && t4cRes.Log.Contains(MsgFullReload),
                    i4reg == null ? "null" : ("card=" + i4reg.Card + " state=" + i4reg.State + " fullReload=" + t4cRes.Log.Contains(MsgFullReload)));

                // T5: WriteIniBatch
                Console.WriteLine("=== T5: WriteIniBatch ===");
                string batchFile = Path.Combine(workRoot, "batch-test.ini");
                if (File.Exists(batchFile)) File.Delete(batchFile);
                ClearIniCache();
                var pairs = new List<KeyValuePair<string, string>> {
                    new KeyValuePair<string, string>("A", "1"),
                    new KeyValuePair<string, string>("B", "two"),
                    new KeyValuePair<string, string>("State", "1")
                };
                _writeIniBatch.Invoke(null, new object[] { batchFile, pairs });
                Check("T5-created-and-cached", File.Exists(batchFile) && IniCacheContains(batchFile) && S(_readIni.Invoke(null, new object[] { batchFile, "B", "" })) == "two",
                    "exists=" + File.Exists(batchFile) + " cached=" + IniCacheContains(batchFile));
                DateTime oldTime = DateTime.UtcNow.AddSeconds(-30);
                File.SetLastWriteTimeUtc(batchFile, oldTime);
                DateTime beforeMtime = File.GetLastWriteTimeUtc(batchFile);
                _writeIniBatch.Invoke(null, new object[] { batchFile, pairs });
                DateTime afterMtime = File.GetLastWriteTimeUtc(batchFile);
                Check("T5-identical-batch-noop", beforeMtime == afterMtime, "before=" + beforeMtime.Ticks + " after=" + afterMtime.Ticks);
                var delPairs = new List<KeyValuePair<string, string>> {
                    new KeyValuePair<string, string>("B", null)
                };
                _writeIniBatch.Invoke(null, new object[] { batchFile, delPairs });
                string batchText = File.ReadAllText(batchFile, Encoding.UTF8);
                Check("T5-null-deletes-key", IniFromText(batchText, "B") == null && IniFromText(batchText, "A") == "1",
                    "hasB=" + (IniFromText(batchText, "B") != null) + " A=" + IniFromText(batchText, "A"));
                Check("T5-cardkey-numeric", IniGet(r1, "CardKey1") == "3", "CardKey1=" + IniGet(r1, "CardKey1"));

                // T6: M1 core regression
                Console.WriteLine("=== T6: M1 core regression ===");
                string rC = NewFixture("T6_C");
                WriteStandardVersion(rC, "c1", false);
                WriteStandardVersion(rC, "c2", false);
                WriteStandardVersion(rC, "c3", false);
                RunInit(rC, false, true, true);
                Directory.Delete(Path.Combine(rC, "versions", "c2"), true);
                string c3Old = Path.Combine(rC, "versions", "c3");
                string c3New = Path.Combine(rC, "versions", "c3r");
                Directory.Move(c3Old, c3New);
                File.Move(Path.Combine(c3New, "c3.json"), Path.Combine(c3New, "c3r.json"));
                RunSnap t6c = RunInit(rC, false, false, true);
                string cNames = string.Join(",", t6c.Insts.Select(x => x.Name).OrderBy(x => x).ToArray());
                Check("T6-incremental-delete-rename", t6c.Log.Contains(MsgIncr) && cNames == "c1,c3r", "names=" + cNames + " incr=" + t6c.Log.Contains(MsgIncr));

                string rE = NewFixture("T6_E");
                WriteStandardVersion(rE, "e1", false);
                RunInit(rE, false, true, true);
                RunSnap t6e = RunInit(rE, true, false, true);
                Check("T6-force-refresh", t6e.Log.Contains(MsgFullReload) && !t6e.ForceAfter && t6e.Insts.Count == 1, "full=" + t6e.Log.Contains(MsgFullReload) + " forceAfter=" + t6e.ForceAfter);

                string rG = NewFixture("T6_G");
                WriteStandardVersion(rG, "g1", true);
                WriteRawSetup(rG, "g1", "CustomInfo", "G_INFO", "Info", "G_INFO", "Logo", "custom_logo.png", "LogoCustom", "True", "IsStar", "True", "DisplayType", "1");
                RunInit(rG, false, true, true);
                SetSetup(rG, "g1", "State", "10");
                SetSetup(rG, "g1", "VersionQuilt", "0.20.0");
                SetSetup(rG, "g1", "VersionFabric", "0.15.11");
                SetSetup(rG, "g1", "VersionVanillaName", "1.20.1");
                SetSetup(rG, "g1", "ReleaseTime", "2023-06-12 21:25");
                SetSetup(rG, "g1", "Info", "G_INFO");
                SetSetup(rG, "g1", "CustomInfo", "G_INFO");
                SetSetup(rG, "g1", "Logo", "custom_logo.png");
                SetSetup(rG, "g1", "LogoCustom", "True");
                SetSetup(rG, "g1", "IsStar", "True");
                SetSetup(rG, "g1", "DisplayType", "1");
                RunSnap t6g = RunInit(rG, false, false, true);
                InstSnap ig = Find(t6g, "g1");
                Check("T6-field-preservation-warm", ig != null && ig.DisplayType == "Hidden" && ig.IsStar && ig.Info == "G_INFO" && ig.Logo == "custom_logo.png" && ig.VanillaName == "1.20.1" && ig.Quilt == "0.20.0" && ig.Fabric == "0.15.11" && ig.State == "Quilt" && ig.ModLoaderKeys.Contains("Quilt"),
                    ig == null ? "null" : (ig.State + "/" + ig.DisplayType + "/star=" + ig.IsStar + "/q=" + ig.Quilt + "/f=" + ig.Fabric));

                string rI = NewFixture("T6_I");
                WriteStandardVersion(rI, "i1", false);
                WriteStandardVersion(rI, "i2", false);
                string ignPath = Path.Combine(rI, "versions", "i2", ".pclignore");
                File.WriteAllText(ignPath, "# ignore\r\n", new UTF8Encoding(false));
                RunSnap t6i0 = RunInit(rI, false, true, true);
                Check("T6-pclignore-first-cleanup", t6i0.Insts.Count == 2 && !File.Exists(ignPath) && t6i0.Log.Contains(MsgIgnoreCleanup), "count=" + t6i0.Insts.Count);
                File.WriteAllText(ignPath, "# ignore\r\n", new UTF8Encoding(false));
                RunSnap t6i1 = RunInit(rI, false, false, true);
                Check("T6-pclignore-skip", t6i1.Insts.Count == 1 && t6i1.Insts[0].Name == "i1" && File.Exists(ignPath) && t6i1.Log.Contains(MsgIgnoreSkip), "count=" + t6i1.Insts.Count);

                string rH = NewFixture("T6_H");
                WriteStandardVersion(rH, "h1", false);
                RunInit(rH, false, true, true);
                SetPcl(rH, "CardCount", "abc");
                RunSnap t6h1 = RunInit(rH, false, false, true);
                Check("T6-corrupt-cardcount-fallback", t6h1.Log.Contains(MsgFullReload) && t6h1.Insts.Count == 1 && IniGet(rH, "CardCount") == "1", "count=" + t6h1.Insts.Count);
                SetPcl(rH, "CardValue1", "h1:h1:");
                RunSnap t6h2 = RunInit(rH, false, false, true);
                Check("T6-corrupt-dup-fallback", t6h2.Log.Contains(MsgFullReload) && t6h2.Insts.Count == 1 && string.Join(",", CacheNames(t6h2).ToArray()) == "h1", "cards=" + string.Join(",", CacheNames(t6h2).ToArray()));
                SetPcl(rH, "CardKey1", "BadKey");
                RunSnap t6h3 = RunInit(rH, false, false, true);
                Check("T6-corrupt-key-fallback", t6h3.Log.Contains(MsgFullReload) && t6h3.Insts.Count == 1 && IniGet(rH, "CardKey1") == "3", "CardKey1=" + IniGet(rH, "CardKey1"));

                string rH0 = NewFixture("T6_H0");
                Directory.CreateDirectory(Path.Combine(rH0, "versions", "emptyfolder"));
                RunSnap t6h0a = RunInit(rH0, false, true, true);
                RunSnap t6h0b = RunInit(rH0, false, false, true);
                Check("T6-valid-empty-cache", t6h0a.Insts.Count == 0 && IniGet(rH0, "CardCount") == "0" && t6h0b.Log.Contains(MsgWarmHit) && !t6h0b.Log.Contains(MsgFullReload),
                    "warm=" + t6h0b.Log.Contains(MsgWarmHit) + " full=" + t6h0b.Log.Contains(MsgFullReload));

                Console.WriteLine("SUMMARY passed=" + _passed + " failed=" + _failed);
                return _failed == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FATAL: " + ex);
                return 1;
            }
        }
    }
}
'@

$requiredRefs = @('mscorlib.dll', 'System.dll', 'System.Core.dll', 'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll')
$refArgs = @()
foreach ($r in $requiredRefs) {
    $rp = Join-Path $refDir $r
    if (-not (Test-Path -LiteralPath $rp -PathType Leaf)) {
        Write-Host ('[instance-list-cache-tests] missing ref: ' + $rp) -ForegroundColor Red
        exit 1
    }
    $refArgs += ('-r:' + $rp)
}

$workDir = Join-Path ([System.IO.Path]::GetTempPath()) ('pcl-inst-cache-tests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workDir -Force | Out-Null
$exitCode = 0

try {
    $driverPath = Join-Path $workDir 'InstanceListCacheDriver.cs'
    $driverExe = Join-Path $workDir 'InstanceListCacheDriver.exe'
    $driverCfg = Join-Path $workDir 'InstanceListCacheDriver.exe.config'
    [System.IO.File]::WriteAllText($driverPath, $driverCode, (New-Object System.Text.UTF8Encoding($false)))
    $cfgXml = '<?xml version="1.0" encoding="utf-8"?><configuration><runtime><AppContextSwitchOverrides value="Switch.System.IO.UseLegacyPathHandling=false;Switch.System.IO.BlockLongPaths=false" /></runtime></configuration>'
    [System.IO.File]::WriteAllText($driverCfg, $cfgXml, (New-Object System.Text.UTF8Encoding($false)))

    $cscArgs = @('-nologo', '-noconfig', '-nostdlib+', '-target:exe', ('-out:' + $driverExe), '-langversion:latest') + $refArgs + @($driverPath)
    $out = & $cscPath @cscArgs 2>&1
    $code = $LASTEXITCODE
    foreach ($line in $out) { Write-Host $line }
    if ($code -ne 0) {
        Write-Host ('[instance-list-cache-tests] csc failed with exit code ' + $code) -ForegroundColor Red
        $exitCode = 1
    } else {
        $runOut = & $driverExe $repoRoot $workDir 2>&1
        $runCode = $LASTEXITCODE
        foreach ($line in $runOut) { Write-Host $line }
        if ($runCode -ne 0) {
            Write-Host ('[instance-list-cache-tests] FAILED (exit code ' + $runCode + ')') -ForegroundColor Red
            $exitCode = 1
        } else {
            Write-Host '[instance-list-cache-tests] ALL PASS' -ForegroundColor Green
        }
    }
} finally {
    if (Test-Path -LiteralPath $workDir) {
        try { Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction Stop } catch { }
    }
}
exit $exitCode
