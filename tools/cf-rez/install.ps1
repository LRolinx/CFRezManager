[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ResourceRoot,
    [string]$InstallDir = (Join-Path $PSScriptRoot 'bin\installed'),
    [string]$ExportDir,
    [string]$BaselineRoot
)
$ErrorActionPreference = 'Stop'

function Get-LocalFolderPath([string]$Folder) {
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Folder)
    if ($path -notmatch '^[A-Za-z]:\\.' -or [IO.File]::Exists($path)) {
        throw "Choose a local directory below a drive root: $path"
    }
    $dir = [IO.DirectoryInfo]::new($path)
    while ($null -ne $dir) {
        if ($dir.Exists -and ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Linked directory: $dir"
        }
        $dir = $dir.Parent
    }
    return $path.TrimEnd('\')
}

$root = Get-LocalFolderPath $ResourceRoot
if (-not [IO.Directory]::Exists($root)) { throw "Resource directory does not exist: $root" }
$dest = Get-LocalFolderPath $InstallDir
$cache = Get-LocalFolderPath (Join-Path $env:LOCALAPPDATA 'CFRezManager\cf-rez\v1')
$export = if ($ExportDir) { Get-LocalFolderPath $ExportDir } else { '' }
$paths = @($root, $dest, $cache)
if ($export) { $paths += $export }
$baseline = if ($BaselineRoot) { Get-LocalFolderPath $BaselineRoot } else { '' }
if ($baseline) {
    if (-not [IO.Directory]::Exists($baseline)) { throw "Baseline directory does not exist: $baseline" }
    $paths += $baseline
}
foreach ($a in $paths) {
    if (@($paths | Where-Object { ($a + '\').StartsWith($_ + '\', [StringComparison]::OrdinalIgnoreCase) }).Count -gt 1) {
        throw 'Resource, baseline, installation, cache and export directories must be separate.'
    }
}

$server = Join-Path $dest 'server'
$project = Join-Path $PSScriptRoot 'CFRez.Mcp.csproj'
dotnet publish $project -c Release --self-contained false -o $server
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
$exe = Join-Path $server 'CFRez.Mcp.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Missing server: $exe" }
foreach ($name in 'smoke_test.py','README.md','AI.md') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $dest
}

$settings = [ordered]@{ CFREZ_ROOT = $root; CFREZ_EXPORT = $export; CFREZ_CACHE = $cache; CFREZ_BASELINE = $baseline }
$config = [ordered]@{ command = $exe; args = @(); env = $settings }
$json = @{ mcpServers = @{ 'cf-rez' = $config } } | ConvertTo-Json -Depth 6
$toml = @('[mcp_servers.cf-rez]', ('command = ' + (ConvertTo-Json $exe -Compress)), 'args = []',
          '', '[mcp_servers.cf-rez.env]')
foreach ($key in $settings.Keys) {
    $toml += "$key = " + (ConvertTo-Json $settings[$key] -Compress)
}

$encoding = [Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllText((Join-Path $dest 'mcp.json'), "$json`n", $encoding)
[IO.File]::WriteAllLines((Join-Path $dest 'mcp.toml'), [string[]]$toml, $encoding)
Write-Output "Installed cf-rez in $dest"
Write-Output 'Merge mcp.json or mcp.toml into your client settings. No client configuration was changed.'
