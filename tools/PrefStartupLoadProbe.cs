using System;
using System.Configuration;
using System.Linq;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
internal static class PrefStartupLoadProbe
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static object Field(object x,string n)=>x.GetType().GetField(n,All).GetValue(x);
    static object Get(object x,string n)=>x.GetType().GetProperty(n,All).GetValue(x);
    static void Set(object x,string n,object v)=>x.GetType().GetProperty(n,All).SetValue(x,v);
    static void Need(bool b,string m){if(!b)throw new Exception(m);}
    static void Pump(int ms){var w=Stopwatch.StartNew();while(w.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(2);}}
    static void Until(Func<bool> f,string m){var w=Stopwatch.StartNew();while(!f()&&w.ElapsedMilliseconds<8000)Pump(20);Need(f(),m);}
    static Form Open(Type type,TaskCompletionSource<bool> state,out Task pending)
    {
        var f=(Form)Activator.CreateInstance(type);
        f.Load-=(EventHandler)Delegate.CreateDelegate(typeof(EventHandler),f,type.GetMethod("PrefForm_LoadAsync",All));
        Task task=null;
        f.Load+=(s,e)=>task=(Task)type.GetMethod("InitializePreferencesAsync",All).Invoke(f,new object[]{(Func<Task<bool>>)(()=>state.Task)});
        f.ShowInTaskbar=false;f.Opacity=0;f.StartPosition=FormStartPosition.Manual;f.Location=new Point(-20000,-20000);
        f.Show();Pump(80);pending=task;
        Need(task!=null&&!task.IsCompleted,"Injected startup query not pending");
        Need(Field(f,"_dirtySettingsHandler")!=null,"Dirty tracking was not set before startup query");
        Need(!((CheckBox)Field(f,"chkRunAtStartup")).Enabled,"Startup toggle enabled before query");
        return f;
    }
    static Task InjectToggle(Form form,bool want,TaskCompletionSource<bool> outcome)
    {
        var checkbox=(CheckBox)Field(form,"chkRunAtStartup");
        var evt=(EventHandler)Delegate.CreateDelegate(typeof(EventHandler),form,form.GetType().GetMethod("ChkRunAtStartup_CheckedChanged",All));
        checkbox.CheckedChanged-=evt; // never call real Windows startup operations in the probe
        checkbox.Checked=want;
        return (Task)form.GetType().GetMethod("ApplyStartupToggleAsync",All)
            .Invoke(form,new object[]{want,(Func<bool,Task<bool>>)(_=>outcome.Task)});
    }
    static bool Persisted(object settings,string key)
    {
        var s=(ApplicationSettingsBase)settings;
        var p=s.Properties[key];var values=new SettingsPropertyCollection();values.Add(p);
        return (bool)p.Provider.GetPropertyValues(s.Context,values)[key].PropertyValue;
    }
    static Form OpenReady(Type type,bool actual)
    {
        var startup=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var f=Open(type,startup,out Task pending);
        startup.SetResult(actual);Until(()=>pending.IsCompleted,"Startup state test not ready");pending.GetAwaiter().GetResult();
        return f;
    }

    [STAThread] static int Main(string[] args)
    {
        Type log=null;
        try
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Need(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath.IndexOf("PrefStartupLoadProbe",StringComparison.OrdinalIgnoreCase)>=0,"Unsafe config");
            var app=Assembly.LoadFrom(args[0]); log=app.GetType("Kiritori.Services.Logging.Log");
            var opt=Activator.CreateInstance(app.GetType("Kiritori.Services.Logging.LoggerOptions"));
            opt.GetType().GetField("WriteToFile").SetValue(opt,false);opt.GetType().GetField("WriteToDebug").SetValue(opt,false);
            log.GetMethod("Configure").Invoke(null,new[]{opt});
            var settings=app.GetType("Kiritori.Properties.Settings").GetProperty("Default",All).GetValue(null);
            var type=app.GetType("Kiritori.PrefForm");
            bool startupSaved=(bool)Get(settings,"RunAtStartup"), ordinarySaved=(bool)Get(settings,"OpenPreferencesOnStartup");
            int limitSaved=(int)Get(settings,"HistoryLimit");
            Set(settings,"LogViewLevel","Info");settings.GetType().GetMethod("Save").Invoke(settings,null);
            var q=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using(var f=Open(type,q,out Task pending))
            {
                var ordinary=(CheckBox)Field(f,"chkOpenMenuOnAppStart");var limit=(NumericUpDown)Field(f,"textBoxHistory");
                var save=(Button)Field(f,"btnSaveSettings");var startup=(CheckBox)Field(f,"chkRunAtStartup");
                ordinary.Checked=!ordinarySaved;limit.Value=limitSaved==0?10:0;Pump(40);
                Need((bool)Get(settings,"OpenPreferencesOnStartup")==!ordinarySaved,"Checkbox binding failed");
                Need((bool)Field(f,"_isDirty")&&save.Enabled,"Early draft not dirty");
                Need((int)Get(settings,"HistoryLimit")==limitSaved,"History draft leaked");
                var display=(ComboBox)Field(f,"_cmbLogLevel");display.SelectedIndex=display.FindStringExact("WARN");Pump(40);
                Need((bool)Field(f,"_isDirty")&&save.Enabled,"Immediate log save swallowed draft");
                q.SetResult(!startupSaved);Until(()=>pending.IsCompleted,"Query not completed");pending.GetAwaiter().GetResult();
                Need(startup.Enabled&&startup.Checked==!startupSaved,"Startup OS state not displayed");
                Need((bool)Get(settings,"RunAtStartup")==startupSaved,"Startup query changed persisted setting");
                Need((bool)Field(f,"_isDirty")&&save.Enabled,"Startup completion swallowed early draft");
                Need((bool)Get(settings,"OpenPreferencesOnStartup")==!ordinarySaved&&(int)Get(settings,"HistoryLimit")==limitSaved,"Other drafts changed");
                Need(string.Equals((string)Get(settings,"LogViewLevel"),"Warn",StringComparison.OrdinalIgnoreCase),"Immediate log edit lost");
                Console.WriteLine("PASS delayed startup preserves ordinary/history draft and immediate log save");
            }
            settings.GetType().GetMethod("Reload").Invoke(settings,null);
            var q2=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using(var f=Open(type,q2,out Task pending))
            {
                Need(!(bool)Field(f,"_isDirty"),"New form dirty");
                bool old=((CheckBox)Field(f,"chkRunAtStartup")).Checked;
                f.Close();Need(f.IsDisposed&&Field(f,"_dirtySettingsHandler")==null,"Close did not release tracking");
                q2.SetResult(!old);Until(()=>pending.IsCompleted,"Closed query not completed");pending.GetAwaiter().GetResult();
                Need(Field(f,"_dirtySettingsHandler")==null,"Closed form reattached global event");
                Need(((CheckBox)Field(f,"chkRunAtStartup")).Checked==old,"Late query changed disposed checkbox");
                Console.WriteLine("PASS close during startup rejects late OS result and does not reattach global event");
            }
            settings.GetType().GetMethod("Reload").Invoke(settings,null);
            Set(settings,"RunAtStartup",false);settings.GetType().GetMethod("Save").Invoke(settings,null);
            using(var f=OpenReady(type,false))
            {
                var denied=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var op=InjectToggle(f,true,denied);
                Need(!(bool)Get(settings,"RunAtStartup")&&!Persisted(settings,"RunAtStartup"),"Pending request wrote optimistic startup setting");
                denied.SetResult(false);Until(()=>op.IsCompleted,"Denied request not completed");op.GetAwaiter().GetResult();
                var toggle=(CheckBox)Field(f,"chkRunAtStartup");
                Need(!toggle.Checked&&toggle.Enabled&&!(bool)Get(settings,"RunAtStartup"),"OS denial failed to revert startup UI and setting");
                Need(!(bool)Field(f,"_isDirty"),"Denied operation left a false draft");

                bool ordinary=(bool)Get(settings,"OpenPreferencesOnStartup");
                ((CheckBox)Field(f,"chkOpenMenuOnAppStart")).Checked=!ordinary;Pump(30);
                var allowed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                op=InjectToggle(f,true,allowed);
                allowed.SetResult(true);Until(()=>op.IsCompleted,"Approved request not completed");op.GetAwaiter().GetResult();
                Need(toggle.Checked&&toggle.Enabled&&(bool)Get(settings,"RunAtStartup")&&Persisted(settings,"RunAtStartup"),"Confirmed startup not committed");
                Need((bool)Field(f,"_isDirty")&&Persisted(settings,"OpenPreferencesOnStartup")==ordinary,"Immediate startup operation saved unrelated draft");
                Console.WriteLine("PASS startup denial rolls back; verified success persists only startup setting and preserves unrelated draft");
            }
            settings.GetType().GetMethod("Reload").Invoke(settings,null);
            using(var f=OpenReady(type,true))
            {
                var late=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var op=InjectToggle(f,false,late);
                Need((bool)Get(settings,"RunAtStartup"),"Pending disable changed setting");
                f.Close();Need(f.IsDisposed,"Form cannot close while OS request is active");
                late.SetResult(false);Until(()=>op.IsCompleted,"Closed operation not completed");op.GetAwaiter().GetResult();
                Need(!(bool)Get(settings,"RunAtStartup")&&!Persisted(settings,"RunAtStartup")&&Field(f,"_dirtySettingsHandler")==null,
                    "Confirmed disable after close not persisted safely");
                Console.WriteLine("PASS startup completion after close persists confirmed setting without recreating UI subscriptions");
            }
            using(var f=OpenReady(type,false))
            {
                var lateError=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var op=InjectToggle(f,true,lateError);
                f.Close();
                lateError.SetException(new InvalidOperationException("injected OS failure"));
                Until(()=>op.IsCompleted,"Closed failed operation not completed");op.GetAwaiter().GetResult();
                Need(!(bool)Get(settings,"RunAtStartup")&&!Persisted(settings,"RunAtStartup"),"Failed closed request changed persisted state");
                Console.WriteLine("PASS startup error after close does not touch dead UI or committed setting");
            }
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
        finally {if(log!=null)try{log.GetMethod("Shutdown").Invoke(null,null);}catch{}}
    }
}
