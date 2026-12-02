# 範例四：端對端 FT Original / Retest 匯入與簡報輸出

- **Datalog 壓縮檔**：
  - `DEMO01_F1_1.Reg.zip`（`DEMO01`、Original、Stage `F1`）
  - `DEMO01_F1B12345R1_1.Reg.zip`（`DEMO01`、Retest Round `1`、內嵌標記 `R`）
  - `DEMO01_F1B12345R1_2.Reg.zip`（`DEMO01`、Retest Round `2`、內嵌標記 `R`）
  - `DEMO02_F1_1.Reg.zip`（`DEMO02`、Original、Stage `F1`）
- **外部標頭對照檔**：`DEMO_External_Headers.csv`（兩列格式：`New Header` 在上、`Original Header` 在下）
- **設定檔**：`FT_Demo_RegZip_Profile.json`
  - **安裝方式**：將 `FT_Demo_RegZip_Profile.json` 複製到 `<YAT 執行目錄>\UserData\ImportProfiles\` 後重新啟動或開啟 `FT Profile Manager...` / `Import FT Datalog...` 即可選用；亦可依使用手冊第 10 章自行以視覺化雙樣本建立。
- **操作流程**：
  1. 開啟 `File > Import FT Datalog...`，選擇 `FT_Demo_RegZip_Profile`。
  2. 加入上述 4 個 `.Reg.zip` 檔案，於 `External Header Mapping` 選擇 `Combine` 並載入 `DEMO_External_Headers.csv`。
  3. 切換至 Step 2 選取量測測項（如 `Reg300_Dark Current`、`Vth_V_Threshold Voltage (V)`），於 Step 3 匯入至工作表。
  4. 建立統計圖表後，點選左側 `Graphs` 面板之 `PPTX` 進行批次 PowerPoint 匯出。
