// SwiftView: full-screen triangle, RGBA compute output -> premultiplied BGRA shared target.
Texture2D<float4> image : register(t0);
struct Vertex { float4 position : SV_Position; };
Vertex VS(uint id : SV_VertexID) {
    Vertex v;
    float2 uv=float2((id<<1)&2,id&2);
    v.position=float4(uv*float2(2,-2)+float2(-1,1),0,1);
    return v;
}
float4 PS(Vertex v) : SV_Target {
    float4 c=saturate(image.Load(int3(int2(v.position.xy),0)));
    return float4(c.rgb*c.a,c.a);
}
