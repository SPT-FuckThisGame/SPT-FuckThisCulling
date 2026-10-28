#include <d3d11.h>
#include <cstdint>
#include <mutex>
#include <deque>

// Optional render-thread timestamps. No texture copies, waits or Flush.
struct Record { int token; int reserved; double hizMs; double queryMs; };
struct Packet { int token; int reserved; };
static_assert(sizeof(Record)==24 && sizeof(Packet)==8,"Managed/native ABI mismatch");
struct Slot { ID3D11Query *disjoint=nullptr,*start=nullptr,*middle=nullptr,*end=nullptr; int token=0; bool active=false,open=false,middleWritten=false,badPair=false; };
static ID3D11Device* device=nullptr;
static ID3D11DeviceContext* context=nullptr;
static Slot slots[64];
static std::mutex gate;
static std::deque<Record> completed;
static int dropped=0,invalid=0;

static void ReleaseQueries() {
    for(auto& s:slots){if(s.disjoint)s.disjoint->Release();if(s.start)s.start->Release();if(s.middle)s.middle->Release();if(s.end)s.end->Release();s=Slot{};}
    if(context){context->Release();context=nullptr;}if(device){device->Release();device=nullptr;}
}
extern "C" __declspec(dllexport) int __cdecl ftfx25_gpu_init(void* texture) {
    std::lock_guard<std::mutex> lock(gate);
    if(device||!texture)return -1;
    ID3D11Texture2D* checked=nullptr;
    HRESULT hr=reinterpret_cast<IUnknown*>(texture)->QueryInterface(__uuidof(ID3D11Texture2D),reinterpret_cast<void**>(&checked));
    if(FAILED(hr)||!checked)return -2;
    checked->GetDevice(&device);checked->Release();if(!device)return -3;
    device->GetImmediateContext(&context);if(!context){ReleaseQueries();return -4;}
    D3D11_QUERY_DESC d{};
    for(auto& s:slots){
        d.Query=D3D11_QUERY_TIMESTAMP_DISJOINT;
        if(FAILED(device->CreateQuery(&d,&s.disjoint))){ReleaseQueries();return -5;}
        d.Query=D3D11_QUERY_TIMESTAMP;
        if(FAILED(device->CreateQuery(&d,&s.start))||FAILED(device->CreateQuery(&d,&s.middle))||FAILED(device->CreateQuery(&d,&s.end))){ReleaseQueries();return -6;}
    }
    completed.clear();dropped=invalid=0;return 0;
}
static void Poll() { // Render thread only; caller holds gate.
    for(auto& s:slots){
        if(!s.active||s.open)continue;
        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT d{};UINT64 a=0,b=0,c=0;
        HRESULT status=context->GetData(s.disjoint,&d,sizeof(d),D3D11_ASYNC_GETDATA_DONOTFLUSH);
        if(FAILED(status)){invalid++;s.active=false;continue;}if(status==S_FALSE)continue;
        HRESULT sa=context->GetData(s.start,&a,sizeof(a),D3D11_ASYNC_GETDATA_DONOTFLUSH);
        HRESULT sb=s.badPair?S_OK:context->GetData(s.middle,&b,sizeof(b),D3D11_ASYNC_GETDATA_DONOTFLUSH);
        HRESULT sc=context->GetData(s.end,&c,sizeof(c),D3D11_ASYNC_GETDATA_DONOTFLUSH);
        if(FAILED(sa)||FAILED(sb)||FAILED(sc)){invalid++;s.active=false;continue;}
        if(sa==S_FALSE||sb==S_FALSE||sc==S_FALSE)continue;
        if(s.badPair){s.active=false;continue;}
        if(!d.Disjoint&&d.Frequency&&b>=a&&c>=b){
            if(completed.size()<4096)completed.push_back(Record{s.token,0,double(b-a)*1000/d.Frequency,double(c-b)*1000/d.Frequency});else dropped++;
        }else invalid++;
        s.active=false;
    }
}
static void __stdcall Event(int eventId,void* raw) {
    std::lock_guard<std::mutex> lock(gate);if(!context)return;
    // Poll outside the measured start/middle/end interval only.
    if(eventId==0||eventId==3)Poll();
    if(eventId==3||!raw)return;
    int token=static_cast<Packet*>(raw)->token;if(token<=0)return;
    auto& s=slots[static_cast<unsigned>(token)%64];
    if(eventId==0){
        if(s.active){dropped++;return;}
        s.active=true;s.open=true;s.middleWritten=false;s.badPair=false;s.token=token;context->Begin(s.disjoint);context->End(s.start);
    }else if(s.active&&s.open&&s.token==token){
        if(eventId==1){context->End(s.middle);s.middleWritten=true;}
        else if(eventId==2){if(!s.middleWritten){s.badPair=true;invalid++;}context->End(s.end);context->End(s.disjoint);s.open=false;Poll();}
    }
}
extern "C" __declspec(dllexport) void* __cdecl ftfx25_gpu_event(){return reinterpret_cast<void*>(&Event);}
extern "C" __declspec(dllexport) int __cdecl ftfx25_gpu_take(Record* output,int capacity,int* drops,int* bad){
    std::lock_guard<std::mutex> lock(gate);if(drops)*drops=dropped;if(bad)*bad=invalid;
    if(!output||capacity<=0)return 0;int n=0;while(n<capacity&&!completed.empty()){output[n++]=completed.front();completed.pop_front();}return n;
}
// Host calls only after its camera buffers are detached and readbacks drained.
extern "C" __declspec(dllexport) void __cdecl ftfx25_gpu_shutdown(){std::lock_guard<std::mutex> lock(gate);ReleaseQueries();completed.clear();}
