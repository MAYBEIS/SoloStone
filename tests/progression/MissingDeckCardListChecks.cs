// The start refusal lists missing copies as "cardId ×N" rows: one row per card, sorted by card id.
internal static class MissingDeckCardListChecks
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    private static LocalCustomDeck Deck(params LocalDeckCard[] entries) =>
        new LocalCustomDeck { CardEntries = entries.ToList() };

    private static LocalDeckCard Copy(string id, int premium = 0) => new LocalDeckCard { Id = id, Premium = premium };

    // Nothing is owned, so every entry is missing exactly its own copies.
    private static List<string> Missing(LocalCustomDeck deck) => LocalCrafting.MissingDeckCardList(deck, (id, premium) => 0);

    // One card can be missing as a normal copy and a golden copy; the refusal must still name it once with the total.
    internal static void MissingDeckCardList_OneRowPerCardWithTotal()
    {
        var rows = Missing(Deck(Copy("EX1_287"), Copy("EX1_287", 1)));
        Check(rows.Count == 1, "two missing copies of one card must stay one row: " + string.Join(" | ", rows));
        Check(rows[0] == "EX1_287 ×2", "the row must carry the missing total: " + rows[0]);
    }

    // The list is read top to bottom, so its rows are sorted by card id (ordinal), not by how the deck stores them.
    internal static void MissingDeckCardList_SortsByCardId()
    {
        var rows = Missing(Deck(Copy("EX1_287"), Copy("CS2_029"), Copy("AT_004")));
        Check(rows.Count == 3, "each missing card must keep its row: " + string.Join(" | ", rows));
        var ids = rows.Select(row => row.Split(' ')[0]).ToArray();
        Check(ids.SequenceEqual(new[] { "AT_004", "CS2_029", "EX1_287" }),
            "rows must be sorted by card id (ordinal): " + string.Join(", ", ids));
    }

    internal static void Run()
    {
        MissingDeckCardList_OneRowPerCardWithTotal();
        MissingDeckCardList_SortsByCardId();
    }
}
