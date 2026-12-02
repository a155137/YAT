# 範例三：多批號跨批比對（Multi-Lot Comparison）

- **資料檔**：`DEMO_MultiLot_FT.csv`（90 筆合成資料，包含 `DEMO_LOT1`、`DEMO_LOT2`、`DEMO_LOT3` 與 `BIN = 1 / 5`）
- **操作流程**：
  1. 複製並貼上 `DEMO_MultiLot_FT.csv` 至 YAT 工作表。
  2. 開啟 `Graph > Scatter Plot...`（或 `Graph > Empirical CDF...`），點選 `Filter` → `Edit...` 新增條件：`BIN` `is any of` `1`（僅保留 Pass 元件），亦可再加第二條件 `Vth_V` `between` `0.65` 與 `0.80`。
  3. 將 `Panel` 設為 `Lot`（Scatter Plot）或 `Categorical variable for grouping` 設為 `Lot`（Empirical CDF），進行跨批比較。
