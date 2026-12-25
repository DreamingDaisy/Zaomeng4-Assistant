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

## 界面预览

内置 **玄墨流金（深色，默认）** 与 **宣纸朱砂（浅色）** 两套磨砂玻璃质感主题，支持顶栏一键切换与 `Ctrl+K` 全局快速跳转。

### 当期活动专区 · 懒人一键直达（玄墨深色）
![当期活动专区（玄墨深色）](docs/images/hero-current-events-dark.png)

### 宣纸朱砂浅色对照 · 实时剩余次数与活动进度
![当期活动实时状态（宣纸浅色）](docs/images/current-events-live-light.png)

<table>
  <tr>
    <td width="50%">
      <strong>副本刷取 · 全副本主要掉落预览与自动续打 Boss 房</strong><br/>
      <img src="docs/images/farming-drops-dark.png" alt="副本刷取与主要掉落预览" />
    </td>
    <td width="50%">
      <strong>生存大冒险 · 今日免费一键自动最高分答题</strong><br/>
      <img src="docs/images/survival-auto-dark.png" alt="生存大冒险一键自动答题" />
    </td>
  </tr>
  <tr>
    <td width="50%">
      <strong>快捷交互 · Ctrl+K 命令面板与实时悬赏/日常</strong><br/>
      <img src="docs/images/command-palette-dark.png" alt="Ctrl+K 快速跳转命令面板" />
    </td>
    <td width="50%">
      <strong>物资管理 · 装备整理、属性对比与分段容量预览</strong><br/>
      <img src="docs/images/hero-inventory-dark.png" alt="物资管理与装备整理" />
    </td>
  </tr>
</table>

---

## 核心功能一览

| 模块 | 主要能力 |
| --- | --- |
| **当期活动与懒人日常** | 独立「当期活动」专区集中收纳当期开放活动并自动隐藏过期项，支持实时进度/余次读取与一键加入方案；内置「生存大冒险」今日免费一键最优答题（严禁自动扣点券重开）与 9 项非战斗轻日常模板。 |
| **副本刷取与掉落预览** | 完整覆盖主线 66 关（同步最新「魔音幽谷」并自动续打 Boss 房）、噩梦 35 关、弥天神域、螺旋地狱、罗汉堂及各类常驻副本；选中任意副本即可查看官方主要掉落物与 Boss，并全界面展示实时剩余次数与前置解锁状态。 |
| **防封与安全校验** | 按官方配置核对 488 关前置通关、等级与背包空位门槛，拦截新存档越权进本与旧方案残留的过期活动发包；结合官方参考耗时提供速度风控提醒与一键设为安全耗时；严格限制单会话串行执行与点券预算上限。 |
| **悬赏与时光之舟** | 支持普通悬赏自动刷新倒计时与双倍奖励识别、神域悬赏查询、时光之舟（周五～周日 4 次）实时次数状态机与逐项重置状态显示。 |
| **背包整理与打造预算** | 道具、装备、羽毛完整回读；支持名称/编号/品质/部位筛选、分段容量条预览腾出格数、多属性对比表；内置 310 件装备与 20 种法宝配方预算及商城限购核对。 |
| **宠物坐骑工具** | 支持生命/攻击/防御资质及宠物潜力/根骨/灵力多维筛选、出战管理、捕捉条件按档案保存与同存档背包变化核对。 |
| **无感多源更新与多档案** | 本地多档案配置隔离、自动备份恢复与隐私一键隐藏；基于 GitHub 官方 64 位 SHA-256 校验，下载时后台自动在官方直连与国内加速节点间静默竞速并容灾回退。 |

---

## 新手三步上手指引

### 第一步：确认系统环境
- **操作系统**：Windows 10（版本 2004 及以上）或 Windows 11（64 位）
- **运行依赖**：
  - [.NET 10 Desktop Runtime（x64）](https://dotnet.microsoft.com/download/dotnet/10.0)
  - Microsoft Edge WebView2 Runtime（Windows 11 默认自带，Win10 如缺失可从[微软官网](https://developer.microsoft.com/microsoft-edge/webview2/)安装）
- *(使用包已随附隔离的精简 Python 运行时，普通用户无需额外安装 Python)*

### 第二步：下载并完整解压
1. 点此进入 **[最新正式版下载页（Releases）](https://github.com/DreamingDaisy/Zaomeng4-Assistant/releases/latest)**（也可在仓库右侧栏找到 **Releases** 点进去）。
2. 翻到页面底部的 **`Assets`** 区域，点击 **`Zaomeng-Windows.zip`** 开始下载（注意不要下载 `Source code` 源码压缩包）。
3. **请务必完整解压**到一个独立的、拥有写入权限的文件夹（例如 `D:\Tools\造梦行囊\`），**不要**直接在压缩包内双击运行，也不要放到受系统权限保护的 `C:\Program Files\` 下。
4. 双击运行 **`造梦行囊.exe`** 即可启动。所有本地配置、方案与运行记录均保存在程序同级的 `UserData` 文件夹中。

### 第三步：登录存档并开始使用
1. 启动后点击右上角 **「登录游戏」** 或左侧 **「账号存档」**。
2. 点击 **「登录官方账号」**，在弹出的 4399 官方网页中正常登录，随后点击 **「授权并读取存档」**。
3. 在存档列表中选择要进入的角色槽位，进入后即可自动同步余额并刷新背包、使用日常与物资工具。

> **单会话提醒**  
> 同一游戏存档同一时间只能由一个客户端连接。若需要回到网页/客户端游玩该存档，请先在「账号存档」点击 **「断开游戏连接」**，避免两边同时在线顶号。

---

## 安全与隐私说明

- **官方网页登录，不保存密码**：账号登录完全在 4399 官方网页中完成，软件不收集、不存储、不上传任何账号密码或授权令牌。
- **不可逆操作多重确认**：涉及出售装备/道具、分解羽毛、兑换商品、删除存档或放生宠物等不可逆操作时，均提供独立确认窗，部分高风险操作需手动输入确认短语。
- **实验性功能默认关闭**：前台自动放生等功能默认保持关闭；如遇网络波动或结果未确认，软件会主动停止而非盲目重试，请先刷新背包核对后再继续。
- **隐私隐藏模式**：点击账号名或「隐藏账号信息」可一键脱敏显示，方便录屏、截图或分享交流。
- **数据备份**：每次保存配置都会自动生成 `workspace.json.bak` 备份；升级新版时软件更新器也会自动保留整个 `UserData` 文件夹。

---

## 常见问题（FAQ）

<details>
<summary><strong>1. 双击 造梦行囊.exe 没反应或提示缺少运行时怎么办？</strong></summary>

请下载安装微软官方的 **.NET 10 Desktop Runtime (x64)**（注意选择 `Desktop Runtime` 而非仅控制台运行时）。安装完成后重新双击启动即可。
</details>

<details>
<summary><strong>2. 如何从旧版本升级并保留原有方案和配置？</strong></summary>

- **已内置更新器的版本**：在「设置 → 软件更新」点击「检查更新」，下载校验完成后点击「重启并安装」，程序会自动保留 `UserData` 目录。
- **手动升级**：先关闭旧版并备份整个 `UserData` 文件夹，将新版解压到新目录后，把备份的 `UserData` 复制到新版 `造梦行囊.exe` 同级目录即可。
</details>

<details>
<summary><strong>3. 为什么背包或商城里物品没有显示游戏原图？</strong></summary>

为尊重版权并保持安装包轻量，发布包未内置游戏原版美术资源。你可以在对应页面勾选「加载道具图片 / 显示装备图片」并指定本机图片目录，或在「设置 → 外观」按需开启在线补图（默认关闭，不携带任何账号或登录信息）。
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

欢迎开发者审查源码、提交 Issue 或共同完善。本项目采用 **C# / WPF（.NET 10）** 桌面外壳 + **Python 3.12/3.13** 后端 worker 架构，包含 **2,158 项**离线自动化校验（Core 429 + Backend 395 + 宠物 12 + WPF 浅/深双套界面 1,322）。

### 本地构建环境
- Windows 10/11 + [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（`global.json` 指定 `10.0.101`）
- Python 3.12+（测试推荐 Python 3.13）

### 常用构建与验证命令（PowerShell）

```powershell
# 1. 运行 Python 后端单元测试（395 项）
Push-Location backend
py -3.13 -B -m unittest discover -s tests
Pop-Location

# 2. 构建 Release 桌面端
dotnet build src/DreamAssistant.Desktop/DreamAssistant.Desktop.csproj -c Release

# 3. 运行 .NET 核心逻辑离线校验（429 项）
$env:DREAM_ASSISTANT_TEST_PYTHON = (py -3.13 -c "import sys; print(sys.executable)").Trim()
dotnet run --project checks/DreamAssistant.Checks.csproj -c Release -- ./check-data/core-verify
```

### 目录结构

```text
├── src/
│   ├── DreamAssistant.Core/      # 核心模型、方案校验、掉落/解锁目录、配方/商城/更新引擎
│   └── DreamAssistant.Desktop/   # WPF 桌面端界面、玄墨/宣纸双主题与各工作台
├── backend/                      # 协议编解码、游戏会话、防封校验、物资投影与单元测试
├── checks/                       # Core 层 429 项离线回归测试套件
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
