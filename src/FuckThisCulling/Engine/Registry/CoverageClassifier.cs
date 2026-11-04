using System;
using EFT.Interactive;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// Pure classification of one renderer: material kind, decal, sky, glass, owner/driver detection and the coverage reason. Shared by
/// registration (<see cref="RendererRegistry"/>), the engine's eligibility policy and the culling census, which classify the same facts without a registered slot.
/// </summary>
/// <remarks>
/// Holds no state and writes none. Main thread only: it reads Unity components, transforms and materials.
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

        /// <summary>The material kind: 0 ordinary mesh, 1 tree (SpeedTree), 2 glass pane. See <see cref="MaterialKind"/>.</summary>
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

    /// <summary>Whether a material is one of the two transparent glass shaders (<c>Global Fog/Transparent Reflective Specular</c>, or the FogSix glass shader with <c>_FogSixGlass</c>).</summary>
    /// <param name="m">The material; a null or destroyed material (Unity comparison) or one without a shader is not glass.</param>
    internal static bool Glass(Material m)
    {
        if (m == null)
            return false;
        var shader = m.shader;
        return shader != null && IsGlassShader(m, shader.name);
    }

    /// <summary>The glass test for a live material whose live shader's name was already read (one native <c>shader</c> read and one name allocation per material).</summary>
    /// <param name="m">The material.</param>
    /// <param name="shaderName">The name of <paramref name="m"/>'s shader.</param>
    private static bool IsGlassShader(Material m, string shaderName) =>
        shaderName == "Global Fog/Transparent Reflective Specular" ||
        (shaderName == "FogSix/Glass/Transparent Reflective Specular" && m.HasProperty("_FogSixGlass"));

    /// <summary>
    /// Classifies a renderer's shared materials. Tree wins over glass, and an empty list is neither.
    /// </summary>
    /// <param name="materials">The renderer's shared materials.</param>
    /// <param name="decal">True for a nonempty list in which every material and shader exists and every shader name starts with <c>Decal/</c> (ordinal).</param>
    /// <returns>The kind: 1 when any shader name contains <c>SpeedTree</c>; else 2 when every material is <see cref="Glass"/>; else 0. Persisted into the box tag.</returns>
    internal static byte MaterialKind(Material[] materials, out bool decal)
    {
        bool glass = materials.Length > 0;
        bool tree = false;
        decal = materials.Length > 0;
        for (int i = 0; i < materials.Length; i++)
        {
            var m = materials[i];
            var shader = m == null ? null : m.shader;
            string name = shader == null ? null : shader.name;
            if (name != null && name.Contains("SpeedTree"))
                tree = true;
            if (name == null || !name.StartsWith("Decal/", StringComparison.Ordinal))
                decal = false;
            if (shader == null || !IsGlassShader(m, name))
                glass = false;
        }
        return (byte)(tree ? 1 : glass ? 2 : 0);
    }

    /// <summary>Whether any material uses a shader whose name starts with <c>Time of Day/</c> (ordinal); such renderers are sky and never covered.</summary>
    /// <param name="materials">The renderer's shared materials.</param>
    internal static bool IsSky(Material[] materials)
    {
        for (int i = 0; i < materials.Length; i++)
        {
            var m = materials[i];
            var shader = m == null ? null : m.shader;
            if (shader != null && shader.name.StartsWith("Time of Day/", StringComparison.Ordinal))
                return true;
        }
        return false;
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
        var materials = renderer.sharedMaterials;
        filter = renderer.GetComponent<MeshFilter>();
        var owners = Owners.Read(renderer);
        mesh = filter == null ? null : filter.sharedMesh;
        bool sky = IsSky(materials);
        byte kind = MaterialKind(materials, out _);
        if (owners.Window != null)
            kind = 2;
        bool player = renderer.GetComponentInParent<EFT.Player>(true) != null;
        return new Facts(renderer, renderer.gameObject, false, proxy, sky, owners.Dynamic, player, kind, owners);
    }
}
