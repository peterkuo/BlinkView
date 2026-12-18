#include <cstdio>
#include <cstddef>
#include "NIS_Config.h"
int main() {
 const int sizes[][4]={{1920,1080,3840,2160},{191,107,299,199},{16,16,32,32}};
 for(auto& s:sizes) for(int sharp:{0,25,50,75,100}) {
  NISConfig c={}; if(!NVScalerUpdateConfig(c,sharp/100.f,0,0,s[0],s[1],s[0],s[1],0,0,s[2],s[3],s[2],s[3])) return 1;
  fwrite(s,4,4,stdout);fwrite(&sharp,4,1,stdout);fwrite(&c,1,112,stdout);
 }
}
