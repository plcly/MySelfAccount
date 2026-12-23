package com.CompanyName.AvaSlefAccount

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import com.CompanyName.AvaSlefAccount.ui.navigation.AppNavGraph
import com.CompanyName.AvaSlefAccount.ui.theme.ADSelfAccountTheme
import dagger.hilt.android.AndroidEntryPoint

/**
 * 唯一 Activity：主题包裹 + 导航图（对应源 MainWindow + ViewLocator）。
 */
@AndroidEntryPoint
class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            ADSelfAccountTheme {
                AppNavGraph()
            }
        }
    }
}
