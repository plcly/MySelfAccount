# MySelfAccount

个人账户保管（密码/凭据管理）三端 monorepo：Android 客户端、Windows WPF 桌面客户端、局域网同步 API。三端共享同一套 AES-CBC/PKCS7 字段级加密与 [同步协议 v1](SelfAccountAPI/PROTOCOL.md)，通过局域网自托管服务离线优先同步。

| 目录 | 项目 | 技术栈 | 说明 |
| --- | --- | --- | --- |
| [`ADSelfAccount/`](ADSelfAccount/) | Android 客户端 | Kotlin + Jetpack Compose + Room，AGP/KGP，Gradle Kotlin DSL | 登录（Key/IV 解锁本地加密库）、账户增删改查、分类筛选、局域网同步。详见 [SYNC.md](ADSelfAccount/SYNC.md) |
| [`WPFSelfAccount/`](WPFSelfAccount/) | Windows 桌面客户端 | WPF（net10.0-windows）+ CommunityToolkit.Mvvm + EF Core Sqlite | 与 Android 端同一数据格式的桌面版：登录、账户库、同步面板。详见 [README.md](WPFSelfAccount/README.md) |
| [`SelfAccountAPI/`](SelfAccountAPI/) | 同步 API | ASP.NET Core minimal API（net10.0）+ SQLite | 只存客户端密文，不持有 Key/IV；`POST /api/sync` 单端点，token 认证。详见 [README.md](SelfAccountAPI/README.md) 与 [PROTOCOL.md](SelfAccountAPI/PROTOCOL.md) |

## 快速开始

1. **启动同步服务**（PC，默认 `http://0.0.0.0:5185`）：

   ```powershell
   dotnet run --project SelfAccountAPI\SelfAccountAPI.csproj
   ```

   Token 在首次启动时生成并写入 `SelfAccountAPI\data\api-token.txt`（不入库）。

2. **桌面端**：`dotnet run --project WPFSelfAccount\WPFSelfAccount.csproj`，用 Key/IV 登录，在同步面板填入 API 地址与 token。

3. **Android 端**：Android Studio 打开 `ADSelfAccount/` 构建安装；在应用内“同步设置”填入同一 API 地址与 token（手机与 PC 需在同一可信局域网）。

三端数据文件均为本地 SQLite，账户字段以 AES-CBC/PKCS7（大写 Hex 密文）存储；服务端仅中转密文。各端数据库路径与 Key/IV 约定见各自 README。

## 一键发布与启动

仓库根目录提供以下批处理脚本（产物统一输出到 `publish/`，该目录已被 `.gitignore` 排除）：

- `publish.bat`：依次调用下面三个发布脚本，一键发布全部产物。加 `--no-pause` 可跳过结束时的暂停（便于命令行调用）。
- `publish-pc.bat`：发布 WPF 桌面端到 `publish\WPFSelfAccount`。
- `publish-api.bat`：发布同步 API 到 `publish\SelfAccountAPI`。
- `publish-android.bat`：编译 Android Debug APK 到 `publish\ADSelfAccount\ADSelfAccount.apk`。
- `open-pc.bat`：启动 `publish\WPFSelfAccount\WPFSelfAccount.exe`。
- `open-api.bat`：启动 `publish\SelfAccountAPI\SelfAccountAPI.exe`，监听 `http://0.0.0.0:5185`；默认复用 `SelfAccountAPI\data` 作为数据目录（沿用已有 `api-token.txt` 与 `sync.db`），可通过环境变量 `SELFACCOUNT_API_DATA_DIR` 覆盖。

> 需先运行对应的 `publish-*.bat`（或 `publish.bat`）生成产物，再运行启动脚本。

## 开发环境

- .NET SDK 10.0（API 与 WPF 端；WPF 需 Windows Desktop 组件）
- Android：Android Studio（AGP 9 需 JDK 17+；`ADSelfAccount/gradle.properties` 中 `org.gradle.java.home` 已注释，按需填写本机 JDK 路径）
- 集成测试：`pwsh SelfAccountAPI\tests\run-integration-tests.ps1`（170 项检查）

## 仓库约定

- 构建产物（`bin/`、`obj/`、`build/`、`.gradle/`、`.vs/` 等）与运行数据（`SelfAccountAPI/data/`：`api-token.txt`、`sync.db`）均不入库，见各目录 `.gitignore`。
- `ADSelfAccount/local.properties`（本机 SDK 路径）不入库。
- 敏感信息约定：任何 token/密码/密钥只放环境变量或数据目录文件，不提交到仓库。