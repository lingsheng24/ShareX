# ShareX 22.5.2（简体中文）

**简体中文** | [English](README.en.md)

一款免费开源的 Windows 截图、录屏、文件分享与效率工具，本仓库为在官方源码基础上的**定制构建**。

- 上游项目：[ShareX/ShareX](https://github.com/ShareX/ShareX)
- 源码基线：官方主分支 **22.5.0**
- 版本号：**22.5.2**（程序内部 `ProductVersion` 与发布标识一致）
- 许可证：GPL-3.0

---

## 一、这个版本改了什么

在 ShareX 原生能力之上，增加三项改造，其余功能与官方一致。

### 1. 工作栏贴边自动隐藏

操作工具栏（右键托盘图标 →「工作栏」）支持贴边自动隐藏：

| 行为 | 说明 |
|---|---|
| 滑出 | 鼠标移到工具栏本身（收起时为露出的细条）时平滑滑出；靠近但不落在工具栏上不会触发 |
| 收起 | 鼠标离开工具栏约 0.8 秒后自动收起，仅露出细条 |
| 停靠 | 支持上/下/左/右四边，按工作栏当前位置自动判断 |
| 开关 | 右键工作栏标题 → 勾选/取消「贴边自动隐藏」 |
| 热区（可选） | 右键工作栏标题 → 勾选「靠近热区弹出」后，鼠标进入工具栏周围热区即滑出；默认关闭 |

可调参数保存在 `ShareX/ApplicationConfig.json`：

| 键 | 含义 | 默认值 |
|---|---|---|
| `ActionsToolbarAutoHide` | 开关 | `true` |
| `ActionsToolbarAutoHideEdge` | 收起时露出像素 | `8` |
| `ActionsToolbarAutoHideHotZoneEnabled` | 靠近热区弹出开关 | `false` |
| `ActionsToolbarAutoHideHotZone` | 热区宽度（仅在开关开启时生效） | `40` |
| `ActionsToolbarAutoHideDelay` | 收起延迟（毫秒） | `800` |

### 2. 内置截图翻译（中 / 英 / 日互译）

工作栏新增「截图翻译」按钮（文/A 图标），全流程内置，不依赖第三方翻译软件：

1. 点击按钮 → 进入 ShareX 框选模式
2. 框选画面 → 内置 PaddleOCR（PP-OCRv6 模型，本地推理）识别文字
3. 弹出结果窗口：上方为 OCR 原文，下方为译文
4. 可切换目标语言（英文 / 中文 / 日文），一键复制译文

- 目标语言**按源语言自动选择互译方向**：中文 → 日文、日文 → 中文、英文 → 中文；也可手动切换后重新翻译
- 翻译调用免费在线接口（MyMemory），无需 API 密钥，**使用时需联网**；离线环境下 OCR 仍可用
- 该按钮与其他按钮一致，可在工作栏右键 →「编辑」中增删、排序，位于「工具」分类，名称为「截图翻译 (中英日互译)」

### 3. 截图选后停留与就地快捷动作栏

区域截图框选完成后不再立即关窗，选区保持在 8 个控制点可调整的状态，并在选区正下方弹出快捷动作栏：

| 按钮 | 行为 |
|---|---|
| 复制 | 把选区写入剪贴板，随后关闭截图窗口 |
| 保存 | 走现有「截图后任务」中的保存流程落盘 |
| 标记 | 进入标注编辑器（箭头、矩形、文字、马赛克等） |
| 贴图 | 把选区钉在屏幕最上层，可拖动、缩放、双击关闭 |
| 视频录制 | 直接以当前选区为录制区域开始录屏，无需二次框选 |

- 动作栏贴合选区居中显示，下方空间不足时自动翻到选区上方
- `Esc` 分级处理：第一次退回重新框选，第二次才取消整次截图
- 所有按钮复用现有后端实现，未改截图内核

### 修复记录

| 版本 | 内容 |
|---|---|
| v1.0 | 工作栏贴边自动隐藏；内置截图翻译（框选 → 本地 OCR → 在线互译 → 结果窗口） |
| v1.1 | 修复中↔日译文显示为 `\u30b9\u30bf…` 转义乱码（改用 `System.Text.Json` 反序列化）；修复顶部停靠时贴边收起后鼠标靠近无法唤出；目标语言改为按源语言自动互译 |
| 22.6.0 | 版本号改为 22.6.0 并以 .NET 11 SDK 重新编译，程序内部版本同步；安装界面新增简体中文（含任务描述与卸载提示）；发布包剔除调试符号与个人配置 |
| 22.5.1 | 自动隐藏从「靠近热区即弹出」改为「仅鼠标落在工具栏可见区域时弹出」（收起后以露出的细条为触发区）；原热区判定改为可选，右键菜单「靠近热区弹出」或 `ActionsToolbarAutoHideHotZoneEnabled` 可开启；按补丁版本递增规则发布 |
| 22.5.2 | 新增区域截图选后停留与就地快捷动作栏（复制/保存/标记/贴图/视频录制）；修复滚动截图无法滚动（目标窗口激活受 Windows 前台锁定限制失败，改用附加线程输入 + 重试，避免滚轮发错窗口后误判已到底）；新增中文使用手册并随安装包分发 |

---

## 二、下载与安装

发布页：<https://gitcode.com/JinFengjian/sharex-enhanced/releases>

当前版本 `v22.5.2` 提供安装包：

- 文件名：`ShareX-22.5.2-setup-x64.exe`
- 大小：121,606,381 字节（约 116.0 MB）
- SHA256：`19074a67c7a2fba960fabb9d82b437ffbb82e045fd132ae406d2a578256eff39`

安装说明：

1. 双击安装包，按向导完成安装，默认目录 `Program Files\ShareX`（非管理员账户则为用户目录）
2. **安装界面支持简体中文与英文**：启动后先选择安装语言，Windows 中文系统会自动预选「简体中文」；许可协议、目标位置、附加任务与卸载提示均已中文化
3. 安装包自带 .NET 运行时与 `ffmpeg.exe`，无需预装环境
4. 可选组件：桌面快捷方式、右键菜单「Upload with ShareX」、开机启动、浏览器扩展支持
5. 卸载通过「设置 → 应用」或开始菜单卸载项完成，用户配置与历史记录保留
6. **使用手册**：软件主界面左侧菜单或托盘右键菜单 →「使用手册」即可打开；也可从开始菜单 → ShareX → 使用手册 打开

> 校验完整性（PowerShell）：`Get-FileHash .\ShareX-22.5.2-setup-x64.exe -Algorithm SHA256`

---

## 三、从源码构建

### 环境要求

- Windows 10 1809 及以上 / Windows 11
- **.NET 11 SDK**：项目目标框架为 `net11.0-windows10.0.22621.0`，低于 .NET 11 的 SDK 无法编译
- Visual Studio 2022 或 JetBrains Rider（可选，命令行亦可）

### 编译

```powershell
# 还原并编译
dotnet build ShareX.sln -c Release -r win-x64

# 自包含发布（含运行时，可直接分发）
dotnet publish ShareX/ShareX.csproj -c Release -r win-x64 --self-contained -o .\publish
```

产物默认位于 `ShareX/bin/Release/win-x64/`。

### 打安装包

仓库自带 Inno Setup 脚本 `ShareX.Setup/InnoSetup/ShareX-setup.iss`：

1. 安装 [Inno Setup 6](https://jrsoftware.org/isdl.php)（或 `winget install JRSoftware.InnoSetup`）
2. 将编译产物整理到脚本约定的目录结构
3. 执行 `ISCC.exe ShareX.Setup\InnoSetup\ShareX-setup.iss`

安装界面语言：`[Languages]` 段定义 `en`（`compiler:Default.isl`）与 `zh`（`ChineseSimplified.isl`）。简体中文语言文件随仓库分发于 `ShareX.Setup/InnoSetup/ChineseSimplified.isl`（源自官方 issrc 译本），无需另行下载；若需其他语种，把对应 `.isl` 放到同目录并在 `[Languages]` 中登记即可。任务描述与卸载提示通过 `[CustomMessages]` 的 `en.*` / `zh.*` 成对定义，新增语种时需同步补齐，否则编译期会告警。

---

## 四、目录结构

| 目录 | 用途 |
|---|---|
| `ShareX/` | 主程序（UI、截图、工作栏、任务链） |
| `ShareX.HelpersLib/` | 通用工具库 |
| `ShareX.HistoryLib/` | 历史记录存储 |
| `ShareX.ImageEditor/`、`ShareX.PhotoEditor/` | 图像编辑器与图层编辑器 |
| `ShareX.ImageEffectsLib/` | 图像特效 |
| `ShareX.OCR/` | OCR 封装（PP-OCRv6 模型位于发布目录 `Models/`） |
| `ShareX.UploadersLib/` | 上传目标实现 |
| `ShareX.Setup/` | 安装包工程（Inno Setup） |
| `ShareX.NativeMessagingHost/` | 浏览器扩展本地消息宿主 |

---

## 五、版本说明

对外版本号为 **22.5.2**，源码基线为官方主分支 **22.5.0**，程序集版本已同步为 22.5.2。

- 版本号唯一落点为 `Directory.build.props` 中的 `<Version>22.5.2</Version>`
- 该目标框架为 `net11.0-windows10.0.22621.0`，须以 **.NET 11 SDK** 编译；低版本 SDK 会直接报错
- 本版已用 .NET 11 SDK 重新编译，`ShareX.exe` 的 `FileVersion` 与 `ProductVersion` 均为 22.5.2，与安装包名称一致
- 22.5.1 → 22.5.2 为补丁递增，新增区域截图快捷动作栏与滚动截图修复；上游基线仍为 22.5.0，不含上游 22.6.0 的功能变更

---

## 六、已知限制

- 翻译依赖网络，离线时仅 OCR 可用；MyMemory 免费接口约每日 5000 次调用额度
- 若通过代理联网，需保证系统代理可被 .NET 程序读取（默认读取）
- 纯日文汉字（不含假名）可能被识别为中文，属字符范围判定的固有边界
- 非简体中文界面下，新增按钮名称沿用英文资源，未做本地化

---

## 七、许可与致谢

- 本项目遵循 **GNU General Public License v3.0**，见 [LICENSE.txt](LICENSE.txt)
- 原始版权归 ShareX 团队及贡献者所有，本项目仅在其基础上做有限改造
- 官方站点：<https://getsharex.com> ；官方文档：<https://getsharex.com/docs>
- 二次分发须同样以 GPL-3.0 开源，并保留原始版权声明
