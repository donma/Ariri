# Ariri — Known Differences from Tatakosan (golden master)

狀態：依規格 §10 建立之 golden master 對照結果。Reference 端為**未修改的** Tatakosan 原始碼（commit `416c7c8c`）編譯而成，僅以 in-memory shim 取代不可用的 Azure Storage SDK；Ariri 端為本專案。兩端收到 byte-identical 的 request，比較 response bytes。

## 已驗證完全一致（byte-level）

| 範疇 | 內容 |
|---|---|
| 路由 | 全部 9 條 routes、方法、404/405 行為、trailing path 處理 |
| GET 純文字 | `HELLO, I am Tatakosan Opetator,{n}`、`HELLO, I am Tatakosan Query,{n}`、`Token is Error`、ClearPool 成功訊息（拼字含 Opetator 原樣保留） |
| 驗證順序 | Update/Delete/CreateTable/GetFullData/IsDataExist 的必填檢查先於簽章；Update 先驗 Sign 才做 maindata fallback；GetFullData 先做 maindata fallback 才驗 Sign；Delete 空 Table 直接 400（fallback 不可達） |
| 錯誤訊息 | `Group , Id or Data null`、`TableName null`、`Group or Id  null`（兩個空格）、`Not Auth` |
| Response shape | HTTP 200 包裝、PascalCase、null 欄位保留、`Code`/`Status` 字串、ResponseBodyBasic 屬性順序、ResponseDataInfo 屬性順序（Id, Data, Ext1, Ext2, Ext3, Group） |
| 簽章 | `MD5(UTF8(input+"no2don"))` 全部案例 byte-exact：內容簽章（含 Newtonsoft 序列化的 `"True"`/`"False"`、`null`、物件屬性順序）、回應簽章（Id.ToUpper()、Table.ToLower()）、區分大小寫 |
| Unicode | 繁中、emoji（surrogate pair）、`\0`、`\t`、`\\`、`\"`、`<>&` 往返 byte-exact，JSON escaping 一致 |
| 自動 400 | malformed JSON / 空 body / 型別不符 / 錯誤 Content-Type 的 ProblemDetails payload（僅 `traceId` 為 per-request 隨機值） |
| IsTableExisted | 缺表時 `Content=false`、Code=200、Status=SUCCESS、Message 有值、Sign 為 `"False"` 之 MD5 |
| Nullable 行為 | 原版 Nullable 關閉 → .NET 10 需 `SuppressImplicitRequiredAttributeForNonNullableReferenceTypes` 才能重現原版自動 400（已修正並納入測試） |

## 記錄在案的差異（無法以 SQLite 重現 Azure，或屬明確安全/行為修正）

1. **缺表時的錯誤訊息字串**：Update/IsDataExist 打到不存在的 table 時，兩端都是 HTTP 200 + Code=500 + Status=ERROR，但 `Message` 不同（Azure 回 StorageException 文字；Ariri 回 `The table specified does not exist. [Table=xxx]`）。規格 §2.3 已聲明此屬「已知錯誤以對照表映射」。
2. **IsTableExisted 的 Message**：缺表時兩端語意相同（SUCCESS/Content=false），但 Message 文字不同（同上）。
3. **IsInCache / GET 計數**：反映各自引擎的真實快取狀態，不承諾數值相同（規格 §2.3）。Ariri 如實回報，不偽造。
4. **破壞性探測不重現**：原版 IsTableExisted 會寫入並刪除 `donma_system_use` 探測鍵（可能覆寫真實資料）。Ariri 改為唯讀查詢 `kv_tables`，此為規格 §4 明列的安全修正。
5. **GetFullData 吞例外**：原版查詢 Azure 失敗會被吞掉回 null。Ariri 維持回 null 的 legacy 行為，但內部記錄 warning log。
6. **Azure DLL 的其他行為**（ETag 樂觀並行、重試、網路逾時語意）不存在於 SQLite；其錯誤字串未經動態測試對照。
7. **首頁品牌**：`/` 的頁面標題與瀏覽器標籤改為 **ARIRI DataStore**（原版為 TATAKOSAN DataStore）。這是刻意變更的 UI 品牌，屬新專案命名，不在 legacy API 契約內；9 條 API、回應純文字與簽章均未變動。
8. **Swagger 移除**（與規格 §15 的刻意偏離）：`/swagger`、`/swagger/v1/swagger.json` 不再提供（404），`NSwag.AspNetCore` 套件與集中版本宣告一併刪除，首頁的 `/swagger` 連結也移除。文件改由 `/cp/docs` 提供（可複製/下載的 Markdown 整合指南 + OpenAPI JSON）。原因：控制台已涵蓋文件需求，且可讓部署產物少一個相依套件。此變更不影響 9 條 legacy 路由、DTO、驗證順序、錯誤訊息或簽章演算法。
9. **簽章 salt 可由資料庫覆寫**：`MD5(UTF8(input+salt))` 的演算法不變，salt 預設仍為 `no2don`（未設定時行為與原版完全相同）。但 salt、HashToken 與 ClearToken 現在可由 `/cp/` 在執行期更換，並支援重疊視窗（新舊值並存至視窗結束）。輪替期間回應簽章會使用「實際驗證請求時所用的同一組 salt」，因此舊 client 的回應驗章仍會通過。為相容性考量，預設值與演算法皆未改動。

## 驗收方式

`tests/Ariri.DifferentialTests/` 內 19 個測試持續執行此對照。任何嚴格案例失敗都視為契約迴歸，不得修改 golden expected value 來讓測試通過（規格 §12）。
