using System;

// 改动93: a picker format switch the profile refuses - a Standard switch with Wild-only cards still in the deck -
// must not fail silently. The refusal text is pure (so these checks pin it word for word); the production call sites
// are pinned by source guards because NativeFormatLock/NativeUIProbe need the game assemblies and are not compiled here.
internal static class FormatSwitchRefusalChecks
{
    internal static void Run()
    {
        StandardRefusalTextIsExplicit();
        RefusalIsWiredIntoTheKeepPath();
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
