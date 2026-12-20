using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

namespace BetterFool.BetterFoolCode.Patches;

/// <summary>
/// Reworks AllIsWell (万事无忧) and AllIsWellPower:
/// - Card: 1 cost, Power, applies 4 AllIsWellPower; Upgrade adds Innate instead of increasing stacks (remains 4).
/// - Power: removes "gain Block on Sadness created" trigger; instead triggers in BeforeSideTurnEndEarly
///   (strictly BEFORE CombatManager.DoTurnEnd / SadnessAutoExhaustPatch) to grant Amount * SadnessInHand Block.
/// - Localization: updates both card description and power descriptions (smartDescription + description).
/// </summary>
public static class AllIsWellPatch
{
    public const decimal BaseBlockPerSadness = 4m;

    private const string CardsLocTable = "cards";
    private const string PowersLocTable = "powers";
    private const string AllIsWellCardDescKey = "ALL_IS_WELL.description";
    private const string AllIsWellPowerDescKey = "ALL_IS_WELL_POWER.description";
    private const string AllIsWellPowerSmartDescKey = "ALL_IS_WELL_POWER.smartDescription";

    private static readonly Action<PowerModel>? FlashPowerDelegate = CreateFlashDelegate();

    private static Action<PowerModel>? CreateFlashDelegate()
    {
        MethodInfo? flashMethod = AccessTools.Method(typeof(PowerModel), "Flash");
        return flashMethod != null ? AccessTools.MethodDelegate<Action<PowerModel>>(flashMethod) : null;
    }

    public static void LogPatchStatus()
    {
        bool canonicalVarsPatched = IsPatchedByThisMod(AccessTools.PropertyGetter(typeof(AllIsWell), "CanonicalVars"));
        bool onUpgradePatched = IsPatchedByThisMod(AccessTools.Method(typeof(AllIsWell), "OnUpgrade"));
        bool oldTriggerPatched = IsPatchedByThisMod(AccessTools.Method(typeof(AllIsWellPower), nameof(AllIsWellPower.AfterCardGeneratedForCombat)));
        bool turnEndEarlyPatched = IsPatchedByThisMod(AccessTools.Method(typeof(AbstractModel), nameof(AbstractModel.BeforeSideTurnEndEarly)));
        bool locPatched = IsPatchedByThisMod(AccessTools.Method(typeof(LocString), nameof(LocString.GetRawText)));

        Log.Info(
            $"[{MainFile.ModId}] AllIsWellPatch mounted: " +
            $"CanonicalVars={canonicalVarsPatched}, OnUpgrade={onUpgradePatched}, " +
            $"OldTriggerDisabled={oldTriggerPatched}, BeforeSideTurnEndEarly={turnEndEarlyPatched}, " +
            $"Loc={locPatched}, FlashDelegateReady={FlashPowerDelegate != null}.");
    }

    private static bool IsPatchedByThisMod(MethodBase? method)
    {
        if (method == null)
        {
            return false;
        }

        HarmonyLib.Patches? info = Harmony.GetPatchInfo(method);
        return info != null && info.Owners.Contains(MainFile.ModId);
    }

    internal static string GetCardDescription()
    {
        string language = LocManager.Instance?.Language ?? "eng";

        return language switch
        {
            "zhs" => "回合结束时，你的手牌中每有一张[gold]悲伤[/gold]，获得{AllIsWellPower:diff()}点[gold]格挡[/gold]。",
            "zht" => "回合結束時，你的手牌中每有一張[gold]悲傷[/gold]，獲得 {AllIsWellPower:diff()} 點[gold]格擋[/gold]。",
            _ => "At the end of your turn, gain {AllIsWellPower:diff()} [gold]Block[/gold] for each [gold]Sadness[/gold] in your [gold]Hand[/gold]."
        };
    }

    internal static string GetPowerStaticDescription()
    {
        string language = LocManager.Instance?.Language ?? "eng";
        int baseAmount = (int)BaseBlockPerSadness;

        return language switch
        {
            "zhs" => $"回合结束时，你的手牌中每有一张[gold]悲伤[/gold]，获得[blue]{baseAmount}[/blue]点[gold]格挡[/gold]。",
            "zht" => $"回合結束時，你的手牌中每有一張[gold]悲傷[/gold]，獲得 [blue]{baseAmount}[/blue] 點[gold]格擋[/gold]。",
            _ => $"At the end of your turn, gain [blue]{baseAmount}[/blue] [gold]Block[/gold] for each [gold]Sadness[/gold] in your [gold]Hand[/gold]."
        };
    }

    internal static string GetPowerSmartDescription()
    {
        string language = LocManager.Instance?.Language ?? "eng";

        return language switch
        {
            "zhs" => "回合结束时，你的手牌中每有一张[gold]悲伤[/gold]，获得[blue]{Amount}[/blue]点[gold]格挡[/gold]。",
            "zht" => "回合結束時，你的手牌中每有一張[gold]悲傷[/gold]，獲得 [blue]{Amount}[/blue] 點[gold]格擋[/gold]。",
            _ => "At the end of your turn, gain [blue]{Amount}[/blue] [gold]Block[/gold] for each [gold]Sadness[/gold] in your [gold]Hand[/gold]."
        };
    }

    [HarmonyPatch(typeof(AllIsWell), "CanonicalVars", MethodType.Getter)]
    private static class AllIsWellCanonicalVarsPatch
    {
        private static bool Prefix(ref IEnumerable<DynamicVar> __result)
        {
            __result = new DynamicVar[] { new PowerVar<AllIsWellPower>(BaseBlockPerSadness) };
            return false;
        }
    }

    [HarmonyPatch(typeof(AllIsWell), "OnUpgrade")]
    private static class AllIsWellOnUpgradePatch
    {
        private static bool Prefix(AllIsWell __instance)
        {
            __instance.AddKeyword(CardKeyword.Innate);
            return false;
        }
    }

    /// <summary>
    /// Disable vanilla "gain Block whenever Sadness is created" trigger on AllIsWellPower.
    /// </summary>
    [HarmonyPatch(typeof(AllIsWellPower), nameof(AllIsWellPower.AfterCardGeneratedForCombat))]
    private static class AllIsWellPowerDisableOldTriggerPatch
    {
        private static bool Prefix(ref Task __result)
        {
            __result = Task.CompletedTask;
            return false;
        }
    }

    /// <summary>
    /// Execute AllIsWellPower during BeforeSideTurnEndEarly (same phase as PlatingPower),
    /// which runs strictly BEFORE CombatManager.DoTurnEnd (where Sadness auto-exhaust runs).
    /// </summary>
    [HarmonyPatch(typeof(AbstractModel), nameof(AbstractModel.BeforeSideTurnEndEarly))]
    private static class AllIsWellPowerTurnEndPatch
    {
        private static bool Prefix(
            AbstractModel __instance,
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants,
            ref Task __result)
        {
            if (__instance is not AllIsWellPower power)
            {
                return true;
            }

            __result = TriggerAllIsWellTurnEndAsync(power, side, participants);
            return false;
        }

        private static async Task TriggerAllIsWellTurnEndAsync(
            AllIsWellPower power,
            CombatSide side,
            IEnumerable<Creature> participants)
        {
            if (side != CombatSide.Player
                || power.Owner == null
                || power.Owner.IsDead
                || power.Amount <= 0
                || !participants.Contains(power.Owner))
            {
                return;
            }

            Player? player = power.Owner.Player;
            if (player == null)
            {
                return;
            }

            CardPile? hand = PileType.Hand.GetPile(player);
            if (hand == null || hand.IsEmpty)
            {
                return;
            }

            int sadnessCount = hand.Cards.OfType<Sadness>().Count();
            if (sadnessCount <= 0)
            {
                return;
            }

            decimal totalBlock = (decimal)power.Amount * sadnessCount;
            Log.Info(
                $"[{MainFile.ModId}] AllIsWellPower BeforeSideTurnEndEarly: " +
                $"Hand has {sadnessCount} Sadness, Amount={power.Amount} -> granting {totalBlock} Block (before Sadness auto-exhaust).");

            FlashPowerDelegate?.Invoke(power);
            await CreatureCmd.GainBlock(power.Owner, totalBlock, ValueProp.Unpowered, null);
        }
    }

    [HarmonyPatch(typeof(LocString), nameof(LocString.GetRawText))]
    private static class AllIsWellDescriptionLocPatch
    {
        private static void Postfix(LocString __instance, ref string __result)
        {
            if (string.Equals(__instance.LocTable, CardsLocTable, StringComparison.Ordinal)
                && string.Equals(__instance.LocEntryKey, AllIsWellCardDescKey, StringComparison.Ordinal))
            {
                __result = GetCardDescription();
                return;
            }

            if (string.Equals(__instance.LocTable, PowersLocTable, StringComparison.Ordinal))
            {
                if (string.Equals(__instance.LocEntryKey, AllIsWellPowerSmartDescKey, StringComparison.Ordinal))
                {
                    __result = GetPowerSmartDescription();
                }
                else if (string.Equals(__instance.LocEntryKey, AllIsWellPowerDescKey, StringComparison.Ordinal))
                {
                    __result = GetPowerStaticDescription();
                }
            }
        }
    }
}
