<table>
<tr><td align="center">
<img src="backend/docs/art/banner.svg" width="100%" alt="HR System 2.0 — согласование отпусков"><br><br>
<b>Курсовой проект по дисциплине «Backend-разработка»</b><br>
Московский Политех · группа 241-331 · Михаил Кондрашов · 2026<br><br>
<a href="#start"><img src="backend/docs/art/run.svg" alt="Запуск" width="27%"></a>&nbsp; <a href="#demo"><img src="backend/docs/art/demo.svg" alt="Проверка" width="27%"></a>&nbsp; <a href="#services"><img src="backend/docs/art/api.svg" alt="Сервисы" width="27%"></a>
</td></tr>
</table>

# HR System

Сотрудник выбирает даты отпуска, руководитель принимает решение, а система пересчитывает остаток дней и отправляет уведомление. Администратор ведёт справочники и видит историю заявок.

В 2025 году я написал первую версию HR System на C# для курсового проекта по объектно-ориентированному программированию. В пятом семестре я перенёс согласование отпусков из консольной программы в веб-приложение с четырьмя микросервисами.

<a id="start"></a>

## Запуск в Docker

Запустите Docker Desktop в режиме Linux-контейнеров. При первой сборке нужен интернет для загрузки образов и пакетов. Ставить .NET и PostgreSQL отдельно не требуется.

**Windows. Скачайте проект и перейдите в папку backend.** Откройте PowerShell в папке, где лежат [compose.yaml](backend/compose.yaml) и [start.ps1](backend/start.ps1).

```powershell
.\start.ps1
```

Скрипт создаст локальный файл `.env`, соберёт контейнеры и проверит четыре адреса `/health`. Когда появится строка `Application`, откройте **[HR System на localhost:5301](http://localhost:5301/)**.

**Пароль для первого входа** скрипт генерирует при первом запуске. Он общий для трёх учебных записей. Чтобы посмотреть его, выполните в той же папке команду и скопируйте значение после знака равенства.

```powershell
Select-String -Path .env -Pattern '^HR_DEMO_PASSWORD='
```

| Логин | Роль | Что проверить |
| --- | --- | --- |
| `employee` | Сотрудник | Подача и отмена заявки, остаток дней, уведомления |
| `manager` | Руководитель | Согласование и отклонение заявок подчинённых, отделы |
| `hr` | Администратор | Учётные записи, роли, блокировка, отделы и журнал заявок |

<details>
<summary><b>Ручной запуск через Docker Compose в Linux, macOS или Windows</b></summary>

Скопируйте [.env.example](backend/.env.example) в файл `.env` рядом с `compose.yaml`. Задайте три разных значения для `HR_DB_PASSWORD`, `HR_BROKER_PASSWORD` и `HR_DEMO_PASSWORD`. Используйте для каждого не менее 16 латинских букв и цифр. Выполните команды из этой папки.

```sh
docker compose up -d --build
docker compose ps
```

При первом запуске PostgreSQL создаёт базы по [SQL-скрипту](backend/infra/postgres/databases.sql), а приложения подготавливают таблицы. После создания учётных записей смена переменной в `.env` не меняет сохранённые пароли.

</details>

<a id="demo"></a>

## Проверка от подачи до отмены

1. Войдите как `employee`. Запомните остаток дней. Выберите свободный день в будущем, укажите его в обоих полях и нажмите «Отправить». Заявка появится со статусом «На согласовании». Остаток пока прежний.
2. В отдельном приватном окне войдите как `manager`. Откройте «Заявки», найдите выбранную дату и нажмите «Согласовать».
3. В кабинете сотрудника нажмите «Обновить». Проверьте имя руководителя и время решения. Остаток уменьшится на один день. Через несколько секунд обновите список уведомлений.
4. Отмените согласованный отпуск до его начала. День вернётся на баланс, а решение останется в истории.
5. Выйдите из кабинета руководителя и войдите как `hr`. Откройте «Заявки». Администратору доступен журнал. Право принимать решение есть только у назначенного руководителя.

### Интерфейс

Нажмите на снимок, чтобы рассмотреть его в полном размере. На снимках показан стенд с историей проверок. На новой базе у сотрудника 28 дней.

<table>
<tr>
<td width="50%" valign="top"><a href="backend/docs/art/02-employee.png"><img width="100%" src="backend/docs/art/02-employee.png" alt="Кабинет сотрудника"></a><br><b>Сотрудник</b><br>Остаток, выбор дат и история отпусков.</td>
<td width="50%" valign="top"><a href="backend/docs/art/03-manager.png"><img width="100%" src="backend/docs/art/03-manager.png" alt="Журнал руководителя"></a><br><b>Руководитель</b><br>Статусы заявок и время согласования.</td>
</tr>
<tr>
<td width="50%" valign="top"><a href="backend/docs/art/04-people.png"><img width="100%" src="backend/docs/art/04-people.png" alt="Справочник сотрудников"></a><br><b>Администратор</b><br>Поиск по сотрудникам, роли и состояние доступа.</td>
<td width="50%" valign="top"><a href="backend/docs/art/department.png"><img width="100%" src="backend/docs/art/department.png" alt="Добавление отдела"></a><br><b>Отделы</b><br>Руководитель или администратор создаёт отдел. Сотрудник выбирает его из списка.</td>
</tr>
</table>

[Вход](backend/docs/art/01-login.png) · [Создание учётной записи](backend/docs/art/account.png) · [Мобильное меню](backend/docs/art/07-mobile.png)

<a id="services"></a>

## Как устроена система

Все четыре сервиса работают на C# и ASP.NET Core (.NET 10). Каждый использует Entity Framework Core и собственную базу в одном экземпляре PostgreSQL. Ссылки Swagger открываются после запуска, спецификации JSON входят в комплект.

| Сервис и исходники | Задача | Документация |
| --- | --- | --- |
| [Identity](backend/Identity/Program.cs) | Вход, проверка сеанса, роли и выдача интерфейса | [Swagger](http://localhost:5301/swagger) · [JSON](backend/docs/openapi/identity.json) |
| [Employees](backend/Employees/Program.cs) | Карточки сотрудников, отделы и назначение руководителя | [Swagger](http://localhost:5302/swagger) · [JSON](backend/docs/openapi/employees.json) |
| [Leave](backend/Leave/Program.cs) | Проверка пересечений, принятие решения, списание и возврат дней | [Swagger](http://localhost:5303/swagger) · [JSON](backend/docs/openapi/leave.json) |
| [Notifications](backend/Notifications/DecisionConsumer.cs) | Чтение событий из RabbitMQ и запись уведомлений | [Swagger](http://localhost:5304/swagger) · [JSON](backend/docs/openapi/notifications.json) |

![Архитектура HR System](backend/docs/art/architecture.png)

При подаче заявки Leave запрашивает у Employees идентификатор руководителя. При согласовании Leave сохраняет решение, остаток дней и событие в одной транзакции. [Фоновый обработчик](backend/Leave/Outbox.cs) отправляет событие в RabbitMQ. Notifications записывает уведомление и подтверждает доставку. Если событие придёт повторно, его идентификатор защитит от дубликата.

[Диаграмма согласования](backend/docs/art/decision.png) · [Исходник PlantUML](backend/docs/art/decision.puml) · [Dockerfile](backend/Dockerfile) · [Настройки мониторинга](backend/infra/)

## Проверка API и остановка

После запуска выполните `python verify.py` из папки с [проверочным скриптом](backend/verify.py). Нужен Python 3.10 или новее. Скрипт проверяет вход, ограничения ролей, ошибки дат, пересечение заявок и доставку уведомлений. Он создаёт две заявки, отклоняет одну и согласует вторую. Остаток уменьшается на один день.

В [Grafana](http://localhost:3000/d/hr-leave) можно посмотреть HTTP-запросы и время ответа. [Подробная инструкция](backend/GUIDE.md) включает проверку через Swagger и работу со справочниками.

| Команда | Назначение |
| --- | --- |
| `docker compose ps` | Проверить состояние контейнеров |
| `docker compose logs --tail 50 identity leave` | Посмотреть последние сообщения сервисов входа и отпусков |
| `docker compose stop` | Остановить стенд с сохранением данных |
| `docker compose start` | Снова запустить остановленные контейнеры |

Если Docker сообщает, что порт занят, проверьте порты 5301–5304, 3000, 4317, 4318 и 15682. При повторном запуске используйте прежний файл `.env`.

---

[Михаил Кондрашов](https://kondrashov-m.ru/) · [Репозиторий HR System](https://github.com/kondrashov-m/course_project_HR)

## Консольная версия 2025 года

Исходный проект по ООП остался в корне репозитория. Для его запуска нужен .NET 8 и команда `dotnet run --project HRSystem.csproj`. Версия по Backend-разработке находится в [backend/](backend/).
