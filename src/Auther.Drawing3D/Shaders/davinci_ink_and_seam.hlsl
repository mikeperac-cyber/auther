cbuffer SceneConstants : register(b0)
{
    float4x4 WorldViewProj;
    float4x4 World;
    float4 CameraPos;
    float4 LightDir;
    float4 BaseColor;
    float4 InkColor;
    float4 HighlightParams; // x = selected (0/1), y = seamStrength, z = time, w = explode
};

struct VSInput
{
    float3 Position : POSITION;
    float3 Normal   : NORMAL;
    float2 UV       : TEXCOORD0;
};

struct PSInput
{
    float4 Position : SV_POSITION;
    float3 WorldPos : TEXCOORD0;
    float3 WorldNormal : TEXCOORD1;
    float2 UV       : TEXCOORD2;
};

PSInput VSMain(VSInput input)
{
    PSInput output;
    float4 worldPos = mul(float4(input.Position, 1.0f), World);
    output.WorldPos = worldPos.xyz;
    output.WorldNormal = normalize(mul(float4(input.Normal, 0.0f), World).xyz);
    output.Position = mul(float4(input.Position, 1.0f), WorldViewProj);
    output.UV = input.UV;
    return output;
}

float4 PSMain(PSInput input) : SV_TARGET
{
    float3 N = normalize(input.WorldNormal);
    float3 V = normalize(CameraPos.xyz - input.WorldPos);
    float3 L = normalize(-LightDir.xyz);

    // Warm studio parchment key + cool sky fill
    float ndotl = saturate(dot(N, L));
    float wrapDiff = saturate((dot(N, L) + 0.35f) / 1.35f);
    float3 keyColor = float3(1.0f, 0.97f, 0.92f) * wrapDiff * 0.85f;
    float3 fillColor = float3(0.84f, 0.89f, 0.96f) * (0.28f + 0.22f * saturate(N.y * 0.5f + 0.5f));

    // DaVinci ink silhouette & crease detection via Fresnel + screen-space normal derivatives
    float fresnel = pow(1.0f - saturate(dot(N, V)), 2.6f);
    float3 dNdx = ddx(N);
    float3 dNdy = ddy(N);
    float seam = saturate((length(dNdx) + length(dNdy)) * (1.8f + HighlightParams.y));
    float inkMask = saturate(smoothstep(0.42f, 0.72f, fresnel) + smoothstep(0.35f, 0.75f, seam) * 0.85f);

    float3 lit = BaseColor.rgb * (keyColor + fillColor);
    if (HighlightParams.x > 0.5f)
    {
        lit = lerp(lit, float3(0.22f, 0.52f, 0.98f), 0.28f);
    }

    float3 finalColor = lerp(lit, InkColor.rgb, inkMask * 0.88f);
    return float4(finalColor, BaseColor.a);
}
