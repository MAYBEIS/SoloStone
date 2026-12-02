// 改动44: the deck picker's Play entry itself says how far an incomplete deck is from playable, before any click.
internal static class PickerPlayEntryChecks
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    private const string NativeLabel = "Play";
    // AT_004 is a manifest Past card: Wild admits it, so it is owned at deck start.
    private const string PastCard = "AT_004";
    // EX1_287 is Standard and unowned in a fresh profile: exactly one missing copy.
    private const string UnownedCard = "CATA_452";
    // EX1_008 is owned by the starter collection.
    private const string OwnedCard = "EX1_008";

    private static void WithProfile(string name, Action<LocalProfile> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-pickerplay-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, name + ".xml"))) body(profile);
        }
        finally { Directory.Delete(root, true); }
    }

    // (1) A complete deck keeps the native label and stays startable.
    internal static void PickerPlay_CompleteDeckKeepsTheEntry()
    {
        WithProfile("complete", profile =>
        {
            profile.SaveDeck("Picker play", "HERO_08", CompleteDeckFixtures.StandardMage(profile));
            LocalCustomDeck draft = profile.CustomDeck;
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(missing == 0, "a complete deck must miss no card: " + missing);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(NativeUIProjection.PickerPlayLabel(NativeLabel, gate, missing) == NativeLabel,
                "a complete deck must keep the native label: " + NativeUIProjection.PickerPlayLabel(NativeLabel, gate, missing));
            Check(NativeUIProjection.PickerPlayEnabled(gate), "a complete deck must let Play start the match");
        });
    }

    // (2) A Wild deck missing one card names the count on the button; the entry stays clickable, but a click never
    // starts the match (it opens the collection instead).
    internal static void PickerPlay_IncompleteDeckSaysHowManyAndDoesNotStart()
    {
        WithProfile("incomplete", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds;
            CompleteDeckFixtures.Own(profile, cards);
            cards[0] = PastCard;      // Wild-admitted, owned at deck start
            cards[1] = UnownedCard;   // Standard and unowned: the one missing copy
            profile.SaveDeck("Picker wild", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(missing == 1, "the fixture must miss exactly one copy: " + missing);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(NativeUIProjection.PickerPlayLabel(NativeLabel, gate, missing) == NativeLabel + "（缺 1 张）",
                "the Play label must carry the missing count: " + NativeUIProjection.PickerPlayLabel(NativeLabel, gate, missing));
            Check(!NativeUIProjection.PickerPlayEnabled(gate), "an incomplete deck must not start the match from Play");
        });
    }

    // (3) Completing the same saved deck clears the suffix and gives the entry back.
    internal static void PickerPlay_CompletedDeckClearsTheEntry()
    {
        WithProfile("restored", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds;
            CompleteDeckFixtures.Own(profile, cards);
            cards[0] = PastCard;
            cards[1] = UnownedCard;
            profile.SaveDeck("Picker wild", "HERO_08", cards);
            long id = profile.CustomDeck.Id;
            Check(!NativeUIProjection.PickerPlayEnabled(NativeUIProjection.PickerDeckGateFor(profile, true, profile.CustomDeck)),
                "the fixture must start with the match blocked");

            cards[1] = OwnedCard;     // the same saved deck, now owning every copy
            profile.SaveDeck("Picker wild", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;
            Check(draft.Id == id, "the fixture must complete the same saved deck: " + draft.Id);
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(missing == 0, "the completed deck must miss no card: " + missing);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(NativeUIProjection.PickerPlayLabel(NativeLabel, gate, missing) == NativeLabel,
                "the suffix must be gone: " + NativeUIProjection.PickerPlayLabel(NativeLabel, gate, missing));
            Check(NativeUIProjection.PickerPlayEnabled(gate), "the completed deck must give the start back");
        });
    }

    // 改动45: a deck that misses copies sends the Play click into the collection, at the first missing card,
    // instead of leaving the greyed entry dead behind the refusal.
    internal static void PickerPlay_MissingDeckOpensTheEditor()
    {
        WithProfile("editor", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds;
            CompleteDeckFixtures.Own(profile, cards);
            cards[0] = PastCard;      // Wild-admitted, owned at deck start
            cards[1] = UnownedCard;   // Standard and unowned: the one missing copy
            profile.SaveDeck("Picker wild", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(missing == 1, "the fixture must miss exactly one copy: " + missing);
            Check(NativeUIProjection.PickerPlayRouteFor(NativeUIProjection.PickerDeckGateFor(profile, true, draft))
                    == NativeUIProjection.PickerPlayRoute.Editor,
                "a deck that misses copies must send Play into the collection");
            var rows = profile.MissingDeckCards(draft.Id);
            Check(NativeUIProjection.PickerPlayFirstMissingCard(rows) == UnownedCard,
                "the editor must open at the one missing card: " + NativeUIProjection.PickerPlayFirstMissingCard(rows));
        });
    }

    // (2b) A complete deck keeps the start path and names no card to open.
    internal static void PickerPlay_CompleteDeckStartsTheMatch()
    {
        WithProfile("start", profile =>
        {
            profile.SaveDeck("Picker play", "HERO_08", CompleteDeckFixtures.StandardMage(profile));
            LocalCustomDeck draft = profile.CustomDeck;
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(missing == 0, "a complete deck must miss no card: " + missing);
            Check(NativeUIProjection.PickerPlayRouteFor(NativeUIProjection.PickerDeckGateFor(profile, true, draft))
                    == NativeUIProjection.PickerPlayRoute.Start,
                "a complete deck must keep the start path");
            Check(NativeUIProjection.PickerPlayFirstMissingCard(profile.MissingDeckCards(draft.Id)) == null,
                "a complete deck must name no first missing card");
        });
    }

    // (2c) The opened card is the lowest card id of the list, whatever order the rows arrive in, and blank rows
    // name no card (the same reading the refusal list uses).
    internal static void PickerPlay_FirstMissingCardReadsInCardIdOrder()
    {
        string first = NativeUIProjection.PickerPlayFirstMissingCard(new[] { "ZZZ_002 ×1", " ", "EX1_287 ×1", "AAA_001 ×2" });
        Check(first == "AAA_001", "the first missing card must be the lowest card id: " + first);
        Check(NativeUIProjection.PickerPlayFirstMissingCard(null) == null, "no rows must name no card");
    }

    // 改动46: the click route is a pure function of "a deck is selected" and the missing count, so a null selection
    // cannot fall through to the start gate (ValidateNative(null) used to put the whole probe into Blocked), and a deck
    // that misses copies can never take the start path.
    internal static void PickerPlay_NoSelectedDeckDoesNotStart()
    {
        Check(NativeUIProjection.PickerPlayStepFor(NativeUIProjection.PickerDeckGateFor(false, 0, true))
                == NativeUIProjection.PickerPlayStep.None,
            "no selected deck must leave the click alone, even with nothing missing");
        Check(NativeUIProjection.PickerPlayStepFor(NativeUIProjection.PickerDeckGateFor(false, 3, false))
                == NativeUIProjection.PickerPlayStep.None,
            "no selected deck must not open the editor for a count it cannot measure");
        Check(NativeUIProjection.PickerPlayStepFor(NativeUIProjection.PickerDeckGateFor(true, 0, true))
                == NativeUIProjection.PickerPlayStep.Start,
            "a selected complete deck must keep the start path");
        Check(NativeUIProjection.PickerPlayStepFor(NativeUIProjection.PickerDeckGateFor(true, 2, false))
                == NativeUIProjection.PickerPlayStep.Editor,
            "a selected deck that misses copies must open the collection, never start");
    }

    // 改动47: whether the pending editor card survives a tick of ShowEditorCard is one pure function, so the rule
    // "clear only once the collection really jumped" (and its retry budget and fault branch) is pinned here instead of
    // by reading a call site that only the net48 client build compiles.
    internal static void PickerEditor_ClearsOnlyAfterTheJump()
    {
        Check(NativeUIProjection.PickerEditorKeepsPending(true, false, false, false),
            "a card page that did not jump must keep the pending card for the next frame");
        Check(!NativeUIProjection.PickerEditorKeepsPending(true, true, false, false),
            "a successful card-page jump must clear the pending card");
        Check(NativeUIProjection.PickerEditorKeepsPending(false, true, false, false),
            "a view that is not the card pages must keep the pending card, whatever the jump said");
        Check(!NativeUIProjection.PickerEditorKeepsPending(false, false, true, false),
            "a card still unresolved past the retry budget must clear, whatever the view");
        Check(!NativeUIProjection.PickerEditorKeepsPending(false, false, false, true),
            "a throwing page call must clear instead of retrying");
    }

    internal static void Run()
    {
        PickerPlay_CompleteDeckKeepsTheEntry();
        Console.WriteLine("PASS picker Play entry keeps the native label and stays startable on a complete deck");
        PickerPlay_IncompleteDeckSaysHowManyAndDoesNotStart();
        Console.WriteLine("PASS picker Play entry names one missing copy and never starts the match");
        PickerPlay_CompletedDeckClearsTheEntry();
        Console.WriteLine("PASS picker Play entry clears the suffix once the same deck is complete");
        PickerPlay_MissingDeckOpensTheEditor();
        Console.WriteLine("PASS a deck missing one copy sends Play into the collection at its missing card");
        PickerPlay_CompleteDeckStartsTheMatch();
        Console.WriteLine("PASS a complete deck keeps the start path and names no card to open");
        PickerPlay_FirstMissingCardReadsInCardIdOrder();
        Console.WriteLine("PASS the opened card is the lowest missing card id");
        PickerPlay_NoSelectedDeckDoesNotStart();
        Console.WriteLine("PASS a click with no selected deck neither starts nor opens the editor");
        PickerEditor_ClearsOnlyAfterTheJump();
        Console.WriteLine("PASS the pending editor card clears only after a real jump, its budget or a fault");
    }
}