// WPF ps_3_0. Gradient-guided comic line reconstruction & stroke thinning
// (Anime4K-inspired directional tangent smoothing + morphological edge push),
// with halftone protection and white-bubble JPEG de-ringing. MIT License.
sampler2D page : register(s0);
float4 pixel : register(c0); // WPF ddx / ddy in texture coordinates
float3 mode : register(c1);  // x = automatic, y = gain, z = reserved
float radius : register(c2);

float lum(float3 c) { return dot(c, float3(.25, .625, .125)); }
float Yat(float2 uv) { return lum(tex2D(page, uv).rgb); }
float high4(float4 a) { return max(max(a.x, a.y), max(a.z, a.w)); }
float low4(float4 a) { return min(min(a.x, a.y), min(a.z, a.w)); }
float rev(float l, float c, float r) {
    return smoothstep(.027, .090, max(min(l - c, r - c), min(c - l, c - r)));
}

float4 main(float2 uv : TEXCOORD0) : COLOR0 {
    float2 x = pixel.xy * radius;
    float2 z = pixel.zw * radius;

    float4 v = tex2D(page, uv);
    float4 w = tex2D(page, uv - x);
    float4 e = tex2D(page, uv + x);
    float4 n = tex2D(page, uv - z);
    float4 s = tex2D(page, uv + z);

    float4 tl = tex2D(page, uv - x - z);
    float4 tr = tex2D(page, uv + x - z);
    float4 bl = tex2D(page, uv - x + z);
    float4 br = tex2D(page, uv + x + z);

    float solid = min(v.a, min(min(w.a, e.a), min(n.a, s.a)));
    float alphaOk = saturate(solid * 255 - 254);

    float y = lum(v.rgb);
    float yw = lum(w.rgb), ye = lum(e.rgb), yn = lum(n.rgb), ys = lum(s.rgb);
    float ytl = lum(tl.rgb), ytr = lum(tr.rgb), ybl = lum(bl.rgb), ybr = lum(br.rgb);

    float hi = max(y, max(max(max(yw, ye), max(yn, ys)), max(max(ytl, ytr), max(ybl, ybr))));
    float lo = min(y, min(min(min(yw, ye), min(yn, ys)), min(min(ytl, ytr), min(ybl, ybr))));
    float range = hi - lo;
    float chroma = max(v.r, max(v.g, v.b)) - min(v.r, min(v.g, v.b));

    // Halftone / screentone protection (3x3 orthogonal reversals + 2x/4x periodicity)
    float rx = rev(ytl, yn, ytr) + rev(yw, y, ye) + rev(ybl, ys, ybr);
    float ry = rev(ytl, yw, ybl) + rev(yn, y, ys) + rev(ytr, ye, ybr);
    float crossed = smoothstep(1.1, 2.9, min(rx, ry));

    float4 far = float4(Yat(uv - x * 2), Yat(uv + x * 2), Yat(uv - z * 2), Yat(uv + z * 2));
    float4 more = float4(Yat(uv - x * 4), Yat(uv + x * 4), Yat(uv - z * 4), Yat(uv + z * 4));
    float scatter = dot(abs(far - y), .25);
    float repeat = dot(abs(more - y), .25);
    float periodic = smoothstep(.04, .15, scatter - repeat) * smoothstep(.08, .24, scatter);
    float screenProtect = (1 - .94 * crossed) * (1 - .90 * periodic);
    float hi5 = max(hi, high4(far));
    float lo5 = min(lo, low4(far));

    // Sobel gradient -> normal (across stroke) & tangent (along stroke)
    float gx = (ytr + 2 * ye + ybr) - (ytl + 2 * yw + ybl);
    float gy = (ybl + 2 * ys + ybr) - (ytl + 2 * yn + ytr);
    float gMag = sqrt(gx * gx + gy * gy + 1e-6);
    float2 gDir = float2(gx, gy) / gMag;
    float2 nOff = gDir.x * x + gDir.y * z;
    float2 tOff = -gDir.y * x + gDir.x * z;

    // Sample along tangent (smooths 720p staircase aliasing) and normal (reconstructs sharp edge)
    float3 tPos = tex2D(page, uv + tOff * .65).rgb;
    float3 tNeg = tex2D(page, uv - tOff * .65).rgb;
    float3 nLight = tex2D(page, uv + nOff * .75).rgb;
    float3 nDark = tex2D(page, uv - nOff * .75).rgb;

    // White-bubble JPEG de-ringing
    float deringGate = smoothstep(.88, .96, hi5) * smoothstep(.82, .91, y) * (1 - smoothstep(.03, .11, chroma));
    deringGate *= (1 - smoothstep(.08, .18, hi5 - y)) * screenProtect * alphaOk;
    float3 baseRgb = v.rgb + (hi5 - y) * deringGate * saturate(mode.y * .70);

    // Directional edge & stroke reconstruction mask (works on white, colored, and dark bubbles)
    float edgeConf = smoothstep(.18, .75, gMag) * smoothstep(.10, .35, range);
    float chromaOk = 1 - smoothstep(.18, .48, chroma);
    float strength = saturate(mode.y * .48) * edgeConf * chromaOk * screenProtect * alphaOk;

    // 1. Gently smooth jaggedness along the stroke tangent
    float3 smoothTan = lerp(baseRgb, (baseRgb * 2 + tPos + tNeg) * .25, .42 * strength);

    // 2. Gradient-guided morphological push: pull outer blurry fringe toward bright side,
    //    pull inner stroke core toward dark side (thins bloated blurry strokes & sharpens CJK stems)
    float ynL = lum(nLight);
    float ynD = lum(nDark);
    float frac = saturate((y - min(ynL, ynD)) / max(abs(ynL - ynD), .02));
    float3 target = frac < .46 ? nDark : (frac > .58 ? nLight : smoothTan);
    float pushAmt = (frac < .46 ? (1 - frac / .46) : (frac > .58 ? (frac - .58) / .42 : 0)) * .52 * strength;
    float3 rebuilt = lerp(smoothTan, target, pushAmt);

    // Clamp to local 3x3 extrema to guarantee zero overshoot/ringing halos
    float3 min3 = min(v.rgb, min(min(w.rgb, e.rgb), min(n.rgb, s.rgb)));
    float3 max3 = max(v.rgb, max(max(w.rgb, e.rgb), max(n.rgb, s.rgb)));
    rebuilt = clamp(rebuilt, min3, max3);

    return float4(min(v.a, max(0, rebuilt)), v.a);
}
