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
  没加时的默认位置是共享 AppData `G:\appdata\C-Users-o_Obl\Roaming\SlayTheSpire2\logs\godot.log`, 并按启动时间轮转出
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
