use flashraw::{Backend, DecodeOptions, Demosaic, FlashRaw, OutputFormat};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::slice;

const BV_FLASHRAW_ABI: i32 = 1463;

#[no_mangle]
pub extern "C" fn bv_flashraw_abi() -> i32 {
    BV_FLASHRAW_ABI
}

#[no_mangle]
pub extern "C" fn bv_flashraw_has_gpu() -> i32 {
    match catch_unwind(|| flashraw::gpu::adapter_info().is_some()) {
        Ok(true) => 1,
        _ => 0,
    }
}

/// Decodes a RAW file to orientation-applied sRGB RGB24 bytes (full or half size).
/// Returns 0 on success, non-zero error code on failure.
/// Caller must free `*out_rgb` with `bv_flashraw_free(*out_rgb, *out_len)`.
#[no_mangle]
pub unsafe extern "C" fn bv_flashraw_decode(
    path_utf8: *const u8,
    path_len: i32,
    use_gpu: i32,
    half_size: i32,
    out_w: *mut i32,
    out_h: *mut i32,
    out_rgb: *mut *mut u8,
    out_len: *mut u64,
    out_used_gpu: *mut i32,
) -> i32 {
    bv_flashraw_decode_sized(
        path_utf8,
        path_len,
        use_gpu,
        half_size,
        0,
        out_w,
        out_h,
        out_rgb,
        out_len,
        out_used_gpu,
    )
}

/// Decodes a RAW file to orientation-applied sRGB RGB24 bytes, optionally downscaling
/// in a single pass so max(width, height) <= max_edge when max_edge > 0.
#[no_mangle]
pub unsafe extern "C" fn bv_flashraw_decode_sized(
    path_utf8: *const u8,
    path_len: i32,
    use_gpu: i32,
    half_size: i32,
    max_edge: i32,
    out_w: *mut i32,
    out_h: *mut i32,
    out_rgb: *mut *mut u8,
    out_len: *mut u64,
    out_used_gpu: *mut i32,
) -> i32 {
    if path_utf8.is_null()
        || path_len <= 0
        || out_w.is_null()
        || out_h.is_null()
        || out_rgb.is_null()
        || out_len.is_null()
        || out_used_gpu.is_null()
    {
        return -1;
    }

    let res = catch_unwind(AssertUnwindSafe(|| -> Result<(i32, i32, Vec<u8>, i32), i32> {
        let bytes = unsafe { slice::from_raw_parts(path_utf8, path_len as usize) };
        let path_str = std::str::from_utf8(bytes).map_err(|_| -2)?;
        let raw = FlashRaw::open_path(path_str).map_err(|_| -3)?;

        let demosaic = if half_size != 0 {
            Demosaic::HalfSize
        } else {
            Demosaic::Auto
        };

        let mut opts = DecodeOptions {
            backend: if use_gpu != 0 {
                Backend::Gpu
            } else {
                Backend::CpuSimd
            },
            demosaic,
            ..DecodeOptions::new(OutputFormat::Rgba8)
        };

        let frame = match raw.decode(opts.clone()) {
            Ok(f) => f,
            Err(_) if use_gpu != 0 => {
                opts.backend = Backend::CpuSimd;
                raw.decode(opts).map_err(|_| -4)?
            }
            Err(_) => return Err(-4),
        };

        let w = frame.width as i32;
        let h = frame.height as i32;
        if w <= 0 || h <= 0 {
            return Err(-5);
        }

        let rgba = frame.data.as_u8().ok_or(-6)?;
        let pixel_count = (w as usize).checked_mul(h as usize).ok_or(-7)?;
        if rgba.len() < pixel_count * 4 {
            return Err(-8);
        }

        // Pack RGBA8 -> RGB24 (with single-pass area box downscale when max_edge > 0)
        let (final_w, final_h, rgb) = if max_edge > 0 && w.max(h) > max_edge {
            let sw = w as usize;
            let sh = h as usize;
            let long_side = sw.max(sh);
            let dw = ((sw as u64 * max_edge as u64 + (long_side as u64 / 2)) / long_side as u64).max(1) as usize;
            let dh = ((sh as u64 * max_edge as u64 + (long_side as u64 / 2)) / long_side as u64).max(1) as usize;
            let mut out = vec![0u8; dw * dh * 3];
            for y in 0..dh {
                let sy0 = (y * sh) / dh;
                let sy1 = (((y + 1) * sh) / dh).max(sy0 + 1).min(sh);
                for x in 0..dw {
                    let sx0 = (x * sw) / dw;
                    let sx1 = (((x + 1) * sw) / dw).max(sx0 + 1).min(sw);
                    let mut r_sum: u32 = 0;
                    let mut g_sum: u32 = 0;
                    let mut b_sum: u32 = 0;
                    let mut cnt: u32 = 0;
                    for sy in sy0..sy1 {
                        let row_off = sy * sw * 4;
                        for sx in sx0..sx1 {
                            let s = row_off + sx * 4;
                            r_sum += rgba[s] as u32;
                            g_sum += rgba[s + 1] as u32;
                            b_sum += rgba[s + 2] as u32;
                            cnt += 1;
                        }
                    }
                    let d = (y * dw + x) * 3;
                    let half = cnt >> 1;
                    out[d] = ((r_sum + half) / cnt) as u8;
                    out[d + 1] = ((g_sum + half) / cnt) as u8;
                    out[d + 2] = ((b_sum + half) / cnt) as u8;
                }
            }
            (dw as i32, dh as i32, out)
        } else {
            let mut rgb = Vec::with_capacity(pixel_count * 3);
            let dst = rgb.spare_capacity_mut();
            for i in 0..pixel_count {
                let s = i * 4;
                let d = i * 3;
                dst[d].write(rgba[s]);
                dst[d + 1].write(rgba[s + 1]);
                dst[d + 2].write(rgba[s + 2]);
            }
            unsafe { rgb.set_len(pixel_count * 3) };
            (w, h, rgb)
        };

        let used_gpu = if frame.stats.backend.gpu_adapter.is_some()
            && frame.stats.backend.gpu_fallback.is_none()
        {
            1
        } else {
            0
        };

        Ok((final_w, final_h, rgb, used_gpu))
    }));

    match res {
        Ok(Ok((w, h, rgb, used_gpu))) => {
            let mut boxed = rgb.into_boxed_slice();
            let len = boxed.len() as u64;
            let ptr = boxed.as_mut_ptr();
            std::mem::forget(boxed);
            unsafe {
                *out_w = w;
                *out_h = h;
                *out_rgb = ptr;
                *out_len = len;
                *out_used_gpu = used_gpu;
            }
            0
        }
        Ok(Err(code)) => code,
        Err(_) => -99,
    }
}

#[no_mangle]
pub unsafe extern "C" fn bv_flashraw_free(ptr: *mut u8, len: u64) {
    if !ptr.is_null() && len > 0 {
        let _ = catch_unwind(AssertUnwindSafe(|| unsafe {
            let slice_ptr = std::ptr::slice_from_raw_parts_mut(ptr, len as usize);
            let _ = Box::from_raw(slice_ptr);
        }));
    }
}
