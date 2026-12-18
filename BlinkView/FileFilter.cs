using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
namespace BlinkView {
    // Parse once on a worker; never recompile a pattern per file.
    static class FileFilter {
        sealed class Token { public string Text; public bool Quoted; }
        public static Func<string,bool> Compile(CatalogOptions options) {
            return Compile(options,CancellationToken.None);
        }
        public static Func<string,bool> Compile(CatalogOptions options,CancellationToken token) {
            if(options.FilterPaused) return path=>true;
            var name=CompileName(options);
            if(options.MinBytes.HasValue && options.MaxBytes.HasValue && options.MinBytes>options.MaxBytes) throw new ArgumentException("最小大小不可大於最大大小。");
            FormulaExpr formula=String.IsNullOrWhiteSpace(options.FormulaFilter)?null:FormulaEngine.Compile(options.FormulaFilter);
            bool hasSize=options.MinBytes.HasValue||options.MaxBytes.HasValue;
            if(!hasSize && formula==null) return name;
            return path=>name(path)
                && (!hasSize || MatchesSize(options,PhotoCatalog.ReadSize(path)))
                && (formula==null || FormulaEngine.EvaluateFilter(formula,path,token));
        }
        public static bool MatchesSize(CatalogOptions options,long? size) {
            return options.FilterPaused||(!options.MinBytes.HasValue&&!options.MaxBytes.HasValue)||
                (size.HasValue&&(!options.MinBytes.HasValue||size>=options.MinBytes)&&
                 (!options.MaxBytes.HasValue||size<=options.MaxBytes));
        }
        static Func<string,bool> CompileName(CatalogOptions options) {
            string text=options.Filter??"";
            if(text.Trim().Length==0) return p=>true;
            RegexOptions flags=RegexOptions.CultureInvariant|(options.CaseSensitive?RegexOptions.None:RegexOptions.IgnoreCase);
            Func<string,bool> match;
            if(options.RegexMode) { var regex=new Regex(text,flags,TimeSpan.FromMilliseconds(50));match=regex.IsMatch; }
            else {
                // Keep old semicolon/! expressions usable when no boolean operators are present.
                if(text.IndexOf(';')>=0 && text.IndexOf('"')<0 && !Regex.IsMatch(text,@"\b(AND|OR|NOT)\b",RegexOptions.IgnoreCase)) {
                    var yes=new List<string>();var no=new List<string>();
                    foreach(var raw in text.Split(';')) { string t=raw.Trim();if(t.Length==0) continue;if(t[0]=='!') no.Add("NOT \""+t.Substring(1)+"\"");else yes.Add("\""+t+"\""); }
                    text=(yes.Count>0?"("+String.Join(" OR ",yes)+")":"")+(yes.Count>0 && no.Count>0?" AND ":"")+String.Join(" AND ",no);
                }
                var parser=new Parser(text,flags);match=parser.Parse();
            }
            return path=>match(options.FullPath?path:Path.GetFileName(path));
        }
        sealed class Parser {
            readonly List<Token> tokens=new List<Token>();readonly RegexOptions flags;int at;
            public Parser(string text,RegexOptions flags) {
                this.flags=flags;
                for(int i=0;i<text.Length;) {
                    if(Char.IsWhiteSpace(text[i])) { i++;continue; }
                    if(text[i]=='(' || text[i]==')') { tokens.Add(new Token { Text=text[i++].ToString() });continue; }
                    bool quoted=text[i]=='"';var b=new StringBuilder();
                    if(quoted) {
                        i++;bool closed=false;
                        while(i<text.Length) { if(text[i]=='"') { i++;closed=true;break; } b.Append(text[i++]); }
                        if(!closed) throw new ArgumentException("引號尚未關閉。");
                    } else while(i<text.Length && !Char.IsWhiteSpace(text[i]) && text[i]!='(' && text[i]!=')') b.Append(text[i++]);
                    if(b.Length==0) throw new ArgumentException("搜尋條件不可為空引號。");
                    tokens.Add(new Token { Text=b.ToString(),Quoted=quoted });
                }
                if(tokens.Count>256) throw new ArgumentException("條件過長，最多 256 個項目。");
            }
            bool Is(string s) { return at<tokens.Count && !tokens[at].Quoted && String.Equals(tokens[at].Text,s,StringComparison.OrdinalIgnoreCase); }
            bool Eat(string s) { if(!Is(s)) return false;at++;return true; }
            public Func<string,bool> Parse() { if(tokens.Count==0) return p=>true;var f=Or();if(at!=tokens.Count) throw new ArgumentException("條件間請使用 AND 或 OR；含空白文字請加引號。");return f; }
            Func<string,bool> Or() { var f=And();while(Eat("OR")) { var left=f;var right=And();f=s=>left(s)||right(s); }return f; }
            Func<string,bool> And() { var f=Unary();while(Eat("AND")) { var left=f;var right=Unary();f=s=>left(s)&&right(s); }return f; }
            Func<string,bool> Unary() {
                if(Eat("NOT")) { var f=Unary();return s=>!f(s); }
                if(Eat("(")) { var f=Or();if(!Eat(")")) throw new ArgumentException("缺少右括號。");return f; }
                if(at>=tokens.Count || Is(")") || Is("AND") || Is("OR")) throw new ArgumentException("運算子後缺少搜尋條件。");
                var t=tokens[at++];string value=t.Text;bool negate=!t.Quoted && value.StartsWith("!");if(negate) value=value.Substring(1);
                if(value.Length==0) throw new ArgumentException("排除條件不可空白。");
                bool wildcard=value.IndexOfAny(new[]{'*','?'})>=0;
                string pattern=Regex.Escape(value).Replace("\\*",".*").Replace("\\?",".");
                if(wildcard) pattern="\\A"+pattern+"\\z";
                var regex=new Regex(pattern,flags,TimeSpan.FromMilliseconds(50));return s=>negate?!regex.IsMatch(s):regex.IsMatch(s);
            }
        }
    }
}
