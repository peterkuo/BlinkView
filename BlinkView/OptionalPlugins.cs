using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Linq;
using System.Threading;

namespace BlinkView {
    static class OptionalPlugins {
        public const string Fonts="pdf-fonts", Text="pdf-text", Google="google-translate", Photo="photo-info", Details="detail-view", Colors="pdf-colors";
        const string SettingsFile="BlinkView.plugins.ini";
        static readonly HashSet<string> disabledAtStartup;
        static OptionalPlugins() {disabledAtStartup=ReadDisabled();}

        static string PortableSettings {get{return Path.Combine(PackagePaths.SettingsRoot,SettingsFile);}}
        static string UserSettings {get{return Path.Combine(AppLog.LogDirectory,SettingsFile);}}

        public static HashSet<string> ReadDisabled() {
            var disabled=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string path=File.Exists(PortableSettings)?PortableSettings:UserSettings;
            try {
                if(File.Exists(path)) {
                    foreach(string line in File.ReadAllLines(path)) {
                        string id=line.Trim();
                        if(id.Length>0&&!id.StartsWith("#",StringComparison.Ordinal))disabled.Add(id);
                    }
                }
            } catch(IOException ex) {AppLog.Write("Plugin","Could not read plug-in settings",ex);}
            catch(UnauthorizedAccessException ex) {AppLog.Write("Plugin","Could not read plug-in settings",ex);}
            return disabled;
        }

        public static void SaveEnabledChanges(IEnumerable<KeyValuePair<string,bool>> changes) {
            var disabled=ReadDisabled();
            foreach(var change in changes) {
                if(change.Value)disabled.Remove(change.Key);
                else disabled.Add(change.Key);
            }
            var lines=new[]{"# BlinkView plug-ins disabled at startup"}.Concat(disabled.OrderBy(id=>id,StringComparer.Ordinal)).ToArray();
            try {
                Settings.WriteIniAtomic(PortableSettings,lines);
                return;
            } catch(IOException) {if(PackagePaths.IsPackaged||File.Exists(PortableSettings))throw;}
            catch(UnauthorizedAccessException) {if(PackagePaths.IsPackaged||File.Exists(PortableSettings))throw;}
            Settings.WriteIniAtomic(UserSettings,lines);
        }

        public static string DirectoryFor(string id) {
            if(PackagePaths.IsPackaged&&!PluginCatalog.Official(id)) {
                var package=PluginCatalog.Find(id);
                if(package!=null&&package.ExternalDirectory!=null)return package.ExternalDirectory;
            }
            return Path.Combine(PluginCatalog.BuiltInRoot,id);
        }
        internal static bool Enabled(string id){return !disabledAtStartup.Contains(id);}
        public static bool Installed(string id) {
            if(PackagePaths.IsPackaged&&!PluginCatalog.Official(id))return PluginCatalog.Find(id)!=null;
            if(File.Exists(Path.Combine(DirectoryFor(id),"plugin.json")))return PluginCatalog.Find(id)!=null;
            if(!PluginCatalog.Official(id))return false;
            if(!File.Exists(Path.Combine(DirectoryFor(id),id+".dll")))return false;
            try {return File.ReadLines(Path.Combine(DirectoryFor(id),"plugin.txt")).FirstOrDefault()=="BlinkView plugin 1";}
            catch(IOException) {return false;}
            catch(UnauthorizedAccessException) {return false;}
        }
        public static string Executable(string id,string relativePath) {
            if(!Installed(id))return null;
            string file=Path.Combine(DirectoryFor(id),relativePath);
            return File.Exists(file)?file:null;
        }

        internal static T Bind<T>(string id,string type,string method) where T:class {
            if(disabledAtStartup.Contains(id)||!Installed(id))return null;
            var package=PluginCatalog.Find(id);
            if(package!=null) {
                var provider=package.entries.FirstOrDefault(PluginCatalog.Primary);
                return provider==null?null:provider.Bind<T>(method);
            }
            return LoadMethod<T>(id,"BlinkViewPlugins."+type,method);
        }
        internal static T LoadMethod<T>(string id,string type,string method) where T:class {
            try {
                var package=PackagePaths.IsPackaged?PluginCatalog.Find(id):null;
                if(PackagePaths.IsPackaged&&package==null&&!PluginCatalog.Official(id))return null;
                var assembly=package!=null&&package.ExternalAssembly!=null?package.ExternalAssembly.Value:
                    Assembly.LoadFrom(Path.Combine(DirectoryFor(id),id+".dll"));
                if(assembly==null)return null;
                if(PackagePaths.IsPackaged&&!String.Equals(assembly.Location,Path.Combine(DirectoryFor(id),id+".dll"),
                    StringComparison.OrdinalIgnoreCase))return null;
                var entry=assembly.GetType(type,true).GetMethod(method,BindingFlags.Static|BindingFlags.Public);
                if(entry==null)return null;
                return Delegate.CreateDelegate(typeof(T),entry,false) as T;
            } catch(Exception ex) {
                AppLog.Write("Plugin","Could not load "+id,ex);
                return null;
            }
        }
    }

    static class PhotoInfoPlugin {
        internal delegate Dictionary<string,string> ReadSettings(string path,CancellationToken token);
        internal static bool Available {get{return Reader.Value!=null||PluginCatalog.Extra("info").Any();}}
        internal static Dictionary<string,string> ReadAll(string path,CancellationToken token) {
            var values=new Dictionary<string,string>();
            if(Reader.Value!=null) {
                try {values=Reader.Value(path,token)??values;}
                catch(OperationCanceledException){throw;}
                catch(Exception ex){AppLog.Write("Plugin",OptionalPlugins.Photo,ex);if(!PluginCatalog.Extra("info").Any())throw;}
            }
            foreach(var entry in PluginCatalog.Extra("info")) {
                if(entry.target=="raw-manual")continue;
                token.ThrowIfCancellationRequested();
                try {
                    var read=entry.Bind<ReadSettings>("Read");
                    if(read==null)continue;
                    var fields=read(path,token);
                    if(fields!=null)foreach(var field in fields)values[entry.Identity+"\n"+field.Key]=field.Value;
                } catch(OperationCanceledException){throw;}
                catch(Exception ex){AppLog.Write("Plugin",entry.Identity,ex);}
            }
            return values;
        }
        internal static readonly Lazy<ReadSettings> Reader=new Lazy<ReadSettings>(()=>OptionalPlugins.Bind<ReadSettings>(OptionalPlugins.Photo,"PhotoInfo","Read"));
    }

    static class DetailViewPlugin {
        internal delegate System.Windows.Media.Imaging.BitmapSource RenderRegion(System.Windows.Media.Imaging.BitmapSource source,
            System.Windows.Int32Rect output,System.Windows.Int32Rect selection,int tone,int color,int sharp,double dx,double dy,int noise,CancellationToken token);
        static readonly Lazy<RenderRegion> render=new Lazy<RenderRegion>(()=>OptionalPlugins.Bind<RenderRegion>(OptionalPlugins.Details,"DetailView","RenderStack"));
        public static RenderRegion Render {get{return render.Value;}}
        internal delegate BitmapSource AdvancedRender(BitmapSource source,Int32Rect output,Int32Rect selection,int[] settings,double dx,double dy,CancellationToken token);
        static readonly Lazy<AdvancedRender> advanced=new Lazy<AdvancedRender>(()=>OptionalPlugins.Bind<AdvancedRender>(OptionalPlugins.Details,"DetailView","RenderAdvanced"));
        internal static readonly Lazy<Func<BitmapSource,Int32Rect,int,CancellationToken,int[]>> Measure=new Lazy<Func<BitmapSource,Int32Rect,int,CancellationToken,int[]>>(()=>OptionalPlugins.Bind<Func<BitmapSource,Int32Rect,int,CancellationToken,int[]>>(OptionalPlugins.Details,"DetailView","MeasureLevels"));
        internal static readonly Lazy<Func<BitmapSource,Int32Rect,CancellationToken,int[]>> Analyze=new Lazy<Func<BitmapSource,Int32Rect,CancellationToken,int[]>>(()=>OptionalPlugins.Bind<Func<BitmapSource,Int32Rect,CancellationToken,int[]>>(OptionalPlugins.Details,"DetailView","AnalyzeDetail"));
        internal static readonly Lazy<Func<BitmapSource,Int32Rect,CancellationToken,int[][]>> Variants=new Lazy<Func<BitmapSource,Int32Rect,CancellationToken,int[][]>>(()=>OptionalPlugins.Bind<Func<BitmapSource,Int32Rect,CancellationToken,int[][]>>(OptionalPlugins.Details,"DetailView","AnalyzeVariants"));
        static readonly Lazy<AdvancedRender> variantRender=new Lazy<AdvancedRender>(()=>OptionalPlugins.Bind<AdvancedRender>(OptionalPlugins.Details,"DetailView","RenderVariant"));
        internal static readonly Lazy<Func<BitmapSource,Int32Rect,CancellationToken,int[][]>> Recipes=new Lazy<Func<BitmapSource,Int32Rect,CancellationToken,int[][]>>(()=>OptionalPlugins.Bind<Func<BitmapSource,Int32Rect,CancellationToken,int[][]>>(OptionalPlugins.Details,"DetailView","AnalyzeRecipes"));
        static readonly Lazy<Func<BitmapSource,Int32Rect,CancellationToken,int[][]>> Gallery=new Lazy<Func<BitmapSource,Int32Rect,CancellationToken,int[][]>>(()=>OptionalPlugins.Bind<Func<BitmapSource,Int32Rect,CancellationToken,int[][]>>(OptionalPlugins.Details,"DetailView","AnalyzeGallery"));
        internal static readonly Lazy<Func<BitmapSource,Int32Rect,CancellationToken,int[]>> Axis=new Lazy<Func<BitmapSource,Int32Rect,CancellationToken,int[]>>(()=>OptionalPlugins.Bind<Func<BitmapSource,Int32Rect,CancellationToken,int[]>>(OptionalPlugins.Details,"DetailView","MeasureColorAxis"));
        internal delegate BitmapSource BlurModelRender(BitmapSource source,Int32Rect output,Int32Rect selection,int[] settings,double dx,double dy,int blurModel,CancellationToken token);
        static readonly Lazy<AdvancedRender> recipeRender=new Lazy<AdvancedRender>(()=>OptionalPlugins.Bind<AdvancedRender>(OptionalPlugins.Details,"DetailView","RenderRecipe"));
        static readonly Lazy<BlurModelRender> recipeRenderV2=new Lazy<BlurModelRender>(()=>OptionalPlugins.Bind<BlurModelRender>(OptionalPlugins.Details,"DetailView","RenderRecipeV2"));
        internal static bool HasRecipes {get{return Recipes.Value!=null&&recipeRender.Value!=null&&Axis.Value!=null;}}
        internal static bool HasBlurModels {get{return HasRecipes&&recipeRenderV2.Value!=null;}}
        internal static bool HasVariants {get{return Variants.Value!=null&&variantRender.Value!=null;}}
        public static bool HasFilters {get{return advanced.Value!=null&&Measure.Value!=null;}}
        // Keep gallery positions stable even with an older optional DLL.
        public static int[][] AnalyzeChoices(BitmapSource source,Int32Rect area,int[] neutral,CancellationToken token) {
            if(HasRecipes&&Gallery.Value!=null)return Gallery.Value(source,area,token);
            var slots=new int[8][];
            slots[0]=neutral;
            if(HasRecipes) {
                int[] byRecipeId={1,3,4,2,5,7};
                foreach(var preset in Recipes.Value(source,area,token))slots[byRecipeId[preset[19]]]=preset;
            } else if(HasVariants) {
                var variants=Variants.Value(source,area,token);
                slots[1]=(int[])neutral.Clone();
                Array.Copy(variants[0],slots[1],variants[0].Length);
                slots[3]=variants[1];
                if(variants.Length>2)slots[4]=variants[2];
            } else if(HasFilters&&Analyze.Value!=null)slots[1]=Analyze.Value(source,area,token);
            if(slots[4]!=null)
                foreach(var preset in slots)if(preset!=null)Array.Copy(slots[4],11,preset,11,4);
            slots[6]=(int[])neutral.Clone();slots[6][2]=32;
            return slots;
        }
        public static BitmapSource Apply(BitmapSource source,Int32Rect output,Int32Rect selection,int[] levels,double dx,double dy,CancellationToken token) {
            return ApplyWithModel(source,output,selection,levels,dx,dy,0,token);
        }
        internal static BitmapSource ApplyWithModel(BitmapSource source,Int32Rect output,Int32Rect selection,int[] levels,double dx,double dy,int blurModel,CancellationToken token) {
            if(levels.Length==20&&HasBlurModels&&blurModel!=0)return recipeRenderV2.Value(source,output,selection,levels,dx,dy,blurModel,token);
            if(levels.Length==20&&HasRecipes)return recipeRender.Value(source,output,selection,levels,dx,dy,token);
            if(levels.Length>10&&HasVariants)return variantRender.Value(source,output,selection,levels,dx,dy,token);
            if(HasFilters)return advanced.Value(source,output,selection,levels,dx,dy,token);
            return Render(source,output,selection,levels[0],levels[1],levels[2],dx,dy,levels[3],token);
        }
        internal static AdvancedRender RendererFor(int blurModel) {
            if(blurModel==0||!HasBlurModels)return Apply;
            return delegate(BitmapSource s,Int32Rect o,Int32Rect sel,int[] lv,double dx,double dy,CancellationToken ct) {
                return ApplyWithModel(s,o,sel,lv,dx,dy,blurModel,ct);
            };
        }
    }

    static class PdfPalettePlugin {
        static readonly Lazy<Func<int,int,int,Action<byte[]>>> create=new Lazy<Func<int,int,int,Action<byte[]>>>(
            ()=>OptionalPlugins.Bind<Func<int,int,int,Action<byte[]>>>(OptionalPlugins.Colors,"PdfPalette","Create"));
        public static bool Available {get{return create.Value!=null;}}
        public static Action<byte[]> Create(int preset,int ink=0,int paper=0) {
            return Available?create.Value(preset,ink,paper):null;
        }
    }

    static class PdfFontPlugin {
        static readonly Lazy<Func<string[]>> families=new Lazy<Func<string[]>>(
            ()=>OptionalPlugins.Bind<Func<string[]>>(OptionalPlugins.Fonts,"FontPicker","FamilyNames"));
        public static bool Available {get{return families.Value!=null||PluginCatalog.Extra("font").Any();}}
        public static string[] Families() {
            var names=new List<string>();
            foreach(var provider in new[]{families.Value}.Concat(PluginCatalog.Extra("font").Select(e=>e.Declarative?new Func<string[]>(()=>e.families):e.Bind<Func<string[]>>("FamilyNames")))) {
                if(provider==null)continue;
                try {names.AddRange(provider()??new string[0]);}catch(Exception ex){AppLog.Write("Plugin","Font list",ex);}
            }
            return names.Where(n=>!String.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    static class PdfTextPlugin {
        // Optional capability. Existing plug-ins without the probe retain their own behavior.
        static readonly Lazy<bool> missingRuntime=new Lazy<bool>(()=>{
            var check=OptionalPlugins.Bind<Func<bool>>(OptionalPlugins.Text,"Text","MissingChineseRuntime");
            if(check==null)return false;
            try {return check();}
            catch(Exception ex) {AppLog.Write("Plugin","Could not check OpenCC dependencies",ex);return false;}
        });
        public static bool MissingChineseRuntime() {return missingRuntime.Value;}
        static readonly Lazy<Func<int,string,CancellationToken,string>> convert=new Lazy<Func<int,string,CancellationToken,string>>(
            ()=>OptionalPlugins.Bind<Func<int,string,CancellationToken,string>>(OptionalPlugins.Text,"Text","ConvertPage"));
        static readonly Lazy<Func<int,bool>> supports=new Lazy<Func<int,bool>>(
            ()=>OptionalPlugins.Bind<Func<int,bool>>(OptionalPlugins.Text,"Text","SupportsRule"));
        static readonly Lazy<Func<int,string,CancellationToken,string>> legacy=new Lazy<Func<int,string,CancellationToken,string>>(
            ()=>OptionalPlugins.Bind<Func<int,string,CancellationToken,string>>(OptionalPlugins.Text,"Text","Convert"));
        static readonly PluginEntry[] external=PluginCatalog.Extra("text").ToArray();
        static readonly PdfTextRule[] builtin=(PdfTextRule[])Enum.GetValues(typeof(PdfTextRule));
        public static readonly PdfTextRule[] Rules=builtin.Concat(external.Select((e,i)=>(PdfTextRule)(builtin.Length+i))).ToArray();
        internal static PluginEntry Provider(PdfTextRule rule) {
            int i=(int)rule-builtin.Length;
            return i>=0&&i<external.Length?external[i]:null;
        }
        internal static PdfTextRule Resolve(string key) {
            int i=Array.FindIndex(external,e=>e.Identity==key);
            return i<0?PdfTextRule.Original:(PdfTextRule)(builtin.Length+i);
        }
        static readonly Lazy<PdfTextConversion>[] conversions=Rules.Select(rule=>new Lazy<PdfTextConversion>(()=>BindRule(rule))).ToArray();
        public static bool Available {get{return external.Length>0||convert.Value!=null||legacy.Value!=null;}}

        static PdfTextConversion BindRule(PdfTextRule rule) {
            if(rule==PdfTextRule.Original)return null;
            var entry=Provider(rule);
            if(entry!=null) {
                var convertPage=entry.Bind<Func<int,string,CancellationToken,string>>("ConvertPage");
                if(convertPage==null)return null;
                return new PdfTextConversion(rule,(text,token)=>{
                    try{return convertPage(entry.option,text,token)??text;}
                    catch(OperationCanceledException){throw;}
                    catch(Exception ex){AppLog.Write("Plugin",entry.Identity,ex);return text;}
                });
            }
            if(convert.Value!=null&&supports.Value!=null) {
                if(!supports.Value((int)rule))return null;
                Func<string,CancellationToken,string> fallback=null;
                if(rule==PdfTextRule.TaiwanPhrases&&supports.Value((int)PdfTextRule.Taiwan))
                    fallback=(text,token)=>convert.Value((int)PdfTextRule.Taiwan,text,token);
                return new PdfTextConversion(rule,(text,token)=>convert.Value((int)rule,text,token),fallback,
                    rule>=PdfTextRule.Taiwan&&rule<=PdfTextRule.Simplified?(Func<bool>)MissingChineseRuntime:null);
            }
            if(legacy.Value==null)return null;
            int mode;
            switch(rule) {
                case PdfTextRule.Taiwan:
                    if(OptionalPlugins.Executable(OptionalPlugins.Text,@"opencc\bin\opencc.exe")==null)return null;
                    mode=0;break;
                case PdfTextRule.Japanese:mode=1;break;
                case PdfTextRule.Portuguese:mode=2;break;
                default:return null;
            }
            return new PdfTextConversion(rule,(text,token)=>legacy.Value(mode,text,token));
        }

        public static PdfTextConversion Get(PdfTextRule rule) {
            int index=(int)rule;
            return index>=0&&index<conversions.Length?conversions[index].Value:null;
        }
    }

    static class GoogleTranslationPlugin {
        static readonly Lazy<Func<string,string,string>> webLink=new Lazy<Func<string,string,string>>(()=>{
            var build=OptionalPlugins.Bind<Func<string,string,string>>(OptionalPlugins.Google,"Google","BuildWebUrl");
            if(build!=null)return build;
            // Older plug-in ZIPs expose only Translate. Recognize them without invoking Cloud Translation.
            var legacy=OptionalPlugins.Bind<Func<string,string,string,string,CancellationToken,string>>(OptionalPlugins.Google,"Google","Translate");
            if(legacy==null)return null;
            return (target,text)=>"https://translate.google.com/?sl=auto&tl="+Uri.EscapeDataString(target)+
                "&op=translate"+(text==null?"":"&text="+Uri.EscapeDataString(text));
        });
        public static bool Available {get{return webLink.Value!=null;}}
        public static string WebUrl(string target,string text) {return webLink.Value(target,text);}
    }
}
