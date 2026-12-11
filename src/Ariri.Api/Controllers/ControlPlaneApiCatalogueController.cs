using Ariri.Api.ControlPlane;
using Ariri.Api.Legacy;
using Ariri.Core.Admin;
using Microsoft.AspNetCore.Mvc;

namespace Ariri.Api.Controllers;

/// <summary>
/// Serves the test console's endpoint catalogue.
///
/// Endpoints are grouped by <em>how you authenticate</em>, because that is the one thing an operator
/// must know before copying a request out of the console:
///   * the client API (/api/Op, /api/Qu) is signed with MD5 and needs no login;
///   * the console API (/api/cp) needs a session cookie plus a CSRF header.
///
/// Read-versus-write is a per-endpoint badge rather than a separate group, so the list stays short.
/// The catalogue lives next to the controllers it describes so it cannot silently drift from the real
/// routes: every entry is executed by the browser as a real HTTP call, never simulated.
/// </summary>
[Route("api/cp")]
[ApiController]
[ControlPlaneAuthorize(ControlPlaneScopes.Read)]
public sealed class ControlPlaneApiCatalogueController : ControllerBase
{
    private const string KindText = "text";
    private const string KindNumber = "number";

    /// <summary>Legacy tables default to maindata, so the form pre-fills it instead of leaving it blank.</summary>
    private const string DefaultTable = "maindata";

    [HttpGet("api-catalogue")]
    public IActionResult Catalogue()
    {
        return Ok(new
        {
            groups = new object[]
            {
                new
                {
                    id = "client",
                    name = "客戶端 API",
                    auth = "signature",
                    description = "既有 client 使用的介面，以 MD5 簽章驗證，不需要登入。",
                    endpoints = new object[]
                    {
                        Endpoint(
                            id: "client.op.hello",
                            name: "營運端招呼",
                            access: "read",
                            method: "GET",
                            path: "/api/Op",
                            signed: false,
                            signKind: null,
                            description: "回傳純文字招呼語與目前快取數量。",
                            fields: Array.Empty<object>()),
                        Endpoint(
                            id: "client.qu.hello",
                            name: "查詢端招呼",
                            access: "read",
                            method: "GET",
                            path: "/api/Qu",
                            signed: false,
                            signKind: null,
                            description: "回傳純文字招呼語與目前快取數量。",
                            fields: Array.Empty<object>()),
                        Endpoint(
                            id: "client.isTableExisted",
                            name: "檢查資料表存在",
                            access: "read",
                            method: "POST",
                            path: "/api/Qu/IsTableExisted",
                            signed: true,
                            signKind: "table",
                            description: "檢查邏輯資料表是否存在。",
                            fields: new[]
                            {
                                F("Table", required: true, defaultValue: DefaultTable),
                                Signed(),
                            }),
                        Endpoint(
                            id: "client.getFullData",
                            name: "讀取資料",
                            access: "read",
                            method: "POST",
                            path: "/api/Qu/GetFullData",
                            signed: true,
                            signKind: "data",
                            description: "讀取一筆完整資料（含 Ext1-3）。",
                            fields: new[]
                            {
                                F("Table", defaultValue: DefaultTable),
                                F("Group", required: true, placeholder: "g1"),
                                F("Id", required: true, placeholder: "k1"),
                                Signed(),
                            }),
                        Endpoint(
                            id: "client.isDataExist",
                            name: "檢查資料存在",
                            access: "read",
                            method: "POST",
                            path: "/api/Qu/IsDataExist",
                            signed: true,
                            signKind: "data",
                            description: "分別回報資料是否在快取與儲存中。",
                            fields: new[]
                            {
                                F("Table", defaultValue: DefaultTable),
                                F("Group", required: true),
                                F("Id", required: true),
                                Signed(),
                            }),
                        Endpoint(
                            id: "client.update",
                            name: "新增 / 覆寫資料",
                            access: "write",
                            method: "POST",
                            path: "/api/Op/Update",
                            signed: true,
                            signKind: "data",
                            description: "新增或覆寫一筆資料。Data 不可為空。",
                            fields: new[]
                            {
                                F("Table", defaultValue: DefaultTable),
                                F("Group", required: true, placeholder: "g1"),
                                F("Id", required: true, placeholder: "k1"),
                                F("Data", required: true, multiline: true),
                                F("Ext1"),
                                F("Ext2"),
                                F("Ext3"),
                                Signed(),
                            }),
                        Endpoint(
                            id: "client.delete",
                            name: "刪除資料",
                            access: "write",
                            method: "POST",
                            path: "/api/Op/Delete",
                            signed: true,
                            signKind: "data",
                            description: "刪除一筆資料。",
                            fields: new[]
                            {
                                F("Table", required: true, defaultValue: DefaultTable),
                                F("Group", required: true),
                                F("Id", required: true),
                                Signed(),
                            }),
                        Endpoint(
                            id: "client.createTable",
                            name: "建立資料表",
                            access: "write",
                            method: "POST",
                            path: "/api/Op/CreateTable",
                            signed: true,
                            signKind: "table",
                            description: "建立邏輯資料表。重複呼叫不會失敗。",
                            fields: new[]
                            {
                                F("Table", required: true, defaultValue: DefaultTable),
                                Signed(),
                            }),
                        Endpoint(
                            id: "client.clearPool",
                            name: "清空全部快取",
                            access: "write",
                            method: "GET",
                            path: "/api/Op/ClearPool",
                            signed: false,
                            signKind: null,
                            description: "清空整個 L1 快取，不影響資料庫。token 留空會自動帶入目前的 ClearToken。",
                            fields: new[]
                            {
                                F("token", query: true, placeholder: "留空 = 使用目前 ClearToken"),
                            }),
                    },
                },
                new
                {
                    id = "console",
                    name = "控制台 API",
                    auth = "session",
                    description = "這個管理介面自己使用的介面，需要登入 session 與 CSRF header。",
                    endpoints = new object[]
                    {
                        Endpoint(
                            id: "console.tables",
                            name: "列出資料表",
                            access: "read",
                            method: "GET",
                            path: "/api/cp/tables",
                            signed: false,
                            signKind: null,
                            description: "所有邏輯資料表與筆數。",
                            fields: Array.Empty<object>()),
                        Endpoint(
                            id: "console.rows",
                            name: "列出資料",
                            access: "read",
                            method: "GET",
                            path: "/api/cp/rows",
                            signed: false,
                            signKind: null,
                            description: "分頁列出資料，支援 Group/Id 前綴篩選。",
                            fields: new[]
                            {
                                F("table", query: true, required: true, defaultValue: DefaultTable),
                                F("groupPrefix", query: true),
                                F("idPrefix", query: true),
                                F("skip", query: true, kind: KindNumber, placeholder: "0"),
                                F("take", query: true, kind: KindNumber, placeholder: "50"),
                            }),
                        Endpoint(
                            id: "console.row.get",
                            name: "讀取單筆",
                            access: "read",
                            method: "GET",
                            path: "/api/cp/row",
                            signed: false,
                            signKind: null,
                            description: "讀取一筆資料與其快取狀態。",
                            fields: new[]
                            {
                                F("table", query: true, required: true, defaultValue: DefaultTable),
                                F("group", query: true, required: true),
                                F("id", query: true, required: true),
                            }),
                        Endpoint(
                            id: "console.row.upsert",
                            name: "新增 / 覆寫單筆",
                            access: "write",
                            method: "POST",
                            path: "/api/cp/row",
                            signed: false,
                            signKind: null,
                            description: "寫入一筆資料，走標準 writer queue，與客戶端寫入完全一致。",
                            fields: new[]
                            {
                                F("table", required: true, defaultValue: DefaultTable),
                                F("group", required: true),
                                F("id", required: true),
                                F("data", required: true, multiline: true),
                                F("ext1"),
                                F("ext2"),
                                F("ext3"),
                            }),
                        Endpoint(
                            id: "console.row.delete",
                            name: "刪除單筆",
                            access: "write",
                            method: "DELETE",
                            path: "/api/cp/row",
                            signed: false,
                            signKind: null,
                            description: "刪除一筆資料。",
                            fields: new[]
                            {
                                F("table", query: true, required: true, defaultValue: DefaultTable),
                                F("group", query: true, required: true),
                                F("id", query: true, required: true),
                            }),
                        Endpoint(
                            id: "console.cache",
                            name: "檢視快取",
                            access: "read",
                            method: "GET",
                            path: "/api/cp/cache",
                            signed: false,
                            signKind: null,
                            description: "快取項目與命中統計。",
                            fields: new[]
                            {
                                F("skip", query: true, kind: KindNumber, placeholder: "0"),
                                F("take", query: true, kind: KindNumber, placeholder: "50"),
                                F("table", query: true),
                            }),
                        Endpoint(
                            id: "console.status",
                            name: "伺服器狀態",
                            access: "read",
                            method: "GET",
                            path: "/api/cp/status",
                            signed: false,
                            signKind: null,
                            description: "快取統計與伺服器時間。",
                            fields: Array.Empty<object>()),
                    },
                },
            },
            signing = new
            {
                algorithm = "MD5(UTF8(payload + SignatureSalt)) 的小寫 hex",
                dataPayload = "Table + Group + Id + \",\" + HashToken",
                tablePayload = "Table + \",\" + HashToken",
                note = "Salt 與 HashToken 取自「簽章設定」的目前值，輪替期間以目前值為準。",
                sampleSalt = LegacySamples.SignatureSalt,
                sampleHashToken = LegacySamples.HashToken,
            },
        });
    }

    private static object Endpoint(
        string id,
        string name,
        string access,
        string method,
        string path,
        bool signed,
        string? signKind,
        string description,
        object[] fields) => new
    {
        id,
        name,
        access,
        method,
        path,
        signed,
        signKind,
        description,
        fields,
    };

    /// <summary>The signature field, always derived server-side and optionally overridable.</summary>
    private static object Signed() =>
        F("Sign", readOnly: true, help: "由伺服器以目前簽章資料計算；可手動覆寫以測試錯誤簽章");

    private static object F(
        string name,
        string kind = KindText,
        bool required = false,
        bool query = false,
        bool readOnly = false,
        bool multiline = false,
        string? placeholder = null,
        string? help = null,
        string? defaultValue = null) => new
    {
        name,
        kind,
        required,
        query,
        readOnly,
        multiline,
        placeholder,
        help,
        defaultValue,
        derived = string.Equals(name, "Sign", StringComparison.Ordinal),
    };
}