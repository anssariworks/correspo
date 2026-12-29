using System.Text.Json;

namespace Correspo;

/// <summary>
/// A small file with somebody's choices in it. One that another program holds isn't taken for an empty one, because the empty one would then be written over it.
/// One that is damaged is kept beside the new one.
/// </summary>
public static class SafeFile
{
    /// <summary>A virus scanner or a backup can hold a file for a moment.</summary>
    public static string Text(string file)
    {
        for (int i = 0; ; i++)
            try { return File.ReadAllText(file); }
            catch (Exception ex) when (i < 8 && ex is IOException or UnauthorizedAccessException && ex is not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(80); }
    }

    /// <param name="held">The file is there and couldn't be read. Whoever asked must not write over it.</param>
    /// <returns>Null when there is no such file, when it is held and when it is damaged.</returns>
    public static T? Read<T>(string file, JsonSerializerOptions? options, out bool held) where T : class
    {
        held = false;
        try { return JsonSerializer.Deserialize<T>(Text(file), options); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { held = true; return null; }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { Aside(file); return null; }
    }
    /// <summary>Keeps a file that nobody can read any more, so that what is in it isn't lost with it.</summary>
    public static void Aside(string file) { try { File.Copy(file, file + ".unreadable", true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    /// <summary>On the disk before it takes the place of the old one, or a power cut could leave an empty file under the right name.</summary>
    public static void Write<T>(string file, T value, JsonSerializerOptions? options = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!); var part = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        using (var f = new FileStream(part, FileMode.CreateNew, FileAccess.Write)) { f.Write(JsonSerializer.SerializeToUtf8Bytes(value, options)); f.Flush(true); }
        try { File.Move(part, file, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { try { File.Delete(part); } catch (Exception late) when (late is IOException or UnauthorizedAccessException) { } throw; }
    }
}
