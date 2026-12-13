param(
    [int]$BasePort = 58331,
    [ValidateSet('none', 'electroco', 'aquaco', 'topupnet')]
    [string[]]$Modes = @('none', 'electroco', 'aquaco', 'topupnet')
)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$artifacts = Join-Path $repo 'artifacts/nfr3'
$temporaryData = Join-Path $artifacts 'tmp-data'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null

dotnet build (Join-Path $repo 'PayLink.slnx') --no-restore -v:q
if ($LASTEXITCODE -ne 0) { throw 'The solution build failed.' }

$names = @('electroco', 'aquaco', 'topupnet')
$assemblies = @{
    electroco = 'mocks/ElectroCo/bin/Debug/net10.0/PayLink.Mock.ElectroCo.dll'
    aquaco = 'mocks/AquaCo/bin/Debug/net10.0/PayLink.Mock.AquaCo.dll'
    topupnet = 'mocks/TopUpNet/bin/Debug/net10.0/PayLink.Mock.TopUpNet.dll'
}

foreach ($mode in $Modes) {
    $running = @()
    try {
        New-Item -ItemType Directory -Path $temporaryData -Force | Out-Null
        $env:ElectroCo__Scenario = 'Success'
        $env:ElectroCo__DataDirectory = Join-Path $temporaryData 'electroco'
        $env:AquaCo__Scenario = 'Success'
        $env:AquaCo__DelayMilliseconds = '50'
        $env:AquaCo__DataDirectory = Join-Path $temporaryData 'aquaco'
        $env:TopUpNet__DataDirectory = Join-Path $temporaryData 'topupnet'
        $env:ElectroCo__FaultMode = if ($mode -eq 'electroco') { 'Unavailable' } else { 'None' }
        $env:AquaCo__FaultMode = if ($mode -eq 'aquaco') { 'Unavailable' } else { 'None' }
        $env:TopUpNet__FaultMode = if ($mode -eq 'topupnet') { 'Unavailable' } else { 'None' }

        for ($index = 0; $index -lt $names.Count; $index++) {
            $name = $names[$index]
            $port = $BasePort + $index
            $env:ASPNETCORE_URLS = "http://127.0.0.1:$port"
            $process = Start-Process -FilePath 'dotnet' -ArgumentList @($assemblies[$name]) `
                -WorkingDirectory $repo -WindowStyle Hidden -PassThru `
                -RedirectStandardOutput (Join-Path $artifacts "$mode-$name-stdout.log") `
                -RedirectStandardError (Join-Path $artifacts "$mode-$name-stderr.log")
            $running += $process
        }

        for ($index = 0; $index -lt $names.Count; $index++) {
            $ready = $false
            for ($attempt = 0; $attempt -lt 50; $attempt++) {
                try {
                    $socket = [Net.Sockets.TcpClient]::new()
                    $socket.Connect('127.0.0.1', $BasePort + $index)
                    $socket.Dispose()
                    $ready = $true
                    break
                }
                catch { Start-Sleep -Milliseconds 100 }
                finally { if ($socket) { $socket.Dispose(); $socket = $null } }
            }
            if (-not $ready) { throw "$($names[$index]) mock did not start for mode $mode." }
        }

        $healthClient = [Net.Http.HttpClient]::new()
        try {
            for ($index = 0; $index -lt $names.Count; $index++) {
                $name = $names[$index]
                $port = $BasePort + $index
                $response = $healthClient.GetAsync("http://127.0.0.1:$port/health").GetAwaiter().GetResult()
                $expectedStatus = if ($mode -eq $name) { 503 } else { 200 }
                if ([int]$response.StatusCode -ne $expectedStatus) {
                    throw "$name health returned $([int]$response.StatusCode) in $mode mode; expected $expectedStatus."
                }
                Write-Host "mock=$name mode=$mode health=$([int]$response.StatusCode)"
                $response.Dispose()
            }
        }
        finally { $healthClient.Dispose() }

        $env:PAYLINK_PROBE_ELECTRO_URL = "http://127.0.0.1:$BasePort/"
        $env:PAYLINK_PROBE_AQUA_URL = "http://127.0.0.1:$($BasePort + 1)/"
        $env:PAYLINK_PROBE_TOPUP_URL = "http://127.0.0.1:$($BasePort + 2)/"
        $env:PAYLINK_PROBE_FAULTED = $mode
        $env:PAYLINK_PROBE_RESULT = Join-Path $artifacts "$mode-metrics.txt"
        Remove-Item -LiteralPath $env:PAYLINK_PROBE_RESULT -Force -ErrorAction SilentlyContinue
        $log = Join-Path $artifacts "$mode.txt"
        Write-Host "Running local Integration inquiry probe: $mode"
        dotnet test (Join-Path $repo 'tests/Modules/PayLink.Integration.Module.Tests/PayLink.Integration.Module.Tests.csproj') `
            --no-build --filter 'FullyQualifiedName~Local_mock_outage_probe' `
            --logger 'console;verbosity=normal' 2>&1 | Tee-Object -FilePath $log
        if ($LASTEXITCODE -ne 0) { throw "Local probe failed in $mode mode; see $log" }
    }
    finally {
        foreach ($process in $running) {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
            Wait-Process -Id $process.Id -ErrorAction SilentlyContinue
        }
        $resolved = [IO.Path]::GetFullPath($temporaryData)
        $expected = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts/nfr3/tmp-data'))
        if ($resolved -eq $expected -and $resolved.StartsWith($repo + [IO.Path]::DirectorySeparatorChar) -and
            (Test-Path -LiteralPath $resolved)) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
