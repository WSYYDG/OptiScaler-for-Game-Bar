# 更新记录

更早的版本见 [Releases](https://github.com/WSYYDG/OptiScaler-for-Game-Bar/releases) 页面。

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
