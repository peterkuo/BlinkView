using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace BlinkView {
    static class NisSelfTest {
        static BitmapSource Pattern(int w,int h,bool flat) {
            byte[] bytes=new byte[w*h*4];
            for(int y=0;y<h;y++) for(int x=0;x<w;x++) {
                int p=(y*w+x)*4;bytes[p]=flat?(byte)40:(byte)64;bytes[p+1]=flat?(byte)80:(byte)(y*255/(h-1));bytes[p+2]=flat?(byte)160:(byte)(x*255/(w-1));bytes[p+3]=flat?(byte)128:(byte)255;
            }
            var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bytes,w*4);image.Freeze();return image;
        }
        static void Check(bool ok,string name) { if(!ok) throw new Exception(name); }
        public static int Run() {
            int exit=1;var app=new Application();
            var window=new Window { Title="BlinkView NIS GPU test",Width=800,Height=580,Background=Brushes.Black,WindowStartupLocation=WindowStartupLocation.CenterScreen };
            var panel=new StackPanel { Margin=new Thickness(20) };window.Content=panel;
            var text=new TextBlock { Foreground=Brushes.White,Text="正在初始化 NIS；完成後將顯示共用 GPU 表面的預覽。",TextWrapping=TextWrapping.Wrap };panel.Children.Add(text);
            var preview=new Image { Width=382,Height=214,Margin=new Thickness(0,16,0,16) };panel.Children.Add(preview);
            var resultText=new TextBox { IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Height=220,VerticalScrollBarVisibility=ScrollBarVisibility.Auto };panel.Children.Add(resultText);
            NisGpu gpu=null;NisFrame displayed=null;D3DImage image=null;bool busy=true;
            window.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) { if(busy) { e.Cancel=true;text.Text="測試進行中，完成後即可關閉。"; } };
            window.Closed+=delegate {
                if(image!=null) { image.Lock();try { image.SetBackBuffer(D3DResourceType.IDirect3DSurface9,IntPtr.Zero); } finally { image.Unlock(); } }
                if(displayed!=null) displayed.Dispose();if(gpu!=null) gpu.Dispose();
            };
            window.Loaded+=async delegate {
                var report=new StringBuilder();IntPtr hwnd=new WindowInteropHelper(window).Handle;
                try {
                    displayed=await Task.Run(delegate {
                        NisChecks.Run(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native","nis","config-reference.bin"));
                        var init=Stopwatch.StartNew();gpu=new NisGpu(hwnd);report.AppendLine("GPU: "+gpu.AdapterName).AppendLine("Initialization: "+init.Elapsed.TotalMilliseconds.ToString("0.0")+" ms");
                        using(var flat=gpu.Render(Pattern(16,16,true),64,64,25,()=>false)) {
                            var bytes=gpu.ReadTestPixels(flat);int p=(32*64+32)*4;
                            Check(Math.Abs(bytes[p]-20)<=2 && Math.Abs(bytes[p+1]-40)<=2 && Math.Abs(bytes[p+2]-80)<=2 && Math.Abs(bytes[p+3]-128)<=1,"Flat color/channel order/premultiplied alpha mismatch");
                            report.AppendLine("PASS: multipass, channel order, flat color and premultiplied alpha");
                        }
                        var source=Pattern(1920,1080,false);
                        using(var cold=gpu.Render(source,3840,2160,25,()=>false)) report.AppendLine("1080p -> 4K, upload + processing: "+cold.Milliseconds.ToString("0.0")+" ms");
                        for(int i=0;i<3;i++) using(var warm=gpu.Render(source,3840,2160,25,()=>false)) report.AppendLine("Resident input pass "+(i+1)+": "+warm.Milliseconds.ToString("0.0")+" ms");
                        Check(gpu.Render(source,3840,2160,25,()=>true)==null,"Cancelled job produced a frame");
                        var odd=gpu.Render(Pattern(191,107,false),382,214,25,()=>false);
                        try {
                            var pixels=gpu.ReadTestPixels(odd);int last=pixels.Length-4;
                            Check(pixels[last+3]==255 && pixels[last+1]>200 && pixels[last+2]>200,"Odd dimension edge or orientation mismatch");
                            report.AppendLine("PASS: cancellation and non-block-aligned output edges");return odd;
                        } catch { odd.Dispose();throw; }
                    });
                    image=new D3DImage();image.Lock();
                    try { image.SetBackBuffer(D3DResourceType.IDirect3DSurface9,displayed.Surface.NativePointer);image.AddDirtyRect(new Int32Rect(0,0,displayed.Width,displayed.Height)); } finally { image.Unlock(); }
                    preview.Source=image;report.AppendLine("PASS: WPF shared surface attached; visually confirm gradient preview above.");
                    text.Text="完成。上方應顯示由左上暗、右下亮的彩色漸層。可關閉此視窗。";exit=0;
                } catch(Exception ex) { report.AppendLine("FAIL: "+ex);text.Text="測試失敗，請保留下面的報告。"; }
                finally {
                    busy=false;string file=Path.Combine(Path.GetTempPath(),"BlinkView-NIS-test-result.txt");
                    try { File.WriteAllText(file,report.ToString()); } catch(Exception ex) { report.AppendLine("Cannot save report: "+ex.Message); }
                    resultText.Text=report+"\n"+file;
                }
            };
            app.Run(window);return exit;
        }
    }
}
