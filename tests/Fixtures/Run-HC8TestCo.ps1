param([int]$Port = 58421)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$assembly = 'mocks/TestCo/bin/Debug/net10.0/PayLink.Mock.TestCo.dll'
$artifacts = Join-Path $repo 'artifacts/hc8'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$originalUrl = $env:ASPNETCORE_URLS
$originalTestUrl = $env:PAYLINK_HC8_TESTCO_URL

dotnet build (Join-Path $repo 'PayLink.slnx') --no-restore -v:q
if ($LASTEXITCODE -ne 0) { throw 'Solution build failed.' }

$env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
$env:PAYLINK_HC8_TESTCO_URL = "http://127.0.0.1:$Port/"
$process = Start-Process -FilePath 'dotnet' -ArgumentList @($assembly) `
    -WorkingDirectory $repo -WindowStyle Hidden -PassThru `
    -RedirectStandardOutput (Join-Path $artifacts 'testco-stdout.log') `
    -RedirectStandardError (Join-Path $artifacts 'testco-stderr.log')
try {
    $ready = $false
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        if ($process.HasExited) { throw "TestCo mock exited; see $artifacts." }
        try {
            $socket = [Net.Sockets.TcpClient]::new()
            $socket.Connect('127.0.0.1', $Port)
            $ready = $true
            break
        }
        catch { Start-Sleep -Milliseconds 100 }
        finally { if ($socket) { $socket.Dispose(); $socket = $null } }
    }
    if (-not $ready) { throw "TestCo mock did not start; see $artifacts." }
    dotnet test (Join-Path $repo 'tests/Modules/PayLink.Integration.Module.Tests/PayLink.Integration.Module.Tests.csproj') `
        --no-build --filter 'FullyQualifiedName~Hc8_testco_addition' --logger 'console;verbosity=normal'
    if ($LASTEXITCODE -ne 0) { throw 'HC8 TestCo test failed.' }
}
finally {
    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    Wait-Process -Id $process.Id -ErrorAction SilentlyContinue
    $env:ASPNETCORE_URLS = $originalUrl
    $env:PAYLINK_HC8_TESTCO_URL = $originalTestUrl
}
