using SabberStoneCore.Model;

// Cards with a collectible definition but no implemented behaviour are registered as
// Past "stub-display" members, so the whole season is browsable and ownable in Wild while those shells stay out of
// every deck: Implemented stays false and no custom/legal deckbuilding path accepts them.
internal static class StubDisplayCardsChecks
{
    // One shell from each of three retired sets: Blackrock Mountain, League of Explorers, The Grand Tournament.
    private static readonly string[] Stubs = { "DRG_006", "ULD_003", "AT_027" };

    private static int checks;
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("stub display: " + message);
        checks++;
    }
    private static bool Refused(Action action)
    {
        try { action(); } catch (InvalidOperationException) { return true; }
        return false;
    }

    internal static void Run()
    {
        var policy = OfflinePoolPolicy.Load();
        var byId = policy.Members.ToDictionary(member => member.CardId, StringComparer.Ordinal);
        foreach (string id in Stubs)
        {
            Check(byId.TryGetValue(id, out var member), "the shell card is a catalog member: " + id);
            Check(member.Scope == "Past", "the shell card sits in the Past pool: " + id);
            Check(member.RegistrationKind == "stub-display", "the shell card carries the stub-display kind: " + id);
            var card = Cards.FromId(id);
            Check(card != null && card.Collectible, "the shell card keeps its collectible definition: " + id);
            Check(!card.Implemented, "the shell card stays unimplemented: " + id);
            Check(LocalProfile.IsWildAdmittedCard(id), "the shell card is Wild-admitted: " + id);
            Check(NativeUIProjection.WildOwnsCard(id), "the shell card shows in the Wild collection: " + id);
            Check(!LocalDecks.CustomCards.Any(candidate => candidate.Id == id),
                "the shell card is not a deckbuilding card: " + id);
        }
        // A stored deck that would hold a shell is refused by the same gate that prices and lists it.
        foreach (string id in Stubs)
        {
            var deck = LocalDecks.Get("mage").CardIds;
            deck[0] = id;
            Check(Refused(() => LocalDecks.Custom("shell " + id, "HERO_08", deck)),
                "a deck holding the shell card is refused: " + id);
        }
        Check(!LocalProfile.IsWildAdmittedCard("CS2_182"), "the evidence-guard sample stays out of the Wild channel");
        Check(policy.Members.All(member => member.CardId != "CS2_182"), "the evidence-guard sample stays unregistered");
        Console.WriteLine("PASS stub display: " + Stubs.Length + " shell cards admitted to Wild, unimplemented and out of decks ("
            + checks + " checks)");
    }
}
