package com.CompanyName.AvaSlefAccount.data.crypto

import android.content.Context
import android.content.SharedPreferences
import android.os.Build
import android.util.Base64
import androidx.annotation.RequiresApi
import dagger.hilt.android.qualifiers.ApplicationContext
import java.security.KeyStore
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import javax.inject.Inject
import javax.inject.Singleton

/**
 * 敏感材料的 Keystore 保护存储（requirement.md §6.3）：
 * - 用户账户密钥/IV：**已停用自动记忆**——每次进入登录页都要求手动输入 Key/IV，
 *   旧版本写入的 `user_keyiv_wrapped` 会在冷启动时一次性清除（见 [purgeStoredUserCredentials]）；
 * - SQLCipher 库口令（[getOrCreateDbPassphrase]）：**已停用**——数据库改为明文 SQLite
 *   以便多端复用同一个 .db，旧版本写入的 `db_passphrase_wrapped` 仅作为残留数据存在。
 *
 * 注意：登录页左下角选择的数据库**路径**由 `DatabasePathStore` 单独持久化，与本类无关，
 * 因此取消密码记忆不影响“记住上次选择的文件”。
 *
 * 落盘内容一律为 “Keystore AES/GCM 包裹后的 Base64”。Android Keystore 硬件密钥
 * 仅在 API 23+ 完整可用；API 21/22 退化为随机值直存（仍非硬编码）。
 */
@Singleton
class KeyIvStore @Inject constructor(
    @ApplicationContext private val context: Context
) {
    private val prefs: SharedPreferences = context.getSharedPreferences(
        PREFS_NAME, Context.MODE_PRIVATE
    )

    /**
     * 取得（或首次生成并持久化）SQLCipher 口令。
     *
     * @deprecated 数据库已取消库级加密（明文 .db 供多端复用），[DatabaseHolder] 不再调用；
     * 保留仅供历史数据参考与可能的回退。
     */
    @Deprecated("数据库已改为明文 SQLite，不再需要 SQLCipher 口令")
    @Synchronized
    fun getOrCreateDbPassphrase(): ByteArray {
        val stored = prefs.getString(KEY_DB_WRAPPED, null)
        if (stored != null) {
            try {
                return unwrapBytes(Base64.decode(stored, Base64.DEFAULT))
            } catch (e: Exception) {
                // Keystore 条目丢失（备份恢复/重置）：丢弃旧包裹重新生成，避免启动崩溃
                prefs.edit().remove(KEY_DB_WRAPPED).apply()
            }
        }
        val passphrase = ByteArray(DB_PASSPHRASE_SIZE).also { SecureRandom().nextBytes(it) }
        persist(KEY_DB_WRAPPED, wrapBytes(passphrase))
        return passphrase
    }

    /**
     * @deprecated 已取消密码记忆：每次解锁都要求手动输入 Key/IV，不再落盘。
     * 保留仅供历史数据参考与可能的回退。
     */
    @Deprecated("已取消密码记忆，不再保存用户密钥/IV")
    fun saveUserCredentials(key: String, iv: String) {
        val payload = key + SEPARATOR + iv
        persist(KEY_USER_WRAPPED, wrapBytes(payload.toByteArray(Charsets.UTF_8)))
    }

    /**
     * @deprecated 已取消密码记忆：登录页不再读取已保存的凭据做自动解锁。
     */
    @Deprecated("已取消密码记忆，不再读取用户密钥/IV")
    fun loadUserCredentials(): Pair<String, String>? {
        val stored = prefs.getString(KEY_USER_WRAPPED, null) ?: return null
        return try {
            val payload = String(
                unwrapBytes(Base64.decode(stored, Base64.DEFAULT)),
                Charsets.UTF_8
            )
            val idx = payload.indexOf(SEPARATOR)
            if (idx < 0) null else payload.substring(0, idx) to payload.substring(idx + 1)
        } catch (e: Exception) {
            null
        }
    }

    /**
     * 一次性清除历史版本保存的用户凭据（升级后不再记住密码，避免旧密文长期残留）。
     * 只删用户凭据键，不动 Keystore 主密钥与库口令等历史记录。
     */
    fun purgeStoredUserCredentials() {
        if (prefs.contains(KEY_USER_WRAPPED)) clearUserCredentials()
    }

    fun clearUserCredentials() {
        prefs.edit().remove(KEY_USER_WRAPPED).apply()
    }

    // ------------------------------------------------------------------
    // Keystore wrap / unwrap
    // ------------------------------------------------------------------

    private fun persist(prefsKey: String, wrapped: ByteArray) {
        prefs.edit()
            .putString(prefsKey, Base64.encodeToString(wrapped, Base64.NO_WRAP))
            .apply()
    }

    private fun wrapBytes(data: ByteArray): ByteArray {
        val key = keystoreKeyOrNull() ?: return data // API 21/22：直存随机/UTF8 材料
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.ENCRYPT_MODE, key)
        // 未显式指定 IV 时 Keystore 自行生成，cipher.iv 取回后前置存放
        return cipher.iv + cipher.doFinal(data)
    }

    private fun unwrapBytes(wrapped: ByteArray): ByteArray {
        val key = keystoreKeyOrNull() ?: return wrapped
        val iv = wrapped.copyOfRange(0, GCM_IV_LENGTH)
        val cipherText = wrapped.copyOfRange(GCM_IV_LENGTH, wrapped.size)
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(GCM_TAG_LENGTH_BITS, iv))
        return cipher.doFinal(cipherText)
    }

    private fun keystoreKeyOrNull(): SecretKey? {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.M) return null
        return try {
            getOrCreateKeystoreKey()
        } catch (e: Exception) {
            // Keystore 暂不可用（如设备刚开机锁屏）：不崩溃，登录页会要求手动输入
            null
        }
    }

    @RequiresApi(Build.VERSION_CODES.M)
    private fun getOrCreateKeystoreKey(): SecretKey {
        val keyStore = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
        (keyStore.getEntry(KEYSTORE_ALIAS, null) as? KeyStore.SecretKeyEntry)
            ?.let { return it.secretKey }

        val key = KeyGenerator.getInstance(KEY_ALGORITHM, ANDROID_KEYSTORE).apply {
            init(
                android.security.keystore.KeyGenParameterSpec.Builder(
                    KEYSTORE_ALIAS,
                    android.security.keystore.KeyProperties.PURPOSE_ENCRYPT or
                        android.security.keystore.KeyProperties.PURPOSE_DECRYPT
                )
                    .setBlockModes(android.security.keystore.KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(
                        android.security.keystore.KeyProperties.ENCRYPTION_PADDING_NONE
                    )
                    .setKeySize(256)
                    .build()
            )
        }.generateKey()
        keyStore.setEntry(KEYSTORE_ALIAS, KeyStore.SecretKeyEntry(key), null)
        return key
    }

    companion object {
        private const val PREFS_NAME = "ava_slef_account_keystore"
        private const val KEY_DB_WRAPPED = "db_passphrase_wrapped"
        private const val KEY_USER_WRAPPED = "user_keyiv_wrapped"
        private const val KEYSTORE_ALIAS = "ava_slef_account_master"
        private const val ANDROID_KEYSTORE = "AndroidKeyStore"
        private const val KEY_ALGORITHM = "AES"
        private const val TRANSFORMATION = "AES/GCM/NoPadding"
        private const val GCM_IV_LENGTH = 12
        private const val GCM_TAG_LENGTH_BITS = 128
        private const val DB_PASSPHRASE_SIZE = 32
        private const val SEPARATOR = "\u0000"
    }
}
