using System;
using System.IO;
using System.Threading;
using System.Text;

namespace BlinkView {
    internal static class MobiKf8Checks {
        static void Put16(byte[] b,int n,int v){b[n]=(byte)(v>>8);b[n+1]=(byte)v;}
        static void Put32(byte[] b,int n,int v){Put16(b,n,v>>16);Put16(b,n+2,v);}
        static void Put(byte[] b,int n,string s){Encoding.ASCII.GetBytes(s).CopyTo(b,n);}

        // Fixed eight-bit Huffman codes map byte x to reference 255-x.
        static MemoryStream Sample(int test) {
            string html="<html><head><!--<link href='kindle:flow:0099'/>--><link href='kindle:flow:0001?mime=text/css'/></head><body><div class='page'></div></body></html>";
            string css="div.page {background-image:url(kindle:embed:0001?mime=image/jpg)} .nav {background:url(kindle:embed:0002)}";
            if(test==1)html=html.Replace("</body>","text</body>");
            if(test==2)html=html.Replace("0001","0099");
            if(test==3)css=css.Replace("0001","0099");
            if(test==4)css=css.Replace(".nav","body");
            if(test==5)html=html.Replace("kindle:flow:0001","https://example.com");
            if(test==6)css="/*unrelated\nhtml {background:url(kindle:embed:0002)}*/"+css;
            if(test>=19) {
                const string cover="<html><body></body></html><img src='kindle:embed:0002'/>";
                const string toc="<html><body><nav type='toc'><ol><li><a href='kindle:pos:fid:0001:off:0000000000'>Index</a></li></ol></nav></body></html>";
                if(test==19)html=cover+html+toc+html+cover;
                if(test==20)html=html+cover;
                if(test==21)html=cover+html.Replace("class='page'","class='missing'");
                if(test==22)html=cover+html.Replace("</body>","<p>body text</p></body>");
                if(test==23)html=cover+html.Replace("</body>","<nav epub:type='toc'><img src='kindle:embed:0002'/></nav></body>");
                if(test==24)html=cover+"<html><body><h2>Chapter</h2></body></html>"+html;
                if(test==25)html=cover+html.Replace("</body>","<figcaption>Scene</figcaption></body>");
                if(test==27)html=cover+"<html><body>  </body></html>"+html;
                if(test==28)html=cover+"<html><body class='missing'></body></html>"+html;
                if(test==26)html=cover+html.Replace("</body>","<h1>Title</h1><p>X</p></body>");
            }
            var h=new byte[244];
            var data=Encoding.ASCII.GetBytes(html+css);
            for(int i=0;i<data.Length;i++)data[i]=(byte)(255-data[i]);
            Put16(h,0,17480);Put32(h,4,html.Length);Put16(h,8,1);Put16(h,10,4096);
            Put(h,16,"MOBI");Put32(h,20,228);Put32(h,28,65001);Put32(h,36,8);
            Put32(h,80,2);Put32(h,108,4);Put32(h,112,2);Put32(h,116,2);Put32(h,192,6);Put32(h,196,2);
            var table=new byte[24+1024+256];
            Put(table,0,"HUFF");Put32(table,4,24);Put32(table,8,24);Put32(table,12,1048);
            var cd=new byte[16+512+768];
            Put(cd,0,"CDIC");Put32(cd,4,16);Put32(cd,8,256);Put32(cd,12,8);
            for(int i=0;i<256;i++){
                Put32(table,24+4*i,0xff88);
                Put16(cd,16+2*i,512+3*i);
                Put16(cd,528+3*i,0x8001);cd[530+3*i]=(byte)i;
            }
            var flow=new byte[28];
            Put(flow,0,"FDST");Put32(flow,4,12);Put32(flow,8,2);Put32(flow,16,html.Length);Put32(flow,20,html.Length);Put32(flow,24,data.Length);
            if(test==7) {Put16(cd,528+3*60,1);cd[530+3*60]=195;} // cyclic encoded '<'
            if(test==8)Put32(table,12,Int32.MaxValue);
            if(test==9)Put32(cd,8,Int32.MaxValue);
            if(test==10)Put32(flow,24,Int32.MaxValue);
            if(test==11)Put32(flow,20,html.Length+1);
            if(test==12)Put16(h,12,1);
            if(test==13)Put32(h,116,Int32.MaxValue);
            if(test==14)Put32(table,24+4*195,0);
            if(test==15)Put16(h,10,8);
            if(test==16)Put16(cd,16,65535);
            if(test==17)Put32(h,4,data.Length);
            byte[][] parts={h,data,table,cd,new byte[]{255,216,255,1,0,0,0,0,0,0,0,0},new byte[]{255,216,255,2,0,0,0,0,0,0,0,0},flow};
            var header=new byte[78+parts.Length*8];
            Put(header,60,"BOOKMOBI");Put16(header,76,parts.Length);
            var f=new MemoryStream();
            f.Position=header.Length;
            for(int i=0;i<parts.Length;i++){
                Put32(header,78+8*i,(int)f.Position);f.Write(parts[i],0,parts[i].Length);
            }
            f.Position=0;f.Write(header,0,header.Length);f.Position=0;
            return f;
        }

        internal static void Run() {
            // An img cover and linked CSS pages share the same reading sequence.
            // Check the public opening path too, since an early direct-image
            // success used to bypass all the background references.
            string[] expected={"2112","12",null,"","21","21","21","","21",null};
            for(int i=0;i<expected.Length;i++)using(var file=Sample(19+i)){
                string actual="";
                try{
                    var book=MobiBook.Open(file,CancellationToken.None);
                    if(book.Pages.Count!=0 && book.HasOmittedText!=(i==5 || i==6))
                        throw new Exception("KF8 caption signal "+(19+i));
                    foreach(var page in book.Pages) {
                        file.Position=page.Start+3;
                        actual+=file.ReadByte();
                    }
                }catch(InvalidDataException){actual=null;}
                if(actual!=expected[i])throw new Exception("Mixed KF8 test "+(19+i)+": "+(actual??"invalid"));
            }
            for(int i=0;i<=18;i++)using(var file=Sample(i)){
                try{
                    var reader=MobiReader.Open(file,CancellationToken.None);
                    var order=reader.Kf8Order(file,new CancellationToken(i==18));
                    if(i==1 && order==null)continue;
                    if((i==0||i==6||i==17) && order!=null && order.Count==1 && order[0]==1)continue;
                }catch(MobiUnsupportedException ex){if(i==12&&ex.Encrypted)continue;}
                catch(InvalidDataException){if((i>=2&&i<=5)||(i>=7&&i<=16&&i!=12))continue;}
                catch(OperationCanceledException){if(i==18)continue;}
                throw new Exception("Failed KF8 test "+i);
            }
        }
    }
}
