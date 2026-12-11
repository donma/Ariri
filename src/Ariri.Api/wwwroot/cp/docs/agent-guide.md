# Ariri — 開發者整合指南

> 目標讀者：要串接 Ariri 的程式或 AI agent。
> 本文件可從 `/cp/docs` 複製或下載。
>
> **核心事實**
> 1. 對外只有 9 條 API（`/api/Op`、`/api/Qu`），與 Tatakosan 原版**逐位元組相同**。
> 2. 認證只有一種：**MD5 簽章**。沒有 OAuth、沒有 API key、沒有 token。
> 3. 資料庫是唯一真實來源；記憶體快取只是鏡像。

---

## 1. 環境

| 項目 | 值 |
|---|---|
| Base URL | `http://<host>:<port>`（預設由 `ASPNETCORE_URLS` 決定） |
| 內容型別 | `application/json; charset=utf-8` |
| 字元編碼 | UTF-8 |
| 回應欄位命名 | **PascalCase**（例如 `Content`、`Sign`、`Code`） |
| HTTP 狀態碼 | 幾乎永遠是 **200**，錯誤資訊在 body 的 `Code` / `Status` |

> 重要：這個 API 不走 REST 慣例。**驗證失敗也是 HTTP 200**，必須看 body 的 `Code`。

---

## 2. API 總表

| Method | Route | Request | 成功時 Content |
|---|---|---|---|
| GET | `/api/Op` | — | 純文字 `HELLO, I am Tatakosan Opetator,{count}` |
| GET | `/api/Op/ClearPool?token=…` | query | 純文字；token 錯誤時 `Token is Error` |
| POST | `/api/Op/Update` | Id, Data, Ext1, Ext2, Ext3, Group, Table, Sign | `Id.ToUpper()` |
| POST | `/api/Op/Delete` | Table, Group, Id, Sign | `Id.ToUpper()` |
| POST | `/api/Op/CreateTable` | Table, Sign | `Table.ToLower()` |
| GET | `/api/Qu` | — | 純文字 `HELLO, I am Tatakosan Query,{count}` |
| POST | `/api/Qu/IsTableExisted` | Table, Sign | `bool` |
| POST | `/api/Qu/GetFullData` | Table, Group, Id, Sign | `ResponseDataInfo` 或 `null` |
| POST | `/api/Qu/IsDataExist` | Table, Group, Id, Sign | `ResponseDataExist` |

---

## 3. 簽章演算法（必讀）

```
Sign = lowercase_hex( MD5( UTF8( payload + SignatureSalt ) ) )
```

- `SignatureSalt` 預設 `no2don`。
- `payload` 依端點而異：

| 端點 | payload |
|---|---|
| Update / Delete / GetFullData / IsDataExist | `Table + Group + Id + "," + HashToken` |
| CreateTable / IsTableExisted | `Table + "," + HashToken` |

- `HashToken` 預設 `TATAKOSAN`。
- 比較為 **ordinal（區分大小寫）**。
- C# 的 `null` 串接視為空字串，所以缺欄位時相當於空字串參與計算。

### 3.1 驗證順序（與原版一致，不可假設）

| 端點 | 順序 |
|---|---|
| Update | 必填檢查 → **Sign 驗證（用原始 Table，尚未套用 `maindata`）** → 若 Table 為空才改用 `maindata` |
| Delete | 必填檢查 → Sign 驗證（Table 不可為空，空值直接回 400） |
| CreateTable / IsTableExisted | 必填檢查 → Sign 驗證 |
| GetFullData / IsDataExist | **Table 為空先改用 `maindata`** → 必填檢查 → Sign 驗證 |

> `Update` 的簽章必須用**你送出的原始 Table 值**算。若你送 `Table: ""`，簽章要用空字串算，不能先用 `maindata` 算好再送。

### 3.2 回應簽章

回應的 `Sign` = `MD5( content 的序列化字串 + SignatureSalt )`：

| 端點 | 簽什麼 |
|---|---|
| Update / Delete | `MD5(Id.ToUpper())` |
| CreateTable | `MD5(Table.ToLower())` |
| IsTableExisted | `MD5("\"True\"")` 或 `MD5("\"False\"")` —— **帶引號的字串**，不是 JSON boolean |
| GetFullData / IsDataExist | `MD5(Newtonsoft.Json 序列化的 Content)`；無資料時為 `MD5("null")` |

> 驗證回應時，`GetFullData` 的序列化必須與 Newtonsoft 一致：**不插空白**、屬性順序為 `Id, Data, Ext1, Ext2, Ext3, Group`。

---

## 4. 錯誤碼

全部為 HTTP 200，要看 body：

| Code | Status | Message | 情境 |
|---|---|---|---|
| `200` | SUCCESS | null | 成功 |
| `400` | ERROR | `Group , Id or Data null` | Update/Delete 必填缺失 |
| `400` | ERROR | `TableName null` | CreateTable/IsTableExisted 缺 Table |
| `400` | ERROR | `Group or Id  null` | GetFullData/IsDataExist 缺 Id/Group（**注意是兩個空格**） |
| `403` | ERROR | `Not Auth` | 簽章不符 |
| `500` | ERROR | 例外訊息 | 資料表不存在等 |

> 這些字串**逐字元**都是契約的一部分。若你的程式用字串比對判斷錯誤，請照上表原文比對（含空格數量）。

---

## 5. 範例

### cURL

```bash
TABLE=maindata
GROUP=g1
ID=abc
HASH=TATAKOSAN
SALT=no2don

SIGN=$(printf '%s' "${TABLE}${GROUP}${ID},${HASH}${SALT}" | md5sum | cut -d' ' -f1)

curl -s http://localhost:5080/api/Op/Update \
  -H 'Content-Type: application/json' \
  -d "{\"Id\":\"${ID}\",\"Data\":\"hello\",\"Group\":\"${GROUP}\",\"Table\":\"${TABLE}\",\"Sign\":\"${SIGN}\"}"
```

### Python

```python
import hashlib, json, urllib.request

BASE = "http://localhost:5080"
HASH_TOKEN = "TATAKOSAN"
SALT = "no2don"

def sign(payload: str) -> str:
    return hashlib.md5((payload + SALT).encode("utf-8")).hexdigest()

def post(path: str, body: dict) -> dict:
    data = json.dumps(body, ensure_ascii=False).encode("utf-8")
    req = urllib.request.Request(
        BASE + path, data=data,
        headers={"Content-Type": "application/json; charset=utf-8"})
    with urllib.request.urlopen(req) as response:
        return json.loads(response.read().decode("utf-8"))

table, group, key = "maindata", "g1", "abc"

post("/api/Op/Update", {
    "Table": table, "Group": group, "Id": key, "Data": "hello",
    "Sign": sign(f"{table}{group}{key},{HASH_TOKEN}"),
})

result = post("/api/Qu/GetFullData", {
    "Table": table, "Group": group, "Id": key,
    "Sign": sign(f"{table}{group}{key},{HASH_TOKEN}"),
})

# 檢查結果
if result["Code"] != "200":
    raise RuntimeError(f"{result['Code']} {result['Message']}")
print(result["Content"]["Data"])
```

### JavaScript（Node 18+）

```javascript
import { createHash } from 'node:crypto';

const BASE = 'http://localhost:5080';
const HASH_TOKEN = 'TATAKOSAN';
const SALT = 'no2don';

const sign = (payload) => createHash('md5').update(payload + SALT, 'utf8').digest('hex');

async function post(path, body) {
  const response = await fetch(BASE + path, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json; charset=utf-8' },
    body: JSON.stringify(body),
  });
  return response.json();
}

const [table, group, id] = ['maindata', 'g1', 'abc'];

await post('/api/Op/Update', {
  Table: table, Group: group, Id: id, Data: 'hello',
  Sign: sign(`${table}${group}${id},${HASH_TOKEN}`),
});
```

---

## 6. 資料模型

```sql
kv_tables(
  table_name TEXT COLLATE BINARY PRIMARY KEY,
  created_at INTEGER
)

kv_data(
  table_name TEXT, group_key TEXT, id TEXT,
  data TEXT, ext1 TEXT, ext2 TEXT, ext3 TEXT,
  updated_at INTEGER,
  PRIMARY KEY(table_name, group_key, id)
)
```

- 主鍵是 `(table_name, group_key, id)` 複合鍵。
- 比較是 **ordinal（BINARY）**，也就是**區分大小寫**。`Group: "A"` 與 `"a"` 是不同資料。
- `data` 不可為空字串。
- `ext1`~`ext3` 可為 `null`。
- 沒有「刪除資料表」的 API，也不支援 DROP TABLE。

### Table 名稱規則

- `Table` 一律轉小寫（culture-sensitive `ToLower()`）。
- 空白 `Table` 在 Update / GetFullData / IsDataExist 會自動變成 `maindata`。
- `CreateTable` 與 `Delete` 不接受空白 Table。

---

## 7. 一致性與效能

| 主題 | 行為 |
|---|---|
| 寫入 | 單一 writer queue → SQLite COMMIT → 更新快取 → 回應。**收到 200 即代表已持久化** |
| 讀取 | 先查記憶體快取（命中即回），未命中再讀 SQLite 並回填 |
| 快取 | 只是鏡像，不是真實來源。`ClearPool` 清空快取不影響資料 |
| 多程序 | 不支援。同一資料庫只能有一個 Ariri 程序（`ariri.lock`） |
| 交易 | 單筆操作。批次由 writer 自動合併，但沒有跨 key 的交易 API |

**並行建議**：實測 8–32 條並行連線可達最佳吞吐（最高約 37,000 rps 混合讀寫）。再往上會被 writer queue 自然節流，不會出錯，只是不會更快。

---

## 8. 常見整合情境

**批次匯入**

```python
for record in records:
    result = post("/api/Op/Update", {
        "Table": table,
        "Group": record["group"],
        "Id": record["id"],
        "Data": record["data"],
        "Ext1": record.get("ext1"),
        "Sign": sign(f"{table}{record['group']}{record['id']},{HASH_TOKEN}"),
    })
    if result["Code"] != "200":
        print("failed:", record["id"], result["Message"])
```

> `Table` 不存在時 Update 會回 `Code: 500`。先用 `CreateTable` 建表，或確認 `IsTableExisted` 為 true。

**讀取後驗證回應簽章**

```python
import json

content = result["Content"]
serialized = json.dumps(content, ensure_ascii=False, separators=(",", ":"))
expected = sign(serialized)
assert result["Sign"] == expected, "response signature mismatch"
```

> 若 `Content` 為 `null`，序列化字串就是 `null`（四個字元）。

**冪等寫入**

Update 本身就是 upsert（存在則覆寫）。要避免重複匯入造成的覆寫，請自己在 Id 設計上去重，API 不提供條件寫入。

---

## 9. 與 Tatakosan 的相容性

本服務的 9 條 API 與 [donma/Tatakosan](https://github.com/donma/Tatakosan) commit `416c7c8c` **逐位元組相同**，由 19 個 golden-master 差分測試持續守護。既有 client 只要把 Base URL 換掉即可，**不需要改任何程式碼**。

已知且刻意保留的差異只有兩類：

1. **缺表時的錯誤訊息文字**：原版回 Azure StorageException 的文字，Amazon 回 SQLite 的文字。Level 都是 `500 / ERROR`。
2. **`IsInCache` 的數值**：反映各自引擎的真實快取狀態，不承諾與原版相同。

其餘路由、方法、DTO、驗證順序、錯誤字串、簽章演算法、回應欄位順序皆完全一致。
