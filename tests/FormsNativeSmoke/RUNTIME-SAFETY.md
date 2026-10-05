# Runtime Safety Smoke (TEST ONLY)

新增入口, 只由 hub 显式传参启动. 未传参时无动作. 本轮只做静态实现, 不构建, 不运行.

## Switches

- `--forms-runtime-safety`: 已选 Forms 局的引擎安全防线探针.
- `--forms-runtime-unselected`: 普通局控制探针.

两个开关各起独立进程; 同一进程同时请求, 或与 `--form-native-smoke*`, `--forms-binding-loss*`,
`--forms-lifecycle-smoke` 重叠时, 写 `forms-runtime-invalid.json` 并以非零退出, 不执行任何战斗探针.

## Shared real setup

- 等 `NGame.GameStartupComplete` 真实完成; `ModelDb` 就绪后查找真实 `WatcherMod.Watcher`.
- `shouldSave: false`, 固定 `FixedSeed`, `GameMode.Custom`, `ascensionLevel: 0`.
- 进入真实 `MegaCrit.Sts2.Core.Models.Encounters.CubexConstructNormal` encounter
  (`RunManager.EnterRoomDebug(..., showTransition: false)`), 等 `CombatManager.IsInProgress`
  与 `PlayerTurnPhase.Play`.
- `FormStanceWatcherBridge.TryBind()` 与所有真实对象状态读取/命令提交都走
  `InvokeOnMainThreadWithTimeoutAsync` 主线程 gate; 不在 await 之后直接调用 TryBind.
- 读取当前已载入 Forms assembly 的 `Location` 与文件 SHA256, 并要求 Location 是可读的 G: 文件;
  不用候选磁盘 hash 冒充已载入身份.
- 输出只写 `SPIRE1_FORM_SMOKE_REPORT` 指定的 G: 目录; 该变量缺失/路径非法/写入失败一律非零退出.

## Scenario A: `--forms-runtime-safety`

1. 记录 `Forms.FormStanceSafety` 在真实目标 `PowerCmd.Remove(PowerModel)` 上的 Harmony 元数据:
   owner / prefix 数量 / prefix 类型与方法名 / Remove 方法身份; 并记录同一 owner 在
   `MegaCrit.Sts2.Core.GameActions.PlayCardAction.ExecuteAction()` (`protected override Task`,
   0 参数) 上的独立 Play prefix 元数据. 两份元数据都必须精确证明
   `owner=Forms.FormStanceSafety`, `prefixCount=1`, 类型为
   `Forms.FormsCode.FormStanceSafetyGuard`, 方法名分别为 `RemovePrefix` 与 `PlayPrefix`.
   before owner 计数只要求 `Forms` / `Forms.FormStanceMode.Watcher` 真实非负并证明当前 Bound
   状态健康; selected 场景要求两旧 owner 均大于 0, 不硬编码任何真实计数. Safety owner
   总数按双 prefix 契约为 2.
2. before 采样后真实重复一次 `Forms.FormsCode.MainFile.Initialize()`, 再采样 Play prefix,
   证明重复初始化不叠加 (仍每 target 恰好 1, 方法身份稳定). 随后真实调用生产
   `Forms.FormsCode.MainFile.Shutdown()`, 等 bridge 不可用; 再记录 Remove 与 Play 元数据.
   期望两个旧 owner (`Forms`, `Forms.FormStanceMode.Watcher`) 在 Shutdown 后严格归零,
   Safety owner 仍为 2, Remove/Play 方法身份在 before / afterReinit / afterShutdown 稳定.
   这些实证全部参与 `passed`; Shutdown 后采样不得沿用失效前计数.
3. 逐条真实调用并 await, 每条保留原始 before/after 与原始 exception:
   - `PowerCmd.Remove(当前 WatcherMod.Wrath marker)`: 拦截必须发生在 `RemoveInternal` 之前,
     marker 不得消失.
   - `CreatureCmd.Damage(玩家, 正值, 真实敌人 dealer, 无随机)`: 必须在 HP/block 落地前拒绝.
   - `PowerCmd.ModifyAmount(当前 owned StrengthPower, 正值)`: 必须在 amount mutation 前拒绝.
4. 每条命令必须 settled, 并给出 `Forms unavailable` + `restart` 异常; Timeout / pending /
   cancelled 不算 settled. 同步提交在主线程内明确结束并抛异常可称 settled synchronous rejection.
   任一命令未 settled 立即终止后续 probe, 不再读伪 after, 不复用被污染 combat.
5. 每步严格对比完整 HP / block / energy / full-name power amounts / raw marker before/after;
   无值或未知不得当作 0=0 通过. 全 Task 原始异常保留; expected 只允许明确重启且所有叶子
   批准的真实 command root, 无关 sibling 或同文本不同引用仍算 unexpected.
6. 不直接调用生产 guard prefix 或 override 冒充引擎 dispatch.

## Scenario B: `--forms-runtime-unselected`

1. 同样挂 Forms 但 `RunState.Modifiers` 不含 `FormStanceModifier`; 必须显式验证.
2. 真实 Crescendo 入 Wrath, raw marker 成立且 Forms carrier/effect 集合必须为空.
3. 失效前一次 fixture 能量; Strike 与 Tranquility 的真实 `CardModel` 实例与入手机必须在
   `MainFile.Shutdown()` 之前完成. 失效后只 enqueue 已备实例, 禁止重新 Create/Add 卡或补能.
4. 两张真实 action 必须完成, 且按同一 `CardModel` reference 的 Started/Finished 历史确有增量;
   支付与原生 damage / marker 变化完整参与 `passed`.
5. Strike 期望值从当前真实 `DynamicVars.Damage.BaseValue`、owned Strength 与权威 Watcher
   原生 2x 倍率按引擎顺序 (先加算后乘算) 计算; 若存在其它未建模 owner power 则 fail closed,
   不写死未经核对的值.
6. Tranquility 后 raw marker 必须从 Wrath 变为 Calm.
7. 验证稳定 guard owner 仍为 2 (Remove + Play 两个精确 prefix), 未误伤非 Forms 局.

## Evidence shape

`forms-runtime-safety.json` / `forms-runtime-unselected.json` 至少包含:
`testOnly`, `scenario`, `status`, `passed`, `startedUtc`, `completedUtc`, `exitCode`,
`productionIdentity` (loaded / location / sha256), Remove guard metadata before/after,
Play guard metadata before / afterReinit / afterShutdown (`owner`, `playMethodFound`,
`playPatchedBySafetyOwner`, `prefixCount`, `prefixOwner`, `prefixPatchType`, `prefixMethodName`,
`playMethodIdentity`, `targetDeclaringType`, `targetMethodName`, `targetReturnType`,
`parameterCount`), owner health booleans and sampled counts,
每步 check 名 / 实际命令 / 原始异常 / before-after / changed / passed,
`raw` / `expected` / `unexpected` faults, `cleanup` 与 `drain`.

成功只允许所有步骤执行通过且原始证据完整. 超时 / 无报告 / 未执行 / 不明证据必须失败.
出错不得吞掉或改变生产语义来变绿.

## Drain / cleanup / fault

- 所有 command 与 submission 操作都进入有界 drain; 任一未 settled 则不继续后续 command 或 cleanup.
- cleanup 异常或跳过原因严格失败; cleanup 产生的操作必须二次 drain.
- fault 订阅保留到 Quit / post-quit 最终排空; final 原始 fault + expected + unexpected 一并保留,
  并保留 scenario 阶段的分区快照. expected 仅来自 selected 场景实际 settled command 抛出的
  Forms-restart root, 由 shared gate 按 reference identity 叶子集合批准.
- 初始/最终 `passed`, `status`, `exitCode` 统一 fail closed; late fault 与 quit/drain/写盘失败不得被先前 bool 覆盖.
- pre-quit 写盘前先落 `finalEvidencePhase=pre-quit` 与 pending 收尾字段; post-quit 写失败记录 failed,
  并在当前 TEST 进程内以 `Environment.Exit(1)` 保证真实非零退出.

## Honest boundary

- 本文件与 `RuntimeSafetySmokeRunner.cs` 本轮只做静态实现, 未构建, 未 lint, 未测试, 未运行,
  未部署, 未启动游戏.
- 已知真实负例: `G:\omp works\.tmp\forms-independent-20261005\native-r30-core-r32\r1-runtime-safety\forms-runtime-safety.json`
  为 failed/exit1, Shutdown 前 Forms=14, Shutdown 后 Forms=0, 失败原因为旧测试载体在失效前
  错误断言两旧 owner 为 0; 本轮修复只修正采样契约, 不声称该负例已在实机转绿.
- 未声明 UI / 读档 / 长战斗 / 多人 / 真热替换 / 性能通过.
- 目标二进制对新增 patch, Cubex encounter, 各命令签名的兼容性仍未验证.
- 本轮改动未实际验证: 真实编译输出, 两场景 JSON, 退出码, 主线程记录, 原始 faults,
  全量 no-mutation 对比, 最终 settled drain, 双 guard 的重复 Initialize / Shutdown 稳定性.
