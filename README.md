# BetterFool

《杀戮尖塔 2》（Slay the Spire 2）Mod —— 优化与重做愚者「悲喜」体系的核心卡牌机制与数值。

A *Slay the Spire 2* mod that reworks and streamlines the Fool's Sadness/Joy archetype cards for smoother hand management and stronger synergy.

- **Steam Workshop / Steam 创意工坊**：[待补充 / Coming Soon](https://steamcommunity.com/sharedfiles/filedetails/?id=YOUR_WORKSHOP_ID)
- **Required Dependency / 前置依赖**：`BaseLib` (`>= 3.4.10`, Steam Workshop ID: `3737335127`)
- **Target Game Version / 适配游戏版本**：Slay the Spire 2 `v0.115.0` (`.NET 9.0` / MegaDot `4.5.1`)

---

## 核心改动 / Core Changes

### 1. 悲伤 / Sadness
- **中文**：每张「悲伤」在手牌中独立保留最多 **3 回合**，回合结束时倒计时递减并实时刷新卡面；倒计时归零后触发原生**消耗**并腾出手牌位。离手（弃牌、洗回抽牌堆等）后倒计时重置为 3；图鉴与非手牌预览默认显示 3。
- **English**: Each *Sadness* instance tracks its own **3-turn** Retain countdown in Hand, dynamically displayed on the card. When it reaches 0 at turn end, it triggers standard **Exhaust** before next turn's draw. Leaving Hand resets its counter to 3; out-of-hand previews always show 3.

### 2. 活跃气氛 / Brighten Up
- **中文**：1 费技能（升级后 **0 费**），**消耗**。改为**先**向手牌中加入 2 张「喜悦」，**再**向手牌中加入 2 张「悲伤」（满手牌时优先保留「喜悦」、多余「悲伤」溢出至弃牌堆）；升级不再增加生成张数。
- **English**: 1-cost Skill (**0-cost** when upgraded), **Exhaust**. Adds 2 *Joy* to Hand **first**, then adds 2 *Sadness* (on full hand, *Joy* enters Hand first while overflowing *Sadness* goes to Discard). Upgrading reduces cost to 0 instead of adding extra *Joy*.

### 3. 悲痛一击 / Mourning Blow
- **中文**：0 费攻击，造成 **9（升级 12）** 点伤害，向手牌中加入 1 张「悲伤」，**消耗**。每当你消耗一张「悲伤」（含 3 回合自动消耗）时，将消耗堆中的原「悲痛一击」实例移回手牌（保留升级/附魔状态；回合结束触发时延迟至弃牌后回手，避免被误弃；满手牌时安全留在消耗堆）。
- **English**: 0-cost Attack. Deal **9 (12)** damage, add 1 *Sadness* to Hand, and **Exhaust**. Whenever you Exhaust a *Sadness* (including turn-end auto-exhaust), return original *Mourning Blow* instances from your Exhaust Pile to Hand (turn-end returns defer until after hand flush; overflow stays safely in Exhaust).

### 4. 苦闷 / Anguish
- **中文**：1 费攻击，改为原生 **2 段攻击**：造成 **4（升级 6）** 点伤害 **2 次**；本场战斗每生成 1 张「悲伤」，每段伤害额外增加 **4（升级 6）**（力量/虚弱/易伤独立作用于每一段）。
- **English**: 1-cost Attack, reworked into a native **2-hit** attack: Deal **4 (6)** damage **2 times**. Deals **4 (6)** additional damage per hit for each *Sadness* created this combat (Strength/Weak/Vulnerable apply independently to each hit).

### 5. 万事无忧 / All Is Well
- **中文**：1 费能力，移除“生成悲伤时立即加甲”，改为**回合结束时，手牌中每有一张「悲伤」，获得 4 点格挡**（结算严格早于「悲伤」自动消耗，剩余 1 回合的「悲伤」也会先提供格挡再消耗）；升级后仅新增**固有**词条（数值维持 4）。
- **English**: 1-cost Power. Replaced the on-create trigger with: **At the end of your turn, gain 4 Block for each *Sadness* in your Hand** (resolves strictly before *Sadness* turn-end auto-exhaust). Upgrading adds **Innate** instead of increasing stacks (remains 4).

---

## 本地编译指南 / Building from Source

### 环境要求 / Prerequisites
- [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)（或更高兼容版本，如 .NET 10.0 SDK）
- 已安装《杀戮尖塔 2》（Slay the Spire 2）与创意工坊前置 `BaseLib`
- [MegaDot 4.5.1](https://megadot.megacrit.com/)（仅在需要重新导出 `.pck` 时需要）

### 配置本机路径 / Local Path Setup
`Sts2PathDiscovery.props` 会自动尝试从 Steam 注册表或默认目录定位游戏路径。如果本机路径不同或需要导出 `.pck`，请在项目根目录手动新建 `Directory.Build.props`（已被 `.gitignore` 忽略，不会提交到仓库）：

```xml
<Project>
    <PropertyGroup>
        <!-- Path to MegaDot 4.5.1 Mono executable (used by dotnet publish to export .pck) -->
        <GodotPath>D:/MegaDot/MegaDot_v4.5.1-stable_mono_win64_console.exe</GodotPath>

        <!-- Optional: override Slay the Spire 2 install directory if auto-discovery fails -->
        <!-- <Sts2Path>C:/Program Files (x86)/Steam/steamapps/common/Slay the Spire 2</Sts2Path> -->
    </PropertyGroup>
</Project>
```

### 编译与打包命令 / Build & Publish Commands
- **仅修改 C# 代码时（快速构建 `.dll` 并自动复制到 `<Sts2Path>/mods/BetterFool/`）**：
  ```bash
  dotnet build -c Release
  ```
- **首次打包或修改了 Godot 资源（需要导出 `.pck`）**：
  ```bash
  dotnet publish -c Release
  ```

---

## 开源协议 / License
本项目基于 [MIT License](LICENSE) 开源。
