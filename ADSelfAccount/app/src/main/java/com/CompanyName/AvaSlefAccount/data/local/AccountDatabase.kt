package com.CompanyName.AvaSlefAccount.data.local

import androidx.room.Database
import androidx.room.RoomDatabase
import com.CompanyName.AvaSlefAccount.data.local.entity.AccountEntity

/**
 * Room 数据库。表名 `Accounts` 与列名逐字符对齐源 EF Core 生成的表；
 * 库本身是**明文 SQLite**（不用 SQLCipher），以便桌面等其他端直接读写同一个 .db。
 */
@Database(entities = [AccountEntity::class], version = 1, exportSchema = false)
abstract class AccountDatabase : RoomDatabase() {
    abstract fun accountDao(): AccountDao

    companion object {
        /**
         * 默认数据库文件名（requirement.md §5.4）。
         * 登录页左下角可以切换到其他目录（如 Download）下的 db 文件，
         * 实际生效路径由 [DatabasePathStore] 记录、[DatabaseHolder] 按路径打开。
         */
        const val DB_NAME = "acSqlite.db"
    }
}
