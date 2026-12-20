# Лабораторная работа. Очереди RabbitMQ

Программа считает слова и символы в тексте. Она состоит из двух сервисов на C# (.NET 10).

1. JobApi принимает текст, создаёт ID и отправляет задачу в очередь `tasks`.
2. JobWorker берёт задачу, ждёт 2,5 секунды и считает слова и символы.
3. JobWorker отправляет событие JobCompleted (ID, результат, время выполнения) в очередь `results`.
4. JobApi читает результат и меняет статус задачи с ACCEPTED на DONE.

В папке Contracts находятся классы сообщений и код подключения к RabbitMQ.

## Запуск

Нужен Docker с Docker Compose. В ДЗ-12 запускаются API, worker, RabbitMQ и PostgreSQL. В папке с docker-compose.yml выполните

```bash
docker compose up --build
```

Дождитесь сообщений `Now listening on` и `Слушаю очередь tasks`. Для остановки используйте `docker compose down`.

## Проверка в Bash или Git Bash

В другом терминале отправьте текст.

```bash
curl -i http://localhost:8080/jobs -H 'Content-Type: application/json' -d '{"text":"Hello world from RabbitMQ"}'
```

Ожидаемый ответ (часть заголовков пропущена)

```http
HTTP/1.1 202 Accepted

{"id":"550e8400-e29b-41d4-a716-446655440000","status":"ACCEPTED"}
```

Код 202 означает, что задача принята. API возвращает ID после записи задачи и сообщения outbox в PostgreSQL. Релей публикует сообщение в RabbitMQ отдельно. Обработка текста в этот момент ещё идёт или задача ждёт в очереди.

Подставьте полученный ID вместо примера и запросите результат.

```bash
id=550e8400-e29b-41d4-a716-446655440000
sleep 3
curl -i "http://localhost:8080/jobs/$id"
```

```http
HTTP/1.1 200 OK

{"id":"550e8400-e29b-41d4-a716-446655440000","status":"DONE","result":{"wordCount":4,"characterCount":25},"completedAt":"2026-12-20T12:00:03+00:00"}
```

В длину текста входят пробелы. Слова разделяются пробелами, табуляцией или переносами строк. Если задач несколько, обработчик выполняет их по одной. При статусе ACCEPTED повторите GET позже. Для неизвестного ID API возвращает 404, для пустого текста — 400.

## Где посмотреть очереди

Откройте [RabbitMQ Management](http://localhost:15672/#/queues). Логин `jobs`, пароль `jobs-demo`. Во вкладке Queues and Streams видны `tasks` (задачи) и `results` (результаты). У обеих очередей счётчики могут быть нулевыми, если сервисы уже забрали сообщения.

Чтобы увидеть задачу в очереди, остановите обработчик командой `docker compose stop worker` и отправьте POST. В строке tasks увеличится Ready. Выполните `docker compose start worker`, чтобы продолжить обработку.

## Что будет при сбое

Worker отправляет ACK после фиксации результата и исходящего события в PostgreSQL. Если B упал до ACK, RabbitMQ повторно выдаст задачу. Запись в processed защищает от повторного эффекта. Релей доставит сохранённое событие, даже если worker перезапустился. API принимает результат один раз по ID сообщения и статусу задачи.

[Автоматический тест сбоя релея и описание схемы](../README.md).

## Как проверить повторную доставку

В Bash при запущенной системе выполните

```bash
ACK_DELAY_MS=30000 docker compose up -d --no-deps --force-recreate worker
docker compose logs -f worker api
```

Отправьте задачу в другом терминале. Когда в логах появится «ACK через 30000 мс», результат уже сохранён, но задача ещё находится в Unacked. В течение этих 30 секунд выполните в другом терминале

```bash
docker compose kill -s SIGKILL worker
docker compose up -d --no-deps --force-recreate worker
docker compose logs -f worker api
```

Ожидается тот же ID с `redelivered=True`. Worker пропустит уже обработанную задачу. Проверьте через GET, что время completedAt осталось прежним.
