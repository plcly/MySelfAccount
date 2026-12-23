# ADSelfAccount（Android 客户端）

MySelfAccount 的 Android 客户端：Kotlin + Jetpack Compose + Room 的本地加密账户库，支持通过局域网 `SelfAccountAPI` 离线优先同步。

- 登录：输入 Key/IV 解锁本地 SQLite 账户库（字段级 AES-CBC/PKCS7，大写 Hex 密文）。
- 功能：账户增删改查、分类筛选、实时搜索、Value 显示/隐藏与复制。
- 同步：详见 [SYNC.md](SYNC.md)；协议权威定义见仓库内 `../SelfAccountAPI/PROTOCOL.md`。

## 构建

用 Android Studio 打开本目录，或命令行：

```powershell
.\gradlew.bat assembleDebug
```

要求 JDK 17+（AGP 9）。若命令行未设 `JAVA_HOME`，可在 `gradle.properties` 取消注释 `org.gradle.java.home` 并填本机 JDK 路径（该行为本机配置，仓库中默认注释）。`local.properties` 的 `sdk.dir` 由 Android Studio 自动生成，不入库。