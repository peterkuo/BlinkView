#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include "webp/decode.h"
#include "webp/demux.h"

#ifdef _WIN32
#define BV_EXPORT __declspec(dllexport)
#else
#define BV_EXPORT
#endif

#define BV_WEBP_ABI 1458

BV_EXPORT int32_t bv_webp_abi(void) {
    return BV_WEBP_ABI;
}

BV_EXPORT int32_t bv_webp_decode_static(
    const uint8_t* data,
    size_t len,
    int32_t max_edge,
    int32_t* out_w,
    int32_t* out_h,
    uint8_t** out_bgra,
    size_t* out_len
) {
    if (!data || len == 0 || !out_w || !out_h || !out_bgra || !out_len) return -1;
    WebPDecoderConfig config;
    if (!WebPInitDecoderConfig(&config)) return -2;
    if (WebPGetFeatures(data, len, &config.input) != VP8_STATUS_OK) return -3;
    int w = config.input.width;
    int h = config.input.height;
    if (w <= 0 || h <= 0) return -4;
    if (max_edge > 0 && (w > max_edge || h > max_edge)) {
        if (w >= h) {
            h = (int)((int64_t)h * max_edge / w);
            w = max_edge;
        } else {
            w = (int)((int64_t)w * max_edge / h);
            h = max_edge;
        }
        if (w < 1) w = 1;
        if (h < 1) h = 1;
        config.options.use_scaling = 1;
        config.options.scaled_width = w;
        config.options.scaled_height = h;
    }
    config.output.colorspace = MODE_bgrA;
    size_t stride = (size_t)w * 4;
    size_t buf_len = stride * (size_t)h;
    uint8_t* buf = (uint8_t*)malloc(buf_len);
    if (!buf) return -5;
    config.output.u.RGBA.rgba = buf;
    config.output.u.RGBA.stride = (int)stride;
    config.output.u.RGBA.size = buf_len;
    config.output.is_external_memory = 1;
    VP8StatusCode st = WebPDecode(data, len, &config);
    WebPFreeDecBuffer(&config.output);
    if (st != VP8_STATUS_OK) {
        free(buf);
        return -(10 + (int32_t)st);
    }
    *out_w = w;
    *out_h = h;
    *out_bgra = buf;
    *out_len = buf_len;
    return 0;
}

BV_EXPORT void bv_webp_free(void* ptr) {
    if (ptr) free(ptr);
}

typedef struct {
    WebPAnimDecoder* dec;
    uint8_t* copy;
    int prev_ts;
} BvWebpAnim;

BV_EXPORT void* bv_webp_anim_open(
    const uint8_t* data,
    size_t len,
    int32_t* out_w,
    int32_t* out_h,
    int32_t* out_frames,
    int32_t* out_loops
) {
    if (!data || len == 0 || !out_w || !out_h || !out_frames || !out_loops) return NULL;
    uint8_t* copy = (uint8_t*)malloc(len);
    if (!copy) return NULL;
    memcpy(copy, data, len);
    WebPData wd;
    wd.bytes = copy;
    wd.size = len;
    WebPAnimDecoderOptions opts;
    if (!WebPAnimDecoderOptionsInit(&opts)) { free(copy); return NULL; }
    opts.color_mode = MODE_bgrA;
    opts.use_threads = 0;
    WebPAnimDecoder* dec = WebPAnimDecoderNew(&wd, &opts);
    if (!dec) { free(copy); return NULL; }
    WebPAnimInfo info;
    if (!WebPAnimDecoderGetInfo(dec, &info)) {
        WebPAnimDecoderDelete(dec);
        free(copy);
        return NULL;
    }
    BvWebpAnim* h = (BvWebpAnim*)malloc(sizeof(BvWebpAnim));
    if (!h) {
        WebPAnimDecoderDelete(dec);
        free(copy);
        return NULL;
    }
    h->dec = dec;
    h->copy = copy;
    h->prev_ts = 0;
    *out_w = (int32_t)info.canvas_width;
    *out_h = (int32_t)info.canvas_height;
    *out_frames = (int32_t)info.frame_count;
    *out_loops = (int32_t)info.loop_count;
    return h;
}

BV_EXPORT int32_t bv_webp_anim_next(
    void* handle,
    const uint8_t** out_bgra,
    int32_t* out_duration_ms
) {
    BvWebpAnim* h = (BvWebpAnim*)handle;
    if (!h || !h->dec || !out_bgra || !out_duration_ms) return -1;
    if (!WebPAnimDecoderHasMoreFrames(h->dec)) return 0;
    uint8_t* buf = NULL;
    int ts = 0;
    if (!WebPAnimDecoderGetNext(h->dec, &buf, &ts)) return -2;
    int dur = ts - h->prev_ts;
    h->prev_ts = ts;
    if (dur < 0) dur = 0;
    *out_bgra = buf;
    *out_duration_ms = dur;
    return 1;
}

BV_EXPORT void bv_webp_anim_close(void* handle) {
    BvWebpAnim* h = (BvWebpAnim*)handle;
    if (!h) return;
    if (h->dec) WebPAnimDecoderDelete(h->dec);
    if (h->copy) free(h->copy);
    free(h);
}
