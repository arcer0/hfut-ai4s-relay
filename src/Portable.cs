using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using System.Security.Cryptography;
using System.Reflection;

[assembly: AssemblyTitle("AI4S")]
[assembly: AssemblyProduct("AI4S")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0")]
[assembly: AssemblyInformationalVersion("1.0.0")]

internal sealed partial class RelayStatus {
    static readonly string Files=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"runtime");
    static readonly string Extension=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"edge");
    Process worker;
    static ProcessStartInfo LocalNode(string command){
        var si=new ProcessStartInfo(Path.Combine(Files,"node.exe"),command){
            WorkingDirectory=Files, UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,WindowStyle=ProcessWindowStyle.Hidden
        };
        si.EnvironmentVariables.Remove("NODE_OPTIONS");
        si.EnvironmentVariables.Remove("NODE_PATH");
        return si;
    }
    void StartNode(){
        if(worker==null||worker.HasExited)worker=Process.Start(LocalNode("index.js"));
    }
    void CloseNode(){
        if(worker!=null){
            try{if(!worker.HasExited)worker.StandardInput.Close();}catch{}
            worker.Dispose();worker=null;
        }
    }
    static void OpenEdge(string url){
        foreach(var f in new[]{Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.LocalApplicationData}){
            var exe=Path.Combine(Environment.GetFolderPath(f),@"Microsoft\Edge\Application\msedge.exe");
            if(File.Exists(exe)){Process.Start(new ProcessStartInfo(exe,url){UseShellExecute=true});return;}
        }
        throw new InvalidOperationException("请先安装 Microsoft Edge。");
    }
    static void Prepare(){
        foreach(var f in new[]{"node.exe","index.js","complete-stream.js","hfut.ico",@"node_modules\ws\index.js"}){
            if(!File.Exists(Path.Combine(Files,f)))throw new FileNotFoundException();
        }
        foreach(var f in new[]{"manifest.json","open.js","bridge.js"}){
            if(!File.Exists(Path.Combine(Extension,f)))throw new FileNotFoundException();
        }
        var pair=Path.Combine(Extension,"pair.js");
        if(!File.Exists(pair)){
            var bytes=new byte[32];
            using(var generator=RandomNumberGenerator.Create())generator.GetBytes(bytes);
            var value=BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
            using(var f=new FileStream(pair,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var w=new StreamWriter(f,new UTF8Encoding(false)))w.WriteLine("const PAIR=\""+value+"\";");
        }
    }
}
