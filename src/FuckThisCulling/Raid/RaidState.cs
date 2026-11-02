using System;
using Comfort.Common;
using EFT;
using FuckThisCulling.PerfectCulling;
using UnityEngine;

namespace FuckThisCulling;

// Pure reads of EFT's raid singletons. It owns no state: the tracked world is the controller's.
internal sealed class RaidState
{
    private readonly Func<GameWorld> _trackedWorld;

    internal RaidState(Func<GameWorld> trackedWorld)
    {
        _trackedWorld = trackedWorld;
    }

    internal bool RaidReady => TryLiveRaid(out _, out var status) && status == GameStatus.Started;

    internal bool TryLiveRaid(out GameWorld current, out GameStatus status)
    {
        current = null;
        status = default;
        try
        {
            if (!Singleton<GameWorld>.Instantiated || !Singleton<AbstractGame>.Instantiated)
                return false;
            current = Singleton<GameWorld>.Instance;
            var game = Singleton<AbstractGame>.Instance;
            if (current == null || game == null || current.MainPlayer == null || current.MainPlayer.HealthController?.IsAlive != true)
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

    internal static bool ActivationWindow(bool started, bool running, bool countdownAvailable, bool countdown)
        => started || running && countdownAvailable && countdown;

    internal bool ActivationReady(double windowStart, PcGeometryGate gate)
    {
        if (!TryLiveRaid(out var current, out var status) || !ReferenceEquals(current, _trackedWorld()) || !TryPreparationCamera(out var main))
            return false;
        bool window;
        if (status == GameStatus.Started)
            window = ActivationWindow(true, false, false, false);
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

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static bool CountdownReady(GameWorld current, Camera main)
    {
        if (!Singleton<AbstractGame>.Instantiated ||
            !EFT.CameraControl.CameraManager.Exist || !Singleton<EFT.CameraControl.PlayerCameraController>.Instantiated)
            return false;
        var manager = EFT.CameraControl.CameraManager.Instance;
        var controller = Singleton<EFT.CameraControl.PlayerCameraController>.Instance;
        var screens = EFT.UI.Screens.EftScreenManager.Instance;
        return manager != null && manager.IsActive && manager.Camera != null && manager.Camera == main && controller != null &&
            controller.Player == current.MainPlayer && controller.Camera == main && screens != null &&
            screens.CheckCurrentScreen(EFT.UI.Screens.EEftScreenType.FinalCountdown);
    }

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
                    main = manager.Camera;
            }
            if (main == null)
                main = Camera.main;
            if (main == null || main.name != "FPS Camera" || !main.isActiveAndEnabled)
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
}
