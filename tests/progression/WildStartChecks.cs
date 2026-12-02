using System.Xml.Serialization;

internal static class WildStartChecks
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    // AT_004 is a manifest Past card outside the Standard ledger; Wild admits it, Standard does not.
    private const string PastCard = "AT_004";

    // BE_000 is a manifest Inactive member: it belongs to no pool, so the Wild channel must never admit it.
    private const string InactiveCard = "BE_000";

    // GVG_058 (Shielded Minibot) is a 2-cost paladin minion and a manifest Past member, so it passes Beatrix's
    // sideboard rule in every format: only the Wild admission gate can keep it out of a Standard deck.
    private const string PastSideCard = "GVG_058";

    // Change 122 made every retired-season collectible card a Wild card, so the legacy starter decks
    // (LocalDecks.Get("mage") / Get("paladin")) are Wild decks now. The cases that need a deck holding no Wild
    // card at all take a current-season catalogue deck instead.
    private static List<string> StandardDeck() => LocalDecks.Get("test-standard-more-paladin").CardIds.ToList();

    // The rebuild's fast path needs every main-deck card to be a catalogue card. After change 122 the Standard
    // catalogue cards are the Core unlocks alone, so this legal paladin deck of them is the fast-path fixture.
    private static List<string> CatalogueOnlyDeck() =>
        LocalCoreProgression.AvailableCards
            .Where(card => card.Class.ToString() == "PALADIN" && card.Rarity.ToString() != "LEGENDARY")
            .Take(15).SelectMany(card => new[] { card.Id, card.Id }).ToList();

    // #87 moved Classic and Basic cards out of Standard and puts a Core starter in a new profile's collection, so a
    // new save no longer owns the shop deck. The fixture stands for a player who owns it; the Past card alone stays
    // unowned, which is exactly what the Wild admission channel must cover.
    private static List<string> OwnedMageCards(LocalProfile profile)
    {
        var cards = LocalDecks.Get("mage").CardIds;
        foreach (string id in cards.Distinct().Where(card => card != PastCard))
            profile.CommitChange(next => { if (next.Collection.All(row => row.Id != id)) next.Collection.Add(new LocalCardCount { Id = id, Count = 2, Acquired = 2 }); return true; });
        return cards;
    }

    // A saved Wild deck must be startable: ownership is satisfied by the Wild admission channel, not the ledger.
    internal static void WildStart_PastCardDeckIsComplete()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "wild.xml");
            using (var profile = new LocalProfile(path))
            {
                var cards = OwnedMageCards(profile);
                cards[0] = PastCard;
                profile.SaveDeck("Wild start", "HERO_08", cards);
                Check(profile.IsDeckComplete(profile.CustomDeck.Id), "Wild deck with a Past card must be complete");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // Standard keeps today's rule: an unowned Standard card still makes the deck incomplete.
    internal static void WildStart_StandardDeckStillNeedsOwnership()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "standard.xml");
            using (var profile = new LocalProfile(path))
            {
                var cards = LocalDecks.Get("mage").CardIds;
                cards[0] = "CATA_452";
                profile.SaveDeck("Standard start", "HERO_08", cards);
                Check(!profile.IsDeckComplete(profile.CustomDeck.Id), "Standard deck with an unowned card must stay incomplete");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // The start-time ownership map raises only Wild-admitted cards, never Standard ones.
    internal static void WildStart_StartOwnedRaisesOnlyWildCards()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "owned.xml");
            using (var profile = new LocalProfile(path))
            {
                var owned = NativeUIProjection.StartOwned(profile, new[] { PastCard, "CATA_452" });
                Check(owned.TryGetValue(PastCard, out int wild) && wild >= LocalEconomy.MaximumPlayset,
                    "StartOwned must raise a Wild-admitted card to a playset");
                Check(!owned.TryGetValue("CATA_452", out int standard) || standard == 0,
                    "StartOwned must not raise a Standard card");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // The editor's ownership gate answers for Wild-admitted cards only; Standard cards keep native ownership.
    internal static void WildStart_EditorOwnsOnlyWildCards()
    {
        Check(NativeUIProjection.WildOwnsCard(PastCard), "the editor must own a Wild-admitted card");
        Check(!NativeUIProjection.WildOwnsCard("CATA_452"), "the editor must not own an unowned Standard card");
        Check(!NativeUIProjection.WildOwnsCard(null), "the editor must not own a null card id");
    }

    // The native collection lists every Wild-admitted card without owning it: the pool grants them at deck start.
    internal static void WildStart_CollectionShowsAdmittedCards()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "collection.xml")))
            {
                var past = SabberStoneCore.Model.OfflinePoolPolicy.Load().WildOnlyCardIds;
                var pool = new HashSet<string>(NativeUIProjection.NativeCollectiblePool(null), StringComparer.Ordinal);
                Check(past.All(id => pool.Contains(id)), "every Wild-admitted card is in the native collection pool");
                Check(past.All(id => NativeUIProjection.IsNativeCollectible(id, profile, true)), "every Wild-admitted card is collectible in Wild");
                Check(profile.TotalOwnedCount(PastCard) == 0, "a Wild-admitted card stays unowned in the collection");
                Check(NativeUIProjection.IsNativeCollectible(PastCard, profile, true), "an unowned Wild-admitted card is still listed in Wild");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // A saved Wild deck survives a reload and starts with its Past cards owned.
    internal static void WildStart_SavedDeckReloadsAndStarts()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "reload.xml");
            long id;
            using (var profile = new LocalProfile(path))
            {
                var cards = OwnedMageCards(profile);
                cards[0] = PastCard;
                cards[1] = "EX1_008";
                profile.SaveDeck("Wild reload", "HERO_08", cards);
                id = profile.CustomDeck.Id;
                Check(profile.IsDeckComplete(id), "a saved Wild deck must be complete before reload");
            }
            using (var reloaded = new LocalProfile(path))
            {
                var deck = reloaded.GetDraft(id);
                Check(deck != null, "a saved Wild deck must reload");
                Check(deck.Cards.Count == 30, "the reloaded Wild deck keeps its cards");
                Check(reloaded.IsDeckComplete(id), "a reloaded Wild deck must stay complete");
                var owned = NativeUIProjection.StartOwned(reloaded, deck.Cards);
                Check(owned.TryGetValue(PastCard, out int past) && past >= LocalEconomy.MaximumPlayset,
                    "a reloaded Wild deck owns its Past card at start");
                Check(owned.TryGetValue("EX1_008", out int second) && second >= LocalEconomy.MaximumPlayset,
                    "a reloaded Wild deck owns every admitted card at start");
                var engineCards = deck.Cards.Select(card => SabberStoneCore.Model.Cards.FromId(card))
                    .Where(card => card != null).ToList();
                Check(SabberStoneCore.Model.OfflinePoolPolicy.Load().RequiresWildPool(engineCards),
                    "a Wild deck must derive the Wild random pool");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // The player's real path: pick Wild, build a Wild deck, relaunch, still Wild, and the deck still starts.
    private static void WildStart_FormatAndDeckSurviveTogether()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "together.xml");
            using (var profile = new LocalProfile(path))
            {
                profile.SetPreferredFormat(true);
                var cards = OwnedMageCards(profile);
                cards[0] = PastCard;
                profile.SaveDeck("Wild together", "HERO_08", cards);
                long id = profile.CustomDeck.Id;
                Check(profile.PrefersWild, "the picked Wild format is remembered");
                Check(profile.IsDeckComplete(id), "a Wild deck with a Past card is complete");
            }
            using (var profile = new LocalProfile(path))
            {
                Check(profile.PrefersWild, "the Wild format survives a relaunch");
                var deck = profile.CustomDeck;
                Check(deck != null, "the Wild deck survives a relaunch");
                Check(profile.IsDeckComplete(deck.Id), "the reloaded Wild deck is still complete");
                var owned = NativeUIProjection.StartOwned(profile, deck.Cards);
                Check(owned.TryGetValue(PastCard, out int past) && past >= LocalEconomy.MaximumPlayset,
                    "the reloaded Wild deck still owns its Past card at start");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // The Wild channel must not leak into Standard: with wild=false a Past card is still rejected.
    private static void WildStart_StandardChannelStaysClosed()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "standard.xml")))
            {
                var cards = LocalDecks.Get("mage").CardIds;
                cards[0] = PastCard;
                bool rejected = false;
                // standardOnly: false isolates the Wild admission gate from the separate IsStandardCard condition.
                try { LocalShop.ValidateDeck("Standard gate", "HERO_08", cards, null, true, false, false); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, "a Standard deck still rejects a Past card");
                Check(profile.CustomDeck == null, "a Standard profile holds no Wild deck");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // The Wild pool is Standard plus Past, never Inactive: the 130 Inactive members belong to no pool.
    internal static void WildStart_InactiveStaysOutOfWild()
    {
        var policy = SabberStoneCore.Model.OfflinePoolPolicy.Load();
        var inactive = policy.Members.Where(member => member.Scope == "Inactive").Select(member => member.CardId).ToList();
        Check(inactive.Count > 0, "premise: the catalog holds Inactive members");
        Check(inactive.All(id => !LocalProfile.IsWildAdmittedCard(id)), "no Inactive card is Wild-admitted");
        Check(!inactive.Contains(PastCard), "premise: the Past fixture is not an Inactive member");
        Check(LocalProfile.IsWildAdmittedCard(PastCard), "premise: the Past fixture is Wild-admitted");
        var cards = LocalDecks.Get("mage").CardIds;
        cards[0] = InactiveCard;
        bool rejected = false;
        try { LocalShop.ValidateDeck("Inactive gate", "HERO_08", cards, null, true, false, false, true); }
        catch (InvalidOperationException) { rejected = true; }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "a Wild deck still rejects an Inactive card");
    }

    // The picker and the boot projection both validate a personal deck through ValidateCustomSelection.
    // Passing the ledger totals there rejects a Wild deck (Past cards have a real count of 0), so the
    // start path must use StartOwned. This pins that choice: the same deck passes with StartOwned and
    // fails with TotalOwned.
    internal static void WildStart_StartValidationOwnsWildCards()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "wild.xml");
            using (var profile = new LocalProfile(path))
            {
                var cards = OwnedMageCards(profile);
                cards[0] = PastCard;
                profile.SaveDeck("Wild validation", "HERO_08", cards);
                var deck = profile.CustomDeck;
                Check(deck != null, "premise: the Wild deck saved");
                var ids = deck.Cards.ToArray();
                NativeUIProjection.ValidateCustomSelection(deck.Id, deck.Hero, ids, deck.Hero, ids,
                    NativeUIProjection.StartOwned(profile, ids));
                bool rejected = false;
                try
                {
                    NativeUIProjection.ValidateCustomSelection(deck.Id, deck.Hero, ids, deck.Hero, ids,
                        NativeUIProjection.TotalOwned(profile));
                }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, "the ledger totals alone must reject a Wild deck, so the start path needs StartOwned");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    internal static void WildStart_PickerOwnsWildDeck()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "profile.xml")))
            {
                var cards = OwnedMageCards(profile);
                cards[0] = PastCard;
                profile.SaveDeck("Wild picker", "HERO_08", cards);
                var deck = profile.CustomDeck;
                Check(deck != null, "premise: the Wild deck saved");
                string[] ids = deck.Cards.ToArray();
                Check(NativeUIProjection.DeckOwned(ids, NativeUIProjection.StartOwned(profile, ids)),
                    "the picker owns a Wild deck through the Wild channel");
                Check(!NativeUIProjection.DeckOwned(ids, NativeUIProjection.TotalOwned(profile)),
                    "the picker does not own a Wild deck through the ledger");
                var standard = LocalDecks.Get("mage").CardIds;
                standard[0] = "CATA_452";
                Check(!NativeUIProjection.DeckOwned(standard.ToArray(), NativeUIProjection.StartOwned(profile, standard)),
                    "the Wild channel does not own an unowned Standard card");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // The match gate itself: LocalProfile.Begin refuses a personal deck through IsDeckComplete (LocalProfile.cs:717),
    // and that ownership step is where a Wild deck's Past card (real ledger copies: 0) used to be charged as missing.
    internal static void WildStart_MatchGateAdmitsPastCard()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "match.xml");
            using (var profile = new LocalProfile(path))
            {
                profile.SetPreferredFormat(true);
                var cards = LocalDecks.Get("mage").CardIds;
                cards[0] = PastCard;
                { var fixture = cards.Distinct().Where(c => c != PastCard).ToArray(); profile.CommitChange(next => { foreach (string id in fixture) { if (next.Collection.All(row => row.Id != id)) next.Collection.Add(new LocalCardCount { Id = id, Count = 2, Acquired = 2 }); } return true; }); }
                profile.SaveDeck("Wild match", "HERO_08", cards);
                long id = profile.CustomDeck.Id;
                Check(profile.OwnedCount(PastCard) == 0, "premise: the Past card has no ledger copies");
                Check(profile.PrefersWild, "premise: the profile plays Wild");
                var started = profile.Begin("custom:" + id, "priest", 1);
                Check(started != null && started.Deck == "custom:" + id, "a Wild deck must start a match");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // A Standard deck must not smuggle a Past card in through its sideboard row.
    internal static void WildStart_StandardDeckSideboardRejectsPastCard()
    {
        var deck = LocalDecks.TestLoaners.Single(candidate => candidate.CardIds.Contains("JAIL_397"));
        // The loaner is a direct-play fixture: three of its cards are outside the ownership ledger, so this
        // is the same deck's CardIds without them; the sideboard row is the only Wild leak under test.
        var cards = deck.CardIds.Where(LocalProfile.KnownLedgerCard).ToList();
        Check(cards.Count == 27 && cards.Contains("JAIL_397"), "premise: the paladin loaner keeps a legal main deck");
        var policy = SabberStoneCore.Model.OfflinePoolPolicy.Load();
        Check(policy.Members.Any(member => member.CardId == PastSideCard && member.Scope == "Past"),
            "premise: the sideboard fixture is a manifest Past member");
        Check(LocalProfile.IsWildAdmittedCard(PastSideCard), "premise: the sideboard fixture is Wild-admitted");
        Check(SabberStoneCore.Actions.DeckbuildingRules.Eligible("JAIL_397",
                SabberStoneCore.Model.Cards.FromId(PastSideCard), SabberStoneCore.Enums.FormatType.FT_WILD),
            "premise: the engine accepts the Past card in Beatrix's slot");
        // The engine ignores the manifest scope for sideboards, so the admission gate is the only thing that can refuse.
        Check(LocalDecks.SideboardEligible("JAIL_397", PastSideCard),
            "premise: the sideboard chain accepts the Past card");
        // The main deck alone is valid: any rejection below comes from the sideboard row.
        LocalShop.ValidateDeck("Standard sideboard gate", deck.Hero, cards, null, false, false, false, false);
        bool rejected = false;
        try
        {
            LocalShop.ValidateDeck("Standard sideboard gate", deck.Hero, cards,
                new[] { new LocalSideboard { Source = "JAIL_397", Cards = new List<string> { PastSideCard } } },
                false, false, false, false);
        }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "a Standard deck must reject a Past card in its sideboard");
        // The Wild channel keeps the same selection.
        LocalShop.ValidateDeck("Wild sideboard gate", deck.Hero, cards,
            new[] { new LocalSideboard { Source = "JAIL_397", Cards = new List<string> { PastSideCard } } },
            false, false, false, true);
    }

    // A Wild deck keeps its Past card in a sideboard row: the deck's format, not only its main deck, decides
    // admission. A fresh save owns the main deck (All cards) but has no ledger copy of the Past sideboard card.
    internal static void WildStart_WildDeckSideboardPastCardStarts()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "wild-sideboard.xml");
            var options = new ProfileOptions { AllCards = true };
            using (var profile = new LocalProfile(path, options)) profile.PersistNewProfile(options);
            using (var profile = new LocalProfile(path, options))
            {
                profile.SetPreferredFormat(true);
                var cards = LocalDecks.Get("paladin").CardIds;
                cards[0] = "JAIL_397";
                var boards = new[] { new LocalSideboard { Source = "JAIL_397", Cards = new List<string> { PastSideCard } } };
                // Change 121: the all-cards cheat now covers the Wild pool, so this save owns the Past card too.
                // Drop it again: the case under test is a complete Wild deck whose Past sideboard row is owned
                // through the admission channel instead of the ledger.
                profile.CommitChange(next => { next.Collection.RemoveAll(row => row.Id == PastSideCard); return true; });
                Check(LocalProfile.IsWildAdmittedCard(PastSideCard), "premise: the sideboard fixture is Wild-admitted");
                Check(profile.OwnedCount(PastSideCard) == 0, "premise: the Past sideboard card has no ledger copies");
                Check(profile.PrefersWild, "premise: the profile plays Wild");
                var draft = profile.CreateDraft("Wild sideboard", "HERO_04");
                profile.SaveDraft(draft.Id, "Wild sideboard", "HERO_04", cards, 0, boards);
                Check(profile.IsDeckComplete(draft.Id), "a Wild deck must be complete with a Past card in its sideboard");
                var started = profile.Begin("custom:" + draft.Id, "mage", 1);
                Check(started != null && started.Deck == "custom:" + draft.Id,
                    "a Wild deck with a Past sideboard card must start a match");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // The real start path (NativeMatch.cs:527) rebuilds its deck through PlayableDeck's default argument, which passes
    // only card ids: the save's own format must decide admission. This main deck holds an expanded catalogue card and
    // no Wild card at all, which is the case that used to fall into ValidateDeck(wild:false) and lose the Past card.
    internal static void WildStart_SideboardPastReachesStartChain()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "start-chain.xml")))
            {
                profile.SetPreferredFormat(true);
                var fixture = LocalDecks.TestLoaners.Single(candidate =>
                    candidate.Hero == "HERO_04" && candidate.CardIds.Contains("JAIL_397"));
                var cards = fixture.CardIds.Where(LocalProfile.KnownLedgerCard).ToList();
                Check(cards.Count == 27 && cards.Contains("JAIL_397"), "premise: the paladin loaner keeps a legal main deck");
                cards.Add("CATA_479");
                foreach (string id in StandardDeck())
                    if (cards.Count < 30 && !cards.Contains(id) && LocalProfile.KnownLedgerCard(id)) cards.Add(id);
                Check(cards.Count == 30, "premise: the fixture pads to a complete main deck");
                Check(cards.Any(id => LocalProfile.KnownLedgerCard(id) && !LocalDecks.IsCustomCard(id)),
                    "premise: the main deck holds an expanded catalogue card");
                Check(!cards.Any(LocalProfile.IsWildAdmittedCard), "premise: the main deck itself is not a Wild deck");
                Check(LocalProfile.IsWildAdmittedCard(PastSideCard), "premise: the sideboard fixture is Wild-admitted");
                Check(profile.PrefersWild, "premise: the profile plays Wild");
                // The start chain has no profile argument: LocalLadder publishes the bound save's format here.
                LocalProfile.Bound = profile;
                try
                {
                    var playable = LocalProfile.PlayableDeck("Wild start chain", fixture.Hero, cards,
                        new[] { new LocalSideboard { Source = "JAIL_397", Cards = new List<string> { PastSideCard } } });
                    Check(playable.CardIds.Count == 30, "a Wild save's sideboard deck must reach the start chain");
                }
                finally { LocalProfile.Bound = null; }
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // A Standard save must not smuggle a Past card in through a sideboard row on the rebuild fast path: when the main
    // deck holds only custom cards the rebuild skips ValidateDeck, so the same gate has to run before it returns.
    internal static void WildStart_StandardCustomDeckSideboardStillRefused()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "standard-custom.xml")))
            {
                Check(!profile.PrefersWild, "premise: the profile plays Standard");
                // A deck of catalogue cards only: the rebuild takes its fast path, which never calls ValidateDeck.
                // Change 122 made every retired-season card a Wild card, so the Standard catalogue cards that remain
                // are the Core unlocks: a Core-only deck is the fast-path fixture.
                var cards = CatalogueOnlyDeck();
                var outsideCatalog = cards.Where(id => !LocalDecks.IsCustomCard(id)).ToArray();
                Check(cards.Count == 30 && outsideCatalog.Length == 0,
                    "premise: the main deck holds only custom cards: " + string.Join(",", outsideCatalog));
                Check(!cards.Any(LocalProfile.IsWildAdmittedCard), "premise: the main deck itself is not a Wild deck");
                var draft = profile.CreateDraft("Standard sideboard", "HERO_04");
                bool rejected = false;
                try
                {
                    profile.SaveDraft(draft.Id, "Standard sideboard", "HERO_04", cards, 0,
                        new[] { new LocalSideboard { Source = "JAIL_397", Cards = new List<string> { PastSideCard } } });
                }
                catch (InvalidOperationException error)
                {
                    rejected = error.Message.Contains("outside the Wild channel", StringComparison.Ordinal);
                }
                Check(rejected, "a Standard deck must reject a Past card in its sideboard on the rebuild fast path");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // Cold start (SelectedProfile.cs:27) opens the save before LocalLadder publishes LocalProfile.Bound, so the
    // Legend snapshot's own format must admit a Past card kept in its sideboard. The main deck is all custom cards;
    // only the sideboard row holds a Wild card, which a main-deck inference cannot see.
    internal static void WildStart_WildLegendSnapshotLoadsAtColdStart()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            Check(LocalProfile.Bound == null, "premise: a cold start has no bound save");
            const string hero = "HERO_04";
            var cards = CatalogueOnlyDeck();
            cards[0] = "JAIL_397";
            Check(cards.Count == 30, "premise: the snapshot main deck is complete");
            Check(cards.All(LocalDecks.IsCustomCard), "premise: the snapshot main deck holds only custom cards");
            Check(!cards.Any(LocalProfile.IsWildAdmittedCard), "premise: the snapshot main deck holds no Wild card");
            Check(LocalProfile.IsWildAdmittedCard(PastSideCard), "premise: the sideboard fixture is Wild-admitted");
            string wildPath = Path.Combine(root, "wild-legend.xml");
            WriteLegendSnapshot(wildPath, WildRules.Mode, hero, cards);
            // Read the fixture back from disk: if the sideboard row never reached the file the load assertion below
            // would fail for the wrong reason, so pin the saved state itself first.
            LocalProfileData saved;
            using (var file = File.OpenRead(wildPath))
                saved = (LocalProfileData)new XmlSerializer(typeof(LocalProfileData)).Deserialize(file);
            Check(saved.LegendDeck != null && saved.LegendDeck.Sideboards.Any(row => row.Cards.Contains(PastSideCard)),
                "premise: the fixture save holds the Past sideboard row");
            using (var cold = new LocalProfile(wildPath))
            {
                Check(cold.FeatsSnapshot().LegendDeck != null, "a Wild Legend snapshot must load at cold start");
                Check(cold.FeatsSnapshot().LegendDeck.Sideboards.Any(row => row.Cards.Contains(PastSideCard)),
                    "the sideboard survives a cold Legend load");
            }
            string standardPath = Path.Combine(root, "standard-legend.xml");
            WriteLegendSnapshot(standardPath, null, hero, cards);
            bool rejected = false;
            try { using (new LocalProfile(standardPath)) { } }
            catch (InvalidOperationException error)
            { rejected = error.Message.Contains("outside the Wild channel", StringComparison.Ordinal); }
            Check(rejected, "a Standard Legend snapshot must still reject a Past sideboard card");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void WriteLegendSnapshot(string path, string deckFormat, string hero, IReadOnlyList<string> cards)
    {
        using (var profile = new LocalProfile(path)) profile.PersistNewProfile(new ProfileOptions());
        LocalProfileData data;
        using (var file = File.OpenRead(path))
            data = (LocalProfileData)new XmlSerializer(typeof(LocalProfileData)).Deserialize(file);
        data.DeckFormat = deckFormat;
        data.LegendDeck = new LocalLegendDeck
        {
            MatchId = "cold:1", DeckName = "Cold legend", Hero = hero, Cards = cards.ToList(),
            Sideboards = new List<LocalSideboard> { new LocalSideboard { Source = "JAIL_397", Cards = new List<string> { PastSideCard } } }
        };
        using (var file = File.Create(path)) new XmlSerializer(typeof(LocalProfileData)).Serialize(file, data);
    }


    // The native editor's ownership gate must follow the deck being edited, not only the picker: a Wild deck
    // the player saved stays Wild after the picker is flipped back to Standard, so its Past cards must not be
    // reported missing. Same wildDeck rule as LocalProfile (MissingDeckSlotCount / save validation): the picker's
    // Wild choice OR the deck itself holding a Wild-admitted card. A Standard deck keeps native ownership.
    internal static void WildStart_PastCardStaysOwnedUnderStandardPicker()
    {
        Check(LocalProfile.IsWildAdmittedCard(PastCard), "premise: the main-deck fixture is Wild-admitted");
        Check(LocalProfile.IsWildAdmittedCard(PastSideCard), "premise: the gate fixture is Wild-admitted");
        Check(!LocalProfile.IsWildAdmittedCard("CATA_452"), "premise: the Standard fixture is not Wild-admitted");
        var wildDeck = LocalDecks.Get("mage").CardIds;
        wildDeck[0] = PastCard;
        Check(NativeUIProjection.WildOwnsCardInDeck(false, wildDeck, PastSideCard),
            "a Wild deck owns an admitted card while the picker is Standard");
        Check(NativeUIProjection.WildOwnsCardInDeck(true, wildDeck, PastSideCard),
            "a Wild deck owns an admitted card while the picker is Wild");
        var standardDeck = StandardDeck();
        Check(!standardDeck.Any(LocalProfile.IsWildAdmittedCard), "premise: the Standard fixture holds no Wild card");
        Check(!NativeUIProjection.WildOwnsCardInDeck(false, standardDeck, PastSideCard),
            "a Standard deck must not own a Wild card through the deck channel");
        Check(!NativeUIProjection.WildOwnsCardInDeck(true, standardDeck, "CATA_452"),
            "the Wild picker must not own a Standard card");
        Check(NativeUIProjection.WildOwnsCardInDeck(true, standardDeck, PastSideCard),
            "the Wild picker opens the first Past card of a deck that holds none yet");
        Check(!NativeUIProjection.WildOwnsCardInDeck(false, null, PastSideCard),
            "a missing deck falls back to the picker's Standard");
        Check(!NativeUIProjection.WildOwnsCardInDeck(false, standardDeck, null),
            "a null card id is never owned");
    }
    // Native collectibility must follow the format the same way the editor's ownership gate does: a Wild-admitted
    // Past card is natively collectible in Wild only, and a Wild deck being edited still lists it after the picker
    // is flipped back to Standard (change 28's rule; GameUtils.IsCardCollectible takes no deck, so the caller
    // resolves the edited deck lazily). A card that is not Wild-admitted answers the same in both formats.
    internal static void WildStart_PastCardCollectibleOnlyUnderWildFormat()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "collectible.xml")))
            {
                Check(LocalProfile.IsWildAdmittedCard(PastCard), "premise: the collectibility fixture is Wild-admitted");
                Check(!LocalProfile.IsWildAdmittedCard("CATA_452"), "premise: the Standard fixture is not Wild-admitted");
                var standardDeck = StandardDeck();
                Check(!standardDeck.Any(LocalProfile.IsWildAdmittedCard), "premise: the Standard deck holds no Wild card");
                Check(!NativeUIProjection.IsNativeCollectible(PastCard, profile),
                    "a Standard collection must not call a Past card natively collectible");
                Check(NativeUIProjection.IsNativeCollectible(PastCard, profile, true),
                    "a Wild collection must call the same Past card natively collectible");
                Check(!NativeUIProjection.IsNativeCollectibleInEditedDeck(PastCard, profile, false, () => standardDeck),
                    "a Standard deck being edited under the Standard picker still hides the Past card");
                var wildDeck = LocalDecks.Get("mage").CardIds;
                wildDeck[0] = PastCard;
                Check(NativeUIProjection.IsNativeCollectibleInEditedDeck(PastCard, profile, false, () => wildDeck),
                    "a Wild deck being edited under a Standard picker keeps its Past card listed");
                Check(NativeUIProjection.IsNativeCollectibleInEditedDeck(PastCard, profile, true, () => null),
                    "the Wild picker opens the first Past card of a deck that holds none yet");
                Check(NativeUIProjection.IsNativeCollectible("CATA_452", profile),
                    "premise: the Standard fixture stays collectible under Standard");
                Check(NativeUIProjection.IsNativeCollectible("CATA_452", profile)
                    == NativeUIProjection.IsNativeCollectible("CATA_452", profile, true),
                    "the format must not change a card that is not Wild-admitted: CATA_452");
                Check(NativeUIProjection.IsNativeCollectible(standardDeck[0], profile)
                    == NativeUIProjection.IsNativeCollectible(standardDeck[0], profile, true),
                    "the format must not change a Standard card: " + standardDeck[0]);
                // Inactive membership is pinned by WildStart_InactiveStaysOutOfWild: BE_000 sits in the economy
                // catalogue, so collectibility says nothing about the Wild channel there.
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // The three format gates answer one question about the same Past card: the picker's format OR the deck
    // being edited holding a Wild-admitted card. Test playability used to read the picker alone, so a saved Wild
    // deck opened under a Standard picker called GVG_058 unplayable while the editor owned and listed it. The
    // match start follows the deck (LocalShop.LedgerDeck admits it; NativeMatch fixes the engine game to FT_WILD),
    // so the cross state must answer True on all three gates.
    internal static void WildStart_CrossStateGatesAgree()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "crossstate.xml")))
            {
                Check(LocalProfile.IsWildAdmittedCard(PastSideCard), "premise: the cross-state fixture is Wild-admitted");
                var wildDeck = LocalDecks.Get("mage").CardIds;
                wildDeck[0] = PastCard;
                Check(wildDeck.Contains(PastCard), "premise: the Wild deck fixture holds a Past card");
                var standardDeck = StandardDeck();
                Check(!standardDeck.Any(LocalProfile.IsWildAdmittedCard), "premise: the Standard deck holds no Wild card");
                foreach (bool pickerWild in new[] { false, true })
                foreach (bool deckWild in new[] { false, true })
                {
                    var deck = deckWild ? wildDeck : standardDeck;
                    string combo = "picker=" + (pickerWild ? "Wild" : "Standard") + ",deck=" + (deckWild ? "Wild" : "Standard");
                    bool playable = NativeUIProjection.ForcesTestPlayability(true, PastSideCard, pickerWild, () => deck);
                    bool owns = NativeUIProjection.WildOwnsCardInDeck(pickerWild, deck, PastSideCard);
                    bool collectible = NativeUIProjection.IsNativeCollectibleInEditedDeck(PastSideCard, profile, pickerWild, () => deck);
                    Check(playable == (pickerWild || deckWild), combo + " test playability must follow the picker or the deck");
                    Check(playable == owns && owns == collectible, combo + " gates disagree on " + PastSideCard
                        + ": playable=" + playable + ",owns=" + owns + ",collectible=" + collectible);
                }
                Check(!NativeUIProjection.ForcesTestPlayability(true, PastSideCard, false, () => standardDeck),
                    "a Standard picker over a Standard deck leaves the Past card unplayable");
                Check(!NativeUIProjection.ForcesTestPlayability(true, PastSideCard, false, null),
                    "no deck in hand leaves the Standard picker's answer alone");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // The collection-table checks need three distinct fixtures: a Past set, an Inactive set and one Standard set.
    // The first Standard fixture's set can coincide with either, so pick one that does not.
    private static string StandardCardOutsidePastAndInactive()
    {
        int pastSet = (int)SabberStoneCore.Model.Cards.FromId(PastSideCard).Set;
        int inactiveSet = (int)SabberStoneCore.Model.Cards.FromId(InactiveCard).Set;
        string card = LocalDecks.TestStandardCardIds.FirstOrDefault(id =>
        {
            var definition = SabberStoneCore.Model.Cards.FromId(id);
            return definition != null && (int)definition.Set != pastSet && (int)definition.Set != inactiveSet;
        });
        Check(card != null, "premise: a Standard card outside the Past and Inactive sets exists");
        return card;
    }

    // Change 121: the collection browses every season in both formats — the user picks cards by set, and a set only
    // Wild-admitted Past cards reach must still be listed under Standard. Only the Inactive filter the union already
    // applies stays as given; deck legality is a separate gate (see the next check).
    internal static void WildStart_PastSetsListedInBothFormats()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "sets.xml")))
            {
                var pastSet = (int)SabberStoneCore.Model.Cards.FromId(PastSideCard).Set;
                string standardCard = StandardCardOutsidePastAndInactive();
                var standardSet = (int)SabberStoneCore.Model.Cards.FromId(standardCard).Set;
                var inactiveSet = (int)SabberStoneCore.Model.Cards.FromId(InactiveCard).Set;
                Check(pastSet != standardSet && pastSet != inactiveSet && standardSet != inactiveSet,
                    "premise: the fixtures sit in three different sets");
                var sets = new[] { standardSet, pastSet, inactiveSet };
                var supportedSets = new[] { PastSideCard, standardCard }
                    .Select(id => (int)SabberStoneCore.Model.Cards.FromId(id).Set).ToArray();
                var view = NativeUIProjection.RefreshedDisplayableSets(sets, supportedSets, profile).ToArray();
                Check(view.Contains(pastSet), "a Standard collection table lists the Past expansion set");
                Check(view.Contains(standardSet), "a Standard collection table keeps the Standard sets");
                Check(!view.Contains(inactiveSet), "the Inactive set stays out of the table");
                Check(view.Distinct().Count() == view.Length, "the refreshed set table never duplicates a set");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // The set table is format-independent now: a same-format refresh, or a refresh fed back its own snapshot, must not
    // add, drop or duplicate a set, and must not mutate the caller's published list.
    internal static void WildStart_SetTableStableAcrossFormats()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "sets.xml")))
            {
                var pastSet = (int)SabberStoneCore.Model.Cards.FromId(PastSideCard).Set;
                var standardSet = (int)SabberStoneCore.Model.Cards.FromId(StandardCardOutsidePastAndInactive()).Set;
                var supportedSets = new[] { standardSet, pastSet };
                var first = NativeUIProjection.RefreshedDisplayableSets(supportedSets, supportedSets, profile).ToArray();
                Check(first.Contains(pastSet) && first.Contains(standardSet), "the first table lists both sets");
                var second = NativeUIProjection.RefreshedDisplayableSets(first, supportedSets, profile).ToArray();
                Check(first.SequenceEqual(second), "a same-format refresh changed the table");
                Check(supportedSets.SequenceEqual(new[] { standardSet, pastSet }), "the refresh mutated the caller's set list");
                Check(second.Distinct().Count() == second.Length, "the refreshed table duplicated a set");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // Change 121: a listed Past set is a browse affordance only. The same profile still refuses the Past card in a
    // Standard picker and in a Standard deck slot, while the Wild channel keeps accepting it.
    internal static void WildStart_PastSetVisibleButStandardDeckStillRefuses()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-wildstart-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "sets.xml")))
            {
                var pastSet = (int)SabberStoneCore.Model.Cards.FromId(PastSideCard).Set;
                var inactiveSet = (int)SabberStoneCore.Model.Cards.FromId(InactiveCard).Set;
                var displayed = NativeUIProjection.RefreshedDisplayableSets(new[] { pastSet, inactiveSet }, new[] { pastSet }, profile).ToArray();
                Check(displayed.Contains(pastSet) && !displayed.Contains(inactiveSet),
                    "the set table lists the Past set and still hides the Inactive one");
                Check(!NativeUIProjection.IsNativeCollectible(PastSideCard, profile),
                    "a Standard picker still refuses the Past card while its set is listed");
                Check(NativeUIProjection.IsNativeCollectible(PastSideCard, profile, true),
                    "the Wild channel keeps the Past card collectible");
                var standardDeck = StandardDeck();
                Check(!standardDeck.Any(LocalProfile.IsWildAdmittedCard), "premise: the Standard deck holds no Wild card");
                Check(!NativeUIProjection.IsNativeCollectibleInEditedDeck(PastSideCard, profile, false, () => standardDeck),
                    "a Standard deck slot still refuses the Past card while its set is listed");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    internal static void Run()
    {
        WildStart_WildDeckSideboardPastCardStarts();
        WildStart_MatchGateAdmitsPastCard();
        WildStart_PastCardDeckIsComplete();
        WildStart_StandardDeckStillNeedsOwnership();
        WildStart_StartOwnedRaisesOnlyWildCards();
        WildStart_EditorOwnsOnlyWildCards();
        WildStart_SavedDeckReloadsAndStarts();
        WildStart_CollectionShowsAdmittedCards();
        WildStart_FormatAndDeckSurviveTogether();
        WildStart_StandardChannelStaysClosed();
        WildStart_InactiveStaysOutOfWild();
        WildStart_StartValidationOwnsWildCards();
        WildStart_PickerOwnsWildDeck();
        WildStart_StandardDeckSideboardRejectsPastCard();
        WildStart_SideboardPastReachesStartChain();
        WildStart_StandardCustomDeckSideboardStillRefused();
        WildStart_WildLegendSnapshotLoadsAtColdStart();
        WildStart_PastCardStaysOwnedUnderStandardPicker();
        WildStart_PastCardCollectibleOnlyUnderWildFormat();
        WildStart_CrossStateGatesAgree();
        WildStart_PastSetsListedInBothFormats();
        WildStart_SetTableStableAcrossFormats();
        WildStart_PastSetVisibleButStandardDeckStillRefuses();
    }
}
