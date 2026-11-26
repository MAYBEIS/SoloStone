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

    // The popup reads one missing card per line: the header keeps the first row, each further card gets its own line.
    internal static void MissingDeckCardRefusal_OneCardPerLine()
    {
        var rows = Missing(Deck(Copy("EX1_287"), Copy("CS2_029"), Copy("AT_004")));
        Check(rows.Count == 3, "the fixture must miss three cards: " + string.Join(" | ", rows));
        const string header = "Acquire missing cards and complete this deck before playing.";
        string text = NativeUIProjection.MissingCardRefusal(header, rows);
        Check(text.Count(c => c == '\n') == 3, "three missing cards plus the summary line must use three line breaks: " + text.Replace("\n", "\\n"));
        var lines = text.Split('\n');
        Check(lines.Length == 4, "three missing cards plus the summary line must span four lines: " + text.Replace("\n", "\\n"));
        Check(lines[0] == header + " Missing: AT_004  ×1", "the header shares the first line with the first card, and its 6-character id is padded to the shared count edge: " + lines[0]);
        Check(lines[1] == "CS2_029 ×1", "each further card takes its own line: " + lines[1]);
        Check(lines[2] == "EX1_287 ×1", "each further card takes its own line and the list drops the sentence period: " + lines[2]);
        Check(lines[3] == "3 cards missing.", "the summary line must tally the missing copies 1+1+1: " + lines[3]);
    }

    // A deck that misses one card must keep the exact single-line text it had before the popup wrapped.
    internal static void MissingDeckCardRefusal_SingleCardStaysOnOneLine()
    {
        var rows = Missing(Deck(Copy("EX1_287"), Copy("EX1_287", 1)));
        Check(rows.Count == 1, "the fixture must miss one card: " + string.Join(" | ", rows));
        const string header = "Acquire missing cards and complete this deck before playing.";
        string text = NativeUIProjection.MissingCardRefusal(header, rows);
        Check(!text.Contains('\n'), "a single missing card must stay on one line: " + text);
        Check(text == header + " Missing: EX1_287 ×2.", "the single-line text must not change: " + text);
    }

    // The counts share one right edge, so a longer id or count never pushes its ×N out of line.
    internal static void MissingDeckCardRefusal_CountsShareOneRightEdge()
    {
        const string header = "Acquire missing cards and complete this deck before playing.";
        var rows = new List<string> { "AT_004 ×3", "CS2_029 ×1", "NEW1_008 ×12" };
        string text = NativeUIProjection.MissingCardRefusal(header, rows);
        var lines = text.Split('\n');
        Check(lines.Length == 4, "three missing cards plus the summary line must span four lines: " + text.Replace("\n", "\\n"));
        Check(lines[0] == header + " Missing: AT_004    ×3", "the first count must end at the shared right edge: " + lines[0]);
        Check(lines[1] == "CS2_029   ×1", "the second count must end at the shared right edge: " + lines[1]);
        Check(lines[2] == "NEW1_008 ×12", "the last count must end at the shared right edge: " + lines[2]);
        Check(lines[3] == "16 cards missing.", "the summary line must tally the missing copies 3+1+12: " + lines[3]);
    }

    // The rows keep their shared right edge; the popup ends with a line that tallies every missing copy.
    internal static void MissingDeckCardRefusal_EndsWithMissingTotal()
    {
        const string header = "Acquire missing cards and complete this deck before playing.";
        var rows = new List<string> { "AT_004 ×3", "CS2_029 ×1", "NEW1_008 ×12" };
        string text = NativeUIProjection.MissingCardRefusal(header, rows);
        var lines = text.Split('\n');
        Check(lines.Length == 4, "three missing cards plus the summary line must span four lines: " + text.Replace("\n", "\\n"));
        Check(lines[0] == header + " Missing: AT_004    ×3", "the first count must end at the shared right edge: " + lines[0]);
        Check(lines[1] == "CS2_029   ×1", "the second count must end at the shared right edge: " + lines[1]);
        Check(lines[2] == "NEW1_008 ×12", "list rows drop the sentence period, the summary line carries it: " + lines[2]);
        Check(lines[3] == "16 cards missing.", "the last line must tally the missing copies 3+1+12: " + lines[3]);
    }

    // The popup reads one row per missing card, top to bottom; whichever source filled the rows, they read in card id order.
    internal static void MissingCardRefusal_RowsReadInCardIdOrder()
    {
        const string header = "Acquire missing cards and complete this deck before playing.";
        var rows = new List<string> { "EX1_287 ×2", "AT_004 ×1", "CS2_029 ×5" };
        string text = NativeUIProjection.MissingCardRefusal(header, rows);
        var lines = text.Split('\n');
        Check(lines.Length == 4, "three missing cards plus the summary must span four lines: " + text.Replace("\n", "\\n"));
        Check(lines[0] == header + " Missing: AT_004  ×1", "rows must read in card id order: " + lines[0]);
        Check(lines[1] == "CS2_029 ×5", "rows must read in card id order: " + lines[1]);
        Check(lines[2] == "EX1_287 ×2", "rows must read in card id order: " + lines[2]);
        Check(lines[3] == "8 cards missing.", "the tally follows the sorted rows (1+5+2): " + lines[3]);
    }

    // A deck with nothing missing keeps the caller's sentence as it is: no list row, no tally, no stray line break.
    internal static void MissingDeckCardRefusal_NoMissingCardsKeepsMessage()
    {
        const string header = "Acquire missing cards and complete this deck before playing.";
        string empty = NativeUIProjection.MissingCardRefusal(header, new List<string>());
        Check(empty == header, "an empty missing list must return the message untouched: " + empty.Replace("\n", "\\n"));
        Check(!empty.Contains('\n'), "an empty missing list must add no line break: " + empty.Replace("\n", "\\n"));
        Check(NativeUIProjection.MissingCardRefusal(header, null) == header,
            "a missing list of null must return the message untouched.");
        // A blank row names no card, so it must not open the list or the tally either.
        string blank = NativeUIProjection.MissingCardRefusal(header, new List<string> { " ", "" });
        Check(blank == header, "blank rows must return the message untouched: " + blank.Replace("\n", "\\n"));
        Check(!blank.Contains('\n'), "blank rows must add no line break: " + blank.Replace("\n", "\\n"));
    }

    internal static void Run()
    {
        MissingDeckCardRefusal_NoMissingCardsKeepsMessage();
        MissingDeckCardList_OneRowPerCardWithTotal();
        MissingDeckCardList_SortsByCardId();
        MissingDeckCardRefusal_OneCardPerLine();
        MissingDeckCardRefusal_SingleCardStaysOnOneLine();
        MissingDeckCardRefusal_CountsShareOneRightEdge();
        MissingDeckCardRefusal_EndsWithMissingTotal();
        MissingCardRefusal_RowsReadInCardIdOrder();
    }
}