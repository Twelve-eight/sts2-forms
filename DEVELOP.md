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

## 2026-11-14 v0.113.0 兼容修复契约（离线已验证部分）

本节覆盖本轮修复，不将旧 r40/r41 证据转授新字节。目标引擎 `v0.113.0 / 16ac0fe3`，参考 `sts2.dll` SHA256 `a6cc282c52b96ad2e01d5692b1144b33aa8e3ba4e969582f648ecb13b2f751d7`；当前 Watcher 是工坊 `0.10.11`，不是旧测试副本 `0.10.2`。本轮按用户顺序优先维护独立 Forms，后续是 Spire1。

### 已落地的效果语义

- **虚空手动费用边界**：只有该主人自己的手动费用机会。当前主人处于 `PlayerTurnPhase.AutoPrePlay` 时不提供手动预览折扣；真实支付没有匹配手动 action/reservation 时亦不提供折扣。正常 `Play` 的未消费机会仍显示免费，另一玩家的阶段不影响本玩家。原版 `WhisperingEarring` 是先 `CanPlay` 再 `SpendResources` 后 `AutoPlay` 的付费自动消费者，不能把其判成通用免费 AutoPlay。
- **恶魔贡献跨自然归零**：自然减至零和显式清除不同。自然归零后新 Strength 聚合实例附着时立即继承已接受的本形态贡献账本，并订阅该实例的移除；不等下一回合/退出才发现。显式清除非零旧实例或继承后的新实例会终止旧贡献，不从之后无关力量再次扣除。形态 `Removed` 和 `AfterRemoved` 均退订主人新增力量事件，避免跨生命周期持有引用。
- **天人可交互抽牌**：保留 `AfterApplied` 内“能量 → 抽牌 → 原生 AfterPowerAmountChanged”的顺序。桥接层使用已校验的 Watcher `RunWithHookContext` 包住完整 carrier Apply 任务；天人 effect 一次绑定该 entry 的 context 和精确 carrier，开始时取局部并清字段，首个资源副作用前验证 carrier 与原 marker 仍附着。缺 context/carrier 是调用契约错误，显式失败；已绑定但移除中的旧 entry 不再启动资源。克隆不继承两引用。
- **选择暂停与清理**：`RunWithHookContext` 的返回是 pause-or-complete，不等于整个入场已完成；不得在返回后再等 paused body。完整 carrier Apply 的尾 hook 异常也由 bridge 的精确 carrier 清理覆盖；carrier 两级 catch 保留原 entry 错误及 cleanup 错误，不按类型误删新 entry。已启动 Draw 继续使用原局部 context；未启动 grant 则在 marker 或 carrier 的同步 RemoveInternal 后即拒绝，不能等延迟 AfterRemoved 才取消。真实多人队列/选择画面仍待实机。

### 测试载体与分层证据

五个原生测试开局点迁为 `Player.CreateForNewRun(character, SaveManager.Instance.GenerateUnlockStateFromProgress(), 1UL)`，`GameMode.Standard + isCustomGame:true`；保留原解锁查询、固定 seed、`shouldSave:false` 和选中/未选中 modifier 对照。

- 官方 BaseLib 3.4.8（GitHub release digest `cee13455...7731`）下当前本体 Release 构建 0 warnings/0 errors；NativeSmoke 7 nullable warnings/0 errors，SaveGuard 0/0。构建未打包 PCK，不是发布。
- 三个生产 IL 转换器对真实 0.113/Watcher 0.10.11 IL 运行，错常量/缺 grant/缺 Remove/错 marker local/倒 branch/缺 `_amount` store 负例被拒。独立 CLR 还执行了实际 Safety.EnsureInstalled，两次安装仍为 Remove/Play/AutoPlay 三组精确 prefix；缺失或同 owner 错 prefix 被判不健康并清理。不是游戏内 Harmony 安装证据。
- 配套 `sts2-spire1/tools/form-effects-probe` 直接链接本仓效果与 carrier。当前 `run-after-entry-identity.log` 为 **152 PASS / 0 FAIL**；保留力量尾 hook `143/141/2`、晚资源 `149/148/1`、真实形状移除等待窗口 `151/149/2` 的先失败证据。只覆盖窄命令/生命周期协作者，不模拟 Godot、完整 bridge、多人、存档、调度或 UI。

恢复证据根 `G:/tmp/sts2-113-20261113/forms-official/`。效果/载体独立复核 `reports/forms113-effects-fix-review.md`、安全守卫 `reports/forms113-safety-review.md`、终态/fallback `reports/forms113-terminal-fallback-review.md` 均已限定静态闭合，计数读取失败不得视为零残留。Terminal/Shutdown统一普通owner与桥的生命周期锁、终态锁存并清两owner，Safety常驻；普通局EndTurnSafely保留原Remove/Notify调用，只在Bound+selected分支跳过整个Divinity fallback。最终字节已重建并运行CLR烟测：真实Watcher状态机暂停后外部注入pending仍继续通知、selected保留、终态清理及Harmony安装回调重入不复活；端点/环境替身与种入对象字段仍是验证边界，不替代自然首次Bound/完整多人实机。

### 自然首次绑定与真实Watcher入口增量（2026-11-14）

正式 `Forms.dll` SHA256 `aad5f91ffcd887446745f2dfd18db73a13a767b99436ecb3afe8073b1f65947d` 新增独立CLR集成证据 `forms-official/integration-probe/`：正例15/0，缺模型独立进程反控3/0。执行真实 `EnsureInstalled`、`InstallOwnPatches`、正式BaseLib `PrefixIdPatch` 与有限14类型的 `ModelDb.Init`；后者真实postfix使桥首次从Unbound到Bound，13目标/14桥patch记录。未写入state/healthy，未替换 `Contains`、`TryBind`、marker回调或载体回调。缺Celestial模型使真实初始化进入Terminal；随后真实Inject补齐也不能复活。

三姿态真实 `WatcherCombatHelper` / `WatcherPowerCmdCompat` / generic `PowerCmd.Apply` / marker及carrier回调串接已执行。round4的Calm退出+2、Divinity仅自有+4/抽4（非原生再加3）、Wrath力量10与退出回收；同姿态不重复附着；同一选中局两主人引用隔离，另未选中局保留原生Divinity+3/倍率3/回合结束退出。`PowerCmd.Remove`保留原体和安全prefix，仅隔离wait；实例Apply协作者执行真实BeforeApplied→ApplyInternal/SetAmount→virtual AfterApplied并await。

本增量仍为PARTIAL：OS/log/场景树/VFX、战斗活动标志与能量/抽牌/实例Apply的命令终点是fixture；未运行完整power-modifier/hooks/history或原生局初始化。`GetMainLoop`返回null走真实pump缺场景分支，不是pump可工作证明。没有执行UI、网络选择暂停/恢复、存档或游戏；不能据此认证raw Watcher入口在终态被完整hook门控。独立静态审查沿原 `Sol113DeliveryAudit` 接续，结果记DEVLOG与审查台账，不把本页自述当独立审查。

### 2026-11-15 终态命令、完整能力链与序列化分签

仍绑定正式 `Forms.dll` SHA256 `aad5f91ffcd887446745f2dfd18db73a13a767b99436ecb3afe8073b1f65947d`，未改生产/打PCK或启动游戏。三个新增载体分别独审，不能把断言数相加当独立玩法场景。

- `forms-official/terminal-command-probe/`：真实有限ModelDb自然Bound后，Defend手动付1/block5及自动不付/block5、Hook/history/GameAction完成为正控；Shutdown/Terminal真实动作拒绝且普通run不受影响。四正模式43/43/35/16条PASS，各含12身份断言；两缺prefix反控各25PASS后第26条精确FAIL。缺目标仅安装前失败，不签部分安装回滚。独审 `reports/forms113-terminal-command-review.md`。
- `forms-official/full-power-probe/`：撤去实例Apply终点替身，实际Before→given/received修改→BeforeApplied→附着→History→after-modifier→AfterApplied→After完整链；自然15模型Bound、两Owner、零量拒绝、晚异步同异常与精确carrier/effects清理均有界验收。正例23/0，两个变异各24项/1个指定失败，不称两组全PASS。能量/Draw仍是请求记录、NetId=null走Blocking上下文，不能签资源兑现或网络选择。独审 `reports/forms113-full-power-review.md`。
- `forms-official/serialization-probe/`：真实RunManager.ToSave→host JSON→RunState.FromSerializable，两次恢复为独立modifier/首个player/creature，只有第一次调用OnRunLoaded；保存前九战斗power已挂载、本次run save不含它们。bound47/0、missing-watcher24/0；wrong-ID18项/1个指定失败落DeprecatedModifier，alias26项/1个指定失败检测Demon共享internalData。保留首bound12PASS后Settings迁移native fatal/exit5，无最终JSON；修夹具只注册真实run migrations，schema21不等于旧档迁移已验。Apply/liveness、Void支付seam等替身边界仍在，未运行完整保存开局、云存档、UI或双端。独审 `reports/forms113-serialization-review.md`。
- 保存产物reader原JSON.parse会折叠相邻UInt64。冻结旧reader及负例保留；活动reader改用整数词元BigInt并实跑正控exit0、ID反控exit1、非ID `rewards.s0` 相邻整数反控exit1。此修复只签标准整数字面量，不签通用十进制/指数无损JSON；不改变以上已独立lossless核对的ID-only结果。

整体仍PARTIAL：完整loader/资源挂包、场景pump/真实选择队列、正式游戏读档与多人可玩性没有被这些CLR证据替代。各报告列逐case、输入hash、fixture及Difficulties，不把源码或hash相等当运行。

### 2026-11-15 真实ModManager准入消费者（有界独审闭合）

`G:/tmp/sts2-113-20261113/forms-official/loading-admission-probe/` 运行真实 `ModManager.Initialize/SortModList/TryLoadMod`，以 `ResetForTests`、内存manifest IO和TestInitializers进入准入分支。14场景及独立Skipped控制：正常、缺依赖、禁用、旧/无效/缺失版本、旧宿主、无效最低版本、未同意、两种禁用重复ID、first-failed/later-loaded、环下游、callback外catch。正例156/0；依赖变异13/4精确命中 `BaseLib_Mutation`，oracle变异14/1；exit分别0/1/1。没有调用真实Forms/Spire1/BaseLib入口，不等于模组成功加载。

独审发现并推动修复两个reader缺陷：Sentry唯一前导通知不应当JSON解析；只要求作者pass会漏掉实际字段篡改。当前 `check-results.mjs` 独立核对实际state/error/全部变量、discovery、sentinel和顺序，主会话单次运行exit0，11个保留pass/summary的语义变异全部拒绝。当前Harmony拷贝构造器单类型摘录确认labels/EH blocks保留，但fixture未触发真实挂起，不能据此签异步恢复。独审 `reports/forms113-loading-admission-review.md` 限定接受固定三份日志及reader；真实DLL/PCK、生产初始化器内catch、资源挂载、OS/Steam、ModelDb、保存、UI和可玩性仍未验。


### 2026-11-15 Demon、Void付款与choice恢复有界独审

正式Forms仍为 `aad5f91ffcd887446745f2dfd18db73a13a767b99436ecb3afe8073b1f65947d`。`forms-official/demon-strength-probe/` A01–A13正54/0、真实arm-removal负控55/1，已独立核固定全部断言、stored事件、实际净值和观察器清理；同步漏行反例推动checker补固定库存。`void-payment-probe/` 真PlayCardAction→SpendResources→OnPlayWrapper正119/0、真实consumed-store变异24项/1失败；次卡实付/星、nested/later、双owner与token生命周期已签有限域。fault的hostContextDepth实为1/2，取消只真实CancelAction回调而非完整队列；不作原生上下文完整清理或退款认证。

`multiplayer-choice-probe/` 核心38/0、sender/order各39/1；修后Forms17/0、fault18/0、round19/2。真实有限ModelDb自然Bound、Hook context贯穿Gain/Draw/Add/Hook/History，Waiting→Gathering→Ready时body仍pending→Finished已观测。指定direct-method集baseline3项生产patch逐项回源，差集2个void observer。首Forms7/1双Owner setter夹具失败留原log，修为typed真实单参Combat.AddCard；首JSON已覆盖。core旧DLL未留副本，只签当时loaded收据；按core1840e907与修后Forms eb8917ce两build校验，不重跑旧core。固定identity-contract拒绝缺/错probeSHA与错hostSHA。

三报告分别为 `reports/forms113-demon-strength-review.md`、`forms113-void-payment-review.md`、`forms113-multiplayer-choice-review.md`，Main全文收取且审查台账按固定源登记PARTIAL。完整游戏/UI、双端/重连、真实保存与任意mod hook不因这些CLR结果自动认证。后续增量单独研究Void X/series/paid-auto、Demon双owner交错/跨combat/双fault，不倒签旧工件；不启动游戏或写用户安装。

### 2026-11-15 Demon挂起跨战斗与双异常修复合同（实施中）

当前正式aad5f91工件在`demon-lifecycle-integration-probe/positive-dispose-fixed.json`真实30/3：真实Reset后旧State/Power在新CombatId中追加History并向同Creature发旧能力事件；新聚合41未被改写。独立两个事件异常各命中一次、实际10→7，但传播仅cleanup。同工件wrong-arm反控31/4额外且仅多B退出31→34；不能把三生产失败白名单化。首次CS1674为fixture误用using，显式Dispose修后0/0；旧源/日志全部保留。

修复仅自有Demon grant的精确执行scope：在调用前冻结Owner/PlayerCombatState/CombatState/CombatId，已存在Strength路径另冻结附着实例；原BeforePowerAmountChanged完成后、History原体前及实际写入/附着前复验。普通命令和scope内其它/嵌套修改不借用该scope；不以Demon移除为取消条件，同combat已启动grant仍可存储并清回。新Strength施加使用同一身份scope但保原初值/附着记账，不复制宿主能力算法。失效以明确OperationCanceledException终止剩余own grant，不退款/重试/借新combat。

RefreshStrength保留单个primary或cleanup的原异常对象；两者独立失败时用AggregateException同时保留，不再让finally覆盖primary。真实新Strength跨战斗、嵌套外部写入、同combat晚移除以及单/双异常分别验收；旧54项成功不能未经运行转授新DLL，完整游戏/网络仍未验。

### 2026-11-15 Void X免费付款修复合同（实施中）

旧aad5f91工件的`void-origin-integration-probe/positive-main-first.jsonl`有68项，只有两位owner的X免费合同失败：各实际付8能量/0星，Captured与效果均为8，且消费各自免费机会。独审`reports/forms113-void-origin-integration-review.md`已逐actual核对，不能将诊断reader通过当修复。普通卡series第一play消费、真正WhisperingEarring先付费再auto及九项保pass语义负控仅签旧工件有限域。

新政策明确区分付款与X效力：精确手动action/SpendToken/reservation的X支付0能量/0星，仍捕获本次原GetAmountToSpend及GetStarCostWithModifiers的raw值；原SpendEnergy/SpendStars与0额AfterEnergySpent保持，star0不伪造AfterStarsSpent。三个原生async MoveNext共有四个精确call适配：energy/star amount及CapturedXValue/LastStarsSpent setter；保其余IL/labels/EH，缺失或重复目标使普通Forms补丁扫描失败并走既有不可用路径。

同对象内层付款不得借外层额度：内层按当时资源实付并可临时更新同一Captured字段，外层成功付款完成时以外token保存的raw恢复其自身energy/star X效果；不退款内层、不伪造外层fault成功。未拥有、已消费、其它owner、普通auto与paid-auto继续原体。最终934f6a10工件首稿真实102/0、两个raw-token变异各39/1仅签已跑有限域；独审发现失败后恢复反例、实际字段gate和IL边界证明缺口，原作者正补修，未运行已知薄弱的旧gate，不转授旧119/68项或称可发布。

### 2026-11-15 真实非TestMode DLL与initializer消费者有界收口

`forms-official/dll-initializer-probe/`新自有8-fixture，不是生产Forms或Spire1入口。9个具名项目构建均0warnings/0errors；正常24/0、真返回mutant24/1，后者唯一InitThrows实际ASSEMBLY_LOAD缺失。真实ALC加载与反射调用、PatchAll的自有PatchTarget从8到108、内层Loaded+ASSEMBLY_LOAD与外层无效DLL Failed+EXCEPTION均已实际记录。11个保check/summary不变的实际字段变异按指定原因拒绝，8冻结源与实跑版本绑定。

独审`reports/forms113-dll-initializer-review.md`已经独立逐raw字段核对，限定REVIEWED此fixture链；Main未重跑旧156项。PCK=false是禁用而非验证，不覆盖正式Forms/Spire1/BaseLib initializer、资源挂载/缓存、完整引擎启动、保存/网络/UI、异步恢复或游戏可玩性。没有游戏/部署/用户保存/外部发布动作。

### 2026-11-15 Demon跨战斗与双异常有界独审闭合

固定Forms工件`581555f456f0249f7ae55d5ba423e144d99e54a9668e29c681363a2148204325`，probe`db33a09343c2ae02bf079c64cb551c52b2c9bcc33b8987cc2f345346c49651e2`。`demon-lifecycle-integration-probe`原E01–E04修后首次positive30/0exit0、wrong-arm31/1exit1，仅B退出应31实际34且mutation hit1；旧aad5的30/3与31/4仍保留。新E独审核所有JSON/log明细、UTC执行收据、双owner/external History、E03旧7不再写新History或当前事件、新41不变；E04真实10→7后AggregateException保两个不同原异常及原栈，primary不再被cleanup掩盖。

G01–G14另有77/0、14完整case、fatal=null；独审核真实PowerCmd/SetAmount/事件/History/订阅数组。G14在旧owner事件已放行后Reset，新41已附着，再到真实Creature.ApplyPowerInternal入口，由精确lifetime guard抛原OCE并取消旧Task；旧已存3不回滚、无附着/History。普通host purged/duplicate对照保原行为。8个实际字段门禁变异及独立删行反控均拒绝。首G04失败是继承反射MethodInfo不能被Harmony安装，改精确PowerModel声明目标与新输出名后重建1nullable/0errors，原失败记录不覆盖。

完整证据与独审`reports/forms113-demon-lifecycle-integration-review.md`最终E/G分段；8冻结probe源在`demon-grant-declared-target-sources/`，生产两源在`forms-demon-lifecycle-commit/`。仅此工件有限离线行为PARTIAL接受，不能转授新Void934f工件；完整游戏循环/UI/网络/存档/部署、任意第三方异步回调和同owner多Demon仍未认证。

## 2026-11-15 Void精确X付款与raw效力修复有界闭合

最终固定Forms工件`forms-void-x-stars/Forms.dll` SHA`934f6a103540d246b32b53a38428489bb97a8040eb275c4a696c4b5df26df81b`。Main新冻结`void-x-payment-revised-sources/`15源178103B；载体build4nullable/0errors，probe SHA`8a9d122133357fe91e12fc5bb1aa0da3400b5b4645b5f1157e7c0fc0f3448b70`。新`forms-official/void-x-payment-fix-probe/main-revised/`真实positive118/0、energy/star raw变异各47/1，exit0/1/1，stderr均空。只各效力断言失败，两真实token raw8→0仍付款0/0但实际resolver/block为0，证明付款与效力分开观测。UTC/argv/source-freeze/IL均保存，不覆盖首102/39及旧aad5/ab760记录。

精确manual action/card/token/reservation免费0energy/0star但保raw8；原0额energy hook仍执行，原SpendStars(0)仍调用且不伪造AfterStarsSpent。真实双owner、零raw+ModifyXValue、同步/await改资源、普通auto、Earring先付款后auto、已消费/未归属域均有正控。成功nested paid5/3后outer恢复自己的8/8；outer fault/cancel则保inner5/3、不退款、不执行外层效果，actual transient/bucket清空，不同token后继实际免费。只覆盖这些原生事务输入，不保证任意直接ExecuteAction或并发调用。

四实际MoveNext call位点有完整signature/typed邻域/独立labels-EH值快照/仅目标call变更：能量/星金额与两capture适配保其它原async结构。缺失/重复站点各4反控以及8个真实label/EH篡改有指定拒绝。Main actual-field gate exit0；23定向收据actual/schema变异全部mutation0/checker1，独立核具体error而非只非零；完整文件差异Main串行预切49696B供独审，恰23字段差异、pass保留及原改SHA完整记录。

原FormsSerializationReview修订源码、三份完整运行JSONL/15冻源、23执行与全部error日志分两次独立audit（557994B+129735B），已核actual身份/支付/History/异常清理与IL边界哈希，报告`reports/forms113-void-x-payment-fix-review.md`；Main已亲读最终逐项结论，接受此范围。审查未读全部23 altered文件（使用Main完整diff薄片），未独立读DLL或重编译，明确保留来源边界。全部局部PARTIAL，不认证完整game/PCK/UI/用户存档/网络/任意调度或native context清理；未部署或发布。
## 2026-11-15 — Forms入口执行器硬日志限额与离线构建前置

Main接手`forms-official/production-initializer-probe/main-run.ps1`，把无限CopyToAsync改为每stream一份32KiB有界读、单线程按512KiB及本片剩余5MiB写入预算截留prefix；整体deadline同时包含进程和两pipe EOF，直系清理最多等2秒，不无限等待继承pipe。不是操作系统文件沙箱：仅输出stream硬限+阶段目录metadata gate，不承诺任意子进程写文件也受quota。

Main直接AST提取实际函数进行窄控制，未重复旧loader/probe：普通双流11/11B、两流恰524288B正例、stdout/err各多1B拒写保524288、slice剩1024B只写1024、直接挂起deadline均走过成功断言；首末inherited控制因子进程随父退而无效，`main-first-execution.json`exit1保留。第二ready握手仍同样无效，不支持ReadAsync阻塞假说，已更正未证猜测。第三detached有限自有子进程真正存活：`main-inherited-detached-valid-execution.json`exit0，capture=-1、1222ms、childPresent=true，stdout保ready/PID，stderr空，后代在控制内等自然退出；拒覆盖原输出且第二文件不创建通过。中间一次PowerShell argv遗漏`-`也单独保留，未算行为运行。

入口prepare首次exit0。首次G:/dotnet10构建隔离packages+空feed缺四个9.0.21框架引用包，NU1101四错误，未启动载体；旧源码/log/receipt固定`forms-production-initializer-main-first-sources/`。修为已有`Sts/sts2-spire1/.nuget/packages`只读fallback、`obj-offline`独立、显式3Compile项、禁build-server/单线程，修后`build-offline.log`0warnings/0errors。最终六源+DLL固定`forms-production-initializer-offline-sources/`；真实九模式尚未运行。

首次SDK stderr报告开发证书已安装，不能冒称环境完全未变。Main只读CurrentUser/My开发证书元数据得到三个NotBefore分别2026-07-21/08-18/10-21，没有构建前baseline，不据此证明绝无突变；未导出private key、信任或删除。后续显式`DOTNET_GENERATE_ASPNET_CERTIFICATE=false`、`DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false`，修后stderr空。原审FormsProductionEntryReview只读最终delta/现有结果，尚未签runtime/PCK/UI/游戏/网络/存档。
## 2026-11-15 — Forms真实入口九模式actual已跑，最终独审进行

只使用固定Forms934f。首offline版实际ModManager→属性反射→Forms完成F01=true，随后SimpleLoc.ProcessSimpleLoc→Godot.StringExtensions.SimplifyPath→native string发生0xc0000005，原present.jsonl/stderr/receipt保存；不是Forms本体失败。Main完整读SimpleLoc原体后，仅隔离两条已经规范的res://Forms及Other/localization/eng/probe.json路径，未知路径抛错，保全部真实registry/regex。path-fixed版present和absent各14/0；late在第二次ModelDb.Init(types)因重复canonical构造抛DuplicateModelException，真实源ModelDb427–435和AbstractModel构造表明为载体重入方式错误，旧证据保留。

Main把late改为真实`ModelDb.Init(Array.Empty<Type>())`调用后钩子，保原所有canonical引用并导出enter/return事件；没有重置DB或直接调用TryBind，不证明Godot/menu frame pump。所有新输出带late-fixed，六源与DLL固定`forms-production-initializer-late-fixed-sources/`。最终串行build/run/check外层均exit0；8个模式各14/0，真实mutant-unregister14/1且仅F02，全部无exception行。actual gate PASS含20项保PASS语义反控与27项receipt反控（Main从JSON实算）；全部stage argv/UTC/exit保存`main-*-late-fixed-execution.json`。

`initializer-capture-controls/main-final-paths-execution.json`exit0：普通新路径接受、新建temp子目录junction被拒后已移除、既有输出拒绝且不触及第二输出；只证明精确函数，不是OS沙箱/TOCTOU防护。原捕获器read/write函数与已测512KiB/继承pipe deadline版本相同；不同阶段总输出仍受metadata预算门。

原FormsProductionEntryReview已接`runtime-review-inputs-late-fixed.json`具名原始9mode/receipt/六冻结源/历史失败独立复算，Main已全读源/gate并裁定当前只是managed入口。本条不提前标最终独审完成，不签PCK、BaseLib/Watcher完整initializer、Godot场景泵、天然战斗、网络、存档或可玩。没有启动游戏/部署/用户保存/发布。
## 2026-11-15 — Forms真实生产入口late-fixed限定独审闭合

Main先前已实际串行build/run/check最终late-fixed工件；8个非mutant模式各14/0、exit0，真实mutant-unregister14/1且只有F02。独审FormsProductionEntryReview自写reader读取固定44文本739865B，独立重建1880个actual/身份/完整patch/receipt/事件判据0失败；报告`reports/forms113-production-initializer-review.md`、完整成员与结果`forms113-production-initializer-review/runtime-independent-actuals-late-fixed.json`。Main本次亲读最终报告全部新增结论、ordinary26完整成员及故障/晚绑定/ProcessExit边界，未重跑九模式或旧gate。

[B] 审者`node --max-old-space-size=128 R/forms113-production-initializer-review/read-late-fixed-evidence.mjs`→exit0、1880/0（静态回读，不是再次生产行为）。[C Main原执行] `forms-official/production-initializer-probe/main-{build,run,check}-late-fixed-execution.json`保留实际argv/UTC/exit；Main既有实际gate20语义反控、27receipt反控，mutant真实删除SimpleLoc注册使consumer输出由`{Damage:diff()}`变回`!D!`，而非改PASS。R=G:/tmp/sts2-113-20261113。

最终来源：六源`forms-production-initializer-late-fixed-sources/`，runner SHA`052d52c28127ed2bd2dfc6aef42d2eaef576a56aedbba66394c814dbce55da3e`，Forms SHA`934f6a103540d246b32b53a38428489bb97a8040eb275c4a696c4b5df26df81b`/MVID`6d48de96-4cb6-43aa-abb9-f8b0b24a8b21`。真实ModManager加载与属性入口、ordinary/bridge/safety/coexist精确成员、两种故障回滚、真实ProcessExit有界闭合。晚绑定仅是真实Init(empty)后hook与canonical逐引用不变，路径seam仅两条已规范res://路径；两轮历史失败不覆盖。

最终裁决PARTIAL：本小项managed入口消费者完成独审，不认证生产PCK/manifest依赖、任意native路径归一化、menu/帧pump、真实旧Spire1共存、BaseLib/Watcher完整initializer、天然战斗/UI/保存/网络可玩。首次SDK证书警告无before基线；捕获器有日志硬限和阶段目录gate但非OS沙箱，均保留。任何上述未验项不以14/0计数抹掉。未游戏/部署/用户档/发布。
## 2026-11-15 — Forms Reaper真实Damage到Doom消费者限定独审闭合

R=`G:/tmp/sts2-113-20261113`。Main真实producer已在`forms-official/reaper-damage-probe/main-r2-environment-first/`运行positive与mutant-amount各41×2=82行；源码和DLL冻结`reaper-main-environment-first-sources/`。Forms/native实际DamageResult、History、Doom/Artifact/DieForYou及原异常对象逐项由FormsReaperPeer独立读取，不从作者PASS推结论。唯一真实变异改normal/forms的BlockedDamage0→1后，被消费者读成Total/Doom/History8→9；native仍8、HP仍92，其余81行不变。该行为不能推广为天然回合或跨战斗安全。

[C Main] `powershell -NoProfile -ExecutionPolicy Bypass -File R/forms113-reaper-damage-review/run-controls-main.ps1 -AuthorRunName main-r2-environment-first -ReviewRunName main-r2-independent-path-fixed`：外层exit0/stderr空；`reaper-main-independent-path-fixed-execution.json`及逐stage`executions.json`记录完整argv、UTC、exit、stdout/stderr和hash。Main读取26stage全部exit符合expected：两原raw独立门exit0、12个control writer exit0、两个正控gate exit0、十个错误actual gate exit1。不是只看wrapper返回码。

正控为原raw等价副本及仅verdict PASS→FAIL；负控分别更改双variant HP、致死History、OriginalTarget、输入Block、History同引用、异常同引用、已有Doom实例、空rows、真实mutant冒充positive、native非目标污染。独审逐一解压实际12份receipt、对原raw核目标字段差异及具体stderr，记录`forms113-reaper-damage-review/final-main-verification.json`；报告`reports/forms113-reaper-damage-review.md:153-185`。独立oracle未改，最终gate SHA91bd4dde5094ef5d3fe07b13648e291952e4a1646c502100d644286c6c0c4656；runner SHA9b3159582f9cf03a77783976a9414b8d913eeb012cd3468849625820ff7df488。

首次独立controls在源清单循环用`$p`覆盖共享capturer全局`$P`（PowerShell大小写不敏感），Budget把文件当目录，外层exit0却stderr异常、executions为空。Main仅将该局部变量改`$sourcePath`后在全新run目录执行；首失败保留且不计通过，没有重跑producer或放宽oracle。Difficulties处理：已完成精确命名修复，异常与全部执行证据保留。

最终PARTIAL：本小项Damage→Doom离线消费者与独立正反控制已完成；Sentry GDExtension未加载提示保留。完整初始化/VFX、天然Doom回合末、Godot clock、联机/用户存档、同owner跨combat/PCS continuation、任意timeout及天然取消仍未验，不声称Forms整体或所有mod已可玩。未游戏、部署、发布或触用户保存。
