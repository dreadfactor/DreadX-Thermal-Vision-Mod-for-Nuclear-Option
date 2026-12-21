#include <d3d11.h>
static ID3D11DeviceContext* ctx;
static ID3D11Query *clockQuery,*start,*finish,*stats;
extern "C" __declspec(dllexport) void BeginTiming(ID3D11Texture2D* rt){
    ID3D11Device* device;
    rt->GetDevice(&device);
    device->GetImmediateContext(&ctx);
    D3D11_QUERY_DESC q={D3D11_QUERY_TIMESTAMP_DISJOINT,0};
    device->CreateQuery(&q,&clockQuery);
    q.Query=D3D11_QUERY_TIMESTAMP;
    device->CreateQuery(&q,&start);
    device->CreateQuery(&q,&finish);
    q.Query=D3D11_QUERY_PIPELINE_STATISTICS;
    device->CreateQuery(&q,&stats);
    device->Release();
    ctx->Begin(stats);
    ctx->Begin(clockQuery);
    ctx->End(start);
}
extern "C" __declspec(dllexport) double EndTiming(UINT64* vs, UINT64* ps, UINT64* cs){
    ctx->End(stats);
    ctx->End(finish);
    ctx->End(clockQuery);
    D3D11_QUERY_DATA_TIMESTAMP_DISJOINT info{};
    UINT64 a=0,b=0;
    ctx->Flush();
    while(ctx->GetData(clockQuery,&info,sizeof(info),0)==S_FALSE) Sleep(1);
    ctx->GetData(start,&a,sizeof(a),0);
    ctx->GetData(finish,&b,sizeof(b),0);
    D3D11_QUERY_DATA_PIPELINE_STATISTICS data{};
    ctx->GetData(stats,&data,sizeof(data),0);
    *vs=data.VSInvocations; *ps=data.PSInvocations; *cs=data.CSInvocations;
    stats->Release();
    clockQuery->Release(); start->Release(); finish->Release(); ctx->Release();
    return info.Disjoint ? -1 : (b-a)*1000.0/info.Frequency;
}
