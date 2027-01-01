# 桌面音频 · DeskAudio

在 Windows 托盘里切换耳机、音箱和麦克风。你可以把音乐换到桌面音箱，让通话继续走耳机。

**[下载 DeskAudio.exe](https://github.com/Wanchenrui/desk-audio-control/releases/latest/download/DeskAudio.exe)**　·　[v1.8.0 发行说明](https://github.com/Wanchenrui/desk-audio-control/releases/tag/v1.8.0)　·　[升级方法](#安装与升级)　·　[自动切换与调音](docs/usage.md)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/devices-dark.png">
  <img src="docs/screenshots/devices-light.png" alt="桌面音频 1.8.0 设备页，左侧选择播放设备，右侧选择输入和通话设备">
</picture>

图中播放走 HD 600，录音用 MV7，通话输出单独指定给 Sonar Chat。截图来自 1.8.0 窗口，设备和电平使用示例数据。

## 安装与升级

适用于 64 位 Windows，需 .NET Framework 4.8 或更高版本。只需一个 `DeskAudio.exe`。

| 你正在使用的版本 | 操作 |
| --- | --- |
| 首次使用 | [下载最新版](https://github.com/Wanchenrui/desk-audio-control/releases/latest/download/DeskAudio.exe)，放在当前账户可写、准备长期使用的文件夹中，双击运行。 |
| v1.2.0 至 v1.7.0 | 在旧版里打开 **更新 → 立即检查 → 更新至 v1.8.0 并重启**。可以跨版本直升，无需逐个安装中间版本。 |
| v1.0.0 或 v1.1.0 | 在更新页点 **打开发布页**，下载 `DeskAudio.exe`。右键点托盘图标，选择 **退出**，用下载的文件覆盖原文件并运行。以后即可在软件内升级。 |

升级会校验文件大小、SHA-256 和程序集版本，随后在原路径重启，沿用本机设置和设备偏好。新版未正常启动时，更新组件会尝试恢复旧版。每天的后台检查只提醒，安装由你确认。

<details>
<summary>没有看到升级按钮，或下载失败</summary>

- **提示请求受限**　通常无需 GitHub 账户。遇到限流可稍后点「立即检查」，或在更新页允许使用本机已登录的 Git for Windows 或 GitHub CLI。
- **安装目录不可写**　先从托盘退出，再把程序放到当前账户能写入的文件夹。移动后重新开关「登录后在托盘运行」，使登录启动路径指向新位置。
- **已经运行 1.8.0 本地构建**　更新器只安装更高版本。如需确认文件是否相同，请与下方正式附件的 SHA-256 对照。相同则无需替换。
- **需要手动下载**　从 [v1.8.0 发行页](https://github.com/Wanchenrui/desk-audio-control/releases/tag/v1.8.0) 的 Assets 选择 `DeskAudio.exe`。文件大小为 814,592 字节，SHA-256 为 `7c0a78eeef1dce2bc2a70f27099cdceb4f2db5aad638a17c2ae2e2a5eef777c1`。

</details>

## 用 1.8.0 切换设备

**点设备名就切换。** 左列是输出，右列是输入。勾号会在 Windows 确认后移动。只想调某台设备的音量、左右平衡或用途，点行尾的「…」或右键点设备名。主面板上方的两根推子始终控制各自标明的默认设备。

**单独选通话设备。** 在右下角指定通话输出和输入。切换普通输出时会保留指定的通话设备。要让两者一起变，选「跟随默认输出」或「跟随默认输入」。

**从托盘切换。** 左键点托盘图标，选设备后可以接着调音量。点小窗底部的「输入」换麦克风。按 Esc 或点窗口外部收起。右键点托盘图标可打开菜单或退出程序。

<details>
<summary>查看托盘快捷面板</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/tray-dark.png">
  <img src="docs/screenshots/tray-light.png" alt="托盘中的输出列表、音量推子、静音和输入入口">
</picture>

</details>

### 找不到设备

手动列表会显示 Windows 当前活动的端口，包括显示器、数字输出、虚拟线路和排除出自动轮换的设备。刚接入的设备可按 `F5` 刷新。

点右上角 **缺少设备？** 搜索暂时不可用的端口。「已禁用」可从下方进入系统设置手动启用。「未连接」需要先接入设备。「旧记录」只说明 Windows 留有记录。桌面音频不会自动启用这些端口。

<details>
<summary>查看「缺少设备？」窗口</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/missing-dark.png">
  <img src="docs/screenshots/missing-light.png" alt="按名称查找禁用和未连接的端口，从下方进入系统播放或录音设置">
</picture>

</details>

### 勾号已经变了，应用还在原设备出声

打开 **音量混合器**，检查该应用是否指定了单独的输出。部分游戏和通话软件也有自己的设备选项。选「系统默认」后，有些应用要重新开始播放或通话才会跟随。

## 快捷键

| 按键 | 操作 |
| --- | --- |
| `Ctrl + Alt + F8` | 轮换常用输出 |
| `Ctrl + Alt + F7` | 将默认麦克风静音或取消静音 |
| `Ctrl + Alt + F9` | 撤销最近一次自动切换。若已被占用，尝试 `Ctrl + Alt + F6`，以设置页显示为准 |
| `Ctrl + 1` 到 `Ctrl + 4` | 在设备、设置、调音和更新之间切换 |
| `↑` / `↓`、`Enter` | 在设备列表移动焦点，确认后切换 |
| `Shift + F10` | 打开当前行的设备详情 |
| `F5`、`Esc` | 刷新设备、停止试听或麦克风检查 |

关闭主窗口后，程序继续在托盘运行。自动切换可以在 **设置** 中关闭。手动选定设备后，程序会保留选择 30 秒。可从窗口底部的 **切换记录** 查看原因并撤销自动切换。

## 调音与数据

**调音** 支持记忆常用音量、耳机淡入、麦克风检查和耳机 EQ。试听与导出可直接使用，将 EQ 应用到系统需要已为目标端口配置好的 Equalizer APO。

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/equalizer-dark.png">
  <img src="docs/screenshots/equalizer-light.png" alt="耳机 EQ 的滤波曲线、强度、前置增益和参数表">
</picture>

[音量保护、麦克风和 EQ 使用说明](docs/usage.md)　·　[切换逻辑与实测范围](docs/design/10-routing-panel.md)　·　[历史版本](https://github.com/Wanchenrui/desk-audio-control/releases)

设置和切换记录保存在 `%LocalAppData%\DeskAudioControl`。麦克风检查在内存中分析音频。切换记录可在本机查看、导出或清除。

## 从源码构建

在 Windows x64 的 PowerShell 中，从仓库根目录运行以下命令。构建使用 .NET Framework 自带的 C# 编译器。

```powershell
.\Build.ps1
.\DeskAudio.exe
```

运行 `.\tests\Run.ps1` 做离线回归。界面、模拟设备和已发布客户端的升级验证见[维护文档](docs/MAINTENANCE.md)。[设计文档](docs/README.md) 区分已实现行为和后续计划。

## 参考项目

托盘交互参考了 [EarTrumpet](https://github.com/File-New-Project/EarTrumpet)，全局快捷键切换参考了 [SoundSwitch](https://github.com/Belphemur/SoundSwitch)。耳机预设的[测量来源与许可](https://github.com/jaakkopasanen/AutoEq/tree/7ae0f56d53074872b028649617a22bbb4232feb7/results/oratory1990)随导出文件保留。
