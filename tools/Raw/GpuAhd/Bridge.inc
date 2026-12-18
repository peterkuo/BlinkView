// Injected in the experimental translation unit only. The benchmark
// processes one frame at a time. No pointers survive the child process.
static_assert(LIBRAW_AHD_TILE == 256, "wrong AHD object set");
static float *bvCurve, *bvMatrix;
typedef int (*BvHook)(int, void *, int, int, unsigned, float *, float *);
static BvHook bvHook;
struct BvLabAccess : LibRaw { using LibRaw::cielab; };
extern "C" __declspec(dllexport) void bv_hook(BvHook cb) { bvHook = cb; }
extern "C" __declspec(dllexport) int bv_lab(libraw_data_t *data, ushort *rgb,
    short *out, int n, float **lutOut, float **matrix) {
    auto instance = static_cast<LibRaw *>(data->parent_class);
    auto convert = &BvLabAccess::cielab;
    (instance->*convert)(nullptr,nullptr);
    *lutOut = bvCurve;
    *matrix = bvMatrix;
    for (int i=0; i<n; ++i) (instance->*convert)(rgb+3*i,out+3*i);
    return *lutOut && *matrix ? 1 : 0;
}
