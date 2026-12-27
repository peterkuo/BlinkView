using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;

namespace BlinkView {
    struct FormulaDeps {
        public bool NeedsDimensions;
        public bool NeedsExif;
    }

    enum FormulaKind { Null, Number, Bool, Text }

    struct FormulaValue {
        public readonly FormulaKind Kind;
        public readonly double Number;
        public readonly bool Flag;
        public readonly string Text;

        public static readonly FormulaValue Null=new FormulaValue(FormulaKind.Null,0,false,null);

        FormulaValue(FormulaKind kind,double number,bool flag,string text) {
            Kind=kind; Number=number; Flag=flag; Text=text;
        }

        public static FormulaValue FromNumber(double n) {
            if(Double.IsNaN(n) || Double.IsInfinity(n)) return Null;
            return new FormulaValue(FormulaKind.Number,n,false,null);
        }
        public static FormulaValue FromBool(bool b) {
            return new FormulaValue(FormulaKind.Bool,0,b,null);
        }
        public static FormulaValue FromText(string s) {
            if(s==null) return Null;
            return new FormulaValue(FormulaKind.Text,0,false,s);
        }

        public bool IsNull { get { return Kind==FormulaKind.Null; } }

        public bool AsBool() {
            switch(Kind) {
                case FormulaKind.Bool: return Flag;
                case FormulaKind.Number: return !Double.IsNaN(Number) && Number!=0.0;
                case FormulaKind.Text: return !String.IsNullOrEmpty(Text);
                default: return false;
            }
        }

        public bool TryAsNumber(out double value) {
            if(Kind==FormulaKind.Number) { value=Number; return true; }
            if(Kind==FormulaKind.Bool) { value=Flag?1.0:0.0; return true; }
            if(Kind==FormulaKind.Text && Double.TryParse(Text,NumberStyles.Float,CultureInfo.InvariantCulture,out value) && !Double.IsNaN(value) && !Double.IsInfinity(value)) return true;
            value=0; return false;
        }

        public string AsText() {
            switch(Kind) {
                case FormulaKind.Text: return Text??"";
                case FormulaKind.Number: return Number.ToString(CultureInfo.InvariantCulture);
                case FormulaKind.Bool: return Flag?"true":"false";
                default: return "";
            }
        }

        // Null always sorts last (caller negates only when both are non-null).
        public static int CompareSortKey(FormulaValue a,FormulaValue b,bool descending) {
            if(a.IsNull && b.IsNull) return 0;
            if(a.IsNull) return 1;
            if(b.IsNull) return -1;
            int c;
            if(a.Kind==FormulaKind.Number && b.Kind==FormulaKind.Number) {
                c=a.Number.CompareTo(b.Number);
            } else if(a.Kind==FormulaKind.Bool && b.Kind==FormulaKind.Bool) {
                c=a.Flag.CompareTo(b.Flag);
            } else {
                c=StringComparer.OrdinalIgnoreCase.Compare(a.AsText(),b.AsText());
            }
            return descending?-c:c;
        }
    }

    sealed class FormulaExpr {
        internal readonly FormulaEngine.Node Root;
        public readonly FormulaDeps Deps;
        public readonly string Source;

        internal FormulaExpr(FormulaEngine.Node root,FormulaDeps deps,string source) {
            Root=root; Deps=deps; Source=source;
        }
    }

    static class FormulaEngine {
        static readonly DateTime UnixEpoch=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
        const int MaxTokens=512;
        const int MaxDimCache=50000;

        static readonly HashSet<string> ZeroCostVars=new HashSet<string>(new[] {
            "name","ext","size","mtime","ctime","path"
        },StringComparer.OrdinalIgnoreCase);

        static readonly HashSet<string> DimVars=new HashSet<string>(new[] {
            "width","height","mp","ratio","orientation"
        },StringComparer.OrdinalIgnoreCase);

        static readonly HashSet<string> ExifVars=new HashSet<string>(new[] {
            "date_taken","camera"
        },StringComparer.OrdinalIgnoreCase);

        public static FormulaExpr Compile(string source) {
            if(String.IsNullOrWhiteSpace(source)) throw new ArgumentException("公式不可為空白。");
            var tokens=Tokenize(source);
            var parser=new Parser(tokens);
            var root=parser.Parse();
            return new FormulaExpr(root,parser.Deps,source);
        }

        public static bool TryCompile(string source,out FormulaExpr expr,out string error) {
            expr=null; error=null;
            try {
                expr=Compile(source);
                return true;
            } catch(Exception ex) {
                error=ex.Message;
                return false;
            }
        }

        public static FormulaValue Evaluate(FormulaExpr expr,Func<string,FormulaValue> resolver) {
            if(expr==null) throw new ArgumentNullException("expr");
            if(resolver==null) throw new ArgumentNullException("resolver");
            return expr.Root.Eval(resolver);
        }

        public static FormulaValue EvaluateFile(FormulaExpr expr,string path,CancellationToken token) {
            if(expr==null) throw new ArgumentNullException("expr");
            token.ThrowIfCancellationRequested();
            var ctx=new FileEvalContext(path,token);
            return expr.Root.Eval(ctx.Resolve);
        }

        public static bool EvaluateFilter(FormulaExpr expr,string path,CancellationToken token) {
            return EvaluateFile(expr,path,token).AsBool();
        }

        sealed class FileEvalContext {
            readonly string path;
            readonly CancellationToken token;
            bool statLoaded;
            long? size;
            double? mtime;
            double? ctime;
            bool dimLoaded;
            int dimW,dimH;
            bool dateLoaded;
            double? dateTaken;
            bool cameraLoaded;
            string camera;

            public FileEvalContext(string path,CancellationToken token) {
                this.path=path??"";
                this.token=token;
            }

            void EnsureStat() {
                if(statLoaded) return;
                statLoaded=true;
                token.ThrowIfCancellationRequested();
                try {
                    if(PdfSource.IsEntry(path)) {
                        size=PdfSource.Size(path);
                        string pdfPath,entry;
                        if(PdfSource.Split(path,out pdfPath,out entry) && File.Exists(pdfPath)) {
                            var fi=new FileInfo(pdfPath);
                            mtime=(fi.LastWriteTimeUtc-UnixEpoch).TotalSeconds;
                            ctime=(fi.CreationTimeUtc-UnixEpoch).TotalSeconds;
                        }
                        return;
                    }
                    if(ArchiveSource.IsEntry(path)) {
                        if(!PhotoMetadata.CanRead(path,token))return;
                        size=ArchiveSource.Size(path);
                        string container=ArchiveSource.Container(path);
                        if(!String.IsNullOrEmpty(container) && File.Exists(container)) {
                            var fi=new FileInfo(container);
                            mtime=(fi.LastWriteTimeUtc-UnixEpoch).TotalSeconds;
                            ctime=(fi.CreationTimeUtc-UnixEpoch).TotalSeconds;
                        }
                        return;
                    }
                    var info=new FileInfo(path);
                    if(info.Exists) {
                        size=info.Length;
                        mtime=(info.LastWriteTimeUtc-UnixEpoch).TotalSeconds;
                        ctime=(info.CreationTimeUtc-UnixEpoch).TotalSeconds;
                    }
                } catch { }
            }

            void EnsureDimensions() {
                if(dimLoaded) return;
                dimLoaded=true;
                ReadDimensionsCached(path,token,out dimW,out dimH);
            }

            public FormulaValue Resolve(string name) {
                switch(name) {
                    case "path": return FormulaValue.FromText(path);
                    case "name": return FormulaValue.FromText(Path.GetFileName(path));
                    case "ext": return FormulaValue.FromText(Path.GetExtension(path));
                    case "size":
                        EnsureStat();
                        return size.HasValue?FormulaValue.FromNumber(size.Value):FormulaValue.Null;
                    case "mtime":
                        EnsureStat();
                        return mtime.HasValue?FormulaValue.FromNumber(mtime.Value):FormulaValue.Null;
                    case "ctime":
                        EnsureStat();
                        return ctime.HasValue?FormulaValue.FromNumber(ctime.Value):FormulaValue.Null;
                    case "width":
                        EnsureDimensions();
                        return dimW>0?FormulaValue.FromNumber(dimW):FormulaValue.Null;
                    case "height":
                        EnsureDimensions();
                        return dimH>0?FormulaValue.FromNumber(dimH):FormulaValue.Null;
                    case "mp":
                        EnsureDimensions();
                        return (dimW>0 && dimH>0)?FormulaValue.FromNumber(((double)dimW*dimH)/1000000.0):FormulaValue.Null;
                    case "ratio":
                        EnsureDimensions();
                        return (dimW>0 && dimH>0)?FormulaValue.FromNumber((double)dimW/dimH):FormulaValue.Null;
                    case "orientation":
                        EnsureDimensions();
                        if(dimW<=0 || dimH<=0) return FormulaValue.Null;
                        return FormulaValue.FromText(dimW>dimH?"landscape":(dimH>dimW?"portrait":"square"));
                    case "date_taken":
                        if(!dateLoaded) {
                            dateLoaded=true;
                            token.ThrowIfCancellationRequested();
                            var dt=PhotoDates.Read(path);
                            if(dt.HasValue) {
                                var utc=dt.Value.Kind==DateTimeKind.Utc?dt.Value:DateTime.SpecifyKind(dt.Value,DateTimeKind.Local).ToUniversalTime();
                                dateTaken=(utc-UnixEpoch).TotalSeconds;
                            }
                        }
                        return dateTaken.HasValue?FormulaValue.FromNumber(dateTaken.Value):FormulaValue.Null;
                    case "camera":
                        if(!cameraLoaded) {
                            cameraLoaded=true;
                            token.ThrowIfCancellationRequested();
                            camera=PhotoExif.ReadCamera(path);
                        }
                        return String.IsNullOrEmpty(camera)?FormulaValue.Null:FormulaValue.FromText(camera);
                    default:
                        return FormulaValue.Null;
                }
            }
        }

        // Header-only dimension LRU keyed by path, length, timestamp and explicit rescan.
        sealed class DimEntry {
            public string Key;
            public int Width;
            public int Height;
        }
        static readonly object dimGate=new object();
        static readonly Dictionary<string,LinkedListNode<DimEntry>> dimMap=new Dictionary<string,LinkedListNode<DimEntry>>(StringComparer.OrdinalIgnoreCase);
        static readonly LinkedList<DimEntry> dimLru=new LinkedList<DimEntry>();

        public static void ReadDimensionsCached(string path,CancellationToken token,out int width,out int height) {
            width=0; height=0;
            token.ThrowIfCancellationRequested();
            if(String.IsNullOrEmpty(path) || PdfSource.IsEntry(path)) return;
            int generation=PhotoMetadata.Generation;
            try {
                if(!PhotoMetadata.CanRead(path,token))return;
                if(ArchiveSource.IsEntry(path)) {
                    using(var lease=ArchiveSource.Materialize(path)) {
                        ReadDimensionsCached(lease.Path,token,out width,out height);
                    }
                    return;
                }
                var fi=new FileInfo(path);
                if(!fi.Exists) return;
                string key=path+"|"+fi.Length+"|"+fi.LastWriteTimeUtc.Ticks+"|"+generation;
                lock(dimGate) {
                    LinkedListNode<DimEntry> node;
                    if(dimMap.TryGetValue(key,out node)) {
                        dimLru.Remove(node);
                        dimLru.AddFirst(node);
                        width=node.Value.Width;
                        height=node.Value.Height;
                        return;
                    }
                }
                token.ThrowIfCancellationRequested();
                int w=0,h=0;
                using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                    var dec=BitmapDecoder.Create(fs,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                    if(dec.Frames.Count>0) {
                        var frame=dec.Frames[0];
                        w=frame.PixelWidth;
                        h=frame.PixelHeight;
                        var meta=frame.Metadata as BitmapMetadata;
                        if(meta!=null) {
                            int ori=ReadExifOrientation(meta);
                            if(ori>=5 && ori<=8) { int t=w; w=h; h=t; }
                        }
                    }
                }
                lock(dimGate) {
                    if(!dimMap.ContainsKey(key)) {
                        while(dimMap.Count>=MaxDimCache && dimLru.Last!=null) {
                            var last=dimLru.Last;
                            dimLru.RemoveLast();
                            dimMap.Remove(last.Value.Key);
                        }
                        var entry=new DimEntry { Key=key, Width=w, Height=h };
                        var node=new LinkedListNode<DimEntry>(entry);
                        dimLru.AddFirst(node);
                        dimMap[key]=node;
                    }
                }
                width=w; height=h;
            } catch(OperationCanceledException) {
                throw;
            } catch {
                width=0; height=0;
            }
        }

        static int ReadExifOrientation(BitmapMetadata meta) {
            foreach(string q in new[] { "/app1/ifd/{ushort=274}","/ifd/{ushort=274}" }) {
                try {
                    if(meta.ContainsQuery(q)) {
                        object v=meta.GetQuery(q);
                        if(v is ushort) return (ushort)v;
                        if(v is short) return (short)v;
                        if(v is int) return (int)v;
                    }
                } catch { }
            }
            return 1;
        }

        // =====================================================================
        // Tokenizer & Recursive Descent Parser
        // =====================================================================
        enum TokKind {
            Eof, Number, String, Ident,
            Plus, Minus, Star, Slash, Percent,
            Eq, Neq, Lt, Lte, Gt, Gte,
            And, Or, Bang,
            LParen, RParen, Comma
        }

        struct Token {
            public TokKind Kind;
            public string Text;
            public double Num;
            public int Pos;
        }

        static List<Token> Tokenize(string s) {
            var list=new List<Token>();
            int i=0,n=s.Length;
            while(i<n) {
                char c=s[i];
                if(Char.IsWhiteSpace(c)) { i++; continue; }
                if(list.Count>=MaxTokens) throw new ArgumentException("公式過長（超過 512 個記號）。");
                int start=i;
                if(c=='\'' || c=='"') {
                    char quote=c; i++;
                    var sb=new StringBuilder();
                    bool closed=false;
                    while(i<n) {
                        char ch=s[i++];
                        if(ch=='\\' && i<n) {
                            char esc=s[i++];
                            sb.Append(esc=='n'?'\n':esc=='t'?'\t':esc=='r'?'\r':esc);
                            continue;
                        }
                        if(ch==quote) { closed=true; break; }
                        sb.Append(ch);
                    }
                    if(!closed) throw new ArgumentException("字串引號尚未關閉（位置 "+(start+1)+"）。");
                    list.Add(new Token { Kind=TokKind.String, Text=sb.ToString(), Pos=start });
                    continue;
                }
                if((c>='0' && c<='9') || (c=='.' && i+1<n && s[i+1]>='0' && s[i+1]<='9')) {
                    bool dot=false;
                    while(i<n) {
                        char ch=s[i];
                        if(ch>='0' && ch<='9') { i++; continue; }
                        if(ch=='.' && !dot) { dot=true; i++; continue; }
                        break;
                    }
                    string numText=s.Substring(start,i-start);
                    double val;
                    if(!Double.TryParse(numText,NumberStyles.Float,CultureInfo.InvariantCulture,out val))
                        throw new ArgumentException("無效的數字格式："+numText);
                    list.Add(new Token { Kind=TokKind.Number, Text=numText, Num=val, Pos=start });
                    continue;
                }
                if((c>='a' && c<='z') || (c>='A' && c<='Z') || c=='_') {
                    while(i<n && ((s[i]>='a' && s[i]<='z') || (s[i]>='A' && s[i]<='Z') || (s[i]>='0' && s[i]<='9') || s[i]=='_')) i++;
                    list.Add(new Token { Kind=TokKind.Ident, Text=s.Substring(start,i-start), Pos=start });
                    continue;
                }
                if(i+1<n) {
                    char c2=s[i+1];
                    if(c=='=' && c2=='=') { list.Add(new Token { Kind=TokKind.Eq, Pos=start }); i+=2; continue; }
                    if(c=='!' && c2=='=') { list.Add(new Token { Kind=TokKind.Neq, Pos=start }); i+=2; continue; }
                    if(c=='<' && c2=='=') { list.Add(new Token { Kind=TokKind.Lte, Pos=start }); i+=2; continue; }
                    if(c=='>' && c2=='=') { list.Add(new Token { Kind=TokKind.Gte, Pos=start }); i+=2; continue; }
                    if(c=='&' && c2=='&') { list.Add(new Token { Kind=TokKind.And, Pos=start }); i+=2; continue; }
                    if(c=='|' && c2=='|') { list.Add(new Token { Kind=TokKind.Or, Pos=start }); i+=2; continue; }
                }
                switch(c) {
                    case '+': list.Add(new Token { Kind=TokKind.Plus, Pos=start }); i++; break;
                    case '-': list.Add(new Token { Kind=TokKind.Minus, Pos=start }); i++; break;
                    case '*': list.Add(new Token { Kind=TokKind.Star, Pos=start }); i++; break;
                    case '/': list.Add(new Token { Kind=TokKind.Slash, Pos=start }); i++; break;
                    case '%': list.Add(new Token { Kind=TokKind.Percent, Pos=start }); i++; break;
                    case '<': list.Add(new Token { Kind=TokKind.Lt, Pos=start }); i++; break;
                    case '>': list.Add(new Token { Kind=TokKind.Gt, Pos=start }); i++; break;
                    case '!': list.Add(new Token { Kind=TokKind.Bang, Pos=start }); i++; break;
                    case '(': list.Add(new Token { Kind=TokKind.LParen, Pos=start }); i++; break;
                    case ')': list.Add(new Token { Kind=TokKind.RParen, Pos=start }); i++; break;
                    case ',': list.Add(new Token { Kind=TokKind.Comma, Pos=start }); i++; break;
                    default: throw new ArgumentException("不支援的字元 '"+c+"'（位置 "+(start+1)+"）。");
                }
            }
            list.Add(new Token { Kind=TokKind.Eof, Pos=n });
            return list;
        }

        sealed class Parser {
            readonly List<Token> tokens;
            int at;
            public FormulaDeps Deps;

            public Parser(List<Token> tokens) { this.tokens=tokens; }
            Token Cur { get { return tokens[at]; } }
            bool Match(TokKind k) { if(Cur.Kind==k) { at++; return true; } return false; }

            public Node Parse() {
                var node=ParseOr();
                if(Cur.Kind!=TokKind.Eof) throw new ArgumentException("公式結尾有多餘的內容（位置 "+(Cur.Pos+1)+"）。");
                return node;
            }

            Node ParseOr() {
                var left=ParseAnd();
                while(Match(TokKind.Or)) left=new BinaryNode(TokKind.Or,left,ParseAnd());
                return left;
            }

            Node ParseAnd() {
                var left=ParseEq();
                while(Match(TokKind.And)) left=new BinaryNode(TokKind.And,left,ParseEq());
                return left;
            }

            Node ParseEq() {
                var left=ParseRel();
                while(Cur.Kind==TokKind.Eq || Cur.Kind==TokKind.Neq) {
                    var op=Cur.Kind; at++;
                    left=new BinaryNode(op,left,ParseRel());
                }
                return left;
            }

            Node ParseRel() {
                var left=ParseAdd();
                while(Cur.Kind==TokKind.Lt || Cur.Kind==TokKind.Lte || Cur.Kind==TokKind.Gt || Cur.Kind==TokKind.Gte) {
                    var op=Cur.Kind; at++;
                    left=new BinaryNode(op,left,ParseAdd());
                }
                return left;
            }

            Node ParseAdd() {
                var left=ParseMul();
                while(Cur.Kind==TokKind.Plus || Cur.Kind==TokKind.Minus) {
                    var op=Cur.Kind; at++;
                    left=new BinaryNode(op,left,ParseMul());
                }
                return left;
            }

            Node ParseMul() {
                var left=ParseUnary();
                while(Cur.Kind==TokKind.Star || Cur.Kind==TokKind.Slash || Cur.Kind==TokKind.Percent) {
                    var op=Cur.Kind; at++;
                    left=new BinaryNode(op,left,ParseUnary());
                }
                return left;
            }

            Node ParseUnary() {
                if(Cur.Kind==TokKind.Bang || Cur.Kind==TokKind.Minus || Cur.Kind==TokKind.Plus) {
                    var op=Cur.Kind; at++;
                    return new UnaryNode(op,ParseUnary());
                }
                return ParsePrimary();
            }

            Node ParsePrimary() {
                var t=Cur;
                if(Match(TokKind.Number)) return new LiteralNode(FormulaValue.FromNumber(t.Num));
                if(Match(TokKind.String)) return new LiteralNode(FormulaValue.FromText(t.Text));
                if(Match(TokKind.LParen)) {
                    var inner=ParseOr();
                    if(!Match(TokKind.RParen)) throw new ArgumentException("缺少右括號 ')'。");
                    return inner;
                }
                if(Match(TokKind.Ident)) {
                    string lower=t.Text.ToLowerInvariant();
                    if(Match(TokKind.LParen)) {
                        var args=new List<Node>();
                        if(Cur.Kind!=TokKind.RParen) {
                            args.Add(ParseOr());
                            while(Match(TokKind.Comma)) args.Add(ParseOr());
                        }
                        if(!Match(TokKind.RParen)) throw new ArgumentException("函式 "+t.Text+" 缺少右括號 ')'。");
                        ValidateFunction(lower,args.Count);
                        return new CallNode(lower,args.ToArray());
                    }
                    if(lower=="true") return new LiteralNode(FormulaValue.FromBool(true));
                    if(lower=="false") return new LiteralNode(FormulaValue.FromBool(false));
                    if(lower=="null") return new LiteralNode(FormulaValue.Null);
                    if(DimVars.Contains(lower)) { Deps.NeedsDimensions=true; return new VarNode(lower); }
                    if(ExifVars.Contains(lower)) { Deps.NeedsExif=true; return new VarNode(lower); }
                    if(ZeroCostVars.Contains(lower)) return new VarNode(lower);
                    throw new ArgumentException("未知的變數名稱："+t.Text);
                }
                throw new ArgumentException("公式語法不完整（位置 "+(t.Pos+1)+"）。");
            }

            static void ValidateFunction(string name,int argc) {
                switch(name) {
                    case "round":
                        if(argc<1 || argc>2) throw new ArgumentException("round() 需要 1 或 2 個參數。");
                        return;
                    case "abs":
                    case "lower":
                    case "len":
                        if(argc!=1) throw new ArgumentException(name+"() 需要 1 個參數。");
                        return;
                    case "min":
                    case "max":
                    case "contains":
                    case "startswith":
                    case "endswith":
                        if(argc!=2) throw new ArgumentException(name+"() 需要 2 個參數。");
                        return;
                    case "coalesce":
                        if(argc<2) throw new ArgumentException("coalesce() 至少需要 2 個參數。");
                        return;
                    default:
                        throw new ArgumentException("未知的函式名稱："+name+"()");
                }
            }
        }

        // =====================================================================
        // AST Nodes
        // =====================================================================
        internal abstract class Node {
            public abstract FormulaValue Eval(Func<string,FormulaValue> env);
        }

        sealed class LiteralNode : Node {
            readonly FormulaValue val;
            public LiteralNode(FormulaValue val) { this.val=val; }
            public override FormulaValue Eval(Func<string,FormulaValue> env) { return val; }
        }

        sealed class VarNode : Node {
            readonly string name;
            public VarNode(string name) { this.name=name; }
            public override FormulaValue Eval(Func<string,FormulaValue> env) { return env(name); }
        }

        sealed class UnaryNode : Node {
            readonly TokKind op;
            readonly Node operand;
            public UnaryNode(TokKind op,Node operand) { this.op=op; this.operand=operand; }
            public override FormulaValue Eval(Func<string,FormulaValue> env) {
                var v=operand.Eval(env);
                if(op==TokKind.Bang) return FormulaValue.FromBool(!v.AsBool());
                double n;
                if(!v.TryAsNumber(out n)) return FormulaValue.Null;
                return op==TokKind.Minus?FormulaValue.FromNumber(-n):FormulaValue.FromNumber(n);
            }
        }

        sealed class BinaryNode : Node {
            readonly TokKind op;
            readonly Node left,right;
            public BinaryNode(TokKind op,Node left,Node right) { this.op=op; this.left=left; this.right=right; }
            public override FormulaValue Eval(Func<string,FormulaValue> env) {
                if(op==TokKind.And) return FormulaValue.FromBool(left.Eval(env).AsBool() && right.Eval(env).AsBool());
                if(op==TokKind.Or) return FormulaValue.FromBool(left.Eval(env).AsBool() || right.Eval(env).AsBool());
                var a=left.Eval(env);
                var b=right.Eval(env);
                if(op==TokKind.Eq || op==TokKind.Neq) {
                    bool eq=AreEqual(a,b);
                    return FormulaValue.FromBool(op==TokKind.Eq?eq:!eq);
                }
                if(op==TokKind.Lt || op==TokKind.Lte || op==TokKind.Gt || op==TokKind.Gte) {
                    if(a.IsNull || b.IsNull) return FormulaValue.FromBool(false);
                    int cmp;
                    double na,nb;
                    if(a.TryAsNumber(out na) && b.TryAsNumber(out nb)) cmp=na.CompareTo(nb);
                    else cmp=StringComparer.OrdinalIgnoreCase.Compare(a.AsText(),b.AsText());
                    switch(op) {
                        case TokKind.Lt: return FormulaValue.FromBool(cmp<0);
                        case TokKind.Lte: return FormulaValue.FromBool(cmp<=0);
                        case TokKind.Gt: return FormulaValue.FromBool(cmp>0);
                        default: return FormulaValue.FromBool(cmp>=0);
                    }
                }
                if(op==TokKind.Plus && (a.Kind==FormulaKind.Text || b.Kind==FormulaKind.Text)) {
                    return FormulaValue.FromText(a.AsText()+b.AsText());
                }
                double x,y;
                if(!a.TryAsNumber(out x) || !b.TryAsNumber(out y)) return FormulaValue.Null;
                switch(op) {
                    case TokKind.Plus: return FormulaValue.FromNumber(x+y);
                    case TokKind.Minus: return FormulaValue.FromNumber(x-y);
                    case TokKind.Star: return FormulaValue.FromNumber(x*y);
                    case TokKind.Slash: return y==0.0?FormulaValue.Null:FormulaValue.FromNumber(x/y);
                    case TokKind.Percent: return y==0.0?FormulaValue.Null:FormulaValue.FromNumber(x%y);
                    default: return FormulaValue.Null;
                }
            }

            static bool AreEqual(FormulaValue a,FormulaValue b) {
                if(a.IsNull && b.IsNull) return true;
                if(a.IsNull || b.IsNull) return false;
                if(a.Kind==FormulaKind.Bool && b.Kind==FormulaKind.Bool) return a.Flag==b.Flag;
                double na,nb;
                if(a.Kind==FormulaKind.Number && b.Kind==FormulaKind.Number) return Math.Abs(a.Number-b.Number)<1e-12;
                if((a.Kind==FormulaKind.Number || b.Kind==FormulaKind.Number) && a.TryAsNumber(out na) && b.TryAsNumber(out nb))
                    return Math.Abs(na-nb)<1e-12;
                return String.Equals(a.AsText(),b.AsText(),StringComparison.OrdinalIgnoreCase);
            }
        }

        sealed class CallNode : Node {
            readonly string name;
            readonly Node[] args;
            public CallNode(string name,Node[] args) { this.name=name; this.args=args; }
            public override FormulaValue Eval(Func<string,FormulaValue> env) {
                if(name=="coalesce") {
                    for(int i=0;i<args.Length;i++) {
                        var v=args[i].Eval(env);
                        if(!v.IsNull) return v;
                    }
                    return FormulaValue.Null;
                }
                var a0=args[0].Eval(env);
                switch(name) {
                    case "abs": {
                        double x;
                        return a0.TryAsNumber(out x)?FormulaValue.FromNumber(Math.Abs(x)):FormulaValue.Null;
                    }
                    case "round": {
                        double x;
                        if(!a0.TryAsNumber(out x)) return FormulaValue.Null;
                        int digits=0;
                        if(args.Length==2) {
                            double d;
                            if(!args[1].Eval(env).TryAsNumber(out d)) return FormulaValue.Null;
                            digits=d<=0?0:(d>=15?15:(int)Math.Round(d));
                        }
                        return FormulaValue.FromNumber(Math.Round(x,digits,MidpointRounding.AwayFromZero));
                    }
                    case "min":
                    case "max": {
                        double x,y;
                        if(!a0.TryAsNumber(out x) || !args[1].Eval(env).TryAsNumber(out y)) return FormulaValue.Null;
                        return FormulaValue.FromNumber(name=="min"?Math.Min(x,y):Math.Max(x,y));
                    }
                    case "lower":
                        return a0.IsNull?FormulaValue.Null:FormulaValue.FromText(a0.AsText().ToLowerInvariant());
                    case "len":
                        return a0.IsNull?FormulaValue.FromNumber(0):FormulaValue.FromNumber(a0.AsText().Length);
                    case "contains": {
                        if(a0.IsNull) return FormulaValue.FromBool(false);
                        var sub=args[1].Eval(env);
                        if(sub.IsNull) return FormulaValue.FromBool(false);
                        return FormulaValue.FromBool(a0.AsText().IndexOf(sub.AsText(),StringComparison.OrdinalIgnoreCase)>=0);
                    }
                    case "startswith": {
                        if(a0.IsNull) return FormulaValue.FromBool(false);
                        var sub=args[1].Eval(env);
                        if(sub.IsNull) return FormulaValue.FromBool(false);
                        return FormulaValue.FromBool(a0.AsText().StartsWith(sub.AsText(),StringComparison.OrdinalIgnoreCase));
                    }
                    case "endswith": {
                        if(a0.IsNull) return FormulaValue.FromBool(false);
                        var sub=args[1].Eval(env);
                        if(sub.IsNull) return FormulaValue.FromBool(false);
                        return FormulaValue.FromBool(a0.AsText().EndsWith(sub.AsText(),StringComparison.OrdinalIgnoreCase));
                    }
                    default:
                        return FormulaValue.Null;
                }
            }
        }
    }

    sealed class FormulaExample {
        public string Title,Source,Description;
        public bool Descending;
    }

    static class FormulaExamples {
        public static readonly FormulaExample[] Sorting={
            new FormulaExample { Title="畫素數：由多到少",Source="mp",Descending=true,Description="公式值是百萬畫素（MP），例如 24 MP 的值為 24；畫素數不代表畫質。" },
            new FormulaExample { Title="長寬比：由直向到橫向",Source="round(ratio, 2)",Description="公式值是寬度 ÷ 高度，取到小數第 2 位；例如直圖 0.67、正方形 1、橫圖 1.78。" },
            new FormulaExample { Title="時間：由新到舊（拍攝優先）",Source="coalesce(date_taken, mtime)",Descending=true,Description="先用拍攝時間，缺少時改用檔案修改時間；兩者都沒有則排最後。" },
            new FormulaExample { Title="每像素位元組：由多到少",Source="size / (width * height)",Descending=true,Description="每像素平均占用的位元組；數值越大代表檔案相對越大，不能作為跨格式畫質評分。" }
        };
        public static readonly FormulaExample[] Filtering={
            new FormulaExample { Title="只看橫圖（寬 > 高）",Source="width > height",Description="保留寬度大於高度的圖片，例如 1600 × 900；不包含正方形。" },
            new FormulaExample { Title="只看直圖（高 > 寬）",Source="height > width",Description="保留高度大於寬度的圖片，例如 900 × 1600；不包含正方形。" },
            new FormulaExample { Title="至少 800 萬畫素（8 MP）",Source="mp >= 8",Description="保留至少 800 萬畫素的圖片，例如 4000 × 2000；不代表原圖或高畫質。" },
            new FormulaExample { Title="只看正方形（寬 = 高）",Source="width == height",Description="保留寬高相同的圖片，例如 1200 × 1200。" }
        };
    }

    sealed class FormulaPreset {
        public string Name;
        public string FilterFormula;
        public string SortFormula;
        // 0 = none / keep sort, 1 = FormulaAscending, 2 = FormulaDescending
        public int SortDirection;
    }

    static class FormulaPresetStore {
        const string FileName = "formula-presets.json";

        static string PortablePath() {
            return Path.Combine(PackagePaths.SettingsRoot, FileName);
        }

        static string LocalAppDataPath() {
            return Path.Combine(AppLog.LogDirectory, FileName);
        }

        static void WriteAtomicUtf8(string path, string content) {
            string dir = Path.GetDirectoryName(path);
            if (!String.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string temp = path + ".tmp";
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        public static FormulaPreset[] Load(string customPath = null) {
            string path;
            if (!String.IsNullOrEmpty(customPath)) {
                path = File.Exists(customPath) ? customPath : null;
            } else {
                string portable = PortablePath();
                string fallback = LocalAppDataPath();
                path = File.Exists(portable) ? portable : (File.Exists(fallback) ? fallback : null);
            }
            if (path == null) return new FormulaPreset[0];
            try {
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (String.IsNullOrWhiteSpace(json)) return new FormulaPreset[0];
                var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                var raw = ser.DeserializeObject(json) as object[];
                if (raw == null) return new FormulaPreset[0];
                var list = new List<FormulaPreset>();
                for (int i = 0; i < raw.Length; i++) {
                    var dict = raw[i] as IDictionary<string, object>;
                    if (dict == null) continue;
                    object nameObj, filterObj, sortObj, dirObj;
                    if (!dict.TryGetValue("name", out nameObj) || nameObj == null) continue;
                    string name = Convert.ToString(nameObj).Trim();
                    if (name.Length == 0) continue;
                    string ff = dict.TryGetValue("filterFormula", out filterObj) && filterObj != null ? Convert.ToString(filterObj) : "";
                    string sf = dict.TryGetValue("sortFormula", out sortObj) && sortObj != null ? Convert.ToString(sortObj) : "";
                    int dir = 0;
                    if (dict.TryGetValue("sortDirection", out dirObj) && dirObj != null) {
                        try { dir = Convert.ToInt32(dirObj); } catch { dir = 0; }
                    }
                    if (dir < 0 || dir > 2) dir = 0;
                    list.Add(new FormulaPreset {
                        Name = name,
                        FilterFormula = ff,
                        SortFormula = sf,
                        SortDirection = dir
                    });
                }
                return list.ToArray();
            } catch (Exception ex) {
                AppLog.Write("FormulaPresets", "Failed to load formula presets.", ex);
                return new FormulaPreset[0];
            }
        }

        public static void SaveAll(FormulaPreset[] presets, string customPath = null) {
            var payload = new List<Dictionary<string, object>>();
            if (presets != null) {
                for (int i = 0; i < presets.Length; i++) {
                    var p = presets[i];
                    if (p == null || String.IsNullOrWhiteSpace(p.Name)) continue;
                    var item = new Dictionary<string, object>();
                    item["name"] = p.Name.Trim();
                    item["filterFormula"] = p.FilterFormula ?? "";
                    item["sortFormula"] = p.SortFormula ?? "";
                    item["sortDirection"] = p.SortDirection < 0 || p.SortDirection > 2 ? 0 : p.SortDirection;
                    payload.Add(item);
                }
            }
            var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
            string json = ser.Serialize(payload);
            if (!String.IsNullOrEmpty(customPath)) {
                WriteAtomicUtf8(customPath, json);
                return;
            }
            try {
                WriteAtomicUtf8(PortablePath(), json);
                return;
            } catch (Exception ex) {
                if(PackagePaths.IsPackaged)throw;
                AppLog.Write("FormulaPresets", "Portable formula-presets.json not writable; falling back to LocalAppData.", ex);
            }
            WriteAtomicUtf8(LocalAppDataPath(), json);
        }

        public static FormulaPreset[] Upsert(FormulaPreset preset, string customPath = null) {
            if (preset == null || String.IsNullOrWhiteSpace(preset.Name))
                throw new ArgumentException("範本名稱不可為空白。");
            string cleanName = preset.Name.Trim();
            var list = new List<FormulaPreset>(Load(customPath));
            var entry = new FormulaPreset {
                Name = cleanName,
                FilterFormula = (preset.FilterFormula ?? "").Trim(),
                SortFormula = (preset.SortFormula ?? "").Trim(),
                SortDirection = preset.SortDirection < 0 || preset.SortDirection > 2 ? 0 : preset.SortDirection
            };
            int existing = list.FindIndex(p => String.Equals(p.Name, cleanName, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) list[existing] = entry;
            else list.Add(entry);
            var result = list.ToArray();
            SaveAll(result, customPath);
            return result;
        }

        public static FormulaPreset[] Delete(string name, string customPath = null) {
            if (String.IsNullOrWhiteSpace(name)) return Load(customPath);
            string cleanName = name.Trim();
            var list = new List<FormulaPreset>(Load(customPath));
            list.RemoveAll(p => String.Equals(p.Name, cleanName, StringComparison.OrdinalIgnoreCase));
            var result = list.ToArray();
            SaveAll(result, customPath);
            return result;
        }
    }
}
