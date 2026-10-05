# FormsSaveGuardSmoke (TEST ONLY)

独立测试载体 mod, 用于验证生产 `Spire1` 的缺 Forms 修正存档保护
(`FormsMissingModifierSaveGuardPatch`), 以及引擎真实 `ModifierModel.FromSerializable` 路径.

本工程不是产品 mod, 不进入发布链. 它没有 Spire1 / Forms / Watcher 的编译期引用, 只引用引擎
(`sts2.dll`, `0Harmony.dll`) 与 `BaseLib`.

## 测试契约

- 目标框架: `Godot.NET.Sdk/4.5.1` + `net9.0`.
- 引擎引用: `0Harmony.dll` 与 `sts2.dll` 均取 `$(Sts2DataDir)` 路径, `Private=false`.
- Publicizer 只作用于 `sts2` (`<Publicize Include="sts2" />`), 不触碰其它程序集.
- 无 `FormsDllPath`, 无 `ProjectReference`, 无自动部署 / Publish / copy-to-mods target.
- manifest: `has_pck=false`, `has_dll=true`, dependencies = 仅 `BaseLib`.
- 自有 Initializer 只扫描本程序集安装 `NGame._Ready` postfix, 并验证实际 owner 命中; 失败不吞.

## 运行开关 (只有 hub 显式传参才运行)

- `--forms-save-guard-smoke`: 在 Godot 主线程且游戏启动完成后运行 4 个检查面.

未传参时 runner 完全不启动.

## 证据路径

复用环境变量 `SPIRE1_FORM_SMOKE_REPORT`. 只允许写入
`G:\omp works\.tmp\forms-independent-20261005` 之下, 输出:

- `forms-save-guard-smoke.json`

JSON 记录每项真实 API 调用 / 返回类型 / exception / patch owner / 最终 `passed` 与 `exitCode`.
绝不写入共享存档或 C:.

## 覆盖范围

1. 记录引擎 `ModifierModel.FromSerializable` 的真实 Harmony `PatchInfo` 中 owner `Spire1` 的
   保护 prefix 签名与 priority; 无该 owner 时该场景不算验收.
2. 按引擎身份生成方式 (`ModelDb.GetCategory(typeof(ModifierModel))`) 构造精确
   `SPIRE1-FORM_STANCE_MODIFIER` raw `SerializableModifier`, 反射 Forms 公开严格
   `IsAvailable` 签名, 实际调用 `FromSerializable`; Forms/Watcher 不可用时必须是明确
   `InvalidOperationException`, 不得是 `DeprecatedModifier`.
3. 从 `ModelDb.GoodModifiers`/`BadModifiers` 真实列表选一个 vanilla 修正做
   `ToSerializable` -> `FromSerializable`, 要求身份与具体 Type 保留.
4. 构造一个精确非 Forms 未知 modifier, 要求走引擎现有 `DeprecatedModifier` 路径, 证明保护没有
   封锁所有未知修正.

## 明确不做

不启动对局 / 战斗, 不读写真实 save, 不更改 mod 选择 / 共享 config / 默认游戏目录, 不调用第二次
`ModelDb.Init`. 只验证该实际反序列化调用, 不宣称跨进程旧档已通过.

## 构建 (hub 执行, 本写集不构建)

```
dotnet build FormsSaveGuardSmoke.csproj -c Release
```