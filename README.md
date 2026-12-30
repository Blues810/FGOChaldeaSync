# FGOChaldeaSync (`v2.0.0`)

**FGO → Chaldea 資料自動匯出工具**

- **官方最新版下載**：https://github.com/Blues810/FGOChaldeaSync/releases/latest
- **版本更新紀錄**：[CHANGELOG.md](CHANGELOG.md)

本工具為 Windows 原生圖形化執行檔（`FGOChaldeaSync.exe`），無須安裝 Python、無須額外執行環境，**`v2.0.0` 起內建輕量抓包代理，預設完全免安裝 Reqable**，直接雙擊開啟即可操作。

> **前置環境需求**：電腦只需安裝 **雷電模擬器 (LDPlayer 9 / LDPlayer 14)**（官網下載：https://tw.ldplayer.net/ ）。程式亦保留「Reqable 備援模式」（如需切換再另安裝 Reqable：https://reqable.com/download ）。

---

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
   - 需要操作時會以醒目黃色提示框與倒數秒數提醒。
5. **內建輕量代理、全自動設定與完整還原**：
   - **預設免裝 Reqable**：內建純記憶體暫時 Root CA（私鑰不落碟、效期 `-2d ~ +7d`、結束即銷毀）與輕量 HTTPS 代理，僅針對目標 FGO 網域解密（其餘連線純 TCP 直通），並透過 `adb reverse` 走本機動態空埠——**不觸發 Windows 防火牆、不受 VPN 影響、完全不動 Windows 系統代理與 Windows 憑證**。
   - 自動開啟雷電模擬器 ADB 偵錯與 Root（結束後自動還原 `leidian0.config`），完整支援 **雷電 9（Android 9 `tmpfs`）** 與 **雷電 14（Android 14 Conscrypt APEX `nsenter`）** 系統憑證掛載與卸載。
   - 保留 **Reqable 備援模式** 選項供過渡期使用；且支援外部可選 `proxy_domains.txt` 自行追加 FGO 網域（格式錯誤會自動退回內建清單）。
6. **跨電腦與多版本雷電偵測、全自動點擊進入遊戲**：
   - **雷電多版本自動偵測＋可選切換**：同時裝有雷電 9 與雷電 14 時，預設自動偵測目前執行中模擬器，也可直接由下拉選單指定版本。
   - **全自動點擊進入遊戲（可勾選開關）**：啟動 FGO 後透過畫面分析避開純黑載入與系統彈窗，自動點擊安全區域通過片頭與標題畫面觸發 `topLogin`；若偵測到帳號登入視窗會自動暫停並提示手動登入。
7. **內建輔助與去敏排錯紀錄**：
   - **離線去敏既有檔案...**：不需啟動模擬器，即可將已匯出的 `.txt`／`.json` 轉為去敏版 Chaldea JSON。
   - **崩潰自動偵測與手動還原設定**：開啟程式若偵測到上次異常中斷留下的 `restore_state.json`，會主動提示立即一鍵還原代理、`adb reverse` 與模擬器設定。
   - **去敏排錯紀錄**：內建「複製去敏紀錄」與「匯出排錯檔...」按鈕，並於 `logs/` 自動保留最近 5 份紀錄（自動遮罩本機使用者路徑且絕不寫入任何帳號憑證）。

---

## 完整操作教學（從零開始）

### 第一步：安裝前置軟體（只需做一次）

1. **安裝雷電模擬器 (LDPlayer 9 / LDPlayer 14)**
   - 前往官網下載安裝：https://tw.ldplayer.net/
   - 開啟雷電模擬器，在裡面安裝 **FGO**（繁中服 Google Play 版或官網 MyCard APK 版皆可）並**先登入好你的遊戲帳號**。
2. **（可選）Reqable 備援模式**
   - **`v2.0.0` 預設使用內建輕量代理，不需要安裝 Reqable！**
   - 僅在需要使用「Reqable 備援模式」時，才需前往 https://reqable.com/download 安裝 Windows 版並先手動開啟一次完成初始化（之後關閉 Reqable，交由本工具自動啟動）。

### 第二步：下載並執行 `FGOChaldeaSync` 匯出資料

1. **下載程式**
   - 前往官方 Releases 下載最新版壓縮檔：https://github.com/Blues810/FGOChaldeaSync/releases/latest
   - 解壓縮後，雙擊執行 **`FGOChaldeaSync.exe`**。
2. **確認環境偵測狀態**
   - 視窗最上方會自動顯示偵測結果：
     - `雷電模擬器：✔ 已偵測`
     - `Reqable：✔ 已偵測`
   - 若其中一項顯示 `✘ 未偵測`（例如裝在自訂資料夾），直接點擊該紅字或按 **「程式路徑設定...」** 手動指定安裝位置即可。
3. **選擇匯出設定**
   - **遊戲伺服器**：選擇你要匯出的區服（預設 **繁中服 TW**）。
   - **匯出模式**：建議維持預設的 **「去敏模式（推薦）」**（自動剔除帳號驗證資訊，不留原始抓包檔，更安全）。
   - **匯出資料夾**：預設為程式同資料夾下的 `exports`（會自動建立），也可按 **「瀏覽...」** 改成其他資料夾。
   - **全自動模式**：預設勾選（會自動偵測模擬器畫面點擊進入遊戲）。
4. **開始匯出**
   - 點擊藍色按鈕 **「開始匯出」**。
   - 程式會自動依序完成：開啟模擬器 ADB → 掛載系統憑證 → 啟動 Reqable（不動電腦代理，不影響上網）→ 套用模擬器代理 → 開啟 FGO 並自動點擊進入遊戲 → 擷取登入資料。
   - **什麼時候需要手動操作？**
     - 正常已登入狀態下**全程免動手**（約 1～2 分鐘完成）。
     - 若模擬器內剛好跳出**遊戲版本更新彈窗**或**重新登入帳號視窗**，程式會自動暫停點擊並以黃色提示框通知你，手動點完進入遊戲主畫面即可。
5. **自動還原與取得檔案**
   - 抓到資料後，程式會自動匯出檔案，並**自動清除模擬器代理、卸載憑證、關閉 Reqable、還原雷電模擬器原始設定**。
   - 出現「匯出完成」視窗時按 **「是」**，就會直接開啟匯出資料夾並反白選取檔案（例如 `latest_tw_toplogin_sanitized.json`）。

### 第三步：將匯出的檔案匯入 Chaldea

- **Chaldea 官網**：https://chaldea.center/
- **Chaldea 官方 HTTPS 抓包匯入教學**：https://docs.chaldea.center/zh/guide/import_https/

1. 開啟 **Chaldea**，確認上方選擇的帳號與你的 FGO 伺服器一致（例如 **繁中服 TW**）。
2. 點選首頁 **「導入」** → **「Https監聽」** → 右上角 **檔案導入圖示** → **「從文件」**。
3. 選擇剛剛匯出的檔案：
   - 去敏模式：`latest_tw_toplogin_sanitized.json`（其他服則為 `latest_<伺服器代號>_toplogin_sanitized.json`）
   - 完整模式：`latest_tw_toplogin_chaldea.txt`
4. 確認畫面顯示的從者、禮裝、素材數量無誤後，按右下角 **「導入」** 即完成同步！
   - 💡 **小提醒**：如果你以前用「未去敏檔」匯入過，第一次改用「去敏檔」時 Chaldea 會跳出 `Last imported / Current importing (Anonymous)` 的多帳號防呆確認視窗，把滑桿拉到最右邊按「確定」匯入一次後，之後再匯入就不會再跳提示。

---

## 常見問題（FAQ）

- **Q：中途按取消或意外關閉，模擬器無法上網怎麼辦？**  
  A：開啟 `FGOChaldeaSync.exe`，點右上角的 **「手動還原設定」** 即可一鍵回復代理與雷電模擬器設定。
- **Q：匯出資料夾裡為什麼有兩個內容一樣的檔案？**  
  A：`latest_...` 是固定檔名（每次覆蓋，方便在 Chaldea 每次選同一個檔）；帶日期時間的是歷史備份檔。
- **Q：開啟程式時 Windows SmartScreen 或少數防毒跳提醒？**  
  A：因個人免費工具未購買商業數位簽章，可先用 PowerShell `Get-FileHash .\FGOChaldeaSync.exe -Algorithm SHA256` 比對下方官方校驗碼，確認為官方原版即可安心使用。

---

## 官方下載與安全驗證 (`v2.0.0`)

- **官方最新版下載**：https://github.com/Blues810/FGOChaldeaSync/releases/latest
- **PublicKeyToken**：`d6dc83bd629636e4`
- **`FGOChaldeaSync.exe` SHA-256**：`FCFDB703EF683444C92E47DFC50229844A1A99943416DD41136CCA6B37EC7600`
- **壓縮檔（`.zip`）SHA-256 與 VirusTotal 掃描報告**：請見對應版本 [GitHub Releases](https://github.com/Blues810/FGOChaldeaSync/releases/latest) 頁面說明與隨附的 `SHA256SUMS.txt`。

驗證指令（PowerShell）：
```powershell
Get-FileHash .\FGOChaldeaSync.exe -Algorithm SHA256
```

> 註：本程式為個人開發、未購買商業數位簽章的 `.NET` 工具，且需操作模擬器與代理還原，少數防毒的 AI 啟發式引擎（`MachineLearning/Anomalous`）可能出現誤報；主流防毒皆檢測為安全，本專案亦公開完整原始碼供檢視與自行編譯。

---

## 免責聲明與注意事項

1. **非官方工具聲明**：本工具為玩家個人開發之開源輔助工具，與《Fate/Grand Order》各區營運／開發商及 Chaldea 開發團隊皆無任何關聯或合作關係，僅供個人同步遊戲進度至 Chaldea 使用。
2. **運作原理與隱私**：本工具全程於使用者本機執行，僅協助自動化設定雷電模擬器、Reqable 本機代理與擷取 `topLogin` 登入回應，**不會收集或上傳任何帳號資料至第三方伺服器**；完整原始碼已公開供檢視與自行編譯。
3. **風險自負**：使用前請確認了解抓包原理與可能風險，**若不信任本方式請勿使用**；使用本工具所產生之任何風險、帳號異常或資料損失，皆由使用者自行承擔。
4. **檔案保管提醒**：原始 `topLogin` 回應包含 `userId`、`usk`、`authKey`、`secretKey` 等帳號驗證憑證，請優先使用預設的「去敏模式」；**不論任何模式，匯出檔案皆切勿任意外傳給第三方或上傳公開平台**，如因外傳造成損失後果自負。
5. **版本相容性與區服限制**：
   - 不保證本方法適用於未來所有遊戲客戶端更新。
   - **繁中服 (TW)／簡中服 (CN)** 支援官方客戶端直接抓包；**日服 (JP)／美服 (NA)** 因官方客戶端具額外 SSL 校驗或模擬器限制，可能無法直接透過常規代理抓包。
6. **憑證效期提醒**：若日後突然無法抓包或連線異常，請檢查 Reqable 根憑證是否已過期，必要時請於 Reqable 中重新產生憑證。

---

## 自行重新編譯

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```
