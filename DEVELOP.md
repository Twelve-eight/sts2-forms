# Forms 独立 mod - 设计与契约

时点: 2026-10-05. 本文件是 `sts2-forms` 独立项目的设计/契约锚点; 上游契约见
`G:\omp works\Sts\sts2-spire1\docs\DEVELOP-forms-independent-20261005.md`.

## 1. 目标与边界

把原 Spire1 内置的形态姿态 (Forms) 拆成独立加载的 `Forms` mod:

- `Forms.dll` 不产生 `Spire1.dll` 的 AssemblyRef.
- Spire1 侧不产生 `Forms.dll` 的 AssemblyRef/TypeDef/manifest 前置 (由 Spire1 worker 负责那一侧).
- 在 `BaseLib + Watcher + Forms` 下可独立初始化; 缺 Watcher 时只禁用自己的选项与桥接, 不阻塞其它 mod.
- 形态 power 与 modifier 继续使用旧的 `SPIRE1-*` CustomID, 旧档解析身份不变.
- 本契约不宣称视觉 UI/长战斗/战中存档/多人同步已验收; 新字节必须重新构建并单独验证.

## 2. 项目结构

```
sts2-forms/
  mod/
    Forms.csproj            Godot.NET.Sdk 4.5.1, net9.0, BaseLib 3.4.5, sts2, 0Harmony, ModAnalyzers, PckPacker
    Forms.json              id=Forms, 依赖仅 BaseLib >= 3.4.5, has_pck=true
    project.godot           assembly_name=Forms, icon=res://Forms/mod_image.png
    Sts2PathDiscovery.props 测试副本优先, 无 Steam 回退
    Forms/                  资源根 (res://Forms/...): images/powers (6 图标) + localization/eng,zhs
    FormsCode/              C# 源码, namespace Forms.FormsCode
```

`Forms.csproj` 不引用 Watcher, 不引用 Spire1. 只 `Reference` sts2/0Harmony + BaseLib/ModAnalyzers/PckPacker 包.

## 3. 命名空间与身份

- 源码 namespace: `Forms.FormsCode`; Interop: `Forms.FormsCode.Interop`.
- 10 个类型显式标注 `[CustomID("SPIRE1-*")]` (BaseLib.Utils.Attributes), ID 与契约一致:
  `SPIRE1-{VOID_SERPENT_STANCE_POWER, DEMON_REAPER_STANCE_POWER, ECHO_CELESTIAL_STANCE_POWER,
  VOID_FORM_EFFECT_POWER, SERPENT_FORM_POWER, DEMON_FORM_POWER, REAPER_FORM_EFFECT_POWER,
  ECHO_FORM_EFFECT_POWER, CELESTIAL_FORM_POWER, FORM_STANCE_MODIFIER}`.
- `PrefixIdPatch` 在 `ModelDb.GetEntry` 后置改写 ID, 因此 namespace/程序集改名不丢旧档身份.

## 4. 自有类型

- `FormsStancePower` 取代 Spire1 的 `StancePower` 作为 carrier 基类; 六形态效果契约不变.
- `WatcherFormStancePower` 继承 `FormsStancePower`; 通过严格反射持有 Watcher 原生 marker.
- `FormStanceKind` / `FormStanceMode` 自持; `KindOf` 通过类型全名同时识别 Forms carrier 与可选 Spire1 原生姿态类型.
- `FormStanceCmd` 只保留形态入口 (需要 modifier + 已绑定桥), 不再转发 Spire1 普通姿态.

## 5. 生命周期 (FormStanceWatcherBridge)

状态机: `Unbound -> Retryable -> Installing -> Bound`, 另有 `Terminal` 与 `ShuttingDown`.

- `IsAvailable` 仅在 `Bound` 为 true.
- Watcher 未加载是**唯一**可重试条件 -> `Retryable`, 由 AssemblyLoad 通知唤醒. "ModelDb 未就绪" 不是
  绑定入口的可变条件: `ModelDb.Init` 在 `NGame.GameStartup` 的 `OneTimeInitialization.ExecuteEssential` 内执行
  (`MegaCrit.Sts2.Core.Helpers/OneTimeInitialization.cs:81`, 调用点 `MegaCrit.Sts2.Core.Nodes/NGame.cs:660-661`),
  主菜单在其之后才创建 (`NGame.cs:710`), 因此三个绑定入口都不会在 ModelDb 就绪前运行; 缺少必需 model 属
  确定性失败 -> `Terminal`.
- AssemblyLoad 回调**只**写 pending 标志、单调 epoch 与非空 `UnavailableReason`, 不触碰 Godot/Harmony; 真正绑定在已知主线程入口:
  `FormStanceModePatch` (ModelDb.Init postfix), `FormStanceMainMenuRetryPatch` (NMainMenu._Ready postfix),
  以及菜单已 ready 后持续消费的 `FormStanceBridgePump` (Godot 主线程帧 pump).
- 帧 pump 在 `Retryable` 与 `Bound` 期间存活, 每帧 O(1):
  - `Bound`: 只有 `_assemblyLoadPending` 为真 (即收到 Watcher AssemblyLoad) 才走一次身份核对, 其余帧直接返回;
    不做每帧 AppDomain 全扫描. 绑定成功时不再停 pump, 以免晚到的 AssemblyLoad 通知无人消费.
  - `Retryable`: 只有 AssemblyLoad 通知 (或首次尝试) 才进入有界重试突发 (最多 `PumpMaxAttempts` 次,
    每 `PumpSkipFrames` 帧一次); 突发耗尽后按慢节奏 (`PumpIdleRearmFrames`) 单次重试, 以覆盖
    "订阅建立前已发生的 Watcher 加载" (迟到的 ModelDb marker 不再是可重试条件; 不把一次 Ready 当持续唤醒保证).
  - 无工作线程 Godot; AssemblyLoad 回调只置 pending/epoch 与理由字符串.
- 安装块 (`_state = Installing` 之后的 try) 的异常分类是**白名单**: 只有 `WatcherRetryableException`
  ("Watcher assembly not loaded yet") 回到 `Retryable`; 其余一切逃逸异常 - 契约不匹配、`Harmony.Patch`
  失败、引擎反射/IL 站点校验失败、transpiler 输入不一致 - 一律 `Terminal` (fail closed, 要求重启进程).
  理由: 这些失败对当前进程映像都是确定性的, 按黑名单放行会让它们每 120 帧永久重试, 且永远不执行
  `EnterTerminalLocked` 的清理; 确定性签名不兼容与部分回滚失败同样收敛为 `Terminal` (不允许带半挂补丁重试).
- `MainFile` 自身 Harmony patch 必须全部成功才 `PatchesHealthy`; 部分失败回滚本 owner 并调用
  `MarkOwnerPatchesFailed` 进入 `Terminal`, 桥绝不发布 `Bound`.
- `Shutdown()` 先发布 `ShuttingDown` (使在途 async 回调立即停手), 停 pump, 再撤本 owner 的 patch,
  清空 delegate / native marker / 缓存身份引用并退订 AssemblyLoad/ProcessExit; 由 `MainFile` 的 ProcessExit 触发.
- 绑定代数 `_bindingGeneration`: 每次发布/失效/离开 Bound 递增; async callback 与 await 后续用
  `TryAcquireLease`/`IsLeaseCurrent` 核对代数, 绝不在换代后访问已清空的 native delegate.
- `Bound` 早返回仍消费 AssemblyLoad pending 并核对 Watcher 程序集实例与 MVID; 不一致立即 fail closed
  (Terminal, 要求完整重启进程), 不宣称热替换. `TryBindOnMainThreadEntry` 在 `Bound` 且无 pending 时快速
  返回; 有 pending 时委托 `TryBind()` 走同一身份核对路径.
- pending 未消费期间, `IsAvailable`/`CallbacksAllowed`/`TryAcquireLease`/`IsLeaseCurrent` 一律 fail closed
  (视为不可用/原生语义), 因此 pending 发生后旧 native delegate 不会被继续使用.
- Terminal 统一清理路径 (`EnterTerminalLocked`, 含安装 catch 的确定性失败、部分回滚失败、
  `MarkOwnerPatchesFailed`): 撤 patch, 退订 AssemblyLoad, 清 pending/pump 预算/native refs, 并
  `Spire1StanceNotification.Reset()`; Terminal 不重试、不叠加 patch.
- `AfterMarkerRemoved` 在 `await original` 前捕获 `BindingLease`, await 后以及每轮 `PowerCmd.Remove` 前
  核对代数; 关闭后无副作用返回. 正常 Bound 的非 Forms 原生语义保留.
- ProcessExit / 任意退出线程: 只做关闭状态发布、取消订阅、清托管引用; 不访问 Godot 节点, 不安装 Harmony.
  Godot 节点释放 (`IsInstanceValid`/`QueueFree`) 只在创建 pump 的已知主线程入口执行; 其它线程仅置停止请求,
  由后续主线程帧释放; 无后续帧时不发起跨线程 Godot 调用. `ModelDb.Init` postfix 经本机源码确认是
  Godot 主线程入口 (`NGame.GameStartup` -> `OneTimeInitialization.ExecuteEssential` -> `ModelDb.Init`).
- `Spire1StanceNotification` 缓存记录声明程序集与 MVID; 身份替换或同 simple name 多程序集时丢弃旧
  MethodInfo 并禁用通知, 不保留旧静态 MethodInfo.
- 二次 `TryBind`/重复 ModelDb.Init/一次程序集身份的晚加载幂等, 不叠加 patch.

### 5.1 动态替换保证层级 (不夸大)

- 保证: 重复初始化, 重复 ModelDb.Init, 同一程序集身份的晚加载幂等.
- 保证: 已就绪菜单后的 AssemblyLoad 由有界主线程消费者唤醒 (一次程序集身份).
- 保证: 检测到 Watcher 程序集替换/同 simple name 多程序集 -> fail closed 并需要重启; 本契约**不**宣称
  真实热替换或热卸载可用. 真正替换同名程序集时安全策略是 fail closed + 重启进程, 不是热替换.

## 6. 稳定反射协议

Forms 暴露 `Forms.FormsCode.Interop.FormsRuntimeEntryPoint`:

- `public static bool IsAvailable`
- `public static bool IsSelected(Player)`
- `public static int KindOf(Type)` (0 None/1 Calm/2 Wrath/3 Divinity)
- `public static int CurrentKind(Player)`
- `public static Task Enter(PlayerChoiceContext, Player, Type nativeStanceType, CardModel? source)`
- `public static Task Exit(PlayerChoiceContext, Player, CardModel? source)`

Spire1 只按类型全名 + 方法签名反射, 不引用 Forms 程序集.

Forms 可选探测 `Spire1.Spire1Code.Interop.FormsCompatibilityEntryPoint.Dispatch(Player, PlayerChoiceContext, int, int)`;
缺失/签名不符时跳过通知, Forms 自身生命周期不受影响.

## 7. 资源与本地化

- 图标: `res://Forms/images/powers/{calm,wrath,divinity}_power.png` 与 `big/`.
- 本地化 key 沿用 `SPIRE1-*` 身份, 新资源只进入 Forms.pck.
- `Forms.csproj` 不把 `FormsCode/**` 打进 pck.

## 7b. 构建与部署边界 (round3 更新)

- `Forms.csproj` 已**删除**默认自动复制目标 `CopyToModsFolderOnBuild`. 普通 `dotnet build` 不再写任何游戏安装
  (尤其不写 Steam 副本), 也不保留可绕过的 opt-in 开关. 部署只由主会话的隔离打包步骤写入
  `G:\omp works\.tmp\forms-independent-20261005`, 不覆盖 canonical Release 或 Workshop staging.
- 仓根 `.gitignore` 排除 `.nuget/bin/obj/build/temp/.godot` 等生成物; `mod/.gitignore` 只覆盖 mod 子树.

## 8. 未验证边界

- 独立 Forms.dll 被 ModelDb 发现/实例化的真实时序.
- Watcher 晚加载后 AssemblyLoad -> 主线程绑定的真实路径.
- 独立 carrier 与 Spire1 原 `IOnStanceChanged` 消费者的兼容完整性.
- 旧档/联机身份在独立程序集下的真实解析.
- 新 Forms PCK 视觉资源在实际 UI 中显示.

以上均未实机验证; 本轮不构建, 不测试.

### 8b. Spire1 共存 guard 的登记取舍 (r41 复审 P3-A..E)

来源: `G:\omp works\.tmp\forms-r41\agent-reports\coexist-review2.md` (复审结论 PASS, 留存五项 P3). 均不阻断
当前 Spire1 1.2.3 完整布局, 登记为已知边界:

- P3-A 部分碰撞: 只有实际碰撞的 Forms 类型被过滤, 但 `MainFile.Initialize` 命中即整段 return, 所以未碰撞的
  Forms 类型仍注册而桥恒不可用. 取舍: **接受** - 这些模型的入口经 `FormStanceMode.RequireAvailable()` 显式抛
  "Forms unavailable: ...", 用显式失败替代旧档静默降级; 不为了"半可用"再引入第二套可用性判据.
- P3-B ID 规则: guard 的反射/metadata 路径只按 `[CustomID]` 或根命名空间 + `Slugify` 计算, 不校验
  `ICustomModel`/`AbstractModel` 继承. 方向是**误报**(过度过滤), 不是漏报.
- P3-C 扫描面: 已确认 Spire1 载体后, 任一无关 Loaded mod 程序集反射失败都会全量 fail-closed. 方向同为保守.
- P3-D 单侧漏检: Spire1 若改 `manifest.id` 且 Forms 先加载, guard 不预测其 DLL; Spire1-first 由全量扫描覆盖.
- P3-E 嵌套类型: metadata 路径的 `TypeDef.Namespace` 对嵌套类型为空, 与反射语义不同; 当前 10 个类型均为顶层.


## 2026-10-05 持续战中保护增量契约 (待实现/待验收)

依据: runtime-loss-audit-r10, stable-guard-api-scout-r15, cleanup-guard-scout-r17. r17标题与最小建议在IsEnding单独判据上有不一致, 以权威引擎IsCurrentLiveCombat/IsInProgress组合为准, 不采用只看IsEnding的判定. 所有该面结论目前是源码证据; 先修测试原始marker证据并用r5真实复现, 然后才进入生产实现.

1. 本局规则身份只能来自RunState.Modifiers中的FormStanceModifier. Watcher桥可用性不是规则切换开关. 本局已选而桥Terminal/ShuttingDown/pending不可用时, 不得继续支付/出牌/原生变姿态/伤害落地并静默回退原生倍率.
2. 保护必须在Watcher桥的patch撤销后仍存活. 优先使用FormStanceModifier的原生model hooks覆盖支付前ShouldPlay, 伤害落地前, power amount修改前与回合边界. BeforeCardPlayed已在支付之后不能冒充支付前防线. 精确签名以本机当前引擎源码为准, 不造API或stub.
3. 原生marker的PowerCmd.Remove没有amount-change hook, 须有仅引用稳定引擎/本项目类型的独立进程生命周期安全owner, 名称Forms.FormStanceSafety. 不持有Watcher Assembly/MethodInfo/delegate, 只按权威FullName识别marker. MainFile常规扫描必须跳过此显式安装类型; 重复Initialize不叠patch, 精确目标/owner/prefix身份由Harmony元数据证明. 安装/证明失败不能发布Bound.
4. live判定不使用CombatState.IsLiveCombat(), 该实现恒true. 至少同时检查当前CombatState, CombatManager.IsCurrentLiveCombat(combat id)或等价的当前identity+IsInProgress, 并排除IsEnding. 无本局modifier, 非当前战斗, 已结束/正在结束或拆除的清理路径必须放行, 不截断正常teardown. 未证明的quit专用路径仍写未知.
5. MainFile.Shutdown/桥Terminal会撤两个原owner并清Watcher动态引用, 但安全owner故意驻留至进程退出, 不属于可热卸载对象. 已选局下一实际动作须有明确Forms不可用与重启进程的异常理由, 无原生副作用; timeout/pending/无故障cancelled不是安全通过. 不承诺异常自动将用户送回菜单或整局终止; 交互ActionExecutor可能记录异常后继续队列, 故必须检查真实action执行/完成/fault与日志排空.
6. 生命周期验收需分开验证两个原owner为0和独立安全owner精确仍在PowerCmd.Remove上且不重复. 实机覆盖独立/同挂正常玩法, terminal与shutdown已选局两张实际牌被拒绝且无能量/HP/marker变化, 以及不选Forms时保留原生行为. 核心remove prefix与伤害/回合边界需独立证据, 不能只以卡牌拒绝替代全部路径验收.
7. 新字节集中Release构建, 结构门禁, 无窗口隔离烟测, 交叉启动与精准Git备份完成后才生成独立Beta. 不写Steam/共享mod_configs/C:/canonical Release/Workshop/另一发布会话脚本. 未验收UI/长战斗/跨进程读档/多人/真正热替换/性能仍明确保留.
### 10:19增量: 真实Shutdown负例门禁已成立, 战中通知消费仍待修复
- r5-shutdown-baseline-confirmed.json为生产实现前的真实负例门禁, terminal负例尚未到达. Terminal消费者不得由测试直接调用TryBind绕过生产pump来冒充修复.
- 持续pump挂SceneTree.Root但应能在战中暂停树仍消费AssemblyLoad通知; 核对Godot ProcessMode与真实paused/process状态后按最小方式修复, 不强行解除游戏暂停/抢前台. 源注释不得仍写仅Retryable存活.
- Shutdown发布ShuttingDown同时应写明确非空的重启理由; 不保留上次Bound的空UnavailableReason. 生产写集新增FormStanceWatcherBridge.cs/FormStanceBridgePump.cs, 同批监督覆盖真实native terminal收敛、无重复pump、线程和成本.
### 2026-10-05T10:53:43.4415961+08:00 实施与验证状态
持续保护r18已经落代码并完成静态监督/中央Release构建/独立与同挂三姿态首回合实机. 失效后拒绝, 核心引擎guard与非Forms控制, Terminal收敛, 新载体final fault分类仍未实机验收; 不称动态热卸载, 不生成已验收Beta. 详细hash与证据见DEVLOG本时点段落.

## 2026-10-05T11:31:51.7816034+08:00 失效载体phase4窄修计划
- 依据phase3混合异常真实反射负例和Tranquility历史源码发现, 同批复用DS/xhigh实现01a109cb-2810-7463-b8c0-eccd6b48ff4f与监督01a109cb-4e3e-7fe1-82dc-41594288b07f. 只修两测试源, 保持双实际action/无副作用/final drain; 所有异常分支逐leaf批准, 不吞无关siblings; 补Tranquility真实CardPlayFinished历史. 监督必须wait当前阶段completed后审, 主会话正反例和实机集中验证. 初始派发自编请求被语言检查拒绝U+3001, 已仅改该自编请求标点并重过检查, 未修改代码证据.


## 2026-10-05T12:41:45.6518432+08:00 Terminal新实机反例后的消费者修复契约
- r18 Shutdown及独立lifecycle已分别由真实隔离无窗口游戏通过, 不覆盖Terminal. Terminal重复Watcher后40秒持续pending/无Terminal, 新真实失败证据native-r18-terminal-r27/b1-terminal. 不能把ProcessMode.Always源码当持续消费已验收.
- r30生产消费者必须使用真实可持续的主线程入口, 包括paused SceneTree, 不依赖测试TryBind/PumpTick. 保持正常Bound每帧O(1), 仅pending/epoch触发一次身份扫描, Retryable有界预算, 不解除暂停/不改其它node. AssemblyLoad只发托管通知. 重复初始化不叠消费者, Terminal/Shutdown必须正确退订/停止且Godot访问仅主线程.
- 动态C# Node的源码override与已注册真实引擎processing是不同证据等级. 根因需引用权威资料或runtime状态证明; 新源码先静态监督, 再中央编译/结构门禁与新字节实机.
- 新字节重新覆盖三形态正常效果, Shutdown拒绝, Terminal收敛及真实双action拒绝, lifecycle安全owner身份, 交叉启动与core3命令/普通局控制. UI额外fault不按消息吞掉. 不把未执行probe或pending当安全通过.
## 2026-10-05T13:27:23.9401327+08:00 r30真实Terminal收敛后的查询/动作分离契约
- 真实运行native-r30-terminal-r27/b1-terminal在13:19:57至13:20:21已收敛Watcher identity changed, 非原40秒pending. 总验收仍failed/exit1, 保留全部raw与额外UI异常. NEndTurnButton.HasPlayableCard与NCard更新颜色经CardModel.CanPlay调用ShouldPlay抛异常, 是生产查询路径缺陷, 不放宽故障分类.
- r33将只读可玩性查询与真实动作边界分离. 已选当前live Forms失效时ShouldPlay返回false而不抛; 实际PlayCardAction.ExecuteAction在任何UI刷新/支付/历史/效果之前由稳定引擎显式持久Safety prefix抛同一明确重启异常. 权威确切签名/执行顺序先核对本机引擎, 不发明API. 未选局/Bound/非当前/ending/teardown保持原行为.
- 沿用Forms.FormStanceSafety owner, 精确安装两个prefix: PowerCmd.Remove与实际PlayCardAction.ExecuteAction. 单个Remove prefix仍恰1, 新动作prefix也恰1; owner总数改为2且重复Initialize/Shutdown后精确元数据身份均稳定. Bridge发布Bound必须验证两条防线. 不新造Watcher硬引用, 不改pump/effects/IDs/PCK/Spire1.
- 主会话集中构建/结构/新字节实机, Terminal及Shutdown双实际动作明确拒绝与无副作用, UI无额外fault, 正常三形态独立/同挂, 生命周期与核心guard/普通局控制分别验收. 未到这些门禁不发Beta. 测试不主动消费绑定通知.
## 2026-10-05T15:46:54.5671853+08:00 r40 构建, 隔离回归与 Beta 边界

此前第 8 节中的“本轮不构建, 不测试”是切分早期快照, 不覆盖本增量已落盘的 r40 证据。当前仅以下面列出的字节与证据为准:

- 独立仓 `G:\omp works\Sts\sts2-forms` 的 r40 构建输出在 `G:\omp works\.tmp\forms-independent-20261005\forms-build-r40`; 编译器报告 1 warning / 0 errors, 无编译错误. warning 为 `DemonFormPower.cs:214` CS1998, 不在本轮静默修正.
- Forms DLL 不引用 Spire1 或 Watcher 程序集; `Forms.json` 只声明 `BaseLib >= 3.4.5`. Watcher 通过运行时反射桥接, 不是编译前置或 manifest 硬依赖. 10 个旧 `SPIRE1-*` CustomID 保持不变.
- 静态门禁证据为 `G:\omp works\.tmp\forms-independent-20261005\forms-independent-r40-gates.json`, `Passed=true`. 它只覆盖 PE/PCK/manifest/资源身份, 不替代实机行为.
- r40 隔离实机证据为 `G:\omp works\.tmp\forms-independent-20261005\native-r40-effects-r40`, `native-r40-lifecycle-r40`, `native-r40-runtime-safety-r40`, `native-r40-unselected-r40`, `native-r40-shutdown-r40`, `native-r40-terminal-r40`, `native-r40-r8-startup-matrix-r40`; 这些场景均在 G: 无窗口客户端完成并通过控制器的 exit/log/config 门禁. 不将其扩大为 UI, 长战斗, 存档, 多人或性能验收.
- 独立 Beta 目录 `G:\omp works\.tmp\forms-independent-20261005\Forms-Beta-20261005-r40` 与 zip 只含 `Forms.dll`, `Forms.pck`, `Forms.json`. zip SHA256 为 `187BAE55A0B8F7E31E0C9FE5775CDBBA45EA65364AE70E57FCAC0B59E116228B`; 逐成员证据见 `G:\omp works\.tmp\forms-independent-20261005\Forms-Beta-20261005-r40-evidence.json`.
- 使用方式仍需兼容的 Watcher mod 才会提供形态入口; 缺 Watcher 不应被解释为 Forms DLL 加载失败. 本契约不承诺真正程序集热替换, 失效策略为 fail closed 并要求重启.
