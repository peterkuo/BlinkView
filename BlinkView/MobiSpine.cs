using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Xml;

namespace BlinkView {
    // Optional Kindle RESC metadata. Only use a linear, one-to-one match
    // against the independently parsed image order. Never invent pages here.
    internal sealed class MobiSpine {
        internal bool? Direction;
        internal bool TrailingPad;
        internal readonly List<byte> Sides=new List<byte>();

        internal static MobiSpine Read(Stream file,MobiReader doc,List<int> order,CancellationToken token) {
            var used=new HashSet<int>(order);
            using(var r=new BinaryReader(file,Encoding.UTF8,true)) {
                for(int i=doc.ImageCount;i>0;--i) {
                    token.ThrowIfCancellationRequested();
                    long size=doc.Size(i);
                    // Ignore oversized optional metadata, keep normal paging.
                    if(size<16||size>2*1024*1024||used.Contains(i)||i==doc.Cover)continue;
                    file.Position=doc.Offset(i);
                    if(r.ReadUInt32()!=0x43534552)continue; // RESC
                    string data=Encoding.UTF8.GetString(r.ReadBytes((int)size-4));
                    return Parse(data,order.Count,token);
                }
            }
            return null;
        }

        internal static MobiSpine Parse(string data,int count,CancellationToken token) {
            int start=data.IndexOf("<spine",StringComparison.Ordinal);
            int end=data.IndexOf("</spine>",StringComparison.Ordinal);
            if(start<0||end<start)return null;
            var result=new MobiSpine();
            var settings=new XmlReaderSettings { XmlResolver=null,DtdProcessing=DtdProcessing.Prohibit };
            bool toc=false;
            int index=0;
            try {
                using(var reader=XmlReader.Create(new StringReader(data.Substring(start,end+8-start)),settings)) {
                    while(reader.Read()) {
                        token.ThrowIfCancellationRequested();
                        if(reader.NodeType!=XmlNodeType.Element)continue;
                        if(reader.Depth==0&&reader.Name=="spine") {
                            string direction=reader.GetAttribute("page-progression-direction");
                            if(direction=="rtl" || direction=="ltr")result.Direction=direction=="rtl";
                            continue;
                        }
                        int skel;
                        if(reader.Depth!=1||reader.Name!="itemref"||result.TrailingPad||
                            !Int32.TryParse(reader.GetAttribute("skelid"),out skel)||skel!=index++)return null;
                        string id=reader.GetAttribute("idref");
                        if(reader.GetAttribute("linear")=="no") {
                            if(id!="toc")return null;
                            toc=true;
                            continue;
                        }
                        result.TrailingPad=toc&&id=="p-white";
                        toc=false;
                        string props=" "+reader.GetAttribute("properties")+" ";
                        result.Sides.Add((byte)(props.Contains(" page-spread-left ")?1:
                            props.Contains(" page-spread-right ")?2:props.Contains(" rendition:page-spread-center ")?3:0));
                        if(result.Sides.Count>count)return null;
                    }
                }
            } catch(XmlException) {return null;}
            return result.Sides.Count==count?result:null;
        }
    }
}
