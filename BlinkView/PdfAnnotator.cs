using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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

        // 1) Read PDF outline / bookmarks for the J jump dialog
        public static KeyValuePair<int,string>[] ReadBookmarks(string pdfPath) {
            if(String.IsNullOrEmpty(pdfPath)||!File.Exists(pdfPath))return new KeyValuePair<int,string>[0];
            string password=ArchivePasswords.SessionPassword(pdfPath);
            var list=new List<KeyValuePair<int,string>>();
            try {
                byte[] data=File.ReadAllBytes(pdfPath);
                bool ok;
                PdfTraditional.TryRunNativeExclusive(()=>{
                    var pin=GCHandle.Alloc(data,GCHandleType.Pinned);
                    try {
                        IntPtr doc=FPDF_LoadMemDocument(pin.AddrOfPinnedObject(),data.Length,password);
                        if(doc==IntPtr.Zero)return false;
                        try {
                            int pageCount=FPDF_GetPageCount(doc);
                            CollectBookmarks(doc,IntPtr.Zero,0,pageCount,list);
                        } finally { FPDF_CloseDocument(doc); }
                    } finally { pin.Free(); }
                    return true;
                },out ok);
            } catch(Exception ex) {
                AppLog.Write("PDF bookmarks","Could not read bookmarks",ex);
            }
            return list.ToArray();
        }

        static void CollectBookmarks(IntPtr doc,IntPtr parent,int depth,int pageCount,List<KeyValuePair<int,string>> list) {
            if(depth>=MaxBookmarkDepth||list.Count>=MaxBookmarks)return;
            IntPtr bm=FPDFBookmark_GetFirstChild(doc,parent);
            int guard=0;
            while(bm!=IntPtr.Zero&&list.Count<MaxBookmarks&&guard++<MaxBookmarks) {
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
                CollectBookmarks(doc,bm,depth+1,pageCount,list);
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

        // 2) Extract all text from PDF (with copy-permission & length safety caps)
        public static string ExtractAllText(string pdfPath,out int totalPages,out int extractedPages,out bool truncated) {
            totalPages=0;extractedPages=0;truncated=false;
            if(String.IsNullOrEmpty(pdfPath)||!File.Exists(pdfPath))
                throw new FileNotFoundException("PDF not found.",pdfPath);
            string password=ArchivePasswords.SessionPassword(pdfPath);
            byte[] data=File.ReadAllBytes(pdfPath);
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
            if(String.IsNullOrEmpty(sourcePdfPath)||!File.Exists(sourcePdfPath))
                throw new FileNotFoundException("PDF not found.",sourcePdfPath);
            if(String.IsNullOrEmpty(targetPath))throw new ArgumentException("Target path is required.","targetPath");

            string password=ArchivePasswords.SessionPassword(sourcePdfPath);
            byte[] sourceBytes=File.ReadAllBytes(sourcePdfPath);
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
            CommitTempFile(tempPath,targetPath,false);
        }

        // 5) Save unlocked (unencrypted) copy of an already-unlocked encrypted PDF
        public static void SaveUnlockedCopy(string sourcePdfPath,string targetPath) {
            if(String.IsNullOrEmpty(sourcePdfPath)||!File.Exists(sourcePdfPath))
                throw new FileNotFoundException("PDF not found.",sourcePdfPath);
            if(String.IsNullOrEmpty(targetPath))throw new ArgumentException("Target path is required.","targetPath");

            string password=ArchivePasswords.SessionPassword(sourcePdfPath);
            byte[] sourceBytes=File.ReadAllBytes(sourcePdfPath);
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
            CommitTempFile(tempPath,targetPath,false);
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
            if(String.IsNullOrEmpty(sourcePdfPath)||!File.Exists(sourcePdfPath))
                throw new FileNotFoundException("PDF not found.",sourcePdfPath);
            if(String.IsNullOrEmpty(targetPath))
                throw new ArgumentException("Target path is required.","targetPath");
            if(pages==null||pages.Count==0)
                throw new InvalidOperationException("No annotations to save.");
            bool hasAny=false;
            int maxPageIndex=0;
            foreach(var kv in pages) {
                if(kv.Value!=null&&!kv.Value.IsEmpty) {
                    hasAny=true;
                    if(kv.Key>maxPageIndex)maxPageIndex=kv.Key;
                }
            }
            if(!hasAny)throw new InvalidOperationException("No annotations to save.");

            bool encrypted,readOnly;
            IsProtectedOrReadOnly(sourcePdfPath,out encrypted,out readOnly);
            if(overwriteOriginal&&(encrypted||readOnly))
                throw new InvalidOperationException("Protected or read-only PDF cannot be overwritten directly.");

            string password=ArchivePasswords.SessionPassword(sourcePdfPath);
            string tempPath=MakeTempPath(targetPath);

            byte[] sourceBytes=File.ReadAllBytes(sourcePdfPath);
            try {
                bool ran;
                if(!PdfTraditional.TryRunNativeExclusive(()=>{
                    var pin=GCHandle.Alloc(sourceBytes,GCHandleType.Pinned);
                    try {
                        IntPtr doc=FPDF_LoadMemDocument(pin.AddrOfPinnedObject(),sourceBytes.Length,password);
                        if(doc==IntPtr.Zero)throw new IOException("Could not open source PDF for annotation.");
                        try {
                            int pageCount=FPDF_GetPageCount(doc);
                            foreach(var kv in pages) {
                                if(kv.Value==null||kv.Value.IsEmpty)continue;
                                int pageIdx=kv.Key;
                                if(pageIdx<0||pageIdx>=pageCount)throw new ArgumentOutOfRangeException("pages");
                                IntPtr page=FPDF_LoadPage(doc,pageIdx);
                                if(page==IntPtr.Zero)throw new IOException("Could not load target PDF page.");
                                try {
                                    double pageW=FPDF_GetPageWidthF(page);
                                    double pageH=FPDF_GetPageHeightF(page);
                                    if(pageW<1||pageH<1)throw new IOException("Invalid PDF page dimensions.");
                                    var pa=kv.Value;
                                    for(int i=0;i<pa.Redacts.Count;i++)AppendRedactAnnotation(page,pa.Redacts[i]);
                                    for(int i=0;i<pa.Strokes.Count;i++)AppendInkAnnotation(page,pa.Strokes[i]);
                                    for(int i=0;i<pa.Images.Count;i++)AppendImageStampAnnotation(doc,page,pa.Images[i]);
                                    for(int i=0;i<pa.Notes.Count;i++)AppendTextStampAnnotation(page,pageW,pageH,pa.Notes[i]);
                                } finally { FPDF_ClosePage(page); }
                            }
                            SaveDocToFile(doc,tempPath);
                        } finally { FPDF_CloseDocument(doc); }
                    } finally { pin.Free(); }

                    VerifySavedPdf(tempPath,maxPageIndex+1);
                    return true;
                },out ran))throw new InvalidOperationException("PDFium renderer is not available.");
            } catch {
                TryDelete(tempPath);
                throw;
            }

            CommitTempFile(tempPath,targetPath,overwriteOriginal);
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

        static void VerifySavedPdf(string tempPath,int minPageCount) {
            byte[] written=File.ReadAllBytes(tempPath);
            if(written.Length<64) {
                TryDelete(tempPath);
                throw new IOException("Saved PDF is unexpectedly empty.");
            }
            var vpin=GCHandle.Alloc(written,GCHandleType.Pinned);
            try {
                IntPtr vdoc=FPDF_LoadMemDocument(vpin.AddrOfPinnedObject(),written.Length,null);
                if(vdoc==IntPtr.Zero) {
                    TryDelete(tempPath);
                    throw new IOException("Saved PDF failed verification.");
                }
                try {
                    if(FPDF_GetPageCount(vdoc)<minPageCount) {
                        TryDelete(tempPath);
                        throw new IOException("Saved PDF page count mismatch.");
                    }
                } finally { FPDF_CloseDocument(vdoc); }
            } finally { vpin.Free(); }
        }

        static void CommitTempFile(string tempPath,string targetPath,bool overwriteOriginal) {
            try {
                if(overwriteOriginal||File.Exists(targetPath)) {
                    PdfTraditional.ReleaseNativeDocumentAndWait();
                    PdfSource.ReleaseOpenDocument(targetPath);
                    if(File.Exists(targetPath))File.Replace(tempPath,targetPath,null,true);
                    else File.Move(tempPath,targetPath);
                    PdfTraditional.ReleaseNativeDocument();
                } else {
                    File.Move(tempPath,targetPath);
                }
            } catch {
                TryDelete(tempPath);
                throw;
            }
        }

        static void AppendRedactAnnotation(IntPtr page,PdfRedactRect r) {
            if(r==null||r.NormW<=0.001||r.NormH<=0.001)return;
            double x1,y1,x2,y2,x3,y3,x4,y4;
            NormToPdf(page,r.NormX,r.NormY,out x1,out y1);
            NormToPdf(page,r.NormX+r.NormW,r.NormY,out x2,out y2);
            NormToPdf(page,r.NormX+r.NormW,r.NormY+r.NormH,out x3,out y3);
            NormToPdf(page,r.NormX,r.NormY+r.NormH,out x4,out y4);

            IntPtr pathObj=FPDFPageObj_CreateNewPath((float)x1,(float)y1);
            if(pathObj==IntPtr.Zero)return;
            FPDFPath_LineTo(pathObj,(float)x2,(float)y2);
            FPDFPath_LineTo(pathObj,(float)x3,(float)y3);
            FPDFPath_LineTo(pathObj,(float)x4,(float)y4);
            FPDFPath_Close(pathObj);
            FPDFPageObj_SetFillColor(pathObj,r.Color.R,r.Color.G,r.Color.B,255);
            FPDFPath_SetDrawMode(pathObj,FillModeWinding,0);

            float minX=(float)Math.Min(Math.Min(x1,x2),Math.Min(x3,x4));
            float maxX=(float)Math.Max(Math.Max(x1,x2),Math.Max(x3,x4));
            float minY=(float)Math.Min(Math.Min(y1,y2),Math.Min(y3,y4));
            float maxY=(float)Math.Max(Math.Max(y1,y2),Math.Max(y3,y4));

            IntPtr stamp=FPDFPage_CreateAnnot(page,AnnotStamp);
            if(stamp==IntPtr.Zero) { FPDFPageObj_Destroy(pathObj); return; }
            try {
                var rect=new FS_RECTF {Left=minX,Bottom=minY,Right=maxX,Top=maxY};
                FPDFAnnot_SetRect(stamp,ref rect);
                if(FPDFAnnot_AppendObject(stamp,pathObj)==0) {
                    FPDFPageObj_Destroy(pathObj);
                    return;
                }
                FPDFAnnot_SetFlags(stamp,AnnotFlagPrint);
            } finally { FPDFPage_CloseAnnot(stamp); }
        }

        static void AppendImageStampAnnotation(IntPtr doc,IntPtr page,PdfImageStamp imgStamp) {
            if(imgStamp==null||imgStamp.Image==null||imgStamp.NormW<=0.001||imgStamp.NormH<=0.001)return;
            BitmapSource src=imgStamp.Image;
            if(src.Format!=PixelFormats.Bgra32) {
                var converted=new FormatConvertedBitmap(src,PixelFormats.Bgra32,null,0);
                converted.Freeze();
                src=converted;
            }
            int w=src.PixelWidth,h=src.PixelHeight;
            if(w<1||h<1||w>4096||h>4096)return;

            IntPtr bmp=FPDFBitmap_Create(w,h,1); // BGRA with alpha
            if(bmp==IntPtr.Zero)return;
            try {
                IntPtr dstBuf=FPDFBitmap_GetBuffer(bmp);
                int dstStride=FPDFBitmap_GetStride(bmp);
                int srcStride=w*4;
                byte[] pixels=new byte[srcStride*h];
                src.CopyPixels(pixels,srcStride,0);
                if(dstStride==srcStride) {
                    Marshal.Copy(pixels,0,dstBuf,pixels.Length);
                } else {
                    for(int y=0;y<h;y++)
                        Marshal.Copy(pixels,y*srcStride,new IntPtr(dstBuf.ToInt64()+(long)y*dstStride),srcStride);
                }

                IntPtr imgObj=FPDFPageObj_NewImageObj(doc);
                if(imgObj==IntPtr.Zero)return;
                if(FPDFImageObj_SetBitmap(IntPtr.Zero,0,imgObj,bmp)==0) {
                    FPDFPageObj_Destroy(imgObj);
                    return;
                }

                double blX,blY,brX,brY,tlX,tlY;
                NormToPdf(page,imgStamp.NormX,imgStamp.NormY+imgStamp.NormH,out blX,out blY);
                NormToPdf(page,imgStamp.NormX+imgStamp.NormW,imgStamp.NormY+imgStamp.NormH,out brX,out brY);
                NormToPdf(page,imgStamp.NormX,imgStamp.NormY,out tlX,out tlY);

                double a=brX-blX,b=brY-blY;
                double c=tlX-blX,d=tlY-blY;
                FPDFImageObj_SetMatrix(imgObj,a,b,c,d,blX,blY);

                float minX=(float)Math.Min(Math.Min(blX,brX),Math.Min(tlX,tlX+a));
                float maxX=(float)Math.Max(Math.Max(blX,brX),Math.Max(tlX,tlX+a));
                float minY=(float)Math.Min(Math.Min(blY,brY),Math.Min(tlY,tlY+b));
                float maxY=(float)Math.Max(Math.Max(blY,brY),Math.Max(tlY,tlY+b));

                IntPtr stamp=FPDFPage_CreateAnnot(page,AnnotStamp);
                if(stamp==IntPtr.Zero) { FPDFPageObj_Destroy(imgObj); return; }
                try {
                    var rect=new FS_RECTF {Left=minX,Bottom=minY,Right=maxX,Top=maxY};
                    FPDFAnnot_SetRect(stamp,ref rect);
                    if(FPDFAnnot_AppendObject(stamp,imgObj)==0) {
                        FPDFPageObj_Destroy(imgObj);
                        return;
                    }
                    FPDFAnnot_SetFlags(stamp,AnnotFlagPrint);
                } finally { FPDFPage_CloseAnnot(stamp); }
            } finally { FPDFBitmap_Destroy(bmp); }
        }

        static void AppendInkAnnotation(IntPtr page,PdfInkStroke stroke) {
            if(stroke==null||stroke.Points==null||stroke.Points.Count==0)return;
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
            IntPtr annot=FPDFPage_CreateAnnot(page,AnnotInk);
            if(annot==IntPtr.Zero)return;
            try {
                float pad=(float)Math.Max(2.0,stroke.WidthPt+2.0);
                var rect=new FS_RECTF {Left=minX-pad,Bottom=minY-pad,Right=maxX+pad,Top=maxY+pad};
                byte alpha=stroke.Highlighter?(byte)96:stroke.Color.A;
                FPDFAnnot_AddInkStroke(annot,pts,(UIntPtr)pts.Length);
                FPDFAnnot_SetColor(annot,0,stroke.Color.R,stroke.Color.G,stroke.Color.B,alpha);
                FPDFAnnot_SetBorder(annot,0,0,(float)Math.Max(0.5,stroke.WidthPt));
                FPDFAnnot_SetRect(annot,ref rect);
                FPDFAnnot_SetFlags(annot,AnnotFlagPrint);
            } finally { FPDFPage_CloseAnnot(annot); }
        }

        static void AppendTextStampAnnotation(IntPtr page,double pageW,double pageH,PdfTextNote note) {
            if(note==null||String.IsNullOrWhiteSpace(note.Text))return;
            double fontSize=Math.Max(6.0,Math.Min(144.0,note.FontSizePt));
            var typeface=new Typeface(new FontFamily("Microsoft JhengHei"),FontStyles.Normal,
                note.Bold?FontWeights.Bold:FontWeights.Normal,FontStretches.Normal);
            var ft=new FormattedText(note.Text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
                typeface,fontSize,Brushes.Black,1.0);
            Geometry geo=ft.BuildGeometry(new Point(0,0));
            PathGeometry pg=PathGeometry.CreateFromGeometry(geo);
            if(pg==null||pg.Figures.Count==0)return;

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

            foreach(PathFigure fig in pg.Figures) {
                float sx,sy;
                mapPt(fig.StartPoint,out sx,out sy);
                if(pathObj==IntPtr.Zero)pathObj=FPDFPageObj_CreateNewPath(sx,sy);
                else FPDFPath_MoveTo(pathObj,sx,sy);

                Point cur=fig.StartPoint;
                foreach(PathSegment seg in fig.Segments) {
                    var ls=seg as LineSegment;
                    if(ls!=null) {
                        float x,y;mapPt(ls.Point,out x,out y);
                        FPDFPath_LineTo(pathObj,x,y);cur=ls.Point;continue;
                    }
                    var pls=seg as PolyLineSegment;
                    if(pls!=null) {
                        foreach(Point pt in pls.Points) {
                            float x,y;mapPt(pt,out x,out y);
                            FPDFPath_LineTo(pathObj,x,y);cur=pt;
                        }
                        continue;
                    }
                    var bs=seg as BezierSegment;
                    if(bs!=null) {
                        float x1,y1,x2,y2,x3,y3;
                        mapPt(bs.Point1,out x1,out y1);mapPt(bs.Point2,out x2,out y2);mapPt(bs.Point3,out x3,out y3);
                        FPDFPath_BezierTo(pathObj,x1,y1,x2,y2,x3,y3);cur=bs.Point3;continue;
                    }
                    var pbs=seg as PolyBezierSegment;
                    if(pbs!=null) {
                        for(int i=0;i+2<pbs.Points.Count;i+=3) {
                            float x1,y1,x2,y2,x3,y3;
                            mapPt(pbs.Points[i],out x1,out y1);
                            mapPt(pbs.Points[i+1],out x2,out y2);
                            mapPt(pbs.Points[i+2],out x3,out y3);
                            FPDFPath_BezierTo(pathObj,x1,y1,x2,y2,x3,y3);cur=pbs.Points[i+2];
                        }
                        continue;
                    }
                    var qs=seg as QuadraticBezierSegment;
                    if(qs!=null) {
                        Point c1=new Point(cur.X+2.0/3.0*(qs.Point1.X-cur.X),cur.Y+2.0/3.0*(qs.Point1.Y-cur.Y));
                        Point c2=new Point(qs.Point2.X+2.0/3.0*(qs.Point1.X-qs.Point2.X),qs.Point2.Y+2.0/3.0*(qs.Point1.Y-qs.Point2.Y));
                        float x1,y1,x2,y2,x3,y3;
                        mapPt(c1,out x1,out y1);mapPt(c2,out x2,out y2);mapPt(qs.Point2,out x3,out y3);
                        FPDFPath_BezierTo(pathObj,x1,y1,x2,y2,x3,y3);cur=qs.Point2;continue;
                    }
                    var pqs=seg as PolyQuadraticBezierSegment;
                    if(pqs!=null) {
                        for(int i=0;i+1<pqs.Points.Count;i+=2) {
                            Point q1=pqs.Points[i],q2=pqs.Points[i+1];
                            Point c1=new Point(cur.X+2.0/3.0*(q1.X-cur.X),cur.Y+2.0/3.0*(q1.Y-cur.Y));
                            Point c2=new Point(q2.X+2.0/3.0*(q1.X-q2.X),q2.Y+2.0/3.0*(q1.Y-q2.Y));
                            float x1,y1,x2,y2,x3,y3;
                            mapPt(c1,out x1,out y1);mapPt(c2,out x2,out y2);mapPt(q2,out x3,out y3);
                            FPDFPath_BezierTo(pathObj,x1,y1,x2,y2,x3,y3);cur=q2;
                        }
                    }
                }
                if(fig.IsClosed)FPDFPath_Close(pathObj);
            }
            if(pathObj==IntPtr.Zero)return;

            FPDFPageObj_SetFillColor(pathObj,note.Color.R,note.Color.G,note.Color.B,note.Color.A);
            FPDFPath_SetDrawMode(pathObj,pg.FillRule==FillRule.Nonzero?FillModeWinding:FillModeAlternate,0);

            IntPtr stamp=FPDFPage_CreateAnnot(page,AnnotStamp);
            if(stamp==IntPtr.Zero) { FPDFPageObj_Destroy(pathObj); return; }
            try {
                float pad=note.WhiteBackdrop?4.0f:2.0f;
                var rect=new FS_RECTF {Left=minX-pad,Bottom=minY-pad,Right=maxX+pad,Top=maxY+pad};
                FPDFAnnot_SetRect(stamp,ref rect);
                if(note.WhiteBackdrop) {
                    IntPtr bg=FPDFPageObj_CreateNewPath(rect.Left,rect.Bottom);
                    if(bg!=IntPtr.Zero) {
                        FPDFPath_LineTo(bg,rect.Right,rect.Bottom);
                        FPDFPath_LineTo(bg,rect.Right,rect.Top);
                        FPDFPath_LineTo(bg,rect.Left,rect.Top);
                        FPDFPath_Close(bg);
                        FPDFPageObj_SetFillColor(bg,255,255,255,235);
                        FPDFPath_SetDrawMode(bg,FillModeWinding,0);
                        if(FPDFAnnot_AppendObject(stamp,bg)==0)FPDFPageObj_Destroy(bg);
                    }
                }
                if(FPDFAnnot_AppendObject(stamp,pathObj)==0) {
                    FPDFPageObj_Destroy(pathObj);
                    return;
                }
                FPDFAnnot_SetFlags(stamp,AnnotFlagPrint);
                byte[] utf16=Encoding.Unicode.GetBytes(note.Text+"\0");
                FPDFAnnot_SetStringValue(stamp,"Contents",utf16);
            } finally { FPDFPage_CloseAnnot(stamp); }
        }

        static void NormToPdf(IntPtr page,double nx,double ny,out double px,out double py) {
            int dx=(int)Math.Round(nx*DeviceUnits);
            int dy=(int)Math.Round(ny*DeviceUnits);
            if(FPDF_DeviceToPage(page,0,0,DeviceUnits,DeviceUnits,0,dx,dy,out px,out py)==0) {
                double w=FPDF_GetPageWidthF(page),h=FPDF_GetPageHeightF(page);
                px=nx*w;py=(1.0-ny)*h;
            }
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
