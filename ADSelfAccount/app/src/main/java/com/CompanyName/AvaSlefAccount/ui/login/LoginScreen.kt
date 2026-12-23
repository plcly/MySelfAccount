package com.CompanyName.AvaSlefAccount.ui.login

import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.Settings
import android.provider.DocumentsContract
import android.provider.MediaStore
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.systemBarsPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.CompanyName.AvaSlefAccount.data.local.AccountDatabase
import com.CompanyName.AvaSlefAccount.R
import com.CompanyName.AvaSlefAccount.ui.theme.ADSelfAccountTheme
import kotlinx.coroutines.flow.receiveAsFlow

/**
 * 登录页（对应源 LoginView）：输入密钥 Key 与 IV，
 * 校验通过后 Repository 初始化完成并进入主页。
 *
 * Key/IV **不记住**：不做自动解锁、也不落盘，每次回到登录页都需重新输入。
 *
 * 左下角展示当前数据库文件名，点击可选择其他目录（如 Download）下的 .db 文件：
 * 文件不复制，直接按原路径打开；选择的文件路径会被记住，冷启动后继续沿用
 * （对应源 Settings.Instance.DbPath + 重建 AccountDbContext 的行为）。
 *
 * 库是明文 SQLite（与其他端复用同一个 .db），只能选未加密的库。
 */
@Composable
fun LoginScreen(
    onUnlocked: () -> Unit,
    onShowNoPermission: () -> Unit,
    viewModel: LoginViewModel = hiltViewModel()
) {
    val state by viewModel.uiState.collectAsStateWithLifecycle()
    val context = LocalContext.current

    LaunchedEffect(Unit) {
        viewModel.events.receiveAsFlow().collect { event ->
            when (event) {
                LoginEvent.NavigateToMain -> onUnlocked()
                is LoginEvent.ShowNoPermission -> onShowNoPermission()
            }
        }
    }

    val documentPicker = rememberLauncherForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) { result ->
        val picked = result.data?.data
        if (result.resultCode == Activity.RESULT_OK && picked != null) {
            viewModel.onDatabasePicked(picked)
        }
    }

    // 无论授权结果如何都尝试打开选择器：Android 11+ 凭 SAF 授权即可按路径访问，
    // 授权被拒时后续的“没有读取权限”提示会说明原因。
    val permissionRequest = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions()
    ) { documentPicker.launch(databasePickerIntent()) }

    // Android 11+ 按路径打开外部非媒体文件需要“所有文件访问”：该权限只能在本应用
    // 的专用设置页授予，授权回来后用户再点一次即可。
    val allFilesAccessRequest = rememberLauncherForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) {
        Toast.makeText(
            context,
            if (viewModel.needsAllFilesAccess()) "未授予所有文件访问，仍无法按路径打开外部 db" else "已授予，请再点一次浏览…",
            Toast.LENGTH_SHORT
        ).show()
    }

    val openDatabasePicker: () -> Unit = {
        try {
            val pendingPermissions = viewModel.pendingExternalPermissions()
            when {
                viewModel.needsAllFilesAccess() -> allFilesAccessRequest.launch(allFilesAccessIntent(context))
                pendingPermissions.isEmpty() -> documentPicker.launch(databasePickerIntent())
                else -> permissionRequest.launch(pendingPermissions)
            }
        } catch (_: ActivityNotFoundException) {
            Toast.makeText(context, "系统未提供文件选择器，无法选择其他数据库", Toast.LENGTH_SHORT).show()
        }
    }

    LoginContent(
        state = state,
        onKeyChange = viewModel::onKeyChange,
        onIvChange = viewModel::onIvChange,
        onUnlock = viewModel::unlock,
        onPickDatabase = openDatabasePicker,
        onUseDefaultDatabase = viewModel::useDefaultDatabase
    )
}

/**
 * ACTION_OPEN_DOCUMENT：单个文件选择（API 33+ 仍允许选 Download 里的单个文件，
 * 只是不能对整个 Download 目录授权）。MIME 类型故意用“全部”：db 文件常被
 * ContentResolver 报成 octet-stream，指定 sqlite 类型会选不到文件。
 */
/** 本应用“所有文件访问”开关页（Android 11+） */
private fun allFilesAccessIntent(context: android.content.Context): Intent =
    Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION).apply {
        data = Uri.fromParts("package", context.packageName, null)
    }

private fun databasePickerIntent(): Intent =
    Intent(Intent.ACTION_OPEN_DOCUMENT).apply {
        addCategory(Intent.CATEGORY_OPENABLE)
        type = "*/*"
        flags = Intent.FLAG_GRANT_READ_URI_PERMISSION or
            Intent.FLAG_GRANT_WRITE_URI_PERMISSION or
            Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            // 直接落在 Download 目录，减少用户翻找
            putExtra(DocumentsContract.EXTRA_INITIAL_URI, MediaStore.Downloads.EXTERNAL_CONTENT_URI)
        }
    }

@Composable
fun LoginContent(
    state: LoginUiState,
    onKeyChange: (String) -> Unit,
    onIvChange: (String) -> Unit,
    onUnlock: () -> Unit,
    onPickDatabase: () -> Unit,
    onUseDefaultDatabase: () -> Unit,
    modifier: Modifier = Modifier
) {
    var showDatabaseDialog by remember { mutableStateOf(false) }

    Box(modifier = modifier.fillMaxSize()) {
        Column(
            modifier = Modifier
                .align(Alignment.Center)
                .fillMaxWidth()
                .padding(horizontal = 24.dp),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            Text(
                text = stringResource(id = R.string.app_name),
                style = MaterialTheme.typography.headlineMedium,
                fontWeight = FontWeight.Bold
            )
            Text(
                text = "本地账户凭据管理器",
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )

            Spacer(Modifier.height(32.dp))

            OutlinedTextField(
                value = state.key,
                onValueChange = onKeyChange,
                label = { Text("密钥 Key") },
                singleLine = true,
                visualTransformation = PasswordVisualTransformation(),
                keyboardOptions = KeyboardOptions(
                    keyboardType = KeyboardType.Password,
                    imeAction = ImeAction.Next
                ),
                modifier = Modifier.fillMaxWidth()
            )

            Spacer(Modifier.height(12.dp))

            OutlinedTextField(
                value = state.iv,
                onValueChange = onIvChange,
                label = { Text("IV（16 字节）") },
                singleLine = true,
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done),
                modifier = Modifier.fillMaxWidth()
            )

            state.errorMessage?.let { message ->
                Spacer(Modifier.height(12.dp))
                Text(
                    text = message,
                    color = MaterialTheme.colorScheme.error,
                    style = MaterialTheme.typography.bodyMedium
                )
            }

            state.noticeMessage?.let { message ->
                Spacer(Modifier.height(12.dp))
                Text(
                    text = message,
                    color = MaterialTheme.colorScheme.primary,
                    style = MaterialTheme.typography.bodyMedium
                )
            }

            Spacer(Modifier.height(24.dp))

            Button(
                onClick = onUnlock,
                enabled = !state.isUnlocking &&
                    !state.isSwitchingDatabase &&
                    state.key.isNotEmpty() &&
                    state.iv.isNotEmpty(),
                modifier = Modifier.fillMaxWidth()
            ) {
                Text(
                    when {
                        state.isSwitchingDatabase -> "切换数据库中…"
                        state.isUnlocking -> "解锁中…"
                        else -> "解锁"
                    }
                )
            }
        }

        // 左下角：当前数据库 + 选择入口
        TextButton(
            onClick = { showDatabaseDialog = true },
            enabled = !state.isSwitchingDatabase,
            modifier = Modifier
                .align(Alignment.BottomStart)
                .systemBarsPadding()
                .widthIn(max = 280.dp)
                .padding(8.dp)
        ) {
            Text(
                text = "数据库：" + state.dbDisplayName,
                style = MaterialTheme.typography.labelLarge,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
        }

        if (showDatabaseDialog) {
            DatabasePickerDialog(
                state = state,
                onDismiss = { showDatabaseDialog = false },
                onBrowse = {
                    showDatabaseDialog = false
                    onPickDatabase()
                },
                onUseDefault = {
                    showDatabaseDialog = false
                    onUseDefaultDatabase()
                }
            )
        }
    }
}

/** 数据库选择弹窗：展示当前库路径 + 浏览其他目录 + 恢复默认库 */
@Composable
private fun DatabasePickerDialog(
    state: LoginUiState,
    onDismiss: () -> Unit,
    onBrowse: () -> Unit,
    onUseDefault: () -> Unit
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("选择数据库") },
        text = {
            Column {
                Text(
                    text = "当前数据库：${state.dbDisplayName}",
                    style = MaterialTheme.typography.bodyMedium,
                    fontWeight = FontWeight.Medium
                )
                Spacer(Modifier.height(4.dp))
                Text(
                    text = state.dbPath,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                Spacer(Modifier.height(12.dp))
                Text(
                    text = "可选择 Download 等其他目录里的 .db 文件（需为未加密的明文 SQLite）：不复制文件，"
                        + "直接按原路径打开；切换后立即生效，并需要重新输入 Key 与 IV。",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
            }
        },
        confirmButton = {
            TextButton(onClick = onBrowse) { Text("浏览…") }
        },
        dismissButton = {
            if (state.dbIsDefault) {
                TextButton(onClick = onDismiss) { Text("关闭") }
            } else {
                TextButton(onClick = onUseDefault) { Text("恢复默认库") }
            }
        }
    )
}

@Preview(showBackground = true)
@Composable
private fun LoginContentPreview() {
    ADSelfAccountTheme {
        LoginContent(
            state = LoginUiState(
                key = "my-secret-key",
                errorMessage = "Key, IV 错误，请重试!",
                dbPath = "/data/data/com.CompanyName.AvaSlefAccount/databases/${AccountDatabase.DB_NAME}",
                dbDisplayName = AccountDatabase.DB_NAME
            ),
            onKeyChange = {},
            onIvChange = {},
            onUnlock = {},
            onPickDatabase = {},
            onUseDefaultDatabase = {}
        )
    }
}
