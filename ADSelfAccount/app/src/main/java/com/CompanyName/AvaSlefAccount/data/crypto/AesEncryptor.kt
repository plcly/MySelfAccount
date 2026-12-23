package com.CompanyName.AvaSlefAccount.data.crypto

import com.CompanyName.AvaSlefAccount.util.HexUtils
import java.nio.charset.StandardCharsets
import javax.crypto.Cipher
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * AES/CBC/PKCS7(=JCA PKCS5Padding) + 大写十六进制编码。
 * 必须与 C# EncryptUtils.EncryptStringAES / DecryptStringAES 输出完全一致，
 * 否则已有密文无法解密。
 *
 * 实例持有会话密钥（每次解锁创建），不是单例。
 */
class AesEncryptor(key: String, iv: String) {

    private val keySpec = SecretKeySpec(generateKey(key), HEADLINE_ALGORITHM)
    private val ivSpec = IvParameterSpec(generateIV(iv))

    /**
     * 加密为十六进制字符串。空串按 C# ArgumentNullException 语义拒绝。
     */
    fun encrypt(plainText: String): String {
        if (plainText.isEmpty()) {
            // C#: throw new ArgumentNullException("plainText")
            throw IllegalArgumentException("plainText must not be empty")
        }
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.ENCRYPT_MODE, keySpec, ivSpec)
        val encrypted = cipher.doFinal(plainText.toByteArray(StandardCharsets.UTF_8))
        return HexUtils.toHex(encrypted)
    }

    /**
     * 解密十六进制密文。空串按 C# 语义返回空串；
     * 错误密钥/IV 时 doFinal 抛异常（BadPaddingException 等）由调用方捕获。
     */
    fun decrypt(hexText: String): String {
        if (hexText.isEmpty()) return ""
        val cipherText = HexUtils.fromHex(hexText)
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.DECRYPT_MODE, keySpec, ivSpec)
        return String(cipher.doFinal(cipherText), StandardCharsets.UTF_8)
    }

    companion object {
        const val DEFAULT_IV = "0123456789abcdef"
        private const val HEADLINE_ALGORITHM = "AES"

        /** JCA 的 PKCS5Padding 在 AES（16 字节块）下等价于 C# 的 PKCS7 */
        private const val TRANSFORMATION = "AES/CBC/PKCS5Padding"

        /**
         * 密钥长度自适应（对齐 C# GenerateKey）：
         * ≤16 字节 → 128 位；17–24 → 192 位；>24 → 256 位。
         * 不足补 0x00，超长截断。
         */
        internal fun generateKey(key: String): ByteArray {
            val keyByteArray = key.toByteArray(StandardCharsets.UTF_8)
            val targetSize = when {
                keyByteArray.size <= 16 -> 16
                keyByteArray.size <= 24 -> 24
                else -> 32
            }
            val keyBytes = ByteArray(targetSize)
            val len = minOf(keyByteArray.size, targetSize)
            System.arraycopy(keyByteArray, 0, keyBytes, 0, len)
            return keyBytes
        }

        /** IV 固定 16 字节：不足补 0x00，超长截断（对齐 C# GenerateIV） */
        internal fun generateIV(iv: String): ByteArray {
            val ivByteArray = iv.toByteArray(StandardCharsets.UTF_8)
            val ivBytes = ByteArray(16)
            val len = minOf(ivByteArray.size, ivBytes.size)
            System.arraycopy(ivByteArray, 0, ivBytes, 0, len)
            return ivBytes
        }
    }
}
