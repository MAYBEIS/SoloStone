// 改动44: the deck picker's Play entry itself says how far an incomplete deck is from playable, before any click.
internal static class PickerPlayEntryChecks
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    private const string NativeLabel = "Play";
    // AT_004 is a manifest Past card: Wild admits it, so it is owned at deck start.
    private const string PastCard = "AT_004";
    // EX1_287 is Standard and unowned in a fresh profile: exactly one missing copy.
    private const string UnownedCard = "EX1_287";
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
            profile.SaveDeck("Picker play", "HERO_08", LocalDecks.Get("mage").CardIds);
            LocalCustomDeck draft = profile.CustomDeck;
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(missing == 0, "a complete deck must miss no card: " + missing);
            Check(NativeUIProjection.PickerPlayLabel(NativeLabel, missing) == NativeLabel,
                "a complete deck must keep the native label: " + NativeUIProjection.PickerPlayLabel(NativeLabel, missing));
            Check(NativeUIProjection.PickerPlayEnabled(missing), "a complete deck must leave the Play entry usable");
        });
    }

    // (2) A Wild deck missing one card names the count on the button and cannot be started from it.
    internal static void PickerPlay_IncompleteDeckSaysHowManyAndLocks()
    {
        WithProfile("incomplete", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds;
            cards[0] = PastCard;      // Wild-admitted, owned at deck start
            cards[1] = UnownedCard;   // Standard and unowned: the one missing copy
            profile.SaveDeck("Picker wild", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(missing == 1, "the fixture must miss exactly one copy: " + missing);
            Check(NativeUIProjection.PickerPlayLabel(NativeLabel, missing) == NativeLabel + "（缺 1 张）",
                "the Play label must carry the missing count: " + NativeUIProjection.PickerPlayLabel(NativeLabel, missing));
            Check(!NativeUIProjection.PickerPlayEnabled(missing), "an incomplete deck must leave the Play entry unusable");
        });
    }

    // (3) Completing the same saved deck clears the suffix and gives the entry back.
    internal static void PickerPlay_CompletedDeckClearsTheEntry()
    {
        WithProfile("restored", profile =>
        {
            var cards = LocalDecks.Get("mage").CardIds;
            cards[0] = PastCard;
            cards[1] = UnownedCard;
            profile.SaveDeck("Picker wild", "HERO_08", cards);
            long id = profile.CustomDeck.Id;
            Check(!NativeUIProjection.PickerPlayEnabled(NativeUIProjection.PickerMissingCards(profile, profile.CustomDeck)),
                "the fixture must start incomplete");

            cards[1] = OwnedCard;     // the same saved deck, now owning every copy
            profile.SaveDeck("Picker wild", "HERO_08", cards);
            LocalCustomDeck draft = profile.CustomDeck;
            Check(draft.Id == id, "the fixture must complete the same saved deck: " + draft.Id);
            int missing = NativeUIProjection.PickerMissingCards(profile, draft);
            Check(missing == 0, "the completed deck must miss no card: " + missing);
            Check(NativeUIProjection.PickerPlayLabel(NativeLabel, missing) == NativeLabel,
                "the suffix must be gone: " + NativeUIProjection.PickerPlayLabel(NativeLabel, missing));
            Check(NativeUIProjection.PickerPlayEnabled(missing), "the completed deck must give the Play entry back");
        });
    }

    internal static void Run()
    {
        PickerPlay_CompleteDeckKeepsTheEntry();
        Console.WriteLine("PASS picker Play entry keeps the native label and stays usable on a complete deck");
        PickerPlay_IncompleteDeckSaysHowManyAndLocks();
        Console.WriteLine("PASS picker Play entry names one missing copy and locks the deck");
        PickerPlay_CompletedDeckClearsTheEntry();
        Console.WriteLine("PASS picker Play entry clears the suffix once the same deck is complete");
    }
}
