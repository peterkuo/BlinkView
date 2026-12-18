// GPU arithmetic follows the CPU reference's operation order. Supply the
// actual camera matrix and transfer table from the instrumented LibRaw.
typedef unsigned short U;
struct Profile {
    float curve[65536];
    float matrix[3][4];
};
__device__ int bounded(int x) { return max(0,min(65535,x)); }
__device__ short3 lab(const Profile *profile, int r, int g, int b) {
    float v[3];
    #pragma unroll
    for (int channel=0; channel<3; channel++) {
        const float *row = profile->matrix[channel];
        float f = ((0.5f + r*row[0]) + g*row[1]) + b*row[2];
        v[channel] = profile->curve[bounded((int)f)];
    }
    return make_short3((short)((116.f*v[1]-16.f)*64.f),
                       (short)((v[0]-v[1])*32000.f),
                       (short)((v[1]-v[2])*12800.f));
}
extern "C" __global__ void checkLab(const Profile *t, const ushort3 *rgb, short3 *out, int n) {
    int index = blockIdx.x*blockDim.x + threadIdx.x;
    if (index >= n) return;
    ushort3 p = rgb[index];
    out[index] = lab(t,p.x,p.y,p.z);
}
