using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;

// Change 116: LOOT_518 Windshear Stormcaller - "Battlecry: If you control all 4 basic Totems, summon Al'Akir the Windlord."
// The battlecry resolves with the caster already in PLAY, so its own body is one of the 5 board slots the old
// `if (board.Count < 5) return false;` test required. That raw count is also 5 when one of the four "totems" is an
// Untouchable sleeper (a Dormant minion or a permanent), which must not count as a Totem you control. The old raw span read
// then matched the sleeping NEW1_009 Healing Totem and summoned Al'Akir anyway. The fix reads
// BoardZone.CountInteractable()/GetAll() - the rule BoardZone.Interactable documents: Untouchable minions are invisible to
// effects, while occupancy still reads the raw zone.
internal static class WindshearStormcallerProof
{
    private static void Verify(bool condition, string message) =>
        Core2026Proof.Check(condition, "Windshear Stormcaller: " + message);

    // A copy of a card put to sleep: it still takes a board slot but no effect may see it (UntouchableBoardProof.Asleep).
    private static Minion Asleep(Controller side, string id)
    {
        var m = Core2026Proof.Summon(side, id);
        m[GameTag.DORMANT] = 1;
        Verify(m.IsDormant && m.Untouchable, id + " staged Dormant");
        return m;
    }

    private static Minion Awake(Controller side, string id)
    {
        var m = Core2026Proof.Summon(side, id);
        Verify(!m.Untouchable, id + " is an ordinary basic Totem");
        return m;
    }

    private static bool AlAkir(Controller side) => side.BoardZone.AnyInteractable(m => m.Card.Id == "NEW1_010");

    private static Minion Caster(Controller side) =>
        side.BoardZone.GetAll().SingleOrDefault(m => m.Card.Id == "LOOT_518");

    private static void Board(Controller side, int raw, int interactable, string when)
    {
        Verify(side.BoardZone.Count == raw, when + ": raw board count " + side.BoardZone.Count + ", wanted " + raw);
        Verify(side.BoardZone.CountInteractable() == interactable,
            when + ": interactable board count " + side.BoardZone.CountInteractable() + ", wanted " + interactable);
    }

    internal static void Run()
    {
        var failures = new List<string>();
        void Case(string name, Action test) { try { test(); } catch (Exception e) { failures.Add(name + ": " + e.Message); } }

        // (a) Three awake basic Totems plus a Dormant NEW1_009 Healing Totem. The raw board is 4 before the play and 5 after
        // the caster lands, so the old count gate opened and the old id scan saw the sleeping NEW1_009: Al'Akir was summoned
        // from a board that only controls 3 basic Totems. The fix must not summon.
        Case("dormant basic totem is not a Totem you control", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1;
            Awake(p, "CS2_050"); Awake(p, "CS2_051"); Awake(p, "CS2_052");
            var sleeper = Asleep(p, "NEW1_009");
            Board(p, 4, 3, "staged");
            Verify(sleeper.IsDormant && sleeper.Untouchable, "Healing Totem staged Dormant");
            Core2026Proof.Play(g, p, "LOOT_518");
            g.DeathProcessingAndAuraUpdate();
            Verify(Caster(p) != null, "caster is in PLAY when its battlecry resolves");
            Board(p, 5, 4, "after the battlecry");
            Verify(!AlAkir(p), "Al'Akir must not be summoned while one basic Totem is Dormant");
        });

        // (b) Guard: four awake basic Totems must still summon Al'Akir; the fix must not turn a real trigger off.
        Case("all four awake basic totems still summon Al'Akir", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1;
            Awake(p, "CS2_050"); Awake(p, "CS2_051"); Awake(p, "CS2_052"); Awake(p, "NEW1_009");
            Board(p, 4, 4, "staged");
            Core2026Proof.Play(g, p, "LOOT_518");
            g.DeathProcessingAndAuraUpdate();
            Board(p, 6, 6, "after the battlecry");
            Verify(AlAkir(p), "Al'Akir is summoned when all four basic Totems are awake");
        });

        // (c) Control: an Untouchable non-Totem filler still takes the fifth slot, but the board only holds 3 basic Totems, so
        // neither the old raw count+id scan nor the fixed interactable read may summon (this rules out a count-only rewrite).
        Case("dormant non-totem filler is not a basic Totem", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1;
            Awake(p, "CS2_050"); Awake(p, "CS2_051"); Awake(p, "CS2_052");
            Asleep(p, "CS2_231");
            Board(p, 4, 3, "staged");
            Core2026Proof.Play(g, p, "LOOT_518");
            g.DeathProcessingAndAuraUpdate();
            Board(p, 5, 4, "after the battlecry");
            Verify(!AlAkir(p), "Al'Akir must not be summoned from three basic Totems and a sleeping Wisp");
        });

        if (failures.Count != 0) throw new Exception(string.Join("\n", failures));
        Console.WriteLine("PASS windshear stormcaller untouchable: dormant totem does not count, four awake totems still summon");
    }
}
