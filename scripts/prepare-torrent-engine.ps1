param([Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$cache = Join-Path $root '.tools\torrent-runtime'
New-Item -ItemType Directory -Force $cache,$Destination | Out-Null

function Get-PinnedFile($name, $url, $expected) {
    $path = Join-Path $cache $name
    if (!(Test-Path -LiteralPath $path)) {
        Invoke-WebRequest $url -OutFile "$path.download" -TimeoutSec 120
        if ((Get-FileHash -LiteralPath "$path.download").Hash.ToLowerInvariant() -ne $expected) {
            throw "Falha no SHA-256 de $name."
        }
        Move-Item -LiteralPath "$path.download" -Destination $path
    }
    if ((Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant() -ne $expected) {
        throw "Falha no SHA-256 de $name."
    }
    return $path
}

$python = Get-PinnedFile 'python-3.13.17-embed-amd64.zip' 'https://www.python.org/ftp/python/3.13.17/python-3.13.17-embed-amd64.zip' '9e35319bffedab8b36ad44d8f377cb4f1733bcec257a0b6d04d94f01486ddb38'
$wheelName = 'libtorrent-2.1.3-cp313-cp313-win_amd64.whl'
$libtorrent = Get-PinnedFile $wheelName "https://files.pythonhosted.org/packages/3f/9e/76a7f60686c985e25f3483766aa9e3df68d3408551f058fe96669496e85b/$wheelName" '1c281deb5049370c7d5f0e0c09ebaa736644db8be003878bb2f1314ef3b33e37'

[IO.Compression.ZipFile]::ExtractToDirectory($python, $Destination, $true)
[IO.Compression.ZipFile]::ExtractToDirectory($libtorrent, $Destination, $true)
Copy-Item -LiteralPath (Join-Path $root 'Cinevo/TorrentEngine/worker.py') -Destination $Destination -Force
Copy-Item -LiteralPath (Join-Path $root 'Cinevo/TorrentEngine/libtorrent-COPYING.txt') -Destination $Destination -Force
