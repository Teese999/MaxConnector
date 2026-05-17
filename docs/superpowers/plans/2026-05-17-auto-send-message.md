# Auto-Send Message Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Расширить `findIdByPhone` так, чтобы переданный текст автоматически отправлялся найденному контакту в Max Messenger.

**Architecture:** В `FindIdByPhoneAsync` добавляется опциональный параметр `text`. После успешного поиска контакта вызывается новый приватный метод `SendMessageToContactAsync`, который через DOM-автоматизацию PuppeteerSharp открывает чат `web.max.ru/{userId}`, вводит текст и отправляет его. Результат отправки прокидывается в API-ответ.

**Tech Stack:** .NET 9.0, ASP.NET Web API, PuppeteerSharp 21.x.

**Примечание о тестировании:** В репозитории нет тест-проекта и существующих юнит-тестов. Добавлять тест-инфраструктуру в рамках этой задачи — вне скоупа (YAGNI). Верификация каждой задачи — успешная компиляция (`dotnet build`); финальная задача — ручная сквозная проверка на живой сессии.

---

### Task 1: Расширить модель `FindContactResult`

**Files:**
- Modify: `src/MaxContact.Core/Models/FindContactResult.cs`

- [ ] **Step 1: Добавить свойства результата отправки**

Заменить всё содержимое файла `src/MaxContact.Core/Models/FindContactResult.cs` на:

```csharp
namespace MaxContact.Core.Models;

public class FindContactResult
{
    public string Phone { get; set; } = string.Empty;
    public string? UserId { get; set; }
    public string? Error { get; set; }
    public bool Found => UserId != null;

    /// <summary>
    /// Результат отправки сообщения. Заполняется, только когда был передан текст.
    /// null — текст не передавался; true/false — попытка отправки состоялась.
    /// </summary>
    public bool? MessageSent { get; set; }

    /// <summary>
    /// Причина, по которой сообщение не удалось отправить.
    /// null при успехе или когда текст не передавался.
    /// </summary>
    public string? MessageError { get; set; }
}
```

- [ ] **Step 2: Проверить компиляцию**

Run: `dotnet build`
Expected: Build succeeded, 0 ошибок.

- [ ] **Step 3: Commit**

```bash
git add src/MaxContact.Core/Models/FindContactResult.cs
git commit -m "feat: добавить поля результата отправки сообщения в FindContactResult"
```

---

### Task 2: Добавить отправку сообщения в `MaxAuthService`

**Files:**
- Modify: `src/MaxContact.Core/Services/MaxAuthService.cs:584` (сигнатура `FindIdByPhoneAsync`)
- Modify: `src/MaxContact.Core/Services/MaxAuthService.cs:682-696` (ветка «контакт найден»)
- Modify: `src/MaxContact.Core/Services/MaxAuthService.cs` (новый приватный метод перед `DisposeAsync`)

- [ ] **Step 1: Изменить сигнатуру `FindIdByPhoneAsync`**

В `src/MaxContact.Core/Services/MaxAuthService.cs` найти строку 584:

```csharp
    public async Task<FindContactResult> FindIdByPhoneAsync(string sessionId, string phone)
```

Заменить на:

```csharp
    public async Task<FindContactResult> FindIdByPhoneAsync(string sessionId, string phone, string? text = null)
```

- [ ] **Step 2: Вызвать отправку после успешного поиска**

В том же файле найти блок (строки ~682-696):

```csharp
                if (contactId != null)
                {
                    if (contactId != "")
                    {
                        result.UserId = contactId;
                        _logger.LogInformation("Found user ID via WS: {UserId} for phone {Phone}",
                            contactId, phone);
                    }
                    else
                    {
                        result.Error = "User not found";
                        _logger.LogInformation("WS response has no contact for phone {Phone}", phone);
                    }
                    return result;
                }
```

Заменить на:

```csharp
                if (contactId != null)
                {
                    if (contactId != "")
                    {
                        result.UserId = contactId;
                        _logger.LogInformation("Found user ID via WS: {UserId} for phone {Phone}",
                            contactId, phone);

                        if (!string.IsNullOrWhiteSpace(text))
                            await SendMessageToContactAsync(page, contactId, text!, result);
                    }
                    else
                    {
                        result.Error = "User not found";
                        _logger.LogInformation("WS response has no contact for phone {Phone}", phone);
                    }
                    return result;
                }
```

- [ ] **Step 3: Добавить приватный метод `SendMessageToContactAsync`**

В том же файле найти метод `DisposeAsync` (строка ~711):

```csharp
    public async ValueTask DisposeAsync()
```

Вставить НЕПОСРЕДСТВЕННО ПЕРЕД ним следующий метод:

```csharp
    /// <summary>
    /// Открывает чат контакта на web.max.ru и отправляет текстовое сообщение
    /// через DOM-автоматизацию. Записывает итог в result.MessageSent / result.MessageError.
    /// </summary>
    private async Task SendMessageToContactAsync(IPage page, string userId, string text, FindContactResult result)
    {
        // Кандидаты-селекторы поля ввода сообщения. web.max.ru — SvelteKit SPA;
        // рабочий селектор уточняется при ручной проверке (см. Task 4 плана).
        string[] inputSelectors =
        {
            "div[contenteditable='true']",
            "[role='textbox']",
            "textarea"
        };

        try
        {
            _logger.LogInformation("Sending message to user {UserId}", userId);

            // Шаг 1: переход на страницу чата контакта (полная навигация).
            await page.GoToAsync($"https://web.max.ru/{userId}", new NavigationOptions
            {
                WaitUntil = new[] { WaitUntilNavigation.Networkidle2 },
                Timeout = 60_000
            });

            // Шаг 2: ждём появление поля ввода (гидрация SvelteKit медленная).
            IElementHandle? input = null;
            string? matchedSelector = null;
            foreach (var selector in inputSelectors)
            {
                try
                {
                    input = await page.WaitForSelectorAsync(selector,
                        new WaitForSelectorOptions { Timeout = 20_000, Visible = true });
                    if (input != null)
                    {
                        matchedSelector = selector;
                        _logger.LogInformation("Message input found via selector: {Selector}", selector);
                        break;
                    }
                }
                catch (WaitTaskTimeoutException)
                {
                    // Пробуем следующий селектор-кандидат.
                }
            }

            if (input == null || matchedSelector == null)
            {
                result.MessageSent = false;
                result.MessageError = "Message input not found";
                await page.ScreenshotAsync(Path.Combine(_options.ImgDir, $"send_fail_{userId}.png"));
                _logger.LogWarning("Message input not found for user {UserId}", userId);
                return;
            }

            // Шаг 3: фокус на поле и ввод текста.
            await input.ClickAsync();
            await input.TypeAsync(text);

            // Шаг 4: отправка сообщения.
            await page.Keyboard.PressAsync("Enter");

            // Шаг 5: верификация — после отправки поле ввода очищается.
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(500);

                var inputEmpty = await page.EvaluateFunctionAsync<bool>(@"(sel) => {
                    const el = document.querySelector(sel);
                    if (!el) return false;
                    const val = el.value !== undefined && el.value !== null ? el.value : el.textContent;
                    return !val || val.trim() === '';
                }", matchedSelector);

                if (inputEmpty)
                {
                    result.MessageSent = true;
                    _logger.LogInformation("Message sent to user {UserId}", userId);
                    return;
                }
            }

            result.MessageSent = false;
            result.MessageError = "Timeout waiting for message to send";
            await page.ScreenshotAsync(Path.Combine(_options.ImgDir, $"send_fail_{userId}.png"));
            _logger.LogWarning("Message send not confirmed for user {UserId}", userId);
        }
        catch (Exception ex)
        {
            result.MessageSent = false;
            result.MessageError = ex.Message;
            _logger.LogWarning(ex, "SendMessageToContact failed for user {UserId}", userId);
            try { await page.ScreenshotAsync(Path.Combine(_options.ImgDir, $"send_fail_{userId}.png")); }
            catch { }
        }
    }

```

- [ ] **Step 4: Проверить компиляцию**

Run: `dotnet build`
Expected: Build succeeded, 0 ошибок. Типы `NavigationOptions`, `WaitUntilNavigation`, `WaitForSelectorOptions`, `WaitTaskTimeoutException`, `IElementHandle` доступны из уже подключённого `using PuppeteerSharp;`.

- [ ] **Step 5: Commit**

```bash
git add src/MaxContact.Core/Services/MaxAuthService.cs
git commit -m "feat: отправка текста найденному контакту через DOM-автоматизацию"
```

---

### Task 3: Прокинуть текст и результат через API

**Files:**
- Modify: `src/MaxContact.Api/Controllers/AuthController.cs:94-105` (эндпоинт)
- Modify: `src/MaxContact.Api/Controllers/AuthController.cs:108-111` (DTO `FindByPhoneRequest`)

- [ ] **Step 1: Добавить поле `Text` в `FindByPhoneRequest`**

В `src/MaxContact.Api/Controllers/AuthController.cs` найти:

```csharp
public class FindByPhoneRequest
{
    public string Phone { get; set; } = string.Empty;
}
```

Заменить на:

```csharp
public class FindByPhoneRequest
{
    public string Phone { get; set; } = string.Empty;
    public string? Text { get; set; }
}
```

- [ ] **Step 2: Обновить эндпоинт `FindIdByPhone`**

В том же файле найти метод (строки ~94-105):

```csharp
    [HttpPost("findIdByPhone/{sessionId}")]
    public async Task<IActionResult> FindIdByPhone(string sessionId, [FromBody] FindByPhoneRequest request)
    {
        _logger.LogInformation("FindIdByPhone: session={SessionId}, phone={Phone}", sessionId, request.Phone);

        var result = await _authService.FindIdByPhoneAsync(sessionId, request.Phone);

        if (!result.Found)
            return NotFound(new { error = result.Error ?? "User not found", phone = result.Phone });

        return Ok(new { userId = result.UserId, phone = result.Phone });
    }
```

Заменить на:

```csharp
    [HttpPost("findIdByPhone/{sessionId}")]
    public async Task<IActionResult> FindIdByPhone(string sessionId, [FromBody] FindByPhoneRequest request)
    {
        _logger.LogInformation("FindIdByPhone: session={SessionId}, phone={Phone}, hasText={HasText}",
            sessionId, request.Phone, !string.IsNullOrWhiteSpace(request.Text));

        var result = await _authService.FindIdByPhoneAsync(sessionId, request.Phone, request.Text);

        if (!result.Found)
            return NotFound(new { error = result.Error ?? "User not found", phone = result.Phone });

        if (result.MessageSent.HasValue)
            return Ok(new
            {
                userId = result.UserId,
                phone = result.Phone,
                messageSent = result.MessageSent.Value,
                messageError = result.MessageError
            });

        return Ok(new { userId = result.UserId, phone = result.Phone });
    }
```

- [ ] **Step 3: Проверить компиляцию**

Run: `dotnet build`
Expected: Build succeeded, 0 ошибок.

- [ ] **Step 4: Commit**

```bash
git add src/MaxContact.Api/Controllers/AuthController.cs
git commit -m "feat: принимать text в findIdByPhone и возвращать статус отправки"
```

---

### Task 4: Ручная сквозная проверка и подгонка селекторов

**Files:**
- Возможна правка: `src/MaxContact.Core/Services/MaxAuthService.cs` (массив `inputSelectors`, при необходимости)

Этот шаг требует живого устройства с Max Messenger для сканирования QR — выполняется человеком.

- [ ] **Step 1: Запустить API**

Run: `dotnet run --project src/MaxContact.Api`
Expected: Сервер на `http://localhost:5073`, Swagger открывается на `/`.

- [ ] **Step 2: Авторизоваться по QR**

Через Swagger: `POST /api/auth/start` → получить `sessionId` и `qrValue` → отсканировать QR в приложении Max → `POST /api/auth/wait/{sessionId}` дождаться статуса `Authenticated`.

- [ ] **Step 3: Вызвать findIdByPhone с текстом**

`POST /api/auth/findIdByPhone/{sessionId}` с телом:

```json
{ "phone": "+79991234567", "text": "Тестовое сообщение" }
```

(подставить реальный номер из контактов).

Expected: ответ `200` с `{ "userId": "...", "phone": "...", "messageSent": true, "messageError": null }`.

- [ ] **Step 4: Подтвердить доставку в Max**

Открыть Max на телефоне → проверить, что сообщение «Тестовое сообщение» доставлено указанному контакту.

- [ ] **Step 5: Если messageSent=false — подгонка селекторов**

Если `messageSent: false` с `messageError: "Message input not found"`:
- Открыть дебаг-скриншот `img/send_fail_{userId}.png`, чтобы увидеть состояние страницы.
- Запустить браузер не-headless: в `appsettings.json` (или через env) выставить `MaxContact:Headless=false`, открыть `web.max.ru/{userId}` вручную, через DevTools найти реальный селектор поля ввода сообщения.
- Добавить найденный селектор ПЕРВЫМ элементом массива `inputSelectors` в `SendMessageToContactAsync` (`src/MaxContact.Core/Services/MaxAuthService.cs`).
- Повторить Step 1-4.

- [ ] **Step 6: Проверить регрессию — поиск без текста**

`POST /api/auth/findIdByPhone/{sessionId}` с телом `{ "phone": "+79991234567" }` (без `text`).

Expected: ответ `200` с `{ "userId": "...", "phone": "..." }` — без полей `messageSent` / `messageError`. Поведение не изменилось.

- [ ] **Step 7: Commit (если правились селекторы)**

```bash
git add src/MaxContact.Core/Services/MaxAuthService.cs
git commit -m "fix: уточнить селектор поля ввода сообщения по реальной странице"
```

---

## Self-Review

**Spec coverage:**
- API-поле `text` → Task 3 Step 1.
- Поведение «нет текста» / «не найден» / «найден+успех» / «найден+ошибка» → Task 2 Step 2 + Task 3 Step 2; регрессия проверяется в Task 4 Step 6.
- DOM-поток (навигация, ожидание ввода, ввод, отправка, верификация, скриншот) → Task 2 Step 3.
- Изменения моделей/сервиса/контроллера → Task 1, 2, 3.
- Ручное тестирование → Task 4.

**Type consistency:** `FindContactResult.MessageSent` (`bool?`), `MessageError` (`string?`) определены в Task 1 и используются с тем же регистром/типами в Task 2 и Task 3. Сигнатура `FindIdByPhoneAsync(string, string, string?)` согласована между Task 2 Step 1 и вызовом в Task 3 Step 2. `SendMessageToContactAsync(IPage, string, string, FindContactResult)` определён и вызывается с совпадающими аргументами в Task 2.

**Placeholder scan:** Плейсхолдеров нет; весь код приведён целиком.
