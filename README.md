# FGOChaldeaSync (`v1.0.0`)

**FGO → Chaldea 資料自動匯出工具**

- **作者**：Blues
- **YouTube 頻道**：https://www.youtube.com/@Blue810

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
- **VirusTotal 掃描報告（`FGOChaldeaSync_v1.0.0.zip`）**：https://www.virustotal.com/gui/file/4347befb2edd70bd1052d3d065672016386db34b293bcc976ef4c91172a32957
  > 註：本程式為個人開發、未購買商業數位簽章的 `.NET` 工具，且需操作模擬器與代理還原，少數防毒的 AI 啟發式引擎（`MachineLearning/Anomalous`）可能出現誤報；Microsoft Defender、ESET、Kaspersky、BitDefender、TrendMicro 等 64 家主流引擎皆檢測為安全，本專案亦公開完整原始碼供檢視與自行編譯。
- **PublicKeyToken**：`d6dc83bd629636e4`
- **`FGOChaldeaSync_v1.0.0.zip` SHA-256**：`4347BEFB2EDD70BD1052D3D065672016386DB34B293BCC976EF4C91172A32957`
- **`FGOChaldeaSync.exe` SHA-256**：`E3AA865BB6423FF389FB116310D487110A18BD760D6ADAED2457E19C7EF591A8`

驗證指令（PowerShell）：
```powershell
Get-FileHash .\FGOChaldeaSync.exe -Algorithm SHA256
```

> **安全提醒**：請務必僅從本頁官方 Releases 連結下載；不論任何模式，匯出檔案請妥善保管、切勿任意外傳給第三方，如因外傳造成帳號或資料損失，後果自負。
