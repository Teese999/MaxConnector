# Поиск контакта и авто-отправка сообщения

Поиск пользователя Max по номеру телефона и опциональная отправка ему текста.

## Два способа использования

Проект состоит из двух частей:

- **`MaxContact.Core`** — класс-библиотека. Подключается как обычная .NET-ссылка,
  вызывается напрямую из кода. **HTTP не нужен.**
- **`MaxContact.Api`** — ASP.NET Web API. Тонкая обёртка над `MaxContact.Core`,
  которая выставляет те же возможности как REST-эндпоинты.

Оба способа делают одно и то же и возвращают одни и те же данные — разница
только в транспорте. Ниже сначала описан способ-библиотека (основной),
потом HTTP.

## Как это работает

Под капотом либа управляет headless-браузером (Chromium через PuppeteerSharp),
который держит открытой сессию `web.max.ru`. Один вызов делает две вещи:

1. **Поиск.** Через живой WebSocket страницы отправляется запрос (opcode 46)
   с номером телефона. В ответе приходит `userId` контакта.
2. **Отправка (опционально).** Если передан непустой `text`, либа через
   DOM-автоматизацию открывает чат с контактом (поле «Найти» → кнопка
   «Найти по номеру») и отправляет сообщение.

Перед поиском сессия должна быть авторизована по QR-коду.

---

# Использование как библиотеки (`MaxContact.Core`)

## Подключение

Добавьте ссылку на проект/сборку `MaxContact.Core` и зарегистрируйте сервисы
через DI-расширение `AddMaxContact()`:

```csharp
using MaxContact.Core;
using MaxContact.Core.Models;
using MaxContact.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var services = new ServiceCollection();
services.AddLogging(b => b.AddConsole());      // MaxAuthService требует ILogger
services.AddMaxContact(options =>
{
    options.SessionsDir = "sessions";          // профили браузера и куки
    options.ImgDir = "img";                    // дебаг-скриншоты
    options.Headless = true;
});

var provider = services.BuildServiceProvider();
var auth = provider.GetRequiredService<MaxAuthService>();
```

`AddMaxContact()` регистрирует `MaxAuthService` (и его зависимости) как
**singleton** — браузер и сессии живут на всё время работы провайдера.

### Параметры `MaxContactOptions`

| Параметр            | По умолчанию | Описание |
|---------------------|--------------|----------|
| `SessionsDir`       | `./sessions` | Каталог с профилями браузера и куками сессий. |
| `ImgDir`            | `./img`      | Каталог для дебаг-скриншотов. |
| `Headless`          | `true`       | Запускать Chromium без окна. |
| `PrintQrToConsole`  | `true`       | Печатать QR-код ASCII-графикой в консоль. |
| `QrWaitTimeoutMs`   | `30000`      | Таймаут ожидания QR. |
| `AuthWaitTimeoutMs` | `120000`     | Таймаут ожидания скана QR в `WaitForAuthAsync`. |

## Основной метод

```csharp
Task<FindContactResult> FindIdByPhoneAsync(
    string sessionId,
    string phone,
    string? text = null);
```

| Параметр    | Описание |
|-------------|----------|
| `sessionId` | Идентификатор авторизованной сессии. |
| `phone`     | Номер телефона контакта (формат произвольный, нормализуется). |
| `text`      | Опциональный текст. Если пустой/`null` — выполняется только поиск. |

### Нормализация номера

Номер можно передавать как угодно — либа сама приводит его к `+7XXXXXXXXXX`:
убирает ведущий `+`, меняет ведущую `8` (при 11 цифрах) на `7`, добавляет `7`
если номер с него не начинается, возвращает `+`.
Примеры: `89991234567`, `9991234567`, `+7 999 123-45-67` → `+79991234567`.

## Объект ответа `FindContactResult`

```csharp
public class FindContactResult
{
    public string  Phone        { get; set; }   // нормализованный номер
    public string? UserId       { get; set; }   // id контакта, если найден
    public string? Error        { get; set; }   // причина, если поиск не удался
    public bool    Found        => UserId != null;
    public bool?   MessageSent  { get; set; }   // null — текст не передавался
    public string? MessageError { get; set; }   // причина, если отправка не удалась
}
```

### Варианты ответа

**1. Нашли номер (без отправки)** — `text` не передан:

```csharp
result.Found        // true
result.UserId       // "13246622"
result.MessageSent  // null  — попытки отправки не было
```

**2. Нашли номер и отправили сообщение** — `text` передан, всё прошло:

```csharp
result.Found        // true
result.UserId       // "13246622"
result.MessageSent  // true   ← подтверждение отправки
result.MessageError // null
```

**3. Нашли номер, но отправить не удалось** — поиск всё равно успешен:

```csharp
result.Found        // true
result.UserId       // "13246622"
result.MessageSent  // false
result.MessageError // "Message input not found"
```

**4. Не нашли контакт** — если был передан `text`, он не отправляется:

```csharp
result.Found   // false
result.UserId  // null
result.Error   // "User not found"
```

### Как разобрать результат

```csharp
var result = await auth.FindIdByPhoneAsync(sessionId, "+79991234567", "Привет!");

if (!result.Found)
{
    Console.WriteLine($"Контакт не найден: {result.Error}");
}
else if (result.MessageSent == true)
{
    Console.WriteLine($"Нашли {result.UserId}, сообщение отправлено");
}
else if (result.MessageSent == false)
{
    Console.WriteLine($"Нашли {result.UserId}, но отправка не удалась: {result.MessageError}");
}
else // MessageSent == null — текст не передавали
{
    Console.WriteLine($"Нашли {result.UserId}");
}
```

### Значения `Error` (поиск не удался)

| `Error` | Что произошло |
|---------|---------------|
| `User not found` | Контакт по номеру не найден. |
| `No active page for this session. Authenticate first.` | Сессия не авторизована. |
| `No open WebSocket connection found` | Страница не держит живой WebSocket. |
| `Timeout waiting for WS response` | Запрос ушёл, ответ за 10 секунд не пришёл. |
| _(текст исключения)_ | Непредвиденная ошибка. |

### Значения `MessageError` (отправка не удалась)

| `MessageError` | Что произошло |
|----------------|---------------|
| `Search input not found` | Не дождались поля поиска «Найти». |
| `'Найти по номеру' button not found` | Кнопка «Найти по номеру» не появилась. |
| `Message input not found` | Чат не открылся. Типичная причина: у контакта закрыт чат для «не контактов». |
| `Failed to type message text` | Текст не удалось ввести в поле. |
| `Send button not found` | Кнопка «Отправить сообщение» не найдена. |
| `Timeout waiting for message to send` | Текст ввели, отправку нажали, подтверждения не дождались. |
| _(текст исключения)_ | Непредвиденная ошибка браузера/навигации. |

При любой ошибке отправки в `ImgDir` сохраняется скриншот `send_fail_{номер}.png`.

## Полный цикл (библиотека)

```csharp
// 1. Авторизация по QR
var session = await auth.StartAuthSessionAsync("my-session");

if (session.Status != AuthStatus.Authenticated)
{
    // показать QR пользователю — значение или SVG
    Console.WriteLine(session.CurrentQr?.QrValue);
    // ждать скан, до AuthWaitTimeoutMs (120 c по умолчанию)
    var ok = await auth.WaitForAuthAsync(session.SessionId);
    if (!ok) { Console.WriteLine("QR не отсканировали"); return; }
}

// 2. Поиск + отправка
var result = await auth.FindIdByPhoneAsync(session.SessionId, "+79991234567", "Привет!");
```

Авторизованная сессия переживает перезапуск процесса: повторный
`StartAuthSessionAsync("my-session")` восстановит профиль браузера и сразу
вернёт `Status == AuthStatus.Authenticated` — повторно сканировать QR не нужно.

### Прочие методы `MaxAuthService`

| Метод | Назначение |
|-------|------------|
| `StartAuthSessionAsync(sessionId?)` | Создать/восстановить сессию, получить QR. |
| `WaitForAuthAsync(sessionId, ct?)` | Дождаться скана QR (long-poll). |
| `GetSessionAsync(sessionId)` | Текущий статус сессии. |
| `GetCurrentQrAsync(sessionId)` | Текущее значение QR (может обновляться). |
| `FindIdByPhoneAsync(...)` | Поиск контакта + опциональная отправка. |

---

# Использование через HTTP API (`MaxContact.Api`)

Если запускается REST-сервер (`dotnet run --project src/MaxContact.Api`),
тот же поиск доступен по `POST /api/auth/findIdByPhone/{sessionId}`.

## Запрос

`sessionId` — в URL, тело в JSON:

```json
{ "phone": "+79991234567", "text": "Привет!" }
```

`phone` обязателен, `text` опционален (см. нормализацию выше).

## Ответы

HTTP-слой просто маппит `FindContactResult` на JSON:

| Условие | HTTP | Тело ответа |
|---------|------|-------------|
| `text` пустой, контакт найден | `200` | `{ userId, phone }` |
| `text` задан, найден, отправлено | `200` | `{ userId, phone, messageSent: true, messageError: null }` |
| `text` задан, найден, отправка не удалась | `200` | `{ userId, phone, messageSent: false, messageError: "<причина>" }` |
| Контакт не найден / сессия не авторизована / нет WebSocket / таймаут | `404` | `{ error, phone }` |

> Поля `messageSent` / `messageError` появляются в ответе, только когда был
> передан `text`.
>
> Все «ошибочные» случаи (включая «сессия не авторизована» и «нет WebSocket»)
> отдаются с HTTP-статусом `404` — ориентируйтесь на текст поля `error`,
> а не на статус.

## Пример вызова

```bash
# Только поиск
curl -X POST http://localhost:5073/api/auth/findIdByPhone/abc123 \
  -H "Content-Type: application/json" \
  -d '{"phone":"+79991234567"}'

# Поиск + отправка сообщения
curl -X POST http://localhost:5073/api/auth/findIdByPhone/abc123 \
  -H "Content-Type: application/json" \
  -d '{"phone":"+79991234567","text":"Привет!"}'
```

Полный цикл по HTTP: `POST /api/auth/start` → `GET /api/auth/qr/{id}` →
`POST /api/auth/wait/{id}` → `POST /api/auth/findIdByPhone/{id}`.

---

## Как подтверждается отправка

`MessageSent == true` (`messageSent: true`) ставится не «вслепую» после клика.
Либа выполняет проверку:

1. После ввода текста сверяет, что текст реально попал в поле редактора
   (защита от ложного успеха).
2. После клика по кнопке «Отправить сообщение» опрашивает поле ввода до
   ~10 секунд. Поле очищается только тогда, когда `web.max.ru` принял
   сообщение и отрисовал его в ленте чата.
3. Поле очистилось → `MessageSent = true`. Не очистилось за 10 секунд →
   `MessageSent = false`, `MessageError = "Timeout waiting for message to send"`.

То есть `MessageSent == true` означает, что сообщение принято веб-клиентом Max
и добавлено в чат. Это подтверждение со стороны приложения, а не отдельная
квитанция о доставке на устройство получателя.
