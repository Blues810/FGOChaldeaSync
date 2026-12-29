# FGOChaldeaSync (`v1.0.0`)

**FGO → Chaldea 資料自動匯出工具**

- **作者**：Blues

本工具為 Windows 原生圖形化執行檔（`FGOChaldeaSync.exe`），無須安裝 Python 或額外環境，直接雙擊開啟即可操作。

> **前置環境需求**：電腦需先安裝 **雷電模擬器 (LDPlayer)**（官網下載：https://tw.ldplayer.net/ ）與 **Reqable**（官網下載：https://reqable.com/download ）。程式啟動時會自動偵測兩者，若找不到會提示官網下載網址或讓你手動指定安裝路徑。

## 主要功能

1. **下拉選單選擇遊戲伺服器**：
   - 支援 **繁中服 (TW)**（自動偵測 Google Play 與官網 MyCard APK 雙版本）、**簡中服 (CN)**、**日服 (JP)**、**美服 (NA)**、**韓服 (KR)**，自動偵測對應的 Android 套件並以伺服器代號區分匯出檔名（如 `latest_tw_toplogin_sanitized.json`）。
2. **下拉選單選擇匯出模式**：
   - **去敏模式（推薦／預設）**：輸出前剔除所有帳號識別與憑證資訊（`userId`、`usk`、`authKey`、`secretKey`、`session`、`sign`、`friendCode`、`name`、`deviceinfo` 等），且**不寫出任何原始抓包 `.txt` 檔**，僅輸出乾淨且可直接匯入 Chaldea 的 `.json` 檔。
   - **完整模式（含帳號憑證，切勿外傳）**：同時輸出原始 `topLogin` 抓包檔（`.txt`）與解碼後標準 JSON（`.json`）。
     > **安全警告**：完整模式輸出檔案包含 `userId`、`usk`、`authKey`、`secretKey` 等登入驗證資訊，**切勿任意外傳給第三方**；無論使用何種模式，匯出檔案請妥善保管切勿外傳，如因外傳造成任何帳號或資料損失，後果自負。
3. **可自訂匯出資料夾**：
   - 預設為執行檔同目錄下的 `exports` 資料夾（執行時若不存在會自動建立）。
   - 可按 **瀏覽...** 改為其他資料夾、按 **預設** 回復預設路徑、按 **開啟資料夾** 快速開啟檔案總管（並會自動記憶上次設定）。
4. **即時進度條與手動操作提示**：
   - 依階段顯示目前進度（`0%`～`100%`）與詳細執行紀錄。
   - 需要你操作時（例如進入雷電模擬器點擊 FGO 直到主畫面）會以醒目黃色提示框與倒數秒數提醒。
5. **全自動設定與完整還原**：
   - 自動開啟雷電模擬器 ADB 偵錯與 Root（結束後自動還原 `leidian0.config`）。
   - 自動透過 `tmpfs` 安裝 Reqable 系統 CA 憑證（無須改寫系統碟；若走系統碟 fallback，還原時會自動刪除系統碟內的憑證檔）。
   - 啟動 Reqable 前自動暫時關閉其 `proxySystem`（**不更改 Windows 系統代理、不影響 PC 上網**），僅設定模擬器全域代理並於結束或按「停止並還原」時自動清除。
6. **跨電腦自動偵測與全自動點擊進入遊戲**：
   - **跨電腦路徑偵測**：依序透過「執行中程序 → Windows 登錄檔（Uninstall / 軟體登錄鍵）→ 全硬碟掃描」自動尋找雷電模擬器與 Reqable；若仍找不到會自動彈出選擇視窗，亦可透過介面 **「程式路徑設定...」** 手動指定。
   - **全自動點擊進入遊戲（可勾選開關）**：啟動 FGO 後透過畫面分析避開純黑載入與系統彈窗，自動點擊安全區域通過片頭與標題畫面觸發 `topLogin`；若偵測到帳號登入視窗會自動暫停並提示手動登入。
7. **內建輔助功能**：
   - **離線去敏既有檔案...**：不需啟動模擬器，即可將已匯出的 `.txt`／`.json` 轉為去敏版 Chaldea JSON。
   - **手動還原設定**：若曾發生異常中斷，可一鍵從 `restore_state.json` 還原所有設定。

## 在 Chaldea 中匯入資料

- **Chaldea 官網**：https://chaldea.center/
- **Chaldea 官方 HTTPS 抓包匯入教學**：https://docs.chaldea.center/zh/guide/import_https/

1. 開啟 **Chaldea**，確認上方帳號與你所選的伺服器一致（例如 **繁中服 (TW)**）。
2. 點選首頁 **匯入 (Import)** → **HTTPS 監聽** → **從檔案匯入**。
3. 選擇匯出資料夾內的 `latest_<伺服器代號>_toplogin_sanitized.json`（去敏模式，例如繁中服為 `latest_tw_toplogin_sanitized.json`）或 `latest_<伺服器代號>_toplogin_chaldea.txt`（完整模式，例如 `latest_tw_toplogin_chaldea.txt`）即可完成同步。
   - 註：若先前曾用未去敏檔匯入過，首次改用去敏檔時 Chaldea 會跳出 `Last imported / Current importing (Anonymous)` 多帳號防呆警告，將滑桿拉到最右按「確定」匯入一次後，之後就不會再跳提示。

## 重新編譯

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

## 官方下載與安全驗證 (`v1.0.0`)

- **官方最新版下載**：https://github.com/Blues810/FGOChaldeaSync/releases/latest
- **VirusTotal 掃描報告（`FGOChaldeaSync_v1.0.0.zip`）**：https://www.virustotal.com/gui/file/aeb21477e122400e3f78990b75c01c202a6cccd45f796fef5f9398055327c02b
- **PublicKeyToken**：`d6dc83bd629636e4`
- **`FGOChaldeaSync_v1.0.0.zip` SHA-256**：`AEB21477E122400E3F78990B75C01C202A6CCCD45F796FEF5F9398055327C02B`
- **`FGOChaldeaSync.exe` SHA-256**：`E40C09AF4C74781334D0CAFAAB9BF3645A195DD365DA68463D37F388A78F17AF`

驗證指令（PowerShell）：
```powershell
Get-FileHash .\FGOChaldeaSync.exe -Algorithm SHA256
```

> 註：本程式為個人開發、未購買商業數位簽章的 `.NET` 工具，且需操作模擬器與代理還原，少數防毒的 AI 啟發式引擎（`MachineLearning/Anomalous`）可能出現誤報；主流防毒皆檢測為安全，本專案亦公開完整原始碼供檢視與自行編譯。

## 免責聲明與注意事項

1. **非官方工具聲明**：本工具為玩家個人開發之開源輔助工具，與《Fate/Grand Order》各區營運／開發商及 Chaldea 開發團隊皆無任何關聯或合作關係，僅供個人同步遊戲進度至 Chaldea 使用。
2. **運作原理與隱私**：本工具全程於使用者本機執行，僅協助自動化設定雷電模擬器、Reqable 本機代理與擷取 `topLogin` 登入回應，**不會收集或上傳任何帳號資料至第三方伺服器**；完整原始碼已公開供檢視與自行編譯。
3. **風險自負**：使用前請確認了解抓包原理與可能風險，**若不信任本方式請勿使用**；使用本工具所產生之任何風險、帳號異常或資料損失，皆由使用者自行承擔。
4. **檔案保管提醒**：原始 `topLogin` 回應包含 `userId`、`usk`、`authKey`、`secretKey` 等帳號驗證憑證，請優先使用預設的「去敏模式」；**不論任何模式，匯出檔案皆切勿任意外傳給第三方或上傳公開平台**，如因外傳造成損失後果自負。
5. **版本相容性與區服限制**：
   - 不保證本方法適用於未來所有遊戲客戶端更新。
   - **繁中服 (TW)／簡中服 (CN)** 支援官方客戶端直接抓包；**日服 (JP)／美服 (NA)** 因官方客戶端具額外 SSL 校驗或模擬器限制，可能無法直接透過常規代理抓包。
6. **憑證效期提醒**：若日後突然無法抓包或連線異常，請檢查 Reqable 根憑證是否已過期，必要時請於 Reqable 中重新產生憑證。
