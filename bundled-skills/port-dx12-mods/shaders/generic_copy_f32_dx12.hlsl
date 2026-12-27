
Buffer<float> Src : register(t0);
RWBuffer<float> Dst : register(u0);

[numthreads(64, 1, 1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    uint count;
    Dst.GetDimensions(count);
    uint base = tid.x * 10u;
    if (base + 9u >= count) return;
    [unroll]
    for (uint i = 0u; i < 10u; ++i)
        Dst[base + i] = Src[base + i];
}
