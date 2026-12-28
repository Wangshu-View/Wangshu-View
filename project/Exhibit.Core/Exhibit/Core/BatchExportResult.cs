using System.Collections.Generic;

namespace Exhibit.Core;

public sealed record BatchExportResult(int Exported, IReadOnlyList<string> Failed);
