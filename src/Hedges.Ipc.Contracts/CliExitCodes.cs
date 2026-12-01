namespace Hedges.Ipc.Contracts;

/// <summary>
/// Standardized CLI exit codes per FR-117..FR-119 and Architecture 04 Section 3.3.
/// </summary>
public static class CliExitCodes
{
    public const int Success = 0;
    public const int RuntimeError = 1;
    public const int InvalidArguments = 2;
    public const int HostNotRunning = 3;
    public const int NotFound = 4;
}

/// <summary>
/// Canonical JSON-RPC 2.0 method names shared between hedges.exe, hedges-host.exe, and --settings.
/// </summary>
public static class IpcMethods
{
    public const string PortalCreate = "portal.create";
    public const string PortalList = "portal.list";
    public const string PortalClose = "portal.close";

    public const string LayoutApply = "layout.apply";
    public const string LayoutList = "layout.list";

    public const string ProfileApply = "profile.apply";
    public const string ProfileList = "profile.list";

    public const string StatePrivacy = "state.privacy";
    public const string StateQuickHide = "state.quickhide";
    public const string StatePeek = "state.peek";

    public const string RulesRun = "rules.run";

    public const string PreviewBegin = "preview.begin";
    public const string PreviewStylePatch = "preview.stylePatch";
    public const string PreviewCommit = "preview.commit";
    public const string PreviewRevert = "preview.revert";

    public const string SettingsGetState = "settings.getState";
    public const string SettingsUpdateGeneral = "settings.updateGeneral";
    public const string SettingsUpdatePrivacy = "settings.updatePrivacy";
    public const string SettingsUpdateHotkeys = "settings.updateHotkeys";
    public const string SettingsRuleUpsert = "settings.ruleUpsert";
    public const string SettingsRuleDelete = "settings.ruleDelete";
    public const string SettingsSnapshotCreate = "settings.snapshotCreate";
    public const string SettingsSnapshotRestore = "settings.snapshotRestore";
    public const string SettingsOnboardingApply = "settings.onboardingApply";
    public const string SettingsExportBundle = "settings.exportBundle";
    public const string SettingsImportBundle = "settings.importBundle";
}
