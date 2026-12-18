using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace Halodive
{
sealed partial class Desktop
{
    // Local fallback for reading a browser. Use the page's visible labels
    // only. Never request ValuePattern, editor contents or password text.
    static string BrowserLabels(Target target)
    {
        try
        {
            var budget = Stopwatch.StartNew();
            target.Validate();
            var root = AutomationElement.FromHandle(new IntPtr(target.Handle));
            var document = root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            if (document == null || document.Current.IsPassword || budget.ElapsedMilliseconds > 800) return "";
            var labels = new List<string>();
            string title = document.Current.Name;
            if (!String.IsNullOrWhiteSpace(title)) labels.Add(title.Trim());
            var request = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.None };
            request.Add(AutomationElement.NameProperty);
            request.Add(AutomationElement.BoundingRectangleProperty);
            var visible = document.Current.BoundingRectangle;
            int chars = 0;
            using (request.Activate())
            {
                var matches = document.FindAll(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.IsPasswordProperty,false),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty,false),
                    new OrCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text),
                        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Hyperlink),
                        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
                        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Header))));
                foreach (AutomationElement item in matches)
                {
                    if (budget.ElapsedMilliseconds > 1200 || labels.Count >= 45 || chars >= 1600) break;
                    if (!visible.IntersectsWith(item.Cached.BoundingRectangle)) continue;
                    string name = (item.Cached.Name ?? "").Trim();
                    if (name.Length < 2 || name.Length > 350 || labels.Contains(name)) continue;
                    labels.Add(name);
                    chars += name.Length;
                }
            }
            target.Validate();
            return labels.Count >= 4 ? String.Join(" | ",labels) : "";
        }
        catch (Exception) { return ""; }
    }

    Task<string> labelTask;
    Task labelChange;
    Target labelTarget;
    long labelStart;

    bool CanReadLabels(Target target, string words)
    {
        return LiveFor(target) && (liveVendor == "OpenRouter" || liveVendor == "Ollama") &&
            Regex.IsMatch(target.App, @"^(?:chrome|msedge|brave|firefox|opera)$", RegexOptions.IgnoreCase) &&
            Regex.IsMatch(words, @"^(?:describe|summari[sz]e|what (?:site|website|page)|explain|read|list|identify)\b",
                RegexOptions.IgnoreCase) &&
            !Regex.IsMatch(words, @"\b(?:colou?rs?|images?|photos?|pictures?|screenshots?|visually|diagrams?|positions?|layout|videos?|charts?|graphs?|maps?|icons?)\b",
                RegexOptions.IgnoreCase);
    }

    void PrepareLabels(Target target, string words)
    {
        if (windowFeed == null || windowFeed.Window != target || !CanReadLabels(target, words)) return;
        if (labelTask != null && labelTarget == target &&
            (!labelTask.IsCompleted || (!labelChange.IsCompleted && clock.ElapsedMilliseconds - labelStart < 1800))) return;
        labelStart = clock.ElapsedMilliseconds;
        labelTarget = target;
        labelChange = windowFeed.Changed;
        labelTask = Task.Run(() => BrowserLabels(target));
    }

    string LocalLabels(Target target, string words)
    {
        if (labelTask == null || labelTask.Status != TaskStatus.RanToCompletion || labelChange.IsCompleted ||
            labelTarget != target || clock.ElapsedMilliseconds - labelStart > 5000 ||
            !CanReadLabels(target, words)) return "";
        return labelTask.Result;
    }
}
}
