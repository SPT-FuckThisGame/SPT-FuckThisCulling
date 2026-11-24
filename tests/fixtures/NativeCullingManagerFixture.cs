// Editor bridge method body; isolated native managers, no cameras, scene stepping or GPU work.
// Record native Update independently, then replay identical mutations through native and mirrored Step.
if(EditorApplication.isPlaying||!EditorApplication.isPaused)throw new Exception("Native CullingManager fixture requires already-paused Edit mode.");
if(CullingManager.Instance!=null)throw new Exception("Native CullingManager fixture refuses an existing native manager.");
const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
const BindingFlags statics=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
var runtime=assembly.GetType("FuckThisCulling.Native.NativeCullingManager",true);
FieldInfo Field(Type type,string name,BindingFlags binding)=>type.GetField(name,binding)??throw new Exception("Missing native culling fixture field: "+type.FullName+"."+name);
MethodInfo Method(string name,params Type[] parameters)=>runtime.GetMethod(name,statics,null,parameters,null)??throw new Exception("Missing native culling contract: "+name);
object Value(string name)
{
    var field=runtime.GetField(name,statics);if(field!=null)return field.GetValue(null);
    var property=runtime.GetProperty(name,statics);if(property!=null)return property.GetValue(null,null);
    throw new Exception("Missing native culling contract value: "+name);
}
object Invoke(MethodInfo method,params object[] arguments)
{
    try{return method.Invoke(null,arguments);}
    catch(TargetInvocationException e){throw new Exception("Native culling "+method.Name+" failed",e.InnerException??e);}
}
var step=Method("Step",typeof(CullingManager),typeof(bool),typeof(bool),typeof(bool));
var configure=Method("Configure",typeof(bool),typeof(bool),typeof(bool),typeof(bool));
var install=Method("Install");var uninstall=Method("Uninstall");
var relinquish=Method("Relinquish",typeof(string));
var dataField=Field(typeof(CullingManager),"_objectsData",flags);var activeField=Field(typeof(CullingManager),"_activeSpheresIndices",flags);
var camerasField=Field(typeof(CullingManager),"_cameras",flags);var jobsField=Field(typeof(CullingManager),"_cullingJobs",flags);
var early=(System.Collections.IList)Field(typeof(CullingManager),"_earlyObjects",statics).GetValue(null);
if(early.Count!=0||CullingManager.CullingJob.JobParameters.Count!=0)throw new Exception("Native CullingManager fixture refuses pending early objects or camera jobs.");
var basicCurrent=Field(typeof(CullingLightObject),"_currentUpdateIndex",flags);var basicPhase=Field(typeof(CullingLightObject),"_updateIndex",flags);
var advancedCurrent=Field(typeof(CullingAdvancedLightObject),"_currentUpdateIndex",flags);var advancedPhase=Field(typeof(CullingAdvancedLightObject),"_updateIndex",flags);
var advancedMultiplier=Field(typeof(CullingAdvancedLightObject),"_intensityMultiplier",flags);
var basicGlobal=Field(typeof(CullingLightObject),"_currentGlobalUpdateIndex",statics);var advancedGlobal=Field(typeof(CullingAdvancedLightObject),"_currentGlobalUpdateIndex",statics);
int originalBasicGlobal=(int)basicGlobal.GetValue(null),originalAdvancedGlobal=(int)advancedGlobal.GetValue(null);
const int frames=80,capacity=12;
var oracle=new Dictionary<string,object>[frames][];
var objects=new List<GameObject>();var population=new CullingObject[capacity];var followerEvents=new int[capacity];
GameObject managerObject=null;CullingManager manager=null;
CullingManager.CullingObjectData[] data=null;List<int> active=null;
int checks=0;
void Check(bool condition,string why){checks++;if(!condition)throw new Exception("Native CullingManager fixture: "+why);}
void Supported(){Check(Value("Unsupported")==null,"supported native mirror layout: "+Value("Unsupported"));}
void NoCameras()
{
    Check(((System.Collections.IDictionary)camerasField.GetValue(manager)).Count==0,"manager has no registered cameras");
    Check(CullingManager.CullingJob.JobParameters.Count==0,"no camera job parameters");
    Check(((System.Collections.IList)jobsField.GetValue(manager)).Count==0,"no scheduled jobs");
}
CullingObject Add(int mode,int i,int family)
{
    var go=new GameObject("HiZ native culling fixture "+mode+"/"+i);objects.Add(go);go.SetActive(false);
    go.transform.position=new Vector3(i,1,2);
    if(family==1||family==2){var lamp=go.AddComponent<Light>();lamp.enabled=false;lamp.intensity=.75f;lamp.range=8;lamp.shadows=LightShadows.Soft;}
    if(family==3){go.AddComponent<MeshFilter>();go.AddComponent<MeshRenderer>();var area=go.AddComponent<AreaLight>();area.enabled=false;area.m_Intensity=.75f;}
    CullingObject c;
    if(family==0)c=go.AddComponent<CullingObject>();
    else if(family==1)c=go.AddComponent<CullingLightObject>();
    else if(family==2)c=go.AddComponent<CullingLightObjectInverse>();
    else if(family==3)c=go.AddComponent<CullingAdvancedLightObject>();
    else c=go.AddComponent<FollowerCullingObject>();
    c.enabled=false;c._transform=go.transform;c._componentsToTurnOff=new List<Component>();c._gameObjectsToTurnOff=new List<GameObject>();
    c.CullByDistanceOnly=false;c.CullDistance=20;c.Radius=1+i*.1f;
    if(c is FollowerCullingObject follower){int slot=i;follower.Init(()=>go.transform);follower.OnVisibilityChanged+=value=>followerEvents[slot]++;}
    if(c is CullingLightObject basic)
    {
        basic._light=go.GetComponent<Light>();basic._fadeStartDistance=10;basic._fadeEndDistance=20;basic._maxLightIntensity=.75f;
        basic._shadowsFadeStartDistance=5;basic._shadowsFadeEndDistance=15;
    }
    if(c is CullingAdvancedLightObject advanced)
    {
        advanced._light=go.GetComponent<AreaLight>();advanced._fadeStartDistance=10;advanced._fadeEndDistance=20;
        advanced._maxLightIntensity=.75f;advanced._isControlledByLampController=true;
    }
    // Run Awake before seeding counters and registering: the live Register hook must see final state.
    // Disabled components cannot acquire an automatic Editor Start, even after activation.
    go.SetActive(true);Check(!c.enabled,"fixture component remains disabled against automatic Start");
    if(c is CullingLightObject b){basicPhase.SetValue(c,(i*7+3)%20);basicCurrent.SetValue(c,(i*11+18)%20);b.IntensityMultiplier=.4f;b.UpdateIntensity();}
    if(c is CullingAdvancedLightObject a){advancedPhase.SetValue(c,(i*7+3)%20);advancedCurrent.SetValue(c,(i*11+18)%20);a.IntensityMultiplier=.4f;a.UpdateIntensity();}
    c.Start();population[i]=c;
    Check(c.Index>=0&&c.Index<data.Length&&ReferenceEquals(data[c.Index].CullingObject,c),"isolated native registration "+mode+"/"+i);
    return c;
}
void Prepare(int mode,int frame)
{
    if(frame==20)Add(mode,10,1);
    if(frame==44)
    {
        var removed=population[2];int slot=removed.Index;
        Object.DestroyImmediate(removed.gameObject);population[2]=null;
        Check(!active.Contains(slot)&&ReferenceEquals(data[slot].CullingObject,null),"destroy unregisters and clears its native slot");
        if(mode!=0)Check(Equals(oracle[frame-1][2]["current"],basicCurrent.GetValue(removed)),"unregister flushes virtual light counter before destruction");
    }
    if(frame==48)Add(mode,11,4);
    for(int i=0;i<population.Length;i++)
    {
        var c=population[i];if(c==null)continue;
        // These are external native API calls, not writes to the mirror or private mirror arrays.
        bool eligible=i<5||(frame/13+i)%3==0;c.SetAutocullVisibility(eligible);
        if(frame%11==3&&(c is CullingLightObject||c is CullingAdvancedLightObject))manager.UpdateCullingSettings(c,c.Index);
        bool visible=eligible&&(frame/5+i)%3!=0;
        float distance=(frame/7+i)%3==0?2f:((frame/7+i)%3==1?14f:90f);
        c.SqrCameraDistance=distance*distance;c.transform.position=new Vector3(i+frame*.03125f,1+(frame%3)*.125f,2);c.transform.hasChanged=true;
        float multiplier=(frame/9+i)%3==0?0f:((frame/9+i)%3==1?.35f:.85f);
        if(c is CullingLightObject b)b.IntensityMultiplier=multiplier;
        if(c is CullingAdvancedLightObject a)a.IntensityMultiplier=multiplier;
        var entry=data[c.Index];entry.JobVisibilityFlag=visible;
        var visibility=entry.VisibilityData;visibility.InOpticFructum=true;visibility.InFpsFrustum=(frame+i)%2==0;
        visibility.CurrentCameraDistanceSqr=distance*distance;visibility.IsCulledByDistance=distance>20;
        visibility.IsAimingOn=(frame+i)%3==0;visibility.CullingByDistanceOnly=false;
        entry.VisibilityData=visibility;data[c.Index]=entry;
    }
    if(frame==25)manager.ForceEnable(true);
    if(frame==64)
    {
        // Bypass both writer hooks. Without validation the mirror thinks this unchanged job flag needs no call.
        var c=population[0];bool previous=c.IsVisible;c.IsVisible=!previous;
        var entry=data[c.Index];entry.JobVisibilityFlag=previous;data[c.Index]=entry;
    }
}
Dictionary<string,object> Snapshot(CullingObject c,int i)
{
    if(c==null)return null;
    var v=data[c.Index].VisibilityData;
    var s=new Dictionary<string,object>
    {
        {"visible",c.IsVisible},{"autocull",c.IsAutocullVisible},{"distance",c.SqrCameraDistance},
        {"position",c.SafeMultithreadedPosition},{"transform changed",c.transform.hasChanged},{"cull distance",c.CullDistance},
        {"optic",v.InOpticFructum},{"fps",v.InFpsFrustum},{"distance culled",v.IsCulledByDistance},
        {"camera distance",v.CurrentCameraDistanceSqr},{"aiming",v.IsAimingOn},{"distance only",v.CullingByDistanceOnly},
        {"follower callbacks",followerEvents[i]}
    };
    if(c is CullingLightObject b)
    {
        var lamp=b.GetLight();s.Add("current",basicCurrent.GetValue(c));s.Add("phase",basicPhase.GetValue(c));
        s.Add("multiplier",b.IntensityMultiplier);s.Add("current intensity",b.CurrentLightIntensity);s.Add("light policy",b.IsLightEnabled);
        s.Add("intensity",lamp.intensity);s.Add("light enabled",lamp.enabled);s.Add("shadow strength",lamp.shadowStrength);s.Add("shadows",lamp.shadows);
    }
    if(c is CullingAdvancedLightObject a)
    {
        s.Add("current",advancedCurrent.GetValue(c));s.Add("phase",advancedPhase.GetValue(c));s.Add("multiplier",advancedMultiplier.GetValue(c));
        s.Add("intensity",a._light.m_Intensity);s.Add("light enabled",a._light.enabled);
    }
    return s;
}
void Compare(int mode,int frame,bool counters)
{
    var snapshots=new Dictionary<string,object>[capacity];
    for(int i=0;i<capacity;i++)
    {
        var c=population[i];var actual=Snapshot(c,i);snapshots[i]=actual;
        if(c!=null)
        {
            Check(c.IsVisible==data[c.Index].JobVisibilityFlag,"job visibility applied mode="+mode+" frame="+frame+" slot="+i);
            Check(!data[c.Index].VisibilityData.InOpticFructum,"optic flag cleared mode="+mode+" frame="+frame+" slot="+i);
        }
        if(mode==0)continue;
        var expected=oracle[frame][i];string why="mode="+mode+" frame="+frame+" slot="+i;
        Check((expected==null)==(actual==null),why+" registration/destruction membership");if(expected==null)continue;
        foreach(var entry in expected)
        {
            if(entry.Key=="current"&&!counters)continue; // The real field deliberately lags the virtual mirror counter.
            Check(Equals(entry.Value,actual[entry.Key]),why+" "+entry.Key+" expected="+entry.Value+" actual="+actual[entry.Key]);
        }
    }
    if(mode==0)oracle[frame]=snapshots;
}
void Cleanup()
{
    Exception failure=null;
    try{Invoke(relinquish,"fixture cleanup");}catch(Exception e){failure=e;}
    try{Invoke(configure,false,false,false,false);}catch(Exception e){if(failure==null)failure=e;}
    // Native OnDestroy must see the full population even if a failed assertion interrupted a frame.
    if(active!=null){active.Clear();foreach(var c in population)if(c!=null)active.Add(c.Index);}
    for(int i=objects.Count-1;i>=0;i--)
    {
        try{if(objects[i]!=null)Object.DestroyImmediate(objects[i]);}catch(Exception e){if(failure==null)failure=e;}
    }
    try{if(manager!=null)manager.OnDisable();}catch(Exception e){if(failure==null)failure=e;}
    try{if(managerObject!=null)Object.DestroyImmediate(managerObject);}catch(Exception e){if(failure==null)failure=e;}
    objects.Clear();Array.Clear(population,0,population.Length);Array.Clear(followerEvents,0,followerEvents.Length);
    managerObject=null;manager=null;data=null;active=null;
    if(!ReferenceEquals(CullingManager.Instance,null))throw new Exception("Native CullingManager fixture leaked its manager singleton.");
    if(early.Count!=0||CullingManager.CullingJob.JobParameters.Count!=0)throw new Exception("Native CullingManager fixture leaked native registration or camera jobs.");
    if(failure!=null)throw new Exception("Native CullingManager fixture cleanup failed",failure);
}
try
{
    Invoke(configure,false,false,false,false);
    Invoke(install);
    Supported();
    for(int mode=0;mode<4;mode++)
    {
        try
        {
            // The mirror observers are patched only while the mirror setting is on; the mirrored modes need them for the "hooked external mutations" checks.
            Invoke(configure,false,false,mode>=2,false);
            // One manager/population at a time prevents inactive oracle counters being owned by a mirror.
            managerObject=new GameObject("HiZ native culling fixture manager "+mode);manager=managerObject.AddComponent<CullingManager>();
            Check(ReferenceEquals(CullingManager.Instance,manager),"Awake installs only the isolated manager");manager.enabled=false;
            data=(CullingManager.CullingObjectData[])dataField.GetValue(manager);active=(List<int>)activeField.GetValue(manager);
            Check(active.Count==0,"no foreign objects were registered into the isolated manager");NoCameras();
            for(int i=0;i<10;i++)Add(mode,i,i%5);
            long setCalls=0,lightCalls=0,slotFrames=0,lightSlotFrames=0;
            long initialMismatches=(long)Value("MirrorMismatchesTotal");
            for(int frame=0;frame<frames;frame++)
            {
                long mismatchesBefore=(long)Value("MirrorMismatchesTotal");Prepare(mode,frame);NoCameras();
                foreach(var c in population)if(c!=null){slotFrames++;if(c is CullingLightObject||c is CullingAdvancedLightObject)lightSlotFrames++;}
                long setsBefore=(long)Value("SetVisibilityCalls"),lightsBefore=(long)Value("LightCustomUpdateCalls");
                if(mode==0)manager.Update(); // Configure remains all-off: the installed prefix must pass native Update through.
                else Invoke(step,manager,mode>=2,mode>=2&&(mode==3||frame==64),mode>=2);
                Supported();NoCameras();
                if(mode>=2)
                {
                    Check((bool)Value("MirrorActive"),"mirror remains active frame="+frame);
                    // A closed measurement window resets counters; accumulate each observed window increment.
                    long setsAfter=(long)Value("SetVisibilityCalls"),lightsAfter=(long)Value("LightCustomUpdateCalls");
                    setCalls+=setsAfter>=setsBefore?setsAfter-setsBefore:setsAfter;
                    lightCalls+=lightsAfter>=lightsBefore?lightsAfter-lightsBefore:lightsAfter;
                    long mismatchesAfter=(long)Value("MirrorMismatchesTotal");
                    if(frame==64)Check(mismatchesAfter>mismatchesBefore,"validateAll detects the direct setter bypass");
                    else Check(mismatchesAfter==mismatchesBefore,"hooked external mutations need no validation repair frame="+frame);
                }
                bool flush=frame==31||frame==frames-1;
                if(flush)
                {
                    Invoke(relinquish,"fixture");Check(!(bool)Value("MirrorActive"),"Relinquish drops mirror state frame="+frame);
                }
                Compare(mode,frame,mode<2||flush);
            }
            if(mode>=2)
            {
                Check(setCalls>0&&setCalls<slotFrames/2,"mirror skips most SetVisibility calls: "+setCalls+" / "+slotFrames);
                Check(lightCalls>0&&lightCalls<lightSlotFrames/4,"mirror skips most light CustomUpdate calls: "+lightCalls+" / "+lightSlotFrames);
                Check((long)Value("MirrorMismatchesTotal")>initialMismatches,"mismatch total persists after Relinquish");
            }
            Supported();
        }
        finally{Cleanup();}
    }
    return "NATIVE_CULLING_MANAGER_PASS checks="+checks+"; 80 frames x four isolated mixed populations, native Update oracle vs native Step and both state-mirror validation modes; hooked external mutations, registration/destruction, follower callbacks, intensity/shadows, optic clearing, mid-run counter relinquish/rebuild, direct-setter detection and skipped-call assertions; no cameras/jobs/GPU or performance acceptance.";
}
finally
{
    try{Invoke(uninstall);}
    finally
    {
        basicGlobal.SetValue(null,originalBasicGlobal);advancedGlobal.SetValue(null,originalAdvancedGlobal);
        if(!ReferenceEquals(CullingManager.Instance,null))throw new Exception("Native CullingManager fixture leaked its manager singleton.");
        if(early.Count!=0||CullingManager.CullingJob.JobParameters.Count!=0)throw new Exception("Native CullingManager fixture leaked native registration or camera jobs.");
    }
}
