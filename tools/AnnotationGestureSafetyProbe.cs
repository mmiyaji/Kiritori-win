using System;
using System.Collections;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
internal static class AnnotationGestureSafetyProbe {
const BindingFlags Instance=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance;
static Type t;
static object Call(object w,string n,params object[] args){return t.GetMethod(n,Instance).Invoke(w,args);}
static object Get(object w,string n){return t.GetField(n,Instance).GetValue(w);}
static void Set(object w,string n,object v){t.GetField(n,Instance).SetValue(w,v);}
static object EnumValue(string type,string val){return Enum.Parse(t.GetNestedType(type,BindingFlags.NonPublic),val);}
static Bitmap Source() {
var b=new Bitmap(1400,300,PixelFormat.Format32bppArgb);
for(int y=0;y<b.Height;y++)for(int x=0;x<b.Width;x++)b.SetPixel(x,y,Color.FromArgb(255,(x*19+y*3)%256,(x*7+y*31)%256,(x*13+y*17)%256));
return b;
}
static void Assert(bool result,string message){if(!result)throw new Exception(message);}
static Point Map(object w,Point pt){
var args=new object[]{Rectangle.Empty,null}; Assert((bool)Call(w,"TryGetDisplayImageRect",args),"display rect");
return (Point)Call(w,"ImagePointToClientPoint",(Rectangle)args[0],((Bitmap)args[1]).Size,pt);
}
static IList Shapes(object w)=>(IList)Get(w,"_annotations");
static void Input(object w,string suffix,Point p){
var client=Map(w,p);
Call(w,"PictureBox1_Mouse"+suffix+"Annotations",Get(w,"pictureBox1"),new MouseEventArgs(MouseButtons.Left,1,client.X,client.Y,0));
}
static void SetTool(object w,string tool)=>Call(w,"SetAnnotationTool",EnumValue("AnnotationTool",tool));
static bool RawPixel(object w,Bitmap src,Point p){
using(var clone=(Bitmap)Call(w,"GetCurrentBitmapClone")){
Assert(clone!=null,"committed result absent");
return clone.GetPixel(p.X,p.Y).ToArgb()==src.GetPixel(p.X,p.Y).ToArgb();
}}
static void AssertBlocked(Form w,TextWriter log,string label) {
Assert((bool)Get(w,"_annotationDragging"),label+" not active");
using(var result=(Bitmap)Call(w,"GetCurrentBitmapClone"))
Assert(result==null,label+" export returned image");
bool modal=false;
Call(w,"SaveCurrentImage",new Func<SaveFileDialog,DialogResult>(d=>{modal=true;return DialogResult.Cancel;}));
Assert(!modal,label+" save opened modal");
Call(w,"PrintCurrentImage",new Func<PrintDialog,DialogResult>(d=>{modal=true;return DialogResult.Cancel;}));
Assert(!modal,label+" print opened modal");
Assert(!(bool)Call(w,"SavePostCaptureImage",false),label+" automatic save succeeded");
Assert(!(bool)((Task<bool>)Call(w,"RunPostCaptureOcrAsync",false)).GetAwaiter().GetResult(),label+" OCR succeeded");
Assert(!(bool)Call(w,"CanOutputAnnotationGesture",false),label+" original-output gate");
Assert(!(bool)Call(w,"CopyOriginalImageToClipboard",false),label+" explicit original output succeeded");
Assert((bool)Get(w,"_annotationDragging"),label+" guard changed gesture");
log.WriteLine("PASS "+label+" shared output/save/post-save/print/OCR rejected before dialog or side effect");
}
[STAThread] static int Main(string[] args){
using(var log=new StreamWriter(args[1],false)){
log.AutoFlush=true;
try{
Environment.SetEnvironmentVariable("TEMP",Path.GetDirectoryName(args[1]));
Environment.SetEnvironmentVariable("TMP",Path.GetDirectoryName(args[1]));
Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
t=Assembly.LoadFrom(args[0]).GetType("Kiritori.SnapWindow",true);
using(var w=(Form)Activator.CreateInstance(t,new object[]{null})){
var src=Source();
Call(w,"SetImageAndResetZoom",src,null);w.Show();Application.DoEvents();
Call(w,"EnterAnnotationMode");Set(w,"OverlayEnabled",false);SetTool(w,"Mosaic");
Input(w,"Down",new Point(20,20));Input(w,"Move",new Point(100,100));
AssertBlocked(w,log,"active creation");
// Shared output gate independently verified above. Actual cut handler now
// must return without calling Clipboard.SetImage or closing the form.
Call(w,"cutCtrlXToolStripMenuItem_Click",w,EventArgs.Empty);
Assert(!w.IsDisposed && w.Visible && (bool)Get(w,"_annotationDragging"),"Cut closed or changed active gesture");
Call(w,"saveImageToolStripMenuItem_Click",w,EventArgs.Empty);
Assert((bool)Get(w,"_annotationDragging"),"actual Save menu acquired modal/cancelled gesture");
Assert(!string.IsNullOrEmpty((string)Get(w,"_overlayText")),"blocked-output feedback suppressed with overlays off");
log.WriteLine("PASS actual Cut and Save command handlers during active geometry");
Input(w,"Up",new Point(100,100));
var sample=new Point(43,43);
Assert(Shapes(w).Count==1&&!RawPixel(w,src,sample),"completed mask failed");
log.WriteLine("PASS actual down/move/up committed masked pixel");
// Save must use the committed snapshot from before its modal callback,
// not recompute after nested UI actions change the annotation collection.
var savedPath=Path.Combine(Path.GetDirectoryName(args[1]),"pre-dialog-snapshot.png");
Call(w,"SaveCurrentImage",new Func<SaveFileDialog,DialogResult>(dialog=>{
    dialog.FileName=savedPath; Call(w,"ClearAnnotations"); return DialogResult.OK;
}));
Assert(Shapes(w).Count==0,"save reentrancy fixture did not clear annotation");
using(var saved=new Bitmap(savedPath)) Assert(saved.GetPixel(sample.X,sample.Y).ToArgb()!=src.GetPixel(sample.X,sample.Y).ToArgb(),"Save re-exported raw after modal edit");
Call(w,"UndoLastAnnotation");Assert(Shapes(w).Count==1&&!RawPixel(w,src,sample),"undo save fixture");
log.WriteLine("PASS pre-dialog committed save snapshot survives synthetic reentrant clear");
SetTool(w,"Move");
Input(w,"Down",sample);Input(w,"Move",new Point(103,43));AssertBlocked(w,log,"active movement");Call(w,"CancelAnnotationDrag");
Assert(!RawPixel(w,src,sample),"cancelled move changed committed mask");
// Put an actual redo operation in history before aborting invalid resize.
SetTool(w,"Mosaic");Input(w,"Down",new Point(150,20));Input(w,"Move",new Point(220,90));Input(w,"Up",new Point(220,90));
Assert(Shapes(w).Count==2,"second mask not created");
Call(w,"UndoLastAnnotation");Assert(Shapes(w).Count==1,"undo setup");
int undo=((IList)Get(w,"_annotationUndoHistory")).Count,redo=((IList)Get(w,"_annotationRedoHistory")).Count;
Assert(redo>0,"redo setup");
SetTool(w,"Move");
// Select first, then drag its visible bottom-right handle.
Input(w,"Down",sample);Input(w,"Up",sample);
Input(w,"Down",new Point(100,100));Input(w,"Move",new Point(22,22));AssertBlocked(w,log,"active collapsed resize");
Input(w,"Up",new Point(22,22));
Assert(Shapes(w).Count==1&&!RawPixel(w,src,sample),"invalid resize removed or exposed mask");
Assert(((IList)Get(w,"_annotationUndoHistory")).Count==undo&&((IList)Get(w,"_annotationRedoHistory")).Count==redo,"invalid resize mutated history");
Call(w,"RedoAnnotation");Assert(Shapes(w).Count==2,"redo chain lost");
Call(w,"UndoLastAnnotation");Assert(Shapes(w).Count==1&&!RawPixel(w,src,sample),"undo chain lost");
Input(w,"Down",sample);Input(w,"Up",sample);Call(w,"DeleteSelectedAnnotation");
Assert(Shapes(w).Count==0&&RawPixel(w,src,sample),"explicit delete failed");
Call(w,"UndoLastAnnotation");Assert(Shapes(w).Count==1&&!RawPixel(w,src,sample),"explicit delete undo failed");
Call(w,"RedoAnnotation");Assert(Shapes(w).Count==0&&RawPixel(w,src,sample),"explicit delete redo failed");
log.WriteLine("PASS invalid resize rollback, unchanged undo/redo, explicit delete + undo/redo");
Call(w,"ClearAnnotationHistory");SetTool(w,"Highlighter");
Point first=new Point(20,100);
Input(w,"Down",first);
var appendType=t.GetNestedType("AnnotationShape",BindingFlags.NonPublic);
var strokeField=appendType.GetField("StrokePoints",Instance);
var shapeType=appendType.GetField("StrokeWidth",Instance);
var preview=Get(w,"_annotationPreview");shapeType.SetValue(preview,16);
var expected=new System.Collections.Generic.List<Point>();expected.Add(first);
// Old every-other algorithm deletes all alternating peaks. At the hard
// cap all high-frequency extrema must still exist, and auto-finish is visible.
for(int i=1;i<=1300 && (bool)Get(w,"_annotationDragging");i++){
var p=new Point(20+i,100+((i%2)*30));
expected.Add(p);Input(w,"Move",p);
}
Assert(!(bool)Get(w,"_annotationDragging"),"irreducible highlighter did not auto-finish");
Assert(!string.IsNullOrEmpty((string)Get(w,"_overlayText")),"cap feedback suppressed with overlays off");
Assert(Shapes(w).Count==1,"auto-finish committed multiple shapes");
var stroke=(IList)strokeField.GetValue(Shapes(w)[0]);
Assert(stroke.Count==1024&&expected.Count==1024,"auto-finish point cap");
for(int i=0;i<expected.Count;i++)Assert((Point)stroke[i]==expected[i],"lost extrema at "+i);
Assert(((IList)Get(w,"_annotationUndoHistory")).Count==1,"physical gesture not single history transaction");
Input(w,"Move",new Point(1300,150));Input(w,"Up",new Point(1300,150));
Assert(Shapes(w).Count==1&&((IList)Get(w,"_annotationUndoHistory")).Count==1,"post-cap mouse movement created extra edit");
Call(w,"UndoLastAnnotation");Assert(Shapes(w).Count==0,"one undo did not remove entire stroke");
Call(w,"RedoAnnotation");Assert(Shapes(w).Count==1,"redo lost stroke");
log.WriteLine("PASS 1024 irreducible zigzag extrema preserved, explicit cap auto-finish once, accepted endpoint and one undo");
// A low-error sequence legitimately benefits from bounded geometric
// simplification. All discarded points must lie within 0.5 source pixel
// of their neighboring retained segment, no compounding approximation.
var small=Call(w,"CreateAnnotationShape",EnumValue("AnnotationTool","Highlighter"),new Point(0,0),new Point(0,0));
var append=t.GetMethod("AppendStrokePoint",BindingFlags.Static|BindingFlags.NonPublic);
var original=new System.Collections.Generic.List<Point>{new Point(0,0)};
for(int i=1;i<2400;i++){
int group=(i-1)/3,part=(i-1)%3;
var candidate=part==0?new Point(group*4+1,1):part==1?new Point(group*4+3,2):new Point(group*4+4,0);
original.Add(candidate);
if(!(bool)append.Invoke(null,new object[]{small,candidate}))break;
}
var simplified=(IList)strokeField.GetValue(small);
Assert(original.Count>1024&&simplified.Count<=1024,"near-collinear simplification offered no safe extension");
int j=0;
foreach(var point in original){
while(j+1<simplified.Count&&((Point)simplified[j+1]).X<point.X)j++;
if((Point)simplified[j]==point||(j+1<simplified.Count&&(Point)simplified[j+1]==point))continue;
Assert(j+1<simplified.Count,"missing last endpoint");
var a=(Point)simplified[j];var b=(Point)simplified[j+1];
double dx=b.X-a.X,dy=b.Y-a.Y;double f=((point.X-a.X)*dx+(point.Y-a.Y)*dy)/(dx*dx+dy*dy);
double px=point.X-a.X-f*dx,py=point.Y-a.Y-f*dy;
Assert(f>=0&&f<=1&&px*px+py*py<=0.250001,"simplification exceeded half-source-pixel error at "+point);
}
Assert((Point)simplified[simplified.Count-1]==original[original.Count-1],"simplification lost accepted endpoint");
log.WriteLine("PASS geometry-aware sampling {0} original -> {1} retained, <=0.5 source pixel error",original.Count,simplified.Count);
// A synthetic composition marker exercises existing IME output semantics
// without interacting with the actual system IME or clipboard.
SetTool(w,"Text");
Assert((bool)Call(w,"BeginInlineText",null,new Point(200,50)),"inline text begin");
var editor=(TextBox)Get(w,"_inlineTextEditor");editor.Text="Synthetic text";
var composing=editor.GetType().GetProperty("IsComposing",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
composing.SetValue(editor,true,null);
using(var output=(Bitmap)Call(w,"GetCurrentBitmapClone")) Assert(output==null,"IME composition exported");
bool modal=false;
Call(w,"SaveCurrentImage",new Func<SaveFileDialog,DialogResult>(d=>{modal=true;return DialogResult.Cancel;}));
Assert(!modal&&ReferenceEquals(Get(w,"_inlineTextEditor"),editor),"IME save dialog lost composition");
composing.SetValue(editor,false,null);
using(var output=(Bitmap)Call(w,"GetCurrentBitmapClone")) Assert(output!=null,"completed inline text not exportable");
Assert(Get(w,"_inlineTextEditor")==null,"completed inline edit did not commit");
log.WriteLine("PASS existing inline IME blocked before Save dialog, completed draft commits before output");
w.Close();
}
return 0;
}catch(Exception e){log.WriteLine(e.GetBaseException());return 1;}
}
}
}
