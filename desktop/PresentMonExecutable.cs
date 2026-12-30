using System.Diagnostics;
using System.Security.Cryptography;

internal sealed class PresentMonExecutable : IDisposable
{
    internal const string ResourceName = "Necromancer.PresentMon";
    private readonly FileStream verifiedFile;
    private readonly DirectoryInfo? temporaryDirectory;

    private PresentMonExecutable(FileStream verifiedFile, DirectoryInfo? temporaryDirectory)
    {
        this.verifiedFile = verifiedFile;
        this.temporaryDirectory = temporaryDirectory;
    }

    public static async Task<PresentMonExecutable> OpenAsync(CancellationToken token)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "tools", PresentMon.ExecutableName);
        DirectoryInfo? directory = null;
        FileStream? file = null;
        try
        {
            // The Store package can run its installed copy. Standalone builds use the embedded copy.
            if (!File.Exists(path))
            {
                using var resource = typeof(PresentMonExecutable).Assembly.GetManifestResourceStream(ResourceName)
                    ?? throw new FileNotFoundException("The bundled PresentMon console executable is missing.");
                directory = Directory.CreateTempSubdirectory("necromancer-presentmon-");
                path = Path.Combine(directory.FullName, PresentMon.ExecutableName);
                await using var executable = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await resource.CopyToAsync(executable, token);
            }

            // Hold the verified file open as read-only for the lifetime of the capture.
            file = File.OpenRead(path);
            var digest = await SHA256.HashDataAsync(file, token);
            if (!Convert.ToHexString(digest).Equals(PresentMon.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("PresentMon failed the release integrity check.");
            return new(file, directory);
        }
        catch
        {
            file?.Dispose();
            CleanUp(directory);
            throw;
        }
    }

    public ProcessStartInfo Prepare(params string[] args)
    {
        var info = new ProcessStartInfo(verifiedFile.Name)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(verifiedFile.Name)!
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        return info;
    }

    public void Dispose()
    {
        verifiedFile.Dispose();
        CleanUp(temporaryDirectory);
    }

    private static void CleanUp(DirectoryInfo? directory)
    {
        if (directory is null) return;
        try
        {
            File.Delete(Path.Combine(directory.FullName, PresentMon.ExecutableName));
            directory.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
