using System.IO;
using System.Text.Json;
namespace Exhibit.App.Capture;
public static class ShutterPreferences
{
    public static readonly int[] Delays=[3,5,7,10];
    private static string Config=>Path.Combine(AppContext.BaseDirectory,"data","shutter-preferences.json");
    public static int LoadDelay()
    {
        try {var seconds=JsonSerializer.Deserialize<int>(File.ReadAllText(Config));return Delays.Contains(seconds)?seconds:5;}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException){return 5;}
    }
    public static void SaveDelay(int seconds)
    {
        if(!Delays.Contains(seconds))throw new ArgumentOutOfRangeException(nameof(seconds));
        Directory.CreateDirectory(Path.GetDirectoryName(Config)!);
        File.WriteAllText(Config+".tmp",JsonSerializer.Serialize(seconds));File.Move(Config+".tmp",Config,true);
    }
}
