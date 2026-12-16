#ifndef CAMERA_PLUS_URP_UNLIT_INCLUDED
#define CAMERA_PLUS_URP_UNLIT_INCLUDED
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
float4 _MainTex_ST;
float4 _Color;
float4 _Offset;
float _Threshold;
float _ClearAlpha;
float _IsVRCameraOnly;
// Set per camera by a command buffer; unlike material properties this also works in multipass XR.
float _CameraPlusIsVRCamera;
struct Attributes
{
    float4 positionOS : POSITION;
    float2 uv : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};
struct Varyings
{
    float4 positionCS : SV_POSITION;
    float2 uv : TEXCOORD0;
    float3 positionWS : TEXCOORD1;
    UNITY_VERTEX_OUTPUT_STEREO
};
Varyings CameraPlusVert(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
    output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
    output.uv = TRANSFORM_TEX(input.uv, _MainTex);
    return output;
}
half4 CameraPlusPreview(Varyings input) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    if (_IsVRCameraOnly > 0.5) clip(_CameraPlusIsVRCamera - 0.5);
    return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * _Color;
}
half4 CameraPlusSpout(Varyings input, out float depth : SV_Depth) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    // Move the depth only as far as the floor along this pixel's view ray.
    // Anything closer than that intersection still passes in front of Spout.
    const float floorY = 0.01;
    depth = input.positionCS.z;
    if (input.positionWS.y <= floorY)
    {
        float3 towardCamera = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 nearWS = input.positionWS + towardCamera *
            max(0.0, -TransformWorldToView(input.positionWS).z - _ProjectionParams.y) /
            max(dot(towardCamera, -GetViewForwardDir()), 1e-5);
        float fraction = nearWS.y > floorY
            ? saturate((floorY - input.positionWS.y) / max(nearWS.y - input.positionWS.y, 1e-6))
            : 1.0;
        float4 floorCS = TransformWorldToHClip(lerp(input.positionWS, nearWS, fraction));
        float ndc = floorCS.z / floorCS.w;
        #if UNITY_REVERSED_Z
            depth = saturate(ndc);
        #else
            depth = saturate((ndc - UNITY_NEAR_CLIP_VALUE) / (1.0 - UNITY_NEAR_CLIP_VALUE));
        #endif
    }
    float2 uv = input.uv + _Offset.xy;
    clip(uv); clip(1 - uv);
    half4 color = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv);
    if (_Threshold >= 1)
    {
        if (!any(color != 0)) discard;
        color.a = 1;
    }
    if (_ClearAlpha > 0.5)
    {
        clip(color.a - _Threshold);
        return 0;
    }
    return color;
}
#endif
