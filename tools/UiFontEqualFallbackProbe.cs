using System;
using System.Collections;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

internal static class UiFontEqualFallbackProbe
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static Type provider;
    private static void Need(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }
    private static void SetCulture(string name) { CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name); }
    private static void Bind(Control control) =>
        provider.GetMethod("Bind",Static).Invoke(null,new object[]{control,10f,FontStyle.Regular,GraphicsUnit.Point});
    private static void Refresh(Control control) =>
        provider.GetMethod("RefreshTree",Static,null,new[]{typeof(Control)},null).Invoke(null,new object[]{control});
    private static bool Live(Font font)
    {
        if(font==null) return false;
        try
        {
            using(var image=new Bitmap(100,40))
            using(var g=Graphics.FromImage(image))
                return g.MeasureString("Aa",font).Width > 0f; // native font use, not a cached Font property.
        }
        catch(ArgumentException){ return false; }
        catch(ObjectDisposedException){ return false; }
    }
    private static void ForceEqualFaces()
    {
        var faces=(IDictionary)provider.GetField("Faces",Static).GetValue(null);
        var face=provider.GetNestedType("Face",BindingFlags.NonPublic);
        // An isolated simulation of a Windows install missing Japanese and
        // variable-font faces. Both requested locales resolve to Segoe UI.
        foreach(string key in new[]{"Text:regular","ja:regular"})
            faces[key]=Activator.CreateInstance(face,Instance,null,new object[]{"Segoe UI",FontStyle.Regular},CultureInfo.InvariantCulture);
    }
    private static void VerifyOwned()
    {
        SetCulture("en-US");
        var label=new Label();
        Bind(label);
        var original=label.Font;
        Need(Live(original),"initial own Font usable");
        for(int i=0;i<12;i++)
        {
            SetCulture(i%2==0?"ja-JP":"en-US");
            Refresh(label); Bind(label);
            Need(ReferenceEquals(original,label.Font),"equal locale refresh must retain actual owned Font");
            Need(Live(label.Font),"equal locale refresh disposed the live Font");
        }
        label.Dispose();
        Need(!Live(original),"owned Font must be released on control disposal");
        Console.WriteLine("PASS owned equal-fallback font: retained 12 switches, alive until Dispose");
    }
    private static void VerifyExternal()
    {
        SetCulture("en-US");
        using(var external=new Font("Segoe UI",10f,FontStyle.Regular,GraphicsUnit.Point))
        {
            var form=new Form { Font=external };
            Bind(form);
            Need(Live(external) && Live(form.Font),"initial equal external Font remains valid");
            for(int i=0;i<12;i++)
            {
                SetCulture(i%2==0?"ja-JP":"en-US");
                Refresh(form); Bind(form);
                Need(Live(form.Font) && Live(external),"equal external Font disposed on refresh");
            }
            form.Dispose();
            Need(Live(external),"provider must not dispose external equal Font");
        }
        Console.WriteLine("PASS external equal font retained through owner disposal");
    }
    private static void VerifyNestedMenu()
    {
        SetCulture("en-US");
        var root=new ContextMenuStrip();
        var submenu=new ToolStripMenuItem("Parent");
        submenu.DropDownItems.Add(new ToolStripMenuItem("Leaf"));
        root.Items.Add(submenu);
        Bind(root);
        var drop=submenu.DropDown;
        var rootFont=root.Font;
        var subFont=drop.Font;
        Need(Live(rootFont) && Live(subFont),"initial nested menu fonts live");
        for(int i=0;i<12;i++)
        {
            SetCulture(i%2==0?"ja-JP":"en-US");
            Refresh(root); Bind(root);
            Need(ReferenceEquals(rootFont,root.Font),"root equal font reference changed");
            Need(ReferenceEquals(subFont,drop.Font),"submenu equal font reference changed");
            Need(Live(root.Font)&&Live(drop.Font),"nested menu references disposed by refresh");
        }
        root.Dispose();
        if(!drop.IsDisposed) drop.Dispose();
        Need(!Live(rootFont),"menu owned Font must be released on dispose");
        // A submenu may use its parent Font rather than explicit ownership;
        // that reference is also retired once its owning root is disposed.
        Need(!Live(subFont),"submenu owned/inherited font must be released on owners' disposal");
        Console.WriteLine("PASS nested menu equal fallback, notes on ambient ownership and disposal");
    }
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            provider=Assembly.LoadFrom(Path.GetFullPath(args[0])).GetType("Kiritori.Helpers.UiFont",true);
            ForceEqualFaces();
            VerifyOwned(); VerifyExternal(); VerifyNestedMenu();
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex.GetBaseException());
            return 1;
        }
    }
}
