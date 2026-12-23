# LogAnalyzer Platform

Веб-платформа (практическая работа №6), которая объединяет два веб-сервиса:

- **LogAnalyzer API** — собственный API для анализа журнала регистрации 1С (Amvera): https://loganalyzer-vadimvorobyev.mia0.amvera.tech
- **API одногруппника** — принимает итог анализа (адрес задаётся в настройках `Services:PartnerApi`).

## Логика интеграции

`POST /api/platform/analyze` выполняет сценарий из пяти шагов:

1. `POST /api/v1/logs` (LogAnalyzer API) — загрузка и парсинг архива журнала.
2. `GET /api/v1/events` (LogAnalyzer API) — получение событий.
3. `POST /api/v1/reports` (LogAnalyzer API) — формирование отчёта.
4. Платформа отбирает события загруженного архива, считает ошибки, предупреждения и долю ошибок
   и определяет критичность: `OK`, `WARNING`, `HIGH`, `CRITICAL`.
5. `POST {NotifyPath}` (API одногруппника) — передача итога анализа (JSON).

Если API одногруппника недоступен, сценарий завершается частично (`partial: true`), а пользователь видит сообщение об ошибке.
Если недоступен LogAnalyzer API, платформа возвращает 503, если он отклонил данные, возвращает 422.

## Эндпоинты платформы

| Метод | Маршрут | Назначение |
|---|---|---|
| GET | `/api/platform/status` | Проверка доступности обоих API |
| POST | `/api/platform/analyze` | Сценарий интеграции |
| GET | `/api/platform/events?level=&search=` | События LogAnalyzer API через платформу |
| GET | `/api/platform/reports/{id}/file?format=` | Скачивание отчёта |
| POST | `/api/platform/partner/send` | Ручная отправка JSON в API одногруппника |
| GET | `/api/platform/config` | Адреса подключённых сервисов |

Swagger: `/swagger`.

## Структура

```
backend/    ASP.NET Core (.NET 8): Controllers, Services (IntegrationService, ApiCaller), Models
frontend/   статический интерфейс (HTML, CSS, JS) для Netlify, адрес backend задаётся в config.js
Dockerfile, amvera.yml   развёртывание backend на Amvera
netlify.toml             развёртывание интерфейса на Netlify (папка frontend)
```

## Запуск

- Backend локально: открыть `LogAnalyzer.Platform.slnx` в Visual Studio и запустить профиль `http` (http://localhost:5200/swagger).
- Интерфейс локально: открыть `frontend/index.html` в браузере (адрес backend можно указать в верхней панели).
- Amvera: создать приложение (окружение Docker) и загрузить репозиторий. API одногруппника подключается переменными
  `Services__PartnerApi__BaseUrl` и `Services__PartnerApi__NotifyPath`.
- Netlify: Add new site → Deploy manually → перетащить папку `frontend` (или подключить репозиторий: в `netlify.toml` указано `publish = "frontend"`).
  Перед загрузкой в `frontend/config.js` нужно указать адрес платформы на Amvera.
