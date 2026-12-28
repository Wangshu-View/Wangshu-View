using System;
using Exhibit.Scanning.Experimental;

namespace Exhibit.App.Scanning;

internal sealed record ScanWorkerRequest(Guid Id, string Source, string Root, ScanOptions Options, bool BypassModels);
