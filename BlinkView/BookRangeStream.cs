using System;
using System.IO;

namespace BlinkView {
    // Do not dispose the borrowed file. Each view has an independent
    // cursor, even if multiple volumes are read through the same file.
    internal sealed class BookRangeStream : Stream {
        Stream file;
        readonly long start,length;
        long position;
        internal BookRangeStream(Stream file,long start,long length) {
            if(start<0||length<0||start>file.Length-length)throw new InvalidDataException();
            this.file=file;this.start=start;this.length=length;
        }
        Stream Source {
            get {
                if(file==null)throw new ObjectDisposedException("BookRangeStream");
                return file;
            }
        }
        public override bool CanRead {get{return file!=null && file.CanRead;}}
        public override bool CanSeek {get{return file!=null && file.CanSeek;}}
        public override bool CanWrite {get{return false;}}
        public override long Length {get{if(file==null)throw new ObjectDisposedException("BookRangeStream");return length;}}
        public override long Position {
            get{if(file==null)throw new ObjectDisposedException("BookRangeStream");return position;}
            set{Seek(value,SeekOrigin.Begin);}
        }
        public override long Seek(long offset,SeekOrigin origin) {
            lock(Source) {
                long basis;
                switch(origin) {
                    case SeekOrigin.Begin:basis=0;break;
                    case SeekOrigin.Current:basis=position;break;
                    case SeekOrigin.End:basis=length;break;
                    default:throw new ArgumentOutOfRangeException("origin");
                }
                if(offset < -basis || offset>length-basis)throw new IOException("Seek outside book record.");
                return position=basis+offset;
            }
        }
        public override int Read(byte[] buffer,int offset,int count) {
            if(buffer==null)throw new ArgumentNullException("buffer");
            if(offset<0 || count<0 || offset>buffer.Length-count)throw new ArgumentOutOfRangeException();
            Stream input=Source;
            lock(input) {
                int available=(int)Math.Min(count,length-position);
                if(available==0)return 0;
                if(input.Position!=start+position)input.Position=start+position;
                int got=input.Read(buffer,offset,available);
                if(got<=0)throw new EndOfStreamException();
                position+=got;
                return got;
            }
        }
        public override void Flush() {}
        public override void SetLength(long value) {throw new NotSupportedException();}
        public override void Write(byte[] buffer,int offset,int count) {throw new NotSupportedException();}
        protected override void Dispose(bool disposing) {file=null;base.Dispose(disposing);}
    }
}
