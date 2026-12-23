# SelfAccountAPI

本地记录级同步 API，实现 [PROTOCOL.md](PROTOCOL.md) 定义的 SelfAccount 同步协议 v1。服务端只保存客户端已加密的密文字段，不持有用户 Key/IV，也不做加解密。ASP.NET Core minimal API（net10.0）+ SQLite（Microsoft.Data.Sqlite）。

## 先决条件（Prerequisites）

- .NET SDK 10.0（本项目在 SDK 11.0.101 / ASP.NET Core Runtime 10.0.16 下构建通过）。
- Windows、Linux 或 macOS；局域网内手机/PC 可访问同一台机器。

## 运行

```powershell
dotnet run --project SelfAccountAPI.csproj
```

或先构建再运行：

```powershell
dotnet build SelfAccountAPI.csproj -v:minimal
dotnet bin\Debug\net10.0\SelfAccountAPI.dll
```

默认监听 `http://0.0.0.0:5185`。

## 端点

| 方法 | 路径 | 认证 | 说明 |
| --- | --- | --- | --- |
| GET | `/api/health` | 无 | 返回 `{"status":"ok","service":"SelfAccountAPI","protocolVersion":1}` |
| POST | `/api/sync` | `X-Sync-Token: <token>` | 提交 mutations 并返回全部服务端记录（含墓碑），契约见 PROTOCOL.md |

`POST /api/sync` 请求体为 `{ "clientId": "...", "mutations": [ ... ] }`；响应为 `{ "vaultId", "serverTimeUtc", "results", "records" }`。认证失败返回 401 `{"error":"unauthorized"}`；JSON 解析或整体校验失败返回 400 `{"error":"…"}`。完整字段、状态码与幂等/冲突/墓碑规则以 PROTOCOL.md 为准。

## Token 发现

Token 来源优先级：

1. 环境变量 `SELFACCOUNT_SYNC_TOKEN`（设置后不会生成文件）。
2. 数据目录下的 `api-token.txt`：不存在时首次启动自动生成（64 位小写十六进制）并写入该文件，启动日志只打印文件路径、不打印 token 值；存在时直接复用。

因此客户端/运维读取 `<数据目录>\api-token.txt` 即可拿到 token。

## 数据目录

SQLite 数据库为 `<数据目录>\sync.db`，服务器 vaultId 元数据持久化在同一数据库中。数据目录优先级：

1. 环境变量 `SELFACCOUNT_API_DATA_DIR`（绝对路径或相对 ContentRoot 的路径）。
2. `appsettings.json` 的 `Storage:DataDirectory`（默认相对 ContentRoot 的 `data`）。

## 配置环境变量

| 变量 | 作用 |
| --- | --- |
| `SELFACCOUNT_API_URLS` | 监听地址，优先于 `ASPNETCORE_URLS`；默认 `http://0.0.0.0:5185` |
| `ASPNETCORE_URLS` | 监听地址回退 |
| `SELFACCOUNT_SYNC_TOKEN` | 显式指定同步 token；设置后不读取/生成 `api-token.txt` |
| `SELFACCOUNT_API_DATA_DIR` | 数据目录，优先于 `appsettings.json:Storage:DataDirectory` |

## 局域网与防火墙

API 默认对局域网开放（`0.0.0.0:5185`）以便手机访问。只应在可信局域网使用：防火墙只需放行 5185/TCP，不要暴露到公网；建议只在需要时启动，使用后停止。

## 测试

集成测试脚本（PowerShell 7.5+，自动选空闲端口、临时数据目录、显式 dummy token、finally 清理、日志写入 `tests/test-output.log`）：

```powershell
pwsh -NoLogo -NoProfile -File tests\run-integration-tests.ps1
```

全部通过时输出 `PASS: SelfAccountAPI integration tests passed (170 checks)` 并以退出码 0 结束；失败时退出码非 0。加 `-SkipBuild` 可跳过构建步骤。

## 项目结构

- `Program.cs` — 启动、URL/数据目录解析、端点映射。
- `SyncEndpoint.cs` / `SyncService.cs` — 请求处理与串行化 SQLite 事务。
- `SyncRequestParser.cs` / `ApiModels.cs` — 请求解析与校验。
- `ApiToken.cs` — token 加载/自动生成。
- `tests/run-integration-tests.ps1` — 集成测试。