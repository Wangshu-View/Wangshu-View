using System.Collections.Generic;
using Exhibit.Scanning.Experimental;

namespace Exhibit.App.Scanning;

public sealed record ScanTuningState(ScanOptions Options, bool AutoQueue = true, int SchemaVersion = 0, Dictionary<ScanPreset, ScanOptions>? Profiles = null);
