# Build an optional, offline, exact-base update for a portable release.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Previous,
    [Parameter(Mandatory)][string]$Current,
    [Parameter(Mandatory)][string]$OutputZip
)
$ErrorActionPreference = 'Stop'
$previousPath = (Resolve-Path -LiteralPath $Previous).Path
$currentPath = (Resolve-Path -LiteralPath $Current).Path
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputZip)
if (Test-Path -LiteralPath $output) { throw 'Choose a new ZIP path.' }
$stage = Join-Path (Split-Path $PSScriptRoot -Parent) ('.local/update-' + [guid]::NewGuid().ToString('N'))
New-Item -Path $stage -ItemType Directory | Out-Null
$source = Join-Path $previousPath 'Keyless.exe'
$target = Join-Path $currentPath 'Keyless.exe'
$delta = Join-Path $stage 'Keyless.delta'

# Match unchanged regions of the compressed single-file bundle, even if an earlier
# assembly changed length. A prefix only finds candidates. Verify every copied byte.
if (!('KeylessBlocks' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Collections.Generic;
public static class KeylessBlocks {
    public sealed class Part {
        public int Offset { get; set; } // -1 reads the next literal bytes from the delta
        public int Count { get; set; }
    }
    public static Part[] Build(string source, string target, string patch) {
        const int block = 65536;
        byte[] old = File.ReadAllBytes(source), next = File.ReadAllBytes(target);
        var anchors = new Dictionary<ulong, int>();
        for (int i = 0; i <= old.Length - block; i += block)
            anchors[BitConverter.ToUInt64(old, i)] = i;
        var parts = new List<Part>();
        using (var literals = File.Open(patch, FileMode.CreateNew, FileAccess.Write)) {
            int end = 0;
            for (int pos = 0; pos <= next.Length - block; pos++) {
                int from;
                if (!anchors.TryGetValue(BitConverter.ToUInt64(next, pos), out from)) continue;
                int count = 8;
                while (pos + count < next.Length && from + count < old.Length &&
                       next[pos + count] == old[from + count]) count++;
                if (count < block) continue;
                int start = pos;
                while (start > end && from > 0 && next[start - 1] == old[from - 1]) {
                    start--; from--; count++;
                }
                if (start > end) {
                    parts.Add(new Part { Offset = -1, Count = start - end });
                    literals.Write(next, end, start - end);
                }
                parts.Add(new Part { Offset = from, Count = count });
                end = start + count;
                pos = end - 1;
            }
            if (end < next.Length) {
                parts.Add(new Part { Offset = -1, Count = next.Length - end });
                literals.Write(next, end, next.Length - end);
            }
        }
        return parts.ToArray();
    }
}
'@
}
$files = foreach ($item in Get-ChildItem -LiteralPath $currentPath -File -Recurse) {
    $name = $item.FullName.Substring($currentPath.Length + 1).Replace('\', '/')
    if ($name -eq 'Keyless.exe') { continue }
    $hash = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
    if ($name.StartsWith('models/') -and $name -cne 'models/punctuation.onnx') {
        if ((Get-FileHash -LiteralPath (Join-Path $previousPath $name)).Hash -ne $hash) {
            throw "Model changed. Distribute the full package instead: $name"
        }
    } else {
        if ($name -cne 'models/punctuation.onnx' -and $name -notmatch '^(licenses/)?[\p{L}0-9_.-]+\.(txt|md|json)$') { throw "Unexpected portable file: $name" }
        $dest = Join-Path $stage "files/$name"
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest)) | Out-Null
        [IO.File]::Copy($item.FullName, $dest)
    }
    @{ Path = $name; Hash = $hash }
}
$parts = [KeylessBlocks]::Build($source, $target, $delta)
@{
    Parts = @($parts)
    Size = (Get-Item -LiteralPath $target).Length
    Previous = (Get-FileHash -LiteralPath $source).Hash
    Current = (Get-FileHash -LiteralPath $target).Hash
    Delta = (Get-FileHash -LiteralPath $delta).Hash
    Files = @($files)
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $stage 'update.json') -Encoding utf8
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Expand-KeylessUpdate.ps1') -Destination $stage
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $output, [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
$hash = (Get-FileHash -LiteralPath $output).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$output.sha256", "$hash  $([IO.Path]::GetFileName($output))" + [Environment]::NewLine, [Text.Encoding]::ASCII)
Get-Item -LiteralPath $output | Select-Object FullName, Length
