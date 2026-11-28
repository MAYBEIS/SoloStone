using System;
using SabberStoneCore.Enums;

// 改动93: a picker format switch the profile refuses - a Standard switch with Wild-only cards still in the deck -
// must not fail silently. The refusal text is pure (so these checks pin it word for word); the production call sites
// are pinned by source guards because NativeFormatLock/NativeUIProbe need the game assemblies and are not compiled here.
internal static class FormatSwitchRefusalChecks
{
    internal static void Run()
    {
        StandardRefusalTextIsExplicit();
        RefusalIsWiredIntoTheKeepPath();
        WildChannelRefusalIsRecognisedNarrowly();
        RefusalPopupOnlyFiresForTheWildChannel();
        RejectedFormatSwitch_RestoresTheRememberedFormat();
        RejectedFormatSwitch_RollbackTargetsRememberedOrSnapshot();
    }

    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    // 用例A: the Standard refusal says what happened and what the player can do; the Wild direction still answers.
    internal static void StandardRefusalTextIsExplicit()
    {
        string toStandard = NativeUIProjection.FormatSwitchRefusalText(false);
        Check(!string.IsNullOrWhiteSpace(toStandard), "the Standard refusal text must not be empty");
        Check(toStandard.Contains("无法切换", StringComparison.Ordinal),
            "the Standard refusal must say the switch is refused: " + toStandard);
        Check(toStandard.Contains("狂野", StringComparison.Ordinal),
            "the Standard refusal must name the Wild cards it refuses on: " + toStandard);

        string toWild = NativeUIProjection.FormatSwitchRefusalText(true);
        Check(!string.IsNullOrWhiteSpace(toWild), "the Wild refusal text must not be empty");
        Check(CountOf(toWild, "无法切换") == 1, "the Wild refusal must name the refused switch: " + toWild);
        Check(toWild != toStandard, "the two directions must not share one refusal text");
    }

    // 用例B: Keep() asks for the popup only when SetPreferredFormat throws, and the popup reads the projection text.
    internal static void RefusalIsWiredIntoTheKeepPath()
    {
        string root = RepoRoot.Find("plugin/NativeFormatLock.cs");
        Check(root != null, "the repository root must be readable for the format switch guard");
        string lockSource = File.ReadAllText(Path.Combine(root, "plugin", "NativeFormatLock.cs"));
        string probe = File.ReadAllText(Path.Combine(root, "plugin", "NativeUIProbe.cs"));

        string keep = SliceOf(lockSource, "private static void Keep(VisualsFormatType mode)", "// Options.SetInRankedPlayMode");
        Check(keep.Length > 0, "Keep() must be findable for the format switch guard");
        Check(CountOf(lockSource, "ShowFormatSwitchRefusal") == 1,
            "the refusal popup must have exactly one production call site");
        Check(CountOf(keep, "NativeUIProbe.ShowFormatSwitchRefusal(wild)") == 1,
            "Keep() must report the refused format switch with the switched-to Wild flag");
        Check(keep.Contains("profile.SetPreferredFormat(wild)", StringComparison.Ordinal),
            "Keep() must still keep the format through the profile");
        Check(CountOf(keep, "SetPreferredPlayMode(casual)") == 1,
            "Keep() must still keep the play mode through the profile");
        int formatAt = keep.IndexOf("profile.SetPreferredFormat(wild)", StringComparison.Ordinal);
        string afterFormat = formatAt < 0 ? "" : keep.Substring(formatAt);
        Check(afterFormat.Contains("catch", StringComparison.Ordinal),
            "the refusal popup must sit in the catch for the format write, not run on every switch");
        string catchToPopup = SliceOf(afterFormat, "catch", "NativeUIProbe.ShowFormatSwitchRefusal(wild)");
        Check(catchToPopup.Contains("NATIVE_FORMAT format not remembered", StringComparison.Ordinal),
            "the existing warning log must stay beside the popup");
        Check(!catchToPopup.Contains("SetPreferredPlayMode", StringComparison.Ordinal),
            "the format refusal must not be shared with the play-mode failure");

        string popup = SliceOf(probe, "internal static void ShowFormatSwitchRefusal(", "// 改动68: once a marked tile");
        Check(popup.Length > 0, "ShowFormatSwitchRefusal must be findable in the probe");
        Check(CountOf(popup, "NativeUIProjection.FormatSwitchRefusalText(toWild)") == 1,
            "the popup text must come from the one projection helper");
        Check(popup.Contains("无法切换模式", StringComparison.Ordinal),
            "the popup header must say the mode could not be switched");
        Check(popup.Contains("AlertPopup.ResponseDisplay.OK", StringComparison.Ordinal),
            "the refusal popup must offer one OK response");
        Check(popup.Contains("DialogManager.Get()?.ShowPopup(", StringComparison.Ordinal),
            "the refusal must use the existing popup channel");
        Check(popup.Contains("try", StringComparison.Ordinal) && popup.Contains("catch", StringComparison.Ordinal),
            "showing the refusal must not throw into the picker path");
    }

    // 用例C: 改动95/98 - only the Wild channel's own refusal is recognised, and it is recognised through the
    // LocalProfile rethrow chain; anything else (I/O, deck size, a message that merely mentions the phrase) is not.
    internal static void WildChannelRefusalIsRecognisedNarrowly()
    {
        Check(NativeUIProjection.IsWildChannelRefusal(
                new InvalidOperationException(NativeUIProjection.WildChannelRefusalPrefix + " foo")),
            "the Wild channel refusal message must be recognised");
        Check(!NativeUIProjection.IsWildChannelRefusal(new InvalidOperationException("disk I/O error")),
            "an unrelated failure must not be taken for the Wild channel refusal");
        Check(!NativeUIProjection.IsWildChannelRefusal(null),
            "a missing exception must not be taken for the Wild channel refusal");

        // 改动98 A 级：真实的重抛链。LocalProfile 把通道拒绝包成 "Invalid saved local draft."，顶层消息不含前缀，
        // 只有沿 InnerException 找到内层 InvalidOperationException 才算拒绝，否则改动93 的弹窗永远不触发。
        var nested = new InvalidOperationException("Invalid saved local draft.",
            new InvalidOperationException(NativeUIProjection.WildChannelRefusalPrefix + " GVG_058"));
        Check(NativeUIProjection.IsWildChannelRefusal(nested),
            "the wrapped LocalProfile refusal must still open the popup");

        // 反例：包装的 I/O 失败、只把短语写在普通消息里的异常，都不得误弹。
        Check(!NativeUIProjection.IsWildChannelRefusal(new InvalidOperationException("Invalid saved local draft.",
                new InvalidOperationException("disk I/O error"))),
            "a wrapped disk failure must not be taken for the Wild channel refusal");
        Check(!NativeUIProjection.IsWildChannelRefusal(new Exception("my deck name contains outside the Wild channel")),
            "a message that merely mentions the phrase must not open the popup");

        string root = RepoRoot.Find("plugin/LocalShop.cs");
        Check(root != null, "the repository root must be readable for the Wild channel guard");
        string shop = File.ReadAllText(Path.Combine(root, "plugin", "LocalShop.cs"));
        string throwText = "InvalidOperationException(\"" + NativeUIProjection.WildChannelRefusalPrefix + " \" + name)";
        Check(shop.Contains(throwText, StringComparison.Ordinal),
            "the LocalShop refusal must still start with the prefix the popup test reads: " + throwText);
    }

    // 用例D: 改动95 - the catch keeps logging every failure but only the Wild channel refusal reaches the popup.
    internal static void RefusalPopupOnlyFiresForTheWildChannel()
    {
        string root = RepoRoot.Find("plugin/NativeFormatLock.cs");
        Check(root != null, "the repository root must be readable for the narrowed format guard");
        string lockSource = File.ReadAllText(Path.Combine(root, "plugin", "NativeFormatLock.cs"));

        string keep = SliceOf(lockSource, "private static void Keep(VisualsFormatType mode)", "// Options.SetInRankedPlayMode");
        Check(keep.Length > 0, "Keep() must be findable for the narrowed format guard");
        Check(CountOf(keep, "NativeUIProbe.ShowFormatSwitchRefusal(wild)") == 1,
            "Keep() must keep exactly one refusal popup call");
        int formatAt = keep.IndexOf("profile.SetPreferredFormat(wild)", StringComparison.Ordinal);
        string afterFormat = formatAt < 0 ? "" : keep.Substring(formatAt);
        Check(afterFormat.Contains("NATIVE_FORMAT format not remembered", StringComparison.Ordinal),
            "the warning log must stay for every refused format write");
        string guard = "if (NativeUIProjection.IsWildChannelRefusal(error))";
        int guardAt = afterFormat.IndexOf(guard, StringComparison.Ordinal);
        int popupAt = afterFormat.IndexOf("NativeUIProbe.ShowFormatSwitchRefusal(wild)", StringComparison.Ordinal);
        Check(guardAt > 0, "the popup must be guarded by IsWildChannelRefusal(error): " + guard);
        Check(popupAt > guardAt && popupAt - guardAt < 240,
            "ShowFormatSwitchRefusal(wild) must sit in the guarded branch that follows IsWildChannelRefusal");
        Check(CountOf(keep, "IsWildChannelRefusal") == 1,
            "the narrow condition must appear once, for the format write only");
        Check(!SliceOf(keep, "SetPreferredPlayMode(casual)", "profile.SetPreferredFormat(wild)")
                .Contains("IsWildChannelRefusal", StringComparison.Ordinal),
            "the play-mode failure must not be re-gated by the Wild channel condition");
    }

    // 用例E: 改动97 - the native picker applies Options.SetFormatType before Keep() refuses the write, so a rejected
    // switch must restore the remembered format; otherwise the medals, deck header and collection filter stay on the
    // requested format while the save still says Wild (a half switch the popup does not explain).
    internal static void RejectedFormatSwitch_RestoresTheRememberedFormat()
    {
        Check(NativeUIProjection.FormatSwitchNeedsRollback(false, true),
            "a Standard request against a remembered Wild save needs the display rolled back");
        Check(!NativeUIProjection.FormatSwitchNeedsRollback(true, true),
            "a Wild request against a remembered Wild save must not roll the display back");
        Check(NativeUIProjection.FormatSwitchNeedsRollback(true, false),
            "a Wild request against a remembered Standard save needs the display rolled back");

        string root = RepoRoot.Find("plugin/NativeFormatLock.cs");
        Check(root != null, "the repository root must be readable for the rollback guard");
        string lockSource = File.ReadAllText(Path.Combine(root, "plugin", "NativeFormatLock.cs"));

        string keep = SliceOf(lockSource, "private static void Keep(VisualsFormatType mode)", "// Options.SetInRankedPlayMode");
        Check(keep.Length > 0, "Keep() must be findable for the rollback guard");
        Check(CountOf(keep, "RestoreRememberedFormat(wild)") == 1,
            "the format catch must restore the remembered display exactly once");
        int warningAt = keep.IndexOf("NATIVE_FORMAT format not remembered", StringComparison.Ordinal);
        int popupAt = keep.IndexOf("NativeUIProbe.ShowFormatSwitchRefusal(wild)", StringComparison.Ordinal);
        int restoreAt = keep.IndexOf("RestoreRememberedFormat(wild)", StringComparison.Ordinal);
        Check(warningAt > 0, "the existing warning log must stay inside the format catch");
        Check(popupAt > warningAt, "the popup must stay in the format catch after its warning");
        Check(restoreAt > popupAt,
            "the rollback must follow the refusal popup, inside the same catch");
        Check(CountOf(keep, "ShowFormatSwitchRefusal") == 1,
            "the rollback must not add a second popup to Keep()");

        string restore = SliceOf(lockSource, "private static void RestoreRememberedFormat(bool requestedWild)",
            "private static void Keep(VisualsFormatType mode)");
        Check(restore.Length > 0, "RestoreRememberedFormat must be defined above Keep()");
        Check(CountOf(restore, "NativeUIProjection.FormatSwitchNeedsRollback") == 1,
            "the rollback must be gated by the pure rollback rule");
        Check(CountOf(restore, "Options.SetFormatType(target)") == 1,
            "the rollback must write the resolved rollback target to the native format");
        Check(!restore.Contains("ShowFormatSwitchRefusal", StringComparison.Ordinal),
            "the rollback must never raise a second refusal popup");
    }

    // 用例F: 改动99 - when no save is loaded (profile == null) the 改动97 rollback returned without touching the
    // native format, so the picker's already-applied Options.SetFormatType stayed: medals, deck header and the
    // collection filter kept the refused format. The rollback target is a pure rule: the remembered format when a
    // save is loaded, the format captured when the switch started otherwise.
    internal static void RejectedFormatSwitch_RollbackTargetsRememberedOrSnapshot()
    {
        Check(NativeUIProjection.FormatSwitchRollbackTarget(false, true, true, FormatType.FT_STANDARD) == FormatType.FT_WILD,
            "with a save loaded the rollback targets the remembered Wild format, not the refused Standard request");
        Check(NativeUIProjection.FormatSwitchRollbackTarget(true, false, true, FormatType.FT_WILD) == FormatType.FT_STANDARD,
            "with a save loaded the rollback targets the remembered Standard format, not the refused Wild request");
        Check(NativeUIProjection.FormatSwitchRollbackTarget(true, true, true, FormatType.FT_STANDARD) == FormatType.FT_WILD,
            "the snapshot never overrides a loaded save's remembered format");
        Check(NativeUIProjection.FormatSwitchRollbackTarget(false, false, false, FormatType.FT_WILD) == FormatType.FT_WILD,
            "without a save the format captured before the switch is the only truth");
        Check(NativeUIProjection.FormatSwitchRollbackTarget(true, true, false, FormatType.FT_STANDARD) == FormatType.FT_STANDARD,
            "without a save the requested format must not be assumed to be the snapshot");

        string root = RepoRoot.Find("plugin/NativeFormatLock.cs");
        Check(root != null, "the repository root must be readable for the snapshot rollback guard");
        string lockSource = File.ReadAllText(Path.Combine(root, "plugin", "NativeFormatLock.cs"));

        string entry = SliceOf(lockSource, "private static void StandardMode(ref VisualsFormatType __0)",
            "// Strip the \"VFT_\" prefix");
        Check(entry.Length > 0, "StandardMode must be findable for the format snapshot");
        int isolatedAt = entry.IndexOf("NativeUIProbe.IsolatedLaunch", StringComparison.Ordinal);
        int snapshotAt = entry.IndexOf("formatBeforeSwitch = NativeUIProbe.LocalDeckFormat;", StringComparison.Ordinal);
        int remapAt = entry.IndexOf("NativeUIProjection.IsDisabledFormatMode", StringComparison.Ordinal);
        Check(snapshotAt > isolatedAt, "the format snapshot must be taken after the IsolatedLaunch check");
        Check(remapAt > snapshotAt, "the format snapshot must be taken before the disabled-mode remap");
        Check(CountOf(entry, "formatBeforeSwitch = NativeUIProbe.LocalDeckFormat;") == 1,
            "the entry hook must capture the picker's format exactly once");

        string restore = SliceOf(lockSource, "private static void RestoreRememberedFormat(bool requestedWild)",
            "private static void Keep(VisualsFormatType mode)");
        Check(restore.Length > 0, "RestoreRememberedFormat must stay defined above Keep()");
        Check(CountOf(restore, "FormatSwitchRollbackTarget(") == 1,
            "the rollback must pick its target through the pure rule");
        Check(restore.Contains("Options.SetFormatType", StringComparison.Ordinal),
            "the rollback must still write the native format");
        Check(!restore.Contains("if (profile == null) return", StringComparison.Ordinal),
            "a missing save must no longer skip the display rollback");

        string done = SliceOf(lockSource, "private static Exception StandardModeDone(", "// 改动97: a refused format write");
        Check(done.Length > 0, "StandardModeDone must be findable for the snapshot cleanup");
        int keepAt = done.IndexOf("Keep(__0)", StringComparison.Ordinal);
        int clearAt = done.IndexOf("formatBeforeSwitch = null;", StringComparison.Ordinal);
        Check(keepAt > 0, "the finalizer must still run Keep() for a completed picker switch");
        Check(clearAt > keepAt, "the snapshot must be cleared after the Keep branch, so an exception clears it too");
        Check(CountOf(done, "formatBeforeSwitch = null;") == 1, "the snapshot must be cleared exactly once");
    }

    static int CountOf(string source, string token)
    {
        int n = 0, i = 0;
        while ((i = source.IndexOf(token, i, StringComparison.Ordinal)) >= 0) { n++; i += token.Length; }
        return n;
    }

    static string SliceOf(string source, string from, string to)
    {
        int start = source.IndexOf(from, StringComparison.Ordinal);
        int end = start < 0 ? -1 : source.IndexOf(to, start, StringComparison.Ordinal);
        return start < 0 || end < 0 ? "" : source.Substring(start, end - start);
    }
}
