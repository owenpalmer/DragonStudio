using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace SoDMods.DragonStudio;

/// <summary>
/// The system's own file chooser (GNOME's, through zenity), from the game under Wine: Wine starts Linux programs given
/// by a Unix path, but doesn't pass their output back, and its handle on one says it has exited at once. So
/// <c>/bin/sh</c> writes zenity's answer to a part file and renames it when zenity closes. The chooser is its own window
/// and the game keeps running: <see cref="Tick"/> waits for the answer, then calls back (on the main thread) with the
/// chosen path as the game sees it (<c>Z:\...</c>), or null when cancelled. One at a time.
/// </summary>
internal static class FileDialog
{
    private static bool busy;
    private static Action<string> done;
    private static string answer; // the answer file, as the game sees it
    private static float nextPoll;

    public static bool Busy => busy;

    /// <summary>Opens the chooser at <paramref name="startDir"/>: a folder (<paramref name="folder"/>) or an image file.
    /// False if one is already open or it couldn't start.</summary>
    public static bool Choose(string title, string startDir, bool folder, Action<string> done)
    {
        if (Busy)
            return false;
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
        busy = false;
        Action<string> callback = done;
        done = null;
        callback?.Invoke(chosen);
    }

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
