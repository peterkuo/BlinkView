using System;
using System.IO;
using System.Collections.Generic;
namespace BlinkView {
    static class HeicPlanChecks {
        static Dictionary<string,object> D(params object[] pairs) { var d=new Dictionary<string,object>();for(int i=0;i<pairs.Length;i+=2)d.Add((string)pairs[i],pairs[i+1]);return d; }
        static Dictionary<string,object> Stream(int index,int id) { return D("index",index,"id","0x"+id.ToString("x"),"codec_type","video","codec_name","hevc","width",1280,"height",720,"pix_fmt","yuv420p","disposition",D("default",1)); }
        static void Check(bool yes,string label) { if(!yes)throw new Exception("HEIC plan: "+label); }
        static bool Rejected(Dictionary<string,object> data) { try { HeicPlan.Build(data,1024,1);return false; }catch(NotSupportedException){return true;} }
        public static void Run() {
            var first=Stream(0,1);var root=D("streams",new object[]{first,Stream(1,2)});
            var plan=HeicPlan.Build(root,1024,1);Check(plan.OutputWidth==1024 && plan.OutputHeight==576 && plan.Filter.StartsWith("[0:0]scale_cuda="),"primary item and CUDA scaling");
            first["side_data_list"]=new object[]{D("side_data_type","Display Matrix","rotation",-90)};
            plan=HeicPlan.Build(root,1024,1);Check(plan.Width==720 && plan.Height==1280 && plan.Filter.Contains("transpose=clock"),"rotation");
            first["color_transfer"]="smpte2084";Check(Rejected(root),"HDR fallback");first.Remove("color_transfer");
            first["pix_fmt"]="yuv444p";Check(Rejected(root),"unsupported chroma fallback");first["pix_fmt"]="yuv420p";
            first["side_data_list"]=new object[]{D("side_data_type","Display Matrix","rotation",0,"displaymatrix","00000000: -65536 0 0\n00000001: 0 65536 0\n00000002: 0 0 1073741824")};Check(Rejected(root),"mirror fallback");
            string path=Path.Combine(Path.GetTempPath(),"BlinkView-heic-box-"+Guid.NewGuid().ToString("N"));
            try {
                File.WriteAllBytes(path,new byte[]{0,0,0,26,109,101,116,97,0,0,0,0,0,0,0,14,112,105,116,109,0,0,0,0,0,7});
                Check(HeicPlan.ReadPrimary(path)==7,"pitm version zero");
                File.WriteAllBytes(path,new byte[]{0,0,0,100,109,101,116,97});bool rejected=false;
                try{HeicPlan.ReadPrimary(path);}catch(InvalidDataException){rejected=true;}Check(rejected,"malformed box bounds");
            }finally{if(File.Exists(path))File.Delete(path);}
        }
    }
}
