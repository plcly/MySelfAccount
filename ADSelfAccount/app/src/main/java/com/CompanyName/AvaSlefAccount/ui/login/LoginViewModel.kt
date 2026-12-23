package com.CompanyName.AvaSlefAccount.ui.login

import android.net.Uri
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.CompanyName.AvaSlefAccount.data.crypto.AesEncryptor
import com.CompanyName.AvaSlefAccount.data.crypto.KeyIvStore
import com.CompanyName.AvaSlefAccount.data.local.AccountDatabase
import com.CompanyName.AvaSlefAccount.data.local.DatabaseHolder
import com.CompanyName.AvaSlefAccount.data.local.DatabasePathStore
import com.CompanyName.AvaSlefAccount.data.repository.AccountRepository
import dagger.hilt.android.lifecycle.HiltViewModel
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import javax.inject.Inject

/**
 * 登录页 UI 状态（requirement.md §7.2）。
 *
 * 密码（Key/IV）**不记住**：每次进入登录页都是空表单，必须手动输入；
 * 上次选择的数据库文件路径则由 [DatabasePathStore] 持久化，冷启动后继续沿用。
 */
data class LoginUiState(
    val key: String = "",
    val iv: String = AesEncryptor.DEFAULT_IV,
    val errorMessage: String? = null,
    /** 成功切换数据库后的提示（下次输入 Key/IV 时清除） */
    val noticeMessage: String? = null,
    val isUnlocking: Boolean = false,
    /** 正在切换数据库（解析路径 / 重建实例），期间禁用解锁与选择入口 */
    val isSwitchingDatabase: Boolean = false,
    /** 当前数据库绝对路径（对应源 Settings.Instance.DbPath） */
    val dbPath: String = "",
    /** 左下角按钮展示的文件名 */
    val dbDisplayName: String = AccountDatabase.DB_NAME,
    /** 是否仍为应用私有目录下的默认库 */
    val dbIsDefault: Boolean = true
)

sealed interface LoginEvent {
    data object NavigateToMain : LoginEvent
    data class ShowNoPermission(val message: String) : LoginEvent
}

@HiltViewModel
class LoginViewModel @Inject constructor(
    private val repository: AccountRepository,
    keyIvStore: KeyIvStore,
    private val pathStore: DatabasePathStore,
    private val database: DatabaseHolder
) : ViewModel() {

    private val _uiState = MutableStateFlow(
        LoginUiState(
            dbPath = pathStore.current(),
            dbDisplayName = pathStore.displayName(),
            dbIsDefault = pathStore.isDefault()
        )
    )
    val uiState: StateFlow<LoginUiState> = _uiState.asStateFlow()

    private val _events = Channel<LoginEvent>(Channel.BUFFERED)
    val events = _events

    init {
        // 已取消密码记忆：清除历史版本（旧安装）残留的凭据，下次启动仍需手动输入 Key/IV；
        // 数据库文件路径存储不受影响，因此“记住上次选择的文件”仍然生效。
        keyIvStore.purgeStoredUserCredentials()
    }

    fun onKeyChange(value: String) = _uiState.update {
        it.copy(key = value, errorMessage = null, noticeMessage = null)
    }

    fun onIvChange(value: String) = _uiState.update {
        it.copy(iv = value, errorMessage = null, noticeMessage = null)
    }

    /** 校验密钥与 IV，成功则导航事件，失败显示错误文案 */
    fun unlock() {
        val state = _uiState.value
        if (state.key.isBlank() || state.iv.isBlank()) {
            _uiState.update { it.copy(errorMessage = "密钥与 IV 均不能为空") }
            return
        }
        if (state.isUnlocking || state.isSwitchingDatabase) return
        _uiState.update { it.copy(isUnlocking = true, errorMessage = null) }
        viewModelScope.launch {
            when (val result = repository.initialize(state.key, state.iv)) {
                AccountRepository.InitResult.Success -> {
                    // 不记住密码：Key/IV 仅存活于本次会话（Repository 内的加密器），不落盘
                    _uiState.update { it.copy(isUnlocking = false) }
                    _events.trySend(LoginEvent.NavigateToMain)
                }
                is AccountRepository.InitResult.Failure -> {
                    _uiState.update {
                        it.copy(isUnlocking = false, errorMessage = result.message)
                    }
                    if (result.message.startsWith("数据库错误")) {
                        _events.trySend(LoginEvent.ShowNoPermission(result.message))
                    }
                }
            }
        }
    }

    // ------------------------------------------------------------------
    // 数据库选择（登录页左下角）
    // ------------------------------------------------------------------

    /**
     * 打开文件选择器前需要补申请的运行时权限（API 23..32 按路径读外部存储；
     * 其他版本返回空数组表示无需申请）。
     */
    fun pendingExternalPermissions(): Array<String> = pathStore.pendingExternalPermissions()

    /** Android 11+：按路径打开外部 db 还需“所有文件访问”，未授予时为 true */
    fun needsAllFilesAccess(): Boolean = pathStore.needsAllFilesAccess()

    /** 文件选择器返回的 .db：解析本地路径 → 记住选择 → 立即重建数据库实例 */
    fun onDatabasePicked(uri: Uri) {
        if (_uiState.value.isSwitchingDatabase) return
        _uiState.update {
            it.copy(isSwitchingDatabase = true, errorMessage = null, noticeMessage = null)
        }
        viewModelScope.launch {
            val result = withContext(Dispatchers.IO) { pathStore.select(uri) }
            when (result) {
                is DatabasePathStore.SelectResult.Success -> applyDatabaseSwitch(
                    path = result.path,
                    notice = "已切换到 ${File(result.path).name}，请重新输入 Key 与 IV"
                )
                is DatabasePathStore.SelectResult.Failure -> _uiState.update {
                    it.copy(isSwitchingDatabase = false, errorMessage = result.message)
                }
            }
        }
    }

    /** 恢复应用私有目录下的默认数据库 */
    fun useDefaultDatabase() {
        if (_uiState.value.isSwitchingDatabase) return
        _uiState.update {
            it.copy(isSwitchingDatabase = true, errorMessage = null, noticeMessage = null)
        }
        viewModelScope.launch {
            val result = withContext(Dispatchers.IO) { pathStore.resetToDefault() }
            when (result) {
                is DatabasePathStore.SelectResult.Success -> applyDatabaseSwitch(
                    path = result.path,
                    notice = "已恢复默认数据库 ${File(result.path).name}，请重新输入 Key 与 IV"
                )
                is DatabasePathStore.SelectResult.Failure -> _uiState.update {
                    it.copy(isSwitchingDatabase = false, errorMessage = result.message)
                }
            }
        }
    }

    /**
     * 切换生效：关闭旧 Room 实例（下次 DAO 访问按新路径重建，不复制文件），
     * 作废会话加密器，留在登录页要求重新输入 Key/IV（密码本来就不记住）。
     */
    private fun applyDatabaseSwitch(path: String, notice: String) {
        database.invalidate()
        repository.markLocked()
        _uiState.update {
            it.copy(
                key = "",
                iv = AesEncryptor.DEFAULT_IV,
                errorMessage = null,
                noticeMessage = notice,
                isSwitchingDatabase = false,
                dbPath = path,
                dbDisplayName = pathStore.displayName(path),
                dbIsDefault = pathStore.isDefault()
            )
        }
    }
}
