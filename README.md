# OptiScaler for Game Bar

个人自用／朋友用的小工具：在 Xbox Game Bar 里一键安装、更新、切换和卸载当前游戏的 OptiScaler。

## 下载与安装

- 下载本仓库 **Releases** 里的 `FSR4Lite_x64.zip`，解压后运行 `Install.cmd`。
- 需要 Windows 11、Xbox Game Bar，以及 AMD Radeon 显卡。

## 更新

- 小组件会检查本仓库的稳定 Releases 来更新自身。
- OptiScaler 使用本地版本库中的 Juij 汉化版；默认使用 `Juij汉化-2026-12-19`，不自动追逐官方 nightly。
- 可以在小组件「更多设置」→「OptiScaler 版本」中切换本地版本。
- 「更多设置」→「添加 OptiScaler 版本…（zip / 7z / 文件夹）」可以从本地压缩包或已解压文件夹导入新版：自动查找 `OptiScaler.dll`、复制进版本库并设为默认，不会联网下载。
- 「接管已有 OptiScaler」时可勾选是否在接管前备份现在的手动版（默认勾选，卸载可还原；不勾选则卸载后不恢复旧手动版）。
- 装好后用「更新 N 个游戏到新版 OptiScaler」或游戏卡片的「更新」按钮更新到所选版本。

## 说明

- OptiScaler 由 cdozdil 及 OptiScaler 贡献者创建，以 GPL-3.0 许可发布；本仓库只是个人使用的更新中转仓库，与 OptiScaler 官方无关。