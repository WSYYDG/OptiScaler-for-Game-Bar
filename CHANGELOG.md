# 更新记录

更早的版本见 [Releases](https://github.com/WSYYDG/OptiScaler-for-Game-Bar/releases) 页面。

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
