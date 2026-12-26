using Avalonia.Platform.Storage;
using Cord.Client;

namespace Cord.App.Ui;

/// <summary>Files chosen in the system's own dialog. A PC gives a path; a phone only gives a stream, so there the file goes through the app's cache.</summary>
public static class Files
{
    private static string Cache => Path.Combine(Path.GetTempPath(), "picked");
    private static string Clean(string name) { var n = string.Concat(name.Select(c => c is '/' or '\\' or '\0' || char.IsControl(c) ? '_' : c)).Trim(); return n is "" or "." or ".." ? "file" : n.Length > 150 ? n[^150..] : n; }

    /// <summary>Asks for files. An iPhone keeps its photos apart from its files, so there it asks where to look first.</summary>
    public static async Task<IReadOnlyList<IStorageFile>> Choose(IStorageProvider top, FilePickerOpenOptions how)
    {
#if IOS
        var types = how.FileTypeFilter?.SelectMany(f => f.MimeTypes ?? Array.Empty<string>()).ToList(); bool pictures = types == null || types.Any(t => t.StartsWith("image/")), videos = types == null || types.Any(t => t.StartsWith("video/"));
        if (pictures || videos)
        {
            var from = await PhonePhotos.Ask(); if (from == 0) return Array.Empty<IStorageFile>();
            if (from == 1)
            {
                var got = new List<IStorageFile>();
                foreach (var p in await PhonePhotos.Pick(pictures, videos, how.AllowMultiple)) if (await top.TryGetFileFromPathAsync(new Uri("file://" + Uri.EscapeDataString(p).Replace("%2F", "/"))) is { } f) got.Add(f);
                return got;
            }
        }
#endif
        return await top.OpenFilePickerAsync(how);
    }

    /// <summary>A path to the chosen file (null when there is none, or it's over maxMB).</summary>
    public static async Task<string?> Local(IStorageFile? f, int maxMB = 0)
    {
        if (f == null) return null;
        if (!Sys.Phone) return f.TryGetLocalPath();
        var name = Clean(f.Name);
        if (maxMB > 0 && (await f.GetBasicPropertiesAsync()).Size > (ulong)maxMB * 1048576UL) { Toasts.Show($"{name} is too big. The limit here is {maxMB} MB.", true); return null; }
        var dir = Path.Combine(Cache, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        await using (var from = await f.OpenReadAsync()) await using (var to = File.Create(path)) await from.CopyToAsync(to);
        return path;
    }

    /// <summary>Asks where to save, then lets "write" fill the file. Gives the name it was saved under, or null when cancelled.</summary>
    public static async Task<string?> Save(IStorageProvider top, FilePickerSaveOptions how, Func<string, Task> write)
    {
#if ANDROID
        // with its kind known, Android calls a second copy "photo (1).jpg", not "photo.jpg (1)"
        if (Android.Webkit.MimeTypeMap.Singleton?.GetMimeTypeFromExtension(Path.GetExtension(how.SuggestedFileName ?? "").TrimStart('.').ToLowerInvariant()) is { } mime) how.FileTypeChoices = new[] { new FilePickerFileType(mime) { MimeTypes = new[] { mime } } };
#endif
#if IOS
        // iOS's own sheet: Save Image, Save to Files, or straight into another app. It wants the finished file with its real name
        var mine = Path.Combine(Cache, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(mine); var full = Path.Combine(mine, Clean(how.SuggestedFileName ?? "file"));
        try { await write(full); return await PhonePhotos.Share(full) ? Path.GetFileName(full) : null; } finally { try { Directory.Delete(mine, true); } catch { } }
#else
        var file = await top.SaveFilePickerAsync(how);
        if (file == null) return null;
        if (!Sys.Phone) { if (file.TryGetLocalPath() is not { } p) return null; await write(p); return Path.GetFileName(p); }
        Directory.CreateDirectory(Cache); var tmp = Path.Combine(Cache, Guid.NewGuid().ToString("N"));
        try
        {
            await write(tmp);
            await using var from = File.OpenRead(tmp); await using var to = await file.OpenWriteAsync(); await from.CopyToAsync(to);
            return file.Name;
        }
        catch { try { await file.DeleteAsync(); } catch { } throw; }
        finally { try { File.Delete(tmp); } catch { } }
#endif
    }

    /// <summary>Forget the copies made earlier (at start).</summary>
    public static void Tidy() { try { if (Directory.Exists(Cache)) Directory.Delete(Cache, true); } catch { } }
}
