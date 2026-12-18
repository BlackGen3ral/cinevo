[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^v0\.\d+\.\d+-beta\.\d+$')]
    [string]$Tag,
    [string]$Repository = 'BlackGen3ral/cinevo'
)

$ErrorActionPreference = 'Stop'
$releaseJson = gh release view $Tag --repo $Repository --json tagName,isPrerelease,isDraft,assets
if ($LASTEXITCODE -ne 0) { throw 'Falha ao consultar a versão publicada.' }
$release = $releaseJson | ConvertFrom-Json
if ($release.tagName -ne $Tag -or !$release.isPrerelease -or $release.isDraft) {
    throw 'A versão precisa estar publicada como Beta.'
}

$assetNames = @('Cinevo-Setup.exe', 'Cinevo-Update.exe', 'runtime-id.txt', 'SHA256SUMS.txt', 'vlc-3.0.24-source.tar.xz')
foreach ($name in $assetNames) {
    if (!($release.assets | Where-Object { $_.name -ceq $name -and $_.state -eq 'uploaded' -and $_.size -gt 0 })) {
        throw "Arquivo ausente na versão publicada. $name"
    }
}

$manifest = gh release download $Tag --repo $Repository --pattern SHA256SUMS.txt --output -
if ($LASTEXITCODE -ne 0) { throw 'Falha ao ler o manifesto de integridade.' }
$expected = @{}
foreach ($line in $manifest) {
    if ($line -cnotmatch '^([a-f0-9]{64})  (Cinevo-(?:Setup|Update)\.exe|runtime-id\.txt)$' -or
        $expected.ContainsKey($Matches[2])) {
        throw 'Manifesto de integridade inválido.'
    }
    $expected[$Matches[2]] = $Matches[1]
}
if ($expected.Count -ne 3) { throw 'Manifesto de integridade incompleto.' }
$expected['vlc-3.0.24-source.tar.xz'] = 'e7cab503d1d7d5849b89d2cf0e1ee60d0ef6d012407791b644b9cfc0cc225fdf'

foreach ($name in $expected.Keys) {
    $start = [Diagnostics.ProcessStartInfo]::new('gh')
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    foreach ($argument in @('release', 'download', $Tag, '--repo', $Repository, '--pattern', $name, '--output', '-')) {
        $start.ArgumentList.Add($argument)
    }
    $download = [Diagnostics.Process]::Start($start)
    try {
        $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($download.StandardOutput.BaseStream)).ToLowerInvariant()
        $download.WaitForExit()
        if ($download.ExitCode -ne 0 -or $hash -cne $expected[$name]) {
            throw "Falha ao conferir a integridade de $name."
        }
        "VERIFIED $name $hash"
    } finally {
        if (!$download.HasExited) { $download.Kill($true); $download.WaitForExit() }
        $download.Dispose()
    }
}
