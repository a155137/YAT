<div align="center"><img src="images/yat-logo.png" alt="YAT Logo" width="76" /></div>

# YAT 使用者操作手冊（User Manual）

**適用於 YAT v0.7.x 發行系列｜半導體產品工程師（Product Engineer）**

---

> **官方發行與更新下載**：[https://github.com/a155137/YAT/releases](https://github.com/a155137/YAT/releases)  
> **適用版本與基準**：本手冊適用於 **YAT v0.7.x** 發行系列（以正式版 `v0.7.0` 實測驗證為基準）。手冊聚焦實務操作與工程判讀，不涉及統計公式推導或軟體內部架構。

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
| **發行套件** | 官方完整壓縮檔（`YAT-v0.7.x-win-x64.zip`）與差異更新包（Delta Package） |

### 1.3 安裝與啟動步驟
1. 前往官方 Releases 頁面下載 **v0.7.x 系列最新官方完整 ZIP 套件**：[https://github.com/a155137/YAT/releases](https://github.com/a155137/YAT/releases)。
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

### 2.6 持久化資料 vs 工作階段限定狀態（Session-Only State）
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
- **`Edit Labels...`**：修改圖表主標題、X 軸標籤與 Y 軸標籤（亦可在圖表上**雙擊該標題文字**直接開啟編輯）。
- **`Edit Axes...`**：自訂 X 軸與 Y 軸的 `Min` / `Max` 顯示範圍（`Box Plot` 的 X 軸為類別標籤，僅可編輯 Y 軸範圍；亦可直接**雙擊座標軸刻度區**開啟編輯）。
- **`Edit Legend...`**：切換圖例顯示模式（`Auto` / `Show` / `Hide`）與顯示位置（例如 `Right`）。
- **`Edit Statistics...`**（適用支援統計面板之圖表）：切換統計摘要面板之顯示指標。
- **`Edit Box Plot...`**（僅限 `Box Plot`）：調整盒寬百分比與均值/離群點顯示。
- **`Edit Appearance...`**：切換系列調色盤（Palette）、格線與背景樣式。

### 7.2 調色盤管理（Palettes）與主題（Light / Dark）
在 `Graph Setup` 或 `Edit Appearance...` 中點選 **`Manage Palettes...`** 可開啟 **`Palettes`** 管理視窗：
- 支援 **`New`**、**`Duplicate`**、**`Delete`** 自訂調色盤顏色順序，以及 **`Set Default`** / **`Reset Default`** 指定新圖表的預設調色盤。
- 主題（`Light` / `Dark`）預設跟隨 Windows 系統色彩模式，批次匯出簡報時亦可獨立指定輸出主題。

![Palettes 調色盤管理視窗](images/18-graph-palettes.png)

### 7.3 滑鼠縮放、平移與重設視圖
- **滾輪縮放**：在繪圖區內滾動滑鼠滾輪可同時縮放 X/Y 軸；將游標移至單一座標軸上方滾動則僅縮放該軸。
- **左鍵拖曳平移（Pan）**：在繪圖區按住滑鼠左鍵拖曳可平移檢視範圍。
- **重設視圖（`Reset View`）**：於繪圖區內**雙擊滑鼠左鍵**，或透過右鍵選單點選 **`Reset View`**，即可恢復至原始設定範圍。

---

## Chapter 08 — 圖表管理與匯出（Graph Manager and Export）

### 8.1 Graphs 面板生命週期與單張匯出
![左側 Graphs 面板管理已開啟圖表](images/05-graph-manager.png)

- **切換與喚醒視窗**：點選 `Graphs` 清單任一項目（或右鍵 **`Activate`**），可立即將該圖表視窗帶至前景（含已最小化的視窗）。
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

### 9.1 檔案探索、測項選取與工作表輸出
1. **Step 1**：選擇 **`Import Profile`**（若含多階段需選取 **`Stage`**），透過 **`Add Files...`** 或 **`Add Folder...`** 加入檔案；清單將依 **`LotId`** 與標準化 **`TestStage`** 分組顯示 `Original`、`Retest`、重測回合與 `FilePart`。
2. **Step 2**：挑選欲匯入的量測測項（支援搜尋與 `Rescan`）。
3. **Step 3**：確認 **`Target Worksheet Name`** 與摘要統計後點選 **`Import`**；匯入期間即時顯示 `Processed`、`Retained` 與 `Filtered Out` 列數，並可隨時點選 **`Cancel Import`** 中止。
- **實際輸出工作表欄位結構**：匯入完成後，工作表會依序包含 4 個固定結構欄位：**`Lot_ID`**、**`Bin`**、**`Site`**、**`Test_Role`**，其後接著使用者在 Step 2 **所選取的量測欄位**（依外部標頭映射解析後之名稱輸出）。

![FT 匯入精靈 Step 3 確認與匯入](images/25-ft-step3-done.png)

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

---

## Chapter 10 — FT Import Profile 建立器（FT Import Profile Builder）

透過 **`File > FT Profile Manager...`** 可建立（`New`）、編輯（`Edit`）、複製或刪除 `Import Profile`。建立器分為五個步驟，右側提供即時虛擬化 **`Sample Preview`**（支援 `Table View` 與 `Raw View`）。

### 10.1 Step 1 — Sample File（樣本檔與副檔名）
- **新增 vs 編輯的樣本檔需求**：
  - **新增模式（Create）**：**必須載入 `Original Sample File`** 才能通過驗證並儲存新 Profile。
  - **編輯模式（Edit）**：**無須強制載入樣本檔**即可修改設定並儲存既有 Profile；僅在需要重新進行即時預覽、視覺化檔名產生或有限樣本驗證時才需載入樣本。
- **副檔名設定**：可載入選填的 **`Retest Sample File`**；系統會自動建議副檔名，亦可手動新增簡單副檔名（`.csv`、`.txt`）或複合副檔名（`.Reg.zip`）。

![Profile Builder Step 1 Sample File](images/19-pb-step1.png)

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
- **保留原名與複合標頭**：`New Header` 為空白（如 `Reg303`）或未出現在對照表中的量測欄皆保留原始名稱；若 Profile 有設定 `Composite Fields`，外部標頭以展開後的精確欄位名稱進行比對。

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
- **自動更新暫存與狀態**：`%LOCALAPPDATA%\YAT\updates\`（含每日檢查紀錄與已下載更新包）。
- *(註：`v0.7.x` 目前無獨立的全域應用程式偏好設定視窗或永久停用自動更新開關。)*

### 12.2 備份與還原建議（手動維護）
- 定期備份重要的 `.yat` 專案檔、`<YAT 執行目錄>\UserData\ImportProfiles\` 資料夾，以及 `%APPDATA%\YAT\graph-palettes.json`。
- 還原時只需在關閉 YAT 後將備份的 `.json` 檔案複製回對應目錄即可。

### 12.3 更新套件（Full / Delta）、失敗復原與手動降版
- **Full 與 Delta 更新包**：自相容基準版本升級時，更新器會優先下載體積較小的 Delta 差異包並驗證雜湊值；若基準版本不符則改用 Full 完整包。
- **更新失敗與回退行為**：若下載或驗證失敗，可於更新視窗點選 **`Retry`** 重試，或點選 **`Open Folder`** 檢視下載目錄；若安裝階段發生錯誤，`YAT.Updater.exe` 會嘗試還原先前版本並提示重新啟動（極端環境異常下若還原亦失敗則回報錯誤，**無法保證所有失敗情境皆能自動復原**，因此重大升級前建議先備份資料）。
- **手動降版建議**：如需回退至舊版（例如 `v0.6.1`），**請勿將舊版壓縮檔直接解壓縮覆蓋新版資料夾**；應從 GitHub Releases 下載對應舊版完整 ZIP，解壓縮至**全新獨立的資料夾**，再視需要複製已備份的 `UserData\ImportProfiles\` 與 `.yat` 專案檔執行。

---

## Chapter 13 — 半導體工程實戰範例（Practical Engineering Examples）

所有合成範例資料皆已隨附於本手冊同級目錄 **`docs/user-manual/samples/`**。若要使用範例 04 隨附的 Profile，請將 `samples/04-ft-import/FT_Demo_RegZip_Profile.json` 複製至 **`<YAT 執行目錄>\UserData\ImportProfiles\`**（或透過 `FT Profile Manager...` 依第 10 章流程自行建立）。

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

### 範例 04 — 端對端 FT Original/Retest 匯入與 PowerPoint 簡報輸出（`samples/04-ft-import/`）
- **資料集**：`DEMO01_F1_1.Reg.zip`、`DEMO01_F1B12345R1_1.Reg.zip`、`DEMO01_F1B12345R1_2.Reg.zip`、`DEMO02_F1_1.Reg.zip`、`DEMO_External_Headers.csv` 與 `FT_Demo_RegZip_Profile.json`。
- **工程目標**：整合多批 `.Reg.zip` 壓縮 Datalog 與雙回合 Retest、套用外部工程標頭並產出主管檢討簡報。
- **操作流程**：`File > Import FT Datalog...` 選 `FT_Demo_RegZip_Profile` → 加入 4 個 `.Reg.zip` → `External Header Mapping` 選 `Combine` 並載入 `DEMO_External_Headers.csv` → Step 2 選取全部測項 → Step 3 匯入至工作表 → 建立 Scatter Plot 與 Box Plot → 點選左側 `Graphs` 面板 **`PPTX`** 按鈕匯出 `.pptx`。
- **已驗證輸出與判讀**：匯入產生含 `Lot_ID`、`Bin`、`Site`、`Test_Role` 及 `Reg300_Dark Current` 等欄位之工作表；成功建立 2 張圖表並匯出 `.pptx` 簡報，經 OpenXML 結構驗證 0 錯誤。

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
| **大型資料集** | 載入數十萬列資料後捲動或繪圖如何運作 | 工作表採分頁與虛擬化渲染，可使用右上角 `Previous` / `Next` 切換分頁；圖表內建顯示採樣機制維持流暢。 |
| **專案儲存** | 重新開啟 `.yat` 後原本開啟的圖表不見了 | `.yat` 僅保存工作表與資料，圖表視窗為工作階段限定狀態，重要圖表請匯出 PNG 或 PPTX。 |
| **PowerPoint 匯出** | 勾選自動開啟後未開啟簡報 | 若電腦未安裝 PowerPoint 仍可成功產生 `.pptx` 檔案，僅自動開啟步驟會略過；可手動於儲存路徑開啟該檔案。 |
| **軟體更新** | 更新下載失敗或需退回舊版 | 點選 `Retry` 或 `Open Folder` 檢查網路/暫存檔；手動降版請將舊版 ZIP 解壓縮至**全新獨立資料夾**，勿覆蓋新版安裝目錄。 |
