# UnityPlayer layout evidence (2026-10-30)

Read-only inspection of the installed x64 UnityPlayer; no game launch, memory writes, patching or performance measurement. These verdicts concern **this binary only**, not a supported native-memory interface.

## Identity and reproduction

- RSDS/PDB: `UnityPlayer_Win64_player_mono_x64.pdb`, ID `BD9605D7A8BC4F21AF766D4707334ADC1`.
- DLL: 30,817,704 bytes; SHA-256 `bf491512c0122395c4ba0316b936f22cb2d586bbf320c9417904dac3c07cc9be`.
- Preferred image base: `0x180000000`; `SizeOfImage=0x1E42000`.
- Unity's public PDB downloaded successfully. System `dbghelp.dll` reported `SymPdb`, matching GUID and age. `dumpbin` 14.51.36260.0 produced the instruction excerpts below.
- Raw identity, symbol CSVs and disassemblies stay in gitignored `artifacts/native-layout/`. The successful expanded capture printed `UNITYPLAYER_LAYOUT_PASS id=BD9605D7A8BC4F21AF766D4707334ADC1 symbols=66 disasm=63`.

From the repository root, with `SPT_INSTALL_PATH` set (or pass `--spt <install>`):

```text
python tests/analysis/UnityPlayerLayout.py
python tests/analysis/UnityPlayerLayout.py --function Renderer::SetShadowCastingMode --function ObjectDispatcher::ObjectChanged --function RecordHierarchyChangedInternal --function CullLights --function Light::AddToManager
```

`--function` is repeatable and takes an exact undecorated symbol name. Additional inspected names were `` `anonymous namespace'::ObjectToTypeDispatchDataHandle ``, `Camera::PrepareCullingParameters`, `Camera::PrepareCullingParametersRendererArrays`, `PrepareSceneNodes`, `CullDynamicScene`, `SceneLights::Update` and `MemoryManager::Allocate`. `--rva` was also used to resolve direct call targets at `0x5BE490`, `0x5BFCF0`, `0x5C2D80`, `0x3C44E0` and `0x3FDC20` before following them by exact name.

Addresses below are **RVAs**, including instruction addresses in excerpts. Add the preferred image base to compare with dumpbin's VAs. Sizes inferred from the next public symbol may include padding; an excerpt after a function's return is not part of that function's success path.

## Claim verdicts

`confirmed` means the quoted instructions establish that sub-claim, not that a runtime optimization is safe or worthwhile. `partial` and `unknown` do not pass a gate requiring confirmation. No runtime lifetime, ownership, thread-safety or performance claim is inferred from a field offset.

| Claim | Verdict | Evidence (function, RVA, instruction excerpt) | Consequence for gate |
|---|---|---|---|
| P1: `forceRenderingOff` is a byte at renderer `+0x140`. | confirmed | `Renderer_Set_Custom_PropForceRenderingOff`, `0xA31D0`: at `0xA32D2`, `setne al`; `0xA32D5`, `mov byte ptr [rcx+140h],al`. | Confirms this field and normalized boolean store for this binary only. |
| P1: successful `forceRenderingOff` mutation is a single renderer store with no subsequent callee. | confirmed | Same binding, `0xA32D5` store, then `add rsp,60h; pop rbp; ret` at `0xA32E0`. Alternate success path stores at `0xA32A6` and returns at `0xA32BE`. | No dirty/scene/bounds call follows either successful store. Does not independently authorize bypassing the binding. |
| P1: argument/thread checks in the `forceRenderingOff` binding chain are established. | partial | Same binding: native pointer loaded from `[rax+10h]` at `0xA327E`; `test rcx,rcx; je 0xA32E1` at `0xA3291`. Pre-store indirect calls use `[0x181CFA8F0]` (VA), e.g. `0xA3201`; their runtime target/thread-check semantics were not established. | Strict P1 confirmation is not claimed for the complete binding contract. |
| P1: `shadowCastingMode` is likewise just a renderer-field store (or shares the `+0x140` byte). | refuted | `Renderer_Set_Custom_PropShadowCastingMode`, `0xA2CD0`, calls `Renderer::SetShadowCastingMode` (`0x466560`) at `0xA2DD0`. Callee: `and dword ptr [rcx+128h],0FFFFFF3Fh; and edx,3; shl edx,6; or dword ptr [rcx+128h],edx` (`0x466566`–`0x466579`). | It uses bits 6–7 of `+0x128`, not the force-off byte. Do not substitute a direct byte write. |
| P1: the shadow setter has no calls or scene updates after mutation. | refuted | After the store at `0x466579`, conditional calls: `` `anonymous namespace'::ObjectToTypeDispatchDataHandle `` (`0x5BE490`) at `0x46658D`, `ObjectDispatcher::ObjectChanged` (`0x5BFCF0`) at `0x4665A0`, `RecordHierarchyChangedInternal` (`0x5C2D80`) at `0x4665BF`. Then scene-handle lookup and `mov dword ptr [r8+14h],ecx` at `0x466609`. | **Perf 1 no-go for `shadowCastingMode` under the handoff gate:** direct writes would skip observable setter work. No replacement/shim is implemented. |
| P2: `isVisible` reads renderer `+0x128 & 0x1000`. | confirmed | `Renderer_Get_Custom_PropIsVisible`, `0xA2A50`: `test dword ptr [rax+128h],1000h` at `0xA2B27`; zero branches to false. | Exact renderer flag test established; diagnostics only. |
| P2: `isVisible` additionally requires scene handle at `+0x168 != -1`. | confirmed | Same getter, `0xA2B33`: `cmp dword ptr [rax+168h],0FFFFFFFFh; je 0xA2B4C`; success `mov al,1; ret`. | Exact validity predicate established, not pointer lifetime safety. |
| P2: scene entries are based at scene `+0x88`. | confirmed | `Renderer::SetShadowCastingMode`, `0x466560`: load scene global at `0x4665D9`, `mov rcx,qword ptr [rax+88h]` at `0x4665E0`, then entry indexing. Also `RendererScene::SceneAfterCullingOutputReady`, `0x3EE860`, loads `[rbx+88h]` at `0x3EE950`. | Structural scene-array evidence exists, but not from a complete `IsVisibleInScene` accessor. |
| P2: scene-entry stride is 24 bytes. | confirmed | Shadow setter: `lea rdx,[rax+rax*2]` (`0x4665D5`), `lea r8,[rcx+rdx*8]` (`0x4665F0`). Post-culling scan: `add rsi,18h` (`0x3EE977`). | Confirms stride, not that entries may be cached across scene mutations. |
| P2: per-entry visibility bytes are based at scene `+0xC8`. | confirmed | `RendererScene::SceneAfterCullingOutputReady`, `0x3EE860`: `mov r14,qword ptr [rbx+0C8h]` (`0x3EE942`); `cmp byte ptr [r14+rdi],1` (`0x3EE949`); `or byte ptr [r14+rdi],4` (`0x3EE96F`); `inc rdi`. | Confirms byte array and indexing; this is mutable post-cull state, not independent hide evidence. |
| P2: full `IsVisibleInScene` getter chain establishes all scene offsets/masks and their query semantics. | unknown | `*IsVisibleInScene*` returned zero public symbols. The inspected `Renderer_Get_Custom_PropIsVisible` success path tests only the renderer flag and handle; the scene array instructions above are in setter/scan code, not that getter. | **P2 overall partial; Perf 2 remains blocked** by the strict getter/`IsVisibleInScene` confirmation rule. Do not equate scan bytes with the getter without further evidence. |
| P3: global LOD manager pointer is at RVA `0x1CF96A0`. | confirmed | `LODGroup_CUSTOM_ForceLOD`, `0xCC620`: `mov rax,qword ptr [0x181CF96A0]` at `0xCC77E`. `LODGroupManager::UpdateLODGroupComponents` (`0x4FCAE0`) loads the same global at `0x4FCB00`. | Exact global access established from code, not a public data-symbol label. |
| P3: manager slot array is at `+0x8`. | confirmed | `LODGroup_CUSTOM_ForceLOD`: `mov rcx,qword ptr [rax+8]` at `0xCC789`; `LODGroupManager::CalculateLODMasks` (`0x4FC670`): `mov rcx,qword ptr [rsi+8]` at `0x4FC750`. | Array base established; array relocation/lifetime remains a future design obligation. |
| P3: manager count is at `+0x18`. | confirmed | `CalculateLODMasks`: `mov r14,qword ptr [rsi+18h]` at `0x4FC6FB`; start `ebx=1`, `cmp rbx,r14` at `0x4FC730`; increment and compare at `0x4FC783`–`0x4FC78E`. | It is the iteration bound including reserved slot 0; live iteration begins at slot 1. |
| P3: slot stride is `0x68`. | confirmed | `LODGroup_CUSTOM_ForceLOD`: `imul rdx,rdx,68h` (`0xCC785`). `CalculateLODMasks`: `mov edi,68h` (`0x4FC739`), `add rdi,68h` (`0x4FC78A`, also `0x4FC865`). | Exact slot address calculation established. |
| P3: slot back-pointer to LODGroup is at `+0x58`. | confirmed | `LODGroup::SyncLODGroupManager`, `0x4FB540`, passes group in `r8` (`mov r8,rbx`, `0x4FB5BE`) to `LODGroupManager::UpdateLODGroupParameters` (`0x4FD1D0`); callee computes slot at `0x4FD218`–`0x4FD21C`, then `mov qword ptr [rbx+58h],r8` at `0x4FD230`. | Confirms back-pointer provenance; rechecking it would still be required before any future mutation. |
| P3: forced mask byte is slot `+0x60`. | confirmed | `LODGroup_CUSTOM_ForceLOD`: `mov byte ptr [rdx+rcx+60h],r8b` (`0xCC78D`). `LODGroupManager::CalculateLODMask` (`0x4FC400`): `movzx ecx,byte ptr [rcx+60h]` (`0x4FC403`). | Confirms write/read agreement. |
| P3: LODGroup slot index is at `+0x70`. | confirmed | `LODGroup_CUSTOM_ForceLOD`: `mov edx,dword ptr [rax+70h]` at `0xCC6EC`; `test edx,edx; jne` rejects zero before global/stride lookup. `SyncLODGroupManager` also reads `[rbx+70h]` at `0x4FB5B6`. | Index 0 is invalid/reserved on this binding path. |
| P3: nonzero forced byte returns early from the per-group mask calculation. | confirmed | `CalculateLODMask`, `0x4FC400`: `test cl,cl; je 0x4FC41E` (`0x4FC407`); nonzero path writes output byte and zero fade, then `ret` at `0x4FC41D`. | Skips distance/transition work in this per-group function only; parent loop still visits every slot. |
| P3: forcing level 7 writes mask `0x80`; clearing forced LOD writes zero. | confirmed | `LODGroup_CUSTOM_ForceLOD`, `0xCC761`: `xor r8b,r8b; test ebx,ebx; js 0xCC77E`; otherwise clamp to 7, `mov r8d,1; shl r8b,cl`, then byte store. | Layout gate for Perf 3 passes. Still needs LOD bucket ≥3% of D main-thread samples and a separate PreserveShadows/proxy/ownership design; no LOD behavior changes here. |
| P4: locate the post-culling scene visibility-byte scan. | confirmed | `RendererScene::SceneAfterCullingOutputReady`, `0x3EE860`: scene count `[rbx+98h]` at `0x3EE920`; byte-array load/test at `0x3EE942`/`0x3EE949`; conditional virtual call `[rax+0D8h]` at `0x3EE969`, then byte `or 4`, advance one byte/24-byte entry, back-edge `jne 0x3EE942` at `0x3EE97F`. | Profile `SceneVisibility` first. The loop includes a conditional virtual callback, so optimizing it cannot be treated as only a byte scan. Require its function's inclusive share ≥2% on main or render thread in D arms. |
| P4: locate the all-lights counting walk used for buffer sizing. | confirmed | `CullLights`, `0x3FC750`: global list `[0x181CF9450]` loaded at `0x3FC76A`; loop at `0x3FC780`: `mov rax,[rax+8]; inc r14; cmp rax,rcx; jne 0x3FC780`. Count then feeds `lea rcx,[r14*8+0EBh]` (`0x3FC7BB`), `shl rax,4` (`0x3FC7E3`), `imul rax,r14` (`0x3FC839`), and `MemoryManager::Allocate` (`0x35CB50`) call at `0x3FC92F`. `Light::AddToManager` (`0x388300`) uses this same global at `0x38837D` and links the light node at `0x3883AB`–`0x3883BA`. | Profile `LightSetup`=`CullLights`; its entry walk counts registered lights without inspecting their rendering eligibility. Require inclusive share ≥2% on main or render thread in D arms before a separate design. The whole function does more than count/size. |
| P4: the light-counting walk unconditionally runs once per frame. | unknown | `CullScene`, `0x3FE100`, conditionally calls `CullLights` at `0x3FE38A`, after checking camera/cull flags at `0x3FE36D`. No frame-frequency measurement was made. | Established per qualifying cull invocation, not once-per-frame cadence. Do not infer aggregate cost from static code. |

## Setter-chain interpretation

The shadow setter's post-store work is not an artifact of disassembling the next symbol. Its `ret` is at `0x466612`, after all quoted calls and the scene-entry update. The calls are conditional on dispatch state and renderer type; the scene entry update is conditional on a non-`-1` scene handle. The followed `ObjectDispatcher::ObjectChanged` body indexes dispatch data and records changed IDs; `RecordHierarchyChangedInternal` traverses hierarchy/component data and makes further conditional calls. The exact subsystem semantics are not required to refute a single-store/no-further-call claim, and are not generalized into an unsupported native replacement.

Conversely, error/exception paths following the force-off binding's success returns do not mean it calls a dirtying function after a successful store. Its visible success paths really end immediately after the byte store; unresolved pre-store indirect calls prevent claiming complete knowledge of its binding checks.

## Symbol resolution caveat

The public PDB does not name the LOD global at its exact address. The required `rva.csv` row for `0x1CF96A0` resolves the **nearest preceding public symbol**, `SpriteMaskHelper<DrawUtil>::s_MaskInteraction + 0x90`. That is not the global's identity and must not be treated as such. The code references above establish use as the LOD manager pointer. `--rva` deliberately reports nearest-symbol-plus-offset, not inferred variable names.

The required masks produced rows: `*ForceRenderingOff*` 2, `*ShadowCastingMode*` 6, `*CalculateLODMask*` 2. `*PrepareSceneCullingParameters*` matched zero; nearby relevant names were discovered from the single full-symbol enumeration and followed by exact name, not guessed into the evidence.

## Exact undecorated names for native-profile buckets

These are public-PDB names, not C++ decorated linker names or conjectural replacements. Regexes should escape punctuation and anchor names (or accept profiler signatures after the exact base name).

| Bucket | Exact names | Scope caveat |
|---|---|---|
| `Culling` | `CullScene`; `CullDynamicScene` | Inclusive timings overlap with callees/buckets; do not sum buckets. |
| `LOD` | `LODGroupManager::CalculateLODMasks`; `LODGroupManager::CalculateLODMask`; other observed `LODGroupManager::` methods: `PositionRotationChangeJob`, `LODGroupManager`, `~LODGroupManager`, `RemoveLODGroup`, `CalculateLODDataArray`, `AddLODGroup`, `UpdateLODGroupParameters`, `UpdateLODGroupComponents` | Prefix each listed method with `LODGroupManager::`; constructors/destructors are not steady-state mask work. |
| `SceneVisibility` | `RendererScene::SceneAfterCullingOutputReady` | Includes setting visibility from cull outputs and conditional callbacks, not just scanning. |
| `LightSetup` | `CullLights` | Contains the sizing walk and subsequent light-culling/setup work. Function-level sampling cannot isolate just the entry loop. |
| `RendererSetters` | `Renderer_Set_Custom_PropForceRenderingOff`; `Renderer_Set_Custom_PropShadowCastingMode` | These are the requested P1 binding setters; `Renderer::SetShadowCastingMode` is their inspected native callee, not a substitute for the binding bucket. |

No unknown-function fallback is needed for the two P4 bucket identities. This inspection establishes no saved time, FPS gain, safe native write interface or rendered-output equivalence. All runtime gates in the [performance/correctness handoff](performance-correctness-handoff.md) still apply.
