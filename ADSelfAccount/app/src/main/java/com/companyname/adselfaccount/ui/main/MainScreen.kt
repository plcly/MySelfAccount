package com.companyname.adselfaccount.ui.main

import android.content.pm.PackageManager
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Clear
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Card
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExtendedFloatingActionButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.companyname.adselfaccount.data.model.Account
import com.companyname.adselfaccount.ui.theme.ADSelfAccountTheme
import kotlinx.coroutines.flow.receiveAsFlow

/**
 * 主页（对应源 MainView）：账户卡片列表 + 明文搜索过滤 + FAB 新增。
 * 点击条目 → 密码详情页；长按条目 → 删除确认对话框。
 */
@Composable
fun MainScreen(
    onAdd: () -> Unit,
    onView: (Int) -> Unit,
    onNavigateToLogin: () -> Unit,
    viewModel: MainViewModel = hiltViewModel()
) {
    val state by viewModel.uiState.collectAsStateWithLifecycle()

    // Android 16+（API 36）：访问局域网服务器需要运行时权限 ACCESS_LOCAL_NETWORK；
    // 低版本无此权限，直接同步。常量在 API 37 才加入 Manifest，这里用字符串字面量避免 lint 告警
    val context = LocalContext.current
    val localNetworkPermission = "android.permission.ACCESS_LOCAL_NETWORK"
    val localNetworkPermissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { granted ->
        if (granted) viewModel.syncNow() else viewModel.onLocalNetworkDenied()
    }
    val onSync: () -> Unit = {
        if ((Build.VERSION.SDK_INT >= 36) &&
            (ContextCompat.checkSelfPermission(context, localNetworkPermission) !=
                PackageManager.PERMISSION_GRANTED)
        ) {
            localNetworkPermissionLauncher.launch(localNetworkPermission)
        } else {
            viewModel.syncNow()
        }
    }

    LaunchedEffect(Unit) {
        viewModel.events.receiveAsFlow().collect { event ->
            when (event) {
                MainEvent.NavigateToLogin -> onNavigateToLogin()
            }
        }
    }

    MainContent(
        state = state,
        onAdd = onAdd,
        onQueryChange = viewModel::onQueryChange,
        onClearQuery = viewModel::clearQuery,
        onItemClick = onView,
        onDelete = viewModel::delete,
        onDismissError = viewModel::dismissError,
        syncState = state.sync,
        onSync = onSync,
        onSaveSyncSettings = viewModel::saveSyncSettings,
        onResetSyncLink = viewModel::resetSyncLink,
        onDismissSyncMessage = viewModel::dismissSyncMessage
    )
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
fun MainContent(
    state: MainUiState,
    onAdd: () -> Unit,
    onQueryChange: (String) -> Unit,
    onClearQuery: () -> Unit,
    onItemClick: (Int) -> Unit,
    onDelete: (Int) -> Unit,
    onDismissError: () -> Unit,
    syncState: SyncUiState = SyncUiState(),
    onSync: () -> Unit = {},
    onSaveSyncSettings: (String, String) -> Unit = { _, _ -> },
    onResetSyncLink: () -> Unit = {},
    onDismissSyncMessage: () -> Unit = {},
    modifier: Modifier = Modifier
) {
    var pendingDelete by remember { mutableStateOf<Account?>(null) }
    var showSyncSettings by rememberSaveable { mutableStateOf(false) }

    Scaffold(
        modifier = modifier,
        floatingActionButton = {
            ExtendedFloatingActionButton(
                onClick = onAdd,
                icon = { Icon(Icons.Default.Add, contentDescription = null) },
                text = { Text("新增") }
            )
        }
    ) { innerPadding ->
        Column(
            modifier = Modifier
                .padding(innerPadding)
                .fillMaxSize()
                .padding(horizontal = 16.dp)
        ) {
            Spacer(Modifier.height(20.dp))

            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier.fillMaxWidth()
            ) {
                Text("账户管理", style = MaterialTheme.typography.headlineSmall)
                Spacer(Modifier.weight(1f))
                IconButton(onClick = onSync, enabled = !syncState.isSyncing) {
                    if (syncState.isSyncing) {
                        CircularProgressIndicator(modifier = Modifier.height(20.dp), strokeWidth = 2.dp)
                    } else {
                        Icon(Icons.Default.Refresh, contentDescription = "同步")
                    }
                }
                IconButton(onClick = { showSyncSettings = true }) {
                    Icon(Icons.Default.Settings, contentDescription = "同步设置")
                }
            }

            syncState.lastMessage?.let { message ->
                Spacer(Modifier.height(4.dp))
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = message,
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.weight(1f)
                    )
                    IconButton(onClick = onDismissSyncMessage) {
                        Icon(
                            Icons.Default.Clear,
                            contentDescription = "关闭提示",
                            modifier = Modifier.height(16.dp)
                        )
                    }
                }
            }

            Spacer(Modifier.height(12.dp))

            OutlinedTextField(
                value = state.query,
                onValueChange = onQueryChange,
                placeholder = { Text("搜索内容") },
                singleLine = true,
                leadingIcon = { Icon(Icons.Default.Search, contentDescription = null) },
                trailingIcon = {
                    if (state.query.isNotEmpty()) {
                        IconButton(onClick = onClearQuery) {
                            Icon(Icons.Default.Clear, contentDescription = "清除")
                        }
                    }
                },
                modifier = Modifier.fillMaxWidth()
            )

            state.errorMessage?.let { message ->
                Spacer(Modifier.height(8.dp))
                Text(
                    text = message,
                    color = MaterialTheme.colorScheme.error,
                    style = MaterialTheme.typography.bodyMedium
                )
            }

            Spacer(Modifier.height(12.dp))

            when {
                state.isLoading -> {
                    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        CircularProgressIndicator()
                    }
                }

                state.accounts.isEmpty() -> {
                    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        Text(
                            text = if (state.query.isBlank()) "暂无账户，点击右下角新增" else "未找到匹配账户",
                            color = MaterialTheme.colorScheme.onSurfaceVariant
                        )
                    }
                }

                else -> {
                    LazyColumn(
                        modifier = Modifier.fillMaxSize(),
                        verticalArrangement = Arrangement.spacedBy(8.dp),
                        contentPadding = PaddingValues(bottom = 88.dp)
                    ) {
                        items(state.accounts, key = { it.id }) { account ->
                            Card(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .combinedClickable(
                                        onClick = { onItemClick(account.id) },
                                        onLongClick = { pendingDelete = account }
                                    )
                            ) {
                                Column(Modifier.padding(16.dp)) {
                                    if (account.accountCategory.isNotBlank()) {
                                        Text(
                                            text = account.accountCategory,
                                            style = MaterialTheme.typography.labelMedium,
                                            color = MaterialTheme.colorScheme.primary
                                        )
                                    }
                                    Text(
                                        text = account.accountName,
                                        style = MaterialTheme.typography.titleMedium,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis
                                    )
                                    Spacer(Modifier.height(4.dp))
                                    Text(
                                        text = "Key: ${account.accountKey}",
                                        style = MaterialTheme.typography.bodyMedium,
                                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    pendingDelete?.let { account ->
        AlertDialog(
            onDismissRequest = { pendingDelete = null },
            title = { Text("删除账户") },
            text = { Text("确定删除「${account.accountName}」吗？此操作不可恢复。") },
            confirmButton = {
                TextButton(
                    onClick = {
                        pendingDelete = null
                        onDelete(account.id)
                    }
                ) {
                    Text("删除", color = MaterialTheme.colorScheme.error)
                }
            },
            dismissButton = {
                TextButton(onClick = { pendingDelete = null }) { Text("取消") }
            }
        )
    }

    if (showSyncSettings) {
        SyncSettingsDialog(
            initialBaseUrl = syncState.baseUrl,
            initialToken = syncState.token,
            isSyncing = syncState.isSyncing,
            onDismiss = { showSyncSettings = false },
            onSave = { url, token ->
                onSaveSyncSettings(url, token)
                showSyncSettings = false
            },
            onResetSyncLink = {
                onResetSyncLink()
                showSyncSettings = false
            }
        )
    }
}

/** 同步设置：服务器地址（局域网 http://<主机>:5185）与 X-Sync-Token。 */
@Composable
private fun SyncSettingsDialog(
    initialBaseUrl: String,
    initialToken: String,
    isSyncing: Boolean,
    onDismiss: () -> Unit,
    onSave: (String, String) -> Unit,
    onResetSyncLink: () -> Unit
) {
    var baseUrl by rememberSaveable { mutableStateOf(initialBaseUrl) }
    var token by rememberSaveable { mutableStateOf(initialToken) }
    var showResetConfirm by rememberSaveable { mutableStateOf(false) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("同步设置") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                OutlinedTextField(
                    value = baseUrl,
                    onValueChange = { baseUrl = it },
                    label = { Text("服务器地址") },
                    placeholder = { Text("http://192.168.1.10:5185") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                OutlinedTextField(
                    value = token,
                    onValueChange = { token = it },
                    label = { Text("同步 Token") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                Text(
                    text = "Token 来自 SelfAccountAPI 数据目录的 api-token.txt（或环境变量 SELFACCOUNT_SYNC_TOKEN）。仅可信局域网使用。",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                TextButton(
                    onClick = { showResetConfirm = true },
                    enabled = !isSyncing,
                    contentPadding = PaddingValues(0.dp)
                ) {
                    Text("重置同步关联")
                }
            }
        },
        confirmButton = {
            TextButton(
                onClick = { onSave(baseUrl.trim(), token.trim()) },
                enabled = baseUrl.isNotBlank() && token.isNotBlank()
            ) {
                Text("保存")
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text("取消") }
        }
    )

    if (showResetConfirm) {
        AlertDialog(
            onDismissRequest = { showResetConfirm = false },
            title = { Text("重置同步关联") },
            text = {
                Text(
                    "重置同步关联只会清除本机的服务端同步库标识（vaultId）与记录映射，" +
                        "不会删除任何本地账户，也不会清理服务器数据。\n" +
                        "下次同步会重新建立关联。\n\n确定继续吗？"
                )
            },
            confirmButton = {
                TextButton(
                    onClick = {
                        showResetConfirm = false
                        onResetSyncLink()
                    },
                    enabled = !isSyncing
                ) {
                    Text("确定")
                }
            },
            dismissButton = {
                TextButton(onClick = { showResetConfirm = false }) { Text("取消") }
            }
        )
    }
}

@Preview(showBackground = true)
@Composable
private fun MainContentPreview() {
    ADSelfAccountTheme {
        MainContent(
            state = MainUiState(
                accounts = listOf(
                    Account(1, "邮箱", "zhang@test.com", "zhang", "P@ssw0rd-1"),
                    Account(2, "银行", "网银用户", "card-6228", "Net@9988")
                ),
                isLoading = false
            ),
            onAdd = {},
            onQueryChange = {},
            onClearQuery = {},
            onItemClick = {},
            onDelete = {},
            onDismissError = {}
        )
    }
}
