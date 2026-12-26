// WPF ps_3_0, after scaling. Five-tap sharpen-only CAS adapted from
// FidelityFX CAS v1.0.2 (ffx_cas.h), with exact reciprocals and sqrt.
// Copyright (c) 2017-2019 Advanced Micro Devices, Inc. All rights reserved.
// -------
// Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation
// files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy,
// modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the
// Software is furnished to do so, subject to the following conditions:
// -------
// The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
// Software.
// -------
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
// WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.  IN NO EVENT SHALL THE AUTHORS OR
// COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE,
// ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

sampler2D page : register(s0);
float4 pixel : register(c0); // WPF ddx / ddy in texture coordinates
float3 mode : register(c1);  // automatic, gain, stronger ink
float radius : register(c2);

float lum(float3 c) { return dot(c,float3(.25,.625,.125)); }
float Yat(float2 uv) { return lum(tex2D(page,uv).rgb); }
float4 ring4(float2 uv,float2 x,float2 z) {
    return float4(Yat(uv-x),Yat(uv+x),Yat(uv-z),Yat(uv+z));
}
float4 corners4(float2 uv,float2 x,float2 z) {
    return ring4(uv,x+z,z-x).xzwy; // TL, TR, BL, BR
}
float3 linearLight(float3 c) {
    return c <= .04045 ? c/12.92 : pow(abs((c+.055)/1.055),2.4);
}
float3 srgb(float3 c) {
    return c <= .0031308 ? c*12.92 : 1.055*pow(abs(c),1.0/2.4)-.055;
}
float casLuma(float3 center,float3 w,float3 e,float3 n,float3 s) {
    float3 b=linearLight(center), l=linearLight(w), r=linearLight(e);
    float3 t=linearLight(n), d=linearLight(s);
    float lo=min(b.g,min(min(l.g,r.g),min(t.g,d.g)));
    float hi=max(b.g,max(max(l.g,r.g),max(t.g,d.g)));
    float k=-sqrt(saturate(min(lo,1-hi)/max(hi,.00001)))/lerp(8,6.05,mode.z);
    return lum(srgb(saturate((b+(l+r+t+d)*k)/(1+4*k))));
}
float high4(float4 a){return max(max(a.x,a.y),max(a.z,a.w));}
float low4(float4 a){return min(min(a.x,a.y),min(a.z,a.w));}
float rev(float l,float c,float r){
    return smoothstep(.027,.090,max(min(l-c,r-c),min(c-l,c-r)));
}
float4 main(float2 uv:TEXCOORD0):COLOR0 {
    float2 x=pixel.xy*radius,z=pixel.zw*radius;
    float4 v=tex2D(page,uv);
    float4 w=tex2D(page,uv-x),e=tex2D(page,uv+x);
    float4 n=tex2D(page,uv-z),s=tex2D(page,uv+z);
    float y=lum(v.rgb);
    float4 ax=float4(lum(w.rgb),lum(e.rgb),lum(n.rgb),lum(s.rgb));
    float4 di=corners4(uv,x,z);
    float solid=min(v.a,min(min(w.a,e.a),min(n.a,s.a)));
    float hi=max(max(high4(ax),high4(di)),y);
    float lo=min(min(low4(ax),low4(di)),y);
    float range=hi-lo;
    float chroma=high4(v.rgbb)-low4(v.rgbb);
    float sides=max(abs(ax.x-ax.y),abs(ax.z-ax.w));
    float contrast=max(sides,max(abs(di.x-di.w),abs(di.y-di.z)));
    float4 far=ring4(uv,x*2,z*2);
    float4 df=corners4(uv,x*2,z*2);
    float hi5=max(hi,high4(max(far,df)));
    float lo5=min(lo,low4(min(far,df)));

    // Direction changes on perpendicular rows and columns in the inner 3x3.
    float rx=rev(di.x,ax.z,di.y)+rev(ax.x,y,ax.y)+rev(di.z,ax.w,di.w);
    float ry=rev(di.x,ax.x,di.z)+rev(ax.z,y,ax.w)+rev(di.y,ax.y,di.w);
    float crossed=smoothstep(1.1,2.9,min(rx,ry));
    // Extended stencil detects repeated rather than isolated ridges, including dotted screens.
    float4 more=ring4(uv,x*4,z*4);
    float4 dm=corners4(uv,x*4,z*4);
    float scatter=dot(abs(far-y)+abs(df-y),.125);
    float repeat=dot(abs(more-y)+abs(dm-y),.125);
    float localRange=max(hi5,high4(max(more,dm)))-min(lo5,low4(min(more,dm)));
    float periodic=smoothstep(.04,.15,scatter-repeat)*smoothstep(.08,.24,scatter);
    float screenProtect=(1-.93*crossed)*(1-.88*periodic);
    float alphaOk=saturate(solid*255-254);

    // 1. White-bubble JPEG de-ringing: lift faint gray ringing halos (0.83..0.985)
    //    back toward clean paper white while keeping halftones and strokes untouched.
    float deringGate=smoothstep(.88,.96,hi5)*smoothstep(.82,.91,y)*(1-smoothstep(.03,.11,chroma));
    deringGate*=(1-smoothstep(.08,.18,hi5-y))*screenProtect*alphaOk;
    float deringLift=(hi5-y)*deringGate*saturate(mode.y*.65);

    // 2. Light / colored speech bubbles (dark text): allow colored bubbles when
    //    the ink pixel itself is neutral or local background is moderately bright.
    float lightBgGate=smoothstep(.52,.84,hi)*(1-smoothstep(.12,.38,chroma))*smoothstep(.065,.26,range);
    // 3. Dark speech bubbles / narration boxes (white text on dark background).
    float darkBgGate=(1-smoothstep(.18,.40,lo5))*smoothstep(.45,.75,hi5)*(1-smoothstep(.10,.30,chroma))*smoothstep(.12,.32,range);
    float confident=smoothstep(.27,.52,hi5-lo5)*smoothstep(.30,.48,localRange);
    float gate=max(lightBgGate,darkBgGate)*confident*screenProtect*alphaOk;

    // Prefer edges and narrow dark/bright ridges, leave flat backgrounds open.
    float ridge=max(max(min(ax.x,ax.y),min(ax.z,ax.w)),max(min(di.x,di.w),min(di.y,di.z)))-y;
    float brightRidge=y-min(min(max(ax.x,ax.y),max(ax.z,ax.w)),min(max(di.x,di.w),max(di.y,di.z)));
    float side=smoothstep(.075,.385,contrast);
    float stem=max(smoothstep(.045,.30,ridge),smoothstep(.055,.32,brightRidge)*darkBgGate);
    float mask=gate*max(side,stem);

    float brightFrac=saturate((y-lo)/max(range,.002));
    float darkWeight=1-smoothstep(.42,.90,brightFrac);
    float lightWeight=smoothstep(.40,.85,brightFrac)*darkBgGate;
    // Keep all implicit derivative texture fetches above this branch.
    [branch] if(mask<=0 && deringLift<=0) return v;
    float cas=casLuma(v.rgb,w.rgb,e.rgb,n.rgb,s.rgb)-y;
    float correction=clamp(cas,-.19,min(.145,hi-y))*(cas<0?lerp(.22,1,darkWeight):1);
    correction-=lerp(.28,.44,mode.z)*y*(1-y)*darkWeight*(1-darkBgGate);
    correction+=lerp(.24,.38,mode.z)*y*(1-y)*lightWeight;
    correction*=mode.y*lerp(1.25/1.05,1,mode.x);
    // A light gap can be only one pixel wide. Preserve local maxima along
    // either axis, even when the other axis crosses an antialiased stroke.
    float4 trough=min(ax,far);
    float gap=y-min(max(trough.x,trough.y),max(trough.z,trough.w));
    float protectGap=smoothstep(.0,.085,gap)*smoothstep(.26,.50,y);
    float onLight=smoothstep(.33,.62,(y-lo5)/max(.002,hi5-lo5));
    float darkAllow=(1-protectGap)*(1-onLight);
    float value=clamp(correction,-lerp(.18,.235,mode.z),.18);
    // Do not make new lines on the flat side of a single dark/bright border.
    float4 tail=max(abs(ax-y),abs(far-y));
    float4 flat=1-smoothstep(.018,.052,tail);
    float keep=1-high4(flat*smoothstep(.045,.105,tail.yxwz));
    if(value<0)value*=darkAllow;
    value*=keep;
    return float4(min(v.a,max(0,v.rgb+value*mask+deringLift)),v.a);
}
