using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace QQDatabaseExplorer.Models;

/// <summary>企业微信表情：文字里的 “[微笑]” 等名称 (含别名) 对应的高清 PNG，整理自企业微信的 faceconfig 和资源清单。</summary>
public static class WeComFaceCatalog
{
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "Assets", "WeComFaces");
    private static readonly Lazy<IReadOnlyDictionary<string, string>> Faces = new(Load);

    /// <summary>表情图片路径；<paramref name="token"/> 带方括号，例如 “[微笑]”。</summary>
    public static string? GetAssetPath(string token) => Faces.Value.GetValueOrDefault(token);

    private static IReadOnlyDictionary<string, string> Load()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var catalog = Path.Combine(Root, "catalog.json");
        if (!File.Exists(catalog))
            return result;
        using var document = JsonDocument.Parse(File.ReadAllText(catalog));
        foreach (var entry in document.RootElement.GetProperty("faces").EnumerateArray())
        {
            var file = entry.GetProperty("file").GetString();
            if (file is null || Path.GetFileName(file) != file)
                continue;
            var path = Path.Combine(Root, file);
            if (!File.Exists(path))
                continue;
            foreach (var alias in entry.GetProperty("aliases").EnumerateArray())
                if (alias.GetString() is { } name)
                    result.TryAdd(name, path);
        }
        return result;
    }
}
