# 版本更新紀錄（Changelog）

本文件記錄 `FGOChaldeaSync` 各公開版本的重點更新與修正內容。  
各版本壓縮檔、完整 `SHA256SUMS.txt` 校驗檔與 VirusTotal 掃描報告請見 [GitHub Releases](https://github.com/Blues810/FGOChaldeaSync/releases)。

---

## [v2.0.2] - 2026-12-30

- **Release 頁面**：https://github.com/Blues810/FGOChaldeaSync/releases/tag/v2.0.2

### 體驗提升與全面防呆
- **單一實例保護＋靜默喚醒原視窗**：透過 `static Mutex`（含 `owned` 釋放旗標與 `AbandonedMutexException` 崩潰容錯）防止重複開啟多個視窗造成模擬器與 `restore_state.json` 衝突；重複雙擊時精準喚回既有 `FGOChaldeaSync` 視窗至前景，不跳多餘確認框。
- **啟動目錄防呆**：寫入設定或紀錄前先偵測是否直接從 `.zip` 壓縮檔暫存目錄（`%TEMP%`）啟動或所在目錄無寫入權限，主動提醒先完整解壓縮至一般資料夾再執行。
- **檢查最新版本功能（可開關）**：新增「啟動時自動檢查更新」勾選框（預設開啟）與底部手動「檢查更新」連結；透過 `TLS 1.2` `HEAD` 重導向偵測官方 GitHub Releases 最新穩定版（零 API 限額、過濾預發布標籤、絕不自動下載覆蓋 `.exe`）。
- **Chaldea 快捷連結與匯出完成一鍵操作列**：底部狀態列與新版匯出完成視窗整合 **開啟資料夾 (反白選檔)**、**複製檔案路徑**、**Chaldea 網頁版（`chaldea.center`）** 與 **Chaldea PC 版官方載點**。
- **歷史匯出檔差異摘要**：覆蓋前自動讀取上次匯出檔，於日誌與完成視窗呈現從者／道具／圖鑑／指令紋章／關卡筆數增減差異（首次或舊檔異常時靜默降級回單次摘要，不中斷匯出）。
- **「修復模擬器網路」按鈕改名＋無狀態檔急救模式**：將原「手動還原設定」更名為更直覺的「修復模擬器網路」並補上 ToolTip 說明；即使不存在 `restore_state.json`，亦可經確認後針對指定模擬器實例強制清除全部全域代理鍵、移除 `adb reverse` 與卸載暫時憑證（若 ADB 未開啟將自動暫時啟用並於清理後還原設定，且含多開提醒文案）。
- **雷電 14 關機寫檔競爭防護、ADB 離線殭屍自癒與連接埠占用即時偵測**：新增 `leidianX.config` 寫入後讀回驗證重試機制（`WriteAndVerifyLdConfig`）並加長關機存檔緩衝時間；於連線前先檢查雷電預設 ADB 埠（`127.0.0.1:5555` 等）是否正被其他 Windows 程式占用，命中即於 1 秒內直接點出占用程式名稱與 PID，免去空等逾時；於等待 ADB 時自動清理 `offline` 殭屍狀態。
- **跨服誤選防呆與小幅優化**：掃描不到選定伺服器 FGO 套件時主動比對其餘 4 服並提示實際安裝的區服；離線去敏歷史備份檔改為中性前綴 `fgo_toplogin_sanitized_...`；`README.md` 同步補齊多版本／多開 ADB 埠提醒與更新檢查隱私說明。

---

## [v2.0.1] - 2026-12-30

- **Release 頁面**：https://github.com/Blues810/FGOChaldeaSync/releases/tag/v2.0.1

### 改進與修正（雷電 14 探測鏈與介面／文件文字對齊）
- **多工具模擬器代理探測鏈與精確日誌分級**：代理連通性預檢改為依序嘗試 `busybox wget` → `toybox wget` → `curl` → `nc` → `toybox nc`，並明確區分「模擬器未內建探測工具（`Info`，屬環境差異）」與「代理通道實際連線失敗（`Warn`）」，解決雷電 14（Android 14 無 `busybox`）誤印探測警告並大幅提升排錯紀錄辨識度。
- **介面殘留舊字清理**：更新「程式路徑設定」提示、「未偵測到程式」對話框與初始提示文字，全面對齊 `v2.0` 預設內建輕量代理免裝 Reqable 的流程。
- **說明文件與免責聲明同步**：更新 `README.md` 操作步驟、FAQ 與免責聲明（補充純記憶體暫時 CA、`adb reverse`、去敏排錯紀錄外傳提醒與 Reqable 備援模式憑證效期說明）。

---

## [v2.0.0] - 2026-12-30

- **Release 頁面**：https://github.com/Blues810/FGOChaldeaSync/releases/tag/v2.0.0

### 重大更新（內建輕量抓包代理、預設免裝 Reqable）
- **雙抓包引擎模式**：
  - **預設「內建輕量代理（推薦）」**：免安裝 Reqable、透過動態空埠 + `adb reverse` 與模擬器連線，**不觸發 Windows 防火牆、不受電腦 VPN／多網卡影響、完全不動 Windows 系統代理與 Windows 憑證**。
  - **保留「Reqable 備援模式」**：過渡期間保留既有 Reqable 流程作為安全退路。
- **純記憶體暫時 Root CA 與執行緒安全葉憑證快取**：
  - 每次匯出即時在記憶體產生專用 RSA-2048 Root CA（私鑰純 RAM 不落碟、結束即銷毀），效期設為 `NotBefore = UtcNow - 2 天`、`NotAfter = UtcNow + 7 天`（同時防時鐘偏差與保持短效乾淨）；同網域葉憑證採併發加鎖快取，上游維持嚴格官方憑證驗證與 TLS 1.2+。
- **最小權限解密與完整 HTTP/1.1 串流引擎**：
  - 僅對目標 FGO 五服網域解密，其餘流量純 TCP 直通；完整支援 `Content-Length`、`Transfer-Encoding: chunked`、`Keep-Alive`、`gzip`/`deflate`，僅對含 `key=toplogin` 的回應啟用 32 MB 上限旁路擷取。
  - 支援外部可選 `proxy_domains.txt` 自行追加網域（附格式驗證與安全退回內建清單）。
- **雷電模擬器多版本自動偵測＋可選切換**：同時裝有雷電 9 與雷電 14 時，可自動偵測執行中版本或由下拉選單直接切換。
- **去敏排錯紀錄與崩潰自動偵測還原**：
  - 啟動自動印出環境健檢標頭（OS、UTC 時差、Android 版本／API、APEX 狀態、ADB 版本）與代理連線統計；GUI 新增「複製去敏紀錄」與「匯出排錯檔...」，並於 `logs/` 自動保留最近 5 份去敏紀錄。
  - 開啟程式若偵測到異常中斷殘留的 `restore_state.json`，主動提示立即還原代理與 `adb reverse`。
  - 修正高 DPI（125%）下按鈕與標籤微切字問題。

---

## [v1.0.4] - 2026-12-30

- **Release 頁面**：https://github.com/Blues810/FGOChaldeaSync/releases/tag/v1.0.4

### 重大相容性支援與修復（完整支援雷電模擬器 14 / Android 14）
- **支援 Android 14 Conscrypt APEX 系統憑證掛載與還原**：偵測到 `/apex/com.android.conscrypt/cacerts` 時，自動執行 `mount --bind` 並透過 `nsenter` 注入 `zygote`、`zygote64` 與執行中 App 的 mount namespace（解決雷電 14 / Android 14 下 Chrome 報 `NET::ERR_CERT_AUTHORITY_INVALID`、FGO 報「伺服器連線中斷」的問題），結束還原時一併卸載；同時完全相容雷電 9（Android 9）。
- **修復 FGO 在雷電 14 無法自動啟動**：改用雷電原生 `ldconsole runapp` 優先啟動 FGO，並備援 `cmd package resolve-activity` + `am start` 與 `monkey`。
- **補齊 `LDPlayer14`／`LDPlayer12` 自動偵測**：於登錄檔與全硬碟路徑掃描加入雷電 14／12 預設路徑。
- **暫存憑證改寫 `%TEMP%` 並用完即刪**：從 Windows 憑證存放區或本機代理自動匯出的憑證一律寫至 `%TEMP%`，不寫入 Reqable 自己的 `certificate` 資料夾，避免被執行中的 Reqable 自動移除。

---

## [v1.0.3] - 2026-12-30

- **Release 頁面**：https://github.com/Blues810/FGOChaldeaSync/releases/tag/v1.0.3

### 改進與修正（全新安裝 Reqable 免手動導出憑證）
- **三層自動取得 Reqable CA 憑證（免管理員權限）**：修正全新安裝 Reqable 的電腦因尚未產生 `%APPDATA%\Reqable\certificate\reqable-root.crt` 而報「找不到 Reqable CA 憑證」的問題。現在依序自動檢查：
  1. `%APPDATA%\Reqable\certificate\` 既有 `.crt`／`.pem` 憑證檔；
  2. 以唯讀模式從 Windows 根憑證存放區（`CurrentUser\Root`／`LocalMachine\Root`）自動匯出 `Reqable CA` 公開憑證；
  3. 若尚未安裝 Windows 憑證，則自動啟動 Reqable 並透過本機代理嘗試下載 `http://reqable.com/cert`。
- **更新新手安裝說明**：於 `README.md` 明確標註免另裝外部 ADB、免於 Reqable 內手動安裝 Android 證書。

---

## [v1.0.2] - 2026-12-29

- **Release 頁面**：https://github.com/Blues810/FGOChaldeaSync/releases/tag/v1.0.2

### 修正（Android 9 模擬器代理還原修復）
- **完整清除全部 Android 全域代理鍵**：修正結束還原時僅刪除 `http_proxy` 導致 Android 9 重啟模擬器後從 `global_http_proxy_host` / `global_http_proxy_port` 自動回彈殘留代理、進而造成 FGO 顯示「伺服器連線中斷」的問題；現在會一併刪除 `http_proxy`、`global_http_proxy_host`、`global_http_proxy_port`、`global_http_proxy_exclusion_list`、`global_proxy_pac_url` 並執行 `sync` 寫回磁碟。
- **防呆偵測殘留 Reqable 代理**：啟動前若偵測到模擬器已殘留指向本機 Reqable 連接埠的舊代理，不再將其誤存為「原始代理設定」，確保結束還原時徹底清空。

---

## [v1.0.1] - 2026-12-29

- **Release 頁面**：https://github.com/Blues810/FGOChaldeaSync/releases/tag/v1.0.1

### 改進與修正（預防性加固）
- **強化系統碟 fallback（Method B）還原一致性**：切換 `standaloneSysVmdk = true` 與寫入憑證前先持久化 `restore_state.json`；還原時區分「憑證檔確實不存在」與「ADB 斷線無法確認」，避免誤判卡死或漏刪憑證，並保留既有模擬器序號不被空值覆寫。
- **補強去敏與摘要解析的型別防禦**：統一 `response`、`userGame`、`tblUserGame` 的陣列反序列化處理（同時相容 `object[]` 與 `ArrayList`），確保去敏欄位（`name = "Anonymous"`、清空 `friendCode`）與摘要統計一致。
- **統一背景執行緒與視窗關閉收尾**：匯出、離線去敏與手動還原三條背景工作統一回到 UI 執行緒安全檢查關閉旗標，避免在 UI 執行緒阻塞等待造成死鎖。
- **發版與驗證體驗優化**：`build.ps1` 編譯完成後自動輸出 `FGOChaldeaSync.exe` SHA-256，Release 隨附標準 `SHA256SUMS.txt` 校驗檔。

---

## [v1.0.0] - 2026-12-29

- **Release 頁面**：https://github.com/Blues810/FGOChaldeaSync/releases/tag/v1.0.0

### 首次公開發布
- **Windows 原生圖形化工具（`FGOChaldeaSync.exe`）**：免安裝 Python 或額外執行環境，直接開啟即可操作。
- **一鍵全自動抓包與完整還原**：自動開啟雷電模擬器 ADB／Root、透過 `tmpfs` 掛載 Reqable 系統憑證（含系統碟 fallback 與還原刪除機制）、啟動 Reqable 時自動關閉 Windows 系統代理（不影響電腦上網）、套用模擬器代理並在結束或取消時完整還原。
- **多伺服器與雙版本支援**：支援繁中服（自動偵測 Google Play 與官網 MyCard APK）、簡中服、日服、美服、韓服。
- **預設去敏模式與離線去敏工具**：自動剔除 `userId`、`usk`、`authKey`、`secretKey`、`session`、`sign`、`friendCode`、`name` 等帳號敏感欄位且不輸出原始抓包檔，直接產出可匯入 Chaldea 的 JSON；另提供完整模式與離線去敏既有檔案功能。
- **跨電腦偵測與全自動點擊進遊戲**：自動偵測雷電模擬器與 Reqable 安裝路徑（找不到時提供官網連結與手動設定）；可透過畫面分析自動點擊標題畫面觸發 `topLogin`。
