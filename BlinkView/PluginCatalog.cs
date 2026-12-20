using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace BlinkView {
    // The manifest contains data only. Opening preferences does not run provider code.
    sealed class PluginPackage {
        public int api {get;set;}
        public string id {get;set;}
        public string name {get;set;}
        public string description {get;set;}
        public PluginEntry[] entries {get;set;}
        // Set by discovery only, never populated by the public manifest.
        internal string ExternalDirectory;
        internal Lazy<Assembly> ExternalAssembly;
    }
    sealed class PluginEntry {
        public string kind {get;set;}
        public string key {get;set;}
        public string type {get;set;}
        public string label {get;set;}
        public string target {get;set;}
        public int option {get;set;}
        public string[] sliders {get;set;}
        public string[] families {get;set;}
        public string ink {get;set;}
        public string paper {get;set;}
        internal int Ink,Paper;
        internal bool Declarative {
            get {
                return String.IsNullOrEmpty(type)&&((kind=="font"&&families!=null&&families.Length>0&&!families.Any(String.IsNullOrWhiteSpace))||
                    (kind=="palette"&&PdfPalette.TryParseColor(ink??"",out Ink)&&PdfPalette.TryParseColor(paper??"",out Paper)));
            }
        }
        internal PluginPackage Package;
        internal string Identity {get{return Package.id+"/"+key;}}
        internal string Title {get{return String.IsNullOrWhiteSpace(label)?Package.name:label;}}
        readonly Dictionary<string,Delegate> bindings=new Dictionary<string,Delegate>();
        internal T Bind<T>(string method) where T:class {
            lock(bindings) {
                Delegate value;
                if(!bindings.TryGetValue(method,out value)) {
                    value=OptionalPlugins.LoadMethod<T>(Package.id,type,method) as Delegate;
                    bindings.Add(method,value);
                }
                return value as T;
            }
        }
    }
    static class PluginCatalog {
        static readonly string[] kinds={"text","palette","info","font","selection","image"};
        static readonly string[] reserved={"pdf-text","pdf-colors","photo-info","pdf-fonts","google-translate","detail-view"};
        static readonly Regex identifier=new Regex(@"^[a-z0-9][a-z0-9-]{0,63}$");
        static readonly Lazy<PluginPackage[]> packages=new Lazy<PluginPackage[]>(Discover);
        internal static PluginPackage[] Packages {get{return packages.Value;}}
        internal static string BuiltInRoot {
            get {
                string folder=PackagePaths.IsPackaged?Path.GetDirectoryName(typeof(PluginCatalog).Assembly.Location):AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(folder,"plugins");
            }
        }
        internal static bool Official(string id){return reserved.Contains(id);}
        internal static PluginPackage Find(string id){return Packages.FirstOrDefault(p=>p.id==id);}
        internal static IEnumerable<PluginEntry> Extra(string kind) {
            return Packages.Where(p=>OptionalPlugins.Enabled(p.id)).SelectMany(p=>p.entries)
                .Where(e=>e.kind==kind&&!Primary(e));
        }
        internal static bool Primary(PluginEntry entry) {
            int i=Array.IndexOf(reserved,entry.Package.id);
            return i>=0&&entry.kind==kinds[i]&&entry==entry.Package.entries.FirstOrDefault(e=>e.kind==kinds[i]);
        }
        static PluginPackage[] Discover() {
            var result=new List<PluginPackage>();
            Scan(result,BuiltInRoot,null);
            if(PackagePaths.IsPackaged) {
                string approval=PackageExtras.ApprovedFingerprint(false);
                if(approval!=null) {
                    try {Scan(result,PackageExtras.Folder(false),approval);}
                    catch(Exception ex) {AppLog.Write("Plugin","Package plug-ins unavailable",ex);}
                }
            }
            return result.ToArray();
        }
        static void Scan(List<PluginPackage> result,string root,string approval) {
            if(!Directory.Exists(root))return;
            try {
                foreach(string directory in Directory.GetDirectories(root).OrderBy(p=>p,StringComparer.Ordinal)) {
                    string path=Path.Combine(directory,"plugin.json");
                    if(!File.Exists(path))continue;
                    try {
                        if(new FileInfo(path).Length>65536)throw new InvalidDataException("Manifest too large");
                        var p=new JavaScriptSerializer().Deserialize<PluginPackage>(File.ReadAllText(path));
                        if(p==null||p.api!=1||!identifier.IsMatch(p.id??"")||p.id!=Path.GetFileName(directory)||
                            String.IsNullOrWhiteSpace(p.name)||p.entries==null||p.entries.Length==0)throw new InvalidDataException("Invalid plug-in package");
                        if(approval!=null&&(Official(p.id)||result.Any(other=>other.id==p.id)))continue;
                        var keys=new HashSet<string>();
                        foreach(var e in p.entries) {
                            if(e==null||!kinds.Contains(e.kind)||!identifier.IsMatch(e.key??"")||
                                !keys.Add(e.key)||(!e.Declarative&&
                                (String.IsNullOrWhiteSpace(e.type)||!File.Exists(Path.Combine(directory,p.id+".dll")))))throw new InvalidDataException("Invalid capability");
                            if(e.sliders!=null&&(e.sliders.Length>8||e.sliders.Any(String.IsNullOrWhiteSpace)))throw new InvalidDataException("Invalid sliders");
                            e.Package=p;
                            if(Primary(e)&&e.Declarative)throw new InvalidDataException("Official entry requires DLL");
                        }
                        if(approval!=null) {
                            p.ExternalDirectory=directory;
                            p.ExternalAssembly=new Lazy<Assembly>(()=> {
                                string dll=Path.Combine(directory,p.id+".dll");
                                // Hold the primary DLL read-only from validation
                                // through loading. Bind once per package, not per call.
                                using(File.OpenRead(dll)) {
                                    if(approval!=PackageExtras.ApprovedFingerprint(false))return null;
                                    var assembly=Assembly.LoadFrom(dll);
                                    if(!String.Equals(assembly.Location,dll,StringComparison.OrdinalIgnoreCase))return null;
                                    return assembly;
                                }
                            });
                        }
                        result.Add(p);
                    } catch(Exception ex){AppLog.Write("Plugin",path,ex);}
                }
            } catch(IOException ex){AppLog.Write("Plugin",root,ex);}
            catch(UnauthorizedAccessException ex){AppLog.Write("Plugin",root,ex);}
        }
    }
}
