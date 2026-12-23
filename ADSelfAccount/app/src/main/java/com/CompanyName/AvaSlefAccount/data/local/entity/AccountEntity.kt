package com.CompanyName.AvaSlefAccount.data.local.entity

import androidx.room.ColumnInfo
import androidx.room.Entity
import androidx.room.PrimaryKey

/**
 * 持久化实体：表名与列名逐字符对齐源 EF Core 生成的 `Accounts` 表
 * （`Id` / `AccountCategory` / `AccountName` / `AccountKey` / `AccountValue`）。
 *
 * 数据库文件是多端复用的**明文** SQLite（桌面 EF Core 与本机读写同一个 .db），
 * 所以 Room 不能只依赖“SQLite 标识符大小写不敏感”：Room 会按库里实际存的表/列名重算
 * schema 指纹（identityHash），名字对不上就会报“Room cannot verify the data integrity”，
 * 甚至误删对方写入的数据。因此这里必须与 EF Core 的名字一致（大小写也算不一致）。
 *
 * 已知差异：EF Core 的主键是命名约束 `CONSTRAINT "PK_Accounts" PRIMARY KEY AUTOINCREMENT`，
 * Room 无法输出具名主键约束，只会生成内联的 `PRIMARY KEY AUTOINCREMENT`；SQLite 不会把
 * 表定义里的约束名回报到 schema 查询（pragma table_info / PK 扫描），因此不影响指纹比对。
 * 自动编号也仍靠 rowid（两边都是 INTEGER 主键），语义一致。
 *
 * 五个字段全部明文存库：accountName / accountKey / accountValue 只在应用内按 Key/IV
 * 做字段级 AES，所以对方客户端读这几列看到的仍是密文，只有 accountCategory 可读。
 */
@Entity(tableName = "Accounts")
data class AccountEntity(
    @PrimaryKey(autoGenerate = true)
    @ColumnInfo(name = "Id") val id: Int = 0,
    @ColumnInfo(name = "AccountCategory") val accountCategory: String,
    @ColumnInfo(name = "AccountName") val accountName: String,
    @ColumnInfo(name = "AccountKey") val accountKey: String,
    @ColumnInfo(name = "AccountValue") val accountValue: String
)
