// One local RAW per process. Public LibRaw 0.22.3 C API and data structures.
// No rendering, thumbnail, white balance, interpolation or image writes.
#define NOMINMAX
#include <winsock2.h>
#include <windows.h>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <cstdint>
#include "libraw/libraw.h"

static_assert(sizeof(void*) == 8 && LIBRAW_VERSION == LIBRAW_MAKE_VERSION(0,22,3), "Unexpected SDK");
namespace {
constexpr uint64_t MiB=1ull<<20, maxPixels=256000000; // TallImagePolicy.MaxFullPixels
enum Exit { Invalid=2, Dependency=3, Decode=4, Memory=5, Layout=6, Levels=7, Output=8 };

// Match ResourcePolicy.Headroom. A process job also limits native allocations
// that do not go through LibRaw's max_raw_memory_mb checks.
uint64_t reserve(uint64_t n) {
    return n<768*MiB?768*MiB:n>2048*MiB?2048*MiB:n;
}
uint64_t headroom() {
    MEMORYSTATUSEX m{};
    m.dwLength=sizeof(m);
    if(!GlobalMemoryStatusEx(&m))return 0;
    uint64_t ram=reserve(m.ullTotalPhys/10),commit=reserve(m.ullTotalPhys/32);
    if(m.ullAvailPhys<=ram||m.ullAvailPageFile<=commit)return 0;
    ram=m.ullAvailPhys-ram;
    commit=m.ullAvailPageFile-commit;
    return ram<commit?ram:commit;
}
bool limit(HANDLE job,uint64_t bytes) {
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
    limits.BasicLimitInformation.LimitFlags=JOB_OBJECT_LIMIT_PROCESS_MEMORY;
    limits.ProcessMemoryLimit=bytes;
    return !!SetInformationJobObject(job,JobObjectExtendedLimitInformation,&limits,sizeof(limits));
}

HMODULE library() {
    static wchar_t path[32768];
    const wchar_t suffix[]=L"\\plugins\\photo-info\\BlinkViewSensor.exe";
    DWORD n=GetModuleFileNameW(nullptr,path,_countof(path));
    if(n>=_countof(path)||n<=wcslen(suffix))return nullptr;
    wchar_t *end=path+n-wcslen(suffix);
    if(_wcsicmp(end,suffix))return nullptr;
    wcscpy(end,L"\\native\\libraw.dll");
    return LoadLibraryExW(path,nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
}

constexpr DWORD avoid=FILE_ATTRIBUTE_REPARSE_POINT|FILE_ATTRIBUTE_OFFLINE|0x40000|0x400000;
bool localRaw(const wchar_t *path) {
    if(wcslen(path)<7||path[1]!=L':'||path[2]!=L'\\'||wcschr(path+2,L':'))return false;
    const wchar_t *ext=wcsrchr(path,L'.');
    if(!ext||(_wcsicmp(ext,L".dng")&&_wcsicmp(ext,L".nef")&&_wcsicmp(ext,L".cr2")&&
       _wcsicmp(ext,L".cr3")&&_wcsicmp(ext,L".arw")&&_wcsicmp(ext,L".raf")&&
       _wcsicmp(ext,L".orf")&&_wcsicmp(ext,L".rw2")))return false;
    wchar_t drive[]={path[0],L':',L'\\',0};
    auto kind=GetDriveTypeW(drive);
    if(kind!=DRIVE_FIXED&&kind!=DRIVE_REMOVABLE)return false;
    static wchar_t full[32768];
    DWORD n=GetFullPathNameW(path,_countof(full),full,nullptr);
    if(!n||n>=_countof(full)||wcscmp(full,path))return false;
    for(wchar_t *p=full+3;*p;++p)if(*p==L'\\') {
        *p=0;
        DWORD attr=GetFileAttributesW(full);
        *p=L'\\';
        if((attr&avoid)||!(attr&FILE_ATTRIBUTE_DIRECTORY))return false;
    }
    return !(GetFileAttributesW(path)&(avoid|FILE_ATTRIBUTE_DIRECTORY));
}

struct Channel {
    unsigned black,white,below,above,total,bins[16];
    void add(unsigned value) {
        unsigned bin;
        if(value<=black) {++below;bin=0;}
        else if(value>=white) {++above;bin=15;}
        else bin=(value-black)*16/(white-black);
        ++bins[bin];++total;
    }
};
bool geometry(const libraw_image_sizes_t &s) {
    return s.width&&s.height&&s.left_margin+s.width<=s.raw_width&&s.top_margin+s.height<=s.raw_height&&
        uint64_t(s.raw_width)*s.raw_height<=maxPixels&&uint64_t(s.iwidth)*s.iheight<=maxPixels;
}

int histogram(libraw_data_t *ctx,decltype(&libraw_COLOR) color,Channel (&channels)[4]) {
    const auto &data=ctx->rawdata;
    const auto &s=data.sizes;
    const auto &id=data.iparams;
    const auto &c=data.color;
    if(!geometry(s)||!data.raw_image||data.raw_image!=data.raw_alloc||data.color3_image||data.color4_image||
       data.float_image||data.float3_image||data.float4_image||data.ph1_cblack||data.ph1_rblack||
       data.ioparams.fuji_width||s.raw_pitch!=2u*s.raw_width||id.is_foveon||id.raw_count!=1||
       id.colors!=3||memcmp(id.cdesc,"RGB",3)||ctx->image||!(ctx->progress_flags&LIBRAW_PROGRESS_LOAD_RAW)||
       (id.filters!=9&&id.filters<=1000))return Layout;
    // Only accept a regular Bayer or X-Trans pattern. Keep LibRaw's two
    // Bayer greens (indices 1 and 3) separate until both levels are known.
    int period=id.filters==9?6:2;
    if(s.width<period||s.height<period)return Layout;
    // For single-sample DNG, tiff.cpp reads tag 50717 into slot zero.
    // identify.cpp fills *all four* slots from the bit depth if it is
    // absent, or from a linearization table. Neither is an explicit level.
    if(id.dng_version&&(!c.dng_levels.dng_whitelevel[0]||c.dng_levels.dng_whitelevel[1]||
       c.dng_levels.dng_whitelevel[2]||c.dng_levels.dng_whitelevel[3]))return Levels;
    unsigned rows=c.cblack[4],cols=c.cblack[5];
    if(!c.maximum||c.maximum>65535||(!rows)!=(!cols)||rows>unsigned(period)||cols>unsigned(period)||
       (rows&&(period%rows||period%cols)))return Levels;
    unsigned char map[6][6]{};
    int count[3]{};
    for(int y=0;y<period;++y)for(int x=0;x<period;++x) {
        int ch=color(ctx,y,x);
        if(ch<0||ch>3||(ch==3&&id.cdesc[3]!='G'))return Layout;
        int out=period==6&&ch==3?1:ch;
        map[y][x]=static_cast<unsigned char>(out);
        ++count[out==3?1:out];
        uint64_t black=uint64_t(c.black)+c.cblack[ch];
        if(rows)black+=c.cblack[6+(y%rows)*cols+x%cols];
        unsigned white=c.linear_max[ch]?c.linear_max[ch]:c.maximum;
        if(!black||black>=white||white>65535)return Levels;
        Channel &dest=channels[out];
        if(dest.white&&(dest.black!=black||dest.white!=white))return Levels;
        dest.black=unsigned(black);dest.white=white;
    }
    if(period==2) {
        auto green=[](int ch){return ch==1||ch==3;};
        bool diagonal=(green(map[0][0])&&green(map[1][1]))||(green(map[0][1])&&green(map[1][0]));
        if(count[0]!=1||count[1]!=2||count[2]!=1||!diagonal)return Layout;
        for(int y=2;y<8;++y)for(int x=0;x<2;++x)
            if(color(ctx,y,x)!=color(ctx,y%2,x))return Layout;
        if(!channels[1].white)return Layout;
        if(!channels[3].white&&((c.cblack[3]&&c.cblack[3]!=c.cblack[1])||
           (c.linear_max[3]&&c.linear_max[3]!=c.linear_max[1])))return Levels;
        if(channels[3].black==channels[1].black&&channels[3].white==channels[1].white)
            for(int y=0;y<2;++y)for(int x=0;x<2;++x)if(map[y][x]==3)map[y][x]=1;
    } else if(count[0]!=8||count[1]!=20||count[2]!=8)return Layout;
    // COLOR is relative to the visible area. Only the sensor pointer takes
    // top/left margins. The surrounding masked optical-black area is excluded.
    for(unsigned y=0;y<s.height;++y) {
        auto row=data.raw_image+size_t(y+s.top_margin)*(s.raw_pitch/2)+s.left_margin;
        auto pattern=map[y%period];
        for(unsigned x=0;x<s.width;++x)channels[pattern[x%period]].add(row[x]);
    }
    if(!channels[0].total||!channels[1].total||!channels[2].total)return Layout;
    return 0;
}

void dataError(void *state,const char *,INT64) {
    InterlockedExchange(static_cast<volatile LONG*>(state),1);
}
int inspect(HMODULE dll,const void *input,size_t size,HANDLE job,Channel (&channels)[4]) {
#define API(name) auto name=reinterpret_cast<decltype(&::name)>(GetProcAddress(dll,#name));if(!name)return Dependency
    API(libraw_versionNumber);API(libraw_init);API(libraw_close);API(libraw_open_buffer);
    API(libraw_get_iparams);API(libraw_get_imgother);API(libraw_get_lensinfo);
    API(libraw_get_color_maximum);API(libraw_set_dataerror_handler);API(libraw_COLOR);API(libraw_unpack);
#undef API
    if(libraw_versionNumber()!=LIBRAW_VERSION)return Dependency;
    LONG errors=0;
    auto ctx=libraw_init(LIBRAW_OPTIONS_NO_DATAERR_CALLBACK);
    if(!ctx)return Memory;
    struct Owner {
        libraw_data_t *ctx;
        decltype(&::libraw_close) release;
        ~Owner(){release(ctx);}
    } owner{ctx,libraw_close};
    if(libraw_get_iparams(ctx)!=&ctx->idata||libraw_get_lensinfo(ctx)!=&ctx->lens||
       libraw_get_imgother(ctx)!=&ctx->other)return Dependency;
    libraw_set_dataerror_handler(ctx,dataError,&errors);
    ctx->rawparams.use_rawspeed=0;
    ctx->rawparams.use_dngsdk=0;
    if(libraw_open_buffer(ctx,input,size)||errors)return Decode;
    const auto &s=ctx->sizes;
    if(!geometry(s)||ctx->idata.raw_count!=1||ctx->idata.colors!=3||
       (ctx->idata.filters!=9&&ctx->idata.filters<=1000))return Layout;
    // Use the viewer's conservative 18 bytes/site, plus 32 MiB for headers,
    // process and decoder overhead. The read-only mapping is budgeted separately.
    uint64_t budget=18ull*s.raw_width*s.raw_height+32*MiB;
    if(headroom()<size+budget||!limit(job,budget))return Memory;
    if(ctx->rawparams.max_raw_memory_mb>budget/MiB)ctx->rawparams.max_raw_memory_mb=unsigned(budget/MiB);
    if(libraw_unpack(ctx)||errors||(ctx->process_warnings&(LIBRAW_WARN_NO_METADATA|
       LIBRAW_WARN_DNG_STAGE2_APPLIED|LIBRAW_WARN_DNG_STAGE3_APPLIED)))return Decode;
    if(unsigned(libraw_get_color_maximum(ctx))!=ctx->rawdata.color.maximum)return Layout;
    return histogram(ctx,libraw_COLOR,channels);
}
}

int wmain(int argc,wchar_t **argv) {
    SetErrorMode(SEM_FAILCRITICALERRORS|SEM_NOOPENFILEERRORBOX|SEM_NOGPFAULTERRORBOX);
    SetPriorityClass(GetCurrentProcess(),BELOW_NORMAL_PRIORITY_CLASS);
    if(argc!=2||!localRaw(argv[1]))return Invalid;
    // One process, one handle, one read-only mapping. No second path lookup by
    // the decoder. The OS releases all input/job handles on every exit.
    HANDLE file=CreateFileW(argv[1],GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,
        FILE_FLAG_OPEN_REPARSE_POINT,nullptr);
    BY_HANDLE_FILE_INFORMATION info{};
    if(file==INVALID_HANDLE_VALUE||GetFileType(file)!=FILE_TYPE_DISK||!GetFileInformationByHandle(file,&info)||
       (info.dwFileAttributes&(avoid|FILE_ATTRIBUTE_DIRECTORY))||info.nFileSizeHigh||!info.nFileSizeLow||
       info.nFileSizeLow>LIBRAW_MAX_NONDNG_RAW_FILE_SIZE)return Invalid;
    uint64_t room=headroom(),size=info.nFileSizeLow;
    HANDLE job=CreateJobObjectW(nullptr,nullptr);
    if(room<size+32*MiB||!job)return Memory;
    uint64_t initial=18*maxPixels+32*MiB;
    if(!limit(job,room-size<initial?room-size:initial)||!AssignProcessToJobObject(job,GetCurrentProcess()))return Memory;
    auto dll=library();
    if(!dll)return Dependency;
    HANDLE mapping=CreateFileMappingW(file,nullptr,PAGE_READONLY,0,0,nullptr);
    const void *input=mapping?MapViewOfFile(mapping,FILE_MAP_READ,0,0,0):nullptr;
    if(!input)return Memory;
    Channel channels[4]{};
    int error=inspect(dll,input,size,job,channels);
    if(error)return error;
    // 4 * (21 unsigned decimals of at most 10 digits + delimiters). Emit once.
    char text[1024];int n=0;
    const char *labels[]={"R",channels[3].total?"G1":"G","B","G2"};
    const int order[]={0,1,3,2};
    for(int i:order) {
        auto &c=channels[i];
        if(!c.total)continue;
        n+=sprintf(text+n,"%s,%u,%u,%u,%u,%u",labels[i],c.black,c.white,c.below,c.above,c.total);
        for(auto bin:c.bins)n+=sprintf(text+n,",%u",bin);
        text[n++]='\n';
    }
    DWORD written=0;
    return WriteFile(GetStdHandle(STD_OUTPUT_HANDLE),text,n,&written,nullptr)&&written==DWORD(n)?0:Output;
}
