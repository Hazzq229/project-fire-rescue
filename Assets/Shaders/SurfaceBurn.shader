Shader "Fire Rescue/Surface Burn"
{
    Properties
    {
        _BurnTex ("Burn Texture", 2D) = "white" {}
        _Amount ("Burn Amount", Range(0, 1)) = 0
        _Size ("Texture Size", Float) = 3
        _Center ("Center", Vector) = (0,0,0,0)
        _Radius ("Radius", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-10" "RenderType"="Transparent" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Offset -1, -1
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BurnTex);
            SAMPLER(sampler_BurnTex);
            CBUFFER_START(UnityPerMaterial)
                float4x4 _BurnPose;
                float4x4 _BurnNormal;
                float4 _Center;
                float _Radius;
                float _Size;
                float _Amount;
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 world : TEXCOORD0;
                float3 normal : TEXCOORD1;
            };

            Varyings Vert(float3 position : POSITION, float3 normal : NORMAL)
            {
                Varyings output;
                output.world = mul(_BurnPose, float4(position, 1)).xyz;
                output.positionCS = TransformObjectToHClip(position);
                output.normal = normalize(mul((float3x3)_BurnNormal, normal));
                return output;
            }

            float Hash(float2 cell)
            {
                float3 p = frac(cell.xyx * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float Noise(float2 coords)
            {
                float2 cell = floor(coords);
                float2 f = frac(coords);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash(cell), Hash(cell + float2(1, 0)), f.x),
                            lerp(Hash(cell + float2(0, 1)), Hash(cell + 1), f.x), f.y);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 p = input.world - _Center.xyz;
                float3 n = abs(input.normal);
                float2 uv = n.y > max(n.x, n.z) ? p.xz : (n.x > n.z ? p.zy : p.xy);
                // Keep the same two flat shades wherever neighboring stamps overlap.
                float2 surface = input.world.xz + input.world.y * float2(0.73, 0.91);
                float broad = Noise(surface * 3.4 / _Size);
                float2 stamp = uv / _Size;

                float coverage = 1;
                if (_Radius > 0)
                {
                    float2 seed = _Center.xz + _Center.y * 0.47;
                    float sine, cosine;
                    sincos(Hash(seed) * 6.2831853, sine, cosine);
                    float2 drift = float2(Hash(seed + 3.7), Hash(seed + 9.1)) - 0.5;
                    float2 offset = drift * min(_Radius, _Size * 0.5) * 0.55;
                    stamp = mul(float2x2(cosine, -sine, sine, cosine), (uv - offset) / _Size);
                    stamp *= lerp(0.88, 1.38, Hash(seed + 17));
                    float edge = length(p) / _Radius + (broad - 0.5) * 0.36;
                    coverage = 1 - smoothstep(0.74, 0.78, edge);
                }

                half mask = SAMPLE_TEXTURE2D(_BurnTex, sampler_BurnTex, stamp + 0.5).a;
                half3 charcoal = half3(0.035, 0.026, 0.037);
                half3 ash = half3(0.088, 0.064, 0.072);
                half3 color = lerp(charcoal, ash, smoothstep(0.52, 0.55, broad));
                return half4(color, _Amount * coverage * smoothstep(0.22, 0.32, mask));
            }
            ENDHLSL
        }
    }
}
