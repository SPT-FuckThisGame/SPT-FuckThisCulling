using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.Rendering;

namespace FuckThisCulling
{
    internal sealed partial class VisibilityDeltaCache
    {
        // Diagnostic-only lane lookup; no scan, reflection or mutation.
        internal bool CensusTinyHoleHeld(int index)=>index>=0&&index<count&&(wordMetadata[index/4].Tiny&(2u<<((index&3)*8)))!=0;
    }

    internal sealed partial class VisibilityEngine
    {
        static readonly int detailStaticBoundsPaddingId=Shader.PropertyToID("DetailStaticBoundsPadding");
        // Include every configuration value, plus AA policy; exclude changing jitter offsets.
        string CensusPolicy()
        {
            var b=new StringBuilder();
            foreach(var field in typeof(Plugin).GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).OrderBy(f=>f.Name,StringComparer.Ordinal))
            {
                if(!field.FieldType.IsGenericType||field.FieldType.GetGenericTypeDefinition()!=typeof(BepInEx.Configuration.ConfigEntry<>))continue;
                var config=field.GetValue(host);var value=config==null?null:field.FieldType.GetProperty("Value").GetValue(config,null);
                b.Append(field.Name).Append('=').Append(Convert.ToString(value,CultureInfo.InvariantCulture)).Append(';');
            }
            b.Append("cycle=").Append(host.NativeJitterCycleFrames).Append(";confirm=").Append(host.RequiredConfirmation).Append(';').Append(MeasurementAaPolicy);
            return b.ToString();
        }
        static string CensusHierarchyPath(Transform t)
        {
            var names=new List<string>();for(;t!=null;t=t.parent)names.Add(t.name);names.Reverse();return string.Join("/",names);
        }
        static string CensusMatrix(Matrix4x4 m)=>Csv(string.Join(";",Enumerable.Range(0,16).Select(i=>F(m[i]))));
        sealed partial class Slot
        {
            internal Matrix4x4 censusQueryVP;
            internal int censusBoxCount;
        }
        Matrix4x4 CensusQueryMatrix(Slot slot,Matrix4x4 view)
        {
            // Save the exact GPU clip-space matrix already needed by the query.
            // Frozen mode discards 'retained', but leaves its slot and packet alive.
            slot.censusBoxCount=entries.Count;
            return slot.censusQueryVP=GL.GetGPUProjectionMatrix(slot.queryProjection,false)*view;
        }
        static Vector4[] CensusPlanes(Matrix4x4 vp)
        {
            var w=vp.GetRow(3);var z=vp.GetRow(2);
            return new[]{w+vp.GetRow(0),w-vp.GetRow(0),w+vp.GetRow(1),w-vp.GetRow(1),z,w-z};
        }
        static string CensusFrustum(Vector4[] planes,Bounds b)
        {
            bool intersects=false;
            foreach(var plane in planes)
            {
                var normal=new Vector3(plane.x,plane.y,plane.z);
                float distance=Vector3.Dot(normal,b.center)+plane.w;
                float radius=Vector3.Dot(new Vector3(Mathf.Abs(plane.x),Mathf.Abs(plane.y),Mathf.Abs(plane.z)),b.extents);
                if(!Finite(distance)||!Finite(radius)||normal.sqrMagnitude<=0)return "unavailable";
                if(distance+radius<0)return "outside";
                if(distance-radius<0)intersects=true;
            }
            return intersects?"intersect":"inside";
        }
        Entry CensusEntry(MeshRenderer renderer)
        {
            var materials=renderer.sharedMaterials;
            var e=new Entry{renderer=renderer,gameObject=renderer.gameObject,transform=renderer.transform,
                filter=renderer.GetComponent<MeshFilter>(),pc=pc.Owned.Contains(renderer),proxy=pc.Proxies.Contains(renderer),
                loot=renderer.GetComponentInParent<LootItem>(true),interactive=renderer.GetComponentInParent<WorldInteractiveObject>(true),window=renderer.GetComponentInParent<WindowBreaker>(true),
                body=renderer.GetComponentInParent<Rigidbody>(true),animator=renderer.GetComponentInParent<Animator>(true),animation=renderer.GetComponentInParent<Animation>(true)};
            e.mesh=e.filter==null?null:e.filter.sharedMesh;
            e.sky=materials.Any(m=>m!=null&&m.shader!=null&&m.shader.name.StartsWith("Time of Day/",StringComparison.Ordinal));
            e.kind=(byte)(e.window!=null?2:materials.Any(m=>m!=null&&m.shader!=null&&m.shader.name.Contains("SpeedTree"))?1:materials.Length>0&&materials.All(Glass)?2:0);
            e.dynamic=e.loot!=null||e.interactive!=null||e.window!=null||e.body!=null||e.animator!=null||e.animation!=null;
            e.attachedToPlayer=renderer.GetComponentInParent<EFT.Player>(true)!=null;
            return e;
        }
        string CensusEligibility(Renderer renderer,Entry e,bool registered)
        {
            if(e==null)return "unsupported renderer type";
            var reasons=new List<string>();
            if(e.retired)reasons.Add("retired");
            if(!registered&&renderer.shadowCastingMode==ShadowCastingMode.ShadowsOnly)reasons.Add("preexisting ShadowsOnly");
            if(e.attachedToPlayer||renderer.GetComponentInParent<EFT.Player>(true)!=null)reasons.Add("player subtree");
            if(e.filter==null||e.mesh==null)reasons.Add("no mesh");
            var materials=renderer.sharedMaterials;
            if(materials.Length==0||materials.Any(m=>m==null||m.shader==null))reasons.Add("no material/shader");
            if(e.proxy)reasons.Add("PC proxy");
            if(e.sky)reasons.Add("sky shader");
            if(!renderer.gameObject.activeInHierarchy)reasons.Add("inactive");
            int layer=1<<renderer.gameObject.layer;
            if((mask&layer)==0)reasons.Add("excluded query layer");
            if((reservedLayerMask&layer)!=0)reasons.Add("reserved ambient layer");
            if(!CoverageEligible(e))
            {
                if(e.loot==null&&e.interactive==null&&e.window==null&&(e.body!=null||e.animator!=null||e.animation!=null))reasons.Add("ineligible physics/animation driver");
                if(e.kind==2&&nativeGlassActive)reasons.Add("native glass active");
                if(e.window!=null&&(!host.CullWindows.Value||e.window.IsDamaged||e.window.BrakeByDefault||e.window.Renderer!=e.renderer))reasons.Add("window policy/native state");
                if(e.loot!=null&&(!host.CullLoot.Value||e.loot.IsPhysicsOn||e.loot.RigidBody!=null||e.loot.Platform!=null||e.loot.GetType().Name=="Corpse"))reasons.Add("loot policy/native state");
                if(e.dynamic&&e.loot==null&&e.window==null&&!host.CullMovables.Value)reasons.Add("movables policy");
            }
            if(host.Mode==TestMode.D&&e.kind==2&&!host.IncludePanes.Value)reasons.Add("panes excluded");
            if(reasons.Count==0&&!EligibleNow(e))reasons.Add("ineligible current coverage");
            if(!registered&&reasons.Count==0)
            {
                bool mapScene=renderer.gameObject.scene.path.Replace('\\','/').IndexOf("/Locations/",StringComparison.OrdinalIgnoreCase)>=0;
                if(!mapScene&&e.loot==null)reasons.Add("outside initial map-scene scan");
                else if(boxes!=null&&entries.Count>=boxes.Length&&freeDynamicEntries.Count==0)reasons.Add("unregistered; registry at capacity");
                else reasons.Add("unregistered; not yet discovered/owner-scanned");
            }
            return string.Join("; ",reasons);
        }
        string CensusPcRole(Renderer renderer,HashSet<Renderer> switcherChildren)
        {
            if(pc.Proxies.Contains(renderer))return "proxy";
            if(pc.ShadowLods.Contains(renderer))return "shadow LOD";
            if(switcherChildren.Contains(renderer))return "switcher child";
            if(pc.Owned.Contains(renderer))return "owned detail";
            if(renderer is MeshRenderer mesh&&siblingShadowProxies!=null&&siblingShadowProxies.ContainsKey(mesh))return "sibling shadow proxy";
            return "none";
        }
        // Diagnostic estimate of Unity's LODGroup selection for the retained query pose, using the
        // LODGroupGUI relative-height formula with global lodBias/maximumLODLevel. Cross-fade overlap,
        // per-frame bias changes by other code and LODGroups disabled by native owners are not modelled.
        Dictionary<Renderer,string> CensusLodStates(Slot query)
        {
            var states=new Dictionary<Renderer,string>();
            float m11=query.queryProjection.m11,tanHalf=m11>0?1f/m11:float.NaN,bias=QualitySettings.lodBias;
            int minimum=Math.Max(0,QualitySettings.maximumLODLevel);
            foreach(var group in Resources.FindObjectsOfTypeAll<LODGroup>())
            {
                if(!PcGeometryGate.SceneObject(group))continue;
                var lods=group.GetLODs();int active=-1;string fixedState=null;
                if(!group.enabled||!group.gameObject.activeInHierarchy)fixedState="lodgroup-disabled";
                else if(!Finite(tanHalf)||!(bias>0))fixedState="lod-unavailable";
                else
                {
                    var scale=group.transform.lossyScale;
                    float size=group.size*Mathf.Max(Mathf.Abs(scale.x),Mathf.Max(Mathf.Abs(scale.y),Mathf.Abs(scale.z)));
                    float distance=Vector3.Distance(query.position,group.transform.TransformPoint(group.localReferencePoint))/bias;
                    float height=distance>0?size*.5f/(distance*tanHalf):float.PositiveInfinity;
                    for(int i=0;i<lods.Length;i++)if(height>=lods[i].screenRelativeTransitionHeight){active=Math.Min(Math.Max(i,minimum),lods.Length-1);break;}
                }
                for(int i=0;i<lods.Length;i++)
                {
                    if(lods[i].renderers==null)continue;
                    foreach(var renderer in lods[i].renderers)
                    {
                        if(renderer==null)continue;
                        string state=fixedState??(i==active?"lod-active":active<0?"lod-culled":"lod-inactive");
                        // A renderer shared by several levels/groups draws if any membership selects it.
                        if(!states.TryGetValue(renderer,out string prior)||state=="lod-active"||state=="lodgroup-disabled"&&prior!="lod-active")states[renderer]=state;
                    }
                }
            }
            return states;
        }
        internal string ExportCullingCensus()
        {
            if(disposed||invalid)return "Culling census needs an active Hi-Z engine";
            // No future/in-flight query may stand in for the applied frozen pose.
            int token=Frozen?FrozenToken:admissionToken;
            Slot query=null;
            foreach(var slot in slots)if(slot!=null&&slot.token==token&&token>0){query=slot;break;}
            if(query==null)return "Culling census needs a consumed Hi-Z query; enable Hi-Z culling and let it evaluate first";
            try
            {
                string directory=Path.Combine(host.Directory,"captures","census-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff",CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
                Directory.CreateDirectory(directory);
                var switcherChildren=new HashSet<Renderer>();
                foreach(var group in pc.ShadowGroups)if(group.SwitcherChildren){switcherChildren.UnionWith(group.Details);switcherChildren.UnionWith(group.Shadows);}
                var counts=new SortedDictionary<string,int>(StringComparer.Ordinal);
                var drawCounts=new SortedDictionary<string,long[]>(StringComparer.Ordinal);
                var planes=CensusPlanes(query.censusQueryVP);
                var lodStates=CensusLodStates(query);
                int total=0,rawAvailable=0;long estimatedDraws=0;
                using(var writer=new StreamWriter(Path.Combine(directory,"renderers.csv"),false,Encoding.UTF8))
                {
                    writer.WriteLine("renderer_id,scene,path,type,layer,layer_name,active_self,active_in_hierarchy,enabled,force_rendering_off,shadow_casting_mode,is_visible,center_x,center_y,center_z,extent_x,extent_y,extent_z,unpadded_diameter_m,distance_to_query_camera_m,in_query_frustum,pc_role,entry_index,kind,dynamic,unregistered_or_ineligible_reason,raw,state,reason,desired,waiting,admitted,pending,owned,applied_shadow,tiny_hole_held,drawn_colour_state,casts_shadow_state,category,material_slots,static_batched,lod_state,live_particles,estimated_query_colour_draws");
                    foreach(var renderer in Resources.FindObjectsOfTypeAll<Renderer>())
                    {
                        if(!PcGeometryGate.SceneObject(renderer))continue;
                        var meshRenderer=renderer as MeshRenderer;
                        int index=-1;
                        if(meshRenderer!=null&&rendererIndex.TryGetValue(meshRenderer,out int found))index=found;
                        var e=index>=0?entries[index]:meshRenderer==null?null:CensusEntry(meshRenderer);
                        bool registered=index>=0;
                        var b=renderer.bounds;
                        // Re-evaluate native membership/material predicates without
                        // altering the registered entry or its cached ownership flags.
                        var assessed=registered?CensusEntry(meshRenderer):e;
                        if(registered)assessed.dynamic|=e.dynamic; // Late slots remain incarnation-guarded.
                        string frustum=CensusFrustum(planes,b),role=CensusPcRole(renderer,switcherChildren),eligibility=CensusEligibility(renderer,assessed,registered);
                        int raw=-1;
                        bool sameVersion=registered&&!e.retired&&index<query.censusBoxCount&&(query.coverageRecorded?!query.invalidatedEntries.Contains(index):!e.dynamic||query.entryVersions!=null&&index<query.entryVersions.Length&&query.entryVersions[index]==e.version);
                        if(sameVersion&&query.data!=null&&TryPacketRaw(query,index,out int packetRaw))raw=packetRaw;
                        int state=raw<0?-1:raw&3,reason=raw<0?-1:raw>>2;
                        if(raw>=0)rawAvailable++;
                        bool active=renderer.gameObject.activeInHierarchy&&renderer.enabled&&!renderer.forceRenderingOff;
                        bool colour=active&&renderer.shadowCastingMode!=ShadowCastingMode.ShadowsOnly;
                        bool shadow=active&&renderer.shadowCastingMode!=ShadowCastingMode.Off;
                        string category=role=="sibling shadow proxy"?"sibling shadow proxy "+(renderer.forceRenderingOff?"suppressed":"drawn"):role=="proxy"?"PC proxy":role=="shadow LOD"&&shadow?"PC shadow LOD drawn":!registered?"unregistered-by-reason("+eligibility+")":e.owned&&renderer.shadowCastingMode==ShadowCastingMode.ShadowsOnly?"registered-shadows-only":!colour?"registered-suppressed-colour-off":e.waiting||e.pending?"waiting/pending":"registered-visible-by-reason("+state+","+reason+")";
                        string key=string.Join(",",Csv(frustum),Csv(category),colour?1:0,shadow?1:0);
                        counts.TryGetValue(key,out int count);counts[key]=count+1;total++;
                        int materialSlots=renderer.sharedMaterials.Length;
                        if(!lodStates.TryGetValue(renderer,out string lod))lod="no-lodgroup";
                        // Particle renderers submit nothing without live particles; -1 = not a particle renderer.
                        var particles=renderer is ParticleSystemRenderer?renderer.GetComponent<ParticleSystem>():null;
                        int liveParticles=particles!=null?particles.particleCount:-1;
                        int draws=colour&&frustum!="outside"&&lod!="lod-inactive"&&lod!="lod-culled"&&liveParticles!=0?materialSlots:0;
                        if(draws>0)
                        {
                            estimatedDraws+=draws;
                            string drawKey=string.Join(",",Csv(category),Csv(renderer.GetType().Name),Csv(lod),renderer.isPartOfStaticBatch?1:0);
                            if(!drawCounts.TryGetValue(drawKey,out var sums))drawCounts[drawKey]=sums=new long[2];
                            sums[0]++;sums[1]+=draws;
                        }
                        writer.WriteLine(string.Join(",",renderer.GetInstanceID(),Csv(renderer.gameObject.scene.path.Length>0?renderer.gameObject.scene.path:renderer.gameObject.scene.name),Csv(CensusHierarchyPath(renderer.transform)),Csv(renderer.GetType().FullName),renderer.gameObject.layer,Csv(LayerMask.LayerToName(renderer.gameObject.layer)),renderer.gameObject.activeSelf?1:0,renderer.gameObject.activeInHierarchy?1:0,renderer.enabled?1:0,renderer.forceRenderingOff?1:0,Csv(renderer.shadowCastingMode.ToString()),renderer.isVisible?1:0,F(b.center.x),F(b.center.y),F(b.center.z),F(b.extents.x),F(b.extents.y),F(b.extents.z),F(b.extents.magnitude*2),F(Vector3.Distance(query.position,b.center)),Csv(frustum),Csv(role),index,e==null?-1:e.kind,e==null?-1:e.dynamic?1:0,Csv(eligibility),raw,state,reason,registered?(e.desired?1:0):-1,registered?(e.waiting?1:0):-1,registered?(e.admitted?1:0):-1,registered?(e.pending?1:0):-1,registered?(e.owned?1:0):-1,Csv(registered?e.appliedShadow.ToString():"unavailable"),registered&&deltaCache!=null?(deltaCache.CensusTinyHoleHeld(index)?1:0):-1,colour?1:0,shadow?1:0,Csv(category),materialSlots,renderer.isPartOfStaticBatch?1:0,Csv(lod),liveParticles,draws));
                    }
                }
                var summary=new StringBuilder("CULLING CENSUS: renderer-state evidence, NOT GPU draw counts. No renderer state is modified.\n");
                summary.AppendLine("Policy="+CensusPolicy());
                summary.AppendLine("Captured bounds policy: scale="+F(boxScale)+" generalPadding="+F(boxPadding)+" staticMeshPadding="+F(staticBoxPadding));
                summary.AppendLine("Mode="+host.Mode+" frozen="+Frozen+" queryToken="+query.token+" queryFrame="+query.frame+" queryAgeFrames="+(Time.frameCount-query.frame)+" captureFrame="+Time.frameCount+" renderers="+total);
                summary.AppendLine("RawClassificationAvailable="+rawAvailable+"; raw values require matching source version and packet coverage. Staged N>1 packets cover one interleaved slice; other raw states are unavailable (-1), not visible. Native renderer-state census remains complete; use EveryFrame for a full raw-query census.");
                summary.AppendLine("SiblingShadowGroups="+SiblingShadowGroups+" SiblingShadowProxies="+SiblingShadowProxies+" SiblingShadowSuppressed="+SiblingShadowSuppressed);
                summary.AppendLine("QueryPosition="+query.position.ToString("R",CultureInfo.InvariantCulture)+" QueryRotation="+query.rotation.ToString("R",CultureInfo.InvariantCulture));
                summary.AppendLine("QueryVP="+CensusMatrix(query.censusQueryVP));
                summary.AppendLine("Frustum uses CURRENT unpadded world AABBs against the retained query's exact D3D clip planes (x/y=-w..w, z=0..w). Outside is deliberately not newly hidden by Hi-Z; freecam visibility outside the frozen frustum is not an occlusion failure.");
                summary.AppendLine("Colour/shadow columns mean active + enabled + !forceRenderingOff + compatible shadow mode, not a draw submission. isVisible is Unity's last-camera visibility signal; materials, other cameras, distance/LOD and GPU state may further restrict actual drawing.");
                summary.AppendLine("raw/state/reason=-1 means no matching consumed lane (including dynamic version changes); state=raw&3, reason=raw>>2. Entry flags and renderer state are current; raw is from the query packet. tiny_hole_held is current memory, not a GPU reason. applied_shadow is meaningful only while owned=1. Diameter is twice the magnitude of the current UNPADDED world bounds extents; distance is camera-to-center.");
                summary.AppendLine("Categories are exclusive: PC proxy; drawn PC shadow LOD; sibling shadow proxy drawn/suppressed; unregistered by eligibility; registered owned ShadowsOnly; registered colour off; waiting/pending; registered visible by raw state/reason. All per-entry flags remain available in CSV. Unregistered capacity denotes observed capacity, not proof that discovery attempted this renderer.");
                summary.AppendLine("in_query_frustum,category,drawn_colour_state,casts_shadow_state,count");
                foreach(var count in counts)summary.AppendLine(count.Key+","+count.Value);
                summary.AppendLine("EstimatedQueryColourDraws="+estimatedDraws+": material slots of colour-drawn renderers not outside the query frustum and not deselected by the estimated LOD level. An upper-bound renderer-side ESTIMATE for comparison with captured G-buffer draw counts, not a draw count: static batching merges, multi-pass/forward materials, cross-fade, per-camera layer culling and non-Renderer draws (GPU instancing, command buffers, decals, terrain) are not modelled.");
                summary.AppendLine("category,renderer_type,lod_state,static_batched,renderers,estimated_query_colour_draws");
                foreach(var sums in drawCounts)summary.AppendLine(sums.Key+","+sums.Value[0]+","+sums.Value[1]);
                File.WriteAllText(Path.Combine(directory,"summary.txt"),summary.ToString());
                return "Saved culling census ("+total+" renderers; state evidence, not GPU draw counts): "+directory;
            }
            catch(Exception error){return "Culling census export failed: "+error.Message;}
        }
    }
}
