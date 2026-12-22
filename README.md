<div align="center">

<img src="assets/icon.png" width="140" alt="OptiScaler for Game Bar 图标" />

# OptiScaler for Game Bar

**在 Xbox Game Bar 里管理 OptiScaler：安装、切换、更新、接管、卸载。**

个人自用 / 朋友用的小工具 · AMD Radeon 完整支持 · NVIDIA 标准模式 · Windows 11

<a href="https://github.com/WSYYDG/OptiScaler-for-Game-Bar/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/WSYYDG/OptiScaler-for-Game-Bar?style=flat-square&label=release&color=C8102E"></a>
<a href="https://github.com/WSYYDG/OptiScaler-for-Game-Bar/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/WSYYDG/OptiScaler-for-Game-Bar/total?style=flat-square&label=downloads&color=1F8A3B"></a>
<img alt="Windows 11" src="https://img.shields.io/badge/Windows-11-0078D4?style=flat-square">
<img alt="AMD Radeon / NVIDIA" src="https://img.shields.io/badge/GPU-AMD%20Radeon%20%7C%20NVIDIA-76B900?style=flat-square">

</div>

> [!NOTE]
> 本仓库是个人使用的修改版，与 OptiScaler 官方无关。AMD Radeon 支持完整功能（含 FSR 4.1.2 Lite）；NVIDIA 显卡可用「标准模式」安装 OptiScaler；Intel 不做。
> NVIDIA 路径目前只有代码/单元测试，**尚无 N 卡实机验证**；混合显卡（AMD 核显 + NVIDIA 独显）会优先按 NVIDIA 标准模式处理。

## 📥 下载与安装

1. 打开 **[Releases](https://github.com/WSYYDG/OptiScaler-for-Game-Bar/releases/latest)**，下载 `FSR4Lite_x64.zip`
2. 解压后双击 **`Install.cmd`**
3. Windows 会要求一次管理员权限，用来信任安装包证书；按提示继续
4. 安装完成后启动游戏，按 **Win + G**，在 Game Bar 里打开 **OptiScaler for Game Bar** 小组件

**要求：** Windows 11、Xbox Game Bar、AMD Radeon 或 NVIDIA 显卡。

> [!IMPORTANT]
> **旧版首次升级要手动装一次：** 1.1.85–1.1.93 固定的 `install.ps1` 哈希已经过期，旧端会拒绝直接升级到 1.1.96。请下载本页 zip，手动双击一次 `Install.cmd`；之后自动更新恢复。

## ✨ 能做什么

| 功能 | 说明 |
|---|---|
| 🎮 识别当前游戏 | 在游戏里按 Win+G 呼出小组件，它会识别正在运行的游戏和 exe 位置 |
| 📦 一键安装 | 把选中的 OptiScaler 版本装进游戏 exe 目录，自动选 loader（如 `dxgi.dll`） |
| 🗂️ 本地版本库 | 切换多个 OptiScaler 版本；可从 **zip / 7z / 文件夹** 导入本地包（例如 Juij 汉化版），没有网络也能用 |
| 🔄 更新与合并 | 升级到新版 OptiScaler 时，把 `OptiScaler.ini` 按「旧基线 → 你现在的值 → 新包默认值」三方合并，保留你改过的设置 |
| 🧤 接管已有 OptiScaler | 已经手动装过 OptiScaler 的游戏，可以纳入小组件管理；默认先备份旧文件，卸载时可还原 |
| 🧹 卸载还原 | 卸载时把原 loader/备份文件放回去，并清理它自己创建的文件 |
| 🛡️ 反作弊提醒 | 检测到反作弊（如 Anti-Cheat Expert）时，会在接管前用单独的风险确认框提示 |
| 🩹 OptiPatcher | 支持名单里会显示它是否在兼容名单里；预设可选 **自动 / 安装 / 不安装**，卡片上单独显示状态 |
| 🎛️ 安装前预设 | 超分 / FSR4 档位 / 帧生成 / OptiPatcher：在下次安装、接管、重装时套用 |
| 🧠 超分「自动」 | 根据游戏实际支持的 `Upscalers`（+ 兼容名单输入）帮你选：**DLSS → FSR → XeSS**；认不出来就保留 `auto` |
| 🔔 通知与自更新 | 小组件检查本仓库 Releases 自我更新；带通知和游戏内状态提示 |

## 🧩 两种安装模式

- **普通 OptiScaler**（standard）：按所选版本包原样安装。不要求 FSR 4.1.2 文件，也不会把 FSR4 驱动文件写进游戏目录；NVIDIA 只用这个模式。
- **FSR 4.1.2 Lite（一键）**：AMD Radeon 专用，需要先导入 FSR 4.1.2 文件，并写入 Lite 预设。

在「更多设置 → 安装模式」里切换。导入的 FSR 4 文件只会刷新 Lite 模式里的游戏，不会改动标准模式的安装。

## 🚀 第一次使用

1. **先启动游戏**，再按 `Win + G` 打开 Game Bar 和小组件；没启动游戏时卡片会显示「未检测到游戏」
2. 如果版本库还是空的：**更多设置 → 「添加 OptiScaler 版本…（zip / 7z / 文件夹）」**，选中本地 OptiScaler 包或文件夹
3. 在「OptiScaler 版本」下拉里选一个版本
4. 回到游戏卡片，点击安装（或「接管已有 OptiScaler」），按提示确认
5. 重启游戏，在游戏内打开超分选项
6. 需要卸载时在游戏卡片点「卸载」；如果接管时做了备份，卸载后会还原

> 「安装前预设」是**全局共用的一套**，改完要等**下一次安装、接管或重装**才写入。已经装好的游戏不会立刻变。

## 🎛️ 安装前预设的「自动」到底怎么算

这里的「自动」含义不完全一样：

| 预设 | 「自动」的实际行为 |
|---|---|
| **超分** | 看游戏实际检测到的超分 DLL + 兼容名单输入：有 DLSS → `dlss`，否则有 FSR → `fsr`（`ffx`），否则 XeSS → `xess`；都没有就保留 OptiScaler 的 `auto` |
| **FSR4 档位** | 不改，保持包里的 `Fsr4Preset=auto` |
| **帧生成** | 安装时不提前开启（默认是关的）；要开就在安装前选 FSR / XeSS，或装好后在游戏卡片的实验功能里开 |
| **OptiPatcher** | 兼容名单标了 `✨`（OptiPatcher）或者是 DLSS-only 游戏 → 自动装；带反作弊的游戏不自动装 |

**例子：终末地（Vulkan）**

- 它检测到的是 `DLSS`，且有 `DLSS 帧生成` 文件  
- 想「DLSS 输入 → FSR 输出，帧生成也是 DLSS → FSR」：
  - 超分选 **DLSS**（现在选「自动」也会自动选 DLSS）
  - 帧生成选 **FSR**
  - 游戏里打开 DLSS Frame Generation → 输出就是 FSR 帧生成
- OptiPatcher：终末地兼容名单没 `✨`，而且带 ACE，自动不会装，也不需要**

## 🩹 OptiPatcher 是什么，何时装

OptiPatcher 是 OptiScaler 的 ASI 插件，用来在部分游戏里让 AMD 显卡也能选 DLSS，或修复虚幻引擎的图形问题。

- 自动安装时机：**新安装 / 接管 / 重装**时，如果兼容名单有 `✨`，或游戏只有 DLSS，就会把包里的 `OptiPatcher.asi` 复制到 `Optiscaler\plugins\OptiPatcher.asi`
- 也可以手动控制：**更多设置 → 安装前预设 → OptiPatcher → 自动 / 安装 / 不安装**
- 卡片上的 `OptiPatcher：…` 行会显示：兼容名单是否确认支持、是否已安装、是否检测到 `OptiPatcher.asi`、当前预设
- 手动装的 `Optiscaler\plugins\OptiPatcher.asi` 也能被检测到

## ❓ 常见问题

<details>
<summary><b>为什么小组件检测不到游戏？</b></summary>

先启动游戏，再在游戏里按 `Win + G`。小组件只认正在运行的前台游戏窗口。
</details>

<details>
<summary><b>版本列表里没有 OptiScaler 怎么办？</b></summary>

默认不联网拉官方 nightly。请在「更多设置」里用「添加 OptiScaler 版本…」导入本地包（zip / 7z / 文件夹），导入后会自动设为默认。
</details>

<details>
<summary><b>检测到反作弊还能装吗？</b></summary>

会先弹出一张单独的风险确认框，只有你明确点「我已了解风险，继续接管」才会继续。在线反作弊游戏请自己判断是否使用，风险自负。
</details>

<details>
<summary><b>我手动装过 OptiScaler，怎么交给小组件管？</b></summary>

点「接管已有 OptiScaler」。默认会先备份你手动装的文件，卸载时可还原；也可以取消勾选「接管前备份」。装好后启用 `OptiScaler.ini` 的合并更新会保留你的设置。
</details>

<details>
<summary><b>为什么装了某个游戏之后，预设会影响别的游戏？</b></summary>

安装前预设是全局的，只有一套。想给不同游戏不同配置，就在装那个游戏前改预设；或者装好后在游戏卡片里单独调。
</details>

<details>
<summary><b>游戏一打开就闪退怎么办？</b></summary>

先试在小组件里卸载 OptiScaler；如果之前手装过，确认 loader 文件只留一份。若移除 OptiScaler 后仍然闪退，检查游戏自己的 mod / 旧 DLC 解锁补丁等是否和游戏更新不兼容（更新后旧补丁可能导致秒退）。
</details>

<details>
<summary><b>为什么帧生成「自动」没开？</b></summary>

「自动」只是安装时不替你开启。要开帧生成，在安装前预设里选 FSR / XeSS，或安装后到游戏卡片的实验功能里手动开。
</details>

<details>
<summary><b>支持 NVIDIA 吗？</b></summary>

支持（1.1.88 起，标准模式；尚无 N 卡实机验证）。FSR 4.1.2 Lite 是 AMD 专用，NVIDIA 上用不了；NVIDIA 也不会自动安装 OptiPatcher。Intel 不做。
</details>

## 🛠️ 从源码构建

需要 .NET SDK 8 和 Windows SDK（UWP / Game Bar 构建环境）。

```powershell
# 跑测试
dotnet test tests\RalFsr.Tests\RalFsr.Tests.csproj -c Release

# 打包（生成 dist\FSR4Lite_x64.zip）
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Version 1.1.96
```

打包开始时会用 Windows PowerShell 5.1 检查仓库里所有 `.ps1` 的语法（`scripts\check-ps51.ps1`），解析失败就直接停下。

目录：

| 路径 | 内容 |
|---|---|
| `src/RalFsr.Widget` | Game Bar 小组件界面（XAML / C#） |
| `src/RalFsr.Host` | 全权限 helper：找游戏、安装/卸载、自更新、状态服务 |
| `src/Core` | 安装器、兼容列表、预设、INI 合并、解压等核心逻辑 |
| `src/Installer` | 安装包脚本与证书 |
| `tests/RalFsr.Tests` | 单元测试 |
| `scripts/build.ps1` | 构建脚本 |
| `data/framegen-presets.json` | 少量游戏的帧生成预设 |

## 📜 更新记录

见 [CHANGELOG.md](CHANGELOG.md)。最新版本从 [Releases](https://github.com/WSYYDG/OptiScaler-for-Game-Bar/releases) 下载。

## 🙏 致谢

- 原始 **FSR 4.1 Lite** 项目与 ROG Ally Life：<https://github.com/drew1522/fsr4-lite-handheld>
- [OptiScaler](https://github.com/optiscaler/OptiScaler)（cdozdil 与贡献者，GPL-3.0）
- [OptiPatcher](https://github.com/optiscaler/OptiPatcher)（MIT）
- [REFramework](https://github.com/praydog/REFramework)（praydog）
- [OptiScaler 兼容列表](https://github.com/optiscaler/OptiScaler/wiki/Compatibility-List) 与社区贡献者
- AMD FSR、以及 Juij 汉化包作者

本仓库是个人使用/朋友分享的修改版，与 OptiScaler 官方无关；原项目未单独附许可证，二次分发前请先确认原作者及上游的许可。
