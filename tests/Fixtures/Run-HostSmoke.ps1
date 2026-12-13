param([int]$Port = 58431)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$artifacts = Join-Path $repo 'artifacts/baseline'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$originalUrls = $env:ASPNETCORE_URLS
$originalEnvironment = $env:ASPNETCORE_ENVIRONMENT
$originalConnection = $env:ConnectionStrings__DefaultConnection
$originalEventLog = $env:Logging__EventLog__LogLevel__Default
$env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ConnectionStrings__DefaultConnection = $null
$env:Logging__EventLog__LogLevel__Default = 'None'
$process = Start-Process -FilePath 'dotnet' `
    -ArgumentList @('src/PayLink.Api/bin/Debug/net10.0/PayLink.Api.dll') `
    -WorkingDirectory $repo -WindowStyle Hidden -PassThru `
    -RedirectStandardOutput (Join-Path $artifacts 'api-stdout.log') `
    -RedirectStandardError (Join-Path $artifacts 'api-stderr.log')
try {
    $ready = $false
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        if ($process.HasExited) { throw "API exited; see $artifacts." }
        try {
            $socket = [Net.Sockets.TcpClient]::new()
            $socket.Connect('127.0.0.1', $Port)
            $ready = $true
            break
        }
        catch { Start-Sleep -Milliseconds 100 }
        finally { if ($socket) { $socket.Dispose(); $socket = $null } }
    }
    if (-not $ready) { throw "API did not start; see $artifacts." }

    $client = [Net.Http.HttpClient]::new()
    try {
        $baseUrl = "http://127.0.0.1:$Port"
        $health = $client.GetAsync("$baseUrl/health").GetAwaiter().GetResult()
        $live = $client.GetAsync("$baseUrl/health/live").GetAwaiter().GetResult()
        $readiness = $client.GetAsync("$baseUrl/health/ready").GetAwaiter().GetResult()
        $openapi = $client.GetAsync("$baseUrl/openapi/v1.json").GetAwaiter().GetResult()
        if ($health.StatusCode -ne [Net.HttpStatusCode]::OK -or
            $live.StatusCode -ne [Net.HttpStatusCode]::OK -or
            $readiness.StatusCode -ne [Net.HttpStatusCode]::ServiceUnavailable -or
            $openapi.StatusCode -ne [Net.HttpStatusCode]::OK) {
            throw 'API health or OpenAPI response differed from the no-PostgreSQL baseline.'
        }
        $document = $openapi.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
        $paths = @($document.paths.PSObject.Properties.Name)
        if ($paths -notcontains '/api/v1/billers' -or
            $paths -notcontains '/api/v1/callbacks/topupnet') {
            throw 'Catalog or Integration callback route is missing from OpenAPI.'
        }
        Write-Output "health=$([int]$health.StatusCode) live=$([int]$live.StatusCode) ready=$([int]$readiness.StatusCode) openapi=$([int]$openapi.StatusCode) paths=$($paths.Count)"
        Write-Output "routes=$($paths -join ',')"
        $health.Dispose(); $live.Dispose(); $readiness.Dispose(); $openapi.Dispose()
    }
    finally { $client.Dispose() }
}
finally {
    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    Wait-Process -Id $process.Id -ErrorAction SilentlyContinue
    $env:ASPNETCORE_URLS = $originalUrls
    $env:ASPNETCORE_ENVIRONMENT = $originalEnvironment
    $env:ConnectionStrings__DefaultConnection = $originalConnection
    $env:Logging__EventLog__LogLevel__Default = $originalEventLog
}
