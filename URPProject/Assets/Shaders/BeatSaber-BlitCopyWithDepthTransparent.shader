// Unity built-in shader source. Copyright (c) 2016 Unity Technologies. MIT license (see license.txt)

Shader "BeatSaber/BlitCopyWithDepthTransparent" {
    Properties
    {
        _MainTex ("Texture", any) = "" {}
        _Color("Multiplicative color", Color) = (1.0, 1.0, 1.0, 1.0)
        [MaterialToggle] _IsVRCameraOnly ("Is VR Camera Only", Float) = 1
        [HideInInspector] _CullMode ("_CullMode", Float) = 2.0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Cull [_CullMode] ZWrite Off ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex CameraPlusVert
            #pragma fragment CameraPlusPreview
            #pragma multi_compile_instancing
            #include "CameraPlusUrpUnlit.hlsl"
            ENDHLSL
        }
    }
    Fallback Off
}
