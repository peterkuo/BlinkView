// WPF ps_2_0. The effect sees the final, composited raster, not the source
// bitmap. Its sample offsets follow the physical render target at every DPI.
sampler2D page : register(s0);
float4 pixel : register(c0);
float4 mode : register(c1); // x = automatic; y = gain

float radius : register(c2);

float luma(float3 c) { return dot(c, float3(0.25, 0.625, 0.125)); }

float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float4 stepUV = pixel*radius;
    float4 c = tex2D(page,uv);
    float4 w = tex2D(page,uv-stepUV.xy);
    float4 e = tex2D(page,uv+stepUV.xy);
    float4 n = tex2D(page,uv-stepUV.zw);
    float4 s = tex2D(page,uv+stepUV.zw);
    float y = luma(c.rgb);
    float left = luma(w.rgb), right = luma(e.rgb);
    float top = luma(n.rgb), bottom = luma(s.rgb);
    float light = max(max(left,right),max(top,bottom));
    float dark = min(min(left,right),min(top,bottom));
    // A resolved stem has contrast across at least one axis. A symmetric
    // dot, a flat background and a low-contrast texture generally do not.
    float edge = max(abs(right-left),abs(top-bottom));
    float ink = saturate((edge-0.18)*3.5);
    float gray = max(c.r,max(c.g,c.b))-min(c.r,min(c.g,c.b));
    ink *= saturate(1.4-4.0*gray);
    // Do not bleed around transparent boundaries. Forced mode removes
    // the ink classifier, but keeps the noise gate and local extrema.
    float solid = saturate(1.0-abs(c.a*4.0-(w.a+e.a+n.a+s.a))*16);
    float strength = lerp(saturate((edge-0.025)*12),ink,mode.x)*solid;
    float residual = y-(left+right+top+bottom)*0.25;
    float shift = clamp(residual*mode.y,-0.16,0.16);
    shift = clamp(shift,min(dark-y,0.0),max(light-y,0.0));
    return float4(min(c.a,max(0,c.rgb+shift*strength)),c.a);
}
