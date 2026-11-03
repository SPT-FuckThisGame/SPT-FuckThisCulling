using System;
using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace FuckThisCulling.Interop;

/// <summary>
/// Read-only view of FuckTheseFX's R8 actor stencil mask for one camera (soft interop, persisted contract: see AGENTS.md).
/// </summary>
/// <remarks>
/// FTFX (<c>Source/Occlusion/CameraOcclusion.cs</c>) draws that mask in its AfterGBuffer buffer "FTFX AO - material and actor masks" whenever an actor/bleed/live/foliage
/// feature needs it, allocates it at <c>camera.pixelWidth x camera.pixelHeight</c>, sets <c>Active</c> only after a complete Record and nulls the mask when the effect is disposed.
/// <para>
/// Cross-mod reflection chain, resolved by member name (renaming any of these in FuckTheseFX breaks the bridge, which then fails open):
/// <c>Plugin.occlusion</c> -&gt; <c>XeGTAOIntegration.bindings</c> (a dictionary) -&gt; <c>Binding.Camera</c> / <c>Binding.Effect</c> -&gt; <c>CameraOcclusion.actorMask</c> / <c>CameraOcclusion.Active</c>.
/// </para>
/// <para>
/// Layout is resolved by reflection only on a rare retry (at most every 120 frames while no effect is cached); each frame runs cached closed delegates, never reflection.
/// The texture is never written, resized or released here. Any layout mismatch or exception disables the bridge for this engine (fail open to our own pass).
/// </para>
/// Main-thread only: it reads <c>Time.frameCount</c> and Unity render textures.
/// </remarks>
internal sealed class FtfxActorMask
{
    /// <summary>The FuckTheseFX plugin GUID; also the target of <see cref="Plugin"/>'s soft BepInDependency, so it must match FuckTheseFX's <c>Plugin.Guid</c>.</summary>
    internal const string PluginGuid = "com.rootdarkarchon.fuckthesefx";
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const int ResolveIntervalFrames = 120;
    private readonly Camera _camera;
    private IDictionary _bindings;
    private FieldInfo _bindingCamera;
    private FieldInfo _bindingEffect;
    private FieldInfo _effectMask;
    private MethodInfo _effectActive;
    private Func<RenderTexture> _mask;
    private Func<bool> _active;
    private int _nextResolveFrame;

    /// <summary>Creates the bridge for one camera; resolution is deferred to the first <see cref="Acquire"/>.</summary>
    /// <param name="camera">The camera whose FTFX effect binding is looked up by reference.</param>
    internal FtfxActorMask(Camera camera)
    {
        _camera = camera;
    }

    #region Acquisition

    /// <summary>True once the bridge is permanently disabled for this engine (FuckTheseFX absent, layout mismatch or an exception); <see cref="Acquire"/> then returns null.</summary>
    internal bool Unsupported { get; private set; }

    /// <summary>Why <see cref="Unsupported"/> was set; null while the bridge is supported.</summary>
    internal string Reason { get; private set; }

    /// <summary>
    /// The live mask for this camera, or null when it is not provably current: no effect bound to this camera, effect inactive/disposed, or a size/format different from ours.
    /// The texture is borrowed: never write, resize or release it.
    /// </summary>
    /// <param name="width">Our camera's pixel width; a mask of any other width is rejected.</param>
    /// <param name="height">Our camera's pixel height; a mask of any other height is rejected.</param>
    /// <returns>The R8_UNorm mask texture, or null.</returns>
    internal RenderTexture Acquire(int width, int height)
    {
        if (Unsupported || _camera == null)
            return null;
        if (_mask == null && !Resolve())
            return null;
        try
        {
            var texture = _mask();
            if (texture == null)
            {
                _mask = null;
                _active = null;
                return null;
            }
            if (!_active() || !texture.IsCreated() || texture.width != width || texture.height != height || texture.graphicsFormat != GraphicsFormat.R8_UNorm)
                return null;
            return texture;
        }
        catch (Exception error)
        {
            Disable("cached accessor failed: " + error.Message);
            return null;
        }
    }

    #endregion

    #region Layout resolution

    private bool Resolve()
    {
        if (Time.frameCount < _nextResolveFrame)
            return false;
        _nextResolveFrame = Time.frameCount + ResolveIntervalFrames;
        try
        {
            if (_bindings == null && !ResolveLayout())
                return false;
            foreach (var binding in _bindings.Values)
            {
                if (binding == null || (Camera)_bindingCamera.GetValue(binding) != _camera)
                    continue;
                var effect = _bindingEffect.GetValue(binding);
                if (effect == null)
                    continue;
                _mask = ReadField(_effectMask, effect);
                _active = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), effect, _effectActive);
                return true;
            }
        }
        catch (Exception error)
        {
            Disable("resolve failed: " + error.Message);
        }

        return false;
    }

    private bool ResolveLayout()
    {
        if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) || info.Instance == null)
        {
            Disable("FuckTheseFX not loaded");
            return false;
        }
        var plugin = info.Instance;
        var integration = plugin.GetType().GetField("occlusion", Members)?.GetValue(plugin);
        if (integration == null || integration.GetType().Name != "XeGTAOIntegration")
        {
            Disable("XeGTAO integration absent");
            return false;
        }
        var dictionary = integration.GetType().GetField("bindings", Members);
        var arguments = dictionary?.FieldType.IsGenericType == true ? dictionary.FieldType.GetGenericArguments() : null;
        if (arguments == null || arguments.Length != 2 || dictionary.GetValue(integration) is not IDictionary table)
        {
            Disable("bindings layout mismatch");
            return false;
        }
        var cameraField = arguments[1].GetField("Camera", Members);
        var effectField = arguments[1].GetField("Effect", Members);
        if (cameraField == null || cameraField.FieldType != typeof(Camera) || effectField == null || effectField.FieldType.Name != "CameraOcclusion")
        {
            Disable("binding layout mismatch");
            return false;
        }
        var textureField = effectField.FieldType.GetField("actorMask", Members);
        var activeGetter = effectField.FieldType.GetProperty("Active", Members)?.GetGetMethod(true);
        if (textureField == null || textureField.FieldType != typeof(RenderTexture) || activeGetter == null || activeGetter.ReturnType != typeof(bool))
        {
            Disable("effect layout mismatch");
            return false;
        }
        _bindingCamera = cameraField;
        _bindingEffect = effectField;
        _effectMask = textureField;
        _effectActive = activeGetter;
        _bindings = table;
        return true;
    }

    // Closed over the effect instance; skipVisibility reads FTFX's private field without per-call reflection.
    private static Func<RenderTexture> ReadField(FieldInfo field, object target)
    {
        var method = new DynamicMethod("FuckThisCulling.FtfxActorMask", typeof(RenderTexture), [typeof(object)], typeof(FtfxActorMask).Module, true);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, field.DeclaringType);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Ret);
        return (Func<RenderTexture>)method.CreateDelegate(typeof(Func<RenderTexture>), target);
    }

    private void Disable(string reason)
    {
        Unsupported = true;
        Reason = reason;
        _mask = null;
        _active = null;
    }

    #endregion
}
