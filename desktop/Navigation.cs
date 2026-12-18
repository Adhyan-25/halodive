using System;
using System.Windows;
using System.Windows.Automation;
using System.Runtime.InteropServices;

namespace Halodive
{
sealed partial class Desktop
{
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    // The planner cannot grant itself a click by inventing an action label.
    // Require a real navigation button under this point in the approved window.
    static bool NavigationButton(Target target, int x, int y)
    {
        try
        {
            if (GetAncestor(WindowFromPoint(new System.Drawing.Point(x, y)), 2).ToInt64() != target.Handle)
                return false;
            var element = AutomationElement.FromPoint(new Point(x, y));
            var info = element.Current;
            if (info.ProcessId != target.Pid || info.ControlType != ControlType.Button ||
                info.IsOffscreen || !info.IsEnabled || info.IsPassword) return false;
            switch (info.Name.Trim().ToLowerInvariant())
            {
                case "back": case "forward": case "next page": case "previous page":
                case "zoom in": case "zoom out": case "scroll up": case "scroll down":
                    return true;
                default: return false;
            }
        }
        catch (Exception) { return false; }
    }
}
}
