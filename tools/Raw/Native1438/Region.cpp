// Optional provisional RGB24 focus area. Only the sensor plane is reused
// for the final full-resolution pass. A failed render invalidates its owner.
#include <algorithm>
#include <cstdint>
#include <memory>
#include <omp.h>
#define LIBRAW_LIBRARY_BUILD
#include "libraw/libraw.h"

namespace {
constexpr int pad=8;
constexpr int side=LIBRAW_AHD_TILE,step=side-6;
struct Tile {
    ushort rgb[2][side][side][3];
    short lab[2][side][side][3];
    char map[side][side][2];
};
static_assert(LIBRAW_AHD_TILE==BV_TILE && sizeof(Tile)==26*side*side, "Unexpected tile dimensions");
constexpr int bins=LIBRAW_HISTOGRAM_SIZE;
struct Histogram { int rgb[3][bins]; int count; };
int white(const int (*hist)[bins],int n) {
    int result=32,limit=int(n*0.01f);
    for(int c=0;c<3;c++) {
        int total=0;
        for(int i=bins-1;i>result;i--) {
            total+=hist[c][i];
            if(total>limit){result=i;break;}
        }
    }
    return result;
}
int clamp(int i){return i<0?0:i>65535?65535:i;}
class Region final:public LibRaw {
    int w=0,h=0,pitch=0;
    int width=0,height=0,cw=0,ch=0,left=0,top=0,dx=0,dy=0;
    int nx=0,ny=0;
    int black[4]{},filter[4]{};
    int peak=0,scale=0,estimate=0;
    const ushort *plane=nullptr,*active=nullptr;
    bool mode=false,interpolated=false;
    std::unique_ptr<ushort[]> linear;
    std::unique_ptr<unsigned char[]> preview;

    // Capture the already-normalized black levels from raw2image_ex and
    // supply the true maximum before LibRaw's usual adjust_maximum().
    void copy_bayer(ushort cb[4],ushort *maximum) override {
        LibRaw::copy_bayer(cb,maximum);
        if(!mode)return;
        for(int i=0;i<4;i++)black[i]=cb[filter[i]];
        int best=0;
#pragma omp parallel for schedule(static) reduction(max:best)
        for(int row=0;row<h;row++) {
            const ushort *p=active+row*pitch;
            const int a=black[2*(row&1)],b=black[2*(row&1)+1];
            int rowMax=0;
#pragma omp simd reduction(max:rowMax)
            for(int col=0;col<w;col+=2)
                rowMax=std::max(rowMax,std::max(p[col]-a,p[col+1]-b));
            best=std::max(best,rowMax);
        }
        *maximum=ushort(best);
        peak=best;
    }
    // P2's full-frame 3x3 bilinear estimate every 8 rows/columns, sampled
    // directly from the original plane, including a possible RawSpeed pitch.
    int estimateWhite() {
        int lanes=omp_get_max_threads();
        std::unique_ptr<Histogram[]> hist(new Histogram[lanes]());
        const auto& color=imgdata.color;
        float gain[4];
        for(int i=0;i<4;i++)gain[i]=color.pre_mul[filter[i]]*65535.f/scale;
#pragma omp parallel for num_threads(lanes) schedule(static)
        for(int row=2;row<h-2;row+=8) {
            Histogram& local=hist[omp_get_thread_num()];
            int ry=((row-2)/8)&1;
            for(int col=2;col<w-2;col+=8) {
                int rx=((col-2)/8)&1;
                const ushort *p=active+(row+ry)*pitch+col+rx;
                int i=2*ry+rx,hc=i^1,vc=i^2,d=i^3;
                auto sample=[&](int k,int offset){return clamp(int((p[offset]-black[k])*gain[k]));};
                int mid=sample(i,0),hor=sample(hc,-1)+sample(hc,1),vert=sample(vc,-pitch)+sample(vc,pitch);
                int r,g,b;
                if(filter[i]&1){
                    g=mid;
                    r=(filter[hc]==0?hor:vert)>>1;
                    b=(filter[hc]==0?vert:hor)>>1;
                }else{
                    g=(hor+vert)>>2;
                    int diag=(sample(d,-pitch-1)+sample(d,-pitch+1)+sample(d,pitch-1)+sample(d,pitch+1))>>2;
                    r=filter[i]==0?mid:diag;
                    b=filter[i]==0?diag:mid;
                }
                for(int c=0;c<3;c++){
                    auto m=color.rgb_cam[c];
                    ++local.rgb[c][clamp(int(m[0]*r+m[1]*g+m[2]*b))>>3];
                }
                ++local.count;
            }
        }
        for(int l=1;l<lanes;l++){
            hist[0].count+=hist[l].count;
            for(int c=0;c<3;c++)for(int j=0;j<bins;j++)hist[0].rgb[c][j]+=hist[l].rgb[c][j];
        }
        return white(hist[0].rgb,hist[0].count);
    }
    static void interpolate(void *owner) {
        auto &r=*static_cast<Region*>(static_cast<LibRaw*>(owner));
        if (r.imgdata.sizes.width != r.cw || r.imgdata.sizes.height != r.ch || !r.imgdata.image) return;
        r.parallelTiles();
        r.interpolated=true;
    }
    void parallelTiles() {
        cielab(nullptr,nullptr);
        border_interpolate(5);
        // Disjoint tiles by parity, one scratch buffer per worker.
        int lanes=std::min(nx*ny,omp_get_max_threads());
        std::unique_ptr<Tile[]> scratch(new Tile[lanes]);
#pragma omp parallel num_threads(lanes)
        {
            Tile& t=scratch[omp_get_thread_num()];
            for(int group=0;group<4;group++) {
                int nc=(nx+1-(group&1))/2,nr=(ny+1-(group>>1))/2;
#pragma omp for schedule(dynamic,1)
                for(int k=0;k<nc*nr;k++){
                    int top=2+(2*(k/nc)+(group>>1))*step;
                    int left=2+(2*(k%nc)+(group&1))*step;
                    ahd_interpolate_green_h_and_v(top,left,t.rgb);
                    ahd_interpolate_r_and_b_and_convert_to_cielab(top,left,t.rgb,t.lab);
                    ahd_interpolate_build_homogeneity_map(top,left,t.lab,t.map);
                    ahd_interpolate_combine_homogeneous_pixels(top,left,t.rgb,t.map);
                }
            }
        }
    }
    void convert_to_rgb_loop(float m[3][4]) override {
        if(!mode){LibRaw::convert_to_rgb_loop(m);return;}
        // The local histogram is never used. Store the visible part only.
        if(imgdata.sizes.width!=cw || imgdata.sizes.height!=ch || !imgdata.image)return;
        linear.reset(new ushort[width*height*3]);
#pragma omp parallel for schedule(static)
        for(int row=0;row<height;row++) {
            auto p=imgdata.image+(row+dy)*cw+dx;
            ushort *dst=linear.get()+row*width*3;
            for(int col=0;col<width;col++,p++)
                for(int c=0;c<3;c++)
                    *dst++=ushort(clamp(int(m[c][0]*p[0][0]+m[c][1]*p[0][1]+m[c][2]*p[0][2])));
        }
    }
public:
    Region():LibRaw(2){}
    // Owner stays alive through the full pass. Caller must not free or write.
    const unsigned char* data() const { return preview.get(); }
    bool canRender() {
        auto &s=imgdata.sizes;
        auto &params=imgdata.params;
        w=s.width;h=s.height;pitch=s.raw_pitch/2;
        plane=imgdata.rawdata.raw_image;
        const auto &io=libraw_internal_data.internal_output_params;
        // The qualified Pixel and G9 files have only been proven full-frame.
        // Do not infer ROI validity from a different orientation or zero policy.
        if(imgdata.idata.maker_index==LIBRAW_CAMERAMAKER_Google ||
           imgdata.idata.maker_index==LIBRAW_CAMERAMAKER_Panasonic)return false;
        if(!plane || s.flip || (w&1) || (h&1) || (s.raw_pitch&1) || pitch<s.raw_width ||
           int(s.left_margin)+w>s.raw_width || int(s.top_margin)+h>s.raw_height ||
           int64_t(pitch)*s.raw_height>INT32_MAX || int64_t(w)*h>INT32_MAX/3 || w<16 || h<16 ||
           imgdata.idata.filters<=1000 || imgdata.idata.colors!=3 || io.zero_is_bad || io.fuji_width ||
           io.raw_color || !params.use_camera_wb || imgdata.color.cam_mul[0]<=0.00001f ||
           params.output_color!=1 || params.no_auto_bright || params.highlight ||
           params.bright!=1.f || params.auto_bright_thr!=0.01f || callbacks.interpolate_bayer_cb ||
           params.half_size || io.shrink || params.output_bps!=8 ||
           !(imgdata.progress_flags & LIBRAW_PROGRESS_LOAD_RAW) || imgdata.image || preview)return false;
        int mask=0;
        for(int i=0;i<4;i++) {
            filter[i]=FC(i/2,i%2);
            mask|=1<<filter[i];
        }
        if(mask!=15)return false;
        active=plane+s.top_margin*pitch+s.left_margin;
        return true;
    }
    int render(int x, int y, int rw, int rh, int *out) {
        if (!out || !canRender() || x<0 || y<0 || rw<=0 || rh<=0 || x>w-rw || y>h-rh) return -100;
        // Keep Bayer parity in the working rectangle. Use the real sensor
        // boundary for border_interpolate(), even for an odd viewport.
        width=rw; height=rh;
        left=std::max(0,(x-pad)&~1);
        top=std::max(0,(y-pad)&~1);
        cw=std::min(w,(x+rw+pad+1)&~1)-left;
        ch=std::min(h,(y+rh+pad+1)&~1)-top;
        if (cw<16 || ch<16) return -101;
        dx=x-left; dy=y-top;
        nx=(cw-7+step-1)/step;
        ny=(ch-7+step-1)/step;
        auto& params=imgdata.params;
        auto saved=params;
        params.cropbox[0]=left;params.cropbox[1]=top;
        params.cropbox[2]=cw;params.cropbox[3]=ch;
        mode=true;
        callbacks.interpolate_bayer_cb=interpolate;
        int rc=dcraw_process();
        callbacks.interpolate_bayer_cb=nullptr;
        mode=false;
        if(rc || !linear || !peak || !interpolated || plane!=imgdata.rawdata.raw_image ||
           imgdata.color.cblack[4] || imgdata.color.cblack[5] || !imgdata.color.maximum)return rc?rc:-104;
        scale=imgdata.color.maximum;
        estimate=estimateWhite();
        gamma_curve(params.gamm[0],params.gamm[1],2,estimate<<3);
        preview.reset(new unsigned char[width*height*3]);
#pragma omp parallel for schedule(static)
        for(int i=0;i<width*height*3;i++)preview[i]=imgdata.color.curve[linear[i]]>>8;
        linear.reset();
        free_image();
        params=saved;
        out[0]=x; out[1]=y; out[2]=width; out[3]=height;
        return 0;
    }
};
Region *instance(libraw_data_t *p) {
    return p ? dynamic_cast<Region*>(static_cast<LibRaw*>(p->parent_class)) : nullptr;
}
}

extern "C" {
__declspec(dllexport) libraw_data_t *bv_region_init() {
    try {return &(new Region())->imgdata;} catch(...){return nullptr;}
}
__declspec(dllexport) int bv_can_region(libraw_data_t *p) {
    auto *r=instance(p);
    return r && r->canRender();
}
__declspec(dllexport) int bv_region(libraw_data_t *p,int x,int y,int width,int height,int *out) {
    try {
        auto *r=instance(p);
        return r ? r->render(x,y,width,height,out) : -109;
    } catch(...) {return -110;}
}
// Borrow only after a successful render and before libraw_close.
__declspec(dllexport) const unsigned char *bv_roi_data(libraw_data_t *p) {
    auto *r=instance(p);
    return r ? r->data() : nullptr;
}
}
