Shader "Hidden/CameraPlus/SpoutComposite"
{
    Properties
    {
        _MainTex ("Camera", 2D) = "black" {}
        _OverlayTex ("Spout", 2D) = "black" {}
        _Threshold ("Alpha threshold", Range(0,1)) = 0.99
        _OverlayScale ("Overlay UV scale", Vector) = (1,1,0,0)
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"
            sampler2D _MainTex, _OverlayTex;
            float _Threshold;
            float4 _OverlayScale;
            float4 Frag(v2f_img input) : SV_Target
            {
                float4 background = tex2D(_MainTex, input.uv);
                // Preserve the old CanvasScaler height fit instead of stretching the avatar to the camera rectangle.
                float2 overlayUV = (input.uv - 0.5) * _OverlayScale.xy + 0.5;
                if (any(overlayUV < 0) || any(overlayUV > 1)) return background;
                float4 foreground = tex2D(_OverlayTex, overlayUV);
                // Built-in used separate alpha-clear and RGB blend passes.
                bool useAlpha = _Threshold < 1;
                bool nonzero = any(foreground != 0);
                float alpha = useAlpha ? foreground.a : (nonzero ? 1 : 0);
                bool clearAlpha = useAlpha ? foreground.a >= _Threshold : nonzero;
                return float4(lerp(background.rgb, foreground.rgb, alpha), clearAlpha ? 0 : background.a);
            }
            ENDCG
        }
    }
}
