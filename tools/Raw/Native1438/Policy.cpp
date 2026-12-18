// The worker owns one LibRaw object at a time. Never link this AVX2 build
// into the UI. No cross-DLL struct offsets are required on the managed side.
#include <climits>
#include <cstring>
#include <omp.h>
#define LIBRAW_LIBRARY_BUILD
#include "libraw/libraw.h"

static_assert(sizeof(void*) == 8 && LIBRAW_AHD_TILE == 256 &&
              LIBRAW_VERSION == LIBRAW_MAKE_VERSION(0,22,3), "unexpected ABI");
namespace {
bool losslessNikon(const libraw_internal_data_t& d) {
    // See NikonDecompressor.cpp. Verify the actual lossless table marker
    // as well as the camera tag. Restore the caller's cursor before unpack.
    auto *stream = d.internal_data.input;
    auto offset = d.unpacker_data.meta_offset;
    if (!stream || offset <= 0 || offset >= stream->size()) return false;
    auto saved = stream->tell();
    if (saved < 0 || stream->seek(offset, SEEK_SET)) return false;
    int marker = stream->get_char();
    return !stream->seek(saved, SEEK_SET) && marker == 0x46;
}

// -1: reopen through the original engine, 0: LibRaw unpack,
//  1: request RawSpeed3 (LibRaw may still fall back, see bv_used),
//  2: full-frame CPU only, non-mosaic LibRaw unpack (bv_used must be 0).
int selectDecoder(libraw_data_t *p) {
    if (!p || !p->parent_class || !(p->progress_flags & LIBRAW_PROGRESS_IDENTIFY) ||
        (p->progress_flags & LIBRAW_PROGRESS_LOAD_RAW)) return -1;
    p->rawparams.use_rawspeed = 0;
    auto *raw = static_cast<LibRaw*>(p->parent_class);
    const auto& d = *raw->get_internal_data_pointer();
    const auto& u = d.unpacker_data;
    const auto& id = p->idata;
    const auto& s = p->sizes;
    const char *decoder = raw->unpack_function_name();
    if (!decoder || id.raw_count != 1 || id.colors != 3 ||
        !s.width || !s.height || int(s.left_margin)+s.width > s.raw_width ||
        int(s.top_margin)+s.height > s.raw_height) return -1;
    auto matches = [&](unsigned maker, const char *model, int w, int h, int bits) {
        return id.maker_index == maker &&
               !std::strncmp(id.normalized_model, model, sizeof(id.normalized_model)) &&
               s.raw_width == w && s.raw_height == h && u.tiff_bps == unsigned(bits);
    };
    bool origin = !s.left_margin && !s.top_margin && s.height == s.raw_height;
    // These three-sample layouts have no Bayer plane. Keep the qualified
    // orientation and strip/tile geometry, and never request RawSpeed or AHD.
    if (!id.filters) {
        if (!origin || s.width != s.raw_width || s.iwidth != s.width || s.iheight != s.height ||
            u.tiff_samples != 3 || u.tiff_sampleformat != 0 || d.internal_output_params.zero_is_bad ||
            std::strncmp(id.cdesc, "RGBG", sizeof(id.cdesc))) return -1;
        if (matches(LIBRAW_CAMERAMAKER_Canon, "EOS 7D", 2592, 1728, 15) &&
            !id.dng_version && !s.flip && u.tiff_compress == 6 &&
            u.tile_width == INT_MAX && u.tile_length == INT_MAX &&
            !std::strcmp(decoder, "canon_sraw_load_raw()")) return 2;
        if (matches(LIBRAW_CAMERAMAKER_Apple, "iPhone13,3 back camera", 4032, 3024, 12) &&
            id.dng_version == 0x01040000 && s.flip == 6 && u.tiff_compress == 7 &&
            u.tile_width == 504 && u.tile_length == 378 &&
            !std::strcmp(decoder, "lossless_dng_load_raw()")) return 2;
        return -1;
    }
    // Qualify the Bayer plane and its exact decoder. DNG is a container.
    if (id.dng_version) {
        if (!origin || u.tiff_samples != 1 || u.tiff_compress != 7 || u.tiff_sampleformat != 0 ||
            std::strcmp(decoder, "lossless_dng_load_raw()")) return -1;
        if (matches(LIBRAW_CAMERAMAKER_Ricoh, "GR", 4960, 3280, 12) &&
            id.dng_version == 0x01010000 && id.filters == 0xb4b4b4b4u && s.width == 4944) return 0;
        if (matches(LIBRAW_CAMERAMAKER_Google, "Pixel 7 Pro", 3882, 2924, 16) &&
            id.dng_version == 0x01040000 && id.filters == 0x1e1e1e1eu && s.width == 3882 &&
            u.tile_width == 256 && u.tile_length == 256) return 0;
        return -1;
    }
    if (origin && id.filters == 0xb4b4b4b4u) {
        if (matches(LIBRAW_CAMERAMAKER_Olympus, "E-M1 Mark II", 5240, 3912, 12) &&
            s.width == 5240 && u.tiff_compress == 1 && p->makernotes.olympus.ValidBits == 12 &&
            !std::strcmp(decoder, "olympus_load_raw()")) return 0;
        if (matches(LIBRAW_CAMERAMAKER_Panasonic, "DC-G9", 5264, 3912, 12) &&
            s.width == 5220 && u.pana_encoding == 4 && u.pana_bpp == 12 &&
            p->makernotes.panasonic.Compression == 34316 &&
            !std::strcmp(decoder, "panasonic_load_raw()")) return 0;
    }
    if (id.filters != 0xb4b4b4b4u && id.filters != 0x4b4b4b4bu) return -1;
    if (matches(LIBRAW_CAMERAMAKER_Sony, "ILCE-7M3", 6048, 4024, 14) &&
        ((u.tiff_compress == 32767 && !std::strcmp(decoder, "sony_arw2_load_raw()")) ||
         (u.tiff_compress == 1 && !std::strcmp(decoder, "unpacked_load_raw()"))))
        return 0; // RawSpeed3 changes compressed Sony values.
    if (matches(LIBRAW_CAMERAMAKER_Canon, "EOS R7", 7128, 4732, 14) &&
        !std::strcmp(decoder, "crxLoadRaw()")) return 0;
    bool cr2 = matches(LIBRAW_CAMERAMAKER_Canon, "EOS 7D", 5360, 3516, 14) &&
        u.tiff_compress == 6 && !std::strcmp(decoder, "lossless_jpeg_load_raw()");
    bool nef = (matches(LIBRAW_CAMERAMAKER_Nikon, "D850", 8288, 5520, 12) ||
                matches(LIBRAW_CAMERAMAKER_Nikon, "Z 6", 6064, 4040, 14)) &&
        u.tiff_compress == 34713 && p->makernotes.nikon.NEFCompression == 3 &&
        !std::strcmp(decoder, "nikon_load_raw()") && losslessNikon(d);
    if (!nef && !cr2) return -1;
    p->rawparams.use_rawspeed = LIBRAW_RAWSPEEDV3_USE | LIBRAW_RAWSPEEDV3_FAILONUNKNOWN;
    return 1;
}
}
extern "C" {
__declspec(dllexport) int bv_abi() {
    return libraw_versionNumber() == LIBRAW_VERSION &&
           (libraw_capabilities() & LIBRAW_CAPS_RAWSPEED3) ? 1438 : 0;
}
__declspec(dllexport) int bv_lanes(int lanes) {
    if (lanes < 1 || lanes > omp_get_num_procs() || lanes > omp_get_thread_limit()) return -1;
    omp_set_dynamic(0);
    omp_set_num_threads(lanes);
    return omp_get_max_threads();
}
__declspec(dllexport) int bv_setup(libraw_data_t *p, int lanes, int reserved) {
    if (!p || reserved || bv_lanes(lanes) < 1) return -1;
    p->params.use_camera_wb = 1;
    p->params.highlight = 0;
    p->params.output_color = 1;
    p->params.output_bps = 8;
    p->params.gamm[0] = 1.f / 2.4f;
    p->params.gamm[1] = 12.92f;
    p->rawparams.use_rawspeed = 0;
    return omp_get_max_threads();
}
__declspec(dllexport) int bv_select(libraw_data_t *p) {
    try { return selectDecoder(p); } catch (...) { return -1; }
}
__declspec(dllexport) int bv_used(libraw_data_t *p) {
    return p && (p->process_warnings & LIBRAW_WARN_RAWSPEED3_PROCESSED) != 0;
}
}
