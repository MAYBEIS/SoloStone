using SabberStoneCore.Enums;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;

// Change 110: AT_070 Skycap'n Kragg "Costs (1) less for each friendly Pirate" and EX1_062 Old Murk-Eye
// "Has +1 Attack for each other Murloc on the battlefield" count board minions by race, so like the other count/scale
// effects (UntouchableBoardProof.cs) they must not see an Untouchable minion. A Dormant (sleeping) Pirate must not
// discount Skycap'n Kragg and a Dormant Murloc must not give Old Murk-Eye Attack.
internal static class SkycapKraggMurkEyeUntouchableProof
{
    private static void Verify(bool condition, string message) => Core2026Proof.Check(condition, "SkycapKragg/MurkEye: " + message);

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

    // A copy of a given card put to sleep, so the sleeper is itself of the counted race.
    private static Minion Asleep(Controller side, string id)
    {
        var m = Core2026Proof.Summon(side, id);
        m[GameTag.DORMANT] = 1;
        Verify(m.IsDormant && m.Untouchable, id + " staged Dormant");
        return m;
    }

    private static int CostOf(Controller p, string id) => ((Playable)Core2026Proof.Add(p, id)).Cost;

    private static void Parts(List<string> failures, string name, Action part)
    {
        try { part(); } catch (Exception e) { failures.Add(name + ": " + e.Message); }
    }

    internal static void Run()
    {
        var failures = new List<string>();

        // AT_070 "Costs (1) less for each friendly Pirate": one ordinary Pirate and one sleeping Pirate cost 1, not 2.
        Parts(failures, "AT_070", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1;
            Verify(CostOf(p, "AT_070") == 7, "Skycap'n Kragg base cost 7");
            Portal(p.Opponent); g.DeathProcessingAndAuraUpdate();
            Verify(CostOf(p, "AT_070") == 7, "an enemy permanent is not a friendly Pirate");
            Core2026Proof.Summon(p, "CS2_146"); // Southsea Deckhand (Pirate)
            Asleep(p, "CS2_146");
            g.DeathProcessingAndAuraUpdate();
            Verify(CostOf(p, "AT_070") == 6, "one ordinary and one sleeping Pirate discount by 1 (cost " + CostOf(p, "AT_070") + ")");
            Core2026Proof.Summon(p, "CS2_146");
            g.DeathProcessingAndAuraUpdate();
            Verify(CostOf(p, "AT_070") == 5, "two ordinary Pirates discount by 2 (cost " + CostOf(p, "AT_070") + ")");
        });

        // EX1_062 "Has +1 Attack for each other Murloc on the battlefield": a sleeping Murloc adds no Attack. The
        // assertion is differential so it holds whether or not the card's own body is part of the count.
        Parts(failures, "EX1_062", () => {
            var g = QuestLifecycleProof.Fixture(); var p = g.Player1;
            var eye = (Minion)Core2026Proof.Play(g, p, "EX1_062");
            Core2026Proof.Summon(p, "CS2_168"); // Murloc Raider (Murloc)
            g.DeathProcessingAndAuraUpdate();
            int withOne = eye.AttackDamage;
            Asleep(p, "CS2_168");
            g.DeathProcessingAndAuraUpdate();
            Verify(eye.AttackDamage == withOne, "a sleeping Murloc does not add Attack (" + eye.AttackDamage + ", wanted " + withOne + ")");
            Sleeper(p.Opponent); g.DeathProcessingAndAuraUpdate();
            Verify(eye.AttackDamage == withOne, "an enemy sleeper does not add Attack either");
            Core2026Proof.Summon(p, "CS2_168");
            g.DeathProcessingAndAuraUpdate();
            Verify(eye.AttackDamage == withOne + 1, "a second ordinary Murloc adds +1 Attack (" + eye.AttackDamage + ", wanted " + (withOne + 1) + ")");
        });

        if (failures.Count != 0) throw new Exception(string.Join("\n", failures));
        Console.WriteLine("PASS skycap/murk-eye race count: Dormant and permanent minions do not discount or buff");
    }
}
