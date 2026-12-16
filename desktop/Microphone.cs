using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Halodive {
sealed class Microphone : IDisposable {
    [StructLayout(LayoutKind.Sequential,Pack=2)]
    struct Format {
        public short tag,channels;
        public int rate,bytes;
        public short align,bits,extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Header {
        public IntPtr data;
        public int length,recorded;
        public IntPtr user;
        public int flags,loops;
        public IntPtr next,reserved;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Position { public int unit,value,extra; }
    [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
    [DllImport("winmm.dll")] static extern int waveInGetDevCapsW(IntPtr id,IntPtr caps,int len);
    [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h,int id,ref Format f,IntPtr cb,IntPtr instance,int flags);
    [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h,IntPtr b,int len);
    [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h,IntPtr b,int len);
    [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h,IntPtr b,int len);
    [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInGetPosition(IntPtr h,ref Position pos,int len);
    const int capacity=32*32000;
    readonly int length=Marshal.SizeOf(typeof(Header));
    IntPtr device,buffer,header;
    bool prepared;
    static void Check(int code){
        if(code!=0)throw new Exception("Cannot open microphone ("+code+"). Choose another input in Settings.");
    }
    internal static List<string> Devices(){
        var names=new List<string>{"Windows default"};
        var mem=Marshal.AllocHGlobal(80);
        try {
            for(int i=0;i<waveInGetNumDevs();i++){
                string label=waveInGetDevCapsW(new IntPtr(i),mem,80)==0?Marshal.PtrToStringUni(mem+8):"Input "+i;
                names.Add(label);
            }
        } finally{Marshal.FreeHGlobal(mem);}
        return names;
    }
    internal Microphone(string name){
        var format=new Format{tag=1,channels=1,rate=16000,bytes=32000,align=2,bits=16};
        int index=Devices().IndexOf(name);
        if(index<0)throw new Exception("Microphone disconnected. Choose a new input in Settings.");
        try{
            Check(waveInOpen(out device,index-1,ref format,IntPtr.Zero,IntPtr.Zero,0));
            header=Marshal.AllocHGlobal(length);
            buffer=Marshal.AllocHGlobal(capacity);
            Marshal.Copy(new byte[capacity],0,buffer,capacity);
            Marshal.StructureToPtr(new Header{data=buffer,length=capacity},header,false);
            Check(waveInPrepareHeader(device,header,length));
            prepared=true;
            Check(waveInAddBuffer(device,header,length));
            Check(waveInStart(device));
        }catch{Dispose();throw;}
    }
    internal int Level(){
        var pos=new Position{unit=4};
        if(waveInGetPosition(device,ref pos,12)!=0||pos.unit!=4)return 0;
        int end=Math.Min(capacity,pos.value)&~1;
        int peak=0;
        for(int i=Math.Max(0,end-4000);i<end;i+=2)
            peak=Math.Max(peak,Math.Abs((int)Marshal.ReadInt16(buffer,i)));
        return Math.Min(100,(int)Math.Sqrt(peak*0.6));
    }
    internal MemoryStream Finish(){
        Check(waveInReset(device));
        int n=Marshal.ReadInt32(header,IntPtr.Size+4)&~1;
        if(n<6400||n>capacity)throw new Exception("Hold the button while speaking.");
        byte[] pcm=new byte[n];
        Marshal.Copy(buffer,pcm,0,n);
        int peak=0;
        for(int i=0;i<n;i+=2)peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(pcm,i)));
        if(peak<90)throw new Exception("No microphone signal. Check Settings and mute.");
        double gain=Math.Min(15,26000.0/peak);
        var stream=new MemoryStream();
        var writer=new BinaryWriter(stream);
        int padded=Math.Max(48000,n+9600);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+padded);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));writer.Write(16);
        writer.Write((short)1);writer.Write((short)1);writer.Write(16000);writer.Write(32000);
        writer.Write((short)2);writer.Write((short)16);writer.Write(Encoding.ASCII.GetBytes("data"));writer.Write(padded);
        writer.Write(new byte[3200]);
        for(int i=0;i<n;i+=2)writer.Write((short)(BitConverter.ToInt16(pcm,i)*gain));
        writer.Write(new byte[padded-n-3200]);writer.Flush();stream.Position=0;
        return stream;
    }
    public void Dispose(){
        if(device!=IntPtr.Zero){
            waveInReset(device);
            if(prepared)waveInUnprepareHeader(device,header,length);
            waveInClose(device);device=IntPtr.Zero;
        }
        Marshal.FreeHGlobal(header);Marshal.FreeHGlobal(buffer);
        header=buffer=IntPtr.Zero;
    }
    static readonly string Folder=Path.Combine(Native.Data,"voice");
    static readonly string Cli=Path.Combine(Folder,"whisper-cli.exe");
    internal static bool Installed {get{return File.Exists(Cli)&&File.Exists(Path.Combine(Folder,"base.en.bin"));}}
    internal static string Decode(Stream audio){
        using(var proc=new Process()){
            proc.StartInfo=new ProcessStartInfo(Cli,"-m base.en.bin -l en -nt -np -nf -t 4 -otxt -f -"){
                WorkingDirectory=Folder,CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=true,
                RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
            proc.Start();
            var result=proc.StandardOutput.ReadToEndAsync();
            proc.BeginErrorReadLine();
            audio.CopyTo(proc.StandardInput.BaseStream);
            proc.StandardInput.Close();
            if(!proc.WaitForExit(45000)){proc.Kill();throw new Exception("Speech recognition timed out.");}
            if(proc.ExitCode!=0)throw new Exception("Whisper could not read this audio.");
            string value=result.Result.Trim();
            if(value.StartsWith("[")||value.StartsWith("("))return "";
            return value;
        }
    }
}
}

