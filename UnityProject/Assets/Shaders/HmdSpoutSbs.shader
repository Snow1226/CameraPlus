Shader "CameraPlus/HmdSpoutSbs"
{
    Properties
    {
        _MainTex ("Left | Right", 2D) = "black" {}
        _Threshold ("Alpha threshold", Range(0,1)) = 0.99
        _PanelDistance ("Depth", Float) = 0.5
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off
        ZTest LEqual
        CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _MainTex;
        float4 _MainTex_TexelSize;
        float _Threshold, _PanelDistance;

        float4 _HmdRotationL, _HmdRotationR;
        float4 _HmdProjectionL, _HmdProjectionR;

        // VMCSpout writes a 16-bit signature and four signed-normalized quaternion
        // components into a transparent scanline. No CPU readback or frame queue.
        uint readWord(float2 start, int offset)
        {
            uint value = 0;
            [loop] for (int bit = 0; bit < 16; ++bit)
            {
                float2 uv = start + float2((offset + bit) * _MainTex_TexelSize.x, 0);
                value |= (uint)(tex2Dlod(_MainTex, float4(uv, 0, 0)).r > 0.5) << bit;
            }
            return value;
        }

        float3 rotateRay(float4 q, float3 v)
        {
            return v + 2 * cross(q.xyz, cross(q.xyz, v) + q.w * v);
        }

        float3 reproject(float2 uv, float eye)
        {
            float3 original = float3(uv, 1);
            float4 current = eye < 0.5 ? _HmdRotationL : _HmdRotationR;
            if (dot(current, current) < 0.9 || _MainTex_TexelSize.z < 160) return original;
            float2 start = float2(eye * 0.5, 0) + abs(_MainTex_TexelSize.xy) * 0.5;
            if (readWord(start, 0) != 0xA6D3u)
            {
                start.y = 1 - start.y;
                if (readWord(start, 0) != 0xA6D3u) return original;
            }
            float4 source = float4(readWord(start, 16), readWord(start, 32),
                readWord(start, 48), readWord(start, 64)) * (2.0 / 65535.0) - 1;
            if (abs(dot(source, source) - 1) > 0.002) return original;
            source = normalize(source);
            // Avoid large jumps when runtimes use different tracking origins.
            if (abs(dot(source, current)) < 0.965926) return original;
            float4 p = eye < 0.5 ? _HmdProjectionL : _HmdProjectionR;
            float3 ray = float3((2 * uv - 1 + p.zw) / p.xy, 1);
            ray = rotateRay(float4(-source.xyz, source.w), rotateRay(current, ray));
            return float3((ray.xy * p.xy + (1 - p.zw) * ray.z) * 0.5, ray.z);
        }

        struct InputVertex
        {
            float4 vertex : POSITION;
            float2 uv : TEXCOORD0;
            #if defined(HMD_SBS_ARRAY)
                uint instance : SV_InstanceID;
            #endif
        };
        struct Varyings
        {
            float4 vertex : SV_POSITION;
            float3 uv : TEXCOORD0;
            float eye : TEXCOORD1;
            #if defined(HMD_SBS_ARRAY)
                uint slice : SV_RenderTargetArrayIndex;
            #endif
        };

        Varyings vert(InputVertex v)
        {
            Varyings o;
            UNITY_INITIALIZE_OUTPUT(Varyings, o);
            // Keep the SBS half and the XR render-target slice synchronized in a single draw.
            #if defined(HMD_SBS_ARRAY)
                uint eye = v.instance & 1u;
                o.slice = eye;
                o.eye = eye;
            #else
                o.eye = unity_StereoEyeIndex;
            #endif
            // The source already includes each eye's asymmetric projection and IPD.
            // Only use the panel depth for occlusion; applying parallax again would shift the image.
            o.vertex = mul(UNITY_MATRIX_P, float4(0, 0, -_PanelDistance, 1));
            o.vertex.xy = (v.uv * 2 - 1) * float2(1, _ProjectionParams.x) * o.vertex.w;
            o.uv = reproject(v.uv, o.eye);
            #if defined(HMD_DIRECT_SPOUT)
                // Klak normally flips the native D3D texture in its intermediate blit.
                o.uv.y = o.uv.z - o.uv.y;
            #endif
            return o;
        }

        fixed4 sampleEye(Varyings i)
        {
            // Clamp inside each half to prevent bilinear filtering across the SBS seam.
            clip(i.uv.z - 0.001);
            float2 uv = i.uv.xy / i.uv.z;
            clip(min(uv, 1 - uv));
            // Keep transparent metadata out of both alpha and RGB passes.
            if (uv.x < 162 * _MainTex_TexelSize.x && min(uv.y, 1 - uv.y) < 1.5 * abs(_MainTex_TexelSize.y))
                discard;
            float u = clamp(uv.x, _MainTex_TexelSize.x, 1 - _MainTex_TexelSize.x);
            float edge = 0.5 * abs(_MainTex_TexelSize.y);
            float v = clamp(uv.y, edge, 1 - edge);
            return tex2D(_MainTex, float2((u + i.eye) * 0.5, v));
        }

        fixed4 clearAlpha(Varyings i) : SV_Target
        {
            fixed4 c = sampleEye(i);
            if (_Threshold < 1) clip(c.a - _Threshold);
            else if (!any(c)) discard;
            return 0;
        }

        fixed4 colorPass(Varyings i) : SV_Target
        {
            fixed4 c = sampleEye(i);
            #if defined(HMD_DIRECT_SPOUT) && !defined(UNITY_COLORSPACE_GAMMA)
                c.rgb = GammaToLinearSpace(c.rgb);
            #endif
            if (_Threshold >= 1) c.a = any(c) ? 1 : 0;
            return c;
        }
        ENDCG

        // Match the desktop Spout alpha clear and RGB blend to avoid bloom on the avatar.
        Pass
        {
            ColorMask A
            ZWrite On
            Blend Off
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment clearAlpha
            #pragma multi_compile_local _ HMD_SBS_ARRAY
            #pragma multi_compile_local _ HMD_DIRECT_SPOUT
            ENDCG
        }
        Pass
        {
            ColorMask RGB
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment colorPass
            #pragma multi_compile _ UNITY_COLORSPACE_GAMMA
            #pragma multi_compile_local _ HMD_SBS_ARRAY
            #pragma multi_compile_local _ HMD_DIRECT_SPOUT
            ENDCG
        }
    }
}
