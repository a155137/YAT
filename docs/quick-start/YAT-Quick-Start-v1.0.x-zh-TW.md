<div align="center"><img src="images/yat-logo.png" alt="YAT Logo" width="56" /></div>

# YAT 快速入門指南（Quick Start Guide）

**版本 v1.0.x｜基於 YAT v1.0.0 功能實作｜適用於半導體產品工程師（Product Engineer）**

---

## 01 — 開始使用（Getting Started）

**YAT** 是專為半導體產品與測試資料分析設計的 Windows 離線桌面工具，協助工程師快速完成 **FT Datalog 批次匯入與驗證**、**工作表檢視與 Excel 匯出**、**統計圖表繪製** 與 **PowerPoint 報告彙整**。

### 系統需求與啟動方式
- **支援作業系統**：Windows 10 / Windows 11（64 位元 `win-x64`）。
- **免安裝執行環境**：YAT 採用 **自包含部署（Self-contained Deployment）**，已內建所需 .NET Runtime，無需額外安裝 .NET SDK 或 Runtime。
- **安裝與啟動**：
  1. 前往官方發行頁面下載 `YAT-v1.0.0-win-x64.zip`（或最新 `v1.0.x` 發行套件）：[https://github.com/a155137/YAT/releases](https://github.com/a155137/YAT/releases)
  2. 將壓縮檔完整解壓縮至具備寫入權限的本機資料夾（切勿直接於壓縮預覽視窗內執行）。
  3. 雙擊 `YAT.exe` 即可啟動應用程式。

### 自動更新與手動更新流程
- **自動檢查**：YAT 每日於啟動時自動檢查一次更新；若有新版本，將跳出更新通知視窗，需由使用者明確確認後才會下載並安裝。
- **手動檢查**：隨時於主選單點選 **`Help > Check for Updates...`** 開啟更新視窗：
  1. 檢視 `Current version`、`Available version` 與 `Release Notes`。
  2. 點選 **`Download`** 下載更新套件（完整包或差異更新包）。
  3. 驗證完成後點選 **`Install Update`**，YAT 將自動套用更新並重新啟動。

---

## 02 — 工作表操作、刪除與 Excel 匯出（Worksheet & Excel Export）

YAT 主視窗左側為 **`Project Explorer`**（管理專案與工作表）及 **`Graphs`**（圖表管理），右側為高效能虛擬化工作表檢視區。

![主視窗與工作表畫面](images/01-main-worksheet.png)

### 從 Excel 複製並貼上資料
1. 在 Excel 中選取包含**第一列欄位標題**的儲存格範圍並複製（`Ctrl+C`）。
2. 切換至 YAT 空白工作表（或點選目標欄標題），按下 **`Ctrl+V`**：
   - **未選取任何欄位時**：`Ctrl+V` 會自動附加新欄位至工作表。
   - **已點選特定欄標題時**：`Ctrl+V` 會將資料貼入該欄起算之欄位範圍。

### 基本工作表操作與資料篩選（Filter Data）
- **切換與新增工作表**：於左側 `Project Explorer` 點選工作表即可切換；於專案節點按右鍵可選擇 **`New Worksheet`**。
- **分頁瀏覽與欄位操作**：透過右上角 **`Previous`** / **`Next`** 切換顯示分頁；工作表網格為**唯讀檢視**（Read-only），可於欄標題按右鍵執行 **`Copy Selected Columns`**（`Ctrl+C`）或 **`Delete Selected Columns`**（`Delete`）。
- **資料篩選**：在 `Graph` 或 `Statistics` 設定視窗點選 `Filter` 右側 **`Edit...`**，最多可設定 **20 個條件**（一律以 **AND** 交集組合）；支援多值選取（`is any of` / `is not any of`、`between`、比較運算子及 **`(Missing)`** 核取方塊）。

### 刪除工作表（Delete Worksheet）與儲存空間說明
- 於 `Project Explorer` 對目標工作表按右鍵選擇 **`Delete Worksheet...`**，將跳出確認對話框（預設聚焦 `Cancel`，按 `Esc` 取消），顯示列數／欄數及**將一併關閉的關聯圖表視窗數量**。
- **不可復原與邏輯刪除**：確認刪除後無法復原（`This action cannot be undone`），且關聯圖表會一併關閉。工作表為邏輯刪除，所釋放空間可由 DuckDB 重複利用，但 `.yat` 檔案體積**未必會立即縮小**；邏輯刪除亦**不等同於安全抹除**。
- **儲存與空間回收**：透過 **`File > Save`**（`Ctrl+S`）或 **`File > Save As...`**（`Ctrl+Shift+S`）儲存專案；使用 `Save As...` 另存新檔可能回收未使用的儲存空間（不保證必定縮減）。*（註：Compact Project 與 Save 時自動壓縮功能尚未實作。）*

<div class="fig-row">
  <figure class="shot" style="width:46%">
    <img src="images/35-delete-worksheet-confirm.png" alt="刪除工作表確認視窗" />
    <figcaption>Delete Worksheet 確認視窗（顯示關聯圖表數）</figcaption>
  </figure>
  <figure class="shot" style="width:51%">
    <img src="images/36-excel-export-scope.png" alt="工作表匯出至 Excel 設定視窗" />
    <figcaption>Export to Excel 範圍選擇與摘要預覽</figcaption>
  </figure>
</div>

### 匯出工作表至 Excel（Export to Excel）
- **開啟方式**：點選主選單 **`File > Export to Excel...`**（可選 `Current Worksheet` 或 `All Worksheets`），或於 `Project Explorer` 工作表右鍵選擇 **`Export to Excel...`**。
- **匯出特性與上限**：匯出該工作表**全部資料列與欄位**（不受圖表篩選影響），保留粗體表頭、數值精度（Excel 約 15 位有效數字限制）、前導零字串、`NULL` 與 Unicode。單張 Excel 上限為 **16,384 欄**、**1,048,575 筆資料列**（超過自動拆表並重複表頭）；但不保證 Microsoft Excel 能開啟任意龐大尺寸的 `.xlsx` 檔案。
- **取消、保護與自動開啟**：支援背景串流與中途取消，失敗或取消時保留既有目的檔；成功發布後將**自動以 Windows 預設程式開啟 `.xlsx` 一次**（若自動開啟失敗，已匯出的檔案仍有效保存）。

---

## 03 — 建立統計圖表與自適應側邊欄（Graphs & Adaptive Sidebar）

透過主選單 **`Graph`** 可針對目前作用中的工作表繪製五種統計圖表：

| 選單項目 | 圖表類型 | 常見工程用途 |
| :--- | :--- | :--- |
| **`Scatter Plot...`** | 散佈圖 | 觀察兩項電性參數相關性（如 `Vth_V` vs `Idsat_mA`），可選顯示迴歸線。 |
| **`Histogram...`** | 直方圖 | 檢視單一測項分佈形狀、組距與常態擬合曲線。 |
| **`Probability Plot...`** | 常態機率圖 | 檢查量測數據是否符合常態分佈與極端離群點。 |
| **`Empirical CDF...`** | 經驗累積分布圖 | 比較不同 Lot 或 Site 的累積百分位數分佈差異。 |
| **`Box Plot...`** | 盒鬚圖 | 快速比較多組別（如 `SITE`）或多項測項的中位數、四分位距與離群值。 |

- **分群（`Group`）與分面（`Panel`）**：指派 `Group` 可依類別著色並顯示圖例；指派 `Panel` 可切分為最多 9 個並排子圖並統一座標軸（`Box Plot` 不支援 `Panel` 分面）。`Histogram`、`Probability Plot`、`Empirical CDF` 與 `Box Plot` 提供可搜尋之 **`Available Variables`** 側邊欄與 **`Select All` / `Clear Selection`**（上限 50 項變數）；`Scatter Plot` 採用精簡雙軸配置。
- **Probability Plot 刻度與字型自訂**：`Probability Plot` 預設 Auto Scale 範圍為 `0.0001%–99.9999%`，以 11 個主要候選刻度（`0.0001, 0.01, 1, 5, 20, 50, 80, 95, 99, 99.99, 99.9999`）為基礎，依實際繪圖高度與 Y 軸刻度字型大小動態抽稀以避免重疊，並自動去除多餘尾隨零。於圖表視窗中可透過 **`Edit Appearance...`** 獨立調整 9 項文字字型大小（`6–48`，支援 `Set as Default` / `Reset to Default` / `Restore Factory Defaults`），亦可直接**雙擊標題、軸刻度或文字元素**開啟整合編輯器微調（不重查資料，並完整同步至 PNG 與批次 PowerPoint 匯出）。

<div class="fig-row">
  <figure class="shot" style="width:48.5%">
    <img src="images/39-graph-setup-v100.png" alt="圖表設定視窗（含可搜尋 Available Variables 與 Select All）" />
    <figcaption>圖表設定視窗（可搜尋 Available Variables 與 Select All）</figcaption>
  </figure>
  <figure class="shot" style="width:48.5%">
    <img src="images/40-graph-custom-fonts.png" alt="Probability Plot 11 主刻度與自訂字型效果" />
    <figcaption>Probability Plot 11 個主要刻度與自訂字型效果</figcaption>
  </figure>
</div>

### 自適應可展開圖表側邊欄（Adaptive Graph Sidebar）
當圖例或統計面板包含大量分組時，圖表右側邊欄會自動調整版面：
- **收合與展開**：項目超出空間時會自動顯示 **`… N more`**；左鍵點擊即可展開完整清單或收合。
- **獨立捲動**：將滑鼠移至側邊欄並滾動滾輪可上下捲動項目，不會誤觸繪圖區縮放。

<div class="fig-row">
  <figure class="shot" style="width:48.5%">
    <img src="images/27-graph-sidebar-collapsed.png" alt="側邊欄自動收合顯示 … N more" />
    <figcaption>分組過多時自動收合顯示 <code>… N more</code></figcaption>
  </figure>
  <figure class="shot" style="width:48.5%">
    <img src="images/28-graph-sidebar-expanded.png" alt="側邊欄展開並整合顯示圖例與統計" />
    <figcaption>展開並自適應配置全部群組與統計資訊</figcaption>
  </figure>
</div>

---

## 04 — 圖表管理與匯出（Graph Manager and Export）

主視窗左側下方的 **`Graphs`** 面板即時列出所有已開啟的圖表視窗：
- **切換、最小化、排序與關閉**：Windows 工作列整合為單一 YAT 項目；於 `Graphs` 面板可點選項目帶至前景、使用 **`Minimize All` / `Restore All`** 批次最小化或還原圖表、上下拖曳排序（決定簡報投影片順序）、雙擊或右鍵 **`Rename`** 重新命名，或點選 **`Close All`** 關閉全部圖表。
- **單張匯出**：於圖表視窗內點選 **`Copy Image`**（`Ctrl+C`）、**`Export PNG...`** 或 **`Export PowerPoint...`**。
- **批次 PowerPoint 匯出**：點選 `Graphs` 面板右上角 **`PPTX`**，勾選圖表並選擇 **`Layout (16:9)`**（如 `4 per slide (2×2)`）與 **`Graph Theme`**（`Light` / `Dark`），即可一次產出簡報。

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

---

## 05 — FT Datalog 匯入與資料驗證（FT Datalog Import & Verification）

透過 **`File > Import FT Datalog...`** 啟動三步驟 **`FT Datalog Import Wizard`**：

<div class="fig-row">
  <figure class="shot" style="width:52%">
    <img src="images/41-ft-step1-recovery.png" alt="Step 1 可摺疊原則群組與 Recovery Policy 警示" />
    <figcaption>Step 1 可摺疊原則群組與 Recovery Policy 警示</figcaption>
  </figure>
  <figure class="shot" style="width:45%">
    <img src="images/42-ft-diagnostic-report.png" alt="統一三頁籤 Diagnostic Report 檢視視窗" />
    <figcaption>統一三頁籤 Diagnostic Report（Summary / Excluded Lots / Diagnostics）</figcaption>
  </figure>
</div>

### 操作步驟與保留原則
1. **Step 1 — 選擇 Profile 與檔案**：選擇 **`Import Profile`** 後加入檔案或資料夾；無法匹配規則的檔案會獨立列於 **`Unidentified Files`** 並明確標示不會納入匯入。進階設定整理為可摺疊群組（`Filename Recognition`、`Recovery Policy`、`External Header Mapping`），啟用 Force 或 Recovery 時警示橫幅於摺疊狀態仍常駐可見。
   - **`Ignore Filename Case`（預設勾選）**：不區分大小寫進行檔名比對、Original/Retest 標記、Stage Mapping 與 Lot ID / Stage 分組；關閉時嚴格依 Profile 原始大小寫與各條規則設定比對。
   - **`Force Import Mode`（預設關閉）**：獨立「Lot ID Only」模式，忽略原始檔名結構、Stage、Role、Round 與 Part，將所有識別成功檔案一律視為 **`Original`** 並保留全部有效資料列（不做重測篩選或去重，可能包含重複測試紀錄）。**`Force Lot ID Regex` 留空時會自動嘗試安全擷取**（支援具辨識度 Marker、安全 `lot_id` Regex 子集與同批正常檔 Two-Pass 邊界反查）；若無法安全推導，可透過 **`Copy AI Prompt`** 請 AI 產生獨立 Regex 後按 **`Paste Pattern`** 貼上，成功套用後會依 Profile 自動記憶（不會自動啟用 Force Mode）。
   - **`Exclude affected lots and continue importing`（Recovery Mode，預設關閉）**：當個別 Lot 出現來源檔案解析錯誤（如超長單筆紀錄超過 4,194,304 字元或欄位數不一致）時，系統依 canonical `LotId`（與選定 `TestStage`）自動排除該受影響 Lot 之全部檔案（含 Original 與 Retest），其餘有效 Lot 繼續匯入並維持連續列索引；**`Verification Passed` 僅適用於成功匯入的存活 Lot**，晚期排除 Lot 所獨佔之已選取欄位仍會保留並補 `0.0`（請留意對後續統計的影響）。資料庫錯誤、取消與獨立驗證失敗仍維持致命回滾。
2. **Step 2 — 選擇量測測項**：使用 **`Add >`** / **`< Remove`** 或 **`All Items`** 一鍵全選所有量測項目，並可透過搜尋框快速過濾。
3. **Step 3 — 確認匯入、獨立驗證與診斷報告**：
   - **`Verify imported data` 預設為勾選**（每次匯入皆可手動取消）；啟用時會在資料交易提交（commit）前，逐列比對寫入工作表與來源 Datalog 之數值一致性（大型資料集會增加匯入時間）。
   - 若驗證失敗或使用者取消，系統將**復原整個匯入交易（不建立工作表）**；無論成功、部分成功或失敗，皆可開啟統一的 **`Diagnostic Report`**（含 `Summary`、`Excluded Lots`、`Diagnostics` 三頁籤），支援複製報告或匯出三工作表 `.xlsx`（成功後自動開啟）。
- **Multi-Lot 與 Retest 原則**：同一 Lot 與標準化 Stage 下，無 Retest 之 Original 及最新 Retest 回合保留全部有效列；有後續 Retest 之較早回合僅保留 Good BIN 與 Non-Retest Fail BIN。跨 Lot 缺欄補 `0.0`，數值解析錯誤不補 `0.0`。

---

## 06 — FT Import Profile 建立器（Auto 與 AI 輔助手動模式）

透過 **`File > FT Profile Manager...`** 可建立或編輯 `Import Profile`。於 Step 1 可依檔名複雜度選擇兩種模式：

<div class="fig-row">
  <figure class="shot" style="width:48.5%">
    <img src="images/29-pb-manual-mode-step1.png" alt="Step 1 選擇 Auto Mode 或 Advanced Manual Mode" />
    <figcaption>Step 1 選擇 Auto Mode 或 Advanced Manual Mode</figcaption>
  </figure>
  <figure class="shot" style="width:48.5%">
    <img src="images/30-pb-ai-rule-preview.png" alt="Step 2 AI 規則預覽與驗證結果" />
    <figcaption>Step 2 Paste AI Rules 後的規則與範例預覽</figcaption>
  </figure>
</div>

### 模式一：Auto Mode（標準分隔符號雙樣本）
載入 Original（及選填 Retest）樣本檔後，於 Step 2 反白選取 `LotId`、`TestStage`、`RetestRole`（如 `R`）與 `RetestRound`（如 `1`）並指派角色，再依序完成 Step 3（表頭／資料列）、Step 4（結構欄）與 Step 5（Bin & Missing），點選 **`Validate`** 與 **`Save`**。

### 模式二：Advanced Manual Mode（AI 輔助檔名規則四步驟，無需 Regex / JSON 背景）
當檔名規則複雜、含多組命名格式或需要 Stage 對照時，可直接透過 AI 助手完成規則建立：
1. **Copy AI Prompt**：切換至 **`Advanced Manual Mode`** 並進入 Step 2，點選 **`Copy AI Prompt`**（系統產生的提示詞不含任何機密檔案路徑或 Datalog 內容）。
2. **提供匿名檔名範例給 AI**：將提示詞貼入您的外部 AI 助手，並附上**已去識別化／匿名的代表性 Original 與 Retest 檔名**（含副檔名），回答 AI 的確認問題。
3. **Paste AI Rules**：複製 AI 回傳的完整規則套件，回到 YAT 點選 **`Paste AI Rules`**。
4. **Preview, Validate and Apply**：在 **`AI Rule Package Preview`** 確認解析出的規則、Stage 映射與範例檢查皆通過後，點選 **`Apply Filename Rules`**，再完成 Step 3–5 並儲存即可。

---

## 07 — 外部標頭映射（External Header Import）

當 Datalog 原始標頭為暫存器代號（如 `Reg300`）時，可在 **FT Datalog Import Wizard Step 1** 啟用 **`External Header Mapping`**（`Replace` 或 `Combine` 模式）：

![FT 匯入精靈 Step 2 轉換後測項名稱與預覽](images/08-ft-import-step2.png)

- **兩列格式**：第 1 列為 `New Header`、第 2 列為 `Original Header`；支援 **`Load CSV...`** 或於 Excel 複製兩列後點選 **`Paste Header`**（不支援直接載入 `.xlsx`）。
- **搜尋、預覽與驗證**：Step 2 支援同時以原始名稱、外部名稱與最終名稱搜尋；系統僅針對**已選取輸出（Selected）**測項檢查最終名稱是否重複或撞名系統保留欄位。外部標頭映射僅套用於當次匯入，不會寫入 `Import Profile`。
