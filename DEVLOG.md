# Forms 独立 mod - 开发日志

## 2026-10-05 - dsv41f round2: 独立项目落地 (未构建)

范围: 仅 `G:\omp works\Sts\sts2-forms` 与报告
`G:\omp works\Sts\sts2-spire1\docs\reports\forms-independent-20261005\dsv41f-round2\forms-worker.md`.

- 模型/路由: 请求文件指定 `global:deepseek-v4.1-flash`, 路由 wb2api; 仅用当前 harness 原生设施, 未再委派.
- 依据契约: `DEVELOP-forms-independent-20261005.md`, `HANDOFF-forms-current-20261005.md`,
  `build-split-audit.md`, `coupling-audit.md`.
- 新建项目骨架: `Forms.csproj`/`Forms.json`/`project.godot`/`Sts2PathDiscovery.props`/`Directory.Build.props`/
  `GlobalUsings.cs`/`NuGet.config`/`.gitignore`/`.gitattributes`/`export_presets.cfg`/`.omp/hooks/pre/backup.ts`.
- 迁移原 17 个 Forms .cs: 全部 namespace 改为 `Forms.FormsCode`; 去 Spire1 编译期引用:
  - `WatcherFormStancePower` 基类由 Spire1 `StancePower` 换成自有 `FormsStancePower`.
  - `FormStanceMode` 不再 `using Spire1...Powers`; 原生姿态类型改按 FullName 字符串识别.
  - `FormStanceCmd` 不再转发 Spire1 `StanceCmd`, 只保留形态入口.
  - `FormStanceWatcherBridge` 不再调 Spire1 `StanceCmd.Dispatch`; 改经纯反射 `Spire1StanceNotification`.
  - `RemoveLegacyInternalStances` 不再 `OfType<StancePower>`, 改按 Spire1 类型 FullName 过滤.
- 10 个类型补 `[CustomID("SPIRE1-*")]`; 新增 `FormsStancePower`, `MainFile`, `FormStanceModePatch`,
  `FormStanceMainMenuRetryPatch`, `Interop/FormsRuntimeEntryPoint`.
- 桥接状态机重写: Retryable/Terminal/ShuttingDown + AssemblyLoad 仅置 pending + 主线程重试入口 + Shutdown.
- 资源/本地化迁移: 6 图标 + mod_image; eng/zhs powers.json (9 键 x3) 与 modifiers.json (2 键); `res://Forms/...`.
- 原 `FormNativeSmokeRunner`/`FormNativeSmokePatch` 不迁入生产 Forms 项目 (契约 Sec 2.2/4);
  未新建任何测试 stub; 后续测试 runner 应独立项目或测试常量.
- 未构建, 未测试, 未部署, 未改共享配置, 未写 C:.
- 未验证边界见 `DEVELOP.md` 第 8 节.
## 2026-10-05 - dsv41f round3: 生命周期与构建返工 (未构建)

范围: 仅 `G:\omp works\Sts\sts2-forms` 与报告
`G:\omp works\Sts\sts2-spire1\docs\reports\forms-independent-20261005\dsv41f-round3\forms-worker.md`.

- 模型/路由: 请求文件指定 `global:deepseek-v4.1-flash`, 路由 wb2api, reasoning xhigh; 仅用当前 harness 原生设施, 未再委派, 未启动 codex exec / omp / 外部 harness.
- 中央诊断构建 `G:\omp works\.tmp\forms-independent-20261005\forms-build-r1.log` 复现 `MainFile.cs:24` CS0104 (Godot.Logger 与 MegaCrit.Sts2.Core.Logging.Logger 歧义); 已用完全限定名修复.
- `FormStanceWatcherBridge`: AssemblyLoad 订阅字段改为 `AssemblyLoadEventHandler`; 新增绑定代数 `_bindingGeneration` 与 `BindingLease`/`TryAcquireLease`/`IsLeaseCurrent`; Shutdown 先发布 `ShuttingDown` 再撤 patch; 新增 `MarkOwnerPatchesFailed`/`EnterTerminalLocked`/`CallbacksAllowed`.
- 新增有界 Godot 主线程 pump `FormStanceBridgePump` (+ `EnsurePumpForRetry`/`PumpTick`): 菜单已 ready 后的晚 AssemblyLoad 由持续且有界的主线程消费者唤醒; 每帧 O(1), 仅 AssemblyLoad 才进入有界重试突发; 无每帧 AppDomain 全扫描, 无工作线程 Godot.
- Bound 早返回消费 `_assemblyLoadPending` 并核对 Watcher 程序集实例/MVID; 不一致 -> Terminal, 要求完整重启进程; 不宣称热替换.
- `Spire1StanceNotification`: 缓存记录声明程序集与 MVID, 替换/多程序集时丢弃旧 MethodInfo 并禁用通知; Shutdown 调 `Reset()`.
- `MainFile`: 自身 Harmony patch 全成功才 `PatchesHealthy`; 部分失败回滚本 owner 并发布不可运行状态, 桥绝不发布 Bound; 显式 `Shutdown()` 覆盖自身 patches 与 ProcessExit 订阅.
- `FormStanceMode.IsSelectedAndBound`: patch 入口改用非抛异常判定, 正常非 Forms 对局保留原生行为.
- `Forms.csproj`: 删除默认自动复制目标 `CopyToModsFolderOnBuild`; 普通 build 不再可写任何游戏安装.
- 新增仓根 `.gitignore`; `DEVELOP.md` 更新生命周期/部署边界/动态替换保证层级.
- 未构建, 未测试, 未部署, 未改共享配置, 未写 C:, 未 git add/commit.
- 未验证边界见 `DEVELOP.md` 第 8 节; 真正程序集替换/热卸载仍未证明, 只能 fail closed + 重启.

## 2026-10-05 - runtime-rework r5: 生命周期窄增量 (未构建)

范围: 仅 `G:\omp works\Sts\sts2-forms` 与报告
`G:\omp works\Sts\sts2-spire1\docs\reports\forms-independent-20261005\runtime-rework-r5\forms-worker.md`.

- 模型/路由: 请求文件指定 `global:deepseek-v4.1-flash`, 路由 wb2api, reasoning xhigh; 仅用当前 harness 原生设施, 未再委派, 未启动 codex exec / omp / 其它 harness.
- 产品唯一改动文件: `mod/FormsCode/FormStanceWatcherBridge.cs`. `FormStanceBridgePump.cs` 与 `MainFile.cs` 本批未改.
- S-03: `TryBindOnMainThreadEntry` 的 Bound 早返回不再无条件 `return true`; 无 pending 时 O(1) 返回, 有 pending 时委托 `TryBind()` 走同一身份核对路径; 绑定成功不再 `StopPumpLocked()`, 改为 `StartPumpLocked()` 保留 O(1) 主线程消费者.
- S-03: pending 未消费时 `IsAvailable`/`CallbacksAllowed`/`TryAcquireLease`/`IsLeaseCurrent` 一律 fail closed, 旧 native delegate 不再被继续使用; 进入 Installing 时清 pending.
- S-04: 安装 catch 的 Terminal 分支统一走 `EnterTerminalLocked`; 仅 Retryable 保留 AssemblyLoad 订阅.
- S-05: `EnterTerminalLocked` 退订 AssemblyLoad、清 pending/pump 预算/native refs, 并调用 `Spire1StanceNotification.Reset()`; `MarkOwnerPatchesFailed` 复用同一路径.
- S-06: `AfterMarkerRemoved` 在 `await original` 前捕获 `BindingLease`, await 后及每轮 `PowerCmd.Remove` 前核对代数; 关闭后无副作用返回.
- S-07: pending 读改 `Volatile.Read`, 写用 `Volatile.Write`; `OnAssemblyLoad` 仍只做 Volatile 通知与 epoch 自增, 不触 Godot/Harmony.
- 主线程边界: `StopPumpLocked` 无节点时不触 Godot; 有节点时只在创建 pump 的托管线程执行 `IsInstanceValid`/`QueueFree`, 其它线程仅置 `_pumpStopRequested` 由后续主线程帧释放. 本机源码确认 `ModelDb.Init` 经 `NGame.GameStartup` -> `OneTimeInitialization.ExecuteEssential` 在主线程执行; `ProcessExit` 无主线程保证, 故不直接 QueueFree.
- Retryable 慢节奏单次重试 (`PumpIdleRearmFrames`) 覆盖延迟可用的 ModelDb marker; 不把一次 Ready 当持续唤醒保证.
- `DEVELOP.md` 第 5/5.1 节更新 pump 存活期、pending fail-closed、Terminal 统一清理、await 代数核对、主线程边界, 并明确真替换需 fail closed + 重启, 不宣称热替换.
- 未构建, 未测试, 未部署, 未改共享配置, 未写 C:, 未 git add/commit.
- 未验证边界见 `DEVELOP.md` 第 8 节.
## 2026-10-05 - 主会话中央验收进度锚点 (2026-10-05T07:55:30.0165160+08:00)

- r5 Forms实现与同批监督原生完成, 静态SUPERVISION_PASS. worker报告错误摘要已保留并勘误, 实际FormStanceWatcherBridge.cs=140A85DD310D74C284E01E73B73E89D3C0CEF71F920193CAD9308E442126AAB0, 冻结快照逐字节相等. 不使用6813383A开头的报告摘要作验收身份.
- r5 Forms真实Release中央构建ExitCode=0, 权威forms-build-r5.log为1 warning/0 errors, 警告CS1998位于DemonFormPower.cs:214. 输出只在G:\omp works\.tmp\forms-independent-20261005\forms-build-r5.
- Forms新DLL SHA256 E5E61A9AEFD222E39ECE2FD8E148F18942D0AF713385FB7ABBFA2095C442E8F3; PCK DD8794346A6820DB278499DE45A35058F48F0194AA6FFF2DEFC28254C6056A74. 中央forms-independent-r5-gates.json确认无Spire1/Watcher AssemblyRef, 无生产smoke类型, 10个旧CustomID精确集合相等, manifest仅BaseLib, Godot4.5.1 v3 PCK18项/MD5/本地化源字节匹配.
- r4中间5场独占无窗口启动均Passed/exit0/共享config不变, 只覆盖r4中间字节与启动. 不作为r5玩法/重加载验收.
- Spire1 r5监督NEEDS_REWORK: 内容不可用分支漏装raw旧修正guard及残留一行误导注释. 主会话选择修复早装独立安全面, r8同批实现/监督正在做, 不是仅写文档豁免.
- 独立原生test-only载体r6源码静态监督PASS, 但中央编译真实失败6errors/5warnings, 两处Harmony.GetPatchInfo返回类型误用(Patches被写成PatchInfo). 不称test carrier可运行. r7同批实现/监督正在窄修这两个声明并实现真实引擎反序列化保护探针. 两测试工程不进入生产DLL/朋友包.
- 当前子代理仅Codex原生global:deepseek-v4.1-flash/xhigh; 已收割会话元数据provider gateway, 工具模型目录声明wb2api, 未暴露的更细路由Unknown. 所查SubagentSpawnToolCalls=0. 新活跃r7/r8实际元数据待下一收割, 最大并发4, 禁止再委派/其它harness/模型/fallback.
- 中央结构验证器首次调用继承旧LASTEXITCODE导致控制器误报, 已改显式exit0并重新执行通过; 保留真实Passed字段与重新输出, 不把该控制器问题算mod缺陷. Smoke报告解析器历史正例Passed=true/缺报告负例Passed=false, 只验证解析器, 不是新游戏验收.
- 独占客户端G:\omp works\.tmp\forms-independent-20261005\native-client-20261005-01仅headless/新APPDATA/GSE/TEMP, 未沿用过期前台授权. 不写Steam/共享mod_configs/C:/canonicalRelease/Workshop/另一发布会话脚本. 未上传/发布Workshop.
- 待验收: 新字节独立三姿态效果, 同名多程序集fail-closed和重复初始化/关闭, 实际Harmony raw修正解析保护, Spire1新DLL/PCK+交叉启动. 可见UI/完整长战斗/跨进程旧档/多人/真正热卸载/性能均未通过.
## 2026-10-05 接续中央锚点 2026-10-05T08:28:06.3120143+08:00

- r5独立首回合效果与生命周期实机已收割, 当前r5+r8交叉启动8/8 passed且共享配置不变. 细证据与进行中面见 G:\omp works\Sts\sts2-spire1\docs\reports\forms-independent-20261005\central-progress-20261005.md.
- r10源码确认战中绑定丢失后静默回落的P0缺口, 正先做原生复现. 不以已通过的菜单生命周期检查替代此面. 独立Beta未生成, 重加载安全未验收.
- r9SaveGuard真实编译剩2errors, r12Task等待窄修已过worker原生门禁待监督. raw反序列化实机仍未知. 子代理只global:deepseek-v4.1-flash/xhigh/实际provider gateway, 细wb2api子路由Unknown, 并发不超4, 无再委派.

## 2026-10-05 中央raw存档修正解析验证 2026-10-05T09:09:07.9945653+08:00

- SaveGuardSmoke r12修复经原生worker completed门禁与SUPERVISION_PASS后, 真实中央构建0 warnings/0 errors/exit0, 独立载体无Forms/Spire1/Watcher AssemblyRef, manifest仅BaseLib.
- 新字节r5Forms+r8Spire1实际3场反序列化烟测全部passed/exit0/无窗口/共享配置hash不变: g1缺Forms, g2缺Watcher, g3全组合. 每场真实调用ModifierModel.FromSerializable并覆盖owner命中/精确旧Form修正/vanilla正常往返/其它未知modifier仍Deprecated, 四项checks均passed, finalPassed=true. 证据 G:\omp works\.tmp\forms-independent-20261005\native-r5-r8-saveguard-r12. 不当作真实完整存档跨进程读档验收.
- 中央r13控制器已真实收割SUPERVISION_PASS, 16个saveguard解析器夹具和12个绑定loss解析器夹具全部与期望匹配, 只是合成解析器检查. 新脚本SHA256 38E6157B8F2A279A13CC47F4DE2D90C0CAF415CD1F7179824E126843717572C0. 夹具由主会话生成, 不是子代理越写白名单.
- r14原生绑定loss载体中央compile-only 6warnings/0errors/exit0, 源码26CBCBC1D32855F197DDD2ABE3297F1FC98C55F5C72F0D64A090A134582C2500, 静态监督仍待收割. 尚未产生战中失效实机复现, 不称P0已经关闭.

## 2026-10-05 09:35 接续收割

- 已读HANDOFF和本轮增量报告; 生产Forms仍r5, 拆分Spire1仍r8; 三姿态独立/同挂首回合, 8场启动, 3场raw反序列化已有真实证据, 不是完整读档或战中关闭验收.
- r14监督已真实完成并收割SUPERVISION_NEEDS_REWORK. R14-01失效桥CurrentKind导致unknown被当成姿态变化, 恒回归且安全门不可达; R14-02README失效后补3与实际失效前补2漂移. 不用此载体作安全结论. 已关闭旧监督01a1096f-5c33-79f3-bf0b-2b82515cf003.
- r16同批窄修测试原始native marker证据与README, 生产代码不变. 之后必须先用r5真实负例, 再实施持续保护. 本轮仅Codex原生global:deepseek-v4.1-flash/wb2api/xhigh, 并发不超4, 不再委派或fallback. 实际模型/路由待安全元数据核对.
- 所有旧工具游戏会话已收割, 无沿用前台授权. 仅现有独占G:headless隔离客户端; 不写Steam/共享mod_configs/C:/canonical Release/Workshop/另一发布会话脚本. 独立新Beta尚未生成.
## 2026-10-05 09:55 r16与控制器断点

- r16测试原始marker窄修已真实wait completed, 同批监督SUPERVISION_PASS. BindingLossSmokeRunner.cs=BF461E204E0B088CDECDD122C31E353C3B98CB2884C9F1BD8C73DACE5A176A40, README=4C5994A7CCC1F67173E0513D5FD25509FE813655F29AA2756F216B3024AA8E6A. 已不把失效桥unknown当姿态变化, 不确定/冲突不能让安全门通过.
- 中央r16测试构建6 warnings/0 errors/exit0, 生产r5字节未变. Test carrier DLL=6A2481E8028E7985BB916578F305500BA03BE3D1659E3F8E97127B8B0A4C0737, 无Spire1/Watcher AssemblyRef. 编译证据不是绑定丢失实机证据.
- 启动r5 terminal负例时r13控制器在进程Start之前因PowerShell自动只读变量$Error赋值失败, exit1. 无游戏进程启动, 不能称mod运行失败. 挂载证据安全移动到native-r5-bindingloss-terminal-r16/staging-retained-controller-prelaunch-failure, 故障记录controller-failure.json. r20同批只新建控制器窄修, 原r13保留.
- r16监督另确认TaskHelper.RunSafely对GameAction异常仍发布UnobservedFault, 当前runner会把将来的预期重启拒绝也判失败. 这是待补的测试关联面, 未实机验证, 不为变绿吞掉其它fault.
- r17当前live/teardown只读研究完成并已收割. 不使用CombatState.IsLiveCombat恒true或单独IsEnding判live. 持续保护契约已写入DEVELOP. r18同批只研究等待BASELINE_CONFIRMED, 还未获r5真实负例门禁, 不准提前改生产.
- 所查原生会话实际模型global:deepseek-v4.1-flash, effort xhigh, provider gateway; 工具目录声明wb2api, 更细子路由未暴露记Unknown. 并发最多4, 禁止子代理再委派/其它harness/模型回退.
## 2026-10-05 10:19 已选局真实Shutdown负例与新增战中pump疑点

- r19 fixture-only真实wait/同批监督FIXTURE_SUPERVISION_PASS. 修正None牌应传null、Cancel可能被finally覆盖Finished的假完成; 生产r5不变. fixture carrier中央构建6warnings/0errors/exit0, DLL0710D848CB53DA4E176A326ACA91E2D1197A85B7214744FD14DE19E6B6EB32BD; 新构建明确IntermediateOutputPath, 避免Godot SDK把obj重新写repo忽略目录.
- r5 Shutdown真实负例已确认: 2026-10-05 10:14:57至10:15:23, 已选Forms局真实Crescendo进入Wrath与三个carrier/effects成立后, 调MainFile.Shutdown, 实际Strike仍完成且支付1能量(2->1)/造成14伤害, Tranquility随后原生切Calm; regressionObserved=true且safetyPassed=false. 无窗口, 日志排空, 共享config不变. r5-shutdown-baseline-confirmed.json记录冻结生产/载体hash与原始JSON. 此证明允许r18生产保护实现, 不是安全通过.
- terminal同载体2026-10-05 10:14:03至10:14:57真实进入Wrath成功, 但复制Watcher后的UnavailableReason仍空且未到identity changed收敛, 尚未执行两个失效后probe, 故不可称terminal负例已复现. pending可使IsAvailable=false但状态消费者未收敛的疑点待查. 不直接在测试中调用TryBind掩盖生产pump问题.
- 生产pump确实挂SceneTree.Root, 不是菜单子节点; 默认ProcessMode继承导致暂停树中不运行的可能性待查真实暂停属性与权威API. 持续消费必须覆盖战中/暂停, 仍保持每帧O(1)/主线程/有界扫描. Shutdown也须保留非空重启理由而非上次Bound的空reason. 这些新增源证据与运行边界将由r18同批实现/监督覆盖, 不自行宣称因果已验证.
- r19第二阶段开始严格typed fault与action实际异常reference identity关联, 保留raw证据; expected拒绝不可按字符串吞掉其它fault, 能量支付下降也不能忽略. Lifecycle需证明故意驻留安全owner, 两旧owner清0. 此面尚未代码/实机验收.
## 2026-10-05T10:41:36.0460211+08:00 本轮接续中央收割

- 原生multi_agent_v1.wait_agent已返回r18实现者01a109c2-512b-7803-a873-dae6b8bbf773与r19第二阶段实现者01a109cb-2810-7463-b8c0-eccd6b48ff4f均completed, 非超时. 精确源hash已写各phase2-gate-notice.json, 同批监督已收到门禁. 两实现者已关闭释放并发位, 非监督通过.
- r18中央诊断Release编译1 warning/0 errors/exit0, 源码7文件构建前后hash不变, 显式4项输出/obj属性全部G:隔离. forms-independent-r18-gates.json结构通过: DLL15960D604D95E19502AFF9F12D18259A9EE6DEF287CFC70E67F1EA058B129BF9, PCK仍DD8794346A6820DB278499DE45A35058F48F0194AA6FFF2DEFC28254C6056A74, 无Spire1/Watcher硬引用, 10旧CustomID精确相等, 无生产smoke类型, 18PCK项MD5及源本地化字节匹配. 尚未部署或实机, 待监督.
- r19第二阶段载体中央诊断编译真实失败6 warnings/2 errors. 权威日志native-smoke-build-r19-final.log: BindingLossSmokeRunner.cs:789 CS0103 GameActionState未解析, :849 CS1739构造命名参数大小写不匹配. 不使用旧载体字节冒充新载体验收.
- r22新控制器窄解析修复同批派发. 实现01a109ed-ebd7-7df2-812b-28c22e7b4d8e, 监督01a109ee-0ea7-78a0-8d28-6f9e4bd88d74. 只新增run-isolated-smoke-r22.ps1, 原r20保留; raw异常必须保留并严格匹配action/expected/unexpected证明, 不能仍以raw数量为零拒绝所有预期重启异常. Lifecycle解析须检查故意驻留Safety owner的精确目标/prefix身份. 新指定global:deepseek-v4.1-flash/wb2api/xhigh, 当前最多4, 实際route待元数据核对.
- 未改变r5真实Shutdown负例结论; 新独立Beta尚未生成. 无窗口独占隔离/不写Steam/共享配置/C:/canonical/Workshop边界不变.
## 2026-10-05T10:53:43.4415961+08:00 r18生产静态与正常玩法中央验收

- r18同批监督已由主hub真实multi_agent_v1.wait_agent收割completed/SUPERVISION_PASS. 监督只证明静态面; 3项非阻塞备注为DebugOnlyGetState当前身份判据, 失效局UI反复CanPlay异常的交互成本未知, 外部破坏Safety proof后再次安装的Harmony去重未知. 这些不写成已实机通过.
- Release中央构建1 warning/0 errors/exit0, 7源文件构建前后hash一致. r18独立结构门禁Passed=true; Forms.dll SHA256=15960D604D95E19502AFF9F12D18259A9EE6DEF287CFC70E67F1EA058B129BF9, Forms.pck=DD8794346A6820DB278499DE45A35058F48F0194AA6FFF2DEFC28254C6056A74. 无Spire1/Watcher AssemblyRef, 无生产smoke类型, 精确10旧CustomID, 18PCK项与源本地化字节一致.
- 新r18生产字节与已冻结且监督通过的r19第一阶段fixture字节真实独立/同挂2场效果验证全部Passed=true/exit0, 三姿态首回合各完成marker/carrier/effects与真实出牌闭环. 独立窗口2026-10-05T10:50:26+08:00至10:51:07, 同挂至10:51:49. WindowObserved=false, LogsDrained=true, SharedConfigUnchanged=true, 无未知错误. 证据G:\omp works\.tmp\forms-independent-20261005\native-r18-effects-r19-fixture\matrix-summary.json. 这不验证新typed-fault载体或Terminal/Shutdown拒绝; 不以第一阶段旧fixture冒充第二阶段新测试代码验收.
- 持续保护已实现: modifier原生支付前/伤害前/amount前/回合边界门, 独立进程驻留Forms.FormStanceSafety的PowerCmd.Remove prefix, 仅当前live且已选Forms不可用时拒绝, teardown和非Forms局放行; shutdown理由非空; pump Always覆盖paused tree的设计. Terminal实机收敛和这些失效拒绝仍待新载体编译/监督后复测.
- 新载体phase3正补编译窄修/双实际action proof/final raw分类. r21核心Remove/Damage/amount与非Forms控制探针同批实施, worker=01a109f7-d41f-7a93-822f-53fee6f9f8bd, supervisor=01a109f7-f801-7720-8a52-87766c35f2d2. r22控制器窄解析仍实施. 当前最多4原生DS/xhigh代理, 无其它模型授权. 安全元数据round18-to22-routes.json模型均指定global:deepseek-v4.1-flash/effort xhigh/provider gateway; 更细wb2api子路由Unknown. r22监督曾3次peer状态调用已纠偏停止, 不作为门禁; 未提前审代码, 未发现spawn或其它harness.
- Beta未生成/交付, 不上传Workshop. UI/完整长战斗/跨进程读档/多人/真正热替换/性能仍未知. 本轮无窗口独占客户端, 不沿用2026-10-03前台授权, 不写Steam/共享配置/C:/canonical Release/Workshop/另一发布会话脚本.