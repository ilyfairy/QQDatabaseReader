using System.Data.Common;
using WeComDatabase.Core.Models;

namespace WeComDatabase.Core.Services;

/// <summary>
/// 用本账号 CacheMapping / Emotion 目录下的映射库把附件编号对应到本地缓存文件，不跨账号按文件名猜测。
/// 映射库只在找不到文件时按需重读，并且只重读变化过的那几份。
/// </summary>
internal sealed class LocalAttachmentResolver(string accountDirectory)
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);
    private readonly object _gate = new();
    private readonly Dictionary<string, MappingFile> _mappings = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<string>> _references = new(StringComparer.Ordinal);
    private Dictionary<string, List<string>> _fileNames = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastRefresh = DateTime.MinValue;

    private sealed record MappingFile(long Length, DateTime LastWriteTime, IReadOnlyList<(string Key, string Path)> Entries);

    public string? Resolve(WeComAttachment attachment)
    {
        lock (_gate)
        {
            if (_lastRefresh == DateTime.MinValue)
                Refresh();
            if (Find(attachment) is { } path)
                return path;
            // 刚收到的附件可能还没写进已读取的映射；限制频率，避免滚动时反复重读。
            if (DateTime.UtcNow - _lastRefresh < RefreshInterval || !Refresh())
                return null;
            return Find(attachment);
        }
    }

    private string? Find(WeComAttachment attachment)
    {
        foreach (var path in attachment.Paths)
            if (Existing(path) is { } found)
                return found;
        foreach (var suffix in new[] { "", "_mid", "_thumb" })
            foreach (var reference in attachment.References)
                if (_references.TryGetValue(reference + suffix, out var paths))
                    foreach (var path in paths)
                        if (Existing(path) is { } found)
                            return found;
        if (attachment.References.Count > 0 || attachment.Name.Length == 0 || !_fileNames.TryGetValue(attachment.Name, out var named))
            return null;
        // 没有编号时只接受唯一且大小相符的同名缓存，避免打开同名的其它附件。
        var matches = named.Select(Existing).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => attachment.Size <= 0 || new FileInfo(path).Length == attachment.Size).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>重读变化过的映射库；有变化时返回 true。</summary>
    private bool Refresh()
    {
        _lastRefresh = DateTime.UtcNow;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var folder in new[] { "CacheMapping", "Emotion" })
        {
            var directory = Path.Combine(accountDirectory, folder);
            if (!Directory.Exists(directory))
                continue;
            foreach (var database in Directory.EnumerateFiles(directory, "*.db"))
            {
                seen.Add(database);
                var file = new FileInfo(database);
                var wal = new FileInfo(database + "-wal");
                var stamp = (file.Length + (wal.Exists ? wal.Length : 0), wal.Exists && wal.LastWriteTimeUtc > file.LastWriteTimeUtc ? wal.LastWriteTimeUtc : file.LastWriteTimeUtc);
                if (_mappings.TryGetValue(database, out var known) && (known.Length, known.LastWriteTime) == stamp)
                    continue;
                if (ReadMapping(database, folder == "Emotion") is { } entries)
                {
                    _mappings[database] = new MappingFile(stamp.Item1, stamp.Item2, entries);
                    changed = true;
                }
            }
        }
        foreach (var removed in _mappings.Keys.Where(path => !seen.Contains(path)).ToArray())
            changed |= _mappings.Remove(removed);
        if (!changed)
            return false;

        var references = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var fileNames = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, path) in _mappings.Values.SelectMany(static mapping => mapping.Entries))
        {
            Add(references, key, path);
            Add(fileNames, Path.GetFileName(path), path);
        }
        _references = references;
        _fileNames = fileNames;
        return true;
    }

    private IReadOnlyList<(string, string)>? ReadMapping(string database, bool emotion)
    {
        try
        {
            return WeComDatabaseService.Read(database, [], connection =>
            {
                var entries = new List<(string, string)>();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT type, key, file_name FROM mapping WHERE file_name <> ''";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    if (!reader.IsDBNull(1) && !reader.IsDBNull(2) && Expand(reader.GetString(2), reader.GetInt32(0), emotion) is { } path)
                        entries.Add((reader.GetString(1), path));
                return entries;
            });
        }
        catch (Exception error) when (error is DbException or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            // 某份映射被占用或格式不同时，仍可使用消息里记录的路径；下次刷新会再试。
            return null;
        }
    }

    /// <summary>相对路径按类型放在 Cache/File|Image|Voice|Video 或 Emotion 下。</summary>
    private string? Expand(string path, int type, bool emotion)
    {
        if (MessageDecoder.IsLocalPath(path))
            return path;
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
            return null;
        var kind = type switch { 1 => "File", 2 => "Image", 3 => "Voice", 4 => "Video", _ => null };
        if (!emotion && kind is null)
            return null;
        var root = Path.GetFullPath(emotion ? Path.Combine(accountDirectory, "Emotion") : Path.Combine(accountDirectory, "Cache", kind!)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, path));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>账号目录被移动过时，把记录里的 …\账号\Cache|Emotion\… 换到当前账号目录下。</summary>
    private string? Existing(string path)
    {
        if (!MessageDecoder.IsLocalPath(path))
            return null;
        if (File.Exists(path))
            return path;
        foreach (var folder in new[] { "Cache", "Emotion" })
        {
            var marker = Path.DirectorySeparatorChar + Path.GetFileName(accountDirectory) + Path.DirectorySeparatorChar + folder + Path.DirectorySeparatorChar;
            var start = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
                continue;
            var root = Path.GetFullPath(Path.Combine(accountDirectory, folder)) + Path.DirectorySeparatorChar;
            var rebased = Path.GetFullPath(Path.Combine(root, path[(start + marker.Length)..]));
            if (rebased.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(rebased))
                return rebased;
        }
        return null;
    }

    private static void Add(Dictionary<string, List<string>> index, string key, string path)
    {
        if (!index.TryGetValue(key, out var paths))
            index[key] = paths = [];
        paths.Add(path);
    }
}
