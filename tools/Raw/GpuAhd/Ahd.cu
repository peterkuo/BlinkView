// Independent AHD arithmetic for the LibRaw 0.22.3 comparison. One strip of
// working data, six extra rows. Each stage shrinks the valid area by one.
// All launches share one stream. Global coordinates determine the CFA.
struct Band {
    int w, rows, origin;
    unsigned cfa;
    ushort4 *frame;
    U *rgb;
    short3 *labs;
    uchar2 *scores;
    int n;
    __device__ Band(ushort4 *pixels,int width,int h,int y,unsigned pattern,void *scratch) {
        frame=pixels; w=width; rows=h; origin=y; cfa=pattern; n=w*h;
        rgb=(U*)scratch;
        labs=(short3*)(rgb+6*n);
        scores=(uchar2*)(labs+2*n);
    }
    __device__ int colour(int x,int y) const {
        return (cfa >> (4*((y+origin)&1)+2*(x&1))) & 3;
    }
    __device__ int sample(int x,int y) const {
        int index=(y+origin)*w+x;
        return ((const U*)frame)[4*index+colour(x,y)];
    }
};
// The output of the first pass occupies just the two green planes. Keeping
// them separate lets the second pass fill the red and blue planes safely.
#define PASS(name,margin) extern "C" __global__ void name( \
    const Profile *profile, ushort4 *pixels,int width,int rows,int y0,unsigned pattern,void *work) { \
    int x=blockIdx.x*blockDim.x+threadIdx.x, y=blockIdx.y*blockDim.y+threadIdx.y; \
    if(x<margin+2 || x>=width-margin-2 || y<margin || y>=rows-margin) return; \
    Band f(pixels,width,rows,y0,pattern,work); \
    int i=y*width+x, n=f.n, c=f.colour(x,y);

PASS(greens,0)
    int measured=f.sample(x,y);
    #pragma unroll
    for(int d=0;d<2;d++) {
        int g=measured;
        if(c!=1) {
            int dx=1-d,dy=d;
            int a=f.sample(x-dx,y-dy),b=f.sample(x+dx,y+dy);
            int lap=2*measured-f.sample(x-dx*2,y-dy*2)-f.sample(x+dx*2,y+dy*2);
            int est=(2*(a+b)+lap)>>2;
            g=max(min(a,b),min(max(a,b),est));
        }
        f.rgb[(1+d*3)*n+i]=g;
    }
}
__device__ int chroma(const Band &f,const U *g,int x,int y) {
    return f.sample(x,y)-g[y*f.w+x];
}
PASS(colours,1)
    #pragma unroll
    for(int d=0;d<2;d++) {
        U *base=f.rgb+3*n*d;
        const U *gp=base+n;
        int g=gp[i],r,b;
        if(c==1) {
            int h=bounded(g+((chroma(f,gp,x-1,y)+chroma(f,gp,x+1,y))>>1));
            int v=bounded(g+((chroma(f,gp,x,y-1)+chroma(f,gp,x,y+1))>>1));
            bool redRow=f.colour(x+1,y)==0;
            r=redRow?h:v;
            b=redRow?v:h;
        } else {
            int sum=chroma(f,gp,x-1,y-1)+chroma(f,gp,x-1,y+1)
                   +chroma(f,gp,x+1,y-1)+chroma(f,gp,x+1,y+1);
            int other=bounded(g+((sum+1)>>2)), here=f.sample(x,y);
            r=c==0?here:other;
            b=c==0?other:here;
        }
        base[i]=r;
        base[2*n+i]=b;
        f.labs[n*d+i]=lab(profile,r,g,b);
    }
}
PASS(homogeneity,2)
    unsigned l[8],ch[8];
    #pragma unroll
    for(int j=0;j<8;j++) {
        int delta=(j&2)?width:1;
        int p=i+(j>=4?n:0);
        short3 a=f.labs[p],b=f.labs[p+((j&1)?delta:-delta)];
        l[j]=abs((int)a.x-b.x);
        int u=a.y-b.y,v=a.z-b.z;
        ch[j]=(unsigned)u*u+(unsigned)v*v;
    }
    unsigned light=min(max(l[0],l[1]),max(l[6],l[7]));
    unsigned colour=min(max(ch[0],ch[1]),max(ch[6],ch[7]));
    int a=0,b=0;
    #pragma unroll
    for(int j=0;j<4;j++) {
        a+=(l[j]<=light && ch[j]<=colour);
        b+=(l[j+4]<=light && ch[j+4]<=colour);
    }
    f.scores[i]=make_uchar2(a,b);
}
PASS(merge,3)
    int vote=0;
    #pragma unroll
    for(int k=-1;k<=1;k++) {
        #pragma unroll
        for(int j=-1;j<=1;j++) {
            uchar2 pair=f.scores[i+k*width+j];
            vote+=(int)pair.x-pair.y;
        }
    }
    // Preserve lane 4 and every measured value, including across bands.
    U *out=(U*)(pixels+i+y0*width);
    #pragma unroll
    for(int k=0;k<3;k++) if(k!=c) {
        int a=f.rgb[k*n+i],b=f.rgb[(k+3)*n+i];
        out[k]=vote>0?a:vote<0?b:(a+b)>>1;
    }
}
