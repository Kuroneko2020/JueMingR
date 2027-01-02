# AI 队友结构治理调查与工程设计

**第一阶段候选，未批准实施**　[任务 #264](https://github.com/Kuroneko2020/JueMingR/issues/264) · 审查基线 [ddce737b5460f95121dd24598f4bd58611cb7509](https://github.com/Kuroneko2020/JueMingR/commit/ddce737b5460f95121dd24598f4bd58611cb7509)

## 先看结论

**值得先保护几项容易互相影响的玩法，暂缓大拆。** 最先查准两件事。

1. **停用同类替换后，队友会不会继续给旧目标刷漆、敲斜坡？** 旧版确实试出过。队友当时还在赶路，玩家已经关闭替换，后来队友仍刷了玻璃椅，红漆从 10 变成 9。现在代码仍看得到复核缺口。优先保护世界和材料，同时验证原本就合格的目标还能正常施工。
2. **让甲施工，为什么乙钓不钓鱼能影响甲识别谁射了它？** 队友共用敌弹观察，但记录发射者的开关只看钓鱼。单人游戏中，原版已给出发射者、甲仅受到这枚新弹威胁时，没有队友钓鱼就会漏掉这条反击依据。躲开、认出敌人、能还击和真的命中是四件事。具体损失多少次还击仍未知。

建议下一阶段先让检查能抓住这两种退步，再分别授权纠错。另核联机时停工后才到的召回会不会打断刚开的钓鱼。先保留寻路算法、控制顺序、原版用物、联机结算和存档。即使暂时保留全部生产代码，这批检查也能独立发挥作用。

以下依据[队友行为合同](../功能介绍/AI队友功能行为合同.md)、[红蓝图合同](../功能介绍/蓝图世界投影行为合同.md)、[队友设计](../设计/AI队友正式实现设计.md)、[钓鱼设计](../设计/AI队友钓鱼实现设计.md)、[投影设计](../设计/蓝图世界投影实现设计.md)与基线源码。历史结果只属所列候选。施工任务 #246 的玻璃椅误刷、末块微移和施工加入后的飞行对照核过本地隔离运行日志。#235 任务鱼、#203 早期飞行及其他旧案按相应任务、PR 或归档摘要引用。本阶段未编译，未运行测试或游戏，未验证安装、多人、帧率或玩家体验。

[现状与修改入口](#改一项能力先找哪里) · [历史漏检](#历史修复教会我们查哪一步) · [方案与批次](#设计选择与可撤回批次) · [回归保护](#怎样在交给玩家前发现退步)

## 改一项能力先找哪里

从[队友目录](../../src/JueMingR.TerrariaHost/Companions/)里的实际调用者和结果接收者两端找。下文 `.Control` 等短名指 `HostCompanions.Control.cs`。“手”指占用选槽和原版用物的那次操作。图中「请求」可以被拒，「事实」只描述当时观察，「资格」只对指定对象和阶段有效，「可写」表示真的拿到了可变对象。

```text
管理窗 / 人物热键 ─请求→ HostCompanions 核人、世界、身体、动作
  ↑ 结果、当前有效设置          ├─档案命令→ CompanionProfileManager → 文件存储 → 保存回执
  │                           └─在役资格→ Actor〔可写〕持有活动、工单、行程、手
  │                                        ↓ 目标与请求身份
  │  世界 / NPC / 禁区 ─事实→ Control
  │                           ├─请求移动建议 ↔ CompanionBehaviorHost / CompanionNavigator
  │                           ├─战斗、恢复、钓鱼、施工各自核手部资格
  │                           └─StageMobility、各手部入口
  │                                        ↓ 按键、原槽、瞄准
  │   主人和队友各自的连接 ←→ CompanionHooks 临借身份 → 原版身体 / ItemCheck
  │               ↓ 原流回执                              ↓ 实际位置、耗材、效果
  └─结果与收尾 ← Update / PumpTask ← 工单进度、蓝图观察、AfterBody、网络解码
```

基线目录递归按 C# 文件物理行计，含注释和空行，212 份共 71,124 行，其中声明 `partial class HostCompanions` 的 115 份共 48,000 行，包含文件内其他类型。外部评价的版本未固定。真正的风险是同一类型各部分都能碰到 [Actor](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.cs#L51) 的活动、行程、执行手与档案引用，共同判断还散在别的类型里。反例是上次施工记录，虽然同样可访问，实际写点很集中。单凭行数、排版、正则或反射数量无法判断先改哪里。

### 先确定入口和生效时间

| 要改的结果 | 决定者、写入与结束 | 一起查的邻居 |
|---|---|---|
| 窗口、快捷键、人物偏好 | [行动页](../../src/JueMingR.TerrariaHost/F5/CompanionWindowAction.cs)、[设置行](../../src/JueMingR.TerrariaHost/F5/CompanionWindowConfiguration.cs)、[人物快捷键](../../src/JueMingR.TerrariaHost/Hotkeys/CompanionHotkeys.cs)提交命令，按下与放开之间人物、动作或激活已变就不能借旧输入操作新人。`.Settings.ToggleCompanionSetting`、`ApplyBehavior` 走档案与在役快照。 | 文字输入、遮挡、物品拖放优先。关窗撤草稿和输入，继续已派工。路径线关闭只影响显示。手动改允许攻击会走 `ApplyBehavior → RetireTaskForActor`，测试不同攻击许可应在派工前设好。途中切换是否应停工，合同未明，保留现状待核。 |
| 建人、加入、改名、重进 | [HostCompanions.CreateDraft](../../src/JueMingR.TerrariaHost/Companions/CompanionCreation.cs#L80) → [CompanionProfiles.TryCreateDraft](../../src/JueMingR.TerrariaHost/Companions/CompanionProfiles.cs#L100) → [档案管理](../../src/JueMingR.Features/Companions/CompanionProfileManager.cs)先存再 `TryReserve`。[Join](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.cs#L314) 单人占槽出生，联机按独立连接确认世界、槽位、就绪，再 `BeginActorPlay`。`.Settings.RenameBlock` → [Rename](../../src/JueMingR.Features/Companions/CompanionProfileManager.Rename.cs) → [存储](../../src/JueMingR.Infrastructure/Companions/)。要求离线、保存可确认。 | 同安装合资格本地或云人物共用名单。[OwnerId、ProfileId](../设计/配置持久化与用户数据布局.md#ai-队友人物与删除意图)定位存储，DataEpoch 区分数据代次，世界会话和身体激活另验。同名、同槽不能继承操作资格。改名中锁本人的设置和热键，失败不重发初始物品。 |
| 收回、换人、死亡、删除 | `Recall` 可先进入 `DrainingActions`，撤新输入、排旧回执。[BeginArchiveRetirement](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.cs#L586) 先隐藏管理权、清施工记录，再退任务。`CloseActor` 捕获终态并在 finally 脱身。捕获失败保留最新身体，写盘失败保留最新快照，`RetrySave` 按阶段重试，正常收回还要等箱回执与保存完成才 `Release`。 | [ObserveDeath](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Control.cs#L569) 先记施工身份，退旧手和工单。普通死亡按真实掉物、倒计时和自动或手动复活，随捕获恢复跟随、续激活，等重新派工。只有原版永久出口才退役硬核。`.Network.RetireConnection` 另等旧流死亡确认。显式[删除](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Deletion.cs#L37)先确认删除意图，退身不走普通终态保存。 |
| 模型、聊天、任务 | [正式装配](../../src/JueMingR.TerrariaHost/Phase0SLoadChainHost.cs#L1013) 关闭模型聊天，`.Chat.ConfigureChat` 有门，空的 `PumpChat` 早退。保留旧记录与删除清理。`.FishingActivity.SayFishing` 的本地提示或自有连接原版聊天仍在。 | [PumpTask](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Tasks.cs#L595) 无需模型即可推进本地施工，`.GoalPlanning.RetireTaskForBodyChange` 仍服务死亡。旧语义解析、付费召回、连续钓点等代码存在，不能由测试构造器、开放议题或文件名推断普通玩家有这些发令入口。暂不改正则或按前缀整片删除。 |

### 移动和传送要分开问

- **现在跟谁走？** [FishingFollowsOwner](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.FishingActivity.cs#L302) 排除施工、退线中、等固定目标、钓鱼和连续钓位。再优先用行程的 `FollowOwner`，否则查是否独立任务和档案偏好。在线 `EffectiveFollow` 供界面和快捷键反转，离线回档案。`Update` 取主人轨迹，[Control](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Control.cs#L135) 交给 `CompanionBehaviorHost.DecideMobility`，`.PathLine` 另查实际目标。`RestoreFishingFollow` 在停钓或施工结束时可将原待命改成跟随。收尾未完、主人死亡或正在避险时，偏好开仍不能推算本拍移动。
- **谁能改行程？** [SetTaskTravel](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Tasks.Movement.cs#L1110) 是替换引用的入口。控制编号、执行、脚点、跟随、钩面与岸边等共同决定能否合并。施工两次请求只要有一次非原地保持，就不能靠同坐标合并。内容仍可写，`Control` 在决定移动后写 `Temporary`，非临时、非跟随且无钓鱼才刷新 `Arrived`。`.ConstructionBatch` 写 `WalkingHand`，`.Tasks.Movement` 维护接收与稳定状态，`.Tasks.Scouting` 还有重返站点清理。临时接管时旧到达值可能仍在，施工还要查姿势、支撑和手程。
- **真的前进了吗？** [导航](../../src/JueMingR.TerrariaHost/Companions/CompanionNavigator.cs#L577) 换工单控制或行程时重建进展起点，实际身体观察后，[ReadWorkTravel](../../src/JueMingR.TerrariaHost/Companions/CompanionNavigator.Construction.cs#L76) 验行程引用、控制、目标、脚点和近一拍观察，排除跟随与原地保持。[ConstructionTravel.Observe](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.ConstructionTravel.cs#L538) 对同一行程只认新增进展。A 已推进，B 改派到同一处，在 B 第一次身体观察前不应享用 A 的进展。重读旧回执或暂停再挂回 A 也不该续期。绕远但取得新进展则可以。保留这一分工。
- **能到、能停、能动手吗？** [行为决定](../../src/JueMingR.TerrariaHost/Companions/CompanionBehaviorHost.cs#L67) 允许避险临时接管。[StageMobility](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Mobility.cs#L154) 经 [CompanionNavigator.GuardZoneInput](../../src/JueMingR.TerrariaHost/Companions/CompanionZoneMotion.cs#L169) 交键，`SubmitMobility` 重核代次和来源，`ObserveMobility` 看原版动作。步行要有实际通路，有限翼会耗尽且需落地回充，持续悬停要验速度、滑行净空和禁区。近停可以不判堵，手动钓鱼还要原钓位下方有支撑且可持竿，普通定点要求落稳，施工则可能在跳起进入手程时出手。持续攻击、抓钩发射、挂接、松钩、安全落脚分开观察，手忙仍可能移动。
- **能改世界吗？** [CompanionZones](../../src/JueMingR.TerrariaHost/Companions/CompanionZones.cs) 绑定本机世界，显示、交互、通行、拆建彼此独立，保存不明限制相应动作。多人重连恢复禁止拆建。门按 `CompanionDoor.InteractionAllowed` 复核摆幅，只关自己确认打开、身体已过、洞空且仍够得到的门。[跟随垫脚](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Construction.cs) 要查本人材料、格、禁区和手程，实际格匹配、本槽减一，联机还要发送及主流回显。普通垫脚留在世界，红图撤离垫脚和工地临建另受次数、范围、归属与回收限制。
- **什么时候真传了？** [自动观察](../../src/JueMingR.TerrariaHost/Companions/CompanionAutoTeleport.cs) 按实际交键与位移排抖动，受阻和持续远距分算，启用项取或，暂停不补计。[ConsumeAutoTeleport](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.AutoTeleport.cs#L55) 核当前跟随、生存、世界、连接、冷却、近一拍候选和旧请求，再走 [TryRecall](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Wormhole.cs#L200)。手动、跟随自动和派工召回均免费。合法落点、原版调用、实际位移和联机确认分别取证。联机核同流前后标记、65 消息样式与目标、身体及会话代次、回确认入队。`ObserveWormholeArrival` 在实际移动时就清旧机动与战斗手，晚于此刻才可能取得最终回执。超时仍要认迟到结果，不能盲重发。

**明确风险，产品取舍待核。** 派工远程召回传 `automatic: false`。等待时停工，在同一身体新开钓鱼，再收到原连接的匹配位移。[FishingArrivedByWormhole](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.FishingActivity.cs#L349) 可能在施工回调核对旧工作编号前，按手动传送偏好停掉新钓鱼或改钓位。合同明确旧跟随自动召回要保留新活动，未明确已停工召回。让身体仍在目的地之外，扣住 65 再放回，对照真正手动、旧自动、换代，以及两种停钓设置。若证实，建议区分发起来源，允许真实位移和旧回执结清，保留更新的钓位选择。未实测，暂不改传送协议或封锁新活动。

### 施工遇敌、停工与接续

按原版 1.4.6.2 正常世界更新和[宿主接线](../../src/JueMingR.TerrariaHost/Phase0SLoadChainHost.cs#L563)阅读。这里有两个容易弄反的时点。通常先更新身体，后从 `Main.Update` 后置推进任务。工单结束也可能早于原版动画和服务器结算。

| 时点 | 谁决定或写入 | 从哪里确认、什么时候让出 |
|---|---|---|
| 玩家放开按钮 | [BuildConstructionRow](../../src/JueMingR.TerrariaHost/F5/CompanionWindowConstruction.cs) → [ReadConstruction、ChangeConstruction](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.ConstructionOrders.cs)。按选中的档案、会话、激活、数据代次、图和相关工作编号重验。蓝图看完整外框，红图看实选格，主人三格内发令。蓝图限一名本机队友，红图可多人。 | `ConstructionBlock` 查活体、连接、禁令、钓鱼收尾和占手等。`TaskWork` 先占单，远处再召回。同一工作成功回调才解除等待。主人走远或关窗不撤单。 |
| [PlayerBefore](../../src/JueMingR.TerrariaHost/Companions/CompanionHooks.cs#L394) → `Control` | 看上一轮已选的手与当前危险。[ObserveConstructionThreat](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.WorkDefense.cs#L31) 复用 `RefreshFishingThreats`。命中危险才刷新 `LastThreat`。短暂失去接触时，少于 36 次更新只保留同代、仍活跃、距离接收框不超过 96 像素的原攻击者，不续时。 | 危险可让移动转临时控制、`StageWorldTaskHand` 停按施工键。手仍被占用时不能立刻反击。攻击许可、实际武器、目标与弹药另验。缺氧或岩浆也能触发避险，不能据躲避推定已选敌。 |
| 原版用物 | [UseBefore](../../src/JueMingR.TerrariaHost/Companions/CompanionHooks.cs#L436) → [PrepareWorldTaskItem](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Tasks.World.cs#L891) 复核当前手、工具及目标，登记提交。`Scope` 临借身份、瞄准和选料，退出归还临时状态，真实耗材照扣。 | 只准备未出手与已经提交分开。已出手或继承挥动继续收尾，不能再按一次。`TryToolSwingAim` 给反击用的普通挥击工具选手程外已加载格，避免误挖。 |
| [AfterBody](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Control.cs#L535) | 读取实际运动、攻击、[AfterWorldTaskHand](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Tasks.World.cs#L1013)、钓鱼等。无发包、实效或相关扣料的受阻手等空闲且不引导后释放，撤离回收另转出口。 | 真实发包或扣料保留回执。`.ConstructionStrokes.ContinueRemoval` 甚至可在这时绑定续镐，仍需下一次合法输入。游标交回不等于手已空。 |
| [Update](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.cs#L696) | 泵连接，排除收尾中身体，再 `PumpTask`、消费自动传送候选。[PumpConstruction](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.ConstructionWork.cs#L171) 按可推进时点先核身份、禁令、连接、范围，再处理召回等待、显式暂停、防御、临建和撤离。 | 防御中 `PausePlanning` 只顺延同请求的行程及适用规划时钟，包括无手的沿边找位。原生用物、扣料、确认期限不随之重置。显式暂停的内部路径也用它，不代表行动页有暂停按钮。 |
| 危险退去 | [HoldConstructionForDefense](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.WorkDefense.cs#L50) 在距末次危险至少 36 次更新，且未开始攻击或已空手且未引导时解除。 | 无手通常丢弃旧工序重选。仅对仍属本次控制和执行的普通红区拆除接近等，复核行程、工地、已载目标、工具及来源后保留原进度。别人清完则走完工、拆架和撤离。新一手仍须复核。 |
| 玩家停工或另派 | `EndTask → FinishConstruction` 验当前工单和执行。`CancelBlueprintWork` 释放观察、临建、读页并取消本次手，`ClearTaskControl` 退控制。仍属同一身体才恢复跟随、刷新意图和提示。 | 不再为旧单施工或追拆。`BindBlueprintHand` 回调核活跃执行，迟到原版效果由原归属结算。死亡先退单，换人先撤管理权。再点「继续」产生新编号，重看现场和背包，不恢复旧动作。 |

[蓝图回写](../../src/JueMingR.TerrariaHost/Blueprint/HostBlueprintTaskRead.cs) 另有责任。`BeginTaskBuildNative / EndTaskBuildNative` 比较前后图层，主连接 `ReceiveTaskBuildImage` 核实际覆盖。拆除掉落、箱体走各自证明，普通转发消息不能确认成功。蓝图由 `ApplyCompletedProjections` 看全图匹配及未知项，红图区分自然验空退休和人工删图，`VerifyRedRegions` 还检查未决变化及落块。最后一格被别人做完、自己扣了一份料、全图完成、从工地安全撤出和临建材料回到包里，各自需要证据。

### 手、鱼和物品最后归谁

| 入口 | 能决定的事 | 中断、失败与交还 |
|---|---|---|
| [补给](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Supplies.cs)、[护士](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Nurse.cs)、[捕捉](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.NearbyCapture.cs) | `SupplyAdmitted` 协调槽的可用性，`ChooseQuick / UseQuick / FinishQuick` 再查本人实物、许可、消耗和效果。护士另验报价与付款许可，患者先付，获准才补差。`CanCaptureNearby` 只在合适的空档用自己的网，不追赶。 | 危急恢复可与移动并存。拒绝代付按激活，已付未确认按会话和人物数据追踪，不因普通收回再扣。等待咬钩可挥网，实际战斗、咬钩、收竿优先。旧漂还在不重抛，关钓不复活。 |
| [挥网和撒桶](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.BorrowedTools.cs#L40) | 共用 `StageTool → PrepareBorrowedTool`，临用重验原物、活动和目标。撒桶由 `FishingChum.TryCommit` 协调本机同池，跨机仍可能重复。 | `ReturnBorrowedTool` 等手空闲，原物和选槽仍匹配才还原，不抢后来换槽。重抛仍由钓线决定。 |
| [SetFishing](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.FishingActivity.cs#L258) → [FishingLine](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.FishingLine.cs) | 冻结原站位或椅子。`PrepareFishingUse` 复核竿饵和池，`CompanionBobberBorn` 记实例、槽、完整键。实际入液、[原版抽取](../../src/JueMingR.TerrariaHost/Companions/CompanionHooks.Fishing.cs)、`Before/AfterCompanionPull` 的拉漂迁移、发放和 `GetItem` 入包分看。 | 钓鱼页暂停自动收竿与跳过。`UpdateFishingDefense` 只有能实际用武器时才让出装备，退出还查选槽物品缓冲。停钓后已消费的收竿要收完，其余原漂合法切槽退出，归装再接普通活动，紧急避险仍可用。 |
| [FishingGear](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.FishingGear.cs) → [FishStorage](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.FishStorage.cs) | 借件原格后来装鱼要跟踪实物。个人库先收，余量单人入箱或联机预存未决、锁原槽，发送前重验禁区与位置。消息 85 不指定箱，同流 5 按槽、原物和修订核回复。 | 借件归还遇占用找同域空格，无位留穿并提示。超时先排已收前缀，限制本连接该槽再自动入世界箱。断线未决连库存保存，不补发。转真人后 `FinishItemCommit → ItemHostObservation.ReturnedFish` 保护可追踪的同一堆，独立同种鱼照常。 |
| [背包交接](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Resources.cs)、[CommitHeldItems](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.HeldItems.cs)、`.ItemOnce` | 远程交接只限同世界本人队友。`ValidateItemGesture` 复核真人库存、会话、代次和原物，草稿提交后分别同步最新槽并捕获。真人死亡时可命令活队友用一次，不能据此放开转移。 | `.ManualWorldHand` 归还实际剩余或转化物。关窗不还原已用物品，失败只重捕或重同步最新状态。`.PersonalItems` 的 90 号个人掉落按连接区分。 |
| [HeldChest](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.HeldChest.cs) 与 [.Tasks.Chests](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Tasks.Chests.cs) | 同是消息 32，管理窗手动交接本地先改，真人主流发，队友流核开箱身份和格。条件任务 `transfer_item` 可由队友流发，主流回写和保留的背包槽相符才应用。 | 32 没有工单号，不能互认。超时、换代保留未确认，不重放。未见普通界面直接派后一路。`.NetworkSlots`、`.Network` 处理同槽换人与原流顺序。普通或旅途身体死亡后已发存鱼仅在原身体、同流、前代匹配时续接，箱和制作另验。 |

## 历史修复教会我们查哪一步

按[审查方法](../AI经验笔记/复杂功能审查与问题判定.md)和[机制记录](../AI经验笔记/战斗移动与钓鱼机制.md)回到原操作。以下区分暴露问题的版本、旧修复与今天仍需判断的部分。

| 旧现象与证据 | 修到了哪里，什么检查会漏 | 在基线上怎样反证 |
|---|---|---|
| [远处只有普通鱼](https://github.com/Kuroneko2020/JueMingR/issues/235#issuecomment-7908530588) | `496c74a0 / 8cd96ef6 / be82cfbc` 管进度、收竿归属和环境。指定鱼种再收竿跳过了原版 `FishingCheck_ProbeForQuestFish → NPC.AnyNPCs(369)`。固定漂、钓手、任务和种子，只让另一队友远离、靠近渔夫、再远离，旧资格各 512 次中为 0、512、0。[修复 #236](https://github.com/Kuroneko2020/JueMingR/pull/236) 在 `91d2f70a` 分离世界存在查询，三群系各阶段取得资格，实际咬钩远少于此。 | [WorldNpcQueries](../../src/JueMingR.TerrariaHost/Companions/CompanionHooks.WorldNpcQueries.cs)、`.NpcObservation.WorldNpcAt` 与相关任务鱼检查相对该修订无差异。看实际入包只归钓手，远程对话、选敌仍不放开。旧原始运行输出未取得，按任务记录引用，不能推出自然概率、后改的存放或真实房客结果。 |
| [飞行下冲后又回来](https://github.com/Kuroneko2020/JueMingR/pull/209) | `0cf6d005 / 90a82b22` 处理禁区制动、受阻召回、有限回充、持续悬停和门洞。主人短降约 16 像素，旧队友曾冲下约 416 再回来。只验会合会漏。旧候选同场改善，另有深坑对照双方均有 6/16 在 720 帧内未到。 | [施工加入后的对照](https://github.com/Kuroneko2020/JueMingR/issues/246#issuecomment-8118085421) 同序仅翼场景 `6923b504` 第 400 帧稳，`2dba5d40` 第 527 帧稳且进侧槽，均零传送。飞碟提前下车甚至更快。后续又改过门和飞行，未定位首次诱因。复查中途高度、骑乘、支撑、撞顶、实际开关门和召回。不能由短超时推断永远掉队。 |
| [红图末块拒拆](https://github.com/Kuroneko2020/JueMingR/issues/246#issuecomment-8115626696) | `674d5d48` 处理真人占位和框外斜块旁微移。验包成功仍漏 Release/x86 单人偏 7、8 像素时首步舍入。`2dba5d40` 只放宽首步横坐标误差，仍验速度、碰撞、高度、支撑和禁区。旧隔离 25 例中 14 拆、11 保留。 | [ConstructionExit](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.ConstructionExit.cs#L413) 保留该修正。真人持续同踩应留，让开后再看微移、原版命中、落脚和框外不受损。队友单独偏 6、7、8 像素及镜像对照，保留坐标小数。无法还原截图的精确站位，不断言玩家当时必然是哪一因。 |
| [连续施工、临建与撤权](https://github.com/Kuroneko2020/JueMingR/pull/247) | 整体速度会掩盖同一工位反复失败，导航多次推进也可能长期没新增一镐。先前施工归档中有一个阶段完成主体 482/482，却只拆回 94/95。`58115696` 调行程、连续工作与临建，末批大屋完成且清架，但另有复杂工地部分完成。[当次决定](https://github.com/Kuroneko2020/JueMingR/issues/246#issuecomment-8223813770) 保留途中撤权风险，未全面重跑。 | 同时看最长无新工段、同格损伤、支撑、实际落岸、残架、待确认层与报告。旧“材料不足可不动”曾被短柱可施工反例推翻。`NativeCompanionConstructionScaffoldAscent` 现在区分 35 份混料实际搭拆和 8 份不足零耗。末批有限结果不能覆盖先前所有失败或把误刷变成正确期待。 |

## 设计选择与可撤回批次

以下均为建议。遵循[状态所有权和跨功能协作边界](../设计/总体架构与状态所有权.md#20-跨功能协作准入)。保留游戏线程的宿主观察和原版操作。档案、蓝图本体匹配和服务器结果继续各归原处，不让 UI、通用调度器或新缓存另作决定。先独立固定玩家期望和能失败的检查，再动它保护的行为。两项纠错可分开验证和撤回，纠错与等价重构分开提交。

### 第一批只补检查

用现有原生施工入口分别做下列 A、B 两组。在 `NativeCompanionConstructionChecks.cs` 的 `NativeBlueprintBuildChecks.CompanionConstruction` 接入专用小用例，沿用真实派工和更新，不向生产对象开放测试写口。先固定未改主线、实际载入字节和结果，分别保存正例与反例。若两版都绿，先验证是否经过目标分支，能否捕捉错误。若基线已失败，保留原失败并转对应修复判断，不改预期来消除失败。检查可单独撤回，保留原件。**缺这组对照就不建议先拆生产代码。**

### A　撤权后还会不会误改世界

**明确风险，优先保护世界和物品。** [旧 Release 复核](https://github.com/Kuroneko2020/JueMingR/issues/246#issuecomment-8118085421) 的 `2dba5d40` 记录显示，第 5 拍选中玻璃椅，13 拍撤同类替换时还没绑定手，93 拍同一工序刷漆。另有木平台换成同类型云平台后误刷、误锤。旧案可排除已出手后自然结算。当前主线未复现验证。

[PlanConstructionCell](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.ConstructionWork.cs#L693) 先问 [TaskSameBody](../../src/JueMingR.TerrariaHost/Blueprint/HostBlueprintDemolition.cs#L113)，再准备锤形或 [BlueprintDecoration](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Tasks.Blueprint.cs#L255)。[策略更新](../../src/JueMingR.TerrariaHost/Blueprint/HostBlueprintSubstitutionPolicy.cs) 不必改变图纸视图，因此 `CompanionSite.Current` 仍可能为真。[ConstructionSourceCurrent](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.ConstructionHand.cs#L94) 对绑定材料的放置能复核材料，但上述后处理没有相同的材料绑定。[WorldTargetCurrent](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Tasks.World.cs#L504) 对同型实心平台不比帧，刷色看原色，锤形看坡和半砖。`AdvanceWorldUse → WorldTileHandCurrent → PrepareWorldTaskItem` 仍核禁令、工具、站位等，缺少“当前现场本体仍符合这份图纸”这一项。总禁令、改图和仅变同类许可适合做对照，不能互相代替。

**最小判别。** 禁止自动拆换，分别用依赖同类许可的玻璃椅、原样木椅及同型换样式平台。只改一个变量，比较派前关闭、赶路中关闭总开关或类别、保持策略却换现场、原版已实际消费后关闭。看工序身份、实际按键与消费、目标色和坡、邻层、队友颜料净量、真人库存及完工报告。失效目标不得新出手，原样合法目标仍能做，已消费的动作只结算一次。对刮除、涂层、背景墙等同入口按实际层补代表例，不能直接声称都误改。

**若获纠错授权。** 维持现状没有额外读取，保留上述风险。只绑策略修订漏掉同型换样式，重建整图又会打断独立合法工序。推荐在同一 `WorldUse` 中为依赖目标本体的后处理绑定只读目标描述，随工序失效。由 `PlanConstructionCell / BlueprintDecoration` 给出图纸目标格、实际作用层及物件身份，沿已有 `BlueprintWork` 取图、视图和物件目录。只由蓝图现有本体判定读取最新现场和策略，不存“曾经允许”的布尔值。

赶路完成准备交手以及每次真正新出手前，经同一窄查询复核。将结果限制为仍匹配、已失配、暂不能确认，沿用底层可提供的区分。若只拿到 `TaskSameBody=false`，按不能授权新击处理，不能断言已被替换。旧工序交回原选格者重查或转其他格，不能让失效手反复占着。保留已有未决、换槽、原版已消费和联机回写路径。按实际目标和必要整件占地读，不重扫全图。若原生层已有另一处同等复核并能拦下全部样本，取消新增判断。回退只撤目标描述、生产者和临用复核，保留测试与已知风险说明。

### B　施工自卫为什么依赖另一人钓鱼

**已确认静态缺陷，范围限来源漏采。** 原版 1.4.6.2 的 `NPC.GetSpawnSource_ForProjectile` 能提供以自身为父的来源，实际 NPC 有此类发射。`Projectile.NewProjectile` 的向量重载转到挂钩的标量重载。`9f91d5d4` 已有钓鱼条件，`2c09a1d5` 把反击目标限制接到施工，未同步扩展来源采集。

[出生后置](../../src/JueMingR.TerrariaHost/Companions/CompanionHooks.cs#L188) 仅在 `WantsFishingBackground` 才调用 [RecordShotSource](../../src/JueMingR.TerrariaHost/Companions/CompanionThreatField.Fishing.cs#L38)。[这个值](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.FishingActivity.cs#L19) 只看钓鱼队友数，施工不计。无其他威胁、无历史攻击者时，甲单独施工，原版刚产生一枚可确认父源的危险敌弹。`ObserveFishing` 可以判断危险，但 `ShotEnemy` 没有这次出生的来源，`Add(null)` 不加入敌人。[NearbyTargets](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Combat.cs#L425) 和 [TargetCurrent](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Combat.cs#L188) 只认可当前威胁名单，因而不能据此反击。若乙正在钓鱼才有机会记录。另有近身接触、旧攻击者或来源本就未知时，现象可以不同。玩家机器上的命中、频率及联机能否取得父源未知。

**最小判别。** 固定同场两人、甲施工、弓箭可用、仅远敌射击。乙在弹出生时分别未钓、正钓、刚停。走真实 `NewProjectile` 和上述后置，按弹键、世界、NPC 实例及代次跟到危险、反击对象、真实耗箭、命中和收手。隔墙挡弹、无父源、复用 NPC 槽、派工前关闭攻击作为反例。未知源仍可避险，不得凭方向猜射手。只看结果是否命中不够，还要排除轮转没选中、手忙、无射界和弹已失效。

**若获纠错授权，推荐给敌弹来源单独判断需求。**

| 选择 | 阻止的错误、影响和成本 | 何时放弃 |
|---|---|---|
| 维持原门 | 零新增工作，单独施工仍漏。直接扩大原门又会经 [Tools.FishingBackgroundDemand](../../src/JueMingR.TerrariaHost/Phase0SLoadChainHost.cs#L1025) 影响 [后台运行](../../src/JueMingR.TerrariaHost/AfkMode/AfkNativeHooks.cs#L56)。 | 只有证实另有等效来源或合同调整才可忽略漏采。 |
| **分开判断** | 在派工和退单时更新“有施工观察者”这一派生值。出生时只读它与原钓鱼需求的或，继续共用原有来源表。影响工单生命周期、出生后置及威胁读者。 | 若找不到覆盖异常退出和换人的可靠更新点，或关闭后留有额外工作，不交付这个缓存。 |
| 任意在役人物都记录，或重建全队观察服务 | 前者在待命时也处理弹源且可能让新活动看见此前无需求时的弹，后者还要搬迁扫描、缓存和全部消费者。验证和回退都超出这个错误。 | 只有新消费者确需更长观察期且实测支持时重评。 |

具体交接如下，名称为示意。

- 游戏线程上 `ChangeConstruction` 在 `actor.TaskWork = job` 后、召回前更新。`FinishConstruction` 同一执行清掉 `TaskWork` 后重算。`Recall` 进入只排回执、`CloseActor / Detach`、在役删除、异常退出和 `BeginArchiveRetirement` 也须覆盖。按当前 `actors.Values` 中仍归本会话、可参与控制且 `OrderOf` 存在者重算，只查到首个即可。离场先撤旧会话资格，不能在退第二个人时又算回旧人。两人同工停一个不能关闭另一人所需观察。
- 只缓存这一位，私有写口归派工生命周期，键为本宿主本会话，初值和退出均为关。不另存任务表，不靠次数加减推断活跃。对 `FishingProjectileSource` 只暴露只读 `NeedsShotSource`。原有武器、子弹和落物处理顺序不变，只替换记录来源的条件。不能在每弹遍历全队，也不能只在下一轮 `Update` 才看到刚接单的需求。
- `CompanionThreatField` 仍只写原按弹槽分配的表，核父源、弹键、世界和敌人代次。只记录当时能证实的来源，不回填旧弹。不因一个人停工清掉别人仍需的来源。测施工中出生、后来才开始钓鱼的同一枚长寿命弹，确认共用事实没有被当作攻击许可。`Control / Combat` 仍在当前身体和当前目标上决定能否攻击，`AfterBody` 与 `PumpConstruction` 继续原收尾。
- 对照停工、死亡、删除、断线、换人、重新加入以及有钓鱼者同时退出。若漏更新、误启后台、出现错敌或旧工单复活，撤回整组需求接线和派工更新，保留独立用例。若基线在没有其他来源的控制组也能记录同一新弹，先查实际载荷和其他入口，推翻或收窄上述归因。

### 如果只做等价结构调整

**首选暂缓。** 先看 A、B 的真实对照和改后定位难度。若以后频繁调整施工防御，且危险期与放行条件仍被多处直接写，最有价值的窄试点是把危险记忆交给一个工单内的对象。它不会修复出生漏采，不能用它代替 B。

| 候选 | 保留现状的代价 | 最小变动与能阻止的误改 | 再扩大要付什么代价 |
|---|---|---|---|
| 防御记忆 | `ConstructionOrder` 的时间、敌人、代次可分开写，现有真实写点集中在 `.WorkDefense`。 | 同宿主独立非 partial 类型持私有三项，工单只读持有，`Control` 与 `AfterWorldTaskHand` 只能读是否防御。防止只换敌人没换代次或旁路改时间。 | 合并钓鱼与施工状态机会改变何时让装备和手、何时恢复。还要重验钓位、控制、选敌和网络。 |
| 上次施工记录 | [字典](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.ConstructionOrders.cs#L20) 的查询和更新已在派工文件，外加一次换人清理。 | 只有新增写者时才考虑按人封装读取、开始、同单检查、结束、清理，仍用弱引用。 | 若接管结算就要知道身体、临建、迟到结果和 UI，复杂度增加且容易延长图纸寿命。 |
| 跟随 | 名字带 Fishing 易漏施工和自动传送。 | 将有效性查询与恢复偏好的职责在原入口注明，沿上表查设置、轨迹、显示、自动传送和死亡。仅改文件或方法名不能限制写权。 | 统一成一个状态会丢收线、任务和复活例外。改所有调用与旧反射，回退牵动整条移动链。 |
| 取消用物 | [DrainCompanionInput](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Control.cs#L28) 与 [CancelWorldUse](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Tasks.World.cs#L656) 有几行重复。 | 保留两入口。前者排整身输入、借件和手，后者仅匹配执行，可在同一工单内取消一次手。若将来规则分叉，再只提取已核同手后的释放条件。 | 合并入口易让旧任务撤新手或误清其他动作。两者都只有未提交且非继承挥动才立即释放，`ReleaseWorldHand` 仅仍选本槽时归还，死亡临借身份还须走远端选槽。 |

试点若有必要，令 `ConstructionOrder.Defense` 持有一个只在接单时创建的对象。输入限于当前游戏时点、是否有危险、首个可确认的攻击者及代次（可缺）、攻击是否已开始、手是否空闲、是否引导。`Observe` 更新危险记忆，返回短期可复核的原敌人身份。宿主查活性、代次、距离后才补入本轮名单。`TryRelease` 返回未接管、继续拦截或刚解除。只有刚解除才由 `HoldConstructionForDefense` 按原条件重读现场，继续拦截仍走 `PausePlanning`。状态类型不接收 Actor、工单、背包或可写威胁表，不发指令，不缓存第二份名单。时间、敌人和代次不能从外部分写，宿主仍有权按错误时点调用，须用过程检查防住。

同批迁移 `.ConstructionWork` 三字段、`.WorkDefense` 两写点及 `.Control / .Tasks.World` 读点。测试中直接注入 `LastThreat` 的机制例改为按给定时间产生一次危险，保留原行程与年龄断言。按 35、36 次更新、同槽换敌、手尾跨过解除点做前后对照。无每拍分配或新世界扫描，新增一个每单对象的成本须实测。若只是把字段挪了位置、仍可写整身或不能保住原顺序，撤回这一批，继续用原代码与行为例。

上次记录尤其不宜先拆。按 ProfileId 和 DataEpoch 读取结果，续工另看原点与红片或蓝图视图的同一弱引用。同一数据代次新单换编号但保留旧文本，施工中界面显示本单进度。`FinishConstruction` 在当前工单和执行匹配后，只有表里编号相同且有 `BlueprintWork` 才调用 [ScaffoldResult](../../src/JueMingR.TerrariaHost/Companions/HostCompanions.Scaffold.cs#L502)。它会核落地并可能写 `Home`，将成功降为部分完成。之后才取可确认进度、写结果，最终成功才清编号。换人先清表再退单。把这个调用提前到查表前，或把旧编号当施工许可，都会改变行为。

## 怎样在交给玩家前发现退步

[专项登记](../../scripts/workload/Workload.Definitions.ps1) → [实际分派](../../tests/NativeWorldTextProbe/NativeChecks.cs) → [施工组](../../tests/NativeWorldTextProbe/NativeBlueprintConstructionChecks.cs) `RunConstruction` → [CompanionConstruction](../../tests/NativeWorldTextProbe/NativeCompanionConstructionChecks.cs)。`native-BlueprintConstructionCpu` 在完整施工路径调用下列子案。未单列的续工和暂停仍可由调用者进入。不能凭文件存在、[入口表](../../eng/Workload.NativeDispatch.tsv)或分组名断言某候选实际执行。核对是否只做准备、是否限定子集、真实进入、原始断言、退出与结果。

| 可复用的检查 | 能发现什么，仍会漏什么 |
|---|---|
| [死亡再派](../../tests/NativeWorldTextProbe/NativeCompanionWorkResumeChecks.cs)、[抓钩交还](../../tests/NativeWorldTextProbe/NativeCompanionConstructionHandoffChecks.cs)、[临建](../../tests/NativeWorldTextProbe/NativeCompanionConstructionScaffoldChecks.cs) | 实扣石料后死亡、归槽无缓冲、拒旧按钮、重派只补缺格。发钩、拉升或惯性中停工后追到迟附着和释放。临建同格替换须保留且报告部分完成。发令前死亡、只查任务清空或只看主体完成都不够。 |
| [工具](../../tests/NativeWorldTextProbe/NativeCompanionConstructionToolChecks.cs#L169)、[暂停](../../tests/NativeWorldTextProbe/NativeCompanionConstructionPauseChecks.cs) | 铜镐例关攻击，直接设 `LastThreat` 为 36 拍前并调用解除，仅证有效的未发手行程和原年龄保留。暂停例走 `PauseTask`、比较时钟和重复回执。即使出生钩子从未记敌、解除过早或换料后误用，仍可能绿。所查施工入口及队友威胁用例中未找到同一次真实遇敌、反击、收手、复核和续工的完整断言。 |
| [钓鱼自卫](../../tests/NativeWorldTextProbe/NativeCompanionFishingOpeningChecks.cs#L430)、[实际任务鱼](../../tests/NativeWorldTextProbe/NativeCompanionFishingNpcChecks.cs)、[退线](../../tests/NativeWorldTextProbe/NativeCompanionFishingLineChecks.cs)、[旧召回](../../tests/NativeWorldTextProbe/NativeCompanionWormholeChecks.cs#L609) | `CompanionFishingLineCpu / CompanionLocalFishingCpu` 的站立自卫用例可借敌弹、实际耗箭与命中，但正钓时来源门已开。`CompanionFishingEchoCpu → RunEchoes` 验实际漂资格和归属。普通停钓例含已消费的指定鱼种，只验回收。`CompanionWormholeCpu` 验旧自动与新活动，没覆盖已停止的施工召回。 |

按用途保留反射。准备库存与时钟可隔离输入，读 `advanced` 等私有字段能解释进展但改名就会坏，直接改时间则替代了真实触发。还要防相反的错误，[GetOptional](../../tests/NativeWorldTextProbe/NativeInformationChecks.cs#L90) 可把缺成员读成空。`CancelClimb` 若只断言 `ReservedHook` 为空，改名也可能通过。重要空值和零工作量先证明成员存在或做一次阳性对照，不因反射总数重写框架。

**补证时沿实际消费者逆查。** 任务鱼曾把世界存在缩成附近可见，施工则沿用只为钓鱼启动的来源观察。下次新增观察读者时，从真正出手所需的事实往回找谁生产、何时开始和停止、还服务谁。只切换另一名队友的无关活动，看本人的资格是否变化。

- 施工检查的 [Step](../../tests/NativeWorldTextProbe/NativeBlueprintBuildChecks.cs#L225) 先更新真人并调用 `UpdateRuntime`，[Tick](../../tests/NativeWorldTextProbe/NativeCompanionConstructionChecks.cs#L103) 再更新两名队友，没有通用弹体推进。正常游戏先更新身体和弹体，再推进宿主后置。新例按实际阶段对齐危险、停单和真正出手，不能直接对齐步号。参照 `UpdateActorsAndProjectiles` 每步各推进一次，恢复弹体循环索引，避免冻结敌弹或重复更新身体和钩。
- B 组复用 `VerifyStandingDefense` 的对照。墙能挡住 `DeathLaser`，`FlamingWood` 能穿墙，不能见墙就排除危险。分未出手、已扣料、待回执三个时点分别遇敌或停止。核对危险中无新施工、旧手只结算一次、危险后只补缺格。换料、他人完工、停单、死亡另派时，看相邻格、原槽、净消耗、恢复跟随和报告。若仍长期不动，分清弹是否还活、规划是否获准、原手是否已退。
- 同一输入留地形、站位小数、装备、权限、种子、时序、原版版本、候选与载荷身份。随机咬钩和调度波动另记，不用单次耗时裁决。普通原生专项的 Debug 观察值如 `Inspected` 不能直接移到 Release/x86，依实际配置核同场景世界与库存。按[平台规则](../规范/技术平台与兼容规则.md#九单人与多人拓扑)分单人、Steam 好友房主、客机和连接原版独立服务器，分别留本地请求、权威执行、回包、另一端与最终可见结果。隔离收发不能替代真实联机，TCP 不能代签 Steam。
- 按[工作量入口](../设计/高频路径工作量回归.md#自动入口与维护位置)选实际受影响子案。A 看施工检查、单步查格、整件读取、连续合法用物节奏与退单后读数。B 加 `companion-host / native-CompanionCpu`、钓鱼自卫、无人、单名及多名队友在役时的开关变化。比较同拍威胁快照次数、出生记录次数、停工后增量、分配、峰值和各人最长等待。任务搜索、战术选择分别轮转，[路线采集](../../src/JueMingR.TerrariaHost/Companions/CompanionRoutePlanner.cs) 有全队预算，未获规划的人仍要交控制。移动接缝变了再验 `CompanionNavigationCpu` 的穿门、飞行、绕路及 `CompanionWormholeCpu`。工作量计数不能代替游戏中多人密集弹幕下的帧时和玩家体感。
- [旧证据复用](../规范/测试与审计规则.md#十四原始证据与正式结论)追到实际执行、相关源码、依赖、断言、夹具和配置。输入没变才复用相应范围，缺原件、改变公共接线或候选条件时补验相关步骤。原失败和未跑部分保留。独审先依合同自定反例，再检查实际差异、使用者与断言。修订时只重查受影响部分。

**停止和撤回。** 出现未解释的世界改动、资源归属不明、旧单复活、合法动作被阻、持续额外工作或关键证据缺失，暂停对应批次。按独立变更撤回并用相同输入复验，不连带撤掉已证明有效的其他批次。回退代码不能复原已改世界、消耗或服务器结果。路线是否自然、战斗和施工是否流畅、真实联机及可接受的等待仍靠实际体验。只有在停工召回等尚无明确约定的场景确有取舍时，再请所有者决定玩法。
