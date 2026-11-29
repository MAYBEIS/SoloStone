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
        try { TruthTable(); LatchResets(Path.Combine(root, "latch")); AckFailureRetries(Path.Combine(root, "ack")); InFlightDedupe(Path.Combine(root, "in-flight")); IndependentCatchUpQueues(); IndependentCatchUpEntry(); }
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

    // 改动102: startup catch-up must enqueue on its own presenter and its own step. Sharing the settlement step made
    // one start Abandon the other (NativeTierRewardStep.Present:69 'superseded by a new presentation').
    private static void IndependentCatchUpEntry()
    {
        string root = RepoRoot.Find("plugin/NativeResultsUI.cs");
        Check(root != null, "the repository root must be readable for the catch-up entry guard");
        string ui = File.ReadAllText(Path.Combine(root, "plugin/NativeResultsUI.cs"));
        string native = File.ReadAllText(Path.Combine(root, "plugin/NativeTierRewards.cs"));
        Check(CountOf(ui, "private static readonly LocalTierRewardsOnly catchUpOnly") == 1,
            "the catch-up queue must be its own LocalTierRewardsOnly");
        Check(CountOf(ui, "internal static void PresentMilestoneCatchUp(LocalResultsReceipt receipt, Action done)") == 1,
            "the catch-up presenter must have its own entry point");
        Check(CountOf(ui, "catchUpOnly.Update(") == 1, "the catch-up queue must be pumped exactly once per frame");
        string pump = SliceOf(ui, "catchUpOnly.Update(", "flow.Update();");
        Check(pump.Contains("CatchUpTierStep", StringComparison.Ordinal),
            "the catch-up queue must present with its own step, not the settlement one");
        Check(CountOf(ui, "internal static ILocalTierRewardStep CatchUpTierStep") == 1,
            "the catch-up step must have its own property");
        Check(CountOf(ui, "catchUpOnly.BlocksEscape(") == 1 && CountOf(ui, "catchUpOnly.CanStart(") == 1
            && CountOf(ui, "catchUpOnly.CanNavigate(") == 1,
            "the catch-up popup must hold escape, start and navigation like the settlement one");
        // Source-level guard only (NOT a behavior assertion): tests/progression does not compile NativeTierRewards.cs,
        // so its Update cannot be driven in this process. The catch-up step owns the chest-rebuild / fallback-popup /
        // load-timeout lifecycle in NativeTierRewardStep.Update; pumping only the settlement step drops all of it.
        Check(CountOf(native, "catchUpStep?.Update()") == 1,
            "the catch-up step must be pumped every frame (plugin/NativeTierRewards.cs:33)");
        Check(CountOf(native, "NativeResultsUI.PresentMilestoneCatchUp,") == 1,
            "catch-up must enqueue on its own presenter");
        Check(CountOf(native, "NativeResultsUI.PresentTierRewardsOnly,") == 0,
            "catch-up must not enqueue on the settlement presenter");
        Check(CountOf(native, "CatchUpTierStep = catchUpStep = new NativeTierRewardStep") == 1,
            "catch-up must own a second step instance");
        Check(CountOf(native, "new NativeTierRewardStep(") == 2,
            "settlement and catch-up must each construct their own step");
    }


    // 改动102 反假绿: drive two independent LocalTierRewardsOnly queues through the real Enqueue/Update/Finish
    // chain. A shared queue or a shared step makes one presentation supersede the other, which source-text counts
    // cannot see. Steps stay pending until the test fires their callback, so both presentations can be Active at once.
    private sealed class ManualTierStep : ILocalTierRewardStep
    {
        internal LocalResultsReceipt Shown;
        internal Action Done;
        internal int PresentCount, RetireCount;
        public void Present(LocalResultsReceipt receipt, Action done) { PresentCount++; Shown = receipt; Done = done; }
        public bool AwaitingPlayer => true;
        public void Retire() { RetireCount++; Shown = null; Done = null; }
        internal void Complete() { var done = Done; Done = null; done?.Invoke(); }
    }

    private static void IndependentCatchUpQueues()
    {
        var errors = new List<Exception>();
        var settlement = new LocalTierRewardsOnly(log: error => errors.Add(error));
        var catchUp = new LocalTierRewardsOnly(log: error => errors.Add(error));
        var settlementStep = new ManualTierStep();
        var catchUpStep = new ManualTierStep();
        var settlementReceipt = new LocalResultsReceipt { MatchId = "settlement:102" };
        var catchUpReceipt = new LocalResultsReceipt { MatchId = "catchup:102" };
        int settlementDone = 0, catchUpDone = 0;
        settlement.Enqueue(settlementReceipt, () => settlementDone++);
        catchUp.Enqueue(catchUpReceipt, () => catchUpDone++);

        settlement.Update(false, false, settlementStep);
        Check(settlement.Active, "pumping the settlement queue must activate it");
        Check(!catchUp.Active, "pumping one queue must not activate the other queue");
        Check(settlementStep.PresentCount == 1 && ReferenceEquals(settlementStep.Shown, settlementReceipt),
            "the settlement queue must present its own receipt on its own step");
        Check(catchUpStep.PresentCount == 0, "the catch-up step must stay untouched while only settlement is pumped");
        Check(!settlement.CanStart(false) && !settlement.CanNavigate(false, true) && settlement.BlocksEscape(false),
            "an active settlement presentation must hold start, navigation and escape");
        Check(catchUp.CanStart(false) && catchUp.CanNavigate(false, false) && !catchUp.BlocksEscape(false),
            "an idle catch-up queue must not block start, navigation or escape");

        catchUp.Update(false, false, catchUpStep);
        Check(settlement.Active && catchUp.Active, "settlement and catch-up must be able to present at the same time");
        Check(catchUpStep.PresentCount == 1 && ReferenceEquals(catchUpStep.Shown, catchUpReceipt),
            "the catch-up queue must present its own receipt on its own step");
        Check(settlementStep.RetireCount == 0 && settlementStep.Done != null,
            "activating catch-up must not retire or supersede the active settlement step");
        Check(settlementDone == 0 && catchUpDone == 0, "enqueue alone must not complete either presentation");
        Check(!catchUp.CanStart(false) && !catchUp.CanNavigate(false, true) && catchUp.BlocksEscape(false),
            "an active catch-up presentation must hold start, navigation and escape");

        catchUpStep.Complete();
        Check(catchUpDone == 1 && settlementDone == 0, "the catch-up Done callback must not fire the settlement one");
        Check(!catchUp.Active && settlement.Active, "finishing catch-up must not deactivate settlement");
        Check(settlementStep.Done != null, "finishing catch-up must keep the settlement presentation alive");

        settlementStep.Complete();
        Check(settlementDone == 1 && catchUpDone == 1, "the settlement Done callback must fire only on its own completion");
        Check(!settlement.Active && !catchUp.Active, "both queues must be idle after their presentations finish");
        Check(errors.Count == 0, "independent presentations must not log errors: " + string.Join(" | ", errors.Select(e => e.Message)));
    }

    private static int CountOf(string source, string needle)
    {
        int count = 0;
        for (int at = source.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = source.IndexOf(needle, at + needle.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    private static string SliceOf(string source, string from, string to)
    {
        int start = source.IndexOf(from, StringComparison.Ordinal);
        if (start < 0) return string.Empty;
        int end = source.IndexOf(to, start + from.Length, StringComparison.Ordinal);
        return end < 0 ? source.Substring(start) : source.Substring(start, end - start);
    }
}
