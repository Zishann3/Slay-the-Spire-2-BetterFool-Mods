using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards;

namespace BetterFool.BetterFoolCode.Patches;

/// <summary>
/// Adds a per-instance turn countdown to Sadness (悲伤) cards while retained in Hand,
/// automatically exhausting them via standard CardCmd.Exhaust when the countdown reaches 0.
/// </summary>
public static class SadnessAutoExhaustPatch
{
    /// <summary>
    /// Default number of turn ends a Sadness card can stay in Hand before auto-exhausting.
    /// Adjust this constant to tune the countdown length.
    /// </summary>
    public const int MaxRetainTurns = 3;

    private sealed class RetainState
    {
        public int RemainingTurns { get; set; } = MaxRetainTurns;
    }

    private static readonly ConditionalWeakTable<Sadness, RetainState> States = new();

    private static RetainState GetOrCreateState(Sadness card)
    {
        return States.GetValue(card, static _ => new RetainState { RemainingTurns = MaxRetainTurns });
    }

    public static int GetRemainingTurns(Sadness card)
    {
        return GetOrCreateState(card).RemainingTurns;
    }

    internal static void ResetRemainingTurns(Sadness card, string reason)
    {
        RetainState state = GetOrCreateState(card);
        int previous = state.RemainingTurns;
        state.RemainingTurns = MaxRetainTurns;

        if (previous != MaxRetainTurns)
        {
            Log.Info($"[{MainFile.ModId}] Sadness#{GetInstanceId(card)} {reason} (was {previous}); reset to {MaxRetainTurns}.");
        }
    }

    internal static void InitializeOnHandEntry(Sadness card)
    {
        RetainState state = GetOrCreateState(card);
        state.RemainingTurns = MaxRetainTurns;
        Log.Info($"[{MainFile.ModId}] Sadness#{GetInstanceId(card)} entered Hand; initialized remaining retain turns to {MaxRetainTurns}.");
    }

    internal static int GetDisplayRemainingTurns(Sadness card)
    {
        // Only show live countdown while this mutable instance is actually in Hand during active combat.
        // In Compendium, card previews, deck/discard/draw/exhaust piles, always show MaxRetainTurns.
        if (card.IsMutable && CombatManager.Instance.IsInProgress && card.Pile?.Type == PileType.Hand)
        {
            int remaining = GetRemainingTurns(card);
            return Math.Clamp(remaining, 1, MaxRetainTurns);
        }

        return MaxRetainTurns;
    }

    internal static string BuildCountdownDescription(int remainingTurns)
    {
        string language = LocManager.Instance?.Language ?? "eng";

        return language switch
        {
            "zhs" => remainingTurns <= 1
                ? "本回合结束时自动[gold]消耗[/gold]。"
                : $"在手牌中再保留 {remainingTurns} 回合后[gold]消耗[/gold]。",
            "zht" => remainingTurns <= 1
                ? "本回合結束時自動[gold]消耗[/gold]。"
                : $"在手牌中再保留 {remainingTurns} 回合後[gold]消耗[/gold]。",
            _ => remainingTurns <= 1
                ? "Automatically [gold]Exhausts[/gold] at the end of this turn."
                : $"[gold]Exhausts[/gold] after {remainingTurns} turns in [gold]Hand[/gold]."
        };
    }

    private static int GetInstanceId(Sadness card)
    {
        return RuntimeHelpers.GetHashCode(card);
    }

    /// <summary>
    /// Initialize per-instance countdown whenever a Sadness card enters the Hand pile
    /// (drawn, generated, transformed, or cloned into Hand).
    /// </summary>
    [HarmonyPatch(typeof(CardPile), nameof(CardPile.AddInternal))]
    private static class CardPileAddInternalPatch
    {
        private static void Postfix(CardPile __instance, CardModel card)
        {
            if (__instance.Type == PileType.Hand && card is Sadness sadness)
            {
                InitializeOnHandEntry(sadness);
            }
        }
    }

    /// <summary>
    /// Reset per-instance countdown whenever a Sadness card leaves the Hand pile
    /// (discarded, shuffled/moved to Draw pile, exhausted, transformed away, or combat cleanup).
    /// </summary>
    [HarmonyPatch(typeof(CardPile), nameof(CardPile.RemoveInternal))]
    private static class CardPileRemoveInternalPatch
    {
        private static void Postfix(CardPile __instance, CardModel card)
        {
            if (__instance.Type == PileType.Hand && card is Sadness sadness)
            {
                ResetRemainingTurns(sadness, "left Hand");
            }
        }
    }

    /// <summary>
    /// Decrement retained Sadness cards in Hand at the end of the player's turn (Phase One, before Flush and next turn Draw).
    /// Cards reaching 0 trigger standard CardCmd.Exhaust; remaining cards refresh their Hand UI immediately.
    /// </summary>
    [HarmonyPatch(typeof(CombatManager), "DoTurnEnd")]
    private static class CombatManagerDoTurnEndPatch
    {
        private static void Postfix(CombatManager __instance, Player player, PlayerChoiceContext choiceContext, ref Task __result)
        {
            __result = ProcessSadnessTurnEndAsync(__instance, player, choiceContext, __result);
        }

        private static async Task ProcessSadnessTurnEndAsync(
            CombatManager combatManager,
            Player player,
            PlayerChoiceContext choiceContext,
            Task originalTask)
        {
            await originalTask;

            if (!combatManager.IsInProgress || combatManager.IsOverOrEnding || player?.Creature == null || player.Creature.IsDead)
            {
                return;
            }

            CardPile? hand = PileType.Hand.GetPile(player);
            if (hand == null || hand.IsEmpty)
            {
                return;
            }

            List<Sadness> sadnessCards = hand.Cards.OfType<Sadness>().ToList();
            if (sadnessCards.Count == 0)
            {
                return;
            }

            foreach (Sadness sadness in sadnessCards)
            {
                if (!combatManager.IsInProgress
                    || combatManager.IsOverOrEnding
                    || player.Creature.IsDead
                    || sadness.HasBeenRemovedFromState
                    || sadness.Pile?.Type != PileType.Hand)
                {
                    continue;
                }

                RetainState state = GetOrCreateState(sadness);
                int previousTurns = state.RemainingTurns;
                int remainingTurns = previousTurns - 1;
                state.RemainingTurns = remainingTurns;

                int instanceId = GetInstanceId(sadness);
                Log.Info($"[{MainFile.ModId}] Turn end in Hand: Sadness#{instanceId} countdown {previousTurns} -> {remainingTurns}.");

                if (remainingTurns <= 0)
                {
                    Log.Info($"[{MainFile.ModId}] Sadness#{instanceId} reached 0 remaining retain turns; triggering standard Exhaust.");
                    await CardCmd.Exhaust(choiceContext, sadness, causedByEthereal: false, skipVisuals: false);
                }
                else
                {
                    NCard? cardNode = NCard.FindOnTable(sadness, PileType.Hand);
                    cardNode?.UpdateVisuals(PileType.Hand, CardPreviewMode.Normal);
                }
            }
        }
    }

    /// <summary>
    /// Append dynamic countdown text to Sadness card descriptions without disrupting vanilla keywords or enchantments.
    /// Targets the private 3-argument CardModel.GetDescriptionForPile used by all description entry points.
    /// </summary>
    [HarmonyPatch]
    private static class CardModelGetDescriptionPatch
    {
        [HarmonyTargetMethod]
        private static MethodBase TargetMethod()
        {
            return AccessTools.GetDeclaredMethods(typeof(CardModel))
                .First(m => m.Name == "GetDescriptionForPile" && m.GetParameters().Length == 3);
        }

        private static void Postfix(CardModel __instance, ref string __result)
        {
            if (__instance is not Sadness sadness)
            {
                return;
            }

            int displayTurns = GetDisplayRemainingTurns(sadness);
            string countdownText = BuildCountdownDescription(displayTurns);

            __result = string.IsNullOrEmpty(__result)
                ? countdownText
                : $"{__result}\n{countdownText}";
        }
    }

    /// <summary>
    /// Add the standard Exhaust keyword hover tip to Sadness so players can inspect Exhaust directly on the card.
    /// </summary>
    [HarmonyPatch(typeof(CardModel), nameof(CardModel.HoverTips), MethodType.Getter)]
    private static class CardModelHoverTipsPatch
    {
        private static void Postfix(CardModel __instance, ref IEnumerable<IHoverTip> __result)
        {
            if (__instance is not Sadness)
            {
                return;
            }

            __result = __result.Append(HoverTipFactory.FromKeyword(CardKeyword.Exhaust)).Distinct();
        }
    }
}
