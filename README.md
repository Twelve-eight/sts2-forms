# Forms: Stance Forms（观者三形态流派）

`Forms` 是独立模组，不是 `Spire1` 的插件，也不以 `Spire1` 为编译期依赖。在自定义对局中为观者（Watcher）提供可选修正**姿态形态（Stance Forms）**：将平静 / 愤怒 / 神格切换为三组双形态效果组合。

> **English**: Standalone optional custom-run modifier (**Stance Forms**) for the Watcher: transforms Calm, Wrath, and Divinity into paired Form effects. Requires BaseLib and a compatible Watcher mod; safely hides the modifier when Watcher is absent.

- **Current Version**: `0.1.1`（rebuilt & verified against Slay the Spire 2 **`v0.114.0`**, `min_game_version: 0.113.0`）
- **Steam Workshop**: [3846650387](https://steamcommunity.com/sharedfiles/filedetails/?id=3846650387)
- **Dependencies**:
  - [BaseLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3737335127) `>= 3.4.8`
  - 兼容的 [Watcher](https://steamcommunity.com/sharedfiles/filedetails/?id=3747526116) 模组（游玩必需；未安装时不提供入口且不阻塞其他模组）

## 安装 / Installation

- **创意工坊**：订阅 [Forms: Stance Forms](https://steamcommunity.com/sharedfiles/filedetails/?id=3846650387)、[BaseLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3737335127) 与 [Watcher](https://steamcommunity.com/sharedfiles/filedetails/?id=3747526116)。
- **手动安装**：从本仓库 [Releases](https://github.com/Twelve-eight/sts2-forms/releases) 下载压缩包，解压至 `<Slay the Spire 2>/mods/`，得到 `mods/Forms/{Forms.dll,Forms.pck,Forms.json}`（玩家包不含 `tests/` 下的测试载体）。
- **启用方式**：新建游戏 → 自定义模式 → 勾选“姿态形态”；未选中时普通对局不改变原版数值与结算效果。

## 与 Spire1 的关系 / Coexistence with Spire1

- `v0.1.1` 将 10 个 `Celestial*ContinuationPatch` 转译器统一设为 `HarmonyPriority(-2)`，稳定排在 `Spire1` 之后，兼容与拆分版 `Spire1`（`>= 1.3.0`）任意加载顺序共存。
- 仍内置旧 Forms 模型的早期 `Spire1`（`<= 1.2.3`）会与本模组定义相同的 10 个 `SPIRE1-*` ID，本模组在检测到旧包时会 fail-closed 保护。

## 生命周期与验证边界 / Lifecycle & Verification

- 重复初始化、重复 `ModelDb.Init` 与同程序集晚加载均按幂等设计；若检测到同简单名多程序集身份冲突则 fail-closed 并要求重启，不宣称热替换可用。
- 当前设计与契约见 [DEVELOP.md](DEVELOP.md)，历次构建与隔离验证记录见 [DEVLOG.md](DEVLOG.md)；两项内部测试工程位于 `tests/FormsNativeSmoke` 与 `tests/FormsSaveGuardSmoke`，不进入玩家发布包。

## 从源码构建 / Building from source

```bash
dotnet build mod/Forms.csproj -c Release \
  -p:Sts2Path="<path-to-Slay-the-Spire-2>" \
  -p:CopyToModsFolderOnBuild=false
```
