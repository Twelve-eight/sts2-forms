# Forms 独立 mod

Forms 是独立 mod,不是 Spire1 的插件,也不以 Spire1 为编译期依赖.玩家包只有 `Forms.dll`,`Forms.pck`,`Forms.json`;不分发 test carrier,也不需要共享 config 开关.

## 安装

1. 将 `Forms.dll`,`Forms.pck`,`Forms.json` 放入 mod loader 识别的 `Forms` 目录.
2. 同时安装 BaseLib >= 3.4.5,以及一个兼容的 Watcher.
3. 入口是自定义 run modifier"姿态形态";只有选中该 modifier 的自定义对局才启用,不默认对所有普通局开启.
4. 未安装 Watcher 时,Forms 不提供入口与桥接,但不应阻塞其它 mod.

中文名称沿用 Forms 现有本地化文案,不另行发明译名.

## 与 Spire1 的关系

- 可与本轮配套拆分版 Spire1 同挂.
- 仍含 Forms 类型的旧 Spire1 与 Forms 同挂时,会重复定义相同的 10 个 `SPIRE1-*` ID,存在冲突风险;不得写成已兼容.
- 当前 canonical/Workshop 旧包未覆盖上述配套;如果同时使用 Spire1,必须使用本轮经过验证的拆分版配套,而不是旧包.
- 保留旧 `SPIRE1-*` CustomID 只表示身份延续;不等于旧档解析,跨进程读档或多人同步已通过.

## 生命周期边界

- 重复初始化,重复 ModelDb.Init,同一程序集身份的晚加载:设计目标为幂等,并由已知 Godot 主线程入口/有界 pump 消费.
- 检测到同名程序集真替换或同 simple name 多程序集身份冲突:fail closed,并要求重启进程;不宣称真实热替换或热卸载可用.

## 验证与证据

- 验证数字以 `DEVLOG.md` 最新中央段与中央证据 JSON 为准;本 README 不复制测试数,版本 hash 或通过承诺.
- 当前设计与契约:`G:\omp works\Sts\sts2-forms\DEVELOP.md`.
- 上游契约:`G:\omp works\Sts\sts2-spire1\docs\DEVELOP-forms-independent-20261005.md`.
- 两个 test-only 工程:`G:\omp works\Sts\sts2-forms\tests\FormsNativeSmoke`,`G:\omp works\Sts\sts2-forms\tests\FormsSaveGuardSmoke`;它们不进入玩家包.
- 当前 r40 中央证据路径:`G:\omp works\.tmp\forms-independent-20261005\forms-build-r40.log`,`forms-build-r40-status.json`,`forms-independent-r40-gates.json`,`native-r40-effects-r40\matrix-summary.json`,`native-r40-lifecycle-r40\matrix-summary.json`,`native-r40-runtime-safety-r40\matrix-summary.json`,`native-r40-unselected-r40\matrix-summary.json`,`native-r40-shutdown-r40\matrix-summary.json`,`native-r40-terminal-r40\matrix-summary.json`,`native-r40-r8-startup-matrix-r40\matrix-summary.json`,`Forms-Beta-20261005-r40-evidence.json`.

## 未验证边界

- UI 视觉,长战斗,跨进程读档,多人,性能均未知;不得据现有证据写成已通过.
- 新字节必须重新构建并单独做实机绑定验证.
