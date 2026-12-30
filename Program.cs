using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("FGOChaldeaSync")]
[assembly: AssemblyDescription("透過雷電模擬器與內建輕量抓包代理（含 Reqable 備援）自動擷取、去敏並匯出 Chaldea 格式 FGO 帳號資料")]
[assembly: AssemblyCompany("Blues")]
[assembly: AssemblyProduct("FGOChaldeaSync")]
[assembly: AssemblyCopyright("Copyright © Blues")]
[assembly: AssemblyVersion("2.0.2.0")]
[assembly: AssemblyFileVersion("2.0.2.0")]

namespace FgoTwChaldeaExporter
{
    internal class UpdateCheckResult
    {
        public bool Success;
        public bool HasUpdate;
        public string LatestTag;
        public string ReleaseUrl;
        public string ErrorMessage;
    }

    internal static class Program
    {
        public const string AppVersion = "v2.0.2";
        public const string AuthorName = "Blues";
        public const string GitHubReleasesUrl = "https://github.com/Blues810/FGOChaldeaSync/releases/latest";
        public const string GitHubReleaseTagPrefix = "https://github.com/Blues810/FGOChaldeaSync/releases/tag/";
        public const string LdPlayerDownloadUrl = "https://tw.ldplayer.net/";
        public const string ReqableDownloadUrl = "https://reqable.com/download";
        public const string ChaldeaWebUrl = "https://chaldea.center/";
        public const string ChaldeaPcDownloadUrl = "https://github.com/chaldea-center/chaldea/releases/latest";
        public const string ChaldeaDocsUrl = "https://docs.chaldea.center/zh/";
        public const string ChaldeaImportGuideUrl = "https://docs.chaldea.center/zh/guide/import_https/";

        private const string SingleInstanceMutexName = "Local\\FGOChaldeaSync_SingleInstance";
        private static Mutex _singleInstanceMutex;

        public static readonly int ShowExistingInstanceMsg = RegisterWindowMessage("FGOChaldeaSync_ShowExistingInstance");

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int dwProcessId);

        private const int SW_RESTORE = 9;

        [STAThread]
        private static int Main(string[] args)
        {
            // Headless utility flags if invoked programmatically (e.g. --restore, --sanitize-file, --auto-run)
            if (args != null && args.Length > 0)
            {
                bool restoreOnly = false;
                bool autoRun = false;
                bool noRelaunch = false;
                bool sanitize = true;
                bool useReqable = false;
                string ldDirArg = null;
                string sanitizeFile = null;
                string logFile = null;
                string outputDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "exports");

                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (a == "--restore") { restoreOnly = true; }
                    else if (a == "--auto-run") { autoRun = true; }
                    else if (a == "--no-relaunch") { noRelaunch = true; }
                    else if (a == "--raw") { sanitize = false; }
                    else if (a == "--sanitize") { sanitize = true; }
                    else if (a == "--reqable") { useReqable = true; }
                    else if (a == "--builtin") { useReqable = false; }
                    else if (a == "--ld-dir" && i + 1 < args.Length) { ldDirArg = args[++i]; }
                    else if (a == "--sanitize-file" && i + 1 < args.Length) { sanitizeFile = args[++i]; }
                    else if (a == "--output" && i + 1 < args.Length) { outputDir = args[++i]; }
                    else if (a == "--log-file" && i + 1 < args.Length) { logFile = args[++i]; }
                }

                if (restoreOnly)
                {
                    ExporterEngine eng = new ExporterEngine(AppDomain.CurrentDomain.BaseDirectory);
                    return eng.RunRestoreOnly(noRelaunch) ? 0 : 1;
                }

                if (!string.IsNullOrEmpty(sanitizeFile))
                {
                    ExporterEngine eng = new ExporterEngine(AppDomain.CurrentDomain.BaseDirectory);
                    ExportResult res = eng.RunSanitizeExistingFile(sanitizeFile, outputDir);
                    return res.Success ? 0 : 1;
                }

                if (autoRun)
                {
                    ExporterEngine eng = new ExporterEngine(AppDomain.CurrentDomain.BaseDirectory);
                    if (!string.IsNullOrEmpty(logFile))
                    {
                        File.WriteAllText(logFile, "", new System.Text.UTF8Encoding(false));
                        eng.OnLog = delegate(LogLevel lvl, string msg)
                        {
                            try { File.AppendAllText(logFile, "[" + DateTime.Now.ToString("HH:mm:ss") + "][" + lvl + "] " + msg + Environment.NewLine, new System.Text.UTF8Encoding(false)); } catch { }
                        };
                    }
                    ExporterOptions opts = new ExporterOptions();
                    opts.Server = FgoServer.TW;
                    opts.CaptureMode = useReqable ? CaptureEngineMode.ReqableLegacy : CaptureEngineMode.BuiltInProxy;
                    opts.LdPlayerDir = ldDirArg;
                    opts.Sanitize = sanitize;
                    opts.AutoEnterGame = true;
                    opts.OutputDir = outputDir;
                    opts.NoRelaunch = noRelaunch;
                    opts.TimeoutSeconds = 180;
                    ExportResult res = eng.RunExportFlow(opts);
                    return res.Success ? 0 : 1;
                }
            }

            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Single-instance guard (Option A): hold static Mutex for app lifetime, wake existing window silently
            bool owned = false;
            _singleInstanceMutex = new Mutex(false, SingleInstanceMutexName);
            try
            {
                try
                {
                    owned = _singleInstanceMutex.WaitOne(0, false);
                }
                catch (AbandonedMutexException)
                {
                    // Previous instance terminated abnormally; safely take ownership and continue startup
                    owned = true;
                }

                if (!owned)
                {
                    if (!TryWakeExistingInstance())
                    {
                        MessageBox.Show(
                            "FGOChaldeaSync 已在執行中。\n為避免重複操作模擬器與還原狀態衝突，請切換回原本已開啟的視窗。",
                            "FGOChaldeaSync 已在執行中",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }
                    return 0;
                }

                // Startup directory safety check BEFORE any gui_settings.json / logs/ writes
                WarnIfUnsafeStartupDirectory(AppDomain.CurrentDomain.BaseDirectory);

                Application.Run(new MainForm());
                return 0;
            }
            finally
            {
                if (owned)
                {
                    try { _singleInstanceMutex.ReleaseMutex(); }
                    catch (ApplicationException) { }
                }
                try { _singleInstanceMutex.Dispose(); } catch { }
                GC.KeepAlive(_singleInstanceMutex);
            }
        }

        private static bool TryWakeExistingInstance()
        {
            try
            {
                Process current = Process.GetCurrentProcess();
                HashSet<uint> targetPids = new HashSet<uint>();
                Process[] peers = Process.GetProcessesByName(current.ProcessName);
                for (int i = 0; i < peers.Length; i++)
                {
                    try
                    {
                        if (peers[i].Id != current.Id)
                        {
                            targetPids.Add((uint)peers[i].Id);
                        }
                    }
                    catch { }
                }

                if (targetPids.Count == 0) return false;

                bool posted = false;

                Action<IntPtr, uint> wakeWindow = delegate(IntPtr hwnd, uint pid)
                {
                    try { AllowSetForegroundWindow((int)pid); } catch { }
                    try
                    {
                        if (IsIconic(hwnd))
                        {
                            ShowWindow(hwnd, SW_RESTORE);
                        }
                        SetForegroundWindow(hwnd);
                    }
                    catch { }
                    if (PostMessage(hwnd, ShowExistingInstanceMsg, IntPtr.Zero, IntPtr.Zero))
                    {
                        posted = true;
                    }
                };

                // Prefer direct MainWindowHandle first
                for (int i = 0; i < peers.Length; i++)
                {
                    try
                    {
                        if (peers[i].Id == current.Id) continue;
                        IntPtr hwnd = peers[i].MainWindowHandle;
                        if (hwnd != IntPtr.Zero)
                        {
                            wakeWindow(hwnd, (uint)peers[i].Id);
                        }
                    }
                    catch { }
                }

                // Fallback: enumerate top-level windows belonging strictly to matching FGOChaldeaSync PIDs
                if (!posted)
                {
                    EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                    {
                        uint pid;
                        GetWindowThreadProcessId(hWnd, out pid);
                        if (targetPids.Contains(pid) && (IsWindowVisible(hWnd) || IsIconic(hWnd)))
                        {
                            wakeWindow(hWnd, pid);
                        }
                        return true;
                    }, IntPtr.Zero);
                }

                return posted;
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsLikelyTempArchiveDirectory(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath)) return false;
            try
            {
                string normDir = Path.GetFullPath(dirPath).TrimEnd('\\', '/') + "\\";
                string normTemp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\', '/') + "\\";
                if (!normDir.StartsWith(normTemp, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                // Inside %TEMP%: match common archive-preview extraction prefixes or direct temp root
                string rel = normDir.Substring(normTemp.Length);
                if (string.IsNullOrEmpty(rel)) return true;
                string upper = rel.ToUpperInvariant();
                if (upper.IndexOf("RAR$", StringComparison.Ordinal) >= 0 ||
                    upper.IndexOf("7Z", StringComparison.Ordinal) >= 0 ||
                    upper.IndexOf("TEMP1_", StringComparison.Ordinal) >= 0 ||
                    upper.IndexOf("TEMP2_", StringComparison.Ordinal) >= 0 ||
                    upper.IndexOf("TEMP3_", StringComparison.Ordinal) >= 0 ||
                    upper.IndexOf("WZ", StringComparison.Ordinal) == 0 ||
                    upper.IndexOf(".ZIP", StringComparison.Ordinal) >= 0 ||
                    upper.IndexOf("BNZ.", StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
                // Direct extraction inside %TEMP% is also transient on Windows
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsDirectoryWritable(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath)) return false;
            string probePath = Path.Combine(dirPath, ".fgo_write_probe_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            try
            {
                File.WriteAllText(probePath, "ok");
                File.Delete(probePath);
                return true;
            }
            catch
            {
                try { if (File.Exists(probePath)) File.Delete(probePath); } catch { }
                return false;
            }
        }

        private static void WarnIfUnsafeStartupDirectory(string exeDir)
        {
            bool isTemp = IsLikelyTempArchiveDirectory(exeDir);
            bool writable = IsDirectoryWritable(exeDir);
            if (!isTemp && writable) return;

            string msg;
            if (isTemp)
            {
                msg = "偵測到程式目前從 Windows 暫存目錄啟動（通常是直接從 .zip 壓縮檔預覽視窗雙擊開啟）：\n" +
                      exeDir + "\n\n" +
                      "若直接從壓縮檔內執行，關閉程式或壓縮軟體後，匯出檔案、設定與還原紀錄可能會被系統自動清除！\n\n" +
                      "強烈建議先「完整解壓縮」至一般資料夾（例如桌面或 D 槽）再開啟使用。";
            }
            else
            {
                msg = "偵測到程式所在資料夾目前沒有寫入權限（例如系統目錄 Program Files）：\n" +
                      exeDir + "\n\n" +
                      "這可能導致無法儲存設定檔、排錯紀錄或預設匯出檔案。\n\n" +
                      "建議將程式資料夾移至一般可寫入位置（例如桌面或 D 槽）再執行。";
            }

            try
            {
                MessageBox.Show(msg, "執行目錄提醒", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch { }
        }

        internal static bool TryParseStableVersion(string tag, out Version version)
        {
            version = null;
            if (string.IsNullOrEmpty(tag)) return false;
            string s = tag.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(1).Trim();
            }
            // Reject pre-release / build-metadata tags (e.g. 2.0.3-beta.1, 2.1.0-rc1)
            if (s.IndexOf('-') >= 0 || s.IndexOf('+') >= 0)
            {
                return false;
            }
            return Version.TryParse(s, out version);
        }

        internal static bool TryExtractReleaseTagFromRedirect(int statusCode, string locationHeader, out string tagName, out string verifiedUrl)
        {
            tagName = null;
            verifiedUrl = null;
            if (statusCode < 300 || statusCode > 399) return false;
            if (string.IsNullOrEmpty(locationHeader)) return false;

            try
            {
                Uri baseUri = new Uri("https://github.com/");
                Uri resolved = new Uri(baseUri, locationHeader.Trim());
                string abs = resolved.AbsoluteUri;
                if (!abs.StartsWith(GitHubReleaseTagPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                string tail = abs.Substring(GitHubReleaseTagPrefix.Length);
                int qIdx = tail.IndexOfAny(new char[] { '?', '#' });
                if (qIdx >= 0) tail = tail.Substring(0, qIdx);
                tail = tail.Trim('/');
                if (string.IsNullOrEmpty(tail) || tail.IndexOf('/') >= 0)
                {
                    return false;
                }

                tagName = tail;
                verifiedUrl = GitHubReleaseTagPrefix + tail;
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static UpdateCheckResult CheckLatestVersion(string currentAppVersion)
        {
            UpdateCheckResult res = new UpdateCheckResult();
            try
            {
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                }
                catch { }

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(GitHubReleasesUrl);
                req.Method = "HEAD";
                req.AllowAutoRedirect = false;
                req.Timeout = 5000;
                req.ReadWriteTimeout = 5000;
                req.UserAgent = "FGOChaldeaSync/" + (currentAppVersion ?? AppVersion);

                int statusCode = 0;
                string location = null;

                try
                {
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        statusCode = (int)resp.StatusCode;
                        location = resp.Headers["Location"];
                    }
                }
                catch (WebException wex)
                {
                    HttpWebResponse errResp = wex.Response as HttpWebResponse;
                    if (errResp != null)
                    {
                        statusCode = (int)errResp.StatusCode;
                        location = errResp.Headers["Location"];
                        try { errResp.Close(); } catch { }
                    }
                    else
                    {
                        res.Success = false;
                        res.ErrorMessage = wex.Message;
                        return res;
                    }
                }

                string latestTag;
                string verifiedUrl;
                if (!TryExtractReleaseTagFromRedirect(statusCode, location, out latestTag, out verifiedUrl))
                {
                    res.Success = false;
                    res.ErrorMessage = "無法解析最新版本資訊 (HTTP " + statusCode + ")";
                    return res;
                }

                Version currentVer;
                Version latestVer;
                if (!TryParseStableVersion(currentAppVersion, out currentVer) ||
                    !TryParseStableVersion(latestTag, out latestVer))
                {
                    res.Success = true;
                    res.HasUpdate = false;
                    res.LatestTag = latestTag;
                    res.ReleaseUrl = verifiedUrl;
                    return res;
                }

                res.Success = true;
                res.LatestTag = latestTag;
                res.ReleaseUrl = verifiedUrl;
                res.HasUpdate = (latestVer > currentVer);
                return res;
            }
            catch (Exception ex)
            {
                res.Success = false;
                res.ErrorMessage = ex.Message;
                return res;
            }
        }
    }
}
