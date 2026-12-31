using System.IO;
using System.Text.Json;
using Exhibit.App.Capture;
using Exhibit.Scanning.Experimental;
namespace Exhibit.App.Scanning;
public sealed record ScanTuningState(ScanOptions Options, bool AutoQueue = true, int SchemaVersion = 0,
    Dictionary<ScanPreset,ScanOptions>? Profiles = null);
public static class ScanTuning
{
    private static string Config=>Path.Combine(AppContext.BaseDirectory,"data","scan-tuning.json");
    private static readonly object Gate=new();
    public static ScanTuningState Load()
    {
        lock(Gate)
        {
            try
            {
                var value=JsonSerializer.Deserialize<ScanTuningState>(File.ReadAllText(Config));
                if(value?.Options is not null)
                {
                    value.Options.Validate();
                    var profiles=new Dictionary<ScanPreset,ScanOptions>();
                    foreach(var pair in value.Profiles??[]) { pair.Value.Validate();if(pair.Key!=pair.Value.Preset)throw new ArgumentException("Preset mismatch");profiles[pair.Key]=pair.Value; }
                    var options=value.Options;
                    if(options.Preset is ScanPreset.OriginalColor or ScanPreset.Pencil)options=ScanOptions.For(ScanPreset.Comfortable);
                    // Upgrade the old factory Clean values, retaining a chosen light switch.
                    // A user's customized values remain untouched.
                    if(value.SchemaVersion<2&&options.Preset==ScanPreset.Clean&&options.PaperBrightness==244&&
                        options.Warmth==0&&options.InkStrength==0.28&&options.BackgroundStrength==0.95)
                        options=ScanOptions.For(ScanPreset.Clean) with {DocResPaperLight=options.DocResPaperLight};
                    profiles[options.Preset]=options;
                    return value with {Options=options,AutoQueue=value.SchemaVersion<1||value.AutoQueue,SchemaVersion=2,Profiles=profiles};
                }
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){}
            var preset=(ScanPreset)(int)ScanPreferences.Load();
            return new(ScanOptions.For(preset==ScanPreset.Clean?ScanPreset.Clean:ScanPreset.Comfortable),true,2);
        }
    }
    public static ScanOptions ForPreset(ScanTuningState state,ScanPreset preset)
        =>state.Options.Preset==preset?state.Options:state.Profiles?.GetValueOrDefault(preset)??ScanOptions.For(preset);
    public static void Save(ScanTuningState value)
    {
        lock(Gate)
        {
            value.Options.Validate();
            var profiles=new Dictionary<ScanPreset,ScanOptions>(Load().Profiles??[]);
            foreach(var pair in value.Profiles??[]){pair.Value.Validate();if(pair.Key!=pair.Value.Preset)throw new ArgumentException("Preset mismatch");profiles[pair.Key]=pair.Value;}
            profiles[value.Options.Preset]=value.Options;
            Directory.CreateDirectory(Path.GetDirectoryName(Config)!);
            File.WriteAllText(Config+".tmp",JsonSerializer.Serialize(value with {SchemaVersion=2,Profiles=profiles}));
            File.Move(Config+".tmp",Config,true);
        }
    }
}
