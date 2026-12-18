// Console-only comparison of known fixtures. The launcher pins the input and DLL hashes.
// A = shipped LibRaw, B/C = one LLVM build with RawSpeed3 off/on, D = direct C wrapper.
#define NOMINMAX
#include <windows.h>
#include <bcrypt.h>
#include <psapi.h>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <vector>
#include "libraw/libraw_types.h"
#include "rawspeed3_capi.h"

static void check(bool ok, const char *what) {
    if (!ok) { fprintf(stderr, "Failed: %s\n", what); exit(2); }
}
static double now() {
    using namespace std::chrono;
    return duration<double, std::milli>(steady_clock::now().time_since_epoch()).count();
}
static double cpu() {
    FILETIME created, end, sys, user;
    check(GetProcessTimes(GetCurrentProcess(), &created, &end, &sys, &user), "CPU time");
    auto ticks = [](FILETIME t) { return (uint64_t(t.dwHighDateTime) << 32) + t.dwLowDateTime; };
    return (ticks(sys) + ticks(user)) * 0.0001;
}
static size_t commit() {
    PROCESS_MEMORY_COUNTERS_EX m = {};
    check(GetProcessMemoryInfo(GetCurrentProcess(), (PROCESS_MEMORY_COUNTERS *)&m, sizeof(m)), "commit");
    return m.PrivateUsage;
}
static void digest(const void *data, unsigned rowbytes, unsigned rows, unsigned pitch) {
    BCRYPT_ALG_HANDLE alg;
    BCRYPT_HASH_HANDLE hash;
    check(!BCryptOpenAlgorithmProvider(&alg, BCRYPT_SHA256_ALGORITHM, nullptr, 0), "SHA256");
    check(!BCryptCreateHash(alg, &hash, nullptr, 0, nullptr, 0, 0), "hash init");
    for (unsigned y = 0; y < rows; ++y)
        check(!BCryptHashData(hash, (PUCHAR)data + size_t(y) * pitch, rowbytes, 0), "hash row");
    unsigned char out[32];
    check(!BCryptFinishHash(hash, out, 32, 0), "hash finish");
    BCryptDestroyHash(hash);
    BCryptCloseAlgorithmProvider(alg, 0);
    for (auto c : out) printf("%02X", c);
}
struct Library {
    HMODULE dll;
    template<class F> F fn(const char *name) {
        auto p = GetProcAddress(dll, name);
        check(p != nullptr, name);
        return reinterpret_cast<F>(p);
    }
    explicit Library(const wchar_t *name) : dll(LoadLibraryExW(name, nullptr, 0x900)) {}
    int (*version)() = fn<decltype(version)>("libraw_versionNumber");
    unsigned (*caps)() = fn<decltype(caps)>("libraw_capabilities");
    libraw_data_t *(*init)(unsigned) = fn<decltype(init)>("libraw_init");
    int (*open)(libraw_data_t *, const void *, size_t) = fn<decltype(open)>("libraw_open_buffer");
    int (*file)(libraw_data_t *, const wchar_t *) = fn<decltype(file)>("libraw_open_wfile");
    int (*unpack)(libraw_data_t *) = fn<decltype(unpack)>("libraw_unpack");
    int (*info)(libraw_data_t *, libraw_decoder_info_t *) = fn<decltype(info)>("libraw_get_decoder_info");
    void (*close)(libraw_data_t *) = fn<decltype(close)>("libraw_close");
    int (*process)(libraw_data_t *) = fn<decltype(process)>("libraw_dcraw_process");
    libraw_processed_image_t *(*rgb)(libraw_data_t *, int *) = fn<decltype(rgb)>("libraw_dcraw_make_mem_image");
    void (*clear)(libraw_processed_image_t *) = fn<decltype(clear)>("libraw_dcraw_clear_mem");
};

int wmain(int argc, wchar_t **argv) {
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    if (argc != 7) return 1;
    Library stock(argv[1]), test(argv[2]);
    check(stock.version() == 0x1603 && test.version() == stock.version(), "LibRaw 0.22.3");
    check(stock.caps() == 0 && test.caps() == (LIBRAW_CAPS_RAWSPEED3|LIBRAW_CAPS_RAWSPEED_BITS), "capabilities");
    const bool file = wcscmp(argv[5], L"file") == 0;
    const bool develop = wcscmp(argv[5], L"rgb") == 0;
    std::vector<unsigned char> bytes;
    size_t n = 0;
    if (!file) {
        auto fp = _wfopen(argv[3], L"rb");
        check(fp && !fseek(fp, 0, SEEK_END), "input");
        n = ftell(fp);
        check(n > 0 && n < (100U << 20) && !fseek(fp, 0, SEEK_SET), "fixture size");
        bytes.resize(n + 32);
        check(fread(bytes.data(), 1, n, fp) == n, "read");
        fclose(fp);
    }
    for (unsigned i = 0; argv[4][i]; ++i) {
        char mode = char(argv[4][i]);
        check(mode >= 'A' && mode <= 'D' && !(mode == 'D' && file), "mode");
        auto &lib = mode == 'A' ? stock : test;
        auto before = commit();
        libraw_decoder_info_t info{};
        libraw_data_t *raw = nullptr;
        rawspeed3_ret_t direct{};
        rawspeed3_handle_t rs = nullptr;
        const double c0 = cpu(), t0 = now();
        if (mode == 'D') {
            rs = rawspeed3_initdefault();
            check(rs, "camera XML");
        } else {
            raw = lib.init(2);
            check(raw && raw->parent_class && raw->params.output_color == 1 && raw->params.output_bps == 8, "LibRaw ABI");
            raw->params.use_camera_wb = 1;
            raw->params.gamm[0] = 1.f / 2.4f;
            raw->params.gamm[1] = 12.92f;
            if (mode != 'A') raw->rawparams.use_rawspeed = mode == 'C'
                ? (LIBRAW_RAWSPEEDV3_USE|LIBRAW_RAWSPEEDV3_FAILONUNKNOWN) : 0;
            check(!(file ? lib.file(raw, argv[3]) : lib.open(raw, bytes.data(), n)), "open RAW");
            check(!lib.info(raw, &info), "decoder info");
        }
        const double t1 = now();
        const int status = rs ? rawspeed3_decodefile(rs, &direct, bytes.data(), n, false) : lib.unpack(raw);
        const double t2 = now(), used = cpu() - c0;
        const auto after = commit();
        const unsigned warnings = raw ? raw->process_warnings : 0;
        const unsigned width = raw ? raw->sizes.raw_width : direct.width;
        const unsigned height = raw ? raw->sizes.raw_height : direct.height;
        const unsigned pitch = raw ? raw->sizes.raw_pitch : direct.pitch;
        const void *data = raw ? raw->rawdata.raw_image : direct.pixeldata;
        const bool active = rs ? status == 0 : (warnings & LIBRAW_WARN_RAWSPEED3_PROCESSED) != 0;
        printf("%ls,%ls,%u,%c,%s,%d,%d,%d,%u,%u,%u,%u,%08X,%.3f,%.3f,%.3f,%.3f,%zu,%zu,",
            argv[6], argv[5], i, mode, raw ? info.decoder_name : "rawspeed3_decodefile",
            !!(info.decoder_flags & LIBRAW_DECODER_TRYRAWSPEED3), status, active, warnings,
            width, height, pitch, raw ? raw->idata.filters : direct.filters,
            t1-t0, t2-t1, t2-t0, used, before, after);
        if (status == 0) {
            check(data && width && height && width <= 10000 && height <= 10000 &&
                pitch >= width * 2 && pitch < 65536 && (raw || (direct.bpp == 2 && direct.cpp == 1)), "Bayer plane");
            digest(data, width*2, height, pitch);
        } else check(rs != nullptr, "LibRaw error");
        printf(",");
        if (raw && develop) {
            check(!lib.process(raw), "native development");
            int err = 0;
            auto image = lib.rgb(raw, &err);
            check(image && !err && image->colors == 3 && image->bits == 8, "RGB24");
            digest(image->data, image->data_size, 1, image->data_size);
            lib.clear(image);
        }
        puts("");
        fflush(stdout);
        if (rs) rawspeed3_close(rs);
        if (raw) lib.close(raw);
    }
}
