package com.CompanyName.AvaSlefAccount.ui.add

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

data class AddAccountUiState(
    val isEditMode: Boolean = false,
    val accountCategory: String = "",
    val accountName: String = "",
    val accountKey: String = "",
    val accountValue: String = "",
    val errorMessage: String? = null,
    val isSaving: Boolean = false,
    val isLoaded: Boolean = false
)

sealed interface AddAccountEvent {
    data object Saved : AddAccountEvent
    data class LoadFailed(val message: String) : AddAccountEvent
}

/**
 * 新增/编辑双模式（requirement.md §9.4）：路由 edit_account/{id} 提供 id，
 * 新增模式无 id（id=0 走自增）。
 */
@HiltViewModel
class AddAccountViewModel @Inject constructor(
    savedStateHandle: SavedStateHandle,
    private val repository: AccountRepository
) : ViewModel() {

    private val accountId: Int = savedStateHandle.get<Int>(Routes.ARG_ID) ?: 0

    private val _uiState = MutableStateFlow(
        AddAccountUiState(isEditMode = accountId != 0, isLoaded = accountId == 0)
    )
    val uiState: StateFlow<AddAccountUiState> = _uiState.asStateFlow()

    private val _events = Channel<AddAccountEvent>(Channel.BUFFERED)
    val events = _events

    init {
        if (accountId != 0) loadAccount(accountId)
    }

    private fun loadAccount(id: Int) {
        viewModelScope.launch {
            try {
                val account = repository.getDecryptedById(id)
                if (account == null) {
                    _events.trySend(AddAccountEvent.LoadFailed("账户不存在 (id=$id)"))
                } else {
                    _uiState.update {
                        it.copy(
                            isLoaded = true,
                            accountCategory = account.accountCategory,
                            accountName = account.accountName,
                            accountKey = account.accountKey,
                            accountValue = account.accountValue
                        )
                    }
                }
            } catch (e: Exception) {
                _events.trySend(AddAccountEvent.LoadFailed("加载失败：${e.message}"))
            }
        }
    }

    fun onCategoryChange(value: String) =
        _uiState.update { it.copy(accountCategory = value, errorMessage = null) }

    fun onNameChange(value: String) =
        _uiState.update { it.copy(accountName = value, errorMessage = null) }

    fun onKeyChange(value: String) =
        _uiState.update { it.copy(accountKey = value, errorMessage = null) }

    fun onValueChange(value: String) =
        _uiState.update { it.copy(accountValue = value, errorMessage = null) }

    /**
     * 保存：EF Core IsRequired 语义 → 四字段均必填（非空白）。
     * 成功后发 Saved 事件由页面 popBackStack()。
     */
    fun save() {
        val state = _uiState.value
        if (state.accountCategory.isBlank() || state.accountName.isBlank() ||
            state.accountKey.isBlank() || state.accountValue.isBlank()
        ) {
            _uiState.update { it.copy(errorMessage = "四个字段均为必填") }
            return
        }
        if (state.isSaving) return
        _uiState.update { it.copy(isSaving = true, errorMessage = null) }
        viewModelScope.launch {
            val account = Account(
                id = accountId,
                accountCategory = state.accountCategory,
                accountName = state.accountName,
                accountKey = state.accountKey,
                accountValue = state.accountValue
            )
            try {
                val ok = repository.addOrUpdate(account)
                if (ok) {
                    _events.trySend(AddAccountEvent.Saved)
                } else {
                    _uiState.update {
                        it.copy(isSaving = false, errorMessage = "保存失败，请重试")
                    }
                }
            } catch (e: Exception) {
                _uiState.update {
                    it.copy(isSaving = false, errorMessage = "保存失败：${e.message}")
                }
            }
        }
    }
}
