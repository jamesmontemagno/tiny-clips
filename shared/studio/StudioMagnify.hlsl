// Both backends sample a redaction-masked picture in pixel coordinates. Windows embeds
// the bytecode (Compile-CaptureShaders.ps1 -StudioMagnify); macOS uses the Metal entry.
#ifdef __METAL_VERSION__
#include <metal_stdlib>
using namespace metal;
using Picture = texture2d<float, access::sample>;

float4 samplePicture(Picture picture, float2 pixel)
{
    constexpr sampler linearClamp(coord::pixel, filter::linear, address::clamp_to_edge);
    return picture.sample(linearClamp, pixel);
}
#else
typedef Texture2D<float4> Picture;
Picture Source : register(t0);
SamplerState LinearClamp : register(s0);
cbuffer Constants : register(b0)
{
    float4 Lens;
    float4 Options;
};

float4 samplePicture(Picture picture, float2 pixel)
{
    return picture.SampleLevel(LinearClamp, pixel * Options.zw, 0);
}
#endif

// The inner 76% of the radius stays undistorted. See shared/screenshot/fixtures/magnify.
float4 lensPixel(Picture picture, float2 offset, float4 lens, float glass, float opacity)
{
    float radius = lens.z;
    float r = length(offset) / radius;
    float inset = (1.0f - r) * radius;
    float coverage = saturate(0.5f + inset);
    float4 color = float4(0, 0, 0, 0);
    if (coverage > 0.0f)
    {
        float edge = glass * saturate((r - 0.76f) / 0.24f);
        float bend = edge * edge;
        float scale = (1.0f - 0.095f * bend) / lens.w;
        float fringe = 0.009f * bend / lens.w;
        color = samplePicture(picture, lens.xy + offset * scale);
        if (fringe > 0.0f)
        {
            color.r = min(color.a, samplePicture(picture, lens.xy + offset * (scale + fringe)).r);
            color.b = min(color.a, samplePicture(picture, lens.xy + offset * (scale - fringe)).b);
            float light = -dot(float2(0.6f, 0.8f), offset) / radius;
            float bevel = (0.24f * light - 0.10f) * saturate((r - 0.90f) / 0.10f);
            float4 shade = bevel > 0.0f ? float4(1, 1, 1, 1) : float4(18, 27, 44, 255) / 255.0f;
            color += (shade - color) * abs(bevel);
            float glint = saturate(1.0f - abs(inset / max(1.25f, radius * 0.012f) - 0.65f));
            color += (float4(245, 250, 255, 255) / 255.0f - color) * glint * (0.42f + 0.4f * abs(light));
        }
        color *= coverage;
    }
    float shadow = saturate((1.16f - r) / 0.16f);
    color.a += (1.0f - coverage) * (0.28f + 0.12f * offset.y / radius) * shadow * shadow;
    return color * opacity;
}

#ifdef __METAL_VERSION__
kernel void studioMagnify(Picture picture [[texture(0)]], texture2d<float, access::write> result [[texture(1)]],
                          constant float4 &lens [[buffer(0)]], constant float4 &options [[buffer(1)]],
                          uint2 pos [[thread_position_in_grid]])
{
    if (pos.x >= result.get_width() || pos.y >= result.get_height()) return;
    float2 offset = float2(pos) + 0.5f - options.zw;
    result.write(lensPixel(picture, offset, lens, options.x, options.y), pos);
}
#else
float4 PSMain(float4 position : SV_Position) : SV_Target
{
    return lensPixel(Source, position.xy - Lens.xy, Lens, Options.x, Options.y);
}
#endif
