# SelfAccount 同步协议 v1

本协议用于 WPF PC 客户端与 Android 客户端通过本地 `SelfAccountAPI` 做离线优先的记录级同步。服务端只保存客户端已加密的字段，不持有用户 Key/IV，也不做加密/解密。

## 运行与认证

- 默认监听：`http://0.0.0.0:5185`；可通过 `SELFACCOUNT_API_URLS` 或 `ASPNETCORE_URLS` 覆盖。
- 认证：除 `/api/health` 外，所有请求必须带 `X-Sync-Token: <token>`。
- Token 来源优先级：环境变量 `SELFACCOUNT_SYNC_TOKEN` → 数据目录 `api-token.txt`（不存在则首次启动自动生成并写入）。
- 数据目录优先级：`SELFACCOUNT_API_DATA_DIR` → `appsettings.json:Storage:DataDirectory`（相对 ContentRoot，默认 `data`）。SQLite 文件为 `<dataDir>/sync.db`。
- `GET /api/health`（无需认证）→ `200 {"status":"ok","service":"SelfAccountAPI","protocolVersion":1}`。

## POST /api/sync

请求头：`Content-Type: application/json`，`X-Sync-Token: <token>`。

请求体：

```json
{
  "clientId": "device-install-id",
  "mutations": [
    {
      "mutationId": "global-unique-guid-per-change",
      "recordId": "client-generated-guid-for-record",
      "baseVersion": 0,
      "deleted": false,
      "accountCategory": "Work",
      "accountName": "UPPER-HEX AES CIPHERTEXT",
      "accountKey": "UPPER-HEX AES CIPHERTEXT",
      "accountValue": "UPPER-HEX AES CIPHERTEXT"
    }
  ]
}
```

- `clientId`：非空字符串，最长 128。
- `mutations`：数组，可为空（仅拉取）；最多 500 项；同一请求中 `mutationId` 与 `recordId` 都不得重复。
- `mutationId`：非空，最长 128；每次新的变更都生成新 Guid。
- `recordId`：Guid 字符串；新建记录由客户端生成，之后永不复用。
- `baseVersion`：非负整数；新建必须为 0，更新/删除必须等于本地最后一次同步到的版本。
- 新建/更新时 `accountCategory`、`accountName`、`accountKey`、`accountValue` 均为非空字符串；服务端只校验非空和长度上限（类别 ≤ 512，每个密文字段 ≤ 65536），不解析密文。删除时后四个字段可为空/省略，服务端会清空后保存墓碑（tombstone）。

成功响应（200）：

```json
{
  "vaultId": "server-database-instance-guid",
  "serverTimeUtc": "2026-12-22T15:45:00.0000000+00:00",
  "results": [
    {
      "mutationId": "…",
      "recordId": "…",
      "status": "accepted",
      "message": null,
      "record": {
        "recordId": "…",
        "version": 1,
        "deleted": false,
        "accountCategory": "Work",
        "accountName": "HEX…",
        "accountKey": "HEX…",
        "accountValue": "HEX…",
        "updatedAtUtc": "2026-12-22T15:45:00.0000000+00:00",
        "updatedByClientId": "device-install-id"
      }
    }
  ],
  "records": [ /* ALL server records, ALIVE AND TOMBSTONES, ordered by recordId */ ]
}
```

`results[].status` 取值：

- `accepted`：已应用，或同一 `mutationId` 的幂等重试；`record` 是当前记录。
- `conflict`：`baseVersion` 不匹配/记录不存在或新建时 `recordId` 已被其他变更占用；不修改服务端；`record` 为服务端当前记录（不存在则为 `null`）。
- `rejected`：该条数据校验失败；不修改服务端；`message` 说明原因，`record` 为该 recordId 当前记录或 `null`。

处理顺序与一致性：

- 每个请求在一个串行化事务中处理；逐条按客户端提供的顺序处理，并返回全部服务端记录（包含删除墓碑），不做分页/增量游标。
- 幂等：若现有记录的 `lastMutationId == mutationId`，直接返回 `accepted` 和现有记录，不再递增版本。
- 新建：记录不存在且 `baseVersion == 0` → 版本 1；记录不存在但 `baseVersion != 0` → conflict(null)。
- 更新/删除：记录存在且 `baseVersion == 当前 version` → 版本 + 1；`baseVersion` 不匹配 → conflict(当前记录)。
- 删除：把 `deleted=true` 且清空四个账户字段保留版本与时间，之后的请求仍能在 `records` 看到它作为墓碑。
- 认证失败 → HTTP 401 `{"error":"unauthorized"}`；JSON 解析/整体校验失败 → HTTP 400 `{"error":"…"}`。
- 每次启动/每次同步响应中的 `vaultId` 来自数据库持久元数据；数据库被重建后会变化。客户端检测到 `vaultId` 变化必须中止合并并提示用户，不可把“服务端记录消失”当成批量删除。

## 客户端同步算法（PC 与 Android 共用）

本地库不改变既有账户表结构；同步状态保存在独立存储（PC 为旁路 JSON，Android 为 SharedPreferences/等价存储），至少包含：`apiBaseUrl`、`syncToken`、`clientId`、`serverVaultId`，以及 `links[{recordId, localAccountId, version, contentHash}]`。

`contentHash = SHA-256(UTF8(accountCategory + "\n" + accountNameCipher + "\n" + accountKeyCipher + "\n" + accountValueCipher))`（十六进制小写）。由于既有 AES-CBC 使用固定 IV/Key，加密是确定性的，因此可对密文字段做哈希比较；服务端只看到密文。

一次完整同步（客户端最多循环 3 轮，直到无待处理变更）：

1. **拉取（空 mutations）**：调用 `/api/sync`，先核对 `vaultId`。首次同步保存它；若与已保存的 `serverVaultId` 不同且本地已有 links，则中止并报错，保留本地数据。
2. **应用远程记录**（`records`，含墓碑）：
   - 对每条远程记录找 `links` 中对应 `recordId`。
   - 无 link 且为墓碑：忽略。
   - 无 link 且为存活记录：先尝试找本地未映射（未 link）且 `contentHash` 相同的存活账户；找到则只建立 link（version=远程 version，保存 hash，不再新建本地）；否则把远程密文插入本地（新的本地 Id）并建立 link。
   - 有 link：若远程 version == link.version，无操作；若远程 version < link.version，报错并停止（疑似服务端回滚）；若远程 version > link.version：
     - 计算本地关联账户的实际状态：存在且 hash==link.contentHash 表示本地无未同步修改；否则本地有未同步修改/删除。
     - 本地无未同步修改：存活远程 → 更新本地行为远程密文；墓碑 → 删除本地行；随后 link.version=远程 version 或移除墓碑 link。
     - 本地有未同步修改（冲突）：本地存活 → 先用相关账户的明文（需由现有本地 Key/IV 解密）创建一条新本地账户（名称加 ` (冲突副本 yyyy-MM-dd HH:mm:ss)`），作为未映射的新本地记录保留，然后按远程状态更新或删除原关联本地行并更新/移除 link；本地已删除而远程存活 → 采用远程版本更新原行并更新 link；本地已删除且远程墓碑 → 只移除 link。
3. **构造本地 mutations**：
   - 遍历 links：本地行存在且 hash != link.contentHash → update（baseVersion=link.version，使用本地加密字段）；本地行不存在 → delete（baseVersion=link.version，deleted=true）。同一轮每 record 最多一条 mutation。
   - 遍历本地未映射的存活账户：新建 mutation（recordId=新 Guid，baseVersion=0，使用本地加密字段；哈希相同且已被步骤 2 link 的账户不再发）。
4. **推送**：调用 `/api/sync` 提交 mutations；对每个 result：
   - `accepted`：更新 link（新建→新建本地 link；更新→version=result.record.version、hash=发送内容的 hash；删除→移除 link）。或直接进入下一轮全量拉取校准。
   - `conflict`：与步骤 2 相同策略处理冲突：保留本地冲突内容为副本（若本地存活且与当前服务端不同）、采用服务端当前记录更新/删除原行、更新/移除 link；新增副本会在下一轮被推送。
   - `rejected`：记录错误并停止本轮（不改本地）。
5. **重复**：再拉取/应用远程，直到一轮中没有本地 mutations、没有新的冲突需要处理；向用户返回 `pushed`、`pulled`、`conflictCopies` 和简要消息。

首次使用建议：先让一台已有数据库的客户端向空 API 同步，其他客户端再同步。算法中的 contentHash 匹配可避免“两端本来已有完全相同记录”时重复创建，但不按名称猜测相似记录。

## 安全与规模边界

- 服务端只保存 ciphertext/密文字段和类别名，不保存 Key/IV/明文；同步 token 是独立认证凭据，不等同于加密密钥。
- API 默认对局域网开放以便手机访问；只应在可信局域网使用，防火墙只放行所需端口，不暴露到公网。建议只在需要时启动，使用后停止。
- 每次同步返回所有记录（含墓碑）；适合个人/小团队账户数量，超大数据集需另行设计分页。
- 客户端冲突副本会保留双方数据，不做静默覆盖；墓碑长期保留。
