// GPU preview: EXIF orientation + area-sampled bilinear scaling + BGR -> BGRA.
// No full-sized image is copied back to host memory for preview mode.
extern "C" __global__ void preview_bgra(const unsigned char* src, unsigned char* dst,
    int w, int h, int outw, int outh, int orientation, const unsigned char* cube) {
    int x=blockIdx.x*blockDim.x+threadIdx.x, y=blockIdx.y*blockDim.y+threadIdx.y;
    if(x>=outw || y>=outh) return;
    bool swapped=orientation>=5 && orientation<=8;
    int ow=swapped?h:w, oh=swapped?w:h;
    float dx=(float)ow/outw, dy=(float)oh/outh;
    int nx=(int)dx, ny=(int)dy;
    nx=nx<1?1:(nx>4?4:nx); ny=ny<1?1:(ny>4?4:ny);
    float sums[3]={0,0,0};
    for(int j=0;j<ny;j++) for(int i=0;i<nx;i++) {
        float ox=(x+(i+0.5f)/nx)*dx-0.5f, oy=(y+(j+0.5f)/ny)*dy-0.5f;
        float sx=ox, sy=oy;
        switch(orientation) {
            case 2: sx=w-1-ox; break;
            case 3: sx=w-1-ox; sy=h-1-oy; break;
            case 4: sy=h-1-oy; break;
            case 5: sx=oy; sy=ox; break;
            case 6: sx=oy; sy=h-1-ox; break;
            case 7: sx=w-1-oy; sy=h-1-ox; break;
            case 8: sx=w-1-oy; sy=ox; break;
        }
        sx=sx<0?0:(sx>w-1?w-1:sx); sy=sy<0?0:(sy>h-1?h-1:sy);
        int x0=(int)sx,y0=(int)sy,x1=x0+1<w?x0+1:x0,y1=y0+1<h?y0+1:y0;
        float fx=sx-x0,fy=sy-y0;
        for(int c=0;c<3;c++) {
            float a=src[(y0*w+x0)*3+c]*(1-fx)+src[(y0*w+x1)*3+c]*fx;
            float b=src[(y1*w+x0)*3+c]*(1-fx)+src[(y1*w+x1)*3+c]*fx;
            sums[c]+=a*(1-fy)+b*fy;
        }
    }
    int p=(y*outw+x)*4;
    for(int c=0;c<3;c++) dst[p+c]=(unsigned char)(sums[c]/(nx*ny)+0.5f);
    dst[p+3]=255;
    if(cube) {
        // Same 65^3 BGR nodes, tetrahedra and integer rounding as DisplayCube.Apply.
        // The last interval spans 252..255 instead of four values.
        int b=dst[p], g=dst[p+1], r=dst[p+2];
        const unsigned char* base=cube+4*((r>>2)*65*65+(g>>2)*65+(b>>2));
        int hi=(r&3)*(r>=252?4:3), mid=(g&3)*(g>=252?4:3), lo=(b&3)*(b>=252?4:3);
        int first=4*65*65, second=4*65, third=4;
        if(hi<mid){int t=hi;hi=mid;mid=t;t=first;first=second;second=t;}
        if(mid<lo){int t=mid;mid=lo;lo=t;t=second;second=third;third=t;}
        if(hi<mid){int t=hi;hi=mid;mid=t;t=first;first=second;second=t;}
        unsigned char* view=dst+(long long)outw*outh*4+p;
        for(int c=0;c<3;c++)
            view[c]=(base[c]*(12-hi)+base[first+c]*(hi-mid)+base[first+second+c]*(mid-lo)
                +base[4*(65*65+65+1)+c]*lo+6)/12;
        view[3]=255;
    }
}
