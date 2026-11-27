using System.Text.Json;
using Tibiantislyzer.Models;

namespace Tibiantislyzer.Services;

public sealed class ConfigService
{
    private readonly object _ioLock = new();
    private readonly string _path;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public AppConfig Config { get; private set; }

    public ConfigService(string baseDir)
    {
        _path = Path.Combine(baseDir, "config.json");
        Config = Load();
    }

    private AppConfig Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(_path));
                if (cfg is not null) return cfg;
            }
        }
        catch { }
        return new AppConfig();
    }

    public void Save()
    {
        lock (_ioLock)
        {
            try
            {
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Config, JsonOpts));
                File.Move(tmp, _path, overwrite: true);
            }
            catch { }
        }
    }
}
