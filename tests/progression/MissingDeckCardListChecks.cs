// The start refusal lists missing copies as "cardId ×N" rows: one row per card, sorted by card id.
internal static class MissingDeckCardListChecks
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    private static LocalCustomDeck Deck(params LocalDeckCard[] entries) =>
        new LocalCustomDeck { CardEntries = entries.ToList() };

    private static LocalDeckCard Copy(string id, int premium = 0) => new LocalDeckCard { Id = id, Premium = premium };

    // Nothing is owned, so every entry is missing exactly its own copies.
    private static List<string> Missing(LocalCustomDeck deck) => LocalCrafting.MissingDeckCardList(deck, (id, premium) => 0);

    // 改动49 fixtures: a mage deck that holds a Past card makes the file Wild; CATA_452 is a Standard mage card the
    // fresh profile never owns (改动122 turned EX1_287 into a Past card, so it can no longer stand for a missing copy),
    // while EX1_008 is owned by the starter collection.
    private const string PastCard = "AT_004";
    private const string UnownedCard = "CATA_452";
    private const string OwnedCard = "EX1_008";

    // #87 keys the copy limit and the collection by reprint group, and the V16 migration rewrites Classic rows to their
    // Core reprints, so the fixture is granted after any format switch the test makes.
    private static void OwnMage(LocalProfile profile)
    {
        var fixture = LocalDecks.Get("mage").CardIds.Distinct().ToArray();
        profile.CommitChange(next => { foreach (string id in fixture) { if (next.Collection.All(row => row.Id != id) && next.Collection.All(row => row.Id != "CORE_" + id)) next.Collection.Add(new LocalCardCount { Id = id, Count = 2, Acquired = 2 }); } return true; });
    }

    // #87 ships a Core starter per class: it is the one 30-card Standard deck a fresh profile can actually complete, so
    // the complete-deck fixtures use it instead of the pre-#87 Classic shop deck.
    private static List<string> StarterMage(LocalProfile profile)
    {
        var cards = LocalDecks.PlayerCoreStarterDecks.Single(deck => deck.Id == "player-core-mage").Build()
            .Select(card => card.Id).ToList();
        var missing = cards.Distinct().Where(id => profile.OwnedCount(id) == 0).ToArray();
        if (missing.Length > 0)
            profile.CommitChange(next => { foreach (string id in missing) next.Collection.Add(new LocalCardCount { Id = id, Count = 2, Acquired = 2 }); return true; });
        return cards;
    }

    // #87 reprints the Classic shop deck into Core: a Standard deck holding the old Classic ids is no longer legal,
    // so the complete-deck fixtures use the Core reprint and the profile is granted any reprint the starter misses.
    private static List<string> CoreMage(LocalProfile profile)
    {
        var core = LocalDecks.Get("mage").CardIds
            .Select(id => LocalCoreProgression.Unlocks.FirstOrDefault(row => row.CopyGroup == id)?.Id ?? id).ToList();
        var missing = core.Distinct().Where(id => !profile.OwnedCards.Any(row => row.Id == id)).ToArray();
        if (missing.Length > 0)
            profile.CommitChange(next => { foreach (string id in missing) next.Collection.Add(new LocalCardCount { Id = id, Count = 2, Acquired = 2 }); return true; });
        return core;
    }

    private static void WithProfile(string name, Action<LocalProfile> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-missingdecks-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, name + ".xml")))
            {
                // #87's V16 starter is Core-based: the Classic shop deck a profile used to start with is no longer
                // granted, so the shared fixture stands for a player who owns it; tests still choose their own unowned cards.
                OwnMage(profile);
                body(profile);
            }
        }
        finally { Directory.Delete(root, true); }
    }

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

    // 改动49: the picker's start refusal must come from the same gate the entry reads, so a Wild deck that misses a
    // copy is refused before the click and the popup names the copy the player must acquire.
    internal static void PickerStart_WildDeckWithUnownedCardRefusesStart()
    {
        WithProfile("start-wild", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds;
            cards[0] = PastCard;          // Wild-admitted: owned by the Wild channel, never a missing copy
            cards[1] = UnownedCard;       // Standard and unowned in a fresh profile: the one missing copy
            profile.SaveDeck("Picker start wild", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;

            var rows = profile.MissingDeckCards(draft.Id);
            Check(rows.Count == 1 && rows[0].StartsWith(UnownedCard, StringComparison.Ordinal),
                "the fixture must miss only the unowned Standard copy: " + string.Join(" | ", rows));
            Check(rows.All(row => !row.StartsWith(PastCard, StringComparison.Ordinal)),
                "the Wild channel must own the Past card at deck start: " + string.Join(" | ", rows));

            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(gate == NativeUIProjection.PickerDeckGate.MissingCards,
                "a Wild deck missing a copy must be MissingCards: " + gate);
            Check(!NativeUIProjection.PickerPlayEnabled(gate), "a deck missing a copy must not start the match");

            string refusal = NativeUIProjection.PickerStartRefusal(gate, draft.Name, rows);
            // 改动56: a deck that misses copies says how many and which card comes first, not the acquire sentence.
            Check(refusal == "缺 1 张：" + UnownedCard,
                "StartPicked must refuse with the missing-copy count and the first card: " + (refusal ?? "null"));
            Check(refusal != null && refusal.Contains(UnownedCard),
                "the refusal must name the missing card: " + (refusal ?? "null"));
        });
    }

    // 改动49: completing the same saved deck clears the refusal and gives the entry back.
    internal static void PickerStart_CompletedDeckEnablesPlay()
    {
        WithProfile("start-restored", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds;
            cards[0] = PastCard;
            cards[1] = UnownedCard;
            profile.SaveDeck("Picker start wild", "HERO_08", cards);
            long id = profile.CustomDeck.Id;

            cards[1] = OwnedCard;         // same saved deck, now every copy is owned
            profile.SaveDeck("Picker start wild", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;
            Check(draft.Id == id, "the fixture must complete the same saved deck: " + draft.Id);

            var rows = profile.MissingDeckCards(draft.Id);
            Check(rows.Count == 0, "the completed deck must miss no card: " + string.Join(" | ", rows));
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(gate == NativeUIProjection.PickerDeckGate.Start, "the completed deck must be startable: " + gate);
            Check(NativeUIProjection.PickerPlayEnabled(gate), "the completed deck must give the start back");
            Check(NativeUIProjection.PickerStartRefusal(gate, draft.Name, rows) == null,
                "a startable deck must have nothing left to refuse");
        });
    }

    // 改动49: StartPicked keeps no completeness judgment of its own: it must read the same gate and the same refusal
    // text as the entry, so the disabled state and the popup can never disagree. StartPicked is Unity-side and is not
    // compiled into this suite, so the guard reads the plugin source; the sample below proves it flags the old line.
    private static bool StartPickedHasOwnCompletenessJudgment(string body) =>
        body.Contains("IsDeckComplete", StringComparison.Ordinal);

    internal static void PickerStart_StartPickedTakesItsRefusalFromTheOneGate()
    {
        Check(StartPickedHasOwnCompletenessJudgment("if (custom != null && !Profile.IsDeckComplete(custom.Id)) { }"),
            "the guard must flag the completeness judgment it forbids");

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the single-source guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        int start = source.IndexOf("internal static void StartPicked(bool rematch)", StringComparison.Ordinal);
        Check(start >= 0, "StartPicked must exist in NativeUIProbe.cs");
        int end = source.IndexOf("private static bool HomeButtonGate()", start, StringComparison.Ordinal);
        Check(end > start, "StartPicked must end before HomeButtonGate");
        string body = source.Substring(start, end - start);
        Check(!StartPickedHasOwnCompletenessJudgment(body),
            "StartPicked must keep no completeness judgment: the picker gate is the only one");
        Check(body.Contains("PickerStartRefusal", StringComparison.Ordinal),
            "StartPicked must refuse through the picker's one start decision");
    }

    // 改动50 fixture: a Wild mage deck that replaces three starter cards with unowned Standard copies, so the deck
    // misses exactly three cards through the one Wild-aware missing list the entry and the refusal share.
    private static string[] MissingThreeFixture(LocalProfile profile)
    {
        var cards = LocalDecks.Get("mage").CardIds.ToArray();
        cards[0] = PastCard;
        var unowned = LocalShop.StandardCollectionCards
            .Where(card => card != null && card.Implemented && LocalCardCatalog.InActiveMeta(card)
                && LocalDecks.IsAllowedInDeck(card, SabberStoneCore.Enums.CardClass.MAGE)
                && !profile.OwnedCards.Any(owned => owned.Id == card.Id))
            .Select(card => card.Id).Distinct(StringComparer.Ordinal).Take(3).ToArray();
        Check(unowned.Length == 3, "the fixture must find three unowned Standard cards: " + unowned.Length);
        for (int i = 0; i < unowned.Length; i++) cards[1 + i] = unowned[i];
        profile.SaveDeck("Picker collection route", "HERO_08", cards);
        return unowned;
    }

    // 改动101 fixture: the same three unowned Standard cards, but the ordinal-first card fills two slots, so the first
    // missing row misses two copies and stays missing after the middle row is crafted. That keeps 改动83's still-missing
    // row reachable while 改动89's forward keyboard walk runs over one deck.
    private static string[] MissingThreeWithFirstTwoFixture(LocalProfile profile)
    {
        var cards = LocalDecks.Get("mage").CardIds.ToArray();
        cards[0] = PastCard;
        string[] ordered = LocalShop.StandardCollectionCards
            .Where(card => card != null && card.Implemented && LocalCardCatalog.InActiveMeta(card)
                && LocalDecks.IsAllowedInDeck(card, SabberStoneCore.Enums.CardClass.MAGE)
                && !profile.OwnedCards.Any(owned => owned.Id == card.Id))
            .Select(card => card.Id).Distinct(StringComparer.Ordinal).Take(3)
            .OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Check(ordered.Length == 3, "the fixture must find three unowned Standard cards: " + ordered.Length);
        string first = ordered[0];
        cards[1] = first;
        cards[2] = first;
        cards[3] = ordered[1];
        cards[4] = ordered[2];
        profile.SaveDeck("Picker collection route", "HERO_08", cards);
        List<string> missing = profile.MissingDeckCards(profile.CustomDeck.Id).ToList();
        Check(missing.Count == 3, "premise: the deck misses three rows: " + string.Join(" | ", missing));
        Check(missing[0] == first + " ×2", "premise: the first row misses two copies: " + missing[0]);
        return ordered;
    }
    // 改动67 fixture: a mage deck that replaces two starter cards with unowned Standard copies, so the edited deck has
    // exactly two missing slots through the one missing list every 改动 before this one already reads.
    private static string[] MissingTwoFixture(LocalProfile profile)
    {
        var cards = LocalDecks.Get("mage").CardIds.ToArray();
        var unowned = LocalShop.StandardCollectionCards
            .Where(card => card != null && card.Implemented && LocalCardCatalog.InActiveMeta(card)
                && LocalDecks.IsAllowedInDeck(card, SabberStoneCore.Enums.CardClass.MAGE)
                && !profile.OwnedCards.Any(owned => owned.Id == card.Id)
                && !cards.Contains(card.Id))
            .Select(card => card.Id).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        Check(unowned.Length == 2, "the fixture must find two unowned Standard cards: " + unowned.Length);
        cards[0] = unowned[0];
        cards[1] = unowned[1];
        profile.SaveDeck("Editor remove missing", "HERO_08", cards);
        return unowned;
    }

    // 改动50 A: a deck that misses three copies keeps the native label and names the missing count on the entry.
    // The count is the one MissingDeckCards/PickerMissingCards figure, not a second tally of the deck.
    internal static void PickerPlayLabel_MissingThreeNamesTheCount()
    {
        WithProfile("label-three", profile =>
        {
            var unowned = MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(gate == NativeUIProjection.PickerDeckGate.MissingCards,
                "a deck missing three copies must be MissingCards: " + gate);
            Check(missing == 3 && rows.Count == 3,
                "the one missing count must be three; rows: " + string.Join(" | ", rows));
            Check(unowned.All(id => rows.Any(row => row.StartsWith(id + " ", StringComparison.Ordinal))),
                "the count must come from the same missing list: " + string.Join(" | ", rows));
            string label = NativeUIProjection.PickerPlayLabel("Play", gate, missing);
            Check(label.Contains("缺 3 张", StringComparison.Ordinal),
                "the entry must say how many copies are missing: " + label);
            Check(label == "Play（缺 3 张）", "the entry keeps the native label and one suffix: " + label);
            Check(!NativeUIProjection.PickerPlayEnabled(gate), "a deck missing copies must not start the match");
        });
    }

    // 改动50 B: the missing-copy entry is one pure route decision - it goes to the collection scene and lands on the
    // first missing card (the same first card the refusal lists), with no second page and no second count.
    internal static void PickerCollectionRoute_MissingCardsOpensAtTheFirstMissingCard()
    {
        WithProfile("route-missing", profile =>
        {
            MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(gate == NativeUIProjection.PickerDeckGate.MissingCards,
                "the fixture must be a missing-copy deck: " + gate);
            Check(NativeUIProjection.PickerCollectionRouteFor(gate) == NativeUIProjection.PickerCollectionRoute.CollectionManager,
                "a deck missing copies must offer the collection route");
            string card = NativeUIProjection.PickerCollectionRouteCard(gate, rows);
            Check(card != null, "the collection route must name the card to locate");
            Check(card == NativeUIProjection.PickerPlayFirstMissingCard(rows),
                "the entry must open at the first missing card: " + card);
            Check(rows.Any(row => row.StartsWith(card + " ", StringComparison.Ordinal)),
                "the routed card must be a real missing row: " + card + " rows=" + string.Join(" | ", rows));
            Check(card == rows.Select(row => row.Split(' ')[0]).OrderBy(id => id, StringComparer.Ordinal).First(),
                "the first missing card is the lowest card id: " + card);
        });
    }

    // 改动50 C: completing the same saved deck removes the entry and gives the start back.
    internal static void PickerCollectionRoute_CompletedDeckHasNoEntry()
    {
        WithProfile("route-complete", profile =>
        {
            MissingThreeFixture(profile);
            long id = profile.CustomDeck.Id;
            var cards = LocalDecks.Get("mage").CardIds.ToArray();
            cards[0] = PastCard;
            profile.SaveDeck("Picker collection route", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;
            Check(draft.Id == id, "the fixture must complete the same saved deck: " + draft.Id);
            var rows = profile.MissingDeckCards(draft.Id);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(rows.Count == 0, "the completed deck must miss no card: " + string.Join(" | ", rows));
            Check(gate == NativeUIProjection.PickerDeckGate.Start, "the completed deck must be startable: " + gate);
            Check(NativeUIProjection.PickerCollectionRouteFor(gate) == NativeUIProjection.PickerCollectionRoute.None,
                "a startable deck must not offer the collection entry");
            Check(NativeUIProjection.PickerCollectionRouteCard(gate, rows) == null,
                "a startable deck must not name a card to locate");
            Check(NativeUIProjection.PickerPlayEnabled(gate), "the completed deck must give the start back");
            Check(NativeUIProjection.PickerPlayLabel("Play", gate, 0) == "Play",
                "a startable deck keeps the native label");
        });
    }
    // 改动51 fixtures: the collection page lists the mage page; these Standard cards are unowned in a fresh profile.
    private static string[] UnownedStandardMageCards(LocalProfile profile, int take)
    {
        var unowned = LocalShop.StandardCollectionCards
            .Where(card => card != null && card.Implemented && LocalCardCatalog.InActiveMeta(card)
                && LocalDecks.IsAllowedInDeck(card, SabberStoneCore.Enums.CardClass.MAGE)
                && !profile.OwnedCards.Any(owned => owned.Id == card.Id))
            .Select(card => card.Id).Distinct(StringComparer.Ordinal).Take(take).ToArray();
        Check(unowned.Length == take, "the fixture must find " + take + " unowned Standard cards: " + unowned.Length);
        return unowned;
    }

    private static string Marked(NativeUIProjection.CollectionEntry[] entries) =>
        string.Join(",", entries.Where(entry => entry.Missing).Select(entry => entry.CardId));

    // 改动51 A: a Wild page that misses two copies marks exactly those two entries. A Past card is owned by the Wild
    // channel even though the ledger has no copy, so it must never be marked.
    internal static void CollectionEntries_WildMissingCardsAreMarked()
    {
        WithProfile("collection-mark-two", profile =>
        {
            var unowned = UnownedStandardMageCards(profile, 2);
            var page = LocalDecks.Get("mage").CardIds.Concat(unowned).Concat(new[] { PastCard }).ToArray();
            var entries = NativeUIProjection.CollectionEntries(page, profile.Collection, true);
            Check(entries.Length == page.Distinct(StringComparer.Ordinal).Count(),
                "the page projection must keep one entry per card: " + entries.Length + " of " + page.Length);
            var marked = entries.Where(entry => entry.Missing).Select(entry => entry.CardId).ToArray();
            Check(marked.Length == 2, "a Wild page missing two cards must mark two entries: " + Marked(entries));
            Check(unowned.All(id => marked.Contains(id, StringComparer.Ordinal)),
                "both unowned Standard cards must carry the mark: " + Marked(entries));
            Check(!marked.Contains(PastCard, StringComparer.Ordinal),
                "a Wild-admitted Past card is owned by the Wild channel and must not be marked: " + Marked(entries));
        });
    }

    // 改动51 B: an owned card and a Wild-admitted Past card keep no mark; the page carries the mark only on unowned cards.
    internal static void CollectionEntries_OwnedCardsKeepNoMark()
    {
        WithProfile("collection-mark-owned", profile =>
        {
            var page = LocalDecks.Get("mage").CardIds.Concat(new[] { OwnedCard, PastCard }).ToArray();
            var entries = NativeUIProjection.CollectionEntries(page, profile.Collection, true);
            Check(entries.Length == page.Distinct(StringComparer.Ordinal).Count(), "one entry per owned page card: " + entries.Length);
            Check(entries.All(entry => !entry.Missing), "an owned Wild page must carry no missing mark: " + Marked(entries));
            Check(entries.Single(entry => entry.CardId == OwnedCard).Missing == false, "an owned card must not be marked");
            Check(entries.Single(entry => entry.CardId == PastCard).Missing == false, "a Wild-admitted Past card must not be marked");
        });
    }

    // 改动51 C: acquiring the two missing copies drops their marks from the same page projection.
    internal static void CollectionEntries_CompletedCardsLoseTheMark()
    {
        WithProfile("collection-mark-restored", profile =>
        {
            var unowned = UnownedStandardMageCards(profile, 2);
            var page = LocalDecks.Get("mage").CardIds.Concat(unowned).ToArray();
            var before = NativeUIProjection.CollectionEntries(page, profile.Collection, true);
            Check(before.Count(entry => entry.Missing) == 2, "premise: the page marks the two unowned copies: " + Marked(before));

            var owned = profile.Collection.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            foreach (string id in unowned) owned[id] = 2;
            var after = NativeUIProjection.CollectionEntries(page, owned, true);
            Check(after.Count(entry => entry.Missing) == 0,
                "the completed page must drop every mark: " + Marked(after));
            Check(after.All(entry => !entry.Missing), "no entry may stay marked once its copies are owned");
        });
    }

    // 改动52 fixtures: the demand is the deck's own missing list - the same "cardId xN" rows the start refusal
    // prints - so the tile, the Play caption and the popup can never state two different numbers.
    private static List<string> MissingWithOwned(string cardId, int copies, int owned) =>
        LocalCrafting.MissingDeckCardList(Deck(Enumerable.Range(0, copies).Select(_ => Copy(cardId)).ToArray()),
            (id, premium) => id == cardId ? owned : 0);

    // 改动52 A: a deck that demands two copies and owns none says "缺 2 份" under the card.
    internal static void CollectionMissingMark_TwoDemandedZeroOwnedSaysTwo()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 0);
        Check(rows.Count == 1 && rows[0] == UnownedCard + " ×2",
            "premise: the deck misses both demanded copies: " + string.Join(" | ", rows));
        var entry = NativeUIProjection.CollectionMissingEntries(new[] { UnownedCard }, rows, false).Single();
        Check(entry.CardId == UnownedCard, "the page entry keeps its card: " + entry.CardId);
        Check(entry.MissingCopies == 2, "the tile must carry the two missing copies: " + entry.MissingCopies);
        Check(entry.Missing, "a tile that misses copies keeps the boolean mark the 改动51 callers read");
        Check(NativeUIProjection.CollectionMissingMarkText(entry.MissingCopies) == "缺 2 份",
            "the tile must read how many copies are missing: " + NativeUIProjection.CollectionMissingMarkText(entry.MissingCopies));
    }

    // 改动52 B: one owned copy of a two-copy demand leaves exactly one missing copy, and the tile says so.
    internal static void CollectionMissingMark_TwoDemandedOneOwnedSaysOne()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 1);
        Check(rows.Count == 1 && rows[0] == UnownedCard + " ×1",
            "premise: the deck misses the second copy: " + string.Join(" | ", rows));
        var entry = NativeUIProjection.CollectionMissingEntries(new[] { UnownedCard }, rows, false).Single();
        Check(entry.MissingCopies == 1, "one owned copy must leave one missing copy: " + entry.MissingCopies);
        Check(NativeUIProjection.CollectionMissingMarkText(entry.MissingCopies) == "缺 1 份",
            "the tile must read the single missing copy: " + NativeUIProjection.CollectionMissingMarkText(entry.MissingCopies));
    }

    // 改动52 C: a satisfied demand carries no mark and no text.
    internal static void CollectionMissingMark_SatisfiedDemandKeepsNoMark()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 2);
        Check(rows.Count == 0, "premise: two owned copies satisfy the demand: " + string.Join(" | ", rows));
        var entry = NativeUIProjection.CollectionMissingEntries(new[] { UnownedCard }, rows, false).Single();
        Check(entry.MissingCopies == 0, "a satisfied demand must carry no missing copy: " + entry.MissingCopies);
        Check(!entry.Missing, "a satisfied demand must keep no boolean mark");
        Check(NativeUIProjection.CollectionMissingMarkText(entry.MissingCopies) == null,
            "a satisfied demand must keep no mark text: " + NativeUIProjection.CollectionMissingMarkText(entry.MissingCopies));
    }

    // 改动52 D: the boolean view the 改动51 callers read stays true of the same number, the Wild channel still owns its
    // Past copies, and a page card the deck does not ask for stays unmarked.
    internal static void CollectionMissingMark_KeepsTheBooleanViewAndTheWildChannel()
    {
        var rows = new[] { UnownedCard + " ×2", PastCard + " ×2" };
        var entries = NativeUIProjection.CollectionMissingEntries(new[] { UnownedCard, PastCard, OwnedCard }, rows, true);
        var unowned = entries.Single(entry => entry.CardId == UnownedCard);
        Check(unowned.Missing && unowned.MissingCopies == 2, "the demanded card keeps both its mark and its count: " + unowned.MissingCopies);
        var past = entries.Single(entry => entry.CardId == PastCard);
        Check(!past.Missing && past.MissingCopies == 0,
            "a Wild-admitted Past card is owned by the Wild channel and must not carry copies: " + past.MissingCopies);
        var unasked = entries.Single(entry => entry.CardId == OwnedCard);
        Check(!unasked.Missing && NativeUIProjection.CollectionMissingMarkText(unasked.MissingCopies) == null,
            "a page card the deck does not demand stays unmarked");

        var legacy = NativeUIProjection.CollectionEntries(new[] { UnownedCard, OwnedCard },
            new Dictionary<string, int>(StringComparer.Ordinal) { { OwnedCard, 2 } }, false).Single(entry => entry.CardId == UnownedCard);
        Check(legacy.Missing && legacy.MissingCopies == 1,
            "the owned-map projection still marks an unowned card as one copy: " + legacy.MissingCopies);
    }

    // 改动52 E: the tile's text and its number come from the projection and from the open deck's own missing list, never
    // from a second tally beside it. MarkMissingCollectionCards is Unity-side and not compiled into this suite, so the
    // guard reads the plugin source; the samples below prove it flags the lines it forbids.
    private static string ProbeBody(string source, string from, string to)
    {
        int start = source.IndexOf(from, StringComparison.Ordinal);
        Check(start >= 0, from + " must exist in NativeUIProbe.cs");
        int end = source.IndexOf(to, start, StringComparison.Ordinal);
        Check(end > start, from + " must end before " + to);
        return source.Substring(start, end - start);
    }

    internal static void CollectionMissingMark_NativeTilesReadTheDeckCopyCount()
    {
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the single-source guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        string marking = ProbeBody(source, "internal static void MarkMissingCollectionCards()", "private static Component MissingMark(");
        Check(marking.Contains("CollectionMissingEntries", StringComparison.Ordinal),
            "the marks must come from the projection that is under test");
        Check(marking.Contains("MissingDeckCards", StringComparison.Ordinal),
            "the marks must read the open deck's own missing list");
        Check(!marking.Contains("GetTotalOwnedCount", StringComparison.Ordinal),
            "the marks must not tally the owned copies a second time beside the deck's list");
        string mark = ProbeBody(source, "private static Component MissingMark(", "#if !SOLOSTONE_RELEASE");
        Check(mark.Contains("CollectionMissingMarkText", StringComparison.Ordinal),
            "the tile must render the projection's missing-copy text");
        Check(!mark.Contains("SetText(clone, \"缺\")", StringComparison.Ordinal),
            "the tile must not keep the old one-word mark");
        Check(mark.Contains("int missingCopies", StringComparison.Ordinal),
            "the tile must be told how many copies are missing, not just that one is");
    }

    // 改动53 A: a marked tile promises exactly what its click does - the deck's own missing copies on that card, and the
    // 改动50 route that opens the collection at the first missing card. The hint and the route read the same projection.
    internal static void CollectionMissingMarkHint_StatesTheClickAndKeepsTheRoute()
    {
        WithProfile("mark-hint-gap", profile =>
        {
            var unowned = MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(gate == NativeUIProjection.PickerDeckGate.MissingCards, "the fixture must be a missing-copy deck: " + gate);
            NativeUIProjection.CollectionEntry entry =
                NativeUIProjection.CollectionMissingEntries(new[] { unowned[0] }, rows, true).Single();
            Check(entry.MissingCopies > 0, "the marked tile must know its own missing copies: " + entry.MissingCopies);
            string hint = NativeUIProjection.CollectionMissingMarkHint(entry.MissingCopies);
            Check(hint == "还缺 " + entry.MissingCopies + " 份，点击补齐",
                "the hint must restate the tile's own count: " + hint);
            Check(NativeUIProjection.CollectionMissingMarkHint(2) == "还缺 2 份，点击补齐",
                "the hint must name the missing copies: " + NativeUIProjection.CollectionMissingMarkHint(2));
            Check(NativeUIProjection.PickerCollectionRouteFor(gate) == NativeUIProjection.PickerCollectionRoute.CollectionManager,
                "a marked tile's click must take the 改动50 collection route");
            string card = NativeUIProjection.PickerCollectionRouteCard(gate, rows);
            Check(card == NativeUIProjection.PickerPlayFirstMissingCard(rows),
                "the click must open at the first missing card the refusal lists: " + card);
        });
    }

    // 改动53 B: a satisfied demand keeps no hint and no jump; a tile that misses nothing must not promise a click.
    internal static void CollectionMissingMarkHint_NoGapKeepsNoHintAndNoJump()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 2);
        NativeUIProjection.CollectionEntry entry =
            NativeUIProjection.CollectionMissingEntries(new[] { UnownedCard }, rows, false).Single();
        Check(entry.MissingCopies == 0 && !entry.Missing, "premise: two owned copies satisfy the demand");
        Check(NativeUIProjection.CollectionMissingMarkHint(entry.MissingCopies) == null,
            "a tile with no gap must show no hint: " + NativeUIProjection.CollectionMissingMarkHint(entry.MissingCopies));
        var gate = NativeUIProjection.PickerDeckGateFor(true, 0, true);
        Check(NativeUIProjection.PickerCollectionRouteFor(gate) == NativeUIProjection.PickerCollectionRoute.None,
            "a deck that misses nothing must not jump: " + gate);
        Check(NativeUIProjection.PickerCollectionRouteCard(gate, rows) == null,
            "a deck that misses nothing must name no card");
    }

    // 改动53 C: the Unity-side tile takes the hint wording and the click route from the projection under test. The
    // samples below prove the guard flags a hardcoded hint and accepts the projection call.
    private static bool ProbeHardcodesHint(string body) => body.Contains("还缺", StringComparison.Ordinal);

    internal static void CollectionMissingMarkHint_NativeTileReadsTheProjection()
    {
        Check(ProbeHardcodesHint("ProfileFormKit.SetText(label, \"还缺 \" + copies + \" 份，点击补齐\");"),
            "the guard must flag a hardcoded hint");
        Check(!ProbeHardcodesHint("ProfileFormKit.SetText(label, NativeUIProjection.CollectionMissingMarkHint(copies));"),
            "the guard must accept the projection call");

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the single-source guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        Check(!source.Contains("还缺", StringComparison.Ordinal),
            "the probe must not hardcode the hint wording");

        string binding = ProbeBody(source, "private static void BindMissingMarkTile(Actor actor)",
            "private static void ShowMissingHint(Actor actor)");
        Check(binding.Contains("AddEventListener", StringComparison.Ordinal),
            "a marked tile must listen on its own element");
        foreach (string type in new[] { "ROLLOVER", "ROLLOUT", "PRESS", "RELEASE" })
            Check(binding.Contains("UIEventType." + type, StringComparison.Ordinal),
                "the tile must answer " + type + " so hover and long-press show the hint and the click jumps");

        string hint = ProbeBody(source, "private static void ShowMissingHint(Actor actor)",
            "private static void HideMissingHint(Actor actor)");
        Check(hint.Contains("CollectionMissingMarkHint", StringComparison.Ordinal),
            "the hint text must come from the projection");
        Check(hint.Contains("missingMarkCopies", StringComparison.Ordinal),
            "the hint must state the tile's own missing copies");
        Check(hint.Contains("SetActive(false)", StringComparison.Ordinal),
            "showing the hint must hide the plain mark instead of stacking two lines");

        string click = ProbeBody(source, "private static void ClickMissingMark(Actor actor)", "#if !SOLOSTONE_RELEASE");
        Check(click.Contains("PickerCollectionRouteFor", StringComparison.Ordinal),
            "the click must ask the 改动50 route whether the collection is the target");
        Check(click.Contains("PickerCollectionRouteCard", StringComparison.Ordinal),
            "the click must take the first missing card from the projection");
        Check(!click.Contains("OrderBy", StringComparison.Ordinal),
            "the click must not pick its own first missing card");
        Check(click.Contains("pickerEditorCard", StringComparison.Ordinal),
            "the click must hand the card to the existing editor jump");
    }

    // 改动54 A: only a tile that still misses copies is a keyboard target, and its Enter action is the one shared key
    // name. A satisfied or unasked tile takes no focus and names no action, so Enter never jumps from a full card.
    internal static void CollectionMissingKey_FocusableOnlyForGapTiles()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 0);
        NativeUIProjection.CollectionEntry gap =
            NativeUIProjection.CollectionMissingEntries(new[] { UnownedCard }, rows, false).Single();
        Check(gap.Missing && gap.MissingCopies == 2, "premise: the deck misses both copies: " + gap.MissingCopies);
        Check(gap.Focusable, "a marked tile must take keyboard focus");
        Check(!string.IsNullOrEmpty(gap.KeyboardAction), "a marked tile must name the Enter action: " + gap.KeyboardAction);
        Check(gap.KeyboardAction == NativeUIProjection.CollectionMissingKeyAction,
            "the Enter action must be the shared key name: " + gap.KeyboardAction);

        var satisfied = NativeUIProjection.CollectionMissingEntries(new[] { UnownedCard },
            MissingWithOwned(UnownedCard, 2, 2), false).Single();
        Check(!satisfied.Missing && satisfied.MissingCopies == 0, "premise: two owned copies satisfy the demand");
        Check(!satisfied.Focusable, "a satisfied tile must not take keyboard focus");
        Check(satisfied.KeyboardAction == null, "a satisfied tile must name no Enter action: " + satisfied.KeyboardAction);

        var page = NativeUIProjection.CollectionEntries(new[] { UnownedCard, OwnedCard },
            new Dictionary<string, int>(StringComparer.Ordinal) { { OwnedCard, 2 } }, false);
        Check(page.All(entry => entry.Focusable == entry.Missing), "focus must follow the mark exactly");
        Check(page.Single(entry => entry.CardId == OwnedCard).KeyboardAction == null,
            "an owned page card must name no Enter action");
    }

    // 改动54 B: pressing Enter runs the same route as clicking. The keyboard action exists only for the missing-copy
    // gate, that gate routes to the collection at the first missing card, and the probe's handler only calls the 改动53
    // click. The samples below prove the guard flags a hardcoded string and its own card ordering.
    private static bool ProbeHardcodesCjk(string body) =>
        body.Any(text => text >= '\u4e00' && text <= '\u9fff');

    internal static void CollectionMissingKey_EnterTakesTheSameRouteAsTheClick()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 0);
        var gate = NativeUIProjection.PickerDeckGateFor(true, 2, false);
        Check(gate == NativeUIProjection.PickerDeckGate.MissingCards, "premise: the deck misses copies: " + gate);
        string clickCard = NativeUIProjection.PickerCollectionRouteCard(gate, rows);
        Check(clickCard != null && clickCard == NativeUIProjection.PickerPlayFirstMissingCard(rows),
            "the route must open at the first missing card: " + clickCard);
        Check(NativeUIProjection.PickerCollectionRouteFor(gate) == NativeUIProjection.PickerCollectionRoute.CollectionManager,
            "the missing-copy gate must route to the collection");
        Check(NativeUIProjection.CollectionMissingKeyActionFor(2) == NativeUIProjection.CollectionMissingKeyAction,
            "a tile with a gap must name the Enter action");
        Check(NativeUIProjection.CollectionMissingKeyActionFor(0) == null,
            "a tile with no gap must name no Enter action");

        Check(ProbeHardcodesCjk("log.LogInfo(\"缺卡\");"), "the guard must flag hardcoded Chinese in the handler");
        Check(ProbeHardcodesCjk("var action = \"自己的首卡\";"), "the guard must flag a hardcoded own card text");
        Check(!ProbeHardcodesCjk("log.LogInfo(\"missing\");"), "the guard must accept ASCII probe text");

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the keyboard guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        string keyboard = ProbeBody(source, "private static void ActivateMissingMarkKeyboard()", "#if !SOLOSTONE_RELEASE");
        Check(!ProbeHardcodesCjk(keyboard), "the Enter handler must not hardcode Chinese wording");
        Check(keyboard.Contains("CollectionMissingKeyAction", StringComparison.Ordinal),
            "Enter must run the action key the projection names");
        Check(keyboard.Contains("ClickMissingMark", StringComparison.Ordinal),
            "Enter must take the 改动53 click path");
        Check(!keyboard.Contains("OrderBy", StringComparison.Ordinal)
                && !keyboard.Contains("PickerPlayFirstMissingCard", StringComparison.Ordinal)
                && !keyboard.Contains("MissingDeckCards", StringComparison.Ordinal),
            "the Enter handler must not pick its own first missing card");

        string marking = ProbeBody(source, "internal static void MarkMissingCollectionCards()", "private static void BindMissingMarkTile");
        Check(marking.Contains("Focusable", StringComparison.Ordinal) && marking.Contains("KeyboardAction", StringComparison.Ordinal),
            "the tile build must carry both projected keyboard fields");
        Check(marking.Contains("ActivateMissingMarkKeyboard", StringComparison.Ordinal),
            "the tile build must answer Enter through the keyboard handler");
        string binding = ProbeBody(source, "private static void BindMissingMarkTile(Actor actor)", "private static void ShowMissingHint(Actor actor)");
        Check(binding.Contains("FocusMissingMark", StringComparison.Ordinal),
            "a marked tile must take keyboard focus on roll-over");
    }

    // 改动54 验收 A：补齐瞬间焦点/动作/提示一起掉。投影数域用边界值实跑，探针逐帧分支用源码守卫钉住。
    private static bool ProbeBranchClearsFocus(string branch) =>
        branch.Contains("missingKeyActions.Remove(actor)", StringComparison.Ordinal)
        && branch.Contains("missingFocusedTile = null", StringComparison.Ordinal);

    internal static void CollectionMissingKey_CompletedTileDropsFocusAndAction()
    {
        foreach (int count in new[] { -2, -1, 0 })
        {
            Check(!NativeUIProjection.CollectionMissingKeyFocusable(count), "a satisfied tile must not take focus: " + count);
            Check(NativeUIProjection.CollectionMissingKeyActionFor(count) == null, "a satisfied tile must name no Enter action: " + count);
            Check(NativeUIProjection.CollectionMissingMarkHint(count) == null, "a satisfied tile must show no hint: " + count);
        }
        foreach (int count in new[] { 1, 2, 7 })
        {
            Check(NativeUIProjection.CollectionMissingKeyFocusable(count), "a gap tile must take focus: " + count);
            Check(NativeUIProjection.CollectionMissingKeyActionFor(count) == NativeUIProjection.CollectionMissingKeyAction,
                "a gap tile must name the shared Enter action: " + count);
            Check(NativeUIProjection.CollectionMissingMarkHint(count) != null, "a gap tile must show the hint: " + count);
        }
        var satisfied = NativeUIProjection.CollectionMissingEntries(new[] { UnownedCard },
            MissingWithOwned(UnownedCard, 2, 2), false).Single();
        Check(!satisfied.Focusable && satisfied.KeyboardAction == null,
            "a completed entry must drop both focus and action");

        Check(ProbeBranchClearsFocus("missingKeyActions.Remove(actor); missingFocusedTile = null;"),
            "the focus guard must accept a branch that clears both");
        Check(!ProbeBranchClearsFocus("missingMarkCopies.Remove(actor);"),
            "the focus guard must reject a branch that keeps the key action");
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the completion guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        string marking = ProbeBody(source, "internal static void MarkMissingCollectionCards()", "private static void BindMissingMarkTile");
        int satisfiedAt = marking.IndexOf("if (missing <= 0)", StringComparison.Ordinal);
        Check(satisfiedAt >= 0, "the per-frame loop must handle a tile whose copies reached zero");
        int continueAt = marking.IndexOf("continue;", satisfiedAt, StringComparison.Ordinal);
        Check(continueAt > satisfiedAt, "the satisfied branch must end before the mark body");
        string branch = marking.Substring(satisfiedAt, continueAt - satisfiedAt);
        Check(ProbeBranchClearsFocus(branch), "completion must drop the key action and the focused tile in the same frame");
        Check(branch.Contains("HideMissingHint(actor)", StringComparison.Ordinal), "completion must hide the hint at once");
        Check(marking.Substring(0, satisfiedAt).Contains("missingKeyActions.Remove(dead)", StringComparison.Ordinal),
            "a destroyed tile must leave the keyboard map");
    }

    // 改动54 验收 B：主键盘与小键盘必须走同一个激活口，守卫自带正反样本，删掉 KeypadEnter 就能被抓到。
    private static bool ProbeKeypadEnterGate(string body) =>
        body.Contains("UnityEngine.KeyCode.Return", StringComparison.Ordinal)
        && body.Contains("UnityEngine.KeyCode.KeypadEnter", StringComparison.Ordinal)
        && body.Contains("GetKeyDown", StringComparison.Ordinal)
        && body.Contains("missingKeyActions.Count > 0", StringComparison.Ordinal)
        && body.Contains("ActivateMissingMarkKeyboard();", StringComparison.Ordinal);

    internal static void CollectionMissingKey_KeypadEnterTakesTheSameActivation()
    {
        Check(NativeUIProjection.CollectionMissingKeyAction == "collection-missing-copies",
            "the shared action key must stay stable: " + NativeUIProjection.CollectionMissingKeyAction);
        Check(ProbeKeypadEnterGate("if (missingKeyActions.Count > 0 && (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Return) || UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.KeypadEnter))) ActivateMissingMarkKeyboard();"),
            "the gate guard must accept both Enter keys");
        Check(!ProbeKeypadEnterGate("if (missingKeyActions.Count > 0 && UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Return)) ActivateMissingMarkKeyboard();"),
            "the gate guard must reject a Return-only implementation");
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the Enter guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        string marking = ProbeBody(source, "internal static void MarkMissingCollectionCards()", "private static void BindMissingMarkTile");
        Check(ProbeKeypadEnterGate(marking), "Return and KeypadEnter must run the same activation through one gate");
    }

    // 改动54 验收 C：连续回车只能重复 arm 同一张首缺卡，不能自选卡、另开路由或叠加点击。
    private static int ProbeCount(string body, string needle)
    {
        int count = 0, from = 0;
        while ((from = body.IndexOf(needle, from, StringComparison.Ordinal)) >= 0) { count++; from += needle.Length; }
        return count;
    }

    internal static void CollectionMissingKey_RepeatedEnterCannotArmAnotherCard()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 0);
        var gate = NativeUIProjection.PickerDeckGateFor(true, 2, false);
        Check(gate == NativeUIProjection.PickerDeckGate.MissingCards, "premise: the deck still misses copies: " + gate);
        string first = NativeUIProjection.PickerCollectionRouteCard(gate, rows);
        Check(first != null, "premise: the route names a first missing card");
        for (int press = 0; press < 3; press++)
            Check(NativeUIProjection.PickerCollectionRouteCard(gate, rows) == first,
                "repeated Enter must re-arm the same first card, never a different one");
        Check(ProbeCount("ClickMissingMark(actor); ClickMissingMark(actor);", "ClickMissingMark(actor);") == 2
            && ProbeCount("ClickMissingMark(actor);", "ClickMissingMark(actor);") == 1,
            "the call-count guard must detect a duplicated click");

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the repeat guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        string keyboard = ProbeBody(source, "private static void ActivateMissingMarkKeyboard()", "#if !SOLOSTONE_RELEASE");
        Check(ProbeCount(keyboard, "ClickMissingMark(actor);") == 1,
            "one Enter must run exactly one click, so a held key cannot stack jumps");
        Check(!keyboard.Contains("pickerEditorCard", StringComparison.Ordinal)
            && !keyboard.Contains("pickerEditorDeadline", StringComparison.Ordinal),
            "the keyboard handler must not arm the editor card itself");
        Check(!keyboard.Contains("OrderBy", StringComparison.Ordinal)
            && !keyboard.Contains("PickerPlayFirstMissingCard", StringComparison.Ordinal)
            && !keyboard.Contains("MissingDeckCards", StringComparison.Ordinal)
            && !keyboard.Contains("foreach", StringComparison.Ordinal)
            && !keyboard.Contains("while", StringComparison.Ordinal),
            "the keyboard handler must not pick its own card or loop over the deck");
        string click = ProbeBody(source, "private static void ClickMissingMark(Actor actor)", "#if !SOLOSTONE_RELEASE");
        Check(click.Contains("copies <= 0", StringComparison.Ordinal),
            "a stale Enter after completion must not jump");
        Check(ProbeCount(click, "pickerEditorCard = card;") == 1,
            "the click arms one pending card even when Enter repeats");
    }

    // 改动54 验收 D：提示显示期间回车仍然路由、并先清提示；悬停焦点用同一克隆标签做可见焦点提示，移出即消失。
    private static string ProbeLine(string body, string marker)
    {
        int start = body.IndexOf(marker, StringComparison.Ordinal);
        Check(start >= 0, marker + " must exist on a bound tile");
        int end = body.IndexOf("\n", start, StringComparison.Ordinal);
        return end < 0 ? body.Substring(start) : body.Substring(start, end - start);
    }

    internal static void CollectionMissingKey_EnterWithHintShownClearsHintAndRoutes()
    {
        foreach (int copies in new[] { -1, 0, 1, 2, 9 })
            Check((NativeUIProjection.CollectionMissingMarkHint(copies) != null)
                    == NativeUIProjection.CollectionMissingKeyFocusable(copies),
                "the hint and the keyboard focus must share one count domain: " + copies);
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the hint/focus guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        string binding = ProbeBody(source, "private static void BindMissingMarkTile(Actor actor)", "private static void ShowMissingHint(Actor actor)");
        string rollover = ProbeLine(binding, "UIEventType.ROLLOVER");
        Check(rollover.Contains("FocusMissingMark(actor)", StringComparison.Ordinal)
            && rollover.Contains("ShowMissingHint(actor)", StringComparison.Ordinal),
            "hover must focus the tile and show the hint as the visible focus indicator");
        string rollout = ProbeLine(binding, "UIEventType.ROLLOUT");
        Check(rollout.Contains("BlurMissingMark(actor)", StringComparison.Ordinal)
            && rollout.Contains("HideMissingHint(actor)", StringComparison.Ordinal),
            "moving out must blur the tile and hide the hint");
        string blur = ProbeBody(source, "private static void BlurMissingMark(Actor actor)", "// 改动54: Enter runs");
        Check(blur.Contains("missingFocusedTile = null", StringComparison.Ordinal),
            "moving out must release keyboard focus, not leave a stale tile armed");
        string focus = ProbeBody(source, "private static void FocusMissingMark(Actor actor)", "private static void BlurMissingMark(Actor actor)");
        Check(focus.Contains("missingKeyActions.ContainsKey(actor)", StringComparison.Ordinal)
            && focus.Contains("missingFocusedTile = actor", StringComparison.Ordinal)
            && focus.Contains("ShowMissingHint(actor)", StringComparison.Ordinal),
            "only a marked tile takes focus, and focus shows through the cloned label");
        string hint = ProbeBody(source, "private static void ShowMissingHint(Actor actor)", "private static void HideMissingHint(Actor actor)");
        Check(hint.Contains("SetColor(hint, new Color(1f, 0.92f, 0.55f))", StringComparison.Ordinal)
            && hint.Contains("SetActive(true)", StringComparison.Ordinal),
            "the focus hint must be visibly coloured on the cloned label");
        string keyboard = ProbeBody(source, "private static void ActivateMissingMarkKeyboard()", "#if !SOLOSTONE_RELEASE");
        Check(!keyboard.Contains("missingHints", StringComparison.Ordinal)
            && !keyboard.Contains("activeSelf", StringComparison.Ordinal),
            "a shown hint must not gate Enter");
        string click = ProbeBody(source, "private static void ClickMissingMark(Actor actor)", "#if !SOLOSTONE_RELEASE");
        int hideAt = click.IndexOf("HideMissingHint(actor)", StringComparison.Ordinal);
        int routeAt = click.IndexOf("PickerCollectionRouteFor", StringComparison.Ordinal);
        Check(hideAt >= 0 && routeAt > hideAt, "Enter while the hint is up must clear the hint before routing");
    }

    // 改动55 A: the missing-copy popup is a keyboard dialog. Its default focus is the acquire button and its Enter
    // action is the one shared key name; the acquire target is the 改动50 route's first missing card, never a second
    // judgment. A startable deck shows no popup, so it has no dialog and no default focus.
    internal static void PickerRefusalDialog_DefaultFocusIsTheAcquireButton()
    {
        WithProfile("refusal-dialog-gated", profile =>
        {
        // 改动85: the dialog's ACQUIRE button is the same decision the popup's payable rows take, so the fixture has to hold
        // dust the save can pay a craft with; the rows are the deck's own missing list, the one PickerRefusalDialogFor asks.
        GiveDust(profile);
        MissingTwoFixture(profile);
        var rows = profile.MissingDeckCards(profile.CustomDeck.Id);
        var gate = NativeUIProjection.PickerDeckGateFor(true, 2, false);
        Check(gate == NativeUIProjection.PickerDeckGate.MissingCards, "premise: the deck misses copies: " + gate);
        NativeUIProjection.PickerRefusalDialog dialog = NativeUIProjection.PickerRefusalDialogFor(gate, rows, profile);
        Check(dialog != null, "the missing-copy popup must be a keyboard dialog");
        Check(dialog.DefaultFocus == NativeUIProjection.PickerRefusalFocusAcquire,
            "the popup must open with focus on the acquire button: " + dialog.DefaultFocus);
        Check(dialog.KeyboardAction == NativeUIProjection.PickerRefusalActionAcquire,
            "Enter must run the acquire action: " + dialog.KeyboardAction);
        Check(NativeUIProjection.PickerCollectionRouteFor(gate) == NativeUIProjection.PickerCollectionRoute.CollectionManager,
            "the acquire action must take the 改动50 collection route");
        Check(NativeUIProjection.PickerCollectionRouteCard(gate, rows) == NativeUIProjection.PickerPlayFirstMissingCard(rows),
            "the acquire target must be the first missing card the refusal lists");
        Check(NativeUIProjection.PickerRefusalDialogFor(NativeUIProjection.PickerDeckGateFor(true, 0, true), rows, profile) == null,
            "a startable deck must have no popup dialog");
        Check(NativeUIProjection.PickerRefusalDialogFor(NativeUIProjection.PickerDeckGate.MissingCards, new List<string>(), profile) == null,
            "a missing-copy gate with no missing row must name no acquire target");
        });
    }

    // 改动85: the popup's ACQUIRE button is the same key name the payable row carries (改动75's "不可合成就不给点击目标"),
    // read from the one list the body's entries come from. A save that cannot pay for a single missing row keeps no
    // acquire button and no Enter action, so the player is never handed a key that does nothing (改动84 made that press
    // a no-op). Once the dust can pay, the dialog comes back on the same gate and the same rows.
    internal static void PickerRefusalDialog_NoPayableRowHasNoAcquireButton()
    {
        WithProfile("refusal-dialog-unpaid", profile =>
        {
            MissingTwoFixture(profile);
            var rows = profile.MissingDeckCards(profile.CustomDeck.Id);
            Check(rows.Count > 0, "premise: the fixture deck misses copies: " + rows.Count);
            Check(profile.DustBalance == 0 && !profile.InfiniteDust, "premise: the save cannot pay for a craft");
            var gate = NativeUIProjection.PickerDeckGateFor(true, 2, false);
            Check(gate == NativeUIProjection.PickerDeckGate.MissingCards, "premise: the deck misses copies: " + gate);
            Check(NativeUIProjection.PickerRefusalCraftEntries(profile, rows).Count == 0,
                "premise: with no dust no missing row is payable");
            Check(NativeUIProjection.PickerRefusalDialogFor(gate, rows, profile) == null,
                "a popup with no payable row must carry no acquire button");
            GiveDust(profile);
            NativeUIProjection.PickerRefusalDialog dialog = NativeUIProjection.PickerRefusalDialogFor(gate, rows, profile);
            Check(dialog != null, "once the dust pays, the acquire button must come back");
            Check(dialog.DefaultFocus == NativeUIProjection.PickerRefusalFocusAcquire,
                "the acquire button must hold the focus: " + dialog.DefaultFocus);
            Check(dialog.KeyboardAction == NativeUIProjection.PickerRefusalActionAcquire,
                "Enter must run the acquire action: " + dialog.KeyboardAction);
        });
        string root = RepoRoot.Find("plugin/NativeUIProjection.cs");
        Check(root != null, "the repository root must be readable for the dialog guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProjection.cs"));
        string bodyFor = ProbeBody(source, "internal static PickerRefusalDialog PickerRefusalDialogFor(",
            "// Escape is the other key the popup owns");
        Check(bodyFor.Contains("PickerRefusalCraftEntries(profile, missing).Count > 0", StringComparison.Ordinal),
            "the dialog must be gated by the same payable rows the popup lists");
        Check(!bodyFor.Contains("PickerPlayFirstMissingCard", StringComparison.Ordinal),
            "the dialog must not take its button from a count of missing rows alone");
    }

    // 改动55 B: Esc closes the popup through the native dialog's own cancel path, and the picker's deck selection stays
    // untouched: the Escape decision names Close only while a refusal is up, and the probe's popup handler answers only
    // CONFIRM, so a cancel can never run the acquire route or assign the selection fields.
    internal static void PickerRefusalDialog_EscapeClosesWithoutChangingSelection()
    {
        Check(NativeUIProjection.PickerRefusalEscapeFor(NativeUIProjection.PickerDeckGate.MissingCards) == NativeUIProjection.PickerRefusalEscape.Close,
            "Esc must close the missing-copy popup");
        Check(NativeUIProjection.PickerRefusalEscapeFor(NativeUIProjection.PickerDeckGate.IllegalDeck) == NativeUIProjection.PickerRefusalEscape.Close,
            "Esc must close the illegal-deck popup");
        Check(NativeUIProjection.PickerRefusalEscapeFor(NativeUIProjection.PickerDeckGate.Start) == NativeUIProjection.PickerRefusalEscape.None,
            "a startable deck shows no popup to close");
        Check(NativeUIProjection.PickerRefusalEscapeFor(NativeUIProjection.PickerDeckGate.NoSelection) == NativeUIProjection.PickerRefusalEscape.None,
            "no selected deck shows no popup to close");

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the keyboard guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        string handler = ProbeBody(source, "private static void ShowPickerStartRefusal(",
            "// Gated while a native presentation owns HUB input");
        Check(handler.Contains("PickerRefusalDialogFor", StringComparison.Ordinal),
            "the popup must read its keyboard fields from the projection");
        Check(handler.Contains("m_keyboardEscIsCancel = true", StringComparison.Ordinal),
            "Esc must close the popup through the native dialog's own cancel path");
        Check(handler.Contains("AlertPopup.Response.CONFIRM", StringComparison.Ordinal),
            "only the acquire answer may run the route; Esc comes back as CANCEL");
        Check(handler.Contains("AcquireMissingCopyForPopup(", StringComparison.Ordinal),
            "the acquire answer must fill one copy through the projection's one craft path");
        Check(!handler.Contains("PickerPlay(", StringComparison.Ordinal),
            "the acquire answer must keep the popup and its deck selection, not leave for the collection route");
        Check(!handler.Contains("PickerPlayFirstMissingCard(", StringComparison.Ordinal)
                && !handler.Contains("OrderBy", StringComparison.Ordinal)
                && !handler.Contains("MissingDeckCards(", StringComparison.Ordinal),
            "the popup must not pick its own first missing card");
        Check(!handler.Contains("selected =", StringComparison.Ordinal)
                && !handler.Contains("lastSelectedId =", StringComparison.Ordinal),
            "closing the popup must leave the picker's deck selection untouched");
    }

    // 改动71 A: one press of the popup's acquire answer fills one copy of the card the popup names first and reads the
    // deck's missing rows again through the one missing list, so only that card's own row loses a copy; every other row
    // keeps its count and the body is rebuilt with the refusal wording the popup opened with. The deck still misses
    // copies, so the popup stays open on the same instance.
    internal static void PickerRefusalAcquire_OnePressDropsOnlyTheNamedRow()
    {
        WithProfile("refusal-acquire-one", profile =>
        {
            GiveDust(profile);
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            List<string> before = profile.MissingDeckCards(draft.Id).ToList();
            string first = NativeUIProjection.PickerPlayFirstMissingCard(before);
            Check(first != null && before.Any(row => RowIdOf(row) == first),
                "premise: the deck misses the card the popup names: " + string.Join(" | ", before));
            const string Message = "This deck is incomplete.";
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message);
            Check(step != null && step.Acquired,
                "the acquire answer must fill one copy: " + (step == null ? "null" : step.CardId));
            Check(step.CardId == first, "it must fill the card the popup names first: " + step.CardId + " vs " + first);
            List<string> after = profile.MissingDeckCards(draft.Id).ToList();
            Check(step.Rows.SequenceEqual(after), "the popup rows must be the deck's missing list read again");
            string beforeRow = before.First(row => RowIdOf(row) == first);
            string afterRow = after.FirstOrDefault(row => RowIdOf(row) == first);
            int was = RowCountOf(beforeRow);
            Check(afterRow == null ? was == 1 : RowCountOf(afterRow) == was - 1,
                "the filled card's own row must lose exactly one copy: " + beforeRow + " -> "
                    + (afterRow ?? "gone"));
            foreach (string row in before.Where(row => RowIdOf(row) != first))
                Check(after.Contains(row), "an untouched row must keep its count: " + row);
            Check(step.Text == NativeUIProjection.PickerRefusalCraftBody(Message, after, profile),
                "the popup body must be rebuilt from the one refusal wording and its row entries");
            Check(step.Text.Split("Missing:").Length - 1 == 1,
                "the rebuilt body must still print the missing list exactly once: " + step.Text);
            Check(!step.Close, "a deck that still misses copies must keep the popup open");
        });
    }

    // 改动71 B: filling the last missing copy leaves no row behind, and that is the only moment the popup closes: the
    // body shrinks back to its refusal sentence and the deck itself has nothing missing, not just the projected list.
    internal static void PickerRefusalAcquire_LastCopyClosesThePopup()
    {
        WithProfile("refusal-acquire-last", profile =>
        {
            GiveDust(profile);
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            const string Message = "This deck is incomplete.";
            NativeUIProjection.PickerRefusalAcquire step = null;
            int guard = 0;
            while (guard++ < 10)
            {
                step = NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message);
                if (step == null || step.Close || !step.Acquired) break;
            }
            Check(step != null && step.Close,
                "the popup must close once the deck misses nothing: "
                    + (step == null ? "null" : string.Join(" | ", step.Rows)));
            Check(step.Rows.Count == 0, "a closing popup has no row left");
            Check(step.Text == Message, "with no missing row the body is the refusal sentence alone");
            Check(profile.MissingDeckCards(draft.Id).Count == 0,
                "the deck itself must be complete, not just the popup copy");
            Check(guard < 10, "the acquire loop must reach a complete deck");
        });
    }

    // 改动71 C: a craft the dust cannot pay is not a filled copy: the row and its count stay, the body is untouched and
    // the popup stays open, so a refused acquire never looks like a completion.
    internal static void PickerRefusalAcquire_UnpaidCraftKeepsTheRow()
    {
        WithProfile("refusal-acquire-unpaid", profile =>
        {
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            List<string> before = profile.MissingDeckCards(draft.Id).ToList();
            const string Message = "This deck is incomplete.";
            Check(!profile.InfiniteDust && profile.DustBalance == 0, "premise: the save has no dust to pay a craft");
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message);
            Check(step != null && !step.Acquired, "a craft the dust cannot pay must not report a filled copy");
            Check(step.Rows.SequenceEqual(before), "a failed craft must leave every row as it was");
            Check(!step.Close, "a failed craft must keep the popup open");
        });
    }

    // 改动72 A: a popup that still has a row left stays open - its close decision is the one recompute, never a second
    // count. 改动71 already pins Close=false for this case; this restates it against the 改动64 focus rule the closing
    // hand-back now shares, so a popup that kept a row can never also spend the return.
    internal static void PickerRefusalClose_OneGapLeftKeepsThePopupOpen()
    {
        WithProfile("refusal-close-one-left", profile =>
        {
            GiveDust(profile);
            var unowned = MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            const string Message = "This deck is incomplete.";
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message);
            Check(step != null && step.Acquired, "premise: the first acquire fills one copy");
            Check(step.Rows.Count == 1 && !step.Close,
                "a deck that still misses a copy must keep the popup open: " + string.Join(" | ", step.Rows));
            Check(step.Close == (step.Rows.Count == 0),
                "the close must stay the one recompute's judgement: rows=" + step.Rows.Count + " close=" + step.Close);
            string remaining = RowIdOf(step.Rows[0]);
            Check(remaining == unowned[0] || remaining == unowned[1],
                "the remaining row must be one of the fixture's cards: " + step.Rows[0]);
            var state = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(state.Rows.Count == 1, "premise: the deck still misses one card: " + string.Join(" | ", state.Rows));
            string first = NativeUIProjection.PickerPlayFirstMissingCard(state.Rows);
            Check(NativeUIProjection.PickerRefusalCloseFocusCardId(state, step.CardId) == first,
                "while a gap is left the focus hand-back follows the 改动64 first-missing rule: "
                    + (NativeUIProjection.PickerRefusalCloseFocusCardId(state, step.CardId) ?? "null"));
        });
    }

    // 改动72 B: filling the last copy closes the popup and hands the keyboard back to the editing surface, on the slot of
    // the card the popup just completed. The target is a projection decision of the same DeckEditorMissingState the
    // 改动64 return reads; the probe arms that one return state, and the completed slot keeps a visible ring even though
    // it no longer misses copies. Both halves are asserted here, and the source guards prove the close path runs them.
    internal static void PickerRefusalClose_HandsTheKeyboardBackToTheCompletedSlot()
    {
        WithProfile("refusal-close-focus", profile =>
        {
            GiveDust(profile);
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            const string Message = "This deck is incomplete.";
            NativeUIProjection.PickerRefusalAcquire step = null;
            int guard = 0;
            while (guard++ < 10)
            {
                step = NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message);
                if (step == null || step.Close || !step.Acquired) break;
            }
            Check(step != null && step.Close && step.Rows.Count == 0, "premise: the popup closes with no row left");
            var state = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(state != null && state.Rows.Count == 0, "premise: the deck misses nothing any more");
            Check(NativeUIProjection.PickerRefusalCloseFocusCardId(state, step.CardId) == step.CardId,
                "the closing popup must hand the keyboard back to the slot it completed: "
                    + (NativeUIProjection.PickerRefusalCloseFocusCardId(state, step.CardId) ?? "null"));
            Check(NativeUIProjection.FocusReturnCardId(state, step.CardId) == null,
                "the 改动64 missing-only rule must stay untouched: a complete deck focuses no missing slot");
            Check(NativeUIProjection.PickerRefusalCloseFocusCardId(state, null) == null
                    && NativeUIProjection.PickerRefusalCloseFocusCardId(state, "  ") == null,
                "a close with no completed card must name no slot");
            Check(NativeUIProjection.PickerRefusalCloseFocusCardId(null, step.CardId) == null,
                "an editor with no measurable state must name no slot");
        });

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the close/focus guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string handler = ProbeBody(source, "private static void ShowPickerStartRefusal(",
            "// Gated while a native presentation owns HUB input");
        // 改动88 gives the answer a second close route (no payable row left), so the order is read from the close
        // branch's own body: it must arm the hand-back before it hides the popup.
        string closeRoute = ProbeBody(handler, "if (step.Close)", "string nextTarget =");
        int armAt = closeRoute.IndexOf("ArmPickerRefusalCloseReturn(deckId, step.CardId)", StringComparison.Ordinal);
        int hideAt = closeRoute.IndexOf("HidePickerRefusal(info)", StringComparison.Ordinal);
        Check(armAt >= 0 && hideAt > armAt,
            "the close must hand the keyboard back before it hides the popup");
        string arm = ProbeBody(source, "private static void ArmPickerRefusalCloseReturn(",
            "private static void HidePickerRefusal(");
        Check(arm.Contains("missingMarkReturnCard = completedCardId", StringComparison.Ordinal)
                && arm.Contains("missingMarkReturnDeckId = deckId", StringComparison.Ordinal),
            "the hand-back must name the completed card and its deck");
        Check(arm.Contains("missingMarkReturnPending = true;", StringComparison.Ordinal)
                && arm.Contains("missingMarkReturnFromPopup = true;", StringComparison.Ordinal),
            "the hand-back must arm the one 改动64 return state and mark its popup origin");
        string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()", "private static void BindMissingMarkTile");
        Check(marking.Contains("NativeUIProjection.PickerRefusalCloseFocusCardId(state, missingMarkReturnCard)", StringComparison.Ordinal),
            "the editor pass must take the popup hand-back from the projection's decision");
        Check(marking.Contains("FocusMissingMark(returnTile);", StringComparison.Ordinal)
                && marking.Contains("FocusMissingMark(returnTile, true);", StringComparison.Ordinal),
            "the popup hand-back must use the slot's own focus ring, and keep the 改动64 missing-slot return intact");
        string focus = ProbeBody(source, "private static void FocusMissingMark(Actor actor, bool returned)",
            "// 改动72: the focus ring for a slot the closing popup just completed");
        Check(focus.Contains("(!returned && !missingKeyActions.ContainsKey(actor))", StringComparison.Ordinal)
                && focus.Contains("ShowReturnedSlotHint(actor)", StringComparison.Ordinal),
            "a returned completed slot must take the ring without gaining a missing action");
        Check(NativeUIProjection.PickerRefusalReturnedHint.Length > 0,
            "the returned slot must carry the projection's own wording");
    }

    // The row helpers read the one missing list's own wording ("cardId ×N"), never a tally of their own.
    // 改动73 A: a missing row whose card the crafting rule accepts and whose dust pays for one copy shows its own
    // "合成" entry in the popup body; the click is the same craft chain the acquire answer already runs (CommitBatch),
    // only aimed at the card the row names, so that card gains one copy and its row is read again on the one list.
    internal static void PickerRefusalCraft_VisibleEntryCraftsThatRow()
    {
        WithProfile("refusal-craft-visible", profile =>
        {
            GiveDust(profile);
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
            Check(entries.Count > 0, "premise: a paid-for craftable row must show an entry: " + string.Join(" | ", rows));
            NativeUIProjection.PickerRefusalCraftEntry entry = entries[0];
            Check(rows.Any(row => RowIdOf(row) == entry.CardId),
                "the entry must stay one of the deck's missing rows: " + entry.CardId);
            Check(entry.Price > 0, "the entry must carry the price the ledger charges: " + entry.Price);
            const string Message = "This deck is incomplete.";
            string body = NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile);
            string entryRow = body.Split('\n').FirstOrDefault(line => line.Contains(entry.CardId + " ", StringComparison.Ordinal)
                && line.Contains(NativeUIProjection.PickerRefusalCraftEntry.Label, StringComparison.Ordinal));
            Check(entryRow != null && entryRow.Contains(NativeUIProjection.PickerRefusalCraftEntry.Label, StringComparison.Ordinal),
                "the popup body must show the row's own craft entry: [" + (entryRow ?? "null") + "] card=[" + entry.CardId
                    + "] label=[" + NativeUIProjection.PickerRefusalCraftEntry.Label + "] body=[" + body + "]");
            int owned = profile.OwnedCount(entry.CardId, 0);
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, entry.CardId);
            Check(step != null && step.Acquired && step.CardId == entry.CardId,
                "the clicked row's entry must craft that card: " + (step == null ? "null" : step.CardId));
            Check(profile.OwnedCount(entry.CardId, 0) == owned + 1,
                "the clicked card must gain exactly one copy");
            Check(!step.Rows.Any(row => RowIdOf(row) == entry.CardId),
                "the completed row must disappear from the popup list: " + string.Join(" | ", step.Rows));
            string after = NativeUIProjection.PickerRefusalCraftBody(Message, step.Rows, profile);
            Check(!after.Contains(entry.CardId, StringComparison.Ordinal),
                "a completed row must not keep its craft entry: " + after);
        });
    }

    // 改动84 A: an acquire with no payable row must never hand the craft to a card the dust cannot buy. The popup body
    // already names the shortfall ("粉尘不足：需 X，现有 Y"), so the answer the click gets back must say the same thing
    // instead of running a craft that fails behind the player's back, and the deck's rows must stand exactly as they were.
    internal static void PickerRefusalAcquire_NoPayableRowNeverCraftsAnUnpayableCard()
    {
        WithProfile("refusal-acquire-no-payable", profile =>
        {
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            List<string> rows = profile.MissingDeckCards(draft.Id).ToList();
            Check(!profile.InfiniteDust && profile.DustBalance == 0, "premise: the save has no dust to pay a craft");
            Check(NativeUIProjection.PickerRefusalCraftEntries(profile, rows).Count == 0,
                "premise: an empty dust balance keeps every row bare");
            const string Message = "This deck is incomplete.";
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message);
            Check(step != null && !step.Acquired && !step.Close,
                "an acquire with no payable row must not craft and must keep the popup open: "
                    + (step == null ? "null" : "acquired=" + step.Acquired + " close=" + step.Close));
            List<string> after = profile.MissingDeckCards(draft.Id).ToList();
            Check(after.SequenceEqual(rows),
                "an acquire with no payable row must leave every row as it was: " + string.Join(" | ", after));
            Check(step.Text == NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile),
                "the refused body must be the popup body for the rows that are left: [" + (step.Text ?? "null") + "]");
            Check(step.Text != null && step.Text.Contains("粉尘不足", StringComparison.Ordinal),
                "the refused body must name the shortfall: [" + (step.Text ?? "null") + "]");
            Check(step.Text != null && Occurrences(step.Text, Message) == 1,
                "the refusal sentence must be printed exactly once: [" + (step.Text ?? "null") + "]");

            string root = RepoRoot.Find("plugin/NativeUIProjection.cs");
            Check(root != null, "the repository root must be readable for the acquire guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProjection.cs"));
            string acquire = ProbeBody(source, "internal static PickerRefusalAcquire AcquireMissingCopyForPopup(",
                "private static IReadOnlyList<string> PickerRefusalRows(");
            Check(!acquire.Contains("PickerPlayFirstMissingCard(before)", StringComparison.Ordinal),
                "the acquire answer must not fall back to crafting a card it never priced: " + acquire);
            Check(acquire.Contains("Text = PickerRefusalCraftBody(message, before, profile)", StringComparison.Ordinal),
                "a refused acquire must answer with the popup body for the rows it read: " + acquire);
        });
    }

    // 改动73 B: the entry appears only where the save can really craft the card. An empty dust balance, and a card the
    // crafting rule refuses outright (Core cards, free cards, grant-only cards), both keep the row bare, and the click
    // target refuses as well instead of crafting something the rules do not allow.
    internal static void PickerRefusalCraft_UnpayableOrIneligibleRowKeepsNoEntry()
    {
        WithProfile("refusal-craft-gated", profile =>
        {
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            Check(!profile.InfiniteDust && profile.DustBalance == 0, "premise: the save has no dust to pay a craft");
            Check(NativeUIProjection.PickerRefusalCraftEntries(profile, rows).Count == 0,
                "an empty dust balance must keep every row bare");
            const string Message = "This deck is incomplete.";
            string body = NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile);
            Check(!body.Contains(NativeUIProjection.PickerRefusalCraftEntry.Label, StringComparison.Ordinal),
                "no row may show a craft entry the dust cannot pay for: " + body);
            string first = RowIdOf(rows[0]);
            Check(NativeUIProjection.PickerRefusalCraftTarget(profile, rows, first) == null,
                "a click on an unpaid row must name no craft target");
            NativeUIProjection.PickerRefusalAcquire refused =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, first);
            Check(refused != null && !refused.Acquired, "an unpaid row's click must not craft anything");
            Check(!refused.Rows.Any(row => RowIdOf(row) == first && RowCountOf(row) != RowCountOf(rows[0])),
                "an unpaid click must leave the row exactly as it was");

            GiveDust(profile);
            Check(NativeUIProjection.PickerRefusalCraftEntryFor(profile, "CORE_EX1_012 ×1") == null,
                "a Core card must show no craft entry even when the dust is there");
            Check(NativeUIProjection.PickerRefusalCraftEntryFor(profile, "EX1_007 ×1") == null,
                "a basic card must show no craft entry even when the dust is there");
            Check(NativeUIProjection.PickerRefusalCraftEntryFor(profile, rows[0]) != null,
                "premise: the same save shows the entry for a craftable card: " + rows[0]);
        });
    }

    // 改动74 A: a click on one row's craft entry is the same in-place recompute the acquire answer already runs, so the
    // crafted row leaves the popup's missing set at once: every other row keeps its count, the body the popup shows is
    // the one refusal wording (one list, one tally) for the rows that are left, and the rows that remain keep their own
    // entries, so the player can craft the next one without the popup ever closing or reopening.
    // 改动89: a keyboard craft on the second of three payable rows leaves the popup open with the first and the third.
    // The crafted row is gone from the list, so 改动83's search for "the row after the crafted one" found nothing and fell
    // back to the first row: the keyboard jumped back to the first row instead of moving on to the third. The answer keeps
    // the crafted row's own payable position, read from the rows the popup opened with, and names the row that now sits
    // there. When the crafted row was the last one the target wraps back to the first, as 改动80/83 already had it.
    internal static void PickerRefusalCraftTarget_AfterCraftContinuesForwardInsteadOfFirst()
    {
        WithProfile("refusal-craft-continues-forward", profile =>
        {
            GiveDust(profile);
            MissingThreeWithFirstTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            const string Message = "This deck is incomplete.";
            List<string> before = profile.MissingDeckCards(draft.Id).ToList();
            Check(before.Count == 3, "premise: the fixture misses three rows: " + string.Join(" | ", before));
            var entriesBefore = NativeUIProjection.PickerRefusalCraftEntries(profile, before);
            Check(entriesBefore.Count == 3,
                "premise: all three rows are payable: " + string.Join(" | ", entriesBefore.Select(entry => entry.CardId)));
            Check(entriesBefore[0].Copies == 2, "premise: the first payable row misses two copies: " + entriesBefore[0].Copies);
            NativeUIProjection.PickerRefusalCraftEntry second = entriesBefore[1];
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, second.CardId);
            Check(step != null && step.Acquired && !step.Close,
                "premise: the crafted row leaves gaps behind and the popup stays open: "
                    + (step == null ? "null" : step.CardId + " / " + step.Close));
            List<string> after = step.Rows.ToList();
            Check(after.Count == 2, "the crafted row must leave the missing list: " + string.Join(" | ", after));
            Check(!after.Any(row => RowIdOf(row) == second.CardId),
                "the crafted row must be gone from the rows the popup reads: " + string.Join(" | ", after));
            Check(step.BeforeRows.SequenceEqual(before),
                "the popup answer must remember the rows it opened with: " + string.Join(" | ", step.BeforeRows));
            var entriesAfter = NativeUIProjection.PickerRefusalCraftEntries(profile, after);
            Check(entriesAfter.Count == 2, "premise: two payable rows are left: " + entriesAfter.Count);
            Check(entriesAfter[0].CardId == entriesBefore[0].CardId, "the two-copy row must stay first after the middle row craft");
            Check(entriesAfter[0].CardId == entriesBefore[0].CardId && entriesAfter[1].CardId == entriesBefore[2].CardId,
                "premise: the rows left are the first and the third: "
                    + string.Join(" | ", entriesAfter.Select(entry => entry.CardId)));
            string next = NativeUIProjection.PickerRefusalCraftTargetAfterCraft(
                profile, step.BeforeRows, step.Rows, step.CardId);
            Check(next == entriesBefore[2].CardId,
                "the craft target must continue forward to the third row: " + (next ?? "null"));
            Check(next != entriesAfter[0].CardId, "the craft target must not fall back to the first row: " + (next ?? "null"));
            string mark = NativeUIProjection.PickerRefusalCraftEntry.PickerRefusalCraftTargetMark;
            string body = NativeUIProjection.PickerRefusalCraftBody(Message, after, profile, next);
            Check(body.Split(mark).Length - 1 == 1, "the rebuilt body must mark exactly one row: " + body);
            string marked = body.Split('\n').FirstOrDefault(row => row.Contains(next, StringComparison.Ordinal));
            Check(marked != null && marked.Contains(mark, StringComparison.Ordinal),
                "the third row must be the one the mark sits on: " + body);
            // 改动83 kept: a row that is still missing after the craft keeps its count and hands the keyboard to the row
            // behind it. The answer reads that from the rows it opened with, so the target is the row after the crafted
            // position, never the first row.
            Check(entriesAfter[0].Copies == 2, "premise: the two-copy row still misses two copies after the middle row craft: " + entriesAfter[0].Copies);
            NativeUIProjection.PickerRefusalAcquire still =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, entriesAfter[0].CardId);
            Check(still != null && still.Acquired && !still.Close,
                "premise: a deck that still misses a copy keeps the popup open");
            Check(still.Rows.Any(row => RowIdOf(row) == entriesAfter[0].CardId),
                "the row crafted once must stay missing with its own count: " + string.Join(" | ", still.Rows));
            Check(NativeUIProjection.PickerRefusalCraftTargetAfterCraft(profile, still.BeforeRows, still.Rows, still.CardId)
                    == entriesAfter[1].CardId,
                "a row that stays missing must hand the keyboard to the row behind it");
            // 改动80/83 kept: the last payable row has nothing behind it, so the target wraps back to the first one.
            NativeUIProjection.PickerRefusalAcquire last =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, entriesAfter[1].CardId);
            Check(last != null && last.Acquired && !last.Close,
                "premise: the last payable row leaves one row behind: " + (last == null ? "null" : last.Close.ToString()));
            Check(NativeUIProjection.PickerRefusalCraftTargetAfterCraft(profile, last.BeforeRows, last.Rows, last.CardId)
                    == entriesAfter[0].CardId,
                "the last payable row must wrap the craft target back to the first one");
            // An answer that remembers nothing (no rows before the craft) keeps 改动83's reading exactly.
            Check(NativeUIProjection.PickerRefusalCraftTargetAfterCraft(profile, Array.Empty<string>(), still.Rows, still.CardId)
                    == NativeUIProjection.PickerRefusalCraftTargetNext(profile, still.Rows, still.CardId),
                "an answer with no rows before the craft must keep the cycle's own target");
            // A craft that cleared the last gap leaves no row and no target at all.
            Check(NativeUIProjection.PickerRefusalCraftTargetAfterCraft(profile, still.BeforeRows, Array.Empty<string>(),
                    still.CardId) == null,
                "a popup with no missing row left has no craft target");
            // The popup's own plane: the Enter answer of ShowPickerStartRefusal moves the target through the rows the
            // answer opened with, not through the rows left behind.
            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the popup keyboard guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
            string handler = ProbeBody(source, "private static void ShowPickerStartRefusal(",
                "// Gated while a native presentation owns HUB input");
            Check(handler.Length > 0, "premise: the picker refusal body is readable");
            int close = handler.IndexOf("if (step.Close) {", StringComparison.Ordinal);
            int nextEnd = handler.IndexOf("pickerRefusalCraftTarget = nextTarget;", StringComparison.Ordinal);
            Check(close >= 0 && nextEnd > close, "premise: the craft answer is readable from the close branch through the target assignment");
            string answer = nextEnd > close ? handler.Substring(close, nextEnd - close) : string.Empty;
            Check(answer.Contains("NativeUIProjection.PickerRefusalCraftTargetAfterCraft(Profile, step.BeforeRows, step.Rows, step.CardId)",
                    StringComparison.Ordinal),
                "the open popup must name its next target from the rows it opened with");
            Check(!answer.Contains("PickerRefusalCraftTargetNext(Profile, step.Rows", StringComparison.Ordinal),
                "the open popup must not fall back to the first row through the plain cycle");
        });
    }

    internal static void PickerRefusalCraft_RowLeavesTheMissingSetAtOnce()
    {
        WithProfile("refusal-craft-row-leaves", profile =>
        {
            GiveDust(profile);
            var unowned = MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            const string Message = "This deck is incomplete.";
            List<string> before = profile.MissingDeckCards(draft.Id).ToList();
            Check(before.Count == 3, "premise: the fixture misses three rows: " + string.Join(" | ", before));
            var entries = NativeUIProjection.PickerRefusalCraftEntries(profile, before);
            Check(entries.Count > 0, "premise: the fixture shows at least one craft entry: " + string.Join(" | ", before));
            NativeUIProjection.PickerRefusalCraftEntry entry = entries[0];
            Check(before.Count(row => RowIdOf(row) == entry.CardId) == 1,
                "premise: the clicked entry names one of the missing rows: " + entry.CardId);
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, entry.CardId);
            Check(step != null && step.Acquired && step.CardId == entry.CardId,
                "the clicked entry must craft its own row: " + (step == null ? "null" : step.CardId));
            Check(step.Rows.SequenceEqual(profile.MissingDeckCards(draft.Id)),
                "the popup rows must be the deck's missing list read again");
            Check(!step.Rows.Any(row => RowIdOf(row) == entry.CardId),
                "the crafted row must leave the missing set at once: " + string.Join(" | ", step.Rows));
            List<string> rest = before.Where(row => RowIdOf(row) != entry.CardId).ToList();
            Check(step.Rows.SequenceEqual(rest),
                "every other row must keep its count: " + string.Join(" | ", step.Rows) + " vs " + string.Join(" | ", rest));
            Check(!step.Close, "a row left still keeps the popup open");
            Check(step.Text == NativeUIProjection.PickerRefusalCraftBody(Message, step.Rows, profile),
                "the rewritten body must be the popup body for exactly the rows it left: " + step.Text);
            Check(step.Text.Split("Missing:").Length - 1 == 1,
                "the rewritten body must print the missing list exactly once: " + step.Text);
            foreach (string row in step.Rows)
                Check(Occurrences(step.Text, RowIdOf(row)) == 1,
                    "a remaining row must appear exactly once in the body: " + row + " in " + step.Text);
            // The body tallies exactly what it prints: several rows end with their total, one row reads as a single
            // sentence; either way the copies it already filled must be gone from the count it shows.
            int left = step.Rows.Sum(RowCountOf);
            Check(left == before.Sum(RowCountOf) - 1,
                "the remaining copies must be one fewer than before the click: " + left);
            if (step.Rows.Count > 1)
                Check(step.Text.EndsWith("\n" + left + " cards missing.", StringComparison.Ordinal),
                    "the body's tally must count the rows it just printed: " + step.Text);
            else
                Check(!step.Text.Contains("cards missing.", StringComparison.Ordinal),
                    "a single remaining row must not keep a tally line: " + step.Text);
            Check(step.Text.Contains(NativeUIProjection.PickerRefusalCraftEntry.Label, StringComparison.Ordinal),
                "a remaining craftable row must keep its own entry after the click: " + step.Text);
        });

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the popup-body guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string handler = ProbeBody(source, "private static void ShowPickerStartRefusal(",
            "// Gated while a native presentation owns HUB input");
        Check(handler.Contains(
                "RefreshPickerRefusal(info, NativeUIProjection.PickerRefusalCraftBody(pickerRefusalMessage, step.Rows, Profile, nextTarget))",
                StringComparison.Ordinal),
            "the in-place popup must show the rebuilt body that marks the next craft target");
        Check(!handler.Contains("PickerRefusalCraftBody(step.Text", StringComparison.Ordinal),
            "the dialog must not compose a second body over one that already holds the missing list");
        Check(handler.Split(new[] { "AcquireMissingCopyForPopup(" }, StringSplitOptions.None).Length - 1 == 1,
            "the dialog must run exactly one acquire path");
        Check(!handler.Contains("CommitBatch", StringComparison.Ordinal)
                && !handler.Contains("MissingDeckCards(", StringComparison.Ordinal),
            "the dialog must not build a second craft chain or a second missing list");
    }

    // 改动74 B: clicking the rows one after the other completes the deck the way the popup always did - each click
    // removes exactly its own row, the body tallies what is left, and the last one closes the popup through the 改动72
    // close, which hands the keyboard back to the slot it completed.
    internal static void PickerRefusalCraft_LastRowClosesThroughThePopupClose()
    {
        WithProfile("refusal-craft-last-row", profile =>
        {
            GiveDust(profile);
            var unowned = MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            const string Message = "This deck is incomplete.";
            IReadOnlyList<string> rows = profile.MissingDeckCards(draft.Id);
            Check(rows.Count == 3, "premise: the deck misses three rows: " + string.Join(" | ", rows));
            string completed = null;
            int clicks = 0;
            while (true)
            {
                Check(clicks++ < 5, "the row clicks must reach a complete deck: " + string.Join(" | ", rows));
                var entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
                Check(entries.Count > 0, "premise: every remaining row can be crafted: " + string.Join(" | ", rows));
                NativeUIProjection.PickerRefusalCraftEntry entry = entries[0];
                NativeUIProjection.PickerRefusalAcquire step =
                    NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, entry.CardId);
                Check(step != null && step.Acquired && step.CardId == entry.CardId,
                    "each click must craft the row it names: " + (step == null ? "null" : step.CardId));
                Check(step.Rows.SequenceEqual(profile.MissingDeckCards(draft.Id)),
                    "each click must read the deck's one missing list again");
                Check(!step.Rows.Any(row => RowIdOf(row) == entry.CardId),
                    "the clicked row must leave the set at once: " + string.Join(" | ", step.Rows));
                List<string> rest = rows.Where(row => RowIdOf(row) != entry.CardId).ToList();
                Check(step.Rows.SequenceEqual(rest), "every other row must keep its count");
                Check(step.Close == (step.Rows.Count == 0),
                    "the close must stay the one recompute's judgement: rows=" + step.Rows.Count + " close=" + step.Close);
                if (step.Close)
                {
                    Check(step.Text == Message, "the closing body must be the refusal sentence alone: " + step.Text);
                    completed = entry.CardId;
                    break;
                }
                int left = step.Rows.Sum(RowCountOf);
                Check(left == rows.Sum(RowCountOf) - 1,
                    "each click must remove exactly one missing copy: " + left);
                if (step.Rows.Count > 1)
                    Check(step.Text.EndsWith("\n" + left + " cards missing.", StringComparison.Ordinal),
                        "an open popup's tally must count the rows it printed: " + step.Text);
                else
                    Check(!step.Text.Contains("cards missing.", StringComparison.Ordinal),
                        "a single remaining row must not keep a tally line: " + step.Text);
                Check(step.Text == NativeUIProjection.PickerRefusalCraftBody(Message, step.Rows, profile),
                    "an open popup's body must be the popup body for its rows: " + step.Text);
                Check(step.Text.Split("Missing:").Length - 1 == 1,
                    "an open popup must print the missing list exactly once: " + step.Text);
                rows = step.Rows;
            }
            Check(clicks == unowned.Length, "one click per missing row must complete the deck: " + clicks);
            Check(unowned.All(id => profile.OwnedCount(id, 0) == 1),
                "the deck must own every card it missed: "
                    + string.Join(" | ", unowned.Select(id => id + "=" + profile.OwnedCount(id, 0))));
            Check(profile.MissingDeckCards(draft.Id).Count == 0, "the deck itself must miss nothing any more");

            var state = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(state != null && state.Rows.Count == 0, "premise: the editor surface measures no gap left");
            Check(NativeUIProjection.PickerRefusalCloseFocusCardId(state, completed) == completed,
                "the last click's close must hand the keyboard back to the slot it completed: "
                    + (NativeUIProjection.PickerRefusalCloseFocusCardId(state, completed) ?? "null"));
        });

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the close-route guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string handler = ProbeBody(source, "private static void ShowPickerStartRefusal(",
            "// Gated while a native presentation owns HUB input");
        Check(handler.Split(new[] { "if (step.Close)" }, StringSplitOptions.None).Length - 1 == 1,
            "the dialog must have exactly one close route");
        // 改动87/88: the answer that finds nothing to craft, and the craft that leaves no payable row behind, close
        // through the same hide path, so the popup never keeps a live ACQUIRE key over a deck with no payable row.
        // Three hide sites: the close route and those two exhausted answers.
        Check(handler.Split(new[] { "HidePickerRefusal(info)" }, StringSplitOptions.None).Length - 1 == 3,
            "the dialog must hide the popup from the close route and the two exhausted acquire answers only");
        Check(handler.Contains("ArmPickerRefusalCloseReturn(deckId, step.CardId)", StringComparison.Ordinal),
            "that close route must arm the 改动72 hand-back for the card it completed");
    }

    private static int Occurrences(string text, string part)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(part)) return 0;
        int count = 0;
        int at = 0;
        while ((at = text.IndexOf(part, at, StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += part.Length;
        }
        return count;
    }
    // 改动74 A: a row-level craft re-reads the one missing list, and the body the click returns is composed from those
    // rows, so the completed row leaves at once, every other row keeps its count, the tally line counts what is left,
    // and the rows that remain keep their own 合成 entries (a body built from the bare refusal dropped them).
    internal static void PickerRefusalCraft_RowCraftLeavesTheListAndKeepsTheTally()
    {
        WithProfile("refusal-craft-row-refresh", profile =>
        {
            GiveDust(profile);
            MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            const string Message = "This deck is incomplete.";
            var rows = profile.MissingDeckCards(draft.Id);
            Check(rows.Count == 3, "premise: the fixture must miss three rows: " + string.Join(" | ", rows));
            var entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
            Check(entries.Count == 3, "premise: all three rows must be craftable and paid for: " + string.Join(" | ", rows));
            var before = rows.ToDictionary(RowIdOf, RowCountOf);
            NativeUIProjection.PickerRefusalCraftEntry entry = entries[0];
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, entry.CardId);
            Check(step != null && step.Acquired && step.CardId == entry.CardId,
                "premise: the clicked row must craft its own card: " + (step == null ? "null" : step.CardId));
            Check(!step.Rows.Any(row => RowIdOf(row) == entry.CardId),
                "the crafted row must leave the popup list at once: " + string.Join(" | ", step.Rows));
            foreach (string row in step.Rows) {
                string id = RowIdOf(row);
                Check(before.ContainsKey(id) && RowCountOf(row) == before[id],
                    "a row the click did not name must keep its count: " + row);
            }
            Check(step.Text.Contains("2 cards missing.", StringComparison.Ordinal),
                "the rewritten body must carry the tally of the rows that remain: " + step.Text);
            Check(step.Text.Split('\n').Any(line => line.Contains(entries[1].CardId + " ", StringComparison.Ordinal)
                    && line.Contains(NativeUIProjection.PickerRefusalCraftEntry.Label, StringComparison.Ordinal)),
                "a row that still misses copies must keep its own craft entry after the click: " + step.Text);
            Check(!step.Text.Contains(entry.CardId + " ", StringComparison.Ordinal),
                "the completed card must not keep a row in the rewritten body: " + step.Text);
            Check(!step.Close, "two rows left must keep the popup open");
        });
    }

    // 改动74 B: clicking the last row's entry closes the popup through 改动72's close path: the answer says Close with
    // no row left, and the card that completed the deck is the slot that takes the keyboard back.
    internal static void PickerRefusalCraft_LastRowClosesAndReturnsFocus()
    {
        WithProfile("refusal-craft-last-row", profile =>
        {
            GiveDust(profile);
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            const string Message = "This deck is incomplete.";
            NativeUIProjection.PickerRefusalAcquire step = null;
            int guard = 0;
            while (guard++ < 10) {
                var rows = profile.MissingDeckCards(draft.Id);
                if (rows.Count == 0) break;
                string card = NativeUIProjection.PickerRefusalCraftTarget(profile, rows);
                Check(card != null, "premise: every remaining row must show a row-level entry: " + string.Join(" | ", rows));
                step = NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, card);
                Check(step != null && step.Acquired && step.CardId == card,
                    "a row-level click must craft the card its row names: " + (step == null ? "null" : step.CardId));
            }
            Check(step != null && step.Close && step.Rows.Count == 0,
                "the last row's click must close the popup with no row left: "
                    + (step == null ? "null" : "close=" + step.Close + " rows=" + step.Rows.Count));
            var state = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(state != null && state.Rows.Count == 0, "premise: the deck misses nothing any more");
            Check(NativeUIProjection.PickerRefusalCloseFocusCardId(state, step.CardId) == step.CardId,
                "the row that completed the deck must be the slot that takes the keyboard back: "
                    + (NativeUIProjection.PickerRefusalCloseFocusCardId(state, step.CardId) ?? "null"));
        });
    }

    // 改动80 A: the popup's keyboard can move the craft target from the first payable row to the next one and round
    // the last back to the first, so a keyboard player is no longer stuck on whichever row the popup lists first. The
    // keys themselves are read from the plugin source, because only the plugin owns the native input.
    internal static void PickerRefusalKeyboard_CanCycleTheCraftTargetRow()
    {
        WithProfile("refusal-craft-cycle", profile =>
        {
            GiveDust(profile);
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
            Check(entries.Count >= 2, "premise: two payable craft rows");
            Check(NativeUIProjection.PickerRefusalCraftTargetNext(profile, rows, entries[0].CardId) == entries[1].CardId,
                "the next key must advance to the second payable row");
            Check(NativeUIProjection.PickerRefusalCraftTargetNext(profile, rows, entries[entries.Count - 1].CardId)
                    == entries[0].CardId,
                "the cycle must wrap to the first payable row");
            Check(NativeUIProjection.PickerRefusalCraftTargetNext(profile, rows, null) == entries[0].CardId,
                "no selection must start at the first payable row");
            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the popup keyboard guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
            string keyboard = ProbeBody(source, "private static void PickerRefusalKeyboard()",
                "public static void Update(bool bridgeReady)");
            Check(keyboard.Contains("KeyCode.Tab", StringComparison.Ordinal),
                "the popup keyboard must move to another missing row");
            Check(keyboard.Contains("PickerRefusalCraftTargetCycle()", StringComparison.Ordinal),
                "the cycle key must run the row-cycle handler");
            string acquire = ProbeBody(source, "private static void ShowPickerStartRefusal(",
                "private static AlertPopup OpenPickerRefusal(");
            Check(acquire.Contains(
                    "AcquireMissingCopyForPopup(Profile, deckId, popupMessage, pickerRefusalCraftTarget)",
                    StringComparison.Ordinal),
                "the ACQUIRE answer must craft the selected row, not always the first one");
        });
    }

    // 改动80-fix A / 改动90: the Tab cycle rewrites the popup from the stable headline the popup opened with, never from
    // the body already printed. Reading that body back printed the missing list once more on every Tab, so the guard also
    // holds the pure builder: one rebuild from the stable message names it once, a second one would name it twice.
    internal static void PickerRefusalKeyboard_CycleRebuildsBodyFromRawMessage()
    {
        WithProfile("refusal-craft-raw", profile =>
        {
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            Check(rows.Count >= 2, "premise: the fixture misses at least two cards: " + rows.Count);
            const string Message = "This deck is incomplete.";
            string once = NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile);
            string twice = NativeUIProjection.PickerRefusalCraftBody(once, rows, profile);
            Check(!string.Equals(twice, once, StringComparison.Ordinal)
                    && twice.Split(new[] { " Missing: " }, StringSplitOptions.None).Length > 2,
                "premise: re-decorating the printed body duplicates the list");
            Check(once.Split(new[] { " Missing: " }, StringSplitOptions.None).Length == 2,
                "one rebuild from the raw message must print the message only once");
            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the popup cycle guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
            string cycle = ProbeBody(source, "private static void PickerRefusalCraftTargetCycle()",
                "public static void Update(bool bridgeReady)");
            Check(!cycle.Contains("pickerRefusalInfo.m_text", StringComparison.Ordinal),
                "the cycle must never feed the decorated body back as the raw message");
            Check(cycle.Contains("PickerRefusalCraftBody(pickerRefusalMessage, rows, Profile, pickerRefusalCraftTarget)", StringComparison.Ordinal),
                "the cycle must rebuild the body from the original refusal text and the current craft target");
            string show = ProbeBody(source, "private static void ShowPickerStartRefusal(",
                "private static AlertPopup OpenPickerRefusal(");
            Check(show.Contains("pickerRefusalMessage = popupMessage;", StringComparison.Ordinal),
                "the stable headline must be stored when the popup opens, not the raw refusal");
            Check(show.Contains("m_text = body", StringComparison.Ordinal),
                "premise: the popup text is the decorated body");
        });
    }

    // 改动81 A: the popup body marks the row the Enter key would craft. Without the mark the player cannot tell which
    // payable row the keyboard is on; the mark rides on the row entry the body already prints, so the message, the rows
    // and the closing tally keep coming from the one builder and the count never moves.
    internal static void PickerRefusalCraftTarget_IsVisibleInTheRebuiltBody()
    {
        WithProfile("refusal-craft-target-mark", profile =>
        {
            GiveDust(profile);
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
            Check(entries.Count >= 2, "premise: two payable craft rows: " + entries.Count);
            const string Message = "This deck is incomplete.";
            string mark = NativeUIProjection.PickerRefusalCraftEntry.PickerRefusalCraftTargetMark;
            Check(!string.IsNullOrEmpty(mark), "premise: the target mark has a glyph");
            string plain = NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile);
            Check(!plain.Contains(mark, StringComparison.Ordinal),
                "a body with no craft target must not mark any row: " + plain);
            string first = NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile, entries[0].CardId);
            string second = NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile, entries[1].CardId);
            Check(first.Split(mark).Length - 1 == 1, "the first target must mark exactly one row: " + first);
            Check(second.Split(mark).Length - 1 == 1, "the second target must mark exactly one row: " + second);
            Check(!string.Equals(first, second, StringComparison.Ordinal),
                "two different targets must print two different bodies");
            string[] firstLines = first.Split('\n');
            string[] secondLines = second.Split('\n');
            string markedFirst = firstLines.FirstOrDefault(row => row.Contains(entries[0].CardId, StringComparison.Ordinal));
            Check(markedFirst != null, "premise: the body lists the first payable row " + entries[0].CardId + ": " + first);
            Check(markedFirst != null && markedFirst.Contains(mark, StringComparison.Ordinal),
                "the first target's own row must carry the mark: " + first);
            string unmarkedOther = firstLines.FirstOrDefault(row => row.Contains(entries[1].CardId, StringComparison.Ordinal));
            Check(unmarkedOther != null, "premise: the body lists the second payable row " + entries[1].CardId + ": " + first);
            Check(unmarkedOther != null && !unmarkedOther.Contains(mark, StringComparison.Ordinal),
                "a payable row that is not the target must carry no mark: " + first);
            string markedSecond = secondLines.FirstOrDefault(row => row.Contains(entries[1].CardId, StringComparison.Ordinal));
            Check(markedSecond != null && markedSecond.Contains(mark, StringComparison.Ordinal),
                "the second target's own row must carry the mark: " + second);
            foreach (string body in new[] { plain, first, second })
                Check(body.Split(new[] { Message }, StringSplitOptions.None).Length - 1 == 1,
                    "the message must be printed exactly once: " + body);
            static string Tally(string body) => body.Split('\n').Last();
            Check(Tally(plain).EndsWith(" cards missing.", StringComparison.Ordinal),
                "premise: the body ends with its tally: " + Tally(plain));
            Check(Tally(plain) == Tally(first) && Tally(plain) == Tally(second),
                "the mark must not disturb the closing tally: " + Tally(plain) + " / " + Tally(first));
            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the craft-target guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
            string cycle = ProbeBody(source, "private static void PickerRefusalCraftTargetCycle()",
                "public static void Update(bool bridgeReady)");
            Check(cycle.Contains(
                    "PickerRefusalCraftBody(pickerRefusalMessage, rows, Profile, pickerRefusalCraftTarget)",
                    StringComparison.Ordinal),
                "the cycle must rebuild the body with the row it just moved the target to");
        });
    }

    // 改动82 A: the popup is already open on the row the Enter key would craft. The 改动81 mark only appeared after the
    // first Tab, so a player who presses Enter straight away saw no mark at all. The body the popup opens with now
    // carries the same default target the acquire path already uses, so the mark names the row Enter crafts, the
    // unparameterised acquire still takes that first row, and the Tab cycle still starts from the first row.
    internal static void PickerRefusalCraftTarget_OpeningBodyMarksTheDefaultEnterRow()
    {
        WithProfile("refusal-craft-opening-mark", profile =>
        {
            GiveDust(profile);
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
            Check(entries.Count >= 2, "premise: two payable craft rows: " + entries.Count);
            const string Message = "This deck is incomplete.";
            string mark = NativeUIProjection.PickerRefusalCraftEntry.PickerRefusalCraftTargetMark;
            Check(!string.IsNullOrEmpty(mark), "premise: the target mark has a glyph");
            string opening = NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile,
                NativeUIProjection.PickerRefusalCraftTarget(profile, rows));
            Check(opening.Split(mark).Length - 1 == 1, "the opened body must mark exactly one row: " + opening);
            string[] lines = opening.Split('\n');
            string marked = lines.FirstOrDefault(row => row.Contains(entries[0].CardId, StringComparison.Ordinal));
            Check(marked != null && marked.Contains(mark, StringComparison.Ordinal),
                "the opened body must mark the first payable row " + entries[0].CardId + ": " + opening);
            string other = lines.FirstOrDefault(row => row.Contains(entries[1].CardId, StringComparison.Ordinal));
            Check(other != null && !other.Contains(mark, StringComparison.Ordinal),
                "the second payable row must carry no mark when the popup opens: " + opening);
            Check(opening.Split(new[] { Message }, StringSplitOptions.None).Length - 1 == 1,
                "the opened body must print the message exactly once: " + opening);
            string plain = NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile);
            Check(opening.Split('\n').Last() == plain.Split('\n').Last(),
                "the mark must not disturb the closing tally: " + opening);
            Check(NativeUIProjection.PickerRefusalCraftTargetNext(profile, rows, null) == entries[0].CardId,
                "the first Tab must start from the first payable row");
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message);
            Check(step != null && step.Acquired, "premise: the default Enter crafts a copy");
            Check(step != null && step.CardId == entries[0].CardId,
                "the marked row must be the row the default Enter crafts: " + (step == null ? "null" : step.CardId)
                + " / " + entries[0].CardId);
            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the opening-mark guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
            string show = ProbeBody(source, "private static void ShowPickerStartRefusal(",
                "// Gated while a native presentation owns HUB input");
            Check(show.Length > 0, "premise: the picker refusal body is readable");
            // 改动90: the body is built from the stable headline, so a craft's recompute never keeps the old count.
            Check(show.Contains("PickerRefusalCraftBody(popupMessage, missing, Profile,", StringComparison.Ordinal),
                "the popup must open with the decorated body that carries the target");
            Check(show.Contains("PickerRefusalCraftTarget(Profile, missing)", StringComparison.Ordinal),
                "the popup must open on the same default target the acquire path uses");
            Check(show.Contains("pickerRefusalCraftTarget = null;", StringComparison.Ordinal),
                "the Tab cycle must still start from the first row");
        });
    }

    // 改动83 A: pressing Enter on a row that still leaves gaps keeps the popup open, and it must stay keyboard-driven: the
    // next press lands on the next payable row instead of the same lifted one, the body marks that row, and the raw
    // refusal wording is still printed once. The keys are read from the plugin source, because only the plugin owns the
    // native input.
    internal static void PickerRefusalKeyboard_CraftKeepsKeyboardArmedAndMarksNextTarget()
    {
        WithProfile("refusal-craft-keeps-armed", profile =>
        {
            GiveDust(profile);
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
            Check(entries.Count >= 2, "premise: two payable craft rows: " + entries.Count);
            const string Message = "This deck is incomplete.";
            NativeUIProjection.PickerRefusalAcquire first =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, entries[1].CardId);
            Check(first != null && first.Acquired && !first.Close,
                "premise: the crafted row leaves gaps behind and the popup stays open: "
                    + (first == null ? "null" : first.CardId + " / " + first.Close));
            List<string> after = profile.MissingDeckCards(draft.Id).ToList();
            var afterEntries = NativeUIProjection.PickerRefusalCraftEntries(profile, after);
            Check(afterEntries.Count >= 1, "premise: a payable row is left for the next press: " + afterEntries.Count);
            string expected = NativeUIProjection.PickerRefusalCraftTargetNext(profile, after, first.CardId);
            Check(expected != null && afterEntries.Any(entry => entry.CardId == expected),
                "the next press must land on a payable row the popup still lists: " + (expected ?? "null"));
            string mark = NativeUIProjection.PickerRefusalCraftEntry.PickerRefusalCraftTargetMark;
            string body = NativeUIProjection.PickerRefusalCraftBody(Message, after, profile, expected);
            Check(body.Split(mark).Length - 1 == 1, "the rebuilt body must mark exactly one row: " + body);
            string marked = body.Split('\n').FirstOrDefault(row => row.Contains(expected, StringComparison.Ordinal));
            Check(marked != null && marked.Contains(mark, StringComparison.Ordinal),
                "the next target's own row must carry the mark: " + body);
            Check(body.Split(new[] { Message }, StringSplitOptions.None).Length - 1 == 1,
                "the rebuilt body must print the refusal wording exactly once: " + body);
            // 改动88: with one payable row left, the marked row is also the row NativeUIProjection.PickerRefusalCraftBody
            // marks from the raw message, so the two readings are compared without the mark itself.
            Check(body.Split('\n').Last().Replace(mark, "") == NativeUIProjection.PickerRefusalCraftBody(Message, after, profile)
                    .Split('\n').Last().Replace(mark, ""),
                "the mark must not disturb the closing tally: " + body.Split('\n').Last());
            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the popup keyboard guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
            string show = ProbeBody(source, "private static void ShowPickerStartRefusal(",
                "// Gated while a native presentation owns HUB input");
            Check(show.Length > 0, "premise: the picker refusal body is readable");
            Check(show.Contains(
                    "string nextTarget = NativeUIProjection.PickerRefusalCraftTargetAfterCraft(Profile, step.BeforeRows, step.Rows, step.CardId)",
                    StringComparison.Ordinal),
                "the open popup must move the craft target on to the next payable row after a craft");
            Check(show.Contains("pickerRefusalCraftTarget = nextTarget;", StringComparison.Ordinal),
                "the popup keyboard must stay armed on that next row");
            Check(show.Contains("pickerRefusalInfo = info;", StringComparison.Ordinal),
                "the popup instance must stay the one the keyboard answers");
            string keyboard = ProbeBody(source, "private static void PickerRefusalKeyboard()",
                "public static void Update(bool bridgeReady)");
            int enter = keyboard.IndexOf("KeyCode.Return", StringComparison.Ordinal);
            int press = keyboard.IndexOf("AlertPress.Invoke", StringComparison.Ordinal);
            Check(enter >= 0 && press > enter, "premise: the Enter branch presses the popup's own button");
            Check(enter >= 0 && press > enter
                    && !keyboard.Substring(enter, press - enter).Contains("pickerRefusalInfo = null", StringComparison.Ordinal),
                "the Enter answer must not disarm the keyboard before the popup answers");
        });
    }

    // 改动87: the acquire answer is a real key only while a payable row is left. Once the player crafts the last row
    // the dust can pay for, the balance reaches zero, the body still names the shortfall (改动86) and the popup would
    // keep its ACQUIRE button and its Enter answer, both of which now do nothing (改动84). The answer closes the popup
    // through the one path that clears pickerRefusalInfo, so no live key stays armed on a popup with no payable row. A
    // second press can never craft a copy the dust cannot pay for; the popup goes, the rows do not move.
    internal static void PickerRefusalAcquire_ExhaustedPayableRowsLeaveNoLiveAcquireKey()
    {
        WithProfile("refusal-exhausted-rows", profile =>
        {
            GiveDust(profile);
            // 改动87 premise: one card, two copies missing, and dust for one copy only. Two different cards would leave
            // the dust still paying for the second one whenever its price is no higher than the first's. A deck holds one
            // copy of a card per slot, so the fixture puts the unowned card in the first slot, a card the profile owns in
            // the second, and adds a second copy of the unowned card through the editor.
            string[] unowned = MissingTwoFixture(profile);
            var cards = LocalDecks.Get("mage").CardIds.ToArray();
            // #87 keys the copy limit by reprint group, so the owned slot keeps a card already in this deck instead of
            // pulling in a Core reprint of one, which would make three copies of a single group.
            string owned = cards[2];
            Check(profile.OwnedCards.Any(row => row.Id == owned), "premise: the fixture keeps a mage card the profile owns");
            cards[0] = unowned[0];
            cards[1] = unowned[0];
            cards[2] = owned;
            profile.SaveDeck("Exhausted payable rows", "HERO_08", cards.ToList());
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            Check(rows.Count == 1 && RowCountOf(rows[0]) == 2,
                "premise: the deck misses two copies of one card: " + string.Join(" | ", rows));
            var entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
            Check(entries.Count >= 1, "premise: the fixture has a payable row to spend: " + entries.Count);
            int price = entries[0].Price;
            Check(price > 0, "premise: a craft costs dust: " + price);
            profile.CommitChange(next => { next.DustBalance = price; return true; });
            rows = profile.MissingDeckCards(draft.Id);
            entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
            Check(entries.Count == 1, "premise: exactly one craft the dust still pays for: " + entries.Count);
            string first = entries[0].CardId;
            Check(profile.DustBalance == price, "premise: the balance pays for one craft only: " + profile.DustBalance);
            const string Message = "This deck is incomplete.";
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, first);
            Check(step != null && step.Acquired,
                "premise: the last payable row crafts a copy: " + (step == null ? "null" : step.CardId));
            Check(step != null && !step.Close && step.Rows.Count > 0,
                "premise: the deck still misses copies and the popup stays open: "
                    + (step == null ? "null" : "close=" + step.Close + " rows=" + step.Rows.Count));
            List<string> after = profile.MissingDeckCards(draft.Id).ToList();
            Check(NativeUIProjection.PickerRefusalCraftEntries(profile, after).Count == 0,
                "premise: the craft spent the last payable row");
            int rowCount = after.Count;
            NativeUIProjection.PickerRefusalAcquire again =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, first);
            Check(again != null && !again.Acquired,
                "a key with no payable row left must not craft anything: "
                    + (again == null ? "null" : "acquired=" + again.Acquired));
            Check(again != null && again.Rows.SequenceEqual(after),
                "the refused press must leave the rows exactly as the last craft left them");
            Check(profile.MissingDeckCards(draft.Id).Count == rowCount,
                "the refused press must not quietly craft a copy");

            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the popup answer guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
            string show = ProbeBody(source, "private static void ShowPickerStartRefusal(",
                "private static AlertPopup OpenPickerRefusal(");
            string unpaid = ProbeBody(show, "if (step == null || !step.Acquired)", "if (step.Close)");
            Check(unpaid.Contains("HidePickerRefusal(info)", StringComparison.Ordinal),
                "a press with no payable row left must close the popup through the one hide path");
            Check(!show.Contains("if (step == null || !step.Acquired) return;", StringComparison.Ordinal),
                "the answer must not return with the popup and its keys still armed");
        });
    }

    // 改动88: the craft that spends the last payable row leaves the popup with nothing to press. 改动87 closed it only
    // on the next Enter or ACQUIRE, so the button still promised a craft the dust no longer pays for, against the 改动85/86
    // rule that a popup with no payable row offers no ACQUIRE. The answer now re-asks the projection for the dialog on the
    // rows the craft left; a null dialog (no payable row left) hands the keyboard back and closes at once.
    internal static void PickerRefusalCraft_ExhaustedPayableRowsCloseImmediatelyAndHandBackFocus()
    {
        WithProfile("refusal-exhausted-rows-close", profile =>
        {
            GiveDust(profile);
            // Same fixture as 改动87: one card, two copies missing, dust for one copy only. The unowned card fills the
            // first slot and is added a second time through the editor; the second slot holds a card the profile owns.
            string[] unowned = MissingTwoFixture(profile);
            var cards = LocalDecks.Get("mage").CardIds.ToArray();
            // #87 keys the copy limit by reprint group: keep an owned card already in this deck, not a Core reprint of one.
            string owned = cards[2];
            Check(profile.OwnedCards.Any(row => row.Id == owned), "premise: the fixture keeps a mage card the profile owns");
            cards[0] = unowned[0];
            cards[1] = unowned[0];
            cards[2] = owned;
            profile.SaveDeck("Exhausted payable rows close", "HERO_08", cards.ToList());
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            Check(rows.Count == 1 && RowCountOf(rows[0]) == 2,
                "premise: the deck misses two copies of one card: " + string.Join(" | ", rows));
            var entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
            Check(entries.Count >= 1, "premise: the fixture has a payable row to spend: " + entries.Count);
            int price = entries[0].Price;
            Check(price > 0, "premise: a craft costs dust: " + price);
            profile.CommitChange(next => { next.DustBalance = price; return true; });
            rows = profile.MissingDeckCards(draft.Id);
            entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
            Check(entries.Count == 1, "premise: exactly one craft the dust still pays for: " + entries.Count);
            string first = entries[0].CardId;
            Check(profile.DustBalance == price, "premise: the balance pays for one craft only: " + profile.DustBalance);
            Check(NativeUIProjection.PickerRefusalDialogFor(NativeUIProjection.PickerDeckGateFor(profile, true, draft),
                    rows, profile) != null,
                "premise: the popup opens with an ACQUIRE button while a payable row is left");
            const string Message = "This deck is incomplete.";
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, first);
            Check(step != null && step.Acquired, "premise: the last payable row crafts a copy");
            Check(step != null && !step.Close, "premise: the deck still misses a copy, so no close-by-completion");
            Check(step != null && step.Rows.Count == 1,
                "premise: the rows the craft left carry the one copy left: " + (step == null ? "null" : step.Rows.Count));
            Check(NativeUIProjection.PickerRefusalCraftEntries(profile, step.Rows).Count == 0,
                "premise: the craft spent the last payable row");
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(NativeUIProjection.PickerRefusalDialogFor(gate, step.Rows, profile) == null,
                "a popup rebuilt from the leftover rows must have no ACQUIRE button");

            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the popup answer guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
            string show = ProbeBody(source, "private static void ShowPickerStartRefusal(",
                "private static AlertPopup OpenPickerRefusal(");
            string settled = ProbeBody(show, "if (step.Close)", "string nextTarget =");
            Check(settled.Length > 0, "premise: the acquire answer body is readable");
            Check(settled.Contains("PickerRefusalDialogFor(gate, step.Rows, Profile)", StringComparison.Ordinal),
                "the answer must re-ask the projection which dialog the leftover rows still give");
            Check(settled.Contains("ArmPickerRefusalCloseReturn(deckId, step.CardId)", StringComparison.Ordinal),
                "an exhausted answer must hand the keyboard back through the one close return");
            Check(settled.Contains("HidePickerRefusal(info)", StringComparison.Ordinal),
                "an exhausted answer must close the popup through the one hide path");
            Check(!settled.Contains("pickerRefusalInfo = info;", StringComparison.Ordinal),
                "an exhausted answer must not leave the popup's keys armed");
        });
    }

    // 改动88 red phase: the add at b85342e and the guard body landed in one commit, so the revert that proves the guard
    // can fail is kept as its own test. It slices the source between the close branch and the target advance - the only
    // place the exhausted answer can live - and requires the recomputed dialog, the hand-back and the hide there. With
    // the 改动87 source that span is empty, so the guard fails.
    internal static void PickerRefusalCraft_ExhaustedPayableRowsCloseImmediatelyRedPhase()
    {
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the red-phase guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string show = ProbeBody(source, "private static void ShowPickerStartRefusal(",
            "private static AlertPopup OpenPickerRefusal(");
        string settled = ProbeBody(show, "if (step.Close)", "string nextTarget =");
        Check(settled.Contains("PickerRefusalDialogFor(gate, step.Rows, Profile)", StringComparison.Ordinal),
            "red phase: the exhausted branch re-asks the projection for the dialog");
        Check(settled.Contains("HidePickerRefusal(info)", StringComparison.Ordinal),
            "red phase: the exhausted branch closes the popup it cannot serve");
        Check(!show.Contains("if (step == null || !step.Acquired) return;", StringComparison.Ordinal),
            "red phase: the answer never returns with the popup and its keys still armed");
    }

    private static string RowIdOf(string row)
    {
        int space = row.LastIndexOf(' ');
        return space < 0 ? row : row.Substring(0, space);
    }
    private static int RowCountOf(string row)
    {
        int space = row.LastIndexOf(' ');
        if (space < 0) return 1;
        string count = row.Substring(space + 1).TrimStart('×');
        int parsed;
        Check(int.TryParse(count, out parsed), "a missing row must end with its copy count: " + row);
        return parsed;
    }
    private static void GiveDust(LocalProfile profile) =>
        profile.CommitChange(next => { next.DustBalance = 100000; return true; });

    // 改动56 A: a deck that misses copies is refused with its own wording: the total number of missing copies and the
    // card the acquire entry jumps to (the lowest card id, the same first row PickerPlayFirstMissingCard reads), so the
    // popup and the entry can never name different cards and the reason reads as "missing", not as a format problem.
    internal static void PickerStartRefusal_MissingCopiesNamesTheCountAndFirstCard()
    {
        var rows = new List<string> { "EX1_287 ×1", "AT_004 ×2" };
        var gate = NativeUIProjection.PickerDeckGateFor(true, 3, false);
        Check(gate == NativeUIProjection.PickerDeckGate.MissingCards, "three missing copies must be MissingCards: " + gate);

        string refusal = NativeUIProjection.PickerStartRefusal(gate, "Deck", rows);
        Check(refusal != null && refusal.Contains('缺'),
            "a deck that misses copies must say so with the repository's missing wording: " + (refusal ?? "null"));
        Check(refusal == "缺 3 张：AT_004",
            "the refusal must tally every missing copy and name the first card in id order: " + (refusal ?? "null"));
        Check(refusal != null && refusal.Contains("AT_004"),
            "the refusal must name the first missing card by card id: " + (refusal ?? "null"));
        Check(refusal != null && !refusal.Contains("此格式不允许"),
            "a missing copy is not a format refusal: " + (refusal ?? "null"));
        // The same first row the acquire entry opens, so the popup and the entry agree.
        Check(NativeUIProjection.PickerCollectionRouteCard(gate, rows) == "AT_004",
            "the refusal must name the card the acquire entry opens");
    }

    // 改动56 B: a card the current format does not admit cannot be acquired, so its refusal must say the format
    // refuses it and must not read as a missing copy. BE_000 is a manifest Inactive card: outside the Standard sets and
    // outside the Wild channel, so no format admits it. The predicate is the one LocalShop.ValidateDeck rejects with
    // "Invalid Standard recipe deck", and a Wild deck is never refused for its format.
    internal static void PickerStartRefusal_FormatRefusedCardSaysFormatNotMissing()
    {
        const string inactive = "BE_000";
        Check(!LocalShop.IsStandardCard(SabberStoneCore.Model.Cards.FromId(inactive)),
            "the fixture card must be outside the Standard sets: " + inactive);
        Check(!LocalProfile.IsWildAdmittedCard(inactive),
            "the fixture card must be outside the Wild channel too: " + inactive);

        var cards = new List<string> { OwnedCard, inactive };
        var gate = NativeUIProjection.PickerDeckGateFor(true, 0, false);
        Check(gate == NativeUIProjection.PickerDeckGate.IllegalDeck,
            "a complete deck the format refuses must be IllegalDeck: " + gate);

        string refusal = NativeUIProjection.PickerStartRefusal(gate, "Deck", null, cards, false);
        Check(refusal != null && refusal.Contains("此格式不允许"),
            "a card the format refuses must say the format refuses it: " + (refusal ?? "null"));
        Check(refusal != null && refusal.Contains(inactive),
            "the refusal must name the card the format refuses: " + (refusal ?? "null"));
        Check(refusal != null && !refusal.Contains('缺'),
            "a format refusal must never read as a missing copy: " + (refusal ?? "null"));

        // A Wild deck admits Standard and Past cards, so it has no format refusal to name; the illegal-deck wording stays.
        Check(NativeUIProjection.PickerStartRefusal(gate, "Deck", null, cards, true)
                == NativeUIProjection.PickerIllegalDeckRefusal("Deck"),
            "a Wild deck's illegal deck must keep the repository's illegal-deck wording");
        Check(NativeUIProjection.PickerStartRefusal(gate, "Deck", null, null, false)
                == NativeUIProjection.PickerIllegalDeckRefusal("Deck"),
            "a deck with no readable cards must keep the repository's illegal-deck wording");
        Check(NativeUIProjection.PickerStartRefusal(gate, "Deck", new List<string>(), cards, false) == "此格式不允许 " + inactive,
            "an empty missing list must not turn a format refusal into a missing one");
    }

    // 改动57 A: completing the missing card in the same session drops its mark and hands the start back.
    // The page mark and the picker gate are both read from the profile as it is now, so neither a restart nor a
    // re-save of the deck is needed once the card is owned.
    internal static void CollectionMissingMark_CompletingTheCardRefreshesTheSameSession()
    {
        WithProfile("completion-refresh", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds;
            cards[0] = PastCard;
            cards[1] = UnownedCard;
            profile.SaveDeck("Completion refresh", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;

            // ① before: the deck misses the card, the page marks it, and the start stays refused.
            var beforeRows = profile.MissingDeckCards(draft.Id);
            Check(beforeRows.Count == 1 && beforeRows[0] == UnownedCard + " ×1",
                "premise: the deck misses exactly the one unowned card: " + string.Join(" | ", beforeRows));
            var before = NativeUIProjection.CollectionMissingEntries(new[] { UnownedCard }, beforeRows, true).Single();
            Check(before.Missing, "the page must mark the missing card before it is completed");
            Check(NativeUIProjection.CollectionMissingMarkText(before.MissingCopies) == "缺 1 份",
                "the page mark must name the one missing copy: " + NativeUIProjection.CollectionMissingMarkText(before.MissingCopies));
            var beforeGate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(beforeGate == NativeUIProjection.PickerDeckGate.MissingCards,
                "the gate must refuse the deck for the missing card: " + beforeGate);
            Check(!NativeUIProjection.PickerPlayEnabled(beforeGate), "a missing card must keep the start disabled");
            Check(NativeUIProjection.PickerCollectionRouteFor(beforeGate) == NativeUIProjection.PickerCollectionRoute.CollectionManager,
                "a missing card must route the entry to the collection");

            // ② complete it in the same session, the way the collection does: one ledger commit on the same profile.
            bool committed = profile.CommitChange(next =>
            {
                var row = next.Collection.SingleOrDefault(card => card.Id == UnownedCard && card.Premium == 0);
                if (row == null) next.Collection.Add(new LocalCardCount { Id = UnownedCard, Count = 1, Acquired = 1 });
                else { row.Count = checked(row.Count + 1); row.Acquired = checked(row.Acquired + 1); }
                return true;
            });
            Check(committed, "the fixture must complete the card on the same profile");
            Check(profile.OwnedCount(UnownedCard) == 1, "the same profile must own the completed card: " + profile.OwnedCount(UnownedCard));

            var afterRows = profile.MissingDeckCards(draft.Id);
            Check(afterRows.Count == 0, "the completed deck must miss no card: " + string.Join(" | ", afterRows));
            var after = NativeUIProjection.CollectionMissingEntries(new[] { UnownedCard }, afterRows, true).Single();
            Check(!after.Missing, "the page mark must be gone once the card is owned, with no restart");
            Check(after.MissingCopies == 0, "the page mark must carry no missing copy once the card is owned: " + after.MissingCopies);
            Check(NativeUIProjection.CollectionMissingMarkHint(after.MissingCopies) == null,
                "a completed tile must carry no acquire hint");
            var afterGate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(afterGate == NativeUIProjection.PickerDeckGate.Start,
                "the same session must hand the start back once the card is owned: " + afterGate);
            Check(NativeUIProjection.PickerPlayEnabled(afterGate), "the start must be clickable again with no restart");
            Check(NativeUIProjection.PickerPlayLabel("Play", afterGate, 0) == "Play",
                "the entry must read the plain Play label again: " + NativeUIProjection.PickerPlayLabel("Play", afterGate, 0));
            Check(NativeUIProjection.PickerCollectionRouteFor(afterGate) == NativeUIProjection.PickerCollectionRoute.None,
                "a startable deck must keep no collection entry");
        });
    }
    // 改动58 A/B/C: the deck the editor has open shows on each of its own slots how many copies that slot still
    // misses - the same "cardId ×N" rows the refusal prints and the same "缺 N 份" text the page shows, so the
    // editor and the page cannot state two different numbers.
    internal static void DeckEditorSlot_TwoDemandedZeroOwnedSaysTwo()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 0);
        Check(rows.Count == 1 && rows[0] == UnownedCard + " ×2",
            "premise: the edited deck misses both demanded copies: " + string.Join(" | ", rows));
        var entry = NativeUIProjection.DeckEditorSlotEntry(UnownedCard, rows, false);
        Check(entry != null && entry.CardId == UnownedCard, "the editor slot keeps its card");
        Check(entry.MissingCopies == 2, "the editor slot must carry the two missing copies: " + entry.MissingCopies);
        Check(entry.Missing, "an editor slot that misses copies keeps the boolean mark");
        Check(NativeUIProjection.DeckEditorSlotMarkText(UnownedCard, rows, false) == "缺 2 份",
            "the editor slot must read how many copies are missing: "
            + (NativeUIProjection.DeckEditorSlotMarkText(UnownedCard, rows, false) ?? "null"));
    }

    internal static void DeckEditorSlot_TwoDemandedOneOwnedSaysOne()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 1);
        Check(rows.Count == 1 && rows[0] == UnownedCard + " ×1",
            "premise: the edited deck misses the second copy: " + string.Join(" | ", rows));
        var entry = NativeUIProjection.DeckEditorSlotEntry(UnownedCard, rows, false);
        Check(entry.MissingCopies == 1, "one owned copy must leave one missing copy on the slot: " + entry.MissingCopies);
        Check(NativeUIProjection.DeckEditorSlotMarkText(UnownedCard, rows, false) == "缺 1 份",
            "the editor slot must read the single missing copy: "
            + (NativeUIProjection.DeckEditorSlotMarkText(UnownedCard, rows, false) ?? "null"));
    }

    internal static void DeckEditorSlot_SatisfiedDemandKeepsNoMark()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 2);
        Check(rows.Count == 0, "premise: two owned copies satisfy the demand: " + string.Join(" | ", rows));
        var entry = NativeUIProjection.DeckEditorSlotEntry(UnownedCard, rows, false);
        Check(entry.MissingCopies == 0, "a satisfied slot must carry no missing copy: " + entry.MissingCopies);
        Check(!entry.Missing, "a satisfied slot must keep no mark");
        Check(NativeUIProjection.DeckEditorSlotMarkText(UnownedCard, rows, false) == null,
            "a satisfied slot must keep no mark text: "
            + (NativeUIProjection.DeckEditorSlotMarkText(UnownedCard, rows, false) ?? "null"));
    }

    // 改动58 D: the editor's per-frame marking takes its count from the one projection and its rows from the edited
    // deck's own missing list, and it hands the click to the same route the page uses. The samples below are the
    // lines the guard forbids, so a second owned-copy tally in the editor fails even when a fixed fixture passes.
    internal static void DeckEditorMissingMark_NativeSlotsReadTheProjection()
    {
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the editor-slot guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()",
            "private static void BindMissingMarkTile");
        // 改动62: the live missing state is the same projection, taken from the profile at the moment of the pass.
        Check(marking.Contains("DeckEditorSlotEntry(", StringComparison.Ordinal)
            || marking.Contains("DeckEditorSlotMarkText(", StringComparison.Ordinal)
            || (marking.Contains("DeckEditorMissingStateFor(", StringComparison.Ordinal)
                && marking.Contains("state.Slot(", StringComparison.Ordinal)),
            "the editor slots must take their count from the projection, not tally owned copies themselves");
        Check(marking.Contains("MissingDeckCards(", StringComparison.Ordinal)
            || marking.Contains("DeckEditorMissingStateFor(Profile,", StringComparison.Ordinal),
            "the editor slots must read the edited deck's own missing rows");
        Check(!marking.Contains("OwnedCount", StringComparison.Ordinal)
            && !marking.Contains(".Owned", StringComparison.Ordinal),
            "the editor must not add a second missing-card count beside the deck's own list");
        Check(marking.Contains("CollectionDeckTileActor", StringComparison.Ordinal),
            "the editor marks must ride the deck editor's own slots");
        Check(!marking.Contains("pickerEditorCard", StringComparison.Ordinal),
            "the editor must hand its click to ClickMissingMark, not arm the editor card itself");
        string click = ProbeBody(source, "private static void ClickMissingMark(Actor actor)", "#if !SOLOSTONE_RELEASE");
        Check(click.Contains("PickerCollectionRouteFor(", StringComparison.Ordinal),
            "the editor's click must reuse the one collection route");
        Check(ProbeCount("GetTotalOwnedCount(Profile) + 1;", "GetTotalOwnedCount(") == 1
            && ProbeCount("slot.Owned;", ".Owned") == 1,
            "the sample lines prove the editor guard flags a second owned-copy tally");
    }

    // 改动59 A: clicking a marked deck editor slot lands the collection on THAT slot's card, not on the deck's
    // first missing card. The fixture leaves three copies missing and clicks the last one in id order, so the old
    // PickerCollectionRouteCard answer (the lowest id) can never make this test green. Enter has to run the same
    // click, so the editor slots also have to name the shared keyboard action.
    internal static void DeckEditorSlotClick_RoutesTheCollectionAtTheClickedCard()
    {
        WithProfile("slot-click-route", profile =>
        {
            var unowned = MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(gate == NativeUIProjection.PickerDeckGate.MissingCards,
                "the fixture must be a missing-copy deck: " + gate);
            string slot = rows.Select(row => row.Split(' ')[0]).OrderBy(id => id, StringComparer.Ordinal).Last();
            Check(slot != NativeUIProjection.PickerPlayFirstMissingCard(rows),
                "premise: the clicked slot must not be the deck's first missing card: " + slot);
            Check(unowned.Contains(slot, StringComparer.Ordinal),
                "premise: the clicked slot is one of the fixture's missing cards: " + slot);
            NativeUIProjection.CollectionEntry entry = NativeUIProjection.DeckEditorSlotEntry(slot, rows, true);
            Check(entry != null && entry.Missing,
                "the clicked slot must be marked: " + slot);
            Check(NativeUIProjection.DeckEditorSlotRouteCard(gate, slot, rows, true) == slot,
                "clicking a marked slot must route the collection at that slot's own card, not the first missing card");

            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the editor click guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
            string click = ProbeBody(source, "private static void ClickMissingMark(Actor actor)", "#if !SOLOSTONE_RELEASE");
            Check(click.Contains("DeckEditorSlotRouteCard(", StringComparison.Ordinal),
                "the click must ask the projection for the clicked editor slot's card");
            Check(click.Contains("CollectionDeckTileActor", StringComparison.Ordinal),
                "the click must tell an editor slot from a collection page tile");
            Check(click.Contains("PickerCollectionRouteFor(", StringComparison.Ordinal),
                "the editor slot click must still take the one collection route");
            string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()",
                "private static void BindMissingMarkTile");
            Check(marking.Contains("missingKeyActions", StringComparison.Ordinal)
                && marking.Contains("KeyboardAction", StringComparison.Ordinal),
                "an editor slot must name the shared Enter action the click path runs");
        });
    }

    // 改动59 B: a slot without the mark is not a collection jump: its own card is not missing, so the route names no
    // card and the native editor click stays in charge. A deck that misses another card still routes that other card.
    internal static void DeckEditorSlotClick_UnmarkedSlotStaysInTheEditor()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 0);
        Check(rows.Count == 1 && rows[0] == UnownedCard + " ×2",
            "premise: the fixture misses exactly one card: " + string.Join(" | ", rows));
        var missingGate = NativeUIProjection.PickerDeckGateFor(true, 2, false);
        Check(missingGate == NativeUIProjection.PickerDeckGate.MissingCards,
            "the fixture deck must miss copies: " + missingGate);
        Check(NativeUIProjection.DeckEditorSlotRouteCard(missingGate, UnownedCard, rows, false) == UnownedCard,
            "the marked slot keeps its own card");
        Check(NativeUIProjection.DeckEditorSlotRouteCard(missingGate, OwnedCard, rows, false) == null,
            "an unmarked slot must not enter the collection route");
        Check(NativeUIProjection.DeckEditorSlotMarkText(OwnedCard, rows, false) == null,
            "an unmarked slot carries no mark to click");
        var startGate = NativeUIProjection.PickerDeckGateFor(true, 0, true);
        Check(NativeUIProjection.DeckEditorSlotRouteCard(startGate, UnownedCard, rows, false) == null,
            "a startable deck must not route any slot into the collection");

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the unmarked-slot guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string click = ProbeBody(source, "private static void ClickMissingMark(Actor actor)", "#if !SOLOSTONE_RELEASE");
        Check(click.Contains("copies <= 0", StringComparison.Ordinal),
            "a slot that stopped missing copies must not jump");
    }

    // 改动60 A: the line under the deck editor's title tallies the open deck's own missing list - the copies the
    // same "cardId ×N" rows carry, and how many different cards they name - so the header and the per-slot marks
    // cannot state two different numbers. The tally is the projection's, never a second count of the deck.
    internal static void DeckEditorMissingSummary_ThreeCopiesTwoKindsSaysBoth()
    {
        var rows = new List<string> { "AT_004 ×2", "EX1_287 ×1" };
        Check(rows.Count == 2, "premise: the fixture names two card kinds: " + string.Join(" | ", rows));
        string line = NativeUIProjection.DeckEditorMissingSummary(rows, false);
        Check(line == "此牌库共缺 3 张（2 种卡）",
            "the editor title line must tally copies and kinds: " + (line ?? "null"));

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the editor summary guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()",
            "private static void BindMissingMarkTile");
        // 改动62: the line and the slots now read the same live state, whose Summary is that one projection.
        Check(marking.Contains("DeckEditorMissingSummary(", StringComparison.Ordinal)
            || marking.Contains("state.Summary", StringComparison.Ordinal),
            "the editor title line must take its tally from the one projection");
        Check(marking.Contains("MissingDeckCards(", StringComparison.Ordinal)
            || marking.Contains("DeckEditorMissingStateFor(Profile,", StringComparison.Ordinal),
            "the editor title line must read the edited deck's own missing rows");
    }

    // 改动60 B: a deck that misses nothing renders no line at all, so the editor never shows a zero tally.
    internal static void DeckEditorMissingSummary_NoGapRendersNoLine()
    {
        var rows = MissingWithOwned(UnownedCard, 2, 2);
        Check(rows.Count == 0, "premise: two owned copies satisfy the demand: " + string.Join(" | ", rows));
        Check(NativeUIProjection.DeckEditorMissingSummary(rows, false) == null,
            "a deck with nothing missing must render no summary line: "
            + (NativeUIProjection.DeckEditorMissingSummary(rows, false) ?? "null"));
        Check(NativeUIProjection.DeckEditorMissingSummary(null, false) == null,
            "an unmeasurable deck must render no summary line");
    }

    // 改动61 A: the missing summary line under the editor's title is a click and Enter target. It takes the one
    // 改动50 gate and the one first-missing card the acquire entry reads, and arms the same pending card the
    // existing ShowEditorCard follows, so the line, the entry and the popup cannot name different cards.
    internal static void DeckEditorMissingSummaryKey_EnterRoutesTheFirstMissingCard()
    {
        var rows = new List<string> { "EX1_287 ×1", "AT_004 ×2" };
        var gate = NativeUIProjection.PickerDeckGateFor(true, 3, false);
        Check(gate == NativeUIProjection.PickerDeckGate.MissingCards, "premise: the fixture deck misses copies: " + gate);
        string first = NativeUIProjection.PickerPlayFirstMissingCard(rows);
        Check(first == "AT_004", "premise: the first missing card is the lowest id: " + (first ?? "null"));
        Check(NativeUIProjection.PickerCollectionRouteCard(gate, rows) == first,
            "the summary line must open the first missing card the acquire entry opens");

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the summary route guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string click = ProbeBody(source, "private static void ClickDeckEditorMissingSummary()", "private static void ClickMissingMark(Actor actor)");
        Check(click.Contains("PickerDeckGateFor(", StringComparison.Ordinal)
            && click.Contains("PickerCollectionRouteCard(", StringComparison.Ordinal),
            "the summary click must take the one gate and the one first-missing route");
        Check(click.Contains("pickerEditorCard = card;", StringComparison.Ordinal),
            "the summary click must arm the existing pending card, not a second jump");
        Check(!click.Contains("OrderBy", StringComparison.Ordinal)
            && !click.Contains("PickerPlayFirstMissingCard(", StringComparison.Ordinal)
            && !click.Contains("foreach", StringComparison.Ordinal)
            && !click.Contains("while", StringComparison.Ordinal),
            "the summary click must not pick its own card or loop over the deck");
        string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()", "private static void BindMissingMarkTile");
        Check(marking.Contains("deckEditorMissingSummaryFocused", StringComparison.Ordinal)
            && marking.Contains("ClickDeckEditorMissingSummary();", StringComparison.Ordinal)
            && marking.Contains("UnityEngine.KeyCode.Return", StringComparison.Ordinal)
            && marking.Contains("UnityEngine.KeyCode.KeypadEnter", StringComparison.Ordinal),
            "Enter and KeypadEnter on the focused summary must run the same click");
        string show = ProbeBody(source, "private static void ShowDeckEditorMissingSummary(", "private static void HideDeckEditorMissingSummary()");
        Check(show.Contains("UIEventType.RELEASE", StringComparison.Ordinal)
            && show.Contains("ClickDeckEditorMissingSummary", StringComparison.Ordinal),
            "a click on the summary line must run the same route");
    }

    // 改动61 B: a deck that misses nothing shows no summary line, so the line routes no card at all: the shared
    // gate has no collection route, and the probe only answers Enter while a shown line holds focus.
    internal static void DeckEditorMissingSummaryKey_NoGapRoutesNoCard()
    {
        var empty = new List<string>();
        var start = NativeUIProjection.PickerDeckGateFor(true, 0, true);
        Check(start == NativeUIProjection.PickerDeckGate.Start, "premise: a complete deck is startable: " + start);
        Check(NativeUIProjection.PickerCollectionRouteFor(start) == NativeUIProjection.PickerCollectionRoute.None,
            "a startable deck must keep no collection route");
        Check(NativeUIProjection.PickerCollectionRouteCard(start, empty) == null,
            "a deck with no gap must route no card from its summary line");
        Check(NativeUIProjection.PickerCollectionRouteCard(NativeUIProjection.PickerDeckGate.MissingCards, empty) == null,
            "a missing gate with no missing row must route no card");
        Check(NativeUIProjection.DeckEditorMissingSummary(empty, false) == null,
            "a deck with no gap must show no summary line to click");

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the no-gap summary guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string hide = ProbeBody(source, "private static void HideDeckEditorMissingSummary()", "private static Component DeckEditorTitleLabel");
        Check(hide.Contains("deckEditorMissingSummaryFocused = false", StringComparison.Ordinal),
            "hiding the summary must drop its focus, so a completed deck routes nothing");
    }

    // 改动62 A: a card acquired in the collection is counted the moment the editor projects again - the edited slot's
    // "缺 N 份" drops by one with no restart and no re-save, because the editor takes its rows from the profile as it
    // is now instead of the ownership it saw when the deck was opened.
    internal static void DeckEditorMissingRefresh_AcquiringOneCopyDropsTheSlotCount()
    {
        WithProfile("editor-acquire-refresh", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds;
            cards[0] = PastCard;
            cards[1] = UnownedCard;
            cards[2] = UnownedCard;
            profile.SaveDeck("Editor acquire refresh", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;

            // ① before: the edited deck demands two copies of the unowned card and owns none of them.
            var before = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(before != null, "the editor must read the open deck's gap");
            Check(before.Slot(UnownedCard) != null && before.Slot(UnownedCard).MissingCopies == 2,
                "premise: the edited slot misses both demanded copies: "
                + (before.Slot(UnownedCard)?.MissingCopies.ToString() ?? "null"));
            Check(before.SlotMarkText(UnownedCard) == "缺 2 份",
                "the editor slot must read the two missing copies: " + (before.SlotMarkText(UnownedCard) ?? "null"));

            // ② acquire one copy in the same session, the way the collection does: one ledger commit on the profile.
            bool committed = profile.CommitChange(next =>
            {
                var row = next.Collection.SingleOrDefault(card => card.Id == UnownedCard && card.Premium == 0);
                if (row == null) next.Collection.Add(new LocalCardCount { Id = UnownedCard, Count = 1, Acquired = 1 });
                else { row.Count = checked(row.Count + 1); row.Acquired = checked(row.Acquired + 1); }
                return true;
            });
            Check(committed, "the fixture must acquire one copy on the same profile");
            Check(profile.OwnedCount(UnownedCard) == 1, "the same profile must own the acquired copy: " + profile.OwnedCount(UnownedCard));

            // ③ the editor projects again: the slot carries one fewer missing copy, with no restart.
            var after = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(after != null, "the editor must still read the open deck after the acquisition");
            Check(after.Slot(UnownedCard) != null && after.Slot(UnownedCard).MissingCopies == 1,
                "one acquired copy must drop the slot count right away: "
                + (after.Slot(UnownedCard)?.MissingCopies.ToString() ?? "null"));
            Check(after.SlotMarkText(UnownedCard) == "缺 1 份",
                "the slot mark must state the single missing copy after the acquisition: "
                + (after.SlotMarkText(UnownedCard) ?? "null"));
            Check(after.Rows.Count == 1 && after.Rows[0] == UnownedCard + " ×1",
                "the editor rows must follow the acquired copy: " + string.Join(" | ", after.Rows));

            // The probe projects through that live entry and keeps no owned-copy tally of its own.
            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the editor-refresh guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
            string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()", "private static void BindMissingMarkTile");
            Check(marking.Contains("DeckEditorMissingStateFor(Profile,", StringComparison.Ordinal)
                && marking.Contains("state.Slot(", StringComparison.Ordinal),
                "the editor must project its slots and its summary from the live missing state");
            Check(!marking.Contains("Profile.MissingDeckCards(", StringComparison.Ordinal),
                "the editor must not keep a second missing-card read of its own");
        });
    }

    // 改动62 B: once every missed copy is owned the summary line is gone - the same projection returns no text, so
    // the editor removes the whole "此牌库共缺 N 张（M 种卡）" line instead of leaving a stale one, and the acquisition
    // path runs that pass in its own frame.
    internal static void DeckEditorMissingRefresh_FillingEveryCopyDropsTheSummaryLine()
    {
        WithProfile("editor-summary-refresh", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds;
            cards[0] = PastCard;
            cards[1] = UnownedCard;
            profile.SaveDeck("Editor summary refresh", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;

            var before = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(before.Summary == "此牌库共缺 1 张（1 种卡）",
                "premise: the edited deck states its one missing card: " + (before.Summary ?? "null"));

            bool committed = profile.CommitChange(next =>
            {
                var row = next.Collection.SingleOrDefault(card => card.Id == UnownedCard && card.Premium == 0);
                if (row == null) next.Collection.Add(new LocalCardCount { Id = UnownedCard, Count = 1, Acquired = 1 });
                else { row.Count = checked(row.Count + 1); row.Acquired = checked(row.Acquired + 1); }
                return true;
            });
            Check(committed, "the fixture must own the last missing card on the same profile");

            var after = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(after.Rows.Count == 0, "the completed deck must miss no card: " + string.Join(" | ", after.Rows));
            Check(after.Summary == null,
                "a deck that misses nothing must render no summary line: " + (after.Summary ?? "null"));
            Check(after.Slot(UnownedCard) == null || after.Slot(UnownedCard).MissingCopies == 0,
                "a filled slot must carry no missing copy: "
                + (after.Slot(UnownedCard)?.MissingCopies.ToString() ?? "null"));
            Check(after.SlotMarkText(UnownedCard) == null,
                "a filled slot must keep no mark text: " + (after.SlotMarkText(UnownedCard) ?? "null"));

            // The acquisition path runs that pass itself, so the editor never waits for another frame or a re-entry.
            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the acquisition-refresh guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
            string apply = ProbeBody(source, "internal static void ApplyCraftingChanges(List<CollectionManager.CardModification> changes)",
                "private static void CopyCraftingDeck(");
            Check(apply.Contains("RefreshDeckEditorMissing()", StringComparison.Ordinal),
                "an acquisition must recompute the editor's marks and summary in its own frame");
            string refresh = ProbeBody(source, "internal static void RefreshDeckEditorMissing()", "private static void MarkMissingDeckEditorCards()");
            Check(refresh.Contains("MarkMissingDeckEditorCards()", StringComparison.Ordinal),
                "the refresh entry must run the one marking pass, not a second copy of it");
        });
    }

    // 改动63 fixture: a Wild mage deck that replaces five starter cards with unowned Standard copies, so the disabled
    // Play entry misses more cards than its tooltip names.
    private static string[] MissingFiveFixture(LocalProfile profile)
    {
        var cards = LocalDecks.Get("mage").CardIds.ToArray();
        cards[0] = PastCard;
        var unowned = LocalShop.StandardCollectionCards
            .Where(card => card != null && card.Implemented && LocalCardCatalog.InActiveMeta(card)
                && LocalDecks.IsAllowedInDeck(card, SabberStoneCore.Enums.CardClass.MAGE)
                && !profile.OwnedCards.Any(owned => owned.Id == card.Id))
            .Select(card => card.Id).Distinct(StringComparer.Ordinal).Take(5).ToArray();
        Check(unowned.Length == 5, "the fixture must find five unowned Standard cards: " + unowned.Length);
        for (int i = 0; i < unowned.Length; i++) cards[1 + i] = unowned[i];
        profile.SaveDeck("Picker tooltip", "HERO_08", cards);
        return unowned;
    }

    private static string CardName(string id) => SabberStoneCore.Model.Cards.FromId(id)?.Name ?? id;

    // 改动63 A: the disabled Play entry says on hover which copies are missing: the whole tally, the first three card
    // names in the same card-id order the refusal lists, and 等 only when more cards are missing.
    internal static void PickerPlayTooltip_MissingCardsNamesThreeAndTheTotal()
    {
        WithProfile("tooltip-five", profile =>
        {
            MissingFiveFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(gate == NativeUIProjection.PickerDeckGate.MissingCards, "the fixture must be a missing-copy deck: " + gate);
            Check(rows.Count == 5, "the fixture must miss five cards: " + string.Join(" | ", rows));
            var sorted = rows.Select(row => row.Split(' ')[0]).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            string tooltip = NativeUIProjection.PickerPlayTooltip(profile, draft);
            Check(tooltip == "缺 5 张：" + string.Join("、", sorted.Take(3).Select(CardName)) + " 等",
                "the tooltip must name the tally, the first three cards and 等: " + (tooltip ?? "null"));
        });
        WithProfile("tooltip-three", profile =>
        {
            MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(gate == NativeUIProjection.PickerDeckGate.MissingCards, "the fixture must be a missing-copy deck: " + gate);
            var sorted = rows.Select(row => row.Split(' ')[0]).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            string tooltip = NativeUIProjection.PickerPlayTooltip(profile, draft);
            Check(tooltip == "缺 3 张：" + string.Join("、", sorted.Select(CardName)),
                "exactly three missing cards must name all three and keep no 等: " + (tooltip ?? "null"));
        });
    }

    // 改动63 B: a startable deck has nothing to explain, so the entry keeps no tooltip text at all.
    internal static void PickerPlayTooltip_CompleteDeckKeepsNoTooltip()
    {
        WithProfile("tooltip-complete", profile =>
        {
            profile.SaveDeck("Picker tooltip complete", "HERO_08", StarterMage(profile));
            LocalCustomDeck draft = profile.CustomDeck;
            var rows = profile.MissingDeckCards(draft.Id);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(rows.Count == 0, "the starter deck must miss no card: " + string.Join(" | ", rows));
            Check(gate == NativeUIProjection.PickerDeckGate.Start, "a complete deck must be startable: " + gate);
            Check(NativeUIProjection.PickerPlayTooltip(profile, draft) == null,
                "a startable deck must keep no tooltip: " + (NativeUIProjection.PickerPlayTooltip(profile, draft) ?? "null"));
            Check(NativeUIProjection.PickerPlayTooltip(profile, null) == null, "a deck outside the saved list must keep no tooltip");
        });
    }

    // 改动63 C: the Unity entry takes the tooltip from the projection on the missing-copy branch, never from a second
    // sentence of its own; the samples below prove the guard flags hardcoded Chinese.
    internal static void PickerPlayTooltip_NativeEntryReadsTheProjection()
    {
        Check(ProbeHardcodesCjk("tooltip = \"缺 3 张：A、B、C 等\";"), "the guard must flag a hardcoded tooltip");
        Check(!ProbeHardcodesCjk("tooltip = NativeUIProjection.PickerPlayTooltip(Profile, draft);"),
            "the guard must accept the projection call");
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the tooltip guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
        string project = ProbeBody(source, "private static void ProjectPickerPlay(DeckPickerTrayDisplay tray, CollectionDeck native)",
            "// The Play button's own caption");
        Check(project.Contains("PickerPlayTooltip", StringComparison.Ordinal),
            "the Play entry must take its tooltip from the projection");
        Check(project.Contains("ApplyPickerPlayTooltip", StringComparison.Ordinal),
            "the Play entry must set the tooltip on the button");
        Check(project.Contains("NativeUIProjection.PickerPlayTooltip(Profile, draft)", StringComparison.Ordinal),
            "the Play entry must take the projection's text for the selected draft");
        string binding = ProbeBody(source, "private static void ApplyPickerPlayTooltip(",
            "// The ledger key a match on this native deck settles under");
        Check(binding.Contains("ShowBoxTooltip", StringComparison.Ordinal), "the tooltip must use the native TooltipZone");
        Check(binding.Contains("HideTooltip", StringComparison.Ordinal), "the tooltip must hide when the entry leaves");
    }

    // 改动64 A: a jump to the collection from a marked editor slot arms the slot it was taken from, and the editor pass
    // that runs once the editor is back puts the keyboard focus on that slot again - the one missing state the marks
    // read decides the target. The probe is Unity-side, so this guard reads the plugin source.
    internal static void DeckEditorFocusReturn_FromSlotLandsBackOnThatSlot()
    {
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the focus-return guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string click = ProbeBody(source, "private static void ClickMissingMark(Actor actor)", "private static long MissingMarkDeckId(");
        Check(click.Contains("missingMarkReturnCard = ", StringComparison.Ordinal),
            "a click on a marked slot must remember the slot it was taken from");
        Check(click.Contains("CollectionDeckTileActor", StringComparison.Ordinal),
            "the remembered slot must be the editor slot's own card, not a first-card guess");
        Check(click.Contains("missingMarkReturnPending = true;", StringComparison.Ordinal),
            "the click must arm the return, so the editor knows a jump is outstanding");
        string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()", "private static void BindMissingMarkTile");
        Check(marking.Contains("NativeUIProjection.FocusReturnCardId(state, missingMarkReturnCard)", StringComparison.Ordinal),
            "the editor pass must take the return target from the one missing state, not a second tally");
        Check(!marking.Contains("PickerPlayFirstMissingCard(", StringComparison.Ordinal),
            "the editor must not pick its own first missing card beside the projection");
        Check(marking.Contains("FocusMissingMark(returnTile);", StringComparison.Ordinal),
            "the return must use the slot's own focus ring and hint");
        Check(marking.Contains("missingMarkReturnAway", StringComparison.Ordinal),
            "the return must wait until the collection page has replaced the editor");

        // The state half: the remembered slot wins while it still misses copies.
        WithProfile("editor-focus-slot", profile =>
        {
            var unowned = MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var state = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(state.Rows.Count == 3, "the fixture must miss three cards: " + string.Join(" | ", state.Rows));
            string clicked = unowned[1];
            Check(state.Slot(clicked) != null && state.Slot(clicked).Missing,
                "premise: the clicked slot still misses copies: " + clicked);
            Check(NativeUIProjection.FocusReturnCardId(state, clicked) == clicked,
                "the return must land on the slot the jump was taken from: "
                + (NativeUIProjection.FocusReturnCardId(state, clicked) ?? "null"));
            string first = NativeUIProjection.PickerPlayFirstMissingCard(state.Rows);
            Check(first != null, "premise: the state names a first missing card");
            Check(NativeUIProjection.FocusReturnCardId(state, OwnedCard) == first,
                "a remembered slot that no longer misses must fall back to the first missing slot: "
                + (NativeUIProjection.FocusReturnCardId(state, OwnedCard) ?? "null") + " vs " + first);
            Check(NativeUIProjection.FocusReturnCardId(null, clicked) == null,
                "an editor with no measurable state must focus nothing");
        });
    }

    // 改动64 B: a jump from the summary line names no slot, so the same return lands on the first missing slot of the
    // one missing state - the card the summary line itself routes.
    internal static void DeckEditorFocusReturn_FromSummaryLandsOnFirstMissingSlot()
    {
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the focus-return guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string summaryClick = ProbeBody(source, "private static void ClickDeckEditorMissingSummary()", "private static void ClickMissingMark(Actor actor)");
        Check(summaryClick.Contains("missingMarkReturnCard = null;", StringComparison.Ordinal),
            "a summary-line jump must remember no slot");
        Check(summaryClick.Contains("missingMarkReturnPending = true;", StringComparison.Ordinal),
            "a summary-line jump must still arm the return");
        string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()", "private static void BindMissingMarkTile");
        Check(marking.Contains("NativeUIProjection.FocusReturnCardId(state, missingMarkReturnCard)", StringComparison.Ordinal),
            "the summary-line return must read the projection's first missing slot");
        // The line has no tile of its own, so it must never leave a slot name from an earlier slot jump in place.
        Check(!summaryClick.Contains("CollectionDeckTileActor", StringComparison.Ordinal),
            "a summary-line jump must name no slot of its own");

        // The state half: no remembered slot means the first missing slot of the same state.
        WithProfile("editor-focus-summary", profile =>
        {
            MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var state = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            string first = NativeUIProjection.PickerPlayFirstMissingCard(state.Rows);
            Check(first != null, "premise: the deck misses cards");
            Check(NativeUIProjection.FocusReturnCardId(state, null) == first,
                "a summary-line jump must land on the first missing slot: "
                + (NativeUIProjection.FocusReturnCardId(state, null) ?? "null") + " vs " + first);
            Check(NativeUIProjection.FocusReturnCardId(state, "  ") == first,
                "a blank slot name must land on the first missing slot, not on no slot");
        });
        // A deck that misses nothing has no slot to focus at all.
        WithProfile("editor-focus-complete", profile =>
        {
            profile.SaveDeck("Editor focus complete", "HERO_08", LocalDecks.Get("mage").CardIds);
            LocalCustomDeck draft = profile.CustomDeck;
            var state = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(state.Rows.Count == 0, "premise: the starter deck misses nothing: " + string.Join(" | ", state.Rows));
            Check(NativeUIProjection.FocusReturnCardId(state, null) == null,
                "an editor with no gap must focus no first-missing slot");
            Check(NativeUIProjection.FocusReturnCardId(state, UnownedCard) == null,
                "an editor with no gap must focus no slot, even for a remembered card");
        });
    }

    // 改动66: the collection keeps the search box and the card-set filter of an earlier visit, and a card they hide
    // has no page on the page manager (JumpToPageWithCard answers false on an empty page list), so the jump lands on a
    // blank list. The jump therefore reads one plan first: a leftover search text, or a set filter that hides the
    // card's sets, is cleared before the page manager is asked for the card.
    internal static void CollectionJumpClear_LeftoverSearchIsDroppedBeforeTheJump()
    {
        Check(NativeUIProjection.CollectionJumpClearFor("rag", false) == NativeUIProjection.CollectionJumpClear.Search,
            "a leftover search text must clear the search before the jump");
        Check(NativeUIProjection.CollectionJumpClearFor("rag", true)
                == (NativeUIProjection.CollectionJumpClear.Search | NativeUIProjection.CollectionJumpClear.CardSets),
            "a leftover search text and a restricted set filter must both be dropped");
        Check(NativeUIProjection.CollectionJumpClearFor("", true) == NativeUIProjection.CollectionJumpClear.CardSets,
            "an empty search box must not clear the search");
        // The visible result the ticket names: the target card is on the list once the leftover search is gone.
        bool Visible(string searchText) => string.IsNullOrWhiteSpace(searchText)
            || UnownedCard.IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0;
        string search = "rag";
        Check(!Visible(search), "premise: the leftover search text hides the target card");
        if ((NativeUIProjection.CollectionJumpClearFor(search, false) & NativeUIProjection.CollectionJumpClear.Search) != 0)
            search = null;
        Check(Visible(search), "the jump must clear the leftover search, so the target card is on the list");

        // The jump chain: the clear must run on the real jump path, before the page manager is asked for the card.
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the jump-clear guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string jump = ProbeBody(source, "private static void ShowEditorCard()", "internal static bool PickerCanStart =>");
        int cleared = jump.IndexOf("ClearCollectionResidualBeforeJump(display, pages);", StringComparison.Ordinal);
        int page = jump.IndexOf("pages.JumpToPageWithCard(card, TAG_PREMIUM.NORMAL, null, null);", StringComparison.Ordinal);
        Check(cleared >= 0, "the jump path must clear the collection's leftover filters");
        Check(page >= 0 && cleared < page, "the clear must run before the page manager is asked for the card");
        string clear = ProbeBody(source, "private static void ClearCollectionResidualBeforeJump(",
            "private const float PickerEditorRetrySeconds");
        Check(clear.Contains("NativeUIProjection.CollectionJumpClearFor(", StringComparison.Ordinal),
            "the clear must read the projection's one plan");
        Check(clear.Contains("NativeUIProjection.CollectionSetFilterRestricted(", StringComparison.Ordinal),
            "the set filter must be judged by the projection, not by the probe");
        Check(!clear.Contains("m_text =", StringComparison.Ordinal), "the clear must use the page's own entries");
    }

    // 改动66 B: a collection that kept no filter is not touched at all, so a jump without leftovers stays exactly the
    // jump it was. A failed probe reads as "no filter", and a Standard collection shows no Wild sets by design.
    internal static void CollectionJumpClear_NoLeftoverKeepsTheJumpAsItWas()
    {
        Check(NativeUIProjection.CollectionJumpClearFor(null, false) == NativeUIProjection.CollectionJumpClear.None,
            "an empty search box and a full set filter must clear nothing");
        Check(NativeUIProjection.CollectionJumpClearFor("", false) == NativeUIProjection.CollectionJumpClear.None,
            "an empty search text must clear nothing");
        Check(NativeUIProjection.CollectionJumpClearFor("   ", false) == NativeUIProjection.CollectionJumpClear.None,
            "a blank search text must clear nothing");
        Check(!NativeUIProjection.CollectionSetFilterRestricted(false, true, false),
            "a Standard collection's full set filter is not a leftover");
        Check(!NativeUIProjection.CollectionSetFilterRestricted(false, false, false),
            "a Standard collection shows no Wild sets by design, so that filter is not a leftover");
        Check(!NativeUIProjection.CollectionSetFilterRestricted(true, null, null),
            "an unreadable set filter must never be cleared");
        Check(NativeUIProjection.CollectionSetFilterRestricted(true, false, false),
            "a Wild collection filtered to the Standard sets hides a Wild card");
        Check(NativeUIProjection.CollectionSetFilterRestricted(false, null, true),
            "the Classic-only filter hides the card in either format");
        Check(NativeUIProjection.CollectionJumpClearFor(null, false) == NativeUIProjection.CollectionJumpClear.None,
            "no leftover must mean no clear, so the jump keeps its current result");
    }

    // 改动67 A: the editor's "remove missing cards" action removes exactly the copies the open deck's own missing
    // rows name - the same "cardId xN" rows 改动58/62 read - and nothing else: an owned card keeps its slot, and the
    // action never rewrites a card the deck does not miss.
    internal static void DeckEditorRemoveMissing_ClearsGapsAndKeepsOwnedCards()
    {
        // The pure projection first: only the named copies leave the main entry list, walking it from the tail so the
        // first copies stay in place, and a row asking for more copies than the list holds removes what is there.
        var entries = new List<LocalDeckCard> { Copy(UnownedCard), Copy(UnownedCard), Copy(OwnedCard), Copy(PastCard), Copy(PastCard) };
        var kept = NativeUIProjection.DeckEditorEntriesWithoutMissing(entries, new[] { UnownedCard + " ×2", PastCard + " ×1" });
        Check(string.Join(",", kept.Select(card => card.Id)) == OwnedCard + "," + PastCard,
            "only the named copies must leave the main list: " + string.Join(",", kept.Select(card => card.Id)));
        Check(NativeUIProjection.DeckEditorEntriesWithoutMissing(entries, Array.Empty<string>()).Count == entries.Count,
            "no rows must leave the entry list exactly as it is");
        Check(NativeUIProjection.DeckEditorEntriesWithoutMissing(null, new[] { UnownedCard + " ×1" }).Count == 0,
            "a deck with no entries must remove nothing");

        WithProfile("editor-remove-missing", profile =>
        {
            var unowned = MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var before = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(before.Rows.Count == 2, "premise: the fixture must miss two cards: " + string.Join(" | ", before.Rows));
            Check(NativeUIProjection.DeckEditorRemoveMissingLabel(before.Rows) == "移除缺失卡（2）",
                "the action must state the copies the same rows tally: "
                + (NativeUIProjection.DeckEditorRemoveMissingLabel(before.Rows) ?? "null"));
            string owned = draft.Cards.First(id => id != unowned[0] && id != unowned[1]);
            int cardsBefore = draft.Cards.Count;

            int removed = NativeUIProjection.RemoveDeckEditorMissingCards(profile, draft.Id);
            Check(removed == 2, "the action must remove the two missing copies: " + removed);

            LocalCustomDeck after = profile.GetDraft(draft.Id);
            Check(after.Cards.Count == cardsBefore - 2,
                "the deck must shrink by exactly the missing copies: " + after.Cards.Count + " vs " + (cardsBefore - 2));
            Check(!after.Cards.Contains(unowned[0]) && !after.Cards.Contains(unowned[1]),
                "every missing slot must leave the deck: " + string.Join(",", after.Cards));
            Check(after.Cards.Contains(owned), "an owned card must keep its slot: " + owned);
            Check(after.Sideboards.Count == draft.Sideboards.Count,
                "the action must leave the saved sideboards as they are");
        });
    }

    // 改动67 B: once the missing slots are gone the editor pass reads no gap at all - the summary line and every slot
    // mark disappear in the same pass, and the action itself has nothing left to name.
    internal static void DeckEditorRemoveMissing_ClearsMarksAndSummaryLine()
    {
        WithProfile("editor-remove-missing-refresh", profile =>
        {
            var unowned = MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var before = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(before.Summary != null, "premise: the gap must render the summary line: " + (before.Summary ?? "null"));

            Check(NativeUIProjection.RemoveDeckEditorMissingCards(profile, draft.Id) == 2,
                "the action must remove the two missing copies");

            var after = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(after.Rows.Count == 0, "the emptied deck must miss no card: " + string.Join(" | ", after.Rows));
            Check(after.Summary == null, "the emptied deck must render no summary line: " + (after.Summary ?? "null"));
            Check(after.Slot(unowned[0]) == null || after.Slot(unowned[0]).MissingCopies == 0,
                "a removed slot must carry no missing copy: "
                + (after.Slot(unowned[0])?.MissingCopies.ToString() ?? "null"));
            Check(after.SlotMarkText(unowned[0]) == null,
                "a removed slot must keep no mark text: " + (after.SlotMarkText(unowned[0]) ?? "null"));
            Check(NativeUIProjection.DeckEditorRemoveMissingLabel(after.Rows) == null,
                "a deck that misses nothing must offer no action: "
                + (NativeUIProjection.DeckEditorRemoveMissingLabel(after.Rows) ?? "null"));

            // The probe removes through that projection and runs the one marking pass in the same click, so the marks
            // and the line are gone before the next frame - and the saved deck write stays the profile's own path.
            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the remove-missing guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
            string click = ProbeBody(source, "private static void ClickDeckEditorRemoveMissing()", "private static void ClickDeckEditorMissingSummary()");
            Check(click.Contains("NativeUIProjection.RemoveDeckEditorMissingCards(Profile,", StringComparison.Ordinal),
                "the click must remove through the one projection");
            Check(click.Contains("RefreshDeckEditorMissing();", StringComparison.Ordinal),
                "the click must recompute the marks and the summary line in its own frame");
            Check(click.Contains("ProjectMissingDraftCards(", StringComparison.Ordinal)
                && click.Contains("UpdateCardList();", StringComparison.Ordinal),
                "the click must project the removed deck back into the tray it edits");
            Check(!click.Contains("new LocalCustomDeck", StringComparison.Ordinal)
                && !click.Contains("Profile.SaveDeck", StringComparison.Ordinal),
                "the click must not build a second deck list or a second save path");
            string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()", "private static void BindMissingMarkTile");
            Check(marking.Contains("DeckEditorRemoveMissingLabel(state.Rows)", StringComparison.Ordinal),
                "the action's caption must come from the one missing state");
            Check(!marking.Contains("移除缺失卡", StringComparison.Ordinal),
                "the probe must not hardcode the action's caption beside the projection");
        });
    }

    // 改动67 C: a deck that misses nothing offers no action at all, and the action on a complete deck removes nothing
    // and leaves every saved card as it was.
    internal static void DeckEditorRemoveMissing_NoGapShowsNoAction()
    {
        WithProfile("editor-remove-missing-none", profile =>
        {
            profile.SaveDeck("Editor remove missing complete", "HERO_08", LocalDecks.Get("mage").CardIds);
            LocalCustomDeck draft = profile.CustomDeck;
            var state = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(state.Rows.Count == 0, "the fixture must be a complete deck: " + string.Join(" | ", state.Rows));
            Check(NativeUIProjection.DeckEditorRemoveMissingLabel(state.Rows) == null,
                "a complete deck must show no action: "
                + (NativeUIProjection.DeckEditorRemoveMissingLabel(state.Rows) ?? "null"));

            string[] cards = draft.Cards.ToArray();
            Check(NativeUIProjection.RemoveDeckEditorMissingCards(profile, draft.Id) == 0,
                "an action on a complete deck must remove nothing");
            Check(profile.GetDraft(draft.Id).Cards.SequenceEqual(cards),
                "an action on a complete deck must leave every card as it was");
        });

        Check(NativeUIProjection.DeckEditorRemoveMissingLabel(Array.Empty<string>()) == null,
            "no rows must name no action");
        Check(NativeUIProjection.DeckEditorRemoveMissingCopies(new[] { UnownedCard + " ×2" }) == 2,
            "the action's count must be the rows' own tally");

        // A null caption is the single hide rule: the action hides rather than showing an empty button.
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the action guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string show = ProbeBody(source, "private static void ShowDeckEditorRemoveMissingAction(", "private static void HideDeckEditorRemoveMissingAction()");
        Check(show.Contains("if (text == null)", StringComparison.Ordinal)
            && show.Contains("HideDeckEditorRemoveMissingAction();", StringComparison.Ordinal),
            "the action must hide itself whenever the projection names no caption");
        Check(show.Contains("UIEventType.RELEASE", StringComparison.Ordinal)
            && show.Contains("ClickDeckEditorRemoveMissing", StringComparison.Ordinal),
            "a click on the action must run the removal");
        string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()", "private static void BindMissingMarkTile");
        Check(marking.Contains("ShowDeckEditorRemoveMissingAction(", StringComparison.Ordinal),
            "the editor pass must show or hide the action with the same state it marks the slots from");
        string hide = ProbeBody(source, "private static void HideDeckEditorRemoveMissingAction()", "private static Component DeckEditorTitleLabel(");
        Check(hide.Contains("SetActive(false)", StringComparison.Ordinal),
            "hiding the action must deactivate the label it cloned");
    }

    // 改动69 A: the removal keeps a snapshot of exactly the slots it took - their position, card id and premium -
    // and Undo puts every one of them back at that position, so the deck reads slot-for-slot as it did before the
    // removal, sideboards included, through the one SaveNativeDraft path the removal already writes with.
    internal static void DeckEditorRemoveMissingUndo_RestoresEverySlotInPlace()
    {
        WithProfile("editor-remove-undo", profile =>
        {
            var unowned = MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            // The action is about the main slot list only: the sideboards the deck already holds must survive both the
            // removal and the undo, so they are read before and compared after.
            LocalCustomDeck before = profile.GetDraft(draft.Id);
            string[] beforeSlots = before.CardEntries.Select(card => card.Id + ":" + card.Premium).ToArray();
            string[] beforeBoards = before.Sideboards
                .Select(board => board.Source + ":" + string.Join(",", board.CardEntries.Select(card => card.Id + ":" + card.Premium)))
                .ToArray();

            int removed = NativeUIProjection.RemoveDeckEditorMissingCards(profile, draft.Id, out var snapshot);
            Check(removed == 2, "the action must remove the two missing copies: " + removed);
            Check(snapshot != null && snapshot.DeckId == draft.Id && snapshot.Slots.Count == 2,
                "the removal must snapshot exactly the two removed slots, keyed to the deck it edited");
            Check(snapshot.Slots.Select(slot => slot.CardId).OrderBy(id => id, StringComparer.Ordinal)
                    .SequenceEqual(unowned.OrderBy(id => id, StringComparer.Ordinal)),
                "the snapshot must name the removed cards: " + string.Join(",", snapshot.Slots.Select(slot => slot.CardId)));
            Check(snapshot.Slots.Select(slot => slot.Index).SequenceEqual(snapshot.Slots.Select(slot => slot.Index).OrderBy(index => index)),
                "the snapshot must list the slots in their original order");
            foreach (var slot in snapshot.Slots)
                Check(slot.Index >= 0 && slot.Index < beforeSlots.Length
                        && beforeSlots[slot.Index] == slot.CardId + ":" + slot.Premium,
                    "slot " + slot.Index + " must name the card and premium it held before the removal: "
                    + (slot.Index >= 0 && slot.Index < beforeSlots.Length ? beforeSlots[slot.Index] : "out of range"));
            Check(profile.GetDraft(draft.Id).Cards.Count == beforeSlots.Length - 2,
                "the removal must leave only the kept slots");

            int restored = NativeUIProjection.RestoreDeckEditorMissingCards(profile, draft.Id, snapshot.Slots);
            Check(restored == 2, "Undo must put back the two removed slots: " + restored);
            LocalCustomDeck after = profile.GetDraft(draft.Id);
            Check(after.CardEntries.Select(card => card.Id + ":" + card.Premium).SequenceEqual(beforeSlots),
                "Undo must restore the card id, version and slot position of every removed copy: "
                + string.Join(",", after.CardEntries.Select(card => card.Id + ":" + card.Premium)));
            Check(after.Sideboards
                    .Select(board => board.Source + ":" + string.Join(",", board.CardEntries.Select(card => card.Id + ":" + card.Premium)))
                    .SequenceEqual(beforeBoards),
                "Undo must leave every sideboard row as it was");
        });
    }

    // 改动69 B: the editor states the same gap again after Undo - the slot marks, the "cardId xN" rows, the summary
    // line and the remove action all read the one state, so the numbers return to what they were before the removal.
    internal static void DeckEditorRemoveMissingUndo_RestoresTheMissingSummary()
    {
        WithProfile("editor-remove-undo-summary", profile =>
        {
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            var before = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(before.Summary == "此牌库共缺 2 张（2 种卡）",
                "premise: the fixture must state its two missing cards: " + (before.Summary ?? "null"));
            string labelBefore = NativeUIProjection.DeckEditorRemoveMissingLabel(before.Rows);
            Check(labelBefore == "移除缺失卡（2）", "premise: the action states the two missing copies: " + (labelBefore ?? "null"));

            Check(NativeUIProjection.RemoveDeckEditorMissingCards(profile, draft.Id, out var snapshot) == 2,
                "the action must remove the two missing copies");
            var emptied = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(emptied.Rows.Count == 0 && emptied.Summary == null,
                "the emptied deck must state no gap and no summary line");
            Check(NativeUIProjection.DeckEditorUndoRemoveMissingLabel(draft.Id, snapshot) == "撤销移除（2）",
                "the Undo entry must state the slots it will put back: "
                + (NativeUIProjection.DeckEditorUndoRemoveMissingLabel(draft.Id, snapshot) ?? "null"));
            Check(NativeUIProjection.DeckEditorUndoRemoveMissingLabel(draft.Id + 1, snapshot) == null,
                "an Undo snapshot must not be offered on another deck");

            Check(NativeUIProjection.RestoreDeckEditorMissingCards(profile, draft.Id, snapshot.Slots) == 2,
                "Undo must put back the two removed slots");
            var after = NativeUIProjection.DeckEditorMissingStateFor(profile, draft.Id);
            Check(after.Rows.SequenceEqual(before.Rows),
                "the restored deck must name the same missing rows in the same order: " + string.Join(" | ", after.Rows));
            Check(after.Summary == before.Summary,
                "the summary line must return to the number it showed before the removal: " + (after.Summary ?? "null"));
            Check(NativeUIProjection.DeckEditorRemoveMissingLabel(after.Rows) == labelBefore,
                "the remove action must state the original count again after Undo: "
                + (NativeUIProjection.DeckEditorRemoveMissingLabel(after.Rows) ?? "null"));
        });
    }

    // 改动69 C: remove, Undo, remove again takes exactly the same slots and leaves exactly the same deck - the second
    // removal replaces the snapshot, so the two removals are item-for-item identical and nothing is removed twice.
    internal static void DeckEditorRemoveMissingUndo_SecondRemovalIsIdempotent()
    {
        // The pure half: the positions the snapshot names put the original list back together, premium included.
        var entries = new List<LocalDeckCard> { Copy("A"), Copy("B", 1), Copy("C"), Copy("D") };
        var rows = new[] { "A ×1", "C ×1" };
        var kept = NativeUIProjection.DeckEditorEntriesWithoutMissing(entries, rows, out var slots);
        Check(string.Join(",", kept.Select(card => card.Id)) == "B,D",
            "the fixture must keep only the unnamed copies: " + string.Join(",", kept.Select(card => card.Id)));
        Check(slots.Select(slot => slot.Index).SequenceEqual(new[] { 0, 2 }),
            "the snapshot must name the original slot positions: " + string.Join(",", slots.Select(slot => slot.Index)));
        var putBack = NativeUIProjection.DeckEditorEntriesWithRestored(kept, slots);
        Check(putBack.Select(card => card.Id + ":" + card.Premium)
                .SequenceEqual(entries.Select(card => card.Id + ":" + card.Premium)),
            "restoring the named positions must rebuild the original list exactly: "
            + string.Join(",", putBack.Select(card => card.Id + ":" + card.Premium)));

        WithProfile("editor-remove-undo-idempotent", profile =>
        {
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            string before = string.Join(",", profile.GetDraft(draft.Id).CardEntries.Select(card => card.Id + ":" + card.Premium));

            Check(NativeUIProjection.RemoveDeckEditorMissingCards(profile, draft.Id, out var first) == 2,
                "the first action must remove the two missing copies");
            string once = string.Join(",", profile.GetDraft(draft.Id).CardEntries.Select(card => card.Id + ":" + card.Premium));
            Check(NativeUIProjection.RestoreDeckEditorMissingCards(profile, draft.Id, first.Slots) == 2,
                "Undo must put back the two removed slots");
            Check(string.Join(",", profile.GetDraft(draft.Id).CardEntries.Select(card => card.Id + ":" + card.Premium)) == before,
                "Undo must return the deck to its pre-removal list");

            Check(NativeUIProjection.RemoveDeckEditorMissingCards(profile, draft.Id, out var second) == 2,
                "the second action must remove the same two missing copies");
            Check(second.Slots.Select(slot => slot.Index + ":" + slot.CardId + ":" + slot.Premium)
                    .SequenceEqual(first.Slots.Select(slot => slot.Index + ":" + slot.CardId + ":" + slot.Premium)),
                "the second removal must snapshot the same slots as the first: "
                + string.Join(",", second.Slots.Select(slot => slot.Index + ":" + slot.CardId)));
            Check(string.Join(",", profile.GetDraft(draft.Id).CardEntries.Select(card => card.Id + ":" + card.Premium)) == once,
                "the second removal must leave exactly the deck the first removal left");
        });
    }

    // 改动68 A: a marked tile opens THAT card's crafting entry, not the deck's first missing card. Whether a click
    // crafts, keeps the collection jump it had, or says in words why it cannot is one pure decision of the entry's own
    // numbers - its card, whether the collection owns it, the copies the deck still misses, and whether a crafting
    // entry exists - so the suite pins the action and the card without a Unity scene.
    internal static void CollectionMissingEntry_CraftingEntryTargetsTheClickedCard()
    {
        // The clicked card is really craftable, so "has a crafting entry" is a premise the fixtures cannot fake: the
        // craftable set is the shop's standard collection minus core, free, starter and grant-only cards.
        string clicked = LocalCrafting.CraftableCardIds.FirstOrDefault(id => LocalCrafting.GetIneligibility(id) == CraftIneligibility.None
            && string.CompareOrdinal(id, PastCard) > 0);
        Check(clicked != null, "premise: a craftable card must exist to take the crafted entry");
        Check(LocalCrafting.GetIneligibility(clicked) == CraftIneligibility.None,
            "premise: the clicked card must be craftable: " + clicked + " " + LocalCrafting.GetIneligibility(clicked));

        // The deck misses two kinds of card and the lower id sorts first, so a route that fell back to the deck's
        // first missing card would name a neighbour instead of the tile the player clicked.
        var rows = new[] { PastCard + " ×2", clicked + " ×1" };
        Check(NativeUIProjection.PickerPlayFirstMissingCard(rows) == PastCard,
            "premise: another missing card sorts first: " + NativeUIProjection.PickerPlayFirstMissingCard(rows));

        // The card is craftable, so the click opens its crafting entry.
        var plan = NativeUIProjection.CollectionEntryRouteFor(clicked, false, 1, true);
        Check(plan != null, "a marked tile must name a route");
        Check(plan?.Action == NativeUIProjection.CollectionEntryRoute.Crafting,
            "a missing, craftable card must open its crafting entry: " + plan?.Action);
        Check(plan?.CardId == clicked, "the crafting entry must name the clicked card: " + plan?.CardId);
        Check(plan?.CardId != NativeUIProjection.PickerPlayFirstMissingCard(rows),
            "the click must not land on the deck's first missing card: " + plan?.CardId);
        Check(plan?.Message == null, "a crafting entry needs no fallback text: " + (plan?.Message ?? "null"));

        // Two copies missing is still the same card's entry.
        var pair = NativeUIProjection.CollectionEntryRouteFor(clicked, false, 2, true);
        Check(pair?.Action == NativeUIProjection.CollectionEntryRoute.Crafting && pair?.CardId == clicked,
            "two missing copies must open the same card's crafting entry: " + pair?.Action + " " + pair?.CardId);

        // The probe must take this decision and arm exactly that card, and the crafting view is the native right click
        // the card tiles already answer - no second crafting page is built.
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the crafting-entry guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string click = ProbeBody(source, "private static void ClickMissingMark(Actor actor)", "private static long MissingMarkDeckId(");
        Check(click.Contains("CollectionEntryRouteFor(", StringComparison.Ordinal),
            "the click must take the one crafting-entry decision");
        Check(click.Contains("missingCraftCard = ", StringComparison.Ordinal),
            "the click must arm the card whose crafting entry opens");
        string entry = ProbeBody(source, "// 改动68: a marked tile opens that card's own crafting entry",
            "private static void ShowMissingCraftText(");
        Check(entry.Contains("\"OnRightClick\"", StringComparison.Ordinal),
            "the entry must be the native right click a card tile already answers");
        string craft = ProbeBody(source, "private static void ShowMissingCraftingEntry(", "private static void ClickMissingMark(Actor actor)");
        Check(craft.Contains("MissingCraftRightClick.Invoke(", StringComparison.Ordinal),
            "the crafting step must take that right click on the card's own tile");
        Check(craft.Contains("pickerEditorCard = ", StringComparison.Ordinal),
            "a card that is not on the page yet must still reach its own page first");
    }

    // 改动68 B: an owned card keeps exactly the route the click had - the collection, opened at that card. It never
    // enters crafting, so a satisfied tile cannot turn a click into a purchase.
    internal static void CollectionMissingEntry_OwnedCardKeepsTheOldRoute()
    {
        var rows = new[] { UnownedCard + " ×1" };
        var gate = NativeUIProjection.PickerDeckGateFor(true, 1, false);
        Check(NativeUIProjection.PickerCollectionRouteFor(gate) == NativeUIProjection.PickerCollectionRoute.CollectionManager,
            "premise: the marked route is still the 改动50 collection route");
        Check(NativeUIProjection.DeckEditorSlotRouteCard(gate, OwnedCard, rows, false) == null,
            "premise: the owned card names no collection card today");

        var plan = NativeUIProjection.CollectionEntryRouteFor(OwnedCard, true, 0, true);
        Check(plan != null, "an owned tile must still name a route");
        Check(plan?.Action == NativeUIProjection.CollectionEntryRoute.Collection,
            "an owned card must keep the collection route it had: " + plan?.Action);
        Check((plan?.Action == NativeUIProjection.CollectionEntryRoute.Collection)
            == (NativeUIProjection.PickerCollectionRouteFor(gate) == NativeUIProjection.PickerCollectionRoute.CollectionManager),
            "an owned card's route must be the collection branch, unchanged");
        Check(plan?.CardId == OwnedCard, "an owned card must keep its own card: " + plan?.CardId);
        Check(plan?.Message == null, "an owned card needs no text: " + (plan?.Message ?? "null"));

        // Owned wins even when the caller passes a gap and a crafting entry: the collection's own count is what the
        // owner sees, and a click on it never costs anything.
        var ownedWithCount = NativeUIProjection.CollectionEntryRouteFor(OwnedCard, true, 2, true);
        Check(ownedWithCount?.Action == NativeUIProjection.CollectionEntryRoute.Collection,
            "an owned card must not be routed to crafting by a stale gap: " + ownedWithCount?.Action);

        // A tile that misses nothing is no purchase entry either, and a tile with no card names no route at all.
        var satisfied = NativeUIProjection.CollectionEntryRouteFor(UnownedCard, false, 0, true);
        Check(satisfied?.Action == NativeUIProjection.CollectionEntryRoute.Collection,
            "a tile that misses nothing must keep the collection route: " + satisfied?.Action);
        Check(NativeUIProjection.CollectionEntryRouteFor(null, false, 1, true) == null,
            "no card must name no route");
    }

    // 改动68 C: a marked card with no crafting entry (an uncraftable card: free, core, grant-only) says so in words and
    // keeps the collection jump the click already had. It is never a silent no-op.
    internal static void CollectionMissingEntry_NoCraftingEntrySaysSoReadably()
    {
        // 改动96/122: EX1_008 and then every past-season card became Wild-admitted, so the plain-wording fixture is now
        // an Inactive-set card: no crafting entry and no Wild admission.
        const string PlainUncraftable = "BE_044";
        // The fixture is really uncraftable, so "no entry" is a premise, not an assumption.
        Check(!LocalProfile.IsWildAdmittedCard(PlainUncraftable)
            && LocalCrafting.GetIneligibility(PlainUncraftable) != CraftIneligibility.None,
            "premise: a plain uncraftable, non-Wild card: " + LocalCrafting.GetIneligibility(PlainUncraftable));

        var plan = NativeUIProjection.CollectionEntryRouteFor(PlainUncraftable, false, 1, false);
        Check(plan != null, "a marked tile must name a route");
        Check(plan?.Action == NativeUIProjection.CollectionEntryRoute.Fallback,
            "a missing card without a crafting entry must fall back: " + plan?.Action);
        Check(plan?.CardId == PlainUncraftable, "the fallback must still name the clicked card: " + plan?.CardId);
        Check(!string.IsNullOrWhiteSpace(plan?.Message), "the fallback must say why in words, not fail silently");
        Check(plan != null && plan.Message.Contains(PlainUncraftable, StringComparison.Ordinal),
            "the fallback text must name the card: " + (plan?.Message ?? "null"));
        Check(plan?.Message == NativeUIProjection.CollectionEntryNoCraftText(PlainUncraftable, false),
            "there must be one spelling of the fallback text");

        // The probe shows that text to the player and still lands them on the card's collection page.
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the fallback guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string click = ProbeBody(source, "private static void ClickMissingMark(Actor actor)", "private static long MissingMarkDeckId(");
        Check(click.Contains("CollectionEntryRoute.Fallback", StringComparison.Ordinal),
            "the click must handle the no-entry fallback the decision hands it");
        Check(click.Contains("ShowMissingCraftText(", StringComparison.Ordinal),
            "the fallback must show its text, not only log it");
        string text = ProbeBody(source, "private static void ShowMissingCraftText(", "private static void ShowMissingCraftingEntry(");
        Check(text.Contains("m_text", StringComparison.Ordinal) && text.Contains("ShowPopup(", StringComparison.Ordinal),
            "the fallback text must reach a native popup the player can read");
        Check(text.Contains("DialogManager.Get()", StringComparison.Ordinal),
            "the fallback text must use the dialog channel the start refusal already uses");
    }

    // 改动75 A: a row the save can pay for names its own dust price, taken from the same recipe the craft commits
    // (LocalCrafting.TryGetPrice), so the player reads the cost before pressing and no second price table exists.
    internal static void PickerRefusalCraft_EntryNamesItsDustPrice()
    {
        WithProfile("refusal-craft-price", profile =>
        {
            GiveDust(profile);
            MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            const string Message = "This deck is incomplete.";
            var rows = profile.MissingDeckCards(draft.Id);
            var entries = NativeUIProjection.PickerRefusalCraftEntries(profile, rows);
            Check(entries.Count > 0, "premise: a paid save shows at least one entry: " + string.Join(" | ", rows));
            NativeUIProjection.PickerRefusalCraftEntry entry = entries[0];
            int price;
            Check(LocalCrafting.TryGetPrice(entry.CardId, out price, out _), "premise: the row has a recipe: " + entry.CardId);
            Check(entry.Payable, "a paid craft must stay enabled: " + entry.CardId);
            Check(entry.Price == price, "the entry must carry the recipe's price: " + entry.Price + " vs " + price);
            string want = NativeUIProjection.PickerRefusalCraftEntry.Label + "（" + price + " 粉尘）";
            Check(entry.Suffix.Contains(want, StringComparison.Ordinal),
                "the entry must name the dust price: suffix=[" + entry.Suffix + "] want=[" + want + "]");
            string body = NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile);
            Check(body.Split('\n').Any(line => line.Contains(entry.CardId + " ", StringComparison.Ordinal)
                    && line.Contains(want, StringComparison.Ordinal)),
                "the popup row must print the price next to the entry: " + body);
            Check(NativeUIProjection.PickerRefusalCraftTarget(profile, rows, entry.CardId) == entry.CardId,
                "a paid entry must stay a click target");
        });
    }

    // 改动75 B: a recipe the dust cannot pay for still shows its entry, but as a disabled line naming the price and the
    // balance, and it carries no click target: the row stays and nothing is crafted.
    internal static void PickerRefusalCraft_UnpaidRowShowsShortfallAndStays()
    {
        WithProfile("refusal-craft-shortfall", profile =>
        {
            MissingTwoFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            const string Message = "This deck is incomplete.";
            var rows = profile.MissingDeckCards(draft.Id);
            Check(!profile.InfiniteDust && profile.DustBalance == 0, "premise: the save has no dust to pay a craft");
            string first = RowIdOf(rows[0]);
            int price;
            Check(LocalCrafting.TryGetPrice(first, out price, out _), "premise: the row has a recipe: " + first);
            NativeUIProjection.PickerRefusalCraftEntry entry = NativeUIProjection.PickerRefusalCraftEntryFor(profile, rows[0]);
            Check(entry != null && !entry.Payable, "a recipe the dust cannot pay still shows a disabled entry: " + first);
            string want = "粉尘不足：需 " + price + "，现有 0";
            Check(entry.Suffix.Contains(want, StringComparison.Ordinal),
                "the disabled entry must name the price and the balance: suffix=[" + entry.Suffix + "] want=[" + want + "]");
            string body = NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile);
            Check(body.Split('\n').Any(line => line.Contains(first + " ", StringComparison.Ordinal)
                    && line.Contains(want, StringComparison.Ordinal)),
                "the popup row must print the shortfall: " + body);
            Check(NativeUIProjection.PickerRefusalCraftEntries(profile, rows).Count == 0,
                "a disabled entry must not be a clickable entry");
            Check(NativeUIProjection.PickerRefusalCraftTarget(profile, rows, first) == null,
                "a disabled entry must name no craft target");
            NativeUIProjection.PickerRefusalAcquire refused =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, Message, first);
            Check(refused != null && !refused.Acquired, "a disabled entry's click must not craft anything");
            Check(refused.Rows.Count == rows.Count && !refused.Close,
                "a disabled entry's click must keep every row: " + string.Join(" | ", refused.Rows));
        });
    }

    // 改动76 A: an open deck that holds no card at all renders one hint line on the editing surface, naming where its
    // cards come from. The line is a projection of the deck's own entry list, so the editing surface and the suite
    // read one decision: only a deck whose entry list holds no card renders it.
    internal static void DeckEditorEmptyHint_EmptyDeckShowsTheLine()
    {
        var deck = Deck();
        Check(deck.CardEntries.Count == 0, "premise: the fixture deck holds no card: " + deck.CardEntries.Count);
        const string Want = "这个牌库还没有卡牌，去收藏页添加";
        string line = NativeUIProjection.DeckEditorEmptyHint(deck.CardEntries);
        Check(line == Want, "an empty deck must show the empty hint line: " + (line ?? "null"));
        Check(NativeUIProjection.DeckEditorEmptyHint(Array.Empty<LocalDeckCard>()) == Want,
            "the hint must not depend on how the empty entry list is built");
        Check(NativeUIProjection.DeckEditorEmptyHint(null) == null,
            "a deck whose entries cannot be read must not claim to be empty");

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the empty hint guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()",
            "private static void BindMissingMarkTile");
        Check(marking.Contains("DeckEditorEmptyHint(draft.CardEntries)", StringComparison.Ordinal),
            "the editor pass must project the empty hint from the edited deck's own entries");
        Check(marking.Contains("ShowDeckEditorMissingSummary(", StringComparison.Ordinal),
            "the empty hint must render on the editor's existing hint line, not a second control");
    }

    // 改动76 B: a deck that holds a card keeps its rows; the empty hint never replaces a card entry, so the editing
    // surface shows no empty line while there is a card to show, and a deck that misses copies keeps its gap line.
    internal static void DeckEditorEmptyHint_DeckWithCardsKeepsNoLine()
    {
        var deck = Deck(Copy(OwnedCard));
        Check(deck.CardEntries.Count == 1, "premise: the fixture deck holds one card: " + deck.CardEntries.Count);
        Check(NativeUIProjection.DeckEditorEmptyHint(deck.CardEntries) == null,
            "a deck that holds a card must render no empty hint: "
            + (NativeUIProjection.DeckEditorEmptyHint(deck.CardEntries) ?? "null"));
        Check(NativeUIProjection.DeckEditorEmptyHint(Deck(Copy(UnownedCard), Copy(PastCard)).CardEntries) == null,
            "the empty hint must stay away from every deck that holds entries");
        string summary = NativeUIProjection.DeckEditorMissingSummary(new[] { UnownedCard + " ×1" }, false);
        Check(summary != null, "premise: the gap fixture deck misses a copy");

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the non-empty hint guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()",
            "private static void BindMissingMarkTile");
        Check(marking.Contains("state.Summary ??", StringComparison.Ordinal),
            "the existing gap line must keep priority over the empty hint");
    }

// 改动78 A: the empty hint line promises "去收藏页添加", so clicking it must reach the collection. The empty deck
    // reads as an illegal deck (no gap to tally), which the gap line's route refuses, so the click needs its own
    // decision: the line opens the collection exactly when it is on screen.
    internal static void DeckEditorEmptyHintClick_OpensCollectionOnEmptyDeck()
    {
        var empty = Deck();
        Check(NativeUIProjection.DeckEditorEmptyHint(empty.CardEntries) != null, "premise: the fixture deck is empty");
        Check(NativeUIProjection.DeckEditorEmptyHintOpensCollection(empty.CardEntries),
            "clicking the empty hint line of an empty deck must open the collection");
        Check(!NativeUIProjection.DeckEditorEmptyHintOpensCollection(Deck(Copy(OwnedCard)).CardEntries),
            "a deck that holds a card shows no empty line, so its line click must not open the collection");
        Check(!NativeUIProjection.DeckEditorEmptyHintOpensCollection(Deck(Copy(UnownedCard), Copy(PastCard)).CardEntries),
            "a deck with entries keeps its gap rows, so its line click must not open the collection");
        Check(!NativeUIProjection.DeckEditorEmptyHintOpensCollection(null),
            "a deck whose entries cannot be read must not open the collection as if it were empty");
    }

    // 改动78 B: the click handler takes the empty branch before the gap-row route, and the gap-row route stays: a deck
    // that misses copies still opens at its first missing card, and the empty deck opens the collection with no pending
    // card, returning to the editing surface through the same return chain.
    internal static void DeckEditorEmptyHintClick_ClickOpensTheCollection()
    {
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the empty hint click guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string click = ProbeBody(source, "private static void ClickDeckEditorMissingSummary()",
            "private static void ClickMissingMark(Actor actor)");
        Check(click.Contains("DeckEditorEmptyHintOpensCollection(draft.CardEntries)", StringComparison.Ordinal),
            "the line click must ask the empty hint decision about the edited deck's own entries");
        Check(click.Contains("OpenMissingCardEditor(null)", StringComparison.Ordinal),
            "the empty line click must open the collection with no pending card");
        Check(click.Contains("missingMarkReturnPending = true;", StringComparison.Ordinal)
            && click.Contains("missingMarkReturnCard = null;", StringComparison.Ordinal),
            "the empty line click must keep the return chain back to the editing surface");
        Check(click.Contains("CollectionManager", StringComparison.Ordinal),
            "the gap-row route of the line click must stay");
        int empty = click.IndexOf("DeckEditorEmptyHintOpensCollection(", StringComparison.Ordinal);
        int route = click.IndexOf("PickerCollectionRouteFor(", StringComparison.Ordinal);
        Check(empty >= 0 && route > empty,
            "the empty deck branch must come before the gap-row route that refuses it");
    }

// 改动79 A: one Enter answers at most one line. The three lines that share the Return key (the missing summary,
    // the remove entry and the undo entry) name exactly one action, and the summary keeps priority so a stale focus
    // flag on a lower line can never make Return run two actions.
    internal static void DeckEditorLineEnter_PicksExactlyOneLine()
    {
        Check(NativeUIProjection.DeckEditorLineEnterFor(true, true, true) == NativeUIProjection.DeckEditorLineEnter.Summary,
            "the summary line must answer Enter when several lines are marked");
        Check(NativeUIProjection.DeckEditorLineEnterFor(false, true, true) == NativeUIProjection.DeckEditorLineEnter.Remove,
            "the remove entry must answer Enter above the undo entry");
        Check(NativeUIProjection.DeckEditorLineEnterFor(false, false, true) == NativeUIProjection.DeckEditorLineEnter.Undo,
            "the undo entry must answer Enter when it alone is focused");
        Check(NativeUIProjection.DeckEditorLineEnterFor(true, false, false) == NativeUIProjection.DeckEditorLineEnter.Summary,
            "the summary line must answer Enter when it alone is focused");
        Check(NativeUIProjection.DeckEditorLineEnterFor(false, false, false) == NativeUIProjection.DeckEditorLineEnter.None,
            "no focused line must answer no action");
        foreach (bool summary in new[] { false, true })
        foreach (bool remove in new[] { false, true })
        foreach (bool undo in new[] { false, true })
        {
            NativeUIProjection.DeckEditorLineEnter hit = NativeUIProjection.DeckEditorLineEnterFor(summary, remove, undo);
            Check(Enum.IsDefined(typeof(NativeUIProjection.DeckEditorLineEnter), hit),
                "one Enter must name one of the four states only: " + hit);
            Check(!summary || hit == NativeUIProjection.DeckEditorLineEnter.Summary,
                "a focused summary must win over the other lines");
            Check(summary || !remove || hit == NativeUIProjection.DeckEditorLineEnter.Remove,
                "a focused remove entry must win over the undo entry");
            Check(summary || remove || !undo || hit == NativeUIProjection.DeckEditorLineEnter.Undo,
                "a focused undo entry must answer when nothing above it is focused");
            Check(summary || remove || undo || hit == NativeUIProjection.DeckEditorLineEnter.None,
                "no focused line must stay None");
        }
    }

    // 改动79 B: "移除缺失卡（N）" takes the pointer as before and now takes the keyboard too. Rollover hands the
    // keyboard to that line and clears the other two focus flags, so Return answers exactly this entry.
    internal static void DeckEditorRemoveAction_TakesPointerAndKeyboard()
    {
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the remove entry guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string show = ProbeBody(source, "private static void ShowDeckEditorRemoveMissingAction(",
            "private static void HideDeckEditorRemoveMissingAction()");
        Check(show.Length > 0, "premise: the remove entry's show must be readable");
        foreach (string want in new[]
                 {
                     "UIEventType.ROLLOVER", "UIEventType.ROLLOUT",
                     "deckEditorRemoveMissingFocused = true", "deckEditorRemoveMissingFocused = false",
                     "deckEditorMissingSummaryFocused = false", "deckEditorUndoRemoveMissingFocused = false",
                     "BlurMissingMark(missingFocusedTile)",
                 })
        {
            Check(show.Contains(want, StringComparison.Ordinal),
                "the remove entry must take the keyboard on rollover: " + want);
        }
        Check(show.Contains("UIEventType.RELEASE", StringComparison.Ordinal)
            && show.Contains("ClickDeckEditorRemoveMissing()", StringComparison.Ordinal),
            "the remove entry must keep its pointer route");
        string hide = ProbeBody(source, "private static void HideDeckEditorRemoveMissingAction()", "// 改动69: the Undo entry");
        Check(hide.Length > 0, "premise: the remove entry's hide must be readable");
        Check(hide.Contains("deckEditorRemoveMissingFocused = false", StringComparison.Ordinal),
            "a hidden remove entry must give the keyboard back");
    }

    // 改动79 C: "撤销移除（N）" takes the pointer as before and now takes the keyboard too, clearing the summary and
    // the remove focus flags so Return answers exactly this entry.
    internal static void DeckEditorUndoAction_TakesPointerAndKeyboard()
    {
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the undo entry guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string show = ProbeBody(source, "private static void ShowDeckEditorUndoRemoveMissingAction(",
            "private static void HideDeckEditorUndoRemoveMissingAction()");
        Check(show.Length > 0, "premise: the undo entry's show must be readable");
        foreach (string want in new[]
                 {
                     "UIEventType.ROLLOVER", "UIEventType.ROLLOUT",
                     "deckEditorUndoRemoveMissingFocused = true", "deckEditorUndoRemoveMissingFocused = false",
                     "deckEditorRemoveMissingFocused = false", "deckEditorMissingSummaryFocused = false",
                     "BlurMissingMark(missingFocusedTile)",
                 })
        {
            Check(show.Contains(want, StringComparison.Ordinal),
                "the undo entry must take the keyboard on rollover: " + want);
        }
        Check(show.Contains("UIEventType.RELEASE", StringComparison.Ordinal)
            && show.Contains("ClickDeckEditorUndoRemoveMissing()", StringComparison.Ordinal),
            "the undo entry must keep its pointer route");
        string hide = ProbeBody(source, "private static void HideDeckEditorUndoRemoveMissingAction()",
            "private static void ShowDeckEditorTitleCount(");
        Check(hide.Length > 0, "premise: the undo entry's hide must be readable");
        Check(hide.Contains("deckEditorUndoRemoveMissingFocused = false", StringComparison.Ordinal),
            "a hidden undo entry must give the keyboard back");
    }

    // 改动79 D: the editor pass dispatches Return through the one-line decision, so a Return press runs the summary,
    // the remove entry or the undo entry, never two of them. The key check keeps its shape from 改动61, and the pass
    // itself resets no focus flag: the flags are cleared where the lines take and give the keyboard.
    internal static void DeckEditorLineEnter_KeyboardDispatchRunsOneAction()
    {
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the line keyboard guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string marking = ProbeBody(source, "if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Return)",
            "private static void HideDeckEditorMissingMarks()");
        Check(marking.Length > 0, "premise: the editor marking pass must be readable");
        Check(marking.Contains("DeckEditorLineEnterFor(", StringComparison.Ordinal),
            "the Return key must ask the one-line decision");
        Check(marking.Contains("ClickDeckEditorMissingSummary();", StringComparison.Ordinal),
            "the summary line must stay on the Return key");
        Check(marking.Contains("ClickDeckEditorRemoveMissing();", StringComparison.Ordinal),
            "the remove entry must take the Return key");
        Check(marking.Contains("ClickDeckEditorUndoRemoveMissing();", StringComparison.Ordinal),
            "the undo entry must take the Return key");
        Check(marking.Contains("deckEditorMissingSummaryFocused", StringComparison.Ordinal)
            && marking.Contains("UnityEngine.KeyCode.Return", StringComparison.Ordinal)
            && marking.Contains("UnityEngine.KeyCode.KeypadEnter", StringComparison.Ordinal),
            "the Return key check must keep the shape 改动61 gave it");
        Check(!marking.Contains("deckEditorMissingSummaryFocused = false", StringComparison.Ordinal)
            && !marking.Contains("deckEditorRemoveMissingFocused = false", StringComparison.Ordinal)
            && !marking.Contains("deckEditorUndoRemoveMissingFocused = false", StringComparison.Ordinal),
            "三条线的焦点重置只该发生在 ROLLOUT/Hide，键盘分支不许重置它们");
    }

    // 改动77 A: the editing surface's title names the open deck and how full it is, read from the profile as it
    // stands at that moment: the same saved deck with one more card shows the bigger count without reopening the
    // editor. A title with no deck name names no line, so the native title is left as it is.
    internal static void DeckEditorTitleLine_NamesTheDeckAndItsCount()
    {
        WithProfile("title-line", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds.ToArray();
            LocalCustomDeck draft = profile.CreateDraft("Editor title", "HERO_08");
            profile.SaveDraft(draft.Id, "Editor title", "HERO_08", new[] { cards[0] }, draft.SortOrder);
            Check(profile.GetDraft(draft.Id).Cards.Count == 1, "premise: the fixture deck holds one card");
            string one = NativeUIProjection.DeckEditorTitleLineFor(profile, draft.Id);
            Check(one == "Editor title  1/30", "the title must name the deck and its 1/30 fill: " + (one ?? "null"));

            profile.SaveDraft(draft.Id, "Editor title", "HERO_08", new[] { cards[0], cards[1] }, draft.SortOrder);
            Check(profile.GetDraft(draft.Id).Cards.Count == 2, "premise: the same deck gained a card");
            string two = NativeUIProjection.DeckEditorTitleLineFor(profile, draft.Id);
            Check(two == "Editor title  2/30", "the title must follow the deck's new card count: " + (two ?? "null"));

            Check(NativeUIProjection.DeckEditorTitleLine("", 1, 30) == null,
                "a deck name of empty names no title line");
            Check(NativeUIProjection.DeckEditorTitleLine(null, 1, 30) == null,
                "a deck name of null names no title line");
            Check(NativeUIProjection.DeckEditorTitleLine("Editor title", 3, 30) == "Editor title  3/30",
                "the title is the deck name, two spaces and count/size");
        });
    }

    // 改动77 B: no open deck names no title line, so the native title is never overwritten with a count that belongs
    // to no deck. The editor pass reads the same profile helper, not a second tally of its own.
    internal static void DeckEditorTitleLine_NoOpenDeckKeepsTheNativeTitle()
    {
        Check(NativeUIProjection.DeckEditorTitleLineFor(null, 0) == null,
            "a profile of null names no title line");
        Check(NativeUIProjection.DeckEditorTitleLineFor(null, 12) == null,
            "a profile of null names no title line even with a deck id");
        WithProfile("title-none", profile =>
        {
            Check(NativeUIProjection.DeckEditorTitleLineFor(profile, 0) == null,
                "a deck id of zero names no open deck");
            Check(NativeUIProjection.DeckEditorTitleLineFor(profile, -1) == null,
                "a negative deck id names no open deck");
            Check(NativeUIProjection.DeckEditorTitleLineFor(profile, long.MaxValue) == null,
                "a deck the profile does not hold names no title line");
        });

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the title-line guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string marking = ProbeBody(source, "private static void MarkMissingDeckEditorCards()",
            "private static void BindMissingMarkTile");
        Check(marking.Contains("DeckEditorTitleLineFor(Profile,", StringComparison.Ordinal),
            "the editor pass must write its title line from the profile's open deck");
        Check(marking.Contains("ShowDeckEditorTitleCount(", StringComparison.Ordinal),
            "the title line must render on the editor's existing title label, not a second control");
    }

    // 改动86: 改动85 gates the ACQUIRE button on a payable row, but the body is a different decision - a deck whose dust
    // cannot pay any recipe must still print the shortfall, or the feedback 改动75/84 added disappears the moment nothing
    // is payable. The body follows the gate (missing cards), never the dialog.
    internal static void PickerRefusalBody_ZeroPayableRowStillNamesTheDustShortfall()
    {
        WithProfile("refusal-body-zero-payable", profile =>
        {
            MissingTwoFixture(profile);
            const string Message = "This deck is incomplete.";
            var rows = profile.MissingDeckCards(profile.CustomDeck.Id);
            Check(!profile.InfiniteDust && profile.DustBalance == 0, "premise: the save has no dust to pay a craft");
            Check(NativeUIProjection.PickerRefusalCraftEntries(profile, rows).Count == 0,
                "premise: no row is payable");
            string body = NativeUIProjection.PickerRefusalCraftBody(Message, rows, profile);
            Check(body.Contains("粉尘不足", StringComparison.Ordinal),
                "the decorated body must name the shortfall: " + body);
            Check(!Message.Contains("粉尘不足", StringComparison.Ordinal),
                "premise: the raw refusal has no shortfall, so the wording exists only in the decorated body");
            string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
            Check(root != null, "the repository root must be readable for the body guard");
            string source = File.ReadAllText(Path.Combine(root, "plugin/NativeUIProbe.cs"));
            string show = ProbeBody(source, "private static void ShowPickerStartRefusal(",
                "private static AlertPopup OpenPickerRefusal(");
            Check(show.Length > 0, "premise: the picker refusal body is readable");
            Check(show.Contains("gate == NativeUIProjection.PickerDeckGate.MissingCards", StringComparison.Ordinal),
                "the refusal body must be chosen by the gate, not by whether a dialog was found");
            Check(show.Contains("PickerRefusalCraftBody(popupMessage, missing, Profile,", StringComparison.Ordinal),
                "a missing-card refusal must always print the decorated body");
            Check(!show.Contains("dialog == null ? refusal :", StringComparison.Ordinal),
                "the body must not fall back to the raw refusal when no payable row exists");
        });
    }

    // 改动90: the popup opens on the engine's own start refusal ("缺 3 张：AT_004"), which names a count and a first card.
    // Crafting one copy rewrites the body from the rows that are left, but the sentence in front stays the one printed at
    // open: the head still said three cards and AT_004 while the tally below said two and the first row was gone. The
    // popup therefore opens on a stable headline that carries no count and no card, so every recompute reads true; a
    // refusal of any other gate, a placeholder sentence another caller wrote, and null keep their own words.
    internal static void PickerRefusalCraftBody_RecomputesCountAfterCraftWithRealRefusal()
    {
        WithProfile("refusal-body-real-refusal", profile =>
        {
            GiveDust(profile);
            MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            List<string> rows = profile.MissingDeckCards(draft.Id).ToList();
            var gate = NativeUIProjection.PickerDeckGate.MissingCards;
            Check(rows.Count == 3, "premise: the deck misses three cards: " + string.Join(" | ", rows));
            Check(NativeUIProjection.PickerDeckGateFor(profile, true, draft) == gate,
                "premise: the deck's own gate is the missing-copy refusal");
            string refusal = NativeUIProjection.PickerStartRefusal(gate, "Deck", rows);
            Check(refusal != null && refusal.StartsWith("缺 3 张：", StringComparison.Ordinal),
                "premise: the start refusal tallies three cards: " + (refusal ?? "null"));
            string first = NativeUIProjection.PickerPlayFirstMissingCard(rows);
            Check(first != null && refusal.EndsWith(first, StringComparison.Ordinal),
                "premise: the refusal ends with the first missing card: " + (refusal ?? "null"));
            // The real refusal keeps its own words for every other gate, for a placeholder sentence and for null, so the
            // popups this change never touched keep the text they had.
            Check(NativeUIProjection.PickerRefusalStableMessage(gate, "This deck is incomplete.", rows) == "This deck is incomplete.",
                "a placeholder sentence must keep its own words");
            Check(NativeUIProjection.PickerRefusalStableMessage(NativeUIProjection.PickerDeckGate.IllegalDeck, refusal, rows) == refusal,
                "an illegal-deck refusal must keep its own words");
            Check(NativeUIProjection.PickerRefusalStableMessage(gate, null, rows) == null,
                "null must stay null");
            string stable = NativeUIProjection.PickerRefusalStableMessage(gate, refusal, rows);
            Check(stable == NativeUIProjection.PickerPlayTooltipHeadline,
                "the popup headline must carry no count and no card: " + (stable ?? "null"));
            Check(!stable.Contains("缺 3 张", StringComparison.Ordinal) && !stable.Contains(first, StringComparison.Ordinal),
                "the headline must not keep the old count or the old first card: " + stable);
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, stable);
            Check(step != null && step.Acquired && step.CardId == first,
                "the acquire answer must craft the first missing card: " + (step == null ? "null" : step.CardId));
            Check(step.Text.Contains("2 cards missing.", StringComparison.Ordinal),
                "the rebuilt body must tally the two copies left: " + step.Text.Replace("\n", "\\n"));
            Check(!step.Text.Contains("缺 3 张", StringComparison.Ordinal),
                "the rebuilt body must not keep the old count: " + step.Text.Replace("\n", "\\n"));
            string head = step.Text.Split('\n').FirstOrDefault() ?? string.Empty;
            Check(!head.Contains(first, StringComparison.Ordinal),
                "the opening line must not name the card that was just crafted: " + head);
            Check(step.Text.Split(new[] { " Missing: " }, StringSplitOptions.None).Length - 1 == 1,
                "the rebuilt body must print the missing list once: " + step.Text.Replace("\n", "\\n"));
            string nextTarget = NativeUIProjection.PickerRefusalCraftTargetAfterCraft(profile, step.BeforeRows, step.Rows, step.CardId);
            string rebuilt = NativeUIProjection.PickerRefusalCraftBody(stable, step.Rows, profile, nextTarget);
            Check(rebuilt.Contains("2 cards missing.", StringComparison.Ordinal)
                    && !rebuilt.Contains("缺 3 张", StringComparison.Ordinal),
                "the Enter rebuild must read the rows it was handed: " + rebuilt.Replace("\n", "\\n"));
            string rebuiltHead = rebuilt.Split('\n').FirstOrDefault() ?? string.Empty;
            Check(!rebuiltHead.Contains(first, StringComparison.Ordinal),
                "the Enter rebuild's opening line must not name the crafted card: " + rebuiltHead);
            Check(rebuilt.Split(new[] { " Missing: " }, StringSplitOptions.None).Length - 1 == 1,
                "the Enter rebuild must print the missing list once: " + rebuilt.Replace("\n", "\\n"));
        });
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the stable-message guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string show = ProbeBody(source, "private static void ShowPickerStartRefusal(",
            "private static AlertPopup OpenPickerRefusal(");
        Check(show.Contains("PickerRefusalStableMessage(gate, refusal, missing)", StringComparison.Ordinal),
            "the popup must open on the stable headline, not on the raw refusal");
        Check(show.Contains("pickerRefusalMessage = popupMessage;", StringComparison.Ordinal),
            "every later rebuild must read the stable headline");
        Check(!show.Contains("pickerRefusalMessage = refusal;", StringComparison.Ordinal),
            "the raw refusal must not be kept for the rebuilds");
    }

    // 改动91: the CONFIRM answer runs the shared projection on the popup's body. 改动90 gave the popup the stable headline
    // but the answer still handed AcquireMissingCopyForPopup the raw refusal, so the shared step.Text carried the count and
    // first card printed at open; the popup only looked right because the keyboard rebuild overwrote it in place. The answer
    // now passes the stable headline. Two saves with the same deck keep the two calls apart: the first call crafts, so a
    // second call on the same save would craft the next row and not compare the same card.
    internal static void PickerRefusalCraftBody_ConfirmCallbackUsesStableHeadline()
    {
        string rawText = null;
        string stableText = null;
        string first = null;
        WithProfile("refusal-confirm-raw", profile =>
        {
            GiveDust(profile);
            MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            List<string> rows = profile.MissingDeckCards(draft.Id).ToList();
            Check(rows.Count == 3, "premise: the deck misses three cards: " + string.Join(" | ", rows));
            string refusal = NativeUIProjection.PickerStartRefusal(NativeUIProjection.PickerDeckGate.MissingCards, "Deck", rows);
            first = NativeUIProjection.PickerPlayFirstMissingCard(rows);
            Check(first != null && refusal.StartsWith("缺 3 张：", StringComparison.Ordinal),
                "premise: the raw refusal tallies three cards: " + (refusal ?? "null"));
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, refusal);
            Check(step != null && step.Acquired && step.CardId == first,
                "premise: the raw refusal crafts the first missing card: " + (step == null ? "null" : step.CardId));
            rawText = step.Text;
            Check(rawText.Contains("缺 3 张", StringComparison.Ordinal) && rawText.Contains(first, StringComparison.Ordinal),
                "premise: the raw refusal's step keeps the old count and first card: " + rawText.Replace("\n", "\\n"));
        });
        WithProfile("refusal-confirm-stable", profile =>
        {
            GiveDust(profile);
            MissingThreeFixture(profile);
            LocalCustomDeck draft = profile.CustomDeck;
            List<string> rows = profile.MissingDeckCards(draft.Id).ToList();
            Check(rows.Count == 3, "premise: the deck misses three cards: " + string.Join(" | ", rows));
            string refusal = NativeUIProjection.PickerStartRefusal(NativeUIProjection.PickerDeckGate.MissingCards, "Deck", rows);
            string stable = NativeUIProjection.PickerRefusalStableMessage(NativeUIProjection.PickerDeckGate.MissingCards, refusal, rows);
            Check(stable == NativeUIProjection.PickerPlayTooltipHeadline,
                "premise: the popup opens on the stable headline: " + (stable ?? "null"));
            NativeUIProjection.PickerRefusalAcquire step =
                NativeUIProjection.AcquireMissingCopyForPopup(profile, draft.Id, stable);
            Check(step != null && step.Acquired && step.CardId == first,
                "the stable answer must craft the same first card as the raw one: "
                    + (step == null ? "null" : step.CardId) + " expected " + first);
            stableText = step.Text;
        });
        Check(rawText != null && stableText != null && first != null, "premise: both saves answered with a body");
        Check(stableText.StartsWith(NativeUIProjection.PickerPlayTooltipHeadline, StringComparison.Ordinal),
            "the confirm answer's body must open on the stable headline: " + stableText.Replace("\n", "\\n"));
        Check(!stableText.Contains("缺 3 张", StringComparison.Ordinal),
            "the confirm answer's body must not keep the old count: " + stableText.Replace("\n", "\\n"));
        Check(!stableText.Contains(first, StringComparison.Ordinal),
            "the confirm answer's body must not name the card it just crafted: " + stableText.Replace("\n", "\\n"));
        Check(stableText.Split(new[] { " Missing: " }, StringSplitOptions.None).Length - 1 == 1,
            "the confirm answer's body must print the missing list once: " + stableText.Replace("\n", "\\n"));
        Check(!string.Equals(rawText, stableText, StringComparison.Ordinal),
            "premise: the two calls must be told apart by their message");

        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the confirm-answer guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string show = ProbeBody(source, "private static void ShowPickerStartRefusal(",
            "private static AlertPopup OpenPickerRefusal(");
        Check(show.Length > 0, "premise: the picker refusal body is readable");
        Check(show.Contains("AcquireMissingCopyForPopup(Profile, deckId, popupMessage, pickerRefusalCraftTarget)",
                StringComparison.Ordinal),
            "the CONFIRM answer must run the shared projection on the stable headline, not on the raw refusal");
        Check(!show.Contains("AcquireMissingCopyForPopup(Profile, deckId, refusal,", StringComparison.Ordinal),
            "the raw refusal must not reach the shared projection");
    }

    internal static void Run()
    {
        PickerPlayTooltip_MissingCardsNamesThreeAndTheTotal();
        PickerPlayTooltip_CompleteDeckKeepsNoTooltip();
        PickerPlayTooltip_NativeEntryReadsTheProjection();
        MissingDeckCardRefusal_NoMissingCardsKeepsMessage();
        MissingDeckCardList_OneRowPerCardWithTotal();
        MissingDeckCardList_SortsByCardId();
        MissingDeckCardRefusal_OneCardPerLine();
        MissingDeckCardRefusal_SingleCardStaysOnOneLine();
        MissingDeckCardRefusal_CountsShareOneRightEdge();
        MissingDeckCardRefusal_EndsWithMissingTotal();
        MissingCardRefusal_RowsReadInCardIdOrder();
        PickerStart_WildDeckWithUnownedCardRefusesStart();
        PickerStart_CompletedDeckEnablesPlay();
        PickerStart_StartPickedTakesItsRefusalFromTheOneGate();
        PickerStartRefusal_MissingCopiesNamesTheCountAndFirstCard();
        PickerStartRefusal_FormatRefusedCardSaysFormatNotMissing();
        PickerPlayLabel_MissingThreeNamesTheCount();
        PickerCollectionRoute_MissingCardsOpensAtTheFirstMissingCard();
        PickerCollectionRoute_CompletedDeckHasNoEntry();
        CollectionEntries_WildMissingCardsAreMarked();
        CollectionEntries_OwnedCardsKeepNoMark();
        CollectionEntries_CompletedCardsLoseTheMark();
        CollectionMissingMark_CompletingTheCardRefreshesTheSameSession();
        CollectionMissingMark_TwoDemandedZeroOwnedSaysTwo();
        CollectionMissingMark_TwoDemandedOneOwnedSaysOne();
        CollectionMissingMark_SatisfiedDemandKeepsNoMark();
        CollectionMissingMark_KeepsTheBooleanViewAndTheWildChannel();
        CollectionMissingMark_NativeTilesReadTheDeckCopyCount();
        CollectionMissingMarkHint_StatesTheClickAndKeepsTheRoute();
        CollectionMissingMarkHint_NoGapKeepsNoHintAndNoJump();
        CollectionMissingMarkHint_NativeTileReadsTheProjection();
        CollectionMissingKey_FocusableOnlyForGapTiles();
        CollectionMissingKey_EnterTakesTheSameRouteAsTheClick();
        CollectionMissingKey_CompletedTileDropsFocusAndAction();
        CollectionMissingKey_KeypadEnterTakesTheSameActivation();
        CollectionMissingKey_RepeatedEnterCannotArmAnotherCard();
        CollectionMissingKey_EnterWithHintShownClearsHintAndRoutes();
        DeckEditorSlot_TwoDemandedZeroOwnedSaysTwo();
        DeckEditorSlot_TwoDemandedOneOwnedSaysOne();
        DeckEditorSlot_SatisfiedDemandKeepsNoMark();
        DeckEditorMissingMark_NativeSlotsReadTheProjection();
        DeckEditorSlotClick_RoutesTheCollectionAtTheClickedCard();
        DeckEditorSlotClick_UnmarkedSlotStaysInTheEditor();
        DeckEditorMissingSummary_ThreeCopiesTwoKindsSaysBoth();
        DeckEditorMissingSummary_NoGapRendersNoLine();
        DeckEditorMissingSummaryKey_EnterRoutesTheFirstMissingCard();
        DeckEditorMissingSummaryKey_NoGapRoutesNoCard();
        DeckEditorMissingRefresh_AcquiringOneCopyDropsTheSlotCount();
        DeckEditorMissingRefresh_FillingEveryCopyDropsTheSummaryLine();
        DeckEditorFocusReturn_FromSlotLandsBackOnThatSlot();
        DeckEditorFocusReturn_FromSummaryLandsOnFirstMissingSlot();
        CollectionJumpClear_LeftoverSearchIsDroppedBeforeTheJump();
        CollectionJumpClear_NoLeftoverKeepsTheJumpAsItWas();
        PickerRefusalDialog_DefaultFocusIsTheAcquireButton();
        PickerRefusalDialog_NoPayableRowHasNoAcquireButton();
        PickerRefusalDialog_EscapeClosesWithoutChangingSelection();
        DeckEditorRemoveMissing_ClearsGapsAndKeepsOwnedCards();
        DeckEditorRemoveMissing_ClearsMarksAndSummaryLine();
        DeckEditorRemoveMissing_NoGapShowsNoAction();
        DeckEditorRemoveMissingUndo_RestoresEverySlotInPlace();
        DeckEditorRemoveMissingUndo_RestoresTheMissingSummary();
        DeckEditorRemoveMissingUndo_SecondRemovalIsIdempotent();
        CollectionMissingEntry_CraftingEntryTargetsTheClickedCard();
        CollectionMissingEntry_OwnedCardKeepsTheOldRoute();
        CollectionMissingEntry_NoCraftingEntrySaysSoReadably();
        PickerRefusalAcquire_OnePressDropsOnlyTheNamedRow();
        PickerRefusalAcquire_LastCopyClosesThePopup();
        PickerRefusalAcquire_UnpaidCraftKeepsTheRow();
        PickerRefusalClose_OneGapLeftKeepsThePopupOpen();
        PickerRefusalClose_HandsTheKeyboardBackToTheCompletedSlot();
        PickerRefusalCraft_VisibleEntryCraftsThatRow();
        PickerRefusalAcquire_NoPayableRowNeverCraftsAnUnpayableCard();
        PickerRefusalCraft_UnpayableOrIneligibleRowKeepsNoEntry();
        PickerRefusalCraft_RowCraftLeavesTheListAndKeepsTheTally();
        PickerRefusalCraft_LastRowClosesAndReturnsFocus();
        PickerRefusalCraft_RowLeavesTheMissingSetAtOnce();
        PickerRefusalCraftTarget_AfterCraftContinuesForwardInsteadOfFirst();
        PickerRefusalCraft_LastRowClosesThroughThePopupClose();
        PickerRefusalCraft_EntryNamesItsDustPrice();
        PickerRefusalCraft_UnpaidRowShowsShortfallAndStays();
        PickerRefusalKeyboard_CanCycleTheCraftTargetRow();
        PickerRefusalBody_ZeroPayableRowStillNamesTheDustShortfall();
        PickerRefusalCraftBody_RecomputesCountAfterCraftWithRealRefusal();
        PickerRefusalCraftBody_ConfirmCallbackUsesStableHeadline();
        PickerRefusalKeyboard_CycleRebuildsBodyFromRawMessage();
        PickerRefusalCraftTarget_IsVisibleInTheRebuiltBody();
        PickerRefusalCraftTarget_OpeningBodyMarksTheDefaultEnterRow();
        PickerRefusalKeyboard_CraftKeepsKeyboardArmedAndMarksNextTarget();
        PickerRefusalAcquire_ExhaustedPayableRowsLeaveNoLiveAcquireKey();
        PickerRefusalCraft_ExhaustedPayableRowsCloseImmediatelyAndHandBackFocus();
        PickerRefusalCraft_ExhaustedPayableRowsCloseImmediatelyRedPhase();
        DeckEditorEmptyHint_EmptyDeckShowsTheLine();
        DeckEditorEmptyHint_DeckWithCardsKeepsNoLine();
        DeckEditorEmptyHintClick_OpensCollectionOnEmptyDeck();
        DeckEditorEmptyHintClick_ClickOpensTheCollection();
        DeckEditorLineEnter_PicksExactlyOneLine();
        DeckEditorRemoveAction_TakesPointerAndKeyboard();
        DeckEditorUndoAction_TakesPointerAndKeyboard();
        DeckEditorLineEnter_KeyboardDispatchRunsOneAction();
        DeckEditorTitleLine_NamesTheDeckAndItsCount();
        DeckEditorTitleLine_NoOpenDeckKeepsTheNativeTitle();
    }
}