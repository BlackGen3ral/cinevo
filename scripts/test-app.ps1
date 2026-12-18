[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Executable,
    [Parameter(Mandatory)]
    [ValidatePattern('^0\.\d+\.\d+$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Executable).Path
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
$profile = [IO.Directory]::CreateTempSubdirectory('Cinevo-qa-')
$app = $null
$client = $null
try {
    [IO.File]::WriteAllText((Join-Path $profile.FullName 'library.json'), '{"AutoCovers":false,"AutoUpdate":false}')
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.Environment['CINEVO_TEST_DATA'] = $profile.FullName
    $start.Environment['CINEVO_TEST_HEADLESS'] = '1'
    $app = [Diagnostics.Process]::Start($start)

    $sessionFile = Join-Path $profile.FullName 'web-test-url'
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    $address = $null
    do {
        if (Test-Path -LiteralPath $sessionFile -PathType Leaf) {
            $address = Get-Content -LiteralPath $sessionFile -Raw
            if ($address -cmatch '^(http://127\.0\.0\.1:\d+)/#([A-F0-9]{64})$') { break }
        }
        Start-Sleep -Milliseconds 150
    } until ($app.HasExited -or [DateTime]::UtcNow -ge $deadline)
    if ($address -cnotmatch '^(http://127\.0\.0\.1:\d+)/#([A-F0-9]{64})$') {
        throw 'A interface isolada não abriu.'
    }
    $origin = $Matches[1]
    $key = $Matches[2]
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $client = [Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromSeconds(10)
    $client.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $key)
    $status = $client.GetStringAsync("$origin/api/status").GetAwaiter().GetResult() | ConvertFrom-Json
    if ($status.version -ne $Version) { throw 'A versão da interface não corresponde à compilação.' }
    "PASS: Cinevo $Version abriu e respondeu com catálogo de teste isolado."
} finally {
    if ($null -ne $client) { $client.Dispose() }
    if ($null -ne $app) {
        if (!$app.HasExited) { $app.Kill($true); $app.WaitForExit() }
        $app.Dispose()
    }
    $resolved = Get-Item -LiteralPath $profile.FullName -Force
    if ($resolved.Parent.FullName -ne $tempRoot -or !$resolved.Name.StartsWith('Cinevo-qa-') -or
        ($resolved.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Pasta de teste inesperada.'
    }
    Remove-Item -LiteralPath $resolved.FullName -Recurse -Force
}
