using System;using System.Collections.Generic;using System.IO;using System.Drawing;using System.Reflection;using System.Diagnostics;
class GifExactBenchmark {
 static int Main(string[] a) {
 try { var method=Assembly.LoadFrom(a[0]).GetType("Kiritori.Services.Recording.GifWriter",true).GetMethod("SaveAnimatedGif");
 foreach(string scene in new[]{"static","region","scroll","motion","subpixel"}){
 var frames=new List<Bitmap>(); var delays=new List<int>();
 try{var inputs=Directory.GetFiles(Path.Combine(a[1],scene),"orig*.png"); Array.Sort(inputs);
 foreach(var path in inputs){frames.Add(new Bitmap(path));delays.Add(10);}
 Directory.CreateDirectory(a[2]);string output=Path.Combine(a[2],scene+".gif");var sw=Stopwatch.StartNew();
 method.Invoke(null,new object[]{frames,delays,output,true});sw.Stop(); Console.WriteLine(scene+","+new FileInfo(output).Length+","+sw.ElapsedMilliseconds);}
 finally{foreach(var f in frames)f.Dispose();}
 }return 0;}catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
 }
}
