var state=AppDomain.CurrentDomain.GetData("FuckThisCulling.GpuWordChangesV2") as Dictionary<string,object>;
if(state==null)return "GPU word-change fixture has not been submitted";
return string.Join("; ",state.Select(pair=>pair.Key+"="+pair.Value));
