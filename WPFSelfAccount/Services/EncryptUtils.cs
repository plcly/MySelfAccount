using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AvaSlefAccount.Services;

public class EncryptUtils
{
    private static readonly string IV = "0123456789abcdef";

    private static byte[] GenerateKey(string key)
    {
        var keyByteArray = Encoding.UTF8.GetBytes(key);
        byte[] keyBytes;

        if (keyByteArray.Length <= 16)
        {
            keyBytes = new byte[16];
        }
        else if (keyByteArray.Length <= 24)
        {
            keyBytes = new byte[24];
        }
        else
        {
            keyBytes = new byte[32];
        }

        var len = Math.Min(keyByteArray.Length, keyBytes.Length);
        Array.Copy(keyByteArray, keyBytes, len);
        return keyBytes;
    }

    private static byte[] GenerateIV(string iv)
    {
        var ivByteArray = Encoding.UTF8.GetBytes(iv);
        var ivBytes = new byte[16];
        var len = Math.Min(ivByteArray.Length, ivBytes.Length);
        Array.Copy(ivByteArray, ivBytes, len);
        return ivBytes;
    }

    public static string ByteToHex(byte[] bytes)
    {
        var sb = new StringBuilder();
        foreach (var b in bytes)
        {
            sb.AppendFormat("{0:X2}", b);
        }
        return sb.ToString();
    }

    public static byte[] HexToByte(string text)
    {
        var numberChars = text.Length;
        var bytes = new byte[numberChars / 2];
        for (var i = 0; i < numberChars; i += 2)
        {
            bytes[i / 2] = Convert.ToByte(text.Substring(i, 2), 16);
        }
        return bytes;
    }

    public static string EncryptStringAES(
        string plainText,
        string key,
        CipherMode mode = CipherMode.ECB,
        string? iv = null,
        PaddingMode padding = PaddingMode.PKCS7)
    {
        iv ??= IV;
        if (string.IsNullOrEmpty(plainText))
        {
            throw new ArgumentNullException(nameof(plainText));
        }

        byte[] encrypted;
        using (var aes = Aes.Create())
        {
            aes.Mode = mode;
            aes.BlockSize = 128;
            aes.Padding = padding;
            aes.Key = GenerateKey(key);
            aes.IV = GenerateIV(iv);
            var encryptor = aes.CreateEncryptor(aes.Key, aes.IV);
            using var msEncrypt = new MemoryStream();
            using (var csEncrypt = new CryptoStream(msEncrypt, encryptor, CryptoStreamMode.Write))
            {
                using (var swEncrypt = new StreamWriter(csEncrypt))
                {
                    swEncrypt.Write(plainText);
                }

                encrypted = msEncrypt.ToArray();
            }
        }

        return ByteToHex(encrypted);
    }

    public static string DecryptStringAES(
        string encryptedString,
        string key,
        CipherMode mode = CipherMode.ECB,
        string? iv = null,
        PaddingMode padding = PaddingMode.PKCS7)
    {
        iv ??= IV;
        if (string.IsNullOrEmpty(encryptedString))
        {
            return string.Empty;
        }

        var cipherText = HexToByte(encryptedString);
        using var aes = Aes.Create();
        aes.Mode = mode;
        aes.BlockSize = 128;
        aes.Padding = padding;
        aes.Key = GenerateKey(key);
        aes.IV = GenerateIV(iv);
        var decryptor = aes.CreateDecryptor(aes.Key, aes.IV);
        using var msDecrypt = new MemoryStream(cipherText);
        using var csDecrypt = new CryptoStream(msDecrypt, decryptor, CryptoStreamMode.Read);
        // Use strict UTF-8 when decrypting so a key/IV mismatch that happens
        // to have valid AES padding is still rejected instead of surfacing as
        // replacement characters.
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        using var srDecrypt = new StreamReader(
            csDecrypt, strictUtf8, detectEncodingFromByteOrderMarks: false);
        return srDecrypt.ReadToEnd();
    }

    public static string MD5To32(string strs)
    {
        using var md5Hash = MD5.Create();
        return GetMd5Hash(md5Hash, strs);
    }

    private static string GetMd5Hash(MD5 md5Hash, string input)
    {
        var data = md5Hash.ComputeHash(Encoding.UTF8.GetBytes(input));
        var sBuilder = new StringBuilder();
        for (var i = 0; i < data.Length; i++)
        {
            sBuilder.Append(data[i].ToString("x2"));
        }
        return sBuilder.ToString();
    }
}
