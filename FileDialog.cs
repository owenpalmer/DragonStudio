using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace SoDMods.DragonStudio;

/// <summary>
/// The system's own file chooser, one at a time; the game keeps running while it's open, and <see cref="Tick"/> calls
/// back (on the main thread) with the chosen path as the game sees it, or null when cancelled.
/// <list type="bullet">
/// <item>Windows (and Wine without zenity): the Open dialog (<c>GetOpenFileNameW</c>), on a thread of its own, owned by
/// the game's window.</item>
/// <item>Wine with zenity: GNOME's chooser. Wine starts Linux programs given by a Unix path, but doesn't pass their
/// output back, and its handle on one says it has exited at once. So <c>/bin/sh</c> writes zenity's answer to a part
/// file and renames it when zenity closes; the path comes back as <c>Z:\...</c>.</item>
/// </list>
/// </summary>
internal static class FileDialog
{
    private static bool busy;
    private static Action<string> done;
    private static string answer; // the answer file, as the game sees it
    private static float nextPoll;

    public static bool Busy => busy;

    /// <summary>Opens the chooser at <paramref name="startDir"/>: a folder (<paramref name="folder"/>, Wine's zenity only)
    /// or an image file. False if one is already open or it couldn't start.</summary>
    public static bool Choose(string title, string startDir, bool folder, Action<string> done)
    {
        if (Busy)
            return false;
        if (!UseZenity)
            return !folder && ChooseWindows(title, startDir, done);
        try
        {
            answer = Path.Combine(Path.GetDirectoryName(Painter.TexturesDir), "file-chooser-answer.txt");
            string part = answer + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(answer));
            foreach (string f in new[] { answer, part })
                if (File.Exists(f))
                    File.Delete(f);
            string start = ToUnix(startDir);
            string command = "/usr/bin/zenity --file-selection" + (folder ? " --directory" : "") + " --title=" + Quote(title) +
                             (start != null ? " --filename=" + Quote(start.TrimEnd('/') + "/") : "") +
                             (folder ? "" : " --file-filter=" + Quote("Images | *.png *.PNG *.jpg *.JPG *.jpeg") + " --file-filter=" + Quote("All files | *")) +
                             " > " + Quote(ToUnix(part)) + " 2>/dev/null; mv -f " + Quote(ToUnix(part)) + " " + Quote(ToUnix(answer));
            Process.Start(new ProcessStartInfo("/bin/sh", "-c \"" + command + "\"") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
            FileDialog.done = done;
            busy = true;
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("file chooser: " + e.Message);
            return false;
        }
    }

    /// <summary>Per frame: once the chooser has closed (its answer file is there), the answer goes to the callback.</summary>
    public static void Tick()
    {
        if (!busy || UnityEngine.Time.unscaledTime < nextPoll)
            return;
        nextPoll = UnityEngine.Time.unscaledTime + 0.2f;
        string chosen = null;
        if (dialog != null)
        {
            if (dialog.IsAlive)
                return;
            dialog = null;
            chosen = dialogAnswer;
            Finish(chosen);
            return;
        }
        try
        {
            if (!File.Exists(answer))
                return;
            string line = File.ReadAllText(answer).Trim();
            File.Delete(answer);
            if (line.StartsWith("/"))
                chosen = FromUnix(line);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("file chooser: " + e.Message);
        }
        Finish(chosen);
    }

    private static void Finish(string chosen)
    {
        busy = false;
        Action<string> callback = done;
        done = null;
        callback?.Invoke(chosen);
    }

    // ------------------------------------------------------------------ Windows: the Open dialog

    private static Thread dialog;
    private static volatile string dialogAnswer;
    private static bool? useZenity;

    /// <summary>Under Wine (its ntdll has <c>wine_get_version</c>) with zenity there (Wine's Z: is the Unix root).</summary>
    private static bool UseZenity => useZenity ??= IsWine() && File.Exists(@"Z:\usr\bin\zenity");

    private static bool IsWine()
    {
        try
        {
            IntPtr ntdll = GetModuleHandle("ntdll.dll");
            return ntdll != IntPtr.Zero && GetProcAddress(ntdll, "wine_get_version") != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
    }

    private static bool ChooseWindows(string title, string startDir, Action<string> done)
    {
        IntPtr owner = GetActiveWindow(); // the game's window, asked on its own thread
        string start = startDir;
        try
        {
            if (!string.IsNullOrEmpty(start))
                Directory.CreateDirectory(start);
        }
        catch
        {
            start = null;
        }
        dialogAnswer = null;
        dialog = new Thread(() => dialogAnswer = OpenDialog(owner, title, start)) { IsBackground = true, Name = "DragonStudio file chooser" };
        try
        {
            dialog.SetApartmentState(ApartmentState.STA); // the dialog's shell parts want a single-threaded apartment
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning("file chooser: " + e.Message);
        }
        FileDialog.done = done;
        busy = true;
        dialog.Start();
        return true;
    }

    private const int MaxPath = 4096;

    /// <summary>The Open dialog (blocks its thread until it closes): the chosen file, or null.</summary>
    private static string OpenDialog(IntPtr owner, string title, string startDir)
    {
        IntPtr buffer = Marshal.AllocHGlobal(MaxPath * 2);
        try
        {
            Marshal.Copy(new byte[MaxPath * 2], 0, buffer, MaxPath * 2);
            OpenFileName ofn = new()
            {
                hwndOwner = owner,
                lpstrFilter = "Images (*.png, *.jpg)\0*.png;*.jpg;*.jpeg\0All files\0*.*\0\0",
                nFilterIndex = 1,
                lpstrFile = buffer,
                nMaxFile = MaxPath,
                lpstrInitialDir = startDir,
                lpstrTitle = title,
                Flags = OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnNoChangeDir,
            };
            ofn.lStructSize = Marshal.SizeOf(ofn);
            return GetOpenFileNameW(ofn) ? Marshal.PtrToStringUni(buffer) : null;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("file chooser: " + e.Message);
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private const int OfnNoChangeDir = 0x8, OfnPathMustExist = 0x800, OfnFileMustExist = 0x1000, OfnExplorer = 0x80000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private class OpenFileName
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public string lpstrFilter;
        public string lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        public string lpstrFileTitle;
        public int nMaxFileTitle;
        public string lpstrInitialDir;
        public string lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetOpenFileNameW([In, Out] OpenFileName ofn);

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    /// <summary>"Z:\mnt\x\y.png" → "/mnt/x/y.png" (Wine's Z: is the Unix root); null for other drives.</summary>
    public static string ToUnix(string path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        path = Path.GetFullPath(path);
        return Regex.IsMatch(path, @"^[Zz]:\\") ? "/" + path.Substring(3).Replace('\\', '/') : null;
    }

    public static string FromUnix(string path) => "Z:" + path.Replace('/', '\\');

    /// <summary>For the shell, inside the double quotes of the command line: 'single quoted', with ' itself as '\''
    /// (and no double quotes, which would end the command line's argument).</summary>
    private static string Quote(string s) => "'" + s.Replace("\"", "").Replace("'", "'\\''") + "'";
}
