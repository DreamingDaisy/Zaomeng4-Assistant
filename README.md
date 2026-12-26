<div align="center">
  <img src="docs/images/brand-logo.png" alt="造梦行囊徽标" width="88" height="88" />
  <h1>造梦行囊</h1>
  <p><strong>《造梦西游4》开源 Windows 桌面日常与物资助手</strong></p>
  <p>
    <img alt="Platform" src="https://img.shields.io/badge/Windows-10%20%2F%2011-262119?style=flat-square&labelColor=141518&color=CFA15A" />
    <img alt=".NET 10 WPF" src="https://img.shields.io/badge/.NET%2010-WPF-262119?style=flat-square&labelColor=141518&color=CFA15A" />
    <a href="../../releases/latest"><img alt="GitHub Release" src="https://img.shields.io/github/v/release/DreamingDaisy/Zaomeng4-Assistant?style=flat-square&label=Release&labelColor=141518&color=62B388" /></a>
    <a href="LICENSE"><img alt="License GPL-3.0" src="https://img.shields.io/badge/License-GPL--3.0-262119?style=flat-square&labelColor=141518&color=CFA15A" /></a>
  </p>
</div>

> **下载与发布说明**  
> 本项目免费开源，唯一官方发布渠道为本仓库的 **[Releases 页面](https://github.com/DreamingDaisy/Zaomeng4-Assistant/releases/latest)**（点开后在下方 `Assets` 中下载 **`Zaomeng-Windows.zip`**；**不要**点网页上方的绿色 `Code → Download ZIP`，那是开发源码）。  
> 开发初衷是帮玩家省下重复的日常操作时间，**不存在任何收费版本、卡密或赞助解锁功能**。请勿向任何第三方付费购买或下载来源不明的二次打包程序，以免造成财产或账号损失。

---

[查看版本公告](docs/RELEASE_NOTES.md) · [公告窗口预览](docs/images/release-notice.png)

## 界面预览

内置 **玄墨深色（默认）** 与 **宣纸浅色** 两套主题，顶栏一键切换，并支持 `Ctrl+K` 快速直达各个功能页。

以下截图使用离线示例数据，活动档期和剩余次数以游戏内显示为准。

### 活动任务 · 查看剩余次数，批量加入免费活动（玄墨深色）
![活动任务页显示各项剩余次数、签到进度和批量加入免费活动的入口](docs/images/hero-current-events-dark.png)

### 活动指南 · 查看须弥山天气、活动档期和背包进度（宣纸浅色）
![活动指南显示须弥山天气、骑装采集次数和凶兽入侵适用关卡入口](docs/images/current-events-live-light.png)

<table>
  <tr>
    <td width="50%">
      <strong>副本刷取 · 查看主要掉落和凶兽入侵提示</strong><br/>
      <img src="docs/images/farming-drops-dark.png" alt="噩梦副本彼岸花海的主要掉落、续打首领和凶兽入侵提示" />
    </td>
    <td width="50%">
      <strong>生存大冒险 · 使用每日免费次数自动答题</strong><br/>
      <img src="docs/images/survival-auto-dark.png" alt="生存大冒险的免费答题入口和加入执行方案按钮" />
    </td>
  </tr>
  <tr>
    <td width="50%">
      <strong>快速跳转 · 按 Ctrl+K 搜索页面和活动</strong><br/>
      <img src="docs/images/command-palette-dark.png" alt="快速跳转面板列出常用页面和对应快捷键" />
    </td>
    <td width="50%">
      <strong>物资管理 · 按品质整理装备，预览可腾出的格数</strong><br/>
      <img src="docs/images/hero-inventory-dark.png" alt="装备背包按品质生成清单，右侧预览所选装备和预计腾出的格数" />
    </td>
  </tr>
</table>

---

## 核心功能一览

| 模块 | 主要能力 |
| --- | --- |
| **当期活动与日常** | 按北京时间筛选任务，导入日常方案含守卫四门和领取、投掷 4399 骰子。神秘商店按今日进度补足 3 次，可选固定次数、高摊偏好及单笔灵魂上限。可查云霄日历、凶兽地图、须弥山天气、花印兑换和限时商品。迷宫寻宝需单独加入，最多花费 20,000 灵魂解除冷却。生存大冒险仅使用当日免费机会，星期和自定义答案仅供离线推衍。九转炼丹及练习工具只在本次连接核实活动开放时显示。 |
| **副本刷取与掉落预览** | 主线 66 关、噩梦 35 关、罗汉堂 27 张独立试炼地图等均可预览主要掉落。快捷副本支持按首领或物品搜索，剩余次数和解锁进度以存档读取为准。 |
| **操作保护与防误触** | 刷本前自动核对关卡前置、角色等级和背包空位，避免新号误刷未解锁关卡或跑进已下架的旧活动；结算间隔过快时会提醒并支持一键设为推荐耗时，同时支持设置点券消费上限，防止手滑多花。 |
| **悬赏与时光之舟** | 支持查看普通悬赏刷新倒计时、双倍奖励与神域悬赏；时光之舟（周五至周日开放）可实时查看今日剩余重置次数及各项重置状态。 |
| **背包整理与打造预算** | 一键读取道具、装备和羽毛背包，支持按名称、品质、部位筛选，清理前先预览能腾出多少格子，也支持多件装备同屏对比属性。支持 317 件装备和 20 种法宝的材料预算，含七个角色的幻响防具。商城按商品和物品分别核对累计限购与周限购。 |
| **宠物与坐骑** | 支持按生命、攻击、防御以及潜力、根骨、灵力多条件筛选宠物和坐骑，方便管理出战、保存捕捉条件，并对照前后背包变化。 |
| **多套配置与在线更新** | 支持多套本地配置自由切换、保存时自动备份，截图录屏前可一键隐藏账号信息；支持软件内检查更新，自动选择更快的下载线路，并核对安装包完整无篡改后再安装。 |

---

## 新手三步上手指引

### 第一步：确认系统环境
- **操作系统**：Windows 10（版本 2004 及以上）或 Windows 11（64 位）
- **运行依赖**：
  - [.NET 10 Desktop Runtime（x64）](https://dotnet.microsoft.com/download/dotnet/10.0)
  - Microsoft Edge WebView2 Runtime（Windows 11 默认自带，Win10 如缺失可从[微软官网](https://developer.microsoft.com/microsoft-edge/webview2/)安装）
- *(安装包已自带所需运行组件，普通用户不需要额外安装 Python)*

### 第二步：下载并完整解压
1. 点此进入 **[最新正式版下载页（Releases）](https://github.com/DreamingDaisy/Zaomeng4-Assistant/releases/latest)**（也可在仓库右侧栏找到 **Releases** 点进去）。
2. 翻到页面底部的 **`Assets`** 区域，点击 **`Zaomeng-Windows.zip`** 开始下载（注意不要下载 `Source code` 源码压缩包）。
3. **请务必完整解压**到一个有写入权限的独立文件夹（例如 `D:\Tools\造梦行囊\`），**不要**直接在压缩包里双击运行，也不要放到 `C:\Program Files\` 下。
4. 双击运行 **`造梦行囊.exe`** 即可启动。你的方案、设置和运行记录都会保存在程序旁边的 `UserData` 文件夹里。

### 第三步：登录存档并开始使用
1. 启动后点击右上角 **「登录游戏」** 或左侧 **「账号存档」**。
2. 点击 **「登录官方账号」**，在弹出的 4399 官方网页中正常登录，随后点击 **「授权并读取存档」**。
3. 在存档列表中选择要进入的角色槽位，进档后就会自动同步灵魂、体力与点券余额，之后就能直接使用日常、刷本和背包工具了。

> **同账号在线提醒**  
> 同一个游戏存档同一时间只能在一个地方登录。想切回网页或官方客户端玩时，先在「账号存档」点一下 **「断开游戏连接」** 就好，避免两边互顶下线。

---

## 安全与隐私说明

- **官方网页登录，不保存密码**：登录全程在 4399 官方网页里完成，软件不保存密码，也不会收集或上传你的账号信息。
- **高风险操作多重确认**：出售装备道具、分解羽毛、商城兑换、删档或放生宠物等无法撤销的操作，都会先弹出确认窗，高风险操作还需要手动输入确认文字，防止误点。
- **异常主动停机，不盲目重试**：自动放生等进阶功能默认关闭；万一遇到网络波动或结果没能确认，软件会主动停下来等你同步核对，不会盲目重复提交。
- **一键隐藏隐私**：点击账号名或「隐藏账号信息」，就能一键遮住账号和角色编号，方便截图、录屏或分享交流。
- **自动备份，升级不丢配置**：每次保存都会自动留一份备份；升级新版本时也会自动保留你的 `UserData` 文件夹，不用重新配方案。

---

## 常见问题（FAQ）

<details>
<summary><strong>1. 双击 造梦行囊.exe 没反应或提示缺少环境怎么办？</strong></summary>

请先下载安装微软官方的 **.NET 10 Desktop Runtime (x64)**（注意选择带 `Desktop` 字样的桌面版，不要下错成控制台版）。装好后重新双击打开即可。
</details>

<details>
<summary><strong>2. 如何从旧版本升级并保留原有方案和配置？</strong></summary>

- **软件内直接更新**：在「设置 → 软件更新」点击「检查更新」，下载完成后点击「重启并安装」，原来的方案和设置会自动保留。
- **手动升级**：先关闭旧版并备份整个 `UserData` 文件夹，将新版解压到新目录后，把备份的 `UserData` 复制到新版 `造梦行囊.exe` 旁边即可。
</details>

<details>
<summary><strong>3. 为什么背包或商城里没有显示游戏图标？</strong></summary>

为了尊重版权、也方便控制安装包体积，软件没有内置游戏原图。如果想看图标，可以在对应页面勾选显示图片并指定本地图包目录，或在「设置 → 外观」里按需开启在线补图（默认关闭，不会携带任何账号信息）。
</details>

<details>
<summary><strong>4. 为什么不要从第三方群聊或网店购买本工具？</strong></summary>

本项目代码全部开源，最新正式版始终在本仓库 Releases 免费发布。任何收费转卖不仅违背开源初衷，还存在被篡改植入恶意代码、盗取账号的风险。
</details>

---

## 获取安装包与问题反馈

### 再次确认下载位置（首次使用 GitHub 必看）
- **安装包直达地址**：👉 **[点击前往 Releases 最新版本](https://github.com/DreamingDaisy/Zaomeng4-Assistant/releases/latest)**
- **下载哪个文件**：在页面最下方的 **`Assets`** 列表中，点击 **`Zaomeng-Windows.zip`**（约 20 MB，已内置运行所需环境，解压即用）。
- **常见误区**：不要点击仓库主页上方的绿色 `<> Code → Download ZIP`，也不要下载 `Assets` 里的 `Source code (zip/tar.gz)`，那些都是给开发者看的源代码，里面没有 `造梦行囊.exe`。

### 问题反馈与功能建议（Issues）
如果你在使用过程中遇到任何异常、Bug、游戏活动变动，或者有更好的功能建议，非常欢迎到 **[Issues 页面](https://github.com/DreamingDaisy/Zaomeng4-Assistant/issues)** 点击右上角 **`New issue`** 反馈：
- 反馈 Bug 时，建议附上：**当前软件版本号**（可在「设置 → 软件更新」查看）、**具体操作步骤**、以及**报错提示或相关截图**；
- 贴图前记得打开右上角或账号页的**「隐藏账号信息」**（或自行打码），避免暴露个人账号与存档隐私。

> 如果「造梦行囊」帮你省下了不少日常时间，欢迎点击页面右上角的 **⭐ Star** 支持一下，让更多《造梦西游4》玩家在搜索时能直接找到这个免费开源版本，少踩收费倒卖的坑。

---

## 开发者构建与离线测试

欢迎开发者审查源码、提交 Issue 或共同完善。本项目采用 **C# / WPF（.NET 10）** 桌面外壳 + **Python 3.12/3.13** 后端 worker 架构，v0.77.1 在本地分别验证核心逻辑、后端、伙伴数据、浅色和紧凑深色桌面界面。动态活动以登录后读取的当期配置和实际回执为准。

### 本地构建环境
- Windows 10/11 + [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（`global.json` 指定 `10.0.101`）
- Python 3.12+（测试推荐 Python 3.13）

### 常用构建与验证命令（PowerShell）

```powershell
# 1. 运行 Python 后端单元测试
Push-Location backend
py -3.13 -B -m unittest discover -s tests
Pop-Location

# 2. 构建 Release 桌面端
dotnet build src/DreamAssistant.Desktop/DreamAssistant.Desktop.csproj -c Release

# 3. 运行 .NET 核心逻辑离线校验
$env:DREAM_ASSISTANT_TEST_PYTHON = (py -3.13 -c "import sys; print(sys.executable)").Trim()
dotnet run --project checks/DreamAssistant.Checks.csproj -c Release -- ./check-data/core-verify
```

### 目录结构

```text
├── src/
│   ├── DreamAssistant.Core/      # 核心模型、方案校验、掉落/解锁目录、配方/商城/更新引擎
│   └── DreamAssistant.Desktop/   # WPF 桌面端界面、玄墨/宣纸双主题与各工作台
├── backend/                      # 协议编解码、游戏会话、安全校验、物资投影与单元测试
├── checks/                       # Core 层离线回归测试套件
├── tools/                        # 官方配置同步、目录核对与运行时打包辅助脚本
└── docs/                         # README 截图与版本发布说明
```

---

## 开源协议与声明

- 本项目基于 **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)** 协议开源，任何二次修改与分发均须遵守 GPL-3.0 协议并保持源码开源。
- 本项目仅供个人学习、资料整理与节省日常操作时间之用，与 4399 及《造梦西游4》官方无任何隶属关系。
- 随包使用的第三方开源协议详见发布包内的 `ThirdPartyNotices` 目录。
- 请合理游戏、遵守平台规则，涉及账号资产与不可逆操作请始终以游戏内实际状态为准。

## Star History

<a href="https://www.star-history.com/#DreamingDaisy/Zaomeng4-Assistant&Date">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=DreamingDaisy/Zaomeng4-Assistant&type=Date&theme=dark" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/svg?repos=DreamingDaisy/Zaomeng4-Assistant&type=Date" />
   <img alt="Star History Chart" src="https://api.star-history.com/svg?repos=DreamingDaisy/Zaomeng4-Assistant&type=Date" />
 </picture>
</a>
