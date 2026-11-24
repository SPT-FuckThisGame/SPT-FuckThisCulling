using System;
using System.Collections.Generic;
using EFT.Interactive;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// Pure classification of one renderer: material kind, decal, sky, glass, owner/driver detection and the coverage reason. Shared by
/// registration (<see cref="RendererRegistry"/>), the engine's eligibility policy and the culling census, which classify the same facts without a registered slot.
/// </summary>
/// <remarks>
/// Holds no registry state and writes none; its only state is main-thread scratch (<see cref="ReadMaterials"/>'s list and the per-shader name cache). Main thread only: it reads Unity components, transforms and materials.
/// Null checks on Unity objects are deliberate and differ by member. <c>!= null</c> / <c>== null</c> is the <c>UnityEngine.Object</c> comparison,
/// so a destroyed object counts as absent; <see cref="object.ReferenceEquals"/> sees the managed wrapper only, so a destroyed object counts as present.
/// Members below say which of the two they use, and the pairs are not interchangeable.
/// </remarks>
internal static class CoverageClassifier
{
    /// <summary>
    /// The nearest owner component of each kind above (or on) a renderer. Null members use the <c>UnityEngine.Object</c> comparison, so a destroyed owner is absent.
    /// </summary>
    /// <remarks>
    /// A snapshot taken by <see cref="Read"/>. It is not refreshed when the hierarchy changes; <see cref="AnyDestroyed"/> and
    /// <see cref="OwnersStale"/> detect that a held snapshot has gone stale.
    /// </remarks>
    internal readonly struct Owners
    {
        /// <summary>The nearest <see cref="LootItem"/>, or null.</summary>
        internal readonly LootItem Loot;

        /// <summary>The nearest <see cref="WorldInteractiveObject"/> (door, switch and similar), or null.</summary>
        internal readonly WorldInteractiveObject Interactive;

        /// <summary>The nearest <see cref="WindowBreaker"/>, or null. A renderer under one is classified as a pane (kind 2).</summary>
        internal readonly WindowBreaker Window;

        /// <summary>The nearest <see cref="UnityEngine.Rigidbody"/>, or null.</summary>
        internal readonly Rigidbody Body;

        /// <summary>The nearest <see cref="UnityEngine.Animator"/>, or null.</summary>
        internal readonly Animator Animator;

        /// <summary>The nearest legacy <see cref="UnityEngine.Animation"/>, or null.</summary>
        internal readonly Animation Animation;

        /// <summary>Creates a snapshot from already-resolved owners; any argument may be null.</summary>
        internal Owners(LootItem loot, WorldInteractiveObject interactive, WindowBreaker window, Rigidbody body, Animator animator, Animation animation)
        {
            Loot = loot;
            Interactive = interactive;
            Window = window;
            Body = body;
            Animator = animator;
            Animation = animation;
        }

        /// <summary>Resolves every owner kind with <c>GetComponentInParent</c> (inactive objects included), starting at <paramref name="origin"/> itself.</summary>
        /// <param name="origin">The renderer, or the component whose hierarchy is searched.</param>
        /// <returns>The owner snapshot.</returns>
        internal static Owners Read(Component origin) => new(
            origin.GetComponentInParent<LootItem>(true),
            origin.GetComponentInParent<WorldInteractiveObject>(true),
            origin.GetComponentInParent<WindowBreaker>(true),
            origin.GetComponentInParent<Rigidbody>(true),
            origin.GetComponentInParent<Animator>(true),
            origin.GetComponentInParent<Animation>(true));

        /// <summary>Whether any owner of any kind is present (<c>UnityEngine.Object</c> comparison). A dynamic renderer's geometry can move after registration.</summary>
        internal bool Dynamic => Loot != null || Interactive != null || Window != null || Body != null || Animator != null || Animation != null;

        /// <summary>
        /// Whether the renderer is driven only by a rigidbody, animator or legacy animation that no loot, interactive or window owner accounts for.
        /// Such drivers are unsupported and the renderer stays visible (<see cref="AuditReason.UnknownDriver"/>).
        /// </summary>
        internal bool UnsupportedDriver => Loot == null && Interactive == null && Window == null && (Body != null || Animator != null || Animation != null);

        /// <summary>
        /// Whether none of the loot, interactive or window owners was ever resolved. Reference comparison: a destroyed owner still counts as present here,
        /// unlike <see cref="Dynamic"/> and <see cref="UnsupportedDriver"/>.
        /// </summary>
        internal bool LacksMappedOwners =>
            ReferenceEquals(Loot, null) && ReferenceEquals(Interactive, null) && ReferenceEquals(Window, null);

        /// <summary>
        /// Whether any owner was resolved but has since been destroyed (a managed reference that now compares equal to null). Means the snapshot is stale.
        /// </summary>
        internal bool AnyDestroyed => Destroyed(Loot) || Destroyed(Interactive) || Destroyed(Window) || Destroyed(Body) || Destroyed(Animator) || Destroyed(Animation);

        private static bool Destroyed(Component owner) => !ReferenceEquals(owner, null) && owner == null;
    }

    /// <summary>Everything the eligibility and coverage policy reads about one renderer.</summary>
    /// <remarks>
    /// A by-value snapshot: a registered slot builds it from its record (<see cref="RendererRegistry.CoverageFacts"/>) and the census builds it for an
    /// unregistered renderer with <see cref="Assess"/>.
    /// </remarks>
    internal readonly struct Facts
    {
        /// <summary>The renderer under test; may be a destroyed Unity object.</summary>
        internal readonly MeshRenderer Renderer;

        /// <summary>The renderer's GameObject as captured; eligibility uses it in preference to <see cref="Renderer"/>'s own when present.</summary>
        internal readonly GameObject GameObject;

        /// <summary>Whether the slot has been retired. Always false for an unregistered renderer.</summary>
        internal readonly bool Retired;

        /// <summary>Whether the renderer is a Perfect Culling proxy.</summary>
        internal readonly bool Proxy;

        /// <summary>Whether a material uses a <c>Time of Day/</c> shader.</summary>
        internal readonly bool Sky;

        /// <summary>Whether the renderer has an owner and so may move after registration (see <see cref="CoverageClassifier.Owners.Dynamic"/>).</summary>
        internal readonly bool Dynamic;

        /// <summary>Whether the renderer is under an <c>EFT.Player</c> subtree.</summary>
        internal readonly bool AttachedToPlayer;

        /// <summary>The material kind: 0 ordinary mesh, 1 tree (SpeedTree), 2 glass pane. See <see cref="Classify"/>.</summary>
        internal readonly byte Kind;

        /// <summary>The owner snapshot the facts were derived from.</summary>
        internal readonly Owners Owners;

        /// <summary>Creates a fact snapshot from already-evaluated values.</summary>
        internal Facts(MeshRenderer renderer, GameObject gameObject, bool retired, bool proxy, bool sky, bool dynamic, bool attachedToPlayer, byte kind, in Owners owners)
        {
            Renderer = renderer;
            GameObject = gameObject;
            Retired = retired;
            Proxy = proxy;
            Sky = sky;
            Dynamic = dynamic;
            AttachedToPlayer = attachedToPlayer;
            Kind = kind;
            Owners = owners;
        }

        /// <summary>Copies the facts with <see cref="Dynamic"/> replaced.</summary>
        /// <param name="dynamic">The new dynamic flag.</param>
        /// <returns>The adjusted copy; this value is unchanged.</returns>
        internal Facts WithDynamic(bool dynamic) => new(Renderer, GameObject, Retired, Proxy, Sky, dynamic, AttachedToPlayer, Kind, Owners);
    }

    /// <summary>
    /// The shader-name-derived facts of one shader, read once per shader instance by <see cref="TraitsOf"/>. Names are immutable, so the flags never change
    /// for a live shader. <see cref="ShaderTraits.FogSixGlassName"/> is only half of the FogSix glass test: each material must also have <c>_FogSixGlass</c>.
    /// </summary>
    [Flags]
    private enum ShaderTraits : byte
    {
        /// <summary>The name starts with <c>Time of Day/</c> (ordinal).</summary>
        Sky = 1,

        /// <summary>The name contains <c>SpeedTree</c> (ordinal).</summary>
        Tree = 2,

        /// <summary>The name starts with <c>Decal/</c> (ordinal).</summary>
        Decal = 4,

        /// <summary>The name is <c>Global Fog/Transparent Reflective Specular</c>.</summary>
        GlassName = 8,

        /// <summary>The name is <c>FogSix/Glass/Transparent Reflective Specular</c>.</summary>
        FogSixGlassName = 16,
    }

    /// <summary>
    /// The most shaders <see cref="ShaderTraitCache"/> holds before it is dropped and refilled. A map loads a few hundred to a few thousand distinct shaders,
    /// so this is never reached in steady state; it only bounds the entries (and the destroyed <c>Shader</c> wrappers they keep alive) a long session can accumulate.
    /// </summary>
    private const int ShaderTraitCacheLimit = 4096;

    // Main thread only. Keyed by the Shader reference: a destroyed shader is never looked up (callers test it against null first), and a different
    // shader never compares equal to a destroyed key.
    private static readonly Dictionary<Shader, ShaderTraits> ShaderTraitCache = new();

    // Main thread only. Filled by ReadMaterials; valid until the next call.
    private static readonly List<Material> MaterialScratch = new(8);

    /// <summary>
    /// Reads a renderer's shared materials into a shared scratch list without allocating (<c>Renderer.sharedMaterials</c> allocates an array per call).
    /// </summary>
    /// <param name="renderer">The renderer; must be a live Unity object.</param>
    /// <returns>The scratch list, overwritten by the next call from any caller: consume it before reading another renderer's materials and never keep it.</returns>
    internal static List<Material> ReadMaterials(Renderer renderer)
    {
        renderer.GetSharedMaterials(MaterialScratch);
        return MaterialScratch;
    }

    /// <summary>Drops the shader-trait cache and the material scratch list so an ended engine keeps no shader or material wrappers of its raid alive.</summary>
    internal static void ResetCaches()
    {
        ShaderTraitCache.Clear();
        MaterialScratch.Clear();
    }

    /// <summary>The name-derived facts of a live shader; reads <c>shader.name</c> (which allocates) only the first time this shader instance is seen.</summary>
    /// <param name="shader">A shader that is not null under the Unity comparison.</param>
    private static ShaderTraits TraitsOf(Shader shader)
    {
        if (ShaderTraitCache.TryGetValue(shader, out var traits))
            return traits;
        string name = shader.name;
        traits = 0;
        if (name.StartsWith("Time of Day/", StringComparison.Ordinal))
            traits |= ShaderTraits.Sky;
        if (name.Contains("SpeedTree"))
            traits |= ShaderTraits.Tree;
        if (name.StartsWith("Decal/", StringComparison.Ordinal))
            traits |= ShaderTraits.Decal;
        if (name == "Global Fog/Transparent Reflective Specular")
            traits |= ShaderTraits.GlassName;
        else if (name == "FogSix/Glass/Transparent Reflective Specular")
            traits |= ShaderTraits.FogSixGlassName;
        if (ShaderTraitCache.Count >= ShaderTraitCacheLimit)
            ShaderTraitCache.Clear();
        ShaderTraitCache[shader] = traits;
        return traits;
    }

    /// <summary>
    /// Classifies a renderer's shared materials in one pass. Tree wins over glass, and an empty list is neither. A null or destroyed material, or one
    /// whose shader is null or destroyed (Unity comparison), is no sky, no tree, no decal and no glass, and so keeps the whole list from being decal or glass.
    /// </summary>
    /// <param name="materials">The renderer's shared materials (the <see cref="ReadMaterials"/> scratch list in production).</param>
    /// <param name="decal">True for a nonempty list in which every material and shader exists and every shader name starts with <c>Decal/</c> (ordinal).</param>
    /// <param name="sky">True when any material uses a shader whose name starts with <c>Time of Day/</c> (ordinal); such renderers are sky and never covered.</param>
    /// <returns>
    /// The kind: 1 when any shader name contains <c>SpeedTree</c>; else 2 when every material uses one of the two transparent glass shaders
    /// (<c>Global Fog/Transparent Reflective Specular</c>, or the FogSix glass shader whose material has <c>_FogSixGlass</c>); else 0. Persisted into the box tag.
    /// </returns>
    internal static byte Classify(IReadOnlyList<Material> materials, out bool decal, out bool sky)
    {
        int count = materials.Count;
        bool glass = count > 0;
        bool tree = false;
        decal = count > 0;
        sky = false;
        for (int i = 0; i < count; i++)
        {
            var m = materials[i];
            var shader = m == null ? null : m.shader;
            if (shader == null)
            {
                decal = false;
                glass = false;
                continue;
            }
            var traits = TraitsOf(shader);
            if ((traits & ShaderTraits.Sky) != 0)
                sky = true;
            if ((traits & ShaderTraits.Tree) != 0)
                tree = true;
            if ((traits & ShaderTraits.Decal) == 0)
                decal = false;
            // The property test stays per material: the shader name only says the material can be FogSix glass.
            if ((traits & ShaderTraits.GlassName) == 0 && ((traits & ShaderTraits.FogSixGlassName) == 0 || !m.HasProperty("_FogSixGlass")))
                glass = false;
        }
        return (byte)(tree ? 1 : glass ? 2 : 0);
    }

    /// <summary>
    /// Resolves the anchor transform: the nearest owner's transform (loot first), else the renderer's own transform. Owner order is loot, interactive,
    /// window, rigidbody, animator, animation.
    /// </summary>
    /// <remarks>
    /// The owner is picked with <c>??</c>, a reference test, so a destroyed owner is still selected and then falls back to <paramref name="self"/>
    /// through the Unity comparison; it does not fall through to the next owner kind.
    /// </remarks>
    /// <param name="owners">The owner snapshot.</param>
    /// <param name="self">The renderer's own transform.</param>
    /// <param name="anchor">The chosen anchor.</param>
    /// <param name="anchorParent">The anchor's parent at this moment, kept to detect re-parenting later (<see cref="OwnersStale"/>).</param>
    internal static void ResolveAnchor(in Owners owners, Transform self, out Transform anchor, out Transform anchorParent)
    {
        Component owner = (Component)owners.Loot ?? (Component)owners.Interactive ?? (Component)owners.Window ?? (Component)owners.Body ?? (Component)owners.Animator ?? owners.Animation;
        anchor = owner != null ? owner.transform : self;
        anchorParent = anchor.parent;
    }

    /// <summary>
    /// Whether a registered renderer's owner metadata no longer matches the hierarchy: the renderer or the anchor was re-parented, the anchor was
    /// destroyed, or any owner was destroyed. Changed metadata invalidates proof and membership, so the caller re-reads owners.
    /// </summary>
    /// <param name="self">The renderer's transform.</param>
    /// <param name="parent">The renderer's parent as recorded.</param>
    /// <param name="anchor">The anchor as recorded (Unity null counts as destroyed).</param>
    /// <param name="anchorParent">The anchor's parent as recorded.</param>
    /// <param name="owners">The recorded owner snapshot.</param>
    internal static bool OwnersStale(Transform self, Transform parent, Transform anchor, Transform anchorParent, in Owners owners) =>
        self.parent != parent || anchor == null || anchor.parent != anchorParent || owners.AnyDestroyed;

    /// <summary>
    /// The coverage reason in the original native short-circuit order: player, unknown driver, native glass, window, loot, movable. The caller records metrics from the returned reason.
    /// </summary>
    /// <param name="f">The renderer's facts.</param>
    /// <param name="nativeGlassActive">Whether native procedural glass is active, which excludes pane renderers (kind 2).</param>
    /// <param name="settings">The window, loot and movable culling settings, read live.</param>
    /// <returns>The first matching exclusion, or <see cref="AuditReason.Eligible"/>.</returns>
    internal static AuditReason Coverage(in Facts f, bool nativeGlassActive, PluginSettings settings)
    {
        if (f.AttachedToPlayer)
            return AuditReason.Player;
        // Unknown drivers retain the original native short-circuit query order.
        if (f.Owners.UnsupportedDriver)
            return AuditReason.UnknownDriver;
        if (f.Kind == 2 && nativeGlassActive)
            return AuditReason.NativeGlass;
        // WindowBreaker mutates only its own Renderer and spawns pieces after damage; sibling panes under
        // the same intact owner are untouched and restore with the owner before any break.
        var window = f.Owners.Window;
        if (window != null && (!settings.CullWindows.Value || window.IsDamaged || window.BrakeByDefault))
            return AuditReason.Window;
        var loot = f.Owners.Loot;
        if (loot != null && (!settings.CullLoot.Value || loot.IsPhysicsOn || loot.RigidBody != null || loot.Platform != null || loot is Corpse))
            return AuditReason.Loot;
        if (f.Dynamic && loot == null && window == null && !settings.CullMovables.Value)
            return AuditReason.Movable;
        return AuditReason.Eligible;
    }

    /// <summary>Classifies an arbitrary mesh renderer, registered or not (census). Nothing here reads or writes registry state.</summary>
    /// <param name="renderer">The renderer to classify.</param>
    /// <param name="proxy">Whether the caller knows the renderer to be a Perfect Culling proxy.</param>
    /// <param name="filter">The renderer's <c>MeshFilter</c>, or null.</param>
    /// <param name="mesh">The filter's shared mesh, or null when there is no filter.</param>
    /// <returns>The facts; <see cref="Facts.Retired"/> is false and <see cref="Facts.Dynamic"/> is owner-derived.</returns>
    internal static Facts Assess(MeshRenderer renderer, bool proxy, out MeshFilter filter, out Mesh mesh)
    {
        var materials = ReadMaterials(renderer);
        filter = renderer.GetComponent<MeshFilter>();
        var owners = Owners.Read(renderer);
        mesh = filter == null ? null : filter.sharedMesh;
        byte kind = Classify(materials, out _, out bool sky);
        if (owners.Window != null)
            kind = 2;
        bool player = renderer.GetComponentInParent<EFT.Player>(true) != null;
        return new Facts(renderer, renderer.gameObject, false, proxy, sky, owners.Dynamic, player, kind, owners);
    }
}
