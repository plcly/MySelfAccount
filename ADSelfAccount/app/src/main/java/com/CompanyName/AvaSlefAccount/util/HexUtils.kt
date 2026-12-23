package com.CompanyName.AvaSlefAccount.util

/**
 * 十六进制互转，与 C# EncryptUtils.ByteToHex / HexToByte 字节级对齐：
 * - 输出为大写十六进制（对应 C# `sb.AppendFormat("{0:X2}", b)`）
 * - 输入兼容大小写十六进制字符
 */
object HexUtils {
    private val HEX_CHARS = "0123456789ABCDEF".toCharArray()

    fun toHex(bytes: ByteArray): String {
        val sb = StringBuilder(bytes.size * 2)
        for (b in bytes) {
            val v = b.toInt() and 0xFF
            sb.append(HEX_CHARS[v ushr 4])
            sb.append(HEX_CHARS[v and 0x0F])
        }
        return sb.toString()
    }

    fun fromHex(text: String): ByteArray {
        if (text.isEmpty()) return ByteArray(0)
        if (text.length % 2 != 0) {
            // C# Convert.ToByte(hex, 16) 对奇数长度串同样会抛异常
            throw NumberFormatException("Hex string has odd length: ${text.length}")
        }
        val bytes = ByteArray(text.length / 2)
        for (i in bytes.indices) {
            val hi = Character.digit(text[i * 2], 16)
            val lo = Character.digit(text[i * 2 + 1], 16)
            if (hi == -1 || lo == -1) {
                throw NumberFormatException("Invalid hex character in: $text")
            }
            bytes[i] = ((hi shl 4) or lo).toByte()
        }
        return bytes
    }
}
