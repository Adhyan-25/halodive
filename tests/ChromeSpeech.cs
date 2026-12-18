using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

// Real Chrome, an empty profile and an offline, self-reporting page. The
// disposable worker accepts only one local scroll on the exact HWND and PID.
partial class SpeechLatency
{
    static Process browser;
    static string testTitle;
    static Window indicator;
    static TextBlock instructions;

    static async Task<object> ChromeTarget(Assembly source)
    {
        var chrome = new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.LocalApplicationData}.Select(d=>Path.Combine(
            Environment.GetFolderPath(d),@"Google\Chrome\Application\chrome.exe")).First(File.Exists);
        testTitle="Halodive check "+Guid.NewGuid().ToString("N").Substring(0,10);
        var html=Path.Combine(root,"scores.html");
        File.WriteAllText(html,@"<!doctype html><meta charset=utf-8><title>"+testTitle+@"</title>
        <style>body{background:#16191d;color:white;font:22px Segoe UI;margin:8%;height:240vh}
        table{width:100%;text-align:left}td,th{padding:12px;border-bottom:1px solid #54565b}
        h1{font-size:32px} th,h2{color:#ffce69} h2{margin-top:32vh}</style>
        <h1>Team scores</h1><table><tr><th>Team<th>April<th>May
        <tr><td>Ocean<td>18<td>21<tr><td>Pine<td>28<td>43<tr><td>Lake<td>38<td>43</table>
        <h2>Scroll detected</h2><script>const initial=document.title;
        addEventListener('scroll',()=>{if(scrollY>15)document.title=initial+' moved'})</script>");
        File.WriteAllText(Path.Combine(root,"chrome-test"),"");
        File.WriteAllText(Path.Combine(root,"route"),"reason");
        string args="--no-first-run --no-default-browser-check --disable-sync --disable-background-networking "+
            "--user-data-dir=\""+Path.Combine(root,"test-profile")+"\" --window-size=760,570 --window-position=32,80 "+
            "--app=\""+new Uri(html).AbsoluteUri+"\"";
        browser=Process.Start(new ProcessStartInfo(chrome,args){UseShellExecute=false});
        for(int i=0;i<140;i++) {
            await Task.Delay(100);
            browser.Refresh();
            if(browser.HasExited) throw new Exception("Test Chrome exited");
            if(!browser.MainWindowTitle.StartsWith(testTitle) || browser.MainWindowHandle==IntPtr.Zero)continue;
            long hwnd=browser.MainWindowHandle.ToInt64(), started=browser.StartTime.ToFileTimeUtc();
            var target=Activator.CreateInstance(source.GetType("Halodive.Target"),true);
            var t=target.GetType();
            t.GetField("Handle").SetValue(target,hwnd);
            t.GetField("Pid").SetValue(target,browser.Id);
            t.GetField("Started").SetValue(target,started);
            t.GetField("App").SetValue(target,"chrome");
            t.GetField("Title").SetValue(target,testTitle);
            var fixture=new { hwnd, pid=browser.Id, started };
            File.WriteAllText(Path.Combine(root,"fixture.json"),
                new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(fixture));
            return target;
        }
        throw new Exception("Chrome did not open the isolated local page");
    }

    static void CloseTestChrome()
    {
        if(indicator!=null)indicator.Close();
        if(browser==null)return;
        browser.Refresh();
        if(!browser.HasExited && browser.MainWindowTitle.StartsWith(testTitle)) browser.CloseMainWindow();
        browser.Dispose();
    }

    static void Guide(string message)
    {
        if(instructions!=null) instructions.Text=message;
        Console.WriteLine(message);
    }

    static async Task ChromeTest(Assembly source,bool headset,Action<byte[]> inject,byte[] scroll)
    {
        var stream=Get("stream");
        string route=Path.Combine(root,"route");
        const string question="Tell me just the name of the team with the biggest increase from April to May";
        // Use a unique transcript marker for the synthetic tests only.
        File.WriteAllText(route,"chrome-question");
        if(headset) {
            var type=source.GetType("Halodive.Microphone");
            var inputs=(System.Collections.Generic.List<string>)type.GetMethod("Devices",BindingFlags.Static|
                BindingFlags.NonPublic).Invoke(null,null);
            var input=inputs.Single(s=>s.IndexOf("headset",StringComparison.OrdinalIgnoreCase)>=0 &&
                s.IndexOf("Realtek",StringComparison.OrdinalIgnoreCase)>=0);
            instructions=new TextBlock {Foreground=Brushes.White,FontSize=18,Padding=new Thickness(14),
                TextWrapping=TextWrapping.Wrap,Background=Brushes.DarkSlateGray};
            indicator=new Window {Width=640,SizeToContent=SizeToContent.Height,Left=26,Top=4,Topmost=true,
                WindowStyle=WindowStyle.None,ShowActivated=false,ShowInTaskbar=false,Content=instructions};
            ((IDisposable)Get("mic")).Dispose();
            var prefs=Get("prefs");
            prefs.GetType().GetField("Input").SetValue(prefs,input);
            Set("mic",Activator.CreateInstance(type,Flags,null,new object[]{input},null));
            indicator.Show();
            Guide("Headset on · Say “"+question+".”");
        } else inject(Audio(question));
        await WaitFor("complete",headset?90000:24000);
        for(int j=0;j<60 && LastAnswer()=="";j++)await Task.Delay(20);
        if(!String.Equals(LastAnswer().Trim(' ','.','!','*','\n','\r'),"Pine",StringComparison.OrdinalIgnoreCase))
            throw new Exception("Chrome question did not give the correct result");
        Console.WriteLine("PASS read the Chrome table and compared all three changes");
        File.Delete(Path.Combine(root,"complete"));
        File.WriteAllText(route,"interrupt");
        if(headset) Guide("Correct · Now say “Describe this table in detail.” Wait for the next cue.");
        else inject(Audio("Describe this table in detail"));
        await WaitFor("inflight",headset?30000:16000);
        long start=Now();
        if(headset) Guide("Interrupt now · Say “Scroll down.”");
        else inject(scroll);
        await WaitFor("aborted",6000);
        await WaitFor("cancel-ack",5000);
        await WaitFor("complete",10000);
        for(int i=0;i<80;i++) {
            await Task.Delay(30);
            browser.Refresh();
            if(browser.MainWindowTitle.StartsWith(testTitle+" moved"))break;
        }
        CheckFailure();
        if(!browser.MainWindowTitle.StartsWith(testTitle+" moved") || Get("stream")!=stream ||
            !(bool)Get("handsFree") || File.ReadAllLines(Path.Combine(root,"stages.jsonl")).Length!=1)
            throw new Exception("Chrome did not scroll exactly once in the original session");
        Console.WriteLine("PASS Chrome moved, one scroll, same mic session, {0:0} ms from {1} to interruption",
            (Int64.Parse(File.ReadAllText(Path.Combine(root,"aborted")))-start)/1000.0,
            headset?"visual cue":"audio onset");
    }
}
