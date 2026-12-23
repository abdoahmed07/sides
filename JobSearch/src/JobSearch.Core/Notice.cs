using System.Diagnostics;

namespace JobSearch.Core;

public static class Notice
{
    /// <summary>A macOS notification. The text goes in as arguments, so quotes in ad titles can't break it.</summary>
    public static void Show(string title, string text)
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            var p = Process.Start("osascript", [
                "-e", "on run argv", "-e", "display notification (item 2 of argv) with title (item 1 of argv)", "-e", "end run",
                title, text]);
            p?.WaitForExit(5000);
        }
        catch (System.ComponentModel.Win32Exception) { /* no osascript, skip the notification */ }
    }
}
