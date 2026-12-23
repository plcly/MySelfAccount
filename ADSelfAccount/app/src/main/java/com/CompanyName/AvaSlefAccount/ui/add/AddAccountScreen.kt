package com.CompanyName.AvaSlefAccount.ui.add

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
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.CompanyName.AvaSlefAccount.ui.theme.ADSelfAccountTheme
import kotlinx.coroutines.flow.receiveAsFlow

/**
 * 新增 / 编辑双模式页（对应源 AddNewAccountView）：
 * 路由带 id 为编辑模式（先解密回填），无 id 为新增模式。
 * 四个字段均为必填（EF Core IsRequired 语义）。
 */
@Composable
fun AddAccountScreen(
    onSaved: () -> Unit,
    onBack: () -> Unit,
    viewModel: AddAccountViewModel = hiltViewModel()
) {
    val state by viewModel.uiState.collectAsStateWithLifecycle()

    LaunchedEffect(Unit) {
        viewModel.events.receiveAsFlow().collect { event ->
            when (event) {
                AddAccountEvent.Saved -> onSaved()
                is AddAccountEvent.LoadFailed -> onBack()
            }
        }
    }

    if (!state.isLoaded) {
        Box(Modifier.fillMaxSize(), contentAlignment = androidx.compose.ui.Alignment.Center) {
            CircularProgressIndicator()
        }
        return
    }

    AddAccountContent(
        state = state,
        onCategoryChange = viewModel::onCategoryChange,
        onNameChange = viewModel::onNameChange,
        onKeyChange = viewModel::onKeyChange,
        onValueChange = viewModel::onValueChange,
        onSave = viewModel::save,
        onBack = onBack
    )
}

@Composable
fun AddAccountContent(
    state: AddAccountUiState,
    onCategoryChange: (String) -> Unit,
    onNameChange: (String) -> Unit,
    onKeyChange: (String) -> Unit,
    onValueChange: (String) -> Unit,
    onSave: () -> Unit,
    onBack: () -> Unit,
    modifier: Modifier = Modifier
) {
    Column(
        modifier = modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(24.dp)
    ) {
        Text(
            text = if (state.isEditMode) "编辑账户" else "新增账户",
            style = MaterialTheme.typography.headlineSmall
        )

        Spacer(Modifier.height(20.dp))

        OutlinedTextField(
            value = state.accountCategory,
            onValueChange = onCategoryChange,
            label = { Text("分类") },
            singleLine = true,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next),
            modifier = Modifier.fillMaxWidth()
        )
        Spacer(Modifier.height(12.dp))
        OutlinedTextField(
            value = state.accountName,
            onValueChange = onNameChange,
            label = { Text("账户名称") },
            singleLine = true,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next),
            modifier = Modifier.fillMaxWidth()
        )
        Spacer(Modifier.height(12.dp))
        OutlinedTextField(
            value = state.accountKey,
            onValueChange = onKeyChange,
            label = { Text("账户 Key") },
            singleLine = true,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next),
            modifier = Modifier.fillMaxWidth()
        )
        Spacer(Modifier.height(12.dp))
        OutlinedTextField(
            value = state.accountValue,
            onValueChange = onValueChange,
            label = { Text("账户 Value") },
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

        Spacer(Modifier.height(24.dp))

        Row(horizontalArrangement = Arrangement.End, modifier = Modifier.fillMaxWidth()) {
            OutlinedButton(onClick = onBack) { Text("返回") }
            Spacer(Modifier.width(12.dp))
            Button(onClick = onSave, enabled = !state.isSaving) {
                Text(if (state.isSaving) "保存中…" else "保存")
            }
        }
    }
}

@Preview(showBackground = true)
@Composable
private fun AddAccountContentPreview() {
    ADSelfAccountTheme {
        AddAccountContent(
            state = AddAccountUiState(
                isEditMode = true,
                accountCategory = "邮箱",
                accountName = "zhang@test.com",
                accountKey = "zhang",
                accountValue = "P@ssw0rd"
            ),
            onCategoryChange = {},
            onNameChange = {},
            onKeyChange = {},
            onValueChange = {},
            onSave = {},
            onBack = {}
        )
    }
}
