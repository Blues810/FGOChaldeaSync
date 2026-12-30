using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: AssemblyTitle("FGOChaldeaSync")]
[assembly: AssemblyDescription("透過雷電模擬器與內建輕量抓包代理（含 Reqable 備援）自動擷取、去敏並匯出 Chaldea 格式 FGO 帳號資料")]
[assembly: AssemblyCompany("Blues")]
[assembly: AssemblyProduct("FGOChaldeaSync")]
[assembly: AssemblyCopyright("Copyright © Blues")]
[assembly: AssemblyVersion("2.0.1.0")]
[assembly: AssemblyFileVersion("2.0.1.0")]

namespace FgoTwChaldeaExporter
{
    internal static class Program
    {
        public const string AppVersion = "v2.0.1";
        public const string AuthorName = "Blues";
        public const string GitHubReleasesUrl = "https://github.com/Blues810/FGOChaldeaSync/releases/latest";
        public const string LdPlayerDownloadUrl = "https://tw.ldplayer.net/";
        public const string ReqableDownloadUrl = "https://reqable.com/download";

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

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
            Application.Run(new MainForm());
            return 0;
        }
    }
}
