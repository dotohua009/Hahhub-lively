using System;
using System.IO;
using Microsoft.Win32;

// Manages Windows per-user sign-in autostart (enabled by default) via HKCU Run registry key,
// and cleans up legacy Startup-folder shortcuts so toggling off truly disables autostart.
internal static class Startup
{
    const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "hahhub";
    internal static string RegistrySubKey = RunSubKey;
    internal static string ExecutablePath = Path.Combine(Project.Base, "HAHHAN Studio.exe");

    static string PreferencePath { get { return Path.Combine(Project.Data, "startup.txt"); } }

    public static bool Enabled {
        get {
            string path = PreferencePath;
            if (!File.Exists(path)) return true; // Default: launch at Windows startup.
            return File.ReadAllText(path).Trim() != "0";
        }
    }

    internal static string CommandLine(string exePath) {
        return "\"" + exePath + "\" --tray";
    }

    public static void SetEnabled(bool enable) {
        Project.Atomic(PreferencePath, enable ? "1" : "0");
        Apply(enable);
    }

    public static void Sync() {
        Apply(Enabled);
    }

    internal static void Apply(bool enable) {
        using (var key = Registry.CurrentUser.CreateSubKey(RegistrySubKey)) {
            if (key == null) throw new IOException("Cannot open Windows startup registry key.");
            if (enable) {
                if (File.Exists(ExecutablePath))
                    key.SetValue(ValueName, CommandLine(ExecutablePath), RegistryValueKind.String);
            } else {
                key.DeleteValue(ValueName, false);
            }
        }
        // Only remove legacy Startup-folder shortcuts when operating on the real user Run key.
        if (string.Equals(RegistrySubKey, RunSubKey, StringComparison.OrdinalIgnoreCase))
            CleanLegacyShortcuts();
    }

    static void CleanLegacyShortcuts() {
        try {
            string startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (string.IsNullOrEmpty(startupDir) || !Directory.Exists(startupDir)) return;
            foreach (string name in new[] { "hahhub.lnk", "HAHHAN 碎屏交互层.lnk" }) {
                string link = Path.Combine(startupDir, name);
                if (File.Exists(link)) File.Delete(link);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}
