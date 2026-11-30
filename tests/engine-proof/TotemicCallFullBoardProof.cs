using SabberStoneCore.Actions;
using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;
using SabberStoneCore.Tasks.PlayerTasks;
using SabberStoneCore.Tasks.SimpleTasks;
using static Core2026Proof;

// Change 120: CS2_049 Totemic Call with Chrono-Lord Deios (TIME_064).
// RepeatRules.DoublesHeroPower makes the hero power resolve twice in one action (HeroPower.cs -> RepeatRules.BeginHeroPower
// with PowerRemaining = 2). The first Totemic Call summons one basic Totem, taking a one-slot board from 6 to 7; the second
// activation then ran SpecificTask.TotemicCall with no board-full guard and threw ZoneException "The Zone is full". The fix
// skips the activation whose summon would overflow the board instead of throwing.
internal static class TotemicCallFullBoardProof
{
    private static void Verify(bool condition, string message) =>
        Core2026Proof.Check(condition, "Totemic Call full board: " + message);

    // "Summon a random basic Totem": the four basic Totems the hero power draws from.
    private static readonly string[] Totems = LegacyGenerationV1.Ids("Entourage/CS2_049");

    private static bool IsBasicTotem(Minion minion) => Totems.Contains(minion.Card.Id);

    // The engine wraps task failures (TaskException); the cause that matters is at the end of the chain.
    private static string Chain(Exception e)
    {
        var text = new List<string>();
        for (var step = e; step != null; step = step.InnerException) text.Add(step.GetType().Name + ": " + step.Message);
        return string.Join(" -> ", text);
    }

    internal static void Run()
    {
        var g = QuestLifecycleProof.Fixture();
        var p = g.Player1;
        new ReplaceHeroPower(Cards.FromId("CS2_049")).Process(g, p, p.Hero, null);

        Summon(p, "TIME_064");
        for (int i = 0; i < 5; i++) Summon(p, "CS2_231");
        Verify(Totems.Length == 4, "the hero power draws from four basic Totems (" + Totems.Length + ")");
        Verify(p.Hero.HeroPower.Card.Id == "CS2_049" && p.Hero.HeroPower.Cost == 2,
            "the hero power is Totemic Call at cost 2");
        Verify(p.BoardZone.Count == 6, "six bodies stage a one-slot board (" + p.BoardZone.Count + ")");
        Verify(p.BoardZone.GetAll().All(m => !IsBasicTotem(m)), "no basic Totem is in play yet");
        Verify(RepeatRules.DoublesHeroPower(p), "Chrono-Lord Deios doubles the hero power");
        Verify(!p.Hero.HeroPower.IsExhausted, "Totemic Call is unused before the action");
        int manaBefore = p.UsedMana;

        Exception thrown = null;
        bool accepted = false;
        try
        {
            accepted = g.Process(HeroPowerTask.Any(p));
        }
        catch (Exception e)
        {
            thrown = e;
        }

        Verify(thrown == null,
            "the second activation on a full board must not throw (" + (thrown == null ? "none" : Chain(thrown)) + ")");
        Verify(accepted, "Totemic Call accepted");
        Verify(p.BoardZone.Count == 7, "the board ends at 7 (" + p.BoardZone.Count + ")");
        int summonedTotems = p.BoardZone.GetAll().Count(IsBasicTotem);
        Verify(summonedTotems == 1, "the skipped second activation leaves exactly one Totem (" + summonedTotems + ")");
        Verify(p.BoardZone.Last().IsRace(Race.TOTEM), "the summoned minion is a real Totem");
        Verify(p.Hero.HeroPower.IsExhausted, "Totemic Call is exhausted after the action");
        Verify(p.UsedMana - manaBefore == 2, "the doubled hero power costs 2 mana once (" + (p.UsedMana - manaBefore) + ")");

        Console.WriteLine("PASS totemic call full board: a doubled hero power skips the second summon instead of overflowing the board");
    }
}
