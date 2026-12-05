// FP16 scRGB (premultiplied, linear, 1.0 = 80 nits) to premultiplied sRGB for a BGRA8 render target.
// Same math as ScRgbConverter.ConvertRow, which the tests use as the reference. After editing, run
// windows/tools/Compile-CaptureShaders.ps1 to regenerate ScRgbToSdrShaders.g.cs.

cbuffer Constants : register(b0)
{
    float InverseSdrWhiteScale;
    float3 Padding;
};

Texture2D<float4> Source : register(t0);

float4 VSMain(uint id : SV_VertexID) : SV_Position
{
    // One triangle that covers the viewport.
    float2 uv = float2((id << 1) & 2, id & 2);
    return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
}

float3 EncodeSrgb(float3 linearValue)
{
    // saturate maps NaN and negatives to 0 and clips values above SDR white.
    float3 x = saturate(linearValue);
    return x <= 0.0031308 ? x * 12.92 : 1.055 * pow(x, 1.0 / 2.4) - 0.055;
}

float4 PSMain(float4 position : SV_Position) : SV_Target
{
    float4 pixel = Source.Load(int3(position.xy, 0));
    float alpha = pixel.a;
    if (alpha >= 1)
    {
        return float4(EncodeSrgb(pixel.rgb * InverseSdrWhiteScale), 1);
    }

    if (alpha > 0)
    {
        return float4(EncodeSrgb(pixel.rgb / alpha * InverseSdrWhiteScale) * alpha, alpha);
    }

    // Zero, negative or NaN alpha: fully transparent.
    return 0;
}
