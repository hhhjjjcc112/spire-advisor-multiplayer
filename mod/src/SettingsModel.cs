namespace SpireAdvisor;

/// <summary>Top-level settings pages. Shared display/model/server options live on Common.</summary>
public enum SettingsPage
{
    Common,
    Solo,
    Coop,
}

/// <summary>Where the player is right now. Menu is a configuration preview, not a game mode.</summary>
public enum SettingsRuntimeMode
{
    Menu,
    SoloRun,
    CoopRun,
}

/// <summary>
/// Pure mode and dependency rules for the settings panel. Kept outside Godot so the page matrix can be tested.
/// Changing pages only changes what is visible; no config value is ever scoped or cleared here.
/// </summary>
public static class SettingsVisibility
{
    public static SettingsRuntimeMode RuntimeMode(bool inRun, int playerCount)
    {
        if (!inRun || playerCount <= 0)
        {
            return SettingsRuntimeMode.Menu;
        }
        return playerCount > 1 ? SettingsRuntimeMode.CoopRun : SettingsRuntimeMode.SoloRun;
    }

    public static bool IsPageAvailable(SettingsRuntimeMode mode, SettingsPage page)
    {
        if (mode == SettingsRuntimeMode.SoloRun)
        {
            return page != SettingsPage.Coop;
        }
        if (mode == SettingsRuntimeMode.CoopRun)
        {
            return page != SettingsPage.Solo;
        }
        return true;
    }

    /// <summary>
    /// Resolve a requested page after a run starts/ends or a preview changes. Inside a run, opening the other
    /// mode's page falls back to that run's own page; Common always stays Common.
    /// </summary>
    public static SettingsPage ResolvePage(SettingsRuntimeMode mode, SettingsPage requested)
    {
        if (IsPageAvailable(mode, requested))
        {
            return requested;
        }
        if (mode == SettingsRuntimeMode.SoloRun)
        {
            return SettingsPage.Solo;
        }
        if (mode == SettingsRuntimeMode.CoopRun)
        {
            return SettingsPage.Coop;
        }
        return SettingsPage.Common;
    }

    /// <summary>The manual F9 single-step assist is never shown on the co-op page.</summary>
    public static bool ShowSoloAssist(SettingsPage page) => page == SettingsPage.Solo;

    /// <summary>Recalculation is a co-op advice setting and is meaningful only while co-op advice is enabled.</summary>
    public static bool ShowRecomputeAfterTeammateCard(SettingsPage page, bool multiplayerAdvisorEnabled)
        => page == SettingsPage.Coop && multiplayerAdvisorEnabled;

    /// <summary>
    /// Experimental input-while-ally-animates option. It only affects advice/inputs in co-op and stays hidden
    /// while co-op advice is disabled; its default is always off.
    /// </summary>
    public static bool ShowSharedExecutorBypass(SettingsPage page, bool multiplayerAdvisorEnabled)
        => page == SettingsPage.Coop && multiplayerAdvisorEnabled;

    /// <summary>Single-player Auto-Play controls only on the single-player page.</summary>
    public static bool ShowSoloAutomationDetails(SettingsPage page, bool autoplayEnabled)
        => page == SettingsPage.Solo && autoplayEnabled;

    /// <summary>Co-op automation details appear only after the high-risk test switch is explicitly enabled.</summary>
    public static bool ShowCoopAutomationDetails(SettingsPage page, bool multiplayerAutoplayEnabled)
        => page == SettingsPage.Coop && multiplayerAutoplayEnabled;

    /// <summary>Pattern selectors and their delays only belong to the enabled co-op automation test group.</summary>
    public static bool ShowCoopPattern(SettingsPage page, bool multiplayerAutoplayEnabled)
        => ShowCoopAutomationDetails(page, multiplayerAutoplayEnabled);

    public static bool ShowYieldFields(SettingsPage page, bool multiplayerAutoplayEnabled, string? pattern)
        => ShowCoopPattern(page, multiplayerAutoplayEnabled)
           && Game.MultiplayerPlayPolicy.NormalizePattern(pattern) == Game.MultiplayerPlayPattern.Yield;

    public static bool ShowCooldownFields(SettingsPage page, bool multiplayerAutoplayEnabled, string? pattern)
        => ShowCoopPattern(page, multiplayerAutoplayEnabled)
           && Game.MultiplayerPlayPolicy.NormalizePattern(pattern) == Game.MultiplayerPlayPattern.Cooldown;
}

/// <summary>
/// Runtime Auto-Play transitions for settings toggles. Entering a co-op run forces runtime Auto-Play off
/// while <c>multiplayer_autoplay_enabled</c> is disabled, so toggling that high-risk switch must drive the
/// runtime state directly instead of only changing the permission flag.
/// </summary>
public static class SettingsAutomationPolicy
{
    /// <summary>Desired runtime Auto-Play state after flipping the co-op high-risk automation switch.</summary>
    public static bool RuntimeAutoplayAfterCoopSwitch(bool coopAutomationEnabled) => coopAutomationEnabled;

    /// <summary>The explicit local Auto-Play toggle appears in solo settings and in the opted-in co-op group.</summary>
    public static bool ShowLocalAutoplayToggle(SettingsPage page, bool coopAutomationEnabled)
        => page == SettingsPage.Solo
           || (page == SettingsPage.Coop && SettingsVisibility.ShowCoopAutomationDetails(page, coopAutomationEnabled));
}

public enum SettingsResetScope
{
    Common,
    Solo,
    Coop,
}
