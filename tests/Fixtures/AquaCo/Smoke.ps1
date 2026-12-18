param([string]$BaseUrl = 'http://127.0.0.1:18082')

$ErrorActionPreference = 'Stop'
$soapNamespace = 'http://schemas.xmlsoap.org/soap/envelope/'
$aquaNamespace = 'urn:paylink:aquaco:v1'
$reference = 'PL-AQ-HC3-0001'

function Invoke-AquaSoap {
    param([string]$Operation, [string]$Fields)

    $body = "<s:Envelope xmlns:s=`"$soapNamespace`" xmlns:a=`"$aquaNamespace`"><s:Body><a:$Operation>$Fields</a:$Operation></s:Body></s:Envelope>"
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $response = Invoke-WebRequest -Uri "$BaseUrl/soap" -Method Post -ContentType 'text/xml; charset=utf-8' `
        -Headers @{ SOAPAction = "`"urn:paylink:aquaco:v1/$Operation`"" } -Body $body
    $watch.Stop()
    [xml]$document = $response.Content
    $namespaces = [System.Xml.XmlNamespaceManager]::new($document.NameTable)
    $namespaces.AddNamespace('a', $aquaNamespace)
    $reply = $document.SelectSingleNode("//a:${Operation}Response", $namespaces)
    if ($null -eq $reply) { throw "Missing $Operation response" }
    return @{ Reply = $reply; Elapsed = $watch.Elapsed.TotalSeconds }
}

$inquiry = Invoke-AquaSoap 'GetBill' '<a:AccountNo>00004127</a:AccountNo>'
if ($inquiry.Reply.InvoiceNo -ne 'AQ-INV-520' -or $inquiry.Reply.DueAmount -ne '150.00') {
    throw 'AquaCo inquiry did not return the HC3 quoted bill.'
}

$payment = Invoke-AquaSoap 'PayBill' "<a:ClientTxnId>$reference</a:ClientTxnId><a:InvoiceNo>AQ-INV-520</a:InvoiceNo><a:PaymentAmount>150.00</a:PaymentAmount><a:Currency>EGP</a:Currency>"
if ($payment.Reply.ResultCode -ne 'AQ-102' -or $payment.Reply.AttemptedAmount -ne '150.00' -or
    $payment.Reply.CurrentDueAmount -ne '125.00') {
    throw 'AquaCo did not fence the above-bill attempt with AQ-102.'
}

$status = Invoke-AquaSoap 'GetPaymentStatus' "<a:ClientTxnId>$reference</a:ClientTxnId>"
if ($status.Reply.ResultCode -ne 'AQ-102' -or $status.Reply.ClientTxnId -ne $reference) {
    throw 'Status did not retain the original reference and final refusal.'
}

$changedFields = "<a:ClientTxnId>$reference</a:ClientTxnId><a:InvoiceNo>AQ-INV-520</a:InvoiceNo><a:PaymentAmount>125.00</a:PaymentAmount><a:Currency>EGP</a:Currency>"
$changedBody = "<s:Envelope xmlns:s=`"$soapNamespace`" xmlns:a=`"$aquaNamespace`"><s:Body><a:PayBill>$changedFields</a:PayBill></s:Body></s:Envelope>"
$changed = Invoke-WebRequest -Uri "$BaseUrl/soap" -Method Post -ContentType 'text/xml; charset=utf-8' `
    -Headers @{ SOAPAction = '"urn:paylink:aquaco:v1/PayBill"' } -Body $changedBody -SkipHttpErrorCheck
if ([int]$changed.StatusCode -ne 409) {
    throw 'The same reference accepted a changed payment after final refusal.'
}

"PASS: inquiry=$([math]::Round($inquiry.Elapsed, 2))s, payment=$([math]::Round($payment.Elapsed, 2))s, status=$([math]::Round($status.Elapsed, 2))s; AQ-102 persists and changed request is fenced for $reference"
