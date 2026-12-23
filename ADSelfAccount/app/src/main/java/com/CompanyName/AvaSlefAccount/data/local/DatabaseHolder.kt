package com.CompanyName.AvaSlefAccount.data.local

import android.content.Context
import androidx.room.Room
import com.CompanyName.AvaSlefAccount.data.crypto.KeyIvStore
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import javax.inject.Singleton

/**
 * 按 [DatabasePathStore] 记录的当前路径持有 Room 实例。
 *
 * 与原来的 `@Singleton AccountDatabase` 不同：登录页左下角切换数据库后必须立即生效，
 * 因此这里不做成进程级单例，而是“按路径缓存”——路径变化或调用 [invalidate] 后，
 * 先关闭旧实例，下次访问 [dao] 时按新路径重建（对应源 Settings.DbPath 改路径后重建
 * AccountDbContext 的行为）。
 *
 * **库不加密**：数据库文件要在多端复用（桌面 EF Core / 其他客户端与本机读写同一个 .db），
 * SQLCipher 全库加密会让对方拿到一个无法打开的文件，所以这里用 Room 默认的框架
 * SQLite 工厂打开明文库；敏感字段仍由 [KeyIvStore] 提供的 Key/IV 在应用内做字段级 AES。
 */
@Singleton
class DatabaseHolder @Inject constructor(
    @ApplicationContext private val context: Context,
    private val pathStore: DatabasePathStore
) {
    private val lock = Any()

    private var database: AccountDatabase? = null
    private var openedPath: String? = null

    /** 取得当前数据库实例；路径与已打开路径不一致时关闭旧的并按新路径重建 */
    fun database(): AccountDatabase = synchronized(lock) {
        val path = pathStore.current()
        val existing = database
        if (existing != null && openedPath == path) {
            return@synchronized existing
        }
        existing?.close()
        val created = build(path)
        database = created
        openedPath = path
        created
    }

    /** 当前数据库的 DAO（每次调用都取当时的实例，切换后立即指向新库） */
    fun dao(): AccountDao = database().accountDao()

    /** 丢弃当前实例：下次访问 [dao] 时按 [DatabasePathStore] 的最新路径重建 */
    fun invalidate() {
        synchronized(lock) {
            database?.close()
            database = null
            openedPath = null
        }
    }

    private fun build(path: String): AccountDatabase =
        // name 传绝对路径：以 "/" 开头时 Context.getDatabasePath() 直接返回该路径文件，
        // 因此 Room 可以打开应用私有目录以外（如 Download）的库文件。
        // 不传 openHelperFactory：走 Room 默认的框架 SQLite 工厂 = 明文库，其他客户端可直接读写。
        // 也不用 fallbackToDestructiveMigration：库是共享数据，校验不通过时必须报错而不是静默清空。
        Room.databaseBuilder(context, AccountDatabase::class.java, path)
            .build()
}
