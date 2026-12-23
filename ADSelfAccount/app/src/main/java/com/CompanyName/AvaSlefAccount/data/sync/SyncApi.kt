package com.CompanyName.AvaSlefAccount.data.sync

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.BufferedReader
import java.net.HttpURLConnection
import java.net.URL
import javax.inject.Inject
import javax.inject.Singleton

/**
 * SelfAccountAPI 的 HTTP 客户端：HttpURLConnection + org.json（Android 内置，
 * 不引入 Retrofit/OkHttp 新依赖）。仅实现协议的 POST /api/sync。
 *
 * 认证：X-Sync-Token 请求头；错误响应为 {"error":"…"}（401/400）。
 * 超时：连接 10s、读取 30s（服务端单请求串行事务，可能略慢）。
 */
@Singleton
class SyncApi @Inject constructor() {

    suspend fun sync(
        baseUrl: String,
        token: String,
        clientId: String,
        mutations: List<SyncMutation>
    ): SyncResponse = withContext(Dispatchers.IO) {
        val url = URL(normalizeBaseUrl(baseUrl) + "/api/sync")
        val conn = (url.openConnection() as HttpURLConnection).apply {
            requestMethod = "POST"
            connectTimeout = 10_000
            readTimeout = 30_000
            doOutput = true
            setRequestProperty("Content-Type", "application/json; charset=utf-8")
            setRequestProperty("X-Sync-Token", token)
        }
        try {
            conn.outputStream.use { os ->
                os.write(buildRequestBody(clientId, mutations).toByteArray(Charsets.UTF_8))
            }
            val code = conn.responseCode
            val body = (if (code in 200..299) conn.inputStream else conn.errorStream)
                ?.bufferedReader()?.use(BufferedReader::readText)
                .orEmpty()
            when {
                code in 200..299 -> parseResponse(body)
                code == 401 -> throw SyncException("同步认证失败：Token 无效（401）")
                code == 400 -> throw SyncException("服务器拒绝请求（400）：${extractError(body)}")
                else -> throw SyncException("服务器返回 HTTP $code：${extractError(body)}")
            }
        } catch (e: SyncException) {
            throw e
        } catch (e: Exception) {
            throw SyncException("无法连接同步服务器：${e.message}", e)
        } finally {
            conn.disconnect()
        }
    }

    private fun normalizeBaseUrl(baseUrl: String): String {
        val trimmed = baseUrl.trim().trimEnd('/')
        return if (trimmed.startsWith("http://") || trimmed.startsWith("https://")) trimmed
        else "http://$trimmed"
    }

    private fun buildRequestBody(clientId: String, mutations: List<SyncMutation>): String {
        val arr = JSONArray()
        mutations.forEach { m ->
            arr.put(JSONObject().apply {
                put("mutationId", m.mutationId)
                put("recordId", m.recordId)
                put("baseVersion", m.baseVersion)
                put("deleted", m.deleted)
                if (!m.deleted) {
                    put("accountCategory", m.accountCategory)
                    put("accountName", m.accountName)
                    put("accountKey", m.accountKey)
                    put("accountValue", m.accountValue)
                }
            })
        }
        return JSONObject().apply {
            put("clientId", clientId)
            put("mutations", arr)
        }.toString()
    }

    private fun parseResponse(body: String): SyncResponse {
        val root = JSONObject(body)
        val vaultId = root.optString("vaultId", "")
        if (vaultId.isBlank()) throw SyncException("服务器响应缺少 vaultId")
        val resultsArr = root.optJSONArray("results") ?: JSONArray()
        val results = (0 until resultsArr.length()).map { i ->
            val o = resultsArr.getJSONObject(i)
            SyncResultItem(
                mutationId = o.optString("mutationId", ""),
                recordId = o.optString("recordId", ""),
                status = o.optString("status", ""),
                message = o.optString("message", null),
                record = o.optJSONObject("record")?.let { parseRecord(it) }
            )
        }
        val recordsArr = root.optJSONArray("records") ?: JSONArray()
        val records = (0 until recordsArr.length()).map { i -> parseRecord(recordsArr.getJSONObject(i)) }
        return SyncResponse(vaultId = vaultId, results = results, records = records)
    }

    private fun parseRecord(o: JSONObject) = SyncRecord(
        recordId = o.getString("recordId"),
        version = o.optInt("version", 0),
        deleted = o.optBoolean("deleted", false),
        accountCategory = o.optString("accountCategory", ""),
        accountName = o.optString("accountName", ""),
        accountKey = o.optString("accountKey", ""),
        accountValue = o.optString("accountValue", "")
    )

    private fun extractError(body: String): String =
        try {
            JSONObject(body).optString("error", body.take(200))
        } catch (e: Exception) {
            body.take(200)
        }
}