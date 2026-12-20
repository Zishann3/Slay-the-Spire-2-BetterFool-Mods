using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.ValueProps;

namespace BetterFool.BetterFoolCode.Patches;

/// <summary>
/// Reworks Anguish (苦闷) from single-hit (6 + 6 per Sadness, upgraded 8 + 8)
/// into a native 2-hit attack (4x2 + 4 per Sadness per hit, upgraded 6x2 + 6 per Sadness per hit).
/// </summary>
public static class AnguishPatch
{
    public const decimal BaseDamagePerHit = 4m;
    public const decimal ExtraDamagePerSadness = 4m;
    public const decimal UpgradeBaseDamageDelta = 2m;
    public const decimal UpgradeExtraDamageDelta = 2m;
    public const int BaseHitCount = 2;

    private const string HitVfxPath = "vfx/vfx_attack_blunt";
    private const string HitSfxPath = "blunt_attack.mp3";
    private const string CardsLocTable = "cards";
    private const string AnguishDescriptionKey = "ANGUISH.description";

    public static void LogPatchStatus()
    {
        bool canonicalVarsPatched = IsPatchedByThisMod(AccessTools.PropertyGetter(typeof(Anguish), "CanonicalVars"));
        bool onPlayPatched = IsPatchedByThisMod(AccessTools.Method(typeof(Anguish), "OnPlay"));
        bool onUpgradePatched = IsPatchedByThisMod(AccessTools.Method(typeof(Anguish), "OnUpgrade"));
        bool locPatched = IsPatchedByThisMod(AccessTools.Method(typeof(LocString), nameof(LocString.GetRawText)));

        Log.Info(
            $"[{MainFile.ModId}] AnguishPatch mounted: " +
            $"CanonicalVars={canonicalVarsPatched}, OnPlay={onPlayPatched}, " +
            $"OnUpgrade={onUpgradePatched}, LocString.GetRawText={locPatched}.");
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

    private static decimal CountSadnessCreatedThisCombat(CardModel card, Creature? _)
    {
        if (card.Owner == null || CombatManager.Instance?.History == null)
        {
            return 0m;
        }

        return CombatManager.Instance.History.Entries
            .OfType<CardGeneratedEntry>()
            .Count(entry => entry.Creator == card.Owner && entry.Card is Sadness);
    }

    internal static string GetLocalizedDescription()
    {
        string language = LocManager.Instance?.Language ?? "eng";

        return language switch
        {
            "zhs" =>
                "造成{CalculatedDamage:diff()}点伤害{HitCount:diff()}次。\n" +
                "你每在这场战斗中生成过一张[gold]悲伤[/gold]，造成的伤害就增加{ExtraDamage:diff()}。",
            "zht" =>
                "造成 {CalculatedDamage:diff()} 點傷害 {HitCount:diff()} 次。\n" +
                "本場戰鬥中你每創造一張[gold]悲傷[/gold]，就額外造成 {ExtraDamage:diff()} 點傷害。",
            _ =>
                "Deal {CalculatedDamage:diff()} damage {HitCount:diff()} times.\n" +
                "Deals {ExtraDamage:diff()} additional damage for each [gold]Sadness[/gold] you have created this combat."
        };
    }

    [HarmonyPatch(typeof(Anguish), "CanonicalVars", MethodType.Getter)]
    private static class AnguishCanonicalVarsPatch
    {
        private static bool Prefix(ref IEnumerable<DynamicVar> __result)
        {
            __result = new DynamicVar[]
            {
                new CalculationBaseVar(BaseDamagePerHit),
                new ExtraDamageVar(ExtraDamagePerSadness),
                new CalculatedDamageVar(ValueProp.Move).WithMultiplier(CountSadnessCreatedThisCombat),
                new HitCountVar(BaseHitCount)
            };
            return false;
        }
    }

    [HarmonyPatch(typeof(Anguish), "OnPlay")]
    private static class AnguishOnPlayPatch
    {
        private static bool Prefix(Anguish __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
        {
            __result = ExecuteReworkedOnPlayAsync(__instance, choiceContext, cardPlay);
            return false;
        }

        private static async Task ExecuteReworkedOnPlayAsync(Anguish card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            ArgumentNullException.ThrowIfNull(cardPlay.Target, nameof(cardPlay.Target));

            int hitCount = card.DynamicVars.HitCount.IntValue;
            await DamageCmd.Attack(card.DynamicVars.CalculatedDamage)
                .WithHitCount(hitCount)
                .FromCard(card, cardPlay)
                .Targeting(cardPlay.Target)
                .WithHitFx(HitVfxPath, null, HitSfxPath)
                .Execute(choiceContext);
        }
    }

    [HarmonyPatch(typeof(Anguish), "OnUpgrade")]
    private static class AnguishOnUpgradePatch
    {
        private static bool Prefix(Anguish __instance)
        {
            __instance.DynamicVars.CalculationBase.UpgradeValueBy(UpgradeBaseDamageDelta);
            __instance.DynamicVars.ExtraDamage.UpgradeValueBy(UpgradeExtraDamageDelta);
            return false;
        }
    }

    [HarmonyPatch(typeof(LocString), nameof(LocString.GetRawText))]
    private static class AnguishDescriptionLocPatch
    {
        private static void Postfix(LocString __instance, ref string __result)
        {
            if (string.Equals(__instance.LocTable, CardsLocTable, StringComparison.Ordinal)
                && string.Equals(__instance.LocEntryKey, AnguishDescriptionKey, StringComparison.Ordinal))
            {
                __result = GetLocalizedDescription();
            }
        }
    }
}
