using System;
using System.IO;
using System.Reflection;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Halodive
{
static class InstalledApps
{
    static IEnumerable<string> Shortcuts(string folder)
    {
        if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            yield break;
        foreach (var file in Directory.GetFiles(folder, "*.lnk")) yield return file;
        foreach (var child in Directory.GetDirectories(folder))
            foreach (var file in Shortcuts(child)) yield return file;
    }

    static string Read(object link, string property)
    {
        return (string)link.GetType().InvokeMember(property, BindingFlags.GetProperty, null, link, null);
    }

    internal static string Find(string name)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        foreach (var root in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        foreach (var file in Shortcuts(Environment.GetFolderPath(root)))
        {
            if (!String.Equals(Path.GetFileNameWithoutExtension(file), name, StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
            var link = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                                                     null, shell, new object[] { file });
            var path = Read(link, "TargetPath");
            if (!String.IsNullOrEmpty(Read(link, "Arguments")) || String.IsNullOrEmpty(path) ||
                !Regex.IsMatch(path, @"^[A-Za-z]:\\[^:]+\.exe$", RegexOptions.IgnoreCase) ||
                new DriveInfo(Path.GetPathRoot(path)).DriveType != DriveType.Fixed || !File.Exists(path) ||
                Regex.IsMatch(Path.GetFileName(path), @"install|setup|^(cmd|powershell|pwsh|wt|regedit|mshta|wscript|cscript|rundll32|mmc)\.", RegexOptions.IgnoreCase))
                continue;
            paths.Add(path);
        }
        if (paths.Count == 0) return null;
        if (paths.Count != 1) throw new Exception("No unique local executable matched. Use the exact Start menu name.");
        foreach (var path in paths) return path;
        throw new InvalidOperationException();
    }
}
}
