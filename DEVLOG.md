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
## 2026-10-05T11:38:37.7726081+08:00 实际模型元数据纠错与隔离
- 上一条round19-phase4-to23-routes.json核验使用不共享读取导致三个活动session读取失败, 得到空模型数组; 不能把空数组/计数0当模型或无越界证明. 下述更正替代上一段六会话均DS的错误记录.
- 用只读FileShare.ReadWrite读取安全turn_context及时间后, route-context-diagnostic-20261005.json确认多个后续轮次实际ovoapi:6.1sol/max. r19实现从10:47:46+08:00后续阶段, r19监督11:11:15及11:32:06, r23实现11:11:15, r23监督11:29:56均不是用户指定DS. r21监督11:11:15也错误. 原spawn曾正确不能证明send/resume后的每轮仍正确.
- 已关闭全部相关活动代理, 当前0并发. 受影响候选保留G: model-route-quarantine-1137快照, 不reset源码, 不丢落盘. 原阶段监督与受影响实现不作交付证据. r23中央夹具实际55项匹配是本地机械输出, 不足以重新赋予错误路由产物有效身份.
- 主会话误将旧route快照当本阶段证据, 现明确撤回该模型宣称. 重新显式指定DS的新原生会话必须逐轮安全metadata验证, 不改配置/路由/回退. 先做无生产代码的原生固定模型预检; 若不能保持指定模型, 停滞开发并留断点.

## 2026-10-05T12:23:32.0329319+08:00 接续收割与跨动作异常归属返工
- 主hub真实native wait收割r24监督completed/SUPERVISION_PASS与r25监督completed/NEEDS_REWORK, 非超时; 两会话已close. r24冻结hash E3C93A5FDD15C1D59AE97A0D3091CD0D5E4160AAF5BD2F89599A596F7344B2C1, 中央64项JSON正反例均匹配. 此为解析/静态证据, 不是失效实机通过.
- r25 P1: 场景及final fault门把两个合法action root的leaf取并集, 可吞跨action组合. 旧38项纯helper夹具没有多approvedRoots面, 上条compound通过不覆盖此面. 中央新14项真实编译multi-root helper夹具复现其中3项期望false实际true; 原始证据 G:\omp works\.tmp\forms-independent-20261005\r25-approved-roots-baseline-r27.json. 这是隔离反例, 非游戏实机; r25整体不可接受, 不启动失效验收冒充通过.
- 新同批r27只修测试FormNativeSmokeRunner.cs单root归属: 实现01a10a4c-2e1b-7723-bead-c370c0899e83, 监督01a10a4c-4de7-7980-9f5f-1ef848fe7222. 唯一报告与请求在fault-single-root-r27; 监督须hub真正wait实现completed后开始. 生产r18代码/字节未改.
- r26全载体中央构建已收割6 warnings/0 errors/exit0, 7项目源hash不变; 编译并不等于核心guard验收. r26监督在门禁后超过10分钟仍只有WAITING_GATE未增量报告, 已发2分钟限时落盘结束通知; 未收尾/未检查面不可当PASS.
- 当前三会话各轮实际global:deepseek-v4.1-flash/xhigh, provider gateway; catalog wb2api, finer route Unknown, 无spawn/同行harness, 证据agent-route-r27-start.json. 并发3且上限4. 不沿用过期前台授权, 仅G:独占headless客户端. 不写Steam/共享配置/C:/canonical Release/Workshop/另一发布会话脚本. Beta仍未生成.
## 2026-10-05T12:30:55.3495520+08:00 r27中央验收与r26收尾返工
- r27同批监督已真实native wait completed/SUPERVISION_PASS并close; 原实现已close. r27-only中央构建6 warnings/0 errors/exit0, 新source hash 5A00ACB99846CDD8DFEF8D690B4F200C5367A3C028ADD6C98CED3E55C5BAF0EA, 排除RuntimeSafety. 真实编译纯helper38项既有检查和14项多root检查全部匹配; 原3负例均拒绝. 证据r27-compiled-fault-identity.json/r27-compiled-approved-roots.json, 不称实机.
- r18生产字节仍未改, 已启动独占headless Shutdown复测native-r18-shutdown-r27, 工具会话52932尚待收割. 未提前宣称pass.
- r26补静态监督真实wait completed/NEEDS_REWORK并close. ValueProp/ownerCounts面PASS, 唯一已确认P1为post-quit latefault不改exitCode与最终写失败后的实际退出码/预退出报告一致性. 新同批r29仅修runtime test收尾及其文档, 不修生产. 另要求保留全raw fault避免final截断覆盖scenario. 此额外面是控制流风险待中央负例, 不伪称实机复现.
- r28同批新增两runtime模式控制器正在实现, 只新增G:隔离脚本, 旧r24与5模式不动. 当前2会话, 加r29配对后最多4. 所有新/续轮metadata继续核对DS/xhigh/provider gateway; catalog wb2api/finer Unknown. 未生成Beta, 不动Steam/共享配置/C:/canonical/Workshop.
## 2026-10-05T12:36:39.4924578+08:00 r27真实Shutdown通过与Terminal未收敛反例
- 真实Shutdown窗口12:28:57至12:29:21, 已选Wrath局两真实CardModel动作executed/settled且各独立explicitFormsRestart, actualCardHistory前后相等, 无能量/HP/block/power/rawMarker mutation. r24严格最终门passed/exit0, 无窗口/timeout, logsdrained/config unchanged, production仍r18. 证据native-r18-shutdown-r27/b2-shutdown. 不能推广到Terminal/coreguards.
- Terminal窗口12:32:27至12:33:20, 重复Watcher后仍pending40秒, 未达到Terminal, 两probe未执行, exit1/safetyPassedfalse. 且UI NEndTurnButton.HasPlayableCard链额外Forms不可用fault未与action关联, 保守失败. 证据native-r18-terminal-r27/b1-terminal. 生产Always node设定不等于真正运行; 未证明根因. 下个lifecycle因前场失败还未启动.
- 已为r30生产消费者窄修写入真实baseline契约. 两WAITING_GATE监督r28/r29暂close释放并发, 其同批身份与请求保留, 等实现完成后原生resume再门禁审; 不自行另用模型. r28脚本/r29test继续并行, r30生产2文件写集分离. 四代理上限不变.
- 中央wrapper曾错误把PowerShell脚本未设置的陈旧LASTEXITCODE当route mismatch中止launch. 真实agent-route-r28-r29-start.json为AllSpecified=true/4 DS xhigh, 已按实际JSON复核, 非新模型事故; 该中止没有启动游戏. 后续route以JSON非空上下文核验.
## 2026-10-05T12:46:02.6960769+08:00 closed resume模型切换取证与停止
- r28/r29同批原监督曾正确DS/xhigh WAITING_GATE. 为释放并发暂close后native resume导致最新04:43:57Z turn_context实际ovoapi:6.1sol/max, 明确不符合用户模型约束. 当发现即关闭两监督, 其该续轮报告完全撤销交付资格. 只读候选审查保留model-route-quarantine-1245-reviews, 未接受PASS, 不改/隐藏元数据. 源码实现r28/r29此前完成与interrupt后的每个context仍DS/xhigh, 无错误模型代码写入.
- 新发现是closed resume单独行为, 不能把此前不closed的send预检正确扩大为resume保证. 后续禁止恢复closed会话, 只显式spawn指定DS/xhigh; 不改配置/收费route或fallback. 工具catalog仅声明wb2api, 细分Unknown;实际错误模型明确记录. 当前只剩r30正确DS实现/监督两个未关闭会话.
- 中央r29-all构建工具会话14933仍待收割, 生产r30尚未构建/实机. r18生命周期真实12:38:26至12:38:41passed/exit0, Safety owner exact且3快照稳定, 两旧owner0, configs不变/headless/logsdrained. 此与先前Terminal失败并列, 不能替代消费实机.
## 2026-10-05T12:56:54.1773190+08:00 r30生产与runtime恢复门禁断点
- r30实现真实native wait completed, source FormStanceWatcherBridge.cs SHA2253452C50E3688906DE4DDD035B4AEA669E6DD7DFA4AA095B74F52C4440ADA8. 同批未closed监督保持正确DS, 已收到gate. 中央Release1warning/0errors/exit0, 全源hash构建前后一致. 新Forms DLL1598FE564B8D29A3CFE5BB49CF5F9EA295EC36DC7D3CB3E8BA71DCED9B296C86, PCK字节同r18DD8794..., 结构门禁Passedtrue: 无Spire1/Watcher/Smoke引用与生产smoke类型, 10旧ID精确集合, manifest onlyBaseLib. 尚未实机/监督通过.
- r29-all测试中央构建6warnings/1error, Environment歧义CS0104:251, 不用旧测试DLL冒充. r32机械恢复请求已写等待并发, 仅精确System.Environment.Exit修复, 配全收尾delta的正确DS监督.
- 新显式r31恢复controller同批实施/监督, 原r28script只候选, 不继承错误模型报告. 主hub另提供4个源码schema疑点供独立核对, 实现者已确认before owner0断言冲突; 3commands不该套unselected, final全raw不是late-only, 新字段array应保形状等面尚待完整核对.
- 当前未关闭3会话均实际DS/xhigh, no spawn/peer/harness; 未来不resume closed. 并发上限4, 仅独占G:headless客户端. Beta未生成, Steam/共享配置/Workshop/canonical未写.

## 2026-10-05T13:30:49.9398858+08:00 r30/r32实机负例与r33/r34同批计划
- r30新字节Terminal已13:19:57-13:20:21真实收敛身份变化, 仍failed/exit1, 原因未关联UI CanPlay->ShouldPlay异常; 双probe需区分原始action与额外UI fault, 不吞掉后者. r33生产仅查询/动作边界分离, Safety owner驻留2个稳定prefix, 每target1.
- r32完整载体6warnings/0errors/源字节不变, 收尾静态监督PASS已native wait. r31最终静态PASS已wait, 其中中途P1文字未覆盖终态, 另以中央真实结果判断. 旧64解析负例正例全匹配.
- runtime-safety真实13:24:55-13:25:21failed/exit1, before全局owners14/14/1而测试错误要求0/0/1, after为0/0/1; source与parser共同漂移但非生产owner残留. r34基于此真实复现修before采样断言, 补双Playguard真实Harmony/reinit证据与final失败字段.
- 本批四个会话上限不变, r32未关闭对复用为r34实现/监督, r33新显式DS/xhigh对. 两写集分离, 所有运行/构建仍主会话集中. Beta未生成.

## 2026-10-05T14:15:19.3428504+08:00 r36 runtime-safety controller failure
- r35 production Forms bytes passed structure and Terminal real smoke. r36 controller runtime-safety real run started and exited without game window, logs drained, shared config unchanged, but controller result failed because it reported Missing evidence property command.
- Real JSON \native-r35-core-r34-r36\r1-runtime-safety\forms-runtime-safety.json proves all three commands were executed and settled, but each probe was reduced to passed/failure/stateUnchanged/markerPreserved. Source lines 397,411,424 overwrite the wrapper dictionary returned by RuntimeSafetyProbeJson. This is a test carrier evidence-shape bug, not a production behavior claim.
- Central plan: r37 delete only those three assignments, rebuild the carrier, rerun runtime-safety and runtime-unselected with r35 production bytes. Do not declare core safety complete until wrapper fields, commands, faults, cleanup, and exit status pass.
## 2026-10-05T15:46:54.5671853+08:00 r40 独立化候选与 Beta 工件落盘

本段接续旧交接中的 r15 历史快照。旧交接仍保留历史身份, 当前 Forms 独立化验收以本段及其绝对路径证据为准。

- 中央 Release 构建使用 G:\omp works\.tmp\forms-independent-20261005\forms-build-r40, dotnet build 编译器结果为 1 warning / 0 errors; 唯一警告为 DemonFormPower.cs:214 的 CS1998. 产物: Forms.dll SHA256 C3E697F6CFFAAD69AF94EF5EA6227E193C161E2F8C3B94B66E48E5FC27FAB7AC, Forms.pck SHA256 DD8794346A6820DB278499DE45A35058F48F0194AA6FFF2DEFC28254C6056A74.
- 新鲜结构门禁 G:\omp works\.tmp\forms-independent-20261005\forms-independent-r40-gates.json 为 Passed=true: 无 Spire1/Watcher AssemblyRef, manifest 仅 BaseLib, 10 个历史 SPIRE1-* CustomID 精确保留, 无生产测试 carrier 类型, PCK 18 项目录/MD5/本地化源字节通过. r40 PCK 与已验证 r18 PCK 字节相同, 但 DLL 是 r40 新字节, 不复用旧 DLL 证据.
- r40 当前字节隔离运行全部通过: G:\omp works\.tmp\forms-independent-20261005\native-r40-effects-r40 的 Forms 独立与 Forms+Spire1 两场均 Passed=true; G:\omp works\.tmp\forms-independent-20261005\native-r40-lifecycle-r40, G:\omp works\.tmp\forms-independent-20261005\native-r40-runtime-safety-r40, G:\omp works\.tmp\forms-independent-20261005\native-r40-unselected-r40, G:\omp works\.tmp\forms-independent-20261005\native-r40-shutdown-r40, G:\omp works\.tmp\forms-independent-20261005\native-r40-terminal-r40 均 Passed=true, ExitCode=0, 无窗口, 日志排空, shared config 未变化. 证据根为 G:\omp works\.tmp\forms-independent-20261005\ 下对应目录.
- r40 交叉启动矩阵 G:\omp works\.tmp\forms-independent-20261005\native-r40-r8-startup-matrix-r40 为 8/8 Passed=true: Forms 独立, Spire1 独立, Forms+Spire1, 缺 Watcher, 缺 BaseLib 以及组合均按契约正常拒绝或初始化. 这是启动证据, 不等于 UI/长战斗/存档/多人验收.
- Beta 已生成在 G:\omp works\.tmp\forms-independent-20261005\Forms-Beta-20261005-r40.zip, zip SHA256 187BAE55A0B8F7E31E0C9FE5775CDBBA45EA65364AE70E57FCAC0B59E116228B, sidecar 为同目录 .zip.sha256. 包内严格只有 Forms.dll, Forms.pck, Forms.json; 无 Spire1, 测试 carrier, PDB 或 deps. 三个成员与 r40 payload 逐字节一致. 机器可读证据: G:\omp works\.tmp\forms-independent-20261005\Forms-Beta-20261005-r40-evidence.json; 独立工件审查: G:\omp works\.tmp\forms-independent-20261005\agent-reports\beta-review-r40.md.
- Beta 的运行时前置语义: manifest 只硬依赖 `BaseLib >= 3.4.5`; Watcher 不在 dependencies, 只通过反射桥运行时可选. 缺 Watcher 时 Forms 自己不阻塞其它 mod, 但形态 modifier 不提供.
- 本段没有写 Steam 安装, shared `mod_configs`, canonical Release 或 Workshop, 没有启动/停止用户游戏. 当前仍未验证可见 UI, 手动入口, 完整长战斗, 跨进程读档, 重连, 多人, 性能, 平衡与真实程序集热替换.
## 2026-10-05T15:52:09.557684+08:00 当前批只读审查代理路由取证

- 当前批 4 个原生 Codex 子代理的真实 `turn_context` 均为 `global:deepseek-v4.1-flash` / `xhigh`, `model_provider=gateway`, `thread_source=subagent`, `multi_agent_version=v1`, `spawn depth=1`.
- 4 个 JSONL 中记录的函数调用只有 `exec_command`, `write_stdin` 和 1 次 `js` 工具调用; 未记录 `spawn_agent`, `create_thread`, `fork_thread`, `send_message_to_thread`, `handoff_thread` 或其它子代理/其它 harness 调用.
- 用户请求中的细路由为 wb2api, 但安全 JSONL 元数据没有暴露 wb2api 字段; 因此本轮精确子路由按规则记为 Unknown, 不从请求文本冒充实际 provider. 证据: G:\omp works\.tmp\forms-independent-20261005\agent-route-r40-current.json.

## 2026-10-06 r40 实机烟测(主会话)
- 部署 r40 到 E:\Slay the Spire 2\mods\Forms(hash 与 r40 一致)。
- 与 Spire1 1.2.3 同装:启动失败 DuplicateModelException POWER.SPIRE1-CELESTIAL_FORM_POWER(Spire1 与 Forms 重复注册 10 个保留 CustomID)。隔离回归未覆盖“Forms+已安装旧版 Spire1 含 Forms”组合。
- 移走 Spire1 后可启动;日志 ERROR: FormStanceWatcherBridge.StartPumpLocked AddChild 父节点 busy(有延迟回退路径,需确认是否仍算错误)。
- 未完成:三形态入口/图标/tooltip/首回合未手测;截图 .tmp\forms-next-20261006\shots\01-menu.png 未经视觉核对。
- 事故:BaseLib 启动时重写共享 mod_configs\Spire1.cfg、IntentGraph2.cfg(11:11/11:12),事前未备份。
- 测试副本已复原:Spire1 放回,Forms 移至 .tmp\forms-next-20261006\disabled-mods。
- 子代理:当前会话无原生子代理工具,未派发。

## 2026-10-06 r41 断点(主会话,12:15)
- 路由: Codex 原生 multi_agent_v1, global:deepseek-v4.1-flash, 开发 xhigh / 审核 max。
- 开发完成(未审核、未提交): CS1998(DemonFormPower.cs, Kepler)、pump 延迟挂载(FormStanceWatcherBridge.cs, Meitner)、Spire1 共存 fail-closed(新 FormSpire1CoexistenceGuard.cs + MainFile.cs + bridge 短路, Einstein)。报告 .tmp\forms-r41\agent-reports\*-dev.md。
- 当前整体构建 0 警告 0 错误(.tmp\forms-r41\build)。
- 审核: pump 审核 Volta 已派发但无报告落盘; coexist 审核派发连续失败(spawn_agent/wait_agent 返回 unsupported call)。按用户指令 deepseek 不可用即停。
- 下一步: coexist/pump 审核(max) -> opus5.5 验收(先核实路由) -> 实机: Forms+Spire1 1.2.3 同装启动、pump 无 ERROR、三形态 UI -> r41 Beta。共享 mod_configs 需先备份(上次 BaseLib 重写 Spire1.cfg/IntentGraph2.cfg 事故)。

## 2026-10-07 r41 实机启动(主会话)
- pump 审核(Volta, dsv4.1f max): 通过, 3 条 P3 非阻断, 报告 .tmp\forms-r41\agent-reports\pump-review.md。
- coexist 审核: spawn_agent 仍 unsupported, 未审。
- 实机 E: (r41 dll): Forms+Spire1 1.2.3 同装 -> Forms fail-closed 警告, 移除 10 重复模型, 无 DuplicateModelException, 游戏启动。注意: Spire1 自带 Forms 仍打 "Spire1 Forms: Watcher bridge bound"(Spire1 内置版本接管)。
- Forms 单装: Watcher bridge bound, 日志无 busy。
- 环境已复原: Spire1 放回, Forms 移至 .tmp\forms-r41\disabled, mod_configs 已从备份恢复并哈希比对一致。
- 未做: 三形态 UI 手测、opus5.5 验收、提交。

## 2026-10-07 r41 收口
- coexist 首审 需返工(P2-1 Failed Spire1 误判) -> 返工(Euler) -> 复审(Jason, dsv4.1f max) 通过, 残留 P3-A..E 见 .tmp\forms-r41\agent-reports\coexist-review2.md。P3-A: 部分碰撞时 Forms 余下类型注册但桥关闭, 属未来场景, 取舍: 接受并登记。
- 实机 E: 同装 Spire1 1.2.3: 识别 10 碰撞 ID, 过滤警告只打一次, 无 DuplicateModelException; Forms 单装前次已证 bridge bound 无 busy。
- 验收: opus 4.8 子代理空返回、用户告知不可用, 改为只用 deepseek, 本轮无独立验收。
- 构建 0 警告 0 错误。三形态可见 UI 仍未手测。

## 2026-10-26 静态复核: 9c3550d 补记、生命周期白名单收敛、实机清单

只读静态工作: 本段没有构建、没有启动游戏、没有部署、没有 git commit/push. 写集只有本仓
`mod/FormsCode/FormStanceWatcherBridge.cs`、`DEVELOP.md`、`DEVLOG.md`.

### 9c3550d 补记 (2026-10-19 提交, 此前 DEVLOG 无对应段落)

- 范围: 仅 `mod/FormsCode/FormStanceWatcherBridge.cs`, +22/-7. 所有改动都在"确定性失败是否收敛到 `Terminal`"这一面.
- 逐点:
  1. `RequireMarker` 由 `assembly.GetType(name, throwOnError: true)` 改为 `false` + 空则抛 `WatcherContractException`
     (原缺失 marker 以 `TypeLoadException` 逃逸). 同批 `WatcherCombatHelper` 查找同样改 `throwOnError: false`.
  2. `ModelDb.Contains` 缺模型由 `InvalidOperationException` 改 `WatcherContractException`.
  3. `Hook()` 自身 patch 方法缺失由 `MissingMethodException` 改 `WatcherContractException`; `PowerCmd.Remove` getter 同样.
  4. `new Harmony(HarmonyId)` 移入安装 try; 回滚改 `harmony?.Unpatch(...)` (构造本身抛出时未打任何补丁).
- 提交时的根因判断: 原 `TryBind` 只把 `WatcherContractException` 判为 terminal, 于是上述 framework 异常每 120 帧永久
  重试, 且 `EnterTerminalLocked` (含 `Spire1StanceNotification.Reset()`) 永不执行; 第 4 点则会更糟 - 异常发生在 try
  之外, `_state` 被钉在 `Installing`, 而 `Installing` 在状态机里没有出边 (TryBind/TryBindOnMainThreadEntry 都早返回,
  PumpTick 的"既非 Retryable 也非 Bound"分支会停 pump), 桥永久既非 Bound 也非 Terminal, `UnavailableReason` 可能仍是空串.
- 对照 `DEVELOP.md` §5 逐条核对结论: 上述四点方向正确且与契约一致 (确定性签名不兼容 -> Terminal; 不允许半挂补丁重试;
  Terminal 统一清理). 但契约本身还有两处与现实不符/未覆盖, 见下节修改 1 与 6.

### 本轮修改 (仅为修契约违反, 未新增功能)

1. **分类改为白名单** (`TryBind`): 新增 `WatcherRetryableException`, 只有 "Watcher assembly not loaded yet" 用它;
   `bool terminal = error is not WatcherRetryableException`. 原因: 9c3550d 之后仍有同类漏洞 - 安装 try 内还会以
   framework 异常形式抛出确定性失败: `Harmony.Patch` 的 `HarmonyException`, `PatchProcessor.GetOriginalInstructions`,
   `FormStanceInstructionLookup.IndexOfReference` ("Validated IL instruction disappeared"), 以及
   `typeof(PowerModel).GetProperty(...)!` 这类 null-forgiving 引擎查找. 黑名单分类让它们继续永久重试.
2. `FormStanceInstructionLookup.IndexOfReference` 改抛 `FormStanceWatcherBridge.WatcherContractException`
   (为此把该类型由 private 提到 internal); 语义上它就是"预检 IL 与 transpiler 输入不一致", 属契约失败.
3. 新增 `RequirePropertyGetter(Type, string)`, 替换 `ValidateDivinityEnergySite` 里两处 null-forgiving 的
   `PowerModel.Owner` / `Creature.Player` getter 查找: 缺失时给明确契约异常而不是 `NullReferenceException`.
4. `EnterCoexistenceTerminalLocked` 由只挡 `Terminal` 改为挡 `Terminal or ShuttingDown`: `ShuttingDown` 与 `Terminal`
   是两个独立汇点, Shutdown 之后落地的主线程入口不得把已发布状态改写回 Terminal (r41 复审 P3-2 已把它记为观察项).
5. `RequireMarker` 里引用 `DEVELOP.md:40-41` 的注释随分类改动同步 (旧注释会误导下一位维护者).
6. `DEVELOP.md` §5 修订: (1) "ModelDb 未就绪 -> Retryable" 删掉并给出反证 - `ModelDb.Init` 在
   `OneTimeInitialization.ExecuteEssential` (`MegaCrit.Sts2.Core.Helpers/OneTimeInitialization.cs:81`) 内执行, 调用点
   `MegaCrit.Sts2.Core.Nodes/NGame.cs:660-661`, 主菜单在其后 (`NGame.cs:710`), 因此三个绑定入口都不可能在 ModelDb
   就绪前运行, 缺模型是确定性失败; (2) 补"白名单分类"条目; (3) 慢节奏 re-arm 的理由改为"订阅建立前已发生的 Watcher 加载"
   (迟到的 ModelDb marker 不再是可重试条件); (4) 新增 §8b 登记 r41 复审 P3-A..E.

### 前段未结项 (DEVLOG:163-176 / :205 / :211) 的静态结论

- `:165` r37 计划 (删除 runtime-safety 里三处覆盖 wrapper 的赋值, 重建载体后复跑): **源码侧已闭合**.
  `tests/FormsNativeSmoke/RuntimeSafetySmokeRunner.cs:390,403,415` 现在是 `result["...Probe"] = RuntimeSafetyProbeJson(...)`,
  `RuntimeSafetyProbeJson` (:878) 返回 `command/before/evidence/after/afterPending`, `RuntimeSafetyFinalizeProbe`
  (:891) 与 `RuntimeSafetyEvaluateProbe` (:912) 在同一字典上补 `after/stateUnchanged/markerPreserved/passed`,
  不再覆盖 - r36 的 "Missing evidence property command" 形状已消除. 仍需实机复跑 (见清单 S7), 未实机前不判 PASS.
- `:176` "当前仍未验证可见 UI / 手动入口 / 完整长战斗 / 跨进程读档 / 重连 / 多人 / 性能 / 平衡 / 真实程序集热替换":
  静态只能推进"手动入口"与"图标/tooltip 接线"两项 - `CustomModifiersPostfix` 仅在 `IsAvailable` 时把
  `ModelDb.Modifier<FormStanceModifier>()` 加进自定义对局列表 (`FormStanceWatcherBridge.cs:1188`), 图标
  `res://Forms/images/powers/{calm,wrath,divinity}_power.png` 与 `big/` 由 `WatcherFormStancePower`
  (`:46-47`) 与 `FormStanceModifier:30` 接线, 文案 key 为 9 个 `SPIRE1-*` power + `SPIRE1-FORM_STANCE_MODIFIER`.
  其余各项本轮不动, 保持未知.
- `:205` / `:211` "未做: 三形态 UI 手测 / 提交": "提交" 已由 `f5120f3` (2026-10-07) 完成; "三形态可见 UI 手测" 转成
  下面 Deliverable B 的 S1-S3; "opus5.5 验收" 未发生, 保持未结 (与代码无关).

### 证据路径复查 (静态)

- `.tmp/forms-independent-20261005` (r40 全部 native 证据目录 + `Forms-Beta-20261005-r40.zip`) 在本机**已不存在**:
  直接读该目录返回 not found. 因此本文件 :170-176 的 r40 绝对路径不可再复核, 只能按历史记录引用, 不得当作当前
  或新字节证据; 也不要再引其中的 SHA256 当"当前工件".
- `.tmp/forms-r41` 仍在, 其中有 `Forms-Beta-20261007-r41.zip` (235.5KB) 与解包目录 (`Forms.dll` 134.0KB,
  `Forms.pck` 193.8KB). 它的构建时点早于 `9c3550d` (2026-10-19); 是否含该提交的修复未核验, 且明确不含本轮
  白名单修改, 所以它不是可发布候选 - 任何交付都必须用本轮新构建重出.

### Deliverable B: 实机烟测清单 (主会话执行)

前置 (每次执行都做):
- 只在测试副本上做: 首选 `G:\omp works\Sts\_runtime\sts2-test-client-B` (G: 内, 现装 Watcher 0.10.2 + BaseLib v3.4.7).
  备选 `E:\sts2smokeB`. 不用 `E:\Slay the Spire 2` (主部署副本还装着 Spire1 1.2.3 与 30+ 其它 mod) 与
  `G:\steam\steamapps\common\Slay the Spire 2` (用户游玩副本, 禁写).
- 需要的 mod: `BaseLib` (>= 3.4.5, 副本已有), `Watcher` (副本已有), `Forms` (本仓**重新构建**后部署
  `mods\Forms\{Forms.dll,Forms.pck,Forms.json}`; 本段改了 bridge, r40 旧字节不算).
- 必须先移走 `mods\Spire1` (1.2.3 内含同名 10 个 `SPIRE1-*` 模型): 移到副本根与 `mods\` 同级的 `mods_disabled\Spire1`.
  引擎只扫 `<exe 目录>\mods`、`<exe 目录>\mods_STEAMTEST` 与工坊订阅目录, 不扫 `mods_disabled/`
  (knowledge `sts2/systems/mod-loading.md` §1.1).
- shared `mod_configs` 先备份 (BaseLib 启动会重写), 结束后还原并比对哈希. 退出游戏只允许按路径过滤的
  `G:\omp works\.tmp\kill-test-game.ps1`, 禁止按镜像名 kill.
- 日志: 启动加 `--log-file "G:\omp works\.tmp\forms-live-20261026\<step>.log"` (Godot 支持 `--log-file <file>`);
  没加时的默认位置是共享 AppData `G:\appdata\C-Users-<user>\Roaming\SlayTheSpire2\logs\godot.log`, 并按启动时间轮转出
  `godot<timestamp>.log`, 用时间戳对本次运行.
- 每步基线: `release_info.json at: G:\omp works\Sts\_runtime\sts2-test-client-B` 与 `Loaded [0-9]+ mods` 必须命中,
  否则整轮结果作废 (证明跑的是哪个副本).

S1 绑定与入口 (图标/tooltip 的可达性)
- 动作: 启动到主菜单 -> 新游戏 -> 自定义对局 -> 看 modifier 列表.
- 观测: 日志 grep `Forms: Watcher bridge bound; custom-run modifier available`; 反向 grep
  `\[Forms\] fail-closed: legacy Spire1 form models are present` 必须**无**命中; 截图 modifier 列表.
- 期望/判据: 列表出现 "姿态形态" (`SPIRE1-FORM_STANCE_MODIFIER.title`, 图标 divinity_power.png), 其 tooltip 为
  zhs 文案 "仅本次自定义对局启用形态姿态. Watcher的平静对应虚空与群蛇...". 通过 = 绑定行 + 项在 + fail-closed 行不存在.
- 反向判据: 若 Watcher 在场却**没有**该 modifier 项, 或出现 `Forms: bridge retryable` /
  `Forms: bridge terminal`, S1 判失败并保留日志.

S2 平静/愤怒 (Calm/Wrath) 与图标、tooltip、首回合数值
- 动作: 选观者 + 姿态形态 modifier 开局, 进第一场战斗; 打出进入平静的牌 (原版观者 Tranquility 类), 再打出进入愤怒的
  牌 (Crescendo 类). 每个形态都悬停看一下 power. 卡名以该 mod 实际卡池为准 (pck 未解, 未静态核对).
- 观测: 两张截图 (力量 tooltip 数值; power 图标 + tooltip), 日志 grep `ERROR` 应无 Forms 相关输出; 反向 grep
  `deferred main-thread pump attach was rejected` 与 `main-thread pump unavailable \(no scene tree yet\)`
  (r41 延迟挂载修复后应无).
- 期望/判据: 平静 -> 出现 "虚空与群蛇形态" (`SPIRE1-VOID_SERPENT_STANCE_POWER`); 愤怒 -> "恶魔与死神形态"
  (`SPIRE1-DEMON_REAPER_STANCE_POWER`), 且力量 = n*(n+1)/2, 首回合 n=1 -> 力量 1
  (`DemonFormPower.cs:95-97`, 引擎 `CombatState.RoundNumber`); 第 2 回合变 3 (增量 2); 敌人攻击额外 +n
  (`DemonFormPower.cs:272`). 图标必须来自 `res://Forms/images/powers/`, 不是缺图占位.
- 通过 = 两次截图形态名/描述与 zhs 文案逐字一致 + 力量 1 -> 3 + 无 Forms ERROR.
- 收尾: 这一局必须**存档退出** (主菜单退出即可), 因为 S4/S5 要续跑这条已选形态姿态的局; 没有存档则 S4/S5 无法执行.

S3 神格 (Divinity) 首回合资源与退出时机
- 动作: 同一局里用该 Watcher mod 提供的神格入口 (原版观者 Mantra 满 10 进入神格) 进入神格.
- 观测: 截图进入前后能量/手牌数; 截图下一回合开始时神格已消失.
- 期望/判据: 出现 "回响与天人形态" (`SPIRE1-ECHO_CELESTIAL_STANCE_POWER`); 立即 +max(轮数,3) 能量并抽同数量牌
  (`CelestialFormPower.cs:52-55`); 在**下一个自己回合开始**时经姿态通知退出, 不是本回合结束 (zhs 文案同句).
- 未静态核对的点: Watcher 0.10.2 的卡池/入口卡名在 pck 内, 本轮没有解开核对; 若该角色没有可达的神格入口,
  本步记 [U] (blocked), 不得记 PASS.

S4 Watcher 移除后的 fail-closed 文案与拒绝
- 动作: 退游戏 -> `mods\Watcher` 移到 `mods_disabled\Watcher` -> 重启动 -> 续跑 S2 那条带姿态形态的存档
  (没有 Watcher 时自定义对局**不会**再提供该 modifier, 所以只能用已有存档).
- 观测: grep `Forms: bridge retryable` (状态) 与 `Forms unavailable: restart game process. UnavailableReason:`
  (异常文案, `FormStanceMode.Unavailable()`), 以及自定义对局列表截图 (此时不应再有 "姿态形态" 项, 因为
  `CustomModifiersPostfix` 只在 `IsAvailable` 时添加).
- 期望/判据: 拒绝文案含 `UnavailableReason: Watcher 兼容桥尚未绑定`. 若局能载入并进战斗, 打一张真实牌必须被
  `PlayCardAction` 前缀拒绝且**能量不下降 / HP 不变 / 敌人 HP 不变 / 原生 marker 不被移除**; 若在载入阶段
  (`AfterRunLoaded`/`BeforeCombatStart`) 就已抛出, 记下该文案, 打牌子步记 [U] (局进不去, 不是 Forms 通过).
  通过 = 明确拒绝文案 + 四类状态零变化; 失败 = 静默回退成原生姿态语义.

S5 Terminal 拒绝 (玩家侧可构造的那条)
- 动作: 恢复 Watcher 后, 复制 `mods\Watcher\Watcher.dll` 到 `mods\WatcherDup\WatcherDup.dll` 并写同目录
  `WatcherDup.json` (`{"id":"WatcherDup","has_dll":true,"version":"0.10.2","min_game_version":"0.111.0"}`),
  启动 -> 续跑 S2 那条存档 -> 若局能进战斗就打一张牌.
- 观测: 期望日志 `Forms: bridge terminal; Expected one loaded Watcher assembly, found 2`
  (`FormStanceWatcherBridge.cs:870-871` + 终态日志 `:861`), 随后拒绝文案
  `UnavailableReason: Expected one loaded Watcher assembly, found 2`; 截图能量/HP 未变.
- 判据: 必须先看到 `bridge terminal` 再有拒绝 (拒绝可能落在载入阶段, 那时打牌子步记 [U]); 若启动阶段先出现
  `DuplicateModelException` 而 Forms 从未绑过, 本步记 [U] (被同名模型重复注册挡住, 不是 Forms 结论).
  恢复时删除 `mods\WatcherDup`.
- 说明: `Bound` 之后才发生的同名程序集晚加载 (identity changed 那条 Terminal) 玩家侧无法构造, 只由下面的隔离 harness 覆盖.

S6 Shutdown 拒绝 (只能由 harness 覆盖)
- 动作: 不在玩家侧构造. 用 `tests/FormsNativeSmoke` 的 `--forms-binding-loss=shutdown` 与 `=terminal` 两个场景各起
  独立进程 (README:20-23), 生产 `MainFile.Shutdown()` 与同名 Watcher 副本由它驱动.
- 观测: 场景 JSON 的 `safetyPassed`/`exitCode`, 及日志 `Forms unavailable: restart game process` 与
  `UnavailableReason: Forms bridge shut down; restart the game process` (`FormStanceWatcherBridge.cs:352`).
- 判据: 两个真实 CardModel 动作各被拒 + `actualCardHistory` 前后相等 + 无能量/HP/block/power/rawMarker 变化.
  本段改了 bridge 分类, 必须用**新构建**复跑, r40 的 shutdown/terminal 证据对新字节无效.

S7 r37/r36 那面 (runtime-safety 证据形状)
- 动作: `--forms-runtime-safety` 与 `--forms-runtime-unselected` 各起独立进程.
- 观测: 报告 JSON 里每个 probe 必须同时有 `command`/`evidence`/`after`/`stateUnchanged`/`markerPreserved`/`passed`,
  不能只剩四个键.
- 判据: 形状完整且三命令 settled + 明确拒绝; 任一键缺失即判失败 (r36 的原始失败形状).

### 本轮明确未做

- 未构建, 未启动游戏, 未部署, 未写 Steam / 共享 `mod_configs` / `mods_disabled` 之外任何目录, 未 commit.
- 上面 6 条源码改动只有静态证据; 新字节必须重建后由主会话按 S1-S7 复测. 未通过前不生成新 Beta, 也不把 r40 旧
  shutdown/terminal/runtime-safety 证据转授予新字节.
- 未解 Watcher 0.10.2 的 pck 卡池, 神格入口卡名仍是未知 (S3 因此允许 [U]).

## 2026-11-14 — v0.113 第一优先 Forms：官方依赖、三项效果修复与验收边界

用户指定8 Forms→5 Spire1；自有项目优先。已认证GitHub API确认`Twelve-eight/sts2-forms`为非fork、自有ADMIN；不把其它名下fork算自有原项目。当前游戏参考v0.113.0/16ac0fe3；不写Steam游玩安装、不启动游戏、不动存档。

### 证据与修复

- 官方BaseLib3.4.8 GitHub发布文件SHA已核。主会话运行`powershell -NoProfile -ExecutionPolicy Bypass -File G:/tmp/sts2-113-20261113/forms-official/build.ps1`，本体0warning/0error、SaveGuard载体0/0；NativeSmoke首次5个`GameMode.Custom`错误。读新旧NGame及原版CustomRun消费者后，把五开局点迁为显式Player + `GameMode.Standard,isCustomGame:true`，保留旧unlock/id/shouldSave:false/seed；只重建NativeSmoke成功，6nullable warnings/0error。这些编译早于后续效果/安全修改，不当最终产物。
- 当前工坊Watcher0.10.11/min0.113，DLL SHA `e9d24c01f83631b8806c610998543d1e19f56caf6ec8b9f884d6959e756f8f91`；旧测试副本0.10.2只历史。主会话提取四类源码，GPT生命周期票独立核关键IL。
- 运行`dotnet G:/tmp/sts2-113-20261113/forms-official/binding-probe/bin/Release/net9.0/BindingProbe.dll`：官方BaseLib下类型加载/硬引用检查、Watcher动态签名、引擎Safety/menu、Void resolver通过；三个真实生产transpiler对当前原IL通过，缺grant/错3常量/缺Remove/缺_amount store负例均拒绝。JSON `forms-official/binding-probe-results.json`记录输入SHA；未安装Harmony、未执行Godot、不是玩法。
- FX-01：虚空错误免除先付费后AutoPlay的费用，AutoPrePlay `CanPlay`预检也误免费。修`VoidFormEffectPower.ShouldSkip`：主人自己的AutoPrePlay不免预览；非匹配手动预约支付不免单。以真实WhisperingEarring、PlayerTurnPhase、CombatManager源链支撑，未扩称所有第三方未来路径。
- FX-02：恶魔力量自然归零后新实例会丢贡献账本。修`DemonFormPower`迁移账本与Removed订阅；又以“新实例在下次refresh前被purge”负例抓到初修遗漏，补owner.PowerApplied即时迁移与形态Removed/AfterRemoved退订。非零显式purge仍清账，不扣之后无关力量。
- FX-03：天人Draw触发Hellraiser→SeekerStrike选择会用ThrowingContext抛。保留`Celestial.AfterApplied`资源时序，通过bridge已校验RunWithHookContext包完整carrier Apply Task；carrier/effect各使用一次性实例context，缺失在发资源前拒绝、克隆不继承；late fault仍由任务内原exact-effect清理catch负责。未采用改变hook时序的独立Grant方案。
- 现有`Sts/sts2-spire1/tools/form-effects-probe`链接本仓生产效果；主会话新回归从136/133/3、138/134/4到138全过，又用即时purge反例139/138/1→139全过，最后choice反例140/139/1→**141/141通过**。命令统一`powershell -NoProfile -ExecutionPolicy Bypass -File G:/tmp/sts2-113-20261113/forms-official/run-effects-probe.ps1 -Label <name>`；日志分别在`forms-official/effects-probe/run-*.log`。probe打印narrow collaborators/scripted RNG/无完整调度，不当实机或多人证明。

### 复核与当前未结项

- `Forms113Lifecycle`、`Forms113Effects`实际GPT6.1sol/max静态报告已回收，含Difficulties。当前修复另派`GptFormsEffectsFixReview`独立GPT复核中，尚未计REVIEWED。
- `GptFormsSafetyFix`独占SafetyGuard/LifecycleSmokeRunner/RuntimeSafetySmokeRunner三文件补AutoPlay第三动作防线；实际由sol回退到GPT6-astra，已记录真实路由，未称sol全部产出。守卫保持ShouldPlay查询非抛、死owner/ending原生早退、故障Task无副作用、3精确target原子安装。实施未交付，主会话不抢写。
- L2 Terminal仅撤bridge与旧文双owner承诺不符，L3未选中多人fallback在pending窗口漏通知仍需裁定/运行；不以旧Shutdown计数证明Terminal。
- 还需合并后官方依赖构建、独立审查、真实启动自然Bound/三形态/选择UI/失效正反例、跨进程与双端。已询问用户能否手操，尚未收到启动授权。未提交/发布，不宣称v0.113可玩验收完成。

### Difficulties 与处理

- 模型误归属：旧`Sol113DeliveryAudit`实际DeepSeek，已撤回GPT称谓；会话task现明确设easb/gpt-6.1-sol:max并逐票读JSONL；未持久化，已询问用户。
- G:/dotnet10只有10运行时，net9探针用系统`dotnet`9.0.19运行成功；编译SDK仍G盘。没有安装或写C盘。
- 原README仍叫r40“当前”但历史目录缺失，本轮纠正为历史证据。
- 新版知识库由GPT独占切片并行更新，不以原版静态结果冒充Mod运行结果；引用必须标新旧根，旧单根citation工具不可直接拿新行号自动clamp。

## 2026-11-14 — Forms 效果/载体、安全与终态离线闭环；原版 KB 持续并行

### 当前生产改动与真实验证

- 效果独立复核 `reports/forms113-effects-fix-review.md` 推动三处闭合：bridge完整Apply尾hook异常清精确carrier；carrier清理再失败保留原entry/cleanup叶；Demon首次Strength尾hook自然归零在附着同步事件立即记账，143/141/2→143/143。
- Main扩展现有 `Sts/sts2-spire1/tools/form-effects-probe`，直接Link真正carrier与其基类，不复制生产状态机。独立复核抓出初始149只查effect清理、漏旧entry晚发资源；强化后149/148/1。初修在AfterRemoved取消又漏原生RemoveInternal→等待→AfterRemoved窗口，151/149/2。最终Celestial一次绑定精确carrier+context，首个资源副作用前检查carrier/marker附着；删除临时取消机制，已启动Draw保原context。`run-after-entry-identity.log` **152/152/0**，2既有nullable metadata warnings。没有用fixture冒充bridge/Godot/网络/存档。
- AutoPlay第三安全动作prefix已交付并独立静态复核。ShouldPlay查询继续非抛；死亡/ending保原生early return。Lifecycle/Runtime统计Finalizers；计数异常不能返回半字典假装零残留。真实compiled snapshot parser先负例fail、最小修后正反pass。
- 官方BaseLib3.4.8下全三项目当前隔离构建：Forms0warnings0errors、NativeSmoke7nullable/0errors、SaveGuard0/0；后续终态重入改动单独重建Forms0/0。PCK仍未产，不是发布。当前game/Watcher输入仍为v0.113.0/16ac0fe3与Watcher0.10.11。
- `BindingProbe.dll --install-safety`：三个生产transpiler对真实IL接受；缺grant/错3/缺Remove/错local/倒branch/缺_amount负例拒；真实Safety.EnsureInstalled两次，每target/prefix各1，删/错prefix均判不健康，finally清理。无Godot动作运行。
- L2保留原双owner契约：Main与bridge同一个生命周期Gate、ordinary stopped锁存，Terminal清普通Forms+bridge但Safety常驻；Lifecycle分别在Terminal-before-Shutdown和reinitialize后计数。L3改EndTurnTranspiler只在原Divinity null-check插谓词，Bound+selected跳过整个fallback；ordinary保留真实Remove/await/OnStanceChanged，不经过会丢通知的cached-lease wrapper，旧wrapper/delegate字段删除。
- Main实际CLR/Harmony控制流复现并修复：普通Bound Remove1/Notify1；Remove端注入pending旧1/0→新1/1；selected Bound0/0、marker保留。Terminal已知positive1/1/3→旧1/0/3且healthytrue；新0/0/3且healthyfalse，普通owner不重装。OS/log与Remove/Notify端点是隔离fixture，主体为真实编译Main/bridge/Watcher async，不能标完整多人/游戏通过。
- 终态独立复核又发现同线程Harmony回调重入：真实transpiler注入Terminal后普通扫描仍Forms14/healthytrue、bridge仍14/returnedtrue且reason被清；Main新增每callback/发布前重查与本次安装rollback，并保持sink原因。新同场景owner全0/healthyfalse、bridge返回false，原reason保留。`forms-official/lifecycle-probe/*-before.json`与`*-results.json`并列。独立复核仍进行，未提前给该slice REVIEWED。

### 原版知识库与身份

- 用户再次要求原版研究始终推进并派GPT。二代两批十二篇已实际更新、独立复核及文义问题闭环，审查ledger按全文PARTIAL/新核静态PASS/运行HOLD登记；不是只改标题或全库完成。
- 一代action/core PF01–17已复核；伤害DF01–28、球姿态OS01–29已落文，独立GPT复核已派。旧 `extra/DamageInfo.txt`只是16行声明，Main找到历史class并用Zulu21 javap真实提取实现，未伪造当前安装jar身份。
- 当前新增复核 `GptSts1DamageReview` / `GptSts1OrbsReview` 实际 `easb/gpt-6.1-sol` / max / 非fallback，JSONL亲读记录 `gpt-dispatch-identities-sts1-review.json`。报告 `reports/kb-sts1-{damage-fidelity,orbs-stances}-review.md`，独占scratch；明确tools:[run]，≤10执行，不build/tests/lint/游戏/存档/部署/提交。
- 先前五票漏挂run属Main派发错误，首次若Unknown tool不循环；Main代执行其独立有限采集器。后经明确契约更正，实际有bash的票自行单Node/128MiB静态采集。执行归属逐项留档，不假称独立worker亲跑Main命令。

### 未验与下一步

无游戏启动/部署/存档写入，未commit/push/发布；已问手操，仍未收到启动授权。自然首次Bound、完整bridge late任务/真实选择UI、长战斗、跨进程和双端仍待验。先收终态slice独立审查与原版两票复核，继续Spire1机制核对，不能把编译或知识库静态正确算可玩。

### Difficulties

- 反例不能只检查最终effect列表：晚发资源/移除等待窗口需要真实阶段注入与请求归属断言；已写永久窄回归。
- 同一锁只排跨线程，不防同线程Harmony回调重入；通过真实transpiler注入证明并修。
- CRCRLF旧javap让read/grep行口径漂移，保原bytes，用LF摘录+方法@offset，不改原dump。
- 7个NativeSmoke nullable warnings未压制；当前声明运行边界，不凭warning清零冒充修复。

## 2026-11-14 — 正式 NuGet 声明工件的隔离 CLR 再验

前次成功实验使用scratch显式替换BaseLib引用；现四个正式csproj（Forms、本仓两测试载体、Spire1）已声明NuGet3.4.8，manifest最低游戏0.113.0/BaseLib3.4.8。官方NuGet DLL与GitHub release DLL Main按zip成员SHA核实相同，`official-baselib-3.4.8/package-identity.json`；运行时仍须官方BaseLibCompatibilityHelper，不能把我们manifest只有BaseLib误解为BaseLib没有依赖。

`build-declared.ps1`只验证实际compiler引用SHA、不替换ReferencePath，四项目先前串行成功，原结果保留为`declared-build/results-before-snapshot-fix.json`。新正式工件与前次被测工件SHA不同，不能沿用旧结果；Main将既有Binding/Lifecycle/Count探针转向`declared-build/`并运行，不再重建无变化生产源码。

本次实际执行：三探针各build成功；`BindingProbe.dll --install-safety` **26检查/0失败**，实际Forms类型121、无Watcher/Spire1硬引用；真实IL正反控和三准确Safety prefix安装/幂等/缺失及错误prefix均通过。Lifecycle四模式分别为普通/暂停pending/selected、terminal、ordinary-install重入、bridge-install重入，全部exit0；Count真实parser成功和failure-marker两例均PASS。命令、日志与六次scenario入口汇总 `G:/tmp/sts2-113-20261113/declared-build/forms-probe-runs.json`，细项为`forms-*-results.json`与`*.log`，各绑定实际工件SHA。

被测Forms SHA `aad5f91ffcd887446745f2dfd18db73a13a767b99436ecb3afe8073b1f65947d`；game `a6cc282c52b96ad2e01d5692b1144b33aa8e3ba4e969582f648ecb13b2f751d7`；Watcher `e9d24c01f83631b8806c610998543d1e19f56caf6ec8b9f884d6959e756f8f91`；BaseLib `cee134554ce4f8ca7d75fcb77fbd28af7ab77f7c8e278e3d224cd106e38e7731`。旧152源码链接效果场景未重复运行，也未扩称本次跑了全游戏。

边界不变：OS/log、原生Remove/Notify端点使用隔离fixture，主体来自实际生产DLL和Watcher异步体。自然首次Bound、选择UI、真实游戏调度、存档/跨进程/双端未验。没有启动游戏、部署、写存档或发布。模型后续使用magpie统一入口，未得到永久保存授权时不save会话覆盖。

## 2026-11-14 — 正式Forms自然首次绑定与Watcher入口（18项局部CLR证据）

本阶段GFree85.409GiB/Node4，源/cache/log/build继续G盘，I仅保静态副本。守卫 `.tooling/sts2-steam-guard.ps1` exit0。新增 `G:/tmp/sts2-113-20261113/forms-official/integration-probe/`，由Main单次命令 `G:/dotnet10/dotnet.exe build <root>/IntegrationProbe.csproj --disable-build-servers -m:1 -nr:false` 编译，0 warnings/0 errors。分别以 `C:/Program Files/dotnet/dotnet.exe <root>/bin/Debug/net9.0/IntegrationProbe.dll positive` 和 `... missing-model` 执行两个独立进程，positive 15 checks/0 failures，missing-model 3/0。实际完整stdout/build日志和JSON保存同目录。DLL SHA256 `aad5f91ffcd887446745f2dfd18db73a13a767b99436ecb3afe8073b1f65947d`，未重建或改Forms生产代码。

首次自然绑定：真实Safety.EnsureInstalled+普通InstallOwnPatches产生3 safety/17 ordinary records；正式BaseLib PrefixIdPatch真实安装，未跳AbstractModel ctor或替换CustomContent/ModelDb.Contains。一次ModelDb.Init有限14类（10Forms、3Watcher markers、Strength），真实Init postfix→TryBind→验证→13 targets/14 bridge patch records→Bound。未写state/healthy/binding，也未调用私有ValidateBinding伪造成功。正例重复TryBind保持14，实际CustomID包括SPIRE1-FORM_STANCE_MODIFIER及九Power ID。

负控另进程Init缺Celestial：真实Contains false→Terminal→普通owner0/bridge0，safety3驻留。随后真实Inject补齐且Contains true，TryBind仍false/Terminal，不改终态为可重试。反控与正例分进程，不把被锁存终态通过测试反射复活。

行为串接：真实Forms.Enter/Exit→Watcher helper/compat→generic PowerCmd.Apply→instance fixture调用真实BeforeApplied、ApplyInternal/SetAmount、virtual AfterApplied→真实marker/桥postfix/carrier/effects；PowerCmd.Remove原体和Safety prefix均保留。round4的Calm有marker/carrier/两effect，重复进入引用和应用计数不变；转Divinity在Calm退出给2之后只给自有4并Draw4；真Divinity multiplier变1且endturn保持。另同局Owner独立四power，前Owner退出不影响后者；Wrath力量10且退出回收。另一个未选中run的Divinity仅marker/+3/倍率3/endturn退出，显式Forms.Enter拒绝该局。

边界：bare Player/RunState/PlayerCombatState，有限canonical而非完整注册；OS/日志、VFX/音效、GetMainLoop、LocalContext无网络ID、combat-active flags、实例PowerCmd.Apply终点、Energy/Draw/wait为fixture。没有完整Hook.BeforePowerAmountChanged/AfterPowerAmountChanged/修改量/history、真实抽牌选择队列、资源加载/场景pump/UI/存档/联网/游戏。GetMainLoop=null仅证明真实缺场景分支能返回；不据此签pump。没有用缺hook的Apply fixture声称raw Watcher在终态被拒绝。独立审查交原Sol113DeliveryAudit读取产物，未重跑成功probe。

Difficulties：原计划同进程缺模型后补齐会因Terminal锁存无法恢复；原审查明确后按生产合同拆为两个进程。另选中开关是RunState级，同局两Owner不能混成一选一未选；使用独立plain run。首轮实际编译与两执行均成功，没有隐藏失败或重跑次数。

## 2026-11-14 — 自然绑定局部集成的独立审查收口

原 `Sol113DeliveryAudit` 的 `reports/forms113-integration-review.md` 已由Main全文收取90行，结论PARTIAL。冻结 `integration-evidence-identities.json`：Program.cs为173行/18637B、SHA `bedfcba9a35aba51d5206dc3d421dc98b19662882384768e384d4dc7d1872ab6`；Main先前约212行是估计误差，已撤回。positive.json SHA `b92334dd5f16f4bf2cdc47b0ce76252763ab5e3210171f07f737739b80ab2036`、missing-model.json SHA `be27150eacf948556f911ba7ed12ebab515b0d65c3e797c20ae6daf2d462862e`，独立逐row重计与Main15/0及3/0一致，未重跑探针。

只签真实有限Init的自然首次Bound、真实Watcher/marker/carrier正常生命周期与缺模型Terminal锁存。十个实际ID均输出观测，精确字符串谓词只断言Modifier/Celestial两个，不夸成十项各自独立断言。PowerCmd.Remove保真但当前夹具CurrentCombatId未播种，安全live谓词在此环境放行；不签失效安全拒绝。finally调用Shutdown无后续拒绝断言，仅是清理；这不是生产缺陷。实例Apply未赋Applier也没有完整amount/hooks/history，保留原终点边界。旧26/152及terminal四场景不合并为本次18项。

独立报告没有要求生产修复，剩余完整loader、ModelDb.InitIds、pump/UI/真实队列/联网/存档仍UNKNOWN。审查台账已为Program及DEVELOP221–227增量登记PARTIAL，历史段落不随当前hash自动获得复核。无游戏、部署、存档、commit或push。

## 2026-11-15 — 三条Forms真实消费者链独审收口

Main已全文收取terminal-command、full-power、serialization三报告，分别由FormsTerminalReview、FormsFullPowerReview、FormsSerializationReview独立对照具名源码与Main真实输出，结论均PARTIAL；未改正式Forms DLL `aad5f91f...f65947d`。完整输入在 `G:/tmp/sts2-113-20261113/forms-official/` 对应三个probe，冻结源在forms-terminal-command-sources、forms-full-power-sources、forms-serialization-final-sources；不重跑已成功CLR模式。

终态四正模式43/43/35/16 PASS，包含每模式12身份及setup；两移除prefix模式各25PASS+1精确FAIL/exit1。真实Defend手动/自动付款、block、Hook/history、GameAction完成与失效前后状态不变；普通run保留。缺target是首Patch前拒绝，不签部分安装回滚。full-power build0/0，positive23/0；amount和cleanup两个变异均24项/1失败且各有mutation-hit。有限15模型自然Bound与真实实例Apply/Hook/History、两Owner、零量拒绝、晚异步异常精确清理已验；energy/draw仍只请求，NetId=null不签网络。

serialization两次build均3warn0err；首次bound12PASS后native fatal0xC0000005/exit5发生于SettingsSaveV5ToV6→Controller→StringName，无最终JSON。仅夹具增加真实run migration筛选注册，后bound47/0、missing-watcher24/0、wrong-id17PASS+1FAIL、transient-alias25PASS+1FAIL。真实ToSave/JSON/FromSerializable，九power先存在但不入此run save；两次恢复分离modifier/首player/creature，首次OnRunLoaded；schema21不认证旧档转换/其他schema。Apply/liveness、手动marker移除、零支出Void seam边界保留。

独审发现可复用reader的普通JSON.parse把 `3835061048005209848` 与 `3835061048005209847` 折叠。原冻结readerSHA57cc7903...44c89不改；活动verify-artifacts.mjs SHA `8d9517ab31a98ec92db7804671ce25235b43cfdc11f3d41e867ba97db210ef44` 用context.source保持unsafe整数BigInt。Main执行 `node --max-old-space-size=128 <serialization-probe>/verify-artifacts.mjs [--mutate-id|--mutate-number]` 三模式，exit0/1/1，分别reader完成、精确ID断言失败、非ID内容相等断言失败；每次预算96287B，日志artifact-lossless-positive/id/number.log。只认证标准整数词元/本次UInt64，不认证十进制或指数通用无损。原报告保留首次审阅越清单读6454B及其撤出，不洗账。

Difficulties处理：full-power原作者目录内容grep成本UNKNOWN继续保留；serialization数值碰撞已修并独审，原结果以独立整数词元结构diff证仅ID变化。全部输入与失败日志保留。未启动游戏、部署、写用户存档、commit或push；完整加载/场景/UI/双端/游戏保存仍未验。

## 2026-11-15 — 准入消费者独审闭合与五片并行补位

真实TestMode准入证据根 `G:/tmp/sts2-113-20261113/forms-official/loading-admission-probe/`。Main已读 `reports/forms113-loading-admission-review.md` 全文，接受固定14场景＋Skipped控制：正例156/0、依赖变异13/4、oracle变异14/1，原stdout及两空stderr保留，exit0/1/1。其中回调只是TestInitializers，不是真Forms/Spire1/BaseLib入口；不认证DLL/PCK/资源挂载、生产初始化器内catch、异步挂起恢复或玩法。

独审提出两个reader缺陷并中央修复：唯一Sentry前导通知精确白名单；多数必选行只信pass导致missing-version实际State/Errors篡改仍绿。当前checker SHA `0452a266628e3b8c5b257b1c010218703e6dfd40e509edb9de3dabee418cf057`，`node --max-old-space-size=128 <probe>/check-results.mjs` 单次exit0；完整actual状态/变量/discovery/sentinel/顺序重算，11个保留pass和summary的实际字段变异均明确拒绝。审查覆盖已登记Program/project/checker为PARTIAL，仅签有界消费者。

用户要求提高并行度后，Main沿原会话补五片：Demon Strength事务、Void真实付款、PerfectedStrike来源计数、FTL候选独审、费用producer独审；前两实现交稿后分别续接FormsFullPowerReview、FormsSerializationReview，choice/resume交稿后续接KbTransportReview，均不重做旧成功结果。运行身份收据 `parallel-next-runtime-20261115.json` 仅读各具名JSONL末128KiB：FormsPowerWave、FormsTerminalWave、KbCostsReview、KbTransportWave末条assistant为 `magpie/sub2api/gpt-6-astra`，SolReuseIroncladResume、Sol113DeliveryAudit为 `magpie/sub2api/gpt-6.1-sol`，不按初始Terra或Sol票名归属。中央新三个项目构建：Demon0warn0err、Void6nullable0err、choice0warn0err；仅编译，后续真实运行另记。

资源阶段Node4、Gfree82613538816B；每票具名文本≤2MiB/单源512KiB/≤4static，Node128MiB与32KiBhash；子代理禁止构建、运行probe、游戏、部署、存档、后台/子进程。Main串行运行，无游玩安装写入。Void作者一次目录内容grep成本UNKNOWN继续保留，不因最终未使用命中结果洗账。


## 2026-11-15 — Demon事务、Void真实付款与选择恢复独审收口

仍绑定正式Forms `aad5f91ffcd887446745f2dfd18db73a13a767b99436ecb3afe8073b1f65947d`，本增量未改生产DLL、不打PCK、不启动游戏。证据根 `G:/tmp/sts2-113-20261113/forms-official/`；Main已全文收取 `reports/forms113-demon-strength-review.md`、`forms113-void-payment-review.md`、`forms113-multiplayer-choice-review.md`，分别由原FormsFullPowerReview、FormsSerializationReview、KbTransportReview独立源审和静态重算，不重跑已成功probe。

- Demon：`demon-strength-probe/positive.json` 54/0；`mutant-arm.json` 55项/1个精确A02失败，正常退出保外部Strength12，撤真实History arm后错误残留15。真实Before外写、stored后事件/异步异常、cap/阻断不重试、归零/purge/替换、grant挂起移除及精确观察器回收均分case有界接纳。build0warnings/0errors，Main进程退出0/1。旧checker只比两收据集合会同步漏行；修为固定54/55全集，内存同步删A01非A02行为行后各自拒绝，`check-main-fixed.log` exit0；独审独立库存与完整JSON/log细节一致。未签多Demon、跨任务/跨combat、独立cleanup双故障、全部极值或实机。
- Void：`void-payment-probe/positive-main-first.log` 119/0；`mutant-consume-main-first.log` 24项中23PASS/1FAIL。真实PlayCardAction.ExecuteAction→SpendResources→OnPlayWrapper，首手动免费/次付、星费、同牌nested/later付费、双owner、orphan/participants清理与clone fresh均有真实消费者证据。变异将真实consumed store改false，第二真实行动仍block10、EnergySpent0/energy8，精确must-pay断言失败。build6nullable warnings/0errors。实际故障前/后hostContextDepth为1/2，只签Forms token/消费/原异常与已测后继，不签原生全栈清理；CancelAction是实际callback但原行动随后继续完成，不签完整队列取消或正费用退款。raw Sentry保留，checker仅允许规范化后准确首行notice；未知/错位反例拒绝，七loaded身份对齐。
- Choice/resume：core第一阶段 `positive-main-first.log` 38/0；sender/order各39/1且仅P08/P13目标失败。Forms首7/1为夹具Run.AddCard后再次公开Combat.AddCard双Owner setter，完整首log保留，首JSON已覆盖；修为typed私有单参真实Combat.AddCard后新build0/0，Forms正17/0、fault18/0、round19/2。真实自然Bound、nonnull Hook context、GainEnergy/Draw/Add/Hook/History以及同一Hook Waiting→Gathering→Ready（body仍pending）→Finished已到达；round4→3真实能量/抽牌3，固定4的两断言失败。指定direct-method集合内生产baseline3 stage逐项回源，差集仅2 void observer；不签任意全宿主补丁集合。

Choice身份按阶段分签：core probe SHA `1840e907da10deafe824fc71b85ba822f760876760354bb88b2fd26fd0b05cac`，修后Forms `eb8917ce3d07fe1f8490dde532350e3c39c4d9c002f913a9654895272a04c7fb`；core旧DLL未保副本，只依据当时loaded Location/MVID/SHA串流收据，不声称独立重hash。`identity-contract.mjs`固定两phase及全部具名依赖，缺probeSHA/合法错SHA/错hostSHA内存反例均拒绝；两活动checker实际exit0，原KbTransportReview已核新合同和收据。冻结源分别forms-choice-first-sources、forms-choice-owner-fixed-sources，不为统一SHA重跑core。

审查结论全部PARTIAL：以上是真实消费者的有限合成combat/平台隔离域，不替代实际UI、双端网络、重连、完整executor、游戏存档和可玩性。新续接分别探索Demon异步隔离/跨combat及Void X/series/paid-auto，不倒签旧结果。资源本阶段Node4/5，Gfree73125507072B；源码、缓存与输出均G盘，未改C/I、游玩安装、存档、提交或发布。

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
## 2026-11-15 — 随机消费者与输入平台两条知识库增量独审闭合

K1 `docs/knowledge/sts1/mechanics/seed-rng.md` 新§10已由KbLoadResourceReview独立回源，Main全读报告与承重字节码、修`old`字符串前缀和loadingSave guarded区段限定。Main运行独立`interpret-bounded-xs128.mjs`exit0：原历史4990B class指令解释的6固定控制、无效界限wrapper控制、真实`iflt→ifge`单opcode变异均按oracle；n1一次、n3/1000拒采两次、n0/-1零次后抛。独立算法使用供给raw输出，不签正常seed可达性/当前jar/JVM。历史前缀工具exit0，旧41579B保字节、首字节实际变异拒绝，不能由此认证旧631行语义。执行收据在`kb-sts1-rng-consumers-review/main-{interpreter,history-prefix}-execution.json`，没有重跑作者xorshift生成器。

K2 `docs/knowledge/sts2/systems/input-and-platform.md` §13 IP01–IP13由FormsTerminalReview独立追27源，Main全读报告并核NHotkeyManager显式sequence不推进counter、NOverlayStack.Shown后可立即Hidden两关键修订。Main实际source-countercontrols正exit0；6个selector均先SOURCE_CONTROL_CHANGED、随后精确EXPECTED_SOURCE_REJECTION并exit1，对应方向表/排序/350ms/取消/启动false/Forms去重。完整收据`kb113-input-platform-review/main-source-controls-executions.json`。此控制是已读来源谓词，不执行C#、UI或Steam，不把源码hash当DLL-text证明。

两项仅完成本次有界知识库更新与独审，页首/索引标PARTIAL及runtime HOLD；不认证旧全文、游戏可玩、真实输入分发、存档/联机或任意原版行为。主会话最终裁决已按竞争解释和定点主源纠正，两个独审工具不依赖作者PASS。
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
## 2026-11-15 — 存档恢复与TestMode知识增量限定独审闭合

R=`G:/tmp/sts2-113-20261113`。两条独立GPT知识增量并行成稿及独审，主会话已读最终正文、报告、全部控制脚本，核C19/C20与T12/T13/T17关键原始分支。最终42个具名文本639011B经Main 32KiB顺序SHA冻结`kb-save-testmode-main-final-freeze.json`；只冻结文本，不签其与当前jar/DLL对应。

一代`docs/knowledge/sts1/mechanics/save-load.md`§9：25项独立语义审见`kb-sts1-save-recovery-review/verdicts.tsv`。修正检测路径来自chosenClass、删除路径来自getSaveFilePath且两者相等未证；Prefs异常区间[115,197)含172/176而不含219/223。Main实际`review-branches.mjs baseline`exit0；五种opcode变异均先MUTATION_APPLIED，再因各自队列/父帧复制/单链写/null/槽前缀目标条件exit1。有限条件树实际输出copy63帧/32次与write6次/sleep5次，只是特定条件模型。`review-history.mjs`原49134B/SHAaf3cd537...ec454正控exit0，首字节23→21反控按SHA拒exit1。完整argv/UTC/exit/stdout/stderr在`kb-save-testmode-main-controls-executions.json`。

二代`docs/knowledge/sts2/systems/test-support-and-mocks.md`§12：16源20项独立语义审，Null/TestMode不是IO沙箱、selector对象不等scope帧、稀有度getter不清零、Init(empty)不是reset均有具名消费者依据。Main首轮词法baseline前三项通过后T10因CRLF与LF结束标记不符而失败，未跑mutation；保留旧脚本及失败。仅在原始字节SHA验证后对内存文本CRLF→LF，八个原输入与八种真实指令文本变异分别全部接受/拒绝，exit0/stderr空；invalid-mode先前按指定HOLD exit1。修后证据`kb113-testmode-boundary-review/main-newline-fixed-controls.json`，原审只读核一行和实际收据，没有重跑或扩大审计。

页首、正文验收栏与KNOWLEDGE-INDEX更新为有界静态PARTIAL，原历史正文和数字保留。两条todo仅完成新增KB与独审，不完成持续研究总项。没有JVM/C#动态执行、实际IO/线程调度、用户存档恢复、UI/网络或游戏可玩证据；未启动游戏、部署或发布。Difficulties已闭CRLF reader缺陷与不精确表述，源到零售二进制身份及动态边界仍UNKNOWN。
## 2026-11-15 — Serpent真实27例独立表征完成，candidate仍禁止生产接线

R=`G:/tmp/sts2-113-20261113`。Main先前`main-serpent-pcs-fixed`三模式真实执行的27例已由FormsSerpentPeer逐例回读，namespace/bootstrap与Stars setter放到AddPlayer之后的载体修复有完整旧源/旧失败保留。新旧11源仅Cases的该setter位置改变；来源与工件固定`serpent-main-pcs-fixed-sources/`。

Main本次仅消费现raw，不重跑producer：独立reader三份characterize均exit0，actual缺陷集合精确baseline9/mutant10/candidate1；candidate strict exit1且输出PARTIAL/HOLD。16项actual反控writer各exit0、reader各exit1，命中HP/RNG/reference/energy/pending/exception/ownerPCS/identity/empty/damage/history-order/nested-energy/forbidden-detach/source/probe/capture对应断言；没有将解析或依赖错误当负控通过。all-pass控制只将9个false判定改为0，actual诊断除文件名外与原positive逐字段相同。实际argv/UTC/exit/stdout/stderr保存在`forms113-serpent-lifecycle-review/main-reader-first-executions.json`、`main-negatives-group{1,2,3,4}-executions.json`及`main-all-pass-control-executions.json`。

独立结论不是生产通过：candidate确实清自身失败play并避免本片旧bridge误挂新PCS，保同/另owner嵌套grant与原异常对象；但真实hostile Removed事件抛错后bridge仍attached，故`failed-cleanup-bridge-still-attached`未解决。Main此前拒绝强制CompleteDetach绕开host；此决定未更改。外部amount hook已在新上下文运行，不能声称任意副作用可回滚；跨combat能量await、自然Remove/时钟、完整终止与root复用未验。该todo保持open，候选禁止生产接线。

报告`reports/forms113-serpent-lifecycle-review.md:116-120`记录主会话控制已完成及严格HOLD。作者/审者已有分级不覆盖，原生产9项与candidate1项分别记录。审者两次静态解析对有界buffer直接hash而非约定32KiB分块的过程偏差已在Difficulties保留，没有第三次重跑洗记录。未启动游戏、部署、用户保存或发布。
## 2026-11-15 — Celestial真实21例已执行，跨域续体严格HOLD

R=`G:/tmp/sts2-113-20261113`。Main依次保留并修载体前置：首次两处CS0103缺NetCombatCardDb命名空间，原八源/日志存`celestial-main-build-first-sources/`；加唯一using后构建通过。首次run被过宽“端点必须全部无patch”门拒，零case；精确诊断仅发现真实Forms生产DemonFormArmTransactionPatch在CombatHistory.PowerReceived的prefix/postfix。Main亲读事务scope并与原审核对后只允许固定934f真实MethodInfo pair，20条完整端点(含零patch项)导出module/MVID/token/签名，其他端点零patch；没有卸生产补丁或任意Forms owner豁免。新增事务文档PE/PDB与源码checksum一致，Prefix/Postfix token100663350/100663351，证据`aa-state-metadata/forms-arm-pdb-execution.json`。历史端点拒绝与诊断分别保留。

精确端点版通过该门后，第一例原DrawInternal触NDebugAudioManager.Instance静态StringName原生初始化而0xc0000005，仍零case；证据存`celestial-main-endpoint-fixed-sources/`，不是Forms算法失败。Main仅复用已实跑Reaper的具体音频getter prefix返回null，不改Draw、能量、Hook或History。最后八源及DLL`ce7dcfa5a954c602ca19a7003cf9a7fa7a74ffd81be2eb276fdfe8ad5b8a81e5`冻结`celestial-main-audio-fixed-sources/`。

[C Main] 最后build/run外层exit0/stderr空；真实positive与mutant-round各21case、有end无fatal，原始JSONL175777B/175566B。作者轻断言positive仅C18失败，mutant仅C04+C18失败；不代表其他行满足独立契约。Main直接固定`G:/nodejs-24.22.1/node.exe --max-old-space-size=128 .../check-results.mjs`实际exit1/HOLD：C17旧牌堆重复引用及跨战NRE，C18新局能量/手牌/抽牌堆改变。C18同一Player旧PCS能量1，新PCS在await恢复后17→22并抽4张新牌；C19同局对照1→6并抽4，真实4→5 modifier有效。C17新PCS17/新手空但旧手与draw重复引用并有NRE，不能因为新局没变声称完全无副作用，也未把原因预先归给Forms。

运行收据`celestial-main-audio-fixed-{build,run}-execution.json`；实际字段门`celestial-main-audio-fixed-direct-gate-execution.json`。原runner gate首次没有真正调用Node：Get-Command返回两路径拼成一个exe，失败证据`celestial-main-audio-fixed-gate-execution.json`保留，不当负控或运行通过；主会话随后只直接执行固定Node门，没有重复两producer。runner该静态问题待独立后续修复，不能改当前已冻源冒称原工件。

原FormsCelestialPeer已核精确端点分类与事务文档来源，最终音频版源与两raw正交独立复核正在进行；新增1次有界raw解析授权，不运行gate。行为oracle不放宽，无生产修复或candidate接线。C17的宿主命令/人工迁移/生命周期归因与C18旧续体写新PCS须在原真实调用栈下继续解决；自然clock/终战/UI/保存/网络仍未验。所有零case失败保留，未游戏、部署或发布。
## 2026-11-15 — Celestial独立实际值门已运行，保留跨战HOLD

Main全读独立`forms113-celestial-resources-review/verify-actual.mjs`并冻结为`celestial-main-independent-gate-first.mjs`后，固定Node128MiB一次执行，收据`celestial-main-independent-gate-first-execution.json`保存源SHA、完整argv/UTC/exit/stdout/stderr。实际exit1、stderr空、status HOLD；positive失败8项，仅C17原异常/旧卡重复/不守恒3项与C18新能量/手/抽牌堆/History/Hook5项；真实mutant只额外C04的8项，未以加载或解析失败冒充负控。

原raw不改，未重跑producer。22项目标反控被拒，涵盖loaded Forms SHA、bridge错目标、11项完整端点/模块/token/owner/pair污染、资源/History/第二owner/C19同局/C20重复/C21新power身份与type。C01只翻pass仍接受。C17两项和C18一项反控因baseline本来失败，明确UNAVAILABLE，不能称26项全通过或“所有反控均闭合”。作者轻断言C17=true未被采信。

独立作者已回源真实C17/C18反例，但自然完整终战、下一战顺序的可达性与最终归因仍未证。Main继续核host生命周期而不先把问题归给Forms或上游。此条只闭合有限实际字段/控制，Celestial总体todo保持open，生产未改、未部署、未游戏。
## 2026-11-15 — Echo真实24例首次执行，攻击前置失败尚未归责生产

Main全读Echo九源及作者/独立实际字段门。首次`main-run.ps1 -Phase build`编译日志成功（1 nullable warning/0 errors），但runner在receipt阶段把PowerShell `$p`/`$P`大小写视为同名，三处pipe循环覆盖根路径，出现`G:/omp works/System.Collections.Hashtable/build.log`。原九源、bin/obj/sandbox及原build日志完整保留`R/echo-main-build-first-sources/`；原外层失败`echo-main-build-first-execution.json`。FormsEchoPeer亲读同一代码确认最小修复；Main仅把三处循环变量及其引用改为`$pipe`。

修后首次build/freeze成功exit0、stderr空，runner8357B/SHA`1bd71800f7e0574c4b55c8d38ecea1b5403595b4f93b5e02d3a04f723a816b6d`；probe228352B/SHA`669776144cf71e1e41dac337b2041d4997659baa6b61df462b5f15744684e998`、MVID`a76235d2-e092-44f2-8219-65273c506c86`。原失败不抹，runner嵌入资源变化故新构建不是复跑同成功工件。

[C Main] 实际positive已完成24case、651374B、fatal null、stderr空；自身exit1仅两条轻assertion失败。C01 entry真实付费8→7、一次started/finished并取得Echo未消费；随后两次真实Strike在付款/Hook事件前NullReference，HP100、0hit、Echo仍未消费。其余原始exception只有C13–C16预设sentinel，不能由此推全部其它断言通过。Main没有继续跑mutant或gate（baseline未成功），原run与raw保留；待定位target/API/fixture环境，不能把此失败归给Forms算法。首raw未导出stack，是载体证据缺口，下一版须补原stack而不是吞掉异常。

R=`G:/tmp/sts2-113-20261113`。执行收据`echo-main-path-fixed-build-execution.json`、`echo-main-path-fixed-run-first-execution.json`；关键事实预切`echo-main-first-actual-summary.json`。未运行游戏、保存、部署或发布。Echo总体todo仍open。

## 2026-11-15 — Echo受控真实消费者双门通过，显示隔离边界保留

R=`G:/tmp/sts2-113-20261113`。旧诊断原件`echo-main-stack-diagnostic-sources/positive-first.json`的两次C01攻击异常栈为`PlayCardAction.ExecuteAction → Creature.get_LogName → LocString.GetFormattedText`；异常发生在付款前。Main仅在probe新增`Creature.get_LogName` prefix返回带CombatId的显示字符串；该prefix覆盖probe进程全部Creature，不能称只patch一个日志调用点。真实付款、OnPlayWrapper、攻击、次数生成、Hook与History未由该seam替代。旧前置失败全部保留，未重复跑同一失败。

[C Main] `echo-main-logname-fixed-{build,run,actual-gate}-execution.json`：positive/mutant各24case，fatal null；positive首次2hit/HP100→88且Echo消费，下一系列1hit/88→82；真实count mutant首次1hit/100→94未消费，下一系列2hit/94→82才消费。作者实际字段门exit0，16项保留PASS的字段反控命中。Program SHA `7efd752164fee23cdddc4e3f0570863d6ff2ca8d263a6782bf7bd3b3840d0b6a`、Fixture SHA `1ac7ed9e01f1e00bb70eafaf7dfb66d169d6079bf1e3b3ec0c031bcce9b05a69`、runner SHA `ae611fc3760503809fd7dd6345b4ce60210dad600dd32e4a9260a5bb5335349c`。

EchoDisplayPeer静态增量审阅保留旧gate，固定完整patch五元组库存及新source/runner身份。Main亲读增量后执行`G:/nodejs-24.22.1/node.exe --max-old-space-size=128 R/forms113-echo-play-consumer-review/independent-gate.mjs`一次，exit0/PASS；收据`echo-main-logname-fixed-independent-gate-execution.json`，gate SHA `40be7f98ef3a452b3dd039e767c89ecaab8dabb48620bdaeb8cbf9d80b9a8680`。独立结果`independent-check-first.json`按真实字段核24case/49计划入口/2生成边界，原八项字段反控与新增四项patch库存反控均目标拒绝，未修改原行为oracle。

[B EchoDisplayPeer] 旧新语义别名比较的C01 entry及C02–C24共47step所选付款、状态、通知、History与引用字段无差异，报告与`logname-baseline-comparison.json`保留。该有限比较未被扩大为全局getter无影响证明。Main提供的旧紧凑输入保留24case全部字段，原raw657506B/SHA `5d0865a6f2f3f7d32f3b6a07df5e3528bb3f34d980f5a42166034b54991ddb81`。

只完成Echo受控消费者载体及独立验收这一子项。Forms整体仍受Celestial、Serpent生命周期失败阻塞；自然Watcher入口、原生时钟/UI、存档、网络、部署与可玩性未验证。未启动游戏、部署、发布或改动用户存档。


## 2026-11-27 — `v0.114.0` 实机适配与 `Forms`-before-`Spire1` Harmony 优先级修复

- **实测暴露问题**：隔离 `v0.114.0` 混合启动测试中，当 `Forms` 早于 `Spire1` 加载时，`CelestialDrawContinuationPatch`（原 `Priority.Last = 0`）与 `CelestialDrawHookContinuationPatch`（原默认 `Priority.Normal = 400`）分别与 `Spire1FtlPlayScope` / `Spire1ExhaustCausalPatch` 优先级打平，导致 `Forms` 抢先改写 `CardPileCmd.DrawInternal` 与 `Hook.AfterCardDrawn` 并使 `Spire1` 报 2 处补丁失败。
- **修复**：`mod/FormsCode/CelestialResourceTransactionPatch.cs` 将 10 个 `Celestial*ContinuationPatch` 转译器统一改为 `[HarmonyTranspiler, HarmonyPriority(-2)]`（严格排在 `Priority.Last (0)` 之后），保证任何加载顺序下 `Spire1` 均先转译、`Forms` 再通过 `RegisterForeignVoid2` 叠加。
- **同步更新**：`workshop/workshop_upload.vdf` 变更说明更新为 `v0.114.0`；Release `--no-incremental` 重编 0 错误，刷新 `Forms.pck.sha256` 与 `workshop/content/Forms`。
- **复测结果**：在独立 `v0.114.0` 副本中实测 `Forms` 先于 `Spire1 1.3.1` 加载，同时挂载工坊 `BaseLib 3.4.8`、`Watcher`、`Act4Heart` 与本地 `RitsuLib 0.6.16 (0.114.0)`，到达主菜单全程 0 报错（提交 `4d26773`，详报见 `../COMPAT-20261127.md`）。
