param([int]$Port = 58491)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$artifacts = Join-Path $repo 'artifacts/electroco-v2'
$dataDirectory = Join-Path $artifacts ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$oldUrl = $env:ASPNETCORE_URLS
$oldVersion = $env:ElectroCo__ApiVersion
$oldKey = $env:ElectroCo__SigningKey
$oldData = $env:ElectroCo__DataDirectory
$oldFixture = $env:ElectroCo__SettlementFixture
$oldTestUrl = $env:PAYLINK_ELECTROCO_V2_URL

dotnet build (Join-Path $repo 'PayLink.slnx') --no-restore -v:q
if ($LASTEXITCODE -ne 0) { throw 'Solution build failed.' }

$env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
$env:ElectroCo__ApiVersion = '2'
$env:ElectroCo__SigningKey = 'local-electroco-v2-fixture-key'
$env:ElectroCo__DataDirectory = $dataDirectory
$env:ElectroCo__SettlementFixture = 'HC7Mismatch'
$env:PAYLINK_ELECTROCO_V2_URL = "http://127.0.0.1:$Port/"
$process = Start-Process -FilePath 'dotnet' `
    -ArgumentList @('mocks/ElectroCo/bin/Debug/net10.0/PayLink.Mock.ElectroCo.dll') `
    -WorkingDirectory $repo -WindowStyle Hidden -PassThru `
    -RedirectStandardOutput (Join-Path $artifacts 'stdout.log') `
    -RedirectStandardError (Join-Path $artifacts 'stderr.log')
try {
    $ready = $false
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        if ($process.HasExited) { throw "ElectroCo v2 exited; see $artifacts." }
        try {
            $socket = [Net.Sockets.TcpClient]::new()
            $socket.Connect('127.0.0.1', $Port)
            $ready = $true
            break
        }
        catch { Start-Sleep -Milliseconds 100 }
        finally { if ($socket) { $socket.Dispose(); $socket = $null } }
    }
    if (-not $ready) { throw 'ElectroCo v2 did not start.' }

    dotnet test (Join-Path $repo 'tests/Modules/PayLink.Integration.Module.Tests/PayLink.Integration.Module.Tests.csproj') `
        --no-build --filter 'FullyQualifiedName~ElectroCoV2LiveTests' --logger 'console;verbosity=normal'
    if ($LASTEXITCODE -ne 0) { throw 'ElectroCo v2 live test failed.' }
}
finally {
    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    Wait-Process -Id $process.Id -ErrorAction SilentlyContinue
    $env:ASPNETCORE_URLS = $oldUrl
    $env:ElectroCo__ApiVersion = $oldVersion
    $env:ElectroCo__SigningKey = $oldKey
    $env:ElectroCo__DataDirectory = $oldData
    $env:ElectroCo__SettlementFixture = $oldFixture
    $env:PAYLINK_ELECTROCO_V2_URL = $oldTestUrl
    $resolved = [IO.Path]::GetFullPath($dataDirectory)
    $expectedParent = [IO.Path]::GetFullPath($artifacts) + [IO.Path]::DirectorySeparatorChar
    if ($resolved.StartsWith($expectedParent) -and (Test-Path -LiteralPath $resolved)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
