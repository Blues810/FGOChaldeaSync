# 版本更新紀錄（Changelog）

本文件記錄 `FGOChaldeaSync` 各公開版本的重點更新與修正內容。  
各版本壓縮檔、完整 `SHA256SUMS.txt` 校驗檔與 VirusTotal 掃描報告請見 [GitHub Releases](https://github.com/Blues810/FGOChaldeaSync/releases)。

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
