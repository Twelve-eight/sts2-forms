---
name: verify-sts2-forms
description: 验证 sts2-forms 独立 mod 的构建,程序集身份,PCK 资源,Harmony 补丁与隔离实机证据;用于 Forms 拆分或发布前检查.
---

# verify-sts2-forms

## 何时使用

需要验证 `G:\omp works\Sts\sts2-forms` 的独立 Forms mod,拆分后的 Spire1 配套,测试载体或发布包时使用.

## 先读

- `G:\omp works\Sts\sts2-forms\DEVELOP.md`
- `G:\omp works\Sts\sts2-forms\DEVLOG.md`
- `G:\omp works\Sts\sts2-spire1\docs\DEVELOP-forms-independent-20261005.md`
- 两个 test-only 工程:`G:\omp works\Sts\sts2-forms\tests\FormsNativeSmoke`,`G:\omp works\Sts\sts2-forms\tests\FormsSaveGuardSmoke`
- 中央证据:`G:\omp works\.tmp\forms-independent-20261005` 下的 `forms-build-r5.log`,`forms-build-r5-status.json`,`forms-independent-r5-gates.json`,`forms-pck-r4.json`,`native-forms-r4-startup\matrix-summary.json`,`native-smoke-build-r6.log`,`smoke-controller-evidence-selfcheck.json`

## 可复用检查

### 构建与缓存

- 隔离 `Output`/`obj`,NuGet,临时目录和工具缓存全部落在 G:,不写 C:.
- 显式确认没有 auto-copy 目标;普通构建不得写任何游戏安装,尤其不得写 Steam 副本.

### 程序集与身份

- 用 PE `AssemblyRef` 与 `TypeDef` 检查真实依赖和类型,不用字符串包含代替.
- 10 个 `SPIRE1-*` CustomID 必须按精确集合相等检查.
- 生产包不得包含 test carrier 类型.

### PCK 与本地化

- 检查 PCK 表,MD5 与本地化源字节归属,不能只按文件名判断.
- `Forms.pck` 只应包含 `Forms/` 资源;`FormsCode/**` 不得进入资源包.

### Harmony API

- `Harmony.GetPatchInfo(MethodBase)` 返回 `HarmonyLib.Patches`,不是 `HarmonyLib.PatchInfo`.
- owner,目标方法与补丁签名要按实际 `PatchInfo` 条目核对,不能直接调用 prefix 冒充已安装.

### 生命周期

- Godot/Harmony 操作必须落在已知主线程入口;晚加载由有界主线程 pump 消费.
- 绑定/关闭要有代数核对;检测到同名程序集真替换时 fail closed 并要求重启.
- 不宣称热替换,热卸载或跨进程旧档已通过.

### 验证脚本

- 验证脚本必须显式 `exit 0`,避免继承旧的 `LASTEXITCODE`.
- 新字节必须重新构建并做实机绑定验证;旧字节或旧日志不能代替新字节实机证据.

## 证据分层

区分源码证据,编译证据,隔离原生证据与未验证边界;未知 UI,长战斗,跨进程读档,多人,性能不得写成通过.

## 权限边界

本技能不授权未来自动启动可见游戏,写 Steam 副本,改共享 `mod_configs`,自动切换模型/路由或启用未指定计费路由.
## 2026-10-05 实机烟测的易错门禁

- `PlayCardAction.ExecuteAction` 在 `CanPlay` 或 `IsValidTarget` 不通过时会 Cancel 并返回, 但 `GameAction.Execute` 的 finally 可能仍把 State 置为 Finished 并完成 CompletionTask. 完成不等于真实出牌; 入场必须有实际 marker/carrier/effects, 普通牌以 CardPlay history 等实际副作用证明. `CardLeftHand` 单独也不足以证明成功, 特别是 pile 为 null 时.
- 当前 Watcher `Crescendo` 与 `Tranquility` 的 `TargetType.None` 要传 null; Strike 的 `AnyEnemy` 才传敌方目标. 不给全部牌同一个 enemy 参数. 失效后不要在创建/入手测试牌的诊断中预调用 CanPlay, 否则提前消耗真实 action 的 guard 故障路径.
- 本机 `TaskHelper.RunSafely` 对异常仍发布 `UnobservedFault`, 即使外层等待了 GameAction. 预期 fail-closed 异常必须保留 raw 证据, 并按 Exception reference identity 关联到已执行/已settled的真实 action; 不准按 Forms 文本吞掉所有异常. timeout/pending/无fault cancelled仍不是显式拒绝.
- 不能只检测能量增加: fail-closed 时能量支付下降, HP/block/marker/power/history变化同样是不安全副作用. 当前真实r5 Shutdown负例已在 `G:\omp works\.tmp\forms-independent-20261005\r5-shutdown-baseline-confirmed.json` 记录, 此负例不是安全验收.
- Godot SDK可重写 `IntermediateOutputPath` 回 `.godot/mono/temp/obj`; 仅给 `BaseIntermediateOutputPath` 不保证obj隔离. 同时显式设置 OutputPath, BaseIntermediateOutputPath, IntermediateOutputPath, MSBuildProjectExtensionsPath 到G:独占隔离目录, 并核对实际MSBuild属性.
- PowerShell变量大小写不敏感, 不能把 `$error` 或 `$pid` 当本地普通变量. 控制器r13的 `$error` 在实际启动前已真实失败; r20窄修改 `$launchError` 后实际启动成功, 原故障现场保留. AST通过不能代替跑到Process.Start.
- pump挂SceneTree.Root不自动证明战中/暂停树中持续运行. `ProcessMode.Inherit` 在暂停场景的行为需记录真实paused/process证据; 不在测试直接调 TryBind 掩盖生产消费问题. Terminal/Shutdown与故意进程驻留Safety owner须分别记录, 不称真热卸载.