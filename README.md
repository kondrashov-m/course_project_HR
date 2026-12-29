<h1 align="center">HR System</h1>
<p align="center">Согласование отпусков · курсовой проект по Backend-разработке<br>Московский Политех · 2026</p>
<p align="center">
  <a href="#запуск">Запуск</a> ·
  <a href="#сервисы">Сервисы</a> ·
  <a href="#демонстрация">Демонстрация</a> ·
  <a href="#консольная-версия">Консольная версия</a>
</p>

---

HR System проводит заявку на отпуск от сотрудника до решения руководителя. Сотрудник видит остаток дней и получает уведомление. Администратор ведёт учётные записи и просматривает заявки. Руководители и администраторы управляют справочником отделов.

![Архитектура HR System](docs/hr-architecture.png)

## Запуск

Нужен Docker Desktop с Docker Compose. В Windows из PowerShell:

```powershell
git clone https://github.com/kondrashov-m/course_project_HR.git
cd course_project_HR/backend
.\start.ps1
```

Откройте [HR System](http://localhost:5301/). Учебные логины — `employee`, `manager` и `hr`. Стартовый пароль берётся из `HR_DEMO_PASSWORD` в локальном `.env`. Скрипт создаёт этот файл при первом запуске.

Порядок запуска на других платформах, переменные окружения и остановка стенда описаны в [инструкции бэкенда](backend/README.md).

## Сервисы

| Сервис | Ответственность | OpenAPI |
| --- | --- | --- |
| Identity | Аутентификация, роли, управление учётными записями | [JSON](backend/docs/openapi/identity.json) |
| Employees | Профили, отделы, связь сотрудника с руководителем | [JSON](backend/docs/openapi/employees.json) |
| Leave | Подача, согласование, отмена и учёт остатка дней | [JSON](backend/docs/openapi/leave.json) |
| Notifications | Приём событий и выдача уведомлений | [JSON](backend/docs/openapi/notifications.json) |

Стек: C#, ASP.NET Core на .NET 10, EF Core, PostgreSQL, RabbitMQ, OpenTelemetry, Prometheus, Loki, Tempo и Grafana. Сборка и запуск описаны в [compose.yaml](backend/compose.yaml).

## Демонстрация

1. Под `employee` отправьте заявку на свободную дату.
2. Под `manager` согласуйте заявку. Под `employee` проверьте статус, остаток и уведомление.
3. Под `hr` откройте журнал заявок и справочник сотрудников.
4. Для проверки через API запустите `python verify.py` из папки `backend`. Swagger каждого сервиса доступен по адресу из [инструкции](backend/README.md#запуск-с-postgresql-и-rabbitmq).

## Консольная версия

Исходный курсовой проект по ООП на .NET 8 сохранился в корне репозитория. Его можно запустить командой `dotnet run --project HRSystem.csproj` из корня. Исходники версии по Backend-разработке находятся в [backend/](backend/).

[Михаил Кондрашов](https://kondrashov-m.ru/)
