package com.CompanyName.AvaSlefAccount.data.crypto

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 与 C# EncryptUtils 的字节级对齐测试。
 * 期望向量用 .NET（与 C# 同一加密栈）对 plaintext="test"、
 * iv="0123456789abcdef" 计算得出，Kotlin 输出必须完全一致。
 */
class AesEncryptorTest {

    @Test
    fun matchesCSharpVectorKey16Bytes() {
        val encryptor = AesEncryptor("1234567890123456", "0123456789abcdef")
        assertEquals("88649CA60BBD450236E907D4FD9ACC6A", encryptor.encrypt("test"))
        assertEquals("test", encryptor.decrypt("88649CA60BBD450236E907D4FD9ACC6A"))
    }

    @Test
    fun matchesCSharpVectorKey25Bytes() {
        // 25 字节密钥 → 256 位分支（C# else 分支）
        val encryptor = AesEncryptor("1234567890123456789012345", "0123456789abcdef")
        assertEquals("3577B46E11E44473703D31CF51700606", encryptor.encrypt("test"))
        assertEquals("test", encryptor.decrypt("3577B46E11E44473703D31CF51700606"))
    }

    @Test
    fun keySizeDerivationMatchesCSharpGenerateKey() {
        assertEquals(16, AesEncryptor.generateKey("1234567890123456").size)      // ≤16 → 128 位
        assertEquals(16, AesEncryptor.generateKey("a").size)                     // 长度 1 → 补 0 到 16
        assertEquals(24, AesEncryptor.generateKey("123456789012345678901234").size) // 24 → 192 位
        assertEquals(24, AesEncryptor.generateKey("12345678901234567").size)     // 17–24 → 192 位
        assertEquals(32, AesEncryptor.generateKey("1234567890123456789012345").size) // >24 → 256 位
        assertEquals(32, AesEncryptor.generateKey("a".repeat(40)).size)          // 超长仍走 256 位分支，取前 32 字节
    }

    @Test
    fun ivDerivationPadsAndTruncatesTo16() {
        assertEquals(16, AesEncryptor.generateIV("0123456789abcdef").size)
        assertEquals(16, AesEncryptor.generateIV("abc").size)
        assertEquals(16, AesEncryptor.generateIV("x".repeat(30)).size)
    }

    @Test
    fun encryptOutputIsUppercaseHexAndRoundTripsUnicode() {
        val encryptor = AesEncryptor("短密钥", "0123456789abcdef")
        val plain = "中文密码 P@ssw0rd!"
        val hex = encryptor.encrypt(plain)
        assertTrue("hex output expected: $hex", hex.matches(Regex("^[0-9A-F]+$")))
        assertEquals(0, hex.length % 32) // 16 字节分组
        assertEquals(plain, encryptor.decrypt(hex))
    }

    @Test
    fun decryptEmptyReturnsEmptyLikeCSharp() {
        val encryptor = AesEncryptor("1234567890123456", "0123456789abcdef")
        assertEquals("", encryptor.decrypt(""))
    }

    @Test(expected = IllegalArgumentException::class)
    fun encryptEmptyThrowsLikeCSharp() {
        // C#: throw new ArgumentNullException("plainText")
        AesEncryptor("1234567890123456", "0123456789abcdef").encrypt("")
    }

    @Test
    fun wrongKeyCannotRecoverPlaintext() {
        val cipherHex = AesEncryptor("aaaaaaaaaaaaaaaa", "0123456789abcdef").encrypt("secret")
        val result = runCatching { AesEncryptor("bbbbbbbbbbbbbbbb", "0123456789abcdef").decrypt(cipherHex) }
        // 要么抛 BadPaddingException，要么解出乱码，但绝不能等于明文
        assertTrue(result.isFailure || result.getOrNull() != "secret")
    }
}
