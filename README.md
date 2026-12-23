<a name="camp" id="camp"></a>
<p align="center">
  <img src="assets/readme/coast.png" width="100%" alt="决明 R · JueMingR — 原版世界的海岸和远山">
</p>

<div align="center">

**决明 R · 原版 Terraria 客户端辅助工具**

进游戏按 <kbd>F5</kbd> 打开。和朋友联机，自己装就行。

<p>
  <img src="assets/readme/vanilla.svg" height="30" alt="原版 Terraria">
  <img src="assets/readme/coop.svg" height="30" alt="支持好友联机">
  <img src="assets/readme/client.svg" height="30" alt="仅客户端安装">
</p>

**[功能](#atlas) · [安装](#start) · [常见问题](#faq) · [AI 助手](#agent) · [开发](#dev)**

</div>

<a name="atlas" id="atlas"></a>

## 主要功能

<table>
<tr>
<td width="33%" valign="top">
<img src="assets/readme/base.png" width="100%" alt="原版 Terraria 截图，玩家的木屋和地下仓库">
<br><br>
<a href="docs/功能介绍/蓝图世界投影行为合同.md"><b>蓝图建造 →</b></a>
<br><br>
开新档还想用上个档的仓库？把它框起来存成蓝图，换个世界也能照着建。材料得自己备。
</td>
<td width="33%" valign="top">
<img src="assets/readme/cavern.png" width="100%" alt="原版 Terraria 截图，地下发光蘑菇群系">
<br><br>
<a href="docs/功能介绍/地图标记与揭示区域统计行为合同.md"><b>地图搜索 →</b></a>
<br><br>
在大地图里输入矿石名，最多列出已探索区域里离你最近的三处。点一下「追踪」，关掉地图也能看到屏幕外的目标方向。
</td>
<td width="33%" valign="top">
<img src="assets/readme/party.png" width="100%" alt="原版 Terraria 截图，城堡门口的多人战斗">
<br><br>
<a href="docs/功能介绍/AI队友功能行为合同.md"><b>AI 队友 →</b></a>
<br><br>
可以给队友配装备，带着一起打怪。你去下矿时，也可以让他留在湖边钓任务鱼。
</td>
</tr>
</table>

<sub>三张场景图和页尾图均裁自 <a href="https://store.steampowered.com/app/105600/Terraria/">Terraria 的 Steam 商店页</a>。原版游戏及上述截图归 Re-Logic 所有。决明 R 是非官方项目，界面见下方。</sub>

<details>
<summary><b>查看决明的游戏内界面</b>　蓝图 · 地图 · AI 队友 · 钓鱼</summary>

以下是历次开发时用 XNA 单独渲染的界面截图，使用测试角色和数据。具体按钮以你安装的版本为准。

**蓝图**　采集完可以存进蓝图库，放下投影后还能镜像或局部修剪。

![决明 F5 蓝图页](assets/readme/blueprint.png)

**地图**　在「地标定位」下面找到「地图物块搜索」。

![决明 F5 地图页，包含地图物块搜索开关](assets/readme/map.png)

**AI 队友**　选中队友后，可以查看他身上的装备和背包。

![决明 AI 队友管理界面与测试角色背包](assets/readme/companions.png)

**钓鱼**　搜索鱼获，把想筛选的物品加进名单。

![决明钓鱼页的鱼获搜索](assets/readme/fishing.png)

</details>

### 其他常用功能

| 分类 | 功能 |
| :--- | :--- |
| 🧭 **探索** | 记录足迹、回放路线、标记地点，查看稀有生物提示 |
| ⚔️ **战斗** | 锁定目标、观察敌怪路径、自动恢复与补充增益 |
| 🧪 **物品查询** | 查配方，把材料清单挂在窗口旁，再查附近哪个箱子有存货 |
| ⛏️ **采集** | 挖矿、捕捉小动物、收获草药，按条件筛选鱼获 |
| 🎒 **背包整理** | 自动堆叠、存钱、持续开袋、提炼，按名单处理物品 |

<p align="center">
  <a href="docs/功能介绍/玩家使用指南.md"><b>玩家指南</b></a>　✦　<a href="docs/功能介绍/功能索引.md"><b>完整功能索引</b></a>
</p>

<img src="assets/readme/divider.svg" width="100%" alt="">

<a name="start" id="start"></a>

## 获取与安装

[Releases](https://github.com/Kuroneko2020/JueMingR/releases) 还没有公开安装包。**Code → Download ZIP** 下载的是源码，不能直接装。

如果手头已有对应版本的安装包，先退出 Terraria。下面两种方式选一种就行。

| 你拿到的文件 | 怎么安装 |
| :--- | :--- |
| **安装器 EXE** | 打开安装器，选择包含 `Terraria.exe` 的目录，点击「安装/更新」。 |
| **手动版 ZIP** | 将包内的 `JueMingR.dll` 和 `Terraria.exe.config` 一起放到 `Terraria.exe` 旁。 |

> **装过其他辅助工具？** 安装会替换现有的 `Terraria.exe.config`，原来靠它加载的工具可能停止工作。请先自行备份旧配置，卸载决明也不会自动恢复它。

### 装好后怎么用

1. 照常从 Steam 或原游戏入口启动，进入一个已经探索过的世界。
2. 按 <kbd>F5</kbd> 打开决明，进入「地图」，开启「地图物块搜索」。
3. 打开全屏地图，在左上角输入见过的矿石名称，按 <kbd>Enter</kbd> 搜索。
4. 选中一处结果，点「追踪」。地图会自动关闭，目标在屏幕外时会显示方向和距离。

<a name="faq" id="faq"></a>

## 常见问题

<details>
<summary><b>我玩的是原版，需要装 tModLoader 吗？</b></summary>

不用。决明 R 面向 Windows 上的原版 Terraria。安装后照常启动原版游戏。

</details>

<details>
<summary><b>我加入朋友的世界，房主也要装吗？</b></summary>

不用。谁想用决明，谁就在自己的客户端安装，服务器和队友都不用装。决明 R 支持原版普通好友联机，包括通过 Steam 加入好友、自己开房（Host & Play）、加入朋友的房间、内网穿透连接和自建原版服务器。

除个别功能明确说明的限制外，已实现的功能在房主和客机上都应可用。物品和世界变化以原版网络和服务器的最终结果为准。比如查询附近箱子时，客机只能查到本次连接中已收到完整内容的箱子。具体限制和实测范围见[玩家指南](docs/功能介绍/玩家使用指南.md)及[各功能说明](docs/功能介绍/功能索引.md)。

</details>

<details>
<summary><b>卸载以后，笔记和蓝图还在吗？</b></summary>

默认保留。设置、笔记和蓝图库等数据存放在游戏安装目录下的 [`JueMingRData`](docs/设计/配置持久化与用户数据布局.md) 中。卸载不会替你恢复以前的加载配置。

</details>

<details>
<summary><b>用过决明 Z，还需要保留旧版吗？</b></summary>

不用。决明 R 是独立重写的版本，安装和运行都不依赖 Z。旧版已停止开发。

</details>

<a name="agent" id="agent"></a>

## 用 AI 排查问题

遇到安装问题、按下 <kbd>F5</kbd> 没反应，或找不到某个开关？复制下面这段给能读取 GitHub 的 AI 助手，在最后一行补上你的情况。

```text
请帮我排查决明 R 的使用问题，先读官方仓库的玩家指南。
https://github.com/Kuroneko2020/JueMingR/blob/main/docs/功能介绍/玩家使用指南.md

先确认我的 Terraria 版本、决明版本、安装包来源和游玩方式。
请区分主分支说明与我手上的版本，优先给出可以验证的检查步骤。
如果需要读取本机文件，请说明原因。未经我同意，不要修改游戏文件或配置。

我遇到的问题是……
```

<a name="dev" id="dev"></a>

## 开发与反馈

| 想做什么 | 从这里开始 |
| :--- | :--- |
| 报告问题 | [提交 Issue](https://github.com/Kuroneko2020/JueMingR/issues/new) · 附上版本、单人或联机身份、复现步骤和预期结果 |
| 阅读实现 | [文档导航](docs/README.md) · [总体架构](docs/设计/总体架构与状态所有权.md) · [双文件发行设计](docs/设计/双文件发行与安装实现设计.md) |
| 让 Agent 参与开发 | 从 [AGENTS.md](AGENTS.md) 进入，核对当前委托、对应 [Issue](https://github.com/Kuroneko2020/JueMingR/issues) 和 [PR](https://github.com/Kuroneko2020/JueMingR/pulls) |

<details>
<summary><b>项目定位与决明 Z 的关系</b></summary>

决明 R（JueMingR）是面向原版 Terraria 的客户端辅助工具，不依赖 tModLoader。我们延续了决明 Z（JueMingZ）的使用初衷，在独立工程中重写实现，吸收旧版有价值的功能、交互经验、游戏机制知识和失败教训。

完整恢复旧版对玩家有意义的能力仍是重要目标，旧版功能清单也不限制 R 的发展。恢复期间，项目可根据实际游玩需求和所有者的明确授权改进体验、开发新功能。已实现的能力请查[功能索引](docs/功能介绍/功能索引.md)。

JueMingZ 永久冻结，仅作只读参考。R 的编译和运行都不依赖 Z，也无需沿用它的错误行为、内部耦合和技术债。定位与演进边界见 [ADR-0015](docs/决策/ADR-0015-产品定位与能力演进边界.md) 和 [Legacy 规则](docs/规范/Legacy平替与行为契约规则.md#一目的与适用范围)。研究旧版时可先查[全功能调查总报告](docs/功能介绍/全功能调查总报告.md)，现行行为与实施授权以对应功能合同和任务 Issue 为准。

</details>

<p align="center">
  <a href="#camp"><img src="assets/readme/shore.png" width="100%" alt="夜晚的海边小屋，点击返回页首"></a>
  <br>
  <a href="#camp">↑ 回到顶部</a>　·　<a href="https://github.com/Kuroneko2020/JueMingR">JueMingR</a>
</p>
