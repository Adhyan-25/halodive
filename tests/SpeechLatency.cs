using System;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Speech.AudioFormat;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Controls;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

// Run against a packaged desktop from an empty benchmark folder.
partial class SpeechLatency
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr id);
    [DllImport("user32.dll")] static extern bool HideCaret(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int id,IntPtr w,IntPtr l);
    const BindingFlags Flags = BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static object app;
    static Window shell;
    static string root;
    static bool fast;
    static object Get(string key) { return app.GetType().GetField(key,Flags).GetValue(app); }
    static void Set(string key,object value) { app.GetType().GetField(key,Flags).SetValue(app,value); }
    static void Call(string key,params object[] args) { app.GetType().GetMethod(key,Flags).Invoke(app,args); }
    static long Now() {return (long)(Stopwatch.GetTimestamp() * (1000000.0/Stopwatch.Frequency));}
    static long pixels;
    static int firstLine;
    static int initial;
    static bool measuring;
    static Forms.TextBox box;
    static Forms.Form form;
    static int Line() {return (int)SendMessage(box.Handle,0xce,IntPtr.Zero,IntPtr.Zero);}

    // Sample the glyphs at the start of the first visible line. Ignore
    // borders, the caret, pointer, scrollbar animation and the status label.
    static int Hash()
    {
        using (var bmp=new Drawing.Bitmap(box.Width,box.Height))
        {
            box.DrawToBitmap(bmp,new Drawing.Rectangle(0,0,bmp.Width,bmp.Height));
            int hash=17;
            for(int y=3;y<26;y+=2)
                for(int x=8;x<107;x++) hash=unchecked(hash*31+bitmapBit(bmp,x,y));
            return hash;
        }
    }
    static int bitmapBit(Drawing.Bitmap bitmap,int x,int y) {return bitmap.GetPixel(x,y).R<128?1:0;}

    static async Task<object> Target(Assembly source)
    {
        var ready=new TaskCompletionSource<IntPtr>();
        var thread=new System.Threading.Thread(() => {
            form=new Forms.Form {StartPosition=Forms.FormStartPosition.Manual, Left=-18000,Top=-18000,
                Text="Synthetic rows", ShowInTaskbar=false, ClientSize=new Drawing.Size(520,320)};
            box=new Forms.TextBox {Multiline=true, ReadOnly=true, Dock=Forms.DockStyle.Fill,
                Font=new Drawing.Font("Consolas",15), ScrollBars=Forms.ScrollBars.Vertical,
                Lines=Enumerable.Range(1,700).Select(i=>i.ToString("000")+"    Sample document row").ToArray()};
            form.Controls.Add(box);
            box.GotFocus+=delegate {HideCaret(box.Handle);};
            var watcher=new Forms.Timer {Interval=8};
            watcher.Tick+=delegate {
                if(measuring && Line()>firstLine && Hash()!=initial) {
                    System.Threading.Interlocked.Exchange(ref pixels,Now());
                    measuring=false;
                }
            };
            form.Shown+=delegate {watcher.Start();ready.SetResult(form.Handle);};
            Forms.Application.Run(form);
        });
        thread.IsBackground=true;
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        var h=await ready.Task;
        var p=Process.GetCurrentProcess();
        var t=source.GetType("Halodive.Target");
        var target=Activator.CreateInstance(t,true);
        t.GetField("Handle").SetValue(target,h.ToInt64());
        t.GetField("Pid").SetValue(target,p.Id);
        t.GetField("Started").SetValue(target,p.StartTime.ToFileTimeUtc());
        t.GetField("App").SetValue(target,"SpeechLatency");
        t.GetField("Title").SetValue(target,"Synthetic rows");
        var data=new { hwnd=h.ToInt64(), pid=p.Id, started=p.StartTime.ToFileTimeUtc() };
        File.WriteAllText(Path.Combine(root,"fixture.json"),new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(data));
        return target;
    }
    static void CheckFailure()
    {
        string path=Path.Combine(root,"failure");
        if(File.Exists(path)) {
            if(File.Exists(Path.Combine(root,"simulation"))) {
                var link=Get("stream");
                Console.WriteLine("Simulation state {0}, seq={1}",((TextBlock)shell.FindName("Status")).Text,
                    link==null?null:link.GetType().GetField("Seq",Flags).GetValue(link));
                foreach(var block in ((StackPanel)shell.FindName("Log")).Children.OfType<TextBlock>().Take(3))
                    Console.WriteLine(String.Concat(block.Inlines.OfType<System.Windows.Documents.Run>().Select(r=>r.Text)));
            }
            throw new Exception(File.ReadAllText(path));
        }
    }
    static async Task WaitFor(string file, int timeout)
    {
        var t=Stopwatch.StartNew();
        while(!File.Exists(Path.Combine(root,file))) {
            CheckFailure();
            if(t.ElapsedMilliseconds>timeout || !(bool)Get("handsFree"))
                throw new Exception("Timed out waiting for "+file+" · "+((TextBlock)shell.FindName("Status")).Text);
            await Task.Delay(10);
        }
    }
    static string LastAnswer()
    {
        var panel=(StackPanel)shell.FindName("Log");
        var reply=panel.Children.OfType<TextBlock>().LastOrDefault(b=>
            System.Windows.Automation.AutomationProperties.GetName(b)=="Halodive activity");
        return reply==null ? "" : String.Concat(reply.Inlines.OfType<System.Windows.Documents.Run>().Select(r=>r.Text));
    }
    static byte[] Audio(string text)
    {
        byte[] audio;
        using(var data=new MemoryStream())
        using(var synth=new SpeechSynthesizer())
        {
            synth.SetOutputToAudioStream(data,new SpeechAudioFormatInfo(16000,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
            synth.Speak(text);
            synth.SetOutputToNull();
            audio=data.ToArray();
        }
        return audio;
    }
    static async Task Measure(Assembly source,int n,string option)
    {
        bool chrome = option=="chrome" || option=="headset";
        bool astra=IsLive(option);
        byte[] audio=Audio("scroll down");
        int end=audio.Length-2;
        while(end>0 && Math.Abs((int)BitConverter.ToInt16(audio,end))<90) end-=2;
        var target=chrome ? await ChromeTarget(source) : await Target(source);
        var prefs=Get("prefs");
        string vendor=option=="simulation"?"OpenAI":"ChatGPT";
        prefs.GetType().GetField("Vendor").SetValue(prefs,vendor);
        prefs.GetType().GetField("Model").SetValue(prefs,"gpt-6.1-terra");
        Set("apiKey",""); Set("liveTarget",target); Set("liveVendor",vendor); Set("liveModel","gpt-6.1-terra");
        // Use the same preloaded local speech decoder as a normal Live view.
        // Gate automatic input until StartVoice receives the synthetic PCM.
        if(astra) prefs.GetType().GetField("Realtime").SetValue(prefs,true);
        if(fast) prefs.GetType().GetField("FastVoice").SetValue(prefs,true);
        Call("BeginListening"); Set("resumeAt",long.MaxValue);
        Call("ResetWindowFeed"); Call("WarmWorker");
        Action<byte[]> inject = data => {
            if(Get("mic")!=null) ((IDisposable)Get("mic")).Dispose();
            Set("mic",Activator.CreateInstance(source.GetType("Halodive.Microphone"),Flags,null,
                    new object[]{new MemoryStream(data)},null));
        };
        if(astra) {
            inject(new byte[32000]);
            Call("BeginStream");
        }
        var stamp=Stopwatch.StartNew();
        while(!File.Exists(Path.Combine(root,"ready"))) {
            CheckFailure();
            if(stamp.ElapsedMilliseconds>20000 || !(bool)Get("handsFree")) throw new Exception("ChatGPT startup timeout");
            await Task.Delay(35);
        }
        if(chrome) {
            await ChromeTest(source,option=="headset",inject,audio);
            return;
        }
        if(option=="simulation") await Task.Delay(1100);
        if(option=="sequence") {
            File.WriteAllText(Path.Combine(root,"route"),"sequence");
            for(int i=0;i<n;i++) {
                box.Invoke(new Action(()=>{firstLine=Line();initial=Hash();pixels=0;measuring=true;}));
                inject(Audio("scroll down and then scroll down"));
                stamp.Restart();
                while(!File.Exists(Path.Combine(root,"complete")) || Get("process")!=null) {
                    CheckFailure();
                    if(stamp.ElapsedMilliseconds>15000 || !(bool)Get("handsFree")) throw new Exception("Sequence timeout");
                    await Task.Delay(20);
                }
                File.Delete(Path.Combine(root,"complete"));
                int moved=(int)box.Invoke(new Func<int>(Line))-firstLine;
                int count=File.ReadAllLines(Path.Combine(root,"stages.jsonl")).Length;
                if(count!=2*(i+1) || moved<=0 || pixels==0) throw new Exception("Expected two scrolls per phrase, got "+count+" total");
                Console.WriteLine("PASS two scrolls in one utterance, advanced {0} lines", moved);
            }
            var session=Get("stream");
            var pair=Audio("scroll down and then scroll down");
            File.WriteAllText(Path.Combine(root,"hold-next"),"");
            inject(pair);
            await WaitFor("blocked",8000);
            await Task.Delay(pair.Length/32+300);
            if(Get("process")==null) throw new Exception("Expected a running desktop action");
            box.Invoke(new Action(()=>{firstLine=Line();initial=Hash();pixels=0;measuring=true;}));
            inject(audio);
            await WaitFor("interrupts",3000);
            await WaitFor("complete",7000);
            await Task.Delay(400);
            CheckFailure();
            if(Get("stream")!=session || Get("process")!=null || pixels==0 ||
                File.ReadAllLines(Path.Combine(root,"stages.jsonl")).Length!=2*n+2)
                throw new Exception("Old sequence continued or replacement failed");
            Console.WriteLine("PASS interrupted a running desktop action, skipped the tail and accepted a new command");
            return;
        }
        Console.WriteLine("{0} ready in {1} ms.",option=="simulation"?"Local simulation":"ChatGPT",File.ReadAllText(Path.Combine(root,"ready")));
        if(option=="interrupt") {
            File.WriteAllText(Path.Combine(root,"route"),option);
            var stream=Get("stream");
            var question=Audio("Which two row numbers in this window add up to thirteen?");
            var cancel=Audio("cancel task");
            for(int i=0;i<n;i++) {
                bool explicitCancel=i%2!=0;
                foreach(string name in new[]{"aborted","inflight","interrupts","complete","cancel-ack"})
                    File.Delete(Path.Combine(root,name));
                box.Invoke(new Action(()=>{firstLine=Line();initial=Hash();pixels=0;measuring=true;}));
                inject(question);
                await WaitFor("inflight",16000);
                long onset=Now();
                inject(explicitCancel ? cancel : audio);
                await WaitFor("aborted",3000);
                await WaitFor("interrupts",3000);
                if(explicitCancel) {
                    await Task.Delay(cancel.Length/32+650);
                    CheckFailure();
                    if(File.ReadAllLines(Path.Combine(root,"interrupts")).Length!=2)
                        throw new Exception("Cancel phrase not recognized locally");
                    inject(audio);
                }
                await WaitFor("complete",8000);
                await WaitFor("cancel-ack",3000);
                await Task.Delay(500);
                CheckFailure();
                int count=File.ReadAllLines(Path.Combine(root,"stages.jsonl")).Length;
                if(count!=i+1 || pixels==0 || !(bool)Get("handsFree") || stream!=Get("stream"))
                    throw new Exception("Expected exactly one replacement scroll in the same session");
                long aborted=Int64.Parse(File.ReadAllText(Path.Combine(root,"aborted")));
                if(aborted<onset || aborted>=pixels) throw new Exception("Replacement did not interrupt the previous request");
                long ack=Int64.Parse(File.ReadAllText(Path.Combine(root,"cancel-ack")));
                Console.WriteLine("PASS {0}, {1:0} ms from new clip to cancellation, {2:0} ms to Codex acknowledgement, same stream, one scroll",
                                  explicitCancel?"cancel task then follow-up":"direct replacement",(aborted-onset)/1000.0,(ack-onset)/1000.0);
            }
            return;
        }
        if(option=="reason") {
            File.WriteAllText(Path.Combine(root,"route"),option);
            audio=Audio("Tell me just the name of the team with the biggest increase from April to May");
            end=audio.Length-2;
            while(end>0 && Math.Abs((int)BitConverter.ToInt16(audio,end))<90) end-=2;
            string[] names={"Ocean","Pine","Lake"};
            var panel=(StackPanel)shell.FindName("Log");
            var results=new long[n];
            for(int i=0;i<n;i++) {
                int best=(i+1)%3;
                box.Invoke(new Action(()=>{
                    string rows="Team       April     May\r\n";
                    for(int j=0;j<3;j++){
                        int april=18+j*10+i;
                        rows+=String.Format("{0,-11}{1,-10}{2}\r\n",names[j],april,april+(j==best?15:3+j));
                    }
                    box.Text=rows;box.Refresh();
                }));
                await Task.Delay(550);
                int start=panel.Children.Count;
                inject(audio);
                var mic=Get("mic");
                var clock=(Stopwatch)mic.GetType().GetField("replayClock",Flags).GetValue(mic);
                long lastSound=Now()-(long)(clock.Elapsed.TotalMilliseconds*1000)+(end+2)*1000L/32;
                while(true) {
                    CheckFailure();
                    var answer=panel.Children.OfType<UIElement>().Skip(start).OfType<TextBlock>()
                        .FirstOrDefault(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="Halodive activity");
                    if(answer!=null){
                        results[i]=(Now()-lastSound)/1000;
                        string reply=String.Concat(answer.Inlines.OfType<System.Windows.Documents.Run>().Select(r=>r.Text));
                        if(!String.Equals(reply.Trim(' ','.','!','*','\n','\r'),names[best],StringComparison.OrdinalIgnoreCase))
                            throw new Exception("Expected "+names[best]+", got "+reply.Substring(0,Math.Min(reply.Length,100))+" in trial "+(i+1));
                        Console.WriteLine("Trial {0} correct, {1} ms to desktop reply",i+1,results[i]);
                        File.AppendAllText(Path.Combine(root,"reason.csv"),names[best]+","+results[i]+"\n");
                        break;
                    }
                    if(clock.ElapsedMilliseconds>22000 || !(bool)Get("handsFree")) throw new Exception("No desktop reply");
                    await Task.Delay(10);
                }
            }
            Array.Sort(results);
            Console.WriteLine("Median {0} ms", (results[(n-1)/2]+results[n/2])/2.0);
            return;
        }
        if(option=="color") {
            audio=Audio("Please tell me in one word the current background color of this window");
            end=audio.Length-2;
            while(end>0 && Math.Abs((int)BitConverter.ToInt16(audio,end))<90) end-=2;
            int correct=0;
            File.WriteAllText(Path.Combine(root,"route"),"color");
            for(int i=0;i<n;i++) {
                var start=i%2==0 ? Drawing.Color.Red : Drawing.Color.Blue;
                var finish=i%2==0 ? Drawing.Color.Blue : Drawing.Color.Red;
                box.Invoke(new Action(()=>{box.Text="";box.BackColor=start;box.Refresh();}));
                await Task.Delay(550);
                inject(audio);
                var mic=Get("mic");
                var clock=(Stopwatch)mic.GetType().GetField("replayClock",Flags).GetValue(mic);
                long lastSound=Now()-(long)(clock.Elapsed.TotalMilliseconds*1000)+(end+2)*1000L/32;
                await Task.Delay(end/64);
                box.Invoke(new Action(()=>{box.BackColor=finish;box.Refresh();}));
                while(!File.Exists(Path.Combine(root,"complete"))) {
                    CheckFailure();
                    if(clock.ElapsedMilliseconds>21000 || !(bool)Get("handsFree")) throw new Exception("No color answer after "+clock.ElapsedMilliseconds+" ms. "+((TextBlock)shell.FindName("Status")).Text);
                    await Task.Delay(25);
                }
                File.Delete(Path.Combine(root,"complete"));
                var answer=File.ReadAllText(Path.Combine(root,"answer")).Split(',');
                File.Delete(Path.Combine(root,"answer"));
                string expected=finish.Name.ToLowerInvariant();
                double delta=(Int64.Parse(answer[1])-lastSound)/1000.0;
                if(delta < 0) throw new Exception("Speech was split across replies");
                if(answer[0]==expected) correct++;
                Console.WriteLine("Expected {0}, got {1}, {2:0} ms",expected,answer[0],delta);
                File.AppendAllText(Path.Combine(root,"color.csv"),String.Format("{0},{1},{2:0}\n",expected,answer[0],delta));
            }
            if(correct!=n) throw new Exception("Wrong color reported");
            return;
        }
        bool fixedRuns=option=="simulation" || option=="terra-fast";
        var routes=option=="simulation" ? new[]{"rtc-100","rtc-250","rtc-500","rtc-1000"} :
            option=="terra-fast" ? new[]{"local","terra"} :
            astra ? new[]{"hybrid","astra"} : option=="openai" ? new[]{"local","terra","openai"} : new[]{"local","terra"};
        for(int i=option=="chain"?n:astra||fixedRuns?0:-1;i<(fixedRuns?n:n+1);i++) foreach(string route in option=="warm" ? new[]{"hybrid"} : i<0 ? new[]{"local"} : i==n ? new[]{astra?"astra-chain":"terra-cold"} : routes) {
            if(route=="astra-chain") {
                audio=Audio(option=="chain" ?
                    "Scroll down then tell me the first visible line number on the left side of this document and the number on the very next line as well so that I can check those two numbers against my notes." :
                    "Scroll down and then read the first visible line in the document and tell me what the number on the left side of that line is.");
                end=audio.Length-2;
                while(end>0 && Math.Abs((int)BitConverter.ToInt16(audio,end))<90) end-=2;
            }
            File.WriteAllText(Path.Combine(root,"route"),route);
            box.Invoke(new Action(()=>{firstLine=Line(); initial=Hash();pixels=0;measuring=true;}));
            Set("talking",false);
            if(astra) inject(audio); else Call("StartVoice",false,new MemoryStream(audio));
            var mic=Get("mic");
            var clock=(Stopwatch)mic.GetType().GetField("replayClock",Flags).GetValue(mic);
            long lastSound=Now()-(long)(clock.Elapsed.TotalMilliseconds*1000)+(end+2)*1000L/32;
            while(System.Threading.Interlocked.Read(ref pixels)==0 || Get("process")!=null ||
                  (bool)Get("finishingVoice")) {
                CheckFailure();
                if(clock.ElapsedMilliseconds>(astra?20000:35000) || !(bool)Get("handsFree"))
                    throw new Exception("No confirmed scroll. "+((TextBlock)shell.FindName("Status")).Text);
                await Task.Delay(12);
            }
            int final=(int)box.Invoke(new Func<int>(Line));
            if(final<=firstLine) throw new Exception("No movement");
            Console.WriteLine("{0} {1}: {2:0.0} ms, line {3} to {4}, speech ended at {5} ms",route,route=="astra-chain"?1:i+1,(pixels-lastSound)/1000.0,firstLine,final,end/32);
            File.AppendAllText(Path.Combine(root,"pixels.csv"),String.Format("{0},{1},{2},{3},{4}\n",route,lastSound,pixels,firstLine,final));
            if(astra) {
                while(!File.Exists(Path.Combine(root,"complete"))) {
                    CheckFailure();
                    if(clock.ElapsedMilliseconds>21000 || !(bool)Get("handsFree")) throw new Exception("No completed live turn");
                    await Task.Delay(25);
                }
                File.Delete(Path.Combine(root,"complete"));
                if(option=="chain") {
                    string reply=LastAnswer();
                    for(int j=0;j<100 && reply.Length==0;j++) {
                        await Task.Delay(10);
                        reply=LastAnswer();
                    }
                    var numbers=System.Text.RegularExpressions.Regex.Matches(reply,@"\b\d+\b")
                        .Cast<System.Text.RegularExpressions.Match>().Select(m=>Int32.Parse(m.Value)).ToArray();
                    if(!numbers.Contains(final+1) || !numbers.Contains(final+2))
                        throw new Exception("Expected rows "+(final+1)+" and "+(final+2)+" in answer, got "+reply);
                    if(File.ReadAllLines(Path.Combine(root,"stages.jsonl")).Length!=1)
                        throw new Exception("Repeated the first action");
                    Console.WriteLine("PASS one scroll and correct new rows {0} and {1}, {2:0} ms after speech",
                                      final+1,final+2,(Now()-lastSound)/1000.0);
                }
            }
            await Task.Delay(350);
        }
    }
    static bool IsLive(string name) {return name!="standard" && name!="openai" && name!="terra-fast";}
    [STAThread] static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        var source=Assembly.LoadFrom(Path.GetFullPath(args[0]));
        fast=args.Length>5 && Boolean.Parse(args[5]);
        root=Path.GetFullPath(args[1]);
        using(var resource=source.GetManifestResourceStream("engine"))
        using(var zip=new ZipArchive(resource,ZipArchiveMode.Read)) zip.ExtractToDirectory(root);
        File.Move(Path.Combine(root,"dive.py"),Path.Combine(root,"bench_engine.py"));
        File.Copy(args[2],Path.Combine(root,"dive.py"));
        if(args[4]=="terra-fast") File.WriteAllText(Path.Combine(root,"terra-fast"),"");
        if(args[4]=="simulation") {
            File.WriteAllText(Path.Combine(root,"simulation"),"");
            File.Copy(Path.Combine(Path.GetDirectoryName(args[2]),"realtime_sim.py"),Path.Combine(root,"realtime_sim.py"));
        }
        if(IsLive(args[4])) {
            if(args[4]=="sequence") File.WriteAllText(Path.Combine(root,"local-sequence"),"");
            if(args[4]=="warm") File.WriteAllText(Path.Combine(root,"warm-only"),"");
            if(args[4]=="chain") File.WriteAllText(Path.Combine(root,"model-only"),"");
            File.Move(Path.Combine(root,"realtime.py"),Path.Combine(root,"bench_realtime.py"));
            File.Copy(Path.Combine(Path.GetDirectoryName(args[2]),"astra-latency.py"),Path.Combine(root,"realtime.py"));
        }
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(source.GetType("Halodive.Microphone").TypeHandle);
        source.GetType("Halodive.Native").GetField("Data",BindingFlags.NonPublic|BindingFlags.Static)
              .SetValue(null,Directory.CreateDirectory(Path.Combine(root,"isolated")).FullName);
        var host=new Application();
        using(var stream=source.GetManifestResourceStream("shell"))shell=(Window)XamlReader.Load(stream);
        app=Activator.CreateInstance(source.GetType("Halodive.Desktop"),Flags,null,new object[]{shell,root,false},null);
        shell.WindowStartupLocation=WindowStartupLocation.Manual;
        shell.Left=-26000; shell.Top=-26000; shell.ShowActivated=false; shell.ShowInTaskbar=false;
        int result=1;
        shell.Loaded+=async delegate {
            try {await Measure(source,Int32.Parse(args[3]),args[4]);result=0;}
            catch(Exception ex){Console.WriteLine(ex.GetBaseException().Message);}
            finally {Call("Quit");CloseTestChrome();}
        };
        host.Run(shell);
        return result;
    }
}
