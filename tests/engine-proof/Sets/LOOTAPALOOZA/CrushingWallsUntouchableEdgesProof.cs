using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;

// Change 111: LOOT_522 Crushing Walls "Destroy your opponent's left and right-most minions". An Untouchable
// minion (a Dormant sleeper or a permanent such as Nether Portal) at the physical edge is not a minion the spell
// may take: the effect skips it and moves inward, the same reading Ravitz.cs:20,22 encodes with
// BoardZone.FirstInteractable/LastInteractable. The old code read board[0]/board[Count-1] and dropped that side.
internal static class CrushingWallsUntouchableEdgesProof
{
    private static void Verify(bool condition, string message) => Core2026Proof.Check(condition, "CrushingWalls: " + message);

    // Nether Portal (UNG_829t2): a permanent that is Untouchable without being Dormant.
    private static Minion Portal(Controller side)
    {
        var m = Core2026Proof.Summon(side, "UNG_829t2");
        Verify(m.Untouchable && !m.IsDormant, "Nether Portal is Untouchable without being Dormant");
        return m;
    }

    // Cyborg Patriarch (TIME_046): a real Dormant card.
    private static Minion Sleeper(Controller side)
    {
        var m = Core2026Proof.Summon(side, "TIME_046");
        Verify(m.IsDormant && m.Untouchable, "Cyborg Patriarch is Dormant");
        return m;
    }

    // Chillwind Yeti (CS2_182): an ordinary, interactable minion.
    private static Minion Body(Controller side)
    {
        var m = Core2026Proof.Summon(side, "CS2_182");
        Verify(!m.Untouchable, "Chillwind Yeti is an ordinary minion");
        return m;
    }

    private static string State(Minion m) => m.Card.Id + " zone=" + m.Zone.Type + " pending=" + m.ToBeDestroyed;

    private static void Alive(Minion m, string name) =>
        Verify(m.Zone.Type == Zone.PLAY && !m.ToBeDestroyed, name + " is still in PLAY (" + State(m) + ")");

    // A destroyed minion keeps its pending flag after the graveyard move, so only the zone matters here.
    private static void Dead(Minion m, string name) =>
        Verify(m.Zone.Type == Zone.GRAVEYARD, name + " moved to GRAVEYARD (" + State(m) + ")");

    private static void At(Minion m, int position, string name) =>
        Verify(m.ZonePosition == position, name + " is at board slot " + m.ZonePosition + ", wanted " + position);

    private static void Order(Controller side, params Minion[] expected)
    {
        var actual = side.BoardZone.GetAll();
        Verify(actual.SequenceEqual(expected),
            "board order: " + string.Join(",", actual.Select(m => m.Card.Id)));
    }

    internal static void Run()
    {
        var failures = new List<string>();
        void Case(string name, Action test) { try { test(); } catch (Exception e) { failures.Add(name + ": " + e.Message); } }

        // Edges are Untouchable: [Portal@0, A@1, B@2, Sleeper@3]. The spell must reach inward and destroy A and B.
        // The old raw board[0]/board[Count-1] read skipped both edges and destroyed nothing.
        Case("untouchable edges extend inward", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1; var enemy = p.Opponent;
            var portal = Portal(enemy); var a = Body(enemy); var b = Body(enemy); var sleeper = Sleeper(enemy);
            Verify(enemy.BoardZone.Count == 4, "four minions staged (count " + enemy.BoardZone.Count + ")");
            At(portal, 0, "left edge permanent"); At(a, 1, "inner left A"); At(b, 2, "inner right B"); At(sleeper, 3, "right edge sleeper");
            Core2026Proof.Play(g, p, "LOOT_522");
            g.DeathProcessingAndAuraUpdate();
            Dead(a, "inner left minion A");
            Dead(b, "inner right minion B");
            Alive(portal, "edge permanent");
            Alive(sleeper, "edge sleeper");
            Verify(enemy.BoardZone.Count == 2, "exactly the two inner minions left the board (count " + enemy.BoardZone.Count + ")");
            At(portal, 0, "edge permanent after cleanup"); At(sleeper, 1, "edge sleeper after cleanup");
        });

        // Control: with no Untouchable minions, [A@0, B@1, C@2] still loses the true left-most and right-most.
        Case("ordinary edges unchanged", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1; var enemy = p.Opponent;
            var a = Body(enemy); var b = Body(enemy); var c = Body(enemy);
            Verify(enemy.BoardZone.Count == 3, "three minions staged (count " + enemy.BoardZone.Count + ")");
            At(a, 0, "left-most A"); At(b, 1, "middle B"); At(c, 2, "right-most C");
            Core2026Proof.Play(g, p, "LOOT_522");
            g.DeathProcessingAndAuraUpdate();
            Dead(a, "left-most A");
            Dead(c, "right-most C");
            Alive(b, "middle B");
            Verify(enemy.BoardZone.Count == 1, "only the middle minion stays (count " + enemy.BoardZone.Count + ")");
            Order(enemy, b);
        });

        // Both edges Untouchable around a single ordinary minion: [Portal@0, only@1, Sleeper@2, Sleeper2@3].
        // Left-most and right-most interactable are the same minion, so it is destroyed once, not skipped.
        Case("single interactable is reached from both sides", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1; var enemy = p.Opponent;
            var portal = Portal(enemy); var only = Body(enemy); var sleeper = Sleeper(enemy); var sleeper2 = Sleeper(enemy);
            Verify(enemy.BoardZone.Count == 4, "four minions staged (count " + enemy.BoardZone.Count + ")");
            At(portal, 0, "left edge permanent"); At(only, 1, "the only interactable"); At(sleeper, 2, "right edge sleeper"); At(sleeper2, 3, "far right sleeper");
            Core2026Proof.Play(g, p, "LOOT_522");
            g.DeathProcessingAndAuraUpdate();
            Dead(only, "the only interactable minion");
            Alive(portal, "left edge permanent");
            Alive(sleeper, "right edge sleeper");
            Alive(sleeper2, "far right edge sleeper");
            Verify(enemy.BoardZone.Count == 3, "only the one interactable minion left (count " + enemy.BoardZone.Count + ")");
        });

        if (failures.Count != 0) throw new Exception(string.Join("\n", failures));
        Console.WriteLine("PASS crushing walls untouchable edges: edges extend inward, ordinary edges unchanged, single interactable reached");
    }
}
