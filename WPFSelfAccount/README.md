# WPFSelfAccount

这是 `AvaSlefAccount` 的 Windows WPF 重构版本。原仓库根目录下的 Avalonia 工程保持不变；WPF 工程、解决方案和资源全部放在本目录。

![登录界面](Docs/screenshot-login.png)
![账户库](Docs/screenshot-vault.png)
![编辑账户](Docs/screenshot-edit.png)

> 截图来自隔离测试数据库的离屏运行，显示的账户内容为测试数据。

## 功能

- 左右分栏的品牌登录页：输入 Key 和 IV 解锁本地加密账户库；IV 默认沿用原应用的值，支持按 Enter 登录。
- 登录页可切换数据库文件：卡片内展示当前数据库文件名与完整路径，点击“选择…”可打开任意位置的明文 SQLite `.db` 文件（不复制、原地读写），支持“恢复默认”回到默认库；切换后旧会话立即锁定并清空表单，需重新输入 Key/IV。选择结果持久化到程序目录的 `settings.json`（与 exe 同目录，便携保存），冷启动继续沿用。
- 现代侧边栏工作区：全部账户/分类筛选及数量统计、“新建账户”、锁定账户库入口。
- 表格展示 ID、类型标签、名称、Key、Value 与行内操作；Value 默认以圆点掩码显示。
- 顶部工具栏可一键显示/隐藏 Value、复制所选 Value、编辑、删除（WPF 原生确认框）。
- 双击 Value 单元格可内联修改；也可在行内点击复制/编辑，或通过居中浮层完整编辑账户。
- 实时搜索名称、Key、Value（大小写不敏感），支持输入即筛选、清除按钮与 Esc 清空、Enter 刷新。
- 新建/编辑浮层带必填校验、内联错误提示与加密存储说明；保存后显示绿色成功提示并自动消失。
- 空库和无搜索结果各有明确的空状态引导，首次使用可直接创建第一条账户。
- 关闭应用或锁定账户库后，数据继续以原有 AES-CBC / PKCS7 格式保存在本地 SQLite 文件中。

## 环境要求

- Windows 10/11
- .NET 10 SDK（包含 Windows Desktop 开发组件）
- 目标框架：`net10.0-windows`（`UseWPF=true`）
- NuGet 包：`CommunityToolkit.Mvvm 8.4.0`、`Microsoft.EntityFrameworkCore.Sqlite 9.0.4`

## 构建与运行

在仓库根目录执行：

```powershell
dotnet restore .\WPFSelfAccount\WPFSelfAccount.sln
dotnet build .\WPFSelfAccount\WPFSelfAccount.sln -c Release
dotnet run --project .\WPFSelfAccount\WPFSelfAccount.csproj -c Release
```

Release 可执行文件位于：

```text
WPFSelfAccount\bin\Release\net10.0-windows\WPFSelfAccount.exe
```

如需使用自定义数据文件，在启动前设置环境变量：

```powershell
$env:SELFACCOUNT_DB_PATH = 'D:\MyData\ac.db'
dotnet run --project .\WPFSelfAccount\WPFSelfAccount.csproj -c Release
```

## 数据文件与兼容性

数据库路径按以下优先级确定（实现见 `Services/Settings.cs`）：

| 优先级 | 条件 | 实际路径 |
| --- | --- | --- |
| 1 | 设置了环境变量 `SELFACCOUNT_DB_PATH` | 环境变量中的路径（相对路径会转为绝对路径）；此时界面内数据库切换被禁用 |
| 2 | 通过登录页“选择…”选过数据库且文件仍存在（记录于程序目录 `settings.json`） | 所选文件的绝对路径 |
| 3 | 其他情况 | 程序所在目录下的 `ac.db`（即 `AppContext.BaseDirectory\ac.db`，发布版为 `publish\WPFSelfAccount\ac.db`；不存在时首次登录自动创建） |

> 注意：`publish-pc.bat` 重新发布时会保留 `publish\WPFSelfAccount` 下已有的 `ac.db` 及其 `-wal` / `-shm` / `.sync.json` 文件、`settings.json` 以及 `sync.json`，不会被清空。
>
> 首次迁移：如果程序目录下还没有 `ac.db`，但旧版数据库 `C:\z\acSqlite.db` 存在，首次启动会用 SQLite 在线备份把旧库完整复制为 `ac.db`，并把同步状态迁移为程序目录 `sync.json`，旧文件保持不动；之后所有读写都落在程序目录的 `ac.db`。也可以继续在登录页用“选择…”直接打开 `C:\z\acSqlite.db`（原地读写）。

数据库选择说明：

- 选择数据库时只校验文件本身：存在、非空、可读取、文件头为明文 SQLite（`SQLite format 3\0`）；不再以读写方式试打开，也不探测目录写权限，避免权限/杀毒/同步盘占用造成“目录不可写”误报，真实打开失败由 SQLite Error 14 提示具体路径。
- 所选文件不会被复制或修改格式；同步配置/状态统一保存在程序目录的 `sync.json`（首次会自动从旧的 `<数据库路径>.sync.json` 迁移，保留地址、令牌与同步关联）。
- 登录失败时若遇到 SQLite Error 14（无法打开数据库），会提示当前路径并建议检查目录写权限或改选其他可写数据库。

兼容原 Avalonia 桌面版的数据格式，**不需要迁移或转换数据库**：

- 使用同一个 SQLite 数据库和 `Accounts` 表（`Id`、`AccountCategory`、`AccountName`、`AccountKey`、`AccountValue`）。
- `AccountCategory` 仍为明文；名称、Key、Value 仍为原算法的 AES-CBC / PKCS7 加密后的大写十六进制字符串。
- 如需继续使用旧版 `C:\z\acSqlite.db` 中的账户，可在登录页点击“选择…”直接打开它，或将其复制到程序目录并命名为 `ac.db`，再使用与原应用相同的 Key 和 IV 登录。

登录说明：

- 已有账户的数据库：Key 或 IV 不匹配时拒绝登录。
- 全新的空数据库：允许任意非空 Key 加恰好 16 个字符的 IV 完成首次初始化，随后即可添加第一条账户。原 Avalonia 实现在空库上始终无法登录，这里做了必要修复。
- 应用没有“重置密钥”或导出入口；请牢记 Key/IV，并在升级或试用 WPF 版本前备份原数据库。新旧版本不要同时编辑同一个数据库文件。

安全提醒：为保持旧数据可读，本版本保留原有 AES-CBC 格式，没有更改加密方案。该格式不含认证标签（MAC），错误 IV 只破坏首块明文，理论上仍可能解出合法文本。重构版已改为严格 UTF-8 解码并同时校验名称、Key、Value 三个密文字段，以降低错误凭据被误接受的概率；如登录后看到乱码或读取异常，请核对 Key/IV 并从备份恢复。

## Avalonia → WPF 重构映射

| Avalonia 实现 | WPF 实现 |
| --- | --- |
| `App.axaml`、`Application.DataTemplates`、`ViewLocator` | `App.xaml` 中的显式 `DataTemplate` 映射 + `MainViewModel` 的显式导航 `switch` |
| Avalonia 控件、Fluent / Semi 主题、Ursa 对话框 | WPF 原生控件 + `Styles/Theme.xaml` 自定义浅色主题 |
| 带 `PasswordChar` 的 `TextBox` 与 `Watermark` | `PasswordBox` + `Behaviors/PasswordBoxAssistant.cs`；普通 `TextBox` 用 `Tag` + `ControlTemplate` 实现占位提示 |
| `$parent[view:MainView]` 父级绑定 | `RelativeSource AncestorType={x:Type views:MainView}` |
| `Classes="Success"` / `Classes="Danger"` | `PrimaryButtonStyle` / `DangerButtonStyle` |
| Ursa `MessageBox.ShowOverlayAsync` | `System.Windows.MessageBox.Show` 原生确认框 |
| `DataGrid.CellEditEnded`（Avalonia） | WPF `DataGrid.CellEditEnding` + Dispatcher 延后保存，保证先提交绑定再写库 |
| `ISingleViewApplicationLifetime` 的移动端权限页 | WPF 桌面启动流程不经过该分支；保留桌面提示版 `NoPermissionView` 但未接入启动 |
| Avalonia 桌面工程入口 | WPF `App.OnStartup` → `MainWindow` → `MainView` |

## 迁移时的行为修复与调整

- **空库首次登录**：原 `CheckKeyIV()` 在无账户记录时返回 `false`，新安装无法进入；WPF 版接受合法 Key 与 16 字符 IV，允许创建首条账户。
- **凭据校验更严格**：解密校验 `AccountName`、`AccountKey`、`AccountValue` 三个字段并使用严格 UTF-8。
- **输入校验**：新增/编辑的四个字段必填，空值给出中文错误横幅；数据库读取/保存异常也转为错误提示，不再直接中断界面。
- **导航更稳健**：不再依赖 `Type.GetType` / `Activator.CreateInstance` 反射找 ViewModel，而是显式构造。
- **界面适配**：按 WPF 控件能力重新实现登录、主界面、编辑面板、DataGrid 和新增页面，保留原绿色/红色操作色系和 Value 掩码展示逻辑；新增了更清晰的留白、卡片和错误提示。
- **目标框架**：WPF 工程使用 `net10.0-windows`；原 Avalonia 工程未修改。

## 界面与易用性升级（第二轮）

- **统一设计系统**：浅色微渐变工作区、白色圆角卡片、墨绿到祖母绿的品牌色、矢量图标、统一按钮/输入框/DataGrid/提示样式，窗口默认 1200×760（最小 1040×680）。
- **品牌化登录页**：左侧深绿 Hero 展示本地加密、离线、兼容旧数据三条卖点；右侧为居中登录卡片，错误提示在卡片内即时展示。
- **侧边栏工作台**：左侧固定品牌、新建账户主操作、按账户类型自动生成的分类列表（带数量）、底部“锁定账户库”；右侧为带摘要的页面标题、实时搜索、反馈横幅和账户表格卡片。
- **更顺手的日常操作**：输入即实时筛选，支持清除按钮/Esc 清空和 Enter 刷新；Value 支持一键显示/隐藏、工具栏复制所选、行内复制/编辑图标；双击 Value 仍可直接在表格中修改。
- **浮层编辑体验**：新建/编辑统一改为居中模态卡片，包含说明文字、清晰字段标签、必填校验的内联错误提示、取消/关闭与创建/保存按钮；保存成功和复制成功会在顶部绿色横幅提示并约 3 秒自动消失。
- **空状态与反馈**：空库展示引导卡片和“创建账户”按钮，无搜索结果有单独文案；加载/保存/校验出错均有可读的中文提示，不再静默失败。

## 局域网账户同步（SelfAccountAPI）

侧边栏新增“同步账户”入口，把本地账户库与局域网内的 `SelfAccountAPI` 服务（协议见仓库 `SelfAccountAPI/PROTOCOL.md`）双向同步：

- **配置面板**：填写服务地址（默认 `http://127.0.0.1:5185`）与同步令牌（`X-Sync-Token` 认证），可保存、立即同步、重置链接；令牌只存在本地状态文件，绝不写入日志。
- **同步算法**：每轮先拉取服务端全部记录（含墓碑）→ 校验 `vaultId` 与版本回退 → 应用远程变更（无链接的远程记录先按内容哈希匹配本地已有行，避免重复；本地有未同步修改时生成“名称 (冲突副本 yyyy-MM-dd HH:mm:ss)”新账户保留本地数据）→ 构造本地变更（新增/更新/删除）推送 → 最多 3 轮直到两端一致；服务端单批上限 500 条，请求超时默认 20 秒。
- **状态存储**：程序目录 `sync.json`（与 exe、`settings.json` 同目录，不写 AppData 也不依赖所选数据库位置）保存服务地址、令牌、clientId、vaultId 与逐条链接（recordId/本地 Id/版本/内容哈希）；原子写入，损坏时自动备份为 `.corrupt-<时间戳>` 并重建，不动本地账户数据。旧版本留下的 `<数据库路径>.sync.json` 会在首次读取时自动迁移。
- **安全边界**：仅面向可信局域网；服务端只存密文字段，不接触加密 Key/IV；Key/IV 不同步、不作为令牌；401/连接失败/HTTP 500/超时均有中文提示且不改动本地数据；`vaultId` 变化（服务端库被重建）时中止同步而不是误删本地。

同步功能由 `Sync/SyncDtos.cs`（协议 DTO 与内容哈希）、`Sync/SyncState.cs`（配置/状态存储）、`Sync/SyncService.cs`（三轮同步流程）实现，UI 位于 `Views/PwdDisplayView.xaml` 的同步面板。

## 目录结构

```text
WPFSelfAccount/
├─ App.xaml / App.xaml.cs            应用资源、DataTemplate、启动
├─ WPFSelfAccount.csproj              WPF 工程（net10.0-windows）
├─ WPFSelfAccount.sln                 解决方案
├─ Directory.Packages.props           NuGet 中央版本管理
├─ Assets/app.ico                     应用图标（复制自原工程）
├─ Behaviors/PasswordBoxAssistant.cs  PasswordBox 双向绑定行为
├─ Models/Account.cs                  数据模型
├─ Services/
│  ├─ AccountService.cs               加密账户仓库（含同步用加解密/串行化接口）
│  ├─ AccountDbContext.cs             EF Core SQLite 上下文
│  ├─ EncryptUtils.cs                 原 AES/MD5 兼容工具
│  └─ Settings.cs                     数据路径解析
├─ Sync/                              局域网同步（协议 DTO / 状态存储 / 同步服务）
├─ ViewModels/                        MVVM 视图模型（CommunityToolkit.Mvvm）
│  └─ CategoryFilterItem.cs           分类筛选条目（名称/显示名/计数）
├─ Views/                             MainWindow 及全部视图 XAML / code-behind
├─ Styles/Theme.xaml                   全应用控件样式
├─ Docs/                              README 截图
└─ README.md                          本说明
```

## 验证与已知限制

- `dotnet build .\WPFSelfAccount\WPFSelfAccount.sln -c Release -v:minimal`：构建成功，0 个警告、0 个错误。
- 使用隔离的临时 SQLite 数据库进行了 WPF 离屏冒烟验证：加载应用资源与 DataTemplate、显示 1200×760 主窗口、PasswordBox 双向绑定、登录按钮命令、空库首登、分类筛选、实时搜索/清空、Value 显示/隐藏、Modal 新增/校验/取消/编辑、真实 DataGrid `BeginEdit`/`CommitEdit` 内联保存、新增页面提交、删除服务、锁定返回登录、重开数据及错误 Key/IV 拒绝均通过；测试未触碰真实账户数据库。
- 分别调用原 Avalonia 程序集与 WPF 程序集的 `EncryptUtils`，对同一测试明文/Key/IV/CBC/PKCS7 参数得到完全一致的密文，且双向解密还原中文正确。
- 仅有 Windows 桌面实现；Browser、Android、iOS 壳不在本次重构范围。Avalonia 工程及移动端项目原样保留。
- 删除确认使用原生 `MessageBox`，自动化在离屏窗口和程序化命令上完成，没有在交互式桌面会话中人工点按系统对话框。
- 保留原功能范围：没有新增密钥找回、密码修改或导入/导出功能；网络能力仅限上述局域网同步。
- 同步验证：fake 协议 handler 测试 13/13 通过（内容哈希、往返增删改拉、拉/推冲突副本、rejected、vaultId 变化保护与重置、401/连接/500/超时错误、内容哈希去重、并发串行化、状态存储损坏恢复），日志见仓库 `.dsh/handoff/20261222-233315-sync-api/wpf-sync-test.log`；与真实 API 的端到端联调在 sync-api 任务中继续。
