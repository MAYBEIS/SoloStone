using System.Text.Json;
using SabberStoneCore.Model;

// 改动122 (owner 2026-12-01): the whole historical season is browsable in Wild and craftable from the collection.
// Every implemented collectible card of a retired set is a catalog Past member, and the plugin's Wild channel already
// consumes that catalog: LocalShop.IsWildAdmittedCard -> LocalProfile.IsWildAdmittedCard -> LocalCrafting.CraftableIds
// (craft prices, collection rows and the native Wild card list all follow the same set).
internal static class WildFullSeasonChecks
{
    private const string Eligibility = "data/pools/pool-eligibility-v1.json";

    // The retired sets this registration fills. Every one of them must still contribute Past cards.
    private static readonly string[] SeasonSets = { "LEGACY", "EXPERT1", "ICECROWN", "LOOTAPALOOZA", "UNGORO", "BOOMSDAY",
        "GANGS", "OG", "TROLL", "GILNEAS", "DALARAN", "TGT", "PE1", "KARA", "LOE", "FP1", "BRM" };

    // One card from each of three retired sets: League of Explorers, One Night in Karazhan, Blackrock Mountain.
    private static readonly string[] NamedCards = { "LOE_077", "LOE_011", "KAR_004", "BRM_024" };

    private static int checks;
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("wild full season: " + message);
        checks++;
    }
    private static bool Refused(Action action)
    {
        try { action(); } catch (InvalidOperationException) { return true; }
        return false;
    }
    private static (int Craft, int Dust) Price(string cardId)
    {
        LocalCrafting.TryGetPrice(cardId, out int craft, out int dust);
        return (craft, dust);
    }

    internal static void Run()
    {
        var policy = OfflinePoolPolicy.Load();
        var past = policy.Members.Where(member => member.Scope == "Past").ToArray();
        // Every implemented collectible retired card plus the unimplemented shell cards shown for collection only.
        Check(past.Length == 2320, "the catalog registers the whole historical season as Past, got " + past.Length);
        Check(policy.Members.Count(member => member.Scope == "Standard") == 1186, "Standard membership matches the client modules");
        Check(policy.Members.Count(member => member.Scope == "Inactive") == 130, "Inactive membership unchanged");
        Check(SeasonSets.All(set => past.Any(member => member.Set == set)),
            "every retired set keeps Past cards, missing: " + string.Join(",", SeasonSets.Where(set => past.All(member => member.Set != set))));
        Named();
        Admitted(past);
        Craftable(past);
        Standard(policy);
        Consistency(policy);
        Console.WriteLine("PASS wild full season: " + past.Length + " Past cards admitted and priced across " + SeasonSets.Length
            + " retired sets; Standard/Inactive unchanged; catalog and eligibility cache agree (" + checks + " checks)");
    }

    // The named cards were outside the catalog entirely: Wild owns them now, and a Wild deck may hold one while the
    // Standard channel still refuses the same deck.
    private static void Named()
    {
        foreach (string id in NamedCards)
        {
            Check(LocalProfile.IsWildAdmittedCard(id), "a retired card joins the Wild channel: " + id);
            Check(LocalCrafting.GetIneligibility(id) == CraftIneligibility.None, "a retired card is craftable: " + id);
            var price = Price(id);
            Check(price.Craft > 0 && price.Dust > 0, "a retired card carries a crafting price: " + id);
        }
        var deck = LocalDecks.Get("mage").CardIds;
        deck[0] = NamedCards[0];
        LocalShop.ValidateDeck("Wild season", "HERO_08", deck, null, true, false, false, true);
        Check(Refused(() => LocalShop.ValidateDeck("Standard season", "HERO_08", deck, null, true, false, true, false)),
            "the Standard channel still refuses a retired card");
    }

    // The plugin's Wild channel admits exactly the catalog's Past members: this is what the collection lists and what
    // a Wild deck may play without owning ledger copies.
    private static void Admitted(OfflinePoolPolicy.Member[] past)
    {
        var admitted = new HashSet<string>(LocalProfile.IsWildAdmittedCardIds(), StringComparer.Ordinal);
        Check(admitted.Count == past.Length, "the Wild channel admits every Past member, got " + admitted.Count);
        Check(admitted.SetEquals(past.Select(member => member.CardId).OrderBy(id => id, StringComparer.Ordinal)),
            "the Wild channel admits exactly the Past members");
        foreach (var member in past)
            Check(LocalProfile.IsWildAdmittedCard(member.CardId), "Past member reaches LocalProfile: " + member.CardId);
    }

    // Crafting prices the season: every ordinary retired card the ledger can own is in the crafting set at its rarity
    // price. Basic (FREE rarity), starter-granted and Core-reprint cards stay uncraftable, as they always were
    // (CORE_* copies are granted by Core progression instead of the crafting ledger).
    private static void Craftable(OfflinePoolPolicy.Member[] past)
    {
        var starter = new HashSet<string>(LocalEconomy.StarterCollection.Keys, StringComparer.Ordinal);
        var craftable = new HashSet<string>(LocalCrafting.CraftableCardIds, StringComparer.Ordinal);
        int priced = 0;
        foreach (var member in past)
        {
            if (member.Type != "MINION" && member.Type != "SPELL" && member.Type != "WEAPON") continue;
            if (member.Rarity == "FREE" || starter.Contains(member.CardId) || LocalCardCatalog.IsCore(member.CardId)) continue;
            Check(craftable.Contains(member.CardId), "a retired card joins the crafting ledger: " + member.CardId);
            var price = Price(member.CardId);
            Check(price.Craft == CraftPrice(member.Rarity) && price.Dust > 0,
                "a retired " + member.Rarity + " card prices at its rarity: " + member.CardId);
            priced++;
        }
        Check(priced > 1500, "the season prices its ordinary cards, priced " + priced);
    }

    private static int CraftPrice(string rarity) => rarity switch
    {
        "COMMON" => LocalCrafting.CommonCraft,
        "RARE" => LocalCrafting.RareCraft,
        "EPIC" => LocalCrafting.EpicCraft,
        "LEGENDARY" => LocalCrafting.LegendaryCraft,
        _ => throw new Exception("wild full season: unexpected rarity " + rarity)
    };

    // Standard legality is untouched: a retired card is still outside Standard, and the unproven legacy sample the
    // engine proof excludes (CS2_182) stays unregistered.
    private static void Standard(OfflinePoolPolicy policy)
    {
        foreach (string id in NamedCards)
        {
            Check(!LocalCardCatalog.IsStandardId(id), "a retired card stays outside Standard: " + id);
            Check(!LocalShop.IsStandardCard(Cards.FromId(id)), "a retired card is not a Standard shop card: " + id);
        }
        Check(policy.Members.All(member => member.CardId != "CS2_182"), "the unproven legacy sample stays unregistered");
        Check(!LocalProfile.IsWildAdmittedCard("CS2_182"), "the unproven legacy sample stays out of the Wild channel");
        Check(policy.Sets.SequenceEqual(new[] { "EMERALD_DREAM", "THE_LOST_CITY", "TIME_TRAVEL", "CATACLYSM",
            "ESCAPEFROM_VIOLET_HOLD", "CORE" }), "the active meta sets are unchanged by the season registration");
    }

    // One eligibility record per catalog member, with the same identity, proof key, kind and dependencies: the cache the
    // pool derivation reads can never drift from the shipped catalog.
    private static void Consistency(OfflinePoolPolicy policy)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Eligibility));
        var records = document.RootElement.GetProperty("records").EnumerateArray()
            .ToDictionary(record => record.GetProperty("cardId").GetString(), StringComparer.Ordinal);
        Check(records.Count == policy.Members.Count, "one eligibility record per catalog member, got " + records.Count);
        foreach (var member in policy.Members)
        {
            Check(records.TryGetValue(member.CardId, out var record), "eligibility record for " + member.CardId);
            Check(record.GetProperty("dbfId").GetInt32() == member.DbfId
                && record.GetProperty("proofKey").GetString() == member.ProofKey
                && record.GetProperty("registrationKind").GetString() == member.RegistrationKind
                && record.GetProperty("dependencyIds").EnumerateArray().Select(id => id.GetString()).SequenceEqual(member.DependencyIds),
                "eligibility record agrees with the catalog: " + member.CardId);
        }
    }
}
