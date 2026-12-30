using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

internal sealed record GameWindow(GameProcess Process, string Caption)
{
    public bool HasWindow => Caption.Length > 0;
    public string Name => HasWindow ? Caption : Process.Name;
    public override string ToString() => HasWindow ? $"{Caption} ({Process.Name})" : $"{Process.Name} (PID {Process.Pid})";
}

internal static class GameTargets
{
    internal static GameWindow[] List(IEnumerable<GameWindow> choices, bool includeBackground) => choices
        .Where(choice => choice.HasWindow || includeBackground)
        .OrderByDescending(choice => choice.HasWindow)
        .ThenBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(choice => choice.Process.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(choice => choice.Process.Pid)
        .ToArray();

    internal static int SelectionIndex(GameWindow[] choices, GameProcess? prior) =>
        prior is null ? -1 : Array.FindIndex(choices, choice => choice.Process == prior);

    public static GameWindow[] Discover(bool includeBackground)
    {
        using var self = Process.GetCurrentProcess();
        int session = self.SessionId;
        var choices = new List<GameWindow>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id <= 4 || process.Id == self.Id || process.SessionId != session) continue;
                    string caption = process.MainWindowTitle.Trim();
                    if (caption.Length > 0 || includeBackground)
                        choices.Add(new(Identity(process), caption));
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
        }
        return choices.ToArray();
    }

    public static GameWindow? Foreground()
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero || handle == GetShellWindow() ||
            GetWindowThreadProcessId(handle, out uint pid) == 0 || pid <= 4 || pid == Environment.ProcessId)
            return null;

        var title = new StringBuilder(512);
        if (GetWindowText(handle, title, title.Capacity) == 0) return null;
        string caption = title.ToString().Trim();
        if (caption.Length == 0) return null;

        try
        {
            using var process = Process.GetProcessById(checked((int)pid));
            var identity = Identity(process);
            if (GetForegroundWindow() != handle || GetWindowThreadProcessId(handle, out uint currentPid) == 0 ||
                currentPid != pid || process.HasExited) return null;
            return new(identity, caption);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static GameProcess Identity(Process process) =>
        new(process.Id, process.ProcessName, process.StartTime.ToUniversalTime().Ticks);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr handle, StringBuilder title, int capacity);
}
