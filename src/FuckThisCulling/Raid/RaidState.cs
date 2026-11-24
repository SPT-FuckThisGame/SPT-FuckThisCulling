using System;
using Comfort.Common;
using EFT;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling;

/// <summary>
/// Reads of EFT's raid singletons. The tracked world is the controller's; the only state it keeps is the cached camera-name verdict.
/// </summary>
/// <remarks>
/// Main thread only. Every probe fails soft: an exception is logged once and the answer is "not live / not available", never thrown.
/// </remarks>
internal sealed class RaidState
{
    private readonly Func<GameWorld> _trackedWorld;
    // Camera.name allocates a string per call and TryPreparationCamera runs every Update, so a positive "FPS Camera" verdict is cached for the camera
    // reference; a negative one is re-judged every probe, so a camera named after its first probe is still found.
    private Camera _fpsCamera;

    /// <summary>Creates the reader over the controller's tracked world.</summary>
    /// <param name="trackedWorld">Returns the world the controller currently tracks; world-scoped answers require agreement with it.</param>
    internal RaidState(Func<GameWorld> trackedWorld)
    {
        _trackedWorld = trackedWorld;
    }

    #region Raid liveness

    /// <summary>True while a live raid (alive main player) has reached <see cref="GameStatus.Started"/>.</summary>
    internal bool RaidReady => TryLiveRaid(out _, out var status) && status == GameStatus.Started;

    /// <summary>
    /// Probes the live raid: both singletons exist and the main player is alive. A failing probe is logged once and reported as not live.
    /// </summary>
    /// <param name="current">The game world; meaningful only when the method returns true.</param>
    /// <param name="status">The game status; meaningful only when the method returns true.</param>
    /// <returns>True when the raid is live.</returns>
    internal bool TryLiveRaid(out GameWorld current, out GameStatus status) =>
        TryRunningRaid(out current, out status) && current.MainPlayer.HealthController?.IsAlive == true;

    /// <summary>
    /// Probes the raid without requiring an alive main player: both singletons and the main player exist. A dead local player keeps the raid
    /// (Fika spectating continues on the same FPS camera), so an active engine's lifetime follows this probe while preparation and activation
    /// use <see cref="TryLiveRaid"/>. A failing probe is logged once and reported as not running.
    /// </summary>
    /// <param name="current">The game world; meaningful only when the method returns true.</param>
    /// <param name="status">The game status; meaningful only when the method returns true.</param>
    /// <returns>True when the raid exists.</returns>
    internal bool TryRunningRaid(out GameWorld current, out GameStatus status)
    {
        current = null;
        status = default;
        try
        {
            if (!Singleton<GameWorld>.Instantiated || !Singleton<AbstractGame>.Instantiated)
                return false;
            current = Singleton<GameWorld>.Instance;
            var game = Singleton<AbstractGame>.Instance;
            if (current == null || game == null || current.MainPlayer == null)
                return false;
            status = game.Status;
            return true;
        }
        catch (Exception error)
        {
            Log.InfoOnce("plugin.live-raid", "Live raid state probe failed; treating the raid as not live: " + error.Message);
            return false;
        }
    }

    #endregion

    #region Activation readiness

    /// <summary>
    /// The activation-window decision: <see cref="GameStatus.Started"/>, or Running with an available countdown contract and the final-countdown screen showing.
    /// A missing optional countdown contract (<paramref name="countdownAvailable"/> false) keeps only the Started route.
    /// </summary>
    /// <param name="started">The raid status is Started.</param>
    /// <param name="running">The raid status is Running.</param>
    /// <param name="countdownAvailable">The countdown contracts could be read.</param>
    /// <param name="countdown">The final-countdown screen is showing for the local player's gameplay camera.</param>
    /// <returns>True when the activation window is open.</returns>
    internal static bool ActivationWindow(bool started, bool running, bool countdownAvailable, bool countdown)
        => started || running && countdownAvailable && countdown;

    /// <summary>
    /// True when the live raid belongs to the tracked world, the gameplay camera is available, the activation window is open and the gate's seed is ready.
    /// The countdown gate is activation-only, not ongoing raid liveness.
    /// </summary>
    /// <param name="windowStart">Realtime-since-startup seconds at which the activation window opened (<c>StartupTimeline.ActivationWindowStart</c>).</param>
    /// <param name="gate">The Perfect Culling gate that supplies seed readiness.</param>
    internal bool ActivationReady(double windowStart, PcGeometryGate gate)
    {
        if (!TryLiveRaid(out var current, out var status) || !ReferenceEquals(current, _trackedWorld()) || !TryPreparationCamera(out var main))
            return false;
        bool window;
        if (status == GameStatus.Started)
        {
            window = ActivationWindow(true, false, false, false);
        }
        else
        {
            if (status != GameStatus.Running)
                return false;
            bool available = true;
            bool countdown = false;
            try
            {
                countdown = CountdownReady(current, main);
            }
            catch
            {
                available = false; // Missing optional contracts retain the Started path.
            }
            window = ActivationWindow(false, true, available, countdown);
        }
        // While waiting, vanilla samplers and renderer queues continue normally between Updates.
        return window && gate.SeedReady(Time.realtimeSinceStartupAsDouble, main, windowStart);
    }

    /// <summary>
    /// True when the final-countdown screen is up and the camera manager, player camera controller and screen manager agree on the local player's gameplay camera.
    /// </summary>
    /// <remarks>
    /// Not inlined; it touches optional EFT UI types, so callers wrap it in a try/catch and a failure keeps the Started route.
    /// </remarks>
    /// <param name="current">The live game world.</param>
    /// <param name="main">The gameplay camera.</param>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static bool CountdownReady(GameWorld current, Camera main)
    {
        if (!Singleton<AbstractGame>.Instantiated ||
            !EFT.CameraControl.CameraManager.Exist || !Singleton<EFT.CameraControl.PlayerCameraController>.Instantiated)
        {
            return false;
        }

        var manager = EFT.CameraControl.CameraManager.Instance;
        var controller = Singleton<EFT.CameraControl.PlayerCameraController>.Instance;
        var screens = EFT.UI.Screens.EftScreenManager.Instance;
        return manager != null && manager.IsActive && manager.Camera != null && manager.Camera == main && controller != null &&
            controller.Player == current.MainPlayer && controller.Camera == main && screens != null &&
            screens.CheckCurrentScreen(EFT.UI.Screens.EEftScreenType.FinalCountdown);
    }

    #endregion

    #region Gameplay camera and loot readiness

    /// <summary>
    /// Finds the local player's active <c>FPS Camera</c>. Prefers the camera manager/controller agreement for the tracked world's main player
    /// (used by both LocalGame and Fika CoopGame) because <see cref="Camera.main"/> can briefly select an optic or menu camera; falls back to <see cref="Camera.main"/>.
    /// A failing probe is logged once and reported as unavailable.
    /// </summary>
    /// <param name="gameplay">The gameplay camera; null when the method returns false.</param>
    /// <returns>True when an active, enabled <c>FPS Camera</c> was found.</returns>
    internal bool TryPreparationCamera(out Camera gameplay)
    {
        gameplay = null;
        try
        {
            // Camera.main can briefly select an optic/menu camera. Prefer the
            // controller/manager agreement used by both LocalGame and Fika CoopGame.
            Camera main = null;
            if (EFT.CameraControl.CameraManager.Exist && Singleton<EFT.CameraControl.PlayerCameraController>.Instantiated)
            {
                var manager = EFT.CameraControl.CameraManager.Instance;
                var controller = Singleton<EFT.CameraControl.PlayerCameraController>.Instance;
                var world = _trackedWorld();
                if (manager != null && controller != null && manager.Camera == controller.Camera &&
                    world != null && controller.Player == world.MainPlayer)
                {
                    main = manager.Camera;
                }
            }
            if (main == null)
                main = Camera.main;
            if (main == null || !IsFpsCamera(main) || !main.isActiveAndEnabled)
                return false;
            gameplay = main;
            return true;
        }
        catch (Exception error)
        {
            Log.InfoOnce("plugin.preparation-camera", "Gameplay camera probe failed; treating it as unavailable: " + error.Message);
            return false;
        }
    }

    private bool IsFpsCamera(Camera camera)
    {
        if (ReferenceEquals(camera, _fpsCamera))
            return true;
        if (camera.name != "FPS Camera")
            return false;
        _fpsCamera = camera;
        return true;
    }

    /// <summary>
    /// True when loot preparation may proceed: the live raid belongs to the tracked world and is Started, or Running with the active raid camera.
    /// A failing camera probe is logged once and waits for the Started route.
    /// </summary>
    internal bool LootPreparationReady
    {
        get
        {
            if (!TryLiveRaid(out var current, out var status) || !ReferenceEquals(current, _trackedWorld()))
                return false;
            if (status == GameStatus.Started)
                return true;
            try
            {
                return ActiveRaidCamera(current);
            }
            catch (Exception error)
            {
                Log.InfoOnce("plugin.loot-camera", "Raid camera probe failed; loot preparation waits for the Started path: " + error.Message);
                return false;
            }
        }
    }

    /// <summary>
    /// True when the camera manager is active and its camera is the local player's, the controller's camera and <see cref="Camera.main"/>.
    /// </summary>
    /// <remarks>
    /// Not inlined; it touches optional EFT camera types, so callers wrap it in a try/catch.
    /// </remarks>
    /// <param name="current">The live game world.</param>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static bool ActiveRaidCamera(GameWorld current)
    {
        if (!EFT.CameraControl.CameraManager.Exist || !Singleton<EFT.CameraControl.PlayerCameraController>.Instantiated)
            return false;
        var manager = EFT.CameraControl.CameraManager.Instance;
        var controller = Singleton<EFT.CameraControl.PlayerCameraController>.Instance;
        return manager != null && manager.IsActive && manager.Camera != null && manager.Camera.gameObject.activeInHierarchy &&
            controller != null && controller.Player == current.MainPlayer && controller.Camera == manager.Camera && Camera.main == manager.Camera;
    }

    #endregion
}
