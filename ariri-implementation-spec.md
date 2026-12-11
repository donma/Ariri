# Ariri — Tatakosan V2 SQLite 施工規格書

- 版本：1.2 / 2026-12-11
- 目標平台：.NET 10 LTS / Windows、Linux / 單機單程序
- 相容基準：donma/Tatakosan master，commit `416c7c8c97ec8227a3686c60bfcd02488f890624`
- 原始碼：https://github.com/donma/Tatakosan/tree/416c7c8c97ec8227a3686c60bfcd02488f890624
- 狀態：施工規格，尚未實作及驗收；所有效能數字均為候選目標而非實測。

## 1. 最高優先順序與施工禁令

產品正式名稱為 Ariri，定位為 Tatakosan 的第二代高效能持久化 KV Server。新專案、組件、命名空間、執行檔與預設資料庫使用 Ariri 名稱；建議新 Repository 為 `donma/Ariri`，尚未建立或確認名稱可用性。

**品牌更名不得影響 Legacy API：** 原版 GET 純文字回應中的 Tatakosan 與 Opetator 拼字、HashToken 預設值 `TATAKOSAN`、原始簽章及既有 URL 全部保留。新品牌僅用於新專案、文件、部署產物及不影響舊契約的新功能。既有 Swagger 路徑及契約不變。

MUST：既有 Client 無須改程式、DTO、簽章或 URL；只允許部署端切換儲存後端及必要設定。保留所有既有公開 HTTP 路由、方法、查詢字串、JSON 欄位與型別、null、大小寫、驗證順序、預設值、回應狀態及簽章序列化。保留根頁面、Swagger 既有可用路徑及操作說明；新增功能不得覆蓋既有路由。

優先級：API 契約 > 資料正確性與持久性 > 記憶體上限 > 效能。不得藉由提早回傳成功、關閉磁碟同步或省略簽章來提高跑分。禁止直接修改或部署正式站；先建立獨立分支與測試環境，保留原始版本及回滾路徑。不引入 EF Core、Redis、外部資料庫或必要雲端服務。先做單一 SQLite，不預設分片或多程序共用快取。

## 2. Legacy API 契約（不可變更）

來源：`Tatakosan/webapi/OpController.cs`、`QueryController.cs`、`Models/*.cs`、`ExtUtil.cs`、`Startup.cs`。

| Method | Route | Request | Success Content |
|---|---|---|---|
| GET | /api/Op | 無 | 純字串 `HELLO, I am Tatakosan Opetator,` + 快取數量 |
| GET | /api/Op/ClearPool?token=... | query token | 純字串 `HELLO, I am Tatakosan Opetator Clear Pool Already,` + 新快取數量；錯誤 `Token is Error` |
| POST | /api/Op/Update | Id, Data, Ext1, Ext2, Ext3, Group, Table, Sign | Id.ToUpper() |
| POST | /api/Op/Delete | Table, Group, Id, Sign | Id.ToUpper() |
| POST | /api/Op/CreateTable | Table, Sign | Table.ToLower() |
| GET | /api/Qu | 無 | 純字串 `HELLO, I am Tatakosan Query,` + 快取數量 |
| POST | /api/Qu/IsTableExisted | Table, Sign | bool |
| POST | /api/Qu/GetFullData | Table, Group, Id, Sign | ResponseDataInfo 或 null |
| POST | /api/Qu/IsDataExist | Table, Group, Id, Sign | ResponseDataExist |

以上 Request 欄位全部為 string，允許原本可省略的欄位；Ext1/2/3 不提供時為 null。不得自動 Trim 或修改 Data、Group、Id。Table 原版使用 ToLower()（文化設定相關）；Id 回應使用 ToUpper()（文化設定相關）；部署時固定與舊站相同文化，不能逕改 invariant。Group/Id 按原樣儲存與比較。保留 ASP.NET MVC 路由匹配、JSON model binding 行為及自動 400；優先保留 Controller，不能為追求 Minimal API 而改變契約。

### 2.1 驗證順序與預設值

| API | 必填及錯誤訊息 | Table 預設處理 |
|---|---|---|
| Update | Id/Data/Group 非 null 或空字串；`Group , Id or Data null` | 先驗 Sign，才將空 Table 轉 maindata |
| Delete | Id/Table/Group 非 null 或空字串；`Group , Id or Data null` | 空 Table 直接錯誤；後續 fallback 不可達 |
| CreateTable / IsTableExisted | Table 非 null 或空字串；`TableName null` | 無 fallback |
| GetFullData / IsDataExist | Id/Group 非 null 或空字串；`Group or Id  null`（兩個空格） | 先將空 Table 轉 maindata，再驗 Sign |

必填檢查使用 IsNullOrEmpty，不改 IsNullOrWhiteSpace。資料是否合法仍須對照 Azure 實際限制與錯誤行為；不擅自放寬或收緊 legacy 輸入。

### 2.2 簽章演算法（關鍵）

原始 `ExtUtil.ToMD5` 並非裸 MD5，而是 `MD5(UTF8(input + "no2don"))`，輸出 32 字元小寫 hex。預設 HashToken = `TATAKOSAN`，ClearToken = `token`；實際部署必須沿用舊環境設定，不應將預設值視為安全憑證。比較 Sign 區分大小寫。

- Update/Delete/GetFullData/IsDataExist：input = Table + Group + Id + "," + HashToken；依 2.1 的預設順序計算；C# null 字串串接視為空字串。
- CreateTable/IsTableExisted：input = Table + "," + HashToken。
- Update/Delete 成功：input = 回應大寫 Id。
- CreateTable 成功：input = 回應小寫 Table。
- IsTableExisted：input = Newtonsoft.Json.JsonConvert.SerializeObject(bool.ToString())，即帶雙引號的 `True` 或 `False`（不是 JSON boolean）。
- GetFullData/IsDataExist：input = Newtonsoft.Json.JsonConvert.SerializeObject(Content)，缺資料的 GetFullData 使用字面 `null`。
- MUST 保留 Newtonsoft.Json 簽章序列化，不可換成 System.Text.Json；屬性順序、Unicode、跳脫、null 都可能影響 MD5。

### 2.3 Response DTO 與 HTTP 行為

ResponseBodyBasic<T>：Content(T), Sign(string), Status(string), Code(string), Message(string), TimeStamp(string)。原版未設定欄位預設 null；TimeStamp 不可擅自填入。HTTP JSON 使用原版 ASP.NET Core System.Text.Json PascalCase，與簽章使用的 Newtonsoft.Json 分離；實際線上 JSON 屬性順序與 escaping 由 golden master 確認。不得省略 null 或將 Code 轉整數。

ResponseDataInfo 欄位順序：Id, Data, Ext1, Ext2, Ext3, Group（均 string）。ResponseDataExist：IsInCache, IsInStorage（均 bool）。

- 一般成功：HTTP 200、Code="200"、Status="SUCCESS"；Message、TimeStamp 為 null。
- 必填不合格：HTTP 200、Code="400"、Status="ERROR"、指定 Message、Content/Sign 為 null。
- 簽章不合格：HTTP 200、Code="403"、Status="ERROR"、Message="Not Auth"。
- Controller 捕獲例外：通常 HTTP 200、Code="500"、Status="ERROR"、Message=例外訊息；SQLite 原生錯誤與 Azure 不同，已知錯誤以對照表映射；未知錯誤是驗收待決項，不可宣稱字串完全相同。
- GetFullData 找不到資料：HTTP 200 成功、Content=null、Sign=帶 salt 的 MD5("null")；原版查詢 Azure 例外也可能被吞掉而回 null，須以故障測試記錄並維持 legacy 行為；內部仍要記錄錯誤。
- IsTableExisted 捕獲例外：HTTP 200 成功、Content=false、Message=例外訊息、Sign 按 bool 字串規則。
- IsDataExist 必須真的檢查持久化儲存，不能只查快取；IsInCache 表示當時快取狀態，不為相容而偽造。因新快取策略不同，該值及 GET 計數不承諾與舊服務相同。
- malformed JSON、空 body、缺少 Content-Type、錯誤方法、404、405、自動 ProblemDetails 及 content negotiation：使用舊站差異測試校正 .NET 10 行為。

## 3. 建議專案結構

```
Ariri.sln
src/Ariri.Api/            # 原路由、DTO、LegacySign、Swagger
src/Ariri.Core/           # 儲存介面、Key、快取一致性
src/Ariri.Sqlite/         # migration、讀取池、寫入器、備份
src/Ariri.Migration/      # Azure 匯出/匯入與驗證工具
tests/Ariri.ContractTests/
tests/Ariri.IntegrationTests/
tests/Ariri.Benchmarks/
```

使用 Microsoft.Data.Sqlite、Newtonsoft.Json（僅 legacy 簽章及必要相容邏輯）。版本由施工時確認支援 .NET 10 並鎖定。保留原 DTO，禁止業務層引用 Azure SDK；遷移工具可獨立依賴 Azure SDK。DI singleton 儲存引擎、背景 writer、獨立快取。移除 request path 中無必要 Task.Run；SQLite 同步 IO 不是非同步資料庫，限制同時讀取數，壓測 ThreadPool。

## 4. SQLite schema 與操作

```sql
CREATE TABLE kv_tables (
 table_name TEXT COLLATE BINARY PRIMARY KEY NOT NULL,
 created_at INTEGER NOT NULL
) WITHOUT ROWID;
CREATE TABLE kv_data (
 table_name TEXT COLLATE BINARY NOT NULL,
 group_key TEXT COLLATE BINARY NOT NULL,
 id TEXT COLLATE BINARY NOT NULL,
 data TEXT NOT NULL,
 ext1 TEXT, ext2 TEXT, ext3 TEXT,
 updated_at INTEGER NOT NULL,
 PRIMARY KEY(table_name, group_key, id),
 FOREIGN KEY(table_name) REFERENCES kv_tables(table_name)
) WITHOUT ROWID;
```

初始化 schema 使用交易及 PRAGMA user_version；保留 maindata。表名為邏輯名稱、不得拼接動態 SQL；參數化所有值。預設不建立無用途索引；比較 WITHOUT ROWID 與 rowid+UNIQUE 在不同 Value 大小的表現。updated_at 為內部 UTC Unix 毫秒，非 legacy Response 欄位。外鍵每連線啟用。CreateTable idempotency、未建立 Table 的 Update、缺失 Key 的 Delete、Azure Key 長度與禁用字元、大小限制及大小寫邊界須以舊服務實測確認；未確認前不可任意自動建立 Table。

- Read：依完整複合主鍵 SELECT；不存在回 null。
- Exists：SELECT 1 ... LIMIT 1；不讀取 Data。
- Update：INSERT ... ON CONFLICT(table_name,group_key,id) DO UPDATE；Ext 欄位更新語意（null 是否清除、merge 或 replace）以 No2verse.AzureTable DLL 或實測確認。
- Delete：依完整鍵 DELETE；不存在時回應語意以舊站為準。
- Table exists：查 kv_tables，不新增/刪除探測資料；保留回應語意。原版探測可能覆寫系統保留鍵 donma_system_use；新引擎不重現破壞性副作用，這是明確安全修正，須記錄。

## 5. 高併發引擎與持久性

單一 bounded Channel + 單一長駐 writer connection；reader connection pool 上限初始 4，壓測 2/4/8/16。每連線不可並行使用。重用 prepared statement 與參數。寫入依佇列順序執行，預設每批最多 256 筆或最長 2ms（低流量允許立即提交）。限制批次總 bytes（初始 4 MiB）及佇列總 bytes（初始 32 MiB），不能只限筆數；每個工作完成來源採 RunContinuationsAsynchronously。

交易內個別操作的可預期錯誤用 SAVEPOINT 隔離；整批 COMMIT 失敗不得向任何未成功工作回傳成功。成功順序：SQLite COMMIT → 同步快取發布/失效 → 完成 Task → legacy response。請求取消只能取消尚未開始的工作；已開始提交者不可宣稱 rollback，須保留結果與記錄。故障時有界 busy retry，超過限度走 legacy 錯誤；禁止無限重試。關機停止收件、限時排空、關閉連線；尚未提交請求不得回成功。不可在 transaction 中等待網路。

預設 PRAGMA：journal_mode=WAL（確認回傳 wal）、synchronous=FULL、foreign_keys=ON、busy_timeout=5000、cache_size=-4096（每連線初始 4MiB）、temp_store=DEFAULT、mmap_size=0（初始，另測 64/256MiB）。journal_mode 持久設定；其餘逐連線核對。NORMAL 僅明確啟用的非預設模式，斷電可能遺失最近成功交易。不得使用 synchronous=OFF。WAL checkpoint 監控檔案大小、長讀交易；避免在每次 request 強制 checkpoint。所有 DB 檔案置本機可靠 SSD，禁止不支援 WAL 的網路檔案系統。

## 6. 記憶體快取（必要功能）

L1 = 應用層、L2 = SQLite page cache、L3 = OS file cache。L1 可關閉，資料庫永遠是 authoritative source。第一版採可限制容量的專用快取（可用獨立 MemoryCache + 明確 size accounting），後續才以壓測決定 S3-FIFO/W-TinyLFU；不得每次讀取全域鎖或掃描所有 keys。禁止將全 DB 預載、無限 Dictionary、全量 ToArray、等待閒置才回收、手動 GC.Collect。

- CacheKey 使用 immutable struct (Table, Group, Id) 與 ordinal equality；不使用 `|` 拼接。
- CacheValue immutable，禁止每次讀取直接修改共享資料物件；存取時間或頻率以低競爭近似方式紀錄。過期用 monotonic time。
- 初始 L1 預算 64MiB（小型主機）/256MiB（一般）；最大 entry 64KiB，超過直接查 SQLite。Size 計入 UTF-16 字串、物件、key、索引與管理成本，採保守估算；不是 RSS 硬上限。
- 90% high watermark / 75% low watermark，插入先預留容量，超限拒絕快取而非拒絕讀取；TTL 初始滑動 30 分鐘，不依賴閒置。回收須在負載中正常工作且限制單輪工作量。
- 負快取預設關閉，待驗證 IsInCache 語意再啟用；若啟用須獨立容量與 TTL，不能將不存在資料報為快取命中。
- Cache miss 同 Key single-flight；限制 in-flight key 數和 bytes，finally 清理，不快取例外；不同 Key 平行。
- IsInCache / GET count 只計有效正向資料；ClearPool 原子交換 cache instance/generation，不能設為 null；舊 in-flight 不得回填新 generation。
- 一致性必須防止：舊 SELECT 回填覆蓋新 Update、Delete 後舊資料復活、並行 ClearPool 後回填、寫入失敗污染快取。

### 6.1 可施工的一致性方案

使用固定數量 striped locks（例如 1024）與每 stripe generation，避免無限 per-key lock dictionary。讀取先在 stripe lock 下檢查快取及取得 generation，miss 時釋放鎖再 SELECT；回填前重新取鎖，generation/cache epoch 若已改變則丟棄結果並重試或在有界慢路徑重新讀取。寫入器在 COMMIT 前按固定順序鎖定受影響 stripes，提交後在釋放前更新/失效 L1、遞增 generation；讀取不能在相同 stripe 的提交與發布間取得舊快取。ClearPool 用原子 epoch 交換，發布與回填驗證 epoch，必要時重試，並明確定義 ClearPool 與更新的線性化順序。不得持有 stripe lock 等待 channel；所有 stripes 依固定順序加鎖，避免 deadlock。此為保守可驗證基準，若 P99 過高再以 seqlock/immutable publication 優化並重跑一致性測試。快取更新失敗要失效舊值；持久化成功不能被誤報成未提交。直接外部寫 DB 不支援，單程序持有部署鎖。

### 6.2 記憶體總預算

程序 RAM 不等於 L1。限制 reader pool、SQLite page cache、write queue、in-flight requests、最大 body 及 response buffer；legacy 最大 body 先測量確認，不可偷偷縮小。對大 Value 使用有界處理，避免多次 UTF-8/UTF-16 複製。容器 memory limit 設定後以實測調整。512MiB VPS 初始 L1 64MiB、5 個 DB connections 每個 4MiB、queue 32MiB，其他留給 runtime、JSON、WAL/OS；不保證所有工作負載都能在 512MiB 下運作。Zero Cache 模式仍保留 SQLite/OS cache；可切換但 GET cache count/IsInCache 如實回報。

## 7. 設定範例（候選預設）

```jsonc
{
  "Storage": { "Path": "data/ariri.db", "ReaderCount": 4,
    "Durability": "FULL", "PageCacheKiB": 4096, "BusyTimeoutMs": 5000 },
  "Writer": { "QueueCapacity": 4096, "QueueMaxBytes": 33554432,
    "BatchMaxCount": 256, "BatchMaxBytes": 4194304, "BatchMaxDelayMs": 2 },
  "Cache": { "Enabled": true, "MaxMemoryMiB": 64,
    "MaxEntryKiB": 64, "SlidingExpirationSeconds": 1800,
    "HighWatermarkPercent": 90, "LowWatermarkPercent": 75,
    "NegativeCacheSeconds": 0 },
  "Legacy": { "Enabled": true }
}
```

HashToken/ClearToken 由環境變數或私有設定注入，沿用既有值，不寫入 log。設定啟動時驗證；不存在的 DB 與空路徑要明確區分，不可錯誤開新 DB 後對外服務。新 API 若需要安全強化，可獨立版本提供 HMAC-SHA256/Bearer，不能強制舊 Client 修改。舊 MD5 不保護 Data/Ext 內容且有重放風險，應使用 TLS、網路隔離、限流；不能宣稱安全等同新簽章。

## 8. 遷移、備份、部署與回滾

遷移工具枚舉 Azure Tables 與所有分頁，保留 Table/PartitionKey/RowKey/Data/Ext1/2/3/null/空字串及原 timestamp（若可取得）；不修改來源。批次交易匯入、checkpoint 可續跑、以完整 key idempotent upsert。驗證每表筆數、每 key/value 的 canonical hash、隨機抽樣 legacy API 簽章與邊界值；資料異常報告不得含秘密或完整敏感 payload。

上線：先備份 Azure、初次匯入 → 停止舊站寫入（維護窗口）→ 最終一致匯入，包含來源已刪除記錄的對帳 → 驗證 → SQLite 線上備份 → 切換原域名/路徑 → smoke tests。不得雙寫而無可驗證的 reconciliation。回滾時若 SQLite 已有新寫入，必須停寫並反向遷移/重播或人工確認資料差異後再切回；不能直接切回舊 Azure 丟失資料。

SQLite 備份採 Online Backup API 或一致性快照；不得只複製執行中的 .db 而忽略 WAL。備份須異機/異磁碟、可設定保留政策、定期 restore + integrity_check；啟動時 quick_check 可按資料量配置。DB/備份不可置 wwwroot。單程序部署鎖、健康檢查、graceful shutdown、Docker persistent volume；Windows/Linux self-contained 單一 EXE 為打包目標，原生 SQLite 解包需求要實測，不宣稱完全無額外檔案。

## 9. 監控（不破壞 Legacy API）

新增受保護的管理路由或 metrics：request rate、P50/P95/P99、錯誤率、writer queue depth/bytes、batch size、commit latency、busy/retry、WAL size、checkpoint、reader pool、cache hit/miss/eviction/estimated bytes/entry count、single-flight、GC heap/LOH、working set、CPU、磁碟容量、備份狀態。不得記錄完整 Data、Sign、Token；不將管理資訊掛在舊 Response。初版可只做 metrics，不強制另建大型後台。

## 10. 相容性驗收（硬性 gate）

先以舊原始碼、舊 runtime、同一文化與測試 Azure 環境建立 golden master。不可用正式 DB 做破壞測試。保存 request/raw response/status/content-type 及簽章，對照 V2；JSON byte-level 差異另列、語意及簽章 MUST 相同；如舊 Client 依賴 raw bytes，必須同樣重現。涵蓋：

1. 所有 9 個 routes；方法、大小寫與 trailing slash、Swagger、根頁面。
2. 每 API 正常、必填缺失、null、空字串、空白、錯 Sign、大小寫 Sign。
3. Update Table null/空與查詢 Table null/空的不同簽章順序；Delete 拒絕空 Table。
4. Unicode（繁中、emoji、特殊跳脫）、Culture（至少實際舊站 culture）、Group/Id 大小寫、分隔符、Azure 邊界限制。
5. Ext 省略/null/空、覆寫語意；未建 Table、重複 CreateTable、不存在 Delete、GetFullData miss、Exists 四種合理快取/儲存組合與例外路徑。
6. IsTableExisted bool 簽章、ResponseDataInfo 屬性順序、Content=null 簽章、null 欄位、HTTP 200 內部錯誤碼。
7. ClearPool 正確及錯誤 token、並發 clear/read/write；GET 純文字拼字與格式。
8. malformed JSON、自動 400、型別不符、content negotiation、body 上限、HTTPS redirect。
9. 同 Key 併發寫/讀/刪、舊 SELECT 回填、ClearPool epoch、磁碟滿、busy、提交失敗、程序 kill、備份還原。
10. 既有真實 Client 不改程式的 E2E smoke test；遷移後抽樣與完整雜湊驗證。

Known limitations：Azure DLL 行為、真實服務錯誤字串與舊部署設定未經動態測試；舊快取錯誤/破壞性探測副作用不重現，快取狀態數字由新引擎如實呈現。故障語意及安全修正差異需使用者書面接受；不接受就不得標記 100% 相容或發布。契約測試全部通過，差異清單全部簽核後才可切換。

## 11. 效能驗收

同 CPU/RAM、同 client path、相同 request/response payload、相同併發、相同資料集、相同 durability；記錄 Azure region/network RTT、SDK retry、OS/SSD、.NET runtime。測原版 Azure 與 V2 SQLite，另測 V2 cache off/on；warmup 後至少 3 次、報 median 與 P99，不排除錯誤。API 與 storage microbenchmark 分開。候選負載：1萬/100萬/1000萬 rows；1/10/100KiB；1/10/100/1000 concurrency；讀/寫 100%、90:10、50:50；均勻與 Zipf hot keys、冷啟動、容量超限、24 小時 soak。報吞吐、latency、error rate、CPU、working set、GC、磁碟 IO/WAL。

建議初步 gate（須確認基準後正式鎖定）：熱快取 API throughput 不低於原版 95%，P99 不高於原版 110%；冷讀/寫入/Exists 在代表性工作負載吞吐超過原版且 P99 更低，爭取 2x；1KiB batch write 20K ops/s 與 SQLite indexed read 50K ops/s 僅伸展目標。零已確認交易遺失（FULL、受控 crash/power-fault 測試）、零 stale cache correctness failure、無 OOM/無持續記憶體成長；記憶體在 512MiB 目標主機依實際可用預算驗收。若任一代表性場景退化，提交差異與瓶頸，不得挑選跑分宣稱全面超越。

## 12. 施工階段與交付物

| 階段 | 施工內容 | 完成條件 |
|---|---|---|
| P0 | 固定原版契約、測試環境、golden fixtures | 完整 API matrix 與未確認清單 |
| P1 | .NET 10、保留 DTO/Controller/簽章、儲存介面 | legacy 測試可跑，無公開契約變更 |
| P2 | SQLite schema、CRUD、讀取池、WAL、writer | CRUD/交易/故障測試通過 |
| P3 | bounded cache、一致性、clear、single-flight | 併發與容量測試通過 |
| P4 | 遷移工具、備份、metrics、安全設定 | 乾跑、還原及 E2E 通過 |
| P5 | benchmark、soak、deployment、rollback 演練 | 全部硬性 gate 與差異簽核 |

交付：完整 Ariri source/solution、Ariri 執行檔（Windows 為 Ariri.exe）、README、appsettings 範本、API compatibility matrix、golden fixtures、測試報告、benchmark raw data、migration/restore 工具、Windows/Linux build artifacts、部署與 rollback 手冊。Coding Agent 必須先 P0，再逐階段實作；不能因測試失敗而修改 golden expected values，除非使用者批准差異。每階段輸出改動、測試、未解決問題。禁止自行提交正式站或更動既有 API 契約。

## 13. 參考文件

- 原始專案：https://github.com/donma/Tatakosan/tree/416c7c8c97ec8227a3686c60bfcd02488f890624
- SQLite WAL：https://sqlite.org/wal.html
- SQLite PRAGMA：https://sqlite.org/pragma.html
- SQLite WITHOUT ROWID：https://sqlite.org/withoutrowid.html
- SQLite Backup：https://sqlite.org/backup.html
- Microsoft.Data.Sqlite async limitations：https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/async

以上 SQLite 設定與架構為候選施工選擇，非已執行或測得的結果。未修改 GitHub 原始碼。
