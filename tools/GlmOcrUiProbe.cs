using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class GlmOcrUiProbe
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static object F(object o,string n)=>o.GetType().GetField(n,All).GetValue(o);
    static void SetF(object o,string n,object v)=>o.GetType().GetField(n,All).SetValue(o,v);
    static void SetP(object o,string n,object v)=>o.GetType().GetProperty(n,All).SetValue(o,v);
    static void Need(bool b,string m){if(!b)throw new InvalidOperationException(m);}
    static void Pump(int ms){var w=Stopwatch.StartNew();while(w.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(8);}}
    static void Until(Func<bool> check,string why,int ms=150000){var w=Stopwatch.StartNew();while(!check()&&w.ElapsedMilliseconds<ms)Pump(20);Need(check(),why);}
    static IEnumerable<Control> Desc(Control root){yield return root;foreach(Control c in root.Controls)foreach(var q in Desc(c))yield return q;}
    static void Save(Form form,string path){using(var bmp=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bmp,new Rectangle(0,0,bmp.Width,bmp.Height));bmp.Save(path);}}
    [STAThread] static int Main(string[] a)
    {
        try
        {
            Need(a.Length==4&&Environment.MachineName.Equals("stampede",StringComparison.OrdinalIgnoreCase),"Dedicated test PC only");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var asm=Assembly.LoadFrom(Path.GetFullPath(a[0]));
            var module=asm.GetType("Kiritori.Services.Ocr.GlmOcrModule",true);
            string root=(string)module.GetProperty("ActiveDir",All).GetValue(null);
            Need(root.StartsWith(AppDomain.CurrentDomain.BaseDirectory,StringComparison.OrdinalIgnoreCase),"Unsafe QA storage");
            Need(!Directory.Exists(root),"Expected empty test fixture");
            var settings=asm.GetType("Kiritori.Properties.Settings").GetProperty("Default",All).GetValue(null);
            SetP(settings,"UICulture","en");SetP(settings,"UiTheme","Light");
            asm.GetType("Kiritori.Helpers.SR").GetMethod("SetCulture",All).Invoke(null,new object[]{"en"});
            var log=Activator.CreateInstance(asm.GetType("Kiritori.Services.Logging.LoggerOptions",true));
            log.GetType().GetField("Enabled").SetValue(log,false);
            asm.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{log});
            var history=asm.GetType("Kiritori.Services.History.HistoryEntry",true);
            var entry=Activator.CreateInstance(history);
            SetF(entry,"Path",Path.GetFullPath(a[2]));SetF(entry,"LoadedAt",DateTime.Now);
            using(var bmp=new Bitmap(a[2]))SetF(entry,"Resolution",bmp.Size);
            SetF(entry,"Description","previous text");
            var rows=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(history));rows.Add(entry);
            var method=asm.GetType("Kiritori.Services.History.HistoryBridge",true).GetMethod("SetProvider",All);
            var del=method.GetParameters()[0].ParameterType;
            method.Invoke(null,new object[]{Expression.Lambda(del,Expression.Convert(Expression.Constant(rows),del.GetMethod("Invoke").ReturnType)).Compile()});
            Directory.CreateDirectory(a[3]);
            using(var form=(Form)Activator.CreateInstance(asm.GetType("Kiritori.PrefForm",true)))
            {
                form.StartPosition=FormStartPosition.Manual;form.Location=new Point(30,30);form.Size=new Size(1000,790);form.Show();Pump(500);
                var tabs=(TabControl)F(form,"tabControl");tabs.SelectedTab=(TabPage)F(form,"tabExtensions");
                Until(()=>Desc(form).Any(c=>c.Name=="ModuleCard_ocr-glm"&&c.Visible),"GLM card unavailable",20000);
                var card=Desc(form).Single(c=>c.Name=="ModuleCard_ocr-glm");
                Need(Desc(card).OfType<Label>().Any(l=>l.Text.Contains("1.5 GB")&&l.Text.Contains("CPU")&&l.Text.Contains("line breaks")),"Required warnings missing");
                Need(Desc(card).OfType<Button>().Any(b=>b.Name=="ModuleAction_glmImport"&&b.Enabled),"Install unavailable");
                ((Task)module.GetMethod("InstallAsync",All).Invoke(null,new object[]{a[1]})).GetAwaiter().GetResult();
                form.GetType().GetMethod("RefreshEnhancedOcrCard",All).Invoke(form,null);
                Pump(300);Need(Desc(card).OfType<Label>().Any(l=>l.Text.StartsWith("Installed")),"Installed state missing");
                // Scroll optional card into view before capture.
                for(Control q=card.Parent;q!=null;q=q.Parent)if(q is ScrollableControl sc&&sc.AutoScroll)sc.ScrollControlIntoView(card);
                Pump(150);Save(form,Path.Combine(a[3],"glm-module-en.png"));
                tabs.SelectedTab=(TabPage)F(form,"tabHistory");
                Until(()=>F(form,"_lvHistory")!=null&&((ListView)F(form,"_lvHistory")).Items.Count==1,"History row unavailable",20000);
                var list=(ListView)F(form,"_lvHistory");list.Items[0].Selected=true;list.Items[0].Focused=true;list.Items[0].EnsureVisible();Pump(200);
                var row=list.Items[0];
                for(int pass=0;pass<2;pass++)
                {
                    bool preview=false;Exception failure=null;int mode=pass;
                    var menu=list.ContextMenuStrip;menu.Show(list,new Point(15,15));Pump(100);
                    var glm=menu.Items.OfType<ToolStripMenuItem>().Single(x=>x.Text=="Run with GLM-OCR (preview)");
                    Need(glm.Available&&glm.Enabled,"GLM action unavailable");
                    using(var timer=new System.Windows.Forms.Timer{Interval=120})
                    {
                        timer.Tick+=(s,e)=>
                        {
                            var dlg=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.Text=="GLM-OCR result (preview)");
                            if(dlg==null)return;
                            timer.Stop();
                            try{
                                Console.WriteLine("TRACE preview entered");Console.Out.Flush();
                                Save(dlg,Path.Combine(a[3],"glm-preview-observed.png"));
                                var result=Desc(dlg).OfType<RichTextBox>().Single();var text=result.Text;
                                Need(text.Contains("Windows OCR 123")&&text.Contains("https://example.org/a?b=12&c=3"),"Actual transcript missing");
                                Need((string)F(entry,"Description")=="previous text","Prior text changed before confirmation");
                                Need(result.Font.Name.IndexOf("Yu Gothic",StringComparison.OrdinalIgnoreCase)>=0,"Mixed Japanese OCR font not unified");
                                Save(dlg,Path.Combine(a[3],"glm-result-en.png"));
                                var button=Desc(dlg).OfType<Button>().Single(b=>b.Name==(mode==0?"ModuleAction_glmClose":"ModuleAction_glmUse"));
                                preview=true;button.PerformClick();
                            }catch(Exception ex){failure=ex;dlg.Close();}
                        };
                        Console.WriteLine("TRACE starting explicit CPU pass "+pass);Console.Out.Flush();
                        timer.Start();glm.DropDownItems.OfType<ToolStripMenuItem>().Single(x=>x.Text=="CPU (slow)").PerformClick();menu.Close();
                        Pump(100);
                        Need((bool)F(form,"_historyOcrBusy"),"Recognition busy state unavailable");
                        Console.WriteLine("TRACE busy caption="+((Button)F(form,"_historyRunOcr")).Text);Console.Out.Flush();
                        Until(()=>preview&&!(bool)F(form,"_historyOcrBusy")||failure!=null,"GLM preview completion timed out");
                        if(failure!=null)throw failure;
                    }
                    string after=(string)F(entry,"Description");
                    if(pass==0)Need(after=="previous text","Cancel overwrote prior OCR");
                    else Need(after.Contains("Windows OCR 123"),"Use result did not apply");
                    Need(ReferenceEquals(row,list.Items[0]),"History row replaced");
                }
                Console.WriteLine("PASS actual CPU preview on Stampede, cancel preserves old text, explicit apply updates existing row");
                tabs.SelectedTab=(TabPage)F(form,"tabExtensions");Pump(150);
                ((Task)module.GetMethod("UninstallAsync",All).Invoke(null,null)).GetAwaiter().GetResult();
                form.GetType().GetMethod("RefreshEnhancedOcrCard",All).Invoke(form,null);
                Need(Desc(card).OfType<Label>().Any(l=>l.Text.StartsWith("Not installed")),"Uninstall state missing");
                form.Close();Pump(100);
            }
            SetP(settings,"UICulture","ja");SetP(settings,"UiTheme","Dark");
            asm.GetType("Kiritori.Helpers.SR").GetMethod("SetCulture",All).Invoke(null,new object[]{"ja"});
            using(var ja=(Form)Activator.CreateInstance(asm.GetType("Kiritori.PrefForm",true)))
            {
                ja.StartPosition=FormStartPosition.Manual;ja.Location=new Point(30,30);ja.Size=new Size(1000,790);ja.Show();Pump(400);
                var tabs=(TabControl)F(ja,"tabControl");tabs.SelectedTab=(TabPage)F(ja,"tabExtensions");
                Until(()=>Desc(ja).Any(c=>c.Name=="ModuleCard_ocr-glm"&&c.Visible),"Japanese module card unavailable",20000);
                var card=Desc(ja).Single(c=>c.Name=="ModuleCard_ocr-glm");
                Need(Desc(card).OfType<Label>().Any(l=>l.Text.Contains("1.5GB")&&l.Text.Contains("CPU")&&l.Text.Contains("改行")),"Japanese warning incomplete");
                for(Control q=card.Parent;q!=null;q=q.Parent)if(q is ScrollableControl sc&&sc.AutoScroll)sc.ScrollControlIntoView(card);
                Pump(200);Save(ja,Path.Combine(a[3],"glm-module-ja.png"));
                ja.Close();Pump(100);
            }
            Console.WriteLine("PASS Japanese warning and mixed OCR font");
            return 0;
        }catch(Exception ex){Console.WriteLine("FAIL "+ex.GetBaseException());return 1;}
    }
}
