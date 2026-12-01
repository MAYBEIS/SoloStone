// 改动48: the deck picker has one gate for its three visible outcomes (start / missing copies / illegal deck), so
// the entry, the click route and the refusal popup can never disagree again.
internal static class PickerDeckGateChecks
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    private const string NativeLabel = "Play";
    // AT_004 is a manifest Past card: Wild admits it, so it is owned at deck start.
    private const string PastCard = "AT_004";
    // CATA_452 is Standard and unowned in a fresh profile: exactly one missing copy.
    private const string UnownedCard = "CATA_452";

    private static void WithProfile(string name, Action<LocalProfile> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-pickergate-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, name + ".xml"))) body(profile);
        }
        finally { Directory.Delete(root, true); }
    }

    // (1) A complete, legal deck is Start: the entry is not greyed and carries no reason suffix.
    internal static void PickerGate_CompleteDeckIsStart()
    {
        WithProfile("complete", profile =>
        {
            profile.SaveDeck("Gate complete", "HERO_08", CompleteDeckFixtures.StandardMage(profile));
            LocalCustomDeck draft = profile.CustomDeck;
            Check(profile.IsDeckComplete(draft.Id), "the fixture must be a complete, legal deck");
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(gate == NativeUIProjection.PickerDeckGate.Start, "a complete deck must be Start: " + gate);
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(missing == 0, "a complete deck must miss no card: " + missing);
            Check(NativeUIProjection.PickerPlayLabel(NativeLabel, gate, missing) == NativeLabel,
                "a complete deck must keep the native label: " + NativeUIProjection.PickerPlayLabel(NativeLabel, gate, missing));
            Check(NativeUIProjection.PickerPlayEnabled(gate), "a complete deck must let Play start the match");
            Check(NativeUIProjection.PickerPlayStepFor(gate) == NativeUIProjection.PickerPlayStep.Start,
                "a complete deck must route Play to the match");
        });
    }

    // (2) One missing copy is MissingCards: the suffix names the count and a click never starts the match.
    internal static void PickerGate_MissingCopyIsMissingCards()
    {
        WithProfile("missing", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds;
            CompleteDeckFixtures.Own(profile, cards);
            cards[0] = PastCard;      // Wild-admitted, owned at deck start
            cards[1] = UnownedCard;   // Standard and unowned: the one missing copy
            profile.SaveDeck("Gate missing", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(missing == 1, "the fixture must miss exactly one copy: " + missing);
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(gate == NativeUIProjection.PickerDeckGate.MissingCards, "a missing copy must be MissingCards: " + gate);
            Check(NativeUIProjection.PickerPlayLabel(NativeLabel, gate, missing) == NativeLabel + "（缺 1 张）",
                "the Play label must carry the missing count: " + NativeUIProjection.PickerPlayLabel(NativeLabel, gate, missing));
            Check(!NativeUIProjection.PickerPlayEnabled(gate), "a deck missing a copy must not start the match from Play");
            Check(NativeUIProjection.PickerPlayStepFor(gate) == NativeUIProjection.PickerPlayStep.Editor,
                "a deck missing a copy must route Play to the editor");
        });
    }

    // (3) The gap this fixes: a deck that misses no copy but is not legal is IllegalDeck, so the entry is refused
    // with its own reason instead of looking startable and only failing in the popup after the click.
    internal static void PickerGate_IllegalDeckIsNotStart()
    {
        WithProfile("illegal", profile =>
        {
            // A saved draft of 29 owned mage cards: every copy is owned (missing == 0) but the deck is not 30 cards,
            // so PlayableDeck rejects it ("Invalid local deck").
            LocalCustomDeck created = profile.CreateDraft("Gate illegal", "HERO_08");
            var cards = LocalDecks.Get("mage").CardIds;
            CompleteDeckFixtures.Own(profile, cards);
            cards = cards.Take(29).ToList();
            profile.SaveDraft(created.Id, "Gate illegal", "HERO_08", cards, 0);
            LocalCustomDeck draft = profile.GetDraft(created.Id);
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(missing == 0, "the fixture must miss no copy at all: " + missing);
            Check(!profile.IsDeckComplete(draft.Id), "the fixture must be an illegal deck");
            var gate = NativeUIProjection.PickerDeckGateFor(profile, true, draft);
            Check(gate == NativeUIProjection.PickerDeckGate.IllegalDeck, "an illegal deck must be IllegalDeck: " + gate);
            Check(!NativeUIProjection.PickerPlayEnabled(gate), "an illegal deck must not start the match from Play");
            Check(NativeUIProjection.PickerPlayStepFor(gate) == NativeUIProjection.PickerPlayStep.Editor,
                "an illegal deck must route Play to the editor");
            string label = NativeUIProjection.PickerPlayLabel(NativeLabel, gate, missing);
            Check(label != NativeLabel, "an illegal deck must say why on the entry: " + label);
            Check(label.IndexOf("缺", StringComparison.Ordinal) < 0, "an illegal deck must not read as a missing-copy deck: " + label);
        });
    }

    // (4) The pure gate keeps the three states apart and has no route without a selection.
    internal static void PickerGate_StatesAndPriority()
    {
        Check(NativeUIProjection.PickerDeckGateFor(false, 0, true) == NativeUIProjection.PickerDeckGate.NoSelection,
            "no selection must be NoSelection even for a complete deck");
        Check(NativeUIProjection.PickerDeckGateFor(false, 2, false) == NativeUIProjection.PickerDeckGate.NoSelection,
            "no selection wins over both refusals");
        Check(NativeUIProjection.PickerDeckGateFor(true, 2, false) == NativeUIProjection.PickerDeckGate.MissingCards,
            "missing copies win over the illegal state");
        Check(NativeUIProjection.PickerDeckGateFor(true, 0, false) == NativeUIProjection.PickerDeckGate.IllegalDeck,
            "a legal-by-copies deck that is not complete is illegal");
        Check(NativeUIProjection.PickerDeckGateFor(true, 0, true) == NativeUIProjection.PickerDeckGate.Start,
            "a complete deck is Start");
        Check(NativeUIProjection.PickerPlayStepFor(NativeUIProjection.PickerDeckGate.NoSelection) == NativeUIProjection.PickerPlayStep.None,
            "no selection must have no Play route");
    }

    internal static void Run()
    {
        PickerGate_CompleteDeckIsStart();
        PickerGate_MissingCopyIsMissingCards();
        PickerGate_IllegalDeckIsNotStart();
        PickerGate_StatesAndPriority();
        Console.WriteLine("PickerDeckGateChecks: 4 checks passed");
    }
}