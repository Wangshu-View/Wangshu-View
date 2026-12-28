using System;
using System.Collections.Generic;

namespace Exhibit.App.Scanning;

internal sealed record ScanWorkerMessage(string Kind, Guid Id, string? Stage = null, ScanVersion? Version = null, string? Error = null, Dictionary<string, double>? Stages = null, double PrivateMiB = 0.0, string? Backend = null, string? DetectionNote = null, string[]? NativeModules = null);
