package com.CompanyName.AvaSlefAccount.data.local

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Environment
import androidx.annotation.RequiresApi
import android.provider.DocumentsContract
import android.provider.MediaStore
import androidx.core.content.ContextCompat
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.File
import java.io.FileInputStream
import java.io.IOException
import javax.inject.Inject
import javax.inject.Singleton

/**
 * 当前生效的数据库文件位置（对应源 `Settings.Instance.DbPath`）。
 *
 * 默认是应用私有目录下的 [AccountDatabase.DB_NAME]；登录页左下角可以选择其他目录
 * （例如 Download）里的 .db 文件——**不复制**，直接按原始路径打开。
 * 选择结果以纯路径持久化，冷启动后继续沿用。
 *
 * 库是**明文 SQLite**（多端复用：桌面 EF Core 与本机读写同一个 .db），因此这里只接受
 * 带 `SQLite format 3\0` 文件头的明文库；历史上由 SQLCipher 加密过的库会被拒——
 * 本应用已不再携带 SQLCipher，无法打开。
 *
 * 注意：Room / SQLite 只能按文件路径打开数据库，拿不到 `content://`，
 * 因此所选 URI 必须能解析成本地绝对路径（本机 DocumentsProvider / MediaStore 均可），
 * 云端或虚拟文件会被拒绝。
 */
@Singleton
class DatabasePathStore @Inject constructor(
    @ApplicationContext private val context: Context
) {
    private val prefs: SharedPreferences =
        context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    /** 应用私有目录下的默认数据库绝对路径 */
    val defaultPath: String = context.getDatabasePath(AccountDatabase.DB_NAME).absolutePath

    private var cachedPath: String = prefs.getString(KEY_DB_PATH, defaultPath) ?: defaultPath

    /** 切换结果：成功带回生效路径，失败带回展示给用户的文案 */
    sealed interface SelectResult {
        data class Success(val path: String) : SelectResult
        data class Failure(val message: String) : SelectResult
    }

    fun current(): String = cachedPath

    /** 当前是否仍使用应用私有目录下的默认库 */
    fun isDefault(): Boolean = current() == defaultPath

    /** 展示用名称（仅文件名） */
    fun displayName(path: String = current()): String = File(path).name

    /**
     * 记住一个外部数据库文件（来自 `ACTION_OPEN_DOCUMENT`，不复制文件）。
     *
     * 步骤：申请持久化 URI 授权 → 解析本地绝对路径 → 校验可读可写 → 校验是明文 SQLite 库 → 持久化路径。
     */
    fun select(uri: Uri): SelectResult {
        takeUriPermission(uri)

        val path = resolveLocalPath(uri)
            ?: return SelectResult.Failure(
                "无法解析该文件的本地路径（可能是云端或虚拟文件），请选择本机存储中的 .db 文件"
            )

        val file = File(path)
        if (!file.isFile) {
            return SelectResult.Failure("文件不存在：$path")
        }
        if (file.length() == 0L) {
            return SelectResult.Failure("文件为空：$path")
        }
        if (!file.canRead()) {
            return SelectResult.Failure(
                "没有读取权限：$path。Android 11+ 按路径直接打开外部非媒体文件需要“所有文件访问”权限，请授予后重试"
            )
        }
        // Room/SQLite 必须以读写方式打开（建表、写 WAL），只读会失败，所以提前拦截并给出可执行的提示
        if (!file.canWrite()) {
            return SelectResult.Failure(
                "没有写入权限：$path。数据库需要可读写，请确认该目录允许写入（Android 11+ 需授予“所有文件访问”）后重试"
            )
        }
        val header = peekFileHeader(file)
            ?: return SelectResult.Failure("读取文件失败：$path")
        // 文件头不是明文 SQLite 魔数 → 很可能是旧版本用 SQLCipher 加密过的库，现在打不开
        if (!header.contentEquals(SQLITE_PLAIN_HEADER)) {
            return SelectResult.Failure(
                "$path 不是明文的 SQLite 文件（可能是之前用 SQLCipher 加密的库）。" +
                    "本应用已取消库级加密以与其他端复用同一个 .db，请选择 EF Core 导出的未加密数据库"
            )
        }
        return applyPath(path)
    }

    /** 恢复应用私有目录下的默认数据库 */
    fun resetToDefault(): SelectResult = applyPath(defaultPath)

    private fun applyPath(path: String): SelectResult {
        prefs.edit().putString(KEY_DB_PATH, path).apply()
        cachedPath = path
        return SelectResult.Success(path)
    }

    // ------------------------------------------------------------------
    // URI 授权与本地路径解析
    // ------------------------------------------------------------------

    /**
     * 申请持久化 URI 授权：写权限尽力申请（Room 需要可写），provider 不支持时退回只读；
     * 都失败也不阻断（一次性授权在进程内仍可访问）。
     */
    private fun takeUriPermission(uri: Uri) {
        val readFlag = Intent.FLAG_GRANT_READ_URI_PERMISSION
        val writeFlag = Intent.FLAG_GRANT_WRITE_URI_PERMISSION
        try {
            context.contentResolver.takePersistableUriPermission(uri, readFlag or writeFlag)
        } catch (_: SecurityException) {
            runCatching {
                context.contentResolver.takePersistableUriPermission(uri, readFlag)
            }
        } catch (_: IllegalArgumentException) {
            // provider 未声明 persistable
        }
    }

    /** `content://` → 本地绝对路径；解析不到返回 null（云端/虚拟文件） */
    private fun resolveLocalPath(uri: Uri): String? {
        if (uri.scheme.equals("file", ignoreCase = true)) return uri.path
        // 1) MediaStore 老接口直接给出绝对路径
        queryDataColumn(uri)?.let { return it }
        // 2) DocumentsProvider 的 document id（primary:Download/xxx.db）
        pathFromDocumentId(uri)?.let { return it }
        // 3) MediaStore URI（Recent 里的 Download 文件常走这条）：相对目录 + 文件名拼回去
        return pathFromMediaStoreColumns(uri)
    }

    @Suppress("DEPRECATION")
    private fun queryDataColumn(uri: Uri): String? = try {
        context.contentResolver
            .query(uri, arrayOf(MediaStore.MediaColumns.DATA), null, null, null)
            ?.use { cursor ->
                if (cursor.moveToFirst() && !cursor.isNull(0)) cursor.getString(0) else null
            }
    } catch (_: Exception) {
        null
    }

    /**
     * 部分 DocumentsProvider（ExternalStorageProvider）不返回 `_data`，
     * 但其 document id 形如 `primary:Download/acSqlite.db`，可直接拼出绝对路径。
     */
    private fun pathFromDocumentId(uri: Uri): String? {
        if (!DocumentsContract.isDocumentUri(context, uri)) return null
        val documentId = runCatching { DocumentsContract.getDocumentId(uri) }.getOrNull() ?: return null
        val relative = documentId.substringAfter("primary:", "")
        if (relative.isEmpty() || relative == documentId) return null
        return File(Environment.getExternalStorageDirectory(), relative).absolutePath
    }

    /**
     * MediaStore 形式（`content://media/external/downloads/1000000xxx`）不返回 `_data`，
     * 但 `relative_path` + `_display_name` 足以拼出绝对路径（external storage 根目录下）。
     */
    private fun pathFromMediaStoreColumns(uri: Uri): String? = try {
        context.contentResolver
            .query(
                uri,
                arrayOf(MediaStore.MediaColumns.RELATIVE_PATH, MediaStore.MediaColumns.DISPLAY_NAME),
                null, null, null
            )
            ?.use { cursor ->
                if (!cursor.moveToFirst()) return@use null
                val name = cursor.getColumnIndex(MediaStore.MediaColumns.DISPLAY_NAME)
                    .takeIf { it >= 0 }?.let { if (cursor.isNull(it)) null else cursor.getString(it) }
                    ?: return@use null
                val relIdx = cursor.getColumnIndex(MediaStore.MediaColumns.RELATIVE_PATH)
                val relative = relIdx.takeIf { it >= 0 }?.let { if (cursor.isNull(it)) null else cursor.getString(it) }
                    ?: DIRECTORY_DOWNLOADS
                File(
                    Environment.getExternalStorageDirectory(),
                    relative.trimEnd('/') + File.separator + name
                ).absolutePath
            }
    } catch (_: Exception) {
        null
    }

    /** 读取文件头 16 字节；读不满或异常返回 null */
    private fun peekFileHeader(file: File): ByteArray? = try {
        FileInputStream(file).use { input ->
            val header = ByteArray(SQLITE_HEADER_SIZE)
            var offset = 0
            while (offset < header.size) {
                val read = input.read(header, offset, header.size - offset)
                if (read <= 0) return null
                offset += read
            }
            header
        }
    } catch (_: IOException) {
        null
    }

    // ------------------------------------------------------------------
    // 运行时权限（仅按路径访问外部存储时需要）
    // ------------------------------------------------------------------

    /**
     * Android 11+：按 File 路径直接打开共享存储里的非媒体文件（如 Download 下的 db）
     * 需要“所有文件访问”（MANAGE_EXTERNAL_STORAGE）；SAF 的 URI 授权只对 content:// 生效，
     * Room/SQLite 只能按路径打开，所以这里必须依赖该权限。API < 30 不需要（走 READ_EXTERNAL_STORAGE）。
     */
    fun needsAllFilesAccess(): Boolean =
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && !isExternalStorageManagerAllowed()

    @RequiresApi(Build.VERSION_CODES.R)
    private fun isExternalStorageManagerAllowed(): Boolean = Environment.isExternalStorageManager()

    /**
     * 尚未授予、且按路径打开外部 db 需要的运行时权限：
     * - API ≤ 22：安装时授予，无需申请；
     * - API 23..32：需要 `READ_EXTERNAL_STORAGE`（API ≤ 28 写库还需 `WRITE_EXTERNAL_STORAGE`）；
     * - API 33+：这两个权限对非媒体文件已失效，改依赖 `ACTION_OPEN_DOCUMENT` 的持久化
     *   URI 授权 + Android 11 起的原始文件路径访问。
     */
    fun pendingExternalPermissions(): Array<String> {
        val sdk = Build.VERSION.SDK_INT
        if (sdk < Build.VERSION_CODES.M || sdk > Build.VERSION_CODES.S_V2) return emptyArray()
        val missing = mutableListOf<String>()
        if (!isGranted(Manifest.permission.READ_EXTERNAL_STORAGE)) {
            missing += Manifest.permission.READ_EXTERNAL_STORAGE
        }
        if (sdk <= Build.VERSION_CODES.P && !isGranted(Manifest.permission.WRITE_EXTERNAL_STORAGE)) {
            missing += Manifest.permission.WRITE_EXTERNAL_STORAGE
        }
        return missing.toTypedArray()
    }

    private fun isGranted(permission: String): Boolean =
        ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

    companion object {
        private const val PREFS_NAME = "ava_slef_account_db"
        private const val DIRECTORY_DOWNLOADS = "Download/"
        private const val KEY_DB_PATH = "db_path"
        private const val SQLITE_HEADER_SIZE = 16

        /** 明文 SQLite 文件魔数 "SQLite format 3\0"；SQLCipher 加密库的头是随机字节，不会命中 */
        private val SQLITE_PLAIN_HEADER: ByteArray =
            ("SQLite format 3\u0000").toByteArray(Charsets.US_ASCII)
    }
}
