package com.CompanyName.AvaSlefAccount.ui.pwd

import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.CompanyName.AvaSlefAccount.data.model.Account
import com.CompanyName.AvaSlefAccount.data.repository.AccountRepository
import com.CompanyName.AvaSlefAccount.ui.navigation.Routes
import dagger.hilt.android.lifecycle.HiltViewModel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import javax.inject.Inject

data class PwdDisplayUiState(
    val account: Account? = null,
    val isLoaded: Boolean = false,
    val showAccountKey: Boolean = false,
    val showAccountValue: Boolean = false,
    val errorMessage: String? = null
)

sealed interface PwdDisplayEvent {
    data class CopyToClipboard(val text: String) : PwdDisplayEvent
    data class LoadFailed(val message: String) : PwdDisplayEvent
}

/**
 * 密码显示页：显示/隐藏切换 + 复制。剪贴板 30s 自动清理是加分项
 * （requirement.md §7.2），实现在 Screen 侧。
 */
@HiltViewModel
class PwdDisplayViewModel @Inject constructor(
    savedStateHandle: SavedStateHandle,
    repository: AccountRepository
) : ViewModel() {

    val accountId: Int = savedStateHandle.get<Int>(Routes.ARG_ID) ?: 0

    private val _uiState = MutableStateFlow(PwdDisplayUiState())
    val uiState: StateFlow<PwdDisplayUiState> = _uiState.asStateFlow()

    private val _events = Channel<PwdDisplayEvent>(Channel.BUFFERED)
    val events = _events

    init {
        viewModelScope.launch {
            try {
                val account = repository.getDecryptedById(accountId)
                if (account == null) {
                    _events.trySend(PwdDisplayEvent.LoadFailed("账户不存在 (id=$accountId)"))
                } else {
                    _uiState.update { it.copy(account = account, isLoaded = true) }
                }
            } catch (e: Exception) {
                _events.trySend(PwdDisplayEvent.LoadFailed("加载失败：${e.message}"))
            }
        }
    }

    fun toggleKeyVisibility() =
        _uiState.update { it.copy(showAccountKey = !it.showAccountKey) }

    fun toggleValueVisibility() =
        _uiState.update { it.copy(showAccountValue = !it.showAccountValue) }

    fun copyKey() {
        _uiState.value.account?.let { _events.trySend(PwdDisplayEvent.CopyToClipboard(it.accountKey)) }
    }

    fun copyValue() {
        _uiState.value.account?.let { _events.trySend(PwdDisplayEvent.CopyToClipboard(it.accountValue)) }
    }
}
