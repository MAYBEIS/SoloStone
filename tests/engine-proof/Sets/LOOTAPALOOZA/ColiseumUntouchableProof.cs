using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;

// Change 112: AT_078 Enter the Coliseum - "Destroy all minions except each player's highest Attack minion."
// Untouchable minions (a Dormant sleeper or a permanent such as Nether Portal) are not minions the spell may see:
// they neither count for a side's highest Attack nor get destroyed. The old code scanned the raw board span, so a
// Dormant sleeper outbid the real highest-Attack minion and the spell then destroyed every ordinary minion on that
// side. The fix reads BoardZone.Interactable, the rule Ravitz.cs:20,22 encodes with FirstInteractable/LastInteractable.
// Each keeper sits at Interactable index > 0 on purpose: the separate `maxIndex > 0` early-exit defect used to
// hide the fix when the highest interactable minion is first; change 118 corrected that guard (see the cases below).
internal static class ColiseumUntouchableProof
{
    private static void Verify(bool condition, string message) => Core2026Proof.Check(condition, "Enter the Coliseum: " + message);

    // Cyborg Patriarch (TIME_046): a real Dormant card with 3 Attack, so it outbids every ordinary minion below.
    private static Minion Sleeper(Controller side)
    {
        var m = Core2026Proof.Summon(side, "TIME_046");
        Verify(m.IsDormant && m.Untouchable, "Cyborg Patriarch is Dormant");
        return m;
    }

    // Wisp (CS2_231): 1 Attack. Murloc Raider (CS2_168): 2 Attack. Boulderfist Ogre (CS2_200): 6 Attack.
    private static Minion One(Controller side) => Body(side, "CS2_231", 1);
    private static Minion Two(Controller side) => Body(side, "CS2_168", 2);
    private static Minion Six(Controller side) => Body(side, "CS2_200", 6);

    private static Minion Body(Controller side, string id, int attack)
    {
        var m = Core2026Proof.Summon(side, id);
        Verify(!m.Untouchable, id + " is an ordinary minion");
        Verify(m.AttackDamage == attack, id + " has " + m.AttackDamage + " Attack, wanted " + attack);
        return m;
    }

    private static string State(Minion m) => m.Card.Id + " zone=" + m.Zone.Type + " pending=" + m.ToBeDestroyed;

    private static void Alive(Minion m, string name) =>
        Verify(m.Zone.Type == Zone.PLAY && !m.ToBeDestroyed, name + " stays in PLAY (" + State(m) + ")");

    // A destroyed minion keeps its pending flag after the graveyard move, so only the zone matters here.
    private static void Dead(Minion m, string name) =>
        Verify(m.Zone.Type == Zone.GRAVEYARD, name + " moved to GRAVEYARD (" + State(m) + ")");

    private static void At(Minion m, int position, string name) =>
        Verify(m.ZonePosition == position, name + " is at board slot " + m.ZonePosition + ", wanted " + position);

    internal static void Run()
    {
        var failures = new List<string>();
        void Case(string name, Action test) { try { test(); } catch (Exception e) { failures.Add(name + ": " + e.Message); } }

        // Caster side: [Wisp 1@0, Murloc Raider 2@1, Dormant 3@2]. Interactable = [1, 2], so the 2-Attack minion is
        // this side's highest Attack minion and must survive; only the 1-Attack minion dies. The raw read instead
        // crowned the Dormant sleeper and destroyed both ordinary minions.
        Case("dormant does not win highest attack on the caster board", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1;
            var low = One(p); var top = Two(p); var sleeper = Sleeper(p);
            Verify(p.BoardZone.Count == 3, "three minions staged (count " + p.BoardZone.Count + ")");
            At(low, 0, "1-Attack minion"); At(top, 1, "2-Attack minion"); At(sleeper, 2, "Dormant sleeper");
            Verify(sleeper.AttackDamage > top.AttackDamage,
                "the Dormant sleeper outbids the real keeper (" + sleeper.AttackDamage + " > " + top.AttackDamage + ")");
            Verify(p.BoardZone.Interactable.SequenceEqual(new[] { low, top }), "Interactable hides the Dormant sleeper");
            Core2026Proof.Play(g, p, "AT_078");
            g.DeathProcessingAndAuraUpdate();
            Dead(low, "1-Attack minion");
            Alive(top, "highest interactable minion");
            Alive(sleeper, "Dormant sleeper");
            Verify(p.BoardZone.Count == 2, "keeper and sleeper stay (count " + p.BoardZone.Count + ")");
        });

        // Opponent side, symmetric: [Wisp 1@0, Murloc Raider 2@1, Dormant 3@2]. The caster's own board is empty, so
        // only the enemy branch runs; the enemy keeps its highest interactable minion and the sleeper.
        Case("dormant does not win highest attack on the opponent board", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1; var enemy = p.Opponent;
            var low = One(enemy); var top = Two(enemy); var sleeper = Sleeper(enemy);
            Verify(enemy.BoardZone.Count == 3, "three minions staged (count " + enemy.BoardZone.Count + ")");
            At(low, 0, "enemy 1-Attack minion"); At(top, 1, "enemy 2-Attack minion"); At(sleeper, 2, "enemy Dormant sleeper");
            Verify(sleeper.AttackDamage > top.AttackDamage,
                "the enemy Dormant sleeper outbids the real keeper (" + sleeper.AttackDamage + " > " + top.AttackDamage + ")");
            Core2026Proof.Play(g, p, "AT_078");
            g.DeathProcessingAndAuraUpdate();
            Dead(low, "enemy 1-Attack minion");
            Alive(top, "enemy highest interactable minion");
            Alive(sleeper, "enemy Dormant sleeper");
            Verify(enemy.BoardZone.Count == 2, "enemy keeper and sleeper stay (count " + enemy.BoardZone.Count + ")");
        });

        // Control: with no Untouchable minions, both sides still lose everything but their true highest Attack minion
        // (this passes before and after the change, so the red cases above are not the only thing being exercised).
        Case("ordinary boards keep their true highest attack minion", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1; var enemy = p.Opponent;
            var low = One(p); var mid = Two(p); var ogre = Six(p);
            var enemyLow = One(enemy); var enemyTop = Two(enemy);
            At(low, 0, "caster 1-Attack minion"); At(mid, 1, "caster 2-Attack minion"); At(ogre, 2, "caster 6-Attack minion");
            At(enemyLow, 0, "enemy 1-Attack minion"); At(enemyTop, 1, "enemy 2-Attack minion");
            Core2026Proof.Play(g, p, "AT_078");
            g.DeathProcessingAndAuraUpdate();
            Dead(low, "caster 1-Attack minion"); Dead(mid, "caster 2-Attack minion"); Alive(ogre, "caster 6-Attack minion");
            Dead(enemyLow, "enemy 1-Attack minion"); Alive(enemyTop, "enemy 2-Attack minion");
            Verify(p.BoardZone.Count == 1, "only the ogre stays on the caster board (count " + p.BoardZone.Count + ")");
            Verify(enemy.BoardZone.Count == 1, "only the enemy keeper stays (count " + enemy.BoardZone.Count + ")");
        });

        // Change 118: the old `if (maxIndex > 0)` guard swallowed the whole destroy loop whenever a side's highest
        // Attack minion sat at Interactable index 0, so a board whose strongest minion was summoned first kept every
        // minion. The guard must be `maxIndex >= 0`: -1 is the empty side, 0 is a real keeper at the front.
        Case("caster highest attack minion at index 0 keeps only itself", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1;
            var ogre = Six(p); var mid = Two(p); var low = One(p);
            At(ogre, 0, "caster 6-Attack minion"); At(mid, 1, "caster 2-Attack minion"); At(low, 2, "caster 1-Attack minion");
            Core2026Proof.Play(g, p, "AT_078");
            g.DeathProcessingAndAuraUpdate();
            Dead(mid, "caster 2-Attack minion"); Dead(low, "caster 1-Attack minion"); Alive(ogre, "caster 6-Attack minion");
            Verify(p.BoardZone.Count == 1, "only the ogre stays on the caster board (count " + p.BoardZone.Count + ")");
        });

        // Opponent side, symmetric: [Ogre 6@0, Murloc Raider 2@1] with an empty caster board. Only the enemy branch runs.
        Case("enemy highest attack minion at index 0 keeps only itself", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1; var enemy = p.Opponent;
            var ogre = Six(enemy); var raider = Two(enemy);
            At(ogre, 0, "enemy 6-Attack minion"); At(raider, 1, "enemy 2-Attack minion");
            Verify(p.BoardZone.Count == 0, "caster board is empty (count " + p.BoardZone.Count + ")");
            Core2026Proof.Play(g, p, "AT_078");
            g.DeathProcessingAndAuraUpdate();
            Dead(raider, "enemy 2-Attack minion"); Alive(ogre, "enemy 6-Attack minion");
            Verify(enemy.BoardZone.Count == 1, "only the enemy ogre stays (count " + enemy.BoardZone.Count + ")");
        });

        if (failures.Count != 0) throw new Exception(string.Join("\n", failures));
        Console.WriteLine("PASS enter the coliseum untouchable: dormant never wins highest attack, ordinary boards unchanged");
    }
}
