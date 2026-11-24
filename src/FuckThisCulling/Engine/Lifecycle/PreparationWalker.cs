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
        private LootItem _loot;
        private WorldInteractiveObject _interactive;
        private WindowBreaker _window;
        private Rigidbody _body;
        private Animator _animator;
        private Animation _animation;
        private bool _blocked;

        /// <summary>True once a player ancestor or an explicit block rejects the subtree.</summary>
        internal readonly bool Blocked => _blocked;

        /// <summary>Marks the subtree blocked when <paramref name="blocked"/> is set; a block is never cleared.</summary>
        internal void Block(bool blocked) => _blocked |= blocked;

        /// <summary>Folds <paramref name="t"/>'s own components into the context (self first, so the nearest owner wins). The caller has already rejected players.</summary>
        internal void Visit(Transform t)
        {
            // Step rejects a blocked context or a Player on t before calling Visit, so t
            // is never a player and the block cannot change here.
            // GetComponent includes disabled components and inactive GameObjects. Taking
            // self first is exactly the nearest-owner rule of GetComponentInParent(true).
            _loot = t.GetComponent<LootItem>() ?? _loot;
            _interactive = t.GetComponent<WorldInteractiveObject>() ?? _interactive;
            _window = t.GetComponent<WindowBreaker>() ?? _window;
            _body = t.GetComponent<Rigidbody>() ?? _body;
            _animator = t.GetComponent<Animator>() ?? _animator;
            _animation = t.GetComponent<Animation>() ?? _animation;
        }

        /// <summary>The context of <paramref name="t"/>'s ancestors and itself, resolved with <c>GetComponentInParent(true)</c>; default for a null transform.</summary>
        internal static AncestorContext Above(Transform t)
        {
            if (t == null)
                return default;
            return new AncestorContext
            {
                _loot = t.GetComponentInParent<LootItem>(true),
                _interactive = t.GetComponentInParent<WorldInteractiveObject>(true),
                _window = t.GetComponentInParent<WindowBreaker>(true),
                _body = t.GetComponentInParent<Rigidbody>(true),
                _animator = t.GetComponentInParent<Animator>(true),
                _animation = t.GetComponentInParent<Animation>(true),
                _blocked = t.GetComponentInParent<EFT.Player>(true) != null
            };
        }

        /// <summary>The classifier owner set of this context.</summary>
        internal readonly CoverageClassifier.Owners ToOwners() => new(_loot, _interactive, _window, _body, _animator, _animation);
    }

    /// <summary>One entry of the depth-first stack: a node, the owners above it and how far its children have been pushed.</summary>
    private struct Frame
    {
        /// <summary>The node this frame visits.</summary>
        internal Transform transform;

        /// <summary>The owners above the node, extended by the node itself once <see cref="visited"/>.</summary>
        internal AncestorContext owners;

        /// <summary>The index of the next child of <see cref="transform"/> to push.</summary>
        internal int child;

        /// <summary>True once the node itself was inspected for owners and a renderer.</summary>
        internal bool visited;
    }

    private readonly List<Frame> _stack = [];
    private readonly Queue<Scene> _scenes = new();
    private readonly HashSet<int> _sceneHandles = [];
    private readonly List<GameObject> _roots = [];
    private int _rootIndex;
    private readonly List<RendererRegistry.Candidate> _candidates = [];
    private readonly List<MeshRenderer> _shadows = [];
    private readonly Dictionary<MeshRenderer, RendererRegistry.Candidate> _seen = [];
    // Candidates a finished synchronous walk handed back (see Recycle); empty for the startup walker, which never recycles.
    private readonly Stack<RendererRegistry.Candidate> _spare = [];
    private const int MaxSpareCandidates = 256;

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
        owners.Block(blocked);
        if (owners.Blocked || root.GetComponent<EFT.Player>() != null)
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
            if (frame.owners.Blocked || t.GetComponent<EFT.Player>() != null)
            {
                _stack.RemoveAt(last);
                return;
            }
            frame.owners.Visit(t);
            frame.visited = true;
            _stack[last] = frame;
            var r = t.GetComponent<MeshRenderer>();
            if (!frame.owners.Blocked && r != null && _seen.TryAdd(r, null))
            {
                var filter = t.GetComponent<MeshFilter>();
                var materials = CoverageClassifier.ReadMaterials(r);
                if (filter != null && filter.sharedMesh != null && ValidMaterials(materials))
                {
                    if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                    {
                        _shadows.Add(r);
                    }
                    else
                    {
                        var entry = RentCandidate(r, filter, materials, frame.owners.ToOwners());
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
        {
            _stack.RemoveAt(last);
        }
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

    /// <summary>
    /// Like <see cref="Clear"/>, but keeps up to <see cref="MaxSpareCandidates"/> discovered candidates for the next walk to re-initialize instead of allocating.
    /// Only a caller that has finished with every candidate and kept no reference to one may recycle: the late owner walk registers its candidates
    /// (the registry copies them) and then recycles. The startup walker's candidates stay reachable through <see cref="TryGetCandidate"/> until it is cleared.
    /// </summary>
    internal void Recycle()
    {
        for (int i = 0; i < _candidates.Count && _spare.Count < MaxSpareCandidates; i++)
            _spare.Push(_candidates[i]);
        Clear();
    }

    private RendererRegistry.Candidate RentCandidate(MeshRenderer renderer, MeshFilter filter, IReadOnlyList<Material> materials, in CoverageClassifier.Owners owners)
    {
        if (_spare.Count == 0)
            return new RendererRegistry.Candidate(renderer, filter, materials, in owners);
        var candidate = _spare.Pop();
        candidate.Initialize(renderer, filter, materials, in owners);
        return candidate;
    }

    /// <summary>True when the material list is non-empty and every material and shader exists.</summary>
    internal static bool ValidMaterials(IReadOnlyList<Material> materials)
    {
        if (materials.Count == 0)
            return false;
        for (int i = 0; i < materials.Count; i++)
        {
            if (materials[i] == null || materials[i].shader == null)
                return false;
        }

        return true;
    }

    #endregion
}
