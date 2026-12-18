// BlinkView 1443 CUDA research port of LibRaw 0.22.3 xtrans_demosaic.cpp
// Copyright 2019-2025 LibRaw LLC. Adapted 2026-12-18. LGPL 2.1.
// See BlinkView/licenses/libraw/{COPYRIGHT,raf/LICENSE.LGPL}.
// Compiled after GpuAhd/Lab.cu. Keep --fmad=false.
constexpr int Side=512, N=Side*Side;
struct Frame { U v[4]; };
struct Triple { U v[3]; };
struct Tables {
    short offsets[3][3][2][8];
    unsigned char pattern[6][6];
    int gr,gc,w,h,nx;
};
struct Tile {
    Triple rgb[8][N];
    short3 values[8][N];
    float drv[8][N];
    unsigned char homo[8][N];
};
static_assert(sizeof(Tile)==34*1024*1024 && sizeof(Tables)==344, "invalid ABI");
#define KERNEL(name) extern "C" __global__ void name(const Profile *profile,const Tables *a, \
    const Frame *src,Frame *dst,Tile *tiles,int first,int pass)
#define SITE \
    Tile &b=tiles[blockIdx.z]; \
    int job=first+blockIdx.z,top=3+(job/a->nx)*496,left=3+(job%a->nx)*496; \
    int x=blockIdx.x*blockDim.x+threadIdx.x,y=blockIdx.y*blockDim.y+threadIdx.y; \
    int r=top+y,c=left+x,k=y*Side+x,idx=r*a->w+c; \
    int rows=min(Side,a->h-top-3),cols=min(Side,a->w-left-3)
#define INNER(n) (x>=(n) && x<cols-(n) && y>=(n) && y<rows-(n))
__device__ int limitG(int g,const Frame &p){return max((int)p.v[1],min((int)p.v[3],g));}

// BlinkView 1445. This full-plane pass reads the original CFA and writes
// the complete destination. Only verified patterns reach this kernel.
// Paired non-green sites have the same six green neighbours, so they
// do not depend on the host scan's previous min/max accumulator.
KERNEL(greenRange) {
    int x=blockIdx.x*blockDim.x+threadIdx.x,y=blockIdx.y*blockDim.y+threadIdx.y;
    if(x>=a->w || y>=a->h)return;
    int i=y*a->w+x;
    Frame p=src[i];
    if(x>=2 && y>=2 && x<a->w-2 && y<a->h-2 && a->pattern[y%6][x%6]!=1){
        const short *d=a->offsets[y%3][x%3][0];
        int lo=65535,hi=0;
        #pragma unroll
        for(int j=0;j<6;j++){
            int v=src[i+d[j]].v[1];
            lo=min(lo,v);hi=max(hi,v);
        }
        p.v[1]=lo;p.v[3]=hi;
    }
    dst[i]=p;
}

KERNEL(startGreen) {
    SITE;
    if (!INNER(0)) return;
    const Frame *p=src+idx;
    int f=a->pattern[r%6][c%6];
    const short *h=a->offsets[r%3][c%3][0];
    int g[4];
    if(f!=1){
        g[0]=174*(p[h[1]].v[1]+p[h[0]].v[1])-46*(p[2*h[1]].v[1]+p[2*h[0]].v[1]);
        g[1]=223*p[h[3]].v[1]+33*p[h[2]].v[1]+92*(p->v[f]-p[-h[2]].v[f]);
        for(int d=2;d<4;d++){
            int i=h[d+2];
            g[d]=164*p[i].v[1]+92*p[-2*i].v[1]+33*(2*p->v[f]-p[3*i].v[f]-p[-3*i].v[f]);
        }
    }
    for(int d=0;d<4;d++){
        Triple t={{p->v[0],p->v[1],p->v[2]}};
        if(f!=1)t.v[1]=limitG(g[d]>>8,*p);
        b.rgb[d^int(r%3==a->gr)][k]=t;
    }
}
KERNEL(duplicate) {
    SITE;
    if(INNER(0)) for(int d=0;d<4;d++) b.rgb[d+4][k]=b.rgb[d][k];
}
KERNEL(refine) {
    SITE;
    int f=a->pattern[r%6][c%6];
    if(!INNER(2)||f==1)return;
    const short *hex=a->offsets[r%3][c%3][1];
    for(int d=3;d<6;d++){
        Triple *p=&b.rgb[4+((d-2)^int(r%3==a->gr))][k];
        int i=hex[d];
        int g=p[-2*i].v[1]+2*p[i].v[1]-p[-2*i].v[f]-2*p[i].v[f]+3*p->v[f];
        p->v[1]=limitG(g/3,src[idx]);
    }
}
KERNEL(solitary) {
    SITE;
    if(!INNER(2)||r%3!=a->gr||c%3!=a->gc)return;
    int base=a->pattern[r%6][(c+1)%6];
    if(base==1)return;
    for(int d=0;d<4;d++){
        Triple *p=&b.rgb[(pass?4:0)+d][k];
        int best[2]={}; float last=0;
        for(int q=0;q<1+int(d>=2);q++){
            int vertical=(d<2?d:q),v[2];
            float diff=0;
            for(int t=0;t<2;t++){
                int h=base^(2*(vertical^t)),i=(vertical?Side:1)<<t;
                int g=2*p->v[1]-p[i].v[1]-p[-i].v[1];
                v[h/2]=g+p[i].v[h]+p[-i].v[h];
                float delta=float(p[i].v[1])-p[-i].v[1]-p[i].v[h]+p[-i].v[h];
                diff+=delta*delta+float(g)*float(g);
            }
            if(!q||!(last<diff)){best[0]=v[0];best[1]=v[1];}
            last=diff;
        }
        p->v[0]=bounded(best[0]/2);p->v[2]=bounded(best[1]/2);
    }
}
KERNEL(opposite) {
    SITE;
    int f=2-a->pattern[r%6][c%6];
    if(!INNER(3)||f==1)return;
    int j=r%3!=a->gr?Side:1,h=3*(j^Side^1);
    for(int d=0;d<4;d++){
        Triple *p=&b.rgb[(pass?4:0)+d][k]; int g=p->v[1];
        int i=d>1||((d^j)&1)||abs(g-p[j].v[1])+abs(g-p[-j].v[1])<
            2*(abs(g-p[h].v[1])+abs(g-p[-h].v[1]))?j:h;
        p->v[f]=bounded((p[i].v[f]+p[-i].v[f]+2*g-p[i].v[1]-p[-i].v[1])/2);
    }
}
KERNEL(squareGreen) {
    SITE;
    if(!INNER(2)||r%3==a->gr||c%3==a->gc)return;
    const short *h=a->offsets[r%3][c%3][1];
    for(int d=0;d<4;d++){
        Triple *p=&b.rgb[(pass?4:0)+d][k];
        const Triple &u=p[h[2*d]],&v=p[h[2*d+1]];
        int weight=h[2*d]+h[2*d+1]?2:1;
        int g=(weight+1)*p->v[1]-weight*u.v[1]-v.v[1];
        for(int f=0;f<=2;f+=2)p->v[f]=bounded((g+weight*u.v[f]+v.v[f])/(weight+1));
    }
}
KERNEL(toLab) {
    SITE;
    if(!INNER(2))return;
    for(int d=0;d<8;d++){
        Triple p=b.rgb[d][k];
        b.values[d][k]=lab(profile,p.v[0],p.v[1],p.v[2]);
    }
}
KERNEL(derivative) {
    SITE;
    if(!INNER(3))return;
    const int offset[]={1,Side,Side+1,Side-1};
    for(int d=0;d<8;d++){
        int i=offset[d&3]; const short3 *p=&b.values[d][k];
        int g=2*p->x-p[i].x-p[-i].x;
        int a1=2*p->y-p[i].y-p[-i].y+g*500/232;
        int a2=2*p->z-p[i].z-p[-i].z-g*500/580;
        b.drv[d][k]=float(int(unsigned(g)*g+unsigned(a1)*a1+unsigned(a2)*a2));
    }
}
KERNEL(homogeneity) {
    SITE;
    if(!INNER(4)){
        for(int d=0;d<8;d++)b.homo[d][k]=0;
        return;
    }
    float t=b.drv[0][k];
    for(int d=1;d<8;d++)t=fminf(t,b.drv[d][k]);
    t*=8.f;
    for(int d=0;d<8;d++){
        int sum=0;
        for(int i=-1;i<=1;i++)for(int j=-1;j<=1;j++)sum+=b.drv[d][k+i*Side+j]<=t;
        b.homo[d][k]=sum;
    }
}
KERNEL(choose) {
    SITE;
    if(a->h-top<Side+4)rows=a->h-top+2;
    if(a->w-left<Side+4)cols=a->w-left+2;
    if(y<min(top,8)||x<min(left,8)||y>=rows-8||x>=cols-8)return;
    int score[8]={},peak=0;
    for(int d=0;d<8;d++){
        for(int v=-2;v<=2;v++)for(int u=-2;u<=2;u++)score[d]+=b.homo[d][k+v*Side+u];
        peak=max(peak,score[d]);
    }
    peak-=peak>>3;
    int count=0,sum[3]={};
    for(int d=0;d<8;d++){
        if(score[d]<score[d^4])score[d]=0;
        if(score[d]>=peak){
            for(int f=0;f<3;f++)sum[f]+=b.rgb[d][k].v[f];
            count++;
        }
    }
    for(int f=0;f<3;f++)dst[idx].v[f]=sum[f]/count;
}
