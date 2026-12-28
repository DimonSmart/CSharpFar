using System.Text.Json;

namespace CSharpFar.FileSystem;

/// <summary>A small transactional JSON list store for connection metadata.</summary>
public sealed class AtomicJsonListStore<T>
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly object _gate = new();
    private string? _expectedJson;
    private bool _loaded;

    public AtomicJsonListStore(string path) => _path = Path.GetFullPath(path);

    public IReadOnlyList<T> Load()
    {
        lock (_gate)
        {
            string? json = AtomicConfigurationFile.ReadTextOrNull(_path);
            IReadOnlyList<T> list = Deserialize(json);
            _expectedJson = json;
            _loaded = true;
            return list;
        }
    }

    public void Save(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_gate)
        {
            string proposed = JsonSerializer.Serialize(items, JsonOptions);
            using var fileLock = AtomicConfigurationFile.Acquire(_path);

            if (!_loaded)
            {
                // Preserve callers that explicitly Save a new list without
                // first loading it, while refusing to overwrite invalid JSON.
                string? current = AtomicConfigurationFile.ReadTextOrNull(_path);
                _ = Deserialize(current);
                _expectedJson = current;
            }

            AtomicConfigurationFile.WriteTextIfUnchanged(_path, _expectedJson, proposed);
            _expectedJson = proposed;
            _loaded = true;
        }
    }

    private IReadOnlyList<T> Deserialize(string? json)
    {
        if (json is null) return [];
        try
        {
            return JsonSerializer.Deserialize<List<T>>(json, JsonOptions)
                ?? throw new InvalidDataException("Expected a JSON array.");
        }
        catch (Exception error) when (error is JsonException or NotSupportedException or InvalidDataException)
        {
            throw new InvalidDataException($"Invalid connection metadata: '{_path}'.", error);
        }
    }
}
