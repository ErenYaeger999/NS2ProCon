namespace NS2Pro.App.Services;

internal static class ScreenshotStorage
{
    public static string Resolve(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) {
            string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrEmpty(pictures)) throw new DirectoryNotFoundException();
            folder = Path.Combine(pictures, "NS2ProCon");
        }
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\.\") || folder.StartsWith(@"\\?\"))
            throw new DirectoryNotFoundException();
        return Path.GetFullPath(folder);
    }

    public static string GetDirectory(string? folder)
    {
        string path = Resolve(folder);
        if (string.IsNullOrEmpty(folder)) Directory.CreateDirectory(path);
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException();
        return path;
    }

    public static void CheckWritable(string? folder)
    {
        var path = Path.Combine(GetDirectory(folder), $".ns2pro-{Guid.NewGuid():N}.tmp");
        using var test = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        test.WriteByte(0);
    }

    public static async Task<string> SaveAsync(string? folder, MemoryStream png, DateTime pressed, CancellationToken token)
    {
        if (png.Length == 0) throw new InvalidDataException();
        string dir = GetDirectory(folder);
        string temp = Path.Combine(dir, $".ns2pro-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true)) {
                created = true;
                png.Position = 0;
                await png.CopyToAsync(stream, token);
                await stream.FlushAsync(token);
            }
            token.ThrowIfCancellationRequested();
            string stem = pressed.ToString("'NS2Pro-'yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
            for (int i = 0; ; i++) {
                string name = (i == 0 ? stem : $"{stem}-{i}") + ".png";
                string path = Path.Combine(dir, name);
                try { File.Move(temp, path); created = false; return name; }
                catch (IOException) when (i < 100 && File.Exists(path)) { }
            }
        } finally {
            if (created) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
