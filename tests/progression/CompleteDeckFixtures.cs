using System.Collections.Generic;
using System.Linq;

// #87 (owner 2026-11-15): the Classic shop decks are no longer Standard-legal, so the "complete deck"
// fixtures used by the picker/start checks build the Core starter deck a fresh profile can actually own.
internal static class CompleteDeckFixtures
{
    internal static List<string> StandardMage(LocalProfile profile)
    {
        var cards = LocalDecks.PlayerCoreStarterDecks.Single(deck => deck.Id == "player-core-mage").Build()
            .Select(card => card.Id).ToList();
        Own(profile, cards);
        return cards;
    }

    internal static void Own(LocalProfile profile, IEnumerable<string> ids)
    {
        string[] missing = ids.Distinct().Where(id => profile.OwnedCount(id) == 0).ToArray();
        if (missing.Length > 0)
            profile.CommitChange(next => { foreach (string id in missing) next.Collection.Add(new LocalCardCount { Id = id, Count = 2, Acquired = 2 }); return true; });
    }
}
