package com.CompanyName.AvaSlefAccount.data.sync

/**
 * 同步协议 v1 的数据模型（见 SelfAccountAPI/PROTOCOL.md）。
 * 服务端只保存密文字段与类别，不接触 Key/IV。
 */

/** 一次变更（新建/更新/删除墓碑）。mutationId 每次变更都是新 Guid。 */
data class SyncMutation(
    val mutationId: String,
    val recordId: String,
    val baseVersion: Int,
    val deleted: Boolean,
    val accountCategory: String = "",
    val accountName: String = "",
    val accountKey: String = "",
    val accountValue: String = ""
)

/** 服务端记录（含删除墓碑：deleted=true 时四个账户字段为空）。 */
data class SyncRecord(
    val recordId: String,
    val version: Int,
    val deleted: Boolean,
    val accountCategory: String,
    val accountName: String,
    val accountKey: String,
    val accountValue: String
)

/** 单条 mutation 的处理结果。 */
data class SyncResultItem(
    val mutationId: String,
    val recordId: String,
    val status: String, // accepted | conflict | rejected
    val message: String?,
    val record: SyncRecord?
)

/** POST /api/sync 的 200 响应。 */
data class SyncResponse(
    val vaultId: String,
    val results: List<SyncResultItem>,
    val records: List<SyncRecord>
)

/** 本地链接：服务端 recordId <-> 本地 Accounts.Id + 版本 + 内容哈希。 */
data class SyncLink(
    val recordId: String,
    val localAccountId: Int,
    val version: Int,
    val contentHash: String
)

/** 同步失败（网络/认证/协议/ vaultId 保护等）。message 面向用户，不含秘密值。 */
class SyncException(message: String, cause: Throwable? = null) : Exception(message, cause)

/** 一次同步的汇总，供 UI 展示。 */
data class SyncReport(
    val pushed: Int,
    val pulled: Int,
    val conflictCopies: Int,
    val message: String
)