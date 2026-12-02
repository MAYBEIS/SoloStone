using SabberStoneCore.Config;
using SabberStoneCore.Enums;
using SabberStoneCore.Kettle;
using SabberStoneCore.Model;
using SabberStoneCore.Model.Entities;

// BOT_429 Flark's Boom-Zooka: "[x]Summon 3 minions from your deck. They attack enemy minions, then die."
// The attacks run with skipPrePhase and skipDeathPhase (BoomsdayCardsGen.cs BOT_429), so the defender pick is the only
// place that decides who may be swung at. A Dormant enemy minion is Untouchable: BoardZone.GetAll(predicate) applies
// !p.Untouchable before the predicate (BoardZone.cs:449-454), so the pick must go through that overload instead of
// enumerating BoardZone, or a forced attack lands on a sleeper that no legal attack could reach.
internal static class BOT_429Proof
{
    private static Game Fixture()
    {
        var game = new Game(new GameConfig { RandomSeed = 1122, StartPlayer = 1, Shuffle = false, SkipMulligan = true,
            History = true, Logging = false, FormatType = FormatType.FT_WILD,
            Player1HeroClass = CardClass.HUNTER, Player2HeroClass = CardClass.MAGE,
            Player1Deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 10).ToList(),
            Player2Deck = Enumerable.Repeat(Cards.FromId("CS2_182"), 10).ToList() });
        game.StartGame();
        foreach (var p in new[] { game.Player1, game.Player2 })
        {
            foreach (var card in p.HandZone.ToArray()) { p.HandZone.Remove(card); p.SetasideZone.Add(card); }
            p.BaseMana = 10;
        }
        return game;
    }

    private static Minion Sleeper(Game game)
    {
        var minion = Core2026Proof.Summon(game.Player2, "CS2_182");
        minion[GameTag.DORMANT] = 1;
        game.DeathProcessingAndAuraUpdate();
        Core2026Proof.Check(minion.IsDormant && minion.Untouchable, "staged enemy CS2_182 is Dormant and Untouchable");
        return minion;
    }

    private static int AttackBlocks(Game game, int targetId, int cursor) =>
        game.PowerHistory.Full.Skip(cursor).OfType<PowerHistoryBlockStart>()
            .Count(block => block.BlockType == BlockType.ATTACK && block.Target == targetId);

    internal static void Run()
    {
        // Only a sleeper on the enemy board: the three summoned minions have no legal defender, so nothing attacks.
        {
            var game = Fixture(); var me = game.Player1;
            var sleeper = Sleeper(game);
            int health = sleeper.Health, damage = sleeper.Damage;
            Core2026Proof.Check(health == 5, "staged sleeper starts at 5 health (health " + health + ")");
            int cursor = game.PowerHistory.Full.Count;

            Core2026Proof.Play(game, me, "BOT_429");
            game.DeathProcessingAndAuraUpdate();

            Core2026Proof.Check(sleeper.Health == health && sleeper.Damage == damage,
                "BOT_429 never damages the Dormant enemy minion (health " + sleeper.Health + "/" + sleeper.Damage
                + " damage, want " + health + "/" + damage + ")");
            Core2026Proof.Check(sleeper[GameTag.DAMAGE] == 0, "the Dormant enemy minion carries no DAMAGE tag");
            Core2026Proof.Check(AttackBlocks(game, sleeper.Id, cursor) == 0,
                "no BLOCK ATTACK targets the Dormant enemy minion (" + AttackBlocks(game, sleeper.Id, cursor) + " found)");
        }

        // A sleeper beside an ordinary minion: every attack goes to the ordinary one, the sleeper keeps its stats.
        {
            var game = Fixture(); var me = game.Player1;
            var sleeper = Sleeper(game);
            var awake = Core2026Proof.Summon(game.Player2, "CS2_182");
            int health = sleeper.Health, damage = sleeper.Damage;
            int cursor = game.PowerHistory.Full.Count;

            Core2026Proof.Play(game, me, "BOT_429");
            game.DeathProcessingAndAuraUpdate();

            Core2026Proof.Check(sleeper.Health == health && sleeper.Damage == damage,
                "BOT_429 leaves the Dormant minion untouched beside a legal defender (health " + sleeper.Health + "/"
                + sleeper.Damage + " damage, want " + health + "/" + damage + ")");
            Core2026Proof.Check(AttackBlocks(game, sleeper.Id, cursor) == 0,
                "no BLOCK ATTACK targets the Dormant minion in the mixed board (" + AttackBlocks(game, sleeper.Id, cursor) + " found)");
            Core2026Proof.Check(AttackBlocks(game, awake.Id, cursor) > 0,
                "BOT_429 attacks the ordinary enemy minion (" + AttackBlocks(game, awake.Id, cursor) + " blocks)");
        }
    }
}