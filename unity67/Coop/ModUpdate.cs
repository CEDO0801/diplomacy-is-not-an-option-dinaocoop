using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DinaoCoop.Json;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.8 (owner's idea, ideen.md): the co-op page says when a newer mod version is out and can fetch it.
    ///   1. Once per game start, in the background: GitHub's "latest release" of the public repo (10 s timeout, generic
    ///      User-Agent, nothing about the player is sent). No internet / rate limit = a quiet line, never a hang.
    ///   2. UPDATE button (only without a co-op session): the release zip and its .sha256 go into an own empty folder in the
    ///      game folder (_dinaocoop-update); the zip's SHA-256 must match, else nothing is unpacked or installed.
    ///   3. Install when the game ends (the mod DLL is locked while it runs): a small helper (run-update.ps1, written here)
    ///      waits for this process to end, then runs the package's own install.ps1 in a visible window and writes
    ///      BepInEx\DinaoCoop-update-result.txt. The next game start shows the result. The helper starts right after
    ///      the check, so it also runs when the game crashes.
    ///   4. Game build: the mod knows the game version it was tested on (GameAssembly.dll SHA-256 of Steam build 27491647,
    ///      the same check as install.ps1) and Steam's build id. A different GameAssembly.dll (or, when it cannot be read,
    ///      another Steam build id) shows a warning at the top of the co-op page.
    /// Background threads touch no Unity/IL2CPP object: they only set the fields below and queue log lines; Tick (main
    /// thread, CoopMenu.Update) writes the log.
    /// </summary>
    internal static class ModUpdate
    {
        public const string Repo = "CEDO0801/diplomacy-is-not-an-option-dinaocoop";
        public const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
        public const string ReleasesPage = "https://github.com/" + Repo + "/releases";
        private const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";
        /// <summary>The game version this mod was built and tested for (install.ps1 checks the same hash).</summary>
        public const int TestedBuild = 27491647;
        public const string TestedGameAssembly = "02aaec6114a546abed47db985644cd2a3dabfdd5df0a2a2dc98821a2eb1bc4c1";
        internal const string FolderName = "_dinaocoop-update";
        internal const string ResultName = "DinaoCoop-update-result.txt";
        internal const string HelperName = "run-update.ps1";
        private const string UserAgent = "DinaoCoop-UpdateCheck/1.0";
        private const long MaxZip = 300L << 20, MaxUnpacked = 1L << 30;

        public enum State { Idle, Off, Checking, Current, Available, CheckFailed, RateLimited, Downloading, Ready, BadSha, Failed }

        private static volatile State _state = State.Idle;
        public static State St => _state;
        /// <summary>Newest version on GitHub ("0.4.9"), "" before the check.</summary>
        public static volatile string Latest = "";
        public static volatile string PageUrl = ReleasesPage;
        public static volatile string LastError = "";
        private static volatile string _zipUrl, _shaUrl, _zipName;
        private static long _got, _total;
        public static int Percent { get { long t = Interlocked.Read(ref _total); return t > 0 ? (int)Math.Min(100, Interlocked.Read(ref _got) * 100 / t) : 0; } }
        public static bool CanDownload => _state == State.Available && _zipUrl != null;
        /// <summary>The helper that waits for the game's end (null before the download is ready).</summary>
        public static volatile int HelperPid;
        public static volatile string WantSha = "", GotSha = "";

        // game build
        public static int SteamBuild = -1;            // -1 = not read (yet)
        public static volatile string GaSha = "";      // "" = not read yet, "err" = not readable
        private static bool _gaStarted, _steamTried;
        private static float _steamAt = -1f;

        // result of an update installed after the last game
        public static string ResultVersion = "", ResultCode = "";
        private static bool _resultRead, _stageCleaned;

        // test hooks (DINAO_COOP_TESTMODE=1 only, see TestApi048)
        /// <summary>Release API address (a local mock). In test mode without it nothing asks GitHub.</summary>
        internal static string TestApiUrl = Plugin.TestMode ? Environment.GetEnvironmentVariable("DINAO_COOP_UPDATEURL") ?? "" : "";
        internal static int TestBuild = -1;
        /// <summary>null = real hash, "none" = treat as unreadable, else this hash.</summary>
        internal static string TestGaSha;
        internal static int TestTimeoutMs;
        internal static int PageOpened;
        internal static string PageOpenedUrl = "";
        internal static bool TestRealCheck;
        /// <summary>Test mode starts the install helper only when a test asks for it (the stop script would else install
        /// a mock package into the test copy after every download test).</summary>
        internal static bool TestHelper = Environment.GetEnvironmentVariable("DINAO_COOP_UPDHELPER") == "1";

        private static readonly ConcurrentQueue<string> LogQ = new ConcurrentQueue<string>();
        private static void Log(string s) => LogQ.Enqueue("mod update: " + s);
        private static bool _checkStarted;
        private static string _gameDir, _stage;
        private static int _myPid;

        internal static string GameDir => _gameDir;
        internal static string Stage => _stage;

        // ---- main thread

        /// <summary>Every frame from CoopMenu.Update (main thread).</summary>
        internal static void Tick()
        {
            if (_gameDir == null)
            {
                _gameDir = BepInEx.Paths.GameRootPath.TrimEnd('\\', '/');
                _stage = Path.Combine(_gameDir, FolderName);
                _myPid = Process.GetCurrentProcess().Id;
            }
            while (LogQ.TryDequeue(out var line)) Plugin.Write(line);
            if (!_stageCleaned) { _stageCleaned = true; CleanStage(); }
            // the result of an update installed after the last game: shown once the main menu is up (a notice during the
            // start would be gone before the player sees it)
            if (!_resultRead && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "MainMenu" && !UI.LoadingProgressBar.inProgress)
            { _resultRead = true; ReadResult(); }
            if (!_gaStarted && Features.On("gamebuild"))
            {
                _gaStarted = true;
                string ga = Path.Combine(_gameDir, "GameAssembly.dll");
                Task.Run(() => HashGameAssembly(ga));
            }
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!_steamTried)
            {
                if (_steamAt < 0) _steamAt = now + 3f;
                else if (now >= _steamAt) { _steamTried = true; ReadSteamBuild(); }
            }
            if (!_checkStarted) { _checkStarted = true; StartCheck(false); }
        }

        private static void ReadSteamBuild()
        {
            try
            {
                if (!Steamworks.CallbackDispatcher.IsInitialized) { Plugin.Write("mod update: steam build id not read (no Steam API)"); return; }
                SteamBuild = Steamworks.SteamApps.GetAppBuildId();
                Plugin.Write($"mod update: steam build id {SteamBuild} (mod tested on {TestedBuild})");
            }
            catch (Exception ex) { Plugin.Write("mod update: steam build id not readable: " + ex.Message); }
        }

        /// <summary>The game is not the version this mod was tested on.</summary>
        public static bool GameChanged
        {
            get
            {
                if (!Features.On("gamebuild")) return false;
                string ga = TestGaSha == "none" ? "err" : TestGaSha ?? GaSha;
                if (ga.Length == 64) return !string.Equals(ga, TestedGameAssembly, StringComparison.OrdinalIgnoreCase);
                int b = ShownBuild;
                return b > 0 && b != TestedBuild;
            }
        }

        /// <summary>Steam's build id as shown in the warning, -1 when unknown.</summary>
        public static int ShownBuild => TestBuild >= 0 ? TestBuild : SteamBuild;

        private static void HashGameAssembly(string path)
        {
            try
            {
                using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
                using var sha = SHA256.Create();
                GaSha = Hex(sha.ComputeHash(f));
                Log($"GameAssembly.dll {(GaSha == TestedGameAssembly ? "is the tested game version" : "differs from the tested game version")} ({GaSha.Substring(0, 12)}, build {TestedBuild} = {TestedGameAssembly.Substring(0, 12)})");
            }
            catch (Exception ex) { GaSha = "err"; Log("GameAssembly.dll not readable: " + ex.Message); }
        }

        /// <summary>Starts the release check (once per game start; tests start it again). Test mode asks only the mock
        /// (DINAO_COOP_UPDATEURL or "upd url"), or GitHub after "upd check real".</summary>
        internal static string StartCheck(bool again)
        {
            if (!Features.On("modupdate")) { _state = State.Off; Log("check off (feature modupdate)"); return "off"; }
            string url = ApiUrl();
            if (url == "") { _state = State.Off; Log("test mode: no update check (set DINAO_COOP_UPDATEURL or use 'upd check real')"); return "off"; }
            if (_state == State.Checking || _state == State.Downloading) return "busy";
            if (_state == State.Ready && !again) return "ready";
            _state = State.Checking;
            Latest = ""; LastError = ""; _zipUrl = _shaUrl = _zipName = null;
            Task.Run(() => CheckAsync(url));
            return "ok";
        }

        private static string ApiUrl()
        {
            if (!Plugin.TestMode) return LatestApi;
            if (TestApiUrl != "") return TestApiUrl;
            return TestRealCheck ? LatestApi : "";
        }

        private static bool Testing => Plugin.TestMode && TestApiUrl != "";

        private static HttpClient Client(int timeoutMs)
        {
            var h = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5, UseCookies = false };
            var c = new HttpClient(h) { Timeout = TimeSpan.FromMilliseconds(TestTimeoutMs > 0 ? TestTimeoutMs : timeoutMs) };
            if (!Features.On("updtimeout")) c.Timeout = Timeout.InfiniteTimeSpan; // mutation: no timeout
            c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent); // GitHub wants a User-Agent; a generic one, no player data
            return c;
        }

        private static async Task CheckAsync(string url)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using var http = Client(10000);
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                int code = (int)resp.StatusCode;
                if ((code == 403 || code == 429) && Features.On("updrate"))
                {
                    _state = State.RateLimited; LastError = "http " + code;
                    Log($"GitHub answered {code} (rate limit), no update info this start ({sw.ElapsedMilliseconds} ms)");
                    return;
                }
                if (!resp.IsSuccessStatusCode) { Fail(State.CheckFailed, $"http {code}"); return; }
                string body = await ReadText(resp, 2 << 20).ConfigureAwait(false);
                var o = JObject.Parse(body);
                string tag = (string)o["tag_name"] ?? "";
                var v = ParseVersion(tag);
                if (v == null) { Fail(State.CheckFailed, "no version in tag '" + Short(tag) + "'"); return; }
                string page = (string)o["html_url"] ?? "";
                PageUrl = page.StartsWith(ReleasesPage + "/", StringComparison.Ordinal) || (Testing && page.StartsWith("http://127.0.0.1:")) || !Features.On("updallow") ? page : ReleasesPage;
                Latest = string.Join(".", v);
                int cmp = Features.On("updnum") ? Compare(v, ParseVersion(Plugin.Version))
                    : Math.Sign(string.CompareOrdinal(Latest, Plugin.Version)); // mutation: compared as text (0.4.10 < 0.4.8)
                if (!Features.On("updver")) cmp = 1; // mutation: every release counts as newer
                if (cmp <= 0)
                {
                    _state = State.Current;
                    Log($"up to date: latest release {tag} = {Latest}, this mod {Plugin.Version} ({sw.ElapsedMilliseconds} ms)");
                    return;
                }
                // the release zip and its checksum file: "DinaoCoop-<version>-<anything>-public.zip" (+ ".sha256")
                var zipRx = new Regex("^DinaoCoop-" + Regex.Escape(Latest) + "-[A-Za-z0-9.]+-public\\.zip$");
                string zipName = null, zipUrl = null, shaUrl = null;
                if (o["assets"] is JArray assets)
                {
                    foreach (var a in assets)
                    {
                        string n = (string)a["name"] ?? "", u = (string)a["browser_download_url"] ?? "";
                        if (zipRx.IsMatch(n) && AllowedAsset(u)) { zipName = n; zipUrl = u; }
                    }
                    if (zipName != null)
                        foreach (var a in assets)
                        {
                            string n = (string)a["name"] ?? "", u = (string)a["browser_download_url"] ?? "";
                            if (n == zipName + ".sha256" && AllowedAsset(u)) shaUrl = u;
                        }
                }
                if (zipUrl != null && shaUrl != null) { _zipName = zipName; _zipUrl = zipUrl; _shaUrl = shaUrl; }
                _state = State.Available;
                Log($"new version {Latest} (tag {tag}), this mod {Plugin.Version}; " +
                    (_zipUrl != null ? $"package {zipName}" : "no package + checksum in the release: only the download page") + $" ({sw.ElapsedMilliseconds} ms)");
            }
            catch (TaskCanceledException) { Fail(State.CheckFailed, $"timeout after {sw.ElapsedMilliseconds} ms"); }
            catch (Exception ex) { Fail(State.CheckFailed, $"{ex.GetType().Name}: {Short(ex.Message)}"); }
        }

        private static bool AllowedAsset(string url) =>
            url.StartsWith(DownloadPrefix, StringComparison.Ordinal) || (Testing && url.StartsWith("http://127.0.0.1:", StringComparison.Ordinal))
            || !Features.On("updallow") && url.StartsWith("http"); // mutation: any address

        private static void Fail(State st, string why)
        {
            LastError = why;
            _state = st;
            Log((st == State.CheckFailed ? "check failed: " : st == State.BadSha ? "refused: " : "failed: ") + why);
        }

        private static string Short(string s) => s == null ? "" : s.Length > 160 ? s.Substring(0, 160) : s;

        private static async Task<string> ReadText(HttpResponseMessage resp, int max)
        {
            using var s = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var ms = new MemoryStream();
            var buf = new byte[16384];
            int n;
            while ((n = await s.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > max) throw new InvalidDataException("answer too big");
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        // ---- versions

        /// <summary>"v0.4.10-public" -> [0,4,10]; null without a version at the start.</summary>
        internal static int[] ParseVersion(string s)
        {
            var m = Regex.Match(s ?? "", @"^v?(\d{1,6}(?:\.\d{1,6}){1,3})(?![\d.]*\d)");
            if (!m.Success) return null;
            var parts = m.Groups[1].Value.Split('.');
            var r = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++) r[i] = int.Parse(parts[i]);
            return r;
        }

        /// <summary>Part by part as numbers (0.4.10 > 0.4.9); missing parts count as 0 (0.4 = 0.4.0).</summary>
        internal static int Compare(int[] a, int[] b)
        {
            if (a == null || b == null) return a == null ? (b == null ? 0 : -1) : 1;
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                int x = i < a.Length ? a[i] : 0, y = i < b.Length ? b[i] : 0;
                if (x != y) return x < y ? -1 : 1;
            }
            return 0;
        }

        // ---- download

        /// <summary>UPDATE button: fetch, check, unpack, start the helper. Only without a co-op session.</summary>
        internal static string StartDownload()
        {
            if (Plugin.Role != Role.Off && Features.On("updsession")) { Plugin.Write("mod update: refused, a co-op session runs"); return "session"; }
            if (!CanDownload) return "not available (" + _state + ")";
            if (_gameDir == null) return "not ready";
            Interlocked.Exchange(ref _got, 0); Interlocked.Exchange(ref _total, 0);
            WantSha = GotSha = "";
            _state = State.Downloading;
            string lang = Loc.German ? "de" : "en";
            Plugin.Write($"mod update: download {_zipName} into {FolderName}");
            Task.Run(() => DownloadAsync(lang));
            return "ok";
        }

        private static async Task DownloadAsync(string lang)
        {
            var sw = Stopwatch.StartNew();
            string root = _stage, zipName = _zipName, ver = Latest;
            try
            {
                ResetStage(root);
                using var http = Client(30000);
                // checksum file first (small): "<64 hex> *<name>" or "<64 hex>  <name>"
                using (var resp = await http.GetAsync(_shaUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) { FailClean(root, State.Failed, $"checksum file: http {(int)resp.StatusCode}"); return; }
                    var m = Regex.Match(await ReadText(resp, 4096).ConfigureAwait(false), @"^\s*([0-9a-fA-F]{64})\b");
                    if (!m.Success) { FailClean(root, State.Failed, "checksum file has no SHA-256"); return; }
                    WantSha = m.Groups[1].Value.ToLowerInvariant();
                }
                string zip = Path.Combine(root, zipName);
                // own client without the overall timeout (a big package on a slow line takes longer): the headers get
                // the normal limit, the body a stall timeout per read (a used HttpClient's Timeout cannot be changed)
                using var http2 = Client(30000);
                http2.Timeout = Timeout.InfiniteTimeSpan;
                using var head = new CancellationTokenSource(TestTimeoutMs > 0 ? TestTimeoutMs : 30000);
                using (var resp = await http2.GetAsync(_zipUrl, HttpCompletionOption.ResponseHeadersRead, head.Token).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) { FailClean(root, State.Failed, $"package: http {(int)resp.StatusCode}"); return; }
                    long len = resp.Content.Headers.ContentLength ?? 0;
                    if (len > MaxZip) { FailClean(root, State.Failed, $"package too big ({len} bytes)"); return; }
                    Interlocked.Exchange(ref _total, len);
                    using var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    using var dst = new FileStream(zip, FileMode.CreateNew, FileAccess.Write);
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buf = new byte[1 << 16];
                    long got = 0;
                    while (true)
                    {
                        using var stall = new CancellationTokenSource(TestTimeoutMs > 0 ? TestTimeoutMs : 30000);
                        int n = await src.ReadAsync(buf.AsMemory(0, buf.Length), stall.Token).ConfigureAwait(false);
                        if (n <= 0) break;
                        got += n;
                        if (got > MaxZip) throw new InvalidDataException("package too big");
                        sha.AppendData(buf, 0, n);
                        dst.Write(buf, 0, n);
                        Interlocked.Exchange(ref _got, got);
                    }
                    GotSha = Hex(sha.GetHashAndReset());
                }
                // the check: a package whose SHA-256 is not the one in the release's .sha256 is never unpacked
                if (GotSha != WantSha)
                {
                    if (Features.On("updsha")) { FailClean(root, State.BadSha, $"SHA-256 {GotSha.Substring(0, 12)} != {WantSha.Substring(0, 12)} ({zipName}); deleted, nothing installed"); return; }
                    Log("checksum differs, but feature updsha is off (mutation run)");
                }
                Log($"package {zipName} {new FileInfo(zip).Length} bytes, SHA-256 ok {GotSha.Substring(0, 12)} ({sw.ElapsedMilliseconds} ms)");
                string pkg = Path.Combine(root, "pkg");
                Unpack(zip, pkg);
                var installers = Directory.GetFiles(pkg, "install.ps1", SearchOption.AllDirectories);
                if (installers.Length != 1) { FailClean(root, State.Failed, $"package has {installers.Length} install.ps1"); return; }
                string pkgDir = Path.GetDirectoryName(installers[0]);
                string helper = Path.Combine(root, HelperName);
                File.WriteAllText(helper, HelperScript, new UTF8Encoding(true));
                File.WriteAllText(Path.Combine(root, "ready.txt"), $"version={ver}\r\nsha256={GotSha}\r\npackage={zipName}\r\n");
                if (!Plugin.TestMode || TestHelper) HelperPid = StartHelper(helper, pkgDir, lang, ver, root);
                else Log("test mode: helper not started (use 'upd helper on' before the download)");
                _state = State.Ready;
                Log($"ready: {ver} is installed when the game ends (helper pid {HelperPid}, {sw.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex) { FailClean(root, State.Failed, $"{ex.GetType().Name}: {Short(ex.Message)}"); }
        }

        private static void FailClean(string root, State st, string why)
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (Exception ex) { why += "; folder not removed: " + ex.Message; }
            Fail(st, why);
        }

        /// <summary>An own empty folder: only the folder with exactly this name directly in the game folder is removed.</summary>
        private static void ResetStage(string root)
        {
            if (Path.GetFileName(root) != FolderName || !string.Equals(Path.GetDirectoryName(root), _gameDir, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("bad update folder " + root);
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(root);
        }

        /// <summary>Unpacks only inside pkg (no "..\" or absolute names), at most 1 GB.</summary>
        internal static void Unpack(string zip, string pkg)
        {
            Directory.CreateDirectory(pkg);
            string full = Path.GetFullPath(pkg).TrimEnd('\\') + "\\";
            long total = 0;
            using var z = ZipFile.OpenRead(zip);
            foreach (var e in z.Entries)
            {
                string dest = Path.GetFullPath(Path.Combine(pkg, e.FullName));
                if (!dest.StartsWith(full, StringComparison.OrdinalIgnoreCase) && Features.On("updpath")) throw new InvalidDataException("bad path in package: " + Short(e.FullName));
                if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(dest); continue; }
                total += e.Length;
                if (total > MaxUnpacked) throw new InvalidDataException("package unpacks too big");
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                e.ExtractToFile(dest, false);
            }
        }

        private static string Q(string s) => "\"" + s.Replace("\"", "") + "\"";

        private static int StartHelper(string helper, string pkgDir, string lang, string ver, string root)
        {
            // hidden while it waits; it opens a normal window for the install itself (test mode: hidden, no "press Enter")
            string args = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File " + Q(helper) +
                $" -WaitPid {_myPid} -Pkg {Q(pkgDir)} -Game {Q(_gameDir)} -Lang {lang} -Ver {ver} -Stage {Q(root)}" + (Plugin.TestMode ? " -Quiet" : "")
                + (Features.On("updwait") ? "" : " -Install"); // mutation: install at once, without waiting for the game to end
            var psi = new ProcessStartInfo("powershell.exe", args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root };
            using var p = Process.Start(psi);
            return p?.Id ?? 0;
        }

        // ---- after the game: the helper's result

        private static void ReadResult()
        {
            string f = Path.Combine(_gameDir, "BepInEx", ResultName);
            try
            {
                if (!File.Exists(f) || !Features.On("updresult")) return; // mutation updresult: the result is not read
                foreach (var line in File.ReadAllLines(f))
                {
                    if (line.StartsWith("version=")) ResultVersion = line.Substring(8).Trim();
                    else if (line.StartsWith("code=")) ResultCode = line.Substring(5).Trim();
                }
                File.Delete(f);
                Plugin.Write($"mod update: last update {ResultVersion} ended with code {ResultCode} (this mod {Plugin.Version})");
                if (ResultCode == "0") CoopMenu.Notice(Txt.UpdInstalled.F(ResultVersion), 8f);
                else CoopMenu.Notice(Txt.UpdInstallFailed.F(ResultCode), 10f);
            }
            catch (Exception ex) { Plugin.Write("mod update: result file not readable: " + ex.Message); }
        }

        /// <summary>A folder left from an earlier game: removed, unless the helper is installing right now.</summary>
        private static void CleanStage()
        {
            try
            {
                if (!Directory.Exists(_stage)) return;
                string flag = Path.Combine(_stage, "installing.flag");
                if (File.Exists(flag) && (DateTime.Now - File.GetLastWriteTime(flag)).TotalMinutes < 15)
                { Plugin.Write("mod update: an update is being installed right now, folder kept"); return; }
                Directory.Delete(_stage, true);
                Plugin.Write("mod update: old update folder removed");
            }
            catch (Exception ex) { Plugin.Write("mod update: old update folder not removed: " + ex.Message); }
        }

        /// <summary>DOWNLOAD PAGE button: the release page in the browser (test mode: only counted, no browser).</summary>
        internal static void OpenPage()
        {
            string url = PageUrl;
            PageOpened++; PageOpenedUrl = url;
            Plugin.Write("mod update: download page " + url + (Plugin.TestMode ? " (test mode: not opened)" : ""));
            if (!Plugin.TestMode) UnityEngine.Application.OpenURL(url);
        }

        internal static string Hex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (var x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>Written next to the package; waits for the game, then runs the package's install.ps1.</summary>
        internal const string HelperScript = @"# DinaoCoop update helper, written by the co-op mod (0.4.8+). Waits until the game has ended, then runs
# install.ps1 of the downloaded and checked package and writes BepInEx\DinaoCoop-update-result.txt for the next start.
param([int]$WaitPid = 0, [string]$Pkg, [string]$Game, [string]$Lang = 'en', [string]$Ver = '', [string]$Stage, [switch]$Install, [switch]$Quiet)
$ErrorActionPreference = 'Continue'
$de = $Lang -eq 'de'
function Say([string]$D, [string]$E, [string]$C = 'White') { $t = $E; if ($de) { $t = $D }; Write-Host $t -ForegroundColor $C }
function Note([string]$T) { try { Add-Content -LiteralPath (Join-Path $Stage 'update.log') -Value ((Get-Date -Format 'HH:mm:ss') + ' ' + $T) } catch {} }
function Q([string]$S) { '""' + $S + '""' }
if (-not $Install) {
    Note ""waiting for game pid $WaitPid""
    if ($WaitPid -gt 0) { try { Wait-Process -Id $WaitPid -ErrorAction Stop } catch {} }
    # install.ps1 refuses while any program from the game folder runs (crash handler, a second start)
    for ($i = 0; $i -lt 120; $i++) {
        $r = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -and $_.Path.StartsWith($Game + '\', [StringComparison]::OrdinalIgnoreCase) } catch { $false } })
        if ($r.Count -eq 0) { break }
        Start-Sleep -Seconds 1
    }
    Note 'game ended, starting the install'
    $a = '-NoProfile -ExecutionPolicy Bypass -File ' + (Q $PSCommandPath) + ' -Install -Pkg ' + (Q $Pkg) + ' -Game ' + (Q $Game) + ' -Lang ' + $Lang + ' -Ver ' + $Ver + ' -Stage ' + (Q $Stage)
    if ($Quiet) { Start-Process powershell.exe -ArgumentList ($a + ' -Quiet') -WindowStyle Hidden } else { Start-Process powershell.exe -ArgumentList $a }
    exit 0
}
try { $Host.UI.RawUI.WindowTitle = 'DINAO Co-op Update ' + $Ver } catch {}
Set-Content -LiteralPath (Join-Path $Stage 'installing.flag') -Value $Ver
Say ""Co-op-Mod $Ver wird installiert. Bitte das Spiel erst danach wieder starten."" ""Installing co-op mod $Ver. Please start the game again only after this."" Yellow
Note 'install.ps1 start'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Pkg 'install.ps1') -Game $Game -Lang $Lang
$code = $LASTEXITCODE
Note ""install.ps1 exit $code""
$res = Join-Path $Game 'BepInEx\DinaoCoop-update-result.txt'
try { Set-Content -LiteralPath $res -Value @(""version=$Ver"", ""code=$code"", (""time="" + (Get-Date -Format s))) } catch { Note ""result file: $_"" }
foreach ($n in 'pkg', 'installing.flag') { $p = Join-Path $Stage $n; if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction SilentlyContinue } }
Get-ChildItem -LiteralPath $Stage -Filter '*.zip' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
if ($code -eq 0) { Say 'Fertig. Bitte das Spiel jetzt neu starten.' 'Done. Please start the game again now.' Green }
else { Say ""Das Update ist fehlgeschlagen (Code $code). Bitte das Paket von der Download-Seite installieren:"" ""The update failed (code $code). Please install the package from the download page:"" Red; Write-Host 'https://github.com/CEDO0801/diplomacy-is-not-an-option-dinaocoop/releases' }
if (-not $Quiet) { Read-Host ($(if ($de) { 'Enter drücken zum Schließen' } else { 'Press Enter to close' })) | Out-Null }
exit $code
";
    }
}
