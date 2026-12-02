# 範例二：多 Site 變異性比對（Site-to-Site Variation）

- **資料檔**：`DEMO_Site_Variation.csv`（60 筆合成資料，涵蓋 `SITE` 1–4，其中 `SITE 4` 具有明顯偏移）
- **操作流程**：
  1. 複製並貼上 `DEMO_Site_Variation.csv` 至 YAT 工作表。
  2. 開啟 `Graph > Box Plot...`，選取 `Vth_V` 並將 `Categorical variable for grouping` 設為 `SITE`，觀察各 Site 中位數與離散程度。
  3. 開啟 `Graph > Scatter Plot...`，設定 `X-axis = Vth_V`、`Y-axis = Idsat_mA`、`Group = SITE`，比對不同 Site 群聚位置。
