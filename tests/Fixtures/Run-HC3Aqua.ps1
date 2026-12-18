param([int]$Port = 58471)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$artifacts = Join-Path $repo 'artifacts/hc3'
$dataDirectory = Join-Path $artifacts ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$originalUrl = $env:ASPNETCORE_URLS
$originalScenario = $env:AquaCo__Scenario
$originalDelay = $env:AquaCo__DelayMilliseconds
$originalData = $env:AquaCo__DataDirectory
$env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
$env:AquaCo__Scenario = 'AboveBill'
$env:AquaCo__DelayMilliseconds = '0'
$env:AquaCo__DataDirectory = $dataDirectory
$process = Start-Process -FilePath 'dotnet' `
    -ArgumentList @('mocks/AquaCo/bin/Debug/net10.0/PayLink.Mock.AquaCo.dll') `
    -WorkingDirectory $repo -WindowStyle Hidden -PassThru `
    -RedirectStandardOutput (Join-Path $artifacts 'aquaco-stdout.log') `
    -RedirectStandardError (Join-Path $artifacts 'aquaco-stderr.log')
try {
    $ready = $false
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        if ($process.HasExited) { throw "AquaCo exited; see $artifacts." }
        try {
            $socket = [Net.Sockets.TcpClient]::new()
            $socket.Connect('127.0.0.1', $Port)
            $ready = $true
            break
        }
        catch { Start-Sleep -Milliseconds 100 }
        finally { if ($socket) { $socket.Dispose(); $socket = $null } }
    }
    if (-not $ready) { throw 'AquaCo did not start.' }

    $client = [Net.Http.HttpClient]::new()
    try {
        $url = "http://127.0.0.1:$Port/soap"
        foreach ($case in @(
            @{ Operation='GetBill'; Fields='<a:AccountNo>00004127</a:AccountNo>'; Expected='AQ-INV-520' },
            @{ Operation='PayBill'; Fields='<a:ClientTxnId>PL-AQ-HC3-0001</a:ClientTxnId><a:InvoiceNo>AQ-INV-520</a:InvoiceNo><a:PaymentAmount>150.00</a:PaymentAmount><a:Currency>EGP</a:Currency>'; Expected='AQ-102' },
            @{ Operation='GetPaymentStatus'; Fields='<a:ClientTxnId>PL-AQ-HC3-0001</a:ClientTxnId>'; Expected='AQ-102' }
        )) {
            $body = '<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:a="urn:paylink:aquaco:v1"><s:Body><a:' + $case.Operation + '>' + $case.Fields + '</a:' + $case.Operation + '></s:Body></s:Envelope>'
            $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, $url)
            $request.Content = [Net.Http.StringContent]::new($body, [Text.Encoding]::UTF8, 'text/xml')
            $request.Headers.TryAddWithoutValidation('SOAPAction', '"urn:paylink:aquaco:v1/' + $case.Operation + '"') | Out-Null
            $response = $client.Send($request)
            $xml = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if ([int]$response.StatusCode -ne 200 -or -not $xml.Contains($case.Expected)) {
                throw "$($case.Operation) returned $([int]$response.StatusCode) without $($case.Expected): $xml"
            }
            Write-Output "operation=$($case.Operation) status=200 marker=$($case.Expected)"
            $response.Dispose(); $request.Dispose()
        }
    }
    finally { $client.Dispose() }
}
finally {
    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    Wait-Process -Id $process.Id -ErrorAction SilentlyContinue
    $env:ASPNETCORE_URLS = $originalUrl
    $env:AquaCo__Scenario = $originalScenario
    $env:AquaCo__DelayMilliseconds = $originalDelay
    $env:AquaCo__DataDirectory = $originalData
    $resolved = [IO.Path]::GetFullPath($dataDirectory)
    $expectedParent = [IO.Path]::GetFullPath($artifacts) + [IO.Path]::DirectorySeparatorChar
    if ($resolved.StartsWith($expectedParent) -and (Test-Path -LiteralPath $resolved)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
