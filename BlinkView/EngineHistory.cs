using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace BlinkView {
    // Local performance hints only. The selector owns serialization and merging
    // late restores with observations already made by the current process.
    internal static class EngineHistory {
        static int started,scheduled;
        static volatile string file;
        static Func<string> pending;
        static readonly Timer timer=new Timer(Save,null,Timeout.Infinite,Timeout.Infinite);
        static readonly Encoding utf8=new UTF8Encoding(false,true);
        const int MaxBytes=1024*1024; // Reject oversized or corrupt metadata, keep the in-memory policy.

        internal static void Start(Action<string> restore) {
            if(Settings.Temporary || Interlocked.Exchange(ref started,1)!=0)return;
            try {
                ThreadPool.QueueUserWorkItem(delegate {
                    try {
                        if(Settings.Temporary)return;
                        string root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                        if(String.IsNullOrEmpty(root))return;
                        string path=Path.Combine(root,"BlinkView","engines-"+Fingerprint()+".txt");
                        restore(Read(path));
                        file=path;
                        Schedule();
                    } catch(Exception) { /* A failed restore leaves learning memory-only. */ }
                });
            } catch(Exception) { }
        }

        internal static void Changed(Func<string> snapshot) {
            if(Settings.Temporary || snapshot==null)return;
            Interlocked.Exchange(ref pending,snapshot);
            Schedule();
        }
        static void Schedule() {
            if(file==null || Volatile.Read(ref pending)==null || Interlocked.CompareExchange(ref scheduled,1,0)!=0)return;
            // Coalesce bursts from the first change, so continuous paging cannot starve saves.
            timer.Change(1000,Timeout.Infinite);
        }
        static void Save(object unused) {
            try {
                var snapshot=Interlocked.Exchange(ref pending,null);
                if(snapshot!=null && !Settings.Temporary)Write(file,snapshot());
            } catch(Exception) { }
            finally {
                Interlocked.Exchange(ref scheduled,0);
                Schedule();
            }
        }

        internal static string Fingerprint() {
            var key=new StringBuilder("engine-v1|").Append(Environment.OSVersion.Version);
            key.Append('|').Append(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","CurrentBuildNumber",""));
            key.Append('|').Append(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString",""));
            key.Append('|').Append(Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture));
            // Display class covers secondary adapters too. Never include device instance IDs.
            using(var display=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}")) {
                if(display!=null) {
                    var names=display.GetSubKeyNames();
                    Array.Sort(names,StringComparer.Ordinal);
                    foreach(string name in names) {
                        int index;
                        if(!Int32.TryParse(name,out index))continue;
                        using(var gpu=display.OpenSubKey(name)) {
                            if(gpu!=null)key.Append('|').Append(gpu.GetValue("DriverDesc")).Append('|')
                                .Append(gpu.GetValue("MatchingDeviceId")).Append('|').Append(gpu.GetValue("DriverVersion"));
                        }
                    }
                }
            }
            foreach(string name in new[]{@"native\ffmpeg\avcodec-63.dll",@"native\ffmpeg\avutil-61.dll",
                @"native\ffmpeg\swscale-10.dll",@"native\ffmpeg\swresample-7.dll",@"native\libdeflate.dll",
                @"native\deflate.dll",@"native\ffmpeg\libdeflate.dll","libdeflate.dll",
                Path.Combine(Environment.SystemDirectory,"WindowsCodecs.dll")}) {
                var lib=new FileInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name));
                key.Append('|').Append(name);
                if(lib.Exists)key.AppendFormat(CultureInfo.InvariantCulture,"={0}/{1}",lib.Length,lib.LastWriteTimeUtc.Ticks);
            }
            using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(utf8.GetBytes(key.ToString()))).Replace("-","");
        }

        internal static string Read(string path) {
            try {
                using(var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)) {
                    if(input.Length>MaxBytes)return "";
                    using(var reader=new StreamReader(input,utf8,false))return reader.ReadToEnd();
                }
            } catch(Exception) {return "";}
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern bool MoveFileEx(string source,string destination,uint flags);
        internal static bool Write(string path,string contents) {
            // Same-directory rename with MOVEFILE_REPLACE_EXISTING also covers two
            // instances racing on first write. Last complete snapshot wins.
            string temp=null;
            try {
                if(contents==null || utf8.GetByteCount(contents)>MaxBytes)return false;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                using(var output=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(output,utf8))writer.Write(contents);
                if(!MoveFileEx(temp,path,1))return false;
                temp=null;
                return true;
            } catch(Exception) {return false;}
            finally {if(temp!=null)try {File.Delete(temp);}catch(Exception) {}}
        }
    }
}
