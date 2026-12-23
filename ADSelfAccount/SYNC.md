# Android 同步（SelfAccountAPI）

本应用通过局域网 `SelfAccountAPI` 做离线优先的记录级同步。协议权威定义见
仓库内 `../SelfAccountAPI/PROTOCOL.md`（协议 v1）。

> 说明：旧 `requirement.md` 中“禁止联网/SQLCipher”的约束已被本功能覆盖——
> 数据库仍为明文 Room SQLite + 字段级 AES-CBC/PKCS7（大写 Hex），联网仅用于
> 与局域网同步服务交换**密文**，服务端不持有 Key/IV。

## 使用步骤

1. 在 PC 上启动 `SelfAccountAPI`（默认监听 `http://0.0.0.0:5185`）。
2. 取得 Token：数据目录下的 `api-token.txt`（首次启动自动生成），或环境变量
   `SELFACCOUNT_SYNC_TOKEN`。
3. 手机与 PC 在同一可信局域网。主界面右上角点“同步设置”，填入：
   - 服务器地址：如 `http://192.168.1.10:5185`
   - 同步 Token
4. 点“保存”，再点顶栏同步图标即开始同步。状态消息显示推送/拉取/冲突副本数量。
5. 若服务端 `vaultId` 变化导致同步中止（API 数据被重建或改连了另一个服务），
   在“同步设置”中点“重置同步关联”并确认：仅清除本机 `serverVaultId` 与记录映射，
   不删除本地账户、不清理服务器数据，下次同步会重新建立关联（与 PC 端行为一致）。

首次使用建议：先让一台已有数据库的客户端向空 API 同步，其他客户端再同步。

## 实现要点

- `data/sync/SyncApi.kt` — HttpURLConnection + org.json（无新依赖），POST
  `/api/sync`，请求头 `X-Sync-Token`；401/400/网络错误转为面向用户的
  `SyncException` 文案。
- `data/sync/SyncStateStore.kt` — SharedPreferences `sync_state`：
  `apiBaseUrl`、`syncToken`、`clientId`（UUID，首次生成后不变）、`serverVaultId`、
  `links[{recordId, localAccountId, version, contentHash}]`。不存 Key/IV。
- `data/sync/SyncEngine.kt` — 协议客户端算法：每轮“拉取（空 mutations，核对
  vaultId）→ 应用远程记录（含墓碑）→ 构造本地 mutations → 推送”，最多 3 轮。
  - `contentHash = lowerhex(SHA-256(UTF8(category\nnameCipher\nkeyCipher\nvalueCipher)))`；
    AES 为确定性加密，故可对密文做哈希比较。
  - 无 link 的存活远程记录先按 contentHash 匹配未映射本地账户（只建 link 不新建），
    否则插入本地新行。
  - 远程版本更高且本地无未同步修改：覆盖/删除本地行并更新 link；版本回退报错中止。
  - 本地有未同步修改（冲突）：先建 `名称 (冲突副本 yyyy-MM-dd HH:mm:ss)` 副本保留
    本地内容，再采用服务端当前记录；不静默覆盖。
  - `vaultId` 变化且本地已有 links：中止同步，防止把“服务端重建”当成批量删除。
  - 推送结果 accepted 更新 link；conflict 按冲突策略处理；rejected 报错停止。
- `AccountRepository` 新增 sync 专用访问器（密文实体级读写）；加密器仍私有，
  冲突副本解密经 `getDecryptedById` + `addAccount`。
- 权限/明文：manifest 加 `INTERNET` 与 `@xml/network_security_config`
  （base-config 允许 cleartext，仅可信局域网）。
- UI：`MainScreen` 顶栏同步/设置按钮与状态消息；`MainViewModel.syncNow()`。

## 边界

- 每次同步服务端返回全部记录（含墓碑），适合个人/小团队数据量。
- 仅应在可信局域网使用；不要暴露到公网。
- 同步 Token 是独立认证凭据，与加密 Key/IV 无关；日志不输出 Token/Key/IV/明文。