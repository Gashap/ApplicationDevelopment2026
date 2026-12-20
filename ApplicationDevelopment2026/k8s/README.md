# Kubernetes для ДЗ-12

Исходный [Compose ДЗ-10](compose-10.yml) взят из коммита `5f7bd38`. Команды выполняются из папки ApplicationDevelopment2026 с Dockerfile в подпапках. Конвертация выполнена Kompose 1.39.0.

```bash
kompose -f k8s/compose-10.yml convert -o k8s/raw/
```

В [raw](raw/) сохранены шесть файлов Kompose. В аннотациях локальный путь к exe заменён на `kompose`. Для запуска используется [Kustomize](kustomization.yaml). Применять raw отдельно не нужно.

| Что | После конвертации | Ручные изменения |
|---|---|---|
| API и worker | Два Pod с именами образов api и worker | Deployment с одной репликой и тегами hw12. Worker не принимает подключения, Service ему не нужен |
| Порты | API 8080, интерфейс RabbitMQ 15672 | В Service RabbitMQ добавлен AMQP 5672 для связи с A и B |
| Хранение | Deployment RabbitMQ, переменные, том broker | PVC увеличен до 1 GiB. Добавлены PostgreSQL, Service 5432 и отдельный PVC |
| Пробы | Healthcheck RabbitMQ стал livenessProbe | Добавлены readinessProbe TCP для API и RabbitMQ, pg_isready для БД. Worker при выходе перезапускается Kubernetes |
| depends_on | Порядок запуска не перенёсся | initContainers ждут TCP-порты БД и брокера. При ошибке подключения контейнер перезапускается |
| Вход извне | ClusterIP внутри кластера | Для локальной проверки используются два port-forward |

## Запуск

Нужны активный контекст kubectl, стандартный StorageClass и доступные узлам образы. Для локального кластера с общим хранилищем образов Docker выполните

```bash
docker build -t jobs-api:hw12 -f JobApi/Dockerfile .
docker build -t jobs-worker:hw12 -f JobWorker/Dockerfile .
kubectl kustomize k8s
kubectl apply -k k8s
kubectl get pods,svc,pvc
```

Если кластер не видит локальные образы, загрузите их на узлы (например, `kind load docker-image jobs-api:hw12 jobs-worker:hw12` для kind). Пароли в файлах предназначены для учебного окружения.

После готовности Pod в двух терминалах выполните

```bash
kubectl port-forward svc/api 18080:8080
kubectl port-forward svc/rabbitmq 25672:15672
```

Проверка по [инструкции](../README.md) с портом 18080 для API и 25672 для UI. Используйте отдельное пространство имён, если в кластере уже есть сервисы с такими именами.
