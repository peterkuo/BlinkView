// WPF ps_2_0. Zero-RAM GPU photo culling overlays:
//   flags.x = Highlight (>=253, red) / Shadow (<=3, blue) clipping warning
//   flags.y = Focus Peaking (high-frequency luminance edges, green)
sampler2D photo : register(s0);
float4 pixel : register(c0);
float4 flags : register(c1);

float luma(float3 c) { return dot(c, float3(0.299, 0.587, 0.114)); }

float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float4 c = tex2D(photo, uv);
    float3 rgb = c.rgb;
    float opaque = step(0.5, c.a);

    // 1. Focus peaking via 4-neighbor luminance gradient + Laplacian
    float y = luma(rgb);
    float l = luma(tex2D(photo, uv - pixel.xy).rgb);
    float r = luma(tex2D(photo, uv + pixel.xy).rgb);
    float u = luma(tex2D(photo, uv - pixel.zw).rgb);
    float d = luma(tex2D(photo, uv + pixel.zw).rgb);
    float grad = abs(r - l) + abs(d - u);
    float lap = abs(y * 4.0 - (l + r + u + d));
    float peak = saturate((max(grad * 0.65, lap * 0.90) - 0.24) * 5.0) * flags.y;
    rgb = lerp(rgb, float3(0.10, 1.0, 0.35), peak * 0.85);

    // 2. Highlight / Shadow clipping overlay
    float maxC = max(c.r, max(c.g, c.b));
    float over = step(0.992, maxC) * flags.x;
    float under = step(maxC, 0.012) * flags.x;
    rgb = lerp(rgb, float3(0.12, 0.45, 1.0), under * 0.88);
    rgb = lerp(rgb, float3(1.0, 0.12, 0.18), over * 0.88);

    return float4(lerp(c.rgb, rgb * c.a, opaque), c.a);
}
