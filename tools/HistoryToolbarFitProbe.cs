using System;
using System.Configuration;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class HistoryToolbarFitProbe
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static Type formType;
    static object Field(object o,string n) => formType.GetField(n,All).GetValue(o);
    static object Call(object o,string n,params object[] a) => formType.GetMethod(n,All).Invoke(o,a);
    static void Need(bool result,string message){ if(!result) throw new InvalidOperationException(message); }
    static Control Host(ComboBox c) => c.Parent != null && c.Parent.GetType().Name=="SettingsFieldFrame" ? c.Parent :
        c.Parent?.Parent != null && c.Parent.Parent.GetType().Name=="SettingsFieldFrame" ? c.Parent.Parent : c;
    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct ComboInfo { public int Size; public NativeRect Item, Button; public uint State; public IntPtr Combo, ItemHandle, List; }
    [DllImport("user32.dll")] static extern bool GetComboBoxInfo(IntPtr hwnd, ref ComboInfo info);
    static void InspectNative(ComboBox combo)
    {
        var handle=combo.Handle;
        var info=new ComboInfo{Size=Marshal.SizeOf(typeof(ComboInfo))};
        Need(GetComboBoxInfo(handle,ref info),"GetComboBoxInfo failed");
        using(var g=combo.CreateGraphics())
        {
            var flags=TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix;
            int text=combo.Items.Cast<object>().Max(i=>TextRenderer.MeasureText(g,combo.GetItemText(i),combo.Font,Size.Empty,flags).Width);
            var editWidth=info.Item.Right-info.Item.Left;
            var inner=editWidth-2*(int)Math.Round(4*Host(combo).DeviceDpi/96f);
            Need(inner>=text+Math.Max(1,(int)Math.Round(4*Host(combo).DeviceDpi/96f)), "Native edit rect clips selected text: "+combo.Text+" inner="+inner+" measure="+text);
            Console.WriteLine("NATIVE {0} host={1} combo={2} rcItem={3} inner={4} Measure(default padding)={5} viewport={6} dpi={7}",
                combo.Text,Host(combo).Width,combo.Width,editWidth,inner,text,combo.Parent.ClientSize.Width,combo.DeviceDpi);
        }
    }

    static int Longest(ComboBox c)
    {
        var flags=TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix;
        using(var g=c.IsHandleCreated?c.CreateGraphics():null)
            return c.Items.Cast<object>().Max(i=>g==null ? TextRenderer.MeasureText(c.GetItemText(i),c.Font,Size.Empty,flags).Width :
                TextRenderer.MeasureText(g,c.GetItemText(i),c.Font,Size.Empty,flags).Width);
    }
    static void Verify(ComboBox c, bool narrow)
    {
        var host=Host(c);
        int desired=Longest(c)+(int)Math.Ceiling(42*Math.Max(96,c.DeviceDpi)/96d);
        Need(host.GetType().Name=="SettingsFieldFrame","Native combo lost wrapper");
        if(!narrow) Need(host.Width>=desired-1,"Longest label clipped "+c.Text+" : "+host.Width+" < "+desired);
        Need(c.DropDownWidth>=desired,"Native popup clipped "+c.Text);
        Need(c.Items.Count>=2 && c.SelectedIndex>=0,"Selection lost");
    }

    static void SetActionState(Button b, string property, bool value)
    {
        b.GetType().GetProperty(property,All).SetValue(b,value,null);
    }

    static void VerifyActionFace(Button b, Color fill, Color fore, string state, bool transition=false)
    {
        if(!transition)
        {
            Need(b.BackColor.ToArgb()==fill.ToArgb() && b.ForeColor.ToArgb()==fore.ToArgb(),state+" semantic pair");
            Need(b.FlatAppearance.BorderColor.ToArgb()==fore.ToArgb(),state+" contrasting border");
        }
        using(var bitmap=new Bitmap(b.Width,b.Height))
        using(var g=Graphics.FromImage(bitmap))
        using(var paint=new PaintEventArgs(g,b.ClientRectangle))
        {
            b.GetType().GetMethod("OnPaint",All).Invoke(b,new object[]{paint});
            Need(bitmap.GetPixel(8,8).ToArgb()==fill.ToArgb(),state+" painted fill");
            Need(bitmap.GetPixel(8,1).ToArgb()==fore.ToArgb(),state+" painted border");
            bool glyph=false;
            for(int y=7;y<b.Height-7&&!glyph;y++)
                for(int x=b.Width/4;x<b.Width*3/4;x++)
                {
                    var pixel=bitmap.GetPixel(x,y);
                    if(Math.Abs(pixel.R-fore.R)+Math.Abs(pixel.G-fore.G)+Math.Abs(pixel.B-fore.B)<=30){glyph=true;break;}
                }
            Need(glyph,state+" painted readable caption");
        }
        Console.WriteLine("PASS custom HC action face "+state+" fill="+fill.ToArgb().ToString("X8")+" fg="+fore.ToArgb().ToString("X8"));
    }

    static void VerifyCustomContrastActions(Button actualList, Button actualGrid)
    {
        // .NET Framework's process-local KnownColorTable cache only. Never call
        // SetSysColors, set registry values, or modify the desktop's theme.
        var cacheField=typeof(Color).Assembly.GetType("System.Drawing.KnownColorTable").GetField("colorTable",All);
        Need(cacheField!=null,"Unsupported .NET known-color cache fixture");
        var initialize=SystemColors.Control.ToArgb();
        var colors=(int[])cacheField.GetValue(null);
        Need(colors!=null,"Known-color cache not initialized");
        var original=(int[])colors.Clone();
        try
        {
            colors[(int)KnownColor.Control]=Color.FromArgb(5,20,45).ToArgb();
            colors[(int)KnownColor.ControlText]=Color.FromArgb(245,250,255).ToArgb();
            colors[(int)KnownColor.Window]=Color.FromArgb(250,245,230).ToArgb();
            colors[(int)KnownColor.WindowText]=Color.FromArgb(12,12,12).ToArgb();
            colors[(int)KnownColor.Highlight]=Color.FromArgb(255,220,20).ToArgb();
            colors[(int)KnownColor.HighlightText]=Color.FromArgb(10,15,20).ToArgb();
            colors[(int)KnownColor.GrayText]=Color.FromArgb(150,170,190).ToArgb();
            Need(SystemColors.Control.ToArgb()==Color.FromArgb(5,20,45).ToArgb() &&
                SystemColors.ControlText.ToArgb()!=SystemColors.WindowText.ToArgb(),"Custom contrast palette not applied");
            SetActionState(actualList,"SelectedAction",false);
            SetActionState(actualGrid,"SelectedAction",true);
            Need(actualList.BackColor.ToArgb()==SystemColors.Control.ToArgb()&&actualList.ForeColor.ToArgb()==SystemColors.ControlText.ToArgb(),"Custom HC actual list pairing");
            Need(actualGrid.BackColor.ToArgb()==SystemColors.Highlight.ToArgb()&&actualGrid.ForeColor.ToArgb()==SystemColors.HighlightText.ToArgb(),"Custom HC actual grid pairing");
            using(var b=(Button)Activator.CreateInstance(actualList.GetType(),true))
            {
                b.Size=new Size(180,42);b.Text="Kiritori";
                VerifyActionFace(b,SystemColors.Control,SystemColors.ControlText,"neutral");
                SetActionState(b,"OutlineAction",true);
                VerifyActionFace(b,SystemColors.Window,SystemColors.WindowText,"outline");
                SetActionState(b,"OutlineAction",false);SetActionState(b,"SelectedAction",true);
                VerifyActionFace(b,SystemColors.Highlight,SystemColors.HighlightText,"selected");
                SetActionState(b,"SelectedAction",false);SetActionState(b,"PrimaryAction",true);
                VerifyActionFace(b,SystemColors.Highlight,SystemColors.HighlightText,"primary");
                SetActionState(b,"PrimaryAction",false);
                b.GetType().GetField("_hover",All).SetValue(b,true);
                VerifyActionFace(b,SystemColors.Highlight,SystemColors.HighlightText,"hover",true);
                b.GetType().GetField("_hover",All).SetValue(b,false);
                b.GetType().GetField("_keyDown",All).SetValue(b,true);
                VerifyActionFace(b,SystemColors.Highlight,SystemColors.HighlightText,"pressed",true);
                b.GetType().GetField("_keyDown",All).SetValue(b,false);
                b.Enabled=false;
                VerifyActionFace(b,SystemColors.Control,SystemColors.GrayText,"disabled");
            }
        }
        finally {Array.Copy(original,colors,colors.Length);}
        Need(SystemColors.Control.ToArgb()==original[(int)KnownColor.Control],"Custom contrast palette not restored");
    }
    [STAThread] static int Main(string[] args)
    {
        try
        {
            Need(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath
                .IndexOf("HistoryToolbarFitProbe",StringComparison.OrdinalIgnoreCase)>=0,"Unsafe config");
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);

            var asm=Assembly.LoadFrom(args[0]);
            var opts=Activator.CreateInstance(asm.GetType("Kiritori.Services.Logging.LoggerOptions",true));
            opts.GetType().GetField("Enabled").SetValue(opts,false);
            asm.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure").Invoke(null,new[]{opts});
            var sr=asm.GetType("Kiritori.Helpers.SR",true);
            var culture=sr.GetMethod("SetCulture",All);
            culture.Invoke(null,new object[]{"en-US"});
            formType=asm.GetType("Kiritori.PrefForm",true);
            using(var f=(Form)Activator.CreateInstance(formType))
            {
                Call(f,"BuildHistoryTab");
                Call(f,"StyleSettingsPage",Field(f,"tabHistory"));
                var heading=(Label)Field(f,"_pageTitle");
                Need(!heading.UseMnemonic,"English ampersand interpreted as mnemonic");
                var sort=(ComboBox)Field(f,"_cboSort"); var order=(ComboBox)Field(f,"_cboOrder");
                var toolbar=(FlowLayoutPanel)Field(f,"_historyToolbar");
                toolbar.Dock=DockStyle.None; toolbar.AutoSize=false; toolbar.Size=new Size(720,120);
                Call(f,"UpdateHistoryToolbarTexts"); toolbar.PerformLayout();
                Verify(sort,false);Verify(order,false);InspectNative(sort);InspectNative(order);
                int originalSort=sort.SelectedIndex, originalOrder=order.SelectedIndex;
                Console.WriteLine("PASS EN native combo fit, sort="+Host(sort).Width+", order="+Host(order).Width);
                culture.Invoke(null,new object[]{"ja-JP"});Call(f,"UpdateHistoryToolbarTexts");toolbar.PerformLayout();
                Verify(sort,false);Verify(order,false);InspectNative(sort);InspectNative(order);
                Need(sort.SelectedIndex==originalSort&&order.SelectedIndex==originalOrder,"Localization lost sort selection");
                Console.WriteLine("PASS JA dynamic localized fit, sort="+Host(sort).Width+", order="+Host(order).Width);
                culture.Invoke(null,new object[]{"en-US"});Call(f,"UpdateHistoryToolbarTexts");toolbar.PerformLayout();
                using(var font=new Font(sort.Font.FontFamily,sort.Font.Size+5))
                {
                    sort.Font=font;order.Font=font;toolbar.PerformLayout();
                    Verify(sort,false);Verify(order,false);InspectNative(sort);InspectNative(order);
                    Console.WriteLine("PASS larger font measured, sort="+Host(sort).Width+", order="+Host(order).Width);
                    toolbar.Size=new Size(210,260);toolbar.PerformLayout();
                    Verify(sort,true);Verify(order,true);
                    var sh=Host(sort);var oh=Host(order);
                    Need(sh.Width<=toolbar.ClientSize.Width-toolbar.Padding.Horizontal-sh.Margin.Horizontal,"Narrow sort overflows host");
                    Need(oh.Width<=toolbar.ClientSize.Width-toolbar.Padding.Horizontal-oh.Margin.Horizontal,"Narrow order overflows host");
                    Need(sh.Top!=oh.Top,"Native combo controls did not wrap");
                    var listButton=(Button)Field(f,"_historyListToggle"); var gridButton=(Button)Field(f,"_historyGridToggle");
                    Need(ReferenceEquals(listButton.Parent,gridButton.Parent)&&listButton.Top==gridButton.Top,"List/Grid pair wrapped separately");
                    Console.WriteLine("PASS narrow flow wrap and popup full width");
                    toolbar.Size=new Size(720,120);toolbar.PerformLayout();Verify(sort,false);Verify(order,false);InspectNative(sort);InspectNative(order);
                    sort.Font=f.Font;order.Font=f.Font;
                }
                // Test the app's High Contrast path using only this probe process's
                // .NET Framework cache. Never change the Windows user's setting.
                bool hcBefore=SystemInformation.HighContrast;
                var hcField=typeof(SystemInformation).GetField("highContrast",All);
                var dirtyField=typeof(SystemInformation).GetField("systemEventsDirty",All);
                Need(hcField!=null&&dirtyField!=null,"Unsupported .NET High Contrast cache for fixture");
                object oldHc=hcField.GetValue(null),oldDirty=dirtyField.GetValue(null);
                try
                {
                    hcField.SetValue(null,true);dirtyField.SetValue(null,false);
                    Need(SystemInformation.HighContrast,"Failed to isolate HC fixture");
                    var frame=Host(sort);
                    frame.GetType().GetMethod("RefreshTheme",All).Invoke(frame,null);
                    Need(sort.Left==0 && sort.Top==0,"High Contrast combo remains clipped");
                    Need(((Color)formType.GetProperty("_historyCardBackColor",All).GetValue(f)).ToArgb()==SystemColors.Window.ToArgb(),"Gallery HC Window");
                    Need(((Color)formType.GetProperty("_historyCardSelectedColor",All).GetValue(f)).ToArgb()==SystemColors.Highlight.ToArgb(),"Gallery HC Highlight");
                    Need(((Color)formType.GetProperty("_historyMutedTextColor",All).GetValue(f)).ToArgb()==SystemColors.WindowText.ToArgb(),"Gallery HC normal metadata text");
                    var lv=(ListView)Field(f,"_lvHistory");
                    var item=new ListViewItem("Fixture");
                    lv.Items.Add(item);
                    var nativeHandle=lv.Handle;
                    formType.GetField("_historyGridMode",All).SetValue(f,true);
                    foreach(bool selected in new[]{false,true})
                    {
                        item.Selected=selected;
                        Need(item.Selected==selected,"Native selection fixture");
                        using(var bitmap=new Bitmap(240,110))
                        using(var g=Graphics.FromImage(bitmap))
                        {
                            var bounds=new Rectangle(Point.Empty,bitmap.Size);
                            Call(f,"LvHistory_DrawItem",lv,new DrawListViewItemEventArgs(g,item,bounds,0,selected?ListViewItemStates.Selected:0));
                            Need(bitmap.GetPixel(175,80).ToArgb()==(selected?SystemColors.Highlight:SystemColors.Window).ToArgb(),"Gallery HC actual card pixels");
                        }
                    }
                    lv.Items.Clear();
                    var grid=(Button)Field(f,"_historyGridToggle");var list=(Button)Field(f,"_historyListToggle");
                    foreach(var gallery in new[]{false,true})
                    {
                        formType.GetField("_historyGridMode",All).SetValue(f,gallery);
                        Call(f,"UpdateHistoryViewButtons");
                        var selected=gallery?grid:list;var normal=gallery?list:grid;
                        Need(selected.BackColor.ToArgb()==SystemColors.Highlight.ToArgb()&&selected.ForeColor.ToArgb()==SystemColors.HighlightText.ToArgb(),"HC selected toggle unreadable");
                        Need(normal.BackColor.ToArgb()==SystemColors.Control.ToArgb()&&normal.ForeColor.ToArgb()==SystemColors.ControlText.ToArgb(),"HC normal toggle unreadable");
                    }
                    VerifyCustomContrastActions(list,grid);
                    hcField.SetValue(null,false);dirtyField.SetValue(null,false);
                    Need(!SystemInformation.HighContrast,"Failed to restore local HC fixture");
                    frame.GetType().GetMethod("RefreshTheme",All).Invoke(frame,null);
                    Need(sort.Left<0 && sort.Top<0,"Normal theme combo clipping not restored");
                    Console.WriteLine("PASS simulated HC gallery palette, selected List/Grid colors, combo clip toggle (process-only)");
                }
                finally {hcField.SetValue(null,oldHc);dirtyField.SetValue(null,oldDirty);}
                Need(SystemInformation.HighContrast==hcBefore,"Probe cache not restored");
                Need(!f.Visible,"Unexpected visible user desktop");
            }
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
    }
}