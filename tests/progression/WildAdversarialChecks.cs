using System.Xml.Serialization;

// The adversarial Wild checks: each case pins an admission path the ordinary WildStart checks do not
// exercise (the set-table refresh, the deck-resolver gates and the save/reopen formats). They used to live
// only in the tester's isolated worktree; they are kept here so later changes cannot reopen them.
internal static class WildAdversarialChecks
{
    // AT_004 is a manifest Past card outside the Standard ledger; Wild admits it, Standard does not.
    private const string PastCard = "AT_004";

    // GVG_058 (Shielded Minibot) is a 2-cost paladin minion and a manifest Past member, so it passes
    // Beatrix's sideboard rule in every format: only the Wild admission gate can keep it out of a Standard deck.
    private const string PastSideCard = "GVG_058";

    // BE_000 is a manifest Inactive member: it belongs to no pool, so no format may show it.
    private const string InactiveCard = "BE_000";

    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    static string Temp(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(), "hs-wildadversarial-" + tag + "-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        return dir;
    }

    static int SetOf(string id) => (int)SabberStoneCore.Model.Cards.FromId(id).Set;
    static string StandardCard => LocalDecks.TestStandardCardIds.First();

    static string[] SmallSupported() => new[] { PastSideCard, "EX1_008", StandardCard };
    static int[] SmallSupportedSets() => SmallSupported().Select(SetOf).Distinct().ToArray();

    static int[] Refreshed(bool wild, IEnumerable<int> shown, IEnumerable<int> supportedSets,
        LocalProfile profile, IEnumerable<string> supportedIds) =>
        NativeUIProjection.RefreshedDisplayableSets(wild, shown, supportedSets, profile, supportedIds).ToArray();

    // Change 34: the same-format refresh is a no-op, stable on a second pass, and the published snapshot
    // handed in is not mutated.
    private static void SameFormatRefreshIsNoOp()
    {
        string root = Temp("same");
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "sets.xml")))
            {
                int pastSet = SetOf(PastSideCard), stdSet = SetOf("EX1_008");
                var ids = SmallSupported(); var sets = SmallSupportedSets();
                var shown = new[] { stdSet, pastSet };
                var first = Refreshed(false, shown, sets, profile, ids);
                var second = Refreshed(false, first, sets, profile, ids);
                Check(first.SequenceEqual(second), "same-format refresh changed the table on a second pass");
                Check(first.Contains(stdSet) && !first.Contains(pastSet), "Standard table must keep only the Standard set");
                Check(shown.SequenceEqual(new[] { stdSet, pastSet }), "refresh mutated the published snapshot");
                var again = Refreshed(false, shown, sets, profile, ids);
                Check(first.SequenceEqual(again), "recompute with the same inputs diverged");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // Change 34: repeated Standard/Wild flips feed the previous output back in as the next snapshot: no
    // drift, no duplicate sets.
    private static void FormatFlipReentrant()
    {
        string root = Temp("flips");
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "sets.xml")))
            {
                int pastSet = SetOf(PastSideCard), stdSet = SetOf("EX1_008");
                var ids = SmallSupported(); var sets = SmallSupportedSets();
                var state = new[] { stdSet, pastSet };
                for (int i = 0; i < 6; i++)
                {
                    bool wild = i % 2 == 1;
                    var next = Refreshed(wild, state, sets, profile, ids);
                    Check(next.Contains(stdSet), "flip " + i + ": the Standard set disappeared");
                    Check(next.Contains(pastSet) == wild, "flip " + i + ": Wild-only set presence does not follow the format");
                    Check(next.Distinct().Count() == next.Length, "flip " + i + ": duplicate sets accumulated");
                    state = next;
                }
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // Change 34: a snapshot carrying a stale Inactive set must be recomputed, not trusted, in both formats.
    private static void SnapshotMismatchRecomputes()
    {
        string root = Temp("stale");
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "sets.xml")))
            {
                int pastSet = SetOf(PastSideCard), stdSet = SetOf("EX1_008"), inactiveSet = SetOf(InactiveCard);
                var ids = SmallSupported(); var sets = SmallSupportedSets();
                var shown = new[] { inactiveSet, pastSet, stdSet };
                var standard = Refreshed(false, shown, sets, profile, ids);
                var wild = Refreshed(true, shown, sets, profile, ids);
                Check(!standard.Contains(inactiveSet) && !wild.Contains(inactiveSet), "Inactive set survived a snapshot refresh");
                Check(!standard.Contains(pastSet) && wild.Contains(pastSet), "Wild-only set gate ignored the live format");
                Check(standard.Contains(stdSet) && wild.Contains(stdSet), "the Standard set was lost");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // Change 34: every set holding a Supported (Standard-collectible) card must stay visible under Standard.
    private static void SupportedSetsNeverHidden()
    {
        string root = Temp("supported");
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "sets.xml")))
            {
                var all = NativeUIProjection.Supported.Concat(LocalProfile.IsWildAdmittedCardIds()).Distinct().ToArray();
                Check(all.Length > 100, "premise: the Supported catalogue is populated");
                Check(all.Contains(PastSideCard), "premise: the Wild pool is part of the displayable id list");
                var cards = all.Select(SabberStoneCore.Model.Cards.FromId).Where(card => card != null).ToArray();
                var allSets = cards.Select(card => (int)card.Set).Distinct().ToArray();
                var wildOnly = NativeUIProjection.WildOnlyDisplayableSets(all, profile).ToArray();
                foreach (var card in NativeUIProjection.Supported.Select(SabberStoneCore.Model.Cards.FromId).Where(card => card != null))
                    Check(!wildOnly.Contains((int)card.Set), "a set holding a Supported card was marked Wild-only: " + card.Id);
                var standard = Refreshed(false, allSets, allSets, profile, all);
                // Change 37: the reverse direction. The assertions above only require the sets that must stay
                // visible to be present, so a gate that returns every set satisfies them; a Standard table must
                // also list none of the sets the gate holds back. The premise checks keep this from going vacuous.
                int pastSet = SetOf(PastSideCard);
                Check(wildOnly.Length > 0, "premise: the Wild pool contributes a Wild-only set");
                Check(wildOnly.Contains(pastSet), "premise: the Past fixture's set is Wild-only");
                Check(!standard.Contains(pastSet), "Standard table listed the Wild-only Past set");
                foreach (int set in standard)
                    Check(!wildOnly.Contains(set), "Standard table listed a Wild-only set: " + set);
                foreach (var card in NativeUIProjection.Supported.Select(SabberStoneCore.Model.Cards.FromId)
                    .Where(card => card != null && LocalCardCatalog.InActiveMetaSet((int)card.Set)))
                    Check(standard.Contains((int)card.Set), "an active set with a Supported card was hidden under Standard: " + card.Id);
                var wild = Refreshed(true, allSets, allSets, profile, all);
                Check(wild.Contains(SetOf(PastSideCard)), "a Wild table must list the Past set");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // Change 35: with no deck resolver (the caller has no edited deck) the three gates still agree and the
    // picker alone answers.
    private static void NullResolverGatesAgree()
    {
        string root = Temp("nullresolver");
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "sets.xml")))
            {
                Check(!NativeUIProjection.ForcesTestPlayability(true, PastSideCard, false, null), "Past card opened with no deck in hand");
                Check(NativeUIProjection.ForcesTestPlayability(true, PastSideCard, true, null), "Wild picker must open a Past card with no deck");
                Check(NativeUIProjection.ForcesTestPlayability(true, StandardCard, false, null), "a Standard card must stay playable");
                foreach (var id in new[] { PastCard, PastSideCard })
                foreach (bool pickerWild in new[] { false, true })
                {
                    bool playable = NativeUIProjection.ForcesTestPlayability(true, id, pickerWild, null);
                    bool owns = NativeUIProjection.WildOwnsCardInDeck(pickerWild, null, id);
                    bool collectible = NativeUIProjection.IsNativeCollectibleInEditedDeck(id, profile, pickerWild, null);
                    Check(playable == owns && owns == collectible, "null resolver gates disagree on " + id
                        + " pickerWild=" + pickerWild + ": playable=" + playable + " owns=" + owns + " collectible=" + collectible);
                }
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // Change 35: under a Wild picker the deck resolver must be short-circuited, not invoked per card.
    private static void WildPickerShortCircuitsResolver()
    {
        string root = Temp("shortcircuit");
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "sets.xml")))
            {
                Func<IEnumerable<string>> throws = () => throw new InvalidOperationException("deck resolver ran under a Wild picker");
                Check(NativeUIProjection.ForcesTestPlayability(true, PastSideCard, true, throws), "Wild picker must open without the deck");
                Check(NativeUIProjection.WildOwnsCardInDeck(true, null, PastSideCard), "ownership gate must open a Past card with no deck");
                Check(NativeUIProjection.IsNativeCollectibleInEditedDeck(PastSideCard, profile, true, throws), "collectibility gate resolved the deck under Wild");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // Change 35: the two-argument callers written before the deck resolver keep their change-27 meaning.
    private static void TwoArgumentLegacyCalls()
    {
        Check(NativeUIProjection.ForcesTestPlayability(true, StandardCard), "legacy call: Standard card must be playable");
        Check(!NativeUIProjection.ForcesTestPlayability(true, PastSideCard), "legacy call: Past card must stay closed");
        Check(!NativeUIProjection.ForcesTestPlayability(true, PastCard), "legacy call: second Past card must stay closed");
        Check(!NativeUIProjection.ForcesTestPlayability(false, StandardCard), "legacy call: inactive context must stay closed");
        Check(NativeUIProjection.ForcesTestPlayability(true, PastSideCard, wild: true), "explicit Wild argument must still open");
        foreach (var id in new[] { StandardCard, PastCard, PastSideCard })
            Check(NativeUIProjection.ForcesTestPlayability(true, id)
                == NativeUIProjection.ForcesTestPlayability(true, id, false, null),
                "two-arg and four-arg null calls diverged for " + id);
    }

    // Change 27/35: the deck being edited is its own admission channel. A saved Wild deck opened under a
    // Standard picker keeps its Past cards playable, a Standard deck does not, and a Wild picker keeps its answer.
    private static void DeckChannelAloneOpensPastCard()
    {
        string root = Temp("deckchannel");
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "deckchannel.xml")))
            {
                var wildDeck = LocalDecks.Get("mage").CardIds;
                wildDeck[0] = PastCard;
                var standardDeck = LocalDecks.Get("mage").CardIds;
                Check(wildDeck.Any(LocalProfile.IsWildAdmittedCard), "premise: the deck fixture holds a Wild card");
                Check(!standardDeck.Any(LocalProfile.IsWildAdmittedCard), "premise: the Standard deck holds no Wild card");
                Check(NativeUIProjection.ForcesTestPlayability(true, PastSideCard, false, () => wildDeck),
                    "a Standard picker over a deck holding a Past card must keep it playable");
                Check(NativeUIProjection.WildOwnsCardInDeck(false, wildDeck, PastSideCard),
                    "the ownership gate must follow the deck's Wild card");
                Check(NativeUIProjection.IsNativeCollectibleInEditedDeck(PastSideCard, profile, false, () => wildDeck),
                    "the collectibility gate must follow the deck's Wild card");
                Check(!NativeUIProjection.ForcesTestPlayability(true, PastSideCard, false, () => standardDeck),
                    "a Standard deck must leave the Past card unplayable");
                Check(!NativeUIProjection.WildOwnsCardInDeck(false, standardDeck, PastSideCard),
                    "a Standard deck must not own the Past card");
                Check(NativeUIProjection.WildOwnsCardInDeck(true, standardDeck, PastSideCard),
                    "a Wild picker must own the Past card over any deck");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // Change 35: the deck resolver must not widen the Wild channel to Inactive (next-meta) cards.
    private static void InactiveStaysClosedByDeckChannel()
    {
        string root = Temp("inactive");
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "sets.xml")))
            {
                var wildDeck = LocalDecks.Get("mage").CardIds;
                wildDeck[0] = PastCard;
                Check(!LocalProfile.IsWildAdmittedCard(InactiveCard), "premise: Inactive card is not Wild-admitted");
                Check(!NativeUIProjection.WildOwnsCard(InactiveCard), "Inactive card leaked into the Wild ownership pool");
                bool baseline = NativeUIProjection.ForcesTestPlayability(true, InactiveCard, false, null);
                foreach (bool pickerWild in new[] { false, true })
                {
                    bool playable = NativeUIProjection.ForcesTestPlayability(true, InactiveCard, pickerWild, () => wildDeck);
                    Check(playable == baseline, "deck channel changed the Inactive card answer, pickerWild=" + pickerWild);
                    Check(!NativeUIProjection.WildOwnsCardInDeck(pickerWild, wildDeck, InactiveCard), "deck channel owns an Inactive card");
                }
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // The cached Wild-admitted set used by collectibility must match the profile predicate card by card.
    private static void WildAdmittedParity()
    {
        string root = Temp("parity");
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "sets.xml")))
            {
                var admitted = LocalProfile.IsWildAdmittedCardIds();
                Check(admitted.Count > 100, "premise: the Wild pool is populated");
                foreach (var id in admitted)
                {
                    Check(LocalProfile.IsWildAdmittedCard(id) && NativeUIProjection.WildOwnsCard(id), "admitted id missing from the cached pool: " + id);
                    Check(NativeUIProjection.IsNativeCollectible(id, profile, true), "admitted id not collectible under Wild: " + id);
                }
                Check(NativeUIProjection.IsNativeCollectible(InactiveCard, profile, true)
                    == NativeUIProjection.IsNativeCollectible(InactiveCard, profile, false),
                    "the Wild channel changed an Inactive card collectibility");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // #87's V16 starter is Core-based, so a new save no longer owns the Classic shop deck: the fixture stands for a
    // player who owns it (the Past card stays unowned and is covered by the Wild channel).
    private static List<string> OwnedMage(LocalProfile profile)
    {
        var cards = LocalDecks.Get("mage").CardIds;
        foreach (string id in cards.Distinct().Where(card => card != PastCard))
            profile.CommitChange(next => { if (next.Collection.All(row => row.Id != id)) next.Collection.Add(new LocalCardCount { Id = id, Count = 2, Acquired = 2 }); return true; });
        return cards;
    }

    // A Wild save reopened, flipped back to the Standard picker and saved again must keep its Past card, and
    // the saved format must follow the picker without rejecting the deck.
    private static void RoundTrip()
    {
        string root = Temp("roundtrip");
        try
        {
            string path = Path.Combine(root, "rt.xml");
            using (var profile = new LocalProfile(path))
            {
                profile.SetPreferredFormat(true);
                var cards = OwnedMage(profile);
                cards[0] = PastCard;
                profile.SaveDeck("Wild rt", "HERO_08", cards);
                Check(profile.PrefersWild, "premise: saved under Wild");
                Check(profile.CustomDeck.Cards.Contains(PastCard), "premise: Past was saved");
            }
            using (var profile = new LocalProfile(path))
            {
                Check(profile.PrefersWild, "Wild format survived first save");
                profile.SetPreferredFormat(false);
                Check(!profile.PrefersWild, "picker flipped back to Standard");
                var cards = profile.CustomDeck.Cards.ToList();
                Check(cards.Contains(PastCard), "Past card lost after flipping picker to Standard");
                profile.SaveDeck("Wild rt 2", "HERO_08", cards);
            }
            using (var profile = new LocalProfile(path))
            {
                Check(profile.CustomDeck.Cards.Contains(PastCard), "Past lost across the round trip");
                Check(profile.IsDeckComplete(profile.CustomDeck.Id), "saved deck no longer complete after round trip");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // A Wild sideboard holding an Inactive (BE_000) card must be rejected even though the picker is Wild.
    // The main deck is a plain Standard paladin deck, so only the sideboard row is under test.
    private static void MixedSideboardInactive()
    {
        Check(LocalProfile.IsWildAdmittedCard(PastSideCard), "premise: sideboard Past card is Wild-admitted");
        Check(!LocalProfile.IsWildAdmittedCard(InactiveCard), "premise: BE_000 is not Wild-admitted");
        var fixture = LocalDecks.Get("paladin");
        var cards = fixture.CardIds;
        Check(cards.Count == 30, "premise: paladin deck complete");
        foreach (string id in cards) Check(!LocalProfile.IsWildAdmittedCard(id), "premise: paladin main deck has no Wild card");
        var boards = new List<LocalSideboard>
        {
            new LocalSideboard { Source = "JAIL_397", Cards = new List<string> { PastSideCard, InactiveCard } }
        };
        bool rejected = false;
        try { LocalShop.ValidateDeck("side", fixture.Hero, cards, boards, true, wild: true); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "a Wild deck must reject an Inactive card in its sideboard");
    }

    // A Standard-format save whose main deck holds a Past card must be rejected on load, not migrated.
    private static void StandardSaveMainPast()
    {
        string root = Temp("stdpast");
        try
        {
            string path = Path.Combine(root, "std.xml");
            using (var profile = new LocalProfile(path)) profile.PersistNewProfile(new ProfileOptions());
            LocalProfileData data;
            using (var file = File.OpenRead(path))
                data = (LocalProfileData)new XmlSerializer(typeof(LocalProfileData)).Deserialize(file);
            data.DeckFormat = null; // Standard
            var cards = LocalDecks.Get("mage").CardIds;
            cards[0] = PastCard;
            data.CustomDecks = new List<LocalCustomDeck>
            {
                new LocalCustomDeck { Id = 1, SortOrder = 1, Name = "std past", Hero = "HERO_08",
                    CardEntries = cards.Select(id => new LocalDeckCard { Id = id }).ToList() }
            };
            data.NextCustomDeckId = 2;
            using (var file = File.Create(path)) new XmlSerializer(typeof(LocalProfileData)).Serialize(file, data);
            bool rejected = false;
            try { using (var profile = new LocalProfile(path)) { } }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "a Standard save with a Past main-deck card must be rejected on load");
        }
        finally { Directory.Delete(root, true); }
    }

    // With no bound save, LedgerDeck must infer Wild from the deck's own Past card.
    private static void UnboundLedgerDeck()
    {
        Check(LocalProfile.Bound == null, "premise: no bound save");
        var cards = LocalDecks.Get("mage").CardIds;
        cards[0] = PastCard;
        var deck = LocalProfile.LedgerDeck("unbound", "HERO_08", cards, null, true, wild: false);
        Check(deck.CardIds.Contains(PastCard), "unbound LedgerDeck must admit a Past main-deck card");
    }

    // Both save paths must admit a Past card before any profile is bound.
    private static void SavePathsBeforeBinding()
    {
        Check(LocalProfile.Bound == null, "premise: no bound save");
        string root = Temp("prebind");
        try
        {
            using (var profile = new LocalProfile(Path.Combine(root, "pre.xml")))
            {
                profile.SetPreferredFormat(true);
                var draft = profile.CreateDraft("prebind", "HERO_08");
                var cards = LocalDecks.Get("mage").CardIds;
                cards[0] = PastCard;
                profile.SaveDraft(draft.Id, "prebind", "HERO_08", cards, 1);
                Check(profile.GetDraft(draft.Id).Cards.Contains(PastCard), "SaveDraft before binding must admit a Past card");
                profile.SaveDeck("prebind main", "HERO_08", cards);
                Check(profile.CustomDeck.Cards.Contains(PastCard), "SaveDeck before binding must admit a Past card");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    // Binding a Wild save (LocalLadder.Initialize publishes LocalProfile.Bound) must open the format channel
    // for a deck whose Past card sits only in a sideboard; with no binding the fast path must reject it.
    private static void BindOpensSideboardChannel()
    {
        var fixture = LocalDecks.TestLoaners.Single(c => c.Hero == "HERO_04" && c.CardIds.Contains("JAIL_397"));
        var main = fixture.CardIds.Where(LocalProfile.KnownLedgerCard).ToList();
        Check(main.Count == 27 && main.Contains("JAIL_397"), "premise: paladin loaner keeps a legal main deck");
        main.Add("CATA_479");
        foreach (string id in LocalDecks.Get("paladin").CardIds)
            if (main.Count < 30 && !main.Contains(id) && LocalProfile.KnownLedgerCard(id)) main.Add(id);
        Check(main.Count == 30 && !main.Any(LocalProfile.IsWildAdmittedCard), "premise: all-Standard padded main deck");
        var boards = new List<LocalSideboard>
        {
            new LocalSideboard { Source = "JAIL_397", Cards = new List<string> { PastSideCard } }
        };
        try
        {
            LocalProfile.Bound = null;
            bool rejected = false;
            try { LocalProfile.LedgerDeck("bound side", fixture.Hero, main, boards, true, wild: false); }
            catch (InvalidOperationException e) { rejected = e.Message.Contains("outside the Wild channel", StringComparison.Ordinal); }
            Check(rejected, "unbound Standard rebuild must reject a Past sideboard card");

            string root = Temp("bind");
            try
            {
                using (var wild = new LocalProfile(Path.Combine(root, "wild.xml")))
                {
                    wild.SetPreferredFormat(true);
                    LocalProfile.Bound = wild;
                    Check(wild.PrefersWild, "premise: the bound save plays Wild");
                    var deck = LocalProfile.LedgerDeck("bound side", fixture.Hero, main, boards, true, wild: false);
                    Check(deck.CardIds.Count == 30, "a bound Wild save must open the Past sideboard channel");
                }
            }
            finally { Directory.Delete(root, true); }
        }
        finally { LocalProfile.Bound = null; }
    }

    // Repeated saves of a Wild deck must not drop its Past card or leave the deck incomplete.
    private static void RepeatedSaves()
    {
        string root = Temp("repeat");
        try
        {
            string path = Path.Combine(root, "rep.xml");
            using (var profile = new LocalProfile(path))
            {
                profile.SetPreferredFormat(true);
                var cards = OwnedMage(profile);
                cards[0] = PastCard;
                profile.SaveDeck("rep", "HERO_08", cards);
                for (int i = 0; i < 3; i++)
                {
                    profile.SaveDeck("rep" + i, "HERO_08", cards);
                    Check(profile.CustomDeck.Cards.Contains(PastCard), "Past lost after save " + i);
                    Check(profile.IsDeckComplete(profile.CustomDeck.Id), "deck incomplete after save " + i);
                }
            }
            using (var profile = new LocalProfile(path))
                Check(profile.CustomDeck.Cards.Contains(PastCard), "Past lost after repeated saves and reopen");
        }
        finally { Directory.Delete(root, true); }
    }

    // 改动92: a Wild-only Past card is visible in the collection but has no crafting entry; its fallback
    // must say the card comes with a Wild deck at game start and needs no crafting, not that no entry exists.
    internal static void WildAdmittedCard_NoCraftEntryExplainsWildGrant()
    {
        // 改动96: EX1_008 is Wild-admitted (scope=Past), so the verbatim-wording fixture must be a plain card that
        // is neither Wild-admitted nor craftable.
        const string PlainUncraftable = "EX1_287";
        Check(LocalProfile.IsWildAdmittedCard(PastCard), "premise: AT_004 is Wild-admitted");
        Check(LocalCrafting.GetIneligibility(PastCard) != CraftIneligibility.None,
            "premise: no craft entry: " + LocalCrafting.GetIneligibility(PastCard));
        Check(!LocalProfile.IsWildAdmittedCard(PlainUncraftable) && LocalCrafting.GetIneligibility(PlainUncraftable) != CraftIneligibility.None,
            "premise: a plain uncraftable, non-Wild card");

        var plan = NativeUIProjection.CollectionEntryRouteFor(PastCard, false, 1, false);
        Check(plan != null, "a Wild Past card must still name a route");
        Check(plan?.Action == NativeUIProjection.CollectionEntryRoute.Fallback,
            "a Wild Past card without an entry must fall back: " + plan?.Action);
        Check(plan?.Message == NativeUIProjection.CollectionEntryNoCraftText(PastCard, true),
            "the fallback must speak the Wild grant text: " + (plan?.Message ?? "null"));
        Check(plan != null && plan.Message.Contains(PastCard, StringComparison.Ordinal),
            "the Wild text must name the card: " + (plan?.Message ?? "null"));
        Check(plan != null && plan.Message.Contains("狂野", StringComparison.Ordinal),
            "the Wild text must say the card comes with a Wild deck: " + (plan?.Message ?? "null"));
        Check(plan != null && plan.Message.Contains("无需合成", StringComparison.Ordinal),
            "the Wild text must say no crafting is needed: " + (plan?.Message ?? "null"));
        Check(plan == null || !plan.Message.Contains("暂无可用的合成入口", StringComparison.Ordinal),
            "a Wild card must not claim there is no crafting entry at all: " + (plan?.Message ?? "null"));

        // The ordinary no-entry wording is unchanged, word for word.
        Check(NativeUIProjection.CollectionEntryNoCraftText(PlainUncraftable, false)
            == PlainUncraftable + " 暂无可用的合成入口，已在收藏页定位到它",
            "the ordinary no-entry text must stay verbatim: " + NativeUIProjection.CollectionEntryNoCraftText(PlainUncraftable, false));

        // Source guard: both production call sites pass the Wild admission, and no bare one-argument call survives.
        string root = RepoRoot.Find("plugin/NativeUIProjection.cs");
        Check(root != null, "the repository root must be readable for the Wild text guard");
        string projection = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProjection.cs"));
        string probe = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        Check(CountOf(projection, "CollectionEntryNoCraftText(string cardId, bool wildAdmitted = false)") == 1,
            "the Wild-aware signature must be defined once");
        Check(CountOf(projection, "CollectionEntryNoCraftText(id, LocalProfile.IsWildAdmittedCard(id))") == 1,
            "the projection fallback must pass the Wild admission once");
        Check(CountOf(probe, "CollectionEntryNoCraftText(card, wildAdmitted)") == 1,
            "the probe popup must pass the Wild admission it computed once");
        Check(SingleArgCalls(projection) == 0 && SingleArgCalls(probe) == 0,
            "no production call may keep the bare one-argument form");
    }

    static int CountOf(string source, string token)
    {
        int n = 0, i = 0;
        while ((i = source.IndexOf(token, i, StringComparison.Ordinal)) >= 0) { n++; i += token.Length; }
        return n;
    }

    static int SingleArgCalls(string source)
    {
        const string token = "CollectionEntryNoCraftText(";
        int n = 0, i = 0;
        while ((i = source.IndexOf(token, i, StringComparison.Ordinal)) >= 0)
        {
            int start = i + token.Length, depth = 1, j = start;
            bool comma = false;
            while (j < source.Length && depth > 0)
            {
                char c = source[j];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (c == ',' && depth == 1) comma = true;
                j++;
            }
            if (!comma) n++;
            i = start;
        }
        return n;
    }

    // 改动93: the fallback popup's title takes the same Wild admission as its body, so a Wild-granted card is
    // never titled "cannot craft" above a body that says no crafting is needed.
    internal static void WildAdmittedCard_FallbackPopupHeaderMatchesBody()
    {
        Check(NativeUIProjection.CollectionEntryNoCraftHeader(true) == "无需合成",
            "the Wild header must say no crafting is needed: " + NativeUIProjection.CollectionEntryNoCraftHeader(true));
        Check(NativeUIProjection.CollectionEntryNoCraftHeader(false) == "无法合成",
            "the ordinary header must keep its wording: " + NativeUIProjection.CollectionEntryNoCraftHeader(false));

        string body = NativeUIProjection.CollectionEntryNoCraftText(PastCard, true);
        Check(body.Contains("无需合成", StringComparison.Ordinal), "the Wild body must say no crafting is needed: " + body);
        Check(body.Contains(NativeUIProjection.CollectionEntryNoCraftHeader(true), StringComparison.Ordinal),
            "the Wild title and body must agree: " + body);

        // Source guard: the popup computes the Wild admission once and reads the header from the one helper; the
        // hardcoded "cannot craft" title must be gone from this slice.
        string root = RepoRoot.Find("plugin/NativeUIProbe.cs");
        Check(root != null, "the repository root must be readable for the header guard");
        string source = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));
        string popup = SliceOf(source, "private static void ShowMissingCraftText(", "private static void ShowMissingCraftingEntry(");
        Check(popup.Length > 0, "the popup body must be findable for the header guard");
        Check(CountOf(source, "CollectionEntryNoCraftHeader(wildAdmitted)") == 1,
            "the popup must read the header from the one projection helper");
        Check(CountOf(popup, "LocalProfile.IsWildAdmittedCard(card)") == 1,
            "the popup must ask the Wild admission exactly once");
        Check(popup.Contains("NativeStrings.Get(", StringComparison.Ordinal),
            "the popup must keep reading a localized string");
        Check(CountOf(popup, "NativeStrings.Get(\"GLUE_COLLECTION_CRAFTING_UNAVAILABLE\", \"无法合成\")") == 0,
            "the popup must not keep a hardcoded header that contradicts the Wild body");
    }

    static string SliceOf(string source, string from, string to)
    {
        int start = source.IndexOf(from, StringComparison.Ordinal);
        int end = start < 0 ? -1 : source.IndexOf(to, start, StringComparison.Ordinal);
        return start < 0 || end < 0 ? "" : source.Substring(start, end - start);
    }

    internal static void Run()
    {
        SameFormatRefreshIsNoOp();
        FormatFlipReentrant();
        SnapshotMismatchRecomputes();
        SupportedSetsNeverHidden();
        NullResolverGatesAgree();
        WildPickerShortCircuitsResolver();
        TwoArgumentLegacyCalls();
        DeckChannelAloneOpensPastCard();
        InactiveStaysClosedByDeckChannel();
        WildAdmittedParity();
        RoundTrip();
        MixedSideboardInactive();
        StandardSaveMainPast();
        UnboundLedgerDeck();
        SavePathsBeforeBinding();
        BindOpensSideboardChannel();
        RepeatedSaves();
        WildAdmittedCard_NoCraftEntryExplainsWildGrant();
        WildAdmittedCard_FallbackPopupHeaderMatchesBody();
    }
}
