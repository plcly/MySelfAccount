package com.companyname.adselfaccount.data.sync

import android.content.Context
import android.content.SharedPreferences
import dagger.hilt.android.qualifiers.ApplicationContext
import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID
import javax.inject.Inject
import javax.inject.Singleton

/**
 * 同步状态存储（PROTOCOL.md §客户端同步算法 指定 Android 用 SharedPreferences）。
 *
 * 保存：apiBaseUrl、syncToken、clientId（设备安装标识，首次生成后不变）、
 * serverVaultId（服务端数据库实例标识）、links（recordId<->本地 Id 映射）。
 * 不保存 Key/IV（会话加密器仍由 AccountRepository 私有持有）。
 */
@Singleton
class SyncStateStore @Inject constructor(
    @ApplicationContext context: Context
) {
    private val prefs: SharedPreferences =
        context.getSharedPreferences("sync_state", Context.MODE_PRIVATE)

    var apiBaseUrl: String
        get() = prefs.getString(KEY_BASE_URL, "").orEmpty()
        set(value) = prefs.edit().putString(KEY_BASE_URL, value.trim()).apply()

    var syncToken: String
        get() = prefs.getString(KEY_TOKEN, "").orEmpty()
        set(value) = prefs.edit().putString(KEY_TOKEN, value.trim()).apply()

    var serverVaultId: String?
        get() = prefs.getString(KEY_VAULT_ID, null)
        set(value) = prefs.edit().putString(KEY_VAULT_ID, value).apply()

    /** 设备标识：非空字符串、最长 128（协议约束），首次访问生成 UUID 并持久化。 */
    val clientId: String
        get() {
            val existing = prefs.getString(KEY_CLIENT_ID, null)
            if (!existing.isNullOrBlank()) return existing
            val generated = UUID.randomUUID().toString()
            prefs.edit().putString(KEY_CLIENT_ID, generated).apply()
            return generated
        }

    /** 是否已配置（地址与 token 均非空）。 */
    val isConfigured: Boolean
        get() = apiBaseUrl.isNotBlank() && syncToken.isNotBlank()

    fun links(): List<SyncLink> {
        val raw = prefs.getString(KEY_LINKS, null) ?: return emptyList()
        return try {
            val arr = JSONArray(raw)
            (0 until arr.length()).map { i ->
                val o = arr.getJSONObject(i)
                SyncLink(
                    recordId = o.getString("recordId"),
                    localAccountId = o.getInt("localAccountId"),
                    version = o.getInt("version"),
                    contentHash = o.getString("contentHash")
                )
            }
        } catch (e: Exception) {
            // 损坏时视为空，避免阻塞同步（下次推送会重建链接）
            emptyList()
        }
    }

    fun saveLinks(links: List<SyncLink>) {
        val arr = JSONArray()
        links.forEach { l ->
            arr.put(JSONObject().apply {
                put("recordId", l.recordId)
                put("localAccountId", l.localAccountId)
                put("version", l.version)
                put("contentHash", l.contentHash)
            })
        }
        prefs.edit().putString(KEY_LINKS, arr.toString()).apply()
    }

    /**
     * 重置同步关联（与 PC 端一致）：仅清除本机的 serverVaultId 与全部 links，
     * 保留 apiBaseUrl / syncToken / clientId。不删除任何本地账户，也不清理服务器数据；
     * 下次同步会把本地账户当作未映射记录重新建立关联。
     */
    fun resetVaultLink() {
        prefs.edit()
            .remove(KEY_VAULT_ID)
            .putString(KEY_LINKS, "[]")
            .apply()
    }

    /** 本机是否已有记录映射（用于决定是否显示“重置同步关联”）。 */
    fun hasLinks(): Boolean = links().isNotEmpty()

    private companion object {
        const val KEY_BASE_URL = "apiBaseUrl"
        const val KEY_TOKEN = "syncToken"
        const val KEY_CLIENT_ID = "clientId"
        const val KEY_VAULT_ID = "serverVaultId"
        const val KEY_LINKS = "links"
    }
}