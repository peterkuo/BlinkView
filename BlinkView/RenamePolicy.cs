using System;using System.IO;using System.Linq;using System.Collections.Generic;
namespace BlinkView {
 static class RenamePolicy {
  public static string Target(string source,string stem) {
   if(String.IsNullOrWhiteSpace(stem) || stem=="." || stem==".." || stem.EndsWith(".") || stem.EndsWith(" ") || stem.Any(c=>c<32 || "<>:\"/\\|?*".Contains(c))) throw new ArgumentException("檔名不可空白、含非法字元，或以空白／句點結尾。");
   if(IsWindowsDeviceName(stem)) throw new ArgumentException("這是 Windows 保留名稱。");
   string name=stem+Path.GetExtension(source);if(name.Length>255) throw new ArgumentException("檔名過長。");return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source)),name);
  }
  public static bool IsWindowsDeviceName(string name) {
   int dot=name.IndexOf('.');
   string stem=(dot<0?name:name.Substring(0,dot)).TrimEnd(' ').ToUpperInvariant();
   return new[]{"CON","PRN","AUX","NUL","CLOCK$","CONIN$","CONOUT$"}.Contains(stem) ||
       (stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))
           &&"123456789¹²³".Contains(stem[3]));
  }
  public static void Move(string from,string to) {
   if(String.Equals(from,to,StringComparison.Ordinal)) return;
   if(!String.Equals(from,to,StringComparison.OrdinalIgnoreCase)) {FileJournal.Vacant(to);File.Move(from,to);return;}
   // Windows case-only renames need an intermediate vacant name.
   string temp=Path.Combine(Path.GetDirectoryName(from),".bv-"+Guid.NewGuid().ToString("N").Substring(0,8)+Path.GetExtension(from));
   File.Move(from,temp);
   try {FileJournal.Vacant(to);File.Move(temp,to);}
   catch(Exception ex) {
    if(!File.Exists(from) && File.Exists(temp)) {
     try {File.Move(temp,from);}
     catch(Exception rb) {throw new IOException("更名失敗且無法復原暫存檔："+temp+" ("+ex.Message+")",rb);}
    }
    throw;
   }
  }
  public static string Replace(string path,string from,string to) {return PicturePath.Comparer.Equals(path,from)?to:path;}
  public static string[] Replace(string[] paths,string from,string to) {return paths==null?null:paths.Select(p=>Replace(p,from,to)).ToArray();}
  public static string NextSurvivor(string[] before,string selected,string[] after) {
   var set=new HashSet<string>(after,PicturePath.Comparer);if(selected!=null && set.Contains(selected)) return after.First(p=>PicturePath.Comparer.Equals(p,selected));
   int i=Array.FindIndex(before,p=>PicturePath.Comparer.Equals(p,selected));return before.Skip(Math.Max(0,i+1)).Concat(before.Take(Math.Max(0,i)).Reverse()).FirstOrDefault(set.Contains)??after.FirstOrDefault();
  }
  public static string[] Preserve(string[] before,string[] present,string[] matching) {
   var live=new HashSet<string>(present,PicturePath.Comparer);return before.Where(live.Contains).Concat(matching).Distinct(PicturePath.Comparer).ToArray();
  }
 }
}
