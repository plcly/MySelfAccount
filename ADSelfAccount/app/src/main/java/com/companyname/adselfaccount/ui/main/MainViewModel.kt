package com.companyname.adselfaccount.ui.main

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.companyname.adselfaccount.data.model.Account
import com.companyname.adselfaccount.data.repository.AccountRepository
import com.companyname.adselfaccount.data.sync.SyncEngine
import com.companyname.adselfaccount.data.sync.SyncStateStore
import dagger.hilt.android.lifecycle.HiltViewModel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import javax.inject.Inject

data class MainUiState(
    val accounts: List<Account> = emptyList(),
    val query: String = "",
    val isLoading: Boolean = true,
    val errorMessage: String? = null,
    val sync: SyncUiState = SyncUiState()
)

/** 同步 UI 状态：设置（地址/Token）、进行中、最近一次结果消息。 */
data class SyncUiState(
    val isSyncing: Boolean = false,
    val configured: Boolean = false,
    val baseUrl: String = "",
    val token: String = "",
    val hasLinks: Boolean = false,
    val lastMessage: String? = null
)

sealed interface MainEvent {
    /** 进程重建后加密器丢失等场景：退回登录页 */
    data object NavigateToLogin : MainEvent
}

/**
 * 主页 ViewModel：解密列表加载、搜索过滤（内存明文过滤）、删除。
 * 删除不调用加密器（requirement.md §10）。
 */
@HiltViewModel
class MainViewModel @Inject constructor(
    private val repository: AccountRepository,
    private val syncEngine: SyncEngine,
    private val syncStateStore: SyncStateStore
) : ViewModel() {

    private val _uiState = MutableStateFlow(MainUiState())
    val uiState: StateFlow<MainUiState> = _uiState.asStateFlow()

    private val _events = Channel<MainEvent>(Channel.BUFFERED)
    val events = _events

    /** 已解密的全量列表缓存，搜索在其内存中过滤 */
    private var allAccounts: List<Account> = emptyList()

    init {
        refresh()
        _uiState.update {
            it.copy(
                sync = it.sync.copy(
                    configured = syncStateStore.isConfigured,
                    baseUrl = syncStateStore.apiBaseUrl,
                    token = syncStateStore.syncToken,
                    hasLinks = syncStateStore.hasLinks()
                )
            )
        }
    }

    fun refresh() {
        viewModelScope.launch {
            try {
                allAccounts = repository.getAllDecrypted()
                applyFilter()
            } catch (e: IllegalStateException) {
                // 加密器未初始化（进程重建等）：回登录页
                _events.trySend(MainEvent.NavigateToLogin)
            } catch (e: Exception) {
                _uiState.update {
                    it.copy(isLoading = false, errorMessage = "解密失败：${e.message}")
                }
            }
        }
    }

    fun onQueryChange(query: String) {
        _uiState.update { it.copy(query = query) }
        applyFilter()
    }

    fun clearQuery() {
        _uiState.update { it.copy(query = "") }
        applyFilter()
    }

    private fun applyFilter() {
        val query = _uiState.value.query
        val filtered = if (query.isBlank()) {
            allAccounts
        } else {
            allAccounts.filter {
                it.accountName.contains(query, ignoreCase = true) ||
                    it.accountKey.contains(query, ignoreCase = true) ||
                    it.accountValue.contains(query, ignoreCase = true)
            }
        }
        _uiState.update { it.copy(accounts = filtered, isLoading = false, errorMessage = null) }
    }

    /** 删除不需要加密器：直接按 id 删密文行，随后刷新 */
    fun delete(id: Int) {
        viewModelScope.launch {
            try {
                repository.deleteById(id)
            } catch (e: Exception) {
                _uiState.update { it.copy(errorMessage = "删除失败：${e.message}") }
            }
            refresh()
        }
    }

    fun dismissError() = _uiState.update { it.copy(errorMessage = null) }

    // ------------------------------------------------------------------
    // 同步（SelfAccountAPI，协议见 SelfAccountAPI/PROTOCOL.md）
    // ------------------------------------------------------------------

    /** 保存同步设置（地址与 Token）；两者均非空才算已配置。 */
    fun saveSyncSettings(baseUrl: String, token: String) {
        syncStateStore.apiBaseUrl = baseUrl
        syncStateStore.syncToken = token
        _uiState.update {
            it.copy(
                sync = it.sync.copy(
                    configured = syncStateStore.isConfigured,
                    baseUrl = syncStateStore.apiBaseUrl,
                    token = syncStateStore.syncToken
                )
            )
        }
    }

    /** 手动触发一次完整同步（拉取→应用→推送，最多 3 轮）。 */
    fun syncNow() {
        val state = _uiState.value
        if (state.sync.isSyncing) return
        if (!state.sync.configured) {
            _uiState.update { it.copy(sync = it.sync.copy(lastMessage = "请先在同步设置中填写服务器地址与 Token")) }
            return
        }
        _uiState.update { it.copy(sync = it.sync.copy(isSyncing = true, lastMessage = null)) }
        viewModelScope.launch {
            try {
                val report = syncEngine.syncNow()
                _uiState.update {
                    it.copy(sync = it.sync.copy(
                        isSyncing = false,
                        hasLinks = syncStateStore.hasLinks(),
                        lastMessage = report.message
                    ))
                }
                refresh()
            } catch (e: Exception) {
                _uiState.update {
                    it.copy(sync = it.sync.copy(
                        isSyncing = false,
                        hasLinks = syncStateStore.hasLinks(),
                        lastMessage = "同步失败：${e.message}"
                    ))
                }
            }
        }
    }

    /**
     * 重置同步关联（与 PC 端“重置同步关联”一致）：只清除本机 serverVaultId 与记录映射，
     * 不删除本地账户、不清理服务器数据；下次同步会重新建立关联。
     */
    fun resetSyncLink() {
        if (_uiState.value.sync.isSyncing) return
        try {
            syncStateStore.resetVaultLink()
            _uiState.update {
                it.copy(sync = it.sync.copy(
                    hasLinks = syncStateStore.hasLinks(),
                    lastMessage = "已重置同步关联：本地账户未删除，下次同步会重新建立记录映射。"
                ))
            }
        } catch (e: Exception) {
            _uiState.update {
                it.copy(sync = it.sync.copy(lastMessage = "重置同步关联失败：${e.message}"))
            }
        }
    }

    fun dismissSyncMessage() =
        _uiState.update { it.copy(sync = it.sync.copy(lastMessage = null)) }

    /** 本地网络权限被拒绝时提示（Android 16+ 运行时权限 ACCESS_LOCAL_NETWORK）。 */
    fun onLocalNetworkDenied() = _uiState.update {
        it.copy(sync = it.sync.copy(lastMessage = "缺少本地网络权限，无法访问局域网同步服务器，请在系统设置中授予"))
    }
}
