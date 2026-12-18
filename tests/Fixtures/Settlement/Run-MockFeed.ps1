param(
    [ValidateSet('electroco', 'aquaco', 'topupnet')]
    [string]$Provider = 'electroco',
    [bool]$Closed = $true,
    [int]$Port = 58401
)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$assemblies = @{
    electroco = 'mocks/ElectroCo/bin/Debug/net10.0/PayLink.Mock.ElectroCo.dll'
    aquaco = 'mocks/AquaCo/bin/Debug/net10.0/PayLink.Mock.AquaCo.dll'
    topupnet = 'mocks/TopUpNet/bin/Debug/net10.0/PayLink.Mock.TopUpNet.dll'
}
$prefix = @{ electroco = 'ElectroCo'; aquaco = 'AquaCo'; topupnet = 'TopUpNet' }[$Provider]
$env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
[Environment]::SetEnvironmentVariable("${prefix}__SettlementFixture", 'HC7Mismatch')
[Environment]::SetEnvironmentVariable("${prefix}__SettlementClosed", $Closed.ToString())
$process = Start-Process -FilePath 'dotnet' -ArgumentList @($assemblies[$Provider]) `
    -WorkingDirectory $repo -WindowStyle Hidden -PassThru
try {
    $ready = $false
    for ($attempt = 0; $attempt -lt 50; $attempt++) {
        try {
            $socket = [Net.Sockets.TcpClient]::new()
            $socket.Connect('127.0.0.1', $Port)
            $ready = $true
            break
        }
        catch { Start-Sleep -Milliseconds 100 }
        finally { if ($socket) { $socket.Dispose(); $socket = $null } }
    }
    if (-not $ready) { throw "$Provider mock did not start." }

    $client = [Net.Http.HttpClient]::new()
    try {
        $unauthorized = $client.GetAsync("http://127.0.0.1:$Port/v1/settlements/2026-12-09").GetAwaiter().GetResult()
        if ($unauthorized.StatusCode -ne [Net.HttpStatusCode]::Unauthorized) {
            throw "Expected HTTP 401 without a settlement token, got $([int]$unauthorized.StatusCode)."
        }
        $unauthorized.Dispose()
        $client.DefaultRequestHeaders.Authorization =
            [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', 'local-mock-settlement-token')
        $response = $client.GetAsync("http://127.0.0.1:$Port/v1/settlements/2026-12-09").GetAwaiter().GetResult()
        if (-not $response.IsSuccessStatusCode) { throw "Settlement HTTP $([int]$response.StatusCode)." }
        $body = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        $checksum = [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData($body))
        $declared = [string]($response.Headers.GetValues('X-Content-SHA256') | Select-Object -First 1)
        if ($checksum -cne $declared) { throw 'Settlement checksum mismatch.' }
        $file = [Text.Encoding]::UTF8.GetString($body) | ConvertFrom-Json
        if ($file.rows.Count -ne 1 -or $file.rows[0].paymentRef -ne 'PL-HC7-REFUNDED-001' -or
            $file.rows[0].status -ne 'CONFIRMED' -or $file.closed -ne $Closed) {
            throw 'HC7 settlement fixture did not match the expected row or completeness flag.'
        }
        Write-Output "provider=$Provider status=200 file=$($file.fileId) closed=$($file.closed) rows=$($file.rows.Count) checksum=$checksum"
    }
    finally { $client.Dispose() }
}
finally {
    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    Wait-Process -Id $process.Id -ErrorAction SilentlyContinue
}
