namespace DeskPanel.Protocol;

public static class ProtocolPaths
{
    public const int Version = 1;
    public const int LoopbackPort = 8765;
    public const int LanPort = 8766;
    public const string MdnsServiceType = "_deskpanel._tcp.local";

    public static string FindProtocolRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "protocol", "schemas");
            if (Directory.Exists(candidate))
            {
                return Path.Combine(dir.FullName, "protocol");
            }

            dir = dir.Parent;
        }

        var outputSchemas = Path.Combine(AppContext.BaseDirectory, "schemas");
        if (Directory.Exists(outputSchemas))
        {
            return AppContext.BaseDirectory;
        }

        throw new DirectoryNotFoundException("Could not locate the DeskPanel protocol schemas.");
    }
}
