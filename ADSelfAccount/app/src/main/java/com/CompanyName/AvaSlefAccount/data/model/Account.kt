package com.CompanyName.AvaSlefAccount.data.model

/**
 * 领域模型：解密后的明文形态（对齐源 Models/Account.cs 的语义字段）。
 * 持久化密文形态见 data/local/entity/AccountEntity。
 */
data class Account(
    val id: Int = 0,
    val accountCategory: String = "",
    val accountName: String = "",
    val accountKey: String = "",
    val accountValue: String = ""
)
