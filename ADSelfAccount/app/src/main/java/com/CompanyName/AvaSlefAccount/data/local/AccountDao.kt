package com.CompanyName.AvaSlefAccount.data.local

import androidx.room.Dao
import androidx.room.Delete
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.Query
import androidx.room.Update
import com.CompanyName.AvaSlefAccount.data.local.entity.AccountEntity

/**
 * 账户 DAO（全部挂起函数，对应源 C# 的 async Task 方法）。
 * 所有查询均不涉及解密，加密器未初始化也可执行。
 */
@Dao
interface AccountDao {
    @Query("SELECT * FROM Accounts")
    suspend fun getAll(): List<AccountEntity>

    @Query("SELECT * FROM Accounts WHERE Id = :id")
    suspend fun getById(id: Int): AccountEntity?

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun insert(account: AccountEntity): Long

    @Update
    suspend fun update(account: AccountEntity)

    @Delete
    suspend fun delete(account: AccountEntity)

    /** 供初始化时校验密钥/IV（CheckKeyIV 语义） */
    @Query("SELECT * FROM Accounts LIMIT 1")
    suspend fun firstOrNull(): AccountEntity?

    /** 删除不依赖加密器：只按主键删行（requirement.md §9.3） */
    @Query("DELETE FROM Accounts WHERE Id = :id")
    suspend fun deleteById(id: Int): Int
}
