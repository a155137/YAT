<div align="center"><img src="images/yat-logo.png" alt="YAT Logo" width="76" /></div>

# YAT 使用者操作手冊（User Manual）

**適用於 YAT v1.0.x 文件系列（基於 v1.0.0 功能實作）｜半導體產品工程師（Product Engineer）**

---

> **官方發行與更新下載**：[https://github.com/a155137/YAT/releases](https://github.com/a155137/YAT/releases)  
> **適用版本與基準**：本手冊屬於 **YAT v1.0.x** 文件系列，內容以正式版 **`v1.0.0`** 實作與驗證結果為基準。手冊聚焦實務操作與工程判讀，不涉及統計公式推導或軟體內部架構。

<!-- TOC -->

---

## Chapter 01 — 開始使用（Getting Started）

### 1.1 產品簡介與工程定位
**YAT** 是專為半導體產品與測試資料分析設計的 Windows 離線桌面應用程式，協助產品工程師（Product Engineer）快速完成終測（Final Test, FT）原始 Datalog 整合、電性參數視覺化與批次簡報匯出，無需依賴雲端服務或額外資料庫伺服器。

### 1.2 系統需求與部署方式
| 項目 | 需求規格與說明 |
| :--- | :--- |
| **支援作業系統** | Windows 10 / Windows 11（64 位元 `win-x64`） |
| **執行環境** | 自包含部署（Self-contained Deployment），已內建所需 .NET Runtime，無需額外安裝 .NET SDK 或 Runtime |
| **網路需求** | 完整離線運作；僅於檢查或下載軟體更新時需要連線至 GitHub Releases |
| **發行套件** | 官方完整壓縮檔（`YAT-v1.0.0-win-x64.zip`）與差異更新包（Delta Package） |

### 1.3 安裝與啟動步驟
1. 前往官方 Releases 頁面下載 **v1.0.0（或最新 v1.0.x）官方完整 ZIP 套件**：[https://github.com/a155137/YAT/releases](https://github.com/a155137/YAT/releases)。
2. 將壓縮檔完整解壓縮至具備寫入權限的本機資料夾（例如 `D:\Tools\YAT`），切勿直接在壓縮預覽視窗中雙擊執行。
3. 雙擊 **`YAT.exe`** 啟動應用程式。

### 1.4 主視窗版面配置
![主視窗與工作表畫面](images/01-main-worksheet.png)

- **頂部選單列**：提供 `File`、`View`、`Graph`、`Statistics`、`Window`、`Help` 六大功能選單。
- **左側欄上方 — `Project Explorer`**：以樹狀結構管理目前專案與所有工作表（Worksheet）。可透過 `View > Project Explorer` 顯示或隱藏。
- **左側欄下方 — `Graphs`**：圖表管理員（Graph Manager），即時列出所有已開啟的圖表視窗，並提供批次匯出 **`PPTX`** 與 **`Close All`** 按鈕。可透過 `View > Graphs` 顯示或隱藏。
- **右側工作區**：虛擬化高效能工作表檢視區，顯示作用中工作表的欄位標題、資料列數、欄數與分頁導覽列。

### 1.5 自動更新與手動更新流程
- **啟動自動檢查**：YAT 每次啟動時會檢查本機紀錄；針對**目前安裝的版本（per-installed-version）**，每個日曆日僅執行一次成功的背景檢查（若檢查失敗則靜默略過，不會寫入當日已檢查紀錄）。發現新版本時會顯示更新通知視窗，需由使用者確認後才會下載。
- **手動檢查**：隨時點選 **`Help > Check for Updates...`** 開啟更新視窗：
  1. 檢視 `Current version`、`Available version`、下載大小與 `Release Notes`。
  2. 點選 **`Download`** 下載並驗證更新套件（優先使用差異包，或完整包）。
  3. 驗證通過後點選 **`Install Update`**，確認關閉主程式後由 `YAT.Updater.exe` 完成更新並重新啟動。

![檢查更新視窗（以 v0.7.0 畫面為例）](images/26-update-window.png)

---

## Chapter 02 — 專案與工作表（Project and Worksheet）

### 2.1 Project Explorer 與工作表管理
- **新增工作表**：在 `Project Explorer` 中的專案節點上按右鍵，選擇 **`New Worksheet`** 即可建立新工作表（例如 `Sheet2`）。
- **切換與重新命名**：點選 `Project Explorer` 中的任一工作表項目即可切換顯示；支援雙擊或編輯工作表名稱以便區分不同測試批或分析階段。

### 2.2 從 Excel 貼上資料與貼上模式
1. 在 Excel 中選取包含**第一列欄位標題**的表格範圍並複製（`Ctrl+C`）。
2. 切換至 YAT 工作表並按下 **`Ctrl+V`**：
   - **附加新欄模式（未選取任何欄標題）**：將複製的欄位自動附加至工作表尾端（空白工作表即由此建立所有欄位）。
   - **指定欄位貼上模式（已點選某欄標題）**：從該選取欄位起算，將剪貼簿內容貼入對應欄位範圍。

### 2.3 自動資料型別偵測
貼上或匯入資料時，YAT 會自動將每個欄位識別為以下兩種型別之一：
- **`Numeric`**：純數值欄位（可供繪製 X/Y 軸、盒鬚圖、直方圖與統計計算）。
- **`String`**：文字類別欄位（可供 `Group` 分組、`Panel` 分面與文字篩選）。

### 2.4 欄位選取、複製、刪除與瀏覽導覽
- **唯讀保護**：為確保原始量測數據不被誤改，工作表網格本身為**唯讀檢視（Read-only）**，不支援在儲存格內直接輸入修改數值。
- **多欄選取**：點選欄標題可選取單欄；按住滑鼠左鍵橫向拖曳欄標題可連續選取多欄，亦支援拖曳欄寬調整格線。
- **複製與刪除欄位**：選取欄標題後按右鍵，可選擇 **`Copy Selected Columns`**（`Ctrl+C`）複製整欄資料至剪貼簿，或選擇 **`Delete Selected Columns`**（`Delete`）移除不需要的欄位。
- **大型資料分頁瀏覽**：右上角顯示目前分頁列範圍（例如 `Rows 1–80 of 80`），大型資料集可使用 **`Previous`** 與 **`Next`** 切換顯示分頁，並支援垂直與水平捲軸流暢瀏覽。

### 2.5 儲存與開啟 `.yat` 專案
- **`File > New Project`**（`Ctrl+N`）：建立全新空白專案（若有未儲存變更將提示確認）。
- **`File > Save`**（`Ctrl+S`） / **`File > Save As...`**（`Ctrl+Shift+S`）：將目前專案儲存為 `.yat` 檔案。
- **`File > Open Project...`**（`Ctrl+O`）：開啟既有的 `.yat` 專案檔。
- **儲存空間與 `Save As...` 回收說明**：
  - 既有 `Save` 與 `Save As...` 行為維持不變。
  - 當您刪除工作表或欄位後，已釋放的空間可由 DuckDB 於後續寫入時重複利用，但專案檔案（`.yat`）在磁碟上的體積**未必會立即縮小**。
  - 透過 **`File > Save As...`** 另存新檔時，可能會回收未使用的儲存空間（**但不保證檔案體積必定縮減**）。
  - *（註：**Compact Project（專案壓縮）**與 **Automatic Compact on Save（儲存時自動壓縮）** 尚未實作。）*

### 2.6 刪除工作表與關聯圖表生命週期
- **操作方式**：於 `Project Explorer` 對目標工作表按右鍵，選擇 **`Delete Worksheet...`**。
- **強制確認對話框**：系統會顯示該工作表的列數、欄數及**將一併關閉的關聯圖表視窗數量**；對話框預設聚焦於 **`Cancel`**（按 `Esc` 亦可取消）。
- **不可復原與圖表連動**：確認刪除（`Delete`）後**無法復原（`This action cannot be undone`）**，所有關聯的已開啟圖表視窗將立即關閉，且不會觸發誤刪殘留狀態。
- **邏輯刪除 vs 安全抹除（Secure Erasure）**：工作表刪除屬於資料庫層級的邏輯刪除，**不等同於磁碟層級的安全抹除**；若資料涉及機密銷毀需求，請勿僅依賴工作表刪除或一般檔案覆寫。

![刪除工作表確認視窗](images/35-delete-worksheet-confirm.png)

### 2.7 持久化資料 vs 工作階段限定狀態（Session-Only State）
> **重要**：`.yat` 專案檔僅儲存工作表結構與原始資料，**不會儲存已開啟的圖表設定、圖表視窗、統計結果或外部標頭映射**。

| 項目 | 是否隨 `.yat` 專案儲存 | 說明 |
| :--- | :--- | :--- |
| **工作表與原始量測資料** | 是（持久化） | 下次開啟 `.yat` 專案時完整還原所有工作表與欄位。 |
| **已開啟的圖表視窗與設定** | 否（Session-only） | 關閉專案或程式後即結束，需重新從 `Graph` 選單建立或事先匯出 PNG / PPTX。 |
| **統計分析結果視窗** | 否（Session-only） | 建議於關閉前點選 **`Export Excel`** 保存報表。 |
| **FT 外部標頭映射設定** | 否（僅單次匯入有效） | 不會寫入 `Import Profile` 或 `.yat` 專案。 |

---

## Chapter 03 — 資料篩選（Data Filtering）

### 3.1 開啟方式與不修改原始資料原則
在任何 **`Graph`** 或 **`Statistics`** 設定視窗中，點選 **`Filter`** 列右側的 **`Edit...`** 按鈕即可開啟 **`Filter Data`** 視窗。篩選條件僅作用於該次產生的圖表或統計分析，**永遠不會刪除或修改工作表中的原始資料**。

![Filter Data 設定視窗](images/09-filter-data.png)

### 3.2 條件數量與跨條件邏輯
- **最大條件數**：單一篩選最多可加入 **20 個條件**（`+ Add condition`）。
- **多欄位支援**：每個條件可各自指定不同的工作表欄位（亦可對同一欄位設定多個條件）。
- **AND 交集邏輯**：所有條件一律以 **AND** 結合（資料列必須同時滿足所有條件才會保留）；系統**不支援跨條件 OR** 邏輯。
- **快速清除**：點選 **`Clear`** 可移除所有條件並恢復為 `All rows`。

### 3.3 支援的運算子與大小寫比對規則
| 欄位型別 | 支援運算子 | 說明與注意事項 |
| :--- | :--- | :--- |
| **`Numeric`** | `is any of`、`is not any of`、`=`、`!=`、`<`、`<=`、`>`、`>=`、`between` | `between` 為**閉區間**（包含上下界數值）；比較運算子需輸入有效有限數值。 |
| **`String`** | `is any of`、`is not any of`、`is`、`is not` | **`is` / `is not` 採嚴格區分大小寫的精確比對**，不會自動修剪前後空白（Blank 視為 Missing）。 |

### 3.4 多值選取視窗與 1,000 個唯一值上限
當運算子選為 **`is any of`** 或 **`is not any of`** 時，可點選右側選值按鈕開啟 **`FilterValueChooser`**（如 `Values of Lot`）：
- 提供核取方塊清單、**`Select All`** 與 **`Clear`** 按鈕，以及 **`(Missing)`** 核取方塊。
- **唯一值上限（1,000 筆）**：若該欄位的相異值超過 **1,000 個**，系統將顯示訊息：`This column has more than 1,000 unique values: too many to choose from. Use a comparison instead.`，並停用該選值視窗的確認按鈕，此時請改用數值比較（如 `between`、`>=`）或文字精確比對（`is` / `is not`）。

![Filter Value Chooser 多值選取視窗](images/10-filter-values.png)

### 3.5 缺值（Missing）處理原則
- **`is any of` / `is not any of`**：由 **`(Missing)`** 核取方塊明確決定是否保留（或排除）該欄為空的資料列。
- **數值比較、`between` 與文字 `is` / `is not`**：缺值列**永遠不會被匹配**（即使使用 `!=` 或 `is not` 亦不會保留缺值列）。

---

## Chapter 04 — 統計圖表（Statistical Graphs）

透過主選單 **`Graph`** 可建立 5 種統計圖表。以下依序說明各圖表的工程用途、設定參數、預設值、缺值行為與實務判讀重點。

### 4.1 Scatter Plot（散佈圖）
- **工程用途與適用場景**：觀察兩項連續電性參數之間的相關性、線性趨勢與異常群聚（例如 `Vth_V` vs `Idsat_mA`）。
- **選單入口**：`Graph > Scatter Plot...`
- **角色設定**：**`X-axis`**（必填，Numeric）、**`Y-axis`**（必填，Numeric）、**`Group`**（選填，Numeric/String）、**`Panel`**（選填，Numeric/String）。
- **專屬選項與預設值**：`Show fitted line`（預設關閉）；標題、軸範圍、圖例預設為 `Auto`。
- **缺值行為**：任一軸為缺值的資料列不會繪製點位。
- **判讀重點**：觀察點雲斜率、線性度與離群點；搭配 `Group = SITE` 可立即識別特定測試座偏移。

![圖表設定視窗（Graph Setup）](images/02-graph-setup.png)

![依 SITE 分組、依 Lot 分面之散佈圖](images/03-graph-scatter.png)

### 4.2 Histogram（直方圖）
- **工程用途與適用場景**：檢視單一或多項量測參數的數值分佈形狀、偏態、雙峰現象與規格餘裕（Margin）。
- **選單入口**：`Graph > Histogram...`
- **角色設定**：**`Graph variables`**（必填，Numeric，可多選最多 50 欄）、**`Categorical variable for grouping`**（選填）、**`Panel`**（選填）。
- **專屬選項與預設值**：
  - `Y-axis` 尺度：`Frequency`（預設）、`Percent` 或 `Density`。
  - `Bins`：`Automatic`（預設）、自訂 `Bin count` 或 `Bin width` + `Bin start`。
  - `Show normal fit`（疊加常態擬合曲線）、`Statistics` 面板（預設可顯示 `Mean`、`StDev`、`N` 等）、`Specification`（`LSL`、`Target`、`USL` 垂直虛線）。
- **缺值行為**：自動排除缺值後統計各區間次數，不影響有效分佈。
- **判讀重點**：確認分佈中心是否對準 `Target`、尾端是否逼近 `LSL` / `USL`，以及是否存在多峰異常。

![Histogram 含常態擬合曲線與規格線](images/11-graph-histogram.png)

### 4.3 Normal Probability Plot（常態機率圖）
- **工程用途與適用場景**：檢查量測數據是否符合常態分佈假設，並凸顯尾端極端值或截斷效應（例如 Test Trim 造成的平坦尾端）。
- **選單入口**：`Graph > Probability Plot...`
- **角色設定**：**`Graph variables`**（必填，Numeric，可多選）、**`Categorical variable for grouping`**（選填）、**`Panel`**（選填）。
- **專屬選項與預設值**：`Statistics` 面板、`Specification`（LSL / Target / USL）、`Display`（`Together` / `Separate graphs`）。Y 軸固定為機率百分比刻度。
- **缺值行為**：排除缺值後依有效樣本繪製機率位置。
- **判讀重點**：點位越貼近參考直線代表越接近常態分佈；若尾端明顯彎曲或出現階梯狀斷層，通常暗示混合批次、測試截斷或離群異常。

![Normal Probability Plot](images/12-graph-probplot.png)

### 4.4 Empirical CDF（經驗累積分布圖）
- **工程用途與適用場景**：精確比較多批號（Lot）或多測試座（SITE）在各累積百分比（例如 5%、50%、95%）下的數值偏移。
- **選單入口**：`Graph > Empirical CDF...`
- **角色設定**：**`Graph variables`**（必填，Numeric，可多選）、**`Categorical variable for grouping`**（選填）、**`Panel`**（選填）。
- **專屬選項與預設值**：`Statistics` 面板、`Specification`、`Display`（`Together` / `Separate graphs`）。Y 軸固定為 `0%–100%` 累積百分比。
- **缺值行為**：排除缺值後依有效觀測值繪製階梯狀累積曲線。
- **判讀重點**：曲線整體右移代表數值偏高；曲線斜率越陡峭代表變異越小、製程越集中。

![Empirical CDF 跨批累積分布比較](images/13-graph-ecdf.png)

### 4.5 Box Plot（盒鬚圖）
- **工程用途與適用場景**：同時比較多組別（如 `SITE 1–4`）或多項電性參數的中位數、四分位距（IQR）與離群點。
- **選單入口**：`Graph > Box Plot...`
- **角色設定**：**`Graph variables`**（必填，Numeric，可多選最多 50 欄）、**`Categorical variable for grouping`**（選填）。**注意：`Box Plot` 不支援 `Panel` 分面角色**。
- **專屬選項與預設值**：點選 **`Box Plot Options...`** 可調整 `Box width %`、是否顯示均值符號（`×`）與離群點等；X 軸為類別標籤，僅 Y 軸支援自訂數值範圍。
- **缺值行為**：排除缺值後計算各組四分位數與鬚線範圍。

![依 SITE 分組之盒鬚圖](images/04-graph-boxplot.png)

---

## Chapter 05 — 統計分析（Statistical Analysis）

YAT 在 **`Statistics > Basic Statistics`** 選單下提供兩項結構化數值報表分析功能，結果會顯示於獨立的 `AnalysisResultWindow`，並支援一鍵匯出為 Excel（`.xlsx`）檔案。

### 5.1 Descriptive Statistics（敘述統計）
- **選單入口**：`Statistics > Basic Statistics > Descriptive Statistics...`
- **操作步驟**：
  1. 於 **`Variables`** 勾選一或多個 `Numeric` 欄位。
  2. （選填）於 **`Group by`** 選擇分組欄位（例如 `SITE` 或 `Lot`）。
  3. （選填）點選 `Filter` → **`Edit...`** 設定篩選條件。
  4. 點選 **`OK`** 產生結果視窗。
- **輸出欄位說明**：`Variable`、`Group`（若有分組）、`N`（有效筆數）、`Missing`（缺值筆數）、`Mean`（平均值）、`StDev`（標準差）、`Min`（最小值）、`Q1`（第一四分位數）、`Median`（中位數）、`Q3`（第三四分位數）、`Max`（最大值）。

![Descriptive Statistics 設定視窗](images/14-desc-stats-setup.png)

![Descriptive Statistics 結果與 Excel 匯出](images/15-desc-stats-result.png)

### 5.2 Capability Analysis（製程能力分析）
- **選單入口**：`Statistics > Basic Statistics > Capability Analysis...`
- **操作步驟**：
  1. 勾選一或多個 `Numeric` 欄位。
  2. 為每個已勾選的變數輸入 **`LSL`**（規格下限）與/或 **`USL`**（規格上限）。**每個變數至少需填寫 `LSL` 或 `USL` 其一**；若兩者皆填寫，必須滿足 `LSL < USL`。
  3. （選填）設定 **`Group by`** 與 **`Filter`**，並於 **`Display Statistics`** 勾選欲顯示的指標欄位。
  4. 點選 **`OK`** 產生結果表格。
- **輸出欄位與單邊規格（One-Sided Limits）行為**：
  - **雙邊規格（同時設定 `LSL` 與 `USL`）**：可輸出 `Cp`、`Cpl`、`Cpu` 與 `Cpk`。
  - **僅設定下限（僅 `LSL`）**：僅有 **`Cpl`** 與 **`Cpk`**（此時 `Cpk` 等於 `Cpl`）；`Cp` 與 `Cpu` 沒有定義，結果顯示為空白。
  - **僅設定上限（僅 `USL`）**：僅有 **`Cpu`** 與 **`Cpk`**（此時 `Cpk` 等於 `Cpu`）；`Cp` 與 `Cpl` 沒有定義，結果顯示為空白。
- **工程判讀提示**：`Cp` 反映製程潛在能力（未考量中心偏移），`Cpk` 同時反映中心位置與變異程度；製程能力是否足夠應依所屬產品線或客戶規範之門檻標準評估。

![Capability Analysis 設定視窗](images/16-cap-setup.png)

![Capability Analysis 結果視窗](images/17-cap-result.png)

### 5.3 匯出分析結果至 Excel（`.xlsx`）
在 `Descriptive Statistics` 或 `Capability Analysis` 結果視窗右上角，點選 **`Export Excel`** 按鈕並指定儲存路徑，即可將完整報表與規格中繼資料匯出為標準 `.xlsx` 檔案。

### 5.4 工作表資料串流匯出至 Excel（`.xlsx`）
除統計報表外，YAT 支援將整張或全部工作表的原始資料串流匯出為標準 `.xlsx` 活頁簿：

<div class="fig-row">
  <figure class="shot" style="width:48.5%">
    <img src="images/36-excel-export-scope.png" alt="Export to Excel 範圍選擇" />
    <figcaption>Export to Excel 範圍選擇與工作表摘要</figcaption>
  </figure>
  <figure class="shot" style="width:48.5%">
    <img src="images/37-excel-export-progress.png" alt="Export to Excel 背景匯出進度" />
    <figcaption>背景串流匯出進度條與中途取消支援</figcaption>
  </figure>
</div>

- **開啟方式與範圍**：
  - **`File > Export to Excel...`**：可選擇 **`Current Worksheet`**（目前工作表）或 **`All Worksheets`**（全部工作表，依專案順序輸出；含空工作表與僅含欄位中繼資料之工作表，零工作表時不允許匯出）。
  - **`Project Explorer` 工作表右鍵 > `Export to Excel...`**：直接鎖定該右鍵點選的工作表作為目標，**不會改變目前作用中工作表的選取狀態**。
  - 視窗會預覽工作表數量、總資料列數、最大欄數與預估產生的 Excel 工作表數量。
- **資料保真與格式原則**：
  - **匯出全部資料**：固定匯出目標工作表的**所有欄位與全部資料列**，**不受任何圖表或分析篩選器影響**；強制包含粗體欄位標題列，並保留工作表、欄位與資料列順序。
  - **型別與字面保留**：數值欄輸出為 Excel 原生數值（`Numeric`），保留 `0` 與有效精確度（請留意 Excel 數值遵循 IEEE 754 倍精確度浮點數，僅支援約 **15 位有效數字**，超過位數之尾數於 Excel 開啟時可能會被捨入）；文字欄以字面內嵌字串輸出，完整保留**前導零**（如 `"00123"`）、前後空白、Unicode 與 `=SUM(A1)` 等擬公式字面文字（不產生公式亦不加單引號前綴）；缺值保留為 `NULL` 空白格。
  - **不變更專案狀態**：匯出工作表屬於唯讀讀取作業，**不會**觸發專案未儲存變更（`ProjectModified`）狀態。
- **背景執行、保護機制與自動開啟**：
  - **串流與取消**：於背景執行並採用暫存檔原子發布；匯出期間可點選 `Cancel` 中止（關閉視窗亦會等待背景工作安全清理完成），失敗或取消時會清除暫存檔並**完整保留既有目的檔案**。
  - **路徑防護**：禁止覆寫目前開啟的 `.yat` 專案檔、已儲存或暫存的工作資料庫檔及相關 sidecar 檔案。
  - **成功後自動開啟**：僅於 `.xlsx` **成功發布後**，系統才會依 Windows 預設檔案關聯自動開啟該 `.xlsx` 檔案一次；匯出失敗或取消絕不會開啟外部程式，且若自動開啟失敗（例如環境未安裝 Excel），已匯出成功的 `.xlsx` 仍維持有效。
- **Excel 規格限制與不支援值**（匯出超過或遇到下列限制將拒絕並保留既有目的檔）：
  - **欄數上限**：單張工作表最多 **`16,384` 欄**（超過則拒絕匯出）。
  - **列數上限與自動拆表**：Excel 單張工作表上限為 **`1,048,576` 列**（含 1 列粗體表頭，即 **`1,048,575` 筆資料列**）；超過時 YAT 會自動依序拆分為多張工作表並於每張表頭重複第一列標題。
  - **工作表名稱與字元上限**：Excel 工作表名稱最長 **31 字元**（自動清理 `\ / ? * [ ] :` 等非法字元並進行不分大小寫去重）；單一儲存格文字上限 **`32,767` 字元**。
  - **不支援的數值與文字**：拒絕非有限數值（`NaN`、`Infinity`）、次正規浮點數（Subnormal doubles）、絕對值超過 `9.99999999999999E+307` 之極大數值、不合法 XML 控制字元及未成對 UTF-16 代理字元（Surrogates）。
  - **大型檔案開啟提醒**：Excel 規格本身與電腦可用記憶體可能影響 Microsoft Excel 開啟極大型檔案的能力；YAT 保證產出符合 OOXML 規範之 `.xlsx`，但**不保證 Microsoft Excel 一定能開啟任意龐大尺寸的 `.xlsx` 檔案**。

---

## Chapter 06 — 進階圖表設定（Advanced Graph Configuration）

### 6.1 多量測變數（Multiple Measurement Variables）與顯示模式
`Histogram`、`Box Plot`、`Probability Plot` 與 `Empirical CDF` 均支援在 **`Graph variables`** 一次選取多個數值欄位（最多 **50 欄**），並提供 **`Select All`** 與 **`Clear Selection`** 快速按鈕：
- **`Together`**：將多項變數繪製於同一張圖表中（透過不同顏色或並排盒鬚比較）。
- **`Separate graphs`**：為每個選取的變數各別產生獨立圖表視窗，適合大量參數快速巡檢。

### 6.2 Group 分組與 SITE 排序
當指定 **`Group`**（或 `Categorical variable for grouping`）為 `SITE` 時，YAT 會依數值/類別順序排列各 Site 並指派調色盤顏色，同時於圖表顯示圖例，方便追蹤特定測試座的系統性偏移。

### 6.3 多面板 / 分面圖表（Multi-Panel / Facet Graphs）
- **適用圖表**：`Scatter Plot`、`Histogram`、`Probability Plot`、`Empirical CDF`（`Box Plot` 不提供 `Panel`）。
- **行為特性**：指定 **`Panel`** 欄位（例如 `Lot`）後，YAT 會將每個類別拆分為獨立子面板，並**自動統一所有子面板的座標軸範圍與系列顏色**，確保跨批比較基準完全一致；若開啟 `Statistics` 面板，亦會依各子面板獨立計算顯示統計摘要。

---

## Chapter 07 — 圖表自訂與互動（Graph Customization）

### 7.1 右鍵選單與微調視窗
在任一圖表視窗內按滑鼠右鍵，可開啟以下自訂功能：
- **`Edit Labels...`**：修改圖表主標題、X 軸標籤、Y 軸標籤及對應字型大小（亦可在圖表上**雙擊該標題文字**直接開啟整合編輯器）。
- **`Edit Axes...`**：自訂 X 軸與 Y 軸的 `Min` / `Max` 顯示範圍、刻度格式與對應刻度字型大小（`Box Plot` 的 X 軸為類別標籤，僅可編輯 Y 軸範圍；亦可直接**雙擊座標軸刻度區**開啟整合編輯器）。`Probability Plot` 預設 Auto Scale 範圍為 `0.0001%–99.9999%`，以 11 個主要候選刻度（`0.0001, 0.01, 1, 5, 20, 50, 80, 95, 99, 99.99, 99.9999`）為基礎，**依實際繪圖高度與 Y 軸刻度字型大小動態抽稀以避免標籤重疊**，自動移除多餘尾隨零並保留顯式自訂格式。
- **`Edit Legend...`**：切換圖例顯示模式（`Auto` / `Show` / `Hide`）與顯示位置（例如 `Right`）。
- **`Edit Statistics...`**（適用支援統計面板之圖表）：切換統計摘要面板之顯示指標。
- **`Edit Box Plot...`**（僅限 `Box Plot`）：調整盒寬百分比與均值/離群點顯示。
- **`Edit Appearance...`**：切換系列調色盤（Palette）、格線、背景樣式與 **9 項獨立字型大小**（`Graph Title`、`X/Y Axis Titles`、`X/Y Tick Labels`、`Legend`、`Statistics`、`Panel Title`、`Reference Line Labels`，範圍 `6–48`、步長 `0.5`）。支援 **`Set as Default`**（持久化至 `%APPDATA%\YAT\graph-appearance-defaults.json`，套用於後續新建圖表）、**`Reset to Default`** 與 **`Restore Factory Defaults`**；亦可雙擊圖表其他文字元素開啟精簡字型大小編輯器。調整外觀與字型**不會觸發資料重查或統計重算**，且完整同步至畫面、剪貼簿、PNG 與批次 PowerPoint 匯出。

<div class="fig-row">
  <figure class="shot" style="width:48.5%">
    <img src="images/39-graph-setup-v100.png" alt="Graph Setup 可搜尋變數與 Select All 配置" />
    <figcaption>Graph Setup（可搜尋 Available Variables 與 Select All）</figcaption>
  </figure>
  <figure class="shot" style="width:48.5%">
    <img src="images/40-graph-custom-fonts.png" alt="Probability Plot 11 個主要候選刻度與自訂字型大小" />
    <figcaption>Probability Plot 11 主刻度與自訂字型大小效果</figcaption>
  </figure>
</div>

### 7.2 調色盤管理（Palettes）與主題（Light / Dark）
在 `Graph Setup` 或 `Edit Appearance...` 中點選 **`Manage Palettes...`** 可開啟 **`Palettes`** 管理視窗：
- 支援 **`New`**、**`Duplicate`**、**`Delete`** 自訂調色盤顏色順序，以及 **`Set Default`** / **`Reset Default`** 指定新圖表的預設調色盤。
- 主題（`Light` / `Dark`）預設跟隨 Windows 系統色彩模式，批次匯出簡報時亦可獨立指定輸出主題。

![Palettes 調色盤管理視窗](images/18-graph-palettes.png)

### 7.3 滑鼠縮放、平移與重設視圖
- **滾輪縮放**：在繪圖區內滾動滑鼠滾輪可同時縮放 X/Y 軸；將游標移至單一座標軸上方滾動則僅縮放該軸。
- **左鍵拖曳平移（Pan）**：在繪圖區按住滑鼠左鍵拖曳可平移檢視範圍。
- **重設視圖（`Reset View`）**：於繪圖區內**雙擊滑鼠左鍵**，或透過右鍵選單點選 **`Reset View`**，即可恢復至原始設定範圍。

### 7.4 自適應可展開圖表側邊欄（Legend / Statistics Sidebar）
當圖表套用較多 `Group` 分組或同時顯示 `Statistics` 統計面板時，圖表視窗右側邊欄會依視窗可用空間自適應調整版面：
- **自動收合與展開**：當項目超出單頁可見高度時，側邊欄底部會顯示 **`… N more`** 提示；使用滑鼠**左鍵點擊**該提示即可展開完整清單或收合回精簡模式。
- **獨立垂直捲動**：當側邊欄處於可捲動狀態時，將滑鼠游標移至側邊欄上方並滾動滾輪，即可上下捲動瀏覽所有群組或統計列，且**不會誤觸主繪圖區的座標軸縮放**。

<div class="fig-row">
  <figure class="shot" style="width:48.5%">
    <img src="images/27-graph-sidebar-collapsed.png" alt="圖表側邊欄收合顯示 … N more" />
    <figcaption>項目超出空間時自動收合並顯示 <code>… N more</code></figcaption>
  </figure>
  <figure class="shot" style="width:48.5%">
    <img src="images/28-graph-sidebar-expanded.png" alt="圖表側邊欄展開並整合配置" />
    <figcaption>展開並自適應整合圖例與統計面板</figcaption>
  </figure>
</div>

---

## Chapter 08 — 圖表管理與匯出（Graph Manager and Export）

### 8.1 Graphs 面板生命週期與單張匯出
![主視窗與左側 Graphs 面板（含 Minimize All 與單一工作列整合）](images/38-mainwindow-v100.png)

- **單一工作列整合與批次最小化**：所有獨立圖表視窗於 Windows 工作列整合為單一 YAT 項目；可點選 `Graphs` 清單任一項目（或右鍵 **`Activate`**）帶至前景，或點選 **`Minimize All` / `Restore All`** 批次最小化全部圖表並聚焦主視窗，再僅還原先前批次最小化的圖表（完整保留幾何位置與最大化狀態）。
- **重新命名與排序**：雙擊項目名稱或按右鍵選 **`Rename`**；按住項目左側拖曳手把可調整順序（即為批次匯出簡報的投影片順序）。
- **關閉圖表**：點選項目右側 `×`、右鍵 **`Close`**，或點選 **`Close All`**（`Window > Close All Graphs`）一次關閉全部圖表。
- **單張複製與匯出**：於圖表視窗頂部 **`File`** 選單（或右鍵選單）提供 **`Copy Image`**（`Ctrl+C` PNG）、**`Export PNG...`** 與單張 **`Export PowerPoint...`**。

### 8.2 批次 PowerPoint 匯出（Batch PowerPoint Export）
1. 點選 `Graphs` 面板右上角 **`PPTX`** 按鈕開啟視窗，勾選欲匯出的圖表（可使用 `Select All` / `Clear`）。
2. 選擇 **`Layout (16:9)`**（例如 `1 per slide`、`2 per slide`、`4 per slide (2×2)`）、**`Graph Theme`**（`Light` / `Dark`）及選填 **`Slide Title (optional)`**。
3. 決定是否勾選 **`Open PowerPoint after export`**，點選 **`Export...`** 選擇 `.pptx` 儲存路徑即可（內建 Open XML 產生器，不需本機預先安裝 Office COM）。

![Batch PowerPoint Export 設定視窗](images/05b-batch-pptx.png)

---

## Chapter 09 — FT Datalog 匯入（FT Datalog Import）

透過 **`File > Import FT Datalog...`** 啟動三步驟 **`FT Datalog Import Wizard`**，採用**串流解析（Streaming Import）**逐筆讀取資料列，避免將整份 Datalog 檔案一次性載入記憶體，適合處理大量與多批次終測檔案。

![FT 匯入精靈 Step 1](images/07-ft-import-step1.png)

### 9.1 檔案探索、未識別檔案與工作表輸出
1. **Step 1**：選擇 **`Import Profile`**（若含多階段需選取 **`Stage`**），透過 **`Add Files...`** 或 **`Add Folder...`** 加入檔案；清單將依 **`LotId`** 與標準化 **`TestStage`** 分組顯示 `Original`、`Retest`、重測回合與 `FilePart`。若有檔案無法匹配規則，會獨立匯聚於 **`Unidentified Files`** 區塊並顯示警示訊息，明確告知該批檔案不會納入匯入，方便工程師即時補修正則或檢視遺漏。
2. **Step 2**：挑選欲匯入的量測測項（支援搜尋與 `Rescan`）。
3. **Step 3**：確認 **`Target Worksheet Name`**、`Verify imported data` 設定與摘要統計後點選 **`Import`**；匯入期間即時顯示 `Processed`、`Retained` 與 `Filtered Out` 列數，並可隨時點選 **`Cancel Import`** 中止。
- **實際輸出工作表欄位結構**：匯入完成後，工作表會依序包含 4 個固定結構欄位：**`Lot_ID`**、**`Bin`**、**`Site`**、**`Test_Role`**，其後接著使用者在 Step 2 **所選取的量測欄位**（依外部標頭映射解析後之名稱輸出）。

<div class="fig-row">
  <figure class="shot" style="width:51%">
    <img src="images/31-ft-unidentified-files.png" alt="Step 1 未識別檔案 Unidentified Files 顯示" />
    <figcaption>Step 1 明確列出 Unidentified Files（不納入匯入）</figcaption>
  </figure>
  <figure class="shot" style="width:46%">
    <img src="images/25-ft-step3-done.png" alt="FT 匯入精靈 Step 3 確認與匯入" />
    <figcaption>Step 3 匯入完成摘要</figcaption>
  </figure>
</div>

### 9.2 多批合併、Original / Retest 保留原則與缺值區別
- **Multi-Lot 欄位聯集（Union-by-column）**：精靈彙整所有來源檔案的量測標頭並合併輸出至同一工作表，**不會**依晶片序號（Device ID）跨 Original 與 Retest 檔案進行單顆覆寫或去重。

| 來源檔案狀態（依 `LotId` + canonical `TestStage` 分組） | 保留原則 |
| :--- | :--- |
| **Original（無 Retest）** | 保留全部有效資料列（Retain all）。 |
| **Original（有 Retest）** | 僅保留 Good BIN 與 Non-Retest Fail BIN。 |
| **較早的 Retest 回合（Earlier Retest rounds）** | 僅保留 Good BIN 與 Non-Retest Fail BIN。 |
| **最新 Retest 回合（Latest Retest round）** | 保留全部有效資料列（Retain all）。 |

> **重要區別（缺欄填補 `0.0` vs 缺值儲存格 vs 數值解析錯誤）**：  
> 1. **跨 Lot 缺少整個量測欄位（Missing Column）**：若某個已選取測項在特定 Lot 檔案中**完全不存在**，YAT 會於該 Lot 對應儲存格自動填入數值 **`0.0`**，且這些 **`0.0` 會被納入後續所有圖表與統計分析**。  
> 2. **欄位存在但儲存格為空或符合缺值標記（Missing Cell）**：依 Profile Step 5 所設定的 `Missing Value Policy` 處理（`UseMissing`、`ReplaceWithZero` 或 `StopImport`）。  
> 3. **數值解析錯誤（Numeric Parse Error）**：欄位存在但儲存格內含無法解析的非數值文字時，**不會**被視為缺漏量測而自動補 `0.0`。

### 9.3 FT 匯入資料獨立驗證（`Verify imported data`）
`FT Datalog Import Wizard` Step 3 提供獨立的資料一致性驗證機制，預設於每次匯入時啟用：

<div class="fig-row">
  <figure class="shot" style="width:48.5%">
    <img src="images/32-ft-verify-step3.png" alt="Step 3 預設啟用 Verify imported data" />
    <figcaption>Step 3 預設勾選 Verify imported data</figcaption>
  </figure>
  <figure class="shot" style="width:48.5%">
    <img src="images/33-ft-verify-mismatch.png" alt="驗證偵測異常時自動復原交易" />
    <figcaption>偵測差異時自動復原交易（不建立工作表）</figcaption>
  </figure>
</div>

![驗證通過後主視窗狀態列摘要](images/34-ft-verify-passed-status.png)

- **預設行為與執行時機**：
  - 每次開啟匯入精靈時，**`Verify imported data` 預設為勾選狀態**（使用者可依需求取消勾選以縮短大型資料集匯入時間）。
  - 獨立驗證會在**資料庫交易提交（Commit）前**完成，於背景逐列比對寫入工作表之列數、結構欄與量測數值是否與來源 Datalog 一致，並顯示即時進度。
- **驗證失敗或取消之原子保護**：
  - 若驗證偵測到差異（`Verification Mismatch Detected`）、來源檔案完整性失敗（`Source Integrity Failure`）、執行錯誤或使用者在驗證階段點選取消（`Verification Cancelled`），系統會**復原整個匯入交易（Rollback），不會發布或建立殘缺的工作表**。
- **報告與複製**：
  - 驗證完成或失敗後，畫面會顯示統計摘要（已比對列數、檢查儲存格數與耗時）及差異清單（若有），並可點選 **`Copy Verification Report`** 複製純文字驗證報告（報告不會外洩完整 Datalog 內容或敏感絕對路徑；但報告內仍可能包含敏感量測數值或檔名資訊，建議於對外分享前先自行檢視）。
- **驗證邊界說明**：
  - 本驗證係以使用者選定之來源 Datalog、使用中 `Import Profile` 與已寫入工作表為對象進行獨立重算與比對；**不代表驗證能保證 Profile 規則本身設定正確、未選取／未識別檔案的完整性、原始測試機台數據正確性，或外層 ZIP 容器標頭是否正確**。

### 9.4 `Ignore Filename Case` 與 `Force Import Mode`（Lot ID Only 強制匯入）

Step 1 提供兩個匯入層級控制選項（不變更 Profile Schema）：

- **`Ignore Filename Case`（預設啟用）**：
  - 啟用時以文化無關（Culture-Invariant）不區分大小寫進行檔名比對、`Original`/`Retest` 標記、`Retest Stage Mapping` 及 `Lot ID`/`TestStage` 分組（採用第一筆決定性排序來源的拼寫）；**不會影響量測欄位名稱或 `Bin`/`Site` 原始資料大小寫**。
  - 關閉時嚴格保留 Profile 既有大小寫與每條 `ManualRegex` 自身的 `IgnoreCase` 設定。
- **`Force Import Mode`（預設關閉，獨立 Lot ID Only 模式）**：
  - **全部視為 `Original` 與全量保留**：忽略原始檔名結構、Stage、Role、Retest Round 與 File Part；**所有識別成功檔案一律歸類為 `Original`**（工作表 `Test_Role = "Original"`），並**保留所有選定來源的全部有效資料列（Retain All）**，不進行重測濾除或去重，亦會以警告放行多 Stage 與邏輯碰撞（仍嚴格阻擋實體重複路徑與 Datalog 格式／數值錯誤，並支援 `Verify imported data` 獨立驗證與交易復原）。
  - **自動擷取（`Force Lot ID Regex` 留空）**：
    1. 重用 `Structured` 規則中具辨識度（非單純字元長度或任意區段位置）的獨立 `LotId` 特徵或安全 `RegexCapture`。
    2. 從 `Regex` / `ManualRegex` 的 `(?<lot_id>...)` 群組保守推導安全且具特異性的獨立 Regex（支援如 `[A-Za-z0-9]{4}\.\d{2}-\d{4}` 等格式；故意拒絕 `[A-Za-z0-9]+`、`[^_]+`、`.+` 等泛用群組與含錨點／反向參考之模式）。
    3. **Two-Pass 邊界反查**：利用同批正常比對成功檔案收集已知 `LotId`，於其他損壞檔名主幹進行非英數邊界與重疊最長匹配反查；若不同方法產生衝突候選或同檔命中多個相異 `LotId` 則安全拒絕。
  - **AI 輔助 `Force Lot ID Regex` 與記憶**：
    - 當整批檔案結構損壞且 Profile 僅使用 `WholeSegment`／泛用群組時，可點選 **`Copy AI Prompt`** 複製內建提示詞（無需 Regex 背景、僅需去識別化檔名範例與預期 Lot ID、絕不要求 Datalog 機密內容），取得單一獨立 Regex 後點選 **`Paste Pattern`**（支援純單行 Regex 或單一 fenced regex 區塊；填寫此欄時將獨家針對檔名主幹比對，不被正常比對覆寫）。
    - 成功套用至下一步後，系統會依 `ImportProfile.Id` 記憶該 Pattern 並於下次選取同一 Profile 時自動還原（**永遠不會自動勾選 `Force Import Mode`**）；可隨時點選 **`Clear`** 清除記憶。

### 9.5 Lot 層級錯誤恢復模式（Recovery Mode）與統一診斷報告（Diagnostic Report）

<div class="fig-row">
  <figure class="shot" style="width:48.5%">
    <img src="images/41-ft-step1-recovery.png" alt="Step 1 Recovery Policy 啟用狀態與警示橫幅" />
    <figcaption>Step 1 可摺疊原則群組與 Recovery Policy 警示</figcaption>
  </figure>
  <figure class="shot" style="width:48.5%">
    <img src="images/42-ft-diagnostic-report.png" alt="統一三頁籤 Diagnostic Report（Summary / Excluded Lots / Diagnostics）" />
    <figcaption>統一三頁籤 Diagnostic Report（支援複製與匯出 Excel）</figcaption>
  </figure>
</div>

- **Lot 層級錯誤恢復（`Exclude affected lots and continue importing`）**：
  - 位於 Step 1 之 `Recovery Policy` 可摺疊群組中，每次開啟匯入精靈預設為 **OFF**（Strict Mode，遇錯整體回滾），且不跨會話持久化。
  - **Canonical Lot ID / TestStage 排除範圍**：啟用後，當某個 Lot 在結構掃描（早期排除）或串流解析（晚期排除）遇到可恢復之來源資料錯誤（例如超長單筆紀錄 `RecordTooLarge` 超過 4,194,304 字元，或資料列欄位數不一致 `RowParseFailed`）時，YAT 會依標準化後的 canonical **`LotId`**（與該匯入選定之 **`TestStage`**）於單一交易內**完整排除該受影響 Lot 的全部檔案（含 Original 與所有 Retest 檔案）並捨棄已寫入列**，讓其餘有效 Lot 繼續匯入並維持連續 `row_index`；若所有 Lot 均被排除則安全中止且不建立工作表。
  - **獨立驗證適用範圍**：在 Recovery Mode 部分成功（`SucceededWithExcludedLots`）時，**`Verification Passed` 僅適用於成功匯入的存活 Lot**，不涵蓋已被排除之 Lot。
  - **晚期排除 Lot 獨佔欄位之保留與 `0.0` 填補**：若某已選取的量測欄位原本僅存在於晚期排除的 Lot 中，因工作表結構已於寫入前建立，該欄位仍會保留於最終工作表中，並依既有跨 Lot 缺欄規則對存活 Lot 填補 **`0.0`**（系統會於結果與診斷報告特別標示此類欄位，**請使用者注意這些 `0.0` 會納入後續圖表、平均值、標準差與製程能力分析**）。
  - **致命錯誤不吞沒**：資料庫錯誤、獨立驗證失敗、Profile 設定錯誤與使用者取消一律維持致命回滾，絕不降級為部分成功。
- **原生 Datalog 保留標頭忽略規則（空白、純空格與 `-1`）**：
  - 原生 Datalog 標頭列中為**空字串、純空白字元（whitespace-only）或 `-1`** 的實體欄位，會由 `DatalogStructureScanner` 自動歸類為保留忽略欄（`ReservedIgnoredColumns`）並排除於量測測項之外（同時記錄警告，**不進行自動序號填補或猜測命名**）。
- **統一 FT 匯入診斷報告（`Diagnostic Report`）**：
  - 整合 Discovery、Schema Scan、Streaming、Recovery 與 Independent Verification 診斷資訊，精確區分 `PreImport`、`Succeeded`、`SucceededWithExcludedLots`、`Failed` 與 `Cancelled` 狀態（失敗或取消時已提交列數必為 0，不會誤報）。
  - 提供 **`Summary`**、**`Excluded Lots`**（完整保留所有排除 Lot 摘要，不受筆數上限截斷）與 **`Diagnostics`**（一般明細上限 1,000 筆並明確標示截斷狀態）三頁籤檢視；所有訊息均經過路徑與原始紀錄去敏化處理。
  - 支援 **`Copy Report`** 與匯出三工作表 `.xlsx` 檔案（成功匯出後自動以系統預設程式開啟）；檢視或匯出報告不會重試匯入或重複發布工作表。
- **Step 2 一鍵全選測項（`All Items`）**：Step 2 量測項目清單新增 **`All Items`** 按鈕，可一次選取所有符合資格的量測項目（含目前搜尋過濾以外項目），不受圖表 50 變數上限限制。

---

## Chapter 10 — FT Import Profile 建立器（FT Import Profile Builder）

透過 **`File > FT Profile Manager...`** 可建立（`New`）、編輯（`Edit`）、複製或刪除 `Import Profile`。建立器分為五個步驟，右側提供即時虛擬化 **`Sample Preview`**（支援 `Table View` 與 `Raw View`）。

### 10.1 Step 1 — Sample File（模式選擇、樣本檔與副檔名）
- **檔名識別模式選擇（`Filename Identification Method`）**：
  - **`Auto Mode`（預設）**：透過載入樣本檔並以視覺化區段/字元反白方式自動建立檔名規則，適合標準分隔符號命名格式。
  - **`Advanced Manual Mode`（AI-Assisted / Custom Regex）**：**無須強制載入樣本檔**即可於 Step 2 使用 AI 輔助或自訂 `.NET Regex` 規則，適合多套命名慣例、無編號重測或複雜 Stage 映射。
- **樣本檔需求**：
  - **Auto Mode 新增模式**：必須載入 `Original Sample File` 才能通過驗證並儲存新 Profile。
  - **Advanced Manual Mode 或編輯模式**：無須強制載入樣本檔即可設定與儲存；僅在需要預覽資料列結構（Step 3–5）或即時測試檔名時載入樣本。
- **副檔名設定**：支援簡單副檔名（`.csv`、`.txt`）或複合副檔名（`.Reg.zip`），匹配時採最長複合副檔名優先。

<div class="fig-row">
  <figure class="shot" style="width:48.5%">
    <img src="images/19-pb-step1.png" alt="Profile Builder Step 1 Sample File" />
    <figcaption>Step 1 樣本檔預覽與副檔名設定</figcaption>
  </figure>
  <figure class="shot" style="width:48.5%">
    <img src="images/29-pb-manual-mode-step1.png" alt="Step 1 切換 Advanced Manual Mode" />
    <figcaption>Step 1 切換 Advanced Manual Mode（支援無樣本編寫）</figcaption>
  </figure>
</div>

### 10.2 Step 2 — Filename（檔名欄位角色、視覺化編寫與驗證）
#### 檔名欄位角色對照表
| 欄位角色 | 用途與說明 | 注意事項 |
| :--- | :--- | :--- |
| **`LotId`** | 批號識別（必填），用於將同批 Original 與 Retest 檔案分組。 | 請選取實際批號字元區間。 |
| **`TestStage`** | 測試階段識別（必填），例如 `FT1`、`F1`。 | 若 Retest 階段代碼不同，需搭配 `TestStage Mapping`。 |
| **`RetestRole`** | 識別檔案屬於 `Original` 或 `Retest` 的文字標記（例如 `R`、`RT`）。 | 可由雙樣本自動偵測或於 `Generation Options` 指定 `Retest Marker`。 |
| **`RetestRound`** | 重測回合正整數編號（例如 `1`、`2`），用於決定最新 Retest 回合。 | 必須為正整數；需與 `RetestRole`/Stage 明確區分。 |
| **`FilePart`** | 同一邏輯檔案之分段正整數編號（Part 1、Part 2…）。 | 用於區分同一批/同一回合拆分的多個分段檔案，避免誤判為重複衝突。 |

> **注意**：在未確認實際命名慣例前，**切勿任意為檔名中的純數字區段指派語意**（例如將日期、序號或批次子碼誤設為 `RetestRound` 或 `FilePart`）。

![Profile Builder Step 2 視覺化雙樣本檔名規則編寫](images/06-profile-builder-visual.png)

1. **字元反白與指派角色**：於 **`Original Sample`** 反白選取 `LotId`、`TestStage`（及選填 `FilePart`）後點選 **`Assign Selection`**；於 **`Retest Sample`** 反白選取 `LotId`、`TestStage`、`RetestRound`（及選填 `FilePart`），若為內嵌標記可於 **`Generation Options`** 輸入 **`Retest Marker`**（例如 `R1`）。
2. **TestStage Mapping & 產生規則**：若 Retest 階段代碼與 Original 不同（如 `R1` → `F1`），需於 **`TestStage Mapping`** 確認對應關係後點選 **`Generate Candidate Rules`** 與 **`Apply Rule`**。每組視覺化雙樣本設定**僅支援單一 Retest 命名慣例**。
3. **進階與多檔名批次驗證**：展開 **`Multiple Filename Validation (Optional)`** 可貼上多筆檔名或選取檔案批次驗證擷取結果；特殊命名結構可開啟 **`Manual Settings`** 編輯區段或 `.NET Regex`。

![Profile Builder 多檔名批次驗證](images/23-pb-batch-validation.png)

#### 常見 Retest 檔名範例對照表（已驗證）
| 情境類型 | 合成檔名範例 | `LotId` | `TestStage`（Canonical） | `RetestRole` / Marker | `RetestRound` |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **純 Original** | `DEMO01_FT1_20260115.csv` | `DEMO01` | `FT1` | `Original` | — |
| **CSV RT1 / RT2** | `DEMO01_FT1_RT1.csv` / `DEMO01_FT1_RT2.csv` | `DEMO01` | `FT1` | `Retest`（Marker `RT`） | `1` / `2` |
| **不同 Stage 代碼** | `DEMO01_F1_01.csv` / `DEMO01_R1_01.csv` | `DEMO01` | `F1`（`R1` → `F1`） | `Retest`（Stage Mapping） | — |
| **內嵌標記 + 獨立回合 + `.Reg.zip`** | Original: `DEMO01_F1_1.Reg.zip`<br>Round 1: `DEMO01_F1B12345R1_1.Reg.zip`<br>Round 2: `DEMO01_F1B12345R1_2.Reg.zip` | `DEMO01` | `F1` | `Original` / `Retest`（`GenerationRetestMarker = R1`） | `—` / `1` / `2`（取尾端 `_1`、`_2`） |

*(註：上表複合副檔名範例中，`F1B12345R1` 內嵌 `R1` 標記且尾端 `_1` / `_2` 為獨立編號回合；手冊不對未標記之中間識別字或 Original 尾端數字做額外語意推論。)*

### 10.3 Step 3 — Structure（資料列結構）
設定欄位分隔符號（`Comma`、`Tab` 等）、**`Header Row`**（固定列號或關鍵字比對）與 **`Data Start Row`**，右側 `Sample Preview` 會即時以藍底 `[HDR]` 與綠底 `[DATA]` 標示。

![Profile Builder Step 3 Structure](images/20-pb-step3-structure.png)

### 10.4 Step 4 — Columns（結構欄位與複合欄位設定）
- **對應 `BIN`、`SITE` 與忽略欄位**：在 `Direct Column Roles` 中可直接為偵測到的欄位點選 **`BIN`**（必填）、**`SITE`**（選填，支援 `Clear SITE` 清除）或 **`Ignore`**（加入 `Ignored Columns` 排除非量測文字欄）；進階模式亦可切換依 `HeaderName` 或欄位 `Index` 指定。
- **複合欄位（`Composite Fields`）設定範例**：若 Datalog 單一儲存格包含多組數值（例如欄位 `Dual_Vth` 內容為 `0.71;0.74`），可在 **`Split Physical Column (Composite Field Rules)`** 選取 `Dual_Vth`、分隔符號選 `;`（亦支援 `Whitespace` 等）後點選 **`Split Column`**，並將展開後欄位命名為 `Vth_Core` 與 `Vth_IO`，系統會於匯入與外部標頭映射時自動展開為兩欄獨立量測。

![Profile Builder Step 4 Columns](images/21-pb-step4-columns.png)

### 10.5 Step 5 — Bin & Missing、驗證與儲存
- **Sample Bin Discovery 與精確字串比對**：系統會列出有限樣本中掃描到的 BIN 值，可快速切換 **`Good`** / **`Fail`** / **`Retest`** 分類，或手動輸入 **`Good Bins`** 與 **`Non-Retest Fail Bins`**。**BIN 採精確字串比對並保留前導零**（例如 `"1"`、`"01"` 與 `"001"` 視為不同字串）。
- **Missing Value Rules**：選擇 `UseMissing`（預設）、`ReplaceWithZero` 或 `StopImport`，並可自訂缺值標記字串。
- **驗證與儲存**：點選 **`Validate`** 執行規則一致性與有限樣本檢查（最多檢查前 50 列資料，非全檔保證），通過後點選 **`Save`** 儲存 Profile。

![Profile Builder Step 5 Bin & Missing](images/22-pb-step5-bin.png)

### 10.6 AI 輔助進階手動檔名規則與套件規格（`ManualAiRulePackage` V1）

當 Step 1 選擇 **`Advanced Manual Mode`** 後，Step 2 會提供 **`AI-Assisted Filename Rules`** 區塊，協助沒有正規表示式（Regex）或 JSON 經驗的工程師透過外部 AI 助手產生並驗證多規則檔名套件。

![Step 2 AI 輔助規則貼上與預覽卡片](images/30-pb-ai-rule-preview.png)

#### 一、四步驟操作流程與隱私原則
1. 點選 **`Copy AI Prompt`** 複製內建自包含提示詞（此提示詞**不會夾帶任何機密 Datalog 內容或實際檔案路徑**）。
2. 貼入外部 AI 助手後，僅提供**已去識別化／匿名的代表性 Original 與 Retest 檔名（含副檔名）**；切勿貼入實際晶圓／客戶機密測試數據或敏感目錄路徑。
3. 複製 AI 回傳的單一 `json` 程式碼區塊規則套件，回到 YAT 點選 **`Paste AI Rules`**。
4. 於 **`AI Rule Package Preview`** 檢視解析出的規則、Stage 映射與範例驗證結果，確認全數通過後點選 **`Apply Filename Rules`**。

#### 二、手動檔名規則套件規格（`ManualAiRulePackage` V1）
- **`packageType`**：固定為 `"yat.manual_filename_rules"`；**`packageVersion`**：固定為 `1`。
- **`acceptedExtensions`**：字串陣列，列出接受的標準化小寫或複合副檔名（例如 `[".csv", ".Reg.zip"]`）；匹配時以最長複合副檔名優先。
- **`manualRules`**：包含 1 組以上規則（至少須有 1 條啟用的 `original` 規則）：
  - `id` / `name`：規則識別碼與可讀名稱。
  - `role`：`"original"` 或 `"retest"`。
  - `pattern`：`.NET` 正規表示式，對**完整檔名（含副檔名、不含資料夾路徑）**進行全字串比對：
    - 必填具名群組：`(?<lot_id>...)`（不可為空且不可含前後空白）。
    - Stage 來源（二擇一互斥）：`(?<test_stage>...)` 具名群組，或改於規則設定 `fixedTestStage` 常數字串。
    - 選填具名群組：`(?<file_part>...)`（僅接受 `>= 1` 之正整數，不可為 `0` 或文字如 `PartA`）。
  - `retestSemantics`：`"none"`（`original` 專用）；`retest` 則為 `"numbered"`（必須定義 `(?<retest_round>...)` 正整數 `>= 1`）或 `"unnumbered"`（不可定義 `retest_round`，亦不可依時間戳記猜測回合）。
  - `ignoreCase`：布林值（預設 `false`）；僅控制比對是否忽略大小寫，擷取出的 `LotId` 與 `TestStage` 仍保留原始大小寫。
- **`retestStageMappings`**：選填陣列，僅套用於 `retest` 檔案，將重測階段對應回標準階段（支援 `kind: "exact"` 或 `"prefix"`，例如 `RT` → `FT1`）。
- **`examples`**：選填範例驗證陣列（`fileName`、`expectedLotId`、`expectedTestStage`、`expectedRetestRole`、`expectedRetestRound`、`expectedFilePart`）；貼上時 YAT 會自動執行斷言檢查。
- **嚴格衝突與不重複原則**：同一檔名若同時匹配 2 條以上已啟用的規則，系統將判定為 **`Ambiguous`** 並拒絕識別；未匹配任何規則之檔案則歸入 **`Unidentified Files`**。

#### 三、驗證失敗時如何向 AI 提供修正回饋
若 **`Paste AI Rules`** 或 Step 2 **`Multiple Filename Validation`** 回報錯誤，請勿手動亂改 JSON，直接將下列三項資訊貼回同一段 AI 對話請其修正：
1. **YAT 顯示的完整錯誤訊息**（例如規則重疊 `Ambiguous`、缺少 `test_stage` 或 `retest_round` 驗證失敗）。
2. **失敗的匿名檔名清單**（例如 `OSAT_LOT881_RT_R1_P1.csv` 應識別為 `Retest / FT1 / Round 1 / Part 1`）。
3. **錯誤擷取結果與預期結果的差異**（例如 `Stage` 誤判為 `RT` 而非 `FT1`，需補上 `retestStageMappings`）。

#### 四、完整可複製之內建 AI Prompt 範本
以下為 YAT **`Copy AI Prompt`** 所產生的完整標準提示詞，可直接複製使用：

````text
You are helping a semiconductor test engineer create a YAT Advanced Manual Filename Rule Package.
The user may have NO knowledge of Regular Expressions, JSON, or Markdown. Keep explanations simple, clear, and respond in the user's language.

## Safety & Privacy
- Do NOT ask for or inspect confidential datalog file contents. Filenames only (anonymized filenames are fine).

## Guided Workflow
1. Ask the user for representative Original and Retest filenames (including file extensions).
2. Identify Lot ID, Test Stage, Original vs. Retest runs, Retest Round/pass (numbered vs. unnumbered), and optional split File Part from those filenames.
3. If any naming convention detail is missing or ambiguous, ask only necessary clarification questions BEFORE generating rules:
   - Use ordinary semiconductor testing terminology; NEVER ask the user to understand or choose internal YAT fields (such as `retestSemantics`, `retestStageMappings`, `fixedTestStage`, `retest_round`, or `file_part`).
   - Reference the user's actual filename examples directly when asking questions, and do NOT repeat questions whose answers are already known from the filenames or earlier messages.
   - Clearly distinguish a retest round/pass from a retest stage identifier, and do NOT assume markers like `R1` always mean retest round 1.
   - Ask which Original test files/stage the Retest files belong to using concrete examples (for example, instead of asking which stage `R1`/`R2`/`R3` maps to, show the observed Original and Retest filenames and ask whether they represent successive retests of the same Original stage).
4. Summarize your interpreted naming convention in plain language and confirm with the user BEFORE generating the final JSON package.
5. When ready, output ONE complete, valid AI Rule Package inside a single ```json ... ``` code block, and explain in simple steps how to click 'Paste AI Rules' in YAT.

## Exact YAT AI Rule Package Contract (V1)
- `packageType`: MUST be "yat.manual_filename_rules"
- `packageVersion`: MUST be 1
- `acceptedExtensions`: array of lowercase/canonical dot-prefixed extensions (e.g. [".csv", ".Reg.zip"]). Longest compound extension matches first.
- `manualRules`: array of 1 to 64 rules (at least 1 enabled Original rule). Each rule object has:
  - `id`: unique string (max 64 chars)
  - `name`: human-readable rule name (max 128 chars)
  - `role`: "original" or "retest"
  - `pattern`: .NET regular expression (max 1024 chars).
    - YAT matches the COMPLETE filename including extension (excluding directory path) with full-string matching.
    - Do NOT use overly broad patterns like .* or .+ that could swallow Retest markers.
    - Required named capture group: `(?<lot_id>...)` (non-empty, no leading/trailing spaces).
    - Stage source (EXACTLY ONE): either `(?<test_stage>...)` capture group OR `fixedTestStage` string (mutually exclusive).
    - Optional named capture group: `(?<file_part>...)` (positive integer >= 1 only).
  - `isEnabled`: boolean (true/false)
  - `retestSemantics`: "none" for Original; "numbered" (requires `(?<retest_round>...)` positive integer >= 1; NEVER guess round from timestamps) or "unnumbered" (must NOT define `retest_round`) for Retest.
  - `fixedTestStage`: optional non-empty string without leading/trailing whitespace (only when `test_stage` group is omitted).
  - `ignoreCase`: boolean (default false). Controls regex matching only; captured Lot ID and Test Stage keep original casing.
- `retestStageMappings`: optional array of stage mappings applied ONLY to Retest files (e.g. {"kind": "exact"|"prefix", "retestStage": "RT", "canonicalStage": "FT1"}).
- `examples`: optional array (max 200 items) of representative filenames with expected values (`fileName`, `expectedLotId`, `expectedTestStage`, `expectedRetestRole`, `expectedRetestRound`, `expectedFilePart`). Omitted expected fields are not checked; explicit `null` for `expectedRetestRound`/`expectedFilePart` asserts the extracted value is null.
- Input limits & escaping: Raw JSON/text input must not exceed 131072 characters. Escape .NET regex backslashes properly in JSON (e.g. `\\d+`, `\\.`).
- Unsupported scenarios (clarify with user if encountered): non-integer `retest_round`/`file_part` (such as `PartA` or `0`), guessing retest order from timestamps, or missing Lot ID.

## Strict Conflict Rule
- Original and Retest rules MUST NOT overlap on the same filename. YAT rejects any filename matching 2 or more enabled rules as Ambiguous.

## Complete Valid Package Example
```json
{
  "packageType": "yat.manual_filename_rules",
  "packageVersion": 1,
  "acceptedExtensions": [".csv"],
  "manualRules": [
    {
      "id": "orig-main",
      "name": "Standard Original",
      "role": "original",
      "pattern": "(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\\d+)(?:_P(?<file_part>\\d+))?\\.csv",
      "isEnabled": true,
      "retestSemantics": "none",
      "ignoreCase": false
    },
    {
      "id": "orig-fixed",
      "name": "Fixed Stage Original",
      "role": "original",
      "pattern": "ENG_(?<lot_id>[A-Za-z0-9]+)\\.csv",
      "isEnabled": true,
      "retestSemantics": "none",
      "fixedTestStage": "FT1",
      "ignoreCase": true
    },
    {
      "id": "rt-num",
      "name": "Numbered Retest",
      "role": "retest",
      "pattern": "(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\\d+)_R(?<retest_round>\\d+)\\.csv",
      "isEnabled": true,
      "retestSemantics": "numbered",
      "ignoreCase": false
    },
    {
      "id": "rt-unnum",
      "name": "Unnumbered Retest Mapped",
      "role": "retest",
      "pattern": "(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>RT)\\.csv",
      "isEnabled": true,
      "retestSemantics": "unnumbered",
      "ignoreCase": false
    }
  ],
  "retestStageMappings": [
    {
      "kind": "exact",
      "retestStage": "RT",
      "canonicalStage": "FT1"
    }
  ],
  "examples": [
    {
      "fileName": "LOT1_FT1_P1.csv",
      "expectedLotId": "LOT1",
      "expectedTestStage": "FT1",
      "expectedRetestRole": "original",
      "expectedRetestRound": null,
      "expectedFilePart": 1
    },
    {
      "fileName": "eng_LOT2.CSV",
      "expectedLotId": "LOT2",
      "expectedTestStage": "FT1",
      "expectedRetestRole": "original",
      "expectedRetestRound": null,
      "expectedFilePart": null
    },
    {
      "fileName": "LOT1_FT1_R2.csv",
      "expectedLotId": "LOT1",
      "expectedTestStage": "FT1",
      "expectedRetestRole": "retest",
      "expectedRetestRound": 2,
      "expectedFilePart": null
    },
    {
      "fileName": "LOT1_RT.csv",
      "expectedLotId": "LOT1",
      "expectedTestStage": "FT1",
      "expectedRetestRole": "retest",
      "expectedRetestRound": null,
      "expectedFilePart": null
    }
  ]
}
```
````

---

## Chapter 11 — 外部標頭映射（External Header Import）

當 Datalog 原始標頭為機台暫存器代號（如 `Reg300`）時，可在 **FT Import Wizard Step 1** 啟用可選的 **`External Header Mapping`**，在不改變量測值與原始識別的前提下更新最終工作表欄名。

### 11.1 三種模式與兩列對照格式
- **格式要求**：必須為兩列（**第 1 列為 `New Header`**、**第 2 列為 `Original Header`**）。
- **載入方式**：於 Step 1 點選 **`Load CSV...`** 載入 CSV 對照檔，或於 Excel 複製兩列後點選 **`Paste Header`** 貼上 TSV 剪貼簿內容。

| 列別 / 模式 | 欄位 1 | 欄位 2 | 欄位 3 | 欄位 4 |
| :--- | :--- | :--- | :--- | :--- |
| **第 1 列：`New Header`** | `Dark Current` | `Sensitivity` | `Offset` | *(空白)* |
| **第 2 列：`Original Header`** | `Reg300` | `Reg301` | `Reg302` | `Reg303` |
| **`Replace` 模式結果** | `Dark Current` | `Sensitivity` | `Offset` | `Reg303` |
| **`Combine` 模式結果** | `Reg300_Dark Current` | `Reg301_Sensitivity` | `Reg302_Offset` | `Reg303` |

- **`Disabled`**（預設）：停用外部標頭映射，維持原始欄名。
- **保留原名、複合標頭與原生空白標頭之差異**：
  - 在 **External Header Mapping** 對照表中，若第 1 列 **`New Header` 為空白**（如 `Reg303`）或未出現在對照表中，系統會**保留該量測欄的原始名稱**（`PreservedEmptyNewHeader`）。
  - 相對地，若**原生 Datalog 檔案本身**的標頭為空白、純空格或 `-1`，該實體欄位在結構掃描階段即會被視為保留忽略欄排除，不會進入量測清單或外部標頭映射。
  - 若 Profile 有設定 `Composite Fields`，外部標頭以展開後的精確欄位名稱進行比對。

### 11.2 Step 2 顯示、三重搜尋、預覽與兩種衝突驗證
![FT 匯入精靈 Step 2 展開 External Header Preview](images/24-ft-ext-preview.png)

- **轉換名稱與搜尋**：Step 2 的 `Available Test Items` 與 `Selected Test Items` 直接顯示最終名稱，且搜尋框支援同時以**原始名稱（Original）**、**外部名稱（External）**或**最終名稱（Final）**搜尋。
- **映射預覽（`External Header Preview`）**：展開底部面板可逐筆檢視 `Original Header`、`External Header`、`Final Header` 與 `Mapping Status`。
- **已選取測項的兩類衝突驗證**（僅針對**已選取輸出 Selected** 測項檢查，未選取項目不阻擋匯入）：
  1. **重複最終輸出名稱**：多個已選取測項轉換後產生相同的 `Final Header`。
  2. **與系統/結構性保留欄名衝突**：當已選取測項的 `Final Header` 撞名系統或 Profile 保護欄名（例如 `Lot_ID`、`Bin`、`Site`、`Test_Role`、`NO.`、`BIN`、`SITE`、`MARK`）時會阻擋匯入；而 **`Combine` 模式係驗證完整最終名稱**，如下所示：

| Original | External | Mode | Final Header | 結果（Result） |
| :--- | :--- | :--- | :--- | :--- |
| `Reg352` | `lot_ID` | `Replace` | `lot_ID` | **Blocked**（與保護欄名衝突） |
| `Reg352` | `lot_ID` | `Combine` | `Reg352_lot_ID` | **Allowed**（若無其他衝突則允許） |

- **保護原始映射自動忽略**：若外部標頭檔案的 `Original Header` 列本身包含結構或系統保留欄（如 `NO.`、`BIN`、`SITE`），YAT 會自動忽略該列映射以保護結構欄位；每次 FT 匯入僅支援單一映射表、不支援原生 `.xlsx` 直接匯入，且映射設定不儲存於 `Import Profile` 中。

---

## Chapter 12 — 設定與系統維護（Settings and Maintenance）

### 12.1 應用程式設定、調色盤與 Profile 儲存位置
YAT 將使用者設定與資產分別儲存於以下本機目錄：
- **Import Profiles**：`<YAT 執行目錄>\UserData\ImportProfiles\`（隨應用程式目錄攜帶，方便團隊分享標準化 `.json` Profile）。
- **圖表調色盤（Palettes）**：`%APPDATA%\YAT\graph-palettes.json`（若檔案損毀，YAT 會自動備份為 `graph-palettes.corrupt-<timestamp>.json` 避免資料遺失）。
- **圖表預設字型大小（Graph Appearance Defaults）**：`%APPDATA%\YAT\graph-appearance-defaults.json`（由 `Edit Appearance...` 的 `Set as Default` 原子寫入；若 JSON 損毀會自動備份並安全回退至出廠預設值，且不覆寫較新 Schema 版本）。
- **Force Import 記憶規則（Force Lot ID Patterns）**：`%APPDATA%\YAT\force-lot-id-patterns.json`（依 `ImportProfile.Id` 隔離保存已驗證之 Force Lot ID Regex，採原子寫入與損毀自動備份回退；永遠不會自動勾選 `Force Import Mode`）。
- **自動更新暫存與狀態**：`%LOCALAPPDATA%\YAT\updates\`（含每日檢查紀錄與已下載更新包）。
- *(註：`v1.0.x` 目前無獨立的全域應用程式偏好設定視窗或永久停用自動更新開關。)*

### 12.2 備份與還原建議（手動維護）
- 定期備份重要的 `.yat` 專案檔、`<YAT 執行目錄>\UserData\ImportProfiles\` 資料夾，以及 `%APPDATA%\YAT\` 目錄下的設定檔（`graph-palettes.json`、`graph-appearance-defaults.json`、`force-lot-id-patterns.json`）。
- 還原時只需在**完全關閉 YAT 後**，將備份的 `.json` 檔案複製回對應目錄再重新啟動即可（切勿於 YAT 執行中直接覆寫設定檔）。

### 12.3 更新套件（Full / Delta）、失敗復原與手動降版
- **Full 與 Delta 更新包**：自相容基準版本升級時，更新器會優先下載體積較小的 Delta 差異包並驗證雜湊值；若基準版本不符則改用 Full 完整包。
- **更新失敗與回退行為**：若下載或驗證失敗，可於更新視窗點選 **`Retry`** 重試，或點選 **`Open Folder`** 檢視下載目錄；若安裝階段發生錯誤，`YAT.Updater.exe` 會嘗試還原先前版本並提示重新啟動（極端環境異常下若還原亦失敗則回報錯誤，**無法保證所有失敗情境皆能自動復原**，因此重大升級前建議先備份資料）。
- **手動降版建議**：如需回退至舊版（例如 `v0.6.1`），**請勿將舊版壓縮檔直接解壓縮覆蓋新版資料夾**；應從 GitHub Releases 下載對應舊版完整 ZIP，解壓縮至**全新獨立的資料夾**，再視需要複製已備份的 `UserData\ImportProfiles\` 與 `.yat` 專案檔執行。

---

## Chapter 13 — 半導體工程實戰範例（Practical Engineering Examples）

所有合成範例資料皆打包於官方發行頁面的 **`YAT-Practice-Samples-v1.0.x.zip`**（請前往 [https://github.com/a155137/YAT/releases](https://github.com/a155137/YAT/releases) 下載並解壓縮至本機練習資料夾，內含 `01-distribution/` 至 `05-ai-manual-filename/` 五組子資料夾）。若要使用範例 04 隨附的 Profile，請將解壓後 `04-ft-import/FT_Demo_RegZip_Profile.json` 複製至 **`<YAT 執行目錄>\UserData\ImportProfiles\`**（或透過 `FT Profile Manager...` 依第 10 章流程自行建立）。

### 範例 01 — 電性參數分佈與製程能力分析（`samples/01-distribution/`）
- **資料集**：`DEMO_Dist_LotA.csv`（60 筆合成資料，含 `Vth_V` 與 `Idsat_mA`）。
- **工程目標**：檢查 `Vth_V` 是否符合常態分佈，並計算規格 `LSL = 0.65`、`USL = 0.80` 下的 `Cp` / `Cpk` 與匯出 Excel。
- **操作流程**：Excel 複製貼上至 YAT → `Graph > Histogram...`（勾選 `Show normal fit`、填入 `LSL`/`USL`）→ `Graph > Probability Plot...` → `Statistics > Basic Statistics > Capability Analysis...`（設 `LSL = 0.65`、`USL = 0.80`）→ 點選 **`Export Excel`**。
- **已驗證輸出與判讀**：Histogram 呈單峰鐘形、Probability Plot 點位貼近直線；Capability Analysis 輸出 1 列結果（`N = 60`、`Cp ≈ 1.43`、`Cpk ≈ 1.33`），匯出之 `.xlsx` 經 OpenXML 結構驗證 0 錯誤。工程師可依產品線規格要求進一步評估製程中心略偏左之餘裕。

### 範例 02 — 多 Site 變異性比對（`samples/02-site-variation/`）
- **資料集**：`DEMO_Site_Variation.csv`（60 筆合成資料，含 `SITE 1–4`）。
- **工程目標**：快速找出造成良率波動或參數偏移的異常測試座（Site）。
- **操作流程**：貼上資料 → `Graph > Box Plot...`（選 `Vth_V`、`Group = SITE`）→ `Graph > Scatter Plot...`（`X = Vth_V`、`Y = Idsat_mA`、`Group = SITE`）。
- **已驗證輸出與判讀**：成功產生 2 張圖表（Box Plot 與 Scatter Plot），皆清晰顯示 `SITE 4` 的 `Vth_V` 明顯高於其餘三個 Site 且 `Idsat_mA` 偏低，可立即指向 `SITE 4` 進行硬體 Socket/Pin 檢查。

### 範例 03 — 多批號跨批比對（`samples/03-multi-lot/`）
- **資料集**：`DEMO_MultiLot_FT.csv`（90 筆合成資料，含 `DEMO_LOT1`、`DEMO_LOT2`、`DEMO_LOT3` 與 `BIN = 1 / 5`）。
- **工程目標**：排除 Fail 元件後，比較三個批號的參數分佈一致性。
- **操作流程**：貼上資料 → 開啟 `Graph > Scatter Plot...`（`X = Vth_V`、`Y = Idsat_mA`、`Panel = Lot`）與 `Graph > Empirical CDF...`（選 `Vth_V`、`Group = Lot`）→ 兩者皆開啟 `Filter` → `Edit...` 新增 `BIN = 1` 與 `Vth_V between 0.65 and 0.80`。
- **已驗證輸出與判讀**：成功產生 2 張圖表，過濾掉 `BIN = 5` 離群元件後，Scatter Plot 並排子圖與 Empirical CDF 曲線顯示 `DEMO_LOT2` 整體 `Vth_V` 右移約 `+22 mV`、`DEMO_LOT3` 左移約 `-15 mV`。

### 範例 04 — 端對端 FT Original/Retest 匯入、驗證與 Excel / PPTX 輸出（`samples/04-ft-import/`）
- **資料集**：`DEMO01_F1_1.Reg.zip`、`DEMO01_F1B12345R1_1.Reg.zip`、`DEMO01_F1B12345R1_2.Reg.zip`、`DEMO02_F1_1.Reg.zip`、`DEMO_External_Headers.csv` 與 `FT_Demo_RegZip_Profile.json`。
- **工程目標**：整合多批 `.Reg.zip` 壓縮 Datalog 與雙回合 Retest、套用外部工程標頭、執行匯入資料驗證，並演練工作表匯出 Excel 與工作表管理。
- **操作流程**：`File > Import FT Datalog...` 選 `FT_Demo_RegZip_Profile` → 加入 4 個 `.Reg.zip` → `External Header Mapping` 選 `Combine` 並載入 `DEMO_External_Headers.csv` → Step 2 選取全部測項 → Step 3 保持勾選 **`Verify imported data`** 匯入至工作表 → 建立 Scatter Plot 與 Box Plot → 點選左側 `Graphs` 面板 **`PPTX`** 匯出 `.pptx` → 透過 **`File > Export to Excel...`** 匯出 `.xlsx` 並確認自動開啟 → 可於練習後右鍵 **`Delete Worksheet...`** 刪除暫存工作表，並比較 **`File > Save As...`** 前後之檔案體積。
- **已驗證輸出與判讀**：匯入產生含 `Lot_ID`、`Bin`、`Site`、`Test_Role` 及 `Reg300_Dark Current` 等欄位之工作表且驗證通過（`Verification Passed`）；成功建立 2 張圖表並匯出 `.pptx` 與 `.xlsx`，經 OpenXML 結構驗證 0 錯誤。

### 範例 05 — AI 輔助進階手動檔名規則實作（`samples/05-ai-manual-filename/`）
- **資料集**：`OSAT_LOT881_FT1_P1.csv`、`OSAT_LOT881_FT1_P2.csv`、`OSAT_LOT881_RT_R1_P1.csv`、`OSAT_LOT881_RT_R2_P1.csv`、`UNMATCHED_NOTE.csv` 與 `AI_Rule_Package_Example.json`。
- **工程目標**：演練含分段編號（`_P1` / `_P2`）與重測 Stage 映射（`RT -> FT1`）的 `Advanced Manual Mode`、AI 規則套件預覽與 `Unidentified Files` 排除提示。
- **操作流程**：`File > FT Profile Manager...` → `New` → Step 1 選擇 **`Advanced Manual Mode`** 並載入 `OSAT_LOT881_FT1_P1.csv` → Step 2 使用 **`Copy AI Prompt`** 與外部 AI 對話（或直接複製 `AI_Rule_Package_Example.json` 點選 **`Paste AI Rules`**）→ 點選 **`Apply Filename Rules`** → 完成 Step 3–5 儲存後，於 `File > Import FT Datalog...` 加入全部 5 個檔案並開啟 **`Verify imported data`** 完成匯入。
- **已驗證輸出與判讀**：`UNMATCHED_NOTE.csv` 獨立列於 `Unidentified Files` 不納入匯入；因同批 `LOT881`（標準階段 `FT1`）存在 Retest 回合，Original P1/P2（共 10 筆）僅保留 Good `BIN = 1` 計 8 筆（過濾 `BIN = 5` 與 `BIN = 3` 之 2 筆），Retest R1（較早回合）與 R2（最新回合）各保留 1 筆通過資料，合計保留 **10 筆資料列**（不依 `UNIT_ID` 進行單顆覆寫或去重）。

---

## Chapter 14 — 疑難排解與常見問題（Troubleshooting and FAQ）

| 問題類別 | 常見現象或訊息 | 原因與建議處置方式 |
| :--- | :--- | :--- |
| **剪貼簿貼上** | `Ctrl+V` 後欄位錯亂或全部變成文字 | 請確認選取範圍包含**第一列欄位標題**；若該欄混入非數值文字將被識別為 `String`。 |
| **工作表操作** | 無法雙擊儲存格直接修改數值 | 工作表為**唯讀設計**以保護原始資料，請於 Excel 修改後重新貼上，或刪除該欄重貼。 |
| **圖表設定** | `Box Plot` 找不到 `Panel` 選項或無法設 X 軸範圍 | `Box Plot` 設計上不支援 `Panel` 分面，且 X 軸為類別標籤故無數值範圍選項。 |
| **資料篩選** | `is any of` 顯示 `more than 1,000 unique values` | 該欄位唯一值超過 1,000 筆上限，請改用 `between`、`>=`、`<=` 或 `is` / `is not` 篩選。 |
| **檔名探索** | 檔案出現在 `Unidentified Files` 或提示 `Retest rule could not locate a target segment` | 檢查 `Stage` 是否選對、Profile `AcceptedExtensions` 是否包含 `.Reg.zip` 等複合副檔名，或回 Profile Builder 使用 `Multiple Filename Validation` 檢查。 |
| **檔案碰撞與分段** | 出現 `Logical file collision detected` | **合法多段檔案（Multipart）**必須具有相異的 **`FilePart`**（如 Part 1、Part 2）才不會碰撞；當兩個實體檔案解析出完全相同的 `LotId`、`TestStage`、`TestRole`、`RetestRound`（且無相異 `FilePart`）時即視為**重複邏輯檔案碰撞**。請檢查 `FilePart` / `RetestRound` 規則或取消勾選重複檔案。 |
| **外部標頭衝突** | Step 2 無法進入下一步且 `Conflicts > 0` | 當**已選取輸出**的測項產生重複 `Final Header` 或撞名系統/結構保留欄（如 `lot_ID`）時會阻擋；請改用 `Combine` 模式或取消勾選衝突項目。 |
| **FT 解析與缺值** | 匯入因缺值中止或數值異常 | 檢查 Profile Step 5 的 `Missing Value Policy` 是否設為 `StopImport`；若跨 Lot 某測項整欄缺失，系統會填補 `0.0`（請留意是否影響統計均值）。 |
| **FT 資料列寬度異常** | 出現 `RowParseFailed` 或 `actual field count differs from expected field count` | 表示來源 Datalog 特定資料列的欄位數與標頭列不一致（常見於截斷、多餘分隔符或檔案損毀）。在 **Strict Mode** 下會中止並完整回滾整筆匯入；若改於 Step 1 啟用 **Recovery Mode（`Exclude affected lots and continue importing`）**，系統將排除該受影響 Lot 之全部檔案並繼續匯入其餘有效 Lot，並可透過 `Diagnostic Report` 檢視出錯檔名與列號。 |
| **大型資料集** | 載入數十萬列資料後捲動或繪圖如何運作 | 工作表採分頁與虛擬化渲染，可使用右上角 `Previous` / `Next` 切換分頁；圖表內建顯示採樣機制維持流暢。 |
| **專案儲存** | 重新開啟 `.yat` 後原本開啟的圖表不見了 | `.yat` 僅保存工作表與資料，圖表視窗為工作階段限定狀態，重要圖表請匯出 PNG 或 PPTX。 |
| **PowerPoint 匯出** | 勾選自動開啟後未開啟簡報 | 若電腦未安裝 PowerPoint 仍可成功產生 `.pptx` 檔案，僅自動開啟步驟會略過；可手動於儲存路徑開啟該檔案。 |
| **工作表刪除** | 刪除工作表後 `.yat` 檔案體積沒有立刻變小 | 工作表刪除屬於邏輯刪除，釋放空間可供 DuckDB 重複利用；可嘗試透過 `File > Save As...` 另存新檔回收空間（不保證必定縮減）。目前尚未實作專案壓縮（Compact Project）。 |
| **工作表 Excel 匯出** | 匯出被拒絕或未自動開啟 `.xlsx` | 檢查是否超過 `16,384` 欄、儲存格超過 `32,767` 字元或含 `NaN`/次正規數值/非法控制字元；成功發布後會自動開啟一次，若系統未安裝 Excel 則檔案仍已有效儲存，可手動開啟。 |
| **FT 匯入驗證** | 驗證失敗或提示資料差異並復原交易 | 為保護工作表正確性，驗證失敗或取消時會復原整筆交易且不建立工作表；可點選 `Copy Verification Report` 檢查差異列與檔案來源。 |
| **AI 手動檔名規則** | `Paste AI Rules` 失敗或出現 `Ambiguous` | 檢查多條規則是否重疊匹配同一檔名，或將錯誤訊息與匿名檔名回饋給 AI 助手重新產生。 |
| **軟體更新** | 更新下載失敗或需退回舊版 | 點選 `Retry` 或 `Open Folder` 檢查網路/暫存檔；手動降版請將舊版 ZIP 解壓縮至**全新獨立資料夾**，勿覆蓋新版安裝目錄。 |
