<div align="center"><img src="images/yat-logo.png" alt="YAT Logo" width="56" /></div>

# YAT 快速入門指南（Quick Start Guide）

**版本 v0.7.0｜適用於半導體產品工程師（Product Engineer）**

---

## 01 — 開始使用（Getting Started）

**YAT** 是專為半導體產品與測試資料分析設計的 Windows 離線桌面工具，協助工程師快速完成 **FT Datalog 批次匯入**、**資料檢視**、**統計圖表繪製** 與 **PowerPoint 報告彙整**。

### 系統需求與啟動方式
- **支援作業系統**：Windows 10 / Windows 11（64 位元 `win-x64`）。
- **免安裝執行環境**：YAT 採用 **自包含部署（Self-contained Deployment）**，已內建所需 .NET Runtime，無需額外安裝 .NET SDK 或 Runtime。
- **安裝與啟動**：
  1. 前往官方發行頁面下載 `YAT-v0.7.0-win-x64.zip`：[https://github.com/a155137/YAT/releases](https://github.com/a155137/YAT/releases)
  2. 將壓縮檔完整解壓縮至本機資料夾（建議避免直接於壓縮預覽視窗內執行）。
  3. 雙擊 `YAT.exe` 即可啟動應用程式。

### 自動更新與手動更新流程
- **自動檢查**：YAT 每日於啟動時自動檢查一次更新；若有新版本，將跳出更新通知視窗，需由使用者明確確認後才會下載並安裝。
- **手動檢查**：隨時於主選單點選 **`Help > Check for Updates...`** 開啟更新視窗：
  1. 檢視 `Current version`、`Available version` 與 `Release Notes`。
  2. 點選 **`Download`** 下載更新套件（完整包或差異更新包）。
  3. 驗證完成後點選 **`Install Update`**，YAT 將自動套用更新並重新啟動。

---

## 02 — 工作表操作（Worksheet）

YAT 主視窗左側為 **`Project Explorer`**（管理專案與工作表）及 **`Graphs`**（圖表管理），右側為高效能虛擬化工作表檢視區。

![主視窗與工作表畫面](images/01-main-worksheet.png)

### 從 Excel 複製並貼上資料
1. 在 Excel 中選取包含**第一列欄位標題**的儲存格範圍並複製（`Ctrl+C`）。
2. 切換至 YAT 空白工作表（或點選目標欄標題），按下 **`Ctrl+V`**：
   - **未選取任何欄位時**：`Ctrl+V` 會自動附加新欄位至工作表。
   - **已點選特定欄標題時**：`Ctrl+V` 會將資料貼入該欄起算之欄位範圍。

### 基本工作表與欄位操作
- **切換與新增工作表**：於左側 `Project Explorer` 點選工作表即可切換；於專案節點按右鍵可選擇 **`New Worksheet`**。
- **分頁瀏覽與捲動**：工作表支援垂直/水平捲動，大型資料集可透過右上角 **`Previous`** / **`Next`** 切換顯示分頁。
- **欄位操作**：工作表網格本身為**唯讀檢視**（Read-only）以確保原始量測資料一致性；若需調整欄位，可點選欄標題（支援拖曳多選）後按右鍵，使用 **`Copy Selected Columns`**（`Ctrl+C`）或 **`Delete Selected Columns`**（`Delete`），或重新貼上／匯入更新資料。

### 資料篩選（Filter Data）
在建立圖表或統計分析（`Graph` / `Statistics`）的設定視窗中，點選 `Filter` 列右側 **`Edit...`** 開啟 **`Filter Data`** 視窗：
- **條件數量與欄位**：單一篩選最多可設定 **20 個條件**（可針對一個或多個欄位設定條件），所有條件一律以 **AND** 邏輯交集組合（不支援跨條件 **OR**）。
- **多值選取**：文字與數值欄位皆支援 **`is any of`** / **`is not any of`**，可開啟值選取視窗勾選多個目標值（含 `Select All` / `Clear`）。
- **數值範圍篩選**：數值欄位支援 **`between`**（閉區間範圍篩選）及 **`=`**、**`!=`**、**`<`**、**`<=`**、**`>`**、**`>=`**；文字欄位支援 `is any of`、`is not any of`、`is`、`is not`。
- **缺值處理**：使用 `is any of` / `is not any of` 時，可透過 **`(Missing)`** 核取方塊決定是否包含缺值；數值比較與 `between` 條件則一律排除缺值。

### 儲存與開啟專案（`.yat`）
- **`File > Save`**（`Ctrl+S`） / **`File > Save As...`**（`Ctrl+Shift+S`）：將目前所有工作表與資料儲存為 `.yat` 專案檔。
- **`File > Open Project...`**（`Ctrl+O`）：開啟既有的 `.yat` 專案繼續分析。

---

## 03 — 建立統計圖表（Create Graphs）

透過主選單 **`Graph`** 可針對目前作用中的工作表快速繪製統計圖表。

### 支援圖表類型
| 選單項目 | 圖表類型 | 常見工程用途 |
| :--- | :--- | :--- |
| **`Scatter Plot...`** | 散佈圖 | 觀察兩項電性參數相關性（如 `Vth_V` vs `Idsat_mA`），可選顯示迴歸線。 |
| **`Histogram...`** | 直方圖 | 檢視單一測項分佈形狀、組距與常態擬合曲線。 |
| **`Probability Plot...`** | 常態機率圖 | 檢查量測數據是否符合常態分佈與極端離群點。 |
| **`Empirical CDF...`** | 經驗累積分布圖 | 比較不同 Lot 或 Site 的累積百分位數分佈差異。 |
| **`Box Plot...`** | 盒鬚圖 | 快速比較多組別（如 `SITE`）或多項測項的中位數、四分位距與離群值。 |

### 操作範例：繪製分群與分面散佈圖
1. 點選 **`Graph > Scatter Plot...`** 開啟設定視窗。
2. 指派欄位角色：**`X-axis`** 選 `Vth_V`、**`Y-axis`** 選 `Idsat_mA`。
3. **分組（`Group`）與 `SITE` 排序**：將 **`Group`** 設為 `SITE`，圖表會自動依 Site 編號著色並顯示圖例（Legend）。
4. **多面板 / 分面（`Panel`）**：將 **`Panel`** 設為 `Lot`，系統將自動依不同 Lot 切分為並排子圖並統一座標軸範圍，便於跨批比對。
5. 若為 **`Box Plot...`**，其變數角色支援**多量測變數（Multiple Variables）**，可使用 **`Select All`** / **`Clear Selection`** 一次選取多個電性參數同時比較。
6. 點選 **`OK`** 產生圖表視窗。

<div class="fig-row">
  <figure class="shot" style="width:42%">
    <img src="images/02-graph-setup.png" alt="圖表設定視窗（Graph Setup）" />
    <figcaption>圖表設定視窗（Graph Setup）</figcaption>
  </figure>
  <figure class="shot" style="width:55%">
    <img src="images/03-graph-scatter.png" alt="分群與分面散佈圖（Scatter Plot）" />
    <figcaption>依 SITE 分組、依 Lot 分面之散佈圖（Scatter Plot）</figcaption>
  </figure>
</div>

<figure class="shot">
  <img src="images/04-graph-boxplot.png" alt="依 SITE 分組之盒鬚圖（Box Plot）" />
  <figcaption>依 SITE 分組之盒鬚圖（Box Plot）</figcaption>
</figure>

> **提示**：於圖表視窗內雙擊標題可編輯標籤、雙擊座標軸可調整刻度範圍、滾輪可縮放、雙擊繪圖區可重設視圖（**`Reset View`**）；按右鍵可開啟 **`Edit Labels...`**、**`Edit Axes...`**、**`Edit Legend...`**、**`Edit Appearance...`** 等微調視窗。

---

## 04 — 圖表管理與匯出（Graph Manager and Export）

### 管理已開啟的圖表
主視窗左側下方的 **`Graphs`** 面板會即時列出所有已開啟的圖表視窗：
- **切換 / 重新開啟視窗**：在 `Graphs` 清單中點選任一項目（或右鍵 **`Activate`**），即可立即將該圖表視窗帶至前景（含已最小化的視窗）。
- **調整順序與重新命名**：可上下拖曳清單項目調整順序（此順序將直接作為批次匯出簡報的投影片順序）；按右鍵可選擇 **`Rename`**（或雙擊項目名稱）及 **`Close`**，或點選面板上方 **`Close All`** 關閉全部圖表。

<div class="fig-row">
  <figure class="shot" style="width:60%">
    <img src="images/05-graph-manager.png" alt="Graphs 面板管理已開啟圖表" />
    <figcaption>左側 Graphs 面板管理已開啟圖表</figcaption>
  </figure>
  <figure class="shot" style="width:37%">
    <img src="images/05b-batch-pptx.png" alt="Batch PowerPoint Export 視窗" />
    <figcaption>Batch PowerPoint Export 設定視窗</figcaption>
  </figure>
</div>

### 單張圖片與投影片匯出
在任一圖表視窗內，可透過頂部 **`File`** 選單（或右鍵選單）執行匯出：
- **`Copy Image`**（`Ctrl+C`）：將目前圖表以高解析度 PNG 複製到剪貼簿，可直接貼入 Excel、Teams 或簡報。
- **`Export PNG...`**：將單張圖表匯出為 `.png` 圖檔。
- **`Export PowerPoint...`**：將單張圖表匯出為單頁 `.pptx` 簡報檔。

### 批次 PowerPoint 匯出（Batch PowerPoint Export）
1. 點選 `Graphs` 面板右上角的 **`PPTX`** 按鈕開啟 **`Batch PowerPoint Export`**。
2. 勾選欲匯出的圖表（預設依 `Graphs` 清單順序排列，可使用 `Select All` / `Clear`）。
3. 選擇 **`Layout (16:9)`**（每頁投影片配置張數，例如 `4 per slide (2×2)`）、**`Graph Theme`**（`Light` / `Dark`）及選填 **`Slide Title (optional)`**。
4. 點選 **`Export...`** 指定 `.pptx` 儲存位置；若勾選 **`Open PowerPoint after export`**，匯出完成後將自動開啟簡報。

---

## 05 — FT Datalog 匯入（FT Datalog Import）

透過 **`File > Import FT Datalog...`** 啟動三步驟 **`FT Datalog Import Wizard`**，可直接掃描並整合多批次終測（Final Test）原始檔案。

![FT 匯入精靈 Step 1](images/07-ft-import-step1.png)

### 操作步驟
1. **Step 1 — 選擇 Profile 與檔案**：於 **`Import Profile`** 下拉選單選擇設定檔（多階段時選取 **`Stage`**），再點選 **`Add Files...`** 或 **`Add Folder...`** 加入檔案；清單將依 **`Lot`** 分組顯示探索到的檔案、**`TestStage`**、角色（**`Original`** / **`Retest`**）與重測回合（如 **`R1`**）。
2. **Step 2 — 選擇量測測項**：在 **`Available Test Items`** 與 **`Selected Test Items`** 之間使用 **`Add >`**、**`< Remove`**、**`Select All >>`**、**`<< Clear All`** 挑選欲分析的測項，並可於上方搜尋框過濾名稱。
3. **Step 3 — 匯入至工作表**：確認 **`Target Worksheet Name`** 後點選 **`Import`**，畫面將即時顯示已處理列數、保留列數與過濾列數，完成後自動於工作表開啟資料。

### Multi-Lot、Original / Retest 保留原則與缺欄填補
YAT 會依 **`LotId`** 與標準化測試階段（canonical **`TestStage`**）獨立分組判斷每個批號的 BIN 保留原則：

| 來源檔案狀態 | 保留原則 |
| :--- | :--- |
| **Original（無 Retest）** | 保留全部有效資料列（Retain all）。 |
| **Original（有 Retest）** | 僅保留 Good BIN 與 Non-Retest Fail BIN。 |
| **較早的 Retest 回合（Earlier Retest rounds）** | 僅保留 Good BIN 與 Non-Retest Fail BIN。 |
| **最新 Retest 回合（Latest Retest round）** | 保留全部有效資料列（Retain all）。 |

- **跨 Lot 缺欄填補 `0.0`**：若使用者選取的某項量測欄位在特定 Lot 的檔案中**不存在（Missing Column）**，YAT 會於該 Lot 對應儲存格填入數值 **`0.0`**，並納入後續所有圖表與統計分析計算。
- **數值解析錯誤區別**：上述 `0.0` 填補僅適用於「整個欄位不存在於該 Lot」之情況；若欄位存在但儲存格內含無法解析的非數值文字（Parse Error），該情形**不會**被視為缺漏量測而自動補 `0.0`。

---

## 06 — FT Import Profile 建立器（FT Import Profile Builder）

當導入新機台或新客戶的 Datalog 格式時，可透過 **`File > FT Profile Manager...`** 新增或編輯 `Import Profile`。

<figure class="shot shot-large">
  <img src="images/06-profile-builder-visual.png" alt="Profile Builder Step 2 視覺化檔名規則編寫" />
  <figcaption>Profile Builder Step 2 視覺化雙樣本檔名規則編寫</figcaption>
</figure>

### 視覺化檔名標記範例（雙樣本）
以 `DEMO01_FT1_20260115.csv`（Original）與 `DEMO01_FT1R1_20260116.csv`（Retest）為例，需明確區分 **Retest 標記（`RetestRole`）** 與 **重測回合數字（`RetestRound`）**：

| 樣本類型 | 檔名主體 | `LotId` | `TestStage` | `RetestRole`（標記） | `RetestRound`（回合） |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Original** | `DEMO01_FT1_20260115` | `DEMO01` | `FT1` | *(自動判定為 Original)* | — |
| **Retest** | `DEMO01_FT1R1_20260116` | `DEMO01` | `FT1` | `R` | `1` |

### 建立與設定流程
1. **Step 1 — Sample File**：輸入 **`Profile Name`**，於 **`Sample File`** 載入 Original 樣本檔；若有重測檔，於 **`Retest Sample`**（選填）載入 Retest 樣本檔（支援 `.csv`、`.txt` 或 `.Reg.zip` 等複合副檔名）。
2. **Step 2 — Filename**：於 **`Original Sample`** 反白選取 `LotId`、`TestStage`（及選填 `FilePart`）並點選 **`Assign Selection`**；再於 **`Retest Sample`** 反白選取 `LotId`、`TestStage`、`RetestRole`（如 `R`）與 `RetestRound`（如 `1`）後點選 **`Assign Selection`**。若 Retest 階段代碼與 Original 不同（如 `R1` 對應 `FT1`），於 **`TestStage Mapping`** 確認對應關係，最後點選 **`Generate Candidate Rules`** 與 **`Apply Rule`**。每組視覺化雙樣本設定**僅支援單一 Retest 命名慣例**；進階規則可於 **`Manual Settings`** 調整。
3. **Step 3 — Structure**：於右側 **`Sample Preview`** 確認標頭列（`HDR`）與資料起始列（`DATA`）。
4. **Step 4 — Columns**：對應結構欄位（如 **`BIN`**、**`SITE`**）與欲忽略之非量測欄位。
5. **Step 5 — Bin & Missing**：設定 Good BIN、Non-Retest Fail BIN 與缺值規則。
6. **驗證與儲存**：點選 **`Validate`** 確認規則一致性與有限樣本檢查通過後，點選 **`Save`** 儲存 Profile。

---

## 07 — 外部標頭映射（External Header Import）

當 Datalog 原始標頭為機台暫存器代號（如 `Reg300`）而需對照為易讀的工程名稱（如 `Dark Current`）時，可在 **FT Datalog Import Wizard Step 1** 啟用可選的 **`External Header Mapping`**。

![FT 匯入精靈 Step 2 轉換後測項名稱與預覽](images/08-ft-import-step2.png)

### 支援格式、載入方式與映射範例
外部標頭對照表必須為**兩列格式**（第 1 列為 `New Header`、第 2 列為 `Original Header`）。於 Step 1 選擇模式後，可點選 **`Load CSV...`** 載入 CSV，或於 Excel 複製兩列後點選 **`Paste Header`** 貼上 TSV：

| 列別 / 模式 | 欄位 1 | 欄位 2 | 欄位 3 | 欄位 4 |
| :--- | :--- | :--- | :--- | :--- |
| **第 1 列：`New Header`** | `Dark Current` | `Sensitivity` | `Offset` | *(空白)* |
| **第 2 列：`Original Header`** | `Reg300` | `Reg301` | `Reg302` | `Reg303` |
| **`Replace` 模式結果** | `Dark Current` | `Sensitivity` | `Offset` | `Reg303` |
| **`Combine` 模式結果** | `Reg300_Dark Current` | `Reg301_Sensitivity` | `Reg302_Offset` | `Reg303` |

- **`Disabled`**（預設）：不套用外部標頭映射，維持原始欄位名稱。
- **保留原名情境**：`New Header` 為空白（如上表 `Reg303`）或未出現在映射表中的量測欄位，皆會自動保留原始名稱。

### Step 2 選取、搜尋、預覽與驗證規則
- **即時名稱與搜尋**：Step 2 的 **`Available Test Items`** 與 **`Selected Test Items`** 會直接顯示轉換後最終名稱，且搜尋框支援同時以**原始名稱（Original）**、**外部名稱（External）**或**最終名稱（Final）**過濾。
- **映射預覽（`External Header Preview`）**：展開底部面板可逐筆檢視 `Original Header`、`External Header`、`Final Header` 與 `Mapping Status`。
- **保留欄位自動忽略**：若外部標頭包含結構性或系統保留欄位（如 `NO.`、`BIN`、`SITE`），YAT 會自動忽略該列映射並保留結構欄位正確性。
- **衝突驗證範圍**：系統僅針對**已選取輸出（Selected）**的測項檢查 `Final Header` 是否重複（未選取項目的重複不會阻擋匯入）；且 **`Combine` 模式係驗證完整最終名稱**（`Original_External`），而非僅檢查外部名稱本身。

### 使用限制提醒
- 每次 FT 匯入作業**僅支援載入單一外部標頭映射表**。
- **不支援原生 `.xlsx` Excel 檔案直接匯入**（請先另存為 CSV，或於 Excel 複製兩列後使用 `Paste Header`）。
- 外部標頭映射設定僅供該次匯入使用，**不會儲存於 `Import Profile`** 中。
