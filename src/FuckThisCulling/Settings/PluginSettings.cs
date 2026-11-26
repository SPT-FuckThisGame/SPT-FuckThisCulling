using System;
using BepInEx.Configuration;
using FuckThisCulling.Native;
using FuckThisCulling.Overlay;

namespace FuckThisCulling;

/// <summary>
/// Every config bind, in the order ConfigurationManager discovers categories. Persisted sections and keys are stable; only display metadata (category,
/// display name, order, description, advanced flag) may change.
/// </summary>
/// <remarks>
/// Binding has no side effects beyond the <see cref="ConfigFile"/>: subscriptions and the native manager configuration stay with the Plugin
/// (<see cref="ConfigureNativeCullingManager"/>). Every description ends with its lifetime phrase: <b>Applies live.</b>, <b>Applies when Hi-Z starts.</b> or
/// <b>Applies when the next matched run starts.</b>; the per-property docs below repeat it. Keys listed in <c>RemovedSettings</c> are dropped from the
/// config once per start, and the saved value of <see cref="KeepAllResearchGeometryVisible"/> is discarded at every start.
/// </remarks>
internal sealed class PluginSettings
{
    #region Display categories and removed settings

    // Categories render in this order (bind order), numbered by importance; Debug is always last.
    private const string GeneralCategory = "1. General";
    private const string EligibilityCategory = "2. What gets culled";
    private const string DistanceCategory = "3. Distance culling (approximate)";
    private const string AccuracyCategory = "4. Accuracy and stability";
    private const string PerformanceCategory = "5. Performance";
    private const string NativeCullingCategory = "6. Native CullingManager";
    private const string DebugCategory = "9. Debug";

    /// <summary>
    /// Tag object ConfigurationManager consumes by field name. The plugin has no dependency on its assembly, so the plugin and overlay still work if that
    /// menu is absent; the field names are the contract and must not change.
    /// </summary>
    private sealed class ConfigurationManagerAttributes
    {
        /// <summary>Draws the entry in place of the default editor (the Notes, Status, Actions and native update-timings entries); null for ordinary entries.</summary>
        public Action<ConfigEntryBase> CustomDrawer;

        /// <summary>Hides the reset-to-default button; set whenever a <see cref="CustomDrawer"/> is present.</summary>
        public bool HideDefaultButton;

        /// <summary>Hides the setting name next to the editor; set whenever a <see cref="CustomDrawer"/> is present.</summary>
        public bool HideSettingName;

        /// <summary>Display category (one of the numbered category constants).</summary>
        public string Category;

        /// <summary>Display name shown instead of the persisted key.</summary>
        public string DispName;

        /// <summary>Description text shown in the menu; the same text as the <see cref="ConfigDescription"/>.</summary>
        public string Description;

        /// <summary>Marks the entry advanced; ConfigurationManager shows advanced entries only when its advanced toggle is on.</summary>
        public bool? IsAdvanced;

        /// <summary>Sort key within the category; ConfigurationManager sorts settings by descending order.</summary>
        public int Order;
    }

    // Keys of settings that no longer exist (section, key). Never rename a persisted key; delete a setting by listing it here.
    private static readonly (string Section, string Key)[] RemovedSettings =
    [
        ("Visibility", "StabilizeStationaryVisibilityInD"),
        ("Visibility", "StartDFromCurrentPerfectCullingVisibility"),
        ("Experiments", "ForceHiddenLodGroups"),
        ("Motion anticipation", "LeanMarginMaxPercent"),
        ("Motion anticipation", "TurnLeadMaxDegrees"),
        ("Controls", "Mode"),
        ("General", "Enabled"),
        ("Eligibility", "TreesOnlyInB"),
        ("Startup", "StartupLoadingBudgetMs"),
        ("Startup", "StartupRaidPreparationBudgetMs"),
        ("Startup", "StartupRaidHandoffBudgetMs"),
        ("Distant details", "LargeObjectVisibleSharePercent"),
        ("Distant details", "LargeObjectMinimumDistanceMetres"),
        ("Experiments", "QueryCadence"),
        ("Experiments", "ChangeDetection"),
        ("Controls", "ShadowExperimentScope"),
        ("Instrumentation", "OpticDepthProbe"),
        ("Suppression", "PreserveShadows"),
    ];

    #endregion

    #region General settings

    /// <summary>
    /// Master switch (<c>Controls/EnableHiZCulling</c>), also read by FuckTheseFX. Saved; once a raid has started it starts Hi-Z automatically, ending the raid
    /// returns to vanilla visibility and a runtime failure turns it off. Live: enabling it in a running raid runs the whole startup handoff in one blocking call.
    /// </summary>
    internal ConfigEntry<bool> EnableHiZCulling { get; }

    /// <summary>Shows the read-only performance overlay (<c>General/Overlay</c>). Live.</summary>
    internal ConfigEntry<bool> Overlay { get; }

    /// <summary>Screen corner of the overlay panel (<c>General/OverlayCorner</c>). Live.</summary>
    internal ConfigEntry<OverlayCorner> OverlayCorner { get; }

    /// <summary>Overlay size relative to the automatic screen-height scaling (<c>General/OverlayScale</c>, 0.65 to 1.75); the panel is clamped to the screen. Live.</summary>
    internal ConfigEntry<float> OverlayScale { get; }

    #endregion

    #region What gets culled settings

    /// <summary>Includes ordinary glass panes in Hi-Z culling (<c>Eligibility/IncludePanesInD</c>). Live; a change rebuilds the preparation.</summary>
    internal ConfigEntry<bool> IncludePanes { get; }

    /// <summary>
    /// Includes ordinary intact breakable windows when <see cref="IncludePanes"/> is on (<c>Eligibility/CullIntactWindowsInD</c>). Windows are restored before
    /// damage or mesh changes. Live; a change rebuilds the preparation.
    /// </summary>
    internal ConfigEntry<bool> CullWindows { get; }

    /// <summary>Includes settled ordinary loot (<c>Eligibility/CullLootInD</c>); motion or lifecycle changes restore it first. Live; a change rebuilds the preparation.</summary>
    internal ConfigEntry<bool> CullLoot { get; }

    /// <summary>
    /// Includes supported interactive objects whose movement and lifecycle can be tracked (<c>Eligibility/CullMovablesInD</c>); unknown physics or animation
    /// drivers stay visible. Live; a change rebuilds the preparation.
    /// </summary>
    internal ConfigEntry<bool> CullMovables { get; }

    /// <summary>
    /// Keeps the shadow of a Hi-Z-hidden object drawing while it lies within this many metres of the gameplay camera (<c>Suppression/PreservedShadowRadiusMetres</c>,
    /// 0 to 200); 0 turns it off. The distance is measured to the nearest point of the object's unpadded bounds, with a fixed hysteresis; objects are re-checked as
    /// the camera moves. Live.
    /// </summary>
    internal ConfigEntry<float> PreservedShadowRadius { get; }

    /// <summary>
    /// Shadow casters smaller than this diameter in metres are fully hidden even within <see cref="PreservedShadowRadius"/>
    /// (<c>Suppression/PreservedShadowMinDiameterMetres</c>, 0 to 20); 0 keeps every size. Applies when Hi-Z starts.
    /// </summary>
    internal ConfigEntry<float> PreservedShadowMinDiameter { get; }

    #endregion

    #region Distance culling settings

    /// <summary>Hides small distant objects without an occlusion proof (<c>Distance culling/CullSmallObjectsByDistance</c>); can hide visible objects. Applies when Hi-Z starts.</summary>
    internal ConfigEntry<bool> SmallObjectDistanceCull { get; }

    /// <summary>Maximum unpadded bounding-sphere diameter in metres for distance-only removal (<c>Distance culling/MaximumSmallObjectDiameterMetres</c>, 0.01 to 2). Applies when Hi-Z starts.</summary>
    internal ConfigEntry<float> SmallObjectDiameter { get; }

    /// <summary>Minimum distance in metres from the expanded object bounds for distance-only removal (<c>Distance culling/SmallObjectMinimumDistanceMetres</c>, 10 to 1000). Applies when Hi-Z starts.</summary>
    internal ConfigEntry<float> SmallObjectDistance { get; }

    /// <summary>Tiny distant detail policy (<c>Distant details/Policy</c>): conservative, tiny projected bounds, or tiny bounds plus tiny visibility holes. Live; a change rebuilds the preparation.</summary>
    internal ConfigEntry<DistantDetailPolicy> DetailPolicy { get; }

    /// <summary>Distance in metres from the nearest object bound beyond which approximate tiny-detail removal applies (<c>Distant details/MinimumDistanceMetres</c>, 25 to 1000). Live; a change rebuilds the preparation.</summary>
    internal ConfigEntry<float> DetailDistance { get; }

    /// <summary>
    /// Maximum projected width and height in display pixels, regardless of render scale, for hiding a distant detail without full occlusion (<c>Distant details/MaximumBoundsDiameterPixels</c>,
    /// 0.5 to 32). Defined at a 1440-pixel-high display and 75-degree vertical field of view; lower resolutions and wider views scale it down
    /// (<see cref="Engine.DetailPixelSpace.ThresholdScale"/>), never up. Live; a change rebuilds the preparation.
    /// </summary>
    internal ConfigEntry<float> DetailDiameter { get; }

    /// <summary>
    /// Visible display-pixel area tolerated by the tiny-gap policy (<c>Distant details/MaximumVisibleAreaPixels</c>, 0 to 64), at the same reference view as
    /// <see cref="DetailDiameter"/> and scaled by the square of its factor. Live; a change rebuilds the preparation.
    /// </summary>
    internal ConfigEntry<float> DetailVisibleArea { get; }

    /// <summary>
    /// Visible display-pixel area tolerated before revealing an already hidden (or currently occluded) object beyond <see cref="DetailDistance"/> under the tiny-gap
    /// policy (<c>Distant details/HeldGlimpseAreaPixels</c>, 0 to 64), at the same reference view as <see cref="DetailDiameter"/> and scaled by the square of its
    /// factor; 0 reveals on any visible pixel. Live; a change rebuilds the preparation.
    /// </summary>
    internal ConfigEntry<float> HeldGlimpseArea { get; }

    /// <summary>
    /// Largest percentage of its screen area a partly visible mesh decal may keep unoccluded and still be hidden (<c>Distant details/DecalVisibleSharePercent</c>,
    /// 0 to 100); 0 disables the decal policy. Live: takes effect on the next query, and a change invalidates once (retires results and proof, holds new hides until
    /// a fresh result) without a restore-all.
    /// </summary>
    internal ConfigEntry<float> DecalVisibleSharePercent { get; }

    /// <summary>
    /// Minimum nearest-bound distance in metres for the decal policy (<c>Distant details/DecalMinimumDistanceMetres</c>, 0 to 1000; default
    /// <see cref="SettingDefaults.DecalMinimumDistanceMetres"/>). Live, with the same single invalidation as <see cref="DecalVisibleSharePercent"/>.
    /// </summary>
    internal ConfigEntry<float> DecalMinimumDistanceMetres { get; }

    #endregion

    #region Accuracy and stability settings

    /// <summary>Successive accepted occluded results required before hiding (<c>Visibility/OccludedConfirmationQueries</c>, 1 to 256); the jitter-cycle requirement can raise it. Live.</summary>
    internal ConfigEntry<int> StableQueries { get; }

    /// <summary>Raises the required confirmations to cover the active TAA, DLSS or FSR jitter cycle (<c>Visibility/CoverNativeJitterCycle</c>). Live.</summary>
    internal ConfigEntry<bool> CoverJitterCycle { get; }

    /// <summary>Stops retrying an approximate tiny-gap hide that visibility disproved at a stationary view until the view or geometry changes (<c>Visibility/RememberDisprovedTinyHoleHides</c>). Live.</summary>
    internal ConfigEntry<bool> StabilizeTinyHoles { get; }

    /// <summary>Bounds expansion in metres for wind and motion (<c>Visibility/BoundsPaddingMetres</c>, 0 to 10); trees and moving objects always use it. Applies when Hi-Z starts.</summary>
    internal ConfigEntry<float> BoundsPadding { get; }

    /// <summary>Padding in metres for static non-tree meshes and panes (<c>Visibility/StaticMeshBoundsPaddingMetres</c>, -1 to 10); -1 uses <see cref="BoundsPadding"/>. Applies when Hi-Z starts.</summary>
    internal ConfigEntry<float> StaticBoundsPadding { get; }

    /// <summary>Multiplier applied to object bounds before visibility testing (<c>Visibility/BoundsScale</c>, 1 to 2, advanced); larger is more conservative. Applies when Hi-Z starts.</summary>
    internal ConfigEntry<float> BoundsScale { get; }

    /// <summary>Uses padded local-space oriented boxes for occlusion projection when safe (<c>Visibility/OrientedBounds</c>, advanced); static-batched, sheared or invalid bounds fall back to world-axis boxes, and false restores axis-aligned boxes exactly. Applies when Hi-Z starts.</summary>
    internal ConfigEntry<bool> OrientedBounds { get; }

    /// <summary>Camera travel in metres beyond which a query result may only reveal, not create new hides (<c>Visibility/MotionToleranceMetres</c>, 0.01 to 10). Live.</summary>
    internal ConfigEntry<float> MotionDistance { get; }

    /// <summary>Camera turn in degrees beyond which a query result may only reveal, not create new hides (<c>Visibility/MotionToleranceDegrees</c>, 0.1 to 45). Live.</summary>
    internal ConfigEntry<float> MotionAngle { get; }

    /// <summary>Age in frames beyond which a result cannot create new hides (<c>Visibility/MaxResultAgeFrames</c>, 1 to 12, advanced). Live.</summary>
    internal ConfigEntry<int> MaxAge { get; }

    /// <summary>Near-zone radius in metres around the camera inside which objects stay drawn instead of Hi-Z hidden (<c>Near zone/DistanceMetres</c>, 0 to 15); 0 disables the near zone. Live.</summary>
    internal ConfigEntry<float> NearZoneDistance { get; }

    /// <summary>Horizontal widening of the near zone in degrees beyond each side of the view (<c>Near zone/SidePaddingDegrees</c>, 5 to 25); no effect while <see cref="NearZoneDistance"/> is 0. Live.</summary>
    internal ConfigEntry<float> NearZoneSidePadding { get; }

    /// <summary>How far below the camera's eye height the near zone reaches in metres (<c>Near zone/BandBelowEyeMetres</c>, 0 to 5); no effect while <see cref="NearZoneDistance"/> is 0. Live.</summary>
    internal ConfigEntry<float> NearZoneBandBelow { get; }

    /// <summary>How far above the camera's eye height the near zone reaches in metres (<c>Near zone/BandAboveEyeMetres</c>, 0 to 5); no effect while <see cref="NearZoneDistance"/> is 0. Live.</summary>
    internal ConfigEntry<float> NearZoneBandAbove { get; }

    /// <summary>View depth in metres closer than which geometry in the centred screen box is ignored as an occluder (<c>Near occluders/IgnoreDepthMetres</c>, 0 to 1.5); 0 disables the near-occluder ignore. Live.</summary>
    internal ConfigEntry<float> NearIgnoreDepth { get; }

    /// <summary>
    /// View depth in metres a near-ignored sample is treated as (<c>Near occluders/IgnoreRangeMetres</c>, 10 to 100; default <see cref="SettingDefaults.NearIgnoreRangeMetres"/>): ignoring a near occluder
    /// never reveals geometry farther than this, because the ignored pixels still occlude beyond it. No effect while <see cref="NearIgnoreDepth"/> is 0. Live.
    /// </summary>
    internal ConfigEntry<float> NearIgnoreRange { get; }

    /// <summary>Width of the centred screen box as a percentage of the screen width (<c>Near occluders/IgnoreWidthPercent</c>, 0 to 100); no effect while <see cref="NearIgnoreDepth"/> is 0. Live.</summary>
    internal ConfigEntry<float> NearIgnoreWidth { get; }

    /// <summary>Height of the centred screen box as a percentage of the screen height (<c>Near occluders/IgnoreHeightPercent</c>, 0 to 100); no effect while <see cref="NearIgnoreDepth"/> is 0. Live.</summary>
    internal ConfigEntry<float> NearIgnoreHeight { get; }

    /// <summary>
    /// Ignores actors (own weapon and arms, bots, other players) as occluders and never lets them reveal hidden geometry, using the game's character and hands stencil
    /// (<c>Near occluders/IgnoreActors</c>); no effect if the stencil pass is unavailable. Live.
    /// </summary>
    internal ConfigEntry<bool> IgnoreActors { get; }

    #endregion

    #region Performance settings

    /// <summary>
    /// Disables the LODGroup once every renderer of a group has stayed hidden for 0.75 s (<c>Experiments/DisableHiddenLodGroups</c>); a reveal re-enables it first,
    /// immediately. Groups with shadow-only members, members outside Hi-Z ownership and Perfect Culling static cell groups are skipped. Applies when Hi-Z starts.
    /// </summary>
    internal ConfigEntry<bool> DisableHiddenLodGroups { get; }

    /// <summary>Slowly hides static objects behind the camera without an occlusion proof (<c>Experiments/OffscreenBehindHides</c>); never applies to owned, dynamic, loot, door or window renderers. Live: turning it off reveals everything it hid at once.</summary>
    internal ConfigEntry<bool> OffscreenBehindHides { get; }

    /// <summary>Upper limit of behind hides applied per frame (<c>Experiments/OffscreenBehindHidesPerFrame</c>, 1 to 512, advanced; default <see cref="SettingDefaults.OffscreenBehindHidesPerFrame"/>); reveals are never limited. Live.</summary>
    internal ConfigEntry<int> OffscreenBehindHidesPerFrame { get; }

    /// <summary>Keep-clear radius in metres: objects whose nearest point is closer are never newly hidden by the behind hides (<c>Experiments/OffscreenBehindMinDistanceMetres</c>, 0 to 500, advanced; default <see cref="SettingDefaults.OffscreenBehindMinDistanceMetres"/>); 0 removes the radius. Gates only new hides. Live.</summary>
    internal ConfigEntry<float> OffscreenBehindMinDistanceMetres { get; }

    /// <summary>Hides actually applied per frame (<c>Suppression/MaxNewHidesPerFrame</c>, 1 to 4096, advanced; default <see cref="SettingDefaults.MaxNewHidesPerFrame"/>); reveals are immediate and uncapped. Live.</summary>
    internal ConfigEntry<int> HideBudget { get; }

    /// <summary>Pending-hide queue entries examined per frame whether or not they end in a hide (<c>Suppression/MaxHideQueueVisitsPerFrame</c>, 256 to 4096, advanced; default <see cref="SettingDefaults.MaxHideQueueVisitsPerFrame"/>); never below the effective new-hide budget. Live.</summary>
    internal ConfigEntry<int> HideQueueVisitBudget { get; }

    /// <summary>Seconds the raised new-hide budget lasts after Hi-Z switches on at raid start, mid-raid enable or rebuild (<c>Suppression/StartupHideWarmupSeconds</c>, 0 to 30, advanced); 0 disables. Live.</summary>
    internal ConfigEntry<float> StartupHideWarmupSeconds { get; }

    /// <summary>New-hide budget used during the startup warm-up window; the effective budget is the larger of this and <see cref="HideBudget"/> (<c>Suppression/StartupMaxNewHidesPerFrame</c>, 1 to 4096, advanced; default <see cref="SettingDefaults.StartupMaxNewHidesPerFrame"/>). Live.</summary>
    internal ConfigEntry<int> StartupMaxNewHidesPerFrame { get; }

    /// <summary>Checks per frame for objects re-enabled by the game's own visibility systems (<c>Suppression/MaxExternalStatusChecksPerFrame</c>, 0 to 256, advanced; default <see cref="SettingDefaults.MaxExternalStatusChecksPerFrame"/>). Live.</summary>
    internal ConfigEntry<int> MaxExternalStatusChecksPerFrame { get; }

    /// <summary>Fallback checks per frame for objects without recognized lifecycle tracking, including held objects (<c>Suppression/MaxUnownedDynamicRefreshesPerFrame</c>, 1 to 4096, advanced; default <see cref="SettingDefaults.MaxUnownedDynamicRefreshesPerFrame"/>). Live.</summary>
    internal ConfigEntry<int> MaxUnownedDynamicRefreshesPerFrame { get; }

    /// <summary>Shared background audit time per frame in milliseconds (<c>Suppression/MaxDynamicAuditMilliseconds</c>, 0.01 to 2, advanced; default <see cref="SettingDefaults.MaxDynamicAuditMilliseconds"/>); a single check can finish after the limit. Live.</summary>
    internal ConfigEntry<float> MaxDynamicAuditMilliseconds { get; }

    /// <summary>Spreads recovery checks for unsupported visible physics or animated objects across a sweep and pause instead of frequent fallback checks (<c>Suppression/SlowUnsupportedRecovery</c>, advanced; default <see cref="SettingDefaults.SlowUnsupportedRecovery"/>); never enables culling of unsupported objects. Applies when Hi-Z starts.</summary>
    internal ConfigEntry<bool> SlowUnsupportedRecovery { get; }

    /// <summary>Minimum duration in seconds of an unsupported-object recovery sweep (<c>Suppression/ColdRecoverySweepSeconds</c>, 0.1 to 300, advanced; default <see cref="SettingDefaults.ColdRecoverySweepSeconds"/>). Applies when Hi-Z starts.</summary>
    internal ConfigEntry<float> ColdRecoverySweepSeconds { get; }

    /// <summary>Pause in seconds after a recovery sweep finishes (<c>Suppression/ColdRecoveryPauseSeconds</c>, 0 to 300, advanced; default <see cref="SettingDefaults.ColdRecoveryPauseSeconds"/>); 0 starts the next paced sweep without a pause or catch-up burst. Applies when Hi-Z starts.</summary>
    internal ConfigEntry<float> ColdRecoveryPauseSeconds { get; }

    /// <summary>Extra fixed renderer slots reserved for objects that appear or change membership later (<c>Eligibility/DynamicRendererReserve</c>, 256 to 32768, advanced); new objects stay visible when capacity runs out. Applies when Hi-Z starts.</summary>
    internal ConfigEntry<int> DynamicReserve { get; }

    #endregion

    #region Debug settings

    /// <summary>Enables extra rate-limited diagnostic log lines (<c>Debug/Logging</c>, advanced); errors and warnings are always logged. Live.</summary>
    internal ConfigEntry<bool> DebugLogging { get; }

    /// <summary>
    /// Keeps research-managed geometry visible while queries continue, for comparison and debugging (<c>Controls/KeepAllResearchGeometryVisible</c>, advanced). Debug-only:
    /// the saved value is discarded and reset to false in the constructor at every plugin start, so a left-over "on" never disables culling in the next session. Live.
    /// </summary>
    internal ConfigEntry<bool> KeepAllResearchGeometryVisible { get; }

    /// <summary>Mirrors the depth rows used for projected object tests, a diagnostic override rather than the game's DLSS output flip (<c>Visibility/FlipDepthYForTesting</c>, advanced). A change restores hidden objects and discards old results, including frozen ones. Live.</summary>
    internal ConfigEntry<bool> FlipDepthY { get; }

    /// <summary>Depth separation used by occlusion tests (<c>Visibility/DepthBias</c>, 0 to 0.01, advanced). Live.</summary>
    internal ConfigEntry<float> DepthBias { get; }

    /// <summary>Cap in view-depth metres on the required occlusion separation (<c>Visibility/DepthBiasMaxMetres</c>, 0 to 10, advanced); 0 disables the cap and restores the exact legacy <see cref="DepthBias"/> comparison. Applies when Hi-Z starts.</summary>
    internal ConfigEntry<float> DepthBiasMaxMetres { get; }

    /// <summary>Measures Hi-Z GPU work with D3D11 timestamp ranges (<c>Instrumentation/GpuTimestamps</c>, advanced); plugin ranges, not whole-frame savings. Applies when Hi-Z starts.</summary>
    internal ConfigEntry<bool> GpuTimers { get; }

    /// <summary>Duration in seconds of each A/D benchmark arm after its target mode becomes active (<c>Instrumentation/MatchedArmSeconds</c>, 10 to 600, advanced). Applies when the next matched run starts.</summary>
    internal ConfigEntry<int> MatchedArmSeconds { get; }

    /// <summary>Seconds at the start of each matched arm flagged as warm-up, clamped to the arm duration (<c>Instrumentation/MatchedWarmupSeconds</c>, 0 to 120, advanced). Applies when the next matched run starts.</summary>
    internal ConfigEntry<int> MatchedWarmupSeconds { get; }

    /// <summary>Number of A,D,D,A blocks in a matched benchmark (<c>Instrumentation/MatchedRepeats</c>, 1 to 10, advanced). Applies when the next matched run starts.</summary>
    internal ConfigEntry<int> MatchedRepeats { get; }

    #endregion

    private readonly ConfigEntry<bool> _nativeMeasure;
    private readonly ConfigEntry<bool> _nativeLog;
    private readonly ConfigEntry<bool> _nativeMirror;
    private readonly ConfigEntry<bool> _nativeValidate;

    #region Binding helpers

    /// <summary>Binds every setting on <paramref name="config"/>. Has no side effects beyond the <see cref="ConfigFile"/>.</summary>
    /// <param name="config">The config file to bind; fixtures pass a plain one.</param>
    /// <param name="drawNotes">Drawer of the <c>General/Notes</c> entry (menu-only text, never stored); may be null (fixtures bind without a menu).</param>
    /// <param name="drawStatus">Drawer of the <c>Controls/Status</c> entry; may be null (fixtures bind without a menu).</param>
    /// <param name="drawActions">Drawer of the <c>Controls/Actions</c> entry; may be null (fixtures bind without a menu).</param>
    /// <returns>The bound settings.</returns>
    internal static PluginSettings Bind(ConfigFile config, Action<ConfigEntryBase> drawNotes, Action<ConfigEntryBase> drawStatus, Action<ConfigEntryBase> drawActions)
        => new(config, drawNotes, drawStatus, drawActions);

    // Display metadata only: persisted sections and keys intentionally retain their original names. Entries are advanced (hidden until ConfigurationManager's
    // advanced toggle is on) unless the caller opts out with advanced: false; only the end-user entries in 1. General opt out.
    private static ConfigDescription SettingDescription(
        string category,
        string name,
        int order,
        string description,
        AcceptableValueBase range = null,
        bool advanced = true,
        Action<ConfigEntryBase> drawer = null)
    {
        return new ConfigDescription(description, range, new ConfigurationManagerAttributes
        {
            Category = category,
            DispName = name,
            Order = order,
            Description = description,
            IsAdvanced = advanced,
            CustomDrawer = drawer,
            HideDefaultButton = drawer != null,
            HideSettingName = drawer != null
        });
    }

    // ConfigFile.Remove only drops bound entries; a key that was parsed from the file but never bound sits in the private
    // OrphanedEntries and survives it. Binding the key adopts the orphan, and removing the adopted entry then drops it from
    // the file on the next save. A key that is not in the file is bound and removed without ever being written.
    private static void RemoveObsoleteSettings(ConfigFile config)
    {
        bool saveOnSet = config.SaveOnConfigSet;
        config.SaveOnConfigSet = false;
        try
        {
            foreach (var (section, key) in RemovedSettings)
            {
                var definition = new ConfigDefinition(section, key);
                config.Bind(definition, "");
                config.Remove(definition);
            }
        }
        finally
        {
            config.SaveOnConfigSet = saveOnSet;
        }
    }

    #endregion

    private PluginSettings(ConfigFile config, Action<ConfigEntryBase> drawNotes, Action<ConfigEntryBase> drawStatus, Action<ConfigEntryBase> drawActions)
    {
        RemoveObsoleteSettings(config);
        // ConfigurationManager discovers categories in bind order, then sorts settings by descending Order.
        // Not a ConfigEntry property: it is a menu-only text block with no value, so ConfigDump never lists it.
        config.Bind(
            "General",
            "Notes",
            "",
            SettingDescription(
                GeneralCategory,
                "Read me first",
                110,
                "Recommended latency settings and compatibility notes for other mods.",
                advanced: false,
                drawer: drawNotes));
        EnableHiZCulling = config.Bind(
            "Controls",
            "EnableHiZCulling",
            true,
            SettingDescription(
                GeneralCategory,
                "Enable HiZ culling",
                100,
                "Replace Perfect Culling geometry visibility with Hi-Z culling; this choice is saved and starts automatically once a raid has started. " +
                "Ending the raid returns to vanilla visibility, and a runtime failure turns this setting off. " +
                "Turning it on in a running raid runs the whole startup handoff in one blocking call and can cause a noticeable hitch. " +
                "Applies live.",
                advanced: false));
        config.Bind(
            "Controls",
            "Status",
            "",
            SettingDescription(
                GeneralCategory,
                "Status",
                90,
                "Current Hi-Z state, depth mapping and latest action result. Check here when culling is waiting to start or an action fails.",
                advanced: false,
                drawer: drawStatus));
        config.Bind(
            "Controls",
            "Actions",
            "",
            SettingDescription(
                GeneralCategory,
                "Actions",
                50,
                "Freeze or resume visibility, record frame timings, capture renderer changes, export a culling census or resolve captured JIT addresses. " +
                "Buttons run once on the next game update; diagnostics add measurement overhead.",
                drawer: drawActions));
        Overlay = config.Bind(
            "General",
            "Overlay",
            false,
            SettingDescription(
                GeneralCategory,
                "Show overlay",
                60,
                "Show read-only performance graphs and recent statistics; controls remain in this menu. " +
                "Turn it off for final performance benchmarks. Applies live.",
                advanced: false));
        OverlayCorner = config.Bind(
            "General",
            "OverlayCorner",
            FuckThisCulling.Overlay.OverlayCorner.BottomLeft,
            SettingDescription(
                GeneralCategory,
                "Overlay corner",
                40,
                "Choose the screen corner for the read-only performance panel. Mode and capture controls stay in this menu. Applies live."));
        OverlayScale = config.Bind(
            "General",
            "OverlayScale",
            1f,
            SettingDescription(
                GeneralCategory,
                "Overlay scale",
                30,
                "Adjust panel size relative to automatic screen-height scaling. The panel is clamped to fit the screen. Applies live.",
                new AcceptableValueRange<float>(.65f, 1.75f)));

        IncludePanes = config.Bind(
            "Eligibility",
            "IncludePanesInD",
            true,
            SettingDescription(
                EligibilityCategory,
                "Glass panes",
                100,
                "Include ordinary glass panes in Hi-Z culling; intact breakable windows also need the setting below. " +
                "Procedurally rendered glass keeps its own visibility system, and transparent glass is not guaranteed to block objects behind it. " +
                "Changing it rebuilds Hi-Z preparation. Applies live."));
        CullWindows = config.Bind(
            "Eligibility",
            "CullIntactWindowsInD",
            true,
            SettingDescription(
                EligibilityCategory,
                "Intact windows",
                90,
                "Include ordinary intact breakable windows when Glass panes is enabled. " +
                "Windows are restored before damage or mesh changes; procedurally rendered windows keep their own visibility system. " +
                "Changing it rebuilds Hi-Z preparation. Applies live."));
        CullLoot = config.Bind(
            "Eligibility",
            "CullLootInD",
            true,
            SettingDescription(
                EligibilityCategory,
                "Loot",
                80,
                "Include settled ordinary loot in Hi-Z culling. " +
                "Motion releases its hidden state, and pickup or other lifecycle changes restore it before it changes. " +
                "Changing it rebuilds Hi-Z preparation. Applies live."));
        CullMovables = config.Bind(
            "Eligibility",
            "CullMovablesInD",
            true,
            SettingDescription(
                EligibilityCategory,
                "Doors and movable objects",
                70,
                "Include supported interactive objects whose movement and lifecycle changes can be tracked. " +
                "Objects with unknown physics or animation drivers stay visible; known movement releases the hidden state. " +
                "Changing it rebuilds Hi-Z preparation. Applies live."));
        PreservedShadowRadius = config.Bind(
            "Suppression",
            "PreservedShadowRadiusMetres",
            50f,
            SettingDescription(
                GeneralCategory,
                "Keep shadows of hidden objects within (m)",
                80,
                "Hidden objects closer than this to you keep drawing their shadow; farther ones are hidden completely. " +
                "Keeping shadows costs shadow draw work near you, and larger values keep more shadows. 0 turns it off and removes shadows of hidden objects. " +
                "Objects that are already hidden are re-checked as you move. Applies live.",
                new AcceptableValueRange<float>(0f, 200f),
                advanced: false));
        PreservedShadowMinDiameter = config.Bind(
            "Suppression",
            "PreservedShadowMinDiameterMetres",
            3f,
            SettingDescription(
                EligibilityCategory,
                "Drop shadows of hidden objects smaller than (m)",
                50,
                "Within the shadow radius, still fully hide smaller shadow casters, including shadow-only detail in fully hidden Perfect Culling groups; " +
                "0 keeps every shadow. Increasing this can remove visible shadows. Applies when Hi-Z starts.",
                new AcceptableValueRange<float>(0f, 20f)));

        SmallObjectDistanceCull = config.Bind(
            "Distance culling",
            "CullSmallObjectsByDistance",
            true,
            SettingDescription(
                DistanceCategory,
                "Cull small objects by distance",
                100,
                "Hide small distant objects without checking whether they are occluded; this can hide visible objects. Applies when Hi-Z starts."));
        SmallObjectDiameter = config.Bind(
            "Distance culling",
            "MaximumSmallObjectDiameterMetres",
            .5f,
            SettingDescription(
                DistanceCategory,
                "Small object max size (m)",
                90,
                "Maximum unpadded bounding-sphere diameter for distance-only removal. " +
                "Larger values allow larger visible objects to disappear. Applies when Hi-Z starts.",
                new AcceptableValueRange<float>(.01f, 2f)));
        SmallObjectDistance = config.Bind(
            "Distance culling",
            "SmallObjectMinimumDistanceMetres",
            75f,
            SettingDescription(
                DistanceCategory,
                "Small object min distance (m)",
                80,
                "Minimum distance from the expanded object bounds for distance-only removal. " +
                "Lower values can hide visible objects closer to you. Applies when Hi-Z starts.",
                new AcceptableValueRange<float>(10f, 1000f)));
        DetailPolicy = config.Bind(
            "Distant details",
            "Policy",
            DistantDetailPolicy.TinyBoundsAndTinyVisibilityHoles,
            SettingDescription(
                DistanceCategory,
                "Tiny distant detail policy",
                70,
                "Conservative requires full occlusion; TinyProjectedBounds also hides tiny projected objects, " +
                "and TinyBoundsAndTinyVisibilityHoles additionally tolerates tiny visible gaps. " +
                "Approximate policies can hide visible distant details, but leave collisions and gameplay active. " +
                "Changing it rebuilds Hi-Z preparation. Applies live."));
        DetailDistance = config.Bind(
            "Distant details",
            "MinimumDistanceMetres",
            50f,
            SettingDescription(
                DistanceCategory,
                "Tiny detail min distance (m)",
                60,
                "Apply approximate tiny-detail removal only beyond this distance from the nearest object bound. " +
                "Lower values can hide visible details closer to you; nearby objects still require full occlusion. " +
                "Changing it rebuilds Hi-Z preparation. Applies live.",
                new AcceptableValueRange<float>(25f, 1000f)));
        DetailDiameter = config.Bind(
            "Distant details",
            "MaximumBoundsDiameterPixels",
            16f,
            SettingDescription(
                DistanceCategory,
                "Tiny detail max size (px)",
                50,
                "Maximum projected width and height for hiding distant details without full occlusion, measured in display pixels regardless of render scale. " +
                "The value applies at 1440p with a 75 degree vertical FOV; lower resolutions and wider FOVs lower it automatically so the same view angle is hidden. " +
                "Higher values can hide larger visible details. Changing it rebuilds Hi-Z preparation. Applies live.",
                new AcceptableValueRange<float>(.5f, 32f)));
        DetailVisibleArea = config.Bind(
            "Distant details",
            "MaximumVisibleAreaPixels",
            8f,
            SettingDescription(
                DistanceCategory,
                "Tiny detail max visible area (px)",
                40,
                "Visible display-pixel area tolerated by the tiny-gap policy; 4 is roughly a 2 by 2 pixel glimpse. " +
                "The value applies at 1440p with a 75 degree vertical FOV and is lowered automatically below that. " +
                "Higher values can hide more visible detail; large or expensive tests still require full occlusion. " +
                "Changing it rebuilds Hi-Z preparation. Applies live.",
                new AcceptableValueRange<float>(0f, 64f)));
        HeldGlimpseArea = config.Bind(
            "Distant details",
            "HeldGlimpseAreaPixels",
            32f,
            SettingDescription(
                DistanceCategory,
                "Held glimpse max visible area (px)",
                30,
                "Visible display-pixel area tolerated before revealing an already hidden (or currently occluded) object beyond the tiny-detail min distance " +
                "under the TinyBoundsAndTinyVisibilityHoles policy; 0 = reveal on any visible pixel. " +
                "The value applies at 1440p with a 75 degree vertical FOV and is lowered automatically below that. " +
                "Higher values cut reveal/hide flicker but can hide small visible slivers. " +
                "Changing it rebuilds Hi-Z preparation. Applies live.",
                new AcceptableValueRange<float>(0f, 64f)));
        DecalVisibleSharePercent = config.Bind(
            "Distant details",
            "DecalVisibleSharePercent",
            50f,
            SettingDescription(
                DistanceCategory,
                "Decal visible share (%)",
                20,
                "Visual policy: hide partly visible mesh decals beyond the decal min distance when at most this percentage of their screen area remains unoccluded, " +
                "conservatively estimated from tested Hi-Z cells. Only meshes whose materials all use Decal/ shaders qualify. " +
                "Already hidden decals tolerate up to the smaller of twice this value or this value plus 5 percentage points to reduce hide/reveal churn. " +
                "0 disables this policy; other culling policies still apply. " +
                "Takes effect on the next query without a Hi-Z restart or preparation rebuild. Applies live.",
                new AcceptableValueRange<float>(0f, 100f)));
        DecalMinimumDistanceMetres = config.Bind(
            "Distant details",
            "DecalMinimumDistanceMetres",
            SettingDefaults.DecalMinimumDistanceMetres,
            SettingDescription(
                DistanceCategory,
                "Decal min distance (m)",
                10,
                "Minimum nearest-bound distance for the visual policy that hides partly visible mesh decals when their unoccluded screen-area share is within Decal visible share. " +
                "Decal visible share = 0 disables this policy; other culling policies still apply. " +
                "Already hidden decals use the held visible-share tolerance to reduce hide/reveal churn. " +
                "Takes effect on the next query without a Hi-Z restart or preparation rebuild. Applies live.",
                new AcceptableValueRange<float>(0f, 1000f)));

        StableQueries = config.Bind(
            "Visibility",
            "OccludedConfirmationQueries",
            8,
            SettingDescription(
                AccuracyCategory,
                "Occluded checks before hiding",
                180,
                "Require this many successive accepted occluded results before hiding; any visible or uncertain result restores immediately, " +
                "and jitter-cycle coverage can raise the requirement. Applies live.",
                new AcceptableValueRange<int>(1, 256)));
        CoverJitterCycle = config.Bind(
            "Visibility",
            "CoverNativeJitterCycle",
            true,
            SettingDescription(
                AccuracyCategory,
                "Cover TAA/DLSS jitter cycle",
                170,
                "Raise the required checks to cover the game's active TAA, DLSS or FSR jitter cycle. " +
                "Disable only for an aggressive comparison, as fewer checks may increase unstable hides. Applies live."));
        StabilizeTinyHoles = config.Bind(
            "Visibility",
            "RememberDisprovedTinyHoleHides",
            true,
            SettingDescription(
                AccuracyCategory,
                "Remember disproved tiny-hole hides",
                160,
                "Stop retrying an approximate tiny-gap hide after visibility disproves it at a stationary view, until the view or geometry changes. " +
                "Definite occlusion remains eligible; this does not loosen the pixel limit or hide additional objects. Applies live."));
        BoundsPadding = config.Bind(
            "Visibility",
            "BoundsPaddingMetres",
            .75f,
            SettingDescription(
                AccuracyCategory,
                "Bounds padding (m)",
                150,
                "Expand object bounds to allow for wind and motion; this is not a guaranteed wind-motion limit. " +
                "Larger padding keeps more objects visible. Applies when Hi-Z starts.",
                new AcceptableValueRange<float>(0f, 10f)));
        StaticBoundsPadding = config.Bind(
            "Visibility",
            "StaticMeshBoundsPaddingMetres",
            .1f,
            SettingDescription(
                AccuracyCategory,
                "Static mesh bounds padding (m)",
                140,
                "Padding for static non-tree meshes and panes; -1 uses Bounds padding, which trees and moving objects always use. " +
                "Smaller values make small static objects behind walls easier to hide. Applies when Hi-Z starts.",
                new AcceptableValueRange<float>(-1f, 10f)));
        BoundsScale = config.Bind(
            "Visibility",
            "BoundsScale",
            1.05f,
            SettingDescription(
                AccuracyCategory,
                "Bounds scale",
                130,
                "Multiply object bounds by this amount before visibility testing. " +
                "Larger values are more conservative and keep more geometry visible. Applies when Hi-Z starts.",
                new AcceptableValueRange<float>(1f, 2f),
                advanced: true));
        OrientedBounds = config.Bind(
            "Visibility",
            "OrientedBounds",
            true,
            SettingDescription(
                AccuracyCategory,
                "Oriented query bounds",
                120,
                "Use padded local-space oriented boxes for occlusion projection when safe; all conservative AABB gates remain unchanged. " +
                "Static-batched, sheared or invalid bounds fall back to world-axis boxes. " +
                "False restores axis-aligned boxes exactly. Applies when Hi-Z starts.",
                advanced: true));
        MotionDistance = config.Bind(
            "Visibility",
            "MotionToleranceMetres",
            1.5f,
            SettingDescription(
                AccuracyCategory,
                "Motion tolerance (m)",
                110,
                "After the camera moves farther than this from a query's view, use that result only to reveal objects, not create new hides. " +
                "Existing hides remain while fresh matching results arrive; lower values delay new hides more often. Applies live.",
                new AcceptableValueRange<float>(.01f, 10f)));
        MotionAngle = config.Bind(
            "Visibility",
            "MotionToleranceDegrees",
            8f,
            SettingDescription(
                AccuracyCategory,
                "Motion tolerance (deg)",
                100,
                "After the camera turns farther than this from a query's view, use that result only to reveal objects, not create new hides. " +
                "Existing hides remain while fresh matching results arrive; lower values delay new hides more often. Applies live.",
                new AcceptableValueRange<float>(.1f, 45f)));
        MaxAge = config.Bind(
            "Visibility",
            "MaxResultAgeFrames",
            6,
            SettingDescription(
                AccuracyCategory,
                "Max result age (frames)",
                90,
                "Results older than this many frames cannot create new hides. " +
                "Existing visibility recovers gradually under the per-frame hide budget while fresh GPU results arrive. Applies live.",
                new AcceptableValueRange<int>(1, 12),
                advanced: true));
        NearZoneDistance = config.Bind(
            "Near zone",
            "DistanceMetres",
            0f,
            SettingDescription(
                GeneralCategory,
                "Near zone distance (m)",
                70,
                "Keeps objects within this distance of the camera, on roughly your floor and inside the view widened sideways by the side padding, drawn instead of Hi-Z hidden. " +
                "This avoids visible pop-in of nearby items when peeking doors and openings, at the cost of less culling near you. " +
                "0 disables the near zone. Shrinking it lets objects hide again through the normal confirmation path. Applies live.",
                new AcceptableValueRange<float>(0f, 15f),
                advanced: false));
        NearZoneSidePadding = config.Bind(
            "Near zone",
            "SidePaddingDegrees",
            15f,
            SettingDescription(
                AccuracyCategory,
                "Near zone side padding (deg)",
                70,
                "Widens the near zone horizontally only, beyond each side of the view, so hidden objects are also revealed just before they turn into view. " +
                "Larger values keep more nearby objects drawn. Has no effect while the near zone distance is 0. Applies live.",
                new AcceptableValueRange<float>(5f, 25f)));
        NearZoneBandBelow = config.Bind(
            "Near zone",
            "BandBelowEyeMetres",
            2f,
            SettingDescription(
                AccuracyCategory,
                "Near zone below eye (m)",
                60,
                "How far below eye height the near zone reaches to keep objects on your floor; measured from the camera's eye height, so lowering it excludes floors below you. " +
                "Has no effect while the near zone distance is 0. Applies live.",
                new AcceptableValueRange<float>(0f, 5f)));
        NearZoneBandAbove = config.Bind(
            "Near zone",
            "BandAboveEyeMetres",
            1f,
            SettingDescription(
                AccuracyCategory,
                "Near zone above eye (m)",
                50,
                "How far above eye height the near zone reaches, measured from the camera's eye height, so rooms on floors above you are not kept drawn. " +
                "Has no effect while the near zone distance is 0. Applies live.",
                new AcceptableValueRange<float>(0f, 5f)));
        NearIgnoreDepth = config.Bind(
            "Near occluders",
            "IgnoreDepthMetres",
            .75f,
            SettingDescription(
                AccuracyCategory,
                "Ignore near occluders closer than (m)",
                40,
                "Ignore geometry closer than this depth in the centre of the screen as an occluder, so the nearby wall or door frame you are probing past does not hide what lies behind it. " +
                "Reduces pop-in on rapid peeks at the cost of some culling while standing close to walls. 0 disables. Applies live.",
                new AcceptableValueRange<float>(0f, 1.5f)));
        NearIgnoreRange = config.Bind(
            "Near occluders",
            "IgnoreRangeMetres",
            SettingDefaults.NearIgnoreRangeMetres,
            SettingDescription(
                AccuracyCategory,
                "Ignored near occluders reveal up to (m)",
                35,
                "Distance up to which an ignored near occluder lets you see through it: the ignored pixels still hide everything farther than this, " +
                "so a nearby wall, door or scope housing never reveals the whole level behind it. " +
                "Raise it to see farther objects through the ignored box, lower it to keep more culling. " +
                "Has no effect while the ignore depth is 0, and is not used while an optic is aimed. Applies live.",
                new AcceptableValueRange<float>(10f, 100f)));
        NearIgnoreWidth = config.Bind(
            "Near occluders",
            "IgnoreWidthPercent",
            33f,
            SettingDescription(
                AccuracyCategory,
                "Ignore near occluders width (%)",
                30,
                "Width of the centred screen box, as a share of the screen width, in which nearby geometry is ignored as an occluder. " +
                "Larger values keep more of the view free of near occluders and cost more culling. 0 disables. " +
                "Has no effect while the ignore depth is 0. Applies live.",
                new AcceptableValueRange<float>(0f, 100f)));
        NearIgnoreHeight = config.Bind(
            "Near occluders",
            "IgnoreHeightPercent",
            33f,
            SettingDescription(
                AccuracyCategory,
                "Ignore near occluders height (%)",
                20,
                "Height of the centred screen box, as a share of the screen height, in which nearby geometry is ignored as an occluder. " +
                "Larger values keep more of the view free of near occluders and cost more culling. 0 disables. " +
                "Has no effect while the ignore depth is 0. Applies live.",
                new AcceptableValueRange<float>(0f, 100f)));
        IgnoreActors = config.Bind(
            "Near occluders",
            "IgnoreActors",
            true,
            SettingDescription(
                AccuracyCategory,
                "Ignore actors as occluders",
                10,
                "Actors (your weapon and arms, bots and other players) never hide geometry behind them: " +
                "their pixels are ignored as occluders anywhere on screen, using the game's character and hands stencil. " +
                "Actors also never reveal geometry that is already hidden: a hidden object behind your weapon or a character stays hidden until non-actor pixels show it. " +
                "Costs a little culling behind characters. If the stencil pass is unavailable the setting has no effect. Applies live."));

        DisableHiddenLodGroups = config.Bind(
            "Experiments",
            "DisableHiddenLodGroups",
            true,
            SettingDescription(
                PerformanceCategory,
                "Disable LOD groups of hidden objects",
                150,
                "When every renderer of an LOD group has stayed hidden for 0.75 s, whether by Hi-Z or held hidden by Perfect Culling's own desired visibility " +
                "(Hi-Z-uncertain or startup-retained details), disables the LODGroup so Unity skips its per-frame LOD work; " +
                "a reveal during that wait cancels it without any change. " +
                "Any reveal of a disabled group re-enables it first, immediately; at most 128 new groups are disabled per frame. " +
                "Groups with shadow-only members (Keep shadows of hidden objects) or members outside Hi-Z ownership, and Perfect Culling static cell groups, are skipped. " +
                "Applies when Hi-Z starts."));
        OffscreenBehindHides = config.Bind(
            "Experiments",
            "OffscreenBehindHides",
            true,
            SettingDescription(
                PerformanceCategory,
                "Slowly hide objects behind you",
                140,
                "Slowly hides static objects behind you without any occlusion proof, starting directly behind and fanning out sideways, " +
                "to cut the work for things you turned away from. " +
                "Nothing within your view plus 30 degrees on each side (horizontal, ignoring up/down) is ever hidden by this, " +
                "and it never applies to objects Perfect Culling hiding already owns, loot, doors or windows. " +
                "Anything that comes back toward your view reveals immediately, but a fast turn of more than about 30 degrees between one result and the next can show pop-in, " +
                "and hidden shadow casters behind you lose their shadows unless Keep shadows of hidden objects applies. " +
                "Turning this off reveals everything it hid at once. Applies live."));
        OffscreenBehindHidesPerFrame = config.Bind(
            "Experiments",
            "OffscreenBehindHidesPerFrame",
            SettingDefaults.OffscreenBehindHidesPerFrame,
            SettingDescription(
                PerformanceCategory,
                "Behind hides per frame",
                130,
                "Upper limit of objects hidden behind you per frame by Slowly hide objects behind you; " +
                "higher values clear the area behind you faster. Reveals are never limited. Applies live.",
                new AcceptableValueRange<int>(1, 512),
                advanced: true));
        OffscreenBehindMinDistanceMetres = config.Bind(
            "Experiments",
            "OffscreenBehindMinDistanceMetres",
            SettingDefaults.OffscreenBehindMinDistanceMetres,
            SettingDescription(
                PerformanceCategory,
                "Behind hides keep-clear radius (m)",
                120,
                "Objects whose nearest point is closer than this to you are never newly hidden by Slowly hide objects behind you; 0 removes the radius. " +
                "An object it already hid stays hidden when you walk closer and only reveals when it enters your view plus 30 degrees, " +
                "becomes visible or follows any other restore path. Gates new hides on the next query. Applies live.",
                new AcceptableValueRange<float>(0f, 500f),
                advanced: true));
        HideBudget = config.Bind(
            "Suppression",
            "MaxNewHidesPerFrame",
            SettingDefaults.MaxNewHidesPerFrame,
            SettingDescription(
                PerformanceCategory,
                "Max new hides per frame",
                110,
                "Limit hides actually applied each frame. " +
                "Queue entries that turn out stale, invalid or already disabled do not use this budget (see Max hide queue visits per frame). " +
                "Revealing visible or uncertain objects is immediate and uncapped, and newer results cancel queued hides. Applies live.",
                new AcceptableValueRange<int>(1, 4096),
                advanced: true));
        HideQueueVisitBudget = config.Bind(
            "Suppression",
            "MaxHideQueueVisitsPerFrame",
            SettingDefaults.MaxHideQueueVisitsPerFrame,
            SettingDescription(
                PerformanceCategory,
                "Max hide queue visits per frame",
                100,
                "Limit pending-hide queue entries examined each frame, whether or not they end in a hide; " +
                "processing stops at whichever of this or Max new hides per frame is reached first, so stale entries drain quickly without delaying real hides. " +
                "Never below the effective new-hide budget. Applies live.",
                new AcceptableValueRange<int>(256, 4096),
                advanced: true));
        StartupHideWarmupSeconds = config.Bind(
            "Suppression",
            "StartupHideWarmupSeconds",
            5f,
            SettingDescription(
                PerformanceCategory,
                "Startup hide warm-up (s)",
                90,
                "Duration of the raised new-hide budget after Hi-Z switches on at raid start, mid-raid enable or rebuild; 0 disables. " +
                "During this window the effective budget is the larger of Startup max new hides per frame and Max new hides per frame. " +
                "Confirmations are not reduced; visible or uncertain objects reveal immediately. Applies live.",
                new AcceptableValueRange<float>(0f, 30f),
                advanced: true));
        StartupMaxNewHidesPerFrame = config.Bind(
            "Suppression",
            "StartupMaxNewHidesPerFrame",
            SettingDefaults.StartupMaxNewHidesPerFrame,
            SettingDescription(
                PerformanceCategory,
                "Startup max new hides per frame",
                80,
                "New-hide budget used only during the warm-up window after Hi-Z switches on at raid start, mid-raid enable or rebuild. " +
                "The effective budget is the larger of this and Max new hides per frame. " +
                "Confirmations are not reduced; visible or uncertain objects reveal immediately. Applies live.",
                new AcceptableValueRange<int>(1, 4096),
                advanced: true));
        MaxExternalStatusChecksPerFrame = config.Bind(
            "Suppression",
            "MaxExternalStatusChecksPerFrame",
            SettingDefaults.MaxExternalStatusChecksPerFrame,
            SettingDescription(
                PerformanceCategory,
                "Max external status checks per frame",
                70,
                "Limit checks for objects re-enabled by the game's own visibility systems. " +
                "Objects that remain disabled are not hidden again or counted as visibility changes. Applies live.",
                new AcceptableValueRange<int>(0, 256),
                advanced: true));
        MaxUnownedDynamicRefreshesPerFrame = config.Bind(
            "Suppression",
            "MaxUnownedDynamicRefreshesPerFrame",
            SettingDefaults.MaxUnownedDynamicRefreshesPerFrame,
            SettingDescription(
                PerformanceCategory,
                "Max fallback audits per frame",
                60,
                "Limit fallback checks for objects without recognized lifecycle tracking, including held objects. " +
                "Settled loot and supported doors or windows use event hooks instead of periodic checks; this does not sweep every hidden object. Applies live.",
                new AcceptableValueRange<int>(1, 4096),
                advanced: true));
        MaxDynamicAuditMilliseconds = config.Bind(
            "Suppression",
            "MaxDynamicAuditMilliseconds",
            SettingDefaults.MaxDynamicAuditMilliseconds,
            SettingDescription(
                PerformanceCategory,
                "Fallback audit time budget (ms)",
                50,
                "Limit shared background audit time per frame; an individual check can finish after this limit. " +
                "Native lifecycle events and validation immediately before hiding use separate work. Applies live.",
                new AcceptableValueRange<float>(.01f, 2f),
                advanced: true));
        SlowUnsupportedRecovery = config.Bind(
            "Suppression",
            "SlowUnsupportedRecovery",
            SettingDefaults.SlowUnsupportedRecovery,
            SettingDescription(
                PerformanceCategory,
                "Slow recovery for physics/animated objects",
                40,
                "Spread recovery checks for unsupported visible physics or animated objects across a sweep and pause, rather than frequent fallback checks; " +
                "this never enables culling of unsupported objects. " +
                "Shadow groups containing such visible objects may take longer to recover, while actively hidden objects keep fast checks. " +
                "Applies when Hi-Z starts.",
                advanced: true));
        ColdRecoverySweepSeconds = config.Bind(
            "Suppression",
            "ColdRecoverySweepSeconds",
            SettingDefaults.ColdRecoverySweepSeconds,
            SettingDescription(
                PerformanceCategory,
                "Recovery sweep (s)",
                30,
                "Minimum duration of an unsupported-object recovery sweep, paced within the shared audit limits; " +
                "heavy load can extend it and new objects wait for the next sweep. Applies when Hi-Z starts.",
                new AcceptableValueRange<float>(.1f, 300f),
                advanced: true));
        ColdRecoveryPauseSeconds = config.Bind(
            "Suppression",
            "ColdRecoveryPauseSeconds",
            SettingDefaults.ColdRecoveryPauseSeconds,
            SettingDescription(
                PerformanceCategory,
                "Recovery pause (s)",
                20,
                "Pause after a recovery sweep actually finishes; 0 starts the next paced sweep without a pause or catch-up bursts. Applies when Hi-Z starts.",
                new AcceptableValueRange<float>(0f, 300f),
                advanced: true));
        DynamicReserve = config.Bind(
            "Eligibility",
            "DynamicRendererReserve",
            2086,
            SettingDescription(
                PerformanceCategory,
                "Late object reserve",
                10,
                "Reserve extra fixed slots for loot and other objects that appear or change membership later; new objects stay visible if capacity runs out. " +
                "Larger values reserve more memory. Applies when Hi-Z starts.",
                new AcceptableValueRange<int>(256, 32768),
                advanced: true));

        var nativeMirror = config.Bind(
            "NativeCullingManager",
            "StateMirrorLoop",
            false,
            SettingDescription(
                NativeCullingCategory,
                "Skip untouched objects (state mirror)",
                100,
                "Use a state-mirror loop for the native EFT distance/frustum light and object CullingManager.Update in both A and D, preserving native visibility policy. " +
                "Skip unchanged visibility calls for verified exact types and keep light counters virtual between native firing ticks; unknown types stay native. " +
                "Applies live."));
        config.Bind(
            "NativeCullingManager",
            "UpdateTimings",
            "",
            SettingDescription(
                NativeCullingCategory,
                "Update timings",
                90,
                "Live native CullingManager status in A and D; observed CPU Update timings are plugin measurements, not frame savings. " +
                "Logging implies measuring. Measurement and logging options are under 9. Debug; all options apply live without restarting Hi-Z.",
                drawer: _ => UnityEngine.GUILayout.Label(NativeCullingManager.Status)));

        DebugLogging = config.Bind(
            "Debug",
            "Logging",
            false,
            SettingDescription(
                DebugCategory,
                "Debug logging",
                160,
                "Enable extra rate-limited diagnostic log lines in the BepInEx log. Errors and warnings are always logged. Applies live.",
                advanced: true));
        KeepAllResearchGeometryVisible = config.Bind(
            "Controls",
            "KeepAllResearchGeometryVisible",
            false,
            SettingDescription(
                DebugCategory,
                "Keep all geometry visible",
                150,
                "Keep research-managed geometry visible while visibility queries continue, for comparison and debugging. " +
                "Always resets to off when the plugin starts. Applies live.",
                advanced: true));
        // Intentional: a left-over "on" must never silently disable culling in the next session, so the saved value is discarded at every plugin start.
        KeepAllResearchGeometryVisible.Value = false;
        FlipDepthY = config.Bind(
            "Visibility",
            "FlipDepthYForTesting",
            false,
            SettingDescription(
                DebugCategory,
                "Flip depth Y (test)",
                140,
                "Mirror depth rows used for projected object tests; this is a diagnostic override, not the game's DLSS output flip. " +
                "Changing it restores hidden objects and discards old results, including frozen results; an incorrect mapping can hide visible objects. Applies live.",
                advanced: true));
        DepthBias = config.Bind(
            "Visibility",
            "DepthBias",
            .00001f,
            SettingDescription(
                DebugCategory,
                "Depth bias",
                130,
                "Adjust depth separation used by occlusion tests. " +
                "Leave at the default unless comparing depth behavior; an unsuitable bias can make visibility tests inaccurate. Applies live.",
                new AcceptableValueRange<float>(0f, .01f),
                advanced: true));
        DepthBiasMaxMetres = config.Bind(
            "Visibility",
            "DepthBiasMaxMetres",
            .5f,
            SettingDescription(
                DebugCategory,
                "Depth bias max separation (m)",
                120,
                "Cap the required occlusion separation in view-depth metres (default 0.5 m); 0 disables the cap and restores the exact legacy DepthBias comparison. " +
                "A smaller DepthBias still applies near the camera. Reducing the margin can make visibility tests less conservative. Applies when Hi-Z starts.",
                new AcceptableValueRange<float>(0f, 10f),
                advanced: true));
        GpuTimers = config.Bind(
            "Instrumentation",
            "GpuTimestamps",
            false,
            SettingDescription(
                DebugCategory,
                "GPU timestamps",
                110,
                "Measure Hi-Z GPU work with D3D11 timestamp ranges; these timings are not whole-frame performance savings. Applies when Hi-Z starts.",
                advanced: true));
        MatchedArmSeconds = config.Bind(
            "Instrumentation",
            "MatchedArmSeconds",
            30,
            SettingDescription(
                DebugCategory,
                "Matched arm seconds",
                100,
                "Duration of each A/D benchmark arm after its target mode becomes active. Applies when the next matched run starts.",
                new AcceptableValueRange<int>(10, 600),
                advanced: true));
        MatchedWarmupSeconds = config.Bind(
            "Instrumentation",
            "MatchedWarmupSeconds",
            5,
            SettingDescription(
                DebugCategory,
                "Matched warm-up seconds",
                90,
                "Flag the first seconds of each matched arm as warm-up (clamped to the arm duration). Applies when the next matched run starts.",
                new AcceptableValueRange<int>(0, 120),
                advanced: true));
        MatchedRepeats = config.Bind(
            "Instrumentation",
            "MatchedRepeats",
            2,
            SettingDescription(
                DebugCategory,
                "Matched repeats",
                80,
                "Number of A,D,D,A blocks in a matched benchmark. Applies when the next matched run starts.",
                new AcceptableValueRange<int>(1, 10),
                advanced: true));
        var nativeMeasure = config.Bind(
            "NativeCullingManager",
            "MeasureUpdateTimings",
            false,
            SettingDescription(
                DebugCategory,
                "Measure Update timings",
                70,
                "Observe CPU timings of the native EFT distance/frustum light and object CullingManager.Update in both A and D, independently of Hi-Z ownership. " +
                "These are observed Update costs, not frame savings. Logging also enables measurement. Applies live.",
                advanced: true));
        var nativeLog = config.Bind(
            "NativeCullingManager",
            "LogUpdateTimingsEverySecond",
            false,
            SettingDescription(
                DebugCategory,
                "Log Update timings every second",
                60,
                "Log observed CPU timings of the native EFT distance/frustum light and object CullingManager.Update once per second in both A and D. " +
                "Logging implies measuring, even when Measure Update timings is off; timings are not frame savings. " +
                "The lines are written only while Debug logging is on. Applies live.",
                advanced: true));
        var nativeValidate = config.Bind(
            "NativeCullingManager",
            "ValidateStateMirrorEveryFrame",
            false,
            SettingDescription(
                DebugCategory,
                "Validate state mirror every frame (debug)",
                50,
                "While the state-mirror loop is enabled, validate every mirrored slot each frame instead of the normal 32-slot round-robin check. " +
                "Count and resynchronize mismatches; validation detects but does not prevent direct property writes that bypass hooks. Applies live.",
                advanced: true));
        _nativeMeasure = nativeMeasure;
        _nativeLog = nativeLog;
        _nativeMirror = nativeMirror;
        _nativeValidate = nativeValidate;
    }

    #region Native CullingManager configuration

    /// <summary>
    /// Applies the four native CullingManager toggles (measure, log, state mirror, validate) to <see cref="NativeCullingManager"/> now and again on every change
    /// of any of them. Called once by <c>Plugin.Awake</c> after binding. The toggles stay out of the property surface because <c>ConfigDump</c> lists every
    /// <c>ConfigEntry&lt;&gt;</c> property and its output is persisted.
    /// </summary>
    internal void ConfigureNativeCullingManager()
    {
        EventHandler configure = (_, __) => NativeCullingManager.Configure(_nativeMeasure.Value, _nativeLog.Value, _nativeMirror.Value, _nativeValidate.Value);
        configure(null, EventArgs.Empty);
        foreach (var setting in new[] { _nativeMeasure, _nativeLog, _nativeMirror, _nativeValidate })
            setting.SettingChanged += configure;
    }

    #endregion
}
