using System;
using System.Collections;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

internal static class AnnotationPaletteReviewProbe
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    static object F(object o,string n)=>o.GetType().GetField(n,All).GetValue(o);
    static object M(object o,string n,params object[] args)=>o.GetType().GetMethod(n,All).Invoke(o,args);
    static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    static void Pump(int ms){var end=DateTime.UtcNow.AddMilliseconds(ms);while(DateTime.UtcNow<end){Application.DoEvents();Thread.Sleep(1);}}
    static void Save(Form snap,Form palette,string path,Control popup=null)
    {
        var union=Rectangle.Union(snap.Bounds,palette.Bounds); if(popup!=null)union=Rectangle.Union(union,popup.Bounds);
        using(var output=new Bitmap(union.Width+24,union.Height+24))
        using(var g=Graphics.FromImage(output))
        {
            g.Clear(Color.FromArgb(224,228,234));
            foreach(var form in popup==null?new Control[]{snap,palette}:new Control[]{snap,palette,popup})
            using(var image=new Bitmap(form.Width,form.Height))
            {
                form.DrawToBitmap(image,new Rectangle(0,0,image.Width,image.Height));
                var clip=g.Save();
                if(form.Region!=null)
                {
                    using(var region=form.Region.Clone()){region.Translate(form.Left-union.Left+12,form.Top-union.Top+12);g.SetClip(region,System.Drawing.Drawing2D.CombineMode.Intersect);}
                }
                g.DrawImageUnscaled(image,form.Left-union.Left+12,form.Top-union.Top+12);
                g.Restore(clip);
            }
            output.Save(path,System.Drawing.Imaging.ImageFormat.Png);
        }
    }
    static void Draw(Form snap, params Point[] points)
    {
        var picture=(PictureBox)F(snap,"pictureBox1");
        var args=new object[]{Rectangle.Empty,null};
        Need((bool)M(snap,"TryGetDisplayImageRect",args),"No display rect");
        var rect=(Rectangle)args[0];
        var mapped=points.Select(p=>new Point(rect.Left+(int)Math.Round(p.X*rect.Width/560d),rect.Top+(int)Math.Round(p.Y*rect.Height/300d))).ToArray();
        M(snap,"HandleAnnotationMouseDown",picture,new MouseEventArgs(MouseButtons.Left,1,mapped[0].X,mapped[0].Y,0));
        foreach(var p in mapped.Skip(1).Take(mapped.Length-2))
            M(snap,"HandleAnnotationMouseMove",picture,new MouseEventArgs(MouseButtons.Left,0,p.X,p.Y,0));
        var last=mapped[mapped.Length-1];
        M(snap,"HandleAnnotationMouseUp",picture,new MouseEventArgs(MouseButtons.Left,1,last.X,last.Y,0));
    }
    static Bitmap Demo()
    {
        var img=new Bitmap(560,300);
        using(var g=Graphics.FromImage(img))
        using(var title=new Font("Segoe UI",17,FontStyle.Bold))
        using(var body=new Font("Segoe UI",13))
        using(var navy=new SolidBrush(Color.FromArgb(28,42,70)))
        {
            g.Clear(Color.FromArgb(245,247,250));g.FillRectangle(navy,0,0,560,52);
            g.DrawString("Demo - review request",title,Brushes.White,18,10);
            g.FillRectangle(Brushes.White,18,68,524,212);
            g.DrawString("Attachment preview",title,Brushes.Black,34,82);
            g.DrawString("Check the selected file and confirm the result.",body,Brushes.DimGray,34,124);
            g.FillRectangle(Brushes.LightSteelBlue,34,167,254,62);
            g.DrawString("report-example.csv",body,Brushes.Black,46,184);
            g.FillRectangle(Brushes.SteelBlue,388,233,130,34);
            g.DrawString("Open",body,Brushes.White,428,238);
        }
        return img;
    }
    [STAThread] static int Main(string[] args)
    {
        Console.SetOut(new StreamWriter(args[2]){AutoFlush=true});Console.SetError(Console.Out);
        try
        {
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var a=Assembly.LoadFrom(args[0]);var t=a.GetType("Kiritori.SnapWindow",true);var et=t.GetNestedType("AnnotationTool",All);
            var sr=a.GetType("Kiritori.Helpers.SR",true).GetMethod("SetCulture",All);
            sr.Invoke(null,new object[]{"ja"});
            Directory.CreateDirectory(args[1]);
            using(var snap=(Form)Activator.CreateInstance(t,new object[]{null}))
            {
                snap.StartPosition=FormStartPosition.Manual;
                var area=Screen.PrimaryScreen.WorkingArea;
                snap.Location=new Point(area.Left+50,area.Top+50);
                M(snap,"SetImageAndResetZoom",Demo(),null);snap.Show();Pump(100);
                var before=snap.ClientSize;M(snap,"EnterAnnotationMode");Pump(100);
                var palette=(Form)F(snap,"_annotationPalette");
                Need(palette.Visible&&palette.Owner==snap&&!palette.ShowInTaskbar&&palette.FormBorderStyle==FormBorderStyle.None,
                    "Owned borderless palette missing");
                Need(before==snap.ClientSize&&!snap.Bounds.IntersectsWith(palette.Bounds)&&area.Contains(palette.Bounds),"Palette overlaps or resizes capture");
                var rows=(FlowLayoutPanel[])F(snap,"_annotationPaletteRows");
                Need(rows.Length==2&&rows[0].Bottom<rows[1].Top,"Expected two rows");
                var choices=(RadioButton[])F(snap,"_annotationToolButtons");
                Need(choices.Length==4,"Expected four primary tools");
                foreach(var row in rows)foreach(Control c in row.Controls)
                    Need(row.ClientRectangle.Contains(c.Bounds),"Clipped "+c.Name+" "+c.Bounds+" row="+row.ClientRectangle);
                var picker=(Button)F(snap,"_annotationToolPickerButton");
                var menu=(ContextMenuStrip)F(snap,"_annotationToolPickerMenu");
                foreach(var name in new[]{"Ellipse","Pen","Highlighter","Step","Mosaic"})
                {
                    picker.PerformClick();Pump(20);
                    var item=(ToolStripMenuItem)menu.Items["Annotation."+name];
                    Need(item!=null&&item.Available,"Missing tool "+name);
                    item.PerformClick();menu.Hide();Pump(20);
                    Need(F(snap,"_annotationTool").ToString()==name&&picker.AccessibleName.Contains(item.Text),"Picker state stale "+name);
                    var style=(Control)F(snap,"_annotationStyleButton");
                    var width=(NumericUpDown)F(snap,"_annotationWidthInput");
                    Need(style.Enabled==(name=="Ellipse"||name=="Mosaic"),"Wrong style control "+name);
                    Need(width.Enabled==(name!="Mosaic"),"Wrong width control "+name);
                }
                M(snap,"SetAnnotationTool",Enum.Parse(et,"Rectangle"));
                M(snap,"SetAnnotationColor",Color.OrangeRed,Color.FromArgb(25,Color.OrangeRed));
                var rect=M(snap,"CreateAnnotationShape",Enum.Parse(et,"Rectangle"),new Point(28,157),new Point(300,239));
                M(snap,"FinalizeCreatedAnnotation",rect);
                M(snap,"SetAnnotationTool",Enum.Parse(et,"Arrow"));
                var arrow=M(snap,"CreateAnnotationShape",Enum.Parse(et,"Arrow"),new Point(404,160),new Point(290,198));
                M(snap,"FinalizeCreatedAnnotation",arrow);Pump(50);
                Save(snap,palette,Path.Combine(args[1],"annotation-palette-ja.png"));
                M(snap,"SetAnnotationTool",Enum.Parse(et,"Highlighter"));
                M(snap,"SetAnnotationColor",Color.Gold,Color.FromArgb(48,Color.Gold));
                ((NumericUpDown)F(snap,"_annotationWidthInput")).Value=16;
                Draw(snap,new Point(38,137),new Point(95,137),new Point(172,138),new Point(240,137),new Point(335,137));
                M(snap,"SetAnnotationTool",Enum.Parse(et,"Ellipse"));
                M(snap,"SetAnnotationColor",Color.DodgerBlue,Color.FromArgb(25,Color.DodgerBlue));
                ((NumericUpDown)F(snap,"_annotationWidthInput")).Value=3;
                Draw(snap,new Point(380,219),new Point(449,239),new Point(526,272));
                M(snap,"SetAnnotationTool",Enum.Parse(et,"Pen"));
                M(snap,"SetAnnotationColor",Color.SeaGreen,Color.FromArgb(25,Color.SeaGreen));
                Draw(snap,new Point(326,187),new Point(334,197),new Point(348,181),new Point(357,169));
                M(snap,"SetAnnotationTool",Enum.Parse(et,"Highlighter"));
                M(snap,"SetAnnotationColor",Color.Gold,Color.FromArgb(48,Color.Gold));
                var numeric=(NumericUpDown)F(snap,"_annotationWidthInput");
                numeric.Value=16;Pump(50);
                Need(numeric.Enabled&&!numeric.ReadOnly,"Width input disabled/read-only");
                Console.WriteLine("Width input: enabled="+numeric.Enabled+" ForeColor="+numeric.ForeColor+" children="+string.Join(",",numeric.Controls.Cast<Control>().Select(c=>c.GetType().Name+":"+c.Enabled+":"+c.ForeColor)));
                Save(snap,palette,Path.Combine(args[1],"annotation-palette-secondary-ja.png"));
                picker.PerformClick();Pump(50);Save(snap,palette,Path.Combine(args[1],"annotation-palette-picker-ja.png"),menu);menu.Hide();
                sr.Invoke(null,new object[]{"en"});Pump(100);
                Need(picker.AccessibleName.Contains("Highlighter"),"Locale picker not updated");
                Save(snap,palette,Path.Combine(args[1],"annotation-palette-en.png"));
                var overflow=(Button)F(snap,"_annotationClearButton");overflow.PerformClick();Pump(20);
                var clear=(ToolStripMenuItem)F(snap,"_annotationClearOverflowItem");
                Need(clear.Enabled,"Clear unavailable");clear.PerformClick();((ContextMenuStrip)F(snap,"_annotationOverflowMenu")).Hide();
                Need(((IList)F(snap,"_annotations")).Count==0,"Overflow clear failed");
                ((Button)F(snap,"_annotationUndoButton")).PerformClick();
                Need(((IList)F(snap,"_annotations")).Count==5,"Undo clear failed");
                M(snap,"LayoutAnnotationPaletteForArea",new Size(260,136),96);Pump(40);
                Need(palette.AutoScroll&&palette.VerticalScroll.Visible&&!palette.HorizontalScroll.Visible,"Narrow short palette scrollbars invalid");
                foreach(var row in rows)foreach(Control c in row.Controls)
                    Need(row.ClientRectangle.Contains(c.Bounds),"Narrow clipped "+c.Name+" "+c.Bounds+" row="+row.ClientRectangle);
                Need(rows.All(row=>row.Right<=palette.ClientSize.Width),"Narrow row extends into scrollbar");
                M(snap,"LayoutAnnotationPaletteForArea",area.Size,96);Pump(40);
                Console.WriteLine("Restored: AutoScroll="+palette.AutoScroll+" V="+palette.VerticalScroll.Visible+" H="+palette.HorizontalScroll.Visible+" client="+palette.ClientSize+" size="+palette.Size+" rows="+string.Join(",",rows.Select(r=>r.Bounds))); Need(!palette.AutoScroll&&!palette.VerticalScroll.Visible&&!palette.HorizontalScroll.Visible,"Scrollbars retained after restoring work area");
                var prior=palette.Location;snap.Left+=20;Pump(40);
                Need(prior!=palette.Location&&before==snap.ClientSize,"Palette did not follow owner");
                ((Button)F(snap,"_annotationDoneButton")).PerformClick();Pump(20);
                                Need(!palette.Visible&&!(bool)F(snap,"_annotationMode"),"Done failed");
                foreach(var origin in new[]{snap,palette})
                {
                    M(snap,"EnterAnnotationMode");Pump(30);
                    var cmd=new object[]{Message.Create(origin.Handle,0,IntPtr.Zero,IntPtr.Zero),Keys.Escape};
                    Need((bool)M(origin,"ProcessCmdKey",cmd),"Escape not handled");
                    Pump(30);
                    Need(snap.Visible&&!snap.IsDisposed&&!palette.Visible&&!(bool)F(snap,"_annotationMode")
                        &&((IList)F(snap,"_annotations")).Count==5,"Escape closed capture or lost annotations");
                }
                Console.WriteLine("PASS palette geometry, 4+5 picker, contextual controls, JA/EN, overflow Clear undo, owned placement, narrow-short scrollbar, Done and Esc");
                Console.WriteLine("Palette client="+palette.ClientSize+" area="+area);
            }
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
    }
}





