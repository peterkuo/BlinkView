using System;
using System.IO;

namespace BlinkView {
    static class JpegDirectionWriter {
        const int DirectionTag=274;
        const int MaxSegmentData=65533;
        static readonly byte[] ExifId={69,120,105,102,0,0};
        static readonly int[] Clockwise={0,6,7,8,5,2,3,4,1};
        const string TemporaryPrefix=".blinkview-orientation-";

        public static int RotationBetween(int from,int to) {
            if(from<1||from>8||to<1||to>8)return 0;
            for(int angle=0;angle<360;angle+=90) {
                if(from==to)return angle;
                from=Clockwise[from];
            }
            return 0;
        }

        public static int RotatedOrientation(int orientation,int quarterTurns) {
            if(orientation<1||orientation>8)orientation=1;
            for(int i=0;i<(quarterTurns%4+4)%4;i++)orientation=Clockwise[orientation];
            return orientation;
        }

        public static bool IsTemporary(string path) {
            string name=Path.GetFileName(path);
            Guid id;
            return name.Length==TemporaryPrefix.Length+36&&
                name.StartsWith(TemporaryPrefix,StringComparison.OrdinalIgnoreCase)&&
                name.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase)&&
                Guid.TryParseExact(name.Substring(TemporaryPrefix.Length,32),"N",out id);
        }

        public static long Save(string path,int quarterTurns) {
            return ImageDirectionWriter.SaveAtomic(path,null,(source,output)=>Rewrite(source,output,quarterTurns));
        }

        internal static void Rewrite(Stream source,Stream output,int quarterTurns) {
            if(ReadByte(source)!=255||ReadByte(source)!=216)throw new InvalidDataException("無效的 JPEG 檔頭。");
            output.WriteByte(255);
            output.WriteByte(216);
            bool updated=false;
            while(true) {
                if(ReadByte(source)!=255)throw new InvalidDataException("無效的 JPEG 標記。");
                int padding=0;
                int marker;
                while((marker=ReadByte(source))==255)padding++;
                if(marker==0||marker==216||marker==217)throw new InvalidDataException("JPEG 缺少有效的掃描區段。");
                if(marker==1||(marker>=208&&marker<=215)) {
                    WriteMarker(output,marker,padding);
                    continue;
                }
                int size=(ReadByte(source)<<8)|ReadByte(source);
                if(size<2)throw new InvalidDataException("無效的 JPEG 區段長度。");
                var data=new byte[size-2];
                int offset=0;
                while(offset<data.Length) {
                    int count=source.Read(data,offset,data.Length-offset);
                    if(count==0)throw new EndOfStreamException("JPEG 區段不完整。");
                    offset+=count;
                }
                if(marker==225&&IsExif(data)) {
                    if(updated)throw new InvalidDataException("JPEG 含多個 EXIF 區段，無法確定方向。");
                    data=UpdateExif(data,quarterTurns);
                    updated=true;
                }
                if(marker==218&&!updated)WriteSegment(output,225,0,UpdateExif(NewExif(),quarterTurns));
                WriteSegment(output,marker,padding,data);
                if(marker==218) {
                    source.CopyTo(output);
                    return;
                }
            }
        }

        static bool IsExif(byte[] data) {
            if(data.Length<ExifId.Length)return false;
            for(int i=0;i<ExifId.Length;i++)if(data[i]!=ExifId[i])return false;
            return true;
        }

        static byte[] NewExif() {
            return new byte[]{69,120,105,102,0,0,73,73,42,0,8,0,0,0,0,0,0,0,0,0};
        }

        internal static byte[] NewExifPublic() { return NewExif(); }

        internal static byte[] UpdateExifPublic(byte[] data,int quarterTurns) {
            return UpdateExif((byte[])data.Clone(),quarterTurns);
        }

        internal static int ReadOrientationFromExif(byte[] data) {
            const int tiff=6;
            if(data==null||data.Length<20)return 1;
            bool little=data[tiff]==73&&data[tiff+1]==73;
            if((!little&&(data[tiff]!=77||data[tiff+1]!=77))||ReadNumber(data,tiff+2,2,little)!=42)return 1;
            long directory=tiff+(long)ReadNumber(data,tiff+4,4,little);
            if(directory<tiff+8||directory+6>data.Length)return 1;
            int start=(int)directory;
            int count=(int)ReadNumber(data,start,2,little);
            int end=start+2+count*12;
            if(end+4>data.Length)return 1;
            for(int entry=start+2;entry<end;entry+=12) {
                if(ReadNumber(data,entry,2,little)!=DirectionTag)continue;
                if(ReadNumber(data,entry+2,2,little)==3&&ReadNumber(data,entry+4,4,little)==1)
                    return (int)ReadNumber(data,entry+8,2,little);
            }
            return 1;
        }

        static byte[] UpdateExif(byte[] data,int quarterTurns) {
            const int tiff=6;
            if(data.Length<20)throw new InvalidDataException("EXIF 資料不完整。");
            bool little=data[tiff]==73&&data[tiff+1]==73;
            if((!little&&(data[tiff]!=77||data[tiff+1]!=77))||ReadNumber(data,tiff+2,2,little)!=42)
                throw new InvalidDataException("EXIF TIFF 檔頭無效。");
            long directory=tiff+(long)ReadNumber(data,tiff+4,4,little);
            if(directory<tiff+8||directory+6>data.Length)
                throw new InvalidDataException("EXIF 目錄位置無效。");
            int start=(int)directory;
            int count=(int)ReadNumber(data,start,2,little);
            int end=start+2+count*12;
            if(end+4>data.Length)throw new InvalidDataException("EXIF 目錄不完整。");
            int insertion=end;
            int direction=-1;
            for(int entry=start+2;entry<end;entry+=12) {
                uint tag=ReadNumber(data,entry,2,little);
                if(tag>DirectionTag&&insertion==end)insertion=entry;
                if(tag!=DirectionTag)continue;
                if(direction>=0||ReadNumber(data,entry+2,2,little)!=3||ReadNumber(data,entry+4,4,little)!=1)
                    throw new InvalidDataException("EXIF 方向欄位無效或重複。");
                direction=entry+8;
            }
            int orientation=direction<0?1:(int)ReadNumber(data,direction,2,little);
            orientation=RotatedOrientation(orientation,quarterTurns);
            if(direction>=0) {
                WriteNumber(data,direction,2,little,orientation);
                return data;
            }

            // Relocate only the root directory. All pre-existing EXIF data offsets stay valid.
            int relocated=(data.Length+1)&~1;
            int expandedLength=relocated+2+(count+1)*12+4;
            if(expandedLength>MaxSegmentData)throw new InvalidDataException("EXIF 區段沒有空間加入方向欄位。");
            var expanded=new byte[expandedLength];
            Buffer.BlockCopy(data,0,expanded,0,data.Length);
            WriteNumber(expanded,tiff+4,4,little,relocated-tiff);
            WriteNumber(expanded,relocated,2,little,count+1);
            int before=insertion-(start+2);
            Buffer.BlockCopy(data,start+2,expanded,relocated+2,before);
            int added=relocated+2+before;
            WriteNumber(expanded,added,2,little,DirectionTag);
            WriteNumber(expanded,added+2,2,little,3);
            WriteNumber(expanded,added+4,4,little,1);
            WriteNumber(expanded,added+8,2,little,orientation);
            Buffer.BlockCopy(data,insertion,expanded,added+12,end+4-insertion);
            return expanded;
        }

        static uint ReadNumber(byte[] bytes,int start,int length,bool little) {
            uint result=0;
            for(int i=0;i<length;i++)result=(result<<8)|bytes[start+(little?length-1-i:i)];
            return result;
        }
        static void WriteNumber(byte[] bytes,int start,int length,bool little,int value) {
            for(int i=0;i<length;i++)bytes[start+(little?i:length-1-i)]=(byte)(value>>(8*i));
        }
        static int ReadByte(Stream stream) {
            int value=stream.ReadByte();
            if(value<0)throw new EndOfStreamException("JPEG 檔案不完整。");
            return value;
        }
        static void WriteMarker(Stream output,int marker,int padding) {
            for(int i=0;i<=padding;i++)output.WriteByte(255);
            output.WriteByte((byte)marker);
        }
        static void WriteSegment(Stream output,int marker,int padding,byte[] data) {
            WriteMarker(output,marker,padding);
            int length=data.Length+2;
            output.WriteByte((byte)(length>>8));
            output.WriteByte((byte)length);
            output.Write(data,0,data.Length);
        }
    }
}
