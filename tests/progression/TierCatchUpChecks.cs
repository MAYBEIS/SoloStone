using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Serialization;

internal static class TierCatchUpChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Tier catch-up: " + message);
    }

    internal static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "hs-tier-catchup-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try { TruthTable(); LatchResets(Path.Combine(root, "latch")); AckFailureRetries(Path.Combine(root, "ack")); InFlightDedupe(Path.Combine(root, "in-flight")); }
        finally { Directory.Delete(root, true); }
        Console.WriteLine("PASS milestone catch-up latch resets after a failed enqueue and after acknowledgement, and stays latched while a presentation is in flight");
    }

    // The gate must let a second attempt through only when nothing is in flight or the last one failed.
    private static void TruthTable()
    {
        Check(LocalTierRewardCatchUp.ShouldQueueMilestoneCatchUp(false, true, true, true, false),
            "a fresh idle profile with pending rewards must queue");
        Check(!LocalTierRewardCatchUp.ShouldQueueMilestoneCatchUp(true, true, true, true, false),
            "a queued attempt must not queue twice while it has not failed");
        Check(LocalTierRewardCatchUp.ShouldQueueMilestoneCatchUp(true, true, true, true, true),
            "a queued attempt that failed must be allowed to retry");
        Check(!LocalTierRewardCatchUp.ShouldQueueMilestoneCatchUp(false, false, true, true, false),
            "a busy client must not queue");
        Check(!LocalTierRewardCatchUp.ShouldQueueMilestoneCatchUp(false, true, false, true, false),
            "a missing profile must not queue");
        Check(!LocalTierRewardCatchUp.ShouldQueueMilestoneCatchUp(false, true, true, false, false),
            "a profile without pending rewards must not queue");
        Check(!LocalTierRewardCatchUp.ShouldQueueMilestoneCatchUp(false, true, true, false, true),
            "no pending rewards must not queue even after a failure");
    }

    // A rule-0 shape no V13+ build writes, used here only to obtain a real pending catch-up receipt.
    private static string PendingProfile(string root)
    {
        string legacy = Path.Combine(root, "profile.xml");
        var slot = ProfileCatalog.Create(legacy, "Catch-up", new ProfileOptions());
        string path = ProfileCatalog.ProfilePathForId(legacy, slot.Id);
        LocalProfileData saved;
        using (var stream = File.OpenRead(path))
            saved = (LocalProfileData)new XmlSerializer(typeof(LocalProfileData)).Deserialize(stream);
        saved.LadderRuleVersion = 0; saved.LadderState = null;
        saved.Matches = Enumerable.Range(0, 15).Select(index => {
            string id = Guid.NewGuid().ToString(); int seed = index; LocalReward reward;
            do reward = LocalEconomy.RewardV4("Won", 10, false, LocalEconomy.RewardRollSeed(id, seed++));
            while (reward.Dust != 0);
            return new LocalMatchRecord { Id = id, Deck = "mage", DeckHero = "HERO_08", Opponent = "priest", Seed = seed - 1,
                StartedUtc = "2026-10-24T00:00:00.0000000Z", Result = "Won", Turns = 10,
                RewardVersion = 4, RewardFacts = new LocalRewardFacts(), Gold = GrindTiers.Standard.Gold(reward.Gold) };
        }).ToList();
        saved.GoldBalance = saved.Matches.Sum(match => match.Gold);
        using (var stream = File.Create(path)) new XmlSerializer(typeof(LocalProfileData)).Serialize(stream, saved);
        return path;
    }

    private static void LatchResets(string root)
    {
        using var profile = new LocalProfile(PendingProfile(root));
        Check(profile.PendingMilestoneCatchUp != null, "fixture has no pending catch-up receipt");
        var catchUp = new LocalTierRewardCatchUp();
        var errors = new List<Exception>();
        int failed = 0, presented = 0;
        catchUp.Update(profile, true, (_, __) => {
            failed++;
            throw new InvalidOperationException("enqueue exploded");
        }, error => errors.Add(error));
        Check(failed == 1 && errors.Count == 1, "the exploding enqueue was not attempted once or not logged");
        catchUp.Update(profile, true, (receipt, done) => { presented++; done(); }, error => errors.Add(error));
        Check(presented == 1, "the retry after a failed enqueue never reached the presenter (queued latch stuck)");
        Check(profile.PendingMilestoneCatchUp == null, "the accepted presentation did not acknowledge the receipt");
        catchUp.Update(profile, true, (_, __) => presented++, error => errors.Add(error));
        Check(presented == 1, "an acknowledged receipt was queued again");
    }

    // The stored receipt's id is what the presentation acknowledges. Replacing it behind a captured receipt makes
    // AcknowledgeMilestoneCatchUp reject the captured id, which is the throwing path the latch reset guards.
    private static LocalProfileData StoredData(LocalProfile profile)
        => (LocalProfileData)typeof(LocalProfile).GetField("data", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(profile);

    // An acknowledgement that throws must release the latch so the next idle frame retries (LocalTierRewardCatchUp.cs:28).
    private static void AckFailureRetries(string root)
    {
        using var profile = new LocalProfile(PendingProfile(root));
        Check(profile.PendingMilestoneCatchUp != null, "ack fixture has no pending catch-up receipt");
        var catchUp = new LocalTierRewardCatchUp();
        var errors = new List<Exception>();
        int enqueued = 0, retried = 0;
        catchUp.Update(profile, true, (_, done) => {
            enqueued++;
            // Break the id between the captured receipt and the stored one so the acknowledgement throws.
            if (enqueued == 1) StoredData(profile).MilestoneCatchUp.Id = "catchup:mismatch";
            done();
        }, error => errors.Add(error));
        Check(enqueued == 1 && errors.Count == 1, "the throwing acknowledgement was not attempted once or not logged");
        Check(profile.PendingMilestoneCatchUp != null, "the receipt must stay pending after a failed acknowledgement");
        catchUp.Update(profile, true, (_, done) => { enqueued++; retried++; done(); }, error => errors.Add(error));
        Check(retried == 1, "the retry after a failed acknowledgement never reached the presenter (queued latch stuck)");
        Check(profile.PendingMilestoneCatchUp == null, "the retry did not acknowledge the receipt");
    }

    // Only an attempt that is still in flight may block a repeat (LocalTierRewardCatchUp.cs:17-18).
    private static void InFlightDedupe(string root)
    {
        using var profile = new LocalProfile(PendingProfile(root));
        Check(profile.PendingMilestoneCatchUp != null, "in-flight fixture has no pending catch-up receipt");
        var catchUp = new LocalTierRewardCatchUp();
        var errors = new List<Exception>();
        int enqueued = 0;
        Action firstDone = null;
        catchUp.Update(profile, true, (_, done) => { enqueued++; firstDone = done; }, error => errors.Add(error));
        Check(enqueued == 1 && firstDone != null, "the first idle frame did not enqueue");
        catchUp.Update(profile, true, (_, __) => enqueued++, error => errors.Add(error));
        Check(enqueued == 1, "an in-flight presentation was queued a second time");
        firstDone();
        Check(profile.PendingMilestoneCatchUp == null, "the completed presentation did not acknowledge the receipt");
        catchUp.Update(profile, true, (_, __) => enqueued++, error => errors.Add(error));
        Check(enqueued == 1, "an acknowledged receipt was queued after its presentation finished");
    }
}
