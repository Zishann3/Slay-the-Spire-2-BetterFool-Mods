using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.ValueProps;

namespace BetterFool.BetterFoolCode.Patches;

/// <summary>
/// Reworks MourningBlow (悲痛一击):
/// - 0 cost, Attack, 9 damage (upgraded: 12 damage, +3).
/// - Deals damage, adds 1 Sadness to Hand, and Exhausts itself.
/// - Whenever any Sadness is exhausted (active or turn-end auto-exhaust), returns original MourningBlow
///   instances from Exhaust Pile to Hand (respecting Hand capacity, and deferring turn-end exhaust returns
///   until Hook.AfterSideTurnEnd after FlushPlayerHand so returned cards stay in Hand for next turn).
/// </summary>
public static class MourningBlowPatch
{
    public const decimal BaseDamage = 9m;
    public const decimal UpgradeDamageDelta = 3m;

    private const string HitVfxPath = "vfx/vfx_attack_blunt";
    private const string HitSfxPath = "blunt_attack.mp3";
    private const string CardsLocTable = "cards";
    private const string MourningBlowDescriptionKey = "MOURNING_BLOW.description";

    private sealed class PendingReturnState
    {
        public ICombatState? CombatState { get; set; }
    }

    private static readonly ConditionalWeakTable<Player, PendingReturnState> DeferredReturns = new();

    public static void LogPatchStatus()
    {
        bool canonicalVarsPatched = IsPatchedByThisMod(AccessTools.PropertyGetter(typeof(MourningBlow), "CanonicalVars"));
        bool canonicalKeywordsPatched = IsPatchedByThisMod(AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.CanonicalKeywords)));
        bool onPlayPatched = IsPatchedByThisMod(AccessTools.Method(typeof(MourningBlow), "OnPlay"));
        bool onUpgradePatched = IsPatchedByThisMod(AccessTools.Method(typeof(MourningBlow), "OnUpgrade"));
        bool resultLocationPatched = IsPatchedByThisMod(AccessTools.Method(typeof(MourningBlow), "GetResultLocationForCardPlay"));
        bool afterExhaustPatched = IsPatchedByThisMod(AccessTools.Method(typeof(Hook), nameof(Hook.AfterCardExhausted)));
        bool afterTurnEndPatched = IsPatchedByThisMod(AccessTools.Method(typeof(Hook), nameof(Hook.AfterSideTurnEnd)));
        bool locPatched = IsPatchedByThisMod(AccessTools.Method(typeof(LocString), nameof(LocString.GetRawText)));

        Log.Info(
            $"[{MainFile.ModId}] MourningBlowPatch mounted: " +
            $"CanonicalVars={canonicalVarsPatched}, CanonicalKeywords={canonicalKeywordsPatched}, " +
            $"OnPlay={onPlayPatched}, OnUpgrade={onUpgradePatched}, ResultLocation={resultLocationPatched}, " +
            $"AfterCardExhausted={afterExhaustPatched}, AfterSideTurnEnd={afterTurnEndPatched}, Loc={locPatched}.");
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

    internal static string GetLocalizedDescription()
    {
        string language = LocManager.Instance?.Language ?? "eng";

        return language switch
        {
            "zhs" =>
                "造成{Damage:diff()}点伤害。\n" +
                "在你的[gold]手牌[/gold]中加入1张[gold]悲伤[/gold]。\n" +
                "每当你[gold]消耗[/gold]一张[gold]悲伤[/gold]时，将这张牌从[gold]消耗堆[/gold]移回你的[gold]手牌[/gold]。",
            "zht" =>
                "造成 {Damage:diff()} 點傷害。\n" +
                "將 1 張[gold]悲傷[/gold]加入你的[gold]手牌[/gold]。\n" +
                "每當你[gold]消耗[/gold]一張[gold]悲傷[/gold]時，將此牌從[gold]消耗堆[/gold]移回你的[gold]手牌[/gold]。",
            _ =>
                "Deal {Damage:diff()} damage.\n" +
                "Add 1 [gold]Sadness[/gold] to your [gold]Hand[/gold].\n" +
                "Whenever you [gold]Exhaust[/gold] a [gold]Sadness[/gold], return this card from your [gold]Exhaust Pile[/gold] to your [gold]Hand[/gold]."
        };
    }

    private static PendingReturnState GetOrCreatePendingState(Player player)
    {
        return DeferredReturns.GetValue(player, static _ => new PendingReturnState());
    }

    private static async Task ReturnMourningBlowsFromExhaustAsync(Player player, ICombatState combatState, string triggerReason)
    {
        if (!CombatManager.Instance.IsInProgress
            || CombatManager.Instance.IsOverOrEnding
            || player.Creature == null
            || player.Creature.IsDead
            || player.Creature.CombatState != combatState)
        {
            return;
        }

        CardPile? exhaustPile = PileType.Exhaust.GetPile(player);
        CardPile? handPile = PileType.Hand.GetPile(player);
        if (exhaustPile == null || handPile == null || exhaustPile.IsEmpty)
        {
            return;
        }

        List<MourningBlow> mourningBlows = exhaustPile.Cards.OfType<MourningBlow>().ToList();
        if (mourningBlows.Count == 0)
        {
            return;
        }

        int returnedCount = 0;
        bool handFullNotified = false;

        foreach (MourningBlow card in mourningBlows)
        {
            if (!CombatManager.Instance.IsInProgress
                || CombatManager.Instance.IsOverOrEnding
                || player.Creature.IsDead
                || card.HasBeenRemovedFromState
                || card.Pile?.Type != PileType.Exhaust)
            {
                continue;
            }

            if (handPile.Cards.Count >= CardPile.MaxCardsInHand)
            {
                Log.Info(
                    $"[{MainFile.ModId}] Hand is full ({handPile.Cards.Count}/{CardPile.MaxCardsInHand}) during MourningBlow return ({triggerReason}); " +
                    $"leaving remaining MourningBlow#{RuntimeHelpers.GetHashCode(card)} in Exhaust pile.");

                if (!handFullNotified && LocalContext.IsMe(player))
                {
                    handFullNotified = true;
                    ThinkCmd.Play(new LocString("combat_messages", "HAND_FULL"), player.Creature, 2.0);
                }

                break;
            }

            int cardId = RuntimeHelpers.GetHashCode(card);
            Log.Info(
                $"[{MainFile.ModId}] Returning MourningBlow#{cardId} (Upgrade={card.CurrentUpgradeLevel}) from Exhaust to Hand ({triggerReason}).");

            await CardPileCmd.Add(card, PileType.Hand);
            returnedCount++;
        }

        if (returnedCount > 0)
        {
            Log.Info(
                $"[{MainFile.ModId}] Completed MourningBlow return ({triggerReason}): moved {returnedCount}/{mourningBlows.Count} card(s) to Hand.");
        }
    }

    [HarmonyPatch(typeof(MourningBlow), "CanonicalVars", MethodType.Getter)]
    private static class MourningBlowCanonicalVarsPatch
    {
        private static bool Prefix(ref IEnumerable<DynamicVar> __result)
        {
            __result = new DynamicVar[] { new DamageVar(BaseDamage, ValueProp.Move) };
            return false;
        }
    }

    [HarmonyPatch(typeof(CardModel), nameof(CardModel.CanonicalKeywords), MethodType.Getter)]
    private static class MourningBlowCanonicalKeywordsPatch
    {
        private static void Postfix(CardModel __instance, ref IEnumerable<CardKeyword> __result)
        {
            if (__instance is MourningBlow)
            {
                __result = __result.Append(CardKeyword.Exhaust);
            }
        }
    }

    [HarmonyPatch(typeof(MourningBlow), "OnUpgrade")]
    private static class MourningBlowOnUpgradePatch
    {
        private static bool Prefix(MourningBlow __instance)
        {
            __instance.DynamicVars.Damage.UpgradeValueBy(UpgradeDamageDelta);
            return false;
        }
    }

    /// <summary>
    /// Replaces vanilla MourningBlow's Discard->Hand override with standard CardModel result pile resolution
    /// so Exhaust (and any exhaust-preventing relics) behave normally.
    /// </summary>
    [HarmonyPatch(typeof(MourningBlow), "GetResultLocationForCardPlay")]
    private static class MourningBlowResultLocationPatch
    {
        private static bool Prefix(MourningBlow __instance, ref CardLocation __result)
        {
            if (__instance.IsDupe || __instance.Type == CardType.Power)
            {
                __result = new CardLocation(__instance.Owner, PileType.None, CardPilePosition.Bottom);
                return false;
            }

            if (__instance.ExhaustOnNextPlay || __instance.Keywords.Contains(CardKeyword.Exhaust))
            {
                __instance.ExhaustOnNextPlay = false;
                __result = new CardLocation(__instance.Owner, PileType.Exhaust, CardPilePosition.Bottom);
                return false;
            }

            __result = new CardLocation(__instance.Owner, PileType.Discard, CardPilePosition.Bottom);
            return false;
        }
    }

    [HarmonyPatch(typeof(MourningBlow), "OnPlay")]
    private static class MourningBlowOnPlayPatch
    {
        private static bool Prefix(MourningBlow __instance, PlayerChoiceContext choiceContext, CardPlay cardPlay, ref Task __result)
        {
            __result = ExecuteReworkedOnPlayAsync(__instance, choiceContext, cardPlay);
            return false;
        }

        private static async Task ExecuteReworkedOnPlayAsync(MourningBlow card, PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            ArgumentNullException.ThrowIfNull(cardPlay.Target, nameof(cardPlay.Target));

            await DamageCmd.Attack(card.DynamicVars.Damage.BaseValue)
                .FromCard(card, cardPlay)
                .Targeting(cardPlay.Target)
                .WithHitFx(HitVfxPath, null, HitSfxPath)
                .Execute(choiceContext);

            ICombatState? combatState = card.CombatState ?? card.Owner.Creature.CombatState;
            if (combatState == null)
            {
                return;
            }

            CardModel sadness = combatState.CreateCard<Sadness>(card.Owner);
            await CardPileCmd.AddGeneratedCardsToCombat(new[] { sadness }, PileType.Hand, card.Owner);
        }
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardExhausted))]
    private static class HookAfterCardExhaustedPatch
    {
        private static void Postfix(
            ICombatState combatState,
            PlayerChoiceContext choiceContext,
            CardModel card,
            bool causedByEthereal,
            ref Task __result)
        {
            if (card is not Sadness sadness)
            {
                return;
            }

            __result = HandleSadnessExhaustedAsync(combatState, sadness, causedByEthereal, __result);
        }

        private static async Task HandleSadnessExhaustedAsync(
            ICombatState combatState,
            Sadness sadness,
            bool causedByEthereal,
            Task originalTask)
        {
            await originalTask;

            Player? owner = sadness.Owner;
            if (owner == null || owner.Creature == null || owner.Creature.IsDead)
            {
                return;
            }

            CardPile? exhaustPile = PileType.Exhaust.GetPile(owner);
            if (exhaustPile == null || !exhaustPile.Cards.OfType<MourningBlow>().Any())
            {
                return;
            }

            bool isEndOfTurnBeforeFlush = causedByEthereal || owner.PlayerCombatState?.Phase == PlayerTurnPhase.End;
            if (isEndOfTurnBeforeFlush)
            {
                PendingReturnState state = GetOrCreatePendingState(owner);
                state.CombatState = combatState;
                Log.Info(
                    $"[{MainFile.ModId}] Sadness#{RuntimeHelpers.GetHashCode(sadness)} exhausted during player turn end " +
                    $"(Phase={owner.PlayerCombatState?.Phase}, Ethereal={causedByEthereal}); " +
                    "deferring MourningBlow return until AfterSideTurnEnd (post-flush) to prevent discard.");
                return;
            }

            await ReturnMourningBlowsFromExhaustAsync(owner, combatState, "active Sadness exhaust");
        }
    }

    [HarmonyPatch(typeof(Hook), nameof(Hook.AfterSideTurnEnd))]
    private static class HookAfterSideTurnEndPatch
    {
        private static void Postfix(
            ICombatState combatState,
            CombatSide side,
            IEnumerable<Creature> participants,
            ref Task __result)
        {
            if (side != CombatSide.Player)
            {
                return;
            }

            List<Player> players = participants
                .Select(static c => c.Player)
                .Where(static p => p != null)
                .Cast<Player>()
                .Distinct()
                .ToList();

            if (players.Count == 0)
            {
                return;
            }

            __result = ProcessDeferredReturnsAsync(combatState, players, __result);
        }

        private static async Task ProcessDeferredReturnsAsync(
            ICombatState combatState,
            List<Player> players,
            Task originalTask)
        {
            await originalTask;

            foreach (Player player in players)
            {
                if (!DeferredReturns.TryGetValue(player, out PendingReturnState? state)
                    || state.CombatState != combatState)
                {
                    continue;
                }

                state.CombatState = null;
                Log.Info($"[{MainFile.ModId}] Executing deferred post-flush MourningBlow return at AfterSideTurnEnd.");
                await ReturnMourningBlowsFromExhaustAsync(player, combatState, "post-flush turn-end Sadness exhaust");
            }
        }
    }

    [HarmonyPatch(typeof(LocString), nameof(LocString.GetRawText))]
    private static class MourningBlowDescriptionLocPatch
    {
        private static void Postfix(LocString __instance, ref string __result)
        {
            if (string.Equals(__instance.LocTable, CardsLocTable, StringComparison.Ordinal)
                && string.Equals(__instance.LocEntryKey, MourningBlowDescriptionKey, StringComparison.Ordinal))
            {
                __result = GetLocalizedDescription();
            }
        }
    }
}
