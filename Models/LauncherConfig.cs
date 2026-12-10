namespace PvzMultipleLauncher.Models;

public class LauncherConfig
{
    public double LaunchDelay { get; set; } = 3.0;
    public SandboxieSettings Sandboxie { get; set; } = new();
    public GameSettings Game { get; set; } = new();
    public CheatsSettings Cheats { get; set; } = new();
    public ObsSettings Obs { get; set; } = new();
}

public class SandboxieSettings
{
    public string Path { get; set; } = @"C:\Program Files\Sandboxie-Plus";
    public string Root { get; set; } = @"C:\Sandbox";
}

public class GameSettings
{
    public string Executable { get; set; } = "";
    public int Instances { get; set; } = 10;
    public double LaunchDelay { get; set; } = 3.0;
}

public class CheatsSettings
{
    public bool Enabled { get; set; } = false;
    public string Executable { get; set; } = "";
    public double LaunchDelay { get; set; } = 3.0;
}

public class ObsSettings
{
    public bool Enabled { get; set; } = false;
    public string Executable { get; set; } = "";
    public double LaunchDelay { get; set; } = 3.0;
    public int BatchSize { get; set; } = 1;
    public bool AutoStartRecording { get; set; } = false;
    public int BasePort { get; set; } = 4455;
    public string Password { get; set; } = System.Security.Cryptography.RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8", System.Globalization.CultureInfo.InvariantCulture);
    public string RecordingPath { get; set; } = "./rec";
    public string Format { get; set; } = "hybrid_mp4";
    public int Width { get; set; } = 1440;
    public int Height { get; set; } = 1080;
    public int Fps { get; set; } = 60;
}
