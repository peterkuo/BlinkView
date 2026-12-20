using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading;
namespace BlinkView {
 static class FilterHistory {
  public const int Limit=20;
  public static bool HasCriteria(CatalogOptions o){return !String.IsNullOrWhiteSpace(o.Filter)||!String.IsNullOrWhiteSpace(o.FormulaFilter)||o.MinBytes.HasValue||o.MaxBytes.HasValue;}
  public static CatalogOptions Tuple(CatalogOptions o){return new CatalogOptions{Filter=o.Filter??"",FormulaFilter=o.FormulaFilter??"",RegexMode=o.RegexMode,FullPath=o.FullPath,CaseSensitive=o.CaseSensitive,MinBytes=o.MinBytes,MaxBytes=o.MaxBytes};}
  public static bool Equal(CatalogOptions a,CatalogOptions b){return (a.Filter??"")==(b.Filter??"")&&(a.FormulaFilter??"")==(b.FormulaFilter??"")&&a.RegexMode==b.RegexMode&&a.FullPath==b.FullPath&&a.CaseSensitive==b.CaseSensitive&&a.MinBytes==b.MinBytes&&a.MaxBytes==b.MaxBytes;}
  public static CatalogOptions[] Add(IEnumerable<CatalogOptions> values,CatalogOptions value){if(!HasCriteria(value))return values.Select(Tuple).Take(Limit).ToArray();return new[]{Tuple(value)}.Concat(values.Where(v=>!Equal(v,value)).Select(Tuple)).Take(Limit).ToArray();}
  public static string Describe(CatalogOptions o){
   return (String.IsNullOrWhiteSpace(o.Filter)?I18n.T("不限名稱"):o.Filter.Replace("\r"," ").Replace("\n"," "))+
    " · "+(o.RegexMode?"Regex":I18n.T("一般"))+" · "+(o.FullPath?I18n.T("完整路徑"):I18n.T("檔名"))+
    " · "+(o.CaseSensitive?I18n.T("區分大小寫"):I18n.T("不分大小寫"))+
    (o.MinBytes.HasValue?" · ≥ "+o.MinBytes+" B":"")+(o.MaxBytes.HasValue?" · ≤ "+o.MaxBytes+" B":"")+
    (String.IsNullOrWhiteSpace(o.FormulaFilter)?"":" · "+I18n.F("公式：{0}",o.FormulaFilter.Replace("\r"," ").Replace("\n"," ")));
  }
  public static CatalogOptions[] Read(string path){
   if(!File.Exists(path))return new CatalogOptions[0];if(new FileInfo(path).Length>1048576)throw new InvalidDataException("篩選歷史過大。");
   using(var r=new BinaryReader(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))){
    int magic=r.ReadInt32();if(magic!=0x53564838&&magic!=0x53564839)throw new InvalidDataException("篩選歷史格式不符。");int n=r.ReadInt32();if(n<0||n>Limit)throw new InvalidDataException("篩選歷史筆數無效。");var result=new List<CatalogOptions>();
    for(int i=0;i<n;i++){var o=new CatalogOptions{Filter=r.ReadString(),RegexMode=r.ReadBoolean(),FullPath=r.ReadBoolean(),CaseSensitive=r.ReadBoolean()};if(r.ReadBoolean())o.MinBytes=r.ReadInt64();if(r.ReadBoolean())o.MaxBytes=r.ReadInt64();if(magic==0x53564839)o.FormulaFilter=r.ReadString();if(o.Filter.Length>16384||(o.FormulaFilter!=null&&o.FormulaFilter.Length>16384)||o.MinBytes<0||o.MaxBytes<0)throw new InvalidDataException("篩選歷史條件無效。");FileFilter.Compile(o);if(HasCriteria(o)&&!result.Any(v=>Equal(v,o)))result.Add(o);}
    if(r.BaseStream.Position!=r.BaseStream.Length)throw new InvalidDataException("篩選歷史資料不完整。");return result.ToArray();
   }
  }
  public static CatalogOptions[] Save(string path,CatalogOptions value,bool clear=false){
   using(var mutex=new Mutex(false,"Local\\BlinkView.FilterHistory."+Environment.UserName+PackagePaths.Scope)){
    bool held=false;try{try{held=mutex.WaitOne(2000);}catch(AbandonedMutexException){held=true;}if(!held)throw new IOException("其他視窗正在寫入篩選歷史，請稍後重試。");
     var values=clear?new CatalogOptions[0]:Add(Read(path),value);Directory.CreateDirectory(Path.GetDirectoryName(path));string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
     try{using(var w=new BinaryWriter(File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))){w.Write(0x53564839);w.Write(values.Length);foreach(var o in values){string flt=o.Filter??"",fflt=o.FormulaFilter??"";if(flt.Length>16384||fflt.Length>16384)throw new InvalidDataException("篩選文字過長，未儲存歷史。");w.Write(flt);w.Write(o.RegexMode);w.Write(o.FullPath);w.Write(o.CaseSensitive);w.Write(o.MinBytes.HasValue);if(o.MinBytes.HasValue)w.Write(o.MinBytes.Value);w.Write(o.MaxBytes.HasValue);if(o.MaxBytes.HasValue)w.Write(o.MaxBytes.Value);w.Write(fflt);}}
      if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
     }finally{if(File.Exists(temp))File.Delete(temp);}return values;
    }finally{if(held)mutex.ReleaseMutex();}
   }
  }
 }
}
