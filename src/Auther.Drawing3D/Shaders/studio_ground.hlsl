cbuffer GroundConstants : register(b0)
{
    float4x4 WorldViewProj;
    float4 GroundTint;
    float4 ShadowTint;
};

struct VSInput
{
    float3 Position : POSITION;
    float2 UV       : TEXCOORD0;
};

struct PSInput
{
    float4 Position : SV_POSITION;
    float2 UV       : TEXCOORD0;
};

PSInput VSMain(VSInput input)
{
    PSInput output;
    output.Position = mul(float4(input.Position, 1.0f), WorldViewProj);
    output.UV = input.UV;
    return output;
}

float4 PSMain(PSInput input) : SV_TARGET
{
    float2 centered = (input.UV - 0.5f) * 2.0f;
    float dist = length(centered);
    float contactShadow = exp(-dist * dist * 3.2f) * 0.42f;
    float radialFade = saturate(1.0f - smoothstep(0.45f, 1.0f, dist));
    float3 color = lerp(GroundTint.rgb, ShadowTint.rgb, contactShadow);
    return float4(color, radialFade * 0.65f);
}
