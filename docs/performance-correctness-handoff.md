# Performance and correctness opportunities handoff (2026-10-30)

Goal: list candidate changes that could improve frame time or visual correctness, so they can be checked and measured independently. Nothing here has been built, run or measured against this mod. Every item is a **[hypothesis]**. Expected gains are guesses until matched A/D whole-frame measurement shows them (see `AGENTS.md`, "Tests, measurement and deployment").

## Fixed engine build

The target engine never changes. The installed `UnityPlayer.dll` has PDB ID `BD9605D7A8BC4F21AF766D4707334ADC1` (RSDS GUID + age, Unity 2022.3.43f1). That makes it a one-time cost to reverse-engineer this exact binary:

- Unity's public symbol file for this build gives function names and RVAs. Disassembly gives struct layouts and what each setter actually does.
- Any native read or write must still check the PDB ID and expected bytes first, and fail open if they differ.
- Native pointers still need lifetime checks: objects get destroyed, and manager arrays move when they grow or when entries are removed.
- No Unity native calls from worker threads.

## Performance candidates

Ordered by expected value against effort. Steps 1 and 5 gate the rest.

1. **Write hide flags directly in native memory.**
   - Today hides and reveals go through the managed `Renderer.forceRenderingOff` / `shadowCastingMode` setters. Each one is a managed→native call.
   - Candidate layout: `forceRenderingOff` at renderer `+0x140`. Verify this against the PDB and the setter's disassembly.
   - If the setter only stores the flag (no scene dirtying, callbacks or other side effects), a direct write could cut main-thread cost during hide/reveal bursts. Do the same check for `shadowCastingMode`.
   - Measure: main-thread apply time during bursts, then matched A/D frames.
2. **Read Unity's visibility state directly for diagnostics.**
   - Candidate layout: renderer `isVisible` = `+0x128 & 0x1000`, valid when the scene handle at `+0x168` is not `-1`. Each scene holds 24-byte entries at `+0x88` and one visibility byte per entry at `+0xc8`.
   - This could make the `isVisible` census and benchmark observers much cheaper, and show per-pass selection.
   - Use it for diagnostics and scheduling hints only. It is last-frame, per-pass data and reacts to our own hides, so it must never count as evidence for a hide.
3. **Skip LOD work for groups we fully hide.**
   - Unity's `LODGroupManager::CalculateLODMasks` works out every LOD group's level for every camera each frame. The per-group step returns early when the group's forced-level byte is set.
   - Forcing a fully hidden group to an unused level (7) would draw nothing for that group. The loop still visits forced groups, so the full saving may also need a loop-level change; measure first.
   - Candidate layout: global LOD manager pointer at RVA `0x1CF96A0`; slots at manager `+0x8` (count at `+0x18`), each `0x68` bytes, with the back-pointer to the group at `+0x58` and the forced mask at `+0x60`; the group's slot index is at `LODGroup+0x70`.
   - Conflicts with current policy: it also removes shadows, so it only fits groups whose shadows we already drop. It must be reconciled with PreserveShadows, shadow-proxy inheritance and the rule that we don't own Unity LODs.
   - Restore must clear only a byte we set, and re-check the slot's back-pointer before every write.
   - Likely the largest single gain, and the highest risk. Needs matched A/D proof.
4. **Engine loop speedups that don't change what's drawn.**
   - Two native loops may be worth optimizing in place:
     - the post-culling scan of the scene visibility byte array (`SceneAfterCullingOutputReady`);
     - the per-frame walk over all lights that only sizes buffers.
   - Only pursue these if step 5 shows they cost real time in our frames. Rendered output, call order and fallbacks must stay identical, and patches must verify their bytes and restore only if the jump is still ours.
5. **Profile native code by function name (do this first).**
   - Use the public PDB to attribute native time in matched A/D captures to named Unity functions (culling, LOD, scene visibility, light setup).
   - This decides whether steps 3 and 4 are worth doing, and gives a baseline for every other item.
6. **Pace startup work by measured cost.**
   - Admit startup preparation work by a smoothed estimate of each item's cost against a frame budget, instead of a fixed count. Always admit at least one item per frame.
   - Profile per-item cost first. Never delay safety reveals, and keep the atomic handoff unchanged.

## Correctness candidates

1. **One-sided motion margin in the Hi-Z test.**
   - Today old or moving samples can reveal but cannot create hides.
   - Alternative: grow the projected test rectangle only on the side where nearer cover can slide off the object. Scale the growth by eye velocity, sample age, and the depth gap between cover and object, with a cap. Forward motion widens the side facing the screen centre.
   - The margin may only make a hide proof stricter. Age, pose and jitter checks stay, and uncertain results still reveal immediately.
   - Expected effect: earlier reveals at moving edges (corner peeks, sprinting, leaning). It may also let more moving samples prove hides, which would help performance too.
   - Targets: box projection in `assets/Visibility.compute`; pose and cadence inputs from `VisibilityEngine.cs` and `StagedQueries.cs`.
   - Measure: reveal latency and missed pixels in scripted motion, GPU time, matched A/D frames.
2. **Optic turn anticipation.**
   - Add a keep-visible region on the side the optic is turning towards, sized by measured angular velocity with a cap (around 0.1 s or 30° of lead), on top of the existing margin ring.
   - Keep the ring anchoring, and keep the rule that only merged FPS+optic packets create hides.
   - Targets: `OpticCamera.cs` margins and the optic merge in `Visibility.compute`.
   - Measure: pop-in during fast scoped sweeps and reversals, optic GPU cost.
3. **Check where the optic depth actually comes from.**
   - The current check compares dimensions only, so a wrong depth buffer of the same size would pass.
   - Confirm per camera, in a diagnostic-only capture, that the optic `ResolvedDepth` really holds the optic's own current depth, across ADS, zoom and resolution changes. This settles the open optic item in `docs/known-issues.md`.
4. **Fast tests outside Unity.**
   - Link the Unity-free `VisibilityDeltaCache` code into a .NET console test. Compare packed-mask tails, sparse vs dense results and predecessor gaps against a simple reference, over randomized sequences.
   - These add to the Editor fixtures (for example `GpuChangeChainCpuFixture`); they don't replace them.

## Suggested order

1. Read-only disassembly against the public PDB to confirm the layouts and setter side effects behind performance items 1–3.
2. Native profile of matched A/D captures (performance item 5).
3. In-game moving-edge, scope-sweep and optic-depth-source measurements (correctness items 1–3). This needs explicit authorization to run the game.
4. Implement only the items those measurements justify, one at a time, each with matched A/D evidence.
