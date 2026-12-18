using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Halodive
{
sealed partial class Desktop
{
    Task<PointerRequest.Result> pointerPreview;
    string pointerWords;
    Target pointerTarget;
    long pointerAt;

    bool IsPointerTool(string action)
    {
        var proposal = json.Deserialize<Dictionary<string, object>>(action);
        object op;
        return proposal != null && proposal.TryGetValue("op", out op) &&
               (Equals(op,"click") || Equals(op,"move") || Equals(op,"drag"));
    }

    // Only speculative reads run during recognition. Dispatch still checks
    // the final words, the original window and a fresh post-approval frame.
    bool PreparePointer(string partial)
    {
        if ((!autoPointer && mode != "Drive") || !LiveFor(spokenTarget) ||
            !PointerRequest.NeedsCursor(partial)) return false;
        if ((!heardReliably && !finishingVoice) || (pointerPreview != null &&
            (!pointerPreview.IsCompleted || String.Equals(partial,pointerWords,StringComparison.OrdinalIgnoreCase))))
            return true;
        var request = PointerRequest.Parse(partial);
        if (request == null || windowFeed == null) return true;
        pointerTarget = spokenTarget;
        pointerWords = partial;
        pointerAt = clock.ElapsedMilliseconds;
        pointerPreview = ReadPointer(pointerTarget,request,0,0);
        return true;
    }

    async Task<PointerRequest.Result> ReadPointer(Target target, PointerRequest request, int w, int h)
    {
        try
        {
            var size = Native.SharedSize(target);
            if (w != 0 && (size.Width != w || size.Height != h)) return null;
            var feed = LiveFor(target) && windowFeed != null && windowFeed.Window == target ? windowFeed : null;
            string image = feed != null ? await feed.Read(size.Width,size.Height) : await Frame(target,size.Width,size.Height);
            return await Task.Run(() => request.Resolve(target,image,size.Width,size.Height));
        }
        catch (Exception) { return null; } // Missing OCR language or inaccessible app.
    }

    async Task<PointerRequest.Result> LocatePointer(Target target, string text, PointerRequest request, int w, int h)
    {
        bool same = pointerPreview != null && pointerTarget == target &&
            String.Equals(NormalizeSpeech(text), pointerWords, StringComparison.OrdinalIgnoreCase) &&
            clock.ElapsedMilliseconds - pointerAt < 1200;
        var task = same ? pointerPreview : ReadPointer(target,request,w,h);
        pointerPreview = null;
        if (await Task.WhenAny(task, Task.Delay(700)) != task) return null;
        var result = await task;
        if (result != null && !result.Ambiguous && (result.Width != w || result.Height != h)) return null;
        return result;
    }
}

// A lookup is read-only. Only the task worker can turn its result into input.
sealed class PointerRequest
{
    const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string Prefix = @"^\s*(?:(?:please|hey halodive|halodive|could you|can you)[,\s]+)*";
    static readonly Regex PointerVerb = new Regex(Prefix +
        @"(?:(?:(?:double|right|left)[ -])?click|tap|drag|hover|point the (?:mouse|cursor)|" +
        @"move (?:the )?(?:mouse|cursor|pointer|slider|to)|choose|toggle|tick|untick|check the box|expand|collapse|" +
        @"(?:select|focus|press|adjust|change|turn|set|pick|hit|enable|disable|use|switch)\b.*\b(?:field|menu|box|tab|switch|button|slider|icon|link|option|dropdown|checkbox)|" +
        @"select (?!all\b)\S+)\b", Options);
    static readonly Regex Combined = new Regex(Prefix +
        @"(?!type\b|write\b|dictate\b|say\b|open\b|launch\b|what\b|how\b|why\b|where\b|explain\b)" +
        @".+\b(?:and|then|by|to)\s+(?:double[ -]|right[ -])?(?:click|tap|drag|hover)\b", Options);
    static readonly Regex Single = new Regex(Prefix +
        @"(?<verb>(?:(?:double|right|left)[ -])?click|tap|hover over|move (?:the )?(?:mouse|cursor|pointer) to|press|select|choose|focus)" +
        @"\s+(?:on\s+)?(?:the\s+)?(?<name>.+?)$", Options);
    static readonly Regex Role = new Regex(@" (button|field|link|tab|checkbox|menu item|option|icon)$", Options);
    static readonly Regex ColorTarget = new Regex(
        @"^(white|black|red|green|blue|yellow|orange|purple) (panel|box|rectangle|button|square)" +
        @"(?: once)?(?: (?:in|at) (?:its |the )?cent(?:er|re))?(?:,? (below|above) (?:the )?(?:instructions|text|heading))?$", Options);
    static readonly Regex Compound = new Regex(@"\b(?:then|and|or|unless|except|instead|before|after|twice|without|not)\b|[;?!]", Options);

    internal string Name, Kind, Button, RoleName, ColorName, Relative;
    internal int Count;

    internal static bool NeedsCursor(string text)
    {
        return PointerVerb.IsMatch(text) || Combined.IsMatch(text);
    }

    internal static PointerRequest Parse(string text)
    {
        var m = Single.Match(text.Trim().TrimEnd('.', '!', '?'));
        if (!m.Success) return null;
        string verb = m.Groups["verb"].Value.ToLowerInvariant();
        string name = Clean(m.Groups["name"].Value);
        if (name.Length == 0 || name.Length > 96 || Compound.IsMatch(name) ||
            Regex.IsMatch(name, @"^(?:here|there|it|that|this|all|once|twice)$")) return null;
        if (verb.StartsWith("move") && Regex.IsMatch(name,
            @"^(?:(?:top|bottom) )?(?:left|right|top|bottom|center|centre|middle)(?: of (?:the )?window)?$"))
            return null;
        var p = new PointerRequest {
            Kind = verb.StartsWith("hover") || verb.StartsWith("move") ? "move" : "click",
            Count = verb.StartsWith("double") ? 2 : 1,
            Button = verb.StartsWith("right") ? "right" : "left"
        };
        var color = ColorTarget.Match(name);
        if (color.Success)
        {
            p.ColorName = color.Groups[1].Value;
            p.Relative = color.Groups[3].Value;
            p.RoleName = color.Groups[2].Value;
        }
        var suffix = Role.Match(name);
        p.RoleName = p.RoleName ?? suffix.Groups[1].Value;
        p.Name = Clean(Role.Replace(name, ""));
        if (p.Name.Length == 0 || (verb == "press" && !suffix.Success)) return null;
        return p;
    }

    static string Clean(string s)
    {
        return Regex.Replace(s.Trim().Trim('"', '“', '”').Trim(), @"\s+", " ").ToLowerInvariant();
    }

    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
    static readonly SemaphoreSlim Readers = new SemaphoreSlim(2);
    static int initialized;
    internal static void Warm(Target target)
    {
        if (Interlocked.Exchange(ref initialized, 1) != 0) return;
        Task.Run(() => {
            try
            {
                target.Validate();
                AutomationElement.FromHandle(new IntPtr(target.Handle));
            }
            catch (Exception) { Interlocked.Exchange(ref initialized, 0); }
        });
    }

    sealed class Candidate
    {
        public Point Center;
        public string Source;
        public bool Ambiguous;
    }
    static Candidate Unique(List<Point> points, string source)
    {
        if (points.Count == 0) return null;
        return new Candidate { Center=points[0], Source=source, Ambiguous=points.Count > 1 };
    }

    bool MatchesRole(ControlType type)
    {
        switch (RoleName)
        {
            case "button": return type == ControlType.Button || type == ControlType.SplitButton;
            case "field": return type == ControlType.Edit || type == ControlType.ComboBox;
            case "link": return type == ControlType.Hyperlink;
            case "tab": return type == ControlType.TabItem;
            case "checkbox": return type == ControlType.CheckBox;
            case "menu item": return type == ControlType.MenuItem;
            case "option": return type == ControlType.ListItem || type == ControlType.RadioButton;
            default: return type != ControlType.Window && type != ControlType.Document;
        }
    }

    Candidate ByName(Target target, int width, int height)
    {
        if (!Readers.Wait(0)) return null;
        try
        {
            target.Validate();
            var hwnd = new IntPtr(target.Handle);
            var origin = new Point();
            if (!ClientToScreen(hwnd, ref origin)) return null;
            var root = AutomationElement.FromHandle(hwnd);
            var cache = new CacheRequest { TreeScope=TreeScope.Element, AutomationElementMode=AutomationElementMode.None };
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.ControlTypeProperty);
            cache.Add(AutomationElement.BoundingRectangleProperty);
            cache.Add(AutomationElement.IsEnabledProperty);
            cache.Add(AutomationElement.IsPasswordProperty);
            var points = new List<Point>();
            using (cache.Activate())
            {
                var matches = root.FindAll(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ProcessIdProperty, target.Pid),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                    new PropertyCondition(AutomationElement.NameProperty, Name, PropertyConditionFlags.IgnoreCase)));
                foreach (AutomationElement el in matches)
                {
                    var c = el.Cached;
                    if (!MatchesRole(c.ControlType) || Clean(c.Name) != Name) continue;
                    if (!c.IsEnabled || c.IsPassword) return new Candidate { Ambiguous=true };
                    var r = c.BoundingRectangle;
                    if (r.IsEmpty || r.Width < 3 || r.Height < 3) continue;
                    int x = (int)(r.X + r.Width/2) - origin.X, y = (int)(r.Y + r.Height/2) - origin.Y;
                    if (x >= 0 && x < width && y >= 0 && y < height) points.Add(new Point(x,y));
                }
            }
            target.Validate();
            return Unique(points, "Windows control");
        }
        catch (Exception) { return null; }
        finally { Readers.Release(); }
    }

    static OcrEngine ocr;
    static readonly SemaphoreSlim OcrSlot = new SemaphoreSlim(1);
    // WindowFeed preserves the same immutable string for unchanged pixels.
    // Drop the OCR index automatically when that frame is no longer in use.
    sealed class TextIndex
    {
        internal readonly Dictionary<string,List<Point>> Labels = new Dictionary<string,List<Point>>();
        internal int Width, Height;
    }
    static readonly ConditionalWeakTable<string,TextIndex> TextByFrame = new ConditionalWeakTable<string,TextIndex>();

    async Task<TextIndex> ReadText(string image)
    {
        TextIndex cached;
        if (TextByFrame.TryGetValue(image, out cached)) return cached;
        if (Name.Length < 2 || !OcrSlot.Wait(0)) return null;
        try
        {
            if (TextByFrame.TryGetValue(image, out cached)) return cached;
            if (ocr == null) ocr = OcrEngine.TryCreateFromUserProfileLanguages();
            if (ocr == null) return null;
            using (var stream = new MemoryStream(Convert.FromBase64String(image)))
            using (var frame = new Bitmap(stream))
            using (var input = new SoftwareBitmap(BitmapPixelFormat.Bgra8, frame.Width, frame.Height, BitmapAlphaMode.Ignore))
            using (var writer = new DataWriter())
            {
                writer.WriteBytes(Pixels(frame));
                input.CopyFromBuffer(writer.DetachBuffer());
                var ready = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                var op = ocr.RecognizeAsync(input);
                op.Completed = (a, status) => {
                    try { ready.TrySetResult(a.GetResults()); }
                    catch (Exception e) { ready.TrySetException(e); }
                };
                var result = await ready.Task;
                var index = new TextIndex { Width=frame.Width, Height=frame.Height };
                foreach (var line in result.Lines)
                {
                    // Exact complete lines only. Substrings of instructions
                    // and nearby labels must never become click coordinates.
                    var label = Clean(line.Text);
                    if (label.Length < 2 || line.Words.Count == 0) continue;
                    List<Point> points;
                    if (!index.Labels.TryGetValue(label, out points))
                        index.Labels[label] = points = new List<Point>();
                    var first = line.Words[0].BoundingRect;
                    var last = line.Words[line.Words.Count-1].BoundingRect;
                    points.Add(new Point((int)((first.Left + last.Right)/2), (int)((first.Top + last.Bottom)/2)));
                }
                TextByFrame.Add(image, index);
                return index;
            }
        }
        finally { OcrSlot.Release(); }
    }

    bool ColorMatches(int r, int g, int b)
    {
        switch (ColorName)
        {
            case "white": return Math.Min(r, Math.Min(g,b)) >= 252;
            case "black": return Math.Max(r, Math.Max(g,b)) <= 24;
            case "red": return r > 130 && r > g+65 && r > b+60 && g < r*0.5;
            case "green": return g > 85 && g > r+40 && g > b+24;
            case "blue": return b > 115 && b > r+56 && b > g+30;
            case "yellow": return r > 170 && g > r*0.77 && b < g-75;
            case "orange": return r > 165 && g > r*0.5 && g < r*0.77 && b < g-50;
            case "purple": return r > 95 && b > 110 && g < r-35 && g < b-38 && r >= b-55;
            default: return false;
        }
    }

    // Find isolated, mostly solid rectangles. A connected page background,
    // clipped shape or multiple plausible targets cannot authorize a guess.
    Candidate ByColor(Bitmap frame)
    {
        int w = frame.Width, h = frame.Height, n = w*h;
        var pixels = Pixels(frame);
        var mask = new bool[n];
        for (int i=0; i<n; i++)
            mask[i] = ColorMatches(pixels[i*4+2], pixels[i*4+1], pixels[i*4]);
        var queue = new int[n];
        var points = new List<Point>();
        for (int i=0; i<n; i++)
        {
            if (!mask[i]) continue;
            int left=w, right=0, top=h, bottom=0, tail=1;
            mask[i]=false;
            queue[0]=i;
            for (int head=0; head<tail; head++)
            {
                int pos=queue[head], x=pos%w, y=pos/w;
                left=Math.Min(left,x); right=Math.Max(right,x);
                top=Math.Min(top,y); bottom=Math.Max(bottom,y);
                if (x>0 && mask[pos-1]) { mask[pos-1]=false; queue[tail++]=pos-1; }
                if (x+1<w && mask[pos+1]) { mask[pos+1]=false; queue[tail++]=pos+1; }
                if (y>0 && mask[pos-w]) { mask[pos-w]=false; queue[tail++]=pos-w; }
                if (y+1<h && mask[pos+w]) { mask[pos+w]=false; queue[tail++]=pos+w; }
            }
            int width=right-left+1, height=bottom-top+1, area=width*height;
            if (width<16 || height<12 || left==0 || top==0 || right==w-1 || bottom==h-1 ||
                area>n*0.65 || tail<area*0.82 || width>height*14 || height>width*5) continue;
            if (RoleName=="square" && Math.Abs(width-height)>width*0.12) continue;
            if (RoleName=="button" && (area>n*0.15 || width>height*10)) continue;
            if (RoleName=="panel" && area<n*0.03) continue;
            if (Relative!="" && !HasTextBand(pixels,w,left,right,Relative=="below" ? 0 : bottom+1,
                                               Relative=="below" ? top : h)) continue;
            points.Add(new Point((left+right)/2, (top+bottom)/2));
        }
        return Unique(points, "Color match");
    }

    // A relative description needs evidence of text on the specified side.
    static bool HasTextBand(byte[] pixels, int width, int left, int right, int start, int end)
    {
        int rows=0;
        for (int y=start; y<end; y++)
        {
            int changes=0;
            for (int x=left+1; x<right; x++)
            {
                int i=(y*width+x)*4;
                if (Math.Abs(pixels[i+1]-pixels[i-3])>48) changes++;
            }
            if (changes>=10 && ++rows>=4) return true;
        }
        return false;
    }

    static byte[] Pixels(Bitmap frame)
    {
        var data = frame.LockBits(new Rectangle(0,0,frame.Width,frame.Height), ImageLockMode.ReadOnly,
                                  PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[frame.Width*frame.Height*4];
            if (data.Stride != frame.Width*4) throw new InvalidDataException();
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { frame.UnlockBits(data); }
    }

    internal sealed class Result
    {
        internal string Frame, Source;
        internal int Width, Height;
        internal object Action;
        internal bool Ambiguous;
    }

    internal async Task<Result> Resolve(Target target, string image, int width, int height)
    {
        Candidate hit = null;
        if (ColorName == null)
        {
            var query = Task.Run(() => ByName(target, width, height));
            if (await Task.WhenAny(query, Task.Delay(480)) != query) return null;
            hit = await query;
        }
        if (hit == null)
        {
            int fw, fh;
            if (ColorName == null)
            {
                var index = await ReadText(image);
                List<Point> points;
                if (index == null || !index.Labels.TryGetValue(Name, out points)) return null;
                hit = Unique(points, "Windows OCR");
                fw = index.Width;
                fh = index.Height;
            }
            else
            {
                using (var stream = new MemoryStream(Convert.FromBase64String(image)))
                using (var frame = new Bitmap(stream))
                {
                    hit = ByColor(frame);
                    fw = frame.Width;
                    fh = frame.Height;
                }
            }
            if (hit == null) return null;
            hit.Center = new Point((int)((hit.Center.X + 0.5)*width/fw),
                                   (int)((hit.Center.Y + 0.5)*height/fh));
        }
        if (hit.Ambiguous) return new Result { Ambiguous=true };
        return new Result { Frame=image, Source=hit.Source, Width=width, Height=height,
            Action=new { op=Kind, x=hit.Center.X, y=hit.Center.Y, button=Button, count=Count } };
    }
}
}
