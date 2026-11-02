// CPU-only bridge method body. Reflects production schedules, formatting and
// injected cycle readers; no native probe, Unity clock, GPU, scene stepping or raid.
int checks=0;
string result;
try
{
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    Assembly.LoadFrom("@@SPT@@/BepInEx/core/BepInEx.dll");
    Assembly.LoadFrom("@@SPT@@/BepInEx/core/0Harmony.dll");
    var assembly=Assembly.Load(System.IO.File.ReadAllBytes("@@BIN@@/FuckThisCulling.dll"));
    var scheduleType=assembly.GetType("FuckThisCulling.Diagnostics.MatchedArmSchedule",true);
    var modeType=assembly.GetType("FuckThisCulling.TestMode",true);
    var modeA=Enum.Parse(modeType,"A");
    var modeD=Enum.Parse(modeType,"D");
    void Check(bool okay,string why){checks++;if(!okay)throw new Exception("Matched benchmark fixture: "+why);}
    var tickMethod=scheduleType.GetMethod("Tick",flags,null,new[]{typeof(double),typeof(bool),typeof(bool)},null);
    var warmupMethod=scheduleType.GetMethod("Warmup",flags,null,new[]{typeof(double)},null);
    var closeMethod=scheduleType.GetMethod("Close",flags,null,new[]{typeof(double)},null);
    var windowsField=scheduleType.GetField("Windows",flags);
    Check(tickMethod!=null&&warmupMethod!=null&&closeMethod!=null&&windowsField!=null,"synthetic-clock Tick, Warmup, Close and Windows members exist");
    object New(int seconds,int warmup,int repeats)=>Activator.CreateInstance(scheduleType,flags,null,new object[]{seconds,warmup,repeats},null);
    object Property(object schedule,string name)=>schedule.GetType().GetProperty(name,flags).GetValue(schedule);
    string Label(object schedule)=>(string)Property(schedule,"Label");
    bool Running(object schedule)=>(bool)Property(schedule,"Running");
    bool Complete(object schedule)=>(bool)Property(schedule,"Complete");
    bool Tick(object schedule,double now,bool active)=>(bool)tickMethod.Invoke(schedule,new object[]{now,active,false});
    bool Warmup(object schedule,double now)=>(bool)warmupMethod.Invoke(schedule,new object[]{now});
    System.Collections.IList Windows(object schedule)=>(System.Collections.IList)windowsField.GetValue(schedule);
    object WindowField(object window,string name)=>window.GetType().GetField(name,flags).GetValue(window);
    void Close(object schedule,double now)=>closeMethod.Invoke(schedule,new object[]{now});
    void State(object schedule,string label,bool running,bool complete,string why)
    {
        Check(Label(schedule)==label,why+": label="+label);
        Check(Running(schedule)==running,why+": running="+running);
        Check(Complete(schedule)==complete,why+": complete="+complete);
        Check(Property(schedule,"Target").Equals(label.StartsWith("D",StringComparison.Ordinal)?modeD:modeA),why+": target matches label (A when complete)");
    }
    void ExerciseSchedule(int repeats,string[] expected)
    {
        var schedule=New(10,2,repeats);
        string description="repeats="+repeats;
        Check((string)Property(schedule,"Schedule")==string.Join(",",expected),description+": exact declared schedule");
        var visited=new List<string>();
        int transitions=0;
        double now=100;
        for(int i=0;i<expected.Length;i++)
        {
            string arm=description+" "+expected[i];
            State(schedule,expected[i],false,false,arm+" pending");
            Check(!Warmup(schedule,now),arm+": pending arm is not warmup");
            Check(!Tick(schedule,now,false),arm+": inactive target cannot advance");
            now+=100;
            Check(!Tick(schedule,now,false),arm+": long activation delay cannot consume arm time");
            State(schedule,expected[i],false,false,arm+" delayed");
            Check(!Tick(schedule,now,true),arm+": activation starts clock without changing arm");
            State(schedule,expected[i],true,false,arm+" started");
            visited.Add(Label(schedule));
            Check(Warmup(schedule,now),arm+": warmup includes start");
            Check(!Tick(schedule,now+1.999,true)&&Warmup(schedule,now+1.999),arm+": warmup includes time just below boundary");
            Check(!Tick(schedule,now+2,true)&&!Warmup(schedule,now+2),arm+": warmup excludes exact boundary");
            Check(!Tick(schedule,now+9.999,true),arm+": duration excludes time just below boundary");
            State(schedule,expected[i],true,false,arm+" before end");
            Check(Tick(schedule,now+10,true),arm+": exact duration changes arm");
            Check(Windows(schedule).Count==i+1,arm+": completion appends exactly one window");
            var window=Windows(schedule)[i];
            Check((string)WindowField(window,"Label")==expected[i]&&(bool)WindowField(window,"Completed"),arm+": completed window retains exact arm label");
            Check(!(bool)WindowField(window,"Paused"),arm+": unpaused window is eligible for profiling");
            Check((double)WindowField(window,"Start")==now&&(double)WindowField(window,"End")==now+10,arm+": window retains wall-clock boundaries");
            Check((double)WindowField(window,"WarmupEnd")-(double)WindowField(window,"Start")==(int)Property(schedule,"WarmupSeconds"),arm+": window warmup ends at exact unpaused boundary");
            transitions++;
            string next=i+1<expected.Length?expected[i+1]:"";
            State(schedule,next,false,i+1==expected.Length,arm+" ended");
            Check(!Warmup(schedule,now+10),arm+": transition does not start next warmup");
            now+=10;
        }
        Check(string.Join(",",visited)==string.Join(",",expected),description+": no repeated or missing arms");
        Check(transitions==4*repeats,description+": exactly four completed arms per repeat");
        Check((string)Property(schedule,"Schedule")==string.Join(",",expected),description+": declared schedule remains stable after completion");
        Check(!Tick(schedule,now,true)&&!Tick(schedule,now+10000,false)&&!Tick(schedule,now+20000,true),description+": completed schedule cannot restart or advance");
        Check(Windows(schedule).Count==expected.Length,description+": terminal ticks cannot append windows");
        State(schedule,"",false,true,description+" terminal");
        Check(!Warmup(schedule,now+20000),description+": complete schedule is not warmup");
    }
    ExerciseSchedule(1,new[]{"A1","D1","D2","A2"});
    ExerciseSchedule(2,new[]{"A1","D1","D2","A2","A3","D3","D4","A4"});
    ExerciseSchedule(3,new[]{"A1","D1","D2","A2","A3","D3","D4","A4","A5","D5","D6","A6"});

    // A large frame gap finishes only the current arm. In particular D1 -> D2
    // needs a separate start tick despite the unchanged target mode.
    var consecutive=New(10,1,1);
    Check(!Tick(consecutive,500,true),"overshoot: start A1");
    Check(Tick(consecutive,50000,true),"overshoot: elapsed A1 changes once");
    State(consecutive,"D1",false,false,"overshoot leaves D1 pending");
    Check(!Tick(consecutive,50000,true),"D1 starts on its own tick without inheriting A1 elapsed time");
    Check(!Tick(consecutive,50009.999,true),"D1 receives its full duration after overshoot");
    Check(Tick(consecutive,50010,true),"D1 exact end advances to D2");
    State(consecutive,"D2",false,false,"consecutive D clock reset");
    Check(!Warmup(consecutive,50010),"D2 has no warmup before its separate start tick");
    Check(!Tick(consecutive,50010,true)&&Warmup(consecutive,50010),"D2 starts a new clock and warmup at the same timestamp");
    Check(!Tick(consecutive,50019.999,true),"D2 cannot reuse D1 elapsed time");
    Check(Tick(consecutive,50020,true),"D2 gets its full duration");
    State(consecutive,"A2",false,false,"final A arm is not skipped");
    Check(!Tick(consecutive,50020,true)&&Tick(consecutive,50030,true),"final A starts separately and completes");
    State(consecutive,"",false,true,"overshoot terminal");

    var interrupted=New(10,3,1);
    Check(!Tick(interrupted,10,true)&&!Tick(interrupted,12,true),"active loss: start and retain A1");
    Check(Warmup(interrupted,12),"active loss: initial warmup running");
    Check(!Tick(interrupted,1000,false),"active loss cannot finish arm even after duration elapsed");
    Check(Windows(interrupted).Count==1,"active loss appends exactly one interrupted window");
    var lostWindow=Windows(interrupted)[0];
    Check((string)WindowField(lostWindow,"Label")=="A1"&&!(bool)WindowField(lostWindow,"Completed")&&!(bool)WindowField(lostWindow,"Paused"),"active loss records incomplete, unpaused A1");
    Check((double)WindowField(lostWindow,"Start")==10&&(double)WindowField(lostWindow,"End")==1000&&double.IsNaN((double)WindowField(lostWindow,"WarmupEnd")),"active loss retains observed wall-clock boundaries without inventing warmup end");
    State(interrupted,"A1",false,false,"active loss resets clock without changing arm");
    Check(!Warmup(interrupted,1000),"active loss clears warmup");
    Check(!Tick(interrupted,1500,false),"inactive arm continues waiting");
    Check(!Tick(interrupted,2000,true),"reactivation starts fresh rather than finishing interrupted arm");
    State(interrupted,"A1",true,false,"reactivation");
    Check(Windows(interrupted).Count==1,"reactivation opens a new window without completing it early");
    Check(Warmup(interrupted,2000)&&Warmup(interrupted,2002.999)&&!Warmup(interrupted,2003),"reactivation restarts exact warmup window");
    Check(!Tick(interrupted,2009.999,true)&&Tick(interrupted,2010,true),"reactivation receives full arm duration");
    State(interrupted,"D1",false,false,"reactivated A1 end");
    Check(Windows(interrupted).Count==2,"reactivated arm appends a second window");
    var restartedWindow=Windows(interrupted)[1];
    Check((string)WindowField(restartedWindow,"Label")=="A1"&&(bool)WindowField(restartedWindow,"Completed")&&(double)WindowField(restartedWindow,"Start")==2000&&(double)WindowField(restartedWindow,"End")==2010,"reactivation records same label with fresh start and completed end");

    foreach(int configuredWarmup in new[]{0,10,20})
    {
        var schedule=New(10,configuredWarmup,1);
        string description="warmup="+configuredWarmup;
        Check(!Warmup(schedule,10),description+": inactive before start");
        Check(!Tick(schedule,10,true),description+": start arm");
        Check(Warmup(schedule,10)==(configuredWarmup>0),description+": start boundary");
        Check(Warmup(schedule,19.999)==(configuredWarmup>0),description+": warmup is clamped to arm duration");
        Check(!Warmup(schedule,20),description+": exact arm end is not warmup even before end tick");
        Check(!Warmup(schedule,100),description+": overdue arm is not warmup");
        Check(Tick(schedule,20,true),description+": arm completes at duration independently of warmup");
        State(schedule,"D1",false,false,description+" next arm");
        Check(!Warmup(schedule,20),description+": next arm remains pending");
    }
    var cpuType=assembly.GetType("FuckThisCulling.Diagnostics.ThreadCpuRecorders",true);
    var staticFlags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    var sampleMethod=cpuType.GetMethod("Sample",flags);
    var testStartMethod=cpuType.GetMethod("StartForTesting",flags);
    var disposeMethod=cpuType.GetMethod("Dispose",flags);
    Check(sampleMethod!=null&&testStartMethod!=null&&disposeMethod!=null,"CPU recorder exposes injected lifecycle and sample seam");
    object CpuRecorder(Func<IntPtr,ulong?> threadReader,Func<ulong?> processReader)=>Activator.CreateInstance(cpuType,flags,null,new object[]{threadReader,processReader},null);
    void CpuStart(object recorder,IntPtr main,IntPtr[] render,IntPtr[] jobs)=>testStartMethod.Invoke(recorder,new object[]{main,render,jobs});
    void CpuDispose(object recorder)=>disposeMethod.Invoke(recorder,null);
    long[] CpuSample(object recorder)
    {
        var values=new object[]{0L,0L,0L,0L};
        sampleMethod.Invoke(recorder,values);
        return new[]{(long)values[0],(long)values[1],(long)values[2],(long)values[3]};
    }
    void CpuExpected(object recorder,long main,long render,long jobs,long process,string why)
    {
        var actual=CpuSample(recorder);
        Check(actual[0]==main&&actual[1]==render&&actual[2]==jobs&&actual[3]==process,why+": actual="+string.Join(",",actual));
    }
    string CpuNotes(object recorder)
    {
        using(var writer=new System.IO.StringWriter(System.Globalization.CultureInfo.InvariantCulture))
        {
            cpuType.GetMethod("WriteNotes",flags).Invoke(recorder,new object[]{writer});
            return writer.ToString();
        }
    }
    var unavailable=Activator.CreateInstance(cpuType,flags,null,new object[0],null);
    CpuExpected(unavailable,-1,-1,-1,-1,"unstarted CPU counters are unavailable, not zero");
    CpuDispose(unavailable);CpuDispose(unavailable);
    CpuExpected(unavailable,-1,-1,-1,-1,"unstarted repeated disposal remains unavailable");

    var mainId=new IntPtr(101);
    var renderOne=new IntPtr(201);var renderTwo=new IntPtr(202);var jobId=new IntPtr(301);
    var raw=new Dictionary<IntPtr,ulong?>{{mainId,10000UL},{renderOne,20000UL},{renderTwo,30000UL},{jobId,40000UL}};
    var reads=new Dictionary<IntPtr,int>();
    ulong? processRaw=500000UL;
    int processReads=0;
    ulong? ReadThread(IntPtr thread)
    {
        reads[thread]=reads.ContainsKey(thread)?reads[thread]+1:1;
        return raw[thread];
    }
    var cpu=CpuRecorder(ReadThread,()=>{processReads++;return processRaw;});
    try
    {
        CpuStart(cpu,mainId,new[]{renderOne,renderTwo},new[]{jobId});
        Check(reads[mainId]==1&&reads[renderOne]==1&&reads[renderTwo]==1&&reads[jobId]==1&&processReads==1,"injected start reads one baseline per thread/process");
        raw[mainId]=12999UL;raw[renderOne]=20650UL;raw[renderTwo]=30650UL;raw[jobId]=41999UL;processRaw=505999UL;
        CpuExpected(cpu,2,1,1,5,"per-frame delta floors after summing category cycles, not before");
        CpuExpected(cpu,0,0,0,0,"unchanged available counters report zero rather than unavailable");
        raw[mainId]=12998UL;raw[renderOne]=null;raw[renderTwo]=32150UL;raw[jobId]=41998UL;processRaw=null;
        CpuExpected(cpu,-1,1,-1,-1,"rollback/failure drop only affected threads, retaining render survivor");
        int mainReads=reads[mainId],failedRenderReads=reads[renderOne],jobReads=reads[jobId],failedProcessReads=processReads;
        raw[mainId]=999999UL;raw[renderOne]=999999UL;raw[renderTwo]=33150UL;raw[jobId]=999999UL;processRaw=999999UL;
        CpuExpected(cpu,-1,1,-1,-1,"dropped threads and failed process do not resurrect within a capture");
        Check(reads[mainId]==mainReads&&reads[renderOne]==failedRenderReads&&reads[jobId]==jobReads&&processReads==failedProcessReads,"permanent drops stop invoking their readers");
        raw[renderTwo]=null;
        CpuExpected(cpu,-1,-1,-1,-1,"last survivor failure makes category unavailable");
        string notes=CpuNotes(cpu);
        Check(notes.Contains("cpu_thread_notes=")&&notes.Contains("101")&&notes.Contains("201")&&notes.Contains("202")&&notes.Contains("301"),"stop notes identify every dropped thread");
        Check(notes.Contains("101:cycle counter decreased; dropped")&&notes.Contains("201:QueryThreadCycleTime failed")&&notes.Contains("301:cycle counter decreased; dropped"),"drop notes distinguish decreasing counters from reader failures");
        int readsBeforeDispose=0;foreach(var read in reads.Values)readsBeforeDispose+=read;
        CpuDispose(cpu);CpuDispose(cpu);
        CpuExpected(cpu,-1,-1,-1,-1,"repeated disposal disables all categories");
        int readsAfterDispose=0;foreach(var read in reads.Values)readsAfterDispose+=read;
        Check(readsAfterDispose==readsBeforeDispose&&processReads==failedProcessReads,"disposed sample never invokes injected readers");
        Check(CpuNotes(cpu)==notes,"disposal retains dropped-thread notes");
        using(var writer=new System.IO.StringWriter(System.Globalization.CultureInfo.InvariantCulture))
        {
            cpuType.GetMethod("WriteMetadata",flags).Invoke(cpu,new object[]{writer});
            string metadata=writer.ToString();
            Check(metadata.Contains("tsc_mhz=-1")&&metadata.Contains("tsc_mhz_note=")&&metadata.Contains("logical_processors="),"injected metadata marks nominal TSC unavailable and describes logical processors");
            Check(metadata.Contains("cpu_threads=main[101:")&&metadata.Contains("render[201:")&&metadata.Contains(";202:")&&metadata.Contains("jobs[301:"),"disposed metadata retains exact captured thread identities/categories");
        }
        raw[mainId]=1000UL;raw[renderOne]=2000UL;raw[renderTwo]=3000UL;raw[jobId]=4000UL;processRaw=5000UL;
        CpuStart(cpu,mainId,new[]{renderOne,renderTwo},new[]{jobId});
        CpuExpected(cpu,0,0,0,0,"restart establishes new baselines instead of reusing previous capture deltas");
        Check(CpuNotes(cpu).Contains("cpu_thread_notes=none"),"restart clears old dropped-thread notes");
        raw[mainId]=2000UL;raw[renderOne]=3000UL;raw[renderTwo]=4000UL;raw[jobId]=5000UL;processRaw=6000UL;
        CpuExpected(cpu,1,2,1,1,"restart restores previously dropped categories and process");
        processRaw=5999UL;
        CpuExpected(cpu,0,0,0,-1,"decreasing process counter becomes unavailable");
        processRaw=100000UL;
        CpuExpected(cpu,0,0,0,-1,"process counter rollback cannot recover within capture");
        CpuStart(cpu,mainId,new[]{renderOne},new[]{jobId});
        CpuExpected(cpu,0,0,0,0,"repeated start while active resets baselines and changed thread membership");
        raw[mainId]=5000002000UL;raw[renderOne]=4294970296UL;raw[jobId]=1005000UL;processRaw=9000000100000UL;
        CpuExpected(cpu,5000000,4294967,1000,9000000000L,"cycle arithmetic preserves deltas beyond 32-bit range");
    }
    finally{CpuDispose(cpu);}

    raw[mainId]=1000UL;raw[renderOne]=null;raw[renderTwo]=2000UL;raw[jobId]=null;processRaw=null;
    var baselineFailure=CpuRecorder(ReadThread,()=>{processReads++;return processRaw;});
    try
    {
        CpuStart(baselineFailure,mainId,new[]{renderOne,renderTwo},new[]{jobId});
        raw[mainId]=2000UL;raw[renderOne]=100000UL;raw[renderTwo]=100000UL;raw[jobId]=100000UL;processRaw=100000UL;
        CpuExpected(baselineFailure,1,-1,-1,-1,"failed initial baseline disables entire category for the capture");
        raw[mainId]=3000UL;
        CpuExpected(baselineFailure,1,-1,-1,-1,"later valid counters cannot repair unavailable initial baselines");
        CpuStart(baselineFailure,mainId,new[]{renderOne,renderTwo},new[]{jobId});
        CpuExpected(baselineFailure,0,0,0,0,"new capture may recover previously unavailable initial baselines");
    }
    finally{CpuDispose(baselineFailure);}
    int emptyReads=0;
    var empty=CpuRecorder(thread=>{emptyReads++;return 1000UL;},()=>null);
    try
    {
        CpuStart(empty,IntPtr.Zero,null,new IntPtr[0]);
        CpuExpected(empty,-1,-1,-1,-1,"absent main handle and null/empty thread categories are unavailable");
        Check(emptyReads==0,"absent thread categories never invoke thread reader");
    }
    finally{CpuDispose(empty);}

    using(var writer=new System.IO.StringWriter(new System.Globalization.CultureInfo("ar-SA")))
    {
        cpuType.GetMethod("WriteHeader",staticFlags).Invoke(null,new object[]{writer});
        Check(writer.ToString()==",mainThreadKcycles,renderThreadKcycles,jobWorkerKcycles,processKcycles","cycle header has exact names/order and leading delimiter");
        writer.GetStringBuilder().Clear();
        cpuType.GetMethod("WriteRow",staticFlags).Invoke(null,new object[]{writer,-1L,0L,123456789L,long.MaxValue});
        Check(writer.ToString()==",-1,0,123456789,9223372036854775807","cycle row uses invariant integer formatting and leading delimiter");
        writer.GetStringBuilder().Clear();
        var benchmarkType=assembly.GetType("FuckThisCulling.Diagnostics.Benchmark",true);
        benchmarkType.GetMethod("WriteTailHeader",staticFlags).Invoke(null,new object[]{writer});
        Check(writer.ToString()==",armLabel,armWarmup,mainThreadKcycles,renderThreadKcycles,jobWorkerKcycles,processKcycles,uiOpen,behindHidden,behindQueued,behindApplied,behindRevealed,pcGateHidden","CSV appends exact cycle sequence after existing arm columns, followed by uiOpen, the off-screen behind counters and the PC-gate-held detail count");
    }

    var progressType=assembly.GetType("FuckThisCulling.Diagnostics.BenchmarkProgress",true);
    string Progress(string method,params object[] values)=>(string)progressType.GetMethod(method,staticFlags).Invoke(null,values);
    Check(Progress("Matched","D2",3,8,7.0,60,10)=="arm D2 (3/8) warm-up 7/10 s","matched progress identifies arm ordinal and warmup");
    Check(Progress("Matched","D2",3,8,34.0,60,10)=="arm D2 (3/8) 34/60 s","matched progress identifies elapsed arm duration");
    Check(Progress("Plain",42.0,123)=="Capturing: 42 s, 123 rows","plain capture reports elapsed seconds and row count");
    Check(Progress("Waiting","D3")=="waiting for Hi-Z activation for D3","pending D arm reports activation wait");
    Check(Progress("Waiting","A2")=="waiting for vanilla activation for A2","pending A arm reports vanilla activation wait");
    Check(Progress("Countdown",5)=="closing menu detected, starting in 5…","countdown text is explicit");
    Check(Progress("Finished",552.0,"capture.csv","matched schedule complete",true)=="done in 9m12s; saved capture.csv","completion reports duration and saved file");
    Check(Progress("Finished",552.0,"capture.csv","raid ended",false)=="aborted: raid ended; saved capture.csv","abort reports reason and saved file");
    Check(Progress("Matched","A1",1,4,1.999,60,10)=="arm A1 (1/4) warm-up 1/10 s","warmup display floors fractional seconds");
    Check(Progress("Matched","A1",1,4,10.0,60,10)=="arm A1 (1/4) 10/60 s","exact warmup boundary uses running progress");
    Check(Progress("Matched","A1",1,4,1000.0,60,10)=="arm A1 (1/4) 60/60 s","arm progress clamps elapsed duration");
    Check(Progress("Plain",42.999,123)=="Capturing: 42 s, 123 rows","plain progress floors fractional elapsed seconds");

    var clockType=assembly.GetType("FuckThisCulling.Diagnostics.BenchmarkCaptureClock",true);
    object NewClock()=>Activator.CreateInstance(clockType,flags,null,new object[0],null);
    void ClockTick(object clock,double now,bool menuOpen)=>clockType.GetMethod("Tick",flags).Invoke(clock,new object[]{now,menuOpen});
    bool ClockFlag(object clock,string name)=>(bool)Property(clock,name);
    double ClockElapsed(object clock,double now)=>(double)clockType.GetMethod("Elapsed",flags).Invoke(clock,new object[]{now});
    var clock=NewClock();
    ClockTick(clock,100,true);
    Check(!ClockFlag(clock,"Ready"),"capture waits for the starting menu to close");
    ClockTick(clock,110,false);
    Check(!ClockFlag(clock,"Ready")&&(int)Property(clock,"CountdownSeconds")==5,"closing menu starts full five-second countdown");
    ClockTick(clock,114.999,false);
    Check(!ClockFlag(clock,"Ready")&&(int)Property(clock,"CountdownSeconds")==1,"countdown remains pending immediately before boundary");
    ClockTick(clock,115,false);
    Check(ClockFlag(clock,"Ready")&&!ClockFlag(clock,"Paused")&&ClockElapsed(clock,115)==0,"countdown boundary begins capture without counting setup time");
    ClockTick(clock,120,true);
    Check(ClockFlag(clock,"Paused")&&ClockFlag(clock,"UiOpen")&&ClockElapsed(clock,125)==5,"menu-open capture clock freezes elapsed and flags UI rows");
    ClockTick(clock,125,false);
    Check(!ClockFlag(clock,"Paused")&&ClockFlag(clock,"UiOpen")&&ClockElapsed(clock,125)==5,"closing menu resumes elapsed without including paused time");
    ClockTick(clock,126.999,false);
    Check(ClockFlag(clock,"UiOpen"),"post-close UI flag includes time just below two seconds");
    ClockTick(clock,127,false);
    Check(!ClockFlag(clock,"UiOpen")&&ClockElapsed(clock,127)==7,"post-close UI flag excludes exact two-second boundary without extending pause");
    var restartedCountdown=NewClock();
    ClockTick(restartedCountdown,10,false);ClockTick(restartedCountdown,14,true);ClockTick(restartedCountdown,20,false);
    Check(!ClockFlag(restartedCountdown,"Ready")&&(int)Property(restartedCountdown,"CountdownSeconds")==5,"reopening menu discards partial countdown");
    ClockTick(restartedCountdown,24.999,false);
    Check(!ClockFlag(restartedCountdown,"Ready"),"restarted countdown cannot inherit earlier closed-menu time");
    ClockTick(restartedCountdown,25,false);
    Check(ClockFlag(restartedCountdown,"Ready")&&ClockElapsed(restartedCountdown,25)==0,"restarted countdown receives full five seconds");
    ClockTick(clock,130,true);ClockTick(clock,140,false);
    Check(ClockElapsed(clock,140)==10&&ClockFlag(clock,"UiOpen"),"repeated menu pauses accumulate without resetting capture elapsed");
    ClockTick(clock,142,false);
    Check(ClockElapsed(clock,142)==12&&!ClockFlag(clock,"UiOpen"),"each menu close receives its own exact two-second UI tail");

    var pauseTickMethod=scheduleType.GetMethod("Tick",flags,null,new[]{typeof(double),typeof(bool),typeof(bool)},null);
    var elapsedMethod=scheduleType.GetMethod("Elapsed",flags);
    bool PauseTick(object schedule,double now,bool active,bool paused)=>(bool)pauseTickMethod.Invoke(schedule,new object[]{now,active,paused});
    double ArmElapsed(object schedule,double now)=>(double)elapsedMethod.Invoke(schedule,new object[]{now});
    var pausedArm=New(10,2,2);
    Check((int)Property(pausedArm,"Ordinal")==1&&(int)Property(pausedArm,"Count")==8,"matched progress exposes one-based arm ordinal and total");
    Check(!PauseTick(pausedArm,100,true,false)&&!PauseTick(pausedArm,101,true,true),"menu pause starts without advancing the arm");
    Check(!PauseTick(pausedArm,500,true,true)&&ArmElapsed(pausedArm,500)==1&&Warmup(pausedArm,500),"long menu pause preserves elapsed and original warmup position");
    Check(!PauseTick(pausedArm,500,true,false)&&ArmElapsed(pausedArm,500)==1,"menu close resumes same arm without resetting elapsed");
    Check(!PauseTick(pausedArm,501,true,false)&&!Warmup(pausedArm,501),"resumed warmup ends after only its remaining second");
    Check(!PauseTick(pausedArm,508.999,true,false)&&PauseTick(pausedArm,509,true,false),"paused arm still receives full duration excluding menu time");
    State(pausedArm,"D1",false,false,"menu pause leaves next arm pending");
    Check((int)Property(pausedArm,"Ordinal")==2,"arm ordinal advances exactly once after paused duration completes");
    Check(Windows(pausedArm).Count==1,"paused completion appends exactly one window");
    var pausedWindow=Windows(pausedArm)[0];
    Check((bool)WindowField(pausedWindow,"Completed")&&(bool)WindowField(pausedWindow,"Paused"),"pause permanently marks completed arm ineligible for profiling");
    Check((double)WindowField(pausedWindow,"Start")==100&&(double)WindowField(pausedWindow,"WarmupEnd")==501&&(double)WindowField(pausedWindow,"End")==509,"pause shifts warmup end and arm end by the 399-second pause without shifting wall-clock start");
    Check(!PauseTick(pausedArm,600,true,true)&&!Running(pausedArm)&&ArmElapsed(pausedArm,600)==0,"paused pending arm cannot start or consume warmup");
    Check(!PauseTick(pausedArm,700,true,false)&&Warmup(pausedArm,700),"unpaused pending arm starts its own warmup");
    Check(!PauseTick(pausedArm,701,true,true)&&!PauseTick(pausedArm,800,false,true),"target loss while menu-paused resets arm clock");
    State(pausedArm,"D1",false,false,"target loss during menu pause");
    Check(!PauseTick(pausedArm,900,true,false)&&ArmElapsed(pausedArm,900)==0&&Warmup(pausedArm,900),"target reacquisition still starts fresh after paused target loss");
    var closed=New(10,2,1);
    Check(!Tick(closed,10,true),"explicit close starts a synthetic arm");
    Close(closed,11);
    Check(!Running(closed)&&Label(closed)=="A1"&&Windows(closed).Count==1,"Close ends running window once without advancing its label");
    var closedWindow=Windows(closed)[0];
    Check((string)WindowField(closedWindow,"Label")=="A1"&&!(bool)WindowField(closedWindow,"Completed")&&!(bool)WindowField(closedWindow,"Paused"),"Close records an incomplete, unpaused arm");
    Check((double)WindowField(closedWindow,"Start")==10&&double.IsNaN((double)WindowField(closedWindow,"WarmupEnd"))&&(double)WindowField(closedWindow,"End")==11,"Close retains start/end and missing warmup boundary");
    Close(closed,12);
    Check(Windows(closed).Count==1,"repeated Close cannot append a duplicate window");
    result="MATCHED_BENCHMARK_PASS fixture=MatchedBenchmarkFixture checks="+checks+"; repeated ABBA schedules, completed/paused/interrupted/closed wall-clock arm windows, activation/warmup/overshoot/terminal boundaries, injected CPU-cycle deltas and drops, exact CSV tail, progress formatting, countdown/menu pauses and UI-tail boundaries. CPU-only synthetic clocks/readers; no native probe, GPU or raid.";
}
catch(Exception error)
{
    while(error is TargetInvocationException&&error.InnerException!=null)error=error.InnerException;
    result="MATCHED_BENCHMARK_FAIL fixture=MatchedBenchmarkFixture checks="+checks+"; "+error;
}
System.IO.File.WriteAllText("@@OUT@@/matched-benchmark.txt",result);
return result;
