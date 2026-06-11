# Software Development Plan — Ledger

> **Рабочее имя проекта:** `Ledger` (легко переименовать — это namespace-корень и имя солюшена).
> **Автор:** Matusevych Tymur
> **Статус документа:** v1.2 — дизайн зафиксирован после двух раундов ревью. **Реализация завершена: все фазы M0–M7 закрыты** (см. [§17](#17-статус-и-прогресс)).
> **Назначение файла:** единый источник правды. Открой в любой момент → раздел [§17 Статус и прогресс](#17-статус-и-прогресс) показывает, где ты находишься и чего не хватает.
>
> **Changelog:**
> - v1.4 — 2-й раунд код-ревью: frontend-тесты переписаны (smoke с `provideHttpClientTesting`); `Money` арифметика `checked` (+overflow-тесты); DB CHECK на enum-колонки (`type`/`status`); load-тест уточнён (DB-contention, не full pipeline); balanced-тест чинит проверку sum=0 на Posted-транзакции; simulator smoke требует Posted > AccountCount; пагинация (`limit`/`offset`) у списков; outbox lease-owner (`locked_by` token, finalize по владельцу); `TransferConsumer` reconnect-loop + service-token + auto-recovery off; API отдаёт enum строкой (`JsonStringEnumConverter`), фронт на string-типах; E2E расширен (replay/409, insufficient→Failed, invalid→400, 404) + factory чинит config-override через env-vars; фронт idempotency-key на intent; чистка scaffold/AI-slop. 65 тестов.
> - v1.3 — код-ревью после M7: API-ключ вынесен в env (`LEDGER_API_KEY`, fail-closed; nginx-template + `proxy.conf.js`, `.env.example`); EF owned-type warning по `Money` (отдельный VO для credit-entry); DB-инвариант «entries только у Posted» (deferred constraint trigger, миграция `AddEntriesPostedConstraint`) + фильтр истории по Posted; healthcheck API (`/health` через curl) + `web depends_on api: service_healthy`; root `.gitignore`; outbox lease по DB-времени (`now() + interval`); симулятор ждёт Posted по funding; UI: фильтр валюты в форме перевода, скрытие Fund для Treasury (`GET /accounts/{id}`). 58 тестов.
> - v1.2 — уточнения 2-го ревью: gate в `PostTransfer` (статус выставляется ТОЛЬКО после проверки средств, не до); `/transfers` — только User→User, Treasury лишь через `/admin/fund`; канонический `request_hash` (operation+разделители+UPPER currency+invariant culture); точный алгоритм outbox (SKIP LOCKED для захвата + lease для краш-восстановления, явный предикат `locked_until`); зафиксировано предусловие .NET 10 SDK (локально нет).
> - v1.1 — закрыты 9 находок 1-го ревью: модель эмиссии денег (Treasury + `FundAccount`); развод Pending-intent и Posted-entries; balance только по Posted; DB-констрейнты (`amount <> 0`, append-only, валюта); атомарный inbox + conditional update; усиленный outbox (`attempt_count`/`next_attempt_at`/`locked_until` + SKIP LOCKED); idempotency с `request_hash` и 409-конфликтом; .NET 10 LTS вместо .NET 8; закрытые admin/mutating эндпоинты.
> - v1.0 — первая версия дизайна.

---

## Оглавление

1. [Идея и цель](#1-идея-и-цель)
2. [Цели и НЕ-цели (scope)](#2-цели-и-не-цели-scope)
3. [Глоссарий домена](#3-глоссарий-домена)
4. [Технологический стек](#4-технологический-стек)
5. [Архитектура](#5-архитектура)
6. [Доменная модель (сущности)](#6-доменная-модель-сущности)
7. [Схема базы данных](#7-схема-базы-данных)
8. [Логика приложения (use cases)](#8-логика-приложения-use-cases)
9. [Messaging (RabbitMQ, Outbox, Inbox)](#9-messaging-rabbitmq-outbox-inbox)
10. [Конкурентность и консистентность](#10-конкурентность-и-консистентность)
11. [REST API](#11-rest-api)
12. [Фоновые воркеры](#12-фоновые-воркеры)
13. [Стратегия тестирования](#13-стратегия-тестирования)
14. [Дизайн-паттерны: применённые и отклонённые](#14-дизайн-паттерны-применённые-и-отклонённые)
15. [Структура решения (solution layout)](#15-структура-решения-solution-layout)
16. [Фазы разработки (roadmap)](#16-фазы-разработки-roadmap)
17. [Статус и прогресс](#17-статус-и-прогресс)
18. [Риски и открытые вопросы](#18-риски-и-открытые-вопросы)
19. [Будущие расширения](#19-будущие-расширения)

---

## 1. Идея и цель

**Ledger** — это ядро финансового учёта (как у Stripe, Wise, Revolut, любого банка), построенное на принципе **двойной записи** (double-entry bookkeeping).

Каждая денежная операция перемещает средства между счетами и записывается как набор **проводок (entries)**, сумма которых по операции равна нулю. Деньги в систему **эмитируются** через специальный счёт `Treasury` (см. [§6.8](#68-эмиссия-денег-treasury-и-фондирование)): когда Treasury фондирует пользовательский счёт, он сам уходит в минус, а сумма всех проводок в системе остаётся нулём. Баланс счёта не хранится как изменяемое число, а **вычисляется как сумма его проводок по posted-транзакциям** (append-only журнал → бесплатный аудит).

**Зачем проект существует (для резюме):** показать не CRUD, а инженерную зрелость в темах, которые ежедневно решают банки и логистические компании:
- целостность данных и инварианты;
- идемпотентность операций;
- конкурентный доступ к деньгам без потерь и двойных списаний;
- асинхронная обработка через очередь сообщений с надёжной доставкой (outbox/inbox, DLQ, ретраи);
- серьёзное тестирование (включая конкурентность и messaging на реальной инфраструктуре через Testcontainers).

**Почему не нужны реальные пользователи:** ценность — в корректности движка под нагрузкой, а не в UI. Данные генерирует встроенный **симулятор экономической активности**. Демонстрация проекта = «запустил 10 000 конкурентных переводов → деньги не потерялись, двойных списаний нет, ни один счёт не ушёл в минус, глобальная сверка сходится в ноль».

---

## 2. Цели и НЕ-цели (scope)

### Цели (MVP)
- Корректный двойной учёт с гарантированными инвариантами (часть — на уровне БД, не только в коде).
- **Явная модель эмиссии денег:** счёт `Treasury` + use case `FundAccount` (иначе все счета стартуют с нуля и нагрузка упирается в `InsufficientFunds`).
- Идемпотентные переводы с защитой по `request_hash` (повтор того же ключа с другим payload → 409, а не молчаливый возврат старой операции).
- Асинхронная обработка переводов через RabbitMQ с надёжным money-path-контрактом (атомарный inbox, conditional update, устойчивый outbox).
- **Закрытые admin/mutating эндпоинты** (API-key или localhost-only), чтобы Docker Compose не поднимал «банк без дверей».
- Надёжная публикация событий (transactional outbox) и идемпотентное потребление (inbox).
- Фоновый симулятор нагрузки + фоновая сверка (reconciliation).
- Полное покрытие тестами, включая конкурентность и messaging.
- Запуск всего стека одной командой через Docker Compose.
- Простая админ-панель на Angular.

### НЕ-цели (сознательно отложено — см. [§19](#19-будущие-расширения))
- Мультивалютная конвертация (валюта у счёта одна, операции — в рамках одной валюты).
- Аутентификация/авторизация, роли, пользователи.
- Овердрафты, кредитные линии, проценты, комиссии.
- Микросервисы (делаем модульный монолит).
- Полноценный продакшн-UI (Angular — минимальная админка: таблицы + кнопки).
- Внешние платёжные интеграции.

---

## 3. Глоссарий домена

| Термин | Значение |
|---|---|
| **Account (счёт)** | Сущность, между которыми двигаются деньги. Имеет валюту и тип (`User`/`Treasury`). Баланс = сумма его posted-проводок. |
| **Treasury (казначейский счёт)** | Системный счёт-эмитент. Единственный, кому разрешён отрицательный баланс. Источник денег в системе. |
| **FundAccount (фондирование)** | Use case: перевод с `Treasury` на пользовательский счёт = «ввод денег в систему». |
| **Transaction (транзакция)** | Логическая денежная операция (например, перевод). В `Pending` хранит **намерение** (intent: from/to/amount), проводки материализуются только при `Posted`. |
| **Entry (проводка)** | Запись «изменение баланса одного счёта на сумму X». Существует **только для posted-транзакций**. Минимум 2 на транзакцию. Append-only. |
| **request_hash** | SHA-256 от **канонической** строки payload (operation+from+to+amount+UPPER currency, invariant culture, см. [§8.4](#84-command-requesttransfer-точка-входа-перевода)). Привязан к `Idempotency-Key`; другой payload с тем же ключом → конфликт. |
| **Double-entry** | Принцип: сумма проводок внутри транзакции = 0. |
| **Debit / Credit** | Списание (отрицательная проводка) / зачисление (положительная проводка). |
| **Posting** | Применение транзакции к журналу: запись проводок + перевод статуса в `Posted`. |
| **Idempotency-Key** | Клиентский ключ, гарантирующий, что повтор запроса не создаст вторую транзакцию. |
| **Outbox** | Таблица исходящих событий, пишется в одной БД-транзакции с бизнес-данными → нет dual-write. |
| **Inbox** | Журнал обработанных входящих сообщений → идемпотентное потребление. |
| **DLQ (Dead-Letter Queue)** | Очередь для сообщений, которые не удалось обработать после N ретраев. |
| **Reconciliation (сверка)** | Проверка глобального инварианта: сумма всех проводок в системе = 0. |
| **Minor units** | Минимальные денежные единицы (центы/халержи). Деньги хранятся как целое число этих единиц. |

---

## 4. Технологический стек

| Слой | Технология | Обоснование |
|---|---|---|
| Язык / рантайм | **C# / .NET 10 (LTS)** | Текущая LTS (поддержка до ноября 2028). .NET 8 в maintenance и теряет поддержку 10.11.2026 — для нового проекта в 2026 брать 10. |
| Веб / API | **ASP.NET Core Web API** | Стандарт для REST в .NET. |
| ORM | **EF Core 10** | Современный стандарт .NET (аналог Hibernate в мире Java). Миграции, LINQ. |
| БД | **PostgreSQL 16** | ACID, транзакции, блокировки строк — фундамент леджера. NoSQL не даёт нужных гарантий. |
| Очередь | **RabbitMQ** | Асинхронная обработка, ретраи, DLQ. |
| Фронт | **Angular** | Распространён в чешском энтерпрайзе (банки, логистика). Админ-панель. |
| Контейнеризация | **Docker + Docker Compose** | Весь стек одной командой. |
| Тесты | **xUnit + FluentAssertions + Testcontainers** | Реальные Postgres/RabbitMQ в тестах, а не моки. |
| Логирование | **Serilog (structured logging)** | Структурные логи, читаемые на интервью. |

> Версии зафиксированы на старте проекта и не меняются без записи в [§18](#18-риски-и-открытые-вопросы).
>
> ✅ **Предусловие M0 выполнено:** **.NET 10 SDK `10.0.301`** установлен 2026-06-10 (`winget`), рядом с `8.0.406` и `9.0.200`. Откат на 9 не годился: .NET 9 (STS) теряет поддержку ~май 2026; .NET 8 (LTS) — до 10.11.2026. Только .NET 10 даёт LTS-горизонт.

---

## 5. Архитектура

### Стиль: модульный монолит + Clean Architecture (4 слоя)

Зависимости направлены **внутрь** (Dependency Inversion). Домен не знает про EF Core и RabbitMQ.

```
        ┌─────────────────────────────────────────────┐
        │                    Api                       │  ← контроллеры, DI, конфиг
        │  (ASP.NET Core, Swagger, эндпоинты)          │
        └───────────────────┬─────────────────────────┘
                            │ зависит от
        ┌───────────────────▼─────────────────────────┐
        │                Application                    │  ← сценарии (commands/queries),
        │  (use cases, порты-интерфейсы, DTO)          │     интерфейсы ILedgerRepository,
        └───────────────────┬─────────────────────────┘     IEventPublisher
                            │ зависит от
        ┌───────────────────▼─────────────────────────┐
        │                  Domain                       │  ← сущности, value objects,
        │  (Money, Account, Transaction, Entry,         │     инварианты. НОЛЬ внешних
        │   доменные правила, без зависимостей)         │     зависимостей.
        └──────────────────────────────────────────────┘

        ┌──────────────────────────────────────────────┐
        │              Infrastructure                    │  ← реализации портов:
        │  (EF Core, Postgres, RabbitMQ, Outbox/Inbox,  │     зависит от Application
        │   репозитории, паблишеры)                      │     и Domain
        └──────────────────────────────────────────────┘
```

**Обоснование:** продукт — корректность денежного движка. Значит домен должен быть чистым и тестируемым в изоляции (без поднятия БД). Инфраструктура подключается через интерфейсы-порты, объявленные в Application.

---

## 6. Доменная модель (сущности)

### 6.1 Value Object: `Money`
| Поле | Тип | Правило |
|---|---|---|
| `Amount` | `long` | В минимальных единицах (халержи/центы). Никаких `decimal`/`double` для хранения. |
| `Currency` | `string` (ISO 4217, напр. `"CZK"`) | Иммутабельно. |

**Правила:**
- Иммутабельный (record).
- Арифметика (`+`, `-`) запрещает смешивать разные валюты → бросает `CurrencyMismatchException`.
- Сравнение по значению.
- Фабрика `Money.FromMinor(long, currency)` и `Money.Zero(currency)`.

> Эталонный value object. `long` в минорных единицах исключает ошибки округления float.

### 6.2 Value Object: `AccountId`, `TransactionId`
- Обёртки над `Guid` (strongly-typed id), чтобы нельзя было перепутать id счёта и id транзакции на уровне типов.

### 6.3 Entity / Aggregate Root: `Account`
| Поле | Тип | Правило |
|---|---|---|
| `Id` | `AccountId` | PK. |
| `Type` | `AccountType` (enum) | `User = 0`, `Treasury = 1`. Определяет, разрешён ли отрицательный баланс. |
| `Currency` | `string` | Фиксируется при создании, не меняется. |
| `Name` | `string` | Человекочитаемое имя (для админки/симулятора). |
| `CreatedAt` | `DateTimeOffset` (UTC) | |

**Правило отрицательного баланса:** `User`-счёт не может уйти в минус (проверка средств при posting). `Treasury`-счёт **может** — это и есть эмиссия (см. [§6.8](#68-эмиссия-денег-treasury-и-фондирование)). Метод домена `Account.AllowsNegativeBalance => Type == Treasury`.

**Важно:** у `Account` НЕТ поля `Balance`. Баланс вычисляется как `SUM(entries.Amount)` по счёту **только по posted-транзакциям**. Поскольку проводки создаются исключительно при posting ([§6.4](#64-aggregate-root-transaction)), pending-операции баланс не двигают. Это инвариант архитектуры, а не оптимизация.

> На этапе оптимизации (вне MVP) допустим кэш баланса — но как **проекция**, обновляемая из журнала, не как источник правды.

### 6.4 Aggregate Root: `Transaction`

**Главное решение (по находке ревью):** в `Pending` транзакция хранит только **намерение** (intent) — откуда, куда, сколько. Проводки (`Entry`) **не существуют**, пока операция не переведена в `Posted`. Это снимает противоречие «pending уже двигает баланс»: баланс не меняется до posting, а доменная модель не врёт.

| Поле | Тип | Правило |
|---|---|---|
| `Id` | `TransactionId` | PK. |
| `IdempotencyKey` | `string` | Уникальный (unique constraint). |
| `RequestHash` | `string` | Хеш payload (from+to+amount+currency). Для детекции конфликта по тому же ключу. |
| `Status` | `TransactionStatus` (enum) | `Pending → Posted` или `Pending → Failed`. |
| `SourceAccountId` | `AccountId` | **Намерение.** Откуда. |
| `DestinationAccountId` | `AccountId` | **Намерение.** Куда. |
| `Amount` | `Money` | **Намерение.** Сумма (> 0). |
| `Entries` | `IReadOnlyList<Entry>` | **Пусто в `Pending`.** Заполняется ровно двумя сбалансированными проводками при `Post()`. |
| `CreatedAt` | `DateTimeOffset` | |
| `PostedAt` | `DateTimeOffset?` | Заполняется при `Posted`. |
| `FailureReason` | `string?` | Заполняется при `Failed`. |

**Жизненный цикл (методы агрегата):**
- Фабрика `Transaction.RequestTransfer(idempotencyKey, requestHash, source, destination, Money amount)` → создаёт транзакцию в `Pending` с заполненным intent, **без проводок**. Валидирует: сумма > 0, валюты счетов совпадают, source ≠ destination.
- Метод `Post()` → материализует две проводки (`-amount` на source, `+amount` на destination), проверяет инвариант, ставит `Posted`/`PostedAt`. Вызывается только из `Pending`.
- Метод `Fail(reason)` → ставит `Failed` без проводок.

**Инвариант проводок (проверяется в `Post()`, для posted-транзакции нарушение невозможно):**
- `Entries.Sum(e => e.Amount.Amount) == 0` — двойная запись сходится.
- Ровно две проводки, обе в одной валюте.

> Альтернатива «два отдельных типа `TransferIntent` и `PostedTransaction`» рассматривалась; выбран один агрегат со сменой состояния — проще модель и одна таблица, при этом entries-on-post даёт ту же гарантию.

### 6.5 Entity: `Entry`
| Поле | Тип | Правило |
|---|---|---|
| `Id` | `Guid` | PK. |
| `TransactionId` | `TransactionId` | FK. |
| `AccountId` | `AccountId` | FK. |
| `Amount` | `Money` | Со знаком: `-` списание, `+` зачисление. |
| `CreatedAt` | `DateTimeOffset` | |

**Существование:** `Entry` появляется **только при posting** транзакции. Для `Pending`/`Failed` транзакций проводок нет → они не влияют на баланс.

**Append-only:** `Entry` никогда не обновляется и не удаляется (защищено на уровне БД, см. [§7](#7-схема-базы-данных)). Изменение баланса = новая транзакция (например, сторно — отдельная компенсирующая транзакция, вне MVP).

### 6.6 Enum: `TransactionStatus`
`Pending = 0`, `Posted = 1`, `Failed = 2`.
Переходы защищены (state machine): из `Pending` — только в `Posted` или `Failed`; из терминальных состояний — никуда.

### 6.7 Доменный результат: `Result` / `Result<T>`
Для **ожидаемых** отказов (`InsufficientFunds`, `AccountNotFound`, `CurrencyMismatch`, `IdempotencyConflict`) — возвращаем `Result`, а не бросаем исключение. Исключения — только для багов и инфраструктурных сбоев.

### 6.8 Эмиссия денег: `Treasury` и фондирование

**Проблема, которую это решает:** если счета создаются с нулём, а переводы только перемещают деньги, нагрузочный сценарий мгновенно упрётся в `InsufficientFunds` — двигать нечего. Нужен явный источник денег.

**Решение:** системный счёт `Treasury` (`AccountType.Treasury`), единственный, кому разрешён отрицательный баланс. Ввод денег в систему = обычная double-entry транзакция `Treasury → User` (`FundAccount`, [§8.8](#88-command-fundaccount)). Treasury уходит «в минус» на эмитированную сумму.

**Почему инвариант сохраняется:** глобальная сумма всех проводок остаётся **0** — отрицательный баланс Treasury в точности компенсирует сумму положительных балансов всех пользовательских счетов. Сверка [§8.7](#87-use-case-reconcile) проверяет именно это.

- Treasury создаётся при старте (сидируется, идемпотентно — если уже есть, не дублируется), по одному на валюту.
- Симулятор [§12.3](#123-activitysimulator) сначала фондирует счета через Treasury, и лишь потом гоняет переводы между пользователями.
- Проверка «нельзя в минус» в posting применяется ко всем счетам, **кроме** тех, у кого `AllowsNegativeBalance` (т.е. кроме Treasury).

---

## 7. Схема базы данных

PostgreSQL. Все деньги — `bigint` (минорные единицы). Все временные метки — `timestamptz` (UTC).

### Таблица `accounts`
| Колонка | Тип | Ограничения |
|---|---|---|
| `id` | `uuid` | PK |
| `type` | `smallint` | NOT NULL (`0=User`, `1=Treasury`) |
| `currency` | `char(3)` | NOT NULL |
| `name` | `varchar(100)` | NOT NULL |
| `created_at` | `timestamptz` | NOT NULL |

Ограничение: частичный `UNIQUE(type, currency) WHERE type = 1` — ровно один Treasury на валюту.

### Таблица `transactions`
| Колонка | Тип | Ограничения |
|---|---|---|
| `id` | `uuid` | PK |
| `idempotency_key` | `varchar(100)` | NOT NULL, **UNIQUE** |
| `request_hash` | `char(64)` | NOT NULL (SHA-256 от from+to+amount+currency) |
| `status` | `smallint` | NOT NULL |
| `source_account_id` | `uuid` | NOT NULL, FK → accounts(id) |
| `destination_account_id` | `uuid` | NOT NULL, FK → accounts(id) |
| `amount` | `bigint` | NOT NULL, **CHECK (amount > 0)** |
| `currency` | `char(3)` | NOT NULL |
| `created_at` | `timestamptz` | NOT NULL |
| `posted_at` | `timestamptz` | NULL |
| `failure_reason` | `varchar(200)` | NULL |

Индексы: `UNIQUE(idempotency_key)`, `INDEX(status)` (для воркеров). `CHECK (source_account_id <> destination_account_id)`.

### Таблица `entries`
| Колонка | Тип | Ограничения |
|---|---|---|
| `id` | `uuid` | PK |
| `transaction_id` | `uuid` | NOT NULL, FK → transactions(id) |
| `account_id` | `uuid` | NOT NULL, FK → accounts(id) |
| `amount` | `bigint` | NOT NULL, **CHECK (amount <> 0)** |
| `currency` | `char(3)` | NOT NULL |
| `created_at` | `timestamptz` | NOT NULL |

Индексы: `INDEX(account_id)` — критичен для расчёта баланса. `INDEX(transaction_id)`.

### Таблица `outbox_messages`
| Колонка | Тип | Ограничения |
|---|---|---|
| `id` | `uuid` | PK (используется как `message_id` для inbox — стабильный идентификатор) |
| `type` | `varchar(200)` | NOT NULL (тип события) |
| `payload` | `jsonb` | NOT NULL |
| `occurred_at` | `timestamptz` | NOT NULL |
| `processed_at` | `timestamptz` | NULL (NULL = ещё не опубликовано) |
| `attempt_count` | `int` | NOT NULL DEFAULT 0 |
| `next_attempt_at` | `timestamptz` | NOT NULL DEFAULT now() (backoff между попытками) |
| `locked_until` | `timestamptz` | NULL (lease — защита от параллельной публикации двумя диспатчерами) |
| `last_error` | `varchar(500)` | NULL |

Индекс: `INDEX(processed_at, next_attempt_at)` — выборка готовых к публикации. Диспатчер берёт строки через `FOR UPDATE SKIP LOCKED` (см. [§12.1](#121-outboxdispatcher)).

### Таблица `inbox_messages`
| Колонка | Тип | Ограничения |
|---|---|---|
| `message_id` | `uuid` | PK (id входящего сообщения) |
| `processed_at` | `timestamptz` | NOT NULL |

`message_id` = `outbox_messages.id` (стабильный, не генерится заново при ретрае). Вставка в `inbox_messages` происходит **внутри той же БД-транзакции**, что и posting (см. [§8.5](#85-use-case-posttransfer-потребитель-события-transferrequested)) — нарушение PK при дубле доставки атомарно откатывает повторную обработку.

### Инварианты на уровне БД (не только в коде)

Reconciliation постфактум — это детектор, а не защита. Поэтому часть гарантий живёт в самой БД:

| Инвариант | Механизм |
|---|---|
| Проводка не нулевая | `CHECK (amount <> 0)` на `entries`. |
| Сумма перевода положительна | `CHECK (amount > 0)` на `transactions`. |
| Source ≠ destination | `CHECK` на `transactions`. |
| Валюта проводки = валюте счёта | Триггер `BEFORE INSERT` на `entries` (сверяет с `accounts.currency`). |
| Append-only журнала | Триггер, запрещающий `UPDATE`/`DELETE` на `entries` (`RAISE EXCEPTION`); плюс отзыв прав на уровне роли приложения. |
| Сумма проводок по транзакции = 0 | `CONSTRAINT TRIGGER ... DEFERRABLE INITIALLY DEFERRED` — проверка на commit транзакции (когда обе проводки уже вставлены). |
| Один Treasury на валюту | Частичный `UNIQUE INDEX`. |

> **Глобальный инвариант, проверяемый сверкой:** `SELECT currency, SUM(amount) FROM entries GROUP BY currency` = 0 по каждой валюте (отрицательный Treasury компенсирует положительные балансы пользователей).

---

## 8. Логика приложения (use cases)

Каждый сценарий — отдельный command/query handler в слое Application.

### 8.1 Command: `CreateAccount`
- **Вход:** currency, name (тип всегда `User`; Treasury создаётся только сидированием).
- **Логика:** создать `Account(User)`, сохранить.
- **Выход:** AccountId.
- **Ошибки:** невалидная валюта.

### 8.2 Query: `GetAccountBalance`
- **Вход:** AccountId.
- **Логика:** `SUM(entries.amount)` по счёту, **с явным JOIN на `transactions.status = Posted`** (defense-in-depth: даже если когда-нибудь появятся не-posted проводки, баланс их не учтёт). В текущем дизайне проводки и так только posted — фильтр это страхует.
- **Выход:** AccountId, currency, balance (minor units), формат для отображения.
- **Ошибки:** AccountNotFound.

### 8.3 Query: `GetAccountEntries`
- **Вход:** AccountId, пагинация.
- **Выход:** список проводок (история).

### 8.4 Command: `RequestTransfer` (точка входа перевода)
- **Вход:** idempotencyKey, fromAccountId, toAccountId, amount (minor), currency.
- **Логика:**
  1. Посчитать **канонический** `request_hash` — чтобы один и тот же запрос всегда давал один хеш, а разный — разный:
     - фиксированный порядок полей и явный разделитель: `"{operation}|{fromId}|{toId}|{amount}|{currency}"`;
     - `operation` — тип операции (`transfer` / `fund`), чтобы перевод и фондирование с одинаковыми параметрами не коллизировали;
     - `fromId`/`toId` — `Guid` в нижнем регистре формата `D` (без скобок);
     - `amount` — `long` в минорных единицах, `ToString(CultureInfo.InvariantCulture)` (без разделителей групп);
     - `currency` — ISO 4217 в **верхнем регистре** (`CZK`), invariant culture;
     - строка кодируется в UTF-8 → `SHA-256` → hex lowercase (64 символа).
  2. Проверить идемпотентность по `idempotency_key`:
     - ключа нет → продолжаем;
     - ключ есть и `request_hash` **совпадает** → вернуть существующий TransactionId (честный повтор, тот же ответ);
     - ключ есть и `request_hash` **отличается** → `409 IdempotencyConflict` (тем же ключом прислали другой payload — это ошибка клиента, а не молчаливый возврат старой операции).
  3. Базовая валидация (счета существуют, валюты совпадают, сумма > 0, from ≠ to).
  4. **Правило типов счетов:** `/transfers` — это перевод **User → User**. Если source или destination имеет тип `Treasury` → `Result.TreasuryNotAllowed` (эмиссия идёт только через `/admin/fund`, [§8.8](#88-command-fundaccount)). Так Treasury нельзя «слить» обычным переводом.
  5. В **одной БД-транзакции**: создать `Transaction(Pending)` с intent и `request_hash` (**без проводок**) + запись в `outbox_messages` (`TransferRequested`, payload содержит TransactionId). Уникальность `idempotency_key` страхует от гонки двух одновременных одинаковых запросов (второй словит unique violation → читаем существующую).
  6. Вернуть `202 Accepted` + TransactionId.
- **Выход:** TransactionId, статус `Pending`.
- **Ошибки (Result):** AccountNotFound, CurrencyMismatch, NonPositiveAmount, SameAccount, **TreasuryNotAllowed**, **IdempotencyConflict (409)**.

### 8.5 Use case: `PostTransfer` (потребитель события `TransferRequested`)
- **Триггер:** сообщение из RabbitMQ. `message_id` = id outbox-сообщения (стабильный).
- **Логика — всё в ОДНОЙ БД-транзакции (атомарность против гонок дублей):**
  1. `BEGIN`.
  2. **Gate-блокировка транзакции:** `SELECT status FROM transactions WHERE id=:id FOR UPDATE`. Это сериализует параллельных consumer'ов одного сообщения. Если `status <> Pending` (уже обработана повтором/параллельно) → `ROLLBACK`, ack, выход. **Статус здесь НЕ меняем** — сначала надо проверить средства.
  3. Заблокировать счета-участники `SELECT ... FOR UPDATE` в **детерминированном порядке** (по возрастанию `account_id` — защита от deadlock). Чтобы и gate, и счета не давали deadlock, фиксируем глобальный порядок: сначала строка транзакции, затем счета по возрастанию id.
  4. Проверить средства source (с учётом `AllowsNegativeBalance` для Treasury) и вычислить исход.
  5. **Финальный conditional update** — единственное место, где меняется статус: `UPDATE transactions SET status=:terminal, posted_at=... WHERE id=:id AND status=Pending`.
     - исход «достаточно средств» → `:terminal = Posted`, плюс `INSERT` двух проводок (`entries`);
     - исход «недостаточно» → `:terminal = Failed(InsufficientFunds)`, проводки не пишем.
     - `WHERE status=Pending` — страховка поверх gate-блокировки (0 строк → откат, ack).
  6. `INSERT INTO inbox_messages(message_id)` — **в той же транзакции**. PK-конфликт здесь = дубль доставки, который уже обработан → ловим, `ROLLBACK`, ack.
  7. `COMMIT` → ack.
- **Почему надёжно:** gate-блокировка строки транзакции + проверка статуса + запись проводок + inbox-вставка атомарны. Статус выставляется в терминальный только в шаге 5 — после того как исход вычислен. Даже при одновременной доставке двух копий одна закоммитит, вторая откатится (на gate, на финальном `WHERE status=Pending` или на inbox PK). Двойного списания нет.
- **Ошибки:** инфраструктурный сбой → `ROLLBACK`, nack без inbox-записи → ретрай; после N ретраев → DLQ.

### 8.6 Query: `GetTransferStatus`
- **Вход:** TransactionId.
- **Выход:** статус (`Pending`/`Posted`/`Failed`) + причина при Failed. Так клиент узнаёт исход асинхронной операции.

### 8.7 Use case: `Reconcile`
- **Триггер:** по расписанию + ручной эндпоинт.
- **Логика:** `SUM(entries.amount)` по каждой валюте. Если ≠ 0 → лог `Error` + (вне MVP) алерт. Возврат отчёта. Дополнительно (дёшево): проверка, что нет `User`-счетов с отрицательным балансом.

### 8.8 Command: `FundAccount` (ввод денег в систему)
- **Вход:** idempotencyKey, targetAccountId, amount (minor), currency.
- **Логика:** то же, что `RequestTransfer`, но source = `Treasury` соответствующей валюты, а destination обязан быть `User`. Это **единственный** путь, где source = Treasury (правило типов из [§8.4](#84-command-requesttransfer-точка-входа-перевода) живёт в `RequestTransfer`, а не в домене, поэтому `FundAccount` его не нарушает). Легальная эмиссия: Treasury уходит в минус, target пополняется. Проходит через тот же async money path (Pending → outbox → posting).
- **Выход:** TransactionId.
- **Ошибки (Result):** AccountNotFound, CurrencyMismatch, NonPositiveAmount, TreasuryNotFound, **TargetMustBeUser**.
- **Доступ:** только admin (см. [§11](#11-rest-api)) — эмиссия не должна быть открыта публично.

---

## 9. Messaging (RabbitMQ, Outbox, Inbox)

### Поток перевода (async money path)
```
[Client] --POST /transfers--> [Api]
                                 │ (1 БД-транзакция)
                                 ├── INSERT transaction (Pending)
                                 └── INSERT outbox_message (TransferRequested)
                                 │
                              202 Accepted
                                 
[OutboxDispatcher worker] --SELECT ... FOR UPDATE SKIP LOCKED--> publish --> [transfers.queue]
                                 │  (lease через locked_until, backoff next_attempt_at)
                          mark outbox.processed_at  (или attempt_count++ / last_error при сбое)

[TransferConsumer] <--transfers.queue--   (message_id = outbox.id)
   └── BEGIN  ────────────────────────────────────── одна БД-транзакция ──────────┐
        ├── SELECT status FROM transactions WHERE id=? FOR UPDATE   (gate)         │
        │      └── status <> Pending → ROLLBACK + ack                              │
        ├── lock accounts FOR UPDATE (ordered by id)                              │
        ├── проверка средств (учёт AllowsNegativeBalance) → исход Posted | Failed  │
        ├── UPDATE transactions SET status=исход WHERE id=? AND status=Pending     │
        ├── при Posted: INSERT entries (×2)                                       │
        ├── INSERT inbox_messages(message_id)  ── PK-конфликт → дубль → ROLLBACK+ack
        └── COMMIT + ack  ────────────────────────────────────────────────────────┘
             │ (инфра-сбой: ROLLBACK → nack → retry → после N → DLQ)
             ▼
        [transfers.dlq]
```

### Конфигурация очередей
- **Exchange:** `ledger.exchange` (direct).
- **Очередь:** `transfers.queue` (durable), routing key `transfer.requested`.
- **DLX:** `ledger.dlx` → `transfers.dlq`.
- **Retry:** через TTL + повторную доставку или политику `x-delivery-limit` (quorum queue). После лимита → DLQ.
- **Сообщения durable**, publisher confirms включены.

### Почему Outbox
`POST /transfers` пишет в БД **и** должен опубликовать в RabbitMQ — это dual-write. Если публикация упадёт после commit БД, событие потеряется. Outbox: событие пишется в ту же БД-транзакцию, отдельный диспатчер публикует его в RabbitMQ и помечает обработанным. Гарантия at-least-once публикации.

### Почему Inbox
RabbitMQ доставляет at-least-once → возможны дубли. Inbox (журнал обработанных `message_id`, где `message_id` = стабильный id outbox-сообщения) делает потребление идемпотентным: повтор не задвоит проводки. **Ключевое:** запись в inbox, conditional update статуса и блокировка счетов выполняются в **одной БД-транзакции** ([§8.5](#85-use-case-posttransfer-потребитель-события-transferrequested)) — поэтому даже параллельная доставка двух копий безопасна (одна закоммитит, другая откатится). Без атомарности здесь была бы гонка.

---

## 10. Конкурентность и консистентность

**Проблема:** два перевода с одного счёта одновременно → гонка → счёт может уйти в минус.

**Решение MVP — пессимистичная блокировка:**
- В `PostTransfer` перед проверкой/списанием — `SELECT ... FOR UPDATE` на строках счетов-участников.
- Блокировка в **детерминированном порядке** (по возрастанию `account_id`) → нет deadlock при встречных переводах A→B и B→A.
- Уровень изоляции: `Read Committed` (достаточно при явных блокировках строк).

**Рассмотренные и отклонённые альтернативы (готовый ответ на интервью):**
- *Оптимистичная блокировка (version column + retry):* выше throughput, но сложнее и требует ретраев. Отложено.
- *Serializable isolation:* БД сама ловит конфликты, но больше откатов под нагрузкой. Отложено.

**Дополнительно:** асинхронная обработка через consumer'ы естественно сериализует часть нагрузки (можно ограничить prefetch/конкурентность consumer'а), что снижает контеншн.

---

## 11. REST API

| Метод | Путь | Назначение | Доступ | Коды |
|---|---|---|---|---|
| POST | `/accounts` | Создать счёт | 🔒 admin | 201, 400, 401 |
| GET | `/accounts/{id}` | Счёт + баланс | public | 200, 404 |
| GET | `/accounts/{id}/entries` | История проводок (пагинация) | public | 200, 404 |
| POST | `/transfers` | Запросить перевод (header `Idempotency-Key`) | 🔒 admin | 202, 400, 401, 409 |
| GET | `/transfers/{id}` | Статус транзакции | public | 200, 404 |
| POST | `/admin/fund` | Фондировать счёт через Treasury ([§8.8](#88-command-fundaccount)) | 🔒 admin | 202, 400, 401 |
| POST | `/admin/reconcile` | Запустить сверку вручную | 🔒 admin | 200, 401 |
| GET | `/health` | Проверка (liveness/readiness) | public | 200, 503 |

- **`409 IdempotencyConflict`** на `/transfers`: тот же `Idempotency-Key` с другим payload (см. [§8.4](#84-command-requesttransfer-точка-входа-перевода)). Тот же ключ с тем же payload → `202` и тот же TransactionId.
- Все ответы — JSON. Деньги отдаются и как `minorUnits` (long), и как форматированная строка.
- Ошибки — единый формат `ProblemDetails` (RFC 7807).
- Документация — Swagger/OpenAPI, доступна на `/swagger`.

### Защита (auth вне MVP, но дыры быть не должно)
Полноценная аутентификация — вне MVP ([§19](#19-будущие-расширения)). Но **mutating и admin-эндпоинты** (`POST /accounts`, `/transfers`, `/admin/*`) закрыты простым **статическим API-ключом** (header `X-Api-Key`, значение из конфигурации/env) либо ограничены `localhost`-only middleware. Цель — чтобы `docker compose up` не поднимал «банк без дверей», открытый на эмиссию и переводы. Read-эндпоинты (баланс, история, health) остаются публичными для удобства демо.

---

## 12. Фоновые воркеры

Все как `IHostedService` / `BackgroundService`.

### 12.1 `OutboxDispatcher`

**Один алгоритм, две механики с разными ролями** (не альтернативы): `SKIP LOCKED` решает гонку при **захвате** строк, `locked_until` (lease) решает **восстановление после краша** воркера. Публикация вынесена за пределы короткой claim-транзакции, чтобы не держать БД-транзакцию открытой на время сетевого вызова в RabbitMQ.

Цикл (например, каждые 500 мс):
1. **Claim (короткая БД-транзакция):** атомарно пометить пачку строк своими. Выборка-предикат учитывает и `processed_at`, и backoff, и lease:
   ```sql
   UPDATE outbox_messages SET locked_until = now() + :lease
   WHERE id IN (
     SELECT id FROM outbox_messages
     WHERE processed_at IS NULL
       AND next_attempt_at <= now()
       AND (locked_until IS NULL OR locked_until < now())   -- lease истёк/не взят
     ORDER BY occurred_at
     FOR UPDATE SKIP LOCKED                                  -- параллельные диспатчеры не берут одно
     LIMIT :batch
   )
   RETURNING id, type, payload;
   ```
2. **Publish (вне транзакции):** опубликовать захваченные сообщения в RabbitMQ с publisher confirms.
3. **Finalize:** на каждое сообщение —
   - confirm получен → `UPDATE ... SET processed_at = now()`;
   - сбой публикации → `UPDATE ... SET attempt_count = attempt_count + 1, next_attempt_at = now() + backoff(attempt_count), last_error = :err, locked_until = NULL`.
4. **Краш между claim и finalize:** строки остаются `processed_at IS NULL`, но с `locked_until` в будущем → их не возьмут, пока lease не истечёт; после истечения они снова попадают в выборку (шаг 1). Так ни одно сообщение не «зависнет» навсегда.

At-least-once публикация допускает дубли (например, confirm пришёл после краша) — их добивает идемпотентный inbox ([§8.5](#85-use-case-posttransfer-потребитель-события-transferrequested)). `lease` подбирается с запасом больше типичного времени публикации.

### 12.2 `TransferConsumer`
Подписан на `transfers.queue`, выполняет use case [§8.5](#85-use-case-posttransfer-потребитель-события-transferrequested). Настраиваемый prefetch.

### 12.3 `ActivitySimulator`
Генерирует случайную экономическую активность:
1. При старте идемпотентно сидирует `Treasury` (по одному на валюту) и создаёт N пользовательских счетов (если их нет).
2. **Фондирует** счета через `FundAccount` (Treasury → User), чтобы было что переводить — иначе всё сразу упрётся в `InsufficientFunds`.
3. Периодически шлёт случайные переводы между пользователями (зарплаты, покупки) через `RequestTransfer`.

Параметры (частота, число счетов, диапазон сумм, стартовое фондирование) — в конфиге. **Включается флагом** (`Simulator:Enabled`), чтобы не мешать ручному тестированию.

### 12.4 `ReconciliationJob`
По расписанию (например, раз в минуту) выполняет [§8.7](#87-use-case-reconcile). Логирует результат.

---

## 13. Стратегия тестирования

Инструменты: **xUnit + FluentAssertions + Testcontainers** (реальные Postgres и RabbitMQ в Docker).

| Уровень | Что проверяет | Инфраструктура |
|---|---|---|
| **Unit (Domain)** | Инварианты: сумма проводок = 0; расчёт баланса; `Money` арифметика и запрет смешения валют; защищённые переходы статуса. | Нет (чистый домен). |
| **Integration (Persistence)** | EF Core маппинг, миграции, репозитории, расчёт баланса SQL-ом. | Postgres (Testcontainers). |
| **Concurrency (главный)** | N параллельных переводов с одного счёта → баланс не уходит в минус, деньги не теряются (сумма сохраняется). | Postgres (Testcontainers). |
| **Idempotency** | Один `Idempotency-Key` дважды → ровно одна транзакция. Повтор доставки сообщения → одна проводка (inbox). | Postgres + RabbitMQ. |
| **Messaging** | Outbox публикуется; дубль доставки не задваивает; «ядовитое» сообщение уходит в DLQ после N ретраев. | RabbitMQ (Testcontainers). |
| **Reconciliation** | После случайной нагрузки `SUM(entries) = 0`. | Postgres. |
| **API (E2E)** | Полный цикл: создать счета → перевод (202) → дождаться `Posted` → проверить балансы. | Полный стек (`WebApplicationFactory` + Testcontainers). |

**Definition of Done по тестам:** каждый use case покрыт; concurrency-тест зелёный на ≥1000 параллельных операций; reconciliation-тест зелёный.

---

## 14. Дизайн-паттерны: применённые и отклонённые

### Применённые (к месту)
| Паттерн | Где / почему |
|---|---|
| **Value Object** | `Money`, `AccountId`, `TransactionId` — иммутабельные, со смыслом, защита от ошибок на уровне типов. |
| **Aggregate Root (DDD)** | `Transaction` владеет `Entry`; фабрика гарантирует инвариант «сумма = 0». |
| **Transactional Outbox** | Решает dual-write при публикации событий из БД-транзакции. |
| **Inbox / Idempotent Receiver** | Идемпотентное потребление при at-least-once доставке. |
| **Result\<T\>** | Ожидаемые отказы (нехватка средств) — не исключения. |
| **State Machine (лёгкая)** | Защищённые переходы статуса транзакции. |
| **Repository (тонкий, специфичный)** | Только доменные операции (`PostTransaction`, `GetBalance`), не CRUD-обёртка. |
| **Dependency Injection** | Встроенный DI .NET; порты в Application, реализации в Infrastructure. |

### Отклонённые (анти-оверинжиниринг — проговорить на интервью)
| Паттерн | Почему НЕ применяем |
|---|---|
| **Generic `Repository<T>`** | `DbContext` уже Unit of Work + Repository; обёртка прячет мощь EF, ничего не даёт. |
| **Отдельный Unit of Work** | Дубль `DbContext`. |
| **Полный CQRS (раздельный read-store)** | Оверкилл для MVP; делаем CQRS-lite (команды/запросы разведены логически, одна БД). |
| **MediatR ради MediatR** | Лишняя косвенность; добавим только при появлении сквозного pipeline. |
| **Микросервисы** | Для соло-проекта избыточны; модульный монолит. |
| **Прочий GoF (Visitor, Abstract Factory…)** | Нет повода — не тащим. |

---

## 15. Структура решения (solution layout)

```
Ledger/
├─ docs/
│  └─ SOFTWARE_DEVELOPMENT_PLAN.md        ← этот файл
├─ src/
│  ├─ Ledger.Domain/                      ← сущности, value objects, инварианты
│  │   ├─ Accounts/  (Account, AccountId)
│  │   ├─ Transactions/ (Transaction, Entry, TransactionStatus)
│  │   ├─ Money/  (Money, Currency)
│  │   └─ Common/ (Result, доменные ошибки)
│  ├─ Ledger.Application/                 ← use cases, порты, DTO
│  │   ├─ Accounts/ (CreateAccount, GetBalance, GetEntries)
│  │   ├─ Transfers/ (RequestTransfer, PostTransfer, GetTransferStatus)
│  │   ├─ Reconciliation/
│  │   └─ Abstractions/ (ILedgerRepository, IEventPublisher, IUnitOfWork-порт)
│  ├─ Ledger.Infrastructure/              ← EF Core, RabbitMQ, Outbox/Inbox
│  │   ├─ Persistence/ (DbContext, конфиги, миграции, репозитории)
│  │   ├─ Messaging/ (RabbitMQ publisher/consumer, Outbox dispatcher, Inbox)
│  │   └─ Workers/ (ActivitySimulator, ReconciliationJob)
│  └─ Ledger.Api/                         ← контроллеры, DI, Swagger, конфиг
│      ├─ Controllers/
│      ├─ Program.cs
│      └─ appsettings.json
├─ tests/
│  ├─ Ledger.Domain.UnitTests/
│  ├─ Ledger.Integration.Tests/           ← Testcontainers
│  └─ Ledger.Api.E2ETests/
├─ web/                                   ← Angular 20 + Material админка (nginx-контейнер)
├─ docker-compose.yml                     ← api + postgres + rabbitmq + web
├─ global.json                            ← пин SDK .NET 10
├─ Ledger.slnx                            ← новый XML-формат решения (.NET 10)
└─ README.md
```

---

## 16. Фазы разработки (roadmap)

> Принцип: сначала корректное **синхронное** ядро (легко тестировать), затем поверх — асинхронность через RabbitMQ. Так де-рискуем: на каждой фазе есть рабочий, протестированный результат.

### M0 — Фундамент (scaffolding)
**Deliverable:** пустой, но запускаемый каркас.
- [x] **Поставить .NET 10 SDK** (предусловие, см. [§4](#4-технологический-стек)) — ✅ `10.0.301` установлен 2026-06-10.
- [x] Solution (`Ledger.slnx`) + 4 проекта src + 3 проекта tests + `global.json`; ссылки по Clean Architecture.
- [x] `docker-compose.yml`: Postgres 16 + RabbitMQ (management) с healthcheck'ами; провалидирован `docker compose config`.
- [x] Serilog (из appsettings) + health checks + `/health` (проверено: `200 Healthy`).
- [x] README со стартовой инструкцией.
- **DoD:** ✅ `dotnet build` зелёный (7/7, 0 warn); `/health` → `200 Healthy`; `docker compose up -d` поднимает Postgres и RabbitMQ — оба контейнера `healthy` (проверено 2026-06-10).

### M1 — Доменное ядро
**Deliverable:** чистый домен + unit-тесты.
- [x] `Money` (value object) + арифметика + запрет смешения валют. ✅ (+ `Currency` как VO с нормализацией в UPPER)
- [x] `AccountId`, `TransactionId`. ✅ (readonly record struct)
- [x] `Account` (+ `AccountType` User/Treasury, `AllowsNegativeBalance`), `Entry`, `TransactionStatus`. ✅
- [x] `Transaction`: intent-поля (source/dest/amount/request_hash) в `Pending`, фабрика `RequestTransfer` (без проводок) + метод `Post()` (материализует 2 проводки, инвариант «сумма = 0») + `Fail()`. ✅
- [x] `Result`/`Result<T>` + доменные ошибки (`DomainErrors` каталог, вкл. `IdempotencyConflict`). ✅
- [x] Unit-тесты: инварианты, `Post()` создаёт сбалансированные проводки, Treasury может в минус, User — нет, защищённые переходы статуса. ✅
- **DoD:** ✅ выполнено — 36/36 unit-тестов зелёные; домен без внешних зависимостей; pending-транзакция не содержит проводок (проверено тестом). Сборка решения 0 warn / 0 err.

> Заметка реализации: `Money`/`Currency`/`CurrencyMismatchException` лежат в корневом namespace `Ledger.Domain` (без подпапки `Money/`), чтобы избежать клеша имени namespace и типа `Money.Money`. Остальное — по §15.

### M2 — Персистентность
**Deliverable:** данные в Postgres с DB-инвариантами.
- [x] EF Core `DbContext`, конфигурации сущностей, маппинг `Money` (`OwnsOne` + value converters для `Currency`/typed-id). ✅
- [x] Первая миграция `InitialCreate`; таблицы из [§7](#7-схема-базы-данных) (accounts, transactions, entries) с полями intent + request_hash + type. ✅
- [x] **DB-констрейнты и триггеры** ([§7](#7-схема-базы-данных)): `CHECK amount <> 0`/`> 0`, source ≠ dest, append-only-триггер, deferred-триггер «сумма проводок = 0», частичный UNIQUE на Treasury, триггер «валюта проводки = валюте счёта». ✅ (ручной SQL в миграции)
- [x] Тонкие репозитории (`ILedgerRepository` в Application, реализация в Infrastructure). ✅
- [x] Расчёт баланса SQL-ом (JOIN на status=Posted). ✅
- [x] Integration-тесты на Testcontainers (Postgres), включая проверку, что констрейнты реально срабатывают. ✅
- **DoD:** ✅ выполнено — миграция применяется (Testcontainers + dev-Postgres); баланс корректен; append-only/single-treasury/balanced/currency-match реально отбиваются БД; **6/6 integration-тестов зелёные** (итого 42/42 по решению), build 0/0.

> Заметки реализации: (1) EF Core версии выровнены на 10.0.9 явными ссылками в Infrastructure (Npgsql-провайдер тянул 10.0.4, Design — 10.0.9 → CS1705). (2) Решение — формат `.slnx`. (3) **Dev-Postgres опубликован на хосте `5433`** (нативный Postgres занимал 5432); строки подключения и README обновлены. (4) `InternalsVisibleTo` открывает `LedgerRepository` integration-тестам.

### M3 — Синхронный перевод + эмиссия (ядро корректности) ✅ 2026-06-11
**Deliverable:** работающий перевод и фондирование без очереди.
- [x] Сидирование `Treasury` (по валюте, идемпотентно) — `TreasurySeeder`, pre-check + partial unique index как финальный гард; запуск на старте API (Dev) для `Ledger:Currencies`.
- [x] `CreateAccount`, `GetAccountBalance` (status=Posted), `GetAccountEntries` — хендлеры в `Ledger.Application/Accounts`.
- [x] `FundAccount` (Treasury → User) — `FundAccountHandler` находит treasury по валюте, переиспользует `TransferService` (Treasury разрешён как источник).
- [x] `RequestTransfer` → **синхронно** постит транзакцию (временно, без RabbitMQ): Pending intent → сразу `Post()` в одной БД-транзакции.
- [x] Идемпотентность: `Idempotency-Key` (unique) + канонический `request_hash` (SHA-256) → реплей при совпадении payload, 409 при другом payload.
- [x] Пессимистичная блокировка счетов (`FOR UPDATE`, упорядоченная по id) внутри `ExecuteInTransactionAsync`; funds-check под локом (никакого овселла).
- [x] API: `/accounts`, `/accounts/{id}/balance`, `/accounts/{id}/entries`, `/transfers`, `/admin/fund`; API-key через `IEndpointFilter` (`X-Api-Key`), `ProblemDetails` (маппинг кодов ошибок → статусы), OpenAPI-документ `/openapi/v1.json`.
- [x] **Concurrency-тест** (1000 параллельных переводов, bounded-пул через `SemaphoreSlim`) + idempotency-тест (реплей/409) + funding+entries + treasury-forbidden.
- **DoD:** ✅ 1000 параллельных переводов → ровно 600 успешных, источник дренируется в 0 (не уходит в минус), 400 → `InsufficientFunds`, глобальная сумма проводок = 0 (Treasury компенсирует); реплей по ключу и 409-конфликт работают. Всего **46/46 тестов** зелёные (36 domain + 10 integration).
- **Гочи M3:** (1) внутренний `TransferService` пришлось сделать `public` — иначе CS0051 при инъекции в public-хендлеры. (2) `Ledger.Application` нужен пакет `Microsoft.Extensions.DependencyInjection.Abstractions` (это lib, не Web SDK). (3) 1000 *одновременных* задач исчерпывают пул соединений (100), т.к. каждая держит connection+транзакцию в ожидании одного row-lock → тест ограничивает in-flight семафором 50 (как реальный bounded pool); корректность блокировки это по-прежнему доказывает. (4) перевод `23505` (unique idempotency) в `SaveChangesAsync` → `DuplicateIdempotencyKeyException` для разрешения межсчётной гонки.

### M4 — Асинхронность (RabbitMQ + Outbox + Inbox)
**Deliverable:** money path через очередь. ✅ Готово 2026-06-11.
- [x] Таблицы `outbox_messages` (с `attempt_count`/`next_attempt_at`/`locked_until`/`last_error`), `inbox_messages` + миграция `AddOutboxInbox`.
- [x] `RequestTransfer`/`FundAccount` теперь только создают Pending + outbox в одной БД-транзакции, возвращают 202 (posting уезжает в consumer).
- [x] `OutboxDispatcher` → `FOR UPDATE SKIP LOCKED`, backoff (`next_attempt_at`), lease (`locked_until`), publisher confirms.
- [x] `TransferConsumer` → атомарный posting ([§8.5](#85-use-case-posttransfer-потребитель-события-transferrequested)): gate-lock транзакции + lock счетов + conditional update (`status` как concurrency-token → `WHERE status=Pending`) + entries + inbox в одной БД-транзакции; `message_id = outbox.id`.
- [x] DLQ + ретраи (quorum-очередь + `x-delivery-limit` + DLX).
- [x] `GetTransferStatus` + `GET /transfers/{id}`.
- [x] Messaging-тесты (Testcontainers RabbitMQ): дубль доставки не задваивает (inbox), параллельные диспатчеры не дублируют (SKIP LOCKED), ядовитое → DLQ.
- **DoD:** ✅ перевод проходит асинхронно; дубли не задваивают ни на публикации, ни на потреблении; ядовитое сообщение → DLQ. 50/50 тестов.

> **Итог M4.** Синхронный money-path из M3 разделён: `TransferService` стал точкой входа (Pending + outbox + 202), а корректность переехала в `PostTransferService` (потребитель). RabbitMQ.Client 7.x (async API: `CreateChannelAsync`/`CreateChannelOptions`, `BasicPublishAsync` с confirm-tracking, `AsyncEventingBasicConsumer`). Прежний нагрузочный тест (1000 параллельных) сохранён, но теперь гоняет async-постинг: no-oversell и сохранение денег доказываются на пути M4.
>
> **Гочи M4:** (1) `RabbitMQ.Client 7.x` тянет downgrade-конфликт на `Microsoft.Extensions.Logging/Hosting.Abstractions` — закрепить 10.0.9 (как в M3 с тестовым проектом). (2) `status` сделан concurrency-token — это и есть `WHERE status=Pending` для conditional update; на схему не влияет (метадата), но снапшот перегенерён вместе с миграцией. (3) Канал RabbitMQ не потокобезопасен → publisher сериализует публикации семафором (для портфолио ок; пул каналов — на будущее). (4) Тест на DLQ использует quorum-очередь + `x-delivery-limit`: `nack(requeue:true)` крутит доставку, после лимита брокер сам dead-letter'ит; уникальные имена топологии на тест изолируют очереди. (5) `dotnet ef` ищет local-tool манифест от cwd → запускать из корня репозитория Ledger.

### M5 — Фоновые процессы
**Deliverable:** самонаполняющаяся система. ✅ Готово 2026-06-11.
- [x] `ActivitySimulator` (флаг `Simulator:Enabled`) — сидирует Treasury + N счетов (идемпотентно), фондирует их, шлёт случайные переводы через тот же async money path.
- [x] `ReconciliationJob` (по расписанию) + `POST /admin/reconcile` — `SUM(entries)` по валюте = 0 + проверка отсутствия `User`-счетов в минусе; логирует вердикт.
- [x] Reconciliation-тест + simulator smoke-тест (нагрузка через полный pipeline → сводится в ноль).
- **DoD:** ✅ симулятор генерит нагрузку; сверка сходится в ноль на сгенерированных данных. 52/52 теста.

> **Итог M5.** `ReconcileHandler` (Application) — детектор глобальных инвариантов; `ReconciliationReport.IsBalanced`. Репозиторий считает суммы raw-SQL (`SqlQuery<CurrencyBalance>` GROUP BY currency; `SqlQuery<NegativeAccount>` LEFT JOIN + HAVING). Воркеры — `BackgroundService` в `Infrastructure/Workers/` (`ReconciliationJob`, `ActivitySimulator`), регистрация через `AddWorkers(ReconciliationOptions, SimulatorOptions)`; симулятор подключается только при `Enabled`. Reconcile читает только проводки (Pending без проводок не влияет), поэтому сверка устойчива к незавершённой async-нагрузке.

### M6 — Фронтенд (Angular) + полный Docker
**Deliverable:** всё поднимается одной командой, есть UI. ✅ Готово 2026-06-11.
- [x] Angular админка (`web/`, Angular 20 standalone + Material): список счетов + создание, детали счёта (баланс + история проводок + фондирование), форма перевода (`Idempotency-Key`, поллинг статуса), кнопка сверки в тулбаре.
- [x] Контейнеризация api + web; полный `docker-compose.yml` (Postgres + RabbitMQ + api + web; `depends_on` по healthcheck, `Simulator:Enabled=true` для self-populating демо, `LEDGER_API_KEY` обязателен — fail-fast). Оба образа (`ledger-api`, `ledger-web`) собираются.
- [x] E2E-тест полного цикла (`WebApplicationFactory<Program>` + Testcontainers Postgres+RabbitMQ): create → fund (202) → дождаться `Posted` → transfer (202) → `Posted` → балансы → `/admin/reconcile` balanced; плюс проверка 401 без `X-Api-Key`.
- **DoD:** ✅ `docker compose up --build` → рабочее приложение с UI (4200) и API (8080). Полный прогон тестов зелёный.

> **Итог M6.** *Increment A (бэкенд):* E2E гоняет настоящий `Program` через TestServer на контейнерах (env=Development → авто-миграция + сидирование + старт dispatcher/consumer); Dockerfile API — multi-stage (`sdk:10.0`→`aspnet:10.0`, Kestrel 8080). *Increment B (фронт):* Angular 20 (standalone, signals, application builder) + Material 3; один `Api`-сервис, базовый путь `/api`; вёрстка на `MatToolbar/Table/Card/FormField/Select/SnackBar`. Контейнер фронта — node-build → nginx, который раздаёт SPA и проксирует `/api/* → api:8080` (trailing-slash снимает префикс) и **инжектит `X-Api-Key`**, поэтому SPA не держит ключ; `Idempotency-Key` фронт генерит на каждое движение (`crypto.randomUUID()`). Для UI добавлен `GET /accounts` (список) — `ListAccountsHandler` + repo `GetAllAccountsAsync`.
>
> **Гочи M6:** (1) E2E-проект — пакет `Microsoft.AspNetCore.Mvc.Testing` + явный `using FluentAssertions`. (2) **Testcontainers reuse включён на машине** → E2E-контейнер переживает прогоны: idempotency-ключи в E2E уникальны на запуск (`Guid`), иначе 409. (3) Material-схематик v20 НЕ ставит `@angular/animations` и не добавляет провайдер анимаций → доустановить `@angular/animations` (точная версия `@core`, иначе ERESOLVE) и добавить `provideAnimationsAsync()` + `provideHttpClient()` в `app.config`. (4) `DatePipe` нужно явно импортировать в standalone-компонент. (5) Material раздувает бандл > 500 kB → поднять `budgets` в `angular.json`. (6) SPA-маршруты (`/accounts`) не конфликтуют с API за счёт префикса `/api` на стороне фронта.

### M7 — Hardening и презентация
**Deliverable:** проект готов к показу работодателю. ✅ Готово 2026-06-11.
- [x] Structured logging по критичным путям: request (`TransferService`), posting/insufficient-funds (`PostTransferService`), outbox/consumer (уже были), reconcile, сидирование. Serilog в Api.
- [x] README: архитектура + Mermaid-диаграмма async money path, запуск (`docker compose up --build`), тесты, нагрузочная цифра.
- [x] Финальный прогон всех тестов (66 backend зелёных + 7 frontend) + измерение «10 000 переводов» (gated `LEDGER_LOADTEST=1`, без флага честно репортится как skipped).
- [x] Чистка, self-review по [§14](#14-дизайн-паттерны-применённые-и-отклонённые) (0 warnings, нет TODO/FIXME); CI-workflow (`.github/workflows/ci.yml`: backend с Docker + frontend unit-тесты (ChromeHeadless) + build).
- **DoD:** ✅ CI-конфиг готов; README объясняет проект за 5 минут (диаграмма + гарантии целостности); демо воспроизводимо (`docker compose up --build` → UI + симулятор).

> **Итог M7 / проект завершён.** Все фазы M0–M7 закрыты. Нагрузка (worst case, один счёт-источник, max контеншн): 10 000 переводов — запрос ~207/s, постинг ~57/s (сериализуется на `FOR UPDATE` счёта-источника = гарантия отсутствия овселла; на множестве счетов масштабируется). Логирование structured (именованные плейсхолдеры). CI гоняет `dotnet test` (Testcontainers на ubuntu-runner с Docker) + `npm test` (ChromeHeadless) + `npm run build`; load-тест честно `Skip`-ается без флага `LEDGER_LOADTEST=1`.

---

## 17. Статус и прогресс

> **Как пользоваться:** обновляй галочки в [§16](#16-фазы-разработки-roadmap) и эту таблицу. Текущая фаза = первая незакрытая.

| Фаза | Название | Статус | Дата завершения |
|---|---|---|---|
| M0 | Фундамент | ✅ Готово | 2026-06-10 |
| M1 | Доменное ядро | ✅ Готово | 2026-06-10 |
| M2 | Персистентность | ✅ Готово | 2026-06-10 |
| M3 | Синхронный перевод | ✅ Готово | 2026-06-11 |
| M4 | Асинхронность (RabbitMQ) | ✅ Готово | 2026-06-11 |
| M5 | Фоновые процессы | ✅ Готово | 2026-06-11 |
| M6 | Фронтенд + Docker | ✅ Готово | 2026-06-11 |
| M7 | Hardening | ✅ Готово | 2026-06-11 |

**Легенда:** ⬜ Не начато · 🟡 В работе · ✅ Готово · ⛔ Заблокировано.

**Текущая фаза:** — все фазы M0–M7 закрыты, проект завершён (2026-06-11) + 2 раунда код-ревью (v1.3, v1.4) + pre-publish hardening. 66 backend-тестов зелёные (40 domain + 20 integration + 6 E2E; load-тест skip без `LEDGER_LOADTEST=1`) + 7 frontend-тестов (Karma/ChromeHeadless); build 0/0; оба Docker-образа собираются; CI гоняет backend + frontend тесты.
**Возможные расширения (вне MVP):** см. [§19](#19-будущие-расширения) — реальная аутентификация, оптимистичная блокировка/шардинг для throughput, CDC-outbox (Debezium), мультивалютные переводы с FX.

---

## 18. Риски и открытые вопросы

| # | Риск / вопрос | План / решение |
|---|---|---|
| 1 | Deadlock при встречных переводах | Блокировка счетов в упорядоченном виде (по id). |
| 2 | Потеря событий при публикации | Transactional Outbox. |
| 3 | Дубли доставки RabbitMQ | Inbox / идемпотентный consumer. |
| 4 | Расчёт баланса станет медленным на больших объёмах | Вне MVP — кэш-проекция баланса; индекс на `entries(account_id)` уже заложен. |
| 5 | Маппинг `Money` (value object) в EF Core | Owned type или value converter — решить в M2, записать выбор. |
| 6 | Тесты на конкурентность нестабильны (flaky) | Детерминированные сценарии, фиксированные счета, повтор прогона в CI. |
| 7 | Нет источника денег → мгновенный `InsufficientFunds` | ✅ Решено: Treasury + `FundAccount` ([§6.8](#68-эмиссия-денег-treasury-и-фондирование)). |
| 8 | Pending уже двигает баланс / модель «врёт» | ✅ Решено: intent в Pending, проводки только при `Post()` ([§6.4](#64-aggregate-root-transaction)). |
| 9 | Баланс по не-posted проводкам | ✅ Решено: проводок до posting нет + JOIN на status=Posted ([§8.2](#82-query-getaccountbalance)). |
| 10 | Инварианты только в коде | ✅ Решено: DB-констрейнты и триггеры ([§7](#7-схема-базы-данных)). |
| 11 | Гонка дублей в consumer (inbox-проверка вне транзакции) | ✅ Решено: всё в одной БД-транзакции + conditional update + `message_id = outbox.id` ([§8.5](#85-use-case-posttransfer-потребитель-события-transferrequested)). |
| 12 | Параллельные диспатчеры дублируют публикацию outbox | ✅ Решено: `FOR UPDATE SKIP LOCKED` + lease + backoff ([§12.1](#121-outboxdispatcher)). |
| 13 | Один `Idempotency-Key` с другим payload молча вернёт старую операцию | ✅ Решено: `request_hash` + 409 `IdempotencyConflict` ([§8.4](#84-command-requesttransfer-точка-входа-перевода)). |
| 14 | Открытые admin/mutating эндпоинты в Docker Compose | ✅ Решено: API-key / localhost-only ([§11](#11-rest-api)). |
| 15 | .NET 8 теряет поддержку 10.11.2026 | ✅ Решено: .NET 10 LTS ([§4](#4-технологический-стек)). |
| 16 | Нельзя выставлять статус транзакции до проверки средств | ✅ Решено: gate-блокировка строки + статус только в финальном conditional update ([§8.5](#85-use-case-posttransfer-потребитель-события-transferrequested)). |
| 17 | Treasury можно «слить» обычным `/transfers` | ✅ Решено: `/transfers` только User→User; Treasury→User только через `/admin/fund` ([§8.4](#84-command-requesttransfer-точка-входа-перевода)). |
| 18 | Неканонический `request_hash` → двусмысленные хеши | ✅ Решено: каноническая строка (operation, разделители, UPPER currency, invariant culture) ([§8.4](#84-command-requesttransfer-точка-входа-перевода)). |
| 19 | Outbox смешивал SKIP LOCKED и lease как альтернативы | ✅ Решено: один алгоритм, разные роли + явный предикат `locked_until` ([§12.1](#121-outboxdispatcher)). |
| 20 | Локально нет .NET 10 SDK (только 8.0.406 / 9.0.200) | ✅ Решено: установлен `10.0.301` (winget, 2026-06-10). |

*(Заполняй по мере появления решений — это лог принятых решений.)*

---

## 19. Будущие расширения

Не входят в MVP, но архитектура к ним готова — хороший ответ на «как развивать дальше»:
- Сторно/компенсирующие транзакции (reversal).
- Мультивалютность + конвертация по курсу (интеграция с ČNB API).
- Аутентификация (JWT), роли, аудит действий пользователей.
- Овердрафты, лимиты, комиссии.
- Read-модель баланса (полноценный CQRS) для масштабирования.
- Метрики и наблюдаемость: Prometheus + Grafana, дашборд «деньги в системе = const».
- Outbox через CDC (Debezium) вместо polling.
- Идемпотентность с TTL и хранением ответа (полный idempotency replay).

---

*Конец документа. Версионируй изменения дизайна здесь же, повышая версию в шапке.*
