package com.companyname.adselfaccount

import android.app.Application
import dagger.hilt.android.HiltAndroidApp

/**
 * Hilt 入口。数据库是明文 SQLite（多端复用同一个 .db），无需加载 SQLCipher 本地库。
 */
@HiltAndroidApp
class ADSelfAccountApplication : Application()
