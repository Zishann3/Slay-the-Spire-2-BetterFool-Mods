using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;

namespace BetterFool.BetterFoolCode.Patches;

/// <summary>
/// Reworks BrightenUp (活跃气氛):
/// - Play order: adds Joy cards to Hand first, then adds Sadness cards to Hand (preserving native overflow & Exhaust).
/// - Upgrade: reduces base energy cost by 1 (1 -> 0) instead of increasing Joy count (stays 2 Joy + 2 Sadness).
/// - Description: swaps the Sadness and Joy lines across all localizations while preserving SmartFormat placeholders and BBCode.
/// </summary>
public static class BrightenUpPatch
{
    private const string JoyVarKey = "Joy";
    private const string SadnessVarKey = "Sadness";
    private const string JoySfxPath = "event:/sfx/characters/fugitive/fugitive_joy";
    private const string CardsLocTable = "cards";
    private const string BrightenUpDescriptionKey = "BRIGHTEN_UP.description";

    public static void LogPatchStatus()
    {
        MethodInfo? onPlay = AccessTools.Method(typeof(BrightenUp), "OnPlay");
        MethodInfo? onUpgrade = AccessTools.Method(typeof(BrightenUp), "OnUpgrade");
        MethodInfo? getRawText = AccessTools.Method(typeof(LocString), nameof(LocString.GetRawText));

        bool onPlayPatched = IsPatchedByThisMod(onPlay);
        bool onUpgradePatched = IsPatchedByThisMod(onUpgrade);
        bool locPatched = IsPatchedByThisMod(getRawText);

        Log.Info(
            $"[{MainFile.ModId}] BrightenUpPatch mounted: OnPlay={onPlayPatched}, OnUpgrade={onUpgradePatched}, LocString.GetRawText={locPatched}.");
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

    /// <summary>
    /// Swap the Sadness block and Joy block in BRIGHTEN_UP.description so Joy comes first.
    /// Supports both 2-line languages (zhs/zht/eng/jpn/etc.) and multi-line languages (e.g. kor).
    /// </summary>
    internal static string SwapSadnessAndJoyLines(string rawText)
    {
        if (string.IsNullOrEmpty(rawText))
        {
            return rawText;
        }

        string normalized = rawText.Replace("\r\n", "\n");
        string[] lines = normalized.Split('\n');

        int sadnessLineIndex = Array.FindIndex(lines, static l => l.Contains("{Sadness", StringComparison.Ordinal));
        int joyLineIndex = Array.FindIndex(lines, static l => l.Contains("{Joy", StringComparison.Ordinal));

        if (sadnessLineIndex == 0 && joyLineIndex > sadnessLineIndex)
        {
            string[] reordered = new string[lines.Length];
            int joyBlockLength = lines.Length - joyLineIndex;
            Array.Copy(lines, joyLineIndex, reordered, 0, joyBlockLength);
            Array.Copy(lines, 0, reordered, joyBlockLength, joyLineIndex);
            return string.Join('\n', reordered);
        }

        return rawText;
    }

    [HarmonyPatch(typeof(BrightenUp), "OnPlay")]
    private static class BrightenUpOnPlayPatch
    {
        private static bool Prefix(BrightenUp __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
        {
            __result = ExecuteReworkedOnPlayAsync(__instance);
            return false;
        }

        private static async Task ExecuteReworkedOnPlayAsync(BrightenUp card)
        {
            await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);

            ICombatState? combatState = card.CombatState ?? card.Owner.Creature.CombatState;
            if (combatState == null)
            {
                return;
            }

            decimal joyCount = card.DynamicVars[JoyVarKey].BaseValue;
            decimal sadnessCount = card.DynamicVars[SadnessVarKey].BaseValue;

            Log.Info($"[{MainFile.ModId}] BrightenUp.OnPlay: adding {joyCount} Joy to Hand first, then {sadnessCount} Sadness.");

            SfxCmd.Play(JoySfxPath);
            List<CardModel> joyCards = new List<CardModel>();
            for (int i = 0; (decimal)i < joyCount; i++)
            {
                joyCards.Add(combatState.CreateCard<Joy>(card.Owner));
            }
            await CardPileCmd.AddGeneratedCardsToCombat(joyCards, PileType.Hand, card.Owner);

            List<CardModel> sadnessCards = new List<CardModel>();
            for (int j = 0; (decimal)j < sadnessCount; j++)
            {
                sadnessCards.Add(combatState.CreateCard<Sadness>(card.Owner));
            }
            await CardPileCmd.AddGeneratedCardsToCombat(sadnessCards, PileType.Hand, card.Owner);
        }
    }

    [HarmonyPatch(typeof(BrightenUp), "OnUpgrade")]
    private static class BrightenUpOnUpgradePatch
    {
        private static bool Prefix(BrightenUp __instance)
        {
            __instance.EnergyCost.UpgradeBy(-1);
            return false;
        }
    }

    [HarmonyPatch(typeof(LocString), nameof(LocString.GetRawText))]
    private static class BrightenUpDescriptionLocPatch
    {
        private static void Postfix(LocString __instance, ref string __result)
        {
            if (string.Equals(__instance.LocTable, CardsLocTable, StringComparison.Ordinal)
                && string.Equals(__instance.LocEntryKey, BrightenUpDescriptionKey, StringComparison.Ordinal))
            {
                __result = SwapSadnessAndJoyLines(__result);
            }
        }
    }
}
