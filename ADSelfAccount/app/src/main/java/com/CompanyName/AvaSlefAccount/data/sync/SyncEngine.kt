package com.CompanyName.AvaSlefAccount.data.sync

import com.CompanyName.AvaSlefAccount.data.local.entity.AccountEntity
import com.CompanyName.AvaSlefAccount.data.repository.AccountRepository
import java.security.MessageDigest
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.UUID
import javax.inject.Inject
import javax.inject.Singleton

/**
 * 同步引擎：实现 PROTOCOL.md §客户端同步算法（PC 与 Android 共用）。
 *
 * 一轮 = 拉取（空 mutations，核对 vaultId）→ 应用远程记录 → 构造本地 mutations → 推送；
 * 最多 3 轮，直到一轮没有待处理变更。冲突不静默覆盖：本地未同步修改先做
 * “名称 (冲突副本 时间戳)” 副本保留，再采用服务端当前记录。
 *
 * 加解密全部经 [AccountRepository]（会话加密器私有）；本类只见密文与哈希。
 */
@Singleton
class SyncEngine @Inject constructor(
    private val repository: AccountRepository,
    private val stateStore: SyncStateStore,
    private val api: SyncApi
) {

    private enum class Kind { CREATE, UPDATE, DELETE }

    private class Pending(
        val mutation: SyncMutation,
        val kind: Kind,
        val localId: Int,
        val sentHash: String
    )

    private class Counters(var pushed: Int = 0, var pulled: Int = 0, var conflicts: Int = 0)

    suspend fun syncNow(): SyncReport {
        val baseUrl = stateStore.apiBaseUrl
        val token = stateStore.syncToken
        if (baseUrl.isBlank() || token.isBlank()) {
            throw SyncException("未配置同步服务器地址或 Token，请先在同步设置中填写")
        }
        if (!repository.isInitialized) {
            throw SyncException("会话未解锁：请重新输入 Key/IV 后再同步")
        }
        val clientId = stateStore.clientId
        val links = stateStore.links().toMutableList()
        val counters = Counters()

        var round = 0
        var lastHadMutations = false
        while (round < MAX_ROUNDS) {
            round++
            // 1. 拉取（空 mutations）
            val pull = api.sync(baseUrl, token, clientId, emptyList())
            checkVaultId(pull.vaultId, links)
            // 2. 应用远程记录（含墓碑）
            pull.records.forEach { record ->
                if (applyRemoteRecord(record, links, counters)) counters.pulled++
            }
            stateStore.saveLinks(links)
            // 3. 构造本地 mutations
            val pendings = buildMutations(links)
            lastHadMutations = pendings.isNotEmpty()
            if (pendings.isEmpty()) break
            // 4. 推送
            val push = api.sync(baseUrl, token, clientId, pendings.map { it.mutation })
            handleResults(push, pendings, links, counters)
            stateStore.saveLinks(links)
        }

        val message = buildString {
            append("同步完成：推送 ${counters.pushed} 条，拉取 ${counters.pulled} 条，冲突副本 ${counters.conflicts} 个")
            if (lastHadMutations) append("（已达最大 $MAX_ROUNDS 轮，剩余变更将在下次同步继续）")
        }
        return SyncReport(counters.pushed, counters.pulled, counters.conflicts, message)
    }

    // ------------------------------------------------------------------
    // vaultId 保护
    // ------------------------------------------------------------------

    private fun checkVaultId(vaultId: String, links: List<SyncLink>) {
        val saved = stateStore.serverVaultId
        when {
            saved == null -> stateStore.serverVaultId = vaultId
            saved != vaultId -> {
                if (links.isNotEmpty()) {
                    throw SyncException(
                        "服务器数据库实例已变化（vaultId 不一致），为保护本地数据已中止同步；" +
                            "请在设置中确认后重置同步"
                    )
                }
                stateStore.serverVaultId = vaultId
            }
        }
    }

    // ------------------------------------------------------------------
    // 应用远程记录
    // ------------------------------------------------------------------

    /** @return 是否对本地产生了变更 */
    private suspend fun applyRemoteRecord(
        r: SyncRecord,
        links: MutableList<SyncLink>,
        counters: Counters
    ): Boolean {
        val remoteHash = contentHashOf(r.accountCategory, r.accountName, r.accountKey, r.accountValue)
        val link = links.firstOrNull { it.recordId == r.recordId }

        if (link == null) {
            if (r.deleted) return false // 无 link 的墓碑：忽略
            val mappedIds = links.map { it.localAccountId }.toSet()
            val match = repository.syncGetAll().firstOrNull {
                it.id !in mappedIds && contentHashOf(it) == remoteHash
            }
            val localId = if (match != null) {
                match.id // 两端已有相同记录：只建立 link，不新建本地
            } else {
                repository.syncInsert(
                    AccountEntity(
                        id = 0,
                        accountCategory = r.accountCategory,
                        accountName = r.accountName,
                        accountKey = r.accountKey,
                        accountValue = r.accountValue
                    )
                ).toInt()
            }
            links.add(SyncLink(r.recordId, localId, r.version, remoteHash))
            return true
        }

        if (r.version == link.version) return false
        if (r.version < link.version) {
            throw SyncException("服务器记录版本回退（recordId=${r.recordId}），疑似服务端回滚，已中止同步")
        }

        // 远程更新：先看本地关联行状态
        val local = repository.syncGetById(link.localAccountId)
        if (local != null && contentHashOf(local) == link.contentHash) {
            // 本地无未同步修改：直接采用远程
            return adoptRemote(r, remoteHash, local, link, links)
        }
        if (local == null) {
            // 本地已删除：远程存活则恢复为远程内容；远程墓碑则只移除 link
            if (r.deleted) {
                links.remove(link)
                return true
            }
            val newId = repository.syncInsert(
                AccountEntity(0, r.accountCategory, r.accountName, r.accountKey, r.accountValue)
            ).toInt()
            replaceLink(links, link, SyncLink(r.recordId, newId, r.version, remoteHash))
            return true
        }
        // 本地有未同步修改：冲突——先保留本地副本，再采用远程
        makeConflictCopy(local, counters)
        return adoptRemote(r, remoteHash, local, link, links)
    }

    private suspend fun adoptRemote(
        r: SyncRecord,
        remoteHash: String,
        local: AccountEntity,
        link: SyncLink,
        links: MutableList<SyncLink>
    ): Boolean {
        if (r.deleted) {
            repository.syncDelete(local.id)
            links.remove(link)
        } else {
            repository.syncUpdate(
                AccountEntity(local.id, r.accountCategory, r.accountName, r.accountKey, r.accountValue)
            )
            replaceLink(links, link, link.copy(version = r.version, contentHash = remoteHash))
        }
        return true
    }

    /** 冲突副本：用会话加密器解密本地明文，名称加后缀后作为新本地账户（未映射，下轮推送）。 */
    private suspend fun makeConflictCopy(local: AccountEntity, counters: Counters) {
        val plain = repository.getDecryptedById(local.id) ?: return
        val stamp = SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.US).format(Date())
        repository.addAccount(
            plain.copy(accountName = plain.accountName + " (冲突副本 $stamp)")
        )
        counters.conflicts++
    }

    // ------------------------------------------------------------------
    // 构造本地 mutations
    // ------------------------------------------------------------------

    private suspend fun buildMutations(links: List<SyncLink>): List<Pending> {
        val mappedIds = links.map { it.localAccountId }.toSet()
        val out = mutableListOf<Pending>()
        links.forEach { link ->
            val e = repository.syncGetById(link.localAccountId)
            when {
                e == null -> out.add(
                    Pending(
                        SyncMutation(
                            mutationId = newGuid(), recordId = link.recordId,
                            baseVersion = link.version, deleted = true
                        ),
                        Kind.DELETE, link.localAccountId, ""
                    )
                )
                contentHashOf(e) != link.contentHash -> out.add(
                    Pending(
                        SyncMutation(
                            mutationId = newGuid(), recordId = link.recordId,
                            baseVersion = link.version, deleted = false,
                            accountCategory = e.accountCategory,
                            accountName = e.accountName,
                            accountKey = e.accountKey,
                            accountValue = e.accountValue
                        ),
                        Kind.UPDATE, e.id, contentHashOf(e)
                    )
                )
            }
        }
        repository.syncGetAll().filter { it.id !in mappedIds }.forEach { e ->
            val recordId = UUID.randomUUID().toString()
            out.add(
                Pending(
                    SyncMutation(
                        mutationId = newGuid(), recordId = recordId,
                        baseVersion = 0, deleted = false,
                        accountCategory = e.accountCategory,
                        accountName = e.accountName,
                        accountKey = e.accountKey,
                        accountValue = e.accountValue
                    ),
                    Kind.CREATE, e.id, contentHashOf(e)
                )
            )
        }
        return out.take(MAX_MUTATIONS)
    }

    // ------------------------------------------------------------------
    // 处理推送结果
    // ------------------------------------------------------------------

    private suspend fun handleResults(
        push: SyncResponse,
        pendings: List<Pending>,
        links: MutableList<SyncLink>,
        counters: Counters
    ) {
        push.results.forEach { item ->
            val pending = pendings.firstOrNull { it.mutation.mutationId == item.mutationId } ?: return@forEach
            when (item.status) {
                "accepted" -> {
                    counters.pushed++
                    val rec = item.record ?: throw SyncException("accepted 结果缺少 record")
                    when (pending.kind) {
                        Kind.CREATE -> links.add(
                            SyncLink(rec.recordId, pending.localId, rec.version, pending.sentHash)
                        )
                        Kind.UPDATE -> replaceLink(
                            links,
                            links.firstOrNull { it.recordId == pending.mutation.recordId },
                            SyncLink(rec.recordId, pending.localId, rec.version, pending.sentHash)
                        )
                        Kind.DELETE -> links.removeAll { it.recordId == pending.mutation.recordId }
                    }
                }
                "conflict" -> {
                    val rec = item.record
                    if (rec == null) {
                        // 服务端已无该记录：移除 link，本地行保持未映射（下轮作为新建推送）
                        links.removeAll { it.recordId == pending.mutation.recordId }
                    } else {
                        applyRemoteRecord(rec, links, counters)
                    }
                }
                "rejected" -> throw SyncException(
                    "服务器拒绝变更：${item.message ?: "未知原因"}（mutationId=${item.mutationId}）"
                )
                else -> throw SyncException("服务器返回未知结果状态：${item.status}")
            }
        }
    }

    // ------------------------------------------------------------------
    // 工具
    // ------------------------------------------------------------------

    private fun replaceLink(
        links: MutableList<SyncLink>,
        old: SyncLink?,
        replacement: SyncLink
    ) {
        val idx = old?.let { links.indexOf(it) } ?: -1
        if (idx >= 0) links[idx] = replacement else links.add(replacement)
    }

    private fun contentHashOf(e: AccountEntity) =
        contentHashOf(e.accountCategory, e.accountName, e.accountKey, e.accountValue)

    private fun contentHashOf(
        category: String, name: String, key: String, value: String
    ): String {
        // PROTOCOL.md：SHA-256(UTF8(category\nnameCipher\nkeyCipher\nvalueCipher)) 小写十六进制
        val digest = MessageDigest.getInstance("SHA-256")
            .digest("$category\n$name\n$key\n$value".toByteArray(Charsets.UTF_8))
        return digest.joinToString("") { "%02x".format(it) }
    }

    private fun newGuid(): String = UUID.randomUUID().toString()

    private companion object {
        const val MAX_ROUNDS = 3
        const val MAX_MUTATIONS = 500
    }
}