using System;
using EFT.Interactive;
using UnityEngine;

namespace FuckThisCulling.Engine;

// Pure classification of one renderer: material kind, decal, sky, glass, owner/driver detection and the coverage reason. Shared by
// registration (RendererRegistry), the engine's eligibility policy and the culling census, which classify the same facts without a registered slot.
internal static class CoverageClassifier
{
    // The nearest owner component of each kind above (or on) a renderer. Null members use the UnityEngine.Object comparison, so a destroyed owner is absent.
    internal readonly struct Owners
    {
        internal readonly LootItem Loot;
        internal readonly WorldInteractiveObject Interactive;
        internal readonly WindowBreaker Window;
        internal readonly Rigidbody Body;
        internal readonly Animator Animator;
        internal readonly Animation Animation;

        internal Owners(LootItem loot, WorldInteractiveObject interactive, WindowBreaker window, Rigidbody body, Animator animator, Animation animation)
        {
            Loot = loot;
            Interactive = interactive;
            Window = window;
            Body = body;
            Animator = animator;
            Animation = animation;
        }

        internal static Owners Read(Component origin) => new Owners(
            origin.GetComponentInParent<LootItem>(true),
            origin.GetComponentInParent<WorldInteractiveObject>(true),
            origin.GetComponentInParent<WindowBreaker>(true),
            origin.GetComponentInParent<Rigidbody>(true),
            origin.GetComponentInParent<Animator>(true),
            origin.GetComponentInParent<Animation>(true));

        internal bool Dynamic => Loot != null || Interactive != null || Window != null || Body != null || Animator != null || Animation != null;

        internal bool UnsupportedDriver => Loot == null && Interactive == null && Window == null && (Body != null || Animator != null || Animation != null);

        // Reference comparison: a destroyed owner still counts as present here.
        internal bool LacksMappedOwners =>
            ReferenceEquals(Loot, null) && ReferenceEquals(Interactive, null) && ReferenceEquals(Window, null);

        internal bool AnyDestroyed => Destroyed(Loot) || Destroyed(Interactive) || Destroyed(Window) || Destroyed(Body) || Destroyed(Animator) || Destroyed(Animation);

        private static bool Destroyed(Component owner) => !ReferenceEquals(owner, null) && owner == null;
    }

    // Everything the eligibility and coverage policy reads about one renderer.
    internal readonly struct Facts
    {
        internal readonly MeshRenderer Renderer;
        internal readonly GameObject GameObject;
        internal readonly bool Retired;
        internal readonly bool Proxy;
        internal readonly bool Sky;
        internal readonly bool Dynamic;
        internal readonly bool AttachedToPlayer;
        internal readonly byte Kind;
        internal readonly Owners Owners;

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

        internal Facts WithDynamic(bool dynamic) => new Facts(Renderer, GameObject, Retired, Proxy, Sky, dynamic, AttachedToPlayer, Kind, Owners);
    }

    internal static bool Glass(Material m) =>
        m != null && m.shader != null &&
        (m.shader.name == "Global Fog/Transparent Reflective Specular" ||
            (m.shader.name == "FogSix/Glass/Transparent Reflective Specular" && m.HasProperty("_FogSixGlass")));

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
            if (!Glass(m))
                glass = false;
        }
        return (byte)(tree ? 1 : glass ? 2 : 0);
    }

    internal static bool IsSky(Material[] materials)
    {
        for (int i = 0; i < materials.Length; i++)
        {
            var m = materials[i];
            if (m != null && m.shader != null && m.shader.name.StartsWith("Time of Day/", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    // Anchor: the nearest owner's transform (loot first), else the renderer's own transform.
    internal static void ResolveAnchor(in Owners owners, Transform self, out Transform anchor, out Transform anchorParent)
    {
        Component owner = (Component)owners.Loot ?? (Component)owners.Interactive ?? (Component)owners.Window ?? (Component)owners.Body ?? (Component)owners.Animator ?? owners.Animation;
        anchor = owner != null ? owner.transform : self;
        anchorParent = anchor.parent;
    }

    internal static bool OwnersStale(Transform self, Transform parent, Transform anchor, Transform anchorParent, in Owners owners) =>
        self.parent != parent || anchor == null || anchor.parent != anchorParent || owners.AnyDestroyed;

    // The coverage reason in the original native short-circuit order. The caller records metrics from the returned reason.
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

    // Classifies an arbitrary mesh renderer, registered or not (census). Nothing here reads or writes registry state.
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
