# Ariri DataStore

以 **.NET 10 + SQLite** 打造的單機持久化 Key-Value Server，內建記憶體快取、Web 控制台，以及從 Azure Table Storage 遷移的工具。

對外的 9 條 API 與 [donma/Tatakosan](https://github.com/donma/Tatakosan) commit [`416c7c8c`](https://github.com/donma/Tatakosan/commit/416c7c8c) 相容：路由、請求／回應格式、簽章演算法、驗證順序與錯誤字串都納入差分測試。既有 Tatakosan client 通常**只需更換 Base URL**，不必修改簽章或資料存取程式。

> **Ariri 適合什麼場景？** 單機、單一服務程序、以複合鍵 `(Table, Group, Id)` 存取字串資料的應用。它不是分散式資料庫、通用 SQL 資料庫或多節點快取；也不提供跨 key 交易、條件式寫入與水平擴充。

## 目錄

- [名字的由來：阿美語的「穀倉」](#名字的由來阿美語的穀倉)
- [特色](#特色)
- [快速開始](#快速開始)
- [客戶端 API 相容介面](#客戶端-api-相容介面)
- [Web 控制台](#web-控制台)
- [資料模型與行為](#資料模型與行為)
- [架構與一致性](#架構與一致性)
- [設定](#設定)
- [發佈與部署](#發佈與部署)
- [遷移、備份與還原](#遷移備份與還原)
- [測試與效能](#測試與效能)
- [安全與上線檢查](#安全與上線檢查)
- [專案結構](#專案結構)
- [文件索引](#文件索引)

## 名字的由來：阿美語的「穀倉」

阿美語詞幹 **`'ariri`** 的意思是 **「穀倉」**，也就是儲藏、保管和取用糧食的地方；不同辭典亦收錄「倉庫」或「寶庫」等釋義。開頭的撇號是族語書寫符號的一部分，專案程式碼與一般英文名稱則簡寫為 **Ariri**，不作為發音標記。

這個名字的概念很適合一個資料儲存服務：

- **保存重要的收成**：以 SQLite 持久化資料，成功回應前完成寫入提交流程。
- **有序地分門別類**：以 `Table / Group / Id` 定位資料。
- **需要時可靠取出**：以唯讀連線池與記憶體快取加速查詢；快取只是鏡像，資料庫才是事實來源。

詞義來源：

- [阿美語萌典：'ariri](https://new-amis.moedict.tw/terms/'ariri) — 彙整蔡中涵、吳明義、方敏英等辭典；吳明義辭典的例句為「阿美族用穀倉儲存稻穀和小米」。
- [原住民族語言研究發展基金會：千詞表參考資料（數字計量 3）](http://ilrdc.tw/research/athousand/pdf/lan1_3.pdf) — 於農耕類收錄 `ariri：穀倉`。

以上以「穀倉」作為產品意象，不額外延伸為特定的文化典故。

## 特色

### 既有 client 可以平順切換

- 保留 Tatakosan 的 `/api/Op` 與 `/api/Qu` 共 **9 條路由**。
- 保留 PascalCase DTO、欄位順序、MD5 簽章、`maindata` 預設表與 culture-sensitive `ToLower()`／`ToUpper()`。
- 保留容易忽略的原始行為，例如錯誤文字中的空格與純文字招呼語。
- 以未修改的原版 controller／model 作為 golden master，逐位元組比較回應。
- 執行期可更換簽章資料，並以重疊窗口讓新舊 client 分批切換。

### 輕量、可持久化，不要求雲端服務

- 執行 API 只需要 .NET 10 ASP.NET Core Runtime 與本機 SQLite 檔案。
- 正式服務不依賴 Azure；只有匯入舊 Azure Table 資料時才需要遷移工具與 Azure SDK。
- SQLite WAL、`synchronous=FULL`、有界寫入佇列、reader pool 與 L1 快取。
- 預設不會因為資料庫路徑打錯就暗自開一個空庫對外服務。
- Windows 與 Linux 都可採用 framework-dependent 模式發佈。

### 內建可直接使用的控制台

- 多資料表搜尋、排序、釘選、筆數顯示與選取記憶。
- 單筆資料 CRUD、Group／Id 前綴篩選、分頁與 JSON 編輯。
- 快取檢視、單筆或整表失效，以及真實 API 測試器。
- 簽章資料顯示、輪替、管理稽核與客戶端開發者文件。
- 深色／淺色主題與響應式版面；Monaco CDN 無法使用時會降級成 textarea。

## 快速開始

### 需求

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)：建置原始碼與執行測試。
- 部署已發佈的 framework-dependent 應用程式時，只需要 **ASP.NET Core 10 Runtime**。
- 不需要 SQL Server、PostgreSQL、Redis、Docker 或 Azure 帳號。

### 從原始碼啟動

```bash
git clone https://github.com/donma/Ariri.git
cd Ariri
dotnet restore Ariri.slnx
dotnet build Ariri.slnx

cd src/Ariri.Api
dotnet run
```

`dotnet run` 的開發 launch profile 預設提供：

| 位址 | 用途 |
|---|---|
| `http://localhost:5000/` | ARIRI DATASTORE 首頁 |
| `http://localhost:5000/cp/` | 管理控制台 |
| `https://localhost:5001/` | 開發用 HTTPS 位址（首次可能需要信任開發憑證） |

若要在 HTTP 5000 以外的本機連接埠啟動：

```bash
ASPNETCORE_URLS=http://127.0.0.1:5080 dotnet run --project src/Ariri.Api
```

Windows PowerShell 的對應寫法：

```powershell
$env:ASPNETCORE_URLS = "http://127.0.0.1:5080"
dotnet run --project src/Ariri.Api
```

> 開發環境會允許建立 `src/Ariri.Api/data/ariri.db`。正式設定的 `Storage:CreateIfMissing` 預設為 `false`，首次全新部署時必須明確開啟，或先建立／匯入資料庫。相對路徑以**啟動時工作目錄**為準；正式部署建議使用絕對路徑。

### 初始化控制台

1. 開啟 `http://localhost:5000/cp/`。
2. 使用預設帳號 **`admin` / `root`** 登入。
3. 系統會強制設定新密碼，至少 **8 個字元**。
4. 正式上線前到「簽章設定」更換 `HashToken`、`Signature Salt` 與 `ClearToken` 的公開樣板值。

> **不要以 `admin / root` 對外開放。** 預設設定是為了首次啟動與本機測試；啟動記錄在秘密資料仍為公開樣板時會印出警告。既有 Tatakosan client 若要無修改切換，應先填入它原本使用的秘密值，再規劃輪替到新值。

## 客戶端 API 相容介面

### 9 條路由

| Method | Route | 用途 |
|---|---|---|
| GET | `/api/Op` | 寫入端純文字招呼語與目前快取數量 |
| GET | `/api/Op/ClearPool?token=…` | 清空全部 L1 快取，不刪除資料庫資料 |
| POST | `/api/Op/Update` | 新增或覆寫一筆資料（upsert） |
| POST | `/api/Op/Delete` | 刪除一筆資料；不存在時仍維持原版成功行為 |
| POST | `/api/Op/CreateTable` | 建立邏輯資料表，重複呼叫為 idempotent |
| GET | `/api/Qu` | 查詢端純文字招呼語與目前快取數量 |
| POST | `/api/Qu/IsTableExisted` | 檢查邏輯資料表是否存在 |
| POST | `/api/Qu/GetFullData` | 以 cache-through 路徑讀取完整資料與 `Ext1`～`Ext3` |
| POST | `/api/Qu/IsDataExist` | 分別回報 `IsInCache` 與 `IsInStorage` |

POST 請求使用 `application/json; charset=utf-8`，回應欄位為 **PascalCase**。`Content-Type`、model binding、HTTP 404／405 與自動 400 的細節均比照原版；這個 API **不遵循一般 REST 錯誤慣例**：許多操作錯誤仍以 HTTP 200 回傳，client 必須檢查 body 中的 `Code` 與 `Status`。

### 簽章

```text
Sign = lowercase_hex(MD5(UTF8(payload + SignatureSalt)))
```

| 端點 | `payload` |
|---|---|
| Update、Delete、GetFullData、IsDataExist | `Table + Group + Id + "," + HashToken` |
| CreateTable、IsTableExisted | `Table + "," + HashToken` |

其中 `HashToken` 參與簽章內容，`SignatureSalt` 接在 payload 後面；`ClearToken` 只用於 `ClearPool?token=…`。三者的預設樣板分別為 `TATAKOSAN`、`no2don`、`token`，正式服務務必更換。

### 範例：建立資料表、寫入、讀取

以下使用 **Python 標準函式庫**，不需要額外套件。請把三個常數改為伺服器目前的設定；不要把正式秘密值提交到程式碼儲存庫。

```python
import hashlib
import json
import urllib.request

BASE = "http://127.0.0.1:5000"
HASH_TOKEN = "TATAKOSAN"
SIGNATURE_SALT = "no2don"


def sign(payload):
    return hashlib.md5((payload + SIGNATURE_SALT).encode("utf-8")).hexdigest()


def post(path, body):
    request = urllib.request.Request(
        BASE + path,
        data=json.dumps(body, ensure_ascii=False).encode("utf-8"),
        headers={"Content-Type": "application/json; charset=utf-8"},
    )
    with urllib.request.urlopen(request) as response:
        result = json.loads(response.read().decode("utf-8"))


    if result["Code"] != "200":
        raise RuntimeError(f"{result['Code']} {result['Status']}: {result['Message']}")
    return result


table, group, key = "maindata", "example", "hello"
table_sign = sign(f"{table},{HASH_TOKEN}")
data_sign = sign(f"{table}{group}{key},{HASH_TOKEN}")

post("/api/Op/CreateTable", {"Table": table, "Sign": table_sign})

post("/api/Op/Update", {
    "Table": table,
    "Group": group,
    "Id": key,
    "Data": "Hello, Ariri!",
    "Ext1": "readme",
    "Sign": data_sign,
})

result = post("/api/Qu/GetFullData", {
    "Table": table,
    "Group": group,
    "Id": key,
    "Sign": data_sign,
})
print(result["Content"]["Data"])  # Hello, Ariri!
```

### 回應簽章與錯誤

常見回應 envelope：

```json
{
  "Status": "SUCCESS",
  "Code": "200",
  "Message": null,
  "TimeStamp": null,
  "Content": { "Id": "hello", "Data": "Hello, Ariri!", "Ext1": "readme", "Ext2": null, "Ext3": null, "Group": "example" },
  "Sign": "..."
}
```

| `Code` | 常見原因或 `Message` |
|---|---|
| `200` | 成功，`Status` 為 `SUCCESS` |
| `400` | 必填欄位缺失，例如 `Group , Id or Data null`、`TableName null`、`Group or Id  null` |
| `403` | `Not Auth`，簽章驗證失敗 |
| `500` | 儲存錯誤，例如資料表不存在；`Status` 為 `ERROR` |

> 錯誤字串是契約的一部分，請不要在相容 client 中自行翻譯、正規化空白後再比對。回應的 `Sign` 依端點對 ID、表名或 Newtonsoft.Json 序列化的 Content 簽章；`IsTableExisted` 簽的是含引號的 `"True"`／`"False"`。完整的驗證順序、序列化規則和 cURL／JavaScript 範例，見控制台「文件」或 [`src/Ariri.Api/wwwroot/cp/docs/agent-guide.md`](src/Ariri.Api/wwwroot/cp/docs/agent-guide.md)。

### 相容範圍不是「所有雲端行為都相同」

以下是有記錄的必要差異，不應誤認為未受影響的相容保證：

- 缺少資料表時，錯誤等級維持一致，但底層提供者由 Azure exception 改為 SQLite 對應訊息。
- `IsInCache` 與招呼語中的快取數量反映 Ariri 的實際狀態，不必與 Azure 版同值。
- `IsTableExisted` 改為唯讀檢查，不再建立／刪除原版的 `donma_system_use` 探測鍵，避免碰到真實資料。
- 品牌改為 **ARIRI DATASTORE**，但客戶端 API 的 `HELLO, I am Tatakosan ...` 純文字刻意保留。
- Swagger UI 已移除；提供的是內容集中的 Markdown 與 OpenAPI JSON。

詳見[已知差異](docs/KNOWN-DIFFERENCES.md)與[相容性矩陣](docs/COMPATIBILITY-MATRIX.md)。

## Web 控制台

入口是 **`/cp/`**（`/cp` 會重新導向到 `/cp/`），首頁刻意不放控制台連結。

| 頁面 | 功能 |
|---|---|
| 資料 | 資料表搜尋、依名稱／筆數／建立時間排序、釘選、筆數徽章；從側欄建表。資料分頁、Group／Id 前綴篩選、單筆新增／編輯／刪除 |
| 快取 | 檢視 Table、Group、Id、資料長度、估算大小、閒置時間與剩餘 TTL；單筆失效或清除指定資料表的快取 |
| 簽章設定 | 三個秘密值預設遮蔽，以 👁 依欄位顯示，30 秒後或離開頁面重新遮蔽；可複製、輪替、設定重疊秒數與立即結束重疊 |
| API 測試 | 依認證方式列出客戶端與控制台端點，顯示對應欄位與讀寫屬性；向目前伺服器送出真實請求，並產生 cURL |
| 稽核 | 查詢管理操作的操作者、時間、動作、資料表／Group／Id、結果、IP 與必要的中繼資訊 |
| 文件 | 客戶端 9 條 API 的串接指南、OpenAPI JSON，支援複製或下載 |

重要設計：

- 資料寫入使用與正式 API 相同的 storage engine／writer queue，**不直接下 ad-hoc SQL 寫資料**。
- 不提供控制台 DROP TABLE；快取不能獨立寫入，避免與 SQLite 分叉。
- 「資料」頁的單筆讀取直接檢查 SQLite，適合確認持久化內容；**走 L1 快取與 miss 回填的是客戶端 `GetFullData`**。
- 客戶端 MD5 簽章可由已登入伺服器代為計算，API 測試器不必先讓 JavaScript 取得原始秘密值。
- 「文件」頁只描述客戶端使用的 9 條 API；`/api/cp/*` 是控制台本身的內部委託介面，不屬於公開開發者文件。
- Monaco 與字型／圖示等 CDN 資源是漸進增強，離線時核心 CRUD 仍可使用文字編輯器。

> 測試器的 cURL 區塊是用來顯示與複製請求的範例，**不是由瀏覽器執行 shell 指令**。控制台 API 需要 session cookie 與 CSRF header；沒有提供管理用 API token。

## 資料模型與行為

主要資料表：

```sql
kv_tables(
  table_name TEXT COLLATE BINARY PRIMARY KEY,
  created_at INTEGER
)

kv_data(
  table_name TEXT,
  group_key  TEXT,
  id         TEXT,
  data       TEXT,
  ext1       TEXT,
  ext2       TEXT,
  ext3       TEXT,
  updated_at INTEGER,
  PRIMARY KEY(table_name, group_key, id)
)
```

- `Table`：邏輯命名空間，同一 SQLite 檔中可以有很多個邏輯資料表；名稱依相容規則轉小寫。
- `Group`：資料表內的分群，不會自動建立另外一個 SQLite database。
- `Id`：群組中的 key，`(Table, Group, Id)` 共同構成唯一鍵。
- `Data`：必填的字串；可以是純文字、JSON 或其他字串內容，伺服器不會把它當成關聯式欄位展開。
- `Ext1`～`Ext3`：可選字串中繼資料。
- 鍵值比較為 **ordinal／BINARY，區分大小寫**。`Table` 與回應 `Id` 的大小寫轉換則依相容要求使用 culture-sensitive API。
- `Update` 是 upsert；`Delete`、`CreateTable` 為單筆操作。沒有批次交易 API、條件式更新或跨 key 原子交易。
- Update／GetFullData／IsDataExist 的空白 `Table` 會在特定驗證階段 fallback 到 `maindata`；Delete 與 CreateTable 不同，請以串接指南為準。

## 架構與一致性

```mermaid
flowchart LR
    C[Tatakosan 相容 client] --> API[ASP.NET Core API]
    CP[管理員瀏覽器] --> API
    API -->|讀取| L1[L1 記憶體快取]
    API -->|寫入| Q[單一有界 Writer Queue]
    L1 -->|miss / read-through| RP[Reader Pool]
    Q --> WT[專用 Writer Thread\n批次 + SAVEPOINT + COMMIT]
    WT --> DB[(SQLite WAL)]
    RP --> DB
    WT -->|COMMIT 後發布新值或失效| L1
    CP -->|檢視或失效快取| L1
```

### 寫入路徑

1. 請求進入有界 Channel，容量與位元組數都有上限，不會無限堆高記憶體。
2. 專用 writer thread 透過單一 writer connection 合併批次；預設批次上限 256 筆／4 MiB／2 ms。
3. 個別操作透過 SAVEPOINT 隔離錯誤；整批交易提交成功才回覆成功。
4. 提交後發布快取更新或失效，再 ACK 對應請求。收到成功回應的資料已進入持久化流程，不會先回成功再慢慢寫。
5. 優雅關閉時嘗試排空 writer queue；超過既定 drain 時限的工作不可以假裝成功。

### 讀取與快取路徑

- `GetFullData` 採 cache-through：快取命中直接回傳；miss 才到 SQLite 讀取並回填。
- L1 使用 striped locks、每 stripe generation 與 single-flight，避免同一熱 key 同時重複查庫，也避免較舊的 miss 回填覆蓋新寫入。
- 預設滑動 TTL 為 30 分鐘、記憶體上限 64 MiB、單筆上限 64 KiB，水位為 90%／75%，實際以 `Cache` 設定為準。
- `ClearPool`、單筆失效與整表失效只清鏡像，不修改 SQLite 中的資料。
- 管理台「單筆資料」直接讀 SQLite，看到 `isCached: false` 不代表資料不存在；下一次客戶端 `GetFullData` 可將它重新帶入快取。

### 部署邊界

**一個 SQLite 資料庫只能由一個 Ariri 程序操作。** 同目錄的 `ariri.lock` 是部署保護，不是分散式鎖。請用本機 SSD，不要把 WAL 資料庫放在一般的 SMB／NFS 網路磁碟，也不要讓多台主機同時掛載共用。

如果要多台服務器、故障自動轉移或多個資料庫檔案統一管理，需要額外的架構設計與實作；目前控制台的「多資料表」不代表多 `.db` 檔案管理。

## 設定

ASP.NET Core 支援 `appsettings.json` 與雙底線環境變數，例如 `Storage:Path` 對應 `Storage__Path`。

### 常用設定

| 設定 | 預設 | 說明 |
|---|---|---|
| `ASPNETCORE_URLS` | launch profile 為 5000／5001 | 對外監聽位址 |
| `Storage:Path` | `data/ariri.db` | SQLite 檔案路徑；正式環境建議絕對路徑 |
| `Storage:CreateIfMissing` | `false`（Development 為 `true`） | 是否允許建立全新資料庫，首次空庫部署需明確啟用 |
| `Storage:ReaderCount` | `4` | 讀取連線數 |
| `Storage:Durability` | `FULL` | `FULL` 或 `NORMAL`；`NORMAL` 是明確的耐久性折衷，不支援 `OFF` |
| `Storage:QuickCheckOnStartup` | `true` | 啟動時執行 SQLite `quick_check` |
| `Storage:SingleProcessLock` | `true` | 防止同機第二個程序誤用同一資料庫 |
| `Writer:QueueCapacity` | `4096` | 寫入佇列容量 |
| `Writer:QueueMaxBytes` | `33554432` | 佇列位元組上限，32 MiB |
| `Writer:BatchMaxCount` | `256` | 批次最大筆數 |
| `Writer:BatchMaxBytes` | `4194304` | 批次最大位元組數，4 MiB |
| `Writer:BatchMaxDelayMs` | `2` | 批次等待上限 |
| `Writer:ShutdownDrainSeconds` | `30` | 優雅關閉的 writer drain 目標秒數 |
| `Cache:Enabled` | `true` | 是否使用 L1 快取 |
| `Cache:MaxMemoryMiB` | `64` | 快取總容量上限 |
| `Cache:MaxEntryKiB` | `64` | 可放入快取的單筆大小上限 |
| `Cache:SlidingExpirationSeconds` | `1800` | 滑動 TTL，30 分鐘 |
| `Cache:HighWatermarkPercent` / `LowWatermarkPercent` | `90` / `75` | 快取回收水位 |
| `Cache:NegativeCacheSeconds` | `0` | 不存在結果的快取秒數，0 表示停用 |
| `Legacy:Culture` | 未設定時啟動流程使用 `zh-TW` | 相容的大小寫轉換文化，應與舊站一致 |
| `Legacy:UseHttpsRedirection` | `false` | 若應用程式自己終止 HTTPS 才考慮開啟；proxy 終止 TLS 時維持關閉 |
| `Legacy:MaxRequestBodyBytes` | `0` | 請求位元組上限，0 跟隨 framework 預設 |
| `Legacy:AdminSessionMinutes` | `120` | 控制台 idle session 逾時 |
| `Legacy:AdminMaxFailedAttempts` | `5` | 鎖定前的連續失敗次數 |
| `Legacy:AdminLockoutSeconds` | `300` | 登入鎖定秒數，5 分鐘 |
| `Legacy:SecretRotationOverlapSeconds` | `3600` | 控制台建議的秘密輪替重疊秒數 |
| `Metrics:Token` | 空 | metrics 保護秘密值；未設定時 metrics 路由回 404 |

### 初始簽章資料與輪替

`Legacy:HashToken`、`Legacy:ClearToken`、`Legacy:SignatureSalt` 用來提供**尚未在資料庫設定過值時的初始預設**，解析順序是：

```text
資料庫內的目前設定 → 組態／環境變數 → Tatakosan 相容樣板值
```

在控制台成功輪替後，新值與尚未到期的重疊設定會持久化到 SQLite，重啟不需重新調整環境變數。若想改回由環境變數控制，應先規劃如何清除／更新資料庫中的既有設定，避免兩個來源看似互相覆蓋。

輪替建議流程：

1. 先把初始值設成既有 client 真正使用的值。
2. 在控制台開啟重疊視窗，例如 3600 秒；0 表示立即廢止舊值。
3. 逐一把 client 更新到新的 `HashToken`／`SignatureSalt`，`ClearToken` 則更新管理端設定。
4. 觀察連線都正常後，按「立即關閉重疊」。
5. 確認舊值已無法通過驗證，並在部署／秘密管理系統保存新值。

輪替期間，驗證成功的請求會以**實際匹配到的同一組 salt** 簽署回應，讓尚未切換的舊 client 仍可驗證回應。

## 發佈與部署

### Framework-dependent 發佈

這種發佈機器需要 ASP.NET Core 10 Runtime，但檔案較小。

```bash
# Windows x64
dotnet publish src/Ariri.Api/Ariri.Api.csproj \
  -c Release -r win-x64 --self-contained false \
  -o artifacts/win-x64/ariri

# Linux x64
dotnet publish src/Ariri.Api/Ariri.Api.csproj \
  -c Release -r linux-x64 --self-contained false \
  -o artifacts/linux-x64/ariri

# 遷移／備份工具分開發佈；只有這一包需要 Azure SDK
dotnet publish src/Ariri.Migration/Ariri.Migration.csproj \
  -c Release -r linux-x64 --self-contained false \
  -o artifacts/linux-x64/tools
```

`artifacts/` 是本機建置產物，已由 `.gitignore` 排除，不承諾隨每次原始碼 commit 一併更新。發佈到正式機前請使用對應 commit 重新 publish，並設定 `ASPNETCORE_ENVIRONMENT=Production`。

### Windows 簡短範例

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Production"
$env:ASPNETCORE_URLS = "http://127.0.0.1:5080"
$env:Storage__Path = "D:\ariri-data\ariri.db"
$env:Storage__CreateIfMissing = "true"  # 只有首次建立空庫時使用
$env:Legacy__HashToken = "<目前 client 使用的 HashToken>"
$env:Legacy__SignatureSalt = "<目前 client 使用的 salt>"
$env:Legacy__ClearToken = "<新的私密 ClearToken>"
$env:Metrics__Token = "<選用：獨立的 metrics 秘密值>"
.\Ariri.exe
```

直接以 `Ariri.exe` 或 Linux 執行檔啟動時不會採用 Visual Studio 的 launch profile，請明確設定監聽位址、環境與資料路徑。Linux systemd、反向代理、TLS、排錯與匯入的完整步驟，見 **[手動部署手冊](docs/MANUAL-DEPLOY.md)**。

### 觀測指標

設定 `Metrics:Token` 後，可以：

```bash
curl http://127.0.0.1:5080/api/Ariri/metrics \
  -H "X-Ariri-Metrics-Token: <private-token>"
```

提供請求延遲、writer queue、WAL、快取與 .NET runtime 運作資訊。這是新增管理端點，不屬於 Tatakosan 的 9 條相容 API；未設定秘密值時回 404，秘密值不應出現在 URL 或 client 應用程式中。

## 遷移、備份與還原

### Azure Table → SQLite

```bash
dotnet run --project src/Ariri.Migration -- export \
  --connection-string "$AZURE_TABLE_CONNECTION_STRING" \
  --out data/ariri.db \
  --manifest data/manifest.tsv

dotnet run --project src/Ariri.Migration -- verify \
  --db data/ariri.db \
  --manifest data/manifest.tsv
```

`export` 以唯讀方式掃描來源、寫入一個新的 SQLite 檔；可選 `--prefix` 限定表名前綴。`verify` 檢查 `quick_check`、外鍵、孤兒資料、每表筆數，以及 manifest 中每一筆資料的 canonical hash。來源持續有寫入時，切換前必須停舊站寫入並重新做最終匯入與驗證，不能把一次線上匯出當成持續同步。

### 線上備份與還原演練

```bash
# 使用 SQLite backup API，產生包含已提交 WAL 的一致快照
dotnet run --project src/Ariri.Migration -- backup \
  --from data/ariri.db --to backups/ariri-$(date +%Y%m%d-%H%M%S).db

# 停掉目標 Ariri 後再還原到正式路徑
dotnet run --project src/Ariri.Migration -- restore \
  --from backups/ariri-backup.db --to data/ariri.db
```

請把第二行的 example 檔名替換成實際備份檔。**不要在 Ariri 停止前只複製一個 `.db` 檔就宣稱完成備份**：未合併的 WAL 可能含有最新已提交資料。備份也包含管理帳號雜湊與執行期簽章設定，必須與資料庫同等保護。

> 若切換後 SQLite 已經接受新寫入，不能直接切回 Azure 讓新資料消失。先停寫、反向同步切換後資料並核對，再回滾；詳見部署手冊。

## 測試與效能

### 建置與正確性測試

```bash
# 0 errors / 0 warnings 是提交前的目標
dotnet build Ariri.slnx

# 60 tests：正式 HTTP pipeline、相容契約、控制台認證／CRUD／秘密輪替等
dotnet test tests/Ariri.ContractTests/Ariri.ContractTests.csproj

# 22 tests：SQLite、writer、快取、單一熱 key、失效與併發一致性
dotnet test tests/Ariri.IntegrationTests/Ariri.IntegrationTests.csproj

# 19 tests：與未修改 Tatakosan reference host 做逐位元組差分
dotnet test tests/Ariri.DifferentialTests/Ariri.DifferentialTests.csproj
```

目前自動化正確性測試共 **101 個通過案例**。Reference 端以未修改原版程式碼編譯，僅將當時依賴的舊 Azure SDK 換成測試用 in-memory shim；請不要為了修正失敗而改動 golden master 的預期位元組。

### 負載測試

```bash
dotnet test tests/Ariri.LoadTests/Ariri.LoadTests.csproj
```

包含 64／128／256 並發、混合讀寫、寫入飽和、熱 key、Cold read、ClearPool 風暴與 60 秒 soak。這些測試會持續一段時間並輸出吞吐／延遲，不宜與其他吃 CPU、磁碟或大量記憶體的工作同時跑。

2026-12-11 的 Windows 實測中，90:10 混合讀寫在 64 並發達約 **37,065 rps / P99 15.97 ms**；負載 gate 為零錯誤、零遺失已 ACK 寫入、零 stale read，並觀察記憶體／thread 是否持續增長。這是特定機器與資料大小的單端結果，不是 SLA，也未宣稱已經完成與雲端原版的同機對照。完整環境、12 個案例與待辦項目見[效能驗證報告](docs/PERFORMANCE.md)。

## 安全與上線檢查

### 控制台提供的基本防護

- 首登強制改預設密碼；至少 8 字元，並拒絕常見的預設組合。
- 密碼以 **PBKDF2-HMAC-SHA256、210,000 iterations、每使用者獨立 16-byte salt** 儲存，採 constant-time 驗證。
- 連續 5 次失敗鎖定 5 分鐘。
- Session 是記憶體中的隨機 ID，cookie 為 `HttpOnly`、`SameSite=Strict`；應用程式重新啟動會使所有 session 失效。
- 所有變更請求需要此 session 專屬的 `X-Ariri-CSRF` header。
- 密碼改變會撤銷該使用者其他 session；稽核記錄不應包含 Data payload、原始秘密值。
- 查看秘密值是逐欄位、有稽核且回應 `no-store`；30 秒後自動遮蔽，並在離開頁面時清除前端暫存。

### 它們不是完整的安全邊界

- **MD5 + 共享秘密是為了相容舊 client 的協定，不是現代密碼學的訊息驗證方案。** 它不提供使用者身分、授權 scope、時間戳、防重放或細緻撤銷；知道 `HashToken` 和 salt 的人就能簽出合法寫入。
- 沒有首頁連結不是存取控制。請用 VPN、IP allowlist 或反向代理驗證保護 `/cp/` 和 `/api/cp/`。
- 正式對外請以 nginx／IIS／Caddy 等終止 TLS，限制管理路由與 metrics，設定 request body 上限與速率限制，並避免把秘密值放進 URL、截圖或日誌。
- API 的共享密鑰、控制台密碼、metrics token 應分別管理，不應共用同一字串。
- 伺服器沒有內建多使用者 RBAC、高可用、跨主機稽核複寫或遠端集中式秘密管理。
- 請限制 SQLite、`ariri.lock`、備份和匯出 manifest 的檔案權限，並且不要放在網站公開目錄。
- 遷移完成後不要把 Azure 連線字串留在 shell history、原始碼或儲存庫；`appsettings.*.Local.json` 已列入忽略規則，但仍建議用正式秘密管理機制。

### 忘記控制台密碼

目前沒有線上「忘記密碼」流程。可在受控維護窗口：

1. 停止 Ariri。
2. 備份資料庫。
3. 以受保護的管理指令清空 `ariri_admin_user` 管理帳號資料列（**不是清空業務資料表**）。
4. 重新啟動，讓啟動流程重建 `admin`／強制首次改密碼的帳號。
5. 立即登入設定強密碼。

這是帳號重建，不是解密或找回舊密碼；請不要讓未授權的人取得主機或 SQLite 管理權限。

## 專案結構

```text
Ariri/
├── Ariri.slnx
├── Directory.Build.props       # 共用編譯、nullable、分析器與 culture 設定
├── Directory.Packages.props    # 集中套件版本
├── src/
│   ├── Ariri.Api/              # Minimal hosting、9 條 API、控制台、metrics
│   │   └── wwwroot/cp/         # 無前端框架 SPA、樣式、Monaco 降級、開發者文件
│   ├── Ariri.Core/             # ValueKey、資料模型、storage contract、L1 快取、安全雜湊
│   ├── Ariri.Sqlite/           # schema migration、WAL bootstrap、reader pool、writer queue
│   └── Ariri.Migration/        # Azure 匯出、hash 驗證、SQLite 線上備份與還原
├── tests/
│   ├── Ariri.ContractTests/    # 60 個 HTTP／控制台契約測試
│   ├── Ariri.IntegrationTests/ # 22 個儲存與一致性測試
│   ├── Ariri.DifferentialTests/ # 19 個 golden-master 差分測試
│   ├── Ariri.LoadTests/        # 高併發正確性與效能 gate
│   └── Tatakosan.Reference/    # 未修改的上游 controller／model 與測試 shim
├── docs/                       # 部署、效能、相容性、已知差異與上游留檔
└── artifacts/                  # 本機 publish 輸出，不納入 Git
```

### 貢獻與開發時的守門項目

- 不要為了「比較像 REST」而調整舊 API 的狀態碼、留白、字串、欄位命名或 fallback 順序。
- 不要把 culture-sensitive `ToLower()`／`ToUpper()` 改成 invariant；相容性依賴部署文化。
- 不要把控制台的 camelCase formatter 套用到全域，否則會改壞舊 API 的 PascalCase bytes。
- 管理資料寫入要經過既有 storage engine／writer queue，快取不作為可獨立修改的事實來源。
- 新增差分行為時先更新相容性與已知差異文件；嚴格差分測試失敗時不得直接改 golden expected value。
- 不要提交 `data/`、`*.db*`、備份、秘密設定、bin/obj 或本機 artifacts。
- 控制台文件是給 client 開發者的，不應把 `/api/cp` 內部委託路徑混進公開串接指南。

## 文件索引

| 文件 | 用途 |
|---|---|
| [手動部署手冊](docs/MANUAL-DEPLOY.md) | Windows／Linux、systemd、TLS、匯入、煙霧測試、回滾與排錯 |
| [部署說明](docs/DEPLOYMENT.md) | 部署架構與原始規劃 |
| [相容性矩陣](docs/COMPATIBILITY-MATRIX.md) | 9 條路由、驗證、簽章與差異狀態 |
| [已知差異](docs/KNOWN-DIFFERENCES.md) | 刻意保留的安全／儲存差異與 golden-master 驗收方式 |
| [效能驗證報告](docs/PERFORMANCE.md) | 負載環境、實測數據、正確性 gate 與後續待辦 |
| [客戶端串接指南](src/Ariri.Api/wwwroot/cp/docs/agent-guide.md) | 簽章、序列化、錯誤文字、cURL／Python／Node 範例 |
| [OpenAPI JSON](src/Ariri.Api/wwwroot/cp/docs/openapi.json) | 只有客戶端 9 條 API 的機器可讀規格 |
| [原始實作規格](ariri-implementation-spec.md) | 設計背景、儲存規則、測試與效能目標 |

### 致謝與授權說明

- 相容基準與上游 reference code 來自 [donma/Tatakosan](https://github.com/donma/Tatakosan)。`tests/Tatakosan.Reference` 中的上游檔案保留原始標頭，僅 shim 是為了讓測試可在無 Azure 的環境執行。
- 族語詞義引用前述阿美語辭典與原住民族語言研究發展基金會資料。
- 本儲存庫目前未額外放置 LICENSE；上游亦未宣告 license。未明確授權不等於可任意再散布第三方程式碼，若要以其他授權公開發佈，應先確認相關權利。


> 「Ariri：把重要的資料好好收藏，需要時快速取出。」
