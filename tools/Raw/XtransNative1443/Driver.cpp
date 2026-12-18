// BlinkView, 2026-12-18. Optional CUDA path for the dedicated x64 worker.
// This adapter and the X-Trans kernels accompany LibRaw under LGPL 2.1.
// No work takes place in DllMain. Configure each image on the calling thread.
#define NOMINMAX
#include <winsock2.h>
#include <windows.h>
#include <bcrypt.h>
#include <algorithm>
#include <cstring>
#include <memory>
#include <new>
#define LIBRAW_LIBRARY_BUILD
#include "libraw/libraw.h"
#include "Ptx.h"
namespace {
using Dev=unsigned long long;
using Handle=void*;
struct Tables {
    short offsets[3][3][2][8];
    unsigned char pattern[6][6];
    int gr,gc,w,h,nx;
};
static_assert(sizeof(Tables)==344 && LIBRAW_AHD_TILE==512);

// The two verified CFAs differ by a vertical shift. Check every entry of
// both the source and tile displacement tables before any GPU indexing.
struct Camera {
    const char *model; int rw,rh,w,h,left,top,flip;
};
constexpr Camera supported[]={
    {"X-T3",6384,4182,6246,4170,0,6,0},
    {"X70",4992,3296,4934,3296,6,0,0},
    {"X-H2",7872,5196,7752,5178,0,6,6},
    {"X100VI",7872,5196,7752,5178,0,6,5}
};
constexpr short expectedOffsets[9][8]={
    {-1,2,-512,1024,-513,1026,-511,511},
    {1,-2,-512,1024,513,-513,-511,1022},
    {1,-1,1024,-512,513,511,0,0},
    {-1,2,512,-1024,-513,513,511,-1022},
    {1,-2,512,-1024,513,-1026,511,-511},
    {-1,1,-1024,512,-513,-511,0,0},
    {-512,512,2,-1,-511,513,0,0},
    {512,-512,-2,1,511,-513,0,0},
    {-1,2,512,-1024,-513,513,511,-1022}
};
bool eligible(const libraw_data_t &d,const char *decoder,const Tables &t){
    const auto &a=d.idata;
    const auto &s=d.sizes;
    if(!d.image || !decoder || a.raw_count!=1 || a.filters!=9 || a.colors!=3 ||
       a.dng_version || a.is_foveon || d.color.raw_bps!=14 || d.rawparams.shot_select ||
       d.params.half_size || d.params.four_color_rgb || d.params.no_interpolation ||
       d.params.use_camera_wb!=1 || d.params.output_color!=1 || d.params.output_bps!=8 ||
       d.params.no_auto_bright || d.params.highlight || d.params.med_passes ||
       s.iwidth!=s.width || s.iheight!=s.height || s.pixel_aspect!=1.0 ||
       !std::memchr(a.model,0,sizeof a.model) || std::memcmp(a.make,"Fujifilm",9))return false;
    for(const Camera &camera:supported){
        if(std::strcmp(camera.model,a.model))continue;
        if(camera.rw!=s.raw_width || camera.rh!=s.raw_height ||
           camera.w!=s.width || camera.h!=s.height || camera.left!=s.left_margin ||
           camera.top!=s.top_margin || camera.flip!=s.flip)return false;
        const bool x70=camera.left!=0;
        if(std::strcmp(decoder,x70?"unpacked_load_raw()":"fuji_compressed_load_raw()"))return false;
        const char *pattern=x70?"021201110112112110201021112110110112":"110112112110201021112110110112021201";
        if(t.gr!=(x70?0:2) || t.gc!=2)return false;
        for(int y=0;y<6;y++)for(int x=0;x<6;x++){
            int expected=pattern[6*y+x]-'0';
            if(t.pattern[y][x]!=expected||a.xtrans_abs[y][x]!=expected)return false;
        }
        for(int y=0;y<3;y++)for(int x=0;x<3;x++)for(int j=0;j<8;j++){
            const int offset=expectedOffsets[((y+(x70?2:0))%3)*3+x][j];
            int vertical=(offset+(offset<0?-256:256))/512;
            int horizontal=offset-vertical*512;
            if(t.offsets[y][x][1][j]!=offset || t.offsets[y][x][0][j]!=vertical*t.w+horizontal)return false;
        }
        return true;
    }
    return false;
}

// Check the exact module associated with this build, including the final NUL.
bool validModule(const char *bytes,int size) noexcept {
    if(!bytes || size!=ptxBytes || bytes[size-1]!=0 || std::memchr(bytes,0,size-1))return false;
    BCRYPT_ALG_HANDLE algorithm=nullptr;
    BCRYPT_HASH_HANDLE hash=nullptr;
    unsigned char digest[32];
    bool ok=!BCryptOpenAlgorithmProvider(&algorithm,BCRYPT_SHA256_ALGORITHM,nullptr,0) &&
        !BCryptCreateHash(algorithm,&hash,nullptr,0,nullptr,0,0) &&
        !BCryptHashData(hash,(PUCHAR)bytes,size,0) &&
        !BCryptFinishHash(hash,digest,sizeof(digest),0) &&
        !std::memcmp(digest,ptxDigest,32);
    if(hash)BCryptDestroyHash(hash);
    if(algorithm)BCryptCloseAlgorithmProvider(algorithm,0);
    return ok;
}
struct Failure { int code; };
constexpr size_t tile=34ull*1024*1024;
constexpr size_t tableOffset=262144+48,dataOffset=tableOffset+sizeof(Tables);
// Match RawGpuAhd.Reserve. Leave one BGRA display image (half of ushort4)
// in addition to two ushort4 originals and the interpolation tables.
constexpr int batchSize(size_t available,size_t bytes){
    const size_t required=bytes/2+dataOffset+2*bytes;
    if(available<required+tile)return 0;
    // 8 tiles amortize the 17 launches. Limit scratch to the tested 272 MiB.
    return int(std::min<size_t>(8,(available-required)/tile));
}
constexpr size_t testBytes=8ull*7752*5178;
constexpr size_t testFloor=testBytes/2+dataOffset+2*testBytes;
static_assert(batchSize(testFloor+tile-1,testBytes)==0 &&
              batchSize(testFloor+tile,testBytes)==1 &&
              batchSize(testFloor+8*tile-1,testBytes)==7 &&
              batchSize(testFloor+9*tile,testBytes)==8);
const char *names[]={"startGreen","duplicate","refine","solitary","opposite","squareGreen","toLab","derivative","homogeneity","choose","greenRange"};
struct Driver {
    HMODULE dll=nullptr;
    Handle ctx=nullptr,mod=nullptr,kernels[11]{};
    Dev buf=0;
    int version=0;
    char model[128]{};
    char ptx[ptxBytes]{};
#define CUDA(api,...) int (*api)(__VA_ARGS__)=nullptr
    CUDA(cuInit,unsigned);
    CUDA(cuDeviceGet,int*,int);
    CUDA(cuDriverGetVersion,int*);
    CUDA(cuDeviceGetName,char*,int,int);
    CUDA(cuDeviceGetAttribute,int*,int,int);
    CUDA(cuCtxCreate_v2,Handle*,unsigned,int);
    CUDA(cuCtxDestroy_v2,Handle);
    CUDA(cuCtxSynchronize,void);
    CUDA(cuCtxPushCurrent_v2,Handle);
    CUDA(cuCtxPopCurrent_v2,Handle*);
    CUDA(cuMemFree_v2,Dev);
    CUDA(cuModuleLoadData,Handle*,const void*);
    CUDA(cuModuleGetFunction,Handle*,Handle,const char*);
    CUDA(cuMemGetInfo_v2,size_t*,size_t*);
    CUDA(cuMemAlloc_v2,Dev*,size_t);
    CUDA(cuMemcpyHtoD_v2,Dev,const void*,size_t);
    CUDA(cuMemcpyDtoH_v2,void*,Dev,size_t);
    CUDA(cuMemcpyDtoD_v2,Dev,Dev,size_t);
    CUDA(cuLaunchKernel,Handle,unsigned,unsigned,unsigned,unsigned,unsigned,unsigned,unsigned,Handle,void**,void**);
#undef CUDA
    static void check(int code,const char *step){if(code)throw Failure{code==2?-4:-5};}
    void start(){
        if(ctx){check(cuCtxPushCurrent_v2(ctx),"push");return;}
        dll=LoadLibraryExW(L"nvcuda.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(!dll)throw Failure{-2};
#define LOAD(name) name=reinterpret_cast<decltype(name)>(GetProcAddress(dll,#name));if(!name)throw Failure{-2}
        LOAD(cuInit);LOAD(cuDeviceGet);LOAD(cuDriverGetVersion);LOAD(cuDeviceGetName);LOAD(cuDeviceGetAttribute);
        LOAD(cuCtxPushCurrent_v2);LOAD(cuCtxPopCurrent_v2);LOAD(cuMemFree_v2);
        LOAD(cuCtxCreate_v2);LOAD(cuCtxDestroy_v2);LOAD(cuCtxSynchronize);LOAD(cuModuleLoadData);
        LOAD(cuModuleGetFunction);LOAD(cuMemGetInfo_v2);LOAD(cuMemAlloc_v2);LOAD(cuMemcpyHtoD_v2);
        LOAD(cuMemcpyDtoH_v2);LOAD(cuMemcpyDtoD_v2);LOAD(cuLaunchKernel);
#undef LOAD
        int dev=0,major=0,minor=0;
        check(cuInit(0),"init");check(cuDeviceGet(&dev,0),"device");
        check(cuDriverGetVersion(&version),"version");
        check(cuDeviceGetName(model,sizeof(model),dev),"name");
        check(cuDeviceGetAttribute(&major,75,dev),"major");
        check(cuDeviceGetAttribute(&minor,76,dev),"minor");
        if(10*major+minor<75)throw Failure{-3};
        check(cuCtxCreate_v2(&ctx,4,dev),"context");
        check(cuModuleLoadData(&mod,ptx),"module");
        for(int i=0;i<11;++i)check(cuModuleGetFunction(&kernels[i],mod,names[i]),names[i]);
    }

    // This function is invoked explicitly by the private worker. Context
    // destruction also reclaims any buffer left after a failed driver call.
    void close() noexcept {
        if(ctx)cuCtxDestroy_v2(ctx);
        if(dll)FreeLibrary(dll);
        ctx=nullptr;dll=nullptr;mod=nullptr;buf=0;
    }
    void process(const Tables &t,const void *src,void *dst,const float *lut,const float *matrix){
        start();
        const size_t bytes=size_t(t.w)*t.h*8;
        const size_t fixedBytes=dataOffset+2*bytes;
        size_t available=0,total=0;
        check(cuMemGetInfo_v2(&available,&total),"memory");
        // Test actual headroom, reducing concurrency before falling back.
        int batch=batchSize(available,bytes);
        for(;batch>0;batch--){
            int status=cuMemAlloc_v2(&buf,fixedBytes+batch*tile);
            if(status==0)break;
            if(status!=2)throw Failure{-5};
        }
        if(!batch)throw Failure{-4};
        Dev tables=buf+tableOffset,input=buf+dataOffset,output=input+bytes,work=output+bytes;
        check(cuMemcpyHtoD_v2(buf,lut,262144),"curve");
        check(cuMemcpyHtoD_v2(buf+262144,matrix,48),"matrix");
        check(cuMemcpyHtoD_v2(tables,&t,sizeof(t)),"pattern");
        check(cuMemcpyHtoD_v2(input,src,bytes),"upload");
        check(cuCtxSynchronize(),"upload sync");
        int first=0,pass=0,tiles=t.nx*(1+(t.h-23)/496);
        void *args[]={&buf,&tables,&input,&output,&work,&first,&pass};
        // Reuse both admitted planes. Kernel arguments are copied on launch.
        // The new input holds the full green ranges, including untouched borders.
        check(cuLaunchKernel(kernels[10],(t.w+31)/32,(t.h+7)/8,1,32,8,1,0,nullptr,args,nullptr),names[10]);
        std::swap(input,output);
        check(cuMemcpyDtoD_v2(output,input,bytes),"border");
        for(first=0;first<tiles;first+=batch){
            auto launch=[&](int i){
                check(cuLaunchKernel(kernels[i],16,64,std::min(batch,tiles-first),32,8,1,0,nullptr,args,nullptr),names[i]);
            };
            pass=0; launch(0);
            for(pass=0;pass<3;pass++){
                if(pass==1)launch(1);
                if(pass)launch(2);
                launch(3);launch(4);launch(5);
            }
            launch(6);launch(7);launch(8);launch(9);
        }
        check(cuCtxSynchronize(),"kernel sync");
        check(cuMemcpyDtoH_v2(dst,output,bytes),"download");

        check(cuMemFree_v2(buf),"release");
        buf=0;
        Handle popped=nullptr;
        check(cuCtxPopCurrent_v2(&popped),"pop");
        if(popped!=ctx)throw Failure{-5};
    }
} session;

SRWLOCK gate=SRWLOCK_INIT;
struct Lock {
    Lock(){AcquireSRWLockExclusive(&gate);}
    ~Lock(){ReleaseSRWLockExclusive(&gate);}
};
DWORD owner=0;
bool armed=false,loaded=false;
int status=0;
void reset() noexcept {
    session.close();
    armed=loaded=false;
    owner=0;
}
}
extern "C" int __cdecl bv_xt_gpu(const char *ptx,int length) noexcept {
    Lock lock;
    armed=false;
    status=0;
    if(!ptx&&length==0){reset();return 0;}
    // A successful request owns a private copy. Repeated requests for the
    // same worker compare against that copy without rereading any file.
    if(!loaded || !ptx || length!=ptxBytes || std::memcmp(session.ptx,ptx,ptxBytes)){
        reset();
        if(!validModule(ptx,length))return status=-1;
        std::memcpy(session.ptx,ptx,ptxBytes);
        loaded=true;
    }
    owner=GetCurrentThreadId();armed=true;
    return 1;
}
extern "C" int __cdecl bv_xt_result() noexcept {
    Lock lock;
    return status;
}
extern "C" bool xt_try(libraw_data_t *data,const char *decoder,const void *hex,int gr,int gc,
                       const float *lut,const float *matrix) noexcept {
    Lock lock;
    if(!armed||owner!=GetCurrentThreadId())return false;
    armed=false;
    if(!data||!hex||!lut||!matrix)return false;
    Tables t{};
    std::memcpy(t.offsets,hex,sizeof(t.offsets));
    std::memcpy(t.pattern,data->idata.xtrans,sizeof(t.pattern));
    t.w=data->sizes.width;t.h=data->sizes.height;t.gr=gr;t.gc=gc;t.nx=1+(t.w-23)/496;
    if(!eligible(*data,decoder,t))return false;
    try {
        const size_t size=size_t(t.w)*t.h*8;
        std::unique_ptr<unsigned char[]> result(new(std::nothrow) unsigned char[size]);
        if(!result)throw Failure{-4};
        session.process(t,data->image,result.get(),lut,matrix);
        // Commit only after the complete download, synchronization and
        // successful cleanup. The caller retains the original allocation.
        std::memcpy(data->image,result.get(),size);
        status=1;
        return true;
    } catch(Failure e){status=e.code;}
      catch(...){status=-5;}
    reset();
    return false;
}
