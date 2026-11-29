using System;
using System.Linq;

internal sealed class LocalTierRewardCatchUp
{
    private bool queued;

    // The profile re-flags the same catch-up receipt as pending on every load (LocalProfileMilestones.cs:46-62), so a
    // latch that is never released would hide the chest for the rest of the process. Only an attempt that is still
    // in flight may block a repeat; a failed enqueue must be retryable.
    internal static bool ShouldQueueMilestoneCatchUp(bool queued, bool idle, bool hasProfile, bool hasPending, bool enqueueFailed)
        => idle && hasProfile && hasPending && (!queued || enqueueFailed);

    internal void Update(LocalProfile profile, bool idle, Action<LocalResultsReceipt, Action> enqueue, Action<Exception> log)
    {
        var pending = profile?.PendingMilestoneCatchUp;
        if (!ShouldQueueMilestoneCatchUp(queued, idle, profile != null, pending != null, false)) return;
        queued = true;
        bool completed = false;
        try
        {
            enqueue(new LocalResultsReceipt { MatchId = pending.Id,
                TierRewards = pending.TierRewards.Select(LocalProfile.Clone).ToArray() }, () => {
                if (completed) return;
                completed = true;
                try { profile.AcknowledgeMilestoneCatchUp(pending.Id); }
                catch (Exception error) { log?.Invoke(error); }
                finally { queued = false; }
            });
        }
        catch (Exception error)
        {
            // The presentation never started: release the latch so the next idle frame can retry.
            queued = false;
            log?.Invoke(error);
        }
    }
}
