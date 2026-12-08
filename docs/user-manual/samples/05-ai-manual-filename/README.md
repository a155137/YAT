# 範例五：AI 輔助進階手動檔名規則（`05-ai-manual-filename/`）

本範例示範當封測廠檔名包含拆分檔案編號（`_P1` / `_P2`）且 Retest 使用獨立 Stage 名稱（`RT` 需對應回 `FT1`）時，如何透過 **Advanced Manual Mode（AI 輔助進階手動模式）** 建立 Profile 並進行匯入。

- **合成測試檔（全數為虛擬教學資料）**：
  - `OSAT_LOT881_FT1_P1.csv`（Original、`LOT881`、`FT1`、Part `1`，含 `UNIT_ID = 2`, `BIN = 5`）
  - `OSAT_LOT881_FT1_P2.csv`（Original、`LOT881`、`FT1`、Part `2`，含 `UNIT_ID = 8`, `BIN = 3`）
  - `OSAT_LOT881_RT_R1_P1.csv`（Retest Round `1`、`RT -> FT1`、`UNIT_ID = 2` 複測通過 `BIN = 1`）
  - `OSAT_LOT881_RT_R2_P1.csv`（Retest Round `2`、`RT -> FT1`、`UNIT_ID = 8` 複測通過 `BIN = 1`）
  - `UNMATCHED_NOTE.csv`（刻意不符合規則的檔案，用於演練 Step 1 `Unidentified Files` 識別檢查）
- **現成 AI 規則套件範例**：`AI_Rule_Package_Example.json`（可直接複製內容測試 `Paste AI Rules`）

## 操作步驟

1. 開啟 **`File > FT Profile Manager...`**，點選 **`New Profile`**。
2. 於 Step 1 選擇 **`Advanced Manual Mode (AI-Assisted / Custom Regex — works without sample files)`**，命名 Profile（例如 `OSAT_Manual_Demo`），並載入 `OSAT_LOT881_FT1_P1.csv` 作為結構樣本。
3. 進入 Step 2（`2. Filename`）：
   - **方法 A（AI 互動）**：點選 **`Copy AI Prompt`**，貼給外部 AI 助手並提供上述匿名檔名範例，取得 JSON 規則套件後點選 **`Paste AI Rules`**。
   - **方法 B（直接演練）**：複製 `AI_Rule_Package_Example.json` 全部內容至剪貼簿，點選 **`Paste AI Rules`**。
4. 於 `AI Rule Package Preview` 確認 2 條規則、`RT -> FT1` Stage 映射與 2 筆範例驗證皆通過後，點選 **`Apply Filename Rules`**。
5. 依序完成 Step 3（表頭列 `1`、資料起始列 `2`）、Step 4（設 `BIN` 欄位）與 Step 5（Good BIN = `1`），點選 **`Validate`** 與 **`Save`**。
6. 開啟 **`File > Import FT Datalog...`**，加入本資料夾全部 5 個 `.csv` 檔：
   - 觀察 `Unidentified Files` 區塊會明確列出 `UNMATCHED_NOTE.csv` 且提示不納入匯入。
   - 於 Step 3 保持勾選 **`Verify imported data`** 完成匯入並確認驗證通過（`Verification Passed`）。
