using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Outfitter.Core;

namespace Outfitter.App;

/// <summary>
/// Started from MO2, a program sees every mod merged into the game's folder, and MO2 stays locked
/// until it closes. Outfitter reads the mods one by one by itself: it starts again outside.
/// </summary>
internal static class OutsideMo2
{
    private const string Signal = @"Local\Outfitter.OutsideMo2";

    /// <summary>True when another window was opened outside MO2, and this one has nothing left to do.</summary>
    public static bool Restarted()
    {
        // The one started again says it is there, and stays whatever it sees.
        if (EventWaitHandle.TryOpenExisting(Signal, out var waiting))
        {
            using (waiting) waiting.Set();
            return false;
        }
        nint hook = GetModuleHandle("usvfs_x64.dll");
        if (hook == 0 || Environment.ProcessPath is not { } self) return false;
        Remember(hook);
        using var arrived = new EventWaitHandle(false, EventResetMode.ManualReset, Signal);
        try
        {
            // MO2 follows the programs this one starts; the desktop's own explorer is not one of them.
            Process.Start("explorer.exe", $"\"{self}\"").Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
        return arrived.WaitOne(TimeSpan.FromSeconds(20));
    }

    /// <summary>The MO2 it was started from is the one to read, unless the user chose another.</summary>
    private static void Remember(nint hook)
    {
        var path = new char[1024];
        int length = GetModuleFileName(hook, path, path.Length);
        var settings = Settings.Load();
        if (settings.Mo2Folder is not null || length <= 0 || Path.GetDirectoryName(new string(path, 0, length)) is not { } folder || !Settings.IsSkyrim(folder)) return;
        try
        {
            (settings with { Mo2Folder = folder }).Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleFileNameW")]
    private static extern int GetModuleFileName(nint module, [Out] char[] path, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")]
    private static extern nint GetModuleHandle(string name);
}
