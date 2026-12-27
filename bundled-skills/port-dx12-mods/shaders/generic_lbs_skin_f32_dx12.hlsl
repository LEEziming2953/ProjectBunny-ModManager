
struct Bone {
    float4 c0;
    float4 c1;
    float4 c2;
    float4 c3;
};
struct Vertex {
    float3 position;
    float3 normal;
    float4 tangent;
};
struct Influence {
    float4 weight;
    uint4 index;
};
Buffer<float> SourceVertices : register(t0);
StructuredBuffer<Influence> Influences : register(t1);
StructuredBuffer<Bone> Palette : register(t2);
RWStructuredBuffer<Vertex> Output : register(u0);

[numthreads(64, 1, 1)]
void main(uint3 thread : SV_DispatchThreadID) {
    uint floatCount = 0;
    SourceVertices.GetDimensions(floatCount);
    uint infCount = 0, infStride = 0;
    Influences.GetDimensions(infCount, infStride);
    uint count = min(floatCount / 10u, infCount);
    uint i = thread.x;
    if (i >= count) return;

    uint b = i * 10u;
    Vertex source;
    source.position = float3(SourceVertices[b], SourceVertices[b + 1u], SourceVertices[b + 2u]);
    source.normal   = float3(SourceVertices[b + 3u], SourceVertices[b + 4u], SourceVertices[b + 5u]);
    source.tangent  = float4(SourceVertices[b + 6u], SourceVertices[b + 7u], SourceVertices[b + 8u], SourceVertices[b + 9u]);

    uint paletteCount = 0, paletteStride = 0;
    Palette.GetDimensions(paletteCount, paletteStride);

    Influence skin = Influences[i];
    float3x3 skinTransform = 0;
    float3 translation = 0;
    [unroll]
    for (uint j = 0; j < 4; ++j) {
        uint boneIdx = skin.index[j];
        if (boneIdx >= paletteCount) boneIdx = 0;
        Bone bone = Palette[boneIdx];
        float3x3 rows = transpose(float3x3(bone.c0.xyz, bone.c1.xyz, bone.c2.xyz));
        skinTransform += skin.weight[j] * rows;
        translation += skin.weight[j] * bone.c3.xyz;
    }
    Vertex result;
    result.position = mul(skinTransform, source.position) + translation;
    result.normal = mul(skinTransform, source.normal);
    result.tangent = float4(mul(skinTransform, source.tangent.xyz), source.tangent.w);
    Output[i] = result;
}
