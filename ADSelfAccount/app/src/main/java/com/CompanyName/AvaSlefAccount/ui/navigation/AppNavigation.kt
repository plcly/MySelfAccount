package com.CompanyName.AvaSlefAccount.ui.navigation

import androidx.compose.runtime.Composable
import androidx.navigation.NavHostController
import androidx.navigation.NavType
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.rememberNavController
import androidx.navigation.navArgument
import com.CompanyName.AvaSlefAccount.ui.add.AddAccountScreen
import com.CompanyName.AvaSlefAccount.ui.login.LoginScreen
import com.CompanyName.AvaSlefAccount.ui.main.MainScreen
import com.CompanyName.AvaSlefAccount.ui.nopermission.NoPermissionScreen
import com.CompanyName.AvaSlefAccount.ui.pwd.PwdDisplayScreen

/**
 * 导航图（对应源 ViewLocator 的 ViewModel→View 映射）：
 *
 * login --成功--> main --FAB--> add_account
 *                  main --条目编辑--> edit_account/{id}
 *                  main --条目点击--> pwd_display/{id}
 *                  login/主页异常--> no_permission --返回登录--> login
 */
object Routes {
    const val LOGIN = "login"
    const val MAIN = "main"
    const val ADD_ACCOUNT = "add_account"
    const val EDIT_ACCOUNT = "edit_account/{id}"
    const val PWD_DISPLAY = "pwd_display/{id}"
    const val NO_PERMISSION = "no_permission"
    const val ARG_ID = "id"

    fun editAccount(id: Int) = "edit_account/$id"
    fun pwdDisplay(id: Int) = "pwd_display/$id"
}

private val idArguments = listOf(navArgument(Routes.ARG_ID) { type = NavType.IntType })

@Composable
fun AppNavGraph(navController: NavHostController = rememberNavController()) {
    NavHost(navController = navController, startDestination = Routes.LOGIN) {

        composable(Routes.LOGIN) {
            LoginScreen(
                onUnlocked = {
                    navController.navigate(Routes.MAIN) {
                        popUpTo(Routes.LOGIN) { inclusive = true }
                    }
                },
                onShowNoPermission = {
                    navController.navigate(Routes.NO_PERMISSION)
                }
            )
        }

        composable(Routes.MAIN) {
            MainScreen(
                onAdd = { navController.navigate(Routes.ADD_ACCOUNT) },
                onView = { id -> navController.navigate(Routes.pwdDisplay(id)) },
                onNavigateToLogin = {
                    navController.navigate(Routes.LOGIN) {
                        popUpTo(Routes.MAIN) { inclusive = true }
                    }
                }
            )
        }

        composable(Routes.ADD_ACCOUNT) {
            AddAccountScreen(
                onSaved = { navController.popBackStack() },
                onBack = { navController.popBackStack() }
            )
        }

        composable(
            route = Routes.EDIT_ACCOUNT,
            arguments = idArguments
        ) {
            AddAccountScreen(
                onSaved = { navController.popBackStack() },
                onBack = { navController.popBackStack() }
            )
        }

        composable(
            route = Routes.PWD_DISPLAY,
            arguments = idArguments
        ) { entry ->
            PwdDisplayScreen(
                onBack = { navController.popBackStack() },
                onEdit = { id ->
                    // 编辑返回后不再回到已过期的详情页，直接回主页刷新
                    navController.navigate(Routes.editAccount(id)) {
                        popUpTo(Routes.PWD_DISPLAY) { inclusive = true }
                    }
                }
            )
        }

        composable(Routes.NO_PERMISSION) {
            NoPermissionScreen(
                onBackToLogin = {
                    navController.navigate(Routes.LOGIN) {
                        popUpTo(navController.graph.id) { inclusive = true }
                    }
                }
            )
        }
    }
}
