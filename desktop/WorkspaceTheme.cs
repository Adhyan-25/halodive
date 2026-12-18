using System.Windows;
using System.Windows.Media;

namespace Halodive
{
static class WorkspaceTheme
{
    public static void Apply(Window window, bool dark)
    {
        Set(window, "Page", dark ? "#1D1D1F" : "#FFFFFF");
        Set(window, "Sidebar", dark ? "#171719" : "#F7F7F6");
        Set(window, "Ink", dark ? "#F6F6F5" : "#1F2022");
        Set(window, "Muted", dark ? "#B3B4BA" : "#64666C");
        Set(window, "Line", dark ? "#39393C" : "#E5E5E4");
        Set(window, "Stripe", dark ? "#2C2C30" : "#F4F4F3");
        Set(window, "Input", dark ? "#252528" : "#FFFFFF");
        Set(window, "Hover", dark ? "#343438" : "#EBEBE9");
        Set(window, "Selected", dark ? "#303034" : "#EAEAE8");
        Set(window, "Outline", dark ? "#46464B" : "#DADBD9");
        Set(window, "Accent", dark ? "#F4BB59" : "#AD7319");
        Set(window, "Error", dark ? "#FF929C" : "#B22337");
        Set(window, "Warning", dark ? "#FFD386" : "#885109");
        Set(window, "Wash", dark ? "#372C1B" : "#FFF6E6");
    }

    static void Set(Window window, string name, string color)
    {
        Set(window.Resources, name, color);
    }

    static void Set(ResourceDictionary resources, string name, string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        resources[name] = brush;
    }
}
}
