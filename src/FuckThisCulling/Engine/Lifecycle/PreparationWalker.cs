using System.Collections.Generic;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace FuckThisCulling.Engine;

/// <summary>
/// Resumable depth-first discovery of map renderers: one <see cref="Step"/> visits one scene, root or hierarchy node. It owns the traversal
/// cursors and the discovered candidates, and holds no reference to the engine, so it is usable for the startup map walk and for late additions
/// alike. Player-owned subtrees are pruned without visiting their descendants. Main thread only.
/// </summary>
internal sealed class PreparationWalker
{
    /// <summary>
    /// The nearest owner components above a node, captured once per traversal so renderers never re-query the hierarchy.
    /// </summary>
    internal struct AncestorContext
    {
        internal LootItem loot;
        internal WorldInteractiveObject interactive;
        internal WindowBreaker window;
        internal Rigidbody body;
        internal Animator animator;
        internal Animation animation;
        internal bool blocked;
        internal void Visit(Transform t)
        {
            // GetComponent includes disabled components and inactive GameObjects. Taking
            // self first is exactly the nearest-owner rule of GetComponentInParent(true).
            loot = t.GetComponent<LootItem>() ?? loot;
            interactive = t.GetComponent<WorldInteractiveObject>() ?? interactive;
            window = t.GetComponent<WindowBreaker>() ?? window;
            body = t.GetComponent<Rigidbody>() ?? body;
            animator = t.GetComponent<Animator>() ?? animator;
            animation = t.GetComponent<Animation>() ?? animation;
            blocked |= t.GetComponent<EFT.Player>() != null;
        }
        internal static AncestorContext Above(Transform t)
        {
            if (t == null)
                return default;
            return new AncestorContext
            {
                loot = t.GetComponentInParent<LootItem>(true),
                interactive = t.GetComponentInParent<WorldInteractiveObject>(true),
                window = t.GetComponentInParent<WindowBreaker>(true),
                body = t.GetComponentInParent<Rigidbody>(true),
                animator = t.GetComponentInParent<Animator>(true),
                animation = t.GetComponentInParent<Animation>(true),
                blocked = t.GetComponentInParent<EFT.Player>(true) != null
            };
        }
        internal CoverageClassifier.Owners ToOwners() => new CoverageClassifier.Owners(loot, interactive, window, body, animator, animation);
    }

    private struct Frame
    {
        internal Transform transform;
        internal AncestorContext owners;
        internal int child;
        internal bool visited;
    }

    private readonly List<Frame> _stack = new List<Frame>();
    private readonly Queue<Scene> _scenes = new Queue<Scene>();
    private readonly HashSet<int> _sceneHandles = new HashSet<int>();
    private readonly List<GameObject> _roots = new List<GameObject>();
    private int _rootIndex;
    private readonly List<RendererRegistry.Candidate> _candidates = new List<RendererRegistry.Candidate>();
    private readonly List<MeshRenderer> _shadows = new List<MeshRenderer>();
    private readonly Dictionary<MeshRenderer, RendererRegistry.Candidate> _seen = new Dictionary<MeshRenderer, RendererRegistry.Candidate>();

    #region State

    /// <summary>True when no frame, root or scene remains to visit.</summary>
    internal bool Complete => _stack.Count == 0 && _scenes.Count == 0 && _rootIndex >= _roots.Count;

    /// <summary>The number of renderer candidates discovered so far.</summary>
    internal int Count => _candidates.Count;

    /// <summary>The number of shadows-only renderers discovered so far.</summary>
    internal int ShadowCount => _shadows.Count;

    /// <summary>The discovered candidate at <paramref name="index"/>, in discovery order.</summary>
    internal RendererRegistry.Candidate CandidateAt(int index) => _candidates[index];

    /// <summary>The discovered shadows-only renderer at <paramref name="index"/>, in discovery order.</summary>
    internal MeshRenderer ShadowAt(int index) => _shadows[index];

    /// <summary>The candidate discovered for <paramref name="renderer"/>, or false when it was not seen or was rejected.</summary>
    internal bool TryGetCandidate(MeshRenderer renderer, out RendererRegistry.Candidate candidate) =>
        _seen.TryGetValue(renderer, out candidate) && candidate != null;

    #endregion

    #region Discovery

    /// <summary>Queues a loaded scene (already known to be a location scene) once per scene handle.</summary>
    internal void AddScene(Scene scene)
    {
        if (_sceneHandles.Add(scene.handle))
            _scenes.Enqueue(scene);
    }

    /// <summary>
    /// Queues a subtree. The ancestors' owners are captured once; a player ancestor, an explicit <paramref name="blocked"/> or a player root rejects the subtree.
    /// </summary>
    internal void AddRoot(Transform root, bool blocked)
    {
        if (root == null)
            return;
        var owners = AncestorContext.Above(root.parent);
        owners.blocked |= blocked;
        if (owners.blocked || root.GetComponent<EFT.Player>() != null)
            return;
        _stack.Add(new Frame { transform = root, owners = owners });
    }

    /// <summary>Visits one scene, root or hierarchy node.</summary>
    internal void Step()
    {
        if (_stack.Count == 0)
        {
            if (_rootIndex < _roots.Count)
            {
                var root = _roots[_rootIndex++];
                if (root != null)
                    AddRoot(root.transform, false);
                return;
            }
            _roots.Clear();
            _rootIndex = 0;
            if (_scenes.Count > 0)
            {
                var scene = _scenes.Dequeue();
                if (scene.isLoaded)
                    scene.GetRootGameObjects(_roots);
            }
            return;
        }
        int last = _stack.Count - 1;
        var frame = _stack[last];
        var t = frame.transform;
        if (t == null)
        {
            _stack.RemoveAt(last);
            return;
        }
        if (!frame.visited)
        {
            // A player blocks the entire branch, not merely its renderers.
            // Do not visit thousands of bot weapon/ammo descendants.
            if (frame.owners.blocked || t.GetComponent<EFT.Player>() != null)
            {
                _stack.RemoveAt(last);
                return;
            }
            frame.owners.Visit(t);
            frame.visited = true;
            _stack[last] = frame;
            var r = t.GetComponent<MeshRenderer>();
            if (!frame.owners.blocked && r != null && _seen.TryAdd(r, null))
            {
                var filter = t.GetComponent<MeshFilter>();
                var materials = r.sharedMaterials;
                if (filter != null && filter.sharedMesh != null && ValidMaterials(materials))
                {
                    if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                        _shadows.Add(r);
                    else
                    {
                        var entry = new RendererRegistry.Candidate(r, filter, materials, frame.owners.ToOwners());
                        _candidates.Add(entry);
                        _seen[r] = entry;
                    }
                }
            }
            return;
        }
        if (frame.child < t.childCount)
        {
            var child = t.GetChild(frame.child++);
            _stack[last] = frame;
            _stack.Add(new Frame { transform = child, owners = frame.owners });
        }
        else
            _stack.RemoveAt(last);
    }

    /// <summary>Drops every cursor and every discovered candidate.</summary>
    internal void Clear()
    {
        _stack.Clear();
        _scenes.Clear();
        _sceneHandles.Clear();
        _roots.Clear();
        _rootIndex = 0;
        _candidates.Clear();
        _shadows.Clear();
        _seen.Clear();
    }

    /// <summary>True when the material array is non-empty and every material and shader exists.</summary>
    internal static bool ValidMaterials(Material[] materials)
    {
        if (materials.Length == 0)
            return false;
        for (int i = 0; i < materials.Length; i++)
            if (materials[i] == null || materials[i].shader == null)
                return false;
        return true;
    }

    #endregion
}
