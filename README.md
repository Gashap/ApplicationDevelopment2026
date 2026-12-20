# ДЗ-12. Анализ текста через RabbitMQ

JobApi (A) принимает текст и отвечает `202 Accepted`. JobWorker (B) считает слова и символы. Через ~3 секунды результат доступен по `GET /jobs/{id}`.

Запуск из корня репозитория

```bash
docker compose -f ApplicationDevelopment2026/docker-compose.yml up --build
```

[Примеры curl](ApplicationDevelopment2026/README.md) · [Очереди RabbitMQ](http://localhost:15672/#/queues) — `jobs` / `jobs-demo`. Архив Jobs.zip относится к ДЗ-10.

## Сага, outbox, идемпотентность

### Сага (проект)

Оркестратор A хранит статус задачи и координирует два сервиса. Если лимит исчерпан, A отменяет шаг 1, при ошибке B — шаги 2 → 1. При отзыве результата компенсации идут в обратном порядке без двойного возврата лимита.

| Шаг | Локальная транзакция | Событие-факт | Компенсация | Состояние |
|---|---|---|---|---|
| 1. A принимает текст | Создать задачу | JobAccepted | Удалить текст, отметить CANCELED | ACCEPTED |
| 2. A резервирует анализ | Уменьшить лимит на 1, создать резерв | QuotaReserved | Вернуть активный резерв | RESERVED |
| 3. B считает слова и символы | Сохранить результат | JobCompleted | Удалить результат, отметить отмену | CALCULATED у B |
| 4. A выдаёт ответ | Списать резерв, записать ответ | JobFinished | Скрыть ответ, вернуть списание | DONE |

Каждый блок с `+ outbox` — одна локальная транзакция.

```mermaid
flowchart TD
    A["A · задача + outbox JobAccepted"] --> Q{Есть лимит?}
    Q -->|Нет| C[A · CANCELED]
    Q -->|Да| R["A · резерв + outbox QuotaReserved и AnalyzeText"]
    R -->|Релей A → tasks| B[B · анализ]
    B -->|Успех| S["B · результат + outbox JobCompleted"]
    B -->|Ошибка| F["B · ошибка + outbox JobFailed"]
    S -->|Релей B → results| D["A · списание и DONE + outbox JobFinished"]
    F -->|Релей B → results| U[A · вернуть активный резерв]
    D -->|Отзыв| X[A · скрыть ответ и вернуть списание]
    X -->|DiscardResult через tasks| Y[B · удалить результат]
    Y -->|ResultDiscarded через results| U
    U --> C
```

### Transactional outbox

В [ДЗ-10](https://github.com/Gashap/ApplicationDevelopment2026/tree/5f7bd38202ed26b7702e3754138858e5bf63e820/ApplicationDevelopment2026) A сохранял задачу перед отправкой в `tasks`, B — результат перед отправкой в `results`. Сбой между операциями мог прервать доставку.

Теперь A записывает задачу и JobTask, B — результат и JobCompleted. Каждый сервис сохраняет данные и строку outbox **в одной транзакции PostgreSQL**.

Поля outbox — `id` (UUID сообщения), `event_type` (тип), `payload` (JSON), `created_at` и `published_at` (время создания и публикации).

[Релей](ApplicationDevelopment2026/Contracts/Relay.cs) выбирает старейшую запись с `published_at IS NULL`, отправляет её в RabbitMQ и после подтверждения заполняет `published_at`. Сбой до отметки приводит к повторной отправке с тем же ID (**at-least-once**).

### Идемпотентность

Оба сервиса записывают ключ `(consumer, message_id)` в `processed` через `INSERT ... ON CONFLICT DO NOTHING`. При конфликте пропускают обработку. ACK следует после фиксации транзакции.

- **A** применяет JobCompleted только к ACCEPTED. Дубль не меняет DONE, результат и время. В проекте саги повтор JobFailed не возвращает лимит дважды.
- **B** публикует события в `results` и сам их не читает. Повтор JobTask с тем же ID сообщения пропускает. Уникальный `job_id` защищает от второй записи результата.

## Проверка

Из корня репозитория в PowerShell 7 с .NET 10 SDK и Docker

```powershell
dotnet test ApplicationDevelopment2026/JobApi.Tests
./ApplicationDevelopment2026/test-outbox.ps1
```

Первый тест проверяет две доставки и один переход в DONE. Второй останавливает B между публикацией и отметкой. После рестарта ожидаются два `Published`, один `Applied` и один `Ignored`.

[Kompose и правки Kubernetes](ApplicationDevelopment2026/k8s/README.md) · Kubeconform проверил 9 из 9 ресурсов. Запуск в кластере не проверялся.

## Использование ИИ

Codex подготовил схему и README, реализовал outbox и обработчики, запустил тесты и доработал манифесты после Kompose.

**Промпты в сокращении**

> Спроектируй сагу ДЗ-10 с компенсациями и схемой Mermaid. Найди двойную запись. Реализуй идемпотентный обработчик, outbox и тест сбоя релея. Преобразуй Compose через Kompose.
