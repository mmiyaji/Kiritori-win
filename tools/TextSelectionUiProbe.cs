using System;
using System.Configuration;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class TextSelectionUiProbe
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetOpenClipboardWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr info);
    static object F(object o, string n) => o.GetType().GetField(n, All).GetValue(o);
    static object P(object o, string n) => o.GetType().GetProperty(n, All).GetValue(o);
    static object Call(object o, string n, params object[] a) =>
        o.GetType().GetMethod(n, All).Invoke(o, a);
    static void SetP(object o, string n, object value) => o.GetType().GetProperty(n, All).SetValue(o, value);
    static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    static void Pump(int ms) { var end=DateTime.UtcNow.AddMilliseconds(ms); while(DateTime.UtcNow<end){Application.DoEvents();Thread.Sleep(2);} }
    static void Wait(Func<bool> done, string label, int timeout=10000){
        var end=DateTime.UtcNow.AddMilliseconds(timeout); while(!done() && DateTime.UtcNow<end) Pump(30); Need(done(),label);
    }
    static void Move(Point p){Need(SetCursorPos(p.X,p.Y),"cursor placement");Pump(35);}
    static void Move(PictureBox pic,Point p)=>Move(pic.PointToScreen(p));
    static void Down(){mouse_event(2,0,0,0,UIntPtr.Zero);Pump(25);}
    static void Up(){mouse_event(4,0,0,0,UIntPtr.Zero);Pump(40);}
    static void Click(PictureBox pic,Point p){Move(pic,p);Down();Up();}
    static void ClickMenu(ContextMenuStrip menu,ToolStripItem item){Move(menu.PointToScreen(Center(item.Bounds)));Down();Up();Pump(120);}
    static Rectangle HoverRect(Form snap,string name)=>(Rectangle)F(Call(snap,"GetHoverActionLayout"),name);
    static void CheckTextOnlyMenu(ContextMenuStrip menu){Need(menu.Items.Count==4&&menu.Items[0].Name=="copySelectedTextMenu"&&menu.Items[1].Name=="selectAllTextMenu"&&menu.Items[2] is ToolStripSeparator&&menu.Items[3].Name=="exitTextSelectionMenu","text menu contains unexpected image actions");}
    static void DoubleClick(PictureBox pic,Point p){Move(pic,p);Down();Up();Down();Up();Pump(70);}
    static void RightClick(PictureBox pic,Point p){Move(pic,p);mouse_event(8,0,0,0,UIntPtr.Zero);Pump(30);mouse_event(16,0,0,0,UIntPtr.Zero);Pump(160);}
    static void Key(string s){SendKeys.SendWait(s);Pump(150);}
    static bool clipAvailable=true;
    static bool SetClip(string text){
        for(int i=0;i<15;i++){try{Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText,text),true,2,30);return true;}catch(System.Runtime.InteropServices.ExternalException){Pump(150);}}
        var h=GetOpenClipboardWindow();uint pid;GetWindowThreadProcessId(h,out pid);Console.WriteLine("CLIPBOARD UNAVAILABLE open-window="+h+" owner pid="+pid);return false;
    }
    static void ExpectText(string expected,string label){if(clipAvailable)Need(Clipboard.GetText()==expected,label+": "+Clipboard.GetText());}
    static void ExpectImage(string label){if(clipAvailable)Need(Clipboard.ContainsImage(),label);}
    static Point Center(Rectangle r)=>new Point(r.Left+r.Width/2,r.Top+r.Height/2);
    static Rectangle Box(object doc,int index,PictureBox pic)=>(Rectangle)Call(doc,"DisplayBounds",index,pic.ClientRectangle);
    static void Save(Form f,string path){
        Need(GetForegroundWindow()==f.Handle,"Snap not foreground");
        var r=f.RectangleToScreen(f.ClientRectangle);Need(Screen.FromRectangle(r).Bounds.Contains(r),"Window offscreen");
        using(var shot=new Bitmap(r.Width,r.Height))using(var g=Graphics.FromImage(shot)){
            g.CopyFromScreen(r.Location,Point.Empty,r.Size);shot.Save(path,ImageFormat.Png);}
    }
    static Bitmap Fixture(bool japanese,bool blank=false){
        var b=new Bitmap(690,330,PixelFormat.Format32bppArgb);
        using(var g=Graphics.FromImage(b))
        using(var title=new Font(japanese?"Yu Gothic UI":"Segoe UI",24,FontStyle.Bold,GraphicsUnit.Pixel))
        using(var body=new Font(japanese?"Yu Gothic UI":"Segoe UI",32,FontStyle.Regular,GraphicsUnit.Pixel)){
            g.Clear(Color.FromArgb(251,252,254));if(blank)return b;
            g.DrawString(japanese?"レビューのメモ":"Review notes",title,Brushes.DarkSlateBlue,45,25);
            g.DrawString(japanese?"秘密　選択　確認　末尾":"SECRET alpha beta HIDDEN",body,Brushes.Black,45,110);
            g.DrawString(japanese?"猫の写真　確認しました":"gamma delta third",body,Brushes.Black,45,175);
        }return b;
    }
    static string DocumentText(object doc,int a,int b)=>(string)Call(doc,"GetText",a,b);
    static void Recognize(Form snap,PictureBox picture){
        var before=snap.Location;
        DoubleClick(picture,new Point(picture.Width/2,95));
        Wait(()=>!(bool)F(snap,"_textRecognitionRunning"),"OCR timed out");
        Need((bool)F(snap,"_textSelectionActive"),"Real double-click did not enter selection/OCR unavailable");
        Need(snap.Location==before,"double click moved window");
        Need(Math.Abs(snap.Opacity-(double)F(snap,"WindowOpacityPercent"))<.001,"double click left drag opacity");
    }
    [STAThread] static int Main(string[] args){
        try{
            Need(Environment.MachineName.Equals("stampede",StringComparison.OrdinalIgnoreCase),"dedicated host only");
            Need(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath.IndexOf("TextSelectionUiProbe",StringComparison.OrdinalIgnoreCase)>=0,"isolated config required");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            var asm=Assembly.LoadFrom(Path.GetFullPath(args[0])); var settings=asm.GetType("Kiritori.Properties.Settings").GetProperty("Default",All).GetValue(null);
            Console.OutputEncoding=System.Text.Encoding.UTF8; bool jp=args.Length>2&&args[2]=="ja"; string lang=jp?"ja-JP":"en-US";
            SetP(settings,"UICulture",jp?"ja":"en"); SetP(settings,"OcrLanguage",lang); SetP(settings,"UiTheme","Light");
            asm.GetType("Kiritori.Helpers.SR").GetMethod("SetCulture",All).Invoke(null,new object[]{jp?"ja":"en"});
            var log=Activator.CreateInstance(asm.GetType("Kiritori.Services.Logging.LoggerOptions",true));
            log.GetType().GetField("Enabled").SetValue(log,false); asm.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{log});
            var provider=Activator.CreateInstance(asm.GetType("Kiritori.Services.Ocr.WindowsOcrProvider"));
            var tags=(string[])Call(provider,"GetSupportedLanguages");
            Console.WriteLine("OCR installed: "+string.Join(",",tags));
            if(!tags.Any(t=>t.StartsWith(lang.Split('-')[0],StringComparison.OrdinalIgnoreCase))) {Console.WriteLine("SKIP no "+lang+" installed");return 2;}
            var mapType=asm.GetType("Kiritori.Helpers.WindowShortcutMap");var actType=asm.GetType("Kiritori.Helpers.WindowShortcutAction");
            SetP(settings,"WindowOperationShortcuts","");
            var map=mapType.GetProperty("Current",All).GetValue(null);var custom=Keys.Control|Keys.Shift|Keys.J;
            map=Call(map,"WithKey",Enum.Parse(actType,"Copy"),custom);
            map=Call(map,"WithKey",Enum.Parse(actType,"Cut"),Keys.Control|Keys.Shift|Keys.X);
            SetP(settings,"WindowOperationShortcuts",Call(map,"Serialize"));
            mapType.GetMethod("CommitSettings",All).Invoke(null,null);
            using(var snap=(Form)Activator.CreateInstance(asm.GetType("Kiritori.SnapWindow"),new object[]{null})){
                var picture=(PictureBox)F(snap,"pictureBox1");var area=Screen.PrimaryScreen.WorkingArea;
                Call(snap,"SetImageAndResetZoom",Fixture(jp),null);snap.StartPosition=FormStartPosition.Manual;snap.Location=new Point(area.Left+50,area.Top+80);snap.Show();snap.Activate();Pump(200);
                clipAvailable=SetClip("probe-sentinel");
                var normalMenu=(ContextMenuStrip)F(snap,"rightContextMenuStrip");
                var textMenu=(ContextMenuStrip)F(snap,"_textSelectionContextMenu");
                var entry=(ToolStripMenuItem)F(snap,"_textSelectionMenu");
                Need(picture.ContextMenuStrip==normalMenu&&normalMenu.Items.Contains(entry),"normal menu Select text entry missing");
                Need(entry.ShortcutKeys==(Keys.Control|Keys.Shift|Keys.T),"default Select text shortcut missing from menu");
                Recognize(snap,picture);
                Need(picture.ContextMenuStrip==textMenu&&textMenu!=normalMenu,"text mode did not install dedicated menu");
                CheckTextOnlyMenu(textMenu);
                Need(!textMenu.Items[0].Enabled&&textMenu.Items[1].Enabled&&textMenu.Items[3].Enabled,"wrong empty text menu state");
                // Disabled hover Copy consumes the press, not an image copy, and Done remains available.
                Move(picture,new Point(picture.Width/2,95));var offCopy=HoverRect(snap,"Copy");var offDone=HoverRect(snap,"Close");
                Need(!offCopy.IsEmpty&&!offDone.IsEmpty&&HoverRect(snap,"Annotate").IsEmpty,"text mode top-right controls missing");
                var emptyLocation=snap.Location;Click(picture,Center(offCopy));
                Need((bool)F(snap,"_textSelectionActive")&&snap.Location==emptyLocation&&(int)F(snap,"_textAnchor")==-1,"disabled Copy affected selection/window");
                ExpectText("probe-sentinel","disabled hover copied");
                RightClick(picture,new Point(picture.Width/2,95));Need(textMenu.Visible&&!normalMenu.Visible,"wrong popup in text mode");
                CheckTextOnlyMenu(textMenu);Need(!textMenu.Items[0].Enabled&&textMenu.Items[3].Enabled,"wrong empty popup state");
                Key("{ESC}");Need(!textMenu.Visible&&(bool)F(snap,"_textSelectionActive"),"first Esc should dismiss only menu");
                ExpectText("probe-sentinel","OCR copied implicitly");
                Key("^c");ExpectText("probe-sentinel","empty Ctrl+C modified clipboard");
                Key("^+j");ExpectText("probe-sentinel","empty custom Copy modified clipboard");
                Key("^x");Key("^+x");Need(!snap.IsDisposed&&(bool)F(snap,"_textSelectionActive"),"empty cut closed capture");ExpectText("probe-sentinel","empty cut copied image");
                var doc=F(snap,"_textSelection");int count=(int)P(doc,"Count"); string all=DocumentText(doc,0,count-1);Console.WriteLine("OCR words="+count+" all="+all.Replace("\r\n"," | "));
                Need(count>=5,"insufficient real OCR words");
                int first=-1,last=-1;
                if(!jp){
                    for(int i=0;i<count;i++){var token=DocumentText(doc,i,i);if(token.Equals("alpha",StringComparison.OrdinalIgnoreCase))first=i;if(token.Equals("beta",StringComparison.OrdinalIgnoreCase))last=i;}
                    Need(first>=0&&last>first,"expected alpha/beta not recognized");
                }else{
                    for(int i=0;i<count&&first<0;i++)for(int j=i;j<Math.Min(count,i+8);j++){
                        string value=DocumentText(doc,i,j).Replace(" ","").Replace("　","");
                        if(value=="選択確認"){first=i;last=j;break;}
                    }
                    Need(first>=0&&last>=first,"Japanese OCR target phrase not recognized: "+all);
                }
                var a=Center(Box(doc,first,picture));var b=Center(Box(doc,last,picture));string expected=DocumentText(doc,first,last);
                var location=snap.Location;var size=snap.ClientSize;
                Move(picture,a);Down();Move(picture,b);Pump(100);
                Need((bool)F(snap,"_textSelecting"),"drag not active");Save(snap,Path.Combine(args[1],(jp?"ja":"en")+"-drag.png"));
                Up();
                Need(snap.Location==location&&snap.ClientSize==size,"selection dragged/resized window");
                Need((int)F(snap,"_textAnchor")==first&&(int)F(snap,"_textEnd")==last,"range mismatch after real drag");
                Save(snap,Path.Combine(args[1],(jp?"ja":"en")+"-active.png"));
                // Active hover plate is two actions, not image's three.
                var copyRect=HoverRect(snap,"Copy");var doneRect=HoverRect(snap,"Close");
                Need(!copyRect.IsEmpty&&!doneRect.IsEmpty&&!copyRect.IntersectsWith(doneRect)&&HoverRect(snap,"Annotate").IsEmpty,"active controls geometry");
                if(clipAvailable)Need(SetClip("hover-sentinel"),"clipboard changed state");Click(picture,Center(copyRect));ExpectText(expected,"hover Copy text mismatch");
                Need((int)F(snap,"_textAnchor")==first&&(int)F(snap,"_textEnd")==last&&snap.Location==location,"hover copy changed selection/window");
                Key("^x");Key("^+x");Need(!snap.IsDisposed&&(bool)F(snap,"_textSelectionActive"),"selected Cut closed capture");ExpectText(expected,"selected Cut copied image");
                Key("^c");ExpectText(expected,"literal Ctrl+C not selected text");
                Save(snap,Path.Combine(args[1],(jp?"ja":"en")+"-copied.png"));
                Key("^+j");ExpectText(expected,"custom Copy not selected text");
                RightClick(picture,new Point(picture.Width/2,picture.Height/2));Need(textMenu.Visible&&!normalMenu.Visible,"active context menu missing");
                CheckTextOnlyMenu(textMenu);Need(textMenu.Items[0].Enabled&&textMenu.Items[1].Enabled&&textMenu.Items[3].Enabled,"selected menu state");
                Need((int)F(snap,"_textAnchor")==first&&(int)F(snap,"_textEnd")==last,"right click lost selection");
                Save(snap,Path.Combine(args[1],(jp?"ja":"en")+"-menu.png"));
                Need(((ToolStripMenuItem)F(snap,"copyCtrlCToolStripMenuItem")).ShortcutKeys==Keys.None&&((ToolStripMenuItem)F(snap,"cutCtrlXToolStripMenuItem")).ShortcutKeys==Keys.None,"image-copy/cut accelerator active");
                if(clipAvailable)Need(SetClip("menu-click-sentinel"),"clipboard changed state");ClickMenu(textMenu,textMenu.Items[0]);ExpectText(expected,"menu click copy mismatch");
                RightClick(picture,new Point(picture.Width/2,picture.Height/2));if(clipAvailable)Need(SetClip("menu-sentinel"),"clipboard changed state");Key("^+j");Need(!textMenu.Visible,"custom copy did not dismiss menu");ExpectText(expected,"custom copy from open menu failed");
                RightClick(picture,new Point(picture.Width/2,picture.Height/2));ClickMenu(textMenu,textMenu.Items[1]);Need((int)F(snap,"_textAnchor")==0&&(int)F(snap,"_textEnd")==count-1,"menu select all mismatch");
                // Fixed Ctrl+A wins when customized image copy uses Ctrl+A.
                var mapForCollision=map;
                var lookup=new object[]{Keys.Control|Keys.A,Enum.Parse(actType,"Copy")};
                if((bool)mapType.GetMethod("TryResolve",All).Invoke(map,lookup)){
                    var replacement=Keys.Control|Keys.Shift|Keys.K;
                    for(int n=0;n<26;n++){
                        replacement=Keys.Control|Keys.Shift|(Keys)((int)Keys.A+n);
                        var check=new object[]{replacement,Enum.Parse(actType,"Copy")};
                        if(!(bool)mapType.GetMethod("TryResolve",All).Invoke(map,check))break;
                    }
                    mapForCollision=Call(map,"WithKey",lookup[1],replacement);
                }
                var overrideMap=Call(mapForCollision,"WithKey",Enum.Parse(actType,"Copy"),Keys.Control|Keys.A);
                SetP(settings,"WindowOperationShortcuts",Call(overrideMap,"Serialize"));mapType.GetMethod("CommitSettings",All).Invoke(null,null);
                Key("^a");Need((int)F(snap,"_textAnchor")==0&&(int)F(snap,"_textEnd")==count-1,"Ctrl+A custom copy collision");
                Key("^c");ExpectText(all,"select all mismatch");
                SetP(settings,"WindowOperationShortcuts",Call(map,"Serialize"));mapType.GetMethod("CommitSettings",All).Invoke(null,null);
                // Export uses image composition, not the painted mode overlay.
                using(var exported=(Bitmap)Call(snap,"GetCurrentBitmapClone"))using(var original=Fixture(jp))
                    Need(exported.GetPixel(0,0).ToArgb()==original.GetPixel(0,0).ToArgb(),"selection border exported");
                // Zoom and nonuniform edge resizing retain original coordinates.
                Call(snap,"ZoomToPercent",150);Pump(200);
                a=Center(Box(doc,first,picture));b=Center(Box(doc,last,picture));Move(picture,a);Down();Move(picture,b);Up();
                Need((int)F(snap,"_textAnchor")==first&&(int)F(snap,"_textEnd")==last,"zoomed range mismatch");
                Key("^c");ExpectText(expected,"zoomed range/copy mismatch");
                Move(picture,new Point(picture.Width-2,picture.Height/2));Down();
                Move(new Point(Cursor.Position.X+37,Cursor.Position.Y));Up();Pump(150);
                Need(snap.ClientSize.Width!=size.Width,"resize did not change viewport");
                a=Center(Box(doc,first,picture));b=Center(Box(doc,last,picture));Move(picture,b);Down();Move(picture,a);Up();
                Need((int)F(snap,"_textAnchor")==last&&(int)F(snap,"_textEnd")==first,"reverse range resize mismatch");
                Key("^c");ExpectText(expected,"reverse range after resize mismatch");
                Move(picture,new Point(picture.Width/2,95));doneRect=HoverRect(snap,"Close");Need(!doneRect.IsEmpty,"Done after resize missing");var finishLocation=snap.Location;Click(picture,Center(doneRect));
                Need(!(bool)F(snap,"_textSelectionActive")&&!snap.IsDisposed&&snap.Location==finishLocation&&picture.ContextMenuStrip==normalMenu,"hover Done closed/moved snap or failed to restore menu");
                Need(((ToolStripMenuItem)F(snap,"copyCtrlCToolStripMenuItem")).ShortcutKeys==custom,"original image shortcut not restored");
                Key("^+j");ExpectImage("normal custom Copy is not image"); var normalLocation=snap.Location; Move(picture,new Point(picture.Width/2,95));Down();Move(new Point(Cursor.Position.X+20,Cursor.Position.Y+15));Up();Need(snap.Location!=normalLocation,"normal image move did not resume");
                Console.WriteLine("PASS real doubleclick/range/menu-only/hover Copy and Done/custom-copy routes/cut guard/select-all/export/zoom/resize "+lang+" clipboard_verified="+clipAvailable);
                // Verify menu entry, effect and image replacement invalidation.
                // Default keyboard entry/toggle, including menu-open exit.
                Key("^+t");Wait(()=>!(bool)F(snap,"_textRecognitionRunning"),"default shortcut OCR timeout");Need((bool)F(snap,"_textSelectionActive"),"default shortcut entry failed");
                RightClick(picture,new Point(picture.Width/2,picture.Height/2));Need(textMenu.Visible,"popup before shortcut toggle missing");Key("^+t");Need(!(bool)F(snap,"_textSelectionActive")&&picture.ContextMenuStrip==normalMenu&&!snap.IsDisposed,"default toggle exit failed");
                var customToggle=Keys.Control|Keys.Shift|Keys.K;var toggleMap=Call(map,"WithKey",Enum.Parse(actType,"SelectText"),customToggle);
                SetP(settings,"WindowOperationShortcuts",Call(toggleMap,"Serialize"));mapType.GetMethod("CommitSettings",All).Invoke(null,null);
                Need(entry.ShortcutKeys==customToggle,"custom toggle accelerator not updated");Key("^+t");Need(!(bool)F(snap,"_textSelectionActive"),"old default toggle still active");
                Key("^+k");Wait(()=>!(bool)F(snap,"_textRecognitionRunning"),"custom shortcut OCR timeout");Need((bool)F(snap,"_textSelectionActive"),"custom toggle entry failed");
                RightClick(picture,new Point(picture.Width/2,picture.Height/2));ClickMenu(textMenu,textMenu.Items[3]);Need(!(bool)F(snap,"_textSelectionActive")&&!snap.IsDisposed&&picture.ContextMenuStrip==normalMenu,"menu exit failed");
                Key("^+k");Wait(()=>!(bool)F(snap,"_textRecognitionRunning"),"custom shortcut timeout");Key("^+k");Need(!(bool)F(snap,"_textSelectionActive"),"custom toggle exit failed");
                // Normal menu still contains the direct localized selection entry.
                RightClick(picture,new Point(picture.Width/2,picture.Height/2));Need(normalMenu.Visible&&!textMenu.Visible,"normal menu restore failed");ClickMenu(normalMenu,entry);
                Wait(()=>!(bool)F(snap,"_textRecognitionRunning"),"menu recognition timed out");
                Need((bool)F(snap,"_textSelectionActive"),"right click Select text did not enter");
                var effect=asm.GetType("Kiritori.Views.LiveCapture.LiveFrameEffect");
                Call(snap,"SetWholeImageEffect",Enum.Parse(effect,"Mosaic"),32);
                Need(!(bool)F(snap,"_textSelectionActive")&&F(snap,"_textSelection")==null&&picture.ContextMenuStrip==normalMenu,"mosaic kept stale text/menu");
                Call(snap,"SetImageAndResetZoom",Fixture(jp),null);Pump(120);
                Call(snap,"StartTextSelection");Need((bool)F(snap,"_textRecognitionRunning"),"pending OCR state absent");
                Need(picture.ContextMenuStrip==textMenu&&!textMenu.Items[0].Enabled&&!textMenu.Items[1].Enabled&&textMenu.Items[3].Enabled,"pending menu state wrong");
                // Cancel before pumping native OCR completion, through the toggle router.
                Need((bool)Call(snap,"TryHandleTextSelectionCommand",customToggle),"pending toggle not consumed");
                Wait(()=>!(bool)F(snap,"_textRecognitionRunning"),"cancellation not drained");
                Need(!(bool)F(snap,"_textSelectionActive")&&F(snap,"_textSelection")==null,"late OCR revived mode");
                Call(snap,"SetImageAndResetZoom",Fixture(jp,true),null);Pump(100);
                if(clipAvailable)Need(SetClip("blank-sentinel"),"clipboard changed state");
                DoubleClick(picture,new Point(picture.Width/2,95));Wait(()=>!(bool)F(snap,"_textRecognitionRunning"),"blank timeout");
                Need(!(bool)F(snap,"_textSelectionActive"),"blank recognition left mode");ExpectText("blank-sentinel","blank recognition overwrote clipboard");
                snap.Close();Pump(100);
                Console.WriteLine("PASS normal menu/direct entry/default+custom keyboard toggle/menu exit/pending cancellation/mosaic invalidation/blank image "+lang);
            }
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
