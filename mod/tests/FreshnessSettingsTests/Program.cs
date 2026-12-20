using System;
using System.IO;
using System.Text.Json;
using SpireAdvisor;
using SpireAdvisor.Advisor;

internal static class Program
{
    private static int _passed;

    private static void Check(bool condition, string name)
    {
        if (!condition)
        {
            throw new Exception("FAILED: " + name);
        }
        _passed++;
    }

    private static void Main()
    {
        try
        {
            FreshnessGenerationLifecycle();
            SuppressionRequiresEveryGuard();
            BusyPreservationRequiresPositiveTeammateWindow();
            SettingsPageMatrix();
            SettingsDependencyRules();
            SettingsAutomationTransitions();
            ConfigDefaultAndCompatibility();
            ScopedResetKeepsOtherPages();
            Console.WriteLine($"Freshness/settings tests passed: {_passed} checks");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine($"Stopped after {_passed} passing checks");
            Environment.ExitCode = 1;
        }
    }

    private static void FreshnessGenerationLifecycle()
    {
        AdviceFreshnessTracker t = new AdviceFreshnessTracker();
        Check(t.Freshness == AdviceFreshness.None && !t.HasAnswerGeneration, "starts with no advice");
        t.MarkStale();
        Check(t.Freshness == AdviceFreshness.None, "nothing becomes stale without an answer");

        long g1 = t.BeginRequest();
        Check(t.Freshness == AdviceFreshness.Pending && t.HasAnswerGeneration, "request starts pending");
        Check(t.AcceptReply(g1) && t.Freshness == AdviceFreshness.Fresh, "current reply becomes fresh");

        t.MarkStale();
        Check(t.Freshness == AdviceFreshness.Stale, "skipped change makes fresh advice stale");
        t.MarkStale();
        Check(t.Freshness == AdviceFreshness.Stale, "more skipped frames stay stale once");
        Check(t.AcceptReply(g1) && t.Freshness == AdviceFreshness.Stale, "retained answer does not become fresh again");

        long g2 = t.BeginRequest();
        Check(g2 == g1 + 1 && t.Freshness == AdviceFreshness.Pending, "re-enabling starts one new generation");
        Check(!t.AcceptReply(g1) && t.Freshness == AdviceFreshness.Pending, "late older reply is rejected");
        Check(t.AcceptReply(g2) && t.Freshness == AdviceFreshness.Fresh, "new generation restores freshness");

        long g3 = t.BeginRequest();
        t.MarkStale();
        Check(t.AcceptReply(g3) && t.Freshness == AdviceFreshness.Stale,
            "reply already in flight before a skipped card stays stale");

        t.FailCurrent();
        Check(t.Freshness == AdviceFreshness.None && !t.HasAnswerGeneration, "failure removes claim to advice");
        t.Clear();
        Check(!t.AcceptReply(g3) && t.Freshness == AdviceFreshness.None, "clear invalidates outstanding reply");
    }

    private static void SuppressionRequiresEveryGuard()
    {
        bool Base(bool recompute = false, bool multi = true, bool ask = true, bool peek = false,
            bool input = false, AdviceChangeCause cause = AdviceChangeCause.TeammateCard,
            bool unchanged = true, bool has = true) =>
            AdviceRecomputePolicy.Suppress(recompute, multi, ask, peek, input, cause, unchanged, has);

        Check(Base(), "confirmed unchanged teammate card may be suppressed when recompute is off");
        Check(!Base(recompute: true), "default on setting always recomputes");
        Check(!Base(multi: false), "single-player never suppresses");
        Check(!Base(ask: false), "only a local Ask decision qualifies");
        Check(!Base(peek: true), "map peek is never suppressed");
        Check(!Base(input: true), "pending local input must recompute");
        Check(!Base(cause: AdviceChangeCause.Unknown), "unknown attribution must recompute");
        Check(!Base(unchanged: false), "local-relevant change must recompute");
        Check(!Base(has: false), "without a prior advice generation normal inference runs");
    }

    private static void SettingsPageMatrix()
    {
        Check(SettingsVisibility.RuntimeMode(false, 1) == SettingsRuntimeMode.Menu, "outside a run is preview");
        Check(SettingsVisibility.RuntimeMode(true, 1) == SettingsRuntimeMode.SoloRun, "one player is solo");
        Check(SettingsVisibility.RuntimeMode(true, 2) == SettingsRuntimeMode.CoopRun, "two players is co-op");

        foreach (SettingsPage page in new[] { SettingsPage.Common, SettingsPage.Solo, SettingsPage.Coop })
        {
            Check(SettingsVisibility.IsPageAvailable(SettingsRuntimeMode.Menu, page), "menu previews every page");
        }
        Check(SettingsVisibility.IsPageAvailable(SettingsRuntimeMode.SoloRun, SettingsPage.Common), "solo keeps common");
        Check(SettingsVisibility.IsPageAvailable(SettingsRuntimeMode.SoloRun, SettingsPage.Solo), "solo shows solo");
        Check(!SettingsVisibility.IsPageAvailable(SettingsRuntimeMode.SoloRun, SettingsPage.Coop), "solo hides co-op");
        Check(SettingsVisibility.IsPageAvailable(SettingsRuntimeMode.CoopRun, SettingsPage.Common), "co-op keeps common");
        Check(!SettingsVisibility.IsPageAvailable(SettingsRuntimeMode.CoopRun, SettingsPage.Solo), "co-op hides solo");
        Check(SettingsVisibility.IsPageAvailable(SettingsRuntimeMode.CoopRun, SettingsPage.Coop), "co-op shows co-op");

        Check(SettingsVisibility.ResolvePage(SettingsRuntimeMode.SoloRun, SettingsPage.Coop) == SettingsPage.Solo,
            "start of solo run moves a co-op preview to solo");
        Check(SettingsVisibility.ResolvePage(SettingsRuntimeMode.CoopRun, SettingsPage.Solo) == SettingsPage.Coop,
            "start of co-op run moves a solo preview to co-op");
        Check(SettingsVisibility.ResolvePage(SettingsRuntimeMode.CoopRun, SettingsPage.Common) == SettingsPage.Common,
            "common survives mode change");
    }

    private static void BusyPreservationRequiresPositiveTeammateWindow()
    {
        bool Base(bool recompute = false, bool multi = true, bool ask = true, bool has = true,
            bool input = false, bool sig = true, bool window = true) =>
            AdviceRecomputePolicy.PreserveAcrossBusy(recompute, multi, ask, has, input, sig, window);

        Check(Base(), "off switch may carry a local Ask through a teammate busy interval");
        Check(!Base(recompute: true), "default on setting keeps normal Busy clearing");
        Check(!Base(multi: false), "solo never preserves stale advice across Busy");
        Check(!Base(ask: false), "only an already shown local Ask can be retained");
        Check(!Base(has: false), "no answer generation means nothing to retain");
        Check(!Base(input: true), "new local input invalidates retention");
        Check(!Base(sig: false), "without a local signature no later equality can be proven");
        Check(!Base(window: false), "only a positive teammate-card window starts retention");
    }

    private static void SettingsDependencyRules()
    {
        Check(SettingsVisibility.ShowSoloAssist(SettingsPage.Solo), "assist on solo page");
        Check(!SettingsVisibility.ShowSoloAssist(SettingsPage.Coop), "assist never on co-op page");
        Check(!SettingsVisibility.ShowRecomputeAfterTeammateCard(SettingsPage.Solo, true), "recompute is co-op-only");
        Check(!SettingsVisibility.ShowRecomputeAfterTeammateCard(SettingsPage.Coop, false), "recompute hidden with advice off");
        Check(SettingsVisibility.ShowRecomputeAfterTeammateCard(SettingsPage.Coop, true), "recompute shown with advice on");
        Check(!SettingsVisibility.ShowSharedExecutorBypass(SettingsPage.Coop, false), "bypass hidden with advice off");
        Check(SettingsVisibility.ShowSharedExecutorBypass(SettingsPage.Coop, true), "bypass shown on co-op page with advice on");
        Check(!SettingsVisibility.ShowSharedExecutorBypass(SettingsPage.Solo, true), "bypass never shown on solo page");
        Check(!SettingsVisibility.ShowSoloAutomationDetails(SettingsPage.Solo, false), "solo timing hidden with Auto-Play off");
        Check(SettingsVisibility.ShowSoloAutomationDetails(SettingsPage.Solo, true), "solo timing shown with Auto-Play on");
        Check(!SettingsVisibility.ShowCoopAutomationDetails(SettingsPage.Coop, false), "co-op test timing hidden by default");
        Check(SettingsVisibility.ShowCoopAutomationDetails(SettingsPage.Coop, true), "co-op test timing shown after opt-in");
        Check(SettingsVisibility.ShowYieldFields(SettingsPage.Coop, true, "yield"), "yield fields follow pattern");
        Check(!SettingsVisibility.ShowYieldFields(SettingsPage.Coop, true, "cooldown"), "cooldown hides yield fields");
        Check(SettingsVisibility.ShowCooldownFields(SettingsPage.Coop, true, "cooldown"), "cooldown fields follow pattern");
        Check(!SettingsVisibility.ShowCooldownFields(SettingsPage.Coop, false, "cooldown"), "disabled automation hides pattern fields");
        Check(!SettingsVisibility.ShowYieldFields(SettingsPage.Solo, true, "yield"), "pattern fields never shown in solo");
    }

    private static void ConfigDefaultAndCompatibility()
    {
        Config fresh = new Config();
        Check(fresh.MultiplayerRecomputeAfterTeammateCard, "recompute defaults on");
        Check(!fresh.MultiplayerAllowSharedExecutorBusy, "experimental shared-executor bypass defaults off");
        string dir = Path.Combine(Path.GetTempPath(), "spire-advisor-settings-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string oldPath = Path.Combine(dir, "old.json");
            File.WriteAllText(oldPath, "{\"multiplayer_advisor_enabled\":true}");
            Config old = Config.Load(oldPath);
            Check(old.MultiplayerAdvisorEnabled, "old config still loads enabled flags");
            Check(old.MultiplayerRecomputeAfterTeammateCard, "old config without new field keeps previous behavior");
            Check(!old.MultiplayerAllowSharedExecutorBusy, "old config without bypass field defaults to waiting");

            old.MultiplayerRecomputeAfterTeammateCard = false;
            old.Save(oldPath);
            Config saved = Config.Load(oldPath);
            Check(!saved.MultiplayerRecomputeAfterTeammateCard, "switch-off persists");
            string json = File.ReadAllText(oldPath);
            using JsonDocument doc = JsonDocument.Parse(json);
            Check(!doc.RootElement.GetProperty("multiplayer_recompute_after_teammate_card").GetBoolean(),
                "config uses the documented JSON key");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void SettingsAutomationTransitions()
    {
        Check(SettingsAutomationPolicy.RuntimeAutoplayAfterCoopSwitch(true),
            "enabling the co-op automation switch arms runtime Auto-Play immediately");
        Check(!SettingsAutomationPolicy.RuntimeAutoplayAfterCoopSwitch(false),
            "disabling the co-op automation switch stops runtime Auto-Play");
        Check(SettingsAutomationPolicy.ShowLocalAutoplayToggle(SettingsPage.Solo, false),
            "solo page always offers the explicit Auto-Play toggle");
        Check(!SettingsAutomationPolicy.ShowLocalAutoplayToggle(SettingsPage.Coop, false),
            "co-op Auto-Play toggle stays hidden before explicit opt-in");
        Check(SettingsAutomationPolicy.ShowLocalAutoplayToggle(SettingsPage.Coop, true),
            "co-op Auto-Play toggle is shown after explicit opt-in");
        Check(!SettingsAutomationPolicy.ShowLocalAutoplayToggle(SettingsPage.Common, true),
            "common page never shows a mode-specific Auto-Play toggle");
    }

    private static Config NonDefaults()
    {
        return new Config
        {
            Language = "en",
            TopN = 15,
            ScanIntervalMs = 777,
            AutoManageServer = false,
            AssistClickEnabled = true,
            AutoplayAutoRestart = true,
            AutoplayGameMode = "DREAD",
            AutoplayAscension = 7,
            AutoplayDelayCombatCardMs = 123,
            AutoplayDelayGameOverMs = 2345,
            BackgroundKeepAlive = false,
            MultiplayerAdvisorEnabled = true,
            MultiplayerRecomputeAfterTeammateCard = false,
            MultiplayerAllowSharedExecutorBusy = true,
            MultiplayerAutoplayEnabled = true,
            MultiplayerPlayPattern = "yield",
            MultiplayerYieldChancePercent = 77,
            MultiplayerYieldMaxDelayMs = 4000,
        };
    }

    private static void ScopedResetKeepsOtherPages()
    {
        Config common = NonDefaults();
        common.ResetSettings(SettingsResetScope.Common);
        Check(common.TopN == 8 && common.ScanIntervalMs == 100 && common.Language == "auto" && common.AutoManageServer,
            "common page reset includes the displayed server toggle");
        Check(common.MultiplayerRecomputeAfterTeammateCard == false && common.MultiplayerAdvisorEnabled
              && common.MultiplayerAllowSharedExecutorBusy,
            "common reset keeps co-op values");
        Check(common.AssistClickEnabled && common.AutoplayDelayCombatCardMs == 123,
            "common reset keeps solo values");
        Check(!common.BackgroundKeepAlive && common.AutoManageServer,
            "common reset applies server default but keeps solo-only value");

        Config solo = NonDefaults();
        solo.ResetSettings(SettingsResetScope.Solo);
        Check(!solo.AssistClickEnabled && !solo.AutoplayAutoRestart && solo.AutoplayAscension == -1
              && solo.AutoplayDelayCombatCardMs == 650 && solo.AutoplayDelayGameOverMs == 4000,
            "solo reset covers single-player-only and its timing values");
        Check(solo.TopN == 15 && !solo.MultiplayerRecomputeAfterTeammateCard && solo.MultiplayerAutoplayEnabled,
            "solo reset keeps common and co-op values");
        Check(solo.MultiplayerAllowSharedExecutorBusy, "solo reset keeps the co-op bypass value");
        Check(!solo.AutoManageServer && solo.BackgroundKeepAlive,
            "solo reset keeps common server value and restores its displayed keep-alive default");

        Config coop = NonDefaults();
        coop.ResetSettings(SettingsResetScope.Coop);
        Check(!coop.MultiplayerAdvisorEnabled && coop.MultiplayerRecomputeAfterTeammateCard
              && !coop.MultiplayerAllowSharedExecutorBusy
              && !coop.MultiplayerAutoplayEnabled && coop.MultiplayerPlayPattern == "seize"
              && coop.MultiplayerYieldChancePercent == 35 && coop.AutoplayDelayCombatCardMs == 650,
            "co-op reset covers co-op features and shown test timings");
        Check(coop.AutoplayAutoRestart && coop.AutoplayGameMode == "DREAD" && coop.AutoplayDelayGameOverMs == 2345,
            "co-op reset keeps single-player-only values");
        Check(!coop.BackgroundKeepAlive, "co-op reset keeps the hidden single-player-only keep-alive value");
        Check(!coop.AutoManageServer, "co-op reset keeps the common server value");
        Check(coop.Language == "en" && coop.ScanIntervalMs == 777, "co-op reset keeps common values");
    }
}
