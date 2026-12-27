using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BlinkView {
    sealed class PdfInkStroke {
        public readonly List<Point> Points=new List<Point>(); // normalized [0..1] on rendered page
        public Color Color=Color.FromRgb(220,38,38);
        public double WidthPt=3.0;
        public bool Highlighter;
    }

    sealed class PdfTextNote {
        public double NormX,NormY; // normalized [0..1] top-left anchor on rendered page
        public string Text=String.Empty;
        public double FontSizePt=16.0;
        public Color Color=Color.FromRgb(29,78,216);
        public bool Bold=true;
        public bool WhiteBackdrop;
    }

    sealed class PdfPageAnnotations {
        public readonly List<PdfInkStroke> Strokes=new List<PdfInkStroke>();
        public readonly List<PdfTextNote> Notes=new List<PdfTextNote>();
        public readonly List<PdfRedactRect> Redacts=new List<PdfRedactRect>();
        public readonly List<PdfImageStamp> Images=new List<PdfImageStamp>();
        public bool IsEmpty {
            get { return Strokes.Count==0&&Notes.Count==0&&Redacts.Count==0&&Images.Count==0; }
        }
    }

    // Visual Stamp only. The underlying PDF content remains searchable and extractable.
    sealed class PdfRedactRect {
        public double NormX,NormY,NormW,NormH; // normalized [0..1]
        public Color Color=Color.FromRgb(0,0,0);
    }

    sealed class PdfImageStamp {
        public double NormX,NormY,NormW,NormH; // normalized [0..1]
        public BitmapSource Image;
    }

    static class PdfAnnotator {
        const string Library="pdfium.dll";
        const int AnnotStamp=13;
        const int AnnotInk=15;
        const int AnnotFlagPrint=4;
        const int FillModeAlternate=1;
        const int FillModeWinding=2;
        const uint SaveNoIncremental=2;
        const int DeviceUnits=100000;
        const int MaxBookmarks=2048;
        const int MaxBookmarkDepth=6;
        public const int MaxExtractAllPages=500;
        public const int MaxExtractAllChars=500000;

        static readonly string nativePath=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","pdfium",Library);

        [StructLayout(LayoutKind.Sequential)] struct FS_RECTF { public float Left,Top,Right,Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct FS_POINTF { public float X,Y; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int WriteBlockFn(IntPtr pThis,IntPtr pData,uint size);
        [StructLayout(LayoutKind.Sequential)] struct FPDF_FILEWRITE { public int Version; public WriteBlockFn WriteBlock; }

        public static bool IsAvailable { get { return File.Exists(nativePath); } }

        public static bool IsProtectedOrReadOnly(string pdfPath,out bool isEncrypted,out bool isReadOnly) {
            isEncrypted=false;
            isReadOnly=false;
            if(String.IsNullOrEmpty(pdfPath)||!File.Exists(pdfPath))return true;
            try {
                var attrs=File.GetAttributes(pdfPath);
                isReadOnly=(attrs&FileAttributes.ReadOnly)!=0;
            } catch { isReadOnly=true; }

            if(!String.IsNullOrEmpty(ArchivePasswords.SessionPassword(pdfPath))) {
                isEncrypted=true;
                return true;
            }
            byte[] data=File.ReadAllBytes(pdfPath);
            bool encryptedResult;
            if(!PdfTraditional.TryRunNativeExclusive(()=>{
                var pin=GCHandle.Alloc(data,GCHandleType.Pinned);
                try {
                    IntPtr doc=FPDF_LoadMemDocument(pin.AddrOfPinnedObject(),data.Length,null);
                    if(doc==IntPtr.Zero)return true;
                    try {
                        int rev=FPDF_GetSecurityHandlerRevision(doc);
                        return rev>=0;
                    } finally { FPDF_CloseDocument(doc); }
                } finally { pin.Free(); }
            },out encryptedResult))return true;
            if(encryptedResult)isEncrypted=true;
            return isEncrypted||isReadOnly;
        }

        // Only for menu visibility. Never authorize a write from this flag.
        internal static bool ShowUnlockCommand(string pdfPath,CancellationToken token) {
            return PdfTraditional.WithDocument(pdfPath,token,doc=>FPDF_GetSecurityHandlerRevision(doc)>=0);
        }

        // 1) Read PDF outline / bookmarks for the J jump dialog
        public static KeyValuePair<int,string>[] ReadBookmarks(string pdfPath,CancellationToken token=default(CancellationToken)) {
            var list=new List<KeyValuePair<int,string>>();
            try {
                PdfTraditional.WithDocument(pdfPath,token,doc=>{
                    int remaining=MaxBookmarks;
                    CollectBookmarks(doc,IntPtr.Zero,0,FPDF_GetPageCount(doc),list,token,ref remaining);
                    return true;
                });
            } catch(OperationCanceledException) {throw;}
            catch(Exception ex) {
                list.Clear();
                AppLog.Write("PDF bookmarks","Could not read bookmarks",ex);
            }
            return list.ToArray();
        }

        static void CollectBookmarks(IntPtr doc,IntPtr parent,int depth,int pageCount,List<KeyValuePair<int,string>> list,CancellationToken token,ref int remaining) {
            if(depth>=MaxBookmarkDepth||remaining<=0)return;
            token.ThrowIfCancellationRequested();
            IntPtr bm=FPDFBookmark_GetFirstChild(doc,parent);
            // Charge every node across all levels, including cycles and empty headings.
            while(bm!=IntPtr.Zero&&remaining>0) {
                remaining--;
                token.ThrowIfCancellationRequested();
                IntPtr dest=FPDFBookmark_GetDest(doc,bm);
                if(dest==IntPtr.Zero) {
                    IntPtr act=FPDFBookmark_GetAction(bm);
                    if(act!=IntPtr.Zero)dest=FPDFAction_GetDest(doc,act);
                }
                int pageIdx=dest!=IntPtr.Zero?FPDFDest_GetDestPageIndex(doc,dest):-1;
                string title=ReadBookmarkTitle(bm);
                if(pageIdx>=0&&pageIdx<pageCount&&!String.IsNullOrWhiteSpace(title)) {
                    string indent=depth>0?new string(' ',depth*2):String.Empty;
                    list.Add(new KeyValuePair<int,string>(pageIdx,indent+title.Trim()));
                }
                CollectBookmarks(doc,bm,depth+1,pageCount,list,token,ref remaining);
                if(remaining==0)return;
                bm=FPDFBookmark_GetNextSibling(doc,bm);
            }
        }

        static string ReadBookmarkTitle(IntPtr bm) {
            uint bytes=FPDFBookmark_GetTitle(bm,null,0);
            if(bytes<4||bytes>4096)return String.Empty;
            var buf=new byte[(int)bytes];
            if(FPDFBookmark_GetTitle(bm,buf,bytes)<2)return String.Empty;
            return Encoding.Unicode.GetString(buf,0,(int)bytes-2).Replace("\0",String.Empty);
        }

        // Keep the same verified handle through the read and publication.
        // FileShare.Read blocks replacement and concurrent writers on Windows.
        internal static FileStream OpenSource(string path,FileStamp drawn) {
            var input=File.OpenRead(path);
            try {
                if(!FileStamp.Same(drawn,FileStamp.FromHandle(input.SafeFileHandle)))
                    throw new IOException(I18n.T("檔案已變更或無法核對"));
                return input;
            } catch {input.Dispose();throw;}
        }

        static byte[] ReadSource(FileStream input) {
            long length=input.Length;
            if(length>Int32.MaxValue)throw new IOException();
            using(var reader=new BinaryReader(input,Encoding.UTF8,true)) {
                byte[] bytes=reader.ReadBytes((int)length);
                if(bytes.Length!=length)throw new EndOfStreamException();
                return bytes;
            }
        }

        // 2) Extract all text from PDF (with copy-permission & length safety caps)
        public static string ExtractAllText(string pdfPath,out int totalPages,out int extractedPages,out bool truncated) {
            using(var input=OpenSource(pdfPath,FileStamp.ReadPhysical(pdfPath)))
                return ExtractOpenedText(input,out totalPages,out extractedPages,out truncated);
        }
        internal static string ExtractOpenedText(FileStream input,out int totalPages,out int extractedPages,out bool truncated) {
            totalPages=0;extractedPages=0;truncated=false;
            string password=ArchivePasswords.SessionPassword(input.Name);
            byte[] data=ReadSource(input);
            var sb=new StringBuilder();
            int localTotal=0,localExtracted=0;
            bool localTruncated=false;
            bool ran;
            if(!PdfTraditional.TryRunNativeExclusive(()=>{
                var pin=GCHandle.Alloc(data,GCHandleType.Pinned);
                try {
                    IntPtr doc=FPDF_LoadMemDocument(pin.AddrOfPinnedObject(),data.Length,password);
                    if(doc==IntPtr.Zero)throw new IOException("Could not open PDF.");
                    try {
                        const uint copyContent=0x10;
                        if((FPDF_GetDocPermissions(doc)&copyContent)==0)
                            throw new PdfTextRestrictedException();
                        localTotal=FPDF_GetPageCount(doc);
                        int limitPages=Math.Min(localTotal,MaxExtractAllPages);
                        if(localTotal>limitPages)localTruncated=true;
                        for(int i=0;i<limitPages;i++) {
                            IntPtr page=FPDF_LoadPage(doc,i);
                            if(page==IntPtr.Zero)continue;
                            string pageText=String.Empty;
                            try {
                                IntPtr tp=FPDFText_LoadPage(page);
                                if(tp!=IntPtr.Zero) {
                                    try {
                                        int chars=Math.Min(64000,FPDFText_CountChars(tp));
                                        if(chars>0) {
                                            var buf=new byte[(chars*2+1)*2];
                                            int copied=FPDFText_GetText(tp,0,chars,buf);
                                            if(copied>1&&copied<=buf.Length/2)
                                                pageText=Encoding.Unicode.GetString(buf,0,(copied-1)*2).Replace("\0",String.Empty).Trim();
                                        }
                                    } finally { FPDFText_ClosePage(tp); }
                                }
                            } finally { FPDF_ClosePage(page); }
                            localExtracted++;
                            if(pageText.Length==0)continue;
                            if(sb.Length>0)sb.AppendLine().AppendLine();
                            if(localTotal>1)sb.Append("=== ").Append(i+1).Append(" ===").AppendLine();
                            if(sb.Length+pageText.Length>MaxExtractAllChars) {
                                int remain=Math.Max(0,MaxExtractAllChars-sb.Length);
                                if(remain>0)sb.Append(pageText.Substring(0,remain));
                                localTruncated=true;
                                break;
                            }
                            sb.Append(pageText);
                        }
                    } finally { FPDF_CloseDocument(doc); }
                } finally { pin.Free(); }
                return true;
            },out ran))throw new InvalidOperationException("PDFium renderer is not available.");
            totalPages=localTotal;extractedPages=localExtracted;truncated=localTruncated;
            return sb.ToString();
        }

        // 3) Validate and normalize 1-based page range spec like "1, 3-5, 8"
        public static bool TryNormalizePageRange(string raw,int pageCount,out string normalized,out int selectedPages) {
            normalized=null;
            selectedPages=0;
            if(String.IsNullOrWhiteSpace(raw)||pageCount<1)return false;
            var parts=raw.Split(new[]{',','，',';',' '},StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length==0)return false;
            var clean=new List<string>();
            int total=0;
            foreach(string part in parts) {
                string p=part.Trim();
                int dash=p.IndexOf('-');
                if(dash<0) {
                    int n;
                    if(!Int32.TryParse(p,NumberStyles.None,CultureInfo.InvariantCulture,out n)||n<1||n>pageCount)return false;
                    clean.Add(n.ToString(CultureInfo.InvariantCulture));
                    total++;
                } else {
                    if(p.IndexOf('-',dash+1)>=0)return false;
                    int a,b;
                    if(!Int32.TryParse(p.Substring(0,dash).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out a)||
                        !Int32.TryParse(p.Substring(dash+1).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out b)||
                        a<1||b<1||a>pageCount||b>pageCount||a>b)return false;
                    clean.Add(a==b?a.ToString(CultureInfo.InvariantCulture):a.ToString(CultureInfo.InvariantCulture)+"-"+b.ToString(CultureInfo.InvariantCulture));
                    total+=(b-a+1);
                }
            }
            if(total<=0)return false;
            normalized=String.Join(",",clean.ToArray());
            selectedPages=total;
            return true;
        }

        public static void ExtractPages(string sourcePdfPath,string pageRangeSpec,string targetPath) {
            ExtractPagesChecked(sourcePdfPath,pageRangeSpec,targetPath,FileStamp.ReadPhysical(sourcePdfPath),SaveTarget(targetPath));
        }
        internal static void ExtractPagesChecked(string sourcePdfPath,string pageRangeSpec,string targetPath,FileStamp drawn,FileStamp expected) {
            using(var input=OpenSource(sourcePdfPath,drawn))
                ExtractOpenedPages(input,pageRangeSpec,targetPath,expected);
        }
        static void ExtractOpenedPages(FileStream input,string pageRangeSpec,string targetPath,FileStamp expected) {
            if(String.IsNullOrEmpty(targetPath))throw new ArgumentException("Target path is required.","targetPath");

            string password=ArchivePasswords.SessionPassword(input.Name);
            byte[] sourceBytes=ReadSource(input);
            string tempPath=MakeTempPath(targetPath);

            try {
                bool ran;
                if(!PdfTraditional.TryRunNativeExclusive(()=>{
                    var pin=GCHandle.Alloc(sourceBytes,GCHandleType.Pinned);
                    try {
                        IntPtr srcDoc=FPDF_LoadMemDocument(pin.AddrOfPinnedObject(),sourceBytes.Length,password);
                        if(srcDoc==IntPtr.Zero)throw new IOException("Could not open source PDF.");
                        try {
                            int pageCount=FPDF_GetPageCount(srcDoc);
                            string normalized;
                            int expectedPages;
                            if(!TryNormalizePageRange(pageRangeSpec,pageCount,out normalized,out expectedPages))
                                throw new ArgumentException("Invalid page range.","pageRangeSpec");

                            IntPtr destDoc=FPDF_CreateNewDocument();
                            if(destDoc==IntPtr.Zero)throw new IOException("Could not create destination PDF.");
                            try {
                                if(FPDF_ImportPages(destDoc,srcDoc,normalized,0)==0)
                                    throw new IOException("PDFium failed to import the requested pages.");
                                SaveDocToFile(destDoc,tempPath);
                            } finally { FPDF_CloseDocument(destDoc); }

                            VerifySavedPdf(tempPath,expectedPages);
                        } finally { FPDF_CloseDocument(srcDoc); }
                    } finally { pin.Free(); }
                    return true;
                },out ran))throw new InvalidOperationException("PDFium renderer is not available.");
            } catch {
                TryDelete(tempPath);
                throw;
            }
            CommitTempFile(tempPath,targetPath,expected);
        }

        // 5) Save unlocked (unencrypted) copy of an already-unlocked encrypted PDF
        public static void SaveUnlockedCopy(string sourcePdfPath,string targetPath) {
            SaveUnlockedCopyChecked(sourcePdfPath,targetPath,FileStamp.ReadPhysical(sourcePdfPath),SaveTarget(targetPath));
        }
        internal static void SaveUnlockedCopyChecked(string sourcePdfPath,string targetPath,FileStamp drawn,FileStamp expected) {
            using(var input=OpenSource(sourcePdfPath,drawn))
                SaveOpenedCopy(input,targetPath,expected);
        }
        static void SaveOpenedCopy(FileStream input,string targetPath,FileStamp expected) {
            if(String.IsNullOrEmpty(targetPath))throw new ArgumentException("Target path is required.","targetPath");

            string password=ArchivePasswords.SessionPassword(input.Name);
            byte[] sourceBytes=ReadSource(input);
            string tempPath=MakeTempPath(targetPath);

            try {
                bool ran;
                if(!PdfTraditional.TryRunNativeExclusive(()=>{
                    var pin=GCHandle.Alloc(sourceBytes,GCHandleType.Pinned);
                    try {
                        IntPtr doc=FPDF_LoadMemDocument(pin.AddrOfPinnedObject(),sourceBytes.Length,password);
                        if(doc==IntPtr.Zero)throw new IOException("Could not open source PDF with current session password.");
                        try {
                            int pageCount=FPDF_GetPageCount(doc);
                            SaveDocToFile(doc,tempPath);
                            VerifySavedPdf(tempPath,pageCount);
                        } finally { FPDF_CloseDocument(doc); }
                    } finally { pin.Free(); }
                    return true;
                },out ran))throw new InvalidOperationException("PDFium renderer is not available.");
            } catch {
                TryDelete(tempPath);
                throw;
            }
            CommitTempFile(tempPath,targetPath,expected);
        }

        // 4) Save annotated PDF (single-page convenience wrapper)
        public static void SaveAnnotated(string sourcePdfPath,int pageIndexZeroBased,IList<PdfInkStroke> strokes,
            IList<PdfTextNote> notes,string targetPath,bool overwriteOriginal,
            IList<PdfRedactRect> redacts=null,IList<PdfImageStamp> images=null) {
            var page=new PdfPageAnnotations();
            if(strokes!=null)page.Strokes.AddRange(strokes);
            if(notes!=null)page.Notes.AddRange(notes);
            if(redacts!=null)page.Redacts.AddRange(redacts);
            if(images!=null)page.Images.AddRange(images);
            var map=new Dictionary<int,PdfPageAnnotations>();
            map[pageIndexZeroBased]=page;
            SaveAnnotatedPages(sourcePdfPath,map,targetPath,overwriteOriginal);
        }

        public static void SaveAnnotatedPages(string sourcePdfPath,IDictionary<int,PdfPageAnnotations> pages,
            string targetPath,bool overwriteOriginal) {
            SaveAnnotatedPagesCore(sourcePdfPath,pages,targetPath,overwriteOriginal,null);
        }

        // A per-save callback lets regression tests simulate damaged output without global hooks.
        internal static void SaveAnnotatedPagesCore(string sourcePdfPath,IDictionary<int,PdfPageAnnotations> pages,
            string targetPath,bool overwriteOriginal,Action<string> beforeVerification) {
            SaveAnnotatedPagesChecked(sourcePdfPath,pages,targetPath,overwriteOriginal,
                String.IsNullOrEmpty(sourcePdfPath)?null:FileStamp.ReadPhysical(sourcePdfPath),SaveTarget(targetPath),beforeVerification);
        }

        // Null destination means that no file was selected for replacement. A
        // second warning must never authorize a file that appears in the interim.
        internal static void SaveAnnotatedPagesChecked(string sourcePdfPath,IDictionary<int,PdfPageAnnotations> pages,
            string targetPath,bool overwriteOriginal,FileStamp openedSource,FileStamp expected,Action<string> beforeVerification) {
            if(String.IsNullOrEmpty(sourcePdfPath)||!File.Exists(sourcePdfPath))
                throw new FileNotFoundException("PDF not found.",sourcePdfPath);
            if(String.IsNullOrEmpty(targetPath))
                throw new ArgumentException("Target path is required.","targetPath");
            if(pages==null||pages.Count==0)
                throw new InvalidOperationException("No annotations to save.");
            overwriteOriginal=overwriteOriginal||String.Equals(Path.GetFullPath(sourcePdfPath),
                Path.GetFullPath(targetPath),StringComparison.OrdinalIgnoreCase);
            if(!FileStamp.Same(openedSource,FileStamp.ReadPhysical(sourcePdfPath))||
                (expected==null?File.Exists(targetPath):!FileStamp.Same(expected,FileStamp.ReadPhysical(targetPath)))||
                (overwriteOriginal&&!FileStamp.Same(openedSource,expected)))
                throw new IOException(I18n.T("檔案已變更或無法核對"));
            bool encrypted,readOnly;
            if(overwriteOriginal&&IsProtectedOrReadOnly(sourcePdfPath,out encrypted,out readOnly))
                throw new InvalidOperationException("Protected or read-only PDF cannot be overwritten directly.");

            string password=ArchivePasswords.SessionPassword(sourcePdfPath);
            string tempPath=MakeTempPath(targetPath);

            byte[] sourceBytes;
            using(var input=File.OpenRead(sourcePdfPath)) {
                if(!FileStamp.Same(openedSource,FileStamp.FromHandle(input.SafeFileHandle)))
                    throw new IOException(I18n.T("檔案已變更或無法核對"));
                if(input.Length>Int32.MaxValue)throw new IOException();
                using(var reader=new BinaryReader(input))sourceBytes=reader.ReadBytes((int)input.Length);
            }
            try {
                bool ran;
                if(!PdfTraditional.TryRunNativeExclusive(()=>{
                    int pageCount;
                    var originalCounts=new Dictionary<int,int>();
                    var pin=GCHandle.Alloc(sourceBytes,GCHandleType.Pinned);
                    try {
                        IntPtr doc=FPDF_LoadMemDocument(pin.AddrOfPinnedObject(),sourceBytes.Length,password);
                        if(doc==IntPtr.Zero)throw new IOException("Could not open source PDF for annotation.");
                        try {
                            pageCount=FPDF_GetPageCount(doc);
                            foreach(var kv in pages) {
                                if(kv.Value==null)throw new ArgumentException("Missing PDF annotations.","pages");
                                if(kv.Value.IsEmpty)continue;
                                int pageIdx=kv.Key;
                                if(pageIdx<0||pageIdx>=pageCount)throw new ArgumentOutOfRangeException("pages");
                                IntPtr page=FPDF_LoadPage(doc,pageIdx);
                                if(page==IntPtr.Zero)throw new IOException("Could not load target PDF page.");
                                try {
                                    double pageW=FPDF_GetPageWidthF(page);
                                    double pageH=FPDF_GetPageHeightF(page);
                                    if(!(pageW>=1&&pageW<=float.MaxValue&&pageH>=1&&pageH<=float.MaxValue))
                                        throw new IOException("Invalid PDF page dimensions.");
                                    int existing=FPDFPage_GetAnnotCount(page);
                                    if(existing<0)throw new IOException("Could not count PDF annotations.");
                                    originalCounts.Add(pageIdx,existing);
                                    var pa=kv.Value;
                                    for(int i=0;i<pa.Redacts.Count;i++)AppendRedactAnnotation(page,pa.Redacts[i]);
                                    for(int i=0;i<pa.Strokes.Count;i++)AppendInkAnnotation(page,pa.Strokes[i]);
                                    for(int i=0;i<pa.Images.Count;i++)AppendImageStampAnnotation(doc,page,pa.Images[i]);
                                    for(int i=0;i<pa.Notes.Count;i++)AppendTextStampAnnotation(page,pageW,pageH,pa.Notes[i]);
                                } finally { FPDF_ClosePage(page); }
                            }
                            if(originalCounts.Count==0)throw new InvalidOperationException("No annotations to save.");
                            SaveDocToFile(doc,tempPath);
                        } finally { FPDF_CloseDocument(doc); }
                    } finally { pin.Free(); }

                    if(beforeVerification!=null)beforeVerification(tempPath);
                    VerifySavedPdf(tempPath,pageCount,originalCounts,pages);
                    return true;
                },out ran))throw new InvalidOperationException("PDFium renderer is not available.");

                // Overwrite already checks the original under its replacement
                // handle. For Save As, keep the separate source stable until publication.
                using(var guard=overwriteOriginal?null:File.OpenRead(sourcePdfPath)) {
                    if(guard!=null&&!FileStamp.Same(openedSource,FileStamp.FromHandle(guard.SafeFileHandle)))
                        throw new IOException(I18n.T("檔案已變更或無法核對"));
                    CommitTempFile(tempPath,targetPath,expected);
                }
            } catch {
                TryDelete(tempPath);
                throw;
            }
        }

        static string MakeTempPath(string targetPath) {
            string targetDir=Path.GetDirectoryName(Path.GetFullPath(targetPath));
            if(!String.IsNullOrEmpty(targetDir)&&!Directory.Exists(targetDir))Directory.CreateDirectory(targetDir);
            return targetPath+"."+Guid.NewGuid().ToString("N").Substring(0,8)+".bvtmp";
        }

        static void SaveDocToFile(IntPtr doc,string tempPath) {
            Exception writeError=null;
            int ok;
            try {
                using(var fs=new FileStream(tempPath,FileMode.Create,FileAccess.Write,FileShare.None)) {
                    WriteBlockFn cb=(pThis,pData,size)=>{
                        if(size==0)return 1;
                        try {
                            byte[] tmp=new byte[size];
                            Marshal.Copy(pData,tmp,0,(int)size);
                            fs.Write(tmp,0,(int)size);
                            return 1;
                        } catch(Exception ex) {
                            writeError=ex;
                            return 0;
                        }
                    };
                    var fw=new FPDF_FILEWRITE {Version=1,WriteBlock=cb};
                    ok=FPDF_SaveAsCopy(doc,ref fw,SaveNoIncremental);
                    GC.KeepAlive(cb);
                }
            } catch {
                TryDelete(tempPath);
                throw;
            }
            if(writeError!=null) {
                TryDelete(tempPath);
                throw new IOException("PDFium failed to write the PDF: "+writeError.Message,writeError);
            }
            if(ok==0) {
                TryDelete(tempPath);
                throw new IOException("PDFium failed to save the PDF.");
            }
        }

        static void VerifySavedPdf(string tempPath,int expectedPageCount,Dictionary<int,int> originalCounts=null,
            IDictionary<int,PdfPageAnnotations> pages=null) {
            byte[] written=File.ReadAllBytes(tempPath);
            if(written.Length<64)throw new IOException("Saved PDF is unexpectedly empty.");
            var vpin=GCHandle.Alloc(written,GCHandleType.Pinned);
            try {
                IntPtr vdoc=FPDF_LoadMemDocument(vpin.AddrOfPinnedObject(),written.Length,null);
                if(vdoc==IntPtr.Zero)throw new IOException("Saved PDF failed verification.");
                try {
                    if(expectedPageCount<1||FPDF_GetPageCount(vdoc)!=expectedPageCount)
                        throw new IOException("Saved PDF page count mismatch.");
                    if(originalCounts!=null) {
                        foreach(var kv in originalCounts) {
                            IntPtr page=FPDF_LoadPage(vdoc,kv.Key);
                            if(page==IntPtr.Zero)throw new IOException("Could not reopen annotated PDF page.");
                            try { VerifyAnnotations(page,kv.Value,pages[kv.Key]); }
                            finally { FPDF_ClosePage(page); }
                        }
                    }
                } finally { FPDF_CloseDocument(vdoc); }
            } finally { vpin.Free(); }
        }

        // Only inspect our additions. Existing annotations may use other subtypes or appearances.
        const int ObjectPath=2,ObjectImage=3;
        static void VerifyAnnotations(IntPtr page,int first,PdfPageAnnotations pa) {
            int expected=checked(first+pa.Redacts.Count+pa.Strokes.Count+pa.Images.Count+pa.Notes.Count);
            if(FPDFPage_GetAnnotCount(page)!=expected)throw new IOException("Saved PDF annotation count mismatch.");
            int index=first;
            foreach(var box in pa.Redacts)VerifyAnnotation(page,index++,ObjectPath,1);
            foreach(var stroke in pa.Strokes)VerifyAnnotation(page,index++,0,Math.Max(2,stroke.Points.Count));
            foreach(var image in pa.Images)VerifyAnnotation(page,index++,ObjectImage,1);
            foreach(var note in pa.Notes)VerifyAnnotation(page,index++,ObjectPath,note.WhiteBackdrop?2:1);
        }

        static void VerifyAnnotation(IntPtr page,int index,int objectType,int count) {
            IntPtr annot=FPDFPage_GetAnnot(page,index);
            if(annot==IntPtr.Zero)throw new IOException("Could not reopen PDF annotation.");
            try {
                FS_RECTF rect;
                if(FPDFAnnot_GetRect(annot,out rect)==0||!(rect.Right>rect.Left&&rect.Top>rect.Bottom)||
                    (FPDFAnnot_GetFlags(annot)&AnnotFlagPrint)==0)
                    throw new IOException("Saved PDF annotation has invalid bounds or flags.");
                if(objectType==0) {
                    if(FPDFAnnot_GetSubtype(annot)!=AnnotInk||FPDFAnnot_GetInkListCount(annot)!=1||
                        FPDFAnnot_GetInkListPath(annot,0,IntPtr.Zero,0)!=count)
                        throw new IOException("Saved PDF ink stroke mismatch.");
                } else {
                    if(FPDFAnnot_GetSubtype(annot)!=AnnotStamp||FPDFAnnot_GetObjectCount(annot)!=count)
                        throw new IOException("Saved PDF stamp appearance mismatch.");
                    for(int i=0;i<count;i++) {
                        IntPtr obj=FPDFAnnot_GetObject(annot,i); // borrowed from annot
                        if(obj==IntPtr.Zero||FPDFPageObj_GetType(obj)!=objectType)
                            throw new IOException("Saved PDF stamp object mismatch.");
                    }
                }
            } finally { FPDFPage_CloseAnnot(annot); }
        }

        static FileStamp SaveTarget(string path) {
            if(!File.Exists(path))return null;
            var target=FileStamp.ReadPhysical(path);
            if(target==null)throw new IOException("Cannot verify PDF destination.");
            return target;
        }

        static void CommitTempFile(string tempPath,string targetPath,FileStamp expected) {
            try {
                if(expected==null) {
                    // Never overwrite a new file created after the user chose this name.
                    File.Move(tempPath,targetPath);
                    return;
                }
                PdfTraditional.ReleaseNativeDocumentAndWait();
                PdfSource.ReleaseOpenDocument(targetPath);
                // Block new writers. ReplaceFile still needs delete sharing, so verify
                // the actual victim as well as the identity captured before PDFium ran.
                using(var input=new FileStream(targetPath,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)) {
                    FileStamp draft=FileStamp.ReadPhysical(tempPath);
                    if(draft==null||!FileStamp.Same(expected,FileStamp.FromHandle(input.SafeFileHandle)))
                        throw new IOException("PDF destination changed while saving.");
                    string backup=tempPath+".previous";
                    try { File.Replace(tempPath,targetPath,backup,true); }
                    catch(IOException) {
                        if(!File.Exists(targetPath)&&expected.SameFile(FileStamp.ReadPhysical(backup)))
                            File.Move(backup,targetPath);
                        throw;
                    }
                    FileStamp.VerifyReplacement(targetPath,backup,expected,draft);
                }
                PdfTraditional.ReleaseNativeDocument();
            } catch {
                TryDelete(tempPath);
                throw;
            }
        }

        static void Require(int success,string operation) {
            if(success==0)throw new IOException("PDFium failed: "+operation+".");
        }

        static IntPtr RequireHandle(IntPtr handle,string operation) {
            if(handle==IntPtr.Zero)throw new IOException("PDFium failed: "+operation+".");
            return handle;
        }

        // On success PDFium takes ownership. On failure the caller's finally frees the object.
        static void AppendObject(IntPtr stamp,ref IntPtr obj) {
            Require(FPDFAnnot_AppendObject(stamp,obj),"FPDFAnnot_AppendObject");
            obj=IntPtr.Zero;
        }

        static void AppendStamp(IntPtr page,FS_RECTF rect,ref IntPtr obj,PdfTextNote note=null) {
            IntPtr stamp=RequireHandle(FPDFPage_CreateAnnot(page,AnnotStamp),"FPDFPage_CreateAnnot");
            try {
                Require(FPDFAnnot_SetRect(stamp,ref rect),"FPDFAnnot_SetRect");
                if(note!=null&&note.WhiteBackdrop) {
                    IntPtr bg=RequireHandle(FPDFPageObj_CreateNewPath(rect.Left,rect.Bottom),"FPDFPageObj_CreateNewPath");
                    try {
                        Require(FPDFPath_LineTo(bg,rect.Right,rect.Bottom),"FPDFPath_LineTo");
                        Require(FPDFPath_LineTo(bg,rect.Right,rect.Top),"FPDFPath_LineTo");
                        Require(FPDFPath_LineTo(bg,rect.Left,rect.Top),"FPDFPath_LineTo");
                        Require(FPDFPath_Close(bg),"FPDFPath_Close");
                        Require(FPDFPageObj_SetFillColor(bg,255,255,255,235),"FPDFPageObj_SetFillColor");
                        Require(FPDFPath_SetDrawMode(bg,FillModeWinding,0),"FPDFPath_SetDrawMode");
                        AppendObject(stamp,ref bg);
                    } finally { if(bg!=IntPtr.Zero)FPDFPageObj_Destroy(bg); }
                }
                AppendObject(stamp,ref obj);
                Require(FPDFAnnot_SetFlags(stamp,AnnotFlagPrint),"FPDFAnnot_SetFlags");
                if(note!=null) {
                    byte[] utf16=Encoding.Unicode.GetBytes(note.Text+"\0");
                    Require(FPDFAnnot_SetStringValue(stamp,"Contents",utf16),"FPDFAnnot_SetStringValue");
                }
            } finally { FPDFPage_CloseAnnot(stamp); }
        }

        static void AppendRedactAnnotation(IntPtr page,PdfRedactRect r) {
            if(r==null||!(r.NormW>0.001&&r.NormH>0.001))throw new IOException("Invalid PDF cover rectangle.");
            double x1,y1,x2,y2,x3,y3,x4,y4;
            NormToPdf(page,r.NormX,r.NormY,out x1,out y1);
            NormToPdf(page,r.NormX+r.NormW,r.NormY,out x2,out y2);
            NormToPdf(page,r.NormX+r.NormW,r.NormY+r.NormH,out x3,out y3);
            NormToPdf(page,r.NormX,r.NormY+r.NormH,out x4,out y4);

            IntPtr pathObj=RequireHandle(FPDFPageObj_CreateNewPath((float)x1,(float)y1),"FPDFPageObj_CreateNewPath");
            try {
                Require(FPDFPath_LineTo(pathObj,(float)x2,(float)y2),"FPDFPath_LineTo");
                Require(FPDFPath_LineTo(pathObj,(float)x3,(float)y3),"FPDFPath_LineTo");
                Require(FPDFPath_LineTo(pathObj,(float)x4,(float)y4),"FPDFPath_LineTo");
                Require(FPDFPath_Close(pathObj),"FPDFPath_Close");
                Require(FPDFPageObj_SetFillColor(pathObj,r.Color.R,r.Color.G,r.Color.B,255),"FPDFPageObj_SetFillColor");
                Require(FPDFPath_SetDrawMode(pathObj,FillModeWinding,0),"FPDFPath_SetDrawMode");

                float minX=(float)Math.Min(Math.Min(x1,x2),Math.Min(x3,x4));
                float maxX=(float)Math.Max(Math.Max(x1,x2),Math.Max(x3,x4));
                float minY=(float)Math.Min(Math.Min(y1,y2),Math.Min(y3,y4));
                float maxY=(float)Math.Max(Math.Max(y1,y2),Math.Max(y3,y4));

                var rect=new FS_RECTF {Left=minX,Bottom=minY,Right=maxX,Top=maxY};
                AppendStamp(page,rect,ref pathObj);
            } finally { if(pathObj!=IntPtr.Zero)FPDFPageObj_Destroy(pathObj); }
        }

        static void AppendImageStampAnnotation(IntPtr doc,IntPtr page,PdfImageStamp imgStamp) {
            if(imgStamp==null||imgStamp.Image==null||!(imgStamp.NormW>0.001&&imgStamp.NormH>0.001))
                throw new IOException("Invalid PDF image stamp.");
            BitmapSource src=imgStamp.Image;
            if(src.Format!=PixelFormats.Bgra32) {
                var converted=new FormatConvertedBitmap(src,PixelFormats.Bgra32,null,0);
                converted.Freeze();
                src=converted;
            }
            int w=src.PixelWidth,h=src.PixelHeight;
            if(w<1||h<1||w>4096||h>4096)throw new IOException("Invalid image stamp dimensions.");

            IntPtr bmp=RequireHandle(FPDFBitmap_Create(w,h,1),"FPDFBitmap_Create"); // BGRA with alpha
            try {
                IntPtr dstBuf=FPDFBitmap_GetBuffer(bmp);
                int dstStride=FPDFBitmap_GetStride(bmp);
                int srcStride=w*4;
                if(dstBuf==IntPtr.Zero||dstStride<srcStride)throw new IOException("Invalid PDFium bitmap buffer.");
                byte[] pixels=new byte[srcStride*h];
                src.CopyPixels(pixels,srcStride,0);
                if(dstStride==srcStride) {
                    Marshal.Copy(pixels,0,dstBuf,pixels.Length);
                } else {
                    for(int y=0;y<h;y++)
                        Marshal.Copy(pixels,y*srcStride,new IntPtr(dstBuf.ToInt64()+(long)y*dstStride),srcStride);
                }

                IntPtr imgObj=RequireHandle(FPDFPageObj_NewImageObj(doc),"FPDFPageObj_NewImageObj");
                try {
                    Require(FPDFImageObj_SetBitmap(IntPtr.Zero,0,imgObj,bmp),"FPDFImageObj_SetBitmap");
                    double blX,blY,brX,brY,tlX,tlY;
                    NormToPdf(page,imgStamp.NormX,imgStamp.NormY+imgStamp.NormH,out blX,out blY);
                    NormToPdf(page,imgStamp.NormX+imgStamp.NormW,imgStamp.NormY+imgStamp.NormH,out brX,out brY);
                    NormToPdf(page,imgStamp.NormX,imgStamp.NormY,out tlX,out tlY);

                    double a=brX-blX,b=brY-blY;
                    double c=tlX-blX,d=tlY-blY;
                    Require(FPDFImageObj_SetMatrix(imgObj,a,b,c,d,blX,blY),"FPDFImageObj_SetMatrix");

                    float minX=(float)Math.Min(Math.Min(blX,brX),Math.Min(tlX,tlX+a));
                    float maxX=(float)Math.Max(Math.Max(blX,brX),Math.Max(tlX,tlX+a));
                    float minY=(float)Math.Min(Math.Min(blY,brY),Math.Min(tlY,tlY+b));
                    float maxY=(float)Math.Max(Math.Max(blY,brY),Math.Max(tlY,tlY+b));

                    var rect=new FS_RECTF {Left=minX,Bottom=minY,Right=maxX,Top=maxY};
                    AppendStamp(page,rect,ref imgObj);
                } finally { if(imgObj!=IntPtr.Zero)FPDFPageObj_Destroy(imgObj); }
            } finally { FPDFBitmap_Destroy(bmp); }
        }

        static void AppendInkAnnotation(IntPtr page,PdfInkStroke stroke) {
            if(stroke==null||stroke.Points.Count==0||!(stroke.WidthPt>0&&stroke.WidthPt<=float.MaxValue))
                throw new IOException("Invalid PDF ink stroke.");
            var pts=new FS_POINTF[stroke.Points.Count==1?2:stroke.Points.Count];
            float minX=float.MaxValue,minY=float.MaxValue,maxX=float.MinValue,maxY=float.MinValue;
            for(int i=0;i<stroke.Points.Count;i++) {
                double px,py;
                NormToPdf(page,stroke.Points[i].X,stroke.Points[i].Y,out px,out py);
                pts[i]=new FS_POINTF {X=(float)px,Y=(float)py};
                if(pts[i].X<minX)minX=pts[i].X;
                if(pts[i].Y<minY)minY=pts[i].Y;
                if(pts[i].X>maxX)maxX=pts[i].X;
                if(pts[i].Y>maxY)maxY=pts[i].Y;
            }
            if(stroke.Points.Count==1) {
                pts[1]=new FS_POINTF {X=pts[0].X+0.5f,Y=pts[0].Y+0.5f};
                maxX=Math.Max(maxX,pts[1].X);maxY=Math.Max(maxY,pts[1].Y);
            }
            IntPtr annot=RequireHandle(FPDFPage_CreateAnnot(page,AnnotInk),"FPDFPage_CreateAnnot");
            try {
                float pad=(float)Math.Max(2.0,stroke.WidthPt+2.0);
                var rect=new FS_RECTF {Left=minX-pad,Bottom=minY-pad,Right=maxX+pad,Top=maxY+pad};
                byte alpha=stroke.Highlighter?(byte)96:stroke.Color.A;
                // The first ink path has index 0. Only a negative result means failure.
                if(FPDFAnnot_AddInkStroke(annot,pts,(UIntPtr)pts.Length)<0)
                    throw new IOException("PDFium failed: FPDFAnnot_AddInkStroke.");
                Require(FPDFAnnot_SetColor(annot,0,stroke.Color.R,stroke.Color.G,stroke.Color.B,alpha),"FPDFAnnot_SetColor");
                Require(FPDFAnnot_SetBorder(annot,0,0,(float)Math.Max(0.5,stroke.WidthPt)),"FPDFAnnot_SetBorder");
                Require(FPDFAnnot_SetRect(annot,ref rect),"FPDFAnnot_SetRect");
                Require(FPDFAnnot_SetFlags(annot,AnnotFlagPrint),"FPDFAnnot_SetFlags");
            } finally { FPDFPage_CloseAnnot(annot); }
        }

        static void AppendTextStampAnnotation(IntPtr page,double pageW,double pageH,PdfTextNote note) {
            if(note==null||String.IsNullOrWhiteSpace(note.Text)||note.Text.IndexOf('\0')>=0)
                throw new IOException("Invalid PDF text stamp.");
            double fontSize=Math.Max(6.0,Math.Min(144.0,note.FontSizePt));
            var typeface=new Typeface(new FontFamily("Microsoft JhengHei"),FontStyles.Normal,
                note.Bold?FontWeights.Bold:FontWeights.Normal,FontStretches.Normal);
            var ft=new FormattedText(note.Text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
                typeface,fontSize,Brushes.Black,1.0);
            Geometry geo=ft.BuildGeometry(new Point(0,0));
            PathGeometry pg=PathGeometry.CreateFromGeometry(geo);
            if(pg==null||pg.Figures.Count==0)throw new IOException("PDF text stamp has no glyphs.");

            float minX=float.MaxValue,minY=float.MaxValue,maxX=float.MinValue,maxY=float.MinValue;
            IntPtr pathObj=IntPtr.Zero;
            MapPointAction mapPt=(Point g,out float ox,out float oy)=>{
                double nx=note.NormX+g.X/pageW;
                double ny=note.NormY+g.Y/pageH;
                double px,py;
                NormToPdf(page,nx,ny,out px,out py);
                ox=(float)px;oy=(float)py;
                if(ox<minX)minX=ox; if(oy<minY)minY=oy;
                if(ox>maxX)maxX=ox; if(oy>maxY)maxY=oy;
            };

            try {
                foreach(PathFigure fig in pg.Figures) {
                    float sx,sy;
                    mapPt(fig.StartPoint,out sx,out sy);
                    if(pathObj==IntPtr.Zero)pathObj=RequireHandle(FPDFPageObj_CreateNewPath(sx,sy),"FPDFPageObj_CreateNewPath");
                    else Require(FPDFPath_MoveTo(pathObj,sx,sy),"FPDFPath_MoveTo");

                    Point cur=fig.StartPoint;
                    foreach(PathSegment seg in fig.Segments) {
                        var ls=seg as LineSegment;
                        if(ls!=null) {
                            float x,y;mapPt(ls.Point,out x,out y);
                            Require(FPDFPath_LineTo(pathObj,x,y),"FPDFPath_LineTo");cur=ls.Point;continue;
                        }
                        var pls=seg as PolyLineSegment;
                        if(pls!=null) {
                            foreach(Point pt in pls.Points) {
                                float x,y;mapPt(pt,out x,out y);
                                Require(FPDFPath_LineTo(pathObj,x,y),"FPDFPath_LineTo");cur=pt;
                            }
                            continue;
                        }
                        var bs=seg as BezierSegment;
                        if(bs!=null) {
                            float x1,y1,x2,y2,x3,y3;
                            mapPt(bs.Point1,out x1,out y1);mapPt(bs.Point2,out x2,out y2);mapPt(bs.Point3,out x3,out y3);
                            Require(FPDFPath_BezierTo(pathObj,x1,y1,x2,y2,x3,y3),"FPDFPath_BezierTo");cur=bs.Point3;continue;
                        }
                        var pbs=seg as PolyBezierSegment;
                        if(pbs!=null) {
                            for(int i=0;i+2<pbs.Points.Count;i+=3) {
                                float x1,y1,x2,y2,x3,y3;
                                mapPt(pbs.Points[i],out x1,out y1);
                                mapPt(pbs.Points[i+1],out x2,out y2);
                                mapPt(pbs.Points[i+2],out x3,out y3);
                                Require(FPDFPath_BezierTo(pathObj,x1,y1,x2,y2,x3,y3),"FPDFPath_BezierTo");cur=pbs.Points[i+2];
                            }
                            continue;
                        }
                        var qs=seg as QuadraticBezierSegment;
                        if(qs!=null) {
                            Point c1=new Point(cur.X+2.0/3.0*(qs.Point1.X-cur.X),cur.Y+2.0/3.0*(qs.Point1.Y-cur.Y));
                            Point c2=new Point(qs.Point2.X+2.0/3.0*(qs.Point1.X-qs.Point2.X),qs.Point2.Y+2.0/3.0*(qs.Point1.Y-qs.Point2.Y));
                            float x1,y1,x2,y2,x3,y3;
                            mapPt(c1,out x1,out y1);mapPt(c2,out x2,out y2);mapPt(qs.Point2,out x3,out y3);
                            Require(FPDFPath_BezierTo(pathObj,x1,y1,x2,y2,x3,y3),"FPDFPath_BezierTo");cur=qs.Point2;continue;
                        }
                        var pqs=seg as PolyQuadraticBezierSegment;
                        if(pqs!=null) {
                            for(int i=0;i+1<pqs.Points.Count;i+=2) {
                                Point q1=pqs.Points[i],q2=pqs.Points[i+1];
                                Point c1=new Point(cur.X+2.0/3.0*(q1.X-cur.X),cur.Y+2.0/3.0*(q1.Y-cur.Y));
                                Point c2=new Point(q2.X+2.0/3.0*(q1.X-q2.X),q2.Y+2.0/3.0*(q1.Y-q2.Y));
                                float x1,y1,x2,y2,x3,y3;
                                mapPt(c1,out x1,out y1);mapPt(c2,out x2,out y2);mapPt(q2,out x3,out y3);
                                Require(FPDFPath_BezierTo(pathObj,x1,y1,x2,y2,x3,y3),"FPDFPath_BezierTo");cur=q2;
                            }
                            continue;
                        }
                        throw new IOException("Unsupported PDF text outline segment.");
                    }
                    if(fig.IsClosed)Require(FPDFPath_Close(pathObj),"FPDFPath_Close");
                }

                Require(FPDFPageObj_SetFillColor(pathObj,note.Color.R,note.Color.G,note.Color.B,note.Color.A),"FPDFPageObj_SetFillColor");
                Require(FPDFPath_SetDrawMode(pathObj,pg.FillRule==FillRule.Nonzero?FillModeWinding:FillModeAlternate,0),"FPDFPath_SetDrawMode");

                float pad=note.WhiteBackdrop?4.0f:2.0f;
                var rect=new FS_RECTF {Left=minX-pad,Bottom=minY-pad,Right=maxX+pad,Top=maxY+pad};
                AppendStamp(page,rect,ref pathObj,note);
            } finally { if(pathObj!=IntPtr.Zero)FPDFPageObj_Destroy(pathObj); }
        }

        static void NormToPdf(IntPtr page,double nx,double ny,out double px,out double py) {
            int dx=checked((int)Math.Round(nx*DeviceUnits));
            int dy=checked((int)Math.Round(ny*DeviceUnits));
            Require(FPDF_DeviceToPage(page,0,0,DeviceUnits,DeviceUnits,0,dx,dy,out px,out py),"FPDF_DeviceToPage");
            if(!(Math.Abs(px)<=float.MaxValue&&Math.Abs(py)<=float.MaxValue))
                throw new IOException("Invalid PDF annotation coordinates.");
        }

        static void TryDelete(string path) {
            try { if(!String.IsNullOrEmpty(path)&&File.Exists(path))File.Delete(path); } catch {}
        }

        delegate void MapPointAction(Point g,out float ox,out float oy);

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibraryEx(string file,IntPtr reserved,uint flags);
        [DllImport(Library)] static extern void FPDF_InitLibrary();
        [DllImport(Library)] static extern IntPtr FPDF_LoadMemDocument(IntPtr data,int size,string password);
        [DllImport(Library)] static extern IntPtr FPDF_CreateNewDocument();
        [DllImport(Library,CharSet=CharSet.Ansi)] static extern int FPDF_ImportPages(IntPtr destDoc,IntPtr srcDoc,string pageRange,int index);
        [DllImport(Library)] static extern void FPDF_CloseDocument(IntPtr doc);
        [DllImport(Library)] static extern int FPDF_GetPageCount(IntPtr doc);
        [DllImport(Library)] static extern uint FPDF_GetDocPermissions(IntPtr doc);
        [DllImport(Library)] static extern int FPDF_GetSecurityHandlerRevision(IntPtr doc);
        [DllImport(Library)] static extern IntPtr FPDF_LoadPage(IntPtr doc,int index);
        [DllImport(Library)] static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Library)] static extern float FPDF_GetPageWidthF(IntPtr page);
        [DllImport(Library)] static extern float FPDF_GetPageHeightF(IntPtr page);
        [DllImport(Library)] static extern int FPDF_DeviceToPage(IntPtr page,int startX,int startY,int sizeX,int sizeY,int rotate,int deviceX,int deviceY,out double pageX,out double pageY);
        [DllImport(Library)] static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(Library)] static extern int FPDFText_CountChars(IntPtr textPage);
        [DllImport(Library)] static extern int FPDFText_GetText(IntPtr textPage,int start,int count,[Out] byte[] text);
        [DllImport(Library)] static extern void FPDFText_ClosePage(IntPtr textPage);
        [DllImport(Library)] static extern IntPtr FPDFBookmark_GetFirstChild(IntPtr doc,IntPtr bookmark);
        [DllImport(Library)] static extern IntPtr FPDFBookmark_GetNextSibling(IntPtr doc,IntPtr bookmark);
        [DllImport(Library)] static extern uint FPDFBookmark_GetTitle(IntPtr bookmark,[Out] byte[] buffer,uint buflen);
        [DllImport(Library)] static extern IntPtr FPDFBookmark_GetDest(IntPtr doc,IntPtr bookmark);
        [DllImport(Library)] static extern IntPtr FPDFBookmark_GetAction(IntPtr bookmark);
        [DllImport(Library)] static extern IntPtr FPDFAction_GetDest(IntPtr doc,IntPtr action);
        [DllImport(Library)] static extern int FPDFDest_GetDestPageIndex(IntPtr doc,IntPtr dest);
        [DllImport(Library)] static extern int FPDFPage_GetAnnotCount(IntPtr page);
        [DllImport(Library)] static extern IntPtr FPDFPage_GetAnnot(IntPtr page,int index);
        [DllImport(Library)] static extern int FPDFAnnot_GetSubtype(IntPtr annot);
        [DllImport(Library)] static extern int FPDFAnnot_GetRect(IntPtr annot,out FS_RECTF rect);
        [DllImport(Library)] static extern int FPDFAnnot_GetFlags(IntPtr annot);
        [DllImport(Library)] static extern uint FPDFAnnot_GetInkListCount(IntPtr annot);
        [DllImport(Library)] static extern uint FPDFAnnot_GetInkListPath(IntPtr annot,uint pathIndex,IntPtr buffer,uint length);
        [DllImport(Library)] static extern int FPDFAnnot_GetObjectCount(IntPtr annot);
        [DllImport(Library)] static extern IntPtr FPDFAnnot_GetObject(IntPtr annot,int index);
        [DllImport(Library)] static extern int FPDFPageObj_GetType(IntPtr obj);
        [DllImport(Library)] static extern IntPtr FPDFPage_CreateAnnot(IntPtr page,int subtype);
        [DllImport(Library)] static extern void FPDFPage_CloseAnnot(IntPtr annot);
        [DllImport(Library)] static extern int FPDFAnnot_SetRect(IntPtr annot,ref FS_RECTF rect);
        [DllImport(Library)] static extern int FPDFAnnot_SetColor(IntPtr annot,int type,uint r,uint g,uint b,uint a);
        [DllImport(Library)] static extern int FPDFAnnot_SetBorder(IntPtr annot,float hRadius,float vRadius,float width);
        [DllImport(Library)] static extern int FPDFAnnot_SetFlags(IntPtr annot,int flags);
        [DllImport(Library)] static extern int FPDFAnnot_AddInkStroke(IntPtr annot,[In] FS_POINTF[] points,UIntPtr count);
        [DllImport(Library,CharSet=CharSet.Ansi)] static extern int FPDFAnnot_SetStringValue(IntPtr annot,string key,[In] byte[] utf16leNullTerm);
        [DllImport(Library)] static extern int FPDFAnnot_AppendObject(IntPtr annot,IntPtr pageObj);
        [DllImport(Library)] static extern IntPtr FPDFPageObj_CreateNewPath(float x,float y);
        [DllImport(Library)] static extern int FPDFPath_MoveTo(IntPtr path,float x,float y);
        [DllImport(Library)] static extern int FPDFPath_LineTo(IntPtr path,float x,float y);
        [DllImport(Library)] static extern int FPDFPath_BezierTo(IntPtr path,float x1,float y1,float x2,float y2,float x3,float y3);
        [DllImport(Library)] static extern int FPDFPath_Close(IntPtr path);
        [DllImport(Library)] static extern int FPDFPath_SetDrawMode(IntPtr path,int fillMode,int stroke);
        [DllImport(Library)] static extern int FPDFPageObj_SetFillColor(IntPtr obj,uint r,uint g,uint b,uint a);
        [DllImport(Library)] static extern IntPtr FPDFPageObj_NewImageObj(IntPtr doc);
        [DllImport(Library)] static extern int FPDFImageObj_SetBitmap(IntPtr pages,int count,IntPtr imageObj,IntPtr bitmap);
        [DllImport(Library)] static extern int FPDFImageObj_SetMatrix(IntPtr imageObj,double a,double b,double c,double d,double e,double f);
        [DllImport(Library)] static extern IntPtr FPDFBitmap_Create(int width,int height,int alpha);
        [DllImport(Library)] static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);
        [DllImport(Library)] static extern int FPDFBitmap_GetStride(IntPtr bitmap);
        [DllImport(Library)] static extern void FPDFBitmap_Destroy(IntPtr bitmap);
        [DllImport(Library)] static extern void FPDFPageObj_Destroy(IntPtr obj);
        [DllImport(Library)] static extern int FPDF_SaveAsCopy(IntPtr doc,ref FPDF_FILEWRITE fileWrite,uint flags);
    }
}
