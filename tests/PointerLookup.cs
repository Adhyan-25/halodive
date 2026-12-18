// Compile with desktop/*.cs, selecting /main:Halodive.PointerLookup.
// This never captures a real window, sends input, or calls a model.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace Halodive
{
static class PointerLookup
{
    static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    static PointerRequest.Result Find(string words, Bitmap image)
    {
        using (var stream = new MemoryStream())
        {
            image.Save(stream, ImageFormat.Png);
            // No target handle. Force the image-only lookup.
            return PointerRequest.Parse(words).Resolve(null, Convert.ToBase64String(stream.ToArray()),
                image.Width * 2, image.Height * 2).GetAwaiter().GetResult();
        }
    }

    public static void Main()
    {
        foreach (var words in new[] { "Please click Export", "Drag the slider", "Hover over Export",
                                     "Choose the first tab", "Turn on the mute switch" })
            Check(PointerRequest.NeedsCursor(words), words);
        foreach (var words in new[] { "Type click Export", "Scroll down", "Select all",
                                     "How do I click the button?", "Open Chrome" })
            Check(!PointerRequest.NeedsCursor(words), words);
        Check(PointerRequest.Parse("Click Save then close") == null, "compound command");
        Check(PointerRequest.Parse("Double click Export").Count == 2, "double click");
        Check(PointerRequest.Parse("Right-click Export").Button == "right", "right click");
        Check(PointerRequest.Parse("Hover over Export").Kind == "move", "hover");
        using (var bmp = new Bitmap(520,320))
        using (var g = Graphics.FromImage(bmp))
        using (var font = new Font("Segoe UI", 26, FontStyle.Bold))
        {
            g.Clear(Color.White);
            Check(Find("Click the white panel",bmp) == null, "page background");
            g.FillRectangle(Brushes.Blue,100,110,100,60);
            var first = Find("Click the blue button",bmp);
            Check(first != null && !first.Ambiguous && first.Source == "Color match", "single button");
            var action = first.Action;
            int x = (int)action.GetType().GetProperty("x").GetValue(action);
            Check(Math.Abs(x-300) <= 2, "viewer to client coordinates");
            g.FillRectangle(Brushes.Blue,270,110,100,60);
            var duplicate = Find("Click the blue button",bmp);
            Check(duplicate != null && duplicate.Ambiguous && duplicate.Action == null, "duplicate color");
            g.Clear(Color.White);
            g.DrawString("Export",font,Brushes.Black,55,45);
            var text = Find("Click Export",bmp);
            Check(text != null && !text.Ambiguous && text.Source == "Windows OCR", "single OCR label");
            Check(Find("Click port",bmp) == null, "no partial label");
            using (var encoded = new MemoryStream())
            {
                CheckRepeatedLabels(bmp, encoded);
            }
            g.DrawString("Export",font,Brushes.Black,55,210);
            var labels = Find("Click Export",bmp);
            Check(labels != null && labels.Ambiguous && labels.Action == null, "duplicate OCR label");
        }
        Console.WriteLine("PASS  Routing, click variants, scaling, duplicate colors, Windows OCR and ambiguous labels.");
    }

    static void CheckRepeatedLabels(Bitmap bmp, MemoryStream encoded)
    {
        bmp.Save(encoded, ImageFormat.Png);
        string frame = Convert.ToBase64String(encoded.ToArray());
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
        {
            var hit = PointerRequest.Parse(i % 2 == 0 ? "Click Export" : "Click port")
                .Resolve(null, frame, bmp.Width, bmp.Height).GetAwaiter().GetResult();
            Check(i % 2 == 0 ? hit != null && !hit.Ambiguous : hit == null, "exact OCR lookup");
        }
        Console.WriteLine("Ten lookups on one frame: {0:F1} ms", timer.Elapsed.TotalMilliseconds);
    }
}
}
