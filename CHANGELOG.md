# 版本更新紀錄（Changelog）

本文件記錄 `FGOChaldeaSync` 各公開版本的重點更新與修正內容。  
各版本壓縮檔、完整 `SHA256SUMS.txt` 校驗檔與 VirusTotal 掃描報告請見 [GitHub Releases](https://github.com/Blues810/FGOChaldeaSync/releases)。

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
