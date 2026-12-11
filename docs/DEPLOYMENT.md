# Ariri 部署與回滾手冊（草案，隨驗收更新）

## 1. 環境需求

- .NET 10 runtime（或 self-contained 發佈）
- 本機 SSD；**禁止**放在不支援 WAL 的網路檔案系統
- 記憶體：512MiB VPS 可用（L1 64MiB + 5×4MiB + queue 32MiB 預算）；一般主機建議 L1 256MiB
- 作業系統文化需與舊站相同（Table 的 `ToLower()`、Id 的 `ToUpper()` 為 culture-sensitive）；可用 `Legacy:Culture` 明確固定

## 2. 設定

| 設定 | 說明 |
|---|---|
| `Storage:Path` | DB 路徑；相對路徑以 ContentRoot 為基準 |
| `Storage:CreateIfMissing` | 預設 **false**。正式切換一律由遷移工具建庫；此開關僅供首次空庫部署 |
| `Storage:Durability` | `FULL`（預設，零已確認交易遺失）或 `NORMAL`（明確 opt-in，斷電可能遺失最近交易）；**禁止 OFF** |
| `Storage:ReaderCount` | 4 起步；壓測 2/4/8/16 後調整 |
| `Writer:*` | 佇列容量/位元組、批次上限、排空秒數 |
| `Cache:*` | `Enabled=false` 即 Zero-Cache 模式；`MaxMemoryMiB` 依主機調整 |
| `Legacy:HashToken` / `Legacy:ClearToken` | **必須沿用舊站值**，環境變數注入，不可寫入 log |
| `Legacy:Culture` | 固定部署文化（如 `zh-TW`） |
| `Metrics:Token` | 設定後啟用 `/api/Ariri/metrics`；未設定則端點回 404 |

## 3. 上線流程（規格 §8）

1. `backup`：完整備份 Azure Table（不修改來源）
2. `export`：匯出至新 SQLite + manifest
3. `verify --manifest`：quick_check、foreign key、每 key canonical hash 驗證
4. 維護窗口：停止舊站寫入
5. 最終一致匯入：對同一 DB 重跑 `export`（idempotent upsert），包含來源已刪除記錄的對帳
6. 再次 `verify`
7. `backup --to`：取得切換前的線上快照
8. 切換 DNS/反向代理至 Ariri
9. Smoke tests：9 條 routes + 真實 client E2E

**不得**在沒有可驗證 reconciliation 的情況下雙寫。

## 4. 回滾

- 切換後 SQLite 尚無新寫入 → 可直接切回 Azure（用切換前 Azure 備份）
- SQLite 已有新寫入 → **必須**：
  1. 停止 Ariri 寫入（維護窗口）
  2. 從 SQLite 匯出時間戳 > 切換點的記錄
  3. 重播/反向遷移至 Azure（人工確認資料差異）
  4. 驗證後才切回
- 直接切回舊 Azure 會丟失新寫入；此路徑必須由使用者書面同意差異後執行

## 5. 備份政策

- `backup` 使用 SQLite Online Backup API：一致性快照含 WAL 狀態；**不得**只複製執行中的 .db
- 備份須異機/異磁碟；保留政策依站台需求設定
- 定期執行 `restore` + `integrity_check` 演練（建議每月）
- DB 與備份**不可**放在 wwwroot

## 6. 監控與維運

- `/api/Ariri/metrics`（`X-Ariri-Metrics-Token`）：request 延遲、writer queue、WAL size、cache hit/miss、GC/working set
- 關注警訊：`writerFailedBatches` 增長、`QueueBytes` 長期貼近 `QueueMaxBytes`、WAL 無界成長、`StaleFillDiscards` 大量出現
- Graceful shutdown：`HostOptions.ShutdownTimeout` 內排空 writer；未提交請求一律回錯誤，不會誤報成功

## 7. 已知差異（切換前需使用者書面簽核）

見 `docs/KNOWN-DIFFERENCES.md`。重點：
1. 缺表/儲存錯誤的 Message 字串與 Azure 不同（狀態碼與結構一致）
2. `IsInCache` 與 GET 計數反映新引擎真實狀態，數值不承諾相同
3. IsTableExisted 不再寫入/刪除 `donma_system_use` 探測鍵（安全修正，破壞性副作用不重現）
