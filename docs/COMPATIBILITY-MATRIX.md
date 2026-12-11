# Ariri API Compatibility Matrix

對照基準：donma/Tatakosan `416c7c8c`（`webapi/OpController.cs`、`QueryController.cs`、`ExtUtil.cs`、`Startup.cs`）。
驗證方式：`tests/Ariri.DifferentialTests` 以未修改原版原始碼做 golden master，byte-identical request 對照；`tests/Ariri.ContractTests` 覆蓋 33 個契約案例。

狀態標記：✅ byte-identical｜🟡 語意一致（訊息文字不同，見 KNOWN-DIFFERENCES）｜🔵 如實反映新引擎狀態（規格允許）

## Routes（9/9）

| Method | Route | 原版回應 | Ariri | 狀態 |
|---|---|---|---|---|
| GET | /api/Op | `HELLO, I am Tatakosan Opetator,{count}` | 相同 | ✅ |
| GET | /api/Op/ClearPool?token=X | 正確 token: `HELLO, I am Tatakosan Opetator Clear Pool Already,{count}`；錯誤: `Token is Error` | 相同 | ✅ |
| POST | /api/Op/Update | ResponseBodyBasic\<string\> | 相同 | ✅ |
| POST | /api/Op/Delete | ResponseBodyBasic\<string\> | 相同 | ✅ |
| POST | /api/Op/CreateTable | ResponseBodyBasic\<string\> | 相同 | ✅ |
| GET | /api/Qu | `HELLO, I am Tatakosan Query,{count}` | 相同 | ✅ |
| POST | /api/Qu/IsTableExisted | ResponseBodyBasic\<bool\> | 相同 | ✅ |
| POST | /api/Qu/GetFullData | ResponseBodyBasic\<ResponseDataInfo\> | 相同 | ✅ |
| POST | /api/Qu/IsDataExist | ResponseBodyBasic\<ResponseDataExist\> | 相同 | ✅ |

## 驗證順序與錯誤訊息

| 案例 | 原版 | Ariri | 狀態 |
|---|---|---|---|
| Update 必填缺失（Id/Data/Group null/空） | 400 `Group , Id or Data null`（先於 Sign） | 相同 | ✅ |
| Update Sign 先於 maindata fallback | Sign 用 raw Table 驗證 | 相同 | ✅ |
| Delete 空 Table | 400（fallback 不可達） | 相同 | ✅ |
| CreateTable/IsTableExisted 缺 Table | 400 `TableName null` | 相同 | ✅ |
| GetFullData/IsDataExist 缺 Id/Group | 400 `Group or Id  null`（雙空格）；maindata fallback 先於 Sign | 相同 | ✅ |
| 錯誤/大小寫錯誤 Sign | 403 `Not Auth`（ordinal 比較） | 相同 | ✅ |
| 未建 Table 的 Update | 500/ERROR（Azure 文字） | 500/ERROR（SQLite 文字） | 🟡 |
| 未建 Table 的 IsDataExist | 500/ERROR | 500/ERROR | 🟡 |
| 未建 Table 的 IsTableExisted | 200/SUCCESS/Content=false+Message | 200/SUCCESS/Content=false+Message | 🟡 |
| 重複 CreateTable | 200 成功 | 200 成功（idempotent） | ✅ |
| 不存在 Delete | 200 成功 | 200 成功 | ✅ |
| GetFullData miss | 200/Content=null/Sign=MD5("null") | 相同 | ✅ |

## 簽章（Newtonsoft.Json 保留）

| 案例 | 狀態 |
|---|---|
| `MD5(UTF8(input+"no2don"))` 32 字小寫 hex | ✅ |
| Content 簽章：Id.ToUpper() / Table.ToLower()（culture-sensitive） | ✅ |
| IsTableExisted：`"True"`/`"False"` 帶引號字串（非 JSON boolean） | ✅ |
| GetFullData：Newtonsoft 物件序列化（屬性順序 Id,Data,Ext1,Ext2,Ext3,Group） | ✅ |
| Content=null 時 `null` 字面簽章 | ✅ |
| null 欄位保留、不轉整數 Code、TimeStamp 不填 | ✅ |

## HTTP 行為

| 案例 | 狀態 |
|---|---|
| 404（未知路由）、405（錯誤方法） | ✅ |
| malformed JSON / 空 body / 型別不符 → 自動 400 ProblemDetails | ✅（traceId 為隨機值） |
| content-type 不符（text/plain JSON body） | ✅ |
| 根頁面 `/` | ✅ |
| Swagger `/swagger`、OpenAPI 文件 | ❌ 已移除（刻意的變更，見下） |
| 控制台 `/cp/` 與 `/api/cp/*` | ➕ 新增，不屬於 legacy 契約 |

> 首頁品牌為 **ARIRI DataStore**（本專案刻意變更的 UI 品牌）。首頁內容不在 legacy 契約內；契約測試已改為驗證 Ariri 品牌且確認不含 Tatakosan 字樣。
>
> **Swagger 已完全移除**（`/swagger`、`/swagger/v1/swagger.json` 皆回 404，NSwag 套件與 `Directory.Packages.props` 中的版本宣告一併刪除，首頁也不再連結）。這是與規格 §15 的一項刻意偏離：本專案改以 `/cp/docs` 提供可複製、可下載的 Markdown 整合指南與 OpenAPI JSON。API 回應的純文字（`HELLO, I am Tatakosan Opetator,` 等）維持原字樣不變。
>
> 控制台 `/cp/` 是全新的管理介面，與 legacy 的 9 條路由完全隔離；所有管理寫入都經過同一個 writer queue，且 `/api/cp` 使用 camelCase JSON（legacy 仍為 PascalCase）。

## 快取與計數（新引擎如實回報）

| 案例 | 狀態 |
|---|---|
| IsInCache 反映真實 L1 狀態 | 🔵 |
| GET count 反映真實 L1 entry 數 | 🔵 |
| ClearPool 原子清空+epoch 遞增 | ✅（語意一致，數值 🔵） |

## 文化設定

| 案例 | 狀態 |
|---|---|
| Table ToLower() / Id ToUpper() 依部署文化 | ✅（`Legacy:Culture` 固定；預設 zh-TW） |
| Group/Id 大小寫保留原樣 | ✅ |
