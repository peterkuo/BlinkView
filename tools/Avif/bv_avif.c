#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include "avif/avif.h"

#ifdef _WIN32
#define BV_EXPORT __declspec(dllexport)
#else
#define BV_EXPORT
#endif

#define BV_AVIF_ABI 1460

avifResult avifImageScale(avifImage* image, uint32_t dstWidth, uint32_t dstHeight, avifDiagnostics* diag) {
    (void)image; (void)dstWidth; (void)dstHeight; (void)diag;
    return AVIF_RESULT_NOT_IMPLEMENTED;
}

avifResult avifImageScaleWithLimit(avifImage* image, uint32_t dstWidth, uint32_t dstHeight,
    uint32_t imageSizeLimit, uint32_t imageDimensionLimit, avifDiagnostics* diag) {
    (void)image; (void)dstWidth; (void)dstHeight; (void)imageSizeLimit; (void)imageDimensionLimit; (void)diag;
    return AVIF_RESULT_NOT_IMPLEMENTED;
}

BV_EXPORT int32_t bv_avif_abi(void) {
    return BV_AVIF_ABI;
}

static int32_t map_transform_to_exif(const avifImage* img) {
    // Map irot (angle*90 CCW) + imir (axis 0=vertical flip, 1=horizontal flip) to EXIF 1..8
    int rot = (img->transformFlags & AVIF_TRANSFORM_IROT) ? (img->irot.angle & 3) : 0;
    int has_mir = (img->transformFlags & AVIF_TRANSFORM_IMIR) ? 1 : 0;
    int axis = has_mir ? (img->imir.axis & 1) : -1;
    // In ISO/IEC 23008-12, irot is applied BEFORE imir.
    // irot angle: 0=0, 1=90 CCW (270 CW), 2=180, 3=270 CCW (90 CW).
    if (!has_mir) {
        if (rot == 0) return 1;
        if (rot == 1) return 8; // 270 CW
        if (rot == 2) return 3; // 180
        return 6;               // 90 CW
    }
    if (axis == 1) { // horizontal mirror after CCW rotation
        if (rot == 0) return 2;
        if (rot == 1) return 5;
        if (rot == 2) return 4;
        return 7;
    } else { // vertical mirror after CCW rotation
        if (rot == 0) return 4;
        if (rot == 1) return 7;
        if (rot == 2) return 2;
        return 5;
    }
}

BV_EXPORT int32_t bv_avif_decode(
    const uint8_t* data,
    size_t len,
    int32_t threads,
    int32_t* out_w,
    int32_t* out_h,
    uint8_t** out_bgra,
    size_t* out_len,
    uint8_t** out_icc,
    size_t* out_icc_len,
    int32_t* out_orient
) {
    if (!data || len == 0 || !out_w || !out_h || !out_bgra || !out_len || !out_icc || !out_icc_len || !out_orient)
        return -1;
    *out_w = 0; *out_h = 0; *out_bgra = NULL; *out_len = 0; *out_icc = NULL; *out_icc_len = 0; *out_orient = 1;

    avifDecoder* dec = avifDecoderCreate();
    if (!dec) return -2;
    dec->codecChoice = AVIF_CODEC_CHOICE_DAV1D;
    dec->maxThreads = (threads > 0 && threads <= 16) ? threads : 4;
    dec->strictFlags = AVIF_STRICT_DISABLED;
    dec->ignoreXMP = AVIF_TRUE;

    avifResult r = avifDecoderSetIOMemory(dec, data, len);
    if (r != AVIF_RESULT_OK) { avifDecoderDestroy(dec); return -3; }
    r = avifDecoderParse(dec);
    if (r != AVIF_RESULT_OK) { avifDecoderDestroy(dec); return -4; }
    r = avifDecoderNextImage(dec);
    if (r != AVIF_RESULT_OK) { avifDecoderDestroy(dec); return -5; }

    avifImage* src = dec->image;
    avifImage* view = NULL;
    if (src->transformFlags & AVIF_TRANSFORM_CLAP) {
        avifCropRect rect;
        avifDiagnostics diag;
        avifDiagnosticsClearError(&diag);
        if (avifCropRectConvertCleanApertureBox(&rect, &src->clap, src->width, src->height, src->yuvFormat, &diag)) {
            view = avifImageCreateEmpty();
            if (view && avifImageSetViewRect(view, src, &rect) == AVIF_RESULT_OK) {
                src = view;
            } else if (view) {
                avifImageDestroy(view);
                view = NULL;
            }
        }
    }

    int w = (int)src->width;
    int h = (int)src->height;
    if (w <= 0 || h <= 0 || (int64_t)w * h > 256LL * 1024 * 1024) {
        if (view) avifImageDestroy(view);
        avifDecoderDestroy(dec);
        return -6;
    }

    avifRGBImage rgb;
    avifRGBImageSetDefaults(&rgb, src);
    rgb.format = AVIF_RGB_FORMAT_BGRA;
    rgb.depth = 8;
    rgb.alphaPremultiplied = AVIF_TRUE;
    rgb.maxThreads = dec->maxThreads;

    size_t stride = (size_t)w * 4;
    size_t buf_len = stride * (size_t)h;
    uint8_t* buf = (uint8_t*)malloc(buf_len);
    if (!buf) {
        if (view) avifImageDestroy(view);
        avifDecoderDestroy(dec);
        return -7;
    }
    rgb.pixels = buf;
    rgb.rowBytes = (uint32_t)stride;

    r = avifImageYUVToRGB(src, &rgb);
    if (r != AVIF_RESULT_OK) {
        free(buf);
        if (view) avifImageDestroy(view);
        avifDecoderDestroy(dec);
        return -8;
    }

    int32_t orient = map_transform_to_exif(dec->image);
    if (dec->image->icc.data && dec->image->icc.size > 0 && dec->image->icc.size <= 16 * 1024 * 1024) {
        uint8_t* icc = (uint8_t*)malloc(dec->image->icc.size);
        if (icc) {
            memcpy(icc, dec->image->icc.data, dec->image->icc.size);
            *out_icc = icc;
            *out_icc_len = dec->image->icc.size;
        }
    }

    if (view) avifImageDestroy(view);
    avifDecoderDestroy(dec);

    *out_w = w;
    *out_h = h;
    *out_bgra = buf;
    *out_len = buf_len;
    *out_orient = orient;
    return 0;
}

BV_EXPORT void bv_avif_free(void* ptr) {
    if (ptr) free(ptr);
}
