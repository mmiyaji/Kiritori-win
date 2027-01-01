using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Reflection;

internal static class AnnotationHighlighterSamplingProbe {
 const BindingFlags All=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
 static Type type,shapeType,kindType;
 static MethodInfo append;
 static void Set(object shape,string name,object value)=>shapeType.GetField(name,All).SetValue(shape,value);
 static object Get(object shape,string name)=>shapeType.GetField(name,All).GetValue(shape);
 static object NewShape(string kind,int width,Point start) {
  var shape=Activator.CreateInstance(shapeType,true);
  Set(shape,"Kind",Enum.Parse(kindType,kind));Set(shape,"StrokeWidth",width);Set(shape,"Start",start);Set(shape,"End",start);
  Set(shape,"StrokePoints",new List<Point>{start});return shape;
 }
 static double Distance(Point p,Point a,Point b){
  double dx=b.X-a.X,dy=b.Y-a.Y,l=dx*dx+dy*dy;
  double f=l==0?0:Math.Max(0,Math.Min(1,((p.X-a.X)*dx+(p.Y-a.Y)*dy)/l));
  double x=p.X-a.X-f*dx,y=p.Y-a.Y-f*dy;
  return Math.Sqrt(x*x+y*y);
 }
 static void Assert(bool b,string message){if(!b)throw new Exception(message);}
 static void Measure(string label,string kind,int width,List<Point> input,bool expectFull,double error,bool enforce){
  var shape=NewShape(kind,width,input[0]);int consumed=1;var sw=Stopwatch.StartNew();double maxAppend=0;
  for(;consumed<input.Count;){
   var point=input[consumed++];var tick=Stopwatch.GetTimestamp();
   bool more=(bool)append.Invoke(null,new object[]{shape,point});
   maxAppend=Math.Max(maxAppend,(Stopwatch.GetTimestamp()-tick)*1000d/Stopwatch.Frequency);
   if(!more)break;
  }
  sw.Stop();var retained=(IList)Get(shape,"StrokePoints");
  double maxError=0;int at=0;
  // Find matching retained vertices in their original sequence; calculate
  // deviation against the precise segment representing each dropped sample.
  for(int j=1;j<retained.Count;j++){
   int end=at+1;while(end<consumed&&(Point)retained[j]!=input[end])end++;
   Assert(end<consumed,"retained vertex not in chronological input");
   for(int q=at;q<=end;q++)maxError=Math.Max(maxError,Distance(input[q],(Point)retained[j-1],(Point)retained[j]));
   at=end;
  }
  // Trailing exact duplicates may still have been consumed.
  for(int i=at;i<consumed;i++)maxError=Math.Max(maxError,Distance(input[i],(Point)retained[retained.Count-1],(Point)retained[retained.Count-1]));
  Console.WriteLine("{0}: consumed={1}/{2} retained={3} endpoint={4} error={5:F3}px time={6:F2}ms maxAppend={7:F3}ms",
   label,consumed,input.Count,retained.Count,retained[retained.Count-1],maxError,sw.Elapsed.TotalMilliseconds,maxAppend);
  if(enforce){
   Assert(retained.Count<=(kind=="Highlighter"?1024:4096),label+" cap");
   Assert((Point)retained[retained.Count-1]==input[consumed-1],label+" last point");
   Assert((consumed==input.Count)==expectFull,label+" unexpected early cap or unbounded irreducible path");
   Assert(maxError<=error+1e-6,label+" geometric error");
   if(expectFull&&kind=="Highlighter")
   {
    Set(shape,"StrokeColor",Color.Red);
    using(var bitmap=new Bitmap(3840,240))
    using(var g=Graphics.FromImage(bitmap))
    {
     g.Clear(Color.White);g.SmoothingMode=SmoothingMode.AntiAlias;
     var renderWatch=Stopwatch.StartNew();
     type.GetMethod("DrawStrokeShape",All).Invoke(null,new[]{(object)g,shape});
     renderWatch.Stop();
     // All the sampled centerline pixels of the original gesture must remain
     // marked once, without doubled alpha from the simplified path.
     for(int i=0;i<input.Count;i+=7){
      var point=input[i];var c=bitmap.GetPixel(point.X,point.Y);
      Assert(c.R==255&&c.G>=155&&c.G<=165&&c.B==c.G,label+" lost/doubled marker at "+point+" "+c);
     }
     Console.WriteLine("PASS "+label+" actual 4K render single-pass alpha, render_ms="+renderWatch.Elapsed.TotalMilliseconds.ToString("F2"));
    }
   }
  }
 }
 static int Main(string[] args){
  try{
   type=Assembly.LoadFrom(args[0]).GetType("Kiritori.SnapWindow",true);
   shapeType=type.GetNestedType("AnnotationShape",BindingFlags.NonPublic);
   kindType=type.GetNestedType("AnnotationShapeKind",BindingFlags.NonPublic);
   append=type.GetMethod("AppendStrokePoint",All);
   bool enforce=args.Length>1&&args[1]=="after";
   var jitter=new List<Point>();
   for(int x=0;x<3840;x++)for(int k=0;k<8;k++)jitter.Add(new Point(x,100+(x%2)));
   Measure("4K slow 8 repeats + 1px jitter","Highlighter",16,jitter,true,2,enforce);
   var stationary=new List<Point>();
   for(int x=0;x<1800;x++)for(int k=0;k<6;k++)stationary.Add(new Point(x,100+(k%2)));
   Measure("1800px high frequency alternating 1px jitter","Highlighter",16,stationary,true,2,enforce);
   var severe=new List<Point>();
   for(int x=0;x<2000;x++)severe.Add(new Point(x,100+30*(x%2)));
   Measure("irreducible 30px zigzag","Highlighter",16,severe,false,0,enforce);
   var pen=new List<Point>();for(int x=0;x<5000;x++)pen.Add(new Point(x,100+(x%2)));
   Measure("fine Pen 1px detail","Pen",16,pen,false,0.5,enforce);
   Measure("thin highlighter 2px preserves fine detail","Highlighter",2,pen,false,0.5,enforce);
   return 0;
  }catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
 }
}
