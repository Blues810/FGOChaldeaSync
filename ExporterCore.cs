using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace FgoTwChaldeaExporter
{
    internal enum FgoServer
    {
        TW = 0,
        CN = 1,
        JP = 2,
        NA = 3,
        KR = 4
    }

    internal enum PromptLevel
    {
        Info,
        Working,
        ActionRequired,
        Success,
        Warning,
        Error
    }

    public enum LogLevel
    {
        Step,
        Info,
        Warn,
        Error,
        Success
    }

    internal enum CaptureEngineMode
    {
        BuiltInProxy = 0,
        ReqableLegacy = 1
    }

    internal class ExporterOptions
    {
        public FgoServer Server;
        public CaptureEngineMode CaptureMode;
        public string LdPlayerDir;
        public int InstanceIndex;
        public string ReqableExe;
        public string ProxyHost;
        public string FgoPackage;
        public string OutputDir;
        public int TimeoutSeconds;
        public bool Sanitize;
        public bool AutoEnterGame;
        public bool NoRelaunch;

        public ExporterOptions()
        {
            Server = FgoServer.TW;
            CaptureMode = CaptureEngineMode.BuiltInProxy;
            LdPlayerDir = null;
            InstanceIndex = 0;
            ReqableExe = null;
            ProxyHost = null;
            FgoPackage = null;
            OutputDir = null;
            TimeoutSeconds = 300;
            Sanitize = true;
            AutoEnterGame = true;
            NoRelaunch = false;
        }
    }

    internal class ExportResult
    {
        public bool Success;
        public bool Cancelled;
        public string ErrorMessage;
        public bool Sanitized;
        public int RemovedSensitiveCount;
        public string RawLatestFile;
        public string RawTimestampFile;
        public string JsonLatestFile;
        public string JsonTimestampFile;
        public string MasterName;
        public string MasterLv;
        public int ServantCount;
        public int ItemCount;
        public int CollectionCount;
        public int CommandCodeCount;
        public int QuestCount;
        public bool HasPreviousSummary;
        public int PrevServantCount;
        public int PrevItemCount;
        public int PrevCollectionCount;
        public int PrevCommandCodeCount;
        public int PrevQuestCount;

        public static string FormatDeltaSuffix(int current, int previous, bool hasPrevious)
        {
            if (!hasPrevious) return "";
            int diff = current - previous;
            if (diff > 0) return " (+" + diff + ")";
            if (diff < 0) return " (" + diff + ")";
            return "";
        }

        public string FormatSummaryLine()
        {
            bool anyDiff = HasPreviousSummary &&
                (ServantCount != PrevServantCount ||
                 ItemCount != PrevItemCount ||
                 CollectionCount != PrevCollectionCount ||
                 CommandCodeCount != PrevCommandCodeCount ||
                 QuestCount != PrevQuestCount);
            string unchangedTag = (HasPreviousSummary && !anyDiff) ? "（與前次匯出一致）" : "";
            return string.Format(
                "從者/禮裝 {0} 筆{1}｜道具 {2} 種{3}｜圖鑑 {4} 筆{5}｜指令紋章 {6} 筆{7}｜關卡 {8} 筆{9}{10}",
                ServantCount, FormatDeltaSuffix(ServantCount, PrevServantCount, HasPreviousSummary),
                ItemCount, FormatDeltaSuffix(ItemCount, PrevItemCount, HasPreviousSummary),
                CollectionCount, FormatDeltaSuffix(CollectionCount, PrevCollectionCount, HasPreviousSummary),
                CommandCodeCount, FormatDeltaSuffix(CommandCodeCount, PrevCommandCodeCount, HasPreviousSummary),
                QuestCount, FormatDeltaSuffix(QuestCount, PrevQuestCount, HasPreviousSummary),
                unchangedTag);
        }
    }

    internal class RestoreState
    {
        public string LdPlayerDir { get; set; }
        public string AdbExe { get; set; }
        public int InstanceIndex { get; set; }
        public string ConfigPath { get; set; }
        public string Serial { get; set; }
        public bool WasEmulatorRunning { get; set; }
        public bool ChangedConfig { get; set; }
        public int OriginalAdbDebug { get; set; }
        public bool OriginalRootMode { get; set; }
        public bool OriginalStandaloneSysVmdk { get; set; }
        public bool ChangedProxy { get; set; }
        public string OriginalHttpProxy { get; set; }
        public bool AddedAdbReverse { get; set; }
        public int ReversePort { get; set; }
        public bool StartedReqableByUs { get; set; }
        public bool ChangedReqableProxySystem { get; set; }
        public bool OriginalReqableProxySystem { get; set; }
        public string ReqableCaptureConfigPath { get; set; }
        public bool SavedWindowsProxy { get; set; }
        public int OriginalWindowsProxyEnable { get; set; }
        public string OriginalWindowsProxyServer { get; set; }
        public bool InstalledTempCert { get; set; }
        public bool InstalledPersistentCert { get; set; }
        public string InstalledCertFileName { get; set; }
        public string CreatedAt { get; set; }
    }

    internal class ProcessResult
    {
        public int ExitCode;
        public string StdOut;
        public string StdErr;
    }

    internal delegate void LogCallback(LogLevel level, string message);
    internal delegate void StageCallback(int progressPercent, string stageTitle, string userHint, PromptLevel level);

    internal class ExporterEngine
    {
        [DllImport("wininet.dll", SetLastError = true)]
        private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

        private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
        private const int INTERNET_OPTION_REFRESH = 37;
        private const string WinInetRegSubKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

        private static string[] GetServerPackages(FgoServer server)
        {
            switch (server)
            {
                case FgoServer.CN:
                    return new string[] { "com.bilibili.fatego", "com.bilibili.fatego.sharejoy" };
                case FgoServer.JP:
                    return new string[] { "com.aniplex.fategrandorder" };
                case FgoServer.NA:
                    return new string[] { "com.aniplex.fategrandorder.en" };
                case FgoServer.KR:
                    return new string[] { "com.netmarble.fgok" };
                default:
                    return new string[] { "com.xiaomeng.fategrandorder", "com.komoe.fgomycard", "com.aniplex.fategrandorder.tw" };
            }
        }

        public static string GetServerCode(FgoServer server)
        {
            switch (server)
            {
                case FgoServer.CN: return "cn";
                case FgoServer.JP: return "jp";
                case FgoServer.NA: return "na";
                case FgoServer.KR: return "kr";
                default: return "tw";
            }
        }

        public static string GetServerDisplayName(FgoServer server)
        {
            switch (server)
            {
                case FgoServer.CN: return "簡中服 (CN)";
                case FgoServer.JP: return "日服 (JP)";
                case FgoServer.NA: return "美服 (NA)";
                case FgoServer.KR: return "韓服 (KR)";
                default: return "繁中服 (TW)";
            }
        }

        private static readonly HashSet<string> SensitiveKeysGlobal = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "userId", "receiveUserId", "usk", "authKey", "secretKey",
            "session", "sessionId", "sessionKey", "token", "accessToken", "refreshToken",
            "sign", "md5str", "md5key", "appuid", "appname", "rksdkid", "rkchannel",
            "deviceinfo", "deviceId", "deviceid", "userAgent", "friendCode",
            "birthDay", "oldBirthDay", "email", "mail",
            "ip", "mac", "macId", "udid", "buvid"
        };

        private static readonly HashSet<string> SensitiveReplacedSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "user", "beforeBirthDay", "userPaymentLimit"
        };

        private static readonly HashSet<string> SensitiveUserGameKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "id", "message", "chargeRewardRecord", "firstgoldtime",
            "regtime", "mregtime", "lasttime", "zerotime"
        };

        private static readonly HashSet<string> SensitiveResponseKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "usk"
        };

        private readonly string _baseDir;
        private readonly string _stateFilePath;
        private readonly object _restoreLock = new object();
        private readonly object _runLogLock = new object();
        private readonly StringBuilder _currentRunLog = new StringBuilder();
        private bool _restored = false;
        private RestoreState _activeState = null;
        private volatile bool _cancelRequested = false;

        public LogCallback OnLog;
        public StageCallback OnStage;

        public ExporterEngine(string baseDir)
        {
            _baseDir = baseDir;
            _stateFilePath = Path.Combine(baseDir, "restore_state.json");
        }

        public static string SanitizeDiagnosticText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string s = text;
            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(userProfile))
                {
                    s = Regex.Replace(s, Regex.Escape(userProfile), "<USERPROFILE>", RegexOptions.IgnoreCase);
                }
            }
            catch { }
            s = Regex.Replace(s, @"[A-Za-z]:\\Users\\[^\\\r\n""'<>|]+", "<USERPROFILE>", RegexOptions.IgnoreCase);
            return s;
        }

        private void ResetCurrentRunLog()
        {
            lock (_runLogLock)
            {
                _currentRunLog.Length = 0;
            }
        }

        private void SaveCurrentRunLogRotated()
        {
            try
            {
                string content;
                lock (_runLogLock)
                {
                    if (_currentRunLog.Length == 0) return;
                    content = SanitizeDiagnosticText(_currentRunLog.ToString());
                }
                string logsDir = Path.Combine(_baseDir, "logs");
                Directory.CreateDirectory(logsDir);
                string fileName = "run_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log";
                WriteUtf8NoBom(Path.Combine(logsDir, fileName), content);

                // Keep only latest 5 diagnostic logs
                string[] existing = Directory.GetFiles(logsDir, "run_*.log");
                if (existing.Length > 5)
                {
                    Array.Sort(existing, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < existing.Length - 5; i++)
                    {
                        try { File.Delete(existing[i]); } catch { }
                    }
                }
            }
            catch { }
        }

        public bool HasPendingRestoreState()
        {
            return File.Exists(_stateFilePath);
        }

        public void RequestCancel()
        {
            _cancelRequested = true;
        }

        public bool IsCancelled()
        {
            return _cancelRequested;
        }

        private void CheckCancelled()
        {
            if (_cancelRequested)
            {
                throw new OperationCanceledException("使用者已取消執行。");
            }
        }

        private void EmitLog(LogLevel level, string msg)
        {
            try
            {
                lock (_runLogLock)
                {
                    _currentRunLog.Append('[').Append(DateTime.Now.ToString("HH:mm:ss")).Append("][").Append(level).Append("] ").AppendLine(msg ?? "");
                }
            }
            catch { }
            LogCallback cb = OnLog;
            if (cb != null)
            {
                cb(level, msg);
            }
        }

        private void EmitStage(int percent, string stageTitle, string userHint, PromptLevel level)
        {
            StageCallback cb = OnStage;
            if (cb != null)
            {
                cb(percent, stageTitle, userHint, level);
            }
        }

        public bool RunRestoreOnly(bool noRelaunch)
        {
            _restored = false;
            if (!File.Exists(_stateFilePath))
            {
                EmitStage(100, "無需還原", "目前沒有尚未還原的暫存設定 (restore_state.json)。", PromptLevel.Info);
                EmitLog(LogLevel.Warn, "找不到 restore_state.json，目前沒有需要還原的暫存狀態。");
                return true;
            }

            _activeState = LoadState(_stateFilePath);
            if (_activeState == null)
            {
                EmitStage(0, "還原失敗", "無法讀取 restore_state.json。", PromptLevel.Error);
                EmitLog(LogLevel.Error, "無法讀取 restore_state.json。");
                return false;
            }

            SafeRestoreAll(noRelaunch);
            EmitStage(100, "還原完成", "已將模擬器、憑證與代理設定還原為原始狀態。", PromptLevel.Success);
            return true;
        }

        public bool RunEmergencyNetworkCleanup(string explicitLdPlayerDir, int instanceIndex, bool noRelaunch)
        {
            _cancelRequested = false;
            _restored = false;
            _activeState = null;
            ResetCurrentRunLog();
            EmitStage(10, "急救還原：偵測模擬器與 ADB", "正在尋找目標雷電模擬器實例並連線 ADB...", PromptLevel.Working);
            EmitLog(LogLevel.Step, "開始執行「無狀態檔強制急救還原」（模擬器編號 " + instanceIndex + "）...");

            string ldDir = FindLdPlayerDir(explicitLdPlayerDir);
            if (string.IsNullOrEmpty(ldDir))
            {
                EmitStage(0, "急救還原失敗", "找不到雷電模擬器安裝路徑，請先在「程式路徑設定...」指定位置。", PromptLevel.Error);
                EmitLog(LogLevel.Error, "找不到雷電模擬器 (LDPlayer) 安裝路徑。");
                return false;
            }

            string ldConsole = Path.Combine(ldDir, "ldconsole.exe");
            string configPath = Path.Combine(ldDir, "vms", "config", string.Format("leidian{0}.config", instanceIndex));
            string adbExe = Path.Combine(ldDir, "adb.exe");
            if (!File.Exists(adbExe))
            {
                adbExe = FindPreferredAdbExe(ldDir, null);
            }
            if (string.IsNullOrEmpty(adbExe) || !File.Exists(adbExe))
            {
                EmitStage(0, "急救還原失敗", "找不到 adb.exe，無法連線至模擬器。", PromptLevel.Error);
                EmitLog(LogLevel.Error, "找不到 adb.exe（預期路徑: " + Path.Combine(ldDir, "adb.exe") + "）。");
                return false;
            }

            EmitLog(LogLevel.Info, "目標雷電模擬器: " + ldDir + " (編號 " + instanceIndex + ")");

            string portConflict = DetectAdbPortConflict(instanceIndex);
            if (!string.IsNullOrEmpty(portConflict))
            {
                int adbPort = 5555 + instanceIndex * 2;
                string conflictMsg = string.Format(
                    "偵測到雷電模擬器預設 ADB 連接埠 127.0.0.1:{0} 正被其他程式占用：{1}。\n這會導致模擬器無法建立 ADB 連線（顯示 offline）。\n請先關閉占用該連接埠的程式（或切換其他多開編號）後再重試。",
                    adbPort, portConflict);
                EmitStage(0, "ADB 連接埠被其他程式占用", conflictMsg.Replace("\n", " "), PromptLevel.Error);
                EmitLog(LogLevel.Error, conflictMsg);
                SaveCurrentRunLogRotated();
                return false;
            }

            bool wasRunning = IsEmulatorRunning(ldConsole, instanceIndex);
            string serial = null;
            bool configHasAdbEnabled = false;
            if (File.Exists(configPath))
            {
                try
                {
                    string preCfg = File.ReadAllText(configPath, Encoding.UTF8);
                    configHasAdbEnabled = (ReadJsonInt(preCfg, "basicSettings.adbDebug", 0) != 0);
                }
                catch { }
            }

            if (wasRunning && configHasAdbEnabled)
            {
                EmitStage(25, "急救還原：嘗試直連 ADB", "模擬器執行中且已開啟 ADB，正在直接連線...", PromptLevel.Working);
                serial = TryResolveOnlineSerialForRestore(adbExe, instanceIndex, null, 6);
            }

            bool tempEnabledConfig = false;
            RestoreState tempState = null;

            try
            {
                if (string.IsNullOrEmpty(serial))
                {
                    if (!File.Exists(configPath))
                    {
                        EmitStage(0, "急救還原失敗", "找不到模擬器設定檔 (" + Path.GetFileName(configPath) + ")，無法自動開啟 ADB。", PromptLevel.Error);
                        EmitLog(LogLevel.Error, "找不到模擬器設定檔: " + configPath);
                        return false;
                    }

                    EmitStage(30, "急救還原：自動暫時開啟 ADB / Root", "目前模擬器未連線 ADB，正在暫時開啟 ADB 偵錯並啟動模擬器以清除殘留代理...", PromptLevel.Working);
                    EmitLog(LogLevel.Info, "目標模擬器目前未連線 ADB（可能未開機或 ADB 偵錯關閉），將自動暫時啟用 ADB / Root 清理並於結束後還原原始設定。");

                    string cfgText = File.ReadAllText(configPath, Encoding.UTF8);
                    int origAdb = ReadJsonInt(cfgText, "basicSettings.adbDebug", 0);
                    bool origRoot = ReadJsonBool(cfgText, "basicSettings.rootMode", false);
                    bool origSys = ReadJsonBool(cfgText, "basicSettings.standaloneSysVmdk", false);

                    tempState = new RestoreState();
                    tempState.LdPlayerDir = ldDir;
                    tempState.AdbExe = adbExe;
                    tempState.InstanceIndex = instanceIndex;
                    tempState.ConfigPath = configPath;
                    tempState.WasEmulatorRunning = wasRunning;
                    tempState.OriginalAdbDebug = origAdb;
                    tempState.OriginalRootMode = origRoot;
                    tempState.OriginalStandaloneSysVmdk = origSys;
                    tempState.CreatedAt = DateTime.Now.ToString("o");
                    _activeState = tempState;

                    if (origAdb != 1 || !origRoot)
                    {
                        tempState.ChangedConfig = true;
                        SaveState(_stateFilePath, tempState);
                        tempEnabledConfig = true;

                        if (wasRunning)
                        {
                            EmitLog(LogLevel.Info, "正在關閉模擬器以套用暫時 ADB / Root 設定...");
                            QuitEmulatorAndWait(ldConsole, instanceIndex, 40);
                        }

                        WriteAndVerifyLdConfig(configPath, 1, true, null);
                        EmitLog(LogLevel.Info, "已暫時開啟 " + Path.GetFileName(configPath) + " 的 ADB 偵錯與 Root（原始值: adbDebug=" + origAdb + ", rootMode=" + origRoot.ToString().ToLowerInvariant() + "）。");
                    }

                    if (!IsEmulatorRunning(ldConsole, instanceIndex))
                    {
                        RunProcess(adbExe, "disconnect 127.0.0.1:" + (5555 + instanceIndex * 2), 4000);
                        EmitLog(LogLevel.Info, "正在啟動雷電模擬器進行急救清理...");
                        RunProcess(ldConsole, string.Format("launch --index {0}", instanceIndex), 15000);
                    }

                    EmitStage(48, "急救還原：等待模擬器開機與 ADB 就緒", "正在等待模擬器開機完成並連線 ADB...", PromptLevel.Working);
                    serial = WaitForEmulatorAdbAndBoot(adbExe, instanceIndex, 90);
                    tempState.Serial = serial;
                    if (tempEnabledConfig) SaveState(_stateFilePath, tempState);
                }

                EmitLog(LogLevel.Info, "已連線目標模擬器 ADB: " + serial);

                EmitStage(65, "急救還原：清除全域代理", "正在清空全部 5 個 Android 全域代理設定並寫入磁碟...", PromptLevel.Working);
                ClearAndroidGlobalProxy(adbExe, serial);
                EmitLog(LogLevel.Info, "已清空模擬器全部 5 個全域代理鍵（http_proxy / global_http_proxy_host / port / exclusion_list / pac_url）並執行 sync。");

                EmitStage(78, "急救還原：移除 ADB 通道轉發", "正在移除 " + serial + " 的全部 adb reverse 規則...", PromptLevel.Working);
                RunProcess(adbExe, string.Format("-s {0} reverse --remove-all", serial), 10000);
                EmitLog(LogLevel.Info, "已移除 " + serial + " 的全部 adb reverse 規則。");

                EmitStage(88, "急救還原：卸載暫時憑證", "正在嘗試卸載暫時系統憑證掛載 (tmpfs / APEX)...", PromptLevel.Working);
                UnmountTempCertsOnSerial(adbExe, serial);
                EmitLog(LogLevel.Info, "已嘗試卸載暫時系統憑證掛載 (tmpfs / Android 14 APEX)。");

                if (tempEnabledConfig)
                {
                    EmitStage(94, "急救還原：還原模擬器原始設定", "正在還原雷電模擬器原始 ADB / Root 設定...", PromptLevel.Working);
                    SafeRestoreAll(noRelaunch);
                }

                EmitStage(100, "急救還原完成！", "已清除模擬器全域代理、adb reverse 與暫時憑證掛載，並維持原始模擬器設定。", PromptLevel.Success);
                EmitLog(LogLevel.Success, "無狀態檔急救還原完成！");
                SaveCurrentRunLogRotated();
                return true;
            }
            catch (OperationCanceledException)
            {
                if (tempEnabledConfig) SafeRestoreAll(noRelaunch);
                EmitStage(0, "已取消急救還原", "已中止急救還原並回復原始設定。", PromptLevel.Warning);
                SaveCurrentRunLogRotated();
                return false;
            }
            catch (Exception ex)
            {
                if (tempEnabledConfig) SafeRestoreAll(noRelaunch);
                EmitStage(0, "急救還原失敗", "發生錯誤：" + ex.Message, PromptLevel.Error);
                EmitLog(LogLevel.Error, "急救還原失敗: " + ex.Message);
                SaveCurrentRunLogRotated();
                return false;
            }
        }

        public ExportResult RunSanitizeExistingFile(string inputPath, string outputDir)
        {
            ExportResult res = new ExportResult();
            res.Sanitized = true;

            try
            {
                if (!File.Exists(inputPath))
                {
                    throw new Exception("找不到指定的檔案: " + inputPath);
                }

                EmitStage(20, "讀取與驗證檔案", "正在解析 topLogin 檔案...", PromptLevel.Working);
                EmitLog(LogLevel.Step, "正在讀取並驗證 topLogin 檔案: " + inputPath);

                string rawText;
                string jsonText;
                if (!TryExtractAndDecodeTopLogin(inputPath, out rawText, out jsonText))
                {
                    throw new Exception("指定的檔案不是有效的 FGO topLogin 資料（缺少 userSvt / userItem / userSvtCollection）。");
                }

                EmitStage(60, "去敏處理中", "正在剔除所有帳號識別與憑證欄位...", PromptLevel.Working);
                int removedCount;
                string sanitizedJson = SanitizeTopLoginJson(jsonText, out removedCount);

                Directory.CreateDirectory(outputDir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string sanitizedTimestampFile = Path.Combine(outputDir, string.Format("fgo_toplogin_sanitized_{0}.json", stamp));
                string sanitizedLatestFile = Path.Combine(outputDir, "latest_toplogin_sanitized.json");

                TryLoadPreviousSummary(sanitizedLatestFile, res);

                WriteUtf8NoBom(sanitizedTimestampFile, sanitizedJson);
                WriteUtf8NoBom(sanitizedLatestFile, sanitizedJson);

                res.Success = true;
                res.RemovedSensitiveCount = removedCount;
                res.JsonLatestFile = sanitizedLatestFile;
                res.JsonTimestampFile = sanitizedTimestampFile;
                PopulateSummary(sanitizedJson, res);

                EmitStage(100, "去敏匯出完成", "已產出乾淨的 Chaldea JSON（未輸出原始抓包檔）。※ 安全提醒：檔案切勿任意外傳給第三方，如造成損失後果自負！", PromptLevel.Success);
                EmitLog(LogLevel.Success, "去敏完成！共剔除 " + removedCount + " 處敏感欄位，輸出至: " + sanitizedLatestFile);
                EmitLog(LogLevel.Info, "資料摘要：" + res.FormatSummaryLine());
                EmitLog(LogLevel.Warn, "【安全提醒】請妥善保管匯出檔案，切勿任意外傳給第三方；如造成任何損失，後果自負。");
            }
            catch (Exception ex)
            {
                res.Success = false;
                res.ErrorMessage = ex.Message;
                EmitStage(0, "執行失敗", ex.Message, PromptLevel.Error);
                EmitLog(LogLevel.Error, ex.Message);
            }
            return res;
        }

        public ExportResult RunExportFlow(ExporterOptions opts)
        {
            _cancelRequested = false;
            _restored = false;
            _activeState = null;
            ResetCurrentRunLog();

            ExportResult result = new ExportResult();
            result.Sanitized = opts.Sanitize;
            string tempExportedCertPath = null;
            LocalMitmProxy builtInProxy = null;

            try
            {
                bool useBuiltInProxy = (opts.CaptureMode == CaptureEngineMode.BuiltInProxy);
                EmitStage(5, "檢查環境與設定", useBuiltInProxy ? "正在偵測雷電模擬器並啟動內建輕量抓包代理..." : "正在偵測雷電模擬器與 Reqable 環境，請稍候...", PromptLevel.Working);

                // Ensure output directory exists (auto-create if missing)
                if (string.IsNullOrEmpty(opts.OutputDir))
                {
                    opts.OutputDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "exports");
                }
                Directory.CreateDirectory(opts.OutputDir);
                string serverCode = GetServerCode(opts.Server);
                string serverName = GetServerDisplayName(opts.Server);

                // Structured diagnostic header for fast troubleshooting
                TimeSpan tzOffset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
                string tzSign = tzOffset < TimeSpan.Zero ? "-" : "+";
                EmitLog(LogLevel.Info, string.Format("=== 環境診斷標頭 | FGOChaldeaSync {0} | OS={1} | UTC{2}{3:hh\\:mm} ===",
                    Program.AppVersion, Environment.OSVersion.VersionString, tzSign, tzOffset.Duration()));
                EmitLog(LogLevel.Info, "抓包引擎: " + (useBuiltInProxy ? "內建輕量代理（免裝 Reqable / adb reverse）" : "Reqable 備援模式"));
                EmitLog(LogLevel.Info, "目標伺服器: " + serverName);
                EmitLog(LogLevel.Info, "匯出資料夾: " + opts.OutputDir);
                EmitLog(LogLevel.Info, "匯出模式: " + (opts.Sanitize ? "去敏模式（剔除帳號識別資訊，不寫出原始抓包檔）" : "完整模式（原始抓包 .txt + 解碼 .json）"));
                if (opts.Server == FgoServer.JP || opts.Server == FgoServer.NA)
                {
                    EmitLog(LogLevel.Warn, "提醒：日服／美服官方客戶端可能有額外 SSL 校驗或模擬器偵測限制，若無法抓包請確認客戶端環境。");
                }

                // 1. Locate LDPlayer (and Reqable only in ReqableLegacy mode)
                string ldDir = FindLdPlayerDir(opts.LdPlayerDir);
                if (string.IsNullOrEmpty(ldDir))
                {
                    throw new Exception("找不到雷電模擬器 (LDPlayer) 安裝路徑，請確認已安裝雷電模擬器。");
                }
                string ldConsole = Path.Combine(ldDir, "ldconsole.exe");
                string configPath = Path.Combine(ldDir, "vms", "config", string.Format("leidian{0}.config", opts.InstanceIndex));
                if (!File.Exists(configPath))
                {
                    throw new Exception("找不到模擬器設定檔: " + configPath);
                }

                string adbExe = null;
                string reqableExe = null;
                string reqableDataDir = null;
                string reqableCertPath = null;
                string reqableCaptureDir = null;
                string reqableCaptureCfg = null;
                int proxyPort = 9000;
                string proxyHost = "127.0.0.1";
                string certFileName = null;

                // Capture sync signals for BuiltInProxy mode
                object captureLock = new object();
                ManualResetEvent builtInCapturedEvent = new ManualResetEvent(false);
                string builtInRaw = null;
                string builtInJson = null;
                string builtInSource = null;

                if (useBuiltInProxy)
                {
                    // Built-in proxy strictly uses LDPlayer's bundled adb.exe so no external ADB daemon kills adb reverse
                    adbExe = Path.Combine(ldDir, "adb.exe");
                    if (!File.Exists(adbExe))
                    {
                        adbExe = FindPreferredAdbExe(ldDir, null);
                    }

                    string domainsFile = Path.Combine(_baseDir, "proxy_domains.txt");
                    ProxyDomainPolicy domainPolicy = ProxyDomainPolicy.Load(domainsFile, EmitLog);
                    builtInProxy = new LocalMitmProxy(
                        domainPolicy,
                        EmitLog,
                        delegate(string raw, string json, string src)
                        {
                            lock (captureLock)
                            {
                                if (builtInJson == null)
                                {
                                    builtInRaw = raw;
                                    builtInJson = json;
                                    builtInSource = src;
                                    try { builtInCapturedEvent.Set(); } catch { }
                                }
                            }
                        },
                        null);
                    builtInProxy.Start();
                    proxyPort = builtInProxy.ListenPort;
                    proxyHost = "127.0.0.1";

                    tempExportedCertPath = builtInProxy.CertificateAuthority.ExportRootCertPemToTempFile();
                    reqableCertPath = tempExportedCertPath;
                    certFileName = builtInProxy.CertificateAuthority.AndroidCertFileName;

                    EmitLog(LogLevel.Info, "雷電模擬器路徑: " + ldDir + " (編號 " + opts.InstanceIndex + ")");
                    EmitLog(LogLevel.Info, "使用 ADB 執行檔: " + adbExe);
                    EmitLog(LogLevel.Info, "暫時 Root CA 憑證: 純記憶體私鑰（效期 -2d ~ +7d，公開檔暫存 %TEMP%，雜湊 " + certFileName + "）");
                }
                else
                {
                    reqableExe = FindReqableExe(opts.ReqableExe);
                    if (string.IsNullOrEmpty(reqableExe))
                    {
                        throw new Exception("找不到 Reqable.exe，請確認已安裝 Reqable（預設路徑 C:\\Program Files\\Reqable\\Reqable.exe）。");
                    }

                    string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    reqableDataDir = Path.Combine(appData, "Reqable");
                    reqableCertPath = Path.Combine(reqableDataDir, "certificate", "reqable-root.crt");
                    reqableCaptureDir = Path.Combine(reqableDataDir, "capture");
                    reqableCaptureCfg = Path.Combine(reqableDataDir, "config", "capture_config");
                    string reqablePrefsPath = Path.Combine(reqableDataDir, "Reqable", "shared_preferences.json");

                    adbExe = FindPreferredAdbExe(ldDir, reqablePrefsPath);

                    proxyPort = ReadReqableProxyPort(reqableCaptureCfg, 9000);
                    proxyHost = ResolveProxyHost(opts.ProxyHost, reqableDataDir);

                    string certSource = null;
                    string resolvedCertPath = TryResolveLocalReqableCert(reqableDataDir, reqableCertPath, out certSource, out tempExportedCertPath);
                    if (!string.IsNullOrEmpty(resolvedCertPath))
                    {
                        reqableCertPath = resolvedCertPath;
                        certFileName = ComputeAndroidCertHashOld(reqableCertPath) + ".0";
                    }

                    EmitLog(LogLevel.Info, "雷電模擬器路徑: " + ldDir + " (編號 " + opts.InstanceIndex + ")");
                    EmitLog(LogLevel.Info, "使用 ADB 執行檔: " + adbExe);
                    EmitLog(LogLevel.Info, "Reqable 執行檔: " + reqableExe + " (代理位址: " + proxyHost + ":" + proxyPort + ")");
                    if (!string.IsNullOrEmpty(certFileName))
                    {
                        EmitLog(LogLevel.Info, "Reqable CA 憑證來源: " + certSource + " (" + certFileName + ")");
                    }
                    else
                    {
                        EmitLog(LogLevel.Warn, "尚未找到本機 reqable-root.crt 或 Windows Reqable 憑證，將於啟動 Reqable 後嘗試透過本機代理自動取得。");
                    }
                }

                // Log ADB version for diagnostics
                try
                {
                    ProcessResult adbVer = RunProcess(adbExe, "version", 5000);
                    string vLine = ((adbVer.StdOut ?? "").Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length > 0)
                        ? (adbVer.StdOut ?? "").Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim()
                        : "unknown";
                    EmitLog(LogLevel.Info, "ADB 版本: " + vLine);
                }
                catch { }

                if (File.Exists(configPath))
                {
                    string portConflict = DetectAdbPortConflict(opts.InstanceIndex);
                    if (!string.IsNullOrEmpty(portConflict))
                    {
                        int adbPort = 5555 + opts.InstanceIndex * 2;
                        throw new Exception(string.Format(
                            "偵測到雷電模擬器預設 ADB 連接埠 127.0.0.1:{0} 正被其他程式占用：{1}。這會導致雷電模擬器無法建立 ADB 連線（顯示 offline），請先關閉該程式（或改用其他多開編號）後再重試。",
                            adbPort, portConflict));
                    }
                }

                // 2. Load existing restore state or create new state
                RestoreState state = null;
                if (File.Exists(_stateFilePath))
                {
                    state = LoadState(_stateFilePath);
                    if (state != null)
                    {
                        EmitLog(LogLevel.Warn, "偵測到先前的 restore_state.json，將沿用原始備份設定以便最後完整還原。");
                    }
                }

                bool wasRunning = IsEmulatorRunning(ldConsole, opts.InstanceIndex);
                string cfgText = File.ReadAllText(configPath, Encoding.UTF8);
                int curAdbDebug = ReadJsonInt(cfgText, "basicSettings.adbDebug", 0);
                bool curRootMode = ReadJsonBool(cfgText, "basicSettings.rootMode", false);
                bool curStandaloneSys = ReadJsonBool(cfgText, "basicSettings.standaloneSysVmdk", false);

                if (state == null)
                {
                    state = new RestoreState();
                    state.LdPlayerDir = ldDir;
                    state.AdbExe = adbExe;
                    state.InstanceIndex = opts.InstanceIndex;
                    state.ConfigPath = configPath;
                    state.WasEmulatorRunning = wasRunning;
                    state.OriginalAdbDebug = curAdbDebug;
                    state.OriginalRootMode = curRootMode;
                    state.OriginalStandaloneSysVmdk = curStandaloneSys;
                    state.ChangedConfig = false;
                    state.ChangedProxy = false;
                    state.AddedAdbReverse = false;
                    state.ReversePort = proxyPort;
                    state.StartedReqableByUs = false;
                    state.InstalledTempCert = false;
                    state.InstalledPersistentCert = false;
                    state.InstalledCertFileName = null;
                    state.CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                }
                else
                {
                    state.LdPlayerDir = ldDir;
                    state.AdbExe = adbExe;
                    state.InstanceIndex = opts.InstanceIndex;
                    state.ConfigPath = configPath;
                    state.ReversePort = proxyPort;
                }

                _activeState = state;
                SaveState(_stateFilePath, state);
                CheckCancelled();

                // 3. Step 1: Ensure ADB Debug & Root Mode enabled in LDPlayer config
                bool needConfigUpdate = (curAdbDebug == 0 || !curRootMode);
                if (needConfigUpdate)
                {
                    EmitStage(15, "[步驟 1/6] 準備雷電模擬器 (開啟 ADB 與 Root)", "正在自動開啟雷電模擬器 ADB 偵錯並重新啟動，請稍候（無須手動操作）...", PromptLevel.Working);
                    EmitLog(LogLevel.Step, "[1/6] 自動開啟雷電模擬器 ADB 偵錯與 Root 權限...");
                    if (wasRunning)
                    {
                        EmitLog(LogLevel.Info, "正在暫時關閉模擬器以套用設定...");
                        QuitEmulatorAndWait(ldConsole, opts.InstanceIndex, 40);
                    }

                    WriteAndVerifyLdConfig(configPath, 1, true, null);
                    state.ChangedConfig = true;
                    SaveState(_stateFilePath, state);

                    EmitLog(LogLevel.Info, "正在啟動雷電模擬器...");
                    RunProcess(ldConsole, string.Format("launch --index {0}", opts.InstanceIndex), 15000);
                }
                else if (!wasRunning)
                {
                    EmitStage(15, "[步驟 1/6] 啟動雷電模擬器", "正在啟動雷電模擬器，請稍候（無須手動操作）...", PromptLevel.Working);
                    EmitLog(LogLevel.Step, "[1/6] 啟動雷電模擬器...");
                    RunProcess(ldConsole, string.Format("launch --index {0}", opts.InstanceIndex), 15000);
                }
                else
                {
                    EmitStage(15, "[步驟 1/6] 連線雷電模擬器", "雷電模擬器已啟動，正在確認 ADB 連線...", PromptLevel.Working);
                    EmitLog(LogLevel.Step, "[1/6] 雷電模擬器已執行且已啟用 ADB 偵錯與 Root。");
                }

                // Wait for ADB & Android boot
                string serial = WaitForEmulatorAdbAndBoot(adbExe, opts.InstanceIndex, 90);
                if (!string.IsNullOrEmpty(serial))
                {
                    state.Serial = serial;
                    SaveState(_stateFilePath, state);
                }
                else
                {
                    serial = state.Serial;
                }
                EmitLog(LogLevel.Info, "ADB 已連線至模擬器: " + serial);
                LogEmulatorDiagnostics(adbExe, serial);
                CheckCancelled();

                // If Reqable legacy mode did not resolve CA cert locally yet, start Reqable first and fetch cert from proxy
                bool reqableStarted = false;
                if (!useBuiltInProxy && string.IsNullOrEmpty(certFileName))
                {
                    EmitStage(28, "[步驟 2/6] 啟動 Reqable 並自動取得 CA 憑證", "正在啟動 Reqable（已鎖定不更改 Windows 系統代理）以自動取得 CA 憑證，請稍候...", PromptLevel.Working);
                    EmitLog(LogLevel.Step, "本機尚未有 reqable-root.crt，先啟動 Reqable 並透過本機代理取得 CA 憑證...");
                    EnsureReqableRunningAndListening(reqableExe, reqableCaptureDir, reqableCaptureCfg, proxyPort, state);
                    SaveState(_stateFilePath, state);
                    reqableStarted = true;
                    CheckCancelled();

                    string downloadedPath = TryDownloadReqableCertFromProxy(proxyPort, null);
                    if (string.IsNullOrEmpty(downloadedPath))
                    {
                        downloadedPath = ExportReqableCertFromWindowsStore(null);
                    }
                    if (string.IsNullOrEmpty(downloadedPath))
                    {
                        throw new Exception(
                            "找不到 Reqable CA 憑證，且無法從 Windows 憑證存放區或本機代理自動取得。" +
                            "請先開啟 Reqable → 點上方「證書」→「安裝證書」完成 Windows 憑證安裝後再重試。");
                    }
                    tempExportedCertPath = downloadedPath;
                    reqableCertPath = downloadedPath;
                    certFileName = ComputeAndroidCertHashOld(reqableCertPath) + ".0";
                    EmitLog(LogLevel.Info, "已透過 Reqable 自動取得 CA 憑證並暫存於 %TEMP% (" + certFileName + ")");
                }

                // 4. Step 2: Install CA certificate into emulator
                string caLabel = useBuiltInProxy ? "暫時 CA" : "Reqable CA";
                EmitStage(32, "[步驟 2/6] 安裝 " + caLabel + " 系統憑證", "正在自動掛載系統憑證至模擬器，請稍候（無須手動操作）...", PromptLevel.Working);
                EmitLog(LogLevel.Step, "[2/6] 檢查並自動安裝 " + caLabel + " 系統憑證...");
                bool certInstalled = EnsureReqableCertInstalled(adbExe, serial, reqableCertPath, certFileName, ldConsole, configPath, state);
                if (!string.IsNullOrEmpty(tempExportedCertPath))
                {
                    try { if (File.Exists(tempExportedCertPath)) File.Delete(tempExportedCertPath); } catch { }
                    tempExportedCertPath = null;
                }
                if (!certInstalled)
                {
                    throw new Exception("無法在模擬器中安裝 " + caLabel + " 系統憑證。");
                }
                serial = state.Serial;
                CheckCancelled();

                // 5. Step 3: Ensure proxy ready (Built-in adb reverse OR Reqable legacy)
                if (useBuiltInProxy)
                {
                    EmitStage(46, "[步驟 3/6] 建立本機 adb reverse 通道", "正在透過 adb reverse 連結模擬器與內建輕量代理 (127.0.0.1:" + proxyPort + ")...", PromptLevel.Working);
                    EmitLog(LogLevel.Step, "[3/6] 建立 adb reverse tcp:" + proxyPort + " tcp:" + proxyPort + " 通道（不觸發防火牆、不動 Windows 代理）...");

                    state.AddedAdbReverse = true;
                    state.ReversePort = proxyPort;
                    SaveState(_stateFilePath, state);

                    ProcessResult revRes = RunProcess(adbExe, string.Format("-s {0} reverse tcp:{1} tcp:{1}", serial, proxyPort), 10000);
                    if (revRes.ExitCode != 0)
                    {
                        throw new Exception("建立 adb reverse 通道失敗: " + revRes.StdErr);
                    }
                    EmitLog(LogLevel.Info, "adb reverse 通道就緒 (127.0.0.1:" + proxyPort + ")。");
                    CheckCancelled();
                }
                else if (!reqableStarted)
                {
                    EmitStage(46, "[步驟 3/6] 啟動 Reqable 抓包代理", "正在啟動 Reqable（已鎖定不更改 Windows 系統代理），請稍候...", PromptLevel.Working);
                    EmitLog(LogLevel.Step, "[3/6] 啟動 Reqable 並確認抓包代理運作中（不更改 Windows 系統代理）...");
                    EnsureReqableRunningAndListening(reqableExe, reqableCaptureDir, reqableCaptureCfg, proxyPort, state);
                    SaveState(_stateFilePath, state);
                    CheckCancelled();
                }
                else
                {
                    EmitStage(46, "[步驟 3/6] Reqable 抓包代理就緒", "Reqable 已於稍早啟動並正在監聽連接埠 " + proxyPort + "。", PromptLevel.Working);
                    EmitLog(LogLevel.Info, "[3/6] Reqable 抓包代理已就緒 (連接埠 " + proxyPort + ")。");
                }

                // 6. Step 4: Configure Android global proxy
                string proxyAddr = proxyHost + ":" + proxyPort;
                EmitStage(58, "[步驟 4/6] 設定模擬器代理並驗證連線", "正在套用模擬器全域代理 " + proxyAddr + " 並測試連線...", PromptLevel.Working);
                EmitLog(LogLevel.Step, "[4/6] 自動設定模擬器全域代理為 " + proxyAddr + "...");
                if (!state.ChangedProxy)
                {
                    ProcessResult proxyGet = RunProcess(adbExe, string.Format("-s {0} shell settings get global http_proxy", serial), 10000);
                    string origProxy = (proxyGet.StdOut ?? "").Trim();
                    if (IsStaleReqableProxy(origProxy, proxyHost, proxyPort) || IsStaleLoopbackProxy(origProxy))
                    {
                        EmitLog(LogLevel.Warn, "偵測到模擬器先前殘留本機代理 (" + origProxy + ")，結束還原時將徹底清除而非寫回殘留設定。");
                        origProxy = "";
                    }
                    state.OriginalHttpProxy = origProxy;
                    state.ChangedProxy = true;
                }
                SaveState(_stateFilePath, state);

                ProcessResult setProxyRes = RunProcess(adbExe, string.Format("-s {0} shell settings put global http_proxy {1}", serial, proxyAddr), 10000);
                if (setProxyRes.ExitCode != 0)
                {
                    throw new Exception("設定模擬器代理失敗: " + setProxyRes.StdErr);
                }
                EmitLog(LogLevel.Info, "模擬器全域代理已設定為 " + proxyAddr + "（原始設定: " + (string.IsNullOrEmpty(state.OriginalHttpProxy) ? "null" : state.OriginalHttpProxy) + "）");

                ProbeProxyFromEmulator(adbExe, serial, proxyHost, proxyPort, useBuiltInProxy);
                CheckCancelled();

                // 7. Step 5: Detect & Launch FGO for selected server and wait for user to enter game
                EmitStage(68, "[步驟 5/6] 啟動 FGO " + serverName + " 並等待登入", "正在自動啟動 FGO " + serverName + "...", PromptLevel.Working);
                EmitLog(LogLevel.Step, "[5/6] 啟動 FGO " + serverName + " 並監聽登入封包 (toplogin)...");
                string fgoPkg = DetectFgoPackage(adbExe, serial, opts.Server, opts.FgoPackage);
                if (string.IsNullOrEmpty(fgoPkg))
                {
                    string otherServers = DetectOtherInstalledFgoServers(adbExe, serial, opts.Server);
                    if (!string.IsNullOrEmpty(otherServers))
                    {
                        throw new Exception("在模擬器中找不到 FGO " + serverName + " 應用程式，但偵測到模擬器內安裝了：" + otherServers + "。\n請將上方的「遊戲伺服器」切換為對應區服後再試。");
                    }
                    throw new Exception("在模擬器中找不到 FGO " + serverName + " 應用程式（預期套件：" + string.Join(" / ", GetServerPackages(opts.Server)) + "），請確認已安裝或選擇正確的伺服器。");
                }
                EmitLog(LogLevel.Info, "偵測到 FGO " + serverName + " 套件: " + fgoPkg);

                DateTime captureStartTime = DateTime.Now;
                HashSet<string> existingFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!useBuiltInProxy && !string.IsNullOrEmpty(reqableCaptureDir) && Directory.Exists(reqableCaptureDir))
                {
                    string[] oldFiles = Directory.GetFiles(reqableCaptureDir, "*.reqable");
                    for (int i = 0; i < oldFiles.Length; i++)
                    {
                        existingFiles.Add(oldFiles[i]);
                    }
                }

                LaunchFgoApp(ldConsole, opts.InstanceIndex, adbExe, serial, fgoPkg);

                EmitStage(
                    72,
                    opts.AutoEnterGame
                        ? "[步驟 5/6] 全自動進入 FGO 遊戲並等待登入封包"
                        : "[步驟 5/6] 等待手動操作：進入 FGO 遊戲主畫面",
                    opts.AutoEnterGame
                        ? "已啟動 FGO，正在偵測畫面並自動點擊進入遊戲（若出現帳號登入／版本更新視窗請手動操作，剩餘 " + opts.TimeoutSeconds + " 秒）..."
                        : "【需要手動操作】請到雷電模擬器中點擊進入 FGO 遊戲，直到出現公告或主畫面（地球儀）！程式會自動偵測登入資料（剩餘 " + opts.TimeoutSeconds + " 秒）。",
                    opts.AutoEnterGame ? PromptLevel.Working : PromptLevel.ActionRequired);

                string capturedRaw;
                string capturedJson;
                string capturedSourceFile;
                bool captured;
                if (useBuiltInProxy)
                {
                    captured = WaitForTopLoginFromBuiltInProxy(
                        adbExe,
                        serial,
                        fgoPkg,
                        opts.AutoEnterGame,
                        builtInCapturedEvent,
                        captureLock,
                        delegate() { return builtInRaw; },
                        delegate() { return builtInJson; },
                        delegate() { return builtInSource; },
                        opts.TimeoutSeconds,
                        out capturedRaw,
                        out capturedJson,
                        out capturedSourceFile);
                }
                else
                {
                    captured = WaitForTopLoginCapture(
                        adbExe,
                        serial,
                        fgoPkg,
                        opts.AutoEnterGame,
                        reqableCaptureDir,
                        captureStartTime,
                        existingFiles,
                        opts.TimeoutSeconds,
                        out capturedRaw,
                        out capturedJson,
                        out capturedSourceFile);
                }
                try { builtInCapturedEvent.Close(); } catch { }

                if (!captured)
                {
                    throw new Exception("在 " + opts.TimeoutSeconds + " 秒內未偵測到 FGO topLogin 登入資料，請確認遊戲有正常登入至主畫面。");
                }

                // 8. Step 6: Export Chaldea-compatible files
                EmitStage(86, "[步驟 6/6] 解碼與匯出 Chaldea 檔案", "已擷取到 topLogin 資料！正在匯出 Chaldea 格式檔案，請稍候...", PromptLevel.Working);
                EmitLog(LogLevel.Step, "[6/6] 偵測到 topLogin 資料！正在解碼並匯出 Chaldea 格式檔案...");

                Directory.CreateDirectory(opts.OutputDir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");

                if (opts.Sanitize)
                {
                    EmitLog(LogLevel.Info, "已啟用去敏模式：正在剔除帳號識別／憑證資訊，且不會寫出原始抓包檔...");
                    int removedCount;
                    string sanitizedJson = SanitizeTopLoginJson(capturedJson, out removedCount);

                    string sanitizedTimestampFile = Path.Combine(opts.OutputDir, string.Format("fgo_{0}_toplogin_sanitized_{1}.json", serverCode, stamp));
                    string sanitizedLatestFile = Path.Combine(opts.OutputDir, string.Format("latest_{0}_toplogin_sanitized.json", serverCode));

                    TryLoadPreviousSummary(sanitizedLatestFile, result);

                    WriteUtf8NoBom(sanitizedTimestampFile, sanitizedJson);
                    WriteUtf8NoBom(sanitizedLatestFile, sanitizedJson);

                    result.RemovedSensitiveCount = removedCount;
                    result.JsonLatestFile = sanitizedLatestFile;
                    result.JsonTimestampFile = sanitizedTimestampFile;
                    PopulateSummary(sanitizedJson, result);

                    EmitLog(LogLevel.Success, "去敏匯出完成！已剔除 " + removedCount + " 處敏感欄位。");
                    EmitLog(LogLevel.Info, "最新檔: " + sanitizedLatestFile);
                    EmitLog(LogLevel.Info, "備份檔: " + sanitizedTimestampFile);
                }
                else
                {
                    string rawTimestampFile = Path.Combine(opts.OutputDir, string.Format("fgo_{0}_toplogin_chaldea_{1}.txt", serverCode, stamp));
                    string jsonTimestampFile = Path.Combine(opts.OutputDir, string.Format("fgo_{0}_toplogin_decoded_{1}.json", serverCode, stamp));
                    string rawLatestFile = Path.Combine(opts.OutputDir, string.Format("latest_{0}_toplogin_chaldea.txt", serverCode));
                    string jsonLatestFile = Path.Combine(opts.OutputDir, string.Format("latest_{0}_toplogin_chaldea.json", serverCode));

                    TryLoadPreviousSummary(jsonLatestFile, result);

                    WriteUtf8NoBom(rawTimestampFile, capturedRaw);
                    WriteUtf8NoBom(rawLatestFile, capturedRaw);
                    WriteUtf8NoBom(jsonTimestampFile, capturedJson);
                    WriteUtf8NoBom(jsonLatestFile, capturedJson);

                    result.RawLatestFile = rawLatestFile;
                    result.RawTimestampFile = rawTimestampFile;
                    result.JsonLatestFile = jsonLatestFile;
                    result.JsonTimestampFile = jsonTimestampFile;
                    PopulateSummary(capturedJson, result);

                    EmitLog(LogLevel.Success, "完整匯出完成！");
                    EmitLog(LogLevel.Info, "原始抓包檔: " + rawLatestFile);
                    EmitLog(LogLevel.Info, "解碼 JSON:  " + jsonLatestFile);
                }

                EmitLog(LogLevel.Info, "資料摘要：" + result.FormatSummaryLine());

                result.Success = true;
            }
            catch (OperationCanceledException)
            {
                result.Success = false;
                result.Cancelled = true;
                result.ErrorMessage = "已取消執行。";
                EmitLog(LogLevel.Warn, "使用者取消執行，正在自動還原所有設定...");
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
                EmitLog(LogLevel.Error, "執行過程發生錯誤: " + ex.Message);
            }
            finally
            {
                if (builtInProxy != null)
                {
                    try
                    {
                        List<string> passthrough = builtInProxy.GetPassthroughHostsSnapshot();
                        EmitLog(LogLevel.Info, string.Format("[Proxy] 連線統計：FGO 解密成功={0}｜失敗={1}｜非 FGO 直通連線={2}",
                            builtInProxy.MitmSuccessCount, builtInProxy.MitmFailureCount, builtInProxy.PassthroughConnectionCount));
                        if (passthrough.Count > 0)
                        {
                            int show = Math.Min(15, passthrough.Count);
                            EmitLog(LogLevel.Info, "[Proxy] 直通網域清單（前 " + show + " 個）：" + string.Join(", ", passthrough.GetRange(0, show).ToArray()));
                        }
                        builtInProxy.Dispose();
                        EmitLog(LogLevel.Info, "[Proxy] 已停止內建代理並銷毀記憶體暫時 Root CA 私鑰。");
                    }
                    catch { }
                }
                if (!string.IsNullOrEmpty(tempExportedCertPath))
                {
                    try { if (File.Exists(tempExportedCertPath)) File.Delete(tempExportedCertPath); } catch { }
                    tempExportedCertPath = null;
                }
                EmitStage(93, "自動還原環境設定中", "正在自動清除代理、移除系統憑證並還原雷電模擬器原始設定，請勿強制關閉...", PromptLevel.Working);
                SafeRestoreAll(opts.NoRelaunch);
                SaveCurrentRunLogRotated();

                if (result.Success)
                {
                    string mainFile = opts.Sanitize ? result.JsonLatestFile : result.RawLatestFile;
                    EmitLog(LogLevel.Warn, "【安全提醒】請妥善保管匯出檔案，切勿任意外傳給第三方；如造成任何帳號或資料損失，後果自負。");
                    EmitStage(
                        100,
                        "匯出完成，所有設定已還原！",
                        string.Format("已完成 {0} 匯出（從者/禮裝 {1} 筆、道具 {2} 種、關卡 {3} 筆），檔案：{4}。※ 切勿將檔案外傳給第三方，如造成損失後果自負！",
                            GetServerDisplayName(opts.Server), result.ServantCount, result.ItemCount, result.QuestCount, Path.GetFileName(mainFile)),
                        PromptLevel.Success);
                }
                else if (result.Cancelled)
                {
                    EmitStage(0, "已取消並完成還原", "已中止本次流程，並將模擬器、憑證與代理設定還原為原始狀態。", PromptLevel.Warning);
                }
                else
                {
                    EmitStage(0, "匯出失敗（已還原設定）", "發生錯誤：" + result.ErrorMessage + "（已自動還原模擬器與代理設定）", PromptLevel.Error);
                }
            }

            return result;
        }

        private bool EnsureReqableCertInstalled(
            string adbExe,
            string serial,
            string reqableCertPath,
            string certFileName,
            string ldConsole,
            string configPath,
            RestoreState state)
        {
            string checkCmd = string.Format(
                "-s {0} shell \"if [ -d /apex/com.android.conscrypt/cacerts ]; then if [ -e /apex/com.android.conscrypt/cacerts/{1} ]; then echo PRESENT_APEX; fi; else if [ -e /system/etc/security/cacerts/{1} ]; then echo PRESENT_SYS; fi; fi\"",
                serial, certFileName);
            ProcessResult chk = RunProcess(adbExe, checkCmd, 10000);
            string chkOut = chk.StdOut ?? "";
            if (chk.ExitCode == 0 &&
                (chkOut.IndexOf("PRESENT_APEX", StringComparison.Ordinal) >= 0 ||
                 chkOut.IndexOf("PRESENT_SYS", StringComparison.Ordinal) >= 0))
            {
                EmitLog(LogLevel.Info, "模擬器系統憑證區已存在 " + certFileName + "，略過安裝。");
                return true;
            }

            string remoteTmpCert = "/data/local/tmp/" + certFileName;
            ProcessResult pushRes = RunProcess(adbExe, string.Format("-s {0} push \"{1}\" {2}", serial, reqableCertPath, remoteTmpCert), 15000);
            if (pushRes.ExitCode != 0)
            {
                EmitLog(LogLevel.Error, "推送憑證到模擬器失敗: " + pushRes.StdErr);
                return false;
            }

            // Method A: tmpfs overlay mount (with full Android 14+ Conscrypt APEX & zygote/app mount-namespace injection)
            string script =
                "set -e\n" +
                "mkdir -p /data/local/tmp/reqable-ca-copy\n" +
                "chmod 700 /data/local/tmp/reqable-ca-copy\n" +
                "rm -rf /data/local/tmp/reqable-ca-copy/*\n" +
                "IS_APEX=0\n" +
                "if [ -d \"/apex/com.android.conscrypt/cacerts\" ]; then\n" +
                "  IS_APEX=1\n" +
                "  cp /apex/com.android.conscrypt/cacerts/* /data/local/tmp/reqable-ca-copy/\n" +
                "else\n" +
                "  cp /system/etc/security/cacerts/* /data/local/tmp/reqable-ca-copy/\n" +
                "fi\n" +
                "mount -t tmpfs tmpfs /system/etc/security/cacerts\n" +
                "mv /data/local/tmp/reqable-ca-copy/* /system/etc/security/cacerts/\n" +
                "cp " + remoteTmpCert + " /system/etc/security/cacerts/" + certFileName + "\n" +
                "chown root:root /system/etc/security/cacerts/*\n" +
                "chmod 644 /system/etc/security/cacerts/*\n" +
                "chcon u:object_r:system_file:s0 /system/etc/security/cacerts/ 2>/dev/null || true\n" +
                "chcon u:object_r:system_file:s0 /system/etc/security/cacerts/* 2>/dev/null || true\n" +
                "if [ \"$IS_APEX\" = \"1\" ]; then\n" +
                "  mount --bind /system/etc/security/cacerts /apex/com.android.conscrypt/cacerts\n" +
                "  ZYGOTE_PID=$(pidof zygote 2>/dev/null || true)\n" +
                "  ZYGOTE64_PID=$(pidof zygote64 2>/dev/null || true)\n" +
                "  Z_PIDS=\"$ZYGOTE_PID $ZYGOTE64_PID\"\n" +
                "  for Z_PID in $Z_PIDS; do\n" +
                "    if [ -n \"$Z_PID\" ]; then\n" +
                "      nsenter --mount=/proc/$Z_PID/ns/mnt -- /bin/mount --bind /system/etc/security/cacerts /apex/com.android.conscrypt/cacerts 2>/dev/null || \\\n" +
                "      nsenter -m/proc/$Z_PID/ns/mnt -- mount --bind /system/etc/security/cacerts /apex/com.android.conscrypt/cacerts 2>/dev/null || true\n" +
                "    fi\n" +
                "  done\n" +
                "  for Z_PID in $Z_PIDS; do\n" +
                "    if [ -n \"$Z_PID\" ]; then\n" +
                "      APP_PIDS=$(ps -o PID -P \"$Z_PID\" 2>/dev/null | grep -v PID || true)\n" +
                "      for PID in $APP_PIDS; do\n" +
                "        nsenter --mount=/proc/$PID/ns/mnt -- /bin/mount --bind /system/etc/security/cacerts /apex/com.android.conscrypt/cacerts 2>/dev/null || \\\n" +
                "        nsenter -m/proc/$PID/ns/mnt -- mount --bind /system/etc/security/cacerts /apex/com.android.conscrypt/cacerts 2>/dev/null || true\n" +
                "      done\n" +
                "    fi\n" +
                "  done\n" +
                "fi\n" +
                "rm -rf /data/local/tmp/reqable-ca-copy\n" +
                "rm -f " + remoteTmpCert + "\n";

            string localTmpSh = Path.Combine(Path.GetTempPath(), "fgo_reqable_cert_install.sh");
            WriteUtf8NoBom(localTmpSh, script);
            try
            {
                RunProcess(adbExe, string.Format("-s {0} push \"{1}\" /data/local/tmp/fgo_reqable_cert_install.sh", serial, localTmpSh), 10000);
                ProcessResult shRes = RunProcess(adbExe, string.Format("-s {0} shell \"su -c 'sh /data/local/tmp/fgo_reqable_cert_install.sh'; rm -f /data/local/tmp/fgo_reqable_cert_install.sh\"", serial), 25000);

                ProcessResult verify = RunProcess(adbExe, checkCmd, 10000);
                string verOut = verify.StdOut ?? "";
                bool apexOk = verify.ExitCode == 0 && verOut.IndexOf("PRESENT_APEX", StringComparison.Ordinal) >= 0;
                bool sysOk = verify.ExitCode == 0 && verOut.IndexOf("PRESENT_SYS", StringComparison.Ordinal) >= 0;
                if (apexOk || sysOk)
                {
                    state.InstalledTempCert = true;
                    state.InstalledCertFileName = certFileName;
                    SaveState(_stateFilePath, state);
                    EmitLog(LogLevel.Info, apexOk
                        ? "已透過記憶體掛載 (tmpfs + Android 14 APEX namespace) 安裝系統 CA 憑證，無須修改系統碟映像檔。"
                        : "已透過記憶體掛載 (tmpfs) 安裝系統 CA 憑證，無須修改系統碟映像檔。");
                    return true;
                }

                EmitLog(LogLevel.Warn, "tmpfs 掛載安裝憑證未成功 (" + (shRes.StdErr ?? "").Trim() + ")，改用系統碟可寫入模式...");
            }
            finally
            {
                try { if (File.Exists(localTmpSh)) File.Delete(localTmpSh); } catch { }
            }

            // Method B fallback: temporarily enable standaloneSysVmdk (writable system disk)
            CheckCancelled();
            EmitLog(LogLevel.Info, "正在啟用模擬器系統碟可寫入 (standaloneSysVmdk) 並重啟...");
            QuitEmulatorAndWait(ldConsole, state.InstanceIndex, 40);

            // Persist intent in restore_state.json BEFORE editing leidianX.config so even a mid-write/mid-reboot cancel restores standaloneSysVmdk
            state.ChangedConfig = true;
            state.InstalledCertFileName = certFileName;
            SaveState(_stateFilePath, state);

            string cfgText = File.ReadAllText(configPath, Encoding.UTF8);
            cfgText = SetJsonBool(cfgText, "basicSettings.standaloneSysVmdk", true);
            WriteUtf8NoBom(configPath, cfgText);

            CheckCancelled();
            RunProcess(ldConsole, string.Format("launch --index {0}", state.InstanceIndex), 15000);
            string newSerial = WaitForEmulatorAdbAndBoot(adbExe, state.InstanceIndex, 90);
            if (!string.IsNullOrEmpty(newSerial))
            {
                state.Serial = newSerial;
                SaveState(_stateFilePath, state);
            }
            else
            {
                newSerial = state.Serial;
            }

            if (string.IsNullOrEmpty(newSerial))
            {
                EmitLog(LogLevel.Error, "系統碟可寫入模式重啟後無法取得有效 ADB 序列號。");
                return false;
            }

            CheckCancelled();
            // Record persistent cert state BEFORE pushing/copying to /system so any mid-operation cancel still attempts cleanup on restore
            state.InstalledPersistentCert = true;
            state.InstalledCertFileName = certFileName;
            SaveState(_stateFilePath, state);

            ProcessResult pushRes2 = RunProcess(adbExe, string.Format("-s {0} push \"{1}\" {2}", newSerial, reqableCertPath, remoteTmpCert), 15000);
            if (pushRes2.ExitCode != 0)
            {
                // Cert was never pushed/copied to /system, clear persistent flag to avoid false alarm
                state.InstalledPersistentCert = false;
                SaveState(_stateFilePath, state);
                EmitLog(LogLevel.Error, "系統碟可寫入模式下推送憑證失敗: " + pushRes2.StdErr);
                return false;
            }

            string rwCmd = string.Format(
                "-s {0} shell \"su -c '(mount -o rw,remount /system 2>/dev/null || mount -o rw,remount / 2>/dev/null) && cp {1} /system/etc/security/cacerts/{2} && chown root:root /system/etc/security/cacerts/{2} && chmod 644 /system/etc/security/cacerts/{2} && (chcon u:object_r:system_file:s0 /system/etc/security/cacerts/{2} 2>/dev/null || true) && sync; rm -f {1}'\"",
                newSerial, remoteTmpCert, certFileName);
            RunProcess(adbExe, rwCmd, 15000);

            ProcessResult verify2 = RunProcess(
                adbExe,
                string.Format("-s {0} shell \"if [ -e /system/etc/security/cacerts/{1} ]; then echo EXISTS; else echo NOT_FOUND; fi\"", newSerial, certFileName),
                10000);
            string v2Out = verify2.StdOut ?? "";
            bool ok2 = verify2.ExitCode == 0 && v2Out.IndexOf("EXISTS", StringComparison.Ordinal) >= 0;
            if (ok2)
            {
                EmitLog(LogLevel.Info, "已寫入系統碟 CA 憑證 (" + certFileName + ")，將於匯出結束還原時自動刪除。");
            }
            else if (verify2.ExitCode == 0 && v2Out.IndexOf("NOT_FOUND", StringComparison.Ordinal) >= 0)
            {
                // Confirmed cert was never written to /system; avoid leaving a false persistent-cert flag
                state.InstalledPersistentCert = false;
                SaveState(_stateFilePath, state);
            }
            return ok2;
        }

        internal static string BuildEmulatorProxyProbeShellCommand(string proxyHost, int proxyPort)
        {
            string url = "http://" + proxyHost + ":" + proxyPort + "/";
            return
                "if command -v busybox >/dev/null 2>&1 && busybox --list 2>/dev/null | grep -q '^wget$'; then " +
                "busybox wget -T 3 -qO- " + url + " >/dev/null 2>&1 && echo PROBE_OK:busybox_wget || echo PROBE_FAIL:busybox_wget; " +
                "elif command -v toybox >/dev/null 2>&1 && toybox --list 2>/dev/null | grep -q '^wget$'; then " +
                "if command -v timeout >/dev/null 2>&1; then " +
                "timeout 3 toybox wget -O - " + url + " >/dev/null 2>&1 && echo PROBE_OK:toybox_wget || echo PROBE_FAIL:toybox_wget; " +
                "else " +
                "toybox wget -O - " + url + " >/dev/null 2>&1 && echo PROBE_OK:toybox_wget || echo PROBE_FAIL:toybox_wget; " +
                "fi; " +
                "elif command -v curl >/dev/null 2>&1; then " +
                "curl -sS --max-time 3 -o /dev/null " + url + " >/dev/null 2>&1 && echo PROBE_OK:curl || echo PROBE_FAIL:curl; " +
                "elif command -v nc >/dev/null 2>&1; then " +
                "printf 'GET / HTTP/1.1\\r\\nHost: localhost\\r\\nConnection: close\\r\\n\\r\\n' | nc -w 3 " + proxyHost + " " + proxyPort + " 2>/dev/null | grep -q 'HTTP/' && echo PROBE_OK:nc || echo PROBE_FAIL:nc; " +
                "elif command -v toybox >/dev/null 2>&1 && toybox --list 2>/dev/null | grep -q '^nc$'; then " +
                "printf 'GET / HTTP/1.1\\r\\nHost: localhost\\r\\nConnection: close\\r\\n\\r\\n' | toybox nc -w 3 " + proxyHost + " " + proxyPort + " 2>/dev/null | grep -q 'HTTP/' && echo PROBE_OK:toybox_nc || echo PROBE_FAIL:toybox_nc; " +
                "else " +
                "echo PROBE_NO_TOOL; " +
                "fi";
        }

        internal static void ParseProxyProbeOutput(string stdout, out string status, out string toolDisplay)
        {
            status = "UNKNOWN";
            toolDisplay = "";
            if (string.IsNullOrEmpty(stdout)) return;

            string[] lines = stdout.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith("PROBE_OK:", StringComparison.Ordinal))
                {
                    status = "OK";
                    toolDisplay = FormatProbeToolName(line.Substring("PROBE_OK:".Length).Trim());
                    return;
                }
                if (line.Equals("PROBE_NO_TOOL", StringComparison.Ordinal))
                {
                    status = "NO_TOOL";
                    toolDisplay = "";
                    return;
                }
                if (line.StartsWith("PROBE_FAIL:", StringComparison.Ordinal))
                {
                    status = "FAIL";
                    toolDisplay = FormatProbeToolName(line.Substring("PROBE_FAIL:".Length).Trim());
                    return;
                }
            }
        }

        private static string FormatProbeToolName(string rawTool)
        {
            if (string.IsNullOrEmpty(rawTool)) return "unknown";
            return rawTool.Replace('_', ' ');
        }

        private void ProbeProxyFromEmulator(string adbExe, string serial, string proxyHost, int proxyPort, bool useBuiltInProxy)
        {
            string proxyAddr = proxyHost + ":" + proxyPort;
            string probeShell = BuildEmulatorProxyProbeShellCommand(proxyHost, proxyPort);
            ProcessResult netChk = RunProcess(adbExe, string.Format("-s {0} shell \"{1}\"", serial, probeShell), 9000);

            string status;
            string toolDisplay;
            ParseProxyProbeOutput(netChk.StdOut, out status, out toolDisplay);

            if (status == "OK")
            {
                EmitLog(LogLevel.Info, "連線測試通過：模擬器可順利連線至本機代理 (" + proxyAddr + ") [探測工具: " + toolDisplay + "]。");
            }
            else if (status == "NO_TOOL")
            {
                EmitLog(LogLevel.Info, "模擬器未內建代理探測工具 (busybox wget / toybox wget / curl / nc)，屬環境差異，略過預檢並直接監聽（不影響正常匯出）。");
            }
            else if (status == "FAIL")
            {
                EmitLog(LogLevel.Warn, useBuiltInProxy
                    ? "模擬器透過 " + toolDisplay + " 連線至 " + proxyAddr + " 失敗（代理通道可能未就緒），將繼續嘗試監聽。"
                    : "模擬器透過 " + toolDisplay + " 連線至 " + proxyAddr + " 失敗，請確認防火牆允許 Reqable。");
            }
            else
            {
                EmitLog(LogLevel.Warn, useBuiltInProxy
                    ? "模擬器連線至 " + proxyAddr + " 探測逾時或未回傳預期結果，將繼續嘗試監聽。"
                    : "模擬器連線至 " + proxyAddr + " 測試逾時或未回傳預期結果，請確認防火牆允許 Reqable。");
            }
        }

        private void EnsureReqableRunningAndListening(string reqableExe, string captureDir, string captureConfigPath, int proxyPort, RestoreState state)
        {
            if (!state.SavedWindowsProxy)
            {
                int winEnable;
                string winServer;
                ReadWindowsSystemProxy(out winEnable, out winServer);
                state.SavedWindowsProxy = true;
                state.OriginalWindowsProxyEnable = winEnable;
                state.OriginalWindowsProxyServer = winServer;
                SaveState(_stateFilePath, state);
            }

            bool alreadyRunning = Process.GetProcessesByName("Reqable").Length > 0;
            if (!alreadyRunning)
            {
                if (File.Exists(captureConfigPath))
                {
                    try
                    {
                        string cfg = File.ReadAllText(captureConfigPath, Encoding.UTF8);
                        bool origProxySystem = ReadJsonBool(cfg, "proxySystem", false);
                        if (origProxySystem)
                        {
                            state.ChangedReqableProxySystem = true;
                            state.OriginalReqableProxySystem = origProxySystem;
                            state.ReqableCaptureConfigPath = captureConfigPath;
                            SaveState(_stateFilePath, state);

                            string updated = SetJsonBool(cfg, "proxySystem", false);
                            WriteUtf8NoBom(captureConfigPath, updated);
                            EmitLog(LogLevel.Info, "已暫時關閉 Reqable 的「系統代理 (proxySystem)」，避免影響 Windows 本機網路。");
                        }
                    }
                    catch (Exception ex)
                    {
                        EmitLog(LogLevel.Warn, "調整 Reqable proxySystem 設定失敗: " + ex.Message);
                    }
                }

                EmitLog(LogLevel.Info, "正在啟動 Reqable...");
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = reqableExe;
                psi.UseShellExecute = true;
                Process.Start(psi);
                state.StartedReqableByUs = true;
                SaveState(_stateFilePath, state);
            }
            else
            {
                EmitLog(LogLevel.Info, "Reqable 已在執行中。");
            }

            bool hinted = false;
            DateTime deadline = DateTime.Now.AddSeconds(60);
            while (DateTime.Now < deadline)
            {
                CheckCancelled();
                if (IsTcpPortListening(proxyPort))
                {
                    EmitLog(LogLevel.Info, "Reqable 代理已在連接埠 " + proxyPort + " 就緒。");
                    if (alreadyRunning)
                    {
                        VerifyReqableCaptureActive(captureDir, proxyPort);
                    }
                    return;
                }
                if (!hinted && (DateTime.Now > deadline.AddSeconds(-50)))
                {
                    EmitStage(48, "[步驟 3/6] 等待 Reqable 開啟抓包", "【需要手動操作】Reqable 尚未在連接埠 " + proxyPort + " 監聽，請在 Reqable 視窗點擊「開始抓包」按鈕。", PromptLevel.ActionRequired);
                    EmitLog(LogLevel.Warn, "Reqable 尚未在連接埠 " + proxyPort + " 監聽，請在 Reqable 視窗點擊「開始抓包」按鈕...");
                    hinted = true;
                }
                SleepCancellable(500);
            }
            throw new Exception("等待 Reqable 啟動代理連接埠 " + proxyPort + " 逾時。");
        }

        private void VerifyReqableCaptureActive(string captureDir, int proxyPort)
        {
            try
            {
                DateTime probeStart = DateTime.Now;
                bool sawNewFile = false;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://cert.reqable.com/");
                        req.Proxy = new WebProxy("127.0.0.1", proxyPort);
                        req.Timeout = 3000;
                        req.Method = "GET";
                        using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                        {
                            using (Stream s = resp.GetResponseStream())
                            {
                                if (s != null)
                                {
                                    byte[] buf = new byte[512];
                                    s.Read(buf, 0, buf.Length);
                                }
                            }
                        }
                    }
                    catch { }

                    SleepCancellable(600);
                    if (Directory.Exists(captureDir))
                    {
                        string[] files = Directory.GetFiles(captureDir, "*.reqable");
                        for (int i = 0; i < files.Length; i++)
                        {
                            try
                            {
                                if (File.GetLastWriteTime(files[i]) >= probeStart.AddSeconds(-1))
                                {
                                    sawNewFile = true;
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                    if (sawNewFile) break;
                }

                if (!sawNewFile)
                {
                    EmitLog(LogLevel.Warn, "Reqable 目前可能處於「暫停抓包」狀態！請確認 Reqable 視窗已開啟抓包 (綠色按鈕)。");
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        private bool WaitForTopLoginCapture(
            string adbExe,
            string serial,
            string fgoPkg,
            bool autoEnterGame,
            string captureDir,
            DateTime startTime,
            HashSet<string> existingFiles,
            int timeoutSeconds,
            out string rawContent,
            out string decodedJson,
            out string sourceFile)
        {
            rawContent = null;
            decodedJson = null;
            sourceFile = null;

            DateTime deadline = DateTime.Now.AddSeconds(timeoutSeconds);
            HashSet<string> checkedNonMatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DateTime lastUiTick = DateTime.MinValue;
            DateTime nextAutoTapTime = DateTime.Now.AddSeconds(5); // wait initial splash load
            int autoTapCount = 0;
            bool pausedForLoginUi = false;

            while (DateTime.Now < deadline)
            {
                CheckCancelled();

                if (Directory.Exists(captureDir))
                {
                    // Strategy 1: Match by req_raw-body containing key=toplogin
                    string[] reqFiles = Directory.GetFiles(captureDir, "*-req_raw-body.reqable");
                    for (int i = 0; i < reqFiles.Length; i++)
                    {
                        CheckCancelled();
                        string reqPath = reqFiles[i];
                        if (existingFiles.Contains(reqPath) || checkedNonMatch.Contains(reqPath)) continue;

                        DateTime lw;
                        try { lw = File.GetLastWriteTime(reqPath); } catch { continue; }
                        if (lw < startTime.AddSeconds(-2)) { checkedNonMatch.Add(reqPath); continue; }

                        string reqBody = TryReadTextShared(reqPath, 4096);
                        if (string.IsNullOrEmpty(reqBody)) continue;

                        if (reqBody.IndexOf("key=toplogin", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string prefix = reqPath.Substring(0, reqPath.Length - "-req_raw-body.reqable".Length);
                            string resExtract = prefix + "-res-extract-body.reqable";
                            string resRaw = prefix + "-res-raw-body.reqable";

                            EmitStage(82, "[步驟 5/6] 已偵測到登入封包！", "正在等待 FGO topLogin 完整回應寫入完成，請稍候...", PromptLevel.Working);
                            EmitLog(LogLevel.Info, "偵測到 topLogin 請求，已停止自動點擊，等待完整回應寫入磁碟...");

                            string targetRes = WaitForResponseFileReady(resExtract, resRaw, 30);
                            if (!string.IsNullOrEmpty(targetRes))
                            {
                                string rawText;
                                string jsonText;
                                if (TryExtractAndDecodeTopLogin(targetRes, out rawText, out jsonText))
                                {
                                    rawContent = rawText;
                                    decodedJson = jsonText;
                                    sourceFile = targetRes;
                                    return true;
                                }
                            }
                        }
                        else
                        {
                            checkedNonMatch.Add(reqPath);
                        }
                    }

                    // Strategy 2: Fallback check large new res-extract-body / res-raw-body files directly
                    List<string> candidateRes = new List<string>();
                    candidateRes.AddRange(Directory.GetFiles(captureDir, "*-res-extract-body.reqable"));
                    candidateRes.AddRange(Directory.GetFiles(captureDir, "*-res-raw-body.reqable"));
                    for (int i = 0; i < candidateRes.Count; i++)
                    {
                        CheckCancelled();
                        string resPath = candidateRes[i];
                        if (existingFiles.Contains(resPath) || checkedNonMatch.Contains(resPath)) continue;

                        FileInfo fi;
                        try { fi = new FileInfo(resPath); } catch { continue; }
                        if (fi.LastWriteTime < startTime.AddSeconds(-2)) { checkedNonMatch.Add(resPath); continue; }
                        if (fi.Length < 10000) continue;

                        if (!WaitUntilFileStable(resPath, 600, 10000)) continue;

                        string rawText;
                        string jsonText;
                        if (TryExtractAndDecodeTopLogin(resPath, out rawText, out jsonText))
                        {
                            rawContent = rawText;
                            decodedJson = jsonText;
                            sourceFile = resPath;
                            return true;
                        }
                        else
                        {
                            checkedNonMatch.Add(resPath);
                        }
                    }
                }

                // Smart screen-aware auto-tap to pass splash & title screen automatically
                if (autoEnterGame && DateTime.Now >= nextAutoTapTime)
                {
                    bool tapped = TrySmartAutoTapFgo(adbExe, serial, fgoPkg, ref autoTapCount, ref pausedForLoginUi);
                    nextAutoTapTime = DateTime.Now.AddSeconds(tapped ? 3.5 : 2.5);
                }

                if ((DateTime.Now - lastUiTick).TotalSeconds >= 1)
                {
                    int remaining = Math.Max(0, (int)(deadline - DateTime.Now).TotalSeconds);
                    if (autoEnterGame && !pausedForLoginUi)
                    {
                        EmitStage(
                            72,
                            "[步驟 5/6] 全自動進入 FGO 遊戲中",
                            string.Format("正在自動偵測模擬器畫面並點擊進入遊戲（已自動點擊 {0} 次，剩餘 {1} 秒；如遇帳號登入或更新彈窗請手動操作）。", autoTapCount, remaining),
                            PromptLevel.Working);
                    }
                    else if (autoEnterGame && pausedForLoginUi)
                    {
                        EmitStage(
                            72,
                            "[步驟 5/6] 需要手動操作：偵測到登入／系統視窗",
                            "【需要手動操作】模擬器目前顯示帳號登入或系統彈窗，已暫停自動點擊。請手動完成操作進入遊戲（剩餘 " + remaining + " 秒）。",
                            PromptLevel.ActionRequired);
                    }
                    else
                    {
                        EmitStage(
                            72,
                            "[步驟 5/6] 等待手動操作：進入 FGO 遊戲主畫面",
                            "【需要手動操作】請到雷電模擬器中點擊進入 FGO 遊戲，直到出現公告或主畫面（地球儀）！程式會自動偵測登入資料（剩餘 " + remaining + " 秒）。",
                            PromptLevel.ActionRequired);
                    }
                    lastUiTick = DateTime.Now;
                }

                SleepCancellable(400);
            }

            return false;
        }

        private bool TrySmartAutoTapFgo(string adbExe, string serial, string fgoPkg, ref int tapCount, ref bool pausedForLoginUi)
        {
            try
            {
                // 1. Check current focused window (compatible with Android 9 through Android 14)
                ProcessResult focusRes = RunProcess(adbExe, string.Format("-s {0} shell \"dumpsys window | grep -E 'mCurrentFocus|mFocusedApp'\"", serial), 5000);
                string focusOut = (focusRes.StdOut ?? "").Trim();

                if (string.IsNullOrEmpty(focusOut) ||
                    focusOut.IndexOf(fgoPkg, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    // Another app or system dialog is in front
                    if (!pausedForLoginUi)
                    {
                        pausedForLoginUi = true;
                        EmitLog(LogLevel.Warn, "偵測到前景非 FGO 主視窗，暫停自動點擊等待手動操作。");
                    }
                    return false;
                }

                bool isLoginOrDialog =
                    focusOut.IndexOf("Login", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    focusOut.IndexOf("Auth", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    focusOut.IndexOf("WebView", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    focusOut.IndexOf("Account", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    focusOut.IndexOf("Pay", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    focusOut.IndexOf("Permission", StringComparison.OrdinalIgnoreCase) >= 0;

                if (isLoginOrDialog)
                {
                    if (!pausedForLoginUi)
                    {
                        pausedForLoginUi = true;
                        EmitLog(LogLevel.Warn, "偵測到帳號登入或授權視窗 (" + focusOut + ")，已暫停自動點擊，請手動登入。");
                    }
                    return false;
                }

                if (pausedForLoginUi)
                {
                    pausedForLoginUi = false;
                    EmitLog(LogLevel.Info, "已回到 FGO 遊戲主畫面，恢復自動點擊偵測。");
                }

                // 2. Capture screenshot directly via adb exec-out screencap -p into memory
                byte[] pngBytes = RunProcessBytes(adbExe, string.Format("-s {0} exec-out screencap -p", serial), 6000);
                if (pngBytes == null || pngBytes.Length < 1000)
                {
                    return false;
                }

                int width = 0;
                int height = 0;
                bool isTapSafeScreen = false;

                using (MemoryStream ms = new MemoryStream(pngBytes))
                using (Bitmap bmp = new Bitmap(ms))
                {
                    width = bmp.Width;
                    height = bmp.Height;

                    // Sample a 12x8 grid across the main viewport (15%..85% X, 15%..85% Y)
                    double sumLuma = 0;
                    double sumLumaSq = 0;
                    int samples = 0;
                    for (int gx = 0; gx < 12; gx++)
                    {
                        int px = (int)(width * (0.15 + 0.70 * gx / 11.0));
                        for (int gy = 0; gy < 8; gy++)
                        {
                            int py = (int)(height * (0.15 + 0.70 * gy / 7.0));
                            Color c = bmp.GetPixel(px, py);
                            double luma = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
                            sumLuma += luma;
                            sumLumaSq += luma * luma;
                            samples++;
                        }
                    }

                    double avgLuma = sumLuma / samples;
                    double variance = (sumLumaSq / samples) - (avgLuma * avgLuma);

                    // Skip solid black loading screens (e.g. CONNECTING... Fou running) or solid white transitions
                    bool isBlackLoading = (avgLuma < 22.0 && variance < 250.0);
                    bool isWhiteFade = (avgLuma > 240.0 && variance < 180.0);

                    // Also check if top-left & top-right corners (10%, 10% and 90%, 10%) are pure black
                    // while center has a dark-blue confirmation dialog (e.g. "伺服器連線中斷" over pure black)
                    Color cTL = bmp.GetPixel((int)(width * 0.08), (int)(height * 0.10));
                    Color cTR = bmp.GetPixel((int)(width * 0.92), (int)(height * 0.10));
                    Color cBL = bmp.GetPixel((int)(width * 0.08), (int)(height * 0.85));
                    bool outerAllBlack = (cTL.R + cTL.G + cTL.B < 25) &&
                                         (cTR.R + cTR.G + cTR.B < 25) &&
                                         (cBL.R + cBL.G + cBL.B < 25);

                    // Title screen / splash / OP / announcements have rendered visuals (not black loading, not modal over black)
                    if (!isBlackLoading && !isWhiteFade && !outerAllBlack)
                    {
                        isTapSafeScreen = true;
                    }
                }

                if (!isTapSafeScreen || width <= 0 || height <= 0)
                {
                    return false;
                }

                // 3. Tap safe upper-center coordinate (50%, 32%):
                //    - Advances splash / OP / title screen ("TOUCH SCREEN")
                //    - Safely avoids bottom-left "Clear Cache" and lower dialog "Exit/Cancel" buttons
                int tapX = (int)(width * 0.50);
                int tapY = (int)(height * 0.32);
                ProcessResult tapRes = RunProcess(adbExe, string.Format("-s {0} shell input tap {1} {2}", serial, tapX, tapY), 5000);
                if (tapRes.ExitCode == 0)
                {
                    tapCount++;
                    EmitLog(LogLevel.Info, string.Format("畫面偵測就緒，已自動點擊安全區域 ({0}, {1}) [第 {2} 次]", tapX, tapY, tapCount));
                    return true;
                }
            }
            catch { }
            return false;
        }

        private string WaitForResponseFileReady(string resExtractPath, string resRawPath, int maxWaitSeconds)
        {
            DateTime deadline = DateTime.Now.AddSeconds(maxWaitSeconds);
            while (DateTime.Now < deadline)
            {
                CheckCancelled();
                if (File.Exists(resExtractPath))
                {
                    if (WaitUntilFileStable(resExtractPath, 800, 15000))
                    {
                        return resExtractPath;
                    }
                }
                SleepCancellable(300);
            }
            if (File.Exists(resRawPath) && WaitUntilFileStable(resRawPath, 800, 10000))
            {
                return resRawPath;
            }
            return null;
        }

        private bool WaitUntilFileStable(string path, int stableMs, int maxWaitMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            long lastLen = -1;
            long stableStart = -1;
            while (sw.ElapsedMilliseconds < maxWaitMs)
            {
                CheckCancelled();
                try
                {
                    FileInfo fi = new FileInfo(path);
                    if (!fi.Exists) return false;
                    long len = fi.Length;
                    if (len > 0 && len == lastLen)
                    {
                        if (stableStart < 0) stableStart = sw.ElapsedMilliseconds;
                        if (sw.ElapsedMilliseconds - stableStart >= stableMs)
                        {
                            return true;
                        }
                    }
                    else
                    {
                        lastLen = len;
                        stableStart = -1;
                    }
                }
                catch { }
                SleepCancellable(200);
            }
            return lastLen > 0;
        }

        public static bool TryExtractAndDecodeTopLogin(string path, out string rawContent, out string decodedJson)
        {
            rawContent = null;
            decodedJson = null;

            byte[] bytes = TryReadAllBytesShared(path);
            return TryExtractAndDecodeTopLoginBytes(bytes, out rawContent, out decodedJson);
        }

        public static bool TryExtractAndDecodeTopLoginBytes(byte[] bytes, out string rawContent, out string decodedJson)
        {
            rawContent = null;
            decodedJson = null;

            if (bytes == null || bytes.Length < 100) return false;

            if (bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
            {
                try
                {
                    using (MemoryStream ms = new MemoryStream(bytes))
                    using (GZipStream gz = new GZipStream(ms, CompressionMode.Decompress))
                    using (MemoryStream outMs = new MemoryStream())
                    {
                        gz.CopyTo(outMs);
                        bytes = outMs.ToArray();
                    }
                }
                catch { return false; }
            }

            string text = Encoding.UTF8.GetString(bytes).Trim();
            if (text.Length < 100) return false;

            string json = null;
            if (text.StartsWith("{"))
            {
                json = text;
            }
            else if (text.StartsWith("ey"))
            {
                try
                {
                    string unescaped = PercentDecodeAscii(text);
                    int mod4 = unescaped.Length % 4;
                    if (mod4 > 0) unescaped = unescaped + new string('=', 4 - mod4);
                    byte[] decodedBytes = Convert.FromBase64String(unescaped);
                    json = Encoding.UTF8.GetString(decodedBytes);
                }
                catch
                {
                    return false;
                }
            }
            else
            {
                return false;
            }

            if (string.IsNullOrEmpty(json) || !json.StartsWith("{")) return false;

            bool hasUserSvt = json.IndexOf("\"userSvt\"", StringComparison.Ordinal) >= 0;
            bool hasUserItem = json.IndexOf("\"userItem\"", StringComparison.Ordinal) >= 0;
            bool hasCollection = json.IndexOf("\"userSvtCollection\"", StringComparison.Ordinal) >= 0;
            if (!hasUserSvt || !hasUserItem || !hasCollection) return false;

            rawContent = text;
            decodedJson = json;
            return true;
        }

        private static string PercentDecodeAscii(string input)
        {
            StringBuilder sb = new StringBuilder(input.Length);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c == '%' && i + 2 < input.Length)
                {
                    int hi = HexVal(input[i + 1]);
                    int lo = HexVal(input[i + 2]);
                    if (hi >= 0 && lo >= 0)
                    {
                        sb.Append((char)((hi << 4) | lo));
                        i += 2;
                        continue;
                    }
                }
                if (c != '\r' && c != '\n' && c != ' ' && c != '\t')
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static int HexVal(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return -1;
        }

        public static string SanitizeTopLoginJson(string json, out int removedCount)
        {
            removedCount = 0;
            JavaScriptSerializer jss = new JavaScriptSerializer();
            jss.MaxJsonLength = int.MaxValue;
            object parsed = jss.DeserializeObject(json);
            Dictionary<string, object> root = parsed as Dictionary<string, object>;
            if (root == null)
            {
                throw new Exception("無法解析 topLogin JSON 進行去敏處理。");
            }

            if (root.Remove("sign")) removedCount++;

            List<Dictionary<string, object>> respList = GetDictArray(root, "response");
            for (int i = 0; i < respList.Count; i++)
            {
                Dictionary<string, object> respObj = respList[i];
                List<string> toDrop = new List<string>();
                foreach (string k in respObj.Keys)
                {
                    if (SensitiveResponseKeys.Contains(k)) toDrop.Add(k);
                }
                for (int j = 0; j < toDrop.Count; j++)
                {
                    if (respObj.Remove(toDrop[j])) removedCount++;
                }
            }

            if (root.ContainsKey("cache"))
            {
                Dictionary<string, object> cache = root["cache"] as Dictionary<string, object>;
                if (cache != null && cache.ContainsKey("replaced"))
                {
                    Dictionary<string, object> replaced = cache["replaced"] as Dictionary<string, object>;
                    if (replaced != null)
                    {
                        List<string> sectionsToDrop = new List<string>();
                        foreach (string k in replaced.Keys)
                        {
                            if (SensitiveReplacedSections.Contains(k)) sectionsToDrop.Add(k);
                        }
                        for (int i = 0; i < sectionsToDrop.Count; i++)
                        {
                            if (replaced.Remove(sectionsToDrop[i])) removedCount++;
                        }

                        List<Dictionary<string, object>> ugList = GetDictArray(replaced, "userGame");
                        for (int i = 0; i < ugList.Count; i++)
                        {
                            Dictionary<string, object> ug = ugList[i];
                            List<string> ugDrop = new List<string>();
                            foreach (string k in ug.Keys)
                            {
                                if (SensitiveUserGameKeys.Contains(k)) ugDrop.Add(k);
                            }
                            for (int j = 0; j < ugDrop.Count; j++)
                            {
                                if (ug.Remove(ugDrop[j])) removedCount++;
                            }
                            if (ug.ContainsKey("name"))
                            {
                                ug["name"] = "Anonymous";
                                removedCount++;
                            }
                            if (ug.ContainsKey("friendCode"))
                            {
                                ug["friendCode"] = "";
                                removedCount++;
                            }
                        }

                        List<Dictionary<string, object>> tblList = GetDictArray(replaced, "tblUserGame");
                        for (int i = 0; i < tblList.Count; i++)
                        {
                            Dictionary<string, object> tg = tblList[i];
                            List<string> tgDrop = new List<string>();
                            foreach (string k in tg.Keys)
                            {
                                if (SensitiveUserGameKeys.Contains(k) || k.Equals("name", StringComparison.OrdinalIgnoreCase))
                                {
                                    tgDrop.Add(k);
                                }
                            }
                            for (int j = 0; j < tgDrop.Count; j++)
                            {
                                if (tg.Remove(tgDrop[j])) removedCount++;
                            }
                        }
                    }
                }
            }

            StripSensitiveKeysRecursive(root, ref removedCount);

            if (root.ContainsKey("cache"))
            {
                Dictionary<string, object> cache2 = root["cache"] as Dictionary<string, object>;
                if (cache2 != null && cache2.ContainsKey("replaced"))
                {
                    Dictionary<string, object> replaced2 = cache2["replaced"] as Dictionary<string, object>;
                    if (replaced2 != null)
                    {
                        List<Dictionary<string, object>> ugList2 = GetDictArray(replaced2, "userGame");
                        for (int i = 0; i < ugList2.Count; i++)
                        {
                            ugList2[i]["friendCode"] = "";
                        }
                    }
                }
            }

            return jss.Serialize(root);
        }

        private static IList AsJsonArray(object value)
        {
            if (value == null) return null;
            return value as IList;
        }

        private static List<Dictionary<string, object>> GetDictArray(Dictionary<string, object> dict, string key)
        {
            List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
            if (dict == null || string.IsNullOrEmpty(key) || !dict.ContainsKey(key)) return result;
            IList list = AsJsonArray(dict[key]);
            if (list == null) return result;
            for (int i = 0; i < list.Count; i++)
            {
                Dictionary<string, object> item = list[i] as Dictionary<string, object>;
                if (item != null) result.Add(item);
            }
            return result;
        }

        private static void StripSensitiveKeysRecursive(object node, ref int removedCount)
        {
            Dictionary<string, object> dict = node as Dictionary<string, object>;
            if (dict != null)
            {
                List<string> keysToRemove = new List<string>();
                foreach (KeyValuePair<string, object> kv in dict)
                {
                    if (SensitiveKeysGlobal.Contains(kv.Key))
                    {
                        keysToRemove.Add(kv.Key);
                    }
                }
                for (int i = 0; i < keysToRemove.Count; i++)
                {
                    if (dict.Remove(keysToRemove[i])) removedCount++;
                }
                foreach (KeyValuePair<string, object> kv in dict)
                {
                    StripSensitiveKeysRecursive(kv.Value, ref removedCount);
                }
                return;
            }

            IList list = AsJsonArray(node);
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    StripSensitiveKeysRecursive(list[i], ref removedCount);
                }
            }
        }

        private static void PopulateSummary(string json, ExportResult res)
        {
            try
            {
                JavaScriptSerializer jss = new JavaScriptSerializer();
                jss.MaxJsonLength = int.MaxValue;
                Dictionary<string, object> root = jss.Deserialize<Dictionary<string, object>>(json);
                if (root != null && root.ContainsKey("cache"))
                {
                    Dictionary<string, object> cache = root["cache"] as Dictionary<string, object>;
                    if (cache != null && cache.ContainsKey("replaced"))
                    {
                        Dictionary<string, object> replaced = cache["replaced"] as Dictionary<string, object>;
                        if (replaced != null)
                        {
                            res.ServantCount = GetArrayCount(replaced, "userSvt");
                            res.ItemCount = GetArrayCount(replaced, "userItem");
                            res.CollectionCount = GetArrayCount(replaced, "userSvtCollection");
                            res.CommandCodeCount = GetArrayCount(replaced, "userCommandCode");
                            res.QuestCount = GetArrayCount(replaced, "userQuest");
                            List<Dictionary<string, object>> userGameList = GetDictArray(replaced, "userGame");
                            if (userGameList.Count > 0)
                            {
                                Dictionary<string, object> ug = userGameList[0];
                                if (ug.ContainsKey("name") && ug["name"] != null) res.MasterName = ug["name"].ToString();
                                if (ug.ContainsKey("lv") && ug["lv"] != null) res.MasterLv = ug["lv"].ToString();
                            }
                        }
                    }
                }
            }
            catch { }
        }

        internal static void TryLoadPreviousSummary(string previousJsonPath, ExportResult target)
        {
            if (target == null || string.IsNullOrEmpty(previousJsonPath)) return;
            target.HasPreviousSummary = false;
            try
            {
                if (!File.Exists(previousJsonPath)) return;
                FileInfo fi = new FileInfo(previousJsonPath);
                if (fi.Length <= 2 || fi.Length > 64 * 1024 * 1024) return;
                string json = File.ReadAllText(previousJsonPath, Encoding.UTF8);
                if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(json.Trim())) return;

                ExportResult prev = new ExportResult();
                PopulateSummary(json, prev);
                // Require at least one valid core count so empty/corrupt/old-format JSON degrades cleanly
                if (prev.ServantCount > 0 || prev.ItemCount > 0 || prev.CollectionCount > 0 || prev.QuestCount > 0)
                {
                    target.HasPreviousSummary = true;
                    target.PrevServantCount = prev.ServantCount;
                    target.PrevItemCount = prev.ItemCount;
                    target.PrevCollectionCount = prev.CollectionCount;
                    target.PrevCommandCodeCount = prev.CommandCodeCount;
                    target.PrevQuestCount = prev.QuestCount;
                }
            }
            catch
            {
                target.HasPreviousSummary = false;
            }
        }

        private static int GetArrayCount(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key)) return 0;
            IList list = AsJsonArray(dict[key]);
            return list != null ? list.Count : 0;
        }

        public void SafeRestoreAll(bool noRelaunch)
        {
            lock (_restoreLock)
            {
                if (_restored) return;
                _restored = true;
            }

            RestoreState st = _activeState;
            if (st == null && File.Exists(_stateFilePath))
            {
                st = LoadState(_stateFilePath);
            }
            if (st == null) return;

            EmitLog(LogLevel.Step, "正在自動還原雷電模擬器、憑證與代理設定...");

            string ldConsole = Path.Combine(st.LdPlayerDir, "ldconsole.exe");
            string adbExe = (!string.IsNullOrEmpty(st.AdbExe) && File.Exists(st.AdbExe))
                ? st.AdbExe
                : Path.Combine(st.LdPlayerDir, "adb.exe");

            // 1. Restore Android proxy, ADB reverse, and remove CA cert
            bool persistentCertPending = st.InstalledPersistentCert &&
                                         !string.IsNullOrEmpty(st.InstalledCertFileName) &&
                                         Regex.IsMatch(st.InstalledCertFileName, @"^[0-9a-fA-F]{8}\.0$");
            bool persistentCertCleaned = !persistentCertPending;

            string activeSerial = st.Serial;
            if (File.Exists(adbExe) && (st.ChangedProxy || st.AddedAdbReverse || st.InstalledTempCert || persistentCertPending))
            {
                // If cancelled mid-reboot (e.g. during Method B standaloneSysVmdk restart), wait briefly for ADB serial to come back online
                if (IsEmulatorRunning(ldConsole, st.InstanceIndex))
                {
                    string resolved = TryResolveOnlineSerialForRestore(adbExe, st.InstanceIndex, activeSerial, persistentCertPending ? 25 : 6);
                    if (!string.IsNullOrEmpty(resolved))
                    {
                        activeSerial = resolved;
                    }
                }
            }

            if (!string.IsNullOrEmpty(activeSerial) && File.Exists(adbExe))
            {
                if (st.ChangedProxy)
                {
                    try
                    {
                        if (string.IsNullOrEmpty(st.OriginalHttpProxy) ||
                            st.OriginalHttpProxy.Equals("null", StringComparison.OrdinalIgnoreCase) ||
                            st.OriginalHttpProxy == ":0" ||
                            IsStaleReqableProxy(st.OriginalHttpProxy, null, st.ReversePort > 0 ? st.ReversePort : 9000) ||
                            IsStaleLoopbackProxy(st.OriginalHttpProxy))
                        {
                            ClearAndroidGlobalProxy(adbExe, activeSerial);
                            EmitLog(LogLevel.Info, "已完整清除模擬器全域代理設定（含 http_proxy、global_http_proxy_host / port 並同步寫入磁碟）。");
                        }
                        else
                        {
                            RunProcess(adbExe, string.Format("-s {0} shell settings put global http_proxy {1}", activeSerial, st.OriginalHttpProxy), 10000);
                            RunProcess(adbExe, string.Format("-s {0} shell \"su -c 'sync' 2>/dev/null || sync\"", activeSerial), 10000);
                            EmitLog(LogLevel.Info, "已還原模擬器代理設定為: " + st.OriginalHttpProxy);
                        }
                    }
                    catch (Exception ex)
                    {
                        EmitLog(LogLevel.Warn, "還原模擬器代理時發生問題: " + ex.Message);
                    }
                }

                if (st.AddedAdbReverse)
                {
                    try
                    {
                        RunProcess(adbExe, string.Format("-s {0} reverse --remove tcp:{1}", activeSerial, st.ReversePort), 10000);
                        EmitLog(LogLevel.Info, "已移除 ADB 通道轉發 (tcp:" + st.ReversePort + ")。");
                    }
                    catch { }
                }

                if (persistentCertPending)
                {
                    try
                    {
                        string rmCmd = string.Format(
                            "-s {0} shell \"su -c '(mount -o rw,remount /system 2>/dev/null || mount -o rw,remount / 2>/dev/null || true); rm -f /system/etc/security/cacerts/{1} /data/local/tmp/{1}; sync'\"",
                            activeSerial, st.InstalledCertFileName);
                        RunProcess(adbExe, rmCmd, 15000);

                        // Explicit shell existence check distinguishes NOT_FOUND (deleted or never written) from ADB disconnect or STILL_EXISTS
                        ProcessResult chkGone = RunProcess(
                            adbExe,
                            string.Format("-s {0} shell \"if [ -e /system/etc/security/cacerts/{1} ]; then echo STILL_EXISTS; else echo NOT_FOUND; fi\"", activeSerial, st.InstalledCertFileName),
                            10000);
                        string chkOut = chkGone.StdOut ?? "";
                        if (chkGone.ExitCode == 0 && chkOut.IndexOf("NOT_FOUND", StringComparison.Ordinal) >= 0)
                        {
                            persistentCertCleaned = true;
                            st.InstalledPersistentCert = false;
                            SaveState(_stateFilePath, st);
                            EmitLog(LogLevel.Info, "已確認系統碟無殘留 Reqable CA 憑證: " + st.InstalledCertFileName);
                        }
                        else if (chkOut.IndexOf("STILL_EXISTS", StringComparison.Ordinal) >= 0)
                        {
                            EmitLog(LogLevel.Warn, "系統碟憑證 /system/etc/security/cacerts/" + st.InstalledCertFileName + " 仍存在，將保留 restore_state.json，請稍後在模擬器開啟並啟用 Root／系統碟可寫入時點擊「修復模擬器網路」。");
                        }
                        else
                        {
                            EmitLog(LogLevel.Warn, "無法透過 ADB 確認系統碟憑證 " + st.InstalledCertFileName + " 是否已移除，將保留 restore_state.json 供稍後點擊「修復模擬器網路」。");
                        }
                    }
                    catch (Exception ex)
                    {
                        EmitLog(LogLevel.Warn, "移除系統碟 Reqable CA 憑證時發生問題: " + ex.Message);
                    }
                }
                else if (st.InstalledTempCert)
                {
                    try
                    {
                        RunProcess(
                            adbExe,
                            string.Format(
                                "-s {0} shell \"su -c 'if [ -d /apex/com.android.conscrypt/cacerts ]; then for Z in $(pidof zygote 2>/dev/null) $(pidof zygote64 2>/dev/null); do nsenter --mount=/proc/$Z/ns/mnt -- umount -l /apex/com.android.conscrypt/cacerts 2>/dev/null || true; done; umount -l /apex/com.android.conscrypt/cacerts 2>/dev/null || true; fi; umount /system/etc/security/cacerts 2>/dev/null || umount -l /system/etc/security/cacerts 2>/dev/null || true'\"",
                                activeSerial),
                            12000);
                        EmitLog(LogLevel.Info, "已卸載暫時系統憑證掛載 (tmpfs)。");
                    }
                    catch { }
                }
            }
            else if (persistentCertPending)
            {
                EmitLog(LogLevel.Warn, "目前無法透過 ADB 連線模擬器以刪除系統碟憑證 /system/etc/security/cacerts/" + st.InstalledCertFileName + "，請稍後開啟模擬器再點擊「修復模擬器網路」。");
            }

            // 2. Close Reqable if started by us, restore capture_config & Windows system proxy
            if (st.StartedReqableByUs)
            {
                try
                {
                    Process[] procs = Process.GetProcessesByName("Reqable");
                    for (int i = 0; i < procs.Length; i++)
                    {
                        try
                        {
                            if (!procs[i].CloseMainWindow())
                            {
                                procs[i].Kill();
                            }
                            else if (!procs[i].WaitForExit(3000))
                            {
                                procs[i].Kill();
                                procs[i].WaitForExit(2000);
                            }
                        }
                        catch { }
                    }
                    if (procs.Length > 0)
                    {
                        EmitLog(LogLevel.Info, "已關閉本次自動啟動的 Reqable。");
                    }
                }
                catch { }

                if (st.ChangedReqableProxySystem && !string.IsNullOrEmpty(st.ReqableCaptureConfigPath) && File.Exists(st.ReqableCaptureConfigPath))
                {
                    try
                    {
                        Thread.Sleep(500);
                        string cfg = File.ReadAllText(st.ReqableCaptureConfigPath, Encoding.UTF8);
                        cfg = SetJsonBool(cfg, "proxySystem", st.OriginalReqableProxySystem);
                        WriteUtf8NoBom(st.ReqableCaptureConfigPath, cfg);
                        EmitLog(LogLevel.Info, "已還原 Reqable 的 proxySystem 設定為: " + st.OriginalReqableProxySystem.ToString().ToLowerInvariant());
                    }
                    catch (Exception ex)
                    {
                        EmitLog(LogLevel.Warn, "還原 Reqable proxySystem 設定失敗: " + ex.Message);
                    }
                }

                if (st.SavedWindowsProxy)
                {
                    try
                    {
                        RestoreWindowsSystemProxy(st.OriginalWindowsProxyEnable, st.OriginalWindowsProxyServer);
                        EmitLog(LogLevel.Info, "已確認 Windows 系統代理維持原始設定（ProxyEnable=" + st.OriginalWindowsProxyEnable + "）。");
                    }
                    catch (Exception ex)
                    {
                        EmitLog(LogLevel.Warn, "還原 Windows 系統代理時發生問題: " + ex.Message);
                    }
                }
            }

            // 3. Restore leidianX.config (always restore standaloneSysVmdk, adbDebug, rootMode to original values)
            if (st.ChangedConfig && File.Exists(st.ConfigPath) && File.Exists(ldConsole))
            {
                try
                {
                    if (IsEmulatorRunning(ldConsole, st.InstanceIndex))
                    {
                        EmitLog(LogLevel.Info, "正在關閉雷電模擬器以還原原始 ADB / 系統設定...");
                        QuitEmulatorAndWait(ldConsole, st.InstanceIndex, 40);
                    }

                    WriteAndVerifyLdConfig(st.ConfigPath, st.OriginalAdbDebug, st.OriginalRootMode, st.OriginalStandaloneSysVmdk);

                    EmitLog(LogLevel.Info, string.Format("已還原 {0}: adbDebug={1}, rootMode={2}, standaloneSysVmdk={3}",
                        Path.GetFileName(st.ConfigPath),
                        st.OriginalAdbDebug,
                        st.OriginalRootMode.ToString().ToLowerInvariant(),
                        st.OriginalStandaloneSysVmdk.ToString().ToLowerInvariant()));

                    if (st.WasEmulatorRunning && !noRelaunch)
                    {
                        EmitLog(LogLevel.Info, "正在重新啟動雷電模擬器以回復原本執行狀態...");
                        RunProcess(ldConsole, string.Format("launch --index {0}", st.InstanceIndex), 15000);
                    }
                }
                catch (Exception ex)
                {
                    EmitLog(LogLevel.Error, "還原模擬器設定檔失敗: " + ex.Message + "（可稍後點擊「修復模擬器網路」重試）");
                    return;
                }
            }

            if (persistentCertCleaned)
            {
                try
                {
                    if (File.Exists(_stateFilePath)) File.Delete(_stateFilePath);
                }
                catch { }
                EmitLog(LogLevel.Success, "所有設定已還原完成！");
            }
            else
            {
                EmitLog(LogLevel.Warn, "其餘設定已還原，但因系統碟憑證尚未確認移除，已保留 restore_state.json 供稍後點擊「修復模擬器網路」再次清理。");
            }
        }

        private void UnmountTempCertsOnSerial(string adbExe, string serial)
        {
            try
            {
                RunProcess(
                    adbExe,
                    string.Format(
                        "-s {0} shell \"su -c 'if [ -d /apex/com.android.conscrypt/cacerts ]; then for Z in $(pidof zygote 2>/dev/null) $(pidof zygote64 2>/dev/null); do nsenter --mount=/proc/$Z/ns/mnt -- umount -l /apex/com.android.conscrypt/cacerts 2>/dev/null || true; done; umount -l /apex/com.android.conscrypt/cacerts 2>/dev/null || true; fi; umount /system/etc/security/cacerts 2>/dev/null || umount -l /system/etc/security/cacerts 2>/dev/null || true'\"",
                        serial),
                    15000);
            }
            catch { }
        }

        private void ClearAndroidGlobalProxy(string adbExe, string serial)
        {
            // Android 9+ ConnectivityService mirrors http_proxy into global_http_proxy_host / port
            // and reloads them on boot; clear all 5 global proxy keys and flush to disk to prevent bounce-back.
            RunProcess(adbExe, string.Format("-s {0} shell settings put global http_proxy :0", serial), 10000);
            Thread.Sleep(800);
            RunProcess(
                adbExe,
                string.Format(
                    "-s {0} shell \"settings delete global http_proxy; settings delete global global_http_proxy_host; settings delete global global_http_proxy_port; settings delete global global_http_proxy_exclusion_list; settings delete global global_proxy_pac_url; su -c 'sync' 2>/dev/null || sync\"",
                    serial),
                15000);
        }

        public static bool IsStaleReqableProxy(string proxyValue, string expectedLanHost, int reqablePort)
        {
            if (string.IsNullOrEmpty(proxyValue) || reqablePort <= 0) return false;
            string p = proxyValue.Trim();
            if (p.Length == 0) return false;

            string portSuffix = ":" + reqablePort.ToString();
            if (!p.EndsWith(portSuffix, StringComparison.Ordinal)) return false;

            string host = p.Substring(0, p.Length - portSuffix.Length).Trim();
            if (string.IsNullOrEmpty(host)) return false;

            if (!string.IsNullOrEmpty(expectedLanHost) &&
                host.Equals(expectedLanHost.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                host.Equals("10.0.2.2", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                IPAddress[] addrs = Dns.GetHostAddresses(Dns.GetHostName());
                for (int i = 0; i < addrs.Length; i++)
                {
                    if (addrs[i].AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                        host.Equals(addrs[i].ToString(), StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        public static bool IsStaleLoopbackProxy(string proxyValue)
        {
            if (string.IsNullOrEmpty(proxyValue)) return false;
            string p = proxyValue.Trim();
            return Regex.IsMatch(p, @"^(127\.0\.0\.1|localhost|10\.0\.2\.2):\d{2,5}$", RegexOptions.IgnoreCase);
        }

        private void LogEmulatorDiagnostics(string adbExe, string serial)
        {
            try
            {
                ProcessResult info = RunProcess(
                    adbExe,
                    string.Format("-s {0} shell \"echo REL=$(getprop ro.build.version.release); echo SDK=$(getprop ro.build.version.sdk); echo APEX=$([ -d /apex/com.android.conscrypt/cacerts ] && echo YES || echo NO); echo EPOCH=$(date -u +%s)\"", serial),
                    8000);
                string txt = info.StdOut ?? "";
                string rel = Regex.Match(txt, @"REL=([^\r\n]*)").Groups[1].Value.Trim();
                string sdk = Regex.Match(txt, @"SDK=([^\r\n]*)").Groups[1].Value.Trim();
                string apex = Regex.Match(txt, @"APEX=([^\r\n]*)").Groups[1].Value.Trim();
                string epochStr = Regex.Match(txt, @"EPOCH=(\d+)").Groups[1].Value.Trim();

                string skewText = "unknown";
                long emuEpoch;
                if (long.TryParse(epochStr, out emuEpoch))
                {
                    long pcEpoch = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                    long diff = pcEpoch - emuEpoch;
                    skewText = (diff >= 0 ? "+" : "") + diff + "s";
                }
                EmitLog(LogLevel.Info, string.Format("模擬器環境: Android {0} (API {1}) | Conscrypt APEX={2} | PC-模擬器 UTC 時差={3}",
                    string.IsNullOrEmpty(rel) ? "?" : rel,
                    string.IsNullOrEmpty(sdk) ? "?" : sdk,
                    string.IsNullOrEmpty(apex) ? "?" : apex,
                    skewText));
            }
            catch { }
        }

        private bool WaitForTopLoginFromBuiltInProxy(
            string adbExe,
            string serial,
            string fgoPkg,
            bool autoEnterGame,
            ManualResetEvent capturedEvent,
            object captureLock,
            Func<string> getRaw,
            Func<string> getJson,
            Func<string> getSource,
            int timeoutSeconds,
            out string rawContent,
            out string decodedJson,
            out string sourceFile)
        {
            rawContent = null;
            decodedJson = null;
            sourceFile = null;

            DateTime deadline = DateTime.Now.AddSeconds(timeoutSeconds);
            DateTime lastUiTick = DateTime.MinValue;
            DateTime nextAutoTapTime = DateTime.Now.AddSeconds(5);
            int autoTapCount = 0;
            bool pausedForLoginUi = false;

            while (DateTime.Now < deadline)
            {
                CheckCancelled();

                if (capturedEvent.WaitOne(200))
                {
                    lock (captureLock)
                    {
                        rawContent = getRaw();
                        decodedJson = getJson();
                        sourceFile = getSource();
                    }
                    if (!string.IsNullOrEmpty(decodedJson))
                    {
                        return true;
                    }
                }

                if (autoEnterGame && DateTime.Now >= nextAutoTapTime)
                {
                    bool tapped = TrySmartAutoTapFgo(adbExe, serial, fgoPkg, ref autoTapCount, ref pausedForLoginUi);
                    nextAutoTapTime = DateTime.Now.AddSeconds(tapped ? 3.5 : 2.5);
                }

                if ((DateTime.Now - lastUiTick).TotalSeconds >= 1)
                {
                    int remaining = Math.Max(0, (int)(deadline - DateTime.Now).TotalSeconds);
                    if (autoEnterGame && !pausedForLoginUi)
                    {
                        EmitStage(
                            72,
                            "[步驟 5/6] 全自動進入 FGO 遊戲中",
                            string.Format("正在自動偵測模擬器畫面並點擊進入遊戲（已自動點擊 {0} 次，剩餘 {1} 秒；如遇帳號登入或更新彈窗請手動操作）。", autoTapCount, remaining),
                            PromptLevel.Working);
                    }
                    else if (autoEnterGame && pausedForLoginUi)
                    {
                        EmitStage(
                            72,
                            "[步驟 5/6] 需要手動操作：偵測到登入／系統視窗",
                            "【需要手動操作】模擬器目前顯示帳號登入或系統彈窗，已暫停自動點擊。請手動完成操作進入遊戲（剩餘 " + remaining + " 秒）。",
                            PromptLevel.ActionRequired);
                    }
                    else
                    {
                        EmitStage(
                            72,
                            "[步驟 5/6] 等待手動操作：進入 FGO 遊戲主畫面",
                            "【需要手動操作】請到雷電模擬器中點擊進入 FGO 遊戲，直到出現公告或主畫面（地球儀）！程式會自動偵測登入資料（剩餘 " + remaining + " 秒）。",
                            PromptLevel.ActionRequired);
                    }
                    lastUiTick = DateTime.Now;
                }
            }

            return false;
        }

        private void LaunchFgoApp(string ldConsole, int instanceIndex, string adbExe, string serial, string fgoPkg)
        {
            RunProcess(adbExe, string.Format("-s {0} shell am force-stop {1}", serial, fgoPkg), 10000);
            SleepCancellable(800);

            // Method 1: LDPlayer native ldconsole runapp (works reliably across LDPlayer 9 & LDPlayer 14 / Android 14)
            if (!string.IsNullOrEmpty(ldConsole) && File.Exists(ldConsole))
            {
                RunProcess(ldConsole, string.Format("runapp --index {0} --packagename {1}", instanceIndex, fgoPkg), 10000);
                SleepCancellable(2200);
                if (IsAppInForeground(adbExe, serial, fgoPkg))
                {
                    EmitLog(LogLevel.Info, "已透過雷電原生指令啟動 FGO (" + fgoPkg + ")。");
                    return;
                }
            }

            // Method 2: Resolve launcher Activity and launch via am start
            try
            {
                ProcessResult resAct = RunProcess(
                    adbExe,
                    string.Format("-s {0} shell cmd package resolve-activity --brief -c android.intent.category.LAUNCHER {1}", serial, fgoPkg),
                    8000);
                string actOut = resAct.StdOut ?? "";
                string[] lines = actOut.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                string component = null;
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    string ln = lines[i].Trim();
                    if (ln.IndexOf(fgoPkg + "/", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        component = ln;
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(component))
                {
                    RunProcess(adbExe, string.Format("-s {0} shell am start -W -n {1}", serial, component), 12000);
                    SleepCancellable(1500);
                    if (IsAppInForeground(adbExe, serial, fgoPkg))
                    {
                        EmitLog(LogLevel.Info, "已透過 am start 啟動 FGO (" + component + ")。");
                        return;
                    }
                }
            }
            catch { }

            // Method 3: Legacy monkey fallback
            RunProcess(adbExe, string.Format("-s {0} shell monkey -p {1} -c android.intent.category.LAUNCHER 1", serial, fgoPkg), 10000);
        }

        private static bool IsAppInForeground(string adbExe, string serial, string pkg)
        {
            try
            {
                ProcessResult res = RunProcess(adbExe, string.Format("-s {0} shell \"dumpsys window | grep -E 'mCurrentFocus|mFocusedApp'\"", serial), 5000);
                string txt = res.StdOut ?? "";
                return txt.IndexOf(pkg, StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        private static string TryResolveOnlineSerialForRestore(string adbExe, int index, string preferredSerial, int maxWaitSec)
        {
            string expectedEmu = "emulator-" + (5554 + index * 2);
            string expectedTcp = "127.0.0.1:" + (5555 + index * 2);
            DateTime deadline = DateTime.Now.AddSeconds(maxWaitSec);

            while (DateTime.Now < deadline)
            {
                ProcessResult devs = RunProcess(adbExe, "devices", 6000);
                string txt = devs.StdOut ?? "";
                string candidate = null;

                if (!string.IsNullOrEmpty(preferredSerial) &&
                    txt.IndexOf(preferredSerial + "\tdevice", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    candidate = preferredSerial;
                }
                else if (txt.IndexOf(expectedEmu + "\tdevice", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    candidate = expectedEmu;
                }
                else if (txt.IndexOf(expectedTcp + "\tdevice", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    candidate = expectedTcp;
                }
                else
                {
                    if (txt.IndexOf(expectedTcp + "\toffline", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        RunProcess(adbExe, "disconnect " + expectedTcp, 4000);
                    }
                    RunProcess(adbExe, "connect " + expectedTcp, 4000);
                }

                if (!string.IsNullOrEmpty(candidate))
                {
                    ProcessResult ping = RunProcess(adbExe, string.Format("-s {0} shell echo OK", candidate), 5000);
                    if (ping.ExitCode == 0 && ping.StdOut != null && ping.StdOut.IndexOf("OK", StringComparison.Ordinal) >= 0)
                    {
                        return candidate;
                    }
                }
                Thread.Sleep(1500);
            }
            return null;
        }

        private void SleepCancellable(int totalMs)
        {
            int elapsed = 0;
            while (elapsed < totalMs)
            {
                CheckCancelled();
                int step = Math.Min(150, totalMs - elapsed);
                Thread.Sleep(step);
                elapsed += step;
            }
        }

        private string DetectFgoPackage(string adbExe, string serial, FgoServer server, string explicitPkg)
        {
            if (!string.IsNullOrEmpty(explicitPkg)) return explicitPkg;

            ProcessResult res = RunProcess(adbExe, string.Format("-s {0} shell pm list packages", serial), 15000);
            string output = res.StdOut ?? "";
            return MatchServerPackageInPmOutput(output, server);
        }

        internal static string MatchServerPackageInPmOutput(string pmOutput, FgoServer server)
        {
            if (string.IsNullOrEmpty(pmOutput)) return null;
            string[] candidates = GetServerPackages(server);
            for (int i = 0; i < candidates.Length; i++)
            {
                // Exact line match so com.aniplex.fategrandorder does not accidentally match .en or .tw
                if (Regex.IsMatch(pmOutput, @"^package:" + Regex.Escape(candidates[i]) + @"\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
                {
                    return candidates[i];
                }
            }
            return null;
        }

        internal static string DetectOtherInstalledFgoServersInPmOutput(string pmOutput, FgoServer excludedServer)
        {
            if (string.IsNullOrEmpty(pmOutput)) return null;
            FgoServer[] allServers = new FgoServer[] { FgoServer.TW, FgoServer.CN, FgoServer.JP, FgoServer.NA, FgoServer.KR };
            List<string> found = new List<string>();
            for (int i = 0; i < allServers.Length; i++)
            {
                if (allServers[i] == excludedServer) continue;
                string matchedPkg = MatchServerPackageInPmOutput(pmOutput, allServers[i]);
                if (!string.IsNullOrEmpty(matchedPkg))
                {
                    found.Add(GetServerDisplayName(allServers[i]) + " (" + matchedPkg + ")");
                }
            }
            return found.Count > 0 ? string.Join("、", found.ToArray()) : null;
        }

        private string DetectOtherInstalledFgoServers(string adbExe, string serial, FgoServer excludedServer)
        {
            try
            {
                ProcessResult res = RunProcess(adbExe, string.Format("-s {0} shell pm list packages", serial), 15000);
                return DetectOtherInstalledFgoServersInPmOutput(res.StdOut ?? "", excludedServer);
            }
            catch
            {
                return null;
            }
        }

        internal static bool IsLdPlayerAdbProcessName(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return false;
            string p = procName.Trim();
            if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                p = p.Substring(0, p.Length - 4);
            }
            return p.Equals("dnplayer", StringComparison.OrdinalIgnoreCase) ||
                   p.Equals("ldconsole", StringComparison.OrdinalIgnoreCase) ||
                   p.Equals("Ld9BoxHeadless", StringComparison.OrdinalIgnoreCase) ||
                   p.Equals("LdBoxHeadless", StringComparison.OrdinalIgnoreCase) ||
                   p.Equals("LdVBoxHeadless", StringComparison.OrdinalIgnoreCase) ||
                   p.Equals("Ld9BoxSVC", StringComparison.OrdinalIgnoreCase) ||
                   p.Equals("LdBoxSVC", StringComparison.OrdinalIgnoreCase) ||
                   p.Equals("VBoxHeadless", StringComparison.OrdinalIgnoreCase);
        }

        internal static string ParseAdbPortConflictFromNetstat(string netstatOutput, int adbPort, Func<int, string> pidNameResolver)
        {
            if (string.IsNullOrEmpty(netstatOutput) || adbPort <= 0) return null;
            string portToken = ":" + adbPort.ToString();
            string[] lines = netstatOutput.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (!line.StartsWith("TCP", StringComparison.OrdinalIgnoreCase)) continue;
                string[] parts = Regex.Split(line, @"\s+");
                if (parts.Length < 5) continue;
                string localAddr = parts[1];
                string state = parts[3];
                if (!state.Equals("LISTENING", StringComparison.OrdinalIgnoreCase)) continue;
                if (!localAddr.EndsWith(portToken, StringComparison.Ordinal)) continue;

                int pid;
                if (!int.TryParse(parts[parts.Length - 1], out pid) || pid <= 0) continue;

                string procName = null;
                if (pidNameResolver != null)
                {
                    try { procName = pidNameResolver(pid); } catch { }
                }
                if (IsLdPlayerAdbProcessName(procName)) continue;

                return string.IsNullOrEmpty(procName)
                    ? ("PID " + pid)
                    : (procName + ".exe (PID " + pid + ")");
            }
            return null;
        }

        private static string DetectAdbPortConflict(int instanceIndex)
        {
            try
            {
                int adbPort = 5555 + instanceIndex * 2;
                ProcessResult res = RunProcess("netstat.exe", "-ano -p TCP", 5000);
                if (res == null || string.IsNullOrEmpty(res.StdOut)) return null;
                return ParseAdbPortConflictFromNetstat(res.StdOut, adbPort, delegate(int pid)
                {
                    try
                    {
                        using (Process p = Process.GetProcessById(pid))
                        {
                            return p.ProcessName;
                        }
                    }
                    catch
                    {
                        return null;
                    }
                });
            }
            catch
            {
                return null;
            }
        }

        private string WaitForEmulatorAdbAndBoot(string adbExe, int index, int timeoutSec)
        {
            string expectedEmulatorSerial = "emulator-" + (5554 + index * 2);
            string expectedTcpSerial = "127.0.0.1:" + (5555 + index * 2);
            DateTime deadline = DateTime.Now.AddSeconds(timeoutSec);
            string selectedSerial = null;
            int loopCount = 0;
            bool restartedAdbServer = false;

            EmitLog(LogLevel.Info, "等待模擬器開機與 ADB 就緒...");
            while (DateTime.Now < deadline)
            {
                CheckCancelled();
                loopCount++;
                ProcessResult devs = RunProcess(adbExe, "devices", 10000);
                string txt = devs.StdOut ?? "";

                if (txt.IndexOf(expectedTcpSerial + "\toffline", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    RunProcess(adbExe, "disconnect " + expectedTcpSerial, 4000);
                }

                if (txt.IndexOf(expectedEmulatorSerial + "\tdevice", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    selectedSerial = expectedEmulatorSerial;
                }
                else if (txt.IndexOf(expectedTcpSerial + "\tdevice", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    selectedSerial = expectedTcpSerial;
                }
                else
                {
                    if (!restartedAdbServer && (loopCount == 8 || txt.IndexOf(expectedEmulatorSerial + "\toffline", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        restartedAdbServer = true;
                        EmitLog(LogLevel.Info, "偵測到 ADB 連線尚未就緒或離線殘留，正在重置 ADB 服務重新偵測...");
                        RunProcess(adbExe, "kill-server", 6000);
                        RunProcess(adbExe, "start-server", 8000);
                    }
                    RunProcess(adbExe, "connect " + expectedTcpSerial, 5000);
                }

                if (!string.IsNullOrEmpty(selectedSerial))
                {
                    ProcessResult boot = RunProcess(adbExe, string.Format("-s {0} shell getprop sys.boot_completed", selectedSerial), 8000);
                    if (boot.ExitCode == 0 && (boot.StdOut ?? "").Trim() == "1")
                    {
                        return selectedSerial;
                    }
                }
                SleepCancellable(2000);
            }

            throw new Exception("等待雷電模擬器開機或 ADB 連線逾時 (" + timeoutSec + " 秒)。");
        }

        private static bool IsEmulatorRunning(string ldConsole, int index)
        {
            ProcessResult res = RunProcess(ldConsole, string.Format("isrunning --index {0}", index), 10000);
            return (res.StdOut ?? "").Trim().Equals("running", StringComparison.OrdinalIgnoreCase);
        }

        private static void WriteAndVerifyLdConfig(string configPath, int adbDebug, bool rootMode, bool? standaloneSysVmdk)
        {
            // LDPlayer 14 may flush leidianX.config slightly after ldconsole isrunning flips to stop;
            // re-read, write, wait briefly, and verify the values actually stuck on disk.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                string cfgText = File.ReadAllText(configPath, Encoding.UTF8);
                cfgText = SetJsonInt(cfgText, "basicSettings.adbDebug", adbDebug);
                cfgText = SetJsonBool(cfgText, "basicSettings.rootMode", rootMode);
                if (standaloneSysVmdk.HasValue)
                {
                    cfgText = SetJsonBool(cfgText, "basicSettings.standaloneSysVmdk", standaloneSysVmdk.Value);
                }
                WriteUtf8NoBom(configPath, cfgText);

                Thread.Sleep(700);
                string verify = File.ReadAllText(configPath, Encoding.UTF8);
                bool adbOk = ReadJsonInt(verify, "basicSettings.adbDebug", -1) == adbDebug;
                bool rootOk = ReadJsonBool(verify, "basicSettings.rootMode", !rootMode) == rootMode;
                bool sysOk = !standaloneSysVmdk.HasValue || (ReadJsonBool(verify, "basicSettings.standaloneSysVmdk", !standaloneSysVmdk.Value) == standaloneSysVmdk.Value);
                if (adbOk && rootOk && sysOk)
                {
                    return;
                }
                Thread.Sleep(800);
            }
        }

        private static void QuitEmulatorAndWait(string ldConsole, int index, int timeoutSec)
        {
            RunProcess(ldConsole, string.Format("quit --index {0}", index), 15000);
            DateTime deadline = DateTime.Now.AddSeconds(timeoutSec);
            while (DateTime.Now < deadline)
            {
                if (!IsEmulatorRunning(ldConsole, index))
                {
                    // Allow LDPlayer 14's exiting dnplayer process to finish flushing leidianX.config
                    Thread.Sleep(2500);
                    return;
                }
                Thread.Sleep(1000);
            }
            throw new Exception("關閉雷電模擬器逾時。");
        }

        public static List<string> FindAllLdPlayerDirs()
        {
            List<string> results = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string> tryAdd = delegate(string dir)
            {
                if (string.IsNullOrEmpty(dir)) return;
                try
                {
                    string norm = Path.GetFullPath(dir.Trim().Trim('"'));
                    if (norm.Length > 3) norm = norm.TrimEnd('\\', '/');
                    if (File.Exists(Path.Combine(norm, "ldconsole.exe")) && seen.Add(norm))
                    {
                        results.Add(norm);
                    }
                }
                catch { }
            };

            // 1. Running dnplayer processes first
            try
            {
                Process[] procs = Process.GetProcessesByName("dnplayer");
                for (int i = 0; i < procs.Length; i++)
                {
                    try { tryAdd(Path.GetDirectoryName(procs[i].MainModule.FileName)); } catch { }
                }
            }
            catch { }

            // 2. Direct registry keys
            RegistryKey[] directRoots = new RegistryKey[] { Registry.CurrentUser, Registry.LocalMachine };
            string[] directKeys = new string[]
            {
                @"Software\leidian\LDPlayer9",
                @"Software\leidian\LDPlayer14",
                @"Software\leidian\LDPlayer12",
                @"Software\leidian\LDPlayer",
                @"Software\ChangZhi\dnplayer",
                @"Software\XuanZhi\LDPlayer9",
                @"Software\XuanZhi\LDPlayer14"
            };
            for (int r = 0; r < directRoots.Length; r++)
            {
                for (int k = 0; k < directKeys.Length; k++)
                {
                    try
                    {
                        using (RegistryKey key = directRoots[r].OpenSubKey(directKeys[k], false))
                        {
                            if (key == null) continue;
                            object val = key.GetValue("InstallDir") ?? key.GetValue("InstallLocation");
                            if (val != null) tryAdd(val.ToString());
                        }
                    }
                    catch { }
                }
            }

            // 3. Scan all fixed drives
            string[] subPaths = new string[]
            {
                "LDPlayer\\LDPlayer9",
                "LDPlayer9",
                "LDPlayer\\LDPlayer14",
                "LDPlayer14",
                "LDPlayer\\LDPlayer12",
                "LDPlayer12",
                "LDPlayer\\LDPlayer4.0",
                "LDPlayer\\LDPlayer4",
                "leidian\\LDPlayer9",
                "leidian\\LDPlayer14",
                "ChangZhi\\dnplayer2",
                "Program Files\\LDPlayer\\LDPlayer9",
                "Program Files\\LDPlayer9",
                "Program Files\\LDPlayer\\LDPlayer14",
                "Program Files\\LDPlayer14"
            };
            try
            {
                DriveInfo[] drives = DriveInfo.GetDrives();
                for (int d = 0; d < drives.Length; d++)
                {
                    if (drives[d].DriveType != DriveType.Fixed || !drives[d].IsReady) continue;
                    string root = drives[d].RootDirectory.FullName;
                    for (int s = 0; s < subPaths.Length; s++)
                    {
                        tryAdd(Path.Combine(root, subPaths[s]));
                    }
                }
            }
            catch { }

            return results;
        }

        public static string FindLdPlayerDir(string explicitDir)
        {
            if (!string.IsNullOrEmpty(explicitDir) && File.Exists(Path.Combine(explicitDir, "ldconsole.exe")))
            {
                return explicitDir;
            }

            // 1. Running dnplayer process
            try
            {
                Process[] procs = Process.GetProcessesByName("dnplayer");
                for (int i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        string p = procs[i].MainModule.FileName;
                        string d = Path.GetDirectoryName(p);
                        if (!string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, "ldconsole.exe")))
                        {
                            return d;
                        }
                    }
                    catch { }
                }
            }
            catch { }

            // 2. Windows Registry (LDPlayer keys + Uninstall entries)
            string regDir = FindLdPlayerFromRegistry();
            if (!string.IsNullOrEmpty(regDir)) return regDir;

            // 3. Scan all fixed local drives for common LDPlayer directories
            string[] subPaths = new string[]
            {
                "LDPlayer\\LDPlayer9",
                "LDPlayer9",
                "LDPlayer\\LDPlayer14",
                "LDPlayer14",
                "LDPlayer\\LDPlayer12",
                "LDPlayer12",
                "LDPlayer\\LDPlayer4.0",
                "LDPlayer\\LDPlayer4",
                "leidian\\LDPlayer9",
                "leidian\\LDPlayer14",
                "ChangZhi\\dnplayer2",
                "Program Files\\LDPlayer\\LDPlayer9",
                "Program Files\\LDPlayer9",
                "Program Files\\LDPlayer\\LDPlayer14",
                "Program Files\\LDPlayer14"
            };
            try
            {
                DriveInfo[] drives = DriveInfo.GetDrives();
                for (int d = 0; d < drives.Length; d++)
                {
                    if (drives[d].DriveType != DriveType.Fixed || !drives[d].IsReady) continue;
                    string root = drives[d].RootDirectory.FullName;
                    for (int s = 0; s < subPaths.Length; s++)
                    {
                        string candidate = Path.Combine(root, subPaths[s]);
                        if (File.Exists(Path.Combine(candidate, "ldconsole.exe")))
                        {
                            return candidate;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private static string FindLdPlayerFromRegistry()
        {
            // Direct LDPlayer registry keys
            RegistryKey[] directRoots = new RegistryKey[] { Registry.CurrentUser, Registry.LocalMachine };
            string[] directKeys = new string[]
            {
                @"Software\leidian\LDPlayer9",
                @"Software\leidian\LDPlayer14",
                @"Software\leidian\LDPlayer12",
                @"Software\leidian\LDPlayer",
                @"Software\ChangZhi\dnplayer",
                @"Software\XuanZhi\LDPlayer9",
                @"Software\XuanZhi\LDPlayer14"
            };
            for (int r = 0; r < directRoots.Length; r++)
            {
                for (int k = 0; k < directKeys.Length; k++)
                {
                    try
                    {
                        using (RegistryKey key = directRoots[r].OpenSubKey(directKeys[k], false))
                        {
                            if (key == null) continue;
                            object val = key.GetValue("InstallDir") ?? key.GetValue("InstallLocation");
                            if (val != null)
                            {
                                string dir = val.ToString().Trim().Trim('"');
                                if (File.Exists(Path.Combine(dir, "ldconsole.exe"))) return dir;
                            }
                        }
                    }
                    catch { }
                }
            }

            // Standard Windows Uninstall registry hives
            string uninstallHit = SearchUninstallRegistry(
                new string[] { "LDPlayer", "雷電", "雷电" },
                delegate(string dir) { return File.Exists(Path.Combine(dir, "ldconsole.exe")) ? dir : null; });
            return uninstallHit;
        }

        public static string FindReqableExe(string explicitExe)
        {
            if (!string.IsNullOrEmpty(explicitExe) && File.Exists(explicitExe)) return explicitExe;

            // 1. Running Reqable process
            try
            {
                Process[] procs = Process.GetProcessesByName("Reqable");
                for (int i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        string p = procs[i].MainModule.FileName;
                        if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
                    }
                    catch { }
                }
            }
            catch { }

            // 2. Windows Uninstall Registry
            string regExe = SearchUninstallRegistry(
                new string[] { "Reqable" },
                delegate(string dir)
                {
                    string exe = Path.Combine(dir, "Reqable.exe");
                    return File.Exists(exe) ? exe : null;
                });
            if (!string.IsNullOrEmpty(regExe)) return regExe;

            // 3. Common paths across standard directories & all fixed drives
            List<string> candidates = new List<string>();
            candidates.Add(@"C:\Program Files\Reqable\Reqable.exe");
            candidates.Add(@"C:\Program Files (x86)\Reqable\Reqable.exe");
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Reqable\Reqable.exe"));

            try
            {
                DriveInfo[] drives = DriveInfo.GetDrives();
                for (int d = 0; d < drives.Length; d++)
                {
                    if (drives[d].DriveType != DriveType.Fixed || !drives[d].IsReady) continue;
                    string root = drives[d].RootDirectory.FullName;
                    candidates.Add(Path.Combine(root, @"Program Files\Reqable\Reqable.exe"));
                    candidates.Add(Path.Combine(root, @"Reqable\Reqable.exe"));
                }
            }
            catch { }

            for (int i = 0; i < candidates.Count; i++)
            {
                if (File.Exists(candidates[i])) return candidates[i];
            }
            return null;
        }

        private static string SearchUninstallRegistry(string[] keywords, Func<string, string> dirValidator)
        {
            RegistryKey[] roots = new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser };
            string[] uninstallPaths = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };

            for (int r = 0; r < roots.Length; r++)
            {
                for (int p = 0; p < uninstallPaths.Length; p++)
                {
                    try
                    {
                        using (RegistryKey baseKey = roots[r].OpenSubKey(uninstallPaths[p], false))
                        {
                            if (baseKey == null) continue;
                            string[] subNames = baseKey.GetSubKeyNames();
                            for (int i = 0; i < subNames.Length; i++)
                            {
                                try
                                {
                                    using (RegistryKey sub = baseKey.OpenSubKey(subNames[i], false))
                                    {
                                        if (sub == null) continue;
                                        string dispName = (sub.GetValue("DisplayName") ?? "").ToString();
                                        bool matched = false;
                                        for (int k = 0; k < keywords.Length; k++)
                                        {
                                            if (dispName.IndexOf(keywords[k], StringComparison.OrdinalIgnoreCase) >= 0)
                                            {
                                                matched = true;
                                                break;
                                            }
                                        }
                                        if (!matched) continue;

                                        string[] valNames = new string[] { "InstallLocation", "DisplayIcon", "UninstallString" };
                                        for (int v = 0; v < valNames.Length; v++)
                                        {
                                            object rawVal = sub.GetValue(valNames[v]);
                                            if (rawVal == null) continue;
                                            string candidate = rawVal.ToString().Trim();
                                            // Strip quotes and trailing ",0" icon index
                                            if (candidate.StartsWith("\""))
                                            {
                                                int endQ = candidate.IndexOf('"', 1);
                                                if (endQ > 1) candidate = candidate.Substring(1, endQ - 1);
                                            }
                                            int commaIdx = candidate.IndexOf(',');
                                            if (commaIdx > 0) candidate = candidate.Substring(0, commaIdx);
                                            candidate = candidate.Trim().Trim('"');

                                            string dir = Directory.Exists(candidate) ? candidate : Path.GetDirectoryName(candidate);
                                            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                                            {
                                                string found = dirValidator(dir);
                                                if (!string.IsNullOrEmpty(found)) return found;
                                            }
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }
            return null;
        }

        private static string FindPreferredAdbExe(string ldDir, string reqablePrefsPath)
        {
            try
            {
                if (File.Exists(reqablePrefsPath))
                {
                    string txt = File.ReadAllText(reqablePrefsPath, Encoding.UTF8);
                    Match m = Regex.Match(txt, @"adbHome\\"":\\""([^\\""]+(?:\\\\[^\\""]+)*)\\""");
                    if (m.Success)
                    {
                        string adbHome = m.Groups[1].Value.Replace(@"\\", @"\");
                        string candidate = Path.Combine(adbHome, "adb.exe");
                        if (File.Exists(candidate)) return candidate;
                    }
                }
            }
            catch { }

            string commonPlatformTools = @"C:\platform-tools\adb.exe";
            if (File.Exists(commonPlatformTools)) return commonPlatformTools;

            return Path.Combine(ldDir, "adb.exe");
        }

        private static string ResolveProxyHost(string explicitHost, string reqableDataDir)
        {
            if (!string.IsNullOrEmpty(explicitHost)) return explicitHost.Trim();

            try
            {
                using (Socket sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0))
                {
                    sock.Connect("8.8.8.8", 53);
                    IPEndPoint ep = sock.LocalEndPoint as IPEndPoint;
                    if (ep != null && ep.Address != null && !IPAddress.IsLoopback(ep.Address))
                    {
                        return ep.Address.ToString();
                    }
                }
            }
            catch { }

            try
            {
                string logDir = Path.Combine(reqableDataDir, "log");
                if (Directory.Exists(logDir))
                {
                    string[] logs = Directory.GetFiles(logDir, "*.log");
                    Array.Sort(logs);
                    if (logs.Length > 0)
                    {
                        string txt = File.ReadAllText(logs[logs.Length - 1], Encoding.UTF8);
                        MatchCollection mc = Regex.Matches(txt, @"Local IP:\s*(\d+\.\d+\.\d+\.\d+)");
                        if (mc.Count > 0) return mc[mc.Count - 1].Groups[1].Value;
                    }
                }
            }
            catch { }

            return "127.0.0.1";
        }

        private static int ReadReqableProxyPort(string captureConfigPath, int defaultPort)
        {
            try
            {
                if (File.Exists(captureConfigPath))
                {
                    string txt = File.ReadAllText(captureConfigPath, Encoding.UTF8);
                    Match m = Regex.Match(txt, "\"proxyPort\"\\s*:\\s*(\\d+)");
                    int port;
                    if (m.Success && int.TryParse(m.Groups[1].Value, out port) && port > 0 && port < 65536)
                    {
                        return port;
                    }
                }
            }
            catch { }
            return defaultPort;
        }

        private static string TryResolveLocalReqableCert(string reqableDataDir, string defaultCertPath, out string sourceLabel, out string tempFileCreated)
        {
            sourceLabel = null;
            tempFileCreated = null;

            // Tier 1a: Standard reqable-root.crt file
            if (IsValidX509CertFile(defaultCertPath))
            {
                sourceLabel = "本機憑證檔 (" + Path.GetFileName(defaultCertPath) + ")";
                return defaultCertPath;
            }

            // Tier 1b: Any *.crt / *.pem / *.cer in %APPDATA%\Reqable\certificate (e.g. reqable-ca.crt in newer Reqable)
            try
            {
                string certDir = Path.Combine(reqableDataDir, "certificate");
                if (Directory.Exists(certDir))
                {
                    List<string> candidates = new List<string>();
                    candidates.AddRange(Directory.GetFiles(certDir, "*.crt"));
                    candidates.AddRange(Directory.GetFiles(certDir, "*.pem"));
                    candidates.AddRange(Directory.GetFiles(certDir, "*.cer"));
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        try
                        {
                            X509Certificate2 c = new X509Certificate2(candidates[i]);
                            if (!string.IsNullOrEmpty(c.Subject) &&
                                c.Subject.IndexOf("Reqable", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                sourceLabel = "本機憑證檔 (" + Path.GetFileName(candidates[i]) + ")";
                                return candidates[i];
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // Tier 2: Read-only lookup from Windows Root Certificate Store (writes strictly to %TEMP%, never touches Reqable's folder)
            string exportedPath = ExportReqableCertFromWindowsStore(null);
            if (!string.IsNullOrEmpty(exportedPath))
            {
                sourceLabel = "Windows 根憑證存放區自動匯出 (%TEMP%)";
                tempFileCreated = exportedPath;
                return exportedPath;
            }

            return null;
        }

        private static bool IsValidX509CertFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                X509Certificate2 cert = new X509Certificate2(path);
                return cert.RawData != null && cert.RawData.Length > 0;
            }
            catch
            {
                return false;
            }
        }

        public static string ExportReqableCertFromWindowsStore(string preferredTargetPath)
        {
            X509Certificate2 best = null;
            DateTime now = DateTime.Now;
            StoreLocation[] locations = new StoreLocation[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine };

            for (int l = 0; l < locations.Length; l++)
            {
                X509Store store = null;
                try
                {
                    store = new X509Store(StoreName.Root, locations[l]);
                    store.Open(OpenFlags.ReadOnly);
                    X509Certificate2Collection certs = store.Certificates;
                    for (int i = 0; i < certs.Count; i++)
                    {
                        X509Certificate2 c = certs[i];
                        string subj = c.Subject ?? "";
                        if (subj.IndexOf("Reqable CA", StringComparison.OrdinalIgnoreCase) < 0 &&
                            subj.IndexOf("O=Reqable", StringComparison.OrdinalIgnoreCase) < 0 &&
                            subj.IndexOf("O=\"Reqable", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }

                        if (best == null)
                        {
                            best = new X509Certificate2(c.RawData);
                        }
                        else
                        {
                            bool bestValid = best.NotAfter > now;
                            bool candValid = c.NotAfter > now;
                            if ((candValid && !bestValid) || (candValid == bestValid && c.NotAfter > best.NotAfter))
                            {
                                best = new X509Certificate2(c.RawData);
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    if (store != null)
                    {
                        try { store.Close(); } catch { }
                    }
                }
            }

            if (best == null) return null;
            return WritePemCertToPath(best, preferredTargetPath);
        }

        private static string TryDownloadReqableCertFromProxy(int proxyPort, string preferredTargetPath)
        {
            string[] urls = new string[]
            {
                "http://reqable.com/cert",
                "http://cert.reqable.com/",
                "http://reqable.com/cert/pem"
            };

            for (int i = 0; i < urls.Length; i++)
            {
                try
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(urls[i]);
                    req.Proxy = new WebProxy("127.0.0.1", proxyPort);
                    req.Timeout = 5000;
                    req.ReadWriteTimeout = 5000;
                    req.Method = "GET";
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream s = resp.GetResponseStream())
                    {
                        if (s == null) continue;
                        using (MemoryStream ms = new MemoryStream())
                        {
                            byte[] buf = new byte[4096];
                            int read;
                            while ((read = s.Read(buf, 0, buf.Length)) > 0)
                            {
                                ms.Write(buf, 0, read);
                                if (ms.Length > 65536) break;
                            }
                            byte[] data = ms.ToArray();
                            if (data.Length < 100) continue;

                            X509Certificate2 cert = new X509Certificate2(data);
                            if (cert.RawData != null && cert.RawData.Length > 0)
                            {
                                string written = WritePemCertToPath(cert, preferredTargetPath);
                                if (!string.IsNullOrEmpty(written)) return written;
                            }
                        }
                    }
                }
                catch { }
            }
            return null;
        }

        private static string WritePemCertToPath(X509Certificate2 cert, string preferredTargetPath)
        {
            string pem = FormatPemCertificate(cert);
            if (!string.IsNullOrEmpty(preferredTargetPath))
            {
                try
                {
                    string dir = Path.GetDirectoryName(preferredTargetPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    WriteUtf8NoBom(preferredTargetPath, pem);
                    return preferredTargetPath;
                }
                catch { }
            }

            try
            {
                string fallback = Path.Combine(Path.GetTempPath(), "fgo_reqable_root.crt");
                WriteUtf8NoBom(fallback, pem);
                return fallback;
            }
            catch
            {
                return null;
            }
        }

        private static string FormatPemCertificate(X509Certificate2 cert)
        {
            string b64 = Convert.ToBase64String(cert.RawData);
            StringBuilder sb = new StringBuilder();
            sb.Append("-----BEGIN CERTIFICATE-----\n");
            for (int i = 0; i < b64.Length; i += 64)
            {
                int len = Math.Min(64, b64.Length - i);
                sb.Append(b64, i, len);
                sb.Append('\n');
            }
            sb.Append("-----END CERTIFICATE-----\n");
            return sb.ToString();
        }

        public static string ComputeAndroidCertHashOld(string certPath)
        {
            X509Certificate2 cert = new X509Certificate2(certPath);
            using (MD5 md5 = MD5.Create())
            {
                byte[] hash = md5.ComputeHash(cert.SubjectName.RawData);
                return string.Format("{0:x2}{1:x2}{2:x2}{3:x2}", hash[3], hash[2], hash[1], hash[0]);
            }
        }

        private static bool IsTcpPortListening(int port)
        {
            try
            {
                IPGlobalProperties props = IPGlobalProperties.GetIPGlobalProperties();
                IPEndPoint[] listeners = props.GetActiveTcpListeners();
                for (int i = 0; i < listeners.Length; i++)
                {
                    if (listeners[i].Port == port) return true;
                }
            }
            catch { }
            return false;
        }

        private static int ReadJsonInt(string json, string key, int defaultVal)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?\\d+)");
            int val;
            if (m.Success && int.TryParse(m.Groups[1].Value, out val)) return val;
            return defaultVal;
        }

        private static bool ReadJsonBool(string json, string key, bool defaultVal)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
            return defaultVal;
        }

        private static string SetJsonInt(string json, string key, int value)
        {
            string pattern = "(\"" + Regex.Escape(key) + "\"\\s*:\\s*)(-?\\d+)";
            if (Regex.IsMatch(json, pattern))
            {
                return Regex.Replace(json, pattern, "${1}" + value.ToString());
            }
            int idx = json.LastIndexOf('}');
            if (idx > 0)
            {
                return json.Substring(0, idx).TrimEnd() + ",\r\n    \"" + key + "\": " + value + "\r\n}";
            }
            return json;
        }

        private static string SetJsonBool(string json, string key, bool value)
        {
            string v = value ? "true" : "false";
            string pattern = "(\"" + Regex.Escape(key) + "\"\\s*:\\s*)(true|false)";
            if (Regex.IsMatch(json, pattern, RegexOptions.IgnoreCase))
            {
                return Regex.Replace(json, pattern, "${1}" + v, RegexOptions.IgnoreCase);
            }
            int idx = json.LastIndexOf('}');
            if (idx > 0)
            {
                return json.Substring(0, idx).TrimEnd() + ",\r\n    \"" + key + "\": " + v + "\r\n}";
            }
            return json;
        }

        private static void ReadWindowsSystemProxy(out int proxyEnable, out string proxyServer)
        {
            proxyEnable = 0;
            proxyServer = "";
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(WinInetRegSubKey, false))
                {
                    if (key != null)
                    {
                        object en = key.GetValue("ProxyEnable");
                        if (en != null) proxyEnable = Convert.ToInt32(en);
                        object sv = key.GetValue("ProxyServer");
                        if (sv != null) proxyServer = sv.ToString();
                    }
                }
            }
            catch { }
        }

        private static void RestoreWindowsSystemProxy(int proxyEnable, string proxyServer)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(WinInetRegSubKey, true))
            {
                if (key != null)
                {
                    key.SetValue("ProxyEnable", proxyEnable, RegistryValueKind.DWord);
                    if (proxyServer != null)
                    {
                        key.SetValue("ProxyServer", proxyServer, RegistryValueKind.String);
                    }
                }
            }
            InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
        }

        private static void SaveState(string path, RestoreState state)
        {
            JavaScriptSerializer jss = new JavaScriptSerializer();
            WriteUtf8NoBom(path, jss.Serialize(state));
        }

        private static RestoreState LoadState(string path)
        {
            try
            {
                string txt = File.ReadAllText(path, Encoding.UTF8);
                JavaScriptSerializer jss = new JavaScriptSerializer();
                return jss.Deserialize<RestoreState>(txt);
            }
            catch
            {
                return null;
            }
        }

        private static string TryReadTextShared(string path, int maxBytes)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int toRead = (int)Math.Min(maxBytes, fs.Length);
                    byte[] buf = new byte[toRead];
                    int n = fs.Read(buf, 0, toRead);
                    return Encoding.UTF8.GetString(buf, 0, n);
                }
            }
            catch { return null; }
        }

        private static byte[] TryReadAllBytesShared(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (MemoryStream ms = new MemoryStream())
                {
                    fs.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            catch { return null; }
        }

        private static void WriteUtf8NoBom(string path, string content)
        {
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }

        private static byte[] RunProcessBytes(string fileName, string arguments, int timeoutMs)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = fileName;
            psi.Arguments = arguments;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;

            using (Process proc = new Process())
            {
                proc.StartInfo = psi;
                proc.Start();
                using (MemoryStream ms = new MemoryStream())
                {
                    Thread reader = new Thread(delegate()
                    {
                        try { proc.StandardOutput.BaseStream.CopyTo(ms); } catch { }
                    });
                    reader.IsBackground = true;
                    reader.Start();

                    if (!proc.WaitForExit(timeoutMs))
                    {
                        try { proc.Kill(); } catch { }
                        return null;
                    }
                    reader.Join(1500);
                    return ms.ToArray();
                }
            }
        }

        private static ProcessResult RunProcess(string fileName, string arguments, int timeoutMs)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = fileName;
            psi.Arguments = arguments;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            StringBuilder stdout = new StringBuilder();
            StringBuilder stderr = new StringBuilder();

            using (Process proc = new Process())
            {
                proc.StartInfo = psi;
                proc.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) stdout.AppendLine(e.Data);
                };
                proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) stderr.AppendLine(e.Data);
                };
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                if (!proc.WaitForExit(timeoutMs))
                {
                    try { proc.Kill(); } catch { }
                    ProcessResult timeoutRes = new ProcessResult();
                    timeoutRes.ExitCode = -1;
                    timeoutRes.StdOut = stdout.ToString();
                    timeoutRes.StdErr = "Command timed out: " + fileName + " " + arguments;
                    return timeoutRes;
                }
                proc.WaitForExit();

                ProcessResult res = new ProcessResult();
                res.ExitCode = proc.ExitCode;
                res.StdOut = stdout.ToString();
                res.StdErr = stderr.ToString();
                return res;
            }
        }
    }
}
