using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Configuration;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class PrefTabPerfProbe
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, int flags);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    delegate bool EnumWindowsCallback(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread,EnumWindowsCallback callback,IntPtr arg);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,System.Text.StringBuilder text,int max);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,uint cmd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    const BindingFlags All = BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static int layouts, historyReads;
    static readonly HashSet<Control> tracked=new HashSet<Control>();
    static object Field(object o,string n)=>o.GetType().GetField(n,All)?.GetValue(o);
    static void Set(object o,string n,object v)=>o.GetType().GetField(n,All).SetValue(o,v);
    static void WaitReady(Form form, TabPage page)
    {
        var watch=Stopwatch.StartNew();
        while(!Ready(form,page)&&watch.ElapsedMilliseconds<10000)Pump(15);
        if(!Ready(form,page))throw new Exception("Not ready "+TabKey(form,page));
    }
    static void Track(Control c)
    {
        if(!tracked.Add(c))return;
        c.Layout+=(s,e)=>layouts++;
        c.ControlAdded+=(s,e)=>Track(e.Control);
        foreach(Control child in c.Controls)Track(child);
    }
    static void Pump(int ms)
    {
        var w=Stopwatch.StartNew();
        while(w.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(1);}
    }
    static bool Ready(Form f,TabPage page)
    {
        string flag=null;
        switch(page.Name)
        {
            default: break;
        }
        // TabPage.Name may be empty; compare to the actual private fields.
        foreach(var k in new[]{"Advanced","Extensions","Capture","Appearance","Recording","Shortcuts","History"})
            if(ReferenceEquals(page,Field(f,"tab"+k)))flag="_"+char.ToLowerInvariant(k[0])+k.Substring(1)+"Built";
        if(flag!=null && !(bool)Field(f,flag))return false;
        foreach(var pair in new[]{new[]{"tabHistory","_historyActivated"},new[]{"tabExtensions","_extensionsActivated"},new[]{"tabAdvanced","_advancedActivated"}})
            if(ReferenceEquals(page,Field(f,pair[0])) && !(bool)Field(f,pair[1])) return false;
        return !page.Controls.Cast<Control>().Any(c=>(string)(c.Tag as string)=="_loadingOverlay");
    }
    static object GetHistory(object list){historyReads++;return list;}
    static Color HistoryFixtureColor(int i)=>Color.FromArgb(48+(i*47)%170,55+(i*29)%160,65+(i*71)%150);
    static void Seed(Assembly a,string dir)
    {
        var history=a.GetType("Kiritori.Services.History.HistoryEntry",true);
        var bridge=a.GetType("Kiritori.Services.History.HistoryBridge",true);
        var rows=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(history));
        Directory.CreateDirectory(dir);
        for(int i=0;i<100;i++)
        {
            string path=Path.Combine(dir,"synthetic-"+i.ToString("000")+".png");
            // Distinct synthetic screenshots with identifiable colors and
            // dimensions; no actual user data, files or clipboard.
            var size=i<3?new Size(3840,2160):new Size(640,360);
            using(var bmp=new Bitmap(size.Width,size.Height))
            {
                using(var g=Graphics.FromImage(bmp))
                {
                    Color color=HistoryFixtureColor(i);
                    g.Clear(color);
                    using(var b=new SolidBrush(Color.FromArgb(245,248,252))) g.FillRectangle(b,48,48,size.Width-96,size.Height-96);
                    using(var b=new SolidBrush(Color.FromArgb(22,35,51))) g.FillRectangle(b,48,48,size.Width-96,38);
                    using(var f=new Font("Segoe UI",22f,FontStyle.Bold))
                    using(var b=new SolidBrush(Color.White)) g.DrawString("Kiritori QA #"+i.ToString("000"),f,b,56,49);
                    for(int j=0;j<6;j++)
                    {
                        using(var b=new SolidBrush(color)) g.FillRectangle(b,50+j*78,size.Height-90-j*24,48,50+j*24);
                    }
                    using(var f=new Font("Segoe UI",18f))
                    using(var b=new SolidBrush(Color.FromArgb(35,46,66))) g.DrawString("Synthetic capture "+i+" / OCR sample",f,b,56,96);
                }
                bmp.Save(path,System.Drawing.Imaging.ImageFormat.Png);
            }
            var entry=Activator.CreateInstance(history);
            Set(entry,"Path",path);Set(entry,"LoadedAt",DateTime.Now.AddMinutes(-i*3));Set(entry,"Resolution",size);
            Set(entry,"Description",i%3==0?"":("synthetic "+i+"\r\nSample extracted text / OCR"));
            rows.Add(entry);
        }
        var method=bridge.GetMethod("SetProvider",All);
        var delegateType=method.GetParameters()[0].ParameterType;
        var returnType=delegateType.GetMethod("Invoke").ReturnType;
        var get=typeof(PrefTabPerfProbe).GetMethod("GetHistory",All);
        var lambda=Expression.Lambda(delegateType,Expression.Convert(Expression.Call(get,Expression.Constant(rows,typeof(object))),returnType)).Compile();
        method.Invoke(null,new object[]{lambda});
        var buffer=a.GetType("Kiritori.Services.Logging.LogViewSharedBuffer",true);
        var add=buffer.GetMethod("Add",All);var info=Enum.Parse(add.GetParameters()[1].ParameterType,"Info");
        for(int i=0;i<1200;i++)add.Invoke(null,new object[]{DateTime.UtcNow.AddSeconds(-i),info,"synthetic log "+i});
    }
    static object assemblySettings(Assembly a)=>a.GetType("Kiritori.Properties.Settings",true).GetProperty("Default",All).GetValue(null,null);
    static string TabKey(Form f,TabPage p)
    {
        foreach(var n in new[]{"General","Capture","Appearance","Recording","Shortcuts","History","Extensions","Updates","Advanced","Logs"})if(ReferenceEquals(p,Field(f,"tab"+n)))return n;
        return p.Text;
    }
    static void Geometry(Form f, TabPage page, string label)
    {
        var groups = page.Controls.Cast<Control>().SelectMany(root => root.Controls.Cast<Control>()).OfType<GroupBox>().ToList();
        Console.WriteLine("GEOMETRY,"+label+","+TabKey(f,page)+","+page.ClientSize+","+page.DisplayRectangle+","+String.Join(";",page.Controls.Cast<Control>().Select(c=>c.GetType().Name+":"+c.Bounds))+","+String.Join(";",groups.Select(g=>g.Text+":"+g.Bounds)));
        foreach(var g in groups)
            if(g.Width<=0 || g.Height<=0 || !g.Visible)throw new Exception("Invalid group geometry: "+g.Text);
    }
    static void VerifyFields(Assembly a, Form form, TabControl tabs, string fixtures)
    {
        foreach(var name in new[]{"cmbLanguage","cmbOCRLanguage","textBoxHistory","textBoxKiritori","textBoxHotkeyCaptureFixed","cmbPostCapturePreset","numGifFps","_txtSearch","_cboOrder","_cmbLogLevel"})
        {
            var field=(Control)Field(form,name);
            var frame=field?.Parent;
            if(frame?.GetType().Name!="SettingsFieldFrame") frame=frame?.Parent;
            if(frame?.GetType().Name!="SettingsFieldFrame")
                throw new Exception("Unstyled native field "+name);
            if(frame.TabStop)throw new Exception("Field frame steals keyboard focus "+name);
            if(Math.Abs(field.Font.Size-10f)>.1f)throw new Exception("Inconsistent field font "+name);
        }
        var general=(TabPage)Field(form,"tabGeneral");
        tabs.SelectedTab=general;Pump(60);
        var language=(ComboBox)Field(form,"cmbLanguage");
        var old=language.SelectedIndex;
        language.Focus();Pump(15);
        language.DroppedDown=true;Pump(40);
        if(!language.DroppedDown)throw new Exception("Native dropdown is not opening");
        language.DroppedDown=false;
        if(language.SelectedIndex!=old)throw new Exception("Opening dropdown changed selection");
        if(language.Parent.Parent.ClientSize.Height<32)throw new Exception("Field height too small");
        var icon=(PictureBox)Field(form,"picAppIcon");
        if(icon.Width<96||icon.Image.Width<256)throw new Exception("Brand icon not high resolution");
        // All history actions must fit, wrapping where necessary at short width.
        var history=(TabPage)Field(form,"tabHistory");
        foreach(int width in new[]{680,940})
        {
            form.Width=width;form.Height=width==680?500:700;tabs.SelectedTab=history;Pump(50);
            var toolbar=(Control)Field(form,"_historyToolbar");
            foreach(var fieldName in new[]{"_txtSearch","_cboSort","_cboOrder","_btnClearHistory","_historyListToggle","_historyGridToggle"})
            {
                var c=(Control)Field(form,fieldName);
                var bounds=toolbar.RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
                if(!toolbar.ClientRectangle.Contains(bounds))
                    throw new Exception("History toolbar clips "+fieldName+" "+bounds+" "+toolbar.ClientRectangle);
            }
            if(width==680)SaveWindow(form,Path.Combine(fixtures,"history-compact.png"));
        }
        Console.WriteLine("FIELDS native inputs remain wrapped, font/size consistent, dropdown opens, narrow history fits");
    }
    static void WaitHistoryPreview(Form form, ListView list, int index)
    {
        var watch=Stopwatch.StartNew();
        var bitmap=(PictureBox)Field(form,"_historyPreview");
        string filename=Path.GetFileName((string)Field(list.Items[index].Tag,"Path"));
        while(watch.ElapsedMilliseconds<7000)
        {
            var key=(string)Field(form,"_historyPreviewKey");
            if(bitmap.Image!=null && key!=null && key.Contains(filename))break;
            Pump(20);
        }
        if(bitmap.Image==null || !((string)Field(form,"_historyPreviewKey")??"").Contains(filename))
            throw new Exception("History preview was not updated to "+filename);
        if(bitmap.Image.Width>1440||bitmap.Image.Height>1000)
            throw new Exception("Unbounded history preview bitmap "+bitmap.Image.Size);
        int id=int.Parse(filename.Substring("synthetic-".Length,3));
        var pixel=((Bitmap)bitmap.Image).GetPixel(10,10);
        if(pixel.ToArgb()!=HistoryFixtureColor(id).ToArgb())
            throw new Exception("Stale preview content for "+filename+" actual="+pixel+" expected="+HistoryFixtureColor(id));
        string path=(string)Field(list.Items[index].Tag,"Path");
        var unlock=Stopwatch.StartNew();
        while(true)
        {
            try { using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)){} break; }
            catch(IOException) { if(unlock.ElapsedMilliseconds>3000)throw; Pump(20); }
        }
    }

    static void SelectHistory(ListView list, int index)
    {
        foreach(ListViewItem item in list.Items) if(item.Selected)item.Selected=false;
        list.Items[index].Selected=true;list.Items[index].Focused=true;
        list.Items[index].EnsureVisible();
    }

    static void VerifyHistoryDetail(Assembly a, Form form, TabControl tabs, string fixtures)
    {
        var page=(TabPage)Field(form,"tabHistory");
        var cold=Stopwatch.StartNew();
        tabs.SelectedTab=page;WaitReady(form,page);Pump(100);
        Console.WriteLine("HISTPERF history activateMs="+cold.ElapsedMilliseconds);
        var list=(ListView)Field(form,"_lvHistory");
        var split=(SplitContainer)Field(form,"_historySplit");
        var preview=(PictureBox)Field(form,"_historyPreview");
        var text=(RichTextBox)Field(form,"_historyOcrText");
        var search=(TextBox)Field(form,"_txtSearch");
        if(list.Items.Count!=100 || split.Panel2Collapsed || list.Groups.Count<1)
            throw new Exception("History master-detail shell or grouping missing");
        var thumbCache=(IDictionary)Field(form,"_historyThumbCache");
        var idle=form.GetType().GetMethod("OnAppIdle_GenerateThumbs",All);
        // DoEvents does not guarantee normal Application.Idle delivery in the native probe.
        form.GetType().GetMethod("StartLazyThumbLoad",All).Invoke(form,null);
        var thumbnailWatch=Stopwatch.StartNew();
        long lastTrace=-1000;
        while(thumbCache.Count<8 && thumbnailWatch.ElapsedMilliseconds<10000)
        {
            if((bool)Field(form,"_thumbLoadingActive") || (bool)Field(form,"_thumbDecodeBusy"))
                idle.Invoke(form,new object[]{null,EventArgs.Empty});
            Pump(25);
            if(thumbnailWatch.ElapsedMilliseconds-lastTrace>=500)
            {
                lastTrace=thumbnailWatch.ElapsedMilliseconds;
                var queue=Field(form,"_thumbQueue") as ICollection;
                Console.WriteLine("THUMB "+lastTrace+" active="+Field(form,"_thumbLoadingActive")+" busy="+Field(form,"_thumbDecodeBusy")+" gen="+Field(form,"_thumbGeneration")+" queue="+(queue==null?-1:queue.Count)+" imageCount="+thumbCache.Count+" firstKey="+list.Items[0].ImageKey+" firstPath="+Field(list.Items[0].Tag,"Path"));
            }
        }
        if(thumbCache.Count<8)throw new Exception("Actual history thumbnails did not load");
        SelectHistory(list,1);WaitHistoryPreview(form,list,1);
        if(!text.Text.Contains("synthetic 1")||!((Button)Field(form,"_historyCopyOcr")).Enabled)
            throw new Exception("OCR text/detail actions mismatched");
        for(int n=3;n<16;n++){SelectHistory(list,n);Pump(4);}
        WaitHistoryPreview(form,list,15);
        var cached=preview.Image;
        if((bool)Field(form,"_thumbLoadingActive") || (bool)Field(form,"_thumbDecodeBusy"))
            idle.Invoke(form,new object[]{null,EventArgs.Empty});
        int thumbCount=thumbCache.Count;
        tabs.SelectedTab=(TabPage)Field(form,"tabGeneral");Pump(160);
        var waitThumb=Stopwatch.StartNew();
        while((bool)Field(form,"_thumbDecodeBusy") && waitThumb.ElapsedMilliseconds<8000) Pump(20);
        if((bool)Field(form,"_thumbDecodeBusy")||thumbCache.Count!=thumbCount)throw new Exception("Hidden thumbnail decode published stale result");
        if((bool)Field(form,"_thumbLoadingActive")||Field(form,"_historyPendingKey")!=null)
            throw new Exception("Hidden history continued preparation");
        tabs.SelectedTab=page;Pump(150);
        if(!ReferenceEquals(cached,preview.Image))throw new Exception("Unchanged selection re-decoded on tab switch");
        list.Items[16].Selected=true;Pump(150);
        if(preview.Image!=null || ((Button)Field(form,"_historyOpen")).Enabled || !((Button)Field(form,"_historyDelete")).Enabled)
            throw new Exception("Multiple selection controls unsafe");
        int before=historyReads;
        search.Text="synthetic-042";Pump(250);
        if(list.Items.Count!=1 || !(Field(list.Items[0].Tag,"Path") as string).Contains("042"))
            throw new Exception("History filter wrong");
        WaitHistoryPreview(form,list,0);
        if(historyReads!=before)throw new Exception("Search repeatedly fetched history snapshot");
        search.Text="definitely-no-synthetic-result";Pump(200);
        if(list.Items.Count!=0||!((Panel)Field(form,"_emptyState")).Visible||!search.Visible)
            throw new Exception("Empty search hides toolbar");
        search.Text="";Pump(200);
        if(list.Items.Count!=100)throw new Exception("Clearing filter did not restore history");
        if(thumbCache.Count<thumbCount)throw new Exception("History search discarded thumbnail cache");
        SelectHistory(list,1);WaitHistoryPreview(form,list,1);
        ((Button)Field(form,"_historyGridToggle")).PerformClick();Pump(150);
        if(!split.Panel2Collapsed || list.Items.Count!=100 || preview.Image!=null)
            throw new Exception("Gallery mode did not preserve entries and release detail");
        ((Button)Field(form,"_historyListToggle")).PerformClick();Pump(120);
        if(split.Panel2Collapsed || list.Items.Count!=100)throw new Exception("List mode did not restore detail");
        WaitHistoryPreview(form,list,1);
        foreach(int width in new[]{680,940,1200})
        {
            form.Width=width;form.Height=width==680?500:800;Pump(100);
            if(split.Panel2Collapsed || split.Panel1.Width<190 || split.Panel2.Width<230 || preview.Height<100)
                throw new Exception("History detail clipped at "+width+" split="+split.Bounds+" preview="+preview.Bounds);
            var panel=split.Panel2;
            foreach(var n in new[]{"_historyOpen","_historyCopy","_historyFolder","_historyDelete","_historyRunOcr","_historyCopyOcr"})
            {
                var c=(Control)Field(form,n);
                panel.ScrollControlIntoView(c);Pump(20);
                if(!panel.ClientRectangle.Contains(panel.RectangleToClient(c.RectangleToScreen(c.ClientRectangle))))
                    throw new Exception("Detail action clipped at "+width+" "+n);
            }
            panel.AutoScrollPosition=Point.Empty;Pump(80);
            SaveWindow(form,Path.Combine(fixtures,"history-detail-"+width+".png"));
        }
        var culture=a.GetType("Kiritori.Helpers.SR",true).GetMethod("SetCulture",All);
        culture.Invoke(null,new object[]{"en"});Pump(100);
        if(((Button)Field(form,"_historyListToggle")).Text!="List"||((Button)Field(form,"_historyCopy")).Text!="Copy image")
            throw new Exception("History detail locale stale");
        SaveWindow(form,Path.Combine(fixtures,"history-detail-en.png"));
        culture.Invoke(null,new object[]{"ja"});Pump(100);
        if((bool)Field(form,"_isDirty"))throw new Exception("History display changed settings draft");
        Console.WriteLine("HISTORY DETAIL preview bounds, rapid selection, cached tab return, multiple selection, search, modes, locale and all widths passed");
        VerifyHistoryPerformance(form,tabs,list,search);
    }
    static void VerifyHistoryPerformance(Form form,TabControl tabs,ListView list,TextBox search)
    {
        // Measure actual native windows using synthetic data only. Render/cache warm-up
        // precedes the retained-resource measurement; repeated operations stay within 100 rows.
        var history=(TabPage)Field(form,"tabHistory");
        var general=(TabPage)Field(form,"tabGeneral");
        var idle=form.GetType().GetMethod("OnAppIdle_GenerateThumbs",All);
        var settle=Stopwatch.StartNew();
        while(((bool)Field(form,"_thumbLoadingActive") || (bool)Field(form,"_thumbDecodeBusy")) && settle.ElapsedMilliseconds<30000)
        {
            idle.Invoke(form,new object[]{null,EventArgs.Empty});
            Pump(15);
        }
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();Pump(50);
        var proc=Process.GetCurrentProcess();proc.Refresh();
        long mem0=proc.PrivateMemorySize64;int gdi0=GetGuiResources(proc.Handle,0);
        var ocrEntries=list.Items.Cast<ListViewItem>().Skip(3).Take(50).Select(it=>it.Tag).ToArray();
        var oldDescriptions=ocrEntries.Select(entry=>(string)Field(entry,"Description")).ToArray();
        var repeated=string.Concat(Enumerable.Repeat("Mixed Japanese OCR payload 0123 ABC. ",800));
        for(int i=0;i<ocrEntries.Length;i++)Set(ocrEntries[i],"Description",oldDescriptions[i]+" "+repeated);
        var ops=Stopwatch.StartNew();int maxGap=0;var last=ops.ElapsedMilliseconds;string phase="start",maxPhase="start";
        using(var timer=new System.Windows.Forms.Timer{Interval=16})
        {
            timer.Tick+=(sender,e)=>{var now=ops.ElapsedMilliseconds;if(now-last>maxGap){maxGap=(int)(now-last);maxPhase=phase;}last=now;};
            timer.Start();
            for(int i=0;i<12;i++)
            {
                phase="select-"+i;SelectHistory(list,(i*7)%100);Pump(30);
                phase="search-"+i;search.Text="synthetic-"+((i*7)%100).ToString("000");Pump(200);
                phase="clear-"+i;search.Text="";Pump(200);
                phase="leave-"+i;tabs.SelectedTab=general;Pump(70);
                phase="return-"+i;tabs.SelectedTab=history;Pump(100);
                if(list.Items.Count!=100)throw new Exception("History performance cycle lost rows");
            }
            timer.Stop();
        }
        for(int i=0;i<ocrEntries.Length;i++)Set(ocrEntries[i],"Description",oldDescriptions[i]);
        search.Text="synthetic-001";Pump(200);search.Text="";Pump(200);
        var after=Stopwatch.StartNew();
        while((bool)Field(form,"_thumbDecodeBusy") && after.ElapsedMilliseconds<10000)Pump(25);
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();Pump(80);
        proc.Refresh();long memDelta=proc.PrivateMemorySize64-mem0;int gdiDelta=GetGuiResources(proc.Handle,0)-gdi0;
        Console.WriteLine("HISTPERF cycles=12 elapsedMs="+ops.ElapsedMilliseconds+" maxUiTimerGapMs="+maxGap+" maxPhase="+maxPhase+" retainedPrivateDeltaMiB="+(memDelta/1048576.0).ToString("F2")+" gdiDelta="+gdiDelta);
        if(gdiDelta>20||memDelta>128*1024*1024)throw new Exception("History retained resources grew excessively.");
    }

    static IEnumerable<Control> Descendants(Control root)
    {
        foreach(Control child in root.Controls)
        {
            yield return child;
            foreach(var nested in Descendants(child)) yield return nested;
        }
    }
    static void VerifyAlignment(Form form, TabPage page, string label)
    {
        var stack=page.Controls.OfType<TableLayoutPanel>().FirstOrDefault();
        if(stack==null)return;
        var cards=stack.Controls.OfType<GroupBox>().OrderBy(c=>stack.GetRow(c)).ToArray();
        if(cards.Length>0)
        {
            for(int i=0;i<cards.Length;i++)
            {
                var c=cards[i];
                if(c.Left!=cards[0].Left||c.Width!=cards[0].Width)
                    throw new Exception("Unequal card edges "+label+" "+c.Text+" "+c.Bounds+" first="+cards[0].Bounds);
                if(i>0 && cards[i-1].Bottom>c.Top)
                    throw new Exception("Overlapping cards "+label+" "+cards[i-1].Text+" "+c.Text);
            }
            var inputs=Descendants(stack).Where(c=>c.GetType().Name=="SettingsFieldFrame" && c.Visible).ToArray();
            foreach(var f in inputs)
                if(f.Width<60)throw new Exception("Collapsed input "+label+" "+f.Bounds);
        }
        if(ReferenceEquals(page,Field(form,"tabShortcuts")))
        {
            foreach(var name in new[]{"textBoxKiritori","textBoxHotkeyCaptureOCR","textBoxHotkeyLivePreview","textBoxHotkeyCaptureFixed","windowShortcutCopy"})
            {
                var field=(Control)Field(form,name) ?? Descendants(page).FirstOrDefault(c=>c.Name==name);
                if(field==null)throw new Exception("Missing shortcut "+name);
                var frame=field.Parent;
                var row=frame.Parent;
                foreach(var button in row.Controls.OfType<Button>().Where(b=>!(row is TableLayoutPanel table)||table.GetRow(b)==table.GetRow(frame)))
                    if(Math.Abs(button.Top-frame.Top)>1||Math.Abs(button.Height-frame.Height)>1)
                        throw new Exception("Shortcut action baseline differs "+name+" frame="+frame.Bounds+" action="+button.Bounds);
                if(frame.Width<80)throw new Exception("Shortcut field too narrow "+frame.Bounds);
            }
        }
        Console.WriteLine("ALIGNMENT,"+label+","+TabKey(form,page)+",cards="+cards.Length);
    }

    // Runs the actual modal dialog and sends native keyboard messages through it.
    // The probe configuration is isolated, and the test desktop has no normal Kiritori process.
    static void ExercisePopup(Form form, Control picker, Keys keys, bool shouldEnable,
        bool confirm, string fixture)
    {
        form.Activate();
        var page=picker.Parent;
        while(page!=null && !(page is TabPage))page=page.Parent;
        (page as TabPage)?.ScrollControlIntoView(picker);
        picker.Focus();Pump(50);
        if(!picker.Focused)throw new Exception("Picker could not focus "+picker.Name);
        var original=picker.Text;
        Exception failure=null;int step=0;bool seen=false;
        var watch=Stopwatch.StartNew();
        using(var timer=new System.Windows.Forms.Timer{Interval=80})
        {
            timer.Tick+=(sender,evt)=>
            {
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.GetType().Name=="HotkeyCaptureDialog");
                if(dialog==null)return;
                try
                {
                    if(watch.ElapsedMilliseconds>5000)throw new Exception("Modal test timed out");
                    var field=(Control)Field(dialog,"_field");
                    var ok=(Button)Field(dialog,"_confirm");
                    if(step==0)
                    {
                        dialog.Activate();field.Focus();
                        if(!field.Focused)throw new Exception("Modal field not focused");
                        // Process the same keyData supplied by WinForms' native
                        // command dispatch. Test desktop may have no foreground
                        // window (RDP/automation), so don't send global keystrokes.
                        var keyMessage=Message.Create(field.Handle,0x100,(IntPtr)(int)(keys&Keys.KeyCode),IntPtr.Zero);
                        field.GetType().GetMethod("ProcessCmdKey",All).Invoke(field,new object[]{keyMessage,keys});
                        step=1;seen=true;
                    }
                    else if(step==1)
                    {
                        if(ok.Enabled!=shouldEnable)throw new Exception("Unexpected modal validity, input="+field.Text+" enabled="+ok.Enabled);
                        if(!string.IsNullOrEmpty(fixture))SaveWindow(dialog,fixture);
                        step=2;
                        if(confirm)ok.PerformClick();
                        else ((IButtonControl)dialog.CancelButton).PerformClick();
                    }
                }
                catch(Exception ex){failure=ex;dialog.DialogResult=DialogResult.Cancel;dialog.Close();}
            };
            timer.Start();
            // Run the keyboard command entry point (Enter) on the focused
            // native picker; the real ShowDialog pumps the timer.
            var activationMessage=Message.Create(picker.Handle,0x100,(IntPtr)(int)Keys.Enter,IntPtr.Zero);
            picker.GetType().GetMethod("ProcessCmdKey",All).Invoke(picker,new object[]{activationMessage,Keys.Enter});
            Pump(100);
            timer.Stop();
        }
        if(failure!=null)throw failure;
        if(!seen||step!=2)throw new Exception("Shortcut modal was not opened");
        if(!confirm && picker.Text!=original)throw new Exception("Cancel modified a shortcut");
        Console.WriteLine("POPUP "+picker.Name+" "+keys+" confirm="+confirm+" valid="+shouldEnable+" result="+picker.Text);
    }

    static void VerifyShortcutPopups(Assembly a, Form form, TabControl tabs, string fixtures)
    {
        tabs.SelectedTab=(TabPage)Field(form,"tabShortcuts");Pump(180);
        var fixedPicker=(Control)Field(form,"textBoxHotkeyCaptureFixed");
        var copy=Descendants(tabs.SelectedTab).First(c=>c.Name=="windowShortcutCopy");
        var original=fixedPicker.Text;
        ExercisePopup(form,fixedPicker,Keys.Control|Keys.Shift|Keys.D6,false,false,Path.Combine(fixtures,"popup-duplicate.png"));
        ExercisePopup(form,fixedPicker,Keys.Control|Keys.Shift|Keys.F11,true,false,Path.Combine(fixtures,"popup-global.png"));
        if(fixedPicker.Text!=original||(bool)Field(form,"_isDirty"))throw new Exception("Global cancellation changed settings");
        var globalSettings=assemblySettings(a);
        var fixedSetting=globalSettings.GetType().GetProperty("HotkeyCaptureFixed");
        var fixedPersisted=(string)fixedSetting.GetValue(globalSettings,null);
        ExercisePopup(form,fixedPicker,Keys.Shift|Keys.A,false,false,null);
        ExercisePopup(form,fixedPicker,Keys.Control|Keys.Shift|Keys.F10,true,true,null);
        if(!(bool)Field(form,"_isDirty")||(string)fixedSetting.GetValue(globalSettings,null)!=fixedPersisted)
            throw new Exception("Global shortcut was not isolated in a draft");
        ExercisePopup(form,copy,Keys.Control|Keys.Shift|Keys.F10,false,false,null);
        ExercisePopup(form,fixedPicker,Keys.Control|Keys.Shift|Keys.D7,true,true,null);
        if((bool)Field(form,"_isDirty"))throw new Exception("Restored global draft remained dirty");
        ExercisePopup(form,copy,Keys.Control|Keys.S,false,false,null);
        ExercisePopup(form,copy,Keys.Control|Keys.Shift|Keys.F11,true,true,Path.Combine(fixtures,"popup-window.png"));
        ExercisePopup(form,fixedPicker,Keys.Control|Keys.Shift|Keys.F11,false,false,null);
        if(!copy.Text.Contains("F11")||!(bool)Field(form,"_isDirty"))
            throw new Exception("Confirmed window shortcut did not become a draft");
        var settings=assemblySettings(a);
        var raw=settings.GetType().GetProperty("WindowOperationShortcuts");
        string stored=(string)raw.GetValue(settings,null);
        if(!string.IsNullOrEmpty(stored))throw new Exception("Window shortcut draft prematurely persisted");
        // Restoring the original via the same UI should clear dirty state.
        ExercisePopup(form,copy,Keys.Control|Keys.C,true,true,null);
        if((bool)Field(form,"_isDirty"))throw new Exception("Restoring window shortcut left dirty");
        Console.WriteLine("POPUP modal command dispatch, bidirectional draft conflict, reserved keys, rebinding and cancellation passed");
    }
    static void VerifyHotkeys(Assembly a, Form form)
    {
        var method=form.GetType().GetMethod("SaveHotkeyFromPicker",All);
        var modeType=method.GetParameters()[0].ParameterType;
        var mode=Enum.Parse(modeType,"fix");
        var picker=Field(form,"textBoxHotkeyCaptureFixed");
        var settings=assemblySettings(a);
        var fixedProperty=settings.GetType().GetProperty("HotkeyCaptureFixed");
        var liveProperty=settings.GetType().GetProperty("HotkeyLive");
        string fixedBefore=(string)fixedProperty.GetValue(settings,null);
        string live=(string)liveProperty.GetValue(settings,null);
        var hotkeyText=picker.GetType().GetMethod("SetFromText",All);
        var fallback=Field(form,"DEF_HOTKEY_FIXED");
        if((bool)Field(form,"_isDirty"))throw new Exception("Navigation before hotkey marked settings dirty");
        method.Invoke(form,new[]{mode,picker});
        if((bool)Field(form,"_isDirty"))throw new Exception("No-op hotkey marked dirty");
        hotkeyText.Invoke(picker,new[]{live,fallback});
        bool dialogSeen=false;
        using(var timer=new System.Windows.Forms.Timer{Interval=50})
        {
            timer.Tick+=(s,e)=>EnumThreadWindows(GetCurrentThreadId(),(h,l)=>
            {
                var name=new System.Text.StringBuilder(64);GetClassName(h,name,name.Capacity);
                if(name.ToString()=="#32770")
                {
                    dialogSeen=true;PostMessage(h,0x10,IntPtr.Zero,IntPtr.Zero);
                }
                return true;
            },IntPtr.Zero);
            timer.Start();
            method.Invoke(form,new[]{mode,picker});
            timer.Stop();
        }
        if(!dialogSeen||!string.Equals((string)fixedProperty.GetValue(settings,null),fixedBefore,StringComparison.OrdinalIgnoreCase)||
            string.Equals(((TextBox)picker).Text,live,StringComparison.OrdinalIgnoreCase))
            throw new Exception("Fixed hotkey conflict was not restored to the fixed value");
        if((bool)Field(form,"_isDirty"))throw new Exception("Rejected hotkey marked dirty");
        Console.WriteLine("HOTKEY no-op focus and fixed/live duplicate warning restored correct value");
    }
    static string ReadSavedSetting(string path,string name)
    {
        var xml=new System.Xml.XmlDocument();xml.Load(path);
        return xml.SelectSingleNode("//*[local-name()='setting' and @name='"+name+"']/value")?.InnerText;
    }
    static void VerifyUpdates(Assembly assembly, Form form, TabControl tabs, string fixtures)
    {
        var info=(TabPage)Field(form,"tabGeneral");
        var updates=(TabPage)Field(form,"tabUpdates");
        if(tabs.TabPages.Count!=10 || tabs.TabPages[0]!=info || updates==null)
            throw new Exception("Unexpected tab arrangement");
        foreach(var name in new[]{"picAppIcon","labelAppName","labelSign","labelCopyRight","labelLinkWebsite"})
            if(!IsDescendant((Control)Field(form,name),info))throw new Exception("App identification moved: "+name);
        foreach(var name in new[]{"labelVersion","labelBuildDate","btnCheckForUpdates","chkIncludePrereleases","labelUpdateStatus"})
            if(!IsDescendant((Control)Field(form,name),updates))throw new Exception("Update control not in update tab: "+name);
        var culture=assembly.GetType("Kiritori.Helpers.SR",true).GetMethod("SetCulture",All);
        var status=(Label)Field(form,"labelUpdateStatus");
        var check=(Button)Field(form,"btnCheckForUpdates");
        var version=(Label)Field(form,"labelVersion");
        var date=(Label)Field(form,"labelBuildDate");
        var setStatus=form.GetType().GetMethod("SetUpdateStatus",All);
        var original=System.Globalization.CultureInfo.CurrentUICulture.Name;
        foreach(var pair in new[]{
            new[]{"grpPostCaptureActions","tabCapture"},new[]{"grpCaptureSettings","tabCapture"},
            new[]{"grpWindowSettings","tabAppearance"},new[]{"grpLivePreview","tabRecording"},new[]{"grpHotkey","tabShortcuts"},
            new[]{"grpShortcutsWindowOps","tabShortcuts"}})
            if(!IsDescendant((Control)Field(form,pair[0]),(Control)Field(form,pair[1])))throw new Exception("Invalid setting group page: "+pair[0]);
        foreach(var lang in new[]{"en","ja"})
        {
            culture.Invoke(null,new object[]{lang});
            form.Width=940;form.Height=700;Pump(100);
            tabs.SelectedTab=info;Pump(70);
            if(check.Visible || version.Visible || date.Visible)throw new Exception("Update info leaked to top");
            if(((Label)Field(form,"labelSign")).Text!="Developed by mmiyaji")throw new Exception("Developer credit missing");
            SaveWindow(form,Path.Combine(fixtures,"info-"+lang+".png"));
            tabs.SelectedTab=updates;Pump(100);
            if(!check.Visible || !version.Visible || !date.Visible || version.Text.Length<5 || date.Text.Length<5)
                throw new Exception("Update controls are not usable");
            if(lang=="en" && updates.Text!="Updates")throw new Exception("English tab title incorrect");
            if(lang=="ja" && updates.Text=="Updates")throw new Exception("Japanese tab title incorrect");
            setStatus.Invoke(form,new object[]{"Update.Current"});Pump(70);
            if(!status.Visible || string.IsNullOrEmpty(status.Text) || status.Text=="Update.Current")
                throw new Exception("Update status not visible/localized");
            Console.WriteLine("UPDATES,"+lang+",tab="+updates.Text+",check="+check.Text+",version="+version.Text+",date="+date.Text+",status="+status.Text+",client="+tabs.ClientSize);
            var beta=(CheckBox)Field(form,"chkIncludePrereleases");
            bool betaVisible=beta.Visible;
            beta.Visible=true;Pump(50);
            SaveWindow(form,Path.Combine(fixtures,"updates-"+lang+".png"));
            beta.Visible=betaVisible;
            // Long diagnostic text must stay inside the content column.
            status.Text=String.Join(" ",Enumerable.Repeat("Test diagnostic message",24));Pump(100);
            var rect=updates.RectangleToClient(status.RectangleToScreen(status.ClientRectangle));
            if(rect.Right>updates.ClientSize.Width+1 || status.Height<=status.Font.Height)
                throw new Exception("Update diagnostic text does not wrap: "+rect+" page="+updates.ClientSize);
            tabs.SelectedTab=info;Pump(50);
            if(status.Visible)throw new Exception("Status leaked to app-info tab");
            tabs.SelectedTab=(TabPage)Field(form,"tabShortcuts");Pump(60);
            SaveWindow(form,Path.Combine(fixtures,"shortcuts-"+lang+".png"));
            tabs.SelectedTab=(TabPage)Field(form,"tabCapture");Pump(60);
            SaveWindow(form,Path.Combine(fixtures,"capture-"+lang+".png"));
            foreach(var width in new[]{680,940})
            {
                form.Width=width;Pump(100);
                var page=tabControlPage(form,"tabGeneral");
                tabs.SelectedTab=page;Pump(40);
                if((bool)Field(form,"_sidebarCompact")!=(width==680))throw new Exception("Sidebar compact state wrong at "+width);
                var title=(Label)Field(form,"_pageTitle");
                if(title.Text!=page.Text)throw new Exception("Page title did not follow navigation");
                var nav=(IDictionary)Field(form,"_navButtons");
                foreach(DictionaryEntry entry in nav)
                {
                    var button=(RadioButton)entry.Value;
                    if(button.Checked!=ReferenceEquals(entry.Key,page))throw new Exception("Wrong navigation selected");
                    if(!button.Visible||button.Width<=0||button.Height<=0)throw new Exception("Invalid nav geometry");
                }
                VerifyFooter(form);
                if(width==680)SaveWindow(form,Path.Combine(fixtures,"compact-"+lang+".png"));
            }

        }
        var chk=(CheckBox)Field(form,"chkOpenMenuOnAppStart");
        tabs.SelectedTab=(TabPage)Field(form,"tabGeneral");Pump(40);
        bool before=chk.Checked;chk.Checked=!before;Pump(40);
        if(!(bool)Field(form,"_isDirty"))throw new Exception("Toggle no longer marks settings dirty");
        if(!((Button)Field(form,"btnSaveSettings")).Enabled)throw new Exception("Save disabled after edit");
        VerifyFooter(form);
        chk.Checked=before;Pump(40);
        culture.Invoke(null,new object[]{original});
        status.Visible=false;
        status.Tag=null;
        Console.WriteLine("UPDATES app-info separation, localized UI, status wrapping passed");
    }
    static TabPage tabControlPage(Form form,string key)=>(TabPage)Field(form,key);
    static bool IsDescendant(Control control, Control parent)
    {
        while(control!=null){if(ReferenceEquals(control,parent))return true;control=control.Parent;}
        return false;
    }
    static void VerifyFooter(Form form)
    {
        var footer=(Control)Field(form,"bottomBar");
        var host=(Control)Field(form,"tabControl");
        var footerBounds=form.RectangleToClient(footer.RectangleToScreen(footer.ClientRectangle));
        var hostBounds=form.RectangleToClient(host.RectangleToScreen(host.ClientRectangle));
        if(!form.ClientRectangle.Contains(footerBounds)||hostBounds.IntersectsWith(footerBounds))
            throw new Exception("Footer overlaps or lies outside form, footer="+footerBounds+" host="+hostBounds+" form="+form.ClientRectangle);
        foreach(var name in new[]{"btnSaveSettings","btnCancelSettings"})
        {
            var button=(Control)Field(form,name);
            var bounds=footer.RectangleToClient(button.RectangleToScreen(button.ClientRectangle));
            if(!button.Visible||!footer.ClientRectangle.Contains(bounds))
                throw new Exception("Clipped footer button "+name+" rect="+bounds+" footer="+footer.ClientRectangle);
        }
    }
    static void SaveWindow(Form form,string path)
    {
        // Only the dedicated synthetic test form is captured. When foreground
        // activation is unavailable use DrawToBitmap, never the rest of the desktop.
        form.BringToFront();form.Activate();form.Update();Pump(70);
        using(var bmp=new Bitmap(form.Width,form.Height))
        {
            if(GetForegroundWindow()==form.Handle && Screen.FromControl(form).Bounds.Contains(form.Bounds))
            {
                using(var graphics=Graphics.FromImage(bmp))
                    graphics.CopyFromScreen(form.Location,Point.Empty,bmp.Size);
                Console.WriteLine("SCREEN foreground form "+Path.GetFileName(path));
            }
            else form.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
            bmp.Save(path,System.Drawing.Imaging.ImageFormat.Png);
        }
    }
    [STAThread] static int Main(string[] args)
    {
        try
        {
            if(args.Length<2||args.Length>3)throw new ArgumentException("assembly and synthetic scratch required");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            SetProcessDpiAwarenessContext(new IntPtr(-4));SetThreadDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            var a=Assembly.LoadFrom(Path.GetFullPath(args[0]));
            var optType=a.GetType("Kiritori.Services.Logging.LoggerOptions",true);var opt=Activator.CreateInstance(optType);optType.GetField("Enabled").SetValue(opt,false);a.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{opt});
            Seed(a,args[1]);
            using(var form=(Form)Activator.CreateInstance(a.GetType("Kiritori.PrefForm",true)))
            {
                var tabs=(TabControl)Field(form,"tabControl");
                Track(form);form.Show();
                Pump(400);
                if(args.Length==3 && args[2]=="history"){VerifyHistoryDetail(a,form,tabs,args[1]);return 0;}
                int warmControlCount=0;
                var beat=Stopwatch.StartNew();long lastBeat=beat.ElapsedMilliseconds,maxBeatGap=0;
                using(var heartbeat=new System.Windows.Forms.Timer{Interval=16})
                {
                heartbeat.Tick+=(s,e)=>{long now=beat.ElapsedMilliseconds;maxBeatGap=Math.Max(maxBeatGap,now-lastBeat);lastBeat=now;};
                heartbeat.Start();
                foreach(int lap in Enumerable.Range(0,4))
                {
                    if(lap==1)warmControlCount=tracked.Count;
                    foreach(TabPage page in tabs.TabPages)
                    {
                        if(ReferenceEquals(page,tabs.SelectedTab))continue;
                        layouts=0;maxBeatGap=0;lastBeat=beat.ElapsedMilliseconds;var sw=Stopwatch.StartNew();
                        var nav=(IDictionary)Field(form,"_navButtons");
                        ((RadioButton)nav[page]).PerformClick();
                        if(tabs.SelectedTab!=page)throw new Exception("Sidebar click did not select "+TabKey(form,page));
                        double selectionMs=sw.Elapsed.TotalMilliseconds;
                        while(!Ready(form,page)&&sw.ElapsedMilliseconds<10000){Application.DoEvents();Thread.Sleep(1);}
                        Application.DoEvents();page.Update();double paintedMs=sw.Elapsed.TotalMilliseconds;
                        if(!Ready(form,page))throw new Exception("Not ready "+TabKey(form,page));
                        Console.WriteLine(String.Format(System.Globalization.CultureInfo.InvariantCulture,"TAB,{0},{1},{2:F1},{3:F1},{4},{5},{6}",lap,TabKey(form,page),selectionMs,paintedMs,layouts,tracked.Count,historyReads));
                        Pump(60);
                        Console.WriteLine("HEARTBEAT,"+lap+","+TabKey(form,page)+",maxGapMs="+maxBeatGap);
                        if(lap==0||lap==3){Geometry(form,page,lap==0?"cold":"warm");VerifyAlignment(form,page,lap==0?"cold":"warm");}
                    }
                }
                heartbeat.Stop();
                }
                if(tracked.Count!=warmControlCount)throw new Exception("Controls were recreated on revisits "+warmControlCount+" => "+tracked.Count);
                // Check narrow/short and wide windows after lazy content has been built.
                foreach(var width in new[]{680,960})
                {
                    form.Width=width;form.Height=width==680?500:700;Pump(80);
                    foreach(TabPage page in tabs.TabPages)
                    {
                        tabs.SelectedTab=page;Pump(60);page.Update();Geometry(form,page,"resize"+width);VerifyFooter(form);VerifyAlignment(form,page,"resize"+width);
                    }
                }
                VerifyUpdates(a,form,tabs,args[1]);
                VerifyFields(a,form,tabs,args[1]);
                VerifyHistoryDetail(a,form,tabs,args[1]);
                form.Width=940;form.Height=700;
                foreach(var pageName in new[]{"tabExtensions","tabAdvanced","tabRecording","tabLogs"})
                {
                    tabs.SelectedTab=(TabPage)Field(form,pageName);WaitReady(form,tabs.SelectedTab);Pump(200);
                    SaveWindow(form,Path.Combine(args[1],pageName+"-redesign-ja.png"));
                }
                VerifyHotkeys(a,form);
                VerifyShortcutPopups(a,form,tabs,args[1]);
                var dirty=Field(form,"_isDirty");
                if ((bool)dirty) throw new Exception("Tab navigation modified settings");
                if (historyReads != 1) throw new Exception("Unexpected history reads: "+historyReads);
                Console.WriteLine("DONE historyReads="+historyReads+" dirty="+dirty+" tabs="+tabs.TabPages.Count);
                var configPath=ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
                if(!configPath.Contains("PrefTabPerfProbe"))throw new Exception("Refusing to write settings outside probe config: "+configPath);
                var backup=File.Exists(configPath)?File.ReadAllBytes(configPath):null;
                try
                {
                    tabs.SelectedTab=(TabPage)Field(form,"tabShortcuts");Pump(100);
                    var copyShortcut=Descendants(tabs.SelectedTab).First(c=>c.Name=="windowShortcutCopy");
                    var fixedShortcut=(Control)Field(form,"textBoxHotkeyCaptureFixed");
                    ExercisePopup(form,fixedShortcut,Keys.Control|Keys.Shift|Keys.F10,true,true,null);
                    var isolatedSettings=assemblySettings(a);
                    isolatedSettings.GetType().GetMethod("Save").Invoke(isolatedSettings,null);
                    if(ReadSavedSetting(configPath,"HotkeyCaptureFixed")=="Ctrl+Shift+F10")
                        throw new Exception("Unrelated Save persisted global shortcut draft");
                    ExercisePopup(form,fixedShortcut,Keys.Control|Keys.Shift|Keys.D7,true,true,null);
                    ExercisePopup(form,copyShortcut,Keys.Control|Keys.Shift|Keys.F11,true,true,null);
                    tabs.SelectedTab=(TabPage)Field(form,"tabGeneral");Pump(60);
                    var chk=(CheckBox)Field(form,"chkOpenMenuOnAppStart");
                    bool old=chk.Checked;
                    chk.Checked=!old;Pump(50);
                    var save=(Button)Field(form,"btnSaveSettings");
                    if(!save.Enabled)throw new Exception("Save unavailable from changed page");
                    SaveWindow(form,Path.Combine(args[1],"dirty-ja.png"));
                    save.PerformClick();Pump(100);
                    if((bool)Field(form,"_isDirty")||save.Enabled||!File.Exists(configPath))
                        throw new Exception("Save did not persist isolated setting");
                    if(!(ReadSavedSetting(configPath,"WindowOperationShortcuts")??"").Contains("Copy="))
                        throw new Exception("Saved window shortcut missing from isolated configuration");
                    tabs.SelectedTab=(TabPage)Field(form,"tabShortcuts");Pump(80);
                    ExercisePopup(form,copyShortcut,Keys.Control|Keys.C,true,true,null);
                    if(!(bool)Field(form,"_isDirty")||!(ReadSavedSetting(configPath,"WindowOperationShortcuts")??"").Contains("Copy="))
                        throw new Exception("Unsaved window shortcut unexpectedly committed");
                    tabs.SelectedTab=(TabPage)Field(form,"tabGeneral");Pump(70);
                    chk.Checked=old;Pump(50);
                    tabs.SelectedTab=(TabPage)Field(form,"tabAdvanced");Pump(50);
                    var advancedRows=(IEnumerable)Field(form,"_rows");
                    var draftRow=advancedRows.Cast<object>().First(row=>(string)row.GetType().GetProperty("Name").GetValue(row,null)=="EdgeSnapTolerancePx");
                    var rowValue=draftRow.GetType().GetProperty("RawValue");
                    int historyBefore=(int)rowValue.GetValue(draftRow,null);
                    rowValue.SetValue(draftRow,historyBefore==9?8:9,null);
                    form.GetType().GetMethod("RecomputeDirtyFromAdvancedRows",All).Invoke(form,null);
                    var advancedSearch=(TextBox)Field(form,"_advancedSearch");
                    advancedSearch.Text="Recording";Pump(60);
                    ((RadioButton)Field(form,"_advancedNonDefault")).Checked=true;Pump(60);
                    advancedSearch.Text="";Pump(60);
                    ((RadioButton)Field(form,"_advancedUnsaved")).Checked=true;Pump(60);
                    if(!((DataGridView)Field(form,"_gridSettings")).Rows.Cast<DataGridViewRow>().Any(row=>ReferenceEquals(row.DataBoundItem,draftRow)))throw new Exception("Hidden Advanced draft disappeared");
                    ((RadioButton)Field(form,"_advancedAll")).Checked=true;Pump(60);
                    if(!(bool)Field(form,"_isDirty"))throw new Exception("Advanced draft not recognized");
                    tabs.SelectedTab=(TabPage)Field(form,"tabRecording");Pump(50);
                    var backend=(ComboBox)Field(form,"cmbLiveCaptureBackend");
                    backend.SelectedIndex=(backend.SelectedIndex+1)%backend.Items.Count;Pump(60);
                    var settingsObject=assemblySettings(a);
                    var expectedBackend=settingsObject.GetType().GetProperty("LivePreviewCaptureBackend").GetValue(settingsObject,null).ToString();
                    if(ReadSavedSetting(configPath,"LivePreviewCaptureBackend")!=expectedBackend)
                        throw new Exception("Immediate backend selection was not saved");
                    if(!string.Equals(ReadSavedSetting(configPath,"OpenPreferencesOnStartup"),(!old).ToString(),StringComparison.OrdinalIgnoreCase))
                        throw new Exception("Immediate backend selection saved unrelated draft");
                    if(!(bool)Field(form,"_isDirty"))throw new Exception("Unrelated draft no longer dirty");
                    chk.Checked=!old;Pump(50); // only the Advanced draft remains
                    if(!(bool)Field(form,"_isDirty"))throw new Exception("Advanced draft was overwritten by ordinary settings hash");
                    var cancelTab=(TabPage)Field(form,"tabGeneral");
                    tabs.SelectedTab=cancelTab;Pump(50);
                    Console.WriteLine("SELECTIVE SAVE immediate recording backend did not commit unrelated draft");
                    ((Button)Field(form,"btnCancelSettings")).PerformClick();Pump(50);
                    var settings=assemblySettings(a);
                    if((bool)settings.GetType().GetProperty("OpenPreferencesOnStartup").GetValue(settings,null)!=!old)
                        throw new Exception("Cancel did not revert to saved value");
                    if(!(ReadSavedSetting(configPath,"WindowOperationShortcuts")??"").Contains("Copy="))
                        throw new Exception("Cancel saved an unsaved window shortcut");
                    Console.WriteLine("SAVE/CANCEL actual buttons, window shortcut draft and isolated configuration passed");
                }
                finally
                {
                    if(backup!=null)File.WriteAllBytes(configPath,backup);
                    else if(File.Exists(configPath))File.Delete(configPath);
                    if(!form.IsDisposed){Set(form,"_isDirty",false);form.Dispose();}
                }
            }
            using(var form=(Form)Activator.CreateInstance(a.GetType("Kiritori.PrefForm",true)))
            {
                var tabs=(TabControl)Field(form,"tabControl");
                var bridge=a.GetType("Kiritori.Services.History.HistoryBridge",true);
                var snapshot=bridge.GetMethod("GetSnapshot",All).Invoke(null,null);
                var setup=form.GetType().GetMethod("SetupHistoryTabIfNeededAndShow",All);
                setup.Invoke(form,new[]{snapshot});
                if((bool)Field(form,"_historyUiInitialized"))throw new Exception("Hidden history built at startup");
                form.Show();Pump(40);
                tabs.SelectedTab=(TabPage)Field(form,"tabExtensions");
                tabs.SelectedTab=(TabPage)Field(form,"tabAppearance");
                tabs.SelectedTab=(TabPage)Field(form,"tabGeneral");
                Pump(100);
                Console.WriteLine("RAPID hiddenAppearance="+Field(form,"_appearanceBuilt")+" hiddenExtensions="+Field(form,"_extensionsBuilt")+" selected="+TabKey(form,tabs.SelectedTab));
                if((bool)Field(form,"_appearanceBuilt")||(bool)Field(form,"_extensionsBuilt"))throw new Exception("Hidden tabs built during rapid navigation");
                tabs.SelectedTab=(TabPage)Field(form,"tabCapture");WaitReady(form,tabs.SelectedTab);
                if(!(bool)Field(form,"_captureBuilt")||(bool)Field(form,"_appearanceBuilt")||(bool)Field(form,"_recordingBuilt"))throw new Exception("Capture built unrelated pages");
                tabs.SelectedTab=(TabPage)Field(form,"tabRecording");WaitReady(form,tabs.SelectedTab);
                if(!(bool)Field(form,"_recordingBuilt")||(bool)Field(form,"_appearanceBuilt"))throw new Exception("Recording built unrelated pages");
                Console.WriteLine("LAZY capture/recording independently built");
                tabs.SelectedTab=(TabPage)Field(form,"tabHistory");WaitReady(form,tabs.SelectedTab);
                var view=(ListView)Field(form,"_lvHistory");
                if(view==null||view.Items.Count!=100)throw new Exception("Supplied history not rendered");
                tabs.SelectedTab=(TabPage)Field(form,"tabGeneral");Pump(50);
                setup.Invoke(form,new object[]{null});
                if(view.Items.Count!=100)throw new Exception("Hidden history was redrawn");
                tabs.SelectedTab=(TabPage)Field(form,"tabHistory");Pump(50);
                if(view.Items.Count!=0)throw new Exception("Pending history not applied");
                Console.WriteLine("HISTORY deferred startup and hidden refresh passed");
                Set(form,"_isDirty",false);form.Dispose();
            }
            // A separate idle-open form must prepare shells in small turns,
            // without reading history/extension data or creating Advanced values.
            using(var form=(Form)Activator.CreateInstance(a.GetType("Kiritori.PrefForm",true)))
            {
                var tabs=(TabControl)Field(form,"tabControl");
                int beforeHistory=historyReads;
                form.Show();Pump(50);
                var shortcuts=(TabPage)Field(form,"tabShortcuts");
                tabs.SelectedTab=shortcuts;Pump(75);
                bool wasPartial=!(bool)Field(form,"_shortcutsBuilt");
                if(wasPartial && ((Control)Field(form,"_shortcutStack")).Enabled && Field(form,"_shortcutPreparation")!=null)
                    throw new Exception("Partial shortcut stack remained interactive");
                var navigation=(IDictionary)Field(form,"_navButtons");
                ((RadioButton)navigation[(TabPage)Field(form,"tabGeneral")]).PerformClick();Pump(100);
                if(tabs.SelectedTab!=Field(form,"tabGeneral")||shortcuts.Controls.Cast<Control>().Any(c=>(string)(c.Tag as string)=="_loadingOverlay"))
                    throw new Exception("A canceled selection left the loading overlay behind");
                var watch=Stopwatch.StartNew();
                var flags=new[]{"_captureBuilt","_appearanceBuilt","_recordingBuilt","_shortcutsBuilt","_historyBuilt","_extensionsBuilt","_advancedBuilt"};
                while(flags.Any(f=>!(bool)Field(form,f))&&watch.ElapsedMilliseconds<15000)Pump(25);
                if(flags.Any(f=>!(bool)Field(form,f)))throw new Exception("Idle prewarm did not finish");
                if(historyReads!=beforeHistory || (bool)Field(form,"_historyActivated") ||
                    (bool)Field(form,"_extensionsActivated") || (bool)Field(form,"_advancedActivated") ||
                    Field(form,"_rows")!=null)
                    throw new Exception("Idle prewarm loaded live data");
                if((bool)Field(form,"_isDirty"))throw new Exception("Idle preparation modified settings");
                var bridge=a.GetType("Kiritori.Services.History.HistoryBridge",true);
                var snapshot=bridge.GetMethod("GetSnapshot",All).Invoke(null,null);
                form.GetType().GetMethod("SetupHistoryTabIfNeededAndShow",All).Invoke(form,new[]{snapshot});
                beforeHistory=historyReads;
                var culture=a.GetType("Kiritori.Helpers.SR",true).GetMethod("SetCulture",All);
                var backend=(ComboBox)Field(form,"cmbLiveCaptureBackend");int backendIndex=backend.SelectedIndex;
                culture.Invoke(null,new object[]{"en"});Pump(100);
                if(backend.SelectedIndex!=backendIndex || backend.GetItemText(backend.Items[0])!="Auto (recommended)" ||
                    ((DataGridView)Field(form,"_gridSettings")).Columns[0].HeaderText!="Key")
                    throw new Exception("Prewarmed locale strings stale");
                culture.Invoke(null,new object[]{"ja"});Pump(100);
                if(backend.SelectedIndex!=backendIndex||backend.GetItemText(backend.Items[0])=="Auto (recommended)" ||
                    ((DataGridView)Field(form,"_gridSettings")).Columns[0].HeaderText=="Key")
                    throw new Exception("Prewarmed locale switch back failed");
                bridge.GetMethod("RaiseChanged",All).Invoke(null,new object[]{form});Pump(100);
                if(historyReads!=beforeHistory || ((ListView)Field(form,"_lvHistory")).Items.Count!=0 ||
                    (bool)Field(form,"_thumbLoadingActive") || (bool)Field(form,"_isDirty"))
                    throw new Exception("Language or hidden event loaded history / modified settings");
                Console.WriteLine("PREWARM hidden history event and JA/EN locale changes deferred safely");
                Console.WriteLine("PREWARM all seven shells prepared; no dynamic data read; resumed partial shortcuts="+wasPartial+" totalMs="+watch.ElapsedMilliseconds);
                foreach(TabPage page in tabs.TabPages)
                {
                    var sw=Stopwatch.StartNew();tabs.SelectedTab=page;WaitReady(form,page);
                    Pump(50);VerifyAlignment(form,page,"prewarmed");
                    Console.WriteLine("PREWARM-VISIT "+TabKey(form,page)+" "+sw.ElapsedMilliseconds+"ms");
                    if(ReferenceEquals(page,Field(form,"tabHistory")) &&
                        (((ListView)Field(form,"_lvHistory")).Items.Count!=100 || historyReads!=beforeHistory+1))
                        throw new Exception("Deferred history event did not fetch exactly once on actual visit");
                }
                tabs.SelectedTab=(TabPage)Field(form,"tabHistory");WaitReady(form,tabs.SelectedTab);Pump(50);
                int beforeMinimized=historyReads;
                form.WindowState=FormWindowState.Minimized;Pump(70);
                bridge.GetMethod("RaiseChanged",All).Invoke(null,new object[]{form});Pump(70);
                if(historyReads!=beforeMinimized||(bool)Field(form,"_thumbLoadingActive"))
                    throw new Exception("Minimized History performed work");
                form.WindowState=FormWindowState.Normal;Pump(250);
                if(historyReads!=beforeMinimized+1)throw new Exception("Restoring History did not process pending refresh");
                Console.WriteLine("PREWARM minimize/restore resumes deferred history only when visible");
                Set(form,"_isDirty",false);form.Dispose();
                if(Field(form,"_tabPreparationTimer")!=null || Field(form,"_shortcutPreparation")!=null)
                    throw new Exception("Preparation state survived disposal");
            }
            // Dispose while a partially prepared detached card exists.
            using(var form=(Form)Activator.CreateInstance(a.GetType("Kiritori.PrefForm",true)))
            {
                var tabs=(TabControl)Field(form,"tabControl");
                form.Show();Pump(40);tabs.SelectedTab=(TabPage)Field(form,"tabShortcuts");
                Pump(65);Set(form,"_isDirty",false);form.Dispose();Pump(80);
                if(Field(form,"_tabPreparationTimer")!=null||Field(form,"_shortcutPreparation")!=null)
                    throw new Exception("Partial preparation not disposed");
                Console.WriteLine("PREWARM partial construction disposal passed");
            }
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
    }
}
