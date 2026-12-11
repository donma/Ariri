# 手動部署手冊（Windows / Linux，逐步貼上即可）

對象：單機、單一程序、手動操作。**不需要 Docker、不需要 CI、不需要 Azure**。

---

## 0. 先理解你要搬的三樣東西

| 東西 | 內容 | 說明 |
|---|---|---|
| **Ariri 程式** | `artifacts/win-x64/ariri/` 或 `artifacts/linux-x64/ariri/` | 只有 API，**完全不含 Azure** |
| **資料庫檔案** | 一個 `ariri.db`（外加 `-wal`、`-shm`） | SQLite；備份要一起搬或線上備份 |
| **設定** | 環境變數或 `appsettings.json` | 主要是 DB 路徑、HashToken、ClearToken |

`artifacts/*/tools/` 是**另一包**：匯入/驗證/備份工具，只有「從舊 Azure 匯入」那一次需要，平常不部署。

---

## 1. 準備執行環境

需要 **.NET 10 runtime**（不是 SDK）。若不想裝 runtime，改用 self-contained 發佈（見 §7）。

```powershell
# Windows 檢查
dotnet --list-runtimes | Select-String "Microsoft.AspNetCore.App 10"
```

Linux：
```bash
dotnet --list-runtimes | grep "AspNetCore.App 10"
```

---

## 2. 從舊站搬資料（只做一次）

> 如果你**不需要**搬舊資料（全新站台），跳到 §3。

### 2.1 部署工具包
把 `artifacts/win-x64/tools/`（或 `linux-x64/tools/`）複製到**有網路可連 Azure 的機器**，不是正式機。

### 2.2 匯出

```powershell
# Windows PowerShell（連線字串從 Azure Portal 取得，含帳號金鑰，勿外流）
$env:AZ_CS = "DefaultEndpointsProtocol=https;AccountName=...;AccountKey=...;EndpointSuffix=core.windows.net"

.\Ariri.Migration.exe export `
  --connection-string $env:AZ_CS `
  --out D:\migrate\ariri.db `
  --manifest D:\migrate\manifest.tsv
```

Linux：
```bash
export AZ_CS="DefaultEndpointsProtocol=https;AccountName=...;AccountKey=...;EndpointSuffix=core.windows.net"
./Ariri.Migration export --connection-string "$AZ_CS" --out /mnt/migrate/ariri.db --manifest /mnt/migrate/manifest.tsv
```

- 來源 Azure 是**唯讀**，工具不會寫回去
- 中斷可直接重跑（同 key idempotent upsert）
- 完成後會印出 table 數與 row 數

### 2.3 驗證（**不可跳過**）

```powershell
.\Ariri.Migration.exe verify --db D:\migrate\ariri.db --manifest D:\migrate\manifest.tsv
```

必須看到 `VERIFY OK`。它會檢查：
- `quick_check`（檔案完整性）
- 外鍵與孤兒 row
- **每一筆**資料的 canonical hash 與 manifest 相符
- 每張表的筆數

若有任何 mismatch，**停下來**，不要繼續切換。

### 2.4 切換窗口內的最終同步

舊站仍在寫入時，2.2 匯出的資料會過期。切換當天：

1. 停止舊站寫入（維護頁或反向代理擋 POST）
2. **重跑 2.2 到一個新的 `ariri-final.db`**（不要覆蓋舊檔，`export` 要求目標不存在）
3. 再跑一次 2.3 `verify`
4. 用最終這個檔案上線

---

## 3. 部署 API

### 3.1 Windows

```powershell
# 1) 建立資料目錄（放在本機 SSD，不要放網路磁碟、不要放 wwwroot）
New-Item -ItemType Directory -Force D:\ariri\data

# 2) 複製程式
Copy-Item -Recurse artifacts\win-x64\ariri D:\ariri\app

# 3) 放入資料庫（若是搬過來的）
Copy-Item D:\migrate\ariri.db D:\ariri\data\ariri.db

# 4) 設環境變數（建議用系統管理員身分設成 machine 變數，重開機仍有效）
[Environment]::SetEnvironmentVariable("ASPNETCORE_URLS", "http://0.0.0.0:5080", "Machine")
[Environment]::SetEnvironmentVariable("Storage__Path", "D:\ariri\data\ariri.db", "Machine")
[Environment]::SetEnvironmentVariable("Legacy__HashToken", "TATAKOSAN", "Machine")   # 沿用舊站值
[Environment]::SetEnvironmentVariable("Legacy__SignatureSalt", "no2don", "Machine")    # 沿用舊站值
[Environment]::SetEnvironmentVariable("Legacy__ClearToken", "token", "Machine")      # 沿用舊站值
[Environment]::SetEnvironmentVariable("Metrics__Token", "<你的私密字串>", "Machine") # 選用
```

啟動：
```powershell
cd D:\ariri\app
.\Ariri.exe
```

看到這行就是成功：
```
Storage opened: path=D:\ariri\data\ariri.db, journal_mode=wal, synchronous=2, quick_check=ok
```

### 3.2 Linux（systemd）

```bash
sudo mkdir -p /opt/ariri/app /opt/ariri/data
sudo cp -r artifacts/linux-x64/ariri/* /opt/ariri/app/
cp /mnt/migrate/ariri.db /opt/ariri/data/ariri.db
sudo chown -R ariri:ariri /opt/ariri   # 見下面建立使用者
```

建立服務使用者與服務檔：
```bash
sudo useradd -r -s /bin/false ariri
sudo chown -R ariri:ariri /opt/ariri

sudo tee /etc/systemd/system/ariri.service > /dev/null <<'EOF'
[Unit]
Description=Ariri KV Server
After=network.target

[Service]
Type=notify
User=ariri
WorkingDirectory=/opt/ariri/app
ExecStart=/opt/ariri/app/Ariri
Environment=ASPNETCORE_URLS=http://0.0.0.0:5080
Environment=Storage__Path=/opt/ariri/data/ariri.db
Environment=Legacy__HashToken=TATAKOSAN
Environment=Legacy__SignatureSalt=no2don
Environment=Legacy__ClearToken=token
Environment=Metrics__Token=CHANGE_ME
# 優雅關閉：讓 writer 把佇列排空（預設 30 秒 + 5 秒緩衝）
TimeoutStopSec=45
Restart=on-failure
RestartSec=3

[Install]
WantedBy=multi-user.target
EOF

sudo systemctl daemon-reload
sudo systemctl enable --now ariri
sudo systemctl status ariri
```

---

## 4. 煙霧測試（上線前必做）

```powershell
$B="http://127.0.0.1:5080"
function MD5S($s){ $b=[Text.Encoding]::UTF8.GetBytes($s+"no2don"); $h=[Security.Cryptography.MD5]::Create().ComputeHash($b); -join ($h|%{$_.ToString("x2")}) }

# 1) GET 純文字
(Invoke-WebRequest "$B/api/Op" -UseBasicParsing).Content
# 期待: HELLO, I am Tatakosan Opetator,<n>

# 2) 建立表
Invoke-WebRequest "$B/api/Op/CreateTable" -Method POST -ContentType "application/json" -UseBasicParsing `
  -Body (@{Table="smoke";Sign=(MD5S "smoke,TATAKOSAN")}|ConvertTo-Json)

# 3) 寫入
Invoke-WebRequest "$B/api/Op/Update" -Method POST -ContentType "application/json" -UseBasicParsing `
  -Body (@{Id="k";Data="v";Group="g";Table="smoke";Sign=(MD5S "smokegk,TATAKOSAN")}|ConvertTo-Json)

# 4) 讀回
Invoke-WebRequest "$B/api/Qu/GetFullData" -Method POST -ContentType "application/json" -UseBasicParsing `
  -Body (@{Id="k";Group="g";Table="smoke";Sign=(MD5S "smokegk,TATAKOSAN")}|ConvertTo-Json)

# 5) 清快取
(Invoke-WebRequest "$B/api/Op/ClearPool?token=token" -UseBasicParsing).Content

# 6) 管理指標（若設了 Metrics__Token）
Invoke-WebRequest "$B/api/Ariri/metrics" -Headers @{"X-Ariri-Metrics-Token"="<你的私密字串>"} -UseBasicParsing
```

**最重要**：用你**現有的正式 client** 打一次真實讀寫。合約測試已證明格式一致，但你自己的 client 才是最終驗收。

---

## 4.5 控制台初始化（**上線前必做**）

程式第一次啟動時會建立預設管理帳號並在主控台印出警告。這兩件事必須在對外開放前完成：

1. **變更預設密碼**：瀏覽 `http://<host>:5080/cp/`，用 `admin` / `root` 登入，系統會強制要求設定新密碼（至少 8 字元，不可為 `admin`/`root`、不可與帳號相同、不可全為數字）。
2. **輪替三項公開的樣板簽章值**：`HashToken`（`TATAKOSAN`）、`Signature Salt`（`no2don`）、`ClearToken`（`token`）。到「簽章設定」頁填入新值，**重疊秒數建議留 3600**，然後在此期間逐一更新所有 client，確認完成後按「立即關閉重疊」。

> ⚠️ 若啟動時看到 `WARNING: legacy signing material still uses the upstream sample values`，代表這些值還是 GitHub 上的公開樣板值，任何人都能算出合法簽章。**這是對外開放前必須處理的風險。**

> **遷移順序很重要**：先開重疊視窗 → 更新 client → 確認全部更新 → 關閉重疊。若直接把重疊設為 0，所有尚未更新的 client 會立刻簽章失敗。

`/cp/` 沒有從首頁連過去（刻意設計），請直接輸入網址。建議在反向代理層用 IP 白名單或 VPN 限制 `/cp/` 的存取。

---

## 5. 反向代理 / TLS

Ariri 預設**不**做 HTTPS redirect（`Legacy:UseHttpsRedirection=false`），因為舊站是 proxy 端終止 TLS。
請在 nginx / IIS / Caddy 終止 TLS 並轉發到 `http://127.0.0.1:5080`。

nginx 範例：
```nginx
server {
    listen 443 ssl;
    server_name your.domain;
    ssl_certificate     /etc/ssl/your.crt;
    ssl_certificate_key /etc/ssl/your.key;

    client_max_body_size 32m;          # 依你的 Data 大小上限調整

    location / {
        proxy_pass http://127.0.0.1:5080;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_read_timeout 60s;
    }
}
```

若要 Ariri 自己做 redirect，設 `Legacy__UseHttpsRedirection=true`，並確保 `ASPNETCORE_HTTPS_PORT` 有值。

---

## 6. 備份（每天排程）

線上備份（不中斷服務、含 WAL 內容）：
```powershell
D:\ariri\tools\Ariri.Migration.exe backup --from D:\ariri\data\ariri.db --to D:\backup\ariri-$(Get-Date -f yyyyMMdd-HHmm).db
```

```bash
/opt/ariri/tools/Ariri.Migration backup --from /opt/ariri/data/ariri.db --to /backup/ariri-$(date +%Y%m%d-%H%M).db
```

- 備份**不可**與 DB 同磁碟（異機或另一顆）
- 定期演練還原：
  ```powershell
  .\Ariri.Migration.exe restore --from D:\backup\ariri-20261211-0300.db --to D:\restore-drill\ariri.db
  ```
  看到 `integrity_check ok` 才算通過
- 注意：**不要**直接複製 `ariri.db` 當備份（會漏掉 WAL 中已提交的資料）

---

## 7. 不想裝 .NET runtime？用 self-contained

```powershell
$env:DOTNET_CLI_UI_LANGUAGE="en"
dotnet publish src\Ariri.Api\Ariri.Api.csproj -c Release -r win-x64 --self-contained true -o artifacts\selfcontained-win
```

會產出約 100MB 目錄（含 runtime 與原生 `e_sqlite3.dll`）。
規格要求誠實說明：這**不是單一 exe 檔案**，原生 SQLite 需要額外的 `e_sqlite3.dll`，實際上是「一個目錄」。若要單檔需額外處理原生 DLL 解包，未在本專案驗證過。

---

## 8. 常見錯誤與處置

| 訊息 | 原因 | 處置 |
|---|---|---|
| `Database file '...' does not exist. Refusing to start` | 沒有 DB 且 `CreateIfMissing=false` | 先放好 DB；或首次空庫部署時設 `Storage__CreateIfMissing=true` |
| `Another Ariri process appears to hold the deployment lock` | 已有第二個程序指向同一資料夾 | 關掉舊程序；確認只有一個 |
| `Another...` 但確定沒開著 | 前次程序崩潰留下 `ariri.lock` | 確認無程序在跑後刪除 `ariri.lock` |
| `SQLite did not accept journal_mode=WAL` | DB 放在網路磁碟/NFS | 改放本機 SSD |
| `PRAGMA quick_check failed` | 檔案損毀 | 從備份 `restore` |
| `Unknown culture '...'` | `Legacy__Culture` 拼錯 | 修正或移除；文化錯會影響 Table/Id 大小寫結果 |
| 啟動即退出，無訊息 | 連接埠被佔用 | 換 `ASPNETCORE_URLS` 或關掉佔用者 |

---

## 9. 回滾（重要）

**若切換後 SQLite 已有新寫入，不可直接切回 Azure**（會丟失新資料）。

安全回滾：
1. 反向代理切回「唯讀維護頁」，擋掉所有寫入
2. 從 SQLite 匯出切換點之後的資料（依 `updated_at`）
3. 人工或腳本把這些資料寫回 Azure Table
4. 驗證 Azure 資料
5. 才切回舊站

**若切換後沒有任何新寫入**：直接用切換前的 Azure 備份，反向代理切回即可。

---

## 10. 檔案位置總覽

```
artifacts/
  win-x64/
    ariri/     ← 部署這個（API，31 檔，無 Azure）
    tools/     ← 只在匯入/備份時使用（含 Azure SDK）
  linux-x64/
    ariri/
    tools/
```
