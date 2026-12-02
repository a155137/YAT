# 範例一：電性參數分佈與製程能力分析（Measurement Distribution）

- **資料檔**：`DEMO_Dist_LotA.csv`（60 筆合成半導體測試資料，包含 `Unit`、`Lot`、`SITE`、`BIN`、`Vth_V`、`Idsat_mA`）
- **操作流程**：
  1. 以 Excel 開啟 `DEMO_Dist_LotA.csv`，選取含標題列之所有資料並按 `Ctrl+C` 複製。
  2. 在 YAT 空白工作表按 `Ctrl+V` 貼上。
  3. 開啟 `Graph > Histogram...` 與 `Graph > Probability Plot...` 檢視 `Vth_V` 分佈（可選填規格線 `LSL = 0.65`、`USL = 0.80`）。
  4. 開啟 `Statistics > Basic Statistics > Capability Analysis...`，為 `Vth_V` 設定 `LSL = 0.65`、`USL = 0.80`，並點選 `Export Excel` 匯出 `.xlsx` 分析報表。
