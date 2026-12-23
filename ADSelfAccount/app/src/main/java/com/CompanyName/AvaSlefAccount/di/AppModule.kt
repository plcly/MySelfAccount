package com.CompanyName.AvaSlefAccount.di

import com.CompanyName.AvaSlefAccount.data.local.AccountDao
import com.CompanyName.AvaSlefAccount.data.local.DatabaseHolder
import dagger.Module
import dagger.Provides
import dagger.hilt.InstallIn
import dagger.hilt.components.SingletonComponent

/**
 * Hilt 模块：DAO 提供。加密器（AesEncryptor）是会话级对象，
 * 登录时动态创建，不做注入（requirement.md §8 说明）。
 *
 * 数据库实例不再做成 @Singleton：登录页左下角可以选择其他目录（如 Download）下的
 * db 文件并要求立即生效，改由 [DatabaseHolder] 按 [com.CompanyName.AvaSlefAccount.data.local.DatabasePathStore]
 * 记录的路径缓存/重建。库为明文 SQLite（多端复用同一个 .db），不再使用 SQLCipher；
 * 字段级 Key/IV 仍存在 KeyIvStore，见 data/crypto/KeyIvStore。
 */
@Module
@InstallIn(SingletonComponent::class)
object AppModule {

    /**
     * 注意：返回的是“调用当时”的实例的 DAO。被 @Singleton（如 AccountRepository）
     * 注入时会固化对象引用，因此 Repository 直接依赖 [DatabaseHolder] 按需取 DAO；
     * 本 provider 供非单例使用者（ViewModel 等）便捷注入。
     */
    @Provides
    fun provideAccountDao(holder: DatabaseHolder): AccountDao = holder.dao()
}
