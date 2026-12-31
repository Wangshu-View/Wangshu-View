param([string]$PackageDirectory = 'artifacts/scanning-dependency')
$ErrorActionPreference = 'Stop'
$packageRoot = (Resolve-Path -LiteralPath $PackageDirectory).Path
$metadataRoot = Join-Path $packageRoot 'metadata'
New-Item -ItemType Directory -Force -Path $metadataRoot | Out-Null
$reports = foreach ($package in Get-ChildItem -LiteralPath $packageRoot -Filter '*.nupkg') {
    $archive = [System.IO.Compression.ZipFile]::OpenRead($package.FullName)
    try {
        $nuspec = $archive.Entries | Where-Object { $_.FullName -match '\.nuspec$' } | Select-Object -First 1
        $reader = [System.IO.StreamReader]::new($nuspec.Open())
        try { $metadataXml = $reader.ReadToEnd() } finally { $reader.Dispose() }
        [xml]$metadata = $metadataXml
        $packageId = $metadata.package.metadata.id
        [System.IO.File]::WriteAllText((Join-Path $metadataRoot "$packageId.nuspec"), $metadataXml)
        foreach ($entry in $archive.Entries | Where-Object { $_.FullName -match '^README.*\.md$' }) {
            $reader = [System.IO.StreamReader]::new($entry.Open())
            try { [System.IO.File]::WriteAllText((Join-Path $metadataRoot "$packageId.$($entry.Name)"), $reader.ReadToEnd()) }
            finally { $reader.Dispose() }
        }
        [pscustomobject]@{
            Package = $packageId
            Version = $metadata.package.metadata.version
            License = $metadata.package.metadata.license.InnerText
            SourceCommit = $metadata.package.metadata.repository.commit
            PackageBytes = $package.Length
            ExpandedBytes = ($archive.Entries | Measure-Object -Property Length -Sum).Sum
            Sha256 = (Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash
            Entries = @($archive.Entries | Select-Object FullName,Length)
        }
    } finally { $archive.Dispose() }
}
$reports | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $packageRoot 'package-report.json') -Encoding utf8
$reports | Select-Object Package,Version,PackageBytes,ExpandedBytes,License
