using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using BepInEx.Logging;
using Blizzard.T5.Core.Utils;
using Blizzard.T5.Jobs;
using HarmonyLib;
using Hearthstone.Core;
using Hearthstone.Streaming;
using PegasusShared;
using UnityEngine;
using HiddenCards = Game.PackOpening.HiddenCards;
using EngineCardType = SabberStoneCore.Enums.CardType;
using EngineGameTag = SabberStoneCore.Enums.GameTag;

internal static partial class NativeUIProbe
{
    private const int LegacyTripleUpgradeMetadataTag = 1429;
    private enum NativeAuditScope { All, WeaponOnly, NonWeapon }
    private sealed class NativeAuditMapping
    {
        internal readonly string Name;
        internal readonly GAME_TAG? NativeTag;
        internal readonly EngineGameTag EngineTag;
        internal readonly NativeAuditScope Scope;
        internal readonly bool Fatal;
        internal NativeAuditMapping(string name, GAME_TAG? nativeTag, EngineGameTag engineTag,
            NativeAuditScope scope = NativeAuditScope.All, bool fatal = true)
        { Name = name; NativeTag = nativeTag; EngineTag = engineTag; Scope = scope; Fatal = fatal; }
    }
    private sealed class NativeMetadataMapping
    {
        internal readonly string Name;
        internal readonly GAME_TAG? NativeTag;
        internal readonly int EngineTag;
        internal NativeMetadataMapping(string name, GAME_TAG? nativeTag, int engineTag)
        { Name = name; NativeTag = nativeTag; EngineTag = engineTag; }
    }
#if SOLOSTONE_RELEASE
    private static string Reports = null;
#else
    private static string Reports = @"C:\hs-native-ui-"+@"prototype\reports";
#endif
    private static readonly string[] Heroes = LocalDecks.PlayerHeroes.ToArray();
    private static readonly Dictionary<Type, object> cache = new Dictionary<Type, object>();
    private static readonly Dictionary<long, LocalDeck> decks = new Dictionary<long, LocalDeck>();
    private static readonly Queue<Action> callbacks = new Queue<Action>();
    private static MethodInfo publisher;
    private static ManualLogSource log;
    private static string runId, phase = "WaitingBridge", failure = "", missing = "", baselineHash, selected = "", packStartHash = "", packCommitHash = "";
    private static string transactionFacts = "none", liveGrantProof = "none";
    private static string[] receipt;
    private static bool active, ready, attempted, replayArmed, replayRunning, massBoosterFed, doneAcknowledged, sceneWaiting, auditingOriginal, auditingEffective;
    // The format the published displayable-set list was gated for; a runtime format switch re-gates it.
    private static bool displayableSetsReady;
    private static FormatType displayableSetsFor;
#if STANDARD_PROOF
    private static bool proofAuditPassed;
#endif
    private static int receiptSequence, receiptPacks;
    private static bool massHighlightsFinished, massSummaryDismissed, massPageReady, massRevealAllStarted;
    private static string[] massPageReceipt;
    private static float began, sceneBegan, replayBegan;
    private static PackOpening armedPack;
    private static PackOpeningDirector revealDirector;
    private static object boundButton;
    private static PlayButton pickerPlay;
    private static string pickerPlayBase;
    private static bool? pickerPlayLocked;
    private static string pickerEditorCard;
    private static float pickerEditorDeadline;
    private static Box boundHubBox;
    private static SceneMgr.Mode target;
    private static long lastSelectedId;
    public static bool Active => active;
    internal static bool IsolatedLaunch => runId != null;
    public static bool HideMenu => true;
    private static LocalProfile Profile => LocalLadder.Profile;
    internal static LocalProfile RewardProfile => Profile;
    internal static object RewardAssetLoader => Service("AssetLoader");
    internal static bool RewardRetryContextReady
    {
        get
        {
            bool initialized = SceneMgr.IsInitialized();
            bool stable = active && ready && initialized && !sceneWaiting && !SceneMgr.Get().IsTransitioning();
            return LocalRewardPresentation.CanServiceSettlementRetry(stable, LocalLadder.Screen,
                initialized && SceneMgr.Get().GetMode() == SceneMgr.Mode.GAMEPLAY);
        }
    }
    internal static bool GameplayRewardContextReady
    {
        get
        {
            bool initialized = SceneMgr.IsInitialized();
            bool stable = active && ready && initialized && !sceneWaiting && !SceneMgr.Get().IsTransitioning();
            return LocalRewardPresentation.CanPresentInGameplay(stable, LocalLadder.Screen,
                initialized && SceneMgr.Get().GetMode() == SceneMgr.Mode.GAMEPLAY, ClientBridge.OwnsLocalPostMatch);
        }
    }
    internal static bool RewardContextReady
    {
        get
        {
            bool initialized = SceneMgr.IsInitialized();
            bool stable = active && ready && initialized && !sceneWaiting && !SceneMgr.Get().IsTransitioning()
                && LocalLadder.Screen != "Playing" && LocalLadder.Screen != "Starting";
            return LocalRewardPresentation.CanPresentInScene(stable,
                initialized && SceneMgr.Get().GetMode() == SceneMgr.Mode.HUB);
        }
    }
    internal static bool AchievementToastContextReady
    {
        get
        {
            return AchievementToastHostReady() && Profile.PendingRewardPresentation == null
                && NativeResultsUI.Receipt == null && !NativeResultsUI.BlocksEscape;
        }
    }
    // #57 welcome popup: the HUB is idle (no selector, results, rewards, catch-up, toast, Feats, shop, dialog or menu).
    private static bool WelcomeContextReady() => AchievementToastContextReady && NativeResultsUI.CanStart
        && !NativeAchievementToast.Active && !NativeProfileSelector.BlocksHome && AtHome();
    // #57 welcome scroll: opens after the popup's OK once the HUB scene is stable again.
    private static bool WelcomeScrollHubReady() => RewardContextReady && AtHome();
    internal static bool MatchAchievementToastContextReady(LocalProfile profile, string match) =>
        AchievementToastHostReady(true) && ReferenceEquals(Profile, profile) && !string.IsNullOrEmpty(match)
        && Profile.PendingRewardPresentation?.Id == match && NativeResultsUI.Receipt?.MatchId == match;

    private static bool AchievementToastHostReady(bool matchToast = false)
    {
        bool gameplay = matchToast && GameplayRewardContextReady;
        if ((!RewardContextReady && !gameplay) || Profile == null || Profile.Pending != null || Profile.PackRevealPending
            || replayArmed || replayRunning || armedPack != null || revealDirector != null
            || NativeRewardUI.Active || NativeAchievements.Active || (!gameplay && ClientBridge.OwnsLocalPostMatch)
            || NativeCrafting.PresentationBusy || NativeShop.PresentationBusy || NativeWelcomeUI.ScrollActive)
            return false;
        var bar = BnetBar.Get();
        var box = Box.Get();
        var shop = Shop.Get();
        return bar?.m_socialToastBone != null && bar.m_socialToastBone.activeInHierarchy
            && (gameplay || (box != null && box.IsInStateWithButtons()))
            && UniversalInputManager.Get()?.IsDialogActive() != true
            && DialogManager.Get()?.ShowingDialog() != true
            && PopupDisplayManager.Get()?.IsShowing != true
            && GameMenu.Get()?.GameMenuIsShown() != true
            && OptionsMenu.Get()?.IsShown() != true
            && !(shop != null && shop.IsOpen())
            && !UnityEngine.Object.FindObjectsByType<Notification>(FindObjectsSortMode.None)
                .Any(NotificationBlocksAchievementToast);
    }

    private static bool NotificationBlocksAchievementToast(Notification notification)
    {
        if (notification == null || !notification.gameObject.activeInHierarchy) return false;
        return notification.GetComponentsInChildren<Renderer>()
            .Any(renderer => renderer.enabled && renderer.gameObject.activeInHierarchy && renderer.isVisible);
    }
    public static void Initialize(Harmony harmony, ManualLogSource logger, string launchId, LocalProfile selectedProfile, string reports = null)
    {
        if (!ReferenceEquals(selectedProfile, LocalLadder.Profile))
            throw new InvalidOperationException("Native and ladder profiles differ");
        BindSave(selectedProfile);
        Reports = reports ?? Reports;
        log = logger; runId = launchId;
        NativeShop.Initialize(harmony, logger);
        NativeHiddenEntries.Initialize(harmony, logger);
        NativeHelpUI.Initialize(harmony, logger);
        NativeRematchUI.Initialize(logger);
        NativeDeckPickerGuide.Initialize(logger);
        NativeGuideCards.Install(harmony, Reports);
        NativeDeckRecord.Initialize(logger);
        NativePackFlip.Initialize(logger);
        NativeAchievements.Initialize(harmony, logger);
        Hook(harmony, typeof(Options), "GetBoolImpl", nameof(OnboardingOption), new[] { typeof(Option), typeof(bool).MakeByRefType() });
        Hook(harmony, typeof(TutorialDeathKnightDeckBuilding), "HasSeenTutorial", nameof(DeathKnightTipSeen), new[] { typeof(GameSaveKeySubkeyId) });
        Hook(harmony, typeof(TutorialDeathKnightDeckBuilding), "SetTutorialSeen", nameof(MarkDeathKnightTipSeen), new[] { typeof(GameSaveKeySubkeyId) });
        Hook(harmony, typeof(BnetBarMenuButton), "UpdateHighlight", nameof(HiddenMenuHighlight), Type.EmptyTypes);
        publisher = NativeUIProjection.ResolvePublisher(typeof(NetCache));
        InitializeCosmetics(harmony);
        InitializeDeckLimits(harmony);
        Hook(harmony, typeof(GameUtils), "GetAllCollectibleCardIds", nameof(Pool));
        Hook(harmony, typeof(GameUtils), "GetCardTagValue", nameof(PreviewDbf), new[] { typeof(string), typeof(GAME_TAG) });
        Hook(harmony, typeof(GameUtils), "GetCardTagValue", nameof(PreviewDbfId), new[] { typeof(int), typeof(GAME_TAG) });
        foreach (Type tagType in new[] { typeof(int), typeof(GAME_TAG) })
        {
            var getTag = typeof(EntityBase).GetMethods().Single(m => m.Name == "GetTag" && !m.IsGenericMethod
                && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == tagType);
            harmony.Patch(getTag, prefix: new HarmonyMethod(typeof(NativeUIProbe), tagType == typeof(int) ? nameof(PreviewTagInt) : nameof(PreviewTag)));
        }
        Hook(harmony, typeof(EntityBase), "GetReferencedTag", nameof(PreviewReferencedTag), new[] { typeof(GAME_TAG) });
        Hook(harmony, typeof(EntityDef), "GetReferencedTag", nameof(PreviewReferencedTagInt), new[] { typeof(int) });
        Hook(harmony, typeof(EntityBase), "HasReferencedTag", nameof(PreviewHasReferencedTag), new[] { typeof(GAME_TAG) });
        Hook(harmony, typeof(GameUtils), "IsCardCollectible", nameof(Collectible), new[] { typeof(string) });
#if STANDARD_PROOF
        Hook(harmony, typeof(GameUtils), "IsCardGameplayEventActive", nameof(ProofCardPlayable), new[] { typeof(string) });
#else
        Hook(harmony, typeof(GameUtils), "IsCardGameplayEventActive", nameof(CorePlayable), new[] { typeof(string) });
        Hook(harmony, typeof(GameUtils), "IsCardGameplayEventActive", nameof(CorePlayableDef), new[] { typeof(EntityDef) });
#endif
        Hook(harmony, typeof(CollectionManager), "AddTrialCardCounts", nameof(SkipActive));
        Hook(harmony, typeof(CollectionManager), "AreAllDeckContentsReady", nameof(DecksReady));
        Hook(harmony, typeof(CollectionDeck), "CountCardsByStatus", nameof(LoanerOwnership), new[] { typeof(FormatType?), typeof(bool) });
        Hook(harmony, typeof(CollectionDeck), "get_IsValidForRuleset", nameof(LoanerRuleset));
        Hook(harmony, typeof(NetCache), "NetCacheMakeBatchRequest", nameof(Batch));
        Hook(harmony, typeof(NetCache), "RequestNetCacheObject", nameof(RequestCache));
        Hook(harmony, typeof(NetCache), "NetCacheReload_Internal", nameof(ReloadCache));
        Hook(harmony, typeof(NetCache), "GetTestData", nameof(UsePublishedBoosters), new[] { typeof(Type) });
        Hook(harmony, typeof(Network), "RequestNetCacheObjectList", nameof(BlockTransport));
        Hook(harmony, typeof(Network), "RequestNetCacheObject", nameof(BlockTransport));
        Hook(harmony, typeof(GameUtils), "IsFakePackOpeningEnabled", nameof(FakePack));
        Hook(harmony, typeof(GameUtils), "GetFakePackCount", nameof(FakeCount));
        Hook(harmony, typeof(UnopenedPack), "CanOpenPack", nameof(OpenLocalPack), new[] { typeof(string).MakeByRefType() });
        try
        {
            harmony.Patch(Required(typeof(PackOpening), "OpenBooster", new[] { typeof(UnopenedPack), typeof(int) }),
                prefix: new HarmonyMethod(typeof(NativeUIProbe), nameof(BeforeOpen)),
                postfix: new HarmonyMethod(typeof(NativeUIProbe), nameof(OpenedPackType)),
                transpiler: new HarmonyMethod(typeof(NativeUIProbe), nameof(PackCoroutineCall)));
            Hook(harmony, typeof(PackOpeningDirector), "FinishPackOpen", nameof(BeforeDone));
            Hook(harmony, typeof(PackOpeningDirector), "FinishMassPackOpen", nameof(BeforeMassDone));
            Hook(harmony, typeof(PackOpeningDirector), "MassPackOpeningContinuePressed", nameof(BeforeMassContinue));
            harmony.Patch(MassPageMoveNext(),
                transpiler: new HarmonyMethod(typeof(NativeUIProbe), nameof(MassPageCalls)));
            Hook(harmony, typeof(PackOpeningDirector), "MassPackOpeningRevealAllPressed", nameof(BeforeMassRevealAll));
            Hook(harmony, typeof(PackOpeningDirector), "MassPackOpeningRevealRandomCard", nameof(BeforeMassRevealRandom));
            Hook(harmony, typeof(PackOpeningDirector), "HandleMassPackOpeningSummaryEvent", nameof(BeforeMassSummaryEvent));
            harmony.Patch(Required(typeof(PackOpening), "IsMassPackOpenable"), postfix: new HarmonyMethod(typeof(NativeUIProbe), nameof(MassOpenableOnly)));
            harmony.Patch(Required(typeof(PackOpening), "OnDirectorFinished"),
                prefix: new HarmonyMethod(typeof(NativeUIProbe), nameof(BeforeReplayFinished)),
                postfix: new HarmonyMethod(typeof(NativeUIProbe), nameof(ReplayFinished)));
            VerifyPackHooks(harmony);
        }
        catch (Exception error)
        {
            log.LogError("NATIVE_PACK ERROR critical hook startup check failed: " + error);
            throw;
        }
        Hook(harmony, typeof(PackOpening), "NavigateToBoxAfterDisconnect", nameof(PackDisconnect));
        Hook(harmony, typeof(Box), "OnOpenPacksButtonPressed", nameof(HomePacks), new[] { typeof(UIEvent) });
        // Play, Collection, Store and modes all route through OnButtonPressed: none may act under reward boxes.
        Hook(harmony, typeof(Box), "OnButtonPressed", nameof(HomeButtonGate), new[] { typeof(UIEvent) });
        Hook(harmony, typeof(Box), "OnButtonMouseOver", nameof(HomeModeHover), new[] { typeof(UIEvent) });
        Hook(harmony, typeof(Box), "OnButtonMouseOut", nameof(HomeModeOut), new[] { typeof(UIEvent) });
        Hook(harmony, typeof(BoxScrollButton), "TriggerOver", nameof(HomeScrollHover));
        Hook(harmony, typeof(BoxScrollButton), "TriggerOut", nameof(HomeScrollOut));
        harmony.Patch(Required(typeof(StoreButton), "OnButtonOver", new[] { typeof(UIEvent) }),
            postfix: new HarmonyMethod(typeof(NativeUIProbe), nameof(HomeStoreTooltip)));
        harmony.Patch(Required(typeof(Box), "UpdateUIEvents"),
            postfix: new HarmonyMethod(typeof(NativeUIProbe), nameof(RefreshHomeButtons)));
        Hook(harmony, typeof(Hub), "Start", nameof(LocalHubStart));
        harmony.Patch(Required(typeof(CollectionManagerDisplay), "Exit"),
            transpiler: new HarmonyMethod(typeof(NativeUIProbe), nameof(CollectionExitOnlineCheck)));
        Hook(harmony, typeof(GameSaveDataManager), "Request", nameof(Preferences), new[] { typeof(List<GameSaveKeyId>), typeof(GameSaveDataManager.OnRequestDataResponseDelegate) });
        Hook(harmony, typeof(GameSaveDataManager), "SaveSubkeys", nameof(SavePreferences));
        Hook(harmony, typeof(CollectionManager), "SendCreateDeck", nameof(CreateLocalDraft));
        InitializeCosmeticTrayBinding(harmony);
        Hook(harmony, typeof(CollectionManager), "OnDeckDeletedWhileOffline", nameof(DeleteLocalDraft));
        Hook(harmony, typeof(CollectionDeckTray), "DeleteEditingDeck", nameof(PrepareEditingDeckDelete), new[] { typeof(bool) });
        Hook(harmony, typeof(DeckTrayDeckListContent), "DeleteDeck", nameof(DeleteLocalDraftBeforeNative));
        Hook(harmony, typeof(CollectionDeckBoxVisual), "OnDeleteButtonConfirmationResponse", nameof(ConfirmListDeckDelete));
        Hook(harmony, typeof(DeckOptionsMenu), "OnDeleteButtonConfirmationResponse", nameof(ConfirmEditingDeckDelete));
        Hook(harmony, typeof(CollectionDeckTray), "OnBackOutOfDeckContentsImpl", nameof(PrepareDiscardDeck));
        Hook(harmony, typeof(CollectionDeck), "SendChanges", nameof(SaveLocalDraft));
        harmony.Patch(Required(typeof(DeckTrayReorderableContent), "StopDragToReorder"),
            prefix: new HarmonyMethod(typeof(NativeUIProbe), nameof(ReorderLocalDrafts)),
            finalizer: new HarmonyMethod(typeof(NativeUIProbe), nameof(FinishLocalReorder)));
        foreach (string name in new[] { "AddPendingDeckRename", "AddPendingDeckEdit" })
            Hook(harmony, typeof(CollectionManager), name, nameof(ReadOnly));
        Hook(harmony, typeof(CollectionManagerDisplay), "CreateDeckFromClipboard", nameof(PlanDeckCodeImport));
        Hook(harmony, typeof(CollectionManagerDisplay), "OnDeckCreatedFromClipboard", nameof(ProjectImportedDeck));
        harmony.Patch(Required(typeof(CollectionManagerDisplay), "CreateDeckFromClipboard"),
            postfix: new HarmonyMethod(typeof(NativeUIProbe), nameof(TidyRefusedImport)));
        harmony.Patch(Required(typeof(CollectionManagerDisplay), "Exit"),
            prefix: new HarmonyMethod(typeof(NativeUIProbe), nameof(LeaveCollectionImportState)));
        Hook(harmony, typeof(CollectionInputMgr), "PasteDeckInEditModeFromShareableDeck", nameof(BlockDeckEditPaste));
        Hook(harmony, typeof(ShareableDeck), "ParseDataFromDeckString", nameof(FindPastedDeckCode));
        harmony.Patch(Required(typeof(DeckOptionsMenu), "OnCopyButtonReleased"),
            finalizer: new HarmonyMethod(typeof(NativeUIProbe), nameof(ObserveDeckCopy)));
        harmony.Patch(Required(typeof(DeckTrayDeckListContent), "ShouldDeckBoxesBeLocked"),
            prefix: new HarmonyMethod(typeof(NativeUIProbe), nameof(UnlockLocalDeckBoxSlots)));
        harmony.Patch(Required(typeof(CollectionDeckBoxVisual), "SetDeckID"),
            postfix: new HarmonyMethod(typeof(NativeUIProbe), nameof(LockLoanerBox)));
        harmony.Patch(Required(typeof(CollectionDeckBoxVisual), "OnOver"),
            prefix: new HarmonyMethod(typeof(NativeUIProbe), nameof(ShowLoanerTooltip)));
        Hook(harmony, typeof(CollectionDeckBoxVisual), "ShowDeleteButton", nameof(HideLoanerDeleteButton), new[] { typeof(bool) });
        harmony.Patch(Required(typeof(DeckTrayDeckListContent), "OnDeckBoxVisualOver", new[] { typeof(CollectionDeckBoxVisual) }),
            postfix: new HarmonyMethod(typeof(NativeUIProbe), nameof(ShowStarterDeleteButton)));
        Hook(harmony, typeof(DialogManager), "ShowPopup", nameof(StarterDeleteConfirmText), new[] { typeof(AlertPopup.PopupInfo) });
        Hook(harmony, typeof(DeckOptionsMenu), "ShowConvertButton", nameof(HidePersonalDeckConvert), Type.EmptyTypes);
        Hook(harmony, typeof(CollectionManager), "ShouldShowWildToStandardTutorial", nameof(HidePersonalDeckTutorial), new[] { typeof(bool) });
        Hook(harmony, typeof(DeckHelper), "HasChoicesToOffer", nameof(HidePersonalDeckHelperChoices), new[] { typeof(CollectionDeck) });
        Hook(harmony, typeof(DeckTrayCardListContent), "ShowDeckHelper", nameof(BlockPersonalDeckHelper), new[] { typeof(CollectionDeckSlot), typeof(bool) });
        harmony.Patch(Required(typeof(CollectionDeckTileActor), "UpdateAllComponents", new[] { typeof(bool) }),
            postfix: new HarmonyMethod(typeof(NativeUIProbe), nameof(RestorePersonalDeckGhost)));
        Hook(harmony, typeof(CollectionDeckTray), "CompleteMyDeckButtonPress", nameof(BlockPersonalDeckCompletion), Type.EmptyTypes);
        foreach (string name in new[] { "DeleteDeck", "RenameDeck" }) Hook(harmony, typeof(Network), name, nameof(ReadOnly));
        NativeCrafting.Initialize(harmony, logger, Publish);
        try { NativeArena.Initialize(harmony, logger); }
        catch (Exception error) { NativeArena.Disable("patching failed", error); }
        NativeCollectionStatus.Initialize(harmony, logger);
        foreach (string name in new[] { "DeleteDeck", "RenameDeck" }) Hook(harmony, typeof(OfflineDataCache), name, nameof(ReadOnly));
        NativeRewardUI.Initialize(harmony, logger);
        NativeResultsUI.Initialize(harmony, logger);
        NativeAchievementToast.Initialize(harmony, logger);
        NativeTierRewards.Initialize(logger);
        NativePetMoment.Initialize(harmony, logger);
        NativeWelcomeUI.Initialize(logger);
        NativeFormatLock.Initialize(harmony, logger);
        InitializeRecipePicker(harmony);
    }

    internal static void BindStartupProfile(LocalProfile selectedProfile)
    {
        if (selectedProfile == null || !ReferenceEquals(selectedProfile, LocalLadder.Profile))
            throw new InvalidOperationException("Native and ladder profiles differ");
        if (active || attempted || ready) throw new InvalidOperationException("Native save bootstrap already started.");
        BindSave(selectedProfile);
    }

    internal static void ResetStartupProfile()
    {
        if (active || attempted || ready) return;
        BindSave(null);
    }

    // The crafting ledger and the Arena service act on the bound save: both are set and cleared together, here only.
    private static void BindSave(LocalProfile selectedProfile)
    {
#if STANDARD_PROOF
        CraftingLedgerRegistry.Current = null;
        ArenaServiceRegistry.Current = null;
#else
        CraftingLedgerRegistry.Current = selectedProfile == null ? null : new LocalCraftingLedger(selectedProfile);
        ArenaServiceRegistry.Current = selectedProfile == null ? null : new ArenaService(selectedProfile, () => NpcWorldRuntime.Arena != null);
#endif
    }

    private static MethodInfo Required(Type type, string name, Type[] args = null) =>
        (args == null ? AccessTools.Method(type, name) : AccessTools.Method(type, name, args)) ?? throw new MissingMethodException(type.FullName, name);
    private static void Hook(Harmony harmony, Type type, string name, string prefix, Type[] args = null) =>
        harmony.Patch(Required(type, name, args), prefix: new HarmonyMethod(typeof(NativeUIProbe), prefix));
    // Offline bootstrap keeps BnetBar hidden, deferring its child Awake and highlight initialization.
    private static bool HiddenMenuHighlight(BnetBarMenuButton __instance) =>
        !IsolatedLaunch || __instance.gameObject.activeInHierarchy;
    private static object Field(object obj, string name) => obj == null ? null : AccessTools.Field(obj.GetType(), name)?.GetValue(obj);
    private static string Tsv(string value) => (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    private static object Service(string name)
    {
        if (name == "TrialCardManager") return Blizzard.T5.Services.ServiceManager.Get<TrialCardManager>();
        Type type = GameTypes.ByName(name);
        return type == null ? null : AccessTools.Method(type, "Get", Type.EmptyTypes)?.Invoke(null, null);
    }
    private static void Invoke(object obj, string name, params object[] args) => Required(obj.GetType(), name).Invoke(obj, args);
    private static string Hash()
    {
        return Profile.SavedHash();
    }
    // The 3-second status line re-hashes only after the saved profile changed; proofs (baseline/pack hashes) always use Hash().
    private static readonly SavedHashCache statusHash = new SavedHashCache();
    private static string StatusHash()
    {
        string identity = Profile.SavedFileIdentity(out DateTime written);
        return statusHash.Get(identity, written, DateTime.UtcNow, Hash);
    }
    // Deep scans (FindObjects, renderer visibility, deck rules) are cached between ticks; see StatusRoutine.DeepScanDue.
    private static string[] deepLines;
    private static float deepScanAt;
    private static string deepScanScene;
    private static void State(string value) { phase = value; log.LogInfo("NATIVE_UI " + value); WriteStatus(true); }
    private static void Fail(Exception error)
    {
        if (failure.Length != 0) return;
        failure = error.ToString(); ready = false; sceneWaiting = false;
        // 改动46: a failed probe must not leave a pending editor card behind for the next collection visit.
        pickerEditorCard = null; pickerEditorDeadline = 0;
        log.LogError("NATIVE_UI_BLOCKED " + failure); State("Blocked");
        ScreenCapture.CaptureScreenshot(Path.Combine(Reports, "native-ui-blocked.png"));
    }
    // 改动55: while the picker's missing-copy popup is up, Enter is the acquire answer whatever the mouse last touched,
    // so the projected default focus is the behavior and not just a label. The native dialog keeps its once-only answer
    // and its own Escape; this only presses CONFIRM, so the callback stays the single place that runs the route.
    private static AlertPopup.PopupInfo pickerRefusalInfo;
    // 改动80: the payable row the popup's ACQUIRE answer crafts; Tab moves it on to the next one. It starts empty,
    // so Enter alone still crafts the first payable row exactly as it did before.
    private static string pickerRefusalCraftTarget;
    private static long pickerRefusalDeckId;
    // 改动80-fix: the raw refusal text the popup opened with, so a Tab rewrite decorates it again instead of decorating
    // the body already printed (which printed the missing list once more on every Tab).
    private static string pickerRefusalMessage;
    private static readonly MethodInfo AlertPress = AccessTools.Method(typeof(AlertPopup), "ButtonPress");
    private static void PickerRefusalKeyboard()
    {
        if (pickerRefusalInfo == null) return;
        var popup = Field(DialogManager.Get(), "m_currentDialog") as AlertPopup;
        if (popup == null || !ReferenceEquals(popup.GetInfo(), pickerRefusalInfo)) { pickerRefusalInfo = null; return; }
        if (Input.GetKeyDown(KeyCode.Tab)) { PickerRefusalCraftTargetCycle(); return; }
        if (!Input.GetKeyDown(KeyCode.Return) && !Input.GetKeyDown(KeyCode.KeypadEnter)) return;
        // 改动83: the answer no longer disarms the keyboard first. A craft that leaves gaps behind keeps the popup open,
        // and the callback re-arms it on the next payable row; HidePickerRefusal is the only place that clears it.
        try { AlertPress.Invoke(popup, new object[] { AlertPopup.Response.CONFIRM }); }
        catch (Exception error) { log.LogWarning("NATIVE_PICKER_REFUSAL_KEY " + error.Message); }
    }

    // 改动80: Tab moves the craft target to the next payable row and rewrites the popup body in place, through the
    // same refresh the acquire answer uses - the popup is never closed and reopened.
    private static void PickerRefusalCraftTargetCycle()
    {
        if (pickerRefusalInfo == null) return;
        try {
            var rows = Profile.MissingDeckCards(pickerRefusalDeckId);
            pickerRefusalCraftTarget = NativeUIProjection.PickerRefusalCraftTargetNext(Profile, rows,
                pickerRefusalCraftTarget);
            RefreshPickerRefusal(pickerRefusalInfo,
                NativeUIProjection.PickerRefusalCraftBody(pickerRefusalMessage, rows, Profile, pickerRefusalCraftTarget));
        } catch (Exception error) { log.LogWarning("NATIVE_PICKER_REFUSAL_CYCLE " + error.Message); }
    }

    public static void Update(bool bridgeReady)
    {
        try
        {
            if (Profile == null || !bridgeReady || failure.Length != 0) return;
            int count = callbacks.Count;
            for (int i = 0; i < count; i++) callbacks.Dequeue()();
            if (!active) { active = true; began = Time.realtimeSinceStartup; State("WaitingServices"); }
            if (!attempted)
            {
                var required = new[] { "NetCache", "LoginManager", "Options", "Box", "AssetLoader", "EventTimingManager", "TrialCardManager", "CardBackManager", "CosmeticCoinManager", "GameSaveDataManager" }; // DraftManager is Arena-only: never block startup on it
                missing = string.Join(",", required.Where(name => Service(name) == null));
                if (missing.Length != 0)
                {
                    if (Time.realtimeSinceStartup - began > 30) throw new InvalidOperationException("Missing native services: " + missing);
                    return;
                }
                attempted = true;
                Bootstrap();
            }
            if (!ready) return;
            NativeArena.Update();
            NativeArena.WatchSceneLoad();
            if (AtHome()) NativeHomeUI.UpdateJournal(Box.Get(), message => log.LogInfo(message), NativeHiddenEntries.Active);
            if (sceneWaiting && SplashScreen.Get() == null && !SceneMgr.Get().IsTransitioning() && SceneMgr.Get().GetMode() == target)
            {
                sceneWaiting = false; State("SceneLoaded:" + target);
            }
            if (sceneWaiting && Time.realtimeSinceStartup - sceneBegan > 60)
                throw new TimeoutException("Native scene did not finish: " + target);
            ShowEditorCard();
            ShowMissingCraftingEntry();
            NativeResultsUI.Update();
            NativeAchievementToast.Update();
            NativeAchievements.Update();
            NativeTierRewards.Update();
            NativeWelcomeUI.Update(Profile, WelcomeContextReady, WelcomeScrollHubReady);
            NativeCollectionStatus.Update();
            MarkMissingCollectionCards();
            MarkMissingDeckEditorCards();
            PickerRefusalKeyboard();
            NativeFormatLock.Update();
            NativeHelpUI.Update(AtHome());
            RoutePendingRewardHome();
            RouteFinishedMatchToPicker();
            BindPicker();
            NativeRematchUI.Update(pickerTray);
            NativeDeckPickerGuide.Update(pickerTray);
            NativeDeckRecord.Update(pickerTray);
            NativeRewardUI.Update();
            // Flip All only between the durable commit and the Done acknowledgement of that exact director.
            NativePackFlip.Update(replayRunning && !doneAcknowledged && receiptPacks == 1 ? revealDirector : null);
            RetireStaleDeleteNotice();
            if (replayArmed && !replayRunning && SceneMgr.Get().GetMode() == SceneMgr.Mode.PACKOPENING)
            {
                var pack = UnityEngine.Object.FindFirstObjectByType<PackOpening>();
                if (pack != null && pack != armedPack)
                {
                    var list = Field(pack, "m_fakeBoosterCards") as IList;
                    if (list == null) throw new InvalidOperationException("Pack fake-card list missing");
                    list.Clear();
                    if (Profile.PackRevealPending)
                    {
                        RememberPendingReceipt();
                        foreach (var card in Profile.PendingPacks.SelectMany(pending => pending.Cards)) pack.AddFakeBoosterCard(card.Id, (TAG_PREMIUM)card.Premium);
                    }
                    else { receipt = null; receiptSequence = 0; receiptPacks = 0; }
                    armedPack = pack;
                    State(receipt == null ? "PackArmed:ready for transaction" : "PackArmed:pending receipt ready");
                }
            }
            if (replayRunning && Time.realtimeSinceStartup - replayBegan > 30)
            {
                var director = Field(armedPack, "m_director") as PackOpeningDirector;
                // Mass highlights show five cards at a time; prove the batch was fed as well as the director surviving.
                if (director == null || (!director.IsMassPackOpening()
                    && UnityEngine.Object.FindObjectsByType<PackOpeningCard>(FindObjectsSortMode.None).Length < 5))
                    throw new TimeoutException("Replay director/five native card actors missing");
                if (receiptPacks >= 2 && !massBoosterFed) throw new TimeoutException("Native mass pack receipt was not fed within 30 seconds");
            }
        }
        catch (Exception error) { Fail(error); }
    }

    private static void RoutePendingRewardHome()
    {
        if (!SceneMgr.IsInitialized()) return;
        bool stable = active && ready && !sceneWaiting && !SceneMgr.Get().IsTransitioning();
        if (LocalRewardPresentation.ShouldRouteResultHome(stable,
            Profile?.PendingRewardPresentation != null, LocalLadder.Screen,
            SceneMgr.Get().GetMode() == SceneMgr.Mode.GAMEPLAY, NativeResultsUI.RoutingReleased,
            NativeResultsUI.GameplayPresentation))
            Navigate(SceneMgr.Mode.HUB);
    }

    private static void RouteFinishedMatchToPicker()
    {
        if (!SceneMgr.IsInitialized()) return;
        bool stable = active && ready && !sceneWaiting && !SceneMgr.Get().IsTransitioning() && !NativeRewardUI.Active;
        if (LocalRewardPresentation.ShouldRouteFinishedToPicker(stable, Profile?.PendingRewardPresentation != null,
            Profile?.Pending != null, LocalLadder.Screen, SceneMgr.Get().GetMode() == SceneMgr.Mode.GAMEPLAY))
            Navigate(SceneMgr.Mode.TOURNAMENT);
    }

    // The picker opens on the deck just played, also after a restart (lastSelectedId is session-only).
    internal static void RememberPlayedDeck(string deck)
    {
        long id = NativeUIProjection.PlayedDeckId(deck);
        if (id != 0 && decks.ContainsKey(id)) lastSelectedId = id;
    }

    private static void Bootstrap()
    {
        State("Projecting"); baselineHash = Hash();
        // Restore the format the picker last remembered. LocalDeckFormat reads Options.GetFormatType(), so it cannot
        // seed this value: the profile is the only source at startup.
        // This must run before PublishMedal and the deck header projection below, which both read LocalDeckFormat.
        Options.SetFormatType(Profile.PrefersWild ? FormatType.FT_WILD : FormatType.FT_STANDARD);
        // Native Options reads these dimensions; Unity restores the display separately.
        // Test lanes skip it: the options file is shared with the owner's full-screen lane 0 and a windowed lane must not leave its size there.
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "-hs-native-ui-lane") < 0)
        {
            Options.Get().SetInt(Option.GFX_WIDTH, Screen.width);
            Options.Get().SetInt(Option.GFX_HEIGHT, Screen.height);
        }
        // Native totals span every version; per-version rows go into the collection packet below.
        var own = NativeUIProjection.TotalOwned(Profile);
        decks.Clear();
        foreach (LocalCustomDeck custom in Profile.CustomDecks)
        {
            var localCustom = LocalProfile.LedgerDeck(custom.Name, custom.Hero, custom.Cards, custom.Sideboards, false);
            decks.Add(custom.Id, localCustom);
        }
        if (Profile.PackRevealPending) RememberPendingReceipt();
        // Bootstrap is the only full native deck-list rebuild. Freeze this loaner subset until
        // the next bootstrap; editor callbacks must not add/remove loaners behind native listeners.
        // Native New Deck may fill the reserved slot and then stays hidden until the next bootstrap.
        string testLoanerGroup = null;
#if ENGINE_SOURCE && (!SOLOSTONE_INSTALLER || SOLOSTONE_TEST_HOOKS)
        // A normal save never projects test loaners, whatever the selector file says (owner 2026-10-30).
        if (NativeUIProjection.AllowsTestLoaners(Profile))
            testLoanerGroup = NativeUIProjection.LoadTestLoanerGroup(
                NativeUIProjection.TestLoanerGroupPath, message => log.LogWarning(message));
        else if (System.IO.File.Exists(NativeUIProjection.TestLoanerGroupPath)
            && NativeUIProjection.LoadTestLoanerGroup(NativeUIProjection.TestLoanerGroupPath, message => { }) != "11")
            log.LogWarning("TEST_LOANER_GROUP ignored: test decks need a Sandbox save.");
#endif
        foreach (string key in NativeUIProjection.VisibleLoanerKeys(NativeUIProjection.ProjectedLoanerKeys(decks.Count, testLoanerGroup), Profile.HiddenLoaners))
            decks.Add(NativeUIProjection.DeckId(key), LocalDecks.Get(key));
#if !SOLOSTONE_RELEASE
        AuditCards();
#endif
        // Native packet translation supplies every denylist; local rules add no extra bans.
        var features = new NetCache.NetCacheFeatures {
            ConstructedCardDenylist = new List<int>(), SideboardCardDenylist = new List<int>(),
            StandardCardDenylist = new List<int>(), WildCardDenylist = new List<int>(),
            DuelsCardDenylist = new List<int>(), TavernBrawlCardDenylist = new List<int>(), ArenaCardDenylist = new List<int>(),
            VFXDenylist = new List<string>(), PetSkinsDenylist = new List<int>(), PetEventDenylist = new List<int>(),
            PetSkinsHSEnabled = true,
            // Retail's packet default is on: Arena's header (choose your hero / card) and phase messages. The popups are marked seen (NativeArena).
            EnableArenaPhaseMessages = true, EnableArenaPhaseMessageFTUXTracking = true,
            // Retail inferred 2 (medium confidence, docs/design/pet-xp.md). NativeMatch answers packets 68/67 and enforces the cap.
            MaxPetTreatsAllowedPerGame = NativeMatch.MaxPetTreatsPerGame
        };
        // Standard, Wild and Casual are playable (GameUtils.IsFormatPlayable); Classic and Twist stay visible but disabled.
        // Forge stays on for the native Draft (Arena) screens (#143).
        features.Games.Forge = true; features.Games.Tournament = true; features.Games.Casual = true; features.Games.RankedStandard = true; features.Games.RankedWild = true;
        features.Collection.Manager = true; features.Collection.Crafting = CraftingLedgerRegistry.Current != null;
        // Upgrades consume Normal copies through the same atomic crafting ledger.
        features.EnableUpgradeToGolden = CraftingLedgerRegistry.Current != null;
        features.Collection.DeckReordering = true;
        features.Collection.MultipleFavoriteCardBacks = true;
        features.Collection.CosmeticsRenderingEnabled = false; // Retail default: BG board/finisher render previews only; hero/card-back previews do not use it.
        // Retail mass pack opening (owner 2026-10-29): drag a pack off a stack of 5+ and hold it there to pick packs up in
        // chunks of 5, up to 40 (retail values); one batch commit per opening (BeforeOpen). Hold-Space continuous opening
        // stays off: keyboard-only, and it re-opens packs behind the armed-pack guard.
        features.MassPackOpeningEnabled = true; features.MassPackOpeningPackLimit = LocalProfile.MassPackLimit;
        features.MassPackOpeningGoldenPackLimit = LocalProfile.MassPackLimit; features.MassPackOpeningHooverChunkSize = LocalProfile.MassPackChunk;
        features.MassCatchupPackOpeningEnabled = false; features.ContinuousQuickOpenEnabled = false;
        Publish(features);
        Publish(new NetCache.NetCacheClientOptions()); Publish(new NetCache.NetCacheProfileNotices());
        Publish(new NetCache.NetCacheArcaneDustBalance { Balance = Profile.DustBalance }); Publish(new NetCache.NetCachePlayerRecords());
        Publish(new NetCache.NetCacheProfileProgress { TutorialComplete = true });
        Publish(ProfileHeroLevels());
        if (!CardBackManager.Get().GetCardBackIds().Contains(0)) throw new InvalidOperationException("Native default card back 0 unavailable");
        Publish(CosmeticCardBacks());
        Publish(CosmeticCoins()); Publish(CosmeticFavorites()); Publish(CosmeticPets());
        PublishBoosters();
        PublishMedal();
        var headers = new NetCache.NetCacheDecks();
        var contents = new List<PegasusUtil.DeckContents>();
        foreach (var pair in decks)
        {
            var deck = pair.Value;
            LocalCustomDeck custom = Profile.GetDraft(pair.Key);
            headers.Decks.Add(ExpectedHeader(pair.Key));
            var content = new PegasusUtil.DeckContents { DeckId = pair.Key, Success = true };
            // Saved drafts keep their version per copy; loaners and recipes are Normal.
            var entries = custom != null ? custom.CardEntries : deck.CardIds.Select(id => new LocalDeckCard { Id = id }).ToList();
            foreach (var row in NativeUIProjection.DeckRows(entries)) content.Cards.Add(new DeckCardData {
                Def = new PegasusShared.CardDef { Asset = GameUtils.TranslateCardIdToDbId(row.Id), Premium = row.Premium }, Qty = row.Qty });
            contents.Add(content);
        }
        Publish(headers);
        EnsurePreference(GameSaveKeyId.COLLECTION_MANAGER); EnsurePreference(GameSaveKeyId.PLAYER_FLAGS);
        NativeArena.TryBootstrap();
        SaveLocal(new GameSaveDataManager.SubkeySaveRequest(GameSaveKeyId.PLAYER_FLAGS, GameSaveKeySubkeyId.PLAYER_FLAGS_HAS_UNLOCKED_ARENA, 1L));
        SaveLocal(new GameSaveDataManager.SubkeySaveRequest(GameSaveKeyId.PLAYER_FLAGS, GameSaveKeySubkeyId.PLAYER_FLAGS_UNLOCKED_WILD, 1L));
        SaveLocal(new GameSaveDataManager.SubkeySaveRequest(GameSaveKeyId.PLAYER_FLAGS, GameSaveKeySubkeyId.PLAYER_FLAGS_HAS_SEEN_MASS_PACK_OPENING_TOOLTIP, Profile.SeenMassPackTooltip ? 1L : 0L));
        SaveLocal(new GameSaveDataManager.SubkeySaveRequest(GameSaveKeyId.PLAYER_FLAGS, GameSaveKeySubkeyId.PLAYER_FLAGS_HAS_COMPLETED_APPRENTICE, 1L));
        NativeUIProjection.CasualPlayMode = Profile.PrefersCasual;
        Options.SetInRankedPlayMode(!NativeUIProjection.CasualPlayMode);
        if (CollectionManager.Get() != null) throw new InvalidOperationException("CollectionManager was initialized before probe");
        CollectionManager.Init();
        var packet = CollectionPacket(NativeUIProjection.CollectionStacks(Profile), Profile.SeenCopies);
        Publish(CollectionManager.Get().OnInitialCollectionReceived(packet));
        if (!CollectionManager.Get().IsFullyLoaded()) Invoke(CollectionManager.Get(), "OnAchievesLoaded");
        if (!CollectionManager.Get().IsFullyLoaded()) throw new InvalidOperationException("Collection real ready callbacks did not complete");
        AddSupportedDisplayableSets(CollectionManager.Get(), own);
        CollectionManager.Get().OnInitialClientStateDeckContents(headers, contents);
        foreach (var pair in decks)
        {
            var native = CollectionManager.Get().GetDeck(pair.Key);
            if (native == null) throw new InvalidOperationException("Missing projected deck " + pair.Key);
            if (Profile.GetDraft(pair.Key) == null) native.TemplateSource = Assets.DeckTemplate.SourceType.NONE;
            ProjectCraftingRecipe(native, CollectionManager.Get().GetBaseDeck(pair.Key), CraftingRecipe(pair.Key));
            ValidateNative(native);
        }
        foreach (string id in NativeUIProjection.Supported)
        {
            int expected = own.TryGetValue(id, out int n) ? n : 0;
            if (CollectionManager.Get().GetTotalOwnedCount(id) != expected) throw new InvalidOperationException("Native ownership mismatch: " + id);
        }
        // The initial collection packet grants premium copies only for the sets the client treats as displayable; an
        // all-cosmetics profile's older-set goldens therefore arrive here owned but absent natively. Grant the difference
        // through the client's own add-only reward path, the same reconciliation packs and settlement use, then assert.
        AddNativePremiumGrants();
        // Crafting synchronizes per version: totals alone would hide a Normal/premium swap.
        foreach (var stack in Profile.OwnedCards.Where(card => card.Premium > 0))
            if (CollectionManager.Get().GetOwnedCount(stack.Id, (TAG_PREMIUM)stack.Premium) != Profile.OwnedCount(stack.Id, stack.Premium))
                throw new InvalidOperationException("Native premium ownership mismatch: " + stack.Id + "/" + stack.Premium);
        Tournament.Init();
        if (Hash() != baselineHash) throw new InvalidOperationException("Profile changed during projection");
        ready = true; State("Ready:reward startup intentionally omitted; local deck editor enabled");
        Navigate(SceneMgr.Mode.HUB);
    }

    private static bool PreviewStatsContext
    {
        get
        {
            if (auditingEffective && !auditingOriginal) return true;
            if (!active || auditingOriginal || !SceneMgr.IsInitialized() || LocalLadder.Screen == "Starting" || LocalLadder.Screen == "Playing") return false;
            var mode = SceneMgr.Get().GetMode();
            return mode == SceneMgr.Mode.LOGIN || mode == SceneMgr.Mode.COLLECTIONMANAGER
                || mode == SceneMgr.Mode.PACKOPENING || mode == SceneMgr.Mode.TOURNAMENT || mode == SceneMgr.Mode.DRAFT;
        }
    }
    internal static bool PreviewDefinitionContext
    {
        get
        {
            if (auditingEffective && !auditingOriginal) return true;
            if (!active || auditingOriginal || !SceneMgr.IsInitialized()) return false;
            return NativeUIProjection.DefinitionContext(true, false, true, PreviewStatsContext, LocalLadder.Screen);
        }
    }
#if !STANDARD_PROOF
    private static bool CorePlayable(string __0, ref bool __result)
    {
        if (!NativeUIProjection.ForcesCorePlayability(active, __0)
            && !NativeUIProjection.ForcesTestPlayability(active, __0, LocalDeckFormat == FormatType.FT_WILD,
                () => CollectionManager.Get()?.GetEditedDeck()?.GetCardsWithCardID())
            && !NativeUIProjection.ForcesHeroPlayability(active, __0)) return true;
        __result = true; return false;
    }
    private static bool CorePlayableDef(EntityDef __0, ref bool __result) => CorePlayable(__0?.GetCardId(), ref __result);
#endif
#if STANDARD_PROOF
    private static bool ProofCardPlayable(string __0, ref bool __result)
    {
        // Offline event timing is unavailable; only the fully audited frozen pair may bypass it.
        if (!StandardProofNative.AllowNativePlayability(active, IsolatedLaunch, auditingOriginal,
            proofAuditPassed, failure.Length != 0, __0)) return true;
        __result = true; return false;
    }
#endif
    private static bool PreviewDbf(string __0, GAME_TAG __1, ref int __result)
    {
#if STANDARD_PROOF
        if (NativeUIProjection.UseOriginalProofDefinition(__0)) return true;
#endif
        if (!NativeUIProjection.TryGetDbfTag(PreviewStatsContext, __0, (int)__1, out int value)) return true;
        __result = value; return false;
    }
    private static bool PreviewDbfId(int __0, GAME_TAG __1, ref int __result)
    {
        if (!PreviewStatsContext) return true;
        return PreviewDbf(GameUtils.TranslateDbIdToCardId(__0), __1, ref __result);
    }
    private static bool PreviewReferencedTag(EntityBase __instance, GAME_TAG __0, ref int __result)
        => PreviewReferencedTagInt(__instance, (int)__0, ref __result);
    private static bool PreviewReferencedTagInt(EntityBase __instance, int __0, ref int __result)
    {
        if (!PreviewDefinitionContext || !(__instance is EntityDef definition) || !IsCanonicalDefinition(definition)
            || !NativeUIProjection.TryGetReferencedTag(true, definition.GetCardId(), __0, out int value)) return true;
        __result = value; return false;
    }
    private static bool PreviewHasReferencedTag(EntityBase __instance, GAME_TAG __0, ref bool __result)
    {
        int value = 0;
        if (PreviewReferencedTagInt(__instance, (int)__0, ref value)) return true;
        __result = value != 0; return false;
    }
    private static bool PreviewTag(EntityBase __instance, GAME_TAG __0, ref int __result) => PreviewTagInt(__instance, (int)__0, ref __result);
    private static bool PreviewTagInt(EntityBase __instance, int __0, ref int __result)
    {
#if STANDARD_PROOF
        if (__instance is EntityDef proofDefinition && NativeUIProjection.UseOriginalProofDefinition(proofDefinition.GetCardId())) return true;
#endif
        // Printed preview definitions only; live gameplay Entity tags always retain native behavior.
        if (!PreviewDefinitionContext || !(__instance is EntityDef definition) || !IsCanonicalDefinition(definition)
            || !NativeUIProjection.TryGetDefinitionTag(true, true, true, definition.GetCardId(), __0, out int value)) return true;
        __result = value; return false;
    }
    private static bool IsCanonicalDefinition(EntityDef definition)
    {
        string id = definition?.GetCardId();
        if (!NativeUIProjection.SupportsPreview(id)) return false;
        var loader = DefLoader.Get();
        return loader != null && loader.HasLoadedEntityDefs()
            && ReferenceEquals(definition, loader.GetEntityDef(id));
    }

#if SOLOSTONE_RELEASE
    internal static void AuditBeforeSave()
    {
        auditingEffective = true;
        try { AuditCards(); }
        finally { auditingEffective = false; }
    }
#endif
    private static void AuditCards()
    {
#if STANDARD_PROOF
        proofAuditPassed = false;
        var proofAudit = new List<string> { "#snapshot="+StandardProofNative.Snapshot+" runId="+runId+" matchId="+LocalLadder.MatchId+" utc="+DateTime.UtcNow.ToString("o") };
        auditingOriginal = true;
        try
        {
#if MODERN_MECHANICS
            string originalAssemblySha256;
            using (var stream = File.OpenRead(typeof(EntityDef).Assembly.Location))
            using (var hash = System.Security.Cryptography.SHA256.Create())
                originalAssemblySha256 = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
#endif
            StandardProofNative.AuditDefinitions(id => {
                int dbid = GameUtils.TranslateCardIdToDbId(id);
                if (dbid == 0 || GameUtils.TranslateDbIdToCardId(dbid) != id || GameDbf.Card.GetRecord(dbid) == null
                    || DefLoader.Get().GetEntityDef(id) == null)
                    throw new InvalidOperationException("Proof native definition identity missing: " + id);
                return dbid;
            }, id => (int)DefLoader.Get().GetEntityDef(id).GetCardSet(), dbid => {
                var manager = EventTimingManager.Get();
                return GameUtils.GetCardSetTimingsForCard(dbid).Select(timing => new StandardProofNative.CardSetTiming {
                    RowId=timing.ID, CardId=timing.CardId, CardSetId=timing.CardSetId, EventType=(int)timing.EventTimingEvent,
                    NativeSetExists=GameDbf.CardSet.GetRecord(timing.CardSetId) != null,
                    EventsReceived=manager == null ? (bool?)null : manager.HasReceivedEventTimingsFromServer,
                    EventKnown=manager == null ? (bool?)null : manager.AllKnownEvents.Contains(timing.EventTimingEvent),
                    EventActive=manager == null ? (bool?)null : manager.IsEventActive(timing.EventTimingEvent)
                }).ToArray();
            }, (id, tag) => DefLoader.Get().GetEntityDef(id).GetTag((GAME_TAG)tag),
                (id, tag) => DefLoader.Get().GetEntityDef(id).GetReferencedTag((GAME_TAG)tag), proofAudit.Add
#if MODERN_MECHANICS
                , originalAssemblySha256, id => {
                    var definition = DefLoader.Get().GetEntityDef(id);
                    if (!GameUtils.TryGetCardTagRecords(id,out var tags) || tags == null || tags.Any(tag => tag == null))
                        throw new InvalidOperationException("Unreadable original Dormant DBF diagnostics: "+id);
                    var raw = tags.Where(tag => tag.TagId == 1518).Select(tag => "cardId="+tag.CardId+",tagId="+tag.TagId+",value="+tag.TagValue
                        +",reference="+tag.IsReferenceTag+",powerKeyword="+tag.IsPowerKeywordTag).ToArray();
                    return "directPresent="+definition.GetTags().GetMap().ContainsKey(1518)
                        +";referenced1518="+definition.GetReferencedTag((GAME_TAG)1518)
                        +";dbf1518Rows="+(raw.Length == 0 ? "none" : string.Join("|",raw));
                }
#endif
                );
        }
        finally
        {
            auditingOriginal = false;
            File.WriteAllLines(Path.Combine(Reports, "standard-proof-original-definition-audit.tsv"), proofAudit);
        }
#endif
        File.WriteAllLines(Path.Combine(Reports, "card-catalog-policy.txt"), new[] {
            "catalog.count=" + LocalCardCatalog.Current.Count,
            "catalog.sha256=" + LocalCardCatalog.CurrentCatalogHash,
            "pool.version=" + LocalCardCatalog.CurrentPoolVersion,
            "pool.count=" + LocalCardCatalog.PackPool(LocalCardCatalog.CurrentPoolVersion).Count,
            "pool.sha256=" + LocalCardCatalog.CurrentPoolHash,
            "research.manifest.sha256=" + LocalCardCatalog.ResearchManifestHash,
            "supplemental.sha256=" + LocalCardCatalog.SupplementalGeneratedHash,
            "admitted=" + string.Join(",", LocalCardCatalog.Current.Where(card => LocalCardCatalog.LegacyV4.All(old => old.Id != card.Id)).Select(card => card.Id)),
            "quarantined=" + string.Join(";", LocalCardCatalog.QuarantinedIds.Select(id => id + "=" + LocalCardCatalog.QuarantineReasons[id]))
        });
        var audit = new List<string> { "id\tdbid\tcollectible\toriginalCost\toriginalAttack\toriginalHealth\toriginalDefCost\toriginalDefAttack\toriginalDefHealth\teffectiveCost\teffectiveAttack\teffectiveHealth\teffectiveDefCost\teffectiveDefAttack\teffectiveDefHealth\tengineCost\tengineAttack\tengineHealthRaw\tengineDurability\texpectedPrintedHealth\tengineName\tnativeRawName\tnativeEffectiveName" };
        var tagAudit = new List<string> { "id\tsemantic\tnativeTag\tengineTag\tscope\toriginalGameUtils\teffectiveGameUtils\toriginalEntityDef\teffectiveEntityDef\tengineDirect\tengineDbfExpected\tfatalDbfMismatch\tfatalDefinitionMismatch" };
        var referencedAudit = new List<string> { "id\tsemantic\tnativeTag\tengineTag\toriginalEntityDef\teffectiveEntityDef\tengineReferenced\tfatalMismatch" };
        var metadataAudit = new List<string> { "id\tsemantic\tnativeTag\tengineTagId\toriginalEntityDef\teffectiveEntityDef\tengine\tmismatch\tdecision" };
        var mismatches = new List<string>();
        var drift = new NativeCardDrift();
        Action<string, string, int, int> noteDrift = drift.Add;
        int skipped = 0;
        var poolIds = new HashSet<string>(LocalCardCatalog.ActivePoolIds(), StringComparer.Ordinal);
        bool auditCompleted = false;
        var auditedIds = NativeUIProjection.Supported.Concat(LocalDecks.TestStandardCardIds).Concat(LocalCardCatalog.SupplementalGeneratedIds)
            .Concat(LocalCardCatalog.LegacyGeneratedPublicIds).Concat(Heroes)
            .Distinct(StringComparer.Ordinal).OrderBy(id => id).ToArray();
        var directMappings = NativeAuditMappings();
        var referencedMappings = NativeReferencedMappings();
        var metadataMappings = NativeMetadataMappings();
        if (!directMappings.Select(mapping => mapping.Name).SequenceEqual(LocalCardCatalog.NativeAuditTags)
            || !referencedMappings.Select(mapping => mapping.Name).SequenceEqual(LocalCardCatalog.NativeAuditReferencedTags)
            || !metadataMappings.Select(mapping => mapping.Name).SequenceEqual(LocalCardCatalog.NativeAuditMetadataTags))
            throw new InvalidOperationException("Native card audit mapping policy drift.");
        try
        {
            foreach (string id in auditedIds)
            {
#if SOLOSTONE_RELEASE
                if (GameDbf.GetIndex().GetCardRecord(id) == null)
                {
                    if (poolIds.Contains(id)) mismatches.Add(id + ":missing");
                    else skipped++;
                    continue;
                }
#endif
                int dbid = GameUtils.TranslateCardIdToDbId(id);
                var definition = DefLoader.Get().GetEntityDef(id);
                if (dbid == 0 || GameUtils.TranslateDbIdToCardId(dbid) != id || GameDbf.Card.GetRecord(dbid) == null || definition == null)
                    throw new InvalidOperationException("Native DBID/EntityDef missing: " + id);
                var card = SabberStoneCore.Model.Cards.FromId(id);
                int[] original, originalDef;
                auditingOriginal = true;
                try
                {
                    original = new[] { GameUtils.GetCardTagValue(id, GAME_TAG.COST), GameUtils.GetCardTagValue(id, GAME_TAG.ATK), GameUtils.GetCardTagValue(id, GAME_TAG.HEALTH) };
                    originalDef = new[] { definition.GetCost(), definition.GetATK(), definition.GetHealth() };
                }
                finally { auditingOriginal = false; }
                int[] effective = { GameUtils.GetCardTagValue(id, GAME_TAG.COST), GameUtils.GetCardTagValue(id, GAME_TAG.ATK), GameUtils.GetCardTagValue(id, GAME_TAG.HEALTH) };
                int[] effectiveDef = { definition.GetCost(), definition.GetATK(), definition.GetHealth() };
                int durability = card[EngineGameTag.DURABILITY];
                int expectedHealth = card.Type == EngineCardType.WEAPON ? durability : card.Health;
                int[] expected = { card.Cost, card.ATK, expectedHealth };
                if (!Heroes.Contains(id))
                    for (int i = 0; i < expected.Length; i++) noteDrift(id, new[] { "COST", "ATK", "HEALTH" }[i], original[i], expected[i]);
                audit.Add(id + "\t" + dbid + "\t" + GameUtils.GetCardTagValue(id, GAME_TAG.COLLECTIBLE) + "\t"
                    + string.Join("\t", original.Concat(originalDef).Concat(effective).Concat(effectiveDef)) + "\t"
                    + string.Join("\t", card.Cost, card.ATK, card.Health, durability, expectedHealth) + "\t"
                    + Tsv(card.Name) + "\t" + Tsv(CardTextBuilder.GetRawCardName(definition))
                    + "\t" + Tsv(CardTextBuilder.GetDefaultCardName(definition)));
                if (!Heroes.Contains(id) && (!effective.SequenceEqual(expected) || !effectiveDef.SequenceEqual(expected))) mismatches.Add(id);
                foreach (var mapping in directMappings)
                {
                    if ((mapping.Scope == NativeAuditScope.WeaponOnly && card.Type != EngineCardType.WEAPON)
                        || (mapping.Scope == NativeAuditScope.NonWeapon && card.Type == EngineCardType.WEAPON)) continue;
                    int expectedDirect = card[mapping.EngineTag];
                    if (!mapping.NativeTag.HasValue)
                    {
                        tagAudit.Add(id + "\t" + mapping.Name + "\tunavailable\t" + mapping.EngineTag + "\t" + mapping.Scope
                            + "\tunavailable\tunavailable\tunavailable\tunavailable\t" + expectedDirect + "\t"
                            + expectedDirect + "\tFalse\tFalse");
                        continue;
                    }
                    GAME_TAG nativeTag = mapping.NativeTag.Value;
                    int originalTag, originalDefinitionTag;
                    auditingOriginal = true;
                    try
                    {
                        originalTag = GameUtils.GetCardTagValue(id, nativeTag);
                        originalDefinitionTag = definition.GetTag(nativeTag);
                    }
                    finally { auditingOriginal = false; }
                    int effectiveTag = GameUtils.GetCardTagValue(id, nativeTag);
                    int effectiveDefinitionTag = definition.GetTag(nativeTag);
                    int expectedDbf = expectedDirect;
                    if (!Heroes.Contains(id) && NativeUIProjection.TryGetDbfTag(true, id, (int)nativeTag, out int projectedDbf))
                        expectedDbf = projectedDbf;
                    if (!Heroes.Contains(id)) noteDrift(id, mapping.Name, originalDefinitionTag, expectedDirect);
                    bool dbfMismatch = effectiveTag != expectedDbf;
                    bool definitionMismatch = effectiveDefinitionTag != expectedDirect;
                    tagAudit.Add(id + "\t" + mapping.Name + "\t" + nativeTag + "\t" + mapping.EngineTag + "\t" + mapping.Scope
                        + "\t" + originalTag + "\t" + effectiveTag + "\t"
                        + originalDefinitionTag + "\t" + effectiveDefinitionTag + "\t" + expectedDirect + "\t" + expectedDbf
                        + "\t" + (mapping.Fatal && dbfMismatch) + "\t" + (mapping.Fatal && definitionMismatch));
                    if (!Heroes.Contains(id) && mapping.Fatal && (dbfMismatch || definitionMismatch))
                        mismatches.Add(id + ":" + mapping.Name);
                }
                foreach (var mapping in referencedMappings)
                {
                    int originalReferenced;
                    auditingOriginal = true;
                    try { originalReferenced = definition.GetReferencedTag(mapping.NativeTag.Value); }
                    finally { auditingOriginal = false; }
                    int effectiveReferenced = definition.GetReferencedTag(mapping.NativeTag.Value);
                    int expectedReferenced = card.RefTags.TryGetValue(mapping.EngineTag, out int referencedValue) ? referencedValue : 0;
                    if (!Heroes.Contains(id)) noteDrift(id, "referenced:" + mapping.Name, originalReferenced, expectedReferenced);
                    bool mismatch = effectiveReferenced != expectedReferenced;
                    referencedAudit.Add(id + "\t" + mapping.Name + "\t" + mapping.NativeTag.Value + "\t" + mapping.EngineTag
                        + "\t" + originalReferenced + "\t" + effectiveReferenced
                        + "\t" + expectedReferenced + "\t" + mismatch);
                    if (!Heroes.Contains(id) && mismatch) mismatches.Add(id + ":referenced:" + mapping.Name);
                }
                foreach (var mapping in metadataMappings)
                {
                    string originalMetadata = "unavailable", effectiveMetadata = "unavailable";
                    if (mapping.NativeTag.HasValue)
                    {
                        auditingOriginal = true;
                        try { originalMetadata = definition.GetTag(mapping.NativeTag.Value).ToString(); }
                        finally { auditingOriginal = false; }
                        effectiveMetadata = definition.GetTag(mapping.NativeTag.Value).ToString();
                    }
                    int expectedMetadata = card.Tags.FirstOrDefault(pair => (int)pair.Key == mapping.EngineTag).Value;
                    if (!Heroes.Contains(id) && mapping.NativeTag.HasValue && int.TryParse(originalMetadata, out int originalMetadataValue))
                        noteDrift(id, "metadata:" + mapping.Name, originalMetadataValue, expectedMetadata);
                    bool mismatch = mapping.NativeTag.HasValue && effectiveMetadata != expectedMetadata.ToString();
                    metadataAudit.Add(id + "\t" + mapping.Name + "\t" + (mapping.NativeTag.HasValue ? mapping.NativeTag.Value.ToString() : "unavailable")
                        + "\t" + mapping.EngineTag + "\t" + originalMetadata + "\t" + effectiveMetadata + "\t"
                        + expectedMetadata + "\t" + mismatch + "\t" + NativeMetadataDecision(mapping.Name));
                }
            }
            audit.Add("# skipped=" + skipped);
            auditCompleted = true;
        }
        finally
        {
            try
            {
                File.WriteAllLines(Path.Combine(Reports, "native-card-audit.tsv"), audit);
                File.WriteAllLines(Path.Combine(Reports, "native-card-tag-audit.tsv"), tagAudit);
                File.WriteAllLines(Path.Combine(Reports, "native-card-referenced-tag-audit.tsv"), referencedAudit);
                File.WriteAllLines(Path.Combine(Reports, "native-card-metadata-audit.tsv"), metadataAudit);
            }
            catch when (!auditCompleted || mismatches.Count != 0) { }
            drift.Write(Path.Combine(Reports, "native-card-drift.tsv"));
            log.LogInfo("NATIVE_CARD_DRIFT cards=" + drift.Cards + " fields=" + drift.Fields);
            log.LogInfo("NATIVE_CARD_AUDIT skipped=" + skipped);
        }
        if (mismatches.Count != 0) throw new NativeCardMismatchException("Effective native card tag mismatch: " + string.Join(",", mismatches.Take(20)));
#if STANDARD_PROOF
        proofAuditPassed = true;
#endif
    }

    private static NativeAuditMapping[] NativeAuditMappings() => new[] {
        new NativeAuditMapping("COLLECTIBLE", GAME_TAG.COLLECTIBLE, EngineGameTag.COLLECTIBLE),
        new NativeAuditMapping("CARD_SET", GAME_TAG.CARD_SET, EngineGameTag.CARD_SET, fatal: false),
        new NativeAuditMapping("CLASS", GAME_TAG.CLASS, EngineGameTag.CLASS),
        new NativeAuditMapping("CARDTYPE", GAME_TAG.CARDTYPE, EngineGameTag.CARDTYPE),
        new NativeAuditMapping("RARITY", GAME_TAG.RARITY, EngineGameTag.RARITY),
        new NativeAuditMapping("CARDRACE", GAME_TAG.CARDRACE, EngineGameTag.CARDRACE),
        new NativeAuditMapping("ELITE", GAME_TAG.ELITE, EngineGameTag.ELITE),
        new NativeAuditMapping("FACTION", GAME_TAG.FACTION, EngineGameTag.FACTION, fatal: false),
        new NativeAuditMapping("COST", GAME_TAG.COST, EngineGameTag.COST),
        new NativeAuditMapping("ATK", GAME_TAG.ATK, EngineGameTag.ATK),
        new NativeAuditMapping("HEALTH", GAME_TAG.HEALTH, EngineGameTag.HEALTH, NativeAuditScope.NonWeapon),
        new NativeAuditMapping("DAMAGE", GAME_TAG.DAMAGE, EngineGameTag.DAMAGE, NativeAuditScope.NonWeapon),
        new NativeAuditMapping("DURABILITY", GAME_TAG.HEALTH, EngineGameTag.DURABILITY, NativeAuditScope.WeaponOnly),
        new NativeAuditMapping("SPELLPOWER", GAME_TAG.SPELLPOWER, EngineGameTag.SPELLPOWER),
        new NativeAuditMapping("AFFECTED_BY_SPELL_POWER", GAME_TAG.AFFECTED_BY_SPELL_POWER, EngineGameTag.AFFECTED_BY_SPELL_POWER),
        new NativeAuditMapping("BATTLECRY", GAME_TAG.BATTLECRY, EngineGameTag.BATTLECRY),
        new NativeAuditMapping("DEATHRATTLE", GAME_TAG.DEATHRATTLE, EngineGameTag.DEATHRATTLE),
        new NativeAuditMapping("SECRET", GAME_TAG.SECRET, EngineGameTag.SECRET),
        new NativeAuditMapping("TAUNT", GAME_TAG.TAUNT, EngineGameTag.TAUNT),
        new NativeAuditMapping("CHARGE", GAME_TAG.CHARGE, EngineGameTag.CHARGE),
        new NativeAuditMapping("RUSH", GAME_TAG.RUSH, EngineGameTag.RUSH),
        new NativeAuditMapping("DIVINE_SHIELD", GAME_TAG.DIVINE_SHIELD, EngineGameTag.DIVINE_SHIELD),
        new NativeAuditMapping("STEALTH", GAME_TAG.STEALTH, EngineGameTag.STEALTH),
        new NativeAuditMapping("WINDFURY", GAME_TAG.WINDFURY, EngineGameTag.WINDFURY),
        new NativeAuditMapping("POISONOUS", GAME_TAG.POISONOUS, EngineGameTag.POISONOUS),
        new NativeAuditMapping("FREEZE", GAME_TAG.FREEZE, EngineGameTag.FREEZE),
        new NativeAuditMapping("CANT_ATTACK", GAME_TAG.CANT_ATTACK, EngineGameTag.CANT_ATTACK),
        new NativeAuditMapping("CANT_BE_TARGETED_BY_SPELLS", GAME_TAG.CANT_BE_TARGETED_BY_SPELLS, EngineGameTag.CANT_BE_TARGETED_BY_SPELLS),
        new NativeAuditMapping("CANT_BE_TARGETED_BY_HERO_POWERS", GAME_TAG.CANT_BE_TARGETED_BY_HERO_POWERS, EngineGameTag.CANT_BE_TARGETED_BY_HERO_POWERS),
        new NativeAuditMapping("AURA", GAME_TAG.AURA, EngineGameTag.AURA),
        new NativeAuditMapping("ADJACENT_BUFF", GAME_TAG.ADJACENT_BUFF, EngineGameTag.ADJACENT_BUFF),
        new NativeAuditMapping("ENRAGED", GAME_TAG.ENRAGED, EngineGameTag.ENRAGED),
        new NativeAuditMapping("SILENCE", GAME_TAG.SILENCE, EngineGameTag.SILENCE),
        new NativeAuditMapping("DISCARD_CARDS", null, EngineGameTag.DISCARD_CARDS, fatal: false),
        new NativeAuditMapping("COST_BLOOD", GAME_TAG.COST_BLOOD, (EngineGameTag)2196),
        new NativeAuditMapping("COST_FROST", GAME_TAG.COST_FROST, (EngineGameTag)2197),
        new NativeAuditMapping("COST_UNHOLY", GAME_TAG.COST_UNHOLY, (EngineGameTag)2198),
        new NativeAuditMapping("CORPSE_SPENDER", GAME_TAG.CORPSE_SPENDER, (EngineGameTag)4058)
    };

    private static NativeAuditMapping[] NativeReferencedMappings() => new[] {
        new NativeAuditMapping("CHARGE", GAME_TAG.CHARGE, EngineGameTag.CHARGE),
        new NativeAuditMapping("COUNTER", GAME_TAG.COUNTER, EngineGameTag.COUNTER),
        new NativeAuditMapping("DIVINE_SHIELD", GAME_TAG.DIVINE_SHIELD, EngineGameTag.DIVINE_SHIELD),
        new NativeAuditMapping("FREEZE", GAME_TAG.FREEZE, EngineGameTag.FREEZE),
        new NativeAuditMapping("SECRET", GAME_TAG.SECRET, EngineGameTag.SECRET),
        new NativeAuditMapping("SILENCE", GAME_TAG.SILENCE, EngineGameTag.SILENCE),
        new NativeAuditMapping("SPELLPOWER", GAME_TAG.SPELLPOWER, EngineGameTag.SPELLPOWER),
        new NativeAuditMapping("TAUNT", GAME_TAG.TAUNT, EngineGameTag.TAUNT),
        new NativeAuditMapping("WINDFURY", GAME_TAG.WINDFURY, EngineGameTag.WINDFURY)
    };

    private static NativeMetadataMapping[] NativeMetadataMappings() => new[] {
        new NativeMetadataMapping("CARD_SET", GAME_TAG.CARD_SET, (int)EngineGameTag.CARD_SET),
        new NativeMetadataMapping("FACTION", GAME_TAG.FACTION, (int)EngineGameTag.FACTION),
        new NativeMetadataMapping("AttackVisualType", null, (int)EngineGameTag.AttackVisualType),
        new NativeMetadataMapping("TRIGGER_VISUAL", GAME_TAG.TRIGGER_VISUAL, (int)EngineGameTag.TRIGGER_VISUAL),
        new NativeMetadataMapping("DevState", null, (int)EngineGameTag.DevState),
        new NativeMetadataMapping("TECH_LEVEL", GAME_TAG.TECH_LEVEL, (int)EngineGameTag.TECH_LEVEL),
        new NativeMetadataMapping("IS_BACON_POOL_MINION", GAME_TAG.IS_BACON_POOL_MINION, (int)EngineGameTag.IS_BACON_POOL_MINION),
        new NativeMetadataMapping("1429", GAME_TAG.BACON_TRIPLE_UPGRADE_MINION_ID, LegacyTripleUpgradeMetadataTag)
    };

    private static string NativeMetadataDecision(string tagName)
    {
        if (tagName == "CARD_SET") return "product pack policy is manifest-owned; record native Wild presentation for coordinator review";
        if (tagName == "FACTION") return "record only; faction does not drive the isolated engine match";
        if (tagName == "AttackVisualType") return "engine-only legacy metadata; native compiled enum has no semantic name; require actor/rendered proof";
        if (tagName == "TRIGGER_VISUAL") return "record only; require native actor/rendered proof; never patch globally";
        if (tagName == "DevState") return "engine-only development metadata; native compiled enum has no semantic name; not product eligibility";
        if (tagName == "1429") return "native BACON_TRIPLE_UPGRADE_MINION_ID versus raw engine tag 1429; record only";
        return "record only; Battlegrounds metadata is outside the isolated legacy match and pack policy";
    }

    private static string[] SupportedDisplayableIds() => NativeUIProjection.Supported.Concat(Profile.OwnedCards.Where(card => card.Count > 0
            && NativeUIProjection.IsNativeCollectible(card.Id, Profile)).Select(card => card.Id))
        .Concat(LocalProfile.IsWildAdmittedCardIds()).Distinct().OrderBy(id => id).ToArray();

    // The collection page lists every expansion in both formats, the way the original client's set filter does; card
    // collectibility and deck legality keep their own format gate (IsNativeCollectible*).
    private static void ApplyDisplayableSets(List<TAG_CARD_SET> displayable)
    {
        var supportedSets = SupportedDisplayableIds().Select(id => DefLoader.Get().GetEntityDef(id)).Where(def => def != null)
            .Select(def => def.GetCardSet()).Select(set => (int)set);
        var union = NativeUIProjection.RefreshedDisplayableSets(displayable.Select(set => (int)set), supportedSets, Profile)
            .Select(set => (TAG_CARD_SET)set).ToList();
        displayable.Clear();
        displayable.AddRange(union);
    }

    // The list published at bootstrap is a snapshot: the picker and the collection's set filter switch Standard/Wild
    // at runtime (NativeFormatLock), and the list must follow the format now in force. A no-op when it already does.
    internal static void RefreshDisplayableSets()
    {
        if (!displayableSetsReady || displayableSetsFor == LocalDeckFormat || CollectionManager.Get() == null) return;
        ApplyDisplayableSets(CollectionManager.Get().GetDisplayableCardSets());
        displayableSetsFor = LocalDeckFormat;
        log.LogInfo("NATIVE_UI displayable sets refreshed for " + LocalDeckFormat);
    }

    private static void AddSupportedDisplayableSets(CollectionManager manager, Dictionary<string, int> owned)
    {
        var displayable = manager.GetDisplayableCardSets();
        var supportedIds = SupportedDisplayableIds();
        ApplyDisplayableSets(displayable);
        displayableSetsReady = true;
        displayableSetsFor = LocalDeckFormat;
        var wild = new HashSet<TAG_CARD_SET>(GameUtils.GetAllWildPlayableSets());
        // #87: the client must agree with the engine's Standard rule (NativeFormatWild hooks). An owned Standard card has to sit
        // in a native Standard set and read Standard; an owned Wild (Basic/Classic) card in a native Wild set and read Wild.
        // Any disagreement would let a Wild card into a Standard deck (or lock a Standard one out), so stop at boot instead.
        // Local decks are Standard or Wild (LocalDeckFormat): without server set-rotation timings no set is rotated offline.
        // The Wild pool's Past cards are listed here and, since Change 121, craftable and owned like any collection card
        // (the all-cards cheat covers them too). They are not engine-Standard, so a native disagreement only logs below.
        var standard = new HashSet<TAG_CARD_SET>(GameUtils.GetStandardSets());
        var audit = new List<string> { "id\tsetInt\tsetName\tnativeFormat\trotated\tlegacy\tdisplayable\tallWildMembership\tstandardMembership\tengineStandard\tnativeWildCard" };
        var missingOwned = new List<string>();
        foreach (string id in supportedIds)
        {
            EntityDef def = DefLoader.Get().GetEntityDef(id);
            if (def == null) continue;
            TAG_CARD_SET set = def.GetCardSet();
            bool inDisplayable = displayable.Contains(set), inWild = wild.Contains(set), inStandard = standard.Contains(set);
            bool engineStandard = LocalCardCatalog.IsStandardId(id), nativeWildCard = GameUtils.IsWildCard(def);
            audit.Add(id + "\t" + (int)set + "\t" + set + "\t" + GameUtils.GetCardSetFormat(set) + "\t"
                + GameUtils.IsSetRotated(set) + "\t" + GameUtils.IsLegacySet(set) + "\t" + inDisplayable + "\t" + inWild + "\t" + inStandard
                + "\t" + engineStandard + "\t" + nativeWildCard);
            // A Standard card the client calls Wild would lock it out of decks: stop at boot. A Wild card the client calls
            // Standard only weakens the native editor's refusal (the save still refuses it at Play), so it is logged.
            if (owned.TryGetValue(id, out int count) && count > 0 && engineStandard && (!inStandard || nativeWildCard))
                missingOwned.Add(id + " set=" + set + " standard");
            else if (count > 0 && !engineStandard && (!inWild || inStandard || !nativeWildCard))
                log.LogWarning("NATIVE_FORMAT_WILD_MISMATCH id=" + id + " set=" + set + " inWild=" + inWild + " inStandard=" + inStandard + " nativeWild=" + nativeWildCard);
        }
        audit.Add("#displayableSets\t" + string.Join(",", displayable.Select(set => (int)set + ":" + set)));
        audit.Add("#allWildSets\t" + string.Join(",", wild.OrderBy(set => (int)set).Select(set => (int)set + ":" + set)));
        audit.Add("#standardSets\t" + string.Join(",", standard.OrderBy(set => (int)set).Select(set => (int)set + ":" + set)));
        File.WriteAllLines(Path.Combine(Reports, "native-card-set-audit.tsv"), audit);
        if (missingOwned.Count != 0)
            throw new InvalidOperationException("Owned cards whose native format disagrees with the engine (#87): " + string.Join(",", missingOwned));
    }

    internal static void PublishResultsMedal() => PublishMedal();

    private static NetCache.NetCacheHeroLevels ProfileHeroLevels()
    {
        var xp = Profile.ClassXp;
        return new NetCache.NetCacheHeroLevels { Levels = Heroes.Select(hero => new NetCache.HeroLevel {
            Class = (TAG_CLASS)(int)SabberStoneCore.Model.Cards.FromId(hero).Class,
            CurrentLevel = ResultsLevel(xp[hero])
        }).ToList() };
    }

    internal static bool PublishResultsHeroLevels(LocalResultsReceipt receipt, LocalResultsFlow results)
    {
        results.RetireScoop();
        Publish(ProfileHeroLevels());
        if (receipt?.HasXpBar != true) return false;
        var card = SabberStoneCore.Model.Cards.FromId(receipt.HeroClass);
        if (card == null) return false;
        var playedClass = (TAG_CLASS)(int)card.Class;
        if (!cache.TryGetValue(typeof(NetCache.NetCacheHeroLevels), out object current)) return false;
        var previous = (NetCache.NetCacheHeroLevels)current;
        var levels = CopyHeroLevels(previous);
        levels.Levels.RemoveAll(level => level.Class == playedClass);
        levels.Levels.Add(new NetCache.HeroLevel { Class = playedClass,
            PrevLevel = ResultsLevel(receipt.ClassXpBefore.Value), CurrentLevel = ResultsLevel(receipt.ClassXpAfter.Value) });
        results.PublishHeroLevels(() => Publish(levels), () => Publish(ProfileHeroLevels()));
        return true;
    }

    private static NetCache.NetCacheHeroLevels CopyHeroLevels(NetCache.NetCacheHeroLevels source) =>
        new NetCache.NetCacheHeroLevels { Levels = source.Levels.Select(level => new NetCache.HeroLevel {
            Class = level.Class, PrevLevel = CopyHeroLevel(level.PrevLevel), CurrentLevel = CopyHeroLevel(level.CurrentLevel)
        }).ToList() };

    private static NetCache.HeroLevel.LevelInfo CopyHeroLevel(NetCache.HeroLevel.LevelInfo source) => source == null ? null
        : new NetCache.HeroLevel.LevelInfo { Level = source.Level, MaxLevel = source.MaxLevel, XP = source.XP, MaxXP = source.MaxXP };

    private static NetCache.HeroLevel.LevelInfo ResultsLevel(int total)
    {
        var level = LocalResultsXp.Project(total);
        return new NetCache.HeroLevel.LevelInfo { Level = level.Level, MaxLevel = level.MaxLevel, XP = level.XP, MaxXP = level.MaxXP };
    }


    internal static LeagueDbfRecord ResolveMedalLeague(LadderPosition ladder, out LadderMedal projected)
    {
        // Projection of the ledger's LadderState; the native floor flags only drive visuals.
        var leagues = GameDbf.League.GetRecords().Where(r => r != null && r.ID > 0 && r.Ranks.Count > 0)
            .OrderByDescending(r => r.LeagueVersion).ThenBy(r => r.LeagueLevel).ToArray();
        if (leagues.Length == 0) throw new InvalidOperationException("No native league/rank configuration available");
        projected = null; LeagueDbfRecord league = null;
        foreach (var record in leagues)
        {
            int top = record.Ranks.Max(r => r.StarLevel);
            try { projected = LadderRules.Medal(ladder, record.ID, record.Ranks.Select(r => new LadderRankRow {
                StarLevel = r.StarLevel, Stars = r.Stars, Legend = r.StarLevel == top }), Profile.LadderArrivedByWin, Profile.GrindTier.Ladder); league = record; break; }
            catch (ArgumentException) { }
        }
        if (projected == null)
        {
            // No retail-shaped league (50 three-star ranks + Legend): keep the lowest-rank shell so the scene still loads.
            league = leagues[0];
            int level = league.Ranks.Min(r => r.StarLevel);
            projected = new LadderMedal { LeagueId = league.ID, StarLevel = level, BestStarLevel = level, StarsPerWin = 1 };
            log.LogError("NATIVE_MEDAL_FALLBACK no retail-shaped league; leagues=" + string.Join(",", leagues.Select(r => r.ID + ":" + r.Ranks.Count)));
        }
        return league;
    }

    private static void PublishMedal()
    {
        LadderPosition ladder = Profile.Ladder;
        var league = ResolveMedalLeague(ladder, out LadderMedal projected);
        var ranked = Profile.RankedHistory;
        var medal = ProjectMedal(projected, ladder.Rating, ranked.Count, ranked.Count(m => m.Result == "Won"));
        var translated = new MedalInfoTranslator(medal);
        if (!translated.IsDisplayable() || !translated.GetCurrentMedal(LocalDeckFormat).IsValid())
            throw new InvalidOperationException("Native medal translation invalid");
        var legendRow = league.Ranks.OrderByDescending(r => r.StarLevel).First();
        Publish(medal); log.LogInfo("NATIVE_MEDAL league=" + league.ID + " index=" + ladder.StarIndex + " level=" + projected.StarLevel
            + " stars=" + projected.Stars + " best=" + projected.BestStarLevel + " x" + projected.StarsPerWin + " streak=" + projected.Streak
            + " legendRow=" + legendRow.StarLevel + "/" + legendRow.Stars + "/" + legendRow.ShowIndividualRanking
            + " streakThreshold=" + league.Ranks.OrderBy(r => r.StarLevel).First().WinStreakThreshold);
    }

    // playerLegendRating: set only for an NPC opponent's medal while the player is in Legend; the NPC is then numbered with the
    // player counted beside it (NpcLegendField.OpponentLegendNumber), so the two never share a number.
    internal static NetCache.NetCacheMedalInfo ProjectMedal(LadderMedal numbers, double? rating, int seasonGames, int seasonWins,
        double? playerLegendRating = null)
    {
        int? legendRank = !numbers.IsLegend || !rating.HasValue ? null
            : playerLegendRating.HasValue ? NpcWorldRuntime.OpponentLegendNumber(rating.Value, seasonGames, playerLegendRating)
            : NpcWorldRuntime.LegendNumber(rating.Value, seasonGames);
        var medal = new NetCache.NetCacheMedalInfo();
        foreach (FormatType format in new[] { FormatType.FT_STANDARD, FormatType.FT_WILD })
        {
            var data = new PegasusUtil.MedalInfoData { FormatType = format, LeagueId = numbers.LeagueId,
                StarLevel = numbers.StarLevel, Stars = numbers.Stars, BestStarLevel = numbers.BestStarLevel,
                StarsPerWin = numbers.StarsPerWin, Streak = numbers.Streak, SeasonId = 0,
                SeasonGames = seasonGames, SeasonWins = seasonWins };
            // The native translator reads LegendRank only when its setter has marked the field present.
            if (legendRank.HasValue) data.LegendRank = legendRank.Value;
            medal.MedalData.Add(format, data);
        }
        return medal;
    }

    internal static bool CompleteGameplayMedal(LadderMedal numbers, NetCache.NetCacheMedalInfo packet, FormatType format)
    {
        return numbers != null && packet != null && (!numbers.IsLegend
            || packet.MedalData.Any(entry => entry.Key == format && entry.Value.HasLegendRank));
    }

    internal static bool OwnsGameplayRank(string screen, string activeMatchId, string pendingMatchId, string transportMatchId)
    {
        return (screen == "Starting" || screen == "Playing") && !string.IsNullOrEmpty(activeMatchId)
            && activeMatchId == pendingMatchId && activeMatchId == transportMatchId;
    }

    internal static LadderPosition ProjectOpponentLadder(double rating)
    {
        if (double.IsNaN(rating) || double.IsInfinity(rating)) throw new ArgumentException("Invalid opponent rating.");
        int index = LadderRules.IndexForRating(rating);
        return LadderRules.Validate(new LadderPosition {
            StarIndex = index, BestStarIndex = index, Multiplier = 1, PlacementGames = LadderRules.PlacementLength,
            Rating = rating, LegendReached = index == LadderRules.LegendIndex
        });
    }

    private static void Publish(object dto)
    {
        if (dto == null || !NativeUIProjection.AllowedCache(dto.GetType().Name)) throw new InvalidOperationException("Unknown native cache projection");
        cache[dto.GetType()] = dto;
        publisher.MakeGenericMethod(dto.GetType()).Invoke(NetCache.Get(), new[] { dto });
        log.LogInfo("NATIVE_CACHE " + dto.GetType().Name);
    }
    private static void PublishBoosters()
    {
        var stacks = NativeUIProjection.ProjectedPackStacks(
            Profile.PackInventory.Select(pack => (pack.PackType, pack.Count)).ToArray(),
            Profile.LastPack?.PackType, Profile.PendingPacks.Count, replayRunning);
        var boosters = new NetCache.NetCacheBoosters();
        foreach (var stack in stacks)
            boosters.BoosterStacks.Add(new NetCache.BoosterStack {
                Id = stack.boosterId, Count = stack.count, EverGrantedCount = stack.count });
        // Native UpdatePacks only visits present stacks; clear actors whose type just ran out.
        var actors = Field(armedPack, "m_unopenedPacks") as Blizzard.T5.Core.Map<int, UnopenedPack>;
        if (actors != null)
            foreach (int id in NativeUIProjection.BoosterIdsToZero(actors.Keys, stacks))
                if (actors[id] != null) actors[id].SetCount(0);
        Publish(boosters);
        if (AtHome()) NativeHomeUI.RefreshDrawer(Box.Get(), Profile.UnopenedPacks, message => log.LogInfo(message));
    }
    private static bool UsePublishedBoosters(Type __0, ref object __result)
    {
        if (!active || __0 != typeof(NetCache.NetCacheBoosters)) return true;
        // Fake opening otherwise replaces the ledger cache with a single Legacy stack.
        __result = null;
        return false;
    }
    // Native ribbon and drag share this predicate; offline OPEN_PACK_EVENT timings never arrive.
    private static bool OpenLocalPack(UnopenedPack __instance, ref string __0, ref bool __result) =>
        !NativeUIProjection.TryProjectPackOpenability(active, __instance.GetBoosterId(), ref __result, ref __0);
    private static bool Pool(ref List<string> __result)
    { if (!active) return true; __result = NativeUIProjection.NativeCollectiblePool(LocalCrafting.CraftableCardIds, Profile.OwnedCards); return false; }
    // GameUtils.IsCardCollectible takes no deck: bind its Wild branch to the picker's format and, with the same
    // rule as the editor's ownership gate, to the deck being edited (resolved lazily; nothing to scan in Wild).
    private static bool Collectible(string __0, ref bool __result)
    {
        if (!active) return true;
        __result = NativeUIProjection.IsNativeCollectibleInEditedDeck(__0, Profile,
            LocalDeckFormat == FormatType.FT_WILD,
            () => CollectionManager.Get()?.GetEditedDeck()?.GetCardsWithCardID());
        return false;
    }
    private static void LoanerOwnership(CollectionDeck __instance, ref bool __1)
    {
        if (active && !__1 && NativeUIProjection.IsExactLoaner(__instance.ID, __instance.HeroCardID, __instance.GetCardsWithCardID()))
            __1 = true;
    }
    private static bool LoanerRuleset(CollectionDeck __instance, ref bool __result)
    {
        if (!active || !__instance.NetworkContentsLoaded()) return true;
        string[] ids = __instance.GetCardsWithCardID().ToArray();
        if (NativeUIProjection.IsExactLoaner(__instance.ID, __instance.HeroCardID, ids))
        {
            DeckRuleset ruleset = __instance.GetRuleset();
            __result = ruleset != null && ruleset.IsDeckValid(__instance, DeckRule.RuleType.PLAYER_OWNS_EACH_COPY);
            return false;
        }
        // A personal Wild deck is owned through the Wild channel, not the ledger: Past cards have a real
        // ownership count of 0, so PLAYER_OWNS_EACH_COPY would lock the deck in the picker.
        LocalCustomDeck custom = Profile?.GetDraft(__instance.ID);
        if (custom == null || !custom.Cards.Any(LocalProfile.IsWildAdmittedCard)) return true;
        __result = NativeUIProjection.DeckOwned(ids, NativeUIProjection.StartOwned(Profile, ids));
        return false;
    }
    private static bool SkipActive() => !active;
    private static bool ReadOnly() { if (active) log.LogWarning("NATIVE_UI_READ_ONLY blocked native deck edit"); return !active; }
    private static bool BlockTransport() { if (active) log.LogInfo("NATIVE_CACHE transport suppressed"); return !active; }
    private static bool Batch(object __0)
    {
        if (!active) return true;
        foreach (object pair in (IEnumerable)Field(__0, "m_requests"))
        {
            var type = (Type)pair.GetType().GetProperty("Key").GetValue(pair, null);
            var request = pair.GetType().GetProperty("Value").GetValue(pair, null);
            if (!NativeUIProjection.AllowedCache(type.Name)) { Fail(new InvalidOperationException("Unknown cache batch: " + type.FullName + "\n" + Environment.StackTrace)); return false; }
            AccessTools.Field(request.GetType(), "m_reload").SetValue(request, false);
        }
        return true;
    }
    private static bool RequestCache(Type __0)
    {
        if (!active) return true;
        if (cache.TryGetValue(__0, out object dto)) Publish(dto);
        else if (__0 != typeof(NetCache.NetCacheCollection) || ready) Fail(new InvalidOperationException("Missing local cache: " + __0.FullName));
        return false;
    }
    private static bool ReloadCache(Type __1) => RequestCache(__1);
    private static bool DecksReady(ref bool __result)
    {
        if (!active) return true;
        __result = false;
        if (!ready) return false;
        try
        {
            if (CollectionManager.Get().GetDecks().Count != decks.Count) return false;
            foreach (long id in decks.Keys) ValidateNative(CollectionManager.Get().GetDeck(id));
            __result = true;
        }
        catch (Exception error) { Fail(error); }
        return false;
    }
    private static readonly Dictionary<long, string> unrestoredCraftingRecipes = new Dictionary<long, string>();

    internal static PegasusUtil.Collection CollectionPacket(IEnumerable<KeyValuePair<string, int>> counts)
    {
        return CollectionPacket(counts.Select(pair => new LocalCardCount { Id = pair.Key, Count = pair.Value }));
    }

    // One native stack per (card, version): native SetCounts overwrites duplicate keys, so sum them first.
    // NumSeen below Count is what native shows as NEW (card glow, class-tab counts); seen == null means all seen.
    // A Wild-admitted Past card is published even at zero owned copies: the native client only renders a card the
    // packet names, and that unowned stack is the gray, browsable row the collection shows for the Wild pool.
    internal static PegasusUtil.Collection CollectionPacket(IEnumerable<LocalCardCount> cards, Func<string, int, int> seen = null)
    {
        var packet = new PegasusUtil.Collection();
        foreach (var group in cards.Where(card => card.Count > 0 || LocalProfile.IsWildAdmittedCard(card.Id))
            .GroupBy(card => new { card.Id, card.Premium })
            .Select(group => new { group.Key, Count = group.Sum(card => card.Count) }))
            packet.Stacks.Add(new CardStack {
                CardDef = new PegasusShared.CardDef { Asset = GameUtils.TranslateCardIdToDbId(group.Key.Id), Premium = group.Key.Premium },
                Count = group.Count, NumSeen = seen == null ? group.Count : Math.Max(0, Math.Min(group.Count, seen(group.Key.Id, group.Key.Premium))),
                LatestInsertDate = new Date { Year = 2026, Month = 10, Day = 16, Hours = 0, Min = 0, Sec = 0 } });
        return packet;
    }

    private static LocalCustomDeck CraftingRecipe(long id)
    {
        var saved = Profile.GetDraft(id);
        if (saved != null) return saved;
        var loaner = decks[id];
        return new LocalCustomDeck { Id = id, Name = "Loaner: " + loaner.Name, Hero = loaner.Hero,
            Cards = loaner.CardIds.ToList(), Sideboards = loaner.Sideboards.Select(row =>
                new LocalSideboard { Source = row.Key, Cards = row.Value.ToList() }).ToList() };
    }

    // True only while native reconciles decks for a committed craft (SaveLocalDraft ignores those reconcile saves).
    private static bool craftingSynchronize;
    internal static void ApplyCraftingChanges(List<CollectionManager.CardModification> changes)
    {
        var manager = CollectionManager.Get();
        var edited = manager.GetEditedDeck();
        CollectionDeck snapshot = null;
        if (edited != null)
        {
            snapshot = new CollectionDeck();
            CopyCraftingDeck(snapshot, edited);
        }
        bool outerSynchronize = craftingSynchronize;
        try { craftingSynchronize = true; manager.OnCardsModified(changes); }
        finally
        {
            craftingSynchronize = outerSynchronize;
            try
            {
                if (snapshot != null)
                {
                    try { CopyCraftingDeck(edited, snapshot); }
                    catch
                    {
                        RememberReducedCraftingRecipe(edited, new LocalCustomDeck {
                            Id = snapshot.ID, Name = snapshot.Name, Hero = NativeBaseHero(snapshot),
                            Cards = snapshot.GetCardsWithCardID(), Sideboards = ReadSideboards(snapshot).ToList()
                        });
                        throw;
                    }
                    var recipe = new LocalCustomDeck { Id = edited.ID, Name = edited.Name, Hero = NativeBaseHero(edited),
                        CardEntries = DeckEntries(edited), Sideboards = ReadSideboards(edited).ToList() };
                    if (LocalCrafting.AssignOwnedPremiums(recipe, Profile.OwnedCount).Count > 0) {
                        ProjectMissingDraftCards(edited, recipe, true);
                        ProjectSideboards(edited, recipe.Sideboards);
                    }
                    RefreshCraftingOwnership(edited, changes.Select(change => change.cardID));
                    CollectionDeckTray.Get()?.GetCardsContent()?.UpdateCardList();
                    CollectionDeckTray.Get()?.GetDecksContent()?.RefreshMissingCardIndicators();
                    // 改动62: the edition face follows the acquisition in this same frame.
                    RefreshDeckEditorMissing();
                }
            }
            finally { ReprojectCraftingDecks(changes.Select(change => change.cardID)); }
        }
    }

    private static void CopyCraftingDeck(CollectionDeck target, CollectionDeck source)
    {
        target.CopyFrom(source);
        // Native CopyFrom retains slot counts/premiums and sideboards, but drops Fabled tray counts.
        var originals = source.GetSlotsIncludingSideboards().ToArray();
        var copies = target.GetSlotsIncludingSideboards().ToArray();
        for (int i = 0; i < originals.Length; i++) copies[i].NumSubCards = originals[i].NumSubCards;
    }

    internal static void ReprojectCraftingDecks(IEnumerable<string> cardIds, bool personalOnly = false)
    {
        var changed = new HashSet<string>(cardIds, StringComparer.Ordinal);
        var errors = new List<Exception>();
        foreach (long id in decks.Keys)
        {
            var saved = Profile.GetDraft(id);
            if (saved == null && personalOnly) continue;
            saved = saved ?? CraftingRecipe(id);
            if (!saved.Cards.Any(changed.Contains) && !saved.Sideboards.Any(row =>
                changed.Contains(row.Source) || row.Cards.Any(changed.Contains))) continue;
            var native = CollectionManager.Get().GetDeck(id);
            if (native != null && (native.IsBeingEdited() || ReferenceEquals(native, CollectionManager.Get().GetEditedDeck()))) continue;
            try { ProjectCraftingRecipe(native, CollectionManager.Get().GetBaseDeck(id), saved); }
            catch (Exception error) { errors.Add(error); }
        }
        if (errors.Count > 0) throw new AggregateException("Crafting deck projection failed.", errors);
    }

    internal static void ProjectCraftingRecipe(CollectionDeck native, CollectionDeck baseline, LocalCustomDeck saved)
    {
        try
        {
            if (native == null || baseline == null) throw new InvalidOperationException("Missing projected deck " + saved.Id);
            ProjectMissingDraftCards(native, saved);
            ProjectSideboards(native, saved.Sideboards);
            if (baseline != native)
            {
                ProjectMissingDraftCards(baseline, saved);
                ProjectSideboards(baseline, saved.Sideboards);
            }
            unrestoredCraftingRecipes.Remove(saved.Id);
        }
        catch
        {
            RememberReducedCraftingRecipe(native, saved);
            throw;
        }
    }

    private static void RememberReducedCraftingRecipe(CollectionDeck native, LocalCustomDeck saved)
    {
        if (native == null || native.Name != saved.Name || NativeBaseHero(native) != saved.Hero) return;
        var cards = native.GetCardsWithCardID();
        var sides = ReadSideboards(native);
        // Record actual reconciliation damage only; unrelated editor changes remain ordinary saves.
        if (cards.GroupBy(id => id).Any(group => group.Count() > saved.Cards.Count(id => id == group.Key))
            || sides.Any(row => !saved.Sideboards.Any(original => row.Source == original.Source
                && row.Cards.GroupBy(id => id).All(group => group.Count() <= original.Cards.Count(id => id == group.Key))))) return;
        if (cards.Count != saved.Cards.Count || SideboardSignature(sides) != SideboardSignature(saved.Sideboards))
            unrestoredCraftingRecipes[saved.Id] = CraftingRecipeSignature(native);
    }

    private static string CraftingRecipeSignature(CollectionDeck native)
    {
        return string.Join(",", native.GetCardsWithCardID().OrderBy(id => id, StringComparer.Ordinal))
            + "|" + SideboardSignature(ReadSideboards(native));
    }

    private static LocalDeck ValidateNative(CollectionDeck native)
    {
        if (native == null || !decks.TryGetValue(native.ID, out LocalDeck local) || !native.NetworkContentsLoaded())
            throw new InvalidOperationException("Unmapped/unloaded native deck");
        var ids = native.GetCardsWithCardID().ToArray();
        LocalCustomDeck custom = Profile.GetDraft(native.ID);
        if (custom == null)
            NativeUIProjection.ValidateSelection(local.Id, NativeBaseHero(native), ids, new Dictionary<string, int>());
        else
        {
            if (SideboardSignature(custom.Sideboards) != SideboardSignature(ReadSideboards(native)))
                throw new InvalidOperationException("Native sideboard differs from saved selections.");
            NativeUIProjection.ValidateDraftProjection(native.ID, custom.Name, custom.Hero, custom.Cards.ToArray(),
                // Wild-admitted cards are owned by the Wild channel at deck start, not by the ledger (LocalProfile.WildDeckOwnedCount).
                native.Name, NativeBaseHero(native), ids, NativeUIProjection.StartOwned(Profile, custom.Cards));
        }
        if (native.Name != (custom?.Name ?? "Loaner: " + local.Name) || NativeBaseHero(native) != local.Hero
            || !ids.OrderBy(id => id).SequenceEqual(local.CardIds.OrderBy(id => id)))
            throw new InvalidOperationException("Native selected contents differ from projection");
        return local;
    }
    private static DeckPickerTrayDisplay pickerTray;
    private static void BindPicker()
    {
        var tray = pickerTray = SceneMgr.Get().GetMode() == SceneMgr.Mode.TOURNAMENT
            ? UnityEngine.Object.FindFirstObjectByType<DeckPickerTrayDisplay>() : null;
        selected = "";
        var button = Field(tray, "m_playButton");
        if (button == null) boundButton = null;
        if (button != null && button != boundButton)
        {
            tray.OverridePlayButtonCallback(OnPlay); boundButton = button; log.LogInfo("NATIVE_PICKER Play bound to durable start");
        }
        var native = tray?.GetSelectedCollectionDeck();
        // 改动45: the Play entry reads the saved draft before the native validation, so its label, grey state and
        // editor route never depend on a validation that may throw for an unrelated reason (start keeps its own gates).
        ProjectPickerPlay(tray, native);
        if (native != null)
        {
            ValidateNative(native);
            selected = native.ID + "|" + native.Name + "|" + native.HeroCardID + "|" + string.Join(",", native.GetCardsWithCardID().OrderBy(id => id));
        }
    }

    private static readonly Color PickerPlayGrey = new Color(0.55f, 0.55f, 0.55f);
    private static Color? pickerPlayColor;
    // 改动44/45: Play itself states a saved deck's missing cards before the click: the label gains "（缺 N 张）" and is
    // greyed, so the entry reads as unavailable. Clicking it does not start the match (StartPicked keeps that as the
    // second gate) but opens the collection at the first missing card. The entry cannot be hard-disabled: a disabled
    // UIBButton never fires its callback, so the click could never reach the editor.
    private static void ProjectPickerPlay(DeckPickerTrayDisplay tray, CollectionDeck native)
    {
        var play = tray == null ? null : Field(tray, "m_playButton") as PlayButton;
        if (play == null) { pickerPlay = null; pickerPlayBase = null; pickerPlayLocked = null; pickerPlayColor = null; return; }
        var text = PickerPlayText(play);
        if (!ReferenceEquals(play, pickerPlay))
        {
            pickerPlay = play; pickerPlayLocked = null;
            pickerPlayBase = null; pickerPlayColor = null;
        }
        // The caption is laid out a frame after the picker appears: never cache the empty read, retry until a real
        // native label arrives. A later re-layout or format switch that changes the caption refreshes the base too.
        string current = text == null ? null : ProfileFormKit.TextOf(text);
        string nativeNow = NativeUIProjection.PickerPlayBaseLabel(current);
        if (!string.IsNullOrEmpty(nativeNow) && nativeNow != pickerPlayBase) pickerPlayBase = nativeNow;
        if (text == null || string.IsNullOrEmpty(pickerPlayBase)) return;
        if (pickerPlayColor == null) pickerPlayColor = ProfileFormKit.GetColor(text);
        // 改动48: one gate drives both the caption suffix and the grey state, so an illegal deck that misses no copy is
        // refused on the entry exactly like a deck missing copies, each with its own reason.
        LocalCustomDeck draft = native == null ? null : Profile.GetDraft(native.ID);
        int missing = NativeUIProjection.PickerMissingCards(Profile, draft);
        var gate = NativeUIProjection.PickerDeckGateFor(Profile, native != null, draft);
        // 改动63: the greyed entry says on hover which copies it misses. The text is the projection's own tally, so the
        // hover text and the start refusal cannot disagree; a starterable deck clears it again.
        ApplyPickerPlayTooltip(play, NativeUIProjection.PickerPlayTooltip(Profile, draft));
        string wanted = NativeUIProjection.PickerPlayLabel(pickerPlayBase, gate, missing);
        if (ProfileFormKit.TextOf(text) != wanted) ProfileFormKit.SetText(text, wanted);
        // 改动46: with no selected deck the missing count is unknown, not zero. Never touch the native enabled state
        // then: a first projection used to force-enable a Play button the client had disabled, and a click would have
        // had no deck to route. Resetting the applied state re-applies the look once a deck is really selected.
        if (native == null) { pickerPlayLocked = null; return; }
        // 改动50: the same gate decides whether the entry starts the match or jumps to where the copies are acquired.
        // The missing-copy entry stays clickable (greyed, not disabled) so the route can run; only its look is locked.
        bool collectionEntry = NativeUIProjection.PickerCollectionRouteFor(gate) != NativeUIProjection.PickerCollectionRoute.None;
        bool locked = !NativeUIProjection.PickerPlayEnabled(gate);
        if (locked == pickerPlayLocked) return;
        // Re-apply the look on every state change, so a format switch or a native re-layout cannot leave a stale label
        // behind; the click stays live in both states (OnPlay routes it).
        play.Disable(false);
        ProfileFormKit.SetColor(text, locked ? PickerPlayGrey : (pickerPlayColor ?? Color.white));
        pickerPlayLocked = locked;
        log.LogInfo(locked
            ? "NATIVE_PICKER_PLAY locked gate=" + gate + (gate == NativeUIProjection.PickerDeckGate.MissingCards ? " missing=" + missing : "")
                + (collectionEntry ? " entry=collection" : "")
            : "NATIVE_PICKER_PLAY unlocked");
    }

    // The Play button's own caption (UIBButton.m_ButtonText), taken from whichever class in its chain declares the field, so
    // the projection does not depend on the client's inheritance from UIBButton.
    private static Component PickerPlayText(PlayButton play)
    {
        for (var type = play.GetType(); type != null; type = type.BaseType)
        {
            var field = type.GetField("m_ButtonText", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null) return field.GetValue(play) as Component;
        }
        return null;
    }

    // 改动63: the greyed Play entry explains its missing copies on hover. The wording comes from the projection, so this
    // file keeps no tooltip text of its own; each Play button is bound once, and a deck that misses nothing clears the
    // stored text and hides an open tooltip. A scene without a tooltip prefab only costs the hover text, not the click.
    private static PlayButton pickerPlayTooltipBound;
    private static TooltipZone pickerPlayTooltipZone;
    private static string pickerPlayTooltip;
    private static void ApplyPickerPlayTooltip(PlayButton play, string tooltip)
    {
        pickerPlayTooltip = tooltip;
        if (!ReferenceEquals(play, pickerPlayTooltipBound))
        {
            pickerPlayTooltipBound = play;
            pickerPlayTooltipZone = null;
            if (play != null)
            {
                try
                {
                    play.SetEnabled(UIEventType.ROLLOVER, true);
                    play.SetEnabled(UIEventType.ROLLOUT, true);
                    play.AddEventListener(UIEventType.ROLLOVER, _ => ShowPickerPlayTooltip());
                    play.AddEventListener(UIEventType.ROLLOUT, _ => HidePickerPlayTooltip());
                }
                catch (Exception error) { log.LogWarning("NATIVE_PICKER_PLAY tooltip bind failed: " + error.Message); }
            }
        }
        if (string.IsNullOrEmpty(tooltip)) HidePickerPlayTooltip();
    }
    private static void ShowPickerPlayTooltip()
    {
        if (string.IsNullOrEmpty(pickerPlayTooltip)) return;
        try
        {
            var zone = PickerPlayTooltipZone();
            if (zone != null) zone.ShowBoxTooltip(NativeUIProjection.PickerPlayTooltipHeadline, pickerPlayTooltip);
        }
        catch (Exception error) { log.LogWarning("NATIVE_PICKER_PLAY tooltip show failed: " + error.Message); }
    }
    private static void HidePickerPlayTooltip()
    {
        try { pickerPlayTooltipZone?.HideTooltip(); }
        catch (Exception error) { log.LogWarning("NATIVE_PICKER_PLAY tooltip hide failed: " + error.Message); }
    }
    // The Play button carries no tooltip zone of its own, so one is added from a prefab the scene already owns (the same
    // template the profile selector reuses for its rows); the zone targets the button and shows below it.
    private static TooltipZone PickerPlayTooltipZone()
    {
        if (pickerPlayTooltipZone != null) return pickerPlayTooltipZone;
        var play = pickerPlayTooltipBound;
        if (play == null) return null;
        var zone = play.GetComponent<TooltipZone>();
        if (zone == null || zone.tooltipPrefab == null)
        {
            var template = Box.Get()?.GetComponentsInChildren<TooltipZone>(true).FirstOrDefault(value => value.tooltipPrefab != null)
                ?? UnityEngine.Object.FindObjectsByType<TooltipZone>(UnityEngine.FindObjectsSortMode.None)
                    .FirstOrDefault(value => value.tooltipPrefab != null);
            if (template == null)
            {
                log.LogWarning("NATIVE_PICKER_PLAY tooltip unavailable: no tooltip prefab in the scene");
                return null;
            }
            if (zone == null) zone = play.gameObject.AddComponent<TooltipZone>();
            zone.tooltipPrefab = template.tooltipPrefab;
            zone.m_tooltipDirection = template.m_tooltipDirection;
            zone.m_tooltipDirectionMobile = template.m_tooltipDirectionMobile;
        }
        zone.targetObject = play.gameObject;
        zone.tooltipDisplayLocation = play.transform;
        zone.touchTooltipLocation = play.transform;
        pickerPlayTooltipZone = zone;
        return zone;
    }

    // The ledger key a match on this native deck settles under (what StartPicked passes to LocalLadder.StartSelected); null when unmapped.
    internal static string DeckKeyOf(CollectionDeck native)
    {
        if (native == null) return null;
        decks.TryGetValue(native.ID, out LocalDeck local);
        bool custom = Profile?.GetDraft(native.ID) != null;
        return custom || local != null ? LocalDeckRecord.KeyFor(custom, native.ID, local?.Id) : null;
    }
    internal static int DeckCount => decks.Count;
    private static void OnPlay(UIEvent e) => PickerPlay();
    // 改动45: Play on a deck that misses copies opens the collection at the first missing card; a complete deck keeps
    // the durable start. StartPicked still refuses an incomplete deck, so the start path stays guarded on its own.
    private static void PickerPlay()
    {
        try
        {
            var tray = UnityEngine.Object.FindFirstObjectByType<DeckPickerTrayDisplay>();
            var native = tray?.GetSelectedCollectionDeck();
            var draft = native == null ? null : Profile.GetDraft(native.ID);
            // 改动46/48: the click reads the same gate as the entry. No selected deck means there is nothing to start and
            // nothing to fix; before, the click fell through to StartPicked and ValidateNative(null) blocked the probe.
            var gate = NativeUIProjection.PickerDeckGateFor(Profile, native != null, draft);
            var step = NativeUIProjection.PickerPlayStepFor(gate);
            if (step == NativeUIProjection.PickerPlayStep.None)
            {
                log.LogInfo("NATIVE_PICKER_PLAY ignored: no selected deck");
                return;
            }
            if (step == NativeUIProjection.PickerPlayStep.Start)
            {
                StartPicked(false);
                return;
            }
            // 改动50: the "acquire the missing copies" entry is one pure route decision. A deck that misses copies
            // lands on the collection at the first missing card, the same card the refusal lists first; an illegal
            // deck (nothing to acquire) opens the collection on the deck's own list so the user can finish it.
            string card = null;
            if (NativeUIProjection.PickerCollectionRouteFor(gate) == NativeUIProjection.PickerCollectionRoute.CollectionManager) {
                IReadOnlyList<string> rows = null;
                try { rows = Profile.MissingDeckCards(draft.Id); }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                card = NativeUIProjection.PickerCollectionRouteCard(gate, rows);
            }
            // 改动52: the page this click opens marks its tiles with this deck's missing copies.
            missingMarkDeckId = native == null ? 0 : native.ID;
            log.LogInfo("NATIVE_PICKER_PLAY editor gate=" + gate);
            OpenMissingCardEditor(card);
        }
        catch (Exception error) { Fail(error); }
    }
    // Entering the collection from the picker: the same transition the home Collection button runs, then the loaded
    // collection flips to the pending card (ShowEditorCard). No new UI is built.
    private static void OpenMissingCardEditor(string cardId)
    {
        var manager = CollectionManager.Get();
        if (manager == null) { log.LogWarning("NATIVE_PICKER_PLAY editor unavailable: no collection manager"); return; }
        // 改动47: the box transition starts before the scene change, the same order the home Collection button uses
        // (OnLocalHubButton). 改动46 still holds: a refused navigation leaves no pending card behind for the next
        // manual visit, so the clear is explicit here - an earlier click may still have armed one.
        manager.NotifyOfBoxTransitionStart();
        if (!Navigate(SceneMgr.Mode.COLLECTIONMANAGER))
        {
            pickerEditorCard = null; pickerEditorDeadline = 0;
            log.LogWarning("NATIVE_PICKER_PLAY editor navigation refused");
            return;
        }
        pickerEditorCard = cardId; pickerEditorDeadline = 0;
        log.LogInfo("NATIVE_PICKER_PLAY editor card=" + (cardId ?? "none"));
    }
    // 改动45/46: once the collection is up, open the first missing card's page. The collection page manager has no row
    // selection, so this is the deepest reach the existing structure offers: the collection stops on that card. The
    // pending card is cleared only after the collection really jumped there: a view that is not the card pages, or a
    // page manager that is not ready, keeps it for the next frame instead of dropping the promise.
    // 改动66: the collection page keeps the search text and the card-set filter of an earlier visit. Both are real
    // filters on the page manager, so a jump to a card they hide finds no page (JumpToPageWithCard answers false). The
    // plan is one pure decision (NativeUIProjection.CollectionJumpClearFor): a blank box and a filter that shows every
    // set clear nothing, so a jump without leftovers is not touched. Only the page's own clear entries are used - no
    // field is written by hand - and every read is optional, so a client without one of them leaves that filter alone
    // instead of guessing at its state.
    private static void ClearCollectionResidualBeforeJump(CollectionManagerDisplay display, CollectionPageManager pages)
    {
        try
        {
            var clear = NativeUIProjection.CollectionJumpClearFor(SearchTextOf(display),
                NativeUIProjection.CollectionSetFilterRestricted(LocalDeckFormat == FormatType.FT_WILD,
                    BoolOf(pages, "CardSetFilterIncludesWild"), BoolOf(pages, "CardSetFilterIsClassic")));
            if (clear == NativeUIProjection.CollectionJumpClear.None) return;
            var cleared = new List<string>();
            if ((clear & NativeUIProjection.CollectionJumpClear.Search) != 0 && ClearCollectionSearch(display, pages))
                cleared.Add("search");
            if ((clear & NativeUIProjection.CollectionJumpClear.CardSets) != 0 && ClearCollectionSetFilter(pages))
                cleared.Add("card sets");
            if (cleared.Count == 0)
                log.LogWarning("NATIVE_PICKER_PLAY editor filters kept: no clear entry for " + clear);
            else
                log.LogInfo("NATIVE_PICKER_PLAY editor cleared " + string.Join(",", cleared));
        }
        catch (Exception error) { log.LogWarning("NATIVE_PICKER_PLAY editor filters kept: " + error.Message); }
    }
    private static object CollectionSearchBox(CollectionManagerDisplay display) =>
        display == null ? null : Field(display, "m_search");
    private static string SearchTextOf(CollectionManagerDisplay display)
    {
        object box = CollectionSearchBox(display);
        return ProbeMethod(box, "GetText", 0)?.Invoke(box, null) as string;
    }
    private static bool? BoolOf(object target, string name) =>
        ProbeMethod(target, name, 0)?.Invoke(target, null) as bool?;
    // A client method by name and arity, so a filter the bindings do not name is still reachable without new IL lines.
    private static MethodInfo ProbeMethod(object target, string name, int parameters) =>
        target == null ? null : target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(method => method.Name == name && method.GetParameters().Length == parameters);
    // CollectibleDisplay.ResetFilters runs the search box's own clear path: the text, the filter, and the listener that
    // tells the page manager - so the list the jump needs is the list the page shows.
    private static bool ClearCollectionSearch(CollectionManagerDisplay display, CollectionPageManager pages)
    {
        MethodInfo reset = ProbeMethod(display, "ResetFilters", 1);
        if (reset != null) { reset.Invoke(display, new object[] { true }); return true; }
        MethodInfo remove = ProbeMethod(pages, "RemoveSearchTextFilter", 1);
        if (remove != null) { remove.Invoke(pages, new object[] { true }); return true; }
        object box = CollectionSearchBox(display);
        MethodInfo clear = ProbeMethod(box, "ClearFilter", 1);
        if (clear == null) return false;
        clear.Invoke(box, new object[] { true });
        return true;
    }
    // An empty set filter means every set (CollectionPageManager.FilterByCardSets), which is exactly the page a card
    // the filter hid comes back on.
    private static bool ClearCollectionSetFilter(CollectionPageManager pages)
    {
        MethodInfo filter = ProbeMethod(pages, "FilterByCardSets", 2);
        if (filter != null) { filter.Invoke(pages, new object[] { null, false }); return true; }
        filter = ProbeMethod(pages, "FilterByCardSets", 1);
        if (filter == null) return false;
        filter.Invoke(pages, new object[] { null });
        return true;
    }

    private const float PickerEditorRetrySeconds = 10f;
    private static void ShowEditorCard()
    {
        if (pickerEditorCard == null || sceneWaiting || !SceneMgr.IsInitialized()) return;
        SceneMgr.Mode? mode = SceneMgr.Get()?.GetMode();
        if (mode != SceneMgr.Mode.COLLECTIONMANAGER)
        {
            // Only the picker may keep the intent: any other scene is a leftover (the match started, the player left).
            if (mode != SceneMgr.Mode.TOURNAMENT) { pickerEditorCard = null; pickerEditorDeadline = 0; }
            return;
        }
        var display = CollectionManager.Get()?.GetCollectibleDisplay() as CollectionManagerDisplay;
        var pages = display?.GetPageManager() as CollectionPageManager;
        if (display == null || pages == null || !display.IsReady()) return;
        // The retry budget starts when the collection is first ready, not at the click, so scene loading does not eat it.
        if (pickerEditorDeadline == 0) pickerEditorDeadline = Time.realtimeSinceStartup + PickerEditorRetrySeconds;
        // 改动47: keep-or-clear is one pure decision (NativeUIProjection.PickerEditorKeepsPending), so a runnable suite
        // pins that only a real jump clears the pending card and that the budget and a fault clear it too.
        string card = pickerEditorCard;
        bool cardPages = false, jumped = false, faulted = false;
        bool overBudget = Time.realtimeSinceStartup > pickerEditorDeadline;
        if (overBudget)
            log.LogWarning("NATIVE_PICKER_PLAY editor no page for " + card + " in view " + display.GetViewMode());
        else
            try
            {
                if (display.GetViewMode() == CollectionUtils.ViewMode.CARDS)
                {
                    cardPages = true;
                    // 改动66: a card the collection's own search text or set filter hides has no page, so the jump
                    // would stay on a blank list. A collection that kept no filter is not touched at all.
                    ClearCollectionResidualBeforeJump(display, pages);
                    jumped = pages.JumpToPageWithCard(card, TAG_PREMIUM.NORMAL, null, null);
                    if (jumped) log.LogInfo("NATIVE_PICKER_PLAY editor page=" + card);
                }
            }
            catch (Exception error) { faulted = true; log.LogWarning("NATIVE_PICKER_PLAY editor page failed: " + error.Message); }
        if (NativeUIProjection.PickerEditorKeepsPending(cardPages, jumped, overBudget, faulted)) return;
        pickerEditorCard = null; pickerEditorDeadline = 0;
    }
    internal static bool PickerCanStart => ready && !sceneWaiting && failure.Length == 0 && NativeResultsUI.CanStart
        && LocalLadder.Screen != "Starting" && LocalLadder.Screen != "Playing"
        && !NativeDeckPickerGuide.Open;
    // Play and the #28 REMATCH button: the same validated start; a rematch keeps the last match's NPC and deck.
    internal static void StartPicked(bool rematch)
    {
        try
        {
            if (!PickerCanStart) return;
            var tray = UnityEngine.Object.FindFirstObjectByType<DeckPickerTrayDisplay>();
            var native = tray?.GetSelectedCollectionDeck();
            selected = "";
            var local = ValidateNative(native);
            selected = native.ID + "|" + native.Name + "|" + native.HeroCardID + "|" + string.Join(",", native.GetCardsWithCardID().OrderBy(id => id));
            LocalCustomDeck custom = Profile.GetDraft(native.ID);
            // 改动49: the second gate is the picker's one start decision: the same gate, the same refusal text and the
            // same disabled state the entry shows, so StartPicked keeps no completeness judgment of its own.
            if (custom != null) {
                var gate = NativeUIProjection.PickerDeckGateFor(Profile, true, custom);
                IReadOnlyList<string> missing = null;
                if (gate == NativeUIProjection.PickerDeckGate.MissingCards) {
                    try { missing = Profile.MissingDeckCards(custom.Id); }
                    catch (ArgumentException) { }
                    catch (InvalidOperationException) { }
                }
                // 改动56: the refusal names the reason: a missing copy says how many and which, a format-refused card
                // says the format refuses it. The deck's cards and the save's format are read, never judged, here.
                string refusal = NativeUIProjection.PickerStartRefusal(gate, custom.Name, missing, custom.Cards, Profile.PrefersWild);
                if (refusal != null) {
                    // 改动71: the popup's acquire answer needs the open deck, so the refusal passes its id along.
                    ShowPickerStartRefusal(refusal, gate, missing, custom.Id);
                    return;
                }
            }
            if (custom != null)
                NativeUIProjection.ValidateCustomSelection(native.ID, custom.Hero, custom.Cards.ToArray(),
                    // Wild-admitted cards are owned by the Wild channel at deck start, not by the ledger (LocalProfile.WildDeckOwnedCount).
                    NativeBaseHero(native), native.GetCardsWithCardID().ToArray(), NativeUIProjection.StartOwned(Profile, custom.Cards));
            lastSelectedId = native.ID;
            bool casual = NativeUIProjection.CasualPlayMode;
            log.LogInfo((rematch ? "NATIVE_PICKER_REMATCH " : "NATIVE_PICKER_START ") + selected + (casual ? " mode=Casual" : ""));
            LocalLadder.StartSelected(LocalDeckRecord.KeyFor(custom != null, native.ID, local.Id), local, custom != null,
                nativeMatchmaking: true, rematch: rematch, casual: casual);
        }
        catch (Exception error) { Fail(error); }
    }

    // 改动55: the missing-copy refusal is the picker's keyboard dialog. The projection names the default focus (the
    // acquire entry) and the Enter action; the native AlertPopup then owns both keys: Enter presses the focused acquire
    // button and Esc answers CANCEL because m_keyboardEscIsCancel is set. 改动71: that acquire answer fills one copy of
    // the card the popup names and rewrites this same popup's body from the deck's missing rows, so a completed card
    // leaves the list without closing or reopening it; the popup closes only when nothing is missing any more. A gate
    // with no acquire target keeps the plain OK popup, so an illegal deck gains no fake fix.
    private static void ShowPickerStartRefusal(string refusal, NativeUIProjection.PickerDeckGate gate,
        IEnumerable<string> missing, long deckId)
    {
        var dialog = NativeUIProjection.PickerRefusalDialogFor(gate, missing, Profile);
        // 改动73: the body names, per row, which missing card has a craft entry the save can pay for; the label is the
        // projection's decision, so a Core card or a craft the dust cannot pay for never shows the way to craft it.
        // 改动82: the popup opens already marked on the row Enter crafts, not only after the first Tab. The mark is the
        // same default target AcquireMissingCopyForPopup takes when the cycle has not moved, so the body and Enter never disagree.
        // 改动86: the body follows the gate, not the dialog. A missing-card refusal always prints the decorated body, so a
        // deck whose dust pays no recipe still names the shortfall even though 改动85 gives it no ACQUIRE button.
        // 改动90: the body opens on the refusal's stable headline (no count, no card) so the head stays true after a craft
        // rewrites the rows below it; the refusal's own list and tally still come from MissingCardRefusal.
        string popupMessage = NativeUIProjection.PickerRefusalStableMessage(gate, refusal, missing);
        string body = gate == NativeUIProjection.PickerDeckGate.MissingCards
            ? NativeUIProjection.PickerRefusalCraftBody(popupMessage, missing, Profile,
                NativeUIProjection.PickerRefusalCraftTarget(Profile, missing))
            : refusal;
        var info = new AlertPopup.PopupInfo {
            m_headerText = NativeStrings.Get("GLUE_INCOMPLETE_DECK_HEADER", "Incomplete deck"),
            m_text = body,
            m_responseDisplay = dialog == null ? AlertPopup.ResponseDisplay.OK : AlertPopup.ResponseDisplay.CONFIRM_CANCEL
        };
        if (dialog == null) {
            info.m_keyboardEscIsCancel = NativeUIProjection.PickerRefusalEscapeFor(gate) == NativeUIProjection.PickerRefusalEscape.Close;
        } else {
            info.m_confirmText = NativeStrings.Get("GLUE_COLLECTION_DECK_ACQUIRE", "ACQUIRE");
            info.m_cancelText = NativeStrings.Get("GLOBAL_BUTTON_CLOSE", "CLOSE");
            info.m_keyboardEscIsCancel = true;
            info.m_responseCallback = (response, data) => {
                if (response != AlertPopup.Response.CONFIRM) return;
                if (dialog.KeyboardAction != NativeUIProjection.PickerRefusalActionAcquire) return;
                NativeUIProjection.PickerRefusalAcquire step;
                try { step = NativeUIProjection.AcquireMissingCopyForPopup(Profile, deckId, popupMessage, pickerRefusalCraftTarget); }
                catch (Exception error) { log.LogWarning("NATIVE_PICKER_ACQUIRE " + error.Message); return; }
                // A craft that cannot be paid keeps the row and the body exactly as they are, but it leaves no
                // acquire key behind: once the dust no longer pays for a single row (改动85 gates the button on that
                // same list when the popup opens), this answer must not stay armed as a key that does nothing (改动84).
                // 改动87: the popup closes through the one path that clears pickerRefusalInfo, so neither Enter nor
                // the ACQUIRE button can press again on a popup with no payable row.
                if (step == null || !step.Acquired) { HidePickerRefusal(info); return; }
                if (step.Close) {
                    // 改动72: the popup that just cleared the deck's last gap hands the keyboard back to the editing
                    // surface, toward the slot it completed, through the same return the 改动64 jumps already arm.
                    ArmPickerRefusalCloseReturn(deckId, step.CardId);
                    HidePickerRefusal(info);
                    return;
                }
                // 改动88: a craft can leave rows behind that the dust no longer pays for. The popup's ACQUIRE button was
                // set once at open, so a live one would still promise a craft and only close the popup when pressed,
                // against the 改动85/86 rule that a popup with no payable row offers no ACQUIRE. The answer re-asks the
                // projection what dialog the rows it left still give; no dialog closes the popup at once, through the same
                // return the 改动72 completion arms, so the keyboard lands back on the slot it just filled.
                var nextDialog = NativeUIProjection.PickerRefusalDialogFor(gate, step.Rows, Profile);
                if (nextDialog == null) { ArmPickerRefusalCloseReturn(deckId, step.CardId); HidePickerRefusal(info); return; }
                // 改动83: a craft that leaves gaps behind keeps this popup open and the keyboard on it. The target moves
                // on to the next payable row, so the next Enter does not hit the one just filled, and the body is rebuilt
                // once from the stable popup wording with that row marked - never from the body already printed.
                string nextTarget = NativeUIProjection.PickerRefusalCraftTargetAfterCraft(Profile, step.BeforeRows, step.Rows, step.CardId);
                pickerRefusalCraftTarget = nextTarget;
                pickerRefusalInfo = info;
                RefreshPickerRefusal(info, NativeUIProjection.PickerRefusalCraftBody(pickerRefusalMessage, step.Rows, Profile, nextTarget));
            };
            pickerRefusalInfo = info; pickerRefusalCraftTarget = null; pickerRefusalDeckId = deckId;
            pickerRefusalMessage = popupMessage;
        }
        DialogManager.Get()?.ShowPopup(info);
    }

    // 改动71: the live popup for this refusal, found through the dialog manager and matched by info instance, so a
    // rewritten body lands on the instance the player is looking at and never on a copy queued for a later ShowPopup.
    private static AlertPopup OpenPickerRefusal(AlertPopup.PopupInfo info)
    {
        try {
            var popup = Field(DialogManager.Get(), "m_currentDialog") as AlertPopup;
            return popup != null && ReferenceEquals(popup.GetInfo(), info) ? popup : null;
        } catch (Exception error) { log.LogWarning("NATIVE_PICKER_ACQUIRE_LOOKUP " + error.Message); return null; }
    }
    private static void RefreshPickerRefusal(AlertPopup.PopupInfo info, string text)
    {
        info.m_text = text;
        var popup = OpenPickerRefusal(info);
        if (popup == null) return;
        try {
            var body = AccessTools.Field(typeof(AlertPopup), "m_text")?.GetValue(popup) as Component;
            ProfileFormKit.SetText(body, text);
            ProfileFormKit.UpdateNow(body);
        } catch (Exception error) { log.LogWarning("NATIVE_PICKER_ACQUIRE_TEXT " + error.Message); }
    }
    // 改动72: the popup's last acquire closed it and the keyboard belongs back on the editing surface. The return is
    // armed on the 改动64 state the collection jumps already use, so the editor's next pass focuses through that one
    // mechanism and its target is the projection's PickerRefusalCloseFocusCardId decision. A closing popup always names
    // the card it completed, so a missing deck id or card arms nothing.
    private static void ArmPickerRefusalCloseReturn(long deckId, string completedCardId)
    {
        if (deckId <= 0 || string.IsNullOrWhiteSpace(completedCardId)) return;
        missingMarkReturnCard = completedCardId;
        missingMarkReturnDeckId = deckId;
        missingMarkReturnPending = true;
        missingMarkReturnAway = true;
        missingMarkReturnFromPopup = true;
    }
    private static void HidePickerRefusal(AlertPopup.PopupInfo info)
    {
        pickerRefusalInfo = null;
        var popup = OpenPickerRefusal(info);
        try { popup?.Hide(); } catch (Exception error) { log.LogWarning("NATIVE_PICKER_ACQUIRE_HIDE " + error.Message); }
    }

    // Gated while a native presentation owns HUB input; stale receipt phases still do not block it.
    private static bool HomeButtonGate() => !NativeRewardUI.BlocksHome && !NativeAchievements.Active
        && !NativeProfileSelector.BlocksHome;
    private static bool HomePacks(Box __instance)
    {
        if (NativeRewardUI.BlocksHome || NativeAchievements.Active || NativeProfileSelector.BlocksHome) return false;
        if (!AtHome()) return true;
        __instance.FireButtonPressEvent(Box.ButtonType.OPEN_PACKS); return false;
    }
    private static bool AtHome() => active && ready && SceneMgr.IsInitialized() && SceneMgr.Get().GetMode() == SceneMgr.Mode.HUB;
    private static bool HomeModeHover(UIEvent __0) => !AtHome() || NativeHomeUI.ShowModeTooltip(Box.Get(), __0.GetElement());
    private static bool HomeModeOut(UIEvent __0) => !AtHome() || NativeHomeUI.HideModeTooltip(Box.Get(), __0.GetElement());
    private static void HomeStoreTooltip(StoreButton __instance) { if (AtHome()) NativeHomeUI.StoreTooltip(__instance); }
    // BoxScrollButton bypasses Box hover events when the retail mode feature is unavailable.
    private static bool HomeScrollHover(BoxScrollButton __instance) => !AtHome() || NativeHomeUI.ShowModeTooltip(Box.Get(), __instance);
    private static bool HomeScrollOut(BoxScrollButton __instance) => !AtHome() || NativeHomeUI.HideModeTooltip(Box.Get(), __instance);

    private static bool LocalHubStart()
    {
        if (!active) return true;
        var scene = SceneMgr.Get();
        var box = Box.Get();
        if (!ready || scene == null || box == null || CollectionManager.Get() == null || !CollectionManager.Get().IsFullyLoaded())
        {
            Fail(new InvalidOperationException("Local HUB dependencies were not ready"));
            return false;
        }
        if (boundHubBox != box)
        {
            if (boundHubBox != null) boundHubBox.RemoveButtonPressListener(OnLocalHubButton);
            box.AddButtonPressListener(OnLocalHubButton);
            boundHubBox = box;
        }
        var download = GameDownloadManagerProvider.Get();
        log.LogInfo("NATIVE_HUB_NOTIFY mode=" + scene.GetMode() + " prev=" + scene.GetPrevMode()
            + " transition=" + scene.IsTransitioning() + " boxState=" + Field(box, "m_state")
            + " boxBusy=" + box.IsBusy() + " loggedIn=" + Network.IsLoggedIn()
            + " downloadReady=" + (download != null && download.IsReadyToPlay));
        scene.NotifySceneLoaded();
        target = SceneMgr.Mode.HUB; sceneBegan = Time.realtimeSinceStartup; sceneWaiting = scene.IsTransitioning();
        if (!sceneWaiting) State("SceneLoaded:HUB");
        NativeHomeUI.BeginHub();
        ConfigureHomeButtons(box, true);
        return false;
    }
    private static void OnLocalHubButton(Box.ButtonType button, bool tutorialPreview, object userData)
    {
        if (!AtHome() || tutorialPreview) return;
        NativeHomeControl control = button == Box.ButtonType.TRADITIONAL ? NativeHomeControl.Traditional
            : button == Box.ButtonType.COLLECTION ? NativeHomeControl.Collection
            : button == Box.ButtonType.OPEN_PACKS ? NativeHomeControl.OpenPacks
            : button == Box.ButtonType.ARENA ? NativeHomeControl.Arena
            : button == Box.ButtonType.STORE ? NativeHomeControl.Store
            : NativeHomeControl.Unsupported;
        NativeMenuTarget route = NativeMenuFlow.HomeRoute(control);
        if (route == NativeMenuTarget.Picker) Navigate(SceneMgr.Mode.TOURNAMENT);
        else if (route == NativeMenuTarget.Collection)
        {
            CollectionManager.Get().NotifyOfBoxTransitionStart();
            Navigate(SceneMgr.Mode.COLLECTIONMANAGER);
        }
        else if (route == NativeMenuTarget.Arena) Navigate(SceneMgr.Mode.DRAFT);
        else if (route == NativeMenuTarget.Pack) Navigate(SceneMgr.Mode.PACKOPENING);
        else if (route == NativeMenuTarget.LocalShop) { } // NativeShop raised this press after opening the local shop.
        else log.LogWarning("NATIVE_MENU unsupported home control blocked: " + button);
    }
    private static IEnumerable<CodeInstruction> CollectionExitOnlineCheck(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        MethodInfo original = Required(typeof(Network), "IsLoggedIn");
        MethodInfo replacement = Required(typeof(NativeUIProbe), nameof(CollectionExitLoggedIn));
        int replaced = 0;
        foreach (var instruction in code)
        {
            if (!instruction.Calls(original)) continue;
            instruction.opcode = System.Reflection.Emit.OpCodes.Call;
            instruction.operand = replacement;
            replaced++;
        }
        if (replaced != 1) throw new InvalidOperationException("Collection Exit login call-site changed: " + replaced);
        return code;
    }
    private static bool CollectionExitLoggedIn() => NativeMenuFlow.CollectionExitAllowed(
        Network.IsLoggedIn(), active, SceneMgr.Get().GetPrevMode() == SceneMgr.Mode.TOURNAMENT);
    private static bool PackDisconnect()
    {
        if (!active) return true;
        if (NativeMenuFlow.FatalPackDisconnectReturnsHome(replayRunning)) Navigate(SceneMgr.Mode.HUB);
        else log.LogWarning("NATIVE_MENU kept active pack reveal on disconnect callback");
        return false;
    }
    private static void RefreshHomeButtons(Box __instance) => ConfigureHomeButtons(__instance, false);
    private static void ConfigureHomeButtons(Box __instance, bool report)
    {
        if (!AtHome() || __instance == null) return;
        __instance.DisableAllButtons();
        __instance.SetBoxButtonInteractions(true, __instance.m_PlayButton, true);
        __instance.SetBoxButtonInteractions(NativeArena.HomeEntryAvailable, __instance.m_ArenaButton, true);
        __instance.SetButtonEnabled(true, __instance.m_OpenPacksButton);
        __instance.SetButtonEnabled(true, __instance.m_CollectionButton);
        NativeHiddenEntries.Apply(__instance);
        NativeHomeUI.RefreshDrawer(__instance, Profile.UnopenedPacks, message => log.LogInfo(message));
        NativeShop.RefreshHomeStore();
        if (report) log.LogInfo("NATIVE_MENU home enabled=TRADITIONAL,ARENA,OPEN_PACKS,COLLECTION; unsupported modes disabled with backlog tooltips; journal hidden");
    }

    // 改动46: reports whether the transition really started, so a caller that arms state for the destination scene (the
    // picker's pending editor card) can tell a refused navigation from a queued one.
    public static bool Navigate(SceneMgr.Mode mode)
    {
        try
        {
            if (!ready || sceneWaiting || replayRunning || LocalLadder.Screen == "Playing" || LocalLadder.Screen == "Starting") return false;
            mode = NativeArena.NavigationTarget(mode);
            if (!NativeResultsUI.CanNavigate(mode == SceneMgr.Mode.HUB)) return false;
            if (mode != SceneMgr.Mode.HUB && mode != SceneMgr.Mode.PACKOPENING && mode != SceneMgr.Mode.COLLECTIONMANAGER && mode != SceneMgr.Mode.TOURNAMENT && mode != SceneMgr.Mode.DRAFT)
                throw new ArgumentException("Unsupported native UI target");
            // Arena refused (its notice is up): from HUB stay put; from anywhere else (the post-game route) go home, never strand.
            if (mode == SceneMgr.Mode.DRAFT && !NativeArena.PrepareScene())
            {
                if (SceneMgr.Get().GetMode() == SceneMgr.Mode.HUB) return false;
                mode = SceneMgr.Mode.HUB;
            }
            if (mode == SceneMgr.Mode.PACKOPENING)
            {
                if (Profile.PackRevealPending) RememberPendingReceipt();
                else { receipt = null; receiptSequence = 0; receiptPacks = 0; }
                packStartHash = Hash(); packCommitHash = ""; replayArmed = true; doneAcknowledged = false;
                armedPack = null; revealDirector = null; massBoosterFed = false;
                PublishBoosters();
            }
            else replayArmed = false;
            if (mode == SceneMgr.Mode.TOURNAMENT)
            {
                PublishMedal();
                if (lastSelectedId != 0) Options.Get().SetLong(Option.LAST_CUSTOM_DECK_CHOSEN, lastSelectedId);
            }
            target = mode; sceneWaiting = true; sceneBegan = Time.realtimeSinceStartup;
            State("Loading:" + mode);
            var transition = new JobDefinition("NativeUI.StageScene", StageScene(mode), Array.Empty<IJobDependency>());
            if (SplashScreen.Get() != null)
                Processor.QueueJob("NativeUI.HideSplash", SplashScreen.Get().Hide(transition), Array.Empty<IJobDependency>());
            else Processor.QueueJob(transition);
            return true;
        }
        catch (Exception error) { Fail(error); return false; }
    }
    // Leaves a scene that never finished loading through the client's own navigation: retail itself calls SetNextMode(HUB)
    // mid-load when Arena turns out disabled (DraftDisplay.OnNetCacheReady, DraftManager.OnError). Null, or why it cannot.
    internal static string LeaveStuckScene(SceneMgr.Mode stuck, SceneMgr.Mode destination)
    {
        if (!ready || failure.Length != 0) return "native UI is not ready";
        if (!SceneMgr.IsInitialized()) return "SceneMgr is missing";
        var scene = SceneMgr.Get();
        if (scene.GetMode() != stuck) return "the scene is " + scene.GetMode();
        if (scene.IsModeRequested(SceneMgr.Mode.FATAL_ERROR)) return "a fatal error is pending";
        if (scene.GetNextMode() != SceneMgr.Mode.INVALID) return "the client already requested " + scene.GetNextMode();
        target = destination; sceneWaiting = true; sceneBegan = Time.realtimeSinceStartup;
        State("Leaving:" + stuck + "->" + destination);
        scene.SetNextMode(destination);
        return null;
    }
    private static IEnumerator<IAsyncJobResult> StageScene(SceneMgr.Mode mode)
    {
        try { SceneMgr.Get().SetNextMode(mode); }
        catch (Exception error) { Fail(error); }
        yield break;
    }
    private static bool FakePack(ref bool __result) { if (!active) return true; __result = replayArmed; return false; }
    private static bool FakeCount(ref int __result)
    {
        if (!active) return true;
        __result = NativeUIProjection.ProjectedPackCount(Profile.UnopenedPacks, Profile.PendingPacks.Count, replayRunning);
        return false;
    }
    private static bool BeforeOpen(PackOpening __instance, UnopenedPack __0, int __1, out int __state)
    {
        __state = 0;
        if (!active) return true;
        if (!NativeResultsUI.CanStart) return false;
        try
        {
            if (!ready || !replayArmed || replayRunning || __instance != armedPack || __1 < 1 || __1 > LocalProfile.MassPackLimit)
                throw new InvalidOperationException("Native pack transaction was not armed for 1-" + LocalProfile.MassPackLimit + " packs");
            bool resumed = Profile.PackRevealPending;
            if (__0 == null) throw new InvalidOperationException("Native opening pack missing");
            int boosterId = __0.GetBoosterId();
            string packType = NativeUIProjection.PackTypeForBooster(boosterId)
                ?? throw new InvalidOperationException("Unknown native booster ID: " + boosterId);
            int beforePacks = Profile.UnopenedPacks, beforeSequence = Profile.PackSequence, beforeGold = Profile.StoredGoldBalance;
            var beforeCollection = PackOwnership();
            // A pending reveal resumes whole (one pack or a mass batch), whatever the gesture picked up.
            if (!resumed && __1 > 1 && !NativeUIProjection.MassOpenable(boosterId, resumed))
                throw new InvalidOperationException("Mass opening is not available for pack type " + packType);
            var batch = Profile.BeginNativePacks(resumed ? Profile.LastPack.PackType : packType, resumed ? 1 : __1);
            LocalPackResult committed = batch[batch.Count - 1];
            receiptPacks = batch.Count;
            receipt = NativeUIProjection.PendingReceipt(batch);
            receiptSequence = Profile.PackSequence;
            var cards = (List<NetCache.BoosterCard>)Field(__instance, "m_fakeBoosterCards");
            cards.Clear();
            foreach (var card in batch.SelectMany(pending => pending.Cards)) __instance.AddFakeBoosterCard(card.Id, (TAG_PREMIUM)card.Premium);
            if (!NativeUIProjection.BatchReceipt(cards.Select(card => LocalPackCard.ReceiptKey(card.Def.Name, (int)card.Def.Premium)).ToArray(), receiptPacks).SequenceEqual(receipt))
                throw new InvalidOperationException("Committed native receipt was not installed exactly");
            var grants = NativeUIProjection.NewGrantCounts(batch.SelectMany(pack => pack.Cards));
            if (resumed)
            {
                if (Profile.UnopenedPacks != beforePacks || Profile.PackSequence != beforeSequence || Profile.StoredGoldBalance != beforeGold
                    || !PackOwnership().OrderBy(pair => pair.Key).SequenceEqual(beforeCollection.OrderBy(pair => pair.Key)))
                    throw new InvalidOperationException("Pending native receipt resume changed durable economy");
            }
            else
            {
                if (Profile.UnopenedPacks != beforePacks - batch.Count || Profile.PackSequence != beforeSequence + batch.Count
                    || Profile.StoredGoldBalance != checked(beforeGold + batch.Sum(pack => pack.Cards.Sum(card => card.DuplicateGold))) || !Profile.PackRevealPending)
                    throw new InvalidOperationException("Native pack transaction durable delta mismatch");
                NativeUIProjection.ValidatePackOwnership(beforeCollection, PackOwnership(), grants);
            }
            if (!Profile.PackRevealPending || receiptSequence != Profile.PackSequence
                || !NativeUIProjection.PendingReceipt(Profile.PendingPacks).SequenceEqual(receipt))
                throw new InvalidOperationException("Native pending receipt identity mismatch");
            revealDirector = Field(__instance, "m_director") as PackOpeningDirector
                ?? throw new InvalidOperationException("Native replay director missing before animation");
            // Fake OpenBooster skips retail's SetNumPacksOpened; establish the native mode before its coroutine starts.
            if (receiptPacks >= 2) revealDirector.SetNumPacksOpened(receiptPacks);
            massPageReceipt = null; massPageReady = false; massRevealAllStarted = false;
            replayRunning = true; massBoosterFed = false; massHighlightsFinished = false; massSummaryDismissed = false; doneAcknowledged = false; replayBegan = Time.realtimeSinceStartup;
            packCommitHash = Hash();
            transactionFacts = "mode=" + (resumed ? "resume" : "new") + ";opened=" + batch.Count + ";packs=" + beforePacks + "->" + Profile.UnopenedPacks
                + ";sequence=" + beforeSequence + "->" + Profile.PackSequence + ";storedGold=" + beforeGold + "->" + Profile.StoredGoldBalance
                + ";displayGold=" + Profile.Gold
                + ";pending=" + Profile.PackRevealPending + ";requestedBooster=" + boosterId + ";packType=" + committed.PackType;
            liveGrantProof = resumed ? "resume=bootstrap ownership already projected"
                : "newGrants=refreshing:" + string.Join(",", grants.OrderBy(pair => pair.Key).Select(pair => pair.Key + ":+" + pair.Value));
            if (!resumed) AddNativeGrants(grants);
            RefreshCosmetics();
            PublishBoosters();
            State(resumed ? "Revealing:resumed pending receipt" : batch.Count == 1 ? "Revealing:committed one pack" : "Revealing:committed " + batch.Count + " packs");
            __state = FairPackRules.NativeBoosterId(committed.PackType);
            return true;
        }
        catch (Exception error) { Fail(error); return false; }
    }
    private static void OpenedPackType(int __state, ref int ___m_lastOpenedBoosterId, ref int ___m_packOpeningId)
    {
        if (__state == 0) return;
        // Native fake opening hard-codes Legacy before its delayed director coroutine runs.
        ___m_lastOpenedBoosterId = __state;
        ___m_packOpeningId = __state;
    }
    private static Dictionary<string, int> PackOwnership() => Profile.StoredOwnedCards.ToDictionary(
        card => LocalPackCard.ReceiptKey(card.Id, card.Premium), card => card.Count, StringComparer.Ordinal);
    private static void AddNativeGrants(IReadOnlyDictionary<string, int> grants)
    {
        var manager = CollectionManager.Get() ?? throw new InvalidOperationException("Native collection unavailable during pack commit");
        var rewards = NativeUIProjection.PackGrantDeltas(Profile, grants,
            (id, premium) => manager.GetOwnedCount(id, (TAG_PREMIUM)premium))
            .Select(card => new CardRewardData(card.Id, (TAG_PREMIUM)card.Premium, card.Count)).ToList();
        if (rewards.Count != 0) manager.AddCardRewards(rewards, true);
        var verified = new List<string>();
        foreach (var pair in grants.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var card = LocalPackCard.FromKey(pair.Key);
            int expected = Math.Max(Profile.StoredOwnedCount(card.Id, card.Premium), Profile.OwnedCount(card.Id, card.Premium));
            int actual = manager.GetOwnedCount(card.Id, (TAG_PREMIUM)card.Premium);
            if (actual != expected) throw new InvalidOperationException("Native collection refresh mismatch: " + pair.Key);
            verified.Add(pair.Key + ":+" + pair.Value + "=" + actual);
        }
        ReprojectCraftingDecks(grants.Keys.Select(key => LocalPackCard.FromKey(key).Id), true);
        liveGrantProof = rewards.Count == 0 ? "newGrants=none;duplicatesOnly=true" : "newGrants=" + string.Join(",", verified);
    }
    // Premium copies granted at settlement/reconcile; per version, add-only.
    private static object premiumDeckLedger;
    internal static void AddNativePremiumGrants()
    {
        var manager = CollectionManager.Get() ?? throw new InvalidOperationException("Native collection unavailable for premium grants.");
        var deltas = NativeUIProjection.PremiumGrantDeltas(Profile.OwnedCards,
            (id, premium) => manager.GetOwnedCount(id, (TAG_PREMIUM)premium), Heroes.Contains);
        if (deltas.Count > 0) manager.AddCardRewards(deltas.Select(delta => new CardRewardData(delta.Id, (TAG_PREMIUM)delta.Premium, delta.Count)).ToList(), true);
        foreach (var delta in deltas)
            if (manager.GetOwnedCount(delta.Id, (TAG_PREMIUM)delta.Premium) < Profile.OwnedCount(delta.Id, delta.Premium))
                throw new InvalidOperationException("Native premium refresh mismatch: " + delta.Id + "/" + delta.Premium);
        // Refresh only newly projected versions, in quality order, including load-time catch-up.
        foreach (var delta in deltas.Where(delta => NativeUIProjection.ShouldRefreshPremiumDecks(Profile, delta.Id, delta.Premium))
            .OrderBy(delta => LocalCrafting.PremiumQuality(delta.Premium)))
            RefreshUpgradedDecks(delta.Id, delta.Premium, 0);
        // A zero-copy mastery grant changes saved slots even when native already owns every reward copy.
        if (!ReferenceEquals(premiumDeckLedger, Profile.LedgerIdentity)) {
            ReprojectCraftingDecks(Profile.ProgressionCards.Select(card => card.Id), true);
            premiumDeckLedger = Profile.LedgerIdentity;
        }
    }
    private static bool BeforeDone(PackOpeningDirector __instance)
    {
        if (!active) return true;
        try
        {
            bool directorMatches = ReferenceEquals(__instance, revealDirector);
            if (!replayRunning || !directorMatches || doneAcknowledged) return false;
            if (receiptPacks >= 2)
            {
                if (!replayRunning || !directorMatches || !massBoosterFed || !__instance.IsMassPackOpening())
                    throw new InvalidOperationException("Native mass highlights were not armed for this director");
                // Continue already proved the final page, then destroyed its actors. Never re-read that empty list.
                if (massHighlightsFinished)
                {
                    if (__instance.IsDoneButtonShown) __instance.HideCardsAndDoneButton();
                    return false;
                }
                // A visible Done is a highlight advance, never permission to clear a 5N receipt.
                if (!__instance.IsDoneButtonShown) return true;
                __instance.MassPackOpeningContinuePressed();
                return false;
            }
            if (!__instance.IsDoneButtonShown) return false;
            ValidateRevealedActors(__instance, true);
            Profile.CompleteNativePackReveal(receiptSequence, receipt);
            doneAcknowledged = true;
            State("RevealAcknowledged:pending receipt cleared");
            return true;
        }
        catch (Exception error) { Fail(error); return false; }
    }
    private static void ValidateRevealedActors(PackOpeningDirector director, bool advanceShown)
    {
        var hidden = Field(director, director.IsMassPackOpening() ? "m_massPackOpeningHiddenCards" : "m_hiddenCards");
        var cards = (Field(hidden, "m_cards") as IEnumerable)?.Cast<PackOpeningCard>().Where(card => card != null).ToArray();
        string[] actorIds = cards?.Select(card => LocalPackCard.ReceiptKey(card.GetActor()?.GetEntityDef()?.GetCardId(),
            (int)(card.GetActor()?.GetPremium() ?? TAG_PREMIUM.NORMAL))).ToArray();
        bool[] revealed = cards?.Select(card => card.IsRevealed()).ToArray();
        if (!NativeUIProjection.CanAcknowledgePackReveal(active, replayRunning, advanceShown,
            ReferenceEquals(director, revealDirector), receipt, actorIds, revealed, doneAcknowledged, director.IsMassPackOpening() ? massPageReceipt : null))
            throw new InvalidOperationException("Native advance did not prove the exact five revealed page actors with matching premiums and quantities");
    }
    // Capture the actual dequeued list at the attach boundary, before actors can diverge from it.
    private static void CaptureMassPage(object __instance, List<NetCache.BoosterCard> __0)
    {
        if (!active || !replayRunning || !ReferenceEquals(__instance, Field(revealDirector, "m_massPackOpeningHiddenCards"))) return;
        massPageReady = false;
        massRevealAllStarted = false;
        massPageReceipt = __0?.Select(card => LocalPackCard.ReceiptKey(card.Def.Name, (int)card.Def.Premium)).ToArray();
        if (!NativeUIProjection.ReceiptContainsPage(receipt, massPageReceipt))
            Fail(new InvalidOperationException("Native dequeued highlight page does not belong to the committed receipt"));
    }
    // Called inside MoveNext after native EnableReveal, after the yielded 0.5-second delay.
    private static void EnableMassPageReveal(HiddenCards hidden)
    {
        hidden.EnableReveal();
        if (active && replayRunning && ReferenceEquals(hidden, Field(revealDirector, "m_massPackOpeningHiddenCards"))
            && !massHighlightsFinished && massPageReceipt != null)
            massPageReady = true;
    }
    private static void AttachMassPage(Game.PackOpening.MassPackOpeningHiddenCards hidden, List<NetCache.BoosterCard> cards)
    {
        CaptureMassPage(hidden, cards);
        hidden.AttachMassPackOpeningHighlightCards(cards);
    }
    private static PackOpeningCard[] MassPageCards(PackOpeningDirector director)
    {
        var hidden = Field(director, "m_massPackOpeningHiddenCards");
        return (Field(hidden, "m_cards") as IEnumerable)?.Cast<PackOpeningCard>().Where(card => card != null).ToArray();
    }
    private static bool MassPageInputReady(PackOpeningDirector director)
    {
        return replayRunning && ReferenceEquals(director, revealDirector) && massBoosterFed
            && massPageReady && !massHighlightsFinished && !doneAcknowledged;
    }
    private static bool BeforeMassRevealAll(PackOpeningDirector __instance)
    {
        if (!active) return true;
        if (!MassPageInputReady(__instance) || massRevealAllStarted) return false;
        var cards = MassPageCards(__instance);
        if (cards == null || cards.Length != 5 || cards.Any(card => !card.IsReady()) || cards.All(card => card.IsRevealed())) return false;
        massRevealAllStarted = true;
        return true;
    }
    private static bool BeforeMassRevealRandom(PackOpeningDirector __instance)
    {
        return !active || (MassPageInputReady(__instance) && !massRevealAllStarted);
    }
    // Continue destroys the actors before checking the remaining queue. Prove the current group first.
    private static bool BeforeMassContinue(PackOpeningDirector __instance)
    {
        if (!active) return true;
        try
        {
            if (!replayRunning || receiptPacks < 2 || !massBoosterFed || massHighlightsFinished
                || !ReferenceEquals(__instance, revealDirector) || !__instance.IsMassPackOpening()) return false;
            if (!massPageReady) return false;
            var cards = MassPageCards(__instance);
            if (cards == null || cards.Length != 5 || cards.Any(card => !card.IsRevealed())) return false;
            ValidateRevealedActors(__instance, true);
            var remaining = Field(__instance, "m_highlights") as Queue<List<NetCache.BoosterCard>>
                ?? throw new InvalidOperationException("Native mass highlight queue missing");
            massPageReady = false;
            massPageReceipt = null;
            massHighlightsFinished = remaining.Count == 0;
            if (__instance.IsDoneButtonShown) __instance.HideCardsAndDoneButton();
            return true;
        }
        catch (Exception error) { Fail(error); return false; }
    }
    // Mouse/touch can drive the widget animation directly; PressDoneButton's bool only covers the keyboard path.
    private static bool BeforeMassSummaryEvent(PackOpeningDirector __instance, string __0)
    {
        if (!active || __0 != "HIDE_MPO_SUMMARY") return true;
        if (!replayRunning || !ReferenceEquals(__instance, revealDirector) || !massBoosterFed
            || !massHighlightsFinished || massSummaryDismissed || doneAcknowledged || !__instance.IsMassPackOpening()) return false;
        massSummaryDismissed = true;
        return true;
    }
    // The summary's hide event follows its Done animation; actor highlights alone never settle a batch.
    private static bool BeforeMassDone(PackOpeningDirector __instance)
    {
        if (!active) return true;
        try
        {
            bool directorMatches = ReferenceEquals(__instance, revealDirector);
            if (!replayRunning || !directorMatches || doneAcknowledged) return false;
            var summary = Field(__instance, "m_massPackOpeningSummary");
            string[] shown = (Field(summary, "m_cards") as List<NetCache.BoosterCard>)?.Select(card => LocalPackCard.ReceiptKey(card.Def.Name, (int)card.Def.Premium)).ToArray();
            int packs = Field(summary, "m_numPacksOpened") is int count ? count : 0;
            if (!NativeUIProjection.CanAcknowledgeMassReveal(active, replayRunning, __instance.IsMassPackOpening(), directorMatches,
                receipt, receiptPacks, shown, packs, doneAcknowledged, massBoosterFed && massHighlightsFinished && massSummaryDismissed))
                throw new InvalidOperationException("Native mass Done did not prove the completed batch summary");
            Profile.CompleteNativePackReveal(receiptSequence, receipt);
            doneAcknowledged = true;
            State("RevealAcknowledged:pending batch of " + packs + " cleared");
            return true;
        }
        catch (Exception error) { Fail(error); return false; }
    }
    // Replace the call in OpenBooster: Mono may inline the tiny native iterator factory before a prefix can run.
    private static IEnumerable<CodeInstruction> PackCoroutineCall(IEnumerable<CodeInstruction> instructions)
    {
        return ReplacePackCall(instructions, Required(typeof(PackOpening), "OnFakeBoosterOpened"), nameof(SelectPackCoroutine));
    }
    private static IEnumerator SelectPackCoroutine(PackOpening pack)
    {
        if (active && replayRunning && receiptPacks >= 2 && pack == armedPack)
        {
            log.LogInfo("NATIVE_PACK mass coroutine selected packs=" + receiptPacks);
            return MassBoosterOpened(pack, receiptPacks);
        }
        // Single packs and inactive probes retain the unpatched native fake coroutine.
        return (IEnumerator)Required(typeof(PackOpening), "OnFakeBoosterOpened").Invoke(pack, null);
    }
    private static MethodInfo MassPageMoveNext() =>
        AccessTools.EnumeratorMoveNext(Required(typeof(PackOpeningDirector), "NewHighlightsReadyImpl"))
            ?? throw new MissingMethodException("PackOpeningDirector.NewHighlightsReadyImpl.MoveNext");
    private static IEnumerable<CodeInstruction> MassPageCalls(IEnumerable<CodeInstruction> instructions)
    {
        var code = ReplacePackCall(instructions,
            Required(typeof(Game.PackOpening.MassPackOpeningHiddenCards), "AttachMassPackOpeningHighlightCards"), nameof(AttachMassPage));
        return ReplacePackCall(code, Required(typeof(HiddenCards), "EnableReveal"), nameof(EnableMassPageReveal));
    }
    private static IEnumerable<CodeInstruction> ReplacePackCall(IEnumerable<CodeInstruction> instructions, MethodInfo original, string replacement)
    {
        var code = instructions.ToList();
        int replaced = 0;
        foreach (var instruction in code)
        {
            if (!instruction.Calls(original)) continue;
            // Mutate in place to retain branch labels and exception boundaries.
            instruction.opcode = System.Reflection.Emit.OpCodes.Call;
            instruction.operand = Required(typeof(NativeUIProbe), replacement);
            replaced++;
        }
        if (replaced != 1) throw new InvalidOperationException("Native pack call-site changed: " + original.Name + " count=" + replaced);
        return code;
    }
    private static void VerifyPackHooks(Harmony harmony)
    {
        var open = Required(typeof(PackOpening), "OpenBooster", new[] { typeof(UnopenedPack), typeof(int) });
        var finished = Required(typeof(PackOpening), "OnDirectorFinished");
        var expected = new[] {
            (open, nameof(BeforeOpen), "prefix"), (open, nameof(OpenedPackType), "postfix"), (open, nameof(PackCoroutineCall), "transpiler"),
            (MassPageMoveNext(), nameof(MassPageCalls), "transpiler"),
            (Required(typeof(PackOpeningDirector), "FinishPackOpen"), nameof(BeforeDone), "prefix"),
            (Required(typeof(PackOpeningDirector), "FinishMassPackOpen"), nameof(BeforeMassDone), "prefix"),
            (Required(typeof(PackOpeningDirector), "MassPackOpeningContinuePressed"), nameof(BeforeMassContinue), "prefix"),
            (Required(typeof(PackOpeningDirector), "MassPackOpeningRevealAllPressed"), nameof(BeforeMassRevealAll), "prefix"),
            (Required(typeof(PackOpeningDirector), "MassPackOpeningRevealRandomCard"), nameof(BeforeMassRevealRandom), "prefix"),
            (Required(typeof(PackOpeningDirector), "HandleMassPackOpeningSummaryEvent"), nameof(BeforeMassSummaryEvent), "prefix"),
            (finished, nameof(BeforeReplayFinished), "prefix"), (finished, nameof(ReplayFinished), "postfix")
        };
        foreach (var hook in expected)
        {
            var info = Harmony.GetPatchInfo(hook.Item1);
            var patches = hook.Item3 == "prefix" ? info?.Prefixes : hook.Item3 == "postfix" ? info?.Postfixes : info?.Transpilers;
            if (patches == null || !patches.Any(patch => patch.owner == harmony.Id && patch.PatchMethod == Required(typeof(NativeUIProbe), hook.Item2)))
                throw new InvalidOperationException("Native pack hook did not bind: " + hook.Item1.Name + "/" + hook.Item2);
        }
        log.LogInfo("NATIVE_PACK hook check OK: OpenBooster coroutine call=1; mass MoveNext attach=1 enable=1; guards=" + expected.Length);
    }
    private static IEnumerator MassBoosterOpened(PackOpening pack, int packs)
    {
        float deadline = Time.realtimeSinceStartup + 15f;
        yield return new WaitForSeconds(0.5f);
        while (true)
        {
            bool loaded;
            try
            {
                if (pack == null || pack != armedPack || !replayRunning) yield break;
                var director = Field(pack, "m_director") as PackOpeningDirector;
                loaded = director != null && Field(director, "m_massPackOpeningHighlights") != null
                    && Field(director, "m_massPackOpeningSummary") != null;
            }
            catch (Exception error) { Fail(error); yield break; }
            if (Time.realtimeSinceStartup >= deadline) { Fail(new TimeoutException("Native mass pack opening widgets did not load within 15 seconds")); yield break; }
            if (loaded) break;
            yield return null;
        }
        FeedMassBooster(pack, packs);
    }
    private static void FeedMassBooster(PackOpening pack, int packs)
    {
        try
        {
            if (pack == null || pack != armedPack || !replayRunning) return;
            if (!active || !ready || !replayArmed || packs < 2 || packs != receiptPacks || massBoosterFed)
                throw new InvalidOperationException("Native mass pack feed was not armed for the committed batch");
            var director = Field(pack, "m_director") as PackOpeningDirector;
            if (director == null || !ReferenceEquals(director, revealDirector)) throw new InvalidOperationException("Mass director changed");
            if (Field(director, "m_massPackOpeningHighlights") == null || Field(director, "m_massPackOpeningSummary") == null)
                throw new InvalidOperationException("Native mass pack opening widgets missing before feed");
            var center = Field(pack, "m_centerPack") as GameObject;
            if (center != null) { UnityEngine.Object.Destroy(center); AccessTools.Field(typeof(PackOpening), "m_centerPack").SetValue(pack, null); }
            var fake = (List<NetCache.BoosterCard>)Field(pack, "m_fakeBoosterCards");
            var cards = fake.ToList();
            if (!NativeUIProjection.BatchReceipt(cards.Select(card => LocalPackCard.ReceiptKey(card.Def.Name, (int)card.Def.Premium)).ToArray(), packs).SequenceEqual(receipt))
                throw new InvalidOperationException("Mass receipt not installed exactly");
            fake.Clear();
            director.SetNumPacksOpened(packs);
            director.OnBoosterOpened(cards, false);
            if (!director.IsMassPackOpening()) throw new InvalidOperationException("Native mass flow did not start");
            director.Play((int)Field(pack, "m_lastOpenedBoosterId"), 1f, (int)Field(pack, "m_packOpeningId"));
            AccessTools.Field(typeof(PackOpening), "m_autoOpenPending").SetValue(pack, false);
            massBoosterFed = true;
            log.LogInfo("NATIVE_PACK mass reveal packs=" + packs + " cards=" + cards.Count);
        }
        catch (Exception error) { Fail(error); }
    }
    private static void MassOpenableOnly(UnopenedPack __0, ref bool __result)
    {
        if (active && __result && __0 != null && !NativeUIProjection.MassOpenable(__0.GetBoosterId(), Profile.PackRevealPending)) __result = false;
    }
    private static void RememberPendingReceipt()
    {
        var packs = Profile.PendingPacks;
        receipt = NativeUIProjection.PendingReceipt(packs);
        receiptPacks = packs.Count;
        receiptSequence = Profile.PackSequence;
    }
    private static bool BeforeReplayFinished(object __0, ref bool __state)
    {
        __state = false;
        var disposition = NativeUIProjection.PackCompletion(active, replayRunning,
            ReferenceEquals(__0, revealDirector), doneAcknowledged);
        if (disposition == PackCompletionDisposition.Passthrough) return true;
        if (disposition == PackCompletionDisposition.Ignore) return false;
        if (disposition == PackCompletionDisposition.Fail)
        {
            Fail(new InvalidOperationException("Native director finished without durable Done acknowledgement"));
            return false;
        }
        __state = true;
        return true;
    }
    private static void ReplayFinished(bool __state)
    {
        if (!__state) return;
        massPageReceipt = null; massPageReady = false; massRevealAllStarted = false;
        replayRunning = false; massBoosterFed = false; replayArmed = true; armedPack = null; revealDirector = null;
        PublishBoosters();
        State("RevealComplete:ready for next pack");
    }
    private static int onboardingReads, onboardingUnseen, dkReads;
    private static string lastUnseen;
    private static readonly List<string> dkShown = new List<string>();
    internal static object TipsState() => new Dictionary<string, object>
    {
        ["onboardingReads"] = onboardingReads, ["onboardingUnseen"] = onboardingUnseen,
        ["lastUnseen"] = lastUnseen, ["dkReads"] = dkReads, ["dkShown"] = dkShown.ToArray(), ["dkSeenMask"] = Profile?.SeenDeathKnightTips ?? 0
    };
    private static bool DeathKnightTipSeen(GameSaveKeySubkeyId __0, ref bool __result)
    {
        if (!IsolatedLaunch || Profile == null) return true;
        string name = __0.ToString();
        int bit = NativeUIProjection.DeathKnightTipBit(name);
        if (bit < 0) return true;
        dkReads++;
        __result = Profile.SeenDeathKnightTip(bit);
        if (!__result && !dkShown.Contains(name)) dkShown.Add(name);
        return false;
    }
    private static bool MarkDeathKnightTipSeen(GameSaveKeySubkeyId __0)
    {
        if (!IsolatedLaunch || Profile == null) return true;
        int bit = NativeUIProjection.DeathKnightTipBit(__0.ToString());
        if (bit < 0) return true;
        try { Profile.MarkDeathKnightTipSeen(bit); }
        catch (Exception error) { log.LogWarning("NATIVE_UI DK tutorial flag not saved: " + error.Message); }
        return false;
    }
    private static bool OnboardingOption(Option option, ref bool val, ref bool __result)
    {
        string name = option.ToString();
        if (!NativeUIProjection.TryGetOnboardingOption(IsolatedLaunch, name, out bool value)) return true;
        onboardingReads++;
        if (!value && name != "IN_RANKED_PLAY_MODE") { onboardingUnseen++; lastUnseen = name; }
        val = value;
        __result = true;
        return false;
    }
    private static void EnsurePreference(GameSaveKeyId key)
    {
        var manager = GameSaveDataManager.Get();
        if (!manager.IsDataReady(key)) manager.ApplyGameSaveDataUpdate(new GameSaveDataUpdate { Tuple = new List<GameSaveKey> { new GameSaveKey { Id = (long)key } } });
    }
    private static void SaveLocal(GameSaveDataManager.SubkeySaveRequest request) => Invoke(GameSaveDataManager.Get(), "SaveSubkeyToLocalCache", request);
    private static bool Preferences(List<GameSaveKeyId> __0, GameSaveDataManager.OnRequestDataResponseDelegate __1)
    {
        if (!active) return true;
        bool valid = __0 != null && __0.Count > 0 && __0.All(k => NativeUIProjection.AllowedPreference(k.ToString()));
        if (valid) foreach (var key in __0) EnsurePreference(key);
        else Fail(new InvalidOperationException("Unknown preference request: " + string.Join(",", __0 ?? new List<GameSaveKeyId>())));
        callbacks.Enqueue(() => __1?.Invoke(valid)); return false;
    }
    private static bool SavePreferences(List<GameSaveDataManager.SubkeySaveRequest> __0, GameSaveDataManager.OnSaveDataResponseDelegate __1, ref bool __result)
    {
        if (!active) return true;
        bool valid = __0 != null && __0.Count > 0 && __0.All(r => r != null
            && NativeUIProjection.AllowedPreferenceSave(r.Key.ToString(), r.Subkey.ToString(), r.Long_Values));
        try
        {
            if (valid) foreach (var request in __0)
            {
                EnsurePreference(request.Key);
                // The mass-opening tooltip's "seen" flag lives in this save; a failed write only means it shows again next start.
                if (request.Key == GameSaveKeyId.PLAYER_FLAGS && request.Subkey == GameSaveKeySubkeyId.PLAYER_FLAGS_HAS_SEEN_MASS_PACK_OPENING_TOOLTIP)
                    try { Profile.MarkMassPackTooltipSeen(); }
                    catch (Exception error) { log.LogWarning("NATIVE_UI mass pack tooltip flag not saved: " + error.Message); }
                SaveLocal(request);
            }
            else log.LogWarning("NATIVE_UI denied non-UI preference save");
        }
        catch (Exception error) { valid = false; Fail(error); }
        __result = valid;
        callbacks.Enqueue(() => __1?.Invoke(valid)); return false;
    }

#if !SOLOSTONE_RELEASE
    private static string PendingCache()
    {
        var pending = new List<string>();
        var net = NetCache.Get();
        var batches = Field(net, "m_cacheRequests") as IEnumerable;
        if (batches == null) return "";
        foreach (object batch in batches)
        {
            var callback = Field(batch, "m_callback") as Delegate;
            foreach (object pair in (IEnumerable)Field(batch, "m_requests"))
            {
                var type = (Type)pair.GetType().GetProperty("Key").GetValue(pair, null);
                if (!cache.ContainsKey(type)) pending.Add((callback?.Method.Name ?? "none") + ":" + type.Name);
            }
        }
        return string.Join(",", pending.Distinct());
    }
#endif
    // 改动51: the collection page marks the cards the open deck still misses, so the entry that lands here names the
    // same cards the page shows. Each tile keeps one cloned UberText of its own label; the Wild rule comes from the same
    // projection the suite pins, so a Wild-admitted Past card is never marked.
    // 改动52: the mark says how many copies the open deck still misses. That number is the deck's own missing list -
    // the same "cardId ×N" rows the start refusal prints - so the tile, the Play caption and the popup state one number.
    private static readonly Dictionary<Actor, Component> missingMarks = new Dictionary<Actor, Component>();
    private static readonly Dictionary<Actor, int> missingMarkCopies = new Dictionary<Actor, int>();
    // 改动53: a marked tile answers hover, long-press and click. The hint clones the mark's own label - that slot, font
    // and material already fit the page - and stands in for the plain mark while the pointer is on the tile.
    private static readonly Dictionary<Actor, Component> missingHints = new Dictionary<Actor, Component>();
    private static readonly HashSet<Actor> missingHintTiles = new HashSet<Actor>();
    // 改动54: the keyboard view of a marked tile. Both values come from the tile's CollectionEntry (Focusable,
    // KeyboardAction), so the focus target and the action Enter runs exist exactly where the mark exists.
    private static readonly Dictionary<Actor, string> missingKeyActions = new Dictionary<Actor, string>();
    private static Actor missingFocusedTile;
    // The deck the missing-copy entry tried to start, kept for the page it lands on: that page opens without an edited
    // deck, so this is what tells its tiles which deck's copies to count.
    private static long missingMarkDeckId;
    internal static void MarkMissingCollectionCards()
    {
        CollectionManager manager = CollectionManager.Get();
        var groups = Field(manager?.GetCollectibleDisplay(), "m_cardActors") as List<CollectionCardActors>;
        if (groups == null) return;
        foreach (var dead in missingMarks.Where(pair => pair.Key == null || pair.Value == null).Select(pair => pair.Key).ToArray())
        {
            missingMarks.Remove(dead);
            missingMarkCopies.Remove(dead);
            missingHints.Remove(dead);
            missingHintTiles.Remove(dead);
            missingKeyActions.Remove(dead);
            if (ReferenceEquals(missingFocusedTile, dead)) missingFocusedTile = null;
        }
        var actors = groups.Where(group => group != null)
            .SelectMany(group => Field(group, "m_cardActors") as List<Actor> ?? new List<Actor>())
            .Where(actor => actor != null).ToArray();
        IReadOnlyDictionary<string, NativeUIProjection.CollectionEntry> entries = MissingEntriesOnPage(manager, actors);
        foreach (Actor actor in actors)
        {
            NativeUIProjection.CollectionEntry entry = null;
            if (entries != null)
            {
                string id = actor.GetEntityDef()?.GetCardId();
                if (!string.IsNullOrEmpty(id)) entries.TryGetValue(id, out entry);
            }
            int missing = entry == null ? 0 : entry.MissingCopies;
            missingMarks.TryGetValue(actor, out Component mark);
            if (missing <= 0)
            {
                HideMissingHint(actor);
                if (mark != null) mark.gameObject.SetActive(false);
                missingMarkCopies.Remove(actor);
                missingKeyActions.Remove(actor);
                if (ReferenceEquals(missingFocusedTile, actor)) missingFocusedTile = null;
                continue;
            }
            if (mark == null)
            {
                mark = MissingMark(actor, missing);
                if (mark == null) continue;
                missingMarks[actor] = mark;
            }
            // The page stays open while the deck changes, so the count under a tile follows its deck.
            else if (!missingMarkCopies.TryGetValue(actor, out int shown) || shown != missing)
            {
                ProfileFormKit.SetText(mark, NativeUIProjection.CollectionMissingMarkText(missing));
                ProfileFormKit.UpdateNow(mark);
                if (missingHints.TryGetValue(actor, out Component hint) && hint != null && hint.gameObject.activeSelf)
                {
                    ProfileFormKit.SetText(hint, NativeUIProjection.CollectionMissingMarkHint(missing));
                    ProfileFormKit.UpdateNow(hint);
                }
            }
            missingMarkCopies[actor] = missing;
            // 改动54: the tile's own entry decides whether it takes keyboard focus and which action Enter runs; a
            // satisfied tile names no action and leaves the focus map, so Enter can never jump from a card without a gap.
            string keyAction = entry.Focusable ? entry.KeyboardAction : null;
            if (keyAction == null) missingKeyActions.Remove(actor); else missingKeyActions[actor] = keyAction;
            BindMissingMarkTile(actor);
            // While the hint is up it stands in for the mark: the frame loop must not switch the mark back on over it.
            bool hintShown = missingHints.TryGetValue(actor, out Component shownHint) && shownHint != null && shownHint.gameObject.activeSelf;
            mark.gameObject.SetActive(!hintShown);
        }
        // 改动54: Enter on the focused marked tile runs that tile's projected action through the 改动53 click path. The
        // same PickerCollectionRouteFor / PickerCollectionRouteCard decision arms the existing pickerEditorCard and the
        // existing ShowEditorCard does the jump, so no second first-card selection lives here.
        if (missingKeyActions.Count > 0
            && (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Return)
                || UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.KeypadEnter)))
            ActivateMissingMarkKeyboard();
    }
    // 改动58: while a deck is open in the editor, each of its own slots states how many copies that slot still misses,
    // and a click on a marked slot takes the collection's acquire entry. The count comes from the edited deck's own
    // missing list through DeckEditorSlotEntry (the same projection the page reads), and the mark, the hover hint and
    // the click are the 改动52/53 ones (MissingMark, BindMissingMarkTile, ClickMissingMark), so the editor keeps no
    // second missing-card count and no second route of its own.
    private static readonly HashSet<Actor> deckEditorMarkTiles = new HashSet<Actor>();
    // 改动64: the editor slot a jump to the collection was taken from, so the keyboard comes back to it. A summary-line
    // jump names no slot (null) and the return lands on the first missing slot. Pending is armed by the click and spent
    // by the first editor pass that runs after the collection page has replaced the editor.
    private static string missingMarkReturnCard;
    private static long missingMarkReturnDeckId;
    private static bool missingMarkReturnPending;
    private static bool missingMarkReturnAway;
    // 改动72: a return armed by the missing-copy popup's closing acquire, not by a jump out of the editor. It lands on
    // the slot the popup just completed even though that slot no longer misses copies, while a 改动64 jump keeps its
    // own missing-only rule.
    private static bool missingMarkReturnFromPopup;
    // 改动62: the same pass the frame loop runs, callable the moment ownership changes. An acquisition rebuilds the
    // editor's tile list (UpdateCardList), so the marks and the summary line are recomputed right here from the
    // post-acquisition ownership instead of waiting for the next frame: a slot that is now full drops its mark and a
    // complete deck hides its whole summary line in the same frame.
    internal static void RefreshDeckEditorMissing() => MarkMissingDeckEditorCards();
    private static void MarkMissingDeckEditorCards()
    {
        CollectionManager manager = CollectionManager.Get();
        DeckTrayCardListContent content = CollectionDeckTray.Get()?.GetCardsContent();
        // 改动64: the jump replaces the editor page with the collection, and the return pass starts once edit mode is
        // back, so the focus lands on the rebuilt tiles and not on the ones the jump left behind.
        if (missingMarkReturnPending && (manager == null || !manager.IsInEditMode())) missingMarkReturnAway = true;
        LocalCustomDeck draft = null;
        if (manager != null && content != null && Profile != null && manager.IsInEditMode())
        {
            CollectionDeck edited = manager.GetEditedDeck();
            if (edited != null && edited.ID > 0) draft = Profile.GetDraft(edited.ID);
        }
        if (draft == null)
        {
            HideDeckEditorMissingMarks();
            HideDeckEditorMissingSummary();
            HideDeckEditorRemoveMissingAction();
            HideDeckEditorUndoRemoveMissingAction();
            return;
        }
        // 改动77: the title label the editor already has carries the open deck's name and its N/30 fill, recomputed
        // from the profile on every pass. No open deck names no line, so the native title keeps its own text.
        ShowDeckEditorTitleCount(CollectionDeckTray.Get(), draft,
            NativeUIProjection.DeckEditorTitleLineFor(Profile, draft.Id));
        NativeUIProjection.DeckEditorMissingState state;
        try { state = NativeUIProjection.DeckEditorMissingStateFor(Profile, draft.Id); }
        catch (InvalidOperationException)
        {
            HideDeckEditorMissingMarks(); HideDeckEditorMissingSummary(); HideDeckEditorRemoveMissingAction();
            HideDeckEditorUndoRemoveMissingAction();
            return;
        }
        if (state == null)
        {
            HideDeckEditorMissingMarks(); HideDeckEditorMissingSummary(); HideDeckEditorRemoveMissingAction();
            HideDeckEditorUndoRemoveMissingAction();
            return;
        }
        // 改动60/62: the line under the editor's title tallies the same snapshot the slots read, through the one
        // projection, and disappears when the deck misses nothing. 改动62 takes that snapshot from the profile as
        // it is now, never from the ownership the editor saw when it opened.
        // 改动76: the same line under the title explains a deck that holds no card at all; the gap summary keeps
        // priority over it, so the line only ever states the state the open deck is actually in.
        ShowDeckEditorMissingSummary(CollectionDeckTray.Get(), draft.Name,
            state.Summary ?? NativeUIProjection.DeckEditorEmptyHint(draft.CardEntries));
        ShowDeckEditorRemoveMissingAction(CollectionDeckTray.Get(), draft.Name,
            NativeUIProjection.DeckEditorRemoveMissingLabel(state.Rows));
        // 改动69: the Undo entry is offered only for the deck this snapshot belongs to; switching decks drops it, so
        // one deck's removal is never put back into another.
        if (deckEditorRemovedSnapshot != null && deckEditorRemovedSnapshot.DeckId != draft.Id) deckEditorRemovedSnapshot = null;
        ShowDeckEditorUndoRemoveMissingAction(CollectionDeckTray.Get(), draft.Name,
            NativeUIProjection.DeckEditorUndoRemoveMissingLabel(draft.Id, deckEditorRemovedSnapshot));
        var seen = new List<Actor>();
        foreach (CollectionDeckTileActor tile in content.GetComponentsInChildren<CollectionDeckTileActor>(true))
        {
            if (tile == null) continue;
            seen.Add(tile);
            NativeUIProjection.CollectionEntry entry = state.Slot(tile.GetSlot()?.CardID);
            int missing = entry == null ? 0 : entry.MissingCopies;
            missingMarks.TryGetValue(tile, out Component mark);
            if (missing <= 0)
            {
                HideMissingHint(tile);
                if (mark != null) mark.gameObject.SetActive(false);
                missingMarkCopies.Remove(tile);
                missingKeyActions.Remove(tile);
                if (ReferenceEquals(missingFocusedTile, tile)) missingFocusedTile = null;
                continue;
            }
            if (mark == null)
            {
                mark = MissingMark(tile, missing);
                if (mark == null) continue;
                missingMarks[tile] = mark;
            }
            // The editor stays open while the deck changes, so the count under a slot follows its deck.
            else if (!missingMarkCopies.TryGetValue(tile, out int shown) || shown != missing)
            {
                ProfileFormKit.SetText(mark, NativeUIProjection.CollectionMissingMarkText(missing));
                ProfileFormKit.UpdateNow(mark);
            }
            missingMarkCopies[tile] = missing;
            // 改动59: the slot is a keyboard target exactly where its mark is, and Enter runs the same click the
            // pointer runs, so a marked slot can be acquired without a mouse.
            string keyAction = entry.Focusable ? entry.KeyboardAction : null;
            if (keyAction == null) missingKeyActions.Remove(tile); else missingKeyActions[tile] = keyAction;
            deckEditorMarkTiles.Add(tile);
            BindMissingMarkTile(tile);
            bool hintShown = missingHints.TryGetValue(tile, out Component shownHint) && shownHint != null && shownHint.gameObject.activeSelf;
            mark.gameObject.SetActive(!hintShown);
        }
        // A slot that left the editor - a deck switch, a removal, or the editor closing - drops its mark and its hint.
        foreach (Actor gone in deckEditorMarkTiles.Where(actor => actor == null || !seen.Contains(actor)).ToArray())
            HideDeckEditorMissingMark(gone);
        // 改动64: back in the editor, the keyboard returns to the slot the jump was taken from - the remembered slot
        // while it still misses copies, else the state's first missing slot (a summary-line jump, or a slot that was
        // completed in the collection). The target is the one projection decision FocusReturnCardId takes from this
        // pass's state, and the ring is the slot's own 改动54 focus.
        if (missingMarkReturnPending && missingMarkReturnAway)
        {
            string returnCard = missingMarkReturnFromPopup
                ? NativeUIProjection.PickerRefusalCloseFocusCardId(state, missingMarkReturnCard)
                : NativeUIProjection.FocusReturnCardId(state, missingMarkReturnCard);
            if (returnCard == null || draft.Id != missingMarkReturnDeckId) ClearMissingMarkReturn();
            else
            {
                CollectionDeckTileActor returnTile = content.GetComponentsInChildren<CollectionDeckTileActor>(true)
                    .FirstOrDefault(tile => tile != null
                        && string.Equals(tile.GetSlot()?.CardID, returnCard, StringComparison.Ordinal));
                if (returnTile != null)
                {
                    // 改动72: a missing-slot return keeps the 改动64 call shape; the popup's return names a slot that no
                    // longer misses copies, so it asks for the completed-slot ring the same fields carry.
                    bool fromPopup = missingMarkReturnFromPopup;
                    ClearMissingMarkReturn();
                    if (fromPopup) FocusMissingMark(returnTile, true);
                    else FocusMissingMark(returnTile);
                }
            }
        }
        // 改动61: Enter on the focused summary line runs the same click as the pointer; a line that is hidden or not
        // focused answers nothing, so a completed deck can never route.
        // 改动79: the same key answers the remove and undo entries, through one decision, so a press runs one action.
        if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Return)
            || UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.KeypadEnter))
        {
            switch (NativeUIProjection.DeckEditorLineEnterFor(deckEditorMissingSummaryFocused, deckEditorRemoveMissingFocused, deckEditorUndoRemoveMissingFocused))
            {
                case NativeUIProjection.DeckEditorLineEnter.Summary: ClickDeckEditorMissingSummary(); break;
                case NativeUIProjection.DeckEditorLineEnter.Remove: ClickDeckEditorRemoveMissing(); break;
                case NativeUIProjection.DeckEditorLineEnter.Undo: ClickDeckEditorUndoRemoveMissing(); break;
            }
        }
    }
    private static void HideDeckEditorMissingMarks()
    {
        foreach (Actor actor in deckEditorMarkTiles.ToArray()) HideDeckEditorMissingMark(actor);
    }
    private static void HideDeckEditorMissingMark(Actor actor)
    {
        deckEditorMarkTiles.Remove(actor);
        if (actor == null) return;
        HideMissingHint(actor);
        if (missingMarks.TryGetValue(actor, out Component mark) && mark != null) mark.gameObject.SetActive(false);
        missingMarkCopies.Remove(actor);
        missingKeyActions.Remove(actor);
        if (ReferenceEquals(missingFocusedTile, actor)) missingFocusedTile = null;
    }
    // 改动60: the line under the editor's title states the open deck's whole gap - the copies and the card kinds of
    // the same "cardId xN" rows the slots read - so the header and the per-slot marks show one number. It clones the
    // editor's own title label, and a deck that misses nothing keeps no line: the label is cleared and hidden.
    private static Component deckEditorMissingSummary;
    // 改动61: the summary line takes the pointer and keyboard focus like a marked slot, so Enter runs its click.
    private static bool deckEditorMissingSummaryFocused;
    private static bool deckEditorMissingSummaryHitTarget;
    // 改动79: the remove and undo entries under the summary line take the keyboard the same way the line does, so one
    // Return answers the entry the pointer rests on. The focus flags are cleared where a line loses the pointer or is
    // hidden, never in the Return branch, and the one-line decision below keeps one press to one action.
    private static bool deckEditorRemoveMissingFocused;
    private static bool deckEditorUndoRemoveMissingFocused;
    private static void ShowDeckEditorMissingSummary(CollectionDeckTray tray, string deckName, string text)
    {
        if (text == null) { HideDeckEditorMissingSummary(); return; }
        if (deckEditorMissingSummary == null)
        {
            Component title = DeckEditorTitleLabel(tray, deckName);
            if (title == null) return;
            var clone = UnityEngine.Object.Instantiate(title, title.transform.parent, false);
            clone.name = "SoloStoneDeckMissingSummary";
            clone.transform.localPosition = title.transform.localPosition + new Vector3(0f, -0.34f, -0.01f);
            clone.transform.localRotation = title.transform.localRotation;
            clone.transform.localScale = title.transform.localScale;
            // 改动61: the line is a click target too. It clones the title's label, so the hit target is the label's own
            // rendered box, and its roll-over takes focus from any open slot so Enter answers the line, not the slot.
            if (clone.GetComponent<Collider>() == null) clone.gameObject.AddComponent<BoxCollider>();
            var element = clone.GetComponent<PegUIElement>();
            if (element == null) element = clone.gameObject.AddComponent<PegUIElement>();
            element.AddEventListener(UIEventType.ROLLOVER, _ => { BlurMissingMark(missingFocusedTile); deckEditorMissingSummaryFocused = true; });
            element.AddEventListener(UIEventType.ROLLOUT, _ => { deckEditorMissingSummaryFocused = false; });
            element.AddEventListener(UIEventType.RELEASE, _ => ClickDeckEditorMissingSummary());
            deckEditorMissingSummary = clone;
        }
        ProfileFormKit.SetText(deckEditorMissingSummary, text);
        ProfileFormKit.SetColor(deckEditorMissingSummary, new Color(1f, 0.35f, 0.3f));
        ProfileFormKit.UpdateNow(deckEditorMissingSummary);
        if (!deckEditorMissingSummaryHitTarget)
        {
            Bounds? bounds = ProfileFormKit.RenderedBounds(deckEditorMissingSummary);
            var box = deckEditorMissingSummary.GetComponent<BoxCollider>();
            if (box != null && bounds.HasValue)
            {
                box.center = deckEditorMissingSummary.transform.InverseTransformPoint(bounds.Value.center);
                box.size = deckEditorMissingSummary.transform.InverseTransformVector(bounds.Value.size);
                deckEditorMissingSummaryHitTarget = true;
            }
        }
        deckEditorMissingSummary.gameObject.SetActive(true);
    }
    private static void HideDeckEditorMissingSummary()
    {
        deckEditorMissingSummaryFocused = false;
        if (deckEditorMissingSummary == null) return;
        ProfileFormKit.SetText(deckEditorMissingSummary, string.Empty);
        deckEditorMissingSummary.gameObject.SetActive(false);
    }

    // 改动67: the "remove missing cards (N)" action under the summary line. It clones the same title label, takes the
    // pointer the same way and hides on the same rule - a deck that misses nothing names no caption, so the button is
    // gone. Its caption and its count are the projection's, so the action, the marks and the line state one tally.
    private static Component deckEditorRemoveMissingAction;
    private static bool deckEditorRemoveMissingHitTarget;
    private static void ShowDeckEditorRemoveMissingAction(CollectionDeckTray tray, string deckName, string text)
    {
        if (text == null) { HideDeckEditorRemoveMissingAction(); return; }
        if (deckEditorRemoveMissingAction == null)
        {
            Component title = DeckEditorTitleLabel(tray, deckName);
            if (title == null) return;
            var clone = UnityEngine.Object.Instantiate(title, title.transform.parent, false);
            clone.name = "SoloStoneDeckRemoveMissing";
            clone.transform.localPosition = title.transform.localPosition + new Vector3(0f, -0.62f, -0.01f);
            clone.transform.localRotation = title.transform.localRotation;
            clone.transform.localScale = title.transform.localScale;
            if (clone.GetComponent<Collider>() == null) clone.gameObject.AddComponent<BoxCollider>();
            var element = clone.GetComponent<PegUIElement>();
            if (element == null) element = clone.gameObject.AddComponent<PegUIElement>();
            element.AddEventListener(UIEventType.RELEASE, _ => ClickDeckEditorRemoveMissing());
            element.AddEventListener(UIEventType.ROLLOVER, _ => { BlurMissingMark(missingFocusedTile); deckEditorMissingSummaryFocused = false; deckEditorUndoRemoveMissingFocused = false; deckEditorRemoveMissingFocused = true; });
            element.AddEventListener(UIEventType.ROLLOUT, _ => { deckEditorRemoveMissingFocused = false; });
            deckEditorRemoveMissingAction = clone;
        }
        ProfileFormKit.SetText(deckEditorRemoveMissingAction, text);
        ProfileFormKit.SetColor(deckEditorRemoveMissingAction, new Color(0.55f, 0.85f, 1f));
        ProfileFormKit.UpdateNow(deckEditorRemoveMissingAction);
        if (!deckEditorRemoveMissingHitTarget)
        {
            Bounds? bounds = ProfileFormKit.RenderedBounds(deckEditorRemoveMissingAction);
            var box = deckEditorRemoveMissingAction.GetComponent<BoxCollider>();
            if (box != null && bounds.HasValue)
            {
                box.center = deckEditorRemoveMissingAction.transform.InverseTransformPoint(bounds.Value.center);
                box.size = deckEditorRemoveMissingAction.transform.InverseTransformVector(bounds.Value.size);
                deckEditorRemoveMissingHitTarget = true;
            }
        }
        deckEditorRemoveMissingAction.gameObject.SetActive(true);
    }
    private static void HideDeckEditorRemoveMissingAction()
    {
        if (deckEditorRemoveMissingAction == null) return;
        deckEditorRemoveMissingFocused = false;
        ProfileFormKit.SetText(deckEditorRemoveMissingAction, string.Empty);
        deckEditorRemoveMissingAction.gameObject.SetActive(false);
    }
    // 改动69: the Undo entry under the remove action. It exists only while the removal it reverses is still this
    // editor's own, so the caption counts exactly the slots that removal took, and a deck switch (or a second removal)
    // replaces the snapshot instead of stacking entries.
    private static Component deckEditorUndoRemoveMissingAction;
    private static bool deckEditorUndoRemoveMissingHitTarget;
    private static NativeUIProjection.DeckEditorRemoveSnapshot deckEditorRemovedSnapshot;
    private static void ShowDeckEditorUndoRemoveMissingAction(CollectionDeckTray tray, string deckName, string text)
    {
        if (text == null) { HideDeckEditorUndoRemoveMissingAction(); return; }
        if (deckEditorUndoRemoveMissingAction == null)
        {
            Component title = DeckEditorTitleLabel(tray, deckName);
            if (title == null) return;
            var clone = UnityEngine.Object.Instantiate(title, title.transform.parent, false);
            clone.name = "SoloStoneDeckUndoRemoveMissing";
            clone.transform.localPosition = title.transform.localPosition + new Vector3(0f, -0.90f, -0.01f);
            clone.transform.localRotation = title.transform.localRotation;
            clone.transform.localScale = title.transform.localScale;
            if (clone.GetComponent<Collider>() == null) clone.gameObject.AddComponent<BoxCollider>();
            var element = clone.GetComponent<PegUIElement>();
            if (element == null) element = clone.gameObject.AddComponent<PegUIElement>();
            element.AddEventListener(UIEventType.RELEASE, _ => ClickDeckEditorUndoRemoveMissing());
            element.AddEventListener(UIEventType.ROLLOVER, _ => { BlurMissingMark(missingFocusedTile); deckEditorMissingSummaryFocused = false; deckEditorRemoveMissingFocused = false; deckEditorUndoRemoveMissingFocused = true; });
            element.AddEventListener(UIEventType.ROLLOUT, _ => { deckEditorUndoRemoveMissingFocused = false; });
            deckEditorUndoRemoveMissingAction = clone;
        }
        ProfileFormKit.SetText(deckEditorUndoRemoveMissingAction, text);
        ProfileFormKit.SetColor(deckEditorUndoRemoveMissingAction, new Color(0.55f, 0.85f, 1f));
        ProfileFormKit.UpdateNow(deckEditorUndoRemoveMissingAction);
        if (!deckEditorUndoRemoveMissingHitTarget)
        {
            Bounds? bounds = ProfileFormKit.RenderedBounds(deckEditorUndoRemoveMissingAction);
            var box = deckEditorUndoRemoveMissingAction.GetComponent<BoxCollider>();
            if (box != null && bounds.HasValue)
            {
                box.center = deckEditorUndoRemoveMissingAction.transform.InverseTransformPoint(bounds.Value.center);
                box.size = deckEditorUndoRemoveMissingAction.transform.InverseTransformVector(bounds.Value.size);
                deckEditorUndoRemoveMissingHitTarget = true;
            }
        }
        deckEditorUndoRemoveMissingAction.gameObject.SetActive(true);
    }
    private static void HideDeckEditorUndoRemoveMissingAction()
    {
        if (deckEditorUndoRemoveMissingAction == null) return;
        deckEditorUndoRemoveMissingFocused = false;
        ProfileFormKit.SetText(deckEditorUndoRemoveMissingAction, string.Empty);
        deckEditorUndoRemoveMissingAction.gameObject.SetActive(false);
    }
    // 改动77: the deck editor's title line is written into the native title label itself, so the editing surface names
    // the deck it edits and how full it is without a second caption. It is re-read on every editor pass, so a deck
    // that gained or lost a card shows its new N at once; the label is cached and re-found only when the editor swaps
    // the label or the open deck. A line that is already shown is left alone, so the per-frame pass writes nothing.
    private static Component deckEditorTitleCountLabel;
    private static void ShowDeckEditorTitleCount(CollectionDeckTray tray, LocalCustomDeck draft, string line)
    {
        if (draft == null || line == null) return;
        string want = draft.Name?.Trim();
        if (string.IsNullOrEmpty(want)) return;
        if (deckEditorTitleCountLabel == null || !deckEditorTitleCountLabel.gameObject.activeInHierarchy
            || !string.Equals(DeckEditorTitleName(ProfileFormKit.TextOf(deckEditorTitleCountLabel)?.Trim()), want,
                StringComparison.Ordinal))
            deckEditorTitleCountLabel = DeckEditorTitleLabel(tray, draft.Name);
        Component title = deckEditorTitleCountLabel;
        if (title == null) return;
        if (string.Equals(ProfileFormKit.TextOf(title)?.Trim(), line, StringComparison.Ordinal)) return;
        ProfileFormKit.SetText(title, line);
        ProfileFormKit.UpdateNow(title);
    }
    // The title is the editor's own label that carries the open deck's name, so the line lands under the real title;
    // without that label the line stays off rather than hanging in the wrong place.
    private static Component DeckEditorTitleLabel(CollectionDeckTray tray, string deckName)
    {
        if (tray == null || string.IsNullOrEmpty(deckName)) return null;
        string want = deckName.Trim();
        return tray.GetComponentsInChildren(ProfileFormKit.TextType, true)
            .FirstOrDefault(text => text != null && text.gameObject.activeInHierarchy
                && string.Equals(DeckEditorTitleName(ProfileFormKit.TextOf(text)?.Trim()), want, StringComparison.Ordinal));
    }
    // 改动77: the title now reads "<name>  N/30". Only that exact numeric suffix is removed before the name comparison,
    // so a label this pass already wrote is still found under the deck's plain name, while any other text is compared
    // as it is - the lookup never loosens to a prefix or substring match and cannot hit a neighbouring label.
    private static string DeckEditorTitleName(string shown)
    {
        if (string.IsNullOrEmpty(shown)) return shown;
        int cut = shown.LastIndexOf(NativeUIProjection.DeckEditorTitleSeparator, StringComparison.Ordinal);
        if (cut <= 0) return shown;
        string tail = shown.Substring(cut + NativeUIProjection.DeckEditorTitleSeparator.Length);
        int slash = tail.IndexOf('/');
        if (slash <= 0 || slash != tail.LastIndexOf('/') || slash == tail.Length - 1) return shown;
        for (int i = 0; i < tail.Length; i++)
            if (i != slash && (tail[i] < '0' || tail[i] > '9')) return shown;
        return shown.Substring(0, cut);
    }
    // 改动53: the tile's own element already gets clicks and hover from the page, so the probe listens there instead of
    // hooking a widget method; binding once per tile keeps the per-frame loop from stacking listeners on a recycled actor.
    private static void BindMissingMarkTile(Actor actor)
    {
        if (actor == null || !missingHintTiles.Add(actor)) return;
        var element = actor.GetComponent<PegUIElement>();
        if (element == null) { missingHintTiles.Remove(actor); return; }
        // 改动54: roll-over both shows the hint and focuses the tile for Enter; the focus ring reuses the same cloned
        // label channel, so keyboard focus needs no new art, material or PegasusShared type.
        element.AddEventListener(UIEventType.ROLLOVER, _ => { FocusMissingMark(actor); ShowMissingHint(actor); });
        element.AddEventListener(UIEventType.ROLLOUT, _ => { BlurMissingMark(actor); HideMissingHint(actor); });
        element.AddEventListener(UIEventType.PRESS, _ => ShowMissingHint(actor));
        element.AddEventListener(UIEventType.RELEASE, _ => ClickMissingMark(actor));
    }
    // The hint states the copies this tile's deck still misses, through the same "缺 N 份" number the mark carries. A
    // tile with no gap shows nothing, so a satisfied card never promises a click.
    private static void ShowMissingHint(Actor actor)
    {
        if (actor == null || Profile == null) return;
        if (!missingMarkCopies.TryGetValue(actor, out int copies)) return;
        string text = NativeUIProjection.CollectionMissingMarkHint(copies);
        if (text == null) { HideMissingHint(actor); return; }
        if (!missingMarks.TryGetValue(actor, out Component mark) || mark == null) return;
        if (!missingHints.TryGetValue(actor, out Component hint) || hint == null)
        {
            hint = UnityEngine.Object.Instantiate(mark, mark.transform.parent, false);
            hint.name = "SoloStoneMissingHint";
            hint.transform.localPosition = mark.transform.localPosition;
            hint.transform.localRotation = mark.transform.localRotation;
            hint.transform.localScale = mark.transform.localScale;
            missingHints[actor] = hint;
        }
        ProfileFormKit.SetText(hint, text);
        ProfileFormKit.SetColor(hint, new Color(1f, 0.92f, 0.55f));
        ProfileFormKit.UpdateNow(hint);
        hint.gameObject.SetActive(true);
        mark.gameObject.SetActive(false);
    }
    private static void HideMissingHint(Actor actor)
    {
        if (actor == null) return;
        if (!missingHints.TryGetValue(actor, out Component hint) || hint == null || !hint.gameObject.activeSelf) return;
        hint.gameObject.SetActive(false);
        if (!missingMarkCopies.ContainsKey(actor)) return;
        if (missingMarks.TryGetValue(actor, out Component mark) && mark != null) mark.gameObject.SetActive(true);
    }
    // 改动68: a marked tile opens that card's own crafting entry - the native crafting view a collection card tile
    // already answers to a right click (CollectionCardVisual.OnRightClick -> EnterCraftingMode) - instead of only
    // stating the gap. Which of craft / collection jump / readable fallback the click runs is the projection's one
    // decision (CollectionEntryRouteFor); this side only finds the tile and takes the entry the page already has, so
    // no second crafting page is built. The visual member is reached by name, like CollectionCardVisual.OnDrag in
    // NativeUiGestures: a compile-time member reference would add a client binding a release build must keep stable,
    // and the type itself is already bound (NativeAchievements enters the hero-skin preview with it).
    private static readonly MethodInfo MissingCraftRightClick =
        AccessTools.Method(typeof(CollectionCardVisual), "OnRightClick", Type.EmptyTypes);
    // The card the click asked to craft, and the budget for finding and taking its entry once the collection is up.
    private static string missingCraftCard;
    private static float missingCraftDeadline;
    private const float MissingCraftRetrySeconds = 10f;

    // A card with no crafting entry still says so in words: the click keeps the collection landing page it had and
    // states this text in the popup channel the start refusal already uses, so the entry is never a silent no-op.
    private static void ShowMissingCraftText(string card)
    {
        try
        {
            bool wildAdmitted = LocalProfile.IsWildAdmittedCard(card);
            var info = new AlertPopup.PopupInfo
            {
                m_headerText = NativeStrings.Get(wildAdmitted ? "" : "GLUE_COLLECTION_CRAFTING_UNAVAILABLE", NativeUIProjection.CollectionEntryNoCraftHeader(wildAdmitted)),
                m_text = NativeUIProjection.CollectionEntryNoCraftText(card, wildAdmitted),
                m_responseDisplay = AlertPopup.ResponseDisplay.OK
            };
            DialogManager.Get()?.ShowPopup(info);
            log.LogInfo("NATIVE_COLLECTION_MARK craft unavailable card=" + (card ?? "none"));
        }
        catch (Exception error) { log.LogWarning("NATIVE_COLLECTION_MARK craft text failed: " + error.Message); }
    }

    // 改动93: a refused picker switch stays observable. The profile kept the old format, so the picker snaps back;
    // this says why in the same popup channel the start refusal uses instead of only logging the swallowed failure.
    internal static void ShowFormatSwitchRefusal(bool toWild)
    {
        try
        {
            var info = new AlertPopup.PopupInfo
            {
                m_headerText = "无法切换模式",
                m_text = NativeUIProjection.FormatSwitchRefusalText(toWild),
                m_responseDisplay = AlertPopup.ResponseDisplay.OK
            };
            DialogManager.Get()?.ShowPopup(info);
            log.LogInfo("NATIVE_FORMAT switch refused toWild=" + toWild);
        }
        catch (Exception error) { log.LogWarning("NATIVE_FORMAT refusal text failed: " + error.Message); }
    }

    // 改动68: once a marked tile asked for its crafting entry, this step finds that card's own tile on the card pages
    // and takes the entry its right click already reaches. The tile is not searched for separately: the page pass
    // marks every missing card it shows, so the mark set names the tile - the page tile the click came from, or the
    // page tile the existing collection jump lands on for an editor slot. A card that is not on the page yet keeps
    // that jump pending and retries; a spent budget, or a card whose tile cannot be clicked, says so in words.
    private static void ShowMissingCraftingEntry()
    {
        if (missingCraftCard == null || sceneWaiting || !SceneMgr.IsInitialized()) return;
        SceneMgr.Mode? mode = SceneMgr.Get()?.GetMode();
        if (mode != SceneMgr.Mode.COLLECTIONMANAGER)
        {
            // Only the collection may keep the intent: any other scene is a leftover (the match started, the player left).
            if (mode != SceneMgr.Mode.TOURNAMENT) { missingCraftCard = null; missingCraftDeadline = 0; }
            return;
        }
        var display = CollectionManager.Get()?.GetCollectibleDisplay() as CollectionManagerDisplay;
        if (display == null || !display.IsReady()) return;
        // The retry budget starts when the collection is first ready, not at the click, so scene loading does not eat it.
        if (missingCraftDeadline == 0) missingCraftDeadline = Time.realtimeSinceStartup + MissingCraftRetrySeconds;
        string card = missingCraftCard;
        bool overBudget = Time.realtimeSinceStartup > missingCraftDeadline;
        // A deck editor slot is no collection card tile: only the page's own marked actor takes the right click.
        try
        {
            if (display.GetViewMode() != CollectionUtils.ViewMode.CARDS)
            {
                if (!overBudget) return;
                missingCraftCard = null; missingCraftDeadline = 0;
                log.LogWarning("NATIVE_COLLECTION_MARK craft no cards view for " + card + " in view " + display.GetViewMode());
                ShowMissingCraftText(card);
                return;
            }
            Actor tile = missingMarks.Keys.FirstOrDefault(candidate => candidate != null
                && candidate.gameObject.activeInHierarchy
                && !(candidate is CollectionDeckTileActor)
                && string.Equals(candidate.GetEntityDef()?.GetCardId(), card, StringComparison.Ordinal));
            if (tile != null)
            {
                CollectionCardVisual visual = tile.GetComponentInParent<CollectionCardVisual>();
                missingCraftCard = null; missingCraftDeadline = 0;
                if (visual == null || MissingCraftRightClick == null)
                {
                    ShowMissingCraftText(card);
                    return;
                }
                MissingCraftRightClick.Invoke(visual, null);
                log.LogInfo("NATIVE_COLLECTION_MARK craft card=" + card);
                return;
            }
            if (overBudget)
            {
                missingCraftCard = null; missingCraftDeadline = 0;
                log.LogWarning("NATIVE_COLLECTION_MARK craft no tile for " + card + " in view " + display.GetViewMode());
                ShowMissingCraftText(card);
                return;
            }
            // The card's page is not built yet, so the existing jump is what reaches it; the next frame retries on it.
            if (pickerEditorCard == null) { pickerEditorCard = card; pickerEditorDeadline = 0; }
        }
        catch (Exception error)
        {
            missingCraftCard = null; missingCraftDeadline = 0;
            log.LogWarning("NATIVE_COLLECTION_MARK craft failed: " + error.Message);
            ShowMissingCraftText(card);
        }
    }

    // 改动67: the action removes every copy the open deck still misses, through the one projection, and recomputes the
    // editor in the same click: the saved deck loses those slots, the tray shows the deck it now holds, and the marks
    // and the summary line - all read from the same rows - disappear before the next frame.
    private static void ClickDeckEditorRemoveMissing()
    {
        try
        {
            CollectionManager manager = CollectionManager.Get();
            DeckTrayCardListContent content = CollectionDeckTray.Get()?.GetCardsContent();
            if (manager == null || content == null || Profile == null || !manager.IsInEditMode()) return;
            CollectionDeck edited = manager.GetEditedDeck();
            if (edited == null || edited.ID <= 0) return;
            if (MissingMarkDeckId(manager) != edited.ID) return;
            int removed = NativeUIProjection.RemoveDeckEditorMissingCards(Profile, edited.ID, out NativeUIProjection.DeckEditorRemoveSnapshot removedSnapshot);
            log.LogInfo("NATIVE_DECK remove-missing deck=" + edited.ID + " cards=" + removed);
            if (removed > 0) deckEditorRemovedSnapshot = removedSnapshot;
            if (removed <= 0) { RefreshDeckEditorMissing(); return; }
            LocalCustomDeck saved = Profile.GetDraft(edited.ID);
            if (saved != null)
            {
                ProjectMissingDraftCards(edited, saved, true);
                ProjectSideboards(edited, saved.Sideboards);
            }
            content.UpdateCardList();
            CollectionDeckTray.Get()?.GetDecksContent()?.RefreshMissingCardIndicators();
            RefreshDeckEditorMissing();
        }
        catch (Exception error) { log.LogWarning("NATIVE_DECK remove-missing failed: " + error.Message); }
    }
    // 改动69: Undo puts back exactly the slots the last removal took, at their old positions, through the same save
    // path, and recomputes the editor in the same click: the tray shows the restored deck and the marks and the
    // summary line return to the numbers they showed before the removal. The snapshot is spent once it is written.
    private static void ClickDeckEditorUndoRemoveMissing()
    {
        try
        {
            CollectionManager manager = CollectionManager.Get();
            DeckTrayCardListContent content = CollectionDeckTray.Get()?.GetCardsContent();
            if (manager == null || content == null || Profile == null || !manager.IsInEditMode()) return;
            CollectionDeck edited = manager.GetEditedDeck();
            if (edited == null || edited.ID <= 0) return;
            NativeUIProjection.DeckEditorRemoveSnapshot snapshot = deckEditorRemovedSnapshot;
            if (snapshot == null || snapshot.DeckId != edited.ID) return;
            if (MissingMarkDeckId(manager) != edited.ID) return;
            int restored = NativeUIProjection.RestoreDeckEditorMissingCards(Profile, edited.ID, snapshot.Slots);
            log.LogInfo("NATIVE_DECK undo-remove-missing deck=" + edited.ID + " cards=" + restored);
            deckEditorRemovedSnapshot = null;
            if (restored <= 0) { RefreshDeckEditorMissing(); return; }
            LocalCustomDeck saved = Profile.GetDraft(edited.ID);
            if (saved != null)
            {
                ProjectMissingDraftCards(edited, saved, true);
                ProjectSideboards(edited, saved.Sideboards);
            }
            content.UpdateCardList();
            CollectionDeckTray.Get()?.GetDecksContent()?.RefreshMissingCardIndicators();
            RefreshDeckEditorMissing();
        }
        catch (Exception error) { log.LogWarning("NATIVE_DECK undo-remove-missing failed: " + error.Message); }
    }
    // The summary line under the editor title takes the pointer and Enter like a marked slot. It reads the one gate
    // and the one first-missing card of the acquire entry (PickerCollectionRouteCard) and arms the pending card the
    // existing ShowEditorCard follows, so the line, the entry and the popup name one card. A deck with no gap shows
    // no line and this names no card.
    private static void ClickDeckEditorMissingSummary()
    {
        try
        {
            if (Profile == null) return;
            long deckId = MissingMarkDeckId(CollectionManager.Get());
            if (deckId == 0) return;
            LocalCustomDeck draft = Profile.GetDraft(deckId);
            if (draft == null) return;
            var gate = NativeUIProjection.PickerDeckGateFor(Profile, true, draft);
            // 改动78: the empty hint line has no gap to route, so it opens the collection itself - no pending card, and
            // the return chain of 改动64 brings the focus back to the editing surface.
            if (NativeUIProjection.DeckEditorEmptyHintOpensCollection(draft.CardEntries))
            {
                missingMarkDeckId = deckId;
                missingMarkReturnCard = null;
                missingMarkReturnDeckId = deckId;
                missingMarkReturnPending = true;
                missingMarkReturnAway = false;
                OpenMissingCardEditor(null);
                return;
            }
            if (NativeUIProjection.PickerCollectionRouteFor(gate) != NativeUIProjection.PickerCollectionRoute.CollectionManager) return;
            IReadOnlyList<string> rows;
            try { rows = Profile.MissingDeckCards(draft.Id); }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }
            string card = NativeUIProjection.PickerCollectionRouteCard(gate, rows);
            if (card == null) return;
            missingMarkDeckId = deckId;
            // 改动64: the line names no slot, so the return lands on the first missing slot the line routes.
            missingMarkReturnCard = null;
            missingMarkReturnDeckId = deckId;
            missingMarkReturnPending = true;
            missingMarkReturnAway = false;
            pickerEditorCard = card;
            pickerEditorDeadline = 0;
            log.LogInfo("NATIVE_COLLECTION_MARK summary deck=" + deckId + " card=" + card);
        }
        catch (Exception error) { log.LogWarning("NATIVE_COLLECTION_MARK summary failed: " + error.Message); }
    }
    // 改动53: clicking a marked tile goes where the 改动50 entry goes. Whether the collection is the target and which
    // card it opens at are the projection's decisions (PickerCollectionRouteFor / PickerCollectionRouteCard); the probe
    // only arms the pending card the existing ShowEditorCard already knows how to jump to.
    // 改动68: the tile now opens its OWN card's crafting entry, and only falls back to the collection jump - with a
    // readable line - when that card has no entry. The projection still names the action, the card and the wording, so
    // the popup, the jump and the crafting view cannot name three different cards.
    private static void ClickMissingMark(Actor actor)
    {
        HideMissingHint(actor);
        try
        {
            if (actor == null || Profile == null) return;
            if (!missingMarkCopies.TryGetValue(actor, out int copies) || copies <= 0) return;
            long deckId = MissingMarkDeckId(CollectionManager.Get());
            if (deckId == 0) return;
            LocalCustomDeck draft = Profile.GetDraft(deckId);
            if (draft == null) return;
            var gate = NativeUIProjection.PickerDeckGateFor(Profile, true, draft);
            if (NativeUIProjection.PickerCollectionRouteFor(gate) != NativeUIProjection.PickerCollectionRoute.CollectionManager) return;
            IReadOnlyList<string> rows;
            try { rows = Profile.MissingDeckCards(draft.Id); }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }
            // 改动59: a deck editor slot opens the collection at its own card. 改动68: a collection page tile opens its
            // own card too, and a tile that cannot name its card keeps the 改动50 first-missing answer, so the click can
            // never target a neighbour of the tile the player picked.
            string card = actor is CollectionDeckTileActor deckTile
                ? NativeUIProjection.DeckEditorSlotRouteCard(gate, deckTile.GetSlot()?.CardID, rows, Profile.PrefersWild)
                : actor.GetEntityDef()?.GetCardId() ?? NativeUIProjection.PickerCollectionRouteCard(gate, rows);
            if (card == null) return;
            // 改动68: an entry exists only where the card really is craftable and its native view is reachable; the
            // projection turns the tile's own numbers into the action, the card and the wording.
            bool craftingEntry = MissingCraftRightClick != null
                && LocalCrafting.GetIneligibility(card) == CraftIneligibility.None;
            var route = NativeUIProjection.CollectionEntryRouteFor(card, false, copies, craftingEntry);
            if (route == null) return;
            missingMarkDeckId = deckId;
            // 改动64: the slot the keyboard must come back to; a collection-page tile names no editor slot and keeps
            // the first-missing fallback the summary line takes.
            missingMarkReturnCard = (actor as CollectionDeckTileActor)?.GetSlot()?.CardID;
            missingMarkReturnDeckId = deckId;
            missingMarkReturnPending = true;
            missingMarkReturnAway = false;
            // The crafting view has no collection page of its own, so the jump is armed only for the two collection
            // routes; the crafting step asks for the card's page itself when the tile is not built yet.
            if (route.Action != NativeUIProjection.CollectionEntryRoute.Crafting)
            {
                pickerEditorCard = card;
                pickerEditorDeadline = 0;
            }
            if (route.Action == NativeUIProjection.CollectionEntryRoute.Crafting)
            {
                missingCraftCard = card;
                missingCraftDeadline = 0;
                ShowMissingCraftingEntry();
            }
            else if (route.Action == NativeUIProjection.CollectionEntryRoute.Fallback)
                ShowMissingCraftText(card);
            log.LogInfo("NATIVE_COLLECTION_MARK click deck=" + deckId + " card=" + card + " route=" + route.Action);
        }
        catch (Exception error) { log.LogWarning("NATIVE_COLLECTION_MARK click failed: " + error.Message); }
    }
    // The deck whose copies the page counts: the deck being edited on the page, else the deck the missing-copy entry
    // opened the page for.
    private static long MissingMarkDeckId(CollectionManager manager)
    {
        long deckId = manager != null && manager.IsInEditMode() ? manager.GetEditedDeck()?.ID ?? 0 : 0;
        return deckId != 0 ? deckId : missingMarkDeckId;
    }
    // The copies each page card still misses, straight from the open deck's own missing list read through the projection
    // the suite pins. A page that belongs to no deck has no demand, so its tiles carry no mark.
    // 改动54: the page keeps the whole projection entry per card, not only its count, so the tile reads the missing
    // copies, the focus flag and the Enter action from the same decision.
    private static IReadOnlyDictionary<string, NativeUIProjection.CollectionEntry> MissingEntriesOnPage(
        CollectionManager manager, Actor[] actors)
    {
        try
        {
            long deckId = MissingMarkDeckId(manager);
            if (deckId == 0 || Profile == null) return null;
            LocalCustomDeck draft = Profile.GetDraft(deckId);
            if (draft == null) return null;
            return NativeUIProjection.CollectionMissingEntries(actors.Select(actor => actor.GetEntityDef()?.GetCardId()),
                    Profile.MissingDeckCards(draft.Id), Profile.PrefersWild)
                .ToDictionary(entry => entry.CardId, entry => entry, StringComparer.Ordinal);
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
    // The mark is a copy of the tile's own label, so it inherits the font, size and material the page already uses; it
    // sits just under that label and is red so it reads as a warning, not as another count.
    private static Component MissingMark(Actor actor, int missingCopies)
    {
        var template = actor.GetComponentsInChildren(ProfileFormKit.TextType, true).FirstOrDefault(text => text != null);
        if (template == null) return null;
        var clone = UnityEngine.Object.Instantiate(template, template.transform.parent, false);
        clone.name = "SoloStoneMissingMark";
        clone.transform.localPosition = template.transform.localPosition + new Vector3(0f, -0.34f, -0.01f);
        clone.transform.localRotation = template.transform.localRotation;
        clone.transform.localScale = template.transform.localScale;
        ProfileFormKit.SetText(clone, NativeUIProjection.CollectionMissingMarkText(missingCopies));
        ProfileFormKit.SetColor(clone, new Color(1f, 0.35f, 0.3f));
        ProfileFormKit.UpdateNow(clone);
        return clone;
    }
    // 改动54: keyboard focus for a marked tile. Only a tile the projection made focusable enters the focus map, and the
    // focus ring is the 改动53 clone's own colour channel - no new art, material or PegasusShared type.
    private static void FocusMissingMark(Actor actor) => FocusMissingMark(actor, false);
    // 改动72: a return the popup armed names a slot that no longer misses copies, so it takes the ring even without a
    // key action; the same fields and the same cloned-label hint carry it, only the wording comes from the projection.
    private static void FocusMissingMark(Actor actor, bool returned)
    {
        if (actor == null || (!returned && !missingKeyActions.ContainsKey(actor))) return;
        missingFocusedTile = actor;
        if (returned) ShowReturnedSlotHint(actor); else ShowMissingHint(actor);
    }
    // 改动72: the focus ring for a slot the closing popup just completed. A satisfied slot has no mark clone to borrow,
    // so the hint clones the slot's own label the way the mark does, writes the projection's returned-slot text and keeps
    // the same yellow focus colour: the return is visible without a second focus UI.
    private static void ShowReturnedSlotHint(Actor actor)
    {
        if (actor == null) return;
        if (!missingHints.TryGetValue(actor, out Component hint) || hint == null)
        {
            var template = actor.GetComponentsInChildren(ProfileFormKit.TextType, true).FirstOrDefault(text => text != null);
            if (template == null) return;
            hint = UnityEngine.Object.Instantiate(template, template.transform.parent, false);
            hint.name = "SoloStoneMissingHint";
            hint.transform.localPosition = template.transform.localPosition + new Vector3(0f, -0.34f, -0.01f);
            hint.transform.localRotation = template.transform.localRotation;
            hint.transform.localScale = template.transform.localScale;
            missingHints[actor] = hint;
        }
        ProfileFormKit.SetText(hint, NativeUIProjection.PickerRefusalReturnedHint);
        ProfileFormKit.SetColor(hint, new Color(1f, 0.92f, 0.55f));
        ProfileFormKit.UpdateNow(hint);
        hint.gameObject.SetActive(true);
    }
    private static void BlurMissingMark(Actor actor)
    {
        if (actor == null || !ReferenceEquals(missingFocusedTile, actor)) return;
        missingFocusedTile = null;
    }
    // 改动54: Enter runs the action the tile's projection entry names, and that action is the 改动53 click: the same
    // PickerCollectionRouteFor / PickerCollectionRouteCard arms the existing pickerEditorCard, which ShowEditorCard
    // already knows how to follow. This handler picks no card of its own.
    private static void ActivateMissingMarkKeyboard()
    {
        Actor actor = missingFocusedTile;
        if (actor == null) return;
        if (!missingKeyActions.TryGetValue(actor, out string action)) return;
        if (action != NativeUIProjection.CollectionMissingKeyAction) return;
        ClickMissingMark(actor);
    }
    // A return that landed, or that named no card at all, is spent. An editor page that is still rebuilding keeps
    // its pending return, so the focus is not dropped before the tiles exist.
    private static void ClearMissingMarkReturn()
    {
        missingMarkReturnCard = null;
        missingMarkReturnDeckId = 0;
        missingMarkReturnPending = false;
        missingMarkReturnAway = false;
        missingMarkReturnFromPopup = false;
    }
#if !SOLOSTONE_RELEASE
    private static string[] CollectionActorStatus(CollectionManager manager)
    {
        var display = manager?.GetCollectibleDisplay();
        var groups = Field(display, "m_cardActors") as List<CollectionCardActors>;
        var actors = (groups ?? new List<CollectionCardActors>()).SelectMany(group =>
            Field(group, "m_cardActors") as List<Actor> ?? new List<Actor>()).Where(actor => actor != null).ToArray();
        var visible = actors.Where(actor => actor.gameObject.activeInHierarchy && actor.GetComponentsInChildren<Renderer>()
            .Any(renderer => renderer.enabled && renderer.gameObject.activeInHierarchy && renderer.isVisible)).ToArray();
        var cards = new List<string>();
        foreach (var actor in visible)
        {
            var definition = actor.GetEntityDef();
            string id = definition?.GetCardId() ?? "";
            int expected = Profile.TotalOwnedCount(id);
            cards.Add(id + ":nativeOwned=" + manager.GetTotalOwnedCount(id) + ":profileOwned=" + expected
                + ":cost=" + definition?.GetCost() + ":attack=" + definition?.GetATK() + ":healthOrDurability=" + definition?.GetHealth());
        }
        return new[] { "collectionPageActorCount=" + actors.Length, "collectionVisibleActorCount=" + visible.Length,
            "collectionPageActorIds=" + string.Join(",", actors.Select(actor => actor.GetEntityDef()?.GetCardId() ?? "")),
            "collectionVisibleCards=" + string.Join(";", cards) };
    }
#endif
#if !SOLOSTONE_RELEASE
    private static string[] DeckDiagnostics(CollectionManager manager)
    {
        if (manager == null) return new[] { "deckDiagnostics=collection-manager-unavailable" };
        FormatType format = Options.GetFormatType();
        DeckTrayDeckListContent content = CollectionDeckTray.Get()?.GetDecksContent();
        var sections = ((Field(content, "m_traySections") as IEnumerable)?.Cast<object>().OfType<TraySection>()
            ?? Enumerable.Empty<TraySection>()).ToArray();
        bool trayDoneEntering = Field(content, "m_doneEntering") is bool doneEntering && doneEntering;
        int unusedShown = sections.Count(section => section.m_deckBox != null
            && section.m_deckBox.GetDeckID() == -1 && section.IsDeckBoxShown());
        var boxes = UnityEngine.Object.FindObjectsByType<CollectionDeckBoxVisual>(FindObjectsSortMode.None)
            .Where(box => box != null).ToArray();
        var lines = new List<string> { "trayDoneEntering=" + trayDoneEntering + ",unusedShown=" + unusedShown,
            "nativeDeckReordering=" + NetCache.Get()?.GetNetObject<NetCache.NetCacheFeatures>()?.Collection.DeckReordering
                + ",canDragToReorder=" + content?.CanDragToReorderDecks + ",deleteNotice=" + deleteNoticeState,
            NativeCrafting.UpgradeEntryStatus(),
            "actualDeckBoxes=" + string.Join(";", boxes.Select(box => {
            CollectionDeck resolved = box.GetCollectionDeck();
            TraySection section = sections.FirstOrDefault(candidate => ReferenceEquals(candidate.m_deckBox, box));
            return "instance=" + box.GetInstanceID() + ",deckId=" + box.GetDeckID() + ",templateId=" + box.GetDeckTemplateId()
                + ",resolvedDeckId=" + (resolved == null ? "null" : resolved.ID.ToString())
                + ",active=" + box.gameObject.activeInHierarchy + ",enabled=" + box.IsDeckEnabled()
                + ",selectable=" + box.CanSelectDeck() + ",playable=" + box.IsDeckPlayable()
                + ",positionIndex=" + box.GetPositionIndex() + ",logicalLocked=" + box.IsLocked()
                + ",normalRootActive=" + (box.m_normalDeckVisuals != null && box.m_normalDeckVisuals.activeSelf)
                + ",lockedRootActive=" + (box.m_lockedDeckVisuals != null && box.m_lockedDeckVisuals.activeSelf)
                + ",highlightPresent=" + (Field(box, "m_highlightState") != null)
                + ",trayShown=" + (section != null && section.IsDeckBoxShown())
                + ",localPosition=" + box.transform.localPosition + ",localEuler=" + box.transform.localEulerAngles
                + ",localScale=" + box.transform.localScale;
        })) };
        foreach (long id in decks.Keys.OrderBy(id => id))
        {
            CollectionDeck deck = manager.GetDeck(id);
            if (deck == null) { lines.Add("deck=" + id + ":unavailable"); continue; }
            CollectionDeck.CardCountByStatus counts = deck.CountCardsByStatus(format, false);
            CollectionDeckSlot invalid = deck.FindInvalidSlot(format, true);
            string invalidDetail = "none";
            if (invalid != null)
            {
                EntityDef definition = invalid.GetEntityDef();
                TAG_CARD_SET set = definition.GetCardSet();
                invalidDetail = invalid.CardID + "|set=" + (int)set + ":" + set + "|format=" + GameUtils.GetCardSetFormat(set)
                    + "|rotated=" + GameUtils.IsSetRotated(set) + "|gameplayEvent=" + GameUtils.IsCardGameplayEventActive(definition)
                    + "|constructedDeny=" + GameUtils.IsBannedByConstructedDenylist(deck, invalid.CardID)
                    + "|wildDeny=" + GameUtils.IsBannedByWildDenylist(deck, invalid.CardID);
            }
            IList<DeckRuleViolation> violations = new List<DeckRuleViolation>();
            DeckRuleset ruleset = deck.GetRuleset(format);
            bool validIgnoringOwnership = ruleset != null && ruleset.IsDeckValid(deck, out violations, DeckRule.RuleType.PLAYER_OWNS_EACH_COPY);
            string violationDetail = ruleset == null ? "ruleset-null" : string.Join(",", violations.Select(violation =>
                violation.Rule.Type + "|" + violation.DisplayError));
            string common = "deck=" + deck.ID + ":name=" + deck.Name + ":templateSource=" + deck.TemplateSource
                + ":templateId=" + deck.DeckTemplateId + ":rulesetValid=" + deck.IsValidForRuleset
                + ":modeFormatValid=" + deck.IsValidForModeAndFormat(SceneMgr.Mode.TOURNAMENT, Options.GetInRankedPlayMode(), format)
                + ":rulesetValidIgnoringOwnership=" + validIgnoringOwnership
                + ":status=total=" + counts.Total + ",valid=" + counts.Valid + ",invalid=" + counts.Invalid
                + ",missing=" + counts.Missing + ",extra=" + counts.Extra + ":invalidSlot=" + invalidDetail
                + ":violationsIgnoringOwnership=" + violationDetail;
            var deckBoxes = boxes.Where(box => box.GetDeckID() == id || box.GetCollectionDeck()?.ID == id).ToArray();
            if (deckBoxes.Length == 0) lines.Add(common + ":actualBox=absent");
            else foreach (CollectionDeckBoxVisual box in deckBoxes)
                lines.Add(common + ":actualBox=" + box.GetInstanceID() + ":enabled=" + box.IsDeckEnabled()
                    + ":selectable=" + box.CanSelectDeck() + ":playable=" + box.IsDeckPlayable());
        }
        return lines.ToArray();
    }
#endif
    private static string ButtonStatus(PegUIElement button, HashSet<PegUIElement> pressDisabled) =>
        "present=" + (button != null) + "|isEnabled=" + (button != null && button.IsEnabled())
        + "|pressDisabled=" + (button != null && pressDisabled != null && pressDisabled.Contains(button));
#if !SOLOSTONE_RELEASE
    // In-memory counterpart of the live audit, using the same identity/tag mappings.
    // A client entity the host no longer lists as revealed is not a read failure. The host's reveal set describes everything it has
    // SENT; the client keeps the entity until the queued task that hides it runs (an enchantment on a minion that just died or
    // returned to hand is the usual case; a choice boundary deliberately audits while those tasks are still queued). So:
    //   - `drained` false: pending, recorded in `unrevealed` for the log and state, no difference, readiness unaffected;
    //   - `drained` true (no client queue blocker) AND `confirm(entityId)` true: a real disagreement, reported as a visible
    //     `unrevealed:ID:CARD` difference. `confirm` (TestControlRules.UnrevealedConfirmation) holds back the first sample of an entity:
    //     with no client blocker the host can still be one in-flight packet ahead (QueueDispatcher posts to the main thread first).
    //     Null `confirm` means no debounce. An unconfirmed drained entity is recorded as `pending`, like an undrained one.
    // Either way the audit goes on with the remaining entities, so one such entity never costs the whole view its diagnostics.
    internal static List<string> TestControlVisibleDiff(NativeMatch match, GameState front, List<string> presentationDifferences = null, bool drained = true, List<string> unrevealed = null, Func<int, bool> confirm = null)
    {
        var diff = new List<string>();
        foreach (Entity entity in front.GetEntityMap().Values)
        {
            string card = entity.GetCardId();
            int zone = entity.GetTag(GAME_TAG.ZONE);
            if (string.IsNullOrEmpty(card) || (zone != 1 && zone != 4 && !(zone == 3 && entity.GetControllerId() == 1))) continue;
            if (match.IsGhostActor(entity.GetEntityId())) continue; // a retired or burned card's old actor: its engine card has a fresh actor
            if (!NativeUIProjection.TryResolveVisibleEngineEntity(card, match.EngineReturnId(entity.GetEntityId()), id =>
                match.Game.IdEntityDic.ContainsKey(id) ? match.Game.IdEntityDic[id] : null,
                id => match.TransportCardId(entity.GetEntityId(), id), out SabberStoneCore.Model.Entities.IPlayable engine))
            {
                if (!match.Game.IdEntityDic.TryGetValue(match.EngineReturnId(entity.GetEntityId()), out engine)) continue;
            }
            string expectedCard = TestControlPresentationCardId(match, engine);
            if (expectedCard != card) { diff.Add("identity:" + entity.GetEntityId()); continue; }
            if (match.TransportCardId(engine.Id, engine.Card.Id) != card)
                presentationDifferences?.Add((engine.Id == match.Game.Player1.Hero.Id ? "playerSkin:" : "npcSkin:")
                    + entity.GetEntityId() + ":" + engine.Card.Id + ":" + card);
            IReadOnlyDictionary<int, int> expected;
            try { expected = match.SnapshotVisibleTransportTags(engine); }
            catch (TransportEntityNotVisibleException error)
            {
                bool real = (confirm?.Invoke(entity.GetEntityId()) ?? true) && drained;
                unrevealed?.Add((real ? "difference" : "pending") + ": client entity id=" + entity.GetEntityId() + " card=" + card
                    + " zone=" + zone + " controller=" + entity.GetControllerId() + " maps to engine id=" + engine.Id
                    + " card=" + engine.Card.Id + "; " + error.Message);
                if (real) diff.Add("unrevealed:" + entity.GetEntityId() + ":" + card);
                continue;
            }
            var actual = entity.GetTags().GetMap();
            foreach (var mapping in NativeAuditMappings().Where(row => row.Fatal && row.NativeTag.HasValue))
            {
                if ((mapping.Scope == NativeAuditScope.WeaponOnly && engine.Card.Type != EngineCardType.WEAPON)
                    || (mapping.Scope == NativeAuditScope.NonWeapon && engine.Card.Type == EngineCardType.WEAPON)) continue;
                int tag = (int)mapping.NativeTag.Value;
                bool hasActual = actual.TryGetValue(tag, out int value), hasExpected = expected.TryGetValue(tag, out int wanted);
                if (!NativeUIProjection.TestControlTransportTagMatches(tag, engine.Card.Type, hasActual, value, hasExpected, wanted))
                    diff.Add("tag:" + entity.GetEntityId() + ":" + tag + ":" + value + "!=" + wanted);
            }
            foreach (var tag in new[] { GAME_TAG.ZONE, GAME_TAG.ZONE_POSITION, GAME_TAG.CONTROLLER })
                if (entity.GetTag(tag) != (expected.TryGetValue((int)tag, out int location) ? location : 0)) diff.Add("location:" + entity.GetEntityId() + ":" + tag);
        }
        return diff;
    }
#endif

    // The audit expects exactly what the projection sends: scenario/profile/favourite skins and skin powers.
    private static string TestControlPresentationCardId(NativeMatch match, SabberStoneCore.Model.Entities.IPlayable engine) =>
        match.PresentationCardId(engine.Id, engine.Card.Id, engine.Controller.PlayerId);

#if !SOLOSTONE_RELEASE
    public static void WriteLiveCardAudit(NativeMatch match)
    {
        if (match?.Game == null) return;
        var front = GameState.Get();
        var processor = front?.GetPowerProcessor();
        int nativeTurn = front?.GetGameEntity()?.GetTag(GAME_TAG.TURN) ?? -1;
        if (!NativeUIProjection.LiveFrameIsStable(LocalLadder.Screen == "Playing", front != null,
            front?.IsBusy() ?? true, processor?.GetCurrentTaskList() != null,
            processor?.GetPowerQueue()?.Count ?? -1, nativeTurn, match.Game.Turn)) return;
        var loader = DefLoader.Get();
        if (loader == null || !loader.HasLoadedEntityDefs()) return;

        var rows = new List<string> {
            "entityId\tcardId\tcontroller\tzone\tdefinitionKind\tsemantic\tnativeTag\tengineTag\tnativeLive\tengineLive\tcanonicalBase\tentityDefinition\tliveMismatch"
            + "\tnativePresent\texpectedTransportPresent\texpectedTransport\ttransportSource\texpectedDefinition\tdefinitionApplicable\ttransportMismatch\tdefinitionMismatch"
        };
        int hiddenSkipped = 0, unsupportedSkipped = 0, identityRejected = 0, unrevealed = 0;
        int transportMismatches = 0, definitionMismatches = 0, fatalRows = 0;
        foreach (Entity entity in front.GetEntityMap().Values.OrderBy(value => value.GetEntityId()))
        {
            string cardId = entity.GetCardId();
            if (string.IsNullOrEmpty(cardId)) { hiddenSkipped++; continue; }
            if (match.IsGhostActor(entity.GetEntityId())) { hiddenSkipped++; continue; } // a retired or burned card's old actor
            if (!NativeUIProjection.TryResolveVisibleEngineEntity(cardId, match.EngineReturnId(entity.GetEntityId()), id =>
                match.Game.IdEntityDic.ContainsKey(id) ? match.Game.IdEntityDic[id] : null,
                id => match.TransportCardId(entity.GetEntityId(), id), out SabberStoneCore.Model.Entities.IPlayable engineEntity))
            {
                if (NativeUIProjection.SupportsPreview(cardId)) identityRejected++;
                else unsupportedSkipped++;
                continue;
            }
            EntityDef canonical = loader.GetEntityDef(cardId);
            EntityDef entityDefinition = entity.GetEntityDef();
            string definitionKind = ReferenceEquals(entityDefinition, canonical) ? "canonical" : "dynamic";
            Dictionary<int, int> nativeTags = entity.GetTags().GetMap();
            IReadOnlyDictionary<int, int> expectedTags;
            try { expectedTags = match.SnapshotVisibleTransportTags(engineEntity); }
            catch (TransportEntityNotVisibleException) { unrevealed++; fatalRows++; continue; }
            foreach (var mapping in NativeAuditMappings().Where(candidate => candidate.Fatal && candidate.NativeTag.HasValue)
#if STANDARD_PROOF
                .Concat(StandardProofNative.DefinitionIds.Contains(cardId) ? new[] {
                    new NativeAuditMapping("SPELL_SCHOOL", (GAME_TAG)1635, (EngineGameTag)1635),
                    new NativeAuditMapping("TRADEABLE", (GAME_TAG)1720, (EngineGameTag)1720),
                    new NativeAuditMapping("DECK_ACTION_COST", (GAME_TAG)1743, (EngineGameTag)1743),
                    new NativeAuditMapping("IS_USING_TRADE_OPTION", (GAME_TAG)2045, (EngineGameTag)2045)
#if MODERN_MECHANICS
                    , new NativeAuditMapping("KINDRED", (GAME_TAG)4028, (EngineGameTag)4028)
                    , new NativeAuditMapping("REBORN", (GAME_TAG)1085, (EngineGameTag)1085)
                    , new NativeAuditMapping("HAS_BEEN_REBORN", (GAME_TAG)1336, (EngineGameTag)1336)
                    , new NativeAuditMapping("DORMANT", (GAME_TAG)1518, (EngineGameTag)1518)
                    , new NativeAuditMapping("DORMANT_VISUAL", (GAME_TAG)1090, (EngineGameTag)1090)
                    , new NativeAuditMapping("DORMANT_AWAKENED_THIS_TURN", (GAME_TAG)4606, (EngineGameTag)4606)
                    , new NativeAuditMapping("UNTOUCHABLE", (GAME_TAG)448, (EngineGameTag)448)
                    , new NativeAuditMapping("TAG_SCRIPT_DATA_NUM_1", (GAME_TAG)2, (EngineGameTag)2)
#endif
                } : new NativeAuditMapping[0])
#if MODERN_MECHANICS
                .Concat(cardId == "EDR_469e" ? new[] {
                    new NativeAuditMapping("TRIGGER_VISUAL", (GAME_TAG)32, (EngineGameTag)32),
                    new NativeAuditMapping("ATTACHED", (GAME_TAG)40, (EngineGameTag)40),
                    new NativeAuditMapping("DORMANT_AWAKEN_CONDITION_ENCHANT", (GAME_TAG)1519, (EngineGameTag)1519)
                } : new NativeAuditMapping[0])
#endif
#endif
#if ENGINE_SOURCE
                .Concat(engineEntity is SabberStoneCore.Model.Entities.Minion dm && SabberStoneCore.Actions.DormantRules.HasState(dm) ? new[] {
                    new NativeAuditMapping("DORMANT", (GAME_TAG)1518, (EngineGameTag)1518),
                    new NativeAuditMapping("DORMANT_VISUAL", (GAME_TAG)1090, (EngineGameTag)1090),
                    new NativeAuditMapping("UNTOUCHABLE", (GAME_TAG)448, (EngineGameTag)448),
                    new NativeAuditMapping("DORMANT_AWAKENED_THIS_TURN", (GAME_TAG)4606, (EngineGameTag)4606)
                } : new NativeAuditMapping[0])
                .Concat(SabberStoneCore.Actions.TemporaryRules.IsTemporary(engineEntity) ? new[] {
                    new NativeAuditMapping("TEMPORARY", (GAME_TAG)3630, (EngineGameTag)3630)
                } : new NativeAuditMapping[0])
                .Concat(engineEntity is SabberStoneCore.Model.Entities.Enchantment helper && helper.Card.Id == "TIME_046e" ? new[] {
                    new NativeAuditMapping("ATTACHED", (GAME_TAG)40, (EngineGameTag)40),
                    new NativeAuditMapping("DORMANT_AWAKEN_CONDITION_ENCHANT", (GAME_TAG)1519, (EngineGameTag)1519),
                    new NativeAuditMapping("TAG_SCRIPT_DATA_NUM_1", (GAME_TAG)2, (EngineGameTag)2),
                    new NativeAuditMapping("SCORE_VALUE_1", (GAME_TAG)451, (EngineGameTag)451)
                } : new NativeAuditMapping[0])
#endif
#if ENGINE_SOURCE || STANDARD_PROOF
                .Concat(NativeMatch.HasPoweredUpHighlight(engineEntity) ? new[] {
                    new NativeAuditMapping("POWERED_UP", GAME_TAG.POWERED_UP, EngineGameTag.POWERED_UP)
                } : new NativeAuditMapping[0])
#endif
#if ENGINE_SOURCE
                // Printed Combo is transported for the client's Combo glow; audit it only where printed.
                .Concat(engineEntity.Card[EngineGameTag.COMBO] == 1 ? new[] {
                    new NativeAuditMapping("COMBO", GAME_TAG.COMBO, EngineGameTag.COMBO)
                } : new NativeAuditMapping[0])
#endif
            )
            {
                if ((mapping.Scope == NativeAuditScope.WeaponOnly && engineEntity.Card.Type != EngineCardType.WEAPON)
                    || (mapping.Scope == NativeAuditScope.NonWeapon && engineEntity.Card.Type == EngineCardType.WEAPON)) continue;
                int nativeTag = (int)mapping.NativeTag.Value;
                bool nativePresent = nativeTags.TryGetValue(nativeTag, out int nativeLive);
                bool expectedPresent = expectedTags.TryGetValue(nativeTag, out int expectedTransport);
                bool engineNativePresent = engineEntity.NativeTags.TryGetValue(mapping.EngineTag, out int engineNativeRaw);
                var engineZone = engineEntity.Zone?.Type ?? SabberStoneCore.Enums.Zone.INVALID;
                bool historySnapshot = engineEntity is SabberStoneCore.Model.Entities.Enchantment
                    || (engineZone != SabberStoneCore.Enums.Zone.HAND && engineZone != SabberStoneCore.Enums.Zone.PLAY);
                string transportSource = historySnapshot ? "historySnapshot"
                    : !expectedPresent ? "omitted"
                    : engineNativePresent && engineNativeRaw == expectedTransport ? "instance" : "flattened";
                int engineLive = engineEntity[mapping.EngineTag];
                int canonicalBase = canonical.GetTag(mapping.NativeTag.Value);
                int entityDefinitionValue = entityDefinition?.GetTag(mapping.NativeTag.Value) ?? 0;
                int expectedDefinition = 0;
                bool definitionApplicable = NativeUIProjection.TryGetAuditDefinitionTag(
                    definitionKind == "canonical", cardId, nativeTag, out expectedDefinition);
                bool transportMismatch = !NativeUIProjection.TransportTagMatches(
                    nativePresent, nativeLive, expectedPresent, expectedTransport);
#if STANDARD_PROOF
                if (!match.RequiredLiveTagMatches(engineEntity, nativeTag, nativePresent, nativeLive))
                {
                    transportMismatch = true;
                    transportSource += "|requiredLiveMismatch";
                }
#endif
                bool definitionMismatch = !NativeUIProjection.DefinitionTagMatches(
                    definitionApplicable, entityDefinitionValue, expectedDefinition);
                bool liveMismatch = transportMismatch || definitionMismatch;
                if (transportMismatch) transportMismatches++;
                if (definitionMismatch) definitionMismatches++;
                if (liveMismatch) fatalRows++;
                rows.Add(entity.GetEntityId() + "\t" + cardId + "\t"
                    + entity.GetControllerId() + "\t" + entity.GetZone() + "\t" + definitionKind + "\t"
                    + mapping.Name + "\t" + mapping.NativeTag.Value + "\t" + mapping.EngineTag + "\t"
                    + nativeLive + "\t" + engineLive + "\t" + canonicalBase + "\t" + entityDefinitionValue + "\t"
                    + liveMismatch + "\t" + nativePresent + "\t" + expectedPresent + "\t" + expectedTransport
                    + "\t" + transportSource + "\t" + (definitionApplicable ? expectedDefinition.ToString() : "n/a")
                    + "\t" + definitionApplicable + "\t" + transportMismatch + "\t" + definitionMismatch);
            }
        }
        var resources = new List<string> { "entityId\thero\tresource\tnative\tengine\tmismatch" };
        foreach (var player in new[] { match.Game.Player1, match.Game.Player2 })
        {
            Entity nativePlayer = front.GetEntityMap().Values.SingleOrDefault(entity => entity.GetEntityId() == player.Id);
            int earned = nativePlayer?.GetTag(GAME_TAG.CORPSES) ?? 0;
            int spent = nativePlayer?.GetTag(GAME_TAG.CORPSES_SPENT_THIS_GAME) ?? 0;
            int[] nativeValues = { earned, spent, Math.Max(0, earned - spent) };
            int engineEarned = player[(EngineGameTag)2186], engineSpent = player[(EngineGameTag)2639];
            int[] engineValues = { engineEarned, engineSpent, Math.Max(0, engineEarned - engineSpent) };
            string[] names = { "CORPSES", "CORPSES_SPENT_THIS_GAME", "CORPSES_AVAILABLE" };
            for (int i = 0; i < names.Length; i++)
            {
                bool mismatch = nativePlayer == null || nativeValues[i] != engineValues[i];
                if (mismatch) { transportMismatches++; fatalRows++; }
                resources.Add(player.Id + "\t" + player.Hero.Card.Id + "\t" + names[i] + "\t"
                    + nativeValues[i] + "\t" + engineValues[i] + "\t" + mismatch);
            }
        }
        File.WriteAllLines(Path.Combine(Reports, "native-player-resource-audit.tsv"), resources);
        rows.Add("#frame\tturn=" + match.Game.Turn + "\trows=" + (rows.Count - 1) + "\thiddenSkipped=" + hiddenSkipped
            + "\tunsupportedSkipped=" + unsupportedSkipped + "\tidentityRejected=" + identityRejected + "\tunrevealed=" + unrevealed
            + "\tmismatches=" + fatalRows + "\ttransportMismatches=" + transportMismatches
            + "\tdefinitionMismatches=" + definitionMismatches + "\tfatalRows=" + fatalRows);
        File.WriteAllLines(Path.Combine(Reports, "native-live-card-tag-audit.tsv"), rows);
    }
#endif
    public static void WriteStatus() => WriteStatus(false);
#if !SOLOSTONE_RELEASE
    private static string[] DeepStatusLines(CollectionManager manager)
    {
        var pack = UnityEngine.Object.FindFirstObjectByType<PackOpening>();
        var packCards = UnityEngine.Object.FindObjectsByType<PackOpeningCard>(FindObjectsSortMode.None);
        var packActorIds = packCards.Select(card => LocalPackCard.ReceiptKey(card.GetActor()?.GetEntityDef()?.GetCardId(),
            (int)(card.GetActor()?.GetPremium() ?? TAG_PREMIUM.NORMAL))).ToArray();
        var packDetails = packCards.Select(card => {
            var actor = card.GetActor();
            return "instance=" + card.GetInstanceID() + ":card=" + card.GetCardId() + ":definition=" + card.GetEntityDef()?.GetCardId()
                + ":actorInstance=" + actor?.GetInstanceID() + ":actor=" + actor?.GetEntityDef()?.GetCardId()
                + ":ready=" + card.IsReady() + ":revealed=" + card.IsRevealed()
                + ":visible=" + (actor != null && actor.gameObject.activeInHierarchy && actor.GetComponentsInChildren<Renderer>()
                    .Any(renderer => renderer.enabled && renderer.gameObject.activeInHierarchy && renderer.isVisible));
        });
        return new[] {
            string.Join("\n", CollectionActorStatus(manager)),
            "notifications=" + string.Join(",", UnityEngine.Object.FindObjectsByType<Notification>(FindObjectsSortMode.None)
                .Where(item => item.gameObject.activeInHierarchy).Select(item => item.GetType().Name + ":" + item.gameObject.name
                    + ":blocksAchievementToast=" + NotificationBlocksAchievementToast(item))),
            "collectionPageManager=" + (UnityEngine.Object.FindFirstObjectByType<CollectionManagerDisplay>()?.m_pageManager != null),
            string.Join("\n", DeckDiagnostics(manager)),
            "packReady=" + (pack != null && pack.IsReady()), "packDirector=" + (Field(pack, "m_director") != null),
            "nativePackActors=" + packCards.Length,
            "nativePackCardIds=" + string.Join(",", packCards.Select(card => card.GetCardId())),
            "nativePackActorIds=" + string.Join(",", packActorIds),
            "nativePackActorReceiptMatches=" + NativeUIProjection.ReceiptMatchesActors(
                revealDirector != null && revealDirector.IsMassPackOpening() ? massPageReceipt : receipt, packActorIds),
            "nativePackCards=" + string.Join(";", packDetails),
            "cardsPendingReveal=" + Field(Field(pack, "m_director"), "m_cardsPendingReveal")
        };
    }
#endif
    private static void WriteStatus(bool force)
    {
#if SOLOSTONE_RELEASE
        return; // lab state file; a public build writes none
#else
        var manager = CollectionManager.Get();
        var box = Box.Get();
        var pressDisabled = Field(box, "OnPressDisabledButtons") as HashSet<PegUIElement>;
        var journal = box?.GetSPJEntryButton();
        var popups = PopupDisplayManager.Get();
        var dialogs = DialogManager.Get();
        var personal = Profile.VisibleDeckSummaries();
        string scene = SceneMgr.IsInitialized() ? SceneMgr.Get().GetMode().ToString() : "none";
        if (StatusRoutine.DeepScanDue(scene, deepScanScene, force, Time.realtimeSinceStartup, deepScanAt, deepLines != null))
        {
            deepLines = DeepStatusLines(manager);
            deepScanAt = Time.realtimeSinceStartup; deepScanScene = scene;
        }
        File.WriteAllLines(Path.Combine(Reports, "native-ui-state.txt"), new[] {
            "splashActive=" + (SplashScreen.Get() != null && SplashScreen.Get().gameObject.activeInHierarchy),
            string.Join("\n", deepLines),
            "deepScanAgeSeconds=" + (Time.realtimeSinceStartup - deepScanAt).ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
            "runId=" + runId, "utc=" + DateTime.UtcNow.ToString("o"), "phase=" + phase, "ready=" + ready, "profileBound=True",
            "missing=" + missing, "elapsed=" + (Time.realtimeSinceStartup - began),
            "scene=" + scene,
            "transition=" + (SceneMgr.IsInitialized() && SceneMgr.Get().IsTransitioning()), "target=" + target,
            "popupShowing=" + (popups != null && popups.IsShowing),
            "dialogShowing=" + (dialogs != null && dialogs.ShowingDialog()),
            "dialogType=" + (Field(dialogs, "m_currentDialog")?.GetType().Name ?? "none"),
            "gameMenuShown=" + (GameMenu.Get() != null && GameMenu.Get().GameMenuIsShown()),
            "optionsMenuShown=" + (OptionsMenu.Get() != null && OptionsMenu.Get().IsShown()),
            "achievementToast=" + NativeAchievementToast.Diagnostics,
            "menuButtonActive=" + (BnetBar.Get()?.m_menuButton != null && BnetBar.Get().m_menuButton.gameObject.activeInHierarchy),
            "menuButtonInitialized=" + (Field(BnetBar.Get()?.m_menuButton, "m_highlightsByState") != null),
            "renderResolution=" + Screen.width + "x" + Screen.height,
            "fullscreen=" + Screen.fullScreen,
            "spectatorOpenJoin=" + Options.Get().GetBool(Option.SPECTATOR_OPEN_JOIN),
            "homeButton.Play=" + ButtonStatus(box?.m_PlayButton, pressDisabled),
            "homeButton.Packs=" + ButtonStatus(box?.m_OpenPacksButton, pressDisabled),
            "homeButton.Collection=" + ButtonStatus(box?.m_CollectionButton, pressDisabled),
            "homeButton.Arena=" + ButtonStatus(box?.m_ArenaButton, pressDisabled),
            "homeButton.Battlegrounds=" + ButtonStatus(box?.m_BattleGroundsButton, pressDisabled),
            "homeButton.Modes=" + ButtonStatus(box?.m_GameModesButton, pressDisabled),
            "homeButton.Store=" + ButtonStatus(box?.m_StoreButton, pressDisabled),
            "homeButton.Journal=present=" + (journal != null) + "|shown=" + (journal != null && journal.m_isButtonShown)
                + "|active=" + (journal != null && journal.gameObject.activeInHierarchy),
            "homeButton.LegacyJournal=" + ButtonStatus(box?.m_QuestLogButton, pressDisabled),
            "achieves=" + Field(manager, "m_achievesLoaded"), "netCache=" + Field(manager, "m_netCacheLoaded"), "collection=" + Field(manager, "m_collectionLoaded"),
            "collectionDisplay=" + (manager?.GetCollectibleDisplay() != null),
            "collectionDisplayReady=" + (manager?.GetCollectibleDisplay()?.IsReady() ?? false),
            "pendingCache=" + PendingCache(),
            "projectedDecks=" + string.Join(",", decks.Keys), "selected=" + selected, "playBound=" + (boundButton != null),
            "personalDeckIds=" + string.Join(",", personal.Select(deck => deck.Id)),
            "personalDeckNames=" + string.Join("|", personal.Select(deck => deck.Name)),
            "personalDeckCounts=" + string.Join(",", personal.Select(deck => deck.CardCount)),
            "personalDeckValid=" + string.Join(",", personal.Select(deck => deck.CardCount == deck.DeckSize)),
            "editedDraftId=" + editedDraftId, "lastDeckOperation=" + lastDeckOperation,
            "lastDeckError=" + (lastDeckError ?? "").Replace('\r', ' ').Replace('\n', ' '),
            "profilePacks=" + (active ? Profile.UnopenedPacks : 0),
            "profilePackSequence=" + (active ? Profile.PackSequence : 0),
            "profilePackPending=" + (active && Profile.PackRevealPending),
            "projectedPackCount=" + (active ? NativeUIProjection.ProjectedPackCount(Profile.UnopenedPacks, Profile.PendingPacks.Count, replayRunning) : 0),
            "receiptSequence=" + receiptSequence, "receipt=" + string.Join(",", receipt ?? new string[0]),
            "replayArmed=" + replayArmed, "replayRunning=" + replayRunning, "doneAcknowledged=" + doneAcknowledged,
            "packTransaction=" + transactionFacts, "liveGrantProof=" + liveGrantProof,
            "rewardPresentation=" + NativeRewardUI.Diagnostics,
            "resultsPresentation=" + NativeResultsUI.Diagnostics,
            "fixtureHash=" + baselineHash, "packStartHash=" + packStartHash, "packCommitHash=" + packCommitHash,
            "currentHash=" + (active ? StatusHash() : ""),
            "failure=" + failure.Replace('\r',' ').Replace('\n',' ')
        });
#endif
    }
}
