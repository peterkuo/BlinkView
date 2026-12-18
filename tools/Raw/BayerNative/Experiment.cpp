// Test-only C ABI additions for a separate build of LibRaw. No C++ objects
// cross the DLL boundary. Keep tuning local to the test child.
#include <omp.h>
#include "libraw/libraw.h"
#ifdef BV_TILE
static_assert(LIBRAW_AHD_TILE == BV_TILE, "incorrect build overlay");
#endif
extern "C" {
__declspec(dllexport) int bv_setup(libraw_data_t *p,int lanes,int rs3) {
    if (!p || lanes < 1 || lanes > 256) return -1;
    omp_set_dynamic(0);
    omp_set_num_threads(lanes);
    p->params.use_camera_wb=1;
    p->params.highlight=0;
    p->params.output_color=1;
    p->params.output_bps=8;
    p->params.gamm[0]=1.f/2.4f;
    p->params.gamm[1]=12.92f;
    p->rawparams.use_rawspeed=rs3 ? (LIBRAW_RAWSPEEDV3_USE|LIBRAW_RAWSPEEDV3_FAILONUNKNOWN) : 0;
    return omp_get_max_threads();
}
__declspec(dllexport) int bv_used(libraw_data_t *p) {
    return (p->process_warnings & LIBRAW_WARN_RAWSPEED3_PROCESSED)!=0;
}
}
