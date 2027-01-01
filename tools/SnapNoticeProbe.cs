using System;
using System.Configuration;
using System.Collections;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class SnapNoticeProbe
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extraInfo);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    static object Field(object o,string n) => o.GetType().GetField(n,All).GetValue(o);
    static object Call(object o,string n,params object[] args) => o.GetType().GetMethod(n,All).Invoke(o,args);
    static object StaticCall(Type t,string n,params object[] args) => t.GetMethod(n,All).Invoke(null,args);
    static void Require(bool ok,string message){ if(!ok) throw new InvalidOperationException(message); }
    static void Pump(int ms){ var t=DateTime.UtcNow.AddMilliseconds(ms); while(DateTime.UtcNow<t){Application.DoEvents();Thread.Sleep(1);} }
    static Point Center(Rectangle r)=>new Point(r.Left+r.Width/2,r.Top+r.Height/2);
    static Rectangle Rect(object layout,string name)=>(Rectangle)Field(layout,name);
    static string Hit(object layout, Point p)=>Call(layout,"HitTest",p).ToString();
    static object Layout(Form snap)=>Call(snap,"GetHoverActionLayout");
    static void Move(Point p){Require(SetCursorPos(p.X,p.Y),"SetCursorPos failed");Pump(120);}
    static void Move(PictureBox pic,Point relative)=>Move(pic.PointToScreen(relative));
    static void Down(){mouse_event(0x0002,0,0,0,UIntPtr.Zero);Pump(75);}
    static void Up(){mouse_event(0x0004,0,0,0,UIntPtr.Zero);Pump(130);}
    static void Click(PictureBox pic,Point p){Move(pic,p);Down();Up();}
    static void Save(Form snap,string output)
    {
        Require(GetForegroundWindow()==snap.Handle,"Synthetic snap not foreground");
        var r=snap.RectangleToScreen(snap.ClientRectangle);
        Require(Screen.FromRectangle(r).Bounds.Contains(r),"Synthetic snap offscreen");
        using(var shot=new Bitmap(r.Width,r.Height))
        using(var g=Graphics.FromImage(shot)){g.CopyFromScreen(r.Location,Point.Empty,r.Size);shot.Save(output);}
    }
    static Bitmap Fixture(bool dark)
    {
        var b=new Bitmap(600,360);
        using(var g=Graphics.FromImage(b))
        {
            g.Clear(dark?Color.FromArgb(34,36,39):Color.FromArgb(249,250,252));
            using(var header=new SolidBrush(dark?Color.FromArgb(43,47,54):Color.FromArgb(230,237,246)))g.FillRectangle(header,0,0,600,64);
            using(var text=new SolidBrush(dark?Color.FromArgb(233,237,242):Color.FromArgb(30,42,60)))
            using(var title=new Font("Segoe UI",16,FontStyle.Bold))
            using(var body=new Font("Segoe UI",11))
            {
                g.DrawString("Demo - review request",title,text,26,18);
                g.DrawString("Attachment preview",title,text,26,91);
                g.DrawString("Check the selected file and confirm the details.",body,text,26,129);
                using(var bg=new SolidBrush(dark?Color.FromArgb(58,62,71):Color.FromArgb(235,240,247)))g.FillRectangle(bg,27,178,545,58);
                g.DrawString("report-example.csv",body,text,42,196);
                using(var blue=new SolidBrush(Color.FromArgb(56,116,179)))g.FillRectangle(blue,439,270,132,40);
                g.DrawString("Open",body,Brushes.White,483,280);
            }
        }
        return b;
    }
    static void NoticeGeometry(Type type)
    {
        int cases=0,visible=0,hidden=0,wrapped=0;
        foreach(int dpi in new[]{96,120,144,168,192,240,288})
        foreach(int wDip in new[]{50,80,100,120,135,160,200,280,600,1000})
        foreach(int hDip in new[]{32,49,50,64,72,96,120,240,360})
        foreach(int textDip in new[]{20,60,110,250,500,2000})
        foreach(bool hover in new[]{false,true})
        {
            int S(int n)=>Math.Max(1,(int)Math.Round(n*dpi/96f));
            Size size=new Size(S(wDip),S(hDip));
            var natural=new Size(S(textDip),S(18));
            int approxWidth=Math.Max(1,size.Width-S(32+20+7+16));
            var lineCount=(int)Math.Ceiling(natural.Width/(double)approxWidth);
            var wrap=new Size(Math.Min(approxWidth,natural.Width),S(18)*Math.Max(1,lineCount));
            var occupied=hover?Rect(StaticCall(type,"CalculateHoverActionLayout",size,dpi),"Bounds"):Rectangle.Empty;
            var layout=StaticCall(type,"CalculateNoticeLayout",size,dpi,natural,wrap,S(18),occupied);
            var r=Rect(layout,"Bounds");var glyph=Rect(layout,"Glyph");var text=Rect(layout,"Text");
            cases++;
            if(r.IsEmpty){hidden++;continue;}visible++;
            Require(new Rectangle(Point.Empty,size).Contains(r),"Notice out of client");
            Require(!r.IntersectsWith(occupied),"Notice overlaps hover action");
            Require(r.Contains(text)&&text.Width>0&&text.Height>=S(18),"Invalid text");
            if(!glyph.IsEmpty)Require(r.Contains(glyph)&&!glyph.IntersectsWith(text),"Icon/text collision");
            Require(size.Width-r.Right==size.Height-r.Bottom,"Asymmetric inset");
            if((bool)Field(layout,"Wrapped")){wrapped++;Require(text.Height>=wrap.Height,"Clipped wrapped notice");}
        }
        Require(visible>0&&hidden>0&&wrapped>0,"Missing geometry coverage");
        Console.WriteLine("PASS geometry "+cases+" visible="+visible+" hidden="+hidden+" wrapped="+wrapped);
    }
    static void CheckFont(Form snap,string culture)
    {
        using(var installed=new System.Drawing.Text.InstalledFontCollection())
        {
            var names=installed.Families.Select(f=>f.Name).ToArray();
            string expected=culture=="ja"&&names.Contains("Yu Gothic UI")?"Yu Gothic UI":
                culture=="en"&&names.Contains("Segoe UI Variable Text")?"Segoe UI Variable Text":"Segoe UI";
            Font font=(Font)Field(snap,"_overlayFont");
            var menu=(ContextMenuStrip)Field(snap,"rightContextMenuStrip");
            Require(font.Name==expected&&font.Style==FontStyle.Regular&&Math.Abs(font.SizeInPoints-10)<.01,"Notice font "+font+" expected="+expected);
            Require(snap.Font.Name==expected&&menu.Font.Name==expected,"Snap and menu font mismatch "+snap.Font+" / "+menu.Font);
            Console.WriteLine("PASS "+culture+" font="+font.Name+" "+font.Style+" 10pt; snap/menu aligned");
        }
    }
    [STAThread] static int Main(string[] args)
    {
        try {
            Require(args.Length==2,"binary and output required");
            var config=ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
            Require(config.IndexOf("SnapNoticeProbe",StringComparison.OrdinalIgnoreCase)>=0,"Unsafe config");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var assembly=Assembly.LoadFrom(args[0]);
            var optType=assembly.GetType("Kiritori.Services.Logging.LoggerOptions",true);
            var opt=Activator.CreateInstance(optType);optType.GetField("Enabled").SetValue(opt,false);
            assembly.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{opt});
            Type type=assembly.GetType("Kiritori.SnapWindow",true);
            Type kind=type.GetNestedType("SnapNoticeKind",All);
            Type sr=assembly.GetType("Kiritori.Helpers.SR",true);
            Action<string> culture=c=>sr.GetMethod("SetCulture",All).Invoke(null,new object[]{c});
            Func<string,string> tr=k=>(string)sr.GetMethod("T",All,null,new[]{typeof(string)},null).Invoke(null,new object[]{k});
            NoticeGeometry(type);
            var area=Screen.PrimaryScreen.WorkingArea;
            foreach(bool dark in new[]{false,true})
            {
                var lang=dark?"ja":"en";culture(lang);
                using(var snap=(Form)Activator.CreateInstance(type,new object[]{null}))
                {
                    var picture=(PictureBox)Field(snap,"pictureBox1");
                    snap.StartPosition=FormStartPosition.Manual;snap.Location=new Point(area.Left+60,area.Top+80);
                    Move(new Point(area.Left+5,area.Top+5));
                    Call(snap,"SetImageAndResetZoom",Fixture(dark),null);snap.Show();snap.Activate();Pump(200);
                    CheckFont(snap,lang);
                    Move(picture,new Point(picture.Width/2,picture.Height/2));
                    var timer=(System.Windows.Forms.Timer)Field(snap,"_overlayTimer");
                    var prefix=lang+(dark?"-dark":"-light");
                    string[] keys={"Overlay.Copied","Overlay.SaveFailed","Overlay.ResetLocation","Overlay.Zoom"};
                    string[] kinds={"Success","Warning","Info","Zoom"};
                    for(int i=0;i<keys.Length;i++){
                        string message=tr(keys[i]);if(i==3)message=string.Format(message,125);
                        Call(snap,"ShowNotice",message,Enum.Parse(kind,kinds[i]));
                        Require(Field(snap,"_overlayKind").ToString()==kinds[i]&&(string)Field(snap,"_overlayText")==message&&timer.Enabled&&timer.Interval==(i==1?3500:2000),"Notice state "+kinds[i]);
                        picture.Refresh();Pump(85);
                        Save(snap,Path.Combine(args[1],prefix+"-"+kinds[i]+".png"));
                    }
                    // A newer message replaces old state and gets a fresh expiry.
                    Call(snap,"ShowNotice","First",Enum.Parse(kind,"Success"));Pump(1100);
                    Call(snap,"ShowNotice","Second",Enum.Parse(kind,"Zoom"));Pump(1100);
                    Require((string)Field(snap,"_overlayText")=="Second"&&timer.Enabled,"Replaced notice expired too early");
                    Pump(1120);Require(Field(snap,"_overlayText")==null&&!timer.Enabled,"Notice did not expire");
                    // Ordinary disabled notices remain disabled; exceptional feedback is still shown.
                    type.GetField("OverlayEnabled",All).SetValue(snap,false);
                    Call(snap,"ShowNotice","Hidden",Enum.Parse(kind,"Success"));
                    Require(Field(snap,"_overlayText")==null&&!timer.Enabled,"Disabled notification shown");
                    Call(snap,"ShowAnnotationFeedback","Exceptional edit feedback");
                    Require((string)Field(snap,"_overlayText")=="Exceptional edit feedback"&&timer.Enabled,"Exceptional notification lost");
                    type.GetField("OverlayEnabled",All).SetValue(snap,true);
                    // Culture switch during a visible notification refreshes font, clears old-language text.
                    culture(dark?"en":"ja");CheckFont(snap,dark?"en":"ja");
                    Require(Field(snap,"_overlayText")==null&&!timer.Enabled,"Old-language notice remains");
                    culture(lang);CheckFont(snap,lang);
                    snap.ClientSize=new Size(160,120);Pump(150);
                    Move(picture,new Point(picture.Width/2,picture.Height/2));
                    Call(snap,"ShowNotice",tr("Overlay.SaveFailed"),Enum.Parse(kind,"Warning"));picture.Refresh();Pump(50);
                    Save(snap,Path.Combine(args[1],prefix+"-compact.png")); Call(snap,"ShowNotice",tr("Overlay.Copied"),Enum.Parse(kind,"Success")); picture.Refresh(); Pump(50); Save(snap,Path.Combine(args[1],prefix+"-compact-success.png"));
                    snap.ClientSize=new Size(100,50);Pump(120);
                    Call(snap,"ShowAnnotationFeedback","Finish drawing before exporting the selected image.");
                    Require(Field(snap,"_noticeFallbackOwner")!=null,"Compact exceptional feedback lacks full-text fallback");
                    Call(snap,"ShowNotice","Compact new feedback",Enum.Parse(kind,"Success"));
                    Require(Field(snap,"_noticeFallbackOwner")==null,"Old full-text fallback remained");
                    snap.ClientSize=new Size(80,45);Pump(100); Require(picture.ClientSize.Width<100,"Could not establish compact fixture");
                    Call(snap,"ShowNotice","Suppressed too small",Enum.Parse(kind,"Info"));
                    Require(Field(snap,"_overlayText")==null&&!timer.Enabled,"Old notice revived after compact suppression");
                    // Hover hit targets return when movement ends; fallback must be re-evaluated after paint.
                    snap.ClientSize=new Size(220,70);Pump(120);
                    Move(picture,new Point(picture.Width/2,picture.Height/2));
                    type.GetField("_isDragging",All).SetValue(snap,true);
                    Call(snap,"ShowNotice",tr("Overlay.SaveFailed"),Enum.Parse(kind,"Warning"));
                    Require(Field(snap,"_noticeFallbackOwner")==null,"Warning should fully fit with hover strip suppressed");
                    type.GetField("_isDragging",All).SetValue(snap,false);
                    picture.Refresh();Pump(150);
                    Require(Field(snap,"_noticeFallbackOwner")!=null,"Warning hidden after hover strip returned");
                    // A deferred callback from an older notice must not re-open the popup.
                    Call(snap,"QueueWarningFitCheck");
                    Call(snap,"ShowNotice","Newer",Enum.Parse(kind,"Info"));
                    Pump(120);
                    Require(Field(snap,"_noticeFallbackOwner")==null&&(string)Field(snap,"_overlayText")=="Newer"&&!(bool)Field(snap,"_noticeFallbackPending"),"Stale deferred popup revived");
                    Console.WriteLine("PASS warning relayout on hover transition and stale callback guard");
                    // Test real copy output, using a synthetic fixture and actual hover control.'
                    snap.ClientSize=new Size(600,360); Call(snap,"SetImageAndResetZoom",Fixture(dark),null);Pump(150);
                    Move(picture,new Point(picture.Width/2,picture.Height/2));
                    var copy=Rect(Layout(snap),"Copy");
                    Require(!copy.IsEmpty,"copy target missing");
                    var seq=GetClipboardSequenceNumber();
                    Click(picture,Center(copy));Require(GetClipboardSequenceNumber()!=seq,"Copy missing");
                    Require((string)Field(snap,"_overlayText")==tr("Overlay.Copied")&&Field(snap,"_overlayKind").ToString()=="Success","Real operation notice classification");
                    using(var copied=Clipboard.GetImage())
                    using(var bmp=new Bitmap(copied))
                    {
                        Require(bmp.Width==600&&bmp.Height==360,"Unexpected exported size");
                        var px=bmp.GetPixel(580,340);
                        var expected=dark?Color.FromArgb(34,36,39):Color.FromArgb(249,250,252);
                        Require(Math.Abs(px.R-expected.R)<3&&Math.Abs(px.G-expected.G)<3&&Math.Abs(px.B-expected.B)<3,"Notice is baked into output");
                    }
                    snap.Close();Pump(100);
                    Require(!timer.Enabled,"Notice timer remained active after close");
                }
            }
            Console.WriteLine("PASS actual notice categories, replacement/expiry, disabled/exception, culture, compact and real copy");
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}





