# Запуск в отдельном Compose-проекте. Рабочие контейнеры не затрагиваются.
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
$oldPort = $env:API_PORT
$oldUi = $env:UI_PORT
$oldCrash = $env:CRASH_AFTER_PUBLISH
$project = 'hw12test' + [guid]::NewGuid().ToString('N').Substring(0,8)

function Invoke-TestCompose {
    docker compose -p $project @args
    if ($LASTEXITCODE -ne 0) { throw "Ошибка Docker Compose: $args" }
}

try {
    $env:API_PORT = '18080'
    $env:UI_PORT = '25672'
    $env:CRASH_AFTER_PUBLISH = '1'
    Invoke-TestCompose up -d --build --wait --wait-timeout 120
    $url = 'http://127.0.0.1:18080/jobs'
    $ready = $false
    for ($i=0; $i -lt 30; $i++) {
        try {
            Invoke-WebRequest -UseBasicParsing "$url/00000000-0000-0000-0000-000000000000" -TimeoutSec 2 | Out-Null
        } catch {
            if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) {
                $ready = $true
                break
            }
        }
        Start-Sleep 1
    }
    if (!$ready) { throw 'API не запустился' }
    $response = Invoke-WebRequest -UseBasicParsing $url -Method Post -ContentType 'application/json' -Body '{"text":"Hello world from RabbitMQ"}'
    $job = $response.Content | ConvertFrom-Json
    if ($response.StatusCode -ne 202 -or $job.status -ne 'ACCEPTED') { throw 'Ошибка POST' }

    for ($i=0; $i -lt 50; $i++) {
        Start-Sleep 1
        $logs = (Invoke-TestCompose logs --no-color api worker) -join "`n"
        if ($logs -match 'Crash before mark ([a-f0-9-]{36})') {
            $id = $Matches[1]
            if ($logs -match "Ignored $id") { break }
        }
    }
    if (!$id -or ([regex]::Matches($logs,"Published JobCompleted $id")).Count -lt 2 -or
        ([regex]::Matches($logs,"Applied $id")).Count -ne 1 -or $logs -notmatch "Ignored $id") {
        throw 'Ожидались две отправки, одно применение и пропуск дубля'
    }
    $sql = "SELECT (SELECT count(*) FROM worker.analyses), (SELECT count(*) FROM worker.outbox WHERE id='$id' AND published_at IS NOT NULL), (SELECT count(*) FROM api.processed WHERE message_id='$id'), (SELECT count(*) FROM api.jobs WHERE status='DONE')"
    $counts = Invoke-TestCompose exec -T postgres psql -U jobs -d jobs -Atc $sql
    if ($counts -ne '1|1|1|1') { throw "Неверные счётчики БД: $counts" }
    $result = Invoke-RestMethod "$url/$($job.id)"
    if ($result.status -ne 'DONE' -or $result.result.wordCount -ne 4 -or $result.result.characterCount -ne 25) {
        throw 'Неверный результат GET'
    }
    $logs -split "`n" | Where-Object { $_ -match $id }
    Write-Output "PASS: $counts, DONE, 4 words, 25 characters"
} catch {
    Invoke-TestCompose logs --tail 20 api worker
    throw
} finally {
    $env:API_PORT = $oldPort
    $env:UI_PORT = $oldUi
    $env:CRASH_AFTER_PUBLISH = $oldCrash
    docker compose -p $project down -v --rmi local
    Pop-Location
}
