// Pixels in the capture plane are sampled at physical resolution.
// Optical geometry and offsets in the shared source are in DIPs.
cbuffer Scene : register(b0) {
    float2 sizePx;
    float u_dpr;
    float u_radius;
    float2 captureOffset;
    float2 captureSize;
    float whiteScale;
    float sigma;
    float2 axis;
    float4 u_cornerHorizontal;
    float4 u_tint;
    float4 optics;
    float4 highlights;
};
#define u_center (sizePx * (0.5 / u_dpr))
#define u_halfSize (u_center - float2(8,8))
#define u_cornerVertical u_cornerHorizontal
#define u_refThickness optics.x
#define u_refDistance optics.y
#define u_refFactor optics.z
#define u_refDispersion optics.w
#define u_glareFactor highlights.x
#define u_refFresnelFactor highlights.y
#define u_darkEdgeFactor highlights.z
#define u_blurEdge highlights.w
static const float u_isCircle=0, u_refFresnelRange=30, u_refFresnelHardness=.2;
static const float u_glareRange=30, u_glareConvergence=.5, u_glareOppositeFactor=.8;
static const float u_glareHardness=.2, u_glareAngle=-.7853981634;
static const float u_darkEdgeWidth=1, u_darkEdgeSoftness=0, u_darkEdgeFade=.67;
static const float u_darkEdgeRange=.75, u_darkEdgeLighting=.25;
static const int u_contourCount=2;
Texture2D source : register(t0);
Texture2D blurred : register(t1);
SamplerState samplerLinear : register(s0);
float4 overlay(float4 p : SV_Position) : SV_Target {
    float2 at=p.xy+captureOffset;
    float4 bottom=source.Load(int3(int2(p.xy),0));
    if(any(at<0)||any(at>=captureSize)) return bottom;
    float4 note=blurred.Load(int3(int2(at),0));
    return float4(note.rgb+bottom.rgb*(1-note.a),1);
}
float4 vertex(uint id : SV_VertexID) : SV_Position {
    return float4(id==1 ? 3 : -1, id==2 ? -3 : 1, 0, 1);
}
float4 capture(float4 p : SV_Position) : SV_Target {
    float2 at=p.xy+captureOffset;
    float3 base=float3(.87,.9,.93);
    if(whiteScale>=0&&axis.x>0)base=blurred.Load(int3(int2(p.xy),0)).rgb;
    if(any(at<0)||any(at>=captureSize))return float4(base,1);
    float4 c=source.Load(int3(int2(at),0));
    if(whiteScale>0)c.rgb/=max(.001,c.a);
    float scale=whiteScale<0 ? -1-whiteScale : whiteScale;
    if(scale>0) {
        float3 rgb=max(0,c.rgb*scale);
        rgb/=max(1,max(rgb.r,max(rgb.g,rgb.b)));
        c.rgb=lerp(rgb*12.92,1.055*pow(rgb,1/2.4)-.055,step(.0031308,rgb));
    }
    // A drag snapshot contains the visible window. Restore its clean plate
    // from the last pre-drag crop before sampling at the new position.
    float2 old=p.xy+axis;
    if (whiteScale<0 && all(old>=0) && all(old<sizePx))
        return blurred.Load(int3(int2(old),0));
    if(whiteScale>0)c.rgb=lerp(base,c.rgb,saturate(c.a));
    // BGRA8 WGC already supplies premultiplied display-referred pixels.
    else if(whiteScale==0)c.rgb+=base*(1-saturate(c.a));
    return float4(c.rgb,1);
}
float4 blur(float4 p : SV_Position) : SV_Target {
    // Match the measured Skia small-kernel edge spread in device pixels.
    // Pair adjacent taps with bilinear filtering, preserving their weights.
    float s=max(.1,sigma);
    s=sqrt(s*s+0.60);
    int n=min(48,(int)ceil(3*s));
    float4 sum=source.SampleLevel(samplerLinear,p.xy/sizePx,0);
    float weight=1;
    [loop] for(int i=1;i<=n;i+=2) {
        float a=exp(-.5*i*i/(s*s));
        float b=i<n?exp(-.5*(i+1)*(i+1)/(s*s)):0;
        float2 d=(i+b/(a+b))*axis;
        sum+=(a+b)*(source.SampleLevel(samplerLinear,(p.xy+d)/sizePx,0)
                  + source.SampleLevel(samplerLinear,(p.xy-d)/sizePx,0));
        weight+=2*(a+b);
    }
    return sum/weight;
}
// Count only pixels whose quantized optical inputs differ. No texture readback.
void different(float4 p : SV_Position) {
    int3 at=int3(int2(p.xy),0);
    if(all(source.Load(at).rgb==blurred.Load(at).rgb)) discard;
}
float4 luminance(float4 p:SV_Position):SV_Target {
    float val=0;
    [unroll] for(int i=0;i<8;i++)
        [unroll] for(int j=0;j<8;j++)
            val+=dot(source.SampleLevel(samplerLinear,(float2(i,j)+.5)/8,0).rgb,float3(.2126,.7152,.0722));
    return float4(val/64,0,0,1);
}
float4 sharpAt(float2 p){return float4(source.SampleLevel(samplerLinear,p*u_dpr/sizePx,0).rgb,1);}
float4 blurAt(float2 p){return float4(blurred.SampleLevel(samplerLinear,p*u_dpr/sizePx,0).rgb,1);}
#include "Optics.hlsli"
float4 glass(float4 p:SV_Position):SV_Target {return lens(p.xy/u_dpr);}

// Local lens over the first glass surface. The pass uses whiteScale for
// the UI fade, and captureOffset for the cropped viewport's pixel origin.
float4 toolbar(float4 p:SV_Position):SV_Target {
    float2 local=p.xy-captureOffset;
    float4 base=source.Load(int3(int2(local),0));
    float4 layer=lens(local/u_dpr);
    float2 q=(local-sizePx*.5)/u_dpr-float2(0,1.5);
    q.x=max(abs(q.x)-(u_halfSize.x-u_radius),0);
    float shadow=.21*saturate(1-abs(length(q)-u_radius)/5);
    float4 composite=layer+float4(base.rgb*(1-shadow),base.a)*(1-layer.a);
    return lerp(base,composite,saturate(whiteScale));
}
