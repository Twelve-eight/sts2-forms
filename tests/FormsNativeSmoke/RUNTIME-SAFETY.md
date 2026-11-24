# Runtime Safety Smoke (TEST ONLY)

测试专用入口，只由显式参数启动，未传参时无动作。v0.113 当前载体已隔离构建；本文件描述的 Godot 场景仍未在本轮运行。

## Switches

- `--forms-runtime-safety`: 已选 Forms 局的引擎安全防线探针.
- `--forms-runtime-unselected`: 普通局控制探针.

两个开关各起独立进程; 同一进程同时请求, 或与 `--form-native-smoke*`, `--forms-binding-loss*`,
`--forms-lifecycle-smoke` 重叠时, 写 `forms-runtime-invalid.json` 并以非零退出, 不执行任何战斗探针.

## Shared real setup

- 等 `NGame.GameStartupComplete` 真实完成; `ModelDb` 就绪后查找真实 `WatcherMod.Watcher`.
- `shouldSave: false`, 固定 `FixedSeed`, `GameMode.Standard` 加 `isCustomGame:true`, `ascensionLevel: 0`；显式创建 Player，保留原解锁状态与单人 id。
- 进入真实 `MegaCrit.Sts2.Core.Models.Encounters.CubexConstructNormal` encounter
  (`RunManager.EnterRoomDebug(..., showTransition: false)`), 等 `CombatManager.IsInProgress`
  与 `PlayerTurnPhase.Play`.
- `FormStanceWatcherBridge.TryBind()` 与所有真实对象状态读取/命令提交都走
  `InvokeOnMainThreadWithTimeoutAsync` 主线程 gate; 不在 await 之后直接调用 TryBind.
- 读取当前已载入 Forms assembly 的 `Location` 与文件 SHA256, 并要求 Location 是可读的 G: 文件;
  不用候选磁盘 hash 冒充已载入身份.
- 输出只写 `SPIRE1_FORM_SMOKE_REPORT` 指定的 G: 目录; 该变量缺失/路径非法/写入失败一律非零退出.

## Scenario A: `--forms-runtime-safety`

1. 记录 `Forms.FormStanceSafety` 的三个真实 Harmony 目标：`PowerCmd.Remove(PowerModel)`、`PlayCardAction.ExecuteAction()` 与 `CardCmd.AutoPlay(PlayerChoiceContext,CardModel,Creature,AutoPlayType,bool,bool)`。
   每目标必须恰好一个 prefix，owner、声明类型 `Forms.FormsCode.FormStanceSafetyGuard`、目标签名及对应 `RemovePrefix` / `PlayPrefix` / `AutoPlayPrefix` 成对匹配，不能仅独立比较名称集合。
   selected 场景两普通 owner 均大于 0，Safety owner 精确总数为 3。
2. 重复生产 Initialize 后三目标身份不变、不叠加；Shutdown 后两普通 owner 均为 0，统计包括 Prefixes/Postfixes/Transpilers/Finalizers，Safety 三 prefix 仍精确驻留。
   before / afterReinit / afterShutdown 分别采样，不复用旧结果；Terminal 单独状态不能用后续 Shutdown 的零残留结果冒充。
3. 逐条真实调用并 await, 每条保留原始 before/after 与原始 exception:
   - `PowerCmd.Remove(当前 WatcherMod.Wrath marker)`: 拦截必须发生在 `RemoveInternal` 之前,
     marker 不得消失.
   - `CreatureCmd.Damage(玩家, 正值, 真实敌人 dealer, 无随机)`: 必须在 HP/block 落地前拒绝.
   - `PowerCmd.ModifyAmount(当前 owned StrengthPower, 正值)`: 必须在 amount mutation 前拒绝.
   - `CardCmd.AutoPlay`：真实命令必须以同一明确原因 fault，不得正常移牌/消耗返回；同时检查五牌堆有序对象身份、真实同卡历史和全部生物资源状态不变。
   - `deadOwnerAutoPlayProbe`：只在独立临时 HP fixture 内验证原生死亡 owner 无动作早退，要求仍是当前 live combat、任务成功且状态不变，完成后恢复 HP；不当作多人死亡流程测试。
4. 除明确的 `deadOwnerAutoPlayProbe` 原生无动作正控外，拒绝命令必须 settled 并给出 `Forms unavailable` + `restart` 异常；Timeout / pending / cancelled 不算安全通过。同步提交在主线程内明确结束并抛异常可称 settled synchronous rejection。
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
7. 验证稳定 guard owner 精确仍为 3（Remove / Play / AutoPlay 三组 target→prefix），未误伤非 Forms 局；真实未选中 AutoPlay 必须产生自动历史、预期伤害和结果堆，不接受成功 no-op。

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

- v0.113 当前载体隔离构建为 7 nullable warnings / 0 errors；实际三目标 Harmony 安装、计数 failure 解析和回合桥控制流在独立 CLR 另有窄证据。这里的 Godot 实际动作、UI、完整生命周期场景未运行，未部署或启动游戏。
- 已知真实负例: `G:\omp works\.tmp\forms-independent-20261005\native-r30-core-r32\r1-runtime-safety\forms-runtime-safety.json`
  为 failed/exit1, Shutdown 前 Forms=14, Shutdown 后 Forms=0, 失败原因为旧测试载体在失效前
  错误断言两旧 owner 为 0; 本轮修复只修正采样契约, 不声称该负例已在实机转绿.
- 未声明 UI / 读档 / 长战斗 / 多人 / 真热替换 / 性能通过.
- 当前真实程序集签名/原IL与持久三个prefix安装已在独立CLR验证；Cubex encounter、真实命令副作用及Godot注册尚未运行。
- 尚未验证：两场景本轮原生JSON与退出码、主线程记录、原始faults、完整no-mutation、最终settled drain、游戏内重复Initialize/Shutdown与Terminal。旧证据不转授新字节。
