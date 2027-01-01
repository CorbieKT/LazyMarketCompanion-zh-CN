# Lazy Market Companion 简体中文版

非官方简体中文汉化，基于 [dajoey/lalalazy](https://github.com/dajoey/lalalazy) 的 **Lazy Market Companion v0.2.8.33**（Dalamud API 15）。

这个仓库同时是一个 **Dalamud 自定义插件仓库**，可以直接把下面的地址添加进 XIVLauncher / Dalamud 的插件安装器。

## Dalamud 插件仓库地址

```text
https://raw.githubusercontent.com/CorbieKT/LazyMarketCompanion-zh-CN/main/pluginmaster.json
```

仓库主页：<https://github.com/CorbieKT/LazyMarketCompanion-zh-CN>

## 安装

### 方式一：通过自定义插件仓库

如果你之前安装过官方原版 **Lazy Market Companion**，请先在 `/xlplugins` 中卸载原版后再安装本仓库的汉化版。原版与汉化版的 `InternalName` 同为 `LazyMarketCompanion`、版本号同为 `0.2.8.33`，只取消启用仍可能保留原版的安装记录；两者不应同时启用。

1. 在游戏内打开 `/xlplugins`，确认已卸载官方原版。
2. 打开插件安装器的设置，找到“自定义插件仓库 / Custom Plugin Repositories”（不同 Dalamud 版本译名可能略有不同）。
3. 添加上面的 `pluginmaster.json` 地址并保存，然后刷新插件列表。
4. 找到 **Lazy Market Companion（自动上架与调价）** 并安装；安装后按提示重载插件或重启游戏。
5. 在聊天栏输入 `/lmc` 打开主窗口。

### 方式二：从 Releases 下载安装包

1. 打开本仓库的 [Releases](https://github.com/CorbieKT/LazyMarketCompanion-zh-CN/releases)。
2. 下载 `LazyMarketCompanion.zip`。
3. 完全退出游戏，把压缩包里的三个文件解压到：

   ```text
   %APPDATA%\XIVLauncherCN\devPlugins\LazyMarketCompanion\
   ```

   确保该文件夹下直接有 `LazyMarketCompanion.dll`、`LazyMarketCompanion.json` 和 `ECommons.dll`，不要多套一层文件夹。
4. 启动游戏，在 `/xlplugins` 中启用 **Lazy Market Companion（自动上架与调价）**，然后用 `/lmc` 打开。

## 已汉化范围

- 主窗口的“自动上架 / 价格匹配 / 价格上下限 / 库存 / 雇员与快捷键”页面
- 背包旁自动上架面板、批量确认窗口、状态提示
- 雇员列表和出售列表上的悬浮按钮
- 物品提示中的库存归属、探险战利品、装备移入兵装库、操作日志
- 聊天反馈、报错、库存右键菜单、问题报告和更新弹窗

术语统一为：**自动上架 / 自动调价 / 回收到背包**。

以下内容有意保留原文：

- 游戏内物品名、市场分类、雇员名（由客户端语言决定）
- AutoRetainer、Universalis、AllaganMarket、PandorasBox 等第三方名称
- 更新日志的旧版本正文（最新版本块顶部有中文汉化说明）
- 插件日志中的英文诊断行（方便按上游关键字搜索排错）

汉化不改变功能逻辑、默认设置、存档格式、`/lmc` 命令与网络请求。

## 仓库结构

```text
pluginmaster.json                      Dalamud 自定义仓库索引
assets/lazymarketcompanion-icon.png    插件图标
src/LazyMarketCompanion/               汉化后的插件源码
src/Shared/                            构建所需的共享源码（仅保留用到的 5 个目录）
tests/LazyMarketCompanion.UiHarness/    离线界面渲染测试（已同步中文文案）
tests/HarnessShared/UiRender/           离线渲染器
build.ps1                              本地构建并生成 Release 用 zip
CHANGELOG.md                           中文维护版更新记录
LICENSE                                GNU AGPL v3
```

## 本地构建

需要：

- .NET 10 SDK（仅安装 .NET 运行时不够）
- 已安装的 Dalamud API 15 开发文件，目录中至少包含 `Dalamud.dll`、`Dalamud.Bindings.ImGui.dll`、`cimgui.dll`

在 Windows PowerShell 中：

```powershell
$env:DALAMUD_HOME = "$env:APPDATA\XIVLauncherCN\addon\Hooks\dev\"
.\build.ps1
```

脚本会调用 `dotnet build` 并生成：

```text
dist\LazyMarketCompanion.zip
```

zip 根目录只有三个文件：

```text
LazyMarketCompanion.dll
LazyMarketCompanion.json
ECommons.dll
```

如果 PATH 里的 `dotnet` 没有 SDK，可用 `-Dotnet` 指向带 SDK 的 `dotnet.exe`：

```powershell
.\build.ps1 -Dotnet "D:\path\to\dotnet-sdk\dotnet.exe"
```

### 可选：离屏界面测试

```powershell
$env:DALAMUD_HOME = "$env:APPDATA\XIVLauncherCN\addon\Hooks\dev\"
$env:DalamudLibPath = "$env:APPDATA\XIVLauncherCN\addon\Hooks\dev"
$env:LALA_UI_ASSET_DIR = "$env:APPDATA\XIVLauncherCN\dalamudAssets\8\UIRes"
dotnet run --project tests\LazyMarketCompanion.UiHarness -c Release -- --game --strict-glyphs
```

其中 `LALA_UI_ASSET_DIR` 需要包含 `NotoSansCJK-Medium.ttc` 与 `FontAwesome710FreeSolid.otf`。测试不启动游戏，只在 CPU 上渲染窗口并检查中文字形。

## 维护与发布流程

1. 修改 `src/LazyMarketCompanion/` 或 `src/Shared/` 下的源码。
2. 同步更新版本（本轮为 `0.2.8.33`）：
   - `src/LazyMarketCompanion/LazyMarketCompanion.csproj` 的 `Version`、`AssemblyVersion`、`FileVersion`
   - `src/LazyMarketCompanion/LazyMarketCompanion.json` 的 `AssemblyVersion`
   - `pluginmaster.json` 的 `AssemblyVersion`、`Changelog`、`DownloadLinkInstall`、`DownloadLinkUpdate`
   - `src/LazyMarketCompanion/CHANGELOG.md` 最新版本块
3. 运行 `.\build.ps1`，确认生成 `dist\LazyMarketCompanion.zip`。
4. 提交并推送到 `main`。
5. 在 GitHub 的 **Releases** 新建 tag，例如 `v0.2.8.33-zh-CN`（必须与 `pluginmaster.json` 里的下载链接一致；当前首发版本使用该 tag）。
6. 把 `dist\LazyMarketCompanion.zip` 作为该 Release 的资产上传，文件名必须是 `LazyMarketCompanion.zip`。
7. 用浏览器打开 `pluginmaster.json` 的 raw 地址，确认新版本号与下载链接已经生效。

`DownloadLinkInstall` / `DownloadLinkUpdate` 的格式：

```text
https://github.com/CorbieKT/LazyMarketCompanion-zh-CN/releases/download/v<版本或发布标签>/LazyMarketCompanion.zip
```

> 版本号必须大于等于上一次发布，否则 Dalamud 不会提示更新。首次汉化版沿用官方 `0.2.8.33`；之后发布新的汉化修正时，建议提升到更高的补丁号或修订号。

## 从上游更新源码

上游仓库：<https://github.com/dajoey/lalalazy>

汉化涉及的主要文件：

- `src/LazyMarketCompanion/Windows/ConfigWindow.cs`、`AutoMarketPanelWindow.cs`
- `src/LazyMarketCompanion/Plugin.cs`、`Communicator.cs`、`MarketAutomation.cs`
- `src/LazyMarketCompanion/Inventory/` 与 `Inventory/Core/`
- `src/LazyMarketCompanion/AutoMarket/` 下返回界面/聊天文案的文件
- `src/Shared/LalaUiKit/Copy.cs`、`LalaTelemetry/ReportPopup.cs`、`LalaTelemetry/DalamudTelemetry.cs`、`LalaChangelog/ChangelogWindow.cs`

更新到新的上游版本时，建议先用上游原版对照这些文件，只合并功能改动，再重新应用中文文案；不要直接用上游文件整文件覆盖，否则会丢失汉化。`tests/LazyMarketCompanion.UiHarness/OverlayMirror.cs` 和 `Scenarios.cs` 中镜像了悬浮按钮/弹窗的文案，改相关界面时也要同步它们。

## 许可与署名

- 原项目：**Lazy Market Companion / lalalazy**，作者 **dajoey**，GPL 许可证为 **AGPL-3.0-or-later**。
- 本仓库是非官方简体中文汉化，不隶属于 dajoey 或 lalalazy；原项目作者未对本汉化提供背书。
- 汉化与仓库维护：CorbieKT。
- 许可证全文见 [LICENSE](LICENSE)。
