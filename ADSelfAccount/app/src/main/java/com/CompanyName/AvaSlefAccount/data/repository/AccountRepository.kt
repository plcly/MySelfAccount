package com.CompanyName.AvaSlefAccount.data.repository

import com.CompanyName.AvaSlefAccount.data.crypto.AesEncryptor
import com.CompanyName.AvaSlefAccount.data.crypto.KeyIvStore
import com.CompanyName.AvaSlefAccount.data.local.AccountDao
import com.CompanyName.AvaSlefAccount.data.local.DatabaseHolder
import com.CompanyName.AvaSlefAccount.data.local.entity.AccountEntity
import com.CompanyName.AvaSlefAccount.data.model.Account
import javax.inject.Inject
import javax.inject.Singleton

/**
 * 数据中枢（requirement.md §9）：持有会话级加密器，负责
 * “明文 Account(领域模型) <-> 密文 AccountEntity(Room)” 的转换与 DAO 调用。
 *
 * 不使用源 C# 的单例模式，由 Hilt @Singleton 管理生命周期。
 *
 * DAO 不在构造时固化，而是每次从 [DatabaseHolder] 取当前数据库的 DAO——
 * 登录页左下角切换 db 后，本类立即指向新库（无需重建 Repository）。
 */
@Singleton
class AccountRepository @Inject constructor(
    private val database: DatabaseHolder,
    private val keyIvStore: KeyIvStore
) {
    /** 会话级加密器：登录成功后才存在（对齐 C# AccountService._initialized） */
    private var encryptor: AesEncryptor? = null

    private val dao: AccountDao get() = database.dao()

    val isInitialized: Boolean get() = encryptor != null

    sealed interface InitResult {
        data object Success : InitResult
        data class Failure(val message: String) : InitResult
    }

    /**
     * 初始化（对应 C# AccountService.Init + CheckKeyIV）：
     * 1. 校验 IV 为 16 字节（C# 里此处抛 ArgumentException，迁移为返回 Failure）；
     * 2. 读第一条记录尝试解密：异常则密钥错误；空表视为“新库”初始化成功
     *    （源 C# 空表返回 false，本文档 §6.4 规定改为成功）。
     */
    suspend fun initialize(key: String, iv: String): InitResult {
        if (iv.toByteArray(Charsets.UTF_8).size != 16) {
            return InitResult.Failure("IV 必须是 16 字节")
        }
        val enc = try {
            AesEncryptor(key, iv)
        } catch (e: Exception) {
            return InitResult.Failure("密钥无效：${e.message}")
        }
        return try {
            val first = dao.firstOrNull()
            if (first != null) {
                try {
                    enc.decrypt(first.accountName)
                } catch (e: Exception) {
                    return InitResult.Failure("Key, IV 错误，请重试!")
                }
            }
            encryptor = enc
            InitResult.Success
        } catch (e: Exception) {
            InitResult.Failure("数据库错误：${e.message}")
        }
    }

    /** 新增（id==0 自增主键）。成功返回新行 id。 */
    suspend fun addAccount(plain: Account): Long {
        val enc = encryptor ?: throw IllegalStateException("Not initialized")
        return dao.insert(plain.toEntity(enc))
    }

    /**
     * 新增或更新（对应 C# AddOrUpdateAccountAsync）：
     * id==0 走新增；否则存在则覆盖，不存在也按新增插入。
     */
    suspend fun addOrUpdate(plain: Account): Boolean {
        val enc = encryptor ?: throw IllegalStateException("Not initialized")
        val entity = plain.toEntity(enc)
        return if (plain.id == 0) {
            dao.insert(entity) > 0
        } else {
            val existing = dao.getById(plain.id)
            if (existing == null) {
                dao.insert(entity) > 0
            } else {
                dao.update(entity)
                true
            }
        }
    }

    /** 列表：取全部密文逐条解密（对应 C# GetAllAccounts 的 yield 解密）。 */
    suspend fun getAllDecrypted(): List<Account> {
        val enc = encryptor ?: throw IllegalStateException("Not initialized")
        return dao.getAll().map { it.toDomain(enc) }
    }

    /** 按 id 读取并解密；不存在返回 null。 */
    suspend fun getDecryptedById(id: Int): Account? {
        val enc = encryptor ?: throw IllegalStateException("Not initialized")
        return dao.getById(id)?.toDomain(enc)
    }

    /**
     * 搜索必须在“解密后明文”上做（对应 C# SearchAccounts，
     * 大小写不敏感 contains；DB 里存的是密文，SQL LIKE 无意义）。
     */
    suspend fun search(query: String): List<Account> {
        val all = getAllDecrypted()
        if (query.isBlank()) return all
        return all.filter {
            it.accountName.contains(query, ignoreCase = true) ||
                it.accountKey.contains(query, ignoreCase = true) ||
                it.accountValue.contains(query, ignoreCase = true)
        }
    }

    /** 删除不要求加密器已初始化（requirement.md §9.3）。 */
    suspend fun deleteById(id: Int): Boolean = dao.deleteById(id) > 0

    /** 锁定会话（清空加密器）；切换数据库时调用，要求重新输入 Key/IV */
    fun markLocked() {
        encryptor = null
    }

    // ------------------------------------------------------------------
    // 同步专用访问器（密文实体级，供 data/sync/SyncEngine 使用；
    // 加密器保持私有，冲突副本解密经 getDecryptedById + addAccount）
    // ------------------------------------------------------------------

    /** 全部密文实体（不要求加密器已初始化） */
    suspend fun syncGetAll(): List<AccountEntity> = dao.getAll()

    /** 按 id 取密文实体 */
    suspend fun syncGetById(id: Int): AccountEntity? = dao.getById(id)

    /** 插入密文实体（id=0 自增），返回新行 id */
    suspend fun syncInsert(entity: AccountEntity): Long = dao.insert(entity)

    /** 按主键覆盖更新密文实体 */
    suspend fun syncUpdate(entity: AccountEntity) = dao.update(entity)

    /** 按 id 删除密文实体行 */
    suspend fun syncDelete(id: Int): Boolean = dao.deleteById(id) > 0
}

// ----------------------------------------------------------------------
// 领域模型 <-> 持久实体 转换（字段名对齐，requirement.md §9.2）
// ----------------------------------------------------------------------

private fun Account.toEntity(enc: AesEncryptor) = AccountEntity(
    id = id,
    accountCategory = accountCategory, // 不加密，明文
    accountName = enc.encrypt(accountName),
    accountKey = enc.encrypt(accountKey),
    accountValue = enc.encrypt(accountValue)
)

private fun AccountEntity.toDomain(enc: AesEncryptor) = Account(
    id = id,
    accountCategory = accountCategory,
    accountName = enc.decrypt(accountName),
    accountKey = enc.decrypt(accountKey),
    accountValue = enc.decrypt(accountValue)
)
