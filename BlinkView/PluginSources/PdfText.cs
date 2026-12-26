using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace BlinkViewPlugins {
    public static class Text {
        static string DirectoryPath {get{return Path.GetDirectoryName(typeof(Text).Assembly.Location);}}
        static string OpenCcPath {get{return Path.Combine(DirectoryPath,@"opencc\bin\opencc.exe");}}
        // Imports of the bundled x64 OpenCC CLI. Never load a DLL just to probe it.
        static readonly string[] RuntimeImports={"MSVCP140.dll","VCRUNTIME140.dll","VCRUNTIME140_1.dll"};
        [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
        static extern uint SearchPath(string path,string file,string extension,uint size,StringBuilder buffer,IntPtr part);
        static bool MissingFile(string path) {
            try {File.GetAttributes(path);return false;}
            catch(FileNotFoundException) {return true;}
            catch(DirectoryNotFoundException) {return true;}
        }
        public static bool MissingChineseRuntime() {
            if(!File.Exists(OpenCcPath))return false;
            foreach(string dll in RuntimeImports) {
                if(!MissingFile(Path.Combine(Environment.SystemDirectory,dll))||
                   !MissingFile(Path.Combine(Path.GetDirectoryName(OpenCcPath),dll)))continue;
                // Allow installations reachable through other search directories.
                if(SearchPath(null,dll,null,0,null,IntPtr.Zero)!=0)continue;
                int error=System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                if(error==2||error==3)return true;
            }
            return false;
        }
        static readonly Lazy<Dictionary<string,string>> japanese=new Lazy<Dictionary<string,string>>(()=>ReadDictionary("ja.tsv",StringComparer.Ordinal));
        static readonly Lazy<Dictionary<string,string>> portuguese=new Lazy<Dictionary<string,string>>(()=>ReadDictionary("pt-pt.tsv",StringComparer.OrdinalIgnoreCase));
        static readonly Regex words=new Regex(@"[\p{L}\p{M}]+(?:-[\p{L}\p{M}]+)*",RegexOptions.CultureInvariant);
        static readonly CultureInfo pt=CultureInfo.GetCultureInfo("pt-PT");
        static Dictionary<string,string> ReadDictionary(string file,StringComparer comparer) {
            var map=new Dictionary<string,string>(comparer);
            foreach(string line in File.ReadLines(Path.Combine(DirectoryPath,file),Encoding.UTF8)) {
                if(line.StartsWith("#",StringComparison.Ordinal))continue;
                int tab=line.IndexOf('\t');
                if(tab>0&&tab<line.Length-1)map[line.Substring(0,tab)]=line.Substring(tab+1);
            }
            return map;
        }
        public static string Convert(int mode,string text,CancellationToken token) {
            if(mode==0)return ConvertChinese(text,OpenCcPath,token);
            if(mode==1) {
                var map=japanese.Value;
                var result=new StringBuilder(text.Length);
                foreach(char ch in text) {
                    token.ThrowIfCancellationRequested();
                    string replacement;
                    if(map.TryGetValue(ch.ToString(),out replacement))result.Append(replacement);else result.Append(ch);
                }
                return result.ToString();
            }
            var spellings=portuguese.Value;
            return words.Replace(text.Normalize(),match=>{
                token.ThrowIfCancellationRequested();
                string value;
                if(!spellings.TryGetValue(match.Value,out value))return match.Value;
                if(match.Value==match.Value.ToUpper(pt))return value.ToUpper(pt);
                if(Char.IsUpper(match.Value[0]))return Char.ToUpper(value[0],pt)+value.Substring(1);
                return value;
            });
        }

        public static string ConvertChinese(string text,string executable,CancellationToken token) {
            return ConvertOpenCc(text,executable,"s2tw.json",token);
        }

        // These values match PdfTextRule in the host. Convert remains available to older BlinkView versions.
        static string OpenCcConfig(int rule) {
            switch(rule) {
                case 1:return "s2tw.json";
                case 2:return "s2twp.json";
                case 3:return "tw2s.json";
                default:return null;
            }
        }

        public static bool SupportsRule(int rule) {
            if(rule==4)return File.Exists(Path.Combine(DirectoryPath,"ja.tsv"));
            if(rule==5)return File.Exists(Path.Combine(DirectoryPath,"pt-pt.tsv"));
            string config=OpenCcConfig(rule);
            return config!=null&&File.Exists(OpenCcPath)&&File.Exists(Path.Combine(DirectoryPath,@"opencc\share\opencc",config));
        }

        public static string ConvertPage(int rule,string text,CancellationToken token) {
            if(rule==4)return Convert(1,text,token);
            if(rule==5)return Convert(2,text,token);
            string config=OpenCcConfig(rule);
            return config==null?null:ConvertOpenCc(text,OpenCcPath,config,token);
        }

        static string ConvertOpenCc(string text,string executable,string config,CancellationToken token) {
            if(String.IsNullOrEmpty(executable)||text==null)return null;
            token.ThrowIfCancellationRequested();
            var utf8=new UTF8Encoding(false,true);
            byte[] bytes;
            try {bytes=utf8.GetBytes(text);} catch(EncoderFallbackException) {return null;}
            var options=new ProcessStartInfo(executable,"-c "+config) {UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=utf8};
            using(var process=Process.Start(options)) {
                if(process==null)return null;
                using(token.Register(()=>{try {if(!process.HasExited)process.Kill();}catch(System.ComponentModel.Win32Exception){}catch(InvalidOperationException){}})) {
                    try {
                        var output=process.StandardOutput.ReadToEndAsync();
                        var errors=process.StandardError.ReadToEndAsync();
                        var write=process.StandardInput.BaseStream.WriteAsync(bytes,0,bytes.Length,token);
                        if(!write.Wait(3000,token))return null;
                        process.StandardInput.Close();
                        if(!process.WaitForExit(3000)||!output.Wait(1000,token)||!errors.Wait(1000,token)||process.ExitCode!=0)return null;
                        return output.Result;
                    } finally {try {if(!process.HasExited)process.Kill();}catch(System.ComponentModel.Win32Exception){}catch(InvalidOperationException){}}
                }
            }
        }

    }
}
