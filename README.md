# Forms: Stance Forms（观者三形态流派）

`Forms` 是独立模组，不是 [Spire1](https://github.com/Twelve-eight/sts2-spire1) 的插件，也不依赖 `Spire1`。在自定义对局中为观者（Watcher）提供可选修正 **姿态形态（Stance Forms）**：将观者的三种姿态切换为三组强力双形态效果组合。

> **English**: Standalone optional custom-run modifier (**Stance Forms**) for the Watcher: swaps Calm, Wrath, and Divinity for paired Form effects (Void + Serpent, Demon + Reaper, Echo + Celestial). Requires BaseLib and a compatible Watcher mod; safely hides the modifier when Watcher is absent.

- **Current Version**: `0.1.1`（built & verified against Slay the Spire 2 **`v0.114.0`**; `min_game_version: 0.113.0` is retained from earlier releases and **has not been runtime-verified on pre-`0.114.0` hosts (`[U]`)** — players on older game builds should upgrade to `v0.114.0` if load issues occur）
- **Steam Workshop**: [3846650387](https://steamcommunity.com/sharedfiles/filedetails/?id=3846650387)
- **Dependencies**:
  - [BaseLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3737335127) `>= 3.4.8` ([GitHub Releases](https://github.com/Alchyr/BaseLib-StS2/releases))
  - 兼容的 [Watcher](https://steamcommunity.com/sharedfiles/filedetails/?id=3747526116) 模组（游玩必需；未安装时隐藏该自定义修正且不阻塞其他模组）

## 形态替换效果 / Stance Transformations

- **平静（Calm） → 虚空形态 + 蛇之形态（Void Form + Serpent Form）**：每回合提供先见与抽牌/回能协同。
- **愤怒（Wrath） → 恶魔形态 + 死神形态（Demon Form + Reaper Form）**：回合开始获得力量，并以回合末灵魂/吸血收益取代双倍受击。
- **神格（Divinity） → 回响形态 + 天人形态（Echo Form + Celestial Form）**：提供核心牌双发与高额爆发循环。

## 安装 / Installation

- **创意工坊**：订阅 [Forms: Stance Forms](https://steamcommunity.com/sharedfiles/filedetails/?id=3846650387)、[BaseLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3737335127) 与 [Watcher](https://steamcommunity.com/sharedfiles/filedetails/?id=3747526116)。
- **手动安装**：从本仓库 [Releases](https://github.com/Twelve-eight/sts2-forms/releases) 下载压缩包，解压至 `<Slay the Spire 2>/mods/`，得到 `mods/Forms/{Forms.dll,Forms.pck,Forms.json}`（**请勿**同时启用工坊版与手动本地版；发布包不含 `tests/` 下的开发测试工程）。
- **启用方式**：新建游戏 → 自定义模式 → 勾选“姿态形态”；未选中时普通对局不改变原版数值与结算效果。

## 与 Spire1 的兼容关系 / Coexistence with Spire1

- `v0.1.1` 将 10 个续行转译补丁统一设为 `HarmonyPriority(-2)`，稳定排在 [Spire1](https://github.com/Twelve-eight/sts2-spire1) 之后，与拆分版 `Spire1`（`>= 1.3.0`）按任意加载顺序同装均可正常启动。
- 仍内置旧 Forms 模型的早期 `Spire1`（`<= 1.2.3`）会与本模组重复定义相同的 10 个 `SPIRE1-*` ID；本模组检测到旧版 `Spire1` 或同名程序集重复加载时会主动停用自身功能并在日志提示重启，避免存档冲突。

## 从源码构建 / Building from source

前置要求：**.NET 9 SDK** 与已安装的《杀戮尖塔 2》。

```bash
dotnet build mod/Forms.csproj -c Release \
  -p:Sts2Path="<path-to-Slay-the-Spire-2>" \
  -p:CopyToModsFolderOnBuild=false
```

构建产物位于 `mod/.godot/mono/temp/bin/Release/Forms.{dll,pck}`（配合 `mod/Forms.json`）。详细设计契约与历史记录见 [DEVELOP.md](DEVELOP.md) 与 [DEVLOG.md](DEVLOG.md)。
