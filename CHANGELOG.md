# 更新记录

更早的版本见 [Releases](https://github.com/WSYYDG/OptiScaler-for-Game-Bar/releases) 页面。

## 1.1.96 — 修好 Windows PowerShell 5.1 手动安装

- 修：1.1.95 给 `install-safe.ps1` 加的中文错误信息没有 UTF-8 BOM。Windows PowerShell 5.1 会按 ANSI 代码页读取无 BOM 的脚本，中文 Windows 上会变成 ParserError，手动入口连 UAC 都到不了。现在该文件带 UTF-8 BOM，5.1 可正常解析
- `install.ps1` 没有改，自更新固定的 install.ps1 哈希仍一致
- 防漏：`build.ps1` 在开始前用 Windows PowerShell 5.1 的 `Parser.ParseFile` 检查仓库内全部 `.ps1`；新增回归测试。125/125 通过

## 1.1.95 — 最终审查收尾

- 正确性：立即更新/重装成功后会清掉旧的 pending，避免 watcher 把刚升到的版本改回排队版本；自动更新关闭时，REFramework 下载失败也可在下次打开小组件时补装，并修正 Insert 菜单快捷键；Vulkan 游戏排队时不再把图形 API 记成 DX12；`Reinstall` 恢复手动版后重新接管的分支补回标准诊断日志/Lite 收尾
- 稳定：接管/重装成功但收尾写 ini 失败时不再报“失败”并漏登记；pending update 读 manifest 短暂失败时不再拿旧对象写回旧 build；`RenderUnavailable` 清空 loader 选项后会重置缓存
- 安全/边界：`install-safe.ps1` 连 `%TEMP%` 路径里的单引号也处理；顶层（无 section）的用户 INI 键不再被挪进最后一个 section
- 测试：重置 `FrameGenPresets` 静态缓存、增加顶层 INI 与 FSR4 回滚测试；124/124 通过

## 1.1.94 — 安装依赖失败不再假装「已经装好了」

- `install.ps1` 的依赖安装只把「当前用户已有同版本或更高版本」当成功；包损坏、没权限、磁盘满等失败会打印实际错误并终止，而不是一律写 `(already present)`
- 自更新固定的 `install.ps1` SHA-256 随更新为新值；**1.1.85–1.1.93 的旧端仍只认旧哈希，首次升级需要手动运行一次新 zip 里的 `Install.cmd`**，之后自动更新恢复
- 121/121 单测通过（新增安装脚本哈希对自更新固定的回归）

## 1.1.93 — 清掉 1.1.92 的后置项

- pending 重装/接管补回正常 Lite 安装的收尾：标准模式打开诊断日志；Lite 模式补 REFramework（缓存包）和 FSR 2 输入（记录 pending 时的图形 API）；立即接管也走同一套收尾
- State 刷新每轮只取一次模块快照和一次 OptiScaler.log，`Check`、`GraphicsApi`、帧生成状态改用这份快照（原来每 2 秒重复读最多 2 MB 日志和多次枚举模块）
- 删除从未下发的 `autoFix` 死字段和 `AutoFixBanner` 死 UI
- 120/120 单测通过（新增 Graphics API 快照测试与接线断言）；NVIDIA 路径仍**尚无 N 卡实机验证**

## 1.1.92 — 1.1.91 全项目审查后的修复

- 正确性：OptiScaler.ini 三路合并保留玩家新增的键和自定义段；重装/接管的 pending 路径补回 NVIDIA 门槛与不支持的显卡拦截；单游戏“更新”在游戏运行时改为关游戏后自动更新；状态刷新不再因只读 ini 整份失败
- 数据安全：卸载不再递归删除 REFramework 目录或配置（保留玩家 mod）；InstallRegistry 的 Add/Remove 不再把暂时读不到 manifest 的游戏永久丢掉；Lite 的 FSR4 刷新改为有备份、失败回滚；卸载/代理切换等保存失败会回滚；删除外部 manifest 路径前先校验 `EngineIniCreatedDir`
- 安全：自更新网络失败不再说“已是最新”；`pending.txt` 只能指向 UpdateRoot 下的 GUID 目录；自更新下载/解压有大小上限；OptiScaler 自动下载要求 GitHub 的 SHA-256 digest
- 界面：连接/deferral 竞态、状态失败残留旧按钮、state 响应序号回查、安装模式默认值跟随已装游戏、反作弊确认默认键、忙碌时漏禁的按钮等已修
- 安装：新增 install-safe.ps1，解压目录含单引号时转到无引号临时目录再运行；固定的 install.ps1 未改（自更新哈希仍为 843cf8…）
- 118/118 单测通过；NVIDIA 路径仍**尚无 N 卡实机验证**

## 1.1.91 — 清理 1.1.89 留下的标准模式 FSR4 文件

- 修：1.1.90 只阻止以后把 FSR 4 文件刷进标准安装；1.1.89 已经写进去的仍残留。现在打开小组件时，对没在运行的标准安装，会删除应用记录过的 `OptiScaler\amdxcffx64.dll` / `amdvkffx64.dll` 并清掉 `Fsr4Version`；没有登记在 `CreatedFiles` 的用户文件不删。
- 补：入口接线测试锁定 HostService 的 4 个 Lite 入口、GameWatcher 的 2 个 pending 路径都走同一个 NVIDIA 优先判定；状态刷新还会执行旧污染清理。
- README 写清两种安装模式：普通 OptiScaler 不写 FSR 4 文件；只有 FSR 4.1.2 Lite 使用它们。
- 109/109 单测通过。

## 1.1.90 — 修 NVIDIA 标准模式的漏口

- 修：`RefreshFsr4` 只刷新 `lite` 安装；标准模式（含 NVIDIA）再导入 FSR 4 文件时，不再往游戏目录写 `amdxcffx64.dll` / `amdvkffx64.dll`，也不改 `VulkanUpscaler`
- 修：NVIDIA 上强制请求 Lite 且没导入 FSR 4 时，先提示用「标准模式」安装，不再先引导导入 AMD 专用文件；安装、接管、更新、重装四个入口以及关游戏后的待重装/待接管共用同一判断
- 新增 4 条回归单测（standard 的 FSR4 刷新不动、lite 仍更新、NVIDIA Lite 提示顺序、AMD 门槛）；104/104 通过
- NVIDIA 路径仍**尚无 N 卡实机验证**；1.1.88–1.1.89 的兼容性说明不变

## 1.1.89 — 混合显卡优先 NVIDIA；标注未实机验证

- `DeviceCheck.Detect` 遇到 AMD 核显 + NVIDIA 独显时优先选 NVIDIA（游戏通常渲染在独显上），避免误判为 AMD 后开放 FSR4 Lite
- README 明确写：NVIDIA 标准模式**尚无 N 卡实机验证**；混合显卡按 NVIDIA 处理
- 新增真实混合显卡字符串的单元测试

## 1.1.88 — NVIDIA 显卡支持（标准模式）

- `DeviceCheck` 识别 NVIDIA 显卡（GeForce/RTX/Quadro），不再判 Unsupported，可用「标准模式」安装 OptiScaler
- **FSR 4.1.2 Lite 仍仅限 AMD**：NVIDIA 上 Lite 模式选项禁用，Host 也拒绝 Lite 安装/接管/重装
- NVIDIA 上 **不自动安装 OptiPatcher**（OptiPatcher 用来在 AMD 上开 DLSS），状态行提示“自带 DLSS，不需要”
- NVIDIA 的 FSR4 文件区域改为“不需要 FSR4 Lite 文件”，隐藏 FSR4 导入按钮
- README 更新：AMD 完整支持 / NVIDIA 标准模式 / Intel 不做
- 新增 DeviceCheck + OptiPatcher NVIDIA 测试，99/99 通过

## 1.1.87 — 所有安装模式都能看分辨率，开放帧生成面板

- standard 模式也会自动打开 OptiScaler 日志（LogToFile=true / LogLevel=2），主卡片能看到渲染↔输出分辨率
- 「实验功能（帧生成）」不再只限 Lite：DX12 + standard 安装也会显示
- 已安装的 standard 游戏在下一次 Host State 时自动补上日志开关；正在运行的那次会话需重启游戏才生效
- Installer.InstallStandard 仍保持「原样保留包的 ini」的契约；日志开关由 HostService 在安装后/状态刷新时写

## 1.1.86 — 审查修复续篇

- Widget：版本/loader 下拉和已安装列表按内容签名更新，不再每 2 秒 Clear/重建丢失焦点
- Widget：`OnNavigatedFrom` 停轮询并反注册 TargetChanged / VisibilityChanged / HostClient.Starting
- Widget：状态下方的分辨率、兼容性、OptiPatcher 状态和实验功能移回主游戏卡片，不再藏在「更多设置」里
- 网络：阻塞 async 的 4 处改为 `Task.Run + WaitAsync(20s)`，超时不再耗住消息处理、避免同步上下文死锁
- FSR4：WHQL 签名须命中已知官方 SHA-256 白名单；24 小时快速路径 / 相同指纹路径先复验本地签名（加签名缓存）
- 下载：OptiPatcher 缺 GitHub digest 时拒绝下载；REFramework 校验 release asset SHA-256 后才用
- 解压：zip/7z 限制 20000 entries / 512MB 单文件 / 1GB 总展开量
- 依赖：Microsoft.Gaming.XboxGameBar 固定 7.3.2607010，不再跟随 7.*

## 1.1.85 — 审查修复

- 安全：自更新校验 `install.ps1` 哈希、证书指纹和 MSIX 签名者；版本 tag 严格白名单，尝试目录改为 GUID
- 安全：manifest 的所有相对路径统一 containment 校验，拒绝 `..`/绝对路径；非法清单不会触发卸载
- 安全：AppService 只接受本包调用方；游戏内通知开关为关时不再弹窗
- 正确性：卸载保留玩家自己的 `plugins` 文件；备份缺失时停止卸载而不是继续删记录
- 正确性：pending 重装/接管重新 Analyze 游戏，自动超分与 OptiPatcher 判断不再拿空 Upscalers
- 正确性：`Reinstall` 不先卸载；反作弊游戏会提前拒绝，带备份的手动接管可正常切换模式
- 正确性：`UpdateOpti` 有事务快照和失败回滚；`UndoEngineIni` 恢复玩家原值，失败不清跟踪
- 并发：Host 命令、watcher、后台自动更新共用 `FileGate`；manifest/settings/registry 原子写入
- 性能：没有 FSR4 文件时不再永久 2 秒轮询；Widget state 刷新加单飞和序号，旧响应不会覆盖新状态
- 其他：`_widgetUpdating` 正常早退复位；弹窗后若游戏切换会重新确认
- 发布：删除 tag 自动 Release workflow（它会用临时证书覆盖手动签名的安装包）；改为本地构建后手动发布

## 1.1.84 — 超分「自动」变真自动

- 超分预设选「自动」时，会按游戏实际检测到的超分 DLL 和兼容名单输入自动选择：**DLSS → FSR → XeSS**
- 都识别不到就保留 OptiScaler 自己的 `auto`，不瞎选
- 例：终末地（Vulkan、DLSS）会自动选 DLSS
- 新增 5 条测试，共 91 条通过

## 1.1.83 — 检测手动装的 OptiPatcher

- OptiPatcher 状态行除了 manifest 里的版本，还会检测 `Optiscaler\plugins\OptiPatcher.asi` 是否实际存在
- 手动安装的 OptiPatcher 现在也会显示「已检测到」

## 1.1.82 — OptiPatcher 自定义预设与状态显示

- 安装前预设新增第 4 个下拉：**OptiPatcher → 自动 / 安装 / 不安装**
- 游戏卡片兼容列表下方新增 `OptiPatcher：…` 状态行（名单确认支持 / 没标记 / 没加载 / 已安装版本）
- 单游戏「更新」后也会补装或刷新 OptiPatcher

## 1.1.81 — 恢复兼容列表网后台刷新

- 修复离线化时被砍掉的 OptiScaler 兼容列表自动刷新（这也是之前认不出 OptiPatcher 支持名单的原因）
- 同时恢复帧生成预设、REFramework、OptiPatcher 的后台刷新
- 加载名单后，龙之剑觉醒等标了 `✨` 的游戏能正确识别 `NeedsOptiPatcher=True`

## 1.1.80 — 反作弊风险优先

- 手动接管且检测到反作弊时，直接弹出合并风险确认框（备份选项也在其中）
- 主按钮变成「我已了解风险，仍要接管」，不用点完普通接管才看到风险提示

## 1.1.79 — 汉化补全

- Host 的安装 / 更新 / 卸载 / 报错 / 通知 / 水印 / 支持报告等约 60 条提示全部中文化
- 自我更新、游戏分析、预设、安装器、错误文案等界面文字补全中文
