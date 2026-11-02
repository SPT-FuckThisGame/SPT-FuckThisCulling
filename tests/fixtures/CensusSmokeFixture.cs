// Editor bridge method body; common System/Collections/Reflection/Linq/Unity imports.
// Calls both real exporter entrypoints with synthetic D query/A camera state; no raid/render/dispatch/step.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var hostType=assembly.GetType("FuckThisCulling.Plugin",true);
var engineType=assembly.GetType("FuckThisCulling.VisibilityEngine",true);
var gateType=assembly.GetType("FuckThisCulling.PcGeometryGate",true);
var slotType=engineType.GetNestedType("Slot",BindingFlags.NonPublic);
var boxType=engineType.GetNestedType("Box",BindingFlags.NonPublic);
object Empty(Type type)=>System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
void Set(object target,string name,object value)=>target.GetType().GetField(name,flags).SetValue(target,value);
object Get(object target,string name)=>target.GetType().GetField(name,flags).GetValue(target);
object Call(object target,string name,params object[] args)=>target.GetType().GetMethod(name,flags).Invoke(target,args);
var configType=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("BepInEx.Configuration.ConfigEntry`1")).First(t=>t!=null);
object Config<T>(T value){var entry=Empty(configType.MakeGenericType(typeof(T)));Set(entry,"_typedValue",value);return entry;}
int checks=0;
void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Census smoke fixture: "+why);}
List<string[]> Csv(string text)
{
    var rows=new List<string[]>();var fields=new List<string>();var field=new System.Text.StringBuilder();bool quoted=false;
    for(int i=0;i<text.Length;i++)
    {
        char c=text[i];
        if(c=='"')
        {
            if(quoted&&i+1<text.Length&&text[i+1]=='"'){field.Append('"');i++;}
            else quoted=!quoted;
        }
        else if(!quoted&&(c==','||c=='\r'||c=='\n'))
        {
            fields.Add(field.ToString());field.Length=0;
            if(c!=',')
            {
                rows.Add(fields.ToArray());fields.Clear();
                if(c=='\r'&&i+1<text.Length&&text[i+1]=='\n')i++;
            }
        }
        else field.Append(c);
    }
    Check(!quoted,"CSV quoted records terminate");
    if(field.Length>0||fields.Count>0){fields.Add(field.ToString());rows.Add(fields.ToArray());}
    return rows;
}
string Cell(List<string[]> rows,string[] row,string column)
{
    int index=Array.IndexOf(rows[0],column);Check(index>=0,"CSV includes "+column);return row[index];
}
string[] RendererRow(List<string[]> rows,Renderer renderer)
{
    string id=renderer.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture);
    var matches=rows.Skip(1).Where(row=>row[0]==id).ToArray();
    Check(matches.Length==1,"fixture renderer ID present exactly once: "+id);return matches[0];
}
Dictionary<string,string> Metadata(string summary,string mode)
{
    var lines=summary.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
    var values=new Dictionary<string,string>(StringComparer.Ordinal);
    foreach(string key in new[]{"mode","query_interval","slice_index","slice_count","optic_merged","camera_position","camera_rotation","camera_fov","camera_pixels","config_sha256","pc_static_cells","instanced_groups","oriented_boxes","decal_entries"})
    {
        var matches=lines.Where(line=>line.StartsWith(key+"=",StringComparison.Ordinal)).ToArray();
        Check(matches.Length==1,"summary has one "+key+" metadata value");
        values.Add(key,matches[0].Substring(key.Length+1));Check(values[key].Length>0,"summary "+key+" is not empty");
    }
    Check(values["mode"]==mode,"summary identifies "+mode+" mode");
    Check(values["config_sha256"].Length==64&&values["config_sha256"].All(c=>Uri.IsHexDigit(c)),"summary config SHA-256 is hexadecimal");
    return values;
}
void ShaderSummary(string directory,List<string[]> rendererRows,string mode,Renderer renderer)
{
    string path=System.IO.Path.Combine(directory,"shader_summary.csv");
    Check(System.IO.File.Exists(path),"shader_summary.csv exists for "+mode);
    var rows=Csv(System.IO.File.ReadAllText(path));
    Check(rows.Count>1&&string.Join(",",rows[0])=="mode,shader_bucket,category,lod_state,static_batched,material_instancing,renderers,drawn_colour,estimated_query_colour_draws","complete shader summary header for "+mode);
    Check(rows.Skip(1).All(row=>row.Length==rows[0].Length&&row[0]==mode),"shader summary rows match width/mode for "+mode);
    var source=RendererRow(rendererRows,renderer);
    var bucket=rows.Skip(1).Where(row=>row[1]==Cell(rendererRows,source,"shader_bucket")&&row[2]==Cell(rendererRows,source,"category")&&row[3]==Cell(rendererRows,source,"lod_state")&&row[4]==Cell(rendererRows,source,"static_batched")&&row[5]==Cell(rendererRows,source,"material_instancing")).ToArray();
    Check(bucket.Length==1,"shader summary groups synthetic material/category/LOD exactly once for "+mode);
    Check(int.Parse(bucket[0][6],System.Globalization.CultureInfo.InvariantCulture)>=1&&int.Parse(bucket[0][7],System.Globalization.CultureInfo.InvariantCulture)>=1&&int.Parse(bucket[0][8],System.Globalization.CultureInfo.InvariantCulture)>=1,"shader summary counts synthetic drawn material for "+mode);
}
void MaterialLods(List<string[]> rows,MeshRenderer[] lodRenderers,LODGroup group,Material material,string mode)
{
    for(int i=0;i<lodRenderers.Length;i++)
    {
        var row=RendererRow(rows,lodRenderers[i]);
        Check(Cell(rows,row,"mode")==mode,"renderer mode is "+mode);
        Check(!string.IsNullOrEmpty(Cell(rows,row,"shader_bucket"))&&Cell(rows,row,"shader_bucket")!="-1","shader bucket is available for "+mode);
        Check(Cell(rows,row,"shaders").Contains(material.shader.name),"CSV reports synthetic material shader for "+mode);
        Check(Cell(rows,row,"material_instancing")=="1"&&Cell(rows,row,"render_queue_min")=="2451","CSV reports synthetic instancing flag/render queue for "+mode);
        Check(Cell(rows,row,"lod_group_id")==group.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture)&&Cell(rows,row,"lod_index")==i.ToString(System.Globalization.CultureInfo.InvariantCulture)&&Cell(rows,row,"lod_group_enabled")=="1","CSV reports real LOD group/index/enabled for "+mode);
    }
}
var objects=new List<GameObject>();var renderers=new List<MeshRenderer>();var siblingProxies=new List<MeshRenderer>();
string captureDirectory=null,aCaptureDirectory=null;bool exportAttempted=false,aExportAttempted=false;string exportResult=null;
Material instancedMaterial=null;
string captures=System.IO.Path.GetFullPath(System.IO.Path.Combine("@@OUT@@/census","captures"));
var priorDirectories=new HashSet<string>(System.IO.Directory.Exists(captures)?System.IO.Directory.GetDirectories(captures,"census-*"):new string[0],StringComparer.OrdinalIgnoreCase);
try
{
    var host=Empty(hostType);var gate=Activator.CreateInstance(gateType,true);var engine=Empty(engineType);
    Set(host,"<Directory>k__BackingField","@@OUT@@/census");
    Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode",true),"D"));
    // The census policy builder also reads the native jitter span and RequiredConfirmation.
    Set(host,"StableQueries",Config(8));Set(host,"CoverJitterCycle",Config(false));
    foreach(string name in new[]{"IncludePanes","CullLoot","CullMovables","CullWindows","KeepShadows"})Set(host,name,Config(true));
    Set(host,"PreservedShadowMinDiameter",Config(2f));
    Set(engine,"host",host);Set(engine,"pc",gate);Set(engine,"mask",-1);
    Call(engine,"CaptureShadowPolicy");
    foreach(string name in new[]{"entries","rendererIndex","freeDynamicEntries"})
    {
        var field=engineType.GetField(name,flags);field.SetValue(engine,Activator.CreateInstance(field.FieldType));
    }
    Set(engine,"boxScale",1.05f);Set(engine,"boxPadding",.75f);Set(engine,"staticBoxPadding",-1f);
    var cameraObject=new GameObject("HiZ census smoke disabled camera");objects.Add(cameraObject);
    var camera=cameraObject.AddComponent<Camera>();camera.enabled=false;camera.transform.position=new Vector3(30000,10000,-10);
    camera.nearClipPlane=.1f;camera.farClipPlane=100;Set(engine,"camera",camera);
    Set(host,"camera",camera);Set(host,"hiZSetting",Config(true));
    var hashMethod=engineType.GetMethod("CensusConfigSha256",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
    var policyMethod=engineType.GetMethod("CensusPolicy",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
    Check(hashMethod!=null&&policyMethod!=null,"shared static census hash/policy entrypoints exist");
    string dConfigHash=(string)hashMethod.Invoke(null,new object[]{host});
    string dFullPolicy=(string)policyMethod.Invoke(null,new object[]{host});
    Set(host,"hiZSetting",Config(false));
    Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode",true),"A"));
    Check((string)hashMethod.Invoke(null,new object[]{host})==dConfigHash,"configuration hash excludes A/D enable/mode state");
    Check((string)policyMethod.Invoke(null,new object[]{host})!=dFullPolicy,"full census policy retains enable-state provenance");
    Set(host,"StableQueries",Config(9));
    Check((string)hashMethod.Invoke(null,new object[]{host})!=dConfigHash,"configuration hash changes when rendering policy changes");
    Set(host,"StableQueries",Config(8));Set(host,"hiZSetting",Config(true));
    Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode",true),"D"));
    Check((string)hashMethod.Invoke(null,new object[]{host})==dConfigHash,"restoring settings restores the shared configuration hash");
    var entries=(System.Collections.IList)Get(engine,"entries");var index=(System.Collections.IDictionary)Get(engine,"rendererIndex");
    // Reuse a loaded map scene without saving, loading or modifying scene assets.
    // A plain Editor scene still exercises real group initialization via reflected membership.
    var mapScene=default(UnityEngine.SceneManagement.Scene);
    for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
        if(scene.IsValid()&&scene.isLoaded&&scene.path.Replace('\\','/').IndexOf("/Locations/",StringComparison.OrdinalIgnoreCase)>=0){mapScene=scene;break;}
    }
    bool collectedSiblings=mapScene.IsValid();
    var siblingParents=new GameObject[2];
    for(int i=0;i<siblingParents.Length;i++)
    {
        var parent=new GameObject("HiZ census smoke sibling "+(i==0?"drawn":"suppressed"));objects.Add(parent);siblingParents[i]=parent;
        if(collectedSiblings)UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(parent,mapScene);
    }
    for(int i=0;i<8;i++)
    {
        var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name="HiZ census smoke "+i;go.layer=31;
        go.transform.position=new Vector3(30000+i*2,10000,0);
        if(i<2)
        {
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go,siblingParents[i].scene);
            go.transform.SetParent(siblingParents[i].transform,true);
        }
        var renderer=go.GetComponent<MeshRenderer>();renderers.Add(renderer);
        renderer.enabled=(i&1)==0;renderer.forceRenderingOff=(i&2)!=0;
        renderer.shadowCastingMode=(UnityEngine.Rendering.ShadowCastingMode)(i%4);
        Check(go.scene.IsValid()&&go.scene.isLoaded,"fixture renderer belongs to a loaded Editor scene");
        // Seven registered entries plus one genuinely unregistered renderer exercise both export paths.
        if(i<7)
        {
            var entry=Call(engine,"CensusEntry",renderer);Set(entry,"parent",renderer.transform.parent);Set(entry,"rawBounds",renderer.bounds);
            Set(entry,"owned",i==1);index.Add(renderer,entries.Count);entries.Add(entry);
        }
    }
    for(int i=0;i<siblingParents.Length;i++)
    {
        var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name="HiZ census smoke standalone ShadowsOnly "+i;go.layer=31;
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go,siblingParents[i].scene);
        go.transform.SetParent(siblingParents[i].transform,true);go.transform.position=new Vector3(30000+i*2,10002,0);
        var renderer=go.GetComponent<MeshRenderer>();renderers.Add(renderer);siblingProxies.Add(renderer);
        renderer.enabled=true;renderer.forceRenderingOff=false;renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
        Check(!index.Contains(renderer)&&!((System.Collections.IEnumerable)Get(gate,"Owned")).Cast<Renderer>().Contains(renderer)
            &&!((System.Collections.IEnumerable)Get(gate,"Proxies")).Cast<Renderer>().Contains(renderer)
            &&!((System.Collections.IEnumerable)Get(gate,"ShadowLods")).Cast<Renderer>().Contains(renderer),"standalone sibling proxy has no registered entry or PC ownership");
        if(collectedSiblings)Call(engine,"CollectSiblingShadowProxy",renderer);
    }
    if(!collectedSiblings)
    {
        // No loaded /Locations/ scene: seed exactly the production collector's state shape.
        // This fallback does not claim to cover the collector's scene eligibility predicate.
        var field=engineType.GetField("siblingShadowProxies",flags);
        var membership=(System.Collections.IDictionary)Activator.CreateInstance(field.FieldType);
        var stateType=engineType.GetNestedType("ShadowLodState",BindingFlags.NonPublic);
        foreach(var renderer in siblingProxies)
        {
            var state=Activator.CreateInstance(stateType,true);Set(state,"renderer",renderer);Set(state,"sibling",true);
            membership.Add(renderer,state);
        }
        field.SetValue(engine,membership);
    }
    var siblingMembership=(System.Collections.IDictionary)Get(engine,"siblingShadowProxies");
    Check(siblingMembership!=null&&siblingMembership.Count==2,"exactly two sibling proxies recognized by "+(collectedSiblings?"runtime collector":"reflected membership fallback"));
    Call(engine,"InitializeShadowLods");
    Check((int)Get(engine,"SiblingShadowGroups")==2&&(int)Get(engine,"SiblingShadowProxies")==2&&(int)Get(engine,"SiblingShadowSuppressed")==1,"runtime initialization reports two sibling groups/proxies and one suppressed");
    for(int i=0;i<siblingProxies.Count;i++)
    {
        var renderer=siblingProxies[i];var state=siblingMembership[renderer];
        // The fixture's gate has no external enabled writer for these standalone proxies, so a suppressed sibling leaves the cull scene via enabled=false (forceRenderingOff untouched) and the state records ownership.
        Check(renderer.enabled==(i==0)&&!renderer.forceRenderingOff&&renderer.shadowCastingMode==UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly,"runtime sibling initialization produces actual drawn (enabled) / suppressed (enabled=false, no force-off) ShadowsOnly flags");
        Check((bool)Get(state,"sibling")&&(bool)Get(state,"suppressed")==(i==1)&&(bool)Get(state,"disabledByUs")==(i==1)&&(int)Get(state,"drawGroups")==(i==0?1:0),"production sibling state agrees with actual renderer flags");
    }
    // Unregistered two-level LODGroup ~10 m in front of the query: the near level (two material
    // slots, transition 0.9) cannot be selected at that distance, the far level (0.0001) must be.
    var lodRoot=new GameObject("HiZ census smoke LOD group");objects.Add(lodRoot);lodRoot.transform.position=new Vector3(30000,10000,0);
    var lodRenderers=new MeshRenderer[2];
    for(int i=0;i<2;i++)
    {
        var go=GameObject.CreatePrimitive(PrimitiveType.Cube);objects.Add(go);go.name="HiZ census smoke LOD"+i;go.layer=31;
        go.transform.SetParent(lodRoot.transform,false);lodRenderers[i]=go.GetComponent<MeshRenderer>();
    }
    Check(lodRenderers[0].sharedMaterial!=null&&lodRenderers[0].sharedMaterial.shader!=null,"primitive provides a real material/shader");
    instancedMaterial=new Material(lodRenderers[0].sharedMaterial){name="HiZ census smoke instanced material",enableInstancing=true,renderQueue=2451};
    lodRenderers[0].sharedMaterials=new[]{instancedMaterial,instancedMaterial};
    lodRenderers[1].sharedMaterial=instancedMaterial;
    var lodGroup=lodRoot.AddComponent<LODGroup>();
    lodGroup.SetLODs(new[]{new LOD(.9f,new Renderer[]{lodRenderers[0]}),new LOD(.0001f,new Renderer[]{lodRenderers[1]})});lodGroup.size=1;
    Check(QualitySettings.lodBias>0&&QualitySettings.lodBias<5&&QualitySettings.maximumLODLevel<=1,"Editor LOD quality settings keep the fixture's expected selection");
    var boxes=Array.CreateInstance(boxType,entries.Count+1);
    for(int i=0;i<entries.Count;i++)
    {
        var box=Activator.CreateInstance(boxType);
        Set(box,"center",renderers[i].bounds.center);Set(box,"extent",new Vector3(2,3,4));Set(box,"valid",1u);Set(box,"tag",37u|(i==0?1024u:0u));
        boxes.SetValue(box,i);
    }
    Set(engine,"boxes",boxes);
    // Synthetic geometry-selection flags exercise census provenance, not GPU projection.
    Set(engine,"orientedBounds",true);Set(entries[0],"orientedBox",true);
    var handoffOutcomes=(System.Collections.IDictionary)Get(gate,"handoffOutcomes");
    handoffOutcomes.Add(renderers[0],"claimed");
    Set(engine,"confirmationClock",5L);Set(entries[0],"waiting",true);Set(entries[0],"confirmationDeadline",12L);Set(entries[0],"censusProofStartFrame",Time.frameCount);
    Set(engine,"queryInterval",1);
    var query=Activator.CreateInstance(slotType,true);const int token=73;
    Set(query,"token",token);Set(query,"frame",Time.frameCount);Set(query,"position",camera.transform.position);Set(query,"rotation",camera.transform.rotation);
    Set(query,"queryProjection",camera.projectionMatrix);Set(query,"entryVersions",Enumerable.Repeat(1,entries.Count).ToArray());
    Set(query,"sliceCount",1);
    Set(query,"coverageRecorded",true);
    // Synthetic packed lanes, not GPU evidence. The actual matrix helper captures the real camera projection.
    var packet=new uint[4+(entries.Count+3)/4];packet[4]=0x03020100u;packet[5]=0x00030201u;Set(query,"data",packet);
    Call(engine,"CensusQueryMatrix",query,camera.worldToCameraMatrix);
    var slots=Array.CreateInstance(slotType,3);slots.SetValue(query,0);Set(engine,"slots",slots);Set(engine,"retained",query);
    Set(engine,"admissionToken",token);Set(engine,"<Frozen>k__BackingField",true);Set(engine,"<FrozenToken>k__BackingField",token);Set(engine,"<FrozenFrame>k__BackingField",Time.frameCount);
    // Snapshot every existing scene renderer as well as all ten fixture renderers.
    var before=Resources.FindObjectsOfTypeAll<Renderer>().Where(r=>r!=null&&r.gameObject.scene.IsValid()&&r.gameObject.scene.isLoaded)
        .Select(r=>new{Renderer=r,Enabled=r.enabled,Forced=r.forceRenderingOff,Shadow=r.shadowCastingMode}).ToArray();
    exportAttempted=true;exportResult=(string)Call(engine,"ExportCullingCensus");
    foreach(var state in before)
    {
        Check(state.Renderer!=null,"export does not destroy renderers");
        Check(state.Renderer.enabled==state.Enabled&&state.Renderer.forceRenderingOff==state.Forced&&state.Renderer.shadowCastingMode==state.Shadow,"export preserves enabled/forceRenderingOff/shadowCastingMode for renderer "+state.Renderer.GetInstanceID());
    }
    Check(exportResult!=null&&exportResult.StartsWith("Saved culling census (",StringComparison.Ordinal),"actual export succeeded: "+exportResult);
    int separator=exportResult.IndexOf("): ",StringComparison.Ordinal);Check(separator>=0,"export reports its output directory");
    captureDirectory=System.IO.Path.GetFullPath(exportResult.Substring(separator+3));
    Check(string.Equals(System.IO.Path.GetDirectoryName(captureDirectory),captures,StringComparison.OrdinalIgnoreCase)&&!priorDirectories.Contains(captureDirectory),"output is a newly produced census capture only");
    Check(System.IO.Directory.Exists(captureDirectory),"capture directory exists");
    string csvPath=System.IO.Path.Combine(captureDirectory,"renderers.csv"),summaryPath=System.IO.Path.Combine(captureDirectory,"summary.txt");
    Check(System.IO.File.Exists(csvPath),"renderers.csv exists");Check(System.IO.File.Exists(summaryPath),"summary.txt exists");
    var rows=Csv(System.IO.File.ReadAllText(csvPath));
    const string header="renderer_id,scene,path,type,layer,layer_name,active_self,active_in_hierarchy,enabled,force_rendering_off,shadow_casting_mode,is_visible,center_x,center_y,center_z,extent_x,extent_y,extent_z,unpadded_diameter_m,distance_to_query_camera_m,in_query_frustum,pc_role,entry_index,kind,dynamic,unregistered_or_ineligible_reason,raw,state,reason,desired,waiting,admitted,pending,owned,applied_shadow,tiny_hole_held,drawn_colour_state,casts_shadow_state,category,material_slots,static_batched,lod_state,live_particles,estimated_query_colour_draws,mode,shader_bucket,shaders,material_instancing,render_queue_min,lod_group_id,lod_index,lod_group_enabled,pc_cell_visible,padded_extent_x,padded_extent_y,padded_extent_z,padded_diameter_m,box_valid,box_tag,handoff_seed,proof_remaining_snapshots,proof_age_frames,oriented_box,decal,lod_member_block,lod_group_block";
    Check(rows.Count>0&&string.Join(",",rows[0])==header,"complete CSV header present");
    Check(rows.Count-1>=renderers.Count,"data row count covers fixture renderer count");
    Check(rows.Skip(1).All(row=>row.Length==rows[0].Length),"all CSV data records match header width");
    foreach(var renderer in renderers)
    {
        string id=renderer.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var matches=rows.Skip(1).Where(row=>row[0]==id).ToArray();Check(matches.Length==1,"fixture renderer ID present exactly once: "+id);
        var row=matches[0];
        Check(row[8]==(renderer.enabled?"1":"0")&&row[9]==(renderer.forceRenderingOff?"1":"0")&&row[10]==renderer.shadowCastingMode.ToString(),"CSV records actual fixture renderer flags: "+id);
        int sibling=siblingProxies.IndexOf(renderer);
        if(sibling>=0)
        {
            Check(row[21]=="sibling shadow proxy","exact sibling CSV role: "+id);
            Check(row[38]=="sibling shadow proxy "+(sibling==0?"drawn":"suppressed"),"exact drawn/suppressed sibling CSV category: "+id);
            Check(row[8]==(sibling==0?"1":"0")&&row[9]=="0"&&row[10]=="ShadowsOnly"&&row[36]=="0"&&row[37]==(sibling==0?"1":"0"),"sibling CSV preserves real flags (suppressed = enabled=false, no force-off) and colour/shadow evidence: "+id);
            Check(row[22]=="-1"&&row[26]=="-1"&&row[27]=="-1"&&row[28]=="-1"&&row[33]=="-1","standalone sibling CSV has no registered entry, query lane or owned flag: "+id);
        }
    }
    {
        var near=rows.Skip(1).Single(row=>row[0]==lodRenderers[0].GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture));
        var far=rows.Skip(1).Single(row=>row[0]==lodRenderers[1].GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture));
        Check(near[20]!="outside"&&near[36]=="1"&&near[39]=="2"&&near[41]=="lod-inactive"&&near[42]=="-1"&&near[43]=="0","deselected LOD level contributes no estimated draws despite colour state: "+string.Join(",",near.Skip(39)));
        Check(far[20]!="outside"&&far[36]=="1"&&far[39]=="1"&&far[41]=="lod-active"&&far[42]=="-1"&&far[43]=="1","selected LOD level contributes its material slots: "+string.Join(",",far.Skip(39)));
    }
    MaterialLods(rows,lodRenderers,lodGroup,instancedMaterial,"D");
    ShaderSummary(captureDirectory,rows,"D",lodRenderers[1]);
    foreach(var row in rows.Skip(1))Check(Cell(rows,row,"mode")=="D","every D census row identifies D mode");
    for(int i=0;i<entries.Count;i++)
    {
        var row=RendererRow(rows,renderers[i]);
        Check(Cell(rows,row,"padded_extent_x")=="2"&&Cell(rows,row,"padded_extent_y")=="3"&&Cell(rows,row,"padded_extent_z")=="4","D census uses cached engine box extents, not recalculated renderer bounds");
        float diameter=float.Parse(Cell(rows,row,"padded_diameter_m"),System.Globalization.CultureInfo.InvariantCulture);
        Check(Mathf.Abs(diameter-2*new Vector3(2,3,4).magnitude)<.001f,"D padded diameter agrees with synthetic engine box");
        Check(Cell(rows,row,"box_valid")=="1"&&Cell(rows,row,"box_tag")==((37u|(i==0?1024u:0u)).ToString(System.Globalization.CultureInfo.InvariantCulture)),"D census preserves engine box valid/tag");
        Check(Cell(rows,row,"decal")==(i==0?"1":"0"),"D census reports actual registered box decal tag");
        Check(Cell(rows,row,"oriented_box")==(i==0?"1":"0"),"D census reports cached oriented/AABB selection");
    }
    var seeded=RendererRow(rows,renderers[0]);
    Check(Cell(rows,seeded,"handoff_seed")=="claimed","D census reads recorded gate handoff outcome");
    Check(Cell(rows,seeded,"proof_remaining_snapshots")=="7"&&Cell(rows,seeded,"proof_age_frames")=="0","D census records remaining confirmation snapshots and proof age");
    var unregistered=RendererRow(rows,lodRenderers[1]);
    foreach(string column in new[]{"padded_extent_x","padded_extent_y","padded_extent_z","padded_diameter_m","box_valid","box_tag","proof_remaining_snapshots","proof_age_frames","decal"})
        Check(Cell(rows,unregistered,column)=="-1","D unregistered renderer has no engine "+column);
    Check(Cell(rows,unregistered,"oriented_box")=="0","D unregistered renderer has no oriented query box");
    string summary=System.IO.File.ReadAllText(summaryPath);
    Check(summary.Contains("CULLING CENSUS:")&&summary.Contains("frozen=True queryToken="+token),"summary identifies retained frozen query");
    Check(summary.Contains("NOT GPU draw counts"),"summary retains renderer-state evidence limitation");
    var dMetadata=Metadata(summary,"D");
    Check(dMetadata["query_interval"]=="1"&&dMetadata["slice_index"]=="0"&&dMetadata["slice_count"]=="1","D summary records retained query cadence/slice");
    Check(dMetadata["oriented_boxes"]=="enabled:1,oriented:1,fallback:"+(entries.Count-1),"summary counts registered oriented/fallback boxes");
    Check(dMetadata["decal_entries"]=="1","summary counts tagged registered entries, not assessed material metadata");
    var summaryLines=summary.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
    Check(summaryLines.Count(line=>line=="SiblingShadowGroups=2 SiblingShadowProxies=2 SiblingShadowSuppressed=1")==1,"summary reports exact initialized sibling counters");
    Check(summary.Contains("sibling shadow proxy drawn/suppressed"),"summary documents sibling categories");
    int categoryHeader=Array.IndexOf(summaryLines,"in_query_frustum,category,drawn_colour_state,casts_shadow_state,count");
    Check(categoryHeader>=0,"summary includes category count table");
    Check(summaryLines.Contains("category,renderer_type,lod_state,static_batched,renderers,estimated_query_colour_draws"),"summary includes draw-estimate table");
    var categoryRows=Csv(string.Join("\n",summaryLines.Skip(categoryHeader+1)));
    var siblingCounts=categoryRows.Where(row=>row.Length==5&&row[1].StartsWith("sibling shadow proxy ",StringComparison.Ordinal)).ToArray();
    Check(siblingCounts.Length==2,"summary has exactly the two exclusive sibling category buckets");
    for(int i=0;i<siblingProxies.Count;i++)
    {
        string id=siblingProxies[i].GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var row=rows.Skip(1).Single(record=>record[0]==id);
        string category="sibling shadow proxy "+(i==0?"drawn":"suppressed");
        Check(siblingCounts.Count(bucket=>bucket[0]==row[20]&&bucket[1]==category&&bucket[2]=="0"&&bucket[3]==(i==0?"1":"0")&&bucket[4]=="1")==1,"summary counts exact sibling category/frustum/colour/shadow bucket: "+id);
    }
    // No engine is passed to A. A deliberately receives a jittered projection that excludes these
    // objects while its nonjittered projection matches D's retained query.
    Set(host,"<Mode>k__BackingField",Enum.Parse(assembly.GetType("FuckThisCulling.TestMode",true),"A"));
    var nonjittered=camera.projectionMatrix;var jittered=nonjittered;jittered.m02+=100;
    camera.projectionMatrix=jittered;camera.nonJitteredProjectionMatrix=nonjittered;
    Check(!GeometryUtility.TestPlanesAABB(GeometryUtility.CalculateFrustumPlanes(camera.projectionMatrix*camera.worldToCameraMatrix),lodRenderers[1].bounds),"synthetic jittered projection excludes LOD fixture");
    var staticExport=engineType.GetMethod("ExportCullingCensus",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic,null,new[]{hostType,gateType,typeof(Camera)},null);
    Check(staticExport!=null,"static engine-free A exporter entrypoint exists");
    aExportAttempted=true;string aResult=(string)staticExport.Invoke(null,new object[]{host,gate,camera});
    Check(aResult!=null&&aResult.StartsWith("Saved culling census (",StringComparison.Ordinal),"actual static A export succeeded: "+aResult);
    int aSeparator=aResult.IndexOf("): ",StringComparison.Ordinal);Check(aSeparator>=0,"A export reports its output directory");
    aCaptureDirectory=System.IO.Path.GetFullPath(aResult.Substring(aSeparator+3));
    Check(string.Equals(System.IO.Path.GetDirectoryName(aCaptureDirectory),captures,StringComparison.OrdinalIgnoreCase)&&!priorDirectories.Contains(aCaptureDirectory)&&!string.Equals(aCaptureDirectory,captureDirectory,StringComparison.OrdinalIgnoreCase),"A produces its own new capture directory");
    var aRows=Csv(System.IO.File.ReadAllText(System.IO.Path.Combine(aCaptureDirectory,"renderers.csv")));
    Check(aRows.Count>1&&string.Join(",",aRows[0])==header,"A preserves complete appended renderer CSV header");
    Check(aRows.Skip(1).All(row=>row.Length==aRows[0].Length),"A records match header width");
    string[] engineColumns={"entry_index","kind","dynamic","raw","state","reason","desired","waiting","admitted","pending","owned","applied_shadow","tiny_hole_held","padded_extent_x","padded_extent_y","padded_extent_z","padded_diameter_m","box_valid","box_tag","proof_remaining_snapshots","proof_age_frames","oriented_box","decal"};
    foreach(var row in aRows.Skip(1))
    {
        Check(Cell(aRows,row,"mode")=="A","every A census row identifies A mode");
        foreach(string column in engineColumns)Check(Cell(aRows,row,column)=="-1","A engine-free "+column+" is unavailable for renderer "+row[0]);
    }
    foreach(var renderer in renderers.Concat(lodRenderers))
    {
        var row=RendererRow(aRows,renderer);
        Check(row[8]==(renderer.enabled?"1":"0")&&row[9]==(renderer.forceRenderingOff?"1":"0")&&row[10]==renderer.shadowCastingMode.ToString(),"A CSV records actual renderer flags");
        var dRow=RendererRow(rows,renderer);
        Check(row[20]==dRow[20],"A nonjittered camera frustum matches D retained query for fixture renderer");
    }
    Check(Cell(aRows,RendererRow(aRows,renderers[0]),"handoff_seed")=="claimed","A preserves recorded gate handoff history without an engine");
    MaterialLods(aRows,lodRenderers,lodGroup,instancedMaterial,"A");
    var aNear=RendererRow(aRows,lodRenderers[0]);var aFar=RendererRow(aRows,lodRenderers[1]);
    Check(aNear[41]=="lod-inactive"&&aNear[43]=="0"&&aFar[41]=="lod-active"&&aFar[43]=="1"&&aFar[20]!="outside","A nonjittered camera preserves LOD selection and material-slot draw estimate");
    ShaderSummary(aCaptureDirectory,aRows,"A",lodRenderers[1]);
    string aSummary=System.IO.File.ReadAllText(System.IO.Path.Combine(aCaptureDirectory,"summary.txt"));
    var aMetadata=Metadata(aSummary,"A");
    Check(aMetadata["decal_entries"]=="-1","A summary reports unavailable tagged-entry count without an engine");
    Check(aMetadata["config_sha256"]==dMetadata["config_sha256"],"A/D config provenance shares the same configuration digest");
    Check(aSummary.Contains("NOT GPU draw counts"),"A summary retains renderer-state evidence limitation");
    foreach(var state in before)
        Check(state.Renderer!=null&&state.Renderer.enabled==state.Enabled&&state.Renderer.forceRenderingOff==state.Forced&&state.Renderer.shadowCastingMode==state.Shadow,"A export preserves all preexisting renderer flags");
    return "CENSUS_SMOKE_PASS checks="+checks+" fixtureRenderers="+renderers.Count+" dataRowsD="+(rows.Count-1)+" dataRowsA="+(aRows.Count-1)+" unchangedSceneRenderers="+before.Length+"; actual instance D/static engine-free A exporters, complete CSV contract, shader/material/LOD metadata and summaries, D cached boxes/seed/proof, A unavailable engine fields/nonjittered frustum/gate seed, sibling roles/categories/counters verified; sibling setup="+(collectedSiblings?"runtime collector + InitializeShadowLods":"production-shaped reflected membership + InitializeShadowLods (collector scene eligibility NOT exercised)")+"; synthetic retained-query/packed lanes only, no GPU/raid correctness or performance claim; both captures/material/objects removed in finally; Editor remains paused.";
}
finally
{
    try
    {
        // An exporter failure can return only an error string after creating its directory.
        // This synchronous paused call is the only producer; never delete a preexisting capture.
        if((exportAttempted||aExportAttempted)&&System.IO.Directory.Exists(captures))
        {
            var produced=System.IO.Directory.GetDirectories(captures,"census-*").Where(path=>!priorDirectories.Contains(path)).ToArray();
            if(produced.Length<=(aExportAttempted?2:1))
            {
                if(captureDirectory==null)captureDirectory=produced.FirstOrDefault();
                if(aExportAttempted&&aCaptureDirectory==null)aCaptureDirectory=produced.FirstOrDefault(path=>!string.Equals(path,captureDirectory,StringComparison.OrdinalIgnoreCase));
            }
        }
        try
        {
            if(captureDirectory!=null&&!priorDirectories.Contains(captureDirectory)&&string.Equals(System.IO.Path.GetDirectoryName(captureDirectory),captures,StringComparison.OrdinalIgnoreCase)&&System.IO.Directory.Exists(captureDirectory))System.IO.Directory.Delete(captureDirectory,true);
        }
        finally
        {
            if(aCaptureDirectory!=null&&!priorDirectories.Contains(aCaptureDirectory)&&string.Equals(System.IO.Path.GetDirectoryName(aCaptureDirectory),captures,StringComparison.OrdinalIgnoreCase)&&System.IO.Directory.Exists(aCaptureDirectory))System.IO.Directory.Delete(aCaptureDirectory,true);
        }
    }
    finally
    {
        try{foreach(var obj in objects)if(obj!=null)Object.DestroyImmediate(obj);}
        finally
        {
            try{if(instancedMaterial!=null)Object.DestroyImmediate(instancedMaterial);}
            finally{EditorApplication.isPaused=true;}
        }
    }
}
