using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// Private worker protocol for the 1449 lab only. No window, catalog or user data.
static class RawCheck {
    [DllImport("kernel32.dll")] static extern bool IsProcessorFeaturePresent(uint feature);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool DuplicateHandle(
        IntPtr from,SafePipeHandle pipe,IntPtr to,out IntPtr copy,uint access,bool inherit,uint options);

    // The Bayer input follows TrustLab1449/Probe.cs. The 6x6 input is tall
    // enough for two of the X-Trans worker's 496-row OpenMP work units.
    static string MakeDng(string dir,bool xtrans) {
        int w=xtrans?768:512,h=xtrans?768:384;
        string path=Path.Combine(dir,Guid.NewGuid().ToString("N")+".dng");
        using(var b=new BinaryWriter(File.Open(path,FileMode.CreateNew))) {
            b.Write((ushort)0x4949); b.Write((ushort)42); b.Write(8); b.Write((ushort)20);
            Action<int,int,int,int> tag=(id,type,n,value)=>{b.Write((ushort)id); b.Write((ushort)type); b.Write(n); b.Write(value);};
            tag(254,4,1,0);tag(256,4,1,w);tag(257,4,1,h);tag(258,3,1,16);
            tag(259,3,1,1);tag(262,3,1,32803);tag(271,2,4,0x42414c);tag(272,2,4,0x574152);
            tag(273,4,1,512);tag(277,3,1,1);tag(278,4,1,h);tag(279,4,1,w*h*2);
            tag(284,3,1,1);tag(33421,3,2,xtrans?0x60006:0x20002);
            tag(33422,1,xtrans?36:4,xtrans?336:0x02010100);
            tag(50706,1,4,0x401);tag(50707,1,4,0x101);tag(50717,4,1,65535);
            tag(50721,10,9,256);tag(50778,3,1,21);b.Write(0);
            b.BaseStream.Position=256;
            for(int i=0;i<9;i++){b.Write(i%4==0?1:0);b.Write(1);}
            if(xtrans) {
                b.BaseStream.Position=336;
                b.Write(new byte[]{1,2,1,1,0,1, 0,1,0,2,1,2, 1,2,1,1,0,1,
                                   1,0,1,1,2,1, 2,1,2,0,1,0, 1,0,1,1,2,1});
            }
            b.BaseStream.Position=512;
            for(int y=0;y<h;y++) for(int x=0;x<w;x++)
                b.Write((ushort)(3000+(xtrans?60:96)*x+12*y));
        }
        return path;
    }

    static string Hash(Stream bytes) {
        using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
    }

    static void AssertModule(Process p,string root,string relative) {
        string expected=Path.Combine(root,relative);
        foreach(ProcessModule m in p.Modules) {
            if(!String.Equals(m.ModuleName,Path.GetFileName(expected),StringComparison.OrdinalIgnoreCase))continue;
            if(!String.Equals(m.FileName,expected,StringComparison.OrdinalIgnoreCase))
                throw new Exception("Unexpected module path "+m.FileName);
            using(var stream=File.OpenRead(m.FileName))Console.WriteLine("LOADED pid="+p.Id+" "+relative+" SHA256="+Hash(stream));
            return;
        }
        throw new Exception("Missing worker module "+relative);
    }

    static void Test(string name,string option,string file,int width,int height,string root,TextWriter report) {
        bool bayer=option=="--raw-bayer",xt=option=="--raw-session-xtrans",omp=option=="--raw-session-raf";
        var start=new ProcessStartInfo(Path.Combine(root,"BlinkView.exe"),option) {
            UseShellExecute=false,WorkingDirectory=root,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true
        };
        start.EnvironmentVariables["OMP_WAIT_POLICY"]="PASSIVE";
        Console.WriteLine("CHECK "+name+" "+option);
        using(var pipe=bayer?new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.None):null)
        using(var p=Process.Start(start))
        using(var watchdog=new Timer(delegate(object state) {
            try{if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}
        },null,90000,Timeout.Infinite)) {
            try {
                var input=new BinaryWriter(p.StandardInput.BaseStream);
                if(bayer) {
                    // Match the bundled session's separate reply pipe. Library
                    // diagnostics on stdout cannot become false pixel data.
                    p.BeginOutputReadLine();
                    IntPtr client;
                    if(!DuplicateHandle(GetCurrentProcess(),pipe.ClientSafePipeHandle,p.Handle,out client,0,false,2))
                        throw new System.ComponentModel.Win32Exception();
                    pipe.DisposeLocalCopyOfClientHandle();
                    input.Write(client.ToInt64());
                }
                var output=new BinaryReader(bayer?(Stream)pipe:p.StandardOutput.BaseStream);
                input.Write(49);
                if(bayer) { input.Write(false);input.Write(false);input.Write(false); }
                else input.Write((byte)1);
                input.Write(file);
                input.Flush();
                if(bayer && output.ReadInt32()!=2)throw new Exception("Expected RawSpeed3 CPU");
                if(xt && (output.ReadInt32()<1 || output.ReadInt32()<1))throw new Exception("Invalid preliminary geometry");
                int w=output.ReadInt32(),h=output.ReadInt32();
                if(w!=width||h!=height)throw new Exception("Unexpected geometry "+w+"x"+h);
                int size=checked(w*h*3);
                byte[] rgb=output.ReadBytes(size);
                if(rgb.Length!=size || output.ReadInt32()!=49)throw new Exception("Incomplete reply");
                if(name.StartsWith("synthetic") && rgb[0]==rgb[size-3])throw new Exception("Missing input gradient");
                string digest;
                using(var pixels=new MemoryStream(rgb,false))digest=Hash(pixels);
                p.Refresh();
                AssertModule(p,root,"BlinkView.exe");
                if(bayer) {
                    AssertModule(p,root,@"native\bayer\bvraw.dll");
                    AssertModule(p,root,@"native\bayer\RawSpeed3.dll");
                } else AssertModule(p,root,xt?@"native\bayer\libraw.dll":omp?@"native\raf\libraw.dll":@"native\libraw.dll");
                input.Close();
                if(!p.WaitForExit(10000) || p.ExitCode!=0)throw new Exception("Worker shutdown failed");
                string row=String.Join(",",name,option,w,h,digest);
                report.WriteLine(row);
                Console.WriteLine("PASS RGB "+row);
            } catch {
                if(p.WaitForExit(1000))Console.Error.WriteLine("worker exit="+p.ExitCode);
                throw;
            } finally { if(!p.HasExited)p.Kill(); }
        }
    }

    static int Main(string[] args) {
        try {
            // The binary protocol does not permit UTF-8 BOM bytes on stdin.
            if(Console.InputEncoding.GetPreamble().Length!=0) Console.InputEncoding=new UTF8Encoding(false);
            string root=args[0],dir=args[1];
            using(var report=new StreamWriter(File.Open(args[2],FileMode.CreateNew))) {
                string cfa=MakeDng(dir,false),xt=MakeDng(dir,true);
                report.WriteLine("Input,Mode,Width,Height,RGB_SHA256");
                Test("syntheticRGGB","--raw-session",cfa,512,384,root,report);
                Test("synthetic6x6","--raw-session-raf",xt,768,768,root,report);
                bool avx2=IsProcessorFeaturePresent(40);
                if(avx2)Test("synthetic6x6","--raw-session-xtrans",xt,768,768,root,report);
                else Console.WriteLine("UNTESTED AVX2 workers unavailable");
                string raf=Path.Combine(dir,"rpu1301.raf"),nef=Path.Combine(dir,"rpu3582.nef");
                if(File.Exists(raf)) {
                    Test("X70","--raw-session-raf",raf,4934,3296,root,report);
                    if(avx2)Test("X70","--raw-session-xtrans",raf,4934,3296,root,report);
                }
                if(avx2 && File.Exists(nef))Test("Z6","--raw-bayer",nef,6064,4040,root,report);
            }
            return 0;
        } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
