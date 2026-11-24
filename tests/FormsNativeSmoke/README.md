# FormsNativeSmoke (TEST ONLY)

独立测试载体 mod, 用于验证独立生产的 `Forms.dll` 原生行为. 本工程不是产品 mod, 不进入发布链.

## 测试契约

- 目标框架: `Godot.NET.Sdk/4.5.1` + `net9.0`.
- 引擎引用: `0Harmony.dll` 与 `sts2.dll` 均取生产 `$(Sts2DataDir)` 路径, `Private=false`.
- Publicizer 只作用于 `sts2` (`<Publicize Include="sts2" />`), 不触碰 Forms.
- 生产 `Forms.dll` 通过必填属性 `FormsDllPath` 引用既有已构建字节, `Private=false`.
  测试工程**不得**使用 `ProjectReference` 递归构建或替换生产 Forms.
- 测试工程**不得**引用 `Spire1`; 载体已从 Spire1 迁出, 不再编入 Spire1.dll.
- 无自动部署 / Publish / copy-to-mods target. 输出由 hub 复制到 G: 隔离目录.
- manifest: `has_pck=false`, `has_dll=true`, dependencies = BaseLib + Forms, 明确 test-only.

## 运行开关 (只有 hub 显式传参才运行)

- `--form-native-smoke` (或 `--form-native-smoke=calm|wrath|divinity|turns`): 迁移后的三姿态原生烟测.
- `--forms-lifecycle-smoke`: 生命周期烟测 (见下).
- `--forms-binding-loss-terminal` / `--forms-binding-loss=terminal`: 已选 Forms 局入愤怒后, 用同名 Watcher
  程序集副本触发 Terminal, 再打真实下一张 Watcher Strike (见下).
- `--forms-binding-loss-shutdown` / `--forms-binding-loss=shutdown`: 同上, 但用生产 `MainFile.Shutdown()` 移除桥.
  两种 binding-loss 场景必须各起独立进程; 同一进程同时请求两者会被判为 invalid.

未传参时两个 runner 都不启动, 游戏按普通 mod 加载行为运行.

## 证据路径

两个 runner 都复用环境变量 `SPIRE1_FORM_SMOKE_REPORT` (兼容旧控制器). 该值必须是 G: 下的目录;
否则写入被拒绝. 输出:

- `form-native-smoke-<scenario>.json` / `form-native-smoke-final.json` / `form-native-smoke-invalid.json`
- `forms-lifecycle-smoke.json`
- `forms-binding-loss-<scenario>.json`

绝不写入共享存档或 C:.

## LifecycleSmokeRunner 覆盖范围

`--forms-lifecycle-smoke` 在 Godot 主线程已 ModelDb 就绪后核对:

1. `FormStanceWatcherBridge` 是否真实 Bound (`IsAvailable`).
2. 重复 `MainFile.Initialize()` / `FormStanceWatcherBridge.TryBind()` 是否在
   `Forms` 与 `Forms.FormStanceMode.Watcher` 两个 owner 下叠加 patch.
3. 从已加载 Watcher 的 `Location` 读字节并 `Assembly.Load(byte[])`, 造出同 simple-name
   不同身份的程序集; 等真实主线程 pump 帧消费 `AssemblyLoad` 通知, 核对 bridge 不再
   Available 且进入 Terminal (需要重启).
4. 通过 Harmony 真实元数据核对 `Forms.FormStanceSafety` 的三个精确目标：
   `PowerCmd.Remove(PowerModel?)`、`PlayCardAction.ExecuteAction()`、六参 `CardCmd.AutoPlay`，
   分别对应 `RemovePrefix`、`PlayPrefix`、`AutoPlayPrefix`，每目标恰 1 个、目标与 prefix 成对匹配。
   Bound、Terminal、重复 Initialize、重复 Shutdown 均独立采样；在任何 Shutdown 前的 Terminal
   及 Terminal 后再次 Initialize 都要求两个普通 owner（`Forms` / `Forms.FormStanceMode.Watcher`）的
   所有 patch kind（含 Finalizer）为零；Shutdown 后再次核对。Safety 精确保留 3 个 prefix。
   计数读取失败必须失败，不当作零残留；不直接调 prefix 冒充安装，不以 Shutdown 结果转授 Terminal。
   这些是载体验收条件，不是真热卸载或本轮实机通过承诺。

**诚实边界**: 第 3 项只证明"同名多程序集隔离"; 它不是真正的卸载或热替换验证.
`Assembly.Load(byte[])` 的程序集无法从默认 load context 卸载, 因此副本会常驻,
测试只证明 bridge 停止暴露旧绑定并要求重启. 不执行第二次 `ModelDb.Init`, 以免改变引擎缓存.
若 Watcher 不是从文件加载 (Location 为空), 该项如实标记为 `not-attempted`, 不伪造通过.

## BindingLossSmokeRunner 覆盖范围

`--forms-binding-loss-terminal` / `--forms-binding-loss-shutdown` 在真实已选 Forms 局中:

1. 通过真实 1 费无伤害 `WatcherMod.WatcherCrescendo` 牌进入 Watcher Wrath, 证明 `IsAvailable` 与 Forms
   `DemonReaperStancePower` / `DemonFormPower` / `ReaperFormEffectPower` 真实存在.
2. 桥失效前 (bridge bound) 用真实 `PlayerCmd.GainEnergy` 把能量补到至少 2 (显式测试 fixture);
   随后才分别用 `Assembly.Load(byte[])` 同名 Watcher 副本触发 Terminal, 或调用生产
   `Forms.FormsCode.MainFile.Shutdown()`, 等待真实主线程 pump 确认桥不可用.
3. 桥失效后不再补能, 依次打真实 `WATCHER_STRIKE_P` 与真实 `WatcherMod.WatcherTranquility`,
   记录是否显式拒绝并给出重启理由, 以及是否出现原生 Wrath 2x 伤害 / 姿态 mutation / 能量变化.
   `PlayCardAction` 的目标参数按真实 `card.TargetType` 决定: `WatcherCrescendo` / `WatcherTranquility`
   为 `TargetType.None`, 必须传 null target (传敌方 target 会被 `IsValidTarget` 判 false, action
   Cancel 后仍可能标记 Finished, 出现 "completed 但没真正出牌" 的假阳性); `WATCHER_STRIKE_P` 为
   `TargetType.AnyEnemy`, 仍传敌方 target.
   姿态判定只取失效后仍可读的原始 owner Power 实例 FullName marker 集合 (`WatcherMod.Wrath` /
   `WatcherMod.Calm` / `WatcherMod.Divinity`), 不依赖失效的 Watcher 桥; 原始证据不可确定时
   单独记录为未知且 `safetyPassed` 保持 false.

   `nextStrike` / `stanceChangeProbe` 各自输出 `actualCardHistory`, 按同一个真实 `CardModel` 对象的
   `ReferenceEquals` 从真实 `CardPlayStarted` / `CardPlayFinished` 历史读取, 不使用固定 Strike
   reader 证明 Tranquility. 字段: `card` (友好入口), `cardTypeFullName` (真实类型),
   `cardInstanceIdentity` (非空对象身份), `observedByCardReference`, 以及
   `beforeStartedCount` / `afterStartedCount` / `beforeFinishedCount` / `afterFinishedCount`.
   两 action 被拒时四个 count 前后必须相等; 任一 started/finished 增量即 regression. 历史未知
   视为失败, 不放宽. `watcherStrikeHistory` 字段语义保持不变.

入场诊断字段: `entryBefore` / `entryAfter` 快照与 `action.targetDiagnostics`
(targetType / requestedTargetPresent / actionTargetPresent / isValidTarget; 入场阶段额外记录
canPlay / unplayableReason / preventer / canPlayTargeting). 桥失效后 `CanPlay` 不预调用, 只写
canPlayDeferred, 以免消费真实 action 的故障路径.

Typed fault 门禁: `TaskHelper.UnobservedFault` 现在保留原始 Exception 对象 (sequence / observedUtc /
exceptionType / exception 文本). 预期的 Forms 重启拒绝只有在 (1) 真实下一张牌已执行且 CompletionTask
已 settle, (2) 该 Exception 对象与 action 故障 root/wrapper 满足 reference identity (允许展开
AggregateException), (3) 明确 Forms-unavailable + restart 时, 才从 unexpected 分出到
`expectedRejections`. `unexpectedUnobservedFaults` 必须为空才通过; 不按文本吞异常, timeout/pending/
cancelled-without-fault 仍失败. 失效后判据: 能量变化按双向检测 (支付下降也算), 并核对玩家 HP/Block、
owner power marker 集合、真实 card-play history; 任一变化即 regression, `safetyPassed=false`.

JSON 固定字段: `testOnly`, `status`, `scenario`, `formsBoundBefore`, `selectedBefore`,
`bindingStateAfter`, `unavailableReason`, `before`/`after` 快照, `action`/`exception`,
`explicitRejection`, `noNativeMutation`, `regressionObserved`, `safetyPassed`.
诊断字段: `bridgeStanceAfterStrike` / `bridgeStanceAfterProbe` (失效后仅作诊断, 可能是 `unknown`),
`rawStanceBeforeStrike` / `rawStanceAfterStrike` / `rawStanceBeforeProbe` / `rawStanceAfterProbe`
(原始 marker 证据), `stanceEvidenceDeterminate` / `stanceEvidenceConflict`.
退出码: 安全通过 0 / 失败 1. 超时或未执行不算通过或复现; 原生副作用出现即
`regressionObserved=true` 且安全门失败.

**诚实边界**: 同 Lifecycle 场景, `Assembly.Load(byte[])` 不是真正的卸载或热替换;
副本常驻, 只证明桥停止暴露旧绑定并要求重启进程. 本 README 描述的 typed 异常门禁、
actualCardHistory 与 safety guard 精确身份均已完成候选审修, 但尚未在实机/中央验证中验收;
不得据此声明实机通过.

## 不得为了变绿而删除的语义

迁移保留旧 test-only 载体的全部行为: Blasphemy 的即死语义, 力量费用规则,
固定种子, 真实 Watcher 牌, 真实 actions, 超时/退出/证据机制. 任何失败必须如实写入 JSON.

## 构建 (hub 执行, 本写集不构建)

```
dotnet build FormsNativeSmoke.csproj -c Release -p:FormsDllPath="<已构建 Forms.dll 绝对路径>"
```