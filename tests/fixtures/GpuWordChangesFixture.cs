// Unity Editor snippet. Imports current source, never the possibly stale bundle.
// Only synthetic buffers are touched; primary agent coordinates execution.
EditorApplication.isPaused=true;
const string root="@@REPO@@";
const string key="FuckThisCulling.GpuWordChangesV2";
const string temporaryFolder="Assets/Editor/FuckThisCullingWordChangesFixture";
const string temporaryAsset=temporaryFolder+"/Visibility.compute";
if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("Inspect prior GPU word-change fixture before rerunning");
if(AssetDatabase.IsValidFolder(temporaryFolder))throw new Exception("Temporary fixture folder already exists; inspect before replacing");
if(!AssetDatabase.IsValidFolder("Assets/Editor"))throw new Exception("Expected existing Assets/Editor folder");
AssetDatabase.CreateFolder("Assets/Editor","FuckThisCullingWordChangesFixture");
System.IO.File.Copy("@@ASSETS@@/Visibility.compute",temporaryAsset);
AssetDatabase.ImportAsset(temporaryAsset,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
var shader=AssetDatabase.LoadAssetAtPath<ComputeShader>(temporaryAsset);
if(shader==null||!shader.HasKernel("MarkChangedWords")){AssetDatabase.DeleteAsset(temporaryFolder);throw new Exception("Current source has no compiled MarkChangedWords");}
int kernel=shader.FindKernel("MarkChangedWords");
var resources=new List<ComputeBuffer>();var failures=new List<string>();
var state=new Dictionary<string,object>{{"status","pending"},{"checks",0},{"errors",0},{"callbacks",0},{"expectedCallbacks",0}};
using(var hash=System.Security.Cryptography.SHA256.Create())state["computeSha256"]=BitConverter.ToString(hash.ComputeHash(System.IO.File.ReadAllBytes(temporaryAsset))).Replace("-","");
AppDomain.CurrentDomain.SetData(key,state);
int remaining=0;bool submitted=false;
void Check(bool okay,string label){state["checks"]=(int)state["checks"]+1;if(!okay){state["errors"]=(int)state["errors"]+1;failures.Add(label);}}
void Cleanup()
{
    foreach(var buffer in resources)buffer.Release();AssetDatabase.DeleteAsset(temporaryFolder);
    state["status"]=(int)state["errors"]==0?"PASS":"FAIL";
    System.IO.Directory.CreateDirectory("@@OUT@@");
    System.IO.File.WriteAllText("@@OUT@@/gpu-word-changes-fixture.txt","GPU_WORD_CHANGES_FIXTURE_"+state["status"]+" checks="+state["checks"]+" errors="+state["errors"]+" callbacks="+state["callbacks"]+" computeSha256="+state["computeSha256"]+"; synthetic source-import GPU checks only, no runtime/performance acceptance; resources retired.\n"+string.Join("\n",failures));
}
void Finish(){state["callbacks"]=(int)state["callbacks"]+1;if(--remaining==0&&submitted)Cleanup();}
var cb=new UnityEngine.Rendering.CommandBuffer{name="HiZ word-change synthetic fixture"};
int token=29000;
void Scenario(string name,uint[] initial,params uint[][] packets)
{
    int words=initial.Length,maskWords=(words+31)/32,offset=4+words;
    if(words==0)throw new Exception("Runtime capacity must reserve at least one packed word");
    var compact=new ComputeBuffer(offset+1+maskWords,4);var previous=new ComputeBuffer(words+1,4);resources.Add(compact);resources.Add(previous);
    uint priorToken=(uint)++token;var prior=new uint[words+1];prior[0]=priorToken;Array.Copy(initial,0,prior,1,words);previous.SetData(prior);
    foreach(var packet in packets)
    {
        if(packet.Length!=words)throw new Exception("Fixture packet length mismatch");
        uint source=(uint)++token,predecessor=priorToken;var raw=(uint[])packet.Clone();var expectedMasks=new uint[maskWords];
        for(int i=0;i<words;i++){bool dirty=((packet[i]^prior[1+i])&0x03030303u)!=0;for(int q=0;q<4;q++){uint a=(packet[i]>>(q*8))&255u,b=(prior[1+i]>>(q*8))&255u;dirty|=a!=b&&(a>>2==33u||b>>2==33u);}if(dirty)expectedMasks[i/32]|=1u<<(i%32);}
        var upload=new uint[offset+1+maskWords];upload[0]=17;upload[1]=23;upload[2]=0;upload[3]=source;Array.Copy(raw,0,upload,4,words);
        // Poison metadata to prove zero-change groups/tail bits are overwritten.
        for(int i=offset;i<upload.Length;i++)upload[i]=0xffffffffu;
        cb.SetBufferData(compact,upload);cb.SetComputeIntParam(shader,"PackedWordCount",words);cb.SetComputeIntParam(shader,"DirtyMaskOffset",offset);cb.SetComputeIntParam(shader,"SourceToken",(int)source);
        cb.SetComputeBufferParam(shader,kernel,"Compact",compact);cb.SetComputeBufferParam(shader,kernel,"PreviousVisibility",previous);
        cb.DispatchCompute(shader,kernel,Math.Max(1,maskWords),1,1);
        string label=name+" token="+source;remaining+=2;state["expectedCallbacks"]=(int)state["expectedCallbacks"]+2;
        cb.RequestAsyncReadback(compact,request=>
        {
            try{
                Check(!request.hasError,label+" compact readback");if(request.hasError)return;var data=request.GetData<uint>();
                Check(data.Length==upload.Length,label+" compact ABI");Check(data[0]==17&&data[1]==23&&data[2]==0&&data[3]==source,label+" header preserved");
                Check(data[offset]==predecessor,label+" exact predecessor token");
                for(int i=0;i<words;i++)Check(data[4+i]==raw[i],label+" raw word preserved "+i);
                for(int i=0;i<maskWords;i++)Check(data[offset+1+i]==expectedMasks[i],label+" exact mask/tail "+i);
            }catch(Exception error){Check(false,label+" compact exception "+error);}finally{Finish();}
        });
        cb.RequestAsyncReadback(previous,request=>
        {
            try{
                Check(!request.hasError,label+" previous readback");if(request.hasError)return;var data=request.GetData<uint>();Check(data.Length==words+1&&data[0]==source,label+" previous token");
                for(int i=0;i<words;i++)Check(data[1+i]==raw[i],label+" raw previous including reasons "+i);
            }catch(Exception error){Check(false,label+" previous exception "+error);}finally{Finish();}
        });
        priorToken=source;Array.Copy(raw,0,prior,1,words);
    }
}
// Each lane's state and all four states; reason-only changes are deliberately ignored.
Scenario("singleWord",new uint[]{0},new uint[]{0x01000000},new uint[]{0x01000302},new uint[]{0x01000302},new uint[]{0xfdfffefe},new uint[]{0});
foreach(int count in new[]{31,32,33,65})
{
    var raw=new uint[count];raw[0]=1;raw[count-1]=0x03030303;
    if(count>32)raw[32]=0x02000000;if(count>63)raw[63]=3;
    var reasons=(uint[])raw.Clone();for(int i=0;i<count;i++)reasons[i]|=0xfcfcfcfc;
    Scenario("boundary"+count,new uint[count],raw,reasons,new uint[count]);
}
// 33 allocated words, only two active query words (five renderer entries).
// Reserved words stay initialized zero; partial-word invalid lanes remain zero.
var partial=new uint[33];partial[0]=0x03020100;partial[1]=1;
Scenario("partialQueryAndReservedCapacity",new uint[33],partial,(uint[])partial.Clone(),new uint[33]);
Scenario("emptyQueryReservedCapacity",new uint[33],new uint[33]);
Scenario("tinyHoleReasonOnly",new uint[]{1},new uint[]{133},new uint[]{1},new uint[]{133},new uint[]{0},new uint[]{133});
// CPU predecessor model: dropped packet advances GPU baseline but not CPU state.
// An unchanged following packet emits mask=0 while CPU still needs state=1.
uint cpuToken=100,cpuState=0,gpuToken=101,gpuState=1,nextState=1;
uint dirty=((nextState^gpuState)&3u)!=0?1u:0u;bool useMask=gpuToken==cpuToken;
uint decoded=useMask&&dirty==0?cpuState:nextState;
Check(dirty==0&&!useMask&&decoded==1,"dropped-result token mismatch requires full fallback");
// Lost intermediate reversion: current GPU delta alone cannot repair CPU state.
cpuToken=100;cpuState=1;gpuToken=102;gpuState=0;nextState=0;dirty=((nextState^gpuState)&3u)!=0?1u:0u;
Check(dirty==0&&gpuToken!=cpuToken&&nextState!=cpuState,"dropped reversion requires full fallback");
bool CanUseMask(uint predecessor,uint decodedToken,bool currentGuard,bool previousGuard)=>predecessor==decodedToken&&!currentGuard&&!previousGuard;
Check(CanUseMask(101,101,false,false),"matching decoded predecessor allows sparse decode");
Check(!CanUseMask(101,101,true,false)&&!CanUseMask(101,101,false,true)&&!CanUseMask(101,100,false,false),"current/prior CPU guards and token mismatch reject sparse decoding");
try{Graphics.ExecuteCommandBuffer(cb);submitted=true;}finally{cb.Release();}
if(remaining==0)Cleanup();
return "Submitted GPU word-change fixture; "+state["expectedCallbacks"]+" callbacks pending. Source imported into isolated temporary Editor folder; no camera/game settings changed.";
