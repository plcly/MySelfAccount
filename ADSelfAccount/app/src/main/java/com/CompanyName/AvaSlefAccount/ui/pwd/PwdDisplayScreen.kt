package com.CompanyName.AvaSlefAccount.ui.pwd

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.os.Build
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.material3.Card
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.CompanyName.AvaSlefAccount.data.model.Account
import com.CompanyName.AvaSlefAccount.ui.theme.ADSelfAccountTheme
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.launch

/**
 * 密码详情页（对应源 PwdDisplayView）：明文展示 + 显示/隐藏切换 + 复制。
 * 加分项：复制后 30 秒自动清理剪贴板（requirement.md §7.2）。
 */
@Composable
fun PwdDisplayScreen(
    onBack: () -> Unit,
    onEdit: (Int) -> Unit,
    viewModel: PwdDisplayViewModel = hiltViewModel()
) {
    val state by viewModel.uiState.collectAsStateWithLifecycle()
    val context = LocalContext.current
    val scope = rememberCoroutineScope()

    LaunchedEffect(Unit) {
        viewModel.events.receiveAsFlow().collect { event ->
            when (event) {
                is PwdDisplayEvent.CopyToClipboard -> {
                    copyToClipboard(context, event.text)
                    // 30s 后若剪贴板内容仍是本次复制的值，则清空
                    scope.launch {
                        delay(CLIPBOARD_CLEAR_DELAY_MS)
                        if (currentClipboardText(context) == event.text) {
                            copyToClipboard(context, "")
                        }
                    }
                }

                is PwdDisplayEvent.LoadFailed -> onBack()
            }
        }
    }

    if (!state.isLoaded) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            CircularProgressIndicator()
        }
        return
    }

    PwdDisplayContent(
        account = requireNotNull(state.account),
        showKey = state.showAccountKey,
        showValue = state.showAccountValue,
        onToggleKey = viewModel::toggleKeyVisibility,
        onToggleValue = viewModel::toggleValueVisibility,
        onCopyKey = viewModel::copyKey,
        onCopyValue = viewModel::copyValue,
        onBack = onBack,
        onEdit = { onEdit(viewModel.accountId) }
    )
}

@Composable
fun PwdDisplayContent(
    account: Account,
    showKey: Boolean,
    showValue: Boolean,
    onToggleKey: () -> Unit,
    onToggleValue: () -> Unit,
    onCopyKey: () -> Unit,
    onCopyValue: () -> Unit,
    onBack: () -> Unit,
    onEdit: () -> Unit,
    modifier: Modifier = Modifier
) {
    Column(
        modifier = modifier
            .fillMaxSize()
            .padding(24.dp)
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = "账户详情",
                style = MaterialTheme.typography.headlineSmall,
                modifier = Modifier.weight(1f)
            )
            TextButton(onClick = onEdit) { Text("编辑") }
            Spacer(Modifier.width(4.dp))
            TextButton(onClick = onBack) { Text("返回") }
        }

        Spacer(Modifier.height(16.dp))

        Card(modifier = Modifier.fillMaxWidth()) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp)
            ) {
                LabeledValueRow(label = "分类", value = account.accountCategory)
                LabeledValueRow(label = "名称", value = account.accountName)
                SecretValueRow(
                    label = "Key",
                    value = account.accountKey,
                    visible = showKey,
                    onToggleVisibility = onToggleKey,
                    onCopy = onCopyKey
                )
                SecretValueRow(
                    label = "Value",
                    value = account.accountValue,
                    visible = showValue,
                    onToggleVisibility = onToggleValue,
                    onCopy = onCopyValue
                )
            }
        }

        Spacer(Modifier.height(12.dp))
        Text(
            text = "复制的内容将在 30 秒后自动清理",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant
        )
    }
}

@Composable
private fun LabeledValueRow(label: String, value: String) {
    Column {
        Text(
            text = label,
            style = MaterialTheme.typography.labelMedium,
            color = MaterialTheme.colorScheme.primary
        )
        Spacer(Modifier.height(2.dp))
        Text(
            text = value,
            style = MaterialTheme.typography.bodyLarge,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis
        )
    }
}

@Composable
private fun SecretValueRow(
    label: String,
    value: String,
    visible: Boolean,
    onToggleVisibility: () -> Unit,
    onCopy: () -> Unit
) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            Text(
                text = label,
                style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.primary
            )
            Spacer(Modifier.height(2.dp))
            Text(
                text = if (visible) value else MASK,
                style = MaterialTheme.typography.bodyLarge,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis
            )
        }
        Spacer(Modifier.width(8.dp))
        // 本项目的 material-icons-core 不含 Visibility/ContentCopy，
        // 改用文字按钮，语义更直白
        TextButton(onClick = onToggleVisibility) {
            Text(text = if (visible) "隐藏" else "显示")
        }
        TextButton(onClick = onCopy) { Text("复制") }
    }
}

private const val MASK = "••••••••"
private const val CLIPBOARD_CLEAR_DELAY_MS = 30_000L

private fun copyToClipboard(context: Context, text: String) {
    val clipboard = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
    clipboard.setPrimaryClip(ClipData.newPlainText("credential", text))
}

@Suppress("DEPRECATION")
private fun currentClipboardText(context: Context): String? {
    val clipboard = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
    val clip = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
        clipboard.primaryClip
    } else {
        clipboard.primaryClip
    }
    return clip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.text?.toString()
}

@Preview(showBackground = true)
@Composable
private fun PwdDisplayContentPreview() {
    ADSelfAccountTheme {
        PwdDisplayContent(
            account = Account(1, "邮箱", "zhang@test.com", "zhang", "P@ssw0rd-1"),
            showKey = true,
            showValue = false,
            onToggleKey = {},
            onToggleValue = {},
            onCopyKey = {},
            onCopyValue = {},
            onBack = {},
            onEdit = {}
        )
    }
}
