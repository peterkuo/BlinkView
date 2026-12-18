using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace BlinkView {
    // Only the caller can resolve a RAW to one unambiguous sidecar. This class
    // never searches for a photo or writes an embedded metadata block.
    internal static class PhotoRatingXmp {
        const string Rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        const string Xmp="http://ns.adobe.com/xap/1.0/";
        const string Empty="<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n"+
            " <rdf:RDF xmlns:rdf=\""+Rdf+"\">\n"+
            "  <rdf:Description rdf:about=\"\"/>\n </rdf:RDF>\n</x:xmpmeta>\n";
        const int MaxBytes=8*1024*1024;
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);

        static void Require(bool valid) {
            if(!valid)throw new InvalidDataException();
        }

        // XMP Basic defines -1 as rejected, absence as 0 and allows real
        // numbers. Never round a fractional rating or erase a rejection.
        static int Stars(string value) {
            string s=value.Trim();
            Require(s.Length>0&&s.Length<=64);
            int point=s.IndexOf('.');
            if(point>=0) {
                Require(point+1<s.Length);
                for(int i=point+1;i<s.Length;i++)Require(s[i]=='0');
                s=s.Substring(0,point);
            }
            int result;
            Require(Int32.TryParse(s,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out result)
                &&result>=-1&&result<=5);
            return result;
        }

        // Let the namespace-aware reader locate the edit. Splice only this
        // span so camera settings, entities, padding and line endings survive
        // byte for byte. Reject forms we cannot edit without losing data.
        sealed class Packet {
            public string Text;
            public int Rating;
            public bool ReadOnly;
            int start=-1,length;
            string prefix,suffix;

            int Position(XmlReader reader) {
                var line=(IXmlLineInfo)reader;
                int pos=0;
                for(int i=1;i<line.LineNumber;i++) {
                    while(pos<Text.Length&&Text[pos]!='\r'&&Text[pos]!='\n')pos++;
                    Require(pos<Text.Length);
                    if(Text[pos++]=='\r'&&pos<Text.Length&&Text[pos]=='\n')pos++;
                }
                pos+=line.LinePosition-1;
                Require(pos>=0&&pos<Text.Length);
                return pos;
            }

            int AfterName(XmlReader reader) {
                int pos=Position(reader);
                Require(String.CompareOrdinal(Text,pos,reader.Name,0,reader.Name.Length)==0);
                return pos+reader.Name.Length;
            }

            void Description(XmlReader reader) {
                Require(String.IsNullOrEmpty(reader.GetAttribute("about",Rdf))&&
                    reader.GetAttribute("ID",Rdf)==null&&reader.GetAttribute("nodeID",Rdf)==null);
                if(start>=0)return;
                start=AfterName(reader);
                string ns=reader.LookupNamespace("xmp");
                Require(ns==null||ns==Xmp);
                prefix=(ns==null?" xmlns:xmp=\""+Xmp+"\"":"")+" xmp:Rating=\"";
                suffix="\"";
            }

            void Property(XmlReader reader,bool attribute) {
                Require(start>=0&&length==0);
                char terminator;
                if(attribute) {
                    terminator=reader.QuoteChar;
                    int quote=Text.IndexOf(terminator,AfterName(reader));
                    Require(quote>=0);
                    start=quote+1;
                } else {
                    while(reader.MoveToNextAttribute())
                        Require(reader.NamespaceURI=="http://www.w3.org/2000/xmlns/");
                    reader.MoveToElement();
                    Require(!reader.IsEmptyElement&&reader.Read()&&reader.NodeType==XmlNodeType.Text);
                    terminator='<';
                    start=Position(reader);
                }
                Rating=Stars(reader.Value);
                length=Text.IndexOf(terminator,start)-start;
                Require(length>0);
                prefix=suffix="";
                if(!attribute)Require(reader.Read()&&reader.NodeType==XmlNodeType.EndElement);
            }

            public void Inspect() {
                var options=new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,
                    XmlResolver=null,MaxCharactersInDocument=MaxBytes };
                int rdfDepth=0;
                bool rdf=false,header=false,trailer=false;
                using(var r=XmlReader.Create(new StringReader(Text),options)) {
                    while(r.Read()) {
                        Require(r.Depth<=128);
                        if(r.NodeType==XmlNodeType.XmlDeclaration) {
                            string encoding=r.GetAttribute("encoding");
                            Require(encoding==null||String.Equals(encoding,"utf-8",StringComparison.OrdinalIgnoreCase));
                        }
                        if(r.NodeType==XmlNodeType.ProcessingInstruction&&r.Name=="xpacket") {
                            string v=r.Value.Trim();
                            Require(r.Depth==0&&!trailer);
                            if(!rdf) {
                                Require(!header&&v.StartsWith("begin=",StringComparison.Ordinal));
                                header=true;
                            } else {
                                ReadOnly=v=="end=\"r\""||v=="end='r'";
                                Require(header&&(ReadOnly||v=="end=\"w\""||v=="end='w'"));
                                trailer=true;
                            }
                        }
                        if(r.NodeType==XmlNodeType.Text||r.NodeType==XmlNodeType.CDATA)
                            Require(r.Depth>rdfDepth+2);
                        if(r.NodeType!=XmlNodeType.Element)continue;
                        // A bare Rating or a misbound xmp:Rating is ambiguous.
                        // Other schemas (e.g. MicrosoftPhoto) are independent.
                        Require(r.GetAttribute("Rating")==null);
                        if(r.Name=="Rating")Require(r.NamespaceURI.Length!=0);
                        if(r.Name=="xmp:Rating"||r.GetAttribute("xmp:Rating")!=null)
                            Require(r.LookupNamespace("xmp")==Xmp);
                        bool description=false;
                        if(r.Depth==0&&r.NamespaceURI=="adobe:ns:meta/"&&r.LocalName=="xmpmeta")
                            rdfDepth=1;
                        else if(r.Depth==rdfDepth) {
                            Require(!rdf&&r.NamespaceURI==Rdf&&r.LocalName=="RDF");
                            rdf=true;
                        } else if(r.Depth==rdfDepth+1) {
                            Require(rdf&&r.NamespaceURI==Rdf&&r.LocalName=="Description");
                            description=true;
                            Description(r);
                        } else Require(!(r.NamespaceURI==Rdf&&r.LocalName=="RDF"));
                        if(r.MoveToAttribute("Rating",Xmp)) {
                            Require(description);
                            Property(r,true);
                            r.MoveToElement();
                        }
                        if(r.NamespaceURI==Xmp&&r.LocalName=="Rating") {
                            Require(r.Depth==rdfDepth+2);
                            Property(r,false);
                        }
                    }
                }
                Require(rdf&&start>=0&&header==trailer);
            }

            public byte[] Edit(int stars,bool bom) {
                Require(!ReadOnly&&Rating>=0);
                string value=prefix+stars.ToString(CultureInfo.InvariantCulture)+suffix;
                string edited=Text.Remove(start,length).Insert(start,value);
                var check=new Packet {Text=edited};
                check.Inspect();
                Require(check.Rating==stars&&check.length>0);
                byte[] result=Utf8.GetBytes(bom?"\uFEFF"+edited:edited);
                Require(result.Length<=MaxBytes);
                return result;
            }
        }

        static string FullPath(string sidecar) {
            string path=Path.GetFullPath(sidecar);
            Require(path.EndsWith(".xmp",StringComparison.OrdinalIgnoreCase)&&
                path[1]==':'&&path.IndexOf(':',2)<0&&Path.GetFileName(path).Length>4);
            var drive=new DriveInfo(path.Substring(0,3)).DriveType;
            Require(drive==DriveType.Fixed||drive==DriveType.Removable);
            for(string dir=Path.GetDirectoryName(path);dir!=null;dir=Path.GetDirectoryName(dir))
                Require((File.GetAttributes(dir)&FileAttributes.ReparsePoint)==0);
            return path;
        }

        static FileStream Open(string path,bool writing) {
            FileAttributes attrs;
            try { attrs=File.GetAttributes(path); }
            catch(FileNotFoundException) { return null; }
            Require((attrs&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Offline))==0);
            if(writing&&(attrs&FileAttributes.ReadOnly)!=0)throw new UnauthorizedAccessException();
            return File.Open(path,FileMode.Open,FileAccess.Read,
                writing?FileShare.Read|FileShare.Delete:FileShare.Read);
        }

        static Packet Load(FileStream input,out string identity,out FileStamp stamp,out bool bom) {
            identity=String.Empty;
            stamp=null;
            bom=false;
            var packet=new Packet {Text=Empty};
            if(input!=null) {
                stamp=FileStamp.FromHandle(input.SafeFileHandle);
                Require(stamp!=null&&stamp.Length>0&&stamp.Length<=MaxBytes);
                byte[] bytes;
                using(var reader=new BinaryReader(input,Utf8,true))bytes=reader.ReadBytes((int)stamp.Length);
                Require(bytes.Length==stamp.Length);
                using(var hash=SHA256.Create())
                    identity=stamp.SessionIdentity()+":"+Convert.ToBase64String(hash.ComputeHash(bytes));
                bom=bytes.Length>=3&&bytes[0]==0xef&&bytes[1]==0xbb&&bytes[2]==0xbf;
                int offset=bom?3:0;
                packet.Text=Utf8.GetString(bytes,offset,bytes.Length-offset);
            }
            packet.Inspect();
            return packet;
        }

        internal static int Read(string sidecar) {
            string unused;
            return ReadChecked(sidecar,out unused);
        }

        // Carry this identity across the confirmation dialog. Empty denotes
        // absence, so a sidecar that appeared meanwhile cannot be replaced.
        internal static int ReadChecked(string sidecar,out string identity) {
            FileStamp stamp;
            bool bom;
            using(var input=Open(FullPath(sidecar),false))
                return Load(input,out identity,out stamp,out bom).Rating;
        }

        internal static void Write(string sidecar,int rating) {
            string identity;
            ReadChecked(sidecar,out identity);
            WriteChecked(sidecar,rating,identity);
        }

        internal static void WriteChecked(string sidecar,int rating,string identity) {
            if(rating<0||rating>5)throw new ArgumentOutOfRangeException("rating");
            string path=FullPath(sidecar);
            using(var input=Open(path,true)) {
                FileStamp original;
                bool bom;
                string current;
                Packet packet=Load(input,out current,out original,out bom);
                if(identity!=current)throw new IOException();
                if(packet.Rating==rating)return;
                CheckedPacket.Publish(path,packet.Edit(rating,bom),original,".xmp.bak",System.Threading.CancellationToken.None);
            }
        }

    }

    // Small, user-owned data files only. The caller holds the prior file
    // against in-place edits. Retain and verify the target actually replaced.
    internal static class CheckedPacket {
        internal static void Publish(string path,byte[] data,FileStamp original,string suffix,System.Threading.CancellationToken token) {
            token.ThrowIfCancellationRequested();
            string stem=Path.Combine(Path.GetDirectoryName(path),".blinkview-"+Guid.NewGuid().ToString("N"));
            string temp=stem+".tmp",backup=stem+suffix;
            bool staged=false;
            try {
                using(var stream=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    staged=true;
                    stream.Write(data,0,data.Length);
                    stream.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                if(original==null) {
                    File.Move(temp,path);
                    staged=false;
                    return;
                }
                // The original handle blocks in-place writes. A rename can
                // still race ReplaceFile. Keep its actual victim until we have
                // verified its file ID. A rename changes the NTFS change time.
                FileStamp draft=FileStamp.ReadPhysical(temp);
                if(draft==null)throw new IOException();
                if(!FileStamp.Same(original,FileStamp.ReadPhysical(path)))throw new IOException();
                try { File.Replace(temp,path,backup); }
                catch(IOException) {
                    if(!File.Exists(path)&&original.SameFile(FileStamp.ReadPhysical(backup)))
                        File.Move(backup,path);
                    throw;
                }
                staged=false;
                VerifyReplacement(path,backup,original,draft);
            } finally {
                if(staged)File.Delete(temp);
            }
        }

        static void VerifyReplacement(string path,string backup,FileStamp original,FileStamp draft) {
            if(original.SameFile(FileStamp.ReadPhysical(backup))) {
                File.Delete(backup);
                return;
            }
            // An external editor won the rename between our check and the
            // replace. Restore its version only if our draft is still current.
            // Keep any further competing version for manual recovery.
            if(draft.SameFile(FileStamp.ReadPhysical(path))) {
                string undo=backup+".undo";
                File.Replace(backup,path,undo);
                if(draft.SameFile(FileStamp.ReadPhysical(undo)))File.Delete(undo);
            }
            throw new IOException();
        }
    }
}
