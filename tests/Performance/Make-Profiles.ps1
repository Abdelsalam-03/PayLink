param(
    [Parameter(Mandatory = $true)][string]$Template,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [int]$ArrivalRate = 140,
    [int]$CallbackDelaySeconds = 120
)

$ErrorActionPreference = 'Stop'
if ($ArrivalRate -lt 100 -or $CallbackDelaySeconds -lt 0) {
    throw 'ArrivalRate must be at least 100 and callback delay must be nonnegative.'
}
$source = Get-Content -LiteralPath $Template -Raw | ConvertFrom-Json
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$source.billers.topupnet.expectedCallbackDelaySeconds = $CallbackDelaySeconds
$source.arrivalRate = $ArrivalRate
$mixedWarmup = [Math]::Max(180, $CallbackDelaySeconds + 30)
$mixedDrain = [Math]::Max(300, $CallbackDelaySeconds + 180)

function Write-Profile([string]$name, [object]$weights, [int]$warmup, [int]$drain, [object]$fault) {
    $profile = $source | ConvertTo-Json -Depth 64 | ConvertFrom-Json
    $profile.name = $name
    $profile.weights = $weights
    $profile.warmupSeconds = $warmup
    $profile.drainSeconds = $drain
    $profile.faultedBiller = $fault
    $path = Join-Path $OutputDirectory "$name.json"
    $profile | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath $path -Encoding utf8
    Write-Output $path
}

Write-Profile 'live' ([pscustomobject]@{ electroco = 70; aquaco = 30 }) 30 300 $null
$mixed = [pscustomobject]@{ electroco = 50; aquaco = 25; topupnet = 25 }
Write-Profile 'mixed' $mixed $mixedWarmup $mixedDrain $null
Write-Profile 'isolation-healthy' $mixed $mixedWarmup $mixedDrain $null
foreach ($fault in @('electroco', 'aquaco', 'topupnet')) {
    Write-Profile "isolation-$fault" $mixed $mixedWarmup $mixedDrain $fault
}
