$ErrorActionPreference = 'Stop'
$url = 'http://localhost:8080/jobs'
$timer = [Diagnostics.Stopwatch]::StartNew()
$response = Invoke-WebRequest -UseBasicParsing -Uri $url -Method Post -ContentType 'application/json' -Body '{"text":"Hello world from RabbitMQ"}'
$timer.Stop()
$job = $response.Content | ConvertFrom-Json
if ($response.StatusCode -ne 202 -or $job.status -ne 'ACCEPTED' -or !$job.id) {
    throw "Invalid POST response: $($response.Content)"
}
Write-Output "202 in $($timer.ElapsedMilliseconds) ms, job $($job.id)"
Start-Sleep -Seconds 3
$done = Invoke-RestMethod "$url/$($job.id)"
if ($done.id -ne $job.id -or $done.status -ne 'DONE' -or !$done.completedAt -or
    $done.result.wordCount -ne 4 -or $done.result.characterCount -ne 25) {
    throw "Unexpected result: $($done | ConvertTo-Json)"
}
$done | ConvertTo-Json
