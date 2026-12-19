using System;
using System.Text.Json;
using SpireAdvisor;
using SpireAdvisor.Game;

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

    private static void Near(double actual, double expected, string name)
    {
        Check(Math.Abs(actual - expected) < 1e-9, $"{name} (actual={actual}, expected={expected})");
    }

    private static LocalPlayPacer YieldPacer(int chance = 100, int maxDelay = 1500)
    {
        LocalPlayPacer p = new LocalPlayPacer();
        p.ApplyConfig(MultiplayerPlayPattern.Yield, chance, maxDelay, 0);
        return p;
    }

    private static LocalPlayPacer CooldownPacer(int cooldownMs = 1200)
    {
        LocalPlayPacer p = new LocalPlayPacer();
        p.ApplyConfig(MultiplayerPlayPattern.Cooldown, 35, 1500, cooldownMs);
        return p;
    }

    private static void SeedLocalIdle(LocalPlayPacer p, double idleAtMs)
    {
        p.NotePlayerActionStarted();
        p.NoteBusy();
        p.NoteActionCompleted(true);
        p.NoteBusy();
        p.NoteIdle(idleAtMs);
    }

    private static void Main()
    {
        try
        {
            NormalizationAndClamps();
            ConfigDefaultsAndRoundTrip();
            SeizeIsUnchanged();
            YieldRollsAndDeadlines();
            YieldInvalidationAndProgress();
            CooldownOnlyAfterOwnCard();
            CooldownElapsedAndInvalidation();
            ConfigChangeClearsLocalHistory();
            SelectionUiGraceAndRevival();
            Console.WriteLine($"Play policy tests passed: {_passed} checks");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine($"Stopped after {_passed} passing checks");
            Environment.ExitCode = 1;
        }
    }

    private static void NormalizationAndClamps()
    {
        Check(MultiplayerPlayPolicy.NormalizePattern(null) == MultiplayerPlayPattern.Seize, "null defaults to seize");
        Check(MultiplayerPlayPolicy.NormalizePattern("") == MultiplayerPlayPattern.Seize, "empty defaults to seize");
        Check(MultiplayerPlayPolicy.NormalizePattern("unknown") == MultiplayerPlayPattern.Seize, "unknown defaults to seize");
        Check(MultiplayerPlayPolicy.NormalizePattern(" YIELD ") == MultiplayerPlayPattern.Yield, "yield normalized");
        Check(MultiplayerPlayPolicy.NormalizePattern("Cooldown") == MultiplayerPlayPattern.Cooldown, "cooldown normalized");
        Check(MultiplayerPlayPolicy.PatternId(MultiplayerPlayPattern.Yield) == "yield", "yield id");
        Check(MultiplayerPlayPolicy.PatternId(MultiplayerPlayPattern.Cooldown) == "cooldown", "cooldown id");
        Check(MultiplayerPlayPolicy.PatternId(MultiplayerPlayPattern.Seize) == "seize", "seize id");

        LocalPlayPacer p = new LocalPlayPacer();
        Check(p.Pattern == MultiplayerPlayPattern.Seize && p.YieldChancePercent == 35
            && p.YieldMaxDelayMs == 1500 && p.OwnCooldownMs == 1200, "pacer defaults");
        p.ApplyConfig(MultiplayerPlayPattern.Yield, 150, -5, 99999);
        Check(p.Pattern == MultiplayerPlayPattern.Yield && p.YieldChancePercent == 100
            && p.YieldMaxDelayMs == 300 && p.OwnCooldownMs == 5000, "upper/lower clamps");
        p.ApplyConfig(MultiplayerPlayPattern.Yield, -10, 99999, -2);
        Check(p.YieldChancePercent == 0 && p.YieldMaxDelayMs == 5000 && p.OwnCooldownMs == 0, "opposite clamps");
    }

    private static void SeizeIsUnchanged()
    {
        LocalPlayPacer p = new LocalPlayPacer();
        p.ApplyConfig(MultiplayerPlayPattern.Seize, 100, 1500, 5000);
        p.NotePlayerActionStarted();
        p.NoteBusy();
        p.NoteActionCompleted(true);
        p.NoteBusy();
        p.NoteIdle(1000);
        PlayGateResult r = p.Evaluate(1001, 9, true, new PlayGateRolls(0.0, 0.0));
        Check(r.Decision == PlayGateDecision.Allow && r.Reason == PlayWaitReason.None && !p.IsWaiting, "seize always allows");
    }

    private static void ConfigDefaultsAndRoundTrip()
    {
        Config defaults = new Config();
        Check(defaults.MultiplayerPlayPattern == "seize", "config default pattern");
        Check(defaults.MultiplayerYieldChancePercent == 35 && defaults.MultiplayerYieldMaxDelayMs == 1500
            && defaults.MultiplayerOwnCooldownMs == 1200, "config default pacing values");

        string json = JsonSerializer.Serialize(defaults);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        Check(root.GetProperty("multiplayer_play_pattern").GetString() == "seize", "config JSON pattern key");
        Check(root.GetProperty("multiplayer_yield_chance_percent").GetInt32() == 35, "config JSON yield chance key");
        Check(root.GetProperty("multiplayer_yield_max_delay_ms").GetInt32() == 1500, "config JSON max delay key");
        Check(root.GetProperty("multiplayer_own_cooldown_ms").GetInt32() == 1200, "config JSON cooldown key");

        Config loaded = JsonSerializer.Deserialize<Config>(json) ?? throw new Exception("config round-trip returned null");
        loaded.MultiplayerPlayPattern = "  Cooldown ";
        loaded.MultiplayerYieldChancePercent = 500;
        loaded.MultiplayerYieldMaxDelayMs = 10;
        loaded.MultiplayerOwnCooldownMs = -5;
        loaded.ClampTimings();
        Check(loaded.MultiplayerPlayPattern == "cooldown", "config normalized pattern");
        Check(loaded.MultiplayerYieldChancePercent == 100 && loaded.MultiplayerYieldMaxDelayMs == 300
            && loaded.MultiplayerOwnCooldownMs == 0, "config clamps pacing values");
        loaded.MultiplayerPlayPattern = "not-a-pattern";
        loaded.ClampTimings();
        Check(loaded.MultiplayerPlayPattern == "seize", "unknown stored pattern falls back to seize");
        loaded.MultiplayerPlayPattern = "yield";
        loaded.ResetSettingsToDefaults();
        Check(loaded.MultiplayerPlayPattern == "seize" && loaded.MultiplayerYieldChancePercent == 35
            && loaded.MultiplayerYieldMaxDelayMs == 1500 && loaded.MultiplayerOwnCooldownMs == 1200, "reset restores pacing defaults");
    }

    private static void YieldRollsAndDeadlines()
    {
        LocalPlayPacer noPeers = YieldPacer();
        Check(noPeers.Evaluate(1000, 1, false, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "yield never waits without another candidate");

        LocalPlayPacer noChance = YieldPacer(chance: 0);
        Check(noChance.Evaluate(1000, 1, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "zero yield chance allows");

        LocalPlayPacer p = YieldPacer(chance: 100, maxDelay: 1500);
        PlayGateResult waitMin = p.Evaluate(1000, 1, true, new PlayGateRolls(0.0, 0.0));
        Check(waitMin.Decision == PlayGateDecision.Wait && waitMin.Reason == PlayWaitReason.RandomYield, "full yield rolls a defer");
        Near(waitMin.AllowAtMs, 1200, "minimum random defer");
        Check(p.IsWaiting && p.WaitingReason == PlayWaitReason.RandomYield, "pacer reports local wait");

        PlayGateResult sameAttempt = p.Evaluate(1199, 1, true, new PlayGateRolls(0.9, 0.9));
        Check(sameAttempt.Decision == PlayGateDecision.Wait, "same opportunity does not reroll");
        Near(sameAttempt.AllowAtMs, 1200, "same opportunity keeps deadline");
        PlayGateResult allowed = p.Evaluate(1200, 1, true, new PlayGateRolls(0.9, 0.9));
        Check(allowed.Decision == PlayGateDecision.Allow && allowed.Reason == PlayWaitReason.RandomYield && !p.IsWaiting, "deadline allows and reports prior reason");
        Check(p.Evaluate(1201, 1, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "allowed opportunity stays allowed");

        LocalPlayPacer max = YieldPacer(chance: 100, maxDelay: 1500);
        PlayGateResult waitMax = max.Evaluate(500, 2, true, new PlayGateRolls(0.0, 0.999999));
        Near(waitMax.AllowAtMs, 2000, "maximum random defer");

        LocalPlayPacer threshold = YieldPacer(chance: 35);
        Check(threshold.Evaluate(1000, 3, true, new PlayGateRolls(0.349999, 0.5)).Decision == PlayGateDecision.Wait, "just below yield chance defers");
        LocalPlayPacer threshold2 = YieldPacer(chance: 35);
        Check(threshold2.Evaluate(1000, 3, true, new PlayGateRolls(0.35, 0.5)).Decision == PlayGateDecision.Allow, "at yield chance proceeds");

        LocalPlayPacer reroll = YieldPacer(chance: 50, maxDelay: 1000);
        Check(reroll.Evaluate(1000, 4, true, new PlayGateRolls(0.10, 0.5)).Decision == PlayGateDecision.Wait, "first opportunity defers");
        Check(reroll.Evaluate(1100, 5, true, new PlayGateRolls(0.90, 0.5)).Decision == PlayGateDecision.Allow, "new opportunity key rerolls");

        LocalPlayPacer earlyRelease = YieldPacer();
        Check(earlyRelease.Evaluate(1000, 6, true, new PlayGateRolls(0.0, 1.0)).Decision == PlayGateDecision.Wait, "yield wait started");
        Check(earlyRelease.Evaluate(1050, 6, false, new PlayGateRolls(0.0, 1.0)).Decision == PlayGateDecision.Allow, "no remaining peer releases early");
    }

    private static void YieldInvalidationAndProgress()
    {
        LocalPlayPacer p = YieldPacer(chance: 50);
        p.Evaluate(1000, 1, true, new PlayGateRolls(0.0, 0.0));
        p.NoteBusy();
        Check(!p.IsWaiting, "busy engine cancels yield wait");
        p.NoteIdle(1500);
        PlayGateResult afterBusy = p.Evaluate(1501, 1, true, new PlayGateRolls(0.99, 0.5));
        Check(afterBusy.Decision == PlayGateDecision.Allow, "new opportunity after busy rerolls even with same decision key");

        LocalPlayPacer q = YieldPacer(chance: 50);
        q.Evaluate(2000, 2, true, new PlayGateRolls(0.0, 0.2));
        q.NotePlayerActionStarted();
        Check(!q.IsWaiting, "observed other action cancels yield wait");
        q.NoteIdle(2500);
        Check(q.Evaluate(2501, 2, true, new PlayGateRolls(0.8, 0.7)).Decision == PlayGateDecision.Allow, "new opportunity after peer action");

        LocalPlayPacer all = YieldPacer();
        PlayGateResult r = all.Evaluate(3000, 3, true, new PlayGateRolls(0.0, 0.5));
        Check(r.Decision == PlayGateDecision.Wait, "all-yield first waits");
        Check(all.Evaluate(r.AllowAtMs, 3, true, new PlayGateRolls(0.0, 0.5)).Decision == PlayGateDecision.Allow, "all-yield earliest timer proceeds");
    }

    private static void CooldownOnlyAfterOwnCard()
    {
        LocalPlayPacer p = CooldownPacer(1200);
        SeedLocalIdle(p, 1000);
        PlayGateResult r = p.Evaluate(1650, 10, true, new PlayGateRolls(0.0, 0.0));
        Check(r.Decision == PlayGateDecision.Wait && r.Reason == PlayWaitReason.OwnCooldown, "cooldown waits after own card");
        Near(r.AllowAtMs, 2200, "cooldown starts at own-card idle time, includes normal delay");
        Check(p.Evaluate(2199, 10, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Wait, "cooldown still waiting before deadline");
        PlayGateResult done = p.Evaluate(2200, 10, true, new PlayGateRolls(0.0, 0.0));
        Check(done.Decision == PlayGateDecision.Allow && done.Reason == PlayWaitReason.OwnCooldown, "cooldown expires into allow");

        LocalPlayPacer other = CooldownPacer();
        other.NotePlayerActionStarted();
        other.NoteActionCompleted(false);
        other.NoteBusy();
        other.NoteIdle(1000);
        Check(other.Evaluate(1001, 11, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "peer was last actor: no local cooldown");

        LocalPlayPacer unknown = CooldownPacer();
        Check(unknown.Evaluate(1000, 12, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "unknown actor: allow");

        LocalPlayPacer noIdle = CooldownPacer();
        noIdle.NotePlayerActionStarted();
        Check(noIdle.Evaluate(1000, 13, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "own action still resolving: allow");

        LocalPlayPacer noPeers = CooldownPacer();
        SeedLocalIdle(noPeers, 1000);
        Check(noPeers.Evaluate(1650, 14, false, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "last remaining candidate allows");

        LocalPlayPacer off = CooldownPacer(0);
        SeedLocalIdle(off, 1000);
        Check(off.Evaluate(1001, 15, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "zero cooldown disables waiting");

        LocalPlayPacer late = CooldownPacer(1200);
        SeedLocalIdle(late, 1000);
        Check(late.Evaluate(2500, 16, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "already elapsed cooldown allows immediately");
    }

    private static void CooldownElapsedAndInvalidation()
    {
        LocalPlayPacer p = CooldownPacer();
        SeedLocalIdle(p, 1000);
        p.Evaluate(1650, 20, true, new PlayGateRolls(0.0, 0.0));
        p.NotePlayerActionStarted();
        Check(!p.IsWaiting && p.Evaluate(1651, 20, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "peer action cancels cooldown wait");

        LocalPlayPacer q = CooldownPacer();
        SeedLocalIdle(q, 1000);
        q.Evaluate(1650, 21, true, new PlayGateRolls(0.0, 0.0));
        q.NoteBusy();
        Check(!q.IsWaiting && q.Evaluate(1651, 21, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "busy/incomplete state cancels cooldown");

        LocalPlayPacer chain = CooldownPacer(1200);
        for (int card = 0; card < 4; card++)
        {
            double idle = 1000 + card * 3000;
            SeedLocalIdle(chain, idle);
            PlayGateResult r = chain.Evaluate(idle + 650, 30UL + (ulong)card, true, new PlayGateRolls(0.0, 0.0));
            Check(r.Decision == PlayGateDecision.Wait, $"consecutive card {card} is restrained");
            Near(r.AllowAtMs, idle + 1200, "every consecutive card gets its own full bounded window");
        }

        LocalPlayPacer earlyCancel = CooldownPacer();
        SeedLocalIdle(earlyCancel, 1000);
        Check(earlyCancel.Evaluate(1650, 41, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Wait, "cooldown wait started");
        Check(earlyCancel.Evaluate(1700, 41, false, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "no remaining candidates releases cooldown early");

        LocalPlayPacer oneShot = CooldownPacer();
        SeedLocalIdle(oneShot, 1000);
        Check(oneShot.Evaluate(1650, 42, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Wait, "own-card cooldown waits once");
        oneShot.NoteBusy();
        oneShot.NoteIdle(5000);
        Check(oneShot.Evaluate(5600, 43, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "later unrelated busy/idle never renews or retriggers the one-shot grant");

        LocalPlayPacer interrupted = CooldownPacer();
        interrupted.NotePlayerActionStarted();
        interrupted.NoteBusy();
        interrupted.NoteActionCompleted(true);
        interrupted.NotePlayerActionStarted();
        interrupted.NoteBusy();
        interrupted.NoteIdle(1000);
        Check(interrupted.Evaluate(1650, 44, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "intervening EndTurn/potion action clears cooldown eligibility");

        LocalPlayPacer resolvedThenPeer = CooldownPacer();
        SeedLocalIdle(resolvedThenPeer, 1000);
        resolvedThenPeer.NotePlayerActionStarted();
        Check(resolvedThenPeer.Evaluate(1650, 45, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "ally action after own idle clears the anchor");

        LocalPlayPacer cancelledCard = CooldownPacer();
        cancelledCard.NotePlayerActionStarted();
        cancelledCard.NoteBusy();
        cancelledCard.NoteIdle(1000);
        Check(cancelledCard.Evaluate(1650, 46, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "a queued PlayCard that never reaches Finished grants no cooldown");

        LocalPlayPacer hookAfterCard = CooldownPacer();
        hookAfterCard.NotePlayerActionStarted();
        hookAfterCard.NoteBusy();
        hookAfterCard.NoteActionCompleted(true);
        hookAfterCard.NoteBusy();
        hookAfterCard.NoteBusy();
        hookAfterCard.NoteIdle(1000);
        Check(hookAfterCard.Evaluate(1650, 47, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Wait, "internal hook busy ticks do not erase a completed own-card grant");

        LocalPlayPacer peerFinishedLater = CooldownPacer();
        peerFinishedLater.NotePlayerActionStarted();
        peerFinishedLater.NoteBusy();
        peerFinishedLater.NoteActionCompleted(true);
        peerFinishedLater.NotePlayerActionStarted();
        peerFinishedLater.NoteActionCompleted(false);
        peerFinishedLater.NoteBusy();
        peerFinishedLater.NoteIdle(1000);
        Check(peerFinishedLater.Evaluate(1650, 48, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "peer action finishing after our card means peer, not local, was last completed");
    }

    private static void ConfigChangeClearsLocalHistory()
    {
        LocalPlayPacer p = CooldownPacer(1200);
        SeedLocalIdle(p, 1000);
        p.Evaluate(1650, 50, true, new PlayGateRolls(0.0, 0.0));
        Check(p.IsWaiting, "wait active before same-config apply");
        p.ApplyConfig(MultiplayerPlayPattern.Cooldown, 35, 1500, 1200);
        Check(p.IsWaiting, "identical config preserves current local wait");
        p.ApplyConfig(MultiplayerPlayPattern.Cooldown, 35, 1500, 1500);
        Check(!p.IsWaiting && p.Evaluate(1651, 50, true, new PlayGateRolls(0.0, 0.0)).Decision == PlayGateDecision.Allow, "changed cooldown clears pending wait and actor history");

        LocalPlayPacer q = YieldPacer();
        q.Evaluate(2000, 51, true, new PlayGateRolls(0.0, 0.2));
        q.ApplyConfig(MultiplayerPlayPattern.Yield, 50, 1500, 0);
        Check(!q.IsWaiting, "changing yield chance cancels wait");
    }

    private static void SelectionUiGraceAndRevival()
    {
        SelectionUiWaitPolicy ui = new SelectionUiWaitPolicy();
        Check(ui.GraceMs == 3000 && !ui.Quarantined && ui.MissingUiSinceTicks == null, "selection UI grace defaults");
        Check(ui.MissingForMs(1000) == 0, "no missing duration before first observation");
        Check(ui.NoteUiMissing(1000) == SelectionUiWaitDecision.StillOpening, "first missing-UI observation starts grace");
        Check(ui.NoteUiMissing(3999) == SelectionUiWaitDecision.StillOpening, "still opening just before grace expires");
        Check(!ui.Quarantined && ui.MissingForMs(4000) == 3000, "elapsed missing time is tracked");
        Check(ui.NoteUiMissing(4000) == SelectionUiWaitDecision.Quarantined, "stale prompt is quarantined at grace boundary");
        Check(ui.Quarantined && ui.MissingForMs(9000) == 8000, "quarantined prompt stays marked");
        Check(ui.NoteUiMissing(9000) == SelectionUiWaitDecision.Quarantined, "quarantine remains sticky without UI");

        ui.NoteUiPresent();
        Check(!ui.Quarantined && ui.MissingUiSinceTicks == null, "real UI revives quarantined prompt and clears timer");
        Check(ui.NoteUiMissing(10000) == SelectionUiWaitDecision.StillOpening, "revived prompt gets a fresh opening grace");
        ui.NoteUiPresent();
        ui.NoteUiMissing(12000);
        ui.Reset();
        Check(!ui.Quarantined && ui.MissingUiSinceTicks == null, "run reset clears missing-UI state");

        SelectionUiWaitPolicy shortGrace = new SelectionUiWaitPolicy(50);
        Check(shortGrace.NoteUiMissing(100) == SelectionUiWaitDecision.StillOpening, "custom grace starts");
        Check(shortGrace.NoteUiMissing(150) == SelectionUiWaitDecision.Quarantined, "custom grace boundary");
        Check(shortGrace.MissingForMs(40) == 0, "backward clock never reports negative elapsed time");
    }
}
