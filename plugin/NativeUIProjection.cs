using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

internal enum PackCompletionDisposition { Passthrough, Ignore, Fail, Complete }
internal enum NativeDeckSaveDisposition { Passthrough, Ignore, Save, Reject }

// Native UI boundary helpers shared with standalone checks.
internal static class NativeUIProjection
{
    internal static IEnumerable<string> CosmeticHeroes(LocalProfile profile) =>
        LocalDecks.PlayerHeroes.Concat(profile.OwnedHeroSkins).Distinct(StringComparer.Ordinal);

    internal static IEnumerable<string> CosmeticHeroPool => LocalDecks.PlayerHeroes.Concat(
        LocalShop.Default.HeroSkinIds);

    internal static string FavoriteHero(LocalProfile profile, string baseHero) => profile?.FavoriteHero(baseHero) ?? baseHero;

    // Native shows the golden hero when the vanilla hero is chosen and a golden copy is owned
    // (CollectionManager.GetHeroPremium); alternate skins have no premium version. Matches use the same helper.
    internal static int FavoritePremium(LocalProfile profile, string baseHero, string heroCardId) =>
        profile?.HeroPremium(baseHero, heroCardId) ?? 0;

    // Native total per card across versions. Profile checks that were Normal-only compare against this when
    // the question is "owned at all" and against OwnedCount(id, premium) when it is per version.
    internal static Dictionary<string, int> TotalOwned(LocalProfile profile) => profile.OwnedCards
        .GroupBy(card => card.Id, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.Sum(card => card.Count), StringComparer.Ordinal);

    // 改动93: a picker switch the profile refuses must still be observable. Switching back to Standard is refused
    // while the deck (or sideboard) still holds Wild-only cards, so the text names the cards and the way out; the
    // Wild direction keeps a plain refusal. Pure text so the standalone checks can pin it word for word.
    internal static string FormatSwitchRefusalText(bool toWild) =>
        toWild
            ? "当前牌库含标准模式不支持的卡牌，无法切换为狂野模式；请先移除这些卡或改用标准模式。"
            : "当前牌库含狂野专属卡，无法切换为标准模式；请先移除这些卡或改用狂野模式。";

    // 改动95/98: the Wild channel raises its own refusal (LocalShop) when the main deck has no Wild card but the
    // sideboard still holds a Past card. LocalProfile rethrows it as "Invalid saved local draft." with the channel
    // refusal as InnerException, so the check walks the chain; it matches the refusal's own message prefix, never a
    // bare Contains, so a deck name or an I/O message that merely mentions the phrase cannot open the popup.
    internal const string WildChannelRefusalMarker = "outside the Wild channel";
    internal const string WildChannelRefusalPrefix = "Sideboard card is outside the Wild channel:";

    internal static bool IsWildChannelRefusal(Exception error)
    {
        for (Exception current = error; current != null; current = current.InnerException)
            if (current is InvalidOperationException
                && current.Message != null
                && current.Message.StartsWith(WildChannelRefusalPrefix, StringComparison.Ordinal))
                return true;
        return false;
    }

    // 改动97: the native picker applies Options.SetFormatType before Keep() can refuse the write, and LocalDeckFormat
    // derives from Options.GetFormatType(); a refused switch would otherwise leave the medals, deck header and
    // collection filter on the requested format while the save still prefers the old one. Pure rule: only a request
    // that differs from the remembered format needs that rollback.
    internal static bool FormatSwitchNeedsRollback(bool requestedWild, bool rememberedWild) => requestedWild != rememberedWild;


    // Native collection rows: every owned (card, version) plus one Normal copy of each cosmetic hero.
    internal static IEnumerable<LocalCardCount> CollectionStacks(LocalProfile profile) => profile.OwnedCards
        .Concat(CosmeticHeroes(profile).Select(id => new LocalCardCount { Id = id, Count = 1 }));

    internal sealed class DeckRow
    {
        internal string Id; internal int Premium, Qty;
    }

    // One native deck-contents row per (card, version), in first-seen order.
    // Exact per-copy versions go to SavePremiumDraft; Normal-only decks keep the id path, which accepts missing (ghost) copies.
    internal static void SaveNativeDraft(LocalProfile profile, long id, string name, string hero,
        IReadOnlyList<LocalDeckCard> entries, IReadOnlyList<LocalSideboard> boards, long sortOrder, LocalDeckCosmetics cosmetics = null)
    {
        if (entries.Any(card => card.Premium != 0) || boards.Any(board => board.CardEntries.Any(card => card.Premium != 0)))
            profile.SavePremiumDraft(id, name, hero, entries, sortOrder, boards, cosmetics);
        else profile.SaveDraft(id, name, hero, entries.Select(card => card.Id).ToArray(), sortOrder, boards, cosmetics);
    }

    internal static List<DeckRow> DeckRows(IEnumerable<LocalDeckCard> entries)
    {
        var rows = new List<DeckRow>();
        foreach (var group in entries.GroupBy(entry => new { entry.Id, entry.Premium }))
            rows.Add(new DeckRow { Id = group.Key.Id, Premium = group.Key.Premium, Qty = group.Count() });
        return rows;
    }

    internal static void SelectCardBack(LocalProfile profile, int id, bool favorite)
    {
        if (!profile.OwnedCardBacks.Contains(id)) throw new InvalidOperationException("Card back is not owned.");
        profile.SetCardBackFavorite(id, favorite);
    }

    // Only the vanilla hero has a premium version, and only an owned one can be chosen. The profile stores the
    // hero card; FavoritePremium derives the version back from ownership, as native GetHeroPremium does.
    internal static void SelectHeroVersion(LocalProfile profile, string heroClass, string id, bool favorite, int premium)
    {
        if (premium != 0 && (premium != 1 || id != heroClass || profile.OwnedCount(id, 1) == 0))
            throw new InvalidOperationException("Hero version is not owned for this class.");
        SelectHeroSkin(profile, heroClass, id, favorite);
    }

    internal static void SelectHeroSkin(LocalProfile profile, string heroClass, string id, bool favorite)
    {
        if (!LocalDecks.PlayerHeroes.Contains(heroClass) || (id != heroClass
            && (!profile.OwnedHeroSkins.Contains(id) || !LocalShop.Default.IsHeroSkinForClass(heroClass, id))))
            throw new InvalidOperationException("Hero skin is not owned for this class.");
        if (favorite || FavoriteHero(profile, heroClass) == id)
            profile.SetFavoriteHeroSkin(heroClass, favorite ? id : heroClass);
    }

    internal static IEnumerable<int> DisplayableSetIds(IEnumerable<int> sets) => sets.Where(LocalCardCatalog.InActiveMetaSet).Distinct();
    // A window admission can belong to an otherwise inactive set (M.O.T.H.E.R. in BE).
    // Expose that set only for owned, admitted grants; card admission still governs its contents.
    internal static IEnumerable<int> DisplayableSetIds(IEnumerable<int> sets, IEnumerable<LocalCardCount> owned) =>
        DisplayableSetIds(sets).Concat(OwnedGrantOnlyIds(owned).Select(id => (int)SabberStoneCore.Model.Cards.FromId(id).Set)).Distinct();
    // The collection manager's set list follows the same format gate as IsNativeCollectible: a set is Wild-only
    // when every supported card in it is natively collectible only through the Wild channel, so a Standard picker
    // that kept it would show a set of cards none of which can be added. Every other set — and the Inactive filter
    // the union already applies — keeps the answer it had.
    internal static IEnumerable<int> WildOnlyDisplayableSets(IEnumerable<string> supportedIds, LocalProfile profile) =>
        supportedIds.Select(SabberStoneCore.Model.Cards.FromId).Where(card => card != null).GroupBy(card => (int)card.Set)
            .Where(group => group.All(card => !IsNativeCollectible(card.Id, profile)))
            .Select(group => group.Key).Distinct();
    internal static IEnumerable<int> FormatGatedDisplayableSets(bool wild, IEnumerable<int> sets, IEnumerable<int> wildOnlySets) =>
        wild ? sets : sets.Where(set => !wildOnlySets.Contains(set));
    // The native set list is a snapshot taken when the collection is first published, and the picker and the
    // collection's set filter switch Standard/Wild at runtime. Re-gate the list currently shown for the live format:
    // the sets every supported card belongs to stay part of the input, so a set the Standard gate dropped comes back
    // under Wild. Bootstrap and every runtime switch run this same entry point.
    internal static IEnumerable<int> RefreshedDisplayableSets(bool wild, IEnumerable<int> shown, IEnumerable<int> supportedSets,
            LocalProfile profile, IEnumerable<string> supportedIds) =>
        FormatGatedDisplayableSets(wild, DisplayableSetIds(shown.Concat(supportedSets), profile.OwnedCards),
            WildOnlyDisplayableSets(supportedIds, profile));
    internal static IReadOnlyDictionary<string, int> CoreGrantCounts(IReadOnlyDictionary<string, int> owned,
        Func<string, int> nativeCount)
    {
        var grants = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var card in owned.Where(pair => LocalCoreProgression.ById.ContainsKey(pair.Key)))
        {
            int count = nativeCount(card.Key);
            if (count < 0 || count > card.Value) throw new InvalidOperationException("Native Core ownership exceeds profile.");
            if (count < card.Value) grants.Add(card.Key, card.Value - count);
        }
        return grants;
    }

    // Shop purchases grant Normal copies: compare the profile's Normal ledger with native's Normal stack only
    // (native's total also spans premium versions the shop never touches).
    internal static Dictionary<string, int> ShopGrantCounts(IReadOnlyDictionary<string, int> profileNormal,
        IEnumerable<string> cardIds, Func<string, int> nativeNormal)
    {
        var grants = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string id in cardIds.Distinct(StringComparer.Ordinal))
        {
            int delta = profileNormal[id] - nativeNormal(id);
            if (delta < 0) throw new InvalidOperationException("Native collection exceeds local shop ownership");
            if (delta > 0) grants.Add(id, delta);
        }
        return grants;
    }

    // Premium copies the profile owns beyond what native holds, per (card, version). Never negative: native copies
    // are not removed here. Heroes are excluded (RefreshCosmetics owns the golden hero).
    internal static List<(string Id, int Premium, int Count)> PremiumGrantDeltas(IEnumerable<LocalCardCount> owned,
        Func<string, int, int> nativeCount, Func<string, bool> excluded)
    {
        var deltas = new List<(string, int, int)>();
        foreach (var group in owned.Where(card => card.Premium > 0 && card.Count > 0 && !excluded(card.Id))
            .GroupBy(card => (card.Id, card.Premium)).OrderBy(group => group.Key.Id, StringComparer.Ordinal).ThenBy(group => group.Key.Premium))
        {
            int missing = group.Sum(card => card.Count) - nativeCount(group.Key.Id, group.Key.Premium);
            if (missing > 0) deltas.Add((group.Key.Id, group.Key.Premium, missing));
        }
        return deltas;
    }

    // Offline the client never receives Core's launch event timing, so it marks owned Core cards
    // unplayable. Only engine-supported Core unlocks bypass it; ownership rules still apply.
    internal static bool ForcesCorePlayability(bool active, string cardId) =>
        active && LocalCoreProgression.IsAvailable(cardId);

    // #87: offline the client has no set-rotation timings, so it calls every set Standard. These answer instead, from the
    // engine's Standard rule (LocalCardCatalog.IsStandard). Null leaves the client's own answer (inactive, or not ours).
    // A card: Wild when the engine knows it as a collectible card outside Standard (Basic, Classic, Hall of Fame).
    // Memoized: the client asks for every card in every filter pass (EntityBase.GetCardSet is hot). The meta is fixed per process.
    private static readonly Dictionary<string, bool?> nativeWild = new Dictionary<string, bool?>(StringComparer.Ordinal);
    internal static bool? NativeCardIsWild(bool active, string cardId)
    {
        if (!active || cardId == null) return null;
        lock (nativeWild)
        {
            if (nativeWild.TryGetValue(cardId, out bool? known)) return known;
            SabberStoneCore.Model.Card card;
            try { card = SabberStoneCore.Model.Cards.FromId(cardId); } catch (KeyNotFoundException) { card = null; }
            // Heroes (base heroes are Basic-set collectibles, skins HERO_SKINS) are never Wild cards: leave them to the client.
            // An unreleased meta set's cards (BE) are not Wild either, just not out yet: like their set, leave them to the client.
            bool? wild = card == null || !card.Collectible || card.Type == SabberStoneCore.Enums.CardType.HERO
                || LocalCardCatalog.IsUnreleasedMetaSet((int)card.Set) ? (bool?)null : !LocalCardCatalog.IsStandard(card);
            nativeWild[cardId] = wild;
            return wild;
        }
    }
    // A set: rotated unless it is an active-meta set or EVENT; INVALID (cards whose set arrives only with server timings,
    // Core reprints among them) and an unreleased meta set (a future expansion) keep the client's answer.
    internal const int NativeEventSet = 1941, NativeLegacySet = 1635;
    // Only real card sets are answered: a set holding some engine collectible non-hero card, or Legacy (NativeFallbackSet);
    // hero skins, Tavern Brawl, Battlegrounds, missions and other non-card sets keep the client's answer.
    private static readonly Lazy<HashSet<int>> engineCardSets = new Lazy<HashSet<int>>(() => new HashSet<int>(
        SabberStoneCore.Model.Cards.All.Where(card => card.Collectible && card.Type != SabberStoneCore.Enums.CardType.HERO)
            .Select(card => (int)card.Set)) { NativeLegacySet });
    internal static bool? NativeSetIsRotated(bool active, int setId)
    {
        if (!active || setId == 0 || LocalCardCatalog.IsUnreleasedMetaSet(setId) || !engineCardSets.Value.Contains(setId)) return null;
        return !(setId == NativeEventSet || LocalCardCatalog.IsStandardSet(setId));
    }
    // The set the client shows for a card it has no set for (INVALID): Legacy for a Wild Basic/Classic card, so set
    // filters, which work by set, treat it as Wild like the Classic (EXPERT1) cards that keep their own set. Null keeps it.
    internal static int? NativeFallbackSet(bool active, string cardId) =>
        NativeCardIsWild(active, cardId) == true ? NativeLegacySet : (int?)null;

    // This bypasses unavailable native event timing; collection ownership is checked separately.
    // Wild-admitted cards are playable in the native editor even though they are never owned: the Wild
    // channel grants them at deck start (LocalProfile.WildDeckOwnedCount / NativeUIProjection.StartOwned).
    // The Wild branch follows the same rule as the other two gates (WildOwnsCardInEditedDeck): the picker's
    // format OR the deck being edited holding an admitted card. The match start follows the deck
    // (LocalShop.LedgerDeck admits it and NativeMatch fixes the engine game to FT_WILD), so a saved Wild deck
    // opened under a Standard picker must keep its Past cards playable. A Standard deck is unaffected.
    private static readonly Lazy<HashSet<string>> testStandardIds = new Lazy<HashSet<string>>(() =>
        new HashSet<string>(LocalDecks.TestStandardCardIds, StringComparer.Ordinal));
    internal static bool ForcesTestPlayability(bool active, string cardId, bool wild = false,
        Func<IEnumerable<string>> deckCards = null) =>
        active && cardId != null && (testStandardIds.Value.Contains(cardId) || LocalDecks.IsLegalDeckbuildingCard(cardId)
            || WildOwnsCardInEditedDeck(wild, deckCards, cardId));

    // A deck's hero card goes through the same event check when its deck box is opened or picked. The client ties
    // Illidan (HERO_10) to the "bt_gameplay" event, which is never active offline, so Demon Hunter decks showed
    // "This class is not yet available." The other base heroes use "always".
    internal static bool ForcesHeroPlayability(bool active, string cardId) =>
        active && cardId != null && LocalDecks.PlayerHeroes.Contains(cardId);

    internal static bool AcknowledgeAndRefreshCore(LocalProfile profile, string matchId, Action refresh, out Exception refreshError)
    {
        refreshError = null;
        bool acknowledged = profile.AcknowledgeRewardPresentation(matchId);
        try { refresh(); }
        catch (Exception error) { refreshError = error; }
        return acknowledged;
    }

    internal static int DeckCopyCount(IEnumerable<string> ids, string cardId) =>
        ids.Count(id => LocalCardCatalog.CopyGroup(id) == LocalCardCatalog.CopyGroup(cardId));

    // Wild decks own their admitted cards at deck start (LocalProfile.WildDeckOwnedCount), so the native editor must
    // let them into a Wild deck even though CollectionManager reports zero copies. The format gate lives in the caller.
    internal static bool WildOwnsCard(string cardId) => LocalProfile.IsWildAdmittedCard(cardId);

    // The native editor's ownership gate follows the deck being edited, not only the picker, with the same wildDeck
    // rule as LocalProfile (PrefersWild || deck holds a Wild-admitted card; :1310, :1399, :1449, :2069). A saved Wild
    // deck stays Wild after the picker is flipped back to Standard, so its Past cards must not be reported missing;
    // the picker's Wild choice still opens the first Past card of a deck that holds none yet.
    internal static bool WildOwnsCardInDeck(bool wildFormat, IEnumerable<string> deckCards, string cardId) =>
        WildOwnsCardInEditedDeck(wildFormat, () => deckCards, cardId);

    // The same rule for a caller that only reaches the deck lazily (GameUtils.IsCardCollectible carries no deck):
    // the Wild check answers before the deck is resolved, so a Standard picker over a Standard deck never does.
    // A null resolver means the caller has no deck in hand (the playability prefix asks before one is open):
    // the deck channel is then closed and only the picker's format answers.
    internal static bool WildOwnsCardInEditedDeck(bool wildFormat, Func<IEnumerable<string>> deckCards, string cardId) =>
        WildOwnsCard(cardId) && (wildFormat || (deckCards?.Invoke()?.Any(LocalProfile.IsWildAdmittedCard) ?? false));

    // Retail caps the native deck tray at 27 decks (DeckTrayDeckListContent 27 slots + 2 spare sections, picker pages
    // are dynamic). SoloStone raises the tray to NativeDeckLimit (NativeDeckLimits transpiles the native literals).
    // CreateTraySections instantiates its TraySection prefab in a loop bounded only by the shifted section literal, and
    // DeckPickerTrayDisplay.GetDeckPageCount pages decks dynamically (9 per page), so the tray has no fixed ceiling of
    // its own: it holds every personal deck up to the personal cap plus every loaner, which never count against it.
    internal const int RetailDeckLimit = 27;
    internal const int MaximumPersonalDecks = LocalProfile.MaximumCustomDecks;
    // Most loaners a normal tray projects (the eleven Core starters; the vendor build pins eight).
    internal const int PlayerLoanerCapacity = 11;
    internal const int NativeDeckLimit = MaximumPersonalDecks + PlayerLoanerCapacity;
    // The native tray literals 25/26/27 (last/limit slots) and 29 (sections incl. 2 spare) shift by the same amount.
    internal static int TraySlots(int retail)
    {
        if (retail != 25 && retail != 26 && retail != RetailDeckLimit && retail != 29)
            throw new ArgumentOutOfRangeException(nameof(retail));
        return retail + NativeDeckLimit - RetailDeckLimit;
    }
    internal const long LegacyPersonalDeckId = 910000001L;
    internal const long FirstAllocatedPersonalDeckId = 910000010L;
    private static readonly string[] DeckKeys = { "custom", "mage", "warrior", "priest", "mage-frost", "warrior-control", "priest-combo", "paladin", "paladin-control"
#if ENGINE_SOURCE
        , LocalDecks.TestShowcaseId, LocalDecks.TestDecisionsId, LocalDecks.TestStandardBatch1Id,
        "test-standard-batch-2-warrior", "test-standard-batch-2-priest", "test-standard-batch-2-mage", "test-standard-batch-2-paladin",
        "test-standard-batch-2-druid", "test-standard-batch-2-rogue", "test-standard-batch-2-warlock",
        "test-standard-batch-2-hunter", "test-standard-batch-2-shaman", "test-standard-batch-2-demonhunter", LocalDecks.TestRushSilenceId,
        "test-standard-extra-warrior", "test-standard-extra-priest", "test-standard-extra-druid", "test-standard-extra-hunter", "test-standard-extra-demonhunter", "test-standard-extra-rogue",
        "test-deathknight-rainbow", "test-deathknight-frost", "test-deathknight-unholy", "test-deathknight-blood", "test-deathknight-buu",
        "test-standard-more-warrior", "test-standard-more-priest", "test-standard-more-mage", "test-standard-more-paladin",
        "test-standard-more-druid", "test-standard-more-rogue", "test-standard-more-warlock", "test-standard-more-hunter",
        "test-standard-more-shaman", "test-standard-more-demonhunter",
        "test-standard-b10-warrior", "test-standard-b10-priest", "test-standard-b10-mage", "test-standard-b10-paladin",
        "test-standard-b10-druid", "test-standard-b10-rogue", "test-standard-b10-warlock", "test-standard-b10-hunter",
        "test-standard-b10-shaman", "test-standard-b10-demonhunter", "test-standard-b10-deathknight",
        "test-standard-b10-deathknight-2",
        "test-standard-mecha-warrior", "test-standard-mecha-priest", "test-standard-mecha-mage", "test-standard-mecha-paladin",
        "test-standard-mecha-druid", "test-standard-mecha-rogue", "test-standard-mecha-warlock", "test-standard-mecha-hunter",
        "test-standard-mecha-shaman", "test-standard-mecha-demonhunter", "test-standard-mecha-deathknight", "test-standard-mecha-deathknight-2",
        "test-standard-rewind-rogue", "test-standard-rewind-mage", "test-standard-rewind-warlock", "test-standard-rewind-shaman", "test-standard-rewind-paladin",
        "test-standard-rewind-druid", "test-standard-rewind-warrior", "test-standard-rewind-priest", "test-standard-rewind-demonhunter", "test-standard-rewind-hunter",
        "test-keywords-cfa-paladin", "test-keywords-cfa-hunter",
        "test-keywords-cfa-warrior", "test-keywords-cfa-shaman", "test-keywords-cfa-priest", "test-keywords-cfa-mage",
        "test-standard-cardstate-mage", "test-standard-cardstate-shaman", "test-standard-cardstate-warlock", "test-standard-cardstate-warrior",
        "test-standard-cardstate-druid", "test-standard-cardstate-hunter", "test-standard-cardstate-paladin", "test-standard-cardstate-priest",
        "test-standard-b11-warrior", "test-standard-b11-priest", "test-standard-b11-mage", "test-standard-b11-paladin",
        "test-standard-b11-druid", "test-standard-b11-rogue", "test-standard-b11-warlock", "test-standard-b11-hunter",
        "test-standard-b11-shaman",
        "showcase-rogue-imbue", "showcase-death-knight-dark-gift", "showcase-demon-hunter-outcast", "showcase-druid-quest-tokens", "showcase-hunter-kindred-beasts", "showcase-mage-leylines", "showcase-paladin-pure-holy", "showcase-priest-imbue", "showcase-shaman-herald", "showcase-warlock-dragon-shred", "showcase-warrior-armor-herald", "showcase-rogue-prepare-combo",
        "player-rogue-imbue", "player-warlock-dragon-shred", "player-warrior-armor-herald",
        "player-core-mage", "player-core-paladin", "player-core-priest", "player-core-warrior", "player-core-druid", "player-core-hunter", "player-core-rogue", "player-core-shaman", "player-core-warlock", "player-core-demonhunter", "player-core-deathknight",
        "test-standard-azalina-priest"
#endif
#if STANDARD_PROOF
        , "proof-mage", "proof-warrior"
#endif
    };
    // Native GameUtils.GetAllCollectibleCardIds: CollectionManager.InitImpl registers a Normal and a Golden collectible
    // entry for each id. Cards outside it exist natively only once owned (from the collection packet) and only in the
    // owned version, so they never list as missing and CanUpgradeCardToGolden answers NotUpgradable.
    internal static List<string> NativeCollectiblePool(IEnumerable<string> craftable, IEnumerable<LocalCardCount> owned = null) => Supported.Concat(CosmeticHeroPool)
        .Concat(craftable ?? Enumerable.Empty<string>()).Concat(OwnedGrantOnlyIds(owned)).Concat(WildAdmittedIds())
        .Distinct(StringComparer.Ordinal).OrderBy(id => id).ToList();
    private static bool AdmittedGrantOnly(string id) => LocalWelcomeGift.HistoricalCardIds.Contains(id)
        && LocalProfile.KnownLedgerCard(id) && LocalCardCatalog.InActiveMeta(SabberStoneCore.Model.Cards.FromId(id));
    private static IEnumerable<string> OwnedGrantOnlyIds(IEnumerable<LocalCardCount> owned) =>
        (owned ?? Enumerable.Empty<LocalCardCount>()).Where(card => card.Count > 0 && AdmittedGrantOnly(card.Id)).Select(card => card.Id);
    // Deck-slot collectibility: native EvaluateSlot checks it before ownership, so narrowing it turns missing cards
    // (blue ghosts) into invalid ones. Keep the historical predicate and only add owned admitted grants. The Wild
    // branch follows the format like ForcesTestPlayability: Past cards are collectible in Wild only, and every card
    // that is not Wild-admitted keeps its answer in both formats.
    internal static bool IsNativeCollectible(string id, LocalProfile profile, bool wild = false) =>
        Supported.Contains(id) || LocalDecks.TestStandardCardIds.Contains(id) || CosmeticHeroPool.Contains(id)
        || (wild && WildAdmittedIds().Contains(id))
        || (AdmittedGrantOnly(id) && profile.TotalOwnedCount(id) > 0);

    // The predicate GameUtils.IsCardCollectible must answer with: its Wild branch takes the deck being edited as
    // well as the picker (WildOwnsCardInEditedDeck), so a saved Wild deck keeps its Past cards listed.
    internal static bool IsNativeCollectibleInEditedDeck(string id, LocalProfile profile, bool wildFormat,
        Func<IEnumerable<string>> deckCards) =>
        IsNativeCollectible(id, profile, WildOwnsCardInEditedDeck(wildFormat, deckCards, id));
    // The Wild pool's Past cards: visible and deckable in Wild, never owned (the pool grants them at deck start).
    private static HashSet<string> WildAdmittedIds() => wildAdmittedIds.Value;
    private static readonly Lazy<HashSet<string>> wildAdmittedIds = new Lazy<HashSet<string>>(() =>
        new HashSet<string>(LocalProfile.IsWildAdmittedCardIds(), StringComparer.Ordinal));
    internal static readonly HashSet<string> Supported = new HashSet<string>(LocalEconomy.Catalog.Select(c => c.Id)
#if STANDARD_PROOF
        .Concat(ProofDecks.Get("proof-mage").CardIds).Concat(ProofDecks.Get("proof-warrior").CardIds)
#endif
        , StringComparer.Ordinal);
    private static readonly Dictionary<string, SabberStoneCore.Model.Card> PreviewCards = LocalDecks.CustomCards
        .Concat(LocalDecks.TestStandardCardIds.Select(SabberStoneCore.Model.Cards.FromId))
        .Concat(LocalProfile.IsWildAdmittedCardIds().Select(SabberStoneCore.Model.Cards.FromId).Where(card => card != null))
#if ENGINE_SOURCE
        .Concat(SabberStoneCore.CardSets.Client.StandardSets.CollectibleIds.Select(SabberStoneCore.Model.Cards.FromId)
            .Where(card => card.Type == SabberStoneCore.Enums.CardType.LOCATION
                || SabberStoneCore.Model.QuestDefinition.TryGet(card.AssetId, out _)))
#endif
#if STANDARD_PROOF
        .Concat(StandardProofNative.DefinitionIds.Select(SabberStoneCore.Model.Cards.FromId))
#endif
        .Concat(LocalCardCatalog.CardStateGeneratedIds.Select(SabberStoneCore.Model.Cards.FromId))
        .Concat(LocalCardCatalog.SupplementalGeneratedIds.Select(SabberStoneCore.Model.Cards.FromId).Where(card => card != null))
        .Concat(LocalCardCatalog.LegacyGeneratedPublicIds.Select(SabberStoneCore.Model.Cards.FromId).Where(card => card != null))
        .GroupBy(card => card.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    private static readonly HashSet<SabberStoneCore.Enums.GameTag> DefinitionTags = new HashSet<SabberStoneCore.Enums.GameTag> {
        SabberStoneCore.Enums.GameTag.COLLECTIBLE, SabberStoneCore.Enums.GameTag.CLASS,
        SabberStoneCore.Enums.GameTag.CARDTYPE, SabberStoneCore.Enums.GameTag.RARITY,
        SabberStoneCore.Enums.GameTag.CARDRACE, SabberStoneCore.Enums.GameTag.ELITE,
        SabberStoneCore.Enums.GameTag.COST, (SabberStoneCore.Enums.GameTag)2837, SabberStoneCore.Enums.GameTag.ATK,
        SabberStoneCore.Enums.GameTag.HEALTH, SabberStoneCore.Enums.GameTag.DAMAGE, SabberStoneCore.Enums.GameTag.SPELLPOWER,
        SabberStoneCore.Enums.GameTag.AFFECTED_BY_SPELL_POWER, SabberStoneCore.Enums.GameTag.BATTLECRY,
        SabberStoneCore.Enums.GameTag.DEATHRATTLE, SabberStoneCore.Enums.GameTag.SECRET,
        SabberStoneCore.Enums.GameTag.TAUNT, SabberStoneCore.Enums.GameTag.CHARGE,
        SabberStoneCore.Enums.GameTag.RUSH, SabberStoneCore.Enums.GameTag.DIVINE_SHIELD,
        SabberStoneCore.Enums.GameTag.STEALTH, SabberStoneCore.Enums.GameTag.WINDFURY,
        SabberStoneCore.Enums.GameTag.POISONOUS, SabberStoneCore.Enums.GameTag.FREEZE,
        SabberStoneCore.Enums.GameTag.CANT_ATTACK, SabberStoneCore.Enums.GameTag.CANT_BE_TARGETED_BY_SPELLS,
        SabberStoneCore.Enums.GameTag.CANT_BE_TARGETED_BY_HERO_POWERS, SabberStoneCore.Enums.GameTag.AURA,
        SabberStoneCore.Enums.GameTag.ADJACENT_BUFF, SabberStoneCore.Enums.GameTag.ENRAGED,
        SabberStoneCore.Enums.GameTag.SILENCE,
        (SabberStoneCore.Enums.GameTag)2196, (SabberStoneCore.Enums.GameTag)2197,
        (SabberStoneCore.Enums.GameTag)2198, (SabberStoneCore.Enums.GameTag)4058
#if ENGINE_SOURCE
        , SabberStoneCore.Enums.GameTag.LOCATION_ACTION_COST, SabberStoneCore.Enums.GameTag.LOCATION_ACTION_COOLDOWN
#endif
#if STANDARD_PROOF
        , (SabberStoneCore.Enums.GameTag)1635, (SabberStoneCore.Enums.GameTag)1720,
        (SabberStoneCore.Enums.GameTag)1743, (SabberStoneCore.Enums.GameTag)2045
#endif
    };
    private static readonly HashSet<SabberStoneCore.Enums.GameTag> FlattenedDbfTags = new HashSet<SabberStoneCore.Enums.GameTag> {
        SabberStoneCore.Enums.GameTag.CHARGE, SabberStoneCore.Enums.GameTag.COUNTER,
        SabberStoneCore.Enums.GameTag.DIVINE_SHIELD, SabberStoneCore.Enums.GameTag.FREEZE,
        SabberStoneCore.Enums.GameTag.SECRET, SabberStoneCore.Enums.GameTag.SILENCE,
        SabberStoneCore.Enums.GameTag.SPELLPOWER, SabberStoneCore.Enums.GameTag.TAUNT,
        SabberStoneCore.Enums.GameTag.WINDFURY
    };
#if STANDARD_PROOF
    internal static bool UseOriginalProofDefinition(string id) => StandardProofNative.CollectibleIds.Contains(id);
#endif
    internal static bool SupportsPreview(string id) => id != null && PreviewCards.ContainsKey(id);
    internal static bool TryGetDefinitionTag(bool definitionContext, bool definitionsLoaded,
        bool canonicalDefinition, string id, int nativeTag, out int value)
    {
        value = 0;
        if (!definitionContext || !definitionsLoaded || !canonicalDefinition
            || id == null || !PreviewCards.TryGetValue(id, out var card)) return false;
        var engineTag = (SabberStoneCore.Enums.GameTag)nativeTag;
#if ENGINE_SOURCE
        if ((nativeTag == 2352 || nativeTag == 2353) && card.Type != SabberStoneCore.Enums.CardType.LOCATION) return false;
#endif
        if (!DefinitionTags.Contains(engineTag) && !IsModernQuestDefinitionTag(card, engineTag)) return false;
        if (engineTag == SabberStoneCore.Enums.GameTag.HEALTH && card.Type == SabberStoneCore.Enums.CardType.WEAPON)
            engineTag = SabberStoneCore.Enums.GameTag.DURABILITY;
        value = card[engineTag];
        return true;
    }
    internal static bool TryGetDbfTag(bool uiContext, string id, int nativeTag, out int value)
    {
        value = 0;
        if (!uiContext || id == null || !PreviewCards.TryGetValue(id, out var card)) return false;
        var engineTag = (SabberStoneCore.Enums.GameTag)nativeTag;
#if ENGINE_SOURCE
        if ((nativeTag == 2352 || nativeTag == 2353) && card.Type != SabberStoneCore.Enums.CardType.LOCATION) return false;
#endif
        if (!DefinitionTags.Contains(engineTag) && !FlattenedDbfTags.Contains(engineTag)
            && !IsModernQuestDefinitionTag(card, engineTag)) return false;
        if (engineTag == SabberStoneCore.Enums.GameTag.HEALTH && card.Type == SabberStoneCore.Enums.CardType.WEAPON)
            engineTag = SabberStoneCore.Enums.GameTag.DURABILITY;
        value = card[engineTag];
        if (FlattenedDbfTags.Contains(engineTag) && card.RefTags.TryGetValue(engineTag, out int referenced))
            value = Math.Max(value, referenced);
        return true;
    }
    internal static bool TryGetReferencedTag(bool context, string id, int nativeTag, out int value)
    {
        value = 0;
        var tag = (SabberStoneCore.Enums.GameTag)nativeTag;
        if (!context || !FlattenedDbfTags.Contains(tag) || id == null || !PreviewCards.TryGetValue(id, out var card)) return false;
        card.RefTags.TryGetValue(tag, out value);
        return true;
    }
    private static bool IsModernQuestDefinitionTag(SabberStoneCore.Model.Card card, SabberStoneCore.Enums.GameTag tag)
    {
#if ENGINE_SOURCE
        if (!SabberStoneCore.Model.QuestDefinition.TryGet(card.AssetId, out var quest)) return false;
        return tag == SabberStoneCore.Enums.GameTag.QUEST
            || tag == SabberStoneCore.Enums.GameTag.QUEST_PROGRESS_TOTAL
            || tag == SabberStoneCore.Enums.GameTag.QUEST_REWARD_DATABASE_ID
            || (tag == SabberStoneCore.Enums.GameTag.REPEATABLE && quest.Repeatable);
#else
        return false;
#endif
    }
    internal static bool TryGetAuditDefinitionTag(bool canonicalDefinition, string id,
        int nativeTag, out int value) => TryGetDefinitionTag(
        true, true, canonicalDefinition, id, nativeTag, out value);
    internal static bool DefinitionContext(bool active, bool auditingOriginal, bool sceneInitialized,
        bool uiContext, string screen) => active && !auditingOriginal && sceneInitialized
        && (uiContext || screen == "Starting" || screen == "Playing");
    internal static bool LiveFrameIsStable(bool playing, bool hasFront, bool frontBusy,
        bool processingPower, int queuedPower, int nativeTurn, int engineTurn) => playing && hasFront
        && !frontBusy && !processingPower && queuedPower == 0 && nativeTurn == engineTurn;
    internal static bool TransportTagMatches(bool nativePresent, int nativeValue,
        bool expectedPresent, int expectedValue) => nativePresent == expectedPresent
        && (!expectedPresent || nativeValue == expectedValue);
    internal static bool TestControlTransportTagMatches(int tag, SabberStoneCore.Enums.CardType type,
        bool nativePresent, int nativeValue, bool expectedPresent, int expectedValue) =>
        TransportTagMatches(nativePresent, nativeValue, expectedPresent, expectedValue)
        // OnHideEntity writes printed ATK/HEALTH/COST and DAMAGE=0, including on enchantments.
        || (nativeValue == 0 && expectedValue == 0
            && type == SabberStoneCore.Enums.CardType.ENCHANTMENT
            && (tag == (int)SabberStoneCore.Enums.GameTag.DAMAGE
                || tag == (int)SabberStoneCore.Enums.GameTag.ATK
                || tag == (int)SabberStoneCore.Enums.GameTag.HEALTH
                || tag == (int)SabberStoneCore.Enums.GameTag.COST));
    internal static bool DefinitionTagMatches(bool canonicalDefinition, int attachedValue,
        int expectedValue) => !canonicalDefinition || attachedValue == expectedValue;
    internal static bool TryResolveVisibleEngineEntity(string nativeCardId, int entityId,
        Func<int, SabberStoneCore.Model.Entities.IPlayable> lookup, Func<string, string> transportCardId,
        out SabberStoneCore.Model.Entities.IPlayable engineEntity)
    {
        engineEntity = null;
        if (!SupportsPreview(nativeCardId)) return false;
        var candidate = lookup(entityId);
        var card = candidate?.Card;
        if (card == null || !string.Equals(transportCardId(card.Id), nativeCardId, StringComparison.Ordinal)) return false;
        engineEntity = candidate;
        return true;
    }
    internal static long DeckId(string key)
    {
#if STANDARD_PROOF
        if (key == "proof-mage") return 900000001L;
        if (key == "proof-warrior") return 900000002L;
#endif
#if ENGINE_SOURCE
        // Test loaners reserve 900000010..900000039, DK band 900000040..900000049 and seat band
        // 900000050..900000079 and keyword band 900000130..149, card-state band 900000150..158, batch-11 band 900000170..179; personal IDs start at 910000010. Mechanic-families seats: 900000029..39 and 900000047; Azalina 20-card loaner: 900000049.
        if (key == "test-standard-azalina-priest") return 900000049L;
        if (key == "test-keywords-cfa-paladin") return 900000130L;
        if (key == "test-keywords-cfa-hunter") return 900000131L;
        if (key == "test-keywords-cfa-warrior") return 900000132L;
        if (key == "test-keywords-cfa-shaman") return 900000133L;
        if (key == "test-keywords-cfa-priest") return 900000134L;
        if (key == "test-keywords-cfa-mage") return 900000135L;
        if (key == "test-deathknight-rainbow") return 900000040L;
        if (key == "test-deathknight-frost") return 900000041L;
        if (key == "test-deathknight-unholy") return 900000042L;
        if (key == "test-deathknight-blood") return 900000043L;
        if (key == "test-deathknight-buu") return 900000044L;
        if (key == "test-standard-cardstate-druid") return 900000150L;
        if (key == "test-standard-cardstate-priest") return 900000154L;
        if (key == "test-standard-cardstate-mage") return 900000152L;
        if (key == "test-standard-cardstate-hunter") return 900000151L;
        if (key == "test-standard-cardstate-paladin") return 900000153L;
        if (key == "test-standard-cardstate-shaman") return 900000155L;
        if (key == "test-standard-cardstate-warlock") return 900000156L;
        if (key == "test-standard-cardstate-warrior") return 900000158L;
        if (key == "showcase-rogue-imbue") return 900000200L;
        if (key == "showcase-death-knight-dark-gift") return 900000201L;
        if (key == "showcase-demon-hunter-outcast") return 900000202L;
        if (key == "showcase-druid-quest-tokens") return 900000203L;
        if (key == "showcase-hunter-kindred-beasts") return 900000204L;
        if (key == "showcase-mage-leylines") return 900000205L;
        if (key == "showcase-paladin-pure-holy") return 900000206L;
        if (key == "showcase-priest-imbue") return 900000207L;
        if (key == "showcase-shaman-herald") return 900000208L;
        if (key == "showcase-warlock-dragon-shred") return 900000209L;
        if (key == "showcase-warrior-armor-herald") return 900000210L;
        if (key == "showcase-rogue-prepare-combo") return 900000211L;
        if (key == "player-rogue-imbue") return 900000212L;
        if (key == "player-warlock-dragon-shred") return 900000213L;
        if (key == "player-warrior-armor-herald") return 900000214L;
        // Core starter loaners (#57) reserve 900000215..900000225.
        if (key == "player-core-mage") return 900000215L;
        if (key == "player-core-paladin") return 900000216L;
        if (key == "player-core-priest") return 900000217L;
        if (key == "player-core-warrior") return 900000218L;
        if (key == "player-core-druid") return 900000219L;
        if (key == "player-core-hunter") return 900000220L;
        if (key == "player-core-rogue") return 900000221L;
        if (key == "player-core-shaman") return 900000222L;
        if (key == "player-core-warlock") return 900000223L;
        if (key == "player-core-demonhunter") return 900000224L;
        if (key == "player-core-deathknight") return 900000225L;
        if (key == LocalDecks.TestShowcaseId) return 900000048L;
        if (key == "test-standard-more-warrior") return 900000050L;
        if (key == "test-standard-more-priest") return 900000051L;
        if (key == "test-standard-more-mage") return 900000052L;
        if (key == "test-standard-more-paladin") return 900000053L;
        if (key == "test-standard-more-druid") return 900000054L;
        if (key == "test-standard-more-rogue") return 900000055L;
        if (key == "test-standard-more-warlock") return 900000056L;
        if (key == "test-standard-more-hunter") return 900000057L;
        if (key == "test-standard-more-shaman") return 900000058L;
        if (key == "test-standard-more-demonhunter") return 900000059L;
        // Batch-11 legacy Core seats reserve 900000170..900000179; 179 remains unassigned.
        if (key == "test-standard-b11-warrior") return 900000170L;
        if (key == "test-standard-b11-priest") return 900000171L;
        if (key == "test-standard-b11-mage") return 900000172L;
        if (key == "test-standard-b11-paladin") return 900000173L;
        if (key == "test-standard-b11-druid") return 900000174L;
        if (key == "test-standard-b11-rogue") return 900000175L;
        if (key == "test-standard-b11-warlock") return 900000176L;
        if (key == "test-standard-b11-hunter") return 900000177L;
        if (key == "test-standard-b11-shaman") return 900000178L;
        if (key == "test-standard-b10-warrior") return 900000060L;
        if (key == "test-standard-b10-priest") return 900000061L;
        if (key == "test-standard-b10-mage") return 900000062L;
        if (key == "test-standard-b10-paladin") return 900000063L;
        if (key == "test-standard-b10-druid") return 900000064L;
        if (key == "test-standard-b10-rogue") return 900000065L;
        if (key == "test-standard-b10-warlock") return 900000066L;
        if (key == "test-standard-b10-hunter") return 900000067L;
        if (key == "test-standard-b10-shaman") return 900000068L;
        if (key == "test-standard-b10-demonhunter") return 900000069L;
        if (key == "test-standard-b10-deathknight") return 900000045L;
        if (key == "test-standard-b10-deathknight-2") return 900000046L;
        if (key == "test-standard-mecha-warrior") return 900000029L;
        if (key == "test-standard-mecha-priest") return 900000030L;
        if (key == "test-standard-mecha-mage") return 900000031L;
        if (key == "test-standard-mecha-paladin") return 900000032L;
        if (key == "test-standard-mecha-druid") return 900000033L;
        if (key == "test-standard-mecha-rogue") return 900000034L;
        if (key == "test-standard-mecha-warlock") return 900000035L;
        if (key == "test-standard-mecha-hunter") return 900000036L;
        if (key == "test-standard-mecha-shaman") return 900000037L;
        if (key == "test-standard-mecha-demonhunter") return 900000038L;
        if (key == "test-standard-mecha-deathknight") return 900000039L;
        if (key == "test-standard-mecha-deathknight-2") return 900000047L;
        if (key == "test-standard-rewind-rogue") return 900000070L;
        if (key == "test-standard-rewind-mage") return 900000071L;
        if (key == "test-standard-rewind-warlock") return 900000072L;
        if (key == "test-standard-rewind-shaman") return 900000073L;
        if (key == "test-standard-rewind-paladin") return 900000074L;
        if (key == "test-standard-rewind-druid") return 900000075L;
        if (key == "test-standard-rewind-warrior") return 900000076L;
        if (key == "test-standard-rewind-priest") return 900000077L;
        if (key == "test-standard-rewind-demonhunter") return 900000078L;
        if (key == "test-standard-rewind-hunter") return 900000079L;
        if (key == LocalDecks.TestDecisionsId) return 900000010L;
        if (key == LocalDecks.TestStandardBatch1Id) return 900000011L;
        if (key == "test-standard-batch-2-warrior") return 900000012L;
        if (key == "test-standard-batch-2-priest") return 900000013L;
        if (key == "test-standard-batch-2-mage") return 900000014L;
        if (key == "test-standard-batch-2-paladin") return 900000015L;
        if (key == "test-standard-batch-2-druid") return 900000016L;
        if (key == "test-standard-batch-2-rogue") return 900000017L;
        if (key == "test-standard-batch-2-warlock") return 900000018L;
        if (key == "test-standard-batch-2-hunter") return 900000019L;
        if (key == "test-standard-batch-2-shaman") return 900000020L;
        if (key == "test-standard-batch-2-demonhunter") return 900000021L;
        if (key == LocalDecks.TestRushSilenceId) return 900000022L;
        if (key == "test-standard-extra-warrior") return 900000023L;
        if (key == "test-standard-extra-priest") return 900000024L;
        if (key == "test-standard-extra-druid") return 900000025L;
        if (key == "test-standard-extra-hunter") return 900000026L;
        if (key == "test-standard-extra-demonhunter") return 900000027L;
        if (key == "test-standard-extra-rogue") return 900000028L;
#endif
        int index = Array.IndexOf(DeckKeys, key);
        if (index < 0) throw new ArgumentException("Unknown local deck: " + key);
        return 910000001L + index;
    }

    // Saved match deck ("custom:<native id>" or a loaner key) -> native deck id; 0 when it no longer maps.
    internal static long PlayedDeckId(string deck)
    {
        if (string.IsNullOrEmpty(deck)) return 0;
        const string custom = "custom:";
        if (deck.StartsWith(custom, StringComparison.Ordinal))
            return long.TryParse(deck.Substring(custom.Length), out long id) && id > 0 ? id : 0;
        try { return DeckId(deck); }
        catch (ArgumentException) { return 0; }
    }
    internal static bool IsPersonalId(long deckId) => deckId == LegacyPersonalDeckId
        || deckId >= FirstAllocatedPersonalDeckId;
    internal static bool IsLoanerId(long deckId) => DeckKeys.Skip(1).Any(key => DeckId(key) == deckId);
    internal static bool TryProjectDeckBoxLock(bool probeActive, bool collectionContext, long deckId,
        out bool locked)
    {
        locked = IsLoanerId(deckId);
        return probeActive && collectionContext;
    }
    internal static bool ShowLoanerTooltip(bool probeActive, bool collectionContext, long deckId, bool isLocked) =>
        isLocked && TryProjectDeckBoxLock(probeActive, collectionContext, deckId, out bool locked) && locked;
    internal static bool ShowDeckBoxDeleteButton(bool probeActive, bool collectionContext, long deckId,
        bool requested) => requested && !(probeActive && collectionContext && IsLoanerId(deckId) && HideableLoanerKey(deckId) == null);
    // Starters this save hid (LocalProfile.HiddenLoaners) never project; only Core starters can be hidden.
    internal static IReadOnlyList<string> VisibleLoanerKeys(IEnumerable<string> projected, IEnumerable<string> hiddenLoaners)
    {
        var hidden = new HashSet<string>(hiddenLoaners ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
        return projected.Where(key => !hidden.Contains(key)).ToArray();
    }
    // Core starter loaners can be "deleted" from the tray: that hides them for the save (LocalProfile.HideLoaner).
    internal static string HideableLoanerKey(long deckId) =>
        LocalDecks.PlayerCoreStarterDecks.Select(deck => deck.Id).FirstOrDefault(key => DeckId(key) == deckId);
    internal static bool CanMutatePersonal(long deckId, IEnumerable<long> persistedIds) => IsPersonalId(deckId)
        && persistedIds != null && persistedIds.Contains(deckId);
    // Owner 2026-10-30: test/showcase loaners (and the legacy pinned decks only a harness selector shows) are for Sandbox
    // saves only; candidate (STANDARD_PROOF) builds are non-release harnesses. Core starter loaners stay for every save.
    internal static bool AllowsTestLoaners(LocalProfile profile) =>
#if STANDARD_PROOF
        true;
#else
        profile != null && profile.IsSandbox;
#endif
    internal const string TestLoanerRefusal = "Test decks are only available on Sandbox saves.";
    private static bool IsTestLoanerKey(string key) => key.StartsWith("test-", StringComparison.Ordinal)
        || key.StartsWith("showcase-", StringComparison.Ordinal);
    private static bool IsPlayerStarterKey(string key) => key.StartsWith("player-", StringComparison.Ordinal);
    private static IEnumerable<string> PinnedLoanerKeys => DeckKeys.Skip(1)
        .Where(key => !IsTestLoanerKey(key) && !IsPlayerStarterKey(key));

    // Player access is a loan, never a collection grant. Keep catalog IDs for saved history and harnesses; retired
    // loaners (LocalDecks.RetiredPlayerStarterDecks) keep their DeckKeys/DeckId entries but never project.
    internal static readonly IReadOnlyList<string> PlayerLoanerKeys = Array.AsReadOnly(
#if ENGINE_SOURCE
        LocalDecks.PlayerCoreStarterDecks.Select(deck => deck.Id).ToArray()
#else
        PinnedLoanerKeys.ToArray()
#endif
    );

#if SOLOSTONE_INSTALLER && !SOLOSTONE_TEST_HOOKS
    internal static string TestLoanerGroupPath = null;
#else
    internal static string TestLoanerGroupPath = @"C:\hs-native-ui-"+@"prototype\client\reports\test-loaner-group.txt";
#endif

    // Showcase loaners lead every group's page and belong to no group.
    internal static readonly IReadOnlyList<string> ShowcaseLoanerKeys = Array.AsReadOnly(
#if ENGINE_SOURCE
        new[] { LocalDecks.TestShowcaseId }
#else
        Array.Empty<string>()
#endif
    );
    // Numbered bootstrap groups; each projects one tray page of test loaners (showcases plus members at most
    // MaximumTestLoanerGroupSize, so every member stays visible for up to three personal decks). Aliases keep the
    // old selector values working.
    internal const int MaximumTestLoanerGroupSize = 15;
    internal static readonly IReadOnlyList<IReadOnlyList<string>> TestLoanerGroups = Array.AsReadOnly(new IReadOnlyList<string>[] {
#if ENGINE_SOURCE
        // 1 = default: original decision, batch-1, batch-2 class and silence loaners.
        Array.AsReadOnly(new[] { LocalDecks.TestDecisionsId, LocalDecks.TestStandardBatch1Id,
            "test-standard-batch-2-warrior", "test-standard-batch-2-priest", "test-standard-batch-2-mage", "test-standard-batch-2-paladin",
            "test-standard-batch-2-druid", "test-standard-batch-2-rogue", "test-standard-batch-2-warlock",
            "test-standard-batch-2-hunter", "test-standard-batch-2-shaman", "test-standard-batch-2-demonhunter", LocalDecks.TestRushSilenceId }),
        // 2 = extra: overflow recipes.
        Array.AsReadOnly(new[] { "test-standard-extra-warrior", "test-standard-extra-priest", "test-standard-extra-druid",
            "test-standard-extra-hunter", "test-standard-extra-demonhunter", "test-standard-extra-rogue", "test-standard-azalina-priest" }),
        // 3 = deathknight: original five Death Knight loaners.
        Array.AsReadOnly(new[] { "test-deathknight-rainbow", "test-deathknight-frost", "test-deathknight-unholy",
            "test-deathknight-blood", "test-deathknight-buu" }),
        // 4: seats for batch 9, Dark Gift, history-facts and cost-rules registrations.
        Array.AsReadOnly(new[] { "test-standard-more-warrior", "test-standard-more-priest", "test-standard-more-mage",
            "test-standard-more-paladin", "test-standard-more-druid", "test-standard-more-rogue", "test-standard-more-warlock",
            "test-standard-more-hunter", "test-standard-more-shaman", "test-standard-more-demonhunter" }),
        // 5: seats for Standard batch 10 (coordinator batch-10 bookkeeping), one per class plus a second Death Knight seat.
        Array.AsReadOnly(new[] { "test-standard-b10-warrior", "test-standard-b10-priest", "test-standard-b10-mage",
            "test-standard-b10-paladin", "test-standard-b10-druid", "test-standard-b10-rogue", "test-standard-b10-warlock",
            "test-standard-b10-hunter", "test-standard-b10-shaman", "test-standard-b10-demonhunter", "test-standard-b10-deathknight",
            "test-standard-b10-deathknight-2" }),
        // 6: seats for Standard mech families (coordinator mech-family bookkeeping), one per class plus a second DK seat.
        Array.AsReadOnly(new[] { "test-standard-mecha-warrior", "test-standard-mecha-priest", "test-standard-mecha-mage",
            "test-standard-mecha-paladin", "test-standard-mecha-druid", "test-standard-mecha-rogue", "test-standard-mecha-warlock",
            "test-standard-mecha-hunter", "test-standard-mecha-shaman", "test-standard-mecha-demonhunter", "test-standard-mecha-deathknight", "test-standard-mecha-deathknight-2" }),
        // 7: Rewind registrations and support cards.
        Array.AsReadOnly(new[] { "test-standard-rewind-rogue", "test-standard-rewind-mage", "test-standard-rewind-warlock", "test-standard-rewind-shaman", "test-standard-rewind-paladin", "test-standard-rewind-druid", "test-standard-rewind-warrior", "test-standard-rewind-priest", "test-standard-rewind-demonhunter", "test-standard-rewind-hunter" }),
        // 8: keyword primitive fixtures, reserved band 900000130..149.
        Array.AsReadOnly(new[] { "test-keywords-cfa-paladin", "test-keywords-cfa-hunter",
            "test-keywords-cfa-warrior", "test-keywords-cfa-shaman", "test-keywords-cfa-priest", "test-keywords-cfa-mage" }),
        // 9: card-state fixtures, reserved band 900000150..158.
        Array.AsReadOnly(new[] { "test-standard-cardstate-mage", "test-standard-cardstate-shaman", "test-standard-cardstate-warlock", "test-standard-cardstate-warrior", "test-standard-cardstate-druid", "test-standard-cardstate-hunter", "test-standard-cardstate-paladin", "test-standard-cardstate-priest" }),
        // 10: seats for Standard batch 11 (coordinator batch-11 bookkeeping), reserved band 900000170..179.
        Array.AsReadOnly(new[] { "test-standard-b11-warrior", "test-standard-b11-priest", "test-standard-b11-mage",
            "test-standard-b11-paladin", "test-standard-b11-druid", "test-standard-b11-rogue", "test-standard-b11-warlock",
            "test-standard-b11-hunter", "test-standard-b11-shaman" }),
        // 11 = showcase: curated player decks, in showcase-decks.md order.
        Array.AsReadOnly(new[] { "showcase-rogue-imbue", "showcase-death-knight-dark-gift", "showcase-demon-hunter-outcast", "showcase-druid-quest-tokens", "showcase-hunter-kindred-beasts", "showcase-mage-leylines", "showcase-paladin-pure-holy", "showcase-priest-imbue", "showcase-shaman-herald", "showcase-warlock-dragon-shred", "showcase-warrior-armor-herald", "showcase-rogue-prepare-combo" })
#else
        Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()
#endif
    });

    // Canonical group number ("1".."N") for a selector value, or null when unknown.
    internal static string CanonicalTestLoanerGroup(string value)
    {
        string group = value?.Trim();
        if (string.IsNullOrEmpty(group)) return null;
        if (string.Equals(group, "default", StringComparison.OrdinalIgnoreCase)) return "1";
        if (string.Equals(group, "showcase", StringComparison.OrdinalIgnoreCase)) return "11";
        if (string.Equals(group, "extra", StringComparison.OrdinalIgnoreCase)) return "2";
        if (string.Equals(group, "deathknight", StringComparison.OrdinalIgnoreCase)) return "3";
        if (group.Length <= 2 && group[0] != '0' && group.All(c => c >= '0' && c <= '9')
            && int.TryParse(group, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            && number >= 1 && number <= TestLoanerGroups.Count && (number != 10 || TestLoanerGroups[9].Count > 0))
            return number.ToString(CultureInfo.InvariantCulture);
        return null;
    }

    internal static string LoadTestLoanerGroup(string path, Action<string> warning)
    {
        try
        {
            const int maximumBytes = 64;
            // No read-ahead: even a growing selector may only supply 64 bytes.
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1))
            {
                if (stream.Length > maximumBytes) throw new InvalidDataException("Selector exceeds 64 bytes.");
                var bytes = new byte[maximumBytes];
                int count = 0, read;
                while (count < bytes.Length && (read = stream.Read(bytes, count, bytes.Length - count)) > 0)
                    count += read;
                if (stream.Length > maximumBytes) throw new InvalidDataException("Selector exceeds 64 bytes.");
                string group = CanonicalTestLoanerGroup(Encoding.UTF8.GetString(bytes, 0, count).TrimStart('\uFEFF'));
                if (group != null) return group;
                throw new InvalidDataException("Selector must be a group number 1.." + TestLoanerGroups.Count
                    + ", default, extra, deathknight or showcase.");
            }
        }
        catch (Exception error)
        {
            warning("TEST_LOANER_GROUP disabled: " + path + " (" + error.GetType().Name + ")");
            return null;
        }
    }

    internal static IReadOnlyList<string> ProjectedLoanerKeys(int visiblePersonalCount, string testLoanerGroup = null)
    {
        if (visiblePersonalCount < 0)
            throw new ArgumentOutOfRangeException(nameof(visiblePersonalCount));
        visiblePersonalCount = Math.Min(visiblePersonalCount, MaximumPersonalDecks);
#if ENGINE_SOURCE
        // Installers already write "showcase"; that selector is the normal player tray too.
        if (testLoanerGroup == null || (CanonicalTestLoanerGroup(testLoanerGroup) ?? "11") == "11")
            return PlayerLoanerKeys;
#endif
        string[] pinned = PinnedLoanerKeys.ToArray();
        // Test recipes include inactive metas; only an explicit harness selector exposes them.
        if (testLoanerGroup == null) return pinned;
        // Starters and proof decks are pinned. Reserve New Deck's slot below the personal cap.
        // Showcases, then the chosen group's members in group order, then every other test loaner in DeckKeys
        // order fill the remaining slots, dropping the last first. Unknown groups use group 11.
        // Harness loaners keep the retail 27-deck budget so a raised tray never floods with test decks.
        int testSlots = Math.Max(0, RetailDeckLimit - pinned.Length - visiblePersonalCount
            - (visiblePersonalCount < MaximumPersonalDecks ? 1 : 0));
        var tests = DeckKeys.Skip(1).Where(IsTestLoanerKey).ToArray();
        var members = ShowcaseLoanerKeys.Concat(TestLoanerGroups[
            int.Parse(CanonicalTestLoanerGroup(testLoanerGroup) ?? "11", CultureInfo.InvariantCulture) - 1]).ToArray();
        return pinned.Concat(members.Concat(tests.Where(key => !members.Contains(key))).Take(testSlots)).ToArray();
    }
    // Live tray capacity for any new personal deck (native create, shop deck purchase, test control): the personal cap,
    // plus the native tray ceiling for the session's bootstrap loaner subset and the new deck. With at most
    // PlayerLoanerCapacity loaners the cap is the only limit that can bind; the ceiling check is defence in depth.
    internal const string TrayFullMessage = "The deck tray is full. Delete a deck to make room.";
    internal static bool CanAddPersonalDeck(int personalCount, int sessionLoanerCount) =>
        personalCount >= 0 && sessionLoanerCount >= 0 && personalCount < MaximumPersonalDecks
        && personalCount + sessionLoanerCount + 1 <= NativeDeckLimit;
    // Null when a personal deck may be added; otherwise the player-facing refusal (personal cap first).
    internal static string PersonalDeckBlocker(int personalCount, int sessionLoanerCount) =>
        personalCount >= MaximumPersonalDecks ? LocalProfile.PersonalDeckLimitMessage
        : CanAddPersonalDeck(personalCount, sessionLoanerCount) ? null : TrayFullMessage;
    // Native New Deck: the shifted native slot gate (NativeDeckLimit) counts tray boxes, which undercounts the cap when
    // the session shows fewer than PlayerLoanerCapacity loaners (hidden starters, test-loaner trays). The live personal
    // gate must also pass, or New Deck would lead to a hero pick whose create is refused.
    internal static bool ShowNewDeckButton(bool nativeShows, int personalCount, int sessionLoanerCount) =>
        nativeShows && PersonalDeckBlocker(personalCount, sessionLoanerCount) == null;
    // Which creation requests the local draft path serves: a plain new deck (normal source, no pasted code), or a pasted deck
    // whose code the import already planned (the plan is what fills the draft; an unplanned paste stays unsupported).
    internal static bool OwnsCreateSource(bool normalSource, bool pastedSource, bool hasPastedCode, bool importPlanned) =>
        normalSource && !hasPastedCode || pastedSource && hasPastedCode && importPlanned;
    internal static bool CanCreateDraft(bool normalDeck, bool normalSource, bool supportedHero, bool standardFormat, int personalCount,
        int sessionLoanerCount) =>
        normalDeck && normalSource && supportedHero && standardFormat && CanAddPersonalDeck(personalCount, sessionLoanerCount);
    internal static bool SupportsLocalDeckSave(bool probeActive, bool collectionContext, bool supportedSource,
        bool packRewardReconcile) => probeActive && supportedSource && (collectionContext || packRewardReconcile);
    // craftingReconcile: native reconciles deck ownership inside a crafting synchronize. The craft is already committed
    // and the profile deck is authoritative (ReprojectCraftingDecks restores it), so a differing reconcile is ignored,
    // never thrown at the player (live 2026-10-30: native drops a whole Fabled bundle when its version leaves).
    internal static NativeDeckSaveDisposition DeckSaveAction(bool probeActive, bool personal, bool persisted,
        bool deletedPersonal, bool exactPersonal, bool loaner, bool stopReorder, bool ownershipReconcile,
        bool exactLoaner, bool craftingReconcile = false)
    {
        if (!probeActive) return NativeDeckSaveDisposition.Passthrough;
        if (personal && persisted) return exactPersonal || ownershipReconcile && craftingReconcile ? NativeDeckSaveDisposition.Ignore
            : ownershipReconcile ? NativeDeckSaveDisposition.Reject : NativeDeckSaveDisposition.Save;
        if (personal && deletedPersonal) return NativeDeckSaveDisposition.Ignore;
        return loaner && (stopReorder || ownershipReconcile) && exactLoaner
            ? NativeDeckSaveDisposition.Ignore : NativeDeckSaveDisposition.Reject;
    }
    internal static IReadOnlyDictionary<long, long> ExpectedNativeSortOrders(
        IEnumerable<KeyValuePair<long, long>> personalOrder, IEnumerable<string> projectedLoanerKeys = null)
    {
        if (personalOrder == null) throw new ArgumentNullException(nameof(personalOrder));
        var personals = personalOrder.ToArray();
        if (personals.Length > MaximumPersonalDecks || personals.Any(pair => !IsPersonalId(pair.Key) || pair.Value < 0)
            || personals.Select(pair => pair.Key).Distinct().Count() != personals.Length)
            throw new InvalidOperationException("Invalid personal deck order projection.");
        var ranks = personals.OrderBy(pair => pair.Value).ThenBy(pair => pair.Key)
            .Select((pair, rank) => new { pair.Key, Rank = (long)rank })
            .ToDictionary(pair => pair.Key, pair => pair.Rank);
        // The native adapter supplies its bootstrap subset for session-local create/delete/reorder.
        string[] loaners = (projectedLoanerKeys ?? ProjectedLoanerKeys(personals.Length)).ToArray();
        if (loaners.Any(key => !DeckKeys.Skip(1).Contains(key)) || loaners.Distinct().Count() != loaners.Length)
            throw new InvalidOperationException("Invalid loaner deck order projection.");
#if STANDARD_PROOF
        foreach (long id in ranks.Keys.ToArray()) ranks[id] += 2;
        ranks.Add(DeckId("proof-mage"), 0);
        ranks.Add(DeckId("proof-warrior"), 1);
        loaners = loaners.Where(key => !StandardProofNative.IsProof(key)).ToArray();
#endif
        // Keep the live-verified loaner band independent of the personal deck count.
        int loanerStart = MaximumPersonalDecks;
#if STANDARD_PROOF
        loanerStart += 2;
#endif
        // Starter loaners keep their PlayerLoanerKeys slot, so hiding one never re-ranks the others mid-session.
        bool starters = loaners.All(key => PlayerLoanerKeys.Contains(key));
        for (int i = 0; i < loaners.Length; i++)
            ranks.Add(DeckId(loaners[i]), loanerStart + (starters ? ((IList<string>)PlayerLoanerKeys).IndexOf(loaners[i]) : i));
        return ranks;
    }
    // Every profile/deck check that can refuse a local match. LocalLadder runs it, and builds the native match,
    // before LocalProfile.Begin commits Pending, so a refused start never leaves a Pending behind.
    // Returns the saved per-copy entries of a personal deck (presentation only), null for a loaner.
    internal static IReadOnlyList<LocalDeckCard> ValidateStart(LocalProfile profile, string selected, LocalDeck resolved, bool personal)
    {
        if (profile == null) throw new ArgumentNullException(nameof(profile));
        if (resolved == null) throw new InvalidOperationException("Selected deck is missing.");
        if (!personal)
        {
            if (profile.IsLoanerHidden(selected)) throw new InvalidOperationException("That starter deck is hidden. Restore starter decks in Options > SoloStone Options.");
            if (!PlayerLoanerKeys.Contains(selected) && !AllowsTestLoaners(profile)) throw new InvalidOperationException(TestLoanerRefusal);
            ValidateSelection(selected, resolved.Hero, resolved.CardIds.ToArray(), new Dictionary<string, int>());
            ValidateMatchDeckBinding(selected, null);
            return null;
        }
        if (selected == null || !selected.StartsWith("custom:", StringComparison.Ordinal))
            throw new InvalidOperationException("Personal deck identity is missing.");
        if (!long.TryParse(selected.Substring("custom:".Length), NumberStyles.None, CultureInfo.InvariantCulture, out long nativeId))
            throw new InvalidOperationException("Custom deck identity is invalid.");
        LocalCustomDeck saved = profile.GetDraft(nativeId) ?? throw new InvalidOperationException("Custom deck no longer exists.");
        if (!profile.IsDeckComplete(nativeId))
            throw new InvalidOperationException(MissingCardRefusal("The saved deck is incomplete. Acquire missing cards before playing.",
                profile.MissingDeckCards(nativeId)));
        ValidateCustomStart(profile, nativeId, saved, resolved);
        resolved.WithSideboards(saved.Sideboards, true).Build();
        ValidateMatchDeckBinding(selected, resolved);
        return saved.CardEntries;
    }
    internal static void ValidateMatchDeckBinding(string key, LocalDeck personalSnapshot)
    {
        const string prefix = "custom:";
        if (key != null && key.StartsWith(prefix, StringComparison.Ordinal))
        {
            if (!long.TryParse(key.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long id)
                || !IsPersonalId(id) || personalSnapshot == null)
                throw new InvalidOperationException("Personal match requires an explicit saved deck ID and snapshot.");
            // Same universe as deck saving and completeness (LocalProfile.PlayableDeck), never the narrower Custom list.
            LocalProfile.PlayableDeck(personalSnapshot.Name, personalSnapshot.Hero, personalSnapshot.CardIds,
                personalSnapshot.Sideboards.Select(row => new LocalSideboard { Source = row.Key, Cards = row.Value.ToList() }));
            return;
        }
        if (personalSnapshot != null || key == "custom")
            throw new InvalidOperationException("Personal match snapshot does not match its deck key.");
        DeckId(key);
    }
    internal static bool MatchesDeleteConfirmation(Delegate callback, object owner, MethodInfo method,
        object callbackData, object userData) => callback != null && ReferenceEquals(callback.Target, owner)
        && callback.Method == method && ReferenceEquals(callbackData, userData);
    internal static bool OwnsDeleteResponse(bool active, bool currentCollection, bool confirm) =>
        active && currentCollection && confirm;
    // The class picker shows each class's favourite hero, and the client creates the new deck with the picked button's
    // card, so a favourite skin arrives instead of the class hero. The deck is made for the class hero with no
    // override, so it shows the favourite, as it does online. A card that is neither stays unsupported (null).
    internal static string CreateRequestHero(string heroCardId, Func<string, string> skinClass)
    {
        if (heroCardId == null || LocalDecks.PlayerHeroes.Contains(heroCardId)) return heroCardId;
        string hero = skinClass(heroCardId);
        return hero != null && LocalDecks.PlayerHeroes.Contains(hero) ? hero : null;
    }
    internal static bool OwnsCreateRequest(bool active, bool currentCollection, bool allowed, bool heroOverridden) =>
        active && currentCollection && allowed && !heroOverridden;
    internal static bool OwnsPersonalDeckEditor(bool active, bool currentCollection, bool currentManager,
        bool currentTray, bool currentMainContext, bool exactDeck, bool exactInstance, bool persistedPersonal) =>
        active && currentCollection && currentManager && currentTray && currentMainContext
        && exactDeck && exactInstance && persistedPersonal;
    internal static bool TryCreateDraft(Func<LocalCustomDeck> create, Action<Exception> failed,
        out LocalCustomDeck saved)
    {
        try { saved = create(); return true; }
        catch (Exception error) { saved = null; failed(error); return false; }
    }
    internal static bool TryPrepareDelete(Action prepare, Action<Exception> failed)
    {
        try { prepare(); }
        catch (Exception error) { failed(error); return false; }
        return true;
    }
    // Messages end with their own sentence; drop the detail's final period so it never reads "..".
    private static string ErrorDetail(string detail) =>
        string.IsNullOrWhiteSpace(detail) ? "unknown error" : detail.Trim().TrimEnd('.');
    // A refused deck start keeps its sentence and then names the copies the collection misses, one card per line,
    // so the player knows what to craft and a longer list stays readable in the popup; a multi-line popup ends with
    // the total number of missing copies. The list reads in card id order whichever source filled it, so the owned
    // map and the saved deck's missing list open with the same first card.
    internal static string MissingCardRefusal(string message, IEnumerable<string> missing,
        Func<string, string> extra = null)
    {
        // A blank row names no card; keeping it would open the list and the tally for a deck that misses nothing.
        var rows = missing?.Where(row => !string.IsNullOrWhiteSpace(row))
            .OrderBy(RowCardId, StringComparer.Ordinal).ToArray() ?? Array.Empty<string>();
        if (rows.Length == 0) return message;
        // 改动74: a caller that decorates a row hands the suffix in here, so the row text, its alignment and the tally
        // keep coming from this one builder instead of being composed a second time on top of an already built body.
        string Suffix(string row) => extra == null ? string.Empty : extra(row) ?? string.Empty;
        if (rows.Length == 1) return message + " Missing: " + rows[0] + Suffix(rows[0]) + ".";
        // Split each "cardId ×N" row at its last space and pad the id so every count ends at the same column.
        var parts = rows.Select(row =>
        {
            int space = row.LastIndexOf(' ');
            return space < 0
                ? new { Id = row, Count = string.Empty }
                : new { Id = row.Substring(0, space), Count = row.Substring(space + 1) };
        }).ToArray();
        int width = parts.Max(part => part.Id.Length) + 1 + parts.Max(part => part.Count.Length);
        var aligned = parts.Select(part => part.Count.Length == 0
            ? part.Id.PadRight(width)
            : part.Id.PadRight(width - part.Count.Length) + part.Count).ToArray();
        for (int i = 0; i < aligned.Length; i++) aligned[i] += Suffix(rows[i]);
        // The list rows carry no sentence period; the popup ends with the tally of every missing copy instead.
        return message + " Missing: " + string.Join("\n", aligned) + "\n"
            + parts.Sum(part => MissingCopies(part.Count)) + " cards missing.";
    }
    // 改动71: the missing-copy popup's acquire answer fills one copy of the card the popup names first through the same
    // craft ledger the collection uses, then reads the deck's missing rows again from the one list the popup opened
    // with (LocalProfile.MissingDeckCards -> LocalCrafting.MissingDeckCardList) and rebuilds the body with the same
    // MissingCardRefusal wording, so the popup and the collection can never count two different lists. A row that
    // cannot be crafted, or a craft the dust cannot pay, changes nothing and keeps its count; once the deck misses
    // nothing the popup has nothing left to show and closes.
    internal sealed class PickerRefusalAcquire
    {
        internal bool Acquired { get; set; }
        internal string CardId { get; set; }
        internal IReadOnlyList<string> Rows { get; set; } = Array.Empty<string>();
        // 改动89: the rows the popup listed before the craft. The row a craft completes leaves Rows, so the answer keeps
        // the position that row held in this list and names the row that now sits there - the keyboard moves on instead of
        // falling back to the first row.
        internal IReadOnlyList<string> BeforeRows { get; set; } = Array.Empty<string>();
        internal string Text { get; set; }
        internal bool Close { get; set; }
    }
    // 改动73: each missing row shows its own craft entry only when the save can really pay for that craft. The decision
    // is the existing ledger's own preview: LocalCrafting.PlanBatch runs the exact plan the click would commit, so card
    // eligibility (Core/Free/GrantOnly and the rest), a pending pack reveal, the dust balance and craft tokens all answer
    // through the one crafting rule and no second "can it be crafted" judgment exists here.
    internal sealed class PickerRefusalCraftEntry
    {
        internal PickerRefusalCraftEntry(string cardId, int copies, int price, bool payable = true, long dust = 0)
        {
            CardId = cardId;
            Copies = copies;
            Price = price;
            Payable = payable;
            Dust = dust;
        }
        internal string CardId { get; }
        internal int Copies { get; }
        internal int Price { get; }
        // 改动75: a recipe the dust cannot pay for still shows its entry, but as a disabled line that names the price and
        // the balance. It carries no click target, so the popup's answer can never craft a copy the dust cannot buy.
        internal bool Payable { get; }
        internal long Dust { get; }
        internal const string Label = "合成";
        // 改动81: the row the popup's Enter key would craft carries this mark, so the player can read which row is the target.
        internal const string PickerRefusalCraftTargetMark = "▸";
        internal string Suffix => Payable
            ? " " + Label + "（" + Price + " 粉尘）"
            : " 粉尘不足：需 " + Price + "，现有 " + Dust;
    }
    internal static PickerRefusalCraftEntry PickerRefusalCraftEntryFor(LocalProfile profile, string row)
    {
        if (profile == null || string.IsNullOrWhiteSpace(row)) return null;
        string card = RowCardId(row);
        int copies = MissingCopies(RowCount(row));
        if (string.IsNullOrWhiteSpace(card) || copies <= 0) return null;
        if (!LocalCrafting.TryGetPrice(card, out int price, out _)) return null;
        LocalCraftingLedger ledger = new LocalCraftingLedger(profile);
        CraftPlan preview = LocalCrafting.PlanBatch(new CraftLedgerView {
            Dust = ledger.DustBalance,
            Counts = ledger.OwnedCounts(),
            Acquired = profile.Acquired,
            PackRevealPending = ledger.PackRevealPending,
            Tokens = profile.InfiniteDust ? null : profile.CardTokens
        }, card, CraftDirection.Craft, 1, ledger.OwnedCount(card));
        if (preview != null && preview.Ok) return new PickerRefusalCraftEntry(card, copies, price);
        // 改动75: the ledger's own refusal text is the only place that decides a row is short of dust (LocalCrafting.cs
        // refuses a craft with "Not enough dust."); every other refusal, and a card with no recipe, keeps no entry.
        return preview != null && preview.Error == "Not enough dust."
            ? new PickerRefusalCraftEntry(card, copies, price, false, ledger.DustBalance)
            : null;
    }
    // The rows that carry a visible entry, in the row order the popup lists; a row the crafting rule refuses (or the
    // dust cannot pay for) keeps no entry at all.
    internal static IReadOnlyList<PickerRefusalCraftEntry> PickerRefusalCraftEntries(LocalProfile profile,
        IEnumerable<string> missing)
    {
        var entries = new List<PickerRefusalCraftEntry>();
        foreach (string row in SortedMissingRows(missing)) {
            PickerRefusalCraftEntry entry = PickerRefusalCraftEntryFor(profile, row);
            if (entry != null && entry.Payable) entries.Add(entry);
        }
        return entries;
    }
    // 改动73: the popup body the player reads. Every row keeps the wording the refusal already printed; a row with an
    // entry gains the "合成" label, so only a craftable and paid-for card shows the way to craft it. 改动74: the label is
    // a suffix on that same body, so the rows, their alignment and the closing tally are still printed once, by
    // MissingCardRefusal; the popup body and the body a recompute hands back are one string from one builder.
    internal static string PickerRefusalCraftBody(string message, IEnumerable<string> missing, LocalProfile profile,
        string targetCardId = null)
    {
        return MissingCardRefusal(message, missing, row =>
        {
            PickerRefusalCraftEntry entry = PickerRefusalCraftEntryFor(profile, row);
            if (entry == null) return entry?.Suffix;
            return entry.CardId == targetCardId ? PickerRefusalCraftEntry.PickerRefusalCraftTargetMark + entry.Suffix : entry.Suffix;
        });
    }
    // The row a click on the popup's one accept answer fills: the clicked card when the per-row entry names one, else
    // the first row that shows an entry. A row the crafting rule refuses keeps no entry and no target.
    internal static string PickerRefusalCraftTarget(LocalProfile profile, IEnumerable<string> missing, string cardId = null)
    {
        if (!string.IsNullOrWhiteSpace(cardId)) {
            string wanted = cardId.Trim();
            string row = SortedMissingRows(missing).FirstOrDefault(candidate => RowCardId(candidate) == wanted);
            PickerRefusalCraftEntry entry = row == null ? null : PickerRefusalCraftEntryFor(profile, row);
            return entry != null && entry.Payable ? wanted : null;
        }
        return PickerRefusalCraftEntries(profile, missing).Select(entry => entry.CardId).FirstOrDefault();
    }
    // 改动80: the keyboard's craft target cycles through the payable rows in the order the popup lists them, so a
    // keyboard player can reach the second, third row instead of always the first. No selection, or a card that keeps
    // no payable row, starts at the first; the last row wraps back to it.
    internal static string PickerRefusalCraftTargetNext(LocalProfile profile, IEnumerable<string> missing,
        string currentCardId)
    {
        IReadOnlyList<PickerRefusalCraftEntry> entries = PickerRefusalCraftEntries(profile, missing);
        if (entries.Count == 0) return null;
        if (string.IsNullOrWhiteSpace(currentCardId)) return entries[0].CardId;
        for (int i = 0; i < entries.Count; i++)
            if (entries[i].CardId == currentCardId.Trim())
                return entries[(i + 1) % entries.Count].CardId;
        return entries[0].CardId;
    }
    // 改动89: the craft target for the popup a craft leaves open. The crafted row leaves the rows the popup lists, so
    // PickerRefusalCraftTargetNext can no longer find it and starts again at the first row - after crafting the second of
    // three rows the keyboard jumped back to the first instead of moving on to the third. The answer keeps the position the
    // crafted row held among the payable rows the popup opened with and names the row that now sits at that position:
    // [A,B,C] crafted B leaves [A,C] and the target is C; crafting A leaves [B,C] and the target is B; with A and C and B
    // left, crafting C finds nothing behind it and wraps back to A. A row that is still missing after the craft (a copy
    // short of two) keeps 改动83's reading unchanged, and an answer that remembers no rows before the craft falls back to
    // the same cycle.
    internal static string PickerRefusalCraftTargetAfterCraft(LocalProfile profile, IReadOnlyList<string> beforeRows,
        IReadOnlyList<string> afterRows, string craftedCardId)
    {
        IReadOnlyList<PickerRefusalCraftEntry> entriesAfter = PickerRefusalCraftEntries(profile, afterRows);
        if (entriesAfter.Count == 0) return null;
        string crafted = craftedCardId == null ? null : craftedCardId.Trim();
        int kept = -1;
        for (int i = 0; i < entriesAfter.Count; i++)
            if (entriesAfter[i].CardId == crafted) { kept = i; break; }
        if (kept >= 0) return entriesAfter[(kept + 1) % entriesAfter.Count].CardId;
        IReadOnlyList<PickerRefusalCraftEntry> entriesBefore = PickerRefusalCraftEntries(profile, beforeRows);
        int position = -1;
        for (int i = 0; i < entriesBefore.Count; i++)
            if (entriesBefore[i].CardId == crafted) { position = i; break; }
        if (position < 0) return PickerRefusalCraftTargetNext(profile, afterRows, craftedCardId);
        return entriesAfter[position % entriesAfter.Count].CardId;
    }
    internal static PickerRefusalAcquire AcquireMissingCopyForPopup(LocalProfile profile, long deckId, string message,
        string cardId = null)
    {
        if (profile == null) return null;
        IReadOnlyList<string> before = PickerRefusalRows(profile, deckId);
        string card = PickerRefusalCraftTarget(profile, before, cardId);
        // 改动84: a deck with no payable row (an empty dust balance, a card the crafting rule refuses) has no craft target to
        // click, so the answer must not run a batch the dust cannot pay for. It answers with the popup body it read, which
        // already names the shortfall, and changes nothing - the same decision the popup's entries take.
        if (card == null)
            return new PickerRefusalAcquire {
                Rows = before, BeforeRows = before, Text = PickerRefusalCraftBody(message, before, profile),
                Close = false, Acquired = false
            };
        bool acquired = false;
        try {
            CraftPlan plan = new LocalCraftingLedger(profile).CommitBatch(card, CraftDirection.Craft, 1,
                profile.OwnedCount(card, 0));
            acquired = plan != null && plan.Ok;
        } catch (Exception) {
        }
        // The rows are read again from the deck, never patched by hand: the popup and the collection count one list.
        // 改动74: the text is the popup body for those rows - one recompute, one list, one tally - so the row this craft
        // just completed is gone from it and every row that remains still shows its own entry.
        IReadOnlyList<string> after = PickerRefusalRows(profile, deckId);
        return new PickerRefusalAcquire {
            Acquired = acquired, CardId = card, Rows = after, BeforeRows = before,
            Text = PickerRefusalCraftBody(message, after, profile), Close = after.Count == 0
        };
    }
    private static IReadOnlyList<string> PickerRefusalRows(LocalProfile profile, long deckId)
    {
        try { return profile.MissingDeckCards(deckId); }
        catch (ArgumentException) { return Array.Empty<string>(); }
        catch (InvalidOperationException) { return Array.Empty<string>(); }
    }
    // 改动55: the missing-copy popup is a keyboard dialog, and its keys are projected like every other picker state.
    // DefaultFocus names the button that holds focus when the popup opens (the acquire entry) and KeyboardAction names
    // what Enter runs there; both read the 改动50 route, so the dialog, the picker entry and the collection jump can
    // never name different cards. A gate with no route or no missing row names no dialog, and the popup keeps its OK.
    internal const string PickerRefusalFocusAcquire = "acquire-missing-cards";
    internal const string PickerRefusalActionAcquire = "acquire-missing-cards";
    internal const string PickerRefusalActionCraftNext = "craft-next-missing-row";
    internal sealed class PickerRefusalDialog
    {
        internal PickerRefusalDialog(string defaultFocus, string keyboardAction)
        {
            DefaultFocus = defaultFocus;
            KeyboardAction = keyboardAction;
        }
        internal string DefaultFocus { get; }
        internal string KeyboardAction { get; }
    }
    // 改动85: the acquire button and its Enter action are the same decision the popup's payable rows take: a missing card
    // the save cannot pay a craft for keeps no entry (改动75), so the popup must not offer a key that would only repeat
    // the popup body. The gate is PickerRefusalCraftEntries - the one list the body's rows come from - never a count of
    // missing rows, so a zero-dust save keeps the plain OK popup.
    internal static PickerRefusalDialog PickerRefusalDialogFor(PickerDeckGate gate, IEnumerable<string> missing,
        LocalProfile profile) =>
        PickerCollectionRouteFor(gate) == PickerCollectionRoute.CollectionManager
            && PickerRefusalCraftEntries(profile, missing).Count > 0
            ? new PickerRefusalDialog(PickerRefusalFocusAcquire, PickerRefusalActionAcquire)
            : null;
    // Escape is the other key the popup owns: it closes the dialog and changes nothing, so only a refusal that is
    // actually shown names Close. The probe sets m_keyboardEscIsCancel from this decision, and the native AlertPopup
    // then answers CANCEL, which never runs the acquire route.
    internal enum PickerRefusalEscape { None, Close }
    internal static PickerRefusalEscape PickerRefusalEscapeFor(PickerDeckGate gate) =>
        gate == PickerDeckGate.MissingCards || gate == PickerDeckGate.IllegalDeck
            ? PickerRefusalEscape.Close : PickerRefusalEscape.None;
    // 改动48: the picker has exactly three visible outcomes, and one gate decides all of them: start, missing copies, or
    // an illegal deck (plus "nothing selected"). The entry's label and grey state, the click route and the start refusal
    // all read this gate, so a deck that misses no copy but is not legal can no longer look startable and only fail in
    // the popup after the click.
    internal enum PickerDeckGate { Start, MissingCards, IllegalDeck, NoSelection }
    // Missing copies win over the illegal state: the count is what the user can act on, and an incomplete deck is by
    // definition illegal too.
    internal static PickerDeckGate PickerDeckGateFor(bool selected, int missing, bool complete) =>
        !selected ? PickerDeckGate.NoSelection
            : missing > 0 ? PickerDeckGate.MissingCards
            : !complete ? PickerDeckGate.IllegalDeck
            : PickerDeckGate.Start;
    // The gate for a saved draft. No selection is judged first; a deck outside the saved list (a loaner or a recipe
    // deck, draft == null) keeps the durable start path it always had.
    internal static PickerDeckGate PickerDeckGateFor(LocalProfile profile, bool selected, LocalCustomDeck draft)
    {
        if (!selected) return PickerDeckGate.NoSelection;
        if (profile == null || draft == null) return PickerDeckGate.Start;
        bool complete;
        try { complete = profile.IsDeckComplete(draft.Id); }
        catch (ArgumentException) { complete = false; }
        catch (InvalidOperationException) { complete = false; }
        return PickerDeckGateFor(true, PickerMissingCards(profile, draft), complete);
    }
    // 改动44/48: a deck that misses copies keeps the native label and gains one "（缺 N 张）" suffix; an illegal deck
    // says so with the repository's own wording for that refusal (LocalShop.ValidateDeck, "Invalid local deck"), not a
    // new sentence of ours. Only Start keeps the native label untouched.
    internal static string PickerPlayLabel(string label, PickerDeckGate gate, int missing) =>
        gate == PickerDeckGate.MissingCards ? (label ?? "") + "（缺 " + missing + " 张）"
            : gate == PickerDeckGate.IllegalDeck ? (label ?? "") + "（牌组不合法）"
            : label;
    internal static bool PickerPlayEnabled(PickerDeckGate gate) => gate == PickerDeckGate.Start;
    // 改动45/48: a deck that cannot start sends its Play click into the collection, where the missing card can be
    // acquired or the deck finished; only Start keeps the durable start path.
    internal enum PickerPlayRoute { Start, Editor }
    internal static PickerPlayRoute PickerPlayRouteFor(PickerDeckGate gate) =>
        gate == PickerDeckGate.Start ? PickerPlayRoute.Start : PickerPlayRoute.Editor;
    // 改动46/48: what a Play click does is one pure function of the gate. A tray with no selected deck has nothing to
    // start and nothing to fix; it used to send the click into the start gate with a null deck (ValidateNative(null)
    // blocked the probe) and now does nothing.
    internal enum PickerPlayStep { None, Start, Editor }
    internal static PickerPlayStep PickerPlayStepFor(PickerDeckGate gate) =>
        gate == PickerDeckGate.NoSelection ? PickerPlayStep.None
            : PickerPlayRouteFor(gate) == PickerPlayRoute.Start ? PickerPlayStep.Start : PickerPlayStep.Editor;

    // 改动50: a deck that misses copies offers one entry that goes straight to where the copies can be acquired: the
    // collection, opened at the first missing card. Whether the entry exists and where it lands is one pure decision,
    // so a suite can pin "no entry unless the deck misses copies" and "the entry lands on the first missing card"
    // without a Unity scene. The picker reuses the collection scene it already navigates to; no second page is built.
    internal enum PickerCollectionRoute { None, CollectionManager }
    internal static PickerCollectionRoute PickerCollectionRouteFor(PickerDeckGate gate) =>
        gate == PickerDeckGate.MissingCards ? PickerCollectionRoute.CollectionManager : PickerCollectionRoute.None;
    // The card the collection opens at once the entry lands: the first missing card, read exactly as the refusal lists
    // it, so the entry, the popup and the jump can never name different cards. No entry names no card.
    internal static string PickerCollectionRouteCard(PickerDeckGate gate, IEnumerable<string> missing) =>
        PickerCollectionRouteFor(gate) == PickerCollectionRoute.None ? null : PickerPlayFirstMissingCard(missing);
    // 改动51: the collection page marks the cards the open deck still misses, one entry per card the page shows. The
    // mark reads the same Wild rule the start gate reads (a Wild-admitted Past card is owned by the Wild channel), so a
    // Wild page never marks a card the player can already play. Pure, so a suite pins it without a Unity scene.
    internal sealed class CollectionEntry
    {
        internal CollectionEntry(string cardId, bool missing) : this(cardId, missing ? 1 : 0) { }
        internal CollectionEntry(string cardId, int missingCopies) { CardId = cardId; MissingCopies = missingCopies > 0 ? missingCopies : 0; }
        internal string CardId { get; }
        // 改动52: how many copies this card's deck still misses. The boolean view below is the same number, so the
        // 改动51 callers that only ask "is it marked" keep working.
        internal int MissingCopies { get; }
        internal bool Missing => MissingCopies > 0;
        // 改动54: the keyboard view of the same entry. The probe reads these two fields off the tile's entry, so the
        // focus ring and Enter exist exactly where the mark exists, and the action key is the one shared constant.
        internal bool Focusable => CollectionMissingKeyFocusable(MissingCopies);
        internal string KeyboardAction => CollectionMissingKeyActionFor(MissingCopies);
    }
    internal static bool CollectionEntryMissing(string cardId, int ownedCount, bool wild) =>
        !(wild && LocalProfile.IsWildAdmittedCard(cardId)) && ownedCount <= 0;
    internal static bool CollectionEntryMissing(string cardId, IReadOnlyDictionary<string, int> owned, bool wild)
    {
        int count = 0;
        if (owned != null && cardId != null) owned.TryGetValue(cardId, out count);
        return CollectionEntryMissing(cardId, count, wild);
    }
    internal static CollectionEntry[] CollectionEntries(IEnumerable<string> cardIds,
        IReadOnlyDictionary<string, int> owned, bool wild) =>
        (cardIds ?? Enumerable.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .Select(id => new CollectionEntry(id, CollectionEntryMissing(id, owned, wild)))
            .ToArray();
    // 改动52: the copies the open deck still misses, per card, read from the deck's own missing list ("cardId ×N" rows,
    // the same lines the start refusal prints). The tile states this number, so the mark, the Play caption and the popup
    // can never disagree; a row without a count still stands for one copy.
    internal static IReadOnlyDictionary<string, int> CollectionMissingCopiesByCard(IEnumerable<string> missingRows)
    {
        var copies = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string raw in missingRows ?? Enumerable.Empty<string>())
        {
            string row = raw == null ? null : raw.Trim();
            if (string.IsNullOrEmpty(row)) continue;
            string cardId = RowCardId(row);
            if (string.IsNullOrEmpty(cardId)) continue;
            int space = row.IndexOf(' ');
            int count = space < 0 ? 1 : MissingCopies(row.Substring(space + 1).Trim());
            if (count <= 0) continue;
            copies[cardId] = (copies.TryGetValue(cardId, out int before) ? before : 0) + count;
        }
        return copies;
    }
    // The page projection of the open deck's missing copies: one entry per card the page shows, carrying the copies that
    // deck still misses (0 for a card it does not ask for). The Wild rule is the one the start gate reads, so a
    // Wild-admitted Past card is owned by the Wild channel and never counts as missing.
    internal static CollectionEntry[] CollectionMissingEntries(IEnumerable<string> cardIds,
        IEnumerable<string> missingRows, bool wild)
    {
        var copies = CollectionMissingCopiesByCard(missingRows);
        return (cardIds ?? Enumerable.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .Select(id => new CollectionEntry(id, wild && LocalProfile.IsWildAdmittedCard(id) ? 0
                : (copies.TryGetValue(id, out int count) ? count : 0)))
            .ToArray();
    }
    // The one tile text: how many copies the deck still misses, or nothing when the demand is satisfied.
    internal static string CollectionMissingMarkText(int missingCopies) =>
        missingCopies > 0 ? "缺 " + missingCopies + " 份" : null;
    // 改动58: the deck editor's own slot states the copies that slot still misses. It reads them through the same
    // CollectionMissingEntries - and so the same "cardId ×N" rows, the same Wild rule and the one
    // CollectionMissingCopiesByCard tally - and renders them with the same CollectionMissingMarkText, so the editor and
    // the collection page cannot state two different numbers. The wrapper adds no judgment of its own.
    internal static CollectionEntry DeckEditorSlotEntry(string cardId, IEnumerable<string> missingRows, bool wild)
    {
        if (string.IsNullOrWhiteSpace(cardId)) return null;
        return CollectionMissingEntries(new[] { cardId }, missingRows, wild)[0];
    }
    internal static string DeckEditorSlotMarkText(string cardId, IEnumerable<string> missingRows, bool wild) =>
        CollectionMissingMarkText(DeckEditorSlotEntry(cardId, missingRows, wild)?.MissingCopies ?? 0);
    // 改动60: the line under the editor's title states the open deck's whole gap - the copies its own "cardId ×N" rows
    // tally and how many different cards they name - by aggregating CollectionMissingCopiesByCard through
    // CollectionMissingEntries, the same rows and Wild rule the slots read. It adds no tally of its own, so the header
    // and the per-slot marks cannot state two numbers. A deck that misses nothing renders no line at all.
    internal static string DeckEditorMissingSummary(IEnumerable<string> missingRows, bool wild)
    {
        IReadOnlyDictionary<string, int> copies = CollectionMissingCopiesByCard(missingRows);
        if (copies.Count == 0) return null;
        int total = 0, kinds = 0;
        foreach (CollectionEntry entry in CollectionMissingEntries(copies.Keys, missingRows, wild))
        {
            if (entry == null || !entry.Missing) continue;
            total += entry.MissingCopies;
            kinds++;
        }
        return total > 0 ? "此牌库共缺 " + total + " 张（" + kinds + " 种卡）" : null;
    }
    // 改动76: an open deck that holds no card at all has no slot to mark and no gap to tally, so the editing surface
    // would read as a blank list with no explanation. This states the one line it shows instead - where the cards come
    // from - and takes it from the same entry list the editor projects: only a deck whose entries hold no card shows
    // it, so a deck with even one card keeps its rows and this line. An entry list that cannot be read is not an
    // empty deck, so it names no line, and the hint adds no action of its own.
    internal const string DeckEditorEmptyHintText = "这个牌库还没有卡牌，去收藏页添加";
    internal static string DeckEditorEmptyHint(IEnumerable<LocalDeckCard> entries) =>
        entries != null && !entries.Any(card => card != null) ? DeckEditorEmptyHintText : null;
    // 改动78: the hint line promises "去收藏页添加", so clicking it must reach the collection while it is the line on
    // screen. An empty deck has no gap to tally, so the gap line's route refuses it; the click asks the same empty
    // judgement the line itself reads, so the two can never disagree about which decks show the line.
    internal static bool DeckEditorEmptyHintOpensCollection(IEnumerable<LocalDeckCard> entries) =>
        DeckEditorEmptyHint(entries) != null;
    // 改动77: the deck editor's title carries the open deck's name and how full it is - "<name>  N/30" - in the
    // native title label itself, so the editing surface names the deck it edits. The two spaces are the one separator
    // the title label's lookup strips again; the denominator is the same LocalDecks.DeckSize the picker validates
    // (30 for ordinary decks), and the count is the main list read from the profile at the moment of the read, so a
    // deck that gained or lost a card shows its new N on the next editor pass without reopening it. A deck name that
    // cannot be read names no line, and the native title stays exactly as it was.
    internal const string DeckEditorTitleSeparator = "  ";
    internal static string DeckEditorTitleLine(string deckName, int cardCount, int deckSize)
    {
        if (string.IsNullOrEmpty(deckName)) return null;
        return deckName + DeckEditorTitleSeparator + cardCount + "/" + deckSize;
    }
    internal static string DeckEditorTitleLineFor(LocalProfile profile, long deckId)
    {
        if (profile == null || deckId <= 0) return null;
        LocalCustomDeck deck;
        try { deck = profile.GetDraft(deckId); }
        catch (ArgumentException) { return null; }
        if (deck == null || deck.Cards == null) return null;
        return DeckEditorTitleLine(deck.Name, deck.Cards.Count, LocalDecks.DeckSize(deck.Cards));
    }
    // 改动62: one editor pass over the deck the editor has open, taken from the profile as it stands at that
    // moment - the same "cardId ×N" rows, the same slot entry and the same summary line 改动58/60 already
    // define. It holds no ownership of its own, so a copy acquired after the editor opened is counted on the
    // next pass: the slot mark drops by one and a deck that is now complete renders no summary line at all.
    internal sealed class DeckEditorMissingState
    {
        private readonly IReadOnlyList<string> rows;
        private readonly bool wild;
        internal DeckEditorMissingState(IReadOnlyList<string> missingRows, bool wild)
        {
            rows = missingRows ?? Array.Empty<string>();
            this.wild = wild;
        }
        internal IReadOnlyList<string> Rows => rows;
        internal string Summary => DeckEditorMissingSummary(rows, wild);
        internal CollectionEntry Slot(string cardId) => DeckEditorSlotEntry(cardId, rows, wild);
        internal string SlotMarkText(string cardId) => CollectionMissingMarkText(Slot(cardId)?.MissingCopies ?? 0);
    }
    internal static DeckEditorMissingState DeckEditorMissingStateFor(LocalProfile profile, long deckId)
    {
        if (profile == null || deckId <= 0) return null;
        return new DeckEditorMissingState(profile.MissingDeckCards(deckId), profile.PrefersWild);
    }

    // 改动67: the deck editor's own "remove every missing copy" action. It removes exactly the copies the deck's
    // missing rows name - the same "cardId ×N" rows DeckEditorMissingState reads - from the deck's main entry list,
    // and nothing else: an owned copy is never in those rows, so it keeps its slot, and the sideboards are not part of
    // the list at all. Pure (one entry list plus the rows), so a suite pins the removal without a Unity scene.
    internal static List<LocalDeckCard> DeckEditorEntriesWithoutMissing(IReadOnlyList<LocalDeckCard> entries,
        IEnumerable<string> missingRows)
    {
        return DeckEditorEntriesWithoutMissing(entries, missingRows, out _);
    }
    // 改动69: one removed slot, exactly as the deck held it - its position in the main list, its card id and its
    // premium. The snapshot is this list and nothing else: Undo never re-reads a whole deck copy, so a deck edited
    // between the removal and the Undo still gets only the slots the removal took put back.
    internal sealed class DeckEditorRemovedSlot
    {
        internal int Index;
        internal string CardId;
        internal int Premium;
    }
    // 改动69: what the last removal took, keyed to the deck it edited so another deck's editor never offers it. The
    // next removal replaces it whole, so two removals in a row never stack and nothing is removed twice.
    internal sealed class DeckEditorRemoveSnapshot
    {
        internal long DeckId;
        internal IReadOnlyList<DeckEditorRemovedSlot> Slots;
    }
    // 改动69: the same removal, also naming the slots it took in their original order (ascending), which is what Undo
    // inserts back. Removing from the tail keeps every original index valid, because a removal never shifts a slot
    // before it.
    internal static List<LocalDeckCard> DeckEditorEntriesWithoutMissing(IReadOnlyList<LocalDeckCard> entries,
        IEnumerable<string> missingRows, out List<DeckEditorRemovedSlot> removedSlots)
    {
        var kept = entries == null
            ? new List<LocalDeckCard>()
            : entries.Where(card => card != null)
                .Select(card => new LocalDeckCard { Id = card.Id, Premium = card.Premium }).ToList();
        removedSlots = new List<DeckEditorRemovedSlot>();
        var remove = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, int> pair in CollectionMissingCopiesByCard(missingRows))
            remove[pair.Key] = pair.Value;
        // From the tail, so the copies the deck still keeps stay where they were; a row that names more copies than the
        // main list holds removes the ones that are there (the rest sits in a sideboard this list does not hold).
        for (int index = kept.Count - 1; index >= 0 && remove.Count > 0; index--)
        {
            string cardId = kept[index].Id;
            if (cardId == null || !remove.TryGetValue(cardId, out int copies) || copies <= 0) continue;
            removedSlots.Add(new DeckEditorRemovedSlot { Index = index, CardId = cardId, Premium = kept[index].Premium });
            kept.RemoveAt(index);
            if (copies == 1) remove.Remove(cardId); else remove[cardId] = copies - 1;
        }
        removedSlots.Sort((left, right) => left.Index.CompareTo(right.Index));
        return kept;
    }
    // 改动69: Undo is the removal's inverse on the main list only - every named slot goes back at the position it had,
    // card id and premium unchanged, so the list reads slot-for-slot as it did before the removal. A slot whose
    // position no longer exists (the list was shortened meanwhile) lands at the end rather than being dropped.
    internal static List<LocalDeckCard> DeckEditorEntriesWithRestored(IReadOnlyList<LocalDeckCard> entries,
        IReadOnlyList<DeckEditorRemovedSlot> slots)
    {
        var restored = entries == null
            ? new List<LocalDeckCard>()
            : entries.Where(card => card != null)
                .Select(card => new LocalDeckCard { Id = card.Id, Premium = card.Premium }).ToList();
        if (slots == null) return restored;
        foreach (DeckEditorRemovedSlot slot in slots)
        {
            if (slot == null || slot.CardId == null) continue;
            int index = slot.Index;
            if (index < 0) index = 0;
            if (index > restored.Count) index = restored.Count;
            restored.Insert(index, new LocalDeckCard { Id = slot.CardId, Premium = slot.Premium });
        }
        return restored;
    }
    // The action's count and caption state the copies the rows tally, through the one CollectionMissingCopiesByCard the
    // marks and the summary line already read; a deck that misses nothing names no action at all.
    internal static int DeckEditorRemoveMissingCopies(IEnumerable<string> missingRows) =>
        CollectionMissingCopiesByCard(missingRows).Values.Sum();
    internal static string DeckEditorRemoveMissingLabel(IEnumerable<string> missingRows)
    {
        int copies = DeckEditorRemoveMissingCopies(missingRows);
        return copies > 0 ? "移除缺失卡（" + copies + "）" : null;
    }
    // The action a click runs, shared by the probe and the suite: the open deck loses the copies its own rows name, and
    // the save is the existing SaveNativeDraft path, with the deck's sideboards and cosmetics passed through as they
    // are. Returns the copies removed; 0 means the deck is not written at all.
    internal static int RemoveDeckEditorMissingCards(LocalProfile profile, long deckId)
    {
        return RemoveDeckEditorMissingCards(profile, deckId, out _);
    }
    // 改动69: the same action, also handing the caller what it took, so the Undo entry it enables names exactly those
    // slots. A removal that writes nothing leaves no snapshot (null): there is nothing to put back.
    internal static int RemoveDeckEditorMissingCards(LocalProfile profile, long deckId,
        out DeckEditorRemoveSnapshot snapshot)
    {
        snapshot = null;
        LocalCustomDeck draft = profile?.GetDraft(deckId);
        if (draft == null) return 0;
        DeckEditorMissingState state = DeckEditorMissingStateFor(profile, deckId);
        if (state == null) return 0;
        List<LocalDeckCard> kept = DeckEditorEntriesWithoutMissing(draft.CardEntries, state.Rows, out List<DeckEditorRemovedSlot> removedSlots);
        int removed = (draft.CardEntries?.Count ?? 0) - kept.Count;
        if (removed <= 0) return 0;
        SaveNativeDraft(profile, deckId, draft.Name, draft.Hero, kept,
            draft.Sideboards ?? new List<LocalSideboard>(), draft.SortOrder, null);
        snapshot = new DeckEditorRemoveSnapshot { DeckId = deckId, Slots = removedSlots };
        return removed;
    }
    // 改动69: Undo writes the named slots back through the one SaveNativeDraft the removal itself writes with, keeping
    // the deck's sideboards and sort order as they are now. A deck that cannot be read, or a snapshot that names no
    // slot, writes nothing and returns 0.
    internal static int RestoreDeckEditorMissingCards(LocalProfile profile, long deckId,
        IReadOnlyList<DeckEditorRemovedSlot> slots)
    {
        LocalCustomDeck draft = profile?.GetDraft(deckId);
        if (draft == null || slots == null || slots.Count == 0) return 0;
        List<LocalDeckCard> restored = DeckEditorEntriesWithRestored(draft.CardEntries, slots);
        SaveNativeDraft(profile, deckId, draft.Name, draft.Hero, restored,
            draft.Sideboards ?? new List<LocalSideboard>(), draft.SortOrder, null);
        return slots.Count(slot => slot != null && slot.CardId != null);
    }
    // 改动69: the Undo entry's caption counts the slots the last removal took, and it names no deck other than the one
    // the snapshot belongs to, so a deck switch (or a second removal) never offers another deck's slots.
    internal static string DeckEditorUndoRemoveMissingLabel(long deckId, DeckEditorRemoveSnapshot snapshot)
    {
        if (snapshot == null || snapshot.DeckId != deckId || snapshot.Slots == null) return null;
        int slots = snapshot.Slots.Count(slot => slot != null && slot.CardId != null);
        return slots > 0 ? "撤销移除（" + slots + "）" : null;
    }
    // 改动79: the three editor lines under the title (the missing summary, the remove entry and the undo entry) share
    // the Return key, so one press must name one action. The order is fixed here and the probe just dispatches on it:
    // the summary wins over the remove entry, which wins over the undo entry, so a stale focus flag on a lower line can
    // never make a press run two actions (the pointer's own line always carries the highest flag it can).
    internal enum DeckEditorLineEnter { None, Summary, Remove, Undo }
    internal static DeckEditorLineEnter DeckEditorLineEnterFor(bool summary, bool remove, bool undo)
    {
        if (summary) return DeckEditorLineEnter.Summary;
        if (remove) return DeckEditorLineEnter.Remove;
        if (undo) return DeckEditorLineEnter.Undo;
        return DeckEditorLineEnter.None;
    }
    // 改动59: a click on a marked editor slot opens the collection at THAT slot's card. Whether a click goes to the
    // collection is still the one 改动50 route (PickerCollectionRouteFor), and whether this slot is marked is still
    // DeckEditorSlotEntry's missing flag, so an unmarked slot (no gap, or a startable deck) names no card and keeps
    // the native editor click. The card is the slot's own id, never PickerCollectionRouteCard's first missing card.
    internal static string DeckEditorSlotRouteCard(PickerDeckGate gate, string cardId, IEnumerable<string> missingRows, bool wild)
    {
        if (PickerCollectionRouteFor(gate) != PickerCollectionRoute.CollectionManager) return null;
        CollectionEntry entry = DeckEditorSlotEntry(cardId, missingRows, wild);
        return entry != null && entry.Missing ? entry.CardId : null;
    }
    // 改动64: the editor slot the keyboard comes back to after a missing-copy jump. A click on a slot remembers that
    // slot's card, and the next editor pass focuses it again through this same DeckEditorMissingState, so a slot that
    // was completed while the collection was open (or a Wild-admitted card) is never focused. A click on the summary
    // line remembers no slot and the pass lands on the first missing slot the line itself routes
    // (PickerPlayFirstMissingCard); a deck that misses nothing names no slot at all.
    internal static string FocusReturnCardId(DeckEditorMissingState state, string clickedCardId)
    {
        if (state == null) return null;
        if (!string.IsNullOrWhiteSpace(clickedCardId))
        {
            CollectionEntry clicked = state.Slot(clickedCardId);
            if (clicked != null && clicked.Missing) return clicked.CardId;
        }
        string first = PickerPlayFirstMissingCard(state.Rows);
        if (first == null) return null;
        CollectionEntry entry = state.Slot(first);
        return entry != null && entry.Missing ? entry.CardId : null;
    }
    // 改动72: the missing-copy popup's closing acquire hands the keyboard back to the editing surface - the deck editor
    // slot of the card the popup just completed. The target comes from the same DeckEditorMissingState the 改动64 return
    // reads: while the deck still misses copies the 改动64 rule stands (the remembered slot, else the first gap), and a
    // deck the popup has just completed has no missing row left, so only the completed card's own slot can be named. No
    // measurable state, or no completed card, names no slot.
    internal static string PickerRefusalCloseFocusCardId(DeckEditorMissingState state, string completedCardId)
    {
        if (state == null) return null;
        if (state.Rows.Count > 0) return FocusReturnCardId(state, completedCardId);
        string card = completedCardId == null ? null : completedCardId.Trim();
        return string.IsNullOrEmpty(card) ? null : card;
    }
    // 改动72: the ring's text for the slot the popup's closing acquire completed. The slot misses nothing any more, so
    // the text says the gap is closed and promises no further acquire; the probe shows it through the same cloned
    // label the missing hint uses.
    internal const string PickerRefusalReturnedHint = "已补齐";
    // 改动66: the collection keeps the search box and the card-set filter of an earlier visit, and a card they hide
    // has no page at all, so the jump from a missing-copy entry lands on a blank list. The jump reads this plan before
    // it asks the page manager for the card: a leftover search text, or a set filter that hides the card's sets, is
    // cleared first. A collection that kept nothing clears nothing, so a jump without leftovers stays what it was.
    internal enum CollectionJumpClear { None = 0, Search = 1, CardSets = 2 }
    internal static CollectionJumpClear CollectionJumpClearFor(string searchText, bool setFilterRestricted) =>
        (string.IsNullOrWhiteSpace(searchText) ? CollectionJumpClear.None : CollectionJumpClear.Search)
        | (setFilterRestricted ? CollectionJumpClear.CardSets : CollectionJumpClear.None);
    // A set filter counts as restricted only when it really hides other sets: the Classic-only filter always, and a
    // filter without the Wild sets only while the collection is in Wild format (a Standard collection shows no Wild
    // sets by design). A probe that cannot read the filter is never restricted, so a failed read clears nothing.
    internal static bool CollectionSetFilterRestricted(bool wildFormat, bool? includesWild, bool? classicOnly) =>
        classicOnly == true || (wildFormat && includesWild == false);

    // 改动53: a marked tile states what its click does - acquire the copies it still misses. The hint restates the
    // tile's own count, and a satisfied tile keeps no hint (and no click), so the promise never appears without the jump.
    internal static string CollectionMissingMarkHint(int missingCopies) =>
        missingCopies > 0 ? "还缺 " + missingCopies + " 份，点击补齐" : null;
    // 改动54: a marked tile is a keyboard target too. The page names the action Enter runs with one shared key name, so
    // the probe and the suite cannot drift; only a tile that still misses copies takes focus, and a satisfied or unasked
    // tile names no action, so Enter can never jump from a card the deck does not need. The action lands on the 改动50
    // route (PickerCollectionRouteFor -> CollectionManager, first card by PickerCollectionRouteCard), never a selection
    // of its own.
    internal const string CollectionMissingKeyAction = "collection-missing-copies";
    internal static bool CollectionMissingKeyFocusable(int missingCopies) => missingCopies > 0;
    internal static string CollectionMissingKeyActionFor(int missingCopies) =>
        CollectionMissingKeyFocusable(missingCopies) ? CollectionMissingKeyAction : null;
    // 改动68: a click on a marked tile opens that card's crafting entry - the native crafting view the tile's own right
    // click already reaches - instead of only stating the gap. Whether the click crafts, keeps the collection jump it
    // had, or says in words why it cannot is one pure decision of the entry's own numbers: its card, whether the
    // collection owns it, the copies the deck still misses, and whether a crafting entry exists for that card. The probe
    // owns the native route and the wording; this names the action, the card and the message, never a UI object.
    internal enum CollectionEntryRoute { None, Collection, Crafting, Fallback }
    internal sealed class CollectionEntryRoutePlan
    {
        internal CollectionEntryRoutePlan(CollectionEntryRoute action, string cardId, string message)
        {
            Action = action;
            CardId = cardId;
            Message = message;
        }
        internal CollectionEntryRoute Action { get; }
        internal string CardId { get; }
        internal string Message { get; }
    }
    // An entry the collection already owns, and one that misses nothing, keep the collection route and are never sent
    // to crafting, so a satisfied tile cannot turn a click into a purchase. A missing card opens its own crafting entry
    // when it has one; a card without one falls back to the same collection jump plus the readable text below, never to
    // a silent no-op.
    internal static CollectionEntryRoutePlan CollectionEntryRouteFor(string cardId, bool owned, int missingCopies,
        bool craftingEntry)
    {
        if (string.IsNullOrWhiteSpace(cardId)) return null;
        string id = cardId.Trim();
        if (owned || missingCopies <= 0) return new CollectionEntryRoutePlan(CollectionEntryRoute.Collection, id, null);
        return craftingEntry
            ? new CollectionEntryRoutePlan(CollectionEntryRoute.Crafting, id, null)
            : new CollectionEntryRoutePlan(CollectionEntryRoute.Fallback, id, CollectionEntryNoCraftText(id, LocalProfile.IsWildAdmittedCard(id)));
    }
    // 改动93: the popup title takes the same Wild admission as the body, so a Wild-granted card is never titled
    // "cannot craft" above a body that says no crafting is needed.
    internal static string CollectionEntryNoCraftHeader(bool wildAdmitted) =>
        wildAdmitted ? "无需合成" : "无法合成";
    // The one wording of the no-entry fallback: the card the click landed on, and what it could not open. The probe
    // shows this text in the native popup channel, so a card without a crafting entry is explained rather than ignored.
    internal static string CollectionEntryNoCraftText(string cardId, bool wildAdmitted = false) =>
        wildAdmitted
            ? (string.IsNullOrWhiteSpace(cardId) ? "该卡" : cardId.Trim()) + " 是狂野模式随牌库开局自动拥有的卡，无需合成，已在收藏页定位到它"
            : (string.IsNullOrWhiteSpace(cardId) ? "该卡" : cardId.Trim()) + " 暂无可用的合成入口，已在收藏页定位到它";
    // The start refusal for an illegal deck, spelled the way the repository already refuses it (LocalShop.ValidateDeck
    // throws "Invalid local deck: <name>"). The missing-copy popup keeps its own text and card list.
    internal static string PickerIllegalDeckRefusal(string name) => "Invalid local deck: " + (name ?? "");
    // 改动49: the start refusal is one decision taken from the same gate the entry reads. A deck that misses copies
    // keeps the repository's missing-card list, an illegal deck keeps its own spelling, and a startable deck has
    // nothing to refuse. StartPicked calls this, so no second completeness judgment can disagree with the button.
    internal static string PickerStartRefusal(PickerDeckGate gate, string deckName, IEnumerable<string> missing,
        IEnumerable<string> deckCards = null, bool wild = false) =>
        gate == PickerDeckGate.MissingCards
            ? PickerMissingCopiesRefusal(missing)
            : gate == PickerDeckGate.IllegalDeck
                ? PickerFormatRefusal(deckCards, wild) ?? PickerIllegalDeckRefusal(deckName)
                : null;
    // 改动56: a deck that misses copies says how many and which one comes first: every missing copy is tallied the way
    // MissingCardRefusal tallies it, and the card is the first row (the lowest card id) the acquire entry opens, so the
    // popup and the entry can never name different cards.
    internal static string PickerMissingCopiesRefusal(IEnumerable<string> missing)
    {
        string[] rows = SortedMissingRows(missing);
        string prefix = PickerMissingCopiesPrefix(rows);
        return prefix == null ? "缺 0 张" : prefix + RowCardId(rows[0]);
    }
    // 改动63: the greyed Play entry explains on hover what it misses. It reads the refusal's own rows and tally
    // (SortedMissingRows / PickerMissingCopiesPrefix), so the entry, the start refusal and the hover text can never
    // state two different gaps. The text names the first three cards of that same card-id order and adds 等 only when
    // more cards are missing; a deck that misses nothing has nothing to explain and keeps no text at all.
    internal const string PickerPlayTooltipHeadline = "缺卡";
    internal const int PickerPlayTooltipNames = 3;
    internal static string PickerPlayTooltip(IEnumerable<string> missing)
    {
        string[] rows = SortedMissingRows(missing);
        string prefix = PickerMissingCopiesPrefix(rows);
        if (prefix == null) return null;
        var names = rows.Take(PickerPlayTooltipNames).Select(row => PickerCardName(RowCardId(row)));
        return prefix + string.Join("、", names) + (rows.Length > PickerPlayTooltipNames ? " 等" : "");
    }
    // The selected saved draft's own text, read only when the deck really misses copies, so a startable deck costs no
    // lookup; a deck that cannot be measured (no saved draft, or a legacy slot outside the saved list) has no text.
    internal static string PickerPlayTooltip(LocalProfile profile, LocalCustomDeck draft)
    {
        if (profile == null || draft == null || PickerMissingCards(profile, draft) <= 0) return null;
        try { return PickerPlayTooltip(profile.MissingDeckCards(draft.Id)); }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
    // The rows both the refusal and the tooltip read: a blank row names no card, and the order is the card-id ordinal.
    private static string[] SortedMissingRows(IEnumerable<string> missing) =>
        missing?.Where(row => !string.IsNullOrWhiteSpace(row))
            .OrderBy(RowCardId, StringComparer.Ordinal).ToArray() ?? Array.Empty<string>();
    // The tally both the refusal and the tooltip print ("缺 N 张："); null when the deck misses nothing.
    private static string PickerMissingCopiesPrefix(IReadOnlyList<string> rows) =>
        rows.Count == 0 ? null : "缺 " + rows.Sum(row => MissingCopies(RowCount(row))) + " 张：";
    // 改动90: the popup opens on the engine's start refusal, which names a count and a first card ("缺 3 张：AT_004").
    // Crafting from the popup rewrites that body from the rows it left, but the sentence in front stayed the one printed at
    // open, so the head said three cards while the tally below said two. A missing-copy refusal therefore opens on the
    // stable headline (no count, no card) and every recompute reads true. Any other gate, a sentence another caller wrote,
    // and null keep their own words, so the popups this change never touched read exactly as before.
    internal static string PickerRefusalStableMessage(PickerDeckGate gate, string refusal, IEnumerable<string> missing)
    {
        if (gate != PickerDeckGate.MissingCards || string.IsNullOrEmpty(refusal)) return refusal;
        string prefix = PickerMissingCopiesPrefix(SortedMissingRows(missing));
        return prefix != null && refusal.StartsWith(prefix, StringComparison.Ordinal)
            ? PickerPlayTooltipHeadline
            : refusal;
    }
    // A row's card id read as the card's own name, so the hover text says what the collection shows.
    private static string PickerCardName(string cardId) =>
        string.IsNullOrEmpty(cardId) ? cardId : SabberStoneCore.Model.Cards.FromId(cardId)?.Name ?? cardId;
    // 改动56: a card the current format does not admit can never be acquired, so its refusal must read as the format's
    // own refusal and never as a missing copy. The Standard format admits the Standard sets; the Wild format admits
    // those and the manifest's Past cards through the parallel Wild channel, so a Wild deck is never refused for its
    // format and this names no card there. The predicate is the one LocalShop.ValidateDeck rejects with "Invalid
    // Standard recipe deck", so the popup names the same card the save/start path refuses.
    internal static string PickerFormatRefusal(IEnumerable<string> deckCards, bool wild)
    {
        if (wild || deckCards == null) return null;
        string card = deckCards.FirstOrDefault(id => id != null
            && !LocalDecks.IsCustomCard(id) && !LocalCardCatalog.IsCore(id)
            && !LocalShop.IsStandardCard(SabberStoneCore.Model.Cards.FromId(id))
            && !LocalProfile.IsWildAdmittedCard(id));
        return card == null ? null : "此格式不允许 " + card;
    }
    // A row's count token follows its last space ("cardId ×N"); a row without one has no count token.
    private static string RowCount(string row)
    {
        int space = row.LastIndexOf(' ');
        return space < 0 ? string.Empty : row.Substring(space + 1);
    }
    // 改动47: whether ShowEditorCard keeps the pending card for another frame is one pure decision, so a runnable suite
    // can pin "clear only once the collection really jumped": a view that is not the card pages, or a card page whose
    // jump did not happen, keeps the intent; a jump that happened, a spent retry budget and a throwing page call clear it.
    internal static bool PickerEditorKeepsPending(bool cardPages, bool jumped, bool overBudget, bool faulted) =>
        !faulted && !overBudget && !(cardPages && jumped);
    // The card the collection opens at: the lowest card id of the missing list, read exactly as the refusal popup reads
    // it (blank rows name no card); null when the deck misses nothing.
    internal static string PickerPlayFirstMissingCard(IEnumerable<string> missing)
    {
        string row = missing?.Where(row => !string.IsNullOrWhiteSpace(row))
            .OrderBy(RowCardId, StringComparer.Ordinal).FirstOrDefault();
        return row == null ? null : RowCardId(row);
    }
    // The native caption behind a projected Play label: our "（缺 N 张）" suffix is ours, so a re-layout or a format
    // switch that rewrites the text must not be mistaken for a new native base.
    internal static string PickerPlayBaseLabel(string label)
    {
        if (string.IsNullOrEmpty(label)) return label;
        // 改动48: both refusal suffixes are ours, so both are peeled before a new base is taken.
        const string Illegal = "（牌组不合法）";
        if (label.EndsWith(Illegal, StringComparison.Ordinal))
            return label.Substring(0, label.Length - Illegal.Length);
        int at = label.LastIndexOf("（缺 ", StringComparison.Ordinal);
        return at > 0 && label.EndsWith(" 张）", StringComparison.Ordinal) ? label.Substring(0, at) : label;
    }
    // The missing slots of the selected saved draft, the same count the start refusal prints (LocalProfile
    // .MissingDeckSlotCount, Wild-aware). A deck that cannot be measured (no saved draft, or a legacy slot outside the
    // saved list) reports nothing, so the native Play button keeps the state the client gave it.
    internal static int PickerMissingCards(LocalProfile profile, LocalCustomDeck draft)
    {
        if (profile == null || draft == null) return 0;
        try { return profile.MissingDeckSlotCount(draft.Id); }
        catch (ArgumentException) { return 0; }
        catch (InvalidOperationException) { return 0; }
    }
    // A row's card id stands before the first space (the count follows it); a row without a count is all id.
    private static string RowCardId(string row)
    {
        int space = row.IndexOf(' ');
        return space < 0 ? row : row.Substring(0, space);
    }
    // A row's count is written "×N"; a row without such a suffix still counts as one missing copy.
    private static int MissingCopies(string count) =>
        count.Length > 1 && count[0] == '×' && int.TryParse(count.Substring(1), out int copies) ? copies : 1;
    // The copies an owned map still misses, one "cardId ×N" line per card ID (start-time totals, not per version).
    internal static List<string> MissingOwnedCards(IEnumerable<string> ids, IReadOnlyDictionary<string, int> owned)
    {
        if (ids == null || owned == null) return new List<string>();
        string[] deckIds = ids.ToArray();
        var deckOwned = LocalDecks.WithDeckCompanions(owned, deckIds);
        return deckIds.GroupBy(id => id, StringComparer.Ordinal)
            .Select(group => new {
                Id = group.Key,
                Missing = group.Count() - (deckOwned.TryGetValue(group.Key, out int count) ? count : 0)
            })
            .Where(row => row.Missing > 0)
            .Select(row => row.Id + " ×" + row.Missing).ToList();
    }
    internal static string DeleteFailureMessage(long id, string detail) =>
        "Local deck " + id + " was not deleted: "
        + ErrorDetail(detail) + ". Resolve the error and retry.";
    internal static string DeckWriteFailureMessage(string operation, long id, string detail)
    {
        if (operation != "create" && operation != "save" && operation != "delete" && operation != "import")
            throw new ArgumentException("Unknown deck operation.", nameof(operation));
        return "Local deck " + operation + " failed for " + id + ": "
            + ErrorDetail(detail) + (operation == "import" ? ". Nothing was saved. Try the import again." : ". Fix the deck and retry.");
    }
    internal static string ReorderRefreshFailureMessage(bool committed, string detail) =>
        (committed ? "Deck order was saved" : "Deck order is unchanged")
        + ", but the Collection display could not refresh: "
        + ErrorDetail(detail)
        + ". Reopen Collection to load the durable order.";
    internal static string DeleteRefreshFailureMessage(long id, string detail) =>
        "Local deck " + id + " was deleted, but the Collection display could not refresh: "
        + ErrorDetail(detail)
        + ". Reopen Collection to load the durable library.";
    internal static string CreateRefreshFailureMessage(long id, string detail) =>
        "Local deck " + id + " was saved, but Collection could not open it: "
        + ErrorDetail(detail)
        + ". Reopen Collection to load the durable deck.";
    internal static string SaveRefreshFailureMessage(long id, string detail) =>
        "Local deck " + id + " was saved, but the Collection display could not refresh: "
        + ErrorDetail(detail)
        + ". Reopen Collection to load the durable deck.";
    internal static bool IsExactLoaner(long deckId, string hero, IEnumerable<string> ids)
    {
        string key = DeckKeys.Skip(1).SingleOrDefault(candidate => DeckId(candidate) == deckId);
        if (key == null || ids == null) return false;
        var loaner = LocalDecks.Get(key);
        return hero == loaner.Hero && ids.OrderBy(id => id, StringComparer.Ordinal)
            .SequenceEqual(loaner.CardIds.OrderBy(id => id, StringComparer.Ordinal));
    }
    private static bool ValidPackCardKey(string key)
    {
        var card = LocalPackCard.FromKey(key);
        return (card.Premium == 0 || card.Premium == 1 || card.Premium == 3) && LocalProfile.KnownLedgerCard(card.Id);
    }
    internal static bool ShouldRefreshPremiumDecks(LocalProfile profile, string id, int premium) =>
        profile.ProgressionGrantedCount(id, premium) > 0;
    internal static string[] Receipt(string[] ids) => BatchReceipt(ids, 1);
    // A mass opening's receipt is its packs' cards in draw order: five per pack.
    internal static string[] BatchReceipt(string[] ids, int packs)
    {
        if (packs < 1 || packs > LocalProfile.MassPackLimit || ids == null || ids.Length != 5 * packs
            || ids.Any(id => !ValidPackCardKey(id)))
            throw new InvalidOperationException("Replay requires exactly five supported saved card IDs per pack.");
        return ids.ToArray();
    }
    internal static string[] PendingReceipt(IReadOnlyList<LocalPackResult> packs) =>
        packs == null || packs.Count == 0 ? null : BatchReceipt(packs.SelectMany(pack => pack.Cards.Select(card => card.Key)).ToArray(), packs.Count);
    // Native mass Done (summary dismissed): the director ran the mass flow for exactly this receipt.
    internal static bool CanAcknowledgeMassReveal(bool probeActive, bool revealRunning, bool massFlow, bool directorMatches,
        string[] savedIds, int savedPacks, string[] summaryIds, int summaryPacks, bool alreadyAcknowledged, bool highlightsFinished) =>
        probeActive && revealRunning && massFlow && directorMatches && !alreadyAcknowledged && highlightsFinished
        && savedPacks >= 2 && savedPacks <= LocalProfile.MassPackLimit
        && savedIds != null && savedIds.Length == 5 * savedPacks && summaryPacks == savedPacks
        && savedIds.All(ValidPackCardKey)
        && summaryIds != null && summaryIds.SequenceEqual(savedIds, StringComparer.Ordinal);
    // Retail hoovers a stack only for these: never Legacy (single opens) or a booster this build does not know.
    internal static bool MassOpenable(int boosterId, bool pendingReveal)
    {
        string type = PackTypeForBooster(boosterId);
        return !pendingReveal && FairPackRules.IsKnown(type) && type != FairPackRules.Legacy;
    }
    internal static LocalCardCount[] PackGrantDeltas(LocalProfile profile, IReadOnlyDictionary<string, int> grants, Func<string, int, int> nativeCount) =>
        grants.Select(pair => { var card = LocalPackCard.FromKey(pair.Key);
            return new LocalCardCount { Id = card.Id, Premium = card.Premium,
                Count = Math.Max(0, Math.Max(profile.StoredOwnedCount(card.Id, card.Premium), profile.OwnedCount(card.Id, card.Premium))
                    - nativeCount(card.Id, card.Premium)) }; })
            .Where(card => card.Count > 0).ToArray();
    // A dequeued native page must belong to the batch, including exact version quantities.
    internal static bool ReceiptContainsPage(string[] savedIds, string[] actorIds) =>
        savedIds != null && savedIds.Length >= 5 && savedIds.Length <= 5 * LocalProfile.MassPackLimit
        && savedIds.Length % 5 == 0 && savedIds.All(ValidPackCardKey)
        && actorIds != null && actorIds.Length == 5 && actorIds.All(id => id != null)
        && actorIds.GroupBy(id => id, StringComparer.Ordinal)
            .All(group => savedIds.Count(id => string.Equals(id, group.Key, StringComparison.Ordinal)) >= group.Count());
    // Actor proof always compares exactly five cards; a batch-wide subset is insufficient.
    internal static bool ReceiptMatchesActors(string[] savedIds, string[] actorIds) =>
        savedIds != null && savedIds.Length == 5 && ReceiptContainsPage(savedIds, actorIds);
    internal static int ProjectedPackCount(int unopenedPacks, int pendingPacks, bool revealRunning)
    {
        if (unopenedPacks < 0) throw new ArgumentOutOfRangeException(nameof(unopenedPacks));
        if (pendingPacks < 0) throw new ArgumentOutOfRangeException(nameof(pendingPacks));
        return checked(unopenedPacks + (!revealRunning ? pendingPacks : 0));
    }
    internal static IReadOnlyList<(int boosterId, int count)> ProjectedPackStacks(
        IReadOnlyList<(string type, int count)> inventory, string pendingType, int pendingPacks, bool revealRunning)
    {
        if (inventory == null) throw new ArgumentNullException(nameof(inventory));
        if (pendingPacks < 0) throw new ArgumentOutOfRangeException(nameof(pendingPacks));
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pack in inventory)
        {
            if (!FairPackRules.IsKnown(pack.type) || pack.count < 0)
                throw new ArgumentException("Invalid pack inventory", nameof(inventory));
            counts.Add(pack.type, pack.count);
        }
        if (pendingPacks > 0 && !FairPackRules.IsKnown(pendingType))
            throw new ArgumentException("Unknown pending pack type", nameof(pendingType));
        var stacks = new List<(int boosterId, int count)>();
        foreach (string type in new[] { FairPackRules.Legacy }.Concat(FairPackRules.PackTypes))
        {
            counts.TryGetValue(type, out int count);
            count = ProjectedPackCount(count, type == pendingType ? pendingPacks : 0, revealRunning);
            if (count > 0) stacks.Add((FairPackRules.NativeBoosterId(type), count));
        }
        return stacks;
    }
    internal static int[] BoosterIdsToZero(IEnumerable<int> actorBoosterIds,
        IReadOnlyList<(int boosterId, int count)> stacks) =>
        actorBoosterIds.Except(stacks.Select(stack => stack.boosterId)).ToArray();
    internal static string PackTypeForBooster(int boosterId) =>
        new[] { FairPackRules.Legacy }.Concat(FairPackRules.PackTypes)
            .FirstOrDefault(type => FairPackRules.NativeBoosterId(type) == boosterId);
    internal static bool TryProjectPackOpenability(bool probeActive, int boosterId,
        ref bool openable, ref string lockedReason)
    {
        if (!probeActive || !FairPackRules.IsKnown(PackTypeForBooster(boosterId))) return false;
        openable = true;
        lockedReason = string.Empty;
        return true;
    }
    internal static IReadOnlyDictionary<string, int> NewGrantCounts(IEnumerable<LocalPackCard> cards)
    {
        if (cards == null) throw new ArgumentNullException(nameof(cards));
        var items = cards.ToArray();
        if (items.Any(card => card == null || card.Id == null || !LocalProfile.KnownLedgerCard(card.Id)
            || (card.Premium != 0 && card.Premium != 1 && card.Premium != 3)
            || (card.DuplicateGold != 0 && (card.DuplicateGold != 10 || card.Premium != 0))))
            throw new InvalidOperationException("Invalid committed pack receipt.");
        return items.Where(card => card.DuplicateGold == 0).GroupBy(card => card.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
    }
    // Stored ownership and grants use receipt keys so premium versions cannot substitute for each other.
    internal static void ValidatePackOwnership(IReadOnlyDictionary<string, int> before,
        IReadOnlyDictionary<string, int> after, IReadOnlyDictionary<string, int> grants)
    {
        foreach (string key in before.Keys.Union(after.Keys, StringComparer.Ordinal).Union(grants.Keys, StringComparer.Ordinal))
        {
            int oldCount = before.TryGetValue(key, out int old) ? old : 0;
            int added = grants.TryGetValue(key, out int count) ? count : 0;
            int newCount = after.TryGetValue(key, out int current) ? current : 0;
            if (newCount != oldCount + added)
                throw new InvalidOperationException("Native pack ownership delta mismatch: " + key);
        }
    }
    internal static bool CanAcknowledgePackReveal(bool probeActive, bool revealRunning, bool doneShown,
        bool directorMatches, string[] savedIds, string[] actorIds, bool[] revealed, bool alreadyAcknowledged, string[] pageIds = null) =>
        probeActive && revealRunning && doneShown && directorMatches && !alreadyAcknowledged
        && revealed != null && revealed.Length == 5
        && revealed.All(value => value) && ReceiptMatchesActors(pageIds ?? savedIds, actorIds)
        && (pageIds == null || ReceiptContainsPage(savedIds, pageIds));
    internal static PackCompletionDisposition PackCompletion(bool probeActive, bool revealRunning,
        bool directorMatches, bool doneAcknowledged)
    {
        if (!probeActive) return PackCompletionDisposition.Passthrough;
        if (!revealRunning || !directorMatches) return PackCompletionDisposition.Ignore;
        return doneAcknowledged ? PackCompletionDisposition.Complete : PackCompletionDisposition.Fail;
    }
    internal static void ValidateSelection(string key, string hero, string[] ids, Dictionary<string, int> owned)
    {
        DeckId(key);
        if (ids == null || ids.Length != LocalDecks.DeckSize(ids) || ids.Any(id => id == null || (key == "custom" && !LocalDecks.IsCustomCard(id))))
            throw new InvalidOperationException("Native selection must contain the required number of supported cards.");
        LocalDecks.ValidateFabled(ids);
        if (key == "custom")
        {
            LocalDecks.Custom("Native selection", hero, ids);
            var deckOwned = owned == null ? null : LocalDecks.WithDeckCompanions(owned, ids);
            if (deckOwned == null || ids.GroupBy(id => id).Any(g => !deckOwned.TryGetValue(g.Key, out int count) || count < g.Count()))
                throw new InvalidOperationException("Custom native deck exceeds actual ownership.");
        }
        else
        {
            var loaner = LocalDecks.Get(key);
            if (loaner.Hero != hero || !loaner.CardIds.OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(ids.OrderBy(id => id, StringComparer.Ordinal)))
                throw new InvalidOperationException("Native loaner differs from immutable local deck.");
        }
    }
    // Start-time ownership for a personal deck: Wild-admitted cards are owned by the Wild channel, so a deck that
    // already passed IsDeckComplete must not fail this second, ledger-based check.
    internal static Dictionary<string, int> StartOwned(LocalProfile profile, IEnumerable<string> ids)
    {
        var owned = TotalOwned(profile);
        foreach (string id in ids ?? Enumerable.Empty<string>())
            if (LocalProfile.IsWildAdmittedCard(id))
                owned[id] = Math.Max(owned.TryGetValue(id, out int count) ? count : 0, LocalEconomy.MaximumPlayset);
        return owned;
    }
    // The picker asks whether a deck is owned through PLAYER_OWNS_EACH_COPY. A Wild deck is owned through
    // StartOwned (the Wild channel), never through the ledger, so the check takes the owned map as a parameter.
    internal static bool DeckOwned(IEnumerable<string> ids, IReadOnlyDictionary<string, int> owned)
    {
        if (ids == null || owned == null) return false;
        string[] deckIds = ids.ToArray();
        var deckOwned = LocalDecks.WithDeckCompanions(owned, deckIds);
        return deckIds.Length == LocalDecks.DeckSize(deckIds)
            && deckIds.GroupBy(id => id).All(group => deckOwned.TryGetValue(group.Key, out int count) && count >= group.Count());
    }
    // Start-time check of a personal deck: ownership here is the native total across versions
    // (per-version ownership is LocalProfile.IsDeckComplete's job, run before this).
    internal static void ValidateCustomStart(LocalProfile profile, long nativeId, LocalCustomDeck saved, LocalDeck resolved) =>
        ValidateCustomSelection(nativeId, saved.Hero, saved.Cards.ToArray(), resolved.Hero, resolved.CardIds.ToArray(), StartOwned(profile, resolved.CardIds));
    internal static void ValidateCustomSelection(long nativeId, string savedHero, string[] savedIds,
        string nativeHero, string[] nativeIds, Dictionary<string, int> owned)
    {
        if (!ValidateDraftProjection(nativeId, "Native deck", savedHero, savedIds,
            "Native deck", nativeHero, nativeIds, owned))
            throw new InvalidOperationException(MissingCardRefusal("The saved deck is incomplete. Acquire missing cards before playing.",
                MissingOwnedCards(nativeIds, owned)));
    }
    internal static bool ValidateDraftProjection(long nativeId, string savedName, string savedHero, string[] savedIds,
        string nativeName, string nativeHero, string[] nativeIds, IReadOnlyDictionary<string, int> owned)
    {
        if (!IsPersonalId(nativeId)) throw new InvalidOperationException("Native deck ID is not personal.");
        LocalProfile.LedgerDeck(savedName, savedHero, savedIds, null, false);
        LocalProfile.LedgerDeck(nativeName, nativeHero, nativeIds, null, false);
        if (savedName != nativeName || savedHero != nativeHero || !savedIds.OrderBy(id => id, StringComparer.Ordinal)
            .SequenceEqual(nativeIds.OrderBy(id => id, StringComparer.Ordinal)))
            throw new InvalidOperationException("Native draft differs from its persisted snapshot.");
        if (owned == null) return false;
        var deckOwned = LocalDecks.WithDeckCompanions(owned, nativeIds);
        return nativeIds.Length == LocalDecks.DeckSize(nativeIds) && LocalCardCatalog.WithinCopyLimits(nativeIds)
            && nativeIds.GroupBy(id => id).All(group => deckOwned.TryGetValue(group.Key, out int count) && count >= group.Count());
    }
    internal static MethodInfo ResolvePublisher(Type type)
    {
        var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic).Where(m =>
            m.Name == "OnNetCacheObjReceived" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1
            && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == m.GetGenericArguments()[0]).ToArray();
        if (methods.Length != 1) throw new MissingMethodException(type.FullName, "OnNetCacheObjReceived<T>(T)");
        return methods[0];
    }
    internal static bool AllowedCache(string name) => new[] {
        "NetCacheCollection", "NetCacheDecks", "NetCacheProfileNotices", "NetCacheArcaneDustBalance", "NetCacheClientOptions",
        "NetCacheFeatures", "NetCacheHeroLevels", "NetCacheBoosters", "NetCacheProfileProgress", "NetCachePlayerRecords",
        "NetCacheMedalInfo", "NetCacheCardBacks", "NetCacheCoins", "NetCacheFavoriteHeroes", "NetCachePets"
    }.Contains(name);
    internal static bool AllowedPreference(string name) => name == "COLLECTION_MANAGER" || name == "PLAYER_FLAGS";
    internal static bool AllowedPreferenceSave(string key, string subkey, long[] values) => key == "COLLECTION_MANAGER"
        || key == "PLAYER_FLAGS" && subkey == "PLAYER_FLAGS_HAS_SEEN_MASS_PACK_OPENING_TOOLTIP"
            && values != null && values.Length == 1 && values[0] == 1
        || key == "PLAYER_FLAGS" && AllowedArenaPreference(subkey, values);
    internal static bool AllowedArenaPreference(string subkey, long[] values) => values != null && values.Length == 1
        && (subkey == "PLAYER_FLAGS_LAST_SEEN_ARENA_SEASON" && values[0] == 1
            || subkey == "PLAYER_FLAGS_SHOULD_START_UNDERGROUND_ARENA" && values[0] == 0
            || subkey == "PLAYER_FLAGS_HAS_SEEN_UNDERGROUND_UNLOCK_ANIMATION" && values[0] == 1);
    // Format picker modes, as the popup's own event and object names spell them (WILD_BUTTON_CLICKED, ...).
    internal static readonly string[] FormatPickerModes = { "STANDARD", "WILD", "CASUAL", "CLASSIC", "TWIST" };
    // Which mode a picker button selects: a single mode named by its own send-event actions wins; otherwise the nearest
    // object name (button first, then ancestors) naming exactly one mode; null when unnamed or ambiguous.
    internal static string FormatPickerMode(IEnumerable<string> eventNames, IEnumerable<string> namesNearestFirst)
    {
        string Single(string text)
        {
            string upper = (text ?? "").ToUpperInvariant();
            var hits = FormatPickerModes.Where(mode => upper.Contains(mode)).ToArray();
            return hits.Length == 1 ? hits[0] : null;
        }
        var fromEvents = (eventNames ?? Enumerable.Empty<string>()).Select(Single).Where(mode => mode != null).Distinct().ToArray();
        if (fromEvents.Length != 0) return fromEvents.Length == 1 ? fromEvents[0] : null;
        foreach (string name in namesNearestFirst ?? Enumerable.Empty<string>())
        {
            string mode = Single(name);
            if (mode != null) return mode;
        }
        return null;
    }
    // SoloStone plays Standard, Wild and Casual (#37, Wild pool = Standard + Past): Classic and Twist stay visible but disabled.
    internal static bool IsDisabledFormatMode(string mode) => mode != null && mode != "STANDARD" && mode != "WILD" && mode != "CASUAL";
    // The native picker's Standard/Casual choice (NativeFormatLock.StandardMode keeps it; boot restores the save's
    // LocalProfile.PrefersCasual). IN_RANKED_PLAY_MODE reads its inverse, so the client renders Casual natively.
    internal static bool CasualPlayMode;
    // True between the picker switch's prefix and postfix (NativeFormatLock.StandardMode/StandardModeDone).
    internal static bool PickerSwitchActive;
    // The value Options.SetInRankedPlayMode stores: a picker switch adopts the request (once); anything else keeps the mode.
    internal static bool FollowRankedPlayMode(bool requested)
    {
        if (!PickerSwitchActive) return !CasualPlayMode;
        PickerSwitchActive = false;
        CasualPlayMode = !requested;
        return requested;
    }
    // Disabled picker button tint (live 2026-10-25: desaturate alone was invisible on the picker art). The material's own
    // colour property at DisabledFormatBrightness of its shared value, alpha kept: _Color first, else _TintColor; null when
    // the shader has neither. Always computed from the shared material, so re-applying never compounds.
    internal const float DisabledFormatBrightness = 0.45f;
    internal static (string Property, float R, float G, float B, float A)? DisabledFormatTint(
        (float R, float G, float B, float A)? color, (float R, float G, float B, float A)? tint)
    {
        string property = color.HasValue ? "_Color" : tint.HasValue ? "_TintColor" : null;
        if (property == null) return null;
        var source = color ?? tint.Value;
        return (property, source.R * DisabledFormatBrightness, source.G * DisabledFormatBrightness,
            source.B * DisabledFormatBrightness, source.A);
    }
    internal static int DeathKnightTipBit(string subkeyName)
    {
        switch (subkeyName)
        {
            case "HAS_SEEN_DK_DECK_BUILDING_INTRO_TUTORIAL": return 0;
            case "HAS_SEEN_DK_DECK_BUILDING_TRIPLE_RUNES_POPUP": return 1;
            case "HAS_SEEN_DK_DECK_BUILDING_RUNE_SLOT_AVAILABLE_POPUP": return 2;
            case "HAS_SEEN_DK_DECK_BUILDING_CANNOT_ADD_RUNES_POPUP": return 3;
            default: return -1;
        }
    }
    internal static bool TryGetOnboardingOption(bool isolated, string option, out bool value)
    {
        value = false;
        if (!isolated) return false;
        // Empty offline ClientOptions must not make every launch a new-player visit.
        switch (option)
        {
            case "HAS_SEEN_COLLECTIONMANAGER":
            case "HAS_SEEN_COLLECTIONMANAGER_AFTER_PRACTICE":
            case "HAS_STARTED_A_DECK":
            case "HAS_SEEN_PACK_OPENING":
            case "HAS_OPENED_BOOSTER":
            case "HAS_SEEN_SET_FILTER_TUTORIAL":
            case "HAS_SEEN_MULLIGAN":
            case "HAS_SEEN_THE_COIN":
            case "HAS_SEEN_STEALTH_TAUNTER":
                value = true;
                return true;
            case "IN_RANKED_PLAY_MODE":
                value = !CasualPlayMode;
                return true;
            default:
                return false;
        }
    }
}

// Delete notices wait for their own confirmation's hide, never another dialog's event.
internal sealed class NativeDeckDeleteNotice
{
    private readonly object manager, dialog;
    private bool hidden, consumed;
    internal string Header { get; }
    internal string Message { get; }
    internal NativeDeckDeleteNotice(object manager, object dialog, string header, string message)
    { this.manager = manager; this.dialog = dialog; Header = header; Message = message; }
    internal void MarkHidden(object owner) { if (ReferenceEquals(dialog, owner)) hidden = true; }
    internal bool TryTake(object owner, bool localContext)
    {
        if (consumed || !hidden || !ReferenceEquals(manager, owner)) return false;
        consumed = true;
        return localContext;
    }
}
