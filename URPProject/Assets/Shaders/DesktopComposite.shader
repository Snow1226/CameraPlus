Shader "Hidden/CameraPlus/DesktopComposite"
{
    Properties { _MainTex ("Texture", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        HLSLINCLUDE
        #include "UnityCG.cginc"
        sampler2D _MainTex;
        float _Progress, _Wipe, _Aspect, _Threshold, _FlipY;
        float4 _Center, _Offset;
        struct Varyings { float4 position : SV_POSITION; float2 uv : TEXCOORD0; };
        Varyings Vert(uint id : SV_VertexID)
        {
            Varyings o;
            o.uv = float2((id << 1) & 2, id & 2);
            o.position = float4(o.uv * 2 - 1, 0, 1);
            o.uv.y = lerp(o.uv.y, 1 - o.uv.y, _FlipY);
            return o;
        }
        float4 Composite(Varyings i) : SV_Target
        {
            if (_Progress > 0)
            {
                if (_Wipe < 0.5)
                {
                    float2 p = i.uv - float2(0.5 + _Center.x, 0.5 - _Center.y);
                    p.x *= _Aspect;
                    clip(1 - _Progress - length(p));
                }
                else if (_Wipe < 1.5) clip(i.uv.x - _Progress);
                else if (_Wipe < 2.5) clip(1 - _Progress - i.uv.x);
                else if (_Wipe < 3.5) clip(1 - _Progress - i.uv.y);
                else clip(i.uv.y - _Progress);
            }
            // Desktop camera RGB is opaque even when URP leaves the alpha channel at zero.
            return float4(tex2D(_MainTex, i.uv).rgb, 1);
        }
        float4 Overlay(Varyings i) : SV_Target
        {
            float2 uv = i.uv + _Offset.xy;
            clip(uv); clip(1 - uv);
            float4 color = tex2D(_MainTex, uv);
            if (_Threshold >= 1)
            {
                if (!any(color != 0)) discard;
                color.a = 1;
            }
            return color;
        }
        ENDHLSL
        Pass
        {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Composite
            ENDHLSL
        }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Overlay
            ENDHLSL
        }
    }
}
