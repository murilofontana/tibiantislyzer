using Tibiantislyzer.Data;
using Tibiantislyzer.Services;
using Tibiantislyzer.UI;

namespace Tibiantislyzer;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        ApplicationConfiguration.Initialize();

        string dataDir = ResolveDataDirectory();
        var configService = new ConfigService(dataDir);
        var db = new Tibia74Database(dataDir);
        using var engine = new MonitorEngine(configService, db, dataDir);

        Application.Run(new MainForm(configService, db, engine, dataDir));
    }

    /// <summary>
    /// Stores config.json, custom_prices.json, hunts/, and screenshots/ in the project root when running from source
    /// (so dotnet clean or switching Debug/Release never wipes user data), or beside the executable when published.
    /// </summary>
    private static string ResolveDataDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Tibiantislyzer.slnx")) ||
                File.Exists(Path.Combine(dir.FullName, "Tibiantislyzer.sln")))
            {
                return dir.FullName;
            }
        }
        return AppContext.BaseDirectory;
    }
}
